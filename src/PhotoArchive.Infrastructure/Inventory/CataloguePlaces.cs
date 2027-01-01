using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.Places;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue : ISavedPlaceCatalogue
{
    private const string PlaceObservation = "saved_place_snapshot((" + EnrichmentObservation + ")||':'||COALESCE(g.state,-1)||':'||COALESCE(g.searchable,-1)||':'||" +
        "COALESCE((SELECT json_group_array(json(ev.value)) FROM metadata_runs mr,json_each(mr.record_json,'$.Assertions') ev " +
        "WHERE mr.id=m.run_id AND json_extract(ev.value,'$.Field')='date' AND json_extract(ev.value,'$.Qualifier')='capture'),'[]'))";
    private const string PlaceTables = """
        CREATE TABLE saved_places(row_id INTEGER PRIMARY KEY,id TEXT NOT NULL UNIQUE,name TEXT NOT NULL,category TEXT,
            parent TEXT REFERENCES saved_places(id),archived INTEGER NOT NULL,definition_revision INTEGER NOT NULL,record_json TEXT NOT NULL);
        CREATE INDEX places_name ON saved_places(name COLLATE NOCASE);
        CREATE INDEX places_category ON saved_places(category COLLATE NOCASE,archived);
        CREATE INDEX places_parent ON saved_places(parent);
        CREATE TABLE saved_place_aliases(place_id TEXT NOT NULL REFERENCES saved_places(id),alias TEXT NOT NULL,PRIMARY KEY(place_id,alias));
        CREATE INDEX places_alias ON saved_place_aliases(alias COLLATE NOCASE,place_id);
        CREATE TABLE saved_place_generation(id INTEGER PRIMARY KEY CHECK(id=1),generation INTEGER NOT NULL);
        INSERT INTO saved_place_generation VALUES(1,0);
        CREATE VIRTUAL TABLE saved_place_spatial USING rtree(id,min_lat,max_lat,min_lon,max_lon);
        CREATE TABLE saved_place_associations(row_id INTEGER PRIMARY KEY,place_id TEXT NOT NULL REFERENCES saved_places(id),
            occurrence_id TEXT NOT NULL REFERENCES occurrences(id),decision INTEGER NOT NULL DEFAULT 0 CHECK(decision BETWEEN 0 AND 2),
            decision_definition INTEGER,decision_metadata INTEGER,decision_occurrence INTEGER,evidence TEXT,input_snapshot TEXT,state INTEGER NOT NULL DEFAULT 3,
            UNIQUE(place_id,occurrence_id));
        CREATE INDEX place_association_occurrence ON saved_place_associations(occurrence_id);
        CREATE INDEX place_association_status ON saved_place_associations(place_id,state,row_id);
        CREATE TABLE saved_place_processed(occurrence_id TEXT NOT NULL REFERENCES occurrences(id),selection TEXT NOT NULL,
            input_key TEXT NOT NULL,PRIMARY KEY(occurrence_id,selection));
        CREATE TABLE saved_place_jobs(job_id INTEGER PRIMARY KEY REFERENCES jobs(id),place_id TEXT REFERENCES saved_places(id),
            cursor INTEGER NOT NULL DEFAULT 0,upper_row INTEGER NOT NULL,force INTEGER NOT NULL);
        """;
    private static SavedPlace? Place(SqliteConnection c, SqliteTransaction? t, Guid id)
    {
        using var q = Command(c, "SELECT record_json FROM saved_places WHERE id=@id", ("id", Id(id))); q.Transaction = t;
        return q.ExecuteScalar() is string json ? JsonSerializer.Deserialize<SavedPlace>(json) : null;
    }
    public SavedPlace? ReadPlace(Guid id) { using var c = Open(); return Place(c, null, id); }
    public SavedPlace SavePlace(SavedPlace place) => Write(t =>
    {
        PlaceMatcher.Validate(place.Definition);
        static string? Clean(string? value, int max)
        { value = value?.Trim(); if (value?.Length > max) throw new ArgumentException("Place text exceeds its supported length."); return string.IsNullOrEmpty(value) ? null : value; }
        var name = Clean(place.Name, 256) ?? throw new ArgumentException("Enter a place name.");
        var aliases = place.Aliases.Select(a => Clean(a, 256)).Where(a => a is not null).Cast<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (aliases.Length > 32) throw new ArgumentException("Use at most 32 aliases.");
        var prior = Place(t.Connection!, t, place.Id);
        if (prior is null && place.EditVersion != 0 || prior is not null && prior.EditVersion != place.EditVersion)
            throw new InventoryPolicyException("The place changed. Reload before editing.");
        var seen = new HashSet<Guid> { place.Id }; var parent = place.Parent;
        while (parent.HasValue)
        {
            if (!seen.Add(parent.Value)) throw new ArgumentException("A place cannot be its own ancestor.");
            var ancestor = Place(t.Connection!, t, parent.Value) ?? throw new ArgumentException("Choose an existing parent place.");
            parent = ancestor.Parent;
        }
        var changed = prior is null || prior.Definition != place.Definition;
        place = place with { Id = place.Id == Guid.Empty ? Guid.NewGuid() : place.Id, Name = name,
            Description = Clean(place.Description, 4096), Category = Clean(place.Category, 256), Aliases = aliases,
            DefinitionRevision = (prior?.DefinitionRevision ?? 0) + (changed ? 1 : 0), EditVersion = (prior?.EditVersion ?? 0) + 1,
            CreatedAt = prior?.CreatedAt ?? time.GetUtcNow(), ModifiedAt = time.GetUtcNow() };
        using var save = Command(t, """
            INSERT INTO saved_places(id,name,category,parent,archived,definition_revision,record_json)
            VALUES(@id,@name,@category,@parent,@archived,@revision,@json)
            ON CONFLICT(id) DO UPDATE SET name=excluded.name,category=excluded.category,parent=excluded.parent,
                archived=excluded.archived,definition_revision=excluded.definition_revision,record_json=excluded.record_json RETURNING row_id;
            """, ("id", Id(place.Id)), ("name", place.Name), ("category", place.Category), ("parent", place.Parent.HasValue ? Id(place.Parent.Value) : null),
            ("archived", place.Archived), ("revision", place.DefinitionRevision), ("json", JsonSerializer.Serialize(place)));
        var row = (long)save.ExecuteScalar()!;
        using (var clear = Command(t, "DELETE FROM saved_place_aliases WHERE place_id=@id;DELETE FROM saved_place_spatial WHERE id IN(@first,@second)", ("id", Id(place.Id)), ("first", row * 2), ("second", row * 2 + 1))) clear.ExecuteNonQuery();
        foreach (var alias in aliases) { using var add = Command(t, "INSERT INTO saved_place_aliases VALUES(@id,@alias)", ("id", Id(place.Id)), ("alias", alias)); add.ExecuteNonQuery(); }
        if (!place.Archived)
        {
            var box = GeographicMath.RadiusBox(place.Definition.Latitude, place.Definition.Longitude, place.Definition.RadiusMetres);
            var segments = box.West <= box.East ? new[] { (box.West, box.East) } : [(box.West, 180d), (-180d, box.East)];
            for (var i = 0; i < segments.Length; i++)
            {
                using var add = Command(t, "INSERT INTO saved_place_spatial VALUES(@id,@south,@north,@west,@east)",
                    ("id", row * 2 + i), ("south", box.South), ("north", box.North), ("west", segments[i].Item1), ("east", segments[i].Item2)); add.ExecuteNonQuery();
            }
        }
        if (changed || prior?.Archived != place.Archived)
        { using var bump = Command(t, "UPDATE saved_place_generation SET generation=generation+1"); bump.ExecuteNonQuery(); }
        return place;
    });
    public IReadOnlyList<SavedPlace> Places(string text = "", bool archived = false, string category = "")
    {
        if (text.Length > 512 || category.Length > 256) throw new ArgumentException("Search text is too long.");
        using var c = Open(); using var q = Command(c, """
            SELECT p.record_json FROM saved_places p WHERE (p.archived=0 OR @archived=1)
                AND (@category='' OR filename_contains(p.category,@category))
                AND (@text='' OR filename_contains(p.name,@text) OR EXISTS(SELECT 1 FROM saved_place_aliases a WHERE a.place_id=p.id AND filename_contains(a.alias,@text)))
            ORDER BY p.name COLLATE NOCASE,p.id LIMIT 1000
            """, ("text", text.Trim()), ("archived", archived), ("category", category.Trim()));
        var result = new List<SavedPlace>(); using var r = q.ExecuteReader(); while (r.Read()) result.Add(JsonSerializer.Deserialize<SavedPlace>(r.GetString(0))!); return result;
    }
    private const string AssociationJoins = """
        FROM saved_place_associations a JOIN saved_places p ON p.id=a.place_id JOIN occurrences i ON i.id=a.occurrence_id
        JOIN sources s ON s.id=i.source_id LEFT JOIN metadata_current m ON m.occurrence_id=i.id
        LEFT JOIN geographic_current g ON g.occurrence_id=i.id
        """;
    private const string AssociationReview = """
        (a.decision<>0 AND (a.decision_definition<>p.definition_revision OR a.decision_metadata IS NOT m.run_id
            OR a.decision_occurrence<>i.revision OR i.binding<>s.binding OR i.last_job<s.authoritative_job))
        """;
    private const string AssociationStateSql = """
        CASE WHEN a.evidence IS NOT NULL AND (a.input_snapshot IS NOT (
        """ + PlaceObservation + """
            ) OR json_extract(a.evidence,'$.DefinitionRevision')<>p.definition_revision
            OR json_extract(a.evidence,'$.MetadataRun') IS NOT m.run_id OR json_extract(a.evidence,'$.OccurrenceRevision')<>i.revision
            OR json_extract(a.evidence,'$.Implementation')<>1 OR m.status=4 OR i.binding<>s.binding OR i.last_job<s.authoritative_job
            OR (json_extract(a.evidence,'$.Spatial')<>3 AND COALESCE((
        """ + GeographicCurrentSql + """
            ) AND g.searchable=1,0)=0)) THEN 4
        WHEN
        """ + AssociationReview + " THEN 4 WHEN a.decision=1 THEN 1 WHEN a.decision=2 THEN 2 ELSE a.state END";
    public PlacePage SearchPlaces(PlaceSearch query)
    {
        ValidateGeographicFolder(query.Folder);
        if (query.Size is < 1 or > 200 || query.After < 0 || query.Text.Length > 512 || query.Category.Length > 256 || query.State.HasValue && !Enum.IsDefined(query.State.Value))
            throw new ArgumentException("Invalid saved-place search.");
        using var c = Open(); using var q = Command(c, $"""
            WITH RECURSIVE descendants(id) AS (SELECT id FROM saved_places WHERE id=@place UNION ALL
                SELECT p.id FROM saved_places p JOIN descendants d ON p.parent=d.id WHERE @children=1)
            SELECT a.row_id,i.id,i.source_id,i.file_name,i.relative_path,s.name,p.record_json,a.decision,a.evidence,
                ({AssociationStateSql}),({AssociationReview}) {AssociationJoins}
            WHERE (@place IS NULL OR p.id IN descendants) AND (p.archived=0 OR @archived=1)
            AND (@text='' OR filename_contains(p.name,@text) OR EXISTS(SELECT 1 FROM saved_place_aliases x WHERE x.place_id=p.id AND filename_contains(x.alias,@text)))
            AND (@category='' OR filename_contains(p.category,@category)) AND (@state IS NULL OR ({AssociationStateSql})=@state)
            AND ({GeographicScopeSql}) AND a.row_id>@after ORDER BY a.row_id LIMIT @limit
            """, ("place", query.Place.HasValue ? Id(query.Place.Value) : null), ("children", query.IncludeChildren), ("archived", query.Archived),
            ("text", query.Text.Trim()), ("category", query.Category.Trim()), ("state", query.State.HasValue ? (int)query.State.Value : null),
            ("source", query.Source.HasValue ? Id(query.Source.Value) : null), ("folder", query.Folder), ("recursive", query.Recursive), ("after", query.After), ("limit", query.Size + 1));
        var result = new List<PlaceAssociation>(); using var r = q.ExecuteReader();
        while (r.Read()) result.Add(new(r.GetInt64(0), Guid.Parse(r.GetString(1)), Guid.Parse(r.GetString(2)), r.GetString(3), r.GetString(4), r.GetString(5),
            JsonSerializer.Deserialize<SavedPlace>(r.GetString(6))!, (PlaceDecision)r.GetInt32(7), r.IsDBNull(8) ? null : JsonSerializer.Deserialize<PlaceEvidence>(r.GetString(8)),
            (PlaceAssociationState)r.GetInt32(9), r.GetBoolean(10) || r.GetInt32(9) == 4));
        var more = result.Count > query.Size; if (more) result.RemoveAt(result.Count - 1); return new(result, more ? result[^1].Row : null);
    }
    public PlaceCounts PlaceCounts(Guid place)
    {
        using var c = Open(); using var q = Command(c, $"SELECT ({AssociationStateSql}),COUNT(*) {AssociationJoins} WHERE p.id=@place GROUP BY 1", ("place", Id(place)));
        var counts = new long[5]; using var r = q.ExecuteReader(); while (r.Read()) counts[r.GetInt32(0)] = r.GetInt64(1); return new(counts[0], counts[1], counts[2], counts[3], counts[4]);
    }
    public void DecidePlaces(Guid place, IReadOnlyList<Guid> occurrences, PlaceDecision decision) => Write(t =>
    {
        if (decision is not (PlaceDecision.Confirmed or PlaceDecision.Rejected) || occurrences.Count is < 1 or > 200 || occurrences.Distinct().Count() != occurrences.Count)
            throw new ArgumentException("Select 1–200 distinct photographs and an explicit decision.");
        var definition = Place(t.Connection!, t, place) ?? throw new ArgumentException("The saved place is unavailable.");
        if (definition.Archived) throw new InventoryPolicyException("Restore the place before changing associations.");
        foreach (var occurrence in occurrences)
        {
            using var verify = Command(t, "SELECT 1 FROM occurrences WHERE id=@id", ("id", Id(occurrence)));
            if (verify.ExecuteScalar() is null) throw new ArgumentException("A selected photograph is unavailable.");
            using var save = Command(t, """
                INSERT INTO saved_place_associations(place_id,occurrence_id,decision,decision_definition,decision_metadata,decision_occurrence)
                    VALUES(@place,@id,@decision,@definition,(SELECT run_id FROM metadata_current WHERE occurrence_id=@id),
                        (SELECT revision FROM occurrences WHERE id=@id))
                ON CONFLICT(place_id,occurrence_id) DO UPDATE SET decision=excluded.decision,decision_definition=excluded.decision_definition,
                    decision_metadata=excluded.decision_metadata,decision_occurrence=excluded.decision_occurrence
                """, ("place", Id(place)), ("id", Id(occurrence)), ("decision", (int)decision), ("definition", definition.DefinitionRevision)); save.ExecuteNonQuery();
        }
        return true;
    });
    public long EnqueueSavedPlaces(Guid source, string folder, bool recursive, bool force, Guid? place = null)
        => Write(t => AddPlaceJob(t, source, folder, recursive, force, place));
    private long AddPlaceJob(SqliteTransaction t, Guid source, string folder, bool recursive, bool force, Guid? place, long? existing = null)
    {
        ValidateGeographicFolder(folder); var registered = ReadSource(t.Connection!, t, source); ArchivePaths.Resolve(registered.BoundPath, folder);
        if (place.HasValue && Place(t.Connection!, t, place.Value) is not { Archived: false }) throw new InventoryPolicyException("Choose an active saved place.");
        var job = existing;
        if (!job.HasValue)
        {
            using var active = Command(t, "SELECT 1 FROM jobs WHERE source_id=@source AND state<4", ("source", Id(source)));
            if (active.ExecuteScalar() is not null) throw new InventoryPolicyException("Finish or cancel active source jobs first.");
            using var add = Command(t, "INSERT INTO jobs(source_id,binding,state,created_at,kind) VALUES(@source,@binding,0,@now,8) RETURNING id", ("source", Id(source)), ("binding", registered.Binding), ("now", Now())); job = (long)add.ExecuteScalar()!;
            using var scope = Command(t, "INSERT INTO processing_scope(job_id,workflow,folder,recursive) VALUES(@id,@id,@folder,@recursive)", ("id", job.Value), ("folder", folder), ("recursive", recursive)); scope.ExecuteNonQuery();
        }
        using var config = Command(t, "INSERT INTO saved_place_jobs(job_id,place_id,upper_row,force) VALUES(@job,@place,@upper,@force)",
            ("job", job.Value), ("place", place.HasValue ? Id(place.Value) : null), ("force", force),
            ("upper", existing.HasValue ? long.MaxValue : MaximumOccurrence(t))); config.ExecuteNonQuery(); return job.Value;
    }
    private static long MaximumOccurrence(SqliteTransaction t)
    { using var q = Command(t, "SELECT COALESCE(MAX(row_id),0) FROM occurrences"); return (long)q.ExecuteScalar()!; }
    public async Task ProcessSavedPlacesAsync(ScanLease lease, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        // A Process folder stage freezes its upper bound after discovery and metadata dependencies complete.
        if (!WithLease(lease, (t, now) =>
        {
            using var freeze = Command(t, "UPDATE saved_place_jobs SET upper_row=@upper WHERE job_id=@job AND upper_row=9223372036854775807",
                ("upper", MaximumOccurrence(t)), ("job", lease.JobId)); freeze.ExecuteNonQuery();
        })) return;
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            long generation; long row; long revision; long? run; Guid occurrence; Guid? selected; bool force; string observed;
            using (var c = Open())
            {
                using var q = Command(c, $"""
                    SELECT i.row_id,i.id,i.revision,m.run_id,({PlaceObservation}),j.place_id,j.force,
                        (SELECT generation FROM saved_place_generation),j.upper_row
                    FROM saved_place_jobs j JOIN processing_scope ps ON ps.job_id=j.job_id
                    JOIN occurrences i ON i.source_id=@source JOIN sources s ON s.id=i.source_id
                    LEFT JOIN metadata_current m ON m.occurrence_id=i.id LEFT JOIN geographic_current g ON g.occurrence_id=i.id
                    WHERE j.job_id=@job AND i.row_id>j.cursor AND i.row_id<=j.upper_row AND i.binding=@binding
                    AND i.binding=s.binding AND i.last_job>=s.authoritative_job
                    AND (ps.folder='' AND ps.recursive=1 OR i.relative_path=CASE WHEN ps.folder='' THEN i.file_name ELSE ps.folder||'/'||i.file_name END
                        OR ps.recursive=1 AND substr(i.relative_path,1,length(ps.folder)+1)=ps.folder||'/') ORDER BY i.row_id LIMIT 1
                    """, ("source", Id(lease.Source.Id)), ("binding", lease.Source.Binding), ("job", lease.JobId));
                using var r = q.ExecuteReader();
                if (!r.Read()) { Finish(lease, false, null); return; }
                row = r.GetInt64(0); occurrence = Guid.Parse(r.GetString(1)); revision = r.GetInt64(2); run = r.IsDBNull(3) ? null : r.GetInt64(3); observed = r.GetString(4);
                selected = r.IsDBNull(5) ? null : Guid.Parse(r.GetString(5)); force = r.GetBoolean(6); generation = r.GetInt64(7);
            }
            var selection = selected.HasValue ? Id(selected.Value) : "all";
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{PlaceMatcher.Version}|{generation}|{revision}|{run}|{observed}")));
            bool reused;
            using (var c = Open()) using (var q = Command(c, "SELECT 1 FROM saved_place_processed WHERE occurrence_id=@id AND selection=@selection AND input_key=@key", ("id", Id(occurrence)), ("selection", selection), ("key", key))) reused = !force && q.ExecuteScalar() is not null;
            var results = new List<(SavedPlace Place, PlaceEvidence Evidence)>();
            if (!reused)
            {
                var geography = ReadGeography(occurrence); var metadata = ReadMetadata(occurrence);
                var candidates = new Dictionary<Guid, SavedPlace>();
                using var c = Open();
                using (var q = Command(c, "SELECT p.record_json FROM saved_place_associations a JOIN saved_places p ON p.id=a.place_id WHERE a.occurrence_id=@id AND p.archived=0 AND (@place IS NULL OR p.id=@place)", ("id", Id(occurrence)), ("place", selected.HasValue ? Id(selected.Value) : null)))
                using (var r = q.ExecuteReader()) while (r.Read()) { var p = JsonSerializer.Deserialize<SavedPlace>(r.GetString(0))!; candidates[p.Id] = p; }
                if (selected.HasValue) { var p = ReadPlace(selected.Value); if (p is { Archived: false }) candidates[p.Id] = p; }
                else if (geography is { Current: true, Projection.Searchable: true } g)
                {
                    var box = GeographicMath.RadiusBox(g.Projection.Latitude!.Value, g.Projection.Longitude!.Value, g.Projection.AccuracyMetres ?? PlaceMatcher.DefaultAccuracyMetres);
                    var segments = box.West <= box.East ? new[] { (box.West, box.East) } : [(box.West, 180d), (-180d, box.East)];
                    foreach (var segment in segments)
                    {
                        using var q = Command(c, """
                            SELECT p.record_json FROM saved_place_spatial x JOIN saved_places p ON p.row_id=CAST(x.id/2 AS INTEGER)
                            WHERE x.min_lat<=@north AND x.max_lat>=@south AND x.min_lon<=@east AND x.max_lon>=@west AND p.archived=0
                            """, ("north", box.North), ("south", box.South), ("west", segment.Item1), ("east", segment.Item2));
                        using var r = q.ExecuteReader(); while (r.Read()) { var p = JsonSerializer.Deserialize<SavedPlace>(r.GetString(0))!; candidates[p.Id] = p; }
                    }
                }
                foreach (var p in candidates.Values)
                {
                    cancellation.ThrowIfCancellationRequested(); var result = PlaceMatcher.Match(p, geography, metadata, revision, run, time.GetUtcNow());
                    results.Add((p, result));
                }
            }
            cancellation.ThrowIfCancellationRequested();
            if (!WithLease(lease, (t, now) =>
            {
                using var check = Command(t, $"""
                    SELECT 1 FROM occurrences i JOIN sources s ON s.id=i.source_id LEFT JOIN metadata_current m ON m.occurrence_id=i.id
                    LEFT JOIN geographic_current g ON g.occurrence_id=i.id WHERE i.id=@id AND i.revision=@revision AND m.run_id IS @run
                    AND ({PlaceObservation})=@observed AND i.binding=@binding AND i.binding=s.binding AND i.last_job>=s.authoritative_job
                    AND (SELECT generation FROM saved_place_generation)=@generation
                    """, ("id", Id(occurrence)), ("revision", revision), ("run", run), ("observed", observed), ("binding", lease.Source.Binding), ("generation", generation));
                if (check.ExecuteScalar() is null) throw new ArchiveReadException("SavedPlaceInputChanged", true);
                foreach (var (p, evidence) in results)
                {
                    var state = evidence.Spatial == PlaceSpatialState.Inside && evidence.Temporal is PlaceTemporalState.Within or PlaceTemporalState.Unrestricted
                        ? PlaceAssociationState.Suggested : evidence.Spatial == PlaceSpatialState.Outside || evidence.Temporal == PlaceTemporalState.Outside
                            ? PlaceAssociationState.Stale : PlaceAssociationState.Uncertain;
                    using var save = Command(t, """
                        INSERT INTO saved_place_associations(place_id,occurrence_id,evidence,input_snapshot,state)
                        SELECT @place,@id,@json,@snapshot,@state WHERE @state IN(0,3)
                            OR EXISTS(SELECT 1 FROM saved_place_associations WHERE place_id=@place AND occurrence_id=@id)
                        ON CONFLICT(place_id,occurrence_id) DO UPDATE SET evidence=excluded.evidence,input_snapshot=excluded.input_snapshot,state=excluded.state
                        """, ("place", Id(p.Id)), ("id", Id(occurrence)), ("json", JsonSerializer.Serialize(evidence)), ("snapshot", observed), ("state", (int)state)); save.ExecuteNonQuery();
                }
                using var progress = Command(t, """
                    INSERT INTO saved_place_processed VALUES(@id,@selection,@key) ON CONFLICT(occurrence_id,selection) DO UPDATE SET input_key=excluded.input_key;
                    UPDATE saved_place_jobs SET cursor=@row WHERE job_id=@job;
                    UPDATE jobs SET candidates=candidates+@processed,skipped=skipped+@reused WHERE id=@job;
                    """, ("id", Id(occurrence)), ("selection", selection), ("key", key), ("row", row), ("job", lease.JobId), ("processed", reused ? 0 : 1), ("reused", reused ? 1 : 0)); progress.ExecuteNonQuery();
            })) return;
            await Task.Yield();
        }
    }
}
