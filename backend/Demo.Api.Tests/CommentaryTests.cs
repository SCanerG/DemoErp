// "Veri hemen, yorum ardından" testleri: önce veri yayınlanır, yorum akar, uydurma sayı içeren yorum gösterilmez.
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

    [Fact]
    public async Task The_data_is_published_first_and_a_verified_commentary_follows()
    {
        using var transport = new ResponsesTransport(_ => Streamed("Çelik vida ", "stoğu 4 adet ile ", "minimumun çok altında. ", "Önce bu ürün için sipariş vermek iyi olur."));
        var client = new OllamaModelClient(Settings, new HttpClient(transport));
        var published = new List<AiChatResponse>();
        var progress = new AiProgress { Publish = r => { published.Add(r); return Task.CompletedTask; } };
        var (response, facts) = Report();

        var (result, _) = await AiCommentary.Add(response, "Hangi ürünlerin stoğu azalıyor?", facts, client, progress, "", NullLogger.Instance, Ct);

        Assert.True(published[0].CommentaryPending);
        Assert.Null(published[0].Commentary);
        Assert.Equal(facts, published[0].Facts);
        Assert.False(result.CommentaryPending);
        Assert.Equal("Çelik vida stoğu 4 adet ile minimumun çok altında. Önce bu ürün için sipariş vermek iyi olur.", result.Commentary);
        Assert.Equal(response.Answer, result.Answer);
    }

    [Fact]
    public async Task A_commentary_with_an_invented_number_is_never_shown()
    {
        using var transport = new ResponsesTransport(_ => Streamed("Stoklar ", "geçen aya göre ", "37 adet ", "azaldı ve devam edecek."));
        var client = new OllamaModelClient(Settings, new HttpClient(transport));
        var published = new List<AiChatResponse>();
        var progress = new AiProgress { Publish = r => { published.Add(r); return Task.CompletedTask; } };
        var (response, facts) = Report();

        var (result, _) = await AiCommentary.Add(response, "Stok azalıyor mu?", facts, client, progress, "", NullLogger.Instance, Ct);

        Assert.Null(result.Commentary);
        Assert.DoesNotContain(published, p => p.Commentary?.Contains("37") == true);
    }

    [Fact]
    public async Task A_stopped_model_leaves_the_report_answer_untouched()
    {
        using var transport = new ResponsesTransport(_ => new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
        var client = new OllamaModelClient(Settings, new HttpClient(transport));
        var (response, facts) = Report();
        var (result, _) = await AiCommentary.Add(response, "Stok?", facts, client, null, "", NullLogger.Instance, Ct);
        Assert.Null(result.Commentary);
        Assert.Equal(response.Answer, result.Answer);
    }

    [Theory]
    [InlineData("Stok 12", "Stok")]
    [InlineData("Tek", "")]
    [InlineData("İki kelime ", "İki kelime")]
    public void Only_whole_words_are_shown_while_streaming(string text, string expected) => Assert.Equal(expected, AiCommentary.Settled(text));
}
