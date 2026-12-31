using Microsoft.Data.Sqlite;
using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.VisualIdentity;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue : IVisualStore
{
    private const string VisualStatusSql = """
        CASE WHEN v.id IS NULL THEN 0 WHEN v.revision<>i.revision OR v.size<>i.size OR v.protocol<>@visualProtocol THEN 5
            ELSE v.status END
        """;

    public VisualPolicy VisualPolicy { get; }

    public long EnqueueVisual(Guid sourceId, bool force) => Write(transaction =>
    {
        var source = ReadSource(transaction.Connection!, transaction, sourceId);
        using (var existing = Command(transaction, """
            SELECT id,visual_force FROM jobs WHERE source_id=@source AND kind=3 AND state<4
            """, ("source", Id(sourceId))))
        using (var row = existing.ExecuteReader())
        {
            if (row.Read())
            {
                if (force && !row.GetBoolean(1))
                {
                    throw new InventoryPolicyException("Finish or cancel the current visual job before forcing reprocessing.");
                }
                return row.GetInt64(0);
            }
        }
        using var insert = Command(transaction, """
            INSERT INTO jobs(source_id,binding,state,created_at,kind,visual_upper,visual_force,visual_protocol)
            VALUES(@source,@binding,0,@now,3,
                (SELECT COALESCE(MAX(row_id),0) FROM occurrences WHERE source_id=@source AND binding=@binding),@force,@protocol)
            RETURNING id
            """, ("source", Id(sourceId)), ("binding", source.Binding), ("now", Now()), ("force", force),
            ("protocol", VisualPolicy.Key));
        return (long)insert.ExecuteScalar()!;
    });

    public bool IsVisualJobCompatible(ScanLease lease)
    {
        using var connection = Open();
        using var command = Command(connection, "SELECT visual_protocol FROM jobs WHERE id=@id AND kind=3", ("id", lease.JobId));
        return string.Equals(command.ExecuteScalar() as string, VisualPolicy.Key, StringComparison.Ordinal);
    }

    public IReadOnlyList<VisualTarget> NextVisual(ScanLease lease)
    {
        using var connection = Open();
        using var command = Command(connection, $"""
            SELECT i.row_id,i.id,i.revision,i.relative_path,i.size,i.modified_ticks,i.created_ticks,i.attributes,
                j.visual_force,b.physical_identity,b.size,b.modified_ticks,b.created_ticks,b.attrs,b.link_count,b.digest,
                v.physical_identity,v.size,v.modified_ticks,v.created_ticks,v.attrs,v.link_count,v.status,v.binary_digest,
                v.protocol=@protocol, retry.prior_job IS NOT NULL
            FROM jobs j JOIN sources s ON s.id=j.source_id
            LEFT JOIN processing_retry retry ON retry.job_id=j.id
            JOIN occurrences i ON i.source_id=j.source_id AND i.binding=j.binding
            LEFT JOIN binary_current p ON p.occurrence_id=i.id
            LEFT JOIN binary_attempts b ON b.id=p.attempt_id AND b.status=1 AND {CurrentBinary}
            LEFT JOIN visual_current c ON c.occurrence_id=i.id
            LEFT JOIN visual_runs v ON v.id=c.run_id AND v.revision=i.revision AND v.size=i.size
            WHERE j.id=@job AND j.state=1 AND j.kind=3 AND j.lease=@lease AND j.lease_until>@now AND j.visual_protocol=@protocol
                AND i.binding=s.binding AND s.identity=@identity AND i.last_job>=s.authoritative_job
                AND i.row_id>j.visual_cursor AND i.row_id<=j.visual_upper
                AND ({RetryTargetSql})
             AND (NOT EXISTS(SELECT 1 FROM processing_scope ps WHERE ps.job_id=j.id) OR EXISTS(
            SELECT 1 FROM processing_scope ps WHERE ps.job_id=j.id AND
            (CASE WHEN instr(i.relative_path,'/')=0 THEN '' ELSE substr(i.relative_path,1,length(i.relative_path)-length(i.file_name)-1) END=ps.folder
            OR ps.recursive=1 AND (ps.folder='' OR substr(i.relative_path,1,length(ps.folder)+1)=ps.folder||'/'))))
            ORDER BY i.row_id LIMIT @limit
            """, ("job", lease.JobId), ("lease", lease.Token), ("now", Now()),
            ("identity", lease.Source.Evidence.Identity), ("protocol", VisualPolicy.Key), ("limit", VisualPolicy.BatchSize));
        using var reader = command.ExecuteReader();
        var result = new List<VisualTarget>();
        while (reader.Read())
        {
            var file = new BinaryTarget(reader.GetInt64(0), Guid.Parse(reader.GetString(1)), reader.GetInt64(2),
                reader.GetString(3), reader.GetInt64(4), reader.GetInt64(5), NullableInt64(reader, 6),
                (FileAttributes)reader.GetInt32(7), reader.GetBoolean(8), ReadVisualStamp(reader, 9));
            result.Add(new VisualTarget(file, Blob(reader, 15), ReadVisualStamp(reader, 16),
                reader.IsDBNull(22) ? null : (VisualStatus)reader.GetInt32(22), Blob(reader, 23),
                !reader.IsDBNull(24) && reader.GetBoolean(24), reader.GetBoolean(25)));
        }
        return result;
    }

    public VisualEvidence? ReusableVisual(byte[] binary, long size)
    {
        using var connection = Open();
        using var command = Command(connection, """
            SELECT width,height,visual_digest,perceptual,format FROM visual_runs
            WHERE status=1 AND protocol=@protocol AND binary_digest=@digest AND size=@size ORDER BY id LIMIT 1
            """, ("protocol", VisualPolicy.Key), ("digest", binary), ("size", size));
        using var reader = command.ExecuteReader();
        return reader.Read() ? new VisualEvidence(VisualStatus.Complete,
            new VisualFingerprint(reader.GetInt32(0), reader.GetInt32(1), (byte[])reader[2],
                ReadPerceptual(reader, 3), reader.GetString(4)), null) : null;
    }

    public bool CheckpointVisual(ScanLease lease, IReadOnlyList<VisualResult> results)
    {
        if (lease.Kind != JobKind.Visual || results.Count is < 1 or > VisualPolicy.BatchSize ||
            results.Zip(results.Skip(1)).Any(pair => pair.First.Target.File.Row >= pair.Second.Target.File.Row) ||
            results.Any(item => !item.Unchanged && item.Evidence.Status == VisualStatus.Complete &&
                (item.Evidence.Fingerprint?.Digest.Length != 32 || item.Binary?.Length != 32 || item.Stamp is null)))
        {
            throw new ArgumentException("The visual checkpoint does not match the leased work.", nameof(results));
        }
        return WithLease(lease, (transaction, now) =>
        {
            using var job = Command(transaction, """
                SELECT visual_cursor,visual_upper FROM jobs WHERE id=@job AND kind=3 AND visual_protocol=@protocol
                """, ("job", lease.JobId), ("protocol", VisualPolicy.Key));
            long cursor;
            using (var reader = job.ExecuteReader())
            {
                if (!reader.Read() || results[^1].Target.File.Row > reader.GetInt64(1))
                {
                    throw new InvalidOperationException("A visual checkpoint exceeds the job's occurrence range.");
                }
                cursor = reader.GetInt64(0);
            }
            long accepted = 0, reused = 0, unsupported = 0, errors = 0, pixels = 0;
            string? issue = null;
            using var verify = CreateTargetValidator(transaction, lease);
            foreach (var result in results)
            {
                if (result.Target.File.Row <= cursor)
                {
                    continue;
                }
                if (!ValidateBinaryTarget(verify, result.Target.File))
                {
                    errors++;
                    issue = "VisualInputChanged";
                    continue;
                }
                if (result.Unchanged)
                {
                    reused++;
                    continue;
                }
                var revision = result.Target.File.Revision;
                if (result.Binary is { } digest && result.Stamp is { } stamp)
                {
                    revision = RefreshObservedRevision(transaction,
                        new BinaryResult(result.Target.File, HashOutcome.Verified, stamp, digest));
                    if (revision == result.Target.File.Revision)
                    {
                        revision = AdvanceVisualRevision(transaction, result, digest, stamp);
                    }
                }
                PersistVisual(transaction, lease, result, revision, now);
                if (result.Evidence.Fingerprint is { } fingerprint)
                {
                    accepted++;
                    if (result.Shared)
                    {
                        reused++;
                    }
                    else
                    {
                        pixels += (long)fingerprint.Width * fingerprint.Height;
                    }
                }
                else
                {
                    issue = result.Evidence.Issue;
                    if (result.Evidence.Status is VisualStatus.Unsupported or VisualStatus.Deferred)
                    {
                        unsupported++;
                    }
                    else
                    {
                        errors++;
                    }
                }
            }
            using var update = Command(transaction, """
                UPDATE jobs SET visual_cursor=@row,candidates=candidates+@accepted,skipped=skipped+@reused,
                    errors=errors+@errors,visual_unsupported=visual_unsupported+@unsupported,
                    visual_pixels=visual_pixels+@pixels,partial=MAX(partial,@partial),
                    last_error=COALESCE(@issue,last_error)
                WHERE id=@job AND visual_cursor<@row
                """, ("row", results[^1].Target.File.Row), ("accepted", accepted), ("reused", reused),
                ("errors", errors), ("unsupported", unsupported), ("pixels", pixels),
                ("partial", errors > 0 || unsupported > 0), ("issue", issue), ("job", lease.JobId));
            update.ExecuteNonQuery();
        });
    }

    private static long AdvanceVisualRevision(SqliteTransaction transaction, VisualResult result, byte[] digest, BinaryStamp stamp)
    {
        var file = result.Target.File;
        // RefreshObservedRevision already validates a journal-qualified original-content fence against this exact digest and identity.
        using var command = Command(transaction, """
            UPDATE occurrences SET revision=revision+1 WHERE id=@id AND revision=@revision
            AND NOT EXISTS(SELECT 1 FROM original_content_fences f WHERE f.occurrence=@id AND f.revision=@revision) AND EXISTS(
                SELECT 1 FROM visual_current c JOIN visual_runs v ON v.id=c.run_id WHERE c.occurrence_id=@id
                    AND v.revision=@revision AND (v.binary_digest<>@digest OR v.physical_identity<>@physical))
            RETURNING revision
            """, ("id", Id(file.OccurrenceId)), ("revision", file.Revision), ("digest", digest),
            ("physical", stamp.PhysicalIdentity));
        return command.ExecuteScalar() is long advanced ? advanced : file.Revision;
    }

    private void PersistVisual(SqliteTransaction transaction, ScanLease lease, VisualResult result, long revision, long now)
    {
        var file = result.Target.File;
        var fingerprint = result.Evidence.Fingerprint;
        var stamp = result.Stamp;
        using var insert = Command(transaction, """
            INSERT INTO visual_runs(job_id,occurrence_id,revision,protocol,canonical_version,perceptual_version,status,size,
                finished_at,source_identity,physical_identity,modified_ticks,created_ticks,attrs,link_count,
                binary_digest,visual_digest,perceptual,width,height,format,issue,shared)
            VALUES(@job,@id,@revision,@protocol,@canonical,@algorithm,@status,@size,@now,@source,@physical,@modified,
                @created,@attrs,@links,@binary,@visual,@perceptual,@width,@height,@format,@issue,@shared)
            RETURNING id
            """, ("job", lease.JobId), ("id", Id(file.OccurrenceId)), ("revision", revision), ("protocol", VisualPolicy.Key),
            ("canonical", VisualPolicy.CanonicalVersion), ("algorithm", VisualPolicy.PerceptualVersion),
            ("status", (int)result.Evidence.Status), ("size", file.Size), ("now", now), ("source", lease.Source.Evidence.Identity),
            ("physical", stamp?.PhysicalIdentity), ("modified", stamp?.ModifiedTicks), ("created", stamp?.CreatedTicks),
            ("attrs", (int?)stamp?.Attributes), ("links", (long?)stamp?.LinkCount), ("binary", result.Binary),
            ("visual", fingerprint?.Digest), ("perceptual", fingerprint?.Perceptual is ulong hash ? unchecked((long)hash) : null),
            ("width", fingerprint?.Width), ("height", fingerprint?.Height), ("format", fingerprint?.Format),
            ("issue", result.Evidence.Issue), ("shared", result.Shared));
        var run = (long)insert.ExecuteScalar()!;
        using var remove = Command(transaction, """
            DELETE FROM visual_bands WHERE run_id=(SELECT run_id FROM visual_current WHERE occurrence_id=@id)
            """, ("id", Id(file.OccurrenceId)));
        remove.ExecuteNonQuery();
        using var pointer = Command(transaction, """
            INSERT INTO visual_current(occurrence_id,run_id) VALUES(@id,@run)
            ON CONFLICT(occurrence_id) DO UPDATE SET run_id=excluded.run_id
            """, ("id", Id(file.OccurrenceId)), ("run", run));
        pointer.ExecuteNonQuery();
        if (fingerprint?.Perceptual is ulong perceptual)
        {
            using var bands = Command(transaction, """
                INSERT INTO visual_bands(band,value,run_id) VALUES(0,@a,@id),(1,@b,@id),(2,@c,@id),(3,@d,@id)
                """, ("a", CanonicalPixels.Band(perceptual, 0)), ("b", CanonicalPixels.Band(perceptual, 1)),
                ("c", CanonicalPixels.Band(perceptual, 2)), ("d", CanonicalPixels.Band(perceptual, 3)), ("id", run));
            bands.ExecuteNonQuery();
        }
    }

    private static byte[]? Blob(SqliteDataReader reader, int column) => reader.IsDBNull(column) ? null : (byte[])reader[column];
    private static ulong? ReadPerceptual(SqliteDataReader reader, int column) =>
        reader.IsDBNull(column) ? null : unchecked((ulong)reader.GetInt64(column));
    private static BinaryStamp? ReadVisualStamp(SqliteDataReader reader, int column) =>
        reader.IsDBNull(column) ? null : new BinaryStamp(reader.GetString(column), reader.GetInt64(column + 1),
            reader.GetInt64(column + 2), NullableInt64(reader, column + 3), (FileAttributes)reader.GetInt32(column + 4),
            (uint)reader.GetInt64(column + 5));
}
