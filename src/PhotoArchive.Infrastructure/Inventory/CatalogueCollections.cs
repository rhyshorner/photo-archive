using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue
{
    private static string LocationPredicate(LocationScope scope)
    {
        var observed = $"({GeographicCurrentSql}) AND m.status IN (1,2)";
        return scope switch
        {
            LocationScope.Recorded => $"{observed} AND g.state=1 AND g.searchable=1",
            LocationScope.Missing => $"{observed} AND g.state=0",
            LocationScope.Uncertain => $"{observed} AND g.state IN (2,3,4)",
            LocationScope.UnsupportedCoordinates => $"{observed} AND g.state=1 AND g.searchable=0",
            LocationScope.Confirmed => $"""
                EXISTS(SELECT 1 FROM saved_place_associations a JOIN saved_places p ON p.id=a.place_id
                    WHERE a.occurrence_id=i.id AND p.archived=0 AND ({AssociationStateSql})=1 AND NOT ({AssociationReview}))
                """,
            LocationScope.Unprocessed => $"NOT COALESCE(({observed}),0)",
            LocationScope.Suggested => $"""
                EXISTS(SELECT 1 FROM temporal_current tc JOIN temporal_runs r ON r.id=tc.run_id
                    JOIN temporal_settings ts ON ts.source_id=i.source_id
                    WHERE tc.occurrence_id=i.id AND ({TemporalCurrentSql}) AND json_extract(r.record_json,'$.Result.Outcome')=0)
                """,
            _ => throw new ArgumentException("Unknown location filter.")
        };
    }

    public IReadOnlyDictionary<LocationScope, long> LocationCoverage(string? pack, CancellationToken token = default)
    {
        var filters = Enum.GetValues<LocationScope>();
        var counts = string.Join(",", filters.Select(f => $"COUNT(*) FILTER(WHERE {LocationPredicate(f)})"));
        using var connection = Open();
        using var query = Command(connection, $"""
            SELECT {counts} FROM occurrences i JOIN sources s ON s.id=i.source_id
            LEFT JOIN metadata_current m ON m.occurrence_id=i.id
            LEFT JOIN geographic_current g ON g.occurrence_id=i.id
            """, ("pack", pack));
        using var cancel = token.Register(query.Cancel);
        using var reader = query.ExecuteReader();
        reader.Read();
        return filters.ToDictionary(f => f, f => reader.GetInt64((int)f));
    }

    // Aggregate in SQLite and return only one current representative per collection.
    public CollectionPage Collections(CollectionKind kind, string search, CollectionSort sort, int offset,
        CancellationToken token = default)
    {
        const int limit = 24;
        if (offset < 0 || search.Length > 512) throw new ArgumentException("Invalid collection query.");
        var (catalogue, members) = kind switch
        {
            CollectionKind.People => ("""
                SELECT id,name,NULL detail,1 confirmed,representative preferred FROM named_people
                WHERE archived=0 AND (@text='' OR filename_contains(name,@text) OR EXISTS(
                    SELECT 1 FROM json_each(aliases) WHERE filename_contains(value,@text)))
                """, $"""
                SELECT ir.person collection, i.id photo,ir.face face,0 pending
                FROM identity_current ic JOIN identity_reviews ir ON ir.id=ic.review
                JOIN occurrences i ON i.id=ic.occurrence JOIN sources s ON s.id=i.source_id
                WHERE ({ConfirmedIdentitySql})
                """),
            CollectionKind.Places => ("""
                SELECT id,name,category detail,1 confirmed,NULL preferred FROM saved_places
                WHERE archived=0 AND (@text='' OR filename_contains(name,@text) OR EXISTS(
                    SELECT 1 FROM saved_place_aliases WHERE place_id=saved_places.id AND filename_contains(alias,@text)))
                """, $"""
                SELECT p.id collection,i.id photo,NULL face,CASE WHEN ({AssociationStateSql})=1 THEN 0 ELSE 1 END pending
                {AssociationJoins}
                WHERE ({AssociationStateSql}) IN (0,1,3,4) AND NOT ({AssociationReview})
                """),
            CollectionKind.Events => ("""
                SELECT id,name,type detail,confirmed,NULL preferred FROM archive_events
                WHERE archived=0 AND (@text='' OR filename_contains(name,@text) OR filename_contains(type,@text))
                """, $"""
                SELECT em.event_id collection,i.id photo,NULL face,em.decision=0 pending
                FROM event_members em JOIN occurrences i ON i.id=em.occurrence JOIN sources s ON s.id=i.source_id
                LEFT JOIN metadata_current m ON m.occurrence_id=i.id
                WHERE em.revision=i.revision AND em.binding=i.binding AND i.binding=s.binding AND i.last_job>=s.authoritative_job
                    AND (em.decision=1 OR em.decision=0 AND em.metadata_run=m.run_id AND em.input_key=({EventInputKeySql}))
                """),
            CollectionKind.Albums => ("""
                SELECT id,name,description detail,1 confirmed,NULL preferred FROM virtual_albums
                WHERE archived=0 AND (@text='' OR filename_contains(name,@text) OR filename_contains(description,@text))
                """, """
                SELECT am.album_id collection,i.id photo,NULL face,0 pending
                FROM album_members am JOIN occurrences i ON i.id=am.occurrence JOIN sources s ON s.id=i.source_id
                WHERE am.revision=i.revision AND am.binding=i.binding AND i.binding=s.binding AND i.last_job>=s.authoritative_job
                """),
            _ => throw new ArgumentException("Unknown collection.")
        };
        var order = sort switch
        {
            CollectionSort.Name => "name COLLATE NOCASE,id",
            CollectionSort.MostPhotographs => "photos DESC,name COLLATE NOCASE,id",
            CollectionSort.Newest => "last_date DESC,name COLLATE NOCASE,id",
            _ => throw new ArgumentException("Unknown sort order.")
        };
        using var c = Open();
        using var q = Command(c, $"""
            WITH collections AS ({catalogue}), members AS ({members}),
            ranked AS (
                SELECT a.collection,a.photo,a.face,a.pending,
                    CASE WHEN ({MetadataStatusSql}) IN (1,2) THEN m.capture_date END capture,
                    ROW_NUMBER() OVER(PARTITION BY a.collection ORDER BY
                        a.pending,CASE WHEN a.photo=d.preferred THEN 0 ELSE 1 END,
                        CASE WHEN ({AvailabilitySql})=0 THEN 0 ELSE 1 END,i.row_id,a.face) priority
                FROM members a JOIN collections d ON d.id=a.collection
                JOIN occurrences i ON i.id=a.photo JOIN sources s ON s.id=i.source_id
                LEFT JOIN metadata_current m ON m.occurrence_id=i.id
            ), summary AS (
                SELECT d.id,d.name,d.detail,d.confirmed,
                    COUNT(DISTINCT CASE WHEN a.pending=0 THEN a.photo END) photos,
                    COUNT(DISTINCT CASE WHEN a.pending=1 THEN a.photo END) waiting,
                    MIN(a.capture) first_date,MAX(a.capture) last_date,
                    MAX(CASE WHEN a.priority=1 THEN a.photo END) cover,
                    MAX(CASE WHEN a.priority=1 THEN a.face END) representative
                FROM collections d LEFT JOIN ranked a ON a.collection=d.id GROUP BY d.id
                ORDER BY {order} LIMIT @limit OFFSET @offset
            )
            SELECT {EventPhotoColumns},d.id,d.name,d.detail,d.confirmed,d.photos,d.waiting,d.first_date,d.last_date,d.representative
            FROM summary d LEFT JOIN occurrences i ON i.id=d.cover LEFT JOIN sources s ON s.id=i.source_id
            LEFT JOIN metadata_current m ON m.occurrence_id=i.id
            ORDER BY {order.Replace("name ", "d.name ").Replace(",id", ",d.id")}
            """, ("text", search.Trim()), ("limit", limit + 1), ("offset", offset));
        using var registration = token.Register(q.Cancel);
        using var reader = q.ExecuteReader();
        var result = new List<CollectionSummary>();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            result.Add(new(Guid.Parse(reader.GetString(10)), reader.GetString(11), Text(reader, 12), reader.GetInt64(14),
                reader.GetInt64(15), reader.GetBoolean(13), Text(reader, 16), Text(reader, 17),
                reader.IsDBNull(0) ? null : ReadEventPhoto(reader), reader.IsDBNull(18) ? null : reader.GetInt64(18)));
        }
        return new(result.Take(limit).ToArray(), result.Count > limit);
    }

    public IReadOnlyList<SuggestedGroup> SuggestedPeople(long run, int offset, CancellationToken token)
    {
        using var c = Open();
        using var q = Command(c, $"""
            SELECT g.group_id,COUNT(*),COUNT(DISTINCT pm.photograph),
                SUM(CASE WHEN x.face IS NULL AND ({ConfirmedIdentitySql}) THEN 1 ELSE 0 END),
                SUM(CASE WHEN x.face IS NOT NULL OR ir.rejected=1 THEN 1 ELSE 0 END),
                COALESCE(MAX(CASE WHEN x.face IS NULL AND pm.face_id=g.representative THEN pm.face_id END),
                         MIN(CASE WHEN x.face IS NULL THEN pm.face_id END))
            FROM people_groups g JOIN people_members pm ON pm.run_id=g.run_id AND pm.group_id=g.group_id
            JOIN occurrences i ON i.id=pm.photograph JOIN sources s ON s.id=i.source_id
            JOIN face_detections fd ON fd.id=pm.face_id JOIN face_runs fr ON fr.id=fd.run_id
            LEFT JOIN identity_current ic ON ic.occurrence=i.id AND ic.revision=fr.revision AND ic.binding=i.binding AND ic.detection=fd.detection_id
            LEFT JOIN identity_reviews ir ON ir.id=ic.review
            LEFT JOIN identity_group_rejections x ON x.face=pm.face_id AND x.group_id=pm.group_id
            WHERE g.run_id=@run GROUP BY g.group_id ORDER BY g.anchor LIMIT 24 OFFSET @offset
            """, ("run", run), ("offset", Math.Max(0, offset)));
        using var registration = token.Register(q.Cancel);
        using var reader = q.ExecuteReader();
        var result = new List<SuggestedGroup>();
        while (reader.Read())
            result.Add(new(run, reader.GetString(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3),
                reader.GetInt64(4), reader.IsDBNull(5) ? null : reader.GetInt64(5)));
        return result;
    }
}
