using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Desktop;

internal sealed class IdentityReview : UserControl
{
    private readonly SqliteCatalogue store;
    private readonly SuggestedGroup? group;
    private readonly NamedPerson? known;
    private readonly Func<bool, Task> leave;
    private readonly CancellationTokenSource lifetime = new();
    private readonly MapThumbnails thumbs;
    private readonly WrapPanel cards = new() { ItemSpacing = 8, LineSpacing = 8 };
    private readonly FaceOverlay overlay = new();
    private readonly TextBlock status = Label("");
    private readonly TextBlock summary = Label("");
    private readonly TextBlock evidence = Label("");
    private readonly TextBlock context = Label("");
    private readonly TextBox search = new() { PlaceholderText = "Name or alias" };
    private readonly ComboBox people = new() { PlaceholderText = "Existing person" };
    private readonly TextBox newName = new() { PlaceholderText = "New name", MaxLength = 200 };
    private readonly CheckBox correct = new() { Content = "Explicitly replace existing decisions" };
    private readonly Button confirm = new() { Content = "Confirm and review next" };
    private readonly Button reject = new() { Content = "Reject selected faces" };
    private readonly Button remove = new() { Content = "Remove associations" };
    private readonly Button all = new() { Content = "Select all faces" };
    private readonly Button clear = new() { Content = "Clear selection" };
    private readonly List<(ReviewCandidate Candidate, CheckBox Choice)> rows = [];
    private readonly List<Bitmap> images = [];
    private IReadOnlyList<PotentialMatch> matches = [];
    private int preview;
    private bool saving;

    private static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
    private static Button Action(string label, Func<Task> execute)
    {
        var button = new Button { Content = label };
        button.Click += async (_, _) => await execute();
        return button;
    }

