using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed class EventWorker(SqliteCatalogue store) : IEventWorker
{
    public Task ProcessAsync(ScanLease lease, CancellationToken cancellation) => Task.Run(() => store.RunEventDiscovery(lease, cancellation), cancellation);
}
