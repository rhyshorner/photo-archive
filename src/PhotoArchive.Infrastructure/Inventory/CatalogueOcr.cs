using System.Text.Json;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Ocr;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue : IOcrCatalogue
{
    public (DescriptionScope Scope, OcrProfile Profile, BinaryTarget? Target) NextOcr(ScanLease lease)
    {
        using var connection = Open();
        using var command = Command(connection, "SELECT configuration,profile,cursor FROM ocr_jobs WHERE job_id=@job", ("job", lease.JobId));
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new ArchiveReadException("OcrConfigurationMissing");
        var scope = JsonSerializer.Deserialize<DescriptionScope>(reader.GetString(0))!;
        var profile = JsonSerializer.Deserialize<OcrProfile>(reader.GetString(1))!;
        return (scope, profile, DescriptionTargets(lease.Source.Id, scope, reader.GetInt64(2), firstOnly: true, job: lease.JobId).FirstOrDefault());
    }

    public OcrResult? ReusableOcr(OcrProfile profile, string inputIdentity)
    {
        using var connection = Open();
        using var command = Command(connection, """
            SELECT result FROM ocr_runs WHERE profile=@profile AND input_identity=@input AND status IN (0,1)
            ORDER BY id DESC LIMIT 1
            """, ("profile", profile.Key), ("input", inputIdentity));
        return command.ExecuteScalar() is string result ? JsonSerializer.Deserialize<OcrResult>(result) : null;
    }

    public bool SaveOcr(ScanLease lease, BinaryTarget target, OcrProfile profile, string inputIdentity,
        OcrResult result, bool reused)
    {
        OcrValidation.Validate(result);
        return WithLease(lease, (transaction, _) =>
        {
            using var cursor = Command(transaction, "SELECT cursor FROM ocr_jobs WHERE job_id=@job AND profile=@profile",
                ("job", lease.JobId), ("profile", profile.Key));
            if (cursor.ExecuteScalar() is not long row) throw new ArchiveReadException("OcrConfigurationChanged");
            if (row >= target.Row) return;
            using var verify = CreateTargetValidator(transaction, lease);
            if (!ValidateBinaryTarget(verify, target)) throw new ArchiveReadException("OcrInputChanged", true);
            if (reused && !target.Force)
            {
                using var existing = Command(transaction, """
                    SELECT 1 FROM ocr_current c JOIN ocr_runs r ON r.id=c.run_id
                    WHERE c.occurrence_id=@id AND r.revision=@revision AND r.profile=@profile
                        AND r.input_identity=@input AND r.status IN (0,1)
                    """, ("id", Id(target.OccurrenceId)), ("revision", target.Revision),
                    ("profile", profile.Key), ("input", inputIdentity));
                if (existing.ExecuteScalar() is not null)
                {
                    using var skip = Command(transaction, """
                        UPDATE ocr_jobs SET cursor=@row WHERE job_id=@job;
                        UPDATE jobs SET skipped=skipped+1 WHERE id=@job;
                        """, ("job", lease.JobId), ("row", target.Row));
                    skip.ExecuteNonQuery();
                    return;
                }
            }
            using var insert = Command(transaction, """
                INSERT INTO ocr_runs(job_id,occurrence_id,revision,profile,input_identity,result,status)
                VALUES(@job,@occurrence,@revision,@profile,@input,@result,@status) RETURNING id
                """, ("job", lease.JobId), ("occurrence", Id(target.OccurrenceId)), ("revision", target.Revision),
                ("profile", profile.Key), ("input", inputIdentity), ("result", JsonSerializer.Serialize(result)), ("status", (int)result.Status));
            var run = (long)insert.ExecuteScalar()!;
            using var current = Command(transaction, """
                INSERT INTO ocr_current VALUES(@occurrence,@run) ON CONFLICT(occurrence_id) DO UPDATE SET run_id=excluded.run_id;
                INSERT INTO ocr_text(rowid,text) VALUES(@run,@text);
                UPDATE ocr_jobs SET cursor=@row WHERE job_id=@job;
                UPDATE jobs SET candidates=candidates+@success,skipped=skipped+@reused,errors=errors+@failed,
                    visual_unsupported=visual_unsupported+@unsupported,partial=MAX(partial,@failed,@unsupported),
                    last_error=CASE WHEN @failed+@unsupported>0 THEN @issue ELSE last_error END WHERE id=@job;
                """, ("occurrence", Id(target.OccurrenceId)), ("run", run), ("text", result.Text), ("row", target.Row), ("job", lease.JobId),
                ("success", result.Status is OcrStatus.Complete or OcrStatus.NoText && !reused ? 1 : 0),
                ("reused", reused ? 1 : 0), ("failed", result.Status == OcrStatus.Failed ? 1 : 0),
                ("unsupported", result.Status == OcrStatus.Unsupported ? 1 : 0),
                ("issue", result.Issue));
            current.ExecuteNonQuery();
        });
    }

    public OcrRecord? ReadOcr(Guid occurrence)
    {
        using var connection = Open();
        using var command = Command(connection, """
            SELECT r.revision,r.revision=i.revision AND i.binding=s.binding AND i.last_job>=s.authoritative_job,
                r.profile,r.input_identity,r.result FROM ocr_current c JOIN ocr_runs r ON r.id=c.run_id
            JOIN occurrences i ON i.id=c.occurrence_id JOIN sources s ON s.id=i.source_id WHERE i.id=@id
            """, ("id", Id(occurrence)));
        using var reader = command.ExecuteReader();
        return reader.Read() ? new(reader.GetInt64(0), reader.GetBoolean(1), JsonSerializer.Deserialize<OcrProfile>(reader.GetString(2))!,
            reader.GetString(3), JsonSerializer.Deserialize<OcrResult>(reader.GetString(4))!) : null;
    }

    public IReadOnlyList<OcrMatch> SearchOcr(string query, Guid? source = null, string folder = "")
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 512) throw new ArgumentException("Enter 1–512 characters of OCR text.");
        if (folder.Length > 0 && !folder.Split('/').All(ArchivePaths.SafeSegment)) throw new ArgumentException("Select a valid relative folder.");
        // Literal phrase syntax prevents user text from becoming an FTS query program.
        var phrase = "\"" + query.Trim().Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        using var connection = Open();
        using var command = Command(connection, """
            SELECT i.id,i.source_id,i.file_name,i.relative_path,s.name,ocr_text.text
            FROM ocr_text JOIN ocr_runs r ON r.id=ocr_text.rowid JOIN ocr_current c ON c.run_id=r.id
            JOIN occurrences i ON i.id=c.occurrence_id JOIN sources s ON s.id=i.source_id
            WHERE ocr_text MATCH @query AND r.status=0 AND r.revision=i.revision AND i.binding=s.binding
                AND i.last_job>=s.authoritative_job AND (@source IS NULL OR i.source_id=@source)
                AND (@folder='' OR substr(i.relative_path,1,length(@folder)+1)=@folder||'/')
            ORDER BY rank,r.id LIMIT 100
            """, ("query", phrase), ("source", source.HasValue ? Id(source.Value) : null), ("folder", folder));
        using var reader = command.ExecuteReader();
        var matches = new List<OcrMatch>();
        while (reader.Read()) matches.Add(new(Guid.Parse(reader.GetString(0)), Guid.Parse(reader.GetString(1)),
            reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5)));
        return matches;
    }

    public OcrCoverage OcrCounts()
    {
        using var connection = Open();
        using var command = Command(connection, """
            SELECT SUM(CASE WHEN r.revision=i.revision AND r.status=0 THEN 1 ELSE 0 END),
                SUM(CASE WHEN r.revision=i.revision AND r.status=1 THEN 1 ELSE 0 END),
                SUM(CASE WHEN r.revision=i.revision AND r.status IN (2,3) THEN 1 ELSE 0 END),
                SUM(CASE WHEN r.revision<>i.revision THEN 1 ELSE 0 END),
                SUM(CASE WHEN r.id IS NULL THEN 1 ELSE 0 END)
            FROM occurrences i LEFT JOIN ocr_current c ON c.occurrence_id=i.id LEFT JOIN ocr_runs r ON r.id=c.run_id
            """);
        using var reader = command.ExecuteReader();
        reader.Read();
        long Count(int index) => reader.IsDBNull(index) ? 0 : reader.GetInt64(index);
        return new(Count(0), Count(1), Count(2), Count(3), Count(4));
    }
}
