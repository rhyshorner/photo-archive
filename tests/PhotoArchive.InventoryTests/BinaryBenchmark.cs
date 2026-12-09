using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class BinaryBenchmarkFactAttribute : FactAttribute
{
    public BinaryBenchmarkFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("PHOTOARCHIVE_BINARY_BENCHMARK") != "1")
        {
            Skip = "Set PHOTOARCHIVE_BINARY_BENCHMARK=1 for the 10,000-file workload.";
        }
    }
}

public sealed class BinaryBenchmark
{
    private const int Total = 10_000;
    private const int ExpectedGroups = 800;

    [BinaryBenchmarkFact]
    public async Task Run_binary_baseline()
    {
        var root = Path.Combine(Fixture.FixtureRoot, "binary-performance", Guid.NewGuid().ToString("N"));
        string[] archives = [Path.Combine(root, "archive-one"), Path.Combine(root, "archive-two")];
        var workspace = Path.Combine(root, "catalogue");
        var manifest = new Dictionary<(int Source, string Path), FingerprintKey>();
        var keyByContent = new Dictionary<int, FingerprintKey>();
        var largerFiles = 0;
        var companions = 0;
        for (var index = 0; index < Total; index++)
        {
            var key = index < 2400 ? index / 3 : index - 1600;
            var large = key % 157 == 0;
            var data = large ? Bitmap(key) : Jpeg(key);
            var source = index % 2;
            var relative = $"album-{index / 100:D2}/image-{index:D5}.{(large ? "bmp" : "jpg")}";
            var path = ArchivePaths.Resolve(archives[source], relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, data);
            if (index % 75 == 0)
            {
                File.WriteAllText(path + ".xmp", MetadataFixtures.Xmp.Replace("Fixture title", $"Companion {index}",
                    StringComparison.Ordinal));
                companions++;
            }
            if (!keyByContent.TryGetValue(key, out var fingerprint))
            {
                fingerprint = new FingerprintKey(Convert.ToHexStringLower(SHA256.HashData(data)), data.LongLength);
                keyByContent.Add(key, fingerprint);
            }
            manifest.Add((source, relative), fingerprint);
            if (large) largerFiles++;
        }
        var totalBytes = manifest.Values.Sum(item => item.Size);
        var expectedRedundantBytes = manifest.Values.GroupBy(item => item)
            .Sum(group => (decimal)(group.LongCount() - 1) * group.Key.Size);
        var originalManifest = Snapshot(archives);
        var windows = new WindowsArchiveFileSystem();
        using var store = new SqliteCatalogue(workspace, TimeProvider.System);
        var service = new InventoryService(store, windows, TimeProvider.System);
        var sources = archives.Select((path, index) => service.Register(path, $"Synthetic {index + 1}")).ToArray();
        var sequential = Worker(store, windows, 1);
        foreach (var source in sources) await BinaryIdentityTests.Scan(store, sequential, source.Id);
        var baselineBytes = LogicalSize(store.DatabasePath);
        var initial = await Measure(store, sequential, sources, force: false);
        Assert.Equal(Total, initial.Hashed);
        Assert.Equal(totalBytes, initial.Bytes);
        var initialCatalogueBytes = LogicalSize(store.DatabasePath);
        VerifyManifest(store, sources, manifest);
        var overview = store.BinaryCounts();
        Assert.Equal((8400L, 800L, 2400L, 1600L, expectedRedundantBytes),
            (overview.UniqueIdentities, overview.Groups, overview.GroupMembers, overview.Redundant, overview.LogicalRedundantBytes));
        var groupMs = MeasureQuery(() => store.Duplicates(new DuplicateQuery()));
        var statsMs = MeasureQuery(() => store.BinaryCounts());
        var unchanged = await Measure(store, sequential, sources, force: false);
        Assert.Equal((0L, 10_000L), (unchanged.Hashed, unchanged.Reused));
        var warmOne = await Measure(store, sequential, sources, force: true);
        var warmTwo = await Measure(store, Worker(store, windows, 2), sources, force: true);
        Assert.Equal(totalBytes, warmOne.Bytes);
        Assert.Equal(totalBytes, warmTwo.Bytes);
        Assert.Equal(originalManifest, Snapshot(archives));

        File.WriteAllText(ArchivePaths.Resolve(archives[0], "album-00/image-00000.bmp.xmp"), "changed fixture companion");
        var companionOnly = await Measure(store, sequential, [sources[0]], force: false);
        Assert.Equal((0L, 5000L), (companionOnly.Hashed, companionOnly.Reused));
        File.WriteAllBytes(ArchivePaths.Resolve(archives[1], "album-99/image-09999.jpg"), Jpeg(Total + 7));
        await BinaryIdentityTests.Scan(store, sequential, sources[1].Id);
        var changed = await Measure(store, sequential, [sources[1]], force: false);
        Assert.Equal((1L, 4999L), (changed.Hashed, changed.Reused));

        var modifiedManifest = Snapshot(archives);
        var pause = await Control(store, sequential, sources[0].Id, JobAction.Pause);
        Assert.True(store.Control(pause.Job, JobAction.Resume));
        await sequential.RunNextAsync();
        Assert.Equal(5000, store.Job(pause.Job).Candidates);
        var cancel = await Control(store, sequential, sources[0].Id, JobAction.Cancel);
        var restarted = await Restart(store, sources[0].Id);
        Assert.Equal(modifiedManifest, Snapshot(archives));
        var results = new
        {
            Root = root, Files = Total, TotalBytes = totalBytes, LargerFiles = largerFiles, Companions = companions,
            ExpectedGroups, ExpectedRedundantBytes = expectedRedundantBytes, Initial = initial, Unchanged = unchanged,
            WarmOne = warmOne, WarmTwo = warmTwo, ChangedImage = changed, CompanionOnly = companionOnly,
            DuplicateGroupQuery = groupMs, StatisticsQuery = statsMs, Pause = pause, Cancel = cancel, Restart = restarted,
            BaselineLogicalBytes = baselineBytes, InitialCatalogueLogicalBytes = initialCatalogueBytes,
            FinalCatalogueLogicalBytes = LogicalSize(store.DatabasePath), Integrity = "Fixture paths, bytes and attributes unchanged by jobs"
        };
        await File.WriteAllTextAsync(Path.Combine(root, "results.json"),
            JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static ScanWorker Worker(SqliteCatalogue store, WindowsArchiveFileSystem windows, int concurrency) =>
        new(store, windows, TimeProvider.System,
            binary: new BinaryWorker(store, store, windows, new WindowsBinaryFiles(windows), concurrency));

    private static byte[] Jpeg(int key)
    {
        var note = System.Text.Encoding.ASCII.GetBytes($"Synthetic comment {key:D5}" + new string(' ', key % 19));
        var size = note.Length + 2;
        return [.. MetadataFixtures.PlainJpeg[..2], 0xff, 0xfe, (byte)(size >> 8), (byte)size, .. note, .. MetadataFixtures.PlainJpeg[2..]];
    }

    private static byte[] Bitmap(int key)
    {
        const int width = 512;
        var height = 384 + key % 64;
        var pixels = new byte[54 + width * height * 3];
        "BM"u8.CopyTo(pixels);
        BinaryPrimitives.WriteInt32LittleEndian(pixels.AsSpan(2), pixels.Length);
        BinaryPrimitives.WriteInt32LittleEndian(pixels.AsSpan(10), 54);
        BinaryPrimitives.WriteInt32LittleEndian(pixels.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(pixels.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(pixels.AsSpan(22), height);
        BinaryPrimitives.WriteInt16LittleEndian(pixels.AsSpan(26), 1);
        BinaryPrimitives.WriteInt16LittleEndian(pixels.AsSpan(28), 24);
        BinaryPrimitives.WriteInt32LittleEndian(pixels.AsSpan(54), key);
        return pixels;
    }

    private static string[] Snapshot(string[] archives) =>
        archives.SelectMany((path, index) => DiscoveryTests.Snapshot(path).Select(row => $"{index}:{row}")).ToArray();

    private static SqliteConnection Open(string file)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    private static long LogicalSize(string file)
    {
        using var connection = Open(file);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT page_count * page_size FROM pragma_page_count(), pragma_page_size()";
        return (long)command.ExecuteScalar()!;
    }

    private static void VerifyManifest(SqliteCatalogue store, StorageSource[] sources,
        Dictionary<(int Source, string Path), FingerprintKey> expected)
    {
        using var connection = Open(store.DatabasePath);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT source_id,relative_path,digest,size FROM binary_members WHERE availability=0";
        var indices = sources.Select((item, i) => (item.Id, i)).ToDictionary(item => item.Id, item => item.i);
        using var reader = command.ExecuteReader();
        var count = 0;
        while (reader.Read())
        {
            var source = indices[Guid.Parse(reader.GetString(0))];
            var found = new FingerprintKey(Convert.ToHexStringLower((byte[])reader[2]), reader.GetInt64(3));
            Assert.Equal(expected[(source, reader.GetString(1))], found);
            count++;
        }
        Assert.Equal(expected.Count, count);
    }

    internal sealed record Timings(double P50Ms, double P95Ms, int Samples);
    private sealed record Measurement(double Seconds, long Hashed, long Reused, long Bytes, double FilesPerSecond,
        double MiBPerSecond, long PeakWorkingSetBytes, Timings ConcurrentInventoryQuery);

    internal static Timings MeasureQuery(Action query)
    {
        var samples = new List<double>();
        for (var index = 0; index < 15; index++)
        {
            var start = Stopwatch.GetTimestamp();
            query();
            samples.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        return Summarize(samples);
    }

    internal static Timings Summarize(List<double> values)
    {
        values.Sort();
        return values.Count == 0 ? new Timings(0, 0, 0) :
            new Timings(values[(values.Count - 1) / 2], values[(int)Math.Ceiling(values.Count * .95) - 1], values.Count);
    }

    private static async Task<Measurement> Measure(SqliteCatalogue store, ScanWorker worker, StorageSource[] sources, bool force)
    {
        var jobs = sources.Select(source => store.EnqueueBinary(source.Id, force)).ToArray();
        var timer = Stopwatch.StartNew();
        var work = Task.Run(async () =>
        {
            foreach (var _ in jobs) Assert.True(await worker.RunNextAsync());
        });
        using var current = Process.GetCurrentProcess();
        var queries = new List<double>();
        long peak = 0;
        while (!work.IsCompleted)
        {
            current.Refresh();
            peak = Math.Max(peak, current.WorkingSet64);
            var start = Stopwatch.GetTimestamp();
            store.GetInventory(new InventoryFilter());
            queries.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            await Task.Delay(40);
        }
        await work;
        timer.Stop();
        var completed = jobs.Select(store.Job).ToArray();
        Assert.All(completed, item =>
        {
            Assert.True(item.State == JobState.Completed, $"{item.State}: {item.LastError}");
            Assert.Equal(0, item.Errors);
        });
        var hashed = completed.Sum(item => item.Candidates);
        var bytes = completed.Sum(item => item.BytesProcessed);
        return new Measurement(timer.Elapsed.TotalSeconds, hashed, completed.Sum(item => item.Skipped), bytes,
            hashed / timer.Elapsed.TotalSeconds, bytes / timer.Elapsed.TotalSeconds / (1024 * 1024), peak, Summarize(queries));
    }

    private sealed record Interruption(long Job, double AckMs, double WorkerStoppedMs);
    private static async Task<Interruption> Control(SqliteCatalogue store, ScanWorker worker, Guid source, JobAction action)
    {
        var job = store.EnqueueBinary(source, true);
        var run = Task.Run(() => worker.RunNextAsync());
        await Wait(() => store.Job(job) is { State: JobState.Running, Candidates: >= 16 });
        var watch = Stopwatch.StartNew();
        Assert.True(store.Control(job, action));
        var ack = watch.Elapsed.TotalMilliseconds;
        await run;
        Assert.Equal(action == JobAction.Pause ? JobState.Paused : JobState.Cancelled, store.Job(job).State);
        return new Interruption(job, ack, watch.Elapsed.TotalMilliseconds);
    }

    private static async Task<object> Restart(SqliteCatalogue store, Guid source)
    {
        var executable = Environment.GetEnvironmentVariable("PHOTOARCHIVE_BINARY_DESKTOP");
        if (!File.Exists(executable))
        {
            return new { Exercised = false };
        }
        var id = store.EnqueueBinary(source, true);
        using (var child = Launch(executable!, store.WorkspacePath))
        {
            try
            {
                await Wait(() => store.Job(id) is { State: JobState.Running, Candidates: >= 16 }, child);
            }
            finally { await Stop(child); }
        }
        var checkpoint = store.Job(id);
        var started = Stopwatch.StartNew();
        using var restart = Launch(executable!, store.WorkspacePath);
        try
        {
            await Wait(() => store.Job(id).State is >= JobState.Completed, restart);
            var completed = store.Job(id);
            Assert.Equal(JobState.Completed, completed.State);
            Assert.Equal(5000, completed.Candidates);
            Assert.Contains("LeaseRecovered", await File.ReadAllTextAsync(Path.Combine(store.WorkspacePath, "operations.jsonl")));
            return new { Exercised = true, Persisted = checkpoint.Candidates, Recovered = completed.Candidates,
                Seconds = started.Elapsed.TotalSeconds };
        }
        finally { await Stop(restart); }
    }

    internal static Process Launch(string path, string workspace)
    {
        var start = new ProcessStartInfo(path)
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
        };
        start.ArgumentList.Add("--workspace");
        start.ArgumentList.Add(workspace);
        return Process.Start(start)!;
    }

    internal static async Task Stop(Process child)
    {
        if (!child.HasExited)
        {
            child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync();
        }
    }

    internal static async Task Wait(Func<bool> ready, Process? child = null)
    {
        var timeout = Stopwatch.StartNew();
        while (!ready())
        {
            Assert.False(child?.HasExited ?? false);
            Assert.True(timeout.Elapsed < TimeSpan.FromMinutes(4));
            await Task.Delay(20);
        }
    }
}
