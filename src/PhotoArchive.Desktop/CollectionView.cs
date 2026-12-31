using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Faces;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Desktop;

internal sealed class CollectionView : UserControl, IDisposable
{
    private readonly MainWindow main;
    private readonly SqliteCatalogue store;
    private readonly CollectionKind kind;
    private readonly MapThumbnails thumbnails;
    private readonly Grid root = new();
    private readonly WrapPanel cards = new() { ItemSpacing = 12, LineSpacing = 14 };
    private readonly ScrollViewer scroll = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    private readonly TextBlock message = Label("");
    private readonly TextBlock feedback = Label("");
    private readonly Button previous = new() { Content = "Previous page" };
    private readonly Button next = new() { Content = "Next page" };
    private readonly TextBox search = new() { MaxLength = 512, PlaceholderText = "Find a collection" };
    private readonly ComboBox sort = new() { ItemsSource = new[] { "Name", "Most photographs", "Newest first" }, SelectedIndex = 0 };
    private readonly Button browse = new() { Content = "Named people" };
    private readonly Button suggested = new() { Content = "Suggested people" };
    private readonly Grid searchRow = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8 };
    private readonly List<Bitmap> previews = [];
    private CancellationTokenSource? loading;
    private PhotoGallery? gallery;
    private Control? detail;
    private int offset;
    private bool groups;
    private bool peopleOpened;
    private int thumbnail = 164;
    private readonly ComboBox filter = new() { ItemsSource = new[] { "Awaiting review", "Reviewed", "All" }, SelectedIndex = 0 };
    private readonly TextBlock range = Label("");
    private readonly WrapPanel peopleTools = new() { ItemSpacing = 6, LineSpacing = 4 };
    private readonly TextBlock outstanding = Label("");
    private Vector savedPosition;
    private bool disposed;
    private string? pack;

    public CollectionView(MainWindow main, SqliteCatalogue store, CollectionKind kind)
    {
        this.main = main;
        this.store = store;
        this.kind = kind;
        thumbnails = new(store);
        var heading = Label(kind.ToString(), "section");
        var actions = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
        var find = Action("Search", FindAsync);
        Grid.SetColumn(find, 1);
        Grid.SetColumn(sort, 2);
        searchRow.Children.AddRange([search, find, sort]);
        AutomationProperties.SetName(search, "Find " + kind.ToString().ToLowerInvariant());
        AutomationProperties.SetName(sort, "Sort collections");
        AutomationProperties.SetName(cards, kind + " collections");
        search.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            await FindAsync();
        };
        sort.SelectionChanged += async (_, _) => await FindAsync();
        var explanation = Label("");
        switch (kind)
        {
            case CollectionKind.People:
                search.PlaceholderText = "Find a person";
                AutomationProperties.SetName(search, "Find a person");
                AutomationProperties.SetName(filter, "Review filter");
                filter.SelectionChanged += async (_, _) => await FindAsync();
                peopleTools.Children.AddRange([filter, outstanding,
                    Action("Smaller thumbnails", () => ResizePeople(-24)), Action("Larger thumbnails", () => ResizePeople(24))]);
                browse.Click += async (_, _) => await SwitchPeopleAsync(false);
                suggested.Click += async (_, _) => await SwitchPeopleAsync(true);
                actions.Children.AddRange([browse, suggested, Action("Manage identities", () => ShowAsync(new NamedPeopleWindow(store))),
                    Action("Discover recurring people", () => ShowAsync(new PeopleWindow(store))),
                    Action("Faces awaiting review", () => ShowAsync(new PeopleWindow(store, awaitingReview: true)))]);
                break;
            case CollectionKind.Places:
                actions.Children.AddRange([Action("Offline map", () => ShowAsync(new GeographicMapWindow(store, main.Model.Geocoder))),
                    Action("Manage saved places", () => ShowAsync(new SavedPlacesWindow(store))),
                    Action("Search by location", () => ShowAsync(new GeographicSearchWindow(store, main.Model.Geocoder))),
                    Action("Components", () => { main.Model.Tab = 10; return Task.CompletedTask; })]);
                explanation.Text = "Recorded GPS, suggested locations and confirmed places are separate. Only valid GPS appears as map markers.";
                break;
            case CollectionKind.Events:
                actions.Children.Add(Action("Create or discover events", () => ShowAsync(new EventsWindow(store))));
                explanation.Text = "Review the name and type separately from the photographs. Confirming an event keeps it private.";
                break;
            case CollectionKind.Albums:
                actions.Children.Add(Action("Create or manage albums", () => ShowAsync(new AlbumsWindow(store))));
                explanation.Text = "Albums are virtual collections. Adding or removing photographs leaves the original files in place.";
                break;
        }
        if (kind != CollectionKind.Albums)
            actions.Children.Add(Action("Process a folder", () =>
            {
                main.Process(null, focus: kind switch
                {
                    CollectionKind.People => JobKind.RecurringPeople,
                    CollectionKind.Places => JobKind.TemporalLocation,
                    _ => JobKind.EventDiscovery
                });
                return Task.CompletedTask;
            }));
        var top = new StackPanel { Spacing = 9, Children = { heading, actions, explanation, searchRow, feedback } };
        if (kind == CollectionKind.People) top.Children.Add(peopleTools);
        explanation.IsVisible = !string.IsNullOrEmpty(explanation.Text);
        var body = new StackPanel { Spacing = 12, Children = { message, cards } };
        scroll.Content = body;
        var pagination = new WrapPanel { ItemSpacing = 8, Children = { previous, range, next } };
        previous.Click += async (_, _) => { offset = Math.Max(0, offset - 24); await LoadAsync(); };
        next.Click += async (_, _) => { offset += 24; await LoadAsync(); };
        root.RowDefinitions = new RowDefinitions("Auto,*,Auto");
        root.RowSpacing = 14;
        root.Children.AddRange([top, scroll, pagination]);
        Grid.SetRow(scroll, 1);
        Grid.SetRow(pagination, 2);
        Content = root;
        if (kind == CollectionKind.People)
        {
            browse.Classes.Add("accent");
            suggested.Classes.Remove("accent");
        }
        DetachedFromVisualTree += (_, _) => loading?.Cancel();
    }

    private static TextBlock Label(string text, string style = "muted")
    {
        var result = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        result.Classes.Add(style);
        return result;
    }

    private static Button Action(string text, Func<Task> execute)
    {
        var button = new Button { Content = text };
        button.Click += async (_, _) => await execute();
        return button;
    }

    public async Task ActivateAsync()
    {
        if (detail is not null) { gallery?.SyncPageSize(); return; }
        await LoadAsync(restore: true);
    }

    private async Task SwitchPeopleAsync(bool suggestions)
    {
        groups = suggestions;
        SetPeopleMode();
        await FindAsync();
    }

    private Task ResizePeople(int delta)
    {
        thumbnail = Math.Clamp(thumbnail + delta, 116, 260);
        return LoadAsync(restore: true);
    }

    private void SetPeopleMode()
    {
        filter.IsVisible = groups;
        browse.Classes.Set("accent", !groups);
        suggested.Classes.Set("accent", groups);
        searchRow.IsVisible = !groups;
    }

    private Task FindAsync()
    {
        offset = 0;
        return LoadAsync();
    }

    private void ClearCards()
    {
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
        cards.Children.Clear();
        foreach (var bitmap in previews) bitmap.Dispose();
        previews.Clear();
    }

    private async Task LoadAsync(bool restore = false)
    {
        if (disposed || detail is not null) return;
        var position = restore ? scroll.Offset : default;
        ClearCards();
        loading = new();
        var token = loading.Token;
        previous.IsVisible = next.IsVisible = false;
        message.Text = "Loading collections…";
        message.IsVisible = true;
        var words = search.Text?.Trim() ?? "";
        var order = (CollectionSort)sort.SelectedIndex;
        var page = offset;
        range.Text = "";
        try
        {
            PeopleQueue? queue = null;
            if (kind == CollectionKind.People)
            {
                queue = await Task.Run(() => store.PeopleQueue((ReviewFilter)filter.SelectedIndex, page, token), token);
                token.ThrowIfCancellationRequested();
                if (!peopleOpened)
                {
                    peopleOpened = true;
                    groups = queue.Named == 0 && queue.Suggested > 0;
                }
                browse.Content = $"Named people ({queue.Named:N0})";
                suggested.Content = $"Suggested people ({queue.Suggested:N0})";
                outstanding.Text = $"{queue.Outstanding:N0} faces awaiting review";
                SetPeopleMode();
            }
            if (groups && queue is not null)
            {
                if (page > 0 && queue.Groups.Count == 0)
                {
                    offset = Math.Max(0, page - 24);
                    await LoadAsync();
                    return;
                }
                message.Text = queue.Groups.Count > 0 ? "" : queue.Suggested > 0
                    ? "No groups in this view. Choose another review filter."
                    : "Process face comparisons, then discover recurring people. Check both face tools in Components.";
                foreach (var group in queue.Groups) AddSuggested(group, token);
                next.IsVisible = page + queue.Groups.Count < queue.Matching;
                range.Text = queue.Groups.Count == 0 ? "" : $"{page + 1}–{page + queue.Groups.Count} of {queue.Matching:N0}";
            }
            else
            {
                var result = await Task.Run(() => store.Collections(kind, words, order, page, token), token);
                token.ThrowIfCancellationRequested();
                message.Text = result.Items.Count > 0 ? "" : words.Length > 0 ? "No matching collections."
                    : kind switch
                    {
                        CollectionKind.People => "No named people yet. Review suggested faces or create a name in Manage identities.",
                        CollectionKind.Places => "No saved places yet. You can still browse recorded and uncertain locations.",
                        CollectionKind.Events => "Create an event or discover suggestions using processed photographs.",
                        _ => "Create an album or add selected photographs from the gallery."
                    };
                if (kind == CollectionKind.Places) await AddLocationsAsync(token);
                token.ThrowIfCancellationRequested();
                foreach (var item in result.Items) AddCollection(item, token);
                next.IsVisible = result.More;
                if (result.Items.Count > 0)
                    range.Text = $"{page + 1}–{page + result.Items.Count} of {result.Total:N0}";
            }
            previous.IsVisible = offset > 0;
            message.IsVisible = !string.IsNullOrWhiteSpace(message.Text);
            if (restore) scroll.Offset = position;
            else scroll.Offset = default;
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException or ArgumentException)
        {
            if (!token.IsCancellationRequested) message.Text = "Could not load collections. Try again or check the workspace.";
        }
    }

    private async Task AddLocationsAsync(CancellationToken token)
    {
        var geocoder = main.Model.Geocoder;
        var map = await Task.Run(() => geocoder?.Availability, token);
        token.ThrowIfCancellationRequested();
        pack = map?.Identity;
        feedback.Text = map?.Available == true ? "Offline map ready. Place names derived from map data are approximate."
            : "Offline map data is missing. Open Components to choose a pack. Recorded locations remain available.";
        var counts = await Task.Run(() => store.LocationCoverage(pack, token), token);
        token.ThrowIfCancellationRequested();
        feedback.Text += "\nOnly recorded GPS with a supported coordinate reference can be plotted. Unknown or unsupported references stay unplaced."
            + " Confirming a place adds a name, not precise GPS. Suggestions and confirmations can overlap other counts.";
        if (counts[LocationScope.Unprocessed] > 0)
            feedback.Text += " For waiting photos, run Read photograph information.";
        cards.Children.Add(UserGuide.Link(10, "Location help"));
        foreach (var (title, filter) in new[]
        {
            ("Recorded GPS · plottable", LocationScope.Recorded),
            ("Recorded · unknown or unsupported reference", LocationScope.UnsupportedCoordinates),
            ("Confirmed places", LocationScope.Confirmed), ("Suggested locations", LocationScope.Suggested),
            ("No recorded location", LocationScope.Missing), ("Uncertain or conflicting", LocationScope.Uncertain),
            ("Awaiting location processing", LocationScope.Unprocessed)
        })
        {
            var button = Action($"{title} · {counts[filter]:N0}", () => OpenGalleryAsync(title, location: filter));
            cards.Children.Add(button);
        }
    }

    private void AddCollection(CollectionSummary item, CancellationToken token)
    {
        var status = kind switch
        {
            CollectionKind.Events => item.Confirmed ? "Name and type confirmed" : "Suggested event",
            CollectionKind.Places => "Confirmed place associations",
            _ => ""
        };
        var count = item.Count == 1 ? "1 photograph" : $"{item.Count:N0} photographs";
        if (item.AwaitingReview > 0) count += $" · {item.AwaitingReview:N0} to review";
        var dates = item.FirstDate is null && item.Cover?.Metadata == Application.Metadata.MetadataStatus.Pending
            ? "Date not yet checked" : PhotoGallery.DateLabel(item.FirstDate);
        if (item.LastDate is not null && PhotoGallery.DateLabel(item.LastDate) != dates)
            dates += " – " + PhotoGallery.DateLabel(item.LastDate);
        var heading = Label(item.Name, "");
        heading.FontWeight = FontWeight.SemiBold;
        heading.FontSize = 17;
        var side = kind == CollectionKind.People ? thumbnail : 156;
        var image = new Image { Height = side, Stretch = Stretch.Uniform };
        var placeholder = Label(item.Cover is null ? "No photographs yet" :
            item.Cover.Availability == FileAvailability.Present ? "Loading preview…" : item.Cover.Name + "\nPhotograph unavailable");
        var card = new StackPanel { Width = kind == CollectionKind.People ? side + 36 : 226, Spacing = 6, Children = {
            new Border { CornerRadius = new CornerRadius(6), ClipToBounds = true, Height = side,
                Child = new Grid { Children = { image, placeholder } } }, heading, Label(count) } };
        if (item.Cover is not null && kind != CollectionKind.People) card.Children.Add(Label(dates));
        if (status.Length > 0) card.Children.Add(Label(status));
        if (!string.IsNullOrWhiteSpace(item.Description))
        {
            var description = Label(item.Description);
            description.MaxLines = 2;
            description.TextTrimming = TextTrimming.CharacterEllipsis;
            card.Children.Add(description);
        }
        var primary = Action(kind == CollectionKind.Events && !item.Confirmed ? "Review event" : "Browse photographs",
            () => OpenCollectionAsync(item));
        primary.Classes.Add("accent");
        AutomationProperties.SetName(primary, (kind == CollectionKind.Events && !item.Confirmed ? "Review " : "Browse ") + item.Name);
        var manage = Action(kind switch { CollectionKind.People => "Manage", CollectionKind.Events => "Review", _ => "Edit" },
            () => EditAsync(item));
        AutomationProperties.SetName(manage, "Manage " + item.Name);
        var buttons = new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Children = { primary, manage } };
        if (kind == CollectionKind.Events && !item.Confirmed) manage.IsVisible = false;
        if (kind == CollectionKind.People)
        {
            heading.MaxLines = 1;
            heading.TextTrimming = TextTrimming.CharacterEllipsis;
            var cover = Action("Change cover photograph", () => OpenPersonTool(item, true));
            var more = Action("Find more photographs of this person", () => OpenPersonTool(item, false));
            AutomationProperties.SetName(cover, "Change cover photograph · " + item.Name);
            AutomationProperties.SetName(more, "Find more photographs of this person · " + item.Name);
            card.Children.Add(buttons);
            card.Children.Add(cover);
            card.Children.Add(more);
        }
        else card.Children.Add(buttons);
        var frame = Frame(card);
        frame.Tapped += async (_, e) =>
        {
            if (e.Source is Control source && source.GetSelfAndVisualAncestors().OfType<Button>().Any()) return;
            await OpenCollectionAsync(item);
        };
        cards.Children.Add(frame);
        if (item.Cover is { Availability: FileAvailability.Present })
            _ = LoadPreviewAsync(image, placeholder, item.Cover, item.Face, token, kind == CollectionKind.People ? item : null);
    }

    private static Border Frame(Control content)
    {
        var frame = new Border { Child = content, Padding = new Thickness(10), CornerRadius = new CornerRadius(8) };
        frame[!Border.BackgroundProperty] = content.GetResourceObservable("LibrarySurface").ToBinding();
        return frame;
    }

    private void AddSuggested(SuggestedGroup group, CancellationToken token)
    {
        var image = new Image { Height = thumbnail, Stretch = Stretch.Uniform };
        var placeholder = Label("Loading face…");
        var title = group.Remaining == 0 && group.AssignedName is not null ? group.AssignedName :
            $"Suggested person {offset + cards.Children.Count + 1}";
        var view = Action("Review faces", () => OpenReview(group));
        AutomationProperties.SetName(view, "Review " + title);
        view.Classes.Add("accent");
        var heading = Label(title, "");
        heading.MaxLines = 1;
        heading.TextTrimming = TextTrimming.CharacterEllipsis;
        var body = new StackPanel { Width = thumbnail + 36, Spacing = 6, Children = {
            new Grid { Height = thumbnail, Children = { image, placeholder } },
            heading, Label($"{group.Faces} faces · {group.Photographs} photographs"),
            Label($"{group.Status} · {group.Remaining} remaining"), view } };
        var frame = Frame(body);
        frame.Tapped += async (_, e) =>
        {
            if (e.Source is Control source && source.GetSelfAndVisualAncestors().OfType<Button>().Any()) return;
            await OpenReview(group);
        };
        cards.Children.Add(frame);
        if (group.Representative is { } face) _ = LoadPreviewAsync(image, placeholder, null, face, token);
        else placeholder.Text = "No remaining faces";
    }

    private async Task OpenPersonTool(CollectionSummary item, bool cover)
    {
        if (detail is not null) return;
        var person = await Task.Run(() => store.NamedPersonById(item.Id));
        if (person is null || disposed || detail is not null) return;
        savedPosition = scroll.Offset;
        detail = cover ? new PersonCoverEditor(store, person, BackAsync) :
            new IdentityReview(store, null, person, _ => BackAsync());
        Content = detail;
    }

    private Task OpenReview(SuggestedGroup group)
    {
        if (detail is not null) return Task.CompletedTask;
        savedPosition = scroll.Offset;
        detail = new IdentityReview(store, group, null, next => ReturnFromReview(group, next));
        Content = detail;
        return Task.CompletedTask;
    }

    private async Task ReturnFromReview(SuggestedGroup current, bool advance)
    {
        await BackAsync();
        if (!advance || disposed) return;
        var queue = await Task.Run(() => store.PeopleQueue(ReviewFilter.AwaitingReview, 0, default));
        var nextGroup = queue.Groups.FirstOrDefault(g => g.Id != current.Id || g.Run != current.Run);
        if (nextGroup is not null) await OpenReview(nextGroup);
    }

    private async Task LoadPreviewAsync(Image image, TextBlock placeholder, PhotoHit? photograph, long? face, CancellationToken token, CollectionSummary? person = null)
    {
        try
        {
            var bytes = face is { } id ? await thumbnails.ReadFace(id, token, person?.Id, person?.CustomCover)
                : await thumbnails.Read(new(photograph!.Row, photograph.Id, photograph.SourceId, photograph.Name, photograph.Path, ""), token, 360);
            token.ThrowIfCancellationRequested();
            using var stream = new MemoryStream(bytes);
            var bitmap = new Bitmap(stream);
            previews.Add(bitmap);
            image.Source = bitmap;
            placeholder.IsVisible = false;
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException)
        {
            if (!token.IsCancellationRequested) placeholder.Text = (photograph is null ? "" : photograph.Name + "\n") + "Preview unavailable";
        }
    }

    private Task OpenCollectionAsync(CollectionSummary item) => kind switch
    {
        CollectionKind.People => OpenGalleryAsync(item.Name, person: item.Id),
        CollectionKind.Places => OpenGalleryAsync(item.Name, place: item.Id),
        CollectionKind.Events when item.Confirmed => OpenGalleryAsync(item.Name, eventId: item.Id),
        CollectionKind.Events => EditAsync(item),
        _ => OpenGalleryAsync(item.Name, album: item.Id)
    };

    private Task EditAsync(CollectionSummary item) => kind switch
    {
        CollectionKind.People => ShowAsync(new NamedPeopleWindow(store, initial: item.Id)),
        CollectionKind.Places => ShowAsync(new SavedPlacesWindow(store, initial: item.Id)),
        CollectionKind.Events => ShowAsync(new EventsWindow(store, initial: item.Id)),
        _ => ShowAsync(new AlbumsWindow(store, initial: item.Id))
    };

    private async Task ShowAsync(Window window)
    {
        await window.ShowDialog(main);
        if (!disposed) await LoadAsync(restore: true);
    }

    private async Task OpenGalleryAsync(string title, Guid? person = null, Guid? eventId = null, Guid? album = null,
        Guid? place = null, LocationScope? location = null)
    {
        if (disposed || detail is not null) return;
        savedPosition = scroll.Offset;
        loading?.Cancel();
        gallery = new PhotoGallery(main, store, person, eventId, album, place, location, pack, title);
        var back = Action("Back to " + kind.ToString().ToLowerInvariant(), BackAsync);
        var controls = new WrapPanel { ItemSpacing = 8, Children = { back } };
        if (album is { } id) controls.Children.Add(Action("Edit album", () => EditGalleryAsync(new AlbumsWindow(store, initial: id))));
        if (eventId is { } occasion) controls.Children.Add(Action("Review event", () => EditGalleryAsync(new EventsWindow(store, initial: occasion))));
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 10, Children = { controls, gallery } };
        Grid.SetRow(gallery, 1);
        detail = layout;
        Content = layout;
        await gallery.StartAsync();
        if (!disposed && detail == layout) back.Focus(NavigationMethod.Tab);
    }

    private async Task EditGalleryAsync(Window window)
    {
        await window.ShowDialog(main);
        if (!disposed && gallery is not null) await gallery.RefreshAsync();
    }

    private async Task BackAsync()
    {
        gallery?.Dispose();
        gallery = null;
        detail = null;
        Content = root;
        await LoadAsync(restore: true);
        Avalonia.Threading.Dispatcher.UIThread.Post(() => scroll.Offset = savedPosition, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!e.Handled && e.Key == Key.Escape && detail is not null && gallery is not null)
        {
            e.Handled = true;
            _ = BackAsync();
        }
        base.OnKeyDown(e);
    }

    public void Dispose()
    {
        disposed = true;
        gallery?.Dispose();
        ClearCards();
        thumbnails.Clear();
    }
}