    public IdentityReview(SqliteCatalogue store, SuggestedGroup? group, NamedPerson? known, Func<bool, Task> leave)
    {
        this.store = store;
        this.group = group;
        this.known = known;
        this.leave = leave;
        thumbs = new(store);
        var back = Action("Back to people", () => leave(false));
        var skip = Action("Skip for now", () => leave(true));
        AutomationProperties.SetHelpText(skip, "Continue without recording any decision.");
        var show = new Button { Content = "Show full photograph", IsEnabled = false };
        var grid = new ScrollViewer { Content = cards, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var photo = new Grid { IsVisible = false, Children = { overlay } };
        var body = new Grid { Children = { grid, photo } };
        show.Click += (_, _) =>
        {
            photo.IsVisible = !photo.IsVisible;
            grid.IsVisible = !photo.IsVisible;
            show.Content = photo.IsVisible ? "Show face thumbnails" : "Show full photograph";
        };
        var header = new StackPanel { Spacing = 6, Children = {
            new WrapPanel { ItemSpacing = 8, LineSpacing = 4, Children = { back, all, clear, show } },
            Label(known is null ? "Review suggested faces" : $"Possible matches for {known.Name} · review each face"),
            context, status } };
        var find = Action("Find people", () => Guard(Find));
        var selector = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*,*"), ColumnSpacing = 6,
            Children = { search, find, people, newName }, IsVisible = known is null };
        Grid.SetColumn(find, 1);
        Grid.SetColumn(people, 2);
        Grid.SetColumn(newName, 3);
        AutomationProperties.SetName(search, "Search existing people");
        AutomationProperties.SetName(people, "Existing person");
        AutomationProperties.SetName(newName, "Create a new person");
        AutomationProperties.SetName(cards, "Faces to review");
        var actions = new WrapPanel { ItemSpacing = 8, LineSpacing = 4, Children = { confirm, reject, skip } };
        var advanced = new Expander { Header = "Review history and evidence", Content = new ScrollViewer { MaxHeight = 130,
            Content = new StackPanel { Children = { correct, remove, evidence } } } };
        var footer = new StackPanel { Spacing = 5, Children = { selector, summary, actions, advanced } };
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 8,
            Children = { header, body, footer } };
        Grid.SetRow(body, 1);
        Grid.SetRow(footer, 2);
        Content = root;
        confirm.Classes.Add("accent");
        summary.FontWeight = FontWeight.SemiBold;
        correct.IsVisible = remove.IsVisible = known is null;
        all.Click += (_, _) => { foreach (var row in rows) if (row.Choice.IsEnabled) row.Choice.IsChecked = true; };
        clear.Click += (_, _) => { foreach (var row in rows) row.Choice.IsChecked = false; };
        correct.IsCheckedChanged += (_, _) => Update();
        people.SelectionChanged += (_, _) => { if (people.SelectedItem is not null) newName.Text = ""; Update(); };
        newName.TextChanged += (_, _) => { if (!string.IsNullOrWhiteSpace(newName.Text)) people.SelectedItem = null; Update(); };
        search.KeyDown += async (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) await Guard(Find); };
        confirm.Click += async (_, _) => await Commit(false, false);
        reject.Click += async (_, _) => await Commit(true, false);
        remove.Click += async (_, _) => await Commit(false, true);
        AttachedToVisualTree += async (_, _) =>
        {
            await Guard(async () =>
            {
                var token = lifetime.Token;
                var items = await Task.Run(() =>
                {
                    if (group is not null) return store.ReviewCandidates(group.Run, group.Id);
                    matches = store.FindMore(known!.Id, token);
                    return matches.Select(m => new ReviewCandidate(m.Face, false, null)).ToArray();
                }, token);
                if (token.IsCancellationRequested) return;
                foreach (var item in items) Add(item);
                show.IsEnabled = rows.Count > 0;
                status.Text = rows.Count == 0 ? "No eligible faces in this view." :
                    known is null ? "Select only faces you recognise." : "Ranked by similarity to confirmed faces. A match is a suggestion.";
                if (group is not null)
                {
                    await Find();
                    var suggested = await Task.Run(() => store.SuggestedIdentity(group.Run, group.Id, token), token);
                    if (!token.IsCancellationRequested && suggested is not null)
                        status.Text = $"Possible identity · {suggested.Name}. Select the name and confirm only recognised faces.";
                }
                Update();
                if (rows.Count > 0) await Show(rows[0].Candidate.Face);
            });
        };
        DetachedFromVisualTree += (_, _) =>
        {
            lifetime.Cancel();
            overlay.Photograph?.Dispose();
            foreach (var bitmap in images) bitmap.Dispose();
            thumbs.Clear();
        };
        Update();
    }

    private async Task Guard(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InventoryPolicyException or ArgumentException or Microsoft.Data.Sqlite.SqliteException)
        { status.Text = e is InventoryPolicyException ? e.Message : "Could not load the review. Check availability and try again."; }
    }

    private async Task Find()
    {
        var text = search.Text ?? "";
        var data = await Task.Run(() => store.NamedPeople(text), lifetime.Token);
        if (!lifetime.IsCancellationRequested && text == (search.Text ?? "")) people.ItemsSource = data;
    }

    private void Add(ReviewCandidate item)
    {
        var face = item.Face;
        var state = item.Excluded || face.Rejected ? "Rejected" : item.AssignedName ?? "Awaiting review";
        var choice = new CheckBox { Content = state };
        var image = new Image { Height = 128, Stretch = Stretch.Uniform };
        var tile = new StackPanel { Width = 164, Spacing = 4, Children = { image, choice } };
        var frame = new Border { Padding = new Thickness(6), BorderThickness = new Thickness(2), Child = tile, CornerRadius = new CornerRadius(6) };
        AutomationProperties.SetName(choice, $"Select face {rows.Count + 1} · {face.Name} · {state}");
        rows.Add((item, choice));
        cards.Children.Add(frame);
        choice.IsCheckedChanged += async (_, _) =>
        {
            frame.BorderBrush = choice.IsChecked == true ? Brushes.DodgerBlue : Brushes.Transparent;
            choice.Content = choice.IsChecked == true ? "Selected · " + state : state;
            Update();
            if (choice.IsChecked == true) await Show(face);
        };
        image.Tapped += async (_, _) => await Show(face);
        _ = Guard(async () =>
        {
            var bytes = await thumbs.ReadFace(face.Face, lifetime.Token);
            if (lifetime.IsCancellationRequested) return;
            using var stream = new MemoryStream(bytes);
            var bitmap = new Bitmap(stream);
            images.Add(bitmap);
            image.Source = bitmap;
        });
    }

    private async Task Show(IdentityFace face)
    {
        var version = ++preview;
        context.Text = $"{face.Source} / {face.Path}";
        var match = matches.FirstOrDefault(m => m.Face.Face == face.Face);
        if (match is not null) context.Text += $" · similarity {match.Score:F2}";
        evidence.Text = $"Run {group?.Run} · group {group?.Id} · face {face.Face} · detection {face.Detection}\n" +
            $"Source {face.SourceId} · occurrence {face.Photograph} · revision {face.Revision} · review {face.DecisionVersion}";
        if (match is not null) evidence.Text += $"\nReference {match.Reference} · vectors {match.ReferenceVector}, {match.Vector}";
        overlay.Photograph?.Dispose();
        overlay.Photograph = null;
        overlay.InvalidateVisual();
        await Guard(async () =>
        {
            var history = await Task.Run(() => store.ReviewHistory(face.Face), lifetime.Token);
            if (version != preview || lifetime.IsCancellationRequested) return;
            if (history.Length > 0) evidence.Text += "\n" + history;
            var bytes = await thumbs.Read(new(0, face.Photograph, face.SourceId, face.Name, face.Path, ""), lifetime.Token, 1024, face.Revision);
            var box = await Task.Run(() => store.CurrentDetection(face.Face), lifetime.Token);
            if (version != preview || lifetime.IsCancellationRequested || box is null) return;
            using var stream = new MemoryStream(bytes);
            overlay.Photograph = new Bitmap(stream);
            overlay.Faces = [box];
            overlay.Selected = box.Id;
            overlay.InvalidateVisual();
        });
    }

    private void Update()
    {
        foreach (var (item, choice) in rows)
        {
            choice.IsEnabled = item.Face.Current && (correct.IsChecked == true || !item.Excluded && !item.Face.Rejected && item.Face.Person is null);
            if (!choice.IsEnabled) choice.IsChecked = false;
        }
        var count = rows.Count(r => r.Choice.IsChecked == true);
        var target = known?.Name ?? (people.SelectedItem as NamedPerson)?.Name ?? newName.Text?.Trim();
        summary.Text = $"{count} selected · {(string.IsNullOrEmpty(target) ? "Choose or enter a name" : target)}";
        if (group is not null)
            summary.Text += $" · {group.Confirmed} confirmed · {group.Rejected} rejected · {group.Remaining} remaining";
        confirm.IsEnabled = count > 0 && !string.IsNullOrEmpty(target);
        reject.IsEnabled = clear.IsEnabled = count > 0;
        remove.IsEnabled = count > 0 && correct.IsChecked == true;
        all.IsEnabled = rows.Any(r => r.Choice.IsEnabled);
    }

    private async Task Commit(bool rejected, bool removed)
    {
        if (saving) return;
        saving = true;
        IsEnabled = false;
        try
        {
            await Guard(async () =>
            {
                var choices = rows.Where(r => r.Choice.IsChecked == true)
                    .Select(r => new IdentityChoice(r.Candidate.Face.Face, r.Candidate.Face.DecisionVersion)).ToArray();
                var person = rejected || removed ? null : known ?? people.SelectedItem as NamedPerson ??
                    new NamedPerson(Guid.NewGuid(), newName.Text ?? "", []);
                var replace = correct.IsChecked == true;
                var selected = known is null || rejected ? null : matches.Where(m => choices.Any(c => c.Face == m.Face.Face)).ToArray();
                await Task.Run(() => store.ReviewSelection(choices, person, rejected, replace, group?.Run, group?.Id, selected), lifetime.Token);
                if (!lifetime.IsCancellationRequested) await leave(!rejected && !removed && group is not null);
            });
        }
        finally { saving = false; IsEnabled = true; }
    }
}
