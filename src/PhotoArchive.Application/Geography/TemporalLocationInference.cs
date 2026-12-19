using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.Places;

namespace PhotoArchive.Application.Geography;

public enum TemporalLocationOutcome { Suggested, Insufficient, Conflicting, Ineligible }
public enum LocationEvidenceStrength { None, Limited, Supported, Corroborated }
public sealed record TemporalLocationPolicy(int WindowSeconds = 600, double AgreementMetres = 250,
    double MaximumReferenceAccuracyMetres = 50, int MaximumReferences = 32)
{
    public const string Algorithm = "contextual-observed-location-v3";
    [System.Text.Json.Serialization.JsonIgnore]
    public string Key => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Algorithm + JsonSerializer.Serialize(this))));
    public void Validate()
    {
        if (WindowSeconds is < 1 or > 3600 || !double.IsFinite(AgreementMetres) || AgreementMetres is < 1 or > 5000 ||
            !double.IsFinite(MaximumReferenceAccuracyMetres) || MaximumReferenceAccuracyMetres is < 1 or > 1000 || MaximumReferences is < 2 or > 64)
            throw new ArgumentException("Use a 1–3600 second window, 1–5000 metre agreement, 1–1000 metre reference accuracy and 2–64 references.");
    }
}
public sealed record TemporalCapture(long? UtcTicks, string? Clock, string Reason, string CaptureEvidence);
public sealed record TemporalPlace(Guid Id, string Name, long DefinitionRevision, DateOnly? Start = null, DateOnly? End = null, PlaceDefinition? Definition = null);
public sealed record TemporalLocationInput(long Row, Guid Occurrence, long Revision, long? MetadataRun,
    string Name, string Path, TemporalCapture Capture, GeographicProjection? Observed, bool Current,
    IReadOnlyList<TemporalPlace> ConfirmedPlaces, GeographicEnrichmentRecord? Enrichment, string Snapshot, Guid Source = default, CachedLocationContext? Context = null, bool PlaceLimitExceeded = false);
public sealed record TemporalLocationReference(Guid Occurrence, long Revision, long? MetadataRun, string Name,
    string Path, double? SecondsFromTarget, double ObservedLatitude, double ObservedLongitude, double AccuracyMetres,
    string CaptureEvidence, string Snapshot, IReadOnlyList<TemporalPlace> ConfirmedPlaces, GeographicEnrichmentRecord? Enrichment, Guid Source = default, LocationCorrespondence? Correspondence = null, bool PlaceLimitExceeded = false);
public sealed record TemporalLocationResult(TemporalLocationOutcome Outcome, LocationEvidenceStrength Strength,
    string? ProposedLocation, TemporalPlace? Place, IReadOnlyList<TemporalLocationReference> References,
    double? MaximumSeparationMetres, IReadOnlyList<string> Reasons, SavedPlaceResolution PlaceResolution = SavedPlaceResolution.None, IReadOnlyList<LocationPlaceEvidence>? SavedPlaces = null);
public sealed record TemporalLocationRecord(Guid Occurrence, long Revision, long? MetadataRun, string EvidenceKey,
    bool Current, TemporalLocationPolicy Policy, TemporalCapture Capture, TemporalLocationResult Result,
    DateTimeOffset ProcessedAt, PlaceDecision Decision, bool DecisionCurrent, string Algorithm = TemporalLocationPolicy.Algorithm);
public interface ITemporalLocationWorker { Task ProcessAsync(ScanLease lease, CancellationToken cancellation); }

