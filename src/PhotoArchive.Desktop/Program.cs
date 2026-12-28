using System.Diagnostics;
using Avalonia;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.Metadata;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.VisualIdentity;

namespace PhotoArchive.Desktop;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--ocr-host"]) return OcrHost.RunAsync().GetAwaiter().GetResult();
        var diagnostics = new TraceSource("PhotoArchive.Desktop", SourceLevels.Information);
        var workspace = args is ["--workspace", var selected] ? selected :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhotoArchive");
        var preferences = WorkspacePreferences.Load(workspace);
        WorkspacePreferences.ApplyEnvironment(preferences);
        using var shutdown = new CancellationTokenSource();
        SqliteCatalogue? catalogue = null;
        ExifToolProvider? provider = null;
        PhotoArchive.Infrastructure.AiExperiments.OllamaDescriptionProvider? descriptionProvider = null;
        PhotoArchive.Infrastructure.AiExperiments.ClipSemanticProvider? semanticProvider = null;
        PhotoArchive.Infrastructure.AiExperiments.YuNetFaceProvider? faceProvider=null;
        PhotoArchive.Infrastructure.AiExperiments.SFaceProvider? facialProvider=null;
        Task? worker = null;
        using var worldwideGeocoder = new PhotoArchive.Infrastructure.Geography.LocalReverseGeocoder(Environment.GetEnvironmentVariable("PHOTOARCHIVE_GEO_PACK"));
        using var australianGeocoder = new PhotoArchive.Infrastructure.Geography.LocalReverseGeocoder(Environment.GetEnvironmentVariable("PHOTOARCHIVE_AU_GEO_PACK"), australian: true);
        var geocoder = new PhotoArchive.Infrastructure.Geography.RegionalReverseGeocoder(worldwideGeocoder, australianGeocoder);
        try
        {
            MainWindowViewModel viewModel;
            try
            {
                catalogue = new SqliteCatalogue(workspace, TimeProvider.System);
                var files = new WindowsArchiveFileSystem();
                var log = new OperationLog(catalogue.WorkspacePath);
                var executable = Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL");
                provider = new ExifToolProvider(executable);
                var extractor = new MetadataWorker(catalogue, catalogue, files,
                    new WindowsMetadataFiles(files), provider, TimeProvider.System);
                var width = int.TryParse(Environment.GetEnvironmentVariable("PHOTOARCHIVE_HASH_CONCURRENCY"), out var configured)
                    ? Math.Clamp(configured, 1, 4) : 1;
                var visualReaders = Environment.GetEnvironmentVariable("PHOTOARCHIVE_VISUAL_CONCURRENCY") == "2" ? 2 : 1;
                var observedFiles = new WindowsBinaryFiles(files);
                var hasher = new BinaryWorker(catalogue, catalogue, files, observedFiles, width);
                var visual = new VisualWorker(catalogue, catalogue, files, observedFiles,
                    new SkiaImageDecoder(catalogue.VisualPolicy), visualReaders);
                descriptionProvider = new();
                var descriptions = new PhotoArchive.Infrastructure.AiExperiments.DescriptionWorker(catalogue, files, observedFiles,
                    descriptionProvider);
                if (PhotoArchive.Infrastructure.AiExperiments.ClipSemanticProvider.ConfiguredFolder is { } modelFolder)
                {
                    try { semanticProvider = new(modelFolder); }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException or DllNotFoundException or TypeInitializationException or BadImageFormatException)
                    { diagnostics.TraceEvent(TraceEventType.Warning, 3, "Local semantic model unavailable ({0}).", exception.GetType().Name); }
                }
                var faceAvailability="Face detection unavailable: configure PHOTOARCHIVE_FACE_MODEL after approved acquisition. No automatic downloads.";
                if(Environment.GetEnvironmentVariable("PHOTOARCHIVE_FACE_MODEL") is {Length:>0} faceFile)
                {
                    try{faceProvider=new(faceFile);faceAvailability="Local YuNet detector available. Detection only, no identity recognition.";}
                    catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException or DllNotFoundException or TypeInitializationException or BadImageFormatException){faceAvailability="Face detection unavailable: local model missing, invalid or incompatible.";}
                }
                var facialAvailability="Facial embeddings unavailable: configure PHOTOARCHIVE_FACIAL_MODEL after approved acquisition. No automatic downloads.";
                if(Environment.GetEnvironmentVariable("PHOTOARCHIVE_FACIAL_MODEL") is {Length:>0} facialFile)
                {
                    try{facialProvider=new(facialFile);facialAvailability="Local SFace embedding model available. Similarity candidates require human review; no identity confirmation.";}
                    catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException or DllNotFoundException or TypeInitializationException or BadImageFormatException){facialAvailability="Facial embeddings unavailable: local model missing, invalid or incompatible.";}
                }
                var facialWorker=new PhotoArchive.Infrastructure.AiExperiments.FacialWorker(catalogue,files,observedFiles,facialProvider);
                var faceWorker=new PhotoArchive.Infrastructure.AiExperiments.FaceWorker(catalogue,files,observedFiles,faceProvider);
                var semantic = new PhotoArchive.Infrastructure.AiExperiments.SemanticWorker(catalogue, files, observedFiles, semanticProvider);
                var ocrProvider = PhotoArchive.Infrastructure.AiExperiments.TesseractOcrProvider.OpenConfigured(
                    Path.Combine(AppContext.BaseDirectory, "PhotoArchive.Desktop.exe"), out var ocrAvailability);
                var ocr = new PhotoArchive.Infrastructure.AiExperiments.OcrWorker(catalogue, files, observedFiles, ocrProvider);
                var geographicWorker = new PhotoArchive.Infrastructure.Geography.GeographicEnrichmentWorker(catalogue, geocoder);
                var scanner = new ScanWorker(catalogue, files, TimeProvider.System, log.Write, extractor, hasher, visual, descriptions, semantic, ocr, geographicWorker, new PhotoArchive.Infrastructure.Places.SavedPlaceWorker(catalogue),
                    new PhotoArchive.Infrastructure.Geography.TemporalLocationWorker(catalogue),faceWorker,facialWorker,new PhotoArchive.Infrastructure.AiExperiments.PeopleWorker(catalogue), new PhotoArchive.Infrastructure.Inventory.EventWorker(catalogue));
                viewModel = new MainWindowViewModel(new InventoryService(catalogue, files, TimeProvider.System),
                    workspace, catalogue, !string.IsNullOrWhiteSpace(executable), catalogue, width, catalogue, catalogue, semanticProvider, ocrProvider,
                    ocrAvailability, geocoder,faceProvider,faceAvailability,facialProvider,facialAvailability);
                worker = Task.Run(() => scanner.RunAsync(shutdown.Token));
            }
            catch (Exception exception)
            {
                diagnostics.TraceEvent(TraceEventType.Error, 1, "Opening the catalogue failed ({0}).", exception.GetType().Name);
                viewModel = new MainWindowViewModel(null, workspace);
            }

            return AppBuilder.Configure(() => new App(viewModel))
                .UsePlatformDetect()
                .StartWithClassicDesktopLifetime([]);
        }
        catch (Exception exception)
        {
            diagnostics.TraceEvent(TraceEventType.Critical, 1, "Desktop startup or execution failed ({0}).",
                exception.GetType().Name);
            throw;
        }
        finally
        {
            shutdown.Cancel();
            try
            {
                if (worker is null || worker.Wait(TimeSpan.FromSeconds(5)))
                {
                    provider?.Dispose();
                    descriptionProvider?.Dispose();
                    semanticProvider?.Dispose();
                    faceProvider?.Dispose();
                    facialProvider?.Dispose();
                    catalogue?.Dispose();
                }
            }
            catch (Exception exception)
            {
                diagnostics.TraceEvent(TraceEventType.Warning, 2, "Catalogue shutdown deferred ({0}).", exception.GetType().Name);
            }

            diagnostics.Flush();
            diagnostics.Close();
        }
    }
}
