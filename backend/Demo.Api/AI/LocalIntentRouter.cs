// Kelimeye göre hızlı cevap: sık sorulan Türkçe sorular model kullanmadan tek bir rapora eşlenir.
// Yeni ifade eklerken kelimeyi küçük harfle ve Türkçe karaktersiz yazın (örnek: "tuken").
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Demo.Api.AI;

// Kelime kuralının sonucu: çalıştırılacak rapor ve (varsa) hazır rakam anahtarı.
public sealed record LocalRoute(AiToolCall Call, string? SnapshotKey);

// Fast path for the local Live chat: common Turkish questions are mapped to one read-only report without a model call.
// Anything not recognised here still goes to the model. Only report tools are produced; never a write.
public static partial class LocalIntentRouter
{
    private static readonly TimeSpan Istanbul = TimeSpan.FromHours(3);
    private static readonly string[] Countries = ["amerika", "abd", "usa", "almanya", "germany", "ingiltere", "fransa", "france", "hollanda", "italya", "ispanya", "turkiye"];
    private static readonly string[] Cities = ["istanbul", "ankara", "izmir", "bursa", "antalya", "konya", "kocaeli", "gebze", "tekirdag", "cerkezkoy", "eskisehir", "adana", "gaziantep", "kayseri", "mersin", "samsun", "trabzon", "tuzla"];
    private static readonly string[] Suffixes = ["daki", "deki", "taki", "teki", "dan", "den", "tan", "ten", "nin", "nun", "ya", "ye", "da", "de", "ta", "te", "a", "e"];

    // Kurallar yukarıdan aşağıya denenir ve ilk uyan kazanır. Hiçbiri uymazsa null döner ve soru modele gider.
    public static AiToolCall? Route(string text, DateTimeOffset now) => Match(text, now)?.Call;

    // Route ile aynı kural; ek olarak hazır rakam anahtarı döner (örnek "get_sales_summary|this-month").
    // Anahtar null ise soru hazır rakamlardan cevaplanamaz (ülke/şehir siparişleri, "son N gün").
    public static LocalRoute? Match(string text, DateTimeOffset now)
    {
        var s = Fold(text);
        if (s.Length is < 3 or > 300) return null;
        var orders = s.Contains("siparis") || s.Contains("sevk") || s.Contains("gonder");
        if (orders && Place(s) is { } place)
            return new(Call("get_open_orders_by_destination", $$"""{"destination":"{{place}}","limit":5}"""), null);
        if (orders && (s.Contains("bekleyen") || s.Contains("onay bekl") || s.Contains("beklemede")))
            return Keyed("get_pending_orders", Now, now);
        var period = PeriodName(s);
        string? tool = null;
        if (s.Contains("en cok sat") || s.Contains("en iyi satan") || s.Contains("cok satan")) tool = "get_top_products";
        else if (s.Contains("musteri") && (s.Contains("en cok") || s.Contains("en iyi") || s.Contains("en buyuk"))) tool = "get_top_customers";
        else if (s.Contains("satis") || s.Contains("sattik") || s.Contains("satmisiz") || s.Contains("ciro") || s.Contains("hasilat")) tool = "get_sales_summary";
        if (tool is not null)
        {
            if (period != "last-days") return Keyed(tool, period, now);
            var days = int.Parse(LastDays().Match(s).Groups[1].Value, CultureInfo.InvariantCulture);
            var local = now.ToOffset(Istanbul);
            return new(Call(tool, Args(tool, Dates(Iso(local.AddDays(-days)), Iso(local)))), null);
        }
        if (s.Contains("stok") || s.Contains("stog")) {
            if (s.Contains("tuken") || s.Contains("stokta olmayan") || s.Contains("stoksuz") || s.Contains("sifir"))
                return Keyed("get_out_of_stock_products", Now, now);
            if (s.Contains("dusuk") || s.Contains("azal") || s.Contains("kritik") || s.Contains("bitmek") || s.Contains("az kal"))
                return Keyed("get_low_stock_products", Now, now);
            return Keyed("get_inventory_overview", Now, now);
        }
        return null;
    }

    // Dönemi olmayan (güncel durum) raporlar için dönem adı.
    public const string Now = "now";

    // Sunucunun birkaç dakikada bir önceden hesapladığı rakamlar. Patronun en sık soracağı sorular bunlardır.
    public static readonly IReadOnlyList<string> SnapshotKeys = [
        .. new[] { "today", "yesterday", "this-week", "this-month", "last-month", "this-year", "last-year", "default" }.Select(p => "get_sales_summary|" + p),
        .. new[] { "this-month", "last-month", "default" }.SelectMany(p => new[] { "get_top_products|" + p, "get_top_customers|" + p }),
        "get_low_stock_products|now", "get_out_of_stock_products|now", "get_inventory_overview|now", "get_pending_orders|now"];

