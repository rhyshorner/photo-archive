using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Desktop;

internal sealed class PeopleWindow : Window
{
    private sealed record GroupCard(SuggestedGroup Group, string Label)
    {
        public override string ToString() => $"{Label} · {Group.Status} · {Group.Remaining} remaining";
    }
    private sealed record MemberCard(PeopleBrowseMember Member, Bitmap? Preview)
    {
        public override string ToString() => $"{Member.Source} / {Member.Path}";
    }
    public PeopleWindow(SqliteCatalogue store, bool awaitingReview = false)
    {
        Title = "Recurring people"; Width = 1120; Height = 790; MinWidth = 680; MinHeight = 480;
        var registered = store.Sources();
        var source = new ComboBox { ItemsSource = new[] { "Entire catalogue (explicit selection)" }.Concat(registered.Select(s => s.Name)).ToArray(), SelectedIndex = -1, PlaceholderText = "Choose discovery scope" };
        var folder = new TextBox { PlaceholderText = "Relative folder (empty = source root)" };
        var recursive = new CheckBox { Content = "Include subfolders", IsChecked = false };
        var discover = new Button { Content = "Discover recurring people (local AI)" };
        var rebuild = new CheckBox { Content = "Rebuild groups (force)", IsChecked = false };
        var refresh = new Button { Content = "Refresh people" };
        var status = new TextBlock { Text = "Choose a folder or explicitly select the entire catalogue. This uses existing compatible face comparisons. To analyse new photographs, choose Find suggested people in Process photographs.", TextWrapping = TextWrapping.Wrap };
        var processing = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var provenance = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var filterGroups = new ComboBox { ItemsSource = new[] { "Awaiting review", "Reviewed", "All" }, SelectedIndex = 0 };
        Avalonia.Automation.AutomationProperties.SetName(filterGroups, "Review filter");
        string ScopeLabel(PeopleScope scope) => scope.Source is null ? "Entire catalogue" :
            (registered.FirstOrDefault(s => s.Id == scope.Source)?.Name ?? "Unavailable folder") +
            (scope.Folder.Length == 0 ? "" : " / " + scope.Folder) + (scope.Recursive ? " · including subfolders" : "");
        var runs = new ComboBox { PlaceholderText = "Completed discovery runs" };
        runs.ItemTemplate = new FuncDataTemplate<PeopleRun>((run, _) => new TextBlock { Text = run is null ? "" : $"{ScopeLabel(run.Scope)} · {ProcessingFeedback.OperationTime(run.CreatedAt)} · {(run.Current ? "published" : "superseded")}", TextWrapping = TextWrapping.Wrap });
        var groups = new ListBox();
        groups.ItemTemplate = new FuncDataTemplate<GroupCard>((card, _) => new Border { Padding = new Thickness(8), Child = new TextBlock { Text = card is null ? "" : $"{card.Label}\n{card.Group.Faces} face instances · {card.Group.Photographs} photographs\n{card.Group.Status} · {card.Group.Remaining} remaining" , TextWrapping = TextWrapping.Wrap } });
        var representative = new Image { Height = 80, Stretch = Stretch.Uniform, IsVisible = false };
        var mode = new ComboBox { ItemsSource = new[] { "Selected candidate group", "Unassigned faces", "Ambiguous faces" }, SelectedIndex = awaitingReview ? 1 : 0 };
        var photographs = new CheckBox { Content = "Distinct photograph gallery (clear for face instances)", IsChecked = !awaitingReview };
        var members = new ListBox();
        members.ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Orientation = Orientation.Horizontal });
        members.ItemTemplate = new FuncDataTemplate<MemberCard>((card, _) => new StackPanel { Width = 180, Margin = new Thickness(5), Spacing = 4, Children = {
            new Image { Source = card?.Preview, Height = 100, Stretch = Stretch.Uniform },
            new TextBlock { Text = card is null ? "" : $"{card.Member.Name}\n{card.Member.Source} / {card.Member.Path}", TextWrapping = TextWrapping.Wrap } } });
        var review = new Button { Content = "Review / name selected candidate group or face" };
        var evidence = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var inspect = new Button { Content = "Inspect photo", IsEnabled = false };
        var nextGroups = new Button { Content = "Next groups" }; var priorGroups = new Button { Content = "Previous groups" };
        var nextMembers = new Button { Content = "Next photos" }; var priorMembers = new Button { Content = "Previous photos" };
        void Name(Control c, string name) => Avalonia.Automation.AutomationProperties.SetName(c, name);
        Name(source, "People discovery source"); Name(folder, "People relative folder"); Name(runs, "People runs"); Name(groups, "Candidate people"); Name(members, "People photographs"); Name(representative, "Candidate representative preview"); Name(mode, "People membership filter");
        Name(inspect, "Inspect people photograph"); Name(nextGroups, "Next candidate groups"); Name(priorGroups, "Previous candidate groups"); Name(nextMembers, "Next people photographs"); Name(priorMembers, "Previous people photographs");
        var lifetime = new CancellationTokenSource(); var token = lifetime.Token; CancellationTokenSource? load = null;
        var thumbnails = new MapThumbnails(store); var bitmaps = new List<Bitmap>(); Bitmap? representativeBitmap = null;
        int groupOffset = 0, memberOffset = 0, sequence = 0; long? job = null; bool closed = false;
        async Task Safe(Func<Task> action)
        {
            try { await action(); }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InventoryPolicyException or ArgumentException or Microsoft.Data.Sqlite.SqliteException or JsonException)
            { if (!closed) status.Text = "People view unavailable (" + e.GetType().Name + "). Refresh cached evidence or explicitly rebuild stale results. Existing results remain private."; }
        }
        async Task LoadMembers(long? selectedFace = null)
        {
            load?.Cancel(); load?.Dispose(); load = CancellationTokenSource.CreateLinkedTokenSource(token); var ct = load.Token; var request = ++sequence;
            members.ItemsSource = null; inspect.IsEnabled = false; evidence.Text = "";
            foreach (var b in bitmaps) b.Dispose(); bitmaps.Clear();
            if (runs.SelectedItem is not PeopleRun run) return;
            var selected = (groups.SelectedItem as GroupCard)?.Group;
            if (mode.SelectedIndex == 0 && selected is null) return;
            var filter = mode.SelectedIndex == 1 ? PeopleMembership.Unassigned : mode.SelectedIndex == 2 ? PeopleMembership.Ambiguous : (PeopleMembership?)null;
            var group = filter is null ? selected?.Id : null; var distinct = photographs.IsChecked == true;
            var page = await Task.Run(() => store.PeopleMembers(run.Id, group, filter, memberOffset, distinct), ct);
            if (ct.IsCancellationRequested || request != sequence) return;
            if (page.Count == 0 && memberOffset > 0)
            {
                memberOffset = Math.Max(0, memberOffset - 50);
                await LoadMembers();
                return;
            }
            var cards = new System.Collections.ObjectModel.ObservableCollection<MemberCard>(); members.ItemsSource = cards;
            foreach (var member in page)
            {
                ct.ThrowIfCancellationRequested(); Bitmap? bitmap = null;
                try
                {
                    byte[] bytes;
                    if (distinct)
                    {
                        var target = await Task.Run(() => store.FacePreviewTarget(member.Evidence.Photograph), ct);
                        bytes = await thumbnails.Read(new(0, member.Evidence.Photograph, target.Source, member.Name, target.Path, ""), ct);
                    }
                    else bytes = await Task.Run(() => MetadataInspector.CandidatePreview(store, new(member.Evidence.Face, member.Evidence.Photograph, member.Name, member.Path, member.Source, 0), ct), ct);
                    if (ct.IsCancellationRequested || request != sequence) return;
                    using var stream = new MemoryStream(bytes); bitmap = new Bitmap(stream); bitmaps.Add(bitmap);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InventoryPolicyException) { }
                cards.Add(new(member, bitmap));
                if (member.Evidence.Face == selectedFace && members.SelectedItem is null)
                    members.SelectedItem = cards[^1];
            }
            status.Text = page.Count == 0 ? "No remaining candidates in this view." :
                $"{page.Count} {(distinct ? "distinct photographs" : "face instances")} on this page. Groups are experimental suggestions requiring review.";
            review.IsEnabled = mode.SelectedIndex == 0 ? selected is not null : page.Count != 0;
            nextMembers.IsEnabled = page.Count == 50; priorMembers.IsEnabled = memberOffset > 0;
        }
        var groupsGeneration = 0;
        bool replacingGroups = false;
        async Task LoadGroups(string? selectedGroup = null, long? selectedFace = null)
        {
            if (runs.SelectedItem is not PeopleRun run) return;
            var request = ++groupsGeneration;
            var filter = (ReviewFilter)filterGroups.SelectedIndex;
            var page = await Task.Run(() => store.PeopleQueue(filter, groupOffset, token, run.Id, 50), token);
            if (closed || request != groupsGeneration || (runs.SelectedItem as PeopleRun)?.Id != run.Id) return;
            var restoring = selectedGroup is not null && page.Groups.Any(g => g.Id == selectedGroup);
            replacingGroups = true;
            var cards = page.Groups.Select((g, n) => new GroupCard(g, g.Remaining == 0 && g.AssignedName is not null ? g.AssignedName : $"Candidate person {groupOffset + n + 1}")).ToArray();
            groups.ItemsSource = cards;
            nextGroups.IsEnabled = groupOffset + cards.Length < page.Matching; priorGroups.IsEnabled = groupOffset > 0;
            groups.SelectedItem = cards.FirstOrDefault(c => c.Group.Id == selectedGroup) ?? cards.FirstOrDefault();
            replacingGroups = false;
            if (!restoring) memberOffset = 0;
            await LoadSelectedGroup(restoring ? selectedFace : null);
        }
        bool replacingRuns = false;
        async Task Refresh()
        {
            var current = (runs.SelectedItem as PeopleRun)?.Id;
            var group = (groups.SelectedItem as GroupCard)?.Group.Id;
            var selected = (members.SelectedItem as MemberCard)?.Member.Evidence.Face;
            var data = await Task.Run(store.PeopleRuns, token);
            if (closed) return;
            replacingRuns = true;
            runs.ItemsSource = data;
            runs.SelectedItem = data.FirstOrDefault(r => r.Id == current) ?? data.FirstOrDefault();
            replacingRuns = false;
            var sameRun = current.HasValue && (runs.SelectedItem as PeopleRun)?.Id == current;
            await LoadRun(sameRun ? group : null, sameRun ? selected : null);
        }
        async Task LoadRun(string? group = null, long? selectedFace = null)
        {
            if (runs.SelectedItem is not PeopleRun run) { groups.ItemsSource = null; await LoadMembers(); return; }
            var current = await Task.Run(() => store.PeopleRunCurrent(run, token), token); if (closed || runs.SelectedItem is not PeopleRun selectedRun || selectedRun.Id != run.Id) return;
            provenance.Text = $"Run {run.Id} · {(current ? "current" : "STALE / superseded — rebuild explicitly")} · {run.Scope.Label}\n{run.Profile}\n{run.Comparisons:N0} comparisons · {(run.Incremental ? "incremental" : "rebuilt")} · {PhotoArchive.Application.Inventory.ProcessingFeedback.OperationTime(run.CreatedAt)}\nSensitive local biometric suggestions; no confirmed identities. Missing/disconnected originals may have unavailable previews.";
            if (group is null) groupOffset = memberOffset = 0;
            await LoadGroups(group, selectedFace);
        }
        filterGroups.SelectionChanged += async (_, _) => await Safe(() => LoadRun());
        runs.SelectionChanged += async (_, _) => { if (!replacingRuns) await Safe(() => LoadRun()); };
        async Task LoadSelectedGroup(long? selectedFace = null)
        {
            representative.Source = null; representative.IsVisible = false; representativeBitmap?.Dispose(); representativeBitmap = null;
            await LoadMembers(selectedFace);
            if (runs.SelectedItem is not PeopleRun run || groups.SelectedItem is not GroupCard card ||
                members.ItemsSource is not System.Collections.ObjectModel.ObservableCollection<MemberCard> { Count: > 0 }) return;
            var selected = card.Group.Id; var ct = load?.Token ?? token;
            var member = await Task.Run(() => store.PeopleRepresentative(run.Id, selected), ct); if (member is null) return;
            try
            {
                var bytes = await Task.Run(() => MetadataInspector.CandidatePreview(store, new(member.Evidence.Face, member.Evidence.Photograph, member.Name, member.Path, member.Source, 0), ct), ct);
                if (closed || ct.IsCancellationRequested || (groups.SelectedItem as GroupCard)?.Group.Id != selected) return;
                using var stream = new MemoryStream(bytes); representativeBitmap = new Bitmap(stream); representative.Source = representativeBitmap; representative.IsVisible = true;
                Avalonia.Automation.AutomationProperties.SetHelpText(representative, "Temporary representative preview loaded");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InventoryPolicyException) { }
        }
        groups.SelectionChanged += async (_, _) => { if (!replacingGroups) { memberOffset = 0; await Safe(() => LoadSelectedGroup()); } };
        mode.SelectionChanged += async (_, _) => await Safe(async () => { memberOffset = 0; await LoadMembers(); });
        photographs.IsCheckedChanged += async (_, _) => await Safe(async () => { memberOffset = 0; await LoadMembers(); });
        refresh.Click += async (_, _) => await Safe(Refresh);
        nextGroups.Click += async (_, _) => await Safe(async () => { groupOffset += 50; await LoadGroups(); });
        priorGroups.Click += async (_, _) => await Safe(async () => { groupOffset = Math.Max(0, groupOffset - 50); await LoadGroups(); });
        nextMembers.Click += async (_, _) => await Safe(async () => { memberOffset += 50; await LoadMembers(); });
        priorMembers.Click += async (_, _) => await Safe(async () => { memberOffset = Math.Max(0, memberOffset - 50); await LoadMembers(); });
        members.SelectionChanged += (_, _) =>
        {
            inspect.IsEnabled = members.SelectedItem is MemberCard;
            evidence.Text = members.SelectedItem is MemberCard card ? JsonSerializer.Serialize(card.Member.Evidence, new JsonSerializerOptions { WriteIndented = true }) : "";
        };
        inspect.Click += async (_, _) => await Safe(async () =>
        {
            if (members.SelectedItem is not MemberCard card) return; var member = card.Member; var id = member.Evidence.Photograph;
            var metadata = await Task.Run(() => store.ReadMetadata(id), token);
            var row = new InventoryRow(id, member.Name, member.Path, member.Source, "", "", "", "", metadata?.Status ?? Application.Metadata.MetadataStatus.Pending, "Candidate person; unconfirmed");
            await new MetadataInspector(row, metadata, store.ReadDescription(id), store.ReadOcr(id), store.ReadGeography(id), catalogue: store).ShowDialog(this);
        });
        review.Click += async (_, _) => await Safe(async () =>
        {
            var selected = (members.SelectedItem as MemberCard)?.Member.Evidence.Face;
            if (mode.SelectedIndex == 0 && runs.SelectedItem is PeopleRun run && groups.SelectedItem is GroupCard card)
            {
                var original = Content;
                void OpenGroup(SuggestedGroup current)
                {
                    Content = new IdentityReview(store, current, null, async advance =>
                    {
                        if (advance)
                        {
                            var queue = await Task.Run(() => store.PeopleQueue(ReviewFilter.AwaitingReview, 0, token, run.Id, 2), token);
                            if (closed) return;
                            if (queue.Groups.FirstOrDefault(g => g.Id != current.Id) is { } next)
                            {
                                OpenGroup(next);
                                return;
                            }
                        }
                        Content = original;
                        await LoadGroups(current.Id, current.Id == card.Group.Id ? selected : null);
                    });
                }
                OpenGroup(card.Group);
                return;
            }
            else if (members.SelectedItem is MemberCard member)
                await new NamedPeopleWindow(store, member.Member.Evidence.Photograph, member.Member.Evidence.Face).ShowDialog(this);
            if (mode.SelectedIndex == 0) await LoadSelectedGroup(selected); else await LoadMembers(selected);
        });
        discover.Click += async (_, _) => await Safe(async () =>
        {
            if (source.SelectedIndex < 0) { status.Text = "Choose the discovery scope explicitly."; return; }
            var scope = source.SelectedIndex == 0 ? new PeopleScope(null) : new(registered[source.SelectedIndex - 1].Id, folder.Text?.Trim() ?? "", recursive.IsChecked == true);
            var force = rebuild.IsChecked == true; job = await Task.Run(() => store.EnqueuePeople(scope, force), token);
            status.Text = $"Discovery queued for {ScopeLabel(scope)}. Large scopes can take minutes; progress and controls remain available in Jobs. Refresh people after completion.";
        });
        source.SelectionChanged += (_, _) => { folder.IsEnabled = recursive.IsEnabled = source.SelectedIndex > 0; };
        var controls = new WrapPanel { Children = { discover, refresh } };
        foreach (var action in new[] { JobAction.Pause, JobAction.Resume, JobAction.Cancel })
        {
            var button = new Button { Content = action + " people discovery" };
            button.Click += async (_, _) => await Safe(async () => { if (job is { } id) await Task.Run(() => store.Control(id, action), token); }); controls.Children.Add(button);
        }
        foreach (var button in controls.Children.OfType<Button>().Concat(new[] { priorGroups, nextGroups, priorMembers, nextMembers, inspect, review }))
            button.Margin = new Thickness(0, 0, 6, 5);
        var discoverPanel = new Expander { Header = "Discover candidate groups", IsExpanded = false, Content = new StackPanel { Spacing = 6,
            Children = { source, folder, new WrapPanel { Children = { recursive, rebuild } }, controls, processing } } };
        var runPanel = new StackPanel { Spacing = 5, Children = { runs, filterGroups, discoverPanel } };
        var left = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 6, Children = {
            new TextBlock { Text = "Candidate people", FontWeight = FontWeight.SemiBold }, groups,
            new StackPanel { Children = { representative, new WrapPanel { Children = { priorGroups, nextGroups } } } } } };
        Grid.SetRow(groups, 1); Grid.SetRow(left.Children[2], 2);
        var right = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 6, Children = {
            new StackPanel { Spacing = 4, Children = { mode, photographs } }, members,
            new StackPanel { Spacing = 4, Children = { review, new WrapPanel { Children = { priorMembers, nextMembers, inspect } } } } } };
        Grid.SetRow(members, 1); Grid.SetRow(right.Children[2], 2);
        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,3*"), ColumnSpacing = 14, Children = { left, right } };
        Grid.SetColumn(right, 1);
        var footer = new StackPanel { Spacing = 4, Children = { status, new Expander { Header = "Discovery and candidate evidence", IsExpanded = false,
            Content = new ScrollViewer { MaxHeight = 130, Content = new StackPanel { Spacing = 6, Children = { provenance, evidence } } } } } };
        var root = new Grid { Margin = new Thickness(12), RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 6, Children = { runPanel, layout, footer } };
        Grid.SetRow(layout, 1); Grid.SetRow(footer, 2); Content = SetupHelp.WithBack(this, root);
        var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += async (_, _) => await Safe(async () =>
        {
            var jobs = await Task.Run(() => store.Jobs().Where(j => j.Kind == JobKind.RecurringPeople).Take(3).ToArray(), token);
            if (!closed) processing.Text = string.Join("\n", jobs.Select(job => ProcessingFeedback.Outcome(job) + " · " + ProcessingFeedback.Results(job)));
        });
        Opened += async (_, _) => { timer.Start(); await Safe(Refresh); };
        Closed += (_, _) => { closed = true; timer.Stop(); lifetime.Cancel(); load?.Cancel(); foreach (var b in bitmaps) b.Dispose(); representativeBitmap?.Dispose(); thumbnails.Clear(); };
    }
}
