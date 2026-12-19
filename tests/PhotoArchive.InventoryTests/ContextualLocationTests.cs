using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Ocr;
using PhotoArchive.Application.Places;
using PhotoArchive.Application.Semantics;
using PhotoArchive.Infrastructure.Geography;
using PhotoArchive.Infrastructure.Inventory;
using Xunit;
using Xunit.Abstractions;

namespace PhotoArchive.InventoryTests;

public sealed class ContextualLocationTests(ITestOutputHelper output)
{
    private static Guid Id(int n) => new(n, 0, 0, new byte[8]);
    private static readonly EmbeddingSpace Space = new("synthetic-visual", "fixture-digest", "local", "synthetic-v1", 4);
    private static readonly TemporalPlace Pier = new(Id(9001), "Fictional Lumen Pier", 1);
    private static readonly TemporalPlace Arch = new(Id(9002), "Fictional Quarry Arch", 1);
    internal static CachedLocationContext Context(string digest, string? ocr = null, string? description = null, string? space = null, bool embeddings = true) =>
        new("fixture-pixels-v1", digest, 0x8a17b63ce058fd29UL, embeddings ? [new(space ?? Space.Key, [1, 0, 0, 0], "synthetic-embedding")] : [], ocr, description, "cache-" + digest);
    internal static TemporalLocationInput Input(int id, bool gps, CachedLocationContext? context = null, bool clock = false, int seconds = 300, double latitude = -33.8731) =>
        new(id, Id(id), 1, id, $"context-{id}.jpg", $"selected/context-{id}.jpg",
            TemporalLocationInference.Capture(TemporalLocationTests.Record(Id(id), seconds, gps, zoned: clock, latitude: latitude)),
            GeographicProjector.Project(TemporalLocationTests.Record(Id(id), seconds, gps, zoned: clock, latitude: latitude)), true, [], null, "snapshot-" + id, Context: context);

    [Fact]
    public void Exact_correspondence_without_clocks_is_limited_and_never_assigns_target_coordinates()
    {
        var target = Input(1, false, Context("exact")); var reference = Input(2, true, Context("exact"));
        var result = ContextualLocationInference.Infer(target, [reference], new());
        Assert.Equal(TemporalLocationOutcome.Suggested, result.Outcome); Assert.Equal(LocationEvidenceStrength.Limited, result.Strength);
        var support = Assert.Single(result.References); Assert.Null(support.SecondsFromTarget); Assert.True(support.Correspondence!.ExactPixels);
        Assert.Contains("NoTargetCoordinateAssigned", string.Join(';', result.Reasons)); Assert.Equal(GeographicState.Missing, target.Observed!.State);
        Assert.Equal(TemporalLocationOutcome.Insufficient, ContextualLocationInference.Infer(target, [Input(3, false, Context("exact"))], new()).Outcome);
        Assert.Equal(TemporalLocationOutcome.Ineligible, ContextualLocationInference.Infer(reference, [target], new()).Outcome);
        Assert.Equal(TemporalLocationOutcome.Conflicting, ContextualLocationInference.Infer(target, [reference, Input(4, true, Context("exact"), latitude: -37.8)], new()).Outcome);
    }

