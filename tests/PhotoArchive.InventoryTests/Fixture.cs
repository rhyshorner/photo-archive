using System.Reflection;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.InventoryTests;

internal sealed class Fixture : IDisposable
{
    internal static readonly string FixtureRoot = Path.GetFullPath(typeof(Fixture).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(attribute => attribute.Key == "FixtureRoot").Value!);

    private readonly bool preserve;

    public Fixture(bool preserve = false, Guid? acceptanceRun = null, string scenario = "fixture")
    {
        this.preserve = preserve;
        if (scenario is not ("fixture" or "diagnostics" or "recovery" or "feedback" or "gallery" or "collections"))
            throw new ArgumentException("Unknown fixture type.", nameof(scenario));
        Base = acceptanceRun is { } run
            ? Path.Combine(Path.GetDirectoryName(FixtureRoot)!, "rc3-acceptance", run.ToString("N"), scenario)
            : Path.Combine(FixtureRoot, Guid.NewGuid().ToString("N"));
        if (acceptanceRun.HasValue && (!preserve || Directory.Exists(Base)))
            throw new InvalidOperationException("Acceptance requires a fresh, isolated fixture.");
        Directory.CreateDirectory(Archive);
        Store = new SqliteCatalogue(Catalogue, Clock);
    }

    public string Base { get; }
    public string Archive => Path.Combine(Base, "archive");
    public string Catalogue => Path.Combine(Base, "catalogue");
    public Clock Clock { get; } = new();
    public SqliteCatalogue Store { get; }

    public InventoryService Service(IArchiveFileSystem fs) => new(Store, fs, Clock);
    public ScanWorker Worker(IArchiveFileSystem fs, Action<OperationEvent>? diagnostics = null) =>
        new(Store, fs, Clock, diagnostics);

    public SqliteConnection Connect()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Store.DatabasePath, ForeignKeys = true, Pooling = false
        }.ToString());
        connection.Open();
        return connection;
    }

    internal void RemoveTemporalSchemaForLegacyTest()
    {
        RemoveFaceSchemaForLegacyTest();
        using var c = Connect(); using var q = c.CreateCommand(); q.CommandText = "SELECT name FROM sqlite_schema WHERE type='trigger' AND name LIKE 'temporal_%'";
        var names = new List<string>(); using (var r = q.ExecuteReader()) while (r.Read()) names.Add(r.GetString(0));
        foreach (var name in names) { q.CommandText = "DROP TRIGGER \"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""; q.ExecuteNonQuery(); }
        q.CommandText = "DROP TABLE contextual_keys;DROP TABLE temporal_decisions;DROP TABLE temporal_current;DROP TABLE temporal_runs;DROP TABLE temporal_jobs;DROP TABLE temporal_inputs;DROP TABLE temporal_settings;ALTER TABLE sources DROP COLUMN temporal_generation;";
        q.ExecuteNonQuery();
    }
    internal void RemoveFacialSchemaForLegacyTest()
    {
        using var c=Connect();using var q=c.CreateCommand();q.CommandText="DROP TABLE album_members;DROP TABLE virtual_albums;DROP TABLE original_content_fences;DROP TABLE archive_operation_history;DROP TABLE archive_operation_steps;DROP TABLE archive_operations;DROP TRIGGER reviewed_description_insert;DROP TABLE reviewed_description_text;DROP TABLE description_reviews;DROP TRIGGER description_text_insert;DROP TRIGGER observation_text_insert;DROP TRIGGER observation_text_update;DROP TABLE description_text;DROP TABLE observation_text;DROP INDEX metadata_capture;DROP TABLE event_jobs;DROP TABLE event_review_history;DROP TABLE event_members;DROP TABLE archive_events;DROP TABLE identity_descriptions;DROP TABLE identity_pair_rejections;DROP TABLE identity_group_rejections;DROP TABLE identity_current;DROP TABLE identity_reviews;DROP TABLE named_people;DROP TABLE people_members;DROP TABLE people_groups;DROP TABLE people_runs;DROP TABLE people_jobs;DROP TABLE facial_vectors;DROP TABLE facial_current;DROP TABLE facial_runs;DROP TABLE facial_jobs;DROP TABLE facial_settings;";q.ExecuteNonQuery();
    }
    internal void RemoveFaceSchemaForLegacyTest()
    {
        RemoveFacialSchemaForLegacyTest();
        using var c=Connect();using var q=c.CreateCommand();q.CommandText="DROP TABLE face_detections;DROP TABLE face_current;DROP TABLE face_runs;DROP TABLE face_jobs;DROP TABLE face_settings;";q.ExecuteNonQuery();
    }

    public void Put(string relative, string content = "synthetic fixture")
    {
        var path = ArchivePaths.Resolve(Archive, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    public void Dispose()
    {
        Store.Dispose();
        if (preserve)
        {
            return;
        }

        if (!string.Equals(Path.GetDirectoryName(Base), FixtureRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Unexpected fixture path.");
        }

        Directory.Delete(Base, recursive: true);
    }
}

internal sealed class Clock : TimeProvider
{
    private long ticks = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero).UtcTicks;
    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks), TimeSpan.Zero);
    public void Advance(TimeSpan time) => Interlocked.Add(ref ticks, time.Ticks);
}

internal sealed class FakeArchive(string path) : IArchiveFileSystem
{
    public RootEvidence Root { get; set; } = new("fixture-volume", path, SourceKind.Fixed, "fixture", "fixture", false);
    public SourceAvailability Status { get; set; } = SourceAvailability.Available;
    public Dictionary<string, DirectoryStamp> Stamps { get; } = new();
    public Dictionary<string, FileSystemEntry[]> Entries { get; } = new() { [""] = [] };
    public Func<string, IEnumerable<FileSystemEntry>>? Read { get; set; }
    public List<string> Opened { get; } = [];

    public SourceProbe Probe(string rootPath) => Status == SourceAvailability.Available
        ? new SourceProbe(Status, Root with { ObservedPath = rootPath })
        : new SourceProbe(Status, null, Status.ToString());

    public DirectoryStamp InspectDirectory(RootEvidence root, string relativePath) =>
        Stamps.GetValueOrDefault(relativePath) ?? new DirectoryStamp("dir:" + relativePath, 1, false);

    public IEnumerable<FileSystemEntry> Enumerate(RootEvidence root, string relativePath)
    {
        Opened.Add(relativePath);
        return Read?.Invoke(relativePath) ?? Entries[relativePath];
    }

    public static FileSystemEntry File(string name, long size = 12) =>
        new(EntryKind.File, name, new FileObservation(name, size, null, DateTimeOffset.UnixEpoch, FileAttributes.Normal));
    public static FileSystemEntry Directory(string name) => new(EntryKind.Directory, name);
}
