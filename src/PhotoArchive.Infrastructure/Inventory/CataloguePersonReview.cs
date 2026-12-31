using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue
{
    public PersonCover? ReadPersonCover(Guid person)
    {
        using var c = Open();
        using var q = Command(c, """
            SELECT photograph,face,horizontal,vertical,zoom FROM person_covers WHERE person=@person
            """, ("person", Id(person)));
        using var r = q.ExecuteReader();
        return r.Read() ? new(Guid.Parse(r.GetString(0)), r.GetInt64(1), r.GetDouble(2), r.GetDouble(3), r.GetDouble(4)) : null;
    }

    public void SavePersonCover(NamedPerson person, PersonCover? cover) => Write(t =>
    {
        RequireActivePerson(t, person.Id);
        if (cover is not null)
        {
            cover.Validate();
            using var eligible = Command(t, $"""
                SELECT 1 FROM identity_current ic JOIN identity_reviews ir ON ir.id=ic.review
                JOIN occurrences i ON i.id=ic.occurrence JOIN sources s ON s.id=i.source_id
                WHERE ir.person=@person AND ir.face=@face AND i.id=@photo AND ({ConfirmedIdentitySql})
                """, ("person", Id(person.Id)), ("face", cover.Face), ("photo", Id(cover.Photograph)));
            if (eligible.ExecuteScalar() is null) throw new InventoryPolicyException("Choose a confirmed face for this person.");
        }
        using var update = Command(t, """
            UPDATE named_people SET representative=@photo,version=version+1 WHERE id=@person AND version=@version
            """, ("person", Id(person.Id)), ("version", person.Version), ("photo", cover is null ? null : Id(cover.Photograph)));
        if (update.ExecuteNonQuery() != 1) throw new InventoryPolicyException("Person changed. Reopen the cover editor.");
        using var clear = Command(t, "DELETE FROM person_covers WHERE person=@person", ("person", Id(person.Id)));
        clear.ExecuteNonQuery();
        if (cover is not null)
        {
            using var save = Command(t, "INSERT INTO person_covers VALUES(@person,@photo,@face,@x,@y,@zoom)",
                ("person", Id(person.Id)), ("photo", Id(cover.Photograph)), ("face", cover.Face),
                ("x", cover.Horizontal), ("y", cover.Vertical), ("zoom", cover.Zoom));
            save.ExecuteNonQuery();
        }
        return true;
    });

    public DetectedFace? ConfirmedCoverDetection(Guid person, long face)
    {
        using var c = Open();
        using var q = Command(c, $"""
            SELECT fd.record_json FROM identity_current ic JOIN identity_reviews ir ON ir.id=ic.review
            JOIN occurrences i ON i.id=ic.occurrence JOIN sources s ON s.id=i.source_id
            JOIN face_detections fd ON fd.id=ir.face
            WHERE ir.person=@person AND fd.id=@face AND ({ConfirmedIdentitySql})
            """, ("person", Id(person)), ("face", face));
        return q.ExecuteScalar() is string json ? JsonSerializer.Deserialize<DetectedFace>(json) : null;
    }

    public IReadOnlyList<ReviewCandidate> ReviewCandidates(long run, string group)
    {
        using var c = Open();
        using var q = Command(c, FaceIdentityColumns + ",x.face IS NOT NULL,n.name\n" + FaceIdentityJoins + """

            JOIN people_members pm ON pm.face_id=fd.id
            LEFT JOIN identity_group_rejections x ON x.face=fd.id AND x.group_id=pm.group_id
            LEFT JOIN named_people n ON n.id=ir.person
            WHERE pm.run_id=@run AND pm.group_id=@group ORDER BY fd.id
            """, ("run", run), ("group", group));
        using var r = q.ExecuteReader();
        var list = new List<ReviewCandidate>();
        while (r.Read()) list.Add(new(ReadIdentityFace(r), r.GetBoolean(12), Text(r, 13)));
        return list;
    }

    public string ReviewHistory(long face)
    {
        using var c = Open();
        using var q = Command(c, """
            SELECT h.id,h.binding,h.created_at,h.reason,h.rejected,n.name
            FROM face_detections fd JOIN face_runs fr ON fr.id=fd.run_id JOIN jobs j ON j.id=fr.job_id
            JOIN identity_reviews h ON h.occurrence=fr.occurrence_id AND h.revision=fr.revision
                AND h.binding=j.binding AND h.detection=fd.detection_id
            LEFT JOIN named_people n ON n.id=h.person
            WHERE fd.id=@face ORDER BY h.id DESC LIMIT 100
            """, ("face", face));
        using var r = q.ExecuteReader();
        var lines = new List<string>();
        while (r.Read())
        {
            var action = r.GetBoolean(4) ? "Rejected" : Text(r, 5) ?? "Association removed";
            lines.Add($"{Time(r.GetInt64(2)):g} · {action} · {r.GetString(3)} · review {r.GetInt64(0)} · binding {r.GetInt64(1)}");
        }
        return string.Join("\n", lines);
    }

    private void ValidateGroup(SqliteTransaction t, long run, string group, IReadOnlyList<IdentityChoice> choices, bool correct)
    {
        using var query = Command(t, """
            SELECT id,job_id,scope,profile,fingerprint,created_at,current,comparisons,incremental
            FROM people_runs WHERE id=@run AND current=1
            """, ("run", run));
        PeopleRun snapshot;
        using (var r = query.ExecuteReader())
            snapshot = r.Read() ? ReadPeopleRun(r) : throw new InventoryPolicyException("This group is no longer current.");
        if (snapshot.Profile != new PeopleProfile().Key ||
            snapshot.Fingerprint != ReadPeopleInput(t, snapshot.Scope, false, default).Fingerprint)
            throw new InventoryPolicyException("Face comparisons changed. Refresh suggestions before reviewing.");
        using var member = Command(t, $"""
            SELECT 1 {FacialVectorFrom} JOIN people_members pm ON pm.face_id=fd.id AND pm.vector_id=ev.id
            WHERE pm.run_id=@run AND pm.group_id=@group AND pm.face_id=@face AND ev.status=0 AND ({FacialCurrentSql})
                AND (@correct OR NOT EXISTS(SELECT 1 FROM identity_group_rejections x WHERE x.face=fd.id AND x.group_id=@group))
            """, ("run", run), ("group", group), ("face", 0L), ("correct", correct));
        foreach (var choice in choices)
        {
            member.Parameters["@face"].Value = choice.Face;
            if (member.ExecuteScalar() is null) throw new InventoryPolicyException("Selected membership changed. Refresh the group.");
            if (!correct) continue;
            using var restore = Command(t, """
                INSERT INTO identity_reviews(occurrence,revision,binding,detection,face,person,rejected,created_at,reason)
                SELECT fr.occurrence_id,fr.revision,j.binding,fd.detection_id,fd.id,NULL,1,x.created_at,'prior group exclusion'
                FROM identity_group_rejections x JOIN face_detections fd ON fd.id=x.face
                JOIN face_runs fr ON fr.id=fd.run_id JOIN jobs j ON j.id=fr.job_id
                WHERE x.face=@face AND x.group_id=@group;
                DELETE FROM identity_group_rejections WHERE face=@face AND group_id=@group
                """,
                ("face", choice.Face), ("group", group));
            restore.ExecuteNonQuery();
        }
    }

    public void ReviewSelection(IReadOnlyList<IdentityChoice> choices, NamedPerson? person, bool reject, bool correct,
        long? run = null, string? group = null, IReadOnlyList<PotentialMatch>? matches = null) => Write(t =>
    {
        if (choices.Count is < 1 or > 100 || run.HasValue != (group is not null) || reject && person is not null)
            throw new InventoryPolicyException("Check the selected faces and decision.");
        if (run is { } id) ValidateGroup(t, id, group!, choices, correct);
        if (matches is not null)
        {
            if (person is null || correct || !choices.Select(c => c.Face).Order().SequenceEqual(matches.Select(m => m.Face.Face).Order()))
                throw new InventoryPolicyException("Review the selected matches again.");
            foreach (var match in matches) ValidateMatch(t, person.Id, match);
        }
        if (person is { Version: 0 }) SaveNamedPerson(t, person);
        else if (person is not null)
        {
            using var current = Command(t, "SELECT 1 FROM named_people WHERE id=@id AND version=@version AND archived=0",
                ("id", Id(person.Id)), ("version", person.Version));
            if (current.ExecuteScalar() is null) throw new InventoryPolicyException("Person changed. Select the name again.");
        }
        return ReviewFaces(t, choices, person?.Id, reject, correct);
    });

    private const string MatchEvidence = $"""
        SELECT fd.id,i.id,i.file_name,i.relative_path,s.name,er.profile,ev.vector,ev.id,ir.person
        {FacialVectorFrom}
        JOIN jobs j ON j.id=fr.job_id
        LEFT JOIN identity_current ic ON ic.occurrence=i.id AND ic.revision=fr.revision
            AND ic.binding=j.binding AND ic.detection=fd.detection_id
        LEFT JOIN identity_reviews ir ON ir.id=ic.review
        WHERE ev.status=0 AND fd.run_id=fc.run_id AND ({FacialCurrentSql}) AND ({AvailabilitySql})=0
        """ + "\n";

    private const string Unassigned = """
        AND ic.review IS NULL AND NOT EXISTS(SELECT 1 FROM identity_group_rejections x WHERE x.face=fd.id)
        """ + "\n";

    private static HashSet<(long, long)> RejectedPairs(SqliteTransaction t)
    {
        using var q = Command(t, "SELECT first_face,second_face FROM identity_pair_rejections");
        using var r = q.ExecuteReader();
        var result = new HashSet<(long, long)>();
        while (r.Read()) result.Add((r.GetInt64(0), r.GetInt64(1)));
        return result;
    }

    private static bool Rejected(HashSet<(long, long)> pairs, long a, long b) =>
        pairs.Contains((Math.Min(a, b), Math.Max(a, b)));

    public IReadOnlyList<PotentialMatch> FindMore(Guid person, CancellationToken token = default)
    {
        using var c = Open();
        using var t = c.BeginTransaction(deferred: true);
        RequireActivePerson(t, person);
        using var reference = Command(t, MatchEvidence + " AND ir.person=@person AND ir.rejected=0 ORDER BY fd.id LIMIT 64",
            ("person", Id(person)));
        var refs = new List<(FacialVector Face, long Vector)>();
        using (var r = reference.ExecuteReader())
            while (r.Read()) refs.Add((ReadFacialVector(r), r.GetInt64(7)));
        if (refs.Count == 0) throw new InventoryPolicyException("A current confirmed face with a compatible comparison is required.");
        var pairs = RejectedPairs(t);
        var minimum = new PeopleProfile().Representative;
        var ranked = new PriorityQueue<(long Face, long Vector, long Reference, long RefVector, double Score), (double, long)>();
        using var candidates = Command(t, MatchEvidence + Unassigned + " ORDER BY fd.id");
        using (var r = candidates.ExecuteReader())
        {
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                var candidate = ReadFacialVector(r);
                if (refs.Any(x => x.Face.Occurrence == candidate.Occurrence || Rejected(pairs, x.Face.Face, candidate.Face))) continue;
                var best = minimum;
                long referenceId = 0, vectorId = 0;
                foreach (var item in refs)
                {
                    if (item.Face.Profile != candidate.Profile) continue;
                    var score = FacialSimilarity.Compare(item.Face, candidate);
                    if (score < best) continue;
                    best = score;
                    referenceId = item.Face.Face;
                    vectorId = item.Vector;
                }
                if (referenceId == 0) continue;
                ranked.Enqueue((candidate.Face, r.GetInt64(7), referenceId, vectorId, best), (best, -candidate.Face));
                if (ranked.Count > 100) ranked.Dequeue();
            }
        }
        var matches = new List<PotentialMatch>();
        using var read = Command(t, FaceIdentitySelect + " WHERE fd.id=@face", ("face", 0L));
        foreach (var item in ranked.UnorderedItems.Select(x => x.Element).OrderByDescending(x => x.Score).ThenBy(x => x.Face))
        {
            read.Parameters["@face"].Value = item.Face;
            using var row = read.ExecuteReader();
            if (row.Read()) matches.Add(new(ReadIdentityFace(row), item.Reference, item.Score, item.Vector, item.RefVector));
        }
        return matches;
    }

    private static void ValidateMatch(SqliteTransaction t, Guid person, PotentialMatch match)
    {
        using var check = Command(t, MatchEvidence + """
            AND ((fd.id=@reference AND ev.id=@refVector AND ir.person=@person AND ir.rejected=0)
                OR (fd.id=@face AND ev.id=@vector AND ic.review IS NULL
                    AND NOT EXISTS(SELECT 1 FROM identity_group_rejections x WHERE x.face=fd.id)))
            AND NOT EXISTS(SELECT 1 FROM identity_pair_rejections WHERE first_face=MIN(@face,@reference)
                AND second_face=MAX(@face,@reference))
            """, ("reference", match.Reference), ("refVector", match.ReferenceVector), ("person", Id(person)),
            ("face", match.Face.Face), ("vector", match.Vector));
        using var r = check.ExecuteReader();
        if (!r.Read()) throw new InventoryPolicyException("Match evidence changed. Search again.");
        var first = ReadFacialVector(r);
        if (!r.Read() || FacialSimilarity.Compare(first, ReadFacialVector(r)) < new PeopleProfile().Representative)
            throw new InventoryPolicyException("Match evidence changed. Search again.");
    }

    public NamedPerson? SuggestedIdentity(long run, string group, CancellationToken token)
    {
        using var c = Open();
        using var t = c.BeginTransaction(deferred: true);
        var pairs = RejectedPairs(t);
        using var target = Command(t, MatchEvidence + Unassigned + """
            AND EXISTS(SELECT 1 FROM people_members pm WHERE pm.run_id=@run AND pm.group_id=@group
                AND pm.face_id=fd.id AND pm.vector_id=ev.id)
            """, ("run", run), ("group", group));
        var faces = new List<FacialVector>();
        using (var r = target.ExecuteReader())
            while (r.Read()) faces.Add(ReadFacialVector(r));
        if (faces.Count == 0) return null;
        var scores = new Dictionary<Guid, double>();
        using var refs = Command(t, MatchEvidence + """
            AND ir.person IN (SELECT id FROM named_people WHERE archived=0) AND ir.rejected=0
            ORDER BY fd.id LIMIT 256
            """);
        using (var r = refs.ExecuteReader())
        {
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                var reference = ReadFacialVector(r);
                if (faces.Any(f => f.Profile != reference.Profile || f.Occurrence == reference.Occurrence ||
                    Rejected(pairs, f.Face, reference.Face))) continue;
                var score = faces.Min(f => FacialSimilarity.Compare(f, reference));
                var person = Guid.Parse(r.GetString(8));
                scores[person] = Math.Max(score, scores.GetValueOrDefault(person, -1));
            }
        }
        var best = scores.OrderByDescending(x => x.Value).Take(2).ToArray();
        var policy = new PeopleProfile();
        return best.Length > 0 && best[0].Value >= policy.Representative &&
            (best.Length == 1 || best[0].Value - best[1].Value >= policy.Separation)
            ? NamedPersonById(best[0].Key) : null;
    }
}
