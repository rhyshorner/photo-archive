using Microsoft.Data.Sqlite;
using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue : IBinaryStore
{
    private const string CurrentBinary = """
        b.revision=i.revision AND b.algorithm='SHA-256' AND b.version=1 AND b.size=i.size
        """;

    private const string BinaryStatusSql = """
        CASE WHEN b.id IS NULL THEN 0
             WHEN b.revision<>i.revision OR b.algorithm<>'SHA-256' OR b.version<>1 OR b.size<>i.size THEN 2
             ELSE b.status END
        """;

    public long EnqueueBinary(Guid sourceId, bool force) => Write(transaction =>
    {
        var source = ReadSource(transaction.Connection!, transaction, sourceId);
        using (var active = Command(transaction, "SELECT id,binary_force FROM jobs WHERE source_id=@source AND kind=2 AND state<4",
                   ("source", Id(sourceId))))
        using (var row = active.ExecuteReader())
        {
            if (row.Read())
            {
                if (force && !row.GetBoolean(1))
                {
                    throw new InventoryPolicyException("Finish or cancel the current hashing job before forcing a rehash.");
                }
                return row.GetInt64(0);
            }
        }
        using var insert = Command(transaction, """
            INSERT INTO jobs(source_id,binding,state,created_at,kind,binary_upper,binary_force)
            VALUES(@source,@binding,0,@now,2,
                (SELECT COALESCE(MAX(row_id),0) FROM occurrences WHERE source_id=@source AND binding=@binding),@force)
            RETURNING id
            """, ("source", Id(sourceId)), ("binding", source.Binding), ("now", Now()), ("force", force));
        return (long)insert.ExecuteScalar()!;
    });

    public IReadOnlyList<BinaryTarget> NextBinary(ScanLease lease, int limit)
    {
        using var connection = Open();
        using var command = Command(connection, $"""
            SELECT i.row_id,i.id,i.revision,i.relative_path,i.size,i.modified_ticks,i.created_ticks,i.attributes,
                j.binary_force,b.physical_identity,b.size,b.modified_ticks,b.created_ticks,b.attrs,b.link_count
            FROM jobs j JOIN sources s ON s.id=j.source_id
            JOIN occurrences i ON i.source_id=j.source_id AND i.binding=j.binding
            LEFT JOIN binary_current p ON p.occurrence_id=i.id
            LEFT JOIN binary_attempts b ON b.id=p.attempt_id AND b.status=1 AND {CurrentBinary}
            WHERE j.id=@id AND j.state=1 AND j.kind=2 AND j.lease=@token AND j.lease_until>@now
                AND i.binding=s.binding AND s.identity=@sourceIdentity AND i.last_job>=s.authoritative_job
                AND i.row_id>j.binary_cursor AND i.row_id<=j.binary_upper
             AND (NOT EXISTS(SELECT 1 FROM processing_scope ps WHERE ps.job_id=j.id) OR EXISTS(
            SELECT 1 FROM processing_scope ps WHERE ps.job_id=j.id AND
            (CASE WHEN instr(i.relative_path,'/')=0 THEN '' ELSE substr(i.relative_path,1,length(i.relative_path)-length(i.file_name)-1) END=ps.folder
            OR ps.recursive=1 AND (ps.folder='' OR substr(i.relative_path,1,length(ps.folder)+1)=ps.folder||'/'))))
            ORDER BY i.row_id LIMIT @limit
            """, ("id", lease.JobId), ("token", lease.Token), ("now", Now()),
            ("sourceIdentity", lease.Source.Evidence.Identity), ("limit", Math.Clamp(limit, 1, FingerprintProtocol.MaxBatch)));
        using var row = command.ExecuteReader();
        var targets = new List<BinaryTarget>();
        while (row.Read())
        {
            var stamp = row.IsDBNull(9) ? null : new BinaryStamp(row.GetString(9), row.GetInt64(10), row.GetInt64(11),
                NullableInt64(row, 12), (FileAttributes)row.GetInt32(13), (uint)row.GetInt64(14));
            targets.Add(new BinaryTarget(row.GetInt64(0), Guid.Parse(row.GetString(1)), row.GetInt64(2), row.GetString(3),
                row.GetInt64(4), row.GetInt64(5), NullableInt64(row, 6), (FileAttributes)row.GetInt32(7),
                row.GetBoolean(8), stamp));
        }
        return targets;
    }

    public bool CheckpointBinary(ScanLease lease, IReadOnlyList<BinaryResult> results)
    {
        if (lease.Kind != JobKind.Binary || results.Count is < 1 or > FingerprintProtocol.MaxBatch ||
            results.Zip(results.Skip(1)).Any(pair => pair.First.Target.Row >= pair.Second.Target.Row) ||
            results.Any(item => item.Outcome == HashOutcome.Verified &&
                (item.Digest?.Length != FingerprintProtocol.DigestBytes || item.Stamp?.Size != item.Target.Size)))
        {
            throw new ArgumentException("The binary checkpoint does not match the leased work.", nameof(results));
        }
        return WithLease(lease, (transaction, now) =>
        {
            using var job = Command(transaction, "SELECT binary_cursor,binary_upper FROM jobs WHERE id=@job AND kind=2",
                ("job", lease.JobId));
            long cursor;
            long upper;
            using (var row = job.ExecuteReader())
            {
                if (!row.Read())
                {
                    return;
                }
                cursor = row.GetInt64(0);
                upper = row.GetInt64(1);
            }
            if (results[^1].Target.Row > upper)
            {
                throw new InvalidOperationException("A binary checkpoint exceeds the job's occurrence range.");
            }

            long hashed = 0;
            long reused = 0;
            long errors = 0;
            long bytes = 0;
            string? issue = null;
            using var verify = CreateTargetValidator(transaction, lease);
            foreach (var result in results)
            {
                if (result.Target.Row <= cursor)
                {
                    continue;
                }
                if (!ValidateBinaryTarget(verify, result.Target))
                {
                    errors++;
                    issue = "BinaryInputChanged";
                    continue;
                }
                if (result.Outcome == HashOutcome.Reused)
                {
                    reused++;
                    continue;
                }

                var revision = result.Outcome == HashOutcome.Verified
                    ? RefreshObservedRevision(transaction, result)
                    : result.Target.Revision;
                PersistBinary(transaction, lease, result, revision, now);
                if (result.Outcome == HashOutcome.Verified)
                {
                    hashed++;
                    bytes = checked(bytes + result.Target.Size);
                }
                else
                {
                    errors++;
                    issue = result.Issue ?? "BinaryReadFailure";
                }
            }
            using var checkpoint = Command(transaction, """
                UPDATE jobs SET binary_cursor=@row,candidates=candidates+@hashed,skipped=skipped+@reused,
                    errors=errors+@errors,bytes_processed=bytes_processed+@bytes,
                    partial=MAX(partial,@partial),last_error=COALESCE(@issue,last_error)
                WHERE id=@job AND binary_cursor<@row
                """, ("row", results[^1].Target.Row), ("hashed", hashed), ("reused", reused), ("errors", errors),
                ("bytes", bytes), ("partial", errors > 0), ("issue", issue), ("job", lease.JobId));
            checkpoint.ExecuteNonQuery();
        });
    }

    private static SqliteCommand CreateTargetValidator(SqliteTransaction transaction, ScanLease lease)
    {
        var current = Command(transaction, """
            SELECT 1 FROM occurrences i JOIN sources s ON s.id=i.source_id
            WHERE i.id=@id AND i.source_id=@source AND i.row_id=@row AND i.revision=@revision AND i.size=@size
                AND i.modified_ticks=@modified AND i.created_ticks IS @created AND i.attributes=@attrs
                AND i.binding=@binding AND s.binding=i.binding AND s.identity=@identity AND s.availability=0
                AND i.last_job>=s.authoritative_job
            """, ("id", null), ("source", Id(lease.Source.Id)), ("row", null),
            ("revision", null), ("size", null), ("modified", null),
            ("created", null), ("attrs", null), ("binding", lease.Source.Binding),
            ("identity", lease.Source.Evidence.Identity));
        current.Prepare();
        return current;
    }

    private static bool ValidateBinaryTarget(SqliteCommand current, BinaryTarget target)
    {
        current.Parameters["@id"].Value = Id(target.OccurrenceId);
        current.Parameters["@row"].Value = target.Row;
        current.Parameters["@revision"].Value = target.Revision;
        current.Parameters["@size"].Value = target.Size;
        current.Parameters["@modified"].Value = target.ModifiedTicks;
        current.Parameters["@created"].Value = (object?)target.CreatedTicks ?? DBNull.Value;
        current.Parameters["@attrs"].Value = (int)target.Attributes;
        return current.ExecuteScalar() is not null;
    }

    private static long RefreshObservedRevision(SqliteTransaction transaction, BinaryResult result)
    {
        // A journal-qualified packet update establishes the expected digest for this unchanged visual occurrence.
        // Other full-byte changes still advance the revision even if inventory attributes match.
        using var update = Command(transaction, """
            UPDATE occurrences SET revision=revision+1
            WHERE id=@id AND revision=@revision AND (EXISTS(
                SELECT 1 FROM original_content_fences f WHERE f.occurrence=@id AND f.revision=@revision
                    AND (f.digest<>@digest OR f.physical_identity<>@physical))
                OR NOT EXISTS(SELECT 1 FROM original_content_fences f WHERE f.occurrence=@id AND f.revision=@revision) AND EXISTS(
                SELECT 1 FROM binary_attempts b WHERE b.occurrence_id=@id AND b.revision=@revision
                   AND b.status=1 AND b.algorithm=@algorithm AND b.version=@version
                   AND (b.digest<>@digest OR b.physical_identity<>@physical)
                ORDER BY b.id DESC LIMIT 1))
            RETURNING revision
            """, ("id", Id(result.Target.OccurrenceId)), ("revision", result.Target.Revision),
            ("algorithm", FingerprintProtocol.Algorithm), ("version", FingerprintProtocol.Version),
            ("digest", result.Digest), ("physical", result.Stamp!.PhysicalIdentity));
        return update.ExecuteScalar() is long advanced ? advanced : result.Target.Revision;
    }

    private static void PersistBinary(SqliteTransaction transaction, ScanLease lease, BinaryResult result, long revision, long now)
    {
        var stamp = result.Stamp;
        var status = result.Outcome switch
        {
            HashOutcome.Verified => BinaryStatus.Verified,
            HashOutcome.Stale => BinaryStatus.Stale,
            _ => BinaryStatus.Failed
        };
        using var attempt = Command(transaction, """
            INSERT INTO binary_attempts(job_id,occurrence_id,revision,algorithm,version,status,size,digest,finished_at,
                source_identity,physical_identity,modified_ticks,created_ticks,attrs,link_count,issue)
            VALUES(@job,@id,@revision,@algorithm,@version,@status,@size,@digest,@now,@source,@physical,
                @modified,@created,@attrs,@links,@issue) RETURNING id
            """, ("job", lease.JobId), ("id", Id(result.Target.OccurrenceId)), ("revision", revision),
            ("algorithm", FingerprintProtocol.Algorithm), ("version", FingerprintProtocol.Version),
            ("status", (int)status), ("size", result.Target.Size), ("digest", result.Digest),
            ("now", now), ("source", lease.Source.Evidence.Identity), ("physical", stamp?.PhysicalIdentity),
            ("modified", stamp?.ModifiedTicks), ("created", stamp?.CreatedTicks),
            ("attrs", (int?)stamp?.Attributes), ("links", (long?)stamp?.LinkCount), ("issue", result.Issue));
        var attemptId = (long)attempt.ExecuteScalar()!;
        using var pointer = Command(transaction, """
            INSERT INTO binary_current(occurrence_id,attempt_id) VALUES(@id,@attempt)
            ON CONFLICT(occurrence_id) DO UPDATE SET attempt_id=excluded.attempt_id
            """, ("id", Id(result.Target.OccurrenceId)), ("attempt", attemptId));
        pointer.ExecuteNonQuery();
    }

    private static long? NullableInt64(SqliteDataReader row, int column) =>
        row.IsDBNull(column) ? null : row.GetInt64(column);
}
