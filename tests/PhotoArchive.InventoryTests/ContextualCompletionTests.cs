using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.Places;
using PhotoArchive.Infrastructure.Geography;
using PhotoArchive.Infrastructure.Inventory;
using Xunit;
using Xunit.Abstractions;
using static PhotoArchive.InventoryTests.ContextualLocationTests;

namespace PhotoArchive.InventoryTests;

public sealed class ContextualCompletionTests(ITestOutputHelper output)
{
    private static Guid Id(int n) => new(n, 0, 0, new byte[8]);
    private static readonly TemporalPlace Pier = new(Id(9001), "Fictional Lumen Pier", 1, Definition: new(-33.8731, 151.2062, 1000));
    private static readonly TemporalPlace Park = new(Id(9002), "Fictional Lantern Park", 1, Definition: new(-33.8731, 151.2062, 1200));
    private static TemporalLocationInput At(TemporalLocationInput input, string local, string? offset = "+00:00")
    {
        var metadata = TemporalLocationTests.Record(input.Occurrence, 300, input.Observed?.Searchable == true) with
        { Assertions = [new MetadataAssertion("date", "capture", null, JsonSerializer.SerializeToElement(new { local, precision = "second", offset }), [])] };
        return input with { Capture = TemporalLocationInference.Capture(metadata) };
    }
    private sealed record Label(string Name, TemporalLocationInput Target, TemporalLocationInput[] References,
        TemporalLocationOutcome Outcome, SavedPlaceResolution Resolution = SavedPlaceResolution.None, Guid? TruthPlace = null, bool WrongSuggestion = false);

