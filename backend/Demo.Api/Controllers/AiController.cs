// Yapay zekâ sohbet uç noktaları: durum, model ısıtma, sohbet, geçmiş.
using Demo.Api.AI;
using Demo.Api.AI.Cluster;
using Demo.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Demo.Api.Controllers;

[ApiController, Route("api/ai"), Authorize(Policy = AccessPolicies.BusinessRead), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AiController(AiAssistantService assistant, AiConversationStore conversations, AiExecutionJournal journal, OrderDraftAgent drafts) : ControllerBase
{
    [HttpGet("status")]
    public async Task<ActionResult<AiStatus>> Status([FromServices] ClusterOptions cluster, [FromServices] AiJobQueue queue, CancellationToken ct)
    {
        var status = assistant.Status();
        if (!cluster.Enabled) return Ok(status with { Thinking = status.GpuInference });
        // Kümede seçenekler isteği karşılayan bilgisayara göre değil, açık olan bütün bilgisayarlara göre belirlenir.
        var online = (await queue.Nodes(ct)).Where(n => n.Online).ToList();
        return Ok(status with { Cluster = true, GpuInference = online.Any(n => n.Gpu), Thinking = online.Any(n => n.AcceptThink) });
    }
    // Live chat warm-up: loads the local model for the chosen processor so the first question does not wait for it.
    [HttpPost("warm"), RequestSizeLimit(200)]
    public async Task<IActionResult> Warm(AiWarmRequest request, [FromServices] OllamaModelClient ollama, CancellationToken ct)
    {
        if (request.Compute is not ("cpu" or "gpu")) return BadRequest();
        OllamaCompute.Current = request.Compute;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(90));
        try { await ollama.Warm(deadline.Token); } catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { }
        return NoContent();
    }
    // "Önce rakam": sık sorulan rapor sorusu, sunucunun birkaç dakikada bir hazırladığı rakamlardan modeli ve
    // raporu beklemeden cevaplanır. Hazır rakam yoksa (ya da soru yorum istiyorsa) 204 döner; tarayıcı normal yoldan sorar.
    [HttpPost("quick"), RequestSizeLimit(4000)]
    public async Task<IActionResult> Quick(AiQuickRequest request, [FromServices] AiSnapshotStore snapshots, [FromServices] AiAssistantOptions options,
        [FromServices] AiToolExecutor executor, [FromServices] ILogger<AiController> logger, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Message) || request.Message.Length > 2000 || request.Language is not ("tr" or "en")) return BadRequest();
        if (!options.Enabled || request.Language != "tr" || LocalAdvisor.IsAnalysisQuestion(request.Message)) return NoContent();
        // Kullanıcı pasifleştirilmiş veya yetkisi değişmiş olabilir: rakam göstermeden önce yeniden denetlenir.
        await executor.Recheck(User, AccessPolicies.BusinessRead, ct);
        var now = DateTimeOffset.UtcNow;
        if (LocalIntentRouter.Match(request.Message, now)?.SnapshotKey is not { } key || snapshots.Get(key, now) is not { } entry) return NoContent();
        var text = AiQuickAnswer.Compose([entry.Result], "tr", LocalIntentRouter.PeriodOf(key));
        var age = (int)Math.Max(0, (now - entry.ComputedAt).TotalSeconds);
        logger.LogInformation("AI quick answer {Key} from snapshot aged {Seconds} s", key, age);
        return Ok(new AiQuickResponse(text.Answer, text.Spoken, "tr", [entry.Source], [entry.Result], entry.ComputedAt, age));
    }
    [HttpPost("order-drafts"), RequestSizeLimit(16000)]
    public async Task<ActionResult<OrderDraft>> Draft(OrderDraftRequest request, CancellationToken ct) =>
        Ok(await drafts.Prepare(request, User, HttpContext.TraceIdentifier, ct));
    [HttpGet("executions/{id:guid}")]
    public async Task<ActionResult<AiExecutionStatus>> Execution(Guid id, CancellationToken ct) => Ok(await journal.Read(id, User, ct));
    [HttpGet("conversations")]
    public async Task<ActionResult<List<AiConversationSummary>>> List(CancellationToken ct) => Ok(await conversations.List(User, ct));
    [HttpGet("conversations/{id:guid}")]
    public async Task<ActionResult<AiConversationHistory>> History(Guid id, CancellationToken ct) => Ok(await conversations.Read(id, User, ct));
    [HttpDelete("conversations/{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await conversations.Delete(id, User, ct); return NoContent(); }
    // Aynı sohbet, yorumla birlikte: her satır bir JSON cevaptır (önce rapor verisi, sonra akan yorum, en son tam cevap).
    // Küme kapalıyken canlı sohbet bunu kullanır; tarayıcı ilk satırdan sonra yeni soru sorabilir.
    [HttpPost("chat/stream"), RequestSizeLimit(16000)]
    public async Task Stream(AiChatRequest request, [FromServices] AiProgress progress, [FromServices] OllamaModelClient ollama,
        [FromServices] AiAssistantOptions options, [FromServices] AiToolExecutor executor, [FromServices] ILogger<AiController> logger, CancellationToken ct)
    {
        var started = false;
        async Task Write(object value)
        {
            if (!started) { Response.ContentType = "application/x-ndjson"; started = true; }
            await Response.WriteAsync(System.Text.Json.JsonSerializer.Serialize(value, AiAssistantService.Json) + "\n", ct);
            await Response.Body.FlushAsync(ct);
        }
        progress.Deferred = true;
        await Write(await assistant.Chat(request, User, HttpContext.TraceIdentifier, ct));
        if (progress.Pending is { } work) await Write(await AiCommentary.Run(work, ollama, options.ApiKey, logger, partial => Write(partial), ct,
            async call => (await executor.Execute(call, User, ct)).Result));
    }
    [HttpPost("chat"), RequestSizeLimit(16000)]
    public async Task<ActionResult<AiChatResponse>> Chat(AiChatRequest request, CancellationToken ct) =>
        Ok(await assistant.Chat(request, User, HttpContext.TraceIdentifier, ct));
}
