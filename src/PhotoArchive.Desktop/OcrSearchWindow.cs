using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.Ocr;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Desktop;

internal sealed class OcrSearchWindow : Window
{
    public OcrSearchWindow(SqliteCatalogue store, PhotoArchive.Application.Geography.IOfflineReverseGeocoder? geocoder = null)
    {
        Title = "OCR text search";
        Width = 850;
        Height = 600;
        var query = new TextBox { PlaceholderText = "Words or phrase appearing in a photograph", MaxLength = 512 };
        var registered = store.Sources();
        var source = new ComboBox { ItemsSource = new[] { "All sources" }.Concat(registered.Select(s => s.Name)).ToArray(), SelectedIndex = 0 };
        var folder = new TextBox { PlaceholderText = "Optional relative folder filter, including descendants" };
        var search = new Button { Content = "Search recognised text" };
        var inspect = new Button { Content = "Inspect selected result", IsEnabled = false };
        var results = new ListBox { MinHeight = 200, MaxHeight = 350 };
        results.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<OcrMatch>((match, _) =>
            new TextBlock
            {
                Text = match is null ? "" : $"{match.Name} · {match.Source} / {match.Path}\n{match.Text}",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4)
            });
        var status = new TextBlock { Text = "Literal OCR text matches. Recognised text is unverified evidence.", TextWrapping = TextWrapping.Wrap };
        Avalonia.Automation.AutomationProperties.SetName(query, "OCR query");
        Avalonia.Automation.AutomationProperties.SetName(results, "OCR results");
        search.Click += async (_, _) =>
        {
            search.IsEnabled = false;
            try
            {
                var text = query.Text ?? "";
                var selectedSource = source.SelectedIndex == 0 ? (Guid?)null : registered[source.SelectedIndex - 1].Id;
                var relative = folder.Text?.Trim() ?? "";
                var matches = await Task.Run(() => store.SearchOcr(text, selectedSource, relative));
                results.ItemsSource = matches;
                status.Text = $"{matches.Count} current OCR text matches (maximum 100).";
            }
            catch (Exception exception) when (exception is ArgumentException or Microsoft.Data.Sqlite.SqliteException)
            { status.Text = "Enter a word or phrase and a valid relative folder filter."; }
            finally { search.IsEnabled = true; }
        };
        results.SelectionChanged += (_, _) => inspect.IsEnabled = results.SelectedItem is OcrMatch;
        inspect.Click += async (_, _) =>
        {
            if (results.SelectedItem is not OcrMatch match) return;
            var metadata = store.ReadMetadata(match.Occurrence);
            var row = new InventoryRow(match.Occurrence, match.Name, match.Path, match.Source, "", "", "", "",
                metadata?.Status ?? MetadataStatus.Pending, "Stored metadata");
            await new MetadataInspector(row, metadata, store.ReadDescription(match.Occurrence), store.ReadOcr(match.Occurrence), store.ReadGeography(match.Occurrence),
                await Task.Run(() => store.ReadEnrichment(match.Occurrence, geocoder?.Availability.Identity))).ShowDialog(this);
        };
        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children = { SetupHelp.Back(this), query, source, folder, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { search, inspect } }, status, results }
        };
    }
}
