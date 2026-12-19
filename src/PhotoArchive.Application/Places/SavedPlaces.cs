using System.Globalization;
using System.Text.Json;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;

namespace PhotoArchive.Application.Places;

public enum PlaceDecision { None, Confirmed, Rejected }
public enum PlaceAssociationState { Suggested, Confirmed, Rejected, Uncertain, Stale }
public enum PlaceSpatialState { Inside, Outside, Boundary, Unavailable }
public enum PlaceTemporalState { Unrestricted, Within, Outside, Unknown, Conflicting }
public sealed record PlaceDefinition(double Latitude, double Longitude, double RadiusMetres = 100,
    DateOnly? Start = null, DateOnly? End = null);
public sealed record SavedPlace(Guid Id, string Name, string? Description, string? Category,
    string[] Aliases, PlaceDefinition Definition, Guid? Parent, bool Archived,
    long DefinitionRevision, long EditVersion, DateTimeOffset CreatedAt, DateTimeOffset ModifiedAt)
{
    public override string ToString() => $"{Name} · {Category ?? "uncategorised"} · {Id.ToString("N")[..8]}{(Archived ? " · archived" : "")}";
}
public sealed record PlaceEvidence(long OccurrenceRevision, long? MetadataRun, long DefinitionRevision,
    PlaceSpatialState Spatial, double? DistanceMetres, double? AccuracyMetres,
    PlaceTemporalState Temporal, string CaptureEvidence, DateTimeOffset ProcessedAt,
    string Method = "wgs84-spherical-circle", int Implementation = PlaceMatcher.Version,
    double? Latitude = null, double? Longitude = null, int CoordinateProjectionVersion = GeographicProjector.Version);
public sealed record PlaceAssociation(long Row, Guid Occurrence, Guid SourceId, string Name, string Path,
    string Source, SavedPlace Place, PlaceDecision Decision, PlaceEvidence? Evidence,
    PlaceAssociationState State, bool Review);
public sealed record PlaceSearch(Guid? Place = null, string Text = "", string Category = "",
    PlaceAssociationState? State = null, bool IncludeChildren = false, bool Archived = false,
    Guid? Source = null, string Folder = "", bool Recursive = false, long After = 0, int Size = 50);
