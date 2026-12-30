using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Management;

namespace PhotoArchive.Infrastructure.Metadata;

/// <summary>Bounded JPEG XMP transformation; original-file writes retain the standard packet extent.</summary>
internal static class JpegEmbeddedXmp
{
    private const int MaximumJpegBytes = 128 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XName ExtendedLink = XName.Get("HasExtendedXMP", "http://ns.adobe.com/xmp/note/");
    private static ReadOnlySpan<byte> StandardPrefix => "http://ns.adobe.com/xap/1.0/\0"u8;
    private static ReadOnlySpan<byte> ExtendedPrefix => "http://ns.adobe.com/xmp/extension/\0"u8;
    private sealed record Chunk(string Digest, int Total, int Offset, int Start, int Length);
    private sealed record Packet(int Start, int Length, XDocument Document, XElement Description, IReadOnlySet<XName> ExtendedFields, string? ExtendedDigest, bool ResizeEligible);

    public static byte[] ReadSource(Stream source, CancellationToken token)
    {
        if (!source.CanSeek || source.Length is < 4 or > MaximumJpegBytes) throw Refuse("JPEG exceeds the bounded embedded publication profile.");
        source.Position = 0;
        var bytes = new byte[checked((int)source.Length)];
        var offset = 0;
        while (offset < bytes.Length)
        {
            token.ThrowIfCancellationRequested();
            var count = Math.Min(128 * 1024, bytes.Length - offset);
            source.ReadExactly(bytes.AsSpan(offset, count)); offset += count;
        }
        return bytes;
    }

    public static string Preview(byte[] source, ReviewedDescription reviewed, IReadOnlyList<string> people, IReadOnlyList<string> events,
        IReadOnlyList<string> keywords, CancellationToken token, PortableFields replacements = PortableFields.None, bool allowResize = false,
        Action<Stream>? inspectExisting = null)
    {
        var packet = Inspect(source, token);
        var proposed = Description(Parse(PortableSidecar.Create(reviewed, people, events, keywords)));
        var fields = proposed.Elements().Select(e => e.Name).ToHashSet();
        if (fields.Overlaps(packet.ExtendedFields)) throw Refuse("A reviewed field is stored in Extended XMP. Use a sidecar until editing that packet is qualified.");
        using var existing = new MemoryStream(Utf8.GetBytes(packet.Document.ToString(SaveOptions.DisableFormatting)));
        inspectExisting?.Invoke(existing);
        existing.Position = 0;
        var merged = PortableSidecar.Merge(existing, reviewed, people, events, keywords, replacements);
        var result = Parse(merged);
        var before = new XDocument(packet.Document); var after = new XDocument(result);
        Description(before).Elements().Where(e => fields.Contains(e.Name)).Remove();
        Description(after).Elements().Where(e => fields.Contains(e.Name)).Remove();
        Description(before).Attributes().Where(a => fields.Contains(a.Name)).Remove();
        Description(after).Attributes().Where(a => fields.Contains(a.Name)).Remove();
        // Removing newly added properties leaves whitespace unchanged; the original
        // graph, unknown structures, namespace context and packet instructions must survive.
        if (!XNode.DeepEquals(before, after)) throw Refuse("Untouched XMP structure changed during the merge.");
        foreach (var old in packet.Description.Elements().Where(e => fields.Contains(e.Name)))
        {
            var replacement = Description(result).Elements(old.Name).Single();
            VerifyPreservedMembers(old, replacement);
        }
        _ = OutputLength(packet, merged, allowResize);
        return merged;
    }

