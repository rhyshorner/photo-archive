using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Data;
using Avalonia.Platform.Storage;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.Inventory;
using static PhotoArchive.Infrastructure.AiExperiments.LocalComponents;

namespace PhotoArchive.Desktop;

internal sealed class ComponentPanel : UserControl
{
    internal static readonly (string Name, string Detail, string[] Keys)[] Capabilities =
    [
        ("Read camera information", "Capture dates, camera settings and locations from existing metadata.", [Exif]),
        ("Search for objects or scenes", "Use a local visual model, then process the photographs to search.", [LocalComponents.Clip]),
        ("Read text inside photographs", "The included text reader needs English language data.", [Ocr]),
        ("Generate private descriptions", "Requires a running local Ollama service and an approved vision model. Processing takes extra time.", [Ollama]),
        ("Find recurring faces", "Needs both face tools. Suggestions require your review. Face data stays private.", [Face, Facial]),
        ("Explore locations and maps", "Read camera locations first. The Australian pack adds regional detail.", [Exif, World, Australia]),
        ("Suggest events", "Uses dates and available location information. Review suggestions before confirming an event.", [Exif])
    ];

    private static readonly Dictionary<string, (string Title, string Instructions, string Notice)> Details = new()
    {
        [Exif] = ("Camera information", "Choose a trusted ExifTool 13.66 installation with its supporting files. Checking runs the executable with a version request.", "https://exiftool.org/"),
        [Ocr] = ("Text recognition", "Choose an existing English data folder or import the approved eng.traineddata file. The reader is included.", EnglishData.Licence),
        [LocalComponents.Clip] = ("Visual search", "Choose the approved CLIP folder with both quantised models, vocabulary and merges. Only the checked revision will work.", "https://huggingface.co/Xenova/clip-vit-base-patch32/tree/" + ClipSemanticProvider.Revision),
        [Face] = ("Face detection", "Select your approved YuNet file. This detects faces for review.", "https://github.com/opencv/opencv_zoo/blob/" + YuNetFaceProvider.Revision + "/models/face_detection_yunet/LICENSE"),
        [Facial] = ("Recurring faces", "Select your approved SFace file. You also need face detection and a separate processing run.", "https://github.com/opencv/opencv_zoo/blob/" + YuNetFaceProvider.Revision + "/models/face_recognition_sface/LICENSE"),
        [World] = ("Worldwide maps", "Choose a prepared worldwide pack with its active manifest. Natural Earth and GeoNames data.", "https://www.geonames.org/export/"),
        [Australia] = ("Australian places", "Choose a prepared Australian pack. Geoscape Administrative Boundaries, CC BY 4.0.", "https://creativecommons.org/licenses/by/4.0/"),
        [Ollama] = ("Private descriptions", "Start your trusted local Ollama service with cloud disabled. Use an approved Qwen3-VL 4B or 2B model in its existing store. PhotoArchive checks only the local service.", "https://docs.ollama.com/windows")
    };

    private readonly MainWindowViewModel model;
    private readonly StackPanel rows = new() { Spacing = 10 };
    private readonly TextBlock status = Label("");
    private readonly TextBlock hardware = Label("");
    private readonly Button retry = new() { Content = "Check again" };
    private readonly Button cancel = new() { Content = "Cancel", IsVisible = false };
    private readonly Button reopen = new() { Content = "Reopen workspace", IsVisible = false };
    private readonly Dictionary<string, ComponentCheck> checks = [];
    private readonly Dictionary<string, string> alternatives = [];
    private Dictionary<string, string> coverage = [];
    private readonly Dictionary<string, string> changes = [];
    private readonly string host = Path.Combine(AppContext.BaseDirectory, "PhotoArchive.Desktop.exe");
    private CancellationTokenSource? operation;
    private ComputerResources? resources;
    private string[] keys = [];
    private readonly bool guided;
    public bool Busy => operation is not null;
    public string Summary => string.Join("\n", checks.Select(item => Details[item.Key].Title + " · " + StateText(item.Key, item.Value)));
    public bool PendingRestart => checks.Any(item => item.Value.Valid && NeedsRestart(item.Key));
    public bool CameraReady => checks.GetValueOrDefault(Exif)?.Valid == true && !NeedsRestart(Exif) && !string.IsNullOrEmpty(Effective(Exif));
    public event Action? OpenSetup;
    public event Action? OpenManual;
    public event Action? StateChanged;

