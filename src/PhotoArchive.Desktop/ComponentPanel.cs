using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.Inventory;
using static PhotoArchive.Infrastructure.AiExperiments.LocalComponents;

namespace PhotoArchive.Desktop;

internal enum ToolGroup { Active, Pending, NeedsSetup }

internal sealed class ComponentPanel : UserControl
{
    internal static readonly (string Name, string Detail, string[] Keys)[] Capabilities =
    [
        ("Read camera information", "Capture dates, camera settings and locations from existing metadata.", [Exif]),
        ("Search for objects or scenes", "Find beaches, animals or birthday cakes using visual search.", [LocalComponents.Clip]),
        ("Read text inside photographs", "Find readable English signs and documents.", [Ocr]),
        ("Generate private descriptions", "Draft captions for your review. Local AI can take considerable time.", [Ollama]),
        ("Find recurring faces", "Find photos that may show the same person. Biometric comparisons stay private and need your review.", [Face, Facial]),
        ("Explore locations and maps", "Explore recorded photo locations. Australian detail is optional.", [Exif, World, Australia]),
        ("Suggest events", "Uses dates and available location information. Review suggestions before confirming an event.", [Exif])
    ];

    internal static string ToolName(string key) => Details[key].Title;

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
    private readonly SetupActivity status = new();
    private readonly TextBlock totals = Label("", "");
    private RuntimeStatus? ai;
    private LocalAiSettings AiSettings => WorkspacePreferences.Active.LocalAi ?? new();
    private readonly Button configure = new() { Content = "Configure verified tools", IsVisible = false };
    private readonly WrapPanel commands = new() { ItemSpacing = 8, LineSpacing = 5 };
    private readonly HashSet<string> trustAgain = [];
    private string? checking;
    public bool Activating { get; private set; }
    private readonly TextBlock hardware = Label("");
    private readonly Button retry = new() { Content = "Check again" };
    private readonly Button cancel = new() { Content = "Cancel", IsVisible = false };
    private readonly Button activate = new() { Content = "Activate saved tools", IsVisible = false };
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
    public Dictionary<string, string> Staged => new(changes);
    public void Restore(Dictionary<string, string>? paths)
    {
        foreach (var (key, path) in paths ?? [])
        {
            if (!WorkspacePreferences.ComponentNames.ContainsKey(key) || WorkspacePreferences.IsEnvironmentOverride(key) ||
                string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) continue;
            changes[key] = path;
            if (key == Exif) trustAgain.Add(key);
        }
    }

    private bool Selected(string key) => key == Ollama ? AiSettings.Model is not null : !string.IsNullOrWhiteSpace(Effective(key));
    private bool Ready(string key) => checks.GetValueOrDefault(key)?.Valid == true && Selected(key);
    public bool HasUnverifiedSelections => keys.Any(k => changes.ContainsKey(k) && !Ready(k));
    public bool CameraReady => Ready(Exif);
    internal bool PendingActivation => keys.Any(k => Ready(k) && NeedsActivation(k) || !Selected(k) && NeedsRestart(k));
    public IEnumerable<string> Group(ToolGroup group) => keys.Where(k =>
        (!Ready(k) || k == Facial && !Ready(Face) ? ToolGroup.NeedsSetup : NeedsActivation(k) ? ToolGroup.Pending : ToolGroup.Active) == group)
        .Select(k => Details[k].Title + (group == ToolGroup.NeedsSetup ? " · " + StateText(k) : ""));
    private string[] selectedFeatures = [];

    internal async Task<bool> ConfirmIncompleteAsync()
    {
        var missing = keys.Where(key => !Ready(key) || key == Facial && !Ready(Face))
            .Select(key => $"{Details[key].Title} · {string.Join(", ", Capabilities.Where(c => c.Keys.Contains(key) && selectedFeatures.Contains(c.Name)).Select(c => c.Name))}")
            .ToArray();
        if (missing.Length == 0) return true;
        return await ConfirmAsync("Component setup is incomplete",
            "These tools still need setup. The corresponding features may be unavailable until you configure them.\n\n" +
            string.Join("\n\n", missing) + "\n\nYou can finish setup later in Components.",
            "Continue anyway", "Go back and finish setup");
    }

