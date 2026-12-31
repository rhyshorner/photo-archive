using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.Places;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.VisualIdentity;

namespace PhotoArchive.Desktop;

internal sealed class SavedPlacesWindow : Window
{
    public SavedPlacesWindow(SqliteCatalogue store, InventoryRow? photograph = null, Guid? initial = null)
    {
        Title = "Saved places — private catalogue"; Width = 1100; Height = 900;
        var text = new TextBox { PlaceholderText = "Find place by name or alias" };
        var category = new TextBox { PlaceholderText = "Category filter (user-defined)" };
        var archived = new CheckBox { Content = "Include archived places" };
        var places = new ListBox { Height = 150 };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "Saved places are private. Save a place, then choose whether to look for matching photographs." };
        var counts = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var find = new Button { Content = "Find places" };
        var create = new Button { Content = "Create circular place" };
        var edit = new Button { Content = "Edit selected place" };
        var archive = new Button { Content = "Archive / restore selected place" };
        var geography = photograph is null ? null : store.ReadGeography(photograph.Id);
        var fromPhoto = new Button { Content = "Create saved place from selected photograph GPS", IsEnabled = geography is { Current: true, Projection.Searchable: true } };
        var manual = new Button { Content = "Manually associate selected inventory photograph (GPS optional)", IsEnabled = photograph is not null };
        var registered = store.Sources();
        var source = new ComboBox { ItemsSource = new[] { "Choose source (all sources for browsing)" }.Concat(registered.Select(s => s.Name)).ToArray(), SelectedIndex = 0 };
        var folder = new TextBox { PlaceholderText = "Folder within your source; leave blank for the whole source" };
        Avalonia.Automation.AutomationProperties.SetName(source, "Saved-place photograph source");
        Avalonia.Automation.AutomationProperties.SetName(folder, "Saved-place relative folder");
        var recursive = new CheckBox { Content = "Include subfolders", IsChecked = false };
        var children = new CheckBox { Content = "Include places grouped beneath this place" };
        var force = new CheckBox { Content = "Force matching recalculation" };
        var all = new CheckBox { Content = "Match all active places instead of the selected place" };
        var match = new Button { Content = "Calculate matching suggestions in selected scope" };
        var states = new ComboBox { ItemsSource = new[] { "Any association state" }.Concat(Enum.GetNames<PlaceAssociationState>()).ToArray(), SelectedIndex = 0 };
        var search = new Button { Content = "Browse associated photographs" };
        var next = new Button { Content = "Next page", IsEnabled = false };
        var results = new ListBox { Height = 270, SelectionMode = SelectionMode.Multiple };
        var selection = new TextBlock { Text = "0 selected associations", TextWrapping = TextWrapping.Wrap };
        var confirm = new Button { Content = "Confirm selected associations" };
        var reject = new Button { Content = "Reject selected associations" };
        var inspect = new Button { Content = "Inspect selected photograph metadata" };
        var preview = new Image { Height = 300, Stretch = Stretch.Uniform };
        Bitmap? bitmap = null; var sequence = 0; long? after = null; PlaceSearch? query = null; long? job = null;
        var thumbs = new MapThumbnails(store);
        var lifetime = new CancellationTokenSource();
        var request = 0;
        async Task Refresh()
        {
            var id = (places.SelectedItem as SavedPlace)?.Id ?? initial;
            initial = null;
            var term = text.Text ?? ""; var includeArchived = archived.IsChecked == true; var selectedCategory = category.Text ?? "";
            var found = await Task.Run(() => store.Places(term, includeArchived, selectedCategory).ToList());
            if (id is { } key && found.All(p => p.Id != key) && store.ReadPlace(key) is { Archived: false } extra) found.Add(extra);
            places.ItemsSource = found; places.SelectedItem = found.FirstOrDefault(p => p.Id == id);
        }
        void Failure() => status.Text = "The operation could not complete. Check the values, reload any changed definition and review active source jobs.";
        async Task Browse(bool following)
        {
            try
            {
                if (!following) query = new((places.SelectedItem as SavedPlace)?.Id, text.Text ?? "", category.Text ?? "",
                    states.SelectedIndex > 0 ? (PlaceAssociationState)(states.SelectedIndex - 1) : null,
                    children.IsChecked == true, archived.IsChecked == true, source.SelectedIndex > 0 ? registered[source.SelectedIndex - 1].Id : null,
                    folder.Text?.Trim() ?? "", recursive.IsChecked == true);
                var version = ++request;
                var criteria = query! with { After = following ? after ?? 0 : 0 };
                var page = await Task.Run(() => store.SearchPlaces(criteria));
                if (version != request || lifetime.IsCancellationRequested) return;
                results.ItemsSource = page.Items; after = page.Next; next.IsEnabled = after.HasValue;
                status.Text = $"{page.Items.Count} associations on this page. Select explicit rows before confirming or rejecting.";
            }
            catch (Exception e) when (e is ArgumentException or InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException) { Failure(); }
        }
        find.Click += async (_, _) => await Refresh();
        archived.IsCheckedChanged += async (_, _) => await Refresh();
        places.SelectionChanged += (_, _) =>
        {
            request++;
            results.ItemsSource = null;
            query = null;
            after = null;
            next.IsEnabled = false;
            if (places.SelectedItem is not SavedPlace p) { counts.Text = "Choose a place to view association counts."; return; }
            var c = store.PlaceCounts(p.Id); counts.Text = $"{c.Total} associations · {c.Suggested} suggested · {c.Confirmed} confirmed · {c.Rejected} rejected · {c.Uncertain} uncertain · {c.Review} stale/review";
        };
        async Task Edit(SavedPlace? p, GeographicProjection? gps = null)
        {
            var editor = new SavedPlaceEditor(store, p, gps);
            var saved = await editor.ShowDialog<SavedPlace?>(this);
            if (saved is null) return;
            await Refresh(); places.SelectedItem = (places.ItemsSource as IEnumerable<SavedPlace>)?.FirstOrDefault(x => x.Id == saved.Id);
            SetupHelp.Completed(status, "Place saved. Choose a scope to calculate suggestions.");
        }
        create.Click += async (_, _) => await Edit(null);
        edit.Click += async (_, _) => { if (places.SelectedItem is SavedPlace p) await Edit(p); };
        fromPhoto.Click += async (_, _) =>
        {
            if (photograph is not null && store.ReadGeography(photograph.Id) is { Current: true, Projection.Searchable: true } g) await Edit(null, g.Projection);
            else { fromPhoto.IsEnabled = false; status.Text = "GPS-based creation requires a current, resolved WGS84 observation. Refresh metadata or enter coordinates explicitly."; }
        };
        archive.Click += async (_, _) =>
        {
            if (places.SelectedItem is not SavedPlace p) return;
            try { store.SavePlace(p with { Archived = !p.Archived }); await Refresh(); status.Text = "Place status changed; existing associations are retained."; }
            catch (Exception e) when (e is ArgumentException or InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException) { Failure(); }
        };
        manual.Click += async (_, _) =>
        {
            if (photograph is null || places.SelectedItem is not SavedPlace p) return;
            if (!await Ask($"Confirm 1 association between the selected inventory photograph and {p.Name}? No coordinate will be created.")) return;
            try { store.DecidePlaces(p.Id, [photograph.Id], PlaceDecision.Confirmed); await Browse(false); } catch (Exception e) when (e is ArgumentException or InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException) { Failure(); }
        };
        match.Click += async (_, _) =>
        {
            if (source.SelectedIndex <= 0 || all.IsChecked != true && places.SelectedItem is not SavedPlace) { status.Text = "Choose an explicit source and a place, or select all active places."; return; }
            try
            {
                job = store.EnqueueSavedPlaces(registered[source.SelectedIndex - 1].Id, folder.Text?.Trim() ?? "", recursive.IsChecked == true,
                    force.IsChecked == true, all.IsChecked == true ? null : ((SavedPlace)places.SelectedItem!).Id);
                status.Text = "Saved-place matching queued. Check Jobs for progress.";
            }
            catch (Exception e) when (e is ArgumentException or InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException) { Failure(); }
        };
        var jobs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { match } };
        foreach (var action in Enum.GetValues<JobAction>())
        {
            var button = new Button { Content = action.ToString() };
            button.Click += (_, _) => { if (job.HasValue) store.Control(job.Value, action); }; jobs.Children.Add(button);
        }
        search.Click += async (_, _) => await Browse(false); next.Click += async (_, _) => await Browse(true);
        results.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<PlaceAssociation>((a, _) => new TextBlock
        {
            Text = a is null ? "" : $"{a.Name} · {a.Source}/{a.Path}\n{a.Place.Name} · {a.State} · manual {a.Decision}{(a.Review ? " · review required" : "")}\n" +
                (a.Evidence is { } e ? $"Spatial: {e.Spatial}; distance {e.DistanceMetres?.ToString("F1", CultureInfo.InvariantCulture) ?? "unknown"} m; uncertainty {e.AccuracyMetres?.ToString("F1", CultureInfo.InvariantCulture) ?? "unknown"} m; temporal: {e.Temporal}" : "Private review · no recorded GPS evidence"),
            TextWrapping = TextWrapping.Wrap
        });
        async Task Decide(PlaceDecision decision)
        {
            var selected = results.SelectedItems?.Cast<PlaceAssociation>().ToArray() ?? [];
            if (selected.Length == 0) return;
            if (!await Ask($"{decision}: change exactly {selected.Length} selected associations on this page? Other photographs and associations are unchanged.")) return;
            try
            {
                foreach (var group in selected.GroupBy(x => x.Place.Id))
                    store.DecidePlaces(group.Key, group.Select(x => x.Occurrence).Distinct().ToArray(), decision);
                await Browse(false);
                SetupHelp.Completed(status, $"Private review saved · {selected.Length} place associations {decision.ToString().ToLowerInvariant()}.");
            }
            catch (Exception e) when (e is ArgumentException or InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException) { Failure(); }
        }
        confirm.Click += async (_, _) => await Decide(PlaceDecision.Confirmed); reject.Click += async (_, _) => await Decide(PlaceDecision.Rejected);
        results.SelectionChanged += async (_, _) =>
        {
            selection.Text = $"{results.SelectedItems?.Count ?? 0} selected associations";
            var current = ++sequence; preview.Source = null; bitmap?.Dispose(); bitmap = null;
            if (results.SelectedItem is not PlaceAssociation a) return;
            try
            {
                var bytes = await thumbs.Read(new(0, a.Occurrence, a.SourceId, a.Name, a.Path, ""), lifetime.Token, 512);
                if (current != sequence) return;
                using var stream = new MemoryStream(bytes); bitmap = new Bitmap(stream); preview.Source = bitmap;
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException)
            { if (current == sequence) status.Text = "Preview unavailable. Check the folder connection."; }
        };
        inspect.Click += async (_, _) =>
        {
            if (results.SelectedItem is not PlaceAssociation a) return;
            var metadata = store.ReadMetadata(a.Occurrence);
            var row = new InventoryRow(a.Occurrence, a.Name, a.Path, a.Source, "", "", "", "", metadata?.Status ?? MetadataStatus.Pending, "Stored metadata");
            await new MetadataInspector(row, metadata, store.ReadDescription(a.Occurrence), store.ReadOcr(a.Occurrence), store.ReadGeography(a.Occurrence),catalogue:store).ShowDialog(this);
        };
        Content = new ScrollViewer { Content = new StackPanel { Margin = new Thickness(20), Spacing = 10, Children = {
            SetupHelp.Back(this), new TextBlock { Text = (WorkspacePreferences.Active.Mode == ExperienceMode.Simple ? "Your saved places" : "Saved places · private catalogue"), FontSize = 22 }, text, category, archived, find, places, counts,
            new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { create, edit, archive, fromPhoto, manual } },
            new TextBlock { Text = (WorkspacePreferences.Active.Mode == ExperienceMode.Simple ? "Choose the photograph folder to search. Places can be grouped for browsing." : "Explicit photograph scope; parent relationships organise places without implying containment."), TextWrapping = TextWrapping.Wrap },
            source, folder, recursive, children, force, all, jobs, states, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { search, next } },
            status, selection, results, new WrapPanel { ItemSpacing = 8, Children = { confirm, reject, inspect } }, preview
        } } };
        var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            if (!job.HasValue) return;
            var current = store.Job(job.Value);
            status.Text = ProcessingFeedback.Outcome(current) + " · " + ProcessingFeedback.Results(current);
            if (current.State >= JobState.Completed) job = null;
        };
        Opened += async (_, _) => { await Refresh(); timer.Start(); }; Closed += (_, _) => { timer.Stop(); sequence++; lifetime.Cancel(); thumbs.Clear(); bitmap?.Dispose(); };
    }
    private async Task<bool> Ask(string message)
    {
        var dialog = new Window { Title = "Review selected associations", Width = 520, Height = 220 };
        var yes = new Button { Content = "Apply to this selection" }; var no = new Button { Content = "Cancel" };
        yes.Click += (_, _) => dialog.Close(true); no.Click += (_, _) => dialog.Close(false);
        dialog.Content = new StackPanel { Margin = new Thickness(20), Spacing = 15, Children = { new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, yes, no } };
        return await dialog.ShowDialog<bool>(this);
    }
}

