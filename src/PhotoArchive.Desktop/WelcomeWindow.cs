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
    private readonly TextBlock selection = Label("");
    private readonly bool firstSetup = !WorkspacePreferences.Active.WelcomeCompleted || WorkspacePreferences.Active.Draft?.FirstSetup == true;
    private readonly TextBlock[] steps = new[] { "Welcome", "Folders", "Features", "Components", "Review" }
        .Select(name => new TextBlock { Text = name, HorizontalAlignment = HorizontalAlignment.Center, FontSize = 13 }).ToArray();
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
        heading.FontSize = 26;
        heading.FontWeight = FontWeight.Bold;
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
        var buttons = new WrapPanel { ItemSpacing = 8, LineSpacing = 5, Children = { back, next, pause, skip } };
        var nav = new DockPanel { Children = { appearance, buttons } };
        appearance.VerticalAlignment = VerticalAlignment.Bottom;
        DockPanel.SetDock(appearance, Dock.Right);
        hint.Classes.Add("muted");
        var footer = new StackPanel { Spacing = 6, Children = { status, hint, nav } };
        var progress = new Avalonia.Controls.Primitives.UniformGrid { Columns = steps.Length };
        progress.Children.AddRange(steps);
        var panel = new Border { Child = heading, Padding = new Thickness(12, 8), CornerRadius = new(7) };
        panel.Bind(Border.BackgroundProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("LibrarySelected"));
        var title = new StackPanel { Spacing = 8, Children = { indicator, progress, panel } };
        footer.Children.Insert(0, new Separator());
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
            if (step == 3 && !await components.ConfirmIncompleteAsync()) return;
            if (step == pages.Length - 1) await FinishAsync();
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
            e.Cancel = !SaveDraft(new(folders.ToArray(), ChosenNames(), scan.IsChecked == true, step, components.Staged, metadata.IsChecked == true, firstSetup));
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
            status.Text = "Draft resumed. Check staged tools before finishing.";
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
        const string workspaceHelp = "Your workspace is the folder on this computer that holds your photo list, settings and private decisions. Changing it saves this draft.";
        AutomationProperties.SetHelpText(change, workspaceHelp);
        ToolTip.SetTip(change, Label(workspaceHelp));
        ToolTip.SetShowDelay(change, 650);
        change.GotFocus += (_, _) => ToolTip.SetIsOpen(change, true);
        change.LostFocus += (_, _) => ToolTip.SetIsOpen(change, false);
        change.Click += async (_, _) =>
        {
            var path = (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose a fixed local workspace folder" })).FirstOrDefault()?.TryGetLocalPath();
            if (path is null) return;
            try { SwitchTo = ArchivePaths.NormalizeRoot(path); Close(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException or ArgumentException or System.ComponentModel.Win32Exception)
            { status.Text = "Choose a writable local workspace outside your photograph folders."; }
        };
        return Section(
            Label("Choose folders to browse. Your photos stay in place. The catalogue and optional analysis stay on this computer."),
            Label("Keep a separate backup of your photographs. Writing metadata to a photograph or XMP sidecar requires your approval."),
            new Separator(), Label("Your local workspace"),
            new SelectableTextBlock { Text = model.Workspace, TextWrapping = TextWrapping.Wrap }, change,
            Label(workspaceHelp));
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
        var all = new Button { Content = "Select all" };
        all.Click += (_, _) => { foreach (var item in choices) item.Choice.IsChecked = true; };
        var help = SetupHelp.Explain("Local AI and faces", SetupHelp.Intelligence);
        DockPanel.SetDock(help, Dock.Right);
        var options = new List<Control> {
            Label(firstSetup ? "All features are selected by default. Deselect any features you don't wish to use."
                : "Review your optional features. Choose which tools to check."),
            new DockPanel { LastChildFill = false, Children = { help, all } }
        };
        var saved = WorkspacePreferences.Active.Features;
        selection.FontWeight = FontWeight.SemiBold;
        AutomationProperties.SetLiveSetting(selection, AutomationLiveSetting.Polite);
        void Summarize()
        {
            var count = ChosenNames().Length;
            selection.Text = count == choices.Count ? "All features selected" : $"{count} of {choices.Count} features selected";
        }
        foreach (var (title, detail, keys) in ComponentPanel.Capabilities)
        {
            var choice = new CheckBox { Content = title, IsChecked = saved?.Contains(title) ?? firstSetup };
            choice.IsCheckedChanged += (_, _) => Summarize();
            choices.Add((choice, keys));
            AutomationProperties.SetHelpText(choice, detail);
            ToolTip.SetTip(choice, detail);
            options.Add(choice);
        }
        Summarize();
        options.Add(new Separator());
        options.Add(selection);
        return Section(options.ToArray());
    }

    private Control Review()
    {
        defer.IsCheckedChanged += (_, _) =>
        {
            if (defer.IsChecked == true) metadata.IsChecked = false;
            metadata.IsEnabled = defer.IsChecked != true;
        };
        return Section(review, defer, new Separator(),
            new TextBlock { Text = "What happens next?", FontWeight = FontWeight.SemiBold },
            Label("Finish setup saves your choices. Discovery lists your photographs for browsing. To analyse them, review a processing plan and approve it separately."));
    }

    private async Task ChooseNextAsync()
    {
        var dialog = new Window { Title = "Setup complete", Width = 520, Height = 420, MinWidth = 390,
            MinHeight = 300, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var browse = new Button { Content = "Discover and browse", Classes = { "accent" } };
        var prepare = new Button { Content = "Review processing plan" };
        var later = new Button { Content = "Browse without discovery", IsCancel = true };
        browse.Click += (_, _) => dialog.Close(1);
        prepare.Click += (_, _) => dialog.Close(2);
        later.Click += (_, _) => dialog.Close(0);
        dialog.Content = new ScrollViewer { Content = new StackPanel { Margin = new Thickness(20), Spacing = 12, Children = {
            new TextBlock { Classes = { "section" }, Text = "Your folders are ready" },
            Label("Discovery lists the photographs in your selected folders. You can browse them while discovery runs."),
            metadata, browse, new Separator(),
            Label("Processing can also find duplicates and analyse your photographs. Review the operations and time required before starting."),
            prepare, later } } };
        dialog.Opened += (_, _) => browse.Focus();
        var choice = await dialog.ShowDialog<int>(this);
        ReviewProcessing = choice == 2;
        scan.IsChecked = choice == 1;
    }

    private void ReviewHint()
    {
        hint.Text = !firstSetup && step != 4 ? "Finish later saves a draft. Skip discards it." : "";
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
        Group("Folders", folders.Select(f => $"{f.Name} · {Scope(f)}"));
        var pending = components.Group(ToolGroup.Pending).ToArray();
        var missing = components.Group(ToolGroup.NeedsSetup).ToArray();
        review.Children.Add(new Separator());
        Group("Selected features", [selection.Text ?? "None"]);
        Group("Tool readiness", [$"{components.Group(ToolGroup.Active).Count()} active · {pending.Length} verified for activation when setup finishes · {missing.Length} need attention"]);
        if (missing.Length > 0) Group("Check tools", missing);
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
        metadata.IsVisible = folders.Count > 0 && components.CameraReady && choices[0].Choice.IsChecked == true;
        if (!metadata.IsVisible) metadata.IsChecked = false;
        ReviewHint();
    }

    private void ShowStep(int index)
    {
        step = index;
        ReviewHint();
        indicator.Text = $"Step {step + 1} of {pages.Length}";
        for (var i = 0; i < steps.Length; i++)
        {
            var current = i == index;
            var label = steps[i];
            label.FontWeight = current ? FontWeight.Bold : FontWeight.Normal;
            label.TextDecorations = current ? TextDecorations.Underline : null;
            label.Bind(TextBlock.ForegroundProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(
                current ? "LibraryAccent" : "LibraryMuted"));
            AutomationProperties.SetName(label, $"{label.Text}, step {i + 1} of {steps.Length}" + (current ? ", current step" : ""));
        }
        heading.Text = index switch
        {
            0 => "Welcome to PhotoArchive",
            1 => "Choose photograph folders",
            2 => "What would you like to do?",
            3 => "Check optional tools",
            _ => "Review setup"
        };
        status.Text = "";
        page.Content = pages[index];
        back.IsVisible = index > 0;
        skip.IsVisible = pause.IsVisible = !firstSetup && index != 4;
        next.Content = index == pages.Length - 1 ? "Finish setup" : "Continue";
        if (index == 1) UpdateFolders();
        if (index == 3)
        {
            var keys = choices.Where(c => c.Choice.IsChecked == true).SelectMany(c => c.Keys);
            _ = components.RefreshAsync(keys, ChosenNames());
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
        next.IsEnabled = back.IsEnabled = skip.IsEnabled = pause.IsEnabled = !components.Busy && !finishing;
        page.IsEnabled = appearance.IsEnabled = !finishing;
    }

    private async Task FinishAsync()
    {
        if (finishing || model.Descriptions is not SqliteCatalogue store) return;
        finishing = true;
        UpdateActions();
        try
        {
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
            var registered = new List<(StorageSource Source, SetupFolder Folder)>();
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
                registered.Add((source, folder));
            }
            var preferences = WorkspacePreferences.Active;
            WorkspacePreferences.Save(model.Workspace, preferences with { WelcomeCompleted = true, Draft = null, Features = ChosenNames() });
            Completed = true;
            scan.IsChecked = false;
            if (registered.Count > 0)
            {
                status.Stop();
                await ChooseNextAsync();
            }
            if (scan.IsChecked == true && !ReviewProcessing)
            {
                var extract = metadata.IsVisible && metadata.IsChecked == true;
                foreach (var (source, folder) in registered)
                {
                    Discoveries.Add(await Task.Run(() => store.EnqueueProcessing(source.Id, new("", folder.Recursive, false,
                        new("unused", "1", "local", "unused", "unused", "", null, 0, false), new()),
                        extract, false, false, false, discover: true, expectedBinding: source.Binding)));
                }
            }

            finishing = false;
            Close();
        }
        catch (Exception e) when (e is InventoryPolicyException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or ArgumentException)
        {
            status.Text = e is InventoryPolicyException ? e.Message : "Could not finish setup. Check the folder and workspace. Registered folders are retained.";
            if (Completed)
            {
                model.SetStatus("Setup saved. Check Jobs and review the folders before retrying discovery.");
                finishing = false;
                Close();
            }
            else UpdateReview();
        }
        finally
        {
            finishing = false;
            status.Stop();
            UpdateActions();
        }
    }
}
