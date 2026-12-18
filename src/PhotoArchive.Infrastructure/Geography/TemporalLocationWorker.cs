using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;
namespace PhotoArchive.Infrastructure.Geography;
public sealed class TemporalLocationWorker(SqliteCatalogue store) : ITemporalLocationWorker
{
    public Task ProcessAsync(ScanLease lease, CancellationToken cancellation) => store.ProcessTemporalLocationsAsync(lease, cancellation);
}
