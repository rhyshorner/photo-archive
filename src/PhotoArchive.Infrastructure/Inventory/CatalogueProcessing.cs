using System.Text.Json;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed record ProcessingActivity(ScanJob Summary, IReadOnlyList<ScanJob> Stages, string? Folder, bool Recursive, bool SkippedPlaces = false, (long Done, long Total)? Progress = null)
{
    public string LocalTime => ProcessingFeedback.OperationTime(Summary.CreatedAt);
    public override string ToString() => $"{Scope} · {Outcome} · {LocalTime}";
    public string Outcome => ProcessingFeedback.WorkflowOutcome(Stages);
    public string Scope => Folder is null ? Summary.SourceName : Summary.SourceName +
        (Folder.Length == 0 ? "" : " / " + Folder) + (Recursive ? " · including subfolders" : " · this folder only");
    public bool Blocked => Stages.Any(s => s.State == JobState.Failed);
}

public sealed partial class SqliteCatalogue
{
    public IReadOnlyList<ProcessingActivity> ProcessingActivities(bool includeProgress = false)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        using var query = Command(transaction, $"""
            WITH recent AS (
                SELECT COALESCE(ps.workflow,j.id) AS workflow, MAX(j.state<4) AS active
                FROM jobs j LEFT JOIN processing_scope ps ON ps.job_id=j.id
                GROUP BY 1 ORDER BY active DESC,workflow DESC LIMIT 50
            )
            SELECT {JobColumns},recent.workflow,ps.folder,ps.recursive,ps.skipped_places
            FROM recent LEFT JOIN processing_scope ps ON ps.workflow=recent.workflow
            JOIN jobs j ON j.id=COALESCE(ps.job_id,recent.workflow) JOIN sources s ON s.id=j.source_id
            ORDER BY recent.active DESC,recent.workflow DESC,j.id
            """);
        using var reader = query.ExecuteReader();
        var entries = new List<(ScanJob Job, long Workflow, string? Folder, bool Recursive, bool SkippedPlaces)>();
        while (reader.Read())
            entries.Add((ReadJob(reader), reader.GetInt64(19), Text(reader, 20), !reader.IsDBNull(21) && reader.GetBoolean(21), !reader.IsDBNull(22) && reader.GetBoolean(22)));
        reader.Close();
        return entries.GroupBy(e => e.Workflow).Select(group =>
        {
            var stages = group.Select(e => e.Job).ToArray();
            var first = group.First();
            var active = stages.FirstOrDefault(s => s.State == JobState.Running);
            var progress = includeProgress && active is not null ? TargetCounts(active, transaction) : null;
            return new ProcessingActivity(ProcessingFeedback.Summary(stages), stages, first.Folder, first.Recursive, first.SkippedPlaces, progress);
        }).ToArray();
    }

    public (long Done, long Total)? ProcessingProgress(ScanJob job)
        => job.State == JobState.Running ? ProcessingTargetCounts(job) : null;

    public (long Done, long Total)? ProcessingTargetCounts(ScanJob job)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        return TargetCounts(job, transaction);
    }

    private static (long Done, long Total)? TargetCounts(ScanJob job, Microsoft.Data.Sqlite.SqliteTransaction transaction)
    {
        // Measure current in-scope candidates against the durable cursor. Reuse and failed attempts both advance it.
        var (table, cursor, upper) = job.Kind switch
        {
            JobKind.Binary => ("", "j.binary_cursor", "j.binary_upper"),
            JobKind.Visual => ("", "j.visual_cursor", "j.visual_upper"),
            JobKind.Metadata => ("", "j.metadata_cursor", "j.metadata_upper"),
            JobKind.Description => ("description_jobs", "k.cursor", "k.upper_row"),
            JobKind.FaceDetection => ("face_jobs", "k.cursor", null),
            JobKind.FacialEmbeddings => ("facial_jobs", "k.cursor", null),
            JobKind.Semantic => ("semantic_jobs", "k.cursor", null),
            JobKind.Ocr => ("ocr_jobs", "k.cursor", null),
            JobKind.GeographicEnrichment => ("enrichment_jobs", "k.cursor", null),
            JobKind.SavedPlaces => ("saved_place_jobs", "k.cursor", "k.upper_row"),
            JobKind.TemporalLocation => ("temporal_jobs", "k.cursor", "k.upper_row"),
            _ => ("", null, null)
        };
        if (cursor is null) return null;
        var analytical = job.Kind is JobKind.Description or JobKind.FaceDetection or JobKind.FacialEmbeddings or JobKind.Semantic or JobKind.Ocr;
        var targetJoin = table.Length == 0 ? "" : $"JOIN {table} k ON k.job_id=j.id";
        // Standalone provider jobs carry their scope in their configuration, not processing_scope.
        var scopeJoin = table.Length == 0 ? "LEFT JOIN" : "JOIN";
        using var query = Command(transaction, $"""
            SELECT COUNT(CASE WHEN i.row_id<={cursor} THEN 1 END),COUNT(*)
            FROM jobs j JOIN sources s ON s.id=j.source_id JOIN occurrences i ON i.source_id=s.id
            {targetJoin} {scopeJoin} processing_scope ps ON ps.job_id=j.id
            LEFT JOIN processing_retry retry ON retry.job_id=j.id
            WHERE j.id=@job AND i.binding=s.binding AND j.binding=s.binding
            AND i.last_job>=s.authoritative_job AND ({RetryTargetSql})
            {(upper is null ? "" : $"AND i.row_id<={upper}")}
            {(analytical ? $"AND {AnalyticalFileSql}" : "")}
            AND (ps.job_id IS NULL OR i.relative_path=CASE WHEN ps.folder='' THEN i.file_name ELSE ps.folder||'/'||i.file_name END
                OR ps.recursive=1 AND (ps.folder='' OR substr(i.relative_path,1,length(ps.folder)+1)=ps.folder||'/'))
            """, ("job", job.Id));
        using var row = query.ExecuteReader();
        return row.Read() ? (row.GetInt64(0), row.GetInt64(1)) : null;
    }

    public bool HasSearchableResults(ScanJob job, string? semanticSpace)
    {
        var result = job.Kind switch
        {
            JobKind.Ocr => "ocr_runs r JOIN ocr_current c ON c.run_id=r.id WHERE r.status=0",
            JobKind.Semantic when semanticSpace is not null =>
                "semantic_runs r JOIN semantic_current c ON c.run_id=r.id WHERE r.space=@space",
            JobKind.Description => """
                description_suggestions r WHERE r.suspicious=0 AND r.output IS NOT NULL
                AND r.id=(SELECT MAX(id) FROM description_suggestions WHERE occurrence_id=r.occurrence_id)
                """,
            _ => null
        };
        if (result is null || job.State < JobState.Completed || job.Candidates == 0) return false;
        using var connection = Open();
        using var query = Command(connection, $"""
            SELECT 1 FROM {result} AND r.job_id=@job AND EXISTS(
                SELECT 1 FROM occurrences i JOIN sources s ON s.id=i.source_id
                WHERE i.id=r.occurrence_id AND i.revision=r.revision AND i.binding=s.binding
                    AND i.last_job>=s.authoritative_job) LIMIT 1
            """, ("job", job.Id), ("space", semanticSpace));
        return query.ExecuteScalar() is not null;
    }

    public long? ProcessingResultCount(ScanJob job)
    {
        var sql = job.Kind switch
        {
            JobKind.Inventory => """
                SELECT COUNT(*) FROM occurrences i JOIN jobs j ON j.id=i.last_job
                WHERE j.id=@job AND i.first_seen>=j.started_at AND i.first_seen<=j.ended_at
                """,
            JobKind.Binary => """
                SELECT COUNT(*) FROM (SELECT DISTINCT b.digest,b.size FROM binary_attempts b
                    JOIN binary_members bm ON bm.digest=b.digest AND bm.size=b.size AND bm.id<>b.occurrence_id
                    WHERE b.job_id=@job AND b.status=1)
                """,
            JobKind.FaceDetection => """
                SELECT COUNT(*) FROM face_detections d JOIN face_runs f ON f.id=d.run_id WHERE f.job_id=@job
                """,
            JobKind.RecurringPeople => """
                SELECT COUNT(*) FROM people_groups g JOIN people_runs r ON r.id=g.run_id WHERE r.job_id=@job
                """,
            JobKind.TemporalLocation => """
                SELECT COUNT(*) FROM temporal_runs WHERE job_id=@job AND json_extract(record_json,'$.Result.Outcome')=0
                """,
            _ => null
        };
        if (sql is null || job.State < JobState.Completed) return null;
        using var connection = Open();
        using var query = Command(connection, sql, ("job", job.Id));
        return (long)query.ExecuteScalar()!;
    }

    public (string Folder, bool Recursive)? LastDiscovery(StorageSource source)
    {
        using var connection = Open();
        // Unscoped inventory jobs always traverse the entire source.
        using var query = Command(connection, """
            SELECT COALESCE(ps.folder,''), COALESCE(ps.recursive,1)
            FROM jobs j LEFT JOIN processing_scope ps ON ps.job_id=j.id
            WHERE j.source_id=@source AND j.binding=@binding AND j.kind=0 AND j.state=4
            ORDER BY j.ended_at DESC,j.id DESC LIMIT 1
            """, ("source", Id(source.Id)), ("binding", source.Binding));
        using var row = query.ExecuteReader();
        return row.Read() ? (row.GetString(0), row.GetBoolean(1)) : null;
    }

    public ProcessingCoverage ProcessingCoverage(StorageSource source, string folder, bool recursive,
        string? semanticSpace = null, string? ocrProfile = null)
    {
        ArchivePaths.Resolve(source.BoundPath, folder);
        using var connection = Open();
        using var query = Command(connection, $"""
            SELECT COUNT(*), COUNT(CASE WHEN m.revision=i.revision AND m.status IN(1,2) THEN 1 END),
                COUNT(CASE WHEN b.status=1 AND {CurrentBinary} THEN 1 END),
                COUNT(CASE WHEN v.status=1 AND v.revision=i.revision AND v.size=i.size AND v.protocol=@protocol THEN 1 END),
                EXISTS(SELECT 1 FROM jobs WHERE source_id=@source AND state<4),
                COUNT(CASE WHEN ({FaceCurrentSql}) AND fr.status IN(0,1) THEN 1 END),
                COUNT(CASE WHEN ({FacialCurrentSql}) AND er.status IN(0,1)
                    AND NOT EXISTS(SELECT 1 FROM facial_vectors f WHERE f.run_id=er.id AND f.status=4) THEN 1 END),
                COUNT(CASE WHEN o.revision=i.revision AND o.profile=@ocr AND o.status IN(0,1) THEN 1 END),
                COUNT(CASE WHEN sr.revision=i.revision AND sr.space=@semantic THEN 1 END),
                EXISTS(SELECT 1 FROM saved_places WHERE archived=0)
            FROM occurrences i JOIN sources s ON s.id=i.source_id
            LEFT JOIN metadata_current m ON m.occurrence_id=i.id
            LEFT JOIN binary_current p ON p.occurrence_id=i.id
            LEFT JOIN binary_attempts b ON b.id=p.attempt_id
            LEFT JOIN visual_current vc ON vc.occurrence_id=i.id
            LEFT JOIN visual_runs v ON v.id=vc.run_id
            LEFT JOIN face_current fc ON fc.occurrence_id=i.id
            LEFT JOIN face_runs fr ON fr.id=fc.run_id
            LEFT JOIN facial_current ec ON ec.occurrence_id=i.id
            LEFT JOIN facial_runs er ON er.id=ec.run_id
            LEFT JOIN ocr_current oc ON oc.occurrence_id=i.id
            LEFT JOIN ocr_runs o ON o.id=oc.run_id
            LEFT JOIN semantic_current sc ON sc.occurrence_id=i.id AND sc.space=@semantic
            LEFT JOIN semantic_runs sr ON sr.id=sc.run_id
            WHERE i.binding=s.binding AND i.binding=@binding AND i.last_job>=s.authoritative_job AND ({GeographicScopeSql})
            """, ("source", Id(source.Id)), ("binding", source.Binding), ("folder", folder),
            ("recursive", recursive), ("protocol", VisualPolicy.Key), ("ocr", ocrProfile), ("semantic", semanticSpace));
        using var row = query.ExecuteReader();
        row.Read();
        return new(row.GetInt64(0), row.GetInt64(1), row.GetInt64(2), row.GetInt64(3), row.GetBoolean(4),
            row.GetInt64(5), row.GetInt64(6), row.GetInt64(7), row.GetInt64(8), row.GetBoolean(9));
    }

    // Only include attempts that retain both a job identity and a photograph revision.
    // Metadata and some upstream skips have counters only. Never infer identities from them.
    internal const string ProcessingAttempts = """
        SELECT job_id,occurrence_id,revision,status<>1 AS issue,issue AS reason,'Binary' AS operation FROM binary_attempts
        UNION ALL SELECT job_id,occurrence_id,revision,status<>1,issue,'Visual' FROM visual_runs
        UNION ALL SELECT job_id,occurrence_id,revision,status>=2,json_extract(result,'$.Issue'),'OCR' FROM ocr_runs
        UNION ALL SELECT job_id,occurrence_id,revision,status>=2,json_extract(result,'$.Issue'),'Detection' FROM face_runs
        UNION ALL SELECT job_id,occurrence_id,revision,status>=2 OR EXISTS(
            SELECT 1 FROM facial_vectors WHERE run_id=facial_runs.id AND status<>0),issue,'Comparison' FROM facial_runs
        UNION ALL SELECT job_id,occurrence_id,revision,output IS NULL OR suspicious,
            CASE WHEN suspicious THEN 'SuspiciousOutput' WHEN status='UnsupportedInput' THEN provenance ELSE status END,
            'Descriptions' FROM description_suggestions
        UNION ALL SELECT job_id,occurrence_id,revision,0,NULL,'Search' FROM semantic_runs
        UNION ALL SELECT job_id,occurrence_id,revision,1,issue,'Search' FROM semantic_failures
        """;

    private const string WorkflowResults = $"""
        SELECT occurrence_id,revision,MAX(issue) affected,MIN(issue) only_issues
        FROM ({ProcessingAttempts}) WHERE job_id IN (SELECT job_id FROM processing_scope WHERE workflow=@workflow)
        GROUP BY occurrence_id,revision
        """;

    private const string RetryTargetSql = $"""
        retry.prior_job IS NULL OR (i.id,i.revision) IN (
            SELECT occurrence_id,revision FROM ({ProcessingAttempts}) WHERE job_id=retry.prior_job AND issue=1)
        """;

    public (long Successful, long Mixed, long Issues) IdentifiedResults(long workflow)
    {
        using var connection = Open();
        using var query = Command(connection, $"""
            SELECT COUNT(*) FILTER(WHERE affected=0),COUNT(*) FILTER(WHERE affected=1 AND only_issues=0),
                COUNT(*) FILTER(WHERE only_issues=1) FROM (
                SELECT occurrence_id,MAX(affected) affected,MIN(only_issues) only_issues
                FROM ({WorkflowResults}) GROUP BY occurrence_id)
            """, ("workflow", workflow));
        using var row = query.ExecuteReader();
        row.Read();
        return (row.GetInt64(0), row.GetInt64(1), row.GetInt64(2));
    }

    public (long Known, long PendingMetadata, long PendingVisual) CurrentScope(ProcessingActivity activity)
    {
        using var connection = Open();
        using var query = Command(connection, $"""
            SELECT COUNT(*),COUNT(*) FILTER(WHERE m.occurrence_id IS NULL OR m.revision<>i.revision OR m.status IN (0,4)),
                COUNT(*) FILTER(WHERE v.id IS NULL OR v.revision<>i.revision OR v.protocol<>@protocol OR v.status=5)
            FROM occurrences i JOIN sources s ON s.id=i.source_id
            LEFT JOIN metadata_current m ON m.occurrence_id=i.id
            LEFT JOIN visual_current vc ON vc.occurrence_id=i.id LEFT JOIN visual_runs v ON v.id=vc.run_id
            WHERE i.binding=s.binding AND i.binding=@binding AND i.last_job>=s.authoritative_job AND ({GeographicScopeSql})
            """, ("source", Id(activity.Summary.SourceId)), ("binding", activity.Summary.Binding),
            ("folder", activity.Folder), ("recursive", activity.Recursive), ("protocol", VisualPolicy.Key));
        using var row = query.ExecuteReader();
        row.Read();
        return (row.GetInt64(0), row.GetInt64(1), row.GetInt64(2));
    }

    public long MalformedVisualInputs(long job)
    {
        using var connection = Open();
        using var query = Command(connection, "SELECT COUNT(*) FROM visual_runs WHERE job_id=@job AND status=3", ("job", job));
        return (long)query.ExecuteScalar()!;
    }

    public string ProcessingDetails(ScanJob job)
    {
        if (job.State < JobState.Completed) return "";
        var sql = job.Kind switch
        {
            JobKind.FacialEmbeddings => """
                SELECT COUNT(*) FILTER(WHERE r.status=3),COUNT(*) FILTER(WHERE r.status=5),
                    COUNT(v.id),COUNT(v.id) FILTER(WHERE v.status=0),
                    COUNT(v.id) FILTER(WHERE v.status=2),COUNT(v.id) FILTER(WHERE v.status=4)
                FROM facial_runs r LEFT JOIN facial_vectors v ON v.run_id=r.id WHERE r.job_id=@job
                """,
            JobKind.RecurringPeople => """
                SELECT SUM(g.faces) FROM people_groups g JOIN people_runs r ON r.id=g.run_id WHERE r.job_id=@job
                """,
            JobKind.GeographicEnrichment => $"""
                SELECT COUNT(*) FILTER(WHERE r.status=0),
                    COUNT(*) FILTER(WHERE r.status=1 AND r.metadata_run IS NULL),
                    COUNT(*) FILTER(WHERE r.status=1 AND r.observed=({EnrichmentObservation}) AND g.state=0 AND m.status IN (1,2)),
                    COUNT(*) FILTER(WHERE r.status=1 AND r.metadata_run IS NOT NULL AND r.observed=({EnrichmentObservation}) AND g.state=3),
                    COUNT(*) FILTER(WHERE r.status=1 AND r.metadata_run IS NOT NULL AND r.observed=({EnrichmentObservation}) AND g.state IN (1,2,4)),
                    COUNT(*) FILTER(WHERE r.status=1)
                FROM enrichment_runs r LEFT JOIN geographic_current g ON g.occurrence_id=r.occurrence_id
                LEFT JOIN metadata_current m ON m.occurrence_id=r.occurrence_id WHERE r.job_id=@job
                """,
            JobKind.TemporalLocation => """
                SELECT COUNT(*) FILTER(WHERE json_extract(record_json,'$.Result.Outcome')=1),
                    COUNT(*) FILTER(WHERE json_extract(record_json,'$.Result.Outcome')=2),
                    COUNT(*) FILTER(WHERE json_extract(record_json,'$.Result.Outcome')=3)
                FROM temporal_runs WHERE job_id=@job
                """,
            _ => null
        };
        using var connection = Open();
        if (sql is null)
        {
            if (job.Errors + job.Unsupported == 0 && !job.Partial) return "";
            using var issues = Command(connection, $"""
                SELECT reason,COUNT(*) FROM ({ProcessingAttempts}) WHERE job_id=@job AND issue=1
                GROUP BY reason ORDER BY COUNT(*) DESC LIMIT 8
                """, ("job", job.Id));
            using var rows = issues.ExecuteReader();
            var reasons = new List<string>();
            while (rows.Read())
                reasons.Add($"{rows.GetInt64(1):N0} · {ProcessingFeedback.Explain(Text(rows, 0) ?? "ProcessingFailure")}");
            return string.Join("\n", reasons);
        }
        using var command = Command(connection, sql, ("job", job.Id));
        using var row = command.ExecuteReader();
        if (!row.Read() || row.IsDBNull(0)) return "";
        long Count(int index) => row.GetInt64(index);
        return job.Kind switch
        {
            JobKind.FacialEmbeddings => $"{Count(0):N0} photographs without compatible detections · {Count(1):N0} unsupported inputs\n" +
                $"{Count(2):N0} face instances checked · {Count(2) - Count(4):N0} eligible · {Count(3):N0} embeddings · " +
                $"{Count(4):N0} unsuitable · {Count(5):N0} failed. Face counts cover recorded attempts.",
            JobKind.RecurringPeople => $"{Count(0):N0} grouped face instances",
            JobKind.GeographicEnrichment => $"{Count(0):N0} valid GPS lookups including reuse · {Count(1):N0} awaiting metadata · " +
                $"{Count(2):N0} without GPS · {Count(3):N0} conflicting · {Count(4):N0} unsupported or incomplete · " +
                $"{Count(5) - Count(1) - Count(2) - Count(3) - Count(4):N0} with unavailable or changed evidence",
            _ => $"{Count(0):N0} with insufficient nearby evidence · {Count(1):N0} conflicting · {Count(2):N0} ineligible"
        };
    }

    public string ProcessingIssues(long job)
    {
        using var connection = Open();
        using var command = Command(connection, """
            SELECT a.status,a.provenance,COUNT(*) FROM description_suggestions a
            JOIN processing_scope ps ON ps.job_id=a.job_id
            WHERE ps.workflow=(SELECT workflow FROM processing_scope WHERE job_id=@job)
                AND a.output IS NULL GROUP BY a.status,a.provenance
            """, ("job", job));
        using var reader = command.ExecuteReader();
        var issues = new List<string>();
        while (reader.Read())
        {
            var category = reader.GetString(0) == "UnsupportedInput" ? reader.GetString(1) : reader.GetString(0);
            issues.Add($"{reader.GetInt64(2)} descriptions: {ProcessingFeedback.Explain(category)}");
        }
        return string.Join("\n", issues);
    }
    public string? ProcessingLabel(long job)
    {
        using var connection = Open();
        using var command = Command(connection, "SELECT folder,recursive FROM processing_scope WHERE job_id=@job", ("job", job));
        using var reader = command.ExecuteReader();
        return reader.Read() ? $"Process folder {(reader.GetString(0).Length == 0 ? "(source root)" : reader.GetString(0))} " +
            (reader.GetBoolean(1) ? "(including subfolders)" : "(direct images)") : null;
    }
    public long EnqueueProcessing(Guid sourceId, DescriptionScope scope, bool metadata, bool binary, bool visual, bool ai,
        bool discover = true, bool embeddings = false, PhotoArchive.Application.Semantics.EmbeddingSpace? semanticSpace = null,
        bool ocr = false, PhotoArchive.Application.Ocr.OcrProfile? ocrProfile = null,
        bool geography = false, string? geographicPackIdentity = null, bool savedPlaces = false,
        bool temporalLocation = false, PhotoArchive.Application.Geography.TemporalLocationPolicy? temporalPolicy = null,
        bool faces = false, PhotoArchive.Application.Faces.FaceProfile? faceProfile = null, bool facial = false, PhotoArchive.Application.Faces.FacialProfile? facialProfile = null, bool people = false,
        bool events = false, int? expectedBinding = null, long? retryWorkflow = null, bool skippedPlaces = false)
        => Write(transaction =>
    {
        if (skippedPlaces)
        {
            using var places = Command(transaction, "SELECT 1 FROM saved_places WHERE archived=0 LIMIT 1");
            if (savedPlaces || places.ExecuteScalar() is not null)
                throw new InventoryPolicyException("Saved places changed. Review the processing plan again.");
        }
        if (geography && string.IsNullOrWhiteSpace(geographicPackIdentity))
            throw new InventoryPolicyException("Install a valid geographic pack before enrichment.");
        if (temporalLocation) (temporalPolicy ?? new()).Validate();
        if(facial){if(facialProfile is null)throw new InventoryPolicyException("Configure a verified local facial embedding model first.");facialProfile.Validate();}
        if(faces){if(faceProfile is null)throw new InventoryPolicyException("Configure a verified local face model first.");faceProfile.Validate();}
        if (!discover && !metadata && !binary && !visual && !ai && !embeddings && !ocr && !geography && !savedPlaces && !temporalLocation && !faces && !facial && !people && !events)
            throw new InventoryPolicyException("Select at least one processing operation.");
        if (embeddings && semanticSpace is null)
            throw new InventoryPolicyException("Configure the qualified local semantic model before processing.");
        if (ocr && ocrProfile is null)
            throw new InventoryPolicyException("Configure the qualified local OCR provider before processing.");
        var source = ReadSource(transaction.Connection!, transaction, sourceId);
        if (expectedBinding is not null && (source.Binding != expectedBinding || source.Availability != SourceAvailability.Available))
            throw new InventoryPolicyException("The folder changed or is offline. Check Folders before processing.");
        ArchivePaths.Resolve(source.BoundPath, scope.Folder);
        if (retryWorkflow.HasValue)
        {
            using var prior = Command(transaction, """
                SELECT 1 FROM processing_scope ps JOIN jobs j ON j.id=ps.job_id
                WHERE ps.workflow=@prior AND j.source_id=@source AND j.binding=@binding
                    AND ps.folder=@folder AND ps.recursive=@recursive AND j.state>=4
                """, ("prior", retryWorkflow), ("source", Id(sourceId)), ("binding", source.Binding),
                ("folder", scope.Folder), ("recursive", scope.Recursive));
            if (scope.Force || prior.ExecuteScalar() is null)
                throw new InventoryPolicyException("The original retry scope is no longer available.");
        }
        using var active = Command(transaction, "SELECT 1 FROM jobs WHERE source_id=@source AND state<4", ("source", Id(sourceId)));
        if (active.ExecuteScalar() is not null)
            throw new InventoryPolicyException("Finish or cancel active jobs for this source before starting a folder workflow.");
        long workflow = 0;
        foreach (var kind in (discover ? new[] { JobKind.Inventory } : [])
            .Concat(metadata ? [JobKind.Metadata] : []).Concat(binary ? [JobKind.Binary] : [])
            .Concat(visual ? [JobKind.Visual] : []).Concat(ai ? [JobKind.Description] : [])
            .Concat(embeddings ? [JobKind.Semantic] : []).Concat(ocr ? [JobKind.Ocr] : [])
            .Concat(geography ? [JobKind.GeographicEnrichment] : []).Concat(savedPlaces ? [JobKind.SavedPlaces] : [])
            .Concat(temporalLocation ? [JobKind.TemporalLocation] : []).Concat(faces ? [JobKind.FaceDetection] : []).Concat(facial ? [JobKind.FacialEmbeddings] : []).Concat(people ? [JobKind.RecurringPeople] : [])
            .Concat(events ? [JobKind.EventDiscovery] : []))
        {
            using var insert = Command(transaction, """
                INSERT INTO jobs(source_id,binding,state,created_at,kind,metadata_upper,metadata_force,
                    binary_upper,binary_force,visual_upper,visual_force,visual_protocol)
                VALUES(@source,@binding,0,@now,@kind,9223372036854775807,@force,
                    9223372036854775807,@force,9223372036854775807,@force,@protocol) RETURNING id
                """, ("source", Id(sourceId)), ("binding", source.Binding), ("now", Now()),
                ("kind", (int)kind), ("force", scope.Force), ("protocol", VisualPolicy.Key));
            var id = (long)insert.ExecuteScalar()!;
            if (workflow == 0) workflow = id;
            using var addScope = Command(transaction, "INSERT INTO processing_scope(job_id,workflow,folder,recursive,skipped_places) VALUES(@id,@workflow,@folder,@recursive,@skipped)",
                ("skipped", skippedPlaces),
                ("id", id), ("workflow", workflow), ("folder", scope.Folder), ("recursive", scope.Recursive));
            addScope.ExecuteNonQuery();
            if (retryWorkflow.HasValue && (kind is JobKind.Visual or JobKind.Description or JobKind.Semantic
                or JobKind.Ocr or JobKind.FaceDetection or JobKind.FacialEmbeddings))
            {
                using var retry = Command(transaction, $"""
                    INSERT INTO processing_retry(job_id,prior_job)
                    SELECT @id,j.id FROM jobs j JOIN processing_scope ps ON ps.job_id=j.id
                    WHERE ps.workflow=@prior AND j.kind=@kind AND j.state=4
                        AND EXISTS(SELECT 1 FROM ({ProcessingAttempts}) WHERE job_id=j.id AND issue=1)
                    """, ("id", id), ("prior", retryWorkflow), ("kind", (int)kind));
                retry.ExecuteNonQuery();
            }
            if (kind == JobKind.Inventory)
            {
                using var directory = Command(transaction, "INSERT INTO directories VALUES(@id,@key,@folder,NULL,0)",
                    ("id", id), ("key", source.Evidence.CaseSensitive ? scope.Folder : scope.Folder.ToUpperInvariant()), ("folder", scope.Folder));
                directory.ExecuteNonQuery();
            }
            if (kind == JobKind.Description)
            {
                using var configuration = Command(transaction, "INSERT INTO description_jobs VALUES(@id,@config,0,9223372036854775807)",
                    ("id", id), ("config", JsonSerializer.Serialize(scope)));
                configuration.ExecuteNonQuery();
            }
            if (kind == JobKind.Semantic)
            {
                using var semantic = Command(transaction, "INSERT INTO semantic_jobs(job_id,configuration,space) VALUES(@id,@scope,@space)",
                    ("id", id), ("scope", JsonSerializer.Serialize(scope)), ("space", semanticSpace!.Key));
                semantic.ExecuteNonQuery();
            }
            if (kind == JobKind.TemporalLocation)
            {
                using var configuration = Command(transaction, "INSERT INTO temporal_jobs(job_id,configuration,pack) VALUES(@id,@configuration,@pack)",
                    ("id", id), ("configuration", JsonSerializer.Serialize(temporalPolicy ?? new())), ("pack", geographicPackIdentity));
                configuration.ExecuteNonQuery();
                using var settings = Command(transaction, "INSERT INTO temporal_settings VALUES(@source,@policy) ON CONFLICT(source_id) DO UPDATE SET policy=excluded.policy",
                    ("source", Id(sourceId)), ("policy", (temporalPolicy ?? new()).Key));
                settings.ExecuteNonQuery();
            }
            if (kind == JobKind.RecurringPeople)
                AddPeopleJob(transaction, id, new(sourceId, scope.Folder, scope.Recursive), scope.Force);
            if (kind == JobKind.EventDiscovery)
                AddEventJob(transaction, id, new(sourceId, scope.Folder, scope.Recursive));
            if(kind==JobKind.FacialEmbeddings)
            {
                using var facialJob=Command(transaction,"INSERT INTO facial_jobs(job_id,configuration,profile) VALUES(@id,@config,@profile);INSERT INTO facial_settings VALUES(1,@profile) ON CONFLICT(id) DO UPDATE SET profile=excluded.profile;",("id",id),("config",JsonSerializer.Serialize(scope)),("profile",facialProfile!.Key));facialJob.ExecuteNonQuery();
            }
            if(kind==JobKind.FaceDetection)
            {
                using var face=Command(transaction,"INSERT INTO face_jobs(job_id,configuration,profile) VALUES(@id,@config,@profile);INSERT INTO face_settings VALUES(1,@profile) ON CONFLICT(id) DO UPDATE SET profile=excluded.profile;",
                    ("id",id),("config",JsonSerializer.Serialize(scope)),("profile",JsonSerializer.Serialize(faceProfile)));face.ExecuteNonQuery();
            }
            if (kind == JobKind.SavedPlaces)
                AddPlaceJob(transaction, sourceId, scope.Folder, scope.Recursive, scope.Force, null, id);
            if (kind == JobKind.GeographicEnrichment)
            {
                using var configuration = Command(transaction, "INSERT INTO enrichment_jobs(job_id,configuration) VALUES(@id,@scope)",
                    ("id", id), ("scope", JsonSerializer.Serialize(new PhotoArchive.Application.Geography.GeographicEnrichmentScope(
                        scope.Folder, scope.Recursive, scope.Force, geographicPackIdentity!))));
                configuration.ExecuteNonQuery();
            }
            if (kind == JobKind.Ocr)
            {
                using var configuration = Command(transaction, "INSERT INTO ocr_jobs(job_id,configuration,profile) VALUES(@id,@scope,@profile)",
                    ("id", id), ("scope", JsonSerializer.Serialize(scope)), ("profile", ocrProfile!.Key));
                configuration.ExecuteNonQuery();
            }
        }
        return workflow;
    });

    public IReadOnlyList<ScanJob> ProcessingJobs(long id)
    {
        using var connection = Open();
        using var command = Command(connection, $"""
            SELECT {JobColumns} FROM processing_scope ps JOIN jobs j ON j.id=ps.job_id JOIN sources s ON s.id=j.source_id
            WHERE ps.workflow=(SELECT workflow FROM processing_scope WHERE job_id=@id)
            ORDER BY j.id
            """, ("id", id));
        using var reader = command.ExecuteReader();
        var stages = new List<ScanJob>();
        while (reader.Read()) stages.Add(ReadJob(reader));
        return stages;
    }
}
