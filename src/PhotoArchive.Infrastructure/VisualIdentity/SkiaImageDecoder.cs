using System.Buffers.Binary;
using PhotoArchive.Application.VisualIdentity;
using SkiaSharp;

namespace PhotoArchive.Infrastructure.VisualIdentity;

public sealed class SkiaImageDecoder(VisualPolicy policy) : IImageDecoder
{
    // Only bounded JPEG decoding may exceed the analytical source pixel ceiling.
    private const int MaxCameraPixels = 50_000_000;
    private const int MaxCameraEdge = 10_000;
    private int scaledEdge;
    private bool browsing;
    private bool analysis;

    // Keep the full-pixel profile for images it already supports. Only the
    // additional camera path uses a reduced representation.
    public static SkiaImageDecoder ForAnalysis(VisualPolicy policy) => new(policy) { analysis = true };

    public static SkiaImageDecoder ForBrowsing(VisualPolicy policy, int maximumEdge)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumEdge, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumEdge, 2048);
        return new(policy) { browsing = true, scaledEdge = maximumEdge * 2 };
    }

    public static SkiaImageDecoder ForOcr(VisualPolicy policy) => new(policy) { analysis = true, scaledEdge = 2048 };

    public static VisualPolicy DefaultPolicy => new("SkiaSharp-3.119.4-JPEG-v3",
        Limit("PHOTOARCHIVE_VISUAL_MAX_PIXELS", 16_000_000, 1, 24_000_000),
        Limit("PHOTOARCHIVE_VISUAL_MAX_EDGE", 8192, 1, 12000),
        Limit("PHOTOARCHIVE_VISUAL_MAX_ENCODED_MIB", 32, 1, 64) * 1024L * 1024L);

    public VisualPolicy Policy { get; } = policy;

    public DecodedImage Decode(Stream input, CancellationToken cancellation)
    {
        var length = input.Length;
        if (length > Policy.MaxEncodedBytes || length > int.MaxValue)
        {
            throw Deferred();
        }
        var bytes = new byte[(int)length];
        for (var offset = 0; offset < bytes.Length;)
        {
            cancellation.ThrowIfCancellationRequested();
            var take = Math.Min(128 * 1024, bytes.Length - offset);
            input.ReadExactly(bytes.AsSpan(offset, take));
            offset += take;
        }
        var (format, width, height) = Inspect(bytes, cancellation, browsing, analysis, out var primaryLength);
        if (width < 1 || height < 1)
        {
            throw Malformed();
        }
        var exceedsPixels = (long)width * height > Policy.MaxPixels;
        var targetEdge = analysis && scaledEdge == 0 && exceedsPixels ? 4096 : scaledEdge;
        var canScale = targetEdge > 0 && format == "JPEG" && Math.Max(width, height) > targetEdge;
        if (analysis && (width > Policy.MaxEdge || height > Policy.MaxEdge)) throw Deferred();
        if (canScale ? width > MaxCameraEdge || height > MaxCameraEdge || (long)width * height > MaxCameraPixels :
            width > Policy.MaxEdge || height > Policy.MaxEdge || (long)width * height > Policy.MaxPixels)
        {
            throw Deferred();
        }
        cancellation.ThrowIfCancellationRequested();
        using var encoded = new MemoryStream(bytes, 0, primaryLength, writable: false);
        using var codec = SKCodec.Create(encoded) ?? throw Malformed();
        // Skia reports zero frames for some still-image codecs.
        if (codec.Info.Width != width || codec.Info.Height != height || codec.FrameCount > 1 ||
            (int)codec.EncodedOrigin is < 1 or > 8)
        {
            throw Unsupported("UnqualifiedImageStructure");
        }
        if (canScale)
        {
            var dimensions = codec.GetScaledDimensions((float)targetEdge / Math.Max(width, height));
            if (dimensions.Width < 1 || dimensions.Height < 1 || dimensions.Width > Policy.MaxEdge ||
                dimensions.Height > Policy.MaxEdge || (long)dimensions.Width * dimensions.Height > Policy.MaxPixels ||
                // JPEG codecs may bottom out at 1/8 size even for a small thumbnail.
                Math.Max(dimensions.Width, dimensions.Height) > Math.Max(1536, targetEdge * 2) ||
                (analysis && scaledEdge == 0 && (long)dimensions.Width * dimensions.Height > 16_000_000) ||
                (dimensions.Width == width && dimensions.Height == height && exceedsPixels))
                throw Deferred();
            if (analysis && scaledEdge == 0) format = DecodedImage.ScaledJpeg;
            width = dimensions.Width;
            height = dimensions.Height;
        }
        using var srgb = SKColorSpace.CreateSrgb();
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul, srgb);
        var pixels = new byte[checked(width * height * 4)];
        if (codec.GetPixels(info, pixels) != SKCodecResult.Success)
        {
            throw Malformed();
        }
        cancellation.ThrowIfCancellationRequested();
        return new DecodedImage(width, height, (int)codec.EncodedOrigin, pixels, format);
    }

    private static (string Format, int Width, int Height) Inspect(ReadOnlySpan<byte> bytes, CancellationToken cancellation, bool browsing, bool analysis, out int primaryLength)
    {
        primaryLength = bytes.Length;
        if (bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
        {
            return Png(bytes, cancellation, browsing, analysis);
        }
        if (bytes.Length >= 2 && bytes[0] == 255 && bytes[1] == 216)
        {
            return Jpeg(bytes, cancellation, browsing, analysis, out primaryLength);
        }
        if (bytes.StartsWith("BM"u8))
        {
            if (bytes.Length < 54)
            {
                throw Malformed();
            }
            if (BinaryPrimitives.ReadInt32LittleEndian(bytes[14..]) != 40 ||
                BinaryPrimitives.ReadUInt16LittleEndian(bytes[26..]) != 1 ||
                BinaryPrimitives.ReadUInt16LittleEndian(bytes[28..]) != 24 ||
                BinaryPrimitives.ReadInt32LittleEndian(bytes[30..]) != 0)
            {
                throw Unsupported("UnqualifiedBmp");
            }
            var height = BinaryPrimitives.ReadInt32LittleEndian(bytes[22..]);
            return ("BMP", BinaryPrimitives.ReadInt32LittleEndian(bytes[18..]),
                height == int.MinValue ? 0 : Math.Abs(height));
        }
        throw Unsupported("UnqualifiedImageFormat");
    }

    private static (string, int, int) Png(ReadOnlySpan<byte> bytes, CancellationToken cancellation, bool browsing, bool analysis)
    {
        if (bytes.Length < 33 || !bytes.Slice(12, 4).SequenceEqual("IHDR"u8) ||
            BinaryPrimitives.ReadUInt32BigEndian(bytes[8..]) != 13)
        {
            throw Malformed();
        }
        if (bytes[24] != 8)
        {
            throw Unsupported("UnqualifiedBitDepth");
        }
        var width = BinaryPrimitives.ReadInt32BigEndian(bytes[16..]);
        var height = BinaryPrimitives.ReadInt32BigEndian(bytes[20..]);
        var srgb = false;
        var gamma = false;
        var imageData = false;
        var dataEnded = false;
        var physicalSize = false;
        var compatible = bytes[25] is 2 or 6 && bytes[26] == 0 && bytes[27] == 0 && bytes[28] <= 1;
        for (var offset = 8; offset <= bytes.Length - 12;)
        {
            cancellation.ThrowIfCancellationRequested();
            var length = BinaryPrimitives.ReadUInt32BigEndian(bytes[offset..]);
            if (length > bytes.Length - offset - 12)
            {
                throw Malformed();
            }
            var type = bytes.Slice(offset + 4, 4);
            if (analysis)
            {
                var payload = bytes.Slice(offset + 8, (int)length);
                var colour = type.SequenceEqual("sRGB"u8) || type.SequenceEqual("gAMA"u8);
                if (colour || gamma || type.SequenceEqual("IHDR"u8) || type.SequenceEqual("pHYs"u8))
                {
                    var expected = BinaryPrimitives.ReadUInt32BigEndian(bytes[(offset + 8 + (int)length)..]);
                    if (!ValidPngCrc(bytes.Slice(offset + 4, 4 + (int)length), expected, cancellation))
                        throw Malformed();
                }
                if (colour && imageData) throw Malformed();
                if (type.SequenceEqual("sRGB"u8))
                {
                    if (srgb || length != 1 || payload[0] > 3) throw Malformed();
                    srgb = true;
                }
                else if (type.SequenceEqual("gAMA"u8))
                {
                    if (gamma || length != 4) throw Malformed();
                    if (BinaryPrimitives.ReadUInt32BigEndian(payload) != 45455)
                        throw Unsupported("UnqualifiedRenderingMetadata");
                    gamma = true;
                }
                else if (type.SequenceEqual("pHYs"u8))
                {
                    if (physicalSize || imageData || length != 9 || payload[8] > 1) throw Malformed();
                    physicalSize = true;
                }
                else if (type.SequenceEqual("IDAT"u8))
                {
                    if (dataEnded) throw Malformed();
                    imageData = true;
                }
                else if (type.SequenceEqual("IHDR"u8))
                {
                    if (offset != 8) throw Malformed();
                }
                else if (!type.SequenceEqual("IEND"u8))
                {
                    compatible = false;
                    dataEnded = imageData;
                }
            }
            if (type.SequenceEqual("acTL"u8) || type.SequenceEqual("fcTL"u8) || type.SequenceEqual("fdAT"u8))
            {
                throw Unsupported("UnqualifiedMultiFrame");
            }
            if (type.SequenceEqual("iCCP"u8) || !analysis && type.SequenceEqual("gAMA"u8) || type.SequenceEqual("cHRM"u8))
            {
                if (!browsing) throw Unsupported("UnqualifiedRenderingMetadata");
                if (length > 1024 * 1024 || type.SequenceEqual("gAMA"u8) &&
                    (length != 4 || BinaryPrimitives.ReadUInt32BigEndian(bytes[(offset + 8)..]) == 0) ||
                    type.SequenceEqual("cHRM"u8) && length != 32)
                    throw Malformed();
                var data = bytes.Slice(offset + 4, checked((int)length + 4));
                if (!ValidPngCrc(data, BinaryPrimitives.ReadUInt32BigEndian(bytes[(offset + data.Length + 4)..]), cancellation))
                    throw Malformed();
            }
            if (type.SequenceEqual("cICP"u8) || type.SequenceEqual("mDCv"u8) || type.SequenceEqual("cLLi"u8) ||
                type.SequenceEqual("eXIf"u8))
            {
                throw Unsupported("UnqualifiedRenderingMetadata");
            }
            if (type.SequenceEqual("zTXt"u8) || type.SequenceEqual("iTXt"u8))
            {
                throw Unsupported("UnqualifiedPngTextEncoding");
            }
            offset += (int)length + 12;
            if (type.SequenceEqual("IEND"u8))
            {
                if (length != 0 || offset != bytes.Length || analysis && !imageData) throw Malformed();
                if (gamma && (!srgb || !compatible)) throw Unsupported("UnqualifiedRenderingMetadata");
                return ("PNG", width, height);
            }
        }
        throw Malformed();
    }

    private static bool ValidPngCrc(ReadOnlySpan<byte> data, uint expected, CancellationToken cancellation)
    {
        uint crc = uint.MaxValue;
        for (var i = 0; i < data.Length; i++)
        {
            if ((i & 4095) == 0) cancellation.ThrowIfCancellationRequested();
            crc ^= data[i];
            for (var bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320U : 0);
        }
        return ~crc == expected;
    }

    private static (string, int, int) Jpeg(ReadOnlySpan<byte> bytes, CancellationToken cancellation, bool browsing, bool analysis, out int primaryLength)
    {
        var width = 0;
        var height = 0;
        var scanned = false;
        List<byte[]>? profile = null;
        var profileParts = 0;
        var motionOffset = 0;
        var padding = 0;
        var uncalibrated = false;
        for (var offset = 2; offset < bytes.Length - 1;)
        {
            cancellation.ThrowIfCancellationRequested();
            if (bytes[offset++] != 255)
            {
                throw Malformed();
            }
            while (offset < bytes.Length && bytes[offset] == 255)
            {
                offset++;
            }
            if (offset >= bytes.Length)
            {
                throw Malformed();
            }
            var marker = bytes[offset++];
            if (marker == 0xd9)
            {
                if (!scanned) throw Malformed();
                if (profile is not null)
                {
                    if (profile.Count != profileParts) throw Malformed();
                    var dataBytes = profile.SelectMany(part => part).ToArray();
                    if (analysis && (dataBytes.Length < 132 || BinaryPrimitives.ReadUInt32BigEndian(dataBytes) != dataBytes.Length ||
                        !dataBytes.AsSpan(16, 4).SequenceEqual("RGB "u8) || !dataBytes.AsSpan(36, 4).SequenceEqual("acsp"u8)))
                        throw Unsupported("UnqualifiedRenderingMetadata");
                    using var icc = SKColorSpaceIccProfile.Create(dataBytes) ?? throw Malformed();
                    using var colour = SKColorSpace.CreateIcc(icc) ?? throw Malformed();
                }
                if (uncalibrated && profile is null) throw Unsupported("UnqualifiedRenderingMetadata");
                var trailer = bytes[offset..];
                if (analysis && trailer.EndsWith("SEFT"u8))
                {
                    if (!SamsungSef.Validate(trailer, motionOffset, padding, cancellation, out _, out _))
                        throw Unsupported("UnqualifiedJpegTrailer");
                }
                else if (analysis && motionOffset != 0)
                {
                    if (padding > trailer.Length || trailer.Length - padding != motionOffset ||
                        trailer[..padding].IndexOfAnyExcept((byte)0, (byte)255) >= 0 ||
                        !MotionVideo(trailer[padding..], cancellation))
                        throw Unsupported("UnqualifiedJpegTrailer");
                }
                else if (trailer.Length > 4096 || trailer.IndexOf(new byte[] { 255, 216 }) >= 0 ||
                    analysis && trailer.Length != 0 && trailer.IndexOfAnyExcept((byte)0, (byte)255) >= 0 &&
                    trailer.IndexOfAnyExcept(trailer[0]) >= 0)
                    throw Unsupported("UnqualifiedJpegTrailer");
                // Only the complete primary encoding reaches the codec.
                primaryLength = offset;
                return ("JPEG", width, height);
            }
            if (marker == 0xd8 || offset > bytes.Length - 2)
            {
                throw Malformed();
            }
            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes[offset..]);
            if (length < 2 || length > bytes.Length - offset)
            {
                throw Malformed();
            }
            var data = bytes.Slice(offset + 2, length - 2);
            if (marker == 0xc0 || (browsing || analysis) && marker == 0xc2)
            {
                if (data.Length < 6 || width != 0)
                {
                    throw Malformed();
                }
                if (data[0] != 8 || data[5] is not (1 or 3))
                {
                    throw Unsupported("UnqualifiedJpegColourOrDepth");
                }
                height = BinaryPrimitives.ReadUInt16BigEndian(data[1..]);
                width = BinaryPrimitives.ReadUInt16BigEndian(data[3..]);
            }
            else if (marker is >= 0xc0 and <= 0xcf and not (0xc4 or 0xcc))
            {
                throw Unsupported("UnqualifiedJpegEncoding");
            }
            if (marker == 0xe2 && data.StartsWith("ICC_PROFILE\0"u8))
            {
                if (!browsing && !analysis) throw Unsupported("UnqualifiedRenderingMetadata");
                if (data.Length <= 14 || scanned || data[13] is 0 or > 16) throw Malformed();
                profile ??= [];
                if (profile.Count == 0) profileParts = data[13];
                if (data[12] != profile.Count + 1 || data[13] != profileParts) throw Malformed();
                profile.Add(data[14..].ToArray());
            }
            if (marker == 0xe2 && data.StartsWith("MPF\0"u8))
            {
                throw Unsupported("UnqualifiedJpegAdditionalImage");
            }
            if (analysis && marker == 0xe1 && data.StartsWith("http://ns.adobe.com/xap/1.0/\0"u8))
            {
                if (data.IndexOf("http://ns.google.com/photos/1.0/container/"u8) >= 0 && data.IndexOf("MotionPhoto"u8) >= 0)
                    ReadMotionDirectory(data["http://ns.adobe.com/xap/1.0/\0"u8.Length..], ref motionOffset, ref padding);
                ReadLegacyOffset(data, ref motionOffset);
            }
            if (marker == 0xe1 && data.StartsWith("Exif\0\0"u8))
            {
                InspectExifColour(data[6..], analysis, ref uncalibrated);
            }
            offset += length;
            if (marker == 0xda)
            {
                scanned = true;
                offset = NextJpegMarker(bytes, offset, cancellation);
            }
        }
        throw Malformed();
    }


    internal static void ReadLegacyOffset(ReadOnlySpan<byte> data, ref int motionOffset)
    {
        var offsetTag = "GCamera:MicroVideoOffset=\""u8;
        var index = data.IndexOf(offsetTag);
        if (index < 0) return;
        var value = data[(index + offsetTag.Length)..];
        var end = value.IndexOf((byte)'"');
        if (motionOffset != 0 || end is < 1 or > 9 || value[(end + 1)..].IndexOf(offsetTag) >= 0 ||
            !int.TryParse(value[..end], System.Globalization.NumberStyles.None, null, out motionOffset) || motionOffset <= 0)
            throw Malformed();
    }

    internal static void ReadMotionDirectory(ReadOnlySpan<byte> packet, ref int offset, ref int padding)
    {
        // XMP is confined to one APP1 segment. Never resolve external XML resources.
        using var stream = new MemoryStream(packet.ToArray(), writable: false);
        using var reader = System.Xml.XmlReader.Create(stream, new System.Xml.XmlReaderSettings
        {
            DtdProcessing = System.Xml.DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 65535
        });
        const string container = "http://ns.google.com/photos/1.0/container/";
        const string item = container + "item/";
        var count = 0;
        try
        {
            while (reader.Read())
            {
                if (reader.Depth > 32) throw Malformed();
                if (reader.NodeType != System.Xml.XmlNodeType.Element || reader.NamespaceURI != container ||
                    reader.LocalName != "Item") continue;
                var mime = reader.GetAttribute("Mime", item);
                var semantic = reader.GetAttribute("Semantic", item);
                var length = reader.GetAttribute("Length", item);
                var pad = reader.GetAttribute("Padding", item);
                if (++count == 1 && mime == "image/jpeg" && semantic == "Primary" && length is null or "0")
                {
                    if (pad is not null && (!int.TryParse(pad, System.Globalization.NumberStyles.None, null, out padding)
                        || padding > 4096)) throw Malformed();
                }
                else if (count == 2 && mime == "video/mp4" && semantic == "MotionPhoto" && pad is null or "0" &&
                    offset == 0 && int.TryParse(length, System.Globalization.NumberStyles.None, null, out offset) && offset > 0)
                {
                    continue;
                }
                else throw Unsupported("UnqualifiedJpegAdditionalImage");
            }
        }
        catch (System.Xml.XmlException) { throw Malformed(); }
        if (count != 2) throw Malformed();
    }

    // Inspect the declared video envelope only. Never decode or allocate the
    // appended stream. Reject unknown, truncated or duplicate top-level boxes.
    internal static bool MotionVideo(ReadOnlySpan<byte> video, CancellationToken cancellation)
    {
        var movie = false;
        var media = false;
        for (var index = 0; index < 32 && video.Length >= 8; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            var size = BinaryPrimitives.ReadUInt32BigEndian(video);
            if (size < 8 || size > video.Length) return false;
            var type = video.Slice(4, 4);
            if (index == 0)
            {
                if (!type.SequenceEqual("ftyp"u8) || size < 16 || (size & 3) != 0) return false;
            }
            else if (type.SequenceEqual("moov"u8) && !movie && size > 8) movie = true;
            else if (type.SequenceEqual("mdat"u8) && !media && size > 8) media = true;
            else if (!type.SequenceEqual("free"u8)) return false;
            video = video[(int)size..];
        }
        return video.IsEmpty && movie && media;
    }

    internal static ushort? InspectExifColour(ReadOnlySpan<byte> tiff, bool analysis, ref bool uncalibrated)
    {
        var little = tiff.StartsWith("II"u8);
        if (tiff.Length < 8 || (!little && !tiff.StartsWith("MM"u8)) || Read16(tiff[2..], little) != 42)
        {
            throw Malformed();
        }
        var root = Read32(tiff[4..], little);
        ushort? colour = null;
        var exif = InspectDirectory(root, tiff, little, analysis, ref uncalibrated, ref colour);
        if (exif != 0)
        {
            InspectDirectory(exif, tiff, little, analysis, ref uncalibrated, ref colour);
        }
        return colour;
    }

    private static uint InspectDirectory(uint offset, ReadOnlySpan<byte> tiff, bool little, bool analysis,
        ref bool uncalibrated, ref ushort? colour)
    {
        if (offset < 8 || offset > tiff.Length - 2)
        {
            throw Malformed();
        }
        var directory = tiff[(int)offset..];
        var count = Read16(directory, little);
        if (count > (directory.Length - 2) / 12)
        {
            throw Malformed();
        }
        uint exif = 0;
        for (var entry = 0; entry < count; entry++)
        {
            var field = directory.Slice(2 + 12 * entry, 12);
            var tag = Read16(field, little);
            if (tag == 0xa001)
            {
                if (Read16(field[2..], little) != 3 || Read32(field[4..], little) != 1)
                    throw Unsupported("UnqualifiedRenderingMetadata");
                var space = Read16(field[8..], little);
                colour = space;
                if (analysis && space == 65535) uncalibrated = true;
                else if (space != 1) throw Unsupported("UnqualifiedRenderingMetadata");
            }
            if (tag == 0x8769)
            {
                if (Read16(field[2..], little) != 4 || Read32(field[4..], little) != 1)
                {
                    throw Malformed();
                }
                exif = Read32(field[8..], little);
            }
        }
        return exif;
    }

    private static ushort Read16(ReadOnlySpan<byte> input, bool little) => little
        ? BinaryPrimitives.ReadUInt16LittleEndian(input) : BinaryPrimitives.ReadUInt16BigEndian(input);

    private static uint Read32(ReadOnlySpan<byte> input, bool little) => little
        ? BinaryPrimitives.ReadUInt32LittleEndian(input) : BinaryPrimitives.ReadUInt32BigEndian(input);

    internal static int NextJpegMarker(ReadOnlySpan<byte> bytes, int offset, CancellationToken cancellation)
    {
        while (offset < bytes.Length - 1)
        {
            cancellation.ThrowIfCancellationRequested();
            var marker = bytes[offset..].IndexOf((byte)255);
            if (marker < 0 || offset + marker >= bytes.Length - 1)
            {
                break;
            }
            offset += marker;
            if (bytes[offset + 1] is 0 or >= 0xd0 and <= 0xd7)
            {
                offset += 2;
            }
            else if (bytes[offset + 1] == 255)
            {
                offset++;
            }
            else
            {
                return offset;
            }
        }
        throw Malformed();
    }

    private static int Limit(string name, int fallback, int min, int max) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), out var value) ? Math.Clamp(value, min, max) : fallback;

    private static DecodeException Unsupported(string issue) => new(VisualStatus.Unsupported, issue);
    private static DecodeException Deferred() => new(VisualStatus.Deferred, "VisualResourceLimit");
    private static DecodeException Malformed() => new(VisualStatus.Malformed, "MalformedImage");
}
