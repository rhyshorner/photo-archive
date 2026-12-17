using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed record EnrichmentTarget(long Row, Guid Occurrence, long Revision, long? MetadataRun, GeographicRecord? Geography, string Observed);

public sealed partial class SqliteCatalogue
{
    private const string EnrichmentObservation = "COALESCE(g.record_json,'')||':'||COALESCE(g.projection_version,-1)||':'||COALESCE(m.status,-1)";
    private const string EnrichmentJoins = """
        FROM occurrences i JOIN sources s ON s.id=i.source_id
        LEFT JOIN metadata_current m ON m.occurrence_id=i.id LEFT JOIN geographic_current g ON g.occurrence_id=i.id
        LEFT JOIN enrichment_current ec ON ec.occurrence_id=i.id LEFT JOIN enrichment_runs r ON r.id=ec.run_id
        """;
    private const string EnrichmentCurrent = """
        r.pack=@pack AND r.implementation=@implementation AND r.revision=i.revision AND i.binding=s.binding
        AND i.last_job>=s.authoritative_job AND r.metadata_run IS m.run_id AND r.projection_version=1
        AND (r.status=1 OR (g.searchable=1 AND
        """ + " " + GeographicCurrentSql + ")) AND r.observed=(" + EnrichmentObservation + ")";

