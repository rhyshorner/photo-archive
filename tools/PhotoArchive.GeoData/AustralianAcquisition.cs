using System.Text.Json;
using PhotoArchive.Infrastructure.Geography;

internal static class AustralianAcquisition
{
    public const string MetadataUrl = "https://data.gov.au/data/api/3/action/package_show?id=geoscape-administrative-boundaries";
    public const string Resource = "9af58fc0-da5f-4431-8f02-f3a4156fb277";
    public const string FileName = "nov26_adminbounds_gda_2020_shp.zip";
    public const string Url = "https://data.gov.au/data/dataset/bdcf5b09-89bc-47ec-9281-6b8e9ee147aa/resource/" + Resource + "/download/" + FileName;
    public const string Attribution = "Incorporates or developed using Administrative Boundaries © Geoscape Australia licensed by the Commonwealth of Australia under Creative Commons Attribution 4.0 International licence (CC BY 4.0).";
    public static async Task RunAsync(string directory, CancellationToken cancellation)
    {
        if (new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace < 18_000_000_000) throw new IOException("AustralianWorkspaceSpaceInsufficient");
        Directory.CreateDirectory(directory);
        if (Directory.EnumerateFileSystemEntries(directory).Any()) throw new IOException("Use a new empty acquisition directory.");
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromHours(1) };
        var metadata = await client.GetStringAsync(MetadataUrl, cancellation);
        if (metadata.Length > 1_000_000) throw new InvalidDataException("MetadataLimit");
        using var document = JsonDocument.Parse(metadata);
        var result = document.RootElement.GetProperty("result");
        var resource = result.GetProperty("resources").EnumerateArray().Single(r => r.GetProperty("id").GetString() == Resource);
        if (result.GetProperty("license_id").GetString() != "cc-by-4.0" || resource.GetProperty("url").GetString() != Url ||
            resource.GetProperty("name").GetString() != "NOV26 - Geoscape Admin Boundaries - ESRI Shapefile - GDA2020" ||
            !result.GetProperty("notes").GetString()!.Contains("Incorporates or developed using Administrative Boundaries", StringComparison.Ordinal))
            throw new InvalidDataException("ApprovedAustralianReleaseOrLicenceChanged");
        await File.WriteAllTextAsync(Path.Combine(directory, "catalogue.json"), metadata, cancellation);
        using var response = await client.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead, cancellation);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is not { } expected || expected > 1_500_000_000 || expected != resource.GetProperty("size").GetInt64())
            throw new InvalidDataException("AustralianAcquisitionBudgetOrSizeInvalid");
        var file = Path.Combine(directory, FileName); long actual = 0;
        await using (var input = await response.Content.ReadAsStreamAsync(cancellation))
        await using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1_048_576, true))
        {
            var buffer = new byte[1_048_576]; int count; var reported = 0L;
            while ((count = await input.ReadAsync(buffer, cancellation)) > 0)
            {
                actual += count;
                if (actual > expected || actual > 1_500_000_000) throw new InvalidDataException("AustralianAcquisitionBudgetExceeded");
                await output.WriteAsync(buffer.AsMemory(0, count), cancellation);
                if (actual - reported >= 100_000_000) { Console.WriteLine($"Australian source: {actual:N0} bytes"); reported = actual; }
            }
        }
        if (actual != expected) throw new InvalidDataException("AustralianAcquisitionIncomplete");
        var source = new GeographicSource(FileName, "Geoscape Administrative Boundaries", "State Boundaries; Localities; Local Government Areas; Town Points", "NOV26", Url,
            response.Content.Headers.LastModified?.ToString("O"), GeographicPackFiles.Hash(file), actual, "EPSG:7844", "CC BY 4.0", Attribution);
        await File.WriteAllTextAsync(Path.Combine(directory, "acquisition.json"), JsonSerializer.Serialize(source, new JsonSerializerOptions { WriteIndented = true }), cancellation);
        await File.WriteAllTextAsync(Path.Combine(directory, "NOTICES.txt"), Attribution + "\nhttps://geoscape.com.au/legal/data-copyright-and-disclaimer/\nhttps://creativecommons.org/licenses/by/4.0/\nModified: selected layers indexed in SQLite for offline geographic suggestions; original coordinates retained as GDA2020.\nAcquired " + DateTimeOffset.UtcNow.ToString("O"), cancellation);
        Console.WriteLine($"Acquired {actual} bytes; SHA-256 {source.Sha256}");
    }
}
