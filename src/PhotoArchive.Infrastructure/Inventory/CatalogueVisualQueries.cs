using Microsoft.Data.Sqlite;
using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.VisualIdentity;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue
{
    private const int VisualPageSize = 50;
    private const string MemberColumns = """
        occurrence_id,file_name,relative_path,source_name,availability,width,height,visual_digest,binary_digest,protocol,perceptual
        """;

    public VisualOverview VisualCounts(Guid? source = null)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        using var summary = Command(transaction, $"""
            SELECT COUNT(*), COUNT(*) FILTER(WHERE state=1), COUNT(*) FILTER(WHERE state=1 AND perceptual IS NOT NULL),
                COUNT(*) FILTER(WHERE state IN (2,6)), COUNT(*) FILTER(WHERE state IN (3,4)), COUNT(*) FILTER(WHERE state=5),
                (SELECT COUNT(*) FROM jobs WHERE kind=3 AND state<4 AND (@source IS NULL OR source_id=@source))
            FROM (SELECT ({VisualStatusSql}) AS state, v.perceptual
                FROM occurrences i JOIN sources s ON s.id=i.source_id
                LEFT JOIN visual_current c ON c.occurrence_id=i.id LEFT JOIN visual_runs v ON v.id=c.run_id
                WHERE ({AvailabilitySql})=0 AND (@source IS NULL OR i.source_id=@source))
            """, ("visualProtocol", VisualPolicy.Key), ("source", source is Guid id ? Id(id) : null));
        VisualOverview counts;
        using (var row = summary.ExecuteReader())
        {
            row.Read();
            counts = new VisualOverview(row.GetInt64(0), row.GetInt64(1), row.GetInt64(2), 0, row.GetInt64(3),
                row.GetInt64(4), row.GetInt64(5), row.GetInt32(6));
        }
        using var groups = Command(transaction, """
            SELECT COUNT(*) FROM (SELECT visual_digest FROM visual_members WHERE protocol=@protocol AND availability=0
                AND visual_digest IS NOT NULL
                AND (@source IS NULL OR source_id=@source) GROUP BY visual_digest HAVING COUNT(*)>=2)
            """, ("protocol", VisualPolicy.Key), ("source", source is Guid groupSource ? Id(groupSource) : null));
        return counts with { Groups = (long)groups.ExecuteScalar()! };
    }

    public Page<VisualGroup> VisualGroups(Guid? source, FileAvailability? availability, int page = 0)
    {
        using var connection = Open();
        using var command = Command(connection, """
            SELECT visual_digest,width,height,COUNT(*) FROM visual_members
            WHERE protocol=@protocol AND visual_digest IS NOT NULL
            GROUP BY visual_digest
            HAVING COUNT(*)>=2 AND COUNT(*) FILTER(WHERE (@source IS NULL OR source_id=@source)
                AND (@availability IS NULL OR availability=@availability))>0
            ORDER BY COUNT(*) DESC,visual_digest LIMIT @take OFFSET @skip
            """, ("protocol", VisualPolicy.Key), ("source", source is Guid id ? Id(id) : null),
            ("availability", (int?)availability), ("take", VisualPageSize + 1), ("skip", Offset(page)));
        using var reader = command.ExecuteReader();
        var groups = new List<VisualGroup>();
        while (reader.Read())
        {
            groups.Add(new VisualGroup(Hex(reader, 0)!, reader.GetInt32(1), reader.GetInt32(2), reader.GetInt64(3)));
        }
        return PageOf(groups);
    }

    public Page<VisualMember> VisualMembers(string digest, int page = 0)
    {
        var hash = Convert.FromHexString(digest);
        if (hash.Length != 32)
        {
            throw new ArgumentException("A canonical SHA-256 fingerprint is required.", nameof(digest));
        }
        using var connection = Open();
        using var command = Command(connection, $"""
            SELECT {MemberColumns} FROM visual_members WHERE protocol=@protocol AND visual_digest=@digest
            ORDER BY availability,row_id LIMIT @take OFFSET @skip
            """, ("protocol", VisualPolicy.Key), ("digest", hash), ("take", VisualPageSize + 1), ("skip", Offset(page)));
        return ReadVisualMembers(command, scores: false);
    }

    public Page<VisualMember> Similar(Guid anchor, int radius, Guid? source = null, int page = 0)
    {
        radius = Math.Clamp(radius, 0, CanonicalPixels.MaxRadius);
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        using var reference = Command(transaction, """
            SELECT perceptual FROM visual_members WHERE occurrence_id=@id AND protocol=@protocol AND availability=0
            """, ("id", Id(anchor)), ("protocol", VisualPolicy.Key));
        if (reference.ExecuteScalar() is not long raw)
        {
            return new Page<VisualMember>([], false);
        }
        var hash = unchecked((ulong)raw);
        var bands = radius <= 3
            ? Enumerable.Range(0, 4).Select(band => (band, CanonicalPixels.Band(hash, band)))
            : CanonicalPixels.CandidateBands(hash);
        // Values come only from bounded integer bit fields. Each pair is a seek on the posting list primary key.
        var buckets = string.Join(",", bands.Select(pair => FormattableString.Invariant($"({pair.Item1},{pair.Item2})")));
        using var query = Command(transaction, $"""
            WITH buckets(band,value) AS (VALUES {buckets}),
            hits AS MATERIALIZED (
                SELECT DISTINCT p.run_id FROM buckets b CROSS JOIN visual_bands p ON p.band=b.band AND p.value=b.value
            ),
            scored AS MATERIALIZED (
                SELECT {MemberColumns}, row_id, visual_distance(perceptual,@hash) AS distance
                FROM hits h CROSS JOIN visual_members v ON v.run_id=h.run_id
                WHERE protocol=@protocol AND occurrence_id<>@id AND availability=0 AND perceptual IS NOT NULL
                    AND (@source IS NULL OR source_id=@source)
            )
            SELECT {MemberColumns},distance FROM scored WHERE distance<=@distance
            ORDER BY distance,row_id LIMIT @take OFFSET @skip
            """, ("hash", raw), ("id", Id(anchor)), ("protocol", VisualPolicy.Key), ("distance", radius),
            ("source", source is Guid id ? Id(id) : null), ("take", VisualPageSize + 1), ("skip", Offset(page)));
        return ReadVisualMembers(query, scores: true);
    }

    private static Page<VisualMember> ReadVisualMembers(SqliteCommand query, bool scores)
    {
        using var reader = query.ExecuteReader();
        var members = new List<VisualMember>();
        while (reader.Read())
        {
            members.Add(new VisualMember(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2),
                reader.GetString(3), (FileAvailability)reader.GetInt32(4), reader.GetInt32(5), reader.GetInt32(6),
                Hex(reader, 7) ?? "", Hex(reader, 8), reader.GetString(9), ReadPerceptual(reader, 10),
                scores ? reader.GetInt32(11) : null));
        }
        return PageOf(members);
    }

    private static long Offset(int page) => (long)Math.Max(0, page) * VisualPageSize;
    private static Page<T> PageOf<T>(List<T> rows) => new(rows.Take(VisualPageSize).ToArray(), rows.Count > VisualPageSize);
    private static string? Hex(SqliteDataReader reader, int column) =>
        Blob(reader, column) is { } hash ? Convert.ToHexStringLower(hash) : null;
}
