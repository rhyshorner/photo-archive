using System.ComponentModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.Semantics;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Desktop;

internal sealed partial class PhotoGallery : UserControl, IDisposable
{
    private sealed class Card(PhotoHit photo, double width) : INotifyPropertyChanged
    {
        public PhotoHit Photo { get; } = photo;
        public Bitmap? Image { get; private set; }
        public double Width { get; private set; } = width;
        public double Height => Math.Round((Width - 12) * 0.73);
        public string PreviewName => $"Preview: {Photo.Name}";
        public string Tooltip => $"{Photo.Name}\n{Photo.Source} · {Photo.Path}" +
            (Photo.ProcessingIssue is { } issue ? "\n" + issue : "");
        public string Caption => Photo.Availability == FileAvailability.Present
            ? DateLabel(Photo.CaptureDate) : AvailabilityLabel(Photo.Availability);
        public string PreviewStatus { get; private set; } = photo.Availability == FileAvailability.Present
            ? "Loading preview…" : photo.Name + "\n" + AvailabilityLabel(photo.Availability);
        public override string ToString() => Photo.Name;
        public event PropertyChangedEventHandler? PropertyChanged;

        public void Resize(double value)
        {
            Width = value;
            PropertyChanged?.Invoke(this, new(nameof(Width)));
            PropertyChanged?.Invoke(this, new(nameof(Height)));
        }

        public void SetPreview(Bitmap? image, string reason = "Preview unavailable")
        {
            Image = image;
            PreviewStatus = image is null ? Photo.Name + "\n" + reason : "";
            PropertyChanged?.Invoke(this, new(nameof(Image)));
            PropertyChanged?.Invoke(this, new(nameof(PreviewStatus)));
        }
    }

    private sealed record Choice(Guid Id, string Name)
    {
        public override string ToString() => Name;
    }

    private readonly MainWindow main = null!;
    private readonly SqliteCatalogue store = null!;
    private readonly MapThumbnails thumbnails = null!;
    private readonly bool contextual;
    private readonly Guid? initialPerson;
    private readonly Guid? initialEvent;
    private readonly Guid? initialAlbum;
    private readonly Guid? initialPlace;
    private readonly LocationScope? location;
    private readonly long? affectedWorkflow;
    private readonly string? pack;
    private CancellationTokenSource? request;
    private CancellationTokenSource? previewRequest;
    private PhotoQuery? last;
    private SemanticQuery? similarity;
    private Card[] visible = [];
    private int detailIndex;
    private PhotoHit? detailPhoto;
    private readonly Dictionary<Guid, (PhotoHit Photo, int Offset)> retained = [];
    private bool changingPage;
    private bool searching;
    private bool hasNext;
    private string position = "";
    private int optionsRequest;
    private int selectionVersion;
    private string? visualText;
    private bool disposed;

    public PhotoGallery() => InitializeComponent();

