using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Lojinha.Api.Data;
using Lojinha.Api.Models;
using Lojinha.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Lojinha.Api.Controllers;

/// <summary>Administração da plataforma. Só contas master entram; nenhuma rota pertence a uma loja.</summary>
[ApiController]
[Authorize(Policy = PlatformAdminAuth.Policy)]
[Route("api/master")]
public sealed class MasterController(
    AuthDbContext db,
    PlatformAdminAuth auth,
    TenantSuspension suspension,
    ILogger<MasterController> logger) : ControllerBase
{
    [HttpPost("auth/login")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [ProducesResponseType<MasterSessionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Login(LoginRequest request, CancellationToken cancellationToken)
    {
        var token = await auth.LoginAsync(request.Email, request.Password, cancellationToken);
        return token is null
            ? Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "Não foi possível autenticar com essas credenciais.")
            : Ok(new MasterSessionResponse(
                token, (int)PlatformAdminAuth.TokenLifetime.TotalSeconds));
    }

    [HttpPost("auth/logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        await auth.LogoutAsync(User, cancellationToken);
        return NoContent();
    }

    [HttpGet("tenants")]
    [ProducesResponseType<IReadOnlyList<MasterTenantResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListTenants(CancellationToken cancellationToken)
    {
        return Ok(await Project(db.Tenants.OrderBy(tenant => tenant.Name).ThenBy(tenant => tenant.Id))
            .ToListAsync(cancellationToken));
    }

    /// <summary>Suspende ou reativa a loja. Nenhum dado é apagado.</summary>
    [HttpPut("tenants/{tenantId:guid}/status")]
    [ProducesResponseType<MasterTenantResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateStatus(
        Guid tenantId,
        UpdateTenantStatusRequest request,
        CancellationToken cancellationToken)
    {
        var active = request.Ativo!.Value;
        // Repetir a suspensão mantém a data da primeira.
        var changed = await db.Tenants
            .Where(tenant => tenant.Id == tenantId && (tenant.SuspendedAt == null) != active)
            .ExecuteUpdateAsync(
                updates => updates.SetProperty(
                    tenant => tenant.SuspendedAt,
                    active ? (DateTimeOffset?)null : DateTimeOffset.UtcNow),
                cancellationToken);
        if (changed > 0)
        {
            // A mudança já foi gravada: atualiza a memória mesmo se o navegador desistir da resposta.
            await suspension.RefreshAsync(CancellationToken.None);
            logger.LogInformation(
                "Loja {TenantId} {Action} pela conta master {AdminId}.",
                tenantId,
                active ? "reativada" : "suspensa",
                User.FindFirstValue("sub"));
        }

        var tenant = await Project(db.Tenants.Where(candidate => candidate.Id == tenantId))
            .SingleOrDefaultAsync(cancellationToken);
        return tenant is null
            ? Problem(statusCode: StatusCodes.Status404NotFound, title: "Loja não encontrada.")
            : Ok(tenant);
    }

    private IQueryable<MasterTenantResponse> Project(IQueryable<TenantRecord> tenants)
    {
        return tenants.Select(tenant => new MasterTenantResponse(
            tenant.Id,
            tenant.Slug,
            tenant.Name,
            tenant.WhatsApp,
            tenant.CreatedAt,
            tenant.SuspendedAt,
            db.Products.Count(product => product.TenantId == tenant.Id && product.IsActive)));
    }
}

public sealed class UpdateTenantStatusRequest
{
    [Required(ErrorMessage = "Informe se a loja está ativa.")]
    public bool? Ativo { get; init; }
}

public sealed record MasterSessionResponse(string AccessToken, int ExpiresIn);

/// <param name="SuspensaEm">Nulo quando a loja está ativa.</param>
public sealed record MasterTenantResponse(
    Guid Id,
    string Slug,
    string Nome,
    string Whatsapp,
    DateTimeOffset CriadaEm,
    DateTimeOffset? SuspensaEm,
    int ProdutosAtivos);
