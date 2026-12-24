using Lojinha.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Lojinha.Api.Controllers;

/// <summary>Recebimento de imagens, igual no painel do lojista e na administração da plataforma.</summary>
internal static class ImageUpload
{
    // Folga para os cabeçalhos do multipart.
    public const int MaxRequestBytes = ProductImageService.MaxFileBytes + 64 * 1024;

    public static async Task<IActionResult> ReceiveImageAsync(
        this ControllerBase controller,
        Guid tenantId,
        IFormFile file,
        ProductImageService images,
        ProductImageStorage storage,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (file.Length is 0 or > ProductImageService.MaxFileBytes)
        {
            return controller.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "A imagem deve ter até 10 MB.");
        }

        using var content = new MemoryStream((int)file.Length);
        await file.CopyToAsync(content, cancellationToken);
        try
        {
            var image = await images.StoreAsync(tenantId, content.ToArray(), cancellationToken);
            return image is null
                ? controller.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Envie uma imagem JPG, PNG ou WebP válida, com até 50 megapixels.")
                : controller.StatusCode(
                    StatusCodes.Status201Created,
                    ProductImageResponse.From(image, storage));
        }
        catch (HttpRequestException exception)
        {
            logger.LogError(exception, "Falha ao enviar imagem ao Storage.");
            return controller.Problem(
                statusCode: StatusCodes.Status502BadGateway,
                title: "Não foi possível guardar a imagem. Tente novamente em instantes.");
        }
    }
}
