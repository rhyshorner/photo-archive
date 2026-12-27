using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue : IMetadataStore
{
    private const string MetadataStatusSql = """
        CASE WHEN m.status IS NULL THEN 0 WHEN m.revision<>i.revision OR i.binding<>s.binding THEN 4 ELSE m.status END
        """;

    public long EnqueueMetadata(Guid sourceId, bool force) => Write(transaction =>
    {
        var source = ReadSource(transaction.Connection!, transaction, sourceId);
        using var active = Command(transaction, "SELECT id, metadata_force FROM jobs WHERE source_id=@source AND kind=1 AND state<4",
            ("source", Id(sourceId)));
        using (var row = active.ExecuteReader())
        {
            if (row.Read())
            {
                if (force && !row.GetBoolean(1))
                {
                    throw new InventoryPolicyException("Finish or cancel this source's metadata job before requesting a full re-extraction.");
                }
                return row.GetInt64(0);
            }
        }
        using var insert = Command(transaction, """
            INSERT INTO jobs(source_id,binding,state,created_at,kind,metadata_upper,metadata_force)
            VALUES(@source,@binding,0,@now,1,
                (SELECT COALESCE(MAX(row_id),0) FROM occurrences WHERE source_id=@source AND binding=@binding),@force)
            RETURNING id
            """, ("source", Id(sourceId)), ("binding", source.Binding), ("now", Now()), ("force", force));
        return (long)insert.ExecuteScalar()!;
    });

    public MetadataTarget? NextMetadata(ScanLease lease)
    {
        using var connection = Open();
        using var command = Command(connection, """
            SELECT i.row_id,i.id,i.relative_path,i.file_name,i.format,i.size,i.created_ticks,i.modified_ticks,
                i.attributes,i.revision,j.metadata_force,r.input_key,r.provider_key,r.revision,m.status
            FROM jobs j JOIN sources s ON s.id=j.source_id JOIN occurrences i
                ON i.source_id=j.source_id AND i.binding=j.binding
            LEFT JOIN metadata_current m ON m.occurrence_id=i.id
            LEFT JOIN metadata_runs r ON r.id=m.run_id
            WHERE j.id=@id AND j.state=1 AND j.kind=1 AND j.lease=@token AND j.lease_until>@now
                AND i.binding=s.binding AND i.last_job>=s.authoritative_job
                AND i.row_id>j.metadata_cursor AND i.row_id<=j.metadata_upper
             AND (NOT EXISTS(SELECT 1 FROM processing_scope ps WHERE ps.job_id=j.id) OR EXISTS(
            SELECT 1 FROM processing_scope ps WHERE ps.job_id=j.id AND
            (CASE WHEN instr(i.relative_path,'/')=0 THEN '' ELSE substr(i.relative_path,1,length(i.relative_path)-length(i.file_name)-1) END=ps.folder
            OR ps.recursive=1 AND (ps.folder='' OR substr(i.relative_path,1,length(ps.folder)+1)=ps.folder||'/'))))
            ORDER BY i.row_id LIMIT 1
            """, ("id", lease.JobId), ("token", lease.Token), ("now", Now()));
        using var row = command.ExecuteReader();
        return row.Read() ? new MetadataTarget(row.GetInt64(0), Guid.Parse(row.GetString(1)), row.GetString(2),
            row.GetString(3), row.GetString(4), row.GetInt64(5), row.IsDBNull(6) ? null : Utc(row.GetInt64(6)),
            Utc(row.GetInt64(7)), (FileAttributes)row.GetInt32(8), row.GetInt64(9), row.GetBoolean(10),
            Text(row, 11), Text(row, 12), row.IsDBNull(13) ? null : row.GetInt64(13),
            row.IsDBNull(14) ? null : (MetadataStatus)row.GetInt32(14)) : null;
    }

    public bool CheckpointMetadata(ScanLease lease, MetadataTarget target, string? inputKey, MetadataRecord? record,
        bool stale = false)
    {
        if (lease.Kind != JobKind.Metadata || (record is not null &&
            (inputKey is null || record.OccurrenceId != target.Id || record.Revision != target.Revision)))
        {
            throw new ArgumentException("Metadata checkpoint does not match the leased work.");
        }
        if (record is not null)
        {
            MetadataValidation.Validate(record);
        }
        return WithLease(lease, (transaction, _) =>
        {
            using var current = Command(transaction, """
                SELECT i.revision FROM occurrences i JOIN sources s ON s.id=i.source_id JOIN jobs j ON j.source_id=i.source_id
                WHERE j.id=@job AND j.kind=1 AND j.binding=i.binding AND s.binding=i.binding AND i.id=@id
                  AND i.row_id=@row AND i.row_id>j.metadata_cursor AND i.row_id<=j.metadata_upper
                  AND i.last_job>=s.authoritative_job
                """, ("job", lease.JobId), ("id", Id(target.Id)), ("row", target.Row));
            if (current.ExecuteScalar() is long revision)
            {
                if (stale || revision != target.Revision)
                {
                    MarkStale(transaction, target, revision);
                    stale = true;
                }
                else if (record is not null)
                {
                    SaveMetadata(transaction, record, inputKey!);
                }
                else
                {
                    EnsureGeography(transaction, target.Id);
                }
            }
            else
            {
                record = null;
                stale = true;
            }
            using var checkpoint = Command(transaction, """
                UPDATE jobs SET metadata_cursor=@row,candidates=candidates+@processed,skipped=skipped+@skipped,
                    errors=errors+@failed,partial=MAX(partial,@partial),last_error=COALESCE(@issue,last_error)
                WHERE id=@job AND metadata_cursor<@row AND metadata_upper>=@row
                """, ("row", target.Row), ("processed", record is not null && !stale ? 1 : 0),
                ("skipped", record is null && !stale ? 1 : 0),
                ("failed", record?.Status == MetadataStatus.Failed || stale ? 1 : 0),
                ("partial", record?.Status is MetadataStatus.Failed or MetadataStatus.Partial || stale ? 1 : 0),
                ("issue", stale ? "StaleInput" : record?.Issue), ("job", lease.JobId));
            checkpoint.ExecuteNonQuery();
        });
    }

    private static void MarkStale(SqliteTransaction transaction, MetadataTarget target, long revision)
    {
        using var mark = Command(transaction, """
            INSERT INTO metadata_current(occurrence_id,revision,status,issue) VALUES(@id,@revision,4,'StaleInput')
            ON CONFLICT(occurrence_id) DO UPDATE SET status=4,issue='StaleInput',
                detected_format=NULL,capture_date=NULL,camera=NULL,width=NULL,height=NULL,gps=0
            """, ("id", Id(target.Id)), ("revision", revision));
        mark.ExecuteNonQuery();
    }

    private static void SaveMetadata(SqliteTransaction transaction, MetadataRecord record, string inputKey)
    {
        using var run = Command(transaction, """
            INSERT INTO metadata_runs(occurrence_id,revision,provider_key,input_key,record_json)
            VALUES(@id,@revision,@provider,@input,@json)
            ON CONFLICT(occurrence_id,revision,provider_key,input_key) DO UPDATE SET record_json=excluded.record_json
            RETURNING id
            """, ("id", Id(record.OccurrenceId)), ("revision", record.Revision),
            ("provider", MetadataNormalizer.ProviderKey(record.Provider)), ("input", inputKey),
            ("json", JsonSerializer.Serialize(record)));
        var runId = (long)run.ExecuteScalar()!;
        using var effective = Command(transaction, """
            INSERT INTO metadata_current(occurrence_id,revision,run_id,status,detected_format,capture_date,camera,width,height,gps,issue)
            VALUES(@id,@revision,@run,@status,@format,@date,@camera,@width,@height,@gps,@issue)
            ON CONFLICT(occurrence_id) DO UPDATE SET revision=excluded.revision,run_id=excluded.run_id,
                status=excluded.status,detected_format=excluded.detected_format,capture_date=excluded.capture_date,
                camera=excluded.camera,width=excluded.width,height=excluded.height,gps=excluded.gps,issue=excluded.issue
            """, ("id", Id(record.OccurrenceId)), ("revision", record.Revision), ("run", runId),
            ("status", (int)record.Status), ("format", record.DetectedFormat), ("date", record.Projection.CaptureDate),
            ("camera", record.Projection.Camera), ("width", record.Projection.Width), ("height", record.Projection.Height),
            ("gps", record.Projection.HasGps), ("issue", record.Issue));
        effective.ExecuteNonQuery();
        SaveGeography(transaction, record, runId, force: true);
    }

    public MetadataSummary MetadataCounts(Guid? sourceId = null)
    {
        using var connection = Open();
        using var command = Command(connection, $"""
            SELECT COUNT(*) FILTER(WHERE status=0),COUNT(*) FILTER(WHERE status=1),COUNT(*) FILTER(WHERE status=2),
                COUNT(*) FILTER(WHERE status=3),COUNT(*) FILTER(WHERE status=4),
                (SELECT COUNT(*) FROM jobs WHERE kind=1 AND state<4 AND (@source IS NULL OR source_id=@source))
            FROM (SELECT {MetadataStatusSql} AS status
                FROM occurrences i JOIN sources s ON s.id=i.source_id LEFT JOIN metadata_current m ON m.occurrence_id=i.id
                WHERE i.binding=s.binding AND i.last_job>=s.authoritative_job AND (@source IS NULL OR i.source_id=@source))
            """, ("source", sourceId is Guid id ? Id(id) : null));
        using var reader = command.ExecuteReader();
        reader.Read();
        return new MetadataSummary(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3),
            reader.GetInt64(4), reader.GetInt32(5));
    }

    public MetadataRecord? ReadMetadata(Guid occurrenceId)
    {
        using var connection = Open();
        using var command = Command(connection, """
            SELECT r.record_json,m.status,m.issue FROM metadata_current m JOIN metadata_runs r ON r.id=m.run_id
            WHERE m.occurrence_id=@id
            """, ("id", Id(occurrenceId)));
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        var record = JsonSerializer.Deserialize<MetadataRecord>(reader.GetString(0))!;
        if (record.Conflicts.Any(c => c is "width" or "height" or "date/capture"))
            record = MetadataNormalizer.ResolveProjection(record);
        return record with { Status = (MetadataStatus)reader.GetInt32(1), Issue = Text(reader, 2) };
    }
}
