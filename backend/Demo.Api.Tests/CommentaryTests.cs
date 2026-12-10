// "Veri hemen, yorum ardından" testleri: yorum akar ve bekleme durumunu kapatır, uydurma sayı içeren yorum gösterilmez.
using System.Text;
using System.Text.Json;
using Demo.Api.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace Demo.Api.Tests;

public sealed class CommentaryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly AiAssistantOptions Settings = new() { Enabled = true, Provider = "Ollama", AllowDevelopmentMock = true, Model = "qwen3:1.7b", TimeoutSeconds = 120 };

    // Ollama'nın akış biçimi: her satır bir JSON parçası, sonuncusu done=true.
    private static HttpResponseMessage Streamed(params string[] pieces)
    {
        var lines = pieces.Select(p => JsonSerializer.Serialize(new { message = new { role = "assistant", content = p }, done = false }))
            .Append("{\"done\":true,\"prompt_eval_count\":40,\"eval_count\":12,\"message\":{\"role\":\"assistant\",\"content\":\"\"}}");
        return new(System.Net.HttpStatusCode.OK) { Content = new StringContent(string.Join("\n", lines) + "\n", Encoding.UTF8, "application/x-ndjson") };
    }

    private static (AiChatResponse Response, List<AiToolResult> Facts) Report()
    {
        var facts = new List<AiToolResult> { new("get_low_stock_products", DateTimeOffset.UtcNow, null, null, "current", "USD", true,
            new List<AiStock> { new("Çelik vida", 4, 20, "Low"), new("Somun", 7, 15, "Low") }) };
        return (new("Çelik vida ürününün mevcut stoğu 4 adet.", "tr", DateTimeOffset.UtcNow, [], "test", ResponseKind: "deterministic", Facts: facts), facts);
    }

    [Fact]
    public async Task Stream_reports_the_growing_text_and_the_token_count()
    {
        using var transport = new ResponsesTransport(_ => Streamed("Stok ", "azalıyor."));
        var client = new OllamaModelClient(Settings, new HttpClient(transport));
        var seen = new List<string>();
        var (text, tokens) = await client.Stream([new { role = "user", content = "Merhaba" }], t => { seen.Add(t); return Task.CompletedTask; }, Ct);
        Assert.Equal("Stok azalıyor.", text);
        Assert.Equal(new[] { "Stok ", "Stok azalıyor." }, seen);
        Assert.Equal(52, tokens);
        using var payload = JsonDocument.Parse(transport.Payloads[0]);
        Assert.True(payload.RootElement.GetProperty("stream").GetBoolean());
        Assert.False(payload.RootElement.GetProperty("think").GetBoolean());
    }

    private static AiCommentaryWork Work(string question)
    {
        var (response, facts) = Report();
        return new(response with { CommentaryPending = true }, question, facts, "cpu");
    }

    [Fact]
    public async Task A_verified_commentary_streams_and_ends_the_pending_state()
    {
        using var transport = new ResponsesTransport(_ => Streamed("Çelik vida ", "stoğu 4 adet ile ", "minimumun çok altında. ", "Önce bu ürün için sipariş vermek iyi olur."));
        var client = new OllamaModelClient(Settings, new HttpClient(transport));
        var published = new List<AiChatResponse>();
        var work = Work("Hangi ürünlerin stoğu azalıyor?");

        var result = await AiCommentary.Run(work, client, "", NullLogger.Instance, r => { published.Add(r); return Task.CompletedTask; }, Ct);

        Assert.All(published, p => Assert.True(p.CommentaryPending));
        Assert.False(result.CommentaryPending);
        Assert.Equal("Çelik vida stoğu 4 adet ile minimumun çok altında. Önce bu ürün için sipariş vermek iyi olur.", result.Commentary);
        Assert.Equal(work.Response.Answer, result.Answer);
        Assert.Equal(work.Facts, result.Facts);
        // Yorum için süre sınırı yok; istek düşünmesiz ve sınırlı uzunlukta gider.
        using var payload = JsonDocument.Parse(transport.Payloads[0]);
        Assert.Equal(220, payload.RootElement.GetProperty("options").GetProperty("num_predict").GetInt32());
        Assert.Equal(0, payload.RootElement.GetProperty("options").GetProperty("num_gpu").GetInt32());
    }

    [Fact]
    public async Task A_commentary_with_an_invented_number_is_never_shown()
    {
        using var transport = new ResponsesTransport(_ => Streamed("Stoklar ", "geçen aya göre ", "37 adet ", "azaldı ve devam edecek."));
        var client = new OllamaModelClient(Settings, new HttpClient(transport));
        var published = new List<AiChatResponse>();

        var result = await AiCommentary.Run(Work("Stok azalıyor mu?"), client, "", NullLogger.Instance, r => { published.Add(r); return Task.CompletedTask; }, Ct);

        Assert.Null(result.Commentary);
        Assert.False(result.CommentaryPending);
        Assert.DoesNotContain(published, p => p.Commentary?.Contains("37") == true);
    }

    [Fact]
    public async Task A_stopped_model_leaves_the_report_answer_untouched()
    {
        using var transport = new ResponsesTransport(_ => new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
        var client = new OllamaModelClient(Settings, new HttpClient(transport));
        var work = Work("Stok?");
        var result = await AiCommentary.Run(work, client, "", NullLogger.Instance, null, Ct);
        Assert.Null(result.Commentary);
        Assert.False(result.CommentaryPending);
        Assert.Equal(work.Response.Answer, result.Answer);
    }

    [Fact]
    public async Task An_advice_question_reads_more_reports_and_shows_them()
    {
        using var transport = new ResponsesTransport(_ => Streamed("Çelik vida ", "en çok satan ürün; ", "stoğunu artırmak ve ", "bu ürünü öne çıkarmak satışları destekler."));
        var client = new OllamaModelClient(Settings, new HttpClient(transport));
        var read = new List<string>();
        var work = Work("Satışlarımızı artırmak için ne önerirsin?") with { Advice = true };

        var result = await AiCommentary.Run(work, client, "", NullLogger.Instance, null, Ct, call => {
            read.Add(call.Name);
            AiToolRegistry.Validate(AiToolRegistry.Find(call.Name), call.Arguments);
            return Task.FromResult(new AiToolResult(call.Name, DateTimeOffset.UtcNow, null, null, "completed", "USD", call.Name == "get_top_products",
                new List<AiProduct> { new("Çelik vida", 120, 8837m, 19, 4) }));
        });

        Assert.Contains("get_top_products", read);
        Assert.Contains("get_stock_risk", read);
        Assert.Equal(new[] { "get_low_stock_products", "get_top_products" }, result.Facts!.Select(f => f.Source).ToArray());
        Assert.NotNull(result.Commentary);
        using var payload = JsonDocument.Parse(transport.Payloads[0]);
        Assert.Contains("öneri", payload.RootElement.GetProperty("messages")[0].GetProperty("content").GetString());
    }

    [Fact]
    public async Task A_missing_commentary_model_falls_back_to_the_main_model()
    {
        using var transport = new ResponsesTransport(i => i == 1 ? new HttpResponseMessage(System.Net.HttpStatusCode.NotFound) : Streamed("Tamam ", "oldu."));
        var settings = new AiAssistantOptions { Enabled = true, Provider = "Ollama", AllowDevelopmentMock = true, Model = "qwen3:1.7b", CommentaryModel = "qwen3.5:4b", TimeoutSeconds = 120 };
        var client = new OllamaModelClient(settings, new HttpClient(transport));
        var (text, _) = await client.Stream([new { role = "user", content = "Merhaba" }], _ => Task.CompletedTask, Ct);
        Assert.Equal("Tamam oldu.", text);
        Assert.Contains("qwen3.5:4b", transport.Payloads[0]);
        Assert.Contains("qwen3:1.7b", transport.Payloads[1]);
    }

    [Theory]
    [InlineData("Stok 12", "Stok")]
    [InlineData("Tek", "")]
    [InlineData("İki kelime ", "İki kelime")]
    public void Only_whole_words_are_shown_while_streaming(string text, string expected) => Assert.Equal(expected, AiCommentary.Settled(text));
}
