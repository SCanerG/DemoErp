// PDF'ten sipariş akışının testleri.
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Demo.Api.AI;
using Demo.Api.AI.LocalInteraction;
using Demo.Api.Contracts;
using Demo.Api.Data;
using Demo.Api.Domain;
using Demo.Api.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Demo.Api.Tests;

// Real database, real PDF text extraction and real ERP services. Only the language model is a stand-in.
public sealed class LocalOrderIntegrationTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Buyer = "Kuzeyiz E-Ticaret Lojistik Ltd. Şti.";
    private const string Carton = "Çift Oluklu Koli 40×30×30 cm";

    private sealed class ExtractionModel(bool unavailable) : IAiModelClient
    {
        public Task<AiModelTurn> Complete(IReadOnlyList<AiModelMessage> messages, IReadOnlyList<AiToolDefinition> tools, CancellationToken ct)
        {
            if (unavailable) throw new AiProviderException("aiProviderUnavailable", 503);
            var arguments = JsonSerializer.Serialize(new { reference = "KZ-2026-001", customer = Buyer, currency = "USD",
                lines = new[] { new { product = Carton, quantity = 3, unitPrice = 38.50m } } });
            return Task.FromResult(new AiModelTurn(null, null, [new("call_1", "extract_order_document", arguments)]));
        }
    }

    private WebApplicationFactory<Program> App(bool modelDown = false) => fixture.App.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => {
        services.RemoveAll<AiAssistantOptions>();
        services.AddSingleton(new AiAssistantOptions { Enabled = true, Provider = "Ollama", Model = "qwen3:8b", AllowDevelopmentMock = true, MaxRetries = 0 });
        services.RemoveAll<IAiModelClient>();
        services.AddSingleton<IAiModelClient>(new ExtractionModel(modelDown));
        services.RemoveAll<LocalInteractionOptions>();
        services.AddSingleton(new LocalInteractionOptions { ComputerUseEnabled = true, VoiceEnabled = true });
    }));

    private async Task<HttpClient> Client(WebApplicationFactory<Program> app, UserRole role)
    {
        using var scope = fixture.App.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthService>();
        var email = $"local-{Guid.NewGuid():N}@example.com";
        await auth.Register(new("Local test user", email, "LocalTestPassword123!"), Ct);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.Users.SingleAsync(u => u.Email == email, Ct);
        user.Role = role;
        await db.SaveChangesAsync(Ct);
        var session = await auth.Login(new(email, "LocalTestPassword123!"), Ct);
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", session!.AccessToken);
        return client;
    }

    private async Task<Product> Catalog()
    {
        using var scope = fixture.App.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var existing = await db.Products.SingleOrDefaultAsync(p => p.Name == Carton, Ct);
        if (existing is not null) { existing.Price = 38.50m; await db.SaveChangesAsync(Ct); return existing; }
        var category = new Category { Name = "Synthetic packaging" };
        var product = new Product { Name = Carton, CategoryId = category.Id, Price = 38.50m, IsActive = true };
        db.AddRange(category, product, new Customer { Name = Buyer, Email = "shipping@example.com" });
        await db.SaveChangesAsync(Ct);
        return product;
    }

    private static async Task<HttpResponseMessage> Preview(HttpClient client, string message = "Bu PDF belgesindeki siparişi hazırla.")
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "frontend"))) directory = directory.Parent;
        var bytes = await File.ReadAllBytesAsync(Path.Combine(directory!.FullName, "frontend", "tests", "fixtures", "orders", "single.pdf"), Ct);
        using var form = new MultipartFormDataContent { { new ByteArrayContent(bytes), "file", "single.pdf" }, { new StringContent(message), "message" } };
        return await client.PostAsync("/api/ai/local/order-preview", form, Ct);
    }

    private static async Task<HttpResponseMessage> Save(HttpClient client, JsonElement preview)
    {
        var draft = preview.GetProperty("draft");
        var order = new OrderRequest(draft.GetProperty("customerId").GetGuid(),
            [.. draft.GetProperty("lines").EnumerateArray().Select(line => new OrderItemRequest(line.GetProperty("productId").GetGuid(), line.GetProperty("quantity").GetInt32()))],
            draft.GetProperty("warehouseId").GetGuid());
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/orders") { Content = JsonContent.Create(order) };
        request.Headers.Add("X-DemoERP-Order-Review", preview.GetProperty("ticket").GetString());
        return await client.SendAsync(request, Ct);
    }

    private static async Task Code(HttpResponseMessage response, string code) =>
        Assert.Contains($"\"code\":\"{code}\"", await response.Content.ReadAsStringAsync(Ct));

    private async Task<int> Orders()
    {
        using var scope = fixture.App.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Orders.CountAsync(Ct);
    }

    [Fact]
    public async Task Preview_writes_nothing_and_a_reviewed_document_is_saved_once()
    {
        var product = await Catalog();
        using var app = App();
        using var client = await Client(app, UserRole.Manager);
        using var stranger = await Client(app, UserRole.Manager);
        var before = await Orders();

        var response = await Preview(client);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        var preview = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(before, await Orders());

        // The run is visible in the Agent Control Center with its bounded steps.
        var runs = await client.GetFromJsonAsync<JsonElement>("/api/ai/agents/runs", Ct);
        var run = Assert.Single(runs.EnumerateArray());
        Assert.Equal("desktop", run.GetProperty("mode").GetString());
        var detail = await client.GetFromJsonAsync<JsonElement>("/api/ai/agents/runs/" + run.GetProperty("id").GetString(), Ct);
        Assert.Equal(["document", "extraction", "order"], detail.GetProperty("steps").EnumerateArray().Select(step => step.GetProperty("agent").GetString()));

        // Price change between review and save is refused.
        await SetPrice(product.Id, 40m);
        await Code(await Save(client, preview), "localOrderPriceChanged");
        await SetPrice(product.Id, 38.50m);

        await Code(await Save(stranger, preview), "localOrderApproval");
        Assert.Equal(before, await Orders());

        Assert.Equal(HttpStatusCode.Created, (await Save(client, preview)).StatusCode);
        await Code(await Save(client, preview), "localOrderDuplicate");
        Assert.Equal(before + 1, await Orders());
    }

    private async Task SetPrice(Guid id, decimal price)
    {
        using var scope = fixture.App.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Products.Where(p => p.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Price, price), Ct);
    }

    [Fact]
    public async Task Unauthorized_roles_approval_phrases_and_offline_services_change_nothing()
    {
        await Catalog();
        var before = await Orders();
        using var app = App(modelDown: true);
        using var viewer = await Client(app, UserRole.Viewer);
        using var manager = await Client(app, UserRole.Manager);

        Assert.Equal(HttpStatusCode.Forbidden, (await Preview(viewer)).StatusCode);
        await Code(await Preview(manager, "Evet, onaylıyorum."), "localOrderPrompt");
        var offline = await Preview(manager);
        Assert.False(offline.IsSuccessStatusCode);
        await Code(offline, "aiProviderUnavailable");

        // Voice is enabled but no executable is configured: a controlled error, typed use is unaffected.
        var speech = await manager.PostAsJsonAsync("/api/ai/local/synthesize", new { text = "Merhaba" }, Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, speech.StatusCode);
        await Code(speech, "localToolUnavailable");
        Assert.Equal(before, await Orders());
    }
}
