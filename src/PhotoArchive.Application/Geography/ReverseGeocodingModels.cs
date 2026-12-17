using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Application.Geography;

public enum BoundaryCoverage { Missing, Covered, Ambiguous, Unsupported }
public enum EnrichmentStatus { Complete, Ineligible }
public enum GeographicNameKind { Country, AdministrativeRegion, NearbySettlement, Locality, LocalGovernmentArea }
public sealed record GeographicPackInfo(bool Available, string? Identity, string? Version, long Bytes,
    string Attribution, string? Issue = null, IReadOnlyList<GeographicPackInfo>? Components = null);
public sealed record BoundaryMatch(string FeatureId, string Name, string? CountryCode, string? Code,
    bool OnBoundary, bool Disputed, string Method = "polygon-covers", string? AdministrativeRegion = null,
    string? Classification = null, string? SourceRecord = null, double? BoundaryDistanceLowerBoundMetres = null);
public sealed record RegionalBoundary(BoundaryCoverage Coverage, IReadOnlyList<BoundaryMatch> Matches)
{
    public string? Name => Coverage == BoundaryCoverage.Covered && Matches.Count == 1 ? Matches[0].Name : null;
}
public sealed record GeographicTransformation(string Method, string Version, string SourceCrs, string TargetCrs,
    double NominalDatumAccuracyMetres, double BoundaryGuardMetres, double? ObservedAccuracyMetres,
    string Assumptions, string Authority);
public sealed record AustralianGeography(string PackIdentity, string Release, RegionalBoundary State,
    RegionalBoundary Locality, RegionalBoundary LocalGovernmentArea, IReadOnlyList<SettlementMatch> Towns,
    GeographicTransformation Transformation, IReadOnlyList<string> Issues, RegionalBoundary? District = null);
public sealed record SettlementMatch(string FeatureId, string Name, string AsciiName, string? CountryCode,
    string? CountryName, string? AdministrativeRegion, string? AdministrativeArea2, double DistanceMetres,
    string Method = "nearby-populated-place", string? Classification = null);
public sealed record ReverseGeographicResult(BoundaryCoverage CountryCoverage, BoundaryCoverage RegionCoverage,
    IReadOnlyList<BoundaryMatch> Countries, IReadOnlyList<BoundaryMatch> Regions,
    IReadOnlyList<SettlementMatch> Settlements, IReadOnlyList<string> Issues, AustralianGeography? Australia = null)
{
    public const string Implementation = "world-reverse-v1";
    public const double MaximumSettlementDistance = 50_000;
    public string? Country => CountryCoverage == BoundaryCoverage.Covered ? Countries.Single().Name : null;
    public string? AdministrativeRegion => Australia?.State.Name ?? (RegionCoverage == BoundaryCoverage.Covered ? Regions.Single().Name : null);
    public string? Locality => Australia?.Locality.Name;
    public string? LocalGovernmentArea => Australia?.LocalGovernmentArea.Matches.Any(m => m.Classification == "Unincorporated area") == true ? null : Australia?.LocalGovernmentArea.Name;
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<SettlementMatch> EffectiveSettlements => Australia?.Towns.Count > 0 ? Australia.Towns : Settlements;
}
public interface IOfflineReverseGeocoder
{
    GeographicPackInfo Availability { get; }
    ReverseGeographicResult Lookup(double latitude, double longitude, CancellationToken cancellation = default);
    ReverseGeographicResult Lookup(GeographicProjection projection, CancellationToken cancellation = default)
        => Lookup(projection.Latitude!.Value, projection.Longitude!.Value, cancellation);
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
    string Folder = "", bool Recursive = true, long After = 0, int Size = 50, string? Region = null);
public sealed record GeographicNameMatch(long Row, Guid Occurrence, string Name, string Path, string Source,
    Guid SourceId, string? Country, string? AdministrativeRegion, string NearbySettlements, GeographicNameKind Kind,
    string? Locality = null, string? LocalGovernmentArea = null, string? RegionalFeature = null);
public sealed record GeographicNamePage(IReadOnlyList<GeographicNameMatch> Items, long? Next);
