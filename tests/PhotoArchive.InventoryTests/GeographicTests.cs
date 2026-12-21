using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.Metadata;
using Xunit;
using Xunit.Abstractions;

namespace PhotoArchive.InventoryTests;

public sealed class GeographicTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("33.5", "S", true, -33.5)]
    [InlineData("151.2", "E", false, 151.2)]
    [InlineData("12 30 15", "N", true, 12.504166666666666)]
    [InlineData("12,30.5W", null, false, -12.508333333333333)]
    [InlineData("0", "N", true, 0)]
    [InlineData("90", "S", true, -90)]
    [InlineData("180", "W", false, -180)]
    public void Coordinates_normalise_decimal_dms_and_hemispheres(string raw, string? direction, bool latitude, double expected)
    {
        var result = GeographicProjector.Coordinate(JsonSerializer.SerializeToElement(raw), direction, latitude, true, out var issue);
        Assert.Null(issue); Assert.Equal(expected, result!.Value, 10);
    }
    [Theory]
    [InlineData("NaN", "N")]
    [InlineData("Infinity", "N")]
    [InlineData("91", "N")]
    [InlineData("12 60 0", "N")]
    [InlineData("-12", "N")]
    [InlineData("12S", "N")]
    [InlineData("12", "E")]
    public void Invalid_coordinates_are_explicit(string raw, string direction)
    {
        Assert.Null(GeographicProjector.Coordinate(JsonSerializer.SerializeToElement(raw), direction, true, true, out var issue));
        Assert.Equal("Invalid", issue);
    }
    [Fact]
    public void Projection_preserves_unknowns_conflicts_and_optional_evidence()
    {
        var record = Record(Guid.NewGuid(), -33.5, 151.25) with
        {
            Evidence = Evidence([
            Tag("GPSLatitude",new[]{33,30,0}),Tag("GPSLatitudeRef","S"),Tag("GPSLongitude","151 deg 15' 0\" E"),
            Tag("GPSAltitude",12.5),Tag("GPSAltitudeRef",1),Tag("GPSMapDatum","WGS-84"),
            Tag("GPSHPositioningError",4.5),Tag("GPSDateStamp","2031:05:18"),Tag("GPSTimeStamp",new[]{12,30,15})])
        };
        var originalEvidence = JsonSerializer.Serialize(record.Evidence);
        var projection = GeographicProjector.Project(record);
        Assert.Equal(GeographicState.Valid, projection.State); Assert.True(projection.Searchable);
        Assert.Equal(-33.5, projection.Latitude); Assert.Equal(151.25, projection.Longitude);
        Assert.Equal(-12.5, projection.AltitudeMetres); Assert.Equal("below-sea-level", projection.AltitudeReference);
        Assert.Equal(4.5, projection.AccuracyMetres); Assert.StartsWith("2031-05-18T12:30:15", projection.Utc);
        var zero = GeographicProjector.Project(Record(Guid.NewGuid(), 0, 0));
        Assert.True(zero.Searchable); Assert.Contains("ZeroCoordinatePairReview", zero.Issues);
        var unknown = GeographicProjector.Project(record with { Evidence = record.Evidence.Where(e => e.Tag.Tag != "GPSMapDatum").ToArray() });
        Assert.Equal(GeographicState.Valid, unknown.State); Assert.Equal(GeographicDatum.Unknown, unknown.DatumState); Assert.False(unknown.Searchable);
        var unsupported = GeographicProjector.Project(record with { Evidence = Evidence([Tag("GPSLatitude", 1), Tag("GPSLatitudeRef", "N"), Tag("GPSLongitude", 2), Tag("GPSLongitudeRef", "E"), Tag("GPSMapDatum", "NAD27")]) });
        Assert.Equal(GeographicDatum.Unsupported, unsupported.DatumState); Assert.False(unsupported.Searchable);
        var missing = GeographicProjector.Project(record with { Evidence = [] }); Assert.Equal(GeographicState.Missing, missing.State);
        var incomplete = GeographicProjector.Project(record with { Evidence = Evidence([Tag("GPSLatitude", 5)]) }); Assert.Equal(GeographicState.Incomplete, incomplete.State);
        var extra = Evidence([Tag("GPSLatitude", 34), Tag("GPSLatitudeRef", "S"), Tag("GPSLongitude", 151.25), Tag("GPSLongitudeRef", "E"), Tag("GPSMapDatum", "WGS84")], "sidecar", 100);
        var conflict = GeographicProjector.Project(record with { Evidence = [.. record.Evidence, .. extra] });
        Assert.Equal(GeographicState.Conflicting, conflict.State); Assert.Null(conflict.Latitude); Assert.False(conflict.Searchable);
        Assert.Equal(2, conflict.Observations.Count); Assert.Contains("latitude", conflict.Conflicts);
        Assert.Equal(originalEvidence, JsonSerializer.Serialize(record.Evidence));
    }

    [Fact]
    public async Task Metadata_replacement_same_run_conflicts_and_projection_versions_update_atomically()
    {
        using var fixture = new Fixture();
        var source = fixture.Service(new FakeArchive(fixture.Archive)).Register(fixture.Archive, "Replacement synthetic");
        Seed(fixture, source.Id, 1);
        var id = fixture.Store.GetInventory(new InventoryFilter()).Items[0].Id;
        void Save(MetadataRecord record)
        {
            fixture.Store.EnqueueMetadata(source.Id, true); var lease = fixture.Store.Claim(ScanWorker.LeaseDuration)!;
            var target = fixture.Store.NextMetadata(lease)!;
            Assert.True(fixture.Store.CheckpointMetadata(lease, target, "same-input-key", record));
            Assert.True(fixture.Store.Finish(lease, false, null));
        }
        Save(Record(id, 1, 2)); var first = fixture.Store.ReadGeography(id)!;
        Save(Record(id, 3, 4)); var changed = fixture.Store.ReadGeography(id)!;
        Assert.Equal(first.MetadataRun, changed.MetadataRun); Assert.Equal(3, changed.Projection.Latitude);
        using (var connection = fixture.Connect()) using (var command = connection.CreateCommand())
        { command.CommandText = "UPDATE geographic_current SET projection_version=0"; command.ExecuteNonQuery(); }
        Assert.False(fixture.Store.ReadGeography(id)!.Current);
        Assert.Equal(1, (await fixture.Store.RebuildGeographyAsync()).Updated);
        var record = Record(id, 3, 4);
        Save(record with { Evidence = [.. record.Evidence, .. Evidence([Tag("GPSLatitude", 5), Tag("GPSLatitudeRef", "N"), Tag("GPSLongitude", 6), Tag("GPSLongitudeRef", "E"), Tag("GPSMapDatum", "WGS84")], "sidecar", 100)] });
        Assert.Equal(GeographicState.Conflicting, fixture.Store.ReadGeography(id)!.Projection.State);
        Assert.Empty(fixture.Store.SearchGeography(new(Box: new(-90, -180, 90, 180))).Items);
        Assert.Single(fixture.Store.GetInventory(new InventoryFilter(Geography: new(GeographicState.Conflicting))).Items);
        Assert.Empty(fixture.Store.GetInventory(new InventoryFilter(Geography: new(Searchable: true))).Items);
    }

    [Fact]
    public async Task Populated_migration_rebuild_is_atomic_restartable_and_fenced()
    {
        using var fixture = new Fixture(preserve: true);
        var source = fixture.Service(new FakeArchive(fixture.Archive)).Register(fixture.Archive, "Geographic synthetic");
        Seed(fixture, source.Id, 130);
        fixture.RemoveTemporalSchemaForLegacyTest();
        using (var connection = fixture.Connect()) using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                DROP TABLE saved_place_jobs;DROP TABLE saved_place_processed;DROP TABLE saved_place_associations;
                DROP TABLE saved_place_aliases;DROP TABLE saved_place_spatial;DROP TABLE saved_places;DROP TABLE saved_place_generation;
                DROP TABLE enrichment_current;DROP TABLE enrichment_runs;DROP TABLE enrichment_jobs;
                DROP TRIGGER geographic_revision;DROP TRIGGER geographic_metadata;
                DROP TABLE geographic_current;DROP TABLE geographic_spatial;PRAGMA user_version=9;
                """; command.ExecuteNonQuery();
        }
        using var migrated = new SqliteCatalogue(fixture.Catalogue, fixture.Clock);
        using (var connection = fixture.Connect()) using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA user_version"; Assert.Equal(25L, command.ExecuteScalar());
            command.CommandText = "SELECT COUNT(*) FROM metadata_runs"; Assert.Equal(130L, command.ExecuteScalar());
            command.CommandText = """
                CREATE TRIGGER interrupt_geography BEFORE INSERT ON geographic_current WHEN new.occurrence_row>=65
                BEGIN SELECT RAISE(ABORT,'synthetic interruption');END;
                """; command.ExecuteNonQuery();
        }
        await Assert.ThrowsAsync<SqliteException>(() => migrated.RebuildGeographyAsync());
        Assert.Equal(64, migrated.GeographicCounts().Searchable);
        using (var connection = fixture.Connect()) using (var command = connection.CreateCommand())
        { command.CommandText = "DROP TRIGGER interrupt_geography"; command.ExecuteNonQuery(); }
        using var reopened = new SqliteCatalogue(fixture.Catalogue, fixture.Clock);
        var result = await reopened.RebuildGeographyAsync(); Assert.Equal(66, result.Updated); Assert.Equal(64, result.Reused);
        Assert.Equal(130, reopened.GeographicCounts().Searchable);
        var unchanged = await reopened.RebuildGeographyAsync(); Assert.Equal(0, unchanged.Updated); Assert.Equal(130, unchanged.Reused);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reopened.RebuildGeographyAsync(cancellation: cancelled.Token));
        using (var connection = fixture.Connect()) using (var command = connection.CreateCommand())
        { command.CommandText = "UPDATE occurrences SET revision=revision+1 WHERE row_id=1"; command.ExecuteNonQuery(); }
        var first = Assert.Single(reopened.GetInventory(new InventoryFilter(Geography: new(GeographicState.Stale))).Items);
        Assert.False(reopened.ReadGeography(first.Id)!.Current); Assert.Equal(129, reopened.GeographicCounts().Searchable);
        Assert.DoesNotContain(reopened.SearchGeography(new(Box: new(-90, -180, 90, 180), Size: 200)).Items, m => m.Occurrence == first.Id);
        output.WriteLine(fixture.Base);
    }

    [ExifToolFact]
    public async Task Existing_exif_evidence_sidecars_duplicates_and_scopes_update_geography_read_only()
    {
        using var fixture = new Fixture(preserve: true);
        Directory.CreateDirectory(Path.Combine(fixture.Archive, "selected/nested"));
        var image = VisualFixtures.Encode(320, 240, VisualFixtures.Pattern);
        foreach (var path in new[] { "selected/one.png", "selected/two.png", "selected/nested/hidden.png", "outside.png" })
            File.WriteAllBytes(Path.Combine(fixture.Archive, path), image);
        var companion = Path.Combine(fixture.Archive, "selected/one.png.xmp");
        File.WriteAllText(companion, Xmp(-33.86, 151.21));
        File.WriteAllText(Path.Combine(fixture.Archive, "selected/two.png.xmp"), Xmp(0, 179.9));
        File.WriteAllText(Path.Combine(fixture.Archive, "selected/nested/hidden.png.xmp"), Xmp(90, 40));
        File.WriteAllBytes(Path.Combine(fixture.Archive, "selected/embedded.jpg"), MetadataFixtures.RichJpeg());
        var before = DiscoveryTests.Snapshot(fixture.Archive);
        var files = new WindowsArchiveFileSystem(); var source = fixture.Service(files).Register(fixture.Archive, "Real geographic fixture");
        using var provider = new ExifToolProvider(Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL"));
        var worker = new ScanWorker(fixture.Store, files, fixture.Clock, metadata: new MetadataWorker(fixture.Store, fixture.Store, files, new WindowsMetadataFiles(files), provider, fixture.Clock));
        var scope = new PhotoArchive.Application.AiExperiments.DescriptionScope("selected", false, false, new("unused", "1", "unused", "unused", "unused", "", null, 0, false), new());
        async Task Run(bool recursive = false)
        {
            var job = fixture.Store.EnqueueProcessing(source.Id, scope with { Recursive = recursive }, true, false, false, false);
            while (await worker.RunNextAsync()) { }
            Assert.All(fixture.Store.ProcessingJobs(job), stage => Assert.Equal(JobState.Completed, stage.State));
        }
        await Run(); Assert.Equal(before, DiscoveryTests.Snapshot(fixture.Archive));
        var one = Assert.Single(fixture.Store.GetInventory(new InventoryFilter(FileName: "one.png")).Items);
        var two = Assert.Single(fixture.Store.GetInventory(new InventoryFilter(FileName: "two.png")).Items);
        Assert.Equal(-33.86, fixture.Store.ReadGeography(one.Id)!.Projection.Latitude);
        Assert.Equal(179.9, fixture.Store.ReadGeography(two.Id)!.Projection.Longitude);
        Assert.Equal(2, fixture.Store.GeographicCounts().Searchable);
        var first = fixture.Store.ReadGeography(one.Id)!; await Run(); Assert.Equal(first.MetadataRun, fixture.Store.ReadGeography(one.Id)!.MetadataRun);
        var embedded = Assert.Single(fixture.Store.GetInventory(new InventoryFilter(FileName: "embedded.jpg")).Items);
        Assert.NotEmpty(fixture.Store.ReadGeography(embedded.Id)!.Projection.Observations);
        File.WriteAllText(companion, Xmp(-34.25, 150.5)); before = DiscoveryTests.Snapshot(fixture.Archive); await Run();
        Assert.Equal(before, DiscoveryTests.Snapshot(fixture.Archive)); Assert.NotEqual(first.MetadataRun, fixture.Store.ReadGeography(one.Id)!.MetadataRun);
        Assert.Equal(-34.25, fixture.Store.ReadGeography(one.Id)!.Projection.Latitude);
        Assert.Equal(179.9, fixture.Store.ReadGeography(two.Id)!.Projection.Longitude);
        await Run(true); Assert.Equal(3, fixture.Store.GeographicCounts().Searchable);
        Assert.Single(fixture.Store.SearchGeography(new(Latitude: 90, Longitude: 0, RadiusMetres: 0)).Items);
        using var reopened = new SqliteCatalogue(fixture.Catalogue, fixture.Clock);
        Assert.Equal(-34.25, reopened.ReadGeography(one.Id)!.Projection.Latitude);
        output.WriteLine(fixture.Base);
    }

    [Fact]
    public async Task Indexed_queries_match_independent_spherical_reference_and_scoped_pagination()
    {
        using var fixture = new Fixture();
        var source = fixture.Service(new FakeArchive(fixture.Archive)).Register(fixture.Archive, "Spatial reference");
        var points = Seed(fixture, source.Id, 2000); await fixture.Store.RebuildGeographyAsync();
        foreach (var (latitude, longitude, radius) in new[] { (0d, 180d, 2_000_000d), (90d, 0d, 1_000_000d), (-90d, 20d, 1_000_000d), (0d, 0d, 0d), (-33.86, 151.21, 500_000d) })
        {
            var query = new GeographicQuery(Latitude: latitude, Longitude: longitude, RadiusMetres: radius, Size: 200);
            var actual = All(fixture.Store, query).Select(m => m.Row).ToArray();
            var expected = points.Where(p => ReferenceDistance(latitude, longitude, p.Lat, p.Lon) <= radius).Select(p => p.Row).ToArray();
            Assert.Equal(expected, actual);
        }
        var crossing = new GeographicBox(-15, 170, 15, -170);
        var expectedBox = points.Where(p => p.Lat >= -15 && p.Lat <= 15 && (p.Lon >= 170 || p.Lon <= -170)).Select(p => p.Row).ToArray();
        Assert.Equal(expectedBox, All(fixture.Store, new(Box: crossing, Size: 7)).Select(m => m.Row));
        Assert.Empty(fixture.Store.SearchGeography(new(Box: crossing, Source: Guid.NewGuid())).Items);
        var direct = All(fixture.Store, new(Box: new(-90, -180, 90, 180), Source: source.Id, Folder: "selected", Recursive: false, Size: 17));
        Assert.Equal(points.Count(p => !p.Nested), direct.Count); Assert.All(direct, p => Assert.DoesNotContain("nested/", p.Path));
        Assert.Empty(fixture.Store.SearchGeography(new(Box: new(-90, -180, 90, 180), Folder: "selected-other")).Items);
        Assert.Single(fixture.Store.SearchGeography(new(Box: new(0, 180, 0, 180))).Items);
        var exact = points[6]; var precise = new GeographicBox(exact.Lat, exact.Lon, exact.Lat, exact.Lon);
        Assert.Contains(fixture.Store.SearchGeography(new(Box: precise)).Items, p => p.Row == exact.Row);
    }

    internal static IReadOnlyList<GeographicMatch> All(SqliteCatalogue store, GeographicQuery query)
    {
        var results = new List<GeographicMatch>(); long? after = 0;
        while (after.HasValue) { var page = store.SearchGeography(query with { After = after.Value }); results.AddRange(page.Items); after = page.Next; }
        return results;
    }
    internal static double ReferenceDistance(double a, double b, double c, double d)
    {
        if (a == c && (a == 90 || a == -90 || GeographicMath.Longitude(b) == GeographicMath.Longitude(d))) return 0;
        static double Rad(double value) => value * Math.PI / 180;
        var u = new[] { Math.Cos(Rad(a)) * Math.Cos(Rad(b)), Math.Cos(Rad(a)) * Math.Sin(Rad(b)), Math.Sin(Rad(a)) };
        var v = new[] { Math.Cos(Rad(c)) * Math.Cos(Rad(d)), Math.Cos(Rad(c)) * Math.Sin(Rad(d)), Math.Sin(Rad(c)) };
        var cross = new[] { u[1] * v[2] - u[2] * v[1], u[2] * v[0] - u[0] * v[2], u[0] * v[1] - u[1] * v[0] };
        return GeographicMath.EarthRadiusMetres * Math.Atan2(Math.Sqrt(cross.Sum(x => x * x)), u.Zip(v, (x, y) => x * y).Sum());
    }
    internal sealed record Point(long Row, double Lat, double Lon, bool Nested);
    internal static List<Point> Seed(Fixture fixture, Guid source, int count)
    {
        var points = Points(count);
        using var connection = fixture.Connect(); using var transaction = connection.BeginTransaction(); using var insert = connection.CreateCommand();
        using var job = connection.CreateCommand(); job.Transaction = transaction;
        job.CommandText = "INSERT INTO jobs(source_id,binding,state,created_at,kind) VALUES(@source,1,4,0,0) RETURNING id";
        job.Parameters.AddWithValue("@source", source.ToString("N")); var jobId = (long)job.ExecuteScalar()!;
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO occurrences(id,source_id,binding,path_key,relative_path,file_name,extension,format,size,modified_ticks,attributes,first_seen,last_seen,revision,last_job)
                VALUES(@id,@source,1,@path,@path,@name,'.jpg','JPEG',1,0,0,0,0,1,@job);
            INSERT INTO metadata_runs(occurrence_id,revision,provider_key,input_key,record_json) VALUES(@id,1,'synthetic','synthetic',@json);
            INSERT INTO metadata_current(occurrence_id,revision,run_id,status,gps) VALUES(@id,1,last_insert_rowid(),1,1);
            """;
        foreach (var name in new[] { "id", "source", "path", "name", "json" }) insert.Parameters.AddWithValue("@" + name, "");
        insert.Parameters["@source"].Value = source.ToString("N");
        insert.Parameters.AddWithValue("@job", jobId);
        for (var i = 0; i < count; i++)
        {
            var (lat, lon) = (points[i].Lat, points[i].Lon);
            var id = new Guid(i + 1, 0, 0, new byte[8]); var name = $"point-{i:D6}.jpg"; var nested = points[i].Nested;
            insert.Parameters["@id"].Value = id.ToString("N"); insert.Parameters["@path"].Value = "selected/" + (nested ? "nested/" : "") + name;
            insert.Parameters["@name"].Value = name; insert.Parameters["@json"].Value = JsonSerializer.Serialize(Record(id, lat, lon)); insert.ExecuteNonQuery();
        }
        transaction.Commit(); return points;
    }
    internal static List<Point> Points(int count)
    {
        var points = new List<Point>(); var random = new Random(572);
        var special = new[] { (0d, 0d), (90d, 40d), (-90d, -70d), (0d, 179.9), (0d, -179.9), (-33.86, 151.21), (0d, -180d) };
        for (var i = 0; i < count; i++)
        {
            var (lat, lon) = i < special.Length ? special[i] : (Math.Asin(random.NextDouble() * 2 - 1) * 180 / Math.PI, random.NextDouble() * 360 - 180);
            points.Add(new(i + 1, lat, lon, i % 3 == 0));
        }
        return points;
    }
    internal static MetadataRecord Record(Guid id, double latitude, double longitude) => new(id, 1, MetadataRecord.ContractVersion,
        new("synthetic", "1", "stored evidence"), DateTimeOffset.UnixEpoch, MetadataStatus.Complete, null, "JPEG", [],
        Evidence([Tag("GPSLatitude",Math.Abs(latitude)),Tag("GPSLatitudeRef",latitude<0?"S":"N"),
            Tag("GPSLongitude",Math.Abs(longitude)),Tag("GPSLongitudeRef",longitude<0?"W":"E"),Tag("GPSMapDatum","WGS84")]), [], [], new("JPEG", null, 16, 16, null, true));
    internal static MetadataTag Tag(string name, object value) => new("exif", "GPS", null, name, null, null, JsonSerializer.SerializeToElement(value));
    internal static MetadataEvidence[] Evidence(MetadataTag[] tags, string origin = "embedded", int offset = 0) => tags.Select((t, i) => new MetadataEvidence(offset + i + 1, origin, origin == "sidecar" ? "fixture.jpg.xmp" : null, 1, t)).ToArray();
    private static string Xmp(double latitude, double longitude) => FormattableString.Invariant($"""
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description xmlns:exif="http://ns.adobe.com/exif/1.0/" exif:GPSLatitude="{latitude}" exif:GPSLongitude="{longitude}" exif:GPSMapDatum="WGS-84" /></rdf:RDF></x:xmpmeta>
        """);
}
