using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.AiExperiments;

namespace PhotoArchive.Desktop;

internal sealed class WelcomeWindow : Window
{
    private readonly MainWindowViewModel model;
    private readonly ComponentPanel components;
    private readonly List<SetupFolder> folders = [];
    public Guid? ProcessSource { get; private set; }
    public bool ProcessRecursive { get; private set; }
    public bool Completed { get; private set; }
    public bool ReviewProcessing { get; private set; }
    public bool ToolsActivated { get; private set; }
    public List<long> Discoveries { get; } = [];
    public string? SwitchTo { get; private set; }
    private bool savedExit;
    private readonly CheckBox defer = new() { Content = "Finish without activating tools or reading camera details", IsVisible = false };
    public bool Deferred { get; private set; }
    private readonly StackPanel queue = new() { Spacing = 10 };
    private SetupFolder? editing;
    private readonly TextBox location = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, PlaceholderText = "No folder chosen" };
    private readonly TextBox name = new() { PlaceholderText = "Folder name" };
    private readonly CheckBox include = new() { Content = "Include subfolders", IsChecked = false };
    private readonly CheckBox scan = new() { Content = "Discover photographs in the selected folders", IsChecked = true };
    private readonly CheckBox metadata = new() { Content = "Read camera information during discovery", IsChecked = false };
    private readonly List<(CheckBox Choice, string[] Keys)> choices = [];
    private readonly TextBlock heading = Label("");
    private readonly SetupActivity status = new();
    private readonly StackPanel review = new() { Spacing = 8 };
    private readonly TextBlock hint = Label("");
    private readonly TextBlock route = Label("");
    private readonly Button process = new() { Content = "Review processing options" };
    private readonly TextBlock indicator = Label("");
    private readonly Button appearance = new();
    private readonly Button cancelEdit = new() { Content = "Cancel edit", IsVisible = false };
    private readonly Button back = new() { Content = "Back" };
    private readonly Button next = new() { Content = "Continue" };
    private readonly Button skip = new() { Content = "Skip setup" };
    private readonly Button pause = new() { Content = "Finish later" };
    private readonly Button add = new() { Content = "Add folder to list", IsEnabled = false };
    private readonly ContentControl page = new();
    private readonly Control[] pages;
    private int step;
    private bool finishing;

    public WelcomeWindow(MainWindowViewModel model, bool addFolder = false)
    {
        this.model = model;
        Title = "Get started with PhotoArchive";
        Width = 800;
        Height = 710;
        MinWidth = 520;
        MinHeight = 490;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        components = new ComponentPanel(model, guided: true);
        components.StateChanged += UpdateActions;
        heading.Classes.Add("section");
        components.Activated += () => ToolsActivated = true;
        indicator.Classes.Add("muted");
        void ThemeLabel()
        {
            appearance.Content = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark ? "☀  Light mode" : "☾  Dark mode";
        }
        ActualThemeVariantChanged += (_, _) => ThemeLabel();
        ThemeLabel();
        AutomationProperties.SetName(appearance, "Switch light or dark appearance");
        appearance.Click += (_, _) =>
        {
            var theme = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark ? "Light" : "Dark";
            try
            {
                WorkspacePreferences.Save(model.Workspace, WorkspacePreferences.Active with { Theme = theme });
                WorkspaceSettingsWindow.ApplyTheme();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InventoryPolicyException)
            { status.Text = "Could not save appearance. Check workspace access."; }
        };
        next.Classes.Add("accent");
        var buttons = new WrapPanel { ItemSpacing = 8, LineSpacing = 5, Children = { back, next, process, pause, skip } };
        var nav = new DockPanel { Children = { appearance, buttons } };
        appearance.VerticalAlignment = VerticalAlignment.Bottom;
        DockPanel.SetDock(appearance, Dock.Right);
        hint.Classes.Add("muted");
        var footer = new StackPanel { Spacing = 6, Children = { status, hint, nav } };
        var title = new StackPanel { Spacing = 3, Children = { indicator, heading } };
        var root = new Grid { Margin = new Thickness(20), RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 10,
            Children = { title, page, footer } };
        Grid.SetRow(page, 1);
        Grid.SetRow(footer, 2);
        Content = root;
        pages = [Welcome(), SelectFolders(), Capabilities(), components, Review()];
        back.Click += (_, _) =>
        {
            if (step != 1 || string.IsNullOrWhiteSpace(location.Text) || AddFolder()) ShowStep(step - 1);
        };
        next.Click += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(location.Text) && !AddFolder()) return;
            if (step == pages.Length - 1) await FinishAsync(false);
            else ShowStep(step + 1);
        };
        pause.Click += (_, _) => Close();
        skip.Click += (_, _) =>
        {
            if (SaveDraft(null)) Close();
        };
        bool SaveDraft(SetupDraft? draft)
        {
            try
            {
                WorkspacePreferences.Save(model.Workspace, WorkspacePreferences.Active with { WelcomeCompleted = true, Draft = draft });
                savedExit = true;
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InventoryPolicyException)
            {
                status.Text = e is InventoryPolicyException ? e.Message : "Could not save setup preferences. Check your workspace.";
                return false;
            }
        }
        Closing += (_, e) =>
        {
            if (finishing) { e.Cancel = true; return; }
            if (savedExit || Completed) return;
            if (step == 1 && !string.IsNullOrWhiteSpace(location.Text) && !AddFolder()) { e.Cancel = true; return; }
            e.Cancel = !SaveDraft(new(folders.ToArray(), ChosenNames(), scan.IsChecked == true, step, components.Staged, metadata.IsChecked == true));
        };
        if (WorkspacePreferences.Active.Draft is { } saved)
        {
            folders.AddRange((saved.Folders ?? []).Where(f => f is not null && !string.IsNullOrWhiteSpace(f.Path) &&
                InventoryService.ValidSourceName(f.Name) && model.Sources.All(s => !s.BoundPath.Equals(f.Path, StringComparison.OrdinalIgnoreCase))));
            foreach (var choice in choices) choice.Choice.IsChecked = saved.Capabilities?.Contains(choice.Choice.Content!.ToString()!) == true;
            scan.IsChecked = saved.Discover;
            metadata.IsChecked = saved.ReadCamera;
            components.Restore(saved.Staged);
            ShowStep(Math.Clamp(saved.Step, 0, 3));
            status.Text = "Resumed saved draft. Staged tools need fresh checks. Approve trusted executables again before use.";
        }
        else ShowStep(addFolder ? 1 : 0);
    }

    private string[] ChosenNames() => choices.Where(c => c.Choice.IsChecked == true).Select(c => (string)c.Choice.Content!).ToArray();

    private static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static Control Section(params Control[] controls)
    {
        var body = new StackPanel { Spacing = 9, Margin = new Thickness(0, 4, 12, 6) };
        body.Children.AddRange(controls);
        return new ScrollViewer { Content = body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    }

    private Control Welcome()
    {
        var change = new Button { Content = "Change workspace" };
        change.Click += async (_, _) =>
        {
            var path = (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose a fixed local workspace folder" })).FirstOrDefault()?.TryGetLocalPath();
            if (path is null) return;
            try { SwitchTo = ArchivePaths.NormalizeRoot(path); Close(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException or ArgumentException or System.ComponentModel.Win32Exception)
            { status.Text = "Choose a writable local workspace outside your photograph folders."; }
        };
        return Section(
            Label("Choose the folders you want to browse. Your photographs stay where they are. Discovery reads the files and saves a private catalogue on this computer."),
            Label("You can browse, organise and find duplicates without installing AI tools. Optional analysis runs locally and starts only when you choose it."),
            Label("Publishing writes details locally, never online. Changing or moving originals requires a separate preview, verified backup and approval."),
            new WrapPanel { ItemSpacing = 6, LineSpacing = 5, Children = {
                SetupHelp.Explain("discovery and workspace", SetupHelp.Library),
                SetupHelp.Explain("publishing metadata", SetupHelp.Publication),
                SetupHelp.Explain("backups", SetupHelp.Recovery) } },
            new Separator(), Label("Your local workspace"), new SelectableTextBlock { Text = model.Workspace, TextWrapping = TextWrapping.Wrap }, change, Label("Changing workspace saves this setup draft and closes the current workspace. Save any other edits first."));
    }

    private Control SelectFolders()
    {
        var browse = new Button { Content = "Choose folder" };
        AutomationProperties.SetName(browse, "Choose photograph folder");
        AutomationProperties.SetName(location, "Photograph folder");
        AutomationProperties.SetName(name, "Source name");
        AutomationProperties.SetName(queue, "Folders to add");
        browse.Click += async (_, _) =>
        {
            try
            {
                var path = (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose a photograph folder" })).FirstOrDefault()?.TryGetLocalPath();
                if (path is null) return;
                location.Text = path;
                if (editing is null)
                {
                    name.Text = new DirectoryInfo(path).Name;
                    cancelEdit.Content = "Clear folder";
                    cancelEdit.IsVisible = true;
                }
                status.Text = "";
                name.Focus();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            { status.Text = "The folder picker could not open. Try again."; }
        };
        name.TextChanged += (_, _) =>
        {
            add.IsEnabled = !string.IsNullOrWhiteSpace(location.Text) && !string.IsNullOrWhiteSpace(name.Text);
            if (InventoryService.ValidSourceName(name.Text) && status.Text == InventoryService.SourceNameError) status.Text = "";
        };
        add.Click += (_, _) => AddFolder();
        cancelEdit.Click += (_, _) => ResetEditor();
        return Section(browse, Label("Photograph folder on disk"), location,
            Label("Display name · changing this won’t rename the folder on disk."), name,
            new WrapPanel { ItemSpacing = 10, LineSpacing = 4, Children = { include, add, cancelEdit } },
            new Separator(), queue);
    }

    private void ResetEditor()
    {
        editing = null;
        location.Text = name.Text = "";
        add.Content = "Add folder to list";
        include.IsChecked = cancelEdit.IsVisible = add.IsEnabled = false;
        UpdateFolders();
    }

    private bool AddFolder()
    {
        if (!InventoryService.ValidSourceName(name.Text))
        {
            status.Text = InventoryService.SourceNameError;
            return false;
        }
        var path = location.Text!;
        if (ArchivePaths.Overlaps(path, model.Workspace) || folders.Any(f => f != editing && ArchivePaths.Overlaps(f.Path, path)) ||
            model.Sources.Any(s => ArchivePaths.Overlaps(s.BoundPath, path)))
        {
            status.Text = "Choose a separate folder. This one matches, contains or sits inside another selected folder, a registered folder or your workspace.";
            return false;
        }
        var selected = new SetupFolder(path, name.Text!.Trim(), include.IsChecked == true);
        if (editing is null) folders.Add(selected);
        else folders[folders.IndexOf(editing)] = selected;
        ResetEditor();
        return true;
    }

    private static string Scope(SetupFolder folder) => folder.Recursive ? "Including subfolders" : "This folder only";

    private void UpdateFolders()
    {
        status.Text = "";
        queue.Children.Clear();
        queue.Children.Add(Label(folders.Count switch
        {
            0 => "Selected folders · none yet. Choose a folder above or add one later.",
            1 => "1 folder selected",
            _ => $"{folders.Count} folders selected"
        }));
        foreach (var folder in folders)
        {
            var edit = new Button { Content = "Edit", IsEnabled = editing is null };
            var remove = new Button { Content = "Remove", IsEnabled = editing is null };
            AutomationProperties.SetName(edit, "Edit " + folder.Name);
            AutomationProperties.SetName(remove, "Remove " + folder.Name);
            edit.Click += (_, _) =>
            {
                editing = folder;
                location.Text = folder.Path;
                name.Text = folder.Name;
                include.IsChecked = folder.Recursive;
                add.Content = "Save changes";
                cancelEdit.Content = "Cancel edit";
                cancelEdit.IsVisible = add.IsEnabled = true;
                UpdateFolders();
                name.Focus();
                name.BringIntoView();
            };
            remove.Click += (_, _) => { folders.Remove(folder); UpdateFolders(); };
            var title = Label(folder.Name + "  ·  " + Scope(folder));
            title.FontWeight = FontWeight.SemiBold;
            var actions = new WrapPanel { ItemSpacing = 6, Children = { edit, remove } };
            var row = new DockPanel { Children = { actions, title } };
            DockPanel.SetDock(actions, Dock.Right);
            queue.Children.Add(new StackPanel { Children = { row,
                new SelectableTextBlock { Text = folder.Path, TextWrapping = TextWrapping.Wrap } } });
        }
    }

    private Control Capabilities()
    {
        var recommended = new Button { Content = "Recommended" };
        var all = new Button { Content = "Select all" };
        var none = new Button { Content = "Clear selection" };
        recommended.Click += (_, _) =>
        {
            var hardware = ComputerResources.Read(model.Workspace);
            var camera = hardware.Supported && hardware.AvailableMemory is > 0 && hardware.FreeDisk is > 0 &&
                (File.Exists(ComponentPanel.ConfiguredPath(LocalComponents.Exif)) ||
                 LocalComponents.Candidates(LocalComponents.Exif, model.Workspace, AppContext.BaseDirectory).Any(File.Exists));
            foreach (var item in choices) item.Choice.IsChecked = camera && item.Choice == choices[0].Choice;
            status.Text = camera ? "Start with camera information. Verify the tool next." : "Start with browsing. Add camera information later in Components.";
        };
        all.Click += (_, _) => { foreach (var item in choices) item.Choice.IsChecked = true; status.Text = ""; };
        none.Click += (_, _) => { foreach (var item in choices) item.Choice.IsChecked = false; status.Text = ""; };
        var options = new List<Control> {
            Label("Browsing and duplicate checks are included. Choose extras to check next. Nothing downloads or analyses photos here. Missing tools can wait."),
            new WrapPanel { ItemSpacing = 6, LineSpacing = 5, Children = { recommended, all, none, SetupHelp.Explain("local AI and faces", SetupHelp.Intelligence) } }
        };
        foreach (var (title, detail, keys) in ComponentPanel.Capabilities)
        {
            var choice = new CheckBox { Content = title };
            choices.Add((choice, keys));
            var hint = Label(detail);
            hint.Classes.Add("muted");
            hint.Margin = new Thickness(28, 0, 0, 0);
            options.Add(new StackPanel { Children = { choice, hint } });
        }
        return Section(options.ToArray());
    }

    private Control Review()
    {
        scan.IsCheckedChanged += (_, _) =>
        {
            metadata.IsEnabled = scan.IsChecked == true && defer.IsChecked != true;
            if (!metadata.IsEnabled) metadata.IsChecked = false;
            ReviewHint();
        };
        metadata.IsCheckedChanged += (_, _) => ReviewHint();
        defer.IsCheckedChanged += (_, _) =>
        {
            if (defer.IsChecked == true) metadata.IsChecked = false;
            metadata.IsEnabled = scan.IsChecked == true && defer.IsChecked != true;
        };
        process.Click += async (_, _) => await FinishAsync(true);
        return Section(review, defer, new Separator(),
            Label("Open gallery · register all listed folders and run only the checked steps below."), scan, metadata,
            route,
            SetupHelp.Explain("discovery", SetupHelp.Library));
    }

    private void ReviewHint()
    {
        if (step != 4)
        {
            hint.Text = "Finish later saves a draft for rechecking. Skip discards setup choices. Saved tools stay configured.";
            return;
        }
        var discovery = folders.Count == 0 || scan.IsChecked != true ? "no discovery" :
            metadata.IsChecked == true ? "discover photos and read camera details" : "discover photos only";
        hint.Text = $"Gallery · {discovery}. Review · nothing starts" +
            (folders.Count == 0 ? "." : $", first folder ({Scope(folders[0])}).");
    }

    private void UpdateReview()
    {
        review.Children.Clear();
        void Group(string title, IEnumerable<string> items)
        {
            var label = Label(title);
            label.FontWeight = FontWeight.SemiBold;
            review.Children.Add(label);
            review.Children.Add(Label(string.Join("\n", items.DefaultIfEmpty("None"))));
        }
        Group("Photograph folders", folders.Select(f => $"{f.Name} · {Scope(f)}\n{f.Path}"));
        Group("Optional features", [string.Join("  ·  ", ChosenNames().DefaultIfEmpty("Browsing only"))]);
        Group("Active now", components.Group(ToolGroup.Active));
        Group("Will activate on finish", components.Group(ToolGroup.Pending));
        Group("Needs setup · browsing still works", components.Group(ToolGroup.NeedsSetup));
        if (components.HasUnverifiedSelections)
            review.Children.Add(Label("Only verified choices can be saved. Return to Check tools to verify pending selections or finish without them."));
        var links = new WrapPanel { ItemSpacing = 6, LineSpacing = 4 };
        foreach (var (text, index) in new[] { ("Edit folders", 1), ("Edit features", 2), ("Check tools", 3) })
        {
            var link = new Button { Content = text };
            link.Click += (_, _) => ShowStep(index);
            links.Children.Add(link);
        }
        review.Children.Add(links);
        route.Text = folders.Count > 0 ? $"Review processing options · register folders and review {folders[0].Name} ({Scope(folders[0])}). Nothing starts. Other folders wait." :
            "Review processing options · choose a registered folder there. Nothing starts.";
        scan.IsVisible = folders.Count > 0;
        metadata.IsVisible = scan.IsVisible && components.CameraReady;
        if (!scan.IsVisible || scan.IsChecked != true) metadata.IsChecked = false;
        if (scan.IsVisible && !metadata.IsVisible && metadata.IsChecked == true)
        {
            metadata.IsVisible = true;
            review.Children.Add(Label("Camera information was requested. Check and activate the camera tool or clear the camera choice before opening the gallery."));
        }
        ReviewHint();
    }

    private void ShowStep(int index)
    {
        step = index;
        ReviewHint();
        indicator.Text = $"Step {step + 1} of {pages.Length}   ·   Welcome   /   Folders   /   Features   /   Components   /   Review";
        heading.Text = index switch
        {
            0 => "Welcome to PhotoArchive",
            1 => "Choose photograph folders",
            2 => "What would you like to do?",
            3 => "Set up optional tools",
            _ => "Review your setup"
        };
        status.Text = "";
        page.Content = pages[index];
        back.IsVisible = index > 0;
        process.IsVisible = index == 4;
        skip.IsVisible = index != 4;
        next.Content = index == pages.Length - 1 ? "Open photograph gallery" : "Continue";
        if (index == 1) UpdateFolders();
        if (index == 3)
        {
            var keys = choices.Where(c => c.Choice.IsChecked == true).SelectMany(c => c.Keys);
            _ = components.RefreshAsync(keys);
        }
        if (index == 4)
        {
            defer.IsChecked = defer.IsVisible = false;
            UpdateReview();
        }
        UpdateActions();
        next.Focus();
    }

    private void UpdateActions()
    {
        next.IsEnabled = back.IsEnabled = skip.IsEnabled = process.IsEnabled = pause.IsEnabled = !components.Busy && !finishing;
        page.IsEnabled = appearance.IsEnabled = !finishing;
    }

    private async Task FinishAsync(bool reviewProcessing)
    {
        if (finishing || model.Descriptions is not SqliteCatalogue store) return;
        finishing = true;
        UpdateActions();
        try
        {
            if (!reviewProcessing && scan.IsChecked == true && metadata.IsChecked == true && !components.CameraReady)
            {
                status.Text = "Return to Check tools or clear Read camera information. Discovery hasn’t started.";
                return;
            }
            Deferred = defer.IsChecked == true;
            if (!Deferred)
            {
                try { await components.ActivateAsync(status); }
                catch (Exception e) when (e is InventoryPolicyException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or ArgumentException)
                {
                    defer.IsVisible = true;
                    UpdateReview();
                    defer.BringIntoView();
                    status.Text = (e is InventoryPolicyException ? e.Message : "Could not activate tools. Check file and workspace access.") +
                        " Retry or finish without activation. Unsaved tools will need setup later.";
                    return;
                }
            }
            var discover = scan.IsChecked == true && !reviewProcessing;
            var extract = metadata.IsVisible && metadata.IsChecked == true && discover;
            var service = new InventoryService(store, new WindowsArchiveFileSystem(), TimeProvider.System);
            int done = 0, total = folders.Count;
            foreach (var folder in folders.ToArray())
            {
                status.Start("Registering folders…", done++, total);
                var source = await Task.Run(() => service.Register(folder.Path, folder.Name));
                if (ProcessSource is null)
                {
                    ProcessSource = source.Id;
                    ProcessRecursive = folder.Recursive;
                }
                folders.Remove(folder);
                if (discover)
                {
                    Discoveries.Add(await Task.Run(() => store.EnqueueProcessing(source.Id, new("", folder.Recursive, false,
                        new("unused", "1", "local", "unused", "unused", "", null, 0, false), new()),
                        extract, false, false, false, discover: true, expectedBinding: source.Binding)));
                }
            }
            WorkspacePreferences.Save(model.Workspace, WorkspacePreferences.Active with { WelcomeCompleted = true, Draft = null });
            Completed = true;
            ReviewProcessing = reviewProcessing;
            finishing = false;
            Close();
        }
        catch (Exception e) when (e is InventoryPolicyException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or ArgumentException)
        {
            status.Text = e is InventoryPolicyException ? e.Message : "Could not finish setup. Check the folder and workspace. Registered folders are retained.";
            UpdateReview();
        }
        finally
        {
            finishing = false;
            status.Stop();
            UpdateActions();
        }
    }
}
