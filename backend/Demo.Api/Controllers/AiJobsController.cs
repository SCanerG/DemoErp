// Küme sırası uç noktaları: soru gönderme, durum sorma, iptal ve bilgisayar listesi.
using System.Security.Claims;
using Demo.Api.AI;
using Demo.Api.AI.Cluster;
using Demo.Api.Errors;
using Demo.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Demo.Api.Controllers;

[ApiController, Route("api/ai/jobs"), Authorize(Policy = AccessPolicies.BusinessRead), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AiJobsController(AiJobQueue queue, ClusterOptions cluster, AiAssistantOptions options) : ControllerBase
{
    private Guid UserId => Guid.Parse(User.FindFirstValue("sub")!);

    [HttpPost, RequestSizeLimit(16000)]
    public async Task<ActionResult<AiJobView>> Submit(AiJobSubmit input, CancellationToken ct)
    {
        Require();
        var request = input.Request;
        // Sıraya girmeden önce temel denetimler; gizli bilgi içeren metin veritabanına yazılmaz.
        if (input.ClientRequestId == Guid.Empty || string.IsNullOrWhiteSpace(request.Message) || request.Message.Length > 2000
            || request.Language is not ("en" or "tr") || request.Agent is not ("reporting" or "inventory") || request.Compute is not (null or "cpu" or "gpu")
            || request.ConversationId is not null && !request.Remember) throw new BusinessException("aiInvalidRequest");
        if (AiOutputValidator.ContainsSecret(request.Message, options.ApiKey)) throw new BusinessException("aiSensitiveInput");
        if (!options.Enabled) throw new BusinessException("aiDisabled", 503);
        if (!options.Configured) throw new BusinessException("aiNotConfigured", 503);
        var id = await queue.Submit(input, UserId, User.FindFirstValue("role")!, int.Parse(User.FindFirstValue("sv")!), ct);
        return Accepted(await queue.Read(id, UserId, ct));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<AiJobView>> Read(Guid id, CancellationToken ct) { Require(); return Ok(await queue.Read(id, UserId, ct)); }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct) { Require(); await queue.Cancel(id, UserId, ct); return NoContent(); }

    [HttpGet("nodes")]
    public async Task<ActionResult<IEnumerable<AiNodeView>>> Nodes(CancellationToken ct)
    {
        Require();
        return Ok((await queue.Nodes(ct)).Select(n => new AiNodeView(n.Name, n.Priority, n.AcceptFast, n.AcceptThink, n.Online, n.Running)));
    }

    private void Require() { if (!cluster.Enabled) throw new BusinessException("clusterDisabled", 404); }
}
