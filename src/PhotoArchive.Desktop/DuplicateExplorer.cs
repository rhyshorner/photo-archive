using System.ComponentModel;
using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Desktop;

internal sealed class DuplicateExplorer(IBinaryStore? store) : INotifyPropertyChanged
{
    private DuplicateQuery query = new();
    private int memberPage;
    private bool moreGroups;
    private bool moreMembers;
    private bool busy;
    private DuplicateGroupRow? group;
    private DuplicateMember? member;

    public event PropertyChangedEventHandler? PropertyChanged;
    public IReadOnlyList<DuplicateGroupRow> Groups { get; private set; } = [];
    public IReadOnlyList<DuplicateMember> Members { get; private set; } = [];
    public string Error { get; private set; } = "";
    public SourceChoice? Source { get; set; }
    public AvailabilityChoice? Availability { get; set; }
    public int Sort { get; set; }
    public IReadOnlyList<string> SortOptions { get; } = ["Most members", "Most logical redundant bytes"];
    public bool Ready => store is not null && !busy;
    public bool NextGroups => Ready && moreGroups;
    public bool PreviousGroups => Ready && query.Page > 0;
    public bool NextMembers => Ready && moreMembers;
    public bool PreviousMembers => Ready && memberPage > 0;
    public bool CanInspect => Ready && member is not null;
    public string GroupPage => Groups.Count == 0 ? "No matching exact duplicate groups." : $"Group page {query.Page + 1}";
    public string MemberPage => group is null ? "Select a group to view its occurrences." : $"Member page {memberPage + 1}";
    public string GroupDetails => group is null ? "" :
        $"SHA-256 v1 · {group.Group.Key.Hex}\n{group.Group.Key.Size:N0} bytes each · " +
        $"{group.Group.Present:N0} available / {group.Group.Members:N0} known · " +
        $"{group.Group.LogicalRedundantBytes:N0} logical redundant bytes (known paths)\n" +
        $"{group.Group.HardLinkPaths:N0} paths observed with multiple hard links";

    public DuplicateGroupRow? SelectedGroup { get => group; set => group = value; }
    public DuplicateMember? SelectedMember
    {
        get => member;
        set
        {
            member = value;
            Notify(nameof(SelectedMember), nameof(CanInspect));
        }
    }

    public Task ApplyAsync() => Run(async catalogue =>
    {
        query = new DuplicateQuery(Source?.Id, Availability?.Status,
            Sort == 1 ? DuplicateSort.RedundantBytes : DuplicateSort.Members);
        await ReadGroups(catalogue);
    });

    public Task GroupsAsync(int direction) => Run(async catalogue =>
    {
        query = query with { Page = Math.Max(0, query.Page + direction) };
        await ReadGroups(catalogue);
    });

    public Task SelectAsync() => Run(async catalogue =>
    {
        memberPage = 0;
        await ReadMembers(catalogue);
    });

    public Task MembersAsync(int direction) => Run(async catalogue =>
    {
        memberPage = Math.Max(0, memberPage + direction);
        await ReadMembers(catalogue);
    });

    private async Task ReadGroups(IBinaryStore catalogue)
    {
        var page = await Task.Run(() => catalogue.Duplicates(query));
        Groups = page.Items.Select(item => new DuplicateGroupRow(item)).ToArray();
        moreGroups = page.HasNext;
        group = null;
        memberPage = 0;
        Notify(nameof(Groups), nameof(SelectedGroup), nameof(GroupPage));
        await ReadMembers(catalogue);
    }

    private async Task ReadMembers(IBinaryStore catalogue)
    {
        var page = group is { } active
            ? await Task.Run(() => catalogue.DuplicateMembers(active.Group.Key, memberPage))
            : new Page<DuplicateMember>([], false);
        Members = page.Items;
        SelectedMember = null;
        moreMembers = page.HasNext;
        Notify(nameof(Members), nameof(GroupDetails), nameof(MemberPage));
    }

    private async Task Run(Func<IBinaryStore, Task> action)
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
            Error = "The duplicate catalogue could not be read. Refresh the view and try again.";
        }
        finally
        {
            busy = false;
            Controls();
            Notify(nameof(Error));
        }
    }

    private void Controls() => Notify(nameof(Ready), nameof(NextGroups), nameof(PreviousGroups),
        nameof(NextMembers), nameof(PreviousMembers), nameof(CanInspect));

    private void Notify(params string[] names)
    {
        foreach (var name in names)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}

internal sealed record DuplicateGroupRow(DuplicateGroup Group)
{
    public string Label => $"{Group.Members:N0} paths · {Group.Present:N0} available · {Group.Key.Size:N0} bytes each";
    public override string ToString() => Label;
    public string Detail => $"{Group.Key.Hex[..12]}… · {Group.LogicalRedundantBytes:N0} logical redundant bytes";
}
