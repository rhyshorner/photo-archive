using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Desktop;

internal sealed class WelcomeWindow : Window
{
    private readonly MainWindowViewModel model;
    private readonly ComponentPanel components;
    private readonly List<SetupFolder> folders = [];
    public Guid? ProcessSource { get; private set; }
    public bool ProcessRecursive { get; private set; }
    private bool reviewProcessing;
    private readonly ListBox queue = new() { MaxHeight = 155 };
    private readonly TextBox location = new() { IsReadOnly = true, PlaceholderText = "Choose a photograph folder" };
    private readonly TextBox name = new() { PlaceholderText = "Folder name" };
    private readonly CheckBox include = new() { Content = "Include subfolders", IsChecked = false };
    private readonly CheckBox scan = new() { Content = "Discover photographs in the selected folders", IsChecked = true };
    private readonly CheckBox metadata = new() { Content = "Read camera information during discovery", IsChecked = false };
    private readonly List<(CheckBox Choice, string[] Keys)> choices = [];
    private readonly TextBlock heading = Label("");
    private readonly TextBlock status = Label("");
    private readonly TextBlock review = Label("");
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
        Height = 740;
        MinWidth = 520;
        MinHeight = 490;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        components = new ComponentPanel(model, guided: true);
        components.StateChanged += UpdateActions;
        heading.Classes.Add("section");
        status.Classes.Add("muted");
        next.Classes.Add("accent");
        var buttons = new WrapPanel { ItemSpacing = 10, LineSpacing = 6, Children = { back, next, pause, skip } };
        var footer = new StackPanel { Spacing = 8, Children = { status, buttons } };
        var root = new Grid { Margin = new Thickness(24), RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 16,
            Children = { heading, page, footer } };
        Grid.SetRow(page, 1);
        Grid.SetRow(footer, 2);
        Content = root;
        pages = [Welcome(), SelectFolders(), Capabilities(), components, Review()];
        back.Click += (_, _) => ShowStep(step - 1);
        next.Click += async (_, _) =>
        {
            if (step == 1 && !string.IsNullOrWhiteSpace(location.Text) && !AddFolder()) return;
            if (step == pages.Length - 1) await FinishAsync();
            else ShowStep(step + 1);
        };
        pause.Click += (_, _) =>
        {
            if (step == 1 && !string.IsNullOrWhiteSpace(location.Text) && !AddFolder()) return;
            var chosen = choices.Where(c => c.Choice.IsChecked == true).Select(c => c.Choice.Content!.ToString()!).ToArray();
            SaveDraft(new(folders.ToArray(), chosen, scan.IsChecked == true));
        };
        skip.Click += (_, _) => SaveDraft(null);
        void SaveDraft(SetupDraft? draft)
        {
            try
            {
                WorkspacePreferences.Save(model.Workspace, WorkspacePreferences.Active with { WelcomeCompleted = true, Draft = draft });
                Close();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InventoryPolicyException)
            { status.Text = "Could not save setup preferences. Check your workspace."; }
        }
        Closing += (_, e) => e.Cancel = finishing;
        if (WorkspacePreferences.Active.Draft is { } saved)
        {
            folders.AddRange((saved.Folders ?? []).Where(f => f is not null && !string.IsNullOrWhiteSpace(f.Path) &&
                InventoryService.ValidSourceName(f.Name) && model.Sources.All(s => !s.BoundPath.Equals(f.Path, StringComparison.OrdinalIgnoreCase))));
            foreach (var choice in choices) choice.Choice.IsChecked = saved.Capabilities?.Contains(choice.Choice.Content!.ToString()!) == true;
            scan.IsChecked = saved.Discover;
            ShowStep(1);
        }
        else ShowStep(addFolder ? 1 : 0);
    }

    private static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static Control Section(params Control[] controls)
    {
        var body = new StackPanel { Spacing = 14, Margin = new Thickness(0, 4, 12, 6) };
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
            try { if (WorkspacePreferences.OpenWorkspace(path)) Close(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException or ArgumentException or System.ComponentModel.Win32Exception)
            { status.Text = "Choose a writable local workspace outside your photograph folders."; }
        };
        return Section(
            Label("Choose the folders you want to browse. Your photographs stay where they are. Discovery reads the files and saves a private catalogue on this computer."),
            Label("You can browse, organise and find duplicates without installing AI tools. Optional analysis runs locally and starts only when you choose it."),
            Label("Publishing or moving originals requires a separate preview, backup and approval."),
            new Separator(), Label("Your local workspace"), new SelectableTextBlock { Text = model.Workspace, TextWrapping = TextWrapping.Wrap }, change);
    }

    private Control SelectFolders()
    {
        var browse = new Button { Content = "Choose folder" };
        var remove = new Button { Content = "Remove from list", IsEnabled = false };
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
                name.Text = new DirectoryInfo(path).Name;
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
        queue.SelectionChanged += (_, _) => remove.IsEnabled = queue.SelectedItem is SetupFolder;
        remove.Click += (_, _) =>
        {
            if (queue.SelectedItem is SetupFolder folder) folders.Remove(folder);
            UpdateFolders();
        };
        return Section(Label("Choose individual folders. Subfolders are included only when you select them. You can add more folders later."),
            browse, location, Label("Folder name"), name, include, add, queue, remove);
    }

    private bool AddFolder()
    {
        if (!InventoryService.ValidSourceName(name.Text))
        {
            status.Text = InventoryService.SourceNameError;
            return false;
        }
        var path = location.Text!;
        if (folders.Any(f => f.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) ||
            model.Sources.Any(s => s.BoundPath.Equals(path, StringComparison.OrdinalIgnoreCase)))
        {
            status.Text = "This folder is already in your library or list.";
            return false;
        }
        folders.Add(new(path, name.Text!.Trim(), include.IsChecked == true));
        location.Text = name.Text = "";
        include.IsChecked = false;
        UpdateFolders();
        return true;
    }

    private void UpdateFolders()
    {
        queue.ItemsSource = folders.ToArray();
        queue.IsVisible = folders.Count > 0;
        status.Text = folders.Count == 0 ? "" : $"{folders.Count} folders selected";
    }

    private Control Capabilities()
    {
        var options = new List<Control> { Label("Browsing, organising and finding exact or visually similar photographs are included. Choose optional features to check on this computer.") };
        foreach (var (title, detail, keys) in ComponentPanel.Capabilities)
        {
            var choice = new CheckBox { Content = title };
            choices.Add((choice, keys));
            var hint = Label(detail);
            hint.Classes.Add("muted");
            hint.Margin = new Thickness(28, 0, 0, 0);
            options.Add(new StackPanel { Spacing = 3, Children = { choice, hint } });
        }
        return Section(options.ToArray());
    }

    private Control Review()
    {
        scan.IsCheckedChanged += (_, _) =>
        {
            metadata.IsEnabled = scan.IsChecked == true;
            if (!metadata.IsEnabled) metadata.IsChecked = false;
        };
        var process = new Button { Content = "Review processing options" };
        process.Click += async (_, _) =>
        {
            reviewProcessing = true;
            await FinishAsync();
        };
        return Section(review, scan, metadata, process,
            Label("Optional AI, duplicate checks and other analysis stay off. Choose them separately in Process photographs."));
    }

    private void ShowStep(int index)
    {
        step = index;
        heading.Text = index switch
        {
            0 => "Welcome to PhotoArchive",
            1 => "Choose photograph folders",
            2 => "What would you like to do?",
            3 => "Optional features",
            _ => "Review your setup"
        };
        status.Text = "";
        page.Content = pages[index];
        back.IsVisible = index > 0;
        pause.IsVisible = index > 0;
        next.Content = index == pages.Length - 1 ? "Open photograph gallery" : "Continue";
        if (index == 1) UpdateFolders();
        if (index == 3)
        {
            var keys = choices.Where(c => c.Choice.IsChecked == true).SelectMany(c => c.Keys);
            _ = components.RefreshAsync(keys);
        }
        if (index == 4)
        {
            scan.IsVisible = folders.Count > 0;
            metadata.IsVisible = scan.IsVisible && components.CameraReady;
            review.Text = (folders.Count == 0 ? "No folders selected. You can add them later." :
                string.Join("\n", folders.Select(f => f.ToString()))) +
                "\n\n" + components.Summary +
                (components.PendingRestart ? "\n\nReopen the workspace to activate new components. Your saved settings will be available in Components." : "");
        }
        UpdateActions();
        next.Focus();
    }

    private void UpdateActions()
    {
        next.IsEnabled = back.IsEnabled = skip.IsEnabled = pause.IsEnabled = !components.Busy && !finishing;
    }

    private async Task FinishAsync()
    {
        if (model.Descriptions is not SqliteCatalogue store) return;
        finishing = true;
        UpdateActions();
        try
        {
            components.SaveChanges();
            var discover = scan.IsChecked == true && !reviewProcessing;
            var extract = metadata.IsVisible && metadata.IsChecked == true && discover;
            var service = new InventoryService(store, new WindowsArchiveFileSystem(), TimeProvider.System);
            foreach (var folder in folders.ToArray())
            {
                var source = await Task.Run(() => service.Register(folder.Path, folder.Name));
                if (reviewProcessing && ProcessSource is null)
                {
                    ProcessSource = source.Id;
                    ProcessRecursive = folder.Recursive;
                }
                folders.Remove(folder);
                if (discover)
                {
                    await Task.Run(() => store.EnqueueProcessing(source.Id, new("", folder.Recursive, false,
                        new("unused", "1", "local", "unused", "unused", "", null, 0, false), new()),
                        extract, false, false, false, discover: true));
                }
            }
            WorkspacePreferences.Save(model.Workspace, WorkspacePreferences.Active with { WelcomeCompleted = true, Draft = null });
            if (components.PendingRestart) model.SetStatus("Settings saved. Reopen your workspace in Components to activate new tools.");
            finishing = false;
            Close();
        }
        catch (Exception e) when (e is InventoryPolicyException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or ArgumentException)
        {
            status.Text = e is InventoryPolicyException ? e.Message : "Could not finish setup. Check the folder and workspace. Registered folders are retained.";
            review.Text = string.Join("\n", folders.Select(f => f.ToString()));
        }
        finally
        {
            finishing = false;
            reviewProcessing = false;
            UpdateActions();
        }
    }
}
