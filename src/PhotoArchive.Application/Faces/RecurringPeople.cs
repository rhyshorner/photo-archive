using System.Text.Json;
using System.Text.Json.Serialization;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Semantics;

namespace PhotoArchive.Application.Faces;

public sealed record PeopleScope(Guid? Source, string Folder = "", bool Recursive = false)
{
    [JsonIgnore] public string Key => JsonSerializer.Serialize(this);
    public bool Contains(Guid source, string path) => (Source is null || Source == source) &&
        (Source is null || (Recursive ? path.StartsWith(Folder.Length == 0 ? "" : Folder + "/", StringComparison.OrdinalIgnoreCase) :
            string.Equals(Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "", Folder, StringComparison.OrdinalIgnoreCase)));
    [JsonIgnore] public string Label => Source is null ? "Entire catalogue (cached eligible faces)" :
        $"Source {Source} / {(Folder.Length == 0 ? "(root)" : Folder)} · {(Recursive ? "including subfolders" : "direct photographs")}";
}

// Experimental clustering settings, independently versioned from similarity retrieval.
public sealed record PeopleProfile(double Representative = .65, double Minimum = .60, double Separation = .08)
{
    public const string Algorithm = "bounded-complete-link-lsh-v1";
    public const int MaximumFaces = 200_000, MaximumGroup = 64, CandidateLimit = 256, GroupLimit = 8;
    [JsonIgnore] public string Key => Algorithm + JsonSerializer.Serialize(this);
    public void Validate()
    {
        if (!double.IsFinite(Representative) || !double.IsFinite(Minimum) || !double.IsFinite(Separation) ||
            Representative is < .6 or > 1 || Minimum < .5 || Minimum > Representative || Separation is < .01 or > .3)
            throw new ArgumentException("Invalid experimental clustering settings.");
    }
}

public enum PeopleMembership { Candidate, Strong, Ambiguous, Unassigned }
public sealed record PeopleFace(long Face, long VectorId, Guid Photograph, FacialProfile Profile,
    [property: JsonIgnore] float[] Vector);
public sealed record PeopleMember(long Face, long VectorId, Guid Photograph, string? Group, PeopleMembership Strength,
    double? RepresentativeScore, double? MinimumScore, int SupportingComparisons, string Reason,
    string? Competitor = null, double? CompetingScore = null, string? ProposedGroup = null);
public sealed record PeopleGroup(string Id, long Anchor, long Representative, int Faces, int Photographs);
public sealed record PeopleResult(IReadOnlyList<PeopleGroup> Groups, IReadOnlyList<PeopleMember> Members, long Comparisons, bool Incremental);
public sealed record PeopleRun(long Id, long Job, PeopleScope Scope, string Profile, string Fingerprint,
    DateTimeOffset CreatedAt, bool Current, long Comparisons, bool Incremental)
{
    public override string ToString() => $"{CreatedAt.LocalDateTime:g} · {(Current ? "Published" : "Superseded")}";
}
public sealed record PeopleSnapshot(PeopleScope Scope, PeopleProfile Profile, bool Rebuild, string Fingerprint,
    IReadOnlyList<PeopleFace> Faces, PeopleRun? Previous, PeopleResult? PriorResult);
public sealed record PeopleBrowseMember(PeopleMember Evidence, string Name, string Path, string Source);

public interface IPeopleWorker { Task ProcessAsync(ScanLease lease, CancellationToken cancellation); }

/// <summary>Bounded candidate retrieval plus complete-link admission; existing groups never merge.</summary>
public static class RecurringPeople
{
    private sealed class Group(string id, PeopleFace anchor)
    {
        public string Id { get; } = id;
        public PeopleFace Anchor { get; } = anchor;
        public List<PeopleFace> Faces { get; } = [anchor];
    }