    public (GeographicEnrichmentScope Scope, EnrichmentTarget? Target) NextEnrichment(ScanLease lease)
    {
        using var c = Open();
        using var config = Command(c, "SELECT configuration,cursor FROM enrichment_jobs WHERE job_id=@id", ("id", lease.JobId));
        GeographicEnrichmentScope scope; long cursor;
        using (var reader = config.ExecuteReader())
        { if (!reader.Read()) throw new ArchiveReadException("GeographicConfigurationMissing"); scope = JsonSerializer.Deserialize<GeographicEnrichmentScope>(reader.GetString(0))!; cursor = reader.GetInt64(1); }
        using var query = Command(c, $"""
            SELECT i.row_id,i.id,i.revision,m.run_id,({EnrichmentObservation}) FROM occurrences i JOIN sources s ON s.id=i.source_id
            LEFT JOIN metadata_current m ON m.occurrence_id=i.id LEFT JOIN geographic_current g ON g.occurrence_id=i.id WHERE {GeographicScopeSql}
            AND i.binding=s.binding AND i.last_job>=s.authoritative_job AND i.row_id>@cursor ORDER BY i.row_id LIMIT 1
            """, ("source", Id(lease.Source.Id)), ("folder", scope.Folder), ("recursive", scope.Recursive), ("cursor", cursor));
        using var row = query.ExecuteReader();
        if (!row.Read()) return (scope, null);
        var id = Guid.Parse(row.GetString(1));
        return (scope, new(row.GetInt64(0), id, row.GetInt64(2), row.IsDBNull(3) ? null : row.GetInt64(3), ReadGeography(id), row.GetString(4)));
    }
    public static string GeographicLookupKey(EnrichmentTarget target, string pack)
    {
        var g = target.Geography;
        var value = string.Join("|", pack, ReverseGeographicResult.Implementation, GeographicProjector.Version,
            g?.Current == true && g.Projection.Searchable ? "eligible" : "ineligible",
            g?.Projection.Latitude?.ToString("R", CultureInfo.InvariantCulture), g?.Projection.Longitude?.ToString("R", CultureInfo.InvariantCulture),
            g?.Projection.AccuracyMetres?.ToString("R", CultureInfo.InvariantCulture), g?.Projection.DatumState.ToString());
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    }
    public ReverseGeographicResult? ReusableEnrichment(string key)
    {
        using var c = Open(); using var q = Command(c, "SELECT result FROM enrichment_runs WHERE lookup_key=@key AND status=0 ORDER BY id DESC LIMIT 1", ("key", key));
        return q.ExecuteScalar() is string result ? JsonSerializer.Deserialize<ReverseGeographicResult>(result) : null;
    }
    public bool SaveEnrichment(ScanLease lease, EnrichmentTarget target, string pack, string key, ReverseGeographicResult? result, bool reused)
        => WithLease(lease, (t, now) =>
    {
        using var verify = Command(t, $"""
            SELECT 1 FROM occurrences i JOIN sources s ON s.id=i.source_id LEFT JOIN metadata_current m ON m.occurrence_id=i.id
            LEFT JOIN geographic_current g ON g.occurrence_id=i.id
            WHERE i.id=@id AND i.revision=@revision AND m.run_id IS @metadata AND i.source_id=@source
            AND ({EnrichmentObservation})=@observed
            AND i.binding=@binding AND i.binding=s.binding AND i.last_job>=s.authoritative_job
            """, ("id", Id(target.Occurrence)), ("revision", target.Revision), ("metadata", target.MetadataRun), ("source", Id(lease.Source.Id)), ("binding", lease.Source.Binding), ("observed", target.Observed));
        if (verify.ExecuteScalar() is null) throw new ArchiveReadException("GeographicInputChanged", true);
        using var cursor = Command(t, "SELECT cursor FROM enrichment_jobs WHERE job_id=@job", ("job", lease.JobId));
        if ((long)cursor.ExecuteScalar()! >= target.Row) return;
        using var insert = Command(t, """
            INSERT INTO enrichment_runs(job_id,occurrence_id,revision,metadata_run,projection_version,observed,pack,implementation,lookup_key,status,result,created_at,country,region)
            VALUES(@job,@occurrence,@revision,@metadata,1,@observed,@pack,@implementation,@key,@status,@result,@now,@country,@region) RETURNING id
            """, ("job", lease.JobId), ("occurrence", Id(target.Occurrence)), ("revision", target.Revision), ("metadata", target.MetadataRun),
            ("observed", target.Observed), ("pack", pack), ("implementation", ReverseGeographicResult.Implementation), ("key", key), ("status", result is null ? 1 : 0),
            ("result", result is null ? null : JsonSerializer.Serialize(result)), ("now", now), ("country", result?.Country), ("region", result?.AdministrativeRegion));
        var run = (long)insert.ExecuteScalar()!;
        using var save = Command(t, """
            INSERT INTO enrichment_current VALUES(@occurrence,@run) ON CONFLICT(occurrence_id) DO UPDATE SET run_id=excluded.run_id;
            UPDATE enrichment_jobs SET cursor=@row WHERE job_id=@job;
            UPDATE jobs SET candidates=candidates+@complete,skipped=skipped+@reused,visual_unsupported=visual_unsupported+@ineligible WHERE id=@job;
            """, ("occurrence", Id(target.Occurrence)), ("run", run), ("row", target.Row), ("job", lease.JobId),
            ("complete", result is not null && !reused ? 1 : 0), ("reused", reused ? 1 : 0), ("ineligible", result is null ? 1 : 0));
        save.ExecuteNonQuery();
    });
    public GeographicEnrichmentRecord? ReadEnrichment(Guid occurrence, string? pack)
    {
        using var c = Open(); using var q = Command(c, $"SELECT r.revision,r.metadata_run,r.pack,r.implementation,r.created_at,({EnrichmentCurrent}),r.status,r.result {EnrichmentJoins} WHERE i.id=@id AND r.id IS NOT NULL",
            ("id", Id(occurrence)), ("pack", pack), ("implementation", ReverseGeographicResult.Implementation));
        using var reader = q.ExecuteReader(); if (!reader.Read()) return null;
        return new(reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetInt64(1), reader.GetString(2), reader.GetString(3),
            DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)), !reader.IsDBNull(5) && reader.GetBoolean(5), (EnrichmentStatus)reader.GetInt32(6),
            reader.IsDBNull(7) ? null : JsonSerializer.Deserialize<ReverseGeographicResult>(reader.GetString(7)));
    }
    public GeographicEnrichmentCoverage EnrichmentCounts(string? pack)
    {
        using var c = Open(); using var q = Command(c, $"""
            SELECT CASE WHEN r.id IS NULL THEN 3 WHEN ({EnrichmentCurrent}) THEN r.status ELSE 2 END,COUNT(*) {EnrichmentJoins} GROUP BY 1
            """, ("pack", pack), ("implementation", ReverseGeographicResult.Implementation));
        var counts = new long[4]; using var r = q.ExecuteReader(); while (r.Read()) counts[r.GetInt32(0)] = r.GetInt64(1);
        return new(counts[0], counts[1], counts[2], counts[3]);
    }
    public GeographicNamePage SearchGeographicNames(GeographicNameQuery query, string? pack)
    {
        if (!Enum.IsDefined(query.Kind) || string.IsNullOrWhiteSpace(query.Text) || query.Text.Length > 512 || query.Size is < 1 or > 200 || query.After < 0)
            throw new ArgumentException("Enter 1–512 characters and a valid page size.");
        if (query.Folder.Length > 0 && !query.Folder.Split('/').All(ArchivePaths.SafeSegment)) throw new ArgumentException("Use a valid relative folder.");
        var namePredicate = query.Kind switch
        {
            GeographicNameKind.Country => "filename_contains(r.country,@text)",
            GeographicNameKind.AdministrativeRegion => "filename_contains(r.region,@text)",
            GeographicNameKind.Locality => "filename_contains(json_extract(r.result,'$.Locality'),@text)",
            GeographicNameKind.LocalGovernmentArea => "filename_contains(json_extract(r.result,'$.LocalGovernmentArea'),@text)",
            _ => "EXISTS(SELECT 1 FROM json_each(r.result,CASE WHEN json_array_length(r.result,'$.Australia.Towns')>0 THEN '$.Australia.Towns' ELSE '$.Settlements' END) p WHERE filename_contains(json_extract(p.value,'$.Name'),@text) OR filename_contains(json_extract(p.value,'$.AsciiName'),@text))"
        };
        using var c = Open(); using var q = Command(c, $"""
            SELECT i.row_id,i.id,i.file_name,i.relative_path,s.name,i.source_id,r.country,r.region,r.result
            {EnrichmentJoins} WHERE ({EnrichmentCurrent}) AND r.status=0 AND {GeographicScopeSql}
            AND (@region IS NULL OR filename_contains(r.region,@region))
            AND i.row_id>@after AND ({namePredicate}) ORDER BY i.row_id LIMIT @limit
            """, ("pack", pack), ("implementation", ReverseGeographicResult.Implementation), ("text", query.Text.Trim()),
            ("source", query.Source.HasValue ? Id(query.Source.Value) : null), ("folder", query.Folder), ("recursive", query.Recursive), ("after", query.After), ("limit", query.Size + 1), ("region", query.Region));
        var items = new List<GeographicNameMatch>(); using var reader = q.ExecuteReader();
        while (reader.Read())
        {
            var result = JsonSerializer.Deserialize<ReverseGeographicResult>(reader.GetString(8))!;
            items.Add(new(reader.GetInt64(0), Guid.Parse(reader.GetString(1)), reader.GetString(2), reader.GetString(3), reader.GetString(4), Guid.Parse(reader.GetString(5)),
                reader.IsDBNull(6) ? null : reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetString(7),
                string.Join("; ", result.EffectiveSettlements.Select(p => $"{p.Name} ({p.DistanceMetres:F0} m, nearby suggestion)")), query.Kind,
                result.Locality, result.LocalGovernmentArea, result.Australia?.Locality.Matches.Count == 1 ? result.Australia.Locality.Matches[0].FeatureId : null));
        }
        var more = items.Count > query.Size; if (more) items.RemoveAt(items.Count - 1);
        return new(items, more ? items[^1].Row : null);
    }
}
