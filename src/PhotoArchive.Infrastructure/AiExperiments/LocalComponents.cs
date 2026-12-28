using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Infrastructure.Geography;
using PhotoArchive.Infrastructure.Metadata;

namespace PhotoArchive.Infrastructure.AiExperiments;

public enum ComponentState { Missing, Invalid, Validated, Unsupported, NeedsApproval }

public sealed record ComponentCheck(ComponentState State, string? Location, string Message, long? Bytes = null)
{
    public bool Valid => State == ComponentState.Validated;
}

public sealed record ComputerResources(bool Supported, int Processors, long? AvailableMemory, long? FreeDisk)
{
    public static ComputerResources Read(string workspace)
    {
        var supported = OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64;
        long? memory = null;
        if (OperatingSystem.IsWindows())
        {
            var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            if (GlobalMemoryStatusEx(ref status)) memory = (long)status.AvailablePhysical;
        }
        long? disk = null;
        try { disk = new DriveInfo(Path.GetPathRoot(workspace)!).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return new(supported, Environment.ProcessorCount, memory, disk);
    }

    public string Recommendation(long? modelBytes)
    {
        if (!Supported) return "This build requires Windows x64 for optional local tools.";
        if (AvailableMemory is null || FreeDisk is null || Processors < 1)
            return "Some hardware information is unavailable. Start with browsing and try a small folder.";
        if (modelBytes is > 0 && AvailableMemory < modelBytes)
            return "Available memory is below the model’s file size. Start with browsing and camera information.";
        if (FreeDisk < EnglishData.Bytes) return "The workspace drive has too little space for the English data file. Use existing installations.";
        return "Start with browsing and camera information. Try one optional feature on a small folder. Model storage alone cannot establish comfortable performance.";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPage, AvailablePage, TotalVirtual, AvailableVirtual, Extended;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}

public static class LocalComponents
{
    public const string Exif = "PHOTOARCHIVE_EXIFTOOL";
    public const string Ocr = "PHOTOARCHIVE_OCR_DATA";
    public const string Clip = "PHOTOARCHIVE_CLIP_MODEL";
    public const string Face = "PHOTOARCHIVE_FACE_MODEL";
    public const string Facial = "PHOTOARCHIVE_FACIAL_MODEL";
    public const string World = "PHOTOARCHIVE_GEO_PACK";
    public const string Australia = "PHOTOARCHIVE_AU_GEO_PACK";
    public const string Ollama = "Ollama";
    public static bool IsFile(string key) => key is Exif or Face or Facial;

    public static IEnumerable<string> Candidates(string key, string workspace, string appDirectory)
    {
        if (key == Ocr) yield return EnglishData.Folder(workspace);
        var relative = key switch
        {
            Exif => "exiftool/exiftool-13.66_64/exiftool.exe",
            Ocr => "ocr/tessdata",
            Clip => "semantic-model/clip-vit-base-patch32",
            Face => "phase6a/models/" + YuNetFaceProvider.FileName,
            Facial => "phase6b/models/" + SFaceProvider.FileName,
            World => "geography/world-pack",
            Australia => "geography/australia-pack",
            Ollama => "ai-evaluation/runtime/ollama.exe",
            _ => throw new ArgumentException("Unknown component.")
        };
        yield return Path.Combine(appDirectory, "components", relative);
        for (var parent = new DirectoryInfo(appDirectory); parent is not null; parent = parent.Parent)
        {
            if (!File.Exists(Path.Combine(parent.FullName, "PhotoArchive.slnx"))) continue;
            yield return Path.Combine(parent.FullName, ".artifacts", relative);
            break;
        }
        if (key == Ollama)
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Ollama", "ollama.exe");
        if (key == Exif)
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ExifTool", "exiftool.exe");
    }

    public static async Task<ComponentCheck> InspectAsync(string key, string? location, string host,
        bool validate, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return new(ComponentState.Unsupported, location, "Requires Windows x64.");
        if (key == Ollama) return await InspectOllamaAsync(location, token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(location))
            return new(ComponentState.Missing, null, "Optional · choose an existing installation.");
        try
        {
            if (!Path.IsPathFullyQualified(location) || location.StartsWith(@"\\", StringComparison.Ordinal))
                throw new InvalidDataException();
            for (var part = location; part is not null; part = Path.GetDirectoryName(part))
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException();
            if (IsFile(key) ? !File.Exists(location) : !Directory.Exists(location)) throw new FileNotFoundException();
            long? bytes = IsFile(key) ? new FileInfo(location).Length : null;
            string message;
            switch (key)
            {
                case Exif:
                    if (!Path.GetFileName(location).Equals("exiftool.exe", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException();
                    if (!validate) return new(ComponentState.NeedsApproval, location, "Approve a version check before use.", bytes);
                    using (var provider = new ExifToolProvider(location, timeout: TimeSpan.FromSeconds(10)))
                    {
                        var info = await provider.IdentifyAsync(token).ConfigureAwait(false);
                        if (info.Version != "13.66") return new(ComponentState.Invalid, location, "Use the qualified ExifTool 13.66 installation.");
                        message = "ExifTool 13.66 responded to the version check.";
                    }
                    break;
                case Ocr:
                    var result = await TesseractOcrProvider.ProbeAsync(location, host, token).ConfigureAwait(false);
                    if (result.Provider is null) return new(ComponentState.Invalid, location, "Check the approved English data and bundled text reader.");
                    bytes = EnglishData.Bytes;
                    message = "English data and local text reader verified.";
                    break;
                case Clip:
                    using (var provider = new ClipSemanticProvider(location))
                        message = "Both visual search models and vocabulary verified.";
                    bytes = new[] { "vision_model_quantized.onnx", "text_model_quantized.onnx", "vocab.json", "merges.txt" }
                        .Sum(file => new FileInfo(Path.Combine(location, file)).Length);
                    break;
                case Face:
                    using (var detector = new YuNetFaceProvider(location))
                        message = "Face detector verified. A second model is needed for recurring faces.";
                    break;
                case Facial:
                    using (var encoder = new SFaceProvider(location))
                        message = "Face comparison model verified. Requires the face detector.";
                    break;
                case World:
                case Australia:
                    if (!File.Exists(Path.Combine(location, "active.json"))) throw new InvalidDataException();
                    if (!validate) return new(ComponentState.NeedsApproval, location, "Check the map manifest and database before use. This can take a minute.");
                    using (var maps = new LocalReverseGeocoder(location, australian: key == Australia))
                    {
                        var pack = maps.Availability;
                        if (!pack.Available) return new(ComponentState.Invalid, location, "The map pack failed its manifest or database checks.");
                        bytes = pack.Bytes;
                        message = pack.Attribution;
                    }
                    break;
                default: throw new ArgumentException("Unknown component.");
            }
            token.ThrowIfCancellationRequested();
            return new(ComponentState.Validated, location, message, bytes);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or OnnxRuntimeException
            or System.ComponentModel.Win32Exception or DllNotFoundException or BadImageFormatException or TypeInitializationException)
        {
            token.ThrowIfCancellationRequested();
            return new(ComponentState.Invalid, location, "The file is missing, incompatible or failed validation. Check the installation and retry.");
        }
    }

    private static async Task<ComponentCheck> InspectOllamaAsync(string? location, CancellationToken token)
    {
        using var local = new OllamaDescriptionProvider(timeout: TimeSpan.FromSeconds(3));
        var available = new List<LocalModel>();
        foreach (var tag in new[] { OllamaDescriptionProvider.StandardModel, OllamaDescriptionProvider.LightweightModel })
        {
            var result = await local.InspectAsync(tag, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (result is { Status: InferenceStatus.Success, Model: { } model }) available.Add(model);
            if (result.Status is InferenceStatus.ProviderUnavailable or InferenceStatus.Timeout) break;
        }
        if (available.Count == 0)
            return new(location is null ? ComponentState.Missing : ComponentState.Invalid, location,
                "Start your local Ollama service with cloud disabled and an approved Qwen3-VL vision model. Retry to check.");
        var names = available.Select(m => m.Model == OllamaDescriptionProvider.StandardModel ? "Standard 4B" : "Lightweight 2B");
        return new(ComponentState.Validated, location, "Local service responding · " + string.Join(", ", names), available.Min(m => m.StorageBytes));
    }
}
