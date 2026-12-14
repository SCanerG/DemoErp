// Yerel ses (yazıya ve sese çevirme) ile PDF sipariş önizleme uç noktaları.
using System.Diagnostics;
using Demo.Api.AI.LocalInteraction;
using Demo.Api.Errors;
using Demo.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Demo.Api.Controllers;

[ApiController, Route("api/ai/local"), Authorize(Policy = AccessPolicies.BusinessRead)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class LocalInteractionController(LocalInteractionOptions options, ISpeechToTextProvider stt,
    ITextToSpeechProvider tts, DesktopOrderAssistant orders, GeminiSpeech gemini, Demo.Api.AI.Cluster.ClusterOptions cluster,
    ILogger<LocalInteractionController> logger) : ControllerBase
{
    [HttpGet("status")]
    public IActionResult Status() => Ok(new {
        computerUse = options.ComputerUseEnabled,
        teaching = options.ComputerUseEnabled && options.TeachingEnabled,
        transcription = options.VoiceEnabled && stt.Ready,
        gpuTranscription = options.VoiceEnabled && stt.Ready && stt.GpuReady,
        cloudTranscription = options.VoiceEnabled && gemini.Ready,
        synthesis = options.VoiceEnabled && tts.Ready
    });

    [HttpPost("order-preview"), Authorize(Policy = AccessPolicies.OrderManage), RequestSizeLimit(5_250_000)]
    public async Task<OrderIntakePreview> Preview([FromForm] IFormFile file, [FromForm] string? message, CancellationToken ct)
    {
        if (!options.ComputerUseEnabled) throw new BusinessException("localFeatureDisabled", 404);
        if (!string.Equals(Path.GetExtension(file.FileName), ".pdf", StringComparison.OrdinalIgnoreCase))
            throw new BusinessException("localPdfLimit");
        using var deadline = Deadline(ct);
        try { return await orders.Prepare(await Read(file, 5 * 1024 * 1024, deadline.Token), message ?? "", User, HttpContext.TraceIdentifier, deadline.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new BusinessException("aiTimeout", 504); }
    }

    [HttpPost("transcribe"), RequestSizeLimit(1_000_000)]
    // compute=gpu: varsa ekran kartındaki Whisper kullanılır; yoksa veya hata verirse CPU (gpuFallback=true).
    public async Task<IActionResult> Transcribe([FromForm] IFormFile file, [FromForm] string? compute, CancellationToken ct)
    {
        if (!options.VoiceEnabled || !stt.Ready) throw new BusinessException("localToolUnavailable", 503);
        var timer = Stopwatch.StartNew();
        using var deadline = Deadline(ct);
        try {
            var result = await stt.Transcribe(await Read(file, 960044, deadline.Token), string.Equals(compute, "gpu", StringComparison.Ordinal), deadline.Token);
            logger.LogInformation("Local Turkish speech transcribed on {Compute} in {Milliseconds} ms (GPU fallback: {Fallback})",
                result.Compute, timer.ElapsedMilliseconds, result.GpuFallback);
            return Ok(new { text = result.Text, milliseconds = timer.ElapsedMilliseconds, compute = result.Compute, gpuFallback = result.GpuFallback,
                node = cluster.Enabled ? cluster.Node : null });
        } catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new BusinessException("aiTimeout", 504); }
    }

    [HttpPost("cloud-transcribe"), RequestSizeLimit(1_000_000)]
    public async Task<IActionResult> CloudTranscribe([FromForm] IFormFile file, CancellationToken ct)
    {
        if (!options.VoiceEnabled || !gemini.Ready) throw new BusinessException("geminiKeyMissing", 503);
        using var deadline = Deadline(ct);
        var timer = Stopwatch.StartNew();
        try {
            var text = await gemini.Transcribe(await Read(file, 960044, deadline.Token), deadline.Token);
            return Ok(new { text, milliseconds = timer.ElapsedMilliseconds });
        } catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new BusinessException("aiTimeout", 504); }
        catch (HttpRequestException) { throw new BusinessException("geminiUnavailable", 502); }
    }

    [HttpPost("synthesize"), RequestSizeLimit(16_000)]
    public Task<IActionResult> SynthesizeLocal(SpeechRequest request, CancellationToken ct) => Synthesize(request, false, ct);

    [HttpPost("cloud-synthesize"), RequestSizeLimit(16_000)]
    public Task<IActionResult> SynthesizeCloud(SpeechRequest request, CancellationToken ct) => Synthesize(request, true, ct);

    private async Task<IActionResult> Synthesize(SpeechRequest request, bool cloud, CancellationToken ct)
    {
        if (!options.VoiceEnabled || !tts.Ready) throw new BusinessException("localToolUnavailable", 503);
        var timer = Stopwatch.StartNew();
        using var deadline = Deadline(ct);
        try {
            if (string.IsNullOrWhiteSpace(request.Text) || request.Text.Length > 2000) throw new BusinessException("localTranscriptLength");
            var text = cloud ? await gemini.Summarize(request.Text, deadline.Token) : request.Text;
            var wave = await tts.Synthesize(text, deadline.Token);
            logger.LogInformation("Local Turkish audio ready in {Milliseconds} ms", timer.ElapsedMilliseconds);
            Response.Headers["X-Local-Synthesis-Ms"] = timer.ElapsedMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return File(wave, "audio/wav");
        } catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new BusinessException("aiTimeout", 504); }
    }

    private static CancellationTokenSource Deadline(CancellationToken ct)
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(120));
        return deadline;
    }

    private static async Task<byte[]> Read(IFormFile file, int limit, CancellationToken ct)
    {
        if (file.Length is < 1 || file.Length > limit) throw new BusinessException("localUploadLimit", 413);
        using var buffer = new MemoryStream((int)file.Length);
        await file.CopyToAsync(buffer, ct);
        return buffer.ToArray();
    }
}

public sealed record SpeechRequest(string Text);
