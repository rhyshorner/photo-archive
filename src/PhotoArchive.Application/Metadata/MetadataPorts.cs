using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Application.Metadata;

public interface IMetadataProvider
{
    Task<MetadataProviderInfo> IdentifyAsync(CancellationToken cancellation);
    Task<ProviderRead> ReadAsync(string absolutePath, CancellationToken cancellation);
}

public interface IMetadataFiles
{
    MetadataInputs Observe(RootEvidence root, MetadataTarget target);
    IDisposable Pin(RootEvidence root, FileStamp image);
    ProviderRead ReadCompanion(RootEvidence root, CompanionObservation companion);
}

public interface IMetadataStore
{
    long EnqueueMetadata(Guid sourceId, bool force);
    MetadataTarget? NextMetadata(ScanLease lease);
    bool CheckpointMetadata(ScanLease lease, MetadataTarget target, string? inputKey, MetadataRecord? record,
        bool stale = false);
    MetadataSummary MetadataCounts(Guid? sourceId = null);
    MetadataRecord? ReadMetadata(Guid occurrenceId);
}
