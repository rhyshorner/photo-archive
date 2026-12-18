using System.Diagnostics;
using System.Text.Json;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.Places;
using PhotoArchive.Infrastructure.Geography;
using PhotoArchive.Infrastructure.Inventory;
using Xunit;
using Xunit.Abstractions;

namespace PhotoArchive.InventoryTests;

public sealed class TemporalLocationTests(ITestOutputHelper output)
{
    internal static MetadataRecord Record(Guid id, int seconds, bool gps, string serial = "fictional-camera-A", bool zoned = true, double latitude = -33.8731, double longitude = 151.2062)
    {
        var record = GeographicTests.Record(id, latitude, longitude);
        var capture = new MetadataAssertion("date", "capture", null, JsonSerializer.SerializeToElement(new { local = new DateTime(2026, 12, 18, 12, 0, 0).AddSeconds(seconds).ToString("yyyy-MM-dd'T'HH:mm:ss"), precision = "second", offset = zoned ? "+00:00" : null }), []);
        return record with { Evidence = [..gps ? record.Evidence : [], new(99,"embedded",null,1,GeographicTests.Tag("BodySerialNumber",serial))], Assertions = [capture],
            Projection = record.Projection with { HasGps = gps, Camera = "Fictional Camera" } };
    }
    private static TemporalLocationInput Input(long row, int seconds, bool gps, double lat = -33.8731, double lon = 151.2062, string serial = "fictional-camera-A", bool zoned = true)
    {
        var id = new Guid((int)row, 0, 0, new byte[8]); var record = Record(id, seconds, gps, serial, zoned, lat, lon);
        return new(row, id, 1, row, $"fixture-{row}.jpg", $"selected/fixture-{row}.jpg", TemporalLocationInference.Capture(record), GeographicProjector.Project(record), true, [], null, "snapshot-" + row);
    }
    [Fact]
    public void Deterministic_observed_only_corroboration_single_conflict_and_review_flags()
    {
        var target = Input(2, 300, false); var before = Input(1, 240, true); var after = Input(3, 360, true, -33.87315, 151.2062);
        var result = TemporalLocationInference.Infer(target, [after, before], new());
        Assert.Equal(TemporalLocationOutcome.Suggested, result.Outcome); Assert.Equal(LocationEvidenceStrength.Corroborated, result.Strength);
        Assert.Equal(new double?[] { -60d, 60d }, result.References.Select(r => r.SecondsFromTarget)); Assert.Contains("NoTargetCoordinateAssigned", string.Join(";", result.Reasons));
        Assert.Equal(LocationEvidenceStrength.Limited, TemporalLocationInference.Infer(target, [before], new()).Strength);
        Assert.Equal(TemporalLocationOutcome.Conflicting, TemporalLocationInference.Infer(target, [before, Input(4, 360, true, -37.8, 144.9)], new()).Outcome);
        Assert.Equal(TemporalLocationOutcome.Ineligible, TemporalLocationInference.Infer(before, [after], new()).Outcome);
        Assert.Equal(TemporalLocationOutcome.Insufficient, TemporalLocationInference.Infer(target, [Input(5, 300, true, 0, 0)], new()).Outcome);
        var conflict = before with { Observed = before.Observed! with { State = GeographicState.Conflicting, Conflicts = ["latitude"] } };
        Assert.Equal(TemporalLocationOutcome.Insufficient, TemporalLocationInference.Infer(target, [conflict], new()).Outcome);
        Assert.Equal(TemporalLocationOutcome.Insufficient, TemporalLocationInference.Infer(target, [before with { Current = false }], new()).Outcome);
        Assert.Equal(TemporalLocationOutcome.Insufficient, TemporalLocationInference.Infer(target, [Input(6, 300, false)], new()).Outcome); // No inference-to-inference propagation.
        Assert.Equal(TemporalLocationOutcome.Insufficient, TemporalLocationInference.Infer(target, [before], new(WindowSeconds: 30)).Outcome);
        Assert.Equal(TemporalLocationOutcome.Insufficient, TemporalLocationInference.Infer(target, Enumerable.Range(10, 34).Select(i => Input(i, 300, true)).ToArray(), new()).Outcome);
    }
    [Fact]
    public void Capture_time_precision_timezone_and_camera_identity_are_explicit()
    {
        var target = Input(2, 300, false);
        Assert.Equal(TemporalLocationOutcome.Insufficient, TemporalLocationInference.Infer(target, [Input(1, 299, true, serial: "another-camera")], new()).Outcome);
        Assert.Equal(TemporalLocationOutcome.Insufficient, TemporalLocationInference.Infer(Input(2, 300, false, zoned: false), [Input(1, 299, true)], new()).Outcome);
        Assert.Null(TemporalLocationInference.Capture(Record(Guid.NewGuid(), 0, false) with { Assertions = [] }).UtcTicks);
        var record = Record(Guid.NewGuid(), 0, false);
        Assert.Null(TemporalLocationInference.Capture(record with { Evidence = [], Projection = record.Projection with { CaptureDate = "2026-12-18" } }).UtcTicks);
        Assert.Null(TemporalLocationInference.Capture(record with { Assertions = [record.Assertions[0] with { Value = JsonSerializer.SerializeToElement(new { local = "2026-12-18", precision = "day", offset = "+00:00" }) }] }).UtcTicks);
        Assert.Null(TemporalLocationInference.Capture(record with { Assertions = [..record.Assertions, record.Assertions[0]], Conflicts = ["date:capture"] }).UtcTicks);
        var badAccuracy = Input(1, 300, true); badAccuracy = badAccuracy with { Observed = badAccuracy.Observed! with { AccuracyMetres = 500 } };
        Assert.False(TemporalLocationInference.ReferenceEligible(badAccuracy, new()));
    }
    private static Guid Seed(Fixture fixture, int count = 6)
    {
        var source = fixture.Service(new FakeArchive(fixture.Archive)).Register(fixture.Archive, "Temporal synthetic source"); GeographicTests.Seed(fixture, source.Id, count); return source.Id;
    }
    private static Guid Id(int n) => new(n, 0, 0, new byte[8]);
    internal static void Save(Fixture f, Guid id, MetadataRecord record)
    {
        using var c = f.Connect(); using var q = c.CreateCommand(); q.CommandText = """
            UPDATE metadata_runs SET record_json=@json WHERE id=(SELECT run_id FROM metadata_current WHERE occurrence_id=@id);
            UPDATE metadata_current SET gps=@gps WHERE occurrence_id=@id;
            UPDATE geographic_current SET projection_version=0 WHERE occurrence_id=@id;
            """; q.Parameters.AddWithValue("@json", JsonSerializer.Serialize(record)); q.Parameters.AddWithValue("@id", id.ToString("N")); q.Parameters.AddWithValue("@gps", record.Projection.HasGps); q.ExecuteNonQuery();
    }
    private static long Queue(SqliteCatalogue store, Guid source, bool recursive = false, bool force = false, TemporalLocationPolicy? policy = null) =>
        store.EnqueueProcessing(source, new DescriptionScope("selected", recursive, force, new("unused", "1", "local", "unused", "unused", "", null, 0, false), new()),
            false, false, false, false, discover: false, temporalLocation: true, temporalPolicy: policy);
    private static ScanWorker Worker(Fixture f, SqliteCatalogue? store = null) => new(store ?? f.Store, new FakeArchive(f.Archive), f.Clock, temporal: new TemporalLocationWorker(store ?? f.Store));
    [Fact]
    public async Task Scoped_persistence_reuse_force_settings_staleness_and_manual_decisions()
    {
        using var f = new Fixture(); var source = Seed(f);
        Save(f, Id(2), Record(Id(2), 240, true)); Save(f, Id(3), Record(Id(3), 300, false)); Save(f, Id(5), Record(Id(5), 360, true));
        Save(f, Id(1), Record(Id(1), 299, true, latitude: -37.8, longitude: 144.9)); // Nested, outside the default scope.
        await f.Store.RebuildGeographyAsync();
        var originals = new[] { f.Store.ReadMetadata(Id(2)), f.Store.ReadMetadata(Id(3)), f.Store.ReadMetadata(Id(5)) }.Select(r => JsonSerializer.Serialize(r)).ToArray();
        var place = f.Store.SavePlace(new(Guid.NewGuid(), "Fictional reference park", null, null, [], new(-33.8731,151.2062,1000),null,false,0,0,default,default));
        f.Store.DecidePlaces(place.Id,[Id(2),Id(5)],PlaceDecision.Confirmed);
        var job = Queue(f.Store, source); await Worker(f).RunNextAsync(); Assert.Equal(JobState.Completed, f.Store.Job(job).State);
        var first = f.Store.ReadTemporalLocation(Id(3))!; Assert.True(first.Current); Assert.Equal(LocationEvidenceStrength.Corroborated, first.Result.Strength); Assert.Equal(place.Id, first.Result.Place!.Id);
        Assert.Equal(2,first.Result.References.Count); Assert.Equal(TemporalLocationOutcome.Ineligible,f.Store.ReadTemporalLocation(Id(2))!.Result.Outcome);
        f.Store.DecideTemporalLocation(Id(3),first.EvidenceKey,PlaceDecision.Confirmed);
        Assert.DoesNotContain(f.Store.SearchPlaces(new(Place:place.Id,State:PlaceAssociationState.Confirmed,Recursive:true)).Items,a=>a.Occurrence==Id(3)); // Review never creates observed or saved-place reference coordinates.
        job=Queue(f.Store,source);await Worker(f).RunNextAsync(); Assert.True(f.Store.Job(job).Skipped>0);
        var repeated=f.Store.ReadTemporalLocation(Id(3))!;Assert.Equal(first.EvidenceKey,repeated.EvidenceKey);Assert.True(repeated.DecisionCurrent);
        job=Queue(f.Store,source,force:true);await Worker(f).RunNextAsync();Assert.Equal(0,f.Store.Job(job).Skipped);Assert.True(f.Store.ReadTemporalLocation(Id(3))!.DecisionCurrent);
        using(var reopened=new SqliteCatalogue(f.Catalogue,f.Clock))Assert.Equal(PlaceDecision.Confirmed,reopened.ReadTemporalLocation(Id(3))!.Decision);
        Save(f,Id(5),Record(Id(5),360,true,latitude:-37.8,longitude:144.9));Assert.False(f.Store.ReadTemporalLocation(Id(3))!.Current);
        Assert.Throws<InventoryPolicyException>(()=>f.Store.DecideTemporalLocation(Id(3),first.EvidenceKey,PlaceDecision.Rejected));
        await f.Store.RebuildGeographyAsync();job=Queue(f.Store,source);await Worker(f).RunNextAsync();
        var conflict=f.Store.ReadTemporalLocation(Id(3))!;Assert.Equal(TemporalLocationOutcome.Conflicting,conflict.Result.Outcome);Assert.Equal(PlaceDecision.Confirmed,conflict.Decision);Assert.False(conflict.DecisionCurrent);
        job=Queue(f.Store,source,policy:new(WindowSeconds:30));Assert.False(f.Store.ReadTemporalLocation(Id(3))!.Current);await Worker(f).RunNextAsync();Assert.Equal(TemporalLocationOutcome.Insufficient,f.Store.ReadTemporalLocation(Id(3))!.Result.Outcome);
        Assert.Equal(originals[0],JsonSerializer.Serialize(f.Store.ReadMetadata(Id(2))));Assert.Equal(originals[1],JsonSerializer.Serialize(f.Store.ReadMetadata(Id(3))));
    }
    [Fact]
    public async Task Recursive_scope_pause_cancellation_expired_leases_and_schema_upgrade_preserve_state()
    {
        using var f=new Fixture();var source=Seed(f);Save(f,Id(2),Record(Id(2),240,true));Save(f,Id(3),Record(Id(3),300,false));Save(f,Id(1),Record(Id(1),360,true,latitude:-37.8,longitude:144.9));await f.Store.RebuildGeographyAsync();
        var job=Queue(f.Store,source);f.Store.Control(job,JobAction.Pause);Assert.False(await Worker(f).RunNextAsync());f.Store.Control(job,JobAction.Resume);
        var abandoned=f.Store.Claim(ScanWorker.LeaseDuration)!;f.Clock.Advance(TimeSpan.FromMinutes(1));var recovered=f.Store.Claim(ScanWorker.LeaseDuration)!;Assert.True(recovered.Recovered);
        await new TemporalLocationWorker(f.Store).ProcessAsync(abandoned,default);Assert.Equal(JobState.Running,f.Store.Job(job).State);
        using(var cancelled=new CancellationTokenSource()){cancelled.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>new TemporalLocationWorker(f.Store).ProcessAsync(recovered,cancelled.Token));}f.Store.Release(recovered);
        await Worker(f).RunNextAsync();Assert.Equal(LocationEvidenceStrength.Limited,f.Store.ReadTemporalLocation(Id(3))!.Result.Strength);
        job=Queue(f.Store,source,recursive:true);await Worker(f).RunNextAsync();Assert.Equal(TemporalLocationOutcome.Conflicting,f.Store.ReadTemporalLocation(Id(3))!.Result.Outcome);
        job=Queue(f.Store,source);f.Store.Control(job,JobAction.Cancel);Assert.False(await Worker(f).RunNextAsync());
        var place=f.Store.SavePlace(new(Guid.NewGuid(),"Retained place",null,null,[],new(-33.87,151.2),null,false,0,0,default,default));f.Store.DecidePlaces(place.Id,[Id(3)],PlaceDecision.Rejected);
        f.RemoveTemporalSchemaForLegacyTest();using(var c=f.Connect())using(var q=c.CreateCommand()){q.CommandText="PRAGMA user_version=12";q.ExecuteNonQuery();}
        using var upgraded=new SqliteCatalogue(f.Catalogue,f.Clock);Assert.Equal(place.Id,upgraded.ReadPlace(place.Id)!.Id);Assert.Equal(PlaceDecision.Rejected,Assert.Single(upgraded.SearchPlaces(new(Place:place.Id,Recursive:true)).Items).Decision);
    }
    [Fact]
    public async Task Indexed_reference_and_target_queries_have_bounded_candidates()
    {
        using var f=new Fixture();var source=Seed(f,400);
        for(var i=1;i<=400;i++)Save(f,Id(i),Record(Id(i),i*30,i%20==0));await f.Store.RebuildGeographyAsync();
        var job=Queue(f.Store,source,recursive:true);var clock=Stopwatch.StartNew();await Worker(f).RunNextAsync();Assert.Equal(JobState.Completed,f.Store.Job(job).State);
        using var c=f.Connect();using var q=c.CreateCommand();q.CommandText="EXPLAIN QUERY PLAN SELECT record_json FROM temporal_inputs INDEXED BY temporal_capture_lookup WHERE reference=1 AND source_id=@source AND generation=@generation AND clock=@clock AND captured BETWEEN @start AND @end ORDER BY captured,occurrence_row LIMIT 33";
        q.Parameters.AddWithValue("@source",source.ToString("N"));q.Parameters.AddWithValue("@generation",0);q.Parameters.AddWithValue("@clock","fixture");q.Parameters.AddWithValue("@start",0);q.Parameters.AddWithValue("@end",1);
        var plan=new List<string>();using(var r=q.ExecuteReader())while(r.Read())plan.Add(r.GetString(3));Assert.Contains(plan,line=>line.Contains("SEARCH temporal_inputs USING INDEX temporal_capture_lookup",StringComparison.Ordinal));
        q.Parameters.Clear();q.CommandText="SELECT MAX(json_array_length(record_json,'$.Result.References')) FROM temporal_runs";Assert.InRange((long)q.ExecuteScalar()!,0,32);
        output.WriteLine($"400 cached occurrences: {clock.Elapsed.TotalMilliseconds:F0} ms; indexed bounded reference retrieval: {string.Join(";",plan)}");
        File.WriteAllText(Path.Combine(Fixture.FixtureRoot,"phase5d1-performance.json"),JsonSerializer.Serialize(new { Count=400,Milliseconds=clock.Elapsed.TotalMilliseconds,ReferenceLimit=32,Plan=plan },new JsonSerializerOptions{WriteIndented=true}));
    }

    [Fact]
    public async Task Prepare_synthetic_desktop_acceptance_workspace()
    {
        if(Environment.GetEnvironmentVariable("PHOTOARCHIVE_TEMPORAL_FIXTURE")!="1"){output.WriteLine("Desktop fixture generation is explicitly opt-in.");return;}
        using var f=new Fixture(preserve:true);var folder=Path.Combine(f.Archive,"selected");Directory.CreateDirectory(Path.Combine(folder,"nested"));
        var names=new[]{"reference-before.jpg","target-no-gps.jpg","reference-after.jpg","target-no-offset.jpg","target-other-camera.jpg"};
        var image=VisualFixtures.Encode(240,160,VisualFixtures.Pattern,SkiaSharp.SKEncodedImageFormat.Jpeg);
        foreach(var name in names)File.WriteAllBytes(Path.Combine(folder,name),image);
        File.WriteAllBytes(Path.Combine(folder,"nested","outside-default-scope.jpg"),image);
        var files=new PhotoArchive.Infrastructure.Inventory.WindowsArchiveFileSystem();var source=f.Service(files).Register(folder,"Fictional temporal photographs");
        f.Store.Enqueue(source.Id);var scanner=new ScanWorker(f.Store,files,f.Clock);while(await scanner.RunNextAsync()){}
        var originals=Directory.GetFiles(folder,"*.jpg",SearchOption.AllDirectories).ToDictionary(p=>p,GeographicPackFiles.Hash);
        foreach(var item in f.Store.GetInventory(new InventoryFilter()).Items)
        {
            var reference=item.FileName.StartsWith("reference",StringComparison.Ordinal)||item.FileName.StartsWith("outside",StringComparison.Ordinal);
            var seconds=item.FileName.Contains("before",StringComparison.Ordinal)?240:item.FileName.Contains("after",StringComparison.Ordinal)?360:300;
            var record=Record(item.Id,seconds,reference,serial:item.FileName.Contains("other-camera",StringComparison.Ordinal)?"fictional-camera-B":"fictional-camera-A",
                zoned:!item.FileName.Contains("no-offset",StringComparison.Ordinal),latitude:item.FileName.StartsWith("outside",StringComparison.Ordinal)?-37.8:-33.8731);
            record=record with { Projection=record.Projection with { Width=240,Height=160 } };
            using var c=f.Connect();using var q=c.CreateCommand();q.CommandText="""
                INSERT INTO metadata_runs(occurrence_id,revision,provider_key,input_key,record_json) VALUES(@id,1,'synthetic-temporal','synthetic-temporal',@json);
                INSERT INTO metadata_current(occurrence_id,revision,run_id,status,gps,detected_format,width,height,camera) VALUES(@id,1,last_insert_rowid(),1,@gps,'JPEG',240,160,'Fictional Camera');
                """;q.Parameters.AddWithValue("@id",item.Id.ToString("N"));q.Parameters.AddWithValue("@json",JsonSerializer.Serialize(record));q.Parameters.AddWithValue("@gps",reference);q.ExecuteNonQuery();
        }
        await f.Store.RebuildGeographyAsync();
        var park=f.Store.SavePlace(new(Guid.NewGuid(),"Fictional reference park",null,"Recreation",[],new(-33.8731,151.2062,1000),null,false,0,0,default,default));
        var references=f.Store.GetInventory(new InventoryFilter()).Items.Where(i=>i.FileName.StartsWith("reference",StringComparison.Ordinal)).Select(i=>i.Id).ToArray();f.Store.DecidePlaces(park.Id,references,PlaceDecision.Confirmed);
        Assert.All(originals,p=>Assert.Equal(p.Value,GeographicPackFiles.Hash(p.Key)));
        File.WriteAllText(Path.Combine(Fixture.FixtureRoot,"phase5d1-desktop-workspace.txt"),f.Catalogue);
        output.WriteLine("Temporal acceptance fixture: "+f.Catalogue);
    }
}
