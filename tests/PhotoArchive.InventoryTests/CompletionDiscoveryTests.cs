using System.Text.Json;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Semantics;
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
        var album=store.SaveAlbum(new VirtualAlbum(Guid.NewGuid(),"Fixture album"));store.AddToAlbum(album.Id,[photos[0],photos[1]]);
        Assert.Single(store.SearchPhotos(new(Album:album.Id,Text:"red bicycle")).Items);Assert.Equal(2,store.AlbumPhotos(album.Id).Count);
        store.RemoveFromAlbum(album.Id,[photos[1].Id]);Assert.Single(store.SearchPhotos(new(Album:album.Id)).Items);
        Assert.Empty(store.SearchPhotos(new(Text: "bicycle OR red")).Items);
        var worker = new ScanWorker(store, files, f.Clock, events: new EventWorker(store));
        var job = store.EnqueueEventDiscovery(new(source)); store.Control(job,JobAction.Pause); Assert.False(await worker.RunNextAsync()); store.Control(job,JobAction.Resume); var expired = store.Claim(ScanWorker.LeaseDuration)!; f.Clock.Advance(TimeSpan.FromMinutes(1)); store.RunEventDiscovery(expired, default); Assert.Empty(store.ArchiveEvents()); while (await worker.RunNextAsync()) { } Assert.Equal(1, store.Job(job).Candidates);
        job = store.EnqueueEventDiscovery(new(source)); while (await worker.RunNextAsync()) { } Assert.Equal(0, store.Job(job).Candidates);
        var candidate = Assert.Single(store.ArchiveEvents()); var members = store.EventPhotos(candidate.Id); Assert.Equal(2, members.Count); Assert.All(members, m => Assert.Equal(EventDecision.Suggested, m.Decision));
        Assert.Empty(store.SearchPhotos(new(Event: candidate.Id)).Items);
        candidate = store.SaveArchiveEvent(candidate with { Name = "Fixture outing", Confirmed = true });
        store.ReviewEvent(candidate.Id, members.Select(m => new EventChoice(m.Photo.Id, m.Photo.Revision, m.Version)).ToArray(), EventDecision.Confirmed);
        Assert.Equal(2, store.SearchPhotos(new(Event: candidate.Id)).Items.Count);
        var enriched=store.EnrichWithConfirmedPeople(members[0].Photo.Id,includePeople:false,includeEvents:true);Assert.Contains(candidate.Name,enriched.Text);Assert.True(store.ReadIdentityDescription(members[0].Photo.Id)!.Value.Current);
        Assert.Throws<InventoryPolicyException>(() => store.ReviewEvent(candidate.Id, [new(members[0].Photo.Id, members[0].Photo.Revision, members[0].Version)], EventDecision.Rejected));
        var child = store.SaveArchiveEvent(new(Guid.NewGuid(), "Subevent", "Activity", candidate.Id, true));
        Assert.Throws<InventoryPolicyException>(() => store.SaveArchiveEvent(candidate with { Parent = child.Id }));
        var current = store.EventPhotos(candidate.Id)[0]; store.ReviewEvent(candidate.Id, [new(current.Photo.Id, current.Photo.Revision, current.Version)], EventDecision.Rejected);
        Assert.Single(store.SearchPhotos(new(Event: candidate.Id)).Items);
        using (var c = f.Connect()) using (var q = c.CreateCommand()) { q.CommandText = "UPDATE occurrences SET revision=2"; q.ExecuteNonQuery(); }
        Assert.Empty(store.SearchPhotos(new(Event: candidate.Id)).Items); Assert.Empty(store.SearchPhotos(new(Text: "bicycle")).Items); Assert.All(store.EventPhotos(candidate.Id), m => Assert.False(m.Current));
    }

    [Fact]
    public void Contextual_event_evidence_requires_compatible_visual_and_text_support_for_cross_folder_proposals()
    {
        var source = Guid.NewGuid();
        EventObservation Row(int n, string folder, string[] terms, float[]? vector = null) => new(new(n, Guid.NewGuid(), source,"fixture","image.jpg",folder+"/image.jpg",1,FileAvailability.Present,"2026-03-01",Application.Metadata.MetadataStatus.Complete),
            $"2026-03-01T10:{n:00}:00+10:00", n, null, null, [], "occasion", "camera", TextTokens: terms, SemanticSpace: "test", Semantic: vector);
        var a = Row(1,"one",["market","silver"],[1,0]); var b = Row(2,"two",["market","silver"],[1,0]);
        Assert.Single(EventDiscovery.Suggest([a,b],default));
        Assert.Empty(EventDiscovery.Suggest([a,b with { TextTokens=["market"] }],default));
        Assert.Empty(EventDiscovery.Suggest([a,b with { SemanticSpace="incompatible" }],default));
        Assert.Empty(EventDiscovery.Suggest([a with { Latitude=0,Longitude=0 },b with { Latitude=0,Longitude=10 }],default));
    }

    [Fact]
    public void Opt_in_combined_search_on_retained_100k_synthetic_vectors_and_ocr()
    {
        var prior=Environment.GetEnvironmentVariable("PHOTOARCHIVE_COMPLETION_SCALE"); if(string.IsNullOrWhiteSpace(prior))return;
        prior=Path.GetFullPath(prior); Assert.StartsWith(Fixture.FixtureRoot+Path.DirectorySeparatorChar,prior,StringComparison.OrdinalIgnoreCase);
        using var fixture=new Fixture();
        using(var input=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=prior,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString()))
        using(var dest=fixture.Connect()){input.Open();input.BackupDatabase(dest);}
        using var store=new SqliteCatalogue(fixture.Catalogue,fixture.Clock);
        var space=new EmbeddingSpace("synthetic-random","1","none","synthetic",512); var vector=Enumerable.Repeat(1f,512).ToArray();
        var source=store.Sources()[0].Id; var stopwatch=Stopwatch.StartNew();
        var page=store.SearchPhotos(new(Ocr:"SILVER WILLOW",Source:source,Size:50));var lexicalMs=stopwatch.Elapsed.TotalMilliseconds;Assert.Equal(50,page.Items.Count);Assert.True(page.More);
        stopwatch.Restart(); var next=store.SearchPhotos(new(Ocr:"SILVER WILLOW",Source:source,Offset:50,Size:50));var pagingMs=stopwatch.Elapsed.TotalMilliseconds;Assert.Empty(page.Items.Select(p=>p.Id).Intersect(next.Items.Select(p=>p.Id)));
        stopwatch.Restart();var ranked=store.SearchPhotos(new(Ocr:"SILVER WILLOW",Source:source,Size:30),new(space,vector));var semanticMs=stopwatch.Elapsed.TotalMilliseconds;
        var reference=store.SearchSemantic(space,vector,source,limit:30);Assert.Equal(reference.Select(x=>x.Occurrence),ranked.Items.Select(x=>x.Id));
        var filtered=store.SearchPhotos(new(Path:"image-1",Ocr:"SILVER WILLOW",Source:source,Size:30),new(space,vector));Assert.All(filtered.Items,p=>Assert.Contains("image-1",p.Path));
        var process=Process.GetCurrentProcess();process.Refresh();
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(Fixture.FixtureRoot)!,"completion","combined-search-scale.json"),JsonSerializer.Serialize(new{Count=store.GetOverview().Candidates,LexicalMs=lexicalMs,PagingMs=pagingMs,SemanticMs=semanticMs,ReferenceAgreement=true,PeakWorkingSet=process.PeakWorkingSet64},new JsonSerializerOptions{WriteIndented=true}));
    }
}
