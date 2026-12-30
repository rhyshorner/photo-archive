using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.VisualIdentity;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class VisualCatalogueTests
{
    [Fact]
    public async Task Windows_jobs_keep_exact_visual_binary_and_context_independent()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        using var fixture = new Fixture();
        var png = VisualFixtures.Encode(96, 72, VisualFixtures.Pattern);
        File.WriteAllBytes(Path.Combine(fixture.Archive, "a.png"), png);
        File.WriteAllBytes(Path.Combine(fixture.Archive, "b.bmp"), VisualFixtures.Bmp(96, 72, VisualFixtures.Pattern));
        File.WriteAllBytes(Path.Combine(fixture.Archive, "c.png"), png);
        File.WriteAllBytes(Path.Combine(fixture.Archive, "d.gif"), "GIF89a"u8.ToArray());
        File.WriteAllBytes(Path.Combine(fixture.Archive, "e.png"), png[..^12]);
        fixture.Put("a.xmp", "initial synthetic context");
        var expected = DiscoveryTests.Snapshot(fixture.Archive);
        var files = new WindowsArchiveFileSystem();
        var reads = new WindowsBinaryFiles(files);
        var events = new List<OperationEvent>();
        var binary = new BinaryWorker(fixture.Store, fixture.Store, files, reads);
        var processing = new VisualWorker(fixture.Store, fixture.Store, files, reads, new SkiaImageDecoder(fixture.Store.VisualPolicy));
        var worker = new ScanWorker(fixture.Store, files, fixture.Clock, events.Add, binary: binary, visual: processing);
        var source = fixture.Service(files).Register(fixture.Archive, "Synthetic visual source");
        await BinaryIdentityTests.Scan(fixture.Store, worker, source.Id);
        await BinaryIdentityTests.Hash(fixture.Store, worker, source.Id);
        var first = await Process(fixture.Store, worker, source.Id);
        Assert.Equal((3L, 1L, 1L, 1L), (first.Candidates, first.Skipped, first.Unsupported, first.Errors));
        Assert.Equal(2 * 96 * 72, first.VisualPixels);
        Assert.Equal(2, Assert.Single(fixture.Store.Duplicates(new DuplicateQuery()).Items).Members);
        var group = Assert.Single(fixture.Store.VisualGroups(null, null).Items);
        Assert.Equal(3, group.Count);
        var members = fixture.Store.VisualMembers(group.Digest).Items;
        var anchor = members.Single(member => member.Name == "a.png");
        var reference = fixture.Store.Comparison(anchor.Id);
        var copy = fixture.Store.Comparison(members.Single(m => m.Name == "c.png").Id);
        var different = fixture.Store.Comparison(members.Single(m => m.Name == "b.bmp").Id);
        Assert.NotNull(reference.Binary);
        Assert.Equal(reference.Binary, copy.Binary);
        Assert.NotEqual(reference.Binary, different.Binary);
        Assert.NotNull(reference.Perceptual);
        Assert.Equal(reference.Perceptual, different.Perceptual);
        Assert.Equal(2, fixture.Store.Similar(anchor.Id, 0).Items.Count);
        Assert.All(fixture.Store.Similar(anchor.Id, 0).Items, member => Assert.Equal(0, member.Distance));
        Assert.Equal(3, fixture.Store.GetInventory(new InventoryFilter(Visual:
            new VisualFilter(VisualStatus.Complete, true, true))).Items.Count);
        Assert.Equal(expected, DiscoveryTests.Snapshot(fixture.Archive));

        fixture.Put("a.xmp", "changed synthetic context");
        await BinaryIdentityTests.Scan(fixture.Store, worker, source.Id);
        var unchanged = await Process(fixture.Store, worker, source.Id);
        Assert.Equal((0L, 5L, 0L), (unchanged.Candidates, unchanged.Skipped, unchanged.Errors));
        var forced = await Process(fixture.Store, worker, source.Id, force: true);
        Assert.Equal(3, forced.Candidates);
        Assert.Equal(0, forced.Skipped);
        Assert.Equal(3 * 96 * 72, forced.VisualPixels);

        var renamedPolicy = fixture.Store.VisualPolicy with { Decoder = "SkiaSharp-test-incompatible" };
        using var incompatible = new SqliteCatalogue(fixture.Catalogue, fixture.Clock, renamedPolicy);
        Assert.Empty(incompatible.VisualGroups(null, null).Items);
        Assert.Empty(incompatible.Similar(anchor.Id, 7).Items);
        Assert.Equal(5, incompatible.VisualCounts().Stale);
        Assert.Null(incompatible.Comparison(anchor.Id).Perceptual);

        File.WriteAllBytes(Path.Combine(fixture.Archive, "a.png"), VisualFixtures.Encode(98, 72, VisualFixtures.Pattern));
        await BinaryIdentityTests.Scan(fixture.Store, worker, source.Id);
        Assert.Equal(VisualStatus.Stale, fixture.Store.GetInventory(new InventoryFilter()).Items.Single(item => item.Id == anchor.Id).VisualState);
        Assert.Equal(2, Assert.Single(fixture.Store.VisualGroups(null, null).Items).Count);
        await Process(fixture.Store, worker, source.Id);
        Assert.Equal(VisualStatus.Complete, fixture.Store.GetInventory(new InventoryFilter()).Items.Single(item => item.Id == anchor.Id).VisualState);
        var log = System.Text.Json.JsonSerializer.Serialize(events);
        Assert.DoesNotContain(anchor.Digest, log);
        Assert.DoesNotContain("a.png", log);
    }

    [Fact]
    public async Task Visual_groups_cross_sources_and_force_detects_a_restored_stamp()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        using var fixture = new Fixture();
        var other = Path.Combine(fixture.Base, "second-root");
        Directory.CreateDirectory(other);
        var path = Path.Combine(fixture.Archive, "a.bmp");
        var pixels = VisualFixtures.Bmp(96, 72, VisualFixtures.Pattern);
        File.WriteAllBytes(path, pixels);
        File.WriteAllBytes(Path.Combine(other, "b.png"), VisualFixtures.Encode(96, 72, VisualFixtures.Pattern));
        var files = new WindowsArchiveFileSystem();
        var processor = new VisualWorker(fixture.Store, fixture.Store, files, new WindowsBinaryFiles(files),
            new SkiaImageDecoder(fixture.Store.VisualPolicy));
        var worker = new ScanWorker(fixture.Store, files, fixture.Clock, visual: processor);
        var first = fixture.Service(files).Register(fixture.Archive, "First");
        var second = fixture.Service(files).Register(other, "Second");
        foreach (var source in new[] { first.Id, second.Id })
        {
            await BinaryIdentityTests.Scan(fixture.Store, worker, source);
            await Process(fixture.Store, worker, source);
        }
        var group = Assert.Single(fixture.Store.VisualGroups(second.Id, FileAvailability.Present).Items);
        Assert.Equal(2, group.Count);
        Assert.Equal(2, fixture.Store.VisualMembers(group.Digest).Items.Select(item => item.Source).Distinct().Count());
        Assert.Empty(fixture.Store.Duplicates(new DuplicateQuery()).Items);

        var observed = Assert.Single(fixture.Store.GetInventory(new InventoryFilter(first.Id)).Items);
        var stamp = File.GetLastWriteTimeUtc(path);
        var created = File.GetCreationTimeUtc(path);
        pixels[55] ^= 63;
        File.WriteAllBytes(path, pixels);
        File.SetLastWriteTimeUtc(path, stamp);
        File.SetCreationTimeUtc(path, created);
        Assert.Equal(1, (await Process(fixture.Store, worker, first.Id)).Skipped);
        Assert.Equal(1, (await Process(fixture.Store, worker, first.Id, force: true)).Candidates);
        Assert.Equal(observed.Revision + 1, Assert.Single(fixture.Store.GetInventory(new InventoryFilter(first.Id)).Items).Revision);
        Assert.Empty(fixture.Store.VisualGroups(null, null).Items);
    }

    [Fact]
    public async Task A_rolled_back_or_reclaimed_visual_checkpoint_cannot_partially_publish()
    {
        using var fixture = new Fixture();
        var archive = new FakeArchive(fixture.Archive);
        archive.Entries[""] = [FakeArchive.File("one.png")];
        var source = fixture.Service(archive).Register(fixture.Archive, "Synthetic");
        await BinaryIdentityTests.Scan(fixture.Store, fixture.Worker(archive), source.Id);
        var job = fixture.Store.EnqueueVisual(source.Id, false);
        var first = fixture.Store.Claim(ScanWorker.LeaseDuration)!;
        var target = Assert.Single(fixture.Store.NextVisual(first));
        var result = Evidence(target, 0xfedcba9876543210UL);
        Execute(fixture, """
            CREATE TRIGGER reject_visual BEFORE INSERT ON visual_bands
            BEGIN SELECT RAISE(ABORT, 'synthetic visual checkpoint failure'); END;
            """);
        Assert.Throws<SqliteException>(() => fixture.Store.CheckpointVisual(first, [result]));
        Assert.Equal(0L, Execute(fixture, "SELECT COUNT(*) FROM visual_runs"));
        Assert.Equal(0L, Execute(fixture, "SELECT COUNT(*) FROM visual_current"));
        Execute(fixture, "DROP TRIGGER reject_visual");

        fixture.Clock.Advance(ScanWorker.LeaseDuration + TimeSpan.FromSeconds(1));
        using var reopened = new SqliteCatalogue(fixture.Catalogue, fixture.Clock);
        var lease = reopened.Claim(ScanWorker.LeaseDuration)!;
        Assert.True(lease.Recovered);
        Assert.False(fixture.Store.CheckpointVisual(first, [result]));
        Assert.True(reopened.Control(job, JobAction.Pause));
        Assert.False(reopened.CheckpointVisual(lease, [result]));
        Assert.True(reopened.Control(job, JobAction.Resume));
        lease = reopened.Claim(ScanWorker.LeaseDuration)!;
        Assert.True(reopened.CheckpointVisual(lease, [result]));
        Assert.True(reopened.CheckpointVisual(lease, [result]));
        Assert.Equal(4L, Execute(fixture, "SELECT COUNT(*) FROM visual_bands"));
        Assert.Equal(1, reopened.Job(job).Candidates);
        Assert.True(reopened.Control(job, JobAction.Cancel));
        Assert.False(reopened.CheckpointVisual(lease, [result]));
    }

    [Fact]
    public async Task A_stale_revision_is_rejected_and_a_disconnected_source_waits()
    {
        using var fixture = new Fixture();
        var archive = new FakeArchive(fixture.Archive);
        archive.Entries[""] = [FakeArchive.File("one.png")];
        var source = fixture.Service(archive).Register(fixture.Archive, "Synthetic");
        await BinaryIdentityTests.Scan(fixture.Store, fixture.Worker(archive), source.Id);
        var id = fixture.Store.EnqueueVisual(source.Id, false);
        var lease = fixture.Store.Claim(ScanWorker.LeaseDuration)!;
        var target = Assert.Single(fixture.Store.NextVisual(lease));
        Execute(fixture, "UPDATE occurrences SET revision=revision+1");
        Assert.True(fixture.Store.CheckpointVisual(lease, [Evidence(target, 0xfedcba9876543210UL)]));
        Assert.Equal(1, fixture.Store.Job(id).Errors);
        Assert.Equal(0L, Execute(fixture, "SELECT COUNT(*) FROM visual_runs"));
        archive.Status = SourceAvailability.Offline;
        var processor = new VisualWorker(fixture.Store, fixture.Store, archive,
            new WindowsBinaryFiles(new WindowsArchiveFileSystem()), new SkiaImageDecoder(fixture.Store.VisualPolicy));
        await processor.ProcessAsync(lease, CancellationToken.None);
        Assert.Equal(JobState.Waiting, fixture.Store.Job(id).State);
    }

    [Fact]
    public async Task Indexed_search_matches_exhaustive_and_keeps_similarity_pairwise()
    {
        using var fixture = new Fixture();
        var archive = new FakeArchive(fixture.Archive);
        archive.Entries[""] = Enumerable.Range(0, 200).Select(i => FakeArchive.File($"fixture-{i:D3}.png")).ToArray();
        var source = fixture.Service(archive).Register(fixture.Archive, "Candidates");
        await BinaryIdentityTests.Scan(fixture.Store, fixture.Worker(archive), source.Id);
        fixture.Store.EnqueueVisual(source.Id, false);
        var lease = fixture.Store.Claim(ScanWorker.LeaseDuration)!;
        var reference = new Dictionary<Guid, ulong>();
        const ulong anchor = 0xfedcba9876543210UL;
        var random = new Random(3271);
        while (fixture.Store.NextVisual(lease) is { Count: > 0 } targets)
        {
            var results = targets.Select(target =>
            {
                var i = reference.Count;
                var bits = i switch
                {
                    0 => anchor, 1 => anchor ^ 0x000fUL, 2 => anchor ^ 0x00ffUL,
                    3 => anchor ^ 0x0003_0003_0003_0001UL, // seven bits across all four bands
                    _ => anchor ^ (1UL << random.Next(64)) ^ (1UL << random.Next(64)) ^ (1UL << random.Next(64))
                };
                reference.Add(target.File.OccurrenceId, bits);
                return Evidence(target, bits);
            }).ToArray();
            Assert.True(fixture.Store.CheckpointVisual(lease, results));
        }
        foreach (var selected in reference.Take(4))
        {
            for (var radius = 0; radius <= 7; radius++)
            {
                var expected = reference.Where(item => item.Key != selected.Key &&
                    CanonicalPixels.Distance(item.Value, selected.Value) <= radius).Select(item => item.Key).ToHashSet();
                var retrieved = new HashSet<Guid>();
                for (var page = 0;; page++)
                {
                    var suggestions = fixture.Store.Similar(selected.Key, radius, source.Id, page);
                    foreach (var suggestion in suggestions.Items)
                    {
                        Assert.True(retrieved.Add(suggestion.Id));
                        Assert.Equal(CanonicalPixels.Distance(selected.Value, reference[suggestion.Id]), suggestion.Distance);
                    }
                    if (!suggestions.HasNext)
                    {
                        break;
                    }
                }
                Assert.True(expected.SetEquals(retrieved));
            }
        }
    }

    internal static async Task<ScanJob> Process(SqliteCatalogue store, ScanWorker worker, Guid source, bool force = false)
    {
        var job = store.EnqueueVisual(source, force);
        Assert.True(await worker.RunNextAsync());
        var result = store.Job(job);
        Assert.Equal(JobState.Completed, result.State);
        return result;
    }

    private static VisualResult Evidence(VisualTarget target, ulong hash)
    {
        var file = target.File;
        var stamp = new BinaryStamp("synthetic-" + file.Row, file.Size, file.ModifiedTicks, file.CreatedTicks, file.Attributes, 1);
        var bytes = SHA256.HashData(file.OccurrenceId.ToByteArray());
        return new VisualResult(target, new VisualEvidence(VisualStatus.Complete, new VisualFingerprint(40, 40, bytes, hash, "fixture"), null),
            stamp, bytes);
    }

    private static object? Execute(Fixture fixture, string sql)
    {
        using var connection = fixture.Connect();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
