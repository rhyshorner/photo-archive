using System.Text;
using System.Text.Json;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.Metadata;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class ExifToolFactAttribute : FactAttribute
{
    public ExifToolFactAttribute()
    {
        if (!File.Exists(Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL")))
        {
            Skip = "Set PHOTOARCHIVE_EXIFTOOL to run the Windows provider integration.";
        }
    }
}

public sealed class MetadataTests
{
    [Theory]
    [InlineData("0.0303030303", "1/33 s")]
    [InlineData("0.000125", "1/8000 s")]
    [InlineData("0.3", "0.3 s")]
    [InlineData("2.5", "2.5 s")]
    [InlineData("0", null)]
    [InlineData("-1", null)]
    [InlineData("null", null)]
    [InlineData("1e999", null)]
    public void Shutter_speed_preserves_non_reciprocal_exposures(string raw, string? expected)
    {
        using var document = System.Text.Json.JsonDocument.Parse(raw);
        Assert.Equal(expected, MetadataDisplay.Exposure(document.RootElement));
        Assert.Equal(raw, document.RootElement.GetRawText());
    }

    [ExifToolFact]
    public async Task Synthetic_webp_heic_and_dng_are_identified_by_the_application_provider()
    {
        using var fixture = new Fixture();
        using var provider = new ExifToolProvider(Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL"));
        var inputs = new[]
        {
            ("fixture.webp", "WEBP", MetadataFixtures.WebP()), ("fixture.heic", "HEIC", MetadataFixtures.Heic()),
            ("fixture.heif", "HEIC", MetadataFixtures.Heic()), ("fixture.dng", "DNG", MetadataFixtures.Dng())
        };
        foreach (var (name, type, bytes) in inputs)
        {
            var path = Path.Combine(fixture.Archive, name);
            File.WriteAllBytes(path, bytes);
            var result = await provider.ReadAsync(path, default);
            Assert.False(result.Failed, result.Issue);
            Assert.Contains(result.Tags, tag => tag.Tag == "FileType" && tag.Raw.GetString() == type);
            Assert.Contains(result.Tags, tag => tag.Tag == "ImageWidth");
            Assert.Contains(result.Tags, tag => tag.Tag == "ImageHeight");
        }
    }

    [ExifToolFact]
    public async Task ExifTool_extracts_embedded_metadata_and_companions_without_changing_fixtures()
    {
        using var fixture = new Fixture();
        var exif = Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL")!;
        using var provider = new ExifToolProvider(exif);
        using var single = new ExifToolProvider(exif, persistent: false);
        File.WriteAllBytes(Path.Combine(fixture.Archive, "- Château's & =.jpg"), MetadataFixtures.RichJpeg());
        File.WriteAllBytes(Path.Combine(fixture.Archive, "plain.jpg"), MetadataFixtures.PlainJpeg);
        File.WriteAllBytes(Path.Combine(fixture.Archive, "identified.jpg"), MetadataFixtures.Png());
        File.WriteAllBytes(Path.Combine(fixture.Archive, "metadata.tif"), MetadataFixtures.Tiff(gps: true, offset: false));
        File.WriteAllBytes(Path.Combine(fixture.Archive, "invalid-gps.jpg"), MetadataFixtures.RichJpeg(badGps: true));
        fixture.Put("broken.jpeg", "corrupt image fixture");
        fixture.Put("- Château's & =.jpg.xmp", MetadataFixtures.Xmp.Replace("Embedded description", "Sidecar description",
            StringComparison.Ordinal));
        fixture.Put("plain.xmp", "<!DOCTYPE x [<!ENTITY e SYSTEM 'file:///placeholder'>]><x>&e;</x>");
        var before = DiscoveryTests.Snapshot(fixture.Archive);
        var windows = new WindowsArchiveFileSystem();
        var source = fixture.Service(windows).Register(fixture.Archive, "Synthetic metadata");
        fixture.Store.Enqueue(source.Id);
        await fixture.Worker(windows).RunNextAsync();
        var id = fixture.Store.EnqueueMetadata(source.Id, false);
        Assert.Equal(id, fixture.Store.EnqueueMetadata(source.Id, false));
        Assert.Throws<InventoryPolicyException>(() => fixture.Store.EnqueueMetadata(source.Id, true));
        var work = new MetadataWorker(fixture.Store, fixture.Store, windows, new WindowsMetadataFiles(windows), provider, fixture.Clock);
        var worker = new ScanWorker(fixture.Store, windows, fixture.Clock, metadata: work);
        Assert.True(await worker.RunNextAsync());
        var job = fixture.Store.Job(id);
        Assert.True(job.State == JobState.Completed, $"{job.State}: {job.LastError}");
        var items = fixture.Store.GetInventory(new InventoryFilter()).Items.ToDictionary(item => item.FileName);
        var rich = fixture.Store.ReadMetadata(items["- Château's & =.jpg"].Id)!;
        Assert.Equal("JPEG", rich.DetectedFormat);
        Assert.Equal("Fixture Mk II", rich.Projection.Camera);
        Assert.Contains(rich.Evidence, item => item.Tag.Container == "iptc-iim" && item.Tag.Tag == "Headline");
        Assert.Contains(rich.Evidence, item => item.Origin == "sidecar" && item.Tag.Namespace == "https://example.invalid/ns/");
        Assert.Contains(rich.Assertions, item => item.Field == "person" && item.Value.GetString() == "Fictional Name");
        Assert.Contains(rich.Assertions, item => item.Field == "region" &&
            Math.Abs(item.Value.GetProperty("x").GetDouble() - .35) < .0001);
        Assert.Contains(rich.Assertions, item => item.Field == "rights");
        Assert.Contains(rich.Assertions, item => item.Field == "description" && item.Language == "fr");
        Assert.Contains(rich.Conflicts, item => item.StartsWith("description", StringComparison.Ordinal));
        Assert.Equal(CompanionBinding.FullName, Assert.Single(rich.Companions).Binding);
        Assert.Contains(rich.Assertions, item => item.Field == "gps" && item.Value.GetProperty("latitude").GetDouble() < 0);
        var capture = Assert.Single(rich.Assertions, item => item.Field == "date" && item.Qualifier == "capture");
        Assert.Equal("2024-06-01T14:23:10.123", capture.Value.GetProperty("local").GetString());
        Assert.Equal("+10:00", capture.Value.GetProperty("offset").GetString());
        Assert.Equal("PNG", items["identified.jpg"].Metadata?.Format);
        Assert.Equal("JPEG", items["identified.jpg"].Format);
        Assert.Equal(MetadataStatus.Failed, items["broken.jpeg"].MetadataState);
        Assert.Equal(MetadataStatus.Partial, items["plain.jpg"].MetadataState);
        Assert.False(items["invalid-gps.jpg"].Metadata?.HasGps);
        Assert.True(items["metadata.tif"].Metadata?.HasGps);
        Assert.Equal(2, fixture.Store.GetInventory(new InventoryFilter(Metadata: new MetadataFilter(Gps: true))).Items.Count);
        Assert.Contains((await single.ReadAsync(Path.Combine(fixture.Archive, "- Château's & =.jpg"), default)).Tags,
            tag => tag.Tag == "Model" && tag.Raw.GetString() == "Fixture Mk II");

        var again = fixture.Store.EnqueueMetadata(source.Id, false);
        await worker.RunNextAsync();
        Assert.Equal(5, fixture.Store.Job(again).Skipped);
        Assert.Equal(before, DiscoveryTests.Snapshot(fixture.Archive));
    }

    [Fact]
    public async Task Real_sidecar_discovery_handles_collisions_full_name_and_independent_edits()
    {
        using var fixture = new Fixture();
        fixture.Put("album/ambiguous.jpg");
        fixture.Put("album/ambiguous.png");
        fixture.Put("album/ambiguous.xmp", MetadataFixtures.Xmp);
        fixture.Put("album/unique.jpg");
        fixture.Put("album/unique.XMP", MetadataFixtures.Xmp);
        var windows = new WindowsArchiveFileSystem();
        var source = fixture.Service(windows).Register(fixture.Archive, "Archive");
        fixture.Store.Enqueue(source.Id);
        await fixture.Worker(windows).RunNextAsync();
        var provider = new ProviderDouble();
        var work = new MetadataWorker(fixture.Store, fixture.Store, windows, new WindowsMetadataFiles(windows), provider, fixture.Clock);
        var worker = new ScanWorker(fixture.Store, windows, fixture.Clock, metadata: work);
        fixture.Store.EnqueueMetadata(source.Id, false);
        await worker.RunNextAsync();
        var entries = fixture.Store.GetInventory(new InventoryFilter()).Items.ToDictionary(item => item.FileName);
        var ambiguous = fixture.Store.ReadMetadata(entries["ambiguous.jpg"].Id)!;
        Assert.Equal(CompanionBinding.Ambiguous, Assert.Single(ambiguous.Companions).Binding);
        Assert.DoesNotContain(ambiguous.Evidence, item => item.Origin == "sidecar");
        var unique = fixture.Store.ReadMetadata(entries["unique.jpg"].Id)!;
        Assert.Equal(CompanionBinding.UniqueBasename, Assert.Single(unique.Companions).Binding);
        var before = provider.Reads;
        fixture.Put("album/unique.XMP", MetadataFixtures.Xmp.Replace("Fixture title", "A different fixture title", StringComparison.Ordinal));
        var refresh = fixture.Store.EnqueueMetadata(source.Id, false);
        await worker.RunNextAsync();
        Assert.Equal(before + 1, provider.Reads);
        Assert.Equal(2, fixture.Store.Job(refresh).Skipped);
        Assert.Contains(fixture.Store.ReadMetadata(unique.OccurrenceId)!.Assertions,
            item => item.Field == "title" && item.Value.GetString() == "A different fixture title");
        fixture.Put("album/unique.jpg.xmp", MetadataFixtures.Xmp);
        fixture.Store.EnqueueMetadata(source.Id, false);
        await worker.RunNextAsync();
        Assert.All(fixture.Store.ReadMetadata(unique.OccurrenceId)!.Companions,
            item => Assert.Equal(CompanionBinding.Ambiguous, item.Binding));
        File.Delete(Path.Combine(fixture.Archive, "album", "unique.XMP"));
        fixture.Store.EnqueueMetadata(source.Id, false);
        await worker.RunNextAsync();
        Assert.Equal(CompanionBinding.FullName,
            Assert.Single(fixture.Store.ReadMetadata(unique.OccurrenceId)!.Companions).Binding);
    }

    [Fact]
    public void Canonical_validation_rejects_bad_references_dates_coordinates_and_regions()
    {
        var tags = ExifToolProvider.Parse("""
            [{"SourceFile":"private","EXIF:IFD0:ID-271:Make":"One","EXIF:IFD0:Copy1:ID-271:Make":"Two",
              "File:ID-FileType:FileType":"JPEG","XMP:XMP-exif:ID-DateTimeOriginal:DateTimeOriginal":"2024-02",
              "XMP:XMP-exif:ID-ModifyDate:ModifyDate":"2023:02:29 17:00:00"}]
            """);
        var target = new MetadataTarget(1, Guid.NewGuid(), "file.jpg", "file.jpg", "JPEG", 1, null,
            DateTimeOffset.UnixEpoch, FileAttributes.Normal, 1, false, null, null, null, null);
        var stamp = new FileStamp("file.jpg", "test-id", 1, target.ModifiedAt.UtcTicks, null, target.Attributes);
        var record = MetadataNormalizer.Normalize(target, new MetadataProviderInfo("Test", "1", "fixture"),
            new MetadataInputs(stamp, []), tags, [], DateTimeOffset.UnixEpoch);
        Assert.Equal(2, record.Evidence.Count(item => item.Tag.Tag == "Make"));
        Assert.Contains("cameraMake", record.Conflicts);
        var date = Assert.Single(record.Assertions, item => item.Field == "date" && item.Qualifier == "capture");
        Assert.Equal("month", date.Value.GetProperty("precision").GetString());
        Assert.DoesNotContain(record.Assertions, item => item.Qualifier == "metadataModified");
        Assert.Throws<InvalidDataException>(() => MetadataValidation.Validate(record with
            { Assertions = [date with { EvidenceIds = [999] }] }));
        foreach (var (field, qualifier, value) in new[]
        {
            ("gps", (string?)null, """{"latitude":91,"longitude":10}"""),
            ("region", null, """{"x":0.9,"y":0.1,"width":0.2,"height":0.2}"""),
            ("date", "capture", """{"local":"2024-02-30","precision":"day","offset":null}"""),
            ("title", null, "null")
        })
        {
            using var parsed = JsonDocument.Parse(value);
            Assert.Throws<InvalidDataException>(() => MetadataValidation.Validate(record with
                { Assertions = [new MetadataAssertion(field, qualifier, null, parsed.RootElement, date.EvidenceIds)] }));
        }
    }

    [Fact]
    public void Sidecar_parser_rejects_external_entities_and_retains_unicode()
    {
        using var malformed = new MemoryStream("<rdf"u8.ToArray());
        Assert.Equal("MalformedOrUnsafeXmp", XmpReader.Read(malformed).Issue);
        using var entity = new MemoryStream("<!DOCTYPE r [<!ENTITY e SYSTEM 'file:///placeholder'>]><r>&e;</r>"u8.ToArray());
        Assert.Equal("MalformedOrUnsafeXmp", XmpReader.Read(entity).Issue);
        var nested = string.Concat(Enumerable.Repeat("<node>", 40)) + string.Concat(Enumerable.Repeat("</node>", 40));
        using var deep = new MemoryStream(Encoding.UTF8.GetBytes(nested));
        Assert.Equal("CompanionStructureLimit", XmpReader.Read(deep).Issue);
        using var valid = new MemoryStream(Encoding.UTF8.GetBytes(MetadataFixtures.Xmp));
        var read = XmpReader.Read(valid);
        Assert.Null(read.Issue);
        Assert.Contains(read.Tags, tag => tag.Language == "fr" && tag.Raw.GetString() == "Château de test");
    }

    internal sealed class ProviderDouble : IMetadataProvider
    {
        public int Reads { get; private set; }
        public Func<ProviderRead>? OnRead { get; set; }
        public Task<MetadataProviderInfo> IdentifyAsync(CancellationToken cancellation) =>
            Task.FromResult(new MetadataProviderInfo("Test", "1", "fixture"));
        public Task<ProviderRead> ReadAsync(string path, CancellationToken cancellation)
        {
            Reads++;
            return Task.FromResult(OnRead?.Invoke() ?? ExifToolProvider.Parse("""
                [{"File:ID-FileType:FileType":"JPEG","EXIF:IFD0:ID-272:Model":"Fixture Camera"}]
                """));
        }
    }
}
