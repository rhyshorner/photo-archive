using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.VisualIdentity;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace PhotoArchive.InventoryTests;

public sealed class VisualBenchmarkFactAttribute : FactAttribute
{
    public VisualBenchmarkFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("PHOTOARCHIVE_VISUAL_BENCHMARK") != "1")
        {
            Skip = "Set PHOTOARCHIVE_VISUAL_BENCHMARK=1 for the image and catalogue scale workloads.";
        }
    }
}

public sealed class VisualBenchmark(ITestOutputHelper output)
{
    [VisualBenchmarkFact]
    public async Task Run_visual_images()
    {
        using var fixture = new Fixture(preserve: true);
        using var store = new SqliteCatalogue(fixture.Catalogue, TimeProvider.System);
        var encodedBytes = 0L;
        var pathPixels = 0L;
        var formats = new Dictionary<string, int>();
        for (var key = 0; key < 300; key++)
        {
            var width = key % 20 == 0 ? 640 : 96 + key % 5 * 16;
            var height = key % 20 == 0 ? 480 : 72 + key % 3 * 12;
            SKColor Pixel(int x, int y) => VisualFixtures.Pattern(x + key * 7, y + key * 3);
            var png = VisualFixtures.Encode(width, height, Pixel);
            var extension = key % 2 == 0 ? ".bmp" : ".jpg";
            var other = key % 2 == 0 ? VisualFixtures.Bmp(width, height, Pixel)
                : VisualFixtures.Encode(width, height, Pixel, SKEncodedImageFormat.Jpeg, 82);
            Put(key, "a.png", png, width, height);
            if (key < 250)
            {
                Put(key, "b.png", png, width, height);
                Put(key, "c" + extension, other, width, height);
            }
            if (key < 200)
            {
                Put(key, "d.png", VisualFixtures.PngChunk(png, "tEXt"u8, "Title\0Synthetic variant"u8.ToArray()), width, height);
            }
            if (key % 20 == 0)
            {
                fixture.Put($"{key:D3}-a.xmp", "synthetic companion");
            }
        }
        var before = DiscoveryTests.Snapshot(fixture.Archive);
        var files = new WindowsArchiveFileSystem();
        var reads = new WindowsBinaryFiles(files);
        var service = new InventoryService(store, files, TimeProvider.System);
        ScanWorker Worker(int readers) => new(store, files, TimeProvider.System,
            binary: new BinaryWorker(store, store, files, reads),
            visual: new VisualWorker(store, store, files, reads, new SkiaImageDecoder(store.VisualPolicy), readers));
        var worker = Worker(1);
        var source = service.Register(fixture.Archive, "Visual scale fixture");
        await BinaryIdentityTests.Scan(store, worker, source.Id);
        var beforeBytes = Size(fixture);
        await BinaryIdentityTests.Hash(store, worker, source.Id);
        var afterBinaryBytes = Size(fixture);
        var initial = await Measure(store, worker, source.Id, false);
        var initialBytes = Size(fixture);
        Assert.Equal(1000, initial.Images);
        Assert.Equal(250, initial.Reused);
        Assert.Equal(1000, store.VisualCounts().Complete);
        var groups = BinaryBenchmark.MeasureQuery(() => store.VisualGroups(null, null));
        Assert.Equal(250, store.VisualCounts().Groups);
        var reference = store.GetInventory(new InventoryFilter(Visual: new VisualFilter(HasPerceptual: true))).Items.First();
        var similar = BinaryBenchmark.MeasureQuery(() => store.Similar(reference.Id, 7));
        var unchanged = await Measure(store, worker, source.Id, false);
        Assert.Equal(1000, unchanged.Reused);
        Assert.Equal(0, unchanged.Images);
        var one = await Measure(store, worker, source.Id, true);
        var two = await Measure(store, Worker(2), source.Id, true);
        Assert.Equal(pathPixels, one.Pixels);
        Assert.Equal(pathPixels, two.Pixels);
        var pause = await Interrupt(store, worker, source.Id, JobAction.Pause);
        Assert.True(store.Control(pause.Job, JobAction.Resume));
        Assert.True(await worker.RunNextAsync());
        Assert.Equal(1000, store.Job(pause.Job).Candidates);
        var cancel = await Interrupt(store, worker, source.Id, JobAction.Cancel);
        var restart = await Restart(store, source.Id);
        Assert.Equal(before, DiscoveryTests.Snapshot(fixture.Archive));
        await Record("visual-results.json", fixture, new
        {
            Files = 1000, Formats = formats, Companions = 15, EncodedBytes = encodedBytes, PixelCount = pathPixels,
            BinaryDuplicatesReused = initial.Reused, CanonicalGroups = store.VisualCounts().Groups,
            Initial = initial, Unchanged = unchanged, One = one, Two = two, Groups = groups, Similar = similar,
            Pause = pause, Cancel = cancel, Restart = restart, BeforeBytes = beforeBytes, AfterBinaryBytes = afterBinaryBytes,
            InitialBytes = initialBytes, FinalBytes = Size(fixture), Integrity = "paths, SHA-256 bytes, last-write times and attributes"
        });

        void Put(int key, string suffix, byte[] data, int width, int height)
        {
            var file = $"{key:D3}-{suffix}";
            File.WriteAllBytes(Path.Combine(fixture.Archive, file), data);
            var format = Path.GetExtension(file);
            formats[format] = formats.GetValueOrDefault(format) + 1;
            encodedBytes += data.LongLength;
            pathPixels += (long)width * height;
        }
    }

