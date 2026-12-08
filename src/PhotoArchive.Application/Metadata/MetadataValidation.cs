using System.Text.Json;

namespace PhotoArchive.Application.Metadata;

public static partial class MetadataValidation
{
    private static readonly HashSet<string> Strings = new(StringComparer.Ordinal)
    {
        "detectedFormat", "mimeType", "colourSpace", "colourProfile", "compression", "cameraMake", "cameraModel",
        "lensMake", "lensModel", "flash", "meteringMode", "exposureProgram", "whiteBalance", "software",
        "title", "caption", "description", "headline", "keyword", "subjectCode", "event", "activity", "label",
        "classification", "person", "creator", "artist", "copyright", "rights", "attribution", "license",
        "city", "country", "state", "sublocation"
    };

    public static void Validate(MetadataRecord record)
    {
        if (record.OccurrenceId == Guid.Empty || record.Revision < 1 || record.Contract != MetadataRecord.ContractVersion ||
            string.IsNullOrWhiteSpace(record.Provider.Name) || string.IsNullOrWhiteSpace(record.Provider.Version) ||
            record.Status is not (MetadataStatus.Complete or MetadataStatus.Partial or MetadataStatus.Failed) ||
            record.Evidence.Any(item => item.Id < 1 || item.Repetition < 1 || item.Tag.Raw.ValueKind == JsonValueKind.Undefined ||
                string.IsNullOrWhiteSpace(item.Tag.Container) || string.IsNullOrWhiteSpace(item.Tag.Tag) ||
                item.Origin is not ("embedded" or "sidecar" or "filesystem") ||
                (item.Origin == "sidecar") != (item.Companion is not null)))
        {
            throw Invalid();
        }

        var ids = record.Evidence.Select(item => item.Id).ToHashSet();
        if (ids.Count != record.Evidence.Count || record.Assertions.Any(assertion =>
                assertion.EvidenceIds.Count == 0 || !assertion.EvidenceIds.All(ids.Contains) ||
                assertion.EvidenceIds.Distinct().Count() != assertion.EvidenceIds.Count ||
                !ValidValue(assertion) || (assertion.Language is not null &&
                    (assertion.Field is not ("title" or "description" or "caption" or "headline" or "rights") ||
                     !Language().IsMatch(assertion.Language)))))
        {
            throw Invalid();
        }
    }

    internal static bool IsLanguage(string value) => Language().IsMatch(value);

    private static bool ValidValue(MetadataAssertion assertion)
    {
        var value = assertion.Value;
        if (Strings.Contains(assertion.Field))
        {
            return value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString());
        }
        if (assertion.Field is "width" or "height" or "orientation" or "bitDepth" or "exposureSeconds" or "aperture" or
            "iso" or "focalLengthMm" or "exposureCompensation" or "rating")
        {
            return value.ValueKind == JsonValueKind.Number &&
                   MetadataNormalizer.Number(value) is { } number && MetadataNormalizer.ValidNumber(assertion.Field, number);
        }
        if (assertion.Field == "thumbnailAvailable")
        {
            return value.ValueKind is JsonValueKind.True or JsonValueKind.False;
        }
        if (value.ValueKind != JsonValueKind.Object)
        {
            return false;
        }
        return assertion.Field switch
        {
            "date" => ValidDate(assertion),
            "gps" => Member(value, "latitude") is >= -90 and <= 90 &&
                     Member(value, "longitude") is >= -180 and <= 180,
            "location" => assertion.Qualifier is "created" or "shown" && value.EnumerateObject().Any(),
            "region" => ValidRegion(Member(value, "x"), Member(value, "y"), Member(value, "width"), Member(value, "height")),
            _ => false
        };
    }

    private static bool ValidDate(MetadataAssertion assertion)
    {
        if (assertion.Qualifier is not ("capture" or "digitised" or "metadataCreated" or "metadataModified" or
            "filesystemCreated" or "filesystemModified"))
        {
            return false;
        }
        var date = MetadataNormalizer.Property(assertion.Value, "local");
        var precision = MetadataNormalizer.Property(assertion.Value, "precision");
        var offset = MetadataNormalizer.Property(assertion.Value, "offset");
        return date is { } raw && MetadataNormalizer.Text(raw) is { } local && precision is { } detail &&
               MetadataNormalizer.TryDate(local + (offset is { } zone ? MetadataNormalizer.Text(zone) : null)) is { } parsed &&
               MetadataNormalizer.Text(detail) == parsed.Precision;
    }

    internal static bool ValidRegion(double? x, double? y, double? w, double? h) =>
        x is >= 0 and <= 1 && y is >= 0 and <= 1 && w is > 0 and <= 1 && h is > 0 and <= 1 &&
        x + w <= 1.000000001 && y + h <= 1.000000001;

    private static double? Member(JsonElement value, string name) =>
        MetadataNormalizer.Property(value, name) is { ValueKind: JsonValueKind.Number } member
            ? MetadataNormalizer.Number(member) : null;

    private static InvalidDataException Invalid() => new("Invalid observed metadata contract.");

    [System.Text.RegularExpressions.GeneratedRegex(@"^(?:x-default|[A-Za-z]{1,8}(?:-[A-Za-z0-9]{1,8}){0,7})$")]
    private static partial System.Text.RegularExpressions.Regex Language();
}
