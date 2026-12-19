using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PhotoArchive.Application.Places;
using PhotoArchive.Application.Semantics;

namespace PhotoArchive.Application.Geography;

public sealed record LocationEmbedding(string Space, float[] Vector, string Provenance);
public sealed record CachedLocationContext(string? VisualProtocol, string? ExactDigest, ulong? Perceptual,
    IReadOnlyList<LocationEmbedding> Embeddings, string? Ocr, string? Description, string Provenance);
public sealed record LocationCorrespondence(bool ExactPixels, int? PerceptualDistance, double? SemanticCosine,
    string? EmbeddingSpace, IReadOnlyList<string> TextAnchors, string TargetCache, string ReferenceCache,
    string? TargetOcr, string? TargetDescription, string? ReferenceOcr, string? ReferenceDescription);

public static class ContextualLocationInference
{
    public const int MaximumPerceptualDistance = 4;
    public const double MinimumCosine = .98;

    // Fixed locality-sensitive buckets are candidate hints only. Full compatible vectors are checked afterwards.
    public static IReadOnlyList<string> CandidateKeys(CachedLocationContext? context)
    {
        if (context is null) return [];
        var keys = new List<string>();
        if (context.ExactDigest is not null && context.VisualProtocol is not null) keys.Add("exact:" + context.VisualProtocol + ":" + context.ExactDigest);
        if (context.Perceptual is ulong perceptual && context.VisualProtocol is not null)
            for (var band = 0; band < 5; band++) keys.Add($"perceptual:{context.VisualProtocol}:{band}:{(perceptual >> (band * 13)) & (band == 4 ? 4095UL : 8191UL)}");
        foreach (var embedding in context.Embeddings.Take(2))
        {
            var space = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(embedding.Space)));
            for (var band = 0; band < 4; band++)
            {
                var bits = 0;
                for (var bit = 0; bit < 8; bit++)
                {
                    double projection = 0;
                    for (var dimension = 0; dimension < embedding.Vector.Length; dimension++)
                    {
                        var seed = unchecked((uint)((dimension + 1) * 73856093) ^ (uint)((band * 8 + bit + 1) * 19349663));
                        seed ^= seed >> 16; seed *= 0x7feb352d; seed ^= seed >> 15;
                        projection += (seed & 1) == 0 ? embedding.Vector[dimension] : -embedding.Vector[dimension];
                    }
                    if (projection >= 0) bits |= 1 << bit;
                }
                keys.Add($"semantic:{space}:{band}:{bits}");
            }
        }
        return keys;
    }

    private static string Normalise(string value) => " " + string.Join(' ', value.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        .SelectMany(word => new string(word.Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries))) + " ";
    private static bool Mentions(string? text, string name)
    {
        var phrase = Normalise(name);
        return phrase.Length >= 10 && phrase.Trim().Split(' ').Length >= 2 && text is not null && Normalise(text).Contains(phrase, StringComparison.Ordinal);
    }
    private static string[] Labels(TemporalLocationInput input) => input.ConfirmedPlaces.Select(p => p.Name)
        .Concat(input.Enrichment is { Current: true } e ? new[] { e.Result?.Locality }.OfType<string>() : [])
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    public static LocationCorrespondence Compare(TemporalLocationInput target, TemporalLocationInput reference)
    {
        var a = target.Context; var b = reference.Context;
        var protocol = a?.VisualProtocol is not null && a.VisualProtocol == b?.VisualProtocol;
        var exact = protocol && a!.ExactDigest is not null && a.ExactDigest == b!.ExactDigest;
        int? distance = protocol && a!.Perceptual is ulong x && b!.Perceptual is ulong y ? BitOperations.PopCount(x ^ y) : null;
        double? cosine = null; string? space = null;
        foreach (var first in a?.Embeddings ?? []) foreach (var second in b?.Embeddings ?? [])
        {
            if (first.Space != second.Space || first.Vector.Length != second.Vector.Length) continue;
            var score = SemanticVectors.Cosine(first.Vector, second.Vector);
            if (cosine is null || score > cosine) { cosine = score; space = first.Space; }
        }
        var anchors = Labels(reference).Where(label => Mentions(a?.Ocr, label) || Mentions(a?.Description, label)).ToArray();
        return new(exact, distance, cosine, space, anchors, a?.Provenance ?? "No cached visual/context evidence", b?.Provenance ?? "No cached visual/context evidence",
            a?.Ocr, a?.Description, b?.Ocr, b?.Description);
    }

    public static TemporalLocationResult Infer(TemporalLocationInput target, IReadOnlyList<TemporalLocationInput> candidates, TemporalLocationPolicy policy)
    {
        var temporal = TemporalLocationInference.Infer(target, candidates, policy);
        if (temporal.Outcome == TemporalLocationOutcome.Ineligible) return temporal;
        var observed = candidates.Where(r => r.Occurrence != target.Occurrence && TemporalLocationInference.ObservedReferenceEligible(r, policy)).DistinctBy(r => r.Occurrence).ToArray();
        var compared = observed.Select(r => (Input: r, Match: Compare(target, r))).ToArray();
        var visual = compared.Where(r => r.Match.ExactPixels || r.Match.SemanticCosine >= MinimumCosine &&
            (r.Match.PerceptualDistance <= MaximumPerceptualDistance || r.Match.TextAnchors.Count > 0)).ToArray();
        var selected = observed.Where(r => temporal.References.Any(t => t.Occurrence == r.Occurrence) || visual.Any(v => v.Input.Occurrence == r.Occurrence)).OrderBy(r => r.Occurrence).ToArray();
        if (selected.Length == 0) return temporal with { Reasons = [.. temporal.Reasons, "VisualSimilarityOrUntrustedTextAloneInsufficient", "MissingOrIncompatibleCacheIsNotGenerated"] };
        var references = selected.OrderBy(r => r.Row).Select(r =>
        {
            var match = compared.Single(c => c.Input.Occurrence == r.Occurrence).Match;
            double? seconds = target.Capture.UtcTicks.HasValue && r.Capture.UtcTicks.HasValue && target.Capture.Clock == r.Capture.Clock && target.Capture.Clock is not null
                ? (r.Capture.UtcTicks.Value - target.Capture.UtcTicks.Value) / (double)TimeSpan.TicksPerSecond : null;
            return new TemporalLocationReference(r.Occurrence, r.Revision, r.MetadataRun, r.Name, r.Path, seconds, r.Observed!.Latitude!.Value, r.Observed.Longitude!.Value,
                r.Observed.AccuracyMetres ?? PlaceMatcher.DefaultAccuracyMetres, r.Capture.CaptureEvidence, r.Snapshot, r.ConfirmedPlaces, r.Enrichment, r.Source, match, r.PlaceLimitExceeded);
        }).ToArray();
        double separation = 0;
        foreach (var a in references) foreach (var b in references)
            separation = Math.Max(separation, GeographicMath.DistanceMetres(a.ObservedLatitude, a.ObservedLongitude, b.ObservedLatitude, b.ObservedLongitude) + a.AccuracyMetres + b.AccuracyMetres);
        TemporalLocationResult No(TemporalLocationOutcome outcome, string reason) => new(outcome, LocationEvidenceStrength.None, null, null, references, separation, [reason, "UntrustedTextAndVisualSimilarityAreNotGeographicFacts"]);
        if (references.Length > policy.MaximumReferences) return No(TemporalLocationOutcome.Insufficient, "CombinedReferenceLimitExceededNarrowScope");
        if (selected.Any(r => r.PlaceLimitExceeded) || selected.SelectMany(r => r.ConfirmedPlaces).Select(p => p.Id).Distinct().Count() > 32)
            return No(TemporalLocationOutcome.Insufficient, "Saved-place evidence limit exceeded; narrow the scope or review memberships.");
        if (temporal.Outcome == TemporalLocationOutcome.Conflicting || references.Length > 1 && separation > policy.AgreementMetres)
            return No(TemporalLocationOutcome.Conflicting, "VisualOrTemporalObservedReferencesDisagree");
        var knownLabels = selected.SelectMany(Labels).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var ocrLabels = knownLabels.Where(l => Mentions(target.Context?.Ocr, l)).ToArray();
        var descriptionLabels = knownLabels.Where(l => Mentions(target.Context?.Description, l)).ToArray();
        if (ocrLabels.Length > 0 && descriptionLabels.Length > 0 && !ocrLabels.Intersect(descriptionLabels, StringComparer.OrdinalIgnoreCase).Any())
            return No(TemporalLocationOutcome.Conflicting, "OcrAndDescriptionNameDifferentReferencePlaces");
        var visualSupported = visual.Any(v => v.Match.ExactPixels || v.Match.TextAnchors.Count > 0);
        if (temporal.Outcome != TemporalLocationOutcome.Suggested && !visualSupported)
            return No(TemporalLocationOutcome.Insufficient, "CorrelatedVisualSignalsNeedPlaceTextOrReliableTemporalSupport");
        var resolution = LocationPlaceResolver.Resolve(target.Capture, selected);
        if (resolution.State is SavedPlaceResolution.Conflicting or SavedPlaceResolution.HistoricalConflict)
            return No(TemporalLocationOutcome.Conflicting, resolution.Reason) with { PlaceResolution = resolution.State, SavedPlaces = resolution.Evidence };
        var place = resolution.Agreed;
        var labels = selected.Select(r => r.Enrichment is { Current: true } e ? e.Result?.Locality : null).ToArray();
        var location = resolution.State == SavedPlaceResolution.Ambiguous ? "Multiple plausible saved places: " + string.Join("; ", resolution.Evidence.Where(e => e.TargetValidity is PlaceTemporalState.Within or PlaceTemporalState.Unrestricted).Select(e => e.Place.Name)) : place is not null ? "Reference place (confirmed for supporting photographs): " + place.Name : labels.All(l => l is not null) && labels.Distinct().Count() == 1
            ? "Reference geographic area: " + labels[0] : "Observed location group near reference photograph: " + references[0].Name;
        var distinctPixels = selected.Select(r => r.Context?.ExactDigest is string digest ? r.Context.VisualProtocol + ":" + digest : null).OfType<string>().Distinct(StringComparer.Ordinal).Count();
        var duplicatePixels = selected.Length > 1 && selected.All(r => r.Context?.ExactDigest is not null) && distinctPixels == 1;
        var strength = temporal.Outcome == TemporalLocationOutcome.Suggested ? temporal.Strength : LocationEvidenceStrength.Limited;
        // Untrusted place text plus correlated visual scores cannot independently verify identity.
        if (resolution.State is SavedPlaceResolution.Ambiguous or SavedPlaceResolution.ValidityUnknown) strength = LocationEvidenceStrength.Limited;
        if (duplicatePixels) strength = LocationEvidenceStrength.Limited;
        return new(TemporalLocationOutcome.Suggested, strength, location, place, references, references.Length > 1 ? separation : null,
            [.. temporal.Outcome == TemporalLocationOutcome.Suggested ? temporal.Reasons : [], "CachedVisualAndContextEvidence", "PerceptualAndSemanticAreOneCorrelatedVisualFamily", "OcrAndDescriptionsAreOneUntrustedTextFamily",
                "FolderContextIsWeakOnly", "ObservedReferencesOnlyNoTargetCoordinateAssigned", "VisualSimilarityDoesNotVerifyGeographicIdentity", "TextAnchorsAreNameMentionsNotVerifiedLandmarks", "Untrusted text cannot upgrade visual-only evidence above Limited.", resolution.Reason, .. duplicatePixels ? new[] { "DuplicatePixelsNotIndependentReferences" } : []], resolution.State, resolution.Evidence);
    }
}
