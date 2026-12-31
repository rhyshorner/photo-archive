using System.Text.Json;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue : IDescriptionCatalogue
{
    private const string AnalyticalFileSql = """
        (lower(substr(i.file_name,-4)) IN ('.jpg','.png','.bmp') OR lower(substr(i.file_name,-5))='.jpeg')
        """;
    public static bool WithinDescriptionScope(string path, DescriptionScope scope)
    {
        var parent = path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
        return parent == scope.Folder || scope.Recursive &&
            (scope.Folder.Length == 0 || parent.StartsWith(scope.Folder + "/", StringComparison.Ordinal));
    }

    public long DescriptionCount(Guid sourceId, DescriptionScope scope) => DescriptionTargets(sourceId, scope).Count;

    private List<BinaryTarget> DescriptionTargets(Guid sourceId, DescriptionScope scope, long cursor = 0, long upper = long.MaxValue,
        bool firstOnly = false, long? job = null)
    {
        using var connection = Open();
        using var command = Command(connection, $"""
            SELECT i.row_id,i.id,i.revision,i.relative_path,i.size,i.modified_ticks,i.created_ticks,i.attributes
            FROM occurrences i JOIN sources s ON s.id=i.source_id
            LEFT JOIN processing_retry retry ON retry.job_id=@job
            WHERE i.source_id=@source AND i.binding=s.binding AND i.last_job>=s.authoritative_job
                AND ({RetryTargetSql}) AND {AnalyticalFileSql}
                AND i.row_id>@cursor AND i.row_id<=@upper ORDER BY i.row_id
            """, ("source", Id(sourceId)), ("cursor", cursor), ("upper", upper), ("job", job));
        using var reader = command.ExecuteReader();
        var targets = new List<BinaryTarget>();
        while (reader.Read())
        {
            var path = reader.GetString(3);
            if (WithinDescriptionScope(path, scope))
            {
                targets.Add(new(reader.GetInt64(0), Guid.Parse(reader.GetString(1)), reader.GetInt64(2), path,
                    reader.GetInt64(4), reader.GetInt64(5), NullableInt64(reader, 6),
                    (FileAttributes)reader.GetInt32(7), scope.Force, null));
                if (firstOnly) break;
            }
        }
        return targets;
    }

    public long EnqueueDescription(Guid sourceId, DescriptionScope scope)
    {
        // Resolve rejects absolute paths, dot segments and ambiguous Windows names.
        var source = Source(sourceId);
        ArchivePaths.Resolve(source.BoundPath, scope.Folder.Length == 0 ? "scope-check" : scope.Folder);
        if (scope.Folder.Contains('\\') || scope.Folder.EndsWith('/'))
            throw new InventoryPolicyException("Choose a normalised relative folder.");
        if (scope.Model is not { Vision: true, Runtime: "ollama" } || scope.Edge is < 128 or > 1024)
            throw new InventoryPolicyException("Select an available local vision model.");
        var configuration = JsonSerializer.Serialize(scope);
        return Write(transaction =>
        {
            using var insert = Command(transaction, """
                INSERT INTO jobs(source_id,binding,state,created_at,kind)
                VALUES(@source,@binding,0,@now,4) RETURNING id
                """, ("source", Id(sourceId)), ("binding", source.Binding), ("now", Now()));
            var id = (long)insert.ExecuteScalar()!;
            using var settings = Command(transaction, """
                INSERT INTO description_jobs(job_id,configuration,upper_row)
                VALUES(@job,@configuration,(SELECT COALESCE(MAX(row_id),0) FROM occurrences WHERE source_id=@source))
                """, ("job", id), ("configuration", configuration), ("source", Id(sourceId)));
            settings.ExecuteNonQuery();
            return id;
        });
    }

    public (DescriptionScope Scope, BinaryTarget? Target) NextDescription(ScanLease lease)
    {
        using var connection = Open();
        using var command = Command(connection, "SELECT configuration,cursor,upper_row FROM description_jobs WHERE job_id=@job",
            ("job", lease.JobId));
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            throw new InventoryPolicyException("Description job configuration is missing.");
        var scope = JsonSerializer.Deserialize<DescriptionScope>(reader.GetString(0))!;
        return (scope, DescriptionTargets(lease.Source.Id, scope, reader.GetInt64(1), reader.GetInt64(2), firstOnly: true, job: lease.JobId).FirstOrDefault());
    }

    public DescriptionResult? ReusableDescription(string key)
    {
        using var connection = Open();
        using var command = Command(connection, """
            SELECT output FROM description_suggestions WHERE input_key=@key AND output IS NOT NULL
                AND suspicious=0 AND status IN ('Success','Partial') ORDER BY id DESC LIMIT 1
            """, ("key", key));
        return command.ExecuteScalar() is string output ? DescriptionContract.Validate(output) : null;
    }

    public bool SaveDescription(ScanLease lease, BinaryTarget target, string key, string provenance,
        DescriptionResult result, bool reused, bool suspicious) => WithLease(lease, (transaction, now) =>
    {
        using var configuration = Command(transaction, "SELECT cursor FROM description_jobs WHERE job_id=@job", ("job", lease.JobId));
        if ((long)configuration.ExecuteScalar()! >= target.Row)
            return;
        using var verify = CreateTargetValidator(transaction, lease);
        if (!ValidateBinaryTarget(verify, target))
            throw new ArchiveReadException("DescriptionInputChanged", true);
        if (reused && !target.Force)
        {
            using var existing = Command(transaction, """
                SELECT 1 FROM description_suggestions WHERE id=(SELECT MAX(id) FROM description_suggestions WHERE occurrence_id=@id)
                    AND revision=@revision AND input_key=@key AND suspicious=0 AND output IS NOT NULL
                """, ("id", Id(target.OccurrenceId)), ("revision", target.Revision), ("key", key));
            if (existing.ExecuteScalar() is not null)
            {
                using var skip = Command(transaction, """
                    UPDATE description_jobs SET cursor=@row WHERE job_id=@job;
                    UPDATE jobs SET skipped=skipped+1 WHERE id=@job;
                    """, ("job", lease.JobId), ("row", target.Row));
                skip.ExecuteNonQuery();
                return;
            }
        }
        // Validated candidates remain separate from imported/confirmed assertions and retain their revision.
        using var insert = Command(transaction, """
            INSERT INTO description_suggestions(job_id,occurrence_id,revision,input_key,provenance,status,output,suspicious,created_at)
            VALUES(@job,@occurrence,@revision,@key,@provenance,@status,@output,@suspicious,@now);
            UPDATE description_jobs SET cursor=@row WHERE job_id=@job;
            UPDATE jobs SET candidates=candidates+@success,skipped=skipped+@reused,errors=errors+@failed,
                visual_unsupported=visual_unsupported+@unsupported,partial=MAX(partial,@failed,@unsupported),
                last_error=CASE WHEN @failed+@unsupported>0 THEN @issue ELSE last_error END WHERE id=@job;
            """, ("job", lease.JobId), ("occurrence", Id(target.OccurrenceId)), ("revision", target.Revision),
            ("key", key), ("provenance", provenance), ("status", result.Status.ToString()),
            ("output", result.Description is null ? null : result.ExperimentalOutput), ("suspicious", suspicious),
            ("now", now), ("row", target.Row),
            ("success", result.Description is not null && !suspicious && !reused ? 1 : 0), ("reused", reused ? 1 : 0),
            ("issue", suspicious ? "SuspiciousOutput" : result.Status == InferenceStatus.UnsupportedInput ? provenance : result.Status.ToString()),
            ("unsupported", result.Status == InferenceStatus.UnsupportedInput ? 1 : 0),
            ("failed", result.Status != InferenceStatus.UnsupportedInput && (result.Description is null || suspicious) ? 1 : 0));
        insert.ExecuteNonQuery();
    });

    public DescriptionSuggestion? ReadDescription(Guid occurrence)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        return ReadDescription(transaction, occurrence);
    }

    private static DescriptionSuggestion? ReadDescription(Microsoft.Data.Sqlite.SqliteTransaction transaction, Guid occurrence)
    {
        using var command = Command(transaction, """
            SELECT a.revision,a.revision=i.revision AND i.binding=s.binding AND i.last_job>=s.authoritative_job,
                a.status,a.provenance,a.output,a.suspicious,a.id FROM description_suggestions a
            JOIN occurrences i ON i.id=a.occurrence_id JOIN sources s ON s.id=i.source_id
            WHERE a.occurrence_id=@id ORDER BY a.id DESC LIMIT 1
            """, ("id", Id(occurrence)));
        using var reader = command.ExecuteReader();
        return reader.Read() ? new(reader.GetInt64(0), reader.GetBoolean(1), reader.GetString(2),
            reader.GetString(3), Text(reader, 4), reader.GetBoolean(5), reader.GetInt64(6)) : null;
    }
}
