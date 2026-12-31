using System.Runtime.InteropServices;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.VisualIdentity;
using SkiaSharp;

namespace PhotoArchive.Infrastructure.AiExperiments;

public sealed class ModelPreprocessor(IImageDecoder decoder, int maximumEdge = ModelPreprocessor.MaxEdge)
{
    public const int MaxEdge = 1024;
    public const int MaxInputBytes = 5 * 1024 * 1024;
    public string Representation(int maxEdge, bool scaled = false) =>
        FormattableString.Invariant($"photo-input-v1/{decoder.Policy.Decoder}/png-srgb-box-gray127/{maxEdge}") +
        (scaled ? "/" + DecodedImage.ScaledJpeg : "");

    public ModelInput Prepare(Stream readOnlyInput, int maxEdge, CancellationToken cancellation)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxEdge, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxEdge, Math.Clamp(maximumEdge, 1, 2048));
        var image = decoder.Decode(readOnlyInput, cancellation);
        return Prepare(image, maxEdge, cancellation);
    }

    public ModelInput Prepare(DecodedImage image, int maxEdge, CancellationToken cancellation)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxEdge, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxEdge, Math.Clamp(maximumEdge, 1, 2048));
        var transposed = image.Orientation >= 5;
        var sourceWidth = transposed ? image.Height : image.Width;
        var sourceHeight = transposed ? image.Width : image.Height;
        var edge = Math.Max(sourceWidth, sourceHeight);
        var width = edge <= maxEdge ? sourceWidth : Math.Max(1, (sourceWidth * maxEdge + edge / 2) / edge);
        var height = edge <= maxEdge ? sourceHeight : Math.Max(1, (sourceHeight * maxEdge + edge / 2) / edge);
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (var x = 0; x < width; x++)
                Average(image, rgba.AsSpan((y * width + x) * 4, 4),
                    x * sourceWidth / width, (x + 1) * sourceWidth / width,
                    y * sourceHeight / height, (y + 1) * sourceHeight / height, cancellation);
        }
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        Marshal.Copy(rgba, 0, bitmap.GetPixels(), rgba.Length);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100) ??
            throw new DecodeException(VisualStatus.Failed, "ModelInputEncodingFailed");
        if (data.Size > MaxInputBytes)
            throw new DecodeException(VisualStatus.Deferred, "ModelInputResourceLimit");
        cancellation.ThrowIfCancellationRequested();
        var bytes = data.ToArray();
        return new(bytes, Representation(maxEdge, image.Format == DecodedImage.ScaledJpeg),
            DescriptionContract.HashInput(bytes), width, height);
    }

    private static void Average(DecodedImage image, Span<byte> result, int left, int right, int top, int bottom,
        CancellationToken cancellation)
    {
        Span<long> sums = stackalloc long[3];
        sums.Clear();
        for (var y = top; y < bottom; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (var x = left; x < right; x++)
            {
                var (sx, sy) = CanonicalPixels.SourceCoordinates(image, x, y);
                var offset = (sy * image.Width + sx) * 4;
                var alpha = image.Rgba[offset + 3];
                for (var channel = 0; channel < 3; channel++)
                    sums[channel] += (image.Rgba[offset + channel] * alpha + 127 * (255 - alpha) + 127) / 255;
            }
        }
        var count = (right - left) * (bottom - top);
        for (var channel = 0; channel < 3; channel++)
            result[channel] = (byte)((sums[channel] + count / 2) / count);
        result[3] = 255;
    }
}
