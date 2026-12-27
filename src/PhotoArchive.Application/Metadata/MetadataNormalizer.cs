using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PhotoArchive.Application.Metadata;

public static partial class MetadataNormalizer
{
    private static readonly Dictionary<string, string> Scalars = new(StringComparer.OrdinalIgnoreCase)
    {
        ["FileType"]="detectedFormat", ["MIMEType"]="mimeType", ["ImageWidth"]="width", ["ImageHeight"]="height",
        ["ExifImageWidth"]="width", ["ExifImageHeight"]="height", ["Orientation"]="orientation",
        ["BitsPerSample"]="bitDepth", ["BitDepth"]="bitDepth", ["ColorSpace"]="colourSpace",
        ["ProfileDescription"]="colourProfile", ["Compression"]="compression", ["CompressionType"]="compression",
        ["ThumbnailImage"]="thumbnailAvailable", ["ThumbnailLength"]="thumbnailAvailable",
        ["Make"]="cameraMake", ["Model"]="cameraModel", ["LensMake"]="lensMake", ["LensModel"]="lensModel",
        ["ExposureTime"]="exposureSeconds", ["FNumber"]="aperture", ["ISO"]="iso",
        ["FocalLength"]="focalLengthMm", ["ExposureCompensation"]="exposureCompensation",
        ["Flash"]="flash", ["MeteringMode"]="meteringMode", ["ExposureProgram"]="exposureProgram",
        ["WhiteBalance"]="whiteBalance", ["Software"]="software", ["CreatorTool"]="software",
        ["Title"]="title", ["ObjectName"]="title", ["Caption-Abstract"]="caption",
        ["ImageDescription"]="description", ["Description"]="description", ["Headline"]="headline",
        ["Keywords"]="keyword", ["Subject"]="keyword", ["SubjectCode"]="subjectCode", ["SubjectReference"]="subjectCode",
        ["Event"]="event", ["Activity"]="activity", ["Rating"]="rating", ["Label"]="label", ["Scene"]="classification",
        ["PersonInImage"]="person", ["Creator"]="creator", ["By-line"]="creator", ["Artist"]="artist",
        ["Copyright"]="copyright", ["CopyrightNotice"]="copyright", ["Rights"]="rights", ["UsageTerms"]="rights",
        ["Credit"]="attribution", ["AttributionName"]="attribution", ["License"]="license",
        ["WebStatement"]="license", ["City"]="city", ["Country"]="country", ["Country-PrimaryLocationName"]="country",
        ["State"]="state", ["Province-State"]="state", ["Sub-location"]="sublocation", ["Location"]="sublocation"
    };
    private static readonly HashSet<string> Numeric = new(StringComparer.Ordinal)
    {
        "width", "height", "orientation", "bitDepth", "exposureSeconds", "aperture", "iso",
        "focalLengthMm", "exposureCompensation", "rating"
    };
    private static readonly HashSet<string> Sets = new(StringComparer.Ordinal)
        { "keyword", "person", "creator", "subjectCode", "classification", "region" };
    private static readonly HashSet<string> Formats = new(StringComparer.OrdinalIgnoreCase)
        { "JPEG", "PNG", "TIFF", "BMP", "GIF", "WEBP", "HEIC", "HEIF", "HIF", "DNG",
          "ARW", "CR2", "CR3", "CRW", "NEF", "NRW", "ORF", "RAF", "RW2", "PEF", "SRW", "RWL", "3FR", "IIQ", "X3F" };
    private static readonly HashSet<string> XmpGroups = new(StringComparer.OrdinalIgnoreCase)
        { "XMP-dc", "XMP-xmp", "XMP-xmpRights", "XMP-exif", "XMP-exifEX", "XMP-tiff", "XMP-aux",
          "XMP-photoshop", "XMP-iptcCore", "XMP-iptcExt", "XMP-mwg-rs" };

    public static string ProviderKey(MetadataProviderInfo provider) =>
        JsonSerializer.Serialize(new[] { provider.Name, provider.Version, provider.Options, MetadataRecord.ContractVersion });

