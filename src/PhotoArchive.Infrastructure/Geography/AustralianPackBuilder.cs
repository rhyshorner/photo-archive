using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using NetTopologySuite.Features;
using NetTopologySuite.Geometries;
using NetTopologySuite.IO;
using NetTopologySuite.IO.Esri;
using NetTopologySuite.IO.Esri.Dbf;
using NetTopologySuite.IO.Esri.Shapefiles.Readers;

namespace PhotoArchive.Infrastructure.Geography;

public static class AustralianPackBuilder
{
    public const string Importer = "australia-pack-import-v1";
    public const long MaximumBytes = 1_000_000_000;
    public static (GeographicPackDescriptor Pack, long TemporaryBytes) Build(string sources, string destination, CancellationToken cancellation = default)
    {
        GeographicPackFiles.RejectLinks(sources); GeographicPackFiles.RejectLinks(destination);
        if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(destination))!).AvailableFreeSpace < 13_000_000_000) throw new IOException("AustralianImportSpaceInsufficient");
        var manifest = GeographicPackFiles.Child(sources, "acquisition.json");
        if (new FileInfo(manifest).Length > 65536) throw new InvalidDataException("AustralianManifestLimit");
        var source = JsonSerializer.Deserialize<GeographicSource>(File.ReadAllText(manifest)) ?? throw new InvalidDataException("AustralianManifestInvalid");
        var archive = GeographicPackFiles.Child(sources, source.File);
        if (source.Version != "NOV26" || source.Dataset != "Geoscape Administrative Boundaries" || source.Crs != "EPSG:7844" || source.Licence != "CC BY 4.0" ||
            source.Bytes is <= 0 or > 1_500_000_000 || new FileInfo(archive).Length != source.Bytes || GeographicPackFiles.Hash(archive) != source.Sha256)
            throw new InvalidDataException("AustralianSourceInvalid");
        var notices = File.ReadAllText(GeographicPackFiles.Child(sources, "NOTICES.txt"));
        if (notices.Length > 65536 || !notices.Contains(source.Attribution, StringComparison.Ordinal)) throw new InvalidDataException("AustralianAttributionMissing");
        Directory.CreateDirectory(destination);
        var stage = GeographicPackFiles.Child(destination, "staging-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(stage);
        try
        {
            ExtractRequired(archive, stage, cancellation);
            var layers = new List<RegionalLayer>();
            var database = Path.Combine(stage, "reference.sqlite"); int regions = 0, localities = 0, lgas = 0, places = 0, unsupported = 0; long featureId = 0, partId = 0;
            using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()))
            {
                c.Open(); Execute(c, """
                    PRAGMA journal_mode=DELETE;
                    CREATE TABLE manifest(json TEXT NOT NULL);
                    CREATE TABLE features(id INTEGER PRIMARY KEY,level INTEGER NOT NULL,feature TEXT NOT NULL,name TEXT NOT NULL,country TEXT,code TEXT,disputed INTEGER NOT NULL,details TEXT);
                    CREATE TABLE parts(id INTEGER PRIMARY KEY,feature INTEGER NOT NULL REFERENCES features(id),wkb BLOB,qualified INTEGER NOT NULL);
                    CREATE VIRTUAL TABLE boundaries USING rtree(id,west,east,south,north);
                    CREATE TABLE places(id INTEGER PRIMARY KEY,name TEXT NOT NULL,ascii_name TEXT NOT NULL,country TEXT,country_name TEXT,admin1 TEXT,admin2 TEXT,latitude REAL NOT NULL,longitude REAL NOT NULL,feature TEXT,classification TEXT);
                    CREATE VIRTUAL TABLE settlements USING rtree(id,west,east,south,north);
                    PRAGMA user_version=1;
                    """);
                using var transaction = c.BeginTransaction();
                foreach (var file in Directory.EnumerateFiles(stage, "*.shp", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
                {
                    cancellation.ThrowIfCancellationRequested(); var stem = Path.GetFileNameWithoutExtension(file).ToUpperInvariant();
                    int level;
                    if (stem.EndsWith("_STATE_POLYGON_SHP", StringComparison.Ordinal)) level = 1;
                    else if (stem.EndsWith("_LOCALITIES", StringComparison.Ordinal)) level = 2;
                    else if (stem.EndsWith("_LGA", StringComparison.Ordinal)) level = 3;
                    else if (stem.EndsWith("_TOWN_POINT_SHP", StringComparison.Ordinal)) level = 4;
                    else throw new InvalidDataException("UnexpectedAustralianLayer");
                    var crs = File.ReadAllText(Path.ChangeExtension(file, ".prj"));
                    if (!crs.Contains("GDA2020", StringComparison.Ordinal) || !crs.Contains("7844", StringComparison.Ordinal)) throw new InvalidDataException("AustralianCrsInvalid");
                    var relative = Path.GetRelativePath(stage, file).Replace('\\', '/');
                    layers.Add(new(relative, relative.Split('/')[0], "EPSG:7844", GeographicPackFiles.Hash(file), new FileInfo(file).Length));
                    var state = stem.Split('_')[0]; var stateName = StateName(state);
                    Dictionary<string, IAttributesTable>? names = null;
                    if (level is 1 or 4)
                    {
                        var namesFile = Path.Combine(Path.GetDirectoryName(file)!, state + (level == 1 ? "_STATE_shp.dbf" : "_TOWN_shp.dbf"));
                        using var dbf = new DbfReader(namesFile); names = [];
                        foreach (var row in dbf)
                        { var key = Attr(row, level == 1 ? "STATE_PID" : "TOWN_PID"); if (key is not null) names[key] = row; }
                    }
                    using var reader = Shapefile.OpenRead(file, new ShapefileReaderOptions { GeometryBuilderMode = GeometryBuilderMode.IgnoreInvalidShapes });
                    foreach (var feature in reader)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (++featureId > 250_000 || feature.Geometry.NumPoints > 2_000_000) throw new InvalidDataException("AustralianFeatureLimit");
                        var a = feature.Attributes;
                        if (Attr(a, "DT_RETIRE", "DATE_RETIR") is not null) continue;
                        var id = Attr(a, level switch { 1 => "STATE_PID", 2 => "LOC_PID", 3 => "LGA_PID", _ => "TOWN_PID" }) ?? throw new InvalidDataException("AustralianIdentifierMissing");
                        var dictionary = names?.GetValueOrDefault(id);
                        var name = level switch { 1 => dictionary is null ? null : Attr(dictionary, "STATE_NAME"), 2 => Attr(a, "LOC_NAME"), 3 => Attr(a, "LGA_NAME"), _ => dictionary is null ? null : Attr(dictionary, "TOWN_NAME") };
                        if (name is null) throw new InvalidDataException("AustralianNameMissing");
                        var classification = level == 2 ? Attr(a, "LOC_CLASS") : level == 4 && dictionary is not null ? Attr(dictionary, "TOWN_CLASS") : null;
                        if (level == 4)
                        {
                            if (feature.Geometry is not Point point) throw new InvalidDataException("AustralianTownGeometryInvalid");
                            PhotoArchive.Application.Geography.GeographicMath.ValidateCoordinate(point.Y, point.X);
                            Insert(c, transaction, "INSERT INTO places VALUES($a,$b,$c,'AU','Australia',$d,NULL,$e,$f,$g,$h)", ++places, name, name, stateName, point.Y, point.X, id, classification);
                            Insert(c, transaction, "INSERT INTO settlements VALUES($a,$b,$b,$c,$c)", places, point.X, point.Y); continue;
                        }
                        var detail = JsonSerializer.Serialize(new { State = stateName, Classification = classification, SourceRecord = Attr(a, "LC_PLY_PID", "LG_PLY_PID", "ST_PLY_PID"), Layer = relative });
                        Insert(c, transaction, "INSERT INTO features VALUES($a,$b,$c,$d,'AU',$e,0,$f)", featureId, level, id, name, state, detail);
                        if (feature.Geometry is not (Polygon or MultiPolygon) || feature.Geometry.IsEmpty) throw new InvalidDataException("AustralianPolygonEmptyOrUnsupported");
                        for (var i = 0; i < feature.Geometry.NumGeometries; i++)
                        {
                            if (++partId > 1_000_000) throw new InvalidDataException("AustralianPartLimit");
                            var qualified = GeographicPackBuilder.Qualify((Polygon)feature.Geometry.GetGeometryN(i), out var polygon);
                            if (!qualified) unsupported++;
                            var bounds = polygon.EnvelopeInternal;
                            Insert(c, transaction, "INSERT INTO parts VALUES($a,$b,$c,$d)", partId, featureId, qualified ? new WKBWriter().Write(polygon) : null, qualified);
                            Insert(c, transaction, "INSERT INTO boundaries VALUES($a,$b,$c,$d,$e)", partId, bounds.MinX, bounds.MaxX, bounds.MinY, bounds.MaxY);
                        }
                        if (level == 1) regions++; else if (level == 2) localities++; else lgas++;
                    }
                }
                if (regions == 0 || localities == 0 || lgas == 0 || places == 0) throw new InvalidDataException("AustralianRequiredLayerMissing");
                var acquisition = new GeographicAcquisition(DateTimeOffset.Parse(notices[(notices.LastIndexOf("Acquired ", StringComparison.Ordinal) + 9)..], CultureInfo.InvariantCulture), [source], "", "", notices);
                var meta = new GeographicPackMetadata(source.Sha256, 1, Importer, acquisition, 0, regions, places, unsupported, new("NOV26", layers, localities, lgas));
                Insert(c, transaction, "INSERT INTO manifest VALUES($a)", JsonSerializer.Serialize(meta));
                transaction.Commit(); Execute(c, "ANALYZE; PRAGMA optimize;");
            }
            var temporaryBytes = Directory.EnumerateFiles(stage, "*", SearchOption.AllDirectories).Sum(p => new FileInfo(p).Length);
            if (temporaryBytes > 12_000_000_000) throw new InvalidDataException("AustralianTemporaryBudgetExceeded");
            var bytes = new FileInfo(database).Length; var hash = GeographicPackFiles.Hash(database); var nameFinal = "australia-" + hash + ".sqlite";
            if (bytes > MaximumBytes || Directory.EnumerateFiles(destination, "*.sqlite").Where(f => Path.GetFileName(f) != nameFinal).Sum(f => new FileInfo(f).Length) + bytes > MaximumBytes)
                throw new InvalidDataException("AustralianInstalledBudgetExceeded");
            var metadata = GeographicPackBuilder.ReadMetadata(database); var staged = new GeographicPackDescriptor("reference.sqlite", hash, bytes, metadata);
            using (var check = new LocalReverseGeocoder(stage, staged, true)) if (!check.Availability.Available) throw new InvalidDataException("AustralianPackValidationFailed");
            var final = GeographicPackFiles.Child(destination, nameFinal);
            if (!File.Exists(final)) File.Copy(database, final, false); else if (GeographicPackFiles.Hash(final) != hash) throw new InvalidDataException("AustralianExistingPackCorrupt");
            var descriptor = staged with { File = nameFinal };
            cancellation.ThrowIfCancellationRequested();
            var pointer = GeographicPackFiles.Child(destination, "active-" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(pointer, JsonSerializer.Serialize(descriptor)); File.Move(pointer, GeographicPackFiles.Child(destination, "active.json"), true);
            return (descriptor, temporaryBytes);
        }
        finally { Directory.Delete(stage, true); }
    }
    public static long ExtractRequired(string archive, string stage, CancellationToken cancellation)
    {
        GeographicPackFiles.RejectLinks(stage); var root = Path.GetFullPath(stage) + Path.DirectorySeparatorChar;
        using var zip = ZipFile.OpenRead(archive); long expanded = 0;
        if (zip.Entries.Count > 10_000) throw new InvalidDataException("AustralianArchiveEntryLimit");
        foreach (var entry in zip.Entries)
        {
            var segments = entry.FullName.Replace('\\', '/').Split('/');
            if (!(segments[0].StartsWith("LOCALITIES_", StringComparison.Ordinal) || segments[0].StartsWith("LOCAL-GOVERNMENT-AREAS_", StringComparison.Ordinal) ||
                segments[0].StartsWith("StateBoundaries_", StringComparison.Ordinal) || segments[0].StartsWith("TownPoints_", StringComparison.Ordinal))) continue;
            if (segments.Any(s => !PhotoArchive.Application.Inventory.ArchivePaths.SafeSegment(s)) || ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000 || entry.Length > 2_000_000_000 || (expanded += entry.Length) > 6_000_000_000)
                throw new InvalidDataException("AustralianArchivePathOrResourceInvalid");
            var path = Path.GetFullPath(Path.Combine(stage, Path.Combine(segments)));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("AustralianArchiveEscape");
            GeographicPackFiles.RejectLinks(path); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var input = entry.Open(); using var output = new FileStream(path, FileMode.CreateNew);
            var buffer = new byte[65536]; long actual = 0; int read;
            while ((read = input.Read(buffer)) != 0)
            { cancellation.ThrowIfCancellationRequested(); actual += read; if (actual > entry.Length) throw new InvalidDataException("AustralianArchiveLengthInvalid"); output.Write(buffer, 0, read); }
            if (actual != entry.Length) throw new InvalidDataException("AustralianArchiveLengthInvalid");
        }
        return expanded;
    }
    private static string? Attr(IAttributesTable attrs, params string[] keys)
    { foreach (var name in keys) { var key = attrs.GetNames().FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase)); if (key is not null && attrs[key] is { } value && !string.IsNullOrWhiteSpace(Convert.ToString(value, CultureInfo.InvariantCulture))) return Convert.ToString(value, CultureInfo.InvariantCulture); } return null; }
    public static string StateName(string state) => state.ToUpperInvariant() switch { "NSW" => "New South Wales", "VIC" => "Victoria", "QLD" => "Queensland", "SA" => "South Australia", "WA" => "Western Australia", "TAS" => "Tasmania", "NT" => "Northern Territory", "ACT" => "Australian Capital Territory", "OT" => "Other Territories", _ => state };
    private static void Execute(SqliteConnection c, string sql) { using var q = c.CreateCommand(); q.CommandText = sql; q.ExecuteNonQuery(); }
    private static void Insert(SqliteConnection c, SqliteTransaction t, string sql, params object?[] values)
    { using var q = c.CreateCommand(); q.Transaction = t; q.CommandText = sql; for (var i = 0; i < values.Length; i++) q.Parameters.AddWithValue("$" + (char)('a' + i), values[i] ?? DBNull.Value); q.ExecuteNonQuery(); }
}
