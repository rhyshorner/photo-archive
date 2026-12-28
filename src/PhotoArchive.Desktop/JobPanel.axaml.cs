using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Desktop;

internal sealed partial class JobPanel : UserControl
{
    private readonly MainWindow main;
    private readonly SqliteCatalogue store;
    private ProcessingActivity? displayed;
    private bool updating;
    private int version;

    public JobPanel(MainWindow main, SqliteCatalogue store)
    {
        this.main = main;
        this.store = store;
        InitializeComponent();
        History.SelectionChanged += async (_, _) =>
        {
            if (updating || History.SelectedItem is not ProcessingActivity selected) return;
            main.Model.SelectedJob = selected.Summary;
            await RefreshAsync();
        };
    }

    public async Task RefreshAsync()
    {
        var activities = main.Model.Activities;
        var activity = activities.FirstOrDefault(a => a.Summary.Id == main.Model.SelectedJob?.Id) ?? activities.FirstOrDefault();
        if (activity is not null && displayed is not null && activity.Summary.Id == displayed.Summary.Id &&
            activity.Stages.SequenceEqual(displayed.Stages)
            && History.ItemCount == activities.Count) return;
        var request = ++version;
        updating = true;
        History.ItemsSource = activities;
        History.SelectedItem = activity;
        updating = false;
        if (activity?.Summary.Id != displayed?.Summary.Id) Details.IsExpanded = false;
        displayed = activity;
        Sequence.Children.Clear();
        Actions.Children.Clear();
        Diagnostics.Text = Advice.Text = Current.Text = Totals.Text = "";
        Progress.IsVisible = Pause.IsVisible = Resume.IsVisible = Cancel.IsVisible = Details.IsVisible = false;
        Outcome.Text = activity?.Outcome ?? "No jobs yet";
        if (activity is null) return;
        var stages = activity.Stages;
        var state = activity.Summary.State;
        if (stages.Count > 1 && state == JobState.Completed)
            Totals.Text = ProcessingFeedback.Workflow(stages, 0).Split('\n')[0];
        var active = stages.FirstOrDefault(s => s.State == JobState.Running);
        var completed = stages.Count(s => s.State == JobState.Completed);
        Current.Text = $"{completed} of {stages.Count} operations complete";
        if (active is not null) Current.Text += " · " + ProcessingPanel.NameOf(active.Kind);
        if (stages.Any(s => s.Errors > 0) && state < JobState.Completed)
            Current.Text += " · Earlier errors need review";
        Progress.IsVisible = active is not null;
        Progress.IsIndeterminate = true;
        Pause.IsVisible = !activity.Blocked && state is JobState.Running or JobState.Waiting or JobState.Queued;
        Resume.IsVisible = !activity.Blocked && state is JobState.Paused or JobState.Waiting;
        Cancel.IsVisible = stages.Any(s => s.State < JobState.Completed);
        Advice.Text = activity.Blocked && Cancel.IsVisible
            ? "An operation stopped. Cancel the waiting work before reviewing a new plan."
            : Cancel.IsVisible ? "Pause keeps your place. Cancel stops unfinished work. Results already saved stay in your catalogue."
            : "Results are private. Suggestions need your review.";
        if (state == JobState.Waiting && !activity.Blocked)
            Advice.Text = "PhotoArchive will try again automatically. Resume to try now, or pause to keep your place.";
        if (state == JobState.Paused) Advice.Text = "Resume continues from saved progress, including after reopening this workspace.";
        Details.IsVisible = true;
        Diagnostics.Text = string.Join("\n\n", stages.Select(s =>
            $"Job {s.Id} · {s.Kind} · binding {s.Binding} · {s.State}\n" +
            $"Started {s.StartedAt?.ToLocalTime():g} · ended {s.EndedAt?.ToLocalTime():g} · {s.Retries} retries\n" +
            $"Candidates {s.Candidates} · skipped {s.Skipped} · errors {s.Errors} · unsupported {s.Unsupported}\n" +
            $"Bytes {s.BytesProcessed:N0} · pixels {s.VisualPixels:N0} · {s.LastError}"));
        var labels = new Dictionary<JobKind, TextBlock>();
        foreach (var stage in stages)
        {
            var title = ProcessingPanel.NameOf(stage.Kind);
            var status = stage.State switch
            {
                JobState.Queued => "Waiting",
                JobState.Running => "In progress",
                JobState.Failed => "Interrupted",
                JobState.Waiting => "Waiting to retry",
                _ => ProcessingFeedback.Outcome(stage)
            };
            var heading = new TextBlock { Text = title + " · " + status, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
            var results = new TextBlock { Text = ProcessingFeedback.Results(stage), TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };
            labels[stage.Kind] = results;
            var body = new StackPanel { Spacing = 4, Children = { heading, results } };
            if (stage.LastError is { } error)
                body.Children.Add(new TextBlock { Text = ProcessingFeedback.Explain(error), TextWrapping = TextWrapping.Wrap });
            var row = new Border { Child = body, Padding = new Thickness(12), CornerRadius = new CornerRadius(7) };
            row.Bind(Border.BackgroundProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(
                stage.State == JobState.Running ? "LibrarySelected" : "LibrarySurface"));
            Sequence.Children.Add(row);
        }
        if (stages.Any(s => s.Errors > 0 || s.Unsupported > 0 || s.Partial))
            AddAction("Investigate warnings", () => { Details.IsExpanded = true; Details.BringIntoView(); });
        if (stages.Any(s => s.State == JobState.Waiting || s.LastError is "StorageUnavailable" or "IdentityMismatch" or "AccessDenied" or "EntryUnavailable"))
            AddAction("Check folders", () => { main.Model.SelectedSource = main.Model.Sources.FirstOrDefault(s => s.Id == activity.Summary.SourceId); main.Model.Tab = 1; });
        if (stages.Any(s => s.LastError is "ProviderUnavailable" or "OcrHostUnavailable" or "PeopleWorkerUnavailable" ||
            s.LastError?.Contains("ProviderUnavailable", StringComparison.Ordinal) == true ||
            s.LastError?.Contains("Model", StringComparison.Ordinal) == true))
            AddAction("Open Components", () => main.Model.Tab = 10);
        if (!Cancel.IsVisible && activity.Folder is not null && (activity.Blocked || stages.Any(s => s.Errors > 0)) &&
            main.Model.Sources.Any(s => s.Id == activity.Summary.SourceId && s.Binding == activity.Summary.Binding))
            AddAction("Review retry plan", () => main.Process(activity.Summary.SourceId, activity.Folder,
                stages.First(s => s.Errors > 0 || s.State == JobState.Failed).Kind, activity.Recursive));
        try
        {
            var evidence = await Task.Run(() => (
                Progress: active is null ? null : store.ProcessingProgress(active),
                Counts: stages.ToDictionary(s => s.Kind, store.ProcessingResultCount),
                Issues: stages.Any(s => s.Kind == JobKind.Description) ? store.ProcessingIssues(activity.Summary.Id) : ""));
            if (request != version) return;
            if (evidence.Progress is { } progress)
            {
                Progress.Maximum = progress.Total;
                Progress.Value = progress.Done;
                Progress.IsIndeterminate = false;
                Current.Text += $" · {progress.Done:N0} of {progress.Total:N0} photographs checked";
            }
            if (evidence.Issues.Length > 0) labels[JobKind.Description].Text += "\n" + evidence.Issues;
            foreach (var (kind, count) in evidence.Counts)
            {
                if (count is null) continue;
                labels[kind].Text += $" · {count:N0} " + (kind switch
                {
                    JobKind.Inventory => "new photographs",
                    JobKind.Binary => "duplicate groups found",
                    JobKind.FaceDetection => "face instances detected",
                    JobKind.RecurringPeople => "suggested groups",
                    _ => "suggested locations"
                });
            }
            if (evidence.Counts.GetValueOrDefault(JobKind.Binary) > 0) AddAction("Inspect duplicates", () => main.Model.Tab = 4);
            if (evidence.Counts.GetValueOrDefault(JobKind.RecurringPeople) > 0) AddAction("Review suggested people", () => main.Model.Tab = 7);
            if (evidence.Counts.GetValueOrDefault(JobKind.TemporalLocation) > 0) AddAction("Review suggested locations", () => main.Model.Tab = 8);
            if (stages.Any(s => s.Kind == JobKind.EventDiscovery && s.Candidates > 0)) AddAction("Review suggested events", () => main.Model.Tab = 11);
            if (stages.Any(s => s.Kind is JobKind.Ocr or JobKind.Semantic or JobKind.Description && s.Candidates + s.Skipped > 0))
                AddAction("Search photographs", () => main.SearchPhotos());
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            if (request == version) Advice.Text = "Could not read all results. Reopen Jobs to check again.";
        }
    }

    private void AddAction(string title, Action action)
    {
        var button = new Button { Content = title };
        button.Click += (_, _) => action();
        Actions.Children.Add(button);
    }

    private void NewPlan(object? sender, RoutedEventArgs e) => main.Process(null);
    private void Browse(object? sender, RoutedEventArgs e) => main.Model.Tab = 0;
    private async void PauseJob(object? sender, RoutedEventArgs e) => await main.Model.ControlAsync(JobAction.Pause);
    private async void ResumeJob(object? sender, RoutedEventArgs e) => await main.Model.ControlAsync(JobAction.Resume);
    private async void CancelJob(object? sender, RoutedEventArgs e) => await main.Model.ControlAsync(JobAction.Cancel);
}