    // Anahtardan rapor çağrısını kurar; hazır rakamlar bu çağrıyla, soruyla aynı biçimde hesaplanır.
    public static AiToolCall ForSnapshot(string key, DateTimeOffset now)
    {
        var parts = key.Split('|');
        return Call(parts[0], Args(parts[0], Dates(Period(parts[1], now))));
    }

    // Anahtarın bugünkü dönem başlangıcı. Hazır rakam başka bir dönemin başlangıcıyla hesaplandıysa (gece yarısı geçti) kullanılmaz.
    public static string? PeriodStart(string key, DateTimeOffset now) => Period(key.Split('|')[1], now).Start;

    // Anahtarın dönem adı ("this-month" gibi); cevap cümlesi bununla kurulur.
    public static string? PeriodOf(string? key) => key?.Split('|') is [_, var period] ? period : null;

    private static LocalRoute Keyed(string tool, string period, DateTimeOffset now)
    {
        var dates = Period(period, now);
        // Dönem henüz başlamadıysa (ayın 1'i 00:00) son 30 gün okunur; anahtar da buna göre verilir ki cümle doğru dönemi söylesin.
        if (dates.Start is null && period != Now) period = "default";
        return new(Call(tool, Args(tool, Dates(dates))), tool + "|" + period);
    }

    private static string Dates((string? Start, string? End) period) => Dates(period.Start, period.End);
    private static string Dates(string? start, string? end) => start is null ? "\"startDate\":null,\"endDate\":null" : $"\"startDate\":\"{start}\",\"endDate\":\"{end}\"";

    private static string Args(string tool, string dates) => tool switch
    {
        "get_top_products" or "get_top_customers" => "{" + dates + ",\"limit\":5}",
        // Önceki dönemle karşılaştırma da okunur: tabloda değişim görünür, yorum dayanaksız "azalmış olabilir" demez.
        "get_sales_summary" => "{" + dates + ",\"comparePrevious\":true}",
        "get_inventory_overview" => "{}",
        _ => """{"limit":5}"""
    };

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

    // Cümledeki dönem ifadesini adına çevirir: "bu ay" -> this-month. Dönem yoksa "default" (son 30 gün).
    private static string PeriodName(string s)
    {
        if (LastDays().Match(s) is { Success: true } days && int.TryParse(days.Groups[1].Value, out var n) && n is >= 1 and <= 365) return "last-days";
        if (s.Contains("gecen ay") || s.Contains("onceki ay")) return "last-month";
        if (BuAy().IsMatch(s)) return "this-month";
        if (s.Contains("bu hafta")) return "this-week";
        if (s.Contains("bugun")) return "today";
        if (s.Contains("dun")) return "yesterday";
        if (s.Contains("gecen yil") || s.Contains("gecen sene")) return "last-year";
        if (s.Contains("bu yil") || s.Contains("bu sene")) return "this-year";
        return "default";
    }

    // Dönem adını İstanbul saatine göre tarih aralığına çevirir. "default" ve "now" tarih vermez.
    private static (string? Start, string? End) Period(string name, DateTimeOffset now)
    {
        var local = now.ToOffset(Istanbul);
        var today = new DateTimeOffset(local.Year, local.Month, local.Day, 0, 0, 0, Istanbul);
        var month = new DateTimeOffset(local.Year, local.Month, 1, 0, 0, 0, Istanbul);
        DateTimeOffset start, end;
        switch (name)
        {
            case "last-month": start = month.AddMonths(-1); end = month; break;
            case "this-month": start = month; end = local; break;
            case "this-week": start = today.AddDays(-(((int)local.DayOfWeek + 6) % 7)); end = local; break;
            case "today": start = today; end = local; break;
            case "yesterday": start = today.AddDays(-1); end = today; break;
            case "last-year": start = new(local.Year - 1, 1, 1, 0, 0, 0, Istanbul); end = new(local.Year, 1, 1, 0, 0, 0, Istanbul); break;
            case "this-year": start = new(local.Year, 1, 1, 0, 0, 0, Istanbul); end = local; break;
            default: return (null, null);
        }
        // Dönemin ilk anında (ör. ayın 1'i 00:00) aralık boş olur; o zaman tarih verilmez.
        if (end <= start) return (null, null);
        return (Iso(start), Iso(end));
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
