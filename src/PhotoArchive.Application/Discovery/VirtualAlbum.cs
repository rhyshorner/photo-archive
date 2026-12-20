namespace PhotoArchive.Application.Discovery;

public sealed record VirtualAlbum(Guid Id, string Name, bool Archived = false, long Version = 0)
{
    public override string ToString() => Name + (Archived ? " (archived)" : "");
}
public sealed record AlbumPhoto(PhotoHit Photograph, long AddedRevision, bool Current);
