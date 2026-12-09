using System.Diagnostics;
using System.Text.Json;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Semantics;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using Xunit;
using Xunit.Abstractions;

namespace PhotoArchive.InventoryTests;

public sealed class SemanticQualificationTests(ITestOutputHelper output)
{
    [ClipModelFact]
    public async Task Real_retrieval_and_scoped_workflow()
    {
        using var provider = new ClipSemanticProvider(ClipSemanticProvider.ConfiguredFolder!);
        using var fixture = new Fixture(preserve: true);
        Directory.CreateDirectory(Path.Combine(fixture.Archive, "selected/nested"));
        foreach (var id in new[] { "cat", "road-car", "mountains", "food-plate" })
        {
            using var stream = PhotoArchive.AiEvaluation.Fixtures.Create(PhotoArchive.AiEvaluation.Fixtures.All.Single(f => f.Id == id));
            File.WriteAllBytes(Path.Combine(fixture.Archive, $"selected/{id}.png"), stream.ToArray());
        }
        File.Copy(Path.Combine(fixture.Archive, "selected/cat.png"), Path.Combine(fixture.Archive, "selected/cat-copy.png"));
        File.Copy(Path.Combine(fixture.Archive, "selected/cat.png"), Path.Combine(fixture.Archive, "selected/nested/hidden.png"));
        File.WriteAllText(Path.Combine(fixture.Archive, "selected/cat.png.xmp"), "synthetic companion");
        var before = DiscoveryTests.Snapshot(fixture.Archive);
        var archives = new WindowsArchiveFileSystem();
        var source = fixture.Service(archives).Register(fixture.Archive, "Semantic synthetic");
        var unused = new LocalModel("unused", "1", "ollama", "unused", "unused:unused", new string('0',64), null, 0, true);
        var scope = new DescriptionScope("selected", false, false, unused, new());
        var job = fixture.Store.EnqueueProcessing(source.Id, scope, false, false, false, false,
            embeddings: true, semanticSpace: provider.Space);
        var worker = new ScanWorker(fixture.Store, archives, fixture.Clock,
            semantic: new SemanticWorker(fixture.Store, archives, new WindowsBinaryFiles(archives), provider));
        Assert.True(await worker.RunNextAsync());
        using var reopened = new SqliteCatalogue(fixture.Catalogue, fixture.Clock);
        var semanticJob = reopened.ProcessingJobs(job).Last();
        Assert.True(reopened.Control(semanticJob.Id, JobAction.Pause));
        Assert.False(await worker.RunNextAsync());
        reopened.Control(semanticJob.Id, JobAction.Resume);
        var started = Stopwatch.GetTimestamp();
        using var process = Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime;
        Assert.True(await worker.RunNextAsync());
        var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var stages = fixture.Store.ProcessingJobs(job);
        Assert.All(stages, stage => Assert.Equal(JobState.Completed, stage.State));
        Assert.Equal(4, stages.Last().Candidates);
        Assert.Equal(1, stages.Last().Skipped);
        var labels = new[] { ("a cartoon cat", "cat.png"), ("a red car on a road", "road-car.png"),
            ("mountains and a lake", "mountains.png"), ("a pizza on a plate", "food-plate.png") };
        var retrieval = new List<object>();
        foreach (var (query, expected) in labels)
        {
            var text = await provider.TextAsync(query, default);
            var matches = fixture.Store.SearchSemantic(provider.Space, text, source.Id, "selected", 5);
            retrieval.Add(new { query, expected, matches });
            output.WriteLine($"{query}: {string.Join(", ", matches.Select(m => $"{m.Name}={m.Score:F3}"))}");
            if (expected == "cat.png")
                Assert.Contains(matches[0].Name, new[] { "cat.png", "cat-copy.png" });
            else
                Assert.Equal(expected, matches[0].Name);
        }
        var cat = fixture.Store.GetInventory(new InventoryFilter()).Items.Single(i => i.FileName == "cat.png");
        var imageVector = fixture.Store.SemanticForOccurrence(cat.Id, provider.Space)!;
        Assert.Equal("cat-copy.png", fixture.Store.SearchSemantic(provider.Space, imageVector, exclude: cat.Id)[0].Name);
        Assert.Empty(fixture.Store.SearchSemantic(provider.Space, imageVector, folder: "selected/nested"));
        Assert.Equal(before, DiscoveryTests.Snapshot(fixture.Archive));
        job = fixture.Store.EnqueueProcessing(source.Id, scope, false, false, false, false, discover: false,
            embeddings: true, semanticSpace: provider.Space);
        await worker.RunNextAsync();
        Assert.Equal(5, fixture.Store.Job(job).Skipped);
        job = fixture.Store.EnqueueProcessing(source.Id, scope with { Recursive = true }, false, false, false, false,
            embeddings: true, semanticSpace: provider.Space);
        while (await worker.RunNextAsync()) { }
        Assert.NotNull(fixture.Store.SemanticForOccurrence(
            fixture.Store.GetInventory(new InventoryFilter()).Items.Single(i => i.FileName == "hidden.png").Id, provider.Space));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.TextAsync("cat", cancellation.Token));
        var report = JsonSerializer.Serialize(new { provider.Space, elapsed, CpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds,
            process.PeakWorkingSet64, retrieval }, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(fixture.Base, "semantic-qualification.json"), report);
        output.WriteLine($"Generation for 4 distinct + 1 reused images: {elapsed:F1} ms. Report {fixture.Base}");
    }

    [SemanticScaleFact]
    public async Task Search_100000_synthetic_embeddings()
    {
        using var fixture = new Fixture(preserve: true);
        fixture.Put("anchor.jpg");
        var archives = new WindowsArchiveFileSystem();
        var source = fixture.Service(archives).Register(fixture.Archive, "Synthetic vector scale");
        fixture.Store.Enqueue(source.Id);
        await fixture.Worker(archives).RunNextAsync();
        var space = new EmbeddingSpace("synthetic-random", "1", "none", "synthetic", 512);
        const int count = 100_000;
        using (var connection = fixture.Connect())
        using (var transaction = connection.BeginTransaction())
        using (var seed = connection.CreateCommand())
        {
            seed.Transaction = transaction;
            seed.CommandText = """
                INSERT INTO occurrences(id,source_id,binding,path_key,relative_path,file_name,extension,format,
                    size,modified_ticks,attributes,first_seen,last_seen,revision,last_job)
                VALUES(@id,@source,1,@id,@id,@id,'.jpg','JPEG',1,0,0,0,0,1,@job);
                INSERT INTO semantic_inputs VALUES(@space,@id,512,@vector);
                INSERT INTO semantic_runs(job_id,occurrence_id,revision,space,input_identity,created_at)
                VALUES(@job,@id,1,@space,@id,0);
                INSERT INTO semantic_current VALUES(@id,@space,last_insert_rowid());
                """;
            seed.Parameters.AddWithValue("@id", "");
            seed.Parameters.AddWithValue("@source", source.Id.ToString("N"));
            seed.Parameters.AddWithValue("@job", fixture.Store.Jobs().First().Id);
            seed.Parameters.AddWithValue("@space", space.Key);
            seed.Parameters.AddWithValue("@vector", Array.Empty<byte>());
            var random = new Random(19);
            for (var index = 0; index < count; index++)
            {
                seed.Parameters["@id"].Value = Guid.NewGuid().ToString("N");
                var vector = Enumerable.Range(0, 512).Select(_ => random.NextSingle() * 2 - 1).ToArray();
                seed.Parameters["@vector"].Value = SemanticVectors.Encode(SemanticVectors.Normalise(vector, 512));
                seed.ExecuteNonQuery();
            }
            transaction.Commit();
        }
        var times = new List<double>();
        var query = Enumerable.Repeat(1f, 512).ToArray();
        for (var trial = 0; trial < 5; trial++)
        {
            var started = Stopwatch.GetTimestamp();
            Assert.Equal(30, fixture.Store.SearchSemantic(space, query).Count);
            times.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        using var measured = fixture.Connect();
        using var size = measured.CreateCommand();
        size.CommandText = "SELECT (SELECT page_count FROM pragma_page_count())*(SELECT page_size FROM pragma_page_size())";
        var storage = (long)size.ExecuteScalar()!;
        var report = JsonSerializer.Serialize(new { count, Dimensions = 512, SearchMs = times, StorageBytes = storage });
        File.WriteAllText(Path.Combine(fixture.Base, "semantic-scale.json"), report);
        output.WriteLine(report);
        output.WriteLine(fixture.Base);
    }
}

internal sealed class SemanticScaleFactAttribute : FactAttribute
{
    public SemanticScaleFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("PHOTOARCHIVE_SEMANTIC_SCALE") != "1")
            Skip = "Opt-in 100,000-vector retrieval measurement.";
    }
}
