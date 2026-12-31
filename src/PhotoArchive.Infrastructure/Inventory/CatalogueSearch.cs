using System.Globalization;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.Semantics;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue
{
    // Index only selected observation and validated description fields. Current pointers are checked at query time.
    private const string SearchTables = """
        CREATE VIRTUAL TABLE description_text USING fts5(text,tokenize='unicode61');
        CREATE VIRTUAL TABLE observation_text USING fts5(text,tokenize='unicode61');
        
        CREATE INDEX metadata_capture ON metadata_current(capture_date);
        CREATE TRIGGER description_text_insert AFTER INSERT ON description_suggestions WHEN new.output IS NOT NULL AND new.suspicious=0 BEGIN
            INSERT INTO description_text(rowid,text) SELECT new.id,group_concat(value,' ') FROM json_each(new.output)
            WHERE key IN ('title','shortDescription','detailedDescription','scene','environment','event','activities','objects','animals','clothing','keywords'); END;
        CREATE TRIGGER observation_text_insert AFTER INSERT ON metadata_runs WHEN json_valid(new.record_json) BEGIN
            INSERT INTO observation_text(rowid,text) SELECT new.id,group_concat(json_extract(value,'$.Value'),' ') FROM json_each(new.record_json,'$.Assertions')
            WHERE json_extract(value,'$.Field') IN ('title','description','caption','keyword','keywords','location','person','people','event','creator','copyright'); END;
        CREATE TRIGGER observation_text_update AFTER UPDATE OF record_json ON metadata_runs BEGIN
            DELETE FROM observation_text WHERE rowid=new.id;
            INSERT INTO observation_text(rowid,text) SELECT new.id,group_concat(json_extract(value,'$.Value'),' ') FROM json_each(new.record_json,'$.Assertions') WHERE json_extract(value,'$.Field') IN ('title','description','caption','keyword','keywords','location','person','people','event','creator','copyright'); END;
        INSERT INTO description_text(rowid,text) SELECT d.id,group_concat(j.value,' ') FROM description_suggestions d,json_each(d.output) j
            WHERE d.output IS NOT NULL AND d.suspicious=0 AND j.key IN ('title','shortDescription','detailedDescription','scene','environment','event','activities','objects','animals','clothing','keywords') GROUP BY d.id;
        INSERT INTO observation_text(rowid,text) SELECT m.id,group_concat(json_extract(j.value,'$.Value'),' ') FROM metadata_runs m,json_each(m.record_json,'$.Assertions') j
            WHERE json_extract(j.value,'$.Field') IN ('title','description','caption','keyword','keywords','location','person','people','event','creator','copyright') GROUP BY m.id;
        """;

    public PhotoPage SearchPhotos(PhotoQuery query, SemanticQuery? semantic = null, CancellationToken cancellation = default)
    {
        if (query.Size is < 1 or > 100 || query.Offset < 0 || query.Offset > 1_000_000 ||
            new[] { query.Text, query.Path, query.Ocr, query.Camera }.Any(x => x.Length > 512) ||
            query.From > query.Through || query.People?.Length > 20 || !Enum.IsDefined(query.Sort) || !Enum.IsDefined(query.Field))
            throw new ArgumentException("Invalid photo search criteria.");
        if (query.Bounds is { } box) GeographicMath.ValidateBox(box);
        cancellation.ThrowIfCancellationRequested();
        var conditions = new List<string> { "1=1" };
        var args = new List<(string, object?)>();
        void Predicate(string sql, string key, object? value) { conditions.Add(sql); args.Add((key, value)); }
        string Phrase(string value) => "\"" + value.Trim().Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        const string present = "i.binding=s.binding AND i.last_job>=s.authoritative_job";
        var metadataCurrent = $"({MetadataStatusSql}) IN (1,2) AND ({present})";
        if (query.Source is { } source) Predicate("i.source_id=@source", "source", Id(source));
        if (query.Path.Trim().Length > 0) Predicate("filename_contains(i.relative_path,@path)", "path", query.Path.Trim());
        if (query.Availability is { } availability) Predicate($"({AvailabilitySql})=@availability", "availability", (int)availability);
        if (query.Metadata is { } status) Predicate($"({MetadataStatusSql})=@status", "status", (int)status);
        if (query.Review is { } review)
        {
            Predicate($"""
                (CASE WHEN dr.id IS NULL THEN 0 WHEN dr.revision<>i.revision OR dr.binding<>i.binding OR NOT ({present}) THEN 3
                    WHEN dr.rejected=1 THEN 2 WHEN EXISTS(SELECT 1 FROM archive_operations op WHERE op.state=4 AND json_extract(op.plan,'$.Kind') IN(0,3) AND json_extract(op.plan,'$.ReviewVersion')=dr.id) THEN 4 ELSE 1 END)=@review
                """, "review", (int)review);
        }
        if (query.Camera.Trim().Length > 0) Predicate($"{metadataCurrent} AND filename_contains(m.camera,@camera)", "camera", query.Camera.Trim());
        if (query.From is { } from) Predicate($"{metadataCurrent} AND length(m.capture_date)>=10 AND substr(m.capture_date,1,10)>=@from", "from", from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        if (query.Through is { } through) Predicate($"{metadataCurrent} AND length(m.capture_date)>=10 AND substr(m.capture_date,1,10)<=@through", "through", through.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        if (query.ExactDuplicates) conditions.Add($"({BinaryStatusSql})=1 AND ({KnownBinaryMembers})>=2");
        var matches = new List<string>();
        void Match(string label, string condition) => matches.Add($"CASE WHEN {condition} THEN '{label} · ' ELSE '' END");
        // The broad index can match across field boundaries. Only name a specific field
        // when its own value also contains the term, otherwise retain the index source.
        void IndexedMatch(string source, string condition, params (string Label, string Test)[] fields)
        {
            var cases = string.Join(" ", fields.Select(f => $"WHEN {f.Test} THEN '{f.Label} · '"));
            matches.Add($"CASE WHEN {condition} THEN CASE {cases} ELSE '{source} · ' END ELSE '' END");
        }
        string Observation(params string[] fields) => $"""
            EXISTS(SELECT 1 FROM metadata_runs r, json_each(r.record_json,'$.Assertions') j
                WHERE r.id=m.run_id AND json_extract(j.value,'$.Field') IN ('{string.Join("','", fields)}')
                AND filename_contains(json_extract(j.value,'$.Value'),@literal))
            """;
        const string ocr = """
            EXISTS(SELECT 1 FROM ocr_current oc JOIN ocr_runs o ON o.id=oc.run_id
                WHERE oc.occurrence_id=i.id AND o.revision=i.revision AND o.status=0
                AND o.id IN(SELECT rowid FROM ocr_text WHERE ocr_text MATCH @text))
            """;
        if (query.Text.Trim().Length > 0)
        {
            args.AddRange([("literal", query.Text.Trim()), ("text", Phrase(query.Text))]);
            var field = query.Field;
            if (field is SearchField.All or SearchField.Filename)
                Match("Filename", "filename_contains(i.file_name,@literal)");
            if (field is SearchField.All or SearchField.Folder)
                Match("Folder", "filename_contains(substr(i.relative_path,1,length(i.relative_path)-length(i.file_name)),@literal)");
            if (field == SearchField.All)
                Match("Relative path", "filename_contains(i.relative_path,@literal) AND NOT filename_contains(i.file_name,@literal) AND NOT filename_contains(substr(i.relative_path,1,length(i.relative_path)-length(i.file_name)),@literal)");
            if (field is SearchField.All or SearchField.ConfirmedPeople)
                Match("Confirmed person", $"""
                    i.id IN (SELECT ic.occurrence FROM named_people np
                        JOIN identity_reviews ir ON ir.person=np.id JOIN identity_current ic ON ic.review=ir.id
                        JOIN occurrences i ON i.id=ic.occurrence JOIN sources s ON s.id=i.source_id
                        WHERE np.archived=0 AND ({ConfirmedIdentitySql}) AND (filename_contains(np.name,@literal)
                        OR EXISTS(SELECT 1 FROM json_each(np.aliases) WHERE filename_contains(value,@literal))))
                    """);
            if (field is SearchField.All or SearchField.Ocr) Match("Text in photograph", $"{present} AND {ocr}");
            if (field == SearchField.Camera) Match("Camera", $"{metadataCurrent} AND filename_contains(m.camera,@literal)");
            if (field is SearchField.All or SearchField.Observations)
                IndexedMatch("Observed metadata text",
                    $"{metadataCurrent} AND m.run_id IN (SELECT rowid FROM observation_text WHERE observation_text MATCH @text)",
                    ("Observed title", Observation("title")), ("Observed description", Observation("description")),
                    ("Observed caption", Observation("caption")), ("Observed keywords", Observation("keyword", "keywords")),
                    ("Recorded name", Observation("person", "people")), ("Recorded location", Observation("location")),
                    ("Recorded event", Observation("event")), ("Recorded creator", Observation("creator")),
                    ("Recorded copyright", Observation("copyright")));
            if (field is SearchField.All or SearchField.Description or SearchField.Keywords)
            {
                var keywords = field == SearchField.Keywords;
                var observed = keywords ? Observation("keyword", "keywords") : Observation("title", "description", "caption");
                var reviewed = keywords ? "filename_contains(dr.keywords,@literal)" :
                    "(filename_contains(dr.title,@literal) OR filename_contains(dr.description,@literal) OR filename_contains(dr.headline,@literal))";
                var suggested = keywords ? "'keywords'" : "'title','shortDescription','detailedDescription'";
                var currentReview = $"{present} AND dr.revision=i.revision AND dr.binding=i.binding AND dr.rejected=0";
                if (field == SearchField.All)
                    IndexedMatch("Private review text",
                        $"{currentReview} AND dr.id IN(SELECT rowid FROM reviewed_description_text WHERE reviewed_description_text MATCH @text)",
                        ("Reviewed title", "filename_contains(dr.title,@literal)"),
                        ("Reviewed description", "filename_contains(dr.description,@literal)"),
                        ("Reviewed keywords", "filename_contains(dr.keywords,@literal)"),
                        ("Reviewed headline", "filename_contains(dr.headline,@literal)"),
                        ("Reviewed creators", "filename_contains(dr.creators,@literal)"),
                        ("Reviewed rights", "filename_contains(dr.rights,@literal)"),
                        ("Reviewed credit", "filename_contains(dr.credit,@literal)"));
                else
                {
                    Match(keywords ? "Observed keywords" : "Observed title or description", $"{metadataCurrent} AND {observed}");
                    Match(keywords ? "Reviewed keywords" : "Reviewed title or description", $"{currentReview} AND {reviewed}");
                }
                var suggestion = field == SearchField.All
                    ? "d.id IN(SELECT rowid FROM description_text WHERE description_text MATCH @text)"
                    : $"EXISTS(SELECT 1 FROM json_each(d.output) j WHERE j.key IN ({suggested}) AND filename_contains(j.value,@literal))";
                Match(field == SearchField.All ? "Suggested description text" : keywords ? "Suggested keywords" : "Suggested title or description",
                    $"""
                    {present} AND EXISTS(SELECT 1 FROM description_suggestions d
                        WHERE d.id=(SELECT MAX(id) FROM description_suggestions WHERE occurrence_id=i.id)
                        AND d.revision=i.revision AND d.suspicious=0 AND {suggestion})
                    """);
            }
        }
        var evidence = matches.Count == 0 ? "''" : string.Join(" || ", matches);
        if (matches.Count > 0) conditions.Add($"({evidence})<>''");
        if (query.Ocr.Trim().Length > 0)
            Predicate($"{present} AND {ocr.Replace("@text", "@ocr", StringComparison.Ordinal)}", "ocr", Phrase(query.Ocr));
        var personIndex = 0;
        foreach (var person in (query.People ?? []).Distinct())
        {
            var key = "person" + personIndex++;
            Predicate($"EXISTS(SELECT 1 FROM identity_current ic JOIN identity_reviews ir ON ir.id=ic.review WHERE ic.occurrence=i.id AND ir.person=@{key} AND ({ConfirmedIdentitySql}))", key, Id(person));
        }
        if (query.Place is { } place) Predicate($"EXISTS(SELECT 1 FROM saved_place_associations a JOIN saved_places p ON p.id=a.place_id WHERE a.occurrence_id=i.id AND a.place_id=@place AND p.archived=0 AND ({AssociationStateSql})=1 AND NOT ({AssociationReview}))", "place", Id(place));
        if (query.AffectedWorkflow is { } workflow)
            Predicate($"(i.id,i.revision) IN (SELECT occurrence_id,revision FROM ({WorkflowResults}) WHERE affected=1)",
                "workflow", workflow);
        if (query.Location is { } location)
        {
            conditions.Add(LocationPredicate(location));
            if (location == LocationScope.Suggested) args.Add(("pack", query.Pack));
        }
        if (query.Event is { } eventId) Predicate($"EXISTS(SELECT 1 FROM event_members em JOIN archive_events ae ON ae.id=em.event_id WHERE em.occurrence=i.id AND em.event_id=@event AND ae.archived=0 AND ae.confirmed=1 AND em.decision=1 AND em.revision=i.revision AND em.binding=i.binding AND ({present}))", "event", Id(eventId));
        if (query.Album is { } album) Predicate($"EXISTS(SELECT 1 FROM album_members am WHERE am.occurrence=i.id AND am.album_id=@album AND am.revision=i.revision AND am.binding=i.binding AND ({present}))", "album", Id(album));
        if (query.Bounds is { } bounds)
        {
            conditions.Add($"({GeographicCurrentSql}) AND g.searchable=1 AND i.row_id IN (SELECT id FROM geographic_spatial WHERE max_lat>=@south AND min_lat<=@north AND (" +
                (bounds.West <= bounds.East ? "max_lon>=@west AND min_lon<=@east" : "max_lon>=@west OR min_lon<=@east") + ")) AND g.latitude BETWEEN @south AND @north AND (" +
                (bounds.West <= bounds.East ? "g.longitude BETWEEN @west AND @east" : "g.longitude>=@west OR g.longitude<=@east") + ")");
            args.AddRange([("south", bounds.South), ("north", bounds.North), ("west", bounds.West), ("east", bounds.East)]);
        }
        var order = query.Sort switch { PhotoSort.Name => "i.file_name COLLATE NOCASE,i.row_id", PhotoSort.CaptureDateDescending => "CASE WHEN " + metadataCurrent + " THEN m.capture_date END DESC,i.row_id", _ => "i.row_id" };
        var semanticJoins = ""; float[]? vector = null;
        if (semantic is not null)
        {
            if (query.Offset + query.Size > 100) throw new ArgumentException("Semantic ranking returns the best 100 matching photographs.");
            vector = SemanticVectors.Normalise(semantic.Vector, semantic.Space.Dimensions);
            semanticJoins = "JOIN semantic_current sc ON sc.occurrence_id=i.id JOIN semantic_runs sr ON sr.id=sc.run_id JOIN semantic_inputs si ON si.space=sr.space AND si.input_identity=sr.input_identity";
            Predicate($"sc.space=@space AND sr.revision=i.revision AND ({present})", "space", semantic.Space.Key);
            if (semantic.Exclude is { } exclude) Predicate("i.id<>@exclude", "exclude", Id(exclude));
        }
        args.Add(("limit", query.Size + 1)); args.Add(("offset", query.Offset));
        var reasons = query.AffectedWorkflow is null ? "" : $"""
            ,(SELECT group_concat(DISTINCT COALESCE(a.reason,'ProcessingFailure')) FROM ({ProcessingAttempts}) a
              JOIN processing_scope ps ON ps.job_id=a.job_id
              WHERE ps.workflow=@workflow AND a.occurrence_id=i.id AND a.revision=i.revision AND a.issue=1)
            """;
        using var c = Open(); using var q = Command(c, $"""
            SELECT i.row_id,i.id,i.source_id,s.name,i.file_name,i.relative_path,i.revision,({AvailabilitySql}),
            CASE WHEN {metadataCurrent} THEN m.capture_date END,({MetadataStatusSql}),
            {(semantic is null ? "count(*) OVER()" : "si.vector")}, {evidence}{reasons}
            FROM occurrences i JOIN sources s ON s.id=i.source_id LEFT JOIN metadata_current m ON m.occurrence_id=i.id
            LEFT JOIN geographic_current g ON g.occurrence_id=i.id LEFT JOIN binary_current p ON p.occurrence_id=i.id
            LEFT JOIN binary_attempts b ON b.id=p.attempt_id LEFT JOIN description_reviews dr ON dr.id=(SELECT MAX(id) FROM description_reviews WHERE occurrence=i.id) {semanticJoins}
            WHERE {string.Join(" AND ", conditions)} ORDER BY {(semantic is null ? order + " LIMIT @limit OFFSET @offset" : "i.row_id")}
            """, args.ToArray());
        using var registration = cancellation.Register(q.Cancel);
        using var reader = q.ExecuteReader(); var hits = new List<PhotoHit>(); var top = new PriorityQueue<PhotoHit, (double, long)>();
        long total = 0;
        while (reader.Read())
        {
            cancellation.ThrowIfCancellationRequested();
            var hit = new PhotoHit(reader.GetInt64(0), Guid.Parse(reader.GetString(1)), Guid.Parse(reader.GetString(2)), reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetInt64(6), (FileAvailability)reader.GetInt32(7), Text(reader, 8), (MetadataStatus)reader.GetInt32(9));
            if (query.AffectedWorkflow.HasValue && Text(reader, 12) is { } issues)
                hit = hit with { ProcessingIssue = string.Join("\n", issues.Split(',').Select(ProcessingFeedback.Explain)) };
            var reason = reader.GetString(11).TrimEnd(' ', '·');
            if (query.Ocr.Trim().Length > 0) reason += (reason.Length > 0 ? " · " : "") + "Text in photograph";
            if (personIndex > 0) reason += (reason.Length > 0 ? " · " : "") + "Confirmed people filter";
            if (query.Path.Trim().Length > 0) reason += (reason.Length > 0 ? " · " : "") + "Path filter";
            if (query.Camera.Trim().Length > 0) reason += (reason.Length > 0 ? " · " : "") + "Camera filter";
            if (reason.Length > 0) hit = hit with { Match = reason };
            if (semantic is null)
            {
                total = reader.GetInt64(10);
                hits.Add(hit);
            }
            else
            {
                var score = SemanticVectors.Cosine(vector!, SemanticVectors.Decode((byte[])reader[10], semantic.Space.Dimensions));
                total++;
                var ranking = score >= 0.3 ? "Stronger visual similarity" : "Weak visual similarity";
                top.Enqueue(hit with { Score = score, Match = reason.Length == 0 ? ranking : ranking + " · " + reason }, (score, -hit.Row)); if (top.Count > Math.Min(100, query.Size + query.Offset + 1)) top.Dequeue();
            }
        }
        if (semantic is not null) hits = top.UnorderedItems.Select(x => x.Element).OrderByDescending(h => h.Score).ThenBy(h => h.Row).Skip(query.Offset).ToList();
        var more = hits.Count > query.Size; return new(hits.Take(query.Size).ToArray(), more, total);
    }
}
