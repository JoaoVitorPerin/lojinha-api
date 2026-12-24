using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using Lojinha.Api.Data;
using Lojinha.Api.Models;
using Lojinha.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Lojinha.Api.Controllers;

[ApiController]
[Route("api/tenants/{tenantSlug}")]
public sealed class StoreController(
    AuthDbContext db,
    StoreEditor editor,
    TenantAdminAccess adminAccess) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<StoreResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(string tenantSlug, CancellationToken cancellationToken)
    {
        var tenant = await db.Tenants
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Slug == tenantSlug, cancellationToken);
        return tenant is null ? NotFound() : Ok(StoreResponse.From(tenant));
    }

    [HttpGet("admin/store")]
    [Authorize(Policy = TenantAuthService.AdminPolicy)]
    [ProducesResponseType<StoreResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetForAdmin(
        string tenantSlug,
        CancellationToken cancellationToken)
    {
        var tenant = await adminAccess.FindTenantAsync(User, tenantSlug, cancellationToken);
        return tenant is null ? Forbid() : Ok(StoreResponse.From(tenant));
    }

    [HttpPut("admin/store")]
    [Authorize(Policy = TenantAuthService.AdminPolicy)]
    [ProducesResponseType<StoreResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Update(
        string tenantSlug,
        UpdateStoreRequest request,
        CancellationToken cancellationToken)
    {
        var tenant = await adminAccess.FindTenantAsync(User, tenantSlug, cancellationToken);
        if (tenant is null)
        {
            return Forbid();
        }

        return await editor.SaveAsync(tenant, request, cancellationToken) is { } error
            ? Problem(statusCode: StatusCodes.Status400BadRequest, title: error)
            : Ok(StoreResponse.From(tenant));
    }
}

/// <summary>Dados editáveis pelo lojista e pela conta master, com as mesmas regras.</summary>
public class UpdateStoreRequest : IValidatableObject
{
    [Required(ErrorMessage = "Informe o nome da loja.")]
    [StringLength(100, ErrorMessage = "O nome da loja deve ter até 100 caracteres.")]
    public string Nome { get; init; } = string.Empty;

    [Required(ErrorMessage = "Informe o WhatsApp da loja.")]
    [StringLength(25, ErrorMessage = "Informe um WhatsApp válido.")]
    public string Whatsapp { get; init; } = string.Empty;

    [StringLength(500, ErrorMessage = "O endereço do logo deve ter até 500 caracteres.")]
    public string? LogoUrl { get; init; }

    [StringLength(500, ErrorMessage = "O endereço do favicon deve ter até 500 caracteres.")]
    public string? FaviconUrl { get; init; }

    /// <summary>Imagem recém-enviada para ser o logo; substitui <see cref="LogoUrl"/>.</summary>
    public Guid? LogoImagemId { get; init; }

    /// <summary>Imagem recém-enviada para ser o favicon; substitui <see cref="FaviconUrl"/>.</summary>
    public Guid? FaviconImagemId { get; init; }

    [Required(ErrorMessage = "Informe as cores da loja.")]
    public StoreThemeRequest Tema { get; init; } = new();

    /// <summary>Copia os campos simples; as imagens enviadas são tratadas por StoreEditor.</summary>
    public void ApplyTo(TenantRecord tenant)
    {
        tenant.Name = Nome.Trim();
        tenant.WhatsApp = Regex.Replace(Whatsapp, "[^0-9]", string.Empty);
        tenant.LogoUrl = NormalizeOptional(LogoUrl);
        tenant.FaviconUrl = NormalizeOptional(FaviconUrl);
        tenant.PrimaryColor = Tema.Primaria;
        tenant.BackgroundColor = Tema.Fundo;
        tenant.TextColor = Tema.Texto;
    }

    private static string? NormalizeOptional(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    public virtual IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!Regex.IsMatch(Regex.Replace(Whatsapp, "[^0-9]", string.Empty), @"^55[0-9]{10,11}\z"))
        {
            yield return new ValidationResult(
                "Informe o WhatsApp com código do país (55), DDD e número.",
                [nameof(Whatsapp)]);
        }

        // Um Supabase local usa http://; os arquivos do próprio Storage são aceitos assim mesmo.
        var storage = validationContext.GetRequiredService<ProductImageStorage>();
        bool IsAllowed(string? url) =>
            ImageUrlValidator.IsAllowed(url) || storage.IsPublicUrl(url!.Trim());

        if (!IsAllowed(LogoUrl))
        {
            yield return new ValidationResult(
                "O logo deve usar um endereço https:// ou um caminho iniciado por /.",
                [nameof(LogoUrl)]);
        }

        if (!IsAllowed(FaviconUrl))
        {
            yield return new ValidationResult(
                "O favicon deve usar um endereço https:// ou um caminho iniciado por /.",
                [nameof(FaviconUrl)]);
        }
    }
}

public sealed class StoreThemeRequest
{
    private const string ColorPattern = "^#[0-9a-fA-F]{6}$";
    private const string ColorMessage = "Informe as cores no formato #RRGGBB.";

    [Required(ErrorMessage = ColorMessage)]
    [RegularExpression(ColorPattern, ErrorMessage = ColorMessage)]
    public string Primaria { get; init; } = string.Empty;

    [Required(ErrorMessage = ColorMessage)]
    [RegularExpression(ColorPattern, ErrorMessage = ColorMessage)]
    public string Fundo { get; init; } = string.Empty;

    [Required(ErrorMessage = ColorMessage)]
    [RegularExpression(ColorPattern, ErrorMessage = ColorMessage)]
    public string Texto { get; init; } = string.Empty;
}

public sealed record StoreThemeResponse(string Primaria, string Fundo, string Texto);

public sealed record StoreResponse(
    string Id,
    string Slug,
    string Nome,
    string? LogoUrl,
    string? FaviconUrl,
    string Whatsapp,
    StoreThemeResponse Tema)
{
    public static StoreResponse From(TenantRecord tenant)
    {
        return new StoreResponse(
            tenant.Id.ToString(),
            tenant.Slug,
            tenant.Name,
            tenant.LogoUrl,
            tenant.FaviconUrl,
            tenant.WhatsApp,
            new StoreThemeResponse(tenant.PrimaryColor, tenant.BackgroundColor, tenant.TextColor));
    }
}
