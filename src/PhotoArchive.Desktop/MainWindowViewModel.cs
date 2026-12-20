using System.ComponentModel;
using System.Globalization;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.VisualIdentity;

namespace PhotoArchive.Desktop;

internal sealed class MainWindowViewModel(InventoryService? service, string workspace,
    IMetadataStore? metadata = null, bool providerConfigured = false, IBinaryStore? binary = null,
    int hashConcurrency = 1, IVisualStore? visual = null,
    PhotoArchive.Application.AiExperiments.IDescriptionCatalogue? descriptions = null,
    PhotoArchive.Application.Semantics.ISemanticProvider? semantic = null,
    PhotoArchive.Application.Ocr.IOcrProvider? ocr = null,
    string ocrAvailability = "OCR unavailable: configure PHOTOARCHIVE_OCR_DATA and restart.",
    PhotoArchive.Application.Geography.IOfflineReverseGeocoder? geocoder = null,
    PhotoArchive.Application.Faces.IFaceProvider? faces = null,string faceAvailability = "Face detection unavailable: configure PHOTOARCHIVE_FACE_MODEL after approval.",PhotoArchive.Application.Faces.IFacialProvider? facial=null,string facialAvailability="Facial embeddings unavailable: configure PHOTOARCHIVE_FACIAL_MODEL after approval.") : INotifyPropertyChanged
{
    public PhotoArchive.Application.Geography.IOfflineReverseGeocoder? Geocoder => geocoder;
    public PhotoArchive.Application.AiExperiments.IDescriptionCatalogue? Descriptions => descriptions;
    public PhotoArchive.Application.Semantics.ISemanticProvider? Semantic => semantic;
    public PhotoArchive.Application.Ocr.IOcrProvider? Ocr => ocr;
    public string OcrAvailability => ocrAvailability;
    public PhotoArchive.Application.Faces.IFaceProvider? Faces => faces;
    public string FaceAvailability => faceAvailability;
    public PhotoArchive.Application.Faces.IFacialProvider? Facial=>facial;
    public string FacialAvailability=>facialAvailability;
    public int FacialStatusIndex {get;set;}
    public IReadOnlyList<string> FacialStatuses {get;}=["Any facial embedding status","Available","No detected faces","Unsuitable faces","Missing compatible detections","Failed","Unsupported","Stale/incompatible","Not processed"];
    public int FaceStatusIndex {get;set;}
    public int FacePresenceIndex {get;set;}
    public IReadOnlyList<string> FaceStatuses {get;}=["Any face processing status","Detected","No faces detected","Unsupported","Failed","Stale/incompatible","Not processed"];
    public IReadOnlyList<string> FacePresence {get;}=["Any face presence","Faces detected","No faces detected"];

    public PhotoArchive.Application.Ocr.IOcrCatalogue? OcrCatalogue => descriptions as PhotoArchive.Application.Ocr.IOcrCatalogue;
    public string OcrCoverageLine { get; private set; } = "OCR coverage is loading.";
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
    private InventoryRow? selectedImage;
    private (int Tab, Guid? Source) lastCoverageSelection = (-1, null);
    private long nextCoverageRefresh;
    public DuplicateExplorer Explorer { get; } = new(binary);
    public VisualExplorer Visual { get; } = new(visual);
    public string HashSettings => $"{hashConcurrency} concurrent file read(s) on fixed storage. Removable and network sources use one.";
    public string BinarySummary { get; private set; } = "";
    public string BinaryCoverage { get; private set; } = "";
    public int BinaryStatusIndex { get; set; }
    public int MembershipIndex { get; set; }
    public IReadOnlyList<string> BinaryStatuses { get; } = ["Any fingerprint state", "Unhashed", "Hashed", "Stale", "Failed"];
    public IReadOnlyList<string> MembershipOptions { get; } = ["Any binary identity", "Exact duplicate (known)", "Unique known identity"];
    public bool CanHash => HasSource && binary is not null;
    public bool CanProcessVisual => HasSource && visual is not null;
    public bool CanFindSimilar => Ready && SelectedImage is { Searchable: true } && visual is not null;
    public string VisualSummary { get; private set; } = "";
    public string VisualCoverage { get; private set; } = "";
    public int VisualStatusIndex { get; set; }
    public int VisualRelationshipIndex { get; set; }
    public IReadOnlyList<string> VisualStatuses { get; } = ["Any visual state", .. Enum.GetNames<VisualStatus>()];
    public IReadOnlyList<string> VisualRelationships { get; } = ["Any visual relationship", "Canonical equivalent", "Has perceptual fingerprint"];

    public event PropertyChangedEventHandler? PropertyChanged;
    public bool AdvancedExperience => WorkspacePreferences.Active.Mode != ExperienceMode.Simple;
    public bool DeveloperExperience => WorkspacePreferences.Active.Mode == ExperienceMode.Developer;
    public string ExperienceLabel => WorkspacePreferences.Active.Mode.ToString();
    public void RefreshExperience() => Changed(nameof(AdvancedExperience), nameof(DeveloperExperience), nameof(ExperienceLabel));
    public string Workspace => service?.WorkspacePath ?? workspace;
    public string Status { get; private set; } = service is null
        ? "The local catalogue could not open. Check the workspace on the Settings tab." : "";
    public Overview Overview { get; private set; } = new(0, 0, 0, 0);
    public MetadataSummary MetadataCounts { get; private set; } = new(0, 0, 0, 0, 0, 0);
    public string MetadataCoverage { get; private set; } = "";
    public string ProviderStatus => providerConfigured
        ? "ExifTool is configured. The Jobs view reports provider errors."
        : "Set PHOTOARCHIVE_EXIFTOOL to the absolute path of a trusted ExifTool executable and restart PhotoArchive.";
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
    public string? DetectedFormat { get; set; }
    public string? Camera { get; set; }
    public int MetadataStatusIndex { get; set; }
    public int CaptureIndex { get; set; }
    public int GpsIndex { get; set; }
    public IReadOnlyList<string> MetadataStatuses { get; } = ["Any metadata status", .. Enum.GetNames<MetadataStatus>()];
    public IReadOnlyList<string> CaptureOptions { get; } = ["Any capture date", "Capture date available", "No effective capture date"];
    public IReadOnlyList<string> GpsOptions { get; } = ["Any GPS status", "GPS metadata recorded", "No effective GPS"];
    public PhotoArchive.Application.Geography.IGeographicCatalogue? Geography => descriptions as PhotoArchive.Application.Geography.IGeographicCatalogue;
    public string GeographicCoverageLine { get; private set; } = "Geography coverage is loading.";
    public int GeographicStatusIndex { get; set; }
    public int GeographicAvailableIndex { get; set; }
    public IReadOnlyList<string> GeographicStatuses { get; } = ["Any geographic evidence", "Missing/unprojected", "Valid coordinates", "Invalid", "Conflicting", "Incomplete", "Stale"];
    public IReadOnlyList<string> GeographicAvailability { get; } = ["Any spatial availability", "Searchable WGS84", "Not spatially searchable"];
    public InventoryRow? SelectedImage
    {
        get => selectedImage;
        set { selectedImage = value; Changed(nameof(SelectedImage), nameof(CanInspectMetadata), nameof(CanFindSimilar)); }
    }
    public bool CanInspectMetadata => Ready && SelectedImage is not null && metadata is not null;
    public bool CanExtract => HasSource && metadata is not null && providerConfigured;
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
                ? $" · {job.Candidates / elapsed.TotalSeconds:N0} {(job.Kind == JobKind.Inventory ? "candidates" : "files")}/s average" : "";
            var progress = job.Kind switch
            {
                JobKind.Description => $"{job.Candidates:N0} suggested · {job.Skipped:N0} reused",
                JobKind.Semantic => $"{job.Candidates:N0} semantic embeddings · {job.Skipped:N0} reused",
                JobKind.Metadata => $"{job.Candidates:N0} extracted · {job.Skipped:N0} unchanged",
                JobKind.Binary => $"{job.Candidates:N0} files hashed · {job.BytesProcessed:N0} committed bytes · " +
                    $"{job.Skipped:N0} unchanged" + (elapsed.TotalSeconds >= 1
                        ? $" · {job.BytesProcessed / elapsed.TotalSeconds / (1024 * 1024):N1} MiB/s" : ""),
                JobKind.Visual => $"{job.Candidates:N0} successful results · {job.Skipped:N0} reused · " +
                    $"{job.Unsupported:N0} unsupported or deferred · {job.VisualPixels / 1_000_000.0:N1} decoded MP",
                _ => $"{job.Candidates:N0} candidates · {job.Directories:N0} directories · {job.Skipped:N0} skipped"
            };
            var stages = descriptions?.ProcessingJobs(job.Id) ?? [];
            if (stages.Count > 0)
                rate = job.Candidates > 0 && elapsed.TotalSeconds >= 1
                    ? $" · {job.Candidates / elapsed.TotalSeconds:F2} successful stage operations/s" : "";
            var stageDetails = stages.Count == 0 ? "" : "\n" +
                string.Join("\n", stages.Select(ProcessingFeedback.Stage)) + "\n";
            stageDetails += descriptions?.ProcessingIssues(job.Id) + "\n";
            return $"{JobLabel(job)} {job.Id} · {State(job)}\n" + stageDetails +
                   $"{progress}\n" +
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
            Changed(nameof(SelectedSource), nameof(SourceDetails), nameof(HasSource), nameof(CanConfirm), nameof(Review),
                nameof(CanExtract), nameof(CanHash), nameof(CanProcessVisual));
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

    public Task ExtractAsync(bool force) => Run(async inventory =>
    {
        if (source is { } selected && metadata is not null && providerConfigured)
        {
            var id = await Task.Run(() => metadata.EnqueueMetadata(selected.Id, force));
            await LoadActivity(inventory, selected.Id, id);
            Tab = 3;
            SetStatus($"Metadata job {id} is in the queue.");
        }
    });

    public Task<MetadataRecord?> ReadMetadataAsync(Guid id) =>
        Task.Run(() => metadata?.ReadMetadata(id));

    public Task HashAsync(bool force) => Run(async inventory =>
    {
        if (source is { } selected && binary is not null)
        {
            var id = await Task.Run(() => binary.EnqueueBinary(selected.Id, force));
            await LoadActivity(inventory, selected.Id, id);
            Tab = 3;
            SetStatus($"Hashing job {id} is in the queue.");
        }
    });

    public Task ProcessVisualAsync(bool force) => Run(async inventory =>
    {
        if (source is { } selected && visual is not null)
        {
            var id = await Task.Run(() => visual.EnqueueVisual(selected.Id, force));
            await LoadActivity(inventory, selected.Id, id);
            Tab = 3;
            SetStatus($"Visual job {id} is in the queue.");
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
        filter = new InventoryFilter(FilterSource?.Id, FileName, Extension, FilterAvailability?.Status,
            new MetadataFilter(MetadataStatusIndex > 0 ? (MetadataStatus)(MetadataStatusIndex - 1) : null,
                Flag(CaptureIndex), Flag(GpsIndex), DetectedFormat, Camera),
            new BinaryFilter(BinaryStatusIndex > 0 ? (BinaryStatus)(BinaryStatusIndex - 1) : null,
                MembershipIndex > 0 ? (DuplicateFilter)MembershipIndex : DuplicateFilter.Any),
            new VisualFilter(VisualStatusIndex > 0 ? (VisualStatus)(VisualStatusIndex - 1) : null,
                VisualRelationshipIndex == 2 ? true : null, VisualRelationshipIndex == 1),
            new PhotoArchive.Application.Geography.GeographicFilter(GeographicStatusIndex > 0
                ? (PhotoArchive.Application.Geography.GeographicState)(GeographicStatusIndex - 1) : null, Flag(GeographicAvailableIndex)),new PhotoArchive.Application.Faces.FaceFilter(FaceStatusIndex>0?(PhotoArchive.Application.Faces.FaceStatus)(FaceStatusIndex-1):null,Flag(FacePresenceIndex)),FacialStatusIndex>0?(PhotoArchive.Application.Faces.FacialStatus)(FacialStatusIndex-1):null);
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
        var activeSource = selectSource ?? source?.Id;
        var activeTab = Tab;
        var coverageSelection = (activeTab, activeTab == 1 ? activeSource : null);
        var refreshCoverage = (activeTab is 0 or 1) && (coverageSelection != lastCoverageSelection ||
            Environment.TickCount64 >= nextCoverageRefresh);
        var snapshot = await Task.Run(() => (Counts: inventory.Overview(), Sources: inventory.Sources(), Jobs: inventory.Jobs(),
            Metadata: refreshCoverage && activeTab == 0 ? metadata?.MetadataCounts() : null,
            Coverage: refreshCoverage && activeTab == 1 && activeSource is Guid id ? metadata?.MetadataCounts(id) : null,
            BinaryTotal: refreshCoverage && activeTab == 0 ? binary?.BinaryCounts() : null,
            BinarySource: refreshCoverage && activeTab == 1 && activeSource is Guid hashSource ? binary?.BinaryCounts(hashSource) : null,
            Visual: refreshCoverage && (activeTab == 0 || activeSource.HasValue)
                ? visual?.VisualCounts(coverageSelection.Item2) : null,
            Ocr: refreshCoverage ? OcrCatalogue?.OcrCounts() : null,
            Geography: refreshCoverage ? Geography?.GeographicCounts(coverageSelection.Item2) : null));
        Overview = snapshot.Counts;
        if (snapshot.Geography is { } geo)
        {
            GeographicCoverageLine = $"Geography · {geo.Valid} valid · {geo.Searchable} searchable WGS84 · {geo.UnknownOrUnsupportedDatum} unknown/unsupported datum · " +
                $"{geo.Missing} missing/unprojected · {geo.Invalid} invalid · {geo.Conflicting} conflicting · {geo.Incomplete} incomplete · {geo.Stale} stale";
            Changed(nameof(GeographicCoverageLine));
        }
        if (snapshot.Ocr is { } ocrCoverage)
        {
            OcrCoverageLine = $"OCR · {ocrCoverage.Complete} with text · {ocrCoverage.NoText} no text · " +
                $"{ocrCoverage.Failed} failed/unsupported · {ocrCoverage.Stale} stale · {ocrCoverage.Pending} unprocessed";
            Changed(nameof(OcrCoverageLine));
        }
        if (snapshot.Metadata is { } summary)
        {
            MetadataCounts = summary;
            Changed(nameof(MetadataCounts));
        }
        if (refreshCoverage)
        {
            lastCoverageSelection = coverageSelection;
            nextCoverageRefresh = Environment.TickCount64 + 5000;
            MetadataCoverage = snapshot.Coverage is { } coverage
                ? $"{coverage.Complete:N0} extracted · {coverage.Partial:N0} partial · {coverage.Failed:N0} failed · " +
                  $"{coverage.Pending:N0} awaiting · {coverage.Stale:N0} stale"
                : "";
            BinaryCoverage = snapshot.BinarySource is { } hashCoverage ? Coverage(hashCoverage) : "";
            if (activeTab == 0)
            {
                VisualSummary = VisualCoverageLine(snapshot.Visual);
            }
            else
            {
                VisualCoverage = VisualCoverageLine(snapshot.Visual);
            }
            Changed(nameof(MetadataCoverage), nameof(BinaryCoverage), nameof(VisualSummary), nameof(VisualCoverage));
        }
        if (snapshot.BinaryTotal is { } identities)
        {
            BinarySummary = $"{Coverage(identities)}\n{identities.UniqueIdentities:N0} distinct current identities · " +
                            $"{identities.Groups:N0} current groups · {identities.GroupMembers:N0} members · " +
                            $"{identities.Redundant:N0} redundant occurrences\n" +
                            $"{identities.LogicalRedundantBytes:N0} logical redundant bytes · {identities.ActiveJobs:N0} active hashing jobs\n" +
                            $"{identities.OfflineMembers:N0} unavailable · {identities.MissingMembers:N0} missing · " +
                            $"{identities.PreviousBindingMembers:N0} previous-binding members in known groups";
            Changed(nameof(BinarySummary));
        }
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
        var displayedJobs = snapshot.Jobs.GroupBy(item => descriptions?.ProcessingJobs(item.Id).FirstOrDefault()?.Id ?? item.Id)
            .Select(group =>
            {
                var stages = descriptions?.ProcessingJobs(group.Key) ?? [];
                if (stages.Count == 0) return group.First();
                var current = stages.FirstOrDefault(stage => stage.State != JobState.Completed) ?? stages.Last();
                return stages[0] with
                {
                    State = current.State,
                    Candidates = stages.Sum(stage => stage.Candidates),
                    Partial = stages.Any(stage => stage.Partial),
                    Skipped = stages.Sum(stage => stage.Skipped),
                    Errors = stages.Sum(stage => stage.Errors),
                    EndedAt = stages.All(stage => stage.State == JobState.Completed) ? stages.Last().EndedAt : null,
                    LastError = current.LastError
                };
            }).ToArray();
        if (!Jobs.SequenceEqual(displayedJobs))
        {
            var id = selectJob ?? job?.Id;
            Jobs = displayedJobs;
            Changed(nameof(Jobs), nameof(JobsStatus));
            SelectedJob = Jobs.FirstOrDefault(item => item.Id == id);
            Recent = Jobs.OrderByDescending(item => item.Id).Take(8)
                .Select(item => $"{item.SourceName} · {JobLabel(item)} {item.Id} · {State(item)} · {item.Candidates:N0} processed").ToArray();
            Issues = Jobs.Where(item => item.LastError is not null).Take(8)
                .Select(item => $"{item.SourceName} · {JobLabel(item)} {item.Id} · {Issue(item.LastError!)}").ToArray();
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
        var rows = page.Items.Select(item => new InventoryRow(item.Id, item.FileName, item.RelativePath, item.SourceName,
            item.Format, $"{item.Size:N0}", DisplayTime(item.ModifiedAt), AvailabilityLabel(item.Availability),
            item.MetadataState, MetadataLine(item), BinaryLine(item), VisualLine(item),
            item.HasPerceptual && item.Availability == FileAvailability.Present,
            DescriptionLine(descriptions?.ReadDescription(item.Id)), OcrLine(OcrCatalogue?.ReadOcr(item.Id)))).ToArray();
        next = page.NextCursor;
        if (!Items.SequenceEqual(rows))
        {
            var selected = SelectedImage?.Id;
            Items = rows;
            Changed(nameof(Items));
            SelectedImage = rows.FirstOrDefault(item => item.Id == selected);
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
        nameof(CanPause), nameof(CanResume), nameof(CanCancel), nameof(CanNext), nameof(CanPrevious), nameof(InventoryStatus),
        nameof(CanInspectMetadata), nameof(CanExtract), nameof(CanHash), nameof(CanProcessVisual), nameof(CanFindSimilar));

    private static bool? Flag(int index) => index switch { 1 => true, 2 => false, _ => null };

    private string JobLabel(ScanJob item) => descriptions?.ProcessingLabel(item.Id) is { } scope
        ? scope + " / " + item.Kind : item.Kind switch
        {
            JobKind.Metadata => "Metadata",
            JobKind.Binary => "Hashing",
            JobKind.Visual => "Visual",
            JobKind.Description => "AI descriptions",
            JobKind.Semantic => "Semantic embeddings",
            _ => "Scan"
        };

    private static string Coverage(BinaryOverview item) =>
        $"{item.Verified:N0} of {item.Eligible:N0} eligible hashed · {item.Unhashed:N0} unhashed · " +
        $"{item.Stale:N0} stale · {item.Failed:N0} failed";

    private static string VisualCoverageLine(VisualOverview? item) => item is null ? "" :
        $"{item.Complete:N0} of {item.Eligible:N0} visually processed · {item.Perceptual:N0} perceptual fingerprints\n" +
        $"{item.Groups:N0} available canonical groups · {item.Unsupported:N0} unsupported or deferred · " +
        $"{item.Failed:N0} failed · {item.Stale:N0} stale · {item.ActiveJobs:N0} active jobs";

    private static string DescriptionLine(PhotoArchive.Application.AiExperiments.DescriptionSuggestion? suggestion) =>
        suggestion is null ? "AI · no suggestions" :
        $"AI · {suggestion.Status} · {(suggestion.Current ? "suggested" : "stale suggestion")}" +
        (suggestion.Suspicious ? " · held for review" : "");

    private static string OcrLine(PhotoArchive.Application.Ocr.OcrRecord? record) => record is null
        ? "OCR · unprocessed" : $"OCR · {record.Result.Status} · {(record.Current ? "current" : "stale")}" +
        (record.Result.Issue is null ? "" : " · " + ProcessingFeedback.Explain(record.Result.Issue));

    private static string VisualLine(InventoryItem item) =>
        $"Visual: {item.VisualState}" + (item.HasVisualEquivalent ? " · Canonical equivalent" : "") +
        (item.HasPerceptual ? " · Perceptual fingerprint available" : "");

    private static string BinaryLine(InventoryItem item)
    {
        if (item.FingerprintStatus != BinaryStatus.Verified)
        {
            return $"Binary: {item.FingerprintStatus}";
        }
        var state = item.Availability == FileAvailability.Present ? "Hashed" : "Previously verified";
        return item.KnownBinaryMembers > 1
            ? $"Binary: {state} · {item.KnownBinaryMembers:N0} known exact members"
            : $"Binary: {state}";
    }

    private static string MetadataLine(InventoryItem item)
    {
        var projection = item.Metadata;
        var segments = new[] { $"Metadata: {item.MetadataState}", projection?.Format, projection?.CaptureDate,
            projection?.Width is int width && projection.Height is int height ? $"{width} × {height}" : null,
            projection?.Camera, item.SpatiallySearchable ? "GPS: eligible WGS84 observation" :
                projection?.HasGps == true ? "GPS recorded; spatial evidence unavailable" : projection is null ? null : "No GPS observations", item.TemporalLocation, item.FaceState==PhotoArchive.Application.Faces.FaceStatus.Complete?$"Faces: {item.FaceCount} detected":$"Faces: {item.FaceState}",$"Facial embeddings: {item.FacialState}" };
        return string.Join(" · ", segments.Where(value => !string.IsNullOrWhiteSpace(value)));
    }

    private void Changed(params string[] properties)
    {
        foreach (var property in properties)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        }
    }

    private static string DisplayTime(DateTimeOffset? value) =>
        value?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) ?? "Never";

    private static string State(ScanJob item) => ProcessingFeedback.Outcome(item);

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
        "BinaryInputChanged" => "The image changed during verification. Refresh its inventory and hash again.",
        "UnsafeBinaryPath" => "A redirected or offline file was skipped",
        "BinaryReadFailure" => "The image could not be read for hashing",
        "VisualInputChanged" => "The image changed during processing. Refresh its inventory and retry.",
        "VisualConfigurationChanged" => "Visual settings changed. Start a new visual job.",
        "VisualResourceLimit" => "The image exceeds the configured visual processing limits.",
        "VisualDeadline" => "The image exceeded the visual processing time limit.",
        "MalformedImage" => "The decoder rejected a malformed image.",
        _ => category
    };
}

internal sealed record SourceChoice(Guid? Id, string Label);
internal sealed record AvailabilityChoice(FileAvailability? Status, string Label);
internal sealed record InventoryRow(Guid Id, string Name, string Path, string Source, string Format,
    string Size, string Modified, string Availability, MetadataStatus MetadataState, string MetadataLine,
    string BinaryLine = "", string VisualLine = "", bool Searchable = false, string AiLine = "", string OcrLine = "");
