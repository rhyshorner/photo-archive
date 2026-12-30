using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.VisualIdentity;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class BrowsingTests
{
    [Fact]
    public async Task Bounded_pages_keep_stable_occurrences_at_large_offsets()
    {
        using var fixture = new Fixture();
        for (var n = 0; n < 1201; n++) fixture.Put($"Walk-{n:0000}.jpg", "synthetic");
        var files = new WindowsArchiveFileSystem();
        var source = fixture.Service(files).Register(fixture.Archive, "Walks");
        await BinaryIdentityTests.Scan(fixture.Store, fixture.Worker(files), source.Id);
        var query = new PhotoQuery(Text: "Walk", Size: 100, Sort: PhotoSort.Name);
        var seen = new HashSet<Guid>();
        for (var page = 0; page <= 12; page++)
        {
            var result = fixture.Store.SearchPhotos(query with { Offset = page * 100 });
            Assert.Equal(page < 12, result.More);
            Assert.Equal(page < 12 ? 100 : 1, result.Items.Count);
            foreach (var photo in result.Items) Assert.True(seen.Add(photo.Id));
        }
        Assert.Equal(1201, seen.Count);
        Assert.Empty(fixture.Store.SearchPhotos(query with { Offset = 1_000_000 }).Items);
        Assert.Throws<OperationCanceledException>(() => fixture.Store.SearchPhotos(query, cancellation: new(true)));
    }

    [Fact]
    public async Task Opt_in_browsing_workspace()
    {
        if (!Guid.TryParseExact(Environment.GetEnvironmentVariable("PHOTOARCHIVE_BROWSE_RUN"), "N", out var run)) return;
        using var fixture = new Fixture(preserve: true, acceptanceRun: run, scenario: "gallery");
        var store = fixture.Store;
        var files = new WindowsArchiveFileSystem();
        var other = Directory.CreateDirectory(Path.Combine(fixture.Base, "second")).FullName;
        foreach (var id in new[] { "cat", "road-car", "mountains", "food-plate" })
        {
            using var stream = PhotoArchive.AiEvaluation.Fixtures.Create(PhotoArchive.AiEvaluation.Fixtures.All.Single(f => f.Id == id));
            File.WriteAllBytes(Path.Combine(fixture.Archive, id + ".png"), stream.ToArray());
        }
        var photo = Path.Combine(fixture.Archive, "cat.png");
        File.Copy(photo, Path.Combine(other, "copy.png"));
        File.WriteAllText(photo + ".xmp", "Synthetic companion");
        using (var image = SkiaSharp.SKBitmap.Decode(photo))
        {
            image.SetPixel(1, 1, SkiaSharp.SKColors.White);
            using var changed = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(fixture.Archive, "variant.png"), changed.ToArray());
        }
        fixture.Put("broken.jpg", "Synthetic malformed image");
        var folder = Directory.CreateDirectory(Path.Combine(fixture.Archive, "Summer")).FullName;
        for (var n = 0; n < 128; n++) File.Copy(photo, Path.Combine(folder, $"Walk-{n:000}.png"));
        File.WriteAllLines(Path.Combine(fixture.Base, "before.txt"), DiscoveryTests.Snapshot(fixture.Archive).Concat(DiscoveryTests.Snapshot(other)));
        var source = fixture.Service(files).Register(fixture.Archive, "Holiday photos");
        var second = fixture.Service(files).Register(other, "Second source");
        using var provider = new ClipSemanticProvider(ClipSemanticProvider.ConfiguredFolder!);
        var reads = new WindowsBinaryFiles(files);
        var worker = new ScanWorker(store, files, fixture.Clock,
            binary: new BinaryWorker(store, store, files, reads),
            visual: new VisualWorker(store, store, files, reads, new SkiaImageDecoder(store.VisualPolicy)),
            semantic: new SemanticWorker(store, files, reads, provider));
        await BinaryIdentityTests.Scan(store, worker, source.Id);
        await BinaryIdentityTests.Scan(store, worker, second.Id);
        var scope = DescriptionJobTests.Scope() with { Folder = "", Recursive = false };
        store.EnqueueProcessing(source.Id, scope, true, false, false, false, discover: false);
        var lease = store.Claim(ScanWorker.LeaseDuration)!;
        while (store.NextMetadata(lease) is { } target)
        {
            var cat = target.FileName == "cat.png";
            var record = TemporalLocationTests.Record(target.Id, 0, cat);
            using var image = SkiaSharp.SKBitmap.Decode(Path.Combine(fixture.Archive, target.FileName));
            var projection = record.Projection with
            {
                CaptureDate = cat ? "2025-10-01" : "2026-12-18", Camera = cat ? "Camera A" : "Camera B",
                Format = image is null ? null : "PNG", Width = image?.Width, Height = image?.Height
            };
            Assert.True(store.CheckpointMetadata(lease, target, "synthetic", record with { Projection = projection, Assertions = [] }));
        }
        Assert.True(store.Finish(lease, false, null));
        store.EnqueueProcessing(source.Id, scope, false, true, true, false, embeddings: true, semanticSpace: provider.Space, discover: false);
        store.EnqueueProcessing(second.Id, scope, false, true, true, false, discover: false);
        while (await worker.RunNextAsync()) { }
        Assert.Equal(135, store.GetOverview().Candidates);
        var reference = Assert.Single(store.SearchPhotos(new(Path: "cat.png")).Items);
        Assert.Contains(store.Similar(reference.Id, CanonicalPixels.DefaultRadius).Items, item => item.Name == "variant.png");
        var coverage = store.SemanticCoverage(provider.Space);
        Assert.True(coverage.Indexed > 0 && coverage.Missing > 0);
        Assert.Equal(135, coverage.Indexed + coverage.Missing);
        store.SaveAlbum(new(Guid.NewGuid(), "Day trips", Description: "Private note"));
        store.SaveArchiveEvent(new(Guid.NewGuid(), "Hill day", "Holiday", Confirmed: true));
        File.WriteAllText(Path.Combine(fixture.Catalogue, "workspace-settings.json"),
            System.Text.Json.JsonSerializer.Serialize(new { Theme = "Dark", WelcomeCompleted = true }));
    }
}
