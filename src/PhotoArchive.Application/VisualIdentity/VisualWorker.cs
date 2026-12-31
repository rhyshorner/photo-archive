using System.Collections.Concurrent;
using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Application.VisualIdentity;

public sealed class VisualWorker(IInventoryStore inventory, IVisualStore store, IArchiveFileSystem archives,
    IVisualFiles files, IImageDecoder decoder, int concurrency = 1)
{
    private const long ManagedImageBudget = 256L * 1024 * 1024;

    public async Task ProcessAsync(ScanLease lease, CancellationToken cancellation)
    {
        if (decoder.Policy.Key != store.VisualPolicy.Key || !store.IsVisualJobCompatible(lease))
        {
            inventory.Fail(lease, "VisualConfigurationChanged");
            return;
        }
        var root = VerifySource(lease);
        if (root is null || !inventory.ConfirmOnline(lease, root))
        {
            return;
        }
        var managedBytesPerDecode = 4L * decoder.Policy.MaxPixels + decoder.Policy.MaxEncodedBytes;
        var memoryWidth = (int)Math.Clamp(ManagedImageBudget / managedBytesPerDecode, 1, 2);
        var width = root.Kind == SourceKind.Fixed ? Math.Clamp(concurrency, 1, memoryWidth) : 1;
        while (store.NextVisual(lease) is { Count: > 0 } targets)
        {
            cancellation.ThrowIfCancellationRequested();
            root = VerifySource(lease);
            if (root is null)
            {
                return;
            }
            var handles = new IVisualRead?[targets.Count];
            var results = new VisualResult[targets.Count];
            var batchEvidence = new ConcurrentDictionary<FingerprintKey, VisualEvidence>();
            try
            {
                for (var first = 0; first < targets.Count; first += width)
                {
                    await Task.WhenAll(Enumerable.Range(first, Math.Min(width, targets.Count - first))
                        .Select(index => Task.Run(async () =>
                        {
                            results[index] = await Read(root, targets[index], index, handles, batchEvidence, lease.Retries, cancellation)
                                .ConfigureAwait(false);
                        }, cancellation))).ConfigureAwait(false);
                }
                for (var index = 0; index < results.Length; index++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (results[index].Stamp is { } stamp && !StillBound(handles[index]!, stamp))
                    {
                        results[index] = Issue(targets[index], VisualStatus.Stale, "VisualInputChanged");
                    }
                }
                if (VerifySource(lease) is null || !store.CheckpointVisual(lease, results))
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

    private async Task<VisualResult> Read(RootEvidence root, VisualTarget target, int index, IVisualRead?[] handles,
        ConcurrentDictionary<FingerprintKey, VisualEvidence> batchEvidence, int retries, CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var token = deadline.Token;
        BinaryStamp? stamp = null;
        byte[]? binary = null;
        try
        {
            token.ThrowIfCancellationRequested();
            var handle = handles[index] = files.OpenVisual(root, target.File.RelativePath);
            stamp = handle.Observe();
            if (stamp.Size != target.File.Size || stamp.ModifiedTicks != target.File.ModifiedTicks ||
                stamp.CreatedTicks != target.File.CreatedTicks || stamp.Attributes != target.File.Attributes)
            {
                return Issue(target, VisualStatus.Stale, "VisualInputChanged");
            }
            binary = stamp == target.File.PriorStamp ? target.Binary : null;
            if (!target.File.Force && target.PriorIsCompatible && stamp == target.VisualStamp &&
                (binary is null || target.PriorBinary is not null && binary.AsSpan().SequenceEqual(target.PriorBinary)) &&
                (target.PriorStatus == VisualStatus.Complete ||
                 !target.Retry && target.PriorStatus is VisualStatus.Unsupported or VisualStatus.Malformed or VisualStatus.Deferred))
            {
                return new VisualResult(target, new VisualEvidence(target.PriorStatus.Value, null, null), stamp, Unchanged: true);
            }
            if (stamp.Size > decoder.Policy.MaxEncodedBytes)
            {
                return Issue(target, VisualStatus.Deferred, "VisualResourceLimit", stamp, binary);
            }
            if (binary is null || target.File.Force)
            {
                var digest = await handle.CalculateAsync(token).ConfigureAwait(false);
                if (digest.Length != target.File.Size)
                {
                    return Issue(target, VisualStatus.Stale, "VisualInputChanged");
                }
                binary = digest.Bytes;
            }
            token.ThrowIfCancellationRequested();
            var key = new FingerprintKey(Convert.ToHexString(binary), stamp.Size);
            if (!target.File.Force &&
                (batchEvidence.TryGetValue(key, out var shared) || (shared = store.ReusableVisual(binary, stamp.Size)) is not null))
            {
                return new VisualResult(target, shared, stamp, binary, Shared: true);
            }
            var fingerprint = CanonicalPixels.Fingerprint(handle.Decode(decoder, token), token);
            var evidence = new VisualEvidence(VisualStatus.Complete, fingerprint, null);
            batchEvidence.TryAdd(key, evidence);
            return new VisualResult(target, evidence, stamp, binary);
        }
        catch (DecodeException exception)
        {
            return Issue(target, exception.Status, exception.Category, stamp, binary);
        }
        catch (ArchiveReadException exception) when (!exception.Transient || retries >= 2)
        {
            return Issue(target, exception.Category is "EntryUnavailable" or "UnsafeBinaryPath"
                ? VisualStatus.Stale : VisualStatus.Failed, exception.Category);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested && token.IsCancellationRequested)
        {
            return Issue(target, VisualStatus.Deferred, "VisualDeadline", stamp, binary);
        }
    }

    private static VisualResult Issue(VisualTarget target, VisualStatus status, string issue, BinaryStamp? stamp = null,
        byte[]? binary = null) => new(target, new VisualEvidence(status, null, issue), stamp, binary);

    private static bool StillBound(IVisualRead handle, BinaryStamp stamp)
    {
        try
        {
            return handle.Observe() == stamp && handle.StillBound();
        }
        catch (ArchiveReadException)
        {
            return false;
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
}