    public static MetadataRecord Normalize(
        MetadataTarget target, MetadataProviderInfo provider, MetadataInputs inputs, ProviderRead image,
        IReadOnlyList<(CompanionObservation Companion, ProviderRead Read)> companions, DateTimeOffset now)
    {
        var evidence = new List<MetadataEvidence>();
        AppendEvidence(evidence, image.Tags, "embedded", null);
        foreach (var (companion, read) in companions)
        {
            AppendEvidence(evidence, read.Tags, "sidecar", companion.Path);
        }
        AppendEvidence(evidence,
        [
            new MetadataTag("filesystem", "Inventory", null, "FileName", null, null, Json(target.FileName)),
            new MetadataTag("filesystem", "Inventory", null, "CandidateFormat", null, null, Json(target.CandidateFormat)),
            new MetadataTag("filesystem", "Inventory", null, "FileSize", null, null, Json(target.Size)),
            new MetadataTag("filesystem", "Inventory", null, "FileModified", null, null, Json(target.ModifiedAt)),
            new MetadataTag("filesystem", "Inventory", null, "FileCreated", null, null, Json(target.CreatedAt))
        ], "filesystem", null);

        var assertions = new List<MetadataAssertion>();
        var standard = evidence.Where(item => item.Tag.Container != "xmp" || XmpGroups.Contains(item.Tag.Group)).ToArray();
        foreach (var item in standard)
        {
            if (Scalars.TryGetValue(item.Tag.Tag, out var field))
            {
                AddScalar(assertions, field, item);
            }
        }
        foreach (var origin in standard.GroupBy(item => (item.Origin, item.Companion)))
        {
            var tags = origin.ToArray();
            AddDates(assertions, tags);
            AddGps(assertions, tags);
            foreach (var region in tags.Where(item => item.Tag.Tag is "RegionInfo" or "ImageRegion"))
            {
                AddRegions(assertions, region, assertions);
            }
            foreach (var location in tags.Where(item => item.Tag.Tag is "LocationCreated" or "LocationShown"))
            {
                foreach (var value in Values(location.Tag.Raw).Where(value => value.ValueKind == JsonValueKind.Object))
                {
                    var place = new Dictionary<string, string?>
                    {
                        ["country"] = MemberText(value, "CountryName", "LocationCountryName", "Country"),
                        ["countryCode"] = MemberText(value, "CountryCode", "LocationCountryCode"),
                        ["state"] = MemberText(value, "ProvinceState", "LocationProvinceState", "State"),
                        ["city"] = MemberText(value, "City", "LocationCity"),
                        ["sublocation"] = MemberText(value, "Sublocation", "LocationSublocation"),
                        ["name"] = MemberText(value, "LocationName", "Name")
                    };
                    if (place.Values.Any(member => !string.IsNullOrWhiteSpace(member)))
                    {
                        Add(assertions, "location", location.Tag.Tag == "LocationCreated" ? "created" : "shown", Json(place), location);
                    }
                }
            }
        }

        var embeddedType = evidence.FirstOrDefault(item => item.Origin == "embedded" && item.Tag.Tag == "FileType");
        var identified = embeddedType is null ? null : Text(embeddedType.Tag.Raw);
        var supported = identified is not null && Formats.Contains(identified);
        var issue = image.Issue ?? companions.Select(entry => entry.Read.Issue).FirstOrDefault(value => value is not null) ??
            (inputs.Companions.Any(item => item.Binding == CompanionBinding.Ambiguous) ? "AmbiguousCompanion" :
             inputs.Companions.Any(item => item.Binding == CompanionBinding.Unsafe) ? "UnsafeCompanion" : null);
        if (!supported)
        {
            issue ??= identified is null ? "UnidentifiedFormat" : "UnsupportedFormat";
        }
        var conflicts = assertions.Where(item => !Sets.Contains(item.Field))
            .GroupBy(item => (item.Field, item.Qualifier, item.Language))
            .Where(group => group.Select(item => item.Value.GetRawText()).Distinct(StringComparer.Ordinal).Skip(1).Any())
            .Select(group => string.Join("/", new[] { group.Key.Field, group.Key.Qualifier, group.Key.Language }
                .Where(part => part is not null)))
            .Order(StringComparer.Ordinal).ToArray();
        var status = image.Failed || !supported ? MetadataStatus.Failed :
            issue is not null ? MetadataStatus.Partial : MetadataStatus.Complete;
        var projection = new MetadataProjection(identified, null, null, null,
            Effective(assertions, "cameraModel") is { } camera ? Text(camera) : null,
            Effective(assertions, "gps") is not null);
        var record = new MetadataRecord(target.Id, target.Revision, MetadataRecord.ContractVersion,
            provider, now, status, issue, identified, inputs.Companions, evidence, assertions, conflicts, projection);
        MetadataValidation.Validate(record);
        return ResolveProjection(record);
    }

