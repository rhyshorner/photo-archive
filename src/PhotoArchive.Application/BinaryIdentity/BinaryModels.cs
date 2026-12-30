using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;

namespace PhotoArchive.Application.BinaryIdentity;

public enum BinaryStatus { Unhashed, Verified, Stale, Failed }
public enum DuplicateFilter { Any, ExactDuplicate, Unique }
public enum DuplicateSort { Members, RedundantBytes }
public enum HashOutcome { Reused, Verified, Stale, Failed }

public static class FingerprintProtocol
{
    public const string Algorithm = "SHA-256";
    public const int Version = 1;
    public const int DigestBytes = 32;
    public const int MaxBatch = 16;
}

public sealed record FingerprintKey(string Hex, long Size);
public sealed record BinaryStamp(string PhysicalIdentity, long Size, long ModifiedTicks,
    long? CreatedTicks, FileAttributes Attributes, uint LinkCount);
public sealed record BinaryDigest(byte[] Bytes, long Length);
public sealed record BinaryTarget(long Row, Guid OccurrenceId, long Revision, string RelativePath, long Size,
    long ModifiedTicks, long? CreatedTicks, FileAttributes Attributes, bool Force, BinaryStamp? PriorStamp);
public sealed record BinaryResult(BinaryTarget Target, HashOutcome Outcome, BinaryStamp? Stamp = null,
    byte[]? Digest = null, string? Issue = null);

public sealed record BinaryFilter(BinaryStatus? Status = null, DuplicateFilter Membership = DuplicateFilter.Any);
public sealed record BinaryOverview(long Total, long Eligible, long Verified, long Unhashed, long Stale,
    long Failed, long UniqueIdentities, long Groups, long GroupMembers, long Redundant,
    decimal LogicalRedundantBytes, long OfflineMembers, long MissingMembers, long PreviousBindingMembers, int ActiveJobs);
public sealed record DuplicateQuery(Guid? Source = null, FileAvailability? Availability = null,
    DuplicateSort Sort = DuplicateSort.Members, int Page = 0);
public sealed record DuplicateGroup(FingerprintKey Key, long Members, long Present, long HardLinkPaths)
{
    public decimal LogicalRedundantBytes => (decimal)(Members - 1) * Key.Size;
    public decimal CurrentRedundantBytes => (decimal)Math.Max(0, Present - 1) * Key.Size;
}
public sealed record DuplicateMember(Guid Id, string Name, string RelativePath, string Source, DateTimeOffset ModifiedAt,
    DateTimeOffset? CreatedAt, DateTimeOffset VerifiedAt, FileAvailability Availability, uint HardLinkCount,
    MetadataStatus MetadataState = MetadataStatus.Pending)
{
    public override string ToString() => $"{Name} · {Source} · {Availability}";
}
public sealed record Page<T>(IReadOnlyList<T> Items, bool HasNext);
