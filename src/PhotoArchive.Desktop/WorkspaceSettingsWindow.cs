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
    public WorkspaceSettingsWindow(MainWindowViewModel model, bool showComponents = false)
    {
        Title = "Workspace settings"; Width = 760; Height = 790; MinWidth = 540; MinHeight = 470;
        var prefs = WorkspacePreferences.Active;
        var mode = new ComboBox { ItemsSource = Enum.GetNames<ExperienceMode>(), SelectedIndex = (int)prefs.Mode };
        Avalonia.Automation.AutomationProperties.SetName(mode, "Experience mode");
        var theme = new ComboBox { ItemsSource = new[] { "System", "Light", "Dark" }, SelectedIndex = prefs.Theme == "Dark" ? 2 : prefs.Theme == "Light" ? 1 : 0 };
        var hash = new NumericUpDown { Minimum = 1, Maximum = 4, Value = prefs.HashReaders }; var visual = new NumericUpDown { Minimum = 1, Maximum = 2, Value = prefs.VisualReaders };
        Avalonia.Automation.AutomationProperties.SetName(theme, "Colour theme");
        Avalonia.Automation.AutomationProperties.SetName(hash, "Concurrent hash reads");
        Avalonia.Automation.AutomationProperties.SetName(visual, "Concurrent visual reads");
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "Optional installed components can be configured here. Component and performance changes apply on reopening the workspace." };
        var capability = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "Checking local capabilities…" };
        var components = new StackPanel { Spacing = 6 }; var fields = new Dictionary<string, TextBox>();
        foreach (var (key, label) in WorkspacePreferences.ComponentNames)
        {
            var configured = Environment.GetEnvironmentVariable(key);
            var field = new TextBox { PlaceholderText = label, Text = prefs.Components?.GetValueOrDefault(key) ?? (File.Exists(configured) || Directory.Exists(configured) ? configured : "") };
            Avalonia.Automation.AutomationProperties.SetName(field, label); fields[key] = field;
            var browse = new Button { Content = "Browse" }; var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { field, browse } }; Grid.SetColumn(browse, 1);
            Avalonia.Automation.AutomationProperties.SetName(browse, "Browse " + label);
            var fileComponent = key is "PHOTOARCHIVE_EXIFTOOL" or "PHOTOARCHIVE_FACE_MODEL" or "PHOTOARCHIVE_FACIAL_MODEL";
            string description = key switch
            {
                "PHOTOARCHIVE_EXIFTOOL" => "Read existing photograph metadata",
                "PHOTOARCHIVE_CLIP_MODEL" => "Visual meaning search and similarity",
                "PHOTOARCHIVE_OCR_DATA" => "Recognise visible text",
                "PHOTOARCHIVE_FACE_MODEL" => "Detect face regions locally",
                "PHOTOARCHIVE_FACIAL_MODEL" => "Suggest recurring faces for human review",
                "PHOTOARCHIVE_GEO_PACK" => "Offline country and regional place names",
                _ => "Optional detailed Australian place names"
            };
            var availability = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
            void UpdateAvailability()
            {
                var path = field.Text?.Trim() ?? "";
                var overridden = WorkspacePreferences.IsEnvironmentOverride(key);
                var activePath = Environment.GetEnvironmentVariable(key)?.Trim() ?? "";
                var effective = overridden ? activePath : path;
                var exists = fileComponent ? File.Exists(effective) : Directory.Exists(effective);
                var ready = key switch
                {
                    "PHOTOARCHIVE_EXIFTOOL" => File.Exists(activePath),
                    "PHOTOARCHIVE_CLIP_MODEL" => model.Semantic is not null,
                    "PHOTOARCHIVE_OCR_DATA" => model.Ocr is not null,
                    "PHOTOARCHIVE_FACE_MODEL" => model.Faces is not null,
                    "PHOTOARCHIVE_FACIAL_MODEL" => model.Facial is not null,
                    "PHOTOARCHIVE_GEO_PACK" => model.Geocoder?.Availability.Components?.ElementAtOrDefault(0)?.Available == true,
                    "PHOTOARCHIVE_AU_GEO_PACK" => model.Geocoder?.Availability.Components?.ElementAtOrDefault(1)?.Available == true,
                    _ => false
                };
                var setting = effective.Length == 0 ? "Not configured. Choose an installed file or folder to enable this optional feature." :
                    !exists ? "Configured but unavailable. Check the selected file or folder." :
                    !string.Equals(effective, activePath, StringComparison.OrdinalIgnoreCase) ? "Path available. Save settings and reopen the workspace to activate it." :
                    ready ? "Available and ready. Use Process folder to analyse your photographs." :
                    "Path available, but readiness is unconfirmed. Reopen and check Installed capabilities in Process folder.";
                if (overridden) setting += prefs.Mode == ExperienceMode.Simple
                    ? " A launch setting controls this component. Ask your supplier before changing it."
                    : $" Environment override active ({key}). Saved values apply after it is removed.";
                availability.Text = description + " · " + setting;
            }
            field.TextChanged += (_, _) => UpdateAvailability(); UpdateAvailability();
            browse.Click += async (_, _) =>
            {
                try
                {
                    if (fileComponent)
                    { var selected = (await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = label })).FirstOrDefault()?.TryGetLocalPath(); if (selected is not null) field.Text = selected; }
                    else { var selected = (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = label })).FirstOrDefault()?.TryGetLocalPath(); if (selected is not null) field.Text = selected; }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { status.Text = "The component picker could not open."; }
            };
            components.Children.Add(new TextBlock { Text = prefs.Mode == ExperienceMode.Simple ? description : label, FontWeight = FontWeight.SemiBold }); components.Children.Add(row); components.Children.Add(availability);
        }
        var backup = new TextBox { Text = prefs.DefaultBackup ?? "", PlaceholderText = "Optional default independent backup folder" }; var chooseBackup = new Button { Content = "Choose backup folder" };
        Avalonia.Automation.AutomationProperties.SetName(backup, "Default independent backup folder");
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
        ScrollViewer Section(params Control[] children)
        {
            var panel = new StackPanel { Margin = new Thickness(4, 10, 12, 8), Spacing = 10 }; panel.Children.AddRange(children);
            return new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        }
        var general = new TabItem { Header = "Workspace", Content = Section(
            new TextBlock { Text = "Local workspace", FontWeight = FontWeight.SemiBold }, new SelectableTextBlock { Text = model.Workspace, TextWrapping = TextWrapping.Wrap }, other,
            new TextBlock { Text = "Experience mode", FontWeight = FontWeight.SemiBold }, mode,
            new TextBlock { Text = "Simple shows the main library workflows. Advanced exposes specialist tools; Developer includes technical evidence.", TextWrapping = TextWrapping.Wrap },
            new TextBlock { Text = "Colour theme", FontWeight = FontWeight.SemiBold }, theme,
            new Expander { Header = "Local hardware and installed capabilities", Content = capability }) };
        var local = new TabItem { Header = "Local components", Content = Section(
            new TextBlock { Text = "Choose components already installed by your supplier. These optional tools run locally. Save settings and reopen to activate changes, then use Process folder. Component readiness and completed photograph processing are separate.", TextWrapping = TextWrapping.Wrap }, components,
            new TextBlock { Text = "Check processing in Jobs. Not started means photographs still need analysis. Completed means the selected stage finished; missing dates or locations may simply be absent from the photograph. Completed with warnings or errors needs review. Failed means that stage could not finish; read its message before retrying.", TextWrapping = TextWrapping.Wrap }) };
        var storage = new TabItem { Header = "Backups & speed", Content = Section(
            new TextBlock { Text = "Privacy and backups", FontWeight = FontWeight.SemiBold },
            new TextBlock { Text = "The workspace contains private metadata and biometric evidence. Protect the catalogue and its backups. Archive operations require explicit plan approval and a verified independent backup.", TextWrapping = TextWrapping.Wrap },
            backup, chooseBackup, new TextBlock { Text = "Concurrent hash reads (fixed storage)" }, hash, new TextBlock { Text = "Concurrent visual reads" }, visual) };
        Avalonia.Automation.AutomationProperties.SetName(storage, "Backups and performance");
        var tabs = new TabControl { ItemsSource = new[] { general, local, storage }, SelectedIndex = showComponents ? 1 : 0 };
        save.Margin = reopen.Margin = new Thickness(0, 0, 8, 5);
        var footer = new StackPanel { Spacing = 6, Children = { new Separator(), new WrapPanel { Children = { save, reopen } }, new ScrollViewer { Content = status, MaxHeight = 90 } } };
        var layout = new Grid { Margin = new Thickness(16), RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = 8, Children = { tabs, footer } };
        Grid.SetRow(footer, 1); Content = layout;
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
            try { using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"); cpu = key?.GetValue("ProcessorNameString") as string; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
            try
            {
                using var adapters = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
                foreach (var name in adapters?.GetSubKeyNames() ?? []) { using var adapter = adapters!.OpenSubKey(name); if (adapter?.GetValue("DriverDesc") is string display) displays.Add(display); }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        var memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1073741824d; string free;
        try { free = $"{new DriveInfo(Path.GetPathRoot(model.Workspace)!).AvailableFreeSpace / 1073741824d:F1} GiB"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { free = "unavailable"; }
        return $"{RuntimeInformation.OSArchitecture} · {cpu ?? "CPU"} · {Environment.ProcessorCount} logical processors\nMemory limit visible to .NET: {memory:F1} GiB · workspace volume free: {free}\nDisplay adapters: {(displays.Count == 0 ? "unknown" : string.Join(", ", displays.Distinct()))}\n" +
            $"{model.ProviderStatus}\nSemantic search: {(model.Semantic is null ? "optional model unavailable" : "available")}\n{model.OcrAvailability}\n{model.FaceAvailability}\n{model.FacialAvailability}\n" +
            (memory < 12 ? "Start with inventory and metadata. Consider the lightweight installed description model and small folder scopes." : "Start with a small folder and monitor memory. The existing ONNX profiles use local CPU inference; display adapters alone do not establish GPU inference support.");
    }
}
