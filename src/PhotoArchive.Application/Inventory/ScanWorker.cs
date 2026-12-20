using System.Globalization;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.VisualIdentity;

namespace PhotoArchive.Application.Inventory;

public sealed class ScanWorker(
    IInventoryStore store, IArchiveFileSystem fileSystem, TimeProvider time,
    Action<OperationEvent>? diagnostics = null, MetadataWorker? metadata = null, BinaryWorker? binary = null,
    VisualWorker? visual = null, PhotoArchive.Application.AiExperiments.IDescriptionWorker? description = null,
    PhotoArchive.Application.Semantics.ISemanticWorker? semantic = null,
    PhotoArchive.Application.Ocr.IOcrWorker? ocr = null,
    PhotoArchive.Application.Geography.IGeographicEnrichmentWorker? geography = null,
    PhotoArchive.Application.Places.ISavedPlaceWorker? places = null,
    PhotoArchive.Application.Geography.ITemporalLocationWorker? temporal = null,
    PhotoArchive.Application.Faces.IFaceWorker? faces = null, PhotoArchive.Application.Faces.IFacialWorker? facial = null, PhotoArchive.Application.Faces.IPeopleWorker? people = null, PhotoArchive.Application.Discovery.IEventWorker? events = null)
{
    public const int BatchSize = 128;
    public static readonly TimeSpan LeaseDuration = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(8);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var delay = TimeSpan.FromMilliseconds(300);
            try
            {
                if (await RunNextAsync(cancellationToken).ConfigureAwait(false))
                {
                    continue;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                diagnostics?.Invoke(new OperationEvent("WorkerRetry", Guid.Empty, 0, ErrorCategory: "CatalogueOperation"));
                delay = TimeSpan.FromSeconds(1);
            }

            try
            {
                await Task.Delay(delay, time, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    public async Task<bool> RunNextAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var lease = store.Claim(LeaseDuration);
        if (lease is null)
        {
            return false;
        }

        using var stopped = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var heartbeat = HeartbeatAsync(lease, stopped);
        try
        {
            Report(lease, lease.Recovered ? "LeaseRecovered" : "Claimed");
            if (lease.Kind == JobKind.Inventory)
            {
                Process(lease, stopped.Token);
            }
            else
            {
                if (lease.Kind == JobKind.Metadata)
                {
                    var extractor = metadata ?? throw new ArchiveReadException("ProviderUnavailable", true);
                    await extractor.ProcessAsync(lease, stopped.Token).ConfigureAwait(false);
                }
                else if (lease.Kind == JobKind.Binary)
                {
                    var hasher = binary ?? throw new ArchiveReadException("BinaryWorkerUnavailable");
                    await hasher.ProcessAsync(lease, stopped.Token).ConfigureAwait(false);
                }
                else if (lease.Kind == JobKind.TemporalLocation)
                {
                    var processor = temporal ?? throw new ArchiveReadException("TemporalLocationWorkerUnavailable");
                    await processor.ProcessAsync(lease, stopped.Token).ConfigureAwait(false);
                }
                else if (lease.Kind == JobKind.SavedPlaces)
                {
                    var processor = places ?? throw new ArchiveReadException("SavedPlaceWorkerUnavailable");
                    await processor.ProcessAsync(lease, stopped.Token).ConfigureAwait(false);
                }
                else if (lease.Kind == JobKind.GeographicEnrichment)
                {
                    var processor = geography ?? throw new ArchiveReadException("GeographicPackUnavailable");
                    await processor.ProcessAsync(lease, stopped.Token).ConfigureAwait(false);
                }
                else if (lease.Kind == JobKind.Ocr)
                {
                    var processor = ocr ?? throw new ArchiveReadException("OcrProviderUnavailable");
                    await processor.ProcessAsync(lease, stopped.Token).ConfigureAwait(false);
                }
                else if (lease.Kind == JobKind.Semantic)
                {
                    var processor = semantic ?? throw new ArchiveReadException("SemanticModelUnavailable");
                    await processor.ProcessAsync(lease, stopped.Token).ConfigureAwait(false);
                }
                else if (lease.Kind == JobKind.Description)
                {
                    var processor = description ?? throw new ArchiveReadException("DescriptionWorkerUnavailable");
                    await processor.ProcessAsync(lease, stopped.Token).ConfigureAwait(false);
                }
                else if (lease.Kind == JobKind.EventDiscovery)
                {
                    var processor = events ?? throw new ArchiveReadException("EventWorkerUnavailable");
                    await processor.ProcessAsync(lease, stopped.Token).ConfigureAwait(false);
                }
                else if (lease.Kind == JobKind.RecurringPeople)
                {
                    var processor = people ?? throw new ArchiveReadException("PeopleWorkerUnavailable");
                    await processor.ProcessAsync(lease, stopped.Token).ConfigureAwait(false);
                }
                else if(lease.Kind==JobKind.FacialEmbeddings)
                {
                    var processor=facial??throw new ArchiveReadException("FacialProviderUnavailable");
                    await processor.ProcessAsync(lease,stopped.Token).ConfigureAwait(false);
                }
                else if(lease.Kind==JobKind.FaceDetection)
                {
                    var processor=faces??throw new ArchiveReadException("FaceWorkerUnavailable");
                    await processor.ProcessAsync(lease,stopped.Token).ConfigureAwait(false);
                }
                else
                {
                    var processor = visual ?? throw new ArchiveReadException("VisualWorkerUnavailable");
                    await processor.ProcessAsync(lease, stopped.Token).ConfigureAwait(false);
                }
                var job = store.Job(lease.JobId);
                if (job.State is JobState.Completed or JobState.Waiting)
                {
                    Report(lease, job.State.ToString());
                }
            }
        }
        catch (OperationCanceledException) when (stopped.IsCancellationRequested)
        {
            store.Release(lease);
        }
        catch (ArchiveReadException exception) when (exception.Transient && lease.Retries < 4)
        {
            if (store.Wait(lease, exception.Category, RetryDelay(lease.Retries)))
            {
                Report(lease, "Waiting", exception.Category);
            }
        }
        catch (ArchiveReadException exception)
        {
            if (store.Fail(lease, exception.Category))
            {
                Report(lease, "Failed", exception.Category);
            }
        }
        catch (Exception)
        {
            if (store.Fail(lease, "ProcessingFailure"))
            {
                Report(lease, "Failed", "ProcessingFailure");
            }
        }
        finally
        {
            await stopped.CancelAsync().ConfigureAwait(false);
            await heartbeat.ConfigureAwait(false);
        }

        return true;
    }

    private void Process(ScanLease lease, CancellationToken cancellation)
    {
        var root = VerifySource(lease);
        if (root is null || !store.ConfirmOnline(lease, root))
        {
            return;
        }

        while (store.NextDirectory(lease) is { } directory)
        {
            cancellation.ThrowIfCancellationRequested();
            root = VerifySource(lease);
            if (root is null || !ScanDirectory(lease, root, directory, cancellation))
            {
                return;
            }
        }

        var stable = VerifyCompletedDirectories(lease, root, cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (VerifySource(lease) is not null && store.Finish(lease, !stable, stable ? null : "DirectoryChanged"))
        {
            Report(lease, "Completed");
        }
    }

    private bool ScanDirectory(ScanLease lease, RootEvidence root, WorkDirectory directory, CancellationToken cancellation)
    {
        var stamp = directory.InitialStamp ?? "";
        var candidates = new List<Candidate>(BatchSize);
        var children = new List<WorkDirectory>(BatchSize);
        var processed = 0;
        var skipped = 0;
        var errors = 0;
        string? category = null;
        try
        {
            stamp = Stamp(fileSystem.InspectDirectory(root, directory.RelativePath), out var sensitive);
            // Persist the starting marker before reading entries so an interrupted directory can be replayed.
            if (!store.SaveCheckpoint(lease, new Checkpoint(directory, stamp, [], [])))
            {
                return false;
            }

            foreach (var entry in fileSystem.Enumerate(root, directory.RelativePath))
            {
                cancellation.ThrowIfCancellationRequested();
                if (entry.Kind is EntryKind.Skipped or EntryKind.Error || !ArchivePaths.SafeSegment(entry.Name))
                {
                    skipped++;
                    if (entry.Error is not null || entry.Kind != EntryKind.Skipped)
                    {
                        errors++;
                        category = entry.Error ?? "UnsafePath";
                    }
                }
                else
                {
                    var key = ArchivePaths.Append(directory.Key, sensitive ? entry.Name : entry.Name.ToUpperInvariant());
                    if (entry.Kind == EntryKind.Directory)
                    {
                        children.Add(new WorkDirectory(key, ArchivePaths.Append(directory.RelativePath, entry.Name)));
                    }
                    else if (entry.File is { } observation &&
                             CandidateFormats.Recognize(directory, key, observation) is { } candidate)
                    {
                        candidates.Add(candidate);
                    }
                    else
                    {
                        skipped++;
                    }
                }

                if (++processed % BatchSize == 0)
                {
                    if (VerifySource(lease) is null ||
                        !store.SaveCheckpoint(lease, new Checkpoint(directory, stamp, children, candidates)))
                    {
                        return false;
                    }

                    children.Clear();
                    candidates.Clear();
                }
            }

            if (Stamp(fileSystem.InspectDirectory(root, directory.RelativePath), out _) != stamp)
            {
                errors++;
                category = "DirectoryChanged";
            }
        }
        catch (ArchiveReadException exception)
        {
            if (VerifySource(lease) is null)
            {
                return false;
            }

            if (exception.Transient)
            {
                throw;
            }

            errors++;
            category = exception.Category;
        }

        return VerifySource(lease) is not null &&
               store.SaveCheckpoint(lease, new Checkpoint(directory, stamp, children, candidates, true,
                   skipped, errors, category));
    }

    private bool VerifyCompletedDirectories(ScanLease lease, RootEvidence root, CancellationToken cancellation)
    {
        string? cursor = null;
        while (true)
        {
            var directories = store.CompletedDirectories(lease, cursor, BatchSize);
            foreach (var directory in directories)
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    if (Stamp(fileSystem.InspectDirectory(root, directory.RelativePath), out _) != directory.InitialStamp)
                    {
                        return false;
                    }
                }
                catch (ArchiveReadException)
                {
                    return false;
                }
            }

            if (directories.Count < BatchSize)
            {
                return true;
            }

            cursor = directories[^1].Key;
        }
    }

    private RootEvidence? VerifySource(ScanLease lease)
    {
        var probe = InventoryService.Assess(lease.Source, fileSystem.Probe(lease.Source.BoundPath));
        if (probe.Availability == SourceAvailability.Available)
        {
            return probe.Evidence;
        }

        var category = probe.Error ?? probe.Availability.ToString();
        if (store.Wait(lease, category, RetryDelay(lease.Retries), probe))
        {
            Report(lease, "Waiting", category);
        }

        return null;
    }

    private async Task HeartbeatAsync(ScanLease lease, CancellationTokenSource stopped)
    {
        try
        {
            while (true)
            {
                var interval = lease.Kind is JobKind.Binary or JobKind.Visual ? TimeSpan.FromMilliseconds(500) : HeartbeatInterval;
                await Task.Delay(interval, time, stopped.Token).ConfigureAwait(false);
                if (!store.Renew(lease, LeaseDuration))
                {
                    await stopped.CancelAsync().ConfigureAwait(false);
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (stopped.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            await stopped.CancelAsync().ConfigureAwait(false);
        }
    }

    private void Report(ScanLease lease, string outcome, string? category = null)
    {
        if (diagnostics is null)
        {
            return;
        }

        var job = store.Job(lease.JobId);
        diagnostics(new OperationEvent(outcome, lease.Source.Id, job.Id, job.Retries, job.Candidates,
            job.Directories, job.Errors, (long)job.Elapsed.TotalMilliseconds, category ?? job.LastError,
            job.BytesProcessed));
    }

    private static TimeSpan RetryDelay(int retries) => TimeSpan.FromSeconds(1 << Math.Min(retries, 5));

    private static string Stamp(DirectoryStamp stamp, out bool sensitive)
    {
        sensitive = stamp.CaseSensitive;
        return string.Create(CultureInfo.InvariantCulture, $"{stamp.Identity}/{stamp.Modified}/{stamp.CaseSensitive}");
    }
}
