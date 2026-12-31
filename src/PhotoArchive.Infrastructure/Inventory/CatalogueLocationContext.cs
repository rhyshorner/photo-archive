using System.Text.Json;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Ocr;
using PhotoArchive.Application.Semantics;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue
{
    private CachedLocationContext ReadLocationContext(Guid occurrence)
    {
        using var c = Open();
        string? protocol = null, exact = null; ulong? perceptual = null;
        var provenance = new List<object>();
        using (var q = Command(c, """
            SELECT v.id,v.protocol,CASE WHEN v.format<>'JPEG-scaled-v1' THEN v.visual_digest END,v.perceptual
            FROM visual_current vc JOIN visual_runs v ON v.id=vc.run_id
            JOIN occurrences i ON i.id=vc.occurrence_id JOIN sources s ON s.id=i.source_id
            WHERE i.id=@id AND v.status=1 AND v.revision=i.revision AND v.size=i.size AND v.protocol=@protocol
            AND i.binding=s.binding AND i.last_job>=s.authoritative_job
            """, ("id", Id(occurrence)), ("protocol", VisualPolicy.Key)))
        using (var r = q.ExecuteReader()) if (r.Read())
        {
            protocol = r.GetString(1); exact = r.IsDBNull(2) ? null : Convert.ToHexString((byte[])r[2]); perceptual = r.IsDBNull(3) ? null : unchecked((ulong)r.GetInt64(3));
            provenance.Add(new { Kind = "Visual", Run = r.GetInt64(0), Protocol = protocol, Digest = exact });
        }
        var embeddings = new List<LocationEmbedding>();
        using (var q = Command(c, """
            SELECT r.id,r.space,r.input_identity,v.dimensions,v.vector FROM semantic_current sc JOIN semantic_runs r ON r.id=sc.run_id
            JOIN semantic_inputs v ON v.space=r.space AND v.input_identity=r.input_identity
            JOIN occurrences i ON i.id=sc.occurrence_id JOIN sources s ON s.id=i.source_id
            WHERE i.id=@id AND r.revision=i.revision AND i.binding=s.binding AND i.last_job>=s.authoritative_job
            ORDER BY r.id DESC LIMIT 2
            """, ("id", Id(occurrence))))
        using (var r = q.ExecuteReader()) while (r.Read())
        {
            var space = r.GetString(1); var spec = JsonSerializer.Deserialize<EmbeddingSpace>(space)!;
            if (spec.Dimensions != r.GetInt32(3) || spec.Normalisation != "L2-float32-v1" || spec.Dimensions is < 1 or > 4096) continue;
            try
            {
                var vector = SemanticVectors.Normalise(SemanticVectors.Decode((byte[])r[4], spec.Dimensions), spec.Dimensions);
                var identity = JsonSerializer.Serialize(new { Run = r.GetInt64(0), Space = space, Input = r.GetString(2) });
                embeddings.Add(new(space, vector, identity)); provenance.Add(identity);
            }
            catch (ArgumentException) { provenance.Add(new { Kind = "InvalidEmbeddingExcluded", Run = r.GetInt64(0) }); }
        }
        var ocr = ReadOcr(occurrence); var description = ReadDescription(occurrence);
        string? text = ocr is { Current: true, Result.Status: OcrStatus.Complete } ? ocr.Result.Text : null;
        string? descriptionText = null;
        if (description is { Current: true, Suspicious: false, ValidatedOutput: not null, Status: "Success" or "Partial" })
        {
            var valid = DescriptionContract.Validate(description.ValidatedOutput).Description;
            if (valid is not null) descriptionText = string.Join("\n", new[] { valid.Title, valid.ShortDescription, valid.DetailedDescription }.Concat(valid.Keywords ?? []));
        }
        static string? Bounded(string? value) => value is null ? null : value[..Math.Min(value.Length, 8192)];
        provenance.Add(new { Ocr = ocr, Description = description, TextLimit = 8192 });
        return new(protocol, exact, perceptual, embeddings, Bounded(text), Bounded(descriptionText), TemporalHash(JsonSerializer.Serialize(provenance)));
    }

    private static void SaveContextKeys(Microsoft.Data.Sqlite.SqliteTransaction t, TemporalLocationInput input, long job, long generation, TemporalLocationPolicy policy)
    {
        using var remove = Command(t, "DELETE FROM contextual_keys WHERE occurrence_id=@id", ("id", Id(input.Occurrence))); remove.ExecuteNonQuery();
        if (!TemporalLocationInference.ObservedReferenceEligible(input, policy)) return;
        foreach (var token in ContextualLocationInference.CandidateKeys(input.Context))
        {
            using var insert = Command(t, "INSERT INTO contextual_keys VALUES(@job,@source,@generation,@token,@id,@row)",
                ("job", job), ("source", Id(input.Source)), ("generation", generation), ("token", token), ("id", Id(input.Occurrence)), ("row", input.Row));
            insert.ExecuteNonQuery();
        }
    }

    private IReadOnlyList<TemporalLocationInput> ContextReferences(Guid source, TemporalJob job, TemporalLocationInput target)
    {
        var found = new Dictionary<Guid, TemporalLocationInput>();
        using var c = Open();
        foreach (var token in ContextualLocationInference.CandidateKeys(target.Context))
        {
            using var q = Command(c, $"""
                SELECT i.record_json FROM contextual_keys k JOIN temporal_inputs i ON i.occurrence_id=k.occurrence_id
                WHERE k.job_id=@job AND k.source_id=@source AND k.generation=@generation AND k.token=@token
                AND i.source_id=@source AND i.generation=@generation AND k.occurrence_id<>@target AND k.occurrence_row<=@upper
                AND {TemporalScopeSql} LIMIT @limit
                """, ("job", job.Id), ("source", Id(source)), ("generation", job.Generation), ("token", token), ("target", Id(target.Occurrence)),
                ("upper", job.Upper), ("folder", job.Folder), ("recursive", job.Recursive), ("limit", job.Policy.MaximumReferences + 1));
            using var r = q.ExecuteReader(); while (r.Read())
            {
                var input = JsonSerializer.Deserialize<TemporalLocationInput>(r.GetString(0))!;
                found.TryAdd(input.Occurrence, input);
                if (found.Count > job.Policy.MaximumReferences) return found.Values.ToArray();
            }
        }
        return found.Values.OrderBy(i => i.Row).ToArray();
    }
}
