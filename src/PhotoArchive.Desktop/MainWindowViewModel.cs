using System.ComponentModel;
using System.Globalization;
using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Desktop;

internal sealed class MainWindowViewModel(InventoryService? service, string workspace) : INotifyPropertyChanged
{
    private readonly SemaphoreSlim updates = new(1);
    private readonly Stack<string?> previous = new();
    private InventoryFilter filter = new();
    private string? cursor;
    private string? next;
    private string? folder;
    private (StorageSource Source, string Path, RootEvidence Evidence)? review;
    private StorageSource? source;
    private ScanJob? job;
    private int tab;
    private bool busy;

    public event PropertyChangedEventHandler? PropertyChanged;
    public string Workspace => service?.WorkspacePath ?? workspace;
    public string Status { get; private set; } = service is null
        ? "The local catalogue could not open. Check the workspace on the Settings tab." : "";
    public Overview Overview { get; private set; } = new(0, 0, 0, 0);
    public IReadOnlyList<StorageSource> Sources { get; private set; } = [];
    public IReadOnlyList<ScanJob> Jobs { get; private set; } = [];
    public IReadOnlyList<string> Recent { get; private set; } = [];
    public IReadOnlyList<string> Issues { get; private set; } = [];
    public IReadOnlyList<InventoryRow> Items { get; private set; } = [];
    public IReadOnlyList<SourceChoice> SourceChoices { get; private set; } = [new(null, "All sources")];
    public IReadOnlyList<AvailabilityChoice> AvailabilityChoices { get; } =
        [new(null, "Any availability"), new(FileAvailability.Present, "Present"), new(FileAvailability.Missing, "Missing"),
         new(FileAvailability.SourceUnavailable, "Source unavailable"), new(FileAvailability.PreviousBinding, "Previous binding")];

    public string Name { get; set; } = "";
    public string? FileName { get; set; }
    public string? Extension { get; set; }
    public SourceChoice? FilterSource { get; set; }
    public AvailabilityChoice? FilterAvailability { get; set; }
    public string Folder => folder ?? "No folder selected";
    public string SourcesStatus => Sources.Count == 0 ? "Select a folder to register your first source." : "";
    public string JobsStatus => Jobs.Count == 0 ? "No scans have been queued." : "";
    public string InventoryStatus => busy && Items.Count == 0 ? "Loading inventory…" :
        Items.Count == 0 ? "No candidates match this view." : $"Page {previous.Count + 1} · {Items.Count:N0} candidates";
    public string Review => review is not { } pending || source?.Id != pending.Source.Id ? "" :
        $"Selected {pending.Evidence.ObservedPath} ({pending.Evidence.Kind}, {pending.Evidence.FileSystem}). " +
        (pending.Source.Evidence.Identity == pending.Evidence.Identity
            ? "Identity matches. Existing inventory and pending work will be retained."
            : "Different storage. Old inventory will be retained separately and active scans will be cancelled.");
    public string SourceDetails => source is null ? "Select a source to inspect it." :
        $"Registered: {source.RegisteredPath}\nCurrent binding: {source.BoundPath}\n" +
        $"Last observed: {source.ObservedPath ?? "Unknown"}\nStorage: {source.Evidence.Kind} · {source.Evidence.FileSystem}\n" +
        $"Last scan attempt: {DisplayTime(source.LastAttemptedAt)}\nLast complete scan: {DisplayTime(source.LastSuccessfulAt)}" +
        (source.NeedsReconciliation ? "\nIdentity review required. Inspect a folder before confirming a binding." : "");

    public string JobDetails
    {
        get
        {
            if (job is null)
            {
                return "Select a scan to view progress and controls.";
            }

            var elapsed = job.Elapsed;
            var rate = job.StartedAt is not null && elapsed.TotalSeconds >= 1 && job.Candidates > 0
                ? $" · {job.Candidates / elapsed.TotalSeconds:N0} candidates/s average" : "";
            return $"Scan {job.Id} · {State(job)}\n" +
                   $"{job.Candidates:N0} candidates · {job.Directories:N0} directories · {job.Skipped:N0} skipped\n" +
                   $"{job.Errors:N0} errors · {job.Retries:N0} retries · {elapsed:c}{rate}" +
                   (job.LastError is null ? "" : $"\nLast issue: {Issue(job.LastError)}");
        }
    }

    public StorageSource? SelectedSource
    {
        get => source;
        set
        {
            source = value;
            Changed(nameof(SelectedSource), nameof(SourceDetails), nameof(HasSource), nameof(CanConfirm), nameof(Review));
        }
    }

