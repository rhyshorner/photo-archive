using System.ComponentModel;
using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.VisualIdentity;

namespace PhotoArchive.Desktop;

internal sealed class VisualExplorer(IVisualStore? store) : INotifyPropertyChanged
{
    private bool busy;
    private int groupPage;
    private int memberPage;
    private int candidatePage;
    private Guid? anchor;
    private bool moreGroups;
    private bool moreMembers;
    private bool moreCandidates;
    private VisualRow? selectedMember;
    private VisualRow? selectedCandidate;

    public event PropertyChangedEventHandler? PropertyChanged;
    public SourceChoice? GroupSource { get; set; }
    public AvailabilityChoice? Availability { get; set; }
    public SourceChoice? CandidateSource { get; set; }
    public int Radius { get; set; } = CanonicalPixels.DefaultRadius;
    public IReadOnlyList<int> Radii { get; } = Enumerable.Range(0, CanonicalPixels.MaxRadius + 1).ToArray();
    public IReadOnlyList<VisualGroupRow> Groups { get; private set; } = [];
    public IReadOnlyList<VisualRow> Members { get; private set; } = [];
    public IReadOnlyList<VisualRow> Candidates { get; private set; } = [];
    public VisualGroupRow? Group { get; set; }
    public Guid? Reference => anchor;
    public string Anchor { get; private set; } = "Choose a library photograph to compare by appearance.";
    public string GroupStatus { get; private set; } = "";
    public string CandidateStatus { get; private set; } = "";
    public string Error { get; private set; } = "";
    public bool Ready => !busy && store is not null;
    public bool CanSearch => Ready && anchor.HasValue;
    public bool PrevGroup => Ready && groupPage > 0;
    public bool NextGroup => Ready && moreGroups;
    public bool PrevMember => Ready && memberPage > 0;
    public bool NextMember => Ready && moreMembers;
    public bool PrevCandidate => Ready && candidatePage > 0;
    public bool NextCandidate => Ready && moreCandidates;
    public bool SearchMember => Ready && SelectedMember?.Member is { Perceptual: not null, Availability: FileAvailability.Present };
    public bool InspectMember => Ready && SelectedMember is not null;
    public bool InspectCandidate => Ready && SelectedCandidate is not null;
    public VisualRow? SelectedMember
    {
        get => selectedMember;
        set
        {
            selectedMember = value;
            Notify(nameof(SelectedMember), nameof(SearchMember), nameof(InspectMember));
        }
    }
    public VisualRow? SelectedCandidate
    {
        get => selectedCandidate;
        set
        {
            selectedCandidate = value;
            Notify(nameof(SelectedCandidate), nameof(InspectCandidate));
        }
    }

    public Task GroupsAsync(int direction) => Run(async db =>
    {
        groupPage = direction == 0 ? 0 : Math.Max(0, groupPage + direction);
        var page = await Task.Run(() => db.VisualGroups(GroupSource?.Id, Availability?.Status, groupPage));
        Groups = page.Items.Select(group => new VisualGroupRow(group)).ToArray();
        Group = null;
        Members = [];
        moreGroups = page.HasNext;
        moreMembers = false;
        memberPage = 0;
        SelectedMember = null;
        GroupStatus = Groups.Count == 0 ? "No matching canonical groups." : $"Group page {groupPage + 1}";
        Notify(nameof(Groups), nameof(Group), nameof(Members), nameof(GroupStatus));
    });

    public Task MembersAsync(int direction) => Run(async db =>
    {
        memberPage = direction == 0 ? 0 : Math.Max(0, memberPage + direction);
        var page = Group is { } group
            ? await Task.Run(() => db.VisualMembers(group.Group.Digest, memberPage)) : new Page<VisualMember>([], false);
        Members = page.Items.Select(member => new VisualRow(member)).ToArray();
        SelectedMember = null;
        moreMembers = page.HasNext;
        Notify(nameof(Members));
    });

    public Task AnchorAsync(Guid id, string name)
    {
        if (!Ready)
        {
            return Task.CompletedTask;
        }
        anchor = id;
        Candidates = [];
        moreCandidates = false;
        SelectedCandidate = null;
        CandidateStatus = "";
        Notify(nameof(Candidates), nameof(CandidateStatus));
        Anchor = name;
        Notify(nameof(Anchor), nameof(CanSearch));
        return CandidatesAsync(0);
    }

    public Task CandidatesAsync(int direction) => Run(async db =>
    {
        if (anchor is not Guid id)
        {
            return;
        }
        candidatePage = direction == 0 ? 0 : Math.Max(0, candidatePage + direction);
        var page = await Task.Run(() => db.Similar(id, Radius, CandidateSource?.Id, candidatePage));
        Candidates = page.Items.Select(member => new VisualRow(member)).ToArray();
        SelectedCandidate = null;
        moreCandidates = page.HasNext;
        CandidateStatus = Candidates.Count == 0 ? "No current candidates within this distance." : $"Candidate page {candidatePage + 1}";
        Notify(nameof(Candidates), nameof(CandidateStatus));
    });

    private async Task Run(Func<IVisualStore, Task> action)
    {
        if (!Ready || store is null)
        {
            return;
        }
        busy = true;
        Controls();
        try
        {
            Error = "";
            await action(store);
        }
        catch (Exception)
        {
            Error = "The visual catalogue could not be read. Refresh and try again.";
        }
        finally
        {
            busy = false;
            Controls();
            Notify(nameof(Error));
        }
    }

    private void Controls() => Notify(nameof(Ready), nameof(CanSearch), nameof(PrevGroup), nameof(NextGroup),
        nameof(PrevMember), nameof(NextMember), nameof(PrevCandidate), nameof(NextCandidate),
        nameof(SearchMember), nameof(InspectMember), nameof(InspectCandidate));

    private void Notify(params string[] names)
    {
        foreach (var name in names)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}

internal sealed record VisualGroupRow(VisualGroup Group)
{
    public string Label => $"{Group.Count:N0} occurrences · {Group.Width} × {Group.Height}";
    public override string ToString() => Label;
    public string Fingerprint => Group.Digest;
}

internal sealed record VisualRow(VisualMember Member)
{
    public override string ToString() => $"{Member.Name} · {Description}";
    public string Description => $"{Member.Source} · {Member.Availability} · {Member.Width} × {Member.Height}" +
        (Member.Distance is int distance ? $" · Hamming distance {distance}" : "");
    public string Evidence => $"Canonical SHA-256 {Member.Digest}\nBinary SHA-256 {Member.Binary ?? "unavailable"}\n" +
        $"{Member.Protocol}" + (Member.Perceptual is ulong hash ? $"\ndHash {hash:x16}" : "");
}
