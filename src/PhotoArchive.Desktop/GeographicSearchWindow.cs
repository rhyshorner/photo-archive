using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.VisualIdentity;

namespace PhotoArchive.Desktop;

internal sealed class GeographicSearchWindow : Window
{
    public GeographicSearchWindow(SqliteCatalogue store, IOfflineReverseGeocoder? geocoder = null)
    {
        Title = "Geographic search"; Width = 980; Height = 850;
        var places = new Button { Content = "Offline place names and enrichment" };
        places.Click += async (_, _) => await new GeographicEnrichmentWindow(store, geocoder).ShowDialog(this);
        TextBox Field(string name, string initial)
        {
            var field = new TextBox { PlaceholderText = name, Text = initial, Width = 140 };
            Avalonia.Automation.AutomationProperties.SetName(field, name); return field;
        }
        var latitude = Field("Centre latitude", "0"); var longitude = Field("Centre longitude", "0"); var radius = Field("Radius kilometres", "10");
        var south = Field("South latitude", "-90"); var west = Field("West longitude", "-180");
        var north = Field("North latitude", "90"); var east = Field("East longitude", "180");
        var mode = new ComboBox { ItemsSource = new[] { "Radius (kilometres)", "Bounding box (west > east crosses date line)" }, SelectedIndex = 0 };
        var centres = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { latitude, longitude, radius } };
        var bounds = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { south, west, north, east }, IsVisible = false };
        mode.SelectionChanged += (_, _) => { centres.IsVisible = mode.SelectedIndex == 0; bounds.IsVisible = mode.SelectedIndex == 1; };
        var registered = store.Sources();
        var source = new ComboBox { ItemsSource = new[] { "All sources" }.Concat(registered.Select(s => s.Name)).ToArray(), SelectedIndex = 0 };
        Avalonia.Automation.AutomationProperties.SetName(source, "Geographic source");
        Avalonia.Automation.AutomationProperties.SetName(mode, "Geographic mode");
        var folder = Field("Geographic relative folder", ""); folder.Width = 500;
        var recursive = new CheckBox { Content = "Include subfolders", IsChecked = true };
        var search = new Button { Content = "Search geography" }; var next = new Button { Content = "Next page", IsEnabled = false };
        var rebuild = new Button { Content = "Rebuild cached geography" }; var cancel = new Button { Content = "Cancel", IsEnabled = false };
        var inspect = new Button { Content = "Inspect selected photograph", IsEnabled = false };
        var coverage = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var status = new TextBlock { Text = "Current, resolved WGS84 observations only. Distances use a spherical approximation. No maps or network requests.", TextWrapping = TextWrapping.Wrap };
        var results = new ListBox { Height = 240 }; var preview = new Image { Height = 180, Stretch = Stretch.Uniform };
        Avalonia.Automation.AutomationProperties.SetName(results, "Geographic results");
        results.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<GeographicMatch>((hit, _) => new TextBlock
        {
            Text = hit is null ? "" : FormattableString.Invariant($"{hit.Name} · {hit.Source} / {hit.Path}\n{hit.Latitude:F6}, {hit.Longitude:F6}") +
            (hit.DistanceMetres is { } distance ? FormattableString.Invariant($" · {distance:F0} m") : ""),
            TextWrapping = TextWrapping.Wrap
        });
        CancellationTokenSource? pending = null; GeographicQuery? lastQuery = null; long? after = null; Bitmap? bitmap = null; var sequence = 0;
        static double Number(TextBox field) => double.Parse(field.Text ?? "", NumberStyles.Float, CultureInfo.InvariantCulture);
        async Task Coverage()
        {
            var selected = source.SelectedIndex > 0 ? (Guid?)registered[source.SelectedIndex - 1].Id : null;
            var c = await Task.Run(() => store.GeographicCounts(selected));
            coverage.Text = $"Source coverage (all folders): {c.Valid} valid · {c.Searchable} searchable WGS84 · {c.UnknownOrUnsupportedDatum} unknown/unsupported datum · " +
                $"{c.Missing} missing/unprojected · {c.Invalid} invalid · {c.Conflicting} conflicting · {c.Incomplete} incomplete · {c.Stale} stale";
        }
        async Task Search(bool following)
        {
            pending?.Cancel(); pending?.Dispose(); pending = new(); var token = pending.Token;
            search.IsEnabled = false; next.IsEnabled = false; rebuild.IsEnabled = false; cancel.IsEnabled = true;
            try
            {
                if (!following)
                {
                    var id = source.SelectedIndex > 0 ? (Guid?)registered[source.SelectedIndex - 1].Id : null;
                    lastQuery = mode.SelectedIndex == 0 ? new(Latitude: Number(latitude), Longitude: Number(longitude), RadiusMetres: Number(radius) * 1000,
                        Source: id, Folder: folder.Text?.Trim() ?? "", Recursive: recursive.IsChecked == true) :
                        new(Box: new(Number(south), Number(west), Number(north), Number(east)), Source: id, Folder: folder.Text?.Trim() ?? "", Recursive: recursive.IsChecked == true);
                }
                var query = lastQuery! with { After = following ? after ?? 0 : 0 };
                var page = await Task.Run(() => store.SearchGeography(query, token), token);
                results.ItemsSource = page.Items; after = page.Next; status.Text = $"{page.Items.Count} current matches on this page, ordered by catalogue occurrence. " +
                    (after.HasValue ? "More results are available." : "End of results.");
                await Coverage();
            }
            catch (Exception error) when (error is ArgumentException or FormatException or OverflowException or Microsoft.Data.Sqlite.SqliteException)
            { status.Text = "Enter valid decimal-degree coordinates, a non-negative radius or ordered latitude bounds, and a relative folder. Use a dot for decimals."; after = null; }
            catch (OperationCanceledException) { status.Text = "Geographic operation cancelled."; }
            finally { search.IsEnabled = true; rebuild.IsEnabled = true; cancel.IsEnabled = false; next.IsEnabled = after.HasValue; }
        }
        search.Click += async (_, _) => await Search(false); next.Click += async (_, _) => await Search(true); cancel.Click += (_, _) => pending?.Cancel();
        rebuild.Click += async (_, _) =>
        {
            pending?.Cancel(); pending?.Dispose(); pending = new(); var token = pending.Token;
            search.IsEnabled = false; rebuild.IsEnabled = false; next.IsEnabled = false; cancel.IsEnabled = true;
            try
            {
                var id = source.SelectedIndex > 0 ? (Guid?)registered[source.SelectedIndex - 1].Id : null;
                var result = await store.RebuildGeographyAsync(id, folder.Text?.Trim() ?? "", recursive.IsChecked == true, token);
                status.Text = $"Cached geography: {result.Updated} updated, {result.Reused} compatible records reused. Originals were not opened.";
                await Coverage();
            }
            catch (OperationCanceledException) { status.Text = "Rebuild cancelled. Completed batches persist; repeat to resume."; }
            catch (Exception error) when (error is ArgumentException or Microsoft.Data.Sqlite.SqliteException or System.Text.Json.JsonException)
            { status.Text = "Rebuild unavailable. Check the relative folder and catalogue metadata; retry to resume completed batches."; }
            finally { search.IsEnabled = true; rebuild.IsEnabled = true; cancel.IsEnabled = false; }
        };
        results.SelectionChanged += async (_, _) =>
        {
            var current = ++sequence; preview.Source = null; bitmap?.Dispose(); bitmap = null; inspect.IsEnabled = results.SelectedItem is GeographicMatch;
            if (results.SelectedItem is not GeographicMatch hit) return;
            try
            {
                var bytes = await Task.Run(() =>
                {
                    var registeredSource = store.Source(hit.SourceId); var files = new WindowsArchiveFileSystem();
                    var probe = InventoryService.Assess(registeredSource, files.Probe(registeredSource.BoundPath));
                    if (probe.Availability != SourceAvailability.Available || probe.Evidence is null) throw new ArchiveReadException("PreviewUnavailable");
                    using var handle = new WindowsBinaryFiles(files).OpenVisual(probe.Evidence, hit.Path);
                    var decoder = new SkiaImageDecoder(store.VisualPolicy);
                    return new ModelPreprocessor(decoder).Prepare(handle.Decode(decoder, default), 512, default).Png.ToArray();
                });
                if (current != sequence) return;
                using var stream = new MemoryStream(bytes); bitmap = new Bitmap(stream); preview.Source = bitmap;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { status.Text = "Preview unavailable: source offline, changed or unsupported."; }
        };
        inspect.Click += async (_, _) =>
        {
            if (results.SelectedItem is not GeographicMatch hit) return;
            var metadata = store.ReadMetadata(hit.Occurrence);
            var row = new InventoryRow(hit.Occurrence, hit.Name, hit.Path, hit.Source, "", "", "", "", metadata?.Status ?? MetadataStatus.Pending, "Stored metadata");
            await new MetadataInspector(row, metadata, store.ReadDescription(hit.Occurrence), store.ReadOcr(hit.Occurrence), store.ReadGeography(hit.Occurrence),
                await Task.Run(() => store.ReadEnrichment(hit.Occurrence, geocoder?.Availability.Identity)),catalogue:store).ShowDialog(this);
        };
        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 10,
                Children ={SetupHelp.Back(this),places,mode,
            new TextBlock {Text="Radius: centre latitude, longitude, kilometres. Box: south, west, north, east (decimal degrees).",TextWrapping=TextWrapping.Wrap},centres,bounds,source,folder,recursive,
            new StackPanel {Orientation=Orientation.Horizontal,Spacing=8,Children={search,next,rebuild,cancel}},coverage,status,results,inspect,preview}
            }
        };
        Opened += async (_, _) => await Coverage();
        Closed += (_, _) => { sequence++; pending?.Cancel(); bitmap?.Dispose(); };
    }
}