    public event Action? Activated;
    public event Action? OpenSetup;
    public event Action? OpenManual;
    public event Action? StateChanged;

    public ComponentPanel(MainWindowViewModel model, bool guided = false)
    {
        this.model = model;
        this.guided = guided;
        var setup = new Button { Content = WorkspacePreferences.Active.Draft is null ? "Guided setup" : "Resume setup", IsVisible = !guided };
        var manual = new Button { Content = "Advanced configuration", IsVisible = !guided };
        commands.Children.AddRange([retry, configure, activate, setup, manual, SetupHelp.Explain("components", SetupHelp.Choices)]);
        activate.Classes.Add("accent");
        var title = Label("Components", "section");
        title.IsVisible = !guided;
        var intro = Label("Start analysis separately in Process photographs.");
        intro.IsVisible = !guided;
        var heading = new StackPanel { Spacing = 6, Children = { title, intro, commands, status, cancel, totals } };
        var body = new StackPanel { Spacing = 12, Margin = new Thickness(0, 8, 10, 8), Children = { rows, new Expander { Header = "About this computer", Content = hardware } } };
        var output = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { heading, output } };
        Grid.SetRow(output, 1);
        Content = layout;
        retry.Click += async (_, _) => await RefreshAsync(keys);
        cancel.Click += (_, _) => operation?.Cancel();
        setup.Click += (_, _) => OpenSetup?.Invoke();
        AttachedToVisualTree += (_, _) => setup.Content = WorkspacePreferences.Active.Draft is null ? "Guided setup" : "Resume setup";
        manual.Click += (_, _) => OpenManual?.Invoke();
        configure.Click += async (_, _) => await RunAsync("Configuring verified tools…", async token =>
        {
            var candidates = checks.Where(p => p.Key != Ollama && p.Value.Valid && !Selected(p.Key) && p.Value.Location is not null)
                .ToDictionary(p => p.Key, p => p.Value.Location!);
            int done = 0;
            foreach (var (key, path) in candidates)
            {
                status.Start("Verifying " + Details[key].Title, done++, candidates.Count);
                var check = await Task.Run(() => InspectAsync(key, path, host, true, token), token);
                checks[key] = check;
                if (!check.Valid) throw new InventoryPolicyException("Files changed. Check again before configuring.");
            }
            token.ThrowIfCancellationRequested();
            if (guided) foreach (var (key, path) in candidates) changes[key] = path;
            else SavePaths(candidates);
            status.Text = SavedMessage;
            if (!guided) await ApplyWhenIdleAsync(token);
        });
        activate.Click += async (_, _) =>
        {
            Activating = true;
            try
            {
                await RunAsync("Activating saved tools…", async _ =>
                {
                    await ActivateAsync(status);
                    status.Text = "Saved changes applied. Review tool status below before processing.";
                });
            }
            finally { Activating = false; }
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
    private string? Effective(string key) => key == Ollama ? AiSettings.Approval?.Executable : WorkspacePreferences.IsEnvironmentOverride(key)
        ? Environment.GetEnvironmentVariable(key) : Saved(key) ?? Environment.GetEnvironmentVariable(key);

    public async Task RefreshAsync(IEnumerable<string>? selected = null, string[]? features = null)
    {
        if (Busy) return;
        keys = (selected ?? Details.Keys).Distinct().ToArray();
        if (features is not null) selectedFeatures = features;
        checks.Clear();
        alternatives.Clear();
        Render(coverage);
        await RunAsync("Checking local installations…", async token =>
        {
            resources = await Task.Run(() => ComputerResources.Read(model.Workspace), token);
            coverage = await Task.Run(Coverage, token);
            foreach (var key in keys)
            {
                token.ThrowIfCancellationRequested();
                checking = key;
                status.Start($"Checking {Details[key].Title}… Controls pause during checks.", checks.Count, keys.Length);
                Render(coverage);
                var path = Effective(key);
                var configured = !string.IsNullOrWhiteSpace(path);
                var candidate = await Task.Run(() => Candidates(key, model.Workspace, AppContext.BaseDirectory)
                    .FirstOrDefault(p => IsFile(key) || key == Ollama ? File.Exists(p) : Directory.Exists(p)), token);
                if (!configured) path = candidate;
                if (key == Ollama)
                {
                    await CheckAiAsync(path, false, token);
                    continue;
                }
                var check = await Task.Run(() => InspectAsync(key, path, host, configured && !trustAgain.Contains(key), token), token);
                token.ThrowIfCancellationRequested();
                if (!configured && Saved(key) is null && key == Ocr && check.Valid && path == EnglishData.Folder(model.Workspace))
                {
                    if (guided) changes[key] = path;
                    else SavePaths(new() { [key] = path });
                }
                if (configured && !check.Valid && candidate is not null && !candidate.Equals(path, StringComparison.OrdinalIgnoreCase))
                    alternatives[key] = candidate;
                checks[key] = check;
            }
            status.Text = keys.Length == 0 ? "Browsing is ready." : "";
            if (!guided) await ApplyWhenIdleAsync(token);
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

    private string SavedMessage => guided ? "Saved when setup finishes." : "Saved.";
    private bool NeedsActivation(string key) => NeedsRestart(key) || !Active(key) && (key != Facial || model.Facial is null);
    private string StateText(string key)
    {
        if (checking == key) return key == Ollama && ai?.State == RuntimeState.Starting ? "Starting" : "Checking";
        if (!checks.ContainsKey(key)) return Busy ? "Waiting to check" : "Check required";
        if (key == Ollama) return ai?.Message ?? "Action required";
        if (!Selected(key) && NeedsRestart(key)) return "Removal awaiting activation";
        var check = checks[key];
        return check.State switch
        {
            ComponentState.Validated when !Selected(key) => "Available · choose Use installed",
            ComponentState.Validated when key == Facial && !Ready(Face) => "Set up face detection too",
            ComponentState.Validated when NeedsActivation(key) => guided ? "Verified · Ready to activate" : "Verified · Awaiting activation",
            ComponentState.Validated => "Ready · Active",
            ComponentState.Unsupported => "Unavailable on this computer",
            ComponentState.NeedsApproval => "Approval required",
            ComponentState.Invalid => "Unavailable · check files",
            _ => Selected(key) ? "Unavailable" : "Action required · choose files in Advanced"
        };
    }

    private static string BrowseLabel(string key) => "Browse for " + WorkspacePreferences.ComponentNames[key];

    private void Render(Dictionary<string, string> coverage)
    {
        if (resources is not null)
        {
            string Size(long? value) => value is null ? "unknown" : $"{value / 1073741824d:F1} GiB";
            hardware.Text = $"{resources.Processors} logical processors · {Size(resources.AvailableMemory)} memory available · {Size(resources.FreeDisk)} free on disk\n" +
                resources.Recommendation(checks.GetValueOrDefault(Ollama)?.Bytes ?? checks.GetValueOrDefault(LocalComponents.Clip)?.Bytes);
        }
        rows.Children.Clear();
        int active = Group(ToolGroup.Active).Count(), pending = Group(ToolGroup.Pending).Count();
        totals.Text = keys.Length == 0 ? "" : $"{active} active · {pending} verified for activation · {keys.Length - active - pending} need setup";
        configure.IsVisible = checks.Any(p => p.Key != Ollama && p.Value.Valid && !Selected(p.Key) && p.Value.Location is not null);
        activate.IsVisible = !guided && PendingActivation;
        foreach (var key in keys)
        {
            var details = Details[key];
            var check = checks.GetValueOrDefault(key);
            var content = new StackPanel { Spacing = 4 };
            var state = StateText(key);
            var (icon, color) = checking == key ? ("", "Checking") : check is null ? ("○", "Muted") :
                Ready(key) && (key != Facial || Ready(Face)) ? ("✓", "Ready") :
                check.State is ComponentState.Invalid or ComponentState.Unsupported || key == Ollama && ai?.State == RuntimeState.Unavailable
                    ? ("×", "Unavailable") : ("!", "Attention");
            var header = Label($"{details.Title}  ·  {icon} {state}", "");
            header.Bind(TextBlock.ForegroundProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Library" + color));
            header.FontWeight = Avalonia.Media.FontWeight.SemiBold;
            AutomationProperties.SetName(header, $"{details.Title} · {state}");
            if (checking == key)
            {
                var spinner = new Avalonia.Controls.Shapes.Ellipse
                {
                    Width = 14, Height = 14, StrokeThickness = 2, StrokeDashArray = [14, 7],
                    Margin = new Thickness(0, 0, 8, 0), RenderTransform = new Avalonia.Media.RotateTransform()
                };
                spinner.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty,
                    new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("LibraryChecking"));
                Animate(spinner, seconds => ((Avalonia.Media.RotateTransform)spinner.RenderTransform!).Angle = seconds * 360);
                DockPanel.SetDock(spinner, Dock.Left);
                content.Children.Add(new DockPanel { Children = { spinner, header } });
            }
            else content.Children.Add(header);
            if (guided && Ready(key) && NeedsActivation(key))
                content.Children.Add(Label("Activates when you finish setup."));
            if (check is not null)
            {
                var actions = new WrapPanel { ItemSpacing = 6, LineSpacing = 4 };
                var info = new StackPanel { Spacing = 6, Children = { Label(details.Instructions), Label(check.Message) } };
                if (coverage.TryGetValue(key, out var processed)) info.Children.Add(Label(processed));
                if (WorkspacePreferences.IsEnvironmentOverride(key)) info.Children.Add(Label("A launch setting controls these files."));
                if (key == Ollama) AddAiActions(actions, info, check.Location);
                if (!WorkspacePreferences.IsEnvironmentOverride(key) && key != Ollama && check.State != ComponentState.Unsupported)
                {
                    if (check.Location is { } candidate && ((!Selected(key) && check.Valid) || check.State == ComponentState.NeedsApproval))
                        actions.Children.Add(ActionButton(check.Valid ? "Use installed" : "Check and use", key, () => SelectAsync(key, candidate)));
                    if (alternatives.TryGetValue(key, out var alternative))
                        actions.Children.Add(ActionButton("Check another installation", key, () => SelectAsync(key, alternative)));
                    var browse = ActionButton(BrowseLabel(key), key, () => PickAsync(key));
                    info.Children.Add(browse);
                    if (key == Ocr)
                    {
                        info.Children.Add(ActionButton("Import English data", key, ImportAsync));
                        if (!check.Valid && !alternatives.ContainsKey(key))
                            actions.Children.Add(ActionButton("Download English data", key, ApproveDownloadAsync));
                    }
                }
                if (check.Bytes is { } bytes) info.Children.Add(Label($"{bytes / 1048576d:N1} MiB on disk"));
                if (check.Location is not null) info.Children.Add(new SelectableTextBlock { Text = check.Location, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
                info.Children.Add(new SelectableTextBlock { Text = details.Notice, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
                info.Children.Add(ActionButton("Copy notice link", key, async () =>
                {
                    if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(details.Notice);
                }));
                if (actions.Children.FirstOrDefault() is Button primary && !Ready(key))
                {
                    primary.Classes.Add("accent");
                    Animate(primary, seconds => primary.Opacity = 0.94 + 0.06 * Math.Cos(seconds * Math.PI));
                }
                var expander = new Avalonia.Controls.Primitives.ToggleButton { Content = "Advanced" };
                info.IsVisible = false;
                expander.IsCheckedChanged += (_, _) => info.IsVisible = expander.IsChecked == true;
                AutomationProperties.SetName(expander, "Advanced · " + details.Title);
                actions.Children.Add(expander);
                content.Children.Add(actions);
                content.Children.Add(info);
            }
            rows.Children.Add(content);
            rows.Children.Add(new Separator());
        }
    }

    private static void Animate(Control control, Action<double> update)
    {
        if (!SetupActivity.MotionEnabled) return;
        var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        var clock = new System.Diagnostics.Stopwatch();
        timer.Tick += (_, _) =>
        {
            if (SetupActivity.MotionEnabled && (control is not Button || control.IsEffectivelyEnabled)) update(clock.Elapsed.TotalSeconds);
            else if (control is Button) control.Opacity = 1;
        };
        control.AttachedToVisualTree += (_, _) => { clock.Restart(); timer.Start(); };
        control.DetachedFromVisualTree += (_, _) => timer.Stop();
    }

    private async Task CheckAiAsync(string? path, bool start, CancellationToken token)
    {
        checking = Ollama;
        ai = await model.LocalAi.CheckAsync(AiSettings, path, start, () =>
        {
            ai = new(RuntimeState.Starting, "Starting Ollama");
            status.Start("Starting local AI…");
            Render(coverage);
        }, token);
        checks[Ollama] = new(ai.Model is not null ? ComponentState.Validated :
            ai.State is RuntimeState.Unavailable or RuntimeState.Failed or RuntimeState.Unresponsive ?
                ComponentState.Invalid : ComponentState.NeedsApproval, path,
            ai.Model is { } local ? $"Ollama {local.RuntimeVersion} · {local.Model} · {local.Revision}" : ai.Message,
            ai.Model?.StorageBytes);
    }

    private void SaveAi(LocalAiSettings settings)
    {
        WorkspacePreferences.Save(model.Workspace, WorkspacePreferences.Active with { LocalAi = settings });
    }

    private void AddAiActions(WrapPanel actions, StackPanel info, string? path)
    {
        var settings = AiSettings;
        var choices = new ComboBox
        {
            ItemsSource = new[] { "Choose a model", "Qwen3-VL 4B", "Qwen3-VL 2B" },
            SelectedIndex = settings.Model switch
            {
                OllamaDescriptionProvider.StandardModel => 1,
                OllamaDescriptionProvider.LightweightModel => 2,
                _ => 0
            }
        };
        AutomationProperties.SetName(choices, "Local description model");
        choices.SelectionChanged += async (_, _) =>
        {
            if (Busy || choices.SelectedIndex < 0) return;
            await RunAsync("Checking model…", async token =>
            {
                SaveAi(settings with { Model = choices.SelectedIndex switch
                {
                    1 => OllamaDescriptionProvider.StandardModel,
                    2 => OllamaDescriptionProvider.LightweightModel,
                    _ => null
                }});
                await CheckAiAsync(path, false, token);
                status.Text = "";
            });
        };
        info.Children.Add(choices);
        if (ai?.State is RuntimeState.Stopped or RuntimeState.Failed or RuntimeState.Unavailable)
        {
            var start = ActionButton("Start local AI", Ollama, () => StartAiAsync(path));
            start.Classes.Add("accent");
            actions.Children.Add(start);
        }
        info.Children.Add(ActionButton("Reconnect", Ollama, () => RefreshAsync(keys)));
        if (settings.Approval is { } approved)
        {
            var automatic = new CheckBox { Content = "Start automatically when descriptions are requested", IsChecked = settings.AutoStart };
            automatic.IsCheckedChanged += async (_, _) =>
            {
                if (Busy) return;
                await RunAsync("Saving preference…", _ =>
                {
                    SaveAi(settings with { AutoStart = automatic.IsChecked == true });
                    status.Text = "Startup preference saved.";
                    return Task.CompletedTask;
                });
            };
            info.Children.Add(automatic);
            info.Children.Add(Label($"Approved model folder · {approved.Models}\nSHA-256 · {approved.Digest}"));
        }
        info.Children.Add(ActionButton("Choose Ollama installation", Ollama, () => StartAiAsync(null)));
        if (ai?.State == RuntimeState.Running && ai.Model is null)
            info.Children.Add(Label("Choose an installed vision model. Model installation requires separate approval."));
    }

    private async Task StartAiAsync(string? path)
    {
        var settings = AiSettings;
        if (settings.Approval is null || path != settings.Approval.Executable)
        {
            var picker = TopLevel.GetTopLevel(this)!.StorageProvider;
            if (!File.Exists(path))
                path = (await picker.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "Choose trusted ollama.exe",
                    FileTypeFilter = [new FilePickerFileType("Ollama") { Patterns = ["ollama.exe"] }]
                })).FirstOrDefault()?.TryGetLocalPath();
            if (path is null) return;
            var models = (await picker.OpenFolderPickerAsync(new FolderPickerOpenOptions
                { Title = "Choose the existing local model folder" })).FirstOrDefault()?.TryGetLocalPath();
            if (models is null) return;
            var approved = await Task.Run(() => LocalAiRuntime.InspectFiles(path, models));
            if (!await ConfirmAsync("Trust local AI", $"Only approve a trusted Ollama installation. PhotoArchive will run this executable on 127.0.0.1 with cloud disabled.\n\n{path}\n{models}\nSHA-256 · {approved.Digest}", "Approve and start")) return;
            settings = settings with { Approval = approved, AutoStart = false };
        }
        await RunAsync("Checking local AI…", async token =>
        {
            if (model.Descriptions is SqliteCatalogue store && store.GetOverview().ActiveJobs != 0)
                throw new InventoryPolicyException("Finish active jobs before changing or starting the runtime.");
            SaveAi(settings);
            await CheckAiAsync(path, true, token);
            status.Text = ai!.Message;
        });
    }

    private async Task ApplyWhenIdleAsync(CancellationToken token)
    {
        if (!PendingActivation) return;
        if (model.Descriptions is not SqliteCatalogue store || await Task.Run(() => store.GetOverview().ActiveJobs, token) > 0)
        {
            status.Text = "Saved · finish active jobs, then check again.";
            return;
        }
        token.ThrowIfCancellationRequested();
        Activating = true;
        cancel.IsVisible = false;
        StateChanged?.Invoke();
        try
        {
            await ActivateAsync(status);
            coverage = await Task.Run(Coverage);
            status.Text = "Components ready.";
        }
        finally { Activating = false; }
    }

    private Button ActionButton(string title, string key, Func<Task> action)
    {
        var button = new Button { Content = title };
        AutomationProperties.SetName(button, $"{title} · {Details[key].Title}");
        button.Click += async (_, _) =>
        {
            if (Busy) return;
            try { await action(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or ArgumentException)
            { status.Text = "Could not open or copy these details. Check access and try again."; }
        };
        return button;
    }

    private async Task RunAsync(string message, Func<CancellationToken, Task> action)
    {
        if (Busy) return;
        using var request = new CancellationTokenSource();
        operation = request;
        commands.IsEnabled = rows.IsEnabled = false;
        cancel.IsVisible = !Activating;
        status.Start(message);
        StateChanged?.Invoke();
        try { await action(request.Token); }
        catch (OperationCanceledException) { status.Text = request.IsCancellationRequested ? "Cancelled. Saved settings are unchanged." : "The check timed out. Retry or use a local file."; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InventoryPolicyException or HttpRequestException or ArgumentException or Microsoft.Data.Sqlite.SqliteException)
        {
            status.Text = ex is InvalidDataException or InventoryPolicyException ? ex.Message : "Could not complete the check. Verify the local files or connection and try again.";
        }
        finally
        {
            operation = null;
            cancel.IsVisible = false;
            checking = null;
            status.Stop();
            commands.IsEnabled = rows.IsEnabled = true;
            Render(coverage);
            StateChanged?.Invoke();
        }
    }

    private async Task PickAsync(string key)
    {
        var storage = TopLevel.GetTopLevel(this)!.StorageProvider;
        var label = BrowseLabel(key);
        var path = IsFile(key)
            ? (await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = label })).FirstOrDefault()?.TryGetLocalPath()
            : (await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = label })).FirstOrDefault()?.TryGetLocalPath();
        if (path is not null) await SelectAsync(key, path);
    }

    private async Task SelectAsync(string key, string path)
    {
        if (key == Exif && !await ConfirmAsync("Check ExifTool", "Only continue if you trust this installation. PhotoArchive will run its version check.\n" + path, "Run version check")) return;
        await RunAsync("Verifying " + Details[key].Title + "…", token => ValidateAsync(key, path, token));
    }

    private async Task ValidateAsync(string key, string path, CancellationToken token)
    {
        checking = key;
        Render(coverage);
        var check = await Task.Run(() => InspectAsync(key, path, host, true, token), token);
        token.ThrowIfCancellationRequested();
        if (!check.Valid)
        {
            if (!Selected(key)) checks[key] = check;
            status.Text = check.Message + " Your previous configuration is unchanged.";
            return;
        }
        if (!guided) SavePaths(new Dictionary<string, string> { [key] = path });
        else changes[key] = path;
        trustAgain.Remove(key);
        alternatives.Remove(key);
        checks[key] = check;
        status.Text = SavedMessage;
        if (!guided) await ApplyWhenIdleAsync(token);
    }

    public async Task ActivateAsync(SetupActivity activity)
    {
        var selected = keys.Where(k => k != Ollama && !WorkspacePreferences.IsEnvironmentOverride(k) &&
            (Ready(k) && NeedsActivation(k) || !Selected(k) && NeedsRestart(k))).ToArray();
        var updates = new Dictionary<string, string>();
        foreach (var key in selected)
        {
            activity.Start("Verifying " + Details[key].Title, updates.Count, selected.Length);
            var path = Effective(key) ?? "";
            if (path.Length != 0)
            {
                var check = await Task.Run(() => InspectAsync(key, path, host, true, default));
                checks[key] = check;
                if (!check.Valid) throw new InventoryPolicyException(Details[key].Title + " changed. Check the files and try again.");
            }
            updates[key] = path;
        }
        var staged = changes.Where(p => keys.Contains(p.Key) && Ready(p.Key)).ToDictionary();
        if (staged.Count > 0)
        {
            SavePaths(staged);
            foreach (var key in staged.Keys) changes.Remove(key);
        }
        if (updates.Count == 0) return;
        activity.Start("Activating verified tools… Keep this window open.");
        if (model.Activate is null) throw new InventoryPolicyException("Check the workspace and retry.");
        try { await model.Activate(updates); }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or System.ComponentModel.Win32Exception or Microsoft.ML.OnnxRuntime.OnnxRuntimeException or DllNotFoundException or BadImageFormatException or TypeInitializationException)
        { throw new InventoryPolicyException("Tools could not start. Check saved files in Components and retry."); }
        Activated?.Invoke();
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
            if (Busy && !token.IsCancellationRequested) status.Start("English data · bytes", bytes, EnglishData.Bytes);
        });
        var folder = file is null
            ? await EnglishData.DownloadAsync(model.Workspace, true, progress, token)
            : await EnglishData.ImportAsync(model.Workspace, file, progress, token);
        await ValidateAsync(Ocr, folder, token);
    });

    private async Task<bool> ConfirmAsync(string title, string message, string approval, string? safeAction = null)
    {
        var owner = (Window)TopLevel.GetTopLevel(this)!;
        var dialog = new Window { Title = title, Width = 560, Height = 450, MinWidth = 390, MinHeight = 300, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var cancelButton = new Button { Content = safeAction ?? "Cancel", IsCancel = true, IsDefault = safeAction is not null };
        var approveButton = new Button { Content = approval };
        (safeAction is null ? approveButton : cancelButton).Classes.Add("accent");
        cancelButton.Click += (_, _) => dialog.Close(false);
        approveButton.Click += (_, _) => dialog.Close(true);
        var buttons = new WrapPanel { ItemSpacing = 10, Children = { cancelButton, approveButton } };
        var body = new DockPanel { Margin = new Thickness(18), Children = { buttons,
            new ScrollViewer { Content = new StackPanel { Spacing = 12, Children = { Label(title, "section"), new SelectableTextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) } } } } } };
        DockPanel.SetDock(buttons, Dock.Bottom);
        dialog.Content = body;
        dialog.Opened += (_, _) => cancelButton.Focus();
        return await dialog.ShowDialog<bool>(owner);
    }
}
