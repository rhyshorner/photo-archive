using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.VisualIdentity;
using PhotoArchive.Infrastructure.AiExperiments;

namespace PhotoArchive.Desktop;

internal sealed class MapThumbnails(SqliteCatalogue store)
{
    private readonly SemaphoreSlim slots=new(2);
    private readonly Dictionary<(Guid,string),byte[]> cache=[];
    public void Clear() { lock(cache)cache.Clear(); }
    public async Task<byte[]> Read(MapListItem item,CancellationToken token)
    {
        var key=(item.Source,item.Path);lock(cache)if(cache.TryGetValue(key,out var saved))return saved;
        await slots.WaitAsync(token);
        try
        {
            var bytes=await Task.Run(()=>{
                token.ThrowIfCancellationRequested();var source=store.Source(item.Source);var files=new WindowsArchiveFileSystem();
                var probe=InventoryService.Assess(source,files.Probe(source.BoundPath));
                if(probe.Availability!=SourceAvailability.Available || probe.Evidence is null)throw new ArchiveReadException("PreviewUnavailable");
                using var handle=new WindowsBinaryFiles(files).OpenVisual(probe.Evidence,item.Path);var decoder=new SkiaImageDecoder(store.VisualPolicy);
                return new ModelPreprocessor(decoder).Prepare(handle.Decode(decoder,token),160,token).Png.ToArray();
            },token);
            token.ThrowIfCancellationRequested();lock(cache){if(cache.Count>=32 || cache.Values.Sum(x=>x.Length)+bytes.Length>8_000_000)cache.Clear();if(bytes.Length<=250_000)cache[key]=bytes;}return bytes;
        }
        finally { slots.Release(); }
    }
}
