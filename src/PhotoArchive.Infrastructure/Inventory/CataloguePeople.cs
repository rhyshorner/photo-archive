using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue
{
    private static bool PeopleOverlap(PeopleScope a, PeopleScope b) => a.Source is null || b.Source is null ||
        a.Source == b.Source && (a.Folder.Equals(b.Folder, StringComparison.OrdinalIgnoreCase) ||
        a.Recursive && (a.Folder.Length == 0 || b.Folder.StartsWith(a.Folder + "/", StringComparison.OrdinalIgnoreCase)) ||
        b.Recursive && (b.Folder.Length == 0 || a.Folder.StartsWith(b.Folder + "/", StringComparison.OrdinalIgnoreCase)));

    private static void CheckPeopleScope(SqliteTransaction transaction, long job, PeopleScope scope)
    {
        using var active = Command(transaction, "SELECT p.scope FROM people_jobs p JOIN jobs j ON j.id=p.job_id WHERE j.state<4 AND j.id<>@job", ("job", job));
        using (var r = active.ExecuteReader()) while (r.Read())
            if (PeopleOverlap(scope, JsonSerializer.Deserialize<PeopleScope>(r.GetString(0))!))
                throw new InventoryPolicyException("Finish or cancel overlapping people discovery before starting another scope.");
    }
    private static void AddPeopleJob(SqliteTransaction transaction, long job, PeopleScope scope, bool rebuild)
    {
        CheckPeopleScope(transaction, job, scope);
        using var add = Command(transaction, "INSERT INTO people_jobs VALUES(@job,@scope,@profile,@rebuild)",
            ("job", job), ("scope", scope.Key), ("profile", new PeopleProfile().Key), ("rebuild", rebuild));
        add.ExecuteNonQuery();
    }

    public long EnqueuePeople(PeopleScope scope, bool rebuild = false) => Write(transaction =>
    {
        using var first = Command(transaction, "SELECT id FROM sources ORDER BY id LIMIT 1");
        var sourceId = scope.Source ?? (first.ExecuteScalar() is string id ? Guid.Parse(id) : throw new InventoryPolicyException("Register a source first."));
        var source = ReadSource(transaction.Connection!, transaction, sourceId);
        ArchivePaths.Resolve(source.BoundPath, scope.Folder);
        if (scope.Folder.Contains('\\') || scope.Folder.EndsWith('/') || scope.Source is null && (scope.Folder.Length != 0 || scope.Recursive))
            throw new InventoryPolicyException("Choose a normalised discovery scope.");
        CheckPeopleScope(transaction, 0, scope);
        using var job = Command(transaction, "INSERT INTO jobs(source_id,binding,state,created_at,kind) VALUES(@source,@binding,0,@now,12) RETURNING id",
            ("source", Id(source.Id)), ("binding", source.Binding), ("now", Now()));
        var result = (long)job.ExecuteScalar()!; AddPeopleJob(transaction, result, scope, rebuild); return result;
    });

    // Availability is deliberately excluded: disconnected sources retain valid cached evidence.
    // Presence, binding, revision, current detector and exact embedding profile remain mandatory.
    private (string Fingerprint, List<PeopleFace> Faces) ReadPeopleInput(SqliteTransaction transaction, PeopleScope scope, bool vectors, CancellationToken token)
    {
        using var query = Command(transaction, $"""
            SELECT fd.id,ev.id,i.id,s.id,i.relative_path,er.profile,{(vectors ? "ev.vector" : "NULL")}
            {FacialVectorFrom} WHERE ev.status=0 AND fd.run_id=fc.run_id AND ({FacialCurrentSql})
              AND (@source IS NULL OR i.source_id=@source) ORDER BY fd.id
            """, ("source", scope.Source is { } source ? Id(source) : null));
        using var reader = query.ExecuteReader(); using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(scope.Key));
        var result = new List<PeopleFace>(); var profiles = new Dictionary<string, FacialProfile>(StringComparer.Ordinal); var count = 0;
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (!scope.Contains(Guid.Parse(reader.GetString(3)), reader.GetString(4))) continue;
            if (++count > PeopleProfile.MaximumFaces) throw new InventoryPolicyException("People scope exceeds 200,000 eligible faces. Select a smaller folder/source.");
            var face = reader.GetInt64(0); var vector = reader.GetInt64(1); var key = reader.GetString(5);
            hash.AppendData(Encoding.UTF8.GetBytes($"{face}:{vector}:{key}\n"));
            if (!vectors) continue;
            if (!profiles.TryGetValue(key, out var profile)) { profile = JsonSerializer.Deserialize<FacialProfile>(key)!; profile.Validate(); profiles[key] = profile; }
            result.Add(new(face, vector, Guid.Parse(reader.GetString(2)), profile, FacialSimilarity.Decode((byte[])reader[6], profile.Dimensions)));
        }
        return (Convert.ToHexString(hash.GetHashAndReset()), result);
    }

    public PeopleSnapshot ReadPeopleSnapshot(ScanLease lease, CancellationToken token)
    {
        using var connection = Open(); using var transaction = connection.BeginTransaction(deferred: true);
        using var config = Command(transaction, "SELECT scope,profile,rebuild FROM people_jobs WHERE job_id=@id", ("id", lease.JobId));
        PeopleScope scope; PeopleProfile profile; bool rebuild;
        using (var r = config.ExecuteReader()) { if (!r.Read()) throw new ArchiveReadException("PeopleConfigurationMissing"); scope = JsonSerializer.Deserialize<PeopleScope>(r.GetString(0))!; var savedProfile = r.GetString(1); if (!savedProfile.StartsWith(PeopleProfile.Algorithm, StringComparison.Ordinal)) throw new ArchiveReadException("PeopleConfigurationChanged"); profile = JsonSerializer.Deserialize<PeopleProfile>(savedProfile[PeopleProfile.Algorithm.Length..])!; profile.Validate(); rebuild = r.GetBoolean(2); }
        var input = ReadPeopleInput(transaction, scope, true, token);
        using var previous = Command(transaction, "SELECT id,job_id,scope,profile,fingerprint,created_at,current,comparisons,incremental FROM people_runs WHERE scope=@scope AND current=1 ORDER BY id DESC LIMIT 1", ("scope", scope.Key));
        PeopleRun? run; using (var r = previous.ExecuteReader()) run = r.Read() ? ReadPeopleRun(r) : null;
        return new(scope, profile, rebuild, input.Fingerprint, input.Faces, run,
            run is not null && run.Profile == profile.Key ? ReadPeopleResult(transaction, run) : null);
    }

    private static PeopleResult ReadPeopleResult(SqliteTransaction transaction, PeopleRun run)
    {
        using var groups = Command(transaction, "SELECT group_id,anchor,representative,faces,photographs FROM people_groups WHERE run_id=@id ORDER BY anchor", ("id", run.Id));
        var groupList = new List<PeopleGroup>(); using (var r = groups.ExecuteReader()) while (r.Read()) groupList.Add(new(r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetInt32(3), r.GetInt32(4)));
        using var members = Command(transaction, "SELECT evidence FROM people_members WHERE run_id=@id ORDER BY face_id", ("id", run.Id));
        var memberList = new List<PeopleMember>(); using (var r = members.ExecuteReader()) while (r.Read()) memberList.Add(JsonSerializer.Deserialize<PeopleMember>(r.GetString(0))!);
        return new(groupList, memberList, run.Comparisons, run.Incremental);
    }

    public bool PublishPeople(ScanLease lease, PeopleSnapshot snapshot, PeopleResult? result, CancellationToken token) => WithLease(lease, (transaction, now) =>
    {
        token.ThrowIfCancellationRequested();
        using var configuration = Command(transaction, "SELECT 1 FROM people_jobs WHERE job_id=@id AND scope=@scope AND profile=@profile AND rebuild=@rebuild", ("id", lease.JobId), ("scope", snapshot.Scope.Key), ("profile", snapshot.Profile.Key), ("rebuild", snapshot.Rebuild));
        if (configuration.ExecuteScalar() is null) throw new ArchiveReadException("PeopleConfigurationChanged");
        using var binding = Command(transaction, "SELECT 1 FROM sources s JOIN jobs j ON j.source_id=s.id WHERE j.id=@id AND j.binding=s.binding AND s.binding=@binding", ("id", lease.JobId), ("binding", lease.Source.Binding));
        if (binding.ExecuteScalar() is null || ReadPeopleInput(transaction, snapshot.Scope, false, token).Fingerprint != snapshot.Fingerprint)
            throw new ArchiveReadException("PeopleInputChanged", true);
        if (result is not null)
        {
            // Supersede entire overlapping results atomically; never leave contradictory current claims.
            using var old = Command(transaction, "SELECT id,scope FROM people_runs WHERE current=1"); var superseded = new List<long>();
            using (var r = old.ExecuteReader()) while (r.Read()) if (PeopleOverlap(snapshot.Scope, JsonSerializer.Deserialize<PeopleScope>(r.GetString(1))!)) superseded.Add(r.GetInt64(0));
            foreach (var id in superseded) { using var update = Command(transaction, "UPDATE people_runs SET current=0 WHERE id=@id", ("id", id)); update.ExecuteNonQuery(); }
            using var add = Command(transaction, "INSERT INTO people_runs(job_id,scope,profile,fingerprint,created_at,current,comparisons,incremental) VALUES(@job,@scope,@profile,@fingerprint,@now,1,@comparisons,@incremental) RETURNING id",
                ("job", lease.JobId), ("scope", snapshot.Scope.Key), ("profile", snapshot.Profile.Key), ("fingerprint", snapshot.Fingerprint), ("now", now), ("comparisons", result.Comparisons), ("incremental", result.Incremental));
            var run = (long)add.ExecuteScalar()!;
            foreach (var g in result.Groups)
            {
                token.ThrowIfCancellationRequested();
                using var insert = Command(transaction, "INSERT INTO people_groups VALUES(@run,@id,@anchor,@representative,@faces,@photographs)", ("run", run), ("id", g.Id), ("anchor", g.Anchor), ("representative", g.Representative), ("faces", g.Faces), ("photographs", g.Photographs)); insert.ExecuteNonQuery();
            }
            foreach (var m in result.Members)
            {
                token.ThrowIfCancellationRequested();
                using var insert = Command(transaction, "INSERT INTO people_members VALUES(@run,@face,@vector,@photograph,@group,@strength,@evidence)",
                    ("run", run), ("face", m.Face), ("vector", m.VectorId), ("photograph", Id(m.Photograph)), ("group", m.Group), ("strength", (int)m.Strength), ("evidence", JsonSerializer.Serialize(m))); insert.ExecuteNonQuery();
            }
            // Retain current and one preceding result per exact scope; vectors/crops are never duplicated.
            using var prune = Command(transaction, "DELETE FROM people_runs WHERE scope=@scope AND id NOT IN(SELECT id FROM people_runs WHERE scope=@scope ORDER BY id DESC LIMIT 2)", ("scope", snapshot.Scope.Key)); prune.ExecuteNonQuery();
            using var retention = Command(transaction, "DELETE FROM people_runs WHERE current=0 AND id NOT IN(SELECT id FROM people_runs WHERE current=0 ORDER BY id DESC LIMIT 5)"); retention.ExecuteNonQuery();
        }
        using var finalFence = Command(transaction, $"SELECT 1 FROM jobs WHERE {Fence}", ("id", lease.JobId), ("token", lease.Token), ("now", Now()));
        if (finalFence.ExecuteScalar() is null) throw new OperationCanceledException(token);
        using var finish = Command(transaction, "UPDATE jobs SET state=4,ended_at=@now,candidates=@count,skipped=@reuse,lease=NULL,lease_until=NULL,last_error=NULL WHERE id=@id", ("now", now), ("count", result?.Members.Count ?? 0), ("reuse", result is null ? snapshot.Faces.Count : 0), ("id", lease.JobId)); finish.ExecuteNonQuery();
    });

    public bool PeopleProgress(ScanLease lease, int count) => WithLease(lease, (transaction, _) =>
    { using var q = Command(transaction, "UPDATE jobs SET candidates=@count WHERE id=@id", ("count", count), ("id", lease.JobId)); q.ExecuteNonQuery(); });

    private static PeopleRun ReadPeopleRun(SqliteDataReader r) => new(r.GetInt64(0), r.GetInt64(1), JsonSerializer.Deserialize<PeopleScope>(r.GetString(2))!, r.GetString(3), r.GetString(4), DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(5)), r.GetBoolean(6), r.GetInt64(7), r.GetBoolean(8));
    public IReadOnlyList<PeopleRun> PeopleRuns()
    {
        using var c = Open(); using var q = Command(c, "SELECT id,job_id,scope,profile,fingerprint,created_at,current,comparisons,incremental FROM people_runs ORDER BY id DESC LIMIT 50"); using var r = q.ExecuteReader(); var list = new List<PeopleRun>(); while (r.Read()) list.Add(ReadPeopleRun(r)); return list;
    }
    public bool PeopleRunCurrent(PeopleRun run, CancellationToken token)
    {
        using var c = Open(); using var t = c.BeginTransaction(deferred: true);
        using var q = Command(t, "SELECT current FROM people_runs WHERE id=@id", ("id", run.Id));
        return q.ExecuteScalar() is long current && current == 1 && run.Profile == new PeopleProfile().Key && ReadPeopleInput(t, run.Scope, false, token).Fingerprint == run.Fingerprint;
    }
    public IReadOnlyList<PeopleGroup> PeopleGroups(long run, int offset = 0)
    {
        using var c = Open(); using var q = Command(c, "SELECT group_id,anchor,representative,faces,photographs FROM people_groups WHERE run_id=@run ORDER BY anchor LIMIT 50 OFFSET @offset", ("run", run), ("offset", Math.Max(0, offset))); using var r = q.ExecuteReader(); var list = new List<PeopleGroup>(); while (r.Read()) list.Add(new(r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetInt32(3), r.GetInt32(4))); return list;
    }
    public IReadOnlyList<PeopleBrowseMember> PeopleMembers(long run, string? group, PeopleMembership? status = null, int offset = 0, bool photographs = false)
    {
        using var c = Open(); using var q = Command(c, """
            SELECT m.evidence,i.file_name,i.relative_path,s.name FROM people_members m JOIN occurrences i ON i.id=m.photograph JOIN sources s ON s.id=i.source_id
            WHERE m.run_id=@run AND NOT EXISTS(SELECT 1 FROM identity_group_rejections x WHERE x.face=m.face_id AND x.group_id=m.group_id) AND (@group IS NULL OR m.group_id=@group) AND (@status IS NULL OR m.strength=@status)
              AND (@photographs=0 OR m.face_id=(SELECT MIN(other.face_id) FROM people_members other WHERE other.run_id=m.run_id AND NOT EXISTS(SELECT 1 FROM identity_group_rejections x WHERE x.face=other.face_id AND x.group_id=other.group_id) AND other.photograph=m.photograph AND (@group IS NULL OR other.group_id=@group) AND (@status IS NULL OR other.strength=@status)))
            ORDER BY m.face_id LIMIT 50 OFFSET @offset
            """, ("run", run), ("group", group), ("status", status is { } strength ? (int)strength : null), ("offset", Math.Max(0, offset)), ("photographs", photographs));
        using var r = q.ExecuteReader(); var list = new List<PeopleBrowseMember>(); while (r.Read()) list.Add(new(JsonSerializer.Deserialize<PeopleMember>(r.GetString(0))!, r.GetString(1), r.GetString(2), r.GetString(3))); return list;
    }
    public PeopleBrowseMember? PeopleRepresentative(long run, string group)
    {
        using var c = Open(); using var q = Command(c, """
            SELECT m.evidence,i.file_name,i.relative_path,s.name FROM people_groups g
            JOIN people_members m ON m.run_id=g.run_id AND m.group_id=g.group_id
            JOIN occurrences i ON i.id=m.photograph JOIN sources s ON s.id=i.source_id
            WHERE g.run_id=@run AND g.group_id=@group
            AND NOT EXISTS(SELECT 1 FROM identity_group_rejections x WHERE x.face=m.face_id AND x.group_id=m.group_id)
            ORDER BY CASE WHEN m.face_id=g.representative THEN 0 ELSE 1 END,m.face_id LIMIT 1
            """, ("run", run), ("group", group)); using var r = q.ExecuteReader(); return r.Read() ? new(JsonSerializer.Deserialize<PeopleMember>(r.GetString(0))!, r.GetString(1), r.GetString(2), r.GetString(3)) : null;
    }
}