    [Fact]
    public void Generic_visual_similarity_and_correlated_text_do_not_manufacture_strong_geography()
    {
        var target = Input(1, false, Context("target")); var reference = Input(2, true, Context("reference")) with { ConfirmedPlaces = [Pier] };
        Assert.Equal(TemporalLocationOutcome.Insufficient, ContextualLocationInference.Infer(target, [reference], new()).Outcome);
        var named = target with { Context = Context("target", "Welcome to Fictional Lumen Pier", "Fictional Lumen Pier beside water") };
        var single = ContextualLocationInference.Infer(named, [reference], new());
        Assert.Equal(TemporalLocationOutcome.Suggested, single.Outcome); Assert.Equal(LocationEvidenceStrength.Limited, single.Strength);
        Assert.Equal(Pier.Id, single.Place!.Id); Assert.Contains(Pier.Name, single.References[0].Correspondence!.TextAnchors);
        var second = Input(3, true, Context("second")) with { ConfirmedPlaces = [Pier] };
        Assert.Equal(LocationEvidenceStrength.Limited, ContextualLocationInference.Infer(named, [reference, second], new()).Strength);
        Assert.Equal(LocationEvidenceStrength.Limited, ContextualLocationInference.Infer(named, [reference, second with { Context = reference.Context }], new()).Strength);
        Assert.Equal(TemporalLocationOutcome.Conflicting, ContextualLocationInference.Infer(named, [reference, second with { Observed = Input(4, true, latitude: -37.8).Observed }], new()).Outcome);
        var otherLabel = second with { ConfirmedPlaces = [Arch] };
        var contradictory = named with { Context = Context("target", Pier.Name, Arch.Name) };
        var conflict = ContextualLocationInference.Infer(contradictory, [reference, otherLabel], new());
        Assert.Equal(TemporalLocationOutcome.Conflicting, conflict.Outcome); Assert.Contains("OcrAndDescriptionNameDifferentReferencePlaces", conflict.Reasons);
        Assert.Equal(TemporalLocationOutcome.Insufficient, ContextualLocationInference.Infer(named with { Context = Context("target", Pier.Name, embeddings: false) }, [reference], new()).Outcome);
        Assert.Equal(TemporalLocationOutcome.Insufficient, ContextualLocationInference.Infer(named with { Context = Context("target", Pier.Name, space: "incompatible") }, [reference], new()).Outcome);
        var historic = reference with { ConfirmedPlaces = [Pier with { Start = new(2000, 1, 1), End = new(2000, 1, 2) }] };
        Assert.Null(ContextualLocationInference.Infer(named, [historic], new()).Place);
        var bounded = reference with { ConfirmedPlaces = [Pier with { Start = new(2026, 12, 1), End = new(2026, 12, 31) }] };
        Assert.Null(ContextualLocationInference.Infer(named with { Capture = named.Capture with { Reason = "MissingOrConflictingCaptureTime" } }, [bounded], new()).Place);
    }

    [Fact]
    public void Temporal_and_visual_evidence_combine_without_double_counting_or_hiding_conflicts()
    {
        var target = Input(1, false, Context("target"), true);
        var before = Input(2, true, Context("before"), true, 240); var after = Input(3, true, Context("after"), true, 360);
        var result = ContextualLocationInference.Infer(target, [before, after], new());
        Assert.Equal(LocationEvidenceStrength.Corroborated, result.Strength);
        Assert.All(result.References, r => Assert.NotNull(r.Correspondence));
        var distant = Input(4, true, Context("target"), latitude: -37.8);
        Assert.Equal(TemporalLocationOutcome.Conflicting, ContextualLocationInference.Infer(target, [before, after, distant], new()).Outcome);
        Assert.Equal(LocationEvidenceStrength.Corroborated, ContextualLocationInference.Infer(target with { Context = null }, [before with { Context = null }, after with { Context = null }], new()).Strength);
    }

