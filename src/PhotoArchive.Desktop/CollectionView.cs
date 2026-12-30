using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Inventory;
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
                browse.Click += async (_, _) => await SwitchPeopleAsync(false);
                suggested.Click += async (_, _) => await SwitchPeopleAsync(true);
                actions.Children.AddRange([browse, suggested, Action("Manage identities", () => ShowAsync(new NamedPeopleWindow(store))),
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
        explanation.IsVisible = !string.IsNullOrEmpty(explanation.Text);
        var body = new StackPanel { Spacing = 12, Children = { message, cards } };
        scroll.Content = body;
        var pagination = new WrapPanel { ItemSpacing = 8, Children = { previous, next } };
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
        if (detail is not null) return;
        await LoadAsync(restore: true);
    }

    private async Task SwitchPeopleAsync(bool suggestions)
    {
        groups = suggestions;
        browse.Classes.Set("accent", !groups);
        suggested.Classes.Set("accent", groups);
        searchRow.IsVisible = !groups;
        await FindAsync();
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
        try
        {
            if (groups)
            {
                var result = await Task.Run(() =>
                {
                    var run = store.PeopleRuns().FirstOrDefault(r => r.Current);
                    if (run is null) return (Current: false, Groups: Array.Empty<SuggestedGroup>());
                    var current = store.PeopleRunCurrent(run, token);
                    return (Current: current, Groups: current ? store.SuggestedPeople(run.Id, page, token).ToArray() : []);
                }, token);
                token.ThrowIfCancellationRequested();
                message.Text = result.Groups.Length > 0 ? "Suggested faces need your confirmation. Review only the faces you recognise."
                    : main.Model.Faces is null || main.Model.Facial is null
                        ? "To find recurring faces, check both face tools in Components, then process photographs."
                        : "Discover recurring people from processed photographs. Check the scope before starting.";
                cards.Children.Add(Action("Discover recurring people", () => ShowAsync(new PeopleWindow(store))));
                if (!result.Current) cards.Children.Add(Action("Components", () => { main.Model.Tab = 10; return Task.CompletedTask; }));
                foreach (var group in result.Groups) AddSuggested(group, token);
                next.IsVisible = result.Groups.Length == 24;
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
        var dates = item.FirstDate is null ? "Date unknown" : PhotoGallery.DateLabel(item.FirstDate);
        if (item.LastDate is not null && PhotoGallery.DateLabel(item.LastDate) != dates)
            dates += " – " + PhotoGallery.DateLabel(item.LastDate);
        var heading = Label(item.Name, "");
        heading.FontWeight = FontWeight.SemiBold;
        heading.FontSize = 17;
        var image = new Image { Height = 156, Stretch = Stretch.Uniform };
        var placeholder = Label(item.Cover is null ? "No photographs yet" : "Loading preview…");
        var card = new StackPanel { Width = 226, Spacing = 6, Children = {
            new Border { CornerRadius = new CornerRadius(6), ClipToBounds = true, Height = 156,
                Child = new Grid { Children = { image, placeholder } } }, heading, Label(count) } };
        if (item.Cover is not null) card.Children.Add(Label(dates));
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
        card.Children.Add(buttons);
        var frame = Frame(card);
        image.Tapped += async (_, _) => await OpenCollectionAsync(item);
        heading.Tapped += async (_, _) => await OpenCollectionAsync(item);
        cards.Children.Add(frame);
        if (item.Cover is not null) _ = LoadPreviewAsync(image, placeholder, item.Cover, item.Face, token);
    }

    private static Border Frame(Control content)
    {
        var frame = new Border { Child = content, Padding = new Thickness(10), CornerRadius = new CornerRadius(8) };
        frame[!Border.BackgroundProperty] = content.GetResourceObservable("LibrarySurface").ToBinding();
        return frame;
    }

    private void AddSuggested(SuggestedGroup group, CancellationToken token)
    {
        var image = new Image { Height = 156, Stretch = Stretch.Uniform };
        var placeholder = Label("Loading face…");
        var remaining = group.Faces - group.Confirmed - group.Rejected;
        var title = $"Suggested person {offset + cards.Children.Count}";
        var view = Action("Review faces", () => ShowAsync(new NamedPeopleWindow(store, run: group.Run, group: group.Id)));
        AutomationProperties.SetName(view, "Review " + title);
        view.Classes.Add("accent");
        var body = new StackPanel { Width = 226, Spacing = 6, Children = {
            new Grid { Height = 156, Children = { image, placeholder } },
            Label(title, ""), Label($"{group.Faces} faces · {group.Photographs} photographs"),
            Label($"{group.Confirmed} confirmed · {group.Rejected} rejected"),
            Label(remaining == 0 ? "Review complete" : $"{remaining} awaiting review"), view } };
        cards.Children.Add(Frame(body));
        if (group.Representative is { } face) _ = LoadPreviewAsync(image, placeholder, null, face, token);
        else placeholder.Text = "No remaining faces";
    }

    private async Task LoadPreviewAsync(Image image, TextBlock placeholder, PhotoHit? photograph, long? face, CancellationToken token)
    {
        try
        {
            var bytes = face is { } id ? await thumbnails.ReadFace(id, token)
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
            if (!token.IsCancellationRequested) placeholder.Text = "Preview unavailable";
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
    }

    public void Dispose()
    {
        disposed = true;
        gallery?.Dispose();
        ClearCards();
        thumbnails.Clear();
    }
}
