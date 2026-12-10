// Kelimeye göre hızlı cevap: sık sorulan Türkçe sorular model kullanmadan tek bir rapora eşlenir.
// Yeni ifade eklerken kelimeyi küçük harfle ve Türkçe karaktersiz yazın (örnek: "tuken").
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Demo.Api.AI;

// Fast path for the local Live chat: common Turkish questions are mapped to one read-only report without a model call.
// Anything not recognised here still goes to the model. Only report tools are produced; never a write.
public static partial class LocalIntentRouter
{
    private static readonly TimeSpan Istanbul = TimeSpan.FromHours(3);
    private static readonly string[] Countries = ["amerika", "abd", "usa", "almanya", "germany", "ingiltere", "fransa", "france", "hollanda", "italya", "ispanya", "turkiye"];
    private static readonly string[] Cities = ["istanbul", "ankara", "izmir", "bursa", "antalya", "konya", "kocaeli", "gebze", "tekirdag", "cerkezkoy", "eskisehir", "adana", "gaziantep", "kayseri", "mersin", "samsun", "trabzon", "tuzla"];
    private static readonly string[] Suffixes = ["daki", "deki", "taki", "teki", "dan", "den", "tan", "ten", "nin", "nun", "ya", "ye", "da", "de", "ta", "te", "a", "e"];

    // Kurallar yukarıdan aşağıya denenir ve ilk uyan kazanır. Hiçbiri uymazsa null döner ve soru modele gider.
    public static AiToolCall? Route(string text, DateTimeOffset now)
    {
        var s = Fold(text);
        if (s.Length is < 3 or > 300) return null;
        var orders = s.Contains("siparis") || s.Contains("sevk") || s.Contains("gonder");
        if (orders && Place(s) is { } place)
            return Call("get_open_orders_by_destination", $$"""{"destination":"{{place}}","limit":5}""");
        if (orders && (s.Contains("bekleyen") || s.Contains("onay bekl") || s.Contains("beklemede")))
            return Call("get_pending_orders", """{"limit":5}""");
        var (start, end) = Period(s, now);
        var dates = start is null ? "\"startDate\":null,\"endDate\":null" : $"\"startDate\":\"{start}\",\"endDate\":\"{end}\"";
        if (s.Contains("en cok sat") || s.Contains("en iyi satan") || s.Contains("cok satan"))
            return Call("get_top_products", "{" + dates + ",\"limit\":5}");
        if (s.Contains("musteri") && (s.Contains("en cok") || s.Contains("en iyi") || s.Contains("en buyuk")))
            return Call("get_top_customers", "{" + dates + ",\"limit\":5}");
        if (s.Contains("satis") || s.Contains("sattik") || s.Contains("satmisiz") || s.Contains("ciro") || s.Contains("hasilat"))
            // Önceki eşit dönemle karşılaştırma da okunur: tabloda değişim görünür, yorum dayanaksız "azalmış olabilir" demez.
            return Call("get_sales_summary", "{" + dates + ",\"comparePrevious\":true}");
        if (s.Contains("stok") || s.Contains("stog")) {
            if (s.Contains("tuken") || s.Contains("stokta olmayan") || s.Contains("stoksuz") || s.Contains("sifir"))
                return Call("get_out_of_stock_products", """{"limit":5}""");
            if (s.Contains("dusuk") || s.Contains("azal") || s.Contains("kritik") || s.Contains("bitmek") || s.Contains("az kal"))
                return Call("get_low_stock_products", """{"limit":5}""");
            return Call("get_inventory_overview", "{}");
        }
        return null;
    }

    private static AiToolCall Call(string name, string args) => new("local_" + Guid.NewGuid().ToString("N"), name, args);

    // Cümlede ülke veya şehir adı arar; "Ankara'ya" gibi ekli yazımları da tanır.
    private static string? Place(string s)
    {
        foreach (var word in Word().Matches(s).Select(m => m.Value)) {
            foreach (var candidate in Suffixes.Select(x => word.EndsWith(x) && word.Length - x.Length >= 3 ? word[..^x.Length] : null).Prepend(word)) {
                if (candidate is null) continue;
                if (Countries.Contains(candidate) || Cities.Contains(candidate)) return candidate;
            }
        }
        return null;
    }

    // "Bu ay", "geçen ay", "bugün", "son N gün" gibi ifadeleri İstanbul saatine göre tarih aralığına çevirir.
    private static (string? Start, string? End) Period(string s, DateTimeOffset now)
    {
        var local = now.ToOffset(Istanbul);
        var today = new DateTimeOffset(local.Year, local.Month, local.Day, 0, 0, 0, Istanbul);
        var month = new DateTimeOffset(local.Year, local.Month, 1, 0, 0, 0, Istanbul);
        DateTimeOffset? start = null, end = null;
        if (LastDays().Match(s) is { Success: true } days && int.TryParse(days.Groups[1].Value, out var n) && n is >= 1 and <= 365) { start = local.AddDays(-n); end = local; }
        else if (s.Contains("gecen ay") || s.Contains("onceki ay")) { start = month.AddMonths(-1); end = month; }
        else if (BuAy().IsMatch(s)) { start = month; end = local; }
        else if (s.Contains("bu hafta")) { start = today.AddDays(-(((int)local.DayOfWeek + 6) % 7)); end = local; }
        else if (s.Contains("bugun")) { start = today; end = local; }
        else if (s.Contains("dun")) { start = today.AddDays(-1); end = today; }
        else if (s.Contains("gecen yil") || s.Contains("gecen sene")) { start = new(local.Year - 1, 1, 1, 0, 0, 0, Istanbul); end = new(local.Year, 1, 1, 0, 0, 0, Istanbul); }
        else if (s.Contains("bu yil") || s.Contains("bu sene")) { start = new(local.Year, 1, 1, 0, 0, 0, Istanbul); end = local; }
        if (start is null || end is null || end <= start) return (null, null);
        return (Iso(start.Value), Iso(end.Value));
    }

    private static string Iso(DateTimeOffset value) => value.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);

    // Lower case and Turkish letters folded to ASCII, so transcription variants still match.
    // Eşleştirme için metni küçük harfe çevirip Türkçe karakterleri sadeleştirir.
    internal static string Fold(string text)
    {
        var lower = text.ToLower(CultureInfo.GetCultureInfo("tr-TR"));
        var builder = new StringBuilder(lower.Length);
        foreach (var c in lower) builder.Append(c switch { 'ç' => 'c', 'ğ' => 'g', 'ı' => 'i', 'ö' => 'o', 'ş' => 's', 'ü' => 'u', 'â' => 'a', 'î' => 'i', 'û' => 'u', '’' or '\'' => ' ', _ => c });
        return Spaces().Replace(builder.ToString(), " ").Trim();
    }

    [GeneratedRegex(@"\p{L}+")] private static partial Regex Word();
    [GeneratedRegex(@"son (\d{1,3}) gun")] private static partial Regex LastDays();
    [GeneratedRegex(@"\bbu ay(\b|ki|daki|in)")] private static partial Regex BuAy();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}
