// "Önce rakam": kelime kuralıyla bulunan raporun sonucunu tek, konuşma diline uygun cümleye çevirir.
// Answer ekranda yazılı gösterilir (tam rakam); Spoken telefonda sesli okunur (yuvarlanmış, kısa).
// Model kullanılmaz; her sayı doğrudan rapor verisinden gelir.
using System.Globalization;

namespace Demo.Api.AI;

public sealed record AiQuickText(string Answer, string Spoken);

public static class AiQuickAnswer
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-US");

    // period: LocalIntentRouter dönem adı ("this-month" gibi); bilinmiyorsa "seçili dönem" denir.
    public static AiQuickText Compose(IReadOnlyList<AiToolResult> facts, string language, string? period)
    {
        var parts = facts.Select(f => One(f, language, period)).ToList();
        if (parts.Count == 0) return new(AiTrustedSummary.Plain(facts, language), AiTrustedSummary.Plain(facts, language));
        return new(string.Join("\n\n", parts.Select(p => p.Answer)), string.Join(" ", parts.Select(p => p.Spoken)));
    }

    private static AiQuickText One(AiToolResult fact, string language, string? period)
    {
        var tr = language == "tr";
        var c = tr ? Tr : En;
        var label = Label(period, tr);
        string Exact(decimal value) => value.ToString("#,0.##", c);
        switch (fact.Data)
        {
            case AiSalesComparison s:
                return Sales(s, fact, label, tr);
            case List<AiProduct> products when products.Count == 0:
                return Same(tr ? $"{label} satılan ürün yok." : $"{label}, no products were sold.");
            case List<AiProduct> products:
            {
                var top = products[0];
                var others = products.Skip(1).Take(2).Select(p => p.Product).ToList();
                var answer = tr ? $"{label} en çok satan ürün {top.Product}: {Exact(top.QuantitySold)} adet, {Exact(top.SalesValue)} USD."
                    : $"{label}, the best-selling product is {top.Product}: {Exact(top.QuantitySold)} units, {Exact(top.SalesValue)} USD.";
                if (others.Count > 0) answer += tr ? $" Ardından {string.Join(" ve ", others)} geliyor." : $" Next come {string.Join(" and ", others)}.";
                return new(answer, tr ? $"{label} en çok satan ürün {top.Product}, {Spoken(top.SalesValue, tr)}." : $"{label}, the best seller is {top.Product}, {Spoken(top.SalesValue, tr)}.");
            }
            case List<AiCustomer> customers when customers.Count == 0:
                return Same(tr ? $"{label} satış yapılan müşteri yok." : $"{label}, there were no customer sales.");
            case List<AiCustomer> customers:
            {
                var top = customers[0];
                return new(tr ? $"{label} en çok alım yapan müşteri {top.Customer}: {top.CompletedOrders} sipariş, {Exact(top.SalesValue)} USD."
                        : $"{label}, the top customer is {top.Customer}: {top.CompletedOrders} orders, {Exact(top.SalesValue)} USD.",
                    tr ? $"{label} en büyük müşteri {top.CompletedOrders} siparişle {Spoken(top.SalesValue, tr)} alım yaptı."
                        : $"{label}, the top customer bought {Spoken(top.SalesValue, tr)} in {top.CompletedOrders} orders.");
            }
            case List<AiStock> rows when fact.Source == "get_out_of_stock_products":
                if (rows.Count == 0) return Same(tr ? "Stoğu tükenen ürün yok." : "No products are out of stock.");
                return new(tr ? $"Stoğu tükenen ürünler{(rows.Count >= 5 ? " (ilk 5)" : "")}: {string.Join(", ", rows.Select(r => r.Product))}."
                        : $"Out-of-stock products{(rows.Count >= 5 ? " (first 5)" : "")}: {string.Join(", ", rows.Select(r => r.Product))}.",
                    tr ? $"Stoğu tükenen ürünler: {string.Join(", ", rows.Take(3).Select(r => r.Product))}." : $"Out of stock: {string.Join(", ", rows.Take(3).Select(r => r.Product))}.");
            case List<AiStock> rows:
                if (rows.Count == 0) return Same(tr ? "Düşük stokta ürün yok." : "No products are low on stock.");
                return new(tr ? $"Stoğu en düşük ürünler: {string.Join(", ", rows.Select(r => $"{r.Product} ({r.QuantityOnHand} adet, en az {r.MinimumStockLevel})"))}."
                        : $"Lowest stock: {string.Join(", ", rows.Select(r => $"{r.Product} ({r.QuantityOnHand} units, minimum {r.MinimumStockLevel})"))}.",
                    tr ? $"Stoğu azalan ürünler: {string.Join(", ", rows.Take(3).Select(r => $"{r.Product} {r.QuantityOnHand} adet"))}."
                        : $"Low on stock: {string.Join(", ", rows.Take(3).Select(r => $"{r.Product} {r.QuantityOnHand} units"))}.");
            default:
                // Diğer raporlar (stok özeti, bekleyen sipariş, ülke siparişleri) zaten tek cümledir.
                var plain = AiTrustedSummary.Plain([fact], language);
                return Same(plain);
        }
    }

    private static AiQuickText Same(string text) => new(text, text);

    private static AiQuickText Sales(AiSalesComparison s, AiToolResult fact, string label, bool tr)
    {
        var c = tr ? Tr : En;
        string Exact(decimal value) => value.ToString("#,0.##", c);
        var comparison = fact.StartDate is { } start && fact.EndDate is { } end ? AiComparison.Label(AiComparison.Previous(start, end), tr ? "tr" : "en") : null;
        string answer, spoken;
        if (s.Current.CompletedOrders == 0)
        {
            answer = spoken = tr ? $"{label} tamamlanmış satış yok." : $"{label}, there were no completed sales.";
        }
        else
        {
            answer = tr ? $"{label} {Exact(s.Current.Sales)} USD satış yaptık; {s.Current.CompletedOrders} sipariş tamamlandı."
                : $"{label}, sales were {Exact(s.Current.Sales)} USD from {s.Current.CompletedOrders} completed orders.";
            spoken = tr ? $"{label} {Spoken(s.Current.Sales, tr)} satış yaptık." : $"{label}, sales were {Spoken(s.Current.Sales, tr)}.";
        }
        if (s.Previous is { } previous && comparison is not null)
        {
            var upper = char.ToUpper(comparison[0], c) + comparison[1..];
            if (s.ChangePercent is { } percent)
            {
                var direction = percent > 0 ? (tr ? "fazla" : "higher") : percent < 0 ? (tr ? "az" : "lower") : null;
                var rounded = Math.Abs(percent) < 10 ? decimal.Round(Math.Abs(percent), 1) : decimal.Round(Math.Abs(percent));
                if (direction is null)
                {
                    answer += tr ? $" {upper} aynı seviyede (önceki dönem {Exact(previous.Sales)} USD)." : $" Unchanged {comparison} (previous {Exact(previous.Sales)} USD).";
                    spoken += tr ? $" {upper} aynı seviyede." : $" Unchanged {comparison}.";
                }
                else
                {
                    answer += tr ? $" {upper} %{Math.Abs(percent).ToString("0.##", c)} {direction} (önceki dönem {Exact(previous.Sales)} USD)."
                        : $" {Math.Abs(percent).ToString("0.##", c)}% {direction} {comparison} (previous {Exact(previous.Sales)} USD).";
                    spoken += tr ? $" {upper} yüzde {rounded.ToString("0.#", c)} {direction}." : $" {rounded.ToString("0.#", c)} percent {direction} {comparison}.";
                }
            }
            else if (previous.CompletedOrders == 0 && s.Current.CompletedOrders > 0)
            {
                var none = tr ? " Önceki dönemde satış yoktu." : " There were no sales in the previous period.";
                answer += none; spoken += none;
            }
        }
        if (s.ExcludedLegacyOrders > 0)
            answer += tr ? $" Tamamlanma tarihi olmayan {s.ExcludedLegacyOrders} eski sipariş hesaba katılmadı." : $" {s.ExcludedLegacyOrders} legacy orders without a completion date were excluded.";
        return new(answer, spoken);
    }

    // Sesli okumada uzun rakam yerine yuvarlanmış tutar: "2,4 milyon dolar", "12,3 bin dolar".
    public static string Spoken(decimal value, bool tr)
    {
        var c = tr ? Tr : En;
        var a = Math.Abs(value);
        if (a >= 1_000_000m) return (value / 1_000_000m).ToString("0.#", c) + (tr ? " milyon dolar" : " million dollars");
        if (a >= 10_000m) return (value / 1_000m).ToString("0.#", c) + (tr ? " bin dolar" : " thousand dollars");
        return decimal.Round(value).ToString("#,0", c) + (tr ? " dolar" : " dollars");
    }

    private static string Label(string? period, bool tr) => (period, tr) switch
    {
        ("today", true) => "Bugün", ("today", false) => "Today",
        ("yesterday", true) => "Dün", ("yesterday", false) => "Yesterday",
        ("this-week", true) => "Bu hafta", ("this-week", false) => "This week",
        ("this-month", true) => "Bu ay", ("this-month", false) => "This month",
        ("last-month", true) => "Geçen ay", ("last-month", false) => "Last month",
        ("this-year", true) => "Bu yıl", ("this-year", false) => "This year",
        ("last-year", true) => "Geçen yıl", ("last-year", false) => "Last year",
        ("default", true) => "Son 30 günde", ("default", false) => "In the last 30 days",
        (_, true) => "Seçili dönemde", _ => "In the selected period"
    };
}