    public static MetadataRecord ResolveProjection(MetadataRecord record)
    {
        var (width, height) = EncodedDimensions(record);
        var dates = record.Assertions.Where(a => a.Field == "date" && a.Qualifier == "capture")
            .Select(a => a.Value).DistinctBy(v => v.GetRawText()).ToArray();
        var capture = dates.Length == 1 ? Text(dates[0].GetProperty("local")) : AgreedCalendarDate(dates);
        return record with { Projection = record.Projection with { Width = width, Height = height, CaptureDate = capture } };
    }

    private static (int? Width, int? Height) EncodedDimensions(MetadataRecord record)
    {
        if (record.Status == MetadataStatus.Failed) return (null, null);
        if (record.DetectedFormat is not ("JPEG" or "PNG"))
            return (EffectiveInt(record.Assertions, "width"), EffectiveInt(record.Assertions, "height"));

        // ExifTool's File group describes the primary encoded frame. EXIF, XMP and
        // thumbnail directories can describe a different image or an earlier edit.
        int? Dimension(string name)
        {
            var values = record.Evidence.Where(e => e.Origin == "embedded" && e.Tag.Tag == name &&
                    (record.DetectedFormat == "JPEG" && e.Tag.Container == "file" && e.Tag.Group == "File" ||
                     record.DetectedFormat == "PNG" && e.Tag.Group == "PNG" && e.Tag.Identifier == (name == "ImageWidth" ? "ID-0" : "ID-4")))
                .Select(e => Number(e.Tag.Raw)).Distinct().Take(2).ToArray();
            return values.Length == 1 && values[0] is > 0 and <= 65535 && values[0] % 1 == 0
                ? (int)values[0]!.Value : null;
        }
        var width = Dimension("ImageWidth");
        var height = Dimension("ImageHeight");
        return width.HasValue && height.HasValue ? (width, height) : (null, null);
    }

    private static string? AgreedCalendarDate(JsonElement[] dates)
    {
        if (dates.Length == 0) return null;
        var calendar = dates.Select(d => Text(d.GetProperty("local"))!.Split('T')[0]).ToArray();
        var shortest = calendar.MinBy(d => d.Length)!;
        // A shared prefix is useful only when an observation explicitly has that
        // precision. Two contradictory full dates must not become a guessed month.
        return calendar.All(d => d.StartsWith(shortest, StringComparison.Ordinal)) ? shortest : null;
    }

    private static void AppendEvidence(List<MetadataEvidence> evidence, IReadOnlyList<MetadataTag> tags,
        string origin, string? companion)
    {
        var repetitions = new Dictionary<(string, string, string?, string, string?), int>();
        foreach (var tag in tags)
        {
            var key = (tag.Container, tag.Group, tag.Namespace, tag.Tag, tag.Language);
            var repetition = repetitions.GetValueOrDefault(key) + 1;
            repetitions[key] = repetition;
            evidence.Add(new MetadataEvidence(evidence.Count + 1, origin, companion, repetition, tag));
        }
    }

    private static void AddScalar(List<MetadataAssertion> assertions, string field, MetadataEvidence item)
    {
        if (field == "thumbnailAvailable")
        {
            if (item.Tag.Tag != "ThumbnailLength" || Number(item.Tag.Raw) is > 0)
            {
                Add(assertions, field, null, Json(true), item);
            }
            return;
        }
        foreach (var raw in Values(item.Tag.Raw))
        {
            if (Numeric.Contains(field))
            {
                if (Number(raw) is { } number && ValidNumber(field, number))
                {
                    Add(assertions, field, null, Json(number), item);
                }
            }
            else if (Text(raw) is { } value && !string.IsNullOrWhiteSpace(value))
            {
                Add(assertions, field, null, Json(value), item);
            }
        }
    }

