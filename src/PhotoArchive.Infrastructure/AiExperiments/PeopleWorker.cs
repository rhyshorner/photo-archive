using System.Security.Cryptography;
using System.Text;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Infrastructure.AiExperiments;

public sealed class PeopleWorker(SqliteCatalogue store) : IPeopleWorker
{
    public Task ProcessAsync(ScanLease lease, CancellationToken cancellation) => Task.Run(() =>
    {
        cancellation.ThrowIfCancellationRequested();
        if (!store.Renew(lease, ScanWorker.LeaseDuration)) return;
        var snapshot = store.ReadPeopleSnapshot(lease, cancellation);
        if (!snapshot.Rebuild && snapshot.Previous is { } old && old.Profile == snapshot.Profile.Key && old.Fingerprint == snapshot.Fingerprint)
        { store.PublishPeople(lease, snapshot, null, cancellation); return; }
        var lastProgress = Environment.TickCount64;
        var result = RecurringPeople.Discover(snapshot.Faces, snapshot.Profile,
            face => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot.Scope.Key + snapshot.Profile.Key + ":" + face)))[..24],
            snapshot.Rebuild ? null : snapshot.PriorResult, cancellation, count =>
            {
                if (Environment.TickCount64 - lastProgress < 500) return;
                lastProgress = Environment.TickCount64;
                if (!store.PeopleProgress(lease, count)) throw new OperationCanceledException(cancellation);
            });
        // Two unchanged members establish continuity. A solitary shared anchor cannot transfer an old group ID.
        var remap = new Dictionary<string, string>();
        var priorFaces = snapshot.PriorResult?.Members.ToDictionary(m => m.Face);
        var membersByGroup = result.Members.Where(m => m.Group is not null).ToLookup(m => m.Group);
        var predecessors = result.Groups.ToDictionary(g => g.Id, g => membersByGroup[g.Id]
            .Where(m => priorFaces is not null && priorFaces.TryGetValue(m.Face, out var old) && old.VectorId == m.VectorId && old.Group is not null)
            .GroupBy(m => priorFaces![m.Face].Group!).Where(g => g.Count() >= 2).Select(g => g.Key).ToArray());
        var usages = predecessors.Values.SelectMany(p => p).ToLookup(p => p);
        foreach (var g in result.Groups)
        {
            var prior = predecessors[g.Id];
            remap[g.Id] = prior.Length == 1 && usages[prior[0]].Count() == 1 ? prior[0] :
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot.Scope.Key + snapshot.Profile.Key + string.Join(",", membersByGroup[g.Id].Select(m => m.VectorId)))))[..24];
        }
        result = result with
        {
            Groups = result.Groups.Select(g => g with { Id = remap[g.Id] }).ToArray(),
            Members = result.Members.Select(m => m with { Group = m.Group is { } group ? remap[group] : null,
                ProposedGroup = m.ProposedGroup is { } proposed && remap.TryGetValue(proposed, out var proposal) ? proposal : m.ProposedGroup,
                Competitor = m.Competitor is { } competitor && remap.TryGetValue(competitor, out var mapped) ? mapped : m.Competitor }).ToArray()
        };
        cancellation.ThrowIfCancellationRequested(); store.PublishPeople(lease, snapshot, result, cancellation);
    }, cancellation);
}
