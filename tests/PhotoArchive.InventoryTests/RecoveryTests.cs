using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class RecoveryTests
{
    [Fact]
    public async Task Offline_reconnect_drive_change_and_replacement_require_correct_identity()
    {
        using var fixture = new Fixture();
        var files = new FakeArchive(fixture.Archive);
        files.Entries[""] = [FakeArchive.File("same-name.jpg")];
        var service = fixture.Service(files);
        var source = service.Register(fixture.Archive, "Archive");
        service.Enqueue(source.Id);
        await fixture.Worker(files).RunNextAsync();
        var first = Assert.Single(fixture.Store.GetInventory(new InventoryFilter()).Items);

        files.Status = SourceAvailability.Offline;
        var waiting = service.Enqueue(source.Id);
        await fixture.Worker(files).RunNextAsync();
        Assert.Equal(JobState.Waiting, fixture.Store.Job(waiting).State);
        Assert.Equal(FileAvailability.SourceUnavailable, Assert.Single(fixture.Store.GetInventory(new InventoryFilter()).Items).Availability);
        files.Status = SourceAvailability.Available;
        var newMount = Path.Combine(fixture.Base, "new-mount");
        var evidence = service.InspectBinding(newMount);
        service.ConfirmBinding(source, newMount, evidence.Identity);
        Assert.Equal(1, fixture.Store.Source(source.Id).Binding);
        Assert.Equal(newMount, fixture.Store.Source(source.Id).BoundPath);
        await fixture.Worker(files).RunNextAsync();
        Assert.Equal(JobState.Completed, fixture.Store.Job(waiting).State);
        Assert.Equal(first.Id, Assert.Single(fixture.Store.GetInventory(new InventoryFilter()).Items).Id);

        files.Root = files.Root with { Identity = "different-volume" };
        Assert.Equal(SourceAvailability.ReviewRequired, service.Refresh(source.Id).Availability);
        var review = service.Enqueue(source.Id);
        await fixture.Worker(files).RunNextAsync();
        Assert.Equal(JobState.Waiting, fixture.Store.Job(review).State);
        var inspected = service.InspectBinding(newMount);
        Assert.Throws<InventoryPolicyException>(() => service.ConfirmBinding(source, newMount, inspected.Identity));
        var reviewedSource = fixture.Store.Source(source.Id);
        Assert.Throws<InventoryPolicyException>(() => service.ConfirmBinding(reviewedSource, newMount, "stale-preview"));
        service.ConfirmBinding(reviewedSource, newMount, inspected.Identity);
        Assert.Equal(2, fixture.Store.Source(source.Id).Binding);
        Assert.Equal(JobState.Cancelled, fixture.Store.Job(review).State);
        service.Enqueue(source.Id);
        await fixture.Worker(files).RunNextAsync();
        var all = fixture.Store.GetInventory(new InventoryFilter()).Items;
        Assert.Equal(2, all.Count);
        Assert.Contains(all, row => row.Id == first.Id && row.Availability == FileAvailability.PreviousBinding);
        Assert.Contains(all, row => row.Id != first.Id && row.Availability == FileAvailability.Present);
    }

    [Fact]
    public async Task Expired_lease_recovers_after_reopen_and_duplicate_delivery_is_idempotent()
    {
        using var fixture = new Fixture();
        var files = new FakeArchive(fixture.Archive);
        files.Entries[""] = [FakeArchive.File("first.jpg"), FakeArchive.Directory("sub")];
        files.Entries["sub"] = [FakeArchive.File("second.png")];
        var source = fixture.Service(files).Register(fixture.Archive, "Archive");
        var job = fixture.Store.Enqueue(source.Id);
        Assert.Equal(job, fixture.Store.Enqueue(source.Id));
        using (var firstProcess = new SqliteCatalogue(fixture.Catalogue, fixture.Clock))
        {
            var old = firstProcess.Claim(ScanWorker.LeaseDuration)!;
            var work = firstProcess.NextDirectory(old)!;
            var candidate = CandidateFormats.Recognize(work, "FIRST.JPG", files.Entries[""][0].File!)!;
            var checkpoint = new Checkpoint(work, "dir:/1/False", [new WorkDirectory("SUB", "sub")], [candidate]);
            Assert.True(firstProcess.SaveCheckpoint(old, checkpoint));
            Assert.True(firstProcess.SaveCheckpoint(old, checkpoint));
            Assert.Equal(1, firstProcess.Job(job).Candidates);
            Assert.Null(fixture.Store.Claim(ScanWorker.LeaseDuration));
            fixture.Clock.Advance(ScanWorker.LeaseDuration + TimeSpan.FromSeconds(1));
            Assert.False(firstProcess.SaveCheckpoint(old, checkpoint));
            using var restarted = new SqliteCatalogue(fixture.Catalogue, fixture.Clock);
            var events = new List<OperationEvent>();
            // Replay the pending root with a different enumeration order.
            Array.Reverse(files.Entries[""]);
            await new ScanWorker(restarted, files, fixture.Clock, events.Add).RunNextAsync();
            Assert.Contains(events, entry => entry.Outcome == "LeaseRecovered");
            Assert.False(firstProcess.Finish(old, false, null));
            Assert.False(firstProcess.Renew(old, ScanWorker.LeaseDuration));
        }
        Assert.Equal(2, fixture.Store.Job(job).Candidates);
        Assert.Equal(2, fixture.Store.Job(job).Directories);
        Assert.Equal(JobState.Completed, fixture.Store.Job(job).State);
        Assert.False(fixture.Store.Job(job).Partial);
    }

    [Fact]
    public async Task Pause_resume_cancel_and_mid_scan_disconnect_fence_pending_writes()
    {
        using var fixture = new Fixture();
        var files = new FakeArchive(fixture.Archive);
        var service = fixture.Service(files);
        var source = service.Register(fixture.Archive, "Archive");
        var id = service.Enqueue(source.Id);
        files.Read = _ => PauseAtBoundary();
        IEnumerable<FileSystemEntry> PauseAtBoundary()
        {
            for (var index = 0; index < 200; index++)
            {
                if (index == 128)
                {
                    Assert.True(service.Control(id, JobAction.Pause));
                }
                yield return FakeArchive.File($"file-{index}.jpg");
            }
        }
        await fixture.Worker(files).RunNextAsync();
        Assert.Equal(JobState.Paused, fixture.Store.Job(id).State);
        Assert.Equal(128, fixture.Store.Job(id).Candidates);
        Assert.True(service.Control(id, JobAction.Resume));
        files.Read = _ => Disconnect();
        IEnumerable<FileSystemEntry> Disconnect()
        {
            files.Status = SourceAvailability.Offline;
            throw new ArchiveReadException("StorageUnavailable", transient: true);
        }
        await fixture.Worker(files).RunNextAsync();
        Assert.Equal(JobState.Waiting, fixture.Store.Job(id).State);
        Assert.Equal(128, fixture.Store.Job(id).Candidates);

        files.Read = null;
        files.Entries[""] = Enumerable.Range(0, 200).Reverse().Select(index => FakeArchive.File($"file-{index}.jpg")).ToArray();
        files.Status = SourceAvailability.Available;
        service.Refresh(source.Id);
        await fixture.Worker(files).RunNextAsync();
        Assert.Equal(JobState.Completed, fixture.Store.Job(id).State);
        Assert.Equal(200, fixture.Store.Job(id).Candidates);
        var cancel = service.Enqueue(source.Id);
        files.Read = _ => CancelAtOpen();
        IEnumerable<FileSystemEntry> CancelAtOpen()
        {
            Assert.True(service.Control(cancel, JobAction.Cancel));
            return files.Entries[""];
        }
        await fixture.Worker(files).RunNextAsync();
        Assert.Equal(JobState.Cancelled, fixture.Store.Job(cancel).State);
        Assert.Equal(0, fixture.Store.Job(cancel).Candidates);
    }

    [Fact]
    public async Task Transient_failures_retry_and_changed_traversal_cannot_publish_absences()
    {
        using var fixture = new Fixture();
        var files = new FakeArchive(fixture.Archive);
        var service = fixture.Service(files);
        var source = service.Register(fixture.Archive, "Archive");
        files.Entries[""] = [FakeArchive.File("previous.jpg")];
        service.Enqueue(source.Id);
        await fixture.Worker(files).RunNextAsync();
        var job = service.Enqueue(source.Id);
        files.Read = _ => throw new ArchiveReadException("TransientRead", transient: true);
        await fixture.Worker(files).RunNextAsync();
        Assert.Equal(JobState.Waiting, fixture.Store.Job(job).State);
        Assert.False(await fixture.Worker(files).RunNextAsync());
        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        files.Read = _ =>
        {
            files.Stamps[""] = new DirectoryStamp("dir:", 999, false);
            return [];
        };
        await fixture.Worker(files).RunNextAsync();
        Assert.True(fixture.Store.Job(job).Partial);
        Assert.Equal(1, fixture.Store.Job(job).Retries);
        Assert.Equal(FileAvailability.Present, Assert.Single(fixture.Store.GetInventory(new InventoryFilter()).Items).Availability);
    }
}
