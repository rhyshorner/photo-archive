using System.Text.Json;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Semantics;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Management;
using PhotoArchive.Application.Places;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class CompletionDiscoveryTests
{
    internal static async Task<(Guid Source, WindowsArchiveFileSystem Files)> Seed(Fixture fixture, bool multipleFaces = false, byte[]? portrait = null)
    {
        var bytes = portrait ?? VisualFixtures.Encode(240, 160, VisualFixtures.Pattern);
        foreach (var name in new[] { "one.png", "two.png", "three.png" }) File.WriteAllBytes(Path.Combine(fixture.Archive, name), bytes);
        var files = new WindowsArchiveFileSystem(); var source = fixture.Service(files).Register(fixture.Archive, "Synthetic completion fixture");
        fixture.Store.Enqueue(source.Id); while (await fixture.Worker(files).RunNextAsync()) { }
        var provider = new FacialEmbeddingTests.Provider();
        var detector = new FaceTests.Detector(multipleFaces, portrait is not null);
        fixture.Store.EnqueueProcessing(source.Id, new("", false, false, new("unused", "1", "local", "unused", "unused", "", null, 0, false), new()), false, false, false, false,
            discover: false, faces: true, faceProfile: detector.Profile, facial: true, facialProfile: provider.Profile, people: true);
        var worker = new ScanWorker(fixture.Store, files, fixture.Clock, faces: new FaceWorker(fixture.Store, files, new WindowsBinaryFiles(files), detector), facial: new FacialWorker(fixture.Store, files, new WindowsBinaryFiles(files), provider), people: new PeopleWorker(fixture.Store));
        while (await worker.RunNextAsync()) { }
        return (source.Id, files);
    }

    [Fact]
    public async Task Confirmed_search_distinguishes_paths_aliases_and_private_review_text()
    {
        using var fixture = new Fixture();
        var (source, files) = await Seed(fixture);
        var store = fixture.Store;
        var person = store.SaveNamedPerson(new(Guid.NewGuid(), "Rowan", ["Ro"]));
        var face = store.IdentityFaces().First();
        store.ReviewFaces([new(face.Face, face.DecisionVersion)], person.Id);
        var folder = Directory.CreateDirectory(Path.Combine(fixture.Archive, "Rowan"));
        File.Copy(Path.Combine(fixture.Archive, "one.png"), Path.Combine(folder.FullName, "tree.png"));
        store.Enqueue(source);
        while (await fixture.Worker(files).RunNextAsync()) { }

        var broad = store.SearchPhotos(new(Text: "rOwAn", Size: 1));
        Assert.Equal(2, broad.Total);
        Assert.True(broad.More);
        var path = Assert.Single(store.SearchPhotos(new(Text: "Rowan", Field: SearchField.Folder)).Items);
        Assert.Equal("Folder", path.Match);
        var confirmed = Assert.Single(store.SearchPhotos(new(Text: "ROWAN", Field: SearchField.ConfirmedPeople)).Items);
        Assert.Equal(face.Photograph, confirmed.Id);
        Assert.Equal("Confirmed person", confirmed.Match);
        Assert.Equal(confirmed.Id, Assert.Single(store.SearchPhotos(new(Text: "Ro", Field: SearchField.ConfirmedPeople)).Items).Id);
        Assert.Empty(store.SearchPhotos(new(Text: "tree.png", Field: SearchField.ConfirmedPeople)).Items);
        Assert.Equal(path.Id, Assert.Single(store.SearchPhotos(new(Text: "TREE.PNG", Field: SearchField.Filename)).Items).Id);

        store.SaveReviewedDescription(new(path.Id, path.Revision, 0, "Rowan", "On holiday", ["coast"], "human", fixture.Clock.GetUtcNow()));
        Assert.Equal("Reviewed title or description", Assert.Single(store.SearchPhotos(new(Text: "Holiday", Field: SearchField.Description)).Items).Match);
        Assert.Equal("Reviewed description", Assert.Single(store.SearchPhotos(new(Text: "holiday")).Items).Match);
        Assert.Equal("Reviewed keywords", Assert.Single(store.SearchPhotos(new(Text: "Coast", Field: SearchField.Keywords)).Items).Match);
        Assert.Empty(store.SearchPhotos(new(Text: "Rowan", Field: SearchField.Keywords)).Items);
        Assert.Equal(confirmed.Id, Assert.Single(store.SearchPhotos(new(Text: "Rowan", Field: SearchField.ConfirmedPeople)).Items).Id);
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
        Assert.Equal(faces.Length, store.IdentityFaces(person: a.Id).Count);
        Assert.Empty(store.IdentityFaces(person: b.Id));
        Assert.Single(store.IdentityFaces(photograph: faces[0].Photograph));
        Assert.Empty(store.IdentityFaces(person: a.Id, offset: 100));
        using (var reopened = new SqliteCatalogue(f.Catalogue, f.Clock))
            Assert.Equal(faces.Select(x => x.Face).Order(), reopened.IdentityFaces(person: a.Id).Select(x => x.Face).Order());
        Assert.Equal(3, store.SearchPhotos(new(People: [a.Id])).Items.Count);
        Assert.Empty(store.SearchPhotos(new(People: [a.Id, b.Id])).Items);
        var first = store.IdentityFace(faces[0].Face)!; Assert.Equal(a.Id, first.Person);
        Assert.Throws<InventoryPolicyException>(() => store.ReviewFaces([new(first.Face, 0)], b.Id, replace: true));
        Assert.Throws<InventoryPolicyException>(() => store.ReviewFaces([new(first.Face, first.DecisionVersion)], b.Id));
        store.ReviewFaces([new(first.Face, first.DecisionVersion)], b.Id, replace: true);
        Assert.True(Assert.Single(store.IdentityFaces(person: b.Id)).DecisionVersion > first.DecisionVersion);
        Assert.Single(store.SearchPhotos(new(People: [b.Id])).Items);
        var enriched = store.EnrichWithConfirmedPeople(first.Photograph); Assert.True(store.ReadIdentityDescription(first.Photograph)!.Value.Current); Assert.Contains(b.Name, enriched.Text); Assert.DoesNotContain(a.Name, enriched.Text);
        store.RejectSimilarity(first.Face, faces[1].Face); Assert.True(store.SimilarityRejected(faces[1].Face, first.Face));
        Assert.Throws<InventoryPolicyException>(() => store.RejectGroupMembers(run.Id, group.Id, [first.Face, long.MaxValue]));
        Assert.Contains(store.PeopleMembers(run.Id, group.Id), m => m.Evidence.Face == first.Face);
        store.RejectGroupMembers(run.Id, group.Id, [first.Face]); Assert.DoesNotContain(store.PeopleMembers(run.Id, group.Id), m => m.Evidence.Face == first.Face);
        var representative = store.PeopleRepresentative(run.Id, group.Id)!;
        Assert.NotEqual(first.Face, representative.Evidence.Face);
        store.RejectGroupMembers(run.Id, group.Id, [representative.Evidence.Face]);
        Assert.NotEqual(representative.Evidence.Face, store.PeopleRepresentative(run.Id, group.Id)!.Evidence.Face);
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
    public async Task Cross_source_relocation_retains_confirmed_people_events_saved_places_and_albums()
    {
        using var f = new Fixture(); var (source, files) = await Seed(f); var store = f.Store;
        var photo = store.SearchPhotos(new(Sort: PhotoSort.Name)).Items[0];
        var group = Assert.Single(store.PeopleGroups(store.PeopleRuns()[0].Id));
        var face = store.PeopleMembers(store.PeopleRuns()[0].Id, group.Id).Select(m => store.IdentityFace(m.Evidence.Face)!).Single(x => x.Photograph == photo.Id);
        var person = store.SaveNamedPerson(new(Guid.NewGuid(), "Private synthetic person", []));
        store.ReviewFaces([new(face.Face, face.DecisionVersion)], person.Id);
        var occasion = store.SaveArchiveEvent(new(Guid.NewGuid(), "Private synthetic event", "Activity", null, true));
        store.AssociatePhotosToEvent(occasion.Id, [(photo.Id, photo.Revision)]);
        var album = store.SaveAlbum(new VirtualAlbum(Guid.NewGuid(), "Private album")); store.AddToAlbum(album.Id, [photo]);
        var place = store.SavePlace(new(Guid.NewGuid(), "Private synthetic place", null, null, [], new(0, 0), null, false, 0, 0, default, default));
        store.DecidePlaces(place.Id, [photo.Id], PlaceDecision.Confirmed);
        store.SaveReviewedDescription(new(photo.Id, photo.Revision, 0, "Private confirmed title", null, [], "human", f.Clock.GetUtcNow()));
        var policy = new TemporalLocationPolicy();
        var context = ContextualLocationTests.Context("matching pixels");
        var input = ContextualLocationTests.Input(1, false, context);
        var suggestion = ContextualLocationInference.Infer(input, [ContextualLocationTests.Input(2, true, context)], policy);
        var record = new TemporalLocationRecord(photo.Id, photo.Revision, null, "private-fixture-location-review", true, policy,
            input.Capture, suggestion, f.Clock.GetUtcNow(), PlaceDecision.None, false);
        using (var c = f.Connect()) using (var q = c.CreateCommand())
        {
            q.CommandText = """
                INSERT INTO temporal_settings VALUES(@source,@policy);
                INSERT INTO temporal_runs(job_id,occurrence_id,source_id,generation,pack,used_pack,policy,evidence_key,record_json)
                SELECT i.last_job,i.id,i.source_id,s.temporal_generation,NULL,0,@policy,@key,@json FROM occurrences i JOIN sources s ON s.id=i.source_id WHERE i.id=@photo;
                INSERT INTO temporal_current VALUES(@photo,last_insert_rowid());
                """;
            q.Parameters.AddWithValue("@source", source.ToString("N")); q.Parameters.AddWithValue("@photo", photo.Id.ToString("N"));
            q.Parameters.AddWithValue("@policy", policy.Key); q.Parameters.AddWithValue("@key", record.EvidenceKey); q.Parameters.AddWithValue("@json", JsonSerializer.Serialize(record)); q.ExecuteNonQuery();
        }
        store.DecideTemporalLocation(photo.Id, record.EvidenceKey, PlaceDecision.Confirmed);
        var dest = Path.Combine(f.Base, "other-archive"); var backup = Path.Combine(f.Base, "backup"); Directory.CreateDirectory(dest); Directory.CreateDirectory(backup);
        var target = f.Service(files).Register(dest, "Other registered archive"); store.Enqueue(target.Id); while (await f.Worker(files).RunNextAsync()) { }
        var service = new ArchiveOperationService(store, f.Clock); var plan = service.Preview(photo.Id, ArchiveOperationKind.Relocate, backup, dest);
        store.ApproveOperation(plan.Id); service.Execute(plan.Id);
        void Check(Guid expectedSource)
        {
            Assert.Equal(expectedSource, store.OperationTarget(photo.Id).Source.Id);
            Assert.Equal(photo.Revision, store.OperationTarget(photo.Id).Target.Revision);
            Assert.Equal(person.Id, Assert.Single(store.ConfirmedPeople(photo.Id)).Id);
            Assert.Equal(photo.Id, Assert.Single(store.SearchPhotos(new(Event: occasion.Id)).Items).Id);
            Assert.True(Assert.Single(store.AlbumPhotos(album.Id)).Current);
            Assert.Equal(PlaceDecision.Confirmed, Assert.Single(store.SearchPlaces(new(place.Id)).Items).Decision);
            var collections = store.PhotoCollections(photo.Id);
            Assert.Equal(place.Name, Assert.Single(collections.Places));
            Assert.Equal(album.Name, Assert.Single(collections.Albums));
            Assert.Equal(expectedSource, Assert.Single(store.SearchPhotos(new(People: [person.Id])).Items).SourceId);
            Assert.Equal("Private confirmed title", store.ReadReviewedDescription(photo.Id)!.Title);
            var contextual = store.ReadTemporalLocation(photo.Id)!;
            Assert.Equal(PlaceDecision.Confirmed, contextual.Decision); Assert.False(contextual.Current); Assert.False(contextual.DecisionCurrent);
            Assert.Throws<InventoryPolicyException>(() => store.DecideTemporalLocation(photo.Id, record.EvidenceKey, PlaceDecision.Rejected));
        }
        Check(target.Id); service.RestoreOriginal(plan.Id); Check(source);
    }

    [Fact]
    public async Task Unified_lexical_filters_and_events_keep_suggestions_distinct_from_human_review()
    {
        using var f = new Fixture(); var (source, files) = await Seed(f); var store = f.Store;
        var photos = store.SearchPhotos(new(Sort: PhotoSort.Name)).Items;
        Metadata(f, photos[0].Id, "2026-01-01T10:00:00", "red bicycle"); Metadata(f, photos[1].Id, "2026-01-01T10:30:00", "blue bicycle"); Metadata(f, photos[2].Id, "2026-02-01T10:00:00", "red bicycle");
        var captions = store.SearchPhotos(new(Text: "red bicycle"));
        Assert.Equal(2, captions.Items.Count);
        Assert.All(captions.Items, item => Assert.Equal("Observed caption", item.Match));
        Assert.All(store.SearchPhotos(new(Text: "RED Bicycle", Field: SearchField.Description)).Items,
            item => Assert.Equal("Observed title or description", item.Match));
        Assert.Equal(3, store.SearchPhotos(new(Text: "synthetic", Field: SearchField.Camera)).Total);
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
        store.AssociatePhotosToEvent(candidate.Id, members.Select(m => (m.Photo.Id, m.Photo.Revision)).ToArray());
        var confirmedVersions = store.EventPhotos(candidate.Id).Select(m => m.Version).ToArray();
        store.AssociatePhotosToEvent(candidate.Id, members.Select(m => (m.Photo.Id, m.Photo.Revision)).ToArray());
        Assert.Equal(confirmedVersions, store.EventPhotos(candidate.Id).Select(m => m.Version));
        Assert.Equal(2, store.SearchPhotos(new(Event: candidate.Id)).Items.Count);
        var enriched=store.EnrichWithConfirmedPeople(members[0].Photo.Id,includePeople:false,includeEvents:true);Assert.Contains(candidate.Name,enriched.Text);Assert.True(store.ReadIdentityDescription(members[0].Photo.Id)!.Value.Current);
        Assert.Throws<InventoryPolicyException>(() => store.ReviewEvent(candidate.Id, [new(members[0].Photo.Id, members[0].Photo.Revision, members[0].Version)], EventDecision.Rejected));
        var child = store.SaveArchiveEvent(new(Guid.NewGuid(), "Subevent", "Activity", candidate.Id, true));
        Assert.Throws<InventoryPolicyException>(() => store.SaveArchiveEvent(candidate with { Parent = child.Id }));
        var current = store.EventPhotos(candidate.Id)[0]; store.ReviewEvent(candidate.Id, [new(current.Photo.Id, current.Photo.Revision, current.Version)], EventDecision.Rejected);
        Assert.Single(store.SearchPhotos(new(Event: candidate.Id)).Items);
        Assert.Throws<InventoryPolicyException>(() => store.AssociatePhotosToEvent(candidate.Id, [(photos[2].Id, photos[2].Revision), (current.Photo.Id, current.Photo.Revision)]));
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
        Assert.Empty(EventDiscovery.Suggest([a,b with { Date="2026-03-01T12:30:00+10:00" }],default));
        Assert.Empty(EventDiscovery.Suggest([a,b with { Date="2026-03-01T10:02:00" }],default));
        Assert.Empty(EventDiscovery.Suggest([a,b with { Date="2026-03-01" }],default));
        Assert.Single(EventDiscovery.Suggest([a with { Semantic=null, Perceptual=3, VisualProfile="fixture" }, b with { Semantic=null, Perceptual=3, VisualProfile="fixture" }],default));
    }

    [Theory]
    [InlineData(10000)]
    [InlineData(100000)]
    public async Task Catalogue_event_discovery_reuses_proposals_and_preserves_human_membership(int count)
    {
        using var f = new Fixture();
        f.Put("seed.jpg");
        var files = new WindowsArchiveFileSystem();
        var source = f.Service(files).Register(f.Archive, "Synthetic event scale");
        f.Store.Enqueue(source.Id);
        while (await f.Worker(files).RunNextAsync()) { }
        using (var c = f.Connect())
        using (var q = c.CreateCommand())
        {
            q.CommandText = """
                WITH RECURSIVE numbers(n) AS (VALUES(1) UNION ALL SELECT n+1 FROM numbers WHERE n<@count)
                INSERT INTO occurrences(id,source_id,binding,path_key,relative_path,file_name,extension,format,size,modified_ticks,attributes,first_seen,last_seen,revision,last_job)
                SELECT lower(hex(randomblob(16))),source_id,binding,'occasion-'||((n-1)/20)||'/'||n||'.jpg','occasion-'||((n-1)/20)||'/'||n||'.jpg',
                    n||'.jpg',extension,format,size,modified_ticks,attributes,first_seen,last_seen,revision,last_job
                FROM numbers CROSS JOIN occurrences WHERE row_id=1;
                INSERT INTO metadata_runs(occurrence_id,revision,provider_key,input_key,record_json)
                SELECT id,revision,'synthetic','synthetic','{"Assertions":[{"Field":"date","Qualifier":"capture","Value":{"offset":"+00:00"}}]}' FROM occurrences WHERE row_id>1;
                INSERT INTO metadata_current(occurrence_id,revision,run_id,status,capture_date,camera)
                SELECT occurrence_id,revision,id,1,strftime('%Y-%m-%dT%H:%M:%S','2020-01-01',((id-1)/20)||' days',((id-1)%20)||' minutes'),'fixture' FROM metadata_runs;
                """;
            q.Parameters.AddWithValue("@count", count); q.ExecuteNonQuery();
        }
        using var store = new SqliteCatalogue(f.Catalogue, TimeProvider.System);
        var worker = new ScanWorker(store, files, TimeProvider.System, events: new EventWorker(store));
        var watch = Stopwatch.StartNew();
        var job = store.EnqueueEventDiscovery(new(source.Id, "", true));
        while (await worker.RunNextAsync()) { }
        Assert.Equal(count / 20, store.Job(job).Candidates);
        var initialMs = watch.Elapsed.TotalMilliseconds;
        var candidate = store.ArchiveEvents()[0];
        var member = store.EventPhotos(candidate.Id)[0];
        store.SaveArchiveEvent(candidate with { Confirmed = true, Name = "Confirmed synthetic occasion" });
        store.ReviewEvent(candidate.Id, [new(member.Photo.Id, member.Photo.Revision, member.Version)], EventDecision.Confirmed);
        watch.Restart();
        job = store.EnqueueEventDiscovery(new(source.Id, "", true));
        while (await worker.RunNextAsync()) { }
        Assert.Equal(0, store.Job(job).Candidates);
        Assert.Equal(EventDecision.Confirmed, store.EventPhotos(candidate.Id)[0].Decision);
        Assert.Single(store.SearchPhotos(new(Event: candidate.Id)).Items);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(Fixture.FixtureRoot)!, "completion", $"event-catalogue-{count}.json"),
            JsonSerializer.Serialize(new { Count = count, Proposals = count / 20, InitialMs = initialMs, RepeatedMs = watch.Elapsed.TotalMilliseconds }));
    }
    [Theory]
    [InlineData(10000)]
    [InlineData(100000)]
    public void Event_discovery_at_representative_scope_sizes(int count)
    {
        var source = Guid.NewGuid();
        var start = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var rows = Enumerable.Range(0, count).Select(i =>
        {
            var date = start.AddDays(i / 20).AddMinutes(i % 20);
            return new EventObservation(new(i, Guid.NewGuid(), source, "Synthetic", "fixture.jpg", $"occasion-{i / 20}/fixture.jpg", 1,
                FileAvailability.Present, date.ToString("yyyy-MM-dd"), Application.Metadata.MetadataStatus.Complete),
                date.ToString("O"), i + 1, null, null, [], "occasion", "camera");
        }).ToArray();
        var stopwatch = Stopwatch.StartNew();
        var result = EventDiscovery.Suggest(rows, default);
        var elapsed = stopwatch.Elapsed.TotalMilliseconds;
        Assert.Equal(count / 20, result.Count);
        Assert.All(result, p => Assert.Equal(20, p.Members.Count));
        Assert.Equal(count, result.SelectMany(p => p.Members).Select(m => m.Photo.Id).Distinct().Count());
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => EventDiscovery.Suggest(rows, cancelled.Token));
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(Fixture.FixtureRoot)!, "completion", $"event-discovery-{count}.json"),
            JsonSerializer.Serialize(new { Count = count, Proposals = result.Count, ElapsedMs = elapsed, Scope = "Grouping algorithm only" }));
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
