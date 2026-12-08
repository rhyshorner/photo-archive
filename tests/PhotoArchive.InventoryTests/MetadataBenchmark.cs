using System.Diagnostics;
using System.Text.Json;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.Metadata;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class MetadataBenchmarkFactAttribute : FactAttribute
{
    public MetadataBenchmarkFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("PHOTOARCHIVE_METADATA_BENCHMARK") != "1" ||
            !File.Exists(Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL")))
        {
            Skip = "Set PHOTOARCHIVE_METADATA_BENCHMARK=1 and configure ExifTool to run the 1,000-image workload.";
        }
    }
}

public sealed class MetadataBenchmark
{
    [MetadataBenchmarkFact]
    public async Task Run_metadata_baseline()
    {
        var executable = Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL")!;
        var root = Path.Combine(Fixture.FixtureRoot, "metadata-performance", Guid.NewGuid().ToString("N"));
        var archive = Path.Combine(root, "archive");
        var workspace = Path.Combine(root, "catalogue");
        var manifest = new Dictionary<string, string?>(StringComparer.Ordinal);
        var rich = MetadataFixtures.RichJpeg();
        var tiff = MetadataFixtures.Tiff(offset: false);
        var png = MetadataFixtures.Png();
        var bmp = MetadataFixtures.Bmp();
        var gif = MetadataFixtures.Gif();
        for (var index = 0; index < 1000; index++)
        {
            var group = $"album-{index / 40:D2}";
            Directory.CreateDirectory(Path.Combine(archive, group));
            var variant = index % 10;
            var (extension, format, bytes) = variant switch
            {
                0 or 1 or 2 => ("jpg", "JPEG", rich),
                3 => ("jpg", "JPEG", MetadataFixtures.PlainJpeg),
                4 => ("tif", "TIFF", tiff), 5 => ("png", "PNG", png),
                6 => ("bmp", "BMP", bmp), 7 => ("gif", "GIF", gif),
                8 => ("jpg", "TXT", "broken image"u8.ToArray()),
                _ => ("jpg", "PNG", png)
            };
            var relative = $"{group}/fixture-{index:D4}.{extension}";
            var file = ArchivePaths.Resolve(archive, relative);
            await File.WriteAllBytesAsync(file, bytes);
            manifest.Add(relative, format);
            if (variant is 0 or 1)
            {
                var companion = variant == 0 ? MetadataFixtures.Xmp
                    : MetadataFixtures.Xmp.Replace("Embedded description", "Sidecar conflict", StringComparison.Ordinal);
                await File.WriteAllTextAsync(file + ".xmp", index == 1 ? "<malformed" : companion);
            }
        }
        var snapshot = DiscoveryTests.Snapshot(archive);
        var paths = manifest.Keys.Take(30).Where((_, index) => index % 10 != 8)
            .Select(relative => ArchivePaths.Resolve(archive, relative)).ToArray();
        var strategy = await Compare(executable, paths);
        using var store = new SqliteCatalogue(workspace, TimeProvider.System);
        var files = new WindowsArchiveFileSystem();
        var source = new InventoryService(store, files, TimeProvider.System).Register(archive, "Metadata benchmark");
        store.Enqueue(source.Id);
        await new ScanWorker(store, files, TimeProvider.System).RunNextAsync();
        var beforeBytes = new FileInfo(store.DatabasePath).Length;
        using var provider = new ExifToolProvider(executable);
        var extraction = new MetadataWorker(store, store, files, new WindowsMetadataFiles(files), provider, TimeProvider.System);
        var worker = new ScanWorker(store, files, TimeProvider.System, metadata: extraction);
        var initial = await Measure(store, worker, provider, source.Id);
        var incremental = await Measure(store, worker, provider, source.Id);
        Assert.Equal(1000, initial.Processed);
        Assert.Equal(900, incremental.Unchanged);
        Assert.Equal(snapshot, DiscoveryTests.Snapshot(archive));
        var matched = PageAll(store, source.Id).ToDictionary(row => row.RelativePath);
        Assert.Equal(1000, matched.Count);
        foreach (var (relative, expected) in manifest)
        {
            Assert.Equal(expected, matched[relative].Metadata?.Format);
            if (expected == "TXT") Assert.Equal(MetadataStatus.Failed, matched[relative].MetadataState);
        }

        var richRecord = store.ReadMetadata(matched["album-00/fixture-0000.jpg"].Id)!;
        await File.WriteAllTextAsync(Path.Combine(root, "record.json"), JsonSerializer.Serialize(richRecord));
        var sidecar = ArchivePaths.Resolve(archive, "album-00/fixture-0000.jpg.xmp");
        await File.WriteAllTextAsync(sidecar, MetadataFixtures.Xmp.Replace("Fixture title", "Updated sidecar title", StringComparison.Ordinal));
        var sidecarRun = await Measure(store, worker, provider, source.Id);
        Assert.Equal(101, sidecarRun.Processed);
        var image = ArchivePaths.Resolve(archive, "album-00/fixture-0003.jpg");
        await File.WriteAllBytesAsync(image, rich);
        store.Enqueue(source.Id);
        await worker.RunNextAsync();
        var changedRun = await Measure(store, worker, provider, source.Id);
        Assert.Equal(101, changedRun.Processed);

        var updatedSnapshot = DiscoveryTests.Snapshot(archive);
        var pause = await Control(store, worker, source.Id, JobAction.Pause);
        Assert.True(store.Control(pause.Job, JobAction.Resume));
        await worker.RunNextAsync();
        var cancel = await Control(store, worker, source.Id, JobAction.Cancel);
        var recovery = await Restart(store, source.Id);
        Assert.Equal(updatedSnapshot, DiscoveryTests.Snapshot(archive));
        var results = new
        {
            Root = root, Images = manifest.Count, Sidecars = 200, Provider = await provider.IdentifyAsync(default),
            Strategy = strategy, Initial = initial, Unchanged = incremental, SidecarOnly = sidecarRun,
            ChangedImage = changedRun, Pause = pause, Cancel = cancel, Restart = recovery,
            CatalogueBeforeBytes = beforeBytes, CatalogueAfterBytes = new FileInfo(store.DatabasePath).Length,
            WalAfterBytes = File.Exists(store.DatabasePath + "-wal") ? new FileInfo(store.DatabasePath + "-wal").Length : 0,
            Integrity = "All 1,000 images and 200 sidecars matched manifest; no archive-generated files"
        };
        await File.WriteAllTextAsync(Path.Combine(root, "results.json"),
            JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static IReadOnlyList<InventoryItem> PageAll(SqliteCatalogue store, Guid source)
    {
        var items = new List<InventoryItem>();
        string? cursor = null;
        do
        {
            var page = store.GetInventory(new InventoryFilter(source), cursor, 200);
            items.AddRange(page.Items);
            cursor = page.NextCursor;
        } while (cursor is not null);
        return items;
    }

    private static async Task<object> Compare(string exe, string[] paths)
    {
        var runs = new List<object>();
        foreach (var persistent in new[] { false, true })
        {
            using var provider = new ExifToolProvider(exe, persistent);
            var watch = Stopwatch.StartNew();
            await provider.IdentifyAsync(default);
            var startup = watch.Elapsed.TotalMilliseconds;
            watch.Restart();
            foreach (var path in paths)
            {
                Assert.False((await provider.ReadAsync(path, default)).Failed);
            }
            runs.Add(new { Persistent = persistent, Files = paths.Length, VersionProbeMs = startup, ReadMs = watch.Elapsed.TotalMilliseconds });
        }
        return runs;
    }

    private sealed record Measurement(double Seconds, long Processed, long Unchanged, long Errors,
        double FilesPerSecond, long PeakTesthostBytes, long PeakProviderBytes, double QueryP95Ms, int Queries);

    private static async Task<Measurement> Measure(SqliteCatalogue store, ScanWorker worker, ExifToolProvider provider, Guid source)
    {
        var id = store.EnqueueMetadata(source, false);
        var samples = new List<double>();
        long selfPeak = 0;
        long providerPeak = 0;
        using var self = Process.GetCurrentProcess();
        var watch = Stopwatch.StartNew();
        var run = Task.Run(() => worker.RunNextAsync());
        while (!run.IsCompleted)
        {
            self.Refresh();
            selfPeak = Math.Max(selfPeak, self.WorkingSet64);
            if (provider.ProcessId is int pid)
            {
                using var child = Process.GetProcessById(pid);
                providerPeak = Math.Max(providerPeak, child.WorkingSet64);
            }
            var requested = Stopwatch.GetTimestamp();
            store.GetInventory(new InventoryFilter(source));
            samples.Add(Stopwatch.GetElapsedTime(requested).TotalMilliseconds);
            await Task.Delay(30);
        }
        await run;
        var elapsed = watch.Elapsed.TotalSeconds;
        var job = store.Job(id);
        Assert.True(job.State == JobState.Completed, $"{job.State}: {job.LastError}");
        return new Measurement(elapsed, job.Candidates, job.Skipped, job.Errors,
            (job.Candidates + job.Skipped) / elapsed, selfPeak, providerPeak,
            samples.Count == 0 ? 0 : samples.Order().ElementAt((int)Math.Ceiling(samples.Count * .95) - 1), samples.Count);
    }

    private sealed record Interruption(long Job, double AcknowledgedMs, double WorkerStoppedMs);
    private static async Task<Interruption> Control(SqliteCatalogue store, ScanWorker worker, Guid source, JobAction action)
    {
        var job = store.EnqueueMetadata(source, true);
        var task = Task.Run(() => worker.RunNextAsync());
        await Wait(() => store.Job(job) is { State: JobState.Running, Candidates: >= 10 });
        var started = Stopwatch.StartNew();
        Assert.True(store.Control(job, action));
        var acknowledged = started.Elapsed.TotalMilliseconds;
        await task;
        return new Interruption(job, acknowledged, started.Elapsed.TotalMilliseconds);
    }

    private static async Task<object> Restart(SqliteCatalogue store, Guid source)
    {
        var executable = Environment.GetEnvironmentVariable("PHOTOARCHIVE_METADATA_DESKTOP");
        if (!File.Exists(executable))
        {
            return new { Exercised = false };
        }
        var job = store.EnqueueMetadata(source, true);
        using (var process = Launch(executable!, store.WorkspacePath))
        {
            try
            {
                await Wait(() => store.Job(job) is { State: JobState.Running, Candidates: >= 10 }, process);
            }
            finally
            {
                await Stop(process);
            }
        }
        var checkpoint = store.Job(job);
        var started = Stopwatch.StartNew();
        using var restarted = Launch(executable!, store.WorkspacePath);
        try
        {
            await Wait(() => store.Job(job).State is >= JobState.Completed, restarted);
            var result = store.Job(job);
            Assert.Equal(JobState.Completed, result.State);
            Assert.Equal(1000, result.Candidates);
            Assert.Contains("LeaseRecovered", await File.ReadAllTextAsync(Path.Combine(store.WorkspacePath, "operations.jsonl")));
            return new { Exercised = true, PersistedBeforeExit = checkpoint.Candidates, result.Candidates,
                Seconds = started.Elapsed.TotalSeconds };
        }
        finally
        {
            await Stop(restarted);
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
        return Process.Start(start)!;
    }

    private static async Task Stop(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }
    }

    private static async Task Wait(Func<bool> ready, Process? child = null)
    {
        var timer = Stopwatch.StartNew();
        while (!ready())
        {
            Assert.False(child?.HasExited ?? false);
            Assert.True(timer.Elapsed < TimeSpan.FromMinutes(4));
            await Task.Delay(20);
        }
    }
}
