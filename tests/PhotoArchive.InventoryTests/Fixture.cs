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

    public Fixture(bool preserve = false)
    {
        this.preserve = preserve;
        Directory.CreateDirectory(Archive);
        Store = new SqliteCatalogue(Catalogue, Clock);
    }

    public string Base { get; } = Path.Combine(FixtureRoot, Guid.NewGuid().ToString("N"));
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
