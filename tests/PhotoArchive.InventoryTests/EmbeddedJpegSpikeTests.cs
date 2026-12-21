using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using PhotoArchive.Infrastructure.Metadata;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class EmbeddedJpegSpikeTests
{
    // Test-only qualification. No embedded mutation adapter is exposed to the desktop.
    [Fact]
    public async Task Opt_in_exiftool_staged_JPEG_XMP_spike_measures_encoded_and_untouched_evidence()
    {
        if (Environment.GetEnvironmentVariable("PHOTOARCHIVE_EMBED_SPIKE") != "1") return;
        var executable = Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL")!; Assert.True(File.Exists(executable));
        using var fixture = new Fixture(); var original = Path.Combine(fixture.Archive, "original.jpg"); var stage = Path.Combine(fixture.Base, "temporary.jpg");
        var bytes = MetadataFixtures.RichJpeg(); File.WriteAllBytes(original, bytes); File.Copy(original, stage);
        var before = Inspect(bytes); using var provider = new ExifToolProvider(executable, persistent: false);
        var beforeTags = await provider.ReadAsync(stage, default); Assert.False(beforeTags.Failed);
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var arg in new[] { "-overwrite_original", "-XMP-dc:Title-x-default=Reviewed staged fixture", "-XMP-dc:Description-x-default=Reviewed staged description", stage }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!; using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token); var stderr = process.StandardError.ReadToEndAsync(timeout.Token); await process.WaitForExitAsync(timeout.Token); await Task.WhenAll(stdout, stderr); }
        catch (OperationCanceledException) { if (!process.HasExited) process.Kill(entireProcessTree: true); throw; }
        Assert.Equal(0, process.ExitCode);
        var after = Inspect(File.ReadAllBytes(stage)); var afterTags = await provider.ReadAsync(stage, default); Assert.False(afterTags.Failed);
        XNamespace dc = "http://purl.org/dc/elements/1.1/"; XNamespace rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
        var expected = after.Xmp.Descendants(dc + "title").Elements(rdf + "Alt").Elements(rdf + "li").Any(e => e.Value == "Reviewed staged fixture");
        var unchanged = before.Xmp.Descendants(rdf + "Description").Single().Elements().Where(e => e.Name != dc + "title" && e.Name != dc + "description")
            .Select(e => new { Field = e.Name.LocalName, Preserved = after.Xmp.Descendants(e.Name).Any(x => XNode.DeepEquals(e, x)) }).ToArray();
        var regionBefore = before.Xmp.Descendants().Single(e => e.Name.LocalName == "Regions"); var regionAfter = after.Xmp.Descendants(regionBefore.Name).Single();
        Assert.False(XNode.DeepEquals(regionBefore, regionAfter)); Assert.True(XNode.DeepEquals(NormalizeResource(regionBefore), NormalizeResource(regionAfter)));
        var altered = new XElement(regionAfter); altered.Descendants().Single(e => e.Name.LocalName == "x").Value = "0.75";
        Assert.False(XNode.DeepEquals(NormalizeResource(regionBefore), NormalizeResource(altered)));
        var french = before.Xmp.Descendants(dc + "description").Elements(rdf + "Alt").Elements(rdf + "li").Single(e => (string?)e.Attribute(XNamespace.Xml + "lang") == "fr").Value;
        var multilingual = after.Xmp.Descendants(dc + "description").Elements(rdf + "Alt").Elements(rdf + "li").Any(e => (string?)e.Attribute(XNamespace.Xml + "lang") == "fr" && e.Value == french);
        var encodedPreserved = before.Scan.SequenceEqual(after.Scan); var nonXmpPreserved = before.OtherSegments.SequenceEqual(after.OtherSegments);
        Assert.Equal(bytes, File.ReadAllBytes(original)); Assert.True(expected); Assert.True(encodedPreserved);
        var report = new { OriginalPreserved = true, EncodedScanPreserved = encodedPreserved, NonXmpSegmentsByteEqual = nonXmpPreserved, MultilingualAlternativePreserved = multilingual, OtherXmpProperties = unchanged,
            RegionEquivalentInBoundedResourceProfile = true, RegionBefore = regionBefore.ToString(), RegionAfter = regionAfter.ToString(), BeforeTags = beforeTags.Tags.Count, AfterTags = afterTags.Tags.Count, QualifiedForOriginalReplacement = false };
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(Fixture.FixtureRoot)!, "completion", "embedded-jpeg-spike.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    // RDF/XML property attributes on an empty resource and explicit literal children
    // can express the same blank node. Preserve list ordering and all other qualifiers.
    private static XElement NormalizeResource(XElement element)
    {
        XNamespace rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
        XNamespace area = "http://ns.adobe.com/xmp/sType/Area#";
        var result = new XElement(element.Name, element.Attributes().Where(a => !a.IsNamespaceDeclaration));
        if (!element.HasElements && element.Attributes().Any(a => a.Name.Namespace == area) &&
            element.Attributes().Where(a => !a.IsNamespaceDeclaration).All(a => a.Name.Namespace == area) && element.Value.Length == 0)
        {
            result.RemoveAttributes();
            result.Add(new XAttribute(rdf + "parseType", "Resource"));
            result.Add(element.Attributes().Where(a => a.Name.Namespace == area).OrderBy(a => a.Name.ToString(), StringComparer.Ordinal).Select(a => new XElement(a.Name, a.Value)));
        }
        else if ((string?)element.Attribute(rdf + "parseType") == "Resource")
            result.Add(element.Elements().OrderBy(e => e.Name.ToString(), StringComparer.Ordinal).Select(NormalizeResource));
        else if (element.HasElements)
            result.Add(element.Elements().Select(NormalizeResource));
        else result.Value = element.Value;
        return result;
    }

    [Fact]
    public void Disposable_single_packet_replacement_preserves_untouched_structures_and_restores_verified_backup()
    {
        using var fixture = new Fixture();
        var original = Path.Combine(fixture.Archive, "fixture.jpg");
        var stage = Path.Combine(fixture.Base, "stage.jpg");
        var backup = Path.Combine(fixture.Base, "backup.jpg");
        var prior = Path.Combine(fixture.Base, "prior.jpg");
        var bytes = MetadataFixtures.RichJpeg();
        File.WriteAllBytes(original, bytes);
        File.Copy(original, backup);
        Assert.Equal(bytes, File.ReadAllBytes(backup));
        var before = Inspect(bytes);
        var edited = new XDocument(before.Xmp);
        XNamespace dc = "http://purl.org/dc/elements/1.1/";
        XNamespace rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
        edited.Descendants(dc + "title").Elements(rdf + "Alt").Elements(rdf + "li").Single().Value = "Reviewed staged fixture";
        var prefix = Encoding.ASCII.GetBytes("http://ns.adobe.com/xap/1.0/\0");
        var start = bytes.AsSpan().IndexOf(prefix) - 4;
        Assert.True(start > 0);
        var previousLength = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(start + 2, 2));
        var payload = Encoding.UTF8.GetBytes(edited.ToString(SaveOptions.DisableFormatting));
        var segmentLength = checked((ushort)(prefix.Length + payload.Length + 2));
        byte[] replaced = [.. bytes[..start], 0xff, 0xe1, (byte)(segmentLength >> 8), (byte)segmentLength,
            .. prefix, .. payload, .. bytes[(start + 2 + previousLength)..]];
        using (var stream = new FileStream(stage, FileMode.CreateNew, FileAccess.Write))
        {
            stream.Write(replaced); stream.Flush(flushToDisk: true);
        }
        var after = Inspect(File.ReadAllBytes(stage));
        Assert.Equal(before.Scan, after.Scan); Assert.Equal(before.OtherSegments, after.OtherSegments);
        foreach (var property in before.Xmp.Descendants(rdf + "Description").Single().Elements().Where(e => e.Name != dc + "title"))
            Assert.True(XNode.DeepEquals(property, after.Xmp.Descendants(property.Name).Single()), property.Name.ToString());
        Assert.Equal(bytes, File.ReadAllBytes(original));
        File.Replace(stage, original, prior);
        Assert.Equal(replaced, File.ReadAllBytes(original)); Assert.Equal(bytes, File.ReadAllBytes(prior)); Assert.Equal(bytes, File.ReadAllBytes(backup));
        File.Replace(prior, original, stage);
        Assert.Equal(bytes, File.ReadAllBytes(original)); Assert.Equal(replaced, File.ReadAllBytes(stage)); Assert.Equal(bytes, File.ReadAllBytes(backup));
    }
    private static (byte[] Scan, byte[] OtherSegments, XDocument Xmp) Inspect(byte[] jpeg)
    {
        Assert.Equal(new byte[] { 0xff, 0xd8 }, jpeg[..2]);
        using var other = new MemoryStream(); other.Write(jpeg, 0, 2); XDocument? xmp = null;
        var prefix = Encoding.ASCII.GetBytes("http://ns.adobe.com/xap/1.0/\0");
        var pos = 2;
        while (pos + 4 < jpeg.Length)
        {
            Assert.Equal(0xff, jpeg[pos]); var marker = jpeg[pos + 1];
            if (marker == 0xda) return (jpeg[pos..], other.ToArray(), xmp ?? throw new InvalidDataException("Missing XMP segment."));
            var size = BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(pos+2,2)); Assert.InRange(size,2,jpeg.Length-pos-2);
            var contents = jpeg.AsSpan(pos+4,size-2);
            if (marker == 0xe1 && contents.StartsWith(prefix)) xmp = XDocument.Parse(Encoding.UTF8.GetString(contents[prefix.Length..]).TrimEnd('\0',' '));
            else other.Write(jpeg, pos, size+2);
            pos += size+2;
        }
        throw new InvalidDataException("No JPEG scan found.");
    }
}
