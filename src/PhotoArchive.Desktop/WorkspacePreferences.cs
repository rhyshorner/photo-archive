using System.Text.Json;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.AiExperiments;

namespace PhotoArchive.Desktop;

internal enum ExperienceMode { Simple, Advanced, Developer }
internal sealed record SetupFolder(string Path, string Name, bool Recursive)
{
    public override string ToString() => $"{Name} · {Path}" + (Recursive ? " · Include subfolders" : "");
}
internal sealed record SetupDraft(SetupFolder[] Folders, string[] Capabilities, bool Discover, int Step = 1,
    Dictionary<string, string>? Staged = null, bool ReadCamera = false, bool FirstSetup = false);
internal sealed record WorkspacePreferences(ExperienceMode Mode = ExperienceMode.Simple, string Theme = "System", bool WelcomeCompleted = false,
    Dictionary<string, string>? Components = null, int HashReaders = 1, int VisualReaders = 1, string? DefaultBackup = null,
    SetupDraft? Draft = null, LocalAiSettings? LocalAi = null, int PhotosPerPage = 30,
    PhotoSort GallerySort = PhotoSort.CaptureDateDescending,
    string[]? Features = null, ProcessingPreset? PreferredPreset = null, JobKind[]? CustomOperations = null)
{
    public static readonly IReadOnlyDictionary<string, string> ComponentNames = new Dictionary<string, string>
    {
        ["PHOTOARCHIVE_EXIFTOOL"] = "ExifTool executable", ["PHOTOARCHIVE_CLIP_MODEL"] = "Local CLIP model folder",
        ["PHOTOARCHIVE_OCR_DATA"] = "Local OCR data folder", ["PHOTOARCHIVE_FACE_MODEL"] = "YuNet detector file", ["PHOTOARCHIVE_FACIAL_MODEL"] = "SFace embedding file",
        ["PHOTOARCHIVE_GEO_PACK"] = "Worldwide offline geography pack", ["PHOTOARCHIVE_AU_GEO_PACK"] = "Australian offline geography pack"
    };
    public static WorkspacePreferences Active { get; private set; } = new();
    public static bool FirstLaunch { get; private set; }
    private static readonly HashSet<string> AppliedVariables = new(StringComparer.Ordinal);
    public static bool IsEnvironmentOverride(string key) => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(key)) && !AppliedVariables.Contains(key);
    private static string FilePath(string workspace) => Path.Combine(ArchivePaths.NormalizeRoot(workspace), "workspace-settings.json");
    private static void CheckPath(string path)
    {
        for (DirectoryInfo? parent = new(Path.GetDirectoryName(path)!); parent is not null; parent = parent.Parent)
            if (parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) != 0) throw new InventoryPolicyException("Settings folder is redirected.");
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new InventoryPolicyException("Settings file is redirected.");
    }
    public static WorkspacePreferences Load(string workspace)
    {
        try
        {
            var path = FilePath(workspace); CheckPath(path);
            FirstLaunch = !File.Exists(path) && !File.Exists(Path.Combine(Path.GetDirectoryName(path)!, "catalogue.sqlite"));
            if (!File.Exists(path) || new FileInfo(path).Length > 64 * 1024) return Active = new();
            var value = JsonSerializer.Deserialize<WorkspacePreferences>(File.ReadAllText(path));
            Active = value is null || !Enum.IsDefined(value.Mode) || value.Theme is not ("System" or "Light" or "Dark") || value.HashReaders is < 1 or > 4 || value.VisualReaders is < 1 or > 2 ? new() : value;
            return Active;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InventoryPolicyException or ArgumentException) { return Active = new(); }
    }
    public static void ApplyEnvironment(WorkspacePreferences value)
    {
        foreach (var key in ComponentNames.Keys)
            if (Environment.GetEnvironmentVariable(key) is null && value.Components?.TryGetValue(key, out var path) == true && !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path)) { Environment.SetEnvironmentVariable(key, path); AppliedVariables.Add(key); }
        if (Environment.GetEnvironmentVariable("PHOTOARCHIVE_HASH_CONCURRENCY") is null) { Environment.SetEnvironmentVariable("PHOTOARCHIVE_HASH_CONCURRENCY", value.HashReaders.ToString()); AppliedVariables.Add("PHOTOARCHIVE_HASH_CONCURRENCY"); }
        if (Environment.GetEnvironmentVariable("PHOTOARCHIVE_VISUAL_CONCURRENCY") is null) { Environment.SetEnvironmentVariable("PHOTOARCHIVE_VISUAL_CONCURRENCY", value.VisualReaders.ToString()); AppliedVariables.Add("PHOTOARCHIVE_VISUAL_CONCURRENCY"); }
    }
    public static void ApplyComponents(Dictionary<string, string> paths)
    {
        foreach (var (key, path) in paths)
        {
            Environment.SetEnvironmentVariable(key, path.Length == 0 ? null : path);
            AppliedVariables.Add(key);
        }
    }

    public static void Save(string workspace, WorkspacePreferences value)
    {
        var path = FilePath(workspace); CheckPath(path);
        if (!Directory.Exists(workspace)) throw new InventoryPolicyException("Open a valid workspace before saving settings.");
        var stage = Path.Combine(workspace, "settings-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value, new JsonSerializerOptions { WriteIndented = true });
                if (stream.Length > 64 * 1024) throw new InventoryPolicyException("Settings are too large. Add fewer folders at a time.");
                stream.Flush(true);
            }
            File.Move(stage, path, overwrite: true);
            Active = value;
        }
        finally { if (File.Exists(stage)) File.Delete(stage); }
    }

    public static bool OpenWorkspace(string path)
    {
        path = ArchivePaths.NormalizeRoot(path);
        if (Environment.ProcessPath is not { } executable || !Path.GetFileName(executable).Equals("PhotoArchive.Desktop.exe", StringComparison.OrdinalIgnoreCase)) return false;
        // Validate the chosen workspace before launching. No archive source is registered or scanned here.
        using (var store = new PhotoArchive.Infrastructure.Inventory.SqliteCatalogue(path, TimeProvider.System)) { }
        var start = new System.Diagnostics.ProcessStartInfo(executable) { UseShellExecute = false };
        start.ArgumentList.Add("--workspace"); start.ArgumentList.Add(path);
        // Component precedence belongs to the destination workspace on a new launch. Remove values installed from this workspace.
        foreach (var key in AppliedVariables) start.Environment.Remove(key);
        return System.Diagnostics.Process.Start(start) is not null;
    }
}
