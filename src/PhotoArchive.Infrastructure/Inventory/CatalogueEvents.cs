using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PhotoArchive.Application.Semantics;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue
{
    private const string EventTables = """
        DROP INDEX active_source_kind;
        ALTER TABLE jobs RENAME COLUMN kind TO previous_kind;
        ALTER TABLE jobs ADD COLUMN kind INTEGER NOT NULL DEFAULT 0 CHECK(kind BETWEEN 0 AND 13);
        UPDATE jobs SET kind=previous_kind;
        ALTER TABLE jobs DROP COLUMN previous_kind;
        CREATE UNIQUE INDEX active_source_kind ON jobs(source_id,kind) WHERE state<4;
        CREATE TABLE event_jobs(job_id INTEGER PRIMARY KEY REFERENCES jobs(id),scope TEXT NOT NULL);
        CREATE TABLE archive_events(id TEXT PRIMARY KEY,name TEXT NOT NULL,type TEXT NOT NULL,parent TEXT REFERENCES archive_events(id),
            confirmed INTEGER NOT NULL,archived INTEGER NOT NULL,version INTEGER NOT NULL,evidence TEXT,created_at INTEGER NOT NULL);
        CREATE TABLE event_members(event_id TEXT NOT NULL REFERENCES archive_events(id),occurrence TEXT NOT NULL REFERENCES occurrences(id),
            revision INTEGER NOT NULL,binding INTEGER NOT NULL,metadata_run INTEGER,decision INTEGER NOT NULL,version INTEGER NOT NULL,evidence TEXT NOT NULL,
            PRIMARY KEY(event_id,occurrence));
        CREATE INDEX event_members_photo ON event_members(occurrence,decision);
        CREATE TABLE event_review_history(id INTEGER PRIMARY KEY,event_id TEXT NOT NULL REFERENCES archive_events(id),occurrence TEXT NOT NULL REFERENCES occurrences(id),
            revision INTEGER NOT NULL,binding INTEGER NOT NULL,decision INTEGER NOT NULL,evidence TEXT NOT NULL,created_at INTEGER NOT NULL);
        """;

    private static ArchiveEvent ReadArchiveEvent(SqliteDataReader r) => new(Guid.Parse(r.GetString(0)), r.GetString(1), r.GetString(2),
        r.IsDBNull(3) ? null : Guid.Parse(r.GetString(3)), r.GetBoolean(4), r.GetBoolean(5), r.GetInt64(6), Text(r, 7));

    public IReadOnlyList<ArchiveEvent> ArchiveEvents(string text = "", bool archived = false, int offset = 0)
    {
        using var c = Open(); using var q = Command(c, "SELECT id,name,type,parent,confirmed,archived,version,evidence FROM archive_events WHERE (@archived=1 OR archived=0) AND (@text='' OR filename_contains(name,@text) OR filename_contains(type,@text)) ORDER BY name COLLATE NOCASE,id LIMIT 200 OFFSET @offset", ("text", text.Trim()), ("archived", archived), ("offset", Math.Max(0, offset)));
        using var r = q.ExecuteReader(); var result = new List<ArchiveEvent>(); while (r.Read()) result.Add(ReadArchiveEvent(r)); return result;
    }

    public ArchiveEvent? ArchiveEventById(Guid id)
    {
        using var c = Open(); using var q = Command(c, "SELECT id,name,type,parent,confirmed,archived,version,evidence FROM archive_events WHERE id=@id", ("id", Id(id)));
        using var r = q.ExecuteReader(); return r.Read() ? ReadArchiveEvent(r) : null;
    }

    public ArchiveEvent SaveArchiveEvent(ArchiveEvent item) => Write(t =>
    {
        var name = item.Name.Trim(); var type = item.Type.Trim();
        if (item.Id == Guid.Empty || name.Length is < 1 or > 200 || type.Length is < 1 or > 100 || name.Any(char.IsControl) || type.Any(char.IsControl))
            throw new InventoryPolicyException("Enter an event name and type.");
        if (item.Parent is { } parent)
        {
            using var cycle = Command(t, "WITH RECURSIVE parents(id,parent) AS (SELECT id,parent FROM archive_events WHERE id=@parent UNION SELECT e.id,e.parent FROM archive_events e JOIN parents p ON e.id=p.parent) SELECT COUNT(*) FROM parents WHERE id=@id", ("parent", Id(parent)), ("id", Id(item.Id)));
            if (parent == item.Id || (long)cycle.ExecuteScalar()! > 0) throw new InventoryPolicyException("An event cannot contain itself or its ancestors.");
        }
        using var q = Command(t, item.Version == 0 ? "INSERT OR IGNORE INTO archive_events VALUES(@id,@name,@type,@parent,@confirmed,@archived,1,@evidence,@now)" :
            "UPDATE archive_events SET name=@name,type=@type,parent=@parent,confirmed=@confirmed,archived=@archived,version=version+1 WHERE id=@id AND version=@version",
            ("id", Id(item.Id)), ("name", name), ("type", type), ("parent", item.Parent is { } p ? Id(p) : null), ("confirmed", item.Confirmed), ("archived", item.Archived), ("version", item.Version), ("evidence", item.Evidence), ("now", Now()));
        if (q.ExecuteNonQuery() != 1) throw new InventoryPolicyException("Event changed. Refresh before editing.");
        return item with { Name = name, Type = type, Version = item.Version + 1 };
    });

    private static PhotoHit ReadEventPhoto(SqliteDataReader r) => new(r.GetInt64(0), Guid.Parse(r.GetString(1)), Guid.Parse(r.GetString(2)), r.GetString(3), r.GetString(4), r.GetString(5), r.GetInt64(6), (FileAvailability)r.GetInt32(7), Text(r, 8), (MetadataStatus)r.GetInt32(9));
    private const string EventInputKeySql = """
        saved_place_snapshot(COALESCE(m.run_id,0)||':'||COALESCE(m.status,0)||':'||COALESCE(m.capture_date,'')||':'||COALESCE(m.camera,'')||':'||
          COALESCE((SELECT record_json FROM geographic_current WHERE occurrence_id=i.id),'')||':'||
          COALESCE((SELECT MAX(id) FROM description_suggestions WHERE occurrence_id=i.id),0)||':'||
          COALESCE((SELECT run_id FROM ocr_current WHERE occurrence_id=i.id),0)||':'||
          COALESCE((SELECT run_id FROM visual_current WHERE occurrence_id=i.id),0)||':'||
          COALESCE((SELECT MAX(run_id) FROM semantic_current WHERE occurrence_id=i.id),0)||':'||
          COALESCE((SELECT group_concat(evidence,',') FROM (SELECT ic.review||':'||COALESCE(np.version,0) AS evidence FROM identity_current ic JOIN identity_reviews ir ON ir.id=ic.review LEFT JOIN named_people np ON np.id=ir.person WHERE ic.occurrence=i.id AND ic.revision=i.revision AND ic.binding=i.binding ORDER BY ic.review)),''))
        """;
    private const string EventPhotoColumns = "i.row_id,i.id,i.source_id,s.name,i.file_name,i.relative_path,i.revision,(" + AvailabilitySql + "),m.capture_date,(" + MetadataStatusSql + ")";

    public IReadOnlyList<EventPhoto> EventPhotos(Guid eventId, int offset = 0)
    {
        using var c = Open(); using var q = Command(c, $"""
            SELECT {EventPhotoColumns},em.decision,em.version,em.evidence,
            COALESCE(em.revision=i.revision AND em.binding=i.binding AND i.binding=s.binding AND i.last_job>=s.authoritative_job AND (em.decision<>0 OR em.metadata_run=m.run_id AND em.input_key=({EventInputKeySql})),0),
            (SELECT COUNT(*) FROM event_members other JOIN archive_events ae ON ae.id=other.event_id WHERE other.occurrence=i.id AND other.event_id<>em.event_id AND other.decision=0 AND other.revision=i.revision AND other.binding=i.binding AND other.metadata_run=m.run_id AND other.input_key=({EventInputKeySql}) AND ae.archived=0)
            FROM event_members em JOIN occurrences i ON i.id=em.occurrence JOIN sources s ON s.id=i.source_id LEFT JOIN metadata_current m ON m.occurrence_id=i.id
            WHERE em.event_id=@id ORDER BY i.row_id LIMIT 100 OFFSET @offset
            """, ("id", Id(eventId)), ("offset", Math.Max(0, offset)));
        using var r = q.ExecuteReader(); var photos = new List<EventPhoto>(); while (r.Read()) photos.Add(new(ReadEventPhoto(r), (EventDecision)r.GetInt32(10), r.GetInt64(11), r.GetString(12), r.GetBoolean(13), r.GetInt64(14))); return photos;
    }

    public EventChoice[] ConfirmedChoices(Guid eventId, IReadOnlyList<PhotoHit> photos)
    {
        using var connection = Open();
        using var t = connection.BeginTransaction(deferred: true);
        return photos.Select(photo =>
        {
            using var q = Command(t, """
                SELECT em.version FROM event_members em JOIN occurrences i ON i.id=em.occurrence
                WHERE em.event_id=@event AND em.occurrence=@photo AND em.decision=1
                    AND em.revision=@revision AND em.binding=i.binding
                """, ("event", Id(eventId)), ("photo", Id(photo.Id)), ("revision", photo.Revision));
            if (q.ExecuteScalar() is not long version) throw new InventoryPolicyException("Membership changed. Refresh before removing.");
            return new EventChoice(photo.Id, photo.Revision, version);
        }).ToArray();
    }

    public void ReviewEvent(Guid eventId, IReadOnlyList<EventChoice> choices, EventDecision decision, long? version = null) => Write(t =>
    {
        if (choices.Count is < 1 or > 200 || choices.Select(c => c.Photograph).Distinct().Count() != choices.Count || decision == EventDecision.Suggested || !Enum.IsDefined(decision))
            throw new InventoryPolicyException("Choose up to 200 distinct photographs and a human decision.");
        using var active = Command(t, "SELECT 1 FROM archive_events WHERE id=@id AND archived=0 AND (@expected IS NULL OR version=@expected)", ("expected", version), ("id", Id(eventId)));
        if (active.ExecuteScalar() is null) throw new InventoryPolicyException("Choose an active event.");
        foreach (var choice in choices)
        {
            using var validate = Command(t, """
                SELECT i.binding FROM occurrences i JOIN sources s ON s.id=i.source_id LEFT JOIN event_members em ON em.occurrence=i.id AND em.event_id=@event
                WHERE i.id=@photo AND i.revision=@revision AND i.binding=s.binding AND i.last_job>=s.authoritative_job AND COALESCE(em.version,0)=@version
                """, ("event", Id(eventId)), ("photo", Id(choice.Photograph)), ("revision", choice.Revision), ("version", choice.ExpectedVersion));
            if (validate.ExecuteScalar() is not long binding) throw new InventoryPolicyException("Photograph or review changed. Refresh before saving.");
            SetEventDecision(t, eventId, choice.Photograph, choice.Revision, binding, decision, "explicit human membership review");
        }
        return true;
    });

    public void AssociatePhotosToEvent(Guid eventId, IReadOnlyList<(Guid Photograph, long Revision)> photographs, long? version = null) => Write(t =>
    {
        if (photographs.Count is < 1 or > 200 || photographs.Select(p => p.Photograph).Distinct().Count() != photographs.Count)
            throw new InventoryPolicyException("Choose up to 200 distinct photographs.");
        using var active = Command(t, "SELECT 1 FROM archive_events WHERE id=@id AND archived=0 AND (@expected IS NULL OR version=@expected)", ("expected", version), ("id", Id(eventId)));
        if (active.ExecuteScalar() is null) throw new InventoryPolicyException("Choose an active event.");
        foreach (var photograph in photographs)
        {
            long binding; EventDecision? prior = null; bool current = false;
            using (var q = Command(t, """
                SELECT i.binding,em.decision,em.revision=i.revision AND em.binding=i.binding
                FROM occurrences i JOIN sources s ON s.id=i.source_id LEFT JOIN event_members em ON em.occurrence=i.id AND em.event_id=@event
                WHERE i.id=@photo AND i.revision=@revision AND i.binding=s.binding AND i.last_job>=s.authoritative_job
                """, ("event", Id(eventId)), ("photo", Id(photograph.Photograph)), ("revision", photograph.Revision)))
            using (var r = q.ExecuteReader())
            {
                if (!r.Read()) throw new InventoryPolicyException("Photograph changed. Refresh before associating it.");
                binding = r.GetInt64(0);
                if (!r.IsDBNull(1)) { prior = (EventDecision)r.GetInt32(1); current = r.GetBoolean(2); }
            }
            if (prior == EventDecision.Rejected || prior == EventDecision.Confirmed && !current)
                throw new InventoryPolicyException("A photograph has an existing rejected or historical decision. Review that membership explicitly.");
            if (prior != EventDecision.Confirmed)
                SetEventDecision(t, eventId, photograph.Photograph, photograph.Revision, binding, EventDecision.Confirmed, "explicit explorer membership review");
        }
        return true;
    });
    private void SetEventDecision(SqliteTransaction t, Guid eventId, Guid photo, long revision, long binding, EventDecision decision, string reason)
    {
        using var q = Command(t, """
            INSERT INTO event_members(event_id,occurrence,revision,binding,metadata_run,decision,version,evidence) VALUES(@event,@photo,@revision,@binding,NULL,@decision,1,@reason)
            ON CONFLICT(event_id,occurrence) DO UPDATE SET revision=excluded.revision,binding=excluded.binding,decision=excluded.decision,version=event_members.version+1,evidence=excluded.evidence,input_key=NULL;
            INSERT INTO event_review_history(event_id,occurrence,revision,binding,decision,evidence,created_at) VALUES(@event,@photo,@revision,@binding,@decision,@reason,@now);
            """, ("event", Id(eventId)), ("photo", Id(photo)), ("revision", revision), ("binding", binding), ("decision", (int)decision), ("reason", reason), ("now", Now())); q.ExecuteNonQuery();
    }

    public void MergeEvents(ArchiveEvent source, ArchiveEvent target) => Write(t =>
    {
        if (source.Id == target.Id) throw new InventoryPolicyException("Choose distinct events.");
        using var check = Command(t, "SELECT COUNT(*) FROM archive_events WHERE archived=0 AND ((id=@source AND version=@sv) OR (id=@target AND version=@tv))", ("source", Id(source.Id)), ("target", Id(target.Id)), ("sv", source.Version), ("tv", target.Version));
        if ((long)check.ExecuteScalar()! != 2) throw new InventoryPolicyException("Event changed. Refresh before merging.");
        // Conflicting decisions require separate review, and suggested rows stay suggestions.
        using var conflict = Command(t, "SELECT 1 FROM event_members a JOIN event_members b ON a.occurrence=b.occurrence WHERE a.event_id=@source AND b.event_id=@target AND a.decision<>b.decision LIMIT 1", ("source", Id(source.Id)), ("target", Id(target.Id)));
        if (conflict.ExecuteScalar() is not null) throw new InventoryPolicyException("Resolve conflicting event membership decisions before merging.");
        using var q = Command(t, """
            INSERT OR IGNORE INTO event_members(event_id,occurrence,revision,binding,metadata_run,decision,version,evidence,input_key) SELECT @target,occurrence,revision,binding,metadata_run,decision,1,'explicit event merge: '||evidence,input_key FROM event_members WHERE event_id=@source;
            INSERT INTO event_review_history(event_id,occurrence,revision,binding,decision,evidence,created_at) SELECT @target,occurrence,revision,binding,decision,'explicit event merge',@now FROM event_members WHERE event_id=@source;
            UPDATE archive_events SET archived=1,version=version+1 WHERE id=@source;
            UPDATE archive_events SET version=version+1 WHERE id=@target;
            """, ("source", Id(source.Id)), ("target", Id(target.Id)), ("now", Now())); q.ExecuteNonQuery(); return true;
    });

    public void SplitEventMembers(Guid source, Guid destination, IReadOnlyList<EventChoice> choices) => Write(t =>
    {
        if (source == destination || choices.Count is < 1 or > 200 || choices.Select(c => c.Photograph).Distinct().Count() != choices.Count)
            throw new InventoryPolicyException("Choose a different destination and distinct photographs.");
        using var active = Command(t, "SELECT COUNT(*) FROM archive_events WHERE id IN(@source,@target) AND archived=0", ("source", Id(source)), ("target", Id(destination)));
        if ((long)active.ExecuteScalar()! != 2) throw new InventoryPolicyException("Choose active events.");
        foreach (var choice in choices)
        {
            using var check = Command(t, """
                SELECT i.binding FROM event_members em JOIN occurrences i ON i.id=em.occurrence JOIN sources s ON s.id=i.source_id
                WHERE em.event_id=@source AND i.id=@photo AND i.revision=@revision AND em.version=@version AND em.revision=i.revision
                AND i.binding=s.binding AND i.last_job>=s.authoritative_job AND NOT EXISTS(SELECT 1 FROM event_members WHERE event_id=@target AND occurrence=i.id)
                """, ("source", Id(source)), ("target", Id(destination)), ("photo", Id(choice.Photograph)), ("revision", choice.Revision), ("version", choice.ExpectedVersion));
            if (check.ExecuteScalar() is not long binding) throw new InventoryPolicyException("Membership changed or already exists at destination. Review it separately.");
            SetEventDecision(t, source, choice.Photograph, choice.Revision, binding, EventDecision.Rejected, "explicit event split");
            SetEventDecision(t, destination, choice.Photograph, choice.Revision, binding, EventDecision.Confirmed, "explicit event split");
        }
        return true;
    });

    public long EnqueueEventDiscovery(PeopleScope scope) => Write(t =>
    {
        ValidateEventScope(scope);
        var source = ReadSource(t.Connection!, t, scope.Source!.Value);
        ArchivePaths.Resolve(source.BoundPath, scope.Folder);
        using var active = Command(t,"SELECT 1 FROM jobs WHERE source_id=@source AND kind=13 AND state<4", ("source", Id(source.Id)));
        if (active.ExecuteScalar() is not null) throw new InventoryPolicyException("Event discovery is already queued for this source.");
        using var job = Command(t,"INSERT INTO jobs(source_id,binding,state,created_at,kind) VALUES(@source,@binding,0,@now,13) RETURNING id", ("source",Id(source.Id)),("binding",source.Binding),("now",Now()));
        var id=(long)job.ExecuteScalar()!;
        AddEventJob(t, id, scope);
        return id;
    });

    private static void AddEventJob(SqliteTransaction transaction, long id, PeopleScope scope)
    {
        ValidateEventScope(scope);
        using var add = Command(transaction, "INSERT INTO event_jobs VALUES(@job,@scope)", ("job", id), ("scope", scope.Key));
        add.ExecuteNonQuery();
    }

    private static void ValidateEventScope(PeopleScope scope)
    {
        if (scope.Source is null || scope.Folder.Length > 0 && !scope.Folder.Split('/').All(ArchivePaths.SafeSegment))
            throw new InventoryPolicyException("Choose a registered source and valid relative folder.");
    }

    private (List<EventObservation> Rows, Dictionary<Guid,long> Bindings,string Fingerprint) ReadEventInputs(SqliteTransaction t,PeopleScope scope,CancellationToken token)
    {
        ValidateEventScope(scope);
            using var q = Command(t, $"""
                SELECT {EventPhotoColumns},m.run_id,CASE WHEN ({GeographicCurrentSql}) AND g.searchable=1 THEN g.latitude END,
                CASE WHEN ({GeographicCurrentSql}) AND g.searchable=1 THEN g.longitude END,
                (SELECT group_concat(DISTINCT ir.person) FROM identity_current ic JOIN identity_reviews ir ON ir.id=ic.review WHERE ic.occurrence=i.id AND ({ConfirmedIdentitySql})),
                CASE WHEN d.revision=i.revision AND d.suspicious=0 THEN json_extract(d.output,'$.event') END,
                (SELECT json_extract(j.value,'$.Value.offset') FROM json_each(mr.record_json,'$.Assertions') j WHERE json_extract(j.value,'$.Field')='date' AND json_extract(j.value,'$.Qualifier')='capture' LIMIT 1),m.camera,i.binding,({EventInputKeySql}),
                CASE WHEN v.revision=i.revision AND v.status=1 AND v.protocol=@visualProtocol THEN v.perceptual END,v.protocol,
                CASE WHEN o.revision=i.revision AND o.status=0 THEN substr(ot.text,1,1024) END,
                CASE WHEN d.revision=i.revision AND d.suspicious=0 THEN substr(COALESCE(json_extract(d.output,'$.shortDescription'),'')||' '||COALESCE(json_extract(d.output,'$.keywords'),''),1,1024) END,
                CASE WHEN sr.revision=i.revision THEN sr.space END,CASE WHEN sr.revision=i.revision AND si.dimensions<=512 THEN si.vector END,si.dimensions
                FROM occurrences i JOIN sources s ON s.id=i.source_id JOIN metadata_current m ON m.occurrence_id=i.id JOIN metadata_runs mr ON mr.id=m.run_id
                LEFT JOIN geographic_current g ON g.occurrence_id=i.id LEFT JOIN description_suggestions d ON d.id=(SELECT MAX(id) FROM description_suggestions WHERE occurrence_id=i.id)
                LEFT JOIN visual_current vc ON vc.occurrence_id=i.id LEFT JOIN visual_runs v ON v.id=vc.run_id
                LEFT JOIN ocr_current oc ON oc.occurrence_id=i.id LEFT JOIN ocr_runs o ON o.id=oc.run_id LEFT JOIN ocr_text ot ON ot.rowid=o.id
                LEFT JOIN semantic_runs sr ON sr.id=(SELECT MAX(run_id) FROM semantic_current WHERE occurrence_id=i.id)
                LEFT JOIN semantic_inputs si ON si.space=sr.space AND si.input_identity=sr.input_identity
                WHERE ({MetadataStatusSql}) IN(1,2) AND length(m.capture_date)>=19 AND i.binding=s.binding AND i.last_job>=s.authoritative_job AND ({GeographicScopeSql})
                    AND NOT EXISTS(SELECT 1 FROM json_each(mr.record_json,'$.Conflicts') conflict WHERE filename_contains(conflict.value,'date'))
                ORDER BY i.row_id LIMIT 100001
                """, ("source", Id(scope.Source!.Value)), ("folder", scope.Folder), ("recursive", scope.Recursive),("visualProtocol",VisualPolicy.Key));
            var rows = new List<EventObservation>(); var bindings = new Dictionary<Guid, long>(); var examined = 0;
            using (var r = q.ExecuteReader()) while (r.Read())
            {
                token.ThrowIfCancellationRequested(); if(++examined>100000)throw new InventoryPolicyException("Choose a smaller event scope (100,000 photos maximum)."); var photo = ReadEventPhoto(r); var zone = Text(r, 15); var camera = Text(r, 16);
                // Without an explicit offset, nearby photos require a recorded common camera and folder; the proposal remains uncertain.
                if (zone is null && string.IsNullOrEmpty(camera)) continue;
                var date = photo.CaptureDate + zone;
                var people = (Text(r, 13) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).ToArray();
                var text = (Text(r,21) ?? "") + " " + (Text(r,22) ?? "") + " " + Path.GetFileNameWithoutExtension(photo.Name);
                var terms=Regex.Matches(text.ToLowerInvariant(),@"[\p{L}]{4,32}").Select(m=>m.Value).Distinct(StringComparer.Ordinal).Take(32).Order(StringComparer.Ordinal).ToArray();
                var vector = examined <= 10000 && !r.IsDBNull(24) ? SemanticVectors.Decode((byte[])r[24],r.GetInt32(25)) : null;
                rows.Add(new(photo, date, r.GetInt64(10), r.IsDBNull(11) ? null : r.GetDouble(11), r.IsDBNull(12) ? null : r.GetDouble(12), people, Text(r, 14), camera,r.GetString(18),r.IsDBNull(19)?null:unchecked((ulong)r.GetInt64(19)),Text(r,20),terms,Text(r,23),vector)); bindings[photo.Id] = r.GetInt64(17);
            }
        using var fingerprint = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            fingerprint.AppendData(JsonSerializer.SerializeToUtf8Bytes(row with { People = row.People.Order().ToArray() }));
        }
        var key = Convert.ToHexString(fingerprint.GetHashAndReset());
        return (rows,bindings,key);
    }

    private int PublishEventProposals(SqliteTransaction t,IReadOnlyList<EventProposal> proposals,Dictionary<Guid,long> bindings,CancellationToken token)
    {
            var created = 0;
            foreach (var proposal in proposals)
            {
                token.ThrowIfCancellationRequested();
                var key = string.Join(";", proposal.Members.Select(m => $"{m.Photo.Id:N}:{m.Photo.Revision}:{m.MetadataRun}:{m.InputKey}"));
                var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("event-v2:" + key))[..16]);
                using var add = Command(t, "INSERT OR IGNORE INTO archive_events VALUES(@id,@name,@type,NULL,0,0,1,@evidence,@now)", ("id", Id(id)), ("name", "Suggested occasion " + proposal.Members[0].Photo.CaptureDate![..10]), ("type", proposal.Type), ("evidence", proposal.Evidence), ("now", Now()));
                if (add.ExecuteNonQuery() == 0) continue; created++;
                foreach (var member in proposal.Members)
                {
                    token.ThrowIfCancellationRequested(); using var insert = Command(t, "INSERT INTO event_members(event_id,occurrence,revision,binding,metadata_run,decision,version,evidence,input_key) VALUES(@event,@photo,@revision,@binding,@run,0,1,@evidence,@key)", ("event", Id(id)), ("photo", Id(member.Photo.Id)), ("revision", member.Photo.Revision), ("binding", bindings[member.Photo.Id]), ("run", member.MetadataRun), ("evidence", proposal.Evidence),("key",member.InputKey)); insert.ExecuteNonQuery();
                }
            }
        return created;
    }

    public void RunEventDiscovery(ScanLease lease,CancellationToken token)
    {
        PeopleScope scope; (List<EventObservation> Rows,Dictionary<Guid,long> Bindings,string Fingerprint) snapshot;
        using(var c=Open())using(var t=c.BeginTransaction(deferred:true))
        {
            using var q=Command(t,"SELECT scope FROM event_jobs WHERE job_id=@job",("job",lease.JobId));
            scope=JsonSerializer.Deserialize<PeopleScope>((string)q.ExecuteScalar()!)!;
            snapshot=ReadEventInputs(t,scope,token);
        }
        var proposals=EventDiscovery.Suggest(snapshot.Rows,token);
        WithLease(lease,(t,now)=>
        {
            token.ThrowIfCancellationRequested();
            using var binding=Command(t,"SELECT 1 FROM sources WHERE id=@source AND binding=@binding",("source",Id(lease.Source.Id)),("binding",lease.Source.Binding));
            if(binding.ExecuteScalar() is null || ReadEventInputs(t,scope,token).Fingerprint!=snapshot.Fingerprint)
                throw new ArchiveReadException("EventInputsChanged",true);
            var count=PublishEventProposals(t,proposals,snapshot.Bindings,token);
            token.ThrowIfCancellationRequested();
            using var fence=Command(t,$"SELECT 1 FROM jobs WHERE {Fence}",("id",lease.JobId),("token",lease.Token),("now",Now()));
            if(fence.ExecuteScalar() is null)throw new OperationCanceledException(token);
            using var done=Command(t,"UPDATE jobs SET state=4,ended_at=@now,candidates=@count,lease=NULL,lease_until=NULL WHERE id=@job",("now",now),("count",count),("job",lease.JobId));done.ExecuteNonQuery();
        });
    }
}

