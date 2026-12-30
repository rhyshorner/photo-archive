using System.Text.Json;
using PhotoArchive.Application.AiExperiments;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Management;
using PhotoArchive.Application.Metadata;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue
{
    private const string ManagementTables = """
        CREATE TABLE description_reviews(id INTEGER PRIMARY KEY AUTOINCREMENT,occurrence TEXT NOT NULL REFERENCES occurrences(id),revision INTEGER NOT NULL,binding INTEGER NOT NULL,
            title TEXT,description TEXT,keywords TEXT NOT NULL,provenance TEXT NOT NULL,rejected INTEGER NOT NULL,created_at INTEGER NOT NULL);
        CREATE INDEX description_review_photo ON description_reviews(occurrence,id DESC);
        CREATE VIRTUAL TABLE reviewed_description_text USING fts5(text,tokenize='unicode61');
        CREATE TRIGGER reviewed_description_insert AFTER INSERT ON description_reviews WHEN new.rejected=0 BEGIN
            INSERT INTO reviewed_description_text(rowid,text) VALUES(new.id,COALESCE(new.title,'')||' '||COALESCE(new.description,'')||' '||new.keywords); END;
        CREATE TABLE archive_operations(id TEXT PRIMARY KEY,plan TEXT NOT NULL,state INTEGER NOT NULL,issue TEXT,created_at INTEGER NOT NULL,updated_at INTEGER NOT NULL);
        CREATE INDEX archive_operation_review ON archive_operations(json_extract(plan,'$.ReviewVersion'),state) WHERE json_extract(plan,'$.Kind')=0;
        CREATE TABLE archive_operation_steps(operation TEXT NOT NULL REFERENCES archive_operations(id),step INTEGER NOT NULL,role TEXT NOT NULL,destination TEXT NOT NULL,digest TEXT NOT NULL,
            stage TEXT,stage_identity TEXT,complete INTEGER NOT NULL DEFAULT 0,PRIMARY KEY(operation,step));
        CREATE TABLE archive_operation_history(id INTEGER PRIMARY KEY,operation TEXT NOT NULL REFERENCES archive_operations(id),state INTEGER NOT NULL,issue TEXT,created_at INTEGER NOT NULL);
        """;

    private const string ReviewedSelect = "SELECT r.occurrence,r.revision,r.id,r.title,r.description,r.keywords,r.provenance,r.created_at,r.rejected,r.rights,r.headline,r.creators,r.credit FROM description_reviews r";
    private static ReviewedDescription ReadReviewed(SqliteDataReader r) => new(Guid.Parse(r.GetString(0)), r.GetInt64(1), r.GetInt64(2), Text(r, 3), Text(r, 4), JsonSerializer.Deserialize<string[]>(r.GetString(5))!, r.GetString(6), Time(r.GetInt64(7)), r.GetBoolean(8), Text(r, 9), Text(r, 10), JsonSerializer.Deserialize<string[]>(r.GetString(11))!, Text(r, 12));
    public ReviewedDescription? ReadReviewedDescription(Guid photograph)
    {
        using var c = Open(); using var q = Command(c, ReviewedSelect + " WHERE occurrence=@photo ORDER BY id DESC LIMIT 1", ("photo", Id(photograph))); using var r = q.ExecuteReader(); return r.Read() ? ReadReviewed(r) : null;
    }
    public IReadOnlyList<ReviewedDescription> ReviewHistory(Guid photograph, int offset = 0)
    {
        using var c = Open();
        using var q = Command(c, ReviewedSelect + " WHERE occurrence=@photo ORDER BY id DESC LIMIT 25 OFFSET @offset",
            ("photo", Id(photograph)), ("offset", offset));
        using var r = q.ExecuteReader();
        var history = new List<ReviewedDescription>();
        while (r.Read()) history.Add(ReadReviewed(r));
        return history;
    }

    public ReviewedDescription SaveReviewedDescription(ReviewedDescription review)
    {
        if (review.Rejected) throw new InventoryPolicyException("Select a current AI suggestion to reject.");
        return Write(t => SaveReviewedDescription(t, review));
    }

    public ReviewedDescription RejectDescription(Guid photograph, long revision, long version, DescriptionSuggestion displayed) => Write(t =>
    {
        var current = ReadDescription(t, photograph);
        if (current is null || current != displayed || current.Reviewable(revision) is not { } value)
            throw new InventoryPolicyException("The AI suggestion is unavailable or changed. Reopen the photograph to review it.");
        using var prior = Command(t, "SELECT 1 FROM description_reviews WHERE occurrence=@photo AND id=@version AND rejected=1 AND provenance=@reason",
            ("photo", Id(photograph)), ("version", version), ("reason", current.RejectionProvenance));
        if (prior.ExecuteScalar() is not null) throw new InventoryPolicyException("This suggestion is already rejected.");
        return SaveReviewedDescription(t, new(photograph, revision, version, value.Title,
            value.DetailedDescription ?? value.ShortDescription, value.Keywords ?? [], current.RejectionProvenance, Time(Now()), Rejected: true));
    });

    public IReadOnlyList<ReviewedDescription> ConfirmNewRightsReviews(IReadOnlyList<(Guid Photograph, long Revision)> photographs, string rights)
    {
        if (photographs.Count is < 1 or > 100 || photographs.Select(p => p.Photograph).Distinct().Count() != photographs.Count || string.IsNullOrWhiteSpace(rights))
            throw new InventoryPolicyException("Choose up to 100 distinct photographs and enter a reviewed rights statement.");
        return Write(t => photographs.Select(p => SaveReviewedDescription(t,
            new(p.Photograph, p.Revision, 0, null, null, [], "human bulk rights review", Time(Now()), Rights: rights))).ToArray());
    }

    public IReadOnlyList<ReviewedDescription> ConfirmSharedAttributionReviews(
        IReadOnlyList<(Guid Photograph, long Revision, long Version)> photographs, string? rights, string[]? creators, string? credit)
    {
        if (photographs.Count is < 1 or > 100 || photographs.Select(p => p.Photograph).Distinct().Count() != photographs.Count ||
            string.IsNullOrWhiteSpace(rights) && string.IsNullOrWhiteSpace(credit) && (creators is null || creators.All(string.IsNullOrWhiteSpace)))
            throw new InventoryPolicyException("Choose up to 100 distinct photographs and at least one shared attribution field.");
        rights = string.IsNullOrWhiteSpace(rights) ? null : rights.Trim();
        credit = string.IsNullOrWhiteSpace(credit) ? null : credit.Trim();
        var names = (creators ?? []).Select(c => c.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return Write(t =>
        {
            var result = new List<ReviewedDescription>();
            foreach (var choice in photographs)
            {
                ReviewedDescription? prior;
                using (var q = Command(t, ReviewedSelect + " WHERE occurrence=@photo AND binding=(SELECT binding FROM occurrences WHERE id=@photo) ORDER BY id DESC LIMIT 1", ("photo", Id(choice.Photograph))))
                using (var r = q.ExecuteReader()) prior = r.Read() ? ReadReviewed(r) : null;
                if ((prior?.Version ?? 0) != choice.Version || prior is not null && (prior.Revision != choice.Revision || prior.Rejected))
                    throw new InventoryPolicyException("A selected review is stale or rejected. Review it individually.");
                if (prior is not null && (rights is not null && !string.IsNullOrWhiteSpace(prior.Rights) && prior.Rights != rights ||
                    credit is not null && !string.IsNullOrWhiteSpace(prior.Credit) && prior.Credit != credit ||
                    names.Length > 0 && prior.Creators is { Length: > 0 } && !prior.Creators.SequenceEqual(names)))
                    throw new InventoryPolicyException("Shared attribution would change an existing human-confirmed field. Review that photograph individually.");
                var review = prior ?? new(choice.Photograph, choice.Revision, 0, null, null, [], "human bulk attribution review", Time(Now()));
                result.Add(SaveReviewedDescription(t, review with
                {
                    Rights = rights ?? review.Rights,
                    Credit = credit ?? review.Credit,
                    Creators = names.Length > 0 ? names : review.Creators
                }));
            }
            return result;
        });
    }
    private ReviewedDescription SaveReviewedDescription(SqliteTransaction t, ReviewedDescription review)
    {
        var title = review.Title?.Trim(); var description = review.Description?.Trim();
        var rights = review.Rights?.Trim(); var headline = review.Headline?.Trim(); var credit = review.Credit?.Trim();
        var creators = (review.Creators ?? []).Select(c => c.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var keywords = review.Keywords.Select(k => k.Trim()).Where(k => k.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (credit?.Length > 500 || creators.Length > 50 || creators.Any(c => c.Length > 200) || rights?.Length > 2000 || headline?.Length > 500 || title?.Length > 500 || description?.Length > 10_000 || keywords.Length > 100 || keywords.Any(k => k.Length > 200) || review.Provenance.Length > 200)
            throw new InventoryPolicyException("Review text exceeds the supported field limits.");
        using var check = Command(t, """
                SELECT i.binding FROM occurrences i JOIN sources s ON s.id=i.source_id WHERE i.id=@photo AND i.revision=@revision AND i.binding=s.binding AND i.last_job>=s.authoritative_job
                AND COALESCE((SELECT MAX(id) FROM description_reviews WHERE occurrence=i.id),0)=@version
                """, ("photo", Id(review.Photograph)), ("revision", review.Revision), ("version", review.Version));
        if (check.ExecuteScalar() is not long binding) throw new InventoryPolicyException("Photograph or review has changed. Refresh before saving.");
        using var add = Command(t, "INSERT INTO description_reviews(occurrence,revision,binding,title,description,keywords,provenance,rejected,created_at,rights,headline,creators,credit) VALUES(@photo,@revision,@binding,@title,@description,@keywords,@provenance,@rejected,@now,@rights,@headline,@creators,@credit) RETURNING id",
                ("photo", Id(review.Photograph)), ("revision", review.Revision), ("binding", binding), ("title", title), ("description", description), ("keywords", JsonSerializer.Serialize(keywords)), ("provenance", review.Provenance), ("rejected", review.Rejected), ("now", Now()), ("rights", rights), ("headline", headline), ("creators", JsonSerializer.Serialize(creators)), ("credit", credit));
        return review with { Version = (long)add.ExecuteScalar()!, Title = title, Description = description, Keywords = keywords, Rights = rights, Headline = headline, Creators = creators, Credit = credit, ReviewedAt = Time(Now()) };
    }

    public (StorageSource Source, MetadataTarget Target) OperationTarget(Guid photograph)
    {
        using var c = Open(); using var t = c.BeginTransaction(deferred: true);
        using var q = Command(t, "SELECT i.row_id,i.source_id,i.relative_path,i.file_name,i.format,i.size,i.created_ticks,i.modified_ticks,i.attributes,i.revision FROM occurrences i JOIN sources s ON s.id=i.source_id WHERE i.id=@photo AND i.binding=s.binding AND i.last_job>=s.authoritative_job", ("photo", Id(photograph)));
        Guid source; MetadataTarget target;
        using (var r = q.ExecuteReader())
        {
            if (!r.Read()) throw new InventoryPolicyException("Photograph is missing or belongs to a previous binding.");
            source = Guid.Parse(r.GetString(1)); target = new(r.GetInt64(0), photograph, r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt64(5), r.IsDBNull(6) ? null : Utc(r.GetInt64(6)), Utc(r.GetInt64(7)), (FileAttributes)r.GetInt32(8), r.GetInt64(9), false, null, null, null, null);
        }
        return (ReadSource(c, t, source), target);
    }

    public (IReadOnlyList<string> Places, IReadOnlyList<string> Albums) PhotoCollections(Guid photo)
    {
        using var c = Open();
        using var q = Command(c, $"""
            SELECT 0,p.name {AssociationJoins}
            WHERE i.id=@photo AND p.archived=0 AND ({AssociationStateSql})=1 AND NOT ({AssociationReview})
            UNION ALL
            SELECT 1,a.name FROM album_members am JOIN virtual_albums a ON a.id=am.album_id
            JOIN occurrences i ON i.id=am.occurrence JOIN sources s ON s.id=i.source_id
            WHERE i.id=@photo AND am.revision=i.revision AND am.binding=i.binding
              AND i.binding=s.binding AND i.last_job>=s.authoritative_job
            ORDER BY 1,2
            """, ("photo", Id(photo)));
        using var reader = q.ExecuteReader();
        var places = new List<string>();
        var albums = new List<string>();
        while (reader.Read()) (reader.GetInt32(0) == 0 ? places : albums).Add(reader.GetString(1));
        return (places, albums);
    }

    public bool NeedsRecoveryAttention()
    {
        using var c = Open();
        using var q = Command(c, "SELECT EXISTS(SELECT 1 FROM archive_operations WHERE state IN (2,3,6))");
        return (long)q.ExecuteScalar()! != 0;
    }

    public IReadOnlyList<string> ConfirmedEventNames(Guid photo)
    {
        using var c = Open(); using var t = c.BeginTransaction(deferred: true); return ConfirmedEventNames(t, photo);
    }
    private static IReadOnlyList<string> ConfirmedEventNames(SqliteTransaction t, Guid photo)
    {
        using var q = Command(t, """
            SELECT DISTINCT e.name FROM event_members em JOIN archive_events e ON e.id=em.event_id JOIN occurrences i ON i.id=em.occurrence JOIN sources s ON s.id=i.source_id
            WHERE em.occurrence=@photo AND em.decision=1 AND e.confirmed=1 AND e.archived=0 AND em.binding=i.binding AND em.revision=i.revision AND i.binding=s.binding AND i.last_job>=s.authoritative_job ORDER BY e.name
            """, ("photo", Id(photo))); using var r = q.ExecuteReader(); var list = new List<string>(); while (r.Read()) list.Add(r.GetString(0)); return list;
    }

    internal void SaveOperation(ArchiveOperationPlan plan, IReadOnlyList<ArchiveOperationStep> steps) => Write(t =>
    {
        using var add = Command(t, "INSERT INTO archive_operations VALUES(@id,@plan,0,NULL,@now,@now)", ("id", Id(plan.Id)), ("plan", JsonSerializer.Serialize(plan)), ("now", Now())); add.ExecuteNonQuery();
        foreach (var step in steps)
        {
            using var q = Command(t, "INSERT INTO archive_operation_steps VALUES(@id,@step,@role,@dest,@digest,NULL,NULL,0)", ("id", Id(plan.Id)), ("step", step.Index), ("role", step.Role), ("dest", step.Destination), ("digest", step.Digest)); q.ExecuteNonQuery();
        }
        return true;
    });

    internal string? OperationMetadataKey(Guid photograph)
    {
        using var c = Open(); using var t = c.BeginTransaction(deferred: true); return OperationMetadataKey(t, photograph);
    }
    private static string? OperationMetadataKey(SqliteTransaction t, Guid photograph)
    {
        using var q = Command(t, """
            SELECT r.record_json FROM metadata_current m JOIN metadata_runs r ON r.id=m.run_id JOIN occurrences i ON i.id=m.occurrence_id JOIN sources s ON s.id=i.source_id
            WHERE i.id=@photo AND m.status IN(1,2) AND m.revision=i.revision AND i.binding=s.binding AND i.last_job>=s.authoritative_job
            """, ("photo", Id(photograph)));
        return q.ExecuteScalar() is string json ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json))) : null;
    }
    internal void ValidatePendingOperation(ArchiveOperationRecord record)
    {
        using var c = Open();
        using var t = c.BeginTransaction(deferred: true);
        ValidateOperationFence(t, record.Plan, record.State);
    }

    private static void ValidateOperationFence(SqliteTransaction t, ArchiveOperationPlan plan, ArchiveOperationState state = ArchiveOperationState.Running)
    {
        using var check = Command(t, """
            SELECT 1 FROM occurrences i JOIN sources s ON s.id=i.source_id JOIN archive_operations op ON op.id=@operation
            WHERE i.id=@photo AND i.revision=@revision AND i.binding=@binding AND i.binding=s.binding AND i.source_id=@source AND s.bound_path=@path AND i.last_job>=s.authoritative_job AND op.state=@state
            """, ("state", (int)state), ("operation", Id(plan.Id)), ("photo", Id(plan.Photograph)), ("revision", plan.Revision), ("binding", plan.Binding), ("source", Id(plan.Source)), ("path", plan.Original.Path));
        if (check.ExecuteScalar() is null) throw new InventoryPolicyException("The approved operation or photograph changed.");
        CheckOtherMutation(t, plan.Source, plan.Id);
        if (plan.Kind is ArchiveOperationKind.EmbeddedJpegReplace or ArchiveOperationKind.Relocate) CheckMutationJobs(t, plan.Source);
        if (plan.Kind is ArchiveOperationKind.Copy or ArchiveOperationKind.Relocate) return;
        using var review = Command(t, "SELECT 1 FROM description_reviews WHERE id=@id AND occurrence=@photo AND revision=@revision AND binding=@binding AND rejected=0 AND id=(SELECT MAX(id) FROM description_reviews WHERE occurrence=@photo)", ("id", plan.ReviewVersion), ("photo", Id(plan.Photograph)), ("revision", plan.Revision), ("binding", plan.Binding));
        if (review.ExecuteScalar() is null || OperationMetadataKey(t, plan.Photograph) != plan.MetadataKey ||
            plan.PublishedPeople.Count > 0 && !plan.PublishedPeople.SequenceEqual(ConfirmedPeople(t, plan.Photograph).Select(p => p.Name).Distinct().Order()) ||
            plan.PublishedEvents.Count > 0 && !plan.PublishedEvents.SequenceEqual(ConfirmedEventNames(t, plan.Photograph)))
            throw new InventoryPolicyException("Reviewed or observed metadata changed after approval. Prepare a fresh plan.");
        using var active = Command(t, "SELECT 1 FROM jobs WHERE source_id=@source AND kind IN(0,1) AND state<4 AND (@mutation=0 OR state=1)", ("source", Id(plan.Source)), ("mutation", plan.Kind == ArchiveOperationKind.EmbeddedJpegReplace));
        if (active.ExecuteScalar() is not null) throw new InventoryPolicyException("Finish active inventory or metadata processing before publishing the approved metadata.");
    }
    internal void PublishOperationFile(ArchiveOperationPlan plan, Action publish) => Write(t =>
    {
        ValidateOperationFence(t, plan); publish(); return true;
    });
    internal void CompleteArchiveOperation(ArchiveOperationPlan plan) => Write(t =>
    {
        ValidateOperationFence(t, plan);
        using var unfinished = Command(t, "SELECT 1 FROM archive_operation_steps WHERE operation=@id AND complete=0", ("id", Id(plan.Id)));
        if (unfinished.ExecuteScalar() is not null) throw new InventoryPolicyException("Operation contains unverified outputs.");
        if (plan.Kind == ArchiveOperationKind.Sidecar)
        {
            using var queue = Command(t, """
                UPDATE metadata_current SET status=4,issue='PublishedSidecarNeedsReindex' WHERE occurrence_id=@photo;
                INSERT INTO jobs(source_id,binding,state,created_at,kind,metadata_cursor,metadata_upper,metadata_force)
                    SELECT source_id,binding,0,@now,1,row_id-1,row_id,1 FROM occurrences WHERE id=@photo;
                """, ("photo", Id(plan.Photograph)), ("now", Now())); queue.ExecuteNonQuery();
        }
        using var done = Command(t, "UPDATE archive_operations SET state=4,issue=NULL,updated_at=@now WHERE id=@id;INSERT INTO archive_operation_history(operation,state,issue,created_at) VALUES(@id,4,NULL,@now)", ("id", Id(plan.Id)), ("now", Now())); done.ExecuteNonQuery(); return true;
    });

    internal void RestoreOperationCompanion(ArchiveOperationPlan plan, Action restore) => Write(t =>
    {
        CheckOtherMutation(t, plan.Source, plan.Id);
        using var check = Command(t, """
            SELECT 1 FROM occurrences i JOIN sources s ON s.id=i.source_id JOIN archive_operations op ON op.id=@operation
            WHERE i.id=@photo AND i.revision=@revision AND i.binding=@binding AND i.binding=s.binding AND i.source_id=@source AND s.bound_path=@path
            AND i.last_job>=s.authoritative_job AND op.state IN(2,3) AND NOT EXISTS(SELECT 1 FROM jobs WHERE source_id=@source AND kind IN(0,1) AND state<4)
            """, ("operation", Id(plan.Id)), ("photo", Id(plan.Photograph)), ("revision", plan.Revision), ("binding", plan.Binding), ("source", Id(plan.Source)), ("path", plan.Original.Path));
        if (check.ExecuteScalar() is null) throw new InventoryPolicyException("Source or operation changed. Resolve active jobs and review recovery evidence.");
        restore();
        using var done = Command(t, "UPDATE archive_operations SET state=5,issue='Original companion restored',updated_at=@now WHERE id=@id;INSERT INTO archive_operation_history(operation,state,issue,created_at) VALUES(@id,5,'Original companion restored',@now)", ("now", Now()), ("id", Id(plan.Id))); done.ExecuteNonQuery(); return true;
    });

    public ArchiveOperationRecord ReadOperation(Guid id)
    {
        using var c = Open(); using var q = Command(c, "SELECT plan,state,issue FROM archive_operations WHERE id=@id", ("id", Id(id))); using var r = q.ExecuteReader();
        if (!r.Read()) throw new InventoryPolicyException("Operation plan is unavailable."); return new(JsonSerializer.Deserialize<ArchiveOperationPlan>(r.GetString(0))!, (ArchiveOperationState)r.GetInt32(1), Text(r, 2));
    }
    public IReadOnlyList<ArchiveOperationRecord> ArchiveOperations(int offset = 0)
    {
        using var c = Open();
        using var q = Command(c, """
            SELECT plan,state,issue FROM archive_operations
            ORDER BY CASE WHEN state IN(2,3,6) THEN 0 WHEN state=1 THEN 1 WHEN state=0 THEN 2 WHEN state=7 THEN 4 ELSE 3 END,
            created_at DESC, rowid DESC LIMIT 100 OFFSET @offset
            """, ("offset", offset));
        using var r = q.ExecuteReader(); var result = new List<ArchiveOperationRecord>();
        while (r.Read()) result.Add(new(JsonSerializer.Deserialize<ArchiveOperationPlan>(r.GetString(0))!, (ArchiveOperationState)r.GetInt32(1), Text(r, 2))); return result;
    }
    public IReadOnlyList<ArchiveOperationStep> OperationSteps(Guid id)
    {
        using var c = Open(); using var q = Command(c, "SELECT step,role,destination,digest,stage,complete,stage_identity FROM archive_operation_steps WHERE operation=@id ORDER BY step", ("id", Id(id))); using var r = q.ExecuteReader(); var result = new List<ArchiveOperationStep>();
        while (r.Read()) result.Add(new(r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetString(3), Text(r, 4), r.GetBoolean(5), Text(r, 6))); return result;
    }
    public void ApproveOperation(Guid id) => ChangeOperation(id, ArchiveOperationState.Approved, null, ArchiveOperationState.Draft);
    public void DismissDraft(Guid id) => ChangeOperation(id, ArchiveOperationState.Dismissed, null, ArchiveOperationState.Draft);
    internal void ChangeOperation(Guid id, ArchiveOperationState state, string? issue, params ArchiveOperationState[] allowed) => Write(t =>
    {
        using var read = Command(t, "SELECT state FROM archive_operations WHERE id=@id", ("id", Id(id)));
        if (read.ExecuteScalar() is not long current || !allowed.Contains((ArchiveOperationState)current)) throw new InventoryPolicyException("Operation state changed. Review the saved plan again.");
        if (state == ArchiveOperationState.Dismissed)
        {
            using var evidence = Command(t, """
                SELECT 1 FROM archive_operation_history WHERE operation=@id AND state<>0
                UNION ALL SELECT 1 FROM archive_operation_steps WHERE operation=@id
                    AND (stage IS NOT NULL OR stage_identity IS NOT NULL OR complete<>0)
                """, ("id", Id(id)));
            if (evidence.ExecuteScalar() is not null)
                throw new InventoryPolicyException("This plan has execution evidence. Check recovery before continuing.");
        }
        using var q = Command(t, "UPDATE archive_operations SET state=@state,issue=@issue,updated_at=@now WHERE id=@id;INSERT INTO archive_operation_history(operation,state,issue,created_at) VALUES(@id,@state,@issue,@now)", ("id", Id(id)), ("state", (int)state), ("issue", issue), ("now", Now())); q.ExecuteNonQuery(); return true;
    });
    internal void JournalStage(Guid id, int step, string stage) => Write(t =>
    {
        using var q = Command(t, "UPDATE archive_operation_steps SET stage=@stage,stage_identity=NULL WHERE operation=@id AND step=@step AND complete=0", ("stage", stage), ("id", Id(id)), ("step", step)); if (q.ExecuteNonQuery() != 1) throw new InventoryPolicyException("Operation step changed."); return true;
    });
    internal void JournalReady(Guid id, int step, string identity) => Write(t =>
    {
        using var q = Command(t, "UPDATE archive_operation_steps SET stage_identity=@identity WHERE operation=@id AND step=@step AND complete=0 AND stage IS NOT NULL", ("identity", identity), ("id", Id(id)), ("step", step)); if (q.ExecuteNonQuery() != 1) throw new InventoryPolicyException("Operation stage changed."); return true;
    });
    internal void JournalVerified(Guid id, int step) => Write(t =>
    {
        using var q = Command(t, "UPDATE archive_operation_steps SET complete=1 WHERE operation=@id AND step=@step", ("id", Id(id)), ("step", step)); if (q.ExecuteNonQuery() != 1) throw new InventoryPolicyException("Operation step changed."); return true;
    });
}
