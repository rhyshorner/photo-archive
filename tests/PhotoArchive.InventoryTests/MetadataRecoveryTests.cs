using System.Diagnostics;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.Metadata;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class MetadataRecoveryTests
{
    [Fact]
    public async Task Metadata_checkpoint_is_atomic_and_an_expired_lease_cannot_publish()
    {
        using var fixture = new Fixture();
        var windows = new WindowsArchiveFileSystem();
        fixture.Put("fixture.jpg");
        var source = fixture.Service(windows).Register(fixture.Archive, "Synthetic");
        fixture.Store.Enqueue(source.Id);
        await fixture.Worker(windows).RunNextAsync();
        var job = fixture.Store.EnqueueMetadata(source.Id, false);
        var old = fixture.Store.Claim(ScanWorker.LeaseDuration)!;
        var target = fixture.Store.NextMetadata(old)!;
        var files = new WindowsMetadataFiles(windows);
        var inputs = files.Observe(source.Evidence, target);
        var provider = new MetadataTests.ProviderDouble();
        var result = MetadataNormalizer.Normalize(target, await provider.IdentifyAsync(default), inputs,
            await provider.ReadAsync("fixture", default), [], fixture.Clock.GetUtcNow());
        using (var connection = fixture.Connect())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TRIGGER test_metadata_rollback BEFORE INSERT ON metadata_current
                BEGIN SELECT RAISE(ABORT,'synthetic checkpoint failure'); END;
                """;
            command.ExecuteNonQuery();
            Assert.Throws<SqliteException>(() => fixture.Store.CheckpointMetadata(old, target, inputs.Key, result));
            command.CommandText = "SELECT COUNT(*) FROM metadata_runs";
            Assert.Equal(0L, command.ExecuteScalar());
            command.CommandText = "DROP TRIGGER test_metadata_rollback";
            command.ExecuteNonQuery();
        }
        Assert.Equal(target, fixture.Store.NextMetadata(old));
        fixture.Clock.Advance(ScanWorker.LeaseDuration + TimeSpan.FromSeconds(1));
        using var reopened = new SqliteCatalogue(fixture.Catalogue, fixture.Clock);
        var recovered = reopened.Claim(ScanWorker.LeaseDuration)!;
        Assert.True(recovered.Recovered);
        Assert.False(fixture.Store.CheckpointMetadata(old, target, inputs.Key, result));
        Assert.True(reopened.CheckpointMetadata(recovered, target, inputs.Key, result));
        Assert.True(reopened.CheckpointMetadata(recovered, target, inputs.Key, result));
        Assert.True(reopened.Finish(recovered, false, null));
        Assert.Equal(1, reopened.Job(job).Candidates);
        Assert.NotNull(reopened.ReadMetadata(target.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Changed_image_or_sidecar_during_extraction_is_stale(bool image)
    {
        using var fixture = new Fixture();
        var files = new FakeArchive(fixture.Archive);
        files.Entries[""] = [FakeArchive.File("fixture.jpg")];
        var source = fixture.Service(files).Register(fixture.Archive, "Archive");
        fixture.Store.Enqueue(source.Id);
        await fixture.Worker(files).RunNextAsync();
        var observed = new FileDouble();
        var provider = new MetadataTests.ProviderDouble
        {
            OnRead = () =>
            {
                if (image) observed.ImageIdentity = "replacement";
                else observed.SidecarVersion = 2;
                return ExifToolProvider.Parse("""[{"File:ID-FileType:FileType":"JPEG"}]""");
            }
        };
        var id = fixture.Store.EnqueueMetadata(source.Id, false);
        var worker = new ScanWorker(fixture.Store, files, fixture.Clock, metadata:
            new MetadataWorker(fixture.Store, fixture.Store, files, observed, provider, fixture.Clock));
        await worker.RunNextAsync();
        Assert.Equal("StaleInput", fixture.Store.Job(id).LastError);
        var item = Assert.Single(fixture.Store.GetInventory(new InventoryFilter()).Items);
        Assert.Equal(MetadataStatus.Stale, item.MetadataState);
        Assert.Null(fixture.Store.ReadMetadata(item.Id));
    }

    [Fact]
    public async Task Metadata_jobs_share_controls_recovery_and_source_waiting()
    {
        using var fixture = new Fixture();
        var files = new FakeArchive(fixture.Archive);
        files.Entries[""] = [FakeArchive.File("fixture.jpg")];
        var source = fixture.Service(files).Register(fixture.Archive, "Archive");
        fixture.Store.Enqueue(source.Id);
        await fixture.Worker(files).RunNextAsync();
        var provider = new MetadataTests.ProviderDouble();
        var metadata = new MetadataWorker(fixture.Store, fixture.Store, files, new FileDouble(), provider, fixture.Clock);
        var events = new List<OperationEvent>();
        var worker = new ScanWorker(fixture.Store, files, fixture.Clock, events.Add, metadata);
        var id = fixture.Store.EnqueueMetadata(source.Id, false);
        Assert.True(fixture.Store.Control(id, JobAction.Pause));
        Assert.False(await worker.RunNextAsync());
        Assert.True(fixture.Store.Control(id, JobAction.Resume));
        files.Status = SourceAvailability.Offline;
        await worker.RunNextAsync();
        Assert.Equal(JobState.Waiting, fixture.Store.Job(id).State);
        files.Status = SourceAvailability.Available;
        fixture.Service(files).Refresh(source.Id);
        provider.OnRead = () => throw new ArchiveReadException("ProviderTimeout", true);
        await worker.RunNextAsync();
        Assert.Equal(JobState.Waiting, fixture.Store.Job(id).State);
        Assert.Equal("ProviderTimeout", fixture.Store.Job(id).LastError);
        provider.OnRead = null;
        Assert.True(fixture.Store.Control(id, JobAction.Resume));
        await worker.RunNextAsync();
        Assert.Equal(JobState.Completed, fixture.Store.Job(id).State);
        var cancelled = fixture.Store.EnqueueMetadata(source.Id, true);
        Assert.True(fixture.Store.Control(cancelled, JobAction.Cancel));
        Assert.False(await worker.RunNextAsync());
        Assert.Equal(JobState.Cancelled, fixture.Store.Job(cancelled).State);
        Assert.DoesNotContain("fixture.jpg", System.Text.Json.JsonSerializer.Serialize(events), StringComparison.Ordinal);
    }

    [ExifToolFact]
    public async Task ExifTool_process_restarts_and_timeout_is_bounded()
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Archive, "fixture.jpg");
        File.WriteAllBytes(path, MetadataFixtures.PlainJpeg);
        var exe = Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL")!;
        using var provider = new ExifToolProvider(exe);
        Assert.False((await provider.ReadAsync(path, default)).Failed);
        using (var child = Process.GetProcessById(provider.ProcessId!.Value))
        {
            child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync();
        }
        Assert.False((await provider.ReadAsync(path, default)).Failed);
        using var shortDeadline = new ExifToolProvider(exe, timeout: TimeSpan.FromMilliseconds(1));
        var failed = await Assert.ThrowsAsync<ArchiveReadException>(() => shortDeadline.ReadAsync(path, default));
        Assert.Equal("ProviderTimeout", failed.Category);
        Assert.Null(shortDeadline.ProcessId);
        var pathWithProtocolDelimiter = path + "\n-execute42";
        var unsafePath = await Assert.ThrowsAsync<ArchiveReadException>(() => provider.ReadAsync(pathWithProtocolDelimiter, default));
        Assert.Equal("UnsafeProviderPath", unsafePath.Category);
    }

    private sealed class FileDouble : IMetadataFiles
    {
        public string ImageIdentity { get; set; } = "fixture-image";
        public int SidecarVersion { get; set; } = 1;

        public MetadataInputs Observe(RootEvidence root, MetadataTarget target) => new(
            new FileStamp(target.RelativePath, ImageIdentity, target.Size,
                target.ModifiedAt.UtcTicks, target.CreatedAt?.UtcTicks, target.Attributes),
            [new CompanionObservation("fixture.xmp", CompanionBinding.UniqueBasename,
                new FileStamp("fixture.xmp", "companion", 256, SidecarVersion, null, FileAttributes.Normal))]);
        public IDisposable Pin(RootEvidence root, FileStamp image) => new MemoryStream();
        public ProviderRead ReadCompanion(RootEvidence root, CompanionObservation companion) => new([]);
    }
}
