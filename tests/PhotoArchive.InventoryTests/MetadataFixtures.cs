using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace PhotoArchive.InventoryTests;

internal static class MetadataFixtures
{
    internal static readonly byte[] PlainJpeg = Convert.FromBase64String("/9j/4AAQSkZJRgABAQEAYABgAAD/2wBDAAMCAgMCAgMDAwMEAwMEBQgFBQQEBQoHBwYIDAoMDAsKCwsNDhIQDQ4RDgsLEBYQERMUFRUVDA8XGBYUGBIUFRT/2wBDAQMEBAUEBQkFBQkUDQsNFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBT/wAARCAADAAIDASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwD8qqKKKAP/2Q==");

    public const string Xmp = """
        <x:xmpmeta xmlns:x="adobe:ns:meta/">
          <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:dc="http://purl.org/dc/elements/1.1/"
              xmlns:Iptc4xmpExt="http://iptc.org/std/Iptc4xmpExt/2008-02-29/"
              xmlns:mwg-rs="http://www.metadataworkinggroup.com/schemas/regions/"
              xmlns:stArea="http://ns.adobe.com/xmp/sType/Area#" xmlns:example="https://example.invalid/ns/">
              <dc:title><rdf:Alt><rdf:li xml:lang="x-default">Fixture title</rdf:li></rdf:Alt></dc:title>
              <dc:description><rdf:Alt><rdf:li xml:lang="x-default">Embedded description</rdf:li>
                <rdf:li xml:lang="fr">Château de test</rdf:li></rdf:Alt></dc:description>
              <dc:subject><rdf:Bag><rdf:li>fixture</rdf:li><rdf:li>portrait</rdf:li></rdf:Bag></dc:subject>
              <dc:rights><rdf:Alt><rdf:li xml:lang="x-default">Synthetic fixture rights</rdf:li></rdf:Alt></dc:rights>
              <Iptc4xmpExt:PersonInImage><rdf:Bag><rdf:li>Fictional Name</rdf:li></rdf:Bag></Iptc4xmpExt:PersonInImage>
              <Iptc4xmpExt:LocationCreated><rdf:Bag><rdf:li rdf:parseType="Resource">
                <Iptc4xmpExt:City>Synthetic City</Iptc4xmpExt:City>
              </rdf:li></rdf:Bag></Iptc4xmpExt:LocationCreated>
              <mwg-rs:Regions rdf:parseType="Resource">
                <mwg-rs:RegionList><rdf:Bag><rdf:li rdf:parseType="Resource">
                  <mwg-rs:Area stArea:x="0.25" stArea:y="0.50" stArea:w="0.20" stArea:h="0.30" stArea:unit="normalized"/>
                  <mwg-rs:Type>Face</mwg-rs:Type><mwg-rs:Name>Fictional Name</mwg-rs:Name>
                </rdf:li></rdf:Bag></mwg-rs:RegionList>
              </mwg-rs:Regions>
              <example:Unfamiliar>unknown evidence</example:Unfamiliar>
            </rdf:Description>
          </rdf:RDF>
        </x:xmpmeta>
        """;

    public static byte[] RichJpeg(bool gps = true, bool offset = true, bool badGps = false)
    {
        var xmp = Encoding.UTF8.GetBytes("http://ns.adobe.com/xap/1.0/\0" + Xmp);
        var iptc = Iptc();
        return [.. PlainJpeg[..2], .. JpegSection(0xe1, [.. "Exif\0\0"u8, .. Tiff(gps, offset, badGps)]),
            .. JpegSection(0xe1, xmp), .. JpegSection(0xed, iptc), .. PlainJpeg[2..]];
    }

