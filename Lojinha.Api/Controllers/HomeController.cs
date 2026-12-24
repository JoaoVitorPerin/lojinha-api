using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Lojinha.Api.Data;
using Lojinha.Api.Models;
using Lojinha.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Lojinha.Api.Controllers;

[ApiController]
[Route("api/tenants/{tenantSlug}")]
public sealed class HomeController(
    AuthDbContext db,
    TenantAdminAccess adminAccess,
    ProductImageStorage storage,
    ProductImageCleaner cleaner) : ControllerBase
{
    [HttpGet("home")]
    [ProducesResponseType<HomeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(string tenantSlug, CancellationToken cancellationToken)
    {
        var tenant = await db.Tenants
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Slug == tenantSlug, cancellationToken);
        if (tenant is null)
        {
            return NotFound();
        }

        var home = await db.TenantHomes
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.TenantId == tenant.Id, cancellationToken);
        var content = home is null
            ? HomeContent.Default
            : JsonSerializer.Deserialize<HomeContent>(home.Content)!;
        return Ok(HomeResponse.From(content, tenant.Id, storage));
    }

    /// <summary>Substitui toda a página inicial da loja pela recebida.</summary>
    [HttpPut("admin/home")]
    [Authorize(Policy = TenantAuthService.AdminPolicy)]
    [ProducesResponseType<HomeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Update(
        string tenantSlug,
        SaveHomeRequest request,
        CancellationToken cancellationToken)
    {
        var tenant = await adminAccess.FindTenantAsync(User, tenantSlug, cancellationToken);
        if (tenant is null)
        {
            return Forbid();
        }

        var content = request.ToContent();
        var productIds = content.Carousels
            .SelectMany(carousel => carousel.ProductIds)
            .Distinct()
            .ToList();
        var found = await db.Products.CountAsync(
            product => product.TenantId == tenant.Id && productIds.Contains(product.Id),
            cancellationToken);
        if (found != productIds.Count)
        {
            return Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Um dos produtos escolhidos não existe nesta loja.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // Serializa gravações simultâneas, para o conteúdo e as imagens virem da mesma.
        await db.Database.ExecuteSqlAsync(
            $"select 1 from public.tenants where id = {tenant.Id} for update",
            cancellationToken);

        var home = await db.TenantHomes.SingleOrDefaultAsync(
            candidate => candidate.TenantId == tenant.Id,
            cancellationToken);
        if (home is null)
        {
            home = new TenantHome { TenantId = tenant.Id };
            db.TenantHomes.Add(home);
        }

        home.Content = JsonSerializer.Serialize(content);
        home.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);

        var imageIds = content.Banners.Select(banner => banner.ImageId).ToList();
        var discarded = await db.ProductImages
            .Where(image => image.HomeTenantId == tenant.Id && !imageIds.Contains(image.Id))
            .ExecuteUpdateAsync(
                updates => updates
                    .SetProperty(image => image.HomeTenantId, (Guid?)null)
                    .SetProperty(image => image.DiscardedAt, DateTimeOffset.UtcNow),
                cancellationToken);
        var used = await db.ProductImages
            .Where(image => imageIds.Contains(image.Id)
                && image.TenantId == tenant.Id
                && image.ProductId == null
                && image.StoreTenantId == null
                && image.DiscardedAt == null)
            .ExecuteUpdateAsync(
                updates => updates.SetProperty(image => image.HomeTenantId, tenant.Id),
                cancellationToken);
        if (used != imageIds.Count)
        {
            return Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "A imagem de um dos banners não está mais disponível. Remova-o e envie novamente.");
        }

        await transaction.CommitAsync(cancellationToken);
        if (discarded > 0)
        {
            cleaner.Wake();
        }

        return Ok(HomeResponse.From(content, tenant.Id, storage));
    }
}

/// <summary>Conteúdo gravado em "TenantHomes"."Content".</summary>
public sealed record HomeContent(
    IReadOnlyList<HomeBenefit> Benefits,
    IReadOnlyList<HomeBanner> Banners,
    IReadOnlyList<HomeCarousel> Carousels)
{
    /// <summary>Página das lojas que ainda não personalizaram a sua.</summary>
    public static readonly HomeContent Default = new(
        [
            new("pi-shopping-bag", "Pedido simples", "Escolha seus produtos com praticidade"),
            new("pi-whatsapp", "Atendimento próximo", "Fale diretamente com a nossa loja"),
            new("pi-truck", "Opções de entrega", "Confira a disponibilidade no checkout"),
            new("pi-star", "Avaliações de clientes", "Veja opiniões sobre os produtos"),
            new("pi-sparkles", "Novidades da loja", "Descubra produtos em destaque")
        ],
        [],
        [
            new("Novos produtos", HomeCarousel.Newest, []),
            new("Ofertas especiais", HomeCarousel.Offers, [])
        ]);
}

public sealed record HomeBenefit(string Icon, string Title, string? Subtitle);

public sealed record HomeBanner(Guid ImageId, string Title);

public sealed record HomeCarousel(string Title, string Type, IReadOnlyList<Guid> ProductIds)
{
    public const string Selected = "selecionados";
    public const string Newest = "novidades";
    public const string Offers = "ofertas";
}

