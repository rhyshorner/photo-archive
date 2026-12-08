using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Application.Metadata;

public sealed class MetadataWorker(
    IInventoryStore inventory, IMetadataStore store, IArchiveFileSystem archives,
    IMetadataFiles files, IMetadataProvider provider, TimeProvider time)
{
    public async Task ProcessAsync(ScanLease lease, CancellationToken cancellation)
    {
        var root = VerifySource(lease);
        if (root is null || !inventory.ConfirmOnline(lease, root))
        {
            return;
        }
        var version = await provider.IdentifyAsync(cancellation).ConfigureAwait(false);
        var versionKey = MetadataNormalizer.ProviderKey(version);
        while (store.NextMetadata(lease) is { } target)
        {
            cancellation.ThrowIfCancellationRequested();
            root = VerifySource(lease);
            if (root is null)
            {
                return;
            }

            try
            {
                var first = files.Observe(root, target);
                if (!MatchesInventory(first.Image, target))
                {
                    if (!store.CheckpointMetadata(lease, target, null, null, stale: true))
                    {
                        return;
                    }
                    continue;
                }

                var key = first.Key;
                var reusable = !target.Force && target.PriorRevision == target.Revision &&
                    target.PriorInput == key && target.PriorProvider == versionKey &&
                    target.PriorStatus is MetadataStatus.Complete or MetadataStatus.Partial;
                MetadataRecord? result = null;
                using var readHandle = reusable ? null : files.Pin(root, first.Image);
                var bound = first.Companions.FirstOrDefault(item => item.Binding is
                    CompanionBinding.FullName or CompanionBinding.UniqueBasename);
                using var companionHandle = !reusable && bound?.Stamp is { } companionStamp
                    ? files.Pin(root, companionStamp) : null;
                if (!reusable)
                {
                    ProviderRead image;
                    try
                    {
                        image = await provider.ReadAsync(ArchivePaths.Resolve(root.ObservedPath, first.Image.Path),
                            cancellation).ConfigureAwait(false);
                    }
                    catch (ArchiveReadException exception) when (!exception.Transient || lease.Retries >= 2)
                    {
                        image = new ProviderRead([], exception.Category, Failed: true);
                    }
                    var companions = first.Companions
                        .Where(item => item.Binding is CompanionBinding.FullName or CompanionBinding.UniqueBasename)
                        .Select(item => (item, files.ReadCompanion(root, item))).ToArray();
                    result = MetadataNormalizer.Normalize(target, version, first, image, companions, time.GetUtcNow());
                }

                var finalRoot = VerifySource(lease);
                if (finalRoot is null)
                {
                    return;
                }
                cancellation.ThrowIfCancellationRequested();
                var changed = key != files.Observe(finalRoot, target).Key;
                if (!store.CheckpointMetadata(lease, target, changed ? null : key, changed ? null : result, changed))
                {
                    return;
                }
            }
            catch (ArchiveReadException exception)
            {
                if (VerifySource(lease) is null)
                {
                    return;
                }
                if (exception.Transient)
                {
                    throw;
                }
                if (!store.CheckpointMetadata(lease, target, null, null, stale: true))
                {
                    return;
                }
            }
        }

        cancellation.ThrowIfCancellationRequested();
        if (VerifySource(lease) is not null)
        {
            inventory.Finish(lease, false, null);
        }
    }

    private RootEvidence? VerifySource(ScanLease lease)
    {
        var probe = InventoryService.Assess(lease.Source, archives.Probe(lease.Source.BoundPath));
        if (probe.Availability == SourceAvailability.Available)
        {
            return probe.Evidence;
        }
        inventory.Wait(lease, probe.Error ?? probe.Availability.ToString(),
            TimeSpan.FromSeconds(1 << Math.Min(lease.Retries, 5)), probe);
        return null;
    }

    private static bool MatchesInventory(FileStamp stamp, MetadataTarget item) =>
        stamp.Size == item.Size && stamp.ModifiedTicks == item.ModifiedAt.UtcTicks &&
        stamp.CreatedTicks == item.CreatedAt?.UtcTicks && stamp.Attributes == item.Attributes;
}