    [Fact]
    public void Labelled_integrated_accuracy_qualification()
    {
        var target = Input(1, false, Context("target"), true);
        var before = Input(2, true, Context("before"), true, 240) with { ConfirmedPlaces = [Pier] };
        var after = Input(3, true, Context("after"), true, 360) with { ConfirmedPlaces = [Pier] };
        var noClock = target with { Capture = Input(1, false).Capture, Context = Context("target", Pier.Name, Pier.Name) };
        var exactTarget = noClock with { Context = Context("exact") };
        var exactRef = before with { Context = Context("exact") };
        var old = Pier with { Id=Id(9003), Name="Fictional Former Pier", Start = new(2025, 1, 1), End = new(2025, 12, 31), Definition = Pier.Definition! with { Start = new(2025, 1, 1), End = new(2025, 12, 31) } };
        var historicRef = At(exactRef, "2025-06-01T12:00:00") with { ConfirmedPlaces = [old] };
        var dayPlace = Pier with { Start = new(2026, 12, 19), End = new(2026, 12, 19), Definition = Pier.Definition! with { Start = new(2026, 12, 19), End = new(2026, 12, 19) } };
        var smallA = Pier with { Definition = new(-33.8731, 151.2062, 40) };
        var smallB = Park with { Definition = new(-33.8722, 151.2062, 40) };
        var cases = new Label[] {
            new("temporal shared place", target, [before, after], TemporalLocationOutcome.Suggested, SavedPlaceResolution.Agreed, Pier.Id),
            new("temporal only cached context missing", target with { Context=null }, [before with { Context=null }, after with { Context=null }], TemporalLocationOutcome.Suggested, SavedPlaceResolution.Agreed, Pier.Id),
            new("no clock combined cached context", noClock, [before, after], TemporalLocationOutcome.Suggested, SavedPlaceResolution.Agreed, Pier.Id),
            new("exact correspondence no clock", exactTarget, [exactRef], TemporalLocationOutcome.Suggested, SavedPlaceResolution.Agreed, Pier.Id),
            new("single temporal reference", target, [before], TemporalLocationOutcome.Suggested, SavedPlaceResolution.Agreed, Pier.Id),
            new("multiple shared overlapping places", target, [before with { ConfirmedPlaces=[Pier,Park] }, after with { ConfirmedPlaces=[Park,Pier] }], TemporalLocationOutcome.Suggested, SavedPlaceResolution.Ambiguous),
            new("split overlapping memberships", target, [before, after with { ConfirmedPlaces=[Park] }], TemporalLocationOutcome.Suggested, SavedPlaceResolution.Ambiguous),
            new("disjoint memberships within geographic threshold", target, [before with { ConfirmedPlaces=[smallA] }, Input(3,true,Context("after"),true,360,-33.8722) with { ConfirmedPlaces=[smallB] }], TemporalLocationOutcome.Conflicting, SavedPlaceResolution.Conflicting),
            new("historical place outside target date", exactTarget, [historicRef], TemporalLocationOutcome.Conflicting, SavedPlaceResolution.HistoricalConflict),
            new("unzoned validity boundary unknown", At(exactTarget,"2026-12-19T00:10:00",null), [exactRef with { ConfirmedPlaces=[dayPlace] }], TemporalLocationOutcome.Suggested, SavedPlaceResolution.ValidityUnknown),
            new("missing date bounded place", exactTarget with { Capture=new(null,null,"MissingOrConflictingCaptureTime","[]") }, [exactRef with { ConfirmedPlaces=[dayPlace] }], TemporalLocationOutcome.Suggested, SavedPlaceResolution.ValidityUnknown),
            new("contradictory date bounded place", exactTarget with { Capture=exactTarget.Capture with { Reason="MissingOrConflictingCaptureTime" } }, [exactRef with { ConfirmedPlaces=[dayPlace] }], TemporalLocationOutcome.Conflicting, SavedPlaceResolution.HistoricalConflict),
            new("valid alternative retains expired provenance", exactTarget, [historicRef with { ConfirmedPlaces=[old,Pier] }], TemporalLocationOutcome.Suggested, SavedPlaceResolution.Agreed, Pier.Id),
            new("generic visual scene without text", noClock with { Context=Context("target") }, [before,after], TemporalLocationOutcome.Insufficient),
            new("similar scene different observed geography", noClock, [before,Input(4,true,Context("distant"),latitude:-37.8)], TemporalLocationOutcome.Conflicting),
            new("OCR and description contradict", noClock with { Context=Context("target",Pier.Name,Park.Name) }, [before,after with { ConfirmedPlaces=[Park] }], TemporalLocationOutcome.Conflicting),
            new("isolated place text", noClock with { Context=Context("target",Pier.Name) with { ExactDigest=null,Perceptual=null,Embeddings=[] } }, [before,after], TemporalLocationOutcome.Insufficient),
            new("missing all inference evidence", Input(1,false), [Input(2,true)], TemporalLocationOutcome.Insufficient),
            new("stale observed reference", exactTarget, [exactRef with { Current=false }], TemporalLocationOutcome.Insufficient),
            new("existing observed target GPS", before, [after], TemporalLocationOutcome.Ineligible),
            new("inferred suggestion cannot reference", exactTarget, [Input(2,false,Context("exact"))], TemporalLocationOutcome.Insufficient),
            new("duplicate pixels not independent", target with { Context=Context("same") }, [before with { Context=Context("same") },after with { Context=Context("same") }], TemporalLocationOutcome.Suggested, SavedPlaceResolution.Agreed, Pier.Id),
            new("mixed saved-place revisions", target, [before,after with { ConfirmedPlaces=[Pier with { DefinitionRevision=2 }] }], TemporalLocationOutcome.Conflicting, SavedPlaceResolution.Conflicting),
            new("bounded saved-place evidence overflow", target, [before with { PlaceLimitExceeded=true },after], TemporalLocationOutcome.Insufficient),
            new("misleading cached text indistinguishable from true mention", noClock, [before,after], TemporalLocationOutcome.Suggested, SavedPlaceResolution.Agreed, Id(9999), true)
        };
        var records = cases.Select(label => {
            var result = ContextualLocationInference.Infer(label.Target,label.References,new());
            Assert.True(label.Outcome==result.Outcome,$"{label.Name}: expected {label.Outcome}; actual {result.Outcome} ({string.Join(';',result.Reasons)})"); Assert.Equal(label.Resolution,result.PlaceResolution);
            var issued = result.Outcome==TemporalLocationOutcome.Suggested;
            if (issued && label.TruthPlace.HasValue && !label.WrongSuggestion) Assert.Equal(label.TruthPlace,result.Place?.Id);
            if (label.WrongSuggestion) { Assert.NotEqual(label.TruthPlace,result.Place?.Id); Assert.Equal(LocationEvidenceStrength.Limited,result.Strength); }
            if (result.PlaceResolution==SavedPlaceResolution.Ambiguous) { Assert.Null(result.Place); Assert.Equal(2,result.SavedPlaces!.Count); Assert.Equal(LocationEvidenceStrength.Limited,result.Strength); }
            if (label.Name.Contains("duplicate",StringComparison.Ordinal)) Assert.Equal(LocationEvidenceStrength.Limited,result.Strength);
            var reversed=ContextualLocationInference.Infer(label.Target,label.References.Reverse().ToArray(),new());
            Assert.Equal(JsonSerializer.Serialize(result),JsonSerializer.Serialize(reversed));
            return new { label.Name, Outcome=result.Outcome.ToString(), Strength=result.Strength.ToString(), Resolution=result.PlaceResolution.ToString(),
                Classification=issued ? label.WrongSuggestion ? "Incorrect suggestion (Limited)" : "Correct suggestion" : result.Outcome.ToString() };
        }).ToArray();
        var eligible=records.Count(r=>r.Outcome!="Ineligible"); var correct=records.Count(r=>r.Classification=="Correct suggestion"); var incorrect=records.Count(r=>r.Classification.StartsWith("Incorrect",StringComparison.Ordinal));
        var issued=correct+incorrect;
        var summary=new { Cases=records.Length, Eligible=eligible, Issued=issued, Correct=correct, Incorrect=incorrect, Conflicting=records.Count(r=>r.Outcome=="Conflicting"), Insufficient=records.Count(r=>r.Outcome=="Insufficient"), Ineligible=records.Count(r=>r.Outcome=="Ineligible"),
            Coverage=issued/(double)eligible, ObservedCorrectness=correct/(double)issued, IncorrectAboveLimited=records.Count(r=>r.Classification.StartsWith("Incorrect",StringComparison.Ordinal)&&r.Strength!="Limited") };
        Assert.Equal(0,summary.IncorrectAboveLimited);
        File.WriteAllText(Path.Combine(Fixture.FixtureRoot,"phase5d34-qualification.json"),JsonSerializer.Serialize(new { Summary=summary, Cases=records },new JsonSerializerOptions { WriteIndented=true }));
        output.WriteLine(JsonSerializer.Serialize(summary));
    }

