using Lojinha.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Lojinha.Api.Services;

/// <summary>
/// Apaga do Storage as imagens sem uso: logo após serem removidas de um produto, banner ou loja e,
/// periodicamente, as enviadas em cadastros que não foram concluídos.
/// </summary>
public sealed class ProductImageCleaner(
    IServiceScopeFactory scopes,
    ILogger<ProductImageCleaner> logger) : BackgroundService
{
    private const int BatchSize = 100;
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan UnsavedLifetime = TimeSpan.FromHours(1);
    private readonly SemaphoreSlim _wake = new(0);

    /// <summary>Antecipa a próxima limpeza, sem esperar por ela.</summary>
    public void Wake() => _wake.Release();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CleanAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                // As linhas continuam marcadas; a próxima execução tenta de novo.
                logger.LogError(exception, "Não foi possível apagar imagens sem uso do Storage.");
            }

            await _wake.WaitAsync(Interval, stoppingToken);
        }
    }

    private async Task CleanAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<ProductImageStorage>();

        // Marcar antes de apagar impede que um produto passe a usar um arquivo prestes a sumir.
        var now = DateTimeOffset.UtcNow;
        var unsavedLimit = now - UnsavedLifetime;
        await db.ProductImages
            .Where(image => image.ProductId == null
                && image.HomeTenantId == null
                && image.StoreTenantId == null
                && image.DiscardedAt == null
                && image.CreatedAt < unsavedLimit)
            .ExecuteUpdateAsync(
                updates => updates.SetProperty(image => image.DiscardedAt, now),
                cancellationToken);

        while (true)
        {
            var images = await db.ProductImages
                .AsNoTracking()
                .Where(image => image.DiscardedAt != null)
                .OrderBy(image => image.DiscardedAt)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);
            if (images.Count == 0)
            {
                return;
            }

            await storage.DeleteAsync(
                [.. images.SelectMany(image => new[] { image.FullPath, image.ThumbnailPath })],
                cancellationToken);
            var ids = images.Select(image => image.Id).ToList();
            await db.ProductImages
                .Where(image => ids.Contains(image.Id))
                .ExecuteDeleteAsync(cancellationToken);
        }
    }
}
