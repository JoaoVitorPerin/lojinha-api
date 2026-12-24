using System.Security.Claims;
using Lojinha.Api.Data;
using Lojinha.Api.Models;
using Lojinha.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Lojinha.Api.Controllers;

/// <summary>Pedidos do cliente autenticado.</summary>
[ApiController]
[Authorize]
[Route("api/tenants/{tenantSlug}/me/orders")]
public sealed class OrdersController(AuthDbContext db, OrderService orders) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<OrderPageResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        string tenantSlug,
        [FromQuery] OrderFilter filter,
        CancellationToken cancellationToken)
    {
        return TryGetTenantScope(tenantSlug, out var userId, out var tenantId)
            ? Ok(await orders.ListAsync(
                CustomerOrders(userId, tenantId), filter, withCustomer: false, cancellationToken))
            : NotFound();
    }

    [HttpGet("{orderId:guid}")]
    [ProducesResponseType<OrderResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(
        string tenantSlug,
        Guid orderId,
        CancellationToken cancellationToken)
    {
        if (!TryGetTenantScope(tenantSlug, out var userId, out var tenantId))
        {
            return NotFound();
        }

        var order = await CustomerOrders(userId, tenantId)
            .AsNoTracking()
            .Include(candidate => candidate.Items)
            .SingleOrDefaultAsync(candidate => candidate.Id == orderId, cancellationToken);
        return order is null ? NotFound() : Ok(await orders.ToResponseAsync(order, cancellationToken));
    }

    /// <summary>Cria o pedido com os preços atuais da loja e reserva o estoque dos tamanhos.</summary>
    [HttpPost]
    [ProducesResponseType<OrderResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<OrderResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Create(
        string tenantSlug,
        CreateOrderRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetTenantScope(tenantSlug, out var userId, out var tenantId))
        {
            return NotFound();
        }

        var result = await orders.CreateAsync(tenantId, userId, request, cancellationToken);
        return result.Order is null
            ? Problem(statusCode: result.StatusCode, title: result.Error)
            : StatusCode(result.StatusCode, result.Order);
    }

    private IQueryable<Order> CustomerOrders(Guid userId, Guid tenantId)
    {
        return db.Orders.Where(order => order.UserId == userId && order.TenantId == tenantId);
    }

    private bool TryGetTenantScope(string tenantSlug, out Guid userId, out Guid tenantId)
    {
        userId = Guid.Empty;
        tenantId = Guid.Empty;
        return string.Equals(User.FindFirstValue("tenant_slug"), tenantSlug, StringComparison.Ordinal)
            && Guid.TryParse(User.FindFirstValue("sub"), out userId)
            && Guid.TryParse(User.FindFirstValue("tenant_id"), out tenantId);
    }
}