public sealed class SaveHomeRequest : IValidatableObject
{
    // Bem acima do uso esperado; só evitam que a página cresça sem controle.
    private const int MaxBenefits = 12;
    private const int MaxBanners = 30;
    private const int MaxCarousels = 30;

    [Required]
    [MaxLength(MaxBenefits, ErrorMessage = "A página pode ter até 12 benefícios.")]
    public List<SaveHomeBenefit> Beneficios { get; init; } = [];

    [Required]
    [MaxLength(MaxBanners, ErrorMessage = "A página pode ter até 30 banners.")]
    public List<SaveHomeBanner> Banners { get; init; } = [];

    [Required]
    [MaxLength(MaxCarousels, ErrorMessage = "A página pode ter até 30 carrosséis.")]
    public List<SaveHomeCarousel> Carrosseis { get; init; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Beneficios.Contains(null!) || Banners.Contains(null!) || Carrosseis.Contains(null!))
        {
            yield return new ValidationResult("A página inicial tem um item vazio.");
            yield break;
        }

        if (Banners.DistinctBy(banner => banner.ImagemId).Count() != Banners.Count)
        {
            yield return new ValidationResult(
                "A mesma imagem não pode aparecer em dois banners.",
                [nameof(Banners)]);
        }
    }

    public HomeContent ToContent()
    {
        return new HomeContent(
            [.. Beneficios.Select(benefit => new HomeBenefit(
                benefit.Icone,
                benefit.Titulo.Trim(),
                string.IsNullOrWhiteSpace(benefit.Subtitulo) ? null : benefit.Subtitulo.Trim()))],
            [.. Banners.Select(banner => new HomeBanner(banner.ImagemId, banner.Titulo.Trim()))],
            [.. Carrosseis.Select(carousel => new HomeCarousel(
                carousel.Titulo.Trim(),
                carousel.Tipo,
                carousel.Tipo == HomeCarousel.Selected ? carousel.ProdutoIds : []))]);
    }
}

public sealed class SaveHomeBenefit
{
    [Required(ErrorMessage = "Escolha o ícone do benefício.")]
    [StringLength(40)]
    [RegularExpression("^pi-[a-z0-9]+(-[a-z0-9]+)*$", ErrorMessage = "O ícone do benefício é inválido.")]
    public string Icone { get; init; } = string.Empty;

    [Required(ErrorMessage = "Informe o título do benefício.")]
    [StringLength(40, ErrorMessage = "O título do benefício deve ter até 40 caracteres.")]
    public string Titulo { get; init; } = string.Empty;

    [StringLength(80, ErrorMessage = "O subtítulo do benefício deve ter até 80 caracteres.")]
    public string? Subtitulo { get; init; }
}

public sealed class SaveHomeBanner
{
    public Guid ImagemId { get; init; }

    [Required(ErrorMessage = "Informe o título do banner.")]
    [StringLength(80, ErrorMessage = "O título do banner deve ter até 80 caracteres.")]
    public string Titulo { get; init; } = string.Empty;
}

public sealed class SaveHomeCarousel : IValidatableObject
{
    [Required(ErrorMessage = "Informe o título do carrossel.")]
    [StringLength(60, ErrorMessage = "O título do carrossel deve ter até 60 caracteres.")]
    public string Titulo { get; init; } = string.Empty;

    [Required]
    [AllowedValues(
        HomeCarousel.Selected,
        HomeCarousel.Newest,
        HomeCarousel.Offers,
        ErrorMessage = "O tipo do carrossel é inválido.")]
    public string Tipo { get; init; } = string.Empty;

    [Required]
    [MaxLength(100, ErrorMessage = "O carrossel pode ter até 100 produtos.")]
    public List<Guid> ProdutoIds { get; init; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Tipo == HomeCarousel.Selected && ProdutoIds.Count == 0)
        {
            yield return new ValidationResult(
                "Escolha ao menos um produto para o carrossel.",
                [nameof(ProdutoIds)]);
        }

        if (ProdutoIds.Distinct().Count() != ProdutoIds.Count)
        {
            yield return new ValidationResult(
                "O mesmo produto não pode aparecer duas vezes no carrossel.",
                [nameof(ProdutoIds)]);
        }
    }
}

public sealed record HomeBenefitResponse(string Icone, string Titulo, string? Subtitulo);

public sealed record HomeBannerResponse(string ImagemId, string ImagemUrl, string Titulo);

public sealed record HomeCarouselResponse(string Titulo, string Tipo, IReadOnlyList<Guid> ProdutoIds);

public sealed record HomeResponse(
    IReadOnlyList<HomeBenefitResponse> Beneficios,
    IReadOnlyList<HomeBannerResponse> Banners,
    IReadOnlyList<HomeCarouselResponse> Carrosseis)
{
    public static HomeResponse From(HomeContent content, Guid tenantId, ProductImageStorage storage)
    {
        return new HomeResponse(
            [.. content.Benefits.Select(benefit =>
                new HomeBenefitResponse(benefit.Icon, benefit.Title, benefit.Subtitle))],
            [.. content.Banners.Select(banner => new HomeBannerResponse(
                banner.ImageId.ToString(),
                storage.PublicUrl(new ProductImage { Id = banner.ImageId, TenantId = tenantId }.FullPath),
                banner.Title))],
            [.. content.Carousels.Select(carousel =>
                new HomeCarouselResponse(carousel.Title, carousel.Type, carousel.ProductIds))]);
    }
}