public static class TemporalLocationInference
{
    public static TemporalCapture Capture(MetadataRecord? metadata)
    {
        var dates = metadata?.Assertions.Where(a => a.Field == "date" && a.Qualifier == "capture").Select(a => a.Value).ToArray() ?? [];
        var evidence = JsonSerializer.Serialize(dates);
        TemporalCapture Unusable(string reason) => new(null, null, reason, evidence);
        if (metadata is null || metadata.Status is not (MetadataStatus.Complete or MetadataStatus.Partial)) return Unusable("CurrentCaptureMetadataRequired");
        if (dates.Length != 1 || metadata.Conflicts.Any(c => c.Contains("date", StringComparison.OrdinalIgnoreCase))) return Unusable("MissingOrConflictingCaptureTime");
        var date = dates[0];
        if (date.ValueKind != JsonValueKind.Object || !date.TryGetProperty("local", out var local) || local.ValueKind != JsonValueKind.String ||
            !date.TryGetProperty("offset", out var zone) || zone.ValueKind != JsonValueKind.String) return Unusable("ExplicitCaptureTimezoneRequired");
        var text = local.GetString()!; var offset = zone.GetString()!;
        var precision = date.TryGetProperty("precision", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
        if (precision is not ("second" or "fraction") || !DateTime.TryParseExact(text, ["yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF"], CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
            !(offset == "Z" || offset.Length == 6 && offset[0] is '+' or '-' && offset[3] == ':') ||
            !DateTimeOffset.TryParse(text + offset, CultureInfo.InvariantCulture, DateTimeStyles.None, out var instant)) return Unusable("ReliableSecondPrecisionCaptureRequired");
        var serials = metadata.Evidence.Where(e => e.Tag.Tag is "BodySerialNumber" or "SerialNumber" && e.Origin == "embedded" && e.Tag.Container == "exif")
            .Select(e => e.Tag.Raw.ValueKind == JsonValueKind.String ? e.Tag.Raw.GetString()?.Trim() : e.Tag.Raw.ValueKind == JsonValueKind.Number ? e.Tag.Raw.GetRawText() : null)
            .Where(s => !string.IsNullOrWhiteSpace(s) && s.Length <= 128 && !s.Equals("unknown", StringComparison.OrdinalIgnoreCase) && s.Any(c => c != '0' && c != '-' && !char.IsWhiteSpace(c)))
            .Distinct(StringComparer.Ordinal).ToArray();
        if (serials.Length != 1 || string.IsNullOrWhiteSpace(metadata.Projection.Camera) || metadata.Conflicts.Any(c => c.Contains("camera", StringComparison.OrdinalIgnoreCase))) return Unusable("SharedObservedCameraSerialRequired");
        return new(instant.UtcTicks, (metadata.Projection.Camera ?? "unknown-model") + "|" + serials[0], "ZonedSecondPrecisionSameObservedCamera", evidence);
    }
    public static bool ReferenceEligible(TemporalLocationInput input, TemporalLocationPolicy policy) => input.Capture.UtcTicks.HasValue && input.Capture.Clock is not null && ObservedReferenceEligible(input, policy);
    public static bool ObservedReferenceEligible(TemporalLocationInput input, TemporalLocationPolicy policy) => input.Current &&
        input.Observed is { Searchable: true } g && g.Latitude.HasValue && g.Longitude.HasValue && g.Conflicts.Count == 0 && g.Issues.Count == 0 && g.Observations.All(o => o.Issues.Count == 0) &&
        (g.AccuracyMetres ?? PlaceMatcher.DefaultAccuracyMetres) <= policy.MaximumReferenceAccuracyMetres;
    public static bool TargetEligible(TemporalLocationInput input) => input.Current && (input.Observed is null || input.Observed.State == GeographicState.Missing);
    public static TemporalLocationResult Infer(TemporalLocationInput target, IReadOnlyList<TemporalLocationInput> candidates, TemporalLocationPolicy policy)
    {
        policy.Validate();
        TemporalLocationResult None(TemporalLocationOutcome outcome, string reason) => new(outcome, LocationEvidenceStrength.None, null, null, [], null, [reason]);
        if (!TargetEligible(target)) return None(TemporalLocationOutcome.Ineligible, "ObservedGpsPresentConflictingInvalidOrStaleNotReplaced");
        if (!target.Capture.UtcTicks.HasValue || target.Capture.Clock is null) return None(TemporalLocationOutcome.Insufficient, target.Capture.Reason);
        var eligible = candidates.Where(c => c.Occurrence != target.Occurrence && ReferenceEligible(c, policy) && c.Capture.Clock == target.Capture.Clock &&
            Math.Abs(c.Capture.UtcTicks!.Value - target.Capture.UtcTicks.Value) <= TimeSpan.FromSeconds(policy.WindowSeconds).Ticks)
            .OrderBy(c => c.Capture.UtcTicks).ThenBy(c => c.Row).ToArray();
        if (eligible.Length == 0) return None(TemporalLocationOutcome.Insufficient, "NoScopedReliableObservedReferences");
        if (eligible.Length > policy.MaximumReferences) return None(TemporalLocationOutcome.Insufficient, "ReferenceLimitExceededNarrowScopeOrWindow");
        var references = eligible.Select(c => new TemporalLocationReference(c.Occurrence, c.Revision, c.MetadataRun, c.Name, c.Path,
            (c.Capture.UtcTicks!.Value - target.Capture.UtcTicks.Value) / (double)TimeSpan.TicksPerSecond, c.Observed!.Latitude!.Value, c.Observed.Longitude!.Value,
            c.Observed.AccuracyMetres ?? PlaceMatcher.DefaultAccuracyMetres, c.Capture.CaptureEvidence, c.Snapshot, c.ConfirmedPlaces, c.Enrichment, c.Source)).ToArray();
        double separation = 0;
        foreach (var a in references) foreach (var b in references)
            separation = Math.Max(separation, GeographicMath.DistanceMetres(a.ObservedLatitude, a.ObservedLongitude, b.ObservedLatitude, b.ObservedLongitude) + a.AccuracyMetres + b.AccuracyMetres);
        if (references.Length > 1 && separation > policy.AgreementMetres)
            return new(TemporalLocationOutcome.Conflicting, LocationEvidenceStrength.None, null, null, references, separation, ["ScopedReferencesGeographicallyDisagree"]);
        using var captureJson = JsonDocument.Parse(target.Capture.CaptureEvidence);
        var localDay = DateOnly.ParseExact(captureJson.RootElement[0].GetProperty("local").GetString()![..10], "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var commonPlaces = references[0].ConfirmedPlaces.Where(place => (!place.Start.HasValue || localDay >= place.Start) && (!place.End.HasValue || localDay <= place.End) &&
            references.All(r => r.ConfirmedPlaces.Any(p => p.Id == place.Id && p.DefinitionRevision == place.DefinitionRevision))).ToArray();
        var reasons = new List<string> { "ScopedZonedCaptureTimesSameObservedCamera", "ObservedReferenceLocationsOnlyNoTargetCoordinateAssigned", "RecordedClocksCanStillBeIncorrect" };
        if (references.Any(r => Path.GetDirectoryName(r.Path.Replace('/', Path.DirectorySeparatorChar)) != Path.GetDirectoryName(target.Path.Replace('/', Path.DirectorySeparatorChar)))) reasons.Add("ReferencesIncludeSelectedSubfolders");
        var strength = references.Length == 1 ? LocationEvidenceStrength.Limited : references.Any(r => r.SecondsFromTarget < 0) && references.Any(r => r.SecondsFromTarget > 0) ? LocationEvidenceStrength.Corroborated : LocationEvidenceStrength.Supported;
        reasons.Add(strength == LocationEvidenceStrength.Limited ? "SingleReferenceOnly" : strength == LocationEvidenceStrength.Corroborated ? "AgreeingReferencesBeforeAndAfter" : "AgreeingReferencesOnOneSideOrSameInstant");
        var place = commonPlaces.Length == 1 ? commonPlaces[0] : null;
        if (commonPlaces.Length > 1) reasons.Add("MultipleCommonConfirmedPlacesReferenceLocationRetained");
        var nearest = references.OrderBy(r => Math.Abs(r.SecondsFromTarget!.Value)).ThenBy(r => r.Occurrence).First();
        var labels = references.Select(r => r.Enrichment?.Result?.Locality ?? r.Enrichment?.Result?.AdministrativeRegion).Where(s => s is not null).Distinct(StringComparer.Ordinal).ToArray();
        var location = place is not null ? "Reference place (confirmed for supporting photographs): " + place.Name : labels.Length == 1 && references.All(r => r.Enrichment is { Current: true }) ? "Reference geographic area: " + labels[0] : "Observed location group near reference photograph: " + nearest.Name;
        return new(TemporalLocationOutcome.Suggested, strength, location, place, references, references.Length == 1 ? null : separation, reasons);
    }
}