    internal static bool ValidNumber(string field, double value) => field switch
    {
        "orientation" => value is >= 1 and <= 8 && value % 1 == 0,
        "width" or "height" or "bitDepth" => value > 0 && value <= int.MaxValue && value % 1 == 0,
        "rating" => value is >= -1 and <= 5 && value % 1 == 0,
        "exposureCompensation" => double.IsFinite(value),
        _ => value > 0 && double.IsFinite(value)
    };

    private static void AddDates(List<MetadataAssertion> assertions, MetadataEvidence[] tags)
    {
        foreach (var item in tags)
        {
            var kind = item.Tag.Tag switch
            {
                "DateTimeOriginal" or "DateCreated" => "capture",
                "DateTimeDigitized" or "DigitalCreationDate" => "digitised",
                "CreateDate" when item.Tag.Container == "exif" => "digitised",
                "CreateDate" => "metadataCreated",
                "ModifyDate" or "MetadataDate" => "metadataModified",
                "FileCreated" => "filesystemCreated",
                "FileModified" => "filesystemModified",
                _ => null
            };
            if (kind is null || Text(item.Tag.Raw) is not { } source)
            {
                continue;
            }
            var related = new List<MetadataEvidence> { item };
            var clockTag = item.Tag.Tag switch { "DateCreated" => "TimeCreated", "DigitalCreationDate" => "DigitalCreationTime", _ => null };
            if (clockTag is not null && item.Tag.Container == "iptc-iim" &&
                Find(tags, item, clockTag) is { } time && Text(time.Tag.Raw) is { } clock)
            {
                source += " " + clock;
                related.Add(time);
            }
            if (TryDate(source) is not { } local)
            {
                continue;
            }
            var suffix = kind switch { "capture" => "Original", "digitised" => "Digitized", _ => "" };
            if (item.Tag.Container == "exif" && local.Precision == "second" &&
                Find(tags, item, "SubSecTime" + suffix) is { } sub && Text(sub.Tag.Raw) is { } fraction &&
                fraction.Length is > 0 and <= 12 && fraction.All(char.IsAsciiDigit))
            {
                local = local with { Local = local.Local + "." + fraction, Precision = "fraction" };
                related.Add(sub);
            }
            if (item.Tag.Container == "exif" && local.Offset is null &&
                Find(tags, item, "OffsetTime" + suffix) is { } offset && Text(offset.Tag.Raw) is { } zone &&
                ValidOffset(zone))
            {
                local = local with { Offset = zone };
                related.Add(offset);
            }
            Add(assertions, "date", kind, Json(new { local = local.Local, precision = local.Precision, offset = local.Offset }),
                related.ToArray());
        }
    }

    internal sealed record NormalDate(string Local, string Precision, string? Offset);

