using PhotoArchive.Application.AiExperiments;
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
        using var provider = new OllamaDescriptionProvider();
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
        Assert.Equal(before, DiscoveryTests.Snapshot(fixture.Archive));
        job = fixture.Store.EnqueueProcessing(source.Id, scope, false, true, false, false, discover: false);
        Assert.Single(fixture.Store.ProcessingJobs(job));
        await worker.RunNextAsync();
        Assert.Equal(expected, fixture.Store.Job(job).Skipped);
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
