using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.Places;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.Places;
using Xunit;
using Xunit.Abstractions;

namespace PhotoArchive.InventoryTests;

public sealed class SavedPlaceTests(ITestOutputHelper output)
{
    private static SavedPlace New(string name = "Fictional residence", double lat = 0, double lon = 0, double radius = 100,
        DateOnly? start = null, DateOnly? end = null) => new(Guid.NewGuid(), name, null, "Residence", ["Synthetic home"],
            new(lat, lon, radius, start, end), null, false, 0, 0, default, default);
    private static Guid Occurrence(int number) => new(number, 0, 0, new byte[8]);
    private static Guid Seed(Fixture f, int count = 7)
    {
        var source = f.Service(new FakeArchive(f.Archive)).Register(f.Archive, "Saved-place synthetic source");
        GeographicTests.Seed(f, source.Id, count); return source.Id;
    }
    private static async Task Run(Fixture f, Guid source, Guid? place = null, bool force = false, string folder = "selected", bool recursive = true)
    {
        f.Store.EnqueueSavedPlaces(source, folder, recursive, force, place);
        var worker = new ScanWorker(f.Store, new FakeArchive(f.Archive), f.Clock, places: new SavedPlaceWorker(f.Store));
        while (await worker.RunNextAsync()) { }
        Assert.Equal(JobState.Completed, f.Store.Jobs()[0].State);
    }
    private static void Metadata(Fixture f, Guid id, double? latitude, double longitude = 0, params MetadataAssertion[] dates)
    {
        var record = GeographicTests.Record(id, latitude ?? 0, longitude);
        record = record with { Evidence = latitude.HasValue ? record.Evidence : [], Assertions = dates, Projection = record.Projection with { HasGps = latitude.HasValue } };
        using var c = f.Connect(); using var q = c.CreateCommand(); q.CommandText = """
            INSERT INTO metadata_runs(occurrence_id,revision,provider_key,input_key,record_json) VALUES(@id,1,'synthetic','updated',@json);
            UPDATE metadata_current SET run_id=last_insert_rowid(),status=1,revision=1,gps=@gps WHERE occurrence_id=@id;
            """; q.Parameters.AddWithValue("@id", id.ToString("N")); q.Parameters.AddWithValue("@json", JsonSerializer.Serialize(record)); q.Parameters.AddWithValue("@gps", record.Projection.HasGps); q.ExecuteNonQuery();
    }
    private static MetadataAssertion Date(string local, string precision = "day", string? offset = null) => new("date", "capture", null,
        JsonSerializer.SerializeToElement(new { local, precision, offset }), []);

