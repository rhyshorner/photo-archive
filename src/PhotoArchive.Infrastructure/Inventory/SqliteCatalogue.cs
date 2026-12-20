using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.VisualIdentity;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue : IInventoryStore, IDisposable
{
    private readonly string connectionString;
    private readonly TimeProvider time;
    private readonly SqliteConnection anchor;

    public SqliteCatalogue(string workspacePath, TimeProvider time, VisualPolicy? visualPolicy = null)
    {
        this.time = time;
        VisualPolicy = visualPolicy ?? SkiaImageDecoder.DefaultPolicy;
        WorkspacePath = PrepareWorkspace(workspacePath);
        DatabasePath = Path.Combine(WorkspacePath, "catalogue.sqlite");
        foreach (var file in new[] { DatabasePath, DatabasePath + "-wal", DatabasePath + "-shm", DatabasePath + "-journal" })
        {
            RejectReparsePoint(file);
        }

        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath, ForeignKeys = true, Pooling = false, DefaultTimeout = 3
        }.ToString();

        anchor = Open();
        try
        {
            Migrate(anchor, BackupBeforeMigration);
            using var journal = Command(anchor, "PRAGMA journal_mode=WAL");
            if (!string.Equals(journal.ExecuteScalar() as string, "wal", StringComparison.OrdinalIgnoreCase))
            {
                throw new InventoryPolicyException("The local SQLite workspace could not enable WAL mode.");
            }

            using var activate = Command(anchor, "SELECT count(*) FROM sqlite_schema");
            activate.ExecuteScalar();
        }
        catch
        {
            anchor.Dispose();
            throw;
        }
    }

    public string WorkspacePath { get; }
    public string DatabasePath { get; }

    private void BackupBeforeMigration(long from, int to)
    {
        // The migration holds an immediate writer transaction on the anchor. A separate reader
        // copies the consistent pre-upgrade state while other catalogue writers are excluded.
        var folder = Path.Combine(WorkspacePath, "migration-backups"); RejectReparsePoint(folder); Directory.CreateDirectory(folder); RejectReparsePoint(folder);
        var path = Path.Combine(folder, $"catalogue-schema-{from}-before-{to}-{Guid.NewGuid():N}.sqlite");
        using (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        using var source = Open(); using var destination = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, ForeignKeys = true }.ToString());
        destination.Open(); source.BackupDatabase(destination);
        using var checks = Command(destination, "PRAGMA quick_check");
        if (!string.Equals(checks.ExecuteScalar() as string, "ok", StringComparison.OrdinalIgnoreCase)) throw new InventoryPolicyException("Pre-upgrade catalogue backup could not be verified.");
        using var version = Command(destination, "PRAGMA user_version");
        if ((long)version.ExecuteScalar()! != from) throw new InventoryPolicyException("Pre-upgrade catalogue backup version is unexpected.");
    }

    public void Dispose()
    {
        using (anchor)
        using (var checkpoint = Command(anchor, "PRAGMA wal_checkpoint(PASSIVE)"))
        {
            checkpoint.ExecuteNonQuery();
        }
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString);
        try
        {
            connection.Open();
            connection.CreateFunction<string?, string?, bool>("filename_contains",
                (name, term) => name?.Contains(term ?? "", StringComparison.OrdinalIgnoreCase) == true,
                isDeterministic: true);
            connection.CreateFunction<long, long, int>("visual_distance",
                (first, second) => CanonicalPixels.Distance(unchecked((ulong)first), unchecked((ulong)second)),
                isDeterministic: true);
            connection.CreateFunction<double, double, double, double, double>("geographic_distance",
                PhotoArchive.Application.Geography.GeographicMath.DistanceMetres, isDeterministic: true);
            connection.CreateFunction<string?, string>("saved_place_snapshot",
                value => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value ?? ""))),
                isDeterministic: true);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static string PrepareWorkspace(string path)
    {
        var root = ArchivePaths.NormalizeRoot(path);
        var volume = Path.GetPathRoot(root)!;
        if (root.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(volume).DriveType != DriveType.Fixed)
        {
            throw new InventoryPolicyException("The catalogue workspace must be on a local fixed drive.");
        }

        for (DirectoryInfo? directory = new(root); directory is not null; directory = directory.Parent)
        {
            RejectReparsePoint(directory.FullName);
        }

        Directory.CreateDirectory(root);
        return root;
    }

    private static void RejectReparsePoint(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InventoryPolicyException("The catalogue workspace cannot use redirected paths.");
            }
        }
        catch (FileNotFoundException)
        {
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    private T Write<T>(Func<SqliteTransaction, T> action)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var result = action(transaction);
        transaction.Commit();
        return result;
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql, params (string Key, object? Value)[] values)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (key, value) in values)
        {
            command.Parameters.AddWithValue("@" + key, value ?? DBNull.Value);
        }

        return command;
    }

    private static SqliteCommand Command(SqliteTransaction transaction, string sql, params (string Key, object? Value)[] values)
    {
        var command = Command(transaction.Connection!, sql, values);
        command.Transaction = transaction;
        return command;
    }

    private long Now() => time.GetUtcNow().ToUnixTimeMilliseconds();
    private static string Id(Guid id) => id.ToString("N");
    private static DateTimeOffset Time(long value) => DateTimeOffset.FromUnixTimeMilliseconds(value);
    private static DateTimeOffset? Time(SqliteDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : Time(reader.GetInt64(index));
    private static string? Text(SqliteDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : reader.GetString(index);
}
