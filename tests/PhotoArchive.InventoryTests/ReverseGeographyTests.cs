using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using NetTopologySuite.Features;
using NetTopologySuite.IO;
using NetTopologySuite.IO.Esri;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Geography;
using PhotoArchive.Infrastructure.Inventory;
using Xunit;
using Xunit.Abstractions;

namespace PhotoArchive.InventoryTests;

public sealed class ReverseGeographyTests(ITestOutputHelper output)
{
    [Fact]
    public void Pack_preserves_provenance_topology_uncertainty_distance_and_safe_activation()
    {
        using var fixture = new Fixture();
        var sources = Sources(fixture.Base); var directory = Path.Combine(fixture.Base, "pack");
        var descriptor = GeographicPackBuilder.Build(sources, directory);
        using (var lookup = new LocalReverseGeocoder(directory))
        {
            Assert.True(lookup.Availability.Available); Assert.Equal(descriptor.Identity, lookup.Availability.Identity);
            Assert.Contains("CC BY 4.0", lookup.Availability.Attribution);
            var hole = lookup.Lookup(0, 0); Assert.Equal(BoundaryCoverage.Missing, hole.CountryCoverage);
            var inner = lookup.Lookup(2, 2); Assert.Equal("Synthetic", inner.Country); Assert.Equal("Region", inner.AdministrativeRegion);
            Assert.Equal("Nearby fiction", inner.Settlements[0].Name); Assert.InRange(inner.Settlements[0].DistanceMetres, 0, 1);
            Assert.All(inner.Settlements, p => Assert.InRange(p.DistanceMetres, 0, 50_000));
            Assert.Equal(BoundaryCoverage.Ambiguous, lookup.Lookup(0, 5).CountryCoverage); // shared border
            Assert.Equal(BoundaryCoverage.Ambiguous, lookup.Lookup(2, 4.5).CountryCoverage); // overlap
            Assert.Equal("Synthetic", lookup.Lookup(15, 15).Country); // disjoint multipolygon
            Assert.Equal("Date line", lookup.Lookup(0, 179.5).Country);
            Assert.Equal("Date line", lookup.Lookup(0, -179.5).Country);
            Assert.Equal("Date line", lookup.Lookup(0, 180).Country);
            Assert.Equal("Polar", lookup.Lookup(-89, 40).Country);
            Assert.Equal(BoundaryCoverage.Ambiguous, lookup.Lookup(-90, 40).CountryCoverage);
            Assert.Equal(BoundaryCoverage.Missing, lookup.Lookup(40, 40).CountryCoverage); // offshore/remote
            Assert.Empty(lookup.Lookup(40, 40).Settlements);
            Assert.Equal(BoundaryCoverage.Unsupported, lookup.Lookup(30, 30).CountryCoverage);
            Assert.Throws<ArgumentException>(() => lookup.Lookup(double.NaN, 0));
            var current = File.ReadAllText(Path.Combine(directory, "active.json"));
            var countryInfo = File.ReadAllText(Path.Combine(sources, "countryInfo.txt"));
            File.AppendAllText(Path.Combine(sources, "countryInfo.txt"), "changed");
            Assert.Throws<InvalidDataException>(() => GeographicPackBuilder.Build(sources, directory));
            Assert.Equal(current, File.ReadAllText(Path.Combine(directory, "active.json")));
            Assert.Equal("Synthetic", lookup.Lookup(2, 2).Country);
            File.WriteAllText(Path.Combine(sources, "countryInfo.txt"), countryInfo.Replace("Synthetic", "Changed fixture", StringComparison.Ordinal));
            var acquisitionFile = Path.Combine(sources, "acquisition.json");
            var acquisition = JsonSerializer.Deserialize<GeographicAcquisition>(File.ReadAllText(acquisitionFile))!;
            acquisition = acquisition with
            {
                Sources = acquisition.Sources.Select(s => s.File != "countryInfo.txt" ? s :
                s with { Sha256 = GeographicPackFiles.Hash(Path.Combine(sources, s.File)), Bytes = new FileInfo(Path.Combine(sources, s.File)).Length, Version = "snapshot-two" }).ToArray()
            };
            File.WriteAllText(acquisitionFile, JsonSerializer.Serialize(acquisition));
            var replacement = GeographicPackBuilder.Build(sources, directory);
            Assert.NotEqual(descriptor.Identity, replacement.Identity);
            Assert.Equal(replacement.Identity, lookup.Availability.Identity);
            Assert.Equal("Synthetic", lookup.Lookup(2, 2).Country);
            descriptor = replacement;
        }
        var db = Path.Combine(directory, descriptor.File);
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        {
            c.Open(); using var q = c.CreateCommand(); q.CommandText = "SELECT json FROM manifest";
            Assert.Contains("licence fixture", (string)q.ExecuteScalar()!);
            q.CommandText = "DELETE FROM places"; Assert.Throws<SqliteException>(() => q.ExecuteNonQuery());
        }
        File.WriteAllText(db, "corrupt");
        using var invalid = new LocalReverseGeocoder(directory); Assert.False(invalid.Availability.Available);
        using var missing = new LocalReverseGeocoder(Path.Combine(fixture.Base, "absent")); Assert.False(missing.Availability.Available);
        using var disabled = new LocalReverseGeocoder(null); Assert.False(disabled.Availability.Available);
    }

