using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Desktop;

internal sealed class NamedPeopleWindow : Window
{
    public NamedPeopleWindow(SqliteCatalogue store, Guid? photograph = null, long? face = null, long? run = null, string? group = null, Guid? initial = null)
    {
        Title = "Named people"; Width = 1040; Height = 750; MinWidth = 680; MinHeight = 480;
        var status = new TextBlock { Text = "Create a person, select reviewed faces and confirm their association. Every identity is a private human decision.", TextWrapping = TextWrapping.Wrap };
        var search = new TextBox { PlaceholderText = "Find people by name or alias" };
        var archived = new CheckBox { Content = "Include archived people" };
        var people = new ListBox { Height = 210 };
        var name = new TextBox { PlaceholderText = "Person name" };
        var aliases = new TextBox { PlaceholderText = "Aliases separated by commas" };
        Avalonia.Automation.AutomationProperties.SetName(name, "Person name");
        Avalonia.Automation.AutomationProperties.SetName(aliases, "Person aliases");
        Avalonia.Automation.AutomationProperties.SetName(search, "Find people");
        Avalonia.Automation.AutomationProperties.SetName(people, "Named people");
        var newPerson = new Button { Content = "Create person" }; var save = new Button { Content = "Save name and aliases" };
        var archive = new Button { Content = "Archive / restore" };
        var merge = new Button { Content = "Merge into selected destination" }; var destination = new ComboBox { PlaceholderText = "Merge destination" };
        var confirmMerge = new CheckBox { Content = "Confirm merging all reviewed associations" };
        var members = new ListBox { MinHeight = 180, SelectionMode = SelectionMode.Multiple };
        members.ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel());
        ScrollViewer.SetHorizontalScrollBarVisibility(members, ScrollBarVisibility.Disabled);
        var selectAll = new Button { Content = "Select all displayed" };
        var clear = new Button { Content = "Clear selection" };
        selectAll.Click += (_, _) =>
        {
            members.SelectedItems!.Clear();
            foreach (var faceItem in (members.ItemsSource as IdentityFace[] ?? []).Where(f => f.Current))
                members.SelectedItems.Add(faceItem);
        };
        clear.Click += (_, _) => members.SelectedItems!.Clear();
        Avalonia.Automation.AutomationProperties.SetName(members, "Faces to review");
        Avalonia.Automation.AutomationProperties.SetName(destination, "Merge destination");
        var photoPreview = new Image { Height = 160, Stretch = Stretch.Uniform, IsVisible = false };
        var selectionDecision = new TextBlock { Text = "Select one or more faces to review.", FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var assign = new Button { Content = "Confirm selected faces" };
        var remove = new Button { Content = "Remove selected associations" };
        var reject = new Button { Content = "Reject selected faces" };
        var correction = new CheckBox { Content = "Explicitly replace existing human decisions" };
        var rep = new Button { Content = "Use selected photograph as representative" };
        var enrich = new Button { Content = "Create people-enriched description" };
        var inspect = new Button { Content = "Inspect selected photograph" };
        var gallery = new Button { Content = "Browse confirmed photographs" };
        gallery.Click += async (_, _) => { if (Selected() is { } p) await PhotoExplorerWindow.OpenAsync(this, store, person: p.Id); };
        var browse = new Button { Content = "Browse selected person's associations" };
        var back = new Button { Content = "Previous page" }; var next = new Button { Content = "Next page" };
        var confirmGroup = new Button { Content = "Confirm entire displayed candidate group", IsVisible = run.HasValue && group is not null };
        var rejectGroup = new Button { Content = "Reject selected candidate memberships", IsVisible = confirmGroup.IsVisible };
        var groupMode = run.HasValue && group is not null; var browsePerson = photograph is null && !groupMode;
        var offset = 0; var personOffset = 0; var membersGeneration = 0; var lifetime = new CancellationTokenSource(); var token = lifetime.Token;
        var thumbs = new MapThumbnails(store); Bitmap? bitmap = null; var previewVersion = 0; bool busy = false;
        members.ItemTemplate = new FuncDataTemplate<IdentityFace>((item, _) =>
        {
            if (item is null) return new TextBlock();
            var thumbnail = new Image { Height = 158, Stretch = Stretch.Uniform };
            var hint = new TextBlock { Text = "Loading…", HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            Bitmap? image = null;
            var generation = 0;
            thumbnail.AttachedToVisualTree += async (_, _) =>
            {
                var current = ++generation;
                try
                {
                    var bytes = await thumbs.ReadFace(item.Face, token);
                    if (token.IsCancellationRequested || current != generation) return;
                    using var stream = new MemoryStream(bytes);
                    image = new Bitmap(stream);
                    thumbnail.Source = image;
                    hint.IsVisible = false;
                }
                catch (OperationCanceledException) { }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException)
                { if (generation == current) hint.Text = "Preview unavailable"; }
            };
            thumbnail.DetachedFromVisualTree += (_, _) =>
            {
                generation++;
                thumbnail.Source = null;
                image?.Dispose();
                image = null;
            };
            var decision = !item.Current ? "Historical" : item.Rejected ? "Rejected" : item.Person is null ? "Awaiting review" : "Confirmed";
            var tile = new StackPanel { Width = 164, Spacing = 4, Children = {
                new Grid { Children = { thumbnail, hint } },
                new TextBlock { Text = item.Name, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = decision, Classes = { "muted" } } } };
            Avalonia.Automation.AutomationProperties.SetName(tile, item.Name + " · " + decision);
            return tile;
        });
        NamedPerson? Selected() => people.SelectedItem as NamedPerson;
        IdentityFace[] SelectedFaces() => members.SelectedItems!.OfType<IdentityFace>().ToArray();
        async Task Guard(Func<Task> work)
        {
            if (busy || token.IsCancellationRequested) return;
            busy = true;
            try { await work(); }
            catch (OperationCanceledException) { }
            catch (Exception error) when (error is InventoryPolicyException or IOException or ArgumentException or Microsoft.Data.Sqlite.SqliteException)
            { status.Text = error is InventoryPolicyException ? error.Message : "Unable to complete the requested action. Refresh and retry; saved decisions are retained."; }
            finally { busy = false; }
        }
        async Task LoadPeople(Guid? select = null)
        {
            var text = search.Text ?? ""; var includeArchived = archived.IsChecked == true;
            var list = await Task.Run(() => store.NamedPeople(text, includeArchived, personOffset).ToList(), token);
            if (select is { } id && list.All(p => p.Id != id) && store.NamedPersonById(id) is { Archived: false } extra) list.Add(extra);
            if (token.IsCancellationRequested) return;
            people.ItemsSource = list; destination.ItemsSource = list.Where(p => !p.Archived).ToArray();
            people.SelectedItem = list.FirstOrDefault(p => p.Id == select) ?? list.FirstOrDefault();
        }
        async Task LoadMembers()
        {
            var person = Selected()?.Id; var loadGroup = groupMode; var loadPerson = browsePerson; var generation = ++membersGeneration;
            var page = await Task.Run(() =>
            {
                if (loadGroup) return Enumerable.Range(0, 2).SelectMany(n => store.PeopleMembers(run!.Value, group, offset: offset + n * 50))
                    .Select(m => store.IdentityFace(m.Evidence.Face)).OfType<IdentityFace>().ToArray();
                if (loadPerson && person is null) return [];
                return store.IdentityFaces(loadPerson ? null : photograph, loadPerson ? person : null, offset).ToArray();
            }, token);
            if (token.IsCancellationRequested || generation != membersGeneration) return;
            var selection = SelectedFaces().Select(f => f.Face).ToHashSet();
            if (selection.Count == 0 && face.HasValue) selection.Add(face.Value);
            members.ItemsSource = page;
            next.IsEnabled = page.Length == 100;
            back.IsEnabled = offset > 0;
            confirmGroup.IsVisible = loadGroup && offset == 0 && page.Length is >= 2 and < 100;
            foreach (var item in page.Where(f => f.Current && selection.Contains(f.Face))) members.SelectedItems!.Add(item);
            UpdateCounts();
        }
        people.SelectionChanged += async (_, _) =>
        {
            correction.IsChecked = false;
            if (Selected() is { } p && !groupMode) { name.Text = p.Name; aliases.Text = string.Join(", ", p.Aliases); }
            UpdateCounts();
            if (!browsePerson) return;
            members.ItemsSource = null; offset = 0;
            try { await LoadMembers(); }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException) { status.Text = "Refresh person associations."; }
        };
        var find = new Button { Content = "Find people" }; find.Click += async (_, _) => await Guard(async () => { personOffset = 0; await LoadPeople(); });
        var morePeople = new Button { Content = "More people" }; morePeople.Click += async (_, _) => await Guard(async () => { personOffset += 200; await LoadPeople(); });
        var firstPeople = new Button { Content = "First people" }; firstPeople.Click += async (_, _) => await Guard(async () => { personOffset = 0; await LoadPeople(); });
        newPerson.Click += async (_, _) => await Guard(async () =>
        {
            var value = new NamedPerson(Guid.NewGuid(), name.Text ?? "", (aliases.Text ?? "").Split(','));
            var created = await Task.Run(() => store.SaveNamedPerson(value), token); await LoadPeople(created.Id); status.Text = $"Created {created.Name}. Confirm only the faces you selected.";
        });
        save.Click += async (_, _) => await Guard(async () =>
        {
            if (Selected() is not { } p) return; var edited = p with { Name = name.Text ?? "", Aliases = (aliases.Text ?? "").Split(',') };
            await Task.Run(() => store.SaveNamedPerson(edited), token); await LoadPeople(p.Id); status.Text = "Person updated.";
        });
        archive.Click += async (_, _) => await Guard(async () =>
        {
            if (Selected() is not { } p) return; await Task.Run(() => store.SaveNamedPerson(p with { Archived = !p.Archived }), token); await LoadPeople(p.Id); status.Text = "Archive status saved. Identity history retained.";
        });
        merge.Click += async (_, _) => await Guard(async () =>
        {
            if (Selected() is not { } p || destination.SelectedItem is not NamedPerson target || confirmMerge.IsChecked != true) { status.Text = "Choose a different destination and explicitly confirm the merge."; return; }
            await Task.Run(() => store.MergeNamedPeople(p, target), token); confirmMerge.IsChecked = false; await LoadPeople(target.Id); await LoadMembers(); status.Text = "People merged. Previous review evidence retained.";
        });
        async Task Review(Guid? id, bool rejected, bool replace)
        {
            var rows = SelectedFaces(); if (rows.Length == 0) { status.Text = "Select faces to review."; return; }
            await Task.Run(() => store.ReviewFaces(rows.Select(f => new IdentityChoice(f.Face, f.DecisionVersion)).ToArray(), id, rejected, replace), token);
            correction.IsChecked = false;
            await LoadMembers();
            status.Text = id is not null ? $"{rows.Length} faces confirmed for {Selected()?.Name}." : rejected ? $"{rows.Length} faces rejected." : $"{rows.Length} associations removed.";
        }
        assign.Click += async (_, _) => await Guard(async () => { if (Selected() is { } p) await Review(p.Id, false, correction.IsChecked == true); else status.Text = "Choose a named person."; });
        remove.Click += async (_, _) => await Guard(async () =>
        {
            if (correction.IsChecked != true) { status.Text = "Confirm replacement of existing decisions before removing associations."; return; }
            await Review(null, false, true);
        });
        reject.Click += async (_, _) => await Guard(() => Review(null, true, correction.IsChecked == true));
        confirmGroup.Click += async (_, _) => await Guard(async () =>
        {
            if (Selected() is not { } p || members.ItemsSource is not IdentityFace[] rows) return;
            if (SelectedFaces().Length != rows.Length) { status.Text = "Review and select every displayed face before confirming the group."; return; }
            await Task.Run(() => store.ConfirmPeopleGroup(run!.Value, group!, rows.Select(f => new IdentityChoice(f.Face, f.DecisionVersion)).ToArray(), p.Id), token);
            await LoadMembers(); status.Text = "Candidate group explicitly confirmed.";
        });
        rejectGroup.Click += async (_, _) => await Guard(async () => { var rows = SelectedFaces(); if (rows.Length == 0) { status.Text = "Select candidate faces to reject."; return; } await Task.Run(() => { store.RejectGroupMembers(run!.Value, group!, rows.Select(f => f.Face).ToArray()); }, token); await LoadMembers(); status.Text = "Selected candidate memberships rejected."; });
        rep.Click += async (_, _) => await Guard(async () => { if (Selected() is not { } p || SelectedFaces().FirstOrDefault() is not { } f) return; await Task.Run(() => store.SaveNamedPerson(p with { Representative = f.Photograph }), token); await LoadPeople(p.Id); status.Text = "Representative photograph saved."; });
        enrich.Click += async (_, _) => await Guard(async () => { if (SelectedFaces().FirstOrDefault() is not { } f) return; var result = await Task.Run(() => store.EnrichWithConfirmedPeople(f.Photograph), token); status.Text = result.Text; });
        browse.Click += async (_, _) => await Guard(async () => { groupMode = false; browsePerson = true; offset = 0; confirmGroup.IsVisible = rejectGroup.IsVisible = false; await LoadMembers(); });
        back.Click += async (_, _) => await Guard(async () => { offset = Math.Max(0, offset - 100); await LoadMembers(); });
        next.Click += async (_, _) => await Guard(async () => { offset += 100; await LoadMembers(); });
        void UpdateCounts()
        {
            var current = (members.ItemsSource as IdentityFace[] ?? []).Where(f => f.Current).ToArray();
            var confirmed = current.Count(f => f.Person is not null && !f.Rejected);
            var rejected = current.Count(f => f.Rejected);
            selectionDecision.Text = $"{SelectedFaces().Length} selected · {confirmed} confirmed · {rejected} rejected · {current.Length - confirmed - rejected} remaining on this page";
            assign.IsEnabled = SelectedFaces().Length > 0 && Selected() is { Archived: false };
            selectAll.IsEnabled = current.Length > 0;
            clear.IsEnabled = SelectedFaces().Length > 0;
        }
        members.SelectionChanged += async (_, _) =>
        {
            var version = ++previewVersion; photoPreview.Source = null; photoPreview.IsVisible = false; bitmap?.Dispose(); bitmap = null; correction.IsChecked = false;
            var chosen = SelectedFaces();
            UpdateCounts();
            if (chosen.FirstOrDefault() is not { } f) return;
            try
            {
                var assigned = f.Person is { } personId ? await Task.Run(() => store.NamedPersonById(personId), token) : null;
                if (token.IsCancellationRequested || version != previewVersion) return;
                if (chosen.Length == 1 && assigned is not null) selectionDecision.Text += $"\nCurrent confirmed name: {assigned.Name}";
                byte[] bytes;
                bytes = await thumbs.Read(new(0, f.Photograph, f.SourceId, f.Name, f.Path, ""), token, 360);
                if (token.IsCancellationRequested || version != previewVersion) return;
                using var stream = new MemoryStream(bytes); bitmap = new Bitmap(stream); photoPreview.Source = bitmap; photoPreview.IsVisible = true;
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or UnauthorizedAccessException or InventoryPolicyException) { }
        };
        inspect.Click += async (_, _) => await Guard(async () =>
        {
            if (SelectedFaces().FirstOrDefault() is not { } f) return; var m = store.ReadMetadata(f.Photograph);
            var row = new InventoryRow(f.Photograph, f.Name, f.Path, f.Source, "", "", "", "", m?.Status ?? Application.Metadata.MetadataStatus.Pending, "Private identity review");
            await new MetadataInspector(row, m, store.ReadDescription(f.Photograph), store.ReadOcr(f.Photograph), store.ReadGeography(f.Photograph), catalogue: store).ShowDialog(this);
        });
        var mergePanel = new Expander { Header = "Merge identities", Content = new StackPanel { Spacing = 6, Children = {
            new TextBlock { Text = "Move the selected person's reviewed associations to another identity and archive the old name. Review history is retained.", TextWrapping = TextWrapping.Wrap },
            destination, confirmMerge, merge } } };
        var left = new StackPanel { Spacing = 8, Children = { search, archived, new WrapPanel { Children = { find, firstPeople, morePeople } }, people,
            new TextBlock { Text = groupMode ? "Or create a new name" : "Person name" }, name, new TextBlock { Text = "Aliases" }, aliases,
            new WrapPanel { Children = { newPerson, save, archive } }, mergePanel } };
        assign.Classes.Add("accent");
        var advanced = new Expander { Header = "Correct or manage associations", Content = new StackPanel { Spacing = 6,
            Children = { correction, new WrapPanel { Children = { remove, reject, confirmGroup, rejectGroup, rep, enrich, browse } } } } };
        var right = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 8 };
        var header = new StackPanel { Spacing = 6, Children = {
            new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Children = { selectAll, clear, back, next } }, selectionDecision } };
        var actions = new StackPanel { Spacing = 6, Children = { new WrapPanel { ItemSpacing = 8, LineSpacing = 6,
            Children = { assign, gallery, inspect } }, advanced, photoPreview } };
        photoPreview.Height = 110;
        right.Children.AddRange([header, members, new ScrollViewer { MaxHeight = 220,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = actions }]);
        Grid.SetRow(members, 1);
        Grid.SetRow(right.Children[2], 2);
        foreach (var button in new[] { find, firstPeople, morePeople, newPerson, save, archive, merge, back, next, assign, remove, reject, confirmGroup, rejectGroup, rep, enrich, inspect }) button.Margin = new Thickness(0, 0, 5, 5);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,3*"), ColumnSpacing = 16, Children = { new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = left }, right } }; Grid.SetColumn(grid.Children[1], 1);
        var root = new Grid { Margin = new Thickness(16), RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 8, Children = { new TextBlock { Text = groupMode ? "Review suggested faces" : "Named people and identity review", FontSize = 22 }, grid, status } };
        Grid.SetRow(grid, 1); Grid.SetRow(status, 2); Content = root;
        Opened += async (_, _) => await Guard(async () => { await LoadPeople(initial); if (!browsePerson) await LoadMembers(); });
        Closed += (_, _) => { lifetime.Cancel(); bitmap?.Dispose(); thumbs.Clear(); };
    }
}
