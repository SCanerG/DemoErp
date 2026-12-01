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
    ITextToSpeechProvider tts, DesktopOrderAssistant orders, ILogger<LocalInteractionController> logger) : ControllerBase
{
    [HttpGet("status")]
    public IActionResult Status() => Ok(new {
        computerUse = options.ComputerUseEnabled,
        teaching = options.ComputerUseEnabled && options.TeachingEnabled,
        transcription = options.VoiceEnabled && stt.Ready,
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
    public async Task<IActionResult> Transcribe([FromForm] IFormFile file, CancellationToken ct)
    {
        if (!options.VoiceEnabled || !stt.Ready) throw new BusinessException("localToolUnavailable", 503);
        var timer = Stopwatch.StartNew();
        using var deadline = Deadline(ct);
        try {
            var text = await stt.Transcribe(await Read(file, 960044, deadline.Token), deadline.Token);
            logger.LogInformation("Local Turkish speech transcribed in {Milliseconds} ms", timer.ElapsedMilliseconds);
            return Ok(new { text, milliseconds = timer.ElapsedMilliseconds });
        } catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new BusinessException("aiTimeout", 504); }
    }

    [HttpPost("synthesize"), RequestSizeLimit(16_000)]
    public async Task<IActionResult> Synthesize(SpeechRequest request, CancellationToken ct)
    {
        if (!options.VoiceEnabled || !tts.Ready) throw new BusinessException("localToolUnavailable", 503);
        var timer = Stopwatch.StartNew();
        using var deadline = Deadline(ct);
        try {
            var wave = await tts.Synthesize(request.Text, deadline.Token);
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
