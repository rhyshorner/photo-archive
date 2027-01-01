using System.Buffers.Binary;
using System.Text.Json;

namespace PhotoArchive.Infrastructure.VisualIdentity;

// SEF offsets run backwards from SEFH. Only a fully accounted trailer can
// qualify the preceding JPEG for read-only preparation.
internal static class SamsungSef
{
    private const int Motion = 0x0a30;

    internal static bool Validate(ReadOnlySpan<byte> trailer, int declaredLength, int padding,
        CancellationToken cancellation, out int videoStart, out int videoLength)
    {
        videoStart = videoLength = 0;
        if (trailer.Length < 32 || !trailer.EndsWith("SEFT"u8)) return false;
        var size = Read(trailer[^8..]);
        if (size < 24 || size > trailer.Length - 8) return false;
        var end = trailer.Length - size - 8;
        var directory = trailer[end..];
        if (!directory.StartsWith("SEFH"u8)) return false;
        var version = Read(directory[4..]);
        var count = Read(directory[8..]);
        if (count is < 1 or > 8 || size != 12 + 12 * count ||
            version is not (101 or 107) || version == 101 && count != 1) return false;

        var names = new HashSet<string>(StringComparer.Ordinal);
        var motionLayout = count == 5;
        var next = 0;
        for (var i = 0; i < count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var entry = directory[(12 + 12 * i)..];
            var distance = Read(entry[4..]);
            var length = Read(entry[8..]);
            if (distance != end - next || length < 10 || length > distance) return false;
            var block = trailer.Slice(next, length);
            var nameLength = Read(block[4..]);
            if (!block[..4].SequenceEqual(entry[..4]) || nameLength < 1 || nameLength > length - 9 ||
                entry[0] != 0 || entry[1] != 0) return false;
            var type = BinaryPrimitives.ReadUInt16LittleEndian(entry[2..]);
            var name = block.Slice(8, nameLength);
            var data = block[(8 + nameLength)..];
            next += length;

            if (type == Motion)
            {
                if (i != count - 1 || !name.SequenceEqual("MotionPhoto_Data"u8)) return false;
                videoStart = next - data.Length;
                videoLength = data.Length;
                if (version == 101)
                {
                    if (declaredLength != 0) return false;
                }
                // The five-entry variant declares 59 bytes of primary padding and
                // counts the directory and footer in the length from the MP4 start.
                else if (!motionLayout || videoStart != 161 || padding != 59 ||
                    declaredLength != trailer.Length - videoStart)
                    return false;
                if (!SkiaImageDecoder.MotionVideo(data, cancellation)) return false;
            }
            else
            {
                if (version != 107 || !Metadata(type, name, data, names)) return false;
                motionLayout &= (i, type) is (0, 0x0a01) or (1, 0x0aa1) or (2, 0x0910) or (3, 0x0c61);
            }
        }
        return next == end && (declaredLength == 0 || videoLength != 0);
    }

    private static bool Metadata(int type, ReadOnlySpan<byte> name, ReadOnlySpan<byte> data, HashSet<string> names)
    {
        // The observed fields are bounded printable text. Binary images, depth
        // maps, unknown blocks and duplicate names are outside this profile.
        if (name.Length > 32 || data.Length > 1024 || data.IndexOfAnyExceptInRange((byte)32, (byte)126) >= 0 ||
            !names.Add(System.Text.Encoding.ASCII.GetString(name))) return false;
        if (type == 0x0ba1)
        {
            // Two distinct fields share this type. Track the name separately.
            if (name.SequenceEqual("Original_Path_Hash_Key"u8))
                return data.Length == 72 && data[64] == '/' &&
                    data[..64].IndexOfAnyExcept("0123456789abcdefABCDEF"u8) < 0 && Digits(data[65..]);
            return name.SequenceEqual("PhotoEditor_Re_Edit_Data"u8) && JsonObject(data);
        }
        return type switch
        {
            0x0a01 => name.SequenceEqual("Image_UTC_Data"u8) && data.Length == 13 && Digits(data),
            0x0aa1 => name.SequenceEqual("MCC_Data"u8) && data.Length == 3 && Digits(data),
            0x0c61 => name.SequenceEqual("Camera_Capture_Mode_Info"u8) && data.Length == 1 && Digits(data),
            0x0d01 or 0x0d21 => name.SequenceEqual("Camera_Scene_Info"u8) && data.Length <= 5 && Digits(data),
            0x0910 => name.SequenceEqual("Front_Cam_Selfie_Info"u8) && data.Length == 21 && Identifier(data),
            0x0ce1 => name.SequenceEqual("Gallery_DC_Data"u8) && data.Length is 50 or 52 &&
                data.IndexOfAnyExcept("0123456789,;."u8) < 0,
            0x09e0 => name.SequenceEqual("Burst_Shot_Info"u8) && data.Length == 10 && Digits(data),
            0x09e1 => name.SequenceEqual("BurstShot_Best_Photo_Info"u8) && data.Length == 18 && Identifier(data),
            0x0bf0 => name.SequenceEqual("Remaster_Info"u8) && data.Length == 37 &&
                data[^1] == ' ' && Identifier(data[..^1]),
            _ => false
        };
    }

    private static bool Digits(ReadOnlySpan<byte> data) => data.IndexOfAnyExceptInRange((byte)'0', (byte)'9') < 0;

    private static bool Identifier(ReadOnlySpan<byte> data) =>
        data.IndexOfAnyExcept("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_;"u8) < 0;

    private static bool JsonObject(ReadOnlySpan<byte> data)
    {
        try
        {
            using var document = JsonDocument.Parse(data.ToArray(), new JsonDocumentOptions { MaxDepth = 8 });
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException) { return false; }
    }

    private static int Read(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadInt32LittleEndian(data);
}
