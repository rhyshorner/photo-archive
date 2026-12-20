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
        Title = "Get started with PhotoArchive"; Width = 690; Height = 670; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var location = new TextBox { IsReadOnly = true, PlaceholderText = "Choose a photograph folder" };
        var name = new TextBox { PlaceholderText = "Source name" };
        var include = new CheckBox { Content = "Include subfolders in the first scan", IsChecked = false };
        var scan = new CheckBox { Content = "Discover photographs now", IsChecked = true };
        var metadata = new CheckBox { Content = "Extract existing metadata (optional installed ExifTool)", IsChecked = false, IsEnabled = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL")) };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "Select a folder to add photographs. You can return to setup and settings at any time." };
        var add = new Button { Content = "Add folder and continue" }; var browse = new Button { Content = "Choose photograph folder" }; var skip = new Button { Content = "Continue without adding a folder" };
        var switchWorkspace = new Button { Content = "Create or open another workspace" }; var localSettings = new Button { Content = "Configure installed optional components" };
        browse.Click += async (_, _) =>
        {
            var path = (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose photographs to catalogue" })).FirstOrDefault()?.TryGetLocalPath();
            if (path is not null) { location.Text = path; name.Text = new DirectoryInfo(path).Name; }
        };
        switchWorkspace.Click += async (_, _) =>
        {
            var path = (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose a fixed local workspace folder" })).FirstOrDefault()?.TryGetLocalPath();
            if (path is null) return;
            try { if (WorkspacePreferences.OpenWorkspace(path)) { status.Text = "Your chosen workspace opened in a new window."; Close(); } }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException or ArgumentException or System.ComponentModel.Win32Exception) { status.Text = "Choose a writable local workspace outside the archive folders."; }
        };
        localSettings.Click += async (_, _) => await new WorkspaceSettingsWindow(model).ShowDialog(this);
        void Finish()
        {
            WorkspacePreferences.Save(model.Workspace, WorkspacePreferences.Active with { WelcomeCompleted = true }); Close();
        }
        skip.Click += (_, _) => { try { Finish(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or InventoryPolicyException) { status.Text = "Setup preferences could not be saved."; } };
        add.Click += async (_, _) =>
        {
            if (model.Descriptions is not SqliteCatalogue store || string.IsNullOrWhiteSpace(location.Text) || string.IsNullOrWhiteSpace(name.Text)) { status.Text = "Choose a photograph folder and source name."; return; }
            add.IsEnabled = false; var path = location.Text; var label = name.Text; var recursive = include.IsChecked == true; var discover = scan.IsChecked == true; var extract = metadata.IsChecked == true;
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
            finally { add.IsEnabled = true; }
        };
        Content = new ScrollViewer { Content = new StackPanel { Margin = new Thickness(26), Spacing = 12, Children = {
            new TextBlock { Text = "Your photo library", FontSize = 30, FontWeight = FontWeight.SemiBold },
            new TextBlock { Text = "PhotoArchive creates a catalogue on this computer while your photographs remain in their chosen folders. Discovery reads files without modifying them.", TextWrapping = TextWrapping.Wrap },
            new TextBlock { Text = "Local workspace", FontWeight = FontWeight.SemiBold }, new SelectableTextBlock { Text = model.Workspace, TextWrapping = TextWrapping.Wrap }, switchWorkspace,
            new Separator(), new TextBlock { Text = "Add your first folder", FontSize = 20 }, location, browse, name, include, scan, metadata,
            new TextBlock { Text = "Include subfolders only when you want the scan to descend into them. Local AI is optional and stays unselected until you choose it. Publication and organised copies require verified backups and explicit plan approval.", TextWrapping = TextWrapping.Wrap },
            localSettings, new WrapPanel { Children = { add, skip } }, status } } };
    }
}
