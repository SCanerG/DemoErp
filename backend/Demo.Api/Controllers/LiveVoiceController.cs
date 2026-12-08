// Gemini Live oturumu açma ve canlı sohbetin araç çağrılarını yürütme.
using System.Diagnostics;
using System.Security.Claims;
using System.Text.Json;
using Demo.Api.AI;
using Demo.Api.AI.LocalInteraction;
using Demo.Api.Errors;
using Demo.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Demo.Api.Controllers;

// Real-time voice with Gemini Live. Opt-in cloud feature: audio and the user's report answers go to Google.
// Managers and administrators only, so a self-registered viewer cannot spend the key's quota.
[ApiController, Route("api/ai/live"), Authorize(Policy = AccessPolicies.BusinessRead)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class LiveVoiceController(LocalInteractionOptions options, GeminiLive live, AiToolExecutor tools,
    AiRequestQuota quota, ILogger<LiveVoiceController> logger) : ControllerBase
{
    [HttpGet("status")]
    public IActionResult Status() => Ok(new {
        available = options.VoiceEnabled && live.Ready,
        allowed = User.IsInRole("Admin") || User.IsInRole("Manager"),
        model = live.Model,
    });

    [HttpPost("session"), Authorize(Policy = AccessPolicies.BusinessWrite), RequestSizeLimit(1_000)]
    public async Task<LiveSessionGrant> Session(CancellationToken ct)
    {
        if (!options.VoiceEnabled || !live.Ready) throw new BusinessException("geminiKeyMissing", 503);
        await tools.Recheck(User, AccessPolicies.BusinessWrite, ct);
        quota.Consume(Guid.Parse(User.FindFirstValue("sub")!), DateTimeOffset.UtcNow);
        try {
            var grant = await live.CreateSession(DateTimeOffset.UtcNow, ct);
            logger.LogInformation("Gemini Live session token issued for model {Model}", grant.Model);
            return grant;
        } catch (HttpRequestException) { throw new BusinessException("geminiUnavailable", 502); }
    }

    [HttpPost("tool"), Authorize(Policy = AccessPolicies.BusinessWrite), RequestSizeLimit(4_000)]
    public async Task<IActionResult> Tool(LiveToolRequest request, CancellationToken ct)
    {
        if (!options.VoiceEnabled || !live.Ready) throw new BusinessException("geminiKeyMissing", 503);
        var definition = AiToolRegistry.Find(request.Name ?? "");
        var timer = Stopwatch.StartNew();
        var arguments = GeminiLive.NormalizeArguments(definition, request.Args);
        var (result, _) = await tools.Execute(new AiToolCall("live_" + Guid.NewGuid().ToString("N"), definition.Name, arguments), User, ct);
        var payload = AiOutputValidator.ToolPayload(result, definition, live.ApiKey);
        logger.LogInformation("Gemini Live tool {Tool} answered in {Milliseconds} ms", definition.Name, timer.ElapsedMilliseconds);
        return Content(payload, "application/json");
    }
}

public sealed record LiveToolRequest(string? Name, JsonElement Args);
