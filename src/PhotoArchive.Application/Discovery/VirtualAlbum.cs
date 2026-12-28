namespace PhotoArchive.Application.Discovery;

public sealed record VirtualAlbum(Guid Id, string Name, bool Archived = false, long Version = 0, string? Description = null)
{
    public override string ToString() => Name + (Archived ? " (archived)" : "");
}
public sealed record AlbumPhoto(PhotoHit Photograph, long AddedRevision, bool Current);