    [Fact]
    public void Extraction_rejects_traversal_and_excessive_entries_without_touching_existing_files()
    {
        using var fixture = new Fixture(); var zip = Path.Combine(fixture.Base, "bad.zip");
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create)) using (var w = new StreamWriter(z.CreateEntry("../escape").Open())) w.Write("unsafe");
        Assert.Throws<InvalidDataException>(() => GeographicPackBuilder.Extract(zip, fixture.Archive));
        Assert.False(File.Exists(Path.Combine(fixture.Base, "escape")));
        var many = Path.Combine(fixture.Base, "many.zip");
        using (var z = ZipFile.Open(many, ZipArchiveMode.Create)) for (var i = 0; i < 65; i++) z.CreateEntry(i.ToString(CultureInfo.InvariantCulture));
        Assert.Throws<InvalidDataException>(() => GeographicPackBuilder.Extract(many, fixture.Archive));
        File.WriteAllText(Path.Combine(fixture.Archive, "existing"), "preserved");
        var overwrite = Path.Combine(fixture.Base, "overwrite.zip");
        using (var z = ZipFile.Open(overwrite, ZipArchiveMode.Create)) z.CreateEntry("existing");
        Assert.Throws<IOException>(() => GeographicPackBuilder.Extract(overwrite, fixture.Archive));
        Assert.Equal("preserved", File.ReadAllText(Path.Combine(fixture.Archive, "existing")));
    }

    [Fact]
    public async Task Cached_scoped_enrichment_reuses_recovers_fences_and_invalidates_coordinate_and_pack_changes()
    {
        using var fixture = new Fixture();
        var fs = new FakeArchive(fixture.Archive); var source = fixture.Service(fs).Register(fixture.Archive, "Synthetic geography");
        fixture.Put("source-integrity.jpg", "synthetic original"); fixture.Put("source-integrity.jpg.xmp", "synthetic companion");
        var originalHashes = Directory.GetFiles(fixture.Archive).ToDictionary(p => Path.GetFileName(p)!, GeographicPackFiles.Hash);
        GeographicTests.Seed(fixture, source.Id, 8); await fixture.Store.RebuildGeographyAsync();
        var geocoder = new FakeGeocoder(); var worker = new GeographicEnrichmentWorker(fixture.Store, geocoder);
        var scanner = new ScanWorker(fixture.Store, fs, fixture.Clock, geography: worker);
        long Enqueue(bool recursive = false, bool force = false) => fixture.Store.EnqueueProcessing(source.Id, Scope(recursive, force), false, false, false, false,
            discover: false, geography: true, geographicPackIdentity: geocoder.Availability.Identity);
        var job = Enqueue(); Assert.True(await scanner.RunNextAsync()); Assert.Equal(JobState.Completed, fixture.Store.Job(job).State);
        Assert.Equal(5, fixture.Store.Job(job).Candidates); Assert.Empty(fs.Opened);
        Assert.Contains("5 valid GPS lookups", fixture.Store.ProcessingDetails(fixture.Store.Job(job)));
        var match = Assert.Single(fixture.Store.SearchGeographicNames(new(GeographicNameKind.Country, "Synthetic", Source: source.Id, Folder: "selected", Size: 1), "pack-one").Items);
        Assert.Equal(GeographicNameKind.Country, match.Kind);
        var evidence = fixture.Store.ReadEnrichment(match.Occurrence, "pack-one")!;
        Assert.True(evidence.Current); Assert.NotNull(evidence.MetadataRun); Assert.Equal(ReverseGeographicResult.Implementation, evidence.Implementation);
        Assert.Contains("nearby suggestion", match.NearbySettlements);
        Assert.Empty(fixture.Store.SearchGeographicNames(new(GeographicNameKind.Country, "Nearby"), "pack-one").Items);
        Assert.NotEmpty(fixture.Store.SearchGeographicNames(new(GeographicNameKind.NearbySettlement, "Nearby"), "pack-one").Items);
        Assert.NotNull(fixture.Store.SearchGeographicNames(new(GeographicNameKind.AdministrativeRegion, "Region", Size: 1), "pack-one").Next);
        var calls = geocoder.Calls; job = Enqueue(); await scanner.RunNextAsync(); Assert.Equal(calls, geocoder.Calls); Assert.Equal(5, fixture.Store.Job(job).Skipped);
        job = Enqueue(force: true); await scanner.RunNextAsync(); Assert.Equal(calls + 5, geocoder.Calls);
        job = Enqueue(recursive: true); fixture.Store.Control(job, JobAction.Pause); Assert.False(await scanner.RunNextAsync());
        fixture.Store.Control(job, JobAction.Resume);
        var expired = fixture.Store.Claim(ScanWorker.LeaseDuration)!;
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var recovered = fixture.Store.Claim(ScanWorker.LeaseDuration)!; Assert.True(recovered.Recovered);
        var (_, target) = fixture.Store.NextEnrichment(expired);
        Assert.False(fixture.Store.SaveEnrichment(expired, target!, "pack-one", "key", null, false));
        await worker.ProcessAsync(recovered, default); Assert.Equal(JobState.Completed, fixture.Store.Job(job).State);
        Assert.Equal(8, fixture.Store.EnrichmentCounts("pack-one").Current);
        using (var reopened = new SqliteCatalogue(fixture.Catalogue, fixture.Clock)) Assert.True(reopened.ReadEnrichment(match.Occurrence, "pack-one")!.Current);
        Assert.False(fixture.Store.ReadEnrichment(match.Occurrence, "pack-two")!.Current);
        Assert.Empty(fixture.Store.SearchGeographicNames(new(GeographicNameKind.Country, "Synthetic"), "pack-two").Items);
        // Metadata replacement can reuse the very same metadata run ID: invalidate by observation snapshot as well.
        fixture.Store.EnqueueMetadata(source.Id, true); var metadataLease = fixture.Store.Claim(ScanWorker.LeaseDuration)!;
        var metadataTarget = fixture.Store.NextMetadata(metadataLease)!;
        var changedId = metadataTarget.Id;
        Assert.True(fixture.Store.CheckpointMetadata(metadataLease, metadataTarget, "synthetic", GeographicTests.Record(changedId, 12, 34)));
        fixture.Store.Finish(metadataLease, false, null);
        Assert.False(fixture.Store.ReadEnrichment(changedId, "pack-one")!.Current);
        job = Enqueue(recursive: true); await scanner.RunNextAsync(); Assert.True(fixture.Store.ReadEnrichment(changedId, "pack-one")!.Current);
        // Force-replacing an existing metadata run in place must still invalidate derived results.
        fixture.Store.EnqueueMetadata(source.Id, true); metadataLease = fixture.Store.Claim(ScanWorker.LeaseDuration)!;
        metadataTarget = fixture.Store.NextMetadata(metadataLease)!;
        var priorRun = fixture.Store.ReadGeography(metadataTarget.Id)!.MetadataRun;
        var unknownDatum = GeographicTests.Record(metadataTarget.Id, 13, 35);
        unknownDatum = unknownDatum with { Evidence = unknownDatum.Evidence.Where(e => e.Tag.Tag != "GPSMapDatum").ToArray() };
        fixture.Store.CheckpointMetadata(metadataLease, metadataTarget, "synthetic", unknownDatum);
        fixture.Store.Finish(metadataLease, false, null);
        Assert.Equal(priorRun, fixture.Store.ReadGeography(metadataTarget.Id)!.MetadataRun);
        Assert.False(fixture.Store.ReadEnrichment(metadataTarget.Id, "pack-one")!.Current);
        calls = geocoder.Calls; job = Enqueue(recursive: true); await scanner.RunNextAsync();
        Assert.Equal(calls, geocoder.Calls); Assert.Equal(EnrichmentStatus.Ineligible, fixture.Store.ReadEnrichment(metadataTarget.Id, "pack-one")!.Status);
        using (var c = fixture.Connect()) using (var q = c.CreateCommand())
        { q.CommandText = "UPDATE occurrences SET revision=revision+1 WHERE id=$id"; q.Parameters.AddWithValue("$id", changedId.ToString("N")); q.ExecuteNonQuery(); }
        Assert.False(fixture.Store.ReadEnrichment(changedId, "pack-one")!.Current);
        job = Enqueue(recursive: true); await scanner.RunNextAsync(); Assert.Equal(EnrichmentStatus.Ineligible, fixture.Store.ReadEnrichment(changedId, "pack-one")!.Status);
        job = Enqueue(); fixture.Store.Control(job, JobAction.Cancel); Assert.False(await scanner.RunNextAsync());
        geocoder.FailLookup = true;
        job = Enqueue(recursive: true, force: true); Assert.True(await scanner.RunNextAsync());
        Assert.Equal(JobState.Failed, fixture.Store.Job(job).State);
        Assert.Equal("GeographicLookupFailed", fixture.Store.Job(job).LastError);
        geocoder.FailLookup = false;
        job = Enqueue(); geocoder.Identity = "pack-two"; Assert.True(await scanner.RunNextAsync()); Assert.Equal("GeographicPackChanged", fixture.Store.Job(job).LastError);
        job = Enqueue(); geocoder.Available = false; await scanner.RunNextAsync(); Assert.Equal("GeographicPackUnavailable", fixture.Store.Job(job).LastError);
        Assert.Empty(fs.Opened);
        Assert.Equal(originalHashes, Directory.GetFiles(fixture.Archive).ToDictionary(p => Path.GetFileName(p)!, GeographicPackFiles.Hash));
    }

    [Fact]
    public void Acquired_pack_qualifies_multiple_continents_and_measures_lookup()
    {
        var directory = Environment.GetEnvironmentVariable("PHOTOARCHIVE_GEO_PACK");
        if (directory is null) { output.WriteLine("Real-pack qualification not configured; set PHOTOARCHIVE_GEO_PACK."); return; }
        var watch = Stopwatch.StartNew(); using var lookup = new LocalReverseGeocoder(directory);
        Assert.True(lookup.Availability.Available); var coldMs = watch.Elapsed.TotalMilliseconds;
        var examples = new[] { ("Sydney", -33.86, 151.21, "Australia"), ("London", 51.5074, -0.1278, "United Kingdom"),
            ("Paris", 48.8566, 2.3522, "France"), ("New York", 40.7128, -74.006, "United States of America"),
            ("Tokyo", 35.6762, 139.6503, "Japan"), ("Nairobi", -1.2864, 36.8172, "Kenya"), ("Sao Paulo", -23.55, -46.6333, "Brazil") };
        var qualified = new List<object>(); var times = new List<double>();
        foreach (var (city, lat, lon, country) in examples)
        {
            watch.Restart(); var result = lookup.Lookup(lat, lon); times.Add(watch.Elapsed.TotalMilliseconds);
            Assert.Equal(country, result.Country); Assert.NotEmpty(result.Settlements);
            qualified.Add(new
            {
                city,
                result.Country,
                result.AdministrativeRegion,
                result.CountryCoverage,
                result.RegionCoverage,
                Nearby = result.Settlements.Select(p => new { p.Name, p.DistanceMetres })
            });
        }
        Assert.Equal(BoundaryCoverage.Missing, lookup.Lookup(0, -140).CountryCoverage);
        Assert.Empty(lookup.Lookup(0, -140).Settlements);
        Assert.Equal(BoundaryCoverage.Missing, lookup.Lookup(90, 40).CountryCoverage);
        qualified.Add(new { name = "Antarctic interior", result = lookup.Lookup(-89, 40) });
        watch.Restart();
        for (var i = 0; i < 200; i++)
        {
            var example = examples[i % examples.Length]; var before = Stopwatch.GetTimestamp();
            lookup.Lookup(example.Item2 + i * 0.00001, example.Item3); times.Add(Stopwatch.GetElapsedTime(before).TotalMilliseconds);
        }
        var batchMs = watch.Elapsed.TotalMilliseconds; times.Sort();
        var report = new
        {
            Pack = lookup.Availability,
            ColdMilliseconds = coldMs,
            MedianMilliseconds = times[times.Count / 2],
            P95Milliseconds = times[(int)(times.Count * .95)],
            BatchCount = 200,
            BatchMilliseconds = batchMs,
            PerSecond = 200000 / batchMs,
            WorkingSetBytes = Environment.WorkingSet,
            Qualified = qualified
        };
        var reportFile = Path.Combine(directory, "qualification.json"); File.WriteAllText(reportFile, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        output.WriteLine(JsonSerializer.Serialize(report));
    }

    private static DescriptionScope Scope(bool recursive, bool force) => new("selected", recursive, force,
        new("unused", "1", "local", "unused", "unused:unused", new string('0', 64), null, 0, true), new());

    [Fact]
    public async Task Acquired_pack_measures_representative_cached_processing_and_catalogue_overhead()
    {
        var directory = Environment.GetEnvironmentVariable("PHOTOARCHIVE_GEO_PACK");
        if (directory is null) { output.WriteLine("Real-pack processing measurement not configured."); return; }
        using var fixture = new Fixture(); var fs = new FakeArchive(fixture.Archive);
        var source = fixture.Service(fs).Register(fixture.Archive, "Synthetic performance sample");
        GeographicTests.Seed(fixture, source.Id, 200); await fixture.Store.RebuildGeographyAsync();
        using var lookup = new LocalReverseGeocoder(directory); Assert.True(lookup.Availability.Available);
        long AllocatedBytes()
        {
            using var c = fixture.Connect(); using var q = c.CreateCommand();
            q.CommandText = "SELECT ((SELECT page_count FROM pragma_page_count())-(SELECT freelist_count FROM pragma_freelist_count()))*(SELECT page_size FROM pragma_page_size())";
            return (long)q.ExecuteScalar()!;
        }
        var before = AllocatedBytes();
        var job = fixture.Store.EnqueueProcessing(source.Id, Scope(true, false), false, false, false, false, discover: false, geography: true, geographicPackIdentity: lookup.Availability.Identity);
        var scanner = new ScanWorker(fixture.Store, fs, fixture.Clock, geography: new GeographicEnrichmentWorker(fixture.Store, lookup));
        var started = Stopwatch.StartNew(); await scanner.RunNextAsync(); var elapsed = started.Elapsed.TotalSeconds;
        Assert.Equal(JobState.Completed, fixture.Store.Job(job).State); Assert.Equal(200, fixture.Store.EnrichmentCounts(lookup.Availability.Identity).Current);
        Assert.Empty(fs.Opened);
        var added = AllocatedBytes() - before;
        var report = new { Count = 200, Seconds = elapsed, PerSecond = 200 / elapsed, AddedCatalogueBytes = added, AllocatedBytesPerOccurrence = added / 200d, WorkingSetBytes = Environment.WorkingSet };
        File.WriteAllText(Path.Combine(directory, "processing-qualification.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        output.WriteLine(JsonSerializer.Serialize(report));
    }
    private sealed class FakeGeocoder : IOfflineReverseGeocoder
    {
        public string Identity { get; set; } = "pack-one";
        public bool Available { get; set; } = true;
        public bool FailLookup { get; set; }
        public int Calls { get; private set; }
        public GeographicPackInfo Availability => new(Available, Available ? Identity : null, "test", 1, "fictional");
        public ReverseGeographicResult Lookup(double latitude, double longitude, CancellationToken cancellation = default)
        {
            Calls++;
            if (FailLookup) throw new IOException("Synthetic lookup interruption");
            return new(BoundaryCoverage.Covered, BoundaryCoverage.Covered, [new("c", "Synthetic", "XX", "XX", false, false)],
                [new("r", "Region", "XX", "XX-R", false, false)], [new("p", "Nearby", "Nearby", "XX", "Synthetic", "Region", null, 10)], []);
        }
    }
    private static string Sources(string root)
    {
        var directory = Path.Combine(root, "sources"); Directory.CreateDirectory(directory);
        var shapes = Path.Combine(root, "shapes"); Directory.CreateDirectory(shapes);
        var reader = new WKTReader();
        var wkts = new[] {
            ("Synthetic", "MULTIPOLYGON(((-5 -5,-5 5,5 5,5 -5,-5 -5),(-1 -1,1 -1,1 1,-1 1,-1 -1)),((14 14,14 16,16 16,16 14,14 14)))"),
            ("Neighbour", "POLYGON((5 -5,5 5,8 5,8 -5,5 -5))"),
            ("Overlap", "POLYGON((4 1,4 3,6 3,6 1,4 1))"),
            ("Date line", "POLYGON((179 -2,179 2,-179 2,-179 -2,179 -2))"),
            ("Polar", "POLYGON((-180 -90,-180 -80,-90 -80,0 -80,90 -80,180 -80,180 -90,-180 -90))"),
            ("Invalid", "POLYGON((28 28,32 32,28 32,32 28,28 28))") };
        foreach (var (stem, region) in new[] { ("ne_10m_admin_0_countries", false), ("ne_10m_admin_1_states_provinces", true) })
        {
            var features = wkts.Select((f, i) => new Feature(reader.Read(f.Item2), new AttributesTable {
                { "NE_ID", i + 1 }, { "NAME_EN", region ? "Region" : f.Item1 }, { "ISO_A2", "XX" }, { "BRK_DIFF", 0 } })).ToArray();
            Shapefile.WriteAllFeatures(features, Path.Combine(shapes, stem + ".shp"));
            File.WriteAllText(Path.Combine(shapes, stem + ".VERSION.txt"), "5.1.1"); File.WriteAllText(Path.Combine(shapes, stem + ".prj"), "GEOGCS[\"WGS_1984\"]");
            using var zip = ZipFile.Open(Path.Combine(directory, stem + ".zip"), ZipArchiveMode.Create);
            foreach (var file in Directory.EnumerateFiles(shapes, stem + ".*")) zip.CreateEntryFromFile(file, Path.GetFileName(file));
        }
        using (var zip = ZipFile.Open(Path.Combine(directory, "cities500.zip"), ZipArchiveMode.Create))
        using (var w = new StreamWriter(zip.CreateEntry("cities500.txt").Open()))
            w.WriteLine("1\tNearby fiction\tNearby fiction\t\t2\t2\tP\tPPL\tXX\t\t01\t001\t\t\t1000\t\t\tEtc/UTC\t2026-01-01");
        File.WriteAllText(Path.Combine(directory, "countryInfo.txt"), "XX\tXXX\t0\tXX\tSynthetic\n");
        File.WriteAllText(Path.Combine(directory, "admin1CodesASCII.txt"), "XX.01\tRegion\tRegion\t1\n");
        File.WriteAllText(Path.Combine(directory, "admin2Codes.txt"), "XX.01.001\tDistrict\tDistrict\t2\n");
        var sources = Directory.EnumerateFiles(directory).Select(p => new GeographicSource(Path.GetFileName(p), p.Contains("ne_10m", StringComparison.Ordinal) ? "Natural Earth" : "GeoNames",
            "synthetic", p.Contains("ne_10m", StringComparison.Ordinal) ? "5.1.1" : "synthetic", "https://example.invalid/fixture", null, GeographicPackFiles.Hash(p), new FileInfo(p).Length,
            "EPSG:4326", p.Contains("ne_10m", StringComparison.Ordinal) ? "Public domain" : "CC BY 4.0", "licence fixture")).ToArray();
        File.WriteAllText(Path.Combine(directory, "acquisition.json"), JsonSerializer.Serialize(new GeographicAcquisition(DateTimeOffset.UnixEpoch, sources, "licence fixture", "licence fixture CC BY 4.0")));
        return directory;
    }
}