    internal static Guid Seed(Fixture f, int count = 6)
    {
        var source = f.Service(new FakeArchive(f.Archive)).Register(f.Archive, "Context synthetic source");
        GeographicTests.Seed(f, source.Id, count);
        for (var n = 1; n <= count; n++) TemporalLocationTests.Save(f, Id(n), TemporalLocationTests.Record(Id(n), 300, n == 2, serial: "", zoned: false));
        return source.Id;
    }
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    internal static void Cache(Fixture f, Guid id, string exact, string? ocr = null, string? description = null, bool visual = true, bool embedding = true, ulong? perceptual = 0x8a17b63ce058fd29UL)
    {
        using var c = f.Connect(); using var q = c.CreateCommand();
        void Execute(string sql, params (string, object?)[] values)
        {
            q.Parameters.Clear(); q.CommandText = sql;
            q.Parameters.AddWithValue("@id", id.ToString("N")); foreach (var (key, value) in values) q.Parameters.AddWithValue("@" + key, value ?? DBNull.Value); q.ExecuteNonQuery();
        }
        if (visual) Execute("""
            INSERT INTO visual_runs(job_id,occurrence_id,revision,protocol,canonical_version,perceptual_version,status,size,finished_at,source_identity,visual_digest,perceptual,width,height,format)
            SELECT last_job,id,revision,@protocol,1,1,1,size,0,'synthetic-context',@digest,@perceptual,240,160,'JPEG' FROM occurrences WHERE id=@id
            ON CONFLICT(job_id,occurrence_id) DO UPDATE SET visual_digest=excluded.visual_digest,perceptual=excluded.perceptual;
            INSERT INTO visual_current SELECT @id,v.id FROM visual_runs v JOIN occurrences i ON i.id=v.occurrence_id WHERE i.id=@id AND v.job_id=i.last_job
            ON CONFLICT(occurrence_id) DO UPDATE SET run_id=excluded.run_id;
            """, ("protocol", f.Store.VisualPolicy.Key), ("digest", Convert.FromHexString(Hash(exact))), ("perceptual", perceptual is ulong p ? unchecked((long)p) : null));
        if (embedding) Execute("""
            INSERT INTO semantic_inputs VALUES(@space,@identity,4,@vector) ON CONFLICT DO NOTHING;
            INSERT INTO semantic_runs(job_id,occurrence_id,revision,space,input_identity,created_at) SELECT last_job,id,revision,@space,@identity,0 FROM occurrences WHERE id=@id;
            INSERT INTO semantic_current VALUES(@id,@space,last_insert_rowid()) ON CONFLICT(occurrence_id,space) DO UPDATE SET run_id=excluded.run_id;
            """, ("space", Space.Key), ("identity", Hash("embedding-" + id)), ("vector", SemanticVectors.Encode([1, 0, 0, 0])));
        if (ocr is not null) Execute("""
            INSERT INTO ocr_runs(job_id,occurrence_id,revision,profile,input_identity,result,status) SELECT last_job,id,revision,@profile,@input,@result,0 FROM occurrences WHERE id=@id;
            INSERT INTO ocr_current VALUES(@id,last_insert_rowid()) ON CONFLICT(occurrence_id) DO UPDATE SET run_id=excluded.run_id;
            """, ("profile", new OcrProfile("synthetic", "1", "none", "en", "fixture", "fixture").Key), ("input", Hash("ocr-" + id)), ("result", JsonSerializer.Serialize(new OcrResult(OcrStatus.Complete, ocr, []))));
        if (description is not null)
        {
            var fields = DescriptionContract.Schema()["properties"]!.AsObject().ToDictionary(p => p.Key, _ => (object?)null);
            fields["schemaVersion"] = 1; fields["shortDescription"] = description;
            var json = JsonSerializer.Serialize(fields); Assert.NotNull(DescriptionContract.Validate(json).Description);
            Execute("""
                INSERT INTO description_suggestions(job_id,occurrence_id,revision,input_key,provenance,status,output,suspicious,created_at)
                SELECT last_job,id,revision,@input,'synthetic-context','Success',@output,0,0 FROM occurrences WHERE id=@id;
                """, ("input", Hash("description-" + id)), ("output", json));
        }
    }
    internal static long Queue(SqliteCatalogue store, Guid source, bool recursive = false, bool force = false) => store.EnqueueProcessing(source,
        new("selected", recursive, force, new("unused", "1", "local", "unused", "unused", "", null, 0, false), new()), false, false, false, false, discover: false, temporalLocation: true);
    internal static ScanWorker Worker(Fixture f) => new(f.Store, new FakeArchive(f.Archive), f.Clock, temporal: new TemporalLocationWorker(f.Store));

