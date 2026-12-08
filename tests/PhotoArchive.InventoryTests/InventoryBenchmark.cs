using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;
using Xunit;
using Xunit.Abstractions;

namespace PhotoArchive.InventoryTests;

public sealed class BenchmarkFactAttribute : FactAttribute
{
    public BenchmarkFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("PHOTOARCHIVE_BENCHMARK") != "1")
        {
            Skip = "Set PHOTOARCHIVE_BENCHMARK=1 to run the opt-in 100,000-file workload.";
        }
    }
}

public sealed class InventoryBenchmark(ITestOutputHelper output)
{
    private const int Files = 100_000;
    private const int CandidateCount = 80_000;

    [BenchmarkFact]
    public async Task Run_windows_inventory_baseline()
    {
        var testRoot = Path.Combine(Fixture.FixtureRoot, "performance", Guid.NewGuid().ToString("N"));
        var archive = Path.Combine(testRoot, "archive");
        var workspace = Path.Combine(testRoot, "catalogue");
        var bytes = "PhotoArchive synthetic fixture"u8.ToArray();
        var expected = new HashSet<string>(StringComparer.Ordinal);
        for (var group = 0; group < 20; group++)
        {
            for (var album = 0; album < 10; album++)
            {
                var directory = $"group-{group:D2}/album-{album:D2}";
                Directory.CreateDirectory(ArchivePaths.Resolve(archive, directory));
                string[] extensions = [".jpg", ".PNG", ".heic", ".nef", ".txt"];
                for (var file = 0; file < 500; file++)
                {
                    var relative = $"{directory}/frame-{file:D3}{extensions[file % extensions.Length]}";
                    await File.WriteAllBytesAsync(ArchivePaths.Resolve(archive, relative), bytes);
                    if (file % extensions.Length != 4)
                    {
                        expected.Add(relative);
                    }
                }
            }
        }

        Assert.Equal(CandidateCount, expected.Count);
        var before = DiscoveryTests.Snapshot(archive);
        Assert.Equal(Files + 220, before.Length);
        using var store = new SqliteCatalogue(workspace, TimeProvider.System);
        var files = new WindowsArchiveFileSystem();
        var service = new InventoryService(store, files, TimeProvider.System);
        var worker = new ScanWorker(store, files, TimeProvider.System);
        var source = service.Register(archive, "Synthetic 100k");

        var initial = await Measure(store, worker, source.Id);
        var incremental = await Measure(store, worker, source.Id);
        var pause = await Interrupt(store, worker, source.Id, JobAction.Pause);
        Assert.True(store.Control(pause.Job, JobAction.Resume));
        await worker.RunNextAsync();
        Assert.Equal(CandidateCount, store.Job(pause.Job).Candidates);
        var cancel = await Interrupt(store, worker, source.Id, JobAction.Cancel);
        var restart = await RestartDesktop(store, source.Id);

        string? cursor = null;
        do
        {
            var page = store.GetInventory(new InventoryFilter(source.Id), cursor, 500);
            foreach (var item in page.Items)
            {
                Assert.True(expected.Remove(item.RelativePath), item.RelativePath);
                Assert.Equal(FileAvailability.Present, item.Availability);
                Assert.Equal(1, item.Revision);
            }
            cursor = page.NextCursor;
        } while (cursor is not null);
        Assert.Empty(expected);
        Assert.Equal(before, DiscoveryTests.Snapshot(archive));
        var results = new
        {
            TestRoot = testRoot, Files, DirectoryEntries = 220, PayloadBytes = bytes.Length, CandidateCount,
            Initial = initial, Incremental = incremental, Pause = pause, Cancel = cancel, Restart = restart,
            DatabaseBytes = new FileInfo(store.DatabasePath).Length, WalBytes = Size(store.DatabasePath + "-wal"),
            ManifestVerification = "80,000 unique matches; all fixture paths, bytes, last-write times and attributes unchanged"
        };
        var json = JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(Path.Combine(testRoot, "results.json"), json);
        output.WriteLine(json);
    }