    [Fact]
    public void Stable_identity_text_edit_aliases_categories_archive_and_parent_cycles()
    {
        using var f = new Fixture(); var place = f.Store.SavePlace(New());
        var duplicate = f.Store.SavePlace(New()); Assert.NotEqual(place.Id, duplicate.Id);
        var renamed = f.Store.SavePlace(place with { Name = "Renamed synthetic residence", Description = "Private test", Category = "Custom category" });
        Assert.Equal(place.Id, renamed.Id); Assert.Equal(place.DefinitionRevision, renamed.DefinitionRevision);
        Assert.Equal(place.CreatedAt, renamed.CreatedAt); Assert.Equal(2, renamed.EditVersion);
        Assert.Single(f.Store.Places(category: "Custom")); Assert.Equal(2, f.Store.Places("synthetic home").Count);
        Assert.Throws<InventoryPolicyException>(() => f.Store.SavePlace(place));
        var child = f.Store.SavePlace(duplicate with { Parent = place.Id });
        Assert.Throws<ArgumentException>(() => f.Store.SavePlace(renamed with { Parent = child.Id }));
        Assert.Throws<ArgumentException>(() => f.Store.SavePlace(renamed with { Parent = Guid.NewGuid() }));
        var archived = f.Store.SavePlace(renamed with { Archived = true });
        Assert.Single(f.Store.Places()); Assert.Equal(2, f.Store.Places(archived: true).Count);
        Assert.True(f.Store.ReadPlace(archived.Id)!.Archived);
    }
    [Theory]
    [InlineData(double.NaN, 0, 100)]
    [InlineData(91, 0, 100)]
    [InlineData(0, 181, 100)]
    [InlineData(0, 0, 0)]
    [InlineData(0, 0, double.PositiveInfinity)]
    [InlineData(0, 0, 1_000_001)]
    public void Rejects_invalid_circle_definitions(double lat, double lon, double radius)
        => Assert.Throws<ArgumentException>(() => PlaceMatcher.Validate(new(lat, lon, radius)));
    [Fact]
    public void Temporal_evaluation_preserves_partial_dates_conflicts_and_timezone_uncertainty()
    {
        var definition = new PlaceDefinition(0, 0, 100, new(2020, 6, 1), new(2020, 8, 31));
        var record = GeographicTests.Record(Occurrence(1), 0, 0);
        PlaceTemporalState Evaluate(params MetadataAssertion[] dates) => PlaceMatcher.Temporal(definition, record with { Assertions = dates }).State;
        Assert.Equal(PlaceTemporalState.Unknown, Evaluate());
        Assert.Equal(PlaceTemporalState.Within, Evaluate(Date("2020-07-12")));
        Assert.Equal(PlaceTemporalState.Outside, Evaluate(Date("2019-12-31")));
        Assert.Equal(PlaceTemporalState.Unknown, Evaluate(Date("2020", "year")));
        Assert.Equal(PlaceTemporalState.Within, Evaluate(Date("2020-07", "month")));
        Assert.Equal(PlaceTemporalState.Outside, Evaluate(Date("2019", "year")));
        Assert.Equal(PlaceTemporalState.Conflicting, Evaluate(Date("2020-07-01"), Date("2021-07-01")));
        Assert.Equal(PlaceTemporalState.Unknown, Evaluate(Date("2020-06-01T00:30:00", "second")));
        Assert.Equal(PlaceTemporalState.Within, Evaluate(Date("2020-06-01T00:30:00", "second", "+10:00")));
        Assert.Equal(PlaceTemporalState.Unknown, Evaluate(Date("not a date")));
        Assert.Throws<ArgumentException>(() => PlaceMatcher.Validate(definition with { Start = new(2021, 1, 1) }));
    }
    [Fact]
    public async Task Overlapping_neighbouring_historical_and_nested_places_remain_independent()
    {
        using var f = new Fixture(); var source = Seed(f);
        Metadata(f, Occurrence(1), 0, 0, Date("2020-07-12"));
        Metadata(f, Occurrence(2), 0, 0.00095, Date("2020-07-12"));
        Metadata(f, Occurrence(3), 0, 0.0018, Date("2020-07-12"));
        Metadata(f, Occurrence(4), null);
        Metadata(f, Occurrence(5), 0, 0);
        await f.Store.RebuildGeographyAsync();
        var a = f.Store.SavePlace(New()); var b = f.Store.SavePlace(New("Neighbouring fictional residence", 0, 0.0018));
        var historical = f.Store.SavePlace(New("Historical fictional home", start: new(2020, 1, 1), end: new(2020, 12, 31)));
        var recreation = f.Store.SavePlace(New("Fictional recreation area", radius: 1000) with { Category = "Custom outdoor", Parent = a.Id });
        await Run(f, source);
        var all = f.Store.SearchPlaces(new(Recursive: true, Size: 200)).Items;
        Assert.Contains(all, x => x.Occurrence == Occurrence(1) && x.Place.Id == a.Id && x.State == PlaceAssociationState.Suggested);
        Assert.Contains(all, x => x.Occurrence == Occurrence(1) && x.Place.Id == historical.Id && x.Evidence!.Temporal == PlaceTemporalState.Within);
        Assert.Contains(all, x => x.Occurrence == Occurrence(5) && x.Place.Id == historical.Id && x.State == PlaceAssociationState.Uncertain);
        Assert.Contains(all, x => x.Occurrence == Occurrence(2) && x.Place.Id == a.Id && x.Evidence!.Spatial == PlaceSpatialState.Boundary);
        Assert.Contains(all, x => x.Occurrence == Occurrence(2) && x.Place.Id == b.Id);
        Assert.Contains(all, x => x.Occurrence == Occurrence(3) && x.Place.Id == recreation.Id);
        Assert.DoesNotContain(all, x => x.Occurrence == Occurrence(3) && x.Place.Id == a.Id);
        Assert.DoesNotContain(all, x => x.Occurrence == Occurrence(4));
        Assert.All(f.Store.SearchPlaces(new(a.Id, IncludeChildren: true, Recursive: true)).Items, x => Assert.Contains(x.Place.Id, new[] { a.Id, recreation.Id }));
        Assert.All(f.Store.SearchPlaces(new(Text: "recreation", Category: "outdoor", Recursive: true)).Items, x => Assert.Equal(recreation.Id, x.Place.Id));
        Assert.All(f.Store.SearchPlaces(new(a.Id, Source: source, Folder: "selected", Recursive: false)).Items, x => Assert.DoesNotContain("nested/", x.Path));
    }
    [Fact]
    public async Task Manual_no_gps_bulk_scope_reuse_invalidation_and_restart_preserve_decisions()
    {
        using var f = new Fixture(); var source = Seed(f); Metadata(f, Occurrence(1), null); await f.Store.RebuildGeographyAsync();
        var p = f.Store.SavePlace(New());
        f.Store.DecidePlaces(p.Id, [Occurrence(1)], PlaceDecision.Confirmed);
        var manual = Assert.Single(f.Store.SearchPlaces(new(p.Id, Recursive: true)).Items);
        Assert.Equal(PlaceDecision.Confirmed, manual.Decision); Assert.Null(manual.Evidence);
        await Run(f, source);
        var count = f.Store.PlaceCounts(p.Id).Total;
        await Run(f, source); Assert.Equal(7, f.Store.Jobs()[0].Skipped); Assert.Equal(count, f.Store.PlaceCounts(p.Id).Total);
        await Run(f, source, force: true); Assert.Equal(7, f.Store.Jobs()[0].Candidates); Assert.Equal(count, f.Store.PlaceCounts(p.Id).Total);
        var renamed = f.Store.SavePlace(p with { Name = "Another private label" });
        await Run(f, source); Assert.Equal(7, f.Store.Jobs()[0].Skipped);
        var changed = f.Store.SavePlace(renamed with { Definition = renamed.Definition with { RadiusMetres = 200 } });
        Assert.Equal(PlaceAssociationState.Stale, Assert.Single(f.Store.SearchPlaces(new(p.Id, Recursive: true)).Items).State);
        await Run(f, source);
        Assert.Equal(PlaceDecision.Confirmed, Assert.Single(f.Store.SearchPlaces(new(p.Id, Recursive: true)).Items).Decision);
        f.Store.DecidePlaces(changed.Id, [Occurrence(1), Occurrence(2)], PlaceDecision.Rejected);
        Assert.Equal(2, f.Store.PlaceCounts(p.Id).Rejected);
        Assert.Throws<ArgumentException>(() => f.Store.DecidePlaces(p.Id, [Occurrence(3), Guid.NewGuid()], PlaceDecision.Confirmed));
        Assert.DoesNotContain(f.Store.SearchPlaces(new(p.Id, Recursive: true)).Items, x => x.Occurrence == Occurrence(3));
        using var reopened = new SqliteCatalogue(f.Catalogue, f.Clock);
        Assert.Equal(2, reopened.PlaceCounts(p.Id).Rejected);
        f.Store.SavePlace(changed with { Archived = true });
        Assert.Empty(reopened.SearchPlaces(new(p.Id, Recursive: true)).Items);
        Assert.Equal(2, reopened.SearchPlaces(new(p.Id, Archived: true, Recursive: true)).Items.Count);
    }
    [Fact]
    public async Task Photograph_changes_and_datum_restrictions_do_not_reuse_incompatible_suggestions()
    {
        using var f = new Fixture(); var source = Seed(f); await f.Store.RebuildGeographyAsync(); var p = f.Store.SavePlace(New());
        await Run(f, source); Assert.Single(f.Store.SearchPlaces(new(p.Id, Recursive: true)).Items);
        Metadata(f, Occurrence(1), 20); await f.Store.RebuildGeographyAsync();
        Assert.Equal(PlaceAssociationState.Stale, Assert.Single(f.Store.SearchPlaces(new(p.Id, Recursive: true)).Items).State);
        await Run(f, source); Assert.Equal(PlaceSpatialState.Outside, Assert.Single(f.Store.SearchPlaces(new(p.Id, Recursive: true)).Items).Evidence!.Spatial);
        var record = GeographicTests.Record(Occurrence(1), 0, 0);
        var unknown = GeographicProjector.Project(record with { Evidence = record.Evidence.Where(e => e.Tag.Tag != "GPSMapDatum").ToArray() });
        Assert.False(unknown.Searchable);
        Assert.Equal(PlaceSpatialState.Unavailable, PlaceMatcher.Match(p, new(Occurrence(1), 1, 1, true, unknown), record, 1, 1, f.Clock.GetUtcNow()).Spatial);
    }
    [Fact]
    public async Task Dateline_poles_and_reported_accuracy_use_existing_spherical_math()
    {
        using var f = new Fixture(); var source = Seed(f); await f.Store.RebuildGeographyAsync();
        var seam = f.Store.SavePlace(New("Synthetic seam area", 0, 180, 30_000));
        var polar = f.Store.SavePlace(New("Synthetic polar area", 90, -140, 50));
        await Run(f, source);
        var ids = f.Store.SearchPlaces(new(seam.Id, Recursive: true)).Items.Select(x => x.Occurrence).ToArray();
        Assert.Contains(Occurrence(4), ids); Assert.Contains(Occurrence(5), ids); Assert.Contains(Occurrence(7), ids);
        Assert.Single(f.Store.SearchPlaces(new(polar.Id, Recursive: true)).Items);
        var g = f.Store.ReadGeography(Occurrence(7))!;
        Assert.Equal(PlaceSpatialState.Boundary, PlaceMatcher.Match(seam, g with { Projection = g.Projection with { AccuracyMetres = 50_000 } }, null, 1, 1, f.Clock.GetUtcNow()).Spatial);
    }
    [Fact]
    public async Task Durable_jobs_pause_cancel_recover_fence_and_preserve_originals()
    {
        using var f = new Fixture(); var source = Seed(f); await f.Store.RebuildGeographyAsync(); f.Store.SavePlace(New());
        f.Put("untouched.png", "synthetic original"); f.Put("untouched.png.xmp", "synthetic companion");
        var original = DiscoveryTests.Snapshot(f.Archive);
        var job = f.Store.EnqueueSavedPlaces(source, "selected", true, false); var lease = f.Store.Claim(ScanWorker.LeaseDuration)!;
        Assert.True(f.Store.Control(job, JobAction.Pause)); await new SavedPlaceWorker(f.Store).ProcessAsync(lease, default);
        Assert.Equal(JobState.Paused, f.Store.Job(job).State); Assert.Equal(0, f.Store.Job(job).Candidates);
        Assert.True(f.Store.Control(job, JobAction.Resume)); lease = f.Store.Claim(ScanWorker.LeaseDuration)!;
        f.Clock.Advance(ScanWorker.LeaseDuration + TimeSpan.FromSeconds(1)); var recovered = f.Store.Claim(ScanWorker.LeaseDuration)!;
        Assert.True(recovered.Recovered); await new SavedPlaceWorker(f.Store).ProcessAsync(lease, default); Assert.Equal(0, f.Store.Job(job).Candidates);
        using (var c = new CancellationTokenSource()) { c.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new SavedPlaceWorker(f.Store).ProcessAsync(recovered, c.Token)); }
        using (var reopened = new SqliteCatalogue(f.Catalogue, f.Clock)) await new SavedPlaceWorker(reopened).ProcessAsync(recovered, default);
        Assert.Equal(JobState.Completed, f.Store.Job(job).State); Assert.Equal(7, f.Store.Job(job).Candidates);
        var cancelled = f.Store.EnqueueSavedPlaces(source, "selected", false, false); Assert.True(f.Store.Control(cancelled, JobAction.Cancel));
        Assert.Null(f.Store.Claim(ScanWorker.LeaseDuration)); Assert.Equal(original, DiscoveryTests.Snapshot(f.Archive));
    }
    [Fact]
    public async Task Existing_catalogue_migration_is_additive_and_process_folder_uses_new_stage()
    {
        using var f = new Fixture(); var source = Seed(f);
        f.RemoveTemporalSchemaForLegacyTest();
        using (var c = f.Connect()) using (var q = c.CreateCommand())
        {
            q.CommandText = """
                DROP TABLE saved_place_jobs;DROP TABLE saved_place_processed;DROP TABLE saved_place_associations;
                DROP TABLE saved_place_aliases;DROP TABLE saved_place_spatial;DROP TABLE saved_places;DROP TABLE saved_place_generation;PRAGMA user_version=11;
                """; q.ExecuteNonQuery();
        }
        using var reopened = new SqliteCatalogue(f.Catalogue, f.Clock); Assert.Equal(7, reopened.GetOverview().Candidates);
        await reopened.RebuildGeographyAsync(); var place = reopened.SavePlace(New());
        var unused = new PhotoArchive.Application.AiExperiments.DescriptionScope("selected", true, false, new("unused", "1", "unused", "unused", "unused", "", null, 0, false), new());
        var job = reopened.EnqueueProcessing(source, unused, false, false, false, false, discover: false, savedPlaces: true);
        var worker = new ScanWorker(reopened, new FakeArchive(f.Archive), f.Clock, places: new SavedPlaceWorker(reopened));
        while (await worker.RunNextAsync()) { }
        Assert.Equal(JobKind.SavedPlaces, reopened.Job(job).Kind); Assert.Equal(JobState.Completed, reopened.Job(job).State);
        Assert.Single(reopened.SearchPlaces(new(place.Id, Recursive: true)).Items);
    }
    [Fact]
    public async Task Workflow_freezes_scope_after_dependencies_and_stale_geography_cannot_remain_suggested()
    {
        using var f = new Fixture(); var source = Seed(f); await f.Store.RebuildGeographyAsync(); var p = f.Store.SavePlace(New());
        var unused = new PhotoArchive.Application.AiExperiments.DescriptionScope("selected", true, false, new("unused", "1", "unused", "unused", "unused", "", null, 0, false), new());
        var job = f.Store.EnqueueProcessing(source, unused, false, false, false, false, discover: false, savedPlaces: true);
        using (var c = f.Connect()) using (var q = c.CreateCommand())
        {
            q.CommandText = """
                INSERT INTO occurrences(id,source_id,binding,path_key,relative_path,file_name,extension,format,size,modified_ticks,attributes,first_seen,last_seen,revision,last_job)
                SELECT @id,source_id,binding,'selected/late.jpg','selected/late.jpg','late.jpg',extension,format,size,modified_ticks,attributes,first_seen,last_seen,revision,last_job
                FROM occurrences WHERE row_id=1;
                """; q.Parameters.AddWithValue("@id", Guid.NewGuid().ToString("N")); q.ExecuteNonQuery();
        }
        var worker = new ScanWorker(f.Store, new FakeArchive(f.Archive), f.Clock, places: new SavedPlaceWorker(f.Store));
        while (await worker.RunNextAsync()) { }
        Assert.Equal(8, f.Store.Job(job).Candidates);
        using (var c = f.Connect()) using (var q = c.CreateCommand())
        { q.CommandText = "UPDATE geographic_current SET state=5,searchable=0 WHERE occurrence_row=1"; q.ExecuteNonQuery(); }
        Assert.Equal(PlaceAssociationState.Stale, Assert.Single(f.Store.SearchPlaces(new(p.Id, Recursive: true)).Items).State);
        await Run(f, source);
        Assert.Equal(PlaceSpatialState.Unavailable, Assert.Single(f.Store.SearchPlaces(new(p.Id, Recursive: true)).Items).Evidence!.Spatial);
    }
    [Fact]
    public async Task Inventory_and_persisted_metadata_distinguish_zero_missing_and_ineligible_GPS()
    {
        using var f = new Fixture(); Seed(f, 3);
        Metadata(f, Occurrence(1), 0, 0);
        Metadata(f, Occurrence(2), -33.8731, 151.2062);
        Metadata(f, Occurrence(3), null);
        await f.Store.RebuildGeographyAsync();
        var items = f.Store.GetInventory(new InventoryFilter()).Items;
        Assert.True(items.Single(i => i.Id == Occurrence(1)).SpatiallySearchable);
        var zero = f.Store.ReadGeography(Occurrence(1))!;
        Assert.True(zero.Current); Assert.Equal(0, zero.Projection.Latitude); Assert.Equal(0, zero.Projection.Longitude);
        var nonzero = f.Store.ReadGeography(Occurrence(2))!;
        Assert.Equal(-33.8731, nonzero.Projection.Latitude); Assert.Equal(151.2062, nonzero.Projection.Longitude);
        Assert.False(f.Store.ReadMetadata(Occurrence(3))!.Projection.HasGps);
        Assert.False(items.Single(i => i.Id == Occurrence(3)).Metadata!.HasGps);
        Assert.False(items.Single(i => i.Id == Occurrence(3)).SpatiallySearchable);
        var unsupported = f.Store.ReadMetadata(Occurrence(2))!;
        unsupported = unsupported with { Evidence = unsupported.Evidence.Where(e => e.Tag.Tag != "GPSMapDatum").ToArray() };
        using (var c = f.Connect()) using (var q = c.CreateCommand())
        {
            q.CommandText = "UPDATE metadata_runs SET record_json=@json WHERE id=(SELECT run_id FROM metadata_current WHERE occurrence_id=@id); UPDATE geographic_current SET projection_version=0 WHERE occurrence_id=@id";
            q.Parameters.AddWithValue("@json", JsonSerializer.Serialize(unsupported)); q.Parameters.AddWithValue("@id", Occurrence(2).ToString("N")); q.ExecuteNonQuery();
        }
        await f.Store.RebuildGeographyAsync();
        var ineligible = f.Store.GetInventory(new InventoryFilter()).Items.Single(i => i.Id == Occurrence(2));
        Assert.True(ineligible.Metadata!.HasGps); Assert.False(ineligible.SpatiallySearchable);
        Assert.Equal(GeographicDatum.Unknown, f.Store.ReadGeography(Occurrence(2))!.Projection.DatumState);
        Assert.Null(f.Store.ReadEnrichment(Occurrence(1), null));
    }
    [Fact]
    public async Task Synthetic_desktop_fixture_retains_real_preview_files_and_cached_coordinates()
    {
        using var f = new Fixture(preserve: true);
        var files = new PhotoArchive.Infrastructure.Inventory.WindowsArchiveFileSystem();
        var source = f.Service(files).Register(f.Archive, "Fictional desktop photographs");
        var image = VisualFixtures.Encode(240, 160, VisualFixtures.Pattern, SkiaSharp.SKEncodedImageFormat.Jpeg);
        Directory.CreateDirectory(Path.Combine(f.Archive, "selected"));
        for (var i = 0; i < 3; i++) File.WriteAllBytes(Path.Combine(f.Archive, "selected", $"fictional-{i}.jpg"), image);
        f.Store.Enqueue(source.Id); var scanner = new ScanWorker(f.Store, files, f.Clock); while (await scanner.RunNextAsync()) { }
        var items = f.Store.GetInventory(new InventoryFilter()).Items;
        foreach (var item in items)
        {
            var record = GeographicTests.Record(item.Id, 0, 0);
            if (item.FileName.Contains("2")) record = record with { Evidence = [], Projection = record.Projection with { HasGps = false } };
            using var c = f.Connect(); using var q = c.CreateCommand(); q.CommandText = """
                INSERT INTO metadata_runs(occurrence_id,revision,provider_key,input_key,record_json) VALUES(@id,1,'synthetic','synthetic',@json);
                INSERT INTO metadata_current(occurrence_id,revision,run_id,status,gps) VALUES(@id,1,last_insert_rowid(),1,@gps);
                """; q.Parameters.AddWithValue("@id", item.Id.ToString("N")); q.Parameters.AddWithValue("@json", JsonSerializer.Serialize(record)); q.Parameters.AddWithValue("@gps", record.Projection.HasGps); q.ExecuteNonQuery();
        }
        await f.Store.RebuildGeographyAsync(); var p = f.Store.SavePlace(New("Fictional desktop park"));
        await Run(f, source.Id);
        Assert.Equal(2, f.Store.PlaceCounts(p.Id).Suggested);
        var destination = Path.Combine(Fixture.FixtureRoot, "phase5c-desktop-workspace.txt"); File.WriteAllText(destination, f.Catalogue);
        output.WriteLine($"Desktop synthetic fixture: {f.Catalogue}");
    }
    [Fact]
    public async Task Interrupted_transaction_resumes_after_committed_cursor_and_manual_no_gps_revision_is_reviewed()
    {
        using var f = new Fixture(); var source = Seed(f); await f.Store.RebuildGeographyAsync(); var place = f.Store.SavePlace(New());
        var job = f.Store.EnqueueSavedPlaces(source, "selected", true, false); var lease = f.Store.Claim(ScanWorker.LeaseDuration)!;
        using (var c = f.Connect()) using (var q = c.CreateCommand())
        {
            q.CommandText = "CREATE TRIGGER interrupt_place_checkpoint BEFORE INSERT ON saved_place_processed WHEN new.occurrence_id=@id BEGIN SELECT RAISE(ABORT,'synthetic checkpoint interruption');END;";
            // SQLite trigger definitions cannot bind parameters; this identifier is a manufactured fixture ID.
            q.CommandText = q.CommandText.Replace("@id", "'" + Occurrence(2).ToString("N") + "'"); q.ExecuteNonQuery();
        }
        await Assert.ThrowsAsync<SqliteException>(() => new SavedPlaceWorker(f.Store).ProcessAsync(lease, default));
        Assert.Equal(1, f.Store.Job(job).Candidates); Assert.Single(f.Store.SearchPlaces(new(place.Id, Recursive: true)).Items);
        using (var c = f.Connect()) using (var q = c.CreateCommand()) { q.CommandText = "DROP TRIGGER interrupt_place_checkpoint"; q.ExecuteNonQuery(); }
        f.Clock.Advance(ScanWorker.LeaseDuration + TimeSpan.FromSeconds(1));
        using (var reopened = new SqliteCatalogue(f.Catalogue, f.Clock))
        {
            var recovered = reopened.Claim(ScanWorker.LeaseDuration)!; Assert.True(recovered.Recovered);
            await new SavedPlaceWorker(reopened).ProcessAsync(recovered, default);
            Assert.Equal(7, reopened.Job(job).Candidates); Assert.Equal(JobState.Completed, reopened.Job(job).State);
            Assert.Single(reopened.SearchPlaces(new(place.Id, Recursive: true)).Items);
        }
        f.Store.DecidePlaces(place.Id, [Occurrence(2)], PlaceDecision.Confirmed);
        using (var c = f.Connect()) using (var q = c.CreateCommand())
        { q.CommandText = "UPDATE occurrences SET revision=revision+1 WHERE row_id=2"; q.ExecuteNonQuery(); }
        var manual = Assert.Single(f.Store.SearchPlaces(new(place.Id, State: PlaceAssociationState.Stale, Recursive: true)).Items);
        Assert.Equal(PlaceDecision.Confirmed, manual.Decision); Assert.True(manual.Review); Assert.Null(manual.Evidence);
    }
    [Fact]
    public async Task Same_run_capture_evidence_replacement_invalidates_suggestions_and_reuse()
    {
        using var f = new Fixture(); var source = Seed(f); Metadata(f, Occurrence(1), 0, 0, Date("2020-07-01")); await f.Store.RebuildGeographyAsync();
        var place = f.Store.SavePlace(New(start: new(2020, 1, 1), end: new(2020, 12, 31))); await Run(f, source);
        Assert.Equal(PlaceAssociationState.Suggested, Assert.Single(f.Store.SearchPlaces(new(place.Id, Recursive: true)).Items).State);
        var record = GeographicTests.Record(Occurrence(1), 0, 0) with { Assertions = [Date("2021-07-01")] };
        using (var c = f.Connect()) using (var q = c.CreateCommand())
        {
            q.CommandText = "UPDATE metadata_runs SET record_json=@json WHERE id=(SELECT run_id FROM metadata_current WHERE occurrence_id=@id)";
            q.Parameters.AddWithValue("@id", Occurrence(1).ToString("N")); q.Parameters.AddWithValue("@json", JsonSerializer.Serialize(record)); q.ExecuteNonQuery();
        }
        Assert.Equal(PlaceAssociationState.Stale, Assert.Single(f.Store.SearchPlaces(new(place.Id, Recursive: true)).Items).State);
        await Run(f, source); Assert.Equal(1, f.Store.Jobs()[0].Candidates); Assert.Equal(6, f.Store.Jobs()[0].Skipped);
        Assert.Equal(PlaceTemporalState.Outside, Assert.Single(f.Store.SearchPlaces(new(place.Id, Recursive: true)).Items).Evidence!.Temporal);
    }
    [Fact]
    public async Task Existing_large_synthetic_catalogue_checks_saved_place_candidate_and_association_queries()
    {
        var prior = Environment.GetEnvironmentVariable("PHOTOARCHIVE_SAVED_PLACE_CATALOGUE");
        if (string.IsNullOrWhiteSpace(prior)) { output.WriteLine("Existing synthetic scale catalogue not selected; no large catalogue generated."); return; }
        var work = Path.Combine(Fixture.FixtureRoot, Guid.NewGuid().ToString("N"), "large-place-copy"); Directory.CreateDirectory(work);
        using (var original = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = prior, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        using (var destination = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(work, "catalogue.sqlite"), Pooling = false }.ToString()))
        { original.Open(); destination.Open(); original.BackupDatabase(destination); }
        using var store = new SqliteCatalogue(work, TimeProvider.System);
        Assert.Equal(100_000, store.GetOverview().Candidates);
        var spatialWatch = Stopwatch.StartNew();
        var hits = store.SearchGeography(new(Latitude: 0, Longitude: 0, RadiusMetres: 100, Size: 200)); spatialWatch.Stop();
        var occurrence = Assert.Single(hits.Items);
        var place = store.SavePlace(New("Fictional scale place"));
        var job = store.EnqueueSavedPlaces(occurrence.SourceId, "selected", true, false);
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = store.DatabasePath, Pooling = false }.ToString()))
        {
            c.Open(); using var q = c.CreateCommand();
            // Bound this scale probe to one selected cached occurrence; do not reprocess the historic workload.
            q.CommandText = "UPDATE saved_place_jobs SET cursor=@after,upper_row=@upper WHERE job_id=@job";
            q.Parameters.AddWithValue("@after", occurrence.Row - 1); q.Parameters.AddWithValue("@upper", occurrence.Row); q.Parameters.AddWithValue("@job", job); q.ExecuteNonQuery();
            q.CommandText = "EXPLAIN QUERY PLAN SELECT id FROM saved_place_spatial WHERE min_lat<=0 AND max_lat>=0 AND min_lon<=0 AND max_lon>=0";
            using var r = q.ExecuteReader(); var indexed = false; while (r.Read()) indexed |= r.GetString(3).Contains("VIRTUAL TABLE INDEX", StringComparison.OrdinalIgnoreCase); Assert.True(indexed);
        }
        var match = Stopwatch.StartNew(); var lease = store.Claim(ScanWorker.LeaseDuration)!; await new SavedPlaceWorker(store).ProcessAsync(lease, default); match.Stop();
        var search = Stopwatch.StartNew(); var result = store.SearchPlaces(new(place.Id, Recursive: true)); search.Stop();
        Assert.Single(result.Items); Assert.Equal(1, store.Job(job).Candidates);
        output.WriteLine($"Existing 100000-coordinate catalogue copy: spatial candidate {spatialWatch.Elapsed.TotalMilliseconds:F2} ms; bounded saved-place match {match.Elapsed.TotalMilliseconds:F2} ms; association page {search.Elapsed.TotalMilliseconds:F2} ms. No historical geography benchmark or dataset acquisition repeated.");
    }
    [Fact]
    public async Task Synthetic_scale_measurement_uses_bounded_candidates_and_indexed_association_pages()
    {
        using var f = new Fixture(preserve: true); var source = Seed(f, 1000); await f.Store.RebuildGeographyAsync();
        for (var i = 0; i < 30; i++) f.Store.SavePlace(New($"Fictional area {i}", radius: 100 + i));
        using (var c = f.Connect()) using (var q = c.CreateCommand()) { q.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)"; q.ExecuteNonQuery(); }
        var before = new FileInfo(f.Store.DatabasePath).Length; var watch = Stopwatch.StartNew(); await Run(f, source); watch.Stop();
        var search = Stopwatch.StartNew(); var page = f.Store.SearchPlaces(new(Text: "Fictional", Recursive: true, Size: 20)); search.Stop();
        Assert.Equal(20, page.Items.Count); Assert.NotNull(page.Next);
        using (var c = f.Connect()) using (var q = c.CreateCommand())
        {
            q.CommandText = "SELECT COUNT(*) FROM saved_place_associations"; Assert.Equal(30L, q.ExecuteScalar());
            q.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)"; q.ExecuteNonQuery();
        }
        output.WriteLine($"Synthetic cached coordinate workload: 1000 occurrences, 30 overlapping places; match {watch.ElapsedMilliseconds} ms; page {search.ElapsedMilliseconds} ms; database growth {new FileInfo(f.Store.DatabasePath).Length - before} bytes; 30 associations instead of 30000 pairs. Fixture: {f.Base}");
    }
}
