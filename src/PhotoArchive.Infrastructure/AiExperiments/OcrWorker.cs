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
        var decoder = SkiaImageDecoder.ForOcr(store.VisualPolicy);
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
                var current = scope.Force ? null : store.ReadOcr(target.OccurrenceId);
                var compatible = current is { Current: true } && current.Profile == profile &&
                    current.Result.Status is OcrStatus.Complete or OcrStatus.NoText;
                var input = compatible ? new OcrInput([], current!.InputIdentity, 0, 0) :
                    provider.Prepare(handle.Decode(decoder, cancellation), cancellation);
                var cached = compatible ? current!.Result : scope.Force ? null : store.ReusableOcr(profile, input.Identity);
                var result = cached ?? await provider.RecogniseAsync(input, cancellation).ConfigureAwait(false);
                if (handle.Observe() != stamp || !handle.StillBound() ||
                    InventoryService.Assess(lease.Source, archives.Probe(lease.Source.BoundPath)).Availability != SourceAvailability.Available)
                    throw new ArchiveReadException("OcrInputChanged", true);
                if (!store.SaveOcr(lease, target, profile, input.Identity, result, cached is not null)) return;
            }
            catch (DecodeException exception)
            {
                var issue = exception.Category == "VisualResourceLimit" ? "OcrDecodeLimit" : exception.Category;
                if (!store.SaveOcr(lease, target, profile, "", new(OcrStatus.Unsupported, "", [], issue), false)) return;
            }
        }
    }
}
