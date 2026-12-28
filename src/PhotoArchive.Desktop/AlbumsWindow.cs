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
    public AlbumsWindow(SqliteCatalogue store, IReadOnlyList<PhotoHit>? selection = null, Guid? initial = null)
    {
        Title = "Albums"; Width = 850; Height = 630;
        var albums = new ListBox { Height = 220 }; var name = new TextBox { PlaceholderText = "Album name" };
        var description = new TextBox { PlaceholderText = "Optional description", MaxLength = 2000, AcceptsReturn = true, Height = 75, TextWrapping = TextWrapping.Wrap };
        Avalonia.Automation.AutomationProperties.SetName(name, "Album name");
        Avalonia.Automation.AutomationProperties.SetName(description, "Album description");
        var archived = new CheckBox { Content = "Include archived albums" }; var create = new Button { Content = "Create album" }; var rename = new Button { Content = "Rename album" }; var archive = new Button { Content = "Archive / restore" };
        var add = new Button { Content = $"Add {selection?.Count ?? 0} selected photographs", IsVisible = selection is { Count: > 0 } }; var remove = new Button { Content = "Remove selected album entries" };
        var browse = new Button { Content = "Browse album photographs" }; var refresh = new Button { Content = "Refresh albums" };
        var members = new ListBox { Height = 300, SelectionMode = SelectionMode.Multiple };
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
        async Task Load()
        {
            if (Selected() is not { } a) { members.ItemsSource = null; return; }
            var list = await Task.Run(() => store.AlbumPhotos(a.Id, offset), token); if (!token.IsCancellationRequested && Selected()?.Id == a.Id) members.ItemsSource = list;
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
            status.Text = "Album created.";
        });
        rename.Click += async (_, _) => await Safe(async () =>
        {
            if (Selected() is not { } a) return;
            var value = a with { Name = name.Text ?? "", Description = description.Text };
            await Task.Run(() => store.SaveAlbum(value), token);
            await Refresh(a.Id);
            status.Text = "Album saved.";
        });
        archive.Click += async (_, _) => await Safe(async () => { if (Selected() is not { } a) return; await Task.Run(() => store.SaveAlbum(a with { Archived = !a.Archived }), token); await Refresh(a.Id); });
        add.Click += async (_, _) => await Safe(async () => { if (Selected() is not { } a || selection is null) return; await Task.Run(() => store.AddToAlbum(a.Id, selection), token); await Load(); status.Text = "Selection added to album."; });
        remove.Click += async (_, _) => await Safe(async () => { if (Selected() is not { } a) return; var ids = members.SelectedItems!.OfType<AlbumPhoto>().Select(p => p.Photograph.Id).ToArray(); await Task.Run(() => store.RemoveFromAlbum(a.Id, ids), token); await Load(); status.Text = "Album entries removed."; });
        browse.Click += async (_, _) => { if (Selected() is { } a) await PhotoExplorerWindow.OpenAsync(this, store, albumId: a.Id); };
        refresh.Click += async (_, _) => await Safe(() => Refresh()); var next = new Button { Content = "Next entries" }; var prior = new Button { Content = "Previous entries" };
        next.Click += async (_, _) => await Safe(async () => { offset += 100; await Load(); }); prior.Click += async (_, _) => await Safe(async () => { offset = Math.Max(0, offset - 100); await Load(); });
        var left = new StackPanel { Spacing = 8, Children = { archived, refresh, albums, name, description, new WrapPanel { Children = { create, rename, archive } }, add, browse } };
        var right = new StackPanel { Spacing = 8, Children = { members, new WrapPanel { Children = { prior, next, remove } }, status } };
        var grid = new Grid { Margin = new Thickness(16), ColumnDefinitions = new ColumnDefinitions("340,*"), ColumnSpacing = 16, Children = { left, right } }; Grid.SetColumn(right, 1); Content = new ScrollViewer { Content = grid };
        Opened += async (_, _) => await Safe(() => Refresh(initial)); Closed += (_, _) => cancel.Cancel();
    }
}
