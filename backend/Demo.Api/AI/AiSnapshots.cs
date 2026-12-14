// Hazır rakamlar: patronun en sık soracağı raporlar (bugünkü/bu ayki satış, en iyi müşteri, stok, bekleyen sipariş)
// sunucu tarafından birkaç dakikada bir önceden hesaplanır. "Bu ay ne kadar satış yaptık?" sorusu veritabanını
// beklemeden bellekten cevaplanır. Rakamlar raporun kendisiyle (AiToolExecutor) hesaplanır; sohbetin okuduğu veriyle aynıdır.
using System.Collections.Concurrent;

namespace Demo.Api.AI;

public sealed class AiSnapshotStore
{
    // Start: hesaplandığı andaki dönem başlangıcı. Gece yarısı geçince "bugün" değişir; eski kayıt kullanılmaz.
    // Version: hesaplandığı andaki veri sürümü. Bu sunucuda sipariş veya stok değişince kayıt kullanılmaz.
    public sealed record Entry(string Key, string? Start, AiToolResult Result, AiSource Source, DateTimeOffset ComputedAt, long Version);

    private static long version;
    private static event Action? ChangedEvent;
    private readonly ConcurrentDictionary<string, Entry> entries = new(StringComparer.Ordinal);

    // Bu süreden eski rakam kullanılmaz (yenileme durursa veri sessizce eskimesin).
    public TimeSpan MaxAge { get; init; } = TimeSpan.FromMinutes(5);

    public static long Version => Interlocked.Read(ref version);
    // Sipariş, ürün veya stok kaydedildi (AppDbContext çağırır).
    public static void MarkChanged() { Interlocked.Increment(ref version); ChangedEvent?.Invoke(); }
    public static void OnChanged(Action handler) => ChangedEvent += handler;
    public static void OffChanged(Action handler) => ChangedEvent -= handler;

    public void Put(Entry entry) => entries[entry.Key] = entry;

    public Entry? Get(string key, DateTimeOffset now)
    {
        if (!entries.TryGetValue(key, out var entry)) return null;
        if (entry.Version != Version || now - entry.ComputedAt > MaxAge || now < entry.ComputedAt.AddMinutes(-1)) return null;
        if (entry.Start != LocalIntentRouter.PeriodStart(key, now)) return null;
        return entry;
    }

    public int Count => entries.Count;
}

// Hazır rakamları düzenli aralıkla (varsayılan 2 dakika) ve veri değişince hemen yeniden hesaplar.
// AiAssistant:SnapshotSeconds = 0 ise kapalıdır.
public sealed class AiSnapshotRefresher(IServiceScopeFactory scopes, AiSnapshotStore store, IConfiguration config, ILogger<AiSnapshotRefresher> logger) : BackgroundService
{
    public static TimeSpan Interval(IConfiguration config) =>
        TimeSpan.FromSeconds(int.TryParse(config["AiAssistant:SnapshotSeconds"], out var seconds) ? Math.Clamp(seconds, 0, 3600) : 120);

    // Bütün hazır rakamları bir kez hesaplar. Bir rapor başarısız olursa diğerleri yine hesaplanır.
    public static async Task<int> Refresh(AiToolExecutor executor, AiSnapshotStore store, DateTimeOffset now, ILogger logger, CancellationToken ct)
    {
        var done = 0;
        var version = AiSnapshotStore.Version;
        foreach (var key in LocalIntentRouter.SnapshotKeys)
        {
            try
            {
                var (result, source) = await executor.Compute(LocalIntentRouter.ForSnapshot(key, now), ct);
                store.Put(new(key, LocalIntentRouter.PeriodStart(key, now), result, source, now, version));
                done++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { logger.LogWarning("Snapshot {Key} failed: {Reason}", key, ex.GetType().Name); }
        }
        return done;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = Interval(config);
        if (interval == TimeSpan.Zero) return;
        var wake = new SemaphoreSlim(0);
        void Changed() { if (wake.CurrentCount == 0) wake.Release(); }
        AiSnapshotStore.OnChanged(Changed);
        try
        {
            // Uygulama açılırken veritabanı geçişleri bitsin diye kısa bekleme.
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var executor = scope.ServiceProvider.GetRequiredService<AiToolExecutor>();
                    var count = await Refresh(executor, store, DateTimeOffset.UtcNow, logger, stoppingToken);
                    logger.LogInformation("AI snapshots refreshed: {Count} reports in {Milliseconds} ms", count, watch.ElapsedMilliseconds);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch (Exception ex) { logger.LogWarning("AI snapshot refresh failed: {Reason}", ex.GetType().Name); }
                // Bir sonraki yenileme: süre dolunca ya da veri değişince (ardı ardına kayıtlar için 2 sn toplanır).
                if (await wake.WaitAsync(interval, stoppingToken)) await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                while (wake.CurrentCount > 0) await wake.WaitAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally { AiSnapshotStore.OffChanged(Changed); }
    }
}
