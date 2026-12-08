// Satış siparişi uç noktaları.
using Demo.Api.Contracts;
using Demo.Api.AI.LocalInteraction;
using Demo.Api.Errors;
using Demo.Api.Services;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace Demo.Api.Controllers;
[ApiController, Authorize(Policy = AccessPolicies.BusinessRead), Route("api/orders")]
public sealed class OrdersController(OrderService service, IValidator<OrderRequest> validator, IValidator<OrderStatusRequest> statusValidator) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<List<OrderSummary>>> List(CancellationToken ct) => Ok(await service.List(ct));
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<OrderResponse>> Get(Guid id, CancellationToken ct)
    { var value = await service.Get(id, ct); return value is null ? Problem(statusCode: 404, title: "Record not found") : Ok(value); }
    [HttpPost]
    [Authorize(Policy = AccessPolicies.OrderManage)]
    public async Task<ActionResult<OrderResponse>> Create(OrderRequest request, [FromServices] OrderIntakeTickets tickets,
        [FromServices] LocalInteractionOptions options, CancellationToken ct)
    {
        await validator.ValidateAndThrowAsync(request, ct);
        OrderIntakeProof? proof = null;
        if (Request.Headers.TryGetValue("X-DemoERP-Order-Review", out var header))
        {
            if (!options.ComputerUseEnabled || header.Count != 1 || string.IsNullOrWhiteSpace(header[0]))
                throw new BusinessException("localOrderApproval");
            proof = tickets.Read(header[0]!, InventoryController.Actor(User));
        }
        var value = await service.Create(request, ct, proof);
        return CreatedAtAction(nameof(Get), new { id = value.Id }, value);
    }
    [HttpPut("{id:guid}/status")]
    [Authorize(Policy = AccessPolicies.OrderManage)]
    public async Task<ActionResult<OrderResponse>> Status(Guid id, OrderStatusRequest request, CancellationToken ct)
    { await statusValidator.ValidateAndThrowAsync(request, ct); var value = await service.ChangeStatus(id, request.Status, InventoryController.Actor(User), ct); return value is null ? Problem(statusCode: 404, title: "Record not found") : Ok(value); }
}
