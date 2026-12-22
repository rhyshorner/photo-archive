using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Management;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.Metadata;

namespace PhotoArchive.Desktop;

internal sealed class ArchiveManagementWindow : Window
{
    private sealed record SavedPlan(ArchiveOperationRecord Record)
    {
        public override string ToString() => $"{OperationLabel(Record.Plan.Kind)} · {Record.State} · {Record.Plan.Files[0].Source.Path} · {Record.Plan.CreatedAt:g}";
    }

    private static string OperationLabel(ArchiveOperationKind kind) => kind switch
    {
        ArchiveOperationKind.Sidecar => "XMP companion",
        ArchiveOperationKind.EmbeddedJpegCopy => "JPEG with embedded XMP",
        ArchiveOperationKind.EmbeddedJpegReplace => "Update original JPEG metadata",
        ArchiveOperationKind.Relocate => "Relocate original",
        ArchiveOperationKind.Copy => "Organised copy",
        _ => kind.ToString()
    };

    private sealed record ObservedValue(string Field, string Value, string Source)
    {
        public override string ToString() => $"{Field}: {(Value.Length > 120 ? Value[..120] + "…" : Value)} ({Source})";
    }

    public ArchiveManagementWindow(SqliteCatalogue store, PhotoHit? photograph = null, IReadOnlyList<PhotoHit>? selection = null)
    {
        Title = "Review and archive management"; Width = 1120; Height = 790; MinWidth = 700; MinHeight = 480;
        var service = new ArchiveOperationService(store, TimeProvider.System); var lifetime = new CancellationTokenSource(); CancellationTokenSource? running = null;
        var status = new TextBlock { Text = photograph is null ? "Choose a photograph in Photo explorer to prepare a new plan, or select a saved plan to inspect and recover it." : $"Selected photograph: {photograph.Name}. Review its information or choose Publish or Organise to preview an operation.", TextWrapping = TextWrapping.Wrap };
        var title = new TextBox { PlaceholderText = "Reviewed title" }; var description = new TextBox { PlaceholderText = "Reviewed description", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 100 };
        var rights = new TextBox { PlaceholderText = "Reviewed rights statement" };
        var headline = new TextBox { PlaceholderText = "Reviewed headline" };
        var creators = new TextBox { PlaceholderText = "Reviewed creators, one per line", AcceptsReturn = true, MinHeight = 64 };
        var credit = new TextBox { PlaceholderText = "Reviewed credit" };
        var alternatives = new ComboBox { PlaceholderText = "Select an observed value" };
        var useAlternative = new Button { Content = "Use selected observed value" };
        var observed = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 180 };
        var keywords = new TextBox { PlaceholderText = "Reviewed keywords, separated by commas" }; var useAi = new Button { Content = "Load AI suggestion for review" }; var useObserved = new Button { Content = "Load existing observed text" };
        var useDerived = new Button { Content = "Load current context-enriched description" }; var save = new Button { Content = "Confirm displayed description fields" }; var reject = new Button { Content = "Reject displayed suggestion" };
        var bulkRights = new Button { Content = $"Review shared attribution for {selection?.Count ?? 0} photos", IsVisible = selection is { Count: > 1 } };
        var overwriteReview = new CheckBox { Content = "Explicitly replace previous human review" }; var publishPeople = new CheckBox { Content = "Include human-confirmed names in publication" };
        var publishEvents = new CheckBox { Content = "Include confirmed event names in publication" };
        var fieldChoices = new (PortableFields Field, CheckBox Check)[] { (PortableFields.Title, new() { Content = "Title", IsChecked = true }), (PortableFields.Description, new() { Content = "Description", IsChecked = true }), (PortableFields.Keywords, new() { Content = "Keywords", IsChecked = true }), (PortableFields.Rights, new() { Content = "Rights", IsChecked = true }), (PortableFields.Headline, new() { Content = "Headline", IsChecked = true }), (PortableFields.Creators, new() { Content = "Creators", IsChecked = true }), (PortableFields.Credit, new() { Content = "Credit", IsChecked = true }) };
        var replacements = new (PortableFields Field, CheckBox Check)[] { (PortableFields.Headline, new() { Content = "Replace conflicting headline" }), (PortableFields.Creators, new() { Content = "Replace conflicting creator sequence" }), (PortableFields.Credit, new() { Content = "Replace conflicting credit" }) };
        var backup = new TextBox { PlaceholderText = "Choose separate backup folder", IsReadOnly = true, Text = WorkspacePreferences.Active.DefaultBackup }; var pickBackup = new Button { Content = "Choose backup folder" };
        var destination = new TextBox { PlaceholderText = "Choose separate copy destination", IsReadOnly = true }; var pickDestination = new Button { Content = "Choose copy destination" };
        var folderRule = new TextBox { Text = "{year}/{month}", PlaceholderText = "Relative folder template" }; var nameRule = new TextBox { Text = "{name}{ext}", PlaceholderText = "Filename template" };
        var sidecar = new Button { Content = selection is { Count: > 1 } ? $"Preview XMP for {selection.Count} reviewed photos" : "Preview XMP publication / merge" }; var copy = new Button { Content = selection is { Count: > 1 } ? $"Preview {selection.Count} organised copies" : "Preview organised copy" };
        var embeddedCopy = new Button { Content = "Preview JPEG copy with embedded XMP" };
        var replaceOriginal = new Button { Content = "Preview original JPEG metadata update", IsVisible = selection is not { Count: > 1 } };
        var relocate = new Button { Content = "Preview original relocation within archive", IsVisible = selection is not { Count: > 1 } };
        var otherArchives = photograph is null ? [] : store.Sources().Where(s => s.Id != photograph.SourceId).ToArray();
        var destinationArchive = new ComboBox { ItemsSource = otherArchives.Select(s => s.Name).ToArray(), SelectedIndex = -1,
            PlaceholderText = "Choose another registered archive", IsVisible = relocate.IsVisible && otherArchives.Length > 0 };
        Avalonia.Automation.AutomationProperties.SetName(destinationArchive, "Relocation destination archive");
        var relocateBetween = new Button { Content = "Preview relocation to selected archive", IsVisible = destinationArchive.IsVisible, IsEnabled = false };
        destinationArchive.SelectionChanged += (_, _) => relocateBetween.IsEnabled = destinationArchive.SelectedIndex >= 0;
        var plans = new ListBox { SelectionMode = SelectionMode.Multiple }; var preview = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 65 };
        var details = new CheckBox { Content = "Show exact checksums and XMP packet" };
        var approval = new CheckBox { Content = new TextBlock { Text = "I approve this exact saved plan, backup and destinations", TextWrapping = TextWrapping.Wrap } };
        Avalonia.Automation.AutomationProperties.SetName(approval, "I approve this exact saved plan, backup and destinations"); var execute = new Button { Content = "Approve and execute / resume", IsEnabled = false };
        var restore = new Button { Content = "Restore retained original companion", IsEnabled = false };
        var cancel = new Button { Content = "Cancel current execution", IsEnabled = false }; var refresh = new Button { Content = "Refresh saved plans" };
        foreach (var field in new[] { title, description, keywords, rights, headline, creators, credit, backup, destination, folderRule, nameRule })
            Avalonia.Automation.AutomationProperties.SetName(field, field.PlaceholderText ?? "Review field");
        Avalonia.Automation.AutomationProperties.SetName(observed, "Current observed metadata values");
        Avalonia.Automation.AutomationProperties.SetName(alternatives, "Observed metadata alternatives");
        Avalonia.Automation.AutomationProperties.SetName(plans, "Saved operation plans");
        Avalonia.Automation.AutomationProperties.SetName(preview, "Exact proposed operation");
        var imageName = new TextBlock { Text = photograph?.Name ?? "Saved operation plans", FontSize = 20 };
        ReviewedDescription? reviewed = null; bool busy = false; bool selectingPlans = false; string provenance = "manual text review";
        async Task Safe(Func<CancellationToken, Task> work)
        {
            if (busy || lifetime.IsCancellationRequested) return; busy = true; running = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); var token = running.Token; cancel.IsEnabled = true;
            try { await work(token); }
            catch (OperationCanceledException) { if (!lifetime.IsCancellationRequested) status.Text = "Cancelled. Saved plans and verified files remain available for recovery."; }
            catch (Exception e) when (e is InventoryPolicyException or IOException or UnauthorizedAccessException or ArgumentException or Microsoft.Data.Sqlite.SqliteException or System.ComponentModel.Win32Exception)
            { if (!lifetime.IsCancellationRequested) status.Text = e is InventoryPolicyException ? e.Message : "Operation could not complete. Inspect the saved journal and correct the source, backup or destination issue before resuming."; }
            finally { busy = false; cancel.IsEnabled = false; running.Dispose(); running = null; }
        }
        async Task Pick(TextBox field)
        {
            var items = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = field.PlaceholderText ?? "Select folder" });
            if (items.FirstOrDefault()?.TryGetLocalPath() is { } path) field.Text = path;
        }
        pickBackup.Click += async (_, _) => await Pick(backup); pickDestination.Click += async (_, _) => await Pick(destination);
        void LoadReview(ReviewedDescription r) { title.Text = r.Title; description.Text = r.Description; keywords.Text = string.Join(", ", r.Keywords); rights.Text = r.Rights; headline.Text = r.Headline; creators.Text = string.Join("\n", r.Creators ?? []); credit.Text = r.Credit; reviewed = r; provenance = r.Provenance; }
        async Task Refresh(Guid? select = null)
        {
            var list = await Task.Run(store.ArchiveOperations, lifetime.Token); if (lifetime.IsCancellationRequested) return;
            var rows = list.Select(p => new SavedPlan(p)).ToArray(); plans.ItemsSource = rows; plans.SelectedItem = rows.FirstOrDefault(p => p.Record.Plan.Id == select) ?? rows.FirstOrDefault();
        }
        void ShowPlan()
        {
            approval.IsChecked = false; execute.IsEnabled = restore.IsEnabled = false;
            var selected = plans.SelectedItems!.OfType<SavedPlan>().ToArray(); if(selected.Length==0){preview.Text="";return;}
            var texts = new List<string>(); var eligible=true;
            foreach(var entry in selected)
            {
            var r = store.ReadOperation(entry.Record.Plan.Id); var plan = r.Plan;
            var stepRows = store.OperationSteps(plan.Id);
            var packet = plan.EmbeddedJpeg?.Packet ?? plan.SidecarXml;
            var originalMutation = plan.Kind is ArchiveOperationKind.EmbeddedJpegReplace or ArchiveOperationKind.Relocate;
            var summary = $"{OperationLabel(plan.Kind)} · {r.State}\n{r.Issue}\nOriginal pathname: {ArchivePaths.Resolve(plan.Original.Path, plan.Files[0].Source.Path)}\n";
            if (originalMutation) summary += "Changes the original archive after independent backup verification. Restoration returns the verified original bytes/path.\n";
            if (plan.EmbeddedJpeg is { Resized: true } resized) summary += $"Standard XMP packet expands within the qualified JPEG copy profile; output size {resized.OutputSize:N0} bytes.\n";
            summary += string.Join("\n", stepRows.Where(step => step.Role != "write-intent" || details.IsChecked == true).Select(step =>
            {
                var root = step.Role == "backup" ? plan.Backup.Path : plan.Destination.Path;
                var label = step.Role switch { "backup" => "Independent backup", "retain" => "Retained prior companion", "sidecar" => "XMP companion", "embedded-copy" => "New JPEG with embedded XMP", "replace-image" => "Update original JPEG packet", "write-intent" => "Durable original write intent", "relocate" => "Relocate verified original file", _ => "Organised copy" };
                var journalRoot = step.Role == "relocate" ? plan.Original.Path : root;
                return $"{label} · {(step.Complete ? "verified" : step.StagingPath is null ? "pending" : "staged")}\n{ArchivePaths.Resolve(root, step.Destination)}" + (details.IsChecked == true ? $"\nSHA-256 {step.Digest}" + (step.StagingPath is null ? "" : $"\nJournal path: {ArchivePaths.Resolve(journalRoot, step.StagingPath)}") : "");
            }));
            if (packet is not null)
            {
                if (details.IsChecked == true) summary += "\n\nExact proposed XMP:\n" + packet;
                else
                {
                    using var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(packet));
                    var parsed = XmpReader.Read(input);
                    var portable = parsed.Tags.Where(t => t.Tag.ToLowerInvariant() is "title" or "description" or "subject" or "rights" or "headline" or "creator" or "credit" or "personinimage" or "event" or "events");
                    summary += "\n\nFinal portable values\n" + string.Join("\n", portable.Select(t => $"{t.Tag}{(t.Language is null ? "" : $" ({t.Language})")}: {t.Raw}"));
                    if (plan.ReplaceFields != PortableFields.None) summary += $"\nExplicit conflict replacement: {plan.ReplaceFields}";
                }
            }
            texts.Add(summary);
            eligible &= r.State is not (ArchiveOperationState.Complete or ArchiveOperationState.RolledBack or ArchiveOperationState.Restoring) && (!originalMutation || selected.Length == 1);
            restore.Content = originalMutation ? "Restore original bytes / pathname" : "Restore retained original companion";
            restore.IsEnabled = selected.Length == 1 && (originalMutation
                ? r.State is ArchiveOperationState.Complete or ArchiveOperationState.Restoring || (r.State is ArchiveOperationState.Attention or ArchiveOperationState.Running) && stepRows.Any(s => (s.Role is "replace-image" or "relocate") && s.StagingIdentity is not null)
                : plan.RetainedSidecarPath is not null && r.State is ArchiveOperationState.Attention or ArchiveOperationState.Running);
            }
            preview.Text=string.Join("\n\n----------------\n\n",texts); execute.IsEnabled=eligible;
        }
        plans.SelectionChanged += (_, _) => { if (selectingPlans) return; try { ShowPlan(); } catch (Exception e) when (e is InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException) { status.Text = "Refresh the operation list."; } };
        details.IsCheckedChanged += (_, _) => { try { ShowPlan(); } catch (Exception e) when (e is InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException) { status.Text = "Refresh the operation list."; } };
        useAi.Click += async (_, _) => await Safe(async token =>
        {
            if (photograph is not { } h) return; var suggestion = await Task.Run(() => store.ReadDescription(h.Id), token);
            if (suggestion is not { Current: true, Suspicious: false, ValidatedOutput: { } output }) { status.Text = "No current validated AI suggestion."; return; }
            var value = DescriptionContract.Validate(output).Description; if (value is null) return;
            title.Text = value.Title; description.Text = value.DetailedDescription ?? value.ShortDescription; keywords.Text = string.Join(", ", value.Keywords ?? []); provenance = "human review of AI suggestion";
        });
        useDerived.Click += async (_, _) => await Safe(async token => { if (photograph is not { } h) return; var derived = await Task.Run(() => store.ReadIdentityDescription(h.Id), token); if (derived is not { Current: true } value) { status.Text = "Create a current people- or event-enriched description first."; return; } description.Text = value.Description.Text; provenance = "human review of derived description"; });
        void ApplyObserved(ObservedValue value)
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
        useAlternative.Click += (_, _) => { if (alternatives.SelectedItem is ObservedValue value) ApplyObserved(value); };
        useObserved.Click += (_, _) =>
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
        };
        async Task Save(bool rejected, CancellationToken token)
        {
            if (photograph is not { } h) return;
            if (reviewed is not null && overwriteReview.IsChecked != true) { status.Text = "Check explicit replacement before changing a saved human decision."; return; }
            var data = new ReviewedDescription(h.Id, h.Revision, reviewed?.Version ?? 0, title.Text, description.Text, (keywords.Text ?? "").Split(','), provenance, DateTimeOffset.UtcNow, rejected, rights.Text, headline.Text, (creators.Text ?? "").Split('\n'), credit.Text);
            reviewed = await Task.Run(() => store.SaveReviewedDescription(data), token); overwriteReview.IsChecked = false; status.Text = rejected ? "Rejection saved privately." : "Confirmed fields saved privately. Preview publication separately.";
        }
        bulkRights.Click += async (_, _) => await Safe(async token =>
        {
            if (selection is not { Count: > 1 }) return;
            var statement = rights.Text; var authorNames = (creators.Text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); var sharedCredit = credit.Text;
            if (string.IsNullOrWhiteSpace(statement) && string.IsNullOrWhiteSpace(sharedCredit) && authorNames.Length == 0) { status.Text = "Enter at least one shared attribution field."; return; }
            var prior = await Task.Run(() => selection.Select(p => (Photo: p, Review: store.ReadReviewedDescription(p.Id))).ToArray(), token);
            var confirmation = new Window { Title = "Review shared attribution", Width = 720, Height = 500, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var confirm = new Button { Content = "Confirm shared fields", IsDefault = true };
            var dismiss = new Button { Content = "Cancel", IsCancel = true };
            var previewText = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                Text = $"Shared rights: {statement}\nShared creators: {string.Join(", ", authorNames)}\nShared credit: {sharedCredit}\n\n" +
                    string.Join("\n\n", prior.Select(p => $"{p.Photo.Name}\nExisting rights: {p.Review?.Rights}\nCreators: {string.Join(", ", p.Review?.Creators ?? [])}\nCredit: {p.Review?.Credit}")) };
            confirm.Click += (_, _) => confirmation.Close(true); dismiss.Click += (_, _) => confirmation.Close(false);
            confirmation.Content = new Grid { Margin = new Thickness(16), RowDefinitions = new RowDefinitions("Auto,*,Auto"), Children = {
                new TextBlock { Text = "Fill shared fields that are unset or already match. Differing human decisions stop the entire batch.", TextWrapping = TextWrapping.Wrap },
                previewText, new WrapPanel { Children = { confirm, dismiss } } } };
            var grid = (Grid)confirmation.Content; Grid.SetRow(previewText, 1); Grid.SetRow(grid.Children[2], 2);
            if (!await confirmation.ShowDialog<bool>(this)) return;
            var choices = prior.Select(p => (p.Photo.Id, p.Photo.Revision, p.Review?.Version ?? 0)).ToArray();
            var saved = await Task.Run(() => store.ConfirmSharedAttributionReviews(choices, statement, authorNames, sharedCredit), token);
            if (photograph is { } h && saved.FirstOrDefault(r => r.Photograph == h.Id) is { } first) LoadReview(first);
            status.Text = $"Shared attribution confirmed for {saved.Count} photographs.";
        });
        save.Click += async (_, _) => await Safe(token => Save(false, token)); reject.Click += async (_, _) => await Safe(token => Save(true, token));
        async Task Preview(ArchiveOperationKind kind, CancellationToken token, string? relocationDestination = null)
        {
            if (photograph is not { } h || string.IsNullOrWhiteSpace(backup.Text)) { status.Text = "Choose a photograph and separate backup folder."; return; }
            var backupPath = backup.Text; var dest = destination.Text; var rule = new OrganisationRule(folderRule.Text ?? "", nameRule.Text ?? "");
            var people = publishPeople.IsChecked == true; var events = publishEvents.IsChecked == true;
            var fields = fieldChoices.Where(c => c.Check.IsChecked == true).Aggregate(PortableFields.None, (value, c) => value | c.Field);
            var replace = replacements.Where(c => c.Check.IsChecked == true).Aggregate(PortableFields.None, (value, c) => value | c.Field) & fields;
            status.Text = "Reading original and companion stamps and hashes for the plan…";
            var requested = selection is { Count: > 1 } ? selection : new[]{h};
            var created=new List<Guid>(); var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach(var photo in requested)
                {
                    var plan=await Task.Run(()=>service.Preview(photo.Id,kind,backupPath,kind == ArchiveOperationKind.Relocate ? relocationDestination : dest,rule,people,events,token,reserved,fields,replace),token);
                    created.Add(plan.Id);
                }
                status.Text=$"{created.Count} saved previews ready. Review every exact destination and backup before approving.";
            }
            finally
            {
                if(!lifetime.IsCancellationRequested){await Refresh(created.FirstOrDefault());if(created.Count>0){
                    var rows = ((IEnumerable<SavedPlan>)plans.ItemsSource!).ToList();
                    foreach (var id in created.Where(id => rows.All(r => r.Record.Plan.Id != id))) rows.Add(new(store.ReadOperation(id)));
                    selectingPlans = true;
                    try
                    {
                        plans.ItemsSource = rows;
                        plans.SelectedItems!.Clear();
                        foreach (var saved in rows.Where(s => created.Contains(s.Record.Plan.Id))) plans.SelectedItems.Add(saved);
                    }
                    finally { selectingPlans = false; }
                    ShowPlan();}}
            }
        }
        sidecar.Click += async (_, _) => await Safe(token => Preview(ArchiveOperationKind.Sidecar, token)); copy.Click += async (_, _) => await Safe(token => Preview(ArchiveOperationKind.Copy, token));
        embeddedCopy.Click += async (_, _) => await Safe(token => Preview(ArchiveOperationKind.EmbeddedJpegCopy, token));
        replaceOriginal.Click += async (_, _) => await Safe(token => Preview(ArchiveOperationKind.EmbeddedJpegReplace, token));
        relocate.Click += async (_, _) => await Safe(token => Preview(ArchiveOperationKind.Relocate, token));
        relocateBetween.Click += async (_, _) => await Safe(token => Preview(ArchiveOperationKind.Relocate, token, otherArchives[destinationArchive.SelectedIndex].BoundPath));
        execute.Click += async (_, _) => await Safe(async token =>
        {
            var selected=plans.SelectedItems!.OfType<SavedPlan>().ToArray();
            if(selected.Length==0 || approval.IsChecked!=true){status.Text="Review and explicitly approve the selected saved plans.";return;}
            var ids=selected.Select(p=>p.Record.Plan.Id).ToArray();
            var publishedSources = new HashSet<Guid>();
            foreach(var id in ids)
            {
                token.ThrowIfCancellationRequested();var current=await Task.Run(()=>store.ReadOperation(id),token);
                if (current.Plan.Kind == ArchiveOperationKind.Sidecar && publishedSources.Contains(current.Plan.Source))
                {
                    status.Text = "Waiting for the previous photograph's metadata reindex. Cancel to resume remaining saved plans later.";
                    while (await Task.Run(() => store.Jobs(100).Any(j => j.SourceId == current.Plan.Source && j.Kind == JobKind.Metadata && j.State < JobState.Completed), token))
                        await Task.Delay(500, token);
                }
                if(current.State==ArchiveOperationState.Draft)await Task.Run(()=>store.ApproveOperation(id),token);
                var progress=new Progress<int>(n=>{if(!lifetime.IsCancellationRequested)status.Text=$"Verified {n} operation steps?";});
                try{await Task.Run(()=>service.Execute(id,token,n=>((IProgress<int>)progress).Report(n)),token);if (current.Plan.Kind == ArchiveOperationKind.Sidecar) publishedSources.Add(current.Plan.Source); status.Text=current.Plan.Kind is ArchiveOperationKind.EmbeddedJpegReplace or ArchiveOperationKind.Relocate ? "Original-file operation verified. Catalogue reconciled and reindex queued." : "Operation completed and verified. Originals retained.";}
                catch{if(!lifetime.IsCancellationRequested)await Refresh(id);throw;}
            }
            if(!lifetime.IsCancellationRequested)await Refresh(ids[^1]);
        });
        restore.Click += async (_, _) => await Safe(async token =>
        {
            if (plans.SelectedItems!.Count != 1 || plans.SelectedItem is not SavedPlan selected || approval.IsChecked != true) { status.Text = "Review the saved backup and explicitly approve restoration."; return; }
            var plan = selected.Record.Plan;
            try
            {
                if (plan.Kind is ArchiveOperationKind.EmbeddedJpegReplace or ArchiveOperationKind.Relocate) await Task.Run(() => service.RestoreOriginal(plan.Id, token), token);
                else await Task.Run(() => service.RestoreRetainedCompanion(plan.Id, token), token);
                status.Text = "Original verified and restored; prepare a fresh plan if needed.";
            }
            finally { if (!lifetime.IsCancellationRequested) await Refresh(plan.Id); }
        });
        refresh.Click += async (_, _) => await Safe(_ => Refresh()); cancel.Click += (_, _) => running?.Cancel();
        Control Labelled(string label, Control field) => new StackPanel { Spacing = 3, Children = { new TextBlock { Text = label, FontWeight = FontWeight.SemiBold }, field } };
        ScrollViewer Section(params Control[] controls)
        {
            var panel = new StackPanel { Margin = new Thickness(4, 8, 12, 8), Spacing = 8 };
            panel.Children.AddRange(controls);
            return new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = panel };
        }
        var reviewTab = new TabItem { Header = "Review", Content = Section(useObserved, useAi, useDerived,
            Labelled("Current observed values", observed), alternatives, useAlternative, Labelled("Title", title), Labelled("Description", description),
            Labelled("Keywords", keywords), Labelled("Rights statement", rights), Labelled("Headline", headline), Labelled("Creators", creators), Labelled("Credit", credit),
            overwriteReview, save, reject, bulkRights) };
        var publishFieldPanel = new WrapPanel();
        foreach (var (_, check) in fieldChoices) { check.Margin = new Thickness(0, 0, 12, 4); publishFieldPanel.Children.Add(check); }
        var replacementPanel = new StackPanel { Spacing = 4 }; replacementPanel.Children.AddRange(replacements.Select(c => c.Check));
        var publishTab = new TabItem { Header = "Publish", Content = Section(
            new TextBlock { Text = "Select which confirmed fields to publish. Blank fields are omitted.", TextWrapping = TextWrapping.Wrap },
            publishFieldPanel, publishPeople, publishEvents, new TextBlock { Text = "Explicit conflict resolution", FontWeight = FontWeight.SemiBold }, replacementPanel,
            new TextBlock { Text = "Compatible existing companions are preserved in verified backups and retained files. Original photograph bytes are preserved.", TextWrapping = TextWrapping.Wrap },
            new Separator(), new TextBlock { Text = "Original JPEG update requires a compatible padded packet and an ordinary single-link file without companions or extra streams. It updates the original bytes using a journalled, verified stage and backup.", TextWrapping = TextWrapping.Wrap, IsVisible = replaceOriginal.IsVisible }) };
        var copyTab = new TabItem { Header = "Organise", Content = Section(
            Labelled("Copy destination", destination), pickDestination,
            new TextBlock { Text = "Templates: {year}, {month}, {date}, {name}, {ext}", TextWrapping = TextWrapping.Wrap },
            Labelled("Folder template", folderRule), Labelled("Filename template", nameRule),
            new Separator(), new TextBlock { Text = "JPEG copies can include reviewed XMP with a compatible existing packet. Some ordinary JPEGs can expand the packet. Uses the fields selected on Publish; original bytes remain unchanged.", TextWrapping = TextWrapping.Wrap },
            new Separator(), new TextBlock { Text = "Original relocation uses the templates relative to an existing folder in the registered archive. Verified backups include compatible companions.", TextWrapping = TextWrapping.Wrap, IsVisible = relocate.IsVisible },
            new TextBlock { Text = "Relocate between registered archives on the same NTFS volume with matching current bindings and successful inventories. Other storage combinations use organised copies.", TextWrapping = TextWrapping.Wrap, IsVisible = destinationArchive.IsVisible }, destinationArchive) };
        Control PreviewActions(Control fields, string label, params (string Name, Button Button)[] choices)
        {
            var available = choices.Where(choice => choice.Button.IsVisible).ToArray();
            var picker = new ComboBox { ItemsSource = available.Select(choice => choice.Name).ToArray(), SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
            Avalonia.Automation.AutomationProperties.SetName(picker, label);
            var actions = new StackPanel { Spacing = 5 };
            foreach (var choice in available)
            {
                var name = choice.Button.Content?.ToString() ?? choice.Name;
                Avalonia.Automation.AutomationProperties.SetName(choice.Button, name);
                choice.Button.Content = new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap };
                choice.Button.HorizontalAlignment = HorizontalAlignment.Stretch;
                actions.Children.Add(choice.Button);
            }
            void SelectAction()
            {
                for (var index = 0; index < available.Length; index++)
                    available[index].Button.IsVisible = index == picker.SelectedIndex;
            }
            picker.SelectionChanged += (_, _) => SelectAction();
            SelectAction();
            var footer = new StackPanel { Spacing = 5, Children = { new Separator(), new TextBlock { Text = label }, picker, actions } };
            var layout = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = 6, Children = { fields, footer } };
            Grid.SetRow(footer, 1);
            return layout;
        }
        var publicationFields = (Control)publishTab.Content!;
        publishTab.Content = null;
        publishTab.Content = PreviewActions(publicationFields, "Publication action",
            ("XMP companion", sidecar), ("Update original JPEG metadata", replaceOriginal));
        var organisationFields = (Control)copyTab.Content!;
        copyTab.Content = null;
        copyTab.Content = PreviewActions(organisationFields, "Organisation action",
            ("Organised copy", copy), ("JPEG copy with embedded XMP", embeddedCopy),
            ("Move within archive", relocate), ("Move to selected archive", relocateBetween));
        var tabs = new TabControl { ItemsSource = new[] { reviewTab, publishTab, copyTab }, SelectedIndex = 0 };
        var backupPanel = new StackPanel { Spacing = 5, Children = { Labelled("Independent backup folder", backup), pickBackup } };
        var left = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 8, IsVisible = photograph is not null, Children = { imageName, tabs, backupPanel } };
        Grid.SetRow(tabs, 1); Grid.SetRow(backupPanel, 2);
        foreach (var button in new[] { execute, restore, cancel }) button.Margin = new Thickness(0, 0, 5, 5);
        var right = new Grid { RowDefinitions = new RowDefinitions("Auto,110,*,Auto"), RowSpacing = 8, Children = {
            new WrapPanel { Children = { new TextBlock { Text = "Saved plans and recovery", FontSize = 20, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,8,4) }, refresh } }, plans,
            new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Children = { preview, details } },
            new StackPanel { Spacing = 4, Children = { approval, new WrapPanel { Children = { execute, restore, cancel } }, status } } } };
        Grid.SetRow(plans, 1); Grid.SetRow(right.Children[2], 2); Grid.SetRow(details, 1); Grid.SetRow(right.Children[3], 3);
        var grid = new Grid { Margin = new Thickness(16), ColumnDefinitions = new ColumnDefinitions(photograph is null ? "0,*" : "2*,3*"), ColumnSpacing = photograph is null ? 0 : 16, Children = { left, right } };
        Grid.SetColumn(grid.Children[1], 1); Content = grid;
        Opened += async (_, _) => await Safe(async token => { if (photograph is { } h) { var value = await Task.Run(() => store.ReadReviewedDescription(h.Id), token); if (value is not null) LoadReview(value);
            var record = await Task.Run(() => store.ReadMetadata(h.Id), token);
            observed.Text = record is null ? "No extracted metadata." :
                string.Join("\n", record.Assertions.Where(a => a.Field is "title" or "description" or "caption" or "keyword" or "rights" or "headline" or "creator" or "artist" or "attribution")
                    .Select(a => $"{a.Field}{(a.Language is null ? "" : $" ({a.Language})")}: {a.Value} [{string.Join(", ", record.Evidence.Where(e => a.EvidenceIds.Contains(e.Id)).Select(e => e.Origin + " " + e.Tag.Group).Distinct())}]")) +
                (record.Conflicts.Count == 0 ? "" : "\nConflicts: " + string.Join(", ", record.Conflicts));
            alternatives.ItemsSource = record?.Assertions.Where(a => a.Field is "title" or "description" or "caption" or "keyword" or "rights" or "headline" or "creator" or "artist" or "attribution")
                .SelectMany(a => (a.Value.ValueKind == System.Text.Json.JsonValueKind.Array ? a.Value.EnumerateArray().ToArray() : new[] { a.Value })
                    .Where(v => v.ValueKind == System.Text.Json.JsonValueKind.String)
                    .Select(v => new ObservedValue(a.Field, v.GetString()!, string.Join(", ", record.Evidence.Where(e => a.EvidenceIds.Contains(e.Id)).Select(e => e.Origin + " " + e.Tag.Group).Distinct())))).ToArray(); } await Refresh(); });
        Closed += (_, _) => { lifetime.Cancel(); running?.Cancel(); };
    }
}
