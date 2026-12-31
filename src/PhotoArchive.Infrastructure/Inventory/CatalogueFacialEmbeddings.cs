using System.Runtime.CompilerServices;
using System.Text.Json;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Semantics;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue : IFacialSimilarityStore
{
    private const string FacialCurrentSql="er.revision=i.revision AND i.binding=s.binding AND i.last_job>=s.authoritative_job AND er.profile=(SELECT profile FROM facial_settings WHERE id=1) AND COALESCE(er.detection_run,0)=COALESCE(fc.run_id,0) AND (er.status=3 OR ("+FaceCurrentSql+"))";
    private const string FacialStatusSql="CASE WHEN er.id IS NULL THEN 7 WHEN NOT COALESCE(("+FacialCurrentSql+"),0) THEN 6 ELSE er.status END";
    public (DescriptionScope Scope,FacialProfile Profile,BinaryTarget? Target) NextFacial(ScanLease lease)
    {
        using var c=Open();using var q=Command(c,"SELECT configuration,profile,cursor FROM facial_jobs WHERE job_id=@job",("job",lease.JobId));using var r=q.ExecuteReader();if(!r.Read())throw new ArchiveReadException("FacialConfigurationMissing");
        var scope=JsonSerializer.Deserialize<DescriptionScope>(r.GetString(0))!;return(scope,JsonSerializer.Deserialize<FacialProfile>(r.GetString(1))!,DescriptionTargets(lease.Source.Id,scope,r.GetInt64(2),firstOnly:true).FirstOrDefault());
    }
    public float[]? ReusableFacial(FacialProfile profile,string input)
    {
        using var c=Open();using var q=Command(c,"SELECT ev.vector FROM facial_vectors ev JOIN facial_runs er ON er.id=ev.run_id WHERE er.profile=@profile AND ev.input_identity=@input AND ev.status=0 ORDER BY ev.id DESC LIMIT 1",("profile",profile.Key),("input",input));
        if(q.ExecuteScalar() is not byte[] bytes)return null;var vector=FacialSimilarity.Decode(bytes,profile.Dimensions);FacialSimilarity.ValidateVector(vector,profile.Dimensions);return vector;
    }
    public bool SaveFacial(ScanLease lease,BinaryTarget target,FacialProfile profile,long detectionRun,FacialStatus status,IReadOnlyList<FacialResult> faces,string? issue,int reused)
    {
        profile.Validate();if(faces.Count>256||faces.Select(f=>f.DetectionId).Distinct(StringComparer.Ordinal).Count()!=faces.Count||status is FacialStatus.Stale or FacialStatus.Pending)throw new ArgumentException("Invalid facial results.");
        if(faces.Any(f=>f.Status is not(FacialStatus.Complete or FacialStatus.Unsuitable or FacialStatus.Failed))||
            status==FacialStatus.Complete&&!faces.Any(f=>f.Status==FacialStatus.Complete)||
            status==FacialStatus.Unsuitable&&(faces.Count==0||faces.Any(f=>f.Status!=FacialStatus.Unsuitable))||
            status==FacialStatus.Failed&&!faces.Any(f=>f.Status==FacialStatus.Failed)||
            status is FacialStatus.NoFaces or FacialStatus.MissingDetections or FacialStatus.Unsupported&&faces.Count!=0)throw new ArgumentException("Inconsistent facial outcomes.");
        foreach(var face in faces){if(face.Status==FacialStatus.Complete){if(face.Vector is null)throw new ArgumentException("Missing facial vector.");FacialSimilarity.ValidateVector(face.Vector,profile.Dimensions);}else if(face.Vector is not null)throw new ArgumentException("Unexpected facial vector.");}
        return WithLease(lease,(transaction,_)=>{
            using var cursor=Command(transaction,"SELECT cursor FROM facial_jobs WHERE job_id=@job AND profile=@profile",("job",lease.JobId),("profile",profile.Key));if(cursor.ExecuteScalar() is not long row)throw new ArchiveReadException("FacialConfigurationChanged");if(row>=target.Row)return;
            using var verify=CreateTargetValidator(transaction,lease);if(!ValidateBinaryTarget(verify,target))throw new ArchiveReadException("FacialInputChanged",true);
            using var currentFace=Command(transaction,"SELECT COALESCE((SELECT run_id FROM face_current WHERE occurrence_id=@occurrence),0)",("occurrence",Id(target.OccurrenceId)));if((long)currentFace.ExecuteScalar()! !=detectionRun)throw new ArchiveReadException("FacialDetectionsChanged",true);
            if (!target.Force && reused == faces.Count(f => f.Status == FacialStatus.Complete) &&
                status is FacialStatus.Complete or FacialStatus.NoFaces or FacialStatus.Unsuitable && !faces.Any(f => f.Status == FacialStatus.Failed))
            {
                using var existing = Command(transaction, "SELECT 1 FROM facial_current ec JOIN facial_runs er ON er.id=ec.run_id WHERE ec.occurrence_id=@occurrence AND er.revision=@revision AND er.profile=@profile AND COALESCE(er.detection_run,0)=@detection AND er.status=@status AND er.results=@results",
                    ("occurrence", Id(target.OccurrenceId)), ("revision", target.Revision), ("profile", profile.Key), ("detection", detectionRun), ("status", (int)status), ("results", JsonSerializer.Serialize(faces)));
                if (existing.ExecuteScalar() is not null)
                {
                    using var reuse = Command(transaction, "UPDATE facial_jobs SET cursor=@row WHERE job_id=@job;UPDATE jobs SET skipped=skipped+1,partial=MAX(partial,@warning) WHERE id=@job", ("row", target.Row), ("job", lease.JobId), ("warning", faces.Any(f => f.Status == FacialStatus.Unsuitable) ? 1 : 0)); reuse.ExecuteNonQuery(); return;
                }
            }
            using var add=Command(transaction,"INSERT INTO facial_runs(job_id,occurrence_id,revision,detection_run,profile,status,results,issue,created_at) VALUES(@job,@occurrence,@revision,@detection,@profile,@status,@results,@issue,@now) RETURNING id",("job",lease.JobId),("occurrence",Id(target.OccurrenceId)),("revision",target.Revision),("detection",detectionRun==0?null:(object)detectionRun),("profile",profile.Key),("status",(int)status),("results",JsonSerializer.Serialize(faces)),("issue",issue),("now",Now()));var run=(long)add.ExecuteScalar()!;
            foreach(var face in faces){using var vector=Command(transaction,"INSERT INTO facial_vectors(run_id,face_id,input_identity,status,dimensions,representation,vector) SELECT @run,id,@input,@status,@dimensions,@representation,@vector FROM face_detections WHERE run_id=@detection AND detection_id=@face",("run",run),("input",face.InputIdentity),("status",(int)face.Status),("dimensions",profile.Dimensions),("representation",profile.Representation),("vector",face.Vector is null?null:SemanticVectors.Encode(face.Vector)),("detection",detectionRun),("face",face.DetectionId));if(vector.ExecuteNonQuery()!=1)throw new ArchiveReadException("FacialDetectionsChanged",true);}
            var failed = status == FacialStatus.Failed || faces.Any(f => f.Status == FacialStatus.Failed);
            var excluded = !failed && (status is FacialStatus.Unsupported or FacialStatus.Unsuitable or FacialStatus.MissingDetections);
            var warning = excluded || faces.Any(f => f.Status == FacialStatus.Unsuitable);
            var cached = !failed && !excluded && reused > 0 && reused == faces.Count;
            using var update = Command(transaction, """
                INSERT INTO facial_current VALUES(@occurrence,@run) ON CONFLICT(occurrence_id) DO UPDATE SET run_id=excluded.run_id;
                UPDATE facial_jobs SET cursor=@row WHERE job_id=@job;
                UPDATE jobs SET candidates=candidates+@success,skipped=skipped+@reused,errors=errors+@failed,
                    visual_unsupported=visual_unsupported+@excluded,partial=MAX(partial,@failed,@warning),
                    last_error=CASE WHEN @failed+@warning>0 THEN @issue ELSE last_error END WHERE id=@job
                """, ("occurrence", Id(target.OccurrenceId)), ("run", run), ("row", target.Row), ("job", lease.JobId),
                ("success", !failed && !excluded && !cached ? 1 : 0), ("reused", cached ? 1 : 0),
                ("failed", failed ? 1 : 0), ("excluded", excluded ? 1 : 0), ("warning", warning ? 1 : 0), ("issue", issue));
            update.ExecuteNonQuery();
        });
    }
    public FacialRecord? ReadFacial(Guid occurrence)
    {
        using var c=Open();using var q=Command(c,$"SELECT er.id,COALESCE(er.detection_run,0),er.revision,COALESCE(({FacialCurrentSql}),0),er.profile,er.status,er.results,er.issue,er.created_at FROM facial_current ec JOIN facial_runs er ON er.id=ec.run_id JOIN occurrences i ON i.id=ec.occurrence_id JOIN sources s ON s.id=i.source_id LEFT JOIN face_current fc ON fc.occurrence_id=i.id LEFT JOIN face_runs fr ON fr.id=fc.run_id WHERE i.id=@id",("id",Id(occurrence)));using var r=q.ExecuteReader();return r.Read()?new(r.GetInt64(0),r.GetInt64(1),r.GetInt64(2),r.GetBoolean(3),JsonSerializer.Deserialize<FacialProfile>(r.GetString(4))!,(FacialStatus)r.GetInt32(5),JsonSerializer.Deserialize<FacialResult[]>(r.GetString(6))!,r.IsDBNull(7)?null:r.GetString(7),DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(8))):null;
    }
    public long? FacialReference(Guid occurrence,string detectionId)
    {
        using var c=Open();using var q=Command(c,"SELECT fd.id FROM face_current fc JOIN face_detections fd ON fd.run_id=fc.run_id WHERE fc.occurrence_id=@occurrence AND fd.detection_id=@face",("occurrence",Id(occurrence)),("face",detectionId));return q.ExecuteScalar() is long id?id:null;
    }
    public DetectedFace? CurrentDetection(long face)
    {
        using var c=Open();using var q=Command(c,"SELECT fd.record_json FROM face_detections fd JOIN face_current fc ON fc.run_id=fd.run_id WHERE fd.id=@id",("id",face));return q.ExecuteScalar() is string json?JsonSerializer.Deserialize<DetectedFace>(json):null;
    }
    private const string FacialVectorFrom="FROM facial_vectors ev JOIN facial_runs er ON er.id=ev.run_id JOIN facial_current ec ON ec.run_id=er.id AND ec.occurrence_id=er.occurrence_id JOIN face_detections fd ON fd.id=ev.face_id JOIN occurrences i ON i.id=er.occurrence_id JOIN sources s ON s.id=i.source_id JOIN face_current fc ON fc.occurrence_id=i.id JOIN face_runs fr ON fr.id=fc.run_id";
    private static FacialVector ReadFacialVector(Microsoft.Data.Sqlite.SqliteDataReader r,FacialProfile? known=null)
    {
        var profile=known??JsonSerializer.Deserialize<FacialProfile>(r.GetString(5))!;var vector=FacialSimilarity.Decode((byte[])r[6],profile.Dimensions);FacialSimilarity.ValidateVector(vector,profile.Dimensions);return new(r.GetInt64(0),Guid.Parse(r.GetString(1)),r.GetString(2),r.GetString(3),r.GetString(4),profile,vector);
    }
    public async Task<FacialVector> EligibleFaceAsync(long face,CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();using var c=Open();using var q=Command(c,$"SELECT fd.id,i.id,i.file_name,i.relative_path,s.name,er.profile,ev.vector {FacialVectorFrom} WHERE fd.id=@id AND fd.run_id=fc.run_id AND ev.status=0 AND ({FacialCurrentSql})",("id",face));using var r=await q.ExecuteReaderAsync(cancellation).ConfigureAwait(false);if(!await r.ReadAsync(cancellation).ConfigureAwait(false))throw new InventoryPolicyException("Facial embedding missing, stale or incompatible. Process explicitly before comparison.");return ReadFacialVector(r);
    }
    public async IAsyncEnumerable<FacialVector> FacialCandidatesAsync(FacialProfile profile,[EnumeratorCancellation] CancellationToken cancellation)
    {
        profile.Validate();using var c=Open();using var q=Command(c,$"SELECT fd.id,i.id,i.file_name,i.relative_path,s.name,er.profile,ev.vector {FacialVectorFrom} WHERE er.profile=@profile AND ev.status=0 AND fd.run_id=fc.run_id AND ({FacialCurrentSql}) ORDER BY fd.id",("profile",profile.Key));using var r=await q.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        while(await r.ReadAsync(cancellation).ConfigureAwait(false)){cancellation.ThrowIfCancellationRequested();yield return ReadFacialVector(r,profile);}
    }
}
