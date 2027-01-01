using Microsoft.Data.Sqlite;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue
{
    private const int SchemaVersion = 31;

    private static void Migrate(SqliteConnection connection, Action<long, int> backup)
    {
        using var transaction = connection.BeginTransaction(deferred: false);
        using var version = Command(transaction, "PRAGMA user_version");
        var current = (long)version.ExecuteScalar()!;
        if (current > SchemaVersion)
        {
            throw new InvalidDataException("The catalogue was created by a newer version of PhotoArchive.");
        }
        if (current > 0 && current < SchemaVersion) backup(current, SchemaVersion);

        if (current == 0)
        {
            using var initial = Command(transaction, InitialSchema);
            initial.ExecuteNonQuery();
        }

        if (current < 2)
        {
            using var indexes = Command(transaction, """
                CREATE INDEX occurrence_source ON occurrences(source_id, binding, row_id);
                CREATE INDEX occurrence_extension ON occurrences(extension, row_id);
                CREATE INDEX jobs_recent ON jobs(source_id, id DESC);
                PRAGMA user_version=2;
                """);
            indexes.ExecuteNonQuery();
        }

        if (current < 3)
        {
            using var metadata = Command(transaction, MetadataSchema);
            metadata.ExecuteNonQuery();
        }

        if (current < 4)
        {
            using var binary = Command(transaction, BinarySchema);
            binary.ExecuteNonQuery();
        }

        if (current < 5)
        {
            using var visual = Command(transaction, VisualSchema);
            visual.ExecuteNonQuery();
        }

        if (current < 6)
        {
            using var descriptions = Command(transaction, """
                DROP INDEX active_source_kind;
                ALTER TABLE jobs RENAME COLUMN kind TO previous_kind;
                ALTER TABLE jobs ADD COLUMN kind INTEGER NOT NULL DEFAULT 0 CHECK(kind IN (0,1,2,3,4));
                UPDATE jobs SET kind=previous_kind;
                ALTER TABLE jobs DROP COLUMN previous_kind;
                CREATE UNIQUE INDEX active_source_kind ON jobs(source_id,kind) WHERE state<4;
                CREATE TABLE description_jobs(
                    job_id INTEGER PRIMARY KEY REFERENCES jobs(id), configuration TEXT NOT NULL,
                    cursor INTEGER NOT NULL DEFAULT 0, upper_row INTEGER NOT NULL);
                CREATE TABLE description_suggestions(
                    id INTEGER PRIMARY KEY, job_id INTEGER NOT NULL REFERENCES jobs(id),
                    occurrence_id TEXT NOT NULL REFERENCES occurrences(id), revision INTEGER NOT NULL,
                    input_key TEXT NOT NULL, provenance TEXT NOT NULL, status TEXT NOT NULL,
                    output TEXT, suspicious INTEGER NOT NULL, created_at INTEGER NOT NULL);
                CREATE INDEX description_reuse ON description_suggestions(input_key);
                CREATE INDEX description_occurrence ON description_suggestions(occurrence_id,id DESC);
                PRAGMA user_version=6;
                """);
            descriptions.ExecuteNonQuery();
        }
        if (current < 7)
        {
            using var workflow = Command(transaction, """
                CREATE TABLE processing_scope(job_id INTEGER PRIMARY KEY REFERENCES jobs(id),
                    workflow INTEGER NOT NULL, folder TEXT NOT NULL, recursive INTEGER NOT NULL);
                CREATE INDEX processing_workflow ON processing_scope(workflow,job_id);
                PRAGMA user_version=7;
                """);
            workflow.ExecuteNonQuery();
        }
        if (current < 8)
        {
            using var semantics = Command(transaction, """
                DROP INDEX active_source_kind;
                ALTER TABLE jobs RENAME COLUMN kind TO previous_kind;
                ALTER TABLE jobs ADD COLUMN kind INTEGER NOT NULL DEFAULT 0 CHECK(kind IN (0,1,2,3,4,5));
                UPDATE jobs SET kind=previous_kind;
                ALTER TABLE jobs DROP COLUMN previous_kind;
                CREATE UNIQUE INDEX active_source_kind ON jobs(source_id,kind) WHERE state<4;
                CREATE TABLE semantic_inputs(
                    space TEXT NOT NULL,input_identity TEXT NOT NULL,dimensions INTEGER NOT NULL,
                    vector BLOB NOT NULL,PRIMARY KEY(space,input_identity));
                CREATE TABLE semantic_runs(
                    id INTEGER PRIMARY KEY,job_id INTEGER NOT NULL REFERENCES jobs(id),
                    occurrence_id TEXT NOT NULL REFERENCES occurrences(id),revision INTEGER NOT NULL,
                    space TEXT NOT NULL,input_identity TEXT NOT NULL,created_at INTEGER NOT NULL,
                    FOREIGN KEY(space,input_identity) REFERENCES semantic_inputs(space,input_identity));
                CREATE TABLE semantic_current(
                    occurrence_id TEXT NOT NULL REFERENCES occurrences(id),space TEXT NOT NULL,
                    run_id INTEGER NOT NULL REFERENCES semantic_runs(id),PRIMARY KEY(occurrence_id,space));
                CREATE TABLE semantic_jobs(job_id INTEGER PRIMARY KEY REFERENCES jobs(id),
                    configuration TEXT NOT NULL,space TEXT NOT NULL,cursor INTEGER NOT NULL DEFAULT 0);
                CREATE TABLE semantic_failures(id INTEGER PRIMARY KEY,job_id INTEGER NOT NULL REFERENCES jobs(id),
                    occurrence_id TEXT NOT NULL REFERENCES occurrences(id),revision INTEGER NOT NULL,issue TEXT NOT NULL);
                PRAGMA user_version=8;
                """);
            semantics.ExecuteNonQuery();
        }
        if (current < 9)
        {
            using var ocr = Command(transaction, """
                DROP INDEX active_source_kind;
                ALTER TABLE jobs RENAME COLUMN kind TO previous_kind;
                ALTER TABLE jobs ADD COLUMN kind INTEGER NOT NULL DEFAULT 0 CHECK(kind IN (0,1,2,3,4,5,6));
                UPDATE jobs SET kind=previous_kind;
                ALTER TABLE jobs DROP COLUMN previous_kind;
                CREATE UNIQUE INDEX active_source_kind ON jobs(source_id,kind) WHERE state<4;
                CREATE TABLE ocr_jobs(job_id INTEGER PRIMARY KEY REFERENCES jobs(id),
                    configuration TEXT NOT NULL,profile TEXT NOT NULL,cursor INTEGER NOT NULL DEFAULT 0);
                CREATE TABLE ocr_runs(id INTEGER PRIMARY KEY,job_id INTEGER NOT NULL REFERENCES jobs(id),
                    occurrence_id TEXT NOT NULL REFERENCES occurrences(id),revision INTEGER NOT NULL,
                    profile TEXT NOT NULL,input_identity TEXT NOT NULL,result TEXT NOT NULL,status INTEGER NOT NULL);
                CREATE INDEX ocr_reuse ON ocr_runs(profile,input_identity,status);
                CREATE TABLE ocr_current(occurrence_id TEXT PRIMARY KEY REFERENCES occurrences(id),
                    run_id INTEGER NOT NULL REFERENCES ocr_runs(id));
                CREATE VIRTUAL TABLE ocr_text USING fts5(text,tokenize='unicode61');
                PRAGMA user_version=9;
                """);
            ocr.ExecuteNonQuery();
        }
        if (current < 10)
        {
            using var geography = Command(transaction, """
                CREATE TABLE geographic_current(
                    occurrence_id TEXT PRIMARY KEY REFERENCES occurrences(id),
                    occurrence_row INTEGER NOT NULL UNIQUE REFERENCES occurrences(row_id),
                    metadata_run INTEGER NOT NULL REFERENCES metadata_runs(id),revision INTEGER NOT NULL,
                    projection_version INTEGER NOT NULL,state INTEGER NOT NULL,searchable INTEGER NOT NULL,
                    latitude REAL,longitude REAL,record_json TEXT NOT NULL);
                CREATE INDEX geographic_state ON geographic_current(state,searchable);
                CREATE VIRTUAL TABLE geographic_spatial USING rtree(id,min_lat,max_lat,min_lon,max_lon);
                CREATE TRIGGER geographic_insert AFTER INSERT ON geographic_current BEGIN
                    INSERT INTO geographic_spatial SELECT new.occurrence_row,new.latitude,new.latitude,new.longitude,new.longitude WHERE new.searchable=1;
                END;
                CREATE TRIGGER geographic_update AFTER UPDATE ON geographic_current BEGIN
                    DELETE FROM geographic_spatial WHERE id=old.occurrence_row;
                    INSERT INTO geographic_spatial SELECT new.occurrence_row,new.latitude,new.latitude,new.longitude,new.longitude WHERE new.searchable=1;
                END;
                CREATE TRIGGER geographic_delete AFTER DELETE ON geographic_current BEGIN
                    DELETE FROM geographic_spatial WHERE id=old.occurrence_row;
                END;
                CREATE TRIGGER geographic_revision AFTER UPDATE OF revision ON occurrences WHEN new.revision<>old.revision BEGIN
                    UPDATE geographic_current SET state=5,searchable=0 WHERE occurrence_id=new.id;
                END;
                CREATE TRIGGER geographic_metadata AFTER UPDATE ON metadata_current
                    WHEN new.status=4 OR new.run_id IS NOT old.run_id OR new.revision<>old.revision BEGIN
                    UPDATE geographic_current SET state=5,searchable=0 WHERE occurrence_id=new.occurrence_id;
                END;
                PRAGMA user_version=10;
                """);
            geography.ExecuteNonQuery();
        }
        if (current < 11)
        {
            using var enrichment = Command(transaction, """
                DROP INDEX active_source_kind;
                ALTER TABLE jobs RENAME COLUMN kind TO previous_kind;
                ALTER TABLE jobs ADD COLUMN kind INTEGER NOT NULL DEFAULT 0 CHECK(kind BETWEEN 0 AND 7);
                UPDATE jobs SET kind=previous_kind;
                ALTER TABLE jobs DROP COLUMN previous_kind;
                CREATE UNIQUE INDEX active_source_kind ON jobs(source_id,kind) WHERE state<4;
                CREATE TABLE enrichment_jobs(job_id INTEGER PRIMARY KEY REFERENCES jobs(id),configuration TEXT NOT NULL,cursor INTEGER NOT NULL DEFAULT 0);
                CREATE TABLE enrichment_runs(id INTEGER PRIMARY KEY,job_id INTEGER NOT NULL REFERENCES jobs(id),
                    occurrence_id TEXT NOT NULL REFERENCES occurrences(id),revision INTEGER NOT NULL,metadata_run INTEGER REFERENCES metadata_runs(id),
                    projection_version INTEGER NOT NULL,observed TEXT NOT NULL,pack TEXT NOT NULL,implementation TEXT NOT NULL,lookup_key TEXT NOT NULL,
                    status INTEGER NOT NULL CHECK(status IN(0,1)),result TEXT,created_at INTEGER NOT NULL,country TEXT,region TEXT);
                CREATE INDEX enrichment_reuse ON enrichment_runs(lookup_key,id DESC);
                CREATE INDEX enrichment_country ON enrichment_runs(country);
                CREATE INDEX enrichment_region ON enrichment_runs(region);
                CREATE TABLE enrichment_current(occurrence_id TEXT PRIMARY KEY REFERENCES occurrences(id),run_id INTEGER NOT NULL REFERENCES enrichment_runs(id));
                PRAGMA user_version=11;
                """);
            enrichment.ExecuteNonQuery();
        }
        if (current < 12)
        {
            using var places = Command(transaction, """
                DROP INDEX active_source_kind;
                ALTER TABLE jobs RENAME COLUMN kind TO previous_kind;
                ALTER TABLE jobs ADD COLUMN kind INTEGER NOT NULL DEFAULT 0 CHECK(kind BETWEEN 0 AND 8);
                UPDATE jobs SET kind=previous_kind;
                ALTER TABLE jobs DROP COLUMN previous_kind;
                CREATE UNIQUE INDEX active_source_kind ON jobs(source_id,kind) WHERE state<4;
                """ + PlaceTables + "PRAGMA user_version=12;");
            places.ExecuteNonQuery();
        }
        if (current < 13)
        {
            using var temporal = Command(transaction, """
                DROP INDEX active_source_kind;
                ALTER TABLE jobs RENAME COLUMN kind TO previous_kind;
                ALTER TABLE jobs ADD COLUMN kind INTEGER NOT NULL DEFAULT 0 CHECK(kind BETWEEN 0 AND 9);
                UPDATE jobs SET kind=previous_kind;
                ALTER TABLE jobs DROP COLUMN previous_kind;
                CREATE UNIQUE INDEX active_source_kind ON jobs(source_id,kind) WHERE state<4;
                ALTER TABLE sources ADD COLUMN temporal_generation INTEGER NOT NULL DEFAULT 0;
                CREATE TABLE temporal_inputs(occurrence_id TEXT PRIMARY KEY REFERENCES occurrences(id),occurrence_row INTEGER NOT NULL,
                    source_id TEXT NOT NULL REFERENCES sources(id),generation INTEGER NOT NULL,clock TEXT,captured INTEGER,
                    reference INTEGER NOT NULL,path TEXT NOT NULL,record_json TEXT NOT NULL);
                CREATE INDEX temporal_capture_lookup ON temporal_inputs(source_id,generation,clock,captured,occurrence_row) WHERE reference=1;
                CREATE INDEX temporal_target_lookup ON temporal_inputs(source_id,generation,occurrence_row);
                CREATE TABLE temporal_jobs(job_id INTEGER PRIMARY KEY REFERENCES jobs(id),configuration TEXT NOT NULL,pack TEXT,
                    generation INTEGER NOT NULL DEFAULT -1,index_cursor INTEGER NOT NULL DEFAULT 0,cursor INTEGER NOT NULL DEFAULT 0,
                    upper_row INTEGER NOT NULL DEFAULT 0,ready INTEGER NOT NULL DEFAULT 0);
                CREATE TABLE temporal_settings(source_id TEXT PRIMARY KEY REFERENCES sources(id),policy TEXT NOT NULL);
                CREATE TABLE temporal_runs(id INTEGER PRIMARY KEY,job_id INTEGER NOT NULL REFERENCES jobs(id),occurrence_id TEXT NOT NULL REFERENCES occurrences(id),
                    source_id TEXT NOT NULL REFERENCES sources(id),generation INTEGER NOT NULL,pack TEXT,used_pack INTEGER NOT NULL,
                    policy TEXT NOT NULL,evidence_key TEXT NOT NULL,record_json TEXT NOT NULL);
                CREATE INDEX temporal_reuse ON temporal_runs(occurrence_id,evidence_key,id DESC);
                CREATE TABLE temporal_current(occurrence_id TEXT PRIMARY KEY REFERENCES occurrences(id),run_id INTEGER NOT NULL REFERENCES temporal_runs(id));
                CREATE TABLE temporal_decisions(occurrence_id TEXT PRIMARY KEY REFERENCES occurrences(id),decision INTEGER NOT NULL CHECK(decision IN(1,2)),
                    evidence_key TEXT NOT NULL,decided_at INTEGER NOT NULL);
                PRAGMA user_version=13;
                """);
            temporal.ExecuteNonQuery();
            foreach (var table in new[] { "metadata_current", "metadata_runs", "geographic_current", "enrichment_current", "saved_place_associations" })
                foreach (var operation in new[] { "INSERT", "UPDATE", "DELETE" })
                {
                    var row = operation == "DELETE" ? "OLD" : "NEW";
                    using var trigger = Command(transaction, $"CREATE TRIGGER temporal_{table}_{operation} AFTER {operation} ON {table} BEGIN UPDATE sources SET temporal_generation=temporal_generation+1 WHERE id=(SELECT source_id FROM occurrences WHERE id={row}.occurrence_id); END");
                    trigger.ExecuteNonQuery();
                }
            using var invalidation = Command(transaction, """
                CREATE TRIGGER temporal_occurrence_insert AFTER INSERT ON occurrences BEGIN UPDATE sources SET temporal_generation=temporal_generation+1 WHERE id=NEW.source_id; END;
                CREATE TRIGGER temporal_occurrence_update AFTER UPDATE OF revision,binding,last_job ON occurrences BEGIN UPDATE sources SET temporal_generation=temporal_generation+1 WHERE id=NEW.source_id; END;
                CREATE TRIGGER temporal_source_update AFTER UPDATE OF binding,authoritative_job ON sources BEGIN UPDATE sources SET temporal_generation=temporal_generation+1 WHERE id=NEW.id; END;
                CREATE TRIGGER temporal_place_update AFTER UPDATE ON saved_places BEGIN UPDATE sources SET temporal_generation=temporal_generation+1; END;
                CREATE TRIGGER temporal_place_delete AFTER DELETE ON saved_places BEGIN UPDATE sources SET temporal_generation=temporal_generation+1; END;
                """);
            invalidation.ExecuteNonQuery();
        }
        if (current < 14)
        {
            using var context = Command(transaction, """
                CREATE TABLE contextual_keys(job_id INTEGER NOT NULL REFERENCES jobs(id),source_id TEXT NOT NULL REFERENCES sources(id),generation INTEGER NOT NULL,
                    token TEXT NOT NULL,occurrence_id TEXT NOT NULL REFERENCES occurrences(id),occurrence_row INTEGER NOT NULL,
                    PRIMARY KEY(job_id,token,occurrence_id)) WITHOUT ROWID;
                CREATE INDEX contextual_occurrence ON contextual_keys(occurrence_id);
                UPDATE sources SET temporal_generation=temporal_generation+1;
                UPDATE temporal_jobs SET generation=-1,index_cursor=0,cursor=0,ready=0;
                PRAGMA user_version=14;
                """);
            context.ExecuteNonQuery();
            foreach (var table in new[] { "visual_current", "visual_runs", "semantic_current", "semantic_runs", "ocr_current", "ocr_runs", "description_suggestions" })
                foreach (var operation in new[] { "INSERT", "UPDATE", "DELETE" })
                {
                    var row = operation == "DELETE" ? "OLD" : "NEW";
                    using var trigger = Command(transaction, $"CREATE TRIGGER temporal_context_{table}_{operation} AFTER {operation} ON {table} BEGIN UPDATE sources SET temporal_generation=temporal_generation+1 WHERE id=(SELECT source_id FROM occurrences WHERE id={row}.occurrence_id); END");
                    trigger.ExecuteNonQuery();
                }
            foreach (var operation in new[] { "INSERT", "UPDATE", "DELETE" })
            {
                using var trigger = Command(transaction, $"CREATE TRIGGER temporal_context_vectors_{operation} AFTER {operation} ON semantic_inputs BEGIN UPDATE sources SET temporal_generation=temporal_generation+1; END");
                trigger.ExecuteNonQuery();
            }
            UpgradeLocationPolicies(transaction, "temporal-observed-location-v1");
        }
        if (current < 15)
        {
            using var invalidate = Command(transaction, """
                UPDATE sources SET temporal_generation=temporal_generation+1;
                UPDATE temporal_jobs SET generation=-1,index_cursor=0,cursor=0,ready=0;
                PRAGMA user_version=15;
                """);
            invalidate.ExecuteNonQuery();
            UpgradeLocationPolicies(transaction, "contextual-observed-location-v2");
        }
        if(current<16)
        {
            using var faces=Command(transaction,"""
                DROP INDEX active_source_kind;
                ALTER TABLE jobs RENAME COLUMN kind TO previous_kind;
                ALTER TABLE jobs ADD COLUMN kind INTEGER NOT NULL DEFAULT 0 CHECK(kind BETWEEN 0 AND 10);
                UPDATE jobs SET kind=previous_kind;
                ALTER TABLE jobs DROP COLUMN previous_kind;
                CREATE UNIQUE INDEX active_source_kind ON jobs(source_id,kind) WHERE state<4;
                CREATE TABLE face_jobs(job_id INTEGER PRIMARY KEY REFERENCES jobs(id),configuration TEXT NOT NULL,profile TEXT NOT NULL,cursor INTEGER NOT NULL DEFAULT 0);
                CREATE TABLE face_runs(id INTEGER PRIMARY KEY,job_id INTEGER NOT NULL REFERENCES jobs(id),occurrence_id TEXT NOT NULL REFERENCES occurrences(id),
                    revision INTEGER NOT NULL,profile TEXT NOT NULL,input_identity TEXT NOT NULL,result TEXT NOT NULL,status INTEGER NOT NULL CHECK(status BETWEEN 0 AND 3),created_at INTEGER NOT NULL);
                CREATE INDEX face_reuse ON face_runs(profile,input_identity,id DESC) WHERE status IN(0,1);
                CREATE TABLE face_current(occurrence_id TEXT PRIMARY KEY REFERENCES occurrences(id),run_id INTEGER NOT NULL REFERENCES face_runs(id));
                CREATE TABLE face_detections(id INTEGER PRIMARY KEY,run_id INTEGER NOT NULL REFERENCES face_runs(id),detection_id TEXT NOT NULL,record_json TEXT NOT NULL,UNIQUE(run_id,detection_id));
                CREATE TABLE face_settings(id INTEGER PRIMARY KEY CHECK(id=1),profile TEXT NOT NULL);
                PRAGMA user_version=16;
                """);faces.ExecuteNonQuery();
        }
        if(current<17)
        {
            using var facial=Command(transaction,"""
                DROP INDEX active_source_kind;
                ALTER TABLE jobs RENAME COLUMN kind TO previous_kind;
                ALTER TABLE jobs ADD COLUMN kind INTEGER NOT NULL DEFAULT 0 CHECK(kind BETWEEN 0 AND 11);
                UPDATE jobs SET kind=previous_kind;
                ALTER TABLE jobs DROP COLUMN previous_kind;
                CREATE UNIQUE INDEX active_source_kind ON jobs(source_id,kind) WHERE state<4;
                CREATE TABLE facial_jobs(job_id INTEGER PRIMARY KEY REFERENCES jobs(id),configuration TEXT NOT NULL,profile TEXT NOT NULL,cursor INTEGER NOT NULL DEFAULT 0);
                CREATE TABLE facial_runs(id INTEGER PRIMARY KEY,job_id INTEGER NOT NULL REFERENCES jobs(id),occurrence_id TEXT NOT NULL REFERENCES occurrences(id),revision INTEGER NOT NULL,detection_run INTEGER REFERENCES face_runs(id),profile TEXT NOT NULL,status INTEGER NOT NULL CHECK(status BETWEEN 0 AND 5),results TEXT NOT NULL,issue TEXT,created_at INTEGER NOT NULL);
                CREATE TABLE facial_current(occurrence_id TEXT PRIMARY KEY REFERENCES occurrences(id),run_id INTEGER NOT NULL REFERENCES facial_runs(id));
                CREATE TABLE facial_vectors(id INTEGER PRIMARY KEY,run_id INTEGER NOT NULL REFERENCES facial_runs(id),face_id INTEGER NOT NULL REFERENCES face_detections(id),input_identity TEXT NOT NULL,status INTEGER NOT NULL CHECK(status IN(0,2,4)),dimensions INTEGER NOT NULL CHECK(dimensions BETWEEN 1 AND 4096),representation TEXT NOT NULL,vector BLOB,CHECK((status=0 AND vector IS NOT NULL AND length(vector)=dimensions*4) OR (status<>0 AND vector IS NULL)),UNIQUE(run_id,face_id));
                CREATE INDEX facial_reuse ON facial_vectors(input_identity,id DESC) WHERE status=0;
                CREATE INDEX facial_profile ON facial_runs(profile,id);
                CREATE TABLE facial_settings(id INTEGER PRIMARY KEY CHECK(id=1),profile TEXT NOT NULL);
                PRAGMA user_version=17;
                """);facial.ExecuteNonQuery();
        }
        if (current < 18)
        {
            using var people = Command(transaction, """
                DROP INDEX active_source_kind;
                ALTER TABLE jobs RENAME COLUMN kind TO previous_kind;
                ALTER TABLE jobs ADD COLUMN kind INTEGER NOT NULL DEFAULT 0 CHECK(kind BETWEEN 0 AND 12);
                UPDATE jobs SET kind=previous_kind;
                ALTER TABLE jobs DROP COLUMN previous_kind;
                CREATE UNIQUE INDEX active_source_kind ON jobs(source_id,kind) WHERE state<4;
                CREATE TABLE people_jobs(job_id INTEGER PRIMARY KEY REFERENCES jobs(id),scope TEXT NOT NULL,profile TEXT NOT NULL,rebuild INTEGER NOT NULL);
                CREATE TABLE people_runs(id INTEGER PRIMARY KEY AUTOINCREMENT,job_id INTEGER NOT NULL REFERENCES jobs(id),scope TEXT NOT NULL,profile TEXT NOT NULL,fingerprint TEXT NOT NULL,created_at INTEGER NOT NULL,current INTEGER NOT NULL,comparisons INTEGER NOT NULL,incremental INTEGER NOT NULL);
                CREATE INDEX people_scope ON people_runs(scope,current);
                CREATE TABLE people_groups(run_id INTEGER NOT NULL REFERENCES people_runs(id) ON DELETE CASCADE,group_id TEXT NOT NULL,anchor INTEGER NOT NULL REFERENCES face_detections(id),representative INTEGER NOT NULL REFERENCES face_detections(id),faces INTEGER NOT NULL,photographs INTEGER NOT NULL,PRIMARY KEY(run_id,group_id));
                CREATE TABLE people_members(run_id INTEGER NOT NULL REFERENCES people_runs(id) ON DELETE CASCADE,face_id INTEGER NOT NULL REFERENCES face_detections(id),vector_id INTEGER NOT NULL REFERENCES facial_vectors(id),photograph TEXT NOT NULL REFERENCES occurrences(id),group_id TEXT,strength INTEGER NOT NULL,evidence TEXT NOT NULL,PRIMARY KEY(run_id,face_id));
                CREATE INDEX people_members_group ON people_members(run_id,group_id,face_id);
                PRAGMA user_version=18;
                """);
            people.ExecuteNonQuery();
        }
        if (current < 19)
        {
            using var identities = Command(transaction, IdentityTables + "PRAGMA user_version=19;");
            identities.ExecuteNonQuery();
        }
        if (current < 20)
        {
            using var discovery = Command(transaction, EventTables + SearchTables + "PRAGMA user_version=20;");
            discovery.ExecuteNonQuery();
        }
        if (current < 21)
        {
            using var management = Command(transaction, ManagementTables + "PRAGMA user_version=21;");
            management.ExecuteNonQuery();
        }
        if (current < 22)
        {
            using var eventEvidence = Command(transaction, "ALTER TABLE event_members ADD COLUMN input_key TEXT;PRAGMA user_version=22;");
            eventEvidence.ExecuteNonQuery();
        }
        if (current < 23)
        {
            using var albums = Command(transaction, AlbumTables + "PRAGMA user_version=23;");
            albums.ExecuteNonQuery();
        }
        if (current < 24)
        {
            using var fields = Command(transaction, """
                ALTER TABLE description_reviews ADD COLUMN rights TEXT;
                ALTER TABLE description_reviews ADD COLUMN headline TEXT;
                DROP TRIGGER reviewed_description_insert;
                CREATE TRIGGER reviewed_description_insert AFTER INSERT ON description_reviews WHEN new.rejected=0 BEGIN
                    INSERT INTO reviewed_description_text(rowid,text) VALUES(new.id,COALESCE(new.title,'')||' '||COALESCE(new.description,'')||' '||new.keywords||' '||COALESCE(new.rights,'')||' '||COALESCE(new.headline,'')); END;
                PRAGMA user_version=24;
                """);
            fields.ExecuteNonQuery();
        }
        if (current < 25)
        {
            using var fields = Command(transaction, """
                ALTER TABLE description_reviews ADD COLUMN creators TEXT NOT NULL DEFAULT '[]';
                ALTER TABLE description_reviews ADD COLUMN credit TEXT;
                DROP TRIGGER reviewed_description_insert;
                CREATE TRIGGER reviewed_description_insert AFTER INSERT ON description_reviews WHEN new.rejected=0 BEGIN
                    INSERT INTO reviewed_description_text(rowid,text) VALUES(new.id,COALESCE(new.title,'')||' '||COALESCE(new.description,'')||' '||new.keywords||' '||COALESCE(new.rights,'')||' '||COALESCE(new.headline,'')||' '||new.creators||' '||COALESCE(new.credit,'')); END;
                PRAGMA user_version=25;
                """);
            fields.ExecuteNonQuery();
        }
        if (current < 26)
        {
            using var mutations = Command(transaction, """
                DROP INDEX archive_operation_review;
                CREATE INDEX archive_operation_review ON archive_operations(json_extract(plan,'$.ReviewVersion'),state) WHERE json_extract(plan,'$.Kind') IN(0,3);
                CREATE INDEX archive_operation_mutation_source ON archive_operations(replace(json_extract(plan,'$.Source'),'-',''),state)
                    WHERE json_extract(plan,'$.Kind') IN(3,4);
                CREATE TABLE original_content_fences(occurrence TEXT PRIMARY KEY REFERENCES occurrences(id),revision INTEGER NOT NULL,
                    digest BLOB NOT NULL,physical_identity TEXT NOT NULL,operation TEXT NOT NULL REFERENCES archive_operations(id));
                PRAGMA user_version=26;
                """);
            mutations.ExecuteNonQuery();
        }
        if (current < 27)
        {
            using var destination = Command(transaction, """
                CREATE INDEX archive_operation_mutation_destination ON archive_operations(replace(json_extract(plan,'$.Relocation.DestinationSource'),'-',''),state)
                    WHERE json_extract(plan,'$.Kind') IN(3,4);
                PRAGMA user_version=27;
                """);
            destination.ExecuteNonQuery();
        }
        if (current < 28)
        {
            using var exists = Command(transaction, "SELECT COUNT(*) FROM pragma_table_info('virtual_albums') WHERE name='description'");
            if ((long)exists.ExecuteScalar()! == 0)
            {
                using var description = Command(transaction, "ALTER TABLE virtual_albums ADD COLUMN description TEXT");
                description.ExecuteNonQuery();
            }
            using var upgraded = Command(transaction, "PRAGMA user_version=28");
            upgraded.ExecuteNonQuery();
        }
        if (current < 29)
        {
            using var analysis = Command(transaction, """
                DROP VIEW IF EXISTS visual_members;
                CREATE VIEW visual_members AS
                SELECT i.row_id,i.id AS occurrence_id,i.file_name,i.relative_path,i.source_id,s.name AS source_name,
                    v.id AS run_id,CASE WHEN v.format<>'JPEG-scaled-v1' THEN v.visual_digest END AS visual_digest,
                    v.binary_digest,v.perceptual,v.width,v.height,v.protocol,
                    CASE WHEN i.binding<>s.binding THEN 3 WHEN i.last_job<s.authoritative_job THEN 1
                        WHEN s.availability<>0 THEN 2 ELSE 0 END AS availability
                FROM visual_runs v JOIN visual_current c ON c.run_id=v.id JOIN occurrences i ON i.id=c.occurrence_id
                    JOIN sources s ON s.id=i.source_id
                WHERE v.status=1 AND v.revision=i.revision AND v.size=i.size;
                CREATE TABLE IF NOT EXISTS processing_retry(
                    job_id INTEGER PRIMARY KEY REFERENCES jobs(id), prior_job INTEGER NOT NULL REFERENCES jobs(id));
                PRAGMA user_version=29;
                """);
            analysis.ExecuteNonQuery();
        }
        if (current < 30)
        {
            using var covers = Command(transaction, """
                CREATE TABLE IF NOT EXISTS person_covers(
                    person TEXT PRIMARY KEY REFERENCES named_people(id),
                    photograph TEXT NOT NULL REFERENCES occurrences(id),
                    face INTEGER NOT NULL REFERENCES face_detections(id),
                    horizontal REAL NOT NULL CHECK(horizontal BETWEEN -1 AND 1),
                    vertical REAL NOT NULL CHECK(vertical BETWEEN -1 AND 1),
                    zoom REAL NOT NULL CHECK(zoom BETWEEN 1 AND 4));
                PRAGMA user_version=30;
                """);
            covers.ExecuteNonQuery();
        }
        if (current < 31)
        {
            using var column = Command(transaction, "SELECT 1 FROM pragma_table_info('processing_scope') WHERE name='skipped_places'");
            if (column.ExecuteScalar() is null)
            {
                using var add = Command(transaction, "ALTER TABLE processing_scope ADD COLUMN skipped_places INTEGER NOT NULL DEFAULT 0 CHECK(skipped_places IN (0,1))");
                add.ExecuteNonQuery();
            }
            using var skipped = Command(transaction, "PRAGMA user_version=31");
            skipped.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    private static void UpgradeLocationPolicies(SqliteTransaction transaction, string previousAlgorithm)
    {
        // Preserve approved queued scopes and independent review decisions across policy upgrades.
        using var jobs = Command(transaction, "SELECT t.configuration,j.source_id FROM temporal_jobs t JOIN jobs j ON j.id=t.job_id ORDER BY j.id");
        var policies = new List<(string Source, string Configuration)>();
        using (var r = jobs.ExecuteReader()) while (r.Read()) policies.Add((r.GetString(1), r.GetString(0)));
        foreach (var (source, configuration) in policies)
        {
            var policy = System.Text.Json.JsonSerializer.Deserialize<PhotoArchive.Application.Geography.TemporalLocationPolicy>(configuration)!;
            var oldKey = TemporalHash(previousAlgorithm + System.Text.Json.JsonSerializer.Serialize(policy));
            using var update = Command(transaction, "UPDATE temporal_settings SET policy=@new WHERE source_id=@source AND policy=@old", ("new", policy.Key), ("source", source), ("old", oldKey));
            update.ExecuteNonQuery();
        }
    }

    private const string VisualSchema = """
        DROP INDEX active_source_kind;
        ALTER TABLE jobs RENAME COLUMN kind TO previous_kind;
        ALTER TABLE jobs ADD COLUMN kind INTEGER NOT NULL DEFAULT 0 CHECK(kind IN (0,1,2,3));
        UPDATE jobs SET kind=previous_kind;
        ALTER TABLE jobs DROP COLUMN previous_kind;
        CREATE UNIQUE INDEX active_source_kind ON jobs(source_id, kind) WHERE state < 4;
        ALTER TABLE jobs ADD COLUMN visual_cursor INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE jobs ADD COLUMN visual_upper INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE jobs ADD COLUMN visual_force INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE jobs ADD COLUMN visual_unsupported INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE jobs ADD COLUMN visual_pixels INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE jobs ADD COLUMN visual_protocol TEXT;
        CREATE TABLE visual_runs (
            id INTEGER PRIMARY KEY,
            job_id INTEGER NOT NULL REFERENCES jobs(id),
            occurrence_id TEXT NOT NULL REFERENCES occurrences(id),
            revision INTEGER NOT NULL CHECK(revision>0),
            protocol TEXT NOT NULL,
            canonical_version INTEGER NOT NULL,
            perceptual_version INTEGER NOT NULL,
            status INTEGER NOT NULL CHECK(status BETWEEN 1 AND 6),
            size INTEGER NOT NULL CHECK(size>=0),
            finished_at INTEGER NOT NULL,
            source_identity TEXT NOT NULL,
            physical_identity TEXT,
            modified_ticks INTEGER,
            created_ticks INTEGER,
            attrs INTEGER,
            link_count INTEGER,
            binary_digest BLOB CHECK(binary_digest IS NULL OR length(binary_digest)=32),
            visual_digest BLOB CHECK((status=1 AND visual_digest IS NOT NULL AND length(visual_digest)=32) OR
                (status<>1 AND visual_digest IS NULL)),
            perceptual INTEGER,
            width INTEGER,
            height INTEGER,
            format TEXT,
            issue TEXT,
            shared INTEGER NOT NULL DEFAULT 0,
            UNIQUE(job_id, occurrence_id)
        );
        CREATE INDEX visual_exact ON visual_runs(protocol,visual_digest) WHERE status=1;
        CREATE INDEX visual_binary ON visual_runs(protocol,binary_digest,size,id) WHERE status=1;
        CREATE INDEX visual_revision ON visual_runs(occurrence_id,revision,id);
        CREATE TABLE visual_current (
            occurrence_id TEXT PRIMARY KEY REFERENCES occurrences(id),
            run_id INTEGER NOT NULL UNIQUE REFERENCES visual_runs(id)
        ) WITHOUT ROWID;
        CREATE TABLE visual_bands (
            band INTEGER NOT NULL CHECK(band BETWEEN 0 AND 3),
            value INTEGER NOT NULL CHECK(value BETWEEN 0 AND 65535),
            run_id INTEGER NOT NULL REFERENCES visual_runs(id),
            PRIMARY KEY(band,value,run_id)
        ) WITHOUT ROWID;
        CREATE INDEX visual_band_run ON visual_bands(run_id);
        CREATE VIEW visual_members AS
        SELECT i.row_id,i.id AS occurrence_id,i.file_name,i.relative_path,i.source_id,s.name AS source_name,
            v.id AS run_id,v.visual_digest,v.binary_digest,v.perceptual,v.width,v.height,v.protocol,
            CASE WHEN i.binding<>s.binding THEN 3 WHEN i.last_job<s.authoritative_job THEN 1
                WHEN s.availability<>0 THEN 2 ELSE 0 END AS availability
        FROM visual_runs v JOIN visual_current c ON c.run_id=v.id JOIN occurrences i ON i.id=c.occurrence_id
            JOIN sources s ON s.id=i.source_id
        WHERE v.status=1 AND v.revision=i.revision AND v.size=i.size;
        PRAGMA user_version=5;
        """;

    private const string BinarySchema = """
        DROP INDEX active_source_kind;
        ALTER TABLE jobs RENAME COLUMN kind TO previous_kind;
        ALTER TABLE jobs ADD COLUMN kind INTEGER NOT NULL DEFAULT 0 CHECK(kind IN (0,1,2));
        UPDATE jobs SET kind=previous_kind;
        ALTER TABLE jobs DROP COLUMN previous_kind;
        CREATE UNIQUE INDEX active_source_kind ON jobs(source_id, kind) WHERE state < 4;
        ALTER TABLE jobs ADD COLUMN binary_cursor INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE jobs ADD COLUMN binary_upper INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE jobs ADD COLUMN binary_force INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE jobs ADD COLUMN bytes_processed INTEGER NOT NULL DEFAULT 0;
        CREATE TABLE binary_attempts (
            id INTEGER PRIMARY KEY,
            job_id INTEGER NOT NULL REFERENCES jobs(id),
            occurrence_id TEXT NOT NULL REFERENCES occurrences(id),
            revision INTEGER NOT NULL CHECK (revision>0),
            algorithm TEXT NOT NULL,
            version INTEGER NOT NULL,
            status INTEGER NOT NULL CHECK(status IN (1,2,3)),
            size INTEGER NOT NULL CHECK(size>=0),
            digest BLOB CHECK((status=1 AND digest IS NOT NULL AND length(digest)=32) OR (status<>1 AND digest IS NULL)),
            finished_at INTEGER NOT NULL,
            source_identity TEXT NOT NULL,
            physical_identity TEXT,
            modified_ticks INTEGER,
            created_ticks INTEGER,
            attrs INTEGER,
            link_count INTEGER,
            issue TEXT,
            UNIQUE(job_id, occurrence_id)
        );
        CREATE INDEX binary_revision ON binary_attempts(occurrence_id, revision, version);
        CREATE INDEX binary_digest ON binary_attempts(algorithm, version, digest, size) WHERE status=1;
        CREATE TABLE binary_current (
            occurrence_id TEXT PRIMARY KEY REFERENCES occurrences(id),
            attempt_id INTEGER NOT NULL UNIQUE REFERENCES binary_attempts(id)
        ) WITHOUT ROWID;
        CREATE VIEW binary_members AS
        SELECT i.row_id,i.id,i.source_id,s.name AS source_name,i.relative_path,i.file_name,i.created_ticks,
            i.modified_ticks,i.revision,i.binding,b.digest,b.size,b.finished_at,b.link_count,b.physical_identity,
            CASE WHEN i.binding<>s.binding THEN 3 WHEN i.last_job<s.authoritative_job THEN 1
                 WHEN s.availability<>0 THEN 2 ELSE 0 END AS availability
        FROM binary_attempts b JOIN binary_current p ON p.attempt_id=b.id
        JOIN occurrences i ON i.id=p.occurrence_id JOIN sources s ON s.id=i.source_id
        WHERE b.status=1 AND b.algorithm='SHA-256' AND b.version=1 AND b.revision=i.revision AND b.size=i.size;
        PRAGMA user_version=4;
        """;

    private const string MetadataSchema = """
        ALTER TABLE jobs ADD COLUMN kind INTEGER NOT NULL DEFAULT 0 CHECK(kind IN (0,1));
        ALTER TABLE jobs ADD COLUMN metadata_cursor INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE jobs ADD COLUMN metadata_upper INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE jobs ADD COLUMN metadata_force INTEGER NOT NULL DEFAULT 0;
        DROP INDEX active_source_scan;
        CREATE UNIQUE INDEX active_source_kind ON jobs(source_id, kind) WHERE state < 4;
        CREATE TABLE metadata_runs (
            id INTEGER PRIMARY KEY,
            occurrence_id TEXT NOT NULL REFERENCES occurrences(id),
            revision INTEGER NOT NULL,
            provider_key TEXT NOT NULL,
            input_key TEXT NOT NULL,
            record_json TEXT NOT NULL,
            UNIQUE (occurrence_id, revision, provider_key, input_key)
        );
        CREATE TABLE metadata_current (
            occurrence_id TEXT PRIMARY KEY REFERENCES occurrences(id),
            revision INTEGER NOT NULL,
            run_id INTEGER REFERENCES metadata_runs(id),
            status INTEGER NOT NULL CHECK(status BETWEEN 1 AND 4),
            detected_format TEXT,
            capture_date TEXT,
            camera TEXT,
            width INTEGER,
            height INTEGER,
            gps INTEGER NOT NULL DEFAULT 0,
            issue TEXT
        ) WITHOUT ROWID;
        CREATE INDEX metadata_current_status ON metadata_current(status);
        CREATE INDEX metadata_current_format ON metadata_current(detected_format);
        PRAGMA user_version=3;
        """;

    private const string InitialSchema = """
        CREATE TABLE sources (
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL,
            registered_path TEXT NOT NULL,
            bound_path TEXT NOT NULL,
            observed_path TEXT,
            evidence_path TEXT NOT NULL,
            identity TEXT NOT NULL,
            kind INTEGER NOT NULL,
            filesystem TEXT NOT NULL,
            capabilities TEXT NOT NULL,
            case_sensitive INTEGER NOT NULL,
            binding INTEGER NOT NULL CHECK(binding > 0),
            availability INTEGER NOT NULL,
            review_required INTEGER NOT NULL,
            registered_at INTEGER NOT NULL,
            last_attempt INTEGER,
            last_success INTEGER,
            authoritative_job INTEGER NOT NULL DEFAULT 0
        );
        CREATE TABLE jobs (
            id INTEGER PRIMARY KEY,
            source_id TEXT NOT NULL REFERENCES sources(id),
            binding INTEGER NOT NULL,
            state INTEGER NOT NULL CHECK(state BETWEEN 0 AND 6),
            created_at INTEGER NOT NULL,
            started_at INTEGER,
            ended_at INTEGER,
            due_at INTEGER NOT NULL DEFAULT 0,
            lease TEXT,
            lease_until INTEGER,
            candidates INTEGER NOT NULL DEFAULT 0,
            directories INTEGER NOT NULL DEFAULT 0,
            skipped INTEGER NOT NULL DEFAULT 0,
            errors INTEGER NOT NULL DEFAULT 0,
            retries INTEGER NOT NULL DEFAULT 0,
            partial INTEGER NOT NULL DEFAULT 0,
            last_error TEXT
        );
        CREATE UNIQUE INDEX active_source_scan ON jobs(source_id) WHERE state < 4;
        CREATE INDEX jobs_claim ON jobs(state, due_at, lease_until, id);
        CREATE TABLE directories (
            job_id INTEGER NOT NULL REFERENCES jobs(id),
            path_key TEXT NOT NULL,
            relative_path TEXT NOT NULL,
            stamp TEXT,
            done INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY(job_id, path_key)
        ) WITHOUT ROWID;
        CREATE INDEX directories_pending ON directories(job_id, done, path_key);
        CREATE TABLE occurrences (
            row_id INTEGER PRIMARY KEY,
            id TEXT UNIQUE NOT NULL,
            source_id TEXT NOT NULL REFERENCES sources(id),
            binding INTEGER NOT NULL,
            path_key TEXT NOT NULL,
            relative_path TEXT NOT NULL,
            file_name TEXT NOT NULL,
            extension TEXT NOT NULL,
            format TEXT NOT NULL,
            size INTEGER NOT NULL,
            created_ticks INTEGER,
            modified_ticks INTEGER NOT NULL,
            attributes INTEGER NOT NULL,
            first_seen INTEGER NOT NULL,
            last_seen INTEGER NOT NULL,
            revision INTEGER NOT NULL DEFAULT 1,
            last_job INTEGER NOT NULL REFERENCES jobs(id),
            UNIQUE(source_id, binding, path_key)
        );
        PRAGMA user_version=1;
        """;
}
