// Çoklu bilgisayar (küme) ayarları. Her bilgisayarın adı, hangi soruları alacağı ve önceliği buradan okunur.
// Yeni bir bilgisayar eklemek için kod değişmez: aynı veritabanına bağlanıp kendi adını ve önceliğini verir.
using System.Text.RegularExpressions;

namespace Demo.Api.AI.Cluster;

public sealed class ClusterOptions
{
    public bool Enabled { get; init; }
    public string Node { get; init; } = "";
    // Küçük sayı önceliklidir: boşta olan öncelikli bilgisayar varken diğerleri hızlı soruyu ona bırakır.
    public int Priority { get; init; } = 10;
    public int Capacity { get; init; } = 1;
    public bool Fast { get; init; } = true;
    public bool Think { get; init; }
    // Bu bilgisayarda ekran kartı Ollama adresi tanımlı mı.
    public bool Gpu { get; init; }

    public static ClusterOptions Read(IConfiguration config, bool gpu)
    {
        var c = config.GetSection("Cluster");
        bool Flag(string key, bool fallback) => bool.TryParse(c[key], out var value) ? value : fallback;
        int Number(string key, int fallback, int min, int max) => int.TryParse(c[key], out var value) ? Math.Clamp(value, min, max) : fallback;
        var node = c["Node"] ?? "";
        return new()
        {
            // Adsız veya geçersiz adlı bilgisayar kümeye katılmaz; uygulamanın kalanı yine açılır.
            Enabled = Flag("Enabled", false) && Regex.IsMatch(node, "^[a-zA-Z0-9_-]{1,40}$"),
            Node = node, Gpu = gpu,
            Priority = Number("Priority", 10, 1, 1000),
            // Ekran kartlı bilgisayar aynı anda 4 soru alır (kart 4 yorumu birlikte yazar); kartsız olan 1.
            Capacity = Number("Capacity", gpu ? 4 : 1, 1, 8),
            Fast = Flag("Fast", true),
            // Düşünme modu büyük model gerektirir; ekran kartı tanımlı değilse açılamaz.
            Think = Flag("Think", false) && gpu
        };
    }
}
