using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.Ocr;
using PhotoArchive.Application.Semantics;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.Metadata;
using PhotoArchive.Infrastructure.VisualIdentity;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace PhotoArchive.InventoryTests;

public sealed class IntegratedQualificationTests(ITestOutputHelper output)
{
    private static string Root => Path.GetFullPath(Path.Combine(Fixture.FixtureRoot, "../.."));
    private static string Host => Environment.GetEnvironmentVariable("PHOTOARCHIVE_OCR_HOST")!;

    [IntegratedFact]
    public async Task Seven_operations_incremental_reuse_and_resources()
    {
        using var fixture = new Fixture(preserve: true);
        Directory.CreateDirectory(Path.Combine(fixture.Archive, "selected/nested"));
        var unique = new List<(string Extension, byte[] Bytes)>();
        foreach (var id in new[] { "cat", "road-car", "mountains", "food-plate", "group-party", "invoice" })
        {
            using var image = PhotoArchive.AiEvaluation.Fixtures.Create(PhotoArchive.AiEvaluation.Fixtures.All.Single(f => f.Id == id));
            unique.Add(("png", image.ToArray()));
        }
        // Reuse the generated synthetic assets inside the repository, never the owner's Pictures folder.
        foreach (var id in new[] { "03_booking_webpage.png", "04_coral_birthday.jpg", "07_daylight_street.jpg", "13_printed_receipt.jpg" })
            unique.Add((Path.GetExtension(id)[1..], File.ReadAllBytes(Path.Combine(Root, ".artifacts/ocr-manual-fixtures/ocr_acceptance_" + id))));
        unique.Add(("bmp", VisualFixtures.Bmp(640, 360, VisualFixtures.Pattern)));
        unique.Add(("png", VisualFixtures.Encode(360, 640, (x,y) => VisualFixtures.Pattern(x + 1, y))));
        for (var i = 0; i < 116; i++)
        {
            var image = unique[i % unique.Count];
            File.WriteAllBytes(Path.Combine(fixture.Archive, $"selected/{(i % 4 == 0 ? "nested/" : "")}image-{i:D3}.{image.Extension}"), image.Bytes);
        }
        File.WriteAllText(Path.Combine(fixture.Archive, "selected/broken.jpg"), "synthetic malformed JPEG");
        File.WriteAllText(Path.Combine(fixture.Archive, "selected/broken.png"), "synthetic malformed PNG");
        // Recognised inventory candidates outside the currently qualified visual decoder subset.
        File.WriteAllBytes(Path.Combine(fixture.Archive, "selected/unsupported.gif"),
            Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7"));
        File.WriteAllText(Path.Combine(fixture.Archive, "selected/unsupported.heic"), "synthetic unsupported format");
        File.WriteAllBytes(Path.Combine(fixture.Archive, "outside.png"), unique[0].Bytes);
        var companion = Path.Combine(fixture.Archive, "selected/image-001.png.xmp");
        File.WriteAllText(companion, Xmp("Occurrence-specific caption one"));
        var before = Integrity(fixture.Archive);
        var archives = new WindowsArchiveFileSystem();
        var source = fixture.Service(archives).Register(fixture.Archive, "Integrated synthetic");
        using var local = AiRuntimeIntegrationTests.OpenApprovedProvider();
        var inspected = await local.InspectAsync("qwen3-vl:4b-instruct-q4_K_M", default);
        Assert.Equal(InferenceStatus.Success, inspected.Status);
        Assert.Equal("84f7ed8042fa7cdbd902f7dcb7d0370e032095047cc3244179f263b77b5bc318", inspected.Model!.Revision);
        var descriptions = new MeasuredDescriptions(local);
        var cold = Stopwatch.GetTimestamp();
        using var clip = new ClipSemanticProvider(ClipSemanticProvider.ConfiguredFolder!);
        var clipLoadMs = Stopwatch.GetElapsedTime(cold).TotalMilliseconds;
        var semantic = new MeasuredSemantic(clip);
        var ocr = new MeasuredOcr(new TesseractOcrProvider(TesseractOcrProvider.ConfiguredData!, Host, TesseractOcrProvider.EnglishDigest));
        using var exif = new ExifToolProvider(Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL"));
        var metadata = new MeasuredMetadata(exif);
        var reads = new WindowsBinaryFiles(archives);
        var events = new List<OperationEvent>();
        var worker = new ScanWorker(fixture.Store, archives, fixture.Clock, events.Add,
            new MetadataWorker(fixture.Store, fixture.Store, archives, new WindowsMetadataFiles(archives), metadata, fixture.Clock),
            new BinaryWorker(fixture.Store, fixture.Store, archives, reads),
            new VisualWorker(fixture.Store, fixture.Store, archives, reads, new SkiaImageDecoder(fixture.Store.VisualPolicy)),
            new DescriptionWorker(fixture.Store, archives, reads, descriptions),
            new SemanticWorker(fixture.Store, archives, reads, semantic),
            new OcrWorker(fixture.Store, archives, reads, ocr));
        var scope = new DescriptionScope("selected", true, false, inspected.Model, new());
        var rounds = new List<object>();
        async Task Run(string label, DescriptionScope selected)
        {
            var start = Stopwatch.GetTimestamp();
            var storage = Storage(fixture.Catalogue);
            var priorCalls = (descriptions.Times.Count, semantic.Times.Count, ocr.Times.Count);
            var job = fixture.Store.EnqueueProcessing(source.Id, selected, true, true, true, true,
                embeddings: true, semanticSpace: semantic.Space, ocr: true, ocrProfile: ocr.Profile);
            var stages = new List<object>();
            while (true)
            {
                var pending = fixture.Store.ProcessingJobs(job).FirstOrDefault(s => s.State is JobState.Queued or JobState.Waiting);
                if (pending is null) break;
                var started = Stopwatch.GetTimestamp();
                Assert.True(await worker.RunNextAsync());
                var stage = fixture.Store.Job(pending.Id);
                Assert.True(stage.State == JobState.Completed, $"{stage.Kind}: {stage.State} {stage.LastError}");
                var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                stages.Add(new { stage.Kind, elapsed, stage.Candidates, stage.Skipped, stage.Errors, stage.Unsupported, stage.LastError });
                output.WriteLine($"{label}/{stage.Kind}: {elapsed:F0}ms new={stage.Candidates} reused={stage.Skipped} failed={stage.Errors} unsupported={stage.Unsupported}");
                output.WriteLine($"Progress workspace: {fixture.Base}");
            }
            rounds.Add(new { label, ElapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds, StorageBefore = storage,
                StorageAfter = Storage(fixture.Catalogue), DescriptionCalls = descriptions.Times.Count-priorCalls.Item1,
                SemanticCalls = semantic.Times.Count-priorCalls.Item2, OcrCalls = ocr.Times.Count-priorCalls.Item3, stages });
            Assert.Equal(7, stages.Count);
        }
        using var sampling = new CancellationTokenSource();
        var samples = new List<object>();
        var queryMs = new List<double>();
        var sampler = Sample(fixture.Store, source.Id, samples, queryMs, sampling.Token);
        try
        {
            await Run("initial", scope);
            Assert.Equal(before, Integrity(fixture.Archive));
            var calls = (descriptions.Times.Count, semantic.Times.Count, ocr.Times.Count);
            Assert.InRange(calls.Item1, 12, 14);
            await Run("unchanged", scope);
            Assert.Equal(calls, (descriptions.Times.Count, semantic.Times.Count, ocr.Times.Count));
            Assert.Equal(before, Integrity(fixture.Archive));
            File.WriteAllText(companion, Xmp("Occurrence-specific caption two"));
            var sidecarBefore = Integrity(fixture.Archive);
            await Run("sidecar-only", scope);
            Assert.Equal(calls, (descriptions.Times.Count, semantic.Times.Count, ocr.Times.Count));
            Assert.Equal(sidecarBefore, Integrity(fixture.Archive));
            // New content is similar to the BMP but differs in actual prepared pixels.
            File.WriteAllBytes(Path.Combine(fixture.Archive, "selected/new.png"), VisualFixtures.Encode(641, 361, VisualFixtures.Pattern));
            var incrementalBefore = Integrity(fixture.Archive);
            await Run("new-image", scope);
            Assert.Equal(calls.Item1 + 1, descriptions.Times.Count);
            Assert.Equal(calls.Item2 + 1, semantic.Times.Count);
            Assert.Equal(calls.Item3 + 1, ocr.Times.Count);
            Assert.Equal(incrementalBefore, Integrity(fixture.Archive));
            File.WriteAllBytes(Path.Combine(fixture.Archive, "selected/new.png"), VisualFixtures.Encode(642, 362, VisualFixtures.Pattern));
            var changedBefore = Integrity(fixture.Archive);
            await Run("changed-image", scope);
            Assert.Equal(calls.Item1 + 2, descriptions.Times.Count);
            Assert.Equal(changedBefore, Integrity(fixture.Archive));
            // Force only the direct subset in a new folder, bounding repeated inference.
            Directory.CreateDirectory(Path.Combine(fixture.Archive, "selected/force"));
            File.WriteAllBytes(Path.Combine(fixture.Archive, "selected/force/one.png"), unique[0].Bytes);
            await Run("force-one", scope with { Folder = "selected/force", Recursive = false, Force = true });
            Assert.Equal(calls.Item1 + 3, descriptions.Times.Count);
            using var reopened = new SqliteCatalogue(fixture.Catalogue, fixture.Clock);
            Assert.NotEmpty(reopened.SearchOcr("Booking"));
            Assert.DoesNotContain(reopened.GetInventory(new InventoryFilter()).Items, i => i.RelativePath == "outside.png");
        }
        finally
        {
            await sampling.CancelAsync();
            await sampler;
            var report = new { clipLoadMs, Model = inspected.Model, rounds, Description = Summary(descriptions.Times),
                descriptions.Results, Semantic = Summary(semantic.Times), Ocr = Summary(ocr.Times), Metadata = Summary(metadata.Times),
                Query = Summary(queryMs), samples, HarnessPeakBytes = Process.GetCurrentProcess().PeakWorkingSet64 };
            File.WriteAllText(Path.Combine(fixture.Base,"integrated-qualification.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            output.WriteLine($"Report: {fixture.Base}");
        }
    }

    [IntegratedFact]
    public async Task Reopen_existing_integrated_catalogue_and_measure_unchanged_work()
    {
        var workspace=Environment.GetEnvironmentVariable("PHOTOARCHIVE_INTEGRATED_WORKSPACE")!;
        Assert.True(Directory.Exists(workspace));
        using var store=new SqliteCatalogue(workspace,new Clock());
        var files=new WindowsArchiveFileSystem();
        var source=Assert.Single(store.Sources());
        var before=Integrity(source.BoundPath);
        using var local=AiRuntimeIntegrationTests.OpenApprovedProvider();
        var inspection=await local.InspectAsync("qwen3-vl:4b-instruct-q4_K_M",default);
        Assert.Equal(InferenceStatus.Success,inspection.Status);
        var ai=new MeasuredDescriptions(local);
        using var clip=new ClipSemanticProvider(ClipSemanticProvider.ConfiguredFolder!);
        var semantic=new MeasuredSemantic(clip);
        var ocr=new MeasuredOcr(new TesseractOcrProvider(TesseractOcrProvider.ConfiguredData!,Host,TesseractOcrProvider.EnglishDigest));
        using var exif=new ExifToolProvider(Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL"));
        var reads=new WindowsBinaryFiles(files);
        var clock=new Clock();
        var worker=new ScanWorker(store,files,clock,metadata:new MetadataWorker(store,store,files,new WindowsMetadataFiles(files),exif,clock),
            binary:new BinaryWorker(store,store,files,reads),visual:new VisualWorker(store,store,files,reads,new SkiaImageDecoder(store.VisualPolicy)),
            description:new DescriptionWorker(store,files,reads,ai),semantic:new SemanticWorker(store,files,reads,semantic),ocr:new OcrWorker(store,files,reads,ocr));
        var scope=new DescriptionScope("selected",true,false,inspection.Model!,new());
        var job=store.EnqueueProcessing(source.Id,scope,true,true,true,true,embeddings:true,semanticSpace:semantic.Space,ocr:true,ocrProfile:ocr.Profile);
        var stages=new List<object>();
        foreach(var stage in store.ProcessingJobs(job))
        {
            var s=Stopwatch.GetTimestamp();Assert.True(await worker.RunNextAsync());
            var result=store.Job(stage.Id);Assert.Equal(JobState.Completed,result.State);
            stages.Add(new { result.Kind,ElapsedMs=Stopwatch.GetElapsedTime(s).TotalMilliseconds,result.Candidates,result.Skipped,result.Errors,result.Unsupported });
        }
        Assert.Empty(ai.Times);Assert.Empty(semantic.Times);Assert.Empty(ocr.Times);
        Assert.Equal(before,Integrity(source.BoundPath));
        var first=Assert.Single(store.GetInventory(new InventoryFilter(FileName:"image-001.png")).Items);
        var duplicate=Assert.Single(store.GetInventory(new InventoryFilter(FileName:"image-013.png")).Items);
        Assert.Contains("Occurrence-specific caption two",JsonSerializer.Serialize(store.ReadMetadata(first.Id)));
        Assert.DoesNotContain("Occurrence-specific caption two",JsonSerializer.Serialize(store.ReadMetadata(duplicate.Id)));
        var report=JsonSerializer.Serialize(new {stages,DescriptionCalls=ai.Times.Count,SemanticCalls=semantic.Times.Count,OcrCalls=ocr.Times.Count},new JsonSerializerOptions {WriteIndented=true});
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(workspace)!,"unchanged-after.json"),report);output.WriteLine(report);
    }

    private static string Xmp(string caption) => $"""
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><rdf:Description xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:description><rdf:Alt><rdf:li xml:lang="x-default">{caption}</rdf:li></rdf:Alt></dc:description></rdf:Description></rdf:RDF></x:xmpmeta>
        """;
    private static string[] Integrity(string root) => Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories).Select(p =>
        $"{Path.GetRelativePath(root,p)}:{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)))}:{File.GetCreationTimeUtc(p).Ticks}:{File.GetLastWriteTimeUtc(p).Ticks}:{File.GetAttributes(p)}").Order(StringComparer.Ordinal).ToArray();
    private static long Storage(string root) => Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories).Sum(p=>new FileInfo(p).Length);
    internal static object Summary(List<double> values)
    {
        var ordered=values.Order().ToArray();
        return new { Count=ordered.Length, TotalMs=ordered.Sum(), MedianMs=ordered.Length==0?0:ordered[ordered.Length/2],
            P95Ms=ordered.Length==0?0:ordered[Math.Min(ordered.Length-1,(int)Math.Ceiling(ordered.Length*.95)-1)] };
    }
    private static async Task Sample(SqliteCatalogue store, Guid source, List<object> samples, List<double> queries, CancellationToken cancellation)
    {
        while (!cancellation.IsCancellationRequested)
        {
            var started=Stopwatch.GetTimestamp();
            store.GetInventory(new InventoryFilter(SourceId:source));
            store.GetOverview();
            queries.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            foreach(var p in Process.GetProcesses().Where(p=>p.ProcessName is "testhost" or "PhotoArchive.Desktop" or "ollama" or "llama-server"))
            {
                using(p) try { samples.Add(new { Role=p.ProcessName, CpuMs=p.TotalProcessorTime.TotalMilliseconds, p.WorkingSet64, p.PeakWorkingSet64 }); }
                catch(Exception exception) when(exception is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
            try { await Task.Delay(1000,cancellation); } catch(OperationCanceledException) { }
        }
    }
    private sealed class MeasuredDescriptions(ILocalDescriptionProvider inner) : ILocalDescriptionProvider
    {
        public List<double> Times {get;}=[];
        public List<object> Results {get;}=[];
        public Task<ModelInspection> InspectAsync(string model,CancellationToken ct)=>inner.InspectAsync(model,ct);
        public async Task<DescriptionResult> DescribeAsync(DescriptionRequest request,CancellationToken ct)
        {
            var s=Stopwatch.GetTimestamp(); var r=await inner.DescribeAsync(request,ct);Times.Add(Stopwatch.GetElapsedTime(s).TotalMilliseconds);
            Results.Add(new { r.Status,r.Metrics,r.ComputePlacement });return r;
        }
    }
    private sealed class MeasuredSemantic(ISemanticProvider inner) : ISemanticProvider
    {
        public List<double> Times {get;}=[];
        public EmbeddingSpace Space=>inner.Space;
        public EmbeddingInput Prepare(DecodedImage image,CancellationToken ct)=>inner.Prepare(image,ct);
        public async Task<float[]> ImageAsync(EmbeddingInput input,CancellationToken ct)
        {var s=Stopwatch.GetTimestamp();var r=await inner.ImageAsync(input,ct);Times.Add(Stopwatch.GetElapsedTime(s).TotalMilliseconds);return r;}
        public Task<float[]> TextAsync(string text,CancellationToken ct)=>inner.TextAsync(text,ct);
    }
    private sealed class MeasuredOcr(IOcrProvider inner) : IOcrProvider
    {
        public List<double> Times {get;}=[];
        public OcrProfile Profile=>inner.Profile;
        public OcrInput Prepare(DecodedImage image,CancellationToken ct)=>inner.Prepare(image,ct);
        public async Task<OcrResult> RecogniseAsync(OcrInput input,CancellationToken ct)
        {var s=Stopwatch.GetTimestamp();var r=await inner.RecogniseAsync(input,ct);Times.Add(Stopwatch.GetElapsedTime(s).TotalMilliseconds);return r;}
    }
    private sealed class MeasuredMetadata(IMetadataProvider inner) : IMetadataProvider
    {
        public List<double> Times {get;}=[];
        public Task<MetadataProviderInfo> IdentifyAsync(CancellationToken ct)=>inner.IdentifyAsync(ct);
        public async Task<ProviderRead> ReadAsync(string path,CancellationToken ct)
        {var s=Stopwatch.GetTimestamp();var r=await inner.ReadAsync(path,ct);Times.Add(Stopwatch.GetElapsedTime(s).TotalMilliseconds);return r;}
    }
}

internal sealed class IntegratedFactAttribute : FactAttribute
{
    public IntegratedFactAttribute()
    {
        if(Environment.GetEnvironmentVariable("PHOTOARCHIVE_INTEGRATED_QUALIFICATION")!="1")
            Skip="Opt-in bounded integrated qualification using approved local providers.";
    }
}
