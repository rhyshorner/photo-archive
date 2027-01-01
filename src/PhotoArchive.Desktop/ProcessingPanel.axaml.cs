using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.Inventory;
using static PhotoArchive.Infrastructure.AiExperiments.LocalComponents;

namespace PhotoArchive.Desktop;

internal sealed partial class ProcessingPanel : UserControl
{
    private static readonly Dictionary<JobKind, (string Name, string Detail, string? Key)> Options = new()
    {
        [JobKind.Inventory] = ("Discover photographs", "Find new and changed photographs", null),
        [JobKind.Metadata] = ("Read photograph information", "Read dates, camera details and recorded locations", Exif),
        [JobKind.Binary] = ("Find identical photographs", "Compare file contents for exact duplicates", null),
        [JobKind.Visual] = ("Find similar photographs", "Compare appearance and find visual matches", null),
        [JobKind.Semantic] = ("Search by visual meaning", "Find objects, scenes and activities", LocalComponents.Clip),
        [JobKind.Ocr] = ("Read text in photographs", "Make visible English text searchable", Ocr),
        [JobKind.GeographicEnrichment] = ("Explore locations", "Resolve recorded GPS using offline maps", World),
        [JobKind.SavedPlaces] = ("Match saved places", "Compare recorded GPS with your saved places", null),
        [JobKind.TemporalLocation] = ("Suggest locations", "Use nearby photographs with reliable location evidence", null),
        [JobKind.FaceDetection] = ("Detect faces", "Locate faces for private review", Face),
        [JobKind.FacialEmbeddings] = ("Compare faces", "Prepare private face comparisons on this computer", Facial),
        [JobKind.RecurringPeople] = ("Find suggested people", "Group recurring faces for your review", null),
        [JobKind.Description] = ("Generate private descriptions", "Describe photographs with a local AI model", Ollama),
        [JobKind.EventDiscovery] = ("Suggest events", "Group photographs using recorded dates and other evidence", null)
    };

    internal static string NameOf(JobKind kind) => Options[kind].Name;
    private readonly MainWindow main;
    private readonly SqliteCatalogue store;
    private readonly Dictionary<ProcessingPreset, RadioButton> presets = [];
    private readonly Dictionary<JobKind, (CheckBox Choice, TextBlock Detail, Button Resolve)> operations = [];
    private readonly HashSet<JobKind> requested = [];
    private StorageSource[] folders = [];
    private StorageSource? source;
    private string folder = "";
    private ProcessingPreset preset;
    private ProcessingPreset? origin;
    private bool useDiscovery;
    private bool standardPlan;
    internal bool Starting => starting;
    internal bool HasDraft => source is not null;
    private CancellationTokenSource? checking;
    private bool updating;
    private bool starting;
    private Plan? reviewed;
    private int returnTab;
    private ProcessingActivity? retry;
    private JobKind[] original = [];
    private string affected = "";
    private bool visualBlocked;
    private IReadOnlyDictionary<JobKind, string>? omitted;

    private sealed record Plan(ProcessingCoverage Coverage, ProcessingStep[] Steps, Dictionary<JobKind, string> Problems,
        LocalModel? Model, string? Pack, TemporalLocationPolicy? Policy, bool Force, bool Recursive, (string Folder, bool Recursive)? Discovery);

    private readonly Action? returnToGallery;
    private Window Owner => (Window)TopLevel.GetTopLevel(this)!;

