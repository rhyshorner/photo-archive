using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Management;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.Metadata;

namespace PhotoArchive.Desktop;

internal enum PhotoAction { Edit, Publish, Organise }

internal sealed class ArchiveManagementWindow : Window
{
    public ArchiveManagementWindow(SqliteCatalogue store, PhotoAction action, IReadOnlyList<PhotoHit> selection)
    {
        Title = action == PhotoAction.Publish ? "Publish metadata" : "Organise files";
        Width = 1120;
        Height = 700;
        this[!BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("LibraryBackground");
        MinWidth = 800;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new OperationPanel(store, action, selection);
        Content = panel;
        Opened += async (_, _) => await panel.OpenAsync();
        Closing += (_, e) => e.Cancel = panel.Busy;
        Closed += (_, _) => panel.Dispose();
    }
}

internal sealed class OperationPanel : UserControl, IDisposable
{
    private sealed record SavedPlan(ArchiveOperationRecord Record)
    {
        public override string ToString()
        {
            var plan = Record.Plan;
            return $"{StateLabel(Record)} · {OperationLabel(plan)}\n{Path.GetFileName(plan.Files[0].Source.Path)} · {plan.CreatedAt:g}";
        }
    }

    private static string StateLabel(ArchiveOperationRecord record) => record.State switch
    {
        ArchiveOperationState.Draft => "Draft · awaiting approval",
        ArchiveOperationState.Approved => "Approved · confirm to start",
        ArchiveOperationState.Running => "Running or interrupted",
        ArchiveOperationState.Attention => "Interrupted · needs attention",
        ArchiveOperationState.Restoring => "Restoration interrupted",
        ArchiveOperationState.Complete => "Completed",
        ArchiveOperationState.RolledBack => "Restored",
        _ => record.State.ToString()
    };

    private static string OperationLabel(ArchiveOperationPlan plan) => plan.Kind switch
    {
        ArchiveOperationKind.Sidecar => plan.RetainedSidecarPath is null ? "Create XMP file" : "Update XMP file",
        ArchiveOperationKind.EmbeddedJpegCopy => "JPEG copy with metadata",
        ArchiveOperationKind.EmbeddedJpegReplace => "Update original JPEG",
        ArchiveOperationKind.Relocate => "Move or rename original",
        ArchiveOperationKind.Copy => "Organised copy",
        _ => plan.Kind.ToString()
    };

