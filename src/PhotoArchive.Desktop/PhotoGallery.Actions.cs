using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Desktop;

internal sealed partial class PhotoGallery
{
    private async Task CompareAsync(Button trigger)
    {
        var photos = await ResolveSelectionAsync();
        if (photos.Length != (trigger == Compare ? 2 : 1)) return;
        var window = new ComparisonWindow(store, photos[0], photos.ElementAtOrDefault(1));
        var process = await window.ShowDialog<PhotoHit?>(Owner);
        if (disposed) return;
        trigger.Focus(Avalonia.Input.NavigationMethod.Tab);
        if (process is not null)
        {
            var folder = process.Path.Contains('/') ? process.Path[..process.Path.LastIndexOf('/')] : "";
            OpenProcessing(process.SourceId, folder, JobKind.Visual);
        }
    }

    private sealed record Destination(Guid Id, string Name, long Version, VirtualAlbum? Album = null, EventChoice[]? Choices = null)
    {
        public override string ToString() => Name;
    }

    private async Task MembershipAsync(bool events, bool remove)
    {
        More.Flyout?.Hide();
        var photos = await ResolveSelectionAsync();
        if (photos.Length == 0) return;
        if (last is not { } context) return;
        var target = events ? context.Event : context.Album;
        if (remove && target is null) return;
        var limit = events ? 200 : 100;
        if (photos.Length > limit)
        {
            Summary.Text = $"Select up to {limit} photos at a time. Nothing changed.";
            return;
        }
        try
        {
            var destination = await ChooseMembershipAsync(photos, events, remove ? target : null);
            if (disposed) return;
            More.Focus(Avalonia.Input.NavigationMethod.Tab);
            if (destination is null) return;
            var current = await ResolveSelectionAsync();
            if (context != last || !photos.SequenceEqual(current))
            {
                Summary.Text = "Selection changed. Nothing saved. Review your selection again.";
                return;
            }
            var version = selectionVersion;
            await Task.Run(() =>
            {
                if (destination.Album is { } album)
                {
                    if (remove) store.RemoveCurrentAlbumPhotos(album, photos);
                    else store.AddToAlbum(album.Id, photos, album.Version);
                }
                else if (remove)
                    store.ReviewEvent(destination.Id, destination.Choices!, EventDecision.Rejected, destination.Version);
                else store.AssociatePhotosToEvent(destination.Id, photos.Select(p => (p.Id, p.Revision)).ToArray(), destination.Version);
            });
            if (disposed || version != selectionVersion || context != last) return;
            if (remove)
            {
                await RefreshAsync();
                if (disposed || searching || last is null || (last with { Offset = context.Offset }) != context) return;
            }
            SetupHelp.Completed(Summary, $"{position} · {ProcessingFeedback.Photographs(photos.Length)} {(remove ? "removed from" : events ? "confirmed in" : "now in")} {destination.Name}. Original files unchanged.");
            if (remove) Filters.Focus(Avalonia.Input.NavigationMethod.Tab);
        }
        catch (Exception e) when (IsReadError(e))
        {
            Summary.Text = e is InventoryPolicyException ? e.Message : "Could not update membership. Refresh and try again.";
        }
    }

    private Task<Destination?> ChooseMembershipAsync(PhotoHit[] photos, bool events, Guid? remove)
    {
        var kind = events ? "event" : "album";
        var count = $"{photos.Length} photo{(photos.Length == 1 ? "" : "s")}";
        var dialog = new Window
        {
            Title = remove.HasValue ? "Remove from " + kind : "Choose " + kind,
            Width = 560, Height = remove.HasValue ? 330 : 490, MinWidth = 390, MinHeight = 300,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var list = new ListBox { Height = 190, IsVisible = !remove.HasValue };
        AutomationProperties.SetName(list, "Destination " + kind);
        var previous = new Button { Content = "Previous", IsVisible = false };
        var next = new Button { Content = "Next", IsVisible = false };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var label = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var apply = new Button { Content = label, IsEnabled = false };
        apply.Classes.Add("accent");
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        var onPage = Cards.SelectedItems!.Count;
        var scope = new TextBlock
        {
            Text = $"{count} selected · {onPage} on this page · {photos.Length - onPage} elsewhere\n" +
                (remove.HasValue ? "Removing membership leaves original files in place." +
                    (events ? " This records a rejection. To reverse it, review membership in Events." : "")
                : events ? "Confirm membership only. Previous rejections require review in Events."
                : "Albums are private. Existing entries won’t be duplicated."),
            TextWrapping = TextWrapping.Wrap
        };
        var buttons = new WrapPanel { ItemSpacing = 6, Children = { previous, next, cancel } };
        dialog.Content = new ScrollViewer { Content = new StackPanel { Margin = new Thickness(18), Spacing = 10,
            Children = { scope, list, message, apply, buttons } } };
        var offset = 0;
        Destination? choice = null;
        void Select(Destination? value)
        {
            choice = value;
            apply.IsEnabled = value is not null;
            label.Text = value is null ? "Choose an " + kind :
                (remove.HasValue ? $"Remove {count} from " : events ? $"Confirm {count} in " : $"Add {count} to ") + value.Name;
            AutomationProperties.SetName(apply, label.Text);
        }
        Destination[] Read()
        {
            if (remove is Guid id)
            {
                if (events && store.ArchiveEventById(id) is { Archived: false } e)
                    return [new(id, e.Name, e.Version, Choices: store.ConfirmedChoices(id, photos))];
                if (!events && store.AlbumById(id) is { Archived: false } a) return [new(id, a.Name, a.Version, a)];
                return [];
            }
            return events
                ? store.ArchiveEvents(offset: offset).Select(e => new Destination(e.Id, $"{e} · {e.Type}", e.Version)).ToArray()
                : store.Albums(offset: offset).Select(a => new Destination(a.Id, a.Name, a.Version, a)).ToArray();
        }
        async Task Load(int start)
        {
            offset = start;
            previous.IsVisible = next.IsVisible = false;
            Select(null);
            list.ItemsSource = null;
            try
            {
                var rows = await Task.Run(Read);
                if (remove.HasValue) Select(rows.FirstOrDefault());
                else list.ItemsSource = rows;
                message.Text = rows.Length > 0 ? "" : $"No available {kind} here. Check {kind}s or create one there first.";
                previous.IsVisible = offset > 0;
                next.IsVisible = rows.Length == 200;
                if (list.IsVisible) list.Focus();
                else cancel.Focus();
            }
            catch (Exception error) when (IsReadError(error)) { message.Text = "Membership unavailable. Cancel and refresh."; }
        }
        list.SelectionChanged += (_, _) => Select(list.SelectedItem as Destination);
        previous.Click += async (_, _) => await Load(offset - 200);
        next.Click += async (_, _) => await Load(offset + 200);
        apply.Click += (_, _) => dialog.Close(choice);
        cancel.Click += (_, _) => dialog.Close();
        dialog.Opened += async (_, _) => await Load(0);
        return dialog.ShowDialog<Destination?>(Owner);
    }
}