    public ComponentPanel(MainWindowViewModel model, bool guided = false)
    {
        this.model = model;
        this.guided = guided;
        var setup = new Button { Content = WorkspacePreferences.Active.Draft is null ? "Guided setup" : "Resume setup", IsVisible = !guided };
        var manual = new Button { Content = "Advanced configuration", IsVisible = !guided };
        var tools = new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Children = { retry, cancel, reopen, setup, manual } };
        var title = Label("Components", "section");
        title.IsVisible = !guided;
        var intro = Label("Browsing, organising and finding duplicates work locally with the included tools. Optional features need separate processing.");
        var heading = new StackPanel { Spacing = 8, Children = { title, intro, tools, status } };
        var body = new StackPanel { Spacing = 12, Margin = new Thickness(0, 8, 10, 8), Children = { hardware, rows } };
        var output = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { heading, output } };
        Grid.SetRow(output, 1);
        Content = layout;
        retry.Click += async (_, _) => await RefreshAsync(keys);
        cancel.Click += (_, _) => operation?.Cancel();
        setup.Click += (_, _) => OpenSetup?.Invoke();
        AttachedToVisualTree += (_, _) => setup.Content = WorkspacePreferences.Active.Draft is null ? "Guided setup" : "Resume setup";
        manual.Click += (_, _) => OpenManual?.Invoke();
        reopen.Click += (_, _) =>
        {
            try
            {
                if (WorkspacePreferences.OpenWorkspace(model.Workspace))
                    status.Text = "A new window is opening with your saved configuration. Close this window when ready.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException or System.ComponentModel.Win32Exception)
            { status.Text = "Could not reopen the workspace. Restart PhotoArchive to apply your settings."; }
        };
        DetachedFromVisualTree += (_, _) => operation?.Cancel();
    }

    private static TextBlock Label(string text, string style = "muted")
    {
        var label = new TextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        if (style.Length > 0) label.Classes.Add(style);
        return label;
    }

    private string? Saved(string key) => changes.GetValueOrDefault(key) ?? WorkspacePreferences.Active.Components?.GetValueOrDefault(key);
    private string? Effective(string key) => WorkspacePreferences.IsEnvironmentOverride(key)
        ? Environment.GetEnvironmentVariable(key) : Saved(key) ?? Environment.GetEnvironmentVariable(key);

    public async Task RefreshAsync(IEnumerable<string>? selected = null)
    {
        if (Busy) return;
        keys = (selected ?? Details.Keys).Distinct().ToArray();
        checks.Clear();
        alternatives.Clear();
        rows.Children.Clear();
        await RunAsync("Checking local installations…", async token =>
        {
            resources = await Task.Run(() => ComputerResources.Read(model.Workspace), token);
            coverage = await Task.Run(Coverage, token);
            foreach (var key in keys)
            {
                token.ThrowIfCancellationRequested();
                status.Text = "Checking " + Details[key].Title.ToLowerInvariant() + "…";
                var path = Effective(key);
                var configured = !string.IsNullOrWhiteSpace(path);
                var candidate = await Task.Run(() => Candidates(key, model.Workspace, AppContext.BaseDirectory)
                    .FirstOrDefault(p => IsFile(key) || key == Ollama ? File.Exists(p) : Directory.Exists(p)), token);
                if (!configured) path = candidate;
                var check = await Task.Run(() => InspectAsync(key, path, host, configured, token), token);
                token.ThrowIfCancellationRequested();
                if (configured && !check.Valid && candidate is not null && !candidate.Equals(path, StringComparison.OrdinalIgnoreCase))
                    alternatives[key] = candidate;
                checks[key] = check;
                Render(coverage);
            }
            status.Text = keys.Length == 0 ? "Browsing is ready. No optional components selected." : "Local checks complete. Choose only the tools you want to use.";
            Render(coverage);
        });
    }

    private Dictionary<string, string> Coverage()
    {
        var result = new Dictionary<string, string>();
        if (model.Descriptions is not SqliteCatalogue store || store.GetOverview().Candidates == 0) return result;
        if (keys.Contains(Exif))
        {
            var counts = store.MetadataCounts();
            result[Exif] = $"Camera information · {counts.Complete + counts.Partial:N0} read, {counts.Pending:N0} waiting";
        }
        if (keys.Contains(Ocr))
        {
            var counts = store.OcrCounts();
            result[Ocr] = $"Text · {counts.Complete + counts.NoText:N0} checked, {counts.Pending:N0} waiting";
        }
        if (keys.Contains(LocalComponents.Clip) && model.Semantic is { } semantic)
            result[LocalComponents.Clip] = $"Visual search · {store.CurrentSemanticCount(semantic.Space):N0} indexed";
        return result;
    }

    private bool Active(string key) => Active(model, key);

    internal static bool Active(MainWindowViewModel model, string key) => key switch
    {
        LocalComponents.Clip => model.Semantic is not null,
        Ocr => model.Ocr is not null,
        Face => model.Faces is not null,
        Facial => model.Facial is not null && model.Faces is not null,
        World or Australia => model.Geocoder?.Availability.Components?.ElementAtOrDefault(key == World ? 0 : 1)?.Available == true,
        _ => true
    };

    private bool NeedsRestart(string key) => NeedsRestart(key, Effective(key));

    internal static bool NeedsRestart(string key, string? path) => key != Ollama &&
        !string.Equals(path ?? "", Environment.GetEnvironmentVariable(key) ?? "", StringComparison.OrdinalIgnoreCase);

    internal static string? ConfiguredPath(string key) => WorkspacePreferences.IsEnvironmentOverride(key)
        ? Environment.GetEnvironmentVariable(key)
        : WorkspacePreferences.Active.Components?.GetValueOrDefault(key) ?? Environment.GetEnvironmentVariable(key);

    private string StateText(string key, ComponentCheck check) => check.State switch
    {
        ComponentState.Validated when key == Ollama => "Local service available",
        ComponentState.Validated when string.IsNullOrWhiteSpace(Effective(key)) => "Installed · available to configure",
        ComponentState.Validated when NeedsRestart(key) => guided ? "Selected · activates after reopening" : "Saved · reopen to activate",
        ComponentState.Validated when !Active(key) => "Validated · check prerequisites and reopen",
        ComponentState.Validated => "Available and working",
        ComponentState.Invalid when !string.IsNullOrWhiteSpace(Effective(key)) => "Configured · validation failed",
        ComponentState.Invalid => "Unavailable",
        ComponentState.Unsupported => "Unsupported",
        ComponentState.NeedsApproval => "Found · check before use",
        _ => "Optional · missing"
    };

    private void Render(Dictionary<string, string> coverage)
    {
        if (resources is not null)
        {
            string Size(long? value) => value is null ? "unknown" : $"{value / 1073741824d:F1} GiB";
            hardware.Text = $"{resources.Processors} logical processors · {Size(resources.AvailableMemory)} RAM available · {Size(resources.FreeDisk)} free on workspace drive\n" +
                resources.Recommendation(checks.GetValueOrDefault(Ollama)?.Bytes ?? checks.GetValueOrDefault(LocalComponents.Clip)?.Bytes);
        }
        rows.Children.Clear();
        reopen.IsVisible = false;
        foreach (var (key, check) in checks)
        {
            var details = Details[key];
            var configured = !string.IsNullOrWhiteSpace(Effective(key));
            var overrideActive = WorkspacePreferences.IsEnvironmentOverride(key);
            var state = StateText(key, check);
            var header = Label(details.Title, "");
            header.FontWeight = Avalonia.Media.FontWeight.SemiBold;
            var indicator = Label(state, "");
            indicator[!TextBlock.ForegroundProperty] = this.GetResourceObservable("LibraryAccent").ToBinding();
            var content = new StackPanel { Spacing = 5, Children = { header, indicator, Label(check.Message) } };
            if (check.Bytes is { } bytes)
                content.Children.Add(Label($"{bytes / 1048576d:N1} MiB on disk" + (key is LocalComponents.Clip or Ollama ? " · Runtime memory varies with the model and workload." : "")));
            if (coverage.TryGetValue(key, out var processed)) content.Children.Add(Label(processed));
            else if (model.Overview.Candidates == 0) content.Children.Add(Label("No photographs processed yet."));
            else content.Children.Add(Label("Check Jobs for processing results."));
            if (overrideActive) content.Children.Add(Label("A launch setting controls this tool. Change it before selecting a different installation."));
            if (NeedsRestart(key) && !guided && check.Valid) reopen.IsVisible = true;
            var actions = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
            if (!overrideActive && key != Ollama && check.State != ComponentState.Unsupported)
            {
                if (!configured && check.Location is { } candidate && (check.Valid || check.State == ComponentState.NeedsApproval))
                    actions.Children.Add(ActionButton(check.Valid ? "Use installed" : "Check and use", key, () => SelectAsync(key, candidate)));
                if (alternatives.TryGetValue(key, out var alternative))
                    actions.Children.Add(ActionButton("Check another installation", key, () => SelectAsync(key, alternative)));
                actions.Children.Add(ActionButton("Choose location", key, () => PickAsync(key)));
                if (key == Ocr)
                {
                    actions.Children.Add(ActionButton("Import English data", key, ImportAsync));
                    if (!check.Valid && !alternatives.ContainsKey(key))
                        actions.Children.Add(ActionButton("Download English data", key, ApproveDownloadAsync));
                }
            }
            content.Children.Add(actions);
            var path = check.Location is null ? "No location selected" :
                (check.Location == EnglishData.Folder(model.Workspace) ? "PhotoArchive managed" : "Externally managed") + "\n" + check.Location;
            var copy = new Button { Content = "Copy notice link" };
            copy.Click += async (_, _) =>
            {
                if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                {
                    await clipboard.SetTextAsync(details.Notice);
                    status.Text = "Notice link copied.";
                }
            };
            var info = new StackPanel { Spacing = 6, Children = { Label(details.Instructions), Label(path), copy,
                new SelectableTextBlock { Text = details.Notice, TextWrapping = Avalonia.Media.TextWrapping.Wrap } } };
            content.Children.Add(new Expander { Header = "Location, setup and notices", Content = info, IsExpanded = false });
            rows.Children.Add(new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 8, 0, 14),
                Child = content, [!Border.BorderBrushProperty] = this.GetResourceObservable("LibraryLine").ToBinding() });
        }
    }

    private Button ActionButton(string title, string key, Func<Task> action)
    {
        var button = new Button { Content = title };
        AutomationProperties.SetName(button, $"{title} · {Details[key].Title}");
        button.Click += async (_, _) =>
        {
            if (!Busy) await action();
        };
        return button;
    }

    private async Task RunAsync(string message, Func<CancellationToken, Task> action)
    {
        if (Busy) return;
        using var request = new CancellationTokenSource();
        operation = request;
        retry.IsEnabled = rows.IsEnabled = false;
        cancel.IsVisible = true;
        status.Text = message;
        StateChanged?.Invoke();
        try { await action(request.Token); }
        catch (OperationCanceledException) { status.Text = request.IsCancellationRequested ? "Cancelled. Saved settings are unchanged." : "The check timed out. Retry or use a local file."; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InventoryPolicyException or HttpRequestException or ArgumentException or Microsoft.Data.Sqlite.SqliteException)
        {
            status.Text = ex is InvalidDataException ? ex.Message : "Could not complete the check. Verify the local files or connection and try again.";
        }
        finally
        {
            operation = null;
            cancel.IsVisible = false;
            retry.IsEnabled = rows.IsEnabled = true;
            StateChanged?.Invoke();
        }
    }

    private async Task PickAsync(string key)
    {
        var storage = TopLevel.GetTopLevel(this)!.StorageProvider;
        var label = WorkspacePreferences.ComponentNames[key];
        var path = IsFile(key)
            ? (await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = label })).FirstOrDefault()?.TryGetLocalPath()
            : (await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = label })).FirstOrDefault()?.TryGetLocalPath();
        if (path is not null) await SelectAsync(key, path);
    }

    private async Task SelectAsync(string key, string path)
    {
        if (key == Exif && !await ConfirmAsync("Check ExifTool", "Only continue if you trust this installation. PhotoArchive will run its version check.\n" + path, "Run version check")) return;
        await RunAsync("Validating local installation…", token => ValidateAsync(key, path, token));
    }

    private async Task ValidateAsync(string key, string path, CancellationToken token)
    {
        var check = await Task.Run(() => InspectAsync(key, path, host, true, token), token);
        token.ThrowIfCancellationRequested();
        if (!check.Valid)
        {
            status.Text = check.Message + " Your previous configuration is unchanged.";
            return;
        }
        if (!guided) SavePaths(new Dictionary<string, string> { [key] = path });
        else changes[key] = path;
        alternatives.Remove(key);
        checks[key] = check;
        status.Text = guided ? "Ready to save at the end of setup." : "Saved. Reopen this workspace to activate the tool.";
        Render(coverage);
    }

    public void SaveChanges()
    {
        if (changes.Count == 0) return;
        SavePaths(changes);
        changes.Clear();
    }

    private void SavePaths(Dictionary<string, string> updates)
    {
        var current = WorkspacePreferences.Active;
        var paths = new Dictionary<string, string>(current.Components ?? []);
        foreach (var (key, path) in updates) paths[key] = path;
        WorkspacePreferences.Save(model.Workspace, current with { Components = paths });
    }

    private async Task ImportAsync()
    {
        var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose the English data file",
            FileTypeFilter = [new FilePickerFileType("English language data") { Patterns = ["eng.traineddata"] }]
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } file) await AcquireAsync(file);
    }

    private async Task ApproveDownloadAsync()
    {
        var message = $"English text recognition · Tesseract tessdata_fast\n{EnglishData.Bytes:N0} bytes · Apache 2.0\n" +
            $"Download one data file from GitHub to this workspace. The request sends no photographs or catalogue information.\n\n{EnglishData.Url}\n\n" +
            $"Licence\n{EnglishData.Licence}\n\nSHA-256\n{TesseractOcrProvider.EnglishDigest}";
        if (await ConfirmAsync("Download English data", message, "Approve download")) await AcquireAsync(null);
    }

    private Task AcquireAsync(string? file) => RunAsync("Preparing English data…", async token =>
    {
        if (resources?.FreeDisk is long free && free < EnglishData.Bytes) throw new InvalidDataException("The workspace drive needs at least 4,113,088 free bytes.");
        var progress = new Progress<int>(bytes =>
        {
            if (Busy && !token.IsCancellationRequested) status.Text = $"English data · {bytes * 100 / EnglishData.Bytes}%";
        });
        var folder = file is null
            ? await EnglishData.DownloadAsync(model.Workspace, true, progress, token)
            : await EnglishData.ImportAsync(model.Workspace, file, progress, token);
        await ValidateAsync(Ocr, folder, token);
    });

    private async Task<bool> ConfirmAsync(string title, string message, string approval)
    {
        var owner = (Window)TopLevel.GetTopLevel(this)!;
        var dialog = new Window { Title = title, Width = 560, Height = 450, MinWidth = 390, MinHeight = 300, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var cancelButton = new Button { Content = "Cancel", IsCancel = true };
        var approveButton = new Button { Content = approval };
        approveButton.Classes.Add("accent");
        cancelButton.Click += (_, _) => dialog.Close(false);
        approveButton.Click += (_, _) => dialog.Close(true);
        var buttons = new WrapPanel { ItemSpacing = 10, Children = { cancelButton, approveButton } };
        var body = new DockPanel { Margin = new Thickness(18), Children = { buttons,
            new ScrollViewer { Content = new SelectableTextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) } } } };
        DockPanel.SetDock(buttons, Dock.Bottom);
        dialog.Content = body;
        dialog.Opened += (_, _) => cancelButton.Focus();
        return await dialog.ShowDialog<bool>(owner);
    }
}
