using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class BinaryIdentityTests
{
    [Fact]
    public async Task Windows_streaming_hash_matches_known_vectors_and_denies_write_sharing()
    {
        using var fixture = new Fixture();
        fixture.Put("abc.jpg", "abc");
        fixture.Put("empty.jpg", "");
        var adapter = new WindowsArchiveFileSystem();
        var root = adapter.Probe(fixture.Archive).Evidence!;
        var files = new WindowsBinaryFiles(adapter);
        using (var reader = files.Open(root, "abc.jpg"))
        {
            Assert.Throws<IOException>(() => File.Open(Path.Combine(fixture.Archive, "abc.jpg"),
                FileMode.Open, FileAccess.Write, FileShare.ReadWrite));
            var digest = await reader.CalculateAsync(default);
            Assert.Equal(3, digest.Length);
            Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", Convert.ToHexStringLower(digest.Bytes));
            Assert.True(reader.StillBound());
        }
        using (var empty = files.Open(root, "empty.jpg"))
        {
            var digest = await empty.CalculateAsync(default);
            Assert.Equal(0, digest.Length);
            Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", Convert.ToHexStringLower(digest.Bytes));
        }
        var large = Path.Combine(fixture.Archive, "large.jpg");
        byte[] bytes = new byte[17 * 1024 * 1024];
        new Random(17).NextBytes(bytes);
        File.WriteAllBytes(large, bytes);
        using var big = files.Open(root, "large.jpg");
        var full = await big.CalculateAsync(default);
        Assert.Equal(bytes.LongLength, full.Length);
        Assert.Equal(SHA256.HashData(bytes), full.Bytes);
    }

    [Fact]
    public async Task Groups_span_names_directories_and_sources_and_keep_historical_members_visible()
    {
        using var fixture = new Fixture();
        var secondRoot = Path.Combine(fixture.Base, "second");
        Directory.CreateDirectory(secondRoot);
        fixture.Put("album/first.jpg", "abc");
        fixture.Put("same.jpg", "abc");
        fixture.Put("marker.jpg", "xyz");
        fixture.Put("empty.jpg", "");
        fixture.Put("same.jpg.xmp", "synthetic companion A");
        File.WriteAllText(Path.Combine(secondRoot, "same.jpg"), "def");
        File.WriteAllText(Path.Combine(secondRoot, "renamed.png"), "abc");
        File.WriteAllText(Path.Combine(secondRoot, "other.tif"), "xyz");
        File.WriteAllText(Path.Combine(secondRoot, "renamed.png.xmp"), "synthetic companion B");
        var instant = new DateTime(2025, 1, 2, 3, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(fixture.Archive, "same.jpg"), instant);
        File.SetLastWriteTimeUtc(Path.Combine(secondRoot, "same.jpg"), instant);
        File.SetLastWriteTimeUtc(Path.Combine(secondRoot, "renamed.png"), instant.AddDays(1));
        var left = DiscoveryTests.Snapshot(fixture.Archive);
        var right = DiscoveryTests.Snapshot(secondRoot);
        var windows = new WindowsArchiveFileSystem();
        var service = fixture.Service(windows);
        var a = service.Register(fixture.Archive, "One");
        var b = service.Register(secondRoot, "Two");
        var events = new List<OperationEvent>();
        var worker = Worker(fixture, windows, diagnostics: events.Add);
        await Scan(fixture.Store, worker, a.Id);
        await Scan(fixture.Store, worker, b.Id);
        await Hash(fixture.Store, worker, a.Id);
        await Hash(fixture.Store, worker, b.Id);
        var counts = fixture.Store.BinaryCounts();
        Assert.Equal((7L, 7L, 4L, 2L, 5L, 3L, 9m),
            (counts.Total, counts.Verified, counts.UniqueIdentities, counts.Groups, counts.GroupMembers,
                counts.Redundant, counts.LogicalRedundantBytes));
        var group = Assert.Single(fixture.Store.Duplicates(new DuplicateQuery(b.Id), size: 1).Items);
        Assert.Equal(3, group.Members);
        Assert.Equal(3, group.Present);
        Assert.True(fixture.Store.Duplicates(new DuplicateQuery(b.Id), size: 1).HasNext);
        Assert.Equal(3, fixture.Store.DuplicateMembers(group.Key).Items.Count);
        Assert.Equal(5, fixture.Store.GetInventory(new InventoryFilter(Binary: new BinaryFilter(Membership: DuplicateFilter.ExactDuplicate))).Items.Count);
        Assert.Equal(2, fixture.Store.GetInventory(new InventoryFilter(Binary: new BinaryFilter(Membership: DuplicateFilter.Unique))).Items.Count);
        Assert.Equal(left, DiscoveryTests.Snapshot(fixture.Archive));
        Assert.Equal(right, DiscoveryTests.Snapshot(secondRoot));
        var logs = System.Text.Json.JsonSerializer.Serialize(events);
        Assert.DoesNotContain(group.Key.Hex, logs, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("first.jpg", logs, StringComparison.OrdinalIgnoreCase);

        fixture.Store.RecordAvailability(b.Id, b.Binding, b.BoundPath, new SourceProbe(SourceAvailability.Offline, null));
        counts = fixture.Store.BinaryCounts();
        Assert.Equal(1, counts.Groups);
        Assert.Equal(2, counts.OfflineMembers);
        Assert.Equal(3, Assert.Single(fixture.Store.Duplicates(new DuplicateQuery(b.Id, FileAvailability.SourceUnavailable), 1).Items).Members);
        Assert.Contains(fixture.Store.DuplicateMembers(group.Key).Items, member => member.Availability == FileAvailability.SourceUnavailable);
        service.Refresh(b.Id);
        File.Delete(Path.Combine(secondRoot, "renamed.png"));
        await Scan(fixture.Store, worker, b.Id);
        Assert.Equal(1, fixture.Store.BinaryCounts().MissingMembers);
        Assert.Contains(fixture.Store.DuplicateMembers(group.Key).Items, member => member.Availability == FileAvailability.Missing);
        File.WriteAllText(Path.Combine(secondRoot, "renamed.png"), "abc");
        await Scan(fixture.Store, worker, b.Id);
        Assert.Equal(1, fixture.Store.BinaryCounts().Stale);
        await Hash(fixture.Store, worker, b.Id);
        Assert.Equal(3, fixture.Store.DuplicateMembers(group.Key).Items.Count(row => row.Availability == FileAvailability.Present));

        fixture.Put("album/first.jpg", "longer");
        fixture.Put("same.jpg", "longer again");
        await Scan(fixture.Store, worker, a.Id);
        await Hash(fixture.Store, worker, a.Id);
        Assert.DoesNotContain(fixture.Store.Duplicates(new DuplicateQuery()).Items, item => item.Key == group.Key);

        var replacement = Path.Combine(fixture.Base, "replacement");
        Directory.CreateDirectory(replacement);
        var evidence = service.InspectBinding(replacement);
        service.ConfirmBinding(fixture.Store.Source(b.Id), replacement, evidence.Identity);
        var known = Assert.Single(fixture.Store.Duplicates(new DuplicateQuery(Availability: FileAvailability.PreviousBinding)).Items);
        Assert.Equal(1, known.Present);
        Assert.Equal(1, fixture.Store.BinaryCounts().PreviousBindingMembers);
    }

    [Fact]
    public async Task Companion_edits_are_reused_and_image_edits_invalidate_observed_revisions()
    {
        using var fixture = new Fixture();
        var image = Path.Combine(fixture.Archive, "fixture.jpg");
        File.WriteAllBytes(image, MetadataFixtures.PlainJpeg);
        fixture.Put("fixture.xmp", "fixture companion");
        var windows = new WindowsArchiveFileSystem();
        var source = fixture.Service(windows).Register(fixture.Archive, "Archive");
        var worker = Worker(fixture, windows);
        await Scan(fixture.Store, worker, source.Id);
        await Hash(fixture.Store, worker, source.Id);
        var prior = Assert.Single(fixture.Store.GetInventory(new InventoryFilter()).Items);
        fixture.Put("fixture.xmp", "revised companion");
        var sidecar = await Hash(fixture.Store, worker, source.Id);
        Assert.Equal((0L, 1L), (sidecar.Candidates, sidecar.Skipped));
        File.WriteAllBytes(image, MetadataFixtures.RichJpeg());
        await Scan(fixture.Store, worker, source.Id);
        Assert.Equal(BinaryStatus.Stale, Assert.Single(fixture.Store.GetInventory(new InventoryFilter()).Items).FingerprintStatus);
        var updated = await Hash(fixture.Store, worker, source.Id);
        Assert.Equal(1, updated.Candidates);
        var current = Assert.Single(fixture.Store.GetInventory(new InventoryFilter()).Items);
        Assert.Equal(prior.Id, current.Id);
        Assert.True(current.Revision > prior.Revision);

        var originalLastWrite = File.GetLastWriteTimeUtc(image);
        var sameSize = File.ReadAllBytes(image);
        sameSize[^3] ^= 1;
        File.WriteAllBytes(image, sameSize);
        File.SetLastWriteTimeUtc(image, originalLastWrite);
        var regular = await Hash(fixture.Store, worker, source.Id);
        Assert.Equal(1, regular.Skipped);
        var forced = await Hash(fixture.Store, worker, source.Id, true);
        Assert.Equal(1, forced.Candidates);
        Assert.Equal(current.Revision + 1, Assert.Single(fixture.Store.GetInventory(new InventoryFilter()).Items).Revision);
    }

    [Fact]
    public async Task Hard_links_are_two_occurrences_with_shared_physical_evidence()
    {
        using var fixture = new Fixture();
        fixture.Put("original.jpg", "abc");
        var original = Path.Combine(fixture.Archive, "original.jpg");
        var alias = Path.Combine(fixture.Archive, "alias.jpg");
        Assert.True(CreateHardLink(alias, original, 0), $"NTFS link error {Marshal.GetLastWin32Error()}");
        var windows = new WindowsArchiveFileSystem();
        var source = fixture.Service(windows).Register(fixture.Archive, "Archive");
        var worker = Worker(fixture, windows);
        await Scan(fixture.Store, worker, source.Id);
        await Hash(fixture.Store, worker, source.Id);
        var group = Assert.Single(fixture.Store.Duplicates(new DuplicateQuery()).Items);
        Assert.Equal(2, group.HardLinkPaths);
        Assert.Equal(3m, group.LogicalRedundantBytes);
        Assert.All(fixture.Store.DuplicateMembers(group.Key).Items, item => Assert.Equal(2u, item.HardLinkCount));
        using var connection = fixture.Connect();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(DISTINCT physical_identity) FROM binary_members";
        Assert.Equal(1L, command.ExecuteScalar());
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string link, string existing, nint security);

    internal static ScanWorker Worker(Fixture fixture, WindowsArchiveFileSystem windows,
        int concurrency = 1, Action<OperationEvent>? diagnostics = null) =>
        new(fixture.Store, windows, fixture.Clock, diagnostics,
            binary: new BinaryWorker(fixture.Store, fixture.Store, windows, new WindowsBinaryFiles(windows), concurrency));

    internal static async Task Scan(SqliteCatalogue store, ScanWorker worker, Guid source)
    {
        var id = store.Enqueue(source);
        Assert.True(await worker.RunNextAsync());
        Assert.Equal(JobState.Completed, store.Job(id).State);
    }

    internal static async Task<ScanJob> Hash(SqliteCatalogue store, ScanWorker worker, Guid source, bool force = false)
    {
        var id = store.EnqueueBinary(source, force);
        Assert.True(await worker.RunNextAsync());
        var job = store.Job(id);
        Assert.True(job.State == JobState.Completed, $"{job.State}: {job.LastError}");
        return job;
    }
}
