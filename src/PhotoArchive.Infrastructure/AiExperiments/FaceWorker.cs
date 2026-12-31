using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.VisualIdentity;

namespace PhotoArchive.Infrastructure.AiExperiments;

public sealed class FaceWorker(SqliteCatalogue store, WindowsArchiveFileSystem archives,
    WindowsBinaryFiles files, IFaceProvider? provider) : IFaceWorker
{
    public async Task ProcessAsync(ScanLease lease, CancellationToken cancellation)
    {
        if (provider is null) throw new ArchiveReadException("FaceProviderUnavailable");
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
            var (scope, profile, target) = store.NextFace(lease);
            if (profile != provider.Profile) throw new ArchiveReadException("FaceConfigurationChanged");
            archives.InspectDirectory(root, scope.Folder);
            if (target is null) { store.Finish(lease, false, null); return; }
            try
            {
                using var handle = files.OpenVisual(root, target.RelativePath);
                var stamp = handle.Observe();
                if (stamp.Size != target.Size || stamp.ModifiedTicks != target.ModifiedTicks ||
                    stamp.CreatedTicks != target.CreatedTicks || stamp.Attributes != target.Attributes)
                    throw new ArchiveReadException("FaceInputChanged", true);
                var current = scope.Force ? null : store.ReadFace(target.OccurrenceId);
                var compatible = current is { Current: true } && current.Profile == profile &&
                    current.Result.Status is FaceStatus.Complete or FaceStatus.NoFaces;
                var input = compatible ? new FaceInput([], current!.InputIdentity, 0, 0, 0, 0, 0, 0) :
                    provider.Prepare(handle.Decode(decoder, cancellation), cancellation);
                var cached = compatible ? current!.Result : scope.Force ? null : store.ReusableFace(profile, input.Identity);
                var result = cached ?? await provider.DetectAsync(input, cancellation).ConfigureAwait(false);
                if(cached is null)result=result with {Transform=new(input.Width,input.Height,input.ResizedWidth,input.ResizedHeight,input.Left,input.Top)};
                if (handle.Observe() != stamp || !handle.StillBound() ||
                    InventoryService.Assess(lease.Source, archives.Probe(lease.Source.BoundPath)).Availability != SourceAvailability.Available)
                    throw new ArchiveReadException("FaceInputChanged", true);
                if (!store.SaveFace(lease, target, profile, input.Identity, result, cached is not null)) return;
            }
            catch (DecodeException exception)
            {
                if (!store.SaveFace(lease, target, profile, "", new(FaceStatus.Unsupported, [], exception.Category), false)) return;
            }
        }
    }
}
