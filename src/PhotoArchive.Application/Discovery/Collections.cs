namespace PhotoArchive.Application.Discovery;

public enum CollectionKind { People, Places, Events, Albums }
public enum CollectionSort { Name, MostPhotographs, Newest }
public sealed record CollectionSummary(Guid Id, string Name, string? Description, long Count,
    long AwaitingReview, bool Confirmed, string? FirstDate, string? LastDate, PhotoHit? Cover, long? Face,
    PhotoArchive.Application.Faces.PersonCover? CustomCover = null);
public sealed record CollectionPage(IReadOnlyList<CollectionSummary> Items, bool More, long Total = 0);
public enum ReviewFilter { AwaitingReview, Reviewed, All }
public sealed record SuggestedGroup(long Run, string Id, long Faces, long Photographs, long Confirmed,
    long Rejected, long? Representative, string? AssignedName = null)
{
    public long Remaining => Faces - Confirmed - Rejected;
    public string Status => Remaining == 0 ? "Review complete" : Remaining == Faces ? "Awaiting review" : "Partially reviewed";
}
public sealed record PeopleQueue(long Named, long Suggested, long Outstanding, long Matching,
    IReadOnlyList<SuggestedGroup> Groups);