public sealed record PlacePage(IReadOnlyList<PlaceAssociation> Items, long? Next);
public sealed record PlaceCounts(long Suggested, long Confirmed, long Rejected, long Uncertain, long Review)
{
    public long Total => Suggested + Confirmed + Rejected + Uncertain + Review;
}
public interface ISavedPlaceWorker { Task ProcessAsync(ScanLease lease, CancellationToken cancellation); }
public interface ISavedPlaceCatalogue
{
    SavedPlace SavePlace(SavedPlace place);
    SavedPlace? ReadPlace(Guid id);
    IReadOnlyList<SavedPlace> Places(string text = "", bool archived = false, string category = "");
    PlacePage SearchPlaces(PlaceSearch query);
    void DecidePlaces(Guid place, IReadOnlyList<Guid> occurrences, PlaceDecision decision);
}
public static class PlaceMatcher
{
    public const int Version = 1;
    public const double DefaultAccuracyMetres = 25;
    public const double MaximumRadiusMetres = 1_000_000;
    public static readonly string[] CategorySuggestions = ["Residence", "Workplace", "School", "Accommodation", "Recreation", "Landmark"];
    public static void Validate(PlaceDefinition definition)
    {
        GeographicMath.ValidateCoordinate(definition.Latitude, definition.Longitude);
        if (!double.IsFinite(definition.RadiusMetres) || definition.RadiusMetres is < 1 or > MaximumRadiusMetres)
            throw new ArgumentException("Radius must be between 1 and 1,000,000 metres.");
        if (definition.Start.HasValue && definition.End.HasValue && definition.Start > definition.End)
            throw new ArgumentException("The start date must not follow the end date.");
    }
    public static PlaceEvidence Match(SavedPlace place, GeographicRecord? geography, MetadataRecord? metadata,
        long revision, long? run, DateTimeOffset now)
    {
        var projection = geography is { Current: true, Projection.Searchable: true } ? geography.Projection : null;
        double? accuracy = projection is null ? null : projection.AccuracyMetres ?? DefaultAccuracyMetres;
        double? distance = projection is null ? null : GeographicMath.DistanceMetres(place.Definition.Latitude,
            place.Definition.Longitude, projection.Latitude!.Value, projection.Longitude!.Value);
        var spatial = distance is null ? PlaceSpatialState.Unavailable : distance + accuracy < place.Definition.RadiusMetres
            ? PlaceSpatialState.Inside : distance - accuracy > place.Definition.RadiusMetres ? PlaceSpatialState.Outside : PlaceSpatialState.Boundary;
        var (temporal, evidence) = Temporal(place.Definition, metadata);
        return new(revision, run, place.DefinitionRevision, spatial, distance, accuracy, temporal, evidence, now,
            Latitude: projection?.Latitude, Longitude: projection?.Longitude);
    }
    public static (PlaceTemporalState State, string Evidence) Temporal(PlaceDefinition place, MetadataRecord? metadata)
    {
        var captures = metadata?.Assertions.Where(a => a.Field == "date" && a.Qualifier == "capture")
            .Select(a => a.Value).ToArray() ?? [];
        return Temporal(place, captures, metadata?.Conflicts.Any(c => c.Contains("date", StringComparison.OrdinalIgnoreCase) && c.Contains("capture", StringComparison.OrdinalIgnoreCase)) == true,
            metadata?.Status is not (MetadataStatus.Stale or MetadataStatus.Failed));
    }
    public static (PlaceTemporalState State, string Evidence) Temporal(PlaceDefinition place, JsonElement[] captures, bool conflicting, bool current)
    {
        var evidence = JsonSerializer.Serialize(captures);
        if (place.Start is null && place.End is null) return (PlaceTemporalState.Unrestricted, evidence);
        var distinct = captures.Select(v => v.GetRawText()).Distinct().ToArray();
        if (distinct.Length > 1 || conflicting)
            return (PlaceTemporalState.Conflicting, evidence);
        if (captures.Length == 0 || !current) return (PlaceTemporalState.Unknown, evidence);
        var value = captures[0];
        if (!value.TryGetProperty("local", out var local)) return (PlaceTemporalState.Unknown, evidence);
        var text = local.GetString() ?? "";
        if (text.Length < 4 || !int.TryParse(text[..4], out var year) || year is < 1 or > 9999) return (PlaceTemporalState.Unknown, evidence);
        var precision = value.TryGetProperty("precision", out var p) ? p.GetString() : null;
        DateOnly first, last;
        try
        {
            if (precision == "year") { first = new(year, 1, 1); last = new(year, 12, 31); }
            else if (precision == "month" && text.Length >= 7 && int.TryParse(text.Substring(5, 2), out var month))
            { first = new(year, month, 1); last = new(year, month, DateTime.DaysInMonth(year, month)); }
            else if (text.Length >= 10 && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out first))
            {
                last = first;
                // An unzoned clock near a validity boundary cannot silently prove a civil-date match.
                if (text.Length > 10 && (!value.TryGetProperty("offset", out var offset) || offset.ValueKind == JsonValueKind.Null))
                { if (first > DateOnly.MinValue) first = first.AddDays(-1); if (last < DateOnly.MaxValue) last = last.AddDays(1); }
            }
            else return (PlaceTemporalState.Unknown, evidence);
        }
        catch (ArgumentOutOfRangeException) { return (PlaceTemporalState.Unknown, evidence); }
        var start = place.Start ?? DateOnly.MinValue; var end = place.End ?? DateOnly.MaxValue;
        return (last < start || first > end ? PlaceTemporalState.Outside : first >= start && last <= end ? PlaceTemporalState.Within : PlaceTemporalState.Unknown, evidence);
    }
}
