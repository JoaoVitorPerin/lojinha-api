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
    TenantAdminAccess adminAccess,
    ProductImageService images,
    ProductImageStorage storage,
    ProductImageCleaner cleaner,
    ILogger<ProductsController> logger) : ControllerBase
{
    // Folga para os cabeçalhos do multipart.
    private const int MaxUploadBytes = ProductImageService.MaxFileBytes + 64 * 1024;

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
        db.Products.Add(product);
        return await SaveAsync(request, product, StatusCodes.Status201Created, cancellationToken);
    }

    /// <summary>
    /// Recebe uma imagem ainda sem uso. Ela só é mantida se o seu ID for enviado ao salvar
    /// um produto ou a página inicial; caso contrário, é apagada depois de uma hora.
    /// </summary>
    [HttpPost("admin/products/images")]
    [Authorize(Policy = TenantAuthService.AdminPolicy)]
    [RequestSizeLimit(MaxUploadBytes)]
    [ProducesResponseType<ProductImageResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> UploadImage(
        string tenantSlug,
        IFormFile arquivo,
        CancellationToken cancellationToken)
    {
        var tenant = await adminAccess.FindTenantAsync(User, tenantSlug, cancellationToken);
        if (tenant is null)
        {
            return Forbid();
        }

        if (arquivo.Length is 0 or > ProductImageService.MaxFileBytes)
        {
            return Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "A imagem deve ter até 10 MB.");
        }

        using var content = new MemoryStream((int)arquivo.Length);
        await arquivo.CopyToAsync(content, cancellationToken);
        try
        {
            var image = await images.StoreAsync(tenant.Id, content.ToArray(), cancellationToken);
            return image is null
                ? Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Envie uma imagem JPG, PNG ou WebP válida, com até 50 megapixels.")
                : StatusCode(
                    StatusCodes.Status201Created,
                    ProductImageResponse.From(image, storage));
        }
        catch (HttpRequestException exception)
        {
            logger.LogError(exception, "Falha ao enviar imagem de produto ao Storage.");
            return Problem(
                statusCode: StatusCodes.Status502BadGateway,
                title: "Não foi possível guardar a imagem. Tente novamente em instantes.");
        }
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

        return await SaveAsync(request, product, StatusCodes.Status200OK, cancellationToken);
    }

    /// <summary>Grava o produto e troca suas imagens pelas recebidas, na mesma transação.</summary>
    private async Task<IActionResult> SaveAsync(
        SaveProductRequest request,
        Product product,
        int successStatus,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        Apply(request, product);
        await db.SaveChangesAsync(cancellationToken);

        var discarded = 0;
        if (request.ImagemIds is { } imageIds)
        {
            discarded = await db.ProductImages
                .Where(image => image.ProductId == product.Id && !imageIds.Contains(image.Id))
                .ExecuteUpdateAsync(
                    updates => updates
                        .SetProperty(image => image.ProductId, (Guid?)null)
                        .SetProperty(image => image.DiscardedAt, DateTimeOffset.UtcNow),
                    cancellationToken);

            for (var index = 0; index < imageIds.Count; index++)
            {
                var imageId = imageIds[index];
                var position = (short)index;
                var updated = await db.ProductImages
                    .Where(image => image.Id == imageId
                        && image.TenantId == product.TenantId
                        && image.DiscardedAt == null
                        && image.HomeTenantId == null
                        && (image.ProductId == null || image.ProductId == product.Id))
                    .ExecuteUpdateAsync(
                        updates => updates
                            .SetProperty(image => image.ProductId, product.Id)
                            .SetProperty(image => image.Position, position),
                        cancellationToken);
                if (updated != 1)
                {
                    return Problem(
                        statusCode: StatusCodes.Status400BadRequest,
                        title: "Uma das imagens não está mais disponível. Remova-a e envie novamente.");
                }
            }
        }

        await transaction.CommitAsync(cancellationToken);
        if (discarded > 0)
        {
            cleaner.Wake();
        }

        var saved = await db.Products
            .AsNoTracking()
            .Include(candidate => candidate.Images)
            .SingleAsync(candidate => candidate.Id == product.Id, cancellationToken);
        return StatusCode(successStatus, ProductResponse.From(saved, storage));
    }

    private async Task<IReadOnlyList<ProductResponse>> ListAsync(
        Guid tenantId,
        bool onlyActive,
        CancellationToken cancellationToken)
    {
        var products = await db.Products
            .AsNoTracking()
            .Include(product => product.Images)
            .Where(product => product.TenantId == tenantId && (!onlyActive || product.IsActive))
            .OrderByDescending(product => product.CreatedAt)
            .ThenBy(product => product.Id)
            .ToListAsync(cancellationToken);
        return products.Select(product => ProductResponse.From(product, storage)).ToList();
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
        if (request.ImagemIds is { Count: > 0 })
        {
            product.ImageUrl = null;
        }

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
    private const int MaxImages = 8;

    [Required(ErrorMessage = "Informe o nome do produto.")]
    [StringLength(120, ErrorMessage = "O nome do produto deve ter até 120 caracteres.")]
    public string Nome { get; init; } = string.Empty;

    [StringLength(2000, ErrorMessage = "A descrição deve ter até 2000 caracteres.")]
    public string? Descricao { get; init; }

    [Range(1, MaxPriceCents, ErrorMessage = "Informe um preço entre R$ 0,01 e R$ 999.999,99.")]
    public int PrecoCentavos { get; init; }

    public int? PrecoDescontoCentavos { get; init; }

    /// <summary>Imagens na ordem de exibição; a primeira é a principal. Nulo mantém as atuais.</summary>
    public IReadOnlyList<Guid>? ImagemIds { get; init; }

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

        if (ImagemIds?.Count > MaxImages)
        {
            yield return new ValidationResult(
                $"O produto pode ter até {MaxImages} imagens.",
                [nameof(ImagemIds)]);
        }

        if (ImagemIds is not null && ImagemIds.Distinct().Count() != ImagemIds.Count)
        {
            yield return new ValidationResult(
                "A mesma imagem não pode aparecer duas vezes no produto.",
                [nameof(ImagemIds)]);
        }
    }
}

public sealed record ProductImageResponse(string Id, string Url, string MiniaturaUrl)
{
    public static ProductImageResponse From(ProductImage image, ProductImageStorage storage)
    {
        return new ProductImageResponse(
            image.Id.ToString(),
            storage.PublicUrl(image.FullPath),
            storage.PublicUrl(image.ThumbnailPath));
    }
}

/// <param name="ImagemUrl">Versão pequena da imagem principal, para listas e carrinho.</param>
public sealed record ProductResponse(
    string Id,
    string LojaId,
    string Nome,
    string? Descricao,
    int PrecoCentavos,
    int? PrecoDescontoCentavos,
    string? ImagemUrl,
    IReadOnlyList<ProductImageResponse> Imagens,
    bool Ativo,
    string? CategoriaId)
{
    public static ProductResponse From(Product product, ProductImageStorage storage)
    {
        var images = product.Images
            .OrderBy(image => image.Position)
            .Select(image => ProductImageResponse.From(image, storage))
            .ToList();
        return new ProductResponse(
            product.Id.ToString(),
            product.TenantId.ToString(),
            product.Name,
            product.Description,
            product.PriceCents,
            product.DiscountPriceCents,
            images.Count > 0 ? images[0].MiniaturaUrl : product.ImageUrl,
            images,
            product.IsActive,
            product.CategoryId?.ToString());
    }
}