    [Fact]
    public async Task Cached_workflow_scope_reuse_staleness_decisions_and_missing_embeddings()
    {
        using var f = new Fixture(); var source = Seed(f); await f.Store.RebuildGeographyAsync();
        var place = f.Store.SavePlace(new(Pier.Id, Pier.Name, null, null, [], new(-33.8731, 151.2062, 1000), null, false, 0, 0, default, default));
        f.Store.DecidePlaces(place.Id, [Id(2)], PlaceDecision.Confirmed);
        Cache(f, Id(2), "reference"); Cache(f, Id(3), "target", Pier.Name, Pier.Name);
        // A conflicting exact match is outside the nonrecursive folder scope.
        TemporalLocationTests.Save(f, Id(1), TemporalLocationTests.Record(Id(1), 300, true, zoned: false, latitude: -37.8));
        await f.Store.RebuildGeographyAsync(); Cache(f, Id(1), "target");
        var metadataBefore = JsonSerializer.Serialize(f.Store.ReadMetadata(Id(3)));
        var job = Queue(f.Store, source); await Worker(f).RunNextAsync(); Assert.Equal(JobState.Completed, f.Store.Job(job).State);
        var result = f.Store.ReadTemporalLocation(Id(3))!; Assert.Equal(TemporalLocationOutcome.Suggested, result.Result.Outcome);
        Assert.Equal(place.Id, result.Result.Place!.Id); Assert.Null(result.Result.References[0].SecondsFromTarget);
        Assert.NotNull(result.Result.References[0].Correspondence!.SemanticCosine);
        f.Store.DecideTemporalLocation(Id(3), result.EvidenceKey, PlaceDecision.Confirmed);
        job = Queue(f.Store, source); await Worker(f).RunNextAsync(); Assert.True(f.Store.Job(job).Skipped > 0);
        Assert.True(f.Store.ReadTemporalLocation(Id(3))!.DecisionCurrent);
        using (var reopened = new SqliteCatalogue(f.Catalogue, f.Clock)) Assert.Equal(PlaceDecision.Confirmed, reopened.ReadTemporalLocation(Id(3))!.Decision);
        Cache(f, Id(3), "target", Pier.Name, Arch.Name, visual: false, embedding: false);
        Assert.False(f.Store.ReadTemporalLocation(Id(3))!.Current);
        Assert.Throws<InventoryPolicyException>(() => f.Store.DecideTemporalLocation(Id(3), result.EvidenceKey, PlaceDecision.Rejected));
        job = Queue(f.Store, source, recursive: true); await Worker(f).RunNextAsync();
        var conflict = f.Store.ReadTemporalLocation(Id(3))!; Assert.Equal(TemporalLocationOutcome.Conflicting, conflict.Result.Outcome);
        Assert.Equal(PlaceDecision.Confirmed, conflict.Decision); Assert.False(conflict.DecisionCurrent);
        Assert.Equal(metadataBefore, JsonSerializer.Serialize(f.Store.ReadMetadata(Id(3))));
        using (var c = f.Connect()) using (var q = c.CreateCommand()) { q.CommandText = "DELETE FROM semantic_current WHERE occurrence_id=@id"; q.Parameters.AddWithValue("@id", Id(3).ToString("N")); q.ExecuteNonQuery(); }
        job = Queue(f.Store, source, force: true); await Worker(f).RunNextAsync();
        Assert.Equal(TemporalLocationOutcome.Insufficient, f.Store.ReadTemporalLocation(Id(3))!.Result.Outcome);
        Assert.Equal(PlaceDecision.Confirmed, f.Store.ReadTemporalLocation(Id(3))!.Decision);
    }

