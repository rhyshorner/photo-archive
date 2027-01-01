using System.Buffers.Binary;
using System.Text;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.VisualIdentity;
using SkiaSharp;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class SamsungCompatibilityTests
{
    private static readonly byte[] Jpeg = VisualFixtures.Encode(96, 72, VisualFixtures.Pattern, SKEncodedImageFormat.Jpeg);
    private static readonly (int, string, byte[]) Time = (0x0a01, "Image_UTC_Data", "1234567890123"u8.ToArray());
    private static readonly (int, string, byte[]) Country = (0x0aa1, "MCC_Data", "123"u8.ToArray());
    private static readonly (int, string, byte[]) Mode = (0x0c61, "Camera_Capture_Mode_Info", "1"u8.ToArray());

    private static byte[] Sef(byte[] primary, params (int Type, string Name, byte[] Data)[] entries)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(primary);
        var blocks = new List<(int Tag, int Start, int Length)>();
        foreach (var (type, name, data) in entries)
        {
            var start = (int)stream.Position;
            writer.Write(type << 16);
            writer.Write(name.Length);
            writer.Write(Encoding.ASCII.GetBytes(name));
            writer.Write(data);
            blocks.Add((type << 16, start, (int)stream.Position - start));
        }
        var directory = (int)stream.Position;
        writer.Write("SEFH"u8);
        writer.Write(107);
        writer.Write(blocks.Count);
        foreach (var (tag, start, length) in blocks)
        {
            writer.Write(tag);
            writer.Write(directory - start);
            writer.Write(length);
        }
        writer.Write((int)stream.Position - directory);
        writer.Write("SEFT"u8);
        return stream.ToArray();
    }

    private static DecodedImage Decode(byte[] bytes, bool ocr)
    {
        var decoder = ocr ? SkiaImageDecoder.ForOcr(VisualFixtures.Policy) :
            SkiaImageDecoder.ForAnalysis(VisualFixtures.Policy);
        using var stream = new MemoryStream(bytes);
        return decoder.Decode(stream, default);
    }

    private static void Equivalent(byte[] expected, byte[] actual)
    {
        foreach (var ocr in new[] { false, true })
        {
            var reference = Decode(expected, ocr);
            var result = Decode(actual, ocr);
            Assert.Equal((reference.Width, reference.Height, reference.Orientation),
                (result.Width, result.Height, result.Orientation));
            Assert.Equal(reference.Rgba, result.Rgba);
        }
    }

    private static void Rejected(byte[] bytes)
    {
        foreach (var ocr in new[] { false, true })
            Assert.Throws<DecodeException>(() => Decode(bytes, ocr));
    }

    [Fact]
    public void Metadata_and_distinct_names_with_the_same_type_preserve_primary_pixels()
    {
        Equivalent(Jpeg, Sef(Jpeg, Time, Country));
        Equivalent(Jpeg, CameraAnalysisTests.SamsungMotion(Jpeg));
        var oriented = VisualFixtures.OrientedJpeg(Jpeg, 6);
        var tagged = VisualFixtures.JpegMarker(oriented, 0xe1,
            "http://ns.adobe.com/xap/1.0/\0<ordinary/>"u8);
        Equivalent(tagged, Sef(tagged, Time, Country, Mode,
            (0x0ba1, "PhotoEditor_Re_Edit_Data", "{\"edit\":1}"u8.ToArray()),
            (0x0ba1, "Original_Path_Hash_Key", Encoding.ASCII.GetBytes(new string('a', 64) + "/1234567"))));
    }

    [Fact]
    public void Unknown_duplicate_and_image_bearing_blocks_are_refused()
    {
        Rejected(Sef(Jpeg, Time, Time));
        Rejected(Sef(Jpeg, Time, (0x0aa1, "Other", "123"u8.ToArray())));
        Rejected(Sef(Jpeg, Time, (0x0a01, "MCC_Data", "123"u8.ToArray())));
        Rejected(Sef(Jpeg, Time, (0x0aa1, "MCC_Data", Jpeg)));
        Rejected(Sef(Jpeg, Time, (1, "DualShot_1", Jpeg)));
        Rejected(Sef(Jpeg, Time, (0x0ab1, "DualShot_DepthMap_1", new byte[32])));
        Rejected(Sef(Jpeg, Time, (0x0ba1, "PhotoEditor_Re_Edit_Data", "not-json"u8.ToArray())));
        Rejected([.. Jpeg, .. Sef([], Time, Country), 0]);
    }

    [Fact]
    public void Directory_and_every_block_must_cover_the_trailer_exactly()
    {
        var valid = Sef(Jpeg, Time, Country);
        var directory = valid.Length - 44;
        foreach (var (offset, value) in new[] {
            (directory + 4, 108), (directory + 8, int.MaxValue), (directory + 12, 0),
            (directory + 16, 53), (directory + 20, 34), (directory + 20, 36),
            (directory + 28, 20), (directory + 32, 18), (directory + 32, 20),
            (valid.Length - 8, -1), (Jpeg.Length + 4, int.MaxValue), (Jpeg.Length + 4, 0)
        })
        {
            var broken = valid.ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(broken.AsSpan(offset), value);
            Rejected(broken);
        }
        Rejected([.. Jpeg, 0, .. valid[Jpeg.Length..]]);
        Rejected(valid[..^1]);
    }

    private static byte[] Motion(int padding = 59, int length = 114, int videoPadding = 0)
    {
        var xmp = $"""
            <r xmlns:c="http://ns.google.com/photos/1.0/container/" xmlns:i="http://ns.google.com/photos/1.0/container/item/">
              <c:Item i:Mime="image/jpeg" i:Semantic="Primary" i:Length="0" i:Padding="{padding}"/>
              <c:Item i:Mime="video/mp4" i:Semantic="MotionPhoto" i:Length="{length}" i:Padding="{videoPadding}"/>
            </r>
            """;
        var tagged = VisualFixtures.JpegMarker(Jpeg, 0xe1,
            [.. "http://ns.adobe.com/xap/1.0/\0"u8, .. Encoding.UTF8.GetBytes(xmp)]);
        return Sef(tagged, Time, Country, (0x0910, "Front_Cam_Selfie_Info", "123456789012345678901"u8.ToArray()),
            Mode, (0x0a30, "MotionPhoto_Data", "\0\0\0\u0010ftypisom\0\0\0\0\0\0\0\x09mdat\0\0\0\0\x09moov\0"u8.ToArray()));
    }

    [Fact]
    public void Motion_requires_the_matching_xmp_sef_and_complete_mp4_envelopes()
    {
        var motion = Motion();
        // The 34-byte MP4 is followed by a 72-byte directory and an 8-byte footer.
        Equivalent(Jpeg, motion);
        Rejected(Motion(padding: 58));
        Rejected(Motion(padding: 161));
        Rejected(Motion(length: 34));
        Rejected(Motion(length: 102));
        Rejected(Motion(length: 115));
        Rejected(Motion(videoPadding: 1));
        foreach (var offset in new[] { 114, 110, 94, 85, 80 })
        {
            var broken = motion.ToArray();
            broken[^offset] ^= 1;
            Rejected(broken);
        }
        Rejected([.. Jpeg, .. motion[^275..]]);
    }

    [Fact]
    public void Only_consistent_srgb_gamma_declarations_preserve_png_pixels()
    {
        var encoded = VisualFixtures.Encode(96, 72, VisualFixtures.Pattern);
        var plain = new List<byte>(encoded[..33]);
        for (var pos = 33; pos < encoded.Length;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(encoded.AsSpan(pos)) + 12;
            if (encoded.AsSpan(pos + 4, 4).SequenceEqual("IDAT"u8) || encoded.AsSpan(pos + 4, 4).SequenceEqual("IEND"u8))
                plain.AddRange(encoded[pos..(pos + length)]);
            pos += length;
        }
        var srgb = VisualFixtures.PngChunk(plain.ToArray(), "sRGB"u8, [0]);
        byte[] gamma = [0, 0, 0xb1, 0x8f];
        var tagged = VisualFixtures.PngChunk(srgb, "gAMA"u8, gamma);
        Equivalent(plain.ToArray(), tagged);
        Equivalent(srgb, tagged);
        Equivalent(plain.ToArray(), VisualFixtures.PngChunk(VisualFixtures.PngChunk(plain.ToArray(), "gAMA"u8, gamma), "sRGB"u8, [0]));
        Assert.Throws<DecodeException>(() => VisualFixtures.Read(tagged));
        Rejected(VisualFixtures.PngChunk(plain.ToArray(), "gAMA"u8, gamma));
        Rejected(VisualFixtures.PngChunk(srgb, "gAMA"u8, [0, 0, 0, 1]));
        Rejected(VisualFixtures.PngChunk(srgb, "gAMA"u8, [1]));
        Rejected(VisualFixtures.PngChunk(tagged, "sRGB"u8, [4]));
        Rejected(VisualFixtures.PngChunk(tagged, "gAMA"u8, gamma));
        Rejected(VisualFixtures.PngChunk(tagged, "iCCP"u8, [1]));
        Rejected([.. srgb[..^12], .. tagged[33..49], .. srgb[^12..]]);
        foreach (var crc in new[] { 32, 48, 61, tagged.Length - 1 })
        {
            var broken = tagged.ToArray();
            broken[crc] ^= 1;
            Rejected(broken);
        }
    }
}
