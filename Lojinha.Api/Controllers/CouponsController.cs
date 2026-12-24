using Lojinha.Api.Data;
using Lojinha.Api.Models;
using Lojinha.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Lojinha.Api.Controllers;

/// <summary>Cupons da loja: consultados no carrinho e cadastrados no painel.</summary>
[ApiController]
[Route("api/tenants/{tenantSlug}")]
public sealed class CouponsController(AuthDbContext db, TenantAdminAccess adminAccess) : ControllerBase
{
    /// <summary>Regras de um cupom que ainda pode ser usado. O limite de consultas dificulta adivinhar códigos.</summary>
    [HttpGet("coupons/{code}")]
    [EnableRateLimiting("coupon")]
    [ProducesResponseType<CouponResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(
        string tenantSlug,
        string code,
        CancellationToken cancellationToken)
    {
        var normalized = Coupon.NormalizeCode(code);
        var coupon = await db.Coupons
            .AsNoTracking()
            .Where(Coupon.IsUsable())
            .SingleOrDefaultAsync(
                candidate => candidate.Code == normalized
                    && db.Tenants.Any(tenant => tenant.Id == candidate.TenantId && tenant.Slug == tenantSlug),
                cancellationToken);
        return coupon is null
            ? Problem(
                statusCode: StatusCodes.Status404NotFound,
                title: "Cupom inválido, vencido ou esgotado.")
            : Ok(CouponResponse.From(coupon));
    }

    [HttpGet("admin/coupons")]
    [Authorize(Policy = TenantAuthService.AdminPolicy)]
    [ProducesResponseType<IReadOnlyList<AdminCouponResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> List(string tenantSlug, CancellationToken cancellationToken)
    {
        var tenant = await adminAccess.FindTenantAsync(User, tenantSlug, cancellationToken);
        if (tenant is null)
        {
            return Forbid();
        }

        var coupons = await db.Coupons
            .AsNoTracking()
            .Where(coupon => coupon.TenantId == tenant.Id)
            .OrderByDescending(coupon => coupon.CreatedAt)
            .ThenBy(coupon => coupon.Id)
            .ToListAsync(cancellationToken);
        return Ok(coupons.Select(AdminCouponResponse.From).ToList());
    }

    [HttpPost("admin/coupons")]
    [Authorize(Policy = TenantAuthService.AdminPolicy)]
    [ProducesResponseType<AdminCouponResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(
        string tenantSlug,
        SaveCouponRequest request,
        CancellationToken cancellationToken)
    {
        var tenant = await adminAccess.FindTenantAsync(User, tenantSlug, cancellationToken);
        if (tenant is null)
        {
            return Forbid();
        }

        var coupon = new Coupon
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.Coupons.Add(coupon);
        return await SaveAsync(request, coupon, StatusCodes.Status201Created, cancellationToken);
    }

    /// <summary>Muda as regras para os próximos pedidos; os já feitos e a contagem de usos não mudam.</summary>
    [HttpPut("admin/coupons/{couponId:guid}")]
    [Authorize(Policy = TenantAuthService.AdminPolicy)]
    [ProducesResponseType<AdminCouponResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(
        string tenantSlug,
        Guid couponId,
        SaveCouponRequest request,
        CancellationToken cancellationToken)
    {
        var tenant = await adminAccess.FindTenantAsync(User, tenantSlug, cancellationToken);
        if (tenant is null)
        {
            return Forbid();
        }

        var coupon = await db.Coupons.SingleOrDefaultAsync(
            candidate => candidate.Id == couponId && candidate.TenantId == tenant.Id,
            cancellationToken);
        return coupon is null
            ? Problem(statusCode: StatusCodes.Status404NotFound, title: "Cupom não encontrado nesta loja.")
            : await SaveAsync(request, coupon, StatusCodes.Status200OK, cancellationToken);
    }

    private async Task<IActionResult> SaveAsync(
        SaveCouponRequest request,
        Coupon coupon,
        int successStatus,
        CancellationToken cancellationToken)
    {
        // "Uses" fica de fora: só os pedidos o alteram, e o EF grava apenas o que mudou aqui.
        coupon.Code = Coupon.NormalizeCode(request.Codigo);
        coupon.PercentOff = request.Percentual;
        coupon.CentsOff = request.ValorCentavos;
        coupon.Description = string.IsNullOrWhiteSpace(request.Descricao) ? null : request.Descricao.Trim();
        coupon.MinimumCents = request.MinimoCentavos;
        coupon.MaxUses = request.LimiteUsos;
        coupon.ValidUntil = request.ValidoAte;
        coupon.IsActive = request.Ativo;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation,
                ConstraintName: "UX_Coupons_TenantId_Code"
            })
        {
            return Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Já existe um cupom com esse código nesta loja.");
        }

        return StatusCode(successStatus, AdminCouponResponse.From(coupon));
    }
}