    internal static byte[] PaddedJpeg(bool extended = false, bool corruptExtension = false, bool conflict = false, bool missingChunk = false, int padding = 4096, bool ordinaryOnly = false)
    {
        var xml = Xmp;
        byte[][] chunks = [];
        if (extended)
        {
            var property = conflict ? "<dc:title>Conflicting title</dc:title>" : "<example:Large>" + new string('z', 70000) + "</example:Large>";
            var extension = Encoding.UTF8.GetBytes("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description rdf:about=\"\" xmlns:example=\"https://example.invalid/ns/\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\">" + property + "</rdf:Description></rdf:RDF></x:xmpmeta>");
            var digest = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(extension));
            xml = xml.Replace("</rdf:Description>", "<note:HasExtendedXMP xmlns:note=\"http://ns.adobe.com/xmp/note/\">" + digest + "</note:HasExtendedXMP></rdf:Description>", StringComparison.Ordinal);
            var split = Math.Max(1, extension.Length / 2);
            byte[] Chunk(int offset, int count)
            {
                var header = new byte[8]; BinaryPrimitives.WriteInt32BigEndian(header, extension.Length);
                BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), offset);
                return JpegSection(0xe1, [.. "http://ns.adobe.com/xmp/extension/\0"u8, .. Encoding.ASCII.GetBytes(digest), .. header, .. extension.AsSpan(offset, count)]);
            }
            if (corruptExtension) extension[^2] ^= 1;
            chunks = missingChunk ? [Chunk(0, split)] : [Chunk(split, extension.Length - split), Chunk(0, split)];
        }
        var packet = Encoding.UTF8.GetBytes("<?xpacket begin=\"\ufeff\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>" + xml + new string(' ', padding) + "<?xpacket end=\"w\"?>");
        var standard = JpegSection(0xe1, [.. "http://ns.adobe.com/xap/1.0/\0"u8, .. packet]);
        if (ordinaryOnly) return [.. PlainJpeg[..20], .. standard, .. chunks.SelectMany(c => c), .. PlainJpeg[20..]];
        return [.. PlainJpeg[..2], .. JpegSection(0xe1, [.. "Exif\0\0"u8, .. Tiff()]), .. standard, .. chunks.SelectMany(c => c), .. JpegSection(0xed, Iptc()), .. PlainJpeg[2..]];
    }
    private static byte[] JpegSection(byte marker, byte[] data)
    {
        var size = data.Length + 2;
        return [0xff, marker, (byte)(size >> 8), (byte)size, .. data];
    }

    private static byte[] Iptc()
    {
        static byte[] Tag(byte record, byte tag, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            return [0x1c, record, tag, (byte)(bytes.Length >> 8), (byte)bytes.Length, .. bytes];
        }
        byte[] iim = [.. Tag(1, 90, "\u001b%G"), .. Tag(2, 5, "IPTC fixture title"),
            .. Tag(2, 25, "fixture"), .. Tag(2, 25, "second keyword"),
            .. Tag(2, 105, "IPTC headline"), .. Tag(2, 120, "IPTC caption")];
        return [.. "Photoshop 3.0\0"u8, .. "8BIM"u8, 4, 4, 0, 0,
            0, 0, (byte)(iim.Length >> 8), (byte)iim.Length, .. iim, .. (iim.Length % 2 == 0 ? [] : new byte[] { 0 })];
    }

    public static byte[] Tiff(bool gps = true, bool offset = true, bool badGps = false)
    {
        var exif = new List<IfdEntry>
        {
            Ascii(36867, "2024:06:01 14:23:10"), Ascii(36868,"2024:06:02 08:12:00"), Ascii(37521,"123"),
            Rational(33434, (1,125)), Rational(33437,(56,10)), Short(34855,200),
            Rational(37386,(50,1)), Ascii(42035,"Fixture Optics"), Ascii(42036,"Fixture Lens")
        };
        if (offset) exif.Add(Ascii(36881, "+10:00"));
        var geotags = new[]
        {
            Ascii(1,badGps ? "X" : "S"), Rational(2,(33,1),(51,1),(0,1)), Ascii(3,"E"),
            Rational(4,(151,1),(12,1),(0,1)), new IfdEntry(5,1,1,[1]), Rational(6,(12,1)),
            Rational(7,(4,1),(23,1),(10,1)), Ascii(29,"2024:06:01"), Rational(31,(7,1))
        };
        var root = new List<IfdEntry>
        {
            Long(256,2), Long(257,3), Short(258,8), Short(259,1), Short(262,1), Short(274,6),
            Ascii(271,"Fixture Camera Co"), Ascii(272,"Fixture Mk II"), Ascii(305,"Fixture Software"),
            Ascii(315,"Fixture Artist"), Ascii(33432,"Fixture Copyright"), Long(278,3), Long(279,6),
            new IfdEntry(273,4,1,[], Patch: 1), new IfdEntry(34665,4,1,[], Patch: 2)
        };
        if (gps) root.Add(new IfdEntry(34853,4,1,[], Patch: 3));
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("II"u8); writer.Write((ushort)42); writer.Write(8u);
        var patches = new Dictionary<int, long>();
        WriteIfd(writer, root, patches);
        SetOffset(writer, patches[2], (uint)stream.Length);
        WriteIfd(writer, exif, patches);
        if (gps)
        {
            SetOffset(writer, patches[3], (uint)stream.Length);
            WriteIfd(writer, geotags, patches);
        }
        SetOffset(writer, patches[1], (uint)stream.Length);
        writer.Write(new byte[6]);
        return stream.ToArray();
    }

    private sealed record IfdEntry(ushort Tag, ushort Type, uint Count, byte[] Data, int Patch = 0);
    private static IfdEntry Short(ushort tag, ushort value) => new(tag, 3, 1, BitConverter.GetBytes(value));
    private static IfdEntry Long(ushort tag, uint value) => new(tag, 4, 1, BitConverter.GetBytes(value));
    private static IfdEntry Ascii(ushort tag, string value) => new(tag, 2, (uint)value.Length + 1, Encoding.ASCII.GetBytes(value + "\0"));
    private static IfdEntry Rational(ushort tag, params (uint N, uint D)[] pairs) => new(tag, 5, (uint)pairs.Length,
        pairs.SelectMany(pair => BitConverter.GetBytes(pair.N).Concat(BitConverter.GetBytes(pair.D))).ToArray());

    private static void WriteIfd(BinaryWriter writer, IEnumerable<IfdEntry> entries, Dictionary<int, long> patches)
    {
        var items = entries.OrderBy(item => item.Tag).ToArray();
        writer.Write((ushort)items.Length);
        var data = new List<(long Position, byte[] Bytes)>();
        foreach (var item in items)
        {
            writer.Write(item.Tag); writer.Write(item.Type); writer.Write(item.Count);
            if (item.Patch != 0) patches[item.Patch] = writer.BaseStream.Position;
            if (item.Data.Length > 4)
            {
                data.Add((writer.BaseStream.Position, item.Data));
                writer.Write(0u);
            }
            else
            {
                writer.Write(item.Data);
                writer.Write(new byte[4 - item.Data.Length]);
            }
        }
        writer.Write(0u);
        foreach (var (position, value) in data)
        {
            SetOffset(writer, position, (uint)writer.BaseStream.Length);
            writer.Write(value);
            if (value.Length % 2 != 0) writer.Write((byte)0);
        }
    }

    private static void SetOffset(BinaryWriter writer, long position, uint value)
    {
        var end = writer.BaseStream.Position;
        writer.BaseStream.Position = position;
        writer.Write(value);
        writer.BaseStream.Position = end;
    }

    public static byte[] Png()
    {
        using var stream = new MemoryStream();
        stream.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        PngChunk(stream, "IHDR"u8, [0,0,0,2,0,0,0,3,8,0,0,0,0]);
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, true))
        {
            zlib.Write(new byte[9]);
        }
        PngChunk(stream, "IDAT"u8, compressed.ToArray());
        PngChunk(stream, "IEND"u8, []);
        return stream.ToArray();
    }

    public static byte[] Bmp()
    {
        var bytes = new byte[78];
        "BM"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(2), bytes.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(10), 54);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(18), 2);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(22), 3);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(26), 1);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(28), 24);
        return bytes;
    }

    public static byte[] Gif() =>
        Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");

    // Encoded from an 8 × 6 synthetic swatch using Pillow 13.0.0 and pillow-heif 1.9.0.
    public static byte[] WebP() => Convert.FromBase64String("UklGRjoAAABXRUJQVlA4IC4AAACQAQCdASoIAAYAAUAmJZgCdLoAA5gA/vSKMEtgFum7rvzNq7dp7H61UKnggwAA");
    public static byte[] Heic() => Convert.FromBase64String("AAAAHGZ0eXBoZWljAAAAAG1pZjFoZWljbWlhZgAAAXxtZXRhAAAAAAAAACFoZGxyAAAAAAAAAABwaWN0AAAAAAAAAAAAAAAAAAAAACJpbG9jAAAAAERAAAEAAQAAAAABoAABAAAAAAAAAFgAAAAjaWluZgAAAAAAAQAAABVpbmZlAgAAAAABAABodmMxAAAAAA5waXRtAAAAAAABAAAA/GlwcnAAAADcaXBjbwAAAHVodmNDAQNwAAAAkAAAAAAAHvAA/P34+AAADwNgAAEAGEABDAH//wNwAAADAJAAAAMAAAMAHroCQGEAAQApQgEBA3AAAAMAkAAAAwAAAwAeoCCBBZbqrprm4CGgwIAAAAyAAAADAIRiAAEABkQBwXPBiQAAABNjb2xybmNseAABAA0ABoAAAAAUaXNwZQAAAAAAAABAAAAAQAAAAChjbGFwAAAACAAAAAEAAAAGAAAAAf///8gAAAAC////xgAAAAIAAAAQcGl4aQAAAAADCAgIAAAAGGlwbWEAAAAAAAAAAQABBYECAwWEAAAAYG1kYXQAAABUKAGvDshuBhbokLclykGq3WoD0yyfV2WDwOVGgJig///8sfve/HKG+TWx6P/8X+wKpXThObaeAOmc0ZazjjvhZSD3fMLwkrUQ1SDX+17KxtfGZGjg");

    public static byte[] Dng()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("II"u8); writer.Write((ushort)42); writer.Write(8u);
        var patches = new Dictionary<int, long>();
        var matrix = Rational(50721, (1,1),(0,1),(0,1),(0,1),(1,1),(0,1),(0,1),(0,1),(1,1)) with { Type = 10 };
        WriteIfd(writer,
        [
            Long(254, 0), Long(256, 8), Long(257, 6), Short(258, 8), Short(259, 1), Short(262, 32803),
            new IfdEntry(273, 4, 1, [], Patch: 1), Short(274, 1), Short(277, 1), Long(278, 6), Long(279, 48),
            new IfdEntry(33421, 3, 2, [2,0,2,0]), new IfdEntry(33422, 1, 4, [0,1,1,2]),
            new IfdEntry(50706, 1, 4, [1,4,0,0]), new IfdEntry(50707, 1, 4, [1,1,0,0]),
            Ascii(50708, "Synthetic CFA fixture"), new IfdEntry(50710, 1, 3, [0,1,2]),
            Short(50711, 1), Long(50717, 255), matrix, Short(50778, 21)
        ], patches);
        SetOffset(writer, patches[1], (uint)stream.Length);
        writer.Write(Enumerable.Repeat((byte)64, 48).ToArray());
        return stream.ToArray();
    }

    private static void PngChunk(Stream stream, ReadOnlySpan<byte> name, ReadOnlySpan<byte> data)
    {
        Span<byte> integer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(integer, data.Length);
        stream.Write(integer); stream.Write(name); stream.Write(data);
        var crc = uint.MaxValue;
        foreach (var value in name.ToArray().Concat(data.ToArray()))
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xedb88320);
        }
        BinaryPrimitives.WriteUInt32BigEndian(integer, ~crc);
        stream.Write(integer);
    }
}
