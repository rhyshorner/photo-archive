using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Ocr;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.VisualIdentity;

namespace PhotoArchive.Infrastructure.AiExperiments;

public sealed class OcrWorker(SqliteCatalogue store, WindowsArchiveFileSystem archives,
    WindowsBinaryFiles files, IOcrProvider? provider) : IOcrWorker
{
    public async Task ProcessAsync(ScanLease lease, CancellationToken cancellation)
    {
        if (provider is null) throw new ArchiveReadException("OcrProviderUnavailable");
        var decoder = new SkiaImageDecoder(store.VisualPolicy);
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
            var (scope, profile, target) = store.NextOcr(lease);
            if (profile != provider.Profile) throw new ArchiveReadException("OcrConfigurationChanged");
            archives.InspectDirectory(root, scope.Folder);
            if (target is null) { store.Finish(lease, false, null); return; }
            try
            {
                using var handle = files.OpenVisual(root, target.RelativePath);
                var stamp = handle.Observe();
                if (stamp.Size != target.Size || stamp.ModifiedTicks != target.ModifiedTicks ||
                    stamp.CreatedTicks != target.CreatedTicks || stamp.Attributes != target.Attributes)
                    throw new ArchiveReadException("OcrInputChanged", true);
                var input = provider.Prepare(handle.Decode(decoder, cancellation), cancellation);
                var cached = scope.Force ? null : store.ReusableOcr(profile, input.Identity);
                var result = cached ?? await provider.RecogniseAsync(input, cancellation).ConfigureAwait(false);
                if (handle.Observe() != stamp || !handle.StillBound() ||
                    InventoryService.Assess(lease.Source, archives.Probe(lease.Source.BoundPath)).Availability != SourceAvailability.Available)
                    throw new ArchiveReadException("OcrInputChanged", true);
                if (!store.SaveOcr(lease, target, profile, input.Identity, result, cached is not null)) return;
            }
            catch (DecodeException exception)
            {
                if (!store.SaveOcr(lease, target, profile, "", new(OcrStatus.Unsupported, "", [], exception.Category), false)) return;
            }
        }
    }
}
