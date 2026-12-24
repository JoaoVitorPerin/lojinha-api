using Lojinha.Api.Data;
using Lojinha.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Lojinha.Api.Services;

public sealed record ProductPreview(string Name, string? ImageUrl);

public static class ProductPreviews
{
    /// <summary>Nome e miniatura atuais dos produtos, para listas que só guardam o Id.</summary>
    public static Task<Dictionary<Guid, ProductPreview>> LoadPreviewsAsync(
        this AuthDbContext db,
        ProductImageStorage storage,
        IReadOnlyCollection<Guid> productIds,
        CancellationToken cancellationToken)
    {
        return db.Products
            .AsNoTracking()
            .Where(product => productIds.Contains(product.Id))
            .Select(product => new
            {
                product.Id,
                product.TenantId,
                product.Name,
                product.ImageUrl,
                ImageId = product.Images
                    .OrderBy(image => image.Position)
                    .Select(image => (Guid?)image.Id)
                    .FirstOrDefault()
            })
            .ToDictionaryAsync(
                product => product.Id,
                product => new ProductPreview(
                    product.Name,
                    product.ImageId is { } imageId
                        ? storage.PublicUrl(
                            new ProductImage { Id = imageId, TenantId = product.TenantId }.ThumbnailPath)
                        : product.ImageUrl),
                cancellationToken);
    }
}
