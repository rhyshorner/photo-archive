using System.Text.Json;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed record ProcessingActivity(ScanJob Summary, IReadOnlyList<ScanJob> Stages, string? Folder, bool Recursive)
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
    public IReadOnlyList<ProcessingActivity> ProcessingActivities()
    {
        using var connection = Open();
        using var query = Command(connection, $"""
            WITH recent AS (
                SELECT COALESCE(ps.workflow,j.id) AS workflow, MAX(j.state<4) AS active
                FROM jobs j LEFT JOIN processing_scope ps ON ps.job_id=j.id
                GROUP BY 1 ORDER BY active DESC,workflow DESC LIMIT 50
            )
            SELECT {JobColumns},recent.workflow,ps.folder,ps.recursive
            FROM recent LEFT JOIN processing_scope ps ON ps.workflow=recent.workflow
            JOIN jobs j ON j.id=COALESCE(ps.job_id,recent.workflow) JOIN sources s ON s.id=j.source_id
            ORDER BY recent.active DESC,recent.workflow DESC,j.id
            """);
        using var reader = query.ExecuteReader();
        var entries = new List<(ScanJob Job, long Workflow, string? Folder, bool Recursive)>();
        while (reader.Read())
            entries.Add((ReadJob(reader), reader.GetInt64(19), Text(reader, 20), !reader.IsDBNull(21) && reader.GetBoolean(21)));
        return entries.GroupBy(e => e.Workflow).Select(group =>
        {
            var stages = group.Select(e => e.Job).ToArray();
            return new ProcessingActivity(ProcessingFeedback.Summary(stages), stages, group.First().Folder, group.First().Recursive);
        }).ToArray();
    }

    public (long Done, long Total)? ProcessingProgress(ScanJob job)
    {
        // Count committed cursor positions, since a single photograph can produce several counters.
        var cursor = job.Kind switch
        {
            JobKind.Binary => "binary",
            JobKind.Visual => "visual",
            JobKind.Metadata => "metadata",
            _ => null
        };
        if (cursor is null || job.State != JobState.Running) return null;
        using var connection = Open();
        using var query = Command(connection, $"""
            SELECT COUNT(CASE WHEN i.row_id<=j.{cursor}_cursor THEN 1 END),COUNT(*)
            FROM jobs j JOIN sources s ON s.id=j.source_id JOIN occurrences i ON i.source_id=s.id
            LEFT JOIN processing_scope ps ON ps.job_id=j.id
            WHERE j.id=@job AND j.state=1 AND i.binding=s.binding AND j.binding=s.binding
            AND i.last_job>=s.authoritative_job AND i.row_id<=j.{cursor}_upper
            AND (ps.job_id IS NULL OR i.relative_path=CASE WHEN ps.folder='' THEN i.file_name ELSE ps.folder||'/'||i.file_name END
                OR ps.recursive=1 AND (ps.folder='' OR substr(i.relative_path,1,length(ps.folder)+1)=ps.folder||'/'))
            """, ("job", job.Id));
        using var row = query.ExecuteReader();
        return row.Read() && row.GetInt64(1) > 0 ? (row.GetInt64(0), row.GetInt64(1)) : null;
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
                COUNT(CASE WHEN ({FacialCurrentSql}) AND er.status IN(0,1,2) THEN 1 END),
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
    private const string WorkflowResults = """
        WITH stages AS (SELECT job_id FROM processing_scope WHERE workflow=@workflow),
        attempts AS (
            SELECT occurrence_id,revision,status<>1 AS issue FROM binary_attempts WHERE job_id IN stages
            UNION ALL SELECT occurrence_id,revision,status<>1 FROM visual_runs WHERE job_id IN stages
            UNION ALL SELECT occurrence_id,revision,status>=2 FROM ocr_runs WHERE job_id IN stages
            UNION ALL SELECT occurrence_id,revision,status>=2 FROM face_runs WHERE job_id IN stages
            UNION ALL SELECT occurrence_id,revision,status>=2 FROM facial_runs WHERE job_id IN stages
            UNION ALL SELECT occurrence_id,revision,output IS NULL OR suspicious FROM description_suggestions WHERE job_id IN stages
            UNION ALL SELECT occurrence_id,revision,0 FROM semantic_runs WHERE job_id IN stages
        )
        SELECT occurrence_id,revision,MAX(issue) affected,MIN(issue) only_issues FROM attempts GROUP BY occurrence_id,revision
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
        bool events = false, int? expectedBinding = null)
        => Write(transaction =>
    {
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
            using var addScope = Command(transaction, "INSERT INTO processing_scope VALUES(@id,@workflow,@folder,@recursive)",
                ("id", id), ("workflow", workflow), ("folder", scope.Folder), ("recursive", scope.Recursive));
            addScope.ExecuteNonQuery();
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