    [Fact]
    public async Task Context_index_performance_and_dense_candidate_limit_are_bounded()
    {
        using var f = new Fixture(); var source = Seed(f, 240);
        for (var n = 1; n <= 240; n++)
        {
            var group = (n - 1) / 12;
            TemporalLocationTests.Save(f, Id(n), TemporalLocationTests.Record(Id(n), 300, n % 12 == 2, serial: "", zoned: false));
            Cache(f, Id(n), "group-" + group, embedding: false, perceptual: null);
        }
        await f.Store.RebuildGeographyAsync(); var watch = Stopwatch.StartNew();
        var job = Queue(f.Store, source, recursive: true); await Worker(f).RunNextAsync(); watch.Stop();
        Assert.Equal(JobState.Completed, f.Store.Job(job).State); Assert.Equal(TemporalLocationOutcome.Suggested, f.Store.ReadTemporalLocation(Id(3))!.Result.Outcome);
        using var c = f.Connect(); using var q = c.CreateCommand(); q.CommandText = "EXPLAIN QUERY PLAN SELECT occurrence_id FROM contextual_keys WHERE job_id=1 AND token='fixture' LIMIT 33";
        var plan = new List<string>(); using (var r = q.ExecuteReader()) while (r.Read()) plan.Add(r.GetString(3));
        Assert.Contains(plan, p => p.Contains("SEARCH contextual_keys USING PRIMARY KEY", StringComparison.Ordinal));
        q.CommandText = "SELECT MAX(json_array_length(record_json,'$.Result.References')) FROM temporal_runs"; Assert.InRange((long)q.ExecuteScalar()!, 1, 32);
        output.WriteLine($"240 cached contextual occurrences: {watch.Elapsed.TotalMilliseconds:F0} ms; {string.Join(';', plan)}");
        File.WriteAllText(Path.Combine(Fixture.FixtureRoot, "phase5d2-performance.json"), JsonSerializer.Serialize(new { Count = 240, Milliseconds = watch.Elapsed.TotalMilliseconds, ReferenceLimit = 32, Plan = plan }));
        // Dense visual-only buckets are not truncated into a misleading agreeing result.
        for (var n = 1; n <= 40; n++) { TemporalLocationTests.Save(f, Id(n), TemporalLocationTests.Record(Id(n), 300, n != 3, zoned: false)); Cache(f, Id(n), "dense", embedding: false, perceptual: null); }
        await f.Store.RebuildGeographyAsync(); job = Queue(f.Store, source, recursive: true); await Worker(f).RunNextAsync();
        Assert.Equal(TemporalLocationOutcome.Insufficient, f.Store.ReadTemporalLocation(Id(3))!.Result.Outcome);
        Assert.Contains("CandidateLimitExceededNarrowScopeOrWindow", f.Store.ReadTemporalLocation(Id(3))!.Result.Reasons);
    }

    [Fact]
    public async Task Prepare_contextual_desktop_acceptance_workspace()
    {
        if (Environment.GetEnvironmentVariable("PHOTOARCHIVE_CONTEXT_FIXTURE") != "1") { output.WriteLine("Context desktop fixture generation is explicitly opt-in."); return; }
        using var f = new Fixture(preserve: true); var folder = Path.Combine(f.Archive, "selected"); Directory.CreateDirectory(Path.Combine(folder, "nested"));
        var names = new[] { "reference-pier-a.jpg", "reference-pier-b.jpg", "target-no-clock.jpg", "generic-scene.jpg", "target-no-embedding.jpg", "target-exact-copy.jpg", "nested/reference-distant.jpg" };
        foreach (var name in names)
        {
            var variant = name.Contains("pier-b", StringComparison.Ordinal) ? 1 : name.Contains("target", StringComparison.Ordinal) && !name.Contains("exact", StringComparison.Ordinal) ? 2 : 0;
            var image = VisualFixtures.Encode(240, 160, (x, y) => VisualFixtures.Pattern(x + variant, y), SkiaSharp.SKEncodedImageFormat.Jpeg);
            File.WriteAllBytes(Path.Combine(folder, name), image);
        }
        var files = new WindowsArchiveFileSystem(); var source = f.Service(files).Register(folder, "Fictional contextual photographs");
        f.Store.Enqueue(source.Id); var scanner = new ScanWorker(f.Store, files, f.Clock); while (await scanner.RunNextAsync()) { }
        var hashes = Directory.GetFiles(folder, "*.jpg", SearchOption.AllDirectories).ToDictionary(p => p, GeographicPackFiles.Hash);
        var inventory = f.Store.GetInventory(new InventoryFilter()).Items;
        foreach (var item in inventory)
        {
            var reference = item.FileName.StartsWith("reference", StringComparison.Ordinal);
            var record = TemporalLocationTests.Record(item.Id, 300, reference, serial: "", zoned: false, latitude: item.FileName.Contains("distant", StringComparison.Ordinal) ? -37.8 : -33.8731);
            using var c = f.Connect(); using var q = c.CreateCommand(); q.CommandText = """
                INSERT INTO metadata_runs(occurrence_id,revision,provider_key,input_key,record_json) VALUES(@id,1,'synthetic-context','synthetic-context',@json);
                INSERT INTO metadata_current(occurrence_id,revision,run_id,status,gps,detected_format,width,height,camera) VALUES(@id,1,last_insert_rowid(),1,@gps,'JPEG',240,160,'Fictional Camera');
                """; q.Parameters.AddWithValue("@id", item.Id.ToString("N")); q.Parameters.AddWithValue("@json", JsonSerializer.Serialize(record)); q.Parameters.AddWithValue("@gps", reference); q.ExecuteNonQuery();
            var generic = item.FileName == "generic-scene.jpg"; var noEmbedding = item.FileName == "target-no-embedding.jpg";
            var exact = item.FileName is "reference-pier-a.jpg" or "target-exact-copy.jpg" ? "pier-a-pixels" : item.FileName;
            Cache(f, item.Id, exact, reference || generic || noEmbedding ? null : Pier.Name, reference || generic || noEmbedding ? null : Pier.Name,
                embedding: !noEmbedding);
        }
        await f.Store.RebuildGeographyAsync();
        var pier = f.Store.SavePlace(new(Pier.Id, Pier.Name, null, null, [], new(-33.8731, 151.2062, 1000), null, false, 0, 0, default, default));
        f.Store.DecidePlaces(pier.Id, inventory.Where(i => i.FileName.StartsWith("reference-pier", StringComparison.Ordinal)).Select(i => i.Id).ToArray(), PlaceDecision.Confirmed);
        Assert.All(hashes, pair => Assert.Equal(pair.Value, GeographicPackFiles.Hash(pair.Key)));
        File.WriteAllText(Path.Combine(Fixture.FixtureRoot, "phase5d2-desktop-workspace.txt"), f.Catalogue);
        var evidence = Path.Combine(Fixture.FixtureRoot, "phase5d2-original-hashes.json"); File.WriteAllText(evidence, JsonSerializer.Serialize(hashes));
        output.WriteLine("Contextual acceptance fixture: " + f.Catalogue);
    }

