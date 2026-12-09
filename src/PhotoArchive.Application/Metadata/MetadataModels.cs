using System.Text.Json;
using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Application.Metadata;

public enum MetadataStatus { Pending, Complete, Partial, Failed, Stale }
public enum CompanionBinding { FullName, UniqueBasename, Ambiguous, Unsafe }

public sealed record MetadataProviderInfo(string Name, string Version, string Options);
public sealed record FileStamp(string Path, string Identity, long Size, long ModifiedTicks,
    long? CreatedTicks, FileAttributes Attributes);
public sealed record CompanionObservation(string Path, CompanionBinding Binding, FileStamp? Stamp);
public sealed record MetadataInputs(FileStamp Image, IReadOnlyList<CompanionObservation> Companions)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Key => JsonSerializer.Serialize(this);
}

public sealed record MetadataTarget(
    long Row, Guid Id, string RelativePath, string FileName, string CandidateFormat, long Size,
    DateTimeOffset? CreatedAt, DateTimeOffset ModifiedAt, FileAttributes Attributes, long Revision,
    bool Force, string? PriorInput, string? PriorProvider, long? PriorRevision, MetadataStatus? PriorStatus);

public sealed record MetadataTag(
    string Container, string Group, string? Namespace, string Tag, string? Identifier,
    string? Language, JsonElement Raw, string? Representation = null);

public sealed record ProviderRead(IReadOnlyList<MetadataTag> Tags, string? Issue = null, bool Failed = false);
public sealed record MetadataEvidence(int Id, string Origin, string? Companion, int Repetition, MetadataTag Tag);
public sealed record MetadataAssertion(
    string Field, string? Qualifier, string? Language, JsonElement Value, IReadOnlyList<int> EvidenceIds,
    string VerificationStatus = "observed")
{
    public string Status => VerificationStatus;
}

public sealed record MetadataProjection(
    string? Format, string? CaptureDate, int? Width, int? Height, string? Camera, bool HasGps);

public sealed record MetadataRecord(
    Guid OccurrenceId, long Revision, string Contract, MetadataProviderInfo Provider, DateTimeOffset ObservedAt,
    MetadataStatus Status, string? Issue, string? DetectedFormat, IReadOnlyList<CompanionObservation> Companions,
    IReadOnlyList<MetadataEvidence> Evidence, IReadOnlyList<MetadataAssertion> Assertions,
    IReadOnlyList<string> Conflicts, MetadataProjection Projection)
{
    public const string ContractVersion = "extraction-1";
    public bool HasEmbeddedMetadata => Evidence.Any(item => item.Origin == "embedded" &&
        item.Tag.Container is "exif" or "iptc-iim" or "xmp");
}

public sealed record MetadataSummary(long Pending, long Complete, long Partial, long Failed, long Stale, int Active);
public sealed record MetadataFilter(MetadataStatus? Status = null, bool? Capture = null, bool? Gps = null,
    string? Format = null, string? Camera = null);
