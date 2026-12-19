using System.Text.Json;
using PhotoArchive.Application.Places;

namespace PhotoArchive.Application.Geography;

public enum SavedPlaceResolution { None, Agreed, Ambiguous, Conflicting, HistoricalConflict, ValidityUnknown }
public sealed record LocationPlaceEvidence(TemporalPlace Place, IReadOnlyList<Guid> ConfirmedReferences,
    bool SharedByAll, PlaceTemporalState TargetValidity);
public sealed record LocationPlaceResolution(SavedPlaceResolution State, TemporalPlace? Agreed,
    IReadOnlyList<LocationPlaceEvidence> Evidence, string Reason);

public static class LocationPlaceResolver
{
    public static LocationPlaceResolution Resolve(TemporalCapture capture, IReadOnlyList<TemporalLocationInput> references)
    {
        var captures = JsonSerializer.Deserialize<JsonElement[]>(capture.CaptureEvidence) ?? [];
        var places = references.SelectMany(r => r.ConfirmedPlaces).GroupBy(p => (p.Id, p.DefinitionRevision)).OrderBy(g => g.Key.Id).ThenBy(g => g.Key.DefinitionRevision)
            .Select(g =>
            {
                var place = g.First();
                var definition = place.Definition ?? new PlaceDefinition(0, 0, Start: place.Start, End: place.End);
                var validity = PlaceMatcher.Temporal(definition, captures, capture.Reason == "MissingOrConflictingCaptureTime" && captures.Length > 0,
                    capture.Reason != "CurrentCaptureMetadataRequired").State;
                var supporters = references.Where(r => r.ConfirmedPlaces.Any(p => p.Id == place.Id && p.DefinitionRevision == place.DefinitionRevision)).Select(r => r.Occurrence).Order().ToArray();
                return new LocationPlaceEvidence(place, supporters, supporters.Length == references.Count, validity);
            }).ToArray();
        LocationPlaceResolution Result(SavedPlaceResolution state, string reason, TemporalPlace? agreed = null) => new(state, agreed, places, reason);
        if (places.Length == 0) return Result(SavedPlaceResolution.None, "No qualified confirmed saved-place evidence.");
        if (places.GroupBy(p => p.Place.Id).Any(g => g.Count() > 1)) return Result(SavedPlaceResolution.Conflicting, "Reference place definition revisions disagree; refresh evidence.");
        var eligible = places.Where(p => p.TargetValidity is PlaceTemporalState.Within or PlaceTemporalState.Unrestricted).ToArray();
        if (eligible.Length == 0)
            return places.Any(p => p.TargetValidity is PlaceTemporalState.Unknown) && !places.Any(p => p.TargetValidity is PlaceTemporalState.Conflicting) ? Result(SavedPlaceResolution.ValidityUnknown, "Target date cannot establish historical saved-place membership.")
                : Result(SavedPlaceResolution.HistoricalConflict, "Target date contradicts the reference places' validity.");
        var common = eligible.Where(p => p.SharedByAll).ToArray();
        if (common.Length == 1) return Result(SavedPlaceResolution.Agreed, "All supporting photographs have the same qualified confirmed place.", common[0].Place);
        if (common.Length > 1) return Result(SavedPlaceResolution.Ambiguous, "Multiple shared saved places are plausible; no membership was selected.");
        foreach (var a in eligible) foreach (var b in eligible)
            if (a.Place.Id != b.Place.Id && a.Place.Definition is { } first && b.Place.Definition is { } second &&
                GeographicMath.DistanceMetres(first.Latitude, first.Longitude, second.Latitude, second.Longitude) > first.RadiusMetres + second.RadiusMetres)
                return Result(SavedPlaceResolution.Conflicting, "Confirmed reference memberships name disjoint saved places.");
        return Result(SavedPlaceResolution.Ambiguous, "Reference memberships differ or overlap; retain all plausible saved places for review.");
    }
}
