using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Desktop;

internal sealed class NamedPeopleWindow : Window
{
    public NamedPeopleWindow(SqliteCatalogue store, Guid? photograph = null, long? face = null, long? run = null, string? group = null)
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
        var members = new ListBox { Height = 185, SelectionMode = SelectionMode.Multiple };
        members.ItemTemplate = new FuncDataTemplate<IdentityFace>((item, _) => new TextBlock { Text = item is null ? "" : $"{item.Name} · face {item.Face}\n{(item.Person is null ? item.Rejected ? "Rejected" : "Unassigned" : "Human confirmed")} · {(item.Current ? "current detection" : "historical detection")}", TextWrapping = TextWrapping.Wrap });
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
            var list = await Task.Run(() => store.NamedPeople(text, includeArchived, personOffset), token);
            if (token.IsCancellationRequested) return;
            people.ItemsSource = list; destination.ItemsSource = list.Where(p => !p.Archived).ToArray();
            people.SelectedItem = list.FirstOrDefault(p => p.Id == select) ?? list.FirstOrDefault();
        }
        async Task LoadMembers()
        {
            var person = Selected()?.Id; var loadGroup = groupMode; var loadPerson = browsePerson; var generation = ++membersGeneration;
            var page = await Task.Run(() =>
            {
                if (loadGroup) return Enumerable.Range(0, 2).SelectMany(n => store.PeopleMembers(run!.Value, group, offset: n * 50))
                    .Select(m => store.IdentityFace(m.Evidence.Face)).OfType<IdentityFace>().ToArray();
                if (loadPerson && person is null) return [];
                return store.IdentityFaces(loadPerson ? null : photograph, loadPerson ? person : null, offset).ToArray();
            }, token);
            if (token.IsCancellationRequested || generation != membersGeneration) return;
            var selection = SelectedFaces().Select(f => f.Face).ToHashSet();
            if (selection.Count == 0 && face.HasValue) selection.Add(face.Value);
            members.ItemsSource = page; next.IsEnabled = !loadGroup && page.Length == 100; back.IsEnabled = !loadGroup && offset > 0;
            foreach (var item in page.Where(f => f.Current && selection.Contains(f.Face))) members.SelectedItems!.Add(item);
            UpdateCounts();
        }
        people.SelectionChanged += async (_, _) =>
        {
            correction.IsChecked = false;
            if (Selected() is { } p) { name.Text = p.Name; aliases.Text = string.Join(", ", p.Aliases); }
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
            var created = await Task.Run(() => store.SaveNamedPerson(value), token); await LoadPeople(created.Id); status.Text = "Person created. Select faces to confirm.";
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
            correction.IsChecked = false; await LoadMembers(); status.Text = "Human decision saved.";
        }
        assign.Click += async (_, _) => await Guard(async () => { if (Selected() is { } p) await Review(p.Id, false, correction.IsChecked == true); else status.Text = "Choose a named person."; });
        remove.Click += async (_, _) => await Guard(() => Review(null, false, true));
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
                try { bytes = await Task.Run(() => MetadataInspector.CandidatePreview(store, new(f.Face, f.Photograph, f.Name, f.Path, f.Source, 0), token), token); }
                catch (Exception e) when (e is InventoryPolicyException or IOException) { bytes = await thumbs.Read(new(0, f.Photograph, f.SourceId, f.Name, f.Path, ""), token); }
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
        var left = new StackPanel { Spacing = 8, Children = { search, archived, new WrapPanel { Children = { find, firstPeople, morePeople } }, people, new TextBlock { Text = "Person name" }, name, new TextBlock { Text = "Aliases" }, aliases, new WrapPanel { Children = { newPerson, save, archive } }, destination, confirmMerge, merge } };
        var right = new StackPanel { Spacing = 8, Children = { browse, gallery, members, new WrapPanel { Children = { back, next } }, selectionDecision, photoPreview, correction, new WrapPanel { Children = { assign, remove, reject, confirmGroup, rejectGroup, rep, enrich, inspect } } } };
        foreach (var button in new[] { find, firstPeople, morePeople, newPerson, save, archive, merge, back, next, assign, remove, reject, confirmGroup, rejectGroup, rep, enrich, inspect }) button.Margin = new Thickness(0, 0, 5, 5);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,3*"), ColumnSpacing = 16, Children = { new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = left }, new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = right } } }; Grid.SetColumn(grid.Children[1], 1);
        var root = new Grid { Margin = new Thickness(16), RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 8, Children = { new TextBlock { Text = "Named people and identity review", FontSize = 22 }, grid, status } };
        Grid.SetRow(grid, 1); Grid.SetRow(status, 2); Content = root;
        Opened += async (_, _) => await Guard(async () => { await LoadPeople(); await LoadMembers(); });
        Closed += (_, _) => { lifetime.Cancel(); bitmap?.Dispose(); thumbs.Clear(); };
    }
}
