using SkiaSharp;

namespace Lojinha.Api.Services;

public sealed record OptimizedImage(byte[] Full, byte[] Thumbnail);

/// <summary>
/// Converte a foto enviada em duas versões WebP. Regravar os pixels também descarta metadados,
/// como a localização de fotos de celular.
/// </summary>
public static class ProductImageOptimizer
{
    private const int FullSize = 1200;
    private const int ThumbnailSize = 480;
    private const int Quality = 80;
    private const long MaxPixels = 50_000_000;

    // Uma foto grande ocupa até 200 MB aberta; limita quantas são processadas juntas.
    private static readonly SemaphoreSlim Slots = new(2);

    /// <returns>Nulo quando o arquivo não é um JPG, PNG ou WebP válido ou é grande demais.</returns>
    public static async Task<OptimizedImage?> OptimizeAsync(
        byte[] file,
        CancellationToken cancellationToken)
    {
        await Slots.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(() => Optimize(file), cancellationToken);
        }
        finally
        {
            Slots.Release();
        }
    }

    private static OptimizedImage? Optimize(byte[] file)
    {
        using var data = SKData.CreateCopy(file);
        using var codec = SKCodec.Create(data);
        // As dimensões vêm do cabeçalho, antes de reservar memória para os pixels.
        if (codec is null
            || codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg
                or SKEncodedImageFormat.Png
                or SKEncodedImageFormat.Webp)
            || (long)codec.Info.Width * codec.Info.Height > MaxPixels)
        {
            return null;
        }

        using var bitmap = new SKBitmap(new SKImageInfo(
            codec.Info.Width,
            codec.Info.Height,
            SKColorType.Rgba8888,
            SKAlphaType.Premul,
            SKColorSpace.CreateSrgb()));
        if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success)
        {
            return null;
        }

        using var source = SKImage.FromBitmap(bitmap);
        return new OptimizedImage(
            Encode(source, codec.EncodedOrigin, FullSize),
            Encode(source, codec.EncodedOrigin, ThumbnailSize));
    }

    private static byte[] Encode(SKImage source, SKEncodedOrigin origin, int maxSize)
    {
        // Reduz se necessário; nunca amplia.
        var scale = Math.Min(1f, (float)maxSize / Math.Max(source.Width, source.Height));
        var width = Math.Max(1, (int)MathF.Round(source.Width * scale));
        var height = Math.Max(1, (int)MathF.Round(source.Height * scale));
        var swapsSides = origin is SKEncodedOrigin.LeftTop
            or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom
            or SKEncodedOrigin.LeftBottom;

        using var surface = SKSurface.Create(new SKImageInfo(
            swapsSides ? height : width,
            swapsSides ? width : height,
            SKColorType.Rgba8888,
            SKAlphaType.Premul,
            SKColorSpace.CreateSrgb()));
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.Concat(Orientation(origin, width, height));
        surface.Canvas.DrawImage(
            source,
            new SKRect(0, 0, width, height),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));

        using var result = surface.Snapshot();
        using var encoded = result.Encode(SKEncodedImageFormat.Webp, Quality);
        return encoded.ToArray();
    }

    /// <summary>Aplica a rotação EXIF: sem isso, fotos de celular em pé sairiam deitadas.</summary>
    private static SKMatrix Orientation(SKEncodedOrigin origin, float w, float h) => origin switch
    {
        SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
        SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
        SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
        _ => SKMatrix.Identity
    };
}
