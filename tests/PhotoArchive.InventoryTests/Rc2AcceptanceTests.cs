using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Management;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.Metadata;
using PhotoArchive.Infrastructure.VisualIdentity;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class Rc2AcceptanceTests
{
    private sealed class AcceptanceFactAttribute : FactAttribute
    {
        public AcceptanceFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("PHOTOARCHIVE_RC2_RUN") is null)
                Skip = "Run the isolated RC2 acceptance harness.";
        }
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static async Task Extract(Fixture fixture)
    {
        var files = new WindowsArchiveFileSystem();
        var source = fixture.Service(files).Register(fixture.Archive, "RC2 synthetic photographs");
        fixture.Store.Enqueue(source.Id);
        while (await fixture.Worker(files).RunNextAsync()) { }
        using var exif = new ExifToolProvider(Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL"));
        fixture.Store.EnqueueMetadata(source.Id, false);
        var metadata = new MetadataWorker(fixture.Store, fixture.Store, files, new WindowsMetadataFiles(files), exif, fixture.Clock);
        var worker = new ScanWorker(fixture.Store, files, fixture.Clock, metadata: metadata);
        while (await worker.RunNextAsync()) { }
    }

    [ExifToolFact]
    public async Task Private_review_replacement_preserves_conflicting_observations_and_files_across_restart()
    {
        using var fixture = new Fixture();
        var original = Path.Combine(fixture.Archive, "review.jpg");
        File.WriteAllBytes(original, MetadataFixtures.RichJpeg());
        File.WriteAllText(original + ".xmp", MetadataFixtures.Xmp.Replace("Embedded description", "Sidecar description"));
        var before = DiscoveryTests.Snapshot(fixture.Archive);
        await Extract(fixture);
        var photo = Assert.Single(fixture.Store.GetInventory(new()).Items);
        var observed = fixture.Store.ReadMetadata(photo.Id)!;
        Assert.Contains(observed.Conflicts, c => c.StartsWith("description", StringComparison.Ordinal));
        var review = fixture.Store.SaveReviewedDescription(new(photo.Id, photo.Revision, 0, "Title", "Caption",
            ["one", "two"], "human", fixture.Clock.GetUtcNow(), Rights: "Rights", Headline: "Headline",
            Creators: ["Author"], Credit: "Credit"));
        Assert.Throws<InventoryPolicyException>(() => fixture.Store.SaveReviewedDescription(review with { Version = 0 }));
        var replacement = fixture.Store.SaveReviewedDescription(review with { Title = "Revised" });
        using var reopened = new SqliteCatalogue(fixture.Catalogue, fixture.Clock);
        Assert.Equal(JsonSerializer.Serialize(replacement), JsonSerializer.Serialize(reopened.ReadReviewedDescription(photo.Id)));
        Assert.Equal(JsonSerializer.Serialize(observed), JsonSerializer.Serialize(reopened.ReadMetadata(photo.Id)));
        Assert.Equal(before, DiscoveryTests.Snapshot(fixture.Archive));
    }

    [AcceptanceFact]
    public async Task Confirmed_name_in_general_text_search_matches_dedicated_people_filter()
    {
        using var fixture = new Fixture();
        await CompletionDiscoveryTests.Seed(fixture);
        var store = fixture.Store;
        var person = store.SaveNamedPerson(new(Guid.NewGuid(), "Synthetic Rowan", []));
        var run = store.PeopleRuns()[0];
        var group = Assert.Single(store.PeopleGroups(run.Id));
        var face = store.IdentityFace(store.PeopleMembers(run.Id, group.Id)[0].Evidence.Face)!;
        store.ReviewFaces([new(face.Face, face.DecisionVersion)], person.Id);
        Assert.Equal(face.Photograph, Assert.Single(store.SearchPhotos(new(People: [person.Id])).Items).Id);
        var matches = store.SearchPhotos(new(Text: person.Name)).Items;
        Assert.True(matches.Count == 1 && matches[0].Id == face.Photograph,
            $"Confirmed person filter: 1. General text search: {matches.Count}.");
    }

    [ExifToolFact]
    public async Task Publication_names_require_opt_in_but_reviewed_free_text_is_literal()
    {
        using var fixture = new Fixture();
        await CompletionDiscoveryTests.Seed(fixture);
        var store = fixture.Store;
        var run = store.PeopleRuns()[0];
        var group = Assert.Single(store.PeopleGroups(run.Id));
        var face = store.IdentityFace(store.PeopleMembers(run.Id, group.Id)[0].Evidence.Face)!;
        var person = store.SaveNamedPerson(new(Guid.NewGuid(), "Synthetic Rowan", []));
        store.ReviewFaces([new(face.Face, face.DecisionVersion)], person.Id);
        var occasion = store.SaveArchiveEvent(new(Guid.NewGuid(), "Synthetic picnic", "Activity", null, true));
        store.AssociatePhotosToEvent(occasion.Id, [(face.Photograph, 1)]);
        var text = $"{person.Name} at {occasion.Name}";
        store.SaveReviewedDescription(new(face.Photograph, 1, 0, null, text, [], "human", fixture.Clock.GetUtcNow()));
        var files = new WindowsArchiveFileSystem();
        using var exif = new ExifToolProvider(Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL"));
        store.EnqueueMetadata(store.Sources()[0].Id, false);
        var metadata = new MetadataWorker(store, store, files, new WindowsMetadataFiles(files), exif, fixture.Clock);
        var worker = new ScanWorker(store, files, fixture.Clock, metadata: metadata);
        while (await worker.RunNextAsync()) { }
        var backup = Directory.CreateDirectory(Path.Combine(fixture.Base, "backup")).FullName;
        var service = new ArchiveOperationService(store, fixture.Clock);
        var original = Path.Combine(fixture.Archive, store.OperationTarget(face.Photograph).Target.RelativePath);
        var before = Hash(original);
        XDocument Preview(bool people, bool events)
        {
            var plan = service.Preview(face.Photograph, ArchiveOperationKind.Sidecar, backup, publishPeople: people, publishEvents: events);
            return XDocument.Parse(plan.SidecarXml!);
        }
        XNamespace iptc = "http://iptc.org/std/Iptc4xmpExt/2008-02-29/";
        var omitted = Preview(false, false);
        Assert.Empty(omitted.Descendants(iptc + "PersonInImage"));
        Assert.Empty(omitted.Descendants(iptc + "Event"));
        Assert.Equal(text, omitted.Descendants(XName.Get("description", "http://purl.org/dc/elements/1.1/")).Single().Value);
        Assert.Equal(person.Name, Preview(true, false).Descendants(iptc + "PersonInImage").Single().Value);
        Assert.Equal(occasion.Name, Preview(false, true).Descendants(iptc + "Event").Single().Value);
        Assert.Equal(before, Hash(original));
        Assert.False(File.Exists(original + ".xmp"));
    }

    private static byte[] TaggedPng(int width, int height)
    {
        var plain = VisualFixtures.Encode(width, height, VisualFixtures.Pattern);
        // Valid PNG gAMA chunk for gamma 0.45455, immediately after IHDR.
        byte[] gamma = Convert.FromHexString("0000000467414D410000B18F0BFC6105");
        return [.. plain[..33], .. gamma, .. plain[33..]];
    }

    [Theory]
    [InlineData(597, 440)]
    [InlineData(240, 160)]
    public void Png_gamma_metadata_triggers_rendering_gate_independent_of_size(int width, int height)
    {
        var plain = VisualFixtures.Encode(width, height, VisualFixtures.Pattern);
        var tagged = TaggedPng(width, height);
        VisualFixtures.Read(plain);
        Assert.Equal("UnqualifiedRenderingMetadata", Assert.Throws<DecodeException>(() => VisualFixtures.Read(tagged)).Message);
    }

    private static byte[] TaggedJpeg()
    {
        var plain = MetadataFixtures.PlainJpeg;
        byte[] marker = [0xff, 0xe2, 0, 16, .. "ICC_PROFILE\0"u8, 1, 1];
        return [.. plain[..2], .. marker, .. plain[2..]];
    }

    [Fact]
    public void Jpeg_icc_marker_triggers_rendering_gate()
    {
        VisualFixtures.Read(MetadataFixtures.PlainJpeg);
        Assert.Equal("UnqualifiedRenderingMetadata", Assert.Throws<DecodeException>(() => VisualFixtures.Read(TaggedJpeg())).Message);
    }

    [Fact]
    public void Ocr_source_decoding_rejects_excessive_edge_before_downsampling()
    {
        var policy = SkiaImageDecoder.DefaultPolicy;
        var bytes = VisualFixtures.Encode(policy.MaxEdge + 1, 2, VisualFixtures.Pattern);
        var error = Assert.Throws<DecodeException>(() => VisualFixtures.Read(bytes, policy));
        Assert.Equal(VisualStatus.Deferred, error.Status);
        Assert.Equal("VisualResourceLimit", error.Category);
    }

    [Fact]
    public void Conflicting_dimensions_and_capture_precision_preserve_evidence_but_hide_projection()
    {
        var tags = ExifToolProvider.Parse("""
            [{"SourceFile":"synthetic.jpg","File:ID-FileType:FileType":"JPEG",
              "File:ID-ImageWidth:ImageWidth":597,"File:ID-ImageHeight:ImageHeight":440,
              "EXIF:ExifIFD:ID-40962:ExifImageWidth":1200,"EXIF:ExifIFD:ID-40963:ExifImageHeight":880,
              "EXIF:ExifIFD:ID-36867:DateTimeOriginal":"2024:06:01 14:23:10",
              "EXIF:ExifIFD:ID-36881:OffsetTimeOriginal":"+10:00",
              "XMP:XMP-photoshop:ID-DateCreated:DateCreated":"2024-06-01"}]
            """);
        var target = new MetadataTarget(1, Guid.NewGuid(), "synthetic.jpg", "synthetic.jpg", "JPEG", 1, null,
            DateTimeOffset.UnixEpoch, FileAttributes.Normal, 1, false, null, null, null, null);
        var stamp = new FileStamp(target.FileName, "test-id", 1, target.ModifiedAt.UtcTicks, null, target.Attributes);
        var record = MetadataNormalizer.Normalize(target, new MetadataProviderInfo("Test", "1", "fixture"),
            new MetadataInputs(stamp, []), tags, [], DateTimeOffset.UnixEpoch);
        Assert.Contains("width", record.Conflicts);
        Assert.Contains("height", record.Conflicts);
        Assert.Contains("date/capture", record.Conflicts);
        Assert.Null(record.Projection.Width);
        Assert.Null(record.Projection.Height);
        Assert.Null(record.Projection.CaptureDate);
        Assert.Equal(2, record.Assertions.Count(a => a.Field == "date" && a.Qualifier == "capture"));
    }

    [AcceptanceFact]
    public async Task Prepare_diagnostic_desktop_fixture()
    {
        var run = Guid.ParseExact(Environment.GetEnvironmentVariable("PHOTOARCHIVE_RC2_RUN")!, "N");
        using var fixture = new Fixture(preserve: true, acceptanceRun: run, scenario: "diagnostics");
        await CompletionDiscoveryTests.Seed(fixture);
        var store = fixture.Store;
        var groupRun = store.PeopleRuns()[0];
        var group = Assert.Single(store.PeopleGroups(groupRun.Id));
        var face = store.IdentityFace(store.PeopleMembers(groupRun.Id, group.Id)[0].Evidence.Face)!;
        var person = store.SaveNamedPerson(new(Guid.NewGuid(), "Synthetic Rowan", []));
        store.ReviewFaces([new(face.Face, face.DecisionVersion)], person.Id);
        var occasion = store.SaveArchiveEvent(new(Guid.NewGuid(), "First outing", "Activity", null, true));
        store.AssociatePhotosToEvent(occasion.Id, [(face.Photograph, 1)]);
        store.SaveArchiveEvent(new(Guid.NewGuid(), "Second outing", "Activity", null, true));
        var other = Directory.CreateDirectory(Path.Combine(fixture.Base, "rendering")).FullName;
        File.WriteAllBytes(Path.Combine(other, "gamma.png"), TaggedPng(597, 440));
        File.WriteAllBytes(Path.Combine(other, "small.png"), TaggedPng(240, 160));
        File.WriteAllBytes(Path.Combine(other, "icc.jpg"), TaggedJpeg());
        var files = new WindowsArchiveFileSystem();
        var source = fixture.Service(files).Register(other, "Rendering fixtures");
        store.Enqueue(source.Id);
        while (await fixture.Worker(files).RunNextAsync()) { }
        File.WriteAllText(Path.Combine(fixture.Catalogue, "workspace-settings.json"),
            JsonSerializer.Serialize(new { WelcomeCompleted = true, Theme = "Light" }));
        File.WriteAllText(Path.Combine(fixture.Base, "baseline.json"), JsonSerializer.Serialize(
            Directory.GetFiles(fixture.Archive).Concat(Directory.GetFiles(other)).ToDictionary(path => Path.GetFileName(path), Hash)));
    }

    [AcceptanceFact]
    public async Task Prepare_mixed_job_feedback()
    {
        var run = Guid.ParseExact(Environment.GetEnvironmentVariable("PHOTOARCHIVE_RC2_RUN")!, "N");
        using var fixture = new Fixture(preserve: true, acceptanceRun: run, scenario: "feedback");
        fixture.Put("broken.jpg", "synthetic invalid JPEG");
        File.WriteAllBytes(Path.Combine(fixture.Archive, "valid.jpg"), MetadataFixtures.PlainJpeg);
        await Extract(fixture);
        var failed = fixture.Store.GetInventory(new()).Items.Single(item => item.FileName == "broken.jpg");
        Assert.Equal(MetadataStatus.Failed, fixture.Store.ReadMetadata(failed.Id)!.Status);
        var files = new WindowsArchiveFileSystem();
        fixture.Store.Enqueue(fixture.Store.Sources()[0].Id);
        while (await fixture.Worker(files).RunNextAsync()) { }
        File.WriteAllText(Path.Combine(fixture.Catalogue, "workspace-settings.json"), JsonSerializer.Serialize(new { WelcomeCompleted = true }));
    }

    [AcceptanceFact]
    public async Task Prepare_interrupted_desktop_fixture()
    {
        var run = Guid.ParseExact(Environment.GetEnvironmentVariable("PHOTOARCHIVE_RC2_RUN")!, "N");
        using var fixture = new Fixture(preserve: true, acceptanceRun: run, scenario: "recovery");
        var original = Path.Combine(fixture.Archive, "interrupted.jpg");
        File.WriteAllBytes(original, MetadataFixtures.PaddedJpeg());
        var backup = Directory.CreateDirectory(Path.Combine(fixture.Base, "backup")).FullName;
        await Extract(fixture);
        var photo = Assert.Single(fixture.Store.GetInventory(new()).Items);
        fixture.Store.SaveReviewedDescription(new(photo.Id, photo.Revision, 0, "Recovered title", null, [], "human", fixture.Clock.GetUtcNow()));
        var service = new ArchiveOperationService(fixture.Store, fixture.Clock);
        var plan = service.Preview(photo.Id, ArchiveOperationKind.EmbeddedJpegReplace, backup);
        var before = Hash(original);
        File.WriteAllText(Path.Combine(fixture.Base, "baseline.json"),
            JsonSerializer.Serialize(new { Original = before, Output = plan.EmbeddedJpeg!.OutputDigest, Operation = plan.Id }));
        fixture.Store.ApproveOperation(plan.Id);
        Assert.Throws<IOException>(() => service.Execute(plan.Id, checkpoint: (boundary, _) =>
        {
            if (boundary == ArchiveOperationBoundary.OriginalWritten) throw new IOException("Simulated interruption after original write");
        }));
        Assert.Equal(ArchiveOperationState.Attention, fixture.Store.ReadOperation(plan.Id).State);
        Assert.Equal(before, Hash(Path.Combine(backup, plan.Id.ToString("N"), "interrupted.jpg")));
        Assert.Equal(plan.EmbeddedJpeg.OutputDigest, Hash(original));
        File.WriteAllText(Path.Combine(fixture.Catalogue, "workspace-settings.json"), JsonSerializer.Serialize(new { WelcomeCompleted = true }));
    }

    [ExifToolFact]
    public async Task Prepare_desktop_fixture()
    {
        if (!Guid.TryParseExact(Environment.GetEnvironmentVariable("PHOTOARCHIVE_RC2_RUN"), "N", out var run)) return;
        using var fixture = new Fixture(preserve: true, acceptanceRun: run);
        var original = Path.Combine(fixture.Archive, "synthetic.jpg");
        File.WriteAllBytes(original, MetadataFixtures.PlainJpeg);
        var backup = Directory.CreateDirectory(Path.Combine(fixture.Base, "backup")).FullName;
        await Extract(fixture);
        File.WriteAllText(Path.Combine(fixture.Catalogue, "workspace-settings.json"),
            JsonSerializer.Serialize(new { WelcomeCompleted = true, Theme = "Light", DefaultBackup = backup }));
        File.WriteAllText(Path.Combine(fixture.Base, "baseline.json"), JsonSerializer.Serialize(new { Original = Hash(original) }));
    }

    private static string AcceptanceDirectory(string scenario)
    {
        var run = Guid.ParseExact(Environment.GetEnvironmentVariable("PHOTOARCHIVE_RC2_RUN")!, "N");
        return Path.Combine(Path.GetDirectoryName(Fixture.FixtureRoot)!, "rc2-acceptance", run.ToString("N"), scenario);
    }

    private static SqliteConnection OpenReadOnly(string folder)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(folder, "catalogue", "catalogue.sqlite"),
            Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        connection.Open();
        return connection;
    }

    [AcceptanceFact]
    public void Verify_installed_registration_and_discovery()
    {
        var folder = AcceptanceDirectory("onboarding");
        using var connection = OpenReadOnly(folder);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA quick_check";
        Assert.Equal("ok", command.ExecuteScalar());
        command.CommandText = "SELECT bound_path FROM sources WHERE name='Synthetic collection'";
        Assert.Equal(Path.Combine(folder, "source"), command.ExecuteScalar());
        command.CommandText = "SELECT count(*) FROM occurrences WHERE relative_path='synthetic.jpg'";
        Assert.Equal(1L, command.ExecuteScalar());
        Assert.Equal(Hash(Path.Combine(AcceptanceDirectory("fixture"), "archive", "synthetic.jpg")),
            Hash(Path.Combine(folder, "source", "synthetic.jpg")));
    }

    [AcceptanceFact]
    public void Verify_installed_catalogue_after_publication()
    {
        var folder = AcceptanceDirectory("fixture");
        using var connection = OpenReadOnly(folder);
        using var command = connection.CreateCommand();
        object? Scalar(string sql)
        {
            command.CommandText = sql;
            return command.ExecuteScalar();
        }
        Assert.Equal("ok", Scalar("PRAGMA quick_check"));
        Assert.Equal(Path.Combine(folder, "archive"), Scalar("SELECT bound_path FROM sources"));
        Assert.Equal(2L, Scalar("SELECT count(*) FROM description_reviews WHERE rejected=0"));
        Assert.Equal(1L, Scalar("""
            SELECT count(*) FROM description_reviews
            WHERE title='Revised harbour' AND description='A synthetic scene & a test'
              AND keywords='["harbour","test"]' AND rights='Synthetic rights' AND headline='Harbour headline'
              AND creators='["Example Author"]' AND credit='Example Studio'
            """));
        Assert.Equal(1L, Scalar("SELECT count(*) FROM archive_operations WHERE state=4"));
        Assert.Equal(0L, Scalar("SELECT count(*) FROM archive_operation_steps WHERE complete=0"));
        Assert.Equal(1L, Scalar("SELECT count(*) FROM archive_operation_steps WHERE role='backup' AND complete=1"));
        Assert.Equal(1L, Scalar("SELECT count(*) FROM archive_operation_steps WHERE role='sidecar' AND complete=1"));
    }
}
