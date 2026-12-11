// Satış karşılaştırmasında "önceki dönem" hesabı. Takvim dönemleri takvimle karşılaştırılır:
// "bu ay" (1-11 Aralık) geçen ayın aynı günleriyle (1-11 Kasım), "bugün" dünün aynı saatleriyle.
// Takvim dönemi olmayan aralıklar eskisi gibi hemen önceki eşit süreyle karşılaştırılır.
namespace Demo.Api.AI;

public enum AiComparisonKind { Rolling, Day, Week, Month, Year }

// Full: dönem tamamlanmış (ör. geçen ayın tamamı); false ise dönem hâlâ sürüyor (ör. ayın 11'ine kadar).
public sealed record AiComparisonPeriod(AiComparisonKind Kind, DateTimeOffset Start, DateTimeOffset End, bool Full);

public static class AiComparison
{
    private static readonly TimeSpan Istanbul = TimeSpan.FromHours(3);

    // Dönen tarihler UTC'dir (veritabanı yalnız UTC kabul eder).
    public static AiComparisonPeriod Previous(DateTimeOffset start, DateTimeOffset end)
    {
        var period = Calendar(start, end);
        return period with { Start = period.Start.ToUniversalTime(), End = period.End.ToUniversalTime() };
    }

    private static AiComparisonPeriod Calendar(DateTimeOffset start, DateTimeOffset end)
    {
        var s = start.ToOffset(Istanbul);
        var e = end.ToOffset(Istanbul);
        var span = end - start;
        var midnight = s.TimeOfDay == TimeSpan.Zero;
        static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
        if (midnight && span <= TimeSpan.FromDays(1))
            return new(AiComparisonKind.Day, s.AddDays(-1), e.AddDays(-1), span == TimeSpan.FromDays(1));
        if (midnight && s.Day == 1 && s.Month == 1 && span > TimeSpan.FromDays(31) && e <= s.AddYears(1))
            return new(AiComparisonKind.Year, s.AddYears(-1), Min(e.AddYears(-1), s), e == s.AddYears(1));
        if (midnight && s.Day == 1 && e <= s.AddMonths(1))
            return new(AiComparisonKind.Month, s.AddMonths(-1), Min(e.AddMonths(-1), s), e == s.AddMonths(1));
        if (midnight && s.DayOfWeek == DayOfWeek.Monday && span <= TimeSpan.FromDays(7))
            return new(AiComparisonKind.Week, s.AddDays(-7), e.AddDays(-7), span == TimeSpan.FromDays(7));
        return new(AiComparisonKind.Rolling, start - span, start, true);
    }

    // Karşılaştırmanın Türkçe/İngilizce adı; cevap cümlesinde kullanılır.
    public static string Label(AiComparisonPeriod period, string language) => language == "tr"
        ? (period.Kind, period.Full) switch
        {
            (AiComparisonKind.Day, true) => "önceki güne göre",
            (AiComparisonKind.Day, false) => "dünün aynı saatine göre",
            (AiComparisonKind.Week, true) => "önceki haftaya göre",
            (AiComparisonKind.Week, false) => "geçen haftanın aynı günlerine göre",
            (AiComparisonKind.Month, true) => "önceki aya göre",
            (AiComparisonKind.Month, false) => "geçen ayın aynı günlerine göre",
            (AiComparisonKind.Year, true) => "önceki yıla göre",
            (AiComparisonKind.Year, false) => "geçen yılın aynı dönemine göre",
            _ => "önceki eşit süreye göre"
        }
        : (period.Kind, period.Full) switch
        {
            (AiComparisonKind.Day, true) => "compared with the previous day",
            (AiComparisonKind.Day, false) => "compared with the same hours yesterday",
            (AiComparisonKind.Week, true) => "compared with the previous week",
            (AiComparisonKind.Week, false) => "compared with the same days last week",
            (AiComparisonKind.Month, true) => "compared with the previous month",
            (AiComparisonKind.Month, false) => "compared with the same days last month",
            (AiComparisonKind.Year, true) => "compared with the previous year",
            (AiComparisonKind.Year, false) => "compared with the same period last year",
            _ => "compared with the previous period of equal length"
        };
}
