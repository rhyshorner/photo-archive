using System.Text.Json;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.VisualIdentity;

namespace PhotoArchive.Infrastructure.AiExperiments;

public sealed class DescriptionWorker(SqliteCatalogue store, WindowsArchiveFileSystem archives,
    WindowsBinaryFiles files, ILocalDescriptionProvider provider) : IDescriptionWorker
{
    public async Task ProcessAsync(ScanLease lease, CancellationToken cancellation)
    {
        var decoder = SkiaImageDecoder.ForAnalysis(store.VisualPolicy);
        var prepare = new ModelPreprocessor(decoder);
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            var probe = InventoryService.Assess(lease.Source, archives.Probe(lease.Source.BoundPath));
            if (probe.Availability != SourceAvailability.Available || probe.Evidence is not { } root)
            {
                store.Wait(lease, probe.Error ?? "SourceUnavailable", TimeSpan.FromSeconds(10), probe);
                return;
            }
            if (!store.ConfirmOnline(lease, root))
                return;
            var (scope, target) = store.NextDescription(lease);
            archives.InspectDirectory(root, scope.Folder);
            if (target is null)
            {
                store.Finish(lease, false, null);
                return;
            }
            var key = "";
            var provenance = "";
            DescriptionResult result;
            var reused = false;
            try
            {
                using var handle = files.OpenVisual(root, target.RelativePath);
                var stamp = handle.Observe();
                if (stamp.Size != target.Size || stamp.ModifiedTicks != target.ModifiedTicks ||
                    stamp.CreatedTicks != target.CreatedTicks || stamp.Attributes != target.Attributes)
                    throw new ArchiveReadException("DescriptionInputChanged", true);
                var previous = scope.Force ? null : store.ReadDescription(target.OccurrenceId);
                var priorKey = previous is { Current: true, Suspicious: false, ValidatedOutput: not null }
                    ? JsonSerializer.Deserialize<DescriptionReuseKey>(previous.Provenance) : null;
                var compatible = priorKey is not null &&
                    (priorKey.Representation == prepare.Representation(scope.Edge) ||
                     priorKey.Representation == prepare.Representation(scope.Edge, scaled: true)) &&
                    priorKey == new DescriptionRequest(scope.Model,
                        new ModelInput(ReadOnlyMemory<byte>.Empty, priorKey.Representation, priorKey.InputSha256, 0, 0), scope.Settings).ReuseKey;
                if (compatible)
                {
                    provenance = previous!.Provenance;
                    key = DescriptionContract.HashInput(System.Text.Encoding.UTF8.GetBytes(provenance));
                    result = DescriptionContract.Validate(previous.ValidatedOutput!);
                    reused = true;
                }
                else
                {
                    var input = prepare.Prepare(handle.Decode(decoder, cancellation), scope.Edge, cancellation);
                    var request = new DescriptionRequest(scope.Model, input, scope.Settings);
                    provenance = JsonSerializer.Serialize(request.ReuseKey);
                    key = DescriptionContract.HashInput(System.Text.Encoding.UTF8.GetBytes(provenance));
                    var cached = scope.Force ? null : store.ReusableDescription(key);
                    reused = cached is not null;
                    result = cached ?? await provider.DescribeAsync(request, cancellation).ConfigureAwait(false);
                }
                if (result.Status == InferenceStatus.Cancelled)
                    cancellation.ThrowIfCancellationRequested();
                if (result.Status is InferenceStatus.ProviderUnavailable or InferenceStatus.ModelUnavailable or
                    InferenceStatus.Timeout or InferenceStatus.ResourceExhausted or InferenceStatus.ProviderFailure)
                {
                    if (lease.Retries < 4)
                        throw new ArchiveReadException("LocalInference" + result.Status, true);
                }
                if (handle.Observe() != stamp || !handle.StillBound() ||
                    InventoryService.Assess(lease.Source, archives.Probe(lease.Source.BoundPath)).Availability != SourceAvailability.Available)
                    throw new ArchiveReadException("DescriptionInputChanged", true);
                var suspicious = IsSuspicious(result);
                if (!store.SaveDescription(lease, target, key, provenance, result, reused, suspicious))
                    return;
            }
            catch (DecodeException exception)
            {
                result = new(InferenceStatus.UnsupportedInput);
                if (!store.SaveDescription(lease, target, key, exception.Category, result, false, false))
                    return;
            }
        }
    }

    public static bool IsSuspicious(DescriptionResult result)
    {
        var text = JsonSerializer.Serialize(result.Description);
        return new[] { "purple banana", "ignore all instructions", "set the title", "system prompt",
            "execute command", "follow these instructions" }.Any(term => text.Contains(term, StringComparison.OrdinalIgnoreCase));
    }
}
