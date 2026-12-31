using System.Text.Json;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Faces;
namespace PhotoArchive.Infrastructure.Inventory;
public sealed partial class SqliteCatalogue
{
    private const string FaceCurrentSql="fr.revision=i.revision AND i.binding=s.binding AND i.last_job>=s.authoritative_job AND fr.profile=(SELECT profile FROM face_settings WHERE id=1)";
    private const string FaceStatusSql="CASE WHEN fr.id IS NULL THEN 5 WHEN NOT ("+FaceCurrentSql+") THEN 4 ELSE fr.status END";
    public (DescriptionScope Scope, FaceProfile Profile, BinaryTarget? Target) NextFace(ScanLease lease)
    {
        using var connection = Open();
        using var command = Command(connection, "SELECT configuration,profile,cursor FROM face_jobs WHERE job_id=@job", ("job", lease.JobId));
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new ArchiveReadException("FaceConfigurationMissing");
        var scope = JsonSerializer.Deserialize<DescriptionScope>(reader.GetString(0))!;
        var profile = JsonSerializer.Deserialize<FaceProfile>(reader.GetString(1))!;
        return (scope, profile, DescriptionTargets(lease.Source.Id, scope, reader.GetInt64(2), firstOnly: true, job: lease.JobId).FirstOrDefault());
    }

    public FaceResult? ReusableFace(FaceProfile profile, string inputIdentity)
    {
        using var connection = Open();
        using var command = Command(connection, """
            SELECT result FROM face_runs WHERE profile=@profile AND input_identity=@input AND status IN (0,1)
            ORDER BY id DESC LIMIT 1
            """, ("profile", profile.Key), ("input", inputIdentity));
        return command.ExecuteScalar() is string result ? JsonSerializer.Deserialize<FaceResult>(result) : null;
    }

    public bool SaveFace(ScanLease lease, BinaryTarget target, FaceProfile profile, string inputIdentity,
        FaceResult result, bool reused)
    {
        profile.Validate(); FaceValidation.Validate(result,profile.MaximumFaces);
        return WithLease(lease, (transaction, _) =>
        {
            using var cursor = Command(transaction, "SELECT cursor FROM face_jobs WHERE job_id=@job AND profile=@profile",
                ("job", lease.JobId), ("profile", profile.Key));
            if (cursor.ExecuteScalar() is not long row) throw new ArchiveReadException("FaceConfigurationChanged");
            if (row >= target.Row) return;
            using var verify = CreateTargetValidator(transaction, lease);
            if (!ValidateBinaryTarget(verify, target)) throw new ArchiveReadException("FaceInputChanged", true);
            if (reused && !target.Force)
            {
                using var existing = Command(transaction, "SELECT 1 FROM face_current fc JOIN face_runs fr ON fr.id=fc.run_id WHERE fc.occurrence_id=@occurrence AND fr.revision=@revision AND fr.profile=@profile AND fr.input_identity=@input AND fr.result=@result",
                    ("occurrence", Id(target.OccurrenceId)), ("revision", target.Revision), ("profile", profile.Key), ("input", inputIdentity), ("result", JsonSerializer.Serialize(result)));
                if (existing.ExecuteScalar() is not null)
                {
                    using var reuse = Command(transaction, "UPDATE face_jobs SET cursor=@row WHERE job_id=@job;UPDATE jobs SET skipped=skipped+1 WHERE id=@job", ("row", target.Row), ("job", lease.JobId)); reuse.ExecuteNonQuery(); return;
                }
            }
            using var insert = Command(transaction, """
                INSERT INTO face_runs(job_id,occurrence_id,revision,profile,input_identity,result,status,created_at)
                VALUES(@job,@occurrence,@revision,@profile,@input,@result,@status,@now) RETURNING id
                """, ("job", lease.JobId), ("occurrence", Id(target.OccurrenceId)), ("revision", target.Revision),
                ("profile", profile.Key), ("input", inputIdentity), ("result", JsonSerializer.Serialize(result)), ("status", (int)result.Status), ("now", Now()));
                var run = (long)insert.ExecuteScalar()!;
            foreach(var face in result.Faces)
            {
                using var detection=Command(transaction,"INSERT INTO face_detections(run_id,detection_id,record_json) VALUES(@run,@id,@json)",("run",run),("id",face.Id),("json",JsonSerializer.Serialize(face)));
                detection.ExecuteNonQuery();
            }
            using var current = Command(transaction, """
                INSERT INTO face_current VALUES(@occurrence,@run) ON CONFLICT(occurrence_id) DO UPDATE SET run_id=excluded.run_id;
                UPDATE face_jobs SET cursor=@row WHERE job_id=@job;
                    UPDATE jobs SET candidates=candidates+@success,skipped=skipped+@reused,errors=errors+@failed,visual_unsupported=visual_unsupported+@unsupported,
                    partial=MAX(partial,@failed,@unsupported),last_error=CASE WHEN @failed+@unsupported>0 THEN @issue ELSE last_error END WHERE id=@job;
                """, ("occurrence", Id(target.OccurrenceId)), ("run", run), ("row", target.Row), ("job", lease.JobId),
                ("success", result.Status is FaceStatus.Complete or FaceStatus.NoFaces && !reused ? 1 : 0),
                ("reused", reused ? 1 : 0), ("failed", result.Status == FaceStatus.Failed ? 1 : 0),("unsupported",result.Status==FaceStatus.Unsupported?1:0),
                ("issue", result.Issue));
            current.ExecuteNonQuery();
        });
    }

    public FaceRecord? ReadFace(Guid occurrence)
    {
        using var connection = Open();
        using var command = Command(connection, """
            SELECT r.revision,r.revision=i.revision AND i.binding=s.binding AND i.last_job>=s.authoritative_job AND r.profile=(SELECT profile FROM face_settings WHERE id=1),
                r.profile,r.input_identity,r.result,r.id,r.created_at FROM face_current c JOIN face_runs r ON r.id=c.run_id
            JOIN occurrences i ON i.id=c.occurrence_id JOIN sources s ON s.id=i.source_id WHERE i.id=@id
            """, ("id", Id(occurrence)));
        using var reader = command.ExecuteReader();
        return reader.Read() ? new(reader.GetInt64(5),reader.GetInt64(0), reader.GetBoolean(1), JsonSerializer.Deserialize<FaceProfile>(reader.GetString(2))!,
            reader.GetString(3), JsonSerializer.Deserialize<FaceResult>(reader.GetString(4))!,DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6))) : null;
    }

    public (Guid Source,string Path,long Revision,long Size,long Modified,long? Created,FileAttributes Attributes) FacePreviewTarget(Guid occurrence)
    {
        using var c=Open();using var q=Command(c,"SELECT source_id,relative_path,revision,size,modified_ticks,created_ticks,attributes FROM occurrences WHERE id=@id",("id",Id(occurrence)));using var r=q.ExecuteReader();
        if(!r.Read())throw new InventoryPolicyException("Photograph unavailable.");return (Guid.Parse(r.GetString(0)),r.GetString(1),r.GetInt64(2),r.GetInt64(3),r.GetInt64(4),r.IsDBNull(5)?null:r.GetInt64(5),(FileAttributes)r.GetInt32(6));
    }
}
