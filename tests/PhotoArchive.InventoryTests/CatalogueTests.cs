using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class CatalogueTests
{
    [Fact]
    public async Task Incremental_observations_keep_ids_and_only_authoritative_scans_mark_missing()
    {
        using var fixture = new Fixture();
        var files = new FakeArchive(fixture.Archive);
        files.Entries[""] = [FakeArchive.File("keep.JPG"), FakeArchive.File("vanish.png")];
        var service = fixture.Service(files);
        var source = service.Register(fixture.Archive, "Archive");
        var worker = fixture.Worker(files);
        async Task<ScanJob> Scan()
        {
            fixture.Clock.Advance(TimeSpan.FromMinutes(1));
            var id = service.Enqueue(source.Id);
            await worker.RunNextAsync();
            return fixture.Store.Job(id);
        }

        await Scan();
        var original = fixture.Store.GetInventory(new InventoryFilter()).Items.ToDictionary(row => row.FileName);
        await Scan();
        Assert.All(fixture.Store.GetInventory(new InventoryFilter()).Items, row =>
        {
            Assert.Equal(original[row.FileName].Id, row.Id);
            Assert.Equal(1, row.Revision);
            Assert.True(row.LastSeen > row.FirstSeen);
        });

        files.Entries[""] = [FakeArchive.File("keep.JPG", 96), FakeArchive.Directory("denied")];
        files.Read = path => path == "denied" ? throw new ArchiveReadException("AccessDenied") : files.Entries[path];
        var partial = await Scan();
        Assert.True(partial.Partial);
        Assert.Equal("AccessDenied", partial.LastError);
        Assert.Equal(2, fixture.Store.GetInventory(new InventoryFilter(Availability: FileAvailability.Present)).Items.Count);
        Assert.Equal(2, Assert.Single(fixture.Store.GetInventory(new InventoryFilter(FileName: "keep")).Items).Revision);

        files.Read = null;
        files.Entries[""] = [FakeArchive.File("keep.JPG", 96)];
        Assert.False((await Scan()).Partial);
        var missing = Assert.Single(fixture.Store.GetInventory(new InventoryFilter(Availability: FileAvailability.Missing)).Items);
        Assert.Equal(original["vanish.png"].Id, missing.Id);

        files.Entries[""] = [FakeArchive.File("keep.JPG", 96), FakeArchive.File("vanish.png")];
        await Scan();
        var reappeared = Assert.Single(fixture.Store.GetInventory(new InventoryFilter(FileName: "vanish")).Items);
        Assert.Equal(missing.Id, reappeared.Id);
        Assert.Equal(FileAvailability.Present, reappeared.Availability);
        Assert.Equal(2, reappeared.Revision);
    }

    [Fact]
    public void Version_one_migrates_and_foreign_keys_are_enforced()
    {
        using var fixture = new Fixture();
        var source = fixture.Service(new FakeArchive(fixture.Archive)).Register(fixture.Archive, "Persisted");
        fixture.RemoveTemporalSchemaForLegacyTest();
        using var connection = fixture.Connect();
        using var command = connection.CreateCommand();
        command.CommandText = """
            DROP TABLE saved_place_jobs;DROP TABLE saved_place_processed;DROP TABLE saved_place_associations;
            DROP TABLE saved_place_aliases;DROP TABLE saved_place_spatial;DROP TABLE saved_places;DROP TABLE saved_place_generation;
            DROP TABLE enrichment_current;
            DROP TABLE enrichment_runs;
            DROP TABLE enrichment_jobs;
            DROP TRIGGER geographic_revision;
            DROP TRIGGER geographic_metadata;
            DROP TABLE geographic_current;
            DROP TABLE geographic_spatial;
            DROP INDEX occurrence_source;
            DROP INDEX occurrence_extension;
            DROP INDEX jobs_recent;
            DROP TABLE description_suggestions;
            DROP TABLE ocr_text;
            DROP TABLE ocr_current;
            DROP TABLE ocr_runs;
            DROP TABLE ocr_jobs;
            DROP TABLE semantic_current;
            DROP TABLE semantic_jobs;
            DROP TABLE semantic_failures;
            DROP TABLE semantic_runs;
            DROP TABLE semantic_inputs;
            DROP TABLE processing_scope;
            DROP TABLE description_jobs;
            DROP VIEW visual_members;
            DROP TABLE visual_bands;
            DROP TABLE visual_current;
            DROP TABLE visual_runs;
            ALTER TABLE jobs DROP COLUMN visual_cursor;
            ALTER TABLE jobs DROP COLUMN visual_upper;
            ALTER TABLE jobs DROP COLUMN visual_force;
            ALTER TABLE jobs DROP COLUMN visual_unsupported;
            ALTER TABLE jobs DROP COLUMN visual_pixels;
            ALTER TABLE jobs DROP COLUMN visual_protocol;
            DROP VIEW binary_members;
            DROP TABLE binary_current;
            DROP TABLE binary_attempts;
            ALTER TABLE jobs DROP COLUMN bytes_processed;
            ALTER TABLE jobs DROP COLUMN binary_force;
            ALTER TABLE jobs DROP COLUMN binary_upper;
            ALTER TABLE jobs DROP COLUMN binary_cursor;
            DROP TABLE metadata_current;
            DROP TABLE metadata_runs;
            DROP INDEX active_source_kind;
            ALTER TABLE jobs DROP COLUMN metadata_force;
            ALTER TABLE jobs DROP COLUMN metadata_upper;
            ALTER TABLE jobs DROP COLUMN metadata_cursor;
            ALTER TABLE jobs DROP COLUMN kind;
            CREATE UNIQUE INDEX active_source_scan ON jobs(source_id) WHERE state < 4;
            PRAGMA user_version=1;
            """;
        command.ExecuteNonQuery();
        using var reopened = new SqliteCatalogue(fixture.Catalogue, fixture.Clock);
        command.CommandText = "PRAGMA user_version";
        Assert.Equal(21L, command.ExecuteScalar());
        Assert.Equal("Persisted", reopened.Source(source.Id).Name);
        var backupPath = Assert.Single(Directory.GetFiles(Path.Combine(fixture.Catalogue, "migration-backups"), "catalogue-schema-1-before-21-*.sqlite"));
        using (var backup = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = backupPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        {
            backup.Open(); using var check = backup.CreateCommand(); check.CommandText = "PRAGMA user_version"; Assert.Equal(1L, check.ExecuteScalar());
            check.CommandText = "SELECT name FROM sources"; Assert.Equal("Persisted", check.ExecuteScalar());
            check.CommandText = "PRAGMA quick_check"; Assert.Equal("ok", check.ExecuteScalar());
        }
        command.CommandText = "PRAGMA journal_mode";
        Assert.Equal("wal", command.ExecuteScalar());
        command.CommandText = "INSERT INTO jobs(source_id,binding,state,created_at) VALUES('nonexistent',1,0,0)";
        Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
    }

    [Fact]
    public void Failed_checkpoint_rolls_back_occurrences_counters_and_directory_completion()
    {
        using var fixture = new Fixture();
        var source = fixture.Service(new FakeArchive(fixture.Archive)).Register(fixture.Archive, "Archive");
        var id = fixture.Store.Enqueue(source.Id);
        var lease = fixture.Store.Claim(ScanWorker.LeaseDuration)!;
        var directory = fixture.Store.NextDirectory(lease)!;
        var good = CandidateFormats.Recognize(directory, "a", FakeArchive.File("a.jpg").File!)!;
        var invalid = good with { Key = "b" };
        using (var connection = fixture.Connect())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TRIGGER fail_test_insert BEFORE INSERT ON occurrences WHEN NEW.path_key='b'
                BEGIN SELECT RAISE(ABORT,'synthetic checkpoint failure'); END;
                """;
            command.ExecuteNonQuery();
        }
        Assert.Throws<SqliteException>(() => fixture.Store.SaveCheckpoint(lease,
            new Checkpoint(directory, "stamp", [new WorkDirectory("new", "new")], [good, invalid], true)));
        Assert.Empty(fixture.Store.GetInventory(new InventoryFilter()).Items);
        Assert.Equal(0, fixture.Store.Job(id).Candidates);
        Assert.Equal(directory, fixture.Store.NextDirectory(lease));
        Assert.True(fixture.Store.SaveCheckpoint(lease, new Checkpoint(directory, "stamp", [], [good], true)));
        Assert.True(fixture.Store.Finish(lease, false, null));
        Assert.Single(fixture.Store.GetInventory(new InventoryFilter()).Items);
    }

    [Fact]
    public async Task Concurrent_snapshot_reader_and_keyset_pages_work_during_writes()
    {
        using var fixture = new Fixture();
        var files = new FakeArchive(fixture.Archive);
        files.Entries[""] = Enumerable.Range(0, 205).Select(i => FakeArchive.File($"item-{i:D3}.jpg")).ToArray();
        var source = fixture.Service(files).Register(fixture.Archive, "Archive");
        fixture.Store.Enqueue(source.Id);
        using var connection = fixture.Connect();
        using var transaction = connection.BeginTransaction(deferred: true);
        using var read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = "SELECT count(*) FROM occurrences";
        Assert.Equal(0L, read.ExecuteScalar());
        await fixture.Worker(files).RunNextAsync();
        Assert.Equal(0L, read.ExecuteScalar());
        var first = fixture.Store.GetInventory(new InventoryFilter(), size: 100);
        var second = fixture.Store.GetInventory(new InventoryFilter(), first.NextCursor, 100);
        var last = fixture.Store.GetInventory(new InventoryFilter(), second.NextCursor, 100);
        Assert.Equal(new[] { 100, 100, 5 }, new[] { first.Items.Count, second.Items.Count, last.Items.Count });
        Assert.Null(last.NextCursor);
        Assert.Equal(205, first.Items.Concat(second.Items).Concat(last.Items).Select(item => item.Id).Distinct().Count());
    }
}
