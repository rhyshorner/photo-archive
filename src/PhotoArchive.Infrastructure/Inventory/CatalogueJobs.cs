using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue
{
    private const string JobColumns = """
        j.id, j.source_id, s.name, j.binding, j.state, j.created_at, j.started_at, j.ended_at,
        j.candidates, j.directories, j.skipped, j.errors, j.retries, j.partial, j.last_error, j.kind, j.bytes_processed,
        j.visual_unsupported, j.visual_pixels
        """;

    public long Enqueue(Guid sourceId) => Write(transaction =>
    {
        var source = ReadSource(transaction.Connection!, transaction, sourceId);
        using var active = Command(transaction, "SELECT id FROM jobs WHERE source_id=@source AND kind=0 AND state<4",
            ("source", Id(sourceId)));
        if (active.ExecuteScalar() is long existing)
        {
            return existing;
        }

        using var insert = Command(transaction, """
            INSERT INTO jobs(source_id, binding, state, created_at) VALUES(@source, @binding, 0, @now)
            RETURNING id
            """, ("source", Id(sourceId)), ("binding", source.Binding), ("now", Now()));
        var id = (long)insert.ExecuteScalar()!;
        using var directory = Command(transaction, "INSERT INTO directories VALUES(@id,'','',NULL,0)", ("id", id));
        directory.ExecuteNonQuery();
        return id;
    });

    public IReadOnlyList<ScanJob> Jobs(int limit = 50)
    {
        using var connection = Open();
        using var command = Command(connection, $"""
            SELECT {JobColumns} FROM jobs j JOIN sources s ON s.id=j.source_id
            ORDER BY CASE WHEN j.state<4 THEN 0 ELSE 1 END, j.id DESC LIMIT @limit
            """, ("limit", Math.Clamp(limit, 1, 500)));
        using var reader = command.ExecuteReader();
        var jobs = new List<ScanJob>();
        while (reader.Read())
        {
            jobs.Add(ReadJob(reader));
        }

        return jobs;
    }

    public ScanJob Job(long id)
    {
        using var connection = Open();
        using var command = Command(connection, $"""
            SELECT {JobColumns} FROM jobs j JOIN sources s ON s.id=j.source_id WHERE j.id=@id
            """, ("id", id));
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadJob(reader) : throw new InventoryPolicyException("The scan no longer exists.");
    }

    private static ScanJob ReadJob(SqliteDataReader reader) =>
        new(reader.GetInt64(0), Guid.Parse(reader.GetString(1)), reader.GetString(2), reader.GetInt32(3),
            (JobState)reader.GetInt32(4), Time(reader.GetInt64(5)), Time(reader, 6), Time(reader, 7),
            reader.GetInt64(8), reader.GetInt64(9), reader.GetInt64(10), reader.GetInt64(11),
            reader.GetInt32(12), reader.GetBoolean(13), Text(reader, 14), (JobKind)reader.GetInt32(15),
            reader.GetInt64(16), reader.GetInt64(17), reader.GetInt64(18));

    public bool Control(long id, JobAction action)
    {
        var sql = action switch
        {
            JobAction.Pause => """
                UPDATE jobs SET state=2, lease=NULL, lease_until=NULL WHERE id=@id AND state IN (0,1,3)
                """,
            JobAction.Resume => """
                UPDATE jobs SET state=0, due_at=0 WHERE id=@id AND state IN (2,3)
                """,
            JobAction.Cancel => """
                UPDATE jobs SET state=6, ended_at=@now, lease=NULL, lease_until=NULL WHERE id=@id AND state<4
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        return Write(transaction =>
        {
            using var scope = Command(transaction, """
                SELECT job_id FROM processing_scope WHERE workflow=(SELECT workflow FROM processing_scope WHERE job_id=@id)
                """, ("id", id));
            var ids = new List<long>();
            using (var reader = scope.ExecuteReader())
                while (reader.Read()) ids.Add(reader.GetInt64(0));
            if (ids.Count > 0)
            {
                var changed = false;
                foreach (var stage in ids)
                {
                    using var control = Command(transaction, sql, ("id", stage), ("now", Now()));
                    changed |= control.ExecuteNonQuery() == 1;
                }
                return changed;
            }
            using var command = Command(transaction, sql, ("id", id), ("now", Now()));
            return command.ExecuteNonQuery() == 1;
        });
    }

    public ScanLease? Claim(TimeSpan duration) => Write<ScanLease?>(transaction =>
    {
        var now = Now();
        long jobId;
        Guid sourceId;
        int retries;
        bool recovered;
        JobKind kind;
        using (var select = Command(transaction, """
                   SELECT j.id, j.source_id, j.retries, j.state, j.kind FROM jobs j
                   WHERE (j.state=0 OR (j.state=3 AND j.due_at<=@now) OR (j.state=1 AND j.lease_until<=@now))
                     AND NOT EXISTS(SELECT 1 FROM archive_operations op WHERE (replace(json_extract(op.plan,'$.Source'),'-','')=j.source_id
                         OR replace(json_extract(op.plan,'$.Relocation.DestinationSource'),'-','')=j.source_id)
                         AND json_extract(op.plan,'$.Kind') IN(3,4) AND (op.state IN(2,6) OR op.state=3 AND EXISTS(
                             SELECT 1 FROM archive_operation_steps os WHERE os.operation=op.id AND os.role IN('replace-image','relocate') AND os.stage_identity IS NOT NULL)))
                     AND NOT EXISTS(SELECT 1 FROM processing_scope ps JOIN processing_scope prior ON prior.workflow=ps.workflow
                         JOIN jobs dependency ON dependency.id=prior.job_id
                         WHERE ps.job_id=j.id AND prior.job_id<j.id AND dependency.state<>4)
                     AND (j.kind<2 OR NOT EXISTS(SELECT 1 FROM jobs active
                         WHERE active.kind>=2 AND active.state=1 AND active.lease_until>@now))
                   ORDER BY j.id LIMIT 1
                   """, ("now", now)))
        using (var reader = select.ExecuteReader())
        {
            if (!reader.Read())
            {
                return null;
            }

            jobId = reader.GetInt64(0);
            sourceId = Guid.Parse(reader.GetString(1));
            retries = reader.GetInt32(2);
            recovered = reader.GetInt32(3) == (int)JobState.Running;
            kind = (JobKind)reader.GetInt32(4);
        }

        var token = Guid.NewGuid().ToString("N");
        using var update = Command(transaction, """
            UPDATE jobs SET state=1, started_at=COALESCE(started_at,@now), lease=@token,
                lease_until=@expiry WHERE id=@id;
            UPDATE sources SET last_attempt=@now WHERE id=@source AND @kind=0;
            """, ("now", now), ("token", token), ("expiry", now + (long)duration.TotalMilliseconds),
            ("id", jobId), ("source", Id(sourceId)), ("kind", (int)kind));
        update.ExecuteNonQuery();
        return new ScanLease(jobId, token, ReadSource(transaction.Connection!, transaction, sourceId), retries, recovered, kind);
    });

    private const string Fence = "id=@id AND state=1 AND lease=@token AND lease_until>@now";

    public bool Renew(ScanLease lease, TimeSpan duration) => Write(transaction =>
    {
        var now = Now();
        using var command = Command(transaction, $"UPDATE jobs SET lease_until=@expiry WHERE {Fence}",
            ("id", lease.JobId), ("token", lease.Token), ("now", now), ("expiry", now + (long)duration.TotalMilliseconds));
        return command.ExecuteNonQuery() == 1;
    });

    public bool ConfirmOnline(ScanLease lease, RootEvidence evidence) => WithLease(lease, (transaction, _) =>
        UpdateAvailability(transaction, lease.Source.Id, lease.Source.Binding, lease.Source.BoundPath,
            new SourceProbe(SourceAvailability.Available, evidence)));

    public WorkDirectory? NextDirectory(ScanLease lease)
    {
        using var connection = Open();
        using var command = Command(connection, $"""
            SELECT path_key, relative_path, stamp FROM directories
            WHERE job_id=@id AND done=0 AND EXISTS(SELECT 1 FROM jobs WHERE {Fence})
            ORDER BY path_key LIMIT 1
            """, ("id", lease.JobId), ("token", lease.Token), ("now", Now()));
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadDirectory(reader) : null;
    }

    public IReadOnlyList<WorkDirectory> CompletedDirectories(ScanLease lease, string? after, int size)
    {
        using var connection = Open();
        using var command = Command(connection, $"""
            SELECT path_key, relative_path, stamp FROM directories
            WHERE job_id=@id AND done=1 AND (@after IS NULL OR path_key>@after)
                AND EXISTS(SELECT 1 FROM jobs WHERE {Fence})
            ORDER BY path_key LIMIT @size
            """, ("id", lease.JobId), ("after", after), ("size", size), ("token", lease.Token), ("now", Now()));
        using var reader = command.ExecuteReader();
        var directories = new List<WorkDirectory>();
        while (reader.Read())
        {
            directories.Add(ReadDirectory(reader));
        }

        return directories;
    }

    private static WorkDirectory ReadDirectory(SqliteDataReader reader) =>
        new(reader.GetString(0), reader.GetString(1), Text(reader, 2));

    public bool Finish(ScanLease lease, bool partial, string? error) => WithLease(lease, (transaction, now) =>
    {
        using (var pending = Command(transaction, "SELECT 1 FROM directories WHERE job_id=@id AND done=0 LIMIT 1",
                   ("id", lease.JobId)))
        {
            if (pending.ExecuteScalar() is not null)
            {
                throw new InvalidOperationException("A scan has unprocessed directories.");
            }
        }

        using var update = Command(transaction, """
            UPDATE jobs SET state=4, ended_at=@now, partial=MAX(partial,@partial),
                errors=errors+@partial, last_error=COALESCE(last_error,@error), lease=NULL, lease_until=NULL
            WHERE id=@id;
            UPDATE sources SET authoritative_job=@id, last_success=@now
            WHERE id=@source AND binding=@binding AND @kind=0 AND (SELECT partial FROM jobs WHERE id=@id)=0
                AND NOT EXISTS(SELECT 1 FROM processing_scope WHERE job_id=@id);
            """, ("id", lease.JobId), ("now", now), ("partial", partial ? 1 : 0), ("error", error),
            ("source", Id(lease.Source.Id)), ("binding", lease.Source.Binding), ("kind", (int)lease.Kind));
        update.ExecuteNonQuery();
    });

    public bool Wait(ScanLease lease, string category, TimeSpan delay, SourceProbe? probe = null) =>
        WithLease(lease, (transaction, now) =>
        {
            if (probe is not null)
            {
                UpdateAvailability(transaction, lease.Source.Id, lease.Source.Binding, lease.Source.BoundPath, probe);
            }

            using var command = Command(transaction, """
                UPDATE jobs SET state=3, lease=NULL, lease_until=NULL, due_at=@due,
                    retries=MIN(retries+1,1000000), last_error=@error WHERE id=@id
                """, ("due", now + (long)delay.TotalMilliseconds), ("error", category), ("id", lease.JobId));
            command.ExecuteNonQuery();
        });

    public bool Fail(ScanLease lease, string category) => WithLease(lease, (transaction, now) =>
    {
        using var command = Command(transaction, """
            UPDATE jobs SET state=5, ended_at=@now, errors=errors+1, partial=1,
                last_error=@error, lease=NULL, lease_until=NULL WHERE id=@id
            """, ("now", now), ("error", category), ("id", lease.JobId));
        command.ExecuteNonQuery();
    });

    public void Release(ScanLease lease) => WithLease(lease, (transaction, _) =>
    {
        using var command = Command(transaction, "UPDATE jobs SET state=0, lease=NULL, lease_until=NULL WHERE id=@id",
            ("id", lease.JobId));
        command.ExecuteNonQuery();
    });

    private bool WithLease(ScanLease lease, Action<SqliteTransaction, long> action) => Write(transaction =>
    {
        var now = Now();
        using var check = Command(transaction, $"SELECT 1 FROM jobs WHERE {Fence}",
            ("id", lease.JobId), ("token", lease.Token), ("now", now));
        if (check.ExecuteScalar() is null)
        {
            return false;
        }

        action(transaction, now);
        return true;
    });
}
