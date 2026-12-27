using System.ComponentModel;
using Avalonia;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.Semantics;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Desktop;

internal sealed class PhotoExplorerWindow : Window
{
    private sealed class Card(PhotoHit photo) : INotifyPropertyChanged
    {
        public PhotoHit Photo { get; } = photo;
        public Bitmap? Image { get; private set; }
        public string PreviewStatus { get; private set; } = photo.Availability == FileAvailability.Present ? "Loading preview…" : photo.Availability.ToString();
        public event PropertyChangedEventHandler? PropertyChanged;
        public void SetPreview(Bitmap? image)
        {
            Image = image;
            PreviewStatus = image is null ? "Preview unavailable" : "";
            PropertyChanged?.Invoke(this, new(nameof(Image)));
            PropertyChanged?.Invoke(this, new(nameof(PreviewStatus)));
        }
    }
    internal static Task OpenAsync(Window owner, SqliteCatalogue store, Guid? person = null, Guid? eventId = null, Guid? albumId = null)
    {
        // All modal entry points belong to the same workspace window.
        WindowBase? root = owner;
        while (root is not null and not MainWindow) root = root.Owner;
        if (root is not MainWindow main || !ReferenceEquals(main.Model.Descriptions, store))
            throw new InvalidOperationException("Photo explorer requires its owning workspace.");
        return new PhotoExplorerWindow(store, main.Model.Semantic, person, eventId, albumId).ShowDialog(owner);
    }

