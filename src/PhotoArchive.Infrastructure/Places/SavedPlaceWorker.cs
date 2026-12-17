using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Places;
using PhotoArchive.Infrastructure.Inventory;
namespace PhotoArchive.Infrastructure.Places;
public sealed class SavedPlaceWorker(SqliteCatalogue catalogue) : ISavedPlaceWorker
{
    public Task ProcessAsync(ScanLease lease, CancellationToken cancellation) => catalogue.ProcessSavedPlacesAsync(lease, cancellation);
}
