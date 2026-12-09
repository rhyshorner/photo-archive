using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Application.BinaryIdentity;

public sealed class BinaryWorker(IInventoryStore inventory, IBinaryStore store, IArchiveFileSystem archives,
    IBinaryFiles files, int concurrency = 1)
{
    public int Concurrency { get; } = Math.Clamp(concurrency, 1, 4);

    public async Task ProcessAsync(ScanLease lease, CancellationToken cancellation)
    {
        var root = VerifySource(lease);
        if (root is null || !inventory.ConfirmOnline(lease, root))
        {
            return;
        }
        var width = root.Kind == SourceKind.Fixed ? Concurrency : 1;
        while (store.NextBinary(lease, FingerprintProtocol.MaxBatch) is { Count: > 0 } targets)
        {
            cancellation.ThrowIfCancellationRequested();
            root = VerifySource(lease);
            if (root is null)
            {
                return;
            }

            // Keep the outstanding share locks short for large reads.
            var batch = LimitBytes(targets);
            var handles = new IBinaryRead?[batch.Count];
            var results = new BinaryResult[batch.Count];
            try
            {
                for (var start = 0; start < batch.Count; start += width)
                {
                    var first = start;
                    await Task.WhenAll(Enumerable.Range(first, Math.Min(width, batch.Count - first))
                        .Select(index => ReadAsync(index, root, batch[index], handles, results, lease.Retries, cancellation)))
                        .ConfigureAwait(false);
                }
                for (var index = 0; index < results.Length; index++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (results[index].Outcome is HashOutcome.Verified or HashOutcome.Reused)
                    {
                        try
                        {
                            if (handles[index]!.Observe() != results[index].Stamp || !handles[index]!.StillBound())
                            {
                                results[index] = new BinaryResult(batch[index], HashOutcome.Stale, Issue: "BinaryInputChanged");
                            }
                        }
                        catch (ArchiveReadException)
                        {
                            results[index] = new BinaryResult(batch[index], HashOutcome.Stale, Issue: "BinaryInputChanged");
                        }
                    }
                }
                if (VerifySource(lease) is null || !store.CheckpointBinary(lease, results))
                {
                    return;
                }
            }
            catch (ArchiveReadException)
            {
                if (VerifySource(lease) is null)
                {
                    return;
                }
                throw;
            }
            finally
            {
                foreach (var handle in handles)
                {
                    handle?.Dispose();
                }
            }
        }
        cancellation.ThrowIfCancellationRequested();
        if (VerifySource(lease) is not null)
        {
            inventory.Finish(lease, false, null);
        }
    }

    private async Task ReadAsync(int index, RootEvidence root, BinaryTarget target, IBinaryRead?[] handles,
        BinaryResult[] results, int retries, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        try
        {
            var handle = handles[index] = files.Open(root, target.RelativePath);
            var stamp = handle.Observe();
            if (stamp.Size != target.Size || stamp.ModifiedTicks != target.ModifiedTicks ||
                stamp.CreatedTicks != target.CreatedTicks || stamp.Attributes != target.Attributes)
            {
                results[index] = new BinaryResult(target, HashOutcome.Stale, Issue: "BinaryInputChanged");
                return;
            }
            if (!target.Force && stamp == target.PriorStamp)
            {
                results[index] = new BinaryResult(target, HashOutcome.Reused, stamp);
                return;
            }
            var digest = await handle.CalculateAsync(cancellation).ConfigureAwait(false);
            results[index] = digest.Length == target.Size
                ? new BinaryResult(target, HashOutcome.Verified, stamp, digest.Bytes)
                : new BinaryResult(target, HashOutcome.Stale, Issue: "BinaryInputChanged");
        }
        catch (ArchiveReadException exception) when (!exception.Transient || retries >= 2)
        {
            var status = exception.Category is "EntryUnavailable" or "UnsafeBinaryPath"
                ? HashOutcome.Stale : HashOutcome.Failed;
            results[index] = new BinaryResult(target, status, Issue: exception.Category);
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

    private static IReadOnlyList<BinaryTarget> LimitBytes(IReadOnlyList<BinaryTarget> targets)
    {
        const long budget = 64L * 1024 * 1024;
        long planned = targets[0].Size;
        var count = 1;
        while (count < targets.Count && planned <= budget && targets[count].Size <= budget - planned)
        {
            planned += targets[count++].Size;
        }
        return count == targets.Count ? targets : targets.Take(count).ToArray();
    }
}