    public static byte[] Apply(byte[] source, string proposed, CancellationToken token, bool allowResize = false)
    {
        var before = Inspect(source, token); var after = Parse(proposed); var target = Description(after);
        if (Link(target) != before.ExtendedDigest || Fields(target).Overlaps(before.ExtendedFields))
            throw Refuse("Standard and Extended XMP associations changed.");
        var length = OutputLength(before, proposed, allowResize);
        var padded = Pad(proposed, length);
        var output = new byte[checked(source.Length + length - before.Length)];
        if (output.Length > MaximumJpegBytes) throw Refuse("Resized JPEG exceeds the bounded publication profile.");
        source.AsSpan(0, before.Start).CopyTo(output);
        padded.CopyTo(output, before.Start);
        // A larger standard APP1 is allowed only for a JPEG without opaque, potentially offset-bearing segments.
        source.AsSpan(before.Start + before.Length).CopyTo(output.AsSpan(before.Start + length));
        if (length != before.Length)
            BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(before.Start - StandardPrefix.Length - 2, 2), checked((ushort)(length + StandardPrefix.Length + 2)));
        var verified = Inspect(output, token);
        if (!XNode.DeepEquals(after, verified.Document)) throw Refuse("Rewritten XMP did not round-trip.");
        return output;
    }

    private static int OutputLength(Packet packet, string proposed, bool allowResize)
    {
        var length = Utf8.GetByteCount(proposed);
        if (length <= packet.Length) return packet.Length;
        if (!allowResize) throw Refuse("Reviewed XMP does not fit the original packet. Preview an embedded JPEG copy or compatible sidecar.");
        if (!packet.ResizeEligible || length > ushort.MaxValue - StandardPrefix.Length - 2)
            throw Refuse("JPEG packet growth requires a bounded standard APP1 and a JPEG without opaque application segments. Use compatible sidecar publication.");
        return length;
    }

    private static void VerifyPreservedMembers(XElement old, XElement replacement)
    {
        if (!old.Attributes().Select(a => (a.Name, a.Value)).SequenceEqual(replacement.Attributes().Select(a => (a.Name, a.Value))))
            throw Refuse("A reviewed XMP property has unsupported qualifiers.");
        if (old.Element(Rdf + "Alt") is { } alternatives)
        {
            var next = replacement.Element(Rdf + "Alt")!;
            foreach (var item in alternatives.Elements())
            {
                var lang = (string?)item.Attribute(XNamespace.Xml + "lang");
                var retained = next.Elements().SingleOrDefault(e => string.Equals((string?)e.Attribute(XNamespace.Xml + "lang"), lang, StringComparison.OrdinalIgnoreCase));
                if (retained is null || (lang?.Equals("x-default", StringComparison.OrdinalIgnoreCase) == true
                    ? !item.Attributes().Select(a => (a.Name, a.Value)).SequenceEqual(retained.Attributes().Select(a => (a.Name, a.Value)))
                    : !XNode.DeepEquals(item, retained)))
                    throw Refuse("A language alternative or qualifier changed.");
            }
        }
        else if (old.Element(Rdf + "Bag") is { } bag)
        {
            var next = replacement.Element(Rdf + "Bag")!;
            if (!bag.Elements().Zip(next.Elements()).All(p => XNode.DeepEquals(p.First, p.Second)) || next.Elements().Count() < bag.Elements().Count())
                throw Refuse("An existing XMP list member changed.");
        }
    }

    private static Packet Inspect(byte[] bytes, CancellationToken token)
    {
        if (bytes.Length is < 4 or > MaximumJpegBytes || bytes[0] != 0xff || bytes[1] != 0xd8) throw Refuse("Invalid or oversized JPEG.");
        var chunks = new List<Chunk>();
        var start = -1; var length = 0; var index = 2; var scan = false; var sawScan = false; var ended = false; var resizeEligible = true;
        while (index < bytes.Length)
        {
            token.ThrowIfCancellationRequested();
            if (scan)
            {
                var next = bytes.AsSpan(index).IndexOf((byte)0xff);
                if (next < 0) break;
                index += next;
            }
            if (bytes[index++] != 0xff) throw Refuse("Unexpected JPEG marker.");
            while (index < bytes.Length && bytes[index] == 0xff) index++;
            if (index >= bytes.Length) break;
            var marker = bytes[index++];
            if (scan && (marker == 0 || marker is >= 0xd0 and <= 0xd7)) continue;
            scan = false;
            if (marker == 0xd9) { ended = true; break; }
            if (marker is 0 or 1 or 0xd8 or >= 0xd0 and <= 0xd7 || index + 2 > bytes.Length)
                throw Refuse("Unsupported JPEG marker sequence.");
            var size = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(index, 2));
            if (size < 2 || size > bytes.Length - index) throw Refuse("Truncated JPEG marker segment.");
            var payload = bytes.AsSpan(index + 2, size - 2);
            if (marker == 0xe1 && payload.StartsWith(StandardPrefix))
            {
                if (start >= 0 || sawScan) throw Refuse("Multiple or post-scan standard XMP packets are unsupported.");
                start = index + 2 + StandardPrefix.Length; length = payload.Length - StandardPrefix.Length;
            }
            else if (marker == 0xe1 && payload.StartsWith(ExtendedPrefix))
            {
                if (sawScan || chunks.Count >= 64 || payload.Length <= ExtendedPrefix.Length + 40)
                    throw Refuse("Unsupported Extended XMP segment.");
                var header = payload[ExtendedPrefix.Length..];
                var digest = Encoding.ASCII.GetString(header[..32]);
                var total = BinaryPrimitives.ReadUInt32BigEndian(header[32..36]);
                var offset = BinaryPrimitives.ReadUInt32BigEndian(header[36..40]);
                var contentLength = header.Length - 40;
                if (!ValidDigest(digest) || total is 0 or > XmpReader.InputLimit || offset > total || contentLength > total - offset)
                    throw Refuse("Invalid Extended XMP chunk header.");
                chunks.Add(new(digest, (int)total, (int)offset, index + 2 + ExtendedPrefix.Length + 40, contentLength));
            }
            else if (marker is >= 0xe0 and <= 0xef)
            {
                // Only an ordinary JFIF header and explicitly identified XMP segments have qualified relocation semantics.
                // Other APP payloads may carry file-relative offsets or vendor-specific references.
                if (sawScan || marker != 0xe0 || payload.Length != 14 || !payload.StartsWith("JFIF\0"u8) || payload[12] != 0 || payload[13] != 0)
                    resizeEligible = false;
            }
            else if (marker is not (0xc0 or 0xc1 or 0xc2 or 0xc4 or 0xda or 0xdb or 0xdd)) resizeEligible = false;
            if (marker == 0xda) scan = sawScan = true;
            index += size;
        }
        if (!ended || !sawScan || index != bytes.Length || start < 0 || length == 0)
            throw Refuse("The JPEG needs one existing standard XMP packet, complete scans and no trailing data.");
        var document = Parse(Decode(bytes.AsSpan(start, length))); var description = Description(document);
        var linked = Link(description);
        var extendedFields = new HashSet<XName>();
        if (chunks.Count != 0 || linked is not null)
        {
            if (linked is null || !ValidDigest(linked) || chunks.Count == 0) throw Refuse("Unresolved Extended XMP association.");
            var data = new byte[chunks[0].Total]; var position = 0;
            foreach (var chunk in chunks.OrderBy(c => c.Offset))
            {
                if (chunk.Total != data.Length || chunk.Digest != linked || chunk.Offset != position) throw Refuse("Extended XMP chunks overlap, conflict or are incomplete.");
                bytes.AsSpan(chunk.Start, chunk.Length).CopyTo(data.AsSpan(position)); position += chunk.Length;
            }
            // MD5 is the Adobe-defined packet identifier, not the operation content fence.
            if (position != data.Length || Convert.ToHexString(MD5.HashData(data)) != linked) throw Refuse("Extended XMP digest verification failed.");
            var extended = Description(Parse(Decode(data)));
            extendedFields = Fields(extended);
            if (extendedFields.Contains(ExtendedLink) || extendedFields.Overlaps(Fields(description)))
                throw Refuse("Standard and Extended XMP properties conflict.");
        }
        return new(start, length, document, description, extendedFields, linked, resizeEligible);
    }

    private static string Decode(ReadOnlySpan<byte> bytes)
    {
        try { return Utf8.GetString(bytes); }
        catch (DecoderFallbackException) { throw Refuse("JPEG XMP must be UTF-8."); }
    }

    private static XDocument Parse(string xml)
    {
        try
        {
            using var input = new StringReader(xml.TrimStart('\uFEFF'));
            using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = XmpReader.InputLimit, MaxCharactersFromEntities = 0 });
            var document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            if (document.DescendantNodes().OfType<XElement>().Any(e => e.Ancestors().Take(24).Count() == 24))
                throw Refuse("XMP nesting exceeds the qualified profile.");
            if (document.Nodes().OfType<XProcessingInstruction>().Any(p => p.Target == "xpacket" && p.Data.Contains("end", StringComparison.Ordinal) &&
                !System.Text.RegularExpressions.Regex.IsMatch(p.Data, @"^\s*end\s*=\s*(['""])w\1\s*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)))
                throw Refuse("The XMP packet is marked read-only.");
            // Whitespace outside the root is packet padding rather than RDF content.
            document.Nodes().OfType<XText>().Where(t => string.IsNullOrWhiteSpace(t.Value)).Remove();
            return document;
        }
        catch (XmlException) { throw Refuse("Malformed or unsafe JPEG XMP."); }
        catch (DecoderFallbackException) { throw Refuse("JPEG XMP must be UTF-8."); }
    }

    private static XElement Description(XDocument document)
    {
        var graphs = document.Descendants(Rdf + "RDF").ToArray();
        if (graphs.Length != 1 || graphs[0].Elements().Count() != 1 || graphs[0].Elements().Single().Name != Rdf + "Description")
            throw Refuse("XMP needs a single default RDF subject.");
        var description = graphs[0].Elements().Single();
        if (description.Attribute(Rdf + "about") is { Value.Length: > 0 })
            throw Refuse("Non-default XMP subjects are unsupported.");
        _ = Fields(description);
        return description;
    }

    private static HashSet<XName> Fields(XElement description)
    {
        var names = description.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.Namespace != Rdf && a.Name.Namespace != XNamespace.Xml)
            .Select(a => a.Name).Concat(description.Elements().Select(e => e.Name)).ToArray();
        var result = names.ToHashSet();
        if (result.Count != names.Length) throw Refuse("Duplicate top-level XMP property.");
        return result;
    }

    private static string? Link(XElement description)
    {
        var attribute = description.Attribute(ExtendedLink);
        var element = description.Element(ExtendedLink);
        if (element is not null && (element.HasElements || element.Attributes().Any(a => !a.IsNamespaceDeclaration)))
            throw Refuse("Unsupported Extended XMP link encoding.");
        return attribute?.Value ?? element?.Value;
    }

    private static bool ValidDigest(string value) => value.Length == 32 && value.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');

    private static byte[] Pad(string proposed, int length)
    {
        var document = Parse(proposed);
        var encoded = Utf8.GetBytes(proposed);
        if (encoded.Length > length) throw Refuse("Reviewed XMP does not fit the existing standard packet. Use sidecar publication.");
        var packetEnd = document.Nodes().OfType<XProcessingInstruction>().LastOrDefault(p => p.Target == "xpacket" && p.Data.Contains("end=", StringComparison.Ordinal));
        if (packetEnd is null) return [.. encoded, .. Enumerable.Repeat((byte)' ', length - encoded.Length)];
        var end = proposed.LastIndexOf(packetEnd.ToString(), StringComparison.Ordinal);
        if (end < 0) throw Refuse("Unrecognised XMP packet end.");
        var before = Utf8.GetBytes(proposed[..end]); var after = Utf8.GetBytes(proposed[end..]);
        return [.. before, .. Enumerable.Repeat((byte)' ', length - encoded.Length), .. after];
    }

    private static InventoryPolicyException Refuse(string message) => new(message) { SuggestSidecarPreview = true };
}