    public PhotoGallery(MainWindow main, SqliteCatalogue store, Guid? person = null, Guid? eventId = null, Guid? albumId = null,
        Guid? place = null, LocationScope? location = null, string? pack = null, string? title = null, long? affectedWorkflow = null) : this()
    {
        this.main = main;
        this.store = store;
        thumbnails = new(store);
        this.location = location;
        this.affectedWorkflow = affectedWorkflow;
        this.pack = pack;
        initialPlace = place;
        contextual = affectedWorkflow.HasValue || person.HasValue || eventId.HasValue || albumId.HasValue || place.HasValue || location.HasValue;
        if (contextual) Heading.Text = title ?? "Collection";
        if (place.HasValue) PlaceChoice.IsVisible = false;
        if (eventId.HasValue) EventChoice.IsVisible = false;
        if (albumId.HasValue) AlbumChoice.IsVisible = false;
        PageSize.ItemsSource = new[] { 30, 60, 100 };
        PageSize.SelectedIndex = 0;
        Availability.ItemsSource = new[] { "Any availability", "Available", "Missing", "Source unavailable", "Previous folder binding" };
        Metadata.ItemsSource = new[] { "Any metadata status" }.Concat(Enum.GetNames<MetadataStatus>()).ToArray();
        ReviewStatus.ItemsSource = new[] { "Any review status" }.Concat(Enum.GetNames<DescriptionReviewState>()).ToArray();
        Availability.SelectedIndex = Metadata.SelectedIndex = ReviewStatus.SelectedIndex = 0;
        Mode.SelectionChanged += (_, _) =>
        {
            if (searching) request?.Cancel();
            UpdateMode();
        };
        SearchText.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter || !Search.IsEnabled) return;
            e.Handled = true;
            await LoadAsync();
        };
        Search.Click += async (_, _) => await LoadAsync();
        Sort.SelectionChanged += async (_, _) =>
        {
            if (last is not null && similarity is null) await LoadAsync();
        };
        PageSize.SelectionChanged += async (_, _) =>
        {
            if (last is not null && PageSize.SelectedItem is int size && size != last.Size)
                await LoadAsync(reload: true, size: size);
        };
        Configure.Click += async (_, _) =>
        {
            if (main.Model.Semantic is not null)
            {
                main.Process(ContextSource, focus: JobKind.Semantic);
                if (Owner != main) Owner.Close();
                return;
            }
            if (contextual) await new WorkspaceSettingsWindow(main.Model, true).ShowDialog(Owner);
            else main.Model.Tab = 10;
        };
        AddFolder.Click += async (_, _) => await main.AddFolderAsync();
        Filters.Click += async (_, _) =>
        {
            if (FilterPanel.IsVisible) CloseFilters();
            else if (await RefreshOptionsAsync())
            {
                FilterPanel.IsVisible = true;
                SourceChoice.Focus();
            }
        };
        Apply.Click += async (_, _) => await LoadAsync();
        Dismiss.Click += (_, _) => CloseFilters();
        Reset.Click += async (_, _) => await ResetAsync();
        Previous.Click += async (_, _) => await LoadAsync(-1);
        Next.Click += async (_, _) => await LoadAsync(1);
        Cancel.Click += (_, _) => request?.Cancel();
        Smaller.Click += (_, _) => Zoom.Value -= Zoom.TickFrequency;
        Larger.Click += (_, _) => Zoom.Value += Zoom.TickFrequency;
        Zoom.ValueChanged += (_, _) => ResizeCards();
        Cards.SizeChanged += (_, _) => ResizeCards();
        SizeChanged += (_, _) =>
        {
            ZoomControls.IsVisible = Bounds.Width >= 740 && Bounds.Height >= 500;
            UpdateEditPlacement();
            Heading.IsVisible = Bounds.Width >= 640 || contextual;
        };
        Similar.Click += async (_, _) => await CompareAsync(Similar);
        DetailSimilar.Click += async (_, _) => await CompareAsync(DetailSimilar);
        Compare.Click += async (_, _) => await CompareAsync(Compare);
        Cards.SelectionChanged += (_, _) => UpdateSelection();
        ClearSelection.Click += (_, _) =>
        {
            retained.Clear();
            Cards.UnselectAll();
            UpdateSelection();
            Summary.Text = position + " · Selection cleared.";
            SelectAll.Focus();
        };
        ShowSelection.Click += async (_, _) =>
        {
            var target = retained.Values.Where(item => item.Offset / last!.Size * last.Size != last.Offset)
                .OrderBy(item => item.Offset < last?.Offset).ThenBy(item => item.Offset).FirstOrDefault();
            if (target.Photo is not null) await LoadAsync(reload: true, offset: target.Offset / last!.Size * last.Size);
            if (!disposed && Cards.SelectedItem is Card card)
            {
                Cards.ScrollIntoView(card);
                if (Inspect.IsVisible) Inspect.Focus(NavigationMethod.Tab);
                else ShowSelection.Focus(NavigationMethod.Tab);
            }
        };
        SelectAll.Click += (_, _) => Cards.SelectAll();
        Cards.DoubleTapped += async (_, _) => await InspectAsync();
        Cards.AddHandler(KeyDownEvent, InspectWithKeyboard, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Inspect.Click += async (_, _) => await InspectAsync();
        Back.Click += (_, _) => BackToGallery();
        PreviewActions.Children.Add(UserGuide.Link(18, "Preview help"));
        PreviewDetails.Click += async (_, _) => await ShowEvidenceAsync();
        SourceInfo.Click += (_, _) =>
        {
            main.Model.SelectedSource = main.Model.Sources.FirstOrDefault(s => s.Id == detailPhoto?.SourceId);
            main.Model.Tab = 1;
            if (Owner != main) Owner.Close();
        };
        RetryPreview.Click += async (_, _) =>
        {
            if (detailPhoto is not { } photo) return;
            RetryPreview.IsEnabled = false;
            try
            {
                if (photo.Availability == FileAvailability.SourceUnavailable)
                {
                    main.Model.SelectedSource = main.Model.Sources.FirstOrDefault(s => s.Id == photo.SourceId);
                    await main.Model.RefreshAsync();
                }
                if (detailPhoto == photo && !disposed) await RefreshAsync();
            }
            finally { RetryPreview.IsEnabled = true; }
        };
        PriorPhoto.Click += async (_, _) => await ShowDetailAsync(detailIndex - 1);
        NextPhoto.Click += async (_, _) => await ShowDetailAsync(detailIndex + 1);
        Advanced.Click += async (_, _) => await ShowEvidenceAsync();
        Identity.Click += async (_, _) => await OpenActionAsync(new NamedPeopleWindow(store, detailPhoto!.Id));
        Review.Click += async (_, _) => await ManageAsync(PhotoAction.Edit);
        CompactEdit.Click += async (_, _) => await ManageAsync(PhotoAction.Edit);
        Manage.Click += async (_, _) => await ManageAsync(PhotoAction.Edit);
        ProcessFolder.Click += async (_, _) =>
        {
            More.Flyout?.Hide();
            if (await ResolveSelectionAsync() is not [var hit]) return;
            var path = hit.Path.Contains('/') ? hit.Path[..hit.Path.LastIndexOf('/')] : "";
            main.Process(hit.SourceId, path);
            if (Owner != main) Owner.Close();
        };
        Publish.Click += async (_, _) => await ManageAsync(PhotoAction.Publish);
        Organise.Click += async (_, _) => await ManageAsync(PhotoAction.Organise);
        PublishDetail.Click += async (_, _) => await ManageAsync(PhotoAction.Publish);
        OrganiseDetail.Click += async (_, _) => await ManageAsync(PhotoAction.Organise);
        PeopleReview.Click += async (_, _) =>
        {
            if (await ResolveSelectionAsync() is [var photo]) await OpenActionAsync(new NamedPeopleWindow(store, photo.Id));
        };
        AddAlbum.Click += async (_, _) => await MembershipAsync(false, false);
        AddEvent.Click += async (_, _) => await MembershipAsync(true, false);
        RemoveAlbum.Click += async (_, _) => await MembershipAsync(false, true);
        RemoveEvent.Click += async (_, _) => await MembershipAsync(true, true);
        LocationReview.Click += async (_, _) => await ShowEvidenceAsync(locationReview: true);
        UpdateMode();
        UpdateSelection();
        initialPerson = person;
        initialEvent = eventId;
        initialAlbum = albumId;
    }

    private Window Owner => (Window)TopLevel.GetTopLevel(this)!;

    public async Task StartAsync()
    {
        if (await RefreshOptionsAsync()) await LoadAsync();
        else if (!disposed)
        {
            EmptyTitle.Text = "Library unavailable";
            EmptyMessage.Text = "Check your workspace and try again.";
        }
    }

    private async Task<bool> RefreshOptionsAsync()
    {
        var version = ++optionsRequest;
        var selectedPeople = People.SelectedItems!.OfType<NamedPerson>().Select(p => p.Id).ToHashSet();
        if (initialPerson is { } person) selectedPeople.Add(person);
        var selectedEvent = initialEvent ?? SelectedId(EventChoice);
        var selectedAlbum = initialAlbum ?? SelectedId(AlbumChoice);
        try
        {
            var options = await Task.Run(() =>
            {
                var names = store.NamedPeople(archived: true).ToList();
                foreach (var id in selectedPeople)
                    if (names.All(p => p.Id != id) && store.NamedPersonById(id) is { } extra) names.Add(extra);
                var events = store.ArchiveEvents().Where(e => e.Confirmed).ToList();
                if (selectedEvent is { } key && events.All(e => e.Id != key) &&
                    store.ArchiveEventById(key) is { Confirmed: true, Archived: false } extraEvent) events.Add(extraEvent);
                var albums = store.Albums(archived: true).ToList();
                if (selectedAlbum is { } album && albums.All(a => a.Id != album) && store.AlbumById(album) is { } extraAlbum)
                    albums.Add(extraAlbum);
                return (Sources: store.Sources(), Names: names, Places: store.Places(), Events: events, Albums: albums);
            });
            if (disposed || version != optionsRequest) return false;
            SetChoices(SourceChoice, "All folders", options.Sources.Select(s => new Choice(s.Id,
                s.Availability == SourceAvailability.Available ? s.Name : $"{s.Name} · unavailable")), SelectedId(SourceChoice));
            SetChoices(PlaceChoice, "Any saved place", options.Places.Select(p => new Choice(p.Id, p.Name)), SelectedId(PlaceChoice));
            SetChoices(EventChoice, "Any confirmed event", options.Events.Select(e => new Choice(e.Id, e.Name)), selectedEvent);
            SetChoices(AlbumChoice, "Any album", options.Albums.Select(a => new Choice(a.Id, a.Name)), selectedAlbum);
            People.ItemsSource = options.Names;
            foreach (var name in options.Names.Where(p => selectedPeople.Contains(p.Id))) People.SelectedItems!.Add(name);
            return true;
        }
        catch (Exception e) when (IsReadError(e))
        {
            if (version == optionsRequest && !disposed) Summary.Text = "Could not load filters. Check the workspace and try again.";
            return false;
        }
    }

    private static Guid? SelectedId(ComboBox box) => (box.SelectedItem as Choice)?.Id;

    private static void SetChoices(ComboBox box, string label, IEnumerable<Choice> choices, Guid? selected)
    {
        var items = choices.ToList();
        if (selected is { } id && items.All(c => c.Id != id)) items.Add(new(id, "Unavailable collection"));
        box.ItemsSource = new object[] { label }.Concat(items).ToArray();
        box.SelectedIndex = items.FindIndex(c => c.Id == selected) + 1;
    }

    internal void UpdateMode()
    {
        var visual = Mode.SelectedIndex == 1;
        VisualHint.IsVisible = visual;
        Configure.Content = main.Model.Semantic is null ? "Configure components" : "Review indexing";
        VisualExplanation.Text = main.Model.Semantic is null
            ? "Visual search needs a local model. Activate it in Components, then process your photographs."
            : VisualAdvice;
        SearchText.PlaceholderText = visual ? "Describe a scene or subject" : "Search names, filenames and descriptions";
        Search.IsEnabled = !visual || main.Model.Semantic is not null;
        Sort.IsEnabled = !visual;
    }

    private const string VisualAdvice = "Ranked by approximate visual similarity. Even the closest match may be poor. " +
        "Unsupported or failed images may be missing. Check Jobs for details.";

    private void CloseFilters()
    {
        FilterPanel.IsVisible = false;
        Filters.Focus();
    }

    internal Guid? ContextSource => detailPhoto?.SourceId ?? SelectedId(SourceChoice);

    public void FocusSearch() => SearchText.Focus();

    public async Task BrowseFolderAsync(Guid source)
    {
        if (await RefreshOptionsAsync())
        {
            ClearFilters();
            SourceChoice.SelectedItem = SourceChoice.Items.OfType<Choice>().FirstOrDefault(c => c.Id == source);
            if (SelectedId(SourceChoice) == source) await LoadAsync();
        }
    }

    private void ClearFilters()
    {
        SearchText.Text = PathFilter.Text = Ocr.Text = Camera.Text = BoundsFilter.Text = "";
        Mode.SelectedIndex = 0;
        foreach (var choice in new[] { SourceChoice, Availability, Metadata, ReviewStatus, PlaceChoice, EventChoice, AlbumChoice })
            choice.SelectedIndex = 0;
        FromDate.SelectedDate = ThroughDate.SelectedDate = null;
        People.SelectedItems!.Clear();
        Duplicates.IsChecked = false;
    }

    private async Task ResetAsync()
    {
        ClearFilters();
        await LoadAsync();
    }

    private PhotoQuery ReadQuery()
    {
        GeographicBox? box = null;
        if (!string.IsNullOrWhiteSpace(BoundsFilter.Text))
        {
            var values = BoundsFilter.Text.Split(',').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
            if (values.Length != 4) throw new ArgumentException("Enter four coordinate bounds.");
            box = new(values[0], values[1], values[2], values[3]);
        }
        var people = People.SelectedItems!.OfType<NamedPerson>().Select(p => p.Id).ToHashSet();
        if (initialPerson is { } person) people.Add(person);
        return new(Mode.SelectedIndex == 0 ? SearchText.Text ?? "" : "", PathFilter.Text ?? "", Ocr.Text ?? "",
            SelectedId(SourceChoice), FromDate.SelectedDate is { } f ? DateOnly.FromDateTime(f.Date) : null,
            ThroughDate.SelectedDate is { } t ? DateOnly.FromDateTime(t.Date) : null, Camera.Text ?? "",
            people.ToArray(), initialPlace ?? SelectedId(PlaceChoice),
            initialEvent ?? SelectedId(EventChoice), box, Duplicates.IsChecked == true,
            Availability.SelectedIndex > 0 ? (FileAvailability)(Availability.SelectedIndex - 1) : null,
            Metadata.SelectedIndex > 0 ? (MetadataStatus)(Metadata.SelectedIndex - 1) : null,
            (PhotoSort)Sort.SelectedIndex, Size: (int)PageSize.SelectedItem!,
            Review: ReviewStatus.SelectedIndex > 0 ? (DescriptionReviewState)(ReviewStatus.SelectedIndex - 1) : null,
            Album: initialAlbum ?? SelectedId(AlbumChoice), Location: location, Pack: pack, AffectedWorkflow: affectedWorkflow);
    }

    private string FilterLabels(PhotoQuery query, string? visual)
    {
        var labels = new List<string>();
        if (visual is not null) labels.Add($"Visual meaning · {visual}");
        if (!string.IsNullOrWhiteSpace(query.Text)) labels.Add($"Text · {query.Text}");
        foreach (var box in new[] { SourceChoice, PlaceChoice, EventChoice, AlbumChoice, Availability, Metadata, ReviewStatus })
            if (box.IsVisible && box.SelectedIndex > 0) labels.Add(box.SelectedItem!.ToString()!);
        labels.AddRange(People.SelectedItems!.OfType<NamedPerson>().Select(p => p.Name));
        if (query.From is { } from) labels.Add($"From {from:d MMM yyyy}");
        if (query.Through is { } through) labels.Add($"Through {through:d MMM yyyy}");
        if (query.ExactDuplicates) labels.Add("Exact duplicates");
        if (query.Bounds is not null) labels.Add("GPS bounds");
        foreach (var value in new[] { query.Path, query.Ocr, query.Camera })
            if (!string.IsNullOrWhiteSpace(value)) labels.Add(value);
        return string.Join("  ·  ", labels);
    }

    public async Task RefreshAsync()
    {
        if (last is null || disposed || searching) return;
        if (await RefreshOptionsAsync()) await LoadAsync(reload: true);
    }

    private async Task LoadAsync(int direction = 0, bool reload = false, int? offset = null, int? size = null)
    {
        if (disposed) return;
        var reuse = last is not null && (direction != 0 || reload);
        PhotoQuery query;
        try
        {
            query = reuse ? last! with
            {
                Size = size ?? last!.Size,
                Offset = size is int limit ? last!.Offset / limit * limit : offset ?? Math.Max(0, last!.Offset + direction * last.Size)
            } : ReadQuery();
            if (query.From > query.Through) throw new ArgumentException();
        }
        catch (Exception e) when (e is ArgumentException or FormatException or OverflowException)
        {
            Summary.Text = "Check the dates and coordinate bounds, then try again.";
            return;
        }
        var visual = reuse ? visualText : Mode.SelectedIndex == 1 ? SearchText.Text?.Trim() ?? "" : null;
        if (visual is not null && (visual.Length == 0 || main.Model.Semantic is null))
        {
            Summary.Text = "Enter a description and check that a local model is available.";
            return;
        }
        if (FilterPanel.IsVisible) CloseFilters();
        var labels = reuse ? FilterSummary.Text : FilterLabels(query, visual);
        optionsRequest++;
        searching = true;
        Cards.IsEnabled = SelectAll.IsEnabled = false;
        More.Flyout?.Hide();
        UpdateSelection();
        request?.Cancel();
        request?.Dispose();
        request = new();
        var token = request.Token;
        Previous.IsEnabled = Next.IsEnabled = PageSize.IsEnabled = false;
        Cancel.IsVisible = true;
        Summary.Text = "Searching your library…";
        try
        {
            var semantic = reuse ? similarity : null;
            if (semantic is null && visual is not null && main.Model.Semantic is { } provider)
            {
                var vector = await Task.Run(() => provider.TextAsync(visual, token), token);
                semantic = new(provider.Space, vector);
            }
            var pageQuery = semantic is null ? query : query with { Size = Math.Min(query.Size, 100 - query.Offset) };
            var page = await Task.Run(() => store.SearchPhotos(pageQuery, semantic, token), token);
            if (reload && page.Items.Count == 0 && query.Offset > 0)
            {
                query = query with { Offset = Math.Max(0, query.Offset - query.Size) };
                page = await Task.Run(() => store.SearchPhotos(query, semantic, token), token);
            }
            token.ThrowIfCancellationRequested();
            string? explanation = null;
            if (semantic is not null)
            {
                var coverage = await Task.Run(() => store.SemanticCoverage(semantic.Space), token);
                token.ThrowIfCancellationRequested();
                explanation = $"{coverage.Indexed:N0} indexed · {coverage.Missing:N0} unindexed across current library files. " + VisualAdvice;
            }
            var prior = retained.Values.ToArray();
            var valid = reuse && await Task.Run(() => MatchesSelection(prior, query, semantic, token, page), token);
            token.ThrowIfCancellationRequested();
            var cleared = !valid && prior.Length > 0;
            if (!valid) retained.Clear();
            if (explanation is not null && Mode.SelectedIndex == 1) VisualExplanation.Text = explanation;
            last = query;
            similarity = semantic;
            visualText = visual;
            FilterSummary.Text = labels;
            Active.IsVisible = !string.IsNullOrEmpty(labels);
            Sort.IsEnabled = semantic is null && Mode.SelectedIndex == 0;
            changingPage = true;
            ClearCards(keepDetail: valid && reload && detailPhoto is not null);
            visible = page.Items.Select(hit => new Card(hit, CardWidth())).ToArray();
            Cards.ItemsSource = visible;
            foreach (var card in visible.Where(c => retained.ContainsKey(c.Photo.Id))) Cards.SelectedItems!.Add(card);
            changingPage = searching = false;
            Cards.IsEnabled = SelectAll.IsEnabled = true;
            UpdateSelection();
            if (offset.HasValue && Cards.SelectedItem is Card selected) Cards.ScrollIntoView(selected);
            SelectAll.IsVisible = visible.Length > 0;
            hasNext = page.More && query.Offset + query.Size <= 1_000_000;
            PageSize.IsEnabled = true;
            Previous.IsEnabled = query.Offset > 0;
            Next.IsEnabled = hasNext;
            if (direction != 0 || size.HasValue)
            {
                if (visible.Length > 0) Cards.ScrollIntoView(visible[0]);
                if (direction != 0) (direction > 0 && hasNext || !Previous.IsEnabled ? Next : Previous).Focus(NavigationMethod.Tab);
            }
            Empty.IsVisible = visible.Length == 0;
            AddFolder.IsVisible = !contextual && !Active.IsVisible && SourceChoice.ItemCount == 1;
            EmptyTitle.Text = AddFolder.IsVisible ? "Your photograph library" : contextual || Active.IsVisible ? "No matches" : "No photographs yet";
            EmptyMessage.Text = AddFolder.IsVisible ? "Choose a folder to browse photographs in their original location."
                : semantic is not null ? "No indexed photographs match these filters. Review indexing or clear filters."
                : Active.IsVisible ? "Try different words or clear your filters."
                : location == LocationScope.Recorded ? "No plottable recorded GPS. Return to Places to check unknown references, conflicting records and photos awaiting processing."
                : affectedWorkflow.HasValue ? "No matching revisions remain. Changed photographs may no longer match these results."
                : contextual ? "There are no photographs in this collection yet."
                : "Check Jobs for scan progress or choose a folder to process.";
            var end = query.Offset + visible.Length;
            var total = page.More && !Active.IsVisible && !contextual ? main.Model.Overview.Candidates : end;
            var result = visible.Length == 0 ? "0 photographs"
                : !page.More && end == 1 ? "1 photograph"
                : $"Page {query.Offset / query.Size + 1:N0} · Showing {query.Offset + 1:N0}–{end:N0}" +
                  (page.More && total <= end ? " photographs" : $" of {Math.Max(end, total):N0} photographs");
            if (page.More && !hasNext) result += " · Narrow filters to continue";
            if (semantic is not null) result += " · Up to 100 closest matches";
            var missing = visible.Count(c => c.Photo.Availability != FileAvailability.Present);
            if (missing > 0) result += $" · {missing} unavailable";
            position = result;
            Summary.Text = result + (!cleared ? "" : reuse ? " · Selection changed or unavailable. Select again." : " · New results. Selection cleared.");
            if (detailPhoto is { } current) await ShowDetailAsync(current);
            var available = visible.Where(card => card.Photo.Availability == FileAvailability.Present).ToArray();
            for (var i = 0; i < available.Length; i += 2)
            {
                token.ThrowIfCancellationRequested();
                await Task.WhenAll(available.Skip(i).Take(2).Select(card => LoadThumbnailAsync(card, token)));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (IsReadError(e) || e is ArgumentException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
        {
            if (!token.IsCancellationRequested)
            {
                Summary.Text = "Search unavailable. Check your filters and local components and try again.";
                if (last is null) EmptyTitle.Text = "Could not open your photographs";
            }
        }
        finally
        {
            if (request?.Token == token && !disposed)
            {
                if (searching)
                {
                    searching = false;
                    Cards.IsEnabled = SelectAll.IsEnabled = true;
                    UpdateSelection();
                }
                Cancel.IsVisible = false;
                PageSize.IsEnabled = true;
                if (last is not null && size.HasValue && last.Size != size) PageSize.SelectedItem = last.Size;
                Previous.IsEnabled = last?.Offset > 0;
                Next.IsEnabled = hasNext;
                if (token.IsCancellationRequested)
                {
                    Summary.Text = "Search cancelled.";
                    foreach (var card in visible.Where(c => c.Image is null && c.Photo.Availability == FileAvailability.Present))
                        card.SetPreview(null);
                }
            }
        }
    }

    internal static bool IsReadError(Exception e) => e is IOException or UnauthorizedAccessException or InventoryPolicyException or SqliteException;

    private async Task<Bitmap> DecodeAsync(PhotoHit photo, int edge, CancellationToken token)
    {
        var bytes = await thumbnails.Read(new(photo.Row, photo.Id, photo.SourceId, photo.Name, photo.Path, ""), token, edge, photo.Revision);
        token.ThrowIfCancellationRequested();
        using var stream = new MemoryStream(bytes);
        return new Bitmap(stream);
    }

    private async Task LoadThumbnailAsync(Card card, CancellationToken token)
    {
        try { card.SetPreview(await DecodeAsync(card.Photo, 360, token)); }
        catch (Exception e) when (IsReadError(e))
        {
            if (!token.IsCancellationRequested) card.SetPreview(null, PreviewIssue(e).Title);
        }
    }

    private double CardWidth()
    {
        var available = Math.Max(120, Cards.Bounds.Width - 24);
        var columns = Math.Max(1, (int)Math.Round(available / (Zoom.Value + 8)));
        return Math.Min(Zoom.Maximum, Math.Floor(available / columns) - 8);
    }

    private void ResizeCards()
    {
        var width = CardWidth();
        foreach (var card in visible) card.Resize(width);
        Smaller.IsEnabled = Zoom.Value > Zoom.Minimum;
        Larger.IsEnabled = Zoom.Value < Zoom.Maximum;
    }

    private PhotoHit[] Selection() => searching ? [] : retained.Values.Select(entry => entry.Photo).ToArray();

    // A page offset is only a lookup hint. Refuse the entire scope if any occurrence moved or changed.
    private bool MatchesSelection((PhotoHit Photo, int Offset)[] entries, PhotoQuery query, SemanticQuery? semantic,
        CancellationToken token, PhotoPage? current = null)
    {
        foreach (var group in entries.GroupBy(e => e.Offset / query.Size * query.Size))
        {
            var size = semantic is null ? query.Size : Math.Min(query.Size, 100 - group.Key);
            var page = current is not null && group.Key == query.Offset ? current :
                store.SearchPhotos(query with { Offset = group.Key, Size = size }, semantic, token);
            if (group.Any(e => !page.Items.Any(hit => hit.Id == e.Photo.Id && hit.SourceId == e.Photo.SourceId &&
                hit.Revision == e.Photo.Revision && hit.Path == e.Photo.Path && hit.Availability == e.Photo.Availability))) return false;
        }
        return true;
    }

    private async Task<PhotoHit[]> ResolveSelectionAsync()
    {
        if (searching || last is not { } query || disposed) return [];
        var version = ++selectionVersion;
        var entries = retained.Values.ToArray();
        var token = request?.Token ?? CancellationToken.None;
        var semantic = similarity;
        try
        {
            var valid = await Task.Run(() => MatchesSelection(entries, query, semantic, token), token);
            if (version != selectionVersion || disposed) return [];
            if (valid && (detailPhoto is null || entries is [var entry] && entry.Photo.Id == detailPhoto.Id))
                return Selection();
            (Detail.IsVisible ? Warnings : Summary).Text = "Selection changed or unavailable. Return to the gallery and select again.";
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (IsReadError(e))
        {
            if (version == selectionVersion && !disposed)
                (Detail.IsVisible ? Warnings : Summary).Text = "Selection unavailable. Refresh and try again.";
        }
        return [];
    }

    private void UpdateSelection()
    {
        if (changingPage || disposed) return;
        selectionVersion++;
        var selected = Cards.SelectedItems!.OfType<Card>().ToHashSet();
        for (var index = 0; index < visible.Length; index++)
        {
            var card = visible[index];
            if (selected.Contains(card)) retained[card.Photo.Id] = (card.Photo, last!.Offset + index);
            else retained.Remove(card.Photo.Id);
        }
        var count = retained.Count;
        var available = retained.Values.All(e => e.Photo.Availability == FileAvailability.Present);
        ProcessFolder.IsVisible = !contextual && count == 1 && available;
        SelectionCount.Text = count == 0 ? "" : $"{count} selected · {selected.Count} on this page · {count - selected.Count} elsewhere" +
            (available ? "" : " · Unavailable files can only be inspected.");
        ActionScope.Text = SelectionCount.Text;
        ShowSelection.IsVisible = ClearSelection.IsVisible = count > 0;
        ShowSelection.IsEnabled = ClearSelection.IsEnabled = Inspect.IsEnabled = !searching;
        Manage.IsEnabled = More.IsEnabled = !searching && available;
        Inspect.IsVisible = count == 1;
        More.IsVisible = count > 0;
        UpdateEditPlacement();
        CompactEdit.Content = Manage.Content = count > 1 ? "Review shared attribution" : "Edit photograph details";
        PeopleReview.IsVisible = count == 1;
        RemoveAlbum.IsVisible = last?.Album.HasValue == true && count > 0;
        RemoveEvent.IsVisible = last?.Event.HasValue == true && count > 0;
        Similar.IsVisible = count == 1;
        Compare.IsVisible = count == 2;
        Similar.IsEnabled = Compare.IsEnabled = !searching;
        SelectionCount.IsVisible = count > 0;
    }

    private void UpdateEditPlacement()
    {
        CompactEdit.IsVisible = Bounds.Width < 780;
        Manage.IsVisible = !CompactEdit.IsVisible && retained.Count > 0;
    }

    private async Task InspectAsync()
    {
        if (Inspect.IsVisible && await ResolveSelectionAsync() is [var photo]) await ShowDetailAsync(photo);
    }

    private async Task ManageAsync(PhotoAction action)
    {
        var selection = await ResolveSelectionAsync();
        if (selection.Length == 0 || selection.Any(p => p.Availability != FileAvailability.Present)) return;
        Window window = action == PhotoAction.Edit
            ? new PrivateReviewWindow(store, selection[0], selection)
            : new ArchiveManagementWindow(store, action, selection);
        await OpenActionAsync(window);
        if (!disposed) await main.CheckRecoveryAsync(store);
    }

    private async Task OpenActionAsync(Window window)
    {
        More.Flyout?.Hide();
        await window.ShowDialog(Owner);
        if (disposed) return;
        if (detailPhoto is { } current) await ShowDetailAsync(current);
        else
        {
            await RefreshAsync();
            if (Cards.SelectedItem is Card card) Cards.ScrollIntoView(card);
        }
    }

    private async Task ShowEvidenceAsync(bool locationReview = false)
    {
        var hit = detailPhoto!;
        var token = previewRequest!.Token;
        var geocoder = main.Model.Geocoder;
        try
        {
            var data = await Task.Run(() =>
            {
                var active = geocoder?.Availability.Identity;
                return (Metadata: store.ReadMetadata(hit.Id), Description: store.ReadDescription(hit.Id),
                    Ocr: store.ReadOcr(hit.Id), Geography: store.ReadGeography(hit.Id),
                    Enrichment: store.ReadEnrichment(hit.Id, active), Temporal: store.ReadTemporalLocation(hit.Id, active));
            });
            if (token.IsCancellationRequested) return;
            var inspector = new MetadataInspector(new(hit.Id, hit.Name, hit.Path, hit.Source, "", "", "",
                hit.Availability.ToString(), hit.Metadata, ""), data.Metadata, data.Description, data.Ocr,
                data.Geography, data.Enrichment, data.Temporal, store, () => geocoder?.Availability.Identity);
            if (locationReview) inspector.ShowLocationReview();
            await OpenActionAsync(inspector);
        }
        catch (Exception error) when (IsReadError(error))
        {
            if (!token.IsCancellationRequested) Warnings.Text = "Could not open the evidence. Refresh the photograph and try again.";
        }
    }

    private void ClearPreview()
    {
        previewRequest?.Cancel();
        previewRequest?.Dispose();
        previewRequest = null;
        var image = Preview.Source as Bitmap;
        Preview.Source = null;
        image?.Dispose();
    }

    private void BackToGallery()
    {
        selectionVersion++;
        detailPhoto = null;
        ClearPreview();
        Detail.IsVisible = false;
        Browse.IsVisible = true;
        if (Cards.SelectedItem is Card card)
        {
            Cards.ScrollIntoView(card);
            if (Inspect.Focus(NavigationMethod.Tab)) return;
        }
        if (ShowSelection.IsVisible) ShowSelection.Focus(NavigationMethod.Tab);
        else Filters.Focus(NavigationMethod.Tab);
    }

    private void ClearCards(bool keepDetail = false)
    {
        if (Detail.IsVisible && !keepDetail) BackToGallery();
        Cards.ItemsSource = null;
        foreach (var card in visible) card.Image?.Dispose();
        visible = [];
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!searching && e.KeyModifiers == KeyModifiers.Control && Browse.IsVisible && !FilterPanel.IsVisible &&
            (e.Key == Key.PageDown && Next.IsEnabled || e.Key == Key.PageUp && Previous.IsEnabled))
        {
            e.Handled = true;
            _ = LoadAsync(e.Key == Key.PageDown ? 1 : -1);
        }
        if (e.Key == Key.Escape && (Detail.IsVisible || FilterPanel.IsVisible))
        {
            e.Handled = true;
            if (Detail.IsVisible) BackToGallery();
            else CloseFilters();
        }
        base.OnKeyDown(e);
    }

    private async void InspectWithKeyboard(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !Inspect.IsVisible) return;
        e.Handled = true;
        await InspectAsync();
    }

    public void Dispose()
    {
        disposed = true;
        request?.Cancel();
        request?.Dispose();
        request = null;
        ClearCards();
        ClearPreview();
        thumbnails.Clear();
    }
}