    internal static NormalDate? TryDate(string value)
    {
        if (value.Length > 80)
        {
            return null;
        }
        var match = DatePattern().Match(value.Trim());
        if (!match.Success)
        {
            return null;
        }
        var y = match.Groups["y"].Value;
        var m = match.Groups["m"].Value;
        var d = match.Groups["d"].Value;
        var h = match.Groups["h"].Value;
        var sec = match.Groups["s"].Value;
        var f = match.Groups["f"].Value;
        var zone = match.Groups["z"].Value;
        var calendar = y + "-" + (m.Length == 0 ? "01" : m) + "-" + (d.Length == 0 ? "01" : d);
        if (!DateOnly.TryParseExact(calendar, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
            (h.Length != 0 && !TimeOnly.TryParseExact(h + ":" + (sec.Length == 0 ? "00" : sec), "HH:mm:ss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) || (zone.Length != 0 && !ValidOffset(zone)))
        {
            return null;
        }
        var local = y + (m.Length == 0 ? "" : "-" + m) + (d.Length == 0 ? "" : "-" + d) +
            (h.Length == 0 ? "" : "T" + h) + (sec.Length == 0 ? "" : ":" + sec) + f;
        var precision = f.Length != 0 ? "fraction" : sec.Length != 0 ? "second" : h.Length != 0 ? "minute" :
            d.Length != 0 ? "day" : m.Length != 0 ? "month" : "year";
        return new NormalDate(local, precision, zone.Length == 0 ? null : zone);
    }

    private static bool ValidOffset(string value) => OffsetPattern().IsMatch(value);

    private static void AddGps(List<MetadataAssertion> assertions, MetadataEvidence[] tags)
    {
        foreach (var lat in tags.Where(item => item.Tag.Tag == "GPSLatitude"))
        {
            var lon = Find(tags, lat, "GPSLongitude");
            var latRef = Find(tags, lat, "GPSLatitudeRef");
            var lonRef = Find(tags, lat, "GPSLongitudeRef");
            if (lon is null || Coordinate(lat, latRef, "N", "S", 90) is not { } y ||
                Coordinate(lon, lonRef, "E", "W", 180) is not { } x)
            {
                continue;
            }
            var altitude = Find(tags, lat, "GPSAltitude");
            var altitudeRef = Find(tags, lat, "GPSAltitudeRef");
            var height = altitude is null ? null : Number(altitude.Tag.Raw);
            var direction = altitudeRef is null ? null : Number(altitudeRef.Tag.Raw);
            if (direction is not (null or 0 or 1))
            {
                height = null;
            }
            else if (height is not null && direction == 1)
            {
                height = -Math.Abs(height.Value);
            }
            var accuracy = Find(tags, lat, "GPSHPositioningError");
            var metres = accuracy is null ? null : Number(accuracy.Tag.Raw);
            var gpsDate = Find(tags, lat, "GPSDateStamp");
            var gpsTime = Find(tags, lat, "GPSTimeStamp");
            var stamp = gpsDate is not null && gpsTime is not null
                ? TryDate(Text(gpsDate.Tag.Raw) + " " + Text(gpsTime.Tag.Raw)) : null;
            Add(assertions, "gps", null,
                Json(new { latitude = y, longitude = x, altitudeMetres = height,
                    accuracyMetres = metres is >= 0 ? metres : null, utc = stamp is null ? null : stamp.Local + "Z" }),
                new[] { lat, lon, latRef, lonRef, altitude, altitudeRef, accuracy, gpsDate, gpsTime }.OfType<MetadataEvidence>().ToArray());
        }
    }

    private static double? Coordinate(MetadataEvidence item, MetadataEvidence? reference, string positive, string negative, int bound)
    {
        var direction = reference is null ? null : Text(reference.Tag.Raw)?.Trim().ToUpperInvariant();
        if (Number(item.Tag.Raw) is not { } value || Math.Abs(value) > bound ||
            (direction is not null && direction != positive && direction != negative) ||
            (direction is null && item.Tag.Container == "exif") || (direction == positive && value < 0))
        {
            return null;
        }
        return direction == negative ? -Math.Abs(value) : value;
    }

    private static void AddRegions(List<MetadataAssertion> result, MetadataEvidence item, List<MetadataAssertion> assertions)
    {
        var property = Property(item.Tag.Raw, "RegionList");
        foreach (var region in Values(property ?? item.Tag.Raw))
        {
            var area = Property(region, "Area") ?? Property(region, "RegionBoundary") ?? Property(region, "Boundary");
            if (area is not { } bounds ||
                MemberNumber(bounds, "X", "RbX") is not { } x || MemberNumber(bounds, "Y", "RbY") is not { } y ||
                MemberNumber(bounds, "W", "Width", "RbW") is not { } w ||
                MemberNumber(bounds, "H", "Height", "RbH") is not { } h)
            {
                continue;
            }
            var unit = MemberText(bounds, "Unit", "RbUnit");
            if (unit is "pixel")
            {
                if (EffectiveInt(assertions, "width") is not { } width || EffectiveInt(assertions, "height") is not { } height)
                {
                    continue;
                }
                x /= width; w /= width; y /= height; h /= height;
            }
            else if (unit is not ("normalized" or "relative" or null))
            {
                continue;
            }
            if (item.Tag.Tag == "RegionInfo")
            {
                x -= w / 2; y -= h / 2;
            }
            var orientations = assertions.Where(assertion => assertion.Field == "orientation").ToArray();
            var orientation = EffectiveInt(assertions, "orientation");
            if (orientations.Length != 0 && orientation is null)
            {
                continue;
            }
            var rect = Orient(x, y, w, h, orientation ?? 1);
            if (!MetadataValidation.ValidRegion(rect.X, rect.Y, rect.W, rect.H))
            {
                continue;
            }
            var ids = new[] { item.Id }.Concat(orientations.SelectMany(assertion => assertion.EvidenceIds)).Distinct().ToArray();
            result.Add(new MetadataAssertion("region", null, null, Json(new
            {
                referenceFrame = "oriented-image", x = rect.X, y = rect.Y, width = rect.W, height = rect.H,
                name = MemberText(region, "Name"), type = MemberText(region, "Type", "RegionType")
            }), ids));
        }
    }

    internal static (double X, double Y, double W, double H) Orient(double x, double y, double w, double h, int orientation) =>
        orientation switch
        {
            2 => (1 - x - w, y, w, h), 3 => (1 - x - w, 1 - y - h, w, h), 4 => (x, 1 - y - h, w, h),
            5 => (y, x, h, w), 6 => (1 - y - h, x, h, w), 7 => (1 - y - h, 1 - x - w, h, w),
            8 => (y, 1 - x - w, h, w), _ => (x, y, w, h)
        };

    private static MetadataEvidence? Find(IEnumerable<MetadataEvidence> tags, MetadataEvidence anchor, string tag) =>
        tags.FirstOrDefault(item => item.Tag.Tag == tag && item.Tag.Group == anchor.Tag.Group &&
            item.Repetition == anchor.Repetition);

    private static void Add(List<MetadataAssertion> assertions, string field, string? qualifier, JsonElement value,
        params MetadataEvidence[] sources) =>
        assertions.Add(new MetadataAssertion(field, qualifier,
            field is "title" or "description" or "caption" or "headline" or "rights" &&
            sources[0].Tag.Language is { } language && MetadataValidation.IsLanguage(language) ? language.ToLowerInvariant() : null,
            value, sources.Select(item => item.Id).Distinct().ToArray()));

    private static JsonElement? Effective(IEnumerable<MetadataAssertion> assertions, string field, string? qualifier = null)
    {
        var values = assertions.Where(item => item.Field == field && item.Qualifier == qualifier)
            .Select(item => item.Value).DistinctBy(value => value.GetRawText()).Take(2).ToArray();
        return values.Length == 1 ? values[0] : null;
    }

    private static int? EffectiveInt(IEnumerable<MetadataAssertion> assertions, string field) =>
        Effective(assertions, field) is { } value && value.TryGetInt32(out var number) ? number : null;

    internal static IEnumerable<JsonElement> Values(JsonElement value) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToArray() : [value];
    internal static JsonElement? Property(JsonElement value, string member) => value.ValueKind == JsonValueKind.Object
        ? value.EnumerateObject().Where(item => string.Equals(item.Name, member, StringComparison.OrdinalIgnoreCase))
            .Select(item => (JsonElement?)item.Value).FirstOrDefault() : null;
    private static double? MemberNumber(JsonElement value, params string[] names) =>
        names.Select(name => Property(value, name) is { } member ? Number(member) : null).FirstOrDefault(number => number is not null);
    private static string? MemberText(JsonElement value, params string[] names) =>
        names.Select(name => Property(value, name) is { } member ? Text(member) : null).FirstOrDefault(item => item is not null);
    internal static string? Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        _ => null
    };
    internal static double? Number(JsonElement value) =>
        double.TryParse(Text(value), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) &&
        double.IsFinite(number) ? number : null;
    private static JsonElement Json<T>(T value) => JsonSerializer.SerializeToElement(value);

    [GeneratedRegex(@"^(?<y>[0-9]{4})(?:[:-](?<m>[0-9]{2})(?:[:-](?<d>[0-9]{2})(?:[T ](?<h>[0-9]{2}:[0-9]{2})(?::(?<s>[0-9]{2})(?<f>\.[0-9]{1,12})?)?(?<z>Z|[+-][0-9]{2}:[0-9]{2})?)?)?)?$")]
    private static partial Regex DatePattern();

    [GeneratedRegex(@"^(?:Z|[+-](?:(?:0[0-9]|1[0-3]):[0-5][0-9]|14:00))$")]
    private static partial Regex OffsetPattern();
}
