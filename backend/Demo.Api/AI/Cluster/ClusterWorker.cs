// Bu bilgisayarın arka plan işçisi: varlığını bildirir, sıradan iş alır ve mevcut sohbet akışıyla cevaplar.
using System.Security.Claims;
using System.Text.Json;
using Demo.Api.Errors;

namespace Demo.Api.AI.Cluster;

public sealed class ClusterWorker(IServiceScopeFactory scopes, ClusterOptions node, AiAssistantOptions ai, ILogger<ClusterWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!node.Enabled || !ai.Enabled || !ai.Configured) return;
        await Task.Yield();
        logger.LogInformation("Cluster node {Node} joined: priority {Priority}, fast {Fast}, think {Think}", node.Node, node.Priority, node.Fast, node.Think);
        var loops = new List<Task> { Beat(stoppingToken) };
        for (var i = 0; i < node.Capacity; i++) loops.Add(Work(stoppingToken));
        try { await Task.WhenAll(loops); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await With(q => q.Leave(node.Node, limit.Token)); }
            catch (Exception ex) { logger.LogWarning("Cluster leave failed: {Reason}", ex.GetType().Name); }
        }
    }

    // Her veritabanı adımı kendi kapsamında çalışır.
    private async Task<T> With<T>(Func<AiJobQueue, Task<T>> action)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<AiJobQueue>());
    }
    private Task With(Func<AiJobQueue, Task> action) => With(async q => { await action(q); return true; });

    private async Task Beat(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await With(async q => { await q.Heartbeat(node, ct); await q.Clean(ct); }); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { logger.LogWarning("Cluster heartbeat failed: {Reason}", ex.GetType().Name); }
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }
    }

    private async Task Work(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var job = await With(q => q.Claim(node, ct));
                if (job is not null) { await Run(job, ct); continue; }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { logger.LogWarning("Cluster worker failed: {Reason}", ex.GetType().Name); }
            // Boştayken sık bakılır: kelime kuralıyla cevaplanan soru sırada beklemeden alınsın.
            await Task.Delay(TimeSpan.FromMilliseconds(300), ct);
        }
    }

    // Bitmiş işin yorumu: ara metinler ve son hâli işin satırına yazılır; tarayıcı işi sorarak okur.
    private async Task Comment(Guid id, AiCommentaryWork work, CancellationToken stopping)
    {
        Task Save(AiChatResponse value) => With(q => q.Commentary(id, node.Node, JsonSerializer.Serialize(value, AiAssistantService.Json), stopping));
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var executor = scope.ServiceProvider.GetRequiredService<AiToolExecutor>();
            var final = await AiCommentary.Run(work, scope.ServiceProvider.GetRequiredService<OllamaModelClient>(), ai.ApiKey, logger, Save, stopping,
                async call => (await executor.Execute(call, work.User!, stopping)).Result);
            await Save(final);
        }
        catch (Exception ex) when (!stopping.IsCancellationRequested)
        {
            logger.LogWarning("Cluster commentary {JobId} failed on {Node}: {Reason}", id, node.Node, ex.GetType().Name);
            // Yorum hiç gelmeyecekse "yazılıyor" durumu kapatılır, veri olduğu gibi kalır.
            try { await Save(work.Response with { CommentaryPending = false }); } catch (Exception) { }
        }
        catch (Exception) { }
    }

    private async Task Run(ClaimedJob job, CancellationToken stopping)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        // İş sürerken kirayı yeniler; kullanıcı iptal ettiyse çalışmayı durdurur.
        var renew = Task.Run(async () =>
        {
            while (!cancel.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(3), cancel.Token);
                try { if (!await With(q => q.Renew(job, cancel.Token))) await cancel.CancelAsync(); }
                catch (Exception ex) when (!cancel.IsCancellationRequested) { logger.LogWarning("Cluster lease renewal failed: {Reason}", ex.GetType().Name); }
            }
        }, CancellationToken.None);
        try
        {
            var request = JsonSerializer.Deserialize<AiChatRequest>(job.Request, AiAssistantService.Json)!;
            // Ekran kartı olmayan bilgisayar GPU isteğini işlemcide çalıştırır; ekranda da öyle görünür.
            if (request.Compute == "gpu" && !node.Gpu) request = request with { Compute = "cpu" };
            // Kullanıcının kimliği yeniden kurulur; yetkisi sohbet akışında veritabanından tekrar denetlenir.
            var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", job.UserId.ToString()), new Claim("role", job.Role),
                new Claim("sv", job.SecurityVersion.ToString())], "cluster-queue", "sub", "role"));
            await using var scope = scopes.CreateAsyncScope();
            var progress = scope.ServiceProvider.GetRequiredService<AiProgress>();
            progress.Deferred = true;
            var response = await scope.ServiceProvider.GetRequiredService<AiAssistantService>().Chat(request, user, "job-" + job.Id.ToString("N"), cancel.Token);
            // İş veriyle hemen biter: sıradaki yer boşalır, kullanıcı yeni soru sorabilir.
            await With(q => q.Complete(job, JsonSerializer.Serialize(response, AiAssistantService.Json), stopping));
            // Yorum sıra dışında, ayrı bir görevde yazılır ve bitmiş işin satırına eklenir. Süre sınırı yoktur.
            if (progress.Pending is { } work) _ = Task.Run(() => Comment(job.Id, work, stopping), CancellationToken.None);
        }
        // Kapanışta iş açık bırakılır; Leave onu sıraya geri koyar.
        catch (Exception) when (stopping.IsCancellationRequested) { }
        catch (Exception ex)
        {
            var code = (ex as BusinessException)?.Code ?? "clusterJobFailed";
            var retry = code is "aiProviderUnavailable" or "aiBusy" or "clusterJobFailed";
            logger.LogWarning("Cluster job {JobId} failed on {Node}: {Code}", job.Id, node.Node, code);
            await With(q => q.Fail(job, node.Node, code, retry, stopping));
        }
        finally
        {
            await cancel.CancelAsync();
            try { await renew; } catch (OperationCanceledException) { }
        }
    }
}
