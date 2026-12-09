using Microsoft.Data.Sqlite;
using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue
{
    public BinaryOverview BinaryCounts(Guid? sourceId = null)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        var source = sourceId.HasValue ? Id(sourceId.Value) : null;
        using var coverage = Command(transaction, $"""
            SELECT COUNT(*),COUNT(*) FILTER(WHERE availability=0),
                COUNT(*) FILTER(WHERE availability=0 AND status=1),COUNT(*) FILTER(WHERE availability=0 AND status=0),
                COUNT(*) FILTER(WHERE availability=0 AND status=2),COUNT(*) FILTER(WHERE availability=0 AND status=3),
                (SELECT COUNT(*) FROM jobs WHERE kind=2 AND state<4 AND (@source IS NULL OR source_id=@source))
            FROM (SELECT ({AvailabilitySql}) AS availability, ({BinaryStatusSql}) AS status
                FROM occurrences i JOIN sources s ON s.id=i.source_id
                LEFT JOIN binary_current p ON p.occurrence_id=i.id LEFT JOIN binary_attempts b ON b.id=p.attempt_id
                WHERE @source IS NULL OR i.source_id=@source)
            """, ("source", source));
        BinaryOverview result;
        using (var row = coverage.ExecuteReader())
        {
            row.Read();
            result = new BinaryOverview(row.GetInt64(0), row.GetInt64(1), row.GetInt64(2), row.GetInt64(3),
                row.GetInt64(4), row.GetInt64(5), 0, 0, 0, 0, 0, 0, 0, 0, row.GetInt32(6));
        }
        using var groups = Command(transaction, """
            SELECT size, COUNT(*), COUNT(*) FILTER(WHERE availability=0), COUNT(*) FILTER(WHERE availability=1),
                COUNT(*) FILTER(WHERE availability=2), COUNT(*) FILTER(WHERE availability=3)
            FROM binary_members WHERE @source IS NULL OR source_id=@source
            GROUP BY digest,size
            """, ("source", source));
        using var group = groups.ExecuteReader();
        long unique = 0, exact = 0, members = 0, redundant = 0, offline = 0, missing = 0, previous = 0;
        decimal bytes = 0;
        while (group.Read())
        {
            var present = group.GetInt64(2);
            if (present > 0)
            {
                unique++;
            }
            if (present >= 2)
            {
                exact++;
                members += present;
                redundant += present - 1;
                bytes += (decimal)(present - 1) * group.GetInt64(0);
            }
            if (group.GetInt64(1) >= 2)
            {
                missing += group.GetInt64(3);
                offline += group.GetInt64(4);
                previous += group.GetInt64(5);
            }
        }
        return result with { UniqueIdentities = unique, Groups = exact, GroupMembers = members, Redundant = redundant,
            LogicalRedundantBytes = bytes, OfflineMembers = offline, MissingMembers = missing, PreviousBindingMembers = previous };
    }

    public Page<DuplicateGroup> Duplicates(DuplicateQuery filter, int size = 50)
    {
        var limit = Math.Clamp(size, 1, 200);
        var order = filter.Sort == DuplicateSort.RedundantBytes ? "size*(COUNT(*)-1)" : "COUNT(*)";
        using var connection = Open();
        using var command = Command(connection, $"""
            SELECT digest,size,COUNT(*),COUNT(*) FILTER(WHERE availability=0),COUNT(*) FILTER(WHERE link_count>1)
            FROM binary_members
            GROUP BY digest,size
            HAVING COUNT(*)>=2 AND COUNT(*) FILTER(WHERE (@source IS NULL OR source_id=@source)
                AND (@availability IS NULL OR availability=@availability))>0
            ORDER BY {order} DESC,digest,size
            LIMIT @limit OFFSET @skip
            """, ("source", filter.Source is Guid id ? Id(id) : null), ("availability", (int?)filter.Availability),
            ("limit", limit + 1), ("skip", (long)Math.Max(0, filter.Page) * limit));
        using var reader = command.ExecuteReader();
        var results = new List<DuplicateGroup>();
        while (reader.Read())
        {
            results.Add(new DuplicateGroup(new FingerprintKey(Convert.ToHexStringLower((byte[])reader[0]), reader.GetInt64(1)),
                reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4)));
        }
        return new Page<DuplicateGroup>(results.Take(limit).ToArray(), results.Count > limit);
    }

    public Page<DuplicateMember> DuplicateMembers(FingerprintKey key, int page = 0, int size = 100)
    {
        var digest = Convert.FromHexString(key.Hex);
        if (digest.Length != FingerprintProtocol.DigestBytes || key.Size < 0)
        {
            throw new ArgumentException("A SHA-256 identity and byte length are required.", nameof(key));
        }
        var limit = Math.Clamp(size, 1, 200);
        using var connection = Open();
        using var command = Command(connection, """
            SELECT x.id,x.file_name,x.relative_path,x.source_name,x.modified_ticks,x.created_ticks,x.finished_at,
                x.availability,x.link_count,
                CASE WHEN m.status IS NULL THEN 0 WHEN m.revision<>x.revision OR x.availability=3 THEN 4 ELSE m.status END
            FROM binary_members x LEFT JOIN metadata_current m ON m.occurrence_id=x.id
            WHERE x.digest=@digest AND x.size=@size
            ORDER BY x.availability,x.row_id LIMIT @limit OFFSET @skip
            """, ("digest", digest), ("size", key.Size), ("limit", limit + 1), ("skip", (long)Math.Max(0, page) * limit));
        using var reader = command.ExecuteReader();
        var members = new List<DuplicateMember>();
        while (reader.Read())
        {
            members.Add(new DuplicateMember(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2),
                reader.GetString(3), Utc(reader.GetInt64(4)), reader.IsDBNull(5) ? null : Utc(reader.GetInt64(5)),
                Time(reader.GetInt64(6)), (FileAvailability)reader.GetInt32(7), (uint)reader.GetInt64(8),
                (MetadataStatus)reader.GetInt32(9)));
        }
        return new Page<DuplicateMember>(members.Take(limit).ToArray(), members.Count > limit);
    }
}
