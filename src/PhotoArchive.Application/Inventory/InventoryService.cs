namespace PhotoArchive.Application.Inventory;

public sealed class InventoryService(IInventoryStore store, IArchiveFileSystem fileSystem, TimeProvider time)
{
    public string WorkspacePath => store.WorkspacePath;
    public IReadOnlyList<StorageSource> Sources() => store.Sources();
    public IReadOnlyList<ScanJob> Jobs() => store.Jobs();
    public Overview Overview() => store.GetOverview();
    public InventoryPage Inventory(InventoryFilter filter, string? after) => store.GetInventory(filter, after);
    public long Enqueue(Guid source) => store.Enqueue(source);
    public bool Control(long job, JobAction action) => store.Control(job, action);

    public const string SourceNameError = "Enter a source name of 1 to 120 characters.";
    public static bool ValidSourceName(string? value) => !string.IsNullOrWhiteSpace(value) && value.Trim().Length <= 120;

    public StorageSource Register(string path, string displayName)
    {
        var selected = ArchivePaths.NormalizeRoot(path);
        CheckWorkspace(selected);
        if (!ValidSourceName(displayName))
        {
            throw new InventoryPolicyException(SourceNameError);
        }

        var evidence = RequireEvidence(fileSystem.Probe(selected));
        CheckWorkspace(evidence.ObservedPath);
        var source = new StorageSource(Guid.NewGuid(), displayName.Trim(), selected, selected,
            evidence.ObservedPath, evidence, 1, SourceAvailability.Available, false, time.GetUtcNow(), null, null);
        store.Register(source);
        return source;
    }

    public StorageSource Refresh(Guid id)
    {
        var source = store.Source(id);
        var probe = Assess(source, fileSystem.Probe(source.BoundPath));
        store.RecordAvailability(id, source.Binding, source.BoundPath, probe);
        return store.Source(id);
    }

    public RootEvidence InspectBinding(string proposedPath)
    {
        var selected = ArchivePaths.NormalizeRoot(proposedPath);
        CheckWorkspace(selected);
        var evidence = RequireEvidence(fileSystem.Probe(selected));
        CheckWorkspace(evidence.ObservedPath);
        return evidence;
    }

    public void ConfirmBinding(StorageSource reviewedSource, string proposedPath, string inspectedIdentity)
    {
        var selected = ArchivePaths.NormalizeRoot(proposedPath);
        var evidence = InspectBinding(selected);
        if (inspectedIdentity != evidence.Identity)
        {
            throw new InventoryPolicyException("The selected storage changed during review. Inspect it again.");
        }

        store.Rebind(reviewedSource, evidence, selected);
    }

    public static SourceProbe Assess(StorageSource source, SourceProbe probe)
    {
        if (probe.Availability != SourceAvailability.Available)
        {
            return probe;
        }

        return probe.Evidence is not null && probe.Evidence.Identity == source.Evidence.Identity
            ? probe
            : new SourceProbe(SourceAvailability.ReviewRequired, probe.Evidence, "IdentityMismatch");
    }

    private void CheckWorkspace(string root)
    {
        if (ArchivePaths.Overlaps(root, WorkspacePath))
        {
            throw new InventoryPolicyException("Archive roots must be separate from the local catalogue workspace.");
        }
    }

    private static RootEvidence RequireEvidence(SourceProbe probe) =>
        probe.Availability == SourceAvailability.Available && probe.Evidence is not null
            ? probe.Evidence
            : throw new InventoryPolicyException("The directory is unavailable or its storage identity cannot be verified.");
}