    [Fact]
    public async Task Place_overlap_archival_definition_changes_and_human_decisions_remain_separate()
    {
        using var f=new Fixture(); var source=Seed(f);
        TemporalLocationTests.Save(f,Id(2),TemporalLocationTests.Record(Id(2),240,true));
        TemporalLocationTests.Save(f,Id(3),TemporalLocationTests.Record(Id(3),300,false));
        TemporalLocationTests.Save(f,Id(5),TemporalLocationTests.Record(Id(5),360,true)); await f.Store.RebuildGeographyAsync();
        var places=new[]{Pier,Park}.Select(p=>f.Store.SavePlace(new(p.Id,p.Name,null,null,[],p.Definition!,null,false,0,0,default,default))).ToArray();
        var parent=f.Store.SavePlace(new(Id(9990),"Fictional organisational parent",null,null,[],new(-37.8,144.9,100),null,false,0,0,default,default));
        places[0]=f.Store.SavePlace(places[0] with { Parent=parent.Id });
        foreach(var p in places)f.Store.DecidePlaces(p.Id,[Id(2),Id(5)],PlaceDecision.Confirmed);
        Queue(f.Store,source);await Worker(f).RunNextAsync(); var first=f.Store.ReadTemporalLocation(Id(3))!;
        Assert.Equal(SavedPlaceResolution.Ambiguous,first.Result.PlaceResolution);Assert.Equal(2,first.Result.SavedPlaces!.Count);Assert.Null(first.Result.Place);
        Assert.DoesNotContain(first.Result.SavedPlaces,e=>e.Place.Id==parent.Id);
        f.Store.DecideTemporalLocation(Id(3),first.EvidenceKey,PlaceDecision.Confirmed);
        Queue(f.Store,source,force:true);await Worker(f).RunNextAsync();Assert.True(f.Store.ReadTemporalLocation(Id(3))!.DecisionCurrent);
        f.Store.SavePlace(places[1] with { Archived=true }); Assert.False(f.Store.ReadTemporalLocation(Id(3))!.Current);
        Queue(f.Store,source);await Worker(f).RunNextAsync();var agreed=f.Store.ReadTemporalLocation(Id(3))!;
        Assert.Equal(Pier.Id,agreed.Result.Place!.Id);Assert.Equal(PlaceDecision.Confirmed,agreed.Decision);Assert.False(agreed.DecisionCurrent);
        f.Store.SavePlace(places[0] with { Definition=places[0].Definition with { RadiusMetres=1 } });Assert.False(f.Store.ReadTemporalLocation(Id(3))!.Current);
        Queue(f.Store,source);await Worker(f).RunNextAsync();var revised=f.Store.ReadTemporalLocation(Id(3))!;
        Assert.Null(revised.Result.Place);Assert.Equal(PlaceDecision.Confirmed,revised.Decision);Assert.False(revised.DecisionCurrent);
        Assert.True(f.Store.ReadGeography(Id(2))!.Projection.Searchable);Assert.Equal(GeographicState.Missing,f.Store.ReadGeography(Id(3))!.Projection.State);
        using var reopened=new SqliteCatalogue(f.Catalogue,f.Clock);Assert.Equal(PlaceDecision.Confirmed,reopened.ReadTemporalLocation(Id(3))!.Decision);
        Assert.DoesNotContain(reopened.SearchPlaces(new(Place:Pier.Id,State:PlaceAssociationState.Confirmed,Recursive:true)).Items,p=>p.Occurrence==Id(3));
    }

