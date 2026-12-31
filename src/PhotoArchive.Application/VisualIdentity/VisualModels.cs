using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Application.VisualIdentity;

public enum VisualStatus { Pending, Complete, Unsupported, Malformed, Failed, Stale, Deferred }

public sealed record VisualPolicy(string Decoder, int MaxPixels, int MaxEdge, long MaxEncodedBytes)
{
    public const int CanonicalVersion = 1;
    public const int PerceptualVersion = 1;
    public const int BatchSize = 8;
    public string Key => FormattableString.Invariant($"{Decoder}|RGBA8-sRGB-v{CanonicalVersion}|SHA256-v1|dHash64-v{PerceptualVersion}|{MaxPixels}/{MaxEdge}/{MaxEncodedBytes}");
}

public sealed record DecodedImage(int Width, int Height, int Orientation, byte[] Rgba, string Format)
{
    public const string ScaledJpeg = "JPEG-scaled-v1";
}
public sealed class DecodeException(VisualStatus status, string category) : IOException(category)
{
    public VisualStatus Status { get; } = status;
    public string Category { get; } = category;
}

public interface IImageDecoder
{
    VisualPolicy Policy { get; }
    DecodedImage Decode(Stream input, CancellationToken cancellation);
}

public interface IVisualRead : IBinaryRead
{
    DecodedImage Decode(IImageDecoder decoder, CancellationToken cancellation);
}

public interface IVisualFiles
{
    IVisualRead OpenVisual(RootEvidence root, string relativePath);
}

public sealed record VisualFingerprint(int Width, int Height, byte[] Digest, ulong? Perceptual, string Format);
public sealed record VisualEvidence(VisualStatus Status, VisualFingerprint? Fingerprint, string? Issue);
public sealed record VisualTarget(BinaryTarget File, byte[]? Binary, BinaryStamp? VisualStamp,
    VisualStatus? PriorStatus, byte[]? PriorBinary, bool PriorIsCompatible, bool Retry = false);
public sealed record VisualResult(VisualTarget Target, VisualEvidence Evidence, BinaryStamp? Stamp = null,
    byte[]? Binary = null, bool Unchanged = false, bool Shared = false);

public sealed record VisualFilter(VisualStatus? Status = null, bool? HasPerceptual = null, bool Equivalent = false);
public sealed record VisualOverview(long Eligible, long Complete, long Perceptual, long Groups,
    long Unsupported, long Failed, long Stale, int ActiveJobs);
public sealed record VisualGroup(string Digest, int Width, int Height, long Count);
public sealed record VisualMember(Guid Id, string Name, string Path, string Source, FileAvailability Availability,
    int Width, int Height, string Digest, string? Binary, string Protocol, ulong? Perceptual, int? Distance = null);

public interface IVisualStore
{
    VisualPolicy VisualPolicy { get; }
    long EnqueueVisual(Guid source, bool force);
    bool IsVisualJobCompatible(ScanLease lease);
    IReadOnlyList<VisualTarget> NextVisual(ScanLease lease);
    VisualEvidence? ReusableVisual(byte[] binary, long size);
    bool CheckpointVisual(ScanLease lease, IReadOnlyList<VisualResult> results);
    VisualOverview VisualCounts(Guid? source = null);
    Page<VisualGroup> VisualGroups(Guid? source, FileAvailability? availability, int page = 0);
    Page<VisualMember> VisualMembers(string digest, int page = 0);
    Page<VisualMember> Similar(Guid anchor, int radius, Guid? source = null, int page = 0);
}
