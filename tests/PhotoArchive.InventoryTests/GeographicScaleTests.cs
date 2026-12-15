using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Geography;
using PhotoArchive.Infrastructure.Inventory;
using Xunit;
using Xunit.Abstractions;

namespace PhotoArchive.InventoryTests;

public sealed class GeographicScaleTests(ITestOutputHelper output)
{
    [GeographicScaleFact]
    public async Task Spatial_index_100000_occurrences_matches_reference_and_records_storage_latency()
    {
        using var fixture = new Fixture(preserve: true);
        var started = Stopwatch.GetTimestamp();
        var prior = Environment.GetEnvironmentVariable("PHOTOARCHIVE_GEOGRAPHIC_CATALOGUE");
        List<GeographicTests.Point> points; Guid sourceId;
        if (prior is not null)
        {
            using var old = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = prior, Mode = SqliteOpenMode.ReadOnly }.ToString());
            using var destination = fixture.Connect(); old.Open(); old.BackupDatabase(destination);
            points = GeographicTests.Points(100_000); sourceId = fixture.Store.Sources()[0].Id;
        }
        else
        {
            var source = fixture.Service(new FakeArchive(fixture.Archive)).Register(fixture.Archive, "Geographic scale synthetic");
            sourceId = source.Id; points = GeographicTests.Seed(fixture, source.Id, 100_000);
        }
        var seedOrCopyMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        long LogicalBytes()
        {
            using var connection = fixture.Connect(); using var command = connection.CreateCommand();
            command.CommandText = "SELECT (SELECT page_count FROM pragma_page_count())*(SELECT page_size FROM pragma_page_size())";
            return (long)command.ExecuteScalar()!;
        }
        var before = LogicalBytes(); started = Stopwatch.GetTimestamp();
        var rebuilt = await fixture.Store.RebuildGeographyAsync();
        var rebuildMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        Assert.Equal(100_000, rebuilt.Updated + rebuilt.Reused); Assert.Equal(100_000, fixture.Store.GeographicCounts().Searchable);
        var after = LogicalBytes();
        string sqlite;
        using (var connection = fixture.Connect()) using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT rtreecheck('geographic_spatial')"; Assert.Equal("ok", command.ExecuteScalar());
            command.CommandText = "SELECT sqlite_version()"; sqlite = (string)command.ExecuteScalar()!;
        }
        var workloads = new (string Name, GeographicQuery Query)[]
        {
            ("Local-radius",new(Latitude:-33.86,Longitude:151.21,RadiusMetres:50_000,Size:200)),
            ("Regional-radius",new(Latitude:-33.86,Longitude:151.21,RadiusMetres:500_000,Size:200)),
            ("Date-line-radius",new(Latitude:0,Longitude:180,RadiusMetres:2_000_000,Size:200)),
            ("North-pole-radius",new(Latitude:90,Longitude:60,RadiusMetres:1_000_000,Size:200)),
            ("South-pole-radius",new(Latitude:-90,Longitude:-40,RadiusMetres:1_000_000,Size:200)),
            ("Date-line-box",new(Box:new(-15,170,15,-170),Size:200)),
            ("Source-direct-folder",new(Box:new(-35,150,-32,153),Source:sourceId,Folder:"selected",Recursive:false,Size:200)),
            ("Worldwide-first-page",new(Box:new(-90,-180,90,180),Size:200))
        };
        var measurements = new List<object>();
        foreach (var (name, query) in workloads)
        {
            var times = new List<double>();
            for (var trial = 0; trial < 5; trial++)
            { started = Stopwatch.GetTimestamp(); fixture.Store.SearchGeography(query); times.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds); }
            var actual = query.Box is { South: -90, North: 90, West: -180, East: 180 }
                ? fixture.Store.SearchGeography(query).Items.ToArray() : GeographicTests.All(fixture.Store, query).ToArray();
            bool Contains(GeographicTests.Point point)
            {
                if (!query.Recursive && point.Nested) return false;
                if (query.Box is { } box) return point.Lat >= box.South && point.Lat <= box.North &&
                    (box.West <= box.East ? point.Lon >= box.West && point.Lon <= box.East : point.Lon >= box.West || point.Lon <= box.East);
                return GeographicTests.ReferenceDistance(query.Latitude!.Value, query.Longitude!.Value, point.Lat, point.Lon) <= query.RadiusMetres;
            }
            var reference = points.Where(Contains).Select(p => p.Row);
            if (name == "Worldwide-first-page") reference = reference.Take(200);
            Assert.Equal(reference, actual.Select(p => p.Row));
            measurements.Add(new { name, Matches = actual.Length, Latency = IntegratedQualificationTests.Summary(times) });
        }
        started = Stopwatch.GetTimestamp(); var repeat = await fixture.Store.RebuildGeographyAsync();
        var reuseMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds; Assert.Equal(0, repeat.Updated); Assert.Equal(100_000, repeat.Reused);
        // DBSTAT is not bundled. Measure allocated pages on a disposable backup, preserving the qualified catalogue.
        using var storageCopy = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(fixture.Base, "storage-measurement.sqlite") }.ToString());
        storageCopy.Open(); using (var original = fixture.Connect()) original.BackupDatabase(storageCopy);
        using var sizeCommand = storageCopy.CreateCommand();
        long UsedBytes() { sizeCommand.CommandText = "SELECT ((SELECT page_count FROM pragma_page_count())-(SELECT freelist_count FROM pragma_freelist_count()))*(SELECT page_size FROM pragma_page_size())"; return (long)sizeCommand.ExecuteScalar()!; }
        sizeCommand.CommandText = "DROP TRIGGER geographic_insert;DROP TRIGGER geographic_update;DROP TRIGGER geographic_delete;DROP TRIGGER geographic_revision;DROP TRIGGER geographic_metadata;"; sizeCommand.ExecuteNonQuery();
        var populatedBytes = UsedBytes(); sizeCommand.CommandText = "DROP TABLE geographic_spatial"; sizeCommand.ExecuteNonQuery();
        var withoutTree = UsedBytes(); sizeCommand.CommandText = "DROP TABLE geographic_current"; sizeCommand.ExecuteNonQuery(); var withoutProjection = UsedBytes();
        var report = new
        {
            Count = points.Count,
            sqlite,
            ReusedExistingFixture = prior is not null,
            seedOrCopyMs,
            rebuildMs,
            rebuilt,
            reuseMs,
            BeforeBytes = before,
            AfterBytes = after,
            ProjectionAndIndexBytes = populatedBytes - withoutProjection,
            SpatialIndexBytes = populatedBytes - withoutTree,
            measurements,
            PeakHarnessBytes = Process.GetCurrentProcess().PeakWorkingSet64
        };
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(fixture.Base, "geographic-qualification.json"), json); output.WriteLine(json); output.WriteLine(fixture.Base);
    }
}
internal sealed class GeographicScaleFactAttribute : FactAttribute
{
    public GeographicScaleFactAttribute()
    { if (Environment.GetEnvironmentVariable("PHOTOARCHIVE_GEOGRAPHIC_SCALE") != "1") Skip = "Opt-in new geographic spatial qualification on 100k synthetic occurrences."; }
}