internal sealed class SavedPlaceEditor : Window
{
    public SavedPlaceEditor(SqliteCatalogue store, SavedPlace? existing, GeographicProjection? gps, PlaceDefinition? proposed = null)
    {
        if (gps is not null)
        {
            if (!gps.Searchable || gps.Latitude is null || gps.Longitude is null)
                throw new ArgumentException("GPS-based creation requires an eligible coordinate observation.", nameof(gps));
            GeographicMath.ValidateCoordinate(gps.Latitude.Value, gps.Longitude.Value);
        }
        if (proposed is not null) PlaceMatcher.Validate(proposed);
        Title = existing is null ? "Create saved place" : "Edit saved place"; Width = 640; Height = 850;
        var name = new TextBox { Text = existing?.Name ?? "", PlaceholderText = "Display name" };
        var description = new TextBox { Text = existing?.Description ?? "", PlaceholderText = "Optional description", AcceptsReturn = true, MinHeight = 70 };
        var category = new TextBox { Text = existing?.Category ?? "", PlaceholderText = "Optional category (any text)" };
        var aliases = new TextBox { Text = string.Join("\n", existing?.Aliases ?? []), PlaceholderText = "Aliases, one per line", AcceptsReturn = true, MinHeight = 65 };
        var latitude = new TextBox { Text = (proposed?.Latitude ?? existing?.Definition.Latitude ?? gps?.Latitude)?.ToString("R", CultureInfo.InvariantCulture), PlaceholderText = "Centre latitude -90 to 90" };
        var longitude = new TextBox { Text = (proposed?.Longitude ?? existing?.Definition.Longitude ?? gps?.Longitude)?.ToString("R", CultureInfo.InvariantCulture), PlaceholderText = "Centre longitude -180 to 180" };
        var radius = new TextBox { Text = (proposed?.RadiusMetres ?? existing?.Definition.RadiusMetres ?? 100).ToString(CultureInfo.InvariantCulture), PlaceholderText = "Radius in metres (1–1,000,000)" };
        var start = new TextBox { Text = existing?.Definition.Start?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), PlaceholderText = "Optional valid-from date YYYY-MM-DD (inclusive)" };
        var end = new TextBox { Text = existing?.Definition.End?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), PlaceholderText = "Optional valid-through date YYYY-MM-DD (inclusive)" };
        foreach (var (control, label) in new (Control, string)[] { (name, "Saved-place name"), (description, "Saved-place description"),
            (category, "Saved-place category"), (aliases, "Saved-place aliases"), (latitude, "Saved-place latitude"),
            (longitude, "Saved-place longitude"), (radius, "Saved-place radius"), (start, "Saved-place validity start"), (end, "Saved-place validity end") })
            Avalonia.Automation.AutomationProperties.SetName(control, label);
        var parents = store.Places(archived: true).Where(p => p.Id != existing?.Id).ToArray();
        var parent = new ComboBox { ItemsSource = new[] { "No parent" }.Concat(parents.Select(p => p.ToString())).ToArray(), SelectedIndex = existing?.Parent is { } id ? Array.FindIndex(parents, p => p.Id == id) + 1 : 0 };
        var save = new Button { Content = "Save private place (no processing)" }; var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        save.Click += (_, _) =>
        {
            try
            {
                static DateOnly? Date(string? value) => string.IsNullOrWhiteSpace(value) ? null : DateOnly.ParseExact(value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture);
                var definition = new PlaceDefinition(double.Parse(latitude.Text ?? "", CultureInfo.InvariantCulture), double.Parse(longitude.Text ?? "", CultureInfo.InvariantCulture),
                    double.Parse(radius.Text ?? "", CultureInfo.InvariantCulture), Date(start.Text), Date(end.Text));
                var candidate = existing ?? new SavedPlace(Guid.NewGuid(), "", null, null, [], definition, null, false, 0, 0, default, default);
                var saved = store.SavePlace(candidate with { Name = name.Text ?? "", Description = description.Text, Category = category.Text,
                    Aliases = (aliases.Text ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries), Definition = definition,
                    Parent = parent.SelectedIndex > 0 ? parents[parent.SelectedIndex - 1].Id : null });
                Close(saved);
            }
            catch (Exception e) when (e is ArgumentException or FormatException or OverflowException or InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException)
            { status.Text = "Check the name, finite coordinates, supported radius, date interval and parent relationship. Reload if this place was edited elsewhere."; }
        };
        Content = new ScrollViewer { Content = new StackPanel { Margin = new Thickness(20), Spacing = 10, Children = {
            SetupHelp.Back(this), name, description, category, new TextBlock { Text = "Category suggestions: " + string.Join(", ", PlaceMatcher.CategorySuggestions), TextWrapping = TextWrapping.Wrap },
            aliases, new TextBlock { Text = "Centre latitude (decimal degrees, -90 to 90)" }, latitude,
            new TextBlock { Text = "Centre longitude (decimal degrees, -180 to 180)" }, longitude,
            new TextBlock { Text = "Radius (metres, 1 to 1,000,000)" }, radius, start, end, new TextBlock { Text = "Optional place group for browsing" }, parent,
            new TextBlock { Text = (WorkspacePreferences.Active.Mode == ExperienceMode.Simple ? "A saved place covers a circle around its centre. Camera locations can be approximate. Saving a place does not change your photographs." : "Circular places only. Missing GPS accuracy uses a versioned 25 m uncertainty policy; this is not survey-grade positioning."), TextWrapping = TextWrapping.Wrap }, save, status
        } } };
    }
}
