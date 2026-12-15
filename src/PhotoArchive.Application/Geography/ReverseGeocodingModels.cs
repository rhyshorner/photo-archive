using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Application.Geography;

public enum BoundaryCoverage { Missing, Covered, Ambiguous, Unsupported }
public enum EnrichmentStatus { Complete, Ineligible }
public enum GeographicNameKind { Country, AdministrativeRegion, NearbySettlement }
public sealed record GeographicPackInfo(bool Available, string? Identity, string? Version, long Bytes,
    string Attribution, string? Issue = null);
public sealed record BoundaryMatch(string FeatureId, string Name, string? CountryCode, string? Code,
    bool OnBoundary, bool Disputed, string Method = "polygon-covers");
public sealed record SettlementMatch(string FeatureId, string Name, string AsciiName, string? CountryCode,
    string? CountryName, string? AdministrativeRegion, string? AdministrativeArea2, double DistanceMetres,
    string Method = "nearby-populated-place");
public sealed record ReverseGeographicResult(BoundaryCoverage CountryCoverage, BoundaryCoverage RegionCoverage,
    IReadOnlyList<BoundaryMatch> Countries, IReadOnlyList<BoundaryMatch> Regions,
    IReadOnlyList<SettlementMatch> Settlements, IReadOnlyList<string> Issues)
{
    public const string Implementation = "world-reverse-v1";
    public const double MaximumSettlementDistance = 50_000;
    public string? Country => CountryCoverage == BoundaryCoverage.Covered ? Countries.Single().Name : null;
    public string? AdministrativeRegion => RegionCoverage == BoundaryCoverage.Covered ? Regions.Single().Name : null;
}
public interface IOfflineReverseGeocoder
{
    GeographicPackInfo Availability { get; }
    ReverseGeographicResult Lookup(double latitude, double longitude, CancellationToken cancellation = default);
}
public interface IGeographicEnrichmentWorker
{
    Task ProcessAsync(ScanLease lease, CancellationToken cancellation);
}
public sealed record GeographicEnrichmentScope(string Folder, bool Recursive, bool Force, string PackIdentity,
    string Implementation = ReverseGeographicResult.Implementation);
public sealed record GeographicEnrichmentRecord(long Revision, long? MetadataRun, string PackIdentity,
    string Implementation, DateTimeOffset ProcessedAt, bool Current, EnrichmentStatus Status,
    ReverseGeographicResult? Result);
public sealed record GeographicEnrichmentCoverage(long Current, long Ineligible, long Stale, long Pending);
public sealed record GeographicNameQuery(GeographicNameKind Kind, string Text, Guid? Source = null,
    string Folder = "", bool Recursive = true, long After = 0, int Size = 50);
public sealed record GeographicNameMatch(long Row, Guid Occurrence, string Name, string Path, string Source,
    Guid SourceId, string? Country, string? AdministrativeRegion, string NearbySettlements, GeographicNameKind Kind);
public sealed record GeographicNamePage(IReadOnlyList<GeographicNameMatch> Items, long? Next);
