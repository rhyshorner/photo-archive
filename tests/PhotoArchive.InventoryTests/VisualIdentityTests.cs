using PhotoArchive.Application.VisualIdentity;
using SkiaSharp;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class VisualIdentityTests
{
    [Theory]
    [InlineData(98)]
    [InlineData(205)]
    [InlineData(267)]
    public void Bounded_jpeg_trailer_preserves_pixels_and_source_bytes(int trailerLength)
    {
        var jpeg = VisualFixtures.Encode(37, 28, VisualFixtures.Pattern, SKEncodedImageFormat.Jpeg);
        var bytes = jpeg.Concat(Enumerable.Repeat((byte)0x41, trailerLength)).ToArray();
        var before = bytes.ToArray();
        Assert.Equal(Fingerprint(jpeg).Digest, Fingerprint(bytes).Digest);
        Assert.Equal(before, bytes);
        var large = jpeg.Concat(new byte[4097]).ToArray();
        Assert.Throws<DecodeException>(() => VisualFixtures.Read(large));
        Assert.Throws<DecodeException>(() => VisualFixtures.Read([.. jpeg, 255, 216, 255, 217]));
    }

    [Fact]
    public void Real_png_bmp_and_jpeg_produce_qualified_pixels()
    {
        var png = VisualFixtures.Encode(37, 28, VisualFixtures.Pattern);
        var bmp = VisualFixtures.Bmp(37, 28, VisualFixtures.Pattern);
        var withText = VisualFixtures.PngChunk(png, "tEXt"u8, "Title\0Synthetic"u8.ToArray());
        var a = VisualFixtures.Read(png);
        Assert.Equal(VisualFixtures.Read(bmp).Rgba, a.Rgba);
        Assert.Equal(CanonicalPixels.Fingerprint(a).Digest, Fingerprint(withText).Digest);
        Assert.Equal(CanonicalPixels.Fingerprint(a).Digest, Fingerprint(bmp).Digest);
        var jpeg = VisualFixtures.Encode(37, 28, VisualFixtures.Pattern, SKEncodedImageFormat.Jpeg);
        Assert.Equal("JPEG", VisualFixtures.Read(jpeg).Format);
        Assert.Equal(Fingerprint(jpeg).Digest, Fingerprint(VisualFixtures.JpegMarker(jpeg, 0xfe, "fixture"u8)).Digest);
        Assert.NotEqual(Fingerprint(jpeg).Digest, Fingerprint(png).Digest);
    }

    [Fact]
    public void Exif_orientation_matches_the_lossless_rendered_pixels()
    {
        var jpeg = VisualFixtures.Encode(37, 28, VisualFixtures.Pattern, SKEncodedImageFormat.Jpeg);
        var original = VisualFixtures.Read(jpeg);
        var rotated = VisualFixtures.OrientedJpeg(jpeg, 6);
        Assert.Equal(6, VisualFixtures.Read(rotated).Orientation);
        var expected = VisualFixtures.Encode(28, 37, (x, y) =>
        {
            var index = ((27 - x) * 37 + y) * 4;
            return new SKColor(original.Rgba[index], original.Rgba[index + 1], original.Rgba[index + 2]);
        });
        Assert.Equal(Fingerprint(expected).Digest, Fingerprint(rotated).Digest);
        Assert.NotEqual(Fingerprint(jpeg).Digest, Fingerprint(rotated).Digest);
    }

    [Theory]
    [InlineData(1, "123456")]
    [InlineData(2, "214365")]
    [InlineData(3, "654321")]
    [InlineData(4, "563412")]
    [InlineData(5, "135246")]
    [InlineData(6, "531642")]
    [InlineData(7, "642531")]
    [InlineData(8, "246135")]
    public void Every_orientation_has_the_expected_row_order(int orientation, string order)
    {
        byte[] Pixel(char value) => [(byte)value, 1, 2, 255];
        var original = new DecodedImage(2, 3, orientation, "123456".SelectMany(Pixel).ToArray(), "fixture");
        var expected = new DecodedImage(orientation >= 5 ? 3 : 2, orientation >= 5 ? 2 : 3, 1,
            order.SelectMany(Pixel).ToArray(), "fixture");
        Assert.Equal(CanonicalPixels.Fingerprint(expected).Digest, CanonicalPixels.Fingerprint(original).Digest);
    }

    [Fact]
    public void Alpha_dimensions_and_pixels_participate_in_exact_identity()
    {
        var alpha = VisualFixtures.Encode(2, 2, (_, _) => new SKColor(10, 20, 30, 64));
        var decoded = VisualFixtures.Read(alpha);
        Assert.Equal(new byte[] { 10, 20, 30, 64 }, decoded.Rgba[..4]);
        Assert.NotEqual(Fingerprint(alpha).Digest,
            Fingerprint(VisualFixtures.Encode(2, 2, (_, _) => new SKColor(10, 20, 30, 65))).Digest);
        Assert.NotEqual(Fingerprint(alpha).Digest,
            CanonicalPixels.Fingerprint(decoded with { Width = 1, Height = 4 }).Digest);
        var changed = (byte[])decoded.Rgba.Clone();
        changed[0]++;
        Assert.NotEqual(Fingerprint(alpha).Digest, CanonicalPixels.Fingerprint(decoded with { Rgba = changed }).Digest);
    }

    [Fact]
    public void Resource_and_format_gates_run_before_pixel_allocation()
    {
        var png = VisualFixtures.Encode(32, 32, VisualFixtures.Pattern);
        var high = (byte[])png.Clone();
        high[24] = 16;
        var animation = VisualFixtures.PngChunk(png, "acTL"u8, [0, 0, 0, 2, 0, 0, 0, 0]);
        var profile = VisualFixtures.PngChunk(png, "iCCP"u8, "invalid"u8.ToArray());
        Assert.Equal("UnqualifiedMultiFrame", Assert.Throws<DecodeException>(() => VisualFixtures.Read(animation)).Category);
        Assert.Equal("UnqualifiedRenderingMetadata", Assert.Throws<DecodeException>(() => VisualFixtures.Read(profile)).Category);
        Assert.Equal("UnqualifiedBitDepth", Assert.Throws<DecodeException>(() => VisualFixtures.Read(high)).Category);
        Assert.Equal(VisualStatus.Unsupported, Assert.Throws<DecodeException>(() => VisualFixtures.Read("GIF89a"u8.ToArray())).Status);
        var jpeg = VisualFixtures.Encode(32, 32, VisualFixtures.Pattern, SKEncodedImageFormat.Jpeg);
        Assert.Equal("UnqualifiedRenderingMetadata", Assert.Throws<DecodeException>(() =>
            VisualFixtures.Read(VisualFixtures.JpegMarker(jpeg, 0xe2, "ICC_PROFILE\0fixture"u8))).Category);
        var adobeExif = VisualFixtures.JpegMarker(jpeg, 0xe1,
            [.. "Exif\0\0II"u8, 42, 0, 8, 0, 0, 0, 1, 0, 1, 160, 3, 0, 1, 0, 0, 0, 255, 255, 0, 0, 0, 0, 0, 0]);
        Assert.Equal("UnqualifiedRenderingMetadata", Assert.Throws<DecodeException>(() => VisualFixtures.Read(adobeExif)).Category);
        Assert.Equal(VisualStatus.Unsupported, Assert.Throws<DecodeException>(() => VisualFixtures.Read([.. jpeg, .. jpeg])).Status);
        Assert.Equal(VisualStatus.Malformed, Assert.Throws<DecodeException>(() => VisualFixtures.Read(png[..^12])).Status);
        Assert.Equal(VisualStatus.Deferred,
            Assert.Throws<DecodeException>(() => VisualFixtures.Read(png, VisualFixtures.Policy with { MaxPixels = 1023 })).Status);
        Assert.Equal(VisualStatus.Deferred,
            Assert.Throws<DecodeException>(() => VisualFixtures.Read(png, VisualFixtures.Policy with { MaxEncodedBytes = 10 })).Status);
    }

    [Fact]
    public void Difference_hash_bit_order_and_non_transitive_bounds_are_fixed()
    {
        var vector = VisualFixtures.Encode(9, 8, (x, y) => new SKColor(
            (byte)(y % 2 == 0 ? 255 - x * 20 : x * 20), 0, 0));
        Assert.Equal(0x00ff00ff00ff00ffUL, Fingerprint(vector).Perceptual);
        Assert.Null(Fingerprint(VisualFixtures.Encode(18, 16, (_, _) => SKColors.Gray)).Perceptual);
        Assert.Equal(4, CanonicalPixels.Distance(0, 0xf));
        Assert.Equal(4, CanonicalPixels.Distance(0xf, 0xff));
        Assert.Equal(8, CanonicalPixels.Distance(0, 0xff));
    }

    private static VisualFingerprint Fingerprint(byte[] bytes) => CanonicalPixels.Fingerprint(VisualFixtures.Read(bytes));
}
