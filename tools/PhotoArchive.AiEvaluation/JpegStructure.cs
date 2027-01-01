using System.Buffers.Binary;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.VisualIdentity;
using static PhotoArchive.Infrastructure.VisualIdentity.SkiaImageDecoder;

namespace PhotoArchive.AiEvaluation;

// Observations only. The installed decoder decides acceptance independently.
internal sealed class JpegStructure
{
    public int Width { get; private set; }
    public int Height { get; private set; }
    public string Encoding { get; private set; } = "Unknown";
    public int PrimaryEnd { get; private set; }
    public int? TrailerBytes { get; private set; }
    public string Trailer { get; private set; } = "Unknown";
    public string Exif { get; private set; } = "Absent";
    public string Icc { get; private set; } = "Absent";
    public bool Mpf { get; private set; }
    public string Declaration { get; private set; } = "None";
    public int? VideoStart { get; private set; }
    public int? VideoBytes { get; private set; }
    public int? Padding { get; private set; }
    public string? StructuralError { get; private set; }

    public static JpegStructure Inspect(ReadOnlySpan<byte> bytes, CancellationToken token)
    {
        var result = new JpegStructure();
        if (bytes.Length < 2 || bytes[0] != 255 || bytes[1] != 216)
        {
            result.StructuralError = "MissingSOI";
            return result;
        }

        var scanned = false;
        var position = 2;
        while (position < bytes.Length)
        {
            token.ThrowIfCancellationRequested();
            if (bytes[position++] != 255) break;
            while (position < bytes.Length && bytes[position] == 255) position++;
            if (position == bytes.Length) break;
            var marker = bytes[position++];
            if (marker == 0xd9)
            {
                if (!scanned) result.StructuralError = "MissingScan";
                result.PrimaryEnd = position;
                result.ClassifyTrailer(bytes[position..], token);
                return result;
            }
            if (marker == 0xd8 || position > bytes.Length - 2) break;
            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes[position..]);
            if (length < 2 || length > bytes.Length - position) break;
            result.Observe(marker, bytes.Slice(position + 2, length - 2), scanned, bytes.Length);
            position += length;
            if (marker != 0xda) continue;
            scanned = true;
            try { position = NextJpegMarker(bytes, position, token); }
            catch (DecodeException) { break; }
        }
        result.StructuralError = scanned ? "IncompleteScanOrMissingEOI" : "InvalidHeader";
        return result;
    }

    private int profileParts;
    private int partCount;
    private string profileType = "Unknown";

    private void Observe(byte marker, ReadOnlySpan<byte> data, bool scanned, int fileLength)
    {
        if (marker is >= 0xc0 and <= 0xcf and not (0xc4 or 0xc8 or 0xcc) && data.Length >= 6)
        {
            Encoding = marker switch { 0xc0 => "Baseline", 0xc2 => "Progressive", _ => $"SOF-{marker:X2}" };
            Height = BinaryPrimitives.ReadUInt16BigEndian(data[1..]);
            Width = BinaryPrimitives.ReadUInt16BigEndian(data[3..]);
        }
        if (marker == 0xe2 && data.StartsWith("MPF\0"u8)) Mpf = true;
        if (marker == 0xe2 && data.StartsWith("ICC_PROFILE\0"u8))
        {
            partCount++;
            if (partCount == 1 && data.Length > 14) profileParts = data[13];
            if (Icc == "Malformed" || scanned || data.Length <= 14 || profileParts is < 1 or > 16 ||
                data[12] != partCount || data[13] != profileParts || partCount > profileParts)
                Icc = "Malformed";
            else if (partCount == 1)
                profileType = data.Length < 54 ? "ShortHeader" : data.Slice(30, 4).SequenceEqual("RGB "u8) ? "RGB" : "NonRGB";
            if (Icc != "Malformed") Icc = partCount == profileParts ? profileType : "Incomplete";
        }
        if (marker != 0xe1) return;
        if (data.StartsWith("Exif\0\0"u8))
        {
            bool uncalibrated = false;
            try
            {
                var space = InspectExifColour(data[6..], true, ref uncalibrated);
                Exif = uncalibrated ? "Uncalibrated" : space == 1 ? "sRGB" : "Unspecified";
            }
            catch (DecodeException ex) { Exif = ex.Category; }
        }
        var header = "http://ns.adobe.com/xap/1.0/\0"u8;
        if (!data.StartsWith(header)) return;
        var directory = data.IndexOf("http://ns.google.com/photos/1.0/container/"u8) >= 0 &&
            data.IndexOf("MotionPhoto"u8) >= 0;
        if (!directory && data.IndexOf("GCamera:MicroVideoOffset=\""u8) < 0) return;
        int offset = VideoBytes ?? 0, padding = 0;
        try
        {
            if (directory) ReadMotionDirectory(data[header.Length..], ref offset, ref padding);
            ReadLegacyOffset(data, ref offset);
            Declaration = directory ? "Directory" : "Legacy";
            VideoBytes = offset;
            VideoStart = fileLength - offset;
            Padding = padding;
        }
        catch (DecodeException ex) { Declaration = ex.Category; }
    }

    private void ClassifyTrailer(ReadOnlySpan<byte> trailer, CancellationToken token)
    {
        TrailerBytes = trailer.Length;
        if (trailer.IsEmpty) Trailer = "None";
        else if (trailer.EndsWith("SEFT"u8))
        {
            if (!SamsungSef.Validate(trailer, VideoBytes ?? 0, Padding ?? 0, token, out var start, out var length))
                Trailer = "InvalidSEF";
            else if (length == 0) Trailer = "SamsungMetadata";
            else
            {
                Trailer = "SamsungMotion";
                VideoStart = PrimaryEnd + start;
                VideoBytes = length;
                Declaration = "Samsung";
            }
        }
        else if (VideoBytes is int size && (size != trailer.Length - Padding || Padding > trailer.Length))
            Trailer = "MotionLengthMismatch";
        else if (Padding is int pad && trailer[..pad].IndexOfAnyExcept((byte)0, (byte)255) >= 0)
            Trailer = "InvalidMotionPadding";
        else if (VideoBytes.HasValue)
            Trailer = MotionVideo(trailer[Padding!.Value..], token) ? "DeclaredMP4" : "InvalidMotionBoxes";
        else if (trailer.IndexOfAnyExcept((byte)0, (byte)255) < 0)
            Trailer = trailer.Length > 4096 ? "ExcessPadding" : "Padding";
        else if (trailer.IndexOf(new byte[] { 255, 216 }) >= 0) Trailer = "AdditionalSOI";
        else if (trailer.Length >= 8 && trailer.Slice(4, 4).SequenceEqual("ftyp"u8)) Trailer = "UndeclaredMP4";
        else if (trailer.IndexOfAnyExcept(trailer[0]) < 0) Trailer = "UniformOther";
        else Trailer = "Unknown";
    }
}
