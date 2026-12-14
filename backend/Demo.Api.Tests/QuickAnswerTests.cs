// "Önce rakam" testleri: hazır rakamlar, takvime göre karşılaştırma, tek cümlelik cevap ve /api/ai/quick.
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Demo.Api.AI;
using Demo.Api.Services;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;

namespace Demo.Api.Tests;

public sealed class QuickAnswerTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly TimeSpan Istanbul = TimeSpan.FromHours(3);
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 8, 30, 0, TimeSpan.Zero); // Perşembe 11:30, İstanbul

    [Fact]
    public void This_month_is_compared_with_the_same_days_of_last_month()
    {
        var period = AiComparison.Previous(new(2026, 12, 1, 0, 0, 0, Istanbul), new(2026, 12, 11, 11, 30, 0, Istanbul));
        Assert.Equal(AiComparisonKind.Month, period.Kind);
        Assert.False(period.Full);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 0, 0, 0, Istanbul), period.Start);
        Assert.Equal(new DateTimeOffset(2026, 11, 11, 11, 30, 0, Istanbul), period.End);
        Assert.Equal("geçen ayın aynı günlerine göre", AiComparison.Label(period, "tr"));
    }

    [Fact]
    public void Other_calendar_periods_compare_like_for_like()
    {
        var today = AiComparison.Previous(new(2026, 12, 11, 0, 0, 0, Istanbul), new(2026, 12, 11, 11, 30, 0, Istanbul));
        Assert.Equal((AiComparisonKind.Day, new DateTimeOffset(2026, 12, 10, 0, 0, 0, Istanbul), new DateTimeOffset(2026, 12, 10, 11, 30, 0, Istanbul)), (today.Kind, today.Start, today.End));
        var lastMonth = AiComparison.Previous(new(2026, 11, 1, 0, 0, 0, Istanbul), new(2026, 12, 1, 0, 0, 0, Istanbul));
        Assert.Equal((AiComparisonKind.Month, true, new DateTimeOffset(2026, 10, 1, 0, 0, 0, Istanbul), new DateTimeOffset(2026, 11, 1, 0, 0, 0, Istanbul)),
            (lastMonth.Kind, lastMonth.Full, lastMonth.Start, lastMonth.End));
        // 31 Mart'a kadar olan dönem Şubat'ın sonuna (28'i) kadar karşılaştırılır, Mart'a taşmaz.
        var march = AiComparison.Previous(new(2026, 3, 1, 0, 0, 0, Istanbul), new(2026, 3, 31, 12, 0, 0, Istanbul));
        Assert.True(march.End <= new DateTimeOffset(2026, 3, 1, 0, 0, 0, Istanbul));
        var week = AiComparison.Previous(new(2026, 12, 7, 0, 0, 0, Istanbul), new(2026, 12, 11, 11, 30, 0, Istanbul));
        Assert.Equal((AiComparisonKind.Week, new DateTimeOffset(2026, 11, 30, 0, 0, 0, Istanbul)), (week.Kind, week.Start));
        var rolling = AiComparison.Previous(new(2026, 12, 4, 11, 30, 0, Istanbul), new(2026, 12, 11, 11, 30, 0, Istanbul));
        Assert.Equal((AiComparisonKind.Rolling, new DateTimeOffset(2026, 11, 27, 11, 30, 0, Istanbul), new DateTimeOffset(2026, 12, 4, 11, 30, 0, Istanbul)), (rolling.Kind, rolling.Start, rolling.End));
    }

    [Theory]
    [InlineData("Bu ay ne kadar satış yaptık ya", "get_sales_summary|this-month")]
    [InlineData("bugün ciro ne", "get_sales_summary|today")]
    [InlineData("geçen ay satışlar", "get_sales_summary|last-month")]
    [InlineData("satışlarımız nasıl", "get_sales_summary|default")]
    [InlineData("bu ay en çok satan ürünler", "get_top_products|this-month")]
    [InlineData("en iyi müşterimiz kim", "get_top_customers|default")]
    [InlineData("stokta olmayan ürünler", "get_out_of_stock_products|now")]
    [InlineData("onay bekleyen siparişler", "get_pending_orders|now")]
    public void Common_questions_have_a_snapshot_with_the_same_report_call(string question, string key)
    {
        var route = Assert.IsType<LocalRoute>(LocalIntentRouter.Match(question, Now));
        Assert.Equal(key, route.SnapshotKey);
        Assert.Contains(key, LocalIntentRouter.SnapshotKeys);
        Assert.Equal(route.Call.Name, LocalIntentRouter.ForSnapshot(key, Now).Name);
        Assert.Equal(route.Call.Arguments, LocalIntentRouter.ForSnapshot(key, Now).Arguments);
    }

    [Theory]
    [InlineData("son 7 gün satış")]
    [InlineData("Amerika siparişimiz ne kadar?")]
    public void Questions_without_a_snapshot_still_route_to_the_live_report(string question)
    {
        var route = Assert.IsType<LocalRoute>(LocalIntentRouter.Match(question, Now));
        Assert.Null(route.SnapshotKey);
    }

    [Fact]
    public void Sales_answer_leads_with_the_figure_and_the_comparison()
    {
        var start = new DateTimeOffset(2026, 12, 1, 0, 0, 0, Istanbul);
        var fact = new AiToolResult("get_sales_summary", Now, start, Now, "CompletedAt", "USD", true,
            new AiSalesComparison(new(2_412_345.50m, 45, 53_607.68m), new(2_233_650m, 40, 55_841.25m), 178_695.50m, 8m, start.AddMonths(-1), Now.AddMonths(-1), 0));
        var text = AiQuickAnswer.Compose([fact], "tr", "this-month");
        Assert.Equal("Bu ay 2.412.345,5 USD satış yaptık; 45 sipariş tamamlandı. Geçen ayın aynı günlerine göre %8 fazla (önceki dönem 2.233.650 USD).", text.Answer);
        Assert.Equal("Bu ay 2,4 milyon dolar satış yaptık. Geçen ayın aynı günlerine göre yüzde 8 fazla.", text.Spoken);
    }

    [Fact]
    public void No_sales_and_drops_are_said_plainly()
    {
        var start = new DateTimeOffset(2026, 12, 11, 0, 0, 0, Istanbul);
        var fact = new AiToolResult("get_sales_summary", Now, start, Now, "CompletedAt", "USD", true,
            new AiSalesComparison(new(0, 0, 0), new(12_500m, 3, 4166.67m), -12_500m, -100m, start.AddDays(-1), Now.AddDays(-1), 0));
        var text = AiQuickAnswer.Compose([fact], "tr", "today");
        Assert.Equal("Bugün tamamlanmış satış yok. Dünün aynı saatine göre yüzde 100 az.", text.Spoken);
        Assert.Contains("12.500 USD", text.Answer);
        Assert.Equal("12,5 bin dolar", AiQuickAnswer.Spoken(12_500m, true));
        Assert.Equal("4.560 dolar", AiQuickAnswer.Spoken(4_560.4m, true));
    }

    [Fact]
    public void A_snapshot_is_not_used_after_data_changes_after_midnight_or_when_old()
    {
        var store = new AiSnapshotStore { MaxAge = TimeSpan.FromMinutes(5) };
        var key = "get_sales_summary|today";
        var fact = new AiToolResult("get_sales_summary", Now, null, null, "", "USD", true, new AiSalesComparison(new(1, 1, 1), null, null, null, null, null, 0));
        var source = new AiSource("report", "get_sales_summary", "Sales", JsonSerializer.SerializeToElement(new { }), "/reports/sales");
        store.Put(new(key, LocalIntentRouter.PeriodStart(key, Now), fact, source, Now, AiSnapshotStore.Version));
        Assert.NotNull(store.Get(key, Now.AddMinutes(1)));
        Assert.Null(store.Get(key, Now.AddMinutes(6)));
        Assert.Null(store.Get(key, new DateTimeOffset(2026, 12, 12, 0, 1, 0, Istanbul))); // gece yarısı geçti
        AiSnapshotStore.MarkChanged();
        Assert.Null(store.Get(key, Now.AddMinutes(1)));
    }

    [Fact]
    public async Task Quick_endpoint_answers_from_the_snapshot_and_declines_otherwise()
    {
        using var app = fixture.App.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => {
            services.RemoveAll<AiAssistantOptions>();
            services.AddSingleton(new AiAssistantOptions { Enabled = true, Provider = "Ollama", Model = "qwen3:8b", AllowDevelopmentMock = true });
        }));
        using var scope = app.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthService>();
        var email = $"quick-{Guid.NewGuid():N}@example.com";
        await auth.Register(new("Quick user", email, "QuickAnswerPassword123!"), Ct);
        var session = await auth.Login(new(email, "QuickAnswerPassword123!"), Ct);
        using var client = app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/ai/quick", new { message = "Bu ay ne kadar satış yaptık?" }, Ct)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", session!.AccessToken);

        var store = app.Services.GetRequiredService<AiSnapshotStore>();
        // Paralel çalışan diğer testler sipariş/stok kaydettikçe hazır rakamlar (bilerek) geçersiz olur; birkaç kez denenir.
        HttpResponseMessage response = null!;
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var count = await AiSnapshotRefresher.Refresh(scope.ServiceProvider.GetRequiredService<AiToolExecutor>(), store, DateTimeOffset.UtcNow, NullLogger.Instance, Ct);
            Assert.Equal(LocalIntentRouter.SnapshotKeys.Count, count);
            response = await client.PostAsJsonAsync("/api/ai/quick", new { message = "Bu ay ne kadar satış yaptık?", language = "tr" }, Ct);
            if (response.StatusCode == HttpStatusCode.OK) break;
        }
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.StartsWith("Bu ay", body.GetProperty("spoken").GetString());
        Assert.Equal("snapshot", body.GetProperty("responseKind").GetString());
        Assert.Equal("get_sales_summary", body.GetProperty("facts")[0].GetProperty("source").GetString());
        // Yorum isteyen veya hazır rakamı olmayan soru normal yoldan sorulur.
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/ai/quick", new { message = "Satışları artırmak için ne önerirsin?", language = "tr" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/ai/quick", new { message = "Merhaba", language = "tr" }, Ct)).StatusCode);
    }
}
