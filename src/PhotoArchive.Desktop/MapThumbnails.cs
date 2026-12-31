using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.VisualIdentity;
using PhotoArchive.Infrastructure.AiExperiments;

namespace PhotoArchive.Desktop;

internal sealed class MapThumbnails(SqliteCatalogue store)
{
    private static readonly SemaphoreSlim slots = new(2);
    private readonly Dictionary<(Guid Photo, long Revision, int Edge), byte[]> cache = [];
    public void Clear() { lock (cache) cache.Clear(); }

    public async Task<byte[]> ReadFace(long face, CancellationToken token, Guid? person = null, PersonCover? cover = null)
    {
        var identity = await Task.Run(() => store.IdentityFace(face), token);
        var bounds = person is { } id ? store.ConfirmedCoverDetection(id, face) : store.CurrentDetection(face);
        if (identity is null || bounds is null || person is null && !identity.Current)
            throw new ArchiveReadException("FacePreviewUnavailable");
        var bytes = await Read(new(0, identity.Photograph, identity.SourceId, identity.Name, identity.Path, ""), token, 1024, identity.Revision);
        return await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            if (store.IdentityFace(face) is not { } current || current.Photograph != identity.Photograph ||
                (person is null ? !current.Current : store.ConfirmedCoverDetection(person.Value, face) is null))
                throw new ArchiveReadException("FacePreviewChanged");
            using var full = SkiaSharp.SKBitmap.Decode(bytes);
            var side = Math.Clamp((int)Math.Round(Math.Max(bounds.Width * full.Width, bounds.Height * full.Height)
                * 1.55 / (cover?.Zoom ?? 1)), 1, Math.Min(full.Width, full.Height));
            var x = Math.Clamp((int)Math.Round((bounds.X + bounds.Width / 2) * full.Width - side / 2d), 0, full.Width - side);
            var y = Math.Clamp((int)Math.Round((bounds.Y + bounds.Height / 2) * full.Height - side / 2d), 0, full.Height - side);
            int Position(int center, int maximum, double shift) =>
                (int)Math.Round(center + (shift < 0 ? center : maximum - center) * shift);
            x = Position(x, full.Width - side, cover?.Horizontal ?? 0);
            y = Position(y, full.Height - side, cover?.Vertical ?? 0);
            using var crop = new SkiaSharp.SKBitmap();
            if (!full.ExtractSubset(crop, new(x, y, x + side, y + side))) throw new ArchiveReadException("FacePreviewUnavailable");
            using var encoded = crop.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            return encoded.ToArray();
        }, token);
    }

    public async Task<byte[]> Read(MapListItem item, CancellationToken token, int maximumEdge = 160,
        long? revision = null, string? physicalIdentity = null)
    {
        await slots.WaitAsync(token);
        try
        {
            return await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var (source, target) = store.OperationTarget(item.Occurrence);
                if (source.Id != item.Source || target.RelativePath != item.Path || revision.HasValue && target.Revision != revision)
                    throw new ArchiveReadException("PreviewChanged");
                var key = (item.Occurrence, target.Revision, maximumEdge);
                var files = new WindowsArchiveFileSystem();
                var probe = InventoryService.Assess(source, files.Probe(source.BoundPath));
                if (probe.Availability != SourceAvailability.Available || probe.Evidence is null)
                    throw new ArchiveReadException(probe.Availability == SourceAvailability.ReviewRequired ? "IdentityMismatch" : "SourceUnavailable");
                using var handle = new WindowsBinaryFiles(files).OpenVisual(probe.Evidence, item.Path);
                var stamp = handle.Observe();
                if (physicalIdentity is not null && stamp.PhysicalIdentity != physicalIdentity ||
                    stamp.Size != target.Size || stamp.ModifiedTicks != target.ModifiedAt.UtcTicks ||
                    stamp.CreatedTicks != target.CreatedAt?.UtcTicks || stamp.Attributes != target.Attributes)
                    throw new ArchiveReadException("PreviewChanged");
                lock (cache) if (cache.TryGetValue(key, out var saved))
                {
                    if (!handle.StillBound()) throw new ArchiveReadException("PreviewChanged");
                    return saved;
                }
                var decoder = SkiaImageDecoder.ForBrowsing(store.VisualPolicy, maximumEdge);
                var bytes = new ModelPreprocessor(decoder).Prepare(handle.Decode(decoder, token), maximumEdge, token).Png.ToArray();
                if (handle.Observe() != stamp || !handle.StillBound()) throw new ArchiveReadException("PreviewChanged");
                token.ThrowIfCancellationRequested();
                lock (cache)
                {
                    if (cache.Count >= 32 || cache.Values.Sum(x => x.Length) + bytes.Length > 8_000_000) cache.Clear();
                    if (bytes.Length <= 250_000) cache[key] = bytes;
                }
                return bytes;
            }, token);
        }
        finally { slots.Release(); }
    }
}
