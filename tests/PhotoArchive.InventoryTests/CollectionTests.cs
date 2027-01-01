using System.Security.Cryptography;
using System.Text.Json;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Places;
using PhotoArchive.Application.Semantics;
using PhotoArchive.Infrastructure.Geography;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.BinaryIdentity;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class CollectionTests
{
    [Fact]
    public async Task Inspector_reports_current_unreviewed_faces_alongside_confirmed_people()
    {
        using var fixture = new Fixture();
        await CompletionDiscoveryTests.Seed(fixture, multipleFaces: true);
        var store = fixture.Store;
        var photo = store.IdentityFaces()[0].Photograph;
        var faces = store.IdentityFaces(photo);
        Assert.Equal(2, faces.Count);
        var person = store.SaveNamedPerson(new(Guid.NewGuid(), "Mixed photograph", []));
        store.ReviewFaces([new(faces[0].Face, 0)], person.Id);
        Assert.True(store.HasUnreviewedFaces(photo));
        Assert.Equal(person.Id, Assert.Single(store.ConfirmedPeople(photo)).Id);
        store.ReviewFaces([new(faces[1].Face, 0)], null, reject: true);
        Assert.False(store.HasUnreviewedFaces(photo));
        Assert.Equal(person.Id, Assert.Single(store.ConfirmedPeople(photo)).Id);
    }

    [Fact]
    public async Task Additional_matches_exclude_a_distractor_without_assigning_any_candidate()
    {
        using var fixture = new Fixture();
        await CompletionDiscoveryTests.Seed(fixture);
        var store = fixture.Store;
        var faces = store.IdentityFaces().OrderBy(f => f.Face).ToArray();
        var person = store.SaveNamedPerson(new(Guid.NewGuid(), "Reference", []));
        store.ReviewFaces([new(faces[0].Face, 0)], person.Id);
        using var connection = fixture.Connect();
        using var change = connection.CreateCommand();
        change.CommandText = "UPDATE facial_vectors SET vector=$vector WHERE face_id=$face";
        change.Parameters.AddWithValue("$vector", SemanticVectors.Encode([0, 1]));
        change.Parameters.AddWithValue("$face", faces[2].Face);
        Assert.Equal(1, change.ExecuteNonQuery());
        var candidate = Assert.Single(store.FindMore(person.Id));
        Assert.Equal(faces[1].Face, candidate.Face.Face);
        Assert.Equal(faces[0].Face, Assert.Single(store.IdentityFaces(person: person.Id)).Face);
    }

    [Fact]
    public async Task Forced_detection_preserves_confirmed_cover_without_assigning_new_detections()
    {
        using var fixture = new Fixture();
        var (source, files) = await CompletionDiscoveryTests.Seed(fixture);
        var store = fixture.Store;
        var person = store.SaveNamedPerson(new(Guid.NewGuid(), "Cover after processing", []));
        var chosen = store.IdentityFaces()[0];
        store.ReviewFaces([new(chosen.Face, chosen.DecisionVersion)], person.Id);
        var cover = new PersonCover(chosen.Photograph, chosen.Face, -.1, .2, 1.4);
        store.SavePersonCover(store.NamedPersonById(person.Id)!, cover);
        var detector = new FaceTests.Detector(portrait: true);
        var job = store.EnqueueProcessing(source, DescriptionJobTests.Scope() with { Folder = "", Force = true },
            false, false, false, false, discover: false, faces: true, faceProfile: detector.Profile);
        var worker = new ScanWorker(store, files, fixture.Clock,
            faces: new FaceWorker(store, files, new WindowsBinaryFiles(files), detector));
        while (await worker.RunNextAsync()) { }
        Assert.Equal(JobState.Completed, store.Job(job).State);
        Assert.True(detector.Calls > 0);
        using var reopened = new SqliteCatalogue(fixture.Catalogue, fixture.Clock);
        Assert.Equal(cover, reopened.ReadPersonCover(person.Id));
        Assert.False(reopened.IdentityFace(chosen.Face)!.Current);
        Assert.All(reopened.IdentityFaces(chosen.Photograph), face => Assert.Null(face.Person));
        Assert.Equal(cover, Assert.Single(reopened.Collections(CollectionKind.People, "", CollectionSort.Name, 0).Items).CustomCover);
    }

    [Fact]
    public async Task People_queue_and_additional_matches_respect_review_decisions()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        Assert.Empty(store.PeopleQueue(ReviewFilter.AwaitingReview, 0, default).Groups);
        var (source, files) = await CompletionDiscoveryTests.Seed(fixture);
        var queue = store.PeopleQueue(ReviewFilter.AwaitingReview, 0, default);
        var group = Assert.Single(queue.Groups);
        Assert.Equal((0L, 1L, 3L), (queue.Named, queue.Suggested, queue.Outstanding));
        var rows = store.ReviewCandidates(group.Run, group.Id);
        var name = new NamedPerson(Guid.NewGuid(), "Synthetic reviewer", []);
        var choice = new IdentityChoice(rows[0].Face.Face, 0);
        Assert.Throws<InventoryPolicyException>(() => store.ReviewSelection([choice, new(long.MaxValue, 0)], name, false, false, group.Run, group.Id));
        Assert.Null(store.NamedPersonById(name.Id));
        store.ReviewSelection([choice], name, false, false, group.Run, group.Id);
        name = store.NamedPersonById(name.Id)!;
        Assert.Equal(2, Assert.Single(store.PeopleQueue(ReviewFilter.AwaitingReview, 0, default).Groups).Remaining);
        Assert.Equal(name.Id, store.SuggestedIdentity(group.Run, group.Id, default)!.Id);
        var matches = store.FindMore(name.Id);
        Assert.Equal(2, matches.Count);
        Assert.All(matches, m => Assert.Equal(1, m.Score, 5));
        Assert.Single(store.IdentityFaces(person: name.Id));
        store.RejectSimilarity(matches[0].Face.Face, choice.Face);
        Assert.Throws<InventoryPolicyException>(() => store.ReviewSelection([new(matches[0].Face.Face, 0)], name, false, false, matches: [matches[0]]));
        var match = Assert.Single(store.FindMore(name.Id));
        store.ReviewSelection([new(match.Face.Face, 0)], name, false, false, matches: [match]);
        store.ReviewSelection([new(matches[0].Face.Face, 0)], null, true, false, group.Run, group.Id);
        Assert.Empty(store.FindMore(name.Id));
        Assert.Empty(store.PeopleQueue(ReviewFilter.AwaitingReview, 0, default).Groups);
        var completed = Assert.Single(store.PeopleQueue(ReviewFilter.Reviewed, 0, default).Groups);
        Assert.Equal((2L, 1L, 0L, name.Name), (completed.Confirmed, completed.Rejected, completed.Remaining, completed.AssignedName));
        var rejected = Assert.Single(store.ReviewCandidates(group.Run, group.Id), c => c.Face.Rejected).Face;
        Assert.Throws<InventoryPolicyException>(() => store.ReviewSelection([new(rejected.Face, rejected.DecisionVersion)], name, false, false, group.Run, group.Id));
        store.ReviewSelection([new(rejected.Face, rejected.DecisionVersion)], name, false, true, group.Run, group.Id);
        Assert.Contains("Rejected", store.ReviewHistory(rejected.Face));
        Assert.Contains(name.Name, store.ReviewHistory(rejected.Face));
        store.EnqueuePeople(new(source), true);
        var worker = new ScanWorker(store, files, fixture.Clock, people: new PeopleWorker(store));
        while (await worker.RunNextAsync()) { }
        Assert.Throws<InventoryPolicyException>(() => store.ReviewSelection([choice], null, true, false, group.Run, group.Id));
        using var reopened = new SqliteCatalogue(fixture.Catalogue, fixture.Clock);
        Assert.Equal(3, Assert.Single(reopened.PeopleQueue(ReviewFilter.All, 0, default).Groups).Confirmed);
        Assert.Empty(reopened.PeopleQueue(ReviewFilter.AwaitingReview, 0, default).Groups);
    }

    [Fact]
    public async Task Review_priority_paging_and_assigning_separate_groups_to_one_person()
    {
        using var fixture = new Fixture();
        var (source, files) = await CompletionDiscoveryTests.Seed(fixture);
        var store = fixture.Store;
        var folder = Directory.CreateDirectory(Path.Combine(fixture.Archive, "second")).FullName;
        foreach (var name in new[] { "four.png", "five.png" })
            File.WriteAllBytes(Path.Combine(folder, name), VisualFixtures.Encode(240, 160, VisualFixtures.Pattern));
        store.Enqueue(source);
        while (await fixture.Worker(files).RunNextAsync()) { }
        var detector = new FaceTests.Detector();
        var provider = new FacialEmbeddingTests.Provider();
        var reads = new WindowsBinaryFiles(files);
        var worker = new ScanWorker(store, files, fixture.Clock, faces: new FaceWorker(store, files, reads, detector),
            facial: new FacialWorker(store, files, reads, provider), people: new PeopleWorker(store));
        store.EnqueueProcessing(source, new("second", false, false, new("unused", "1", "local", "unused", "unused", "", null, 0, false), new()),
            false, false, false, false, discover: false, faces: true, faceProfile: detector.Profile,
            facial: true, facialProfile: provider.Profile, people: true);
        while (await worker.RunNextAsync()) { }
        var first = store.PeopleQueue(ReviewFilter.AwaitingReview, 0, default, limit: 1);
        Assert.Equal(2, first.Matching);
        var large = Assert.Single(first.Groups);
        Assert.Equal(3, large.Remaining);
        var small = Assert.Single(store.PeopleQueue(ReviewFilter.AwaitingReview, 1, default, limit: 1).Groups);
        Assert.Equal(2, small.Remaining);
        var person = store.SaveNamedPerson(new(Guid.NewGuid(), "Group reviewer", []));
        foreach (var group in new[] { large, small })
        {
            var choices = store.ReviewCandidates(group.Run, group.Id).Select(c => new IdentityChoice(c.Face.Face, 0)).ToArray();
            store.ReviewSelection(choices, person, false, false, group.Run, group.Id);
        }
        Assert.Equal(5, store.IdentityFaces(person: person.Id).Count);
        Assert.Empty(store.PeopleQueue(ReviewFilter.AwaitingReview, 0, default).Groups);
        Assert.All(store.PeopleQueue(ReviewFilter.Reviewed, 0, default).Groups, g => Assert.Equal(person.Name, g.AssignedName));
    }

    [Fact]
    public async Task Schema_29_backup_and_migration_preserve_confirmed_faces()
    {
        using var fixture = new Fixture();
        await CompletionDiscoveryTests.Seed(fixture);
        var person = fixture.Store.SaveNamedPerson(new(Guid.NewGuid(), "Migration fixture", []));
        var face = fixture.Store.IdentityFaces()[0];
        fixture.Store.ReviewFaces([new(face.Face, 0)], person.Id);
        using (var connection = fixture.Connect())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "DROP TABLE person_covers; PRAGMA user_version=29";
            command.ExecuteNonQuery();
        }
        using var upgraded = new SqliteCatalogue(fixture.Catalogue, fixture.Clock);
        var saved = Assert.Single(upgraded.IdentityFaces(person: person.Id));
        Assert.Equal(face.Face, saved.Face);
        Assert.Null(upgraded.ReadPersonCover(person.Id));
        var backup = Assert.Single(Directory.GetFiles(Path.Combine(fixture.Catalogue, "migration-backups"), "catalogue-schema-29-before-31-*.sqlite"));
        using var prior = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={backup};Mode=ReadOnly;Pooling=False");
        prior.Open();
        using var query = prior.CreateCommand();
        query.CommandText = "SELECT COUNT(*) FROM identity_reviews";
        Assert.Equal(1L, query.ExecuteScalar());
    }

    [Fact]
    public async Task Cover_is_private_fenced_and_survives_rediscovery_and_reopen()
    {
        using var fixture = new Fixture();
        var (source, files) = await CompletionDiscoveryTests.Seed(fixture, multipleFaces: true);
        var store = fixture.Store;
        File.WriteAllText(Path.Combine(fixture.Archive, "one.png.xmp"), "<synthetic>unchanged</synthetic>");
        var hashes = DiscoveryTests.Snapshot(fixture.Archive);
        var person = store.SaveNamedPerson(new(Guid.NewGuid(), "Cover fixture", []));
        var faces = store.IdentityFaces();
        var chosen = faces[^1];
        var cover = new PersonCover(chosen.Photograph, chosen.Face, .25, -.3, 1.6);
        Assert.Throws<InventoryPolicyException>(() => store.SavePersonCover(person, cover));
        store.ReviewFaces(faces.Select(f => new IdentityChoice(f.Face, f.DecisionVersion)).ToArray(), person.Id);
        var decisions = store.IdentityFaces(person: person.Id).ToArray();
        string Vectors()
        {
            using var c = fixture.Connect();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT group_concat(hex(vector)) FROM facial_vectors ORDER BY id";
            return (string)q.ExecuteScalar()!;
        }
        var vectors = Vectors();
        store.SavePersonCover(person, cover);
        Assert.Throws<InventoryPolicyException>(() => store.SavePersonCover(person, null));
        store.EnqueuePeople(new(source), true);
        var worker = new ScanWorker(store, files, fixture.Clock, people: new PeopleWorker(store));
        while (await worker.RunNextAsync()) { }
        using var reopened = new SqliteCatalogue(fixture.Catalogue, fixture.Clock);
        Assert.Equal(cover, reopened.ReadPersonCover(person.Id));
        Assert.Equal(cover, Assert.Single(reopened.Collections(CollectionKind.People, "", CollectionSort.Name, 0).Items).CustomCover);
        using (var c = fixture.Connect())
        using (var q = c.CreateCommand())
        {
            q.CommandText = "UPDATE sources SET availability=1";
            q.ExecuteNonQuery();
            Assert.Null(Assert.Single(reopened.Collections(CollectionKind.People, "", CollectionSort.Name, 0).Items).CustomCover);
            Assert.Equal(cover, reopened.ReadPersonCover(person.Id));
            q.CommandText = "UPDATE sources SET availability=0";
            q.ExecuteNonQuery();
        }
        Assert.Equal(cover, Assert.Single(reopened.Collections(CollectionKind.People, "", CollectionSort.Name, 0).Items).CustomCover);
        Assert.Equal(chosen.Face, Assert.Single(reopened.IdentityFaces(person: person.Id), f => f.Face == cover.Face).Face);
        Assert.Equal(decisions, store.IdentityFaces(person: person.Id));
        Assert.Equal(vectors, Vectors());
        Assert.Equal(hashes, DiscoveryTests.Snapshot(fixture.Archive));
        var selected = store.IdentityFace(chosen.Face)!;
        store.ReviewFaces([new(selected.Face, selected.DecisionVersion)], null, replace: true);
        Assert.Null(Assert.Single(store.Collections(CollectionKind.People, "", CollectionSort.Name, 0).Items).CustomCover);
        Assert.Equal(cover, store.ReadPersonCover(person.Id));
        store.SavePersonCover(store.NamedPersonById(person.Id)!, null);
        Assert.Null(store.ReadPersonCover(person.Id));
        Assert.Equal(hashes, DiscoveryTests.Snapshot(fixture.Archive));
    }

    [Fact]
    public async Task Cards_count_current_distinct_photographs_and_preserve_confirmed_representative()
    {
        using var fixture = new Fixture();
        await CompletionDiscoveryTests.Seed(fixture, multipleFaces: true);
        var store = fixture.Store;
        var person = store.SaveNamedPerson(new(Guid.NewGuid(), "Synthetic person", ["Alias"]));
        var faces = store.IdentityFaces();
        store.ReviewFaces(faces.Select(f => new IdentityChoice(f.Face, f.DecisionVersion)).ToArray(), person.Id);
        person = store.SaveNamedPerson(person with { Representative = faces[^1].Photograph });
        var card = Assert.Single(store.Collections(CollectionKind.People, "Alias", CollectionSort.Name, 0).Items);
        Assert.Equal(3, card.Count);
        Assert.Equal(person.Representative, card.Cover!.Id);
        Assert.Equal(person.Id, store.IdentityFace(card.Face!.Value)!.Person);
        Assert.Equal(3, store.SearchPhotos(new(Text: person.Name)).Items.Count);
        var run = store.PeopleRuns()[0];
        var group = Assert.Single(store.SuggestedPeople(run.Id, 0, default));
        Assert.Equal(group.Faces, group.Confirmed);
        store.RejectGroupMember(run.Id, group.Id, group.Representative!.Value);
        group = Assert.Single(store.SuggestedPeople(run.Id, 0, default));
        Assert.Equal(1, group.Rejected);
        Assert.Equal(group.Faces, group.Confirmed + group.Rejected);
        Assert.Equal(3, store.SearchPhotos(new(People: [person.Id])).Items.Count);
    }

    [Fact]
    public async Task Album_upgrade_keeps_membership_and_description_edits_survive_reopen()
    {
        using var fixture = new Fixture();
        await CompletionDiscoveryTests.Seed(fixture);
        var photos = fixture.Store.SearchPhotos(new()).Items;
        var album = fixture.Store.SaveAlbum(new(Guid.NewGuid(), "Before"));
        fixture.Store.AddToAlbum(album.Id, photos);
        using (var database = fixture.Connect())
        using (var command = database.CreateCommand())
        {
            command.CommandText = "ALTER TABLE virtual_albums DROP COLUMN description; PRAGMA user_version=27";
            command.ExecuteNonQuery();
        }
        using (var upgraded = new SqliteCatalogue(fixture.Catalogue, fixture.Clock))
        {
            Assert.Null(upgraded.AlbumById(album.Id)!.Description);
            Assert.Equal(3, upgraded.SearchPhotos(new(Album: album.Id)).Items.Count);
            upgraded.SaveAlbum(album with { Name = "After", Description = "A private note" });
            Assert.Throws<InventoryPolicyException>(() => upgraded.SaveAlbum(album));
            upgraded.RemoveFromAlbum(album.Id, [photos[0].Id]);
        }
        using var reopened = new SqliteCatalogue(fixture.Catalogue, fixture.Clock);
        var card = Assert.Single(reopened.Collections(CollectionKind.Albums, "private", CollectionSort.Newest, 0).Items);
        Assert.Equal("After", card.Name);
        Assert.Equal("A private note", card.Description);
        Assert.Equal(2, card.Count);
        Assert.Equal(3, reopened.GetOverview().Candidates);
        Assert.Single(Directory.GetFiles(Path.Combine(fixture.Catalogue, "migration-backups"), "catalogue-schema-27-before-31-*.sqlite"));
        for (var index = 0; index < 25; index++) reopened.SaveAlbum(new(Guid.NewGuid(), $"Empty {index:00}"));
        var page = reopened.Collections(CollectionKind.Albums, "", CollectionSort.MostPhotographs, 0);
        Assert.True(page.More);
        Assert.Equal(24, page.Items.Count);
        Assert.Equal(album.Id, page.Items[0].Id);
        Assert.All(page.Items.Skip(1), item => Assert.Null(item.Cover));
        Assert.Equal(2, reopened.Collections(CollectionKind.Albums, "", CollectionSort.MostPhotographs, 24).Items.Count);
    }

    [Fact]
    public async Task Gallery_membership_fences_changed_targets_and_preserves_human_decisions()
    {
        using var fixture = new Fixture();
        await CompletionDiscoveryTests.Seed(fixture);
        var store = fixture.Store;
        var photos = store.SearchPhotos(new()).Items;
        var album = store.SaveAlbum(new(Guid.NewGuid(), "Walk", Description: "Private note"));
        Assert.Throws<InventoryPolicyException>(() => store.AddToAlbum(album.Id, []));
        store.AddToAlbum(album.Id, photos, album.Version);
        store.AddToAlbum(album.Id, photos, album.Version);
        Assert.Throws<InventoryPolicyException>(() => store.RemoveCurrentAlbumPhotos(album,
            [photos[0], photos[1] with { Revision = photos[1].Revision + 1 }]));
        Assert.Equal(photos.Count, store.AlbumPhotos(album.Id).Count);
        store.RemoveCurrentAlbumPhotos(album, [photos[1]]);
        Assert.Equal("Private note", store.AlbumById(album.Id)!.Description);
        var occasion = store.SaveArchiveEvent(new(Guid.NewGuid(), "Hill day", "Holiday", Confirmed: true));
        var targets = photos.Select(p => (p.Id, p.Revision)).ToArray();
        store.AssociatePhotosToEvent(occasion.Id, targets, occasion.Version);
        var choices = store.ConfirmedChoices(occasion.Id, photos);
        store.AssociatePhotosToEvent(occasion.Id, targets, occasion.Version);
        store.ReviewEvent(occasion.Id, choices, EventDecision.Rejected, occasion.Version);
        Assert.Throws<InventoryPolicyException>(() => store.ReviewEvent(occasion.Id, choices, EventDecision.Confirmed));
        Assert.Throws<InventoryPolicyException>(() => store.AssociatePhotosToEvent(occasion.Id, targets));
        Assert.All(store.EventPhotos(occasion.Id), row => Assert.Equal(EventDecision.Rejected, row.Decision));
    }

    private static async Task SeedLocations(Fixture fixture, Guid source, WindowsArchiveFileSystem files)
    {
        var store = fixture.Store;
        store.EnqueueMetadata(source, false);
        var lease = store.Claim(ScanWorker.LeaseDuration)!;
        var n = 0;
        while (store.NextMetadata(lease) is { } target)
        {
            var record = TemporalLocationTests.Record(target.Id, n * 60, n != 1);
            var date = $"2026-12-18T12:0{n}:00";
            using var image = SkiaSharp.SKBitmap.Decode(Path.Combine(fixture.Archive, target.FileName));
            record = record with
            {
                DetectedFormat = "PNG",
                Projection = record.Projection with { CaptureDate = date, Width = image.Width, Height = image.Height, Format = "PNG" },
                Evidence = [.. record.Evidence, new(100, "embedded", null, 1, GeographicTests.Tag("DateTimeOriginal", date + "+00:00"))],
                Assertions = [record.Assertions.Single() with { EvidenceIds = [100] }]
            };
            Assert.True(store.CheckpointMetadata(lease, target, $"synthetic-{n}", record));
            n++;
        }
        Assert.True(store.Finish(lease, false, null));
        var photos = store.SearchPhotos(new(Sort: PhotoSort.Catalogue)).Items;
        var park = store.SavePlace(new(Guid.NewGuid(), "Harbour park", null, "Outdoors", [], new(-33.8731, 151.2062, 1000),
            null, false, 0, 0, default, default));
        store.DecidePlaces(park.Id, [photos[0].Id, photos[2].Id], PlaceDecision.Confirmed);
        var manual = store.SavePlace(new(Guid.NewGuid(), "Family picnic", null, null, [], new(-33.87, 151.2), null, false, 0, 0, default, default));
        store.DecidePlaces(manual.Id, [photos[1].Id], PlaceDecision.Confirmed);
        Assert.Equal(photos[1].Id, Assert.Single(store.SearchPhotos(new(Place: manual.Id)).Items).Id);
        Assert.Null(store.ReadGeography(photos[1].Id)!.Projection.Longitude);
        var scope = new PhotoArchive.Application.AiExperiments.DescriptionScope("", false, false, new("unused", "1", "local", "unused", "unused", "", null, 0, false), new());
        store.EnqueueProcessing(source, scope, false, false, false, false, discover: false, temporalLocation: true);
        var worker = new ScanWorker(store, files, fixture.Clock, temporal: new TemporalLocationWorker(store), events: new EventWorker(store));
        while (await worker.RunNextAsync()) { }
        Assert.Equal(2, store.SearchPhotos(new(Location: LocationScope.Recorded)).Items.Count);
        var missing = Assert.Single(store.SearchPhotos(new(Location: LocationScope.Missing)).Items);
        Assert.Equal(photos[1].Id, missing.Id);
        Assert.Equal(missing.Id, Assert.Single(store.SearchPhotos(new(Location: LocationScope.Suggested)).Items).Id);
        Assert.Null(store.ReadGeography(missing.Id)!.Projection.Latitude);
        Assert.Equal(2, store.Collections(CollectionKind.Places, "Harbour", CollectionSort.Name, 0).Items.Single().Count);
        store.EnqueueEventDiscovery(new(source));
        while (await worker.RunNextAsync()) { }
        var suggestion = Assert.Single(store.Collections(CollectionKind.Events, "", CollectionSort.Name, 0).Items);
        Assert.Equal(3, suggestion.AwaitingReview);
        Assert.False(suggestion.Confirmed);
        Assert.Equal(missing.Id, Assert.Single(store.SearchPhotos(new(Location: LocationScope.Suggested)).Items).Id);
    }

    [Fact]
    public async Task Locations_separate_gps_missing_evidence_and_private_suggestions()
    {
        using var fixture = new Fixture();
        var (source, files) = await CompletionDiscoveryTests.Seed(fixture);
        Assert.Equal(3, fixture.Store.SearchPhotos(new(Location: LocationScope.Unprocessed)).Items.Count);
        await SeedLocations(fixture, source, files);
    }

    [ExifToolFact]
    public async Task Prepare_review_fixture()
    {
        if (!Guid.TryParseExact(Environment.GetEnvironmentVariable("PHOTOARCHIVE_REVIEW_RUN"), "N", out var run)) return;
        using var fixture = new Fixture(preserve: true, acceptanceRun: run, scenario: "collections");
        var portrait = File.ReadAllBytes(Path.Combine(Directory.GetParent(fixture.Base)!.FullName, "portrait.png"));
        var (source, files) = await CompletionDiscoveryTests.Seed(fixture, portrait: portrait);
        var store = fixture.Store;
        var face = store.IdentityFaces()[0];
        var person = store.SaveNamedPerson(new(Guid.NewGuid(), "Rowan", []));
        store.ReviewFaces([new(face.Face, face.DecisionVersion)], person.Id);
        var occasion = store.SaveArchiveEvent(new(Guid.NewGuid(), "Park visit", "Activity", null, true));
        store.AssociatePhotosToEvent(occasion.Id, [(face.Photograph, 1)]);
        var photos = store.SearchPhotos(new()).Items;
        var album = store.SaveAlbum(new(Guid.NewGuid(), "Park portraits"));
        store.AddToAlbum(album.Id, photos);
        store.EnqueueDescription(source, DescriptionJobTests.Scope() with { Folder = "" });
        var worker = new ScanWorker(store, files, fixture.Clock,
            description: new DescriptionWorker(store, files, new WindowsBinaryFiles(files), new DescriptionJobTests.LocalDouble()));
        while (await worker.RunNextAsync()) { }
        Assert.True(store.ReadDescription(face.Photograph)!.Current);
        store.EnrichWithConfirmedPeople(face.Photograph, includeEvents: true);
        store.SaveReviewedDescription(new(face.Photograph, 1, 0, "Rowan at the park", "Park visit", ["portrait"],
            "human", fixture.Clock.GetUtcNow(), Headline: "Outside", Credit: "Studio"));
        var backup = Directory.CreateDirectory(Path.Combine(fixture.Base, "backup")).FullName;
        File.WriteAllText(Path.Combine(fixture.Catalogue, "workspace-settings.json"),
            JsonSerializer.Serialize(new { Theme = "Dark", DefaultBackup = backup }));
        File.WriteAllText(Path.Combine(fixture.Base, "baseline.json"), JsonSerializer.Serialize(
            Directory.GetFiles(fixture.Archive).ToDictionary(path => Path.GetFileName(path),
                path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))))));
    }

    [Fact]
    public async Task Prepare_collection_fixture()
    {
        if (!Guid.TryParseExact(Environment.GetEnvironmentVariable("PHOTOARCHIVE_COLLECTION_RUN"), "N", out var run)) return;
        using var fixture = new Fixture(preserve: true, acceptanceRun: run, scenario: "collections");
        var portrait = File.ReadAllBytes(Path.Combine(Directory.GetParent(fixture.Base)!.FullName, "portrait.png"));
        var (source, files) = await CompletionDiscoveryTests.Seed(fixture, portrait: portrait);
        var store = fixture.Store;
        var face = store.IdentityFaces()[0];
        var person = store.SaveNamedPerson(new(Guid.NewGuid(), "Rowan", []));
        store.ReviewFaces([new(face.Face, face.DecisionVersion)], person.Id);
        await SeedLocations(fixture, source, files);
        var photos = store.SearchPhotos(new()).Items;
        var album = store.SaveAlbum(new(Guid.NewGuid(), "Park portraits", Description: "A sunny afternoon"));
        store.AddToAlbum(album.Id, photos);
        var eventItem = store.SaveArchiveEvent(new(Guid.NewGuid(), "Afternoon walk", "Outing", Confirmed: true));
        store.AssociatePhotosToEvent(eventItem.Id, photos.Take(2).Select(p => (p.Id, p.Revision)).ToArray());
        store.SaveArchiveEvent(new(Guid.NewGuid(), "Empty event", "Outing", Confirmed: true));
        File.WriteAllText(Path.Combine(fixture.Catalogue, "workspace-settings.json"), JsonSerializer.Serialize(new { Theme = "Light" }));
        File.WriteAllText(Path.Combine(fixture.Base, "baseline.json"), JsonSerializer.Serialize(
            Directory.GetFiles(fixture.Archive).ToDictionary(path => Path.GetFileName(path),
                path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))))));
    }
}
