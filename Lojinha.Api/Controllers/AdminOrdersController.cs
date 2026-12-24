using Lojinha.Api.Data;
using Lojinha.Api.Models;
using Lojinha.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Lojinha.Api.Controllers;

/// <summary>Pedidos recebidos pela loja, para o lojista acompanhar.</summary>
[ApiController]
[Authorize(Policy = TenantAuthService.AdminPolicy)]
[Route("api/tenants/{tenantSlug}/admin/orders")]
public sealed class AdminOrdersController(
    AuthDbContext db,
    TenantAdminAccess adminAccess,
    OrderService orders) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<OrderPageResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> List(
        string tenantSlug,
        [FromQuery] OrderFilter filter,
        CancellationToken cancellationToken)
    {
        var tenant = await adminAccess.FindTenantAsync(User, tenantSlug, cancellationToken);
        return tenant is null
            ? Forbid()
            : Ok(await orders.ListAsync(
                db.Orders.Where(order => order.TenantId == tenant.Id),
                filter,
                withCustomer: true,
                cancellationToken));
    }

    /// <summary>Resumo leve que o painel aberto consulta para avisar a chegada de pedidos.</summary>
    [HttpGet("summary")]
    [ProducesResponseType<OrderSummaryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Summary(string tenantSlug, CancellationToken cancellationToken)
    {
        var tenant = await adminAccess.FindTenantAsync(User, tenantSlug, cancellationToken);
        if (tenant is null)
        {
            return Forbid();
        }

        var tenantOrders = db.Orders.Where(order => order.TenantId == tenant.Id);
        return Ok(new OrderSummaryResponse(
            await tenantOrders.MaxAsync(order => (int?)order.Number, cancellationToken) ?? 0,
            await tenantOrders.CountAsync(order => order.Status == OrderStatus.Pending, cancellationToken)));
    }

    /// <summary>Muda a situação do pedido. Cancelar devolve o estoque e não pode ser desfeito.</summary>
    [HttpPut("{orderId:guid}/status")]
    [ProducesResponseType<OrderResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ChangeStatus(
        string tenantSlug,
        Guid orderId,
        ChangeOrderStatusRequest request,
        CancellationToken cancellationToken)
    {
        var tenant = await adminAccess.FindTenantAsync(User, tenantSlug, cancellationToken);
        if (tenant is null)
        {
            return Forbid();
        }

        var result = await orders.ChangeStatusAsync(tenant.Id, orderId, request.Status, cancellationToken);
        return result.Order is null
            ? Problem(statusCode: result.StatusCode, title: result.Error)
            : Ok(result.Order);
    }
}
