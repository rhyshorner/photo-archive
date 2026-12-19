using System.Text.Json;
using PhotoArchive.Application.Metadata;

namespace PhotoArchive.Application.Geography;

public enum GeographicState { Missing, Valid, Invalid, Conflicting, Incomplete, Stale }
public enum GeographicDatum { Unknown, Wgs84, Unsupported }
public sealed record GeographicObservation(string Origin, string? Companion, string Container, string Group,
    double? Latitude, double? Longitude, double? AltitudeMetres, string? AltitudeReference,
    string? Utc, double? AccuracyMetres, string? Datum, GeographicDatum DatumState,
    GeographicState State, IReadOnlyList<int> EvidenceIds, IReadOnlyList<string> Issues);
public sealed record GeographicText(string Field, string? Qualifier, JsonElement Value, IReadOnlyList<int> EvidenceIds);
public sealed record GeographicProjection(GeographicState State, double? Latitude, double? Longitude,
    double? AltitudeMetres, string? AltitudeReference, string? Utc, double? AccuracyMetres,
    string? Datum, GeographicDatum DatumState, IReadOnlyList<GeographicObservation> Observations,
    IReadOnlyList<GeographicText> Locations, IReadOnlyList<string> Conflicts, IReadOnlyList<string> Issues,
    int Version = GeographicProjector.Version)
{
    public bool Searchable => State == GeographicState.Valid && DatumState == GeographicDatum.Wgs84;
    public string Kind => "original-observed";
}
public sealed record GeographicRecord(Guid Occurrence, long Revision, long MetadataRun, bool Current,
    GeographicProjection Projection);
public sealed record GeographicCoverage(long Missing, long Valid, long Invalid, long Conflicting, long Incomplete,
    long Stale, long Searchable, long UnknownOrUnsupportedDatum);
public sealed record GeographicFilter(GeographicState? State = null, bool? Searchable = null);
public sealed record GeographicBox(double South, double West, double North, double East);
public sealed record GeographicQuery(GeographicBox? Box = null, double? Latitude = null, double? Longitude = null,
    double? RadiusMetres = null, Guid? Source = null, string Folder = "", bool Recursive = true,
    long After = 0, int Size = 50, MapBrowseFilter? Browse = null);
public sealed record GeographicMatch(long Row, Guid Occurrence, string Name, string Path, string Source,
    double Latitude, double Longitude, double? DistanceMetres, Guid SourceId = default);
public sealed record GeographicPage(IReadOnlyList<GeographicMatch> Items, long? Next);
public sealed record GeographicRebuild(long Updated, long Reused);
public interface IGeographicCatalogue
{
    GeographicRecord? ReadGeography(Guid occurrence);
    GeographicCoverage GeographicCounts(Guid? source = null);
    GeographicPage SearchGeography(GeographicQuery query, CancellationToken cancellation = default);
    Task<GeographicRebuild> RebuildGeographyAsync(Guid? source = null, string folder = "", bool recursive = true,
        CancellationToken cancellation = default);
}

public static class GeographicMath
{
    public const double EarthRadiusMetres = 6_371_008.8;
    private const double Radians = Math.PI / 180;
    public static double Longitude(double value) => value == 180 ? -180 : value;
    public static void ValidateCoordinate(double latitude, double longitude)
    {
        if (!double.IsFinite(latitude) || !double.IsFinite(longitude) || latitude is < -90 or > 90 || longitude is < -180 or > 180)
            throw new ArgumentException("Enter latitude -90 to 90 and longitude -180 to 180.");
    }
    public static void ValidateBox(GeographicBox box)
    {
        ValidateCoordinate(box.South, box.West); ValidateCoordinate(box.North, box.East);
        if (box.South > box.North) throw new ArgumentException("South must not exceed north.");
    }
    public static double DistanceMetres(double latitude, double longitude, double otherLatitude, double otherLongitude)
    {
        ValidateCoordinate(latitude, longitude); ValidateCoordinate(otherLatitude, otherLongitude);
        if (latitude == otherLatitude && Longitude(longitude) == Longitude(otherLongitude)) return 0;
        if (latitude == otherLatitude && Math.Abs(latitude) == 90) return 0;
        var sinLat = Math.Sin((otherLatitude - latitude) * Radians / 2);
        var sinLon = Math.Sin((otherLongitude - longitude) * Radians / 2);
        var a = sinLat * sinLat + Math.Cos(latitude * Radians) * Math.Cos(otherLatitude * Radians) * sinLon * sinLon;
        return 2 * EarthRadiusMetres * Math.Asin(Math.Sqrt(Math.Clamp(a, 0, 1)));
    }
    public static GeographicBox RadiusBox(double latitude, double longitude, double metres)
    {
        ValidateCoordinate(latitude, longitude);
        if (!double.IsFinite(metres) || metres < 0) throw new ArgumentException("Enter a finite non-negative radius.");
        var angle = Math.Min(Math.PI, metres / EarthRadiusMetres);
        var south = Math.Max(-90, latitude - angle / Radians - 1e-10);
        var north = Math.Min(90, latitude + angle / Radians + 1e-10);
        if (south <= -90 || north >= 90) return new(south, -180, north, 180);
        var delta = Math.Asin(Math.Clamp(Math.Sin(angle) / Math.Cos(latitude * Radians), -1, 1)) / Radians + 1e-10;
        static double Wrap(double value) => (value + 540) % 360 - 180;
        return new(south, Wrap(longitude - delta), north, Wrap(longitude + delta));
    }
}
