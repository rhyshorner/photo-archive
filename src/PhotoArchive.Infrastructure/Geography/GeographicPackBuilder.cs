using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using NetTopologySuite.Geometries;
using NetTopologySuite.IO;
using NetTopologySuite.IO.Esri;

namespace PhotoArchive.Infrastructure.Geography;

public static class GeographicPackBuilder
{
    public static GeographicPackDescriptor Build(string source, string destination, CancellationToken cancellation = default)
    {
        GeographicPackFiles.RejectLinks(source); GeographicPackFiles.RejectLinks(destination);
        var manifestFile = GeographicPackFiles.Child(source, "acquisition.json");
        if (new FileInfo(manifestFile).Length > 128 * 1024) throw new InvalidDataException("ManifestLimit");
        var acquisition = JsonSerializer.Deserialize<GeographicAcquisition>(File.ReadAllText(manifestFile)) ?? throw new InvalidDataException("ManifestInvalid");
        string[] required = ["ne_10m_admin_0_countries.zip", "ne_10m_admin_1_states_provinces.zip", "cities500.zip", "admin1CodesASCII.txt", "admin2Codes.txt", "countryInfo.txt"];
        if (acquisition.Sources is null || acquisition.Sources.Count != 6 || !required.Order().SequenceEqual(acquisition.Sources.Select(s => s.File).Order()) ||
            acquisition.Sources.Sum(s => s.Bytes) > 42_000_000) throw new InvalidDataException("SourceManifestInvalid");
        foreach (var item in acquisition.Sources)
        {
            cancellation.ThrowIfCancellationRequested();
            var file = GeographicPackFiles.Child(source, item.File);
            var dataset = item.File.StartsWith("ne_10m_", StringComparison.Ordinal) ? "Natural Earth" : "GeoNames";
            if (item.Dataset != dataset || item.Bytes <= 0 || string.IsNullOrWhiteSpace(item.Version) || item.Crs != "EPSG:4326" || new FileInfo(file).Length != item.Bytes || GeographicPackFiles.Hash(file) != item.Sha256 ||
                (item.Dataset == "Natural Earth" && (item.Version != "5.1.1" || item.Licence != "Public domain")) ||
                (item.Dataset == "GeoNames" && item.Licence != "CC BY 4.0")) throw new InvalidDataException("SourceValidationFailed");
        }
        Directory.CreateDirectory(destination);
        var staging = GeographicPackFiles.Child(destination, "staging-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(staging);
        try
        {
            foreach (var name in required.Where(n => n.EndsWith(".zip", StringComparison.Ordinal)))
                Extract(GeographicPackFiles.Child(source, name), staging, cancellation);
            var database = Path.Combine(staging, "reference.sqlite");
            var countryCount = 0; var regionCount = 0; var partCount = 0; var unsupported = 0; var places = 0;
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()))
            {
                connection.Open();
                Execute(connection, """
                    PRAGMA journal_mode=DELETE; PRAGMA page_size=4096;
                    CREATE TABLE manifest(json TEXT NOT NULL);
                    CREATE TABLE features(id INTEGER PRIMARY KEY,level INTEGER NOT NULL,feature TEXT NOT NULL,name TEXT NOT NULL,country TEXT,code TEXT,disputed INTEGER NOT NULL);
                    CREATE TABLE parts(id INTEGER PRIMARY KEY,feature INTEGER NOT NULL REFERENCES features(id),wkb BLOB,qualified INTEGER NOT NULL);
                    CREATE VIRTUAL TABLE boundaries USING rtree(id,west,east,south,north);
                    CREATE TABLE places(id INTEGER PRIMARY KEY,name TEXT NOT NULL,ascii_name TEXT NOT NULL,country TEXT,country_name TEXT,admin1 TEXT,admin2 TEXT,latitude REAL NOT NULL,longitude REAL NOT NULL);
                    CREATE VIRTUAL TABLE settlements USING rtree(id,west,east,south,north);
                    PRAGMA user_version=1;
                    """);
                using var transaction = connection.BeginTransaction();
                var writer = new WKBWriter(); long featureId = 0;
                foreach (var (stem, level) in new[] { ("ne_10m_admin_0_countries", 0), ("ne_10m_admin_1_states_provinces", 1) })
                {
                    if (File.ReadAllText(Path.Combine(staging, stem + ".VERSION.txt")).Trim() != "5.1.1" ||
                        !File.ReadAllText(Path.Combine(staging, stem + ".prj")).Contains("WGS_1984", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("NaturalEarthVersionOrCrsUnsupported");
                    using var reader = Shapefile.OpenRead(Path.Combine(staging, stem + ".shp"),
                        new NetTopologySuite.IO.Esri.Shapefiles.Readers.ShapefileReaderOptions
                        { GeometryBuilderMode = NetTopologySuite.IO.Esri.Shapefiles.Readers.GeometryBuilderMode.IgnoreInvalidShapes });
                    foreach (var feature in reader)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (++featureId > 25_000) throw new InvalidDataException("FeatureLimit");
                        string? Attr(params string[] names)
                        {
                            foreach (var name in names)
                            {
                                var key = feature.Attributes.GetNames().FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
                                var value = key is null ? null : Convert.ToString(feature.Attributes[key], CultureInfo.InvariantCulture);
                                if (!string.IsNullOrWhiteSpace(value) && value != "-99") return value;
                            }
                            return null;
                        }
                        var disputed = Attr("BRK_DIFF") == "1" || (Attr("TYPE")?.Contains("disput", StringComparison.OrdinalIgnoreCase) ?? false);
                        Insert(connection, transaction, "INSERT INTO features VALUES($a,$b,$c,$d,$e,$f,$g)", featureId, level,
                            Attr("NE_ID", "adm1_code", "ADM0_A3") ?? throw new InvalidDataException("FeatureIdentifierMissing"),
                            Attr("NAME_EN", "NAME") ?? "Unnamed", Attr("ISO_A2_EH", "ISO_A2"), Attr("iso_3166_2", "adm1_code", "ADM0_A3"), disputed);
                        var geometry = feature.Geometry;
                        if (geometry.NumPoints > 2_000_000 || geometry is not (Polygon or MultiPolygon)) throw new InvalidDataException("GeometryLimitOrType");
                        for (var j = 0; j < geometry.NumGeometries; j++)
                        {
                            if (++partCount > 250_000) throw new InvalidDataException("PartLimit");
                            var polygon = (Polygon)geometry.GetGeometryN(j);
                            var qualified = Qualify(polygon, out var normalised);
                            if (!qualified) unsupported++;
                            var envelope = normalised.EnvelopeInternal;
                            Insert(connection, transaction, "INSERT INTO parts VALUES($a,$b,$c,$d)", partCount, featureId, qualified ? writer.Write(normalised) : null, qualified);
                            Insert(connection, transaction, "INSERT INTO boundaries VALUES($a,$b,$c,$d,$e)", partCount, envelope.MinX, envelope.MaxX, envelope.MinY, envelope.MaxY);
                        }
                        if (level == 0) countryCount++; else regionCount++;
                    }
                }
                static Dictionary<string, string> Names(string file, int column)
                {
                    var result = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var line in File.ReadLines(file))
                    {
                        if (line.StartsWith('#') || line.Length == 0) continue;
                        if (line.Length > 65536) throw new InvalidDataException("TextRecordLimit");
                        var fields = line.Split('\t'); if (fields.Length <= column) throw new InvalidDataException("TextRecordInvalid");
                        result[fields[0]] = fields[column]; if (result.Count > 100_000) throw new InvalidDataException("HierarchyLimit");
                    }
                    return result;
                }
                var countries = Names(Path.Combine(source, "countryInfo.txt"), 4);
                var admin1 = Names(Path.Combine(source, "admin1CodesASCII.txt"), 1);
                var admin2 = Names(Path.Combine(source, "admin2Codes.txt"), 1);
                foreach (var line in File.ReadLines(Path.Combine(staging, "cities500.txt")))
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (line.Length > 65536) throw new InvalidDataException("PlaceRecordLimit");
                    var f = line.Split('\t'); if (f.Length != 19 || f[6] != "P") throw new InvalidDataException("PlaceRecordInvalid");
                    if (f[7] is "PPLH" or "PPLQ" or "PPLW") continue;
                    var latitude = double.Parse(f[4], CultureInfo.InvariantCulture); var longitude = double.Parse(f[5], CultureInfo.InvariantCulture);
                    PhotoArchive.Application.Geography.GeographicMath.ValidateCoordinate(latitude, longitude);
                    if (++places > 500_000) throw new InvalidDataException("PlaceLimit");
                    var id = long.Parse(f[0], CultureInfo.InvariantCulture);
                    Insert(connection, transaction, "INSERT INTO places VALUES($a,$b,$c,$d,$e,$f,$g,$h,$i)", id, f[1], f[2], f[8], countries.GetValueOrDefault(f[8]),
                        admin1.GetValueOrDefault(f[8] + "." + f[10]), admin2.GetValueOrDefault(f[8] + "." + f[10] + "." + f[11]), latitude, longitude);
                    Insert(connection, transaction, "INSERT INTO settlements VALUES($a,$b,$c,$d,$e)", id, longitude, longitude, latitude, latitude);
                }
                if (countryCount == 0 || regionCount == 0 || places == 0) throw new InvalidDataException("EmptyGeographicPack");
                var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(GeographicPackFiles.Importer + string.Join("|", acquisition.Sources.Select(s => s.Sha256)))));
                var metadata = new GeographicPackMetadata(identity, 1, GeographicPackFiles.Importer, acquisition, countryCount, regionCount, places, unsupported);
                Insert(connection, transaction, "INSERT INTO manifest VALUES($a)", JsonSerializer.Serialize(metadata));
                transaction.Commit();
                Execute(connection, "ANALYZE; PRAGMA optimize;");
            }
            var bytes = new FileInfo(database).Length;
            var hash = GeographicPackFiles.Hash(database);
            var file = "world-" + hash + ".sqlite";
            if (bytes > GeographicPackFiles.MaximumPackBytes || Directory.EnumerateFiles(destination, "*.sqlite")
                .Where(p => Path.GetFileName(p) != file).Sum(p => new FileInfo(p).Length) + bytes > GeographicPackFiles.MaximumPackBytes)
                throw new InvalidDataException("InstalledPackBudgetExceeded");
            using var validate = new LocalReverseGeocoder(staging, new GeographicPackDescriptor("reference.sqlite", hash, bytes,
                ReadMetadata(database)));
            if (!validate.Availability.Available) throw new InvalidDataException("StagedPackInvalid");
            var descriptor = new GeographicPackDescriptor(file, hash, bytes, ReadMetadata(database));
            var final = GeographicPackFiles.Child(destination, file);
            if (!File.Exists(final)) File.Copy(database, final, false);
            else if (GeographicPackFiles.Hash(final) != hash) throw new InvalidDataException("ExistingPackCorrupt");
            cancellation.ThrowIfCancellationRequested();
            var temporary = GeographicPackFiles.Child(destination, "active-" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(temporary, JsonSerializer.Serialize(descriptor));
            File.Move(temporary, GeographicPackFiles.Child(destination, "active.json"), true);
            return descriptor;
        }
        finally { Directory.Delete(staging, true); }
    }

    public static void Extract(string archive, string destination, CancellationToken cancellation = default)
    {
        GeographicPackFiles.RejectLinks(destination);
        using var zip = ZipFile.OpenRead(archive); long total = 0;
        if (zip.Entries.Count > 64) throw new InvalidDataException("ArchiveEntryLimit");
        foreach (var entry in zip.Entries)
        {
            cancellation.ThrowIfCancellationRequested();
            var path = GeographicPackFiles.Child(destination, entry.FullName);
            if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000 || entry.Length > 256_000_000 || (total += entry.Length) > 400_000_000)
                throw new InvalidDataException("ArchiveResourceLimit");
            using var input = entry.Open(); using var output = new FileStream(path, FileMode.CreateNew);
            var buffer = new byte[65536]; long actual = 0; int count;
            while ((count = input.Read(buffer)) > 0)
            {
                cancellation.ThrowIfCancellationRequested(); actual += count;
                if (actual > entry.Length) throw new InvalidDataException("ArchiveLengthInvalid");
                output.Write(buffer, 0, count);
            }
            if (actual != entry.Length) throw new InvalidDataException("ArchiveLengthInvalid");
        }
    }

    internal static bool Qualify(Polygon polygon, out Polygon result)
    {
        result = polygon;
        if (polygon.IsEmpty || polygon.Coordinates.Any(c => !double.IsFinite(c.X) || !double.IsFinite(c.Y) || c.X is < -180 or > 180 || c.Y is < -90 or > 90))
            throw new InvalidDataException("GeometryCoordinateInvalid");
        // Natural Earth's Antarctic cap explicitly follows the pole. Preserve that representation.
        if (polygon.EnvelopeInternal.Width > 350 && polygon.Coordinates.Any(c => Math.Abs(c.Y) == 90)) return polygon.IsValid;
        static LinearRing Unwrap(LineString ring, double? anchor = null)
        {
            var coordinates = ring.Coordinates.Select(c => new Coordinate(c.X, c.Y)).ToArray();
            for (var i = 1; i < coordinates.Length; i++)
            { while (coordinates[i].X - coordinates[i - 1].X > 180) coordinates[i].X -= 360; while (coordinates[i].X - coordinates[i - 1].X < -180) coordinates[i].X += 360; }
            if (!coordinates[0].Equals2D(coordinates[^1])) return (LinearRing)ring.Copy();
            if (anchor.HasValue)
            { var shift = Math.Round((anchor.Value - coordinates.Average(c => c.X)) / 360) * 360; foreach (var c in coordinates) c.X += shift; }
            return new LinearRing(coordinates);
        }
        var shell = Unwrap(polygon.ExteriorRing);
        var holes = Enumerable.Range(0, polygon.NumInteriorRings).Select(i => Unwrap(polygon.GetInteriorRingN(i), shell.EnvelopeInternal.Centre.X)).ToArray();
        result = new Polygon(shell, holes);
        // Unqualified winding rings retain their conservative original bounds; never repair silently.
        return result.IsValid && result.EnvelopeInternal.Width <= 180;
    }

    internal static GeographicPackMetadata ReadMetadata(string file)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()); c.Open();
        using var q = c.CreateCommand(); q.CommandText = "SELECT json FROM manifest";
        return JsonSerializer.Deserialize<GeographicPackMetadata>((string)q.ExecuteScalar()!)!;
    }
    private static void Execute(SqliteConnection c, string sql) { using var q = c.CreateCommand(); q.CommandText = sql; q.ExecuteNonQuery(); }
    private static void Insert(SqliteConnection c, SqliteTransaction t, string sql, params object?[] values)
    {
        using var q = c.CreateCommand(); q.Transaction = t; q.CommandText = sql;
        for (var i = 0; i < values.Length; i++) q.Parameters.AddWithValue("$" + (char)('a' + i), values[i] ?? DBNull.Value);
        q.ExecuteNonQuery();
    }
}
