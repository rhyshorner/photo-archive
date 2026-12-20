using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Microsoft.Win32;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Desktop;

internal sealed class WorkspaceSettingsWindow : Window
{
    public WorkspaceSettingsWindow(MainWindowViewModel model)
    {
        Title = "Workspace settings"; Width = 760; Height = 790;
        var prefs = WorkspacePreferences.Active;
        var mode = new ComboBox { ItemsSource = Enum.GetNames<ExperienceMode>(), SelectedIndex = (int)prefs.Mode };
        Avalonia.Automation.AutomationProperties.SetName(mode, "Experience mode");
        var theme = new ComboBox { ItemsSource = new[] { "System", "Light", "Dark" }, SelectedIndex = prefs.Theme == "Dark" ? 2 : prefs.Theme == "Light" ? 1 : 0 };
        var hash = new NumericUpDown { Minimum = 1, Maximum = 4, Value = prefs.HashReaders }; var visual = new NumericUpDown { Minimum = 1, Maximum = 2, Value = prefs.VisualReaders };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "Optional installed components can be configured here. Component and performance changes apply on reopening the workspace." };
        var capability = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "Checking local capabilities…" };
        var components = new StackPanel { Spacing = 6 }; var fields = new Dictionary<string, TextBox>();
        foreach (var (key, label) in WorkspacePreferences.ComponentNames)
        {
            var configured = Environment.GetEnvironmentVariable(key);
            var field = new TextBox { PlaceholderText = label, Text = prefs.Components?.GetValueOrDefault(key) ?? (File.Exists(configured) || Directory.Exists(configured) ? configured : "") };
            Avalonia.Automation.AutomationProperties.SetName(field, label); fields[key] = field;
            var browse = new Button { Content = "Browse" }; var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { field, browse } }; Grid.SetColumn(browse, 1);
            browse.Click += async (_, _) =>
            {
                try
                {
                    if (key is "PHOTOARCHIVE_EXIFTOOL" or "PHOTOARCHIVE_FACE_MODEL" or "PHOTOARCHIVE_FACIAL_MODEL")
                    { var selected = (await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = label })).FirstOrDefault()?.TryGetLocalPath(); if (selected is not null) field.Text = selected; }
                    else { var selected = (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = label })).FirstOrDefault()?.TryGetLocalPath(); if (selected is not null) field.Text = selected; }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { status.Text = "The component picker could not open."; }
            };
            components.Children.Add(new TextBlock { Text = label }); components.Children.Add(row);
        }
        var backup = new TextBox { Text = prefs.DefaultBackup ?? "", PlaceholderText = "Optional default independent backup folder" }; var chooseBackup = new Button { Content = "Choose backup folder" };
        chooseBackup.Click += async (_, _) => { var path = (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Default backup folder" })).FirstOrDefault()?.TryGetLocalPath(); if (path is not null) backup.Text = path; };
        var save = new Button { Content = "Save workspace settings" }; var reopen = new Button { Content = "Reopen workspace to apply components" }; var other = new Button { Content = "Create / open another workspace" };
        save.Click += (_, _) =>
        {
            try
            {
                var paths = fields.ToDictionary(x => x.Key, x => (x.Value.Text ?? "").Trim());
                foreach (var (key, path) in paths)
                {
                    if (path.Length == 0) continue;
                    var exists = key is "PHOTOARCHIVE_EXIFTOOL" or "PHOTOARCHIVE_FACE_MODEL" or "PHOTOARCHIVE_FACIAL_MODEL" ? File.Exists(path) : Directory.Exists(path);
                    if (!Path.IsPathFullyQualified(path) || !exists) throw new InventoryPolicyException("Select an existing absolute path for " + WorkspacePreferences.ComponentNames[key] + ".");
                }
                if (!string.IsNullOrWhiteSpace(backup.Text) && (!Path.IsPathFullyQualified(backup.Text) || !Directory.Exists(backup.Text))) throw new InventoryPolicyException("Select an existing backup folder.");
                var selected = new WorkspacePreferences((ExperienceMode)mode.SelectedIndex, theme.SelectedItem as string ?? "System", WorkspacePreferences.Active.WelcomeCompleted, paths, (int)(hash.Value ?? 1), (int)(visual.Value ?? 1), backup.Text);
                WorkspacePreferences.Save(model.Workspace, selected); model.RefreshExperience(); ApplyTheme(); status.Text = "Settings saved. Reopen the workspace to apply component and performance changes.";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InventoryPolicyException or ArgumentException) { status.Text = e is InventoryPolicyException ? e.Message : "Settings could not be saved. Check the workspace and component paths."; }
        };
        void Launch(string workspace)
        {
            try { status.Text = WorkspacePreferences.OpenWorkspace(workspace) ? "Workspace opened in a new window. Close this window and its PhotoArchive instance when ready." : "Launch the desktop executable with the chosen workspace."; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException or ArgumentException or System.ComponentModel.Win32Exception) { status.Text = "Workspace could not open. Choose a fixed local folder with write access."; }
        }
        reopen.Click += (_, _) => Launch(model.Workspace);
        other.Click += async (_, _) => { var path = (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Create or open a local catalogue workspace" })).FirstOrDefault()?.TryGetLocalPath(); if (path is not null) Launch(path); };
        var content = new StackPanel { Margin = new Thickness(20), Spacing = 10, Children = {
            new TextBlock { Text = "Workspace and preferences", FontSize = 24, FontWeight = FontWeight.SemiBold }, new SelectableTextBlock { Text = model.Workspace, TextWrapping = TextWrapping.Wrap }, other,
            new TextBlock { Text = "Appearance and experience", FontSize = 18 }, mode, theme,
            new TextBlock { Text = "Local capability", FontSize = 18 }, capability,
            new TextBlock { Text = "Optional local processing components", FontSize = 18 }, components,
            new TextBlock { Text = "Concurrent hash reads (fixed storage)" }, hash, new TextBlock { Text = "Concurrent visual reads" }, visual,
            new TextBlock { Text = "Privacy and backups", FontSize = 18 }, new TextBlock { Text = "Processing stays local. Optional inference weights must be supplied separately. The workspace contains private metadata and biometrics; protect its backups and access. File publication and copy plans require explicit approval and verified backup.", TextWrapping = TextWrapping.Wrap }, backup, chooseBackup,
            new WrapPanel { Children = { save, reopen } }, status } };
        Content = new ScrollViewer { Content = content };
        Opened += async (_, _) =>
        {
            try { capability.Text = await Task.Run(() => Hardware(model)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { capability.Text = "Some local hardware details are unavailable."; }
        };
    }

    internal static void ApplyTheme()
    {
        if (Avalonia.Application.Current is { } app) app.RequestedThemeVariant = WorkspacePreferences.Active.Theme switch
        { "Dark" => Avalonia.Styling.ThemeVariant.Dark, "Light" => Avalonia.Styling.ThemeVariant.Light, _ => Avalonia.Styling.ThemeVariant.Default };
    }
    private static string Hardware(MainWindowViewModel model)
    {
        string? cpu = null; var displays = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"); cpu = key?.GetValue("ProcessorNameString") as string;
            using var adapters = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            foreach (var name in adapters?.GetSubKeyNames() ?? []) { using var adapter = adapters!.OpenSubKey(name); if (adapter?.GetValue("DriverDesc") is string display) displays.Add(display); }
        }
        var memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1073741824d; var free = new DriveInfo(Path.GetPathRoot(model.Workspace)!).AvailableFreeSpace / 1073741824d;
        return $"{RuntimeInformation.OSArchitecture} · {cpu ?? "CPU"} · {Environment.ProcessorCount} logical processors\nMemory limit visible to .NET: {memory:F1} GiB · workspace volume free: {free:F1} GiB\nDisplay adapters: {(displays.Count == 0 ? "unknown" : string.Join(", ", displays.Distinct()))}\n" +
            $"{model.ProviderStatus}\nSemantic search: {(model.Semantic is null ? "optional model unavailable" : "available")}\n{model.OcrAvailability}\n{model.FaceAvailability}\n{model.FacialAvailability}\n" +
            (memory < 12 ? "Start with inventory and metadata. Consider the lightweight installed description model and small folder scopes." : "Start with a small folder and monitor memory. The existing ONNX profiles use local CPU inference; display adapters alone do not establish GPU inference support.");
    }
}
