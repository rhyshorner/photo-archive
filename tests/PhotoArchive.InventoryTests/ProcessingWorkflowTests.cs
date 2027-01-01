using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.Metadata;
using PhotoArchive.Infrastructure.VisualIdentity;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class ProcessingWorkflowTests
{
    [Fact]
    public async Task Discovery_scope_location_coverage_and_mixed_results_keep_distinct_photographs()
    {
        var desktop = Guid.TryParseExact(Environment.GetEnvironmentVariable("PHOTOARCHIVE_FEEDBACK_RUN"), "N", out var run);
        using var fixture = new Fixture(preserve: desktop, acceptanceRun: desktop ? run : null, scenario: "feedback");
        var store = fixture.Store;
        var files = new WindowsArchiveFileSystem();
        var jpeg = VisualFixtures.Encode(96, 72, VisualFixtures.Pattern, SkiaSharp.SKEncodedImageFormat.Jpeg);
        Directory.CreateDirectory(Path.Combine(fixture.Archive, "Summer"));
        foreach (var name in new[] { "Beach", "Harbour", "Park" })
            File.WriteAllBytes(Path.Combine(fixture.Archive, name + ".jpg"), jpeg);
        File.WriteAllBytes(Path.Combine(fixture.Archive, "Drawing.png"), VisualFixtures.Encode(160, 120, VisualFixtures.Pattern));
        File.WriteAllBytes(Path.Combine(fixture.Archive, "Truncated.jpg"), jpeg[..60]);
        File.WriteAllText(Path.Combine(fixture.Archive, "Unsupported.tif"), "Synthetic unsupported input");
        File.WriteAllText(Path.Combine(fixture.Archive, "Drawing.png.xmp"), "Synthetic companion");
        for (var index = 0; index < 129; index++)
            File.WriteAllBytes(Path.Combine(fixture.Archive, "Summer", $"Walk-{index}.jpg"), jpeg);
        var before = DiscoveryTests.Snapshot(fixture.Archive);
        var source = fixture.Service(files).Register(fixture.Archive, "Holiday photos");
        Assert.Null(store.LastDiscovery(source));
        store.Enqueue(source.Id);
        Assert.True(await fixture.Worker(files).RunNextAsync());
        Assert.Equal(("", true), store.LastDiscovery(source));
        Assert.Equal(6, store.ProcessingCoverage(source, "", false).Known);
        Assert.Equal(135, store.ProcessingCoverage(source, "", true).Known);
        var scope = DescriptionJobTests.Scope() with { Folder = "", Recursive = false };
        store.EnqueueProcessing(source.Id, scope, true, false, false, false, discover: false);
        var lease = store.Claim(ScanWorker.LeaseDuration)!;
        while (store.NextMetadata(lease) is { } target)
        {
            var record = TemporalLocationTests.Record(target.Id, 0, target.FileName is "Beach.jpg" or "Harbour.jpg");
            if (target.FileName == "Harbour.jpg") record = record with { Evidence = record.Evidence.Take(4).ToArray() };
            Assert.True(store.CheckpointMetadata(lease, target, "synthetic", record with { Assertions = [] }));
        }
        Assert.True(store.Finish(lease, false, null));
        var locations = store.LocationCoverage(null);
        Assert.Equal(1, locations[LocationScope.Recorded]);
        Assert.Equal(1, locations[LocationScope.UnsupportedCoordinates]);
        Assert.Equal(4, locations[LocationScope.Missing]);
        Assert.Equal(129, locations[LocationScope.Unprocessed]);
        Assert.Equal("Harbour.jpg", Assert.Single(store.SearchPhotos(new(Location: LocationScope.UnsupportedCoordinates)).Items).Name);
        if (desktop)
        {
            var beach = store.SearchPhotos(new(Location: LocationScope.Recorded)).Items.Single();
            store.SaveReviewedDescription(new(beach.Id, beach.Revision, 0, "Morning walk", "A day at the beach",
                ["summer"], "human", fixture.Clock.GetUtcNow()));
            var backup = Directory.CreateDirectory(Path.Combine(fixture.Base, "backup")).FullName;
            File.WriteAllText(Path.Combine(fixture.Catalogue, "workspace-settings.json"),
                System.Text.Json.JsonSerializer.Serialize(new { Theme = "Dark", WelcomeCompleted = true, DefaultBackup = backup }));
            File.WriteAllLines(Path.Combine(fixture.Base, "before.txt"), before);
            return;
        }
        var job = store.EnqueueProcessing(source.Id, scope, false, true, true, false);
        var reads = new WindowsBinaryFiles(files);
        var worker = new ScanWorker(store, files, fixture.Clock,
            binary: new BinaryWorker(store, store, files, reads),
            visual: new VisualWorker(store, store, files, reads, new SkiaImageDecoder(store.VisualPolicy)));
        while (await worker.RunNextAsync()) { }
        Assert.Equal(("", false), store.LastDiscovery(source));
        Assert.Equal((4L, 2L, 0L), store.IdentifiedResults(job));
        Assert.Equal((6L, 0L, 0L), store.CurrentScope(store.ProcessingActivities().First()));
        Assert.Equal(1, store.MalformedVisualInputs(store.ProcessingJobs(job).Single(s => s.Kind == JobKind.Visual).Id));
        var affected = store.SearchPhotos(new(AffectedWorkflow: job)).Items;
        Assert.Equal(2, affected.Count);
        Assert.All(affected, hit => Assert.False(string.IsNullOrEmpty(hit.ProcessingIssue)));
        var retry = store.EnqueueProcessing(source.Id, scope, false, false, true, false, discover: false, retryWorkflow: job);
        using (var reopened = new SqliteCatalogue(fixture.Catalogue, fixture.Clock))
        {
            var retryWorker = new ScanWorker(reopened, files, fixture.Clock,
                visual: new VisualWorker(reopened, reopened, files, reads, SkiaImageDecoder.ForAnalysis(reopened.VisualPolicy)));
            while (await retryWorker.RunNextAsync()) { }
            var result = reopened.Job(retry);
            Assert.Equal((0L, 0L, 1L, 1L), (result.Candidates, result.Skipped, result.Errors, result.Unsupported));
            Assert.Equal(2, reopened.SearchPhotos(new(AffectedWorkflow: retry)).Items.Count);
        }
        Assert.Equal(before, DiscoveryTests.Snapshot(fixture.Archive));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    public async Task Active_stage_and_cursor_share_a_snapshot_across_pause_and_transition(int count)
    {
        using var fixture = new Fixture();
        for (var i = 0; i < count; i++) fixture.Put($"{i}.jpg");
        var files = new WindowsArchiveFileSystem();
        var source = fixture.Service(files).Register(fixture.Archive, "Synthetic");
        var store = fixture.Store;
        var id = store.EnqueueProcessing(source.Id, DescriptionJobTests.Scope() with { Folder = "" },
            true, true, false, false);
        ProcessingActivity Read() => Assert.Single(store.ProcessingActivities(includeProgress: true));
        Assert.Null(Read().Progress);
        var discovery = store.Claim(ScanWorker.LeaseDuration)!;
        Assert.Null(Read().Progress);
        store.Release(discovery);
        Assert.True(await fixture.Worker(files).RunNextAsync());
        var lease = store.Claim(ScanWorker.LeaseDuration)!;
        Assert.Equal(JobKind.Metadata, lease.Kind);
        for (var done = 0; done <= count; done++)
        {
            for (var refresh = 0; refresh < 3; refresh++)
            {
                var snapshot = Read();
                Assert.Equal(((long)done, (long)count), snapshot.Progress);
                Assert.Equal(lease.JobId, Assert.Single(snapshot.Stages, s => s.State == JobState.Running).Id);
                Assert.Single(snapshot.Stages, s => s.State == JobState.Completed);
            }
            if (done == count) break;
            var target = store.NextMetadata(lease)!;
            var record = TemporalLocationTests.Record(target.Id, 0, false) with { Assertions = [] };
            Assert.True(store.CheckpointMetadata(lease, target, "synthetic", record));
            if (done == 0)
            {
                Assert.True(store.Control(id, JobAction.Pause));
                Assert.Null(Read().Progress);
                Assert.True(store.Control(id, JobAction.Resume));
                Assert.Null(Read().Progress);
                lease = store.Claim(ScanWorker.LeaseDuration)!;
            }
        }
        Assert.True(store.Finish(lease, false, null));
        Assert.Null(Read().Progress);
        var next = store.Claim(ScanWorker.LeaseDuration)!;
        Assert.Equal(JobKind.Binary, next.Kind);
        Assert.Equal((0L, (long)count), Read().Progress);
        Assert.True(store.Control(id, JobAction.Cancel));
        Assert.Null(Read().Progress);
        Assert.False(store.Finish(next, false, null));
    }

    [Fact]
    public async Task Scoped_progress_and_interrupted_workflow_survive_reopen()
    {
        using var fixture = new Fixture();
        fixture.Put("one.jpg");
        fixture.Put("other/two.jpg");
        var files = new WindowsArchiveFileSystem();
        var source = fixture.Service(files).Register(fixture.Archive, "Synthetic");
        var scope = new DescriptionScope("", false, false, new("unused", "1", "local", "unused", "unused", "", null, 0, false), new());
        var store = fixture.Store;
        var id = store.EnqueueProcessing(source.Id, scope, false, true, false, false, events: true, skippedPlaces: true);
        Assert.Throws<InventoryPolicyException>(() => store.EnqueueProcessing(source.Id, scope, true, false, false, false));
        Assert.True(await fixture.Worker(files).RunNextAsync());
        Assert.Equal(1, store.ProcessingCoverage(source, "", false).Known);
        Assert.Equal(1, store.ProcessingResultCount(store.Job(id)));
        var lease = store.Claim(ScanWorker.LeaseDuration)!;
        Assert.Equal(JobKind.Binary, lease.Kind);
        Assert.Equal((0L, 1L), store.ProcessingProgress(store.Job(lease.JobId)));
        var running = Assert.Single(store.ProcessingActivities(includeProgress: true));
        Assert.Equal((0L, 1L), running.Progress);
        Assert.True(running.SkippedPlaces);
        Assert.DoesNotContain(running.Stages, s => s.Kind == JobKind.SavedPlaces);
        Assert.True(store.Fail(lease, "BinaryReadFailure"));
        Assert.Null(store.ProcessingProgress(store.Job(lease.JobId)));
        Assert.Equal((0L, 1L), store.ProcessingTargetCounts(store.Job(lease.JobId)));
        using var reopened = new SqliteCatalogue(fixture.Catalogue, fixture.Clock);
        var job = Assert.Single(reopened.ProcessingActivities());
        Assert.Equal("Awaiting attention", job.Outcome);
        Assert.True(job.SkippedPlaces);
        Assert.Null(job.Progress);
        Assert.Equal(JobKind.EventDiscovery, job.Stages[^1].Kind);
        Assert.Null(reopened.Claim(ScanWorker.LeaseDuration));
        Assert.True(reopened.Control(id, JobAction.Cancel));
        Assert.Equal("Interrupted", Assert.Single(reopened.ProcessingActivities()).Outcome);
        Assert.Throws<InventoryPolicyException>(() => store.EnqueueProcessing(source.Id, scope, true, false, false, false, expectedBinding: source.Binding + 1));
    }

    [Theory]
    [InlineData(false, 3)]
    [InlineData(true, 5)]
    public async Task All_stages_obey_scope_and_preserve_outside_inventory(bool recursive, int expected)
        => await Run(recursive, expected, false);

    [ApprovedLocalRuntimeFact]
    public async Task Real_inference_through_unified_workflow() => await Run(false, 3, true);

    [ApprovedLocalRuntimeFact]
    public async Task Real_inference_with_camera_style_jpeg_trailers() => await Run(false, 3, true, true);

    private static async Task Run(bool recursive, int expected, bool real, bool jpegTrailer = false)
    {
        using var fixture = new Fixture(preserve: real);
        Directory.CreateDirectory(Path.Combine(fixture.Archive, "selected/nested"));
        var extension = jpegTrailer ? "jpg" : "png";
        for (var i = 0; i < 5; i++)
        {
            var encoded = VisualFixtures.Encode(32, 24, VisualFixtures.Pattern,
                jpegTrailer ? SkiaSharp.SKEncodedImageFormat.Jpeg : SkiaSharp.SKEncodedImageFormat.Png);
            var bytes = jpegTrailer ? encoded.Concat(Enumerable.Repeat((byte)0x41, 267)).ToArray() : encoded;
            File.WriteAllBytes(Path.Combine(fixture.Archive, i < 3 ? $"selected/{i}.{extension}" : $"selected/nested/{i}.{extension}"), bytes);
        }
        File.WriteAllBytes(Path.Combine(fixture.Archive, "outside.png"), VisualFixtures.Encode(16, 16, VisualFixtures.Pattern));
        File.WriteAllText(Path.Combine(fixture.Archive, $"selected/0.{extension}.xmp"), "synthetic companion");
        var before = DiscoveryTests.Snapshot(fixture.Archive);
        var files = new WindowsArchiveFileSystem();
        var source = fixture.Service(files).Register(fixture.Archive, "Workflow synthetic");
        fixture.Store.Enqueue(source.Id);
        await fixture.Worker(files).RunNextAsync();
        using var provider = AiRuntimeIntegrationTests.OpenApprovedProvider();
        var model = real ? (await provider.InspectAsync("qwen3-vl:4b-instruct-q4_K_M", default)).Model! :
            new LocalModel("unused", "1", "ollama", "unused", "unused:unused", new string('0',64), null, 0, true);
        var scope = new DescriptionScope("selected", recursive, false, model, new());
        var job = fixture.Store.EnqueueProcessing(source.Id, scope, true, true, true, real);
        Assert.True(fixture.Store.Control(job, JobAction.Pause));
        Assert.All(fixture.Store.ProcessingJobs(job), stage => Assert.Equal(JobState.Paused, stage.State));
        fixture.Store.Control(job, JobAction.Resume);
        var reads = new WindowsBinaryFiles(files);
        using var exifTool = real ? new ExifToolProvider(Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL")) : null;
        var worker = new ScanWorker(fixture.Store, files, fixture.Clock,
            metadata: new MetadataWorker(fixture.Store, fixture.Store, files, new WindowsMetadataFiles(files),
                (IMetadataProvider?)exifTool ?? new EmptyMetadata(), fixture.Clock),
            binary: new BinaryWorker(fixture.Store, fixture.Store, files, reads),
            visual: new VisualWorker(fixture.Store, fixture.Store, files, reads, new SkiaImageDecoder(fixture.Store.VisualPolicy)),
            description: new DescriptionWorker(fixture.Store, files, reads, provider));
        Assert.True(await worker.RunNextAsync());
        using (var reopened = new SqliteCatalogue(fixture.Catalogue, fixture.Clock))
        {
            Assert.Equal(JobState.Completed, reopened.ProcessingJobs(job)[0].State);
            var next = reopened.Claim(ScanWorker.LeaseDuration)!;
            Assert.Equal(JobKind.Metadata, next.Kind);
            reopened.Release(next);
        }
        while (await worker.RunNextAsync()) { }
        Assert.All(fixture.Store.ProcessingJobs(job), stage => Assert.Equal(JobState.Completed, stage.State));
        var inventory = fixture.Store.GetInventory(new InventoryFilter()).Items;
        Assert.Equal(6, inventory.Count);
        Assert.All(inventory, item => Assert.Equal(FileAvailability.Present, item.Availability));
        Assert.Equal(expected, inventory.Count(item => item.FingerprintStatus == BinaryStatus.Verified));
        Assert.Equal(expected, inventory.Count(item => item.VisualState == VisualStatus.Complete));
        Assert.Equal(expected, inventory.Count(item => fixture.Store.ReadMetadata(item.Id) is not null));
        if (real) Assert.Equal(expected, inventory.Count(item => fixture.Store.ReadDescription(item.Id) is not null));
        foreach (var stage in fixture.Store.ProcessingJobs(job).Where(s => s.Kind != JobKind.Inventory))
            Assert.Equal(((long)expected, (long)expected), fixture.Store.ProcessingTargetCounts(stage));
        Assert.Equal(before, DiscoveryTests.Snapshot(fixture.Archive));
        Assert.Equal(1, fixture.Store.ProcessingResultCount(fixture.Store.ProcessingJobs(job).Single(s => s.Kind == JobKind.Binary)));
        job = fixture.Store.EnqueueProcessing(source.Id, scope, false, true, false, false, discover: false);
        Assert.Single(fixture.Store.ProcessingJobs(job));
        await worker.RunNextAsync();
        Assert.Equal(expected, fixture.Store.Job(job).Skipped);
        Assert.Equal(0, fixture.Store.ProcessingResultCount(fixture.Store.Job(job)));
        Assert.Equal(1, fixture.Store.BinaryCounts().Groups);
        Assert.Equal(("selected", recursive), fixture.Store.LastDiscovery(source));
        var coverage = fixture.Store.ProcessingCoverage(source, "selected", recursive);
        Assert.Equal(expected, coverage.Known);
        Assert.Equal(expected, coverage.Binary);
        Assert.Equal(expected, coverage.Visual);
        job = fixture.Store.EnqueueProcessing(source.Id, scope, false, true, false, false);
        fixture.Store.Control(job, JobAction.Cancel);
        Assert.All(fixture.Store.ProcessingJobs(job), stage => Assert.Equal(JobState.Cancelled, stage.State));
        Assert.False(await worker.RunNextAsync());
    }

    private sealed class EmptyMetadata : IMetadataProvider
    {
        public Task<MetadataProviderInfo> IdentifyAsync(CancellationToken cancellation) => Task.FromResult(new MetadataProviderInfo("synthetic", "1", ""));
        public Task<ProviderRead> ReadAsync(string absolutePath, CancellationToken cancellation) => Task.FromResult(new ProviderRead([]));
    }
}
