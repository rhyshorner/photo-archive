using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.Places;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue
{
    private const string TemporalScopeSql = """
        (@folder='' AND (@recursive=1 OR instr(path,'/')=0) OR @folder<>'' AND substr(path,1,length(@folder)+1)=@folder||'/'
        AND (@recursive=1 OR instr(substr(path,length(@folder)+2),'/')=0))
        """;
    private const string TemporalCurrentSql = """
        r.source_id=i.source_id AND r.generation=s.temporal_generation AND r.policy=ts.policy AND i.revision=json_extract(r.record_json,'$.Revision')
        AND i.binding=s.binding AND i.last_job>=s.authoritative_job AND (r.used_pack=0 OR r.pack IS @pack)
        AND json_extract(r.record_json,'$.Algorithm')='contextual-observed-location-v3'
        """;
    private static string TemporalHash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private long TemporalGeneration(Guid source)
    { using var c = Open(); using var q = Command(c, "SELECT temporal_generation FROM sources WHERE id=@source", ("source", Id(source))); return (long)q.ExecuteScalar()!; }

    private sealed record TemporalJob(long Id, TemporalLocationPolicy Policy, string? Pack, long Generation, long IndexCursor,
        long Cursor, long Upper, bool Ready, string Folder, bool Recursive, bool Force);
    private TemporalJob ReadTemporalJob(ScanLease lease)
    {
        using var c = Open(); using var q = Command(c, """
            SELECT t.configuration,t.pack,t.generation,t.index_cursor,t.cursor,t.upper_row,t.ready,p.folder,p.recursive,j.metadata_force
            FROM temporal_jobs t JOIN processing_scope p ON p.job_id=t.job_id JOIN jobs j ON j.id=t.job_id WHERE t.job_id=@id
            """, ("id", lease.JobId)); using var r = q.ExecuteReader(); if (!r.Read()) throw new ArchiveReadException("TemporalConfigurationMissing");
        return new(lease.JobId, JsonSerializer.Deserialize<TemporalLocationPolicy>(r.GetString(0))!, Text(r, 1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetInt64(5), r.GetBoolean(6), r.GetString(7), r.GetBoolean(8), r.GetBoolean(9));
    }
    private IReadOnlyList<TemporalLocationInput> TemporalInputBatch(ScanLease lease, TemporalJob job, CancellationToken cancellation)
    {
        using var c = Open(); using var q = Command(c, $"""
            SELECT i.row_id,i.id,i.revision,i.file_name,i.relative_path,m.run_id,mr.record_json,
                i.binding=s.binding AND i.last_job>=s.authoritative_job AND (m.run_id IS NULL OR m.revision=i.revision AND m.status IN(1,2))
            FROM occurrences i JOIN sources s ON s.id=i.source_id LEFT JOIN metadata_current m ON m.occurrence_id=i.id
            LEFT JOIN metadata_runs mr ON mr.id=m.run_id WHERE {GeographicScopeSql} AND i.row_id>@after AND i.row_id<=@upper ORDER BY i.row_id LIMIT 64
            """, ("source", Id(lease.Source.Id)), ("folder", job.Folder), ("recursive", job.Recursive), ("after", job.IndexCursor), ("upper", job.Upper));
        var rows = new List<(long Row, Guid Id, long Revision, string Name, string Path, long? Run, MetadataRecord? Metadata, bool Current)>();
        using (var r = q.ExecuteReader()) while (r.Read()) rows.Add((r.GetInt64(0), Guid.Parse(r.GetString(1)), r.GetInt64(2), r.GetString(3), r.GetString(4),
            r.IsDBNull(5) ? null : r.GetInt64(5), r.IsDBNull(6) ? null : JsonSerializer.Deserialize<MetadataRecord>(r.GetString(6)), !r.IsDBNull(7) && r.GetBoolean(7)));
        var inputs = new List<TemporalLocationInput>();
        foreach (var row in rows)
        {
            cancellation.ThrowIfCancellationRequested(); var geography = ReadGeography(row.Id);
            var projection = geography?.Projection ?? (row.Metadata is null ? null : GeographicProjector.Project(row.Metadata));
            var capture = TemporalLocationInference.Capture(row.Current ? row.Metadata : null);
            var places = new List<TemporalPlace>(); var placeRows = 0;
            using (var placeQuery = Command(c, $"SELECT p.record_json {AssociationJoins} WHERE i.id=@id AND p.archived=0 AND ({AssociationStateSql})=1 AND NOT ({AssociationReview}) ORDER BY p.id LIMIT 33", ("id", Id(row.Id))))
            using (var r = placeQuery.ExecuteReader()) while (r.Read())
            {
                placeRows++;
                var place = JsonSerializer.Deserialize<SavedPlace>(r.GetString(0))!;
                var match = PlaceMatcher.Match(place, geography, row.Metadata, row.Revision, row.Run, DateTimeOffset.UnixEpoch);
                if (match.Spatial == PlaceSpatialState.Inside && match.Temporal is PlaceTemporalState.Within or PlaceTemporalState.Unrestricted)
                    places.Add(new(place.Id, place.Name, place.DefinitionRevision, place.Definition.Start, place.Definition.End, place.Definition));
            }
            var placeLimitExceeded = placeRows > 32;
            if (placeLimitExceeded) places.Clear();
            var enrichment = ReadEnrichment(row.Id, job.Pack); if (enrichment?.Current != true) enrichment = null;
            var context = ReadLocationContext(row.Id);
            var snapshot = TemporalHash(JsonSerializer.Serialize(new { row.Revision, row.Run, row.Metadata, Geography = geography, Places = places, PlaceLimitExceeded = placeLimitExceeded, Enrichment = enrichment, Context = context }));
            inputs.Add(new(row.Row, row.Id, row.Revision, row.Run, row.Name, row.Path, capture, projection,
                row.Current && (geography is null || geography.Current), places, enrichment, snapshot, lease.Source.Id, context, placeLimitExceeded));
        }
        return inputs;
    }

    public async Task ProcessTemporalLocationsAsync(ScanLease lease, CancellationToken cancellation)
    {
        var resets = 0;
        while (true)
        {
            cancellation.ThrowIfCancellationRequested(); var job = ReadTemporalJob(lease); job.Policy.Validate();
            var generation = TemporalGeneration(lease.Source.Id);
            if (job.Generation != generation)
            {
                if (++resets > 4) throw new ArchiveReadException("TemporalEvidenceChangingRetryLater");
                if (!WithLease(lease, (t, _) =>
                {
                    using var reset = Command(t, """
                        DELETE FROM contextual_keys WHERE job_id=@job;
                        UPDATE temporal_jobs SET generation=@generation,index_cursor=0,cursor=0,ready=0,
                            upper_row=(SELECT COALESCE(MAX(row_id),0) FROM occurrences WHERE source_id=@source) WHERE job_id=@job;
                        UPDATE jobs SET candidates=0,skipped=0,visual_unsupported=0 WHERE id=@job;
                        """, ("generation", generation), ("source", Id(lease.Source.Id)), ("job", lease.JobId)); reset.ExecuteNonQuery();
                })) return;
                continue;
            }
            if (!job.Ready)
            {
                var inputs = TemporalInputBatch(lease, job, cancellation);
                if (!WithLease(lease, (t, _) =>
                {
                    VerifyTemporalGeneration(t, lease, job);
                    foreach (var input in inputs)
                    {
                        SaveContextKeys(t, input, job.Id, generation, job.Policy);
                        using var save = Command(t, """
                            INSERT INTO temporal_inputs VALUES(@id,@row,@source,@generation,@clock,@captured,@reference,@path,@json)
                            ON CONFLICT(occurrence_id) DO UPDATE SET occurrence_row=excluded.occurrence_row,generation=excluded.generation,
                                clock=excluded.clock,captured=excluded.captured,reference=excluded.reference,path=excluded.path,record_json=excluded.record_json
                            """, ("id", Id(input.Occurrence)), ("row", input.Row), ("source", Id(lease.Source.Id)), ("generation", generation),
                            ("clock", input.Capture.Clock), ("captured", input.Capture.UtcTicks), ("reference", TemporalLocationInference.ReferenceEligible(input, job.Policy)),
                            ("path", input.Path), ("json", JsonSerializer.Serialize(input))); save.ExecuteNonQuery();
                    }
                    using var cursor = Command(t, "UPDATE temporal_jobs SET index_cursor=@cursor,ready=@ready WHERE job_id=@job",
                        ("cursor", inputs.Count == 0 ? job.IndexCursor : inputs[^1].Row), ("ready", inputs.Count == 0), ("job", lease.JobId)); cursor.ExecuteNonQuery();
                })) return;
                await Task.Yield(); continue;
            }
            TemporalLocationInput? target;
            using (var c = Open()) using (var q = Command(c, $"""
                SELECT record_json FROM temporal_inputs WHERE source_id=@source AND generation=@generation AND occurrence_row>@cursor AND occurrence_row<=@upper
                AND {TemporalScopeSql}
                ORDER BY occurrence_row LIMIT 1
                """, ("source", Id(lease.Source.Id)), ("generation", generation), ("cursor", job.Cursor), ("upper", job.Upper), ("folder", job.Folder), ("recursive", job.Recursive)))
                target = q.ExecuteScalar() is string json ? JsonSerializer.Deserialize<TemporalLocationInput>(json) : null;
            if (target is null)
            {
                if (TemporalGeneration(lease.Source.Id) != generation) continue;
                Finish(lease, false, null); return;
            }
            var references = TemporalLocationInference.TargetEligible(target) && target.Capture.UtcTicks.HasValue ? TemporalReferences(lease.Source.Id, job, target) : [];
            var contextReferences = TemporalLocationInference.TargetEligible(target) ? ContextReferences(lease.Source.Id, job, target) : [];
            var combined = references.Concat(contextReferences).DistinctBy(r => r.Occurrence).ToArray();
            var result = references.Count > job.Policy.MaximumReferences || contextReferences.Count > job.Policy.MaximumReferences
                ? new TemporalLocationResult(TemporalLocationOutcome.Insufficient, LocationEvidenceStrength.None, null, null, [], null, ["CandidateLimitExceededNarrowScopeOrWindow"])
                : ContextualLocationInference.Infer(target, combined, job.Policy);
            var key = TemporalHash(JsonSerializer.Serialize(new { Policy = job.Policy.Key, Target = target.Snapshot, Result = result }));
            bool reused;
            using (var c = Open()) using (var q = Command(c, "SELECT 1 FROM temporal_runs WHERE occurrence_id=@id AND evidence_key=@key LIMIT 1", ("id", Id(target.Occurrence)), ("key", key))) reused = !job.Force && q.ExecuteScalar() is not null;
            cancellation.ThrowIfCancellationRequested();
            if (!WithLease(lease, (t, now) =>
            {
                VerifyTemporalGeneration(t, lease, job);
                var record = new TemporalLocationRecord(target.Occurrence, target.Revision, target.MetadataRun, key, true, job.Policy, target.Capture, result, Utc(now), PlaceDecision.None, false);
                using var insert = Command(t, """
                    INSERT INTO temporal_runs(job_id,occurrence_id,source_id,generation,pack,used_pack,policy,evidence_key,record_json)
                    VALUES(@job,@id,@source,@generation,@pack,@used,@policy,@key,@json) RETURNING id
                    """, ("job", lease.JobId), ("id", Id(target.Occurrence)), ("source", Id(lease.Source.Id)), ("generation", generation),
                    ("pack", job.Pack), ("used", result.References.Any(r => r.Enrichment is not null)), ("policy", job.Policy.Key), ("key", key), ("json", JsonSerializer.Serialize(record)));
                var run = (long)insert.ExecuteScalar()!;
                using var save = Command(t, """
                    INSERT INTO temporal_current VALUES(@id,@run) ON CONFLICT(occurrence_id) DO UPDATE SET run_id=excluded.run_id;
                    UPDATE temporal_jobs SET cursor=@cursor WHERE job_id=@job;
                    UPDATE jobs SET candidates=candidates+@computed,skipped=skipped+@reused,visual_unsupported=visual_unsupported+@ineligible WHERE id=@job;
                    """, ("id", Id(target.Occurrence)), ("run", run), ("cursor", target.Row), ("job", lease.JobId),
                    ("computed", !reused && result.Outcome != TemporalLocationOutcome.Ineligible ? 1 : 0), ("reused", reused ? 1 : 0),
                    ("ineligible", !reused && result.Outcome == TemporalLocationOutcome.Ineligible ? 1 : 0)); save.ExecuteNonQuery();
            })) return;
            await Task.Yield();
        }
    }
    private static void VerifyTemporalGeneration(Microsoft.Data.Sqlite.SqliteTransaction t, ScanLease lease, TemporalJob job)
    {
        using var check = Command(t, "SELECT 1 FROM sources s JOIN temporal_settings ts ON ts.source_id=s.id WHERE s.id=@source AND s.binding=@binding AND s.temporal_generation=@generation AND ts.policy=@policy",
            ("source", Id(lease.Source.Id)), ("binding", lease.Source.Binding), ("generation", job.Generation), ("policy", job.Policy.Key));
        if (check.ExecuteScalar() is null) throw new ArchiveReadException("TemporalEvidenceChanged", true);
    }
    private IReadOnlyList<TemporalLocationInput> TemporalReferences(Guid source, TemporalJob job, TemporalLocationInput target)
    {
        using var c = Open(); using var q = Command(c, $"""
            SELECT record_json FROM temporal_inputs INDEXED BY temporal_capture_lookup WHERE reference=1 AND source_id=@source AND generation=@generation
            AND clock=@clock AND captured BETWEEN @start AND @end AND occurrence_row<=@upper AND occurrence_id<>@target
            AND {TemporalScopeSql}
            ORDER BY captured,occurrence_row LIMIT @limit
            """, ("source", Id(source)), ("generation", job.Generation), ("clock", target.Capture.Clock),
            ("start", target.Capture.UtcTicks!.Value - TimeSpan.FromSeconds(job.Policy.WindowSeconds).Ticks), ("end", target.Capture.UtcTicks.Value + TimeSpan.FromSeconds(job.Policy.WindowSeconds).Ticks),
            ("target", Id(target.Occurrence)), ("upper", job.Upper), ("folder", job.Folder), ("recursive", job.Recursive), ("limit", job.Policy.MaximumReferences + 1));
        var inputs = new List<TemporalLocationInput>(); using var r = q.ExecuteReader(); while (r.Read()) inputs.Add(JsonSerializer.Deserialize<TemporalLocationInput>(r.GetString(0))!); return inputs;
    }
    public TemporalLocationRecord? ReadTemporalLocation(Guid occurrence, string? pack = null)
    {
        using var c = Open(); using var q = Command(c, $"""
            SELECT r.record_json,({TemporalCurrentSql}),d.decision,d.evidence_key FROM temporal_current tc JOIN temporal_runs r ON r.id=tc.run_id
            JOIN occurrences i ON i.id=tc.occurrence_id JOIN sources s ON s.id=i.source_id LEFT JOIN temporal_settings ts ON ts.source_id=s.id
            LEFT JOIN temporal_decisions d ON d.occurrence_id=i.id WHERE i.id=@id
            """, ("id", Id(occurrence)), ("pack", pack)); using var reader = q.ExecuteReader(); if (!reader.Read()) return null;
        var record = JsonSerializer.Deserialize<TemporalLocationRecord>(reader.GetString(0))!; var current = !reader.IsDBNull(1) && reader.GetBoolean(1);
        return record with { Current = current, Decision = reader.IsDBNull(2) ? PlaceDecision.None : (PlaceDecision)reader.GetInt32(2), DecisionCurrent = current && !reader.IsDBNull(3) && reader.GetString(3) == record.EvidenceKey };
    }
    public void DecideTemporalLocation(Guid occurrence, string evidenceKey, PlaceDecision decision, string? pack = null)
    {
        if (decision is not (PlaceDecision.Confirmed or PlaceDecision.Rejected)) throw new ArgumentException("Choose confirmation or rejection.");
        Write(t =>
        {
            using var q = Command(t, """
                SELECT 1 FROM temporal_current tc JOIN temporal_runs r ON r.id=tc.run_id JOIN occurrences i ON i.id=tc.occurrence_id
                JOIN sources s ON s.id=i.source_id JOIN temporal_settings ts ON ts.source_id=s.id
                WHERE i.id=@id AND r.evidence_key=@key AND r.source_id=i.source_id AND r.generation=s.temporal_generation AND r.policy=ts.policy
                AND i.revision=json_extract(r.record_json,'$.Revision') AND i.binding=s.binding AND i.last_job>=s.authoritative_job
                AND json_extract(r.record_json,'$.Result.Outcome')=0
                AND json_extract(r.record_json,'$.Algorithm')='contextual-observed-location-v3'
                AND (r.used_pack=0 OR r.pack IS @pack)
                """, ("id", Id(occurrence)), ("key", evidenceKey), ("pack", pack));
            if (q.ExecuteScalar() is null) throw new InventoryPolicyException("The suggestion changed or is stale. Recalculate and review it before deciding.");
            using var save = Command(t, "INSERT INTO temporal_decisions VALUES(@id,@decision,@key,@now) ON CONFLICT(occurrence_id) DO UPDATE SET decision=excluded.decision,evidence_key=excluded.evidence_key,decided_at=excluded.decided_at",
                ("id", Id(occurrence)), ("decision", (int)decision), ("key", evidenceKey), ("now", Now())); save.ExecuteNonQuery();
            return true;
        });
    }
}
