using System.Text.Json;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class CompletionDiscoveryTests
{
    private static async Task<(Guid Source, WindowsArchiveFileSystem Files)> Seed(Fixture fixture)
    {
        var bytes = VisualFixtures.Encode(240, 160, VisualFixtures.Pattern);
        foreach (var name in new[] { "one.png", "two.png", "three.png" }) File.WriteAllBytes(Path.Combine(fixture.Archive, name), bytes);
        var files = new WindowsArchiveFileSystem(); var source = fixture.Service(files).Register(fixture.Archive, "Synthetic completion fixture");
        fixture.Store.Enqueue(source.Id); while (await fixture.Worker(files).RunNextAsync()) { }
        var provider = new FacialEmbeddingTests.Provider();
        fixture.Store.EnqueueProcessing(source.Id, new("", false, false, new("unused", "1", "local", "unused", "unused", "", null, 0, false), new()), false, false, false, false,
            discover: false, faces: true, faceProfile: new FaceTests.Detector().Profile, facial: true, facialProfile: provider.Profile, people: true);
        var worker = new ScanWorker(fixture.Store, files, fixture.Clock, faces: new FaceWorker(fixture.Store, files, new WindowsBinaryFiles(files), new FaceTests.Detector()), facial: new FacialWorker(fixture.Store, files, new WindowsBinaryFiles(files), provider), people: new PeopleWorker(fixture.Store));
        while (await worker.RunNextAsync()) { }
        return (source.Id, files);
    }

    [Fact]
    public async Task Human_identity_group_confirmation_correction_merge_archive_search_and_stale_fencing()
    {
        using var f = new Fixture(); var (source, files) = await Seed(f); var store = f.Store;
        var a = store.SaveNamedPerson(new(Guid.NewGuid(), "Fixture Alice", ["A"])); var b = store.SaveNamedPerson(new(Guid.NewGuid(), "Fixture Bob", []));
        Assert.Equal(a.Id, Assert.Single(store.NamedPeople("A")).Id); // Name or alias literal search.
        var run = store.PeopleRuns()[0]; var group = Assert.Single(store.PeopleGroups(run.Id));
        var faces = store.PeopleMembers(run.Id, group.Id).Select(m => store.IdentityFace(m.Evidence.Face)!).ToArray();
        store.ConfirmPeopleGroup(run.Id, group.Id, faces.Select(x => new IdentityChoice(x.Face, x.DecisionVersion)).ToArray(), a.Id);
        Assert.Equal(3, store.SearchPhotos(new(People: [a.Id])).Items.Count);
        Assert.Empty(store.SearchPhotos(new(People: [a.Id, b.Id])).Items);
        var first = store.IdentityFace(faces[0].Face)!; Assert.Equal(a.Id, first.Person);
        Assert.Throws<InventoryPolicyException>(() => store.ReviewFaces([new(first.Face, 0)], b.Id, replace: true));
        Assert.Throws<InventoryPolicyException>(() => store.ReviewFaces([new(first.Face, first.DecisionVersion)], b.Id));
        store.ReviewFaces([new(first.Face, first.DecisionVersion)], b.Id, replace: true);
        Assert.Single(store.SearchPhotos(new(People: [b.Id])).Items);
        var enriched = store.EnrichWithConfirmedPeople(first.Photograph); Assert.True(store.ReadIdentityDescription(first.Photograph)!.Value.Current); Assert.Contains(b.Name, enriched.Text); Assert.DoesNotContain(a.Name, enriched.Text);
        store.RejectSimilarity(first.Face, faces[1].Face); Assert.True(store.SimilarityRejected(faces[1].Face, first.Face));
        store.RejectGroupMember(run.Id, group.Id, first.Face); Assert.DoesNotContain(store.PeopleMembers(run.Id, group.Id), m => m.Evidence.Face == first.Face);
        store.EnqueuePeople(new(source), true); var worker = new ScanWorker(store, files, f.Clock, people: new PeopleWorker(store)); while (await worker.RunNextAsync()) { }
        Assert.Equal(b.Id, store.IdentityFace(first.Face)!.Person);
        store.MergeNamedPeople(b, a); Assert.False(store.ReadIdentityDescription(first.Photograph)!.Value.Current); Assert.Equal(3, store.SearchPhotos(new(People: [a.Id])).Items.Count); Assert.Empty(store.SearchPhotos(new(People: [b.Id])).Items);
        Assert.True(store.NamedPeople(archived: true).Single(p => p.Id == b.Id).Archived);
        var restored = store.NamedPeople(archived: true).Single(p => p.Id == b.Id); store.SaveNamedPerson(restored with { Archived = false });
        var changed = store.IdentityFace(first.Face)!; store.ReviewFaces([new(changed.Face, changed.DecisionVersion)], null, replace: true);
        Assert.Empty(store.ConfirmedPeople(first.Photograph));
        using (var c = f.Connect()) using (var q = c.CreateCommand()) { q.CommandText = "UPDATE occurrences SET revision=revision+1 WHERE id=@id"; q.Parameters.AddWithValue("@id", faces[1].Photograph.ToString("N")); q.ExecuteNonQuery(); }
        Assert.Empty(store.ConfirmedPeople(faces[1].Photograph)); Assert.Throws<InventoryPolicyException>(() => store.ReviewFaces([new(faces[1].Face, store.IdentityFace(faces[1].Face)!.DecisionVersion)], b.Id, replace: true));
    }

    private static void Metadata(Fixture f, Guid photo, string date, string caption)
    {
        using var c = f.Connect(); using var t = c.BeginTransaction(); using var q = c.CreateCommand(); q.Transaction = t;
        q.CommandText = "INSERT INTO metadata_runs(occurrence_id,revision,provider_key,input_key,record_json) VALUES(@photo,1,'synthetic','synthetic',@json) RETURNING id";
        q.Parameters.AddWithValue("@photo", photo.ToString("N")); q.Parameters.AddWithValue("@json", JsonSerializer.Serialize(new { Assertions = new object[] { new { Field = "caption", Value = caption }, new { Field = "date", Qualifier = "capture", Value = new { local = date, offset = "+10:00" } } } }));
        var run = (long)q.ExecuteScalar()!;
        q.CommandText = "INSERT INTO metadata_current(occurrence_id,revision,run_id,status,capture_date,camera) VALUES(@photo,1,@run,1,@date,'synthetic camera')"; q.Parameters.AddWithValue("@run", run); q.Parameters.AddWithValue("@date", date); q.ExecuteNonQuery(); t.Commit();
    }

    [Fact]
    public async Task Unified_lexical_filters_and_events_keep_suggestions_distinct_from_human_review()
    {
        using var f = new Fixture(); var (source, files) = await Seed(f); var store = f.Store;
        var photos = store.SearchPhotos(new(Sort: PhotoSort.Name)).Items;
        Metadata(f, photos[0].Id, "2026-01-01T10:00:00", "red bicycle"); Metadata(f, photos[1].Id, "2026-01-01T10:30:00", "blue bicycle"); Metadata(f, photos[2].Id, "2026-02-01T10:00:00", "red bicycle");
        Assert.Equal(2, store.SearchPhotos(new(Text: "red bicycle")).Items.Count);
        var hit = Assert.Single(store.SearchPhotos(new(Text: "red bicycle", From: new(2026, 1, 1), Through: new(2026, 1, 31), Source: source, Camera: "synthetic")).Items); Assert.Equal(photos[0].Id, hit.Id);
        var page = store.SearchPhotos(new(Text: "bicycle", Size: 1, Sort: PhotoSort.Name)); Assert.True(page.More); Assert.NotEqual(page.Items[0].Id, store.SearchPhotos(new(Text: "bicycle", Size: 1, Offset: 1, Sort: PhotoSort.Name)).Items[0].Id);
        Assert.Empty(store.SearchPhotos(new(Text: "bicycle OR red")).Items);
        var worker = new ScanWorker(store, files, f.Clock, events: new EventWorker(store));
        var job = store.EnqueueEventDiscovery(new(source)); store.Control(job,JobAction.Pause); Assert.False(await worker.RunNextAsync()); store.Control(job,JobAction.Resume); var expired = store.Claim(ScanWorker.LeaseDuration)!; f.Clock.Advance(TimeSpan.FromMinutes(1)); store.RunEventDiscovery(expired, default); Assert.Empty(store.ArchiveEvents()); while (await worker.RunNextAsync()) { } Assert.Equal(1, store.Job(job).Candidates);
        job = store.EnqueueEventDiscovery(new(source)); while (await worker.RunNextAsync()) { } Assert.Equal(0, store.Job(job).Candidates);
        var candidate = Assert.Single(store.ArchiveEvents()); var members = store.EventPhotos(candidate.Id); Assert.Equal(2, members.Count); Assert.All(members, m => Assert.Equal(EventDecision.Suggested, m.Decision));
        Assert.Empty(store.SearchPhotos(new(Event: candidate.Id)).Items);
        candidate = store.SaveArchiveEvent(candidate with { Name = "Fixture outing", Confirmed = true });
        store.ReviewEvent(candidate.Id, members.Select(m => new EventChoice(m.Photo.Id, m.Photo.Revision, m.Version)).ToArray(), EventDecision.Confirmed);
        Assert.Equal(2, store.SearchPhotos(new(Event: candidate.Id)).Items.Count);
        Assert.Throws<InventoryPolicyException>(() => store.ReviewEvent(candidate.Id, [new(members[0].Photo.Id, members[0].Photo.Revision, members[0].Version)], EventDecision.Rejected));
        var child = store.SaveArchiveEvent(new(Guid.NewGuid(), "Subevent", "Activity", candidate.Id, true));
        Assert.Throws<InventoryPolicyException>(() => store.SaveArchiveEvent(candidate with { Parent = child.Id }));
        var current = store.EventPhotos(candidate.Id)[0]; store.ReviewEvent(candidate.Id, [new(current.Photo.Id, current.Photo.Revision, current.Version)], EventDecision.Rejected);
        Assert.Single(store.SearchPhotos(new(Event: candidate.Id)).Items);
        using (var c = f.Connect()) using (var q = c.CreateCommand()) { q.CommandText = "UPDATE occurrences SET revision=2"; q.ExecuteNonQuery(); }
        Assert.Empty(store.SearchPhotos(new(Event: candidate.Id)).Items); Assert.Empty(store.SearchPhotos(new(Text: "bicycle")).Items); Assert.All(store.EventPhotos(candidate.Id), m => Assert.False(m.Current));
    }
}
