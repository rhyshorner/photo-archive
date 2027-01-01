using Microsoft.Data.Sqlite;
using PhotoArchive.Infrastructure.Inventory;
using static PhotoArchive.AiEvaluation.JpegQualification;

namespace PhotoArchive.AiEvaluation;

internal static class TrialRevisions
{
    // Join by the attempted revision, never by the current path or current revision alone.
    private const string Attempts = $"""
        WITH attempts AS ({SqliteCatalogue.ProcessingAttempts})
        SELECT a.operation,a.job_id,a.occurrence_id,a.revision,a.issue,a.reason,b.digest,i.revision, j.visual_protocol
        FROM attempts a JOIN processing_scope s ON s.job_id=a.job_id
        JOIN jobs j ON j.id=a.job_id
        LEFT JOIN occurrences i ON i.id=a.occurrence_id
        LEFT JOIN binary_attempts b ON b.occurrence_id=a.occurrence_id AND b.revision=a.revision AND b.status=1
            AND b.algorithm='SHA-256' AND b.version=1
        WHERE s.workflow=$workflow
        GROUP BY a.operation,a.job_id,a.occurrence_id,a.revision,a.issue,a.reason,b.digest
        ORDER BY a.job_id,a.occurrence_id,a.revision
        """;

    private record Attempt(string Operation, long Job, string Occurrence, long Revision, bool Failed, string? Reason,
        string? Digest, long? CurrentRevision, string? Protocol);

    public static object Read(string path, long workflow, FileStamp[] files, CancellationToken token)
    {
        var snapshot = new FileInfo(path);
        CheckPath(snapshot);
        for (var parent = snapshot.Directory; parent != null; parent = parent.Parent) CheckPath(parent);
        if (new[] { "-wal", "-shm", "-journal" }.Any(suffix => File.Exists(snapshot.FullName + suffix)))
            throw new InvalidDataException("A standalone snapshot is required.");
        using var pinned = File.OpenRead(snapshot.FullName);
        var uri = new Uri(snapshot.FullName).AbsoluteUri + "?immutable=1";
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = uri, Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        connection.Open();
        using var query = connection.CreateCommand();
        query.CommandText = "PRAGMA quick_check";
        if (query.ExecuteScalar() as string != "ok") throw new InvalidDataException("Invalid snapshot.");
        query.CommandText = Attempts;
        query.Parameters.AddWithValue("$workflow", workflow);
        using var reader = query.ExecuteReader();
        var attempts = new List<Attempt>();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var reason = reader.IsDBNull(5) ? null : reader.GetString(5);
            // Never export arbitrary provider messages, provenance or metadata.
            if (reason is not ("UnqualifiedJpegTrailer" or "UnqualifiedRenderingMetadata" or "UnqualifiedJpegColourOrDepth"
                or "UnqualifiedJpegEncoding" or "UnqualifiedJpegAdditionalImage" or "MalformedImage" or "VisualResourceLimit" or null))
                reason = "Other";
            attempts.Add(new(reader.GetString(0), reader.GetInt64(1), reader.GetString(2), reader.GetInt64(3),
                reader.GetBoolean(4), reason, reader.IsDBNull(6) ? null : Convert.ToHexString((byte[])reader[6]),
                reader.IsDBNull(7) ? null : reader.GetInt64(7), reader.IsDBNull(8) ? null : reader.GetString(8)));
        }
        if (attempts.Count == 0) throw new InvalidDataException("No attempts for workflow.");
        var copies = files.Select((file, id) => (file, id)).ToLookup(x => x.file.Hash, x => x.id);
        var revisions = attempts.GroupBy(a => new { a.Occurrence, a.Revision }).Select(g =>
        {
            var digests = g.Select(a => a.Digest).Distinct().ToArray();
            var ids = digests.Length == 1 && digests[0] != null ? copies[digests[0]!].ToArray() : [];
            return new { g.Key, CopyIds = ids, ConflictingDigests = digests.Length > 1,
                MissingDigest = digests[0] == null, Attempts = g.ToArray() };
        }).ToArray();
        var groups = attempts.GroupBy(a => new { a.Operation, a.Failed, a.Reason }).Select(g => new
        {
            g.Key, Attempts = g.DistinctBy(a => (a.Job, a.Occurrence, a.Revision)).Count(),
            Photos = g.DistinctBy(a => a.Occurrence).Count(), Revisions = g.DistinctBy(a => (a.Occurrence, a.Revision)).Count()
        });
        var affected = attempts.Where(a => a.Failed).GroupBy(a => a.Reason).Select(g => new
        {
            Reason = g.Key, Photos = g.DistinctBy(a => a.Occurrence).Count(),
            Revisions = g.DistinctBy(a => (a.Occurrence, a.Revision)).Count()
        });
        return new { Workflow = workflow, Groups = groups, Affected = affected, Revisions = revisions };
    }
}
