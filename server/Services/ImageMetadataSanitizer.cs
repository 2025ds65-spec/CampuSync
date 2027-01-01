using SkiaSharp;

namespace CampusSync.Api.Services;

internal static class ImageMetadataSanitizer
{
    public const int ThumbnailDimension = 640;

    private const int MaximumImageDimension = 10_000;
    private const long MaximumImagePixels = 20_000_000;

    public static Task ProcessAsync(
        Func<Stream> openInput,
        Stream sanitizedOutput,
        Stream thumbnailOutput,
        string contentType,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using (var validationInput = openInput())
        using (var validationCodec = SKCodec.Create(validationInput))
        {
            if (validationCodec is null)
                throw new InvalidDataException("The uploaded image could not be decoded.");

            var imageInfo = validationCodec.Info;
            if (imageInfo.Width <= 0 ||
                imageInfo.Height <= 0 ||
                imageInfo.Width > MaximumImageDimension ||
                imageInfo.Height > MaximumImageDimension ||
                (long)imageInfo.Width * imageInfo.Height > MaximumImagePixels ||
                validationCodec.FrameCount > 1)
            {
                throw new InvalidDataException(
                    "Images must be a supported, single-frame image no larger than 20 megapixels.");
            }
        }

        using var input = openInput();
        using var codec = SKCodec.Create(input)
            ?? throw new InvalidDataException("The uploaded image could not be decoded.");
        using var decoded = SKBitmap.Decode(codec)
            ?? throw new InvalidDataException("The uploaded image could not be decoded.");
        var (orientedInfo, transform) = GetOrientation(codec.EncodedOrigin, decoded.Width, decoded.Height);
        using var oriented = new SKBitmap(orientedInfo);
        using (var canvas = new SKCanvas(oriented))
        {
            canvas.SetMatrix(transform);
            canvas.DrawBitmap(
                decoded,
                0,
                0,
                new SKSamplingOptions(SKFilterMode.Linear),
                null);
            canvas.Flush();
        }

        cancellationToken.ThrowIfCancellationRequested();
        Encode(oriented, sanitizedOutput, GetOriginalFormat(contentType), 95);

        var scale = Math.Min(
            1d,
            (double)ThumbnailDimension / Math.Max(oriented.Width, oriented.Height));
        var thumbnailSize = new SKSizeI(
            Math.Max(1, (int)Math.Round(oriented.Width * scale)),
            Math.Max(1, (int)Math.Round(oriented.Height * scale)));
        using var thumbnail = oriented.Resize(
            thumbnailSize,
            new SKSamplingOptions(SKFilterMode.Linear))
            ?? throw new InvalidDataException("The image thumbnail could not be generated.");
        cancellationToken.ThrowIfCancellationRequested();
        Encode(thumbnail, thumbnailOutput, SKEncodedImageFormat.Webp, 82);
        return Task.CompletedTask;
    }

    private static (SKImageInfo Info, SKMatrix Transform) GetOrientation(
        SKEncodedOrigin origin,
        int width,
        int height)
    {
        var swapped = origin is SKEncodedOrigin.LeftTop
            or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom
            or SKEncodedOrigin.LeftBottom;
        var outputWidth = swapped ? height : width;
        var outputHeight = swapped ? width : height;
        var info = new SKImageInfo(
            outputWidth,
            outputHeight,
            SKColorType.Rgba8888,
            SKAlphaType.Premul);
        var transform = origin switch
        {
            SKEncodedOrigin.TopRight =>
                new SKMatrix(-1, 0, width, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight =>
                new SKMatrix(-1, 0, width, 0, -1, height, 0, 0, 1),
            SKEncodedOrigin.BottomLeft =>
                new SKMatrix(1, 0, 0, 0, -1, height, 0, 0, 1),
            SKEncodedOrigin.LeftTop =>
                new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop =>
                new SKMatrix(0, -1, height, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom =>
                new SKMatrix(0, -1, height, -1, 0, width, 0, 0, 1),
            SKEncodedOrigin.LeftBottom =>
                new SKMatrix(0, 1, 0, -1, 0, width, 0, 0, 1),
            _ => SKMatrix.Identity
        };
        return (info, transform);
    }

    private static SKEncodedImageFormat GetOriginalFormat(string contentType) =>
        contentType switch
        {
            "image/jpeg" => SKEncodedImageFormat.Jpeg,
            "image/png" => SKEncodedImageFormat.Png,
            "image/webp" => SKEncodedImageFormat.Webp,
            _ => throw new InvalidDataException("Unsupported image format.")
        };

    private static void Encode(
        SKBitmap bitmap,
        Stream output,
        SKEncodedImageFormat format,
        int quality)
    {
        using var image = SKImage.FromBitmap(bitmap)
            ?? throw new InvalidDataException("The image could not be encoded.");
        using var data = image.Encode(format, quality)
            ?? throw new InvalidDataException("The image format is not supported by the encoder.");
        data.SaveTo(output);
    }
}
