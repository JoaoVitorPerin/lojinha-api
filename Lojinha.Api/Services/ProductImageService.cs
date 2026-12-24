using Lojinha.Api.Data;
using Lojinha.Api.Models;

namespace Lojinha.Api.Services;

public sealed class ProductImageService(AuthDbContext db, ProductImageStorage storage)
{
    public const int MaxFileBytes = 10 * 1024 * 1024;

    /// <summary>
    /// Otimiza e envia a imagem, ainda sem produto. Se o envio falhar ou o produto não for salvo,
    /// a linha criada antes do envio permite que <see cref="ProductImageCleaner"/> apague o arquivo.
    /// </summary>
    /// <returns>Nulo quando o arquivo não é uma imagem aceita.</returns>
    public async Task<ProductImage?> StoreAsync(
        Guid tenantId,
        byte[] file,
        CancellationToken cancellationToken)
    {
        var optimized = await ProductImageOptimizer.OptimizeAsync(file, cancellationToken);
        if (optimized is null)
        {
            return null;
        }

        var image = new ProductImage
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.ProductImages.Add(image);
        await db.SaveChangesAsync(cancellationToken);

        await storage.UploadAsync(image.FullPath, optimized.Full, cancellationToken);
        await storage.UploadAsync(image.ThumbnailPath, optimized.Thumbnail, cancellationToken);
        return image;
    }
}