    public ScanJob? SelectedJob
    {
        get => job;
        set
        {
            job = value;
            Changed(nameof(SelectedJob), nameof(JobDetails), nameof(CanPause), nameof(CanResume), nameof(CanCancel));
        }
    }

    public int Tab { get => tab; set { tab = value; Changed(nameof(Tab)); } }
    public bool Ready => service is not null && !busy;
    public bool HasSource => Ready && source is not null;
    public bool CanRegister => Ready && folder is not null;
    public bool CanConfirm => HasSource && review is { } pending && source?.Id == pending.Source.Id;
    public bool CanPause => Ready && job?.State is JobState.Queued or JobState.Running or JobState.Waiting;
    public bool CanResume => Ready && job?.State is JobState.Paused or JobState.Waiting;
    public bool CanCancel => Ready && job?.State is < JobState.Completed;
    public bool CanNext => Ready && next is not null;
    public bool CanPrevious => Ready && previous.Count > 0;

    public void SelectFolder(string path)
    {
        folder = path;
        Changed(nameof(Folder), nameof(CanRegister));
    }

    public Task RegisterAsync() => Run(async inventory =>
    {
        if (folder is { } path)
        {
            var name = Name;
            var added = await Task.Run(() => inventory.Register(path, name));
            folder = null;
            Name = "";
            Changed(nameof(Folder), nameof(Name));
            await LoadActivity(inventory, added.Id);
            SetStatus("Source registered.");
        }
    });

    public Task RefreshAsync() => Run(async inventory =>
    {
        if (source is { } selected)
        {
            await Task.Run(() => inventory.Refresh(selected.Id));
            await LoadActivity(inventory, selected.Id);
        }
    });

    public Task InspectAsync(string path) => Run(async inventory =>
    {
        review = null;
        Changed(nameof(Review), nameof(CanConfirm));
        if (source is { } selected)
        {
            review = (selected, path, await Task.Run(() => inventory.InspectBinding(path)));
            Changed(nameof(Review), nameof(CanConfirm));
        }
    });

    public Task ConfirmAsync() => Run(async inventory =>
    {
        if (review is { } pending && source?.Id == pending.Source.Id)
        {
            await Task.Run(() => inventory.ConfirmBinding(pending.Source, pending.Path, pending.Evidence.Identity));
            review = null;
            await LoadActivity(inventory, pending.Source.Id);
            Changed(nameof(Review), nameof(CanConfirm));
            SetStatus("Source binding confirmed.");
        }
    });

    public Task ScanAsync() => Run(async inventory =>
    {
        if (source is { } selected)
        {
            var id = await Task.Run(() => inventory.Enqueue(selected.Id));
            await LoadActivity(inventory, selected.Id, id);
            Tab = 3;
            SetStatus($"Scan {id} is in the job queue.");
        }
    });

    public Task ControlAsync(JobAction action) => Run(async inventory =>
    {
        if (job is { } selected)
        {
            var changed = await Task.Run(() => inventory.Control(selected.Id, action));
            await LoadActivity(inventory, selectJob: selected.Id);
            if (!changed)
            {
                SetStatus("The scan has already changed state.");
            }
        }
    });

    public Task FilterAsync() => Run(async inventory =>
    {
        filter = new InventoryFilter(FilterSource?.Id, FileName, Extension, FilterAvailability?.Status);
        previous.Clear();
        cursor = null;
        await LoadPage(inventory);
    });

    public Task PageAsync(bool forward) => Run(async inventory =>
    {
        if (forward && next is not null)
        {
            previous.Push(cursor);
            cursor = next;
        }
        else if (!forward && previous.TryPop(out var prior))
        {
            cursor = prior;
        }
        await LoadPage(inventory);
    });

    public Task PollAsync() => Run(async inventory =>
    {
        await LoadActivity(inventory);
        if (Tab == 2)
        {
            await LoadPage(inventory);
        }
    }, poll: true);

