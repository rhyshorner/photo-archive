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
        var french = before.Xmp.Descendants(dc + "description").Elements(rdf + "Alt").Elements(rdf + "li").Single(e => (string?)e.Attribute(XNamespace.Xml + "lang") == "fr").Value;
        var multilingual = after.Xmp.Descendants(dc + "description").Elements(rdf + "Alt").Elements(rdf + "li").Any(e => (string?)e.Attribute(XNamespace.Xml + "lang") == "fr" && e.Value == french);
        var encodedPreserved = before.Scan.SequenceEqual(after.Scan); var nonXmpPreserved = before.OtherSegments.SequenceEqual(after.OtherSegments);
        Assert.Equal(bytes, File.ReadAllBytes(original)); Assert.True(expected); Assert.True(encodedPreserved);
        var report = new { OriginalPreserved = true, EncodedScanPreserved = encodedPreserved, NonXmpSegmentsByteEqual = nonXmpPreserved, MultilingualAlternativePreserved = multilingual, OtherXmpProperties = unchanged,
            BeforeTags = beforeTags.Tags.Count, AfterTags = afterTags.Tags.Count, QualifiedForOriginalReplacement = false };
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(Fixture.FixtureRoot)!, "completion", "embedded-jpeg-spike.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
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