    [Fact]
    public async Task Schema_fourteen_upgrade_preserves_queued_scope_and_review_decisions()
    {
        using var f=new Fixture();var source=Seed(f);await f.Store.RebuildGeographyAsync();Cache(f,Id(2),"same");Cache(f,Id(3),"same");
        Queue(f.Store,source);await Worker(f).RunNextAsync();var prior=f.Store.ReadTemporalLocation(Id(3))!;f.Store.DecideTemporalLocation(Id(3),prior.EvidenceKey,PlaceDecision.Rejected);
        var pending=Queue(f.Store,source);
        f.RemoveFaceSchemaForLegacyTest();
        using(var c=f.Connect())using(var q=c.CreateCommand()){
            var old=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("contextual-observed-location-v2"+JsonSerializer.Serialize(new TemporalLocationPolicy()))));
            q.CommandText="UPDATE temporal_settings SET policy=@old;UPDATE temporal_runs SET policy=@old,evidence_key='old-review',record_json=json_set(record_json,'$.Algorithm','contextual-observed-location-v2','$.EvidenceKey','old-review');UPDATE temporal_decisions SET evidence_key='old-review';PRAGMA user_version=14;";q.Parameters.AddWithValue("@old",old);q.ExecuteNonQuery();
        }
        using var reopened=new SqliteCatalogue(f.Catalogue,f.Clock);Assert.False(reopened.ReadTemporalLocation(Id(3))!.Current);Assert.Equal(PlaceDecision.Rejected,reopened.ReadTemporalLocation(Id(3))!.Decision);
        var worker=new ScanWorker(reopened,new FakeArchive(f.Archive),f.Clock,temporal:new TemporalLocationWorker(reopened));await worker.RunNextAsync();Assert.Equal(JobState.Completed,reopened.Job(pending).State);
        Assert.True(reopened.ReadTemporalLocation(Id(3))!.Current);Assert.Equal(PlaceDecision.Rejected,reopened.ReadTemporalLocation(Id(3))!.Decision);Assert.False(reopened.ReadTemporalLocation(Id(3))!.DecisionCurrent);
    }

    [Fact]
    public void Prepare_isolated_completion_workspace_from_existing_synthetic_fixture()
    {
        if(Environment.GetEnvironmentVariable("PHOTOARCHIVE_CONTEXT_COMPLETION_FIXTURE")!="1") {output.WriteLine("Completion fixture copying is opt-in.");return;}
        var original=File.ReadAllText(Path.Combine(Fixture.FixtureRoot,"phase5d2-desktop-workspace.txt")).Trim();
        Assert.StartsWith(Fixture.FixtureRoot,Path.GetFullPath(original),StringComparison.OrdinalIgnoreCase);
        using var f=new Fixture(preserve:true);
        using(var source=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource=Path.Combine(original,"catalogue.sqlite"),Mode=Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly,Pooling=false }.ToString()))
        using(var destination=f.Connect()) {source.Open();source.BackupDatabase(destination);}
        using var store=new SqliteCatalogue(f.Catalogue,f.Clock);
        var place=store.SavePlace(new(Park.Id,Park.Name,null,null,[],Park.Definition!,null,false,0,0,default,default));
        var refs=store.GetInventory(new InventoryFilter()).Items.Where(i=>i.FileName.StartsWith("reference-pier",StringComparison.Ordinal)).Select(i=>i.Id).ToArray();
        Assert.Equal(2,refs.Length);store.DecidePlaces(place.Id,refs,PlaceDecision.Confirmed);
        File.WriteAllText(Path.Combine(Fixture.FixtureRoot,"phase5d34-desktop-workspace.txt"),f.Catalogue);
        output.WriteLine("Isolated completion catalogue prepared using existing synthetic photographs.");
    }
}
