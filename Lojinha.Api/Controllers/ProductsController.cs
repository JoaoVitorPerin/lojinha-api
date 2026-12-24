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

    /// <summary>
    /// Preço e tamanhos atuais dos produtos informados, para conferir o carrinho.
    /// Produtos inativos ou de outra loja ficam fora da resposta.
    /// </summary>
    [HttpGet("products/cart")]
    [ProducesResponseType<IReadOnlyList<CartProductResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ListForCart(
        string tenantSlug,
        [FromQuery, MaxLength(100, ErrorMessage = "Consulte até 100 produtos por vez.")] Guid[] ids,
        CancellationToken cancellationToken)
    {
        var products = await db.Products
            .AsNoTracking()
            .Where(product => ids.Contains(product.Id)
                && product.IsActive
                && db.Tenants.Any(tenant => tenant.Id == product.TenantId && tenant.Slug == tenantSlug))
            .Select(product => new
            {
                product.Id,
                product.IsClothing,
                product.Stock,
                PriceCents = product.DiscountPriceCents ?? product.PriceCents,
                Sizes = product.Sizes.OrderBy(size => size.Position).ToList()
            })
            .ToListAsync(cancellationToken);
        return Ok(products
            .Select(product => new CartProductResponse(
                product.Id.ToString(),
                product.PriceCents,
                product.IsClothing,
                product.Stock,
                product.Sizes.Select(ProductSizeResponse.From).ToList()))
            .ToList());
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
    /// um produto, a página inicial ou os dados da loja; caso contrário, é apagada depois de uma hora.
    /// </summary>
    [HttpPost("admin/products/images")]
    [Authorize(Policy = TenantAuthService.AdminPolicy)]
    [RequestSizeLimit(ImageUpload.MaxRequestBytes)]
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

        return await this.ReceiveImageAsync(
            tenant.Id, arquivo, images, storage, logger, cancellationToken);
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

    /// <summary>Grava o produto e troca suas imagens e tamanhos pelos recebidos, na mesma transação.</summary>
    private async Task<IActionResult> SaveAsync(
        SaveProductRequest request,
        Product product,
        int successStatus,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        Apply(request, product);
        if (request.IsVestuario is not null && db.Entry(product).State != EntityState.Added)
        {
            // Grava a linha mesmo sem mudança: isso a bloqueia e serializa a troca dos tamanhos abaixo.
            db.Entry(product).Property(candidate => candidate.IsClothing).IsModified = true;
        }

        await db.SaveChangesAsync(cancellationToken);

        if (request.IsVestuario is { } isClothing)
        {
            var currentStock = await db.ProductSizes
                .AsNoTracking()
                .Where(size => size.ProductId == product.Id)
                .ToDictionaryAsync(size => size.Name, size => (int?)size.Stock, cancellationToken);
            await db.ProductSizes
                .Where(size => size.ProductId == product.Id)
                .ExecuteDeleteAsync(cancellationToken);
            if (isClothing)
            {
                db.ProductSizes.AddRange(request.Tamanhos!.Select((size, index) => new ProductSize
                {
                    ProductId = product.Id,
                    Name = size.Nome.Trim(),
                    Position = (short)index,
                    Stock = StockAfterEdit(
                        size.Quantidade!.Value,
                        size.QuantidadeAnterior,
                        currentStock.GetValueOrDefault(size.Nome.Trim()))
                }));
                await db.SaveChangesAsync(cancellationToken);
            }
            else
            {
                // Lido só agora, com a linha já bloqueada, para enxergar as vendas mais recentes.
                var current = await db.Products
                    .Where(candidate => candidate.Id == product.Id)
                    .Select(candidate => candidate.Stock)
                    .SingleAsync(cancellationToken);
                int? stock = request.Estoque is { } quantity
                    ? StockAfterEdit(quantity, request.EstoqueAnterior, current)
                    : null;
                await db.Products
                    .Where(candidate => candidate.Id == product.Id)
                    .ExecuteUpdateAsync(
                        updates => updates.SetProperty(candidate => candidate.Stock, stock),
                        cancellationToken);
            }
        }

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
                        && image.StoreTenantId == null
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
            .Include(candidate => candidate.Sizes)
            .AsSplitQuery()
            .SingleAsync(candidate => candidate.Id == product.Id, cancellationToken);
        return StatusCode(successStatus, ProductResponse.From(saved, storage));
    }

    /// <summary>
    /// Aplica só a diferença feita pelo lojista, para não desfazer a baixa de pedidos que chegaram
    /// enquanto o formulário estava aberto.
    /// </summary>
    private static int StockAfterEdit(int quantity, int? previous, int? current)
    {
        return previous is not null && current is not null
            ? Math.Clamp(current.Value + quantity - previous.Value, 0, ProductSizeRequest.MaxStock)
            : quantity;
    }

    private async Task<IReadOnlyList<ProductResponse>> ListAsync(
        Guid tenantId,
        bool onlyActive,
        CancellationToken cancellationToken)
    {
        var products = await db.Products
            .AsNoTracking()
            .Include(product => product.Images)
            .Include(product => product.Sizes)
            // Uma consulta por lista; juntas, cada imagem se repetiria para cada tamanho.
            .AsSplitQuery()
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
        product.IsClothing = request.IsVestuario ?? product.IsClothing;
        if (product.IsClothing)
        {
            product.Stock = null;
        }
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
    private const int MaxSizes = 30;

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

    /// <summary>Nulo mantém a opção e os tamanhos atuais; falso apaga os tamanhos.</summary>
    public bool? IsVestuario { get; init; }

    /// <summary>Tamanhos na ordem de exibição; obrigatórios quando o produto é vestuário.</summary>
    public IReadOnlyList<ProductSizeRequest>? Tamanhos { get; init; }

    /// <summary>
    /// Quantidade do produto que não é vestuário; nula vende sem controlar o estoque. Só é aplicada
    /// quando <see cref="IsVestuario"/> é informado.
    /// </summary>
    [Range(0, ProductSizeRequest.MaxStock, ErrorMessage = "O estoque deve ficar entre 0 e 9999.")]
    public int? Estoque { get; init; }

    /// <summary>Estoque que o lojista via antes de editar. Nulo grava a quantidade como veio.</summary>
    [Range(0, ProductSizeRequest.MaxStock)]
    public int? EstoqueAnterior { get; init; }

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

        if (IsVestuario != true)
        {
            yield break;
        }

        if (Tamanhos is not { Count: > 0 and <= MaxSizes } || Tamanhos.Any(size => size is null))
        {
            yield return new ValidationResult(
                $"Informe de 1 a {MaxSizes} tamanhos para o produto de vestuário.",
                [nameof(Tamanhos)]);
        }
        else if (Tamanhos.DistinctBy(size => size.Nome.Trim().ToUpperInvariant()).Count() != Tamanhos.Count)
        {
            yield return new ValidationResult(
                "O mesmo tamanho não pode aparecer duas vezes no produto.",
                [nameof(Tamanhos)]);
        }
    }
}

public sealed class ProductSizeRequest
{
    public const int MaxStock = 9999;

    [Required(ErrorMessage = "Informe o nome do tamanho.")]
    [RegularExpression(
        @"[\p{L}\p{N}][\p{L}\p{N} /.,+\-]{0,19}",
        ErrorMessage = "O tamanho deve ter até 20 letras ou números, como M, 42 ou 0-3 meses.")]
    public string Nome { get; init; } = string.Empty;

    [Required(ErrorMessage = "Informe a quantidade disponível do tamanho.")]
    [Range(0, MaxStock, ErrorMessage = "A quantidade do tamanho deve ficar entre 0 e 9999.")]
    public int? Quantidade { get; init; }

    /// <summary>Quantidade que o lojista via antes de editar. Nula grava a quantidade como veio.</summary>
    [Range(0, MaxStock)]
    public int? QuantidadeAnterior { get; init; }
}

public sealed record ProductSizeResponse(string Nome, int Quantidade)
{
    public static ProductSizeResponse From(ProductSize size) => new(size.Name, size.Stock);
}

/// <param name="PrecoCentavos">Preço de venda, já com o desconto.</param>
public sealed record CartProductResponse(
    string ProdutoId,
    int PrecoCentavos,
    bool IsVestuario,
    int? Estoque,
    IReadOnlyList<ProductSizeResponse> Tamanhos);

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
    string? CategoriaId,
    bool IsVestuario,
    int? Estoque,
    IReadOnlyList<ProductSizeResponse> Tamanhos)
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
            product.CategoryId?.ToString(),
            product.IsClothing,
            product.Stock,
            product.Sizes.OrderBy(size => size.Position).Select(ProductSizeResponse.From).ToList());
    }
}
