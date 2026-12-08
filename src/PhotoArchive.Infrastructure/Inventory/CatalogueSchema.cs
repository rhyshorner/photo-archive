using Microsoft.Data.Sqlite;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue
{
    private const int SchemaVersion = 3;

    private static void Migrate(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction(deferred: false);
        using var version = Command(transaction, "PRAGMA user_version");
        var current = (long)version.ExecuteScalar()!;
        if (current > SchemaVersion)
        {
            throw new InvalidDataException("The catalogue was created by a newer version of PhotoArchive.");
        }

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

        transaction.Commit();
    }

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
