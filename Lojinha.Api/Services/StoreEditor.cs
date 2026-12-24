using Lojinha.Api.Controllers;
using Lojinha.Api.Data;
using Lojinha.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Lojinha.Api.Services;

/// <summary>Grava os dados da loja e troca logo e favicon, para o lojista e para a conta master.</summary>
public sealed class StoreEditor(
    AuthDbContext db,
    ProductImageStorage storage,
    ProductImageCleaner cleaner)
{
    /// <returns>A mensagem de erro, ou nulo quando a loja foi gravada.</returns>
    public async Task<string?> SaveAsync(
        TenantRecord tenant,
        UpdateStoreRequest request,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // Serializa gravações simultâneas, para os endereços e as imagens virem da mesma.
        await db.Database.ExecuteSqlAsync(
            $"select 1 from public.tenants where id = {tenant.Id} for update",
            cancellationToken);

        request.ApplyTo(tenant);
        // A versão pequena já tem sobra para o tamanho em que a loja exibe as duas.
        tenant.LogoUrl = ImageUrl(tenant, request.LogoImagemId) ?? tenant.LogoUrl;
        tenant.FaviconUrl = ImageUrl(tenant, request.FaviconImagemId) ?? tenant.FaviconUrl;

        var newIds = new[] { request.LogoImagemId, request.FaviconImagemId }
            .OfType<Guid>()
            .Distinct()
            .ToList();
        var claimed = await db.ProductImages
            .Where(image => newIds.Contains(image.Id)
                && image.TenantId == tenant.Id
                && image.ProductId == null
                && image.HomeTenantId == null
                && image.DiscardedAt == null)
            .ExecuteUpdateAsync(
                updates => updates.SetProperty(image => image.StoreTenantId, tenant.Id),
                cancellationToken);

        var owned = await db.ProductImages
            .Where(image => image.StoreTenantId == tenant.Id)
            .Select(image => image.Id)
            .ToListAsync(cancellationToken);
        // Um formulário aberto há tempo pode trazer uma imagem que já foi trocada e apagada.
        if (claimed != newIds.Count
            || !IsAvailable(tenant.LogoUrl, owned)
            || !IsAvailable(tenant.FaviconUrl, owned))
        {
            return "O logo ou o favicon não está mais disponível. Recarregue a página e envie novamente.";
        }

        var unused = owned
            .Where(id => !Uses(tenant.LogoUrl, id) && !Uses(tenant.FaviconUrl, id))
            .ToList();
        await db.ProductImages
            .Where(image => unused.Contains(image.Id))
            .ExecuteUpdateAsync(
                updates => updates
                    .SetProperty(image => image.StoreTenantId, (Guid?)null)
                    .SetProperty(image => image.DiscardedAt, DateTimeOffset.UtcNow),
                cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (unused.Count > 0)
        {
            cleaner.Wake();
        }

        return null;
    }

    private string? ImageUrl(TenantRecord tenant, Guid? imageId)
    {
        return imageId is { } id
            ? storage.PublicUrl(new ProductImage { Id = id, TenantId = tenant.Id }.ThumbnailPath)
            : null;
    }

    /// <summary>Endereços de fora do Storage são sempre aceitos aqui.</summary>
    private bool IsAvailable(string? url, List<Guid> owned)
    {
        return url is null
            || !storage.IsPublicUrl(url)
            || owned.Exists(id => Uses(url, id));
    }

    private static bool Uses(string? url, Guid imageId)
    {
        return url?.Contains(imageId.ToString(), StringComparison.OrdinalIgnoreCase) == true;
    }
}
