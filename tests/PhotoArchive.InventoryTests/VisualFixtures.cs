using System.Buffers.Binary;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.VisualIdentity;
using SkiaSharp;

namespace PhotoArchive.InventoryTests;

internal static class VisualFixtures
{
    public static readonly VisualPolicy Policy = new("SkiaSharp-3.119.4", 16_000_000, 8192, 32 * 1024 * 1024);

    public static DecodedImage Read(byte[] bytes, VisualPolicy? policy = null)
    {
        using var stream = new MemoryStream(bytes);
        return new SkiaImageDecoder(policy ?? Policy).Decode(stream, CancellationToken.None);
    }

    public static byte[] Encode(int width, int height, Func<int, int, SKColor> pixel,
        SKEncodedImageFormat format = SKEncodedImageFormat.Png, int quality = 95)
    {
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                bitmap.SetPixel(x, y, pixel(x, y));
            }
        }
        using var encoded = bitmap.Encode(format, quality);
        return encoded.ToArray();
    }

    public static byte[] Bmp(int width, int height, Func<int, int, SKColor> pixel)
    {
        var stride = (width * 3 + 3) & ~3;
        var data = new byte[54 + stride * height];
        "BM"u8.CopyTo(data);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(2), data.Length);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(10), 54);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(22), height);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(28), 24);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var color = pixel(x, y);
                var offset = 54 + (height - y - 1) * stride + x * 3;
                data[offset] = color.Blue;
                data[offset + 1] = color.Green;
                data[offset + 2] = color.Red;
            }
        }
        return data;
    }

    public static byte[] JpegMarker(byte[] jpeg, byte marker, ReadOnlySpan<byte> payload)
    {
        var length = payload.Length + 2;
        return [.. jpeg[..2], 255, marker, (byte)(length >> 8), (byte)length, .. payload, .. jpeg[2..]];
    }

    public static byte[] OrientedJpeg(byte[] jpeg, byte orientation) => JpegMarker(jpeg, 0xe1,
        [.. "Exif\0\0II"u8, 42, 0, 8, 0, 0, 0, 1, 0, 18, 1, 3, 0, 1, 0, 0, 0, orientation, 0, 0, 0, 0, 0, 0, 0]);

    public static byte[] PngChunk(byte[] png, ReadOnlySpan<byte> type, byte[] payload)
    {
        var chunk = new byte[12 + payload.Length];
        BinaryPrimitives.WriteInt32BigEndian(chunk, payload.Length);
        type.CopyTo(chunk.AsSpan(4, 4));
        payload.CopyTo(chunk, 8);
        uint crc = uint.MaxValue;
        foreach (var value in chunk.AsSpan(4, 4 + payload.Length))
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320U : 0);
            }
        }
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + payload.Length), ~crc);
        return [.. png[..33], .. chunk, .. png[33..]];
    }

    public static SKColor Pattern(int x, int y)
    {
        var value = (byte)((x * 11 + y * 29 + x * y) & 255);
        return new SKColor(value, (byte)(value ^ 142), (byte)(255 - value));
    }
}
