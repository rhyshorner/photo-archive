using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue
{
    private const string IdentityTables = """
        CREATE TABLE named_people(id TEXT PRIMARY KEY,name TEXT NOT NULL,aliases TEXT NOT NULL,archived INTEGER NOT NULL,
            version INTEGER NOT NULL,representative TEXT REFERENCES occurrences(id));
        CREATE INDEX named_people_name ON named_people(name COLLATE NOCASE);
        CREATE TABLE identity_reviews(id INTEGER PRIMARY KEY AUTOINCREMENT,occurrence TEXT NOT NULL REFERENCES occurrences(id),
            revision INTEGER NOT NULL,binding INTEGER NOT NULL,detection TEXT NOT NULL,face INTEGER NOT NULL REFERENCES face_detections(id),
            person TEXT REFERENCES named_people(id),rejected INTEGER NOT NULL,created_at INTEGER NOT NULL,reason TEXT NOT NULL);
        CREATE TABLE identity_current(occurrence TEXT NOT NULL,revision INTEGER NOT NULL,binding INTEGER NOT NULL,detection TEXT NOT NULL,
            review INTEGER NOT NULL REFERENCES identity_reviews(id),PRIMARY KEY(occurrence,revision,binding,detection));
        CREATE INDEX identity_reviews_person ON identity_reviews(person,id);
        CREATE TABLE identity_group_rejections(face INTEGER NOT NULL REFERENCES face_detections(id),group_id TEXT NOT NULL,
            created_at INTEGER NOT NULL,PRIMARY KEY(face,group_id));
        CREATE TABLE identity_pair_rejections(first_face INTEGER NOT NULL REFERENCES face_detections(id),second_face INTEGER NOT NULL REFERENCES face_detections(id),
            created_at INTEGER NOT NULL,PRIMARY KEY(first_face,second_face));
        CREATE TABLE identity_descriptions(id INTEGER PRIMARY KEY,occurrence TEXT NOT NULL REFERENCES occurrences(id),revision INTEGER NOT NULL,
            description_run INTEGER REFERENCES description_suggestions(id),record_json TEXT NOT NULL,created_at INTEGER NOT NULL);
        CREATE INDEX identity_description_occurrence ON identity_descriptions(occurrence,id DESC);
        """;

    private static NamedPerson ReadNamedPerson(SqliteDataReader reader) => new(Guid.Parse(reader.GetString(0)), reader.GetString(1),
        JsonSerializer.Deserialize<string[]>(reader.GetString(2))!, reader.GetBoolean(3), reader.GetInt64(4),
        reader.IsDBNull(5) ? null : Guid.Parse(reader.GetString(5)));

    public IReadOnlyList<NamedPerson> NamedPeople(string search = "", bool archived = false, int offset = 0)
    {
        using var c = Open();
        using var q = Command(c, """
            SELECT id,name,aliases,archived,version,representative FROM named_people
            WHERE (archived=0 OR @archived=1) AND (@search='' OR filename_contains(name,@search) OR EXISTS(SELECT 1 FROM json_each(aliases) j WHERE filename_contains(j.value,@search)))
            ORDER BY name COLLATE NOCASE,id LIMIT 200 OFFSET @offset
            """, ("archived", archived), ("search", search.Trim()), ("offset", Math.Max(0, offset)));
        using var r = q.ExecuteReader(); var result = new List<NamedPerson>();
        while (r.Read()) result.Add(ReadNamedPerson(r));
        return result;
    }

    public NamedPerson? NamedPersonById(Guid id)
    {
        using var c = Open(); using var q = Command(c, "SELECT id,name,aliases,archived,version,representative FROM named_people WHERE id=@id", ("id", Id(id)));
        using var r = q.ExecuteReader(); return r.Read() ? ReadNamedPerson(r) : null;
    }

    public NamedPerson SaveNamedPerson(NamedPerson input) => Write(t => SaveNamedPerson(t, input));

    private static NamedPerson SaveNamedPerson(SqliteTransaction t, NamedPerson input)
    {
        var person = input.Normalised();
        if (person.Representative is { } photograph)
        {
            using var check = Command(t, $"SELECT 1 FROM named_people WHERE id=@person AND representative=@photo UNION ALL SELECT 1 FROM identity_current ic JOIN identity_reviews ir ON ir.id=ic.review JOIN occurrences i ON i.id=ic.occurrence JOIN sources s ON s.id=i.source_id WHERE ir.person=@person AND i.id=@photo AND ({ConfirmedIdentitySql})", ("person", Id(person.Id)), ("photo", Id(photograph)));
            if (check.ExecuteScalar() is null) throw new InventoryPolicyException("Choose a confirmed current photograph for the representative.");
        }
        using var q = Command(t, """
            INSERT INTO named_people(id,name,aliases,archived,version,representative) SELECT @id,@name,@aliases,@archived,1,@photo WHERE @version=0
            ON CONFLICT(id) DO NOTHING
            """, ("id", Id(person.Id)), ("name", person.Name), ("aliases", JsonSerializer.Serialize(person.Aliases)), ("archived", person.Archived),
            ("version", person.Version), ("photo", person.Representative is { } photo ? Id(photo) : null));
        if (person.Version == 0)
        {
            if (q.ExecuteNonQuery() != 1) throw new InventoryPolicyException("Person already exists. Refresh before editing.");
        }
        else
        {
            q.CommandText = "UPDATE named_people SET name=@name,aliases=@aliases,archived=@archived,version=version+1,representative=@photo WHERE id=@id AND version=@version";
            if (q.ExecuteNonQuery() != 1) throw new InventoryPolicyException("Person changed. Refresh before editing.");
        }
        return person with { Version = person.Version + 1 };
    }

    private const string ConfirmedIdentitySql = "ic.revision=i.revision AND ic.binding=i.binding AND i.binding=s.binding AND i.last_job>=s.authoritative_job AND ir.person IS NOT NULL AND ir.rejected=0";
    private const string CurrentFaceSql = "fr.revision=i.revision AND j.binding=i.binding AND i.binding=s.binding AND i.last_job>=s.authoritative_job AND fc.run_id=fr.id AND fr.profile=(SELECT profile FROM face_settings WHERE id=1)";
    private const string FaceIdentityColumns = $"""
        SELECT fd.id,i.id,fr.revision,fd.detection_id,i.file_name,i.relative_path,s.name,s.id,ir.person,COALESCE(ir.id,0),
            COALESCE({CurrentFaceSql},0),COALESCE(ir.rejected,0)
        """;
    private const string FaceIdentityJoins = """
        FROM face_detections fd JOIN face_runs fr ON fr.id=fd.run_id JOIN jobs j ON j.id=fr.job_id
        JOIN occurrences i ON i.id=fr.occurrence_id JOIN sources s ON s.id=i.source_id LEFT JOIN face_current fc ON fc.occurrence_id=i.id
        LEFT JOIN identity_current ic ON ic.occurrence=i.id AND ic.revision=fr.revision AND ic.binding=j.binding AND ic.detection=fd.detection_id
        LEFT JOIN identity_reviews ir ON ir.id=ic.review
        """;
    private const string FaceIdentitySelect = FaceIdentityColumns + "\n" + FaceIdentityJoins;

    public bool HasUnreviewedFaces(Guid photograph)
    {
        using var connection = Open();
        using var query = Command(connection, $"""
            SELECT EXISTS(SELECT 1 {FaceIdentityJoins}
                WHERE i.id=@photo AND {CurrentFaceSql} AND ir.person IS NULL AND COALESCE(ir.rejected,0)=0)
            """, ("photo", Id(photograph)));
        return Convert.ToInt64(query.ExecuteScalar()) != 0;
    }

    private static IdentityFace ReadIdentityFace(SqliteDataReader r) => new(r.GetInt64(0), Guid.Parse(r.GetString(1)), r.GetInt64(2), r.GetString(3),
        r.GetString(4), r.GetString(5), r.GetString(6), Guid.Parse(r.GetString(7)), r.IsDBNull(8) ? null : Guid.Parse(r.GetString(8)), r.GetInt64(9), r.GetBoolean(10), r.GetBoolean(11));

    public IReadOnlyList<IdentityFace> IdentityFaces(Guid? photograph = null, Guid? person = null, int offset = 0, bool currentOnly = false)
    {
        using var c = Open();
        using var q = Command(c, FaceIdentitySelect + "\n" + $"""
            WHERE (@photo IS NULL OR i.id=@photo) AND ((@person IS NULL AND fc.run_id=fr.id) OR (@person IS NOT NULL AND ir.person=@person AND ir.face=fd.id))
                AND (NOT @currentOnly OR ({ConfirmedIdentitySql}))
            ORDER BY fd.id LIMIT 100 OFFSET @offset
            """, ("photo", photograph is { } photo ? Id(photo) : null), ("person", person is { } p ? Id(p) : null),
            ("offset", Math.Max(0, offset)), ("currentOnly", currentOnly));
        using var r = q.ExecuteReader(); var result = new List<IdentityFace>(); while (r.Read()) result.Add(ReadIdentityFace(r)); return result;
    }

    public IdentityFace? IdentityFace(long face)
    {
        using var c = Open(); using var q = Command(c, FaceIdentitySelect + " WHERE fd.id=@face", ("face", face));
        using var r = q.ExecuteReader(); return r.Read() ? ReadIdentityFace(r) : null;
    }

    private static void RequireActivePerson(SqliteTransaction t, Guid person)
    {
        using var q = Command(t, "SELECT 1 FROM named_people WHERE id=@id AND archived=0", ("id", Id(person)));
        if (q.ExecuteScalar() is null) throw new InventoryPolicyException("Choose an active named person.");
    }

    private void RecordIdentity(SqliteTransaction t, IdentityChoice choice, Guid? person, bool reject, bool replace, string reason)
    {
        using var q = Command(t, FaceIdentitySelect + " WHERE fd.id=@face", ("face", choice.Face));
        IdentityFace face; using (var r = q.ExecuteReader()) face = r.Read() ? ReadIdentityFace(r) : throw new InventoryPolicyException("Face evidence is unavailable.");
        if (face.DecisionVersion != choice.ExpectedVersion || (!face.Current && (person is not null || face.DecisionVersion == 0)))
            throw new InventoryPolicyException("Face evidence or review changed. Refresh before confirming.");
        if (!replace && (face.Person is { } old && old != person || face.Rejected))
            throw new InventoryPolicyException("This face already has a human decision. Explicitly select correction to replace it.");
        using var add = Command(t, """
            INSERT INTO identity_reviews(occurrence,revision,binding,detection,face,person,rejected,created_at,reason)
            SELECT fr.occurrence_id,fr.revision,j.binding,fd.detection_id,fd.id,@person,@reject,@now,@reason
            FROM face_detections fd JOIN face_runs fr ON fr.id=fd.run_id JOIN jobs j ON j.id=fr.job_id WHERE fd.id=@face RETURNING id
            """, ("person", person is { } p ? Id(p) : null), ("reject", reject), ("now", Now()), ("reason", reason), ("face", choice.Face));
        var id = (long)add.ExecuteScalar()!;
        using var pointer = Command(t, """
            INSERT INTO identity_current SELECT occurrence,revision,binding,detection,id FROM identity_reviews WHERE id=@id
            ON CONFLICT(occurrence,revision,binding,detection) DO UPDATE SET review=excluded.review
            """, ("id", id)); pointer.ExecuteNonQuery();
    }

    public void ReviewFaces(IReadOnlyList<IdentityChoice> choices, Guid? person, bool reject = false, bool replace = false) =>
        Write(t => ReviewFaces(t, choices, person, reject, replace));

    private bool ReviewFaces(SqliteTransaction t, IReadOnlyList<IdentityChoice> choices, Guid? person, bool reject, bool replace)
    {
        if (choices.Count is < 1 or > 100 || choices.Select(c => c.Face).Distinct().Count() != choices.Count || person is not null && reject)
            throw new InventoryPolicyException("Select 1–100 distinct reviewed faces.");
        if (person is { } p) RequireActivePerson(t, p);
        foreach (var choice in choices) RecordIdentity(t, choice, person, reject, replace, "manual face review");
        return true;
    }

    public void ConfirmPeopleGroup(long run, string group, IReadOnlyList<IdentityChoice> reviewed, Guid person) => Write(t =>
    {
        RequireActivePerson(t, person);
        using var q = Command(t, "SELECT m.face_id FROM people_members m JOIN people_runs r ON r.id=m.run_id WHERE m.run_id=@run AND m.group_id=@group AND r.current=1 AND NOT EXISTS(SELECT 1 FROM identity_group_rejections x WHERE x.face=m.face_id AND x.group_id=m.group_id) ORDER BY m.face_id", ("run", run), ("group", group));
        var ids = new List<long>(); using (var r = q.ExecuteReader()) while (r.Read()) ids.Add(r.GetInt64(0));
        if (ids.Count < 2 || !ids.SequenceEqual(reviewed.Select(x => x.Face).Order())) throw new InventoryPolicyException("The candidate group changed. Review all members again.");
        using var verify = Command(t, $"SELECT COUNT(*) {FacialVectorFrom} JOIN people_members pm ON pm.face_id=fd.id AND pm.vector_id=ev.id WHERE pm.run_id=@run AND pm.group_id=@group AND ev.status=0 AND ({FacialCurrentSql}) AND NOT EXISTS(SELECT 1 FROM identity_group_rejections x WHERE x.face=pm.face_id AND x.group_id=pm.group_id)", ("run", run), ("group", group));
        if ((long)verify.ExecuteScalar()! != ids.Count) throw new InventoryPolicyException("Candidate evidence is stale. Rebuild or review faces individually.");
        foreach (var face in reviewed) RecordIdentity(t, face, person, false, false, "explicit candidate group confirmation");
        return true;
    });

    public void RejectGroupMember(long run, string group, long face) => RejectGroupMembers(run, group, [face]);

    public void RejectGroupMembers(long run, string group, IReadOnlyList<long> faces) => Write(t =>
    {
        if (faces.Count is < 1 or > 100 || faces.Distinct().Count() != faces.Count)
            throw new InventoryPolicyException("Select up to 100 distinct candidate faces.");
        using var active = Command(t, "SELECT 1 FROM people_runs WHERE id=@run AND current=1", ("run", run));
        if (active.ExecuteScalar() is null) throw new InventoryPolicyException("Candidate group is stale. Refresh suggestions.");
        using var check = Command(t, "SELECT 1 FROM people_members WHERE run_id=@run AND group_id=@group AND face_id=@face", ("run", run), ("group", group), ("face", 0L));
        using var add = Command(t, "INSERT OR IGNORE INTO identity_group_rejections VALUES(@face,@group,@now)", ("face", 0L), ("group", group), ("now", Now()));
        foreach (var face in faces)
        {
            check.Parameters["@face"].Value = face;
            if (check.ExecuteScalar() is null) throw new InventoryPolicyException("A selected candidate is no longer a member of this group.");
            add.Parameters["@face"].Value = face; add.ExecuteNonQuery();
        }
        return true;
    });

    public void RejectSimilarity(long first, long second) => Write(t =>
    {
        if (first == second) throw new ArgumentException("Choose another face.");
        using var q = Command(t, "INSERT OR IGNORE INTO identity_pair_rejections VALUES(@first,@second,@now)", ("first", Math.Min(first, second)), ("second", Math.Max(first, second)), ("now", Now())); q.ExecuteNonQuery(); return true;
    });

    public bool SimilarityRejected(long first, long second)
    {
        using var c = Open(); using var q = Command(c, "SELECT 1 FROM identity_pair_rejections WHERE first_face=@first AND second_face=@second", ("first", Math.Min(first, second)), ("second", Math.Max(first, second))); return q.ExecuteScalar() is not null;
    }

    public void MergeNamedPeople(NamedPerson source, NamedPerson destination) => Write(t =>
    {
        if (source.Id == destination.Id) throw new InventoryPolicyException("Choose two different people.");
        RequireActivePerson(t, source.Id); RequireActivePerson(t, destination.Id);
        using var check = Command(t, "SELECT COUNT(*) FROM named_people WHERE (id=@source AND version=@sv) OR (id=@destination AND version=@dv)", ("source", Id(source.Id)), ("destination", Id(destination.Id)), ("sv", source.Version), ("dv", destination.Version));
        if ((long)check.ExecuteScalar()! != 2) throw new InventoryPolicyException("People changed. Refresh before merging.");
        using var move = Command(t, """
            INSERT INTO identity_reviews(occurrence,revision,binding,detection,face,person,rejected,created_at,reason)
            SELECT ir.occurrence,ir.revision,ir.binding,ir.detection,ir.face,@destination,0,@now,'explicit person merge'
            FROM identity_current ic JOIN identity_reviews ir ON ir.id=ic.review WHERE ir.person=@source;
            UPDATE identity_current SET review=(SELECT MAX(ir.id) FROM identity_reviews ir WHERE ir.occurrence=identity_current.occurrence AND ir.revision=identity_current.revision AND ir.binding=identity_current.binding AND ir.detection=identity_current.detection)
                WHERE review IN(SELECT id FROM identity_reviews WHERE person=@source);
            UPDATE named_people SET archived=1,version=version+1 WHERE id=@source;
            UPDATE named_people SET version=version+1 WHERE id=@destination;
            """, ("source", Id(source.Id)), ("destination", Id(destination.Id)), ("now", Now())); move.ExecuteNonQuery(); return true;
    });

    public IReadOnlyList<NamedPerson> ConfirmedPeople(Guid photograph)
    {
        using var c = Open(); using var t = c.BeginTransaction(deferred: true); return ConfirmedPeople(t, photograph);
    }

    private static IReadOnlyList<NamedPerson> ConfirmedPeople(SqliteTransaction t, Guid photograph)
    {
        using var q = Command(t, $"""
            SELECT DISTINCT p.id,p.name,p.aliases,p.archived,p.version,p.representative FROM identity_current ic JOIN identity_reviews ir ON ir.id=ic.review
            JOIN occurrences i ON i.id=ic.occurrence JOIN sources s ON s.id=i.source_id JOIN named_people p ON p.id=ir.person
            WHERE i.id=@photo AND ({ConfirmedIdentitySql}) ORDER BY p.name COLLATE NOCASE,p.id
            """, ("photo", Id(photograph)));
        using var r = q.ExecuteReader(); var people = new List<NamedPerson>(); while (r.Read()) people.Add(ReadNamedPerson(r)); return people;
    }

    public IdentityDescription EnrichWithConfirmedPeople(Guid photograph, bool includePeople = true, bool includeEvents = false) => Write(t =>
    {
        using var q = Command(t, """
            SELECT i.revision,a.id,CASE WHEN a.revision=i.revision AND a.suspicious=0 THEN a.output ELSE NULL END
            FROM occurrences i JOIN sources s ON s.id=i.source_id LEFT JOIN description_suggestions a ON a.id=(SELECT MAX(id) FROM description_suggestions WHERE occurrence_id=i.id)
            WHERE i.id=@photo AND i.binding=s.binding AND i.last_job>=s.authoritative_job
            """, ("photo", Id(photograph)));
        long revision; long? originalRun; string? original;
        using (var r = q.ExecuteReader()) { if (!r.Read()) throw new InventoryPolicyException("Photograph needs current catalogue evidence."); revision = r.GetInt64(0); originalRun = r.IsDBNull(1) ? null : r.GetInt64(1); original = Text(r, 2); }
        var people = includePeople ? ConfirmedPeople(t, photograph) : [];
        var events = includeEvents ? ConfirmedEventNames(t, photograph) : null;
        if (people.Count == 0 && (events?.Count ?? 0) == 0) throw new InventoryPolicyException("Confirm a person or event membership before enriching the description.");
        var description = original is null ? null : Application.AiExperiments.DescriptionContract.Validate(original).Description;
        var body = description?.DetailedDescription ?? description?.ShortDescription ?? description?.Title ?? "";
        var clauses = new List<string>(); if (body.Length > 0) clauses.Add(body);
        if (people.Count > 0) clauses.Add("People confirmed by the archive owner: " + string.Join(", ", people.Select(p => p.Name)) + ".");
        if (events is { Count: > 0 }) clauses.Add("Confirmed event membership: " + string.Join(", ", events) + ".");
        var result = new IdentityDescription(photograph, revision, original, string.Join("\n\n", clauses), people, originalRun, Time(Now()), events, includePeople);
        using var add = Command(t, "INSERT INTO identity_descriptions(occurrence,revision,description_run,record_json,created_at) VALUES(@photo,@rev,@run,@json,@now)", ("photo", Id(photograph)), ("rev", revision), ("run", originalRun), ("json", JsonSerializer.Serialize(result)), ("now", Now())); add.ExecuteNonQuery(); return result;
    });

    public (IdentityDescription Description, bool Current)? ReadIdentityDescription(Guid photograph)
    {
        using var c = Open(); using var t = c.BeginTransaction(deferred: true);
        using var q = Command(t, """
            SELECT d.record_json,d.revision=i.revision AND i.binding=s.binding AND i.last_job>=s.authoritative_job AND d.description_run IS (SELECT MAX(id) FROM description_suggestions WHERE occurrence_id=i.id)
            FROM identity_descriptions d JOIN occurrences i ON i.id=d.occurrence JOIN sources s ON s.id=i.source_id WHERE d.occurrence=@photo ORDER BY d.id DESC LIMIT 1
            """, ("photo", Id(photograph)));
        IdentityDescription description; bool current;
        using (var r = q.ExecuteReader()) { if (!r.Read()) return null; description = JsonSerializer.Deserialize<IdentityDescription>(r.GetString(0))!; current = r.GetBoolean(1); }
        var people = ConfirmedPeople(t, photograph);
        current &= !description.IncludesPeople || people.Select(p => (p.Id, p.Name)).SequenceEqual(description.ConfirmedPeople.Select(p => (p.Id, p.Name)));
        current &= description.ConfirmedEvents is null || description.ConfirmedEvents.SequenceEqual(ConfirmedEventNames(t, photograph));
        return (description, current);
    }
}
