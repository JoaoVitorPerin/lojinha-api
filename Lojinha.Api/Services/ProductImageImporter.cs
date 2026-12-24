using Lojinha.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Lojinha.Api.Services;

/// <summary>
/// Leva para o Storage as imagens que ainda são endereços externos ("Products"."ImageUrl").
/// Uso: dotnet run -- importar-imagens. Pode ser repetido; só trata os produtos pendentes.
/// </summary>
public static class ProductImageImporter
{
    public const string Command = "importar-imagens";

    public static async Task RunAsync(IServiceProvider services)
    {
        using var http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30),
            MaxResponseContentBufferSize = ProductImageService.MaxFileBytes
        };
        using var listScope = services.CreateScope();
        var pending = await listScope.ServiceProvider.GetRequiredService<AuthDbContext>().Products
            .Where(product => product.ImageUrl != null)
            .Select(product => product.Id)
            .ToListAsync();

        var imported = 0;
        foreach (var productId in pending)
        {
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            var product = await db.Products.SingleAsync(candidate => candidate.Id == productId);
            try
            {
                if (!product.ImageUrl!.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("o endereço não começa com https://");
                }

                var image = await scope.ServiceProvider.GetRequiredService<ProductImageService>()
                    .StoreAsync(
                        product.TenantId,
                        await http.GetByteArrayAsync(product.ImageUrl),
                        CancellationToken.None)
                    ?? throw new InvalidOperationException("o arquivo não é um JPG, PNG ou WebP aceito");
                image.ProductId = product.Id;
                product.ImageUrl = null;
                await db.SaveChangesAsync();
                imported++;
                Console.WriteLine($"OK     {product.Name}");
            }
            catch (Exception exception)
            {
                Console.WriteLine($"FALHA  {product.Name}: {exception.Message}");
            }
        }

        Console.WriteLine($"{imported} de {pending.Count} imagens importadas.");
    }
}
