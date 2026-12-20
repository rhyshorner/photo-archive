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

namespace PhotoArchive.Desktop;

internal sealed class ArchiveManagementWindow : Window
{
    private sealed record SavedPlan(ArchiveOperationRecord Record)
    {
        public override string ToString() => $"{Record.Plan.Kind} · {Record.State} · {Record.Plan.Files[0].Source.Path} · {Record.Plan.CreatedAt:g}";
    }

    public ArchiveManagementWindow(SqliteCatalogue store, PhotoHit? photograph = null, IReadOnlyList<PhotoHit>? selection = null)
    {
        Title = "Review and archive management"; Width = 1080; Height = 800;
        var service = new ArchiveOperationService(store, TimeProvider.System); var lifetime = new CancellationTokenSource(); CancellationTokenSource? running = null;
        var status = new TextBlock { Text = "Choose a photograph in Photo explorer to review and prepare a new plan. Saved plans can be inspected and resumed here.", TextWrapping = TextWrapping.Wrap };
        var title = new TextBox { PlaceholderText = "Reviewed title" }; var description = new TextBox { PlaceholderText = "Reviewed description", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 100 };
        var keywords = new TextBox { PlaceholderText = "Reviewed keywords, separated by commas" }; var useAi = new Button { Content = "Load AI suggestion for review" }; var useObserved = new Button { Content = "Load existing observed text" };
        var useDerived = new Button { Content = "Load current context-enriched description" }; var save = new Button { Content = "Confirm displayed description fields" }; var reject = new Button { Content = "Reject displayed suggestion" };
        var overwriteReview = new CheckBox { Content = "Explicitly replace previous human review" }; var publishPeople = new CheckBox { Content = "Include human-confirmed names in new sidecar" };
        var publishEvents = new CheckBox { Content = "Include confirmed event names in new sidecar" };
        var backup = new TextBox { PlaceholderText = "Choose separate backup folder", IsReadOnly = true, Text = WorkspacePreferences.Active.DefaultBackup }; var pickBackup = new Button { Content = "Choose backup folder" };
        var destination = new TextBox { PlaceholderText = "Choose separate copy destination", IsReadOnly = true }; var pickDestination = new Button { Content = "Choose copy destination" };
        var folderRule = new TextBox { Text = "{year}/{month}", PlaceholderText = "Relative folder template" }; var nameRule = new TextBox { Text = "{name}{ext}", PlaceholderText = "Filename template" };
        var sidecar = new Button { Content = "Preview XMP publication / merge" }; var copy = new Button { Content = selection is { Count: > 1 } ? $"Preview {selection.Count} organised copies" : "Preview organised copy" };
        var plans = new ListBox { Height = 180, SelectionMode = SelectionMode.Multiple }; var preview = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 220 };
        var approval = new CheckBox { Content = "I approve this exact saved plan, backup and destinations" }; var execute = new Button { Content = "Approve and execute / resume", IsEnabled = false };
        var restore = new Button { Content = "Restore retained original companion", IsEnabled = false };
        var cancel = new Button { Content = "Cancel current execution", IsEnabled = false }; var refresh = new Button { Content = "Refresh saved plans" };
        var imageName = new TextBlock { Text = photograph?.Name ?? "Saved operation plans", FontSize = 20 };
        ReviewedDescription? reviewed = null; bool busy = false; string provenance = "manual text review";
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
        void LoadReview(ReviewedDescription r) { title.Text = r.Title; description.Text = r.Description; keywords.Text = string.Join(", ", r.Keywords); reviewed = r; provenance = r.Provenance; }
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
            texts.Add( $"{r.State} · {r.Issue}\nOriginal: {plan.Original.Path}\nBackup: {plan.Backup.Path}\nDestination: {plan.Destination.Path}\n\n" +
                string.Join("\n", store.OperationSteps(plan.Id).Select(s => $"{s.Role} · {s.Destination} · {(s.Complete ? "verified" : s.StagingPath is null ? "pending" : "staged / needs reconciliation")}\nSHA-256 {s.Digest}")) +
                (plan.SidecarXml is null ? "" : "\n\nExact proposed XMP:\n" + plan.SidecarXml));
            eligible &= r.State is not (ArchiveOperationState.Complete or ArchiveOperationState.RolledBack);
            restore.IsEnabled = selected.Length==1 && plan.RetainedSidecarPath is not null && r.State is ArchiveOperationState.Attention or ArchiveOperationState.Running;
            }
            preview.Text=string.Join("\n\n----------------\n\n",texts); execute.IsEnabled=eligible;
        }
        plans.SelectionChanged += (_, _) => { try { ShowPlan(); } catch (Exception e) when (e is InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException) { status.Text = "Refresh the operation list."; } };
        useAi.Click += async (_, _) => await Safe(async token =>
        {
            if (photograph is not { } h) return; var suggestion = await Task.Run(() => store.ReadDescription(h.Id), token);
            if (suggestion is not { Current: true, Suspicious: false, ValidatedOutput: { } output }) { status.Text = "No current validated AI suggestion."; return; }
            var value = DescriptionContract.Validate(output).Description; if (value is null) return;
            title.Text = value.Title; description.Text = value.DetailedDescription ?? value.ShortDescription; keywords.Text = string.Join(", ", value.Keywords ?? []); provenance = "human review of AI suggestion";
        });
        useDerived.Click += async (_, _) => await Safe(async token => { if (photograph is not { } h) return; var derived = await Task.Run(() => store.ReadIdentityDescription(h.Id), token); if (derived is not { Current: true } value) { status.Text = "Create a current people- or event-enriched description first."; return; } description.Text = value.Description.Text; provenance = "human review of derived description"; });
        useObserved.Click += async (_, _) => await Safe(async token =>
        {
            if (photograph is not { } h) return; var metadata = await Task.Run(() => store.ReadMetadata(h.Id), token); if (metadata is null || metadata.Revision != h.Revision) return;
            string? Value(string field) => metadata.Assertions.FirstOrDefault(a => a.Field == field && a.Value.ValueKind == System.Text.Json.JsonValueKind.String)?.Value.GetString();
            title.Text = Value("title"); description.Text = Value("description") ?? Value("caption"); keywords.Text = string.Join(", ", metadata.Assertions.Where(a => a.Field == "keyword" && a.Value.ValueKind == System.Text.Json.JsonValueKind.String).Select(a => a.Value.GetString())); provenance = "human review of observed text";
        });
        async Task Save(bool rejected, CancellationToken token)
        {
            if (photograph is not { } h) return;
            if (reviewed is not null && overwriteReview.IsChecked != true) { status.Text = "Check explicit replacement before changing a saved human decision."; return; }
            var data = new ReviewedDescription(h.Id, h.Revision, reviewed?.Version ?? 0, title.Text, description.Text, (keywords.Text ?? "").Split(','), provenance, DateTimeOffset.UtcNow, rejected);
            reviewed = await Task.Run(() => store.SaveReviewedDescription(data), token); overwriteReview.IsChecked = false; status.Text = rejected ? "Rejection saved privately." : "Confirmed fields saved privately. Preview publication separately.";
        }
        save.Click += async (_, _) => await Safe(token => Save(false, token)); reject.Click += async (_, _) => await Safe(token => Save(true, token));
        async Task Preview(ArchiveOperationKind kind, CancellationToken token)
        {
            if (photograph is not { } h || string.IsNullOrWhiteSpace(backup.Text)) { status.Text = "Choose a photograph and separate backup folder."; return; }
            var backupPath = backup.Text; var dest = destination.Text; var rule = new OrganisationRule(folderRule.Text ?? "", nameRule.Text ?? "");
            var people = publishPeople.IsChecked == true; var events = publishEvents.IsChecked == true;
            status.Text = "Reading original and companion stamps and hashes for the plan…";
            var requested = kind==ArchiveOperationKind.Copy && selection is { Count: > 1 } ? selection : new[]{h};
            var created=new List<Guid>(); var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach(var photo in requested)
                {
                    var plan=await Task.Run(()=>service.Preview(photo.Id,kind,backupPath,dest,rule,people,events,token,reserved),token);
                    created.Add(plan.Id);
                }
                status.Text=$"{created.Count} saved previews ready. Review every exact destination and backup before approving.";
            }
            finally
            {
                if(!lifetime.IsCancellationRequested){await Refresh(created.FirstOrDefault());if(created.Count>0){plans.SelectedItems!.Clear();foreach(var saved in ((IEnumerable<SavedPlan>)plans.ItemsSource!).Where(s=>created.Contains(s.Record.Plan.Id)))plans.SelectedItems.Add(saved);}}
            }
        }
        sidecar.Click += async (_, _) => await Safe(token => Preview(ArchiveOperationKind.Sidecar, token)); copy.Click += async (_, _) => await Safe(token => Preview(ArchiveOperationKind.Copy, token));
        execute.Click += async (_, _) => await Safe(async token =>
        {
            var selected=plans.SelectedItems!.OfType<SavedPlan>().ToArray();
            if(selected.Length==0 || approval.IsChecked!=true){status.Text="Review and explicitly approve the selected saved plans.";return;}
            var ids=selected.Select(p=>p.Record.Plan.Id).ToArray();
            foreach(var id in ids)
            {
                token.ThrowIfCancellationRequested();var current=await Task.Run(()=>store.ReadOperation(id),token);
                if(current.State==ArchiveOperationState.Draft)await Task.Run(()=>store.ApproveOperation(id),token);
                var progress=new Progress<int>(n=>{if(!lifetime.IsCancellationRequested)status.Text=$"Verified {n} operation steps?";});
                try{await Task.Run(()=>service.Execute(id,token,n=>((IProgress<int>)progress).Report(n)),token);status.Text="Operation completed and verified. Originals retained.";}
                catch{if(!lifetime.IsCancellationRequested)await Refresh(id);throw;}
            }
            if(!lifetime.IsCancellationRequested)await Refresh(ids[^1]);
        });
        restore.Click += async (_,_) => await Safe(async token => { if(plans.SelectedItems!.Count!=1 || plans.SelectedItem is not SavedPlan selected || approval.IsChecked != true){status.Text="Explicitly approve restoration of the retained original companion.";return;} await Task.Run(()=>service.RestoreRetainedCompanion(selected.Record.Plan.Id,token),token);await Refresh(selected.Record.Plan.Id);status.Text="Original companion restored; prepare a fresh publication plan if needed."; });
        refresh.Click += async (_, _) => await Safe(_ => Refresh()); cancel.Click += (_, _) => running?.Cancel();
        var left = new StackPanel { Spacing = 8, IsEnabled = photograph is not null, Children = { imageName, useObserved, useAi, useDerived, title, description, keywords, overwriteReview, save, reject,
            new Separator(), new TextBlock { Text = "XMP sidecar publication" , FontWeight = FontWeight.SemiBold }, publishPeople, publishEvents, new TextBlock { Text = "Existing unambiguous compatible XMP companions are preserved in verified backups and retained files. Original photograph bytes are preserved.", TextWrapping = TextWrapping.Wrap }, backup, pickBackup, sidecar,
            new Separator(), new TextBlock { Text = "Organised copy", FontWeight = FontWeight.SemiBold }, destination, pickDestination, new TextBlock { Text = "Templates: {year}, {month}, {date}, {name}, {ext}", TextWrapping = TextWrapping.Wrap }, folderRule, nameRule, copy } };
        var right = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = "Saved plans and recovery", FontSize = 20 }, refresh, plans, preview, approval, execute, restore, cancel, status } };
        var grid = new Grid { Margin = new Thickness(16), ColumnDefinitions = new ColumnDefinitions("380,*"), ColumnSpacing = 16, Children = { new ScrollViewer { Content = left }, new ScrollViewer { Content = right } } }; Grid.SetColumn(grid.Children[1], 1); Content = grid;
        Opened += async (_, _) => await Safe(async token => { if (photograph is { } h) { var value = await Task.Run(() => store.ReadReviewedDescription(h.Id), token); if (value is not null) LoadReview(value); } await Refresh(); });
        Closed += (_, _) => { lifetime.Cancel(); running?.Cancel(); };
    }
}