    public static PeopleResult Discover(IReadOnlyList<PeopleFace> input, PeopleProfile profile,
        Func<long, string> identifier, PeopleResult? previous = null, CancellationToken cancellation = default,
        Action<int>? progress = null)
    {
        profile.Validate();
        if (input.Count > PeopleProfile.MaximumFaces) throw new InventoryPolicyException("People discovery supports at most 200,000 eligible faces per scope. Select a smaller scope.");
        var faces = input.OrderBy(f => f.Face).ToArray();
        if (faces.Select(f => f.Face).Distinct().Count() != faces.Length) throw new ArgumentException("Duplicate face references.");
        foreach (var f in faces) { cancellation.ThrowIfCancellationRequested(); f.Profile.Validate(); FacialSimilarity.ValidateVector(f.Vector, f.Profile.Dimensions); }
        var byId = faces.ToDictionary(f => f.Face);
        var groups = new List<Group>(); var membership = new Dictionary<long, Group>(); var outcomes = new Dictionary<long, PeopleMember>();
        long comparisons = 0;
        double Score(PeopleFace a, PeopleFace b) { cancellation.ThrowIfCancellationRequested(); comparisons++; return SemanticVectors.Cosine(a.Vector, b.Vector); }
        // Seed only when every previous reference survives unchanged. Removals/profile changes require rebuild.
        var incremental = previous is not null && previous.Members.All(m => byId.TryGetValue(m.Face, out var f) && f.VectorId == m.VectorId);
        var priorMembers = previous?.Members.Where(m => m.Group is not null).ToLookup(m => m.Group);
        if (incremental)
        {
            foreach (var old in previous!.Groups.OrderBy(g => g.Anchor))
            {
                var g = new Group(old.Id, byId[old.Anchor]); groups.Add(g);
                g.Faces.Clear();
                foreach (var m in priorMembers![old.Id].OrderBy(m => m.Face))
                { g.Faces.Add(byId[m.Face]); membership[m.Face] = g; }
            }
        }
        var index = new Candidates(faces, cancellation);
        foreach (var f in faces)
        {
            cancellation.ThrowIfCancellationRequested();
            if (membership.ContainsKey(f.Face)) continue;
            var candidates = index.Find(f, cancellation).Where(id => membership.ContainsKey(id))
                .Select(id => membership[id]).Distinct().Where(g => g.Anchor.Profile == f.Profile)
                .Select(g => (Group: g, Score: Score(f, g.Anchor)))
                .OrderByDescending(x => x.Score).ThenBy(x => x.Group.Anchor.Face).Take(PeopleProfile.GroupLimit + 1).ToArray();
            var near = candidates.Where(x => x.Score >= profile.Representative - profile.Separation).ToArray();
            var best = near.FirstOrDefault();
            if (near.Length == 0)
            {
                var g = new Group(identifier(f.Face), f); groups.Add(g); membership[f.Face] = g;
            }
            else
            {
                var g = best.Group; var competitor = near.Skip(1).FirstOrDefault();
                var ambiguous = competitor.Group is not null && best.Score - competitor.Score < profile.Separation;
                var reason = ambiguous ? "Competing groups lack separation" : best.Score < profile.Representative ? "Insufficient representative similarity" :
                    g.Faces.Any(m => m.Photograph == f.Photograph) ? "Separate faces in the same photograph; mirrors/collages require future human review" :
                    g.Faces.Count >= PeopleProfile.MaximumGroup ? "Conservative group size bound reached" : "";
                double? minimum = null;
                if (reason.Length == 0)
                {
                    minimum = g.Faces.Min(m => Score(f, m));
                    if (minimum < profile.Minimum) reason = "Member compatibility failed; similarity chaining blocked";
                }
                if (reason.Length == 0) { g.Faces.Add(f); membership[f.Face] = g; }
                else outcomes[f.Face] = new(f.Face, f.VectorId, f.Photograph, null,
                    ambiguous ? PeopleMembership.Ambiguous : PeopleMembership.Unassigned, best.Score, minimum, 0, reason,
                    null, null, g.Id);
                if (ambiguous) outcomes[f.Face] = outcomes[f.Face] with { Reason = "Competing groups lack separation",
                    Competitor = competitor.Group!.Id, CompetingScore = competitor.Score };
            }
            if ((outcomes.Count + membership.Count) % 128 == 0) progress?.Invoke(outcomes.Count + membership.Count);
        }
        var result = new List<PeopleGroup>();
        foreach (var g in groups)
        {
            cancellation.ThrowIfCancellationRequested();
            if (g.Faces.Count < 2)
            {
                var f = g.Faces[0]; outcomes[f.Face] = new(f.Face, f.VectorId, f.Photograph, null, PeopleMembership.Unassigned, null, null, 0, "Singleton; recurrence not established"); continue;
            }
            // Bounded medoid selection favours cohesion, then the earliest stable reference.
            var representative = g.Faces.OrderByDescending(a => g.Faces.Sum(b => Score(a, b))).ThenBy(a => a.Face).First();
            result.Add(new(g.Id, g.Anchor.Face, representative.Face, g.Faces.Count, g.Faces.Select(f => f.Photograph).Distinct().Count()));
            foreach (var f in g.Faces)
            {
                var minimum = g.Faces.Where(m => m.Face != f.Face).Min(m => Score(f, m));
                outcomes[f.Face] = new(f.Face, f.VectorId, f.Photograph, g.Id,
                    minimum >= .75 && g.Faces.Count >= 3 ? PeopleMembership.Strong : PeopleMembership.Candidate,
                    Score(f, representative), minimum, g.Faces.Count - 1, "Compatible with every member; no same-photograph admission; unconfirmed suggestion");
            }
        }
        progress?.Invoke(faces.Length);
        return new(result, outcomes.Values.OrderBy(m => m.Face).ToArray(), comparisons, incremental);
    }

