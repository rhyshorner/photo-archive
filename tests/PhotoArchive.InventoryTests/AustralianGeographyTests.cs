using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using NetTopologySuite.IO;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Geography;
using Xunit;
using Xunit.Abstractions;

namespace PhotoArchive.InventoryTests;

public sealed class AustralianGeographyTests(ITestOutputHelper output)
{
    [Fact]
    public void Acquired_pack_matches_independently_identified_public_municipalities()
    {
        var directory = Environment.GetEnvironmentVariable("PHOTOARCHIVE_AU_GEO_PACK");
        if (directory is null) { output.WriteLine("Australian municipality verification not configured."); return; }
        using var au = new LocalReverseGeocoder(directory, australian: true);
        // Public civic/museum sites and council jurisdiction evidence are linked in development.md; aliases below are Geoscape's labels.
        foreach (var (latitude, longitude, expected) in new[] { (-33.8731,151.2062,"Council of the City of Sydney"), (-34.0503,150.8322,"Campbelltown City Council"),
            (-35.1083,147.369,"Wagga Wagga City Council"), (-37.8033,144.9717,"Melbourne City"), (-27.4689,153.0234,"Brisbane City"),
            (-31.9587,115.856,"City of Perth"), (-34.9252,138.5995,"City of Adelaide"), (-42.8827,147.3316,"Hobart City Council"),
            (-12.4634,130.8456,"Darwin Municipality"), (-23.7,133.88,"Alice Springs Municipality") })
            Assert.Equal(expected, au.LookupAustralia(latitude, longitude, null).LocalGovernmentArea.Name);
        var act = au.LookupAustralia(-35.2931, 149.121, null);
        Assert.Equal("Acton", act.Locality.Name); Assert.Equal("Canberra Central", act.District!.Name); Assert.Equal(BoundaryCoverage.Missing, act.LocalGovernmentArea.Coverage);
        var island = au.LookupAustralia(-31.552, 159.078, null);
        Assert.Equal("Unincorporated area", island.LocalGovernmentArea.Matches.Single().Classification);
    }
    [Fact]
    public void Acquired_Australian_pack_qualifies_public_locations_and_measures_lookup()
    {
        var directory = Environment.GetEnvironmentVariable("PHOTOARCHIVE_AU_GEO_PACK");
        if (directory is null) { output.WriteLine("Australian real-pack qualification not configured."); return; }
        var started = Stopwatch.StartNew(); using var australian = new LocalReverseGeocoder(directory, australian: true);
        Assert.True(australian.Availability.Available); var cold = started.Elapsed.TotalMilliseconds;
        using var worldwide = new LocalReverseGeocoder(Environment.GetEnvironmentVariable("PHOTOARCHIVE_GEO_PACK"));
        var service = new RegionalReverseGeocoder(worldwide, australian);
        var cases = new[] {
            ("Sydney Town Hall", -33.8731,151.2062,"Sydney"),
            ("Campbelltown council",-34.0652,150.8142,"Campbelltown"),
            ("Campbelltown Sports Stadium",-34.0503,150.8322,"Leumeah"),
            ("Wagga Wagga",-35.1083,147.369,"Wagga Wagga"),
            ("Melbourne Museum",-37.8033,144.9717,"Carlton"),
            ("Brisbane City Hall",-27.4689,153.0234,"Brisbane City"),
            ("Perth Elizabeth Quay",-31.9587,115.856,"Perth"),
            ("Adelaide Town Hall",-34.9252,138.5995,"Adelaide"),
            ("Hobart Town Hall",-42.8827,147.3316,"Hobart"),
            ("Darwin city",-12.4634,130.8456,"Darwin City"),
            ("National Museum",-35.2931,149.121,"Acton"),
            ("Alice Springs",-23.7,133.88,"Alice Springs"),
            ("Lord Howe Island",-31.552,159.078,"Lord Howe Island") };
        var results = new List<object>(); var failed = new List<string>(); var latencies = new List<double>();
        foreach (var (site, lat, lon, expected) in cases)
        {
            started.Restart(); var result = australian.LookupAustralia(lat, lon, null); latencies.Add(started.Elapsed.TotalMilliseconds);
            results.Add(new { site, lat, lon, ExpectedLocality = expected, Result = result });
            output.WriteLine($"{site}: {result.State.Name} / {result.Locality.Name} ({result.Locality.Coverage}) / {result.LocalGovernmentArea.Name} ({result.LocalGovernmentArea.Coverage}); candidates {string.Join(",", result.Locality.Matches.Select(m => m.Name + ":" + m.Classification))}");
            if (!string.Equals(expected, result.Locality.Name, StringComparison.OrdinalIgnoreCase)) failed.Add(site);
            Assert.All(result.Towns, town => Assert.InRange(town.DistanceMetres, 0, 50_000));
        }
        var remote = australian.LookupAustralia(-25, 130, null); results.Add(new { site = "Remote inland", Result = remote });
        var ocean = australian.LookupAustralia(-34, 155, null); Assert.Null(ocean.Locality.Name); Assert.Null(ocean.LocalGovernmentArea.Name);
        var outside = service.Lookup(51.5074, -.1278); Assert.Equal("United Kingdom", outside.Country); Assert.Null(outside.Locality);
        started.Restart();
        for (var i = 0; i < 100; i++)
        { var item = cases[i % cases.Length]; var before = Stopwatch.GetTimestamp(); australian.LookupAustralia(item.Item2 + i * .000001, item.Item3, null); latencies.Add(Stopwatch.GetElapsedTime(before).TotalMilliseconds); }
        var batch = started.Elapsed.TotalSeconds; latencies.Sort();
        var report = new
        {
            ColdMilliseconds = cold,
            MedianMilliseconds = latencies[latencies.Count / 2],
            P95Milliseconds = latencies[(int)(latencies.Count * .95)],
            BatchCount = 100,
            BatchSeconds = batch,
            PerSecond = 100 / batch,
            WorkingSetBytes = Environment.WorkingSet,
            Results = results,
            UnresolvedExpectedSites = failed
        };
        File.WriteAllText(Path.Combine(directory, "qualification.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Assert.Empty(failed);
    }

    [Fact]
    public void Regional_guard_preserves_holes_overlaps_uncertainty_provenance_and_worldwide_fallback()
    {
        using var fixture = new Fixture(); var directory = SyntheticPack(fixture.Base);
        using var au = new LocalReverseGeocoder(directory, australian: true); using var missing = new LocalReverseGeocoder(null);
        var service = new RegionalReverseGeocoder(new World(), au);
        Assert.True(service.Availability.Available); Assert.Equal(2, service.Availability.Components!.Count);
        var result = service.Lookup(GeographicProjector.Project(GeographicTests.Record(Guid.NewGuid(), -30, 140)));
        Assert.Equal("Inner", result.Locality); Assert.Equal("Test LGA", result.LocalGovernmentArea); Assert.Equal("New South Wales", result.AdministrativeRegion);
        Assert.Equal("World State", result.Regions[0].Name); Assert.Contains("DetailedStateDiffersFromWorldwideRegionBothRetained", result.Issues);
        Assert.Equal("EPSG:7844 GDA2020", result.Australia!.Transformation.TargetCrs); Assert.Equal(50, result.Australia.Transformation.BoundaryGuardMetres);
        var projection = GeographicProjector.Project(GeographicTests.Record(Guid.NewGuid(), -30, 140)) with { AccuracyMetres = 10000 };
        Assert.Null(service.Lookup(projection).Locality);
        var edge = au.LookupAustralia(-30, 140.01, null); Assert.Equal(BoundaryCoverage.Ambiguous, edge.Locality.Coverage); Assert.Null(edge.Locality.Name);
        Assert.Equal(BoundaryCoverage.Ambiguous, au.LookupAustralia(-30, 140.0099, null).Locality.Coverage);
        Assert.Equal(BoundaryCoverage.Missing, au.LookupAustralia(-29, 139, null).Locality.Coverage);
        Assert.Equal(BoundaryCoverage.Ambiguous, au.LookupAustralia(-30.05, 140.05, null).Locality.Coverage);
        Assert.Equal(BoundaryCoverage.Unsupported, au.LookupAustralia(-30.3, 140.3, null).Locality.Coverage);
        Assert.Equal(BoundaryCoverage.Missing, au.LookupAustralia(-31.5, 138.5, null).Locality.Coverage);
        Assert.Equal("Multipart", au.LookupAustralia(-31.5, 139.5, null).Locality.Name);
        var without = new RegionalReverseGeocoder(new World(), new LocalReverseGeocoder(null, australian: true));
        Assert.Equal("world-test", without.Availability.Identity); Assert.Null(without.Lookup(-30, 140).Australia); Assert.Equal("World State", without.Lookup(-30, 140).AdministrativeRegion);
        Assert.Throws<ArgumentException>(() => service.Lookup(projection with { DatumState = GeographicDatum.Unknown }));
        var combined = service.Availability.Identity;
        File.WriteAllText(Path.Combine(directory, "active.json"), "invalid"); Assert.Equal("world-test", service.Availability.Identity); Assert.NotEqual(combined, service.Availability.Identity);
        Assert.Equal("World State", service.Lookup(-30, 140).AdministrativeRegion);
    }

    [Fact]
    public async Task Regional_results_reuse_invalidate_recover_and_support_classified_scoped_search()
    {
        using var fixture = new Fixture(); fixture.Put("unchanged.jpg", "synthetic image"); fixture.Put("unchanged.jpg.xmp", "synthetic companion");
        var hashes = Directory.GetFiles(fixture.Archive).Select(GeographicPackFiles.Hash).ToArray();
        var fs = new FakeArchive(fixture.Archive); var source = fixture.Service(fs).Register(fixture.Archive, "Regional synthetic"); GeographicTests.Seed(fixture, source.Id, 8); await fixture.Store.RebuildGeographyAsync();
        var pack = SyntheticPack(fixture.Base); using var au = new LocalReverseGeocoder(pack, australian: true); var service = new RegionalReverseGeocoder(new World(), au);
        // Reuse existing Phase 5A fixtures, changing cached observations only, never source files.
        using (var c = fixture.Connect()) using (var q = c.CreateCommand())
        {
            q.CommandText = "SELECT id FROM occurrences"; var ids = new List<Guid>(); using (var reader = q.ExecuteReader()) while (reader.Read()) ids.Add(Guid.Parse(reader.GetString(0)));
            foreach (var id in ids) { var record = GeographicTests.Record(id, -30, 140); q.CommandText = "UPDATE metadata_runs SET record_json=$json WHERE occurrence_id=$id"; q.Parameters.Clear(); q.Parameters.AddWithValue("$json", JsonSerializer.Serialize(record)); q.Parameters.AddWithValue("$id", id.ToString("N")); q.ExecuteNonQuery(); }
        }
        using (var c = fixture.Connect()) using (var q = c.CreateCommand()) { q.CommandText = "UPDATE geographic_current SET projection_version=0"; q.ExecuteNonQuery(); }
        await fixture.Store.RebuildGeographyAsync();
        long Queue(bool force = false) => fixture.Store.EnqueueProcessing(source.Id, new("selected", false, force, new("unused", "1", "local", "unused", "unused:unused", new string('0', 64), null, 0, true), new()), false, false, false, false, discover: false, geography: true, geographicPackIdentity: service.Availability.Identity);
        var worker = new GeographicEnrichmentWorker(fixture.Store, service); var scanner = new ScanWorker(fixture.Store, fs, fixture.Clock, geography: worker);
        var job = Queue(); await scanner.RunNextAsync(); Assert.Equal(JobState.Completed, fixture.Store.Job(job).State);
        var page = fixture.Store.SearchGeographicNames(new(GeographicNameKind.Locality, "Inner", Folder: "selected", Recursive: false, Region: "New South Wales"), service.Availability.Identity); Assert.Equal(5, page.Items.Count);
        Assert.All(page.Items, hit => { Assert.Equal("Inner", hit.Locality); Assert.Equal("Test LGA", hit.LocalGovernmentArea); Assert.NotNull(hit.RegionalFeature); });
        Assert.Empty(fixture.Store.SearchGeographicNames(new(GeographicNameKind.Locality, "Inner", Region: "Victoria"), service.Availability.Identity).Items);
        Assert.Equal(5, fixture.Store.SearchGeographicNames(new(GeographicNameKind.LocalGovernmentArea, "Test LGA"), service.Availability.Identity).Items.Count);
        job = Queue(); await scanner.RunNextAsync(); Assert.Equal(5, fixture.Store.Job(job).Skipped);
        job = Queue(true); await scanner.RunNextAsync(); Assert.Equal(5, fixture.Store.Job(job).Candidates);
        job = Queue(); fixture.Store.Control(job, JobAction.Pause); Assert.False(await scanner.RunNextAsync()); fixture.Store.Control(job, JobAction.Resume);
        var lease = fixture.Store.Claim(ScanWorker.LeaseDuration)!; fixture.Clock.Advance(TimeSpan.FromMinutes(1)); var recovered = fixture.Store.Claim(ScanWorker.LeaseDuration)!; Assert.True(recovered.Recovered); await worker.ProcessAsync(recovered, default);
        using (var reopened = new PhotoArchive.Infrastructure.Inventory.SqliteCatalogue(fixture.Catalogue, fixture.Clock)) Assert.True(reopened.ReadEnrichment(page.Items[0].Occurrence, service.Availability.Identity)!.Current);
        Assert.Empty(fs.Opened); Assert.Equal(hashes, Directory.GetFiles(fixture.Archive).Select(GeographicPackFiles.Hash).ToArray());
        var originalIdentity = service.Availability.Identity;
        var replacement = SyntheticPack(Path.Combine(fixture.Base, "replacement"), "second-pack");
        var descriptor = JsonSerializer.Deserialize<GeographicPackDescriptor>(File.ReadAllText(Path.Combine(replacement, "active.json")))!;
        File.Copy(Path.Combine(replacement, descriptor.File), Path.Combine(pack, "replacement.sqlite"));
        File.WriteAllText(Path.Combine(pack, "active.json"), JsonSerializer.Serialize(descriptor with { File = "replacement.sqlite" }));
        Assert.NotEqual(originalIdentity, service.Availability.Identity);
        Assert.False(fixture.Store.ReadEnrichment(page.Items[0].Occurrence, service.Availability.Identity)!.Current);
        job = Queue(); await scanner.RunNextAsync(); Assert.True(fixture.Store.ReadEnrichment(page.Items[0].Occurrence, service.Availability.Identity)!.Current);
        File.WriteAllText(Path.Combine(pack, "active.json"), "corrupt"); Assert.False(fixture.Store.ReadEnrichment(page.Items[0].Occurrence, service.Availability.Identity)!.Current);
    }

    [Fact]
    public void Regional_extraction_rejects_traversal_and_preserves_existing_data()
    {
        using var fixture = new Fixture(); var zip = Path.Combine(fixture.Base, "malicious.zip");
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create)) z.CreateEntry("LOCALITIES_TEST/../../escape");
        Assert.Throws<InvalidDataException>(() => AustralianPackBuilder.ExtractRequired(zip, fixture.Archive, default)); Assert.False(File.Exists(Path.Combine(fixture.Base, "escape")));
    }
    [Fact]
    public async Task Acquired_pack_measures_enrichment_storage_and_disambiguates_duplicate_localities()
    {
        var directory = Environment.GetEnvironmentVariable("PHOTOARCHIVE_AU_GEO_PACK"); if (directory is null) { output.WriteLine("Australian real-pack measurement not configured."); return; }
        using var fixture = new Fixture(); using var au = new LocalReverseGeocoder(directory, australian: true);
        using var world = new LocalReverseGeocoder(Environment.GetEnvironmentVariable("PHOTOARCHIVE_GEO_PACK")); var service = new RegionalReverseGeocoder(world, au); Assert.True(service.Availability.Available);
        // Public landmarks: NSW Battersea Park and Victoria Abbotsford Convent; same locality name, distinct jurisdictions.
        var nsw = au.LookupAustralia(-33.8516, 151.1287, null); var vic = au.LookupAustralia(-37.8036, 145.0026, null);
        Assert.Equal("Abbotsford", nsw.Locality.Name); Assert.Equal("Abbotsford", vic.Locality.Name);
        Assert.NotEqual(nsw.Locality.Matches[0].FeatureId, vic.Locality.Matches[0].FeatureId);
        Assert.Equal("New South Wales", nsw.Locality.Matches[0].AdministrativeRegion); Assert.Equal("Victoria", vic.Locality.Matches[0].AdministrativeRegion);
        var fs = new FakeArchive(fixture.Archive); var source = fixture.Service(fs).Register(fixture.Archive, "Public synthetic Australian sample"); GeographicTests.Seed(fixture, source.Id, 60);
        using (var c = fixture.Connect()) using (var q = c.CreateCommand())
        {
            q.CommandText = "SELECT id FROM occurrences ORDER BY row_id"; var ids = new List<Guid>(); using (var r = q.ExecuteReader()) while (r.Read()) ids.Add(Guid.Parse(r.GetString(0)));
            for (var i = 0; i < ids.Count; i++)
            {
                var origin = i % 3; var (lat, lon) = origin == 0 ? (-33.8516, 151.1287) : origin == 1 ? (-37.8036, 145.0026) : (-34.0503, 150.8322);
                var record = GeographicTests.Record(ids[i], lat + i * .000001, lon);
                q.CommandText = "UPDATE metadata_runs SET record_json=$json WHERE occurrence_id=$id"; q.Parameters.Clear(); q.Parameters.AddWithValue("$json", JsonSerializer.Serialize(record)); q.Parameters.AddWithValue("$id", ids[i].ToString("N")); q.ExecuteNonQuery();
            }
        }
        await fixture.Store.RebuildGeographyAsync();
        long Bytes() { using var c = fixture.Connect(); using var q = c.CreateCommand(); q.CommandText = "SELECT ((SELECT page_count FROM pragma_page_count())-(SELECT freelist_count FROM pragma_freelist_count()))*(SELECT page_size FROM pragma_page_size())"; return (long)q.ExecuteScalar()!; }
        var before = Bytes(); var job = fixture.Store.EnqueueProcessing(source.Id, new("selected", true, false, new("unused", "1", "local", "unused", "unused:unused", new string('0', 64), null, 0, true), new()), false, false, false, false, discover: false, geography: true, geographicPackIdentity: service.Availability.Identity);
        var scanner = new ScanWorker(fixture.Store, fs, fixture.Clock, geography: new GeographicEnrichmentWorker(fixture.Store, service)); var clock = Stopwatch.StartNew(); await scanner.RunNextAsync(); var seconds = clock.Elapsed.TotalSeconds;
        Assert.Equal(JobState.Completed, fixture.Store.Job(job).State); Assert.Equal(60, fixture.Store.EnrichmentCounts(service.Availability.Identity).Current); Assert.Empty(fs.Opened);
        Assert.Equal(20, fixture.Store.SearchGeographicNames(new(GeographicNameKind.Locality, "Abbotsford", Region: "New South Wales"), service.Availability.Identity).Items.Count);
        Assert.Equal(20, fixture.Store.SearchGeographicNames(new(GeographicNameKind.Locality, "Abbotsford", Region: "Victoria"), service.Availability.Identity).Items.Count);
        var report = new
        {
            Count = 60,
            Seconds = seconds,
            PerSecond = 60 / seconds,
            AddedCatalogueBytes = Bytes() - before,
            AllocatedBytesPerOccurrence = (Bytes() - before) / 60d,
            WorkingSetBytes = Environment.WorkingSet,
            DuplicateNames = new[] { nsw.Locality, vic.Locality }
        };
        File.WriteAllText(Path.Combine(directory, "processing-qualification.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true })); output.WriteLine(JsonSerializer.Serialize(report));
    }
    private sealed class World : IOfflineReverseGeocoder
    {
        public GeographicPackInfo Availability => new(true, "world-test", "test", 1, "world attribution");
        public ReverseGeographicResult Lookup(double latitude, double longitude, CancellationToken cancellation = default) => new(BoundaryCoverage.Covered, BoundaryCoverage.Covered, [new("country", "Australia", "AU", "AU", false, false)], [new("region", "World State", "AU", "AU-X", false, false)], [], []);
    }
    private static string SyntheticPack(string root, string identity = "synthetic")
    {
        var directory = Path.Combine(root, "regional"); Directory.CreateDirectory(directory); var file = Path.Combine(directory, "test.sqlite");
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString()))
        {
            c.Open(); using var q = c.CreateCommand(); q.CommandText = """
                PRAGMA user_version=1;CREATE TABLE manifest(json TEXT);
                CREATE TABLE features(id INTEGER PRIMARY KEY,level INTEGER,feature TEXT,name TEXT,country TEXT,code TEXT,disputed INTEGER,details TEXT);
                CREATE TABLE parts(id INTEGER PRIMARY KEY,feature INTEGER,wkb BLOB,qualified INTEGER);
                CREATE VIRTUAL TABLE boundaries USING rtree(id,west,east,south,north);
                CREATE TABLE places(id INTEGER PRIMARY KEY,name TEXT,ascii_name TEXT,country TEXT,country_name TEXT,admin1 TEXT,admin2 TEXT,latitude REAL,longitude REAL,feature TEXT,classification TEXT);
                CREATE VIRTUAL TABLE settlements USING rtree(id,west,east,south,north);
                """; q.ExecuteNonQuery();
            var geometries = new[] { (1, "New South Wales", "POLYGON((138 -32,142 -32,142 -28,138 -28,138 -32))", true), (2, "Inner", "POLYGON((139.9 -30.1,140.01 -30.1,140.01 -29.9,139.9 -29.9,139.9 -30.1))", true), (2, "Other", "POLYGON((140.01 -30.1,140.1 -30.1,140.1 -29.9,140.01 -29.9,140.01 -30.1))", true), (3, "Test LGA", "POLYGON((139 -31,141 -31,141 -29,139 -29,139 -31))", true), (2, "Overlap", "POLYGON((140.04 -30.08,140.08 -30.08,140.08 -30.04,140.04 -30.04,140.04 -30.08))", true), (2, "Invalid", "POLYGON((140.2 -30.4,140.4 -30.4,140.4 -30.2,140.2 -30.2,140.2 -30.4))", false) };
            geometries = [.. geometries, (2,"Holed","POLYGON((138.3 -31.7,138.7 -31.7,138.7 -31.3,138.3 -31.3,138.3 -31.7),(138.4 -31.6,138.4 -31.4,138.6 -31.4,138.6 -31.6,138.4 -31.6))",true),
                (2,"Multipart","MULTIPOLYGON(((139.3 -31.7,139.7 -31.7,139.7 -31.3,139.3 -31.3,139.3 -31.7)),((140.3 -31.7,140.7 -31.7,140.7 -31.3,140.3 -31.3,140.3 -31.7)))",true)];
            for (var i = 0; i < geometries.Length; i++)
            {
                var (level, name, wkt, valid) = geometries[i]; var geometry = new WKTReader().Read(wkt); var bounds = geometry.EnvelopeInternal;
                q.Parameters.Clear(); q.CommandText = "INSERT INTO features VALUES($id,$level,$feature,$name,'AU','NSW',0,$details);INSERT INTO parts VALUES($id,$id,$wkb,$valid);INSERT INTO boundaries VALUES($id,$w,$e,$s,$n)";
                foreach (var (key, value) in new (string, object)[] { ("id", i + 1), ("level", level), ("feature", "feature-" + i), ("name", name), ("details", JsonSerializer.Serialize(new { State = "New South Wales", Classification = "Gazetted Locality", SourceRecord = "record-" + i })), ("wkb", new WKBWriter().Write(geometry)), ("valid", valid), ("w", bounds.MinX), ("e", bounds.MaxX), ("s", bounds.MinY), ("n", bounds.MaxY) }) q.Parameters.AddWithValue("$" + key, value); q.ExecuteNonQuery();
            }
            q.Parameters.Clear(); q.CommandText = "INSERT INTO manifest VALUES($json)";
            var metadata = new GeographicPackMetadata(identity, 1, AustralianPackBuilder.Importer, new(DateTimeOffset.UnixEpoch, [], "", "", "Regional licence fixture"), 0, 1, 0, 1, new("NOV26", [], 4, 1)); q.Parameters.AddWithValue("$json", JsonSerializer.Serialize(metadata)); q.ExecuteNonQuery();
        }
        var meta = GeographicPackBuilderMetadata(file); var descriptor = new GeographicPackDescriptor("test.sqlite", GeographicPackFiles.Hash(file), new FileInfo(file).Length, meta); File.WriteAllText(Path.Combine(directory, "active.json"), JsonSerializer.Serialize(descriptor)); return directory;
    }
    private static GeographicPackMetadata GeographicPackBuilderMetadata(string file)
    { using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString()); c.Open(); using var q = c.CreateCommand(); q.CommandText = "SELECT json FROM manifest"; return JsonSerializer.Deserialize<GeographicPackMetadata>((string)q.ExecuteScalar()!)!; }
}