    [VisualBenchmarkFact]
    public async Task Run_view_queries_at_100000_fingerprints()
    {
        const int count = 100_000;
        using var fixture = new Fixture(preserve: true);
        var archive = new FakeArchive(fixture.Archive);
        var source = fixture.Service(archive).Register(fixture.Archive, "Synthetic indexed catalogue");
        var job = fixture.Store.EnqueueVisual(source.Id, false);
        var rng = new Random(14221);
        const ulong seed = 0x76543210fedcba98;
        var hashes = new ulong[count];
        var bytes = new byte[8];
        for (var i = 0; i < count; i++)
        {
            rng.NextBytes(bytes);
            hashes[i] = i % 512 == 0 ? seed ^ (1UL << (i % 63)) : BitConverter.ToUInt64(bytes);
        }
        hashes[0] = seed;
        using (var connection = fixture.Connect())
        using (var transaction = connection.BeginTransaction())
        {
            using var seedRows = connection.CreateCommand();
            seedRows.Transaction = transaction;
            seedRows.CommandText = """
                WITH RECURSIVE sequence(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM sequence WHERE i<100000)
                INSERT INTO occurrences(row_id,id,source_id,binding,path_key,relative_path,file_name,extension,format,
                    size,modified_ticks,attributes,first_seen,last_seen,last_job)
                SELECT i,printf('%032x',i),@source,1,printf('%d.png',i),printf('%d.png',i),printf('%d.png',i),'.png',
                    'PNG',128,0,128,0,0,@job FROM sequence;
                INSERT INTO visual_runs(id,job_id,occurrence_id,revision,protocol,canonical_version,perceptual_version,
                    status,size,finished_at,source_identity,binary_digest,visual_digest,width,height,format)
                SELECT row_id,@job,id,revision,@protocol,1,1,1,128,0,@identity,
                    CAST(printf('%032x', row_id) AS BLOB),CAST(printf('%032x', (row_id+1)/2) AS BLOB),64,64,'PNG'
                FROM occurrences;
                INSERT INTO visual_current(occurrence_id,run_id) SELECT occurrence_id,id FROM visual_runs;
                INSERT INTO binary_attempts(id,job_id,occurrence_id,revision,algorithm,version,status,size,digest,finished_at,source_identity)
                SELECT row_id,@job,id,revision,'SHA-256',1,1,128,CAST(printf('%032x', (row_id+1)/2) AS BLOB),0,@identity
                FROM occurrences;
                INSERT INTO binary_current(occurrence_id,attempt_id) SELECT occurrence_id,id FROM binary_attempts;
                UPDATE jobs SET state=4 WHERE id=@job;
                """;
            seedRows.Parameters.AddWithValue("@source", source.Id.ToString("N"));
            seedRows.Parameters.AddWithValue("@job", job);
            seedRows.Parameters.AddWithValue("@protocol", fixture.Store.VisualPolicy.Key);
            seedRows.Parameters.AddWithValue("@identity", source.Evidence.Identity);
            seedRows.ExecuteNonQuery();
            using var indexing = connection.CreateCommand();
            indexing.Transaction = transaction;
            indexing.CommandText = """
                UPDATE visual_runs SET perceptual=@hash WHERE id=@id;
                INSERT INTO visual_bands(band,value,run_id) VALUES(0,@a,@id),(1,@b,@id),(2,@c,@id),(3,@d,@id);
                """;
            var hash = indexing.Parameters.AddWithValue("@hash", 0L);
            var row = indexing.Parameters.AddWithValue("@id", 0);
            var bands = "abcd".Select(label => indexing.Parameters.AddWithValue($"@{label}", 0)).ToArray();
            indexing.Prepare();
            for (var i = 0; i < hashes.Length; i++)
            {
                hash.Value = unchecked((long)hashes[i]);
                row.Value = i + 1;
                for (var band = 0; band < bands.Length; band++)
                {
                    bands[band].Value = CanonicalPixels.Band(hashes[i], band);
                }
                indexing.ExecuteNonQuery();
            }
            transaction.Commit();
        }
        var anchor = Guid.Parse("00000000000000000000000000000001");
        var retrieved = new HashSet<Guid>();
        for (var page = 0;; page++)
        {
            var members = fixture.Store.Similar(anchor, 7, page: page);
            retrieved.UnionWith(members.Items.Select(item => item.Id));
            if (!members.HasNext) break;
        }
        var exhaustive = hashes.Select((hash, i) => (hash, i)).Where(row => row.i != 0 &&
            CanonicalPixels.Distance(seed, row.hash) <= 7).Select(row => Guid.Parse($"{row.i + 1:x32}")).ToHashSet();
        Assert.True(exhaustive.SetEquals(retrieved));
        Assert.Equal(50_000, fixture.Store.BinaryCounts().Groups);
        Assert.Equal(50_000, fixture.Store.VisualCounts().Groups);
        await Record("visual-scale.json", fixture, new
        {
            Count = count, Fingerprints = "uniform seeded values with a planted radius-one match every 512 rows",
            Retrieved = retrieved.Count, Expected = exhaustive.Count,
            Perceptual = BinaryBenchmark.MeasureQuery(() => fixture.Store.Similar(anchor, 7)),
            BinaryGroups = BinaryBenchmark.MeasureQuery(() => fixture.Store.Duplicates(new DuplicateQuery())),
            BinaryCounts = BinaryBenchmark.MeasureQuery(() => fixture.Store.BinaryCounts()),
            VisualGroups = BinaryBenchmark.MeasureQuery(() => fixture.Store.VisualGroups(null, null)),
            DatabaseBytes = Size(fixture)
        });
    }

