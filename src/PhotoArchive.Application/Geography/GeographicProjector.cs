using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using PhotoArchive.Application.Metadata;

namespace PhotoArchive.Application.Geography;

public static partial class GeographicProjector
{
    public const int Version = 1;
    private static readonly HashSet<string> GpsTags = new(StringComparer.OrdinalIgnoreCase)
    { "GPSLatitude", "GPSLongitude", "GPSLatitudeRef", "GPSLongitudeRef", "GPSAltitude", "GPSAltitudeRef",
      "GPSMapDatum", "GPSHPositioningError", "GPSDateStamp", "GPSTimeStamp", "GPSDateTime" };

    public static GeographicProjection Project(MetadataRecord record)
    {
        var observations = new List<GeographicObservation>();
        foreach (var group in record.Evidence.Where(e => GpsTags.Contains(e.Tag.Tag))
            .GroupBy(e => (e.Origin, e.Companion, e.Tag.Container, e.Tag.Group)))
        {
            var tags = group.ToArray();
            var count = Math.Max(1, tags.Max(t => t.Repetition));
            for (var repetition = 1; repetition <= count; repetition++)
            {
                MetadataEvidence? Tag(string name) => tags.FirstOrDefault(e => e.Tag.Tag.Equals(name, StringComparison.OrdinalIgnoreCase) && e.Repetition == repetition)
                    ?? tags.FirstOrDefault(e => e.Tag.Tag.Equals(name, StringComparison.OrdinalIgnoreCase) && e.Repetition == 1);
                var issues = new List<string>();
                var lat = Tag("GPSLatitude"); var lon = Tag("GPSLongitude");
                var latitude = Coordinate(lat?.Tag.Raw, Text(Tag("GPSLatitudeRef")?.Tag.Raw), true, group.Key.Container == "exif", out var latIssue);
                var longitude = Coordinate(lon?.Tag.Raw, Text(Tag("GPSLongitudeRef")?.Tag.Raw), false, group.Key.Container == "exif", out var lonIssue);
                if (latIssue is not null) issues.Add("Latitude" + latIssue);
                if (lonIssue is not null) issues.Add("Longitude" + lonIssue);
                var state = latIssue == "Invalid" || lonIssue == "Invalid" ? GeographicState.Invalid :
                    latitude.HasValue && longitude.HasValue ? GeographicState.Valid : GeographicState.Incomplete;
                var datum = Text(Tag("GPSMapDatum")?.Tag.Raw)?.Trim();
                var datumState = string.IsNullOrWhiteSpace(datum) ? GeographicDatum.Unknown :
                    datum.Replace("-", "").Replace(" ", "").ToUpperInvariant() is "WGS84" or "EPSG:4326" ? GeographicDatum.Wgs84 : GeographicDatum.Unsupported;
                var height = Number(Tag("GPSAltitude")?.Tag.Raw);
                var heightRef = Text(Tag("GPSAltitudeRef")?.Tag.Raw);
                string? altitudeReference = heightRef switch { "0" or "Above Sea Level" => "above-sea-level", "1" or "Below Sea Level" => "below-sea-level", _ => null };
                if (Tag("GPSAltitude") is not null && height is null) issues.Add("InvalidAltitude");
                if (heightRef is not null && altitudeReference is null) { height = null; issues.Add("InvalidAltitudeReference"); }
                if (altitudeReference == "below-sea-level" && height.HasValue) height = -Math.Abs(height.Value);
                if (altitudeReference == "above-sea-level" && height < 0) { height = null; issues.Add("ConflictingAltitudeSign"); }
                var accuracy = Number(Tag("GPSHPositioningError")?.Tag.Raw);
                if (Tag("GPSHPositioningError") is not null && (accuracy is null || accuracy < 0))
                { accuracy = null; issues.Add("InvalidAccuracy"); }
                var utc = Timestamp(Tag("GPSDateStamp")?.Tag.Raw, Tag("GPSTimeStamp")?.Tag.Raw, Tag("GPSDateTime")?.Tag.Raw);
                if ((Tag("GPSDateStamp") is not null || Tag("GPSTimeStamp") is not null || Tag("GPSDateTime") is not null) && utc is null) issues.Add("IncompleteOrInvalidGpsTime");
                observations.Add(new(group.Key.Origin, group.Key.Companion, group.Key.Container, group.Key.Group,
                    latitude, longitude.HasValue ? GeographicMath.Longitude(longitude.Value) : null, height, altitudeReference,
                    utc, accuracy, datum, datumState, state, tags.Select(t => t.Id).ToArray(), issues));
            }
        }
        var conflicts = new List<string>();
        T? Effective<T>(string field, IEnumerable<T?> values) where T : struct
        {
            var distinct = values.Where(v => v.HasValue).Distinct().ToArray();
            if (distinct.Length > 1) conflicts.Add(field);
            return distinct.Length == 1 ? distinct[0] : null;
        }
        string? EffectiveText(string field, IEnumerable<string?> values)
        {
            var distinct = values.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.Ordinal).ToArray();
            if (distinct.Length > 1) conflicts.Add(field);
            return distinct.Length == 1 ? distinct[0] : null;
        }
        var y = Effective("latitude", observations.Select(o => o.Latitude));
        var x = Effective("longitude", observations.Select(o => o.Longitude));
        // Missing/unsupported datums are retained; none is silently converted to WGS84.
        var datums = observations.Select(o => o.DatumState == GeographicDatum.Wgs84 ? "WGS84" : o.Datum).ToArray();
        var selectedDatum = EffectiveText("datum", datums);
        var selectedDatumState = observations.Any(o => o.DatumState == GeographicDatum.Unknown) ? GeographicDatum.Unknown :
            observations.Any(o => o.DatumState == GeographicDatum.Unsupported) ? GeographicDatum.Unsupported :
            observations.Count > 0 ? GeographicDatum.Wgs84 : GeographicDatum.Unknown;
        var altitude = Effective("altitude", observations.Select(o => o.AltitudeMetres));
        var altitudeRef = EffectiveText("altitudeReference", observations.Select(o => o.AltitudeReference));
        var timestamp = EffectiveText("gpsTime", observations.Select(o => o.Utc));
        var horizontal = Effective("accuracy", observations.Select(o => o.AccuracyMetres));
        var resolvedState = observations.Count == 0 ? GeographicState.Missing :
            conflicts.Any(c => c is "latitude" or "longitude" or "datum") ? GeographicState.Conflicting :
            observations.Any(o => o.State == GeographicState.Invalid) ? GeographicState.Invalid :
            observations.Any(o => o.State == GeographicState.Incomplete) ? GeographicState.Incomplete : GeographicState.Valid;
        if (record.Status == MetadataStatus.Failed && observations.Count > 0) resolvedState = GeographicState.Invalid;
        var locations = record.Assertions.Where(a => a.Field is "country" or "state" or "city" or "sublocation" or "location")
            .Select(a => new GeographicText(a.Field, a.Qualifier, a.Value.Clone(), a.EvidenceIds)).ToArray();
        var notes = observations.SelectMany(o => o.Issues).Distinct().ToList();
        if (y == 0 && x == 0) notes.Add("ZeroCoordinatePairReview");
        return new(resolvedState, y, x, altitude, altitudeRef, timestamp, horizontal, selectedDatum, selectedDatumState,
            observations, locations, conflicts, notes);
    }

    public static double? Coordinate(JsonElement? raw, string? reference, bool latitude, bool requireReference, out string? issue)
    {
        issue = null;
        if (raw is null || raw.Value.ValueKind == JsonValueKind.Null) { issue = "Missing"; return null; }
        string? direction = (string.IsNullOrWhiteSpace(reference) ? null : reference.Trim().ToUpperInvariant()) switch
        { "NORTH" => "N", "SOUTH" => "S", "EAST" => "E", "WEST" => "W", var other => other };
        double[] parts;
        if (raw.Value.ValueKind == JsonValueKind.Array)
            parts = raw.Value.EnumerateArray().Select(v => Number(v) ?? double.NaN).ToArray();
        else if (raw.Value.ValueKind == JsonValueKind.Number)
            parts = [Number(raw) ?? double.NaN];
        else
        {
            var value = Text(raw)?.Trim() ?? "";
            if (value.Length > 160) { issue = "Invalid"; return null; }
            if (value.Length > 0 && "NSEW".Contains(char.ToUpperInvariant(value[^1])))
            {
                var suffix = char.ToUpperInvariant(value[^1]).ToString();
                if (direction is not null && suffix != direction) { issue = "Invalid"; return null; }
                direction = suffix; value = value[..^1].Trim();
            }
            value = value.Replace("deg", " ", StringComparison.OrdinalIgnoreCase);
            var pieces = DmsSeparator().Split(value).Where(s => s.Length > 0).ToArray();
            parts = pieces.Select(s => Number(JsonSerializer.SerializeToElement(s)) ?? double.NaN).ToArray();
        }
        var positive = latitude ? "N" : "E"; var negative = latitude ? "S" : "W";
        if (parts.Length is < 1 or > 3 || parts.Any(p => !double.IsFinite(p)) ||
            parts.Skip(1).Any(p => p < 0 || p >= 60) || (parts.Length > 1 && Math.Abs(parts[0]) % 1 != 0) ||
            direction is not null && direction != positive && direction != negative || direction == positive && parts[0] < 0)
        { issue = "Invalid"; return null; }
        if (requireReference && direction is null) { issue = "MissingHemisphere"; return null; }
        var result = Math.Abs(parts[0]) + (parts.Length > 1 ? parts[1] / 60 : 0) + (parts.Length > 2 ? parts[2] / 3600 : 0);
        if (result > (latitude ? 90 : 180)) { issue = "Invalid"; return null; }
        return direction == negative || direction is null && parts[0] < 0 ? -result : result;
    }
    private static double? Number(JsonElement? value)
    {
        if (value is null) return null;
        var text = value.Value.ValueKind == JsonValueKind.String ? value.Value.GetString() : value.Value.GetRawText();
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)) return number;
        var pair = text?.Split('/');
        if (pair is { Length: 2 } && double.TryParse(pair[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var a) &&
            double.TryParse(pair[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var b) && b != 0 && double.IsFinite(a / b)) return a / b;
        return null;
    }
    private static string? Text(JsonElement? value) => value is null || value.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null :
        value.Value.ValueKind == JsonValueKind.String ? value.Value.GetString() : value.Value.GetRawText();
    private static string? Timestamp(JsonElement? date, JsonElement? time, JsonElement? combined)
    {
        if (Text(combined) is { } instant)
        {
            var utcFormat = instant.EndsWith('Z');
            var formats = utcFormat ? new[] { "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", "yyyy:MM:dd HH:mm:ss.FFFFFFF'Z'" } :
                ["yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", "yyyy:MM:dd HH:mm:ss.FFFFFFFzzz"];
            if (DateTimeOffset.TryParseExact(instant, formats, CultureInfo.InvariantCulture,
                utcFormat ? DateTimeStyles.AssumeUniversal : DateTimeStyles.None, out var utc))
                return utc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        }
        if (!DateOnly.TryParseExact(Text(date), ["yyyy:MM:dd", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return null;
        var clock = Text(time)?.TrimEnd('Z');
        if (time is { ValueKind: JsonValueKind.Array })
        {
            var values = time.Value.EnumerateArray().Select(v => Number(v)).ToArray();
            if (values.Length != 3 || values.Any(v => v is null)) return null;
            clock = FormattableString.Invariant($"{values[0]:00}:{values[1]:00}:{values[2]:00.#######}");
        }
        return TimeOnly.TryParseExact(clock, ["HH:mm:ss", "HH:mm:ss.FFFFFFF"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var tod)
            ? new DateTimeOffset(day.ToDateTime(tod, DateTimeKind.Utc)).ToString("O", CultureInfo.InvariantCulture) : null;
    }
    [GeneratedRegex("[\\s,°'\"′″:]+", RegexOptions.CultureInvariant)]
    private static partial Regex DmsSeparator();
}
