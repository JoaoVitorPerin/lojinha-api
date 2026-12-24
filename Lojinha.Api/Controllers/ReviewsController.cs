using System.Security.Claims;
using Lojinha.Api.Data;
using Lojinha.Api.Models;
using Lojinha.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Lojinha.Api.Controllers;

/// <summary>Avaliações dos produtos: públicas na loja, escritas por quem comprou e moderadas no painel.</summary>
[ApiController]
[Route("api/tenants/{tenantSlug}")]
public sealed class ReviewsController(
    AuthDbContext db,
    TenantAdminAccess adminAccess,
    ProductImageStorage storage) : ControllerBase
{
    private const int MaxPending = 100;
    private const int MaxAuthorName = 50;

    [HttpGet("products/{productId:guid}/reviews")]
    [ProducesResponseType<ProductReviewsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ListForProduct(
        string tenantSlug,
        Guid productId,
        [FromQuery] ReviewPageFilter filter,
        CancellationToken cancellationToken)
    {
        var exists = await db.Products.AnyAsync(
            product => product.Id == productId
                && product.IsActive
                && db.Tenants.Any(tenant => tenant.Id == product.TenantId && tenant.Slug == tenantSlug),
            cancellationToken);
        if (!exists)
        {
            return NotFound();
        }

        var visible = db.ProductReviews.AsNoTracking()
            .Where(review => review.ProductId == productId && !review.IsHidden);
        var summary = await visible
            .GroupBy(_ => 1)
            .Select(group => new { Total = group.Count(), Average = group.Average(review => (double)review.Rating) })
            .SingleOrDefaultAsync(cancellationToken);
        var (page, hasMore) = await PageAsync(visible, filter, cancellationToken);
        return Ok(new ProductReviewsResponse(
            page.Select(ReviewResponse.From).ToList(),
            hasMore,
            summary?.Total ?? 0,
            summary is null ? null : Math.Round(summary.Average, 1, MidpointRounding.AwayFromZero)));
    }

    /// <summary>Produtos que o cliente recebeu e ainda não avaliou, do pedido mais novo ao mais antigo.</summary>
    [HttpGet("me/reviews")]
    [Authorize]
    [ProducesResponseType<PendingReviewsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListPending(string tenantSlug, CancellationToken cancellationToken)
    {
        if (!TryGetTenantScope(tenantSlug, out var userId, out var tenantId))
        {
            return NotFound();
        }

        var pending = await ReceivedItems(userId, tenantId)
            .Where(item => !db.ProductReviews.Any(
                review => review.UserId == userId && review.ProductId == item.ProductId))
            .GroupBy(item => item.ProductId)
            .Select(group => new
            {
                ProductId = group.Key,
                Number = group.Max(item => item.OrderNumber),
                BoughtAt = group.Max(item => item.BoughtAt)
            })
            .OrderByDescending(item => item.Number)
            .ThenBy(item => item.ProductId)
            .Take(MaxPending)
            .ToListAsync(cancellationToken);
        var products = await db.LoadPreviewsAsync(
            storage, pending.Select(item => item.ProductId).ToList(), cancellationToken);
        return Ok(new PendingReviewsResponse(
            pending
                .Where(item => products.ContainsKey(item.ProductId))
                .Select(item => new PendingReviewResponse(
                    item.ProductId,
                    products[item.ProductId].Name,
                    products[item.ProductId].ImageUrl,
                    item.Number,
                    item.BoughtAt))
                .ToList(),
            await db.ProductReviews.CountAsync(
                review => review.UserId == userId && review.TenantId == tenantId,
                cancellationToken)));
    }

    /// <summary>Publica a avaliação de um produto que o cliente já recebeu, uma única vez.</summary>
    [HttpPost("me/reviews")]
    [Authorize]
    [ProducesResponseType<ReviewResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(
        string tenantSlug,
        CreateReviewRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetTenantScope(tenantSlug, out var userId, out var tenantId))
        {
            return NotFound();
        }

        var productId = request.ProdutoId!.Value;
        if (!await ReceivedItems(userId, tenantId).AnyAsync(
                item => item.ProductId == productId, cancellationToken))
        {
            return Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Você pode avaliar um produto depois que a loja marcar o pedido como entregue.");
        }

        var fullName = await db.Users
            .Where(user => user.Id == userId && user.TenantId == tenantId)
            .Select(user => user.FullName)
            .SingleOrDefaultAsync(cancellationToken);
        var review = new ProductReview
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ProductId = productId,
            UserId = userId,
            Rating = (short)request.Nota,
            Title = request.Titulo.Trim(),
            Comment = string.IsNullOrWhiteSpace(request.Comentario) ? null : request.Comentario.Trim(),
            AuthorName = request.Anonimo ? null : FirstName(fullName),
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.ProductReviews.Add(review);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation,
                ConstraintName: "UX_ProductReviews_UserId_ProductId"
            })
        {
            return Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Você já avaliou este produto.");
        }

        return StatusCode(StatusCodes.Status201Created, ReviewResponse.From(review));
    }

    [HttpGet("admin/reviews")]
    [Authorize(Policy = TenantAuthService.AdminPolicy)]
    [ProducesResponseType<AdminReviewPageResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> ListForAdmin(
        string tenantSlug,
        [FromQuery] ReviewPageFilter filter,
        CancellationToken cancellationToken)
    {
        var tenant = await adminAccess.FindTenantAsync(User, tenantSlug, cancellationToken);
        if (tenant is null)
        {
            return Forbid();
        }

        var (page, hasMore) = await PageAsync(
            db.ProductReviews.AsNoTracking().Where(review => review.TenantId == tenant.Id),
            filter,
            cancellationToken);
        var productIds = page.Select(review => review.ProductId).Distinct().ToList();
        var names = await db.Products
            .Where(product => productIds.Contains(product.Id))
            .ToDictionaryAsync(product => product.Id, product => product.Name, cancellationToken);
        return Ok(new AdminReviewPageResponse(
            page.Select(review => new AdminReviewResponse(
                review.ProductId,
                names.GetValueOrDefault(review.ProductId, string.Empty),
                review.IsHidden,
                ReviewResponse.From(review))).ToList(),
            hasMore));
    }

    /// <summary>Oculta ou volta a mostrar a avaliação na loja; o texto do cliente nunca é alterado.</summary>
    [HttpPut("admin/reviews/{reviewId:guid}/visibility")]
    [Authorize(Policy = TenantAuthService.AdminPolicy)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ChangeVisibility(
        string tenantSlug,
        Guid reviewId,
        ReviewVisibilityRequest request,
        CancellationToken cancellationToken)
    {
        var tenant = await adminAccess.FindTenantAsync(User, tenantSlug, cancellationToken);
        if (tenant is null)
        {
            return Forbid();
        }

        var updated = await db.ProductReviews
            .Where(review => review.Id == reviewId && review.TenantId == tenant.Id)
            .ExecuteUpdateAsync(
                updates => updates.SetProperty(review => review.IsHidden, request.Oculta!.Value),
                cancellationToken);
        return updated == 0
            ? Problem(statusCode: StatusCodes.Status404NotFound, title: "Avaliação não encontrada nesta loja.")
            : NoContent();
    }

    /// <summary>Itens dos pedidos entregues ao cliente nesta loja.</summary>
    private IQueryable<ReceivedItem> ReceivedItems(Guid userId, Guid tenantId)
    {
        return db.Orders
            .Where(order => order.UserId == userId
                && order.TenantId == tenantId
                && order.Status == OrderStatus.Delivered)
            .SelectMany(
                order => order.Items.Where(item => item.ProductId != null),
                (order, item) => new ReceivedItem
                {
                    ProductId = item.ProductId!.Value,
                    OrderNumber = order.Number,
                    BoughtAt = order.CreatedAt
                });
    }

    private static async Task<(List<ProductReview> Page, bool HasMore)> PageAsync(
        IQueryable<ProductReview> reviews,
        ReviewPageFilter filter,
        CancellationToken cancellationToken)
    {
        if (filter.Antes is { } before)
        {
            reviews = reviews.Where(review => review.Id < before);
        }

        // Uma a mais só para saber se existe próxima página.
        var page = await reviews
            .OrderByDescending(review => review.Id)
            .Take(filter.Tamanho + 1)
            .ToListAsync(cancellationToken);
        return (page.Take(filter.Tamanho).ToList(), page.Count > filter.Tamanho);
    }

    private static string? FirstName(string? fullName)
    {
        var name = fullName?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return name is { Length: > MaxAuthorName } ? name[..MaxAuthorName] : name;
    }

    private bool TryGetTenantScope(string tenantSlug, out Guid userId, out Guid tenantId)
    {
        userId = Guid.Empty;
        tenantId = Guid.Empty;
        return string.Equals(User.FindFirstValue("tenant_slug"), tenantSlug, StringComparison.Ordinal)
            && Guid.TryParse(User.FindFirstValue("sub"), out userId)
            && Guid.TryParse(User.FindFirstValue("tenant_id"), out tenantId);
    }

    private sealed class ReceivedItem
    {
        public Guid ProductId { get; init; }

        public int OrderNumber { get; init; }

        public DateTimeOffset BoughtAt { get; init; }
    }
}
