// Yerel canlı sohbetin kelime kuralları ve CPU/GPU seçiminin testleri.
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Demo.Api.AI;
using Demo.Api.Data;
using Demo.Api.Domain;
using Demo.Api.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Demo.Api.Tests;

public sealed class LocalChatTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero); // 11:00 in Istanbul

    [Theory]
    [InlineData("Bu ay ne kadar satış yaptık?", "get_sales_summary", "\"startDate\":\"2026-12-01T00:00:00+03:00\"")]
    [InlineData("Geçen ay satışlarımız ne kadar", "get_sales_summary", "\"endDate\":\"2026-12-01T00:00:00+03:00\"")]
    [InlineData("son 7 gün ciromuz", "get_sales_summary", "\"startDate\":\"2026-11-30T11:00:00+03:00\"")]
    [InlineData("Amerika siparişimiz ne kadar?", "get_open_orders_by_destination", "\"destination\":\"amerika\"")]
    [InlineData("ABD'ye gidecek siparişler", "get_open_orders_by_destination", "\"destination\":\"abd\"")]
    [InlineData("Ankaraya gönderilecek siparişler", "get_open_orders_by_destination", "\"destination\":\"ankara\"")]
    [InlineData("Bekleyen siparişler hangileri", "get_pending_orders", "\"limit\":5")]
    [InlineData("Hangi ürünlerin stoğu azalıyor?", "get_low_stock_products", "\"limit\":5")]
    [InlineData("Stokta olmayan ürünler", "get_out_of_stock_products", "\"limit\":5")]
    [InlineData("Stok durumu nedir", "get_inventory_overview", "{}")]
    [InlineData("En çok satan ürünler", "get_top_products", "\"limit\":5")]
    public void Common_Turkish_questions_map_to_one_valid_report(string question, string tool, string fragment)
    {
        var call = Assert.IsType<AiToolCall>(LocalIntentRouter.Route(question, Now));
        Assert.Equal(tool, call.Name);
        Assert.Contains(fragment, call.Arguments);
        AiToolRegistry.Validate(AiToolRegistry.Find(call.Name), call.Arguments);
    }

    [Theory]
    [InlineData("Merhaba, nasılsın?")]
    [InlineData("Yeni sipariş oluştur")]
    public void Anything_else_still_goes_to_the_model(string question) => Assert.Null(LocalIntentRouter.Route(question, Now));

    [Fact]
    public async Task A_failing_graphics_card_Ollama_falls_back_to_the_processor()
    {
        using var transport = new ResponsesTransport(i => i == 1 ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : ResponsesTransport.Json("{\"done\":true,\"done_reason\":\"stop\",\"prompt_eval_count\":5,\"eval_count\":5,\"message\":{\"role\":\"assistant\",\"content\":\"{\\\"answer\\\":\\\"Tamam.\\\",\\\"language\\\":\\\"tr\\\"}\"}}"));
        using var http = new HttpClient(transport);
        var client = new OllamaModelClient(new AiAssistantOptions { Enabled = true, Provider = "Ollama", AllowDevelopmentMock = true, Model = "qwen3:8b", TimeoutSeconds = 120,
            OllamaGpuEndpoint = "http://host.docker.internal:11434" }, http);
        OllamaCompute.Current = "gpu";
        try {
            await client.Complete([new("user", "Merhaba")], [], Ct);
            Assert.Equal("cpu", OllamaCompute.Choice!.Used);
        } finally { OllamaCompute.Current = null; }
        Assert.Equal(2, transport.Calls);
        Assert.Equal("http://127.0.0.1:11434/api/chat", transport.Endpoint!.ToString());
        using var retry = JsonDocument.Parse(transport.Payloads[1]);
        Assert.Equal(0, retry.RootElement.GetProperty("options").GetProperty("num_gpu").GetInt32());
    }

    private sealed class NoModel : IAiModelClient
    {
        public int Calls;
        public Task<AiModelTurn> Complete(IReadOnlyList<AiModelMessage> messages, IReadOnlyList<AiToolDefinition> tools, CancellationToken ct)
        { Calls++; throw new InvalidOperationException("The fast path must not call the model."); }
    }

    [Fact]
    public async Task A_recognised_spoken_question_is_answered_from_the_report_without_a_model_call()
    {
        var model = new NoModel();
        using var app = fixture.App.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => {
            services.RemoveAll<AiAssistantOptions>();
            services.AddSingleton(new AiAssistantOptions { Enabled = true, Provider = "Ollama", Model = "qwen3:8b", AllowDevelopmentMock = true });
            services.RemoveAll<IAiModelClient>();
            services.AddSingleton<IAiModelClient>(model);
        }));
        using var scope = fixture.App.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthService>();
        var email = $"chat-{Guid.NewGuid():N}@example.com";
        await auth.Register(new("Local chat user", email, "LocalChatPassword123!"), Ct);
        var session = await auth.Login(new(email, "LocalChatPassword123!"), Ct);
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", session!.AccessToken);

        var response = await client.PostAsJsonAsync("/api/ai/chat", new { message = "Bu ay ne kadar satış yaptık?", language = "tr", compute = "cpu" }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(0, model.Calls);
        Assert.Equal("deterministic", body.GetProperty("responseKind").GetString());
        Assert.Equal("get_sales_summary", body.GetProperty("facts")[0].GetProperty("source").GetString());
        // "Önce rakam": dönem adıyla başlayan cevap ve telefonda sesli okunacak kısa cümle.
        Assert.StartsWith("Bu ay", body.GetProperty("answer").GetString());
        Assert.StartsWith("Bu ay", body.GetProperty("spoken").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/ai/chat", new { message = "Satış", language = "tr", compute = "quantum" }, Ct)).StatusCode);
    }
}
