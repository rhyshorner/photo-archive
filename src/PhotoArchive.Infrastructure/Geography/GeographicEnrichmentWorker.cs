using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Infrastructure.Geography;

public sealed class GeographicEnrichmentWorker(SqliteCatalogue store, IOfflineReverseGeocoder geocoder) : IGeographicEnrichmentWorker
{
    public async Task ProcessAsync(ScanLease lease, CancellationToken cancellation)
    {
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            var (scope, target) = store.NextEnrichment(lease);
            var pack = geocoder.Availability;
            if (!pack.Available) throw new ArchiveReadException("GeographicPackUnavailable");
            if (pack.Identity != scope.PackIdentity || scope.Implementation != ReverseGeographicResult.Implementation)
                throw new ArchiveReadException("GeographicPackChanged");
            if (target is null) { store.Finish(lease, false, null); return; }
            ReverseGeographicResult? result = null; var reused = false;
            var key = SqliteCatalogue.GeographicLookupKey(target, pack.Identity!);
            if (target.Geography is { Current: true, Projection.Searchable: true } geography)
            {
                if (!scope.Force) result = store.ReusableEnrichment(key);
                reused = result is not null;
                try
                {
                    result ??= geocoder.Lookup(geography.Projection, cancellation);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException)
                {
                    throw new ArchiveReadException("GeographicLookupFailed");
                }
            }
            cancellation.ThrowIfCancellationRequested();
            if (geocoder.Availability.Identity != pack.Identity) throw new ArchiveReadException("GeographicPackChanged");
            if (!store.SaveEnrichment(lease, target, pack.Identity!, key, result, reused)) return;
            await Task.Yield();
        }
    }
}
