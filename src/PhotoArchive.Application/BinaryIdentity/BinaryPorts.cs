using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Application.BinaryIdentity;

public interface IBinaryFiles
{
    IBinaryRead Open(RootEvidence root, string relativePath);
}

public interface IBinaryRead : IDisposable
{
    BinaryStamp Observe();
    bool StillBound();
    Task<BinaryDigest> CalculateAsync(CancellationToken cancellation);
}

public interface IBinaryStore
{
    long EnqueueBinary(Guid sourceId, bool force);
    IReadOnlyList<BinaryTarget> NextBinary(ScanLease lease, int limit);
    bool CheckpointBinary(ScanLease lease, IReadOnlyList<BinaryResult> results);
    BinaryOverview BinaryCounts(Guid? sourceId = null);
    Page<DuplicateGroup> Duplicates(DuplicateQuery filter, int size = 50);
    Page<DuplicateMember> DuplicateMembers(FingerprintKey key, int page = 0, int size = 100);
}
