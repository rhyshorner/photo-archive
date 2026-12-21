using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.VisualIdentity;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue
{
    private const string KnownBinaryMembers = """
        CASE WHEN b.status=1 AND b.revision=i.revision AND b.algorithm='SHA-256' AND b.version=1 AND b.size=i.size
             THEN (SELECT COUNT(*) FROM binary_members bm WHERE bm.digest=b.digest AND bm.size=b.size)
             ELSE 0 END
        """;
    private const string HasVisualEquivalent = """
        CASE WHEN v.status=1 AND v.revision=i.revision AND v.size=i.size AND v.protocol=@visualProtocol THEN EXISTS(
            SELECT 1 FROM visual_members x WHERE x.protocol=v.protocol AND x.visual_digest=v.visual_digest
                AND x.occurrence_id<>i.id)
            ELSE 0 END
        """;
    private static readonly Meter Metrics = new("PhotoArchive.Inventory");
    private static readonly Histogram<int> BatchEntries = Metrics.CreateHistogram<int>("catalogue.checkpoint.entries");
    private static readonly Histogram<double> BatchDuration = Metrics.CreateHistogram<double>("catalogue.checkpoint.duration", "ms");

    private const string AvailabilitySql = """
        CASE WHEN i.binding <> s.binding THEN 3
             WHEN i.last_job < s.authoritative_job THEN 1
             WHEN s.availability <> 0 THEN 2 ELSE 0 END
        """;

    public Overview GetOverview()
    {
        using var connection = Open();
        using var command = Command(connection, """
            SELECT (SELECT COUNT(*) FROM sources),
                   (SELECT COUNT(*) FROM sources WHERE availability=0),
                   (SELECT COUNT(*) FROM occurrences),
                   (SELECT COUNT(*) FROM jobs WHERE state<4)
            """);
        using var reader = command.ExecuteReader();
        reader.Read();
        return new Overview(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt64(2), reader.GetInt32(3));
    }

    public InventoryPage GetInventory(InventoryFilter filter, string? after = null, int size = 100)
    {
        var cursor = after is null ? 0 : long.Parse(after, CultureInfo.InvariantCulture);
        var limit = Math.Clamp(size, 1, 500);
        var conditions = new List<string> { "i.row_id>@after" };
        var parameters = new List<(string, object?)> { ("after", cursor), ("limit", limit + 1) };
        if (filter.Geography is { } geography)
        {
            if (geography.State is { } geographicState)
            {
                conditions.Add($"({GeographicStateSql})=@geographicState");
                parameters.Add(("geographicState", (int)geographicState));
            }
            if (geography.Searchable is { } searchable)
            {
                conditions.Add($"(CASE WHEN ({GeographicCurrentSql}) AND g.searchable=1 THEN 1 ELSE 0 END)=@geographicAvailable");
                parameters.Add(("geographicAvailable", searchable));
            }
        }
        if (filter.SourceId is Guid source)
        {
            conditions.Add("i.source_id=@source");
            parameters.Add(("source", Id(source)));
        }

        if (!string.IsNullOrWhiteSpace(filter.FileName))
        {
            conditions.Add("filename_contains(i.file_name,@name)");
            parameters.Add(("name", filter.FileName.Trim()));
        }

        if (!string.IsNullOrWhiteSpace(filter.Extension))
        {
            conditions.Add("i.extension=@ext");
            parameters.Add(("ext", "." + filter.Extension.Trim().TrimStart('.').ToLowerInvariant()));
        }

        if (filter.Availability is FileAvailability availability)
        {
            conditions.Add($"({AvailabilitySql})=@status");
            parameters.Add(("status", (int)availability));
        }

        if (filter.Metadata is { } metadata)
        {
            var current = $"({MetadataStatusSql}) IN (1,2)";
            if (metadata.Status is { } status)
            {
                conditions.Add($"({MetadataStatusSql})=@metadataStatus");
                parameters.Add(("metadataStatus", (int)status));
            }
            if (metadata.Capture is { } capture)
            {
                conditions.Add($"({current} AND m.capture_date IS NOT NULL)=@capture");
                parameters.Add(("capture", capture));
            }
            if (metadata.Gps is { } gps)
            {
                conditions.Add($"({current} AND COALESCE(m.gps,0)=1)=@gps");
                parameters.Add(("gps", gps));
            }
            if (!string.IsNullOrWhiteSpace(metadata.Format))
            {
                conditions.Add("m.revision=i.revision AND i.binding=s.binding AND upper(m.detected_format)=@format");
                parameters.Add(("format", metadata.Format.Trim().ToUpperInvariant()));
            }
            if (!string.IsNullOrWhiteSpace(metadata.Camera))
            {
                conditions.Add($"{current} AND filename_contains(m.camera,@camera)");
                parameters.Add(("camera", metadata.Camera.Trim()));
            }
        }
        if(filter.Facial is { } facialStatus){conditions.Add($"({FacialStatusSql})=@facialStatus");parameters.Add(("facialStatus",(int)facialStatus));}
        if(filter.Faces is { } faceFilter)
        {
            if(faceFilter.Status is { } faceStatus){conditions.Add($"({FaceStatusSql})=@faceStatus");parameters.Add(("faceStatus",(int)faceStatus));}
            if(faceFilter.Present is bool present){conditions.Add($"({FaceStatusSql})=@facePresence");parameters.Add(("facePresence",present?0:1));}
        }
        if (filter.Binary is { } binary)
        {
            if (binary.Status is { } status)
            {
                conditions.Add($"({BinaryStatusSql})=@binaryStatus");
                parameters.Add(("binaryStatus", (int)status));
            }
            if (binary.Membership == DuplicateFilter.ExactDuplicate)
            {
                conditions.Add($"({KnownBinaryMembers})>=2");
            }
            else if (binary.Membership == DuplicateFilter.Unique)
            {
                conditions.Add($"({KnownBinaryMembers})=1");
            }
        }
        parameters.Add(("visualProtocol", VisualPolicy.Key));
        if (filter.Visual is { } visual)
        {
            if (visual.Status is { } status)
            {
                conditions.Add($"({VisualStatusSql})=@visualStatus");
                parameters.Add(("visualStatus", (int)status));
            }
            if (visual.HasPerceptual is bool perceptual)
            {
                conditions.Add($"(({VisualStatusSql})=1 AND v.perceptual IS NOT NULL)=@perceptual");
                parameters.Add(("perceptual", perceptual));
            }
            if (visual.Equivalent)
            {
                conditions.Add($"({HasVisualEquivalent})=1");
            }
        }

        using var connection = Open();
        using var command = Command(connection, $"""
            SELECT i.row_id, i.id, i.source_id, s.name, i.relative_path, i.file_name, i.extension, i.format,
                   i.size, i.created_ticks, i.modified_ticks, i.attributes, i.first_seen, i.last_seen,
                   i.revision, ({AvailabilitySql}), i.last_job, ({MetadataStatusSql}),
                   m.detected_format,m.capture_date,m.width,m.height,m.camera,m.gps,
                   ({BinaryStatusSql}),({KnownBinaryMembers}),({VisualStatusSql}),
                   ({VisualStatusSql})=1 AND v.perceptual IS NOT NULL,({HasVisualEquivalent}),
                   CASE WHEN ({GeographicCurrentSql}) AND g.searchable=1 THEN 1 ELSE 0 END,
                   CASE WHEN r.id IS NULL OR json_extract(r.record_json,'$.Result.Outcome')=3 THEN NULL
                        WHEN r.source_id<>i.source_id OR r.generation<>s.temporal_generation OR ts.policy IS NULL OR r.policy<>ts.policy OR json_extract(r.record_json,'$.Algorithm')<>'contextual-observed-location-v3' THEN 'Location inference: stale; recalculate'
                        WHEN json_extract(r.record_json,'$.Result.Outcome')=1 THEN 'Location inference: insufficient evidence'
                        WHEN json_extract(r.record_json,'$.Result.Outcome')=2 THEN 'Location inference: conflicting evidence'
                        WHEN td.evidence_key=r.evidence_key AND td.decision=1 THEN 'Location suggestion: manually confirmed; inspect provenance'
                        WHEN td.evidence_key=r.evidence_key AND td.decision=2 THEN 'Location suggestion: manually rejected'
                        ELSE 'Location suggestion: unreviewed; inspect evidence' END,({FaceStatusSql}),COALESCE(json_array_length(fr.result,'$.Faces'),0),({FacialStatusSql})
            FROM occurrences i JOIN sources s ON s.id=i.source_id
            LEFT JOIN metadata_current m ON m.occurrence_id=i.id
            LEFT JOIN facial_current ec ON ec.occurrence_id=i.id LEFT JOIN facial_runs er ON er.id=ec.run_id
            LEFT JOIN face_current fc ON fc.occurrence_id=i.id LEFT JOIN face_runs fr ON fr.id=fc.run_id
            LEFT JOIN geographic_current g ON g.occurrence_id=i.id
            LEFT JOIN binary_current p ON p.occurrence_id=i.id
            LEFT JOIN binary_attempts b ON b.id=p.attempt_id
            LEFT JOIN visual_current c ON c.occurrence_id=i.id
            LEFT JOIN visual_runs v ON v.id=c.run_id
            LEFT JOIN temporal_current tc ON tc.occurrence_id=i.id LEFT JOIN temporal_runs r ON r.id=tc.run_id
            LEFT JOIN temporal_settings ts ON ts.source_id=i.source_id LEFT JOIN temporal_decisions td ON td.occurrence_id=i.id
            WHERE {string.Join(" AND ", conditions)} ORDER BY i.row_id LIMIT @limit
            """, parameters.ToArray());
        using var reader = command.ExecuteReader();
        var items = new List<InventoryItem>(limit);
        var last = cursor;
        while (reader.Read())
        {
            if (items.Count == limit)
            {
                return new InventoryPage(items, last.ToString(CultureInfo.InvariantCulture));
            }

            last = reader.GetInt64(0);
            var metadataState = (MetadataStatus)reader.GetInt32(17);
            var projection = metadataState is MetadataStatus.Pending or MetadataStatus.Stale ? null :
                new MetadataProjection(Text(reader, 18), Text(reader, 19), reader.IsDBNull(20) ? null : reader.GetInt32(20),
                    reader.IsDBNull(21) ? null : reader.GetInt32(21), Text(reader, 22), reader.GetBoolean(23));
            items.Add(new InventoryItem(Guid.Parse(reader.GetString(1)), Guid.Parse(reader.GetString(2)),
                reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetString(6),
                reader.GetString(7), reader.GetInt64(8), reader.IsDBNull(9) ? null : Utc(reader.GetInt64(9)),
                Utc(reader.GetInt64(10)), (FileAttributes)reader.GetInt32(11), Time(reader.GetInt64(12)),
                Time(reader.GetInt64(13)), reader.GetInt64(14), (FileAvailability)reader.GetInt32(15),
                reader.GetInt64(16), metadataState, projection, (BinaryStatus)reader.GetInt32(24), reader.GetInt64(25),
                (VisualStatus)reader.GetInt32(26), reader.GetBoolean(27), reader.GetBoolean(28), reader.GetBoolean(29), Text(reader, 30), (PhotoArchive.Application.Faces.FaceStatus)reader.GetInt32(31),reader.GetInt32(32),(PhotoArchive.Application.Faces.FacialStatus)reader.GetInt32(33)));
        }

        return new InventoryPage(items, null);
    }

    public bool SaveCheckpoint(ScanLease lease, Checkpoint checkpoint)
    {
        if (checkpoint.Candidates.Count + checkpoint.Children.Count > ScanWorker.BatchSize)
        {
            throw new ArgumentException("The checkpoint exceeds the transaction batch limit.", nameof(checkpoint));
        }

        var started = Stopwatch.GetTimestamp();
        var committed = WithLease(lease, (transaction, now) =>
        {
            using var directory = Command(transaction, """
                UPDATE directories SET stamp=COALESCE(stamp,@stamp), done=@done
                WHERE job_id=@id AND path_key=@key AND done=0 RETURNING stamp
                """, ("id", lease.JobId), ("key", checkpoint.Directory.Key), ("stamp", checkpoint.InitialStamp),
                ("done", checkpoint.FinishDirectory));
            if (directory.ExecuteScalar() is not string originalStamp)
            {
                return;
            }

            using var recursion = Command(transaction, "SELECT recursive FROM processing_scope WHERE job_id=@id", ("id", lease.JobId));
            var recursive = recursion.ExecuteScalar();
            AddDirectories(transaction, lease.JobId, recursive is long value && value == 0 ? [] : checkpoint.Children);
            var observed = UpsertCandidates(transaction, lease, checkpoint.Candidates, now);
            var changed = !string.Equals(originalStamp, checkpoint.InitialStamp, StringComparison.Ordinal);
            using var progress = Command(transaction, """
                UPDATE jobs SET candidates=candidates+@observed, directories=directories+@complete,
                    skipped=skipped+@skipped, errors=errors+@errors, partial=MAX(partial,@partial),
                    last_error=COALESCE(@category,last_error)
                WHERE id=@id
                """, ("id", lease.JobId), ("observed", observed), ("complete", checkpoint.FinishDirectory ? 1 : 0),
                ("skipped", checkpoint.Skipped), ("errors", checkpoint.Errors),
                ("partial", changed || checkpoint.Errors > 0),
                ("category", checkpoint.Error ?? (changed ? "DirectoryChangedDuringReplay" : null)));
            progress.ExecuteNonQuery();
        });
        if (committed)
        {
            BatchEntries.Record(checkpoint.Candidates.Count + checkpoint.Children.Count);
            BatchDuration.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }

        return committed;
    }

    private static void AddDirectories(SqliteTransaction transaction, long job, IReadOnlyList<WorkDirectory> children)
    {
        if (children.Count == 0)
        {
            return;
        }

        using var command = Command(transaction, """
            INSERT INTO directories(job_id,path_key,relative_path) VALUES(@id,@key,@path)
            ON CONFLICT(job_id,path_key) DO NOTHING
            """, ("id", job), ("key", ""), ("path", ""));
        foreach (var child in children)
        {
            command.Parameters["@key"].Value = child.Key;
            command.Parameters["@path"].Value = child.RelativePath;
            command.ExecuteNonQuery();
        }
    }

    private static int UpsertCandidates(SqliteTransaction transaction, ScanLease lease, IReadOnlyList<Candidate> candidates, long now)
    {
        if (candidates.Count == 0)
        {
            return 0;
        }

        var source = Id(lease.Source.Id);
        using var seen = Command(transaction, """
            SELECT last_job FROM occurrences WHERE source_id=@source AND binding=@binding AND path_key=@key
            """, ("source", source), ("binding", lease.Source.Binding), ("key", ""));
        using var upsert = Command(transaction, """
            INSERT INTO occurrences(id,source_id,binding,path_key,relative_path,file_name,extension,format,
                                    size,created_ticks,modified_ticks,attributes,first_seen,last_seen,last_job)
            VALUES(@occurrence,@source,@binding,@key,@path,@name,@ext,@format,@size,@created,@modified,@attrs,@now,@now,@job)
            ON CONFLICT(source_id,binding,path_key) DO UPDATE SET
                relative_path=excluded.relative_path, file_name=excluded.file_name, extension=excluded.extension,
                format=excluded.format, size=excluded.size, created_ticks=excluded.created_ticks,
                modified_ticks=excluded.modified_ticks, attributes=excluded.attributes, last_seen=excluded.last_seen,
                last_job=excluded.last_job, revision=occurrences.revision+CASE
                    WHEN occurrences.relative_path IS NOT excluded.relative_path
                      OR occurrences.size IS NOT excluded.size
                      OR occurrences.created_ticks IS NOT excluded.created_ticks
                      OR occurrences.modified_ticks IS NOT excluded.modified_ticks
                      OR occurrences.attributes IS NOT excluded.attributes
                      OR occurrences.last_job < (SELECT authoritative_job FROM sources WHERE id=@source)
                    THEN 1 ELSE 0 END
            """, ("occurrence", ""), ("source", source), ("binding", lease.Source.Binding), ("key", ""),
            ("path", ""), ("name", ""), ("ext", ""), ("format", ""), ("size", 0L), ("created", null),
            ("modified", 0L), ("attrs", 0), ("now", now), ("job", lease.JobId));
        seen.Prepare();
        upsert.Prepare();
        var number = 0;
        foreach (var candidate in candidates)
        {
            seen.Parameters["@key"].Value = candidate.Key;
            if (!Equals(seen.ExecuteScalar(), lease.JobId))
            {
                number++;
            }

            var file = candidate.File;
            upsert.Parameters["@occurrence"].Value = Id(Guid.NewGuid());
            upsert.Parameters["@key"].Value = candidate.Key;
            upsert.Parameters["@path"].Value = candidate.RelativePath;
            upsert.Parameters["@name"].Value = file.Name;
            upsert.Parameters["@ext"].Value = candidate.Extension;
            upsert.Parameters["@format"].Value = candidate.Format;
            upsert.Parameters["@size"].Value = file.Size;
            upsert.Parameters["@created"].Value = (object?)file.CreatedAt?.UtcTicks ?? DBNull.Value;
            upsert.Parameters["@modified"].Value = file.ModifiedAt.UtcTicks;
            upsert.Parameters["@attrs"].Value = (int)file.Attributes;
            upsert.ExecuteNonQuery();
        }

        return number;
    }

    private static DateTimeOffset Utc(long ticks) => new(ticks, TimeSpan.Zero);
}
