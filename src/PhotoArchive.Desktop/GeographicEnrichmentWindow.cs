using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.VisualIdentity;

namespace PhotoArchive.Desktop;

internal sealed class GeographicEnrichmentWindow : Window
{
    public GeographicEnrichmentWindow(SqliteCatalogue store, IOfflineReverseGeocoder? geocoder)
    {
        Title = "Offline place names and enrichment"; Width = 1000; Height = 850;
        var pack = new TextBlock { Text = "Validating installed geographic pack…", TextWrapping = TextWrapping.Wrap };
        var coverage = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var status = new TextBlock { Text = "Enrichment uses cached metadata only. Select one source and an explicit relative folder (blank means source root).", TextWrapping = TextWrapping.Wrap };
        var registered = store.Sources();
        var source = new ComboBox { ItemsSource = new[] { "All sources (search only)" }.Concat(registered.Select(s => s.Name)).ToArray(), SelectedIndex = 0 };
        var folder = new TextBox { PlaceholderText = "Relative folder; blank selects source root" };
        var recursive = new CheckBox { Content = "Include subfolders", IsChecked = false };
        var force = new CheckBox { Content = "Force geographic reprocessing", IsChecked = false };
        var start = new Button { Content = "Enrich cached coordinates", IsEnabled = false };
        var kinds = new ComboBox { ItemsSource = new[] { "Country (polygon containment)", "State/province (polygon containment)", "Nearby settlement suggestion (within 50 km)", "Australian suburb/locality (qualified approximate containment)", "Australian local government area (qualified approximate containment)" }, SelectedIndex = 0 };
        var stateFilter = new TextBox { PlaceholderText = "Optional state/territory name filter (distinguishes identical locality names)" };
        Avalonia.Automation.AutomationProperties.SetName(stateFilter, "Place state filter");
        Avalonia.Automation.AutomationProperties.SetName(kinds, "Place classification");
        var text = new TextBox { PlaceholderText = "Geographic name" };
        var search = new Button { Content = "Search place names" }; var next = new Button { Content = "Next page", IsEnabled = false };
        var inspect = new Button { Content = "Inspect selected photograph", IsEnabled = false };
        var results = new ListBox { Height = 220 };
        var preview = new Image { Height = 180, Stretch = Stretch.Uniform };
        Avalonia.Automation.AutomationProperties.SetName(source, "Place source");
        Avalonia.Automation.AutomationProperties.SetName(folder, "Place relative folder");
        Avalonia.Automation.AutomationProperties.SetName(text, "Place name");
        Avalonia.Automation.AutomationProperties.SetName(results, "Place results");
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { start } };
        long? job = null; long? after = null; GeographicNameQuery? query = null; Bitmap? bitmap = null; var sequence = 0;
        foreach (var action in new[] { JobAction.Pause, JobAction.Resume, JobAction.Cancel })
        {
            var button = new Button { Content = action.ToString() }; controls.Children.Add(button);
            button.Click += (_, _) => { if (job.HasValue) store.Control(job.Value, action); };
        }
        string? Identity() => geocoder?.Availability.Identity;
        var refreshing = false;
        async Task Refresh()
        {
            if (refreshing) return;
            refreshing = true;
            try
            {
                var p = await Task.Run(() => geocoder?.Availability);
                pack.Text = p?.Available == true ? $"Installed: {p.Version}\n{p.Bytes:N0} bytes · pack {p.Identity}\n{p.Attribution}" : "Choose an offline map pack in Components.";
                if (p?.Components is { } components) pack.Text = string.Join("\n", components.Select((item, index) => $"{(index == 0 ? "Worldwide" : "Australian")}: {(item.Available ? item.Version : "unavailable / fallback")} ? {item.Bytes:N0} bytes\n{item.Attribution}"));
                start.IsEnabled = p?.Available == true && source.SelectedIndex > 0;
                var c = await Task.Run(() => store.EnrichmentCounts(p?.Identity)); coverage.Text = $"Catalogue: {c.Current} current · {c.Ineligible} ineligible · {c.Stale} stale · {c.Pending} pending";
                if (job.HasValue)
                {
                    var j = store.Job(job.Value);
                    status.Text = ProcessingFeedback.Outcome(j) + " · " + ProcessingFeedback.Results(j) +
                        (j.LastError is { } issue ? "\n" + ProcessingFeedback.Explain(issue) : "");
                    if (j.State >= JobState.Completed) job = null;
                }
            }
            finally { refreshing = false; }
        }
        source.SelectionChanged += async (_, _) => await Refresh();
        start.Click += async (_, _) =>
        {
            try
            {
                if (source.SelectedIndex <= 0 || (await Task.Run(Identity)) is not { } identity) return;
                var scope = new DescriptionScope(folder.Text?.Trim() ?? "", recursive.IsChecked == true, force.IsChecked == true,
                    new("unused", "1", "local", "unused", "unused:unused", new string('0', 64), null, 0, true), new());
                job = store.EnqueueProcessing(registered[source.SelectedIndex - 1].Id, scope, false, false, false, false, discover: false, geography: true, geographicPackIdentity: identity);
                await Refresh();
            }
            catch (Exception e) when (e is InventoryPolicyException or ArgumentException or Microsoft.Data.Sqlite.SqliteException)
            { status.Text = "Enrichment could not be queued. Check the folder and installed pack; finish or cancel any active workflow for this source."; }
        };
        async Task Search(bool following)
        {
            search.IsEnabled = false; next.IsEnabled = false;
            try
            {
                if (!following) query = new((GeographicNameKind)kinds.SelectedIndex, text.Text ?? "", source.SelectedIndex > 0 ? registered[source.SelectedIndex - 1].Id : null,
                    folder.Text?.Trim() ?? "", recursive.IsChecked == true, Region: string.IsNullOrWhiteSpace(stateFilter.Text) ? null : stateFilter.Text.Trim());
                var page = await Task.Run(() => store.SearchGeographicNames(query! with { After = following ? after ?? 0 : 0 }, Identity()));
                results.ItemsSource = page.Items; after = page.Next;
                status.Text = $"{page.Items.Count} current matches · {query!.Kind}. Nearby matches indicate suggestions, never city/suburb containment.";
            }
            catch (Exception e) when (e is ArgumentException or Microsoft.Data.Sqlite.SqliteException)
            { status.Text = "Enter a geographic name and valid relative folder."; after = null; }
            finally { search.IsEnabled = true; next.IsEnabled = after.HasValue; }
        }
        search.Click += async (_, _) => await Search(false); next.Click += async (_, _) => await Search(true);
        results.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<GeographicNameMatch>((hit, _) => new TextBlock
        {
            Text = hit is null ? "" : $"{hit.Name} · {hit.Source}/{hit.Path}\nBoundary: {hit.Country ?? "unknown"} / {hit.AdministrativeRegion ?? "unknown"}\nAustralian locality: {hit.Locality ?? "unknown/uncertain"} ? LGA: {hit.LocalGovernmentArea ?? "unknown/uncertain"} ? feature {hit.RegionalFeature ?? "unknown"}\nNearby suggestions: {hit.NearbySettlements}",
            TextWrapping = TextWrapping.Wrap
        });
        results.SelectionChanged += async (_, _) =>
        {
            var current = ++sequence; preview.Source = null; bitmap?.Dispose(); bitmap = null;
            inspect.IsEnabled = results.SelectedItem is GeographicNameMatch;
            if (results.SelectedItem is not GeographicNameMatch hit) return;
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
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { status.Text = "Preview unavailable: source offline, changed or unsupported."; }
        };
        inspect.Click += async (_, _) =>
        {
            if (results.SelectedItem is not GeographicNameMatch hit) return;
            var metadata = store.ReadMetadata(hit.Occurrence);
            var row = new InventoryRow(hit.Occurrence, hit.Name, hit.Path, hit.Source, "", "", "", "", metadata?.Status ?? MetadataStatus.Pending, "Stored metadata");
            await new MetadataInspector(row, metadata, store.ReadDescription(hit.Occurrence), store.ReadOcr(hit.Occurrence), store.ReadGeography(hit.Occurrence), await Task.Run(() => store.ReadEnrichment(hit.Occurrence, Identity()))).ShowDialog(this);
        };
        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 10,
                Children = { SetupHelp.Back(this), new Expander { Header = "Advanced map pack details", Content = pack }, coverage, source, folder, recursive, force, controls, kinds, text, stateFilter,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { search, next } }, status, results, inspect, preview }
            }
        };
        var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += async (_, _) => await Refresh(); Opened += async (_, _) => { await Refresh(); timer.Start(); };
        Closed += (_, _) => { timer.Stop(); sequence++; bitmap?.Dispose(); };
    }
}
