using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Desktop;

internal sealed partial class MainWindow : Window
{
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromSeconds(1) };
    private MainWindowViewModel Model => (MainWindowViewModel)DataContext!;

    public MainWindow()
    {
        InitializeComponent();
        refresh.Tick += async (_, _) => await Model.PollAsync();
        Opened += async (_, _) =>
        {
            refresh.Start();
            await Model.PollAsync();
        };
        Closed += (_, _) => refresh.Stop();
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

    private async Task<string?> PickFolder(string title)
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
    private async void RefreshSource(object? sender, RoutedEventArgs args) => await Model.RefreshAsync();
    private async void StartScan(object? sender, RoutedEventArgs args) => await Model.ScanAsync();
    private async void ConfirmBinding(object? sender, RoutedEventArgs args) => await Model.ConfirmAsync();
    private async void ApplyFilters(object? sender, RoutedEventArgs args) => await Model.FilterAsync();
    private async void ExtractMetadata(object? sender, RoutedEventArgs args) => await Model.ExtractAsync(false);
    private async void ReextractMetadata(object? sender, RoutedEventArgs args) => await Model.ExtractAsync(true);
    private async void InspectMetadata(object? sender, RoutedEventArgs args)
    {
        if (Model.SelectedImage is not { } row)
        {
            return;
        }
        try
        {
            var record = await Model.ReadMetadataAsync(row.Id);
            await new MetadataInspector(row, record).ShowDialog(this);
        }
        catch (Exception)
        {
            Model.SetStatus("Metadata details could not be read from the catalogue.");
        }
    }
    private async void PreviousPage(object? sender, RoutedEventArgs args) => await Model.PageAsync(false);
    private async void NextPage(object? sender, RoutedEventArgs args) => await Model.PageAsync(true);
    private async void PauseJob(object? sender, RoutedEventArgs args) => await Model.ControlAsync(JobAction.Pause);
    private async void ResumeJob(object? sender, RoutedEventArgs args) => await Model.ControlAsync(JobAction.Resume);
    private async void CancelJob(object? sender, RoutedEventArgs args) => await Model.ControlAsync(JobAction.Cancel);
}