    // Fixed sparse random hyperplanes: 8 tables, 10 bits, exact and Hamming-distance-one buckets.
    // Only 256 face references per query and per bucket. Approximation may omit valid matches.
    private sealed class Candidates
    {
        private readonly PeopleFace[] faces;
        private readonly Dictionary<(string Profile, int Table, int Bits), List<long>> buckets = [];
        private readonly Dictionary<FacialProfile, string> profiles = [];
        public Candidates(PeopleFace[] rows, CancellationToken token)
        {
            faces = rows;
            if (rows.Length <= 512) return;
            foreach (var f in rows) for (var table = 0; table < 8; table++)
            {
                token.ThrowIfCancellationRequested(); if (!profiles.TryGetValue(f.Profile, out var profileKey)) profiles[f.Profile] = profileKey = f.Profile.Key;
                var key = (profileKey, table, Signature(f.Vector, table));
                if (!buckets.TryGetValue(key, out var list)) buckets[key] = list = [];
                if (list.Count < PeopleProfile.CandidateLimit) list.Add(f.Face);
            }
        }
        public IEnumerable<long> Find(PeopleFace f, CancellationToken token)
        {
            if (faces.Length <= 512) return faces.Where(x => x.Face != f.Face && x.Profile == f.Profile).Select(x => x.Face);
            var found = new HashSet<long>(); var key = profiles[f.Profile];
            // Round robin tables/probes avoids one saturated bucket consuming the entire query.
            for (var probe = -1; probe < 10; probe++) for (var table = 0; table < 8; table++)
            {
                token.ThrowIfCancellationRequested(); var signature = Signature(f.Vector, table) ^ (probe < 0 ? 0 : 1 << probe);
                if (!buckets.TryGetValue((key, table, signature), out var list)) continue;
                foreach (var id in list) if (id != f.Face) { found.Add(id); if (found.Count == PeopleProfile.CandidateLimit) return found.Order().ToArray(); }
            }
            return found.Order().ToArray();
        }
        private static int Signature(float[] vector, int table)
        {
            var signature = 0; uint state = (uint)(1729 + table * 104729);
            for (var bit = 0; bit < 10; bit++)
            {
                double sum = 0;
                for (var n = 0; n < 8; n++) { state = unchecked(state * 1664525 + 1013904223); sum += vector[(int)((state >> 1) % (uint)vector.Length)] * ((state >> 30 & 1) == 0 ? -1 : 1); }
                if (sum >= 0) signature |= 1 << bit;
            }
            return signature;
        }
    }
}
