using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Desktop;

internal sealed class WelcomeWindow : Window
{
    public WelcomeWindow(MainWindowViewModel model)
    {
        Title = "Get started with PhotoArchive"; Width = 710; Height = 690; MinWidth = 520; MinHeight = 470; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var location = new TextBox { IsReadOnly = true, PlaceholderText = "Choose a photograph folder" };
        var name = new TextBox { PlaceholderText = "Source name" };
        var include = new CheckBox { Content = "Include subfolders in the first scan", IsChecked = false };
        var scan = new CheckBox { Content = "Discover photographs now", IsChecked = true };
        var metadata = new CheckBox { Content = "Extract existing metadata (optional installed ExifTool)", IsChecked = false, IsEnabled = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL")) };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "Select a folder to add photographs. You can return to setup and settings at any time." };
        var add = new Button { Content = "Add folder and continue", IsEnabled = false }; var browse = new Button { Content = "Choose folder" }; var skip = new Button { Content = "Continue without adding a folder" };
        Avalonia.Automation.AutomationProperties.SetName(location, "Photograph folder"); Avalonia.Automation.AutomationProperties.SetName(name, "Source name");
        Avalonia.Automation.AutomationProperties.SetName(browse, "Choose photograph folder");
        bool adding = false;
        void UpdateAdd() => add.IsEnabled = !adding && !string.IsNullOrWhiteSpace(location.Text) && !string.IsNullOrWhiteSpace(name.Text);
        name.TextChanged += (_, _) =>
        {
            UpdateAdd();
            if (!adding && InventoryService.ValidSourceName(name.Text) && status.Text == InventoryService.SourceNameError)
                status.Text = "Review the folder and selected first-processing operations before adding it.";
        };
        var switchWorkspace = new Button { Content = "Change workspace" }; var localSettings = new Button { Content = "Configure installed optional components" };
        Avalonia.Automation.AutomationProperties.SetName(switchWorkspace, "Create or open another workspace");
        browse.Click += async (_, _) =>
        {
            var path = (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose photographs to catalogue" })).FirstOrDefault()?.TryGetLocalPath();
            if (path is not null) { location.Text = path; name.Text = new DirectoryInfo(path).Name; UpdateAdd(); status.Text = "Review the folder and selected first-processing operations before adding it."; }
        };
        switchWorkspace.Click += async (_, _) =>
        {
            var path = (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose a fixed local workspace folder" })).FirstOrDefault()?.TryGetLocalPath();
            if (path is null) return;
            try { if (WorkspacePreferences.OpenWorkspace(path)) { status.Text = "Your chosen workspace opened in a new window."; Close(); } }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException or ArgumentException or System.ComponentModel.Win32Exception) { status.Text = "Choose a writable local workspace outside the archive folders."; }
        };
        localSettings.Click += async (_, _) => await new WorkspaceSettingsWindow(model, showComponents: true).ShowDialog(this);
        void Finish()
        {
            WorkspacePreferences.Save(model.Workspace, WorkspacePreferences.Active with { WelcomeCompleted = true }); Close();
        }
        skip.Click += (_, _) => { try { Finish(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or InventoryPolicyException) { status.Text = "Setup preferences could not be saved."; } };
        add.Click += async (_, _) =>
        {
            if (model.Descriptions is not SqliteCatalogue store || string.IsNullOrWhiteSpace(location.Text) || string.IsNullOrWhiteSpace(name.Text)) { status.Text = "Choose a photograph folder and source name."; return; }
            adding = true; UpdateAdd(); var path = location.Text; var label = name.Text; var recursive = include.IsChecked == true; var discover = scan.IsChecked == true; var extract = metadata.IsChecked == true;
            try
            {
                await Task.Run(() =>
                {
                    var service = new InventoryService(store, new WindowsArchiveFileSystem(), TimeProvider.System);
                    var source = service.Register(path, label);
                    if (discover || extract) store.EnqueueProcessing(source.Id, new("", recursive, false, new("unused", "1", "local", "unused", "unused", "", null, 0, false), new()), extract, false, false, false, discover: discover || extract);
                });
                model.SetStatus("Folder registered. Follow processing in Jobs or browse photographs as they become available."); Finish();
            }
            catch (Exception error) when (error is InventoryPolicyException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or ArgumentException) { status.Text = error is InventoryPolicyException ? error.Message : "Unable to register the folder. Check its access and try again."; }
            finally { adding = false; UpdateAdd(); }
        };
        var workspaceRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { new SelectableTextBlock { Text = model.Workspace, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }, switchWorkspace } };
        Grid.SetColumn(switchWorkspace, 1);
        var folderRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { location, browse } }; Grid.SetColumn(browse, 1);
        var scope = new ScrollViewer { Content = new StackPanel { Margin = new Thickness(0, 0, 10, 0), Spacing = 7, Children = {
            new TextBlock { Text = "PhotoArchive indexes photographs in their existing folders. Discovery reads files without modifying them.", TextWrapping = TextWrapping.Wrap },
            new TextBlock { Text = "Local workspace", FontWeight = FontWeight.SemiBold }, workspaceRow,
            new Separator(), new TextBlock { Text = WorkspacePreferences.Active.WelcomeCompleted || model.Overview.Sources > 0 ? "Add a photograph folder" : "Add your first folder", FontSize = 22, FontWeight = FontWeight.SemiBold }, folderRow,
            new TextBlock { Text = "Source name" }, name, include, scan, metadata,
            new TextBlock { Text = "Local AI is optional. You can configure existing local components and choose processing later.", TextWrapping = TextWrapping.Wrap }, localSettings } } };
        add.Margin = skip.Margin = new Thickness(0, 0, 8, 5);
        var footer = new StackPanel { Spacing = 6, Children = { new Separator(), new WrapPanel { Children = { add, skip } }, new ScrollViewer { Content = status, MaxHeight = 90 } } };
        var layout = new Grid { Margin = new Thickness(18), RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = 8, Children = { scope, footer } };
        Grid.SetRow(footer, 1); Content = layout;
    }
}
