using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.VisualIdentity;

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
            if (Model.Ready && Model.Overview.Sources == 0 && !WorkspacePreferences.Active.WelcomeCompleted) await new WelcomeWindow(Model).ShowDialog(this);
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
    private async void DescribeFolder(object? sender, RoutedEventArgs args)
    {
        if (Model.Descriptions is PhotoArchive.Infrastructure.Inventory.SqliteCatalogue store)
            await new DescriptionWindow(store, Model.SelectedSource, Model.Semantic, Model.Ocr, Model.OcrAvailability, Model.Geocoder, Model.Faces, Model.FaceAvailability, Model.Facial, Model.FacialAvailability, simple: !Model.AdvancedExperience).ShowDialog(this);
    }
    private async void OpenSettings(object? sender, RoutedEventArgs args) => await new WorkspaceSettingsWindow(Model).ShowDialog(this);
    private async void OpenWelcome(object? sender, RoutedEventArgs args) => await new WelcomeWindow(Model).ShowDialog(this);
    private async void OpenManagement(object? sender, RoutedEventArgs args)
    {
        if (Model.Descriptions is PhotoArchive.Infrastructure.Inventory.SqliteCatalogue store)
            await new ArchiveManagementWindow(store).ShowDialog(this);
    }
    private async void OpenPhotoExplorer(object? sender, RoutedEventArgs args)
    {
        if (Model.Descriptions is PhotoArchive.Infrastructure.Inventory.SqliteCatalogue store)
            await new PhotoExplorerWindow(store, Model.Semantic).ShowDialog(this);
    }
    private async void OpenAlbums(object? sender, RoutedEventArgs args)
    {
        if(Model.Descriptions is PhotoArchive.Infrastructure.Inventory.SqliteCatalogue store) await new AlbumsWindow(store).ShowDialog(this);
    }
    private async void OpenEvents(object? sender, RoutedEventArgs args)
    {
        if (Model.Descriptions is PhotoArchive.Infrastructure.Inventory.SqliteCatalogue store)
            await new EventsWindow(store).ShowDialog(this);
    }
    private async void OpenNamedPeople(object? sender, RoutedEventArgs args)
    {
        if (Model.Descriptions is PhotoArchive.Infrastructure.Inventory.SqliteCatalogue store)
            await new NamedPeopleWindow(store).ShowDialog(this);
    }
    private async void OpenPeople(object? sender, RoutedEventArgs args)
    {
        if (Model.Descriptions is PhotoArchive.Infrastructure.Inventory.SqliteCatalogue store)
            await new PeopleWindow(store).ShowDialog(this);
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
    private async void OpenSavedPlaces(object? sender, RoutedEventArgs args)
    {
        if (Model.Descriptions is PhotoArchive.Infrastructure.Inventory.SqliteCatalogue store)
            await new SavedPlacesWindow(store, Model.SelectedImage).ShowDialog(this);
    }
    private async void OpenGeographicSearch(object? sender, RoutedEventArgs args)
    {
        if (Model.Descriptions is PhotoArchive.Infrastructure.Inventory.SqliteCatalogue store)
            await new GeographicSearchWindow(store, Model.Geocoder).ShowDialog(this);
    }
    private async void OpenGeographicMap(object? sender, RoutedEventArgs args)
    {
        if (Model.Descriptions is PhotoArchive.Infrastructure.Inventory.SqliteCatalogue store)
            await new GeographicMapWindow(store, Model.Geocoder).ShowDialog(this);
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
    private async void PauseJob(object? sender, RoutedEventArgs args) => await Model.ControlAsync(JobAction.Pause);
    private async void ResumeJob(object? sender, RoutedEventArgs args) => await Model.ControlAsync(JobAction.Resume);
    private async void CancelJob(object? sender, RoutedEventArgs args) => await Model.ControlAsync(JobAction.Cancel);
}
