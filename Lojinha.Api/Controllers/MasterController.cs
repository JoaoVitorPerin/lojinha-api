using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Lojinha.Api.Data;
using Lojinha.Api.Models;
using Lojinha.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Lojinha.Api.Controllers;

/// <summary>Administração da plataforma. Só contas master entram; nenhuma rota pertence a uma loja.</summary>
[ApiController]
[Authorize(Policy = PlatformAdminAuth.Policy)]
[Route("api/master")]
public sealed class MasterController(
    AuthDbContext db,
    PlatformAdminAuth auth,
    TenantAuthService tenantAuth,
    StoreEditor editor,
    ProductImageService images,
    ProductImageStorage storage,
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

    /// <summary>Cadastra a loja e a conta do dono, com uma senha gerada e devolvida só aqui.</summary>
    [HttpPost("tenants")]
    [ProducesResponseType<CreatedTenantResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateTenant(
        CreateTenantRequest request,
        CancellationToken cancellationToken)
    {
        var tenant = new TenantRecord
        {
            Id = Guid.NewGuid(),
            Slug = request.Slug,
            CreatedAt = DateTimeOffset.UtcNow
        };
        request.ApplyTo(tenant);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.Tenants.Add(tenant);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            return Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Já existe uma loja com este endereço.");
        }

        var access = await tenantAuth.GrantAdminAsync(
            tenant, request.DonoNome, request.DonoEmail, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation(
            "Loja {TenantId} cadastrada pela conta master {AdminId}.",
            tenant.Id,
            User.FindFirstValue("sub"));
        return StatusCode(
            StatusCodes.Status201Created,
            new CreatedTenantResponse(tenant.Id, tenant.Slug, access));
    }

    [HttpGet("tenants/{tenantId:guid}")]
    [ProducesResponseType<MasterTenantDetailResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetTenant(Guid tenantId, CancellationToken cancellationToken)
    {
        var tenant = await db.Tenants.FindAsync([tenantId], cancellationToken);
        if (tenant is null)
        {
            return TenantNotFound();
        }

        var admins = await db.Users
            .Where(user => user.TenantId == tenantId && user.IsAdmin)
            .OrderBy(user => user.CreatedAt)
            .Select(user => new MasterTenantAdminResponse(user.FullName, user.Email!))
            .ToListAsync(cancellationToken);
        return Ok(new MasterTenantDetailResponse(StoreResponse.From(tenant), admins));
    }

    /// <summary>Edita os dados da loja, mesmo suspensa. O slug não muda.</summary>
    [HttpPut("tenants/{tenantId:guid}")]
    [ProducesResponseType<StoreResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateTenant(
        Guid tenantId,
        UpdateStoreRequest request,
        CancellationToken cancellationToken)
    {
        var tenant = await db.Tenants.FindAsync([tenantId], cancellationToken);
        if (tenant is null)
        {
            return TenantNotFound();
        }

        if (await editor.SaveAsync(tenant, request, cancellationToken) is { } error)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: error);
        }

        logger.LogInformation(
            "Loja {TenantId} editada pela conta master {AdminId}.",
            tenantId,
            User.FindFirstValue("sub"));
        return Ok(StoreResponse.From(tenant));
    }

    /// <summary>
    /// Recebe um logo ou favicon ainda sem uso. É apagado depois de uma hora se o seu ID não for
    /// enviado ao editar a loja.
    /// </summary>
    [HttpPost("tenants/{tenantId:guid}/images")]
    [RequestSizeLimit(ImageUpload.MaxRequestBytes)]
    [ProducesResponseType<ProductImageResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> UploadImage(
        Guid tenantId,
        IFormFile arquivo,
        CancellationToken cancellationToken)
    {
        return await db.Tenants.AnyAsync(tenant => tenant.Id == tenantId, cancellationToken)
            ? await this.ReceiveImageAsync(
                tenantId, arquivo, images, storage, logger, cancellationToken)
            : TenantNotFound();
    }

    /// <summary>
    /// Dá acesso ao painel da loja, ou uma senha nova a quem já tem conta nela.
    /// </summary>
    [HttpPost("tenants/{tenantId:guid}/admins")]
    [ProducesResponseType<GrantedAdminAccess>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> GrantAdmin(
        Guid tenantId,
        GrantAdminRequest request,
        CancellationToken cancellationToken)
    {
        var tenant = await db.Tenants.FindAsync([tenantId], cancellationToken);
        if (tenant is null)
        {
            return TenantNotFound();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var access = await tenantAuth.GrantAdminAsync(
                tenant, request.Nome, request.Email, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            logger.LogInformation(
                "Acesso ao painel da loja {TenantId} concedido pela conta master {AdminId}.",
                tenantId,
                User.FindFirstValue("sub"));
            return Ok(access);
        }
        catch (Exception exception)
            when (exception is InvalidAccountException
                || (exception is DbUpdateException update && IsUniqueViolation(update)))
        {
            return Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Esta conta acabou de ser alterada. Tente novamente.");
        }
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
        return tenant is null ? TenantNotFound() : Ok(tenant);
    }

    private ObjectResult TenantNotFound()
    {
        return Problem(statusCode: StatusCodes.Status404NotFound, title: "Loja não encontrada.");
    }

    private static bool IsUniqueViolation(DbUpdateException exception)
    {
        return exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation
        };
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

public sealed class CreateTenantRequest : UpdateStoreRequest
{
    // Endereços do próprio site; a restrição CK_tenants_reserved_slug repete esta lista.
    private static readonly string[] ReservedSlugs = ["master", "loja-indisponivel", "nao-encontrada"];

    [Required(ErrorMessage = "Informe o endereço da loja.")]
    public string Slug { get; init; } = string.Empty;

    [Required(ErrorMessage = "Informe o nome do dono.")]
    [StringLength(100, ErrorMessage = "O nome do dono deve ter até 100 caracteres.")]
    public string DonoNome { get; init; } = string.Empty;

    [Required(ErrorMessage = "Informe o e-mail do dono.")]
    [StringLength(254, ErrorMessage = "Informe um e-mail válido.")]
    [EmailAddress(ErrorMessage = "Informe um e-mail válido.")]
    public string DonoEmail { get; init; } = string.Empty;

    public override IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        foreach (var error in base.Validate(validationContext))
        {
            yield return error;
        }

        if (LogoImagemId is not null || FaviconImagemId is not null)
        {
            yield return new ValidationResult(
                "As imagens pertencem a uma loja; envie-as depois do cadastro.",
                [nameof(LogoImagemId)]);
        }

        if (!Regex.IsMatch(Slug, @"^[a-z0-9]([a-z0-9-]{0,38}[a-z0-9])?\z"))
        {
            yield return new ValidationResult(
                "O endereço deve ter até 40 letras minúsculas sem acento, números ou hifens.",
                [nameof(Slug)]);
        }
        else if (ReservedSlugs.Contains(Slug))
        {
            yield return new ValidationResult(
                "Este endereço é usado pelo próprio site. Escolha outro.",
                [nameof(Slug)]);
        }
    }
}

public sealed class GrantAdminRequest
{
    /// <summary>Usado só quando o e-mail ainda não tem conta na loja.</summary>
    [Required(ErrorMessage = "Informe o nome.")]
    [StringLength(100, ErrorMessage = "O nome deve ter até 100 caracteres.")]
    public string Nome { get; init; } = string.Empty;

    [Required(ErrorMessage = "Informe o e-mail.")]
    [StringLength(254, ErrorMessage = "Informe um e-mail válido.")]
    [EmailAddress(ErrorMessage = "Informe um e-mail válido.")]
    public string Email { get; init; } = string.Empty;
}

public sealed record CreatedTenantResponse(Guid Id, string Slug, GrantedAdminAccess Acesso);

public sealed record MasterTenantAdminResponse(string Nome, string Email);

public sealed record MasterTenantDetailResponse(
    StoreResponse Loja,
    IReadOnlyList<MasterTenantAdminResponse> Administradores);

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
