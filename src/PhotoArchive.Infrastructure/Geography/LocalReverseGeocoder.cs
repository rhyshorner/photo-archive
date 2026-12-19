using Microsoft.Data.Sqlite;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Prepared;
using NetTopologySuite.IO;
using PhotoArchive.Application.Geography;

namespace PhotoArchive.Infrastructure.Geography;

// This adapter has no network dependency. Acquisition is a separate, explicitly invoked developer utility.
public sealed partial class LocalReverseGeocoder : IOfflineReverseGeocoder, IOfflineBasemap, IDisposable
{
    private readonly string? directory;
    private readonly bool australian;
    private long cachedBytes;
    private readonly Dictionary<long, NetTopologySuite.Operation.Distance.IndexedFacetDistance> distances = [];
    private readonly GeographicPackDescriptor? staged;
    private readonly object gate = new();
    private SqliteConnection? connection;
    private FileStream? immutable;
    private GeographicPackInfo info = new(false, null, null, 0, "Natural Earth public domain; GeoNames CC BY 4.0", "PackNotInstalled");
    private string? pointerStamp;
    private string? regionalRelease;
    private readonly Dictionary<long, IPreparedGeometry> prepared = [];
    private bool disposed;
    private string ExpectedAttribution => australian ? "Geoscape Administrative Boundaries; CC BY 4.0. Install the approved Australian pack to view its full attribution." : "Natural Earth public domain; GeoNames CC BY 4.0";
    public LocalReverseGeocoder(string? directory, GeographicPackDescriptor? staged = null, bool australian = false) { this.directory = directory; this.staged = staged; this.australian = australian; info = info with { Attribution = ExpectedAttribution }; }
    public GeographicPackInfo Availability { get { lock (gate) { Refresh(); return info; } } }
    private void Refresh()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (directory is null) return;
        try
        {
            var pointer = GeographicPackFiles.Child(directory, "active.json");
            var stamp = staged is not null ? "staged" : new FileInfo(pointer).LastWriteTimeUtc.Ticks + ":" + new FileInfo(pointer).Length;
            if (stamp == pointerStamp && connection is not null && immutable is not null && new FileInfo(immutable.Name).Length == immutable.Length) return;
            Close(); pointerStamp = null;
            var descriptor = staged ?? GeographicPackFiles.ReadDescriptor(directory);
            if (australian && descriptor.Metadata?.Australia is null) throw new InvalidDataException("AustralianManifestMissing");
            var file = GeographicPackFiles.Child(directory, descriptor.File);
            if (descriptor.Metadata is null || descriptor.Metadata.Acquisition?.Sources is null || descriptor.Metadata.Schema != GeographicPackFiles.Schema || descriptor.Metadata.Importer != (australian ? AustralianPackBuilder.Importer : GeographicPackFiles.Importer) ||
                descriptor.Bytes <= 0 || descriptor.Bytes > (australian ? AustralianPackBuilder.MaximumBytes : GeographicPackFiles.MaximumPackBytes) || new FileInfo(file).Length != descriptor.Bytes)
                throw new InvalidDataException("PackManifestInvalid");
            immutable = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (GeographicPackFiles.Hash(file) != descriptor.Sha256) throw new InvalidDataException("PackHashInvalid");
            connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()); connection.Open();
            using var check = connection.CreateCommand();
            check.CommandText = "PRAGMA query_only=ON; PRAGMA trusted_schema=OFF; PRAGMA quick_check";
            if ((string?)check.ExecuteScalar() != "ok") throw new InvalidDataException("PackDatabaseInvalid");
            check.CommandText = "SELECT rtreecheck('boundaries')||rtreecheck('settlements')";
            if ((string?)check.ExecuteScalar() != "okok") throw new InvalidDataException("PackIndexInvalid");
            check.CommandText = "PRAGMA user_version";
            if ((long)check.ExecuteScalar()! != GeographicPackFiles.Schema) throw new InvalidDataException("PackSchemaUnsupported");
            var actual = GeographicPackBuilder.ReadMetadata(file);
            if (System.Text.Json.JsonSerializer.Serialize(actual) != System.Text.Json.JsonSerializer.Serialize(descriptor.Metadata)) throw new InvalidDataException("PackMetadataMismatch");
            pointerStamp = stamp;
            regionalRelease = actual.Australia?.Release;
            info = australian ? new(true, descriptor.Identity, "Geoscape " + actual.Australia!.Release + "; GDA2020; per-layer releases retained", descriptor.Bytes, actual.Acquisition.RegionalNotice ?? "") : new(true, descriptor.Identity, "Natural Earth 5.1.1; GeoNames " + string.Join(", ", actual.Acquisition.Sources.Where(s => s.Dataset == "GeoNames").Select(s => s.Version).Distinct()),
                descriptor.Bytes, actual.Acquisition.NaturalEarthNotice + "\nGeoNames https://www.geonames.org/ CC BY 4.0 https://creativecommons.org/licenses/by/4.0/; filtered and indexed. " +
                "Generalised de facto boundaries; nearby places are suggestions, never containing city or suburb assertions.");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or SqliteException or System.Text.Json.JsonException or ArgumentException or InvalidOperationException)
        { Close(); pointerStamp = null; info = new(false, null, null, 0, ExpectedAttribution, "PackMissingOrInvalid"); }
    }
    public ReverseGeographicResult Lookup(double latitude, double longitude, CancellationToken cancellation = default)
    {
        GeographicMath.ValidateCoordinate(latitude, longitude);
        lock (gate)
        {
            Refresh(); cancellation.ThrowIfCancellationRequested();
            if (!info.Available) throw new InvalidOperationException("GeographicPackUnavailable");
            var countries = Boundaries(latitude, longitude, 0, cancellation);
            var regions = Boundaries(latitude, longitude, 1, cancellation);
            // A region's parent code cannot fill a missing country; conflicting hierarchies stay uncertain.
            if (countries.Coverage == BoundaryCoverage.Covered && regions.Coverage == BoundaryCoverage.Covered &&
                countries.Matches[0].CountryCode is { } country && regions.Matches[0].CountryCode is { } parent && country != parent)
                regions = (BoundaryCoverage.Ambiguous, regions.Matches);
            var issues = new List<string>();
            if (Math.Abs(latitude) == 90) issues.Add("ExactPoleLongitudeIndeterminate");
            return new(countries.Coverage, regions.Coverage, countries.Matches, regions.Matches, Nearby(latitude, longitude, cancellation), issues);
        }
    }
    public AustralianGeography LookupAustralia(double latitude, double longitude, double? accuracy, CancellationToken cancellation = default)
    {
        GeographicMath.ValidateCoordinate(latitude, longitude);
        lock (gate)
        {
            Refresh();
            if (!australian || !info.Available) throw new InvalidOperationException("AustralianPackUnavailable");
            var guard = Math.Max(50, (accuracy is >= 0 && double.IsFinite(accuracy.Value) ? accuracy.Value : 25) + 3 + 20);
            RegionalBoundary Boundary(int level) { var found = Boundaries(latitude, longitude, level, cancellation, guard); return new(found.Coverage, found.Matches); }
            var state = Boundary(1); var allLocalities = Boundary(2); var lga = Boundary(3);
            RegionalBoundary Classified(IEnumerable<BoundaryMatch> candidates)
            {
                var matches = candidates.ToArray();
                return new(allLocalities.Coverage == BoundaryCoverage.Unsupported ? BoundaryCoverage.Unsupported : matches.Length == 0 ? BoundaryCoverage.Missing :
                    matches.Length > 1 || matches.Any(m => m.OnBoundary || m.Disputed) ? BoundaryCoverage.Ambiguous : BoundaryCoverage.Covered, matches);
            }
            // Geoscape explicitly supplies ACT districts as a different hierarchy, overlapping gazetted suburbs.
            var locality = Classified(allLocalities.Matches.Where(m => m.Classification != "District"));
            var district = Classified(allLocalities.Matches.Where(m => m.Classification == "District"));
            var issues = new List<string> { "ApproximateDatumAndUnknownEpoch", "DatasetPositionalAccuracyVaries", "GuardIsConservativePolicyNotGuaranteedAccuracy" };
            if (state.Coverage == BoundaryCoverage.Covered)
            {
                if (locality.Coverage == BoundaryCoverage.Covered && locality.Matches[0].Code != state.Matches[0].Code)
                { locality = locality with { Coverage = BoundaryCoverage.Ambiguous }; issues.Add("ConflictingAustralianLocalityState"); }
                if (lga.Coverage == BoundaryCoverage.Covered && lga.Matches[0].Code != state.Matches[0].Code)
                { lga = lga with { Coverage = BoundaryCoverage.Ambiguous }; issues.Add("ConflictingAustralianLgaState"); }
            }
            return new(info.Identity!, regionalRelease ?? "unknown", state, locality, lga, Nearby(latitude, longitude, cancellation),
                new("inverse EPSG:8450 null/copy approximation", "au-ensemble-guard-v1", "EPSG:4326 WGS84 ensemble", "EPSG:7844 GDA2020", 3, guard, accuracy,
                    "Unknown WGS84 realisation/epoch; nominal 3 m datum operation, 25 m assumed GPS accuracy when absent, 20 m operational dataset allowance, minimum 50 m guard. Not a guaranteed error bound or survey accuracy.",
                    "https://epsg.io/8450; https://www.nsw.gov.au/environment-land-and-water/surveying/geodesy-and-geocentric-datum-of-australia/gda2020"),
                issues, district);
        }
    }
    private (BoundaryCoverage Coverage, IReadOnlyList<BoundaryMatch> Matches) Boundaries(double latitude, double longitude, int level, CancellationToken cancellation, double guardMetres = 0)
    {
        var matches = new Dictionary<string, BoundaryMatch>(); var unsupported = false;
        var marginY = guardMetres / 110000;
        var marginX = guardMetres / (110000 * Math.Max(0.001, Math.Cos((Math.Abs(latitude) + .1) * Math.PI / 180)));
        foreach (var x in new[] { GeographicMath.Longitude(longitude), GeographicMath.Longitude(longitude) - 360, GeographicMath.Longitude(longitude) + 360 })
        {
            using var q = connection!.CreateCommand(); q.CommandText = """
                SELECT p.id,p.wkb,p.qualified,f.feature,f.name,f.country,f.code,f.disputed
                FROM boundaries b JOIN parts p ON p.id=b.id JOIN features f ON f.id=p.feature
                WHERE b.west<=$x+$mx AND b.east>=$x-$mx AND b.south<=$y+$my AND b.north>=$y-$my AND f.level=$level
                """;
            if (australian) q.CommandText = q.CommandText.Replace("f.code,f.disputed", "f.code,f.disputed,f.details", StringComparison.Ordinal);
            q.Parameters.AddWithValue("$mx", marginX); q.Parameters.AddWithValue("$my", marginY);
            q.Parameters.AddWithValue("$x", x); q.Parameters.AddWithValue("$y", latitude); q.Parameters.AddWithValue("$level", level);
            using var reader = q.ExecuteReader(); var count = 0;
            while (reader.Read())
            {
                cancellation.ThrowIfCancellationRequested(); if (++count > 2048) { unsupported = true; break; }
                if (!reader.GetBoolean(2)) { unsupported = true; continue; }
                var id = reader.GetInt64(0);
                if (!prepared.TryGetValue(id, out var geometry))
                {
                    var bytes = (byte[])reader[1]; if (bytes.Length > 64_000_000) throw new InvalidDataException("GeometryResourceLimit");
                    geometry = PreparedGeometryFactory.Prepare(new WKBReader().Read(bytes));
                    if (prepared.Count >= 128 || cachedBytes + bytes.Length > 16_000_000) { prepared.Clear(); distances.Clear(); cachedBytes = 0; }
                    prepared[id] = geometry; cachedBytes += bytes.Length;
                }
                var point = new Point(x, latitude);
                var covers = geometry.Covers(point);
                double? lowerBound = null;
                if (guardMetres > 0)
                {
                    if (!distances.TryGetValue(id, out var distance)) distances[id] = distance = new(geometry.Geometry.Boundary);
                    var maximumLatitude = Math.Max(Math.Abs(geometry.Geometry.EnvelopeInternal.MinY), Math.Abs(geometry.Geometry.EnvelopeInternal.MaxY)) + .1;
                    lowerBound = distance.Distance(point) * 110000 * Math.Max(0, Math.Cos(Math.Min(90, maximumLatitude) * Math.PI / 180));
                }
                if (!covers && !(lowerBound <= guardMetres)) continue;
                var onBoundary = !geometry.Contains(point) || lowerBound <= guardMetres;
                // Date-line clipping edges and exact poles are explicitly uncertain, never silently nudged inward.
                var feature = reader.GetString(3);
                var match = new BoundaryMatch(feature, reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6), onBoundary, reader.GetBoolean(7));
                if (australian)
                {
                    using var detail = System.Text.Json.JsonDocument.Parse(reader.GetString(8));
                    string? Value(string key) => detail.RootElement.TryGetProperty(key, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() : null;
                    match = match with
                    {
                        AdministrativeRegion = Value("State"),
                        Classification = Value("Classification"),
                        SourceRecord = Value("SourceRecord"),
                        BoundaryDistanceLowerBoundMetres = lowerBound,
                        Method = "approximate-GDA2020-polygon-with-boundary-guard"
                    };
                    if (level == 3) match = match with { Classification = match.Name.Contains("unincorp", StringComparison.OrdinalIgnoreCase) ? "Unincorporated area" : "Local government area" };
                }
                if (!matches.TryGetValue(feature, out var prior) || prior.OnBoundary) matches[feature] = match;
            }
        }
        var list = matches.Values.OrderBy(m => m.FeatureId, StringComparer.Ordinal).ToArray();
        var coverage = unsupported ? BoundaryCoverage.Unsupported : list.Length == 0 ? BoundaryCoverage.Missing :
            list.Length != 1 || list.Any(m => m.OnBoundary || m.Disputed) ? BoundaryCoverage.Ambiguous : BoundaryCoverage.Covered;
        return (coverage, list);
    }
    private IReadOnlyList<SettlementMatch> Nearby(double latitude, double longitude, CancellationToken cancellation)
    {
        var box = GeographicMath.RadiusBox(latitude, longitude, ReverseGeographicResult.MaximumSettlementDistance);
        using var q = connection!.CreateCommand(); q.CommandText = """
            SELECT p.id,p.name,p.ascii_name,p.country,p.country_name,p.admin1,p.admin2,p.latitude,p.longitude
            FROM settlements r JOIN places p ON p.id=r.id WHERE r.south<=$north AND r.north>=$south
            AND ($west<=$east AND r.west<=$east AND r.east>=$west OR $west>$east AND (r.west<=$east OR r.east>=$west))
            """;
        if (australian) q.CommandText = q.CommandText.Replace("p.id,p.name", "p.feature,p.name", StringComparison.Ordinal).Replace("p.latitude,p.longitude", "p.latitude,p.longitude,p.classification", StringComparison.Ordinal);
        q.Parameters.AddWithValue("$north", box.North); q.Parameters.AddWithValue("$south", box.South); q.Parameters.AddWithValue("$west", box.West); q.Parameters.AddWithValue("$east", box.East);
        using var reader = q.ExecuteReader(); var results = new List<SettlementMatch>();
        while (reader.Read())
        {
            cancellation.ThrowIfCancellationRequested();
            var distance = GeographicMath.DistanceMetres(latitude, longitude, reader.GetDouble(7), reader.GetDouble(8));
            if (distance > ReverseGeographicResult.MaximumSettlementDistance) continue;
            results.Add(new(australian ? reader.GetString(0) : reader.GetInt64(0).ToString(System.Globalization.CultureInfo.InvariantCulture), reader.GetString(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6), distance, australian ? "nearby-australian-town-point" : "nearby-populated-place", australian && !reader.IsDBNull(9) ? reader.GetString(9) : null));
        }
        return results.OrderBy(p => p.DistanceMetres).ThenBy(p => p.FeatureId, StringComparer.Ordinal).Take(3).ToArray();
    }
    private void Close() { connection?.Dispose(); connection = null; immutable?.Dispose(); immutable = null; prepared.Clear(); distances.Clear(); cachedBytes = 0; }
    public void Dispose() { lock (gate) { Close(); disposed = true; } }
}