    private sealed record Measurement(double Seconds, long Images, long Reused, long Pixels, double ImagesPerSecond,
        double MegapixelsPerSecond, long PeakWorkingSet, BinaryBenchmark.Timings Inventory);

    private static async Task<Measurement> Measure(SqliteCatalogue store, ScanWorker worker, Guid source, bool force)
    {
        var id = store.EnqueueVisual(source, force);
        var timer = Stopwatch.StartNew();
        var run = Task.Run(() => worker.RunNextAsync());
        var queries = new List<double>();
        using var process = Process.GetCurrentProcess();
        long peak = 0;
        while (!run.IsCompleted)
        {
            process.Refresh();
            peak = Math.Max(peak, process.WorkingSet64);
            var start = Stopwatch.GetTimestamp();
            store.GetInventory(new InventoryFilter());
            queries.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            await Task.Delay(40);
        }
        Assert.True(await run);
        timer.Stop();
        var job = store.Job(id);
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(0, job.Errors);
        Assert.Equal(0, job.Unsupported);
        var seconds = timer.Elapsed.TotalSeconds;
        return new Measurement(seconds, job.Candidates, job.Skipped, job.VisualPixels, job.Candidates / seconds,
            job.VisualPixels / seconds / 1_000_000, peak, BinaryBenchmark.Summarize(queries));
    }

    private sealed record ControlResult(long Job, double AckMs, double WorkerStoppedMs);

    private static async Task<ControlResult> Interrupt(SqliteCatalogue store, ScanWorker worker, Guid source, JobAction action)
    {
        var id = store.EnqueueVisual(source, true);
        var run = Task.Run(() => worker.RunNextAsync());
        await BinaryBenchmark.Wait(() => store.Job(id) is { State: JobState.Running, Candidates: >= 16 });
        var timer = Stopwatch.StartNew();
        Assert.True(store.Control(id, action));
        var ack = timer.Elapsed.TotalMilliseconds;
        await run;
        Assert.Equal(action == JobAction.Pause ? JobState.Paused : JobState.Cancelled, store.Job(id).State);
        return new ControlResult(id, ack, timer.Elapsed.TotalMilliseconds);
    }

    private static async Task<object> Restart(SqliteCatalogue store, Guid source)
    {
        var executable = Environment.GetEnvironmentVariable("PHOTOARCHIVE_VISUAL_DESKTOP");
        if (!File.Exists(executable))
        {
            return new { Exercised = false };
        }
        var id = store.EnqueueVisual(source, true);
        using (var first = BinaryBenchmark.Launch(executable!, store.WorkspacePath))
        {
            try
            {
                await BinaryBenchmark.Wait(() => store.Job(id) is { State: JobState.Running, Candidates: >= 16 }, first);
            }
            finally { await BinaryBenchmark.Stop(first); }
        }
        var persisted = store.Job(id).Candidates;
        var timer = Stopwatch.StartNew();
        using var restart = BinaryBenchmark.Launch(executable!, store.WorkspacePath);
        try
        {
            await BinaryBenchmark.Wait(() => store.Job(id).State is >= JobState.Completed, restart);
            var completed = store.Job(id);
            Assert.Equal(JobState.Completed, completed.State);
            Assert.Equal(1000, completed.Candidates);
            Assert.Contains("LeaseRecovered", await File.ReadAllTextAsync(Path.Combine(store.WorkspacePath, "operations.jsonl")));
            return new { Exercised = true, Persisted = persisted, Completed = completed.Candidates, Seconds = timer.Elapsed.TotalSeconds };
        }
        finally { await BinaryBenchmark.Stop(restart); }
    }

    private static long Size(Fixture fixture)
    {
        using var connection = fixture.Connect();
        using var query = connection.CreateCommand();
        query.CommandText = "SELECT (SELECT page_count FROM pragma_page_count)*(SELECT page_size FROM pragma_page_size)";
        return (long)query.ExecuteScalar()!;
    }

    private async Task Record(string file, Fixture fixture, object result)
    {
        var json = JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true });
        output.WriteLine(fixture.Base);
        output.WriteLine(json);
        await File.WriteAllTextAsync(Path.Combine(fixture.Base, file), json);
    }
}
