namespace PhotoArchive.Application.Discovery;

public enum CollectionKind { People, Places, Events, Albums }
public enum CollectionSort { Name, MostPhotographs, Newest }
public sealed record CollectionSummary(Guid Id, string Name, string? Description, long Count,
    long AwaitingReview, bool Confirmed, string? FirstDate, string? LastDate, PhotoHit? Cover, long? Face);
public sealed record CollectionPage(IReadOnlyList<CollectionSummary> Items, bool More);
public sealed record SuggestedGroup(long Run, string Id, long Faces, long Photographs, long Confirmed,
    long Rejected, long? Representative);