    [Fact]
    public async Task Schema_thirteen_upgrade_preserves_review_and_resumes_queued_scope()
    {
        using var f = new Fixture(); var source = Seed(f); await f.Store.RebuildGeographyAsync();
        Cache(f, Id(2), "same-pixels"); Cache(f, Id(3), "same-pixels");
        Queue(f.Store, source); await Worker(f).RunNextAsync(); var prior = f.Store.ReadTemporalLocation(Id(3))!;
        f.Store.DecideTemporalLocation(Id(3), prior.EvidenceKey, PlaceDecision.Rejected);
        var pending = Queue(f.Store, source);
        f.RemoveFaceSchemaForLegacyTest();
        using (var c = f.Connect()) using (var q = c.CreateCommand())
        {
            q.CommandText = "SELECT name FROM sqlite_schema WHERE type='trigger' AND name LIKE 'temporal_context_%'";
            var triggers = new List<string>(); using (var r = q.ExecuteReader()) while (r.Read()) triggers.Add(r.GetString(0));
            foreach (var trigger in triggers) { q.CommandText = "DROP TRIGGER \"" + trigger + "\""; q.ExecuteNonQuery(); }
            var oldPolicy = Hash("temporal-observed-location-v1" + JsonSerializer.Serialize(new TemporalLocationPolicy()));
            q.CommandText = """
                DROP TABLE contextual_keys;
                UPDATE temporal_settings SET policy=@old;
                UPDATE temporal_runs SET policy=@old,evidence_key='old-evidence',record_json=json_set(record_json,'$.Algorithm','temporal-observed-location-v1','$.EvidenceKey','old-evidence');
                UPDATE temporal_decisions SET evidence_key='old-evidence';
                PRAGMA user_version=13;
                """; q.Parameters.AddWithValue("@old", oldPolicy); q.ExecuteNonQuery();
        }
        using var reopened = new SqliteCatalogue(f.Catalogue, f.Clock);
        var retained = reopened.ReadTemporalLocation(Id(3))!; Assert.False(retained.Current); Assert.Equal(PlaceDecision.Rejected, retained.Decision);
        var worker = new ScanWorker(reopened, new FakeArchive(f.Archive), f.Clock, temporal: new TemporalLocationWorker(reopened));
        Assert.True(await worker.RunNextAsync()); Assert.Equal(JobState.Completed, reopened.Job(pending).State);
        var refreshed = reopened.ReadTemporalLocation(Id(3))!; Assert.True(refreshed.Current); Assert.Equal(PlaceDecision.Rejected, refreshed.Decision); Assert.False(refreshed.DecisionCurrent);
    }
}
