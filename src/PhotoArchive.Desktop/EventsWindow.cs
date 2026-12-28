using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Desktop;

internal sealed class EventsWindow : Window
{
    public EventsWindow(SqliteCatalogue store, PhotoHit? photograph = null, IReadOnlyList<PhotoHit>? selection = null, Guid? initial = null)
    {
        Title = "Events"; Width = 1080; Height = 780; MinWidth = 680; MinHeight = 480;
        var sources = store.Sources(); var source = new ComboBox { ItemsSource = sources.Select(s => s.Name).ToArray(), PlaceholderText = "Choose discovery source" };
        var folder = new TextBox { PlaceholderText = "Relative folder (empty = root)" }; var recursive = new CheckBox { Content = "Include subfolders" };
        long? discoveryJob = null;
        var pause = new Button { Content = "Pause discovery" }; var resume = new Button { Content = "Resume discovery" };
        var discover = new Button { Content = "Suggest events from cached evidence" }; var cancel = new Button { Content = "Cancel discovery", IsEnabled = false };
        var search = new TextBox { PlaceholderText = "Find events by name or type" }; var archived = new CheckBox { Content = "Include archived events" };
        var events = new ListBox { Height = 160 }; var title = new TextBox { PlaceholderText = "Event name" }; var type = new TextBox { PlaceholderText = "Event type, e.g. holiday" };
        var parent = new ComboBox { PlaceholderText = "Optional parent event" }; var clearParent = new CheckBox { Content = "Clear parent when saving" };
        var confirmed = new CheckBox { Content = "Confirm this event's name and type" }; var create = new Button { Content = "Create event" }; var save = new Button { Content = "Save event" }; var archive = new Button { Content = "Archive / restore event" };
        var mergeTarget = new ComboBox { PlaceholderText = "Destination event" }; var approveMerge = new CheckBox { Content = "Confirm event merge" }; var merge = new Button { Content = "Merge into destination" }; var split = new Button { Content = "Split selected photographs into destination" };
        var photos = new ListBox { MinHeight = 235, SelectionMode = SelectionMode.Multiple };
        photos.ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel());
        ScrollViewer.SetHorizontalScrollBarVisibility(photos, ScrollBarVisibility.Disabled);
        var counts = new TextBlock { TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };
        var all = new Button { Content = "Select all displayed" };
        var clear = new Button { Content = "Clear selection" };
        all.Click += (_, _) => photos.SelectAll();
        clear.Click += (_, _) => photos.SelectedItems!.Clear();
        var preview = new Image { Height = 140, Stretch = Stretch.Uniform, IsVisible = false }; var previous = new Button { Content = "Previous photographs" }; var next = new Button { Content = "Next photographs" };
        Avalonia.Automation.AutomationProperties.SetName(preview, "Event photograph preview");
        var accept = new Button { Content = "Confirm selected memberships" }; var reject = new Button { Content = "Reject selected memberships" }; var add = new Button { Content = selection is { Count: > 1 } ? $"Add {selection.Count} selected photographs" : "Add selected explorer photograph", IsVisible = photograph is not null };
        var enrich = new Button { Content = "Create event-enriched description" };
        var browse = new Button { Content = "Browse confirmed event photographs" }; var inspect = new Button { Content = "Inspect photograph" };
        var status = new TextBlock { Text = "Suggested occasions use observed capture times and shared contextual evidence. Confirm events and photograph membership separately.", TextWrapping = TextWrapping.Wrap };
        foreach (var field in new[] { folder, search, title, type }) Avalonia.Automation.AutomationProperties.SetName(field, field.PlaceholderText!);
        Avalonia.Automation.AutomationProperties.SetName(events, "Events");
        Avalonia.Automation.AutomationProperties.SetName(photos, "Event photographs");
        Avalonia.Automation.AutomationProperties.SetName(source, "Discovery source");
        Avalonia.Automation.AutomationProperties.SetName(parent, "Parent event");
        Avalonia.Automation.AutomationProperties.SetName(mergeTarget, "Destination event");
        var lifetime = new CancellationTokenSource(); var token = lifetime.Token; CancellationTokenSource? discovery = null; var thumbs = new MapThumbnails(store); Bitmap? bitmap = null; var generation = 0; var membershipGeneration = 0; var offset = 0; var eventOffset = 0; bool busy = false;
        photos.ItemTemplate = new FuncDataTemplate<EventPhoto>((item, _) =>
        {
            if (item is null) return new TextBlock();
            var hit = item.Photo;
            var image = new Image { Height = 125, Stretch = Stretch.Uniform };
            var hint = new TextBlock { Text = "Loading…", HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            Bitmap? thumbnail = null;
            var attached = 0;
            image.AttachedToVisualTree += async (_, _) =>
            {
                var version = ++attached;
                try
                {
                    var data = await thumbs.Read(new(hit.Row, hit.Id, hit.SourceId, hit.Name, hit.Path, ""), token, 240);
                    if (token.IsCancellationRequested || attached != version) return;
                    using var stream = new MemoryStream(data);
                    thumbnail = new Bitmap(stream);
                    image.Source = thumbnail;
                    hint.IsVisible = false;
                }
                catch (OperationCanceledException) { }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException)
                { if (attached == version) hint.Text = "Preview unavailable"; }
            };
            image.DetachedFromVisualTree += (_, _) =>
            {
                attached++;
                image.Source = null;
                thumbnail?.Dispose();
                thumbnail = null;
            };
            var state = item.Current ? item.Decision.ToString() : "Review again";
            var card = new StackPanel { Width = 165, Spacing = 4, Children = {
                new Grid { Children = { image, hint } },
                new TextBlock { Text = hit.Name, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = PhotoGallery.DateLabel(hit.CaptureDate) + " · " + state, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } } } };
            ToolTip.SetTip(card, item.Evidence);
            Avalonia.Automation.AutomationProperties.SetName(card, hit.Name + " · " + state);
            return card;
        });
        void UpdateCounts()
        {
            var rows = photos.ItemsSource as IReadOnlyList<EventPhoto> ?? [];
            counts.Text = $"{SelectedPhotos().Length} selected · {rows.Count(p => p.Current && p.Decision == EventDecision.Confirmed)} confirmed · " +
                $"{rows.Count(p => p.Current && p.Decision == EventDecision.Rejected)} rejected · {rows.Count(p => !p.Current || p.Decision == EventDecision.Suggested)} to review on this page";
            accept.IsEnabled = reject.IsEnabled = inspect.IsEnabled = SelectedPhotos().Length > 0;
            browse.IsEnabled = Selected() is { Confirmed: true };
        }
        ArchiveEvent? Selected() => events.SelectedItem as ArchiveEvent;
        EventPhoto[] SelectedPhotos() => photos.SelectedItems!.OfType<EventPhoto>().ToArray();
        CancellationTokenSource? previewLoad = null;
        void ClearPreview()
        {
            generation++;
            previewLoad?.Cancel();
            previewLoad?.Dispose();
            previewLoad = null;
            preview.Source = null;
            preview.IsVisible = false;
            Avalonia.Automation.AutomationProperties.SetName(preview, "Event photograph preview");
            bitmap?.Dispose();
            bitmap = null;
        }
        async Task Safe(Func<Task> work)
        {
            if (busy || token.IsCancellationRequested) return; busy = true;
            try { await work(); }
            catch (OperationCanceledException) { if (!token.IsCancellationRequested) status.Text = "Operation cancelled."; }
            catch (Exception e) when (e is InventoryPolicyException or ArgumentException or IOException or Microsoft.Data.Sqlite.SqliteException) { status.Text = e is InventoryPolicyException ? e.Message : "Event operation unavailable. Refresh and retry."; }
            finally { busy = false; }
        }
        async Task Refresh(Guid? selected = null)
        {
            var filter = search.Text ?? ""; var includeArchived = archived.IsChecked == true;
            var rows = await Task.Run(() => store.ArchiveEvents(filter, includeArchived, eventOffset).ToList(), token);
            if (selected is { } id && rows.All(e => e.Id != id) && store.ArchiveEventById(id) is { Archived: false } extra) rows.Add(extra);
            if (token.IsCancellationRequested) return; events.ItemsSource = rows; parent.ItemsSource = mergeTarget.ItemsSource = rows.Where(e => !e.Archived).ToArray();
            events.SelectedItem = rows.FirstOrDefault(e => e.Id == selected) ?? rows.FirstOrDefault();
        }
        async Task LoadPhotos()
        {
            var request = ++membershipGeneration;
            ClearPreview();
            photos.SelectedItems!.Clear();
            photos.ItemsSource = null;
            UpdateCounts();
            if (Selected() is not { } e) return;
            var pageOffset = offset;
            var list = await Task.Run(() => store.EventPhotos(e.Id, pageOffset), token);
            if (token.IsCancellationRequested || request != membershipGeneration || Selected()?.Id != e.Id) return; photos.ItemsSource = list; UpdateCounts(); next.IsEnabled = list.Count == 100; previous.IsEnabled = offset > 0;
        }
        events.SelectionChanged += async (_, _) =>
        {
            if (Selected() is { } e) { title.Text = e.Name; type.Text = e.Type; confirmed.IsChecked = e.Confirmed; parent.SelectedItem = (parent.ItemsSource as IEnumerable<ArchiveEvent>)?.FirstOrDefault(p => p.Id == e.Parent); status.Text = e.Confirmed ? "Name and type confirmed. Review photograph membership separately." : "Review the event name and type, then review its photographs."; }
            offset = 0; approveMerge.IsChecked = false; try { await LoadPhotos(); } catch (OperationCanceledException) { } catch (Microsoft.Data.Sqlite.SqliteException) { status.Text = "Refresh event photographs."; }
        };
        var find = new Button { Content = "Find events" }; find.Click += async (_, _) => await Safe(async () => { eventOffset = 0; await Refresh(); });
        var more = new Button { Content = "More events" }; more.Click += async (_, _) => await Safe(async () => { eventOffset += 200; await Refresh(); });
        var first = new Button { Content = "First events" }; first.Click += async (_, _) => await Safe(async () => { eventOffset = 0; await Refresh(); });
        create.Click += async (_, _) => await Safe(async () => { var e = new ArchiveEvent(Guid.NewGuid(), title.Text ?? "", type.Text ?? "", (parent.SelectedItem as ArchiveEvent)?.Id, confirmed.IsChecked == true); var saved = await Task.Run(() => store.SaveArchiveEvent(e), token); await Refresh(saved.Id); });
        save.Click += async (_, _) => await Safe(async () => { if (Selected() is not { } e) return; var changed = e with { Name = title.Text ?? "", Type = type.Text ?? "", Confirmed = confirmed.IsChecked == true, Parent = clearParent.IsChecked == true ? null : (parent.SelectedItem as ArchiveEvent)?.Id ?? e.Parent }; await Task.Run(() => store.SaveArchiveEvent(changed), token); clearParent.IsChecked = false; await Refresh(e.Id); });
        archive.Click += async (_, _) => await Safe(async () => { if (Selected() is not { } e) return; await Task.Run(() => store.SaveArchiveEvent(e with { Archived = !e.Archived }), token); await Refresh(e.Id); });
        merge.Click += async (_, _) => await Safe(async () => { if (Selected() is not { } e || mergeTarget.SelectedItem is not ArchiveEvent target || approveMerge.IsChecked != true) { status.Text = "Choose destination and confirm merge."; return; } await Task.Run(() => store.MergeEvents(e, target), token); approveMerge.IsChecked = false; await Refresh(target.Id); });
        split.Click += async (_,_) => await Safe(async()=>{if(Selected() is not {} e || mergeTarget.SelectedItem is not ArchiveEvent target || approveMerge.IsChecked != true){status.Text="Choose destination and confirm membership transfer.";return;} var choices=SelectedPhotos().Select(p=>new EventChoice(p.Photo.Id,p.Photo.Revision,p.Version)).ToArray();await Task.Run(()=>store.SplitEventMembers(e.Id,target.Id,choices),token);approveMerge.IsChecked=false;await LoadPhotos();status.Text="Selected event memberships transferred.";});
        async Task Review(EventDecision decision)
        {
            if (Selected() is not { } e) return; var choices = SelectedPhotos().Select(p => new EventChoice(p.Photo.Id, p.Photo.Revision, p.Version)).ToArray();
            if (choices.Length == 0) { status.Text = "Select photographs first."; return; }
            await Task.Run(() => store.ReviewEvent(e.Id, choices, decision), token);
            await LoadPhotos();
            status.Text = $"{choices.Length} {(choices.Length == 1 ? "membership" : "memberships")} {decision.ToString().ToLowerInvariant()}.";
        }
        accept.Click += async (_, _) => await Safe(() => Review(EventDecision.Confirmed)); reject.Click += async (_, _) => await Safe(() => Review(EventDecision.Rejected));
        add.Click += async (_, _) => await Safe(async () => { if (Selected() is not { } e || photograph is not { } h) return; await Task.Run(() => store.AssociatePhotosToEvent(e.Id, (selection ?? [h]).Select(p => (p.Id, p.Revision)).ToArray()), token); await LoadPhotos(); status.Text = "Selected photographs associated with event."; });
        previous.Click += async (_, _) => await Safe(async () => { offset = Math.Max(0, offset - 100); await LoadPhotos(); }); next.Click += async (_, _) => await Safe(async () => { offset += 100; await LoadPhotos(); });
        enrich.Click += async (_, _) => await Safe(async () => { if (SelectedPhotos().FirstOrDefault() is not { } p) return; var result=await Task.Run(()=>store.EnrichWithConfirmedPeople(p.Photo.Id,includePeople:false,includeEvents:true),token);status.Text=result.Text; });
        browse.Click += async (_, _) => { if (Selected() is { Confirmed: true } e) await PhotoExplorerWindow.OpenAsync(this, store, eventId: e.Id); else status.Text = "Confirm the event before browsing confirmed memberships."; };
        photos.SelectionChanged += async (_, _) =>
        {
            ClearPreview();
            UpdateCounts();
            if (Selected() is not { } selectedEvent || SelectedPhotos().FirstOrDefault() is not { } p) return;
            var request = generation;
            previewLoad = CancellationTokenSource.CreateLinkedTokenSource(token);
            var ct = previewLoad.Token;
            try
            {
                var h = p.Photo;
                var bytes = await thumbs.Read(new(h.Row, h.Id, h.SourceId, h.Name, h.Path, ""), ct);
                if (ct.IsCancellationRequested || request != generation || Selected()?.Id != selectedEvent.Id ||
                    SelectedPhotos().FirstOrDefault()?.Photo.Id != h.Id) return;
                using var stream = new MemoryStream(bytes);
                bitmap = new Bitmap(stream);
                preview.Source = bitmap;
                Avalonia.Automation.AutomationProperties.SetName(preview, $"Event preview: {h.Name}");
                preview.IsVisible = true;
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or UnauthorizedAccessException or InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException) { }
        };
        inspect.Click += async (_, _) => { if (SelectedPhotos().FirstOrDefault() is not { } p) return; var h = p.Photo; await new MetadataInspector(new(h.Id, h.Name, h.Path, h.Source, "", "", "", h.Availability.ToString(), h.Metadata, ""), store.ReadMetadata(h.Id), store.ReadDescription(h.Id), store.ReadOcr(h.Id), store.ReadGeography(h.Id), catalogue: store).ShowDialog(this); };
        discover.Click += async (_, _) => await Safe(async () =>
        {
            if (source.SelectedIndex < 0) { status.Text = "Choose a source explicitly."; return; }
            discovery?.Dispose(); discovery = CancellationTokenSource.CreateLinkedTokenSource(token); var ct = discovery.Token; var scope = new PeopleScope(sources[source.SelectedIndex].Id, folder.Text?.Trim() ?? "", recursive.IsChecked == true);
            discover.IsEnabled = false; cancel.IsEnabled = true; status.Text = "Discovering candidate events…";
            try { discoveryJob = await Task.Run(() => store.EnqueueEventDiscovery(scope), ct); status.Text = "Event discovery queued. Progress is available in Jobs."; }
            finally { discover.IsEnabled = true; cancel.IsEnabled = discoveryJob is not null; }
        });
        cancel.Click += (_, _) => { if(discoveryJob is { } id)store.Control(id,JobAction.Cancel); else discovery?.Cancel(); };
        pause.Click += (_,_) => { if(discoveryJob is { } id)store.Control(id,JobAction.Pause); };
        resume.Click += (_,_) => { if(discoveryJob is { } id)store.Control(id,JobAction.Resume); };
        var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += async (_,_) => { if(discoveryJob is not { } id || token.IsCancellationRequested)return; await Safe(async()=>{var job=await Task.Run(()=>store.Job(id),token);status.Text=ProcessingFeedback.Stage(job);if(job.State>=JobState.Completed){discoveryJob=null;cancel.IsEnabled=false;await Refresh();}}); };
        foreach (var button in new[] { discover, pause, resume, cancel, find, first, more, create, save, archive, previous, next, accept, reject, add, inspect, browse, enrich })
            button.Margin = new Thickness(0, 0, 5, 5);
        var discoveryPanel = new Expander { Header = "Discover event suggestions", IsExpanded = false, Content = new StackPanel { Spacing = 5,
            Children = { source, folder, recursive, new WrapPanel { Children = { discover, pause, resume, cancel } } } } };
        var mergePanel = new Expander { Header = "Merge or split events", IsExpanded = false, Content = new StackPanel { Spacing = 5, Children = { mergeTarget, approveMerge, merge, split } } };
        var left = new StackPanel { Spacing = 7, Children = { discoveryPanel, search, archived, new WrapPanel { Children = { find, first, more } }, events, new TextBlock { Text = "Event name" }, title, new TextBlock { Text = "Event type" }, type, new TextBlock { Text = "Parent event" }, parent, clearParent, confirmed, new WrapPanel { Children = { create, save, archive } }, mergePanel } };
        accept.Classes.Add("accent");
        var head = new StackPanel { Spacing = 6, Children = { new TextBlock { Text = "Event photographs", FontWeight = FontWeight.SemiBold },
            new WrapPanel { ItemSpacing = 8, Children = { all, clear, previous, next } }, counts } };
        var actions = new StackPanel { Spacing = 6, Children = {
            new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Children = { accept, reject, add, inspect, browse } },
            status, preview, new Expander { Header = "Advanced details", Content = new StackPanel { Children = {
                new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "Hover over a photograph to see the membership evidence." }, enrich } } } } };
        var right = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 8, Children = { head, photos,
            new ScrollViewer { MaxHeight = 230, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = actions } } };
        Grid.SetRow(photos, 1);
        Grid.SetRow(right.Children[2], 2);
        left.Margin = new Thickness(0, 0, 12, 0); right.Margin = new Thickness(0, 0, 12, 0);
        var root = new Grid { Margin = new Thickness(15), ColumnDefinitions = new ColumnDefinitions("2*,3*"), ColumnSpacing = 15, Children = { new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = left }, right } }; Grid.SetColumn(root.Children[1], 1); Content = root;
        Opened += async (_, _) => { timer.Start(); await Safe(() => Refresh(initial)); }; Closed += (_, _) => { timer.Stop(); lifetime.Cancel(); discovery?.Cancel(); ClearPreview(); thumbs.Clear(); };
    }
}
