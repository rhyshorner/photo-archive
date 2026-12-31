using System.Diagnostics;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.Metadata;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.VisualIdentity;

namespace PhotoArchive.Desktop;

// One worker set owns its providers. A replacement is prepared without touching
// the running worker, the open catalogue or the process environment.
internal sealed class DesktopWorkers : IDisposable
{
    private readonly CancellationTokenSource shutdown = new();
    private Task? worker;
    private ScanWorker scanner = null!;
    private ExifToolProvider? provider;
    private OllamaDescriptionProvider? descriptionProvider;
    private LocalReverseGeocoder? worldwide;
    private LocalReverseGeocoder? australian;
    public RegionalReverseGeocoder Geocoder { get; private set; } = null!;
    public ClipSemanticProvider? Semantic { get; private set; }
    public YuNetFaceProvider? Faces { get; private set; }
    public SFaceProvider? Facial { get; private set; }
    public TesseractOcrProvider? Ocr { get; private set; }
    public string OcrAvailability { get; private set; } = "";
    public string FaceAvailability { get; private set; } = "";
    public string FacialAvailability { get; private set; } = "";
    public bool Camera { get; private set; }
    public int Width { get; private set; }

    public static DesktopWorkers Create(SqliteCatalogue catalogue, TraceSource diagnostics, Func<string, string?> pathFor)
    {
        var tools = new DesktopWorkers();
        try
        {
            tools.Configure(catalogue, diagnostics, pathFor);
            return tools;
        }
        catch { tools.Dispose(); throw; }
    }

    private void Configure(SqliteCatalogue catalogue, TraceSource diagnostics, Func<string, string?> pathFor)
    {
        worldwide = new LocalReverseGeocoder(pathFor(LocalComponents.World));
        australian = new LocalReverseGeocoder(pathFor(LocalComponents.Australia), australian: true);
        Geocoder = new RegionalReverseGeocoder(worldwide, australian);
        var files = new WindowsArchiveFileSystem();
        var log = new OperationLog(catalogue.WorkspacePath);
        var executable = pathFor(LocalComponents.Exif);
        provider = new ExifToolProvider(executable);
        Camera = !string.IsNullOrWhiteSpace(executable);
        var extractor = new MetadataWorker(catalogue, catalogue, files,
            new WindowsMetadataFiles(files), provider, TimeProvider.System);
        Width = int.TryParse(pathFor("PHOTOARCHIVE_HASH_CONCURRENCY"), out var configured)
            ? Math.Clamp(configured, 1, 4) : 1;
        var visualReaders = pathFor("PHOTOARCHIVE_VISUAL_CONCURRENCY") == "2" ? 2 : 1;
        var observedFiles = new WindowsBinaryFiles(files);
        var hasher = new BinaryWorker(catalogue, catalogue, files, observedFiles, Width);
        var visual = new VisualWorker(catalogue, catalogue, files, observedFiles,
            SkiaImageDecoder.ForAnalysis(catalogue.VisualPolicy), visualReaders);
        descriptionProvider = new();
        var descriptions = new DescriptionWorker(catalogue, files, observedFiles,
            descriptionProvider);
        if (pathFor(LocalComponents.Clip) is { Length: > 0 } modelFolder)
        {
            try { Semantic = new(modelFolder); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException or DllNotFoundException or TypeInitializationException or BadImageFormatException)
            { diagnostics.TraceEvent(TraceEventType.Warning, 3, "Local semantic model unavailable ({0}).", exception.GetType().Name); }
        }
        FaceAvailability = "Choose the face detector in Components.";
        if (pathFor(LocalComponents.Face) is { Length: > 0 } faceFile)
        {
            try { Faces = new(faceFile); FaceAvailability = "Local YuNet detector available. Detection only, no identity recognition."; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException or DllNotFoundException or TypeInitializationException or BadImageFormatException) { FaceAvailability = "Face detection unavailable: local model missing, invalid or incompatible."; }
        }
        FacialAvailability = "Choose the face comparison file in Components.";
        if (pathFor(LocalComponents.Facial) is { Length: > 0 } facialFile)
        {
            try { Facial = new(facialFile); FacialAvailability = "Local SFace embedding model available. Similarity candidates require human review; no identity confirmation."; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException or DllNotFoundException or TypeInitializationException or BadImageFormatException) { FacialAvailability = "Facial embeddings unavailable: local model missing, invalid or incompatible."; }
        }
        var facialWorker = new FacialWorker(catalogue, files, observedFiles, Facial);
        var faceWorker = new FaceWorker(catalogue, files, observedFiles, Faces);
        var semantic = new SemanticWorker(catalogue, files, observedFiles, Semantic);
        (Ocr, OcrAvailability) = TesseractOcrProvider.ProbeAsync(pathFor(LocalComponents.Ocr),
            Path.Combine(AppContext.BaseDirectory, "PhotoArchive.Desktop.exe"), default).GetAwaiter().GetResult();
        var ocr = new OcrWorker(catalogue, files, observedFiles, Ocr);
        var geographicWorker = new GeographicEnrichmentWorker(catalogue, Geocoder);
        scanner = new ScanWorker(catalogue, files, TimeProvider.System, log.Write, extractor, hasher, visual, descriptions, semantic, ocr, geographicWorker, new PhotoArchive.Infrastructure.Places.SavedPlaceWorker(catalogue),
            new TemporalLocationWorker(catalogue), faceWorker, facialWorker, new PeopleWorker(catalogue), new PhotoArchive.Infrastructure.Inventory.EventWorker(catalogue));
    }

    public bool Loaded(string key) => key switch
    {
        LocalComponents.Exif => Camera,
        LocalComponents.Clip => Semantic is not null,
        LocalComponents.Ocr => Ocr is not null,
        LocalComponents.Face => Faces is not null,
        LocalComponents.Facial => Facial is not null,
        LocalComponents.World or LocalComponents.Australia =>
            Geocoder.Availability.Components?.ElementAtOrDefault(key == LocalComponents.World ? 0 : 1)?.Available == true,
        _ => false
    };

    public void Start() => worker = Task.Run(() => scanner.RunAsync(shutdown.Token));

    public Task StopAsync()
    {
        shutdown.Cancel();
        return worker ?? Task.CompletedTask;
    }

    public void Dispose()
    {
        shutdown.Dispose();
        provider?.Dispose();
        descriptionProvider?.Dispose();
        Semantic?.Dispose();
        Faces?.Dispose();
        Facial?.Dispose();
        worldwide?.Dispose();
        australian?.Dispose();
    }
}
