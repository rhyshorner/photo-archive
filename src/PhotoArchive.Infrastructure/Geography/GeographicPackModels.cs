using System.Security.Cryptography;
using System.Text.Json;

namespace PhotoArchive.Infrastructure.Geography;

public sealed record GeographicSource(string File, string Dataset, string Layer, string Version, string Url,
    string? LastModified, string Sha256, long Bytes, string Crs, string Licence, string Attribution);
public sealed record GeographicAcquisition(DateTimeOffset AcquiredAt, IReadOnlyList<GeographicSource> Sources,
    string NaturalEarthNotice, string GeoNamesNotice, string? RegionalNotice = null);
public sealed record RegionalLayer(string Path, string Release, string Crs, string Sha256, long Bytes);
public sealed record AustralianPackMetadata(string Release, IReadOnlyList<RegionalLayer> Layers, int Localities, int LocalGovernmentAreas);
public sealed record GeographicPackMetadata(string Id, int Schema, string Importer, GeographicAcquisition Acquisition,
    int Countries, int Regions, int Places, int UnsupportedParts, AustralianPackMetadata? Australia = null);
public sealed record GeographicPackDescriptor(string File, string Sha256, long Bytes, GeographicPackMetadata Metadata)
{
    public string Identity => Metadata.Id + ":" + Sha256;
}

public static class GeographicPackFiles
{
    public const int Schema = 1;
    public const string Importer = "world-pack-import-v1";
    public const long MaximumPackBytes = 250_000_000;
    public static string Hash(string file)
    { using var stream = File.OpenRead(file); return Convert.ToHexString(SHA256.HashData(stream)); }
    public static void RejectLinks(string path)
    {
        for (var current = Path.GetFullPath(path); !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("GeographicPackPathUnsupported");
    }
    public static string Child(string directory, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || Path.GetFileName(name) != name || name.Contains(':') || name.Contains('\\') || name.Contains('/') || name is "." or "..")
            throw new InvalidDataException("GeographicPackPathInvalid");
        var path = Path.Combine(Path.GetFullPath(directory), name); RejectLinks(path); return path;
    }
    public static GeographicPackDescriptor ReadDescriptor(string directory)
    {
        var pointer = Child(directory, "active.json");
        if (new FileInfo(pointer).Length > 128 * 1024) throw new InvalidDataException("GeographicManifestLimit");
        return JsonSerializer.Deserialize<GeographicPackDescriptor>(File.ReadAllText(pointer)) ?? throw new InvalidDataException("GeographicManifestInvalid");
    }
}
