using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Semantics;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue
{
    public long CurrentSemanticCount(EmbeddingSpace space) => SemanticCoverage(space).Indexed;

    public (long Indexed, long Missing) SemanticCoverage(EmbeddingSpace space)
    {
        using var connection = Open();
        using var command = Command(connection, """
            SELECT COUNT(*), (SELECT COUNT(*) FROM occurrences o JOIN sources s ON s.id=o.source_id
                WHERE o.binding=s.binding AND o.last_job>=s.authoritative_job) FROM semantic_current c
            JOIN semantic_runs r ON r.id=c.run_id JOIN semantic_inputs v ON v.space=r.space AND v.input_identity=r.input_identity
            JOIN occurrences i ON i.id=c.occurrence_id JOIN sources s ON s.id=i.source_id
            WHERE c.space=@space AND r.revision=i.revision AND i.binding=s.binding AND i.last_job>=s.authoritative_job
            """, ("space", space.Key));
        using var row = command.ExecuteReader();
        row.Read();
        return (row.GetInt64(0), row.GetInt64(1) - row.GetInt64(0));
    }

    public (string Identity, float[] Vector)? CurrentSemanticInput(Guid occurrence, EmbeddingSpace space)
    {
        using var connection = Open();
        using var command = Command(connection, """
            SELECT r.input_identity,v.vector FROM semantic_current c
            JOIN semantic_runs r ON r.id=c.run_id JOIN semantic_inputs v ON v.space=r.space AND v.input_identity=r.input_identity
            JOIN occurrences i ON i.id=c.occurrence_id JOIN sources s ON s.id=i.source_id
            WHERE i.id=@id AND c.space=@space AND r.revision=i.revision AND i.binding=s.binding AND i.last_job>=s.authoritative_job
            """, ("id", Id(occurrence)), ("space", space.Key));
        using var reader = command.ExecuteReader();
        return reader.Read() ? (reader.GetString(0), SemanticVectors.Decode((byte[])reader[1], space.Dimensions)) : null;
    }

    public float[]? ReusableSemantic(EmbeddingSpace space, string inputIdentity)
    {
        using var connection = Open();
        using var command = Command(connection, "SELECT vector FROM semantic_inputs WHERE space=@space AND input_identity=@input",
            ("space", space.Key), ("input", inputIdentity));
        return command.ExecuteScalar() is byte[] bytes ? SemanticVectors.Decode(bytes, space.Dimensions) : null;
    }

    public bool SaveSemantic(ScanLease lease, BinaryTarget target, EmbeddingSpace space, string inputIdentity,
        float[] vector, bool reused = false)
    {
        var bytes = SemanticVectors.Encode(SemanticVectors.Normalise(vector, space.Dimensions));
        if (inputIdentity.Length != 64 || !inputIdentity.All(Uri.IsHexDigit))
            throw new ArgumentException("Expected an exact model-input SHA-256 identity.", nameof(inputIdentity));
        return WithLease(lease, (transaction, now) =>
        {
            if (lease.Kind == JobKind.Semantic)
            {
                using var cursor = Command(transaction, "SELECT cursor FROM semantic_jobs WHERE job_id=@job AND space=@space",
                    ("job", lease.JobId), ("space", space.Key));
                if (cursor.ExecuteScalar() is not long row) throw new ArchiveReadException("SemanticConfigurationChanged");
                if (row >= target.Row) return;
            }
            using var verify = CreateTargetValidator(transaction, lease);
            if (!ValidateBinaryTarget(verify, target))
                throw new ArchiveReadException("SemanticInputChanged", true);
            if (reused && !target.Force && lease.Kind == JobKind.Semantic)
            {
                using var existing = Command(transaction, """
                    SELECT 1 FROM semantic_current c JOIN semantic_runs r ON r.id=c.run_id
                    WHERE c.occurrence_id=@id AND c.space=@space AND r.revision=@revision AND r.input_identity=@input
                    """, ("id", Id(target.OccurrenceId)), ("space", space.Key), ("revision", target.Revision), ("input", inputIdentity));
                if (existing.ExecuteScalar() is not null)
                {
                    using var skip = Command(transaction, """
                        UPDATE semantic_jobs SET cursor=@row WHERE job_id=@job;
                        UPDATE jobs SET skipped=skipped+1 WHERE id=@job;
                        """, ("job", lease.JobId), ("row", target.Row));
                    skip.ExecuteNonQuery();
                    return;
                }
            }
            using var input = Command(transaction, """
                INSERT INTO semantic_inputs(space,input_identity,dimensions,vector)
                VALUES(@space,@input,@dimensions,@vector) ON CONFLICT DO NOTHING;
                """, ("space", space.Key), ("input", inputIdentity), ("dimensions", space.Dimensions), ("vector", bytes));
            input.ExecuteNonQuery();
            using var run = Command(transaction, """
                INSERT INTO semantic_runs(job_id,occurrence_id,revision,space,input_identity,created_at)
                VALUES(@job,@occurrence,@revision,@space,@input,@now) RETURNING id
                """, ("job", lease.JobId), ("occurrence", Id(target.OccurrenceId)), ("revision", target.Revision),
                ("space", space.Key), ("input", inputIdentity), ("now", now));
            var id = (long)run.ExecuteScalar()!;
            using var current = Command(transaction, """
                INSERT INTO semantic_current VALUES(@occurrence,@space,@run)
                ON CONFLICT(occurrence_id,space) DO UPDATE SET run_id=excluded.run_id
                """, ("occurrence", Id(target.OccurrenceId)), ("space", space.Key), ("run", id));
            current.ExecuteNonQuery();
            if (lease.Kind == JobKind.Semantic)
            {
                using var checkpoint = Command(transaction, """
                    UPDATE semantic_jobs SET cursor=@row WHERE job_id=@job;
                    UPDATE jobs SET candidates=candidates+@success,skipped=skipped+@reused WHERE id=@job;
                    """, ("row", target.Row), ("job", lease.JobId), ("success", reused ? 0 : 1), ("reused", reused ? 1 : 0));
                checkpoint.ExecuteNonQuery();
            }
        });
    }

    public (PhotoArchive.Application.AiExperiments.DescriptionScope Scope, BinaryTarget? Target, string Space) NextSemantic(ScanLease lease)
    {
        using var connection = Open();
        using var command = Command(connection, "SELECT configuration,cursor,space FROM semantic_jobs WHERE job_id=@job", ("job", lease.JobId));
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new ArchiveReadException("SemanticConfigurationMissing");
        var scope = System.Text.Json.JsonSerializer.Deserialize<PhotoArchive.Application.AiExperiments.DescriptionScope>(reader.GetString(0))!;
        return (scope, DescriptionTargets(lease.Source.Id, scope, reader.GetInt64(1), firstOnly: true, job: lease.JobId).FirstOrDefault(), reader.GetString(2));
    }

    public bool FailSemanticInput(ScanLease lease, BinaryTarget target, string issue) => WithLease(lease, (transaction, _) =>
    {
        using var cursor = Command(transaction, "SELECT cursor FROM semantic_jobs WHERE job_id=@job", ("job", lease.JobId));
        if ((long)cursor.ExecuteScalar()! >= target.Row) return;
        using var insert = Command(transaction, """
            INSERT INTO semantic_failures(job_id,occurrence_id,revision,issue) VALUES(@job,@occurrence,@revision,@issue);
            UPDATE semantic_jobs SET cursor=@row WHERE job_id=@job;
            UPDATE jobs SET errors=errors+@failed,visual_unsupported=visual_unsupported+@unsupported,
                partial=1,last_error=@issue WHERE id=@job;
            """, ("failed", issue is "SemanticProviderFailure" or "MalformedImage" ? 1 : 0),
            ("unsupported", issue is "SemanticProviderFailure" or "MalformedImage" ? 0 : 1),
            ("job", lease.JobId), ("occurrence", Id(target.OccurrenceId)), ("revision", target.Revision),
            ("issue", issue), ("row", target.Row));
        insert.ExecuteNonQuery();
    });

    public float[]? SemanticForOccurrence(Guid occurrence, EmbeddingSpace space)
    {
        using var connection = Open();
        using var command = Command(connection, """
            SELECT v.vector FROM semantic_current c JOIN semantic_runs r ON r.id=c.run_id
            JOIN semantic_inputs v ON v.space=r.space AND v.input_identity=r.input_identity
            JOIN occurrences i ON i.id=c.occurrence_id JOIN sources s ON s.id=i.source_id
            WHERE c.occurrence_id=@occurrence AND c.space=@space AND r.revision=i.revision
                AND i.binding=s.binding AND i.last_job>=s.authoritative_job
            """, ("occurrence", Id(occurrence)), ("space", space.Key));
        return command.ExecuteScalar() is byte[] bytes ? SemanticVectors.Decode(bytes, space.Dimensions) : null;
    }

    public IReadOnlyList<SemanticMatch> SearchSemantic(EmbeddingSpace space, float[] query, Guid? source = null,
        string folder = "", int limit = 30, Guid? exclude = null, CancellationToken cancellation = default)
    {
        if (folder.Length > 0 && !folder.Split('/').All(ArchivePaths.SafeSegment))
            throw new ArgumentException("Select a valid relative folder.", nameof(folder));
        var normalised = SemanticVectors.Normalise(query, space.Dimensions);
        limit = Math.Clamp(limit, 1, 100);
        var best = new PriorityQueue<SemanticMatch, double>();
        using var connection = Open();
        using var command = Command(connection, """
            SELECT i.id,i.file_name,i.relative_path,s.name,v.vector,i.source_id
            FROM semantic_current c JOIN semantic_runs r ON r.id=c.run_id
            JOIN semantic_inputs v ON v.space=r.space AND v.input_identity=r.input_identity
            JOIN occurrences i ON i.id=c.occurrence_id JOIN sources s ON s.id=i.source_id
            WHERE c.space=@space AND r.revision=i.revision AND i.binding=s.binding
                AND i.last_job>=s.authoritative_job AND (@source IS NULL OR i.source_id=@source)
                AND (@exclude IS NULL OR i.id<>@exclude)
                AND (@folder='' OR substr(i.relative_path,1,length(@folder)+1)=@folder||'/')
            """, ("space", space.Key), ("source", source.HasValue ? Id(source.Value) : null),
            ("exclude", exclude.HasValue ? Id(exclude.Value) : null), ("folder", folder));
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            cancellation.ThrowIfCancellationRequested();
            var vector = SemanticVectors.Decode((byte[])reader[4], space.Dimensions);
            var score = SemanticVectors.Cosine(normalised, vector);
            if (best.Count == limit && best.TryPeek(out _, out var lowest) && score <= lowest) continue;
            var match = new SemanticMatch(Guid.Parse(reader.GetString(0)), reader.GetString(1),
                reader.GetString(2), reader.GetString(3), score, null, Guid.Parse(reader.GetString(5)));
            best.Enqueue(match, score);
            if (best.Count > limit) best.Dequeue();
        }
        return best.UnorderedItems.Select(item => item.Element).OrderByDescending(item => item.Score)
            .ThenBy(item => item.Occurrence).Select(match =>
            {
                var description = ReadDescription(match.Occurrence);
                if (description is not { Current: true, Suspicious: false, ValidatedOutput: { } output }) return match;
                using var json = System.Text.Json.JsonDocument.Parse(output);
                var root = json.RootElement;
                var caption = root.GetProperty("shortDescription").GetString() ?? root.GetProperty("title").GetString();
                return match with { Description = caption };
            }).ToArray();
    }
}
