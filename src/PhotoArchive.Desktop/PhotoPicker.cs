using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Desktop;

internal sealed class PhotoPicker : Window
{
    private sealed record Row(PhotoHit Photo)
    {
        public override string ToString() => $"{Photo.Name} · {Photo.Source} · {Photo.Path}";
    }

    public PhotoPicker(SqliteCatalogue store, Guid? exclude)
    {
        Title = "Choose a photograph";
        Width = 660;
        Height = 510;
        MinWidth = 440;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var text = new TextBox { PlaceholderText = "Filename or folder", MaxLength = 512 };
        var find = new Button { Content = "Search library", IsDefault = true };
        var previous = new Button { Content = "Previous page" };
        var next = new Button { Content = "Next page" };
        var choose = new Button { Content = "Use photograph", IsEnabled = false };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var list = new ListBox
        {
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<Row>((row, _) =>
                new TextBlock { Text = row?.ToString(), TextWrapping = TextWrapping.Wrap })
        };
        AutomationProperties.SetName(text, "Search by filename or folder");
        AutomationProperties.SetName(list, "Library photographs");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var top = new DockPanel { Children = { find, text } };
        DockPanel.SetDock(find, Dock.Right);
        var bottom = new StackPanel { Spacing = 6, Children = { status,
            new WrapPanel { ItemSpacing = 6, LineSpacing = 4, Children = { previous, next, choose, cancel } } } };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        Content = new DockPanel { Margin = new Thickness(16), Children = { top, bottom, list } };
        var query = new PhotoQuery(Sort: PhotoSort.Name);
        var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        async Task Load(PhotoQuery requested)
        {
            if (!find.IsEnabled) return;
            previous.IsEnabled = next.IsEnabled = find.IsEnabled = false;
            list.ItemsSource = null;
            status.Text = "Searching…";
            try
            {
                var page = await Task.Run(() => store.SearchPhotos(requested, cancellation: token), token);
                if (token.IsCancellationRequested) return;
                query = requested;
                list.ItemsSource = page.Items.Where(p => p.Id != exclude).Select(p => new Row(p)).ToArray();
                status.Text = list.ItemCount == 0 ? "No other photographs on this page." : $"Page {query.Offset / query.Size + 1}";
                previous.IsEnabled = query.Offset > 0;
                next.IsEnabled = page.More && query.Offset + query.Size <= 1_000_000;
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (PhotoGallery.IsReadError(e)) { status.Text = "Library unavailable. Try again."; }
            finally { find.IsEnabled = true; }
        }
        void Accept()
        {
            if (list.SelectedItem is Row row) Close(row.Photo);
        }
        list.SelectionChanged += (_, _) => choose.IsEnabled = list.SelectedItem is Row;
        list.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Accept(); } };
        choose.Click += (_, _) => Accept();
        cancel.Click += (_, _) => Close();
        find.Click += async (_, _) => await Load(query with { Path = text.Text ?? "", Offset = 0 });
        previous.Click += async (_, _) => await Load(query with { Offset = query.Offset - query.Size });
        next.Click += async (_, _) => await Load(query with { Offset = query.Offset + query.Size });
        Opened += async (_, _) => { text.Focus(); await Load(query); };
        Closed += (_, _) => { lifetime.Cancel(); lifetime.Dispose(); };
    }
}
