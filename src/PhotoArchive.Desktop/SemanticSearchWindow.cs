using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.Semantics;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.VisualIdentity;

namespace PhotoArchive.Desktop;

internal sealed class SemanticSearchWindow : Window
{
    private sealed record Hit(SemanticMatch Match)
    {
        public override string ToString() => $"{Match.Score:F3} · {Match.Name}\n{Match.Source} / {Match.Folder}\n{Match.Description}";
    }

    public SemanticSearchWindow(SqliteCatalogue store, ISemanticProvider? provider, Guid? anchor = null,
        PhotoArchive.Application.Geography.IOfflineReverseGeocoder? geocoder = null)
    {
        Title = "Semantic search";
        Width = 950;
        Height = 720;
        var diagnostics = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var query = new TextBox { PlaceholderText = "Describe an image to find", MaxLength = 4096 };
        var sources = store.Sources();
        var source = new ComboBox { ItemsSource = new[] { "All sources" }.Concat(sources.Select(s => s.Name)).ToArray(), SelectedIndex = 0 };
        var folder = new TextBox { PlaceholderText = "Optional relative folder filter, including descendants" };
        var search = new Button { Content = anchor.HasValue ? "Find semantic matches" : "Search", IsEnabled = provider is not null };
        var cancel = new Button { Content = "Cancel search", IsEnabled = false };
        var inspect = new Button { Content = "Inspect metadata", IsEnabled = false };
        var results = new ListBox { MinHeight = 200, MaxHeight = 330 };
        var preview = new Image { Height = 200, Stretch = Stretch.Uniform };
        var status = new TextBlock
        {
            Text = provider is null ? "Configure PHOTOARCHIVE_CLIP_MODEL with the approved local CLIP files and restart PhotoArchive." :
                "Local CLIP search. Scores indicate semantic similarity and are not confidence probabilities.",
            TextWrapping = TextWrapping.Wrap
        };
        Avalonia.Automation.AutomationProperties.SetName(query, "Semantic query");
        Avalonia.Automation.AutomationProperties.SetName(folder, "Semantic folder filter");
        Avalonia.Automation.AutomationProperties.SetName(source, "Semantic source filter");
        Avalonia.Automation.AutomationProperties.SetName(results, "Semantic results");
        status.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBlock.TextProperty)
                Avalonia.Automation.AutomationProperties.SetName(status, status.Text ?? "");
        };
        results.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<Hit>((hit, _) =>
            new TextBlock { Text = hit?.ToString(), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) });
        Bitmap? bitmap = null;
        CancellationTokenSource? pending = null;
        var previewSequence = 0;
        async Task SearchAsync()
        {
            if (provider is null) return;
            pending?.Cancel();
            pending?.Dispose();
            pending = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var token = pending.Token;
            search.IsEnabled = false;
            cancel.IsEnabled = true;
            try
            {
                status.Text = "Searching locally...";
                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                float[] vector;
                if (anchor.HasValue)
                    vector = store.SemanticForOccurrence(anchor.Value, provider.Space) ??
                        throw new InvalidOperationException("Generate compatible semantic embeddings for the selected image first.");
                else
                    vector = await provider.TextAsync(query.Text ?? "", token);
                var sourceId = source.SelectedIndex > 0 ? (Guid?)sources[source.SelectedIndex - 1].Id : null;
                var selectedFolder = folder.Text?.Trim() ?? "";
                var matches = await Task.Run(() => store.SearchSemantic(provider.Space, vector, sourceId,
                    selectedFolder, exclude: anchor, cancellation: token), token);
                var coverage = await Task.Run(() => store.SemanticCoverage(provider.Space), token);
                token.ThrowIfCancellationRequested();
                results.ItemsSource = matches.Select(match => new Hit(match)).ToArray();
                diagnostics.Text = $"Search time · {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms";
                status.Text = $"{matches.Count} matches. " +
                    ($"Library · {coverage.Indexed} indexed, {coverage.Missing} unindexed. Even the closest match can be poor. " +
                    "Similarity scores are approximate. Check Jobs for missing results.");
            }
            catch (OperationCanceledException) { status.Text = "Search cancelled or timed out."; }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
            { status.Text = exception is Microsoft.ML.OnnxRuntime.OnnxRuntimeException ? "Local inference failed. Check the configured semantic model." : exception.Message; }
            finally { search.IsEnabled = true; cancel.IsEnabled = false; }
        }
        search.Click += async (_, _) => await SearchAsync();
        cancel.Click += (_, _) => pending?.Cancel();
        results.SelectionChanged += async (_, _) =>
        {
            var sequence = ++previewSequence;
            preview.Source = null;
            bitmap?.Dispose();
            bitmap = null;
            inspect.IsEnabled = results.SelectedItem is Hit;
            if (results.SelectedItem is not Hit hit) return;
            try
            {
                var bytes = await Task.Run(() =>
                {
                    var registered = store.Source(hit.Match.SourceId);
                    var files = new WindowsArchiveFileSystem();
                    var probe = InventoryService.Assess(registered, files.Probe(registered.BoundPath));
                    if (probe.Availability != SourceAvailability.Available || probe.Evidence is null)
                        throw new ArchiveReadException("PreviewSourceUnavailable");
                    using var handle = new WindowsBinaryFiles(files).OpenVisual(probe.Evidence, hit.Match.Folder);
                    var decoder = SkiaImageDecoder.ForAnalysis(store.VisualPolicy);
                    return new ModelPreprocessor(decoder).Prepare(handle.Decode(decoder, default), 512, default).Png.ToArray();
                });
                if (sequence != previewSequence) return;
                using var stream = new MemoryStream(bytes);
                bitmap = new Bitmap(stream);
                preview.Source = bitmap;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            { status.Text = "Preview unavailable. The source may be offline, changed or outside the qualified decoder formats."; }
        };
        inspect.Click += async (_, _) =>
        {
            if (results.SelectedItem is not Hit hit) return;
            var record = store.ReadMetadata(hit.Match.Occurrence);
            var row = new InventoryRow(hit.Match.Occurrence, hit.Match.Name, hit.Match.Folder, hit.Match.Source,
                "", "", "", "", record?.Status ?? MetadataStatus.Pending, "Stored metadata");
            await new MetadataInspector(row, record, store.ReadDescription(hit.Match.Occurrence), store.ReadOcr(hit.Match.Occurrence), store.ReadGeography(hit.Match.Occurrence),
                await Task.Run(() => store.ReadEnrichment(hit.Match.Occurrence, geocoder?.Availability.Identity))).ShowDialog(this);
        };
        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 12,
                Children = { SetupHelp.Back(this), query, source, folder,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { search, cancel, inspect } },
                status, results, preview, new Expander { Header = "Advanced search details", Content = diagnostics } }
            }
        };
        Closed += (_, _) => { previewSequence++; pending?.Cancel(); bitmap?.Dispose(); };
        if (anchor.HasValue) Opened += async (_, _) => await SearchAsync();
    }
}
