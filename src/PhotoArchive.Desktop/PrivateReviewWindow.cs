using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Management;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Desktop;

internal sealed class PrivateReviewWindow : Window
{
    private sealed record ObservedValue(string Field, string Value, string Source)
    {
        public override string ToString() => $"{Field} · {(Value.Length > 100 ? Value[..100] + "…" : Value)} ({Source})";
    }

    private readonly CancellationTokenSource lifetime = new();
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox title = Field("Reviewed title");
    private readonly TextBox description = Field("Reviewed description", 92);
    private readonly TextBox keywords = Field("Reviewed keywords, separated by commas");
    private readonly TextBox headline = Field("Reviewed headline");
    private readonly TextBox rights = Field("Reviewed rights statement");
    private readonly TextBox creators = Field("Reviewed creators, one per line", 68);
    private readonly TextBox credit = Field("Reviewed credit");
    private readonly CheckBox overwrite = new() { IsVisible = false, Content = "Explicitly replace previous human review" };
    private readonly Image photo = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock photoStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock conflicts = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel form = new() { Spacing = 8, IsEnabled = false };
    private readonly StackPanel actions = new() { Spacing = 6, IsEnabled = false };
    private readonly Button save = new() { Content = "Save private changes", Classes = { "accent" } };
    private readonly ComboBox alternatives = new() { PlaceholderText = "Choose an observed value", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox evidence = Field("Current observed metadata values", 130);
    private readonly TextBox history = Field("Private review history", 125);
    private readonly Button older = new() { Content = "Older reviews" };
    private readonly Button newer = new() { Content = "Newer reviews" };
    private readonly TextBlock reviewStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button useAi = new() { Content = "Use AI description" };
    private readonly Button useDerived = new() { Content = "Use context-enriched description" };
    private readonly Button useTitle = new() { Content = "Use AI title" };
    private readonly Button useKeywords = new() { Content = "Use AI keywords" };
    private readonly Button reject = new() { Content = "Reject displayed suggestion", IsEnabled = false };
    private readonly TextBlock suggestionState = new() { Text = "Loading AI suggestion…", TextWrapping = TextWrapping.Wrap };
    private DescriptionSuggestion? displayed;
    private readonly TextBox suggestions = Field("Description suggestions", 70);
    private int page;
    private bool dirty;
    private bool saving;
    private bool discarding;
    private bool confirming;
    private string provenance = "manual text review";
    private ReviewedDescription? reviewed;
    private readonly SqliteCatalogue store;
    private readonly PhotoHit hit;

    private static TextBox Field(string name, double height = 0)
    {
        var box = new TextBox { AcceptsReturn = height > 0, TextWrapping = TextWrapping.Wrap };
        if (height > 0) box.Height = height;
        AutomationProperties.SetName(box, name);
        return box;
    }

    private static StackPanel Labelled(string name, Control control) =>
        new() { Spacing = 3, Children = { new TextBlock { Text = name, FontWeight = FontWeight.SemiBold }, control } };

    private static Expander Expand(string name, params Control[] controls)
    {
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.AddRange(controls);
        var expander = new Expander { Header = name, HorizontalAlignment = HorizontalAlignment.Stretch, Content = stack };
        expander.Expanded += (_, _) => Dispatcher.UIThread.Post(() => controls[0].BringIntoView(), DispatcherPriority.Loaded);
        return expander;
    }

    public PrivateReviewWindow(SqliteCatalogue store, PhotoHit hit, IReadOnlyList<PhotoHit>? selection = null)
    {
        this.store = store;
        this.hit = hit;
        Title = "Edit photograph details";
        Width = 1060;
        Height = 700;
        this[!BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("LibraryBackground");
        MinWidth = 720;
        MinHeight = 490;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var name = new TextBlock { Text = hit.Name, Classes = { "section" }, TextTrimming = TextTrimming.CharacterEllipsis };
        var scope = selection is { Count: > 1 } ? $"Editing the first of {selection.Count} selected photographs. Only shared attribution can apply to the group. Changes stay private." : "Changes stay in your local catalogue. The photograph and its metadata file stay unchanged.";
        var heading = new StackPanel { Spacing = 4, Children = { name, new TextBlock { Text = scope, TextWrapping = TextWrapping.Wrap } } };
        var image = new Grid { RowDefinitions = new RowDefinitions("*,Auto,Auto,Auto"), RowSpacing = 8, Children = { photo, photoStatus, reviewStatus, conflicts } };
        Grid.SetRow(photoStatus, 1);
        Grid.SetRow(reviewStatus, 2);
        Grid.SetRow(conflicts, 3);
        var useAlternative = new Button { Content = "Use selected observed value" };
        var useObserved = new Button { Content = "Load unambiguous observed values" };
        var bulkRights = new Button { Content = $"Review shared attribution for {selection?.Count ?? 0} photos", IsVisible = selection is { Count: > 1 } };
        var attribution = Expand("Attribution and rights", Labelled("Rights statement", rights),
            Labelled("Creators in order, one per line", creators), Labelled("Credit", credit), bulkRights);
        var suggestionsPanel = Expand("AI and context suggestions", suggestionState, suggestions,
            new TextBlock { Text = "Use copies the named field into your draft. Review it before saving.", TextWrapping = TextWrapping.Wrap },
            useAi, useDerived, useTitle, useKeywords, reject);
        var advanced = Expand("Observed metadata, conflicts and history", evidence, alternatives, useAlternative,
            useObserved, Labelled("Private review history", history), new WrapPanel { Children = { newer, older } });
        evidence.IsReadOnly = suggestions.IsReadOnly = history.IsReadOnly = true;
        AutomationProperties.SetName(alternatives, "Observed metadata alternatives");
        alternatives.SelectionChanged += (_, _) => useAlternative.IsEnabled = alternatives.SelectedItem is not null;
        useAlternative.IsEnabled = false;
        form.Children.AddRange([Labelled("Title", title), Labelled("Description", description),
            Labelled("Keywords, separated by commas", keywords), Labelled("Headline", headline),
            attribution, suggestionsPanel, advanced]);
        form.Margin = new Thickness(0, 0, 10, 0);
        var scroll = new ScrollViewer { Content = form, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var done = new Button { Content = "Close" };
        done.Click += (_, _) => Close();
        actions.Children.AddRange([overwrite, new WrapPanel { ItemSpacing = 8, Children = { save, done } }]);
        var editor = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = 10, Children = { scroll, actions } };
        Grid.SetRow(actions, 1);
        var layout = new Grid { Margin = new Thickness(18), RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            ColumnDefinitions = new ColumnDefinitions("5*,4*"), ColumnSpacing = 18, RowSpacing = 12,
            Children = { heading, image, editor, status } };
        var top = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10 };
        layout.Children.Remove(heading);
        top.Children.Add(SetupHelp.Back(this));
        top.Children.Add(heading);
        layout.Children.Add(top);
        Grid.SetColumnSpan(top, 2);
        Grid.SetRow(image, 1);
        Grid.SetRow(editor, 1);
        Grid.SetColumn(editor, 1);
        Grid.SetRow(status, 2);
        Grid.SetColumnSpan(status, 2);
        Content = layout;
        foreach (var field in new[] { title, description, headline, keywords, creators, credit, rights })
            field.TextChanging += (_, _) => { if (form.IsEnabled) dirty = true; };
        useAlternative.Click += (_, _) => { if (alternatives.SelectedItem is ObservedValue value) ApplyObserved(value); };
        useObserved.Click += (_, _) => LoadUnambiguous();
        save.Click += async (_, _) => await SaveAsync(false);
        reject.Click += async (_, _) => await SaveAsync(true);
        if (selection is { Count: > 1 }) bulkRights.Click += async (_, _) => await RunSaveAsync(token => ConfirmSharedAsync(selection, token));
        older.Click += async (_, _) => await ReadHistoryAsync(page + 25);
        newer.Click += async (_, _) => await ReadHistoryAsync(page - 25);
        Opened += async (_, _) => await Task.WhenAll(LoadAsync(), PreviewAsync());
        Closing += (_, e) =>
        {
            if (saving) { e.Cancel = true; return; }
            if (!dirty || discarding) return;
            e.Cancel = true;
            if (!confirming) _ = ConfirmDiscardAsync();
        };
        Closed += (_, _) =>
        {
            lifetime.Cancel();
            (photo.Source as Bitmap)?.Dispose();
            photo.Source = null;
            lifetime.Dispose();
        };
    }

    private async Task ConfirmDiscardAsync()
    {
        confirming = true;
        var dialog = new Window { Title = "Unsaved private changes", Width = 430, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false };
        var stay = new Button { Content = "Keep editing", IsDefault = true, IsCancel = true };
        var discard = new Button { Content = "Discard changes" };
        stay.Click += (_, _) => dialog.Close(false);
        discard.Click += (_, _) => dialog.Close(true);
        dialog.Content = new StackPanel { Margin = new Thickness(18), Spacing = 16, Children = {
            new TextBlock { Text = $"Discard unsaved changes to {hit.Name}?", TextWrapping = TextWrapping.Wrap },
            new WrapPanel { ItemSpacing = 8, Children = { stay, discard } } } };
        discarding = await dialog.ShowDialog<bool>(this);
        confirming = false;
        if (discarding) Close();
    }

    private static bool ReadError(Exception e) => e is InventoryPolicyException or IOException or UnauthorizedAccessException
        or Microsoft.Data.Sqlite.SqliteException or ArgumentException;

    private async Task PreviewAsync()
    {
        var token = lifetime.Token;
        try
        {
            var bytes = await new MapThumbnails(store).Read(new(hit.Row, hit.Id, hit.SourceId, hit.Name, hit.Path, ""), token, 1024);
            if (token.IsCancellationRequested) return;
            using var stream = new MemoryStream(bytes);
            photo.Source = new Bitmap(stream);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (ReadError(e)) { if (!token.IsCancellationRequested) photoStatus.Text = "Preview unavailable"; }
    }

    private async Task LoadAsync()
    {
        var token = lifetime.Token;
        status.Text = "Loading private review…";
        try
        {
            var data = await Task.Run(() => (Review: store.ReadReviewedDescription(hit.Id), Record: store.ReadMetadata(hit.Id),
                Ai: store.ReadDescription(hit.Id), Derived: store.ReadIdentityDescription(hit.Id)), token);
            token.ThrowIfCancellationRequested();
            if (data.Review is { } value) LoadReview(value);
            else reviewStatus.Text = "No saved private review";
            Observe(data.Record);
            var ai = data.Ai?.Reviewable(hit.Revision);
            displayed = ai is null ? null : data.Ai;
            suggestionState.Text = data.Ai switch
            {
                null => "Unprocessed · No AI suggestion to reject.",
                { Current: false } => "Stale AI suggestion · Process this photograph again.",
                var result when result.Revision != hit.Revision => "Stale photograph · Reopen the photograph.",
                _ => "AI suggestion unavailable · No valid text to reject."
            };
            UpdateRejection();
            var derived = data.Derived is { Current: true } current ? current.Description.Text : null;
            var text = ai?.DetailedDescription ?? ai?.ShortDescription;
            var terms = string.Join(", ", ai?.Keywords ?? []);
            suggestions.Text = (ai is null ? "" : $"AI title · {ai.Title}\nDescription · {text}\nKeywords · {terms}\n\n") +
                $"Context-enriched suggestion\n{derived ?? "No current suggestion"}";
            useAi.IsEnabled = !string.IsNullOrWhiteSpace(text);
            useTitle.IsEnabled = !string.IsNullOrWhiteSpace(ai?.Title);
            useKeywords.IsEnabled = terms.Length != 0;
            useDerived.IsEnabled = !string.IsNullOrWhiteSpace(derived);
            useAi.Click += (_, _) => ApplySuggestion(description, text, "AI description");
            useTitle.Click += (_, _) => ApplySuggestion(title, ai?.Title, "AI title");
            useKeywords.Click += (_, _) => ApplySuggestion(keywords, terms, "AI keywords");
            useDerived.Click += (_, _) => ApplySuggestion(description, derived, "context-enriched description");
            await ReadHistoryAsync(0);
            token.ThrowIfCancellationRequested();
            form.IsEnabled = actions.IsEnabled = true;
            status.Text = "Save private changes to keep this review in the catalogue.";
            title.Focus();
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (ReadError(e)) { if (!token.IsCancellationRequested) suggestionState.Text = status.Text = "Review unavailable. Close and try again."; }
    }

    private void UpdateRejection()
    {
        if (displayed is null) return;
        var rejected = reviewed is { Rejected: true } && reviewed.Provenance == displayed.RejectionProvenance;
        reject.IsEnabled = !rejected;
        suggestionState.Text = rejected ? $"AI suggestion #{displayed.Id} rejected privately." :
            $"AI suggestion #{displayed.Id} available. Reject saves a private decision about this AI text only. It replaces any previous review. Context suggestions are separate.";
    }

    private void ApplySuggestion(TextBox target, string? text, string name)
    {
        target.Text = text;
        provenance = $"human review of {name}";
        status.Text = $"Loaded {name} into the draft. Check the text before you save.";
    }

    private void LoadReview(ReviewedDescription value)
    {
        title.Text = value.Title;
        description.Text = value.Description;
        keywords.Text = string.Join(", ", value.Keywords);
        rights.Text = value.Rights;
        headline.Text = value.Headline;
        creators.Text = string.Join("\n", value.Creators ?? []);
        credit.Text = value.Credit;
        reviewed = value;
        provenance = value.Rejected ? "manual correction of rejected review" : value.Provenance;
        overwrite.IsChecked = false;
        overwrite.IsVisible = true;
        reviewStatus.Text = $"{(value.Revision != hit.Revision ? "Historical review" : value.Rejected ? "Rejected" : "Confirmed private review")} · {PhotoArchive.Application.Inventory.ProcessingFeedback.OperationTime(value.ReviewedAt)}\n{value.Provenance}";
        dirty = false;
        if (value.Rejected) reviewStatus.Text += "\nTo correct this, edit the fields, explicitly replace the previous review and save. Earlier decisions remain in history.";
        UpdateRejection();
    }

    private async Task ReadHistoryAsync(int offset)
    {
        var token = lifetime.Token;
        try
        {
            var reviews = await Task.Run(() => store.ReviewHistory(hit.Id, offset), token);
            if (token.IsCancellationRequested || offset > 0 && reviews.Count == 0) return;
            page = offset;
            history.Text = string.Join("\n\n", reviews.Select(r =>
                $"#{r.Version} · {PhotoArchive.Application.Inventory.ProcessingFeedback.OperationTime(r.ReviewedAt)} · {(r.Rejected ? "Rejected" : "Confirmed")} · {r.Provenance}\n" +
                $"{r.Title}\n{r.Description}\n{string.Join(", ", r.Keywords)}\n{r.Headline}\n{r.Rights}\n{string.Join(" / ", r.Creators ?? [])}\n{r.Credit}"));
            newer.IsEnabled = page > 0;
            older.IsEnabled = reviews.Count == 25;
        }
        catch (OperationCanceledException) { }
        catch (Microsoft.Data.Sqlite.SqliteException) { if (!token.IsCancellationRequested) history.Text = "History unavailable"; }
    }

    private void Observe(MetadataRecord? record)
    {
        if (record is null) { evidence.Text = "No extracted metadata."; return; }
        var rows = record.Assertions.Where(a => a.Field is "title" or "description" or "caption" or "keyword" or "rights" or "headline" or "creator" or "artist" or "attribution")
            .SelectMany(a => (a.Value.ValueKind == System.Text.Json.JsonValueKind.Array ? a.Value.EnumerateArray().ToArray() : new[] { a.Value })
                .Where(v => v.ValueKind == System.Text.Json.JsonValueKind.String)
                .Select(v => new ObservedValue(a.Field, v.GetString()!, string.Join(", ", record.Evidence.Where(e => a.EvidenceIds.Contains(e.Id)).Select(e => e.Origin + " " + e.Tag.Group).Distinct())))).ToArray();
        alternatives.ItemsSource = rows;
        evidence.Text = (record.Conflicts.Count == 0 ? "" : "Conflicts · " + string.Join(", ", record.Conflicts) + "\n") +
            string.Join("\n", rows.Select(v => $"{v.Field} · {v.Value} ({v.Source})"));
        if (record.Conflicts.Count > 0) conflicts.Text = "Conflicting evidence. Compare values under Observed metadata, conflicts and history.";
    }

    private void ApplyObserved(ObservedValue value)
    {
        switch (value.Field)
        {
            case "title": title.Text = value.Value; break;
            case "description": case "caption": description.Text = value.Value; break;
            case "rights": rights.Text = value.Value; break;
            case "headline": headline.Text = value.Value; break;
            case "attribution": credit.Text = value.Value; break;
            case "creator": case "artist":
                creators.Text = string.Join("\n", (creators.Text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Append(value.Value).Distinct(StringComparer.OrdinalIgnoreCase)); break;
            case "keyword":
                keywords.Text = string.Join(", ", (keywords.Text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Append(value.Value).Distinct(StringComparer.OrdinalIgnoreCase)); break;
        }
        provenance = "human review of observed text";
    }
    private void LoadUnambiguous()
    {
        if (alternatives.ItemsSource is not IEnumerable<ObservedValue> values) return;
        var observedFields = values.ToArray();
        foreach (var group in observedFields.GroupBy(v => v.Field is "caption" ? "description" : v.Field is "artist" ? "creator" : v.Field))
        {
            if (group.Key == "keyword")
            {
                foreach (var item in group) ApplyObserved(item);
            }
            else if (group.Select(v => v.Value).Distinct(StringComparer.Ordinal).Count() == 1) ApplyObserved(group.First());
        }
        status.Text = "Unambiguous values loaded. Choose individual alternatives for conflicts or edit the reviewed fields.";
    }

    private async Task SaveAsync(bool rejected)
    {
        var suggestion = displayed;
        if (rejected && (suggestion is null || !reject.IsEnabled || dirty))
        {
            status.Text = dirty ? "Save or discard your edits before rejecting an AI suggestion." : "No current AI suggestion to reject.";
            return;
        }
        if (reviewed is not null && overwrite.IsChecked != true)
        {
            status.Text = "Check explicit replacement before changing a saved human decision.";
            return;
        }
        await RunSaveAsync(async token =>
        {
            var data = new ReviewedDescription(hit.Id, hit.Revision, reviewed?.Version ?? 0, title.Text, description.Text,
                (keywords.Text ?? "").Split(','), provenance, DateTimeOffset.UtcNow, rejected, rights.Text, headline.Text,
                (creators.Text ?? "").Split('\n'), credit.Text);
            ReviewedDescription result;
            try
            {
                result = await Task.Run(() => rejected
                    ? store.RejectDescription(hit.Id, hit.Revision, data.Version, suggestion!)
                    : store.SaveReviewedDescription(data), token);
            }
            catch (InventoryPolicyException) when (rejected)
            {
                reject.IsEnabled = useAi.IsEnabled = useTitle.IsEnabled = useKeywords.IsEnabled = false;
                suggestionState.Text = "Stale or unavailable suggestion · Reopen the photograph to check again.";
                throw;
            }
            LoadReview(result);
            status.Text = rejected ? "Rejection saved privately." : "Private changes saved. Your photograph and metadata file are unchanged.";
            await ReadHistoryAsync(0);
        });
    }

    private async Task RunSaveAsync(Func<CancellationToken, Task> work)
    {
        if (saving) return;
        saving = true;
        form.IsEnabled = actions.IsEnabled = false;
        try { await work(lifetime.Token); }
        catch (Exception e) when (ReadError(e))
        {
            status.Text = e is InventoryPolicyException ? e.Message : "Unable to save. Check the workspace and try again.";
        }
        finally
        {
            saving = false;
            form.IsEnabled = actions.IsEnabled = true;
        }
    }

    private async Task ConfirmSharedAsync(IReadOnlyList<PhotoHit> selection, CancellationToken token)
    {
        var statement = rights.Text;
        var authorNames = (creators.Text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var sharedCredit = credit.Text;
        if (string.IsNullOrWhiteSpace(statement) && string.IsNullOrWhiteSpace(sharedCredit) && authorNames.Length == 0)
        {
            status.Text = "Enter at least one shared attribution field.";
            return;
        }
        var prior = await Task.Run(() => selection.Select(p => (Photo: p, Review: store.ReadReviewedDescription(p.Id))).ToArray(), token);
        var confirmation = new Window { Title = "Review shared attribution", Width = 720, Height = 500, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var confirm = new Button { Content = "Confirm shared fields", IsDefault = true };
        var dismiss = new Button { Content = "Cancel", IsCancel = true };
        var previewText = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            Text = $"Shared rights: {statement}\nShared creators: {string.Join(", ", authorNames)}\nShared credit: {sharedCredit}\n\n" +
                string.Join("\n\n", prior.Select(p => $"{p.Photo.Name}\nExisting rights: {p.Review?.Rights}\nCreators: {string.Join(", ", p.Review?.Creators ?? [])}\nCredit: {p.Review?.Credit}")) };
        confirm.Click += (_, _) => confirmation.Close(true);
        dismiss.Click += (_, _) => confirmation.Close(false);
        var grid = new Grid { Margin = new Thickness(16), RowDefinitions = new RowDefinitions("Auto,*,Auto"), Children = {
            new TextBlock { Text = "Fill shared fields that are unset or already match. Differing human decisions stop the entire batch.", TextWrapping = TextWrapping.Wrap },
            previewText, new WrapPanel { Children = { confirm, dismiss } } } };
        Grid.SetRow(previewText, 1);
        Grid.SetRow(grid.Children[2], 2);
        confirmation.Content = grid;
        if (!await confirmation.ShowDialog<bool>(this)) return;
        var choices = prior.Select(p => (p.Photo.Id, p.Photo.Revision, p.Review?.Version ?? 0)).ToArray();
        var saved = await Task.Run(() => store.ConfirmSharedAttributionReviews(choices, statement, authorNames, sharedCredit), token);
        var first = saved.Single(r => r.Photograph == hit.Id);
        reviewed = first;
        overwrite.IsVisible = true;
        overwrite.IsChecked = false;
        reviewStatus.Text = $"Confirmed shared attribution · {PhotoArchive.Application.Inventory.ProcessingFeedback.OperationTime(first.ReviewedAt)}";
        rights.Text = first.Rights;
        creators.Text = string.Join("\n", first.Creators ?? []);
        credit.Text = first.Credit;
        dirty = title.Text != first.Title || description.Text != first.Description || headline.Text != first.Headline ||
            keywords.Text != string.Join(", ", first.Keywords);
        await ReadHistoryAsync(0);
        status.Text = $"Shared attribution confirmed for {saved.Count} photographs.";

    }
}
