using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Desktop;

internal sealed partial class MainWindow : Window
{
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromSeconds(1) };
    private PhotoGallery? gallery;
    private ComponentPanel? components;
    private ProcessingPanel? processing;
    private JobPanel? jobs;
    private OperationPanel? recovery;
    private readonly Dictionary<CollectionKind, CollectionView> collections = [];
    private Overview? lastOverview;
    private bool libraryChanged;
    private bool closing;
    internal MainWindowViewModel Model => (MainWindowViewModel)DataContext!;

    public MainWindow()
    {
        InitializeComponent();
        SizeChanged += (_, e) => Navigation.Classes.Set("compact", e.NewSize.Height < 730);
        Glossary.Children.AddRange([
            UserGuide.Link(),
            SetupHelp.Explain("discovery and workspace", SetupHelp.Library),
            SetupHelp.Explain("components", SetupHelp.Choices),
            SetupHelp.Explain("local AI and faces", SetupHelp.Intelligence),
            SetupHelp.Explain("reviews and albums", SetupHelp.Review),
            SetupHelp.Explain("publishing metadata", SetupHelp.Publication),
            SetupHelp.Explain("backups", SetupHelp.Recovery)]);
        Closing += ConfirmClosing;
        refresh.Tick += async (_, _) => await RefreshWorkspaceAsync();
        Opened += async (_, _) =>
        {
            UpdateNavigation();
            if (Model.Descriptions is not SqliteCatalogue store)
            {
                Home.Content = new TextBlock { Text = "Your workspace could not open. Check its location in Settings.", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
                return;
            }
            gallery = new PhotoGallery(this, store);
            Home.Content = gallery;
            await RefreshWorkspaceAsync();
            if (closing) return;
            refresh.Start();
            await gallery.StartAsync();
            UpdateGuidance();
            if (!closing && WorkspacePreferences.FirstLaunch && !WorkspacePreferences.Active.WelcomeCompleted && Model.Overview.Sources == 0)
                await StartSetupAsync();
        };
        Closed += (_, _) =>
        {
            closing = true;
            refresh.Stop();
            gallery?.Dispose();
            recovery?.Dispose();
            foreach (var view in collections.Values) view.Dispose();
        };
    }

    private bool confirmedExit;
    private bool confirmingExit;

    private void Quit(object? sender, RoutedEventArgs args) => Close();

    private void ConfirmClosing(object? sender, WindowClosingEventArgs e)
    {
        if (e.CloseReason == WindowCloseReason.OSShutdown || confirmedExit) return;
        e.Cancel = true;
        if (confirmingExit) return;
        if (components?.Activating == true || recovery?.Busy == true || processing?.Starting == true)
        {
            Model.SetStatus("Wait for the current operation to finish before quitting.");
            return;
        }
        confirmingExit = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(ShowQuitConfirmation);
    }

    private async void ShowQuitConfirmation()
    {
        try
        {
            if (closing) return;
            const string question = "Are you sure you want to quit PhotoArchive?";
            var cancel = new Button { Content = "Cancel", IsCancel = true, IsDefault = true, Classes = { "accent" } };
            var quit = new Button { Content = "Quit PhotoArchive" };
            var content = new StackPanel { Margin = new Avalonia.Thickness(22), Spacing = 16 };
            content.Children.Add(new TextBlock { Text = question, Classes = { "section" }, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
            void Warning(string text) => content.Children.Add(new TextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
            if (Model.Overview.ActiveJobs > 0 || Model.ActiveWorkflows > 0)
                Warning("Jobs are still active. Processing stops when you quit. Check Jobs after reopening this workspace for saved progress and recovery.");
            if (Model.CanRegister || Model.CanConfirm || (Model.Tab == 14 || navigation.Contains(14)) && processing?.HasDraft == true)
                Warning("Unsaved folder or processing choices will be lost.");
            content.Children.Add(new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Children = { cancel, quit } });
            var dialog = new Window { Title = "Quit PhotoArchive", Width = 450, SizeToContent = SizeToContent.Height,
                CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = content };
            dialog.Opened += (_, _) => cancel.Focus();
            cancel.Click += (_, _) => dialog.Close(false);
            quit.Click += (_, _) => dialog.Close(true);
            if (await dialog.ShowDialog<bool>(this) && !closing && components?.Activating != true &&
                recovery?.Busy != true && processing?.Starting != true)
            {
                confirmedExit = true;
                Close();
            }
        }
        finally { confirmingExit = false; }
    }

    private async Task RefreshWorkspaceAsync(bool wait = false)
    {
        await Model.PollAsync(wait);
        var running = Model.Activities.Any(a => a.Stages.Any(s => s.State == JobState.Running));
        JobActivity.IsVisible = JobActivity.IsIndeterminate = running && SetupActivity.MotionEnabled;
        PinnedJobs.Classes.Set("working", running);
        JobsLabel.Text = running ? $"Jobs · {Model.ActiveWorkflows} active" :
            Model.Activities.FirstOrDefault()?.Outcome is { } status ? "Jobs · " + status : "Jobs";
        if (Guidance.IsVisible) UpdateGuidance();
        if (closing || Model.Descriptions is not SqliteCatalogue store) return;
        if (Model.Tab == 3 && jobs is not null) await jobs.RefreshAsync();
        var previous = lastOverview;
        lastOverview = Model.Overview;
        if (previous is null || previous.ActiveJobs != 0 && lastOverview.ActiveJobs == 0)
            await CheckRecoveryAsync(store);
        if (previous is { ActiveJobs: > 0 } && lastOverview.ActiveJobs == 0 && Model.Tab == 10 &&
            components is { PendingActivation: true, Busy: false })
            await components.RefreshAsync();
        if (previous is { ActiveJobs: > 0 } && lastOverview.ActiveJobs == 0 && Model.Tab == 7 &&
            collections.TryGetValue(CollectionKind.People, out var people))
            await people.ActivateAsync();
        if (previous is not null && previous != lastOverview &&
            (lastOverview.ActiveJobs == 0 || previous.Candidates == 0 && lastOverview.Candidates > 0))
        {
            libraryChanged = true;
            if (Model.Tab == 0) await UpdateGalleryAsync();
        }
    }

    private async Task UpdateGalleryAsync()
    {
        libraryChanged = false;
        if (gallery is not null) await gallery.RefreshAsync();
    }

    internal async Task CheckRecoveryAsync(SqliteCatalogue store)
    {
        try { RecoveryNotice.IsVisible = await Task.Run(store.NeedsRecoveryAttention); }
        catch (Microsoft.Data.Sqlite.SqliteException) { Model.SetStatus("Could not check saved plans. Open Review and recovery to retry."); }
    }

    private void Navigate(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string index }) Model.Tab = int.Parse(index, System.Globalization.CultureInfo.InvariantCulture);
    }

    private async void BrowseFolder(object? sender, RoutedEventArgs args)
    {
        if (gallery is null || Model.SelectedSource is not { } source) return;
        Model.Tab = 0;
        await gallery.BrowseFolderAsync(source.Id);
    }

    private void UpdateNavigation()
    {
        foreach (var button in Navigation.Children.OfType<Button>().Append(PinnedJobs))
            button.Classes.Set("current", button.Tag?.ToString() == Sections.SelectedIndex.ToString());
    }

    private async void ChooseFolder(object? sender, RoutedEventArgs args)
    {
        if (await PickFolder("Choose archive folder") is { } path)
        {
            Model.SelectFolder(path);
        }
    }

    private async void InspectBinding(object? sender, RoutedEventArgs args)
    {
        if (await PickFolder("Choose folder to inspect") is { } path)
        {
            await Model.InspectAsync(path);
        }
    }

    internal async Task<string?> PickFolder(string title)
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
            return folders.FirstOrDefault()?.TryGetLocalPath();
        }
        catch (Exception)
        {
            Model.SetStatus("The folder picker could not open.");
            return null;
        }
    }

    private async void RegisterSource(object? sender, RoutedEventArgs args) => await Model.RegisterAsync();
    private void DescribeFolder(object? sender, RoutedEventArgs args) => Process(sender is Button { Tag: "14" }
        ? Model.Tab == 0 ? gallery?.ContextSource : null
        : Model.SelectedSource?.Id);

    internal void Process(Guid? source, string folder = "", JobKind? focus = null, bool? recursive = null, ProcessingActivity? retry = null)
    {
        if (Model.Descriptions is not SqliteCatalogue store) return;
        processing ??= new ProcessingPanel(this, store);
        ProcessingHost.Content = processing;
        var from = Model.Tab;
        Model.Tab = 14;
        processing.Open(from, source, folder, focus, recursive, retry);
    }

    private readonly Stack<int> navigation = new();
    private bool returning;
    internal void OpenProcessingComponents() => Model.Tab = 10;

    internal void RefreshSearchMode() => gallery?.UpdateMode();

    internal void SearchPhotos()
    {
        Model.Tab = 0;
        gallery?.FocusSearch();
    }

    private void ResumePlan(object? sender, RoutedEventArgs e)
    {
        returning = true;
        Model.Tab = navigation.TryPop(out var previous) ? previous : 0;
    }
    private async void OpenSettings(object? sender, RoutedEventArgs args) => await ShowSettingsAsync(false);
    internal async Task ShowSettingsAsync(bool manual)
    {
        var settings = new WorkspaceSettingsWindow(Model, manual);
        await settings.ShowDialog(this);
        if (settings.SwitchTo is { } path) ChangeWorkspace(path);
        else if (settings.GuidedSetup) await StartSetupAsync();
        else if (settings.ShowTools && Model.Tab != 10) { Model.Tab = 10; return; }
        if (!closing && Model.Tab == 10 && components is not null) await components.RefreshAsync();
    }
    private async void OpenSetup(object? sender, RoutedEventArgs args) => await StartSetupAsync();
    private async void OpenWelcome(object? sender, RoutedEventArgs args) => await AddFolderAsync();
    internal Task AddFolderAsync() => StartSetupAsync(WorkspacePreferences.Active.WelcomeCompleted || Model.Overview.Sources != 0);
    private async Task StartSetupAsync(bool addFolder = false)
    {
        if (Model.Descriptions is not SqliteCatalogue) return;
        var setup = new WelcomeWindow(Model, addFolder);
        await setup.ShowDialog(this);
        if (closing) return;
        if (setup.SwitchTo is { } path) { UpdateGuidance(); ChangeWorkspace(path); return; }
        Model.Tab = 0;
        if (setup.ToolsActivated) gallery?.UpdateMode();
        completion = setup.Completed && !setup.ReviewProcessing
            ? new(setup.ProcessSource, setup.ProcessRecursive, setup.Discoveries, setup.ToolsActivated, setup.Deferred,
                Model.Activities.MaxBy(a => a.Summary.Id)?.Summary.Id ?? 0) : null;
        await RefreshWorkspaceAsync(wait: true);
        UpdateGuidance();
        if (setup.ReviewProcessing) Process(setup.ProcessSource, recursive: setup.ProcessRecursive);
    }

    private sealed record Completion(Guid? Source, bool Recursive, List<long> Jobs, bool Activated, bool Deferred, long PreviousJob);
    private Completion? completion;

    private void ChangeWorkspace(string path)
    {
        try
        {
            if (ArchivePaths.NormalizeRoot(path).Equals(Model.Workspace, StringComparison.OrdinalIgnoreCase))
            {
                Model.SetStatus("This workspace is already open.");
                return;
            }
            if (Model.Descriptions is SqliteCatalogue store && store.GetOverview().ActiveJobs > 0)
            {
                Model.SetStatus("Finish or cancel jobs before switching workspaces.");
                return;
            }
            if (Model.Sources.Any(source => ArchivePaths.Overlaps(path, source.BoundPath)))
            {
                Model.SetStatus("Choose a workspace separate from registered photograph folders.");
                return;
            }
            if (WorkspacePreferences.OpenWorkspace(path))
            {
                confirmedExit = true;
                Close();
            }
            else Model.SetStatus("Could not start PhotoArchive. Open the chosen workspace from the desktop application.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException or ArgumentException or System.ComponentModel.Win32Exception)
        { Model.SetStatus("Choose a writable local workspace outside your photograph folders."); }
    }

    private void DismissSetup(object? sender, RoutedEventArgs args)
    {
        completion = null;
        Guidance.IsVisible = false;
    }

    private void ReviewSetup(object? sender, RoutedEventArgs args)
    {
        if (completion is { } setup) Process(setup.Source, recursive: setup.Recursive);
    }

    private void UpdateGuidance()
    {
        var draft = WorkspacePreferences.Active.Draft;
        if (completion is { } banner && Model.Activities.Any(a =>
            a.Summary.Id > banner.PreviousJob && !banner.Jobs.Contains(a.Summary.Id)))
            completion = null;
        Guidance.IsVisible = completion is not null || draft is not null;
        ResumeSetup.IsVisible = draft is not null;
        NextTools.IsVisible = completion is not null;
        NextPlan.IsVisible = ViewJobs.IsVisible = false;
        if (draft is not null)
        {
            int folders = draft.Folders?.Length ?? 0, features = draft.Capabilities?.Length ?? 0;
            Outcome.Text = $"Setup draft saved · {folders} {(folders == 1 ? "folder" : "folders")} · {features} optional {(features == 1 ? "feature" : "features")}. Staged tools will be checked again.";
            return;
        }
        if (completion is not { } done) return;
        var workflows = Model.Activities.Where(a => done.Jobs.Contains(a.Summary.Id)).ToArray();
        var scans = workflows.SelectMany(a => a.Stages).Where(s => s.Kind == JobKind.Inventory).ToArray();
        var count = scans.Sum(s => s.Candidates);
        var working = workflows.Any(a => a.Summary.State < JobState.Completed);
        var state = done.Jobs.Count == 0 ? "Setup complete." :
            scans.Length != done.Jobs.Count ? "See Jobs for discovery results." :
            scans.Any(s => s.State == JobState.Failed) ? "Discovery failed for a folder." :
            scans.Any(s => s.State == JobState.Cancelled) ? "Discovery cancelled for a folder." :
            scans.Any(s => s.State is JobState.Paused or JobState.Waiting) ? "Discovery paused or waiting. Check Jobs." :
            scans.Any(s => s.State < JobState.Completed) ? "Discovery in progress." :
            scans.Any(s => s.Partial || s.Errors > 0) ? "Discovery finished with issues. Check Jobs." :
            scans.Any(s => s.Skipped > 0) ? $"Discovery complete. {scans.Sum(s => s.Skipped):N0} skipped." :
            "Discovery complete.";
        if (scans.Length > 0 && scans.Length == done.Jobs.Count)
            state += $" {count:N0} {(count == 1 ? "photograph" : "photographs")} found.";
        Outcome.Text = (done.Activated ? "Tools activated. " : done.Deferred ? "Activation deferred. Open Components to retry. " : "") + state + " Originals stay in their folders.";
        ViewJobs.IsVisible = done.Jobs.Count > 0;
        NextPlan.IsVisible = !working && done.Source is not null;
    }

    private async void OpenSemanticSearch(object? sender, RoutedEventArgs args)
    {
        if (Model.Descriptions is PhotoArchive.Infrastructure.Inventory.SqliteCatalogue store)
            await new SemanticSearchWindow(store, Model.Semantic, geocoder: Model.Geocoder).ShowDialog(this);
    }
    private async void OpenOcrSearch(object? sender, RoutedEventArgs args)
    {
        if (Model.Descriptions is PhotoArchive.Infrastructure.Inventory.SqliteCatalogue store)
            await new OcrSearchWindow(store, Model.Geocoder).ShowDialog(this);
    }
    private async void OpenGeographicSearch(object? sender, RoutedEventArgs args)
    {
        if (Model.Descriptions is SqliteCatalogue store)
            await new GeographicSearchWindow(store, Model.Geocoder).ShowDialog(this);
    }
    private async void FindSemanticMatches(object? sender, RoutedEventArgs args)
    {
        if (Model.Descriptions is PhotoArchive.Infrastructure.Inventory.SqliteCatalogue store && Model.SelectedImage is { } image)
            await new SemanticSearchWindow(store, Model.Semantic, image.Id, Model.Geocoder).ShowDialog(this);
    }
    private async void RefreshSource(object? sender, RoutedEventArgs args) => await Model.RefreshAsync();
    private async void StartScan(object? sender, RoutedEventArgs args) => await Model.ScanAsync();
    private async void ConfirmBinding(object? sender, RoutedEventArgs args) => await Model.ConfirmAsync();
    private async void ApplyFilters(object? sender, RoutedEventArgs args) => await Model.FilterAsync();
    private async void ExtractMetadata(object? sender, RoutedEventArgs args) => await Model.ExtractAsync(false);
    private async void ReextractMetadata(object? sender, RoutedEventArgs args) => await Model.ExtractAsync(true);
    private async void HashCurrent(object? sender, RoutedEventArgs args) => await Model.HashAsync(false);
    private async void ForceHash(object? sender, RoutedEventArgs args) => await Model.HashAsync(true);
    private async void ProcessVisual(object? sender, RoutedEventArgs args) => await Model.ProcessVisualAsync(false);
    private async void ForceVisual(object? sender, RoutedEventArgs args) => await Model.ProcessVisualAsync(true);
    private async void TabChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (!ReferenceEquals(sender, args.Source) || DataContext is not MainWindowViewModel) return;
        UpdateNavigation();
        var previous = args.RemovedItems.OfType<TabItem>().Select(item => Sections.Items.IndexOf(item)).FirstOrDefault();
        if (Sections.SelectedIndex == 0) navigation.Clear();
        else if (!returning && previous >= 0 && previous != Sections.SelectedIndex)
        {
            if (navigation.TryPeek(out var parent) && parent == Sections.SelectedIndex) navigation.Pop();
            else navigation.Push(previous);
        }
        returning = false;
        ReturnToPlan.IsVisible = Sections.SelectedIndex is not (0 or 14) && navigation.Count > 0;
        ReturnToPlan.Content = navigation.TryPeek(out var origin) && origin == 14 ? "Back to processing plan" : "Back";
        if (Sections.SelectedIndex == 0) gallery?.SyncPageSize();
        if (Sections.SelectedIndex == 14) processing?.Recheck();
        if (Sections.SelectedIndex == 3 && Model.Descriptions is SqliteCatalogue database)
        {
            jobs ??= new JobPanel(this, database);
            JobHost.Content = jobs;
            await jobs.RefreshAsync();
        }
        var collection = Sections.SelectedIndex switch
        {
            7 => (CollectionKind.People, PeopleHost),
            8 => (CollectionKind.Places, PlacesHost),
            11 => (CollectionKind.Events, EventsHost),
            12 => (CollectionKind.Albums, AlbumsHost),
            _ => default
        };
        if (collection.Item2 is { } host && Model.Descriptions is SqliteCatalogue store)
        {
            if (!collections.TryGetValue(collection.Item1, out var view))
            {
                view = new CollectionView(this, store, collection.Item1);
                collections.Add(collection.Item1, view);
                host.Content = view;
            }
            await view.ActivateAsync();
        }
        if (Sections.SelectedIndex == 10)
        {
            if (components is null)
            {
                components = new ComponentPanel(Model);
                components.Activated += () => gallery?.UpdateMode();
                components.StateChanged += () => IsEnabled = !components.Activating || !components.Busy;
                components.OpenSetup += async () => await StartSetupAsync();
                components.OpenManual += async () => await ShowSettingsAsync(true);
                ComponentHost.Content = components;
            }
            await components.RefreshAsync();
        }
        if (Sections.SelectedIndex == 13 && Model.Descriptions is SqliteCatalogue catalogue)
        {
            if (recovery is null)
            {
                recovery = new OperationPanel(catalogue);
                recovery.OperationsChanged += async () => await CheckRecoveryAsync(catalogue);
                RecoveryHost.Content = recovery;
            }
            await recovery.OpenAsync();
            libraryChanged = true;
        }
        if (Sections.SelectedIndex == 0 && libraryChanged) await UpdateGalleryAsync();
        if (ReferenceEquals(sender, args.Source) && sender is TabControl { SelectedIndex: 4 } && DataContext is MainWindowViewModel model)
        {
            if (RelationshipTabs.SelectedIndex == 0)
            {
                await model.Explorer.ApplyAsync();
            }
            else if (RelationshipTabs.SelectedIndex == 1)
            {
                await model.Visual.GroupsAsync(0);
            }
        }
    }
    private async void RelationshipChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (ReferenceEquals(sender, args.Source) && sender is TabControl tabs && DataContext is MainWindowViewModel { Tab: 4 } model)
        {
            if (tabs.SelectedIndex == 0)
            {
                await model.Explorer.ApplyAsync();
            }
            else if (tabs.SelectedIndex == 1)
            {
                await model.Visual.GroupsAsync(0);
            }
        }
    }
    private async void RefreshVisualGroups(object? sender, RoutedEventArgs args) => await Model.Visual.GroupsAsync(0);
    private async void PreviousVisualGroups(object? sender, RoutedEventArgs args) => await Model.Visual.GroupsAsync(-1);
    private async void NextVisualGroups(object? sender, RoutedEventArgs args) => await Model.Visual.GroupsAsync(1);
    private async void PreviousVisualMembers(object? sender, RoutedEventArgs args) => await Model.Visual.MembersAsync(-1);
    private async void NextVisualMembers(object? sender, RoutedEventArgs args) => await Model.Visual.MembersAsync(1);
    private async void VisualGroupChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (DataContext is MainWindowViewModel model && sender is ListBox { SelectedItem: VisualGroupRow group })
        {
            model.Visual.Group = group;
            await model.Visual.MembersAsync(0);
        }
    }
    private async void SimilarFromInventory(object? sender, RoutedEventArgs args)
    {
        if (Model.SelectedImage is { Searchable: true } item)
        {
            await FindSimilar(item.Id, item.Name);
        }
    }
    private async void SimilarFromVisualGroup(object? sender, RoutedEventArgs args)
    {
        if (Model.Visual.SelectedMember?.Member is { } item)
        {
            await FindSimilar(item.Id, item.Name);
        }
    }
    private async Task FindSimilar(Guid id, string name)
    {
        RelationshipTabs.SelectedIndex = 2;
        Model.Tab = 4;
        await Model.Visual.AnchorAsync(id, name);
    }
    internal void ReviewVisual(PhotoHit photo)
    {
        var folder = photo.Path.Contains('/') ? photo.Path[..photo.Path.LastIndexOf('/')] : "";
        Process(photo.SourceId, folder, JobKind.Visual);
    }

    private async void ChooseReference(object? sender, RoutedEventArgs args)
    {
        if (Model.Descriptions is SqliteCatalogue store &&
            await new PhotoPicker(store, null).ShowDialog<PhotoHit?>(this) is { } photo)
        {
            await Model.Visual.AnchorAsync(photo.Id, $"{photo.Name} · {photo.Source}");
            await OpenComparison(photo.Id, null, photo);
        }
        (sender as Button)?.Focus();
    }

    private async void CompareCopies(object? sender, RoutedEventArgs args)
    {
        var explorer = Model.Explorer;
        if (explorer.SelectedMember is not { } item || explorer.SelectedGroup is not { } group ||
            Model.Descriptions is not SqliteCatalogue store) return;
        var other = explorer.Members.FirstOrDefault(m => m.Id != item.Id);
        if (other is null)
        {
            try { other = (await Task.Run(() => store.DuplicateMembers(group.Group.Key, 0))).Items.FirstOrDefault(m => m.Id != item.Id); }
            catch (Exception e) when (PhotoGallery.IsReadError(e)) { Model.SetStatus("Refresh duplicate groups."); return; }
        }
        if (other is not null) await OpenComparison(item.Id, other.Id, exact: group.Group.Key.Hex);
        else Model.SetStatus("This group changed. Refresh duplicate groups.");
        (sender as Button)?.Focus();
    }

    private async void CompareCandidate(object? sender, RoutedEventArgs args)
    {
        if (Model.Visual.Reference is Guid id && Model.Visual.SelectedCandidate is { } row)
            await OpenComparison(id, row.Member.Id);
        (sender as Button)?.Focus();
    }

    private async Task OpenComparison(Guid first, Guid? second, PhotoHit? reference = null, string? exact = null)
    {
        if (Model.Descriptions is not SqliteCatalogue store) return;
        try
        {
            var (a, b) = await Task.Run(() => (store.Comparison(first), second is Guid id ? store.Comparison(id) : null));
            if (exact is not null && (a.Binary != exact && a.Photo.Availability == FileAvailability.Present ||
                b?.Binary != exact && b?.Photo.Availability == FileAvailability.Present))
            {
                Model.SetStatus("The duplicate group changed. Refresh groups and select again.");
                return;
            }
            var window = new ComparisonWindow(store, reference ?? a.Photo, b?.Photo);
            if (await window.ShowDialog<PhotoHit?>(this) is { } process) ReviewVisual(process);
        }
        catch (Exception e) when (PhotoGallery.IsReadError(e)) { Model.SetStatus("Photograph unavailable. Refresh and try again."); }
    }

    private async void RefreshCandidates(object? sender, RoutedEventArgs args) => await Model.Visual.CandidatesAsync(0);
    private async void PreviousCandidates(object? sender, RoutedEventArgs args) => await Model.Visual.CandidatesAsync(-1);
    private async void NextCandidates(object? sender, RoutedEventArgs args) => await Model.Visual.CandidatesAsync(1);
    private async void InspectVisualMember(object? sender, RoutedEventArgs args) => await InspectVisual(Model.Visual.SelectedMember?.Member);
    private async void InspectVisualCandidate(object? sender, RoutedEventArgs args) => await InspectVisual(Model.Visual.SelectedCandidate?.Member);
    private Task InspectVisual(VisualMember? member) => member is null ? Task.CompletedTask :
        ShowInspector(new InventoryRow(member.Id, member.Name, member.Path, member.Source, "", "", "",
            member.Availability.ToString(), Application.Metadata.MetadataStatus.Pending, ""));
    private async void RefreshDuplicates(object? sender, RoutedEventArgs args) => await Model.Explorer.ApplyAsync();
    private async void PreviousGroups(object? sender, RoutedEventArgs args) => await Model.Explorer.GroupsAsync(-1);
    private async void NextGroups(object? sender, RoutedEventArgs args) => await Model.Explorer.GroupsAsync(1);
    private async void PreviousMembers(object? sender, RoutedEventArgs args) => await Model.Explorer.MembersAsync(-1);
    private async void NextMembers(object? sender, RoutedEventArgs args) => await Model.Explorer.MembersAsync(1);
    private async void DuplicateGroupChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (DataContext is MainWindowViewModel model && sender is ListBox { SelectedItem: DuplicateGroupRow group })
        {
            model.Explorer.SelectedGroup = group;
            await model.Explorer.SelectAsync();
        }
    }
    private async void InspectDuplicateMember(object? sender, RoutedEventArgs args)
    {
        if (Model.Explorer.SelectedMember is { } member)
        {
            await ShowInspector(new InventoryRow(member.Id, member.Name, member.RelativePath, member.Source,
                "", "", "", member.Availability.ToString(), member.MetadataState, $"Metadata: {member.MetadataState}"));
        }
    }
    private async void InspectMetadata(object? sender, RoutedEventArgs args)
    {
        if (Model.SelectedImage is not { } row)
        {
            return;
        }
        await ShowInspector(row);
    }
    private async Task ShowInspector(InventoryRow row)
    {
        var stage = "reading stored metadata";
        try
        {
            var record = await Model.ReadMetadataAsync(row.Id);
            stage = "reading description evidence";
            var description = Model.Descriptions?.ReadDescription(row.Id);
            stage = "reading OCR evidence";
            var ocr = Model.OcrCatalogue?.ReadOcr(row.Id);
            stage = "reading geographic evidence";
            var geography = Model.Geography?.ReadGeography(row.Id);
            stage = "reading geographic enrichment";
            // DataContext belongs to the UI thread; capture services before entering the background task.
            var catalogue = Model.Descriptions as PhotoArchive.Infrastructure.Inventory.SqliteCatalogue;
            var geocoder = Model.Geocoder;
            var enrichment = await Task.Run(() => catalogue?.ReadEnrichment(row.Id, geocoder?.Availability.Identity));
            stage = "reading temporal location suggestions";
            var temporal = await Task.Run(() => catalogue?.ReadTemporalLocation(row.Id, geocoder?.Availability.Identity));
            stage = "building the metadata inspector";
            var inspector = new MetadataInspector(row, record, description, ocr, geography, enrichment, temporal, catalogue, () => geocoder?.Availability.Identity);
            stage = "opening the metadata inspector";
            await inspector.ShowDialog(this);
        }
        catch (Exception error)
        {
            var detail = error is System.Text.Json.JsonException json ? $"; JSON field {json.Path ?? "unknown"}" :
                error is Microsoft.Data.Sqlite.SqliteException sqlite ? $"; SQLite code {sqlite.SqliteErrorCode}" : "";
            var action = error is System.Text.Json.JsonException ? "Stored evidence could not be decoded. Preserve the catalogue and re-extract the affected photograph's metadata, or report this error before changing it." :
                error is Microsoft.Data.Sqlite.SqliteException ? "Check catalogue access and other running instances, then retry. Report the stage and SQLite code if it persists." :
                "Report this stage and error category; existing catalogue records have been retained.";
            Model.SetStatus($"Metadata inspection failed while {stage} ({error.GetType().Name}{detail}). {action}");
        }
    }
    private async void PreviousPage(object? sender, RoutedEventArgs args) => await Model.PageAsync(false);
    private async void NextPage(object? sender, RoutedEventArgs args) => await Model.PageAsync(true);
}
