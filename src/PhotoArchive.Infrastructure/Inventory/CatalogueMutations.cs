using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Management;
using PhotoArchive.Application.Metadata;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue
{
    private static void CheckOtherMutation(SqliteTransaction transaction, Guid source, Guid? operation)
    {
        using var check = Command(transaction, """
            SELECT 1 FROM archive_operations op WHERE (replace(json_extract(op.plan,'$.Source'),'-','')=@source
                OR replace(json_extract(op.plan,'$.Relocation.DestinationSource'),'-','')=@source)
                AND (@operation IS NULL OR op.id<>@operation) AND json_extract(op.plan,'$.Kind') IN(3,4)
                AND (op.state IN(2,6) OR op.state=3 AND EXISTS(SELECT 1 FROM archive_operation_steps os
                    WHERE os.operation=op.id AND os.role IN('replace-image','relocate') AND os.stage_identity IS NOT NULL))
            """, ("source", Id(source)), ("operation", operation is { } id ? Id(id) : null));
        if (check.ExecuteScalar() is not null) throw new InventoryPolicyException("Recover the outstanding original-file operation for this archive first.");
    }

    private static void CheckMutationJobs(SqliteTransaction transaction, Guid source)
    {
        using var jobs = Command(transaction, """
            SELECT 1 FROM jobs j WHERE j.source_id=@source AND (j.state=1 OR j.state<4 AND j.kind IN(1,2)
                AND EXISTS(SELECT 1 FROM processing_scope ps WHERE ps.job_id=j.id))
            """, ("source", Id(source)));
        if (jobs.ExecuteScalar() is not null) throw new InventoryPolicyException("Finish active processing and finish or cancel scoped metadata or hashing jobs before changing original files.");
    }

    private static void CheckRelocationKey(SqliteTransaction transaction, Guid source, int binding, Guid photograph, string key)
    {
        using var check = Command(transaction, "SELECT 1 FROM occurrences WHERE source_id=@source AND binding=@binding AND path_key=@key AND id<>@photo",
            ("source", Id(source)), ("binding", binding), ("key", key), ("photo", Id(photograph)));
        if (check.ExecuteScalar() is not null) throw new InventoryPolicyException("The destination conflicts with another catalogue occurrence, including historical occurrences.");
    }

    internal void CheckRelocationKey(Guid source, int binding, Guid photograph, string key)
    {
        using var c = Open(); using var t = c.BeginTransaction(deferred: true);
        CheckRelocationKey(t, source, binding, photograph, key);
    }

    private static void CheckCrossSourceRelocation(SqliteTransaction transaction, Guid source, Guid destination, int binding)
    {
        using var check = Command(transaction, """
            SELECT COUNT(*) FROM sources s JOIN jobs j ON j.id=s.authoritative_job
            WHERE s.id IN(@source,@destination) AND s.binding=@binding AND s.availability=0 AND s.review_required=0
            AND j.source_id=s.id AND j.binding=s.binding AND j.kind=0 AND j.state=4
            """, ("source", Id(source)), ("destination", Id(destination)), ("binding", binding));
        if ((long)check.ExecuteScalar()! != 2) throw new InventoryPolicyException("Both registered archives must have current successful inventories and matching available bindings before relocation.");
    }

    internal void CheckCrossSourceRelocation(Guid source, Guid destination, int binding)
    {
        using var c = Open(); using var t = c.BeginTransaction(deferred: true);
        CheckCrossSourceRelocation(t, source, destination, binding);
    }

    private static void CheckCrossSourceFence(SqliteTransaction t, ArchiveOperationPlan plan)
    {
        if (plan.Relocation?.DestinationSource is not Guid destination) return;
        if (destination == plan.Source || plan.Relocation.DestinationBinding != plan.Binding)
            throw new InventoryPolicyException("The saved relocation binding profile is unsupported.");
        CheckCrossSourceRelocation(t, plan.Source, destination, plan.Binding);
        using var roots = Command(t, """
            SELECT COUNT(*) FROM sources WHERE binding=@binding AND (id=@source AND bound_path=@path AND identity=@identity
                OR id=@destination AND bound_path=@destinationPath AND identity=@destinationIdentity)
            """, ("source", Id(plan.Source)), ("path", plan.Original.Path), ("identity", plan.Original.Evidence.Identity),
            ("destination", Id(destination)), ("binding", plan.Binding), ("destinationPath", plan.Destination.Path), ("destinationIdentity", plan.Destination.Evidence.Identity));
        if ((long)roots.ExecuteScalar()! != 2) throw new InventoryPolicyException("A registered relocation archive binding changed after preview.");
        CheckOtherMutation(t, destination, plan.Id);
        CheckMutationJobs(t, destination);
    }

    internal void BeginMutation(ArchiveOperationPlan plan, bool restore) => Write(t =>
    {
        using var read = Command(t, "SELECT state FROM archive_operations WHERE id=@id", ("id", Id(plan.Id)));
        var state = (ArchiveOperationState)(long)read.ExecuteScalar()!;
        if (restore ? state is not (ArchiveOperationState.Running or ArchiveOperationState.Attention or ArchiveOperationState.Complete or ArchiveOperationState.Restoring)
                    : state is not (ArchiveOperationState.Approved or ArchiveOperationState.Attention or ArchiveOperationState.Running))
            throw new InventoryPolicyException("Review and approve the saved operation before executing or restoring it.");
        CheckOtherMutation(t, plan.Source, plan.Id);
        CheckMutationJobs(t, plan.Source);
        CheckCrossSourceFence(t, plan);
        var next = restore ? ArchiveOperationState.Restoring : ArchiveOperationState.Running;
        using var update = Command(t, "UPDATE archive_operations SET state=@state,issue=NULL,updated_at=@now WHERE id=@id; INSERT INTO archive_operation_history(operation,state,issue,created_at) VALUES(@id,@state,NULL,@now)",
            ("id", Id(plan.Id)), ("state", (int)next), ("now", Now()));
        update.ExecuteNonQuery();
        ValidateMutationFence(t, plan, restore);
        return true;
    });

    private static void ValidateMutationFence(SqliteTransaction t, ArchiveOperationPlan plan, bool restore)
    {
        if (!restore) ValidateOperationFence(t, plan);
        else
        {
            using var check = Command(t, """
                SELECT 1 FROM occurrences i JOIN sources s ON s.id=i.source_id JOIN archive_operations op ON op.id=@operation
                WHERE i.id=@photo AND i.revision=@revision AND i.binding=@binding AND i.binding=s.binding
                AND (i.source_id=@source AND s.bound_path=@path OR i.source_id=@destinationSource AND s.bound_path=@destinationRoot)
                AND i.last_job>=s.authoritative_job AND op.state=6
                """, ("operation", Id(plan.Id)), ("photo", Id(plan.Photograph)), ("revision", plan.Revision), ("binding", plan.Binding),
                ("source", Id(plan.Source)), ("path", plan.Original.Path), ("destinationSource", plan.Relocation?.DestinationSource is Guid destination ? Id(destination) : null), ("destinationRoot", plan.Destination.Path));
            if (check.ExecuteScalar() is null) throw new InventoryPolicyException("The restoration target or source binding changed.");
            CheckOtherMutation(t, plan.Source, plan.Id);
            CheckMutationJobs(t, plan.Source);
        }
        CheckCrossSourceFence(t, plan);
        using var location = Command(t, """
            SELECT 1 FROM occurrences WHERE id=@photo AND (source_id=@source AND relative_path=@old OR @restore=1 AND source_id=@destinationSource AND relative_path=@destination)
            """, ("photo", Id(plan.Photograph)), ("source", Id(plan.Source)), ("destinationSource", Id(plan.Relocation?.DestinationSource ?? plan.Source)),
            ("old", plan.Files[0].Source.Path), ("destination", plan.Files[0].Destination), ("restore", restore));
        if (location.ExecuteScalar() is null) throw new InventoryPolicyException("The catalogue pathname changed after the operation was planned.");
        if (restore)
        {
            using var later = Command(t, """
                SELECT 1 FROM archive_operations other JOIN archive_operation_history h ON h.operation=other.id
                WHERE other.id<>@id AND other.state=4 AND json_extract(other.plan,'$.Kind') IN(3,4)
                    AND replace(json_extract(other.plan,'$.Photograph'),'-','')=@photo AND h.state=4
                    AND h.id>(SELECT COALESCE(MAX(id),0) FROM archive_operation_history WHERE operation=@id AND state IN(2,4))
                """, ("photo", Id(plan.Photograph)), ("id", Id(plan.Id)));
            if (later.ExecuteScalar() is not null) throw new InventoryPolicyException("A later original-file operation completed for this photograph. Restore the later operation first or review recovery evidence.");
        }
        if (plan.Relocation is { } relocation)
            CheckRelocationKey(t, restore ? plan.Source : relocation.DestinationSource ?? plan.Source, plan.Binding, plan.Photograph, restore ? relocation.OriginalKey : relocation.DestinationKey);
    }

    internal void MutateOriginal(ArchiveOperationPlan plan, bool restore, Action action) => Write(t =>
    {
        ValidateMutationFence(t, plan, restore);
        action();
        return true;
    });

    internal void RecordPacketIntent(ArchiveOperationPlan plan, ArchiveOperationStep step) => Write(t =>
    {
        ValidateMutationFence(t, plan, false);
        using var record = Command(t, "UPDATE archive_operation_steps SET stage=@path,stage_identity=@identity,complete=1 WHERE operation=@operation AND step=@step AND role='write-intent' AND complete=0",
            ("operation", Id(plan.Id)), ("step", step.Index), ("path", plan.Files[0].Source.Path), ("identity", plan.Files[0].Source.Identity));
        if (record.ExecuteNonQuery() != 1) throw new InventoryPolicyException("The original write intent changed.");
        return true;
    });

    internal (bool Completed, bool WriteStarted) RestorationEvidence(Guid operation)
    {
        using var c = Open(); using var q = Command(c, """
            SELECT EXISTS(SELECT 1 FROM archive_operation_history WHERE operation=@id AND state=4),
                EXISTS(SELECT 1 FROM archive_operation_history WHERE operation=@id AND state=6 AND issue='RestorationWriteIntent')
            """, ("id", Id(operation)));
        using var r = q.ExecuteReader(); r.Read(); return (r.GetBoolean(0), r.GetBoolean(1));
    }

    internal void RecordRestorationIntent(ArchiveOperationPlan plan) => Write(t =>
    {
        ValidateMutationFence(t, plan, true);
        using var q = Command(t, "INSERT INTO archive_operation_history(operation,state,issue,created_at) VALUES(@id,6,'RestorationWriteIntent',@now)",
            ("id", Id(plan.Id)), ("now", Now())); q.ExecuteNonQuery(); return true;
    });

    internal void FinishMutation(ArchiveOperationPlan plan, bool restore, FileStamp observed) => Write(t =>
    {
        ValidateMutationFence(t, plan, restore);
        if (!restore)
        {
            using var unfinished = Command(t, "SELECT 1 FROM archive_operation_steps WHERE operation=@id AND complete=0", ("id", Id(plan.Id)));
            if (unfinished.ExecuteScalar() is not null) throw new InventoryPolicyException("Operation contains unverified outputs.");
        }
        // A proven byte-preserving move or a same-pixel JPEG packet update preserves the occurrence and its human decisions.
        var key = plan.Relocation is { } relocation ? (restore ? relocation.OriginalKey : relocation.DestinationKey) : null;
        if (plan.Relocation?.DestinationSource is Guid destination)
        {
            var finalSource = restore ? plan.Source : destination;
            // The authoritative inventory job is the destination's availability watermark. The operation journal records the actual relocation observation.
            // Preserve the occurrence's revision and private binding-linked decisions; source-scoped context becomes stale.
            using var transfer = Command(t, """
                UPDATE sources SET temporal_generation=temporal_generation+1 WHERE id=(SELECT source_id FROM occurrences WHERE id=@photo AND source_id<>@destination);
                UPDATE occurrences SET source_id=@destination,last_job=(SELECT authoritative_job FROM sources WHERE id=@destination),last_seen=@now
                    WHERE id=@photo AND source_id<>@destination;
                """, ("photo", Id(plan.Photograph)), ("destination", Id(finalSource)), ("now", Now()));
            transfer.ExecuteNonQuery();
        }
        using var update = Command(t, """
            UPDATE occurrences SET path_key=COALESCE(@key,path_key),relative_path=@path,file_name=@name,
                size=@size,created_ticks=@created,modified_ticks=@modified,attributes=@attrs WHERE id=@photo;
            UPDATE metadata_current SET status=4,issue='OriginalOperationNeedsReindex' WHERE occurrence_id=@photo;
            INSERT OR IGNORE INTO jobs(source_id,binding,state,created_at,kind,metadata_cursor,metadata_upper,metadata_force)
                SELECT source_id,binding,0,@now,1,row_id-1,row_id,1 FROM occurrences WHERE id=@photo;
            UPDATE jobs SET metadata_cursor=MIN(metadata_cursor,(SELECT row_id-1 FROM occurrences WHERE id=@photo)),
                metadata_upper=MAX(metadata_upper,(SELECT row_id FROM occurrences WHERE id=@photo)),metadata_force=1
                WHERE kind=1 AND state<4 AND source_id=(SELECT source_id FROM occurrences WHERE id=@photo);
            """, ("key", key), ("path", observed.Path), ("name", Path.GetFileName(observed.Path)), ("size", observed.Size),
            ("created", observed.CreatedTicks), ("modified", observed.ModifiedTicks), ("attrs", (int)observed.Attributes), ("photo", Id(plan.Photograph)), ("now", Now()));
        update.ExecuteNonQuery();
        if (plan.Kind == ArchiveOperationKind.EmbeddedJpegReplace)
        {
            using var binary = Command(t, """
                DELETE FROM binary_current WHERE occurrence_id=@photo;
                INSERT INTO original_content_fences(occurrence,revision,digest,physical_identity,operation) VALUES(@photo,@revision,@digest,@identity,@operation)
                    ON CONFLICT(occurrence) DO UPDATE SET revision=excluded.revision,digest=excluded.digest,physical_identity=excluded.physical_identity,operation=excluded.operation;
                INSERT OR IGNORE INTO jobs(source_id,binding,state,created_at,kind,binary_cursor,binary_upper,binary_force) SELECT source_id,binding,0,@now,2,row_id-1,row_id,1 FROM occurrences WHERE id=@photo;
                UPDATE jobs SET binary_cursor=MIN(binary_cursor,(SELECT row_id-1 FROM occurrences WHERE id=@photo)),
                    binary_upper=MAX(binary_upper,(SELECT row_id FROM occurrences WHERE id=@photo)),binary_force=1
                    WHERE kind=2 AND state<4 AND source_id=(SELECT source_id FROM occurrences WHERE id=@photo);
                """,
                ("photo", Id(plan.Photograph)), ("now", Now()), ("revision", plan.Revision), ("identity", BinaryIdentity.WindowsBinaryFiles.VolumeIdentity(plan.Original.Evidence) + "/" + observed.Identity), ("operation", Id(plan.Id)),
                ("digest", Convert.FromHexString(restore ? plan.Files[0].Digest : plan.EmbeddedJpeg!.OutputDigest)));
            binary.ExecuteNonQuery();
        }
        var state = restore ? ArchiveOperationState.RolledBack : ArchiveOperationState.Complete;
        using var done = Command(t, "UPDATE archive_operations SET state=@state,issue=NULL,updated_at=@now WHERE id=@id; INSERT INTO archive_operation_history(operation,state,issue,created_at) VALUES(@id,@state,NULL,@now)",
            ("id", Id(plan.Id)), ("state", (int)state), ("now", Now()));
        done.ExecuteNonQuery();
        return true;
    });
}