    private static async Task<object> Measure(SqliteCatalogue store, ScanWorker worker, Guid source)
    {
        var durations = new ConcurrentBag<double>();
        var entries = new ConcurrentBag<int>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meter) =>
        {
            if (instrument.Meter.Name == "PhotoArchive.Inventory")
            {
                meter.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<double>((_, value, _, _) => durations.Add(value));
        listener.SetMeasurementEventCallback<int>((_, value, _, _) => entries.Add(value));
        listener.Start();
        using var process = Process.GetCurrentProcess();
        var jobId = store.Enqueue(source);
        var query = new List<double>();
        long peakMemory = 0;
        long peakWal = 0;
        var timer = Stopwatch.StartNew();
        var scan = Task.Run(() => worker.RunNextAsync());
        do
        {
            process.Refresh();
            peakMemory = Math.Max(peakMemory, process.WorkingSet64);
            peakWal = Math.Max(peakWal, Size(store.DatabasePath + "-wal"));
            var started = Stopwatch.GetTimestamp();
            store.GetInventory(new InventoryFilter(source), size: 100);
            query.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            await Task.Delay(40);
        } while (!scan.IsCompleted);
        Assert.True(await scan);
        timer.Stop();
        var job = store.Job(jobId);
        Assert.Equal(JobState.Completed, job.State);
        Assert.False(job.Partial, job.LastError);
        Assert.Equal(CandidateCount, job.Candidates);
        Assert.Equal(Files - CandidateCount, job.Skipped);
        Assert.Equal(221, job.Directories);
        Assert.NotEmpty(durations);
        Assert.InRange(entries.Max(), 1, ScanWorker.BatchSize);
        return new
        {
            Seconds = timer.Elapsed.TotalSeconds,
            EntriesPerSecond = (Files + 220) / timer.Elapsed.TotalSeconds,
            CandidatesPerSecond = CandidateCount / timer.Elapsed.TotalSeconds,
            PeakWorkingSetBytes = peakMemory, PeakWalBytes = peakWal, QuerySamples = query.Count,
            QueryP50Ms = Percentile(query, .5), QueryP95Ms = Percentile(query, .95), QueryMaxMs = query.Max(),
            Checkpoints = durations.Count, MaxBatchEntries = entries.Max(), BatchP50Ms = Percentile(durations, .5),
            BatchP95Ms = Percentile(durations, .95), BatchMaxMs = durations.Max()
        };
    }

    private sealed record Interruption(long Job, double AcknowledgedMs, double WorkerStoppedMs);

    private static async Task<Interruption> Interrupt(
        SqliteCatalogue store, ScanWorker worker, Guid source, JobAction action)
    {
        var job = store.Enqueue(source);
        var scan = Task.Run(() => worker.RunNextAsync());
        await WaitFor(() => store.Job(job) is { State: JobState.Running, Candidates: >= 128 });
        var timer = Stopwatch.StartNew();
        Assert.True(store.Control(job, action));
        var acknowledged = timer.Elapsed.TotalMilliseconds;
        await scan;
        timer.Stop();
        Assert.Equal(action == JobAction.Pause ? JobState.Paused : JobState.Cancelled, store.Job(job).State);
        return new Interruption(job, acknowledged, timer.Elapsed.TotalMilliseconds);
    }

    private static async Task<object> RestartDesktop(SqliteCatalogue store, Guid source)
    {
        var executable = Environment.GetEnvironmentVariable("PHOTOARCHIVE_BENCHMARK_DESKTOP");
        if (string.IsNullOrEmpty(executable))
        {
            return new { Exercised = false, Reason = "Set PHOTOARCHIVE_BENCHMARK_DESKTOP to a built Desktop executable." };
        }

        var job = store.Enqueue(source);
        using (var interrupted = Launch(executable, store.WorkspacePath))
        {
            try
            {
                await WaitFor(() => store.Job(job) is { State: JobState.Running, Candidates: >= 128 }, interrupted);
                interrupted.Kill();
                await interrupted.WaitForExitAsync();
            }
            finally
            {
                await Stop(interrupted);
            }
        }
        var checkpoint = store.Job(job);
        Assert.Equal(JobState.Running, checkpoint.State);
        var restartedAt = Stopwatch.StartNew();
        using var restarted = Launch(executable, store.WorkspacePath);
        try
        {
            await WaitFor(() => store.Job(job).State is >= JobState.Completed, restarted);
            var completed = store.Job(job);
            Assert.Equal(JobState.Completed, completed.State);
            Assert.False(completed.Partial);
            Assert.Equal(CandidateCount, completed.Candidates);
            var log = await File.ReadAllTextAsync(Path.Combine(store.WorkspacePath, "operations.jsonl"));
            Assert.Contains("LeaseRecovered", log, StringComparison.Ordinal);
            return new { Exercised = true, Seconds = restartedAt.Elapsed.TotalSeconds, checkpoint.Candidates,
                RecoveredCandidates = completed.Candidates, completed.Directories };
        }
        finally
        {
            await Stop(restarted);
        }
    }

    private static async Task WaitFor(Func<bool> ready, Process? process = null)
    {
        var start = Stopwatch.StartNew();
        while (!ready())
        {
            Assert.False(process?.HasExited ?? false, "The desktop process exited before the scan reached the expected state.");
            Assert.True(start.Elapsed < TimeSpan.FromMinutes(4), "The scan did not reach the expected state in time.");
            await Task.Delay(20);
        }
    }

    private static Process Launch(string executable, string workspace)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
        };
        start.ArgumentList.Add("--workspace");
        start.ArgumentList.Add(workspace);
        return Process.Start(start) ?? throw new InvalidOperationException("Could not start the benchmark desktop process.");
    }

    private static async Task Stop(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill();
            await process.WaitForExitAsync();
        }
    }

    private static long Size(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (FileNotFoundException)
        {
            // SQLite can remove the WAL between samples.
            return 0;
        }
    }

    private static double Percentile(IEnumerable<double> values, double percentile)
    {
        var ordered = values.Order().ToArray();
        return ordered[(int)Math.Ceiling(percentile * ordered.Length) - 1];
    }
}
