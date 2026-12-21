using System.Text.Json;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class PeopleTests
{
    private static readonly FacialProfile Profile = new("synthetic", "fixture", "test", "test", "test", 128, "synthetic");
    internal static PeopleFace Face(long id, double angle, Guid? photograph = null)
    {
        var v = new float[128]; v[0] = (float)Math.Cos(angle * Math.PI / 180); v[1] = (float)Math.Sin(angle * Math.PI / 180);
        return new(id, id, photograph ?? new Guid((int)id, 0, 0, new byte[8]), Profile, v);
    }
    private static PeopleResult Discover(params PeopleFace[] faces) => RecurringPeople.Discover(faces, new(), id => "group-" + id);

    [Fact]
    public void Complete_link_blocks_chains_and_deterministic_order_preserves_independent_groups_and_singletons()
    {
        var rows = new[] { Face(1, 0), Face(2, 30), Face(3, 60), Face(4, 180), Face(5, 185), Face(6, 270) };
        var result = Discover(rows); Assert.Equal(2, result.Groups.Count); Assert.Equal(2, result.Members.Count(m => m.Group is null));
        Assert.DoesNotContain(result.Groups, g => result.Members.Count(m => m.Group == g.Id && m.Face is 1 or 2 or 3) == 3);
        Assert.Equal(JsonSerializer.Serialize(result), JsonSerializer.Serialize(Discover(rows.Reverse().ToArray())));
        Assert.Contains(result.Members, m => m.Face == 3 && m.Strength == PeopleMembership.Unassigned);
    }

    [Fact]
    public void Competing_groups_duplicate_vectors_cooccurrence_outliers_and_incompatible_profiles()
    {
        // Anchors 70 degrees apart cannot join; a 35 degree face competes equally for both.
        var result = Discover(Face(1, 0), Face(2, 0), Face(3, 70), Face(4, 70), Face(5, 35), Face(6, 180), Face(7, 181) with { Profile = Profile with { Preprocessing = "other" } });
        Assert.Equal(2, result.Groups.Count); var ambiguous = Assert.Single(result.Members, m => m.Strength == PeopleMembership.Ambiguous); Assert.Equal(5, ambiguous.Face); Assert.NotNull(ambiguous.Competitor);
        var photo = Guid.NewGuid(); result = Discover(Face(1, 0, photo), Face(2, 0, photo), Face(3, 0));
        Assert.Single(result.Groups); Assert.Contains(result.Members, m => m.Face == 2 && m.Group is null && m.Reason.Contains("same photograph", StringComparison.Ordinal));
        Assert.Equal(2, result.Groups[0].Photographs);
        Assert.Throws<ArgumentException>(() => Discover(Face(1, 0) with { Vector = new float[128] }));
        Assert.Throws<ArgumentException>(() => RecurringPeople.Discover([], new(.45), id => id.ToString()));
    }

    [Fact]
    public void Incremental_membership_never_merges_existing_groups_and_stale_references_rebuild()
    {
        var rows = new[] { Face(1, 0), Face(2, 0), Face(3, 70), Face(4, 70) }; var initial = Discover(rows);
        var incremental = RecurringPeople.Discover([.. rows, Face(5, 35), Face(6, 2)], new(), id => "group-" + id, initial);
        Assert.True(incremental.Incremental); Assert.Equal(2, incremental.Groups.Count); Assert.Contains(incremental.Members, m => m.Face == 5 && m.Strength == PeopleMembership.Ambiguous);
        Assert.Equal(initial.Groups[0].Id, incremental.Members.Single(m => m.Face == 6).Group);
        var rebuilt = RecurringPeople.Discover([.. rows, Face(5, 35), Face(6, 2)], new(), id => "group-" + id);
        Assert.Equal(rebuilt.Members, incremental.Members);
        Assert.False(RecurringPeople.Discover(rows.Select(f => f with { VectorId = f.VectorId + 100 }).ToArray(), new(), id => id.ToString(), initial).Incremental);
        using var cancel = new CancellationTokenSource(); cancel.Cancel(); Assert.ThrowsAny<OperationCanceledException>(() => RecurringPeople.Discover(rows, new(), id => "g" + id, cancellation: cancel.Token));
    }

    [Fact]
    public void All_member_constraint_unequal_groups_and_resource_bounds_prefer_abstention()
    {
        var chain = Discover(Face(1, 0), Face(2, -30), Face(3, 40));
        Assert.Contains(chain.Members, m => m.Face == 3 && m.Group is null && m.Reason.Contains("chaining blocked", StringComparison.Ordinal));
        var rows = Enumerable.Range(1, 65).Select(n => Face(n, 0))
            .Concat(Enumerable.Range(66, 3).Select(n => Face(n, 150))).Append(Face(69, 270)).ToArray();
        var result = Discover(rows); Assert.Equal(new[] { 64, 3 }, result.Groups.Select(g => g.Faces));
        Assert.Equal(2, result.Members.Count(m => m.Group is null)); Assert.Contains(result.Members, m => m.Face == 65 && m.Reason.Contains("size bound", StringComparison.Ordinal));
        Assert.True(result.Comparisons < 20_000);
    }

    private static async Task<(WindowsArchiveFileSystem Files, Guid Source)> Seed(Fixture f)
    {
        Directory.CreateDirectory(Path.Combine(f.Archive, "selected", "nested")); var bytes = VisualFixtures.Encode(240, 160, VisualFixtures.Pattern);
        File.WriteAllBytes(Path.Combine(f.Archive, "selected", "one.png"), bytes); File.WriteAllBytes(Path.Combine(f.Archive, "selected", "two.png"), bytes);
        File.WriteAllBytes(Path.Combine(f.Archive, "selected", "nested", "three.png"), bytes); f.Put("selected/one.xmp", "unchanged companion");
        var files = new WindowsArchiveFileSystem(); var source = f.Service(files).Register(f.Archive, "Synthetic people fixture"); f.Store.Enqueue(source.Id); while (await f.Worker(files).RunNextAsync()) { }
        return (files, source.Id);
    }
    private static ScanWorker Worker(Fixture f, WindowsArchiveFileSystem files) => new(f.Store, files, f.Clock,
        faces: new FaceWorker(f.Store, files, new WindowsBinaryFiles(files), new FaceTests.Detector()),
        facial: new FacialWorker(f.Store, files, new WindowsBinaryFiles(files), new FacialEmbeddingTests.Provider()), people: new PeopleWorker(f.Store));

    [Fact]
    public async Task Durable_scope_dependencies_cached_reuse_atomic_publication_stale_and_original_integrity()
    {
        using var f = new Fixture(); var (files, source) = await Seed(f); var worker = Worker(f, files);
        var scope = new PeopleScope(source, "selected");
        f.Store.EnqueuePeople(scope); while (await worker.RunNextAsync()) { }
        Assert.Empty(f.Store.PeopleGroups(f.Store.PeopleRuns()[0].Id)); Assert.All(f.Store.GetInventory(new()).Items, i => Assert.Equal(FaceStatus.Pending, i.FaceState));
        var hashes = Directory.GetFiles(f.Archive, "*", SearchOption.AllDirectories).ToDictionary(p => p, Infrastructure.Geography.GeographicPackFiles.Hash);
        var provider = new FacialEmbeddingTests.Provider();
        var workflow = f.Store.EnqueueProcessing(source, new("selected", false, false, new("unused", "1", "local", "unused", "unused", "", null, 0, false), new()), false, false, false, false,
            discover: false, faces: true, faceProfile: new FaceTests.Detector().Profile, facial: true, facialProfile: provider.Profile, people: true);
        Assert.Equal(new[] { JobKind.FaceDetection, JobKind.FacialEmbeddings, JobKind.RecurringPeople }, f.Store.ProcessingJobs(workflow).Select(j => j.Kind));
        Assert.True(await worker.RunNextAsync()); Assert.True(await worker.RunNextAsync());
        Assert.Empty(f.Store.PeopleGroups(f.Store.PeopleRuns()[0].Id)); // No partial grouping stage published.
        Assert.True(await worker.RunNextAsync()); var run = f.Store.PeopleRuns()[0]; var group = Assert.Single(f.Store.PeopleGroups(run.Id)); Assert.Equal(2, group.Faces); Assert.Equal(2, group.Photographs);
        Assert.True(f.Store.PeopleRunCurrent(run, default)); Assert.Equal(2, f.Store.PeopleMembers(run.Id, group.Id, photographs: true).Count);
        var reuse = f.Store.EnqueuePeople(scope); var cachedWorker = new ScanWorker(f.Store, files, f.Clock, people: new PeopleWorker(f.Store)); while (await cachedWorker.RunNextAsync()) { }
        Assert.Equal(run.Id, f.Store.PeopleRuns()[0].Id); Assert.Equal(2, f.Store.Job(reuse).Skipped); // No inference providers installed.
        using (var c = f.Connect()) using (var q = c.CreateCommand()) { q.CommandText = "UPDATE sources SET availability=1"; q.ExecuteNonQuery(); }
        f.Store.EnqueuePeople(scope); while (await cachedWorker.RunNextAsync()) { } Assert.True(f.Store.PeopleRunCurrent(run, default));
        var rebuild = f.Store.EnqueuePeople(scope, true); while (await cachedWorker.RunNextAsync()) { } Assert.Equal(group.Id, Assert.Single(f.Store.PeopleGroups(f.Store.PeopleRuns()[0].Id)).Id);
        var all = f.Store.EnqueuePeople(new(null)); while (await cachedWorker.RunNextAsync()) { } Assert.False(f.Store.PeopleRunCurrent(f.Store.PeopleRuns().Single(r => r.Job == rebuild), default));
        Assert.Single(f.Store.PeopleRuns(), r => r.Current);
        using (var c = f.Connect()) using (var q = c.CreateCommand()) { q.CommandText = "UPDATE occurrences SET revision=revision+1 WHERE file_name='one.png'"; q.ExecuteNonQuery(); }
        Assert.False(f.Store.PeopleRunCurrent(f.Store.PeopleRuns()[0], default));
        f.Store.EnqueuePeople(scope); while (await cachedWorker.RunNextAsync()) { } Assert.Empty(f.Store.PeopleGroups(f.Store.PeopleRuns()[0].Id));
        Assert.All(hashes, p => Assert.Equal(p.Value, Infrastructure.Geography.GeographicPackFiles.Hash(p.Key)));
    }

    [Fact]
    public async Task Pause_restart_expired_lease_cancellation_and_changed_snapshot_never_publish_partial_results()
    {
        using var f = new Fixture(); var (files, source) = await Seed(f); var job = f.Store.EnqueuePeople(new(source, "selected"));
        f.Store.Control(job, JobAction.Pause); Assert.Null(f.Store.Claim(ScanWorker.LeaseDuration)); f.Store.Control(job, JobAction.Resume);
        var expired = f.Store.Claim(ScanWorker.LeaseDuration)!; var snapshot = f.Store.ReadPeopleSnapshot(expired, default);
        f.Clock.Advance(TimeSpan.FromMinutes(1)); var recovered = f.Store.Claim(ScanWorker.LeaseDuration)!; Assert.True(recovered.Recovered);
        Assert.False(f.Store.PublishPeople(expired, snapshot, new([], [], 0, false), default)); Assert.Empty(f.Store.PeopleRuns());
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new PeopleWorker(f.Store).ProcessAsync(recovered, cancelled.Token)); Assert.Empty(f.Store.PeopleRuns());
        f.Store.Release(recovered); using (var reopened = new SqliteCatalogue(f.Catalogue, f.Clock))
        { var worker = new ScanWorker(reopened, files, f.Clock, people: new PeopleWorker(reopened)); Assert.True(await worker.RunNextAsync()); Assert.Equal(JobState.Completed, reopened.Job(job).State); }
        job = f.Store.EnqueuePeople(new(source, "selected"), true); var lease = f.Store.Claim(ScanWorker.LeaseDuration)!; snapshot = f.Store.ReadPeopleSnapshot(lease, default);
        f.Store.Control(job, JobAction.Cancel); Assert.False(f.Store.PublishPeople(lease, snapshot, new([], [], 0, false), default)); Assert.Single(f.Store.PeopleRuns());
        Assert.Throws<ArchiveReadException>(() => f.Store.EnqueuePeople(new(source, "../outside")));
    }

    [Fact]
    public void Schema_seventeen_migrates_additively_and_keeps_existing_catalogue()
    {
        using var f = new Fixture(); using (var c = f.Connect()) using (var q = c.CreateCommand())
        { q.CommandText = "DROP TABLE album_members;DROP TABLE virtual_albums;DROP TABLE original_content_fences;DROP TABLE archive_operation_history;DROP TABLE archive_operation_steps;DROP TABLE archive_operations;DROP TRIGGER reviewed_description_insert;DROP TABLE reviewed_description_text;DROP TABLE description_reviews;DROP TRIGGER description_text_insert;DROP TRIGGER observation_text_insert;DROP TRIGGER observation_text_update;DROP TABLE description_text;DROP TABLE observation_text;DROP INDEX metadata_capture;DROP TABLE event_jobs;DROP TABLE event_review_history;DROP TABLE event_members;DROP TABLE archive_events;DROP TABLE identity_descriptions;DROP TABLE identity_pair_rejections;DROP TABLE identity_group_rejections;DROP TABLE identity_current;DROP TABLE identity_reviews;DROP TABLE named_people;DROP TABLE people_members;DROP TABLE people_groups;DROP TABLE people_runs;DROP TABLE people_jobs;PRAGMA user_version=17"; q.ExecuteNonQuery(); }
        using var reopened = new SqliteCatalogue(f.Catalogue, f.Clock); Assert.Empty(reopened.PeopleRuns());
        using var connection = f.Connect(); using var command = connection.CreateCommand(); command.CommandText = "PRAGMA foreign_key_check"; using var reader = command.ExecuteReader(); Assert.False(reader.Read());
    }

    [Fact]
    public async Task Incremental_addition_continuity_profile_fence_and_publication_failure_rollback()
    {
        using var f = new Fixture(); var (files, source) = await Seed(f); var worker = Worker(f, files); var provider = new FacialEmbeddingTests.Provider();
        long Queue(bool discover = false) => f.Store.EnqueueProcessing(source, new("selected", false, false, new("unused", "1", "local", "unused", "unused", "", null, 0, false), new()), false, false, false, false,
            discover: discover, faces: true, faceProfile: new FaceTests.Detector().Profile, facial: true, facialProfile: provider.Profile, people: true);
        Queue(); while (await worker.RunNextAsync()) { } var original = f.Store.PeopleRuns()[0]; var group = Assert.Single(f.Store.PeopleGroups(original.Id));
        File.WriteAllBytes(Path.Combine(f.Archive, "selected", "new.png"), VisualFixtures.Encode(240, 160, VisualFixtures.Pattern));
        Queue(true); while (await worker.RunNextAsync()) { } var added = f.Store.PeopleRuns()[0]; Assert.True(added.Incremental);
        var extended = Assert.Single(f.Store.PeopleGroups(added.Id)); Assert.Equal(group.Id, extended.Id); Assert.Equal(3, extended.Faces);
        var job = f.Store.EnqueuePeople(new(source, "selected"), true); var lease = f.Store.Claim(ScanWorker.LeaseDuration)!; var snapshot = f.Store.ReadPeopleSnapshot(lease, default);
        var result = RecurringPeople.Discover(snapshot.Faces, snapshot.Profile, id => "test-" + id);
        using (var c = f.Connect()) using (var q = c.CreateCommand())
        { q.CommandText = "CREATE TRIGGER fail_people_fixture BEFORE INSERT ON people_members BEGIN SELECT RAISE(ABORT,'synthetic interruption'); END"; q.ExecuteNonQuery(); }
        Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => f.Store.PublishPeople(lease, snapshot, result, default));
        Assert.Equal(added.Id, f.Store.PeopleRuns()[0].Id); Assert.True(f.Store.PeopleRunCurrent(added, default));
        using (var c = f.Connect()) using (var q = c.CreateCommand())
        { q.CommandText = "DROP TRIGGER fail_people_fixture;UPDATE people_jobs SET profile='changed' WHERE job_id=" + job; q.ExecuteNonQuery(); }
        Assert.Throws<ArchiveReadException>(() => f.Store.PublishPeople(lease, snapshot, result, default)); f.Store.Control(job, JobAction.Cancel);
        job = f.Store.EnqueuePeople(new(source, "selected"), true); lease = f.Store.Claim(ScanWorker.LeaseDuration)!; snapshot = f.Store.ReadPeopleSnapshot(lease, default);
        using (var c = f.Connect()) using (var q = c.CreateCommand()) { q.CommandText = "UPDATE occurrences SET revision=revision+1 WHERE file_name='new.png'"; q.ExecuteNonQuery(); }
        Assert.Throws<ArchiveReadException>(() => f.Store.PublishPeople(lease, snapshot, result, default)); f.Store.Control(job, JobAction.Cancel);
        Assert.Throws<InventoryPolicyException>(() => { f.Store.EnqueuePeople(new(source, "selected")); f.Store.EnqueuePeople(new(null)); });
    }
}