    public ProcessingPanel(MainWindow main, SqliteCatalogue store, Action? returnToGallery = null)
    {
        this.main = main;
        this.store = store;
        InitializeComponent();
        this.returnToGallery = returnToGallery;
        JobsLink.IsVisible = returnToGallery is null;
        Register.IsVisible = returnToGallery is null;
        Links.Children.Add(UserGuide.Link(5, "Processing help"));
        AddPreset(ProcessingPreset.QuickScan, "Minimal", "Discover photographs and read camera information.");
        AddPreset(ProcessingPreset.Recommended, "Recommended", "Find duplicates and search with configured tools.");
        AddPreset(ProcessingPreset.Comprehensive, "All features", "Include local AI, people and events. This can take time and use substantial CPU and memory.");
        AddPreset(ProcessingPreset.Custom, "Custom", "Choose individual operations below.");
        foreach (var kind in Enum.GetValues<JobKind>())
        {
            var choice = new CheckBox { Content = NameOf(kind), HorizontalAlignment = HorizontalAlignment.Stretch };
            var detail = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(28, 0, 0, 0) };
            detail.Classes.Add("muted");
            choice.IsCheckedChanged += (_, _) =>
            {
                if (updating) return;
                if (choice.IsChecked == true) requested.Add(kind);
                else requested.Remove(kind);
                if (preset != ProcessingPreset.Custom) origin = preset;
                SelectPreset(ProcessingPreset.Custom, modified: true);
                SavePreset();
            };
            var resolve = new Button { Content = Options[kind].Key is null ? "Open Places" : "Configure in Components", IsVisible = false };
            operations.Add(kind, (choice, detail, resolve));
            resolve.Click += async (_, _) =>
            {
                if (returnToGallery is null) main.Model.Tab = Options[kind].Key is null ? 8 : 10;
                else if (kind == JobKind.SavedPlaces)
                {
                    await new SavedPlacesWindow(store).ShowDialog(Owner);
                    Recheck();
                }
                else await ConfigureAsync();
            };
            Operations.Children.Add(new StackPanel { Spacing = 4, Children = { choice, detail, resolve } });
        }
        Sources.SelectionChanged += (_, _) =>
        {
            if (updating) return;
            SetFolder(folders.ElementAtOrDefault(Sources.SelectedIndex), "");
            useDiscovery = true;
            Refresh();
        };
        Recursive.IsCheckedChanged += (_, _) => { if (!updating) useDiscovery = false; Refresh(); };
        Force.IsCheckedChanged += (_, _) => Refresh();
        Models.SelectionChanged += (_, _) =>
        {
            if (updating || Models.SelectedIndex < 0) return;
            var prefs = WorkspacePreferences.Active;
            var settings = prefs.LocalAi ?? new LocalAiSettings();
            try
            {
                WorkspacePreferences.Save(main.Model.Workspace, prefs with { LocalAi = settings with { Model = SelectedModel } });
                Refresh();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InventoryPolicyException)
            {
                Start.IsEnabled = false;
                Status.Text = "Could not save the description model. Check workspace access.";
            }
        };
        Minutes.TextChanged += (_, _) => Refresh();
        Metres.TextChanged += (_, _) => Refresh();
        SizeChanged += (_, _) =>
        {
            var narrow = Bounds.Width < 620;
            if (narrow == (Grid.GetRow(Review) == 1)) return;
            Page.VerticalScrollBarVisibility = narrow ? Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
                : Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
            Layout.ColumnDefinitions = new ColumnDefinitions(narrow ? "*" : "*,1.1*");
            Layout.RowDefinitions = new RowDefinitions(narrow ? "Auto,Auto" : "Auto");
            Grid.SetRow(Review, narrow ? 1 : 0);
            Grid.SetColumn(Review, narrow ? 0 : 1);
        };
        DetachedFromVisualTree += (_, _) => checking?.Cancel();
    }

    private void AddPreset(ProcessingPreset value, string name, string description)
    {
        var choice = new RadioButton { GroupName = "Processing", HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel { Spacing = 3, Children = {
                new TextBlock { Text = name, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } }
            } } };
        AutomationProperties.SetName(choice, name);
        presets.Add(value, choice);
        var card = new Border { Classes = { "card" }, Child = choice };
        choice.IsCheckedChanged += (_, _) =>
        {
            card.Classes.Set("selected", choice.IsChecked == true);
            if (!updating && choice.IsChecked == true)
            {
                SelectPreset(value);
                SavePreset();
            }
        };
        Presets.Children.Add(card);
    }

    public void Open(int from, Guid? id, string relative, JobKind? focus, bool? recursive, ProcessingActivity? retryPlan)
    {
        returnTab = from;
        Page.ScrollToHome();
        Review.ScrollToHome();
        updating = true;
        folders = main.Model.Sources.ToArray();
        Register.Content = folders.Length == 0 ? "Add a photo folder" : "Add another photo folder";
        Sources.ItemsSource = folders.Select(s => folders.Length == 1 ? s.Name : s.Name + " · " + s.BoundPath).ToArray();
        var selected = id is null && folders.Length == 1 ? folders[0] : folders.FirstOrDefault(s => s.Id == id &&
            (retryPlan is null || s.Binding == retryPlan.Summary.Binding));
        retry = retryPlan;
        standardPlan = retry is null && !focus.HasValue && returnToGallery is null;
        Sources.IsEnabled = Presets.IsEnabled = Register.IsEnabled = Force.IsEnabled = retry is null;
        affected = "";
        visualBlocked = false;
        SetFolder(selected, relative);
        Recursive.IsChecked = recursive ?? false;
        useDiscovery = recursive is null && relative.Length == 0 && retry is null;
        Force.IsChecked = false;
        SelectSavedModel();
        Minutes.Text = "10";
        Metres.Text = "250";
        requested.Clear();
        if (retry is not null) requested.UnionWith(retry.Stages.Where(ProcessingFeedback.RetryCandidate).Select(s => s.Kind));
        else if (focus is { } kind) requested.Add(kind);
        updating = false;
        SelectPreset(retry is not null || focus.HasValue ? ProcessingPreset.Custom : InitialPreset());
    }

    private ProcessingPreset InitialPreset()
    {
        var preferences = WorkspacePreferences.Active;
        if (preferences.PreferredPreset is { } saved && Enum.IsDefined(saved))
        {
            if (saved == ProcessingPreset.Custom)
                requested.UnionWith((preferences.CustomOperations ?? []).Where(k => Enum.IsDefined(k)));
            return saved;
        }
        var features = preferences.Features;
        if (features is null) return preferences.WelcomeCompleted ? ProcessingPreset.QuickScan : ProcessingPreset.Comprehensive;
        if (ComponentPanel.Capabilities.All(c => features.Contains(c.Name))) return ProcessingPreset.Comprehensive;

        requested.UnionWith([JobKind.Inventory, JobKind.Binary, JobKind.Visual]);
        foreach (var (name, _, keys) in ComponentPanel.Capabilities)
        {
            if (!features.Contains(name)) continue;
            requested.UnionWith(keys[0] switch
            {
                Exif when name == "Suggest events" => new[] { JobKind.EventDiscovery },
                Exif when keys.Contains(World) => [JobKind.GeographicEnrichment, JobKind.SavedPlaces, JobKind.TemporalLocation],
                Exif => [JobKind.Metadata],
                Face => [JobKind.FaceDetection, JobKind.FacialEmbeddings, JobKind.RecurringPeople],
                Ocr => [JobKind.Ocr],
                LocalComponents.Clip => [JobKind.Semantic],
                Ollama => [JobKind.Description],
                _ => []
            });
        }
        return ProcessingPreset.Custom;
    }

    private void SetFolder(StorageSource? selected, string relative)
    {
        var wasUpdating = updating;
        updating = true;
        source = selected;
        folder = selected is null ? "" : relative;
        Sources.SelectedIndex = Array.IndexOf(folders, selected);
        Recursive.IsChecked = false;
        PathLabel.Text = selected is null ? "Select a folder or register one first." : $"{selected.Name} · {selected.BoundPath}" +
            (folder.Length == 0 ? "" : $"\nSelected subfolder · {folder}");
        Browse.IsEnabled = Recursive.IsEnabled = selected is not null && retry is null;
        updating = wasUpdating;
    }

    private void MatchScope(object? sender, RoutedEventArgs e)
    {
        if (reviewed?.Discovery is not { } previous || retry is not null) return;
        SetFolder(source, previous.Folder);
        Recursive.IsChecked = previous.Recursive;
        if (!previous.Recursive) Refresh();
    }

    private async void ChooseFolder(object? sender, RoutedEventArgs e)
    {
        if (source is not { } selected) return;
        var path = await main.PickFolder("Choose a folder inside " + selected.Name);
        if (path is null || source != selected) return;
        if (!ArchivePaths.Under(selected.BoundPath, path))
        {
            Status.Text = "Choose a folder inside this registered source, or register a different folder.";
            return;
        }
        var relative = Path.GetRelativePath(selected.BoundPath, path).Replace('\\', '/');
        useDiscovery = false;
        SetFolder(selected, relative == "." ? "" : relative);
        Refresh();
    }

    private void SavePreset()
    {
        if (!standardPlan) return;
        try
        {
            WorkspacePreferences.Save(main.Model.Workspace, WorkspacePreferences.Active with
            {
                PreferredPreset = preset,
                CustomOperations = preset == ProcessingPreset.Custom ? requested.ToArray() : null
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InventoryPolicyException)
        {
            main.Model.SetStatus("Could not save this processing preference. Check workspace access.");
        }
    }

    private void SelectPreset(ProcessingPreset value, bool modified = false)
    {
        updating = true;
        if (!modified) origin = null;
        preset = value;
        OperationOptions.IsExpanded = value == ProcessingPreset.Custom;
        omitted = null;
        presets[value].IsChecked = true;
        if (value != ProcessingPreset.Custom)
        {
            requested.Clear();
            requested.UnionWith(ProcessingPlan.Select(value, kind =>
                Options[kind].Key is { } key && !string.IsNullOrWhiteSpace(ComponentPanel.ConfiguredPath(key))));
        }
        updating = false;
        Refresh();
    }

    private async void Refresh()
    {
        if (updating || starting) return;
        checking?.Cancel();
        using var operation = new CancellationTokenSource();
        checking = operation;
        reviewed = null;
        Start.IsEnabled = Reduce.IsVisible = Components.IsVisible = Match.IsVisible = false;
        Changes.Text = Discovery.Text = Blockers.Text = "";
        Status.Stop();
        Summary.Text = presets[preset].Content is StackPanel panel
            ? ((TextBlock)panel.Children[0]).Text + " · " + (source?.Name ?? "Choose a folder") : "";
        if (origin is { } previous && presets[previous].Content is StackPanel originalPanel)
            Summary.Text += " · modified from " + ((TextBlock)originalPanel.Children[0]).Text;
        Count.Text = Recursive.IsChecked == true ? "Including subfolders" : "This folder only";
        Notice.Text = "Private catalogue only. Originals and sidecars stay unchanged. Nothing is published.";
        ShowSteps([], null);
        if (source is null) Status.Text = "Choose one registered folder.";
        else Status.Start("Checking the folder and local tools…");
        if (source is null) { checking = null; return; }
        try
        {
            if (useDiscovery && source is { } selected)
            {
                var last = await Task.Run(() => store.LastDiscovery(selected), operation.Token);
                operation.Token.ThrowIfCancellationRequested();
                useDiscovery = false;
                if (last is { } previousScope)
                {
                    updating = true;
                    SetFolder(selected, previousScope.Folder);
                    Recursive.IsChecked = previousScope.Recursive;
                    updating = false;
                }
            }
            var plan = await CheckAsync(operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            Display(plan);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        { Status.Text = "Check advanced settings. Use 1–3,600 seconds and 1–5,000 metres."; }
        catch (Exception ex) when (ex is InventoryPolicyException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        { Status.Text = "Check the registered folder and workspace, then try again."; }
        finally { if (checking == operation) { checking = null; Status.Stop(); } }
    }

    private string? SelectedModel => Models.SelectedIndex switch
    {
        0 => OllamaDescriptionProvider.StandardModel,
        1 => OllamaDescriptionProvider.LightweightModel,
        _ => null
    };

    private void SelectSavedModel()
    {
        var settings = WorkspacePreferences.Active.LocalAi ?? new LocalAiSettings();
        var previous = updating;
        updating = true;
        Models.SelectedIndex = settings.Model switch
        {
            OllamaDescriptionProvider.StandardModel => 0,
            OllamaDescriptionProvider.LightweightModel => 1,
            _ => 2
        };
        updating = previous;
    }

    private async Task<Plan> CheckAsync(CancellationToken token)
    {
        var selected = source!;
        var path = folder;
        var recursive = Recursive.IsChecked == true;
        var force = Force.IsChecked == true;
        var tag = SelectedModel;
        TemporalLocationPolicy? policy = null;
        if (requested.Contains(JobKind.TemporalLocation))
        {
            policy = new(checked((int)(double.Parse(Minutes.Text!, CultureInfo.InvariantCulture) * 60)),
                double.Parse(Metres.Text!, CultureInfo.InvariantCulture));
            policy.Validate();
        }
        var semanticKey = main.Model.Semantic?.Space.Key;
        var ocrKey = main.Model.Ocr?.Profile.Key;
        if (retry is { } previous && affected.Length == 0)
        {
            var visual = previous.Stages.FirstOrDefault(s => s.Kind == JobKind.Visual);
            if (visual is { State: JobState.Completed, Errors: > 0 })
            {
                var malformed = await Task.Run(() => store.MalformedVisualInputs(visual.Id), token);
                token.ThrowIfCancellationRequested();
                if (malformed == visual.Errors)
                {
                    visualBlocked = true;
                    requested.Remove(JobKind.Visual);
                }
            }
            var matches = await Task.Run(() => store.SearchPhotos(new(AffectedWorkflow: previous.Summary.Id, Size: 5),
                cancellation: token), token);
            token.ThrowIfCancellationRequested();
            affected = matches.Items.Count == 0 ? "No affected revisions linked. See operation counts below."
                : "Linked issues (including exclusions) · " + string.Join(", ", matches.Items.Select(p => p.Path))
                    + (matches.More ? " … See affected photographs in Jobs." : "");
        }
        var (coverage, discovery) = await Task.Run(() =>
            (store.ProcessingCoverage(selected, path, recursive, semanticKey, ocrKey), store.LastDiscovery(selected)), token);
        token.ThrowIfCancellationRequested();
        var steps = ProcessingPlan.Resolve(requested, coverage).ToArray();
        var problems = new Dictionary<JobKind, string>();
        LocalModel? local = null;
        string? pack = null;
        foreach (var step in steps)
        {
            token.ThrowIfCancellationRequested();
            var kind = step.Kind;
            Status.Start("Checking · " + NameOf(kind));
            if (Options[kind].Key is not { } key) continue;
            if (key == Ollama)
            {
                var settings = WorkspacePreferences.Active.LocalAi ?? new LocalAiSettings();
                var executable = settings.Approval?.Executable ?? Candidates(Ollama, main.Model.Workspace, AppContext.BaseDirectory).FirstOrDefault(File.Exists);
                var result = await main.Model.LocalAi.CheckAsync(settings with { Model = tag }, executable,
                    settings.AutoStart && tag is not null && !coverage.Busy, () => Status.Start("Starting local AI…"), token);
                local = result.Model;
                if (local is null) problems[kind] = result.Message + " · Open Components.";
                continue;
            }
            var location = ComponentPanel.ConfiguredPath(key);
            if (ComponentPanel.NeedsRestart(key, location))
            {
                problems[kind] = "Settings saved. Open Components to check activation.";
                continue;
            }
            var host = Path.Combine(AppContext.BaseDirectory, "PhotoArchive.Desktop.exe");
            var check = await Task.Run(() => InspectAsync(key, location, host, true, token), token);
            if (!check.Valid || !ComponentPanel.Active(main.Model, key))
                problems[kind] = check.State switch
                {
                    ComponentState.Missing => $"Missing {ComponentPanel.ToolName(key)}. Choose the tool in Components.",
                    ComponentState.Unsupported => "Unsupported on this computer. " + check.Message,
                    ComponentState.Invalid => "Invalid configuration. " + check.Message,
                    _ => "Check and activate this tool in Components."
                };
            if (kind == JobKind.GeographicEnrichment && !problems.ContainsKey(kind))
                pack = main.Model.Geocoder?.Availability.Identity;
        }
        if (steps.Any(s => s.Kind == JobKind.TemporalLocation))
            pack ??= main.Model.Geocoder?.Availability.Identity;
        return new(coverage, steps, problems, local, pack, policy, force, recursive, discovery);
    }

    private void Display(Plan plan)
    {
        reviewed = plan;
        if (plan.Discovery is { } last)
        {
            Discovery.Text = "Last completed discovery · " + (last.Folder.Length == 0 ? "source root" : last.Folder)
                + (last.Recursive ? " · including subfolders" : " · folder only");
            Match.IsVisible = retry is null && (last.Folder != folder || last.Recursive != plan.Recursive);
        }
        else Discovery.Text = "No completed discovery for this source yet.";
        var notes = new List<string>();
        if (retry is null && omitted is null)
            notes.Add($"{plan.Steps.Length} operations included · " + string.Join(", ", plan.Steps.Select(s => NameOf(s.Kind))));
        if (retry is not null)
        {
            Summary.Text = $"Retry review · {source?.Name} · {retry.LocalTime}";
            notes.Add("Choose operations to retry. Completed analysis stages retry linked issues on the same photograph revisions. Interrupted stages and prerequisites can recheck the folder using current settings.");
            notes.Add(affected);
            foreach (var stage in retry.Stages)
            {
                var reason = stage.Kind == JobKind.Visual && visualBlocked
                    ? "Excluded · unreadable image data. Check originals and rediscover after changes."
                    : ProcessingFeedback.RetryCandidate(stage)
                    ? (stage.State == JobState.Failed ? "Interrupted · " : stage.Errors == 1 ? "1 error · " : $"{stage.Errors:N0} errors · ") + (omitted?.ContainsKey(stage.Kind) == true ? "Omitted above."
                        : requested.Contains(stage.Kind) ? "Requested for retry. Check the source and tools first."
                        : "Excluded from this retry selection.")
                    : stage.Errors > 0 || stage.Unsupported > 0 || stage.State == JobState.Failed
                        ? "Excluded · unsupported inputs or limits need a change first."
                        : stage.State == JobState.Cancelled ? "Excluded · cancelled." : "Already finished.";
                notes.Add($"{NameOf(stage.Kind)} · {reason}" +
                    (stage.Unsupported > 0 ? $" {stage.Unsupported:N0} unsupported or deferred." : "") +
                    (stage.LastError is { } error && (stage.State == JobState.Failed || stage.Errors > 0 || stage.Unsupported > 0) ? " " + ProcessingFeedback.Explain(error) : ""));
            }
            notes.Add("Review included operations and required prerequisites below. Temporary failures may clear on retry.");
        }
        if (omitted is not null)
        {
            Summary.Text += " · reduced plan";
            notes.Insert(0, "Included · " + string.Join(", ", plan.Steps.Select(s => NameOf(s.Kind))));
            notes.Insert(1, "Omitted from request\n" + string.Join("\n", omitted.Select(p => $"{NameOf(p.Key)} · {p.Value}")));
        }
        if (requested.Contains(JobKind.SavedPlaces) && !plan.Coverage.HasSavedPlaces)
            notes.Add("Match saved places · Skipped for this run. " + ProcessingPlan.NoSavedPlaces);
        Changes.Text = string.Join("\n", notes);
        Start.Content = omitted is null ? "Start processing" : "Accept and start reduced plan";
        Count.Text = (plan.Recursive ? "Including subfolders" : "This folder only") +
            (plan.Coverage.Known == 1 ? " · 1 known photograph" : $" · {plan.Coverage.Known:N0} known photographs") +
            (plan.Steps.Any(s => s.Kind == JobKind.Inventory) ? " · Count may change during discovery" : "") +
            (folders.Length == 1 ? "\n1 registered source." : $"\nOne of {folders.Length} registered sources.") +
            " Each operation checks eligibility separately.";
        if (plan.Force) Count.Text += " · Force reprocessing";
        ShowSteps(plan.Steps, plan);
        Blockers.Text = plan.Problems.Count == 0 ? "" : "⚠ Unavailable · " + string.Join(", ", plan.Problems.Keys.Select(NameOf));
        Reduce.IsVisible = plan.Problems.Count > 0;
        if (Reduce.IsVisible) OperationOptions.IsExpanded = true;
        Components.IsVisible = plan.Problems.Keys.Concat(omitted?.Keys ?? []).Any(kind => Options[kind].Key is not null);
        Status.Text = source?.Availability != SourceAvailability.Available ? "Check the folder connection in Folders."
            : plan.Coverage.Busy ? "This folder has active work. Check Jobs before starting."
            : plan.Steps.Length == 0 ? retry is null ? "Choose at least one operation."
                : "No eligible retry. Resolve the exclusions before creating a new plan."
            : plan.Problems.Count > 0 ? "Resolve unavailable operations or review a reduced plan."
            : (plan.Steps.Length == 1 ? "1 operation" : $"{plan.Steps.Length} operations") + " ready. Processing continues while you browse.";
        Start.IsEnabled = source?.Availability == SourceAvailability.Available && !plan.Coverage.Busy &&
            plan.Steps.Length > 0 && plan.Problems.Count == 0;
    }

    private void ShowSteps(ProcessingStep[] steps, Plan? plan)
    {
        updating = true;
        foreach (var (kind, row) in operations)
        {
            var step = steps.FirstOrDefault(s => s.Kind == kind);
            var required = step?.RequiredFor;
            row.Choice.IsChecked = requested.Contains(kind) || required is not null;
            row.Choice.IsEnabled = required is null && omitted is null &&
                (retry is null || retry.Stages.Any(stage => stage.Kind == kind && ProcessingFeedback.RetryCandidate(stage)));
            var detail = Options[kind].Detail;
            if (required is not null) detail += "\nRequired · " + required;
            var skippedPlaces = kind == JobKind.SavedPlaces && requested.Contains(kind) && plan?.Coverage.HasSavedPlaces == false;
            row.Resolve.IsVisible = skippedPlaces || plan?.Problems.ContainsKey(kind) == true && Options[kind].Key is not null;
            row.Detail.Classes.Remove("attention");
            if (plan?.Problems.TryGetValue(kind, out var problem) == true)
            {
                detail += "\n⚠ Unavailable · " + problem;
                row.Detail.Classes.Add("attention");
            }
            else if (skippedPlaces) detail += "\nSkipped for this run. " + ProcessingPlan.NoSavedPlaces;
            else if (step is not null)
            {
                var reusable = plan!.Coverage.Reusable(kind);
                if (kind == JobKind.RecurringPeople && !steps.Any(s => s.Kind == JobKind.FacialEmbeddings))
                    detail += "\nUses existing compatible face comparisons.";
                if (kind is JobKind.TemporalLocation or JobKind.SavedPlaces or JobKind.EventDiscovery or JobKind.GeographicEnrichment
                    && !steps.Any(s => s.Kind == JobKind.Metadata))
                    detail += "\nUses existing photograph information.";
                detail += !plan.Force && reusable > 0 ? $"\nReady · {reusable:N0} current results may be reused after validation"
                    : "\nReady · processing required";
                if (!plan.Force && (kind is JobKind.Metadata or JobKind.Binary or JobKind.Visual or JobKind.FaceDetection or JobKind.FacialEmbeddings
                    or JobKind.Ocr or JobKind.Semantic))
                    detail += $" · {plan.Coverage.Known - reusable:N0} without a current usable result";
            }
            else if (preset == ProcessingPreset.Recommended && kind is JobKind.Ocr or JobKind.Semantic or JobKind.GeographicEnrichment
                && !requested.Contains(kind)) detail += "\nOptional · configure in Components to include";
            else if (plan is not null) detail += "\nExcluded · " + (omitted?.GetValueOrDefault(kind) ?? "Outside this selection");
            row.Detail.Text = detail;
        }
        ModelSettings.IsVisible = requested.Contains(JobKind.Description);
        TemporalSettings.IsVisible = requested.Contains(JobKind.TemporalLocation);
        updating = false;
    }

    private void ReducePlan(object? sender, RoutedEventArgs e)
    {
        if (reviewed is not { } plan) return;
        if (omitted is null) original = requested.ToArray();
        var excluded = ProcessingPlan.Omissions(requested, plan.Coverage, plan.Problems);
        omitted = omitted is null ? excluded : omitted.Concat(excluded).DistinctBy(p => p.Key).ToDictionary();
        requested.ExceptWith(omitted.Keys);
        Review.ScrollToHome();
        Refresh();
    }

    private async void StartProcessing(object? sender, RoutedEventArgs e)
    {
        if (reviewed is not { } previous || source is not { } selected || starting || !Start.IsEnabled) return;
        starting = true;
        Layout.IsEnabled = Start.IsEnabled = false;
        Status.Start("Starting processing · checking your plan…");
        using var operation = new CancellationTokenSource();
        checking = operation;
        try
        {
            var plan = await CheckAsync(operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            if (plan.Problems.Count > 0 || plan.Coverage != previous.Coverage || !plan.Steps.SequenceEqual(previous.Steps)
                || plan.Model != previous.Model || plan.Pack != previous.Pack || plan.Policy != previous.Policy)
            {
                Display(plan);
                Status.Text = "The plan changed. Review the updated operations before starting.";
                return;
            }
            var scope = new DescriptionScope(folder, plan.Recursive, plan.Force,
                plan.Model ?? new("unused", "1", "local", "unused", "unused", "", null, 0, false), new());
            bool Has(JobKind kind) => plan.Steps.Any(s => s.Kind == kind);
            var model = main.Model;
            if (Has(JobKind.FaceDetection) || Has(JobKind.FacialEmbeddings) || Has(JobKind.RecurringPeople) || Has(JobKind.Description))
            {
                var approve = new Button { Content = "Approve and start", Classes = { "accent" } };
                var cancel = new Button { Content = "Cancel", IsCancel = true, IsDefault = true };
                var confirmation = new Window { Title = "Confirm private processing", Width = 560, Height = 570,
                    MinWidth = 390, MinHeight = 320, WindowStartupLocation = WindowStartupLocation.CenterOwner };
                var buttons = new WrapPanel { ItemSpacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { cancel, approve } };
                DockPanel.SetDock(buttons, Dock.Bottom);
                var summary = new StackPanel { Spacing = 9, Margin = new Thickness(0, 0, 10, 12), Children = {
                    new TextBlock { Text = confirmation.Title, Classes = { "section" }, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap },
                    new Separator(),
                    new TextBlock { Text = PathLabel.Text, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = (plan.Recursive ? "Including subfolders" : "This folder only") +
                        (Has(JobKind.Inventory) ? " · Discovery will determine the photograph count." : $" · {plan.Coverage.Known:N0} known photographs") +
                        (plan.Force ? " · Force reprocessing" : ""), TextWrapping = TextWrapping.Wrap },
                    new Separator(),
                    new TextBlock { Text = $"{plan.Steps.Length} operations selected", FontWeight = FontWeight.SemiBold }
                } };
                foreach (var step in plan.Steps)
                    summary.Children.Add(new TextBlock { Text = "✓  " + NameOf(step.Kind), TextWrapping = TextWrapping.Wrap });
                if (requested.Contains(JobKind.SavedPlaces) && !plan.Coverage.HasSavedPlaces)
                    summary.Children.Add(new TextBlock { Text = "Skipping matching. " + ProcessingPlan.NoSavedPlaces, TextWrapping = TextWrapping.Wrap });
                summary.Children.Add(new Separator());
                summary.Children.Add(new TextBlock { Text = "Processing runs locally. Results stay in your private catalogue. Originals and XMP sidecars stay unchanged.",
                    TextWrapping = TextWrapping.Wrap });
                confirmation.Content = new DockPanel { Margin = new Thickness(20), Children = { buttons,
                    new ScrollViewer { Content = summary, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled } } };
                confirmation.Opened += (_, _) => cancel.Focus();
                approve.Click += (_, _) => confirmation.Close(true);
                cancel.Click += (_, _) => confirmation.Close(false);
                if (!await confirmation.ShowDialog<bool>(Owner))
                {
                    Status.Text = "Plan ready. Start processing when you are ready.";
                    Start.Focus();
                    return;
                }
            }
            var job = await Task.Run(() => store.EnqueueProcessing(selected.Id, scope,
                Has(JobKind.Metadata), Has(JobKind.Binary), Has(JobKind.Visual), Has(JobKind.Description),
                Has(JobKind.Inventory), Has(JobKind.Semantic), model.Semantic?.Space, Has(JobKind.Ocr), model.Ocr?.Profile,
                Has(JobKind.GeographicEnrichment), plan.Pack, Has(JobKind.SavedPlaces), Has(JobKind.TemporalLocation), plan.Policy,
                Has(JobKind.FaceDetection), model.Faces?.Profile, Has(JobKind.FacialEmbeddings), model.Facial?.Profile,
                Has(JobKind.RecurringPeople), Has(JobKind.EventDiscovery), selected.Binding, retry?.Summary.Id,
                skippedPlaces: requested.Contains(JobKind.SavedPlaces) && !plan.Coverage.HasSavedPlaces), operation.Token);
            reviewed = null;
            await model.ShowJobAsync(job, returnToGallery is null);
            if (returnToGallery is not null)
            {
                Status.Text = "Processing queued. Open Jobs from the sidebar for progress.";
                Blockers.Text = "";
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is InventoryPolicyException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or ArgumentException)
        {
            Status.Text = ex is InventoryPolicyException ? ex.Message : "Check the folder and workspace before trying again.";
        }
        finally
        {
            checking = null;
            Status.Stop();
            starting = false;
            Layout.IsEnabled = true;
            if (reviewed == previous) Start.IsEnabled = true;
        }
    }

    private async void Prepare(object? sender, RoutedEventArgs e)
    {
        if (starting || checking is not null || reviewed is not { } plan) return;
        var saved = WorkspacePreferences.Active.Components;
        var pending = plan.Steps.Select(step => Options[step.Kind].Key).OfType<string>()
            .Where(key => key != Ollama && !WorkspacePreferences.IsEnvironmentOverride(key) &&
                saved?.GetValueOrDefault(key) is { Length: > 0 } path &&
                (ComponentPanel.NeedsRestart(key, path) || !ComponentPanel.Active(main.Model, key))).Distinct().ToArray();
        if (pending.Length == 0) { CheckAgain(sender, e); return; }
        starting = true;
        Layout.IsEnabled = Start.IsEnabled = false;
        try
        {
            var updates = new Dictionary<string, string>();
            var host = Path.Combine(AppContext.BaseDirectory, "PhotoArchive.Desktop.exe");
            foreach (var key in pending)
            {
                Status.Start("Verifying · " + ComponentPanel.ToolName(key));
                var path = saved![key];
                var check = await Task.Run(() => InspectAsync(key, path, host, true, default));
                if (check.Valid) updates[key] = path;
            }
            if (updates.Count > 0 && main.Model.Activate is { } activate)
            {
                Status.Start("Activating verified tools…");
                await activate(updates);
                main.RefreshSearchMode();
            }
        }
        catch (Exception ex) when (ex is InventoryPolicyException or IOException or UnauthorizedAccessException or
            Microsoft.Data.Sqlite.SqliteException or ArgumentException or InvalidOperationException or
            System.ComponentModel.Win32Exception or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
        {
            Status.Text = "Check saved tools in Components before preparing again.";
            return;
        }
        finally
        {
            starting = false;
            Layout.IsEnabled = true;
            Status.Stop();
        }
        CheckAgain(sender, e);
    }

    private void CheckAgain(object? sender, RoutedEventArgs e)
    {
        if (omitted is null) Refresh();
        else
        {
            requested.UnionWith(original);
            SelectPreset(preset, modified: true);
        }
    }
    public void Recheck()
    {
        SelectSavedModel();
        if (source is not null) source = main.Model.Sources.FirstOrDefault(s => s.Id == source.Id && s.Binding == source.Binding);
        Review.ScrollToHome();
        CheckAgain(null, new());
    }
    private void ShowJobs(object? sender, RoutedEventArgs e) => main.Model.Tab = 3;
    private async Task ConfigureAsync()
    {
        await new WorkspaceSettingsWindow(main.Model, true).ShowDialog(Owner);
        Recheck();
    }
    private async void OpenComponents(object? sender, RoutedEventArgs e)
    {
        if (returnToGallery is null) main.OpenProcessingComponents();
        else await ConfigureAsync();
    }
    private async void ResourcesClick(object? sender, RoutedEventArgs e)
    {
        if (returnToGallery is null) await main.ShowSettingsAsync(true);
        else await ConfigureAsync();
    }
    private async void AddFolder(object? sender, RoutedEventArgs e) => await main.AddFolderAsync();
    private void CancelPlan(object? sender, RoutedEventArgs e)
    {
        if (starting) return;
        checking?.Cancel();
        if (returnToGallery is null) main.Model.Tab = returnTab;
        else returnToGallery();
    }
}
