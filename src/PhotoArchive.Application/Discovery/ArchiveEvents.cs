using System.Globalization;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Application.Discovery;

public sealed record ArchiveEvent(Guid Id, string Name, string Type, Guid? Parent = null, bool Confirmed = false,
    bool Archived = false, long Version = 0, string? Evidence = null)
{
    public override string ToString() => Name + (Confirmed ? "" : " (suggested)") + (Archived ? " (archived)" : "");
}
public enum EventDecision { Suggested, Confirmed, Rejected }
public sealed record EventPhoto(PhotoHit Photo, EventDecision Decision, long Version, string Evidence, bool Current, long CompetingProposals = 0);
public sealed record EventChoice(Guid Photograph, long Revision, long ExpectedVersion);
public sealed record EventObservation(PhotoHit Photo, string? Date, long MetadataRun, double? Latitude, double? Longitude,
    IReadOnlyList<Guid> People, string? DescriptiveType, string? Camera = null);
public sealed record EventProposal(string Type, string Evidence, IReadOnlyList<EventObservation> Members);

public interface IEventWorker { Task ProcessAsync(ScanLease lease, CancellationToken cancellation); }

public static class EventDiscovery
{
    public static IReadOnlyList<EventProposal> Suggest(IReadOnlyList<EventObservation> rows, CancellationToken token)
    {
        if (rows.Count > 100_000) throw new InventoryPolicyException("Select a smaller discovery scope (100,000 photographs maximum).");
        var groups = new List<EventProposal>();
        var typed = rows.Select(row => (Row: row, Time: Parse(row.Date))).Where(x => x.Time is not null)
            .OrderBy(x => x.Row.Photo.SourceId).ThenBy(x => x.Time!.Value.Clock).ThenBy(x => x.Row.Photo.Row).ToArray();
        List<EventObservation> current = []; (DateTime Clock, string Basis)? first = null, last = null;
        void Finish()
        {
            if (current.Count >= 2)
            {
                var types = current.Select(x => x.DescriptiveType).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                groups.Add(new(types.Length == 1 ? types[0]! : "Photographic occasion", "Observed capture times within a six-hour window; each adjacent pair shares folder, nearby observed GPS or a confirmed person. Review contextual boundaries.", current.ToArray()));
            }
            current.Clear(); first = last = null;
        }
        foreach (var entry in typed)
        {
            token.ThrowIfCancellationRequested(); var row = entry.Row; var time = entry.Time!.Value;
            if (current.Count > 0)
            {
                var prior = current[^1]; var anchor = current[0];
                var gap = time.Clock - last!.Value.Clock; var span = time.Clock - first!.Value.Clock;
                var sameFolder = SameFolder(prior.Photo, row.Photo);
                var nearby = Near(prior, row); var people = prior.People.Intersect(row.People).Any();
                var conflictingLocation = Far(anchor, row) || Far(prior, row);
                if (current.Count >= 200 || prior.Photo.SourceId != row.Photo.SourceId || time.Basis != last.Value.Basis ||
                    (time.Basis != "UTC" && (!sameFolder || string.IsNullOrEmpty(row.Camera) || row.Camera != anchor.Camera)) ||
                    gap < TimeSpan.Zero || gap > TimeSpan.FromMinutes(90) || span > TimeSpan.FromHours(6) || conflictingLocation ||
                    !(sameFolder || nearby || people) || !(SameFolder(anchor.Photo, row.Photo) || Near(anchor, row) || anchor.People.Intersect(row.People).Any())) Finish();
            }
            first ??= time; last = time; current.Add(row);
        }
        Finish(); return groups;
    }

    private static bool SameFolder(PhotoHit a, PhotoHit b) => a.SourceId == b.SourceId &&
        string.Equals(Path.GetDirectoryName(a.Path), Path.GetDirectoryName(b.Path), StringComparison.OrdinalIgnoreCase);
    private static bool Near(EventObservation a, EventObservation b) => Distance(a, b) is <= 2000;
    private static bool Far(EventObservation a, EventObservation b) => Distance(a, b) is > 5000;
    private static double? Distance(EventObservation a, EventObservation b) =>
        a.Latitude is { } lat && a.Longitude is { } lon && b.Latitude is { } blat && b.Longitude is { } blon
            ? GeographicMath.DistanceMetres(lat, lon, blat, blon) : null;

    private static (DateTime Clock, string Basis)? Parse(string? text)
    {
        if (text is null || text.Length < 19) return null; // Civil dates alone cannot establish temporal proximity.
        if (text.EndsWith('Z') || text.Length >= 25 && text[^6] is '+' or '-')
            return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var absolute) ? (absolute.UtcDateTime, "UTC") : null;
        return DateTime.TryParseExact(text, ["yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", "yyyy-MM-dd HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)
            ? (local, "unoffset civil time") : null;
    }
}
