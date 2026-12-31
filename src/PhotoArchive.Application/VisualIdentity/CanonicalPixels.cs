using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;

namespace PhotoArchive.Application.VisualIdentity;

public static class CanonicalPixels
{
    private const int Columns = 9;
    private const int Rows = 8;
    public const int DefaultRadius = 4;
    public const int MaxRadius = 7;

    public static VisualFingerprint Fingerprint(DecodedImage image, CancellationToken cancellation = default)
    {
        if (image.Width < 1 || image.Height < 1 || image.Orientation is < 1 or > 8 ||
            (long)image.Width * image.Height != image.Rgba.LongLength / 4 || image.Rgba.Length % 4 != 0)
        {
            throw new ArgumentException("Invalid decoded RGBA image.", nameof(image));
        }

        var transposed = image.Orientation >= 5;
        var width = transposed ? image.Height : image.Width;
        var height = transposed ? image.Width : image.Height;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(image.Format == DecodedImage.ScaledJpeg
            ? "PhotoArchive JPEG-scaled-v1 RGBA8 sRGB straight\0"u8
            : "PhotoArchive RGBA8 sRGB straight v1\0"u8);
        Span<byte> dimensions = stackalloc byte[8];
        BinaryPrimitives.WriteInt32BigEndian(dimensions, width);
        BinaryPrimitives.WriteInt32BigEndian(dimensions[4..], height);
        hash.AppendData(dimensions);
        var row = new byte[checked(width * 4)];
        var sums = new long[Columns * Rows];
        var counts = new long[sums.Length];
        for (var y = 0; y < height; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            var cellRow = (int)((long)y * Rows / height) * Columns;
            for (var x = 0; x < width; x++)
            {
                var (sx, sy) = SourceCoordinates(image, x, y);
                var pixel = image.Rgba.AsSpan((sy * image.Width + sx) * 4, 4);
                pixel.CopyTo(row.AsSpan(x * 4, 4));
                var luminance = (54 * pixel[0] + 183 * pixel[1] + 19 * pixel[2] + 128) >> 8;
                var composited = (luminance * pixel[3] + 127 * (255 - pixel[3]) + 127) / 255;
                var cell = cellRow + (int)((long)x * Columns / width);
                sums[cell] += composited;
                counts[cell]++;
            }
            hash.AppendData(row);
        }
        return new VisualFingerprint(width, height, hash.GetHashAndReset(), Difference(sums, counts), image.Format);
    }

    public static (int X, int Y) SourceCoordinates(DecodedImage image, int x, int y) => image.Orientation switch
    {
        2 => (image.Width - 1 - x, y),
        3 => (image.Width - 1 - x, image.Height - 1 - y),
        4 => (x, image.Height - 1 - y),
        5 => (y, x),
        6 => (y, image.Height - 1 - x),
        7 => (image.Width - 1 - y, image.Height - 1 - x),
        8 => (image.Width - 1 - y, x),
        _ => (x, y)
    };

    private static ulong? Difference(long[] sums, long[] counts)
    {
        if (Array.IndexOf(counts, 0L) >= 0)
        {
            return null;
        }
        var cells = sums.Select((sum, i) => (sum * 256 + counts[i] / 2) / counts[i]).ToArray();
        if (cells.Max() - cells.Min() < 12 * 256)
        {
            return null;
        }
        ulong hash = 0;
        for (var y = 0; y < Rows; y++)
        {
            for (var x = 0; x < Columns - 1; x++)
            {
                var cell = y * Columns + x;
                if (cells[cell] > cells[cell + 1])
                {
                    hash |= 1UL << (y * (Columns - 1) + x);
                }
            }
        }
        var setBits = BitOperations.PopCount(hash);
        return setBits is >= 4 and <= 60 ? hash : null;
    }

    public static int Distance(ulong a, ulong b) => BitOperations.PopCount(a ^ b);

    public static int Band(ulong hash, int band) => (int)((hash >> (16 * band)) & 0xffff);

    public static IEnumerable<(int Band, int Value)> CandidateBands(ulong hash)
    {
        for (var band = 0; band < 4; band++)
        {
            var value = Band(hash, band);
            yield return (band, value);
            for (var bit = 0; bit < 16; bit++)
            {
                yield return (band, value ^ (1 << bit));
            }
        }
    }
}
