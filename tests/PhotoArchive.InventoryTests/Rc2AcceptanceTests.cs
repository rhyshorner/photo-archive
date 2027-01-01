using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Management;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.Places;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Metadata;
using PhotoArchive.Infrastructure.VisualIdentity;
using PhotoArchive.Infrastructure.AiExperiments;
using SkiaSharp;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class Rc2AcceptanceTests
{
    private sealed class AcceptanceFactAttribute : FactAttribute
    {
        public AcceptanceFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("PHOTOARCHIVE_RC3_RUN") is null)
                Skip = "Run the isolated RC3 acceptance harness.";
        }
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static async Task Extract(Fixture fixture)
    {
        var files = new WindowsArchiveFileSystem();
        var source = fixture.Service(files).Register(fixture.Archive, "RC3 synthetic photographs");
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
        Assert.Equal(new[] { "Revised", "Title" }, reopened.ReviewHistory(photo.Id).Select(r => r.Title));
        Assert.Equal(JsonSerializer.Serialize(observed), JsonSerializer.Serialize(reopened.ReadMetadata(photo.Id)));
        Assert.Equal(before, DiscoveryTests.Snapshot(fixture.Archive));
    }

    [Fact]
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
        Assert.Empty(store.SearchPhotos(new(Text: person.Name, Path: "absent")).Items);
        Assert.Single(store.SearchPhotos(new(Text: "rowan", People: [person.Id])).Items);
        using var reopened = new SqliteCatalogue(fixture.Catalogue, fixture.Clock);
        Assert.Single(reopened.SearchPhotos(new(Text: person.Name)).Items);
        var renamed = store.SaveNamedPerson(person with { Name = "New name" });
        Assert.Empty(store.SearchPhotos(new(Text: person.Name)).Items);
        Assert.Single(store.SearchPhotos(new(Text: renamed.Name)).Items);
        var archived = store.SaveNamedPerson(renamed with { Archived = true });
        Assert.Empty(store.SearchPhotos(new(Text: renamed.Name)).Items);
        store.SaveNamedPerson(archived with { Archived = false });
        var current = store.IdentityFace(face.Face)!;
        store.ReviewFaces([new(face.Face, current.DecisionVersion)], null, replace: true);
        Assert.Empty(store.SearchPhotos(new(Text: renamed.Name)).Items);
    }

    [Fact]
    public async Task Name_search_deduplicates_faces_and_excludes_rejected_and_stale_decisions()
    {
        using var fixture = new Fixture();
        await CompletionDiscoveryTests.Seed(fixture, multipleFaces: true);
        var store = fixture.Store;
        var photo = store.SearchPhotos(new()).Items[0];
        var faces = store.IdentityFaces(photograph: photo.Id);
        Assert.Equal(2, faces.Count);
        var person = store.SaveNamedPerson(new(Guid.NewGuid(), "Synthetic identity", []));
        Assert.Empty(store.SearchPhotos(new(Text: person.Name)).Items);
        store.ReviewFaces(faces.Select(f => new IdentityChoice(f.Face, f.DecisionVersion)).ToArray(), person.Id);
        Assert.Equal(photo.Id, Assert.Single(store.SearchPhotos(new(Text: person.Name)).Items).Id);
        var current = store.IdentityFaces(photograph: photo.Id);
        store.ReviewFaces([new(current[0].Face, current[0].DecisionVersion)], null, reject: true, replace: true);
        Assert.Single(store.SearchPhotos(new(Text: person.Name)).Items);
        using var connection = fixture.Connect();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE occurrences SET revision=revision+1 WHERE id=@id";
        command.Parameters.AddWithValue("@id", photo.Id.ToString("N"));
        command.ExecuteNonQuery();
        Assert.Empty(store.SearchPhotos(new(Text: person.Name)).Items);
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
        var preview = Browse(tagged);
        Assert.Equal((width, height), (preview.Width, preview.Height));
    }

    private static DecodedImage Browse(byte[] bytes, int edge = 1024)
    {
        using var stream = new MemoryStream(bytes);
        return SkiaImageDecoder.ForBrowsing(VisualFixtures.Policy, edge).Decode(stream, default);
    }

    private static byte[] TaggedJpeg()
    {
        using var colour = SKColorSpace.CreateSrgbLinear();
        using var bitmap = new SKBitmap(new SKImageInfo(240, 160, SKColorType.Rgba8888, SKAlphaType.Opaque, colour));
        bitmap.Erase(SKColors.CornflowerBlue);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 95);
        var bytes = encoded.ToArray();
        Assert.True(bytes.AsSpan().IndexOf("ICC_PROFILE\0"u8) >= 0);
        return bytes;
    }

    [Fact]
    public void Jpeg_icc_marker_triggers_rendering_gate()
    {
        VisualFixtures.Read(MetadataFixtures.PlainJpeg);
        Assert.Equal("UnqualifiedRenderingMetadata", Assert.Throws<DecodeException>(() => VisualFixtures.Read(TaggedJpeg())).Message);
        var preview = Browse(TaggedJpeg());
        Assert.Equal((240, 160), (preview.Width, preview.Height));
        var malformed = VisualFixtures.JpegMarker(MetadataFixtures.PlainJpeg, 0xe2, "ICC_PROFILE\0\x01\x01"u8);
        Assert.Throws<DecodeException>(() => Browse(malformed));
        Assert.Throws<DecodeException>(() => Browse(TaggedJpeg()[..^2]));
        Assert.Throws<DecodeException>(() => Browse(VisualFixtures.PngChunk(MetadataFixtures.Png(), "gAMA"u8, [0, 0, 0, 0])));
    }

    [Fact]
    public void Ocr_source_decoding_rejects_excessive_edge_before_downsampling()
    {
        var policy = SkiaImageDecoder.DefaultPolicy;
        var bytes = VisualFixtures.Encode(policy.MaxEdge + 1, 2, VisualFixtures.Pattern);
        var error = Assert.Throws<DecodeException>(() => VisualFixtures.Read(bytes, policy));
        Assert.Equal(VisualStatus.Deferred, error.Status);
        Assert.Equal("VisualResourceLimit", error.Category);
        using var stream = new MemoryStream(bytes);
        Assert.Throws<DecodeException>(() => SkiaImageDecoder.ForOcr(policy).Decode(stream, default));
        Assert.Throws<DecodeException>(() => Browse(bytes));
    }

    private static byte[] CameraJpeg()
    {
        using var bitmap = new SKBitmap(6000, 4000);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        using var font = new SKFont(SKTypeface.Default, 320);
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        canvas.DrawText("ARCHIVE", 1000, 2000, SKTextAlign.Left, font, paint);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 95);
        return encoded.ToArray();
    }

    [OcrNativeFact]
    public async Task Large_camera_jpeg_ocr_recognises_scaled_text()
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Archive, "camera.jpg");
        File.WriteAllBytes(path, CameraJpeg());
        var before = Hash(path);
        var files = new WindowsArchiveFileSystem();
        var source = fixture.Service(files).Register(fixture.Archive, "Camera fixture");
        fixture.Store.Enqueue(source.Id);
        while (await fixture.Worker(files).RunNextAsync()) { }
        var provider = TesseractOcrProvider.OpenConfigured(Environment.GetEnvironmentVariable("PHOTOARCHIVE_OCR_HOST")!, out var availability);
        Assert.True(provider is not null, availability);
        var scope = new PhotoArchive.Application.AiExperiments.DescriptionScope("", false, false,
            new("unused", "1", "local", "unused", "unused", "", null, 0, false), new());
        var job = fixture.Store.EnqueueProcessing(source.Id, scope, false, false, false, false,
            discover: false, ocr: true, ocrProfile: provider.Profile);
        var worker = new ScanWorker(fixture.Store, files, fixture.Clock,
            ocr: new OcrWorker(fixture.Store, files, new PhotoArchive.Infrastructure.BinaryIdentity.WindowsBinaryFiles(files), provider));
        while (await worker.RunNextAsync()) { }
        var record = fixture.Store.ReadOcr(Assert.Single(fixture.Store.GetInventory(new()).Items).Id)!;
        Assert.True(record.Current);
        Assert.Contains("ARCHIVE", record.Result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(JobState.Completed, fixture.Store.Job(job).State);
        Assert.Equal(before, Hash(path));
    }

    [Fact]
    public void Camera_jpeg_scales_before_allocation_and_keeps_orientation_for_browsing_and_ocr()
    {
        var jpeg = CameraJpeg();
        Assert.Equal("VisualResourceLimit", Assert.Throws<DecodeException>(() => VisualFixtures.Read(jpeg)).Category);
        var rotated = VisualFixtures.OrientedJpeg(jpeg, 6);
        var thumbnail = Browse(rotated, 160);
        Assert.Equal(6, thumbnail.Orientation);
        Assert.InRange(thumbnail.Width * thumbnail.Height, 1, 1_000_000);
        using var stream = new MemoryStream(rotated);
        var decoder = SkiaImageDecoder.ForOcr(VisualFixtures.Policy);
        var scaled = decoder.Decode(stream, default);
        Assert.InRange(scaled.Width * scaled.Height, 1, 8_000_000);
        var input = OcrPreprocessor.Prepare(scaled, default);
        Assert.True(input.Width < input.Height && input.Height <= 2048);
        Assert.Contains(VisualFixtures.Read(input.Png).Rgba, c => c < 50);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        stream.Position = 0;
        Assert.Throws<OperationCanceledException>(() => decoder.Decode(stream, cancelled.Token));
        var oversized = jpeg.ToArray();
        var header = oversized.AsSpan().IndexOf(new byte[] { 0xff, 0xc0 });
        Assert.True(header > 0);
        oversized[header + 7] = 0xff;
        oversized[header + 8] = 0xff;
        Assert.Equal("VisualResourceLimit", Assert.Throws<DecodeException>(() => Browse(oversized)).Category);
    }

    [Fact]
    public void Conflicting_dimensions_and_capture_precision_preserve_evidence_but_resolve_projection()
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
        Assert.Equal(597, record.Projection.Width);
        Assert.Equal(440, record.Projection.Height);
        Assert.Equal("2024-06-01", record.Projection.CaptureDate);
        Assert.Equal(2, record.Assertions.Count(a => a.Field == "date" && a.Qualifier == "capture"));
        Assert.Null(PhotoArchive.Application.Geography.TemporalLocationInference.Capture(record).UtcTicks);
        var ambiguous = record with { Evidence = record.Evidence.Where(e => e.Tag.Container != "file").ToArray() };
        Assert.Null(MetadataNormalizer.ResolveProjection(ambiguous).Projection.Width);
    }

    [Theory]
    [InlineData("2024-06-01T14:23:10.123+10:00", "2024-06-01T14:23:10", "2024-06-01")]
    [InlineData("2024-06-01T14:23:10+10:00", "2024-06-01T14:23:10+09:00", "2024-06-01")]
    [InlineData("2024-06-01", "2024-06", "2024-06")]
    [InlineData("2024-06-01", "2024-06-02", null)]
    [InlineData("2024-06-01", "2023-06-01", null)]
    public void Only_agreed_calendar_precision_is_projected(string first, string second, string? expected)
    {
        var tags = ExifToolProvider.Parse(JsonSerializer.Serialize(new[] { new Dictionary<string, string>
        {
            ["File:ID-FileType:FileType"] = "JPEG",
            ["XMP:XMP-exif:ID-DateTimeOriginal:DateTimeOriginal"] = first,
            ["XMP:XMP-photoshop:ID-DateCreated:DateCreated"] = second
        } }));
        var target = new MetadataTarget(1, Guid.NewGuid(), "synthetic.jpg", "synthetic.jpg", "JPEG", 1, null,
            DateTimeOffset.UnixEpoch, FileAttributes.Normal, 1, false, null, null, null, null);
        var stamp = new FileStamp(target.FileName, "test-id", 1, target.ModifiedAt.UtcTicks, null, target.Attributes);
        var record = MetadataNormalizer.Normalize(target, new MetadataProviderInfo("Test", "1", "fixture"),
            new MetadataInputs(stamp, []), tags, [], DateTimeOffset.UnixEpoch);
        Assert.Equal(expected, record.Projection.CaptureDate);
        Assert.Contains("date/capture", record.Conflicts);
        Assert.Null(PhotoArchive.Application.Geography.TemporalLocationInference.Capture(record).UtcTicks);
    }

    [AcceptanceFact]
    public async Task Prepare_diagnostic_desktop_fixture()
    {
        var run = Guid.ParseExact(Environment.GetEnvironmentVariable("PHOTOARCHIVE_RC3_RUN")!, "N");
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
        var third = store.SaveArchiveEvent(new(Guid.NewGuid(), "Third outing", "Activity", null, true));
        var another = store.SearchPhotos(new()).Items.First(p => p.Id != face.Photograph);
        store.AssociatePhotosToEvent(third.Id, [(another.Id, another.Revision)]);
        var album = store.SaveAlbum(new VirtualAlbum(Guid.NewGuid(), "Synthetic album"));
        store.AddToAlbum(album.Id, [another]);
        var other = Directory.CreateDirectory(Path.Combine(fixture.Base, "rendering")).FullName;
        File.WriteAllBytes(Path.Combine(other, "gamma.png"), TaggedPng(597, 440));
        File.WriteAllBytes(Path.Combine(other, "small.png"), TaggedPng(240, 160));
        File.WriteAllBytes(Path.Combine(other, "icc.jpg"), TaggedJpeg());
        var files = new WindowsArchiveFileSystem();
        var source = fixture.Service(files).Register(other, "Rendering fixtures");
        store.Enqueue(source.Id);
        while (await fixture.Worker(files).RunNextAsync()) { }
        using var exif = new ExifToolProvider(Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL"));
        store.EnqueueMetadata(source.Id, false);
        var metadata = new MetadataWorker(store, store, files, new WindowsMetadataFiles(files), exif, fixture.Clock);
        var worker = new ScanWorker(store, files, fixture.Clock, metadata: metadata);
        while (await worker.RunNextAsync()) { }
        var small = store.GetInventory(new()).Items.Single(p => p.FileName == "gamma.png");
        var record = store.ReadMetadata(small.Id)!;
        Assert.Equal((597, 440), (record.Projection.Width, record.Projection.Height));
        File.WriteAllText(Path.Combine(fixture.Catalogue, "workspace-settings.json"),
            JsonSerializer.Serialize(new { WelcomeCompleted = true, Theme = "Light" }));
        File.WriteAllText(Path.Combine(fixture.Base, "baseline.json"), JsonSerializer.Serialize(
            Directory.GetFiles(fixture.Archive).Concat(Directory.GetFiles(other)).ToDictionary(path => Path.GetFileName(path), Hash)));
    }

    [AcceptanceFact]
    public async Task Prepare_gallery_fixture()
    {
        var run = Guid.ParseExact(Environment.GetEnvironmentVariable("PHOTOARCHIVE_RC3_RUN")!, "N");
        using var fixture = new Fixture(preserve: true, acceptanceRun: run, scenario: "gallery");
        var sheet = Path.Combine(Directory.GetParent(fixture.Base)!.FullName, "synthetic-sheet.png");
        using var image = SKBitmap.Decode(sheet);
        Assert.Equal((1448, 1086), (image.Width, image.Height));
        string[] names = ["Sunset", "Gum flowers", "Sailboat", "Kangaroo", "Mountain hut", "Bay", "Vintage car",
            "Sandstone", "Lorikeet", "Snowy mountains", "Lighthouse", "Harbour bridge"];
        for (var i = 0; i < names.Length; i++)
        {
            using var tile = new SKBitmap();
            var x = i % 4 * 362;
            var y = i / 4 * 362;
            Assert.True(image.ExtractSubset(tile, new SKRectI(x + 2, y + 2, x + 360, y + 360)));
            using var jpeg = tile.Encode(SKEncodedImageFormat.Jpeg, 95);
            var path = Path.Combine(fixture.Archive, names[i] + ".jpg");
            File.WriteAllBytes(path, jpeg.ToArray());
            // Author test metadata before the synthetic files enter the catalogue.
            var tool = new System.Diagnostics.ProcessStartInfo(Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL")!)
            {
                UseShellExecute = false, CreateNoWindow = true
            };
            foreach (var argument in new[] { "-overwrite_original", $"-DateTimeOriginal=2026:12:{24 - i:00} 16:30:00",
                "-OffsetTimeOriginal=+11:00", "-Model=Test Camera", "-FNumber=5.6", "-ISO=200", "-ExposureTime=1/250",
                "-FocalLength=35", "-ColorSpace=sRGB", path }) tool.ArgumentList.Add(argument);
            using var process = System.Diagnostics.Process.Start(tool)!;
            await process.WaitForExitAsync();
            Assert.Equal(0, process.ExitCode);
            Assert.Equal(358, Browse(File.ReadAllBytes(path), 360).Width);
        }
        await Extract(fixture);
        var photos = fixture.Store.SearchPhotos(new()).Items;
        Assert.Equal(names.Length, photos.Count);
        var coast = photos.Single(p => p.Name == "Sunset.jpg");
        fixture.Store.SaveReviewedDescription(new(coast.Id, coast.Revision, 0, "Evening on the coast",
            "Waves breaking over the rocks at sunset.", ["Coast", "Sunset"], "Synthetic fixture", fixture.Clock.GetUtcNow()));
        var album = fixture.Store.SaveAlbum(new(Guid.NewGuid(), "By the sea"));
        fixture.Store.AddToAlbum(album.Id, [coast]);
        var occasion = fixture.Store.SaveArchiveEvent(new(Guid.NewGuid(), "Summer holiday", "Activity", null, true));
        fixture.Store.AssociatePhotosToEvent(occasion.Id, [(coast.Id, coast.Revision)]);
        File.WriteAllText(Path.Combine(fixture.Catalogue, "workspace-settings.json"), JsonSerializer.Serialize(new { Theme = "Dark" }));
        File.WriteAllText(Path.Combine(fixture.Base, "baseline.json"), JsonSerializer.Serialize(
            Directory.GetFiles(fixture.Archive).ToDictionary(path => Path.GetFileName(path), Hash)));
    }

    [AcceptanceFact]
    public void Prepare_processing_fixture()
    {
        var run = Guid.ParseExact(Environment.GetEnvironmentVariable("PHOTOARCHIVE_RC3_RUN")!, "N");
        using var fixture = new Fixture(preserve: true, acceptanceRun: run, scenario: "gallery");
        var image = VisualFixtures.Encode(64, 48, VisualFixtures.Pattern);
        for (var i = 0; i < 800; i++)
            File.WriteAllBytes(Path.Combine(fixture.Archive, $"sample-{i:D4}.png"), image);
        fixture.Put("sample-0000.png.xmp", MetadataFixtures.Xmp);
        var others = Directory.CreateDirectory(Path.Combine(fixture.Base, "rendering")).FullName;
        File.WriteAllBytes(Path.Combine(others, "a.jpg"), MetadataFixtures.PlainJpeg);
        File.WriteAllBytes(Path.Combine(others, "b.jpg"), MetadataFixtures.PlainJpeg);
        File.WriteAllText(Path.Combine(others, "broken.jpg"), "invalid synthetic photograph");
        var service = fixture.Service(new WindowsArchiveFileSystem());
        service.Register(fixture.Archive, "Holiday photographs");
        service.Register(others, "Mixed photographs");
        File.WriteAllText(Path.Combine(fixture.Catalogue, "workspace-settings.json"),
            JsonSerializer.Serialize(new { WelcomeCompleted = true, Theme = "Light" }));
        File.WriteAllText(Path.Combine(fixture.Base, "baseline.json"), JsonSerializer.Serialize(
            Directory.GetFiles(fixture.Archive).Concat(Directory.GetFiles(others)).ToDictionary(path => Path.GetFileName(path), Hash)));
    }

    [AcceptanceFact]
    public async Task Prepare_mixed_job_feedback()
    {
        var run = Guid.ParseExact(Environment.GetEnvironmentVariable("PHOTOARCHIVE_RC3_RUN")!, "N");
        using var fixture = new Fixture(preserve: true, acceptanceRun: run, scenario: "feedback");
        fixture.Put("broken.jpg", "synthetic invalid JPEG");
        File.WriteAllBytes(Path.Combine(fixture.Archive, "valid.jpg"), MetadataFixtures.PlainJpeg);
        File.WriteAllText(Path.Combine(fixture.Base, "baseline.json"), JsonSerializer.Serialize(
            Directory.GetFiles(fixture.Archive).ToDictionary(path => Path.GetFileName(path), Hash)));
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
        var run = Guid.ParseExact(Environment.GetEnvironmentVariable("PHOTOARCHIVE_RC3_RUN")!, "N");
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
    public async Task Prepare_review_conflict_fixture()
    {
        if (!Guid.TryParseExact(Environment.GetEnvironmentVariable("PHOTOARCHIVE_REVIEW_RUN"), "N", out var run)) return;
        using var fixture = new Fixture(preserve: true, acceptanceRun: run, scenario: "diagnostics");
        var original = Path.Combine(fixture.Archive, "review.jpg");
        var rich = MetadataFixtures.RichJpeg();
        var sheet = Path.Combine(Directory.GetParent(fixture.Base)!.FullName, "synthetic-sheet.png");
        using var image = SKBitmap.Decode(sheet);
        using var tile = new SKBitmap();
        Assert.True(image.ExtractSubset(tile, new SKRectI(2, 2, 360, 360)));
        // The rich fixture carries EXIF orientation 6. Store the tile in its encoded orientation.
        using var rotated = new SKBitmap(tile.Width, tile.Height);
        using (var canvas = new SKCanvas(rotated))
        {
            canvas.Translate(0, tile.Height);
            canvas.RotateDegrees(-90);
            canvas.DrawBitmap(tile, 0, 0);
        }
        using var jpeg = rotated.Encode(SKEncodedImageFormat.Jpeg, 95);
        File.WriteAllBytes(original, [.. rich[..^(MetadataFixtures.PlainJpeg.Length - 2)], .. jpeg.ToArray()[2..]]);
        File.WriteAllText(original + ".xmp", MetadataFixtures.Xmp.Replace("Embedded description", "Sidecar description"));
        await Extract(fixture);
        var photo = Assert.Single(fixture.Store.GetInventory(new()).Items);
        Assert.Contains(fixture.Store.ReadMetadata(photo.Id)!.Conflicts, c => c.StartsWith("description", StringComparison.Ordinal));
        File.WriteAllText(Path.Combine(fixture.Catalogue, "workspace-settings.json"),
            JsonSerializer.Serialize(new { Theme = "Light", WelcomeCompleted = true }));
        File.WriteAllText(Path.Combine(fixture.Base, "baseline.json"), JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["review.jpg"] = Hash(original), ["review.jpg.xmp"] = Hash(original + ".xmp")
        }));
    }

    [ExifToolFact]
    public async Task Prepare_desktop_fixture()
    {
        if (!Guid.TryParseExact(Environment.GetEnvironmentVariable("PHOTOARCHIVE_RC3_RUN"), "N", out var run)) return;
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
        var run = Guid.ParseExact(Environment.GetEnvironmentVariable("PHOTOARCHIVE_RC3_RUN")!, "N");
        return Path.Combine(Path.GetDirectoryName(Fixture.FixtureRoot)!, "rc3-acceptance", run.ToString("N"), scenario);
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
    public async Task Prepare_paged_person_fixture()
    {
        var run = Guid.ParseExact(Environment.GetEnvironmentVariable("PHOTOARCHIVE_RC3_RUN")!, "N");
        using var fixture = new Fixture(preserve: true, acceptanceRun: run, scenario: "collections");
        var image = VisualFixtures.Encode(240, 160, VisualFixtures.Pattern);
        for (var i = 0; i < 68; i++)
            File.WriteAllBytes(Path.Combine(fixture.Archive, $"portrait-{i:D2}.png"), image);
        await CompletionDiscoveryTests.Seed(fixture, multipleFaces: true);
        var person = fixture.Store.SaveNamedPerson(new(Guid.NewGuid(), "Synthetic Alexandra of the long display name", []));
        var photos = fixture.Store.SearchPhotos(new(Size: 100)).Items;
        Assert.Equal(71, photos.Count);
        foreach (var photo in photos)
        {
            var faces = fixture.Store.IdentityFaces(photo.Id);
            Assert.Equal(2, faces.Count);
            fixture.Store.ReviewFaces([new(faces[0].Face, faces[0].DecisionVersion)], person.Id);
            Assert.True(fixture.Store.HasUnreviewedFaces(photo.Id));
        }
        File.WriteAllText(Path.Combine(fixture.Catalogue, "workspace-settings.json"),
            """{"WelcomeCompleted":true,"Theme":"Dark","PhotosPerPage":60}""");
        File.WriteAllLines(Path.Combine(fixture.Base, "before.txt"), DiscoveryTests.Snapshot(fixture.Archive));
    }

    [AcceptanceFact]
    public async Task Prepare_inspector_evidence_fixture()
    {
        var run = Guid.ParseExact(Environment.GetEnvironmentVariable("PHOTOARCHIVE_RC3_RUN")!, "N");
        using var fixture = new Fixture(preserve: true, acceptanceRun: run, scenario: "gallery");
        var archive = fixture.Archive;
        File.WriteAllBytes(Path.Combine(archive, "with-offset.jpg"), MetadataFixtures.RichJpeg());
        File.WriteAllBytes(Path.Combine(archive, "no-offset.jpg"), MetadataFixtures.RichJpeg(offset: false));
        File.WriteAllText(Path.Combine(archive, "with-offset.jpg.xmp"),
            MetadataFixtures.Xmp.Replace("Embedded description", "Sidecar description", StringComparison.Ordinal));
        File.WriteAllBytes(Path.Combine(archive, "unknown.jpg"), MetadataFixtures.PlainJpeg);
        await Extract(fixture);
        File.WriteAllBytes(Path.Combine(archive, "pending.jpg"), MetadataFixtures.PlainJpeg);
        var files = new WindowsArchiveFileSystem();
        var source = fixture.Store.GetInventory(new()).Items[0].SourceId;
        fixture.Store.Enqueue(source);
        while (await fixture.Worker(files).RunNextAsync()) { }
        Assert.Equal(4, fixture.Store.GetInventory(new()).Items.Count);
        File.WriteAllText(Path.Combine(fixture.Catalogue, "workspace-settings.json"),
            """{"WelcomeCompleted":true,"Theme":"Light"}""");
        File.WriteAllLines(Path.Combine(fixture.Base, "before.txt"), DiscoveryTests.Snapshot(archive));
    }

    [AcceptanceFact]
    public async Task Prepare_slow_gallery_fixture()
    {
        var run = Guid.ParseExact(Environment.GetEnvironmentVariable("PHOTOARCHIVE_RC3_RUN")!, "N");
        using var fixture = new Fixture(preserve: true, acceptanceRun: run, scenario: "gallery");
        File.WriteAllBytes(Path.Combine(fixture.Archive, "reference.png"), VisualFixtures.Encode(48, 32, VisualFixtures.Pattern));
        var files = new WindowsArchiveFileSystem();
        var source = fixture.Service(files).Register(fixture.Archive, "Search race");
        fixture.Store.Enqueue(source.Id);
        while (await fixture.Worker(files).RunNextAsync()) { }
        using var connection = fixture.Connect();
        using var seed = connection.CreateCommand();
        seed.CommandText = """
            WITH RECURSIVE seq(n) AS (VALUES(1) UNION ALL SELECT n+1 FROM seq WHERE n<60000)
            INSERT INTO occurrences(id,source_id,binding,path_key,relative_path,file_name,extension,format,size,
                modified_ticks,attributes,first_seen,last_seen,revision,last_job)
            SELECT printf('%032x',n),source_id,binding,'trial/'||n||'.png','trial/'||n||'.png',n||'.png',
                extension,format,size,modified_ticks,attributes,first_seen,last_seen,revision,last_job
            FROM seq CROSS JOIN occurrences WHERE row_id=1;
            """;
        Assert.Equal(60000, seed.ExecuteNonQuery());
        File.WriteAllText(Path.Combine(fixture.Catalogue, "workspace-settings.json"), """{"WelcomeCompleted":true,"Theme":"Light"}""");
    }

    [AcceptanceFact]
    public async Task Prepare_two_group_review_fixture()
    {
        var run = Guid.ParseExact(Environment.GetEnvironmentVariable("PHOTOARCHIVE_RC3_RUN")!, "N");
        using var fixture = new Fixture(preserve: true, acceptanceRun: run, scenario: "collections");
        var (source, files) = await CompletionDiscoveryTests.Seed(fixture);
        var store = fixture.Store;
        var picture = VisualFixtures.Encode(245, 165, VisualFixtures.Pattern);
        foreach (var name in new[] { "four", "five", "six" })
            File.WriteAllBytes(Path.Combine(fixture.Archive, name + ".png"), picture);
        var detector = new FaceTests.Detector();
        var comparison = new FacialEmbeddingTests.Provider([0, 1]);
        store.EnqueueProcessing(source, DescriptionJobTests.Scope() with { Folder = "" }, false, false, false, false,
            faces: true, faceProfile: detector.Profile, facial: true, facialProfile: comparison.Profile, people: true);
        var reads = new WindowsBinaryFiles(files);
        var worker = new ScanWorker(store, files, fixture.Clock, faces: new FaceWorker(store, files, reads, detector),
            facial: new FacialWorker(store, files, reads, comparison), people: new PeopleWorker(store));
        while (await worker.RunNextAsync()) { }
        var queue = store.PeopleQueue(ReviewFilter.AwaitingReview, 0, default);
        Assert.Equal((0L, 2L, 6L), (queue.Named, queue.Suggested, queue.Outstanding));
        File.WriteAllText(Path.Combine(fixture.Catalogue, "workspace-settings.json"), """{"WelcomeCompleted":true,"Theme":"Dark"}""");
        File.WriteAllLines(Path.Combine(fixture.Base, "before.txt"), DiscoveryTests.Snapshot(fixture.Archive));
    }

    [AcceptanceFact]
    public async Task Verify_installed_schema_upgrade_and_rollback_snapshot()
    {
        var run = Guid.ParseExact(Environment.GetEnvironmentVariable("PHOTOARCHIVE_RC3_RUN")!, "N");
        using var fixture = new Fixture(preserve: true, acceptanceRun: run, scenario: "gallery");
        var (source, files) = await CompletionDiscoveryTests.Seed(fixture);
        var store = fixture.Store;
        using var exif = new ExifToolProvider(Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL"));
        store.EnqueueMetadata(source, false);
        var worker = new ScanWorker(store, files, fixture.Clock, metadata:
            new MetadataWorker(store, store, files, new WindowsMetadataFiles(files), exif, fixture.Clock));
        while (await worker.RunNextAsync()) { }
        var photos = store.SearchPhotos(new()).Items;
        var face = store.IdentityFaces()[0];
        var person = store.SaveNamedPerson(new(Guid.NewGuid(), "Synthetic reviewer", []));
        store.ReviewFaces([new(face.Face, face.DecisionVersion)], person.Id);
        var photo = photos.Single(p => p.Id == face.Photograph);
        var place = store.SavePlace(new(Guid.NewGuid(), "Test park", null, null, [], new(0, 0), null, false, 0, 0, default, default));
        store.DecidePlaces(place.Id, [photo.Id], PlaceDecision.Confirmed);
        var occasion = store.SaveArchiveEvent(new(Guid.NewGuid(), "Test outing", "Activity", null, true));
        store.AssociatePhotosToEvent(occasion.Id, [(photo.Id, photo.Revision)]);
        var review = store.SaveReviewedDescription(new(photo.Id, photo.Revision, 0, "Morning", null, [], "human", fixture.Clock.GetUtcNow()));
        store.SaveReviewedDescription(review with { Title = "Afternoon" });
        var backupRoot = Directory.CreateDirectory(Path.Combine(fixture.Base, "backup")).FullName;
        var service = new ArchiveOperationService(store, fixture.Clock);
        var first = service.Preview(photo.Id, ArchiveOperationKind.Sidecar, backupRoot);
        store.DismissDraft(first.Id);
        service.Preview(photo.Id, ArchiveOperationKind.Sidecar, backupRoot);
        var pending = store.EnqueueProcessing(source, DescriptionJobTests.Scope() with { Folder = "" }, false, true, false, false);
        Assert.True(store.Control(pending, JobAction.Pause));
        var album = fixture.Store.SaveAlbum(new(Guid.NewGuid(), "Before upgrade"));
        fixture.Store.AddToAlbum(album.Id, photos);
        var before = DiscoveryTests.Snapshot(fixture.Archive);
        var workspace = Directory.CreateDirectory(Path.Combine(fixture.Base, "upgrade")).FullName;
        var databasePath = Path.Combine(workspace, "catalogue.sqlite");
        File.WriteAllText(Path.Combine(workspace, "workspace-settings.json"), """{"WelcomeCompleted":true}""");
        using (var original = fixture.Connect())
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = databasePath, Pooling = false }.ToString()))
        using (var command = connection.CreateCommand())
        {
            connection.Open();
            original.BackupDatabase(connection);
            command.CommandText = """
                ALTER TABLE processing_scope DROP COLUMN skipped_places;
                DROP TABLE person_covers;
                DROP TABLE processing_retry;
                DROP VIEW visual_members;
                CREATE VIEW visual_members AS SELECT i.row_id,i.id AS occurrence_id,i.file_name,i.relative_path,
                    i.source_id,s.name AS source_name,v.id AS run_id,v.visual_digest,v.binary_digest,v.perceptual,
                    v.width,v.height,v.protocol,CASE WHEN i.binding<>s.binding THEN 3
                    WHEN i.last_job<s.authoritative_job THEN 1 WHEN s.availability<>0 THEN 2 ELSE 0 END AS availability
                FROM visual_runs v JOIN visual_current c ON c.run_id=v.id JOIN occurrences i ON i.id=c.occurrence_id
                    JOIN sources s ON s.id=i.source_id WHERE v.status=1 AND v.revision=i.revision AND v.size=i.size;
                PRAGMA user_version=28;
                """;
            command.ExecuteNonQuery();
        }
        var executable = Environment.GetEnvironmentVariable("PHOTOARCHIVE_OCR_HOST")!;
        var info = new System.Diagnostics.ProcessStartInfo(executable) { UseShellExecute = false };
        info.ArgumentList.Add("--workspace");
        info.ArgumentList.Add(workspace);
        using var desktop = System.Diagnostics.Process.Start(info)!;
        try
        {
            var limit = System.Diagnostics.Stopwatch.StartNew();
            while (!desktop.HasExited && desktop.MainWindowHandle == IntPtr.Zero && limit.Elapsed < TimeSpan.FromSeconds(30))
            {
                await Task.Delay(200);
                desktop.Refresh();
            }
            Assert.NotEqual(IntPtr.Zero, desktop.MainWindowHandle);
            Assert.True(desktop.CloseMainWindow());
            var script = Path.GetFullPath(Path.Combine(Fixture.FixtureRoot, "..", "..", "tools", "rc2", "Confirm-Quit.ps1"));
            var confirm = new System.Diagnostics.ProcessStartInfo("powershell.exe")
                { UseShellExecute = false, CreateNoWindow = true };
            foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-DesktopId", desktop.Id.ToString() })
                confirm.ArgumentList.Add(arg);
            using var confirmation = System.Diagnostics.Process.Start(confirm)!;
            Assert.True(confirmation.WaitForExit(20000));
            Assert.Equal(0, confirmation.ExitCode);
            Assert.True(desktop.WaitForExit(15000));
            Assert.Equal(0, desktop.ExitCode);
        }
        finally
        {
            if (!desktop.HasExited) desktop.Kill(entireProcessTree: true);
        }
        var backup = Assert.Single(Directory.GetFiles(Path.Combine(workspace, "migration-backups"),
            "catalogue-schema-28-before-31-*.sqlite"));
        var restored = Path.Combine(Directory.CreateDirectory(Path.Combine(fixture.Base, "rollback")).FullName, "catalogue.sqlite");
        File.Copy(backup, restored);
        Assert.Equal(Hash(backup), Hash(restored));
        foreach (var (database, expected) in new[] { (databasePath, 31L), (restored, 28L) })
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA quick_check";
            Assert.Equal("ok", command.ExecuteScalar());
            command.CommandText = "PRAGMA user_version";
            Assert.Equal(expected, command.ExecuteScalar());
            command.CommandText = "SELECT count(*) FROM album_members";
            Assert.Equal((long)photos.Count, command.ExecuteScalar());
            command.CommandText = "PRAGMA foreign_key_check";
            Assert.Null(command.ExecuteScalar());
            command.CommandText = "ATTACH DATABASE $seed AS seed";
            command.Parameters.AddWithValue("$seed", Path.Combine(fixture.Catalogue, "catalogue.sqlite"));
            command.ExecuteNonQuery();
            foreach (var table in new[] { "sources", "occurrences", "identity_reviews", "identity_current", "saved_places",
                "saved_place_associations", "archive_events", "event_members", "album_members", "description_reviews",
                "archive_operations", "archive_operation_steps", "archive_operation_history", "jobs" })
            {
                command.CommandText = $"SELECT count(*) FROM main.{table}";
                Assert.True((long)command.ExecuteScalar()! > 0, table);
                command.CommandText = $"SELECT * FROM main.{table} EXCEPT SELECT * FROM seed.{table}";
                Assert.Null(command.ExecuteScalar());
                command.CommandText = $"SELECT * FROM seed.{table} EXCEPT SELECT * FROM main.{table}";
                Assert.Null(command.ExecuteScalar());
            }
        }
        Assert.Equal(before, DiscoveryTests.Snapshot(fixture.Archive));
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
    public void Verify_review_and_recovery_catalogues()
    {
        if (!Guid.TryParseExact(Environment.GetEnvironmentVariable("PHOTOARCHIVE_REVIEW_RUN"), "N", out var run) ||
            run.ToString("N") != Environment.GetEnvironmentVariable("PHOTOARCHIVE_RC3_RUN")) return;
        using var review = OpenReadOnly(AcceptanceDirectory("collections"));
        using var recovery = OpenReadOnly(AcceptanceDirectory("recovery"));
        static object? Scalar(SqliteConnection connection, string query)
        {
            using var command = connection.CreateCommand();
            command.CommandText = query;
            return command.ExecuteScalar();
        }
        Assert.Equal("ok", Scalar(review, "PRAGMA quick_check"));
        Assert.Equal("ok", Scalar(recovery, "PRAGMA quick_check"));
        Assert.Equal(1L, Scalar(review, "SELECT count(*) FROM description_reviews"));
        Assert.Equal(1L, Scalar(review, """
            SELECT count(*) FROM description_reviews r
            JOIN identity_current i ON i.occurrence=r.occurrence
            JOIN identity_reviews h ON h.id=i.review
            JOIN named_people p ON p.id=h.person
            JOIN event_members m ON m.occurrence=r.occurrence
            JOIN archive_events e ON e.id=m.event_id
            JOIN album_members a ON a.occurrence=r.occurrence
            WHERE r.title='Rowan at the park' AND r.description='Park visit' AND r.keywords='["portrait"]'
              AND p.name='Rowan' AND h.rejected=0 AND e.name='Park visit' AND m.decision=1
            """));
        Assert.Equal(3L, Scalar(review, "SELECT count(*) FROM album_members"));
        Assert.Equal(1L, Scalar(review, "SELECT count(*) FROM archive_operations WHERE state=0"));
        Assert.Equal(0L, Scalar(review, "SELECT count(*) FROM archive_operation_steps WHERE complete<>0 OR stage IS NOT NULL"));
        Assert.Equal(1L, Scalar(recovery, "SELECT count(*) FROM archive_operations WHERE state=5"));
        Assert.Equal(4L, Scalar(recovery, "SELECT count(DISTINCT state) FROM archive_operation_history WHERE state IN (3,4,5,6)"));
        Assert.Equal(1L, Scalar(recovery, "SELECT count(*) FROM description_reviews WHERE title='Recovered title' AND rejected=0"));
        Assert.Equal(1L, Scalar(recovery, "SELECT count(*) FROM occurrences WHERE relative_path='interrupted.jpg' AND revision=1"));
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
        Assert.Equal(0L, Scalar("""
            SELECT count(*) FROM archive_operation_steps s JOIN archive_operations o ON o.id=s.operation
            WHERE (o.state=4 AND s.complete=0) OR (o.state=0 AND (s.complete<>0 OR s.stage IS NOT NULL)) OR o.state NOT IN(0,4)
            """));
        Assert.Equal(1L, Scalar("SELECT count(*) FROM archive_operation_steps WHERE role='backup' AND complete=1"));
        Assert.Equal(1L, Scalar("SELECT count(*) FROM archive_operation_steps WHERE role='sidecar' AND complete=1"));
    }
}
