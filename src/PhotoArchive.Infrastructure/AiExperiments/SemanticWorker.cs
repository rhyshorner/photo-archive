using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Semantics;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.VisualIdentity;

namespace PhotoArchive.Infrastructure.AiExperiments;

public sealed class SemanticWorker(SqliteCatalogue store, WindowsArchiveFileSystem archives,
    WindowsBinaryFiles files, ISemanticProvider? provider) : ISemanticWorker
{
    public async Task ProcessAsync(ScanLease lease, CancellationToken cancellation)
    {
        if (provider is null) throw new ArchiveReadException("SemanticModelUnavailable");
        var decoder = SkiaImageDecoder.ForAnalysis(store.VisualPolicy);
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            var probe = InventoryService.Assess(lease.Source, archives.Probe(lease.Source.BoundPath));
            if (probe.Availability != SourceAvailability.Available || probe.Evidence is not { } root)
            {
                store.Wait(lease, probe.Error ?? "SourceUnavailable", TimeSpan.FromSeconds(10), probe);
                return;
            }
            if (!store.ConfirmOnline(lease, root)) return;
            var (scope, target, space) = store.NextSemantic(lease);
            if (space != provider.Space.Key) throw new ArchiveReadException("SemanticConfigurationChanged");
            archives.InspectDirectory(root, scope.Folder);
            if (target is null) { store.Finish(lease, false, null); return; }
            try
            {
                using var handle = files.OpenVisual(root, target.RelativePath);
                var stamp = handle.Observe();
                if (stamp.Size != target.Size || stamp.ModifiedTicks != target.ModifiedTicks ||
                    stamp.CreatedTicks != target.CreatedTicks || stamp.Attributes != target.Attributes)
                    throw new ArchiveReadException("SemanticInputChanged", true);
                var current = scope.Force ? null : store.CurrentSemanticInput(target.OccurrenceId, provider.Space);
                var input = current.HasValue ? new EmbeddingInput([], current.Value.Identity) :
                    provider.Prepare(handle.Decode(decoder, cancellation), cancellation);
                var cached = current?.Vector ?? (scope.Force ? null : store.ReusableSemantic(provider.Space, input.Identity));
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                deadline.CancelAfter(TimeSpan.FromSeconds(30));
                var vector = cached ?? await provider.ImageAsync(input, deadline.Token).ConfigureAwait(false);
                if (handle.Observe() != stamp || !handle.StillBound() ||
                    InventoryService.Assess(lease.Source, archives.Probe(lease.Source.BoundPath)).Availability != SourceAvailability.Available)
                    throw new ArchiveReadException("SemanticInputChanged", true);
                if (!store.SaveSemantic(lease, target, provider.Space, input.Identity, vector, cached is not null)) return;
            }
            catch (DecodeException exception)
            {
                if (!store.FailSemanticInput(lease, target, exception.Category)) return;
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                throw new ArchiveReadException("SemanticTimeout", true);
            }
            catch (Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
            {
                if (lease.Retries < 4) throw new ArchiveReadException("SemanticProviderFailure", true);
                if (!store.FailSemanticInput(lease, target, "SemanticProviderFailure")) return;
            }
        }
    }
}
