using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue : IGeographicCatalogue
{
    private const string GeographicCurrentSql = """
        g.projection_version=1 AND g.metadata_run=m.run_id AND g.revision=i.revision AND m.revision=i.revision
        AND m.status IN (1,2,3) AND i.binding=s.binding AND i.last_job>=s.authoritative_job AND g.state<>5
        """;
    private const string GeographicStateSql = "CASE WHEN g.occurrence_id IS NULL THEN CASE WHEN m.occurrence_id IS NOT NULL AND " +
        "(m.status=4 OR m.revision<>i.revision OR i.binding<>s.binding OR i.last_job<s.authoritative_job) THEN 5 ELSE 0 END WHEN (" + GeographicCurrentSql + ") THEN g.state ELSE 5 END";
    private const string GeographicScopeSql = """
        (@source IS NULL OR i.source_id=@source) AND
        (@folder='' AND @recursive=1 OR
         i.relative_path=CASE WHEN @folder='' THEN i.file_name ELSE @folder||'/'||i.file_name END OR
         @recursive=1 AND substr(i.relative_path,1,length(@folder)+1)=@folder||'/')
        """;

    private static bool SaveGeography(SqliteTransaction transaction, MetadataRecord record, long metadataRun, bool force = false)
    {
        using var current = Command(transaction, """
            SELECT 1 FROM geographic_current WHERE occurrence_id=@id AND metadata_run=@run
            AND revision=@revision AND projection_version=@version AND state<>5
            """, ("id", Id(record.OccurrenceId)), ("run", metadataRun), ("revision", record.Revision), ("version", GeographicProjector.Version));
        if (!force && current.ExecuteScalar() is not null) return false;
        var projection = GeographicProjector.Project(record);
        using var save = Command(transaction, """
            INSERT INTO geographic_current(occurrence_id,occurrence_row,metadata_run,revision,projection_version,state,searchable,latitude,longitude,record_json)
            SELECT @id,i.row_id,@run,@revision,@version,@state,@searchable,@latitude,@longitude,@json FROM occurrences i
            JOIN metadata_current m ON m.occurrence_id=i.id
            WHERE i.id=@id AND i.revision=@revision AND m.revision=i.revision AND m.run_id=@run AND m.status<>4
            ON CONFLICT(occurrence_id) DO UPDATE SET metadata_run=excluded.metadata_run,revision=excluded.revision,
                projection_version=excluded.projection_version,state=excluded.state,searchable=excluded.searchable,
                latitude=excluded.latitude,longitude=excluded.longitude,record_json=excluded.record_json
            """, ("id", Id(record.OccurrenceId)), ("run", metadataRun), ("revision", record.Revision), ("version", GeographicProjector.Version),
            ("state", (int)projection.State), ("searchable", projection.Searchable && record.Status != MetadataStatus.Failed),
            ("latitude", projection.Latitude), ("longitude", projection.Longitude), ("json", JsonSerializer.Serialize(projection)));
        return save.ExecuteNonQuery() == 1;
    }

    private static void EnsureGeography(SqliteTransaction transaction, Guid occurrence)
    {
        using var query = Command(transaction, """
            SELECT m.run_id,r.record_json FROM metadata_current m JOIN metadata_runs r ON r.id=m.run_id
            LEFT JOIN geographic_current g ON g.occurrence_id=m.occurrence_id
            WHERE m.occurrence_id=@id AND m.status<>4 AND
                (g.occurrence_id IS NULL OR g.metadata_run<>m.run_id OR g.revision<>m.revision OR g.projection_version<>@version OR g.state=5)
            """, ("id", Id(occurrence)), ("version", GeographicProjector.Version));
        long run; MetadataRecord record;
        using (var reader = query.ExecuteReader())
        {
            if (!reader.Read()) return;
            run = reader.GetInt64(0); record = JsonSerializer.Deserialize<MetadataRecord>(reader.GetString(1))!;
        }
        SaveGeography(transaction, record, run);
    }

    public GeographicRecord? ReadGeography(Guid occurrence)
    {
        using var connection = Open();
        using var command = Command(connection, $"""
            SELECT g.revision,g.metadata_run,({GeographicCurrentSql}),g.record_json
            FROM geographic_current g JOIN occurrences i ON i.id=g.occurrence_id JOIN sources s ON s.id=i.source_id
            LEFT JOIN metadata_current m ON m.occurrence_id=i.id WHERE i.id=@id
            """, ("id", Id(occurrence)));
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        var current = !reader.IsDBNull(2) && reader.GetBoolean(2);
        var projection = JsonSerializer.Deserialize<GeographicProjection>(reader.GetString(3))!;
        if (!current) projection = projection with { State = GeographicState.Stale };
        return new(occurrence, reader.GetInt64(0), reader.GetInt64(1), current, projection);
    }

    public GeographicCoverage GeographicCounts(Guid? source = null)
    {
        using var connection = Open();
        using var command = Command(connection, $"""
            SELECT status,COUNT(*),SUM(searchable),SUM(unknown_datum) FROM (
            SELECT ({GeographicStateSql}) status,
                CASE WHEN ({GeographicCurrentSql}) AND g.searchable=1 THEN 1 ELSE 0 END searchable,
                CASE WHEN ({GeographicCurrentSql}) AND g.state=1 AND g.searchable=0 THEN 1 ELSE 0 END unknown_datum
            FROM occurrences i JOIN sources s ON s.id=i.source_id
            LEFT JOIN metadata_current m ON m.occurrence_id=i.id LEFT JOIN geographic_current g ON g.occurrence_id=i.id
            WHERE (@source IS NULL OR i.source_id=@source)) GROUP BY status
            """, ("source", source.HasValue ? Id(source.Value) : null));
        var counts = new long[6]; long searchable = 0; long unknown = 0;
        using var reader = command.ExecuteReader();
        while (reader.Read()) { counts[reader.GetInt32(0)] = reader.GetInt64(1); searchable += reader.GetInt64(2); unknown += reader.GetInt64(3); }
        return new(counts[0], counts[1], counts[2], counts[3], counts[4], counts[5], searchable, unknown);
    }

    public Task<GeographicRebuild> RebuildGeographyAsync(Guid? source = null, string folder = "", bool recursive = true,
        CancellationToken cancellation = default)
    {
        ValidateGeographicFolder(folder);
        return Task.Run(() =>
        {
            long after = 0; long updated = 0; long reused = 0;
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                var batch = new List<(long Row, Guid Id, long Run, string? Json)>();
                using (var connection = Open())
                using (var command = Command(connection, $"""
                    WITH batch AS MATERIALIZED (
                    SELECT i.row_id,i.id,m.run_id,m.revision FROM occurrences i NOT INDEXED
                    CROSS JOIN sources s ON s.id=i.source_id CROSS JOIN metadata_current m ON m.occurrence_id=i.id
                    WHERE i.row_id>@after AND i.binding=s.binding AND i.last_job>=s.authoritative_job
                        AND m.revision=i.revision AND m.status IN (1,2,3) AND ({GeographicScopeSql})
                    ORDER BY i.row_id LIMIT 64)
                    SELECT b.row_id,b.id,b.run_id,CASE WHEN g.metadata_run=b.run_id AND g.revision=b.revision
                        AND g.projection_version=@version AND g.state<>5 THEN NULL ELSE r.record_json END
                    FROM batch b JOIN metadata_runs r ON r.id=b.run_id LEFT JOIN geographic_current g ON g.occurrence_id=b.id
                    ORDER BY b.row_id
                    """, ("after", after), ("version", GeographicProjector.Version), ("source", source.HasValue ? Id(source.Value) : null),
                    ("folder", folder), ("recursive", recursive)))
                using (var reader = command.ExecuteReader())
                    while (reader.Read()) batch.Add((reader.GetInt64(0), Guid.Parse(reader.GetString(1)), reader.GetInt64(2), Text(reader, 3)));
                if (batch.Count == 0) break;
                var changes = Write(transaction =>
                {
                    long changed = 0;
                    foreach (var item in batch)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (item.Json is not null && SaveGeography(transaction, JsonSerializer.Deserialize<MetadataRecord>(item.Json)!, item.Run)) changed++;
                    }
                    return changed;
                });
                updated += changes; reused += batch.Count - changes; after = batch[^1].Row;
            }
            return new GeographicRebuild(updated, reused);
        }, cancellation);
    }

    private static void ValidateGeographicFolder(string folder)
    {
        if (folder.Length > 0 && (!folder.Split('/').All(ArchivePaths.SafeSegment) || folder.Contains('\\')))
            throw new ArgumentException("Enter a normalised relative folder.");
    }

    public GeographicPage SearchGeography(GeographicQuery query, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        using var connection = Open(); using var command = GeographicMapCommand(connection,query);
        using var registration = cancellation.Register(command.Cancel);
        using var reader = command.ExecuteReader();
        var matches = new List<GeographicMatch>();
        while (reader.Read())
        {
            cancellation.ThrowIfCancellationRequested();
            matches.Add(new(reader.GetInt64(0), Guid.Parse(reader.GetString(1)), reader.GetString(2), reader.GetString(3),
                reader.GetString(4), reader.GetDouble(5), reader.GetDouble(6), reader.IsDBNull(7) ? null : reader.GetDouble(7), Guid.Parse(reader.GetString(8))));
        }
        var more = matches.Count > query.Size;
        if (more) matches.RemoveAt(matches.Count - 1);
        return new(matches, more ? matches[^1].Row : null);
    }
    private Microsoft.Data.Sqlite.SqliteCommand GeographicMapCommand(Microsoft.Data.Sqlite.SqliteConnection connection, GeographicQuery query, bool cluster=false, int columns=24,int rows=12)
    {
        ValidateGeographicFolder(query.Folder);
        if (query.After < 0 || query.Size is < 1 or > 200) throw new ArgumentException("Invalid geographic page.");
        var radius = query.RadiusMetres.HasValue;
        if (radius == (query.Box is not null) || radius && (!query.Latitude.HasValue || !query.Longitude.HasValue))
            throw new ArgumentException("Choose either a bounding box or centre coordinates and a radius.");
        var box = radius ? GeographicMath.RadiusBox(query.Latitude!.Value, query.Longitude!.Value, query.RadiusMetres!.Value) : query.Box!;
        GeographicMath.ValidateBox(box);
        var westEast = box.West <= box.East ? new List<(double West, double East)> { (box.West, box.East) } : [(box.West, 180), (-180, box.East)];
        if (box.East == 180) westEast.Add((-180, -180));
        var parameters = new List<(string, object?)>
        {
            ("south",box.South), ("north",box.North), ("source",query.Source.HasValue?Id(query.Source.Value):null),
            ("folder",query.Folder), ("recursive",query.Recursive), ("after",query.After), ("limit",query.Size+1),
            ("latitude",query.Latitude??0), ("longitude",query.Longitude??0), ("radius",query.RadiusMetres)
        };
        var scans = new List<string>(); var exact = new List<string>();
        for (var n = 0; n < westEast.Count; n++)
        {
            parameters.Add(("west" + n, westEast[n].West)); parameters.Add(("east" + n, westEast[n].East));
            scans.Add($"SELECT id FROM geographic_spatial WHERE min_lat<=@north AND max_lat>=@south AND min_lon<=@east{n} AND max_lon>=@west{n}");
            exact.Add($"g.longitude BETWEEN @west{n} AND @east{n}");
        }
        AddMapParameters(parameters, query.Browse);
        parameters.AddRange(new (string,object?)[] { ("gridwest",box.West),("gridspan",box.West<=box.East?Math.Max(box.East-box.West,.0000001):360-box.West+box.East),("columns",columns),("rows",rows) });
        return Command(connection, $"""
            WITH candidates AS MATERIALIZED ({string.Join(" UNION ", scans)}), matches AS (
                SELECT i.row_id,i.id,i.file_name,i.relative_path,s.name,g.latitude,g.longitude,
                    CASE WHEN @radius IS NULL THEN NULL ELSE geographic_distance(@latitude,@longitude,g.latitude,g.longitude) END distance,i.source_id
                FROM candidates c CROSS JOIN geographic_current g ON g.occurrence_row=c.id CROSS JOIN occurrences i ON i.id=g.occurrence_id
                CROSS JOIN sources s ON s.id=i.source_id CROSS JOIN metadata_current m ON m.occurrence_id=i.id
                WHERE ({GeographicCurrentSql}) AND g.searchable=1 AND i.row_id>@after
                    AND g.latitude BETWEEN @south AND @north AND ({string.Join(" OR ", exact)}) AND ({GeographicScopeSql}) AND ({MapWhere("i", "c.id")}))
            {(cluster ? "SELECT COUNT(*),AVG(latitude),AVG(CASE WHEN longitude<@gridwest THEN longitude+360 ELSE longitude END),MIN(latitude),MAX(latitude),MIN(CASE WHEN longitude<@gridwest THEN longitude+360 ELSE longitude END),MAX(CASE WHEN longitude<@gridwest THEN longitude+360 ELSE longitude END),MIN(id) FROM matches GROUP BY MIN(@columns-1,CAST((CASE WHEN longitude<@gridwest THEN longitude+360 ELSE longitude END-@gridwest)/@gridspan*@columns AS INTEGER)),MIN(@rows-1,CAST((latitude-@south)/MAX(@north-@south,0.0000001)*@rows AS INTEGER))" : "SELECT * FROM matches WHERE @radius IS NULL OR distance<=@radius ORDER BY row_id LIMIT @limit")}
            """, parameters.ToArray());
    }

}
