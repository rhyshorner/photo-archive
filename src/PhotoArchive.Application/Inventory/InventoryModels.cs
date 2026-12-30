using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.VisualIdentity;

namespace PhotoArchive.Application.Inventory;

public enum SourceAvailability { Available, Offline, Inaccessible, ReviewRequired }
public enum JobKind { Inventory, Metadata, Binary, Visual, Description, Semantic, Ocr, GeographicEnrichment, SavedPlaces, TemporalLocation, FaceDetection, FacialEmbeddings, RecurringPeople, EventDiscovery }
public enum SourceKind { Fixed, Removable, Network, Other }
public enum JobState { Queued, Running, Paused, Waiting, Completed, Failed, Cancelled }
public enum JobAction { Pause, Resume, Cancel }
public enum FileAvailability { Present, Missing, SourceUnavailable, PreviousBinding }
public enum EntryKind { File, Directory, Skipped, Error }

public sealed record RootEvidence(
    string Identity, string ObservedPath, SourceKind Kind, string FileSystem,
    string Capabilities, bool CaseSensitive);

public sealed record SourceProbe(SourceAvailability Availability, RootEvidence? Evidence, string? Error = null);

public sealed record StorageSource(
    Guid Id, string Name, string RegisteredPath, string BoundPath, string? ObservedPath,
    RootEvidence Evidence, int Binding, SourceAvailability Availability, bool NeedsReconciliation,
    DateTimeOffset RegisteredAt, DateTimeOffset? LastAttemptedAt, DateTimeOffset? LastSuccessfulAt);

public sealed record FileObservation(
    string Name, long Size, DateTimeOffset? CreatedAt, DateTimeOffset ModifiedAt, FileAttributes Attributes);

public sealed record FileSystemEntry(EntryKind Kind, string Name, FileObservation? File = null, string? Error = null);
public sealed record DirectoryStamp(string Identity, long Modified, bool CaseSensitive);
public sealed record WorkDirectory(string Key, string RelativePath, string? InitialStamp = null);
public sealed record Candidate(string Key, string RelativePath, string Extension, string Format, FileObservation File);

public sealed record ScanJob(
    long Id, Guid SourceId, string SourceName, int Binding, JobState State,
    DateTimeOffset CreatedAt, DateTimeOffset? StartedAt, DateTimeOffset? EndedAt, long Candidates,
    long Directories, long Skipped, long Errors, int Retries, bool Partial, string? LastError,
    JobKind Kind = JobKind.Inventory, long BytesProcessed = 0, long Unsupported = 0, long VisualPixels = 0)
{
    public TimeSpan Elapsed => (EndedAt ?? DateTimeOffset.UtcNow) - (StartedAt ?? CreatedAt);
    public string OutcomeLabel => ProcessingFeedback.Outcome(this);
}

public sealed record ScanLease(long JobId, string Token, StorageSource Source, int Retries, bool Recovered,
    JobKind Kind = JobKind.Inventory);
public sealed record Checkpoint(
    WorkDirectory Directory, string InitialStamp, IReadOnlyList<WorkDirectory> Children,
    IReadOnlyList<Candidate> Candidates, bool FinishDirectory = false,
    int Skipped = 0, int Errors = 0, string? Error = null);

public sealed record InventoryItem(
    Guid Id, Guid SourceId, string SourceName, string RelativePath, string FileName, string Extension,
    string Format, long Size, DateTimeOffset? CreatedAt, DateTimeOffset ModifiedAt, FileAttributes Attributes,
    DateTimeOffset FirstSeen, DateTimeOffset LastSeen, long Revision, FileAvailability Availability, long SessionId,
    MetadataStatus MetadataState = MetadataStatus.Pending, MetadataProjection? Metadata = null,
    BinaryStatus FingerprintStatus = BinaryStatus.Unhashed, long KnownBinaryMembers = 0,
    VisualStatus VisualState = VisualStatus.Pending, bool HasPerceptual = false, bool HasVisualEquivalent = false,
    bool SpatiallySearchable = false, string? TemporalLocation = null, PhotoArchive.Application.Faces.FaceStatus FaceState = PhotoArchive.Application.Faces.FaceStatus.Pending, int FaceCount = 0, PhotoArchive.Application.Faces.FacialStatus FacialState = PhotoArchive.Application.Faces.FacialStatus.Pending);

public sealed record InventoryFilter(
    Guid? SourceId = null, string? FileName = null, string? Extension = null, FileAvailability? Availability = null,
    MetadataFilter? Metadata = null, BinaryFilter? Binary = null, VisualFilter? Visual = null,
    PhotoArchive.Application.Geography.GeographicFilter? Geography = null, PhotoArchive.Application.Faces.FaceFilter? Faces = null, PhotoArchive.Application.Faces.FacialStatus? Facial = null);

public sealed record InventoryPage(IReadOnlyList<InventoryItem> Items, string? NextCursor);
public sealed record Overview(int Sources, int AvailableSources, long Candidates, int ActiveJobs);

public sealed record OperationEvent(
    string Outcome, Guid SourceId, long JobId, int Retries = 0,
    long Candidates = 0, long Directories = 0, long Errors = 0, long ElapsedMilliseconds = 0,
    string? ErrorCategory = null, long BytesProcessed = 0);

public sealed class InventoryPolicyException(string message) : Exception(message)
{
    public bool SuggestSidecarPreview { get; init; }
}
public sealed class ArchiveReadException(string category, bool transient = false) : IOException(category)
{
    public string Category { get; } = category;
    public bool Transient { get; } = transient;
}
