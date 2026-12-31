using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Desktop;

internal sealed class AlbumsWindow : Window
{
    public AlbumsWindow(SqliteCatalogue store, Guid? initial = null)
    {
        Title = "Albums"; Width = 850; Height = 630;
        var albums = new ListBox { Height = 220 }; var name = new TextBox { PlaceholderText = "Album name" };
        var description = new TextBox { PlaceholderText = "Optional description", MaxLength = 2000, AcceptsReturn = true, Height = 75, TextWrapping = TextWrapping.Wrap };
        Avalonia.Automation.AutomationProperties.SetName(name, "Album name");
        Avalonia.Automation.AutomationProperties.SetName(description, "Album description");
        var archived = new CheckBox { Content = "Include archived albums" }; var create = new Button { Content = "Create album" }; var rename = new Button { Content = "Rename album" }; var archive = new Button { Content = "Archive / restore" };
        var remove = new Button { Content = "Remove from album", IsEnabled = false };
        var browse = new Button { Content = "Browse album photographs" }; var refresh = new Button { Content = "Refresh albums" };
        var members = new ListBox { Height = 300, SelectionMode = SelectionMode.Multiple };
        members.SelectionChanged += (_, _) =>
        {
            var count = members.SelectedItems?.Count ?? 0;
            remove.IsEnabled = count > 0;
            remove.Content = count > 0 ? $"Remove {count} from album" : "Remove from album";
        };
        members.ItemTemplate = new FuncDataTemplate<AlbumPhoto>((p, _) => new TextBlock { Text = p is null ? "" : $"{p.Photograph.Name}\n{p.Photograph.Path} · {(p.Current ? p.Photograph.Availability.ToString() : "Changed revision; review again")}", TextWrapping = TextWrapping.Wrap });
        var status = new TextBlock { Text = "Albums are private collections. Adding or removing entries does not change files.", TextWrapping = TextWrapping.Wrap };
        int offset = 0; var cancel = new CancellationTokenSource(); var token = cancel.Token; bool busy = false;
        VirtualAlbum? Selected() => albums.SelectedItem as VirtualAlbum;
        async Task Safe(Func<Task> work)
        {
            if (busy || token.IsCancellationRequested) return; busy = true;
            try { await work(); } catch (OperationCanceledException) { } catch (Exception e) when (e is InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException) { status.Text = e is InventoryPolicyException ? e.Message : "Album unavailable. Refresh and try again."; } finally { busy = false; }
        }
        async Task Refresh(Guid? selected = null)
        {
            var include = archived.IsChecked == true;
            var list = await Task.Run(() => store.Albums(include).ToList(), token);
            if (selected is { } id && list.All(a => a.Id != id) && store.AlbumById(id) is { Archived: false } extra) list.Add(extra);
            albums.ItemsSource = list;
            albums.SelectedItem = list.FirstOrDefault(a => a.Id == selected) ?? list.FirstOrDefault();
        }
        var generation = 0;
        async Task Load()
        {
            var request = ++generation;
            members.SelectedItems!.Clear();
            members.ItemsSource = null;
            if (Selected() is not { } a) return;
            var page = offset;
            var list = await Task.Run(() => store.AlbumPhotos(a.Id, page), token);
            if (!token.IsCancellationRequested && request == generation && Selected()?.Id == a.Id) members.ItemsSource = list;
        }
        albums.SelectionChanged += async (_, _) =>
        {
            members.ItemsSource = null;
            if (Selected() is { } a) { name.Text = a.Name; description.Text = a.Description; }
            offset = 0;
            try { await Load(); } catch (OperationCanceledException) { } catch (Microsoft.Data.Sqlite.SqliteException) { status.Text = "Refresh album entries."; }
        };
        rename.Content = "Save album changes";
        create.Click += async (_, _) => await Safe(async () =>
        {
            var item = new VirtualAlbum(Guid.NewGuid(), name.Text ?? "", Description: description.Text);
            var saved = await Task.Run(() => store.SaveAlbum(item), token);
            await Refresh(saved.Id);
            SetupHelp.Completed(status, "Album created.");
        });
        rename.Click += async (_, _) => await Safe(async () =>
        {
            if (Selected() is not { } a) return;
            var value = a with { Name = name.Text ?? "", Description = description.Text };
            await Task.Run(() => store.SaveAlbum(value), token);
            await Refresh(a.Id);
            SetupHelp.Completed(status, "Album saved.");
        });
        archive.Click += async (_, _) => await Safe(async () => { if (Selected() is not { } a) return; await Task.Run(() => store.SaveAlbum(a with { Archived = !a.Archived }), token); await Refresh(a.Id); });
        remove.Click += async (_, _) => await Safe(async () =>
        {
            if (Selected() is not { } a) return;
            var entries = members.SelectedItems!.OfType<AlbumPhoto>().ToArray();
            if (entries.Length == 0) return;
            await Task.Run(() =>
            {
                if (entries.All(p => p.Current) && !a.Archived)
                    store.RemoveCurrentAlbumPhotos(a, entries.Select(p => p.Photograph).ToArray());
                else store.RemoveFromAlbum(a.Id, entries.Select(p => p.Photograph.Id).ToArray());
            }, token);
            await Load();
            SetupHelp.Completed(status, $"{entries.Length} removed from {a.Name}. Original files remain in place.");
        });
        browse.Click += async (_, _) => await Safe(async () =>
        {
            if (Selected() is not { } a) return;
            await PhotoExplorerWindow.OpenAsync(this, store, albumId: a.Id);
            await Load();
        });
        refresh.Click += async (_, _) => await Safe(() => Refresh()); var next = new Button { Content = "Next entries" }; var prior = new Button { Content = "Previous entries" };
        next.Click += async (_, _) => await Safe(async () => { offset += 100; await Load(); }); prior.Click += async (_, _) => await Safe(async () => { offset = Math.Max(0, offset - 100); await Load(); });
        var left = new StackPanel { Spacing = 8, Children = { archived, refresh, albums, name, description, new WrapPanel { Children = { create, rename, archive } }, browse } };
        var right = new StackPanel { Spacing = 8, Children = { members, new WrapPanel { Children = { prior, next, remove } }, status } };
        var grid = new Grid { Margin = new Thickness(16), ColumnDefinitions = new ColumnDefinitions("340,*"), ColumnSpacing = 16, Children = { left, right } }; Grid.SetColumn(right, 1); Content = SetupHelp.WithBack(this, new ScrollViewer { Content = grid });
        Opened += async (_, _) => await Safe(() => Refresh(initial)); Closed += (_, _) => cancel.Cancel();
    }
}
