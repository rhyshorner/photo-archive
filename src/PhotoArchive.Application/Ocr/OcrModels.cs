using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.VisualIdentity;

namespace PhotoArchive.Application.Ocr;

public sealed record OcrProfile(string Engine, string Version, string ModelDigest, string Language,
    string Preprocessing, string Settings)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Key => System.Text.Json.JsonSerializer.Serialize(this);
}

public sealed record OcrInput(byte[] Png, string Identity, int Width, int Height);
public sealed record OcrRegion(int Order, string Text, double X, double Y, double Width, double Height,
    float? RecognitionScore);
public enum OcrStatus { Complete, NoText, Unsupported, Failed }
public sealed record OcrResult(OcrStatus Status, string Text, IReadOnlyList<OcrRegion> Regions, string? Issue = null);
public sealed record OcrRecord(long Revision, bool Current, OcrProfile Profile, string InputIdentity, OcrResult Result);
public sealed record OcrMatch(Guid Occurrence, Guid SourceId, string Name, string Path, string Source, string Text);
public sealed record OcrCoverage(long Complete, long NoText, long Failed, long Stale, long Pending = 0);

public interface IOcrProvider
{
    OcrProfile Profile { get; }
    OcrInput Prepare(DecodedImage image, CancellationToken cancellation);
    Task<OcrResult> RecogniseAsync(OcrInput input, CancellationToken cancellation);
}

public interface IOcrWorker
{
    Task ProcessAsync(ScanLease lease, CancellationToken cancellation);
}

public interface IOcrCatalogue
{
    OcrRecord? ReadOcr(Guid occurrence);
    OcrCoverage OcrCounts();
    IReadOnlyList<OcrMatch> SearchOcr(string query, Guid? source = null, string folder = "");
}

public static class OcrValidation
{
    public static void Validate(OcrResult result)
    {
        if (!Enum.IsDefined(result.Status) || result.Text.Length > 65536 || result.Regions.Count > 2000 || result.Regions.Sum(r => (long)r.Text.Length) > 131072 ||
            result.Status == OcrStatus.NoText && (!string.IsNullOrWhiteSpace(result.Text) || result.Regions.Count != 0))
            throw new ArgumentException("OCR output exceeds its limits or has inconsistent status.");
        foreach (var region in result.Regions)
        {
            if (region.Order < 0 || region.Text.Length > 4096 || !double.IsFinite(region.X) ||
                !double.IsFinite(region.Y) || !double.IsFinite(region.Width) || !double.IsFinite(region.Height) ||
                region.X < 0 || region.Y < 0 || region.Width < 0 || region.Height < 0 ||
                region.X + region.Width > 1.000001 || region.Y + region.Height > 1.000001 ||
                region.RecognitionScore is { } score && (!float.IsFinite(score) || score < 0 || score > 100))
                throw new ArgumentException("OCR text region is invalid.");
        }
    }
}
