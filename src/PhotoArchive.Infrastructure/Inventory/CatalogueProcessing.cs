using System.Text.Json;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue
{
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
        bool faces = false, PhotoArchive.Application.Faces.FaceProfile? faceProfile = null, bool facial = false, PhotoArchive.Application.Faces.FacialProfile? facialProfile = null, bool people = false)
        => Write(transaction =>
    {
        if (geography && string.IsNullOrWhiteSpace(geographicPackIdentity))
            throw new InventoryPolicyException("Install a valid geographic pack before enrichment.");
        if (temporalLocation) (temporalPolicy ?? new()).Validate();
        if(facial){if(facialProfile is null)throw new InventoryPolicyException("Configure a verified local facial embedding model first.");facialProfile.Validate();}
        if(faces){if(faceProfile is null)throw new InventoryPolicyException("Configure a verified local face model first.");faceProfile.Validate();}
        if (!discover && !metadata && !binary && !visual && !ai && !embeddings && !ocr && !geography && !savedPlaces && !temporalLocation && !faces && !facial && !people)
            throw new InventoryPolicyException("Select at least one processing operation.");
        if (embeddings && semanticSpace is null)
            throw new InventoryPolicyException("Configure the qualified local semantic model before processing.");
        if (ocr && ocrProfile is null)
            throw new InventoryPolicyException("Configure the qualified local OCR provider before processing.");
        var source = ReadSource(transaction.Connection!, transaction, sourceId);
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
            .Concat(temporalLocation ? [JobKind.TemporalLocation] : []).Concat(faces ? [JobKind.FaceDetection] : []).Concat(facial ? [JobKind.FacialEmbeddings] : []).Concat(people ? [JobKind.RecurringPeople] : []))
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
        using var command = Command(connection, """
            SELECT job_id FROM processing_scope WHERE workflow=(SELECT workflow FROM processing_scope WHERE job_id=@id)
            ORDER BY job_id
            """, ("id", id));
        using var reader = command.ExecuteReader();
        var ids = new List<long>();
        while (reader.Read()) ids.Add(reader.GetInt64(0));
        return ids.Select(Job).ToArray();
    }
}