    private PhotoExplorerWindow(SqliteCatalogue store, ISemanticProvider? provider, Guid? person, Guid? eventId, Guid? albumId)
    {
        Title = "Photo explorer"; Width = 1150; Height = 800; MinWidth = 660; MinHeight = 480;
        var sources = store.Sources(); var source = new ComboBox { ItemsSource = new[] { "All sources" }.Concat(sources.Select(s => s.Name)).ToArray(), SelectedIndex = 0 };
        TextBox Field(string label) { var box = new TextBox { PlaceholderText = label }; Avalonia.Automation.AutomationProperties.SetName(box, label); return box; }
        var text = Field("Search filename, metadata, descriptions or text"); var path = Field("Filename or relative path contains"); var ocr = Field("Recognised text phrase");
        var camera = Field("Camera"); var from = new DatePicker(); var through = new DatePicker(); var semantic = Field("Find by visual meaning (optional local AI)"); semantic.IsEnabled = provider is not null;
        text.PlaceholderText = "Search names, words or text"; semantic.PlaceholderText = "Search by visual meaning"; semantic.IsVisible = provider is not null;
        var semanticUnavailable = new TextBlock { Text = "Visual meaning search needs the local CLIP model in Settings.", TextWrapping = TextWrapping.Wrap, IsVisible = provider is null };
        var sort = new ComboBox { ItemsSource = new[] { "Catalogue order", "Filename", "Newest capture first" }, SelectedIndex = 0 };
        var availability = new ComboBox { ItemsSource = new[] { "Any availability" }.Concat(Enum.GetNames<FileAvailability>()).ToArray(), SelectedIndex = 0 };
        var metadata = new ComboBox { ItemsSource = new[] { "Any metadata status" }.Concat(Enum.GetNames<MetadataStatus>()).ToArray(), SelectedIndex = 0 };
        var reviewStatus = new ComboBox { ItemsSource = new[] { "Any description review status" }.Concat(Enum.GetNames<DescriptionReviewState>()).ToArray(), SelectedIndex = 0 };
        var duplicates = new CheckBox { Content = "Exact duplicate photographs" };
        var personRows = store.NamedPeople(archived: true).ToList();
        if (person is { } selectedPerson && personRows.All(p => p.Id != selectedPerson) && store.NamedPersonById(selectedPerson) is { } extraPerson) personRows.Add(extraPerson);
        var people = new ListBox { Height = 100, SelectionMode = SelectionMode.Multiple, ItemsSource = personRows };
        Avalonia.Automation.AutomationProperties.SetName(people, "Confirmed people (all selected people must appear)");
        if (person is { } id) people.SelectedItem = ((IEnumerable<NamedPerson>)people.ItemsSource!).FirstOrDefault(p => p.Id == id);
        var places = store.Places(); var place = new ComboBox { ItemsSource = new[] { "Any saved place" }.Concat(places.Select(p => p.Name)).ToArray(), SelectedIndex = 0 };
        var eventRows = store.ArchiveEvents().Where(e => e.Confirmed).ToList();
        if (eventId is { } selectedEvent && eventRows.All(e => e.Id != selectedEvent) && store.ArchiveEventById(selectedEvent) is { Confirmed: true, Archived: false } extraEvent) eventRows.Add(extraEvent);
        var events = eventRows.ToArray(); var eventSelect = new ComboBox { ItemsSource = new[] { "Any confirmed event" }.Concat(events.Select(e => e.Name)).ToArray(), SelectedIndex = eventId is null ? 0 : Math.Max(0, Array.FindIndex(events, e => e.Id == eventId) + 1) };
        var albumRows = store.Albums(archived: true); var album = new ComboBox { ItemsSource = new[] { "Any album" }.Concat(albumRows.Select(a => a.Name)).ToArray(), SelectedIndex = albumId is null ? 0 : Math.Max(0, Array.FindIndex(albumRows.ToArray(), a => a.Id == albumId) + 1) };
        var bounds = Field("GPS bounds (south, west, north, east; optional)");
        var search = new Button { Content = "Search photos" }; var cancel = new Button { Content = "Cancel", IsEnabled = false }; var clearFilters = new Button { Content = "Clear filters" };
        var previous = new Button { Content = "Previous page", IsEnabled = false }; var next = new Button { Content = "Next page", IsEnabled = false };
        var addAlbum = new Button { Content = "Add to album", IsEnabled = false };
        var management = new Button { Content = "Review / publish / organise", IsEnabled = false };
        var inspect = new Button { Content = "Inspect photograph", IsEnabled = false }; var identity = new Button { Content = "Review people", IsEnabled = false }; var eventButton = new Button { Content = "Add selected photos to event", IsEnabled = false };
        var summary = new TextBlock { Text = "Combine filters. Confirmed people and events use reviewed associations. Cached photographs remain searchable when storage is disconnected.", TextWrapping = TextWrapping.Wrap };
        var cards = new ListBox { SelectionMode = SelectionMode.Multiple }; cards.ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel());
        var empty = new TextBlock { IsVisible = false, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, FontSize = 18,
            Margin = new Thickness(16), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 400 };
        cards.ItemTemplate = new FuncDataTemplate<Card>((card, _) =>
        {
            var image = new Image { Stretch = Stretch.Uniform };
            Avalonia.Automation.AutomationProperties.SetName(image, $"Preview: {card?.Photo.Name}");
            image.Bind(Image.SourceProperty, new Binding(nameof(Card.Image)));
            var placeholder = new TextBlock { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            placeholder.Bind(TextBlock.TextProperty, new Binding(nameof(Card.PreviewStatus)));
            var tile = new Border { Width = 180, Padding = new Thickness(6), Child = new StackPanel { Spacing = 5, Children = {
                new Grid { Height = 125, Children = { image, placeholder } },
                new TextBlock { Text = card?.Photo.Name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = card is null ? "" : $"{card.Photo.CaptureDate ?? "Date not available"}\n{card.Photo.Source} · {card.Photo.Availability}\n{ProcessingFeedback.MetadataInformation(card.Photo.Metadata)}" + (card.Photo.Score is { } score ? $"\nSimilarity {score:F3}" : ""), TextWrapping = TextWrapping.Wrap } } } };
            Avalonia.Automation.AutomationProperties.SetName(tile, card?.Photo.Name ?? "Photograph");
            return tile;
        });
        Avalonia.Automation.AutomationProperties.SetName(cards, "Photograph gallery");
        Avalonia.Automation.AutomationProperties.SetName(from, "Capture date from");
        Avalonia.Automation.AutomationProperties.SetName(through, "Capture date through");
        foreach (var (control, label) in new[] { (source, "Source"), (sort, "Sort photographs"), (availability, "File availability"), (metadata, "Metadata status"), (reviewStatus, "Review status"), (place, "Saved place"), (eventSelect, "Confirmed event"), (album, "Album") }) Avalonia.Automation.AutomationProperties.SetName(control, label);
        var thumbs = new MapThumbnails(store); var bitmaps = new List<Bitmap>(); CancellationTokenSource? request = null; PhotoQuery? last = null; SemanticQuery? similarity = null; int sequence = 0;
        var pageSizes = new[] { 30, 60, 100 };
        var size = new ComboBox { ItemsSource = pageSizes, SelectedIndex = 0 };
        Avalonia.Automation.AutomationProperties.SetName(size, "Photographs per page");
        var pageSize = 30;
        var selectAll = new Button { Content = "Select displayed photos", IsEnabled = false };
        var selectionCount = new TextBlock { Text = "No selection", VerticalAlignment = VerticalAlignment.Center };
        PhotoQuery ReadQuery()
        {
            GeographicBox? box = null;
            if (!string.IsNullOrWhiteSpace(bounds.Text))
            {
                var values = bounds.Text.Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                if (values.Length != 4) throw new ArgumentException("Enter four coordinate bounds."); box = new(values[0], values[1], values[2], values[3]);
            }
            return new(text.Text ?? "", path.Text ?? "", ocr.Text ?? "", source.SelectedIndex > 0 ? sources[source.SelectedIndex - 1].Id : null,
                from.SelectedDate is { } f ? DateOnly.FromDateTime(f.Date) : null, through.SelectedDate is { } t ? DateOnly.FromDateTime(t.Date) : null, camera.Text ?? "",
                people.SelectedItems!.OfType<NamedPerson>().Select(p => p.Id).ToArray(), place.SelectedIndex > 0 ? places[place.SelectedIndex - 1].Id : null,
                eventSelect.SelectedIndex > 0 ? events[eventSelect.SelectedIndex - 1].Id : null, box, duplicates.IsChecked == true,
                availability.SelectedIndex > 0 ? (FileAvailability)(availability.SelectedIndex - 1) : null,
                metadata.SelectedIndex > 0 ? (MetadataStatus)(metadata.SelectedIndex - 1) : null, (PhotoSort)sort.SelectedIndex, Size: pageSize, Review: reviewStatus.SelectedIndex > 0 ? (DescriptionReviewState)(reviewStatus.SelectedIndex - 1) : null, Album: album.SelectedIndex > 0 ? albumRows[album.SelectedIndex-1].Id : null);
        }
        async Task Load(int direction)
        {
            request?.Cancel(); request?.Dispose(); request = new(); var token = request.Token; var current = ++sequence;
            search.IsEnabled = previous.IsEnabled = next.IsEnabled = false; cancel.IsEnabled = true; selectAll.IsEnabled = false; empty.IsVisible = false; cards.ItemsSource = null;
            foreach (var bitmap in bitmaps) bitmap.Dispose(); bitmaps.Clear(); thumbs.Clear(); summary.Text = "Searching cached catalogue…";
            try
            {
                if (direction == 0 || last is null)
                {
                    pageSize = pageSizes[size.SelectedIndex]; last = ReadQuery(); similarity = null;
                    if (!string.IsNullOrWhiteSpace(semantic.Text) && provider is not null)
                    {
                        var query = semantic.Text.Trim(); var vector = await Task.Run(() => provider.TextAsync(query, token), token); similarity = new(provider.Space, vector);
                    }
                }
                else last = last with { Offset = Math.Max(0, last.Offset + direction * pageSize) };
                var querySnapshot = last; var semanticSnapshot = similarity;
                if (semanticSnapshot is not null) querySnapshot = querySnapshot with { Size = Math.Min(pageSize, 100 - querySnapshot.Offset) };
                var page = await Task.Run(() => store.SearchPhotos(querySnapshot, semanticSnapshot, token), token);
                if (token.IsCancellationRequested || current != sequence) return;
                var visible = page.Items.Select(hit => new Card(hit)).ToArray(); cards.ItemsSource = visible;
                empty.Text = sources.Count == 0 ? "No photographs match. Add a photograph folder from the library overview to begin." : "No photographs match these filters. Clear filters or try different words.";
                empty.IsVisible = page.Items.Count == 0;
                var resultText = page.Items.Count == 0 ? "0 photographs" : $"Showing {querySnapshot.Offset + 1}–{querySnapshot.Offset + page.Items.Count}" + (semanticSnapshot is not null ? " · best 100 compatible semantic matches" : "");
                summary.Text = resultText;
                previous.IsEnabled = querySnapshot.Offset > 0; next.IsEnabled = page.More; selectAll.IsEnabled = page.Items.Count > 0; search.IsEnabled = true;
                async Task LoadPreview(Card card)
                {
                    var hit = card.Photo;
                    try
                    {
                        var bytes = await thumbs.Read(new(hit.Row, hit.Id, hit.SourceId, hit.Name, hit.Path, ""), token);
                        if (token.IsCancellationRequested || current != sequence) return;
                        using var stream = new MemoryStream(bytes); var bitmap = new Bitmap(stream);
                        bitmaps.Add(bitmap); card.SetPreview(bitmap);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException)
                    { if (!token.IsCancellationRequested && current == sequence) card.SetPreview(null); }
                }
                var available = visible.Where(card => card.Photo.Availability == FileAvailability.Present).ToArray();
                for (var i = 0; i < available.Length; i += 2)
                {
                    token.ThrowIfCancellationRequested();
                    summary.Text = resultText + $" · Loading previews {i + 1}–{Math.Min(i + 2, available.Length)} of {available.Length}";
                    await Task.WhenAll(available.Skip(i).Take(2).Select(LoadPreview));
                }
                if (current == sequence) summary.Text = resultText;
            }
            catch (OperationCanceledException) { if (current == sequence) { summary.Text = cards.ItemsSource is null ? "Search cancelled." : "Preview loading cancelled. Cached matches remain available."; if (cards.ItemsSource is Card[] page) foreach (var card in page.Where(c => c.PreviewStatus == "Loading preview…")) card.SetPreview(null); } }
            catch (Exception e) when (e is ArgumentException or FormatException or InventoryPolicyException or IOException or Microsoft.Data.Sqlite.SqliteException) { if (current == sequence) summary.Text = "Search unavailable. Check the filter values and try again."; }
            finally { if (current == sequence) { search.IsEnabled = true; cancel.IsEnabled = false; } }
        }
        text.KeyDown += async (_, args) => { if (args.Key == Key.Enter && search.IsEnabled) { args.Handled = true; await Load(0); } };
        search.Click += async (_, _) => await Load(0); previous.Click += async (_, _) => await Load(-1); next.Click += async (_, _) => await Load(1); cancel.Click += (_, _) => request?.Cancel();
        clearFilters.Click += async (_, _) =>
        {
            foreach (var field in new[] { text, path, ocr, camera, semantic, bounds }) field.Text = "";
            foreach (var choice in new[] { source, availability, metadata, reviewStatus, place, eventSelect, album }) choice.SelectedIndex = 0;
            from.SelectedDate = through.SelectedDate = null; people.SelectedItems!.Clear(); duplicates.IsChecked = false;
            await Load(0);
        };
        cards.SelectionChanged += (_, _) =>
        {
            addAlbum.IsEnabled = management.IsEnabled = inspect.IsEnabled = identity.IsEnabled = eventButton.IsEnabled = cards.SelectedItem is Card;
            selectionCount.Text = $"{cards.SelectedItems!.Count} selected";
        };
        selectAll.Click += (_, _) =>
        {
            if (cards.ItemsSource is not IEnumerable<Card> visible) return;
            cards.SelectedItems!.Clear();
            foreach (var card in visible) cards.SelectedItems.Add(card);
        };
        cards.DoubleTapped += (_, _) => { if (inspect.IsEnabled) inspect.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); };
        cards.KeyDown += (_, args) => { if (args.Key == Key.Enter && inspect.IsEnabled) { args.Handled = true; inspect.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); } };
        inspect.Click += async (_, _) => { if (cards.SelectedItem is not Card card) return; var h = card.Photo; await new MetadataInspector(new(h.Id, h.Name, h.Path, h.Source, "", "", "", h.Availability.ToString(), h.Metadata, ""), store.ReadMetadata(h.Id), store.ReadDescription(h.Id), store.ReadOcr(h.Id), store.ReadGeography(h.Id), catalogue: store).ShowDialog(this); };
        identity.Click += async (_, _) => { if (cards.SelectedItem is Card card) await new NamedPeopleWindow(store, card.Photo.Id).ShowDialog(this); };
        addAlbum.Click += async (_,_) => { var selection = cards.SelectedItems!.OfType<Card>().Select(c=>c.Photo).ToArray(); if(selection.Length>0)await new AlbumsWindow(store,selection).ShowDialog(this); };
        management.Click += async (_,_) => { var selection=cards.SelectedItems!.OfType<Card>().Select(c=>c.Photo).ToArray();if(selection.Length>0)await new ArchiveManagementWindow(store,selection[0],selection).ShowDialog(this); };
        eventButton.Click += async (_, _) => { var selection = cards.SelectedItems!.OfType<Card>().Select(c => c.Photo).ToArray(); if (selection.Length > 0) await new EventsWindow(store, selection[0], selection).ShowDialog(this); };
        var extras = new Expander { Header = "More filters", Content = new StackPanel { Spacing = 6, Children = { path, ocr, camera, new TextBlock { Text = "Capture date from / through", TextWrapping = TextWrapping.Wrap }, new WrapPanel { Children = { from, through } }, new TextBlock { Text = "Confirmed people (select multiple to find photos together)", TextWrapping = TextWrapping.Wrap }, people, place, eventSelect, album, bounds, availability, metadata, reviewStatus, duplicates } } };
        Avalonia.Automation.AutomationProperties.SetName(extras, "People, date, location and other filters");
        if (person.HasValue || eventId.HasValue || albumId.HasValue) extras.IsExpanded = true;
        var filterOptions = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = new StackPanel { Spacing = 8, Children = { source, semantic, semanticUnavailable, sort, new TextBlock { Text = "Photographs per page" }, size, extras } } };
        foreach (var button in new[] { search, cancel, clearFilters }) button.Margin = new Thickness(0, 0, 5, 5);
        var filterHeader = new StackPanel { Spacing = 6, Children = { text, new WrapPanel { Children = { search, clearFilters, cancel } } } };
        var filters = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 6, Children = { filterHeader, filterOptions, summary } };
        Grid.SetRow(filterOptions, 1); Grid.SetRow(summary, 2);
        foreach (var button in new[] { previous, next, selectAll, inspect, identity, eventButton, addAlbum, management }) button.Margin = new Thickness(0, 0, 5, 5);
        selectionCount.Margin = new Thickness(4, 0, 8, 5);
        var galleryBody = new Grid { Children = { cards, empty } };
        var gallery = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Children = { galleryBody, new WrapPanel { Children = { previous, next, selectionCount, selectAll, inspect, identity, eventButton, addAlbum, management } } } }; Grid.SetRow(gallery.Children[1], 1);
        var root = new Grid { Margin = new Thickness(16), ColumnDefinitions = new ColumnDefinitions("2*,5*"), ColumnSpacing = 16, Children = { filters, gallery } }; Grid.SetColumn(gallery, 1); Content = root;
        Opened += async (_, _) => await Load(0);
        Closed += (_, _) => { sequence++; request?.Cancel(); foreach (var bitmap in bitmaps) bitmap.Dispose(); thumbs.Clear(); };
    }
}