    private readonly SqliteCatalogue store;
    private readonly ArchiveOperationService service;
    private readonly PhotoAction? action;
    private readonly IReadOnlyList<PhotoHit> selection;
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? running;
    private CancellationTokenSource? inspection;
    private readonly TextBox backup = new() { IsReadOnly = true, Text = WorkspacePreferences.Active.DefaultBackup };
    private readonly TextBox destination = new() { IsReadOnly = true };
    private readonly TextBox folderRule = new() { Text = "{year}/{month}" };
    private readonly TextBox nameRule = new() { Text = "{name}{ext}" };
    private readonly ComboBox destinationArchive = new() { SelectedIndex = -1, PlaceholderText = "Choose a registered archive" };
    private readonly ComboBox operation = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly CheckBox publishPeople = new() { Content = "Include confirmed person names" };
    private readonly CheckBox publishEvents = new() { Content = "Include confirmed event names" };
    private readonly Dictionary<PortableFields, CheckBox> fields = new();
    private readonly Dictionary<PortableFields, CheckBox> replacements = new();
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Image thumbnail = new() { Width = 72, Height = 52, Stretch = Stretch.Uniform };
    private readonly TextBlock scope = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock effect = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock evidence = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock warning = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
    private readonly TextBox preview = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, IsReadOnly = true };
    private readonly TextBox values = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, IsReadOnly = true, Height = 135 };
    private readonly ListBox plans = new() { SelectionMode = SelectionMode.Multiple };
    private readonly CheckBox details = new() { Content = "Show exact checksums and XMP packet" };
    private readonly CheckBox approval = new() { Content = "I approve this exact plan, backup and destinations", IsEnabled = false };
    private readonly CheckBox restoreApproval = new() { Content = "I approve restoration of this exact plan", IsVisible = false };
    private readonly Button execute = new() { Content = "Execute approved plan", IsEnabled = false, Classes = { "accent" } };
    private readonly Button restore = new() { Content = "Restore from verified backup", IsVisible = false };
    private readonly Button cancel = new() { Content = "Cancel", IsEnabled = false };
    private readonly Button prepare = new() { Content = "Preview changes", Classes = { "accent" } };
    private readonly StackPanel configuration = new() { Spacing = 8, Margin = new Thickness(0, 0, 10, 0) };
    private readonly StackPanel review = new() { Spacing = 6 };
    private readonly Grid navigation = new();
    private readonly Button next = new() { Content = "Next page" };
    private readonly Button previous = new() { Content = "Previous page" };
    private readonly List<(ArchiveOperationKind Kind, bool Other, string Label, string Effect)> choices = [];
    private readonly Dictionary<Guid, (ReviewedDescription? Review, MetadataRecord? Observed, string[] People, string[] Events)> metadata = new();
    private readonly Dictionary<Guid, string> existing = new();
    private StorageSource[] archives = [];
    private ArchiveOperationRecord[] inspected = [];
    private int page;
    private bool canRestore;
    private bool selecting;
    private bool ready;
    private bool disposed;
    public bool Busy => running is not null;
    public event Action? OperationsChanged;
    private bool Recovery => action is null;
    private bool Batch => selection.Count > 1;
    private bool Publishing => action == PhotoAction.Publish;
    private (ArchiveOperationKind Kind, bool Other, string Label, string Effect) Choice => choices[operation.SelectedIndex];

    private static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
    private static StackPanel Labelled(string label, Control control)
    {
        AutomationProperties.SetName(control, label);
        return new() { Spacing = 4, Children = { new TextBlock { Text = label, FontWeight = FontWeight.SemiBold }, control } };
    }

    public OperationPanel(SqliteCatalogue store, PhotoAction? action = null, IReadOnlyList<PhotoHit>? selection = null)
    {
        this.store = store;
        this.action = action;
        this.selection = selection ?? [];
        service = new(store, TimeProvider.System);
        AutomationProperties.SetName(plans, "Saved operation plans");
        AutomationProperties.SetName(preview, "Exact proposed operation");
        AutomationProperties.SetName(values, "Selected reviewed values");
        AutomationProperties.SetName(approval, "I approve this exact plan, backup and destinations");
        var name = new TextBlock { Text = Recovery ? "Review and recovery" : this.selection[0].Name,
            Classes = { "section" }, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var heading = new DockPanel { Children = { thumbnail, name } };
        thumbnail.IsVisible = !Recovery;
        thumbnail.Margin = new Thickness(0, 0, 12, 0);
        DockPanel.SetDock(thumbnail, Dock.Left);
        if (Recovery) BuildRecovery();
        else BuildConfiguration();
        plans.SelectionChanged += (_, _) => { if (!selecting) _ = InspectAsync(); };
        details.IsCheckedChanged += (_, _) => { if (inspected.Length > 0) _ = InspectAsync(); };
        execute.Click += async (_, _) => await ApplyAsync(false);
        restore.Click += async (_, _) => await ApplyAsync(true);
        cancel.Click += (_, _) => running?.Cancel();
        approval.IsCheckedChanged += (_, _) => { if (approval.IsChecked == true) restoreApproval.IsChecked = false; };
        restoreApproval.IsCheckedChanged += (_, _) => { if (restoreApproval.IsChecked == true) approval.IsChecked = false; };
        var footer = new StackPanel { Spacing = 6, Children = { approval, restoreApproval, new WrapPanel {
            ItemSpacing = 8, LineSpacing = 4, Children = { execute, restore, cancel } }, status } };
        review.Children.AddRange([evidence, warning, details]);
        preview.PlaceholderText = Recovery ? "Select a saved plan to inspect its status and paths." :
            "Preview changes to see exact source, output and backup paths. Review the proposed result before approving.";
        var right = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 8, Children = { review, preview, footer } };
        Grid.SetRow(preview, 1);
        Grid.SetRow(footer, 2);
        var layout = new Grid { Margin = new Thickness(Recovery ? 0 : 16), ColumnDefinitions = new ColumnDefinitions("2*,3*"),
            RowDefinitions = new RowDefinitions("Auto,*"), ColumnSpacing = 16, RowSpacing = 12, Children = { heading, navigation, right } };
        Grid.SetColumnSpan(heading, 2);
        Grid.SetRow(navigation, 1);
        Grid.SetRow(right, 1);
        Grid.SetColumn(right, 1);
        Content = layout;
    }

    private void BuildRecovery()
    {
        var refresh = new Button { Content = "Refresh saved plans" };
        refresh.Click += async (_, _) => await OpenAsync();
        previous.Click += async (_, _) => { page -= 100; await OpenAsync(); };
        next.Click += async (_, _) => { page += 100; await OpenAsync(); };
        var listing = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 8,
            Children = { new WrapPanel { ItemSpacing = 6, Children = { refresh, previous, next } }, plans,
                Label("Attention items appear first. A separate backup folder on the same device cannot protect against device failure.") } };
        Grid.SetRow(plans, 1);
        Grid.SetRow(listing.Children[2], 2);
        navigation.Children.Add(listing);
    }

    private void BuildConfiguration()
    {
        scope.Text = Batch ? $"{selection.Count} selected photographs · one plan per photograph" : "One selected photograph";
        configuration.Children.Add(scope);
        if (Publishing)
        {
            choices.Add((ArchiveOperationKind.Sidecar, false, "Separate metadata file (XMP)",
                "Creates a sidecar or updates a compatible one. The photograph stays unchanged."));
            choices.Add((ArchiveOperationKind.EmbeddedJpegCopy, false, "New JPEG copy with embedded metadata",
                "Writes a new JPEG and leaves the original in place. Requires a compatible JPEG packet and no companion."));
            if (!Batch) choices.Add((ArchiveOperationKind.EmbeddedJpegReplace, false, "Update original JPEG metadata",
                "Changes the original file. Only an eligible JPEG with sufficient existing packet space and no companion can proceed."));
        }
        else
        {
            choices.Add((ArchiveOperationKind.Copy, false, "Create organised copies",
                "Copies the photographs and companions. Originals stay in place."));
            if (!Batch)
            {
                choices.Add((ArchiveOperationKind.Relocate, false, "Rename or move within this archive",
                    "Moves the original and its companion. Use an existing folder. Leave the folder blank for the archive root."));
                choices.Add((ArchiveOperationKind.Relocate, true, "Move to another registered archive",
                    "Moves the original and companion. Both archives must have matching bindings on the same NTFS volume. Otherwise choose copies."));
            }
        }
        operation.ItemsSource = choices.Select(c => c.Label).ToArray();
        operation.SelectedIndex = 0;
        configuration.Children.Add(Labelled(Publishing ? "Publication action" : "Organisation action", operation));
        configuration.Children.Add(effect);
        var copyFolder = new Button { Content = "Choose copy destination" };
        var copyPanel = new StackPanel { Spacing = 5, Children = { Labelled("Copy destination", destination), copyFolder } };
        var other = Labelled("Relocation destination archive", destinationArchive);
        var rules = new StackPanel { Spacing = 6, Children = { Labelled("Relative folder template", folderRule),
            Labelled("Filename template", nameRule), Label("Templates include {year}, {month}, {date}, {name} and {ext}.") } };
        if (Publishing) BuildFields();
        else configuration.Children.Add(Label("Albums group photographs virtually. These actions affect physical files and carry existing companions as they are."));
        configuration.Children.AddRange([other, copyPanel, rules]);
        var pickBackup = new Button { Content = "Choose backup folder" };
        var backupPanel = new StackPanel { Spacing = 5, Children = { Labelled("Separate backup folder", backup), pickBackup,
            Label("A backup on the same device cannot protect against device failure.") } };
        configuration.Children.Add(backupPanel);
        copyFolder.Click += async (_, _) => await PickAsync(destination);
        pickBackup.Click += async (_, _) => await PickAsync(backup);
        foreach (var field in new[] { destination, backup, folderRule, nameRule })
            field.TextChanging += (_, _) => InvalidatePlan();
        destinationArchive.SelectionChanged += (_, _) => InvalidatePlan();
        void ChangeAction()
        {
            if (operation.SelectedIndex < 0) return;
            var copy = Choice.Kind is ArchiveOperationKind.Copy or ArchiveOperationKind.EmbeddedJpegCopy;
            copyPanel.IsVisible = copy;
            rules.IsVisible = copy || !Publishing;
            other.IsVisible = Choice.Other;
            effect.Text = Choice.Effect;
            if (Choice.Kind == ArchiveOperationKind.Relocate && !Choice.Other)
                folderRule.Text = Path.GetDirectoryName(selection[0].Path)?.Replace('\\', '/') ?? "";
            else folderRule.Text = "{year}/{month}";
            InvalidatePlan();
        }
        operation.SelectionChanged += (_, _) => ChangeAction();
        ChangeAction();
        prepare.Click += async (_, _) => await PrepareAsync();
        configuration.IsEnabled = prepare.IsEnabled = false;
        var scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = configuration };
        navigation.RowDefinitions = new RowDefinitions("*,Auto");
        navigation.RowSpacing = 8;
        navigation.Children.AddRange([scroll, prepare]);
        Grid.SetRow(prepare, 1);
    }

    private void BuildFields()
    {
        var options = new WrapPanel { ItemSpacing = 12, LineSpacing = 4 };
        foreach (var field in Enum.GetValues<PortableFields>().Where(f => f is not (PortableFields.None or PortableFields.All)))
        {
            var check = new CheckBox { Content = field.ToString(), IsChecked = true };
            fields.Add(field, check);
            options.Children.Add(check);
            check.IsCheckedChanged += (_, _) => { InvalidatePlan(); ShowFields(); };
        }
        foreach (var field in new[] { PortableFields.Headline, PortableFields.Creators, PortableFields.Credit })
        {
            var check = new CheckBox { Content = field == PortableFields.Creators ? "Replace conflicting creator sequence" : $"Replace conflicting {field.ToString().ToLowerInvariant()}" };
            replacements.Add(field, check);
            check.IsCheckedChanged += (_, _) => InvalidatePlan();
        }
        publishPeople.IsCheckedChanged += (_, _) => { InvalidatePlan(); ShowFields(); };
        publishEvents.IsCheckedChanged += (_, _) => { InvalidatePlan(); ShowFields(); };
        var conflicts = new StackPanel { Spacing = 4 };
        conflicts.Children.AddRange(replacements.Values);
        configuration.Children.AddRange([Label("Choose confirmed private fields. Blank values are omitted."), options, values,
            publishPeople, publishEvents, new Expander { Header = "Replace conflicting values", Content = conflicts, HorizontalAlignment = HorizontalAlignment.Stretch }]);
    }

    private async Task PickAsync(TextBox field)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        var items = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions {
            Title = field == backup ? "Choose separate backup folder" : "Choose copy destination" });
        if (!disposed && items.FirstOrDefault()?.TryGetLocalPath() is { } path) field.Text = path;
    }

    private void InvalidatePlan()
    {
        inspection?.Cancel();
        approval.IsChecked = approval.IsEnabled = execute.IsEnabled = restore.IsVisible = false;
        approval.IsVisible = execute.IsVisible = true;
        restoreApproval.IsChecked = restoreApproval.IsVisible = false;
        inspected = [];
        preview.Text = "";
        evidence.Text = "";
        if (!Recovery && ready) status.Text = "Preview the current choices before approving.";
    }

    private void ShowFields()
    {
        var rows = new List<string>();
        var matches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var photo in selection)
        {
            if (!metadata.TryGetValue(photo.Id, out var data)) continue;
            if (data.Review is not { Rejected: false } r || r.Revision != photo.Revision)
            {
                rows.Add($"{photo.Name} · Save a current private review before publishing.");
                continue;
            }
            var text = new List<string> { photo.Name };
            void Add(PortableFields field, string? value)
            {
                if (fields[field].IsChecked != true || string.IsNullOrWhiteSpace(value)) return;
                text.Add($"{field} · {value}");
                if (field is PortableFields.Title or PortableFields.Description or PortableFields.Headline or PortableFields.Keywords)
                    foreach (var name in data.People.Concat(data.Events).Where(n => value.Contains(n, StringComparison.OrdinalIgnoreCase))) matches.Add(name);
            }
            Add(PortableFields.Title, r.Title);
            Add(PortableFields.Description, r.Description);
            Add(PortableFields.Keywords, string.Join(", ", r.Keywords));
            Add(PortableFields.Headline, r.Headline);
            Add(PortableFields.Rights, r.Rights);
            Add(PortableFields.Creators, string.Join(" / ", r.Creators ?? []));
            Add(PortableFields.Credit, r.Credit);
            if (publishPeople.IsChecked == true) text.Add("People · " + string.Join(", ", data.People));
            if (publishEvents.IsChecked == true) text.Add("Events · " + string.Join(", ", data.Events));
            rows.Add(string.Join("\n", text));
        }
        values.Text = string.Join("\n\n", rows);
        warning.Text = "Reviewed text can contain names even with both name options off. Check the actual text.";
        if (matches.Count > 0)
            warning.Text += $"\nCheck names in reviewed text · {string.Join(", ", matches.Take(5))}. This check can miss names.";
    }

    public async Task OpenAsync()
    {
        if (Busy || disposed || ready) return;
        if (Recovery)
        {
            InvalidatePlan();
            await RunAsync(token => RefreshAsync(null, token));
            return;
        }
        await RunAsync(async token =>
        {
            var photo = selection[0];
            try
            {
                var bytes = await new MapThumbnails(store).Read(new(photo.Row, photo.Id, photo.SourceId, photo.Name, photo.Path, ""), token, 160);
                token.ThrowIfCancellationRequested();
                using var stream = new MemoryStream(bytes);
                thumbnail.Source = new Bitmap(stream);
            }
            catch (Exception e) when (IsReadError(e)) { thumbnail.IsVisible = false; }
            if (Publishing)
            {
                var data = await Task.Run(() => selection.ToDictionary(p => p.Id, p =>
                    (store.ReadReviewedDescription(p.Id), store.ReadMetadata(p.Id),
                    store.ConfirmedPeople(p.Id).Select(n => n.Name).ToArray(), store.ConfirmedEventNames(p.Id).ToArray())), token);
                token.ThrowIfCancellationRequested();
                foreach (var pair in data) metadata.Add(pair.Key, pair.Value);
                ShowFields();
            }
            else if (!Batch)
            {
                archives = await Task.Run(() => store.Sources().Where(s => s.Id != selection[0].SourceId).ToArray(), token);
                token.ThrowIfCancellationRequested();
                destinationArchive.ItemsSource = archives.Select(s => s.Name).ToArray();
                if (archives.Length == 0)
                {
                    choices.RemoveAt(2);
                    operation.ItemsSource = choices.Select(c => c.Label).ToArray();
                    operation.SelectedIndex = 0;
                }
            }
            ready = true;
            status.Text = "Choose the settings and preview the exact changes. Previewing saves a draft.";
        });
    }

    private async Task RunAsync(Func<CancellationToken, Task> work)
    {
        if (Busy || disposed) return;
        running = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var token = running.Token;
        configuration.IsEnabled = prepare.IsEnabled = navigation.IsEnabled = plans.IsEnabled = details.IsEnabled = approval.IsEnabled = restoreApproval.IsEnabled = false;
        execute.IsEnabled = restore.IsEnabled = false;
        cancel.IsEnabled = true;
        try { await work(token); }
        catch (OperationCanceledException) { if (!disposed) status.Text = "Cancelled. Check Review and recovery for saved plans."; }
        catch (Exception e) when (IsReadError(e))
        {
            if (!disposed) status.Text = e is InventoryPolicyException ? e.Message : "Could not complete the operation. Check the source, backup and destination in Review and recovery.";
        }
        finally
        {
            running.Dispose();
            running = null;
            if (!disposed)
            {
                configuration.IsEnabled = prepare.IsEnabled = ready;
                navigation.IsEnabled = plans.IsEnabled = details.IsEnabled = true;
                cancel.IsEnabled = false;
                EnableActions();
            }
        }
    }

    private static bool IsReadError(Exception e) => e is InventoryPolicyException or IOException or UnauthorizedAccessException
        or ArgumentException or Microsoft.Data.Sqlite.SqliteException or System.ComponentModel.Win32Exception or System.Xml.XmlException;

    private async Task PrepareAsync()
    {
        InvalidatePlan();
        existing.Clear();
        if (string.IsNullOrWhiteSpace(backup.Text)) { status.Text = "Choose a separate backup folder."; return; }
        var choice = Choice;
        if (choice.Other && destinationArchive.SelectedIndex < 0) { status.Text = "Choose a registered archive."; return; }
        var output = choice.Other ? archives[destinationArchive.SelectedIndex].BoundPath : choice.Kind == ArchiveOperationKind.Relocate ? null : destination.Text;
        if (choice.Kind is (ArchiveOperationKind.Copy or ArchiveOperationKind.EmbeddedJpegCopy) && string.IsNullOrWhiteSpace(output))
        { status.Text = "Choose a separate copy destination."; return; }
        var rule = new OrganisationRule(folderRule.Text ?? "", nameRule.Text ?? "");
        var backupPath = backup.Text;
        var people = publishPeople.IsChecked == true;
        var events = publishEvents.IsChecked == true;
        var selected = fields.Where(c => c.Value.IsChecked == true).Aggregate(PortableFields.None, (value, c) => value | c.Key);
        var replace = replacements.Where(c => c.Value.IsChecked == true).Aggregate(PortableFields.None, (value, c) => value | c.Key) & selected;
        await RunAsync(async token =>
        {
            var created = new List<ArchiveOperationRecord>();
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var photo in selection)
            {
                status.Text = $"Checking {photo.Name} · {created.Count + 1} of {selection.Count}";
                try
                {
                    var plan = await Task.Run(() => service.Preview(photo.Id, choice.Kind, backupPath, output, rule,
                        people, events, token, reserved, selected, replace), token);
                    token.ThrowIfCancellationRequested();
                    if (Publishing && plan.ReviewVersion != metadata[photo.Id].Review?.Version)
                        throw new InventoryPolicyException("The private review changed. Reopen Publish metadata to check the current values.");
                    created.Add(new(plan, ArchiveOperationState.Draft, null));
                    if (Publishing) existing[plan.Id] = ObservedValues(metadata[photo.Id].Observed, plan.Fields);
                }
                catch (Exception e) when (IsReadError(e))
                {
                    preview.Text = $"{photo.Name}\n{(e is InventoryPolicyException ? e.Message : "Check file access, metadata compatibility and available folders.")}\n\n" +
                        (Publishing ? ObservedValues(metadata[photo.Id].Observed, selected) : "") +
                        (created.Count == 0 ? "" : $"\n{created.Count} earlier drafts remain in Review and recovery. No files changed.");
                    status.Text = "Preview stopped. Resolve the issue and preview again.";
                    return;
                }
            }
            await InspectAsync(created.ToArray(), token);
            status.Text = $"{created.Count} saved {(Batch ? "plans" : "plan")}. Review every destination, backup and proposed value.";
        });
    }

    private static string ObservedValues(MetadataRecord? record, PortableFields fields)
    {
        if (record is null) return "";
        var rows = record.Assertions.Where(a => (fields & (a.Field switch
        {
            "title" => PortableFields.Title, "description" or "caption" => PortableFields.Description,
            "keyword" => PortableFields.Keywords, "rights" => PortableFields.Rights, "headline" => PortableFields.Headline,
            "creator" or "artist" => PortableFields.Creators, "attribution" => PortableFields.Credit, _ => PortableFields.None
        })) != 0).Select(a => $"{a.Field} · {a.Value}");
        return (rows.Any() ? "Existing observations\n" + string.Join("\n", rows) + "\n" : "") +
            (record.Conflicts.Count == 0 ? "" : "Conflicts · " + string.Join(", ", record.Conflicts) + "\n");
    }

    private async Task RefreshAsync(Guid? id, CancellationToken token)
    {
        var rows = await Task.Run(() => store.ArchiveOperations(page).Select(r => new SavedPlan(r)).ToArray(), token);
        token.ThrowIfCancellationRequested();
        if (rows.Length == 0 && page > 0) { page -= 100; return; }
        previous.IsEnabled = page > 0;
        next.IsEnabled = rows.Length == 100;
        selecting = true;
        plans.ItemsSource = rows;
        plans.SelectedItem = rows.FirstOrDefault(p => p.Record.Plan.Id == id) ?? rows.FirstOrDefault();
        selecting = false;
        status.Text = rows.Length == 0 ? "No saved plans yet. Choose a photograph to preview publication or file organisation." :
            "Select a plan to inspect its paths, status and recovery options.";
        await InspectAsync();
    }

    private async Task InspectAsync()
    {
        if (disposed) return;
        var selected = Recovery ? plans.SelectedItems!.OfType<SavedPlan>().Select(p => p.Record).ToArray() : inspected;
        InvalidatePlan();
        if (selected.Length == 0) return;
        inspection?.Dispose();
        inspection = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        await InspectAsync(selected, inspection.Token);
    }

    private async Task InspectAsync(ArchiveOperationRecord[] selected, CancellationToken token)
    {
        var technical = details.IsChecked == true;
        try
        {
            var observations = new Dictionary<Guid, string>(existing);
            var results = await Task.Run(() => selected.Select(r => ReadPlan(r, technical, observations, token)).ToArray(), token);
            token.ThrowIfCancellationRequested();
            inspected = results.Select(r => r.Record).ToArray();
            preview.Text = string.Join("\n\n————————\n\n", results.Select(r => r.Text));
            var files = results.Sum(r => r.Record.Plan.Files.Count);
            evidence.Text = $"{selected.Length} {(selected.Length == 1 ? "plan" : "plans")} · {files} {(files == 1 ? "source file" : "source files including companions")}";
            canRestore = results.Length == 1 && results[0].Restore;
            EnableActions();
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (IsReadError(e))
        {
            if (!token.IsCancellationRequested) status.Text = "Plan unavailable. Refresh and inspect the saved evidence before continuing.";
        }
    }


    private void EnableActions()
    {
        if (Busy || inspected.Length == 0) return;
        var canRun = inspected.All(r => r.State is ArchiveOperationState.Draft or ArchiveOperationState.Approved or ArchiveOperationState.Attention or ArchiveOperationState.Running)
            && (inspected.Length == 1 || inspected.All(r => r.Plan.Kind is ArchiveOperationKind.Copy or ArchiveOperationKind.Sidecar or ArchiveOperationKind.EmbeddedJpegCopy));
        execute.Content = inspected.Any(r => r.State is ArchiveOperationState.Attention or ArchiveOperationState.Running)
            ? "Resume approved operation" : inspected.Length > 1 ? "Execute approved plans" : "Execute approved plan";
        restore.Content = inspected[0].Plan.Kind == ArchiveOperationKind.Sidecar ? "Restore retained companion" : "Restore from verified backup";
        restoreApproval.IsVisible = restoreApproval.IsEnabled = restore.IsEnabled = restore.IsVisible = canRestore;
        execute.IsVisible = execute.IsEnabled = canRun;
        approval.IsVisible = approval.IsEnabled = canRun;
    }

    private (ArchiveOperationRecord Record, string Text, bool Restore) ReadPlan(ArchiveOperationRecord selected, bool technical, Dictionary<Guid, string> observations, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var r = store.ReadOperation(selected.Plan.Id);
        var plan = r.Plan;
        var steps = store.OperationSteps(plan.Id);
        var originalMutation = plan.Kind is ArchiveOperationKind.EmbeddedJpegReplace or ArchiveOperationKind.Relocate;
        var affected = r.State is ArchiveOperationState.Attention or ArchiveOperationState.Running;
        var recoverable = originalMutation
            ? r.State is ArchiveOperationState.Complete or ArchiveOperationState.Restoring ||
                affected && steps.Any(s => (s.Role is "replace-image" or "relocate") && s.StagingIdentity is not null)
            : affected && plan.RetainedSidecarPath is not null && steps.Any(s => s.Role == "retain" && s.StagingIdentity is not null);
        var verified = false;
        if (recoverable)
        {
            try { verified = service.HasVerifiedBackups(plan.Id, token); }
            catch (Exception e) when (IsReadError(e)) { verified = false; }
        }
        var text = new List<string> { $"{OperationLabel(plan)} · {StateLabel(r)}" };
        if (r.Issue is not null) text.Add(r.Issue);
        if (recoverable) text.Add(verified ? "Backup verified · restoration requires approval." : "Restoration unavailable. Check the missing or invalid backup.");
        text.Add(plan.Kind switch
        {
            ArchiveOperationKind.EmbeddedJpegReplace => "Changes the original JPEG packet after backup verification.",
            ArchiveOperationKind.Relocate => "Moves the original and any companion after backup verification.",
            ArchiveOperationKind.Sidecar when plan.RetainedSidecarPath is not null => "Updates the companion and retains its previous bytes. The original photograph stays unchanged.",
            ArchiveOperationKind.Sidecar => "Creates a separate XMP file. The original photograph stays unchanged.",
            _ => "Creates a new copy. The original stays in place."
        });
        if (plan.EmbeddedJpeg is { Resized: true } resized) text.Add($"The new JPEG packet expands. Output size {resized.OutputSize:N0} bytes.");
        foreach (var file in plan.Files)
        {
            text.Add($"{(file == plan.Files[0] ? "Original pathname" : "Companion pathname")}: {ArchivePaths.Resolve(plan.Original.Path, file.Source.Path)}");
            if (technical) text.Add("SHA-256 " + file.Digest);
        }
        foreach (var step in steps.Where(s => s.Role != "write-intent" || technical))
        {
            var root = step.Role == "backup" ? plan.Backup.Path : plan.Destination.Path;
            var label = step.Role switch
            {
                "backup" => "Backup", "retain" => "Retained companion", "sidecar" => "Metadata file",
                "embedded-copy" => "JPEG copy", "replace-image" => "Original JPEG", "write-intent" => "Original write intent",
                "relocate" => "New location", _ => "Organised copy"
            };
            text.Add($"{label} · {(step.Complete ? "verified at execution" : step.StagingPath is null ? "planned" : "staged")}\n{ArchivePaths.Resolve(root, step.Destination)}");
            if (!technical) continue;
            text.Add("SHA-256 " + step.Digest);
            if (step.StagingPath is not null) text.Add($"Journal path: {ArchivePaths.Resolve(step.Role == "relocate" ? plan.Original.Path : root, step.StagingPath)}");
        }
        if (technical) text.Add($"Plan {plan.Id} · Revision {plan.Revision} · Binding {plan.Binding} · Review {plan.ReviewVersion}");
        var packet = plan.EmbeddedJpeg?.Packet ?? plan.SidecarXml;
        if (packet is not null)
        {
            if (Recovery) text.Add("Review names in the text. Turning off structured names leaves reviewed wording intact.");
            text.Add($"Selected fields · {plan.Fields}\nConfirmed people · {string.Join(", ", plan.PublishedPeople)}\nConfirmed events · {string.Join(", ", plan.PublishedEvents)}");
            if (plan.ReplaceFields != PortableFields.None) text.Add($"Explicit conflict replacement · {plan.ReplaceFields}");
            if (observations.TryGetValue(plan.Id, out var observed)) text.Add(observed);
            using var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(packet));
            var parsed = XmpReader.Read(input);
            var portable = parsed.Tags.Where(t => t.Tag.ToLowerInvariant() is "title" or "description" or "subject" or "rights" or "headline" or "creator" or "credit" or "personinimage" or "event" or "events");
            text.Add("Final portable values\n" + string.Join("\n", portable.Select(t => $"{t.Tag}{(t.Language is null ? "" : $" ({t.Language})")} · {t.Raw}")));
            if (technical) text.Add("Exact proposed XMP:\n" + packet);
        }
        return (r, string.Join("\n", text), verified);
    }

    private async Task ApplyAsync(bool restoring)
    {
        if (Busy || inspected.Length == 0 || (restoring ? restoreApproval.IsChecked != true || !restore.IsEnabled : approval.IsChecked != true || !execute.IsEnabled))
        {
            status.Text = restoring ? "Review and explicitly approve restoration first." : "Review the exact plan and explicitly approve it first.";
            return;
        }
        var approved = inspected;
        approval.IsChecked = false;
        restoreApproval.IsChecked = false;
        var id = approved[0].Plan.Id;
        await RunAsync(async token =>
        {
            try
            {
                var published = new HashSet<Guid>();
                foreach (var record in approved)
                {
                    token.ThrowIfCancellationRequested();
                    var plan = record.Plan;
                    id = plan.Id;
                    var state = await Task.Run(() => store.ReadOperation(plan.Id).State, token);
                    if (state != record.State) throw new InventoryPolicyException("Operation status changed. Review and approve the current plan again.");
                    if (restoring)
                    {
                        await Task.Run(() =>
                        {
                            if (plan.Kind == ArchiveOperationKind.Sidecar) service.RestoreRetainedCompanion(plan.Id, token);
                            else service.RestoreOriginal(plan.Id, token);
                        }, token);
                        status.Text = "Original verified and restored.";
                        break;
                    }
                    if (plan.Kind == ArchiveOperationKind.Sidecar && published.Contains(plan.Source))
                    {
                        status.Text = "Waiting for metadata reindexing before the next photograph. Cancel to resume later.";
                        while (await Task.Run(() => store.Jobs(100).Any(j => j.SourceId == plan.Source && j.Kind == JobKind.Metadata && j.State < JobState.Completed), token))
                            await Task.Delay(500, token);
                    }
                    if (state == ArchiveOperationState.Draft) await Task.Run(() => store.ApproveOperation(plan.Id), token);
                    var progress = new Progress<int>(n => { if (!disposed && Busy) status.Text = $"Verified {n} steps for {Path.GetFileName(plan.Files[0].Source.Path)}"; });
                    await Task.Run(() => service.Execute(plan.Id, token, n => ((IProgress<int>)progress).Report(n)), token);
                    if (plan.Kind == ArchiveOperationKind.Sidecar) published.Add(plan.Source);
                }
                if (!restoring) status.Text = approved.Length > 1 ? $"{approved.Length} operations completed and verified." :
                    approved[0].Plan.Kind is ArchiveOperationKind.EmbeddedJpegReplace or ArchiveOperationKind.Relocate
                    ? "Original-file operation verified. Catalogue reconciled and reindex queued."
                    : "Operation completed and verified. Original photograph retained.";
            }
            finally
            {
                if (!disposed)
                {
                    var message = status.Text;
                    InvalidatePlan();
                    if (Recovery) await RefreshAsync(id, lifetime.Token);
                    else await InspectAsync(approved, lifetime.Token);
                    OperationsChanged?.Invoke();
                    status.Text = message;
                }
            }
        });
    }

    public void Dispose()
    {
        disposed = true;
        lifetime.Cancel();
        (thumbnail.Source as Bitmap)?.Dispose();
        thumbnail.Source = null;
        inspection?.Dispose();
        lifetime.Dispose();
    }
}
