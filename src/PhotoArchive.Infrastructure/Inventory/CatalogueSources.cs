using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue
{
    private const string SourceColumns = """
        id, name, registered_path, bound_path, observed_path, evidence_path, identity, kind, filesystem,
        capabilities, case_sensitive, binding, availability, review_required, registered_at, last_attempt, last_success
        """;

    public IReadOnlyList<StorageSource> Sources()
    {
        using var connection = Open();
        using var command = Command(connection, $"SELECT {SourceColumns} FROM sources ORDER BY name, id");
        using var reader = command.ExecuteReader();
        var sources = new List<StorageSource>();
        while (reader.Read())
        {
            sources.Add(ReadSource(reader));
        }

        return sources;
    }

    public StorageSource Source(Guid id)
    {
        using var connection = Open();
        return ReadSource(connection, null, id);
    }

    public void Register(StorageSource source) => Write(transaction =>
    {
        CheckOverlap(transaction, source.Id, source.BoundPath, source.Evidence);
        using var command = Command(transaction, """
            INSERT INTO sources(id, name, registered_path, bound_path, observed_path, evidence_path, identity,
                kind, filesystem, capabilities, case_sensitive, binding, availability, review_required, registered_at)
            VALUES(@id, @name, @registered, @bound, @observed, @evidence, @identity, @kind, @fs,
                @caps, @case, 1, 0, 0, @now)
            """, ("id", Id(source.Id)), ("name", source.Name), ("registered", source.RegisteredPath),
            ("bound", source.BoundPath), ("observed", source.ObservedPath), ("evidence", source.Evidence.ObservedPath),
            ("identity", source.Evidence.Identity), ("kind", (int)source.Evidence.Kind),
            ("fs", source.Evidence.FileSystem), ("caps", source.Evidence.Capabilities),
            ("case", source.Evidence.CaseSensitive), ("now", source.RegisteredAt.ToUnixTimeMilliseconds()));
        return command.ExecuteNonQuery();
    });

    public void RecordAvailability(Guid id, int binding, string boundPath, SourceProbe probe) => Write(transaction =>
    {
        UpdateAvailability(transaction, id, binding, boundPath, probe);
        if (probe.Availability == SourceAvailability.Available)
        {
            using var wake = Command(transaction, """
                UPDATE jobs SET due_at=0 WHERE source_id=@id AND binding=@binding AND state=3
                    AND EXISTS(SELECT 1 FROM sources WHERE id=@id AND bound_path=@path)
                """, ("id", Id(id)), ("binding", binding), ("path", boundPath));
            wake.ExecuteNonQuery();
        }

        return 0;
    });

    private static void UpdateAvailability(
        SqliteTransaction transaction, Guid id, int binding, string boundPath, SourceProbe probe)
    {
        using var command = Command(transaction, """
            UPDATE sources SET availability=@status, review_required=@review,
                observed_path=COALESCE(@observed, observed_path)
            WHERE id=@id AND binding=@binding AND bound_path=@bound
            """, ("status", (int)probe.Availability), ("review", probe.Availability == SourceAvailability.ReviewRequired),
            ("observed", probe.Evidence?.ObservedPath), ("id", Id(id)), ("binding", binding), ("bound", boundPath));
        command.ExecuteNonQuery();
    }

    public void Rebind(StorageSource source, RootEvidence evidence, string selectedPath) => Write(transaction =>
    {
        CheckOtherMutation(transaction, source.Id, null);
        var current = ReadSource(transaction.Connection!, transaction, source.Id);
        if (current.Binding != source.Binding || current.BoundPath != source.BoundPath)
        {
            throw new InventoryPolicyException("The source changed during review. Refresh it and try again.");
        }

        CheckOverlap(transaction, source.Id, selectedPath, evidence);
        var newBinding = evidence.Identity != current.Evidence.Identity;
        using var jobChange = Command(transaction, newBinding ? """
            UPDATE jobs SET state=6, ended_at=@now, lease=NULL, lease_until=NULL, last_error='BindingChanged'
            WHERE source_id=@id AND state<4
            """ : """
            UPDATE jobs SET state=0, due_at=0, lease=NULL, lease_until=NULL
            WHERE source_id=@id AND state IN (1,3)
            """, ("id", Id(source.Id)), ("now", Now()));
        jobChange.ExecuteNonQuery();

        using var command = Command(transaction, """
            UPDATE sources SET bound_path=@bound, observed_path=@observed, evidence_path=@observed,
                identity=@identity, kind=@kind, filesystem=@fs, capabilities=@caps, case_sensitive=@case,
                binding=binding+@advance, availability=0, review_required=0,
                authoritative_job=CASE WHEN @advance>0 THEN 0 ELSE authoritative_job END,
                last_success=CASE WHEN @advance>0 THEN NULL ELSE last_success END,
                last_attempt=CASE WHEN @advance>0 THEN NULL ELSE last_attempt END
            WHERE id=@id
            """, ("bound", selectedPath), ("observed", evidence.ObservedPath), ("identity", evidence.Identity),
            ("kind", (int)evidence.Kind), ("fs", evidence.FileSystem), ("caps", evidence.Capabilities),
            ("case", evidence.CaseSensitive), ("advance", newBinding ? 1 : 0), ("id", Id(source.Id)));
        return command.ExecuteNonQuery();
    });

    private void CheckOverlap(SqliteTransaction transaction, Guid id, string selected, RootEvidence evidence)
    {
        if (ArchivePaths.Overlaps(selected, WorkspacePath) || ArchivePaths.Overlaps(evidence.ObservedPath, WorkspacePath))
        {
            throw new InventoryPolicyException("Archive roots must be separate from the local catalogue workspace.");
        }

        using var command = Command(transaction, "SELECT bound_path, evidence_path, identity FROM sources WHERE id<>@id",
            ("id", Id(id)));
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (reader.GetString(2) == evidence.Identity ||
                ArchivePaths.Overlaps(reader.GetString(0), selected) ||
                ArchivePaths.Overlaps(reader.GetString(1), evidence.ObservedPath) ||
                ArchivePaths.Overlaps(reader.GetString(0), evidence.ObservedPath) ||
                ArchivePaths.Overlaps(reader.GetString(1), selected))
            {
                throw new InventoryPolicyException("The selected directory overlaps a registered source.");
            }
        }
    }

    private static StorageSource ReadSource(SqliteConnection connection, SqliteTransaction? transaction, Guid id)
    {
        using var command = Command(connection, $"SELECT {SourceColumns} FROM sources WHERE id=@id", ("id", Id(id)));
        command.Transaction = transaction;
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadSource(reader) : throw new InventoryPolicyException("The selected source no longer exists.");
    }

    private static StorageSource ReadSource(SqliteDataReader reader) =>
        new(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2), reader.GetString(3),
            Text(reader, 4), new RootEvidence(reader.GetString(6), reader.GetString(5), (SourceKind)reader.GetInt32(7),
                reader.GetString(8), reader.GetString(9), reader.GetBoolean(10)), reader.GetInt32(11),
            (SourceAvailability)reader.GetInt32(12), reader.GetBoolean(13), Time(reader.GetInt64(14)),
            Time(reader, 15), Time(reader, 16));
}
