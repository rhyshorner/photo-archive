namespace PhotoArchive.Application.Inventory;

public interface IArchiveFileSystem
{
    SourceProbe Probe(string rootPath);
    DirectoryStamp InspectDirectory(RootEvidence root, string relativePath);
    IEnumerable<FileSystemEntry> Enumerate(RootEvidence root, string relativePath);
}

public interface IInventoryStore
{
    string WorkspacePath { get; }
    IReadOnlyList<StorageSource> Sources();
    StorageSource Source(Guid id);
    void Register(StorageSource source);
    void RecordAvailability(Guid id, int binding, string boundPath, SourceProbe probe);
    void Rebind(StorageSource source, RootEvidence evidence, string selectedPath);

    Overview GetOverview();
    InventoryPage GetInventory(InventoryFilter filter, string? after = null, int size = 100);
    IReadOnlyList<ScanJob> Jobs(int limit = 50);
    ScanJob Job(long id);
    long Enqueue(Guid sourceId);
    bool Control(long id, JobAction action);
    ScanLease? Claim(TimeSpan duration);
    bool Renew(ScanLease lease, TimeSpan duration);
    bool ConfirmOnline(ScanLease lease, RootEvidence evidence);
    WorkDirectory? NextDirectory(ScanLease lease);
    IReadOnlyList<WorkDirectory> CompletedDirectories(ScanLease lease, string? after, int size);
    bool SaveCheckpoint(ScanLease lease, Checkpoint checkpoint);
    bool Finish(ScanLease lease, bool partial, string? error);
    bool Wait(ScanLease lease, string category, TimeSpan delay, SourceProbe? probe = null);
    bool Fail(ScanLease lease, string category);
    void Release(ScanLease lease);
}
