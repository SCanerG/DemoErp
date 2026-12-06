using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Demo.Api.AI;
using Demo.Api.AI.LocalInteraction;
using Demo.Api.Data;
using Demo.Api.Domain;
using Demo.Api.Errors;
using Demo.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Demo.Api.Tests;

public sealed class LiveVoiceTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Key = "test-only-gemini-key-0123456789";

    private static JsonElement Args(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Days_become_whole_Istanbul_days_and_missing_fields_get_safe_defaults()
    {
        var sales = AiToolRegistry.Find("get_sales_summary");
        var normalized = JsonDocument.Parse(GeminiLive.NormalizeArguments(sales, Args("""{"startDate":"2026-12-01","endDate":"2026-12-06"}"""))).RootElement;
        Assert.Equal("2026-12-01T00:00:00+03:00", normalized.GetProperty("startDate").GetString());
        Assert.Equal("2026-12-07T00:00:00+03:00", normalized.GetProperty("endDate").GetString());
        Assert.False(normalized.GetProperty("comparePrevious").GetBoolean());
        AiToolRegistry.Validate(sales, normalized.GetRawText());

        var top = JsonDocument.Parse(GeminiLive.NormalizeArguments(AiToolRegistry.Find("get_top_products"),
            Args("""{"startDate":"2026-12-01","limit":50,"extra":"ignored"}"""))).RootElement;
        Assert.Equal(JsonValueKind.Null, top.GetProperty("startDate").ValueKind); // one-sided range falls back to the default window
        Assert.Equal(10, top.GetProperty("limit").GetInt32());
        Assert.False(top.TryGetProperty("extra", out _));
        Assert.Equal("aiInvalidArguments", Assert.Throws<BusinessException>(() =>
            GeminiLive.NormalizeArguments(sales, Args("""{"startDate":"not a date","endDate":"2026-12-06"}"""))).Code);
    }

    [Fact]
    public void Setup_locks_Turkish_audio_transcripts_and_only_read_only_report_tools()
    {
        var setup = GeminiLive.Setup("gemini-4-live", new DateTimeOffset(2026, 12, 6, 21, 30, 0, TimeSpan.Zero));
        Assert.Equal("models/gemini-4-live", setup["model"]!.GetValue<string>());
        Assert.Equal("AUDIO", setup["generationConfig"]!["responseModalities"]![0]!.GetValue<string>());
        Assert.Equal("tr-TR", setup["generationConfig"]!["speechConfig"]!["languageCode"]!.GetValue<string>());
        Assert.NotNull(setup["inputAudioTranscription"]);
        Assert.NotNull(setup["outputAudioTranscription"]);
        Assert.Contains("2026-12-07", setup["systemInstruction"]!["parts"]![0]!["text"]!.GetValue<string>()); // already 7 December in Istanbul
        var names = setup["tools"]![0]!["functionDeclarations"]!.AsArray().Select(tool => tool!["name"]!.GetValue<string>()).ToList();
        Assert.Equal(AiToolRegistry.All.Select(tool => tool.Name).Order(), names.Order());
        Assert.All(AiToolRegistry.All, tool => Assert.Equal(AiToolAccess.ReadOnly, tool.Access));
    }

    private sealed class TokenServer : HttpMessageHandler
    {
        public string? Body { get; private set; }
        public string? Header { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Body = await request.Content!.ReadAsStringAsync(ct);
            Header = request.Headers.GetValues("x-goog-api-key").Single();
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { name = "auth_tokens/synthetic" }) };
        }
    }

    private WebApplicationFactory<Program> App(TokenServer server, bool key = true) => fixture.App.WithWebHostBuilder(builder => {
        builder.UseSetting("GEMINI_API_KEY", key ? Key : "");
        builder.ConfigureTestServices(services => {
            services.RemoveAll<LocalInteractionOptions>();
            services.AddSingleton(new LocalInteractionOptions { VoiceEnabled = true });
            services.AddHttpClient<GeminiLive>().ConfigurePrimaryHttpMessageHandler(() => server);
        });
    });

    private async Task<HttpClient> Client(WebApplicationFactory<Program> app, UserRole role)
    {
        using var scope = fixture.App.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthService>();
        var email = $"live-{Guid.NewGuid():N}@example.com";
        await auth.Register(new("Live test user", email, "LiveTestPassword123!"), Ct);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.Users.SingleAsync(u => u.Email == email, Ct);
        user.Role = role;
        await db.SaveChangesAsync(Ct);
        var session = await auth.Login(new(email, "LiveTestPassword123!"), Ct);
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", session!.AccessToken);
        return client;
    }

    [Fact]
    public async Task Managers_get_a_locked_token_and_report_facts_while_viewers_and_unconfigured_hosts_are_refused()
    {
        var server = new TokenServer();
        using var app = App(server);
        using var manager = await Client(app, UserRole.Manager);
        using var viewer = await Client(app, UserRole.Viewer);

        var status = await viewer.GetFromJsonAsync<JsonElement>("/api/ai/live/status", Ct);
        Assert.True(status.GetProperty("available").GetBoolean());
        Assert.False(status.GetProperty("allowed").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsync("/api/ai/live/session", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync("/api/ai/live/tool", new { name = "get_inventory_overview", args = new { } }, Ct)).StatusCode);

        var grant = await (await manager.PostAsync("/api/ai/live/session", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("auth_tokens/synthetic", grant.GetProperty("token").GetString());
        Assert.Equal(Key, server.Header);
        Assert.DoesNotContain(Key, server.Body);
        using (var sent = JsonDocument.Parse(server.Body!)) {
            Assert.Equal(1, sent.RootElement.GetProperty("uses").GetInt32());
            Assert.Contains("tools", sent.RootElement.GetProperty("fieldMask").GetString());
            Assert.Contains("systemInstruction", sent.RootElement.GetProperty("fieldMask").GetString());
        }

        var facts = await manager.PostAsJsonAsync("/api/ai/live/tool", new { name = "get_sales_summary", args = new { startDate = "2026-12-01", endDate = "2026-12-06" } }, Ct);
        Assert.Equal(HttpStatusCode.OK, facts.StatusCode);
        var body = await facts.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("get_sales_summary", body.GetProperty("source").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await manager.PostAsJsonAsync("/api/ai/live/tool", new { name = "delete_users", args = new { } }, Ct)).StatusCode);

        using var offline = App(new TokenServer(), key: false);
        using var unconfigured = await Client(offline, UserRole.Manager);
        var refused = await unconfigured.PostAsync("/api/ai/live/session", null, Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        Assert.Contains("geminiKeyMissing", await refused.Content.ReadAsStringAsync(Ct));
    }
}
