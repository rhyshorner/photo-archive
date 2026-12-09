using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class BinaryRecoveryTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_change_or_replacement_during_hashing_cannot_publish(bool samePath)
    {
        using var fixture = new Fixture();
        var (archive, source) = await Inventory(fixture);
        var files = new FileDouble();
        files.Read = (_, _) =>
        {
            if (samePath)
            {
                files.LastWrite = 1;
            }
            else
            {
                files.Bound = false;
            }
            return Task.CompletedTask;
        };
        var job = await BinaryIdentityTests.Hash(fixture.Store, HashWorker(fixture, archive, files), source.Id);
        Assert.Equal((0L, 1L), (job.Candidates, job.Errors));
        Assert.Equal(BinaryStatus.Stale, Assert.Single(fixture.Store.GetInventory(new InventoryFilter()).Items).FingerprintStatus);
        Assert.Empty(fixture.Store.Duplicates(new DuplicateQuery()).Items);
    }

    [Fact]
    public async Task Paused_cancelled_and_expired_owners_cannot_checkpoint_after_recovery()
    {
        using var fixture = new Fixture();
        var (archive, source) = await Inventory(fixture);
        var id = fixture.Store.EnqueueBinary(source.Id, false);
        Assert.Equal(id, fixture.Store.EnqueueBinary(source.Id, false));
        Assert.Throws<InventoryPolicyException>(() => fixture.Store.EnqueueBinary(source.Id, true));
        var other = fixture.Service(new FakeArchive(Path.Combine(fixture.Base, "other"))
        {
            Root = archive.Root with { Identity = "other" }
        }).Register(Path.Combine(fixture.Base, "other"), "Another source");
        var competitor = fixture.Store.EnqueueBinary(other.Id, false);
        var old = fixture.Store.Claim(ScanWorker.LeaseDuration)!;
        Assert.Equal(id, old.JobId);
        Assert.Null(fixture.Store.Claim(ScanWorker.LeaseDuration));
        var target = Assert.Single(fixture.Store.NextBinary(old, 16));
        var result = new BinaryResult(target, HashOutcome.Verified, Stamp(target), SHA256.HashData(new byte[target.Size]));
        using (var sql = fixture.Connect())
        using (var command = sql.CreateCommand())
        {
            command.CommandText = """
                CREATE TRIGGER reject_pointer BEFORE INSERT ON binary_current
                BEGIN SELECT RAISE(ABORT,'synthetic binary checkpoint failure'); END;
                """;
            command.ExecuteNonQuery();
            Assert.Throws<SqliteException>(() => fixture.Store.CheckpointBinary(old, [result]));
            command.CommandText = "SELECT COUNT(*) FROM binary_attempts";
            Assert.Equal(0L, command.ExecuteScalar());
            command.CommandText = "DROP TRIGGER reject_pointer";
            command.ExecuteNonQuery();
        }
        Assert.Equal(target, Assert.Single(fixture.Store.NextBinary(old, 16)));
        Assert.True(fixture.Store.Control(competitor, JobAction.Cancel));
        fixture.Clock.Advance(ScanWorker.LeaseDuration + TimeSpan.FromSeconds(1));
        using var reopened = new SqliteCatalogue(fixture.Catalogue, fixture.Clock);
        var recovered = reopened.Claim(ScanWorker.LeaseDuration)!;
        Assert.True(recovered.Recovered);
        Assert.False(fixture.Store.CheckpointBinary(old, [result]));
        using var snapshot = fixture.Connect();
        using var transaction = snapshot.BeginTransaction(deferred: true);
        using var query = snapshot.CreateCommand();
        query.Transaction = transaction;
        query.CommandText = "SELECT COUNT(*) FROM binary_attempts";
        Assert.Equal(0L, query.ExecuteScalar());
        Assert.True(reopened.CheckpointBinary(recovered, [result]));
        Assert.True(reopened.CheckpointBinary(recovered, [result]));
        Assert.Equal(0L, query.ExecuteScalar());
        Assert.Equal(1, reopened.Job(id).Candidates);
        Assert.True(reopened.Finish(recovered, false, null));
        Assert.Equal(JobState.Completed, reopened.Job(id).State);
    }

    [Fact]
    public async Task An_inventory_revision_advanced_by_another_connection_rejects_old_result()
    {
        using var fixture = new Fixture();
        var (archive, source) = await Inventory(fixture);
        var job = fixture.Store.EnqueueBinary(source.Id, false);
        var lease = fixture.Store.Claim(ScanWorker.LeaseDuration)!;
        var work = Assert.Single(fixture.Store.NextBinary(lease, 16));
        archive.Entries[""] = [FakeArchive.File("fixture.jpg", size: 24)];
        await BinaryIdentityTests.Scan(fixture.Store, fixture.Worker(archive), source.Id);
        var old = new BinaryResult(work, HashOutcome.Verified, Stamp(work), SHA256.HashData(new byte[work.Size]));
        Assert.True(fixture.Store.CheckpointBinary(lease, [old]));
        Assert.Equal(0, fixture.Store.Job(job).Candidates);
        Assert.Equal(1, fixture.Store.Job(job).Errors);
        Assert.Equal(BinaryStatus.Unhashed,
            Assert.Single(fixture.Store.GetInventory(new InventoryFilter()).Items).FingerprintStatus);
    }

    [Fact]
    public async Task Source_replacement_waits_and_sharing_failures_are_retriable()
    {
        using var fixture = new Fixture();
        var (archive, source) = await Inventory(fixture);
        var files = new FileDouble();
        var worker = HashWorker(fixture, archive, files);
        var job = fixture.Store.EnqueueBinary(source.Id, false);
        var original = archive.Root;
        archive.Root = original with { Identity = "device-replaced" };
        await worker.RunNextAsync();
        Assert.Equal(JobState.Waiting, fixture.Store.Job(job).State);
        Assert.Equal(0, files.OpenCount);
        archive.Root = original;
        fixture.Service(archive).Refresh(source.Id);
        files.Read = (_, _) => throw new ArchiveReadException("TransientRead", transient: true);
        await worker.RunNextAsync();
        Assert.Equal(JobState.Waiting, fixture.Store.Job(job).State);
        Assert.Equal("TransientRead", fixture.Store.Job(job).LastError);
        files.Read = (_, _) => throw new ArchiveReadException("AccessDenied");
        Assert.True(fixture.Store.Control(job, JobAction.Resume));
        await worker.RunNextAsync();
        Assert.Equal(BinaryStatus.Failed,
            Assert.Single(fixture.Store.GetInventory(new InventoryFilter()).Items).FingerprintStatus);
        files.Read = null;
        Assert.Equal(1, (await BinaryIdentityTests.Hash(fixture.Store, worker, source.Id)).Candidates);
    }

    [Fact]
    public async Task Disconnect_during_a_read_keeps_the_checkpoint_pending_until_verified_reconnect()
    {
        using var fixture = new Fixture();
        var (archive, source) = await Inventory(fixture);
        var files = new FileDouble
        {
            Read = (_, _) =>
            {
                archive.Status = SourceAvailability.Offline;
                throw new ArchiveReadException("StorageUnavailable", transient: true);
            }
        };
        var worker = HashWorker(fixture, archive, files);
        var job = fixture.Store.EnqueueBinary(source.Id, false);
        await worker.RunNextAsync();
        Assert.Equal(JobState.Waiting, fixture.Store.Job(job).State);
        Assert.Equal(0, fixture.Store.Job(job).Candidates);
        Assert.Equal(FileAvailability.SourceUnavailable, Assert.Single(fixture.Store.GetInventory(new InventoryFilter()).Items).Availability);

        files.Read = null;
        archive.Status = SourceAvailability.Available;
        fixture.Service(archive).Refresh(source.Id);
        await worker.RunNextAsync();
        Assert.Equal(JobState.Completed, fixture.Store.Job(job).State);
        Assert.Equal(1, fixture.Store.Job(job).Candidates);
        Assert.Equal(BinaryStatus.Verified, Assert.Single(fixture.Store.GetInventory(new InventoryFilter()).Items).FingerprintStatus);
    }

    [Theory]
    [InlineData(JobAction.Pause)]
    [InlineData(JobAction.Cancel)]
    public async Task A_running_read_honours_pause_or_cancellation(JobAction action)
    {
        using var fixture = new Fixture();
        var (archive, source) = await Inventory(fixture);
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var files = new FileDouble
        {
            Read = async (_, token) =>
            {
                reading.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
            }
        };
        var worker = HashWorker(fixture, archive, files);
        var job = fixture.Store.EnqueueBinary(source.Id, false);
        var pending = Task.Run(() => worker.RunNextAsync());
        await reading.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(fixture.Store.Control(job, action));
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, fixture.Store.Job(job).Candidates);
        Assert.Equal(action == JobAction.Pause ? JobState.Paused : JobState.Cancelled, fixture.Store.Job(job).State);
        if (action == JobAction.Pause)
        {
            files.Read = null;
            Assert.True(fixture.Store.Control(job, JobAction.Resume));
            await worker.RunNextAsync();
            Assert.Equal(1, fixture.Store.Job(job).Candidates);
        }
    }

    private static ScanWorker HashWorker(Fixture fixture, FakeArchive archives, IBinaryFiles files) =>
        new(fixture.Store, archives, fixture.Clock,
            binary: new BinaryWorker(fixture.Store, fixture.Store, archives, files, 2));

    private static async Task<(FakeArchive Archive, StorageSource Source)> Inventory(Fixture fixture)
    {
        var archive = new FakeArchive(fixture.Archive);
        archive.Entries[""] = [FakeArchive.File("fixture.jpg")];
        var source = fixture.Service(archive).Register(fixture.Archive, "Archive");
        await BinaryIdentityTests.Scan(fixture.Store, fixture.Worker(archive), source.Id);
        return (archive, source);
    }

    private static BinaryStamp Stamp(BinaryTarget target) =>
        new("volume/file", target.Size, target.ModifiedTicks, target.CreatedTicks, target.Attributes, 1);

    private sealed class FileDouble : IBinaryFiles
    {
        public long LastWrite { get; set; }
        public bool Bound { get; set; } = true;
        public int OpenCount { get; private set; }
        public Func<string, CancellationToken, Task>? Read { get; set; }

        public IBinaryRead Open(RootEvidence root, string relativePath)
        {
            OpenCount++;
            return new Reader(this, relativePath);
        }

        private sealed class Reader(FileDouble file, string path) : IBinaryRead
        {
            public BinaryStamp Observe() =>
                new("fake/" + path, 12, DateTimeOffset.UnixEpoch.UtcTicks + file.LastWrite, null, FileAttributes.Normal, 1);

            public bool StillBound() => file.Bound;

            public async Task<BinaryDigest> CalculateAsync(CancellationToken cancellation)
            {
                if (file.Read is { } read)
                {
                    await read(path, cancellation);
                }
                return new BinaryDigest(SHA256.HashData(new byte[12]), 12);
            }

            public void Dispose()
            {
            }
        }
    }
}
