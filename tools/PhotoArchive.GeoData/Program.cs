using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using PhotoArchive.Infrastructure.Geography;

try { return await RunAsync(args); }
catch (OperationCanceledException) { Console.Error.WriteLine("Geographic data operation cancelled; existing active pack is preserved."); return 130; }
catch (Exception error) { Console.Error.WriteLine($"Geographic data operation failed ({error.GetType().Name}); existing active pack is preserved. Check source manifest, archive validity, path access and storage budget."); return 1; }

static async Task<int> RunAsync(string[] args)
{
    if (args.Length != 2 && args.Length != 3)
    { Console.WriteLine("From the repository root: acquire|acquire-au <source-directory> | import|import-au <source-directory> <pack-directory>"); return 2; }
    var root = Path.GetFullPath(Environment.CurrentDirectory);
    if (!File.Exists(Path.Combine(root, "PhotoArchive.slnx"))) throw new InvalidOperationException("Run from the repository root.");
    string Local(string path)
    {
        var full = Path.GetFullPath(path);
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Use a repository-local directory.");
        GeographicPackFiles.RejectLinks(full); return full;
    }
    using var cancellation = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
    if (args[0] == "acquire-au" && args.Length == 2)
    { await AustralianAcquisition.RunAsync(Local(args[1]), cancellation.Token); return 0; }
    if (args[0] == "import-au" && args.Length == 3)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        var imported = AustralianPackBuilder.Build(Local(args[1]), Local(args[2]), cancellation.Token);
        Console.WriteLine(JsonSerializer.Serialize(new { imported.Pack.Identity, imported.Pack.Bytes, imported.TemporaryBytes, Seconds = started.Elapsed.TotalSeconds, WorkingSetBytes = Environment.WorkingSet, imported.Pack.Metadata.Australia, imported.Pack.Metadata.UnsupportedParts }, new JsonSerializerOptions { WriteIndented = true })); return 0;
    }
    if (args[0] == "import" && args.Length == 3)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        var result = GeographicPackBuilder.Build(Local(args[1]), Local(args[2]), cancellation.Token);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            result.Identity,
            result.Bytes,
            result.Metadata.Schema,
            result.Metadata.Importer,
            result.Metadata.Countries,
            result.Metadata.Regions,
            result.Metadata.Places,
            result.Metadata.UnsupportedParts,
            ImportSeconds = started.Elapsed.TotalSeconds,
            WorkingSetBytes = Environment.WorkingSet
        }, new JsonSerializerOptions { WriteIndented = true })); return 0;
    }
    if (args[0] != "acquire" || args.Length != 2) return 2;
    var directory = Local(args[1]); Directory.CreateDirectory(directory);
    if (Directory.EnumerateFileSystemEntries(directory).Any()) throw new IOException("Use a new empty acquisition directory; existing downloads are preserved.");
    const long maximum = 42_000_000;
    var files = new[]{
    ("ne_10m_admin_0_countries.zip","Natural Earth","admin-0 countries","5.1.1","https://naturalearth.s3.amazonaws.com/10m_cultural/ne_10m_admin_0_countries.zip"),
    ("ne_10m_admin_1_states_provinces.zip","Natural Earth","admin-1 regions","5.1.1","https://naturalearth.s3.amazonaws.com/10m_cultural/ne_10m_admin_1_states_provinces.zip"),
    ("cities500.zip","GeoNames","populated places","rolling","https://download.geonames.org/export/dump/cities500.zip"),
    ("admin1CodesASCII.txt","GeoNames","admin-1 names","rolling","https://download.geonames.org/export/dump/admin1CodesASCII.txt"),
    ("admin2Codes.txt","GeoNames","admin-2 names","rolling","https://download.geonames.org/export/dump/admin2Codes.txt"),
    ("countryInfo.txt","GeoNames","country names","rolling","https://download.geonames.org/export/dump/countryInfo.txt")};
    using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(5) };
    long total = 0; var sources = new List<GeographicSource>();
    foreach (var (file, dataset, layer, version, url) in files)
    {
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellation.Token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is { } bytes && total + bytes > maximum) throw new IOException("Approved geographic source budget would be exceeded.");
        var target = GeographicPackFiles.Child(directory, file);
        await using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
        await using (var input = await response.Content.ReadAsStreamAsync(cancellation.Token))
        {
            var buffer = new byte[65536]; int count;
            while ((count = await input.ReadAsync(buffer, cancellation.Token)) > 0)
            { total += count; if (total > maximum) throw new IOException("Approved geographic source budget exceeded."); await output.WriteAsync(buffer.AsMemory(0, count), cancellation.Token); }
        }
        var modified = response.Content.Headers.LastModified;
        sources.Add(new(file, dataset, layer, version == "rolling" ? (modified?.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ") ?? "acquired-" + DateTimeOffset.UtcNow.ToString("O")) : version,
            url, modified?.ToString("O"), GeographicPackFiles.Hash(target), new FileInfo(target).Length, "EPSG:4326",
            dataset == "Natural Earth" ? "Public domain" : "CC BY 4.0", dataset == "Natural Earth" ? "Made with Natural Earth. https://www.naturalearthdata.com/about/terms-of-use/" :
            "GeoNames https://www.geonames.org/ — CC BY 4.0 https://creativecommons.org/licenses/by/4.0/; filtered and indexed for offline nearby-place suggestions."));
        Console.WriteLine($"{file}: {new FileInfo(target).Length} bytes");
    }
    var notice = await client.GetStringAsync("https://download.geonames.org/export/dump/readme.txt", cancellation.Token);
    if (notice.Length > 65536 || !notice.Contains("Attribution 4.0", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("GeoNames licence changed; acquisition requires review.");
    var acquisition = new GeographicAcquisition(DateTimeOffset.UtcNow, sources, "Natural Earth public-domain data; https://www.naturalearthdata.com/about/terms-of-use/", notice);
    await File.WriteAllTextAsync(GeographicPackFiles.Child(directory, "acquisition.json"), JsonSerializer.Serialize(acquisition, new JsonSerializerOptions { WriteIndented = true }), cancellation.Token);
    await File.WriteAllTextAsync(GeographicPackFiles.Child(directory, "NOTICES.txt"), acquisition.NaturalEarthNotice + "\n\n" + notice + "\n\n" + sources.Last().Attribution, cancellation.Token);
    Console.WriteLine($"Source bytes: {total}. No photographic inputs were accepted or transmitted.");
    return 0;

}
