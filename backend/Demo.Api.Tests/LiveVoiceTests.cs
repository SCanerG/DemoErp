// Gemini Live oturumunun testleri.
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

    [Fact]
    public async Task Open_orders_are_found_by_destination_in_the_customer_address_with_country_synonyms()
    {
        using (var scope = fixture.App.Services.CreateScope()) {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var category = new Category { Name = "Export goods" };
            var product = new Product { Name = "Export carton " + Guid.NewGuid().ToString("N")[..6], CategoryId = category.Id, Price = 10, IsActive = true };
            var customer = new Customer { Name = "Synthetic US buyer", Address = "500 Market St, Austin, Texas, USA" };
            db.AddRange(category, product, customer);
            foreach (var (status, total) in new[] { (OrderStatus.Pending, 120m), (OrderStatus.Confirmed, 80m), (OrderStatus.Completed, 999m) })
                db.Orders.Add(new Order { WarehouseId = Guid.Parse("80000000-0000-0000-0000-000000000001"), OrderNumber = $"US-{Guid.NewGuid():N}"[..20], CustomerId = customer.Id,
                    Status = status, TotalAmount = total, Items = [new() { ProductId = product.Id, Quantity = 1, UnitPrice = total, LineTotal = total }] });
            await db.SaveChangesAsync(Ct);
        }
        using var app = App(new TokenServer());
        using var manager = await Client(app, UserRole.Manager);
        foreach (var destination in new[] { "Amerika", "ABD", "Texas" }) {
            var response = await manager.PostAsJsonAsync("/api/ai/live/tool", new { name = "get_open_orders_by_destination", args = new { destination, limit = 5 } }, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var data = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("data");
            Assert.Equal(2, data.GetProperty("totalOrders").GetInt32());
            Assert.Equal(200m, data.GetProperty("totalAmount").GetDecimal());
            Assert.DoesNotContain("Austin", data.GetRawText()); // no address or customer name leaves the API
        }
        var none = await manager.PostAsJsonAsync("/api/ai/live/tool", new { name = "get_open_orders_by_destination", args = new { destination = "Japonya" } }, Ct);
        Assert.Equal(0, (await none.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("data").GetProperty("totalOrders").GetInt32());
        Assert.Equal("aiInvalidArguments", Assert.Throws<BusinessException>(() => AiToolRegistry.Validate(AiToolRegistry.Find("get_open_orders_by_destination"), """{"destination":"x%'; drop","limit":5}""")).Code);
    }

    [Fact]
    public void A_local_model_may_omit_the_row_count_and_add_a_Turkish_case_suffix()
    {
        var canonical = OllamaReportingArguments.Canonicalize("get_open_orders_by_destination", """{"destination":"Amerika'ya"}""", AiToolRegistry.All, out var defaults);
        Assert.Equal("limit", defaults);
        var args = AiToolRegistry.Validate(AiToolRegistry.Find("get_open_orders_by_destination"), canonical);
        Assert.Equal(5, args.Limit);
        Assert.Contains("usa", ReportingService.DestinationTerms(args.Destination!));
        Assert.Null(OllamaReportingArguments.Canonicalize("get_top_products", "{}", AiToolRegistry.All, out var other) is var _ ? other : "unexpected");
    }
}
