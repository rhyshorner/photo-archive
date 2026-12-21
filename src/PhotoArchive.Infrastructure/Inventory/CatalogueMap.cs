using PhotoArchive.Application.Geography;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue
{
    private static string MapPlace(string row,bool name=false) => $"EXISTS(SELECT 1 {AssociationJoins} WHERE i.row_id={row} AND p.archived=0 AND (@mapplace IS NULL OR p.id=@mapplace) AND ({AssociationStateSql})=1 AND NOT ({AssociationReview}) AND ({(name?"filename_contains(p.name,@mapname) OR EXISTS(SELECT 1 FROM saved_place_aliases pa WHERE pa.place_id=p.id AND filename_contains(pa.alias,@mapname))":"1")}))";
    private static string MapWhere(string alias,string row) => $"""
        (@mapfrom IS NULL OR (length(m.capture_date)>=10 AND substr(m.capture_date,1,10)>=@mapfrom))
        AND (@mapthrough IS NULL OR (length(m.capture_date)>=10 AND substr(m.capture_date,1,10)<=@mapthrough))
        AND (@mapplace IS NULL OR {MapPlace(row)})
        AND (@mapname='' OR {MapPlace(row,true)} OR EXISTS(SELECT 1 FROM json_each(g.record_json,'$.Locations') location WHERE filename_contains(json_extract(location.value,'$.Value'),@mapname))
        OR EXISTS(SELECT 1 {EnrichmentJoins} WHERE i.row_id={row} AND ({EnrichmentCurrent}) AND r.status=0
            AND (filename_contains(r.country,@mapname) OR filename_contains(r.region,@mapname)
            OR filename_contains(json_extract(r.result,'$.Locality'),@mapname) OR filename_contains(json_extract(r.result,'$.LocalGovernmentArea'),@mapname)
            OR EXISTS(SELECT 1 FROM json_each(r.result,'$.Settlements') n WHERE filename_contains(json_extract(n.value,'$.Name'),@mapname)))))
        """;
    private static void AddMapParameters(List<(string,object?)> parameters,MapBrowseFilter? filter)
    {
        filter ??=new();
        if(filter.Name.Length>512 || filter.From>filter.Through)throw new ArgumentException("Invalid map filters.");
        parameters.AddRange(new (string,object?)[] { ("mapfrom",filter.From?.ToString("yyyy-MM-dd")),("mapthrough",filter.Through?.ToString("yyyy-MM-dd")),
            ("mapname",filter.Name.Trim()),("mapplace",filter.Place.HasValue?Id(filter.Place.Value):null),("pack",filter.Pack),("implementation",ReverseGeographicResult.Implementation) });
    }
    public IReadOnlyList<PhotoArchive.Application.Places.SavedPlace> MapPlaces(GeographicBox box,string text="",CancellationToken cancellation=default)
    {
        GeographicMath.ValidateBox(box);if(text.Length>512)throw new ArgumentException("Place text too long.");
        using var c=Open();using var q=Command(c,"""
            SELECT DISTINCT p.record_json FROM saved_place_spatial b CROSS JOIN saved_places p ON p.row_id=CAST(b.id/2 AS INTEGER)
            WHERE b.min_lat<=@north AND b.max_lat>=@south AND p.archived=0
            AND ((@west<=@east AND b.min_lon<=@east AND b.max_lon>=@west) OR (@west>@east AND (b.max_lon>=@west OR b.min_lon<=@east)))
            AND (@text='' OR filename_contains(p.name,@text) OR EXISTS(SELECT 1 FROM saved_place_aliases a WHERE a.place_id=p.id AND filename_contains(a.alias,@text)))
            ORDER BY p.id LIMIT 256
            """,("south",box.South),("north",box.North),("west",box.West),("east",box.East),("text",text));
        using var registration=cancellation.Register(q.Cancel);using var r=q.ExecuteReader();var places=new List<PhotoArchive.Application.Places.SavedPlace>();
        while(r.Read()){cancellation.ThrowIfCancellationRequested();places.Add(System.Text.Json.JsonSerializer.Deserialize<PhotoArchive.Application.Places.SavedPlace>(r.GetString(0))!);}return places;
    }
    public IReadOnlyList<MapCluster> MapClusters(GeographicQuery query,CancellationToken cancellation=default,int columns=24,int rows=12)
    {
        if(query.Box is null || columns is <1 or >32 || rows is <1 or >24)throw new ArgumentException("Invalid map grid.");
        cancellation.ThrowIfCancellationRequested();using var c=Open();using var q=GeographicMapCommand(c,query with { After=0 },true,columns,rows);
        using var registration=cancellation.Register(q.Cancel);using var r=q.ExecuteReader();var result=new List<MapCluster>();
        while(r.Read()) { cancellation.ThrowIfCancellationRequested();result.Add(new(r.GetInt64(0),r.GetDouble(1),MapView.Wrap(r.GetDouble(2)),new(Math.Max(-90,r.GetDouble(3)-1e-8),MapView.Wrap(r.GetDouble(5)-1e-8),Math.Min(90,r.GetDouble(4)+1e-8),MapView.Wrap(r.GetDouble(6)+1e-8)),Guid.Parse(r.GetString(7)))); }
        return result;
    }
    public MapListPage MapUnlocated(GeographicQuery query,MapEvidence evidence,CancellationToken cancellation=default)
    {
        if(evidence==MapEvidence.Observed || !Enum.IsDefined(evidence) || query.Size is <1 or >200 || query.After<0)throw new ArgumentException("Invalid map page.");
        ValidateGeographicFolder(query.Folder);cancellation.ThrowIfCancellationRequested();
        var current=GeographicCurrentSql.Replace("i.","o.",StringComparison.Ordinal);
        string Temporal(string condition) => $"EXISTS(SELECT 1 FROM temporal_current tc JOIN temporal_runs r ON r.id=tc.run_id JOIN occurrences i ON i.id=tc.occurrence_id JOIN sources s ON s.id=i.source_id LEFT JOIN temporal_settings ts ON ts.source_id=s.id WHERE i.row_id=o.row_id AND {condition})";
        var predicate=evidence switch {
            MapEvidence.ConfirmedPlace=>MapPlace("o.row_id"),
            MapEvidence.Contextual=>Temporal($"({TemporalCurrentSql}) AND json_extract(r.record_json,'$.Result.Outcome')=0"),
            MapEvidence.Conflicting=>$"(g.state=3 AND ({current}) OR {Temporal($"({TemporalCurrentSql}) AND json_extract(r.record_json,'$.Result.Outcome')=2")})",
            MapEvidence.Stale=>$"(g.occurrence_id IS NOT NULL AND NOT COALESCE(({current}),0) OR {Temporal($"NOT COALESCE(({TemporalCurrentSql}),0)")}" +
                $" OR EXISTS(SELECT 1 {EnrichmentJoins} WHERE i.row_id=o.row_id AND r.id IS NOT NULL AND NOT COALESCE(({EnrichmentCurrent}),0))" +
                $" OR EXISTS(SELECT 1 {AssociationJoins} WHERE i.row_id=o.row_id AND (({AssociationStateSql})=4 OR ({AssociationReview}))))",
            _=>Temporal($"({TemporalCurrentSql}) AND json_extract(r.record_json,'$.Result.Outcome')=1") };
        var p=new List<(string,object?)> { ("source",query.Source.HasValue?Id(query.Source.Value):null),("folder",query.Folder),("recursive",query.Recursive),("after",query.After),("limit",query.Size+1) };AddMapParameters(p,query.Browse);
        var ids=evidence switch {
            MapEvidence.ConfirmedPlace=>"SELECT DISTINCT occurrence_id id FROM saved_place_associations WHERE decision=1",
            MapEvidence.Contextual=>"SELECT tc.occurrence_id id FROM temporal_current tc JOIN temporal_runs tr ON tr.id=tc.run_id WHERE json_extract(tr.record_json,'$.Result.Outcome')=0",
            MapEvidence.Insufficient=>"SELECT tc.occurrence_id id FROM temporal_current tc JOIN temporal_runs tr ON tr.id=tc.run_id WHERE json_extract(tr.record_json,'$.Result.Outcome')=1",
            MapEvidence.Conflicting=>"SELECT occurrence_id id FROM geographic_current WHERE state=3 UNION SELECT tc.occurrence_id FROM temporal_current tc JOIN temporal_runs tr ON tr.id=tc.run_id WHERE json_extract(tr.record_json,'$.Result.Outcome')=2",
            _=>"SELECT occurrence_id id FROM geographic_current UNION SELECT occurrence_id FROM temporal_current UNION SELECT occurrence_id FROM enrichment_current UNION SELECT occurrence_id FROM saved_place_associations" };
        using var c=Open();using var q=Command(c,$"""
            WITH ids AS MATERIALIZED ({ids})
            SELECT o.row_id,o.id,o.source_id,o.file_name,o.relative_path FROM ids candidate CROSS JOIN occurrences o ON o.id=candidate.id JOIN sources s ON s.id=o.source_id
            LEFT JOIN metadata_current m ON m.occurrence_id=o.id LEFT JOIN geographic_current g ON g.occurrence_id=o.id
            WHERE o.row_id>@after AND o.binding=s.binding AND o.last_job>=s.authoritative_job
            AND ({GeographicScopeSql.Replace("i.","o.",StringComparison.Ordinal)}) AND ({MapWhere("o","o.row_id")}) AND ({predicate})
            ORDER BY o.row_id LIMIT @limit
            """,p.ToArray());
        using var registration=cancellation.Register(q.Cancel);using var r=q.ExecuteReader();var items=new List<MapListItem>();
        while(r.Read()){cancellation.ThrowIfCancellationRequested();items.Add(new(r.GetInt64(0),Guid.Parse(r.GetString(1)),Guid.Parse(r.GetString(2)),r.GetString(3),r.GetString(4),evidence+" — no precise position asserted"));}
        var more=items.Count>query.Size;if(more)items.RemoveAt(items.Count-1);return new(items,more?items[^1].Row:null);
    }
}
