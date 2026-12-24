using System.ComponentModel.DataAnnotations;
using Lojinha.Api.Data;
using Lojinha.Api.Models;
using Lojinha.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Lojinha.Api.Controllers;

[ApiController]
[Route("api/tenants/{tenantSlug}")]
public sealed class ProductsController(
    AuthDbContext db,
    TenantAdminAccess adminAccess) : ControllerBase
{
    [HttpGet("products")]
    [ProducesResponseType<IReadOnlyList<ProductResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> List(string tenantSlug, CancellationToken cancellationToken)
    {
        var tenant = await db.Tenants
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Slug == tenantSlug, cancellationToken);
        return tenant is null
            ? NotFound()
            : Ok(await ListAsync(tenant.Id, onlyActive: true, cancellationToken));
    }

    [HttpGet("admin/products")]
    [Authorize(Policy = TenantAuthService.AdminPolicy)]
    [ProducesResponseType<IReadOnlyList<ProductResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> ListForAdmin(
        string tenantSlug,
        CancellationToken cancellationToken)
    {
        var tenant = await adminAccess.FindTenantAsync(User, tenantSlug, cancellationToken);
        return tenant is null
            ? Forbid()
            : Ok(await ListAsync(tenant.Id, onlyActive: false, cancellationToken));
    }

    [HttpPost("admin/products")]
    [Authorize(Policy = TenantAuthService.AdminPolicy)]
    [ProducesResponseType<ProductResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Create(
        string tenantSlug,
        SaveProductRequest request,
        CancellationToken cancellationToken)
    {
        var tenant = await adminAccess.FindTenantAsync(User, tenantSlug, cancellationToken);
        if (tenant is null)
        {
            return Forbid();
        }

        if (!await CategoryBelongsToTenantAsync(request.CategoriaId, tenant.Id, cancellationToken))
        {
            return InvalidCategory();
        }

        var product = new Product
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            CreatedAt = DateTimeOffset.UtcNow
        };
        Apply(request, product);
        db.Products.Add(product);
        await db.SaveChangesAsync(cancellationToken);

        return StatusCode(StatusCodes.Status201Created, ProductResponse.From(product));
    }

    [HttpPut("admin/products/{productId:guid}")]
    [Authorize(Policy = TenantAuthService.AdminPolicy)]
    [ProducesResponseType<ProductResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update(
        string tenantSlug,
        Guid productId,
        SaveProductRequest request,
        CancellationToken cancellationToken)
    {
        var tenant = await adminAccess.FindTenantAsync(User, tenantSlug, cancellationToken);
        if (tenant is null)
        {
            return Forbid();
        }

        var product = await db.Products.SingleOrDefaultAsync(
            candidate => candidate.Id == productId && candidate.TenantId == tenant.Id,
            cancellationToken);
        if (product is null)
        {
            return Problem(
                statusCode: StatusCodes.Status404NotFound,
                title: "Produto não encontrado nesta loja.");
        }

        if (!await CategoryBelongsToTenantAsync(request.CategoriaId, tenant.Id, cancellationToken))
        {
            return InvalidCategory();
        }

        Apply(request, product);
        await db.SaveChangesAsync(cancellationToken);
        return Ok(ProductResponse.From(product));
    }

    private async Task<IReadOnlyList<ProductResponse>> ListAsync(
        Guid tenantId,
        bool onlyActive,
        CancellationToken cancellationToken)
    {
        var products = await db.Products
            .AsNoTracking()
            .Where(product => product.TenantId == tenantId && (!onlyActive || product.IsActive))
            .OrderByDescending(product => product.CreatedAt)
            .ThenBy(product => product.Id)
            .ToListAsync(cancellationToken);
        return products.Select(ProductResponse.From).ToList();
    }

    private async Task<bool> CategoryBelongsToTenantAsync(
        Guid? categoryId,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        return categoryId is null
            || await db.Categories.AnyAsync(
                category => category.Id == categoryId && category.TenantId == tenantId,
                cancellationToken);
    }

    private ObjectResult InvalidCategory()
    {
        return Problem(
            statusCode: StatusCodes.Status400BadRequest,
            title: "A categoria escolhida não existe nesta loja.");
    }

    private static void Apply(SaveProductRequest request, Product product)
    {
        product.Name = request.Nome.Trim();
        product.Description = NormalizeOptional(request.Descricao);
        product.PriceCents = request.PrecoCentavos;
        product.DiscountPriceCents = request.PrecoDescontoCentavos;
        product.ImageUrl = NormalizeOptional(request.ImagemUrl);
        product.IsActive = request.Ativo!.Value;
        product.CategoryId = request.CategoriaId;
    }

    private static string? NormalizeOptional(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}

public sealed class SaveProductRequest : IValidatableObject
{
    private const int MaxPriceCents = 99_999_999;

    [Required(ErrorMessage = "Informe o nome do produto.")]
    [StringLength(120, ErrorMessage = "O nome do produto deve ter até 120 caracteres.")]
    public string Nome { get; init; } = string.Empty;

    [StringLength(2000, ErrorMessage = "A descrição deve ter até 2000 caracteres.")]
    public string? Descricao { get; init; }

    [Range(1, MaxPriceCents, ErrorMessage = "Informe um preço entre R$ 0,01 e R$ 999.999,99.")]
    public int PrecoCentavos { get; init; }

    public int? PrecoDescontoCentavos { get; init; }

    [StringLength(500, ErrorMessage = "O endereço da imagem deve ter até 500 caracteres.")]
    public string? ImagemUrl { get; init; }

    [Required(ErrorMessage = "Informe se o produto está ativo.")]
    public bool? Ativo { get; init; }

    public Guid? CategoriaId { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (PrecoDescontoCentavos is { } discount && (discount < 1 || discount >= PrecoCentavos))
        {
            yield return new ValidationResult(
                "O preço com desconto deve ser maior que zero e menor que o preço normal.",
                [nameof(PrecoDescontoCentavos)]);
        }

        if (!ImageUrlValidator.IsAllowed(ImagemUrl))
        {
            yield return new ValidationResult(
                "A imagem deve usar um endereço https:// ou um caminho iniciado por /.",
                [nameof(ImagemUrl)]);
        }
    }
}

public sealed record ProductResponse(
    string Id,
    string LojaId,
    string Nome,
    string? Descricao,
    int PrecoCentavos,
    int? PrecoDescontoCentavos,
    string? ImagemUrl,
    bool Ativo,
    string? CategoriaId)
{
    public static ProductResponse From(Product product)
    {
        return new ProductResponse(
            product.Id.ToString(),
            product.TenantId.ToString(),
            product.Name,
            product.Description,
            product.PriceCents,
            product.DiscountPriceCents,
            product.ImageUrl,
            product.IsActive,
            product.CategoryId?.ToString());
    }
}
