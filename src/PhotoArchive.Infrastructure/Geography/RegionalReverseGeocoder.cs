using PhotoArchive.Application.Geography;

namespace PhotoArchive.Infrastructure.Geography;

public sealed class RegionalReverseGeocoder(IOfflineReverseGeocoder worldwide, LocalReverseGeocoder australia) : IOfflineReverseGeocoder, IOfflineBasemap
{
    public MapBasemap ReadBasemap(CancellationToken cancellation=default) => worldwide is IOfflineBasemap map ? map.ReadBasemap(cancellation) : new([],"Offline coordinate grid; worldwide basemap unavailable.");
    public GeographicPackInfo Availability
    {
        get
        {
            var world = worldwide.Availability; var regional = australia.Availability;
            // Worldwide-only identities deliberately stay compatible with the Phase 5B.1 cache.
            var identity = regional.Available ? "au-ensemble-guard-v1|world:" + (world.Identity ?? "missing") + "|au:" + regional.Identity : world.Identity;
            return new(world.Available || regional.Available, identity, (world.Version ?? "Worldwide unavailable") + "\n" + (regional.Version ?? "Australian pack unavailable"),
                world.Bytes + regional.Bytes, "Worldwide: " + world.Attribution + "\nAustralian: " + regional.Attribution,
                regional.Available ? null : "AustralianPackUnavailableWorldwideFallback", [world, regional]);
        }
    }
    public ReverseGeographicResult Lookup(double latitude, double longitude, CancellationToken cancellation = default) => LookupCore(latitude, longitude, null, cancellation);
    public ReverseGeographicResult Lookup(GeographicProjection projection, CancellationToken cancellation = default)
    {
        if (!projection.Searchable) throw new ArgumentException("Only resolved WGS84 observations are eligible.");
        return LookupCore(projection.Latitude!.Value, projection.Longitude!.Value, projection.AccuracyMetres, cancellation);
    }
    private ReverseGeographicResult LookupCore(double latitude, double longitude, double? accuracy, CancellationToken cancellation)
    {
        GeographicMath.ValidateCoordinate(latitude, longitude);
        var available = Availability;
        if (!available.Available) throw new InvalidOperationException("GeographicPackUnavailable");
        var world = worldwide.Availability.Available ? worldwide.Lookup(latitude, longitude, cancellation) :
            new ReverseGeographicResult(BoundaryCoverage.Missing, BoundaryCoverage.Missing, [], [], [], ["WorldwidePackUnavailable"]);
        if (!australia.Availability.Available) return world with { Issues = [.. world.Issues, "AustralianPackUnavailableWorldwideFallback"] };
        var regional = australia.LookupAustralia(latitude, longitude, accuracy, cancellation);
        var issues = world.Issues.ToList();
        if (regional.State.Coverage != BoundaryCoverage.Covered) issues.Add("AustralianStateUncertainOrMissingWorldwideEvidenceRetained");
        if (regional.Locality.Coverage != BoundaryCoverage.Covered) issues.Add("AustralianLocalityUncertainOrMissingNoNearestPlaceSubstitution");
        if (world.CountryCoverage == BoundaryCoverage.Covered && world.Country != "Australia" && regional.State.Coverage == BoundaryCoverage.Covered)
            issues.Add("ConflictingWorldwideCountryAndAustralianState");
        var general = world.RegionCoverage == BoundaryCoverage.Covered ? world.Regions.Single().Name : null;
        if (general is not null && regional.State.Name is { } state && !general.Equals(state, StringComparison.OrdinalIgnoreCase))
            issues.Add("DetailedStateDiffersFromWorldwideRegionBothRetained");
        return world with { Australia = regional, Issues = issues };
    }
}