    private async Task LoadActivity(InventoryService inventory, Guid? selectSource = null, long? selectJob = null)
    {
        var snapshot = await Task.Run(() => (Counts: inventory.Overview(), Sources: inventory.Sources(), Jobs: inventory.Jobs()));
        Overview = snapshot.Counts;
        if (!Sources.SequenceEqual(snapshot.Sources))
        {
            var id = selectSource ?? source?.Id;
            var filterId = FilterSource?.Id;
            Sources = snapshot.Sources;
            SourceChoices = [new(null, "All sources"), .. Sources.Select(item => new SourceChoice(item.Id, item.Name))];
            Changed(nameof(Sources), nameof(SourceChoices), nameof(SourcesStatus));
            SelectedSource = Sources.FirstOrDefault(item => item.Id == id);
            FilterSource = SourceChoices.FirstOrDefault(item => item.Id == filterId) ?? SourceChoices[0];
            Changed(nameof(FilterSource));
        }
        if (!Jobs.SequenceEqual(snapshot.Jobs))
        {
            var id = selectJob ?? job?.Id;
            Jobs = snapshot.Jobs;
            Changed(nameof(Jobs), nameof(JobsStatus));
            SelectedJob = Jobs.FirstOrDefault(item => item.Id == id);
            Recent = Jobs.OrderByDescending(item => item.Id).Take(8)
                .Select(item => $"{item.SourceName} · Scan {item.Id} · {State(item)} · {item.Candidates:N0} candidates").ToArray();
            Issues = Jobs.Where(item => item.LastError is not null).Take(8)
                .Select(item => $"{item.SourceName} · Scan {item.Id} · {Issue(item.LastError!)}").ToArray();
            Changed(nameof(Recent), nameof(Issues));
        }
        else if (selectJob is long id)
        {
            SelectedJob = Jobs.FirstOrDefault(item => item.Id == id);
        }
        Changed(nameof(Overview), nameof(JobDetails));
    }

    private async Task LoadPage(InventoryService inventory)
    {
        var page = await Task.Run(() => inventory.Inventory(filter, cursor));
        var rows = page.Items.Select(item => new InventoryRow(item.FileName, item.RelativePath, item.SourceName,
            item.Format, $"{item.Size:N0}", DisplayTime(item.ModifiedAt), AvailabilityLabel(item.Availability))).ToArray();
        next = page.NextCursor;
        if (!Items.SequenceEqual(rows))
        {
            Items = rows;
            Changed(nameof(Items));
        }
        Changed(nameof(InventoryStatus), nameof(CanNext), nameof(CanPrevious));
    }

    private async Task Run(Func<InventoryService, Task> action, bool poll = false)
    {
        if (service is null)
        {
            return;
        }
        if (poll)
        {
            if (!await updates.WaitAsync(0))
            {
                return;
            }
        }
        else
        {
            await updates.WaitAsync();
            busy = true;
            NotifyControls();
            SetStatus("Working…");
        }

        try
        {
            await action(service);
            if (Status == "Working…")
            {
                SetStatus("");
            }
        }
        catch (InventoryPolicyException exception)
        {
            SetStatus(exception.Message);
        }
        catch (Exception)
        {
            SetStatus("The operation could not finish. Check that the workspace and source are available, then try again.");
        }
        finally
        {
            busy = false;
            NotifyControls();
            updates.Release();
        }
    }

    public void SetStatus(string message)
    {
        Status = message;
        Changed(nameof(Status));
    }

    private void NotifyControls() => Changed(nameof(Ready), nameof(HasSource), nameof(CanRegister), nameof(CanConfirm),
        nameof(CanPause), nameof(CanResume), nameof(CanCancel), nameof(CanNext), nameof(CanPrevious), nameof(InventoryStatus));

    private void Changed(params string[] properties)
    {
        foreach (var property in properties)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        }
    }

    private static string DisplayTime(DateTimeOffset? value) =>
        value?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) ?? "Never";

    private static string State(ScanJob item) =>
        item.State == JobState.Completed && item.Partial ? "Completed · partial" : item.State.ToString();

    private static string AvailabilityLabel(FileAvailability status) => status switch
    {
        FileAvailability.SourceUnavailable => "Source unavailable",
        FileAvailability.PreviousBinding => "Previous binding",
        _ => status.ToString()
    };

    private static string Issue(string category) => category switch
    {
        "IdentityMismatch" => "Storage identity changed",
        "IdentityUnavailable" => "Storage identity could not be verified",
        "EntryUnavailable" => "An entry or source was unavailable",
        "StorageUnavailable" => "Storage was disconnected",
        "AccessDenied" => "An entry could not be accessed",
        "ReparsePoint" => "A redirected entry was skipped",
        "DirectoryChanged" or "DirectoryChangedDuringReplay" => "A directory changed during the scan",
        "TransientRead" => "A temporary filesystem error interrupted the scan",
        _ => category
    };
}

internal sealed record SourceChoice(Guid? Id, string Label);
internal sealed record AvailabilityChoice(FileAvailability? Status, string Label);
internal sealed record InventoryRow(string Name, string Path, string Source, string Format,
    string Size, string Modified, string Availability);
