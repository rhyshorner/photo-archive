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
    private readonly Dictionary<JobKind, (CheckBox Choice, TextBlock Detail)> operations = [];
    private readonly HashSet<JobKind> requested = [];
    private StorageSource[] folders = [];
    private StorageSource? source;
    private string folder = "";
    private ProcessingPreset preset;
    private CancellationTokenSource? checking;
    private bool updating;
    private bool starting;
    private Plan? reviewed;
    private int returnTab;

    private sealed record Plan(ProcessingCoverage Coverage, ProcessingStep[] Steps, Dictionary<JobKind, string> Problems,
        LocalModel? Model, string? Pack, TemporalLocationPolicy? Policy, bool Force, bool Recursive);

    public ProcessingPanel(MainWindow main, SqliteCatalogue store)
    {
        this.main = main;
        this.store = store;
        InitializeComponent();
        AddPreset(ProcessingPreset.QuickScan, "Quick scan", "Discover photographs and read camera information.");
        AddPreset(ProcessingPreset.Recommended, "Recommended", "Find duplicates and search with configured tools.");
        AddPreset(ProcessingPreset.Comprehensive, "Comprehensive", "Include local AI, people and events. Allow extra time and memory.");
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
                SelectPreset(ProcessingPreset.Custom);
            };
            operations.Add(kind, (choice, detail));
            Operations.Children.Add(new StackPanel { Children = { choice, detail } });
        }
        Sources.SelectionChanged += (_, _) =>
        {
            if (updating) return;
            SetFolder(folders.ElementAtOrDefault(Sources.SelectedIndex), "");
            Refresh();
        };
        Recursive.IsCheckedChanged += (_, _) => Refresh();
        Force.IsCheckedChanged += (_, _) => Refresh();
        Models.SelectionChanged += (_, _) => Refresh();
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
            if (!updating && choice.IsChecked == true) SelectPreset(value);
        };
        Presets.Children.Add(card);
    }

    public void Open(int from, Guid? id, string relative, JobKind? focus, bool recursive)
    {
        returnTab = from;
        Page.ScrollToHome();
        Review.ScrollToHome();
        updating = true;
        folders = main.Model.Sources.ToArray();
        Sources.ItemsSource = folders.Select(s => s.Name).ToArray();
        var selected = folders.FirstOrDefault(s => s.Id == id);
        SetFolder(selected, relative);
        Recursive.IsChecked = recursive;
        Force.IsChecked = false;
        Models.SelectedIndex = 0;
        Minutes.Text = "10";
        Metres.Text = "250";
        requested.Clear();
        if (focus is { } kind) requested.Add(kind);
        updating = false;
        SelectPreset(focus.HasValue ? ProcessingPreset.Custom : ProcessingPreset.Recommended);
    }

    private void SetFolder(StorageSource? selected, string relative)
    {
        var wasUpdating = updating;
        updating = true;
        source = selected;
        folder = selected is null ? "" : relative;
        Sources.SelectedIndex = Array.IndexOf(folders, selected);
        Recursive.IsChecked = false;
        PathLabel.Text = selected is null ? "Select a folder or register one first." : Path.Combine(selected.BoundPath, folder);
        Browse.IsEnabled = Recursive.IsEnabled = selected is not null;
        updating = wasUpdating;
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
        SetFolder(selected, relative == "." ? "" : relative);
        Refresh();
    }

    private void SelectPreset(ProcessingPreset value)
    {
        updating = true;
        preset = value;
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
        Start.IsEnabled = Reduce.IsVisible = Components.IsVisible = false;
        Summary.Text = presets[preset].Content is StackPanel panel
            ? ((TextBlock)panel.Children[0]).Text + " · " + (source?.Name ?? "Choose a folder") : "";
        Count.Text = Recursive.IsChecked == true ? "Including subfolders" : "This folder only";
        Notice.Text = "Private catalogue only. Originals and sidecars stay unchanged. Nothing is published.";
        ShowSteps([], null);
        Status.Text = source is null ? "Choose a registered folder." : "Checking the folder and local tools…";
        if (source is null) { checking = null; return; }
        try
        {
            var plan = await CheckAsync(operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            Display(plan);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        { Status.Text = "Check advanced settings. Use 1–3,600 seconds and 1–5,000 metres."; }
        catch (Exception ex) when (ex is InventoryPolicyException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        { Status.Text = "Check the registered folder and workspace, then try again."; }
        finally { if (checking == operation) checking = null; }
    }

    private async Task<Plan> CheckAsync(CancellationToken token)
    {
        var selected = source!;
        var path = folder;
        var recursive = Recursive.IsChecked == true;
        var force = Force.IsChecked == true;
        var tag = Models.SelectedIndex == 0 ? OllamaDescriptionProvider.StandardModel : OllamaDescriptionProvider.LightweightModel;
        TemporalLocationPolicy? policy = null;
        if (requested.Contains(JobKind.TemporalLocation))
        {
            policy = new(checked((int)(double.Parse(Minutes.Text!, CultureInfo.InvariantCulture) * 60)),
                double.Parse(Metres.Text!, CultureInfo.InvariantCulture));
            policy.Validate();
        }
        var semanticKey = main.Model.Semantic?.Space.Key;
        var ocrKey = main.Model.Ocr?.Profile.Key;
        var coverage = await Task.Run(() => store.ProcessingCoverage(selected, path, recursive, semanticKey, ocrKey), token);
        token.ThrowIfCancellationRequested();
        var steps = ProcessingPlan.Resolve(requested, coverage).ToArray();
        var problems = new Dictionary<JobKind, string>();
        LocalModel? local = null;
        string? pack = null;
        foreach (var step in steps)
        {
            token.ThrowIfCancellationRequested();
            var kind = step.Kind;
            if (kind == JobKind.SavedPlaces && !coverage.HasSavedPlaces)
                problems[kind] = "Add a saved place in Places before matching photographs.";
            if (Options[kind].Key is not { } key) continue;
            if (key == Ollama)
            {
                using var provider = new OllamaDescriptionProvider(timeout: TimeSpan.FromSeconds(3));
                var result = await provider.InspectAsync(tag, token);
                if (result.Status == InferenceStatus.Success) local = result.Model;
                if (local is null) problems[kind] = "Start the approved local service and model, or choose another operation.";
                continue;
            }
            var location = ComponentPanel.ConfiguredPath(key);
            if (ComponentPanel.NeedsRestart(key, location))
            {
                problems[kind] = "Settings saved. Reopen this workspace to activate them.";
                continue;
            }
            var host = Path.Combine(AppContext.BaseDirectory, "PhotoArchive.Desktop.exe");
            var check = await Task.Run(() => InspectAsync(key, location, host, true, token), token);
            if (!check.Valid || !ComponentPanel.Active(main.Model, key))
                problems[kind] = check.State switch
                {
                    ComponentState.Missing => "Missing component. Choose an installation in Components.",
                    ComponentState.Unsupported => "Unsupported on this computer. " + check.Message,
                    ComponentState.Invalid => "Invalid configuration. " + check.Message,
                    _ => "Check the component and reopen this workspace."
                };
            if (kind == JobKind.GeographicEnrichment && !problems.ContainsKey(kind))
                pack = main.Model.Geocoder?.Availability.Identity;
        }
        if (steps.Any(s => s.Kind == JobKind.TemporalLocation))
            pack ??= main.Model.Geocoder?.Availability.Identity;
        return new(coverage, steps, problems, local, pack, policy, force, recursive);
    }

    private void Display(Plan plan)
    {
        reviewed = plan;
        Count.Text = (plan.Recursive ? "Including subfolders" : "This folder only") +
            $" · {plan.Coverage.Known:N0} known photographs" +
            (plan.Steps.Any(s => s.Kind == JobKind.Inventory) ? " · Final count after discovery" : "");
        if (plan.Force) Count.Text += " · Force reprocessing";
        ShowSteps(plan.Steps, plan);
        Reduce.IsVisible = plan.Problems.Count > 0;
        Components.IsVisible = plan.Problems.Keys.Any(kind => Options[kind].Key is not null);
        Status.Text = source?.Availability != SourceAvailability.Available ? "Check the folder connection in Folders."
            : plan.Coverage.Busy ? "This folder has active work. Check Jobs before starting."
            : plan.Steps.Length == 0 ? "Choose at least one operation."
            : plan.Problems.Count > 0 ? "Resolve unavailable operations or review a reduced plan."
            : $"{plan.Steps.Length} operations ready. Processing continues while you browse.";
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
            row.Choice.IsEnabled = required is null;
            var detail = Options[kind].Detail;
            if (required is not null) detail += "\nRequired · " + required;
            if (plan?.Problems.TryGetValue(kind, out var problem) == true) detail += "\n" + problem;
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
            }
            else if (preset == ProcessingPreset.Recommended && kind is JobKind.Ocr or JobKind.Semantic or JobKind.GeographicEnrichment
                && !requested.Contains(kind)) detail += "\nOptional · configure in Components to include";
            row.Detail.Text = detail;
        }
        ModelSettings.IsVisible = requested.Contains(JobKind.Description);
        TemporalSettings.IsVisible = requested.Contains(JobKind.TemporalLocation);
        updating = false;
    }

    private void ReducePlan(object? sender, RoutedEventArgs e)
    {
        if (reviewed is not { } plan) return;
        requested.RemoveWhere(kind => ProcessingPlan.Resolve([kind], plan.Coverage).Any(s => plan.Problems.ContainsKey(s.Kind)));
        if (plan.Problems.ContainsKey(JobKind.Metadata) && requested.Contains(JobKind.Inventory))
            requested.ExceptWith([JobKind.GeographicEnrichment, JobKind.SavedPlaces, JobKind.TemporalLocation, JobKind.EventDiscovery]);
        SelectPreset(ProcessingPreset.Custom);
    }

    private async void StartProcessing(object? sender, RoutedEventArgs e)
    {
        if (reviewed is not { } previous || source is not { } selected || starting || !Start.IsEnabled) return;
        starting = true;
        Layout.IsEnabled = Start.IsEnabled = false;
        Status.Text = "Rechecking before starting…";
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
            var job = await Task.Run(() => store.EnqueueProcessing(selected.Id, scope,
                Has(JobKind.Metadata), Has(JobKind.Binary), Has(JobKind.Visual), Has(JobKind.Description),
                Has(JobKind.Inventory), Has(JobKind.Semantic), model.Semantic?.Space, Has(JobKind.Ocr), model.Ocr?.Profile,
                Has(JobKind.GeographicEnrichment), plan.Pack, Has(JobKind.SavedPlaces), Has(JobKind.TemporalLocation), plan.Policy,
                Has(JobKind.FaceDetection), model.Faces?.Profile, Has(JobKind.FacialEmbeddings), model.Facial?.Profile,
                Has(JobKind.RecurringPeople), Has(JobKind.EventDiscovery), selected.Binding), operation.Token);
            reviewed = null;
            await model.ShowJobAsync(job);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is InventoryPolicyException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or ArgumentException)
        {
            Status.Text = ex is InventoryPolicyException ? ex.Message : "Check the folder and workspace before trying again.";
        }
        finally
        {
            checking = null;
            starting = false;
            Layout.IsEnabled = true;
        }
    }

    private void CheckAgain(object? sender, RoutedEventArgs e) => Refresh();
    public void Recheck()
    {
        if (source is not null) source = main.Model.Sources.FirstOrDefault(s => s.Id == source.Id && s.Binding == source.Binding);
        Review.ScrollToHome();
        Refresh();
    }
    private void ShowJobs(object? sender, RoutedEventArgs e) => main.Model.Tab = 3;
    private void OpenComponents(object? sender, RoutedEventArgs e) => main.OpenProcessingComponents();
    private async void ResourcesClick(object? sender, RoutedEventArgs e) => await main.ShowSettingsAsync(true);
    private async void AddFolder(object? sender, RoutedEventArgs e) => await main.AddFolderAsync();
    private void CancelPlan(object? sender, RoutedEventArgs e)
    {
        checking?.Cancel();
        main.Model.Tab = returnTab;
    }
}
