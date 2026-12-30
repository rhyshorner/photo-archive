using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class SqliteCatalogue
{
    private const string AlbumTables = """
        CREATE TABLE virtual_albums(id TEXT PRIMARY KEY,name TEXT NOT NULL,archived INTEGER NOT NULL,version INTEGER NOT NULL);
        CREATE TABLE album_members(album_id TEXT NOT NULL REFERENCES virtual_albums(id),occurrence TEXT NOT NULL REFERENCES occurrences(id),
            revision INTEGER NOT NULL,binding INTEGER NOT NULL,added_at INTEGER NOT NULL,PRIMARY KEY(album_id,occurrence));
        CREATE INDEX album_photo ON album_members(occurrence,album_id);
        """;
    public IReadOnlyList<VirtualAlbum> Albums(bool archived = false, int offset = 0)
    {
        using var c = Open(); using var q = Command(c, "SELECT id,name,archived,version,description FROM virtual_albums WHERE archived=0 OR @archived=1 ORDER BY name COLLATE NOCASE,id LIMIT 200 OFFSET @offset", ("archived", archived), ("offset", Math.Max(0, offset)));
        using var r = q.ExecuteReader(); var result = new List<VirtualAlbum>(); while (r.Read()) result.Add(ReadAlbum(r)); return result;
    }
    private static VirtualAlbum ReadAlbum(Microsoft.Data.Sqlite.SqliteDataReader r) =>
        new(Guid.Parse(r.GetString(0)), r.GetString(1), r.GetBoolean(2), r.GetInt64(3), Text(r, 4));

    public VirtualAlbum? AlbumById(Guid id)
    {
        using var c = Open();
        using var q = Command(c, "SELECT id,name,archived,version,description FROM virtual_albums WHERE id=@id", ("id", Id(id)));
        using var reader = q.ExecuteReader();
        return reader.Read() ? ReadAlbum(reader) : null;
    }

    public VirtualAlbum SaveAlbum(VirtualAlbum item) => Write(t =>
    {
        var name = item.Name.Trim(); if (item.Id == Guid.Empty || name.Length is < 1 or > 200 || name.Any(char.IsControl)) throw new InventoryPolicyException("Enter an album name.");
        var description = string.IsNullOrWhiteSpace(item.Description) ? null : item.Description.Trim();
        if (description?.Length > 2000) throw new InventoryPolicyException("Use up to 2,000 characters for the album description.");
        using var q = Command(t, item.Version == 0
            ? "INSERT OR IGNORE INTO virtual_albums(id,name,archived,version,description) VALUES(@id,@name,@archived,1,@description)"
            : "UPDATE virtual_albums SET name=@name,description=@description,archived=@archived,version=version+1 WHERE id=@id AND version=@version",
            ("id", Id(item.Id)), ("name", name), ("description", description), ("archived", item.Archived), ("version", item.Version));
        if (q.ExecuteNonQuery() != 1) throw new InventoryPolicyException("Album changed. Refresh before editing.");
        return item with { Name = name, Description = description, Version = item.Version + 1 };
    });
    public void AddToAlbum(Guid album, IReadOnlyList<PhotoHit> photos, long? version = null) => Write(t =>
    {
        if (photos.Count is < 1 or > 100 || photos.Select(p => p.Id).Distinct().Count() != photos.Count) throw new InventoryPolicyException("Select up to 100 distinct photographs.");
        using var verify = Command(t, "SELECT 1 FROM virtual_albums WHERE id=@id AND archived=0 AND (@version IS NULL OR version=@version)", ("version", version), ("id", Id(album)));
        if (verify.ExecuteScalar() is null) throw new InventoryPolicyException("Choose an active album.");
        foreach (var photo in photos)
        {
            using var q = Command(t, """
                INSERT INTO album_members(album_id,occurrence,revision,binding,added_at)
                SELECT @album,i.id,i.revision,i.binding,@now FROM occurrences i JOIN sources s ON s.id=i.source_id WHERE i.id=@id AND i.revision=@revision AND i.binding=s.binding AND i.last_job>=s.authoritative_job
                ON CONFLICT(album_id,occurrence) DO UPDATE SET revision=excluded.revision,binding=excluded.binding,added_at=excluded.added_at
                """, ("album", Id(album)), ("id", Id(photo.Id)), ("revision", photo.Revision), ("now", Now()));
            if (q.ExecuteNonQuery() != 1) throw new InventoryPolicyException("A photograph changed. Refresh before adding the selection.");
        }
        return true;
    });
    public void RemoveCurrentAlbumPhotos(VirtualAlbum album, IReadOnlyList<PhotoHit> photos) => Write(t =>
    {
        if (photos.Count is < 1 or > 100) throw new InventoryPolicyException("Select 1 to 100 photographs.");
        foreach (var photo in photos)
        {
            using var q = Command(t, """
                DELETE FROM album_members WHERE album_id=@album AND occurrence=@photo AND revision=@revision
                AND EXISTS(SELECT 1 FROM virtual_albums WHERE id=@album AND archived=0 AND version=@version)
                AND EXISTS(SELECT 1 FROM occurrences i JOIN sources s ON s.id=i.source_id
                    WHERE i.id=@photo AND i.revision=@revision AND i.binding=album_members.binding
                    AND i.binding=s.binding AND i.last_job>=s.authoritative_job)
                """, ("album", Id(album.Id)), ("version", album.Version), ("photo", Id(photo.Id)), ("revision", photo.Revision));
            if (q.ExecuteNonQuery() != 1) throw new InventoryPolicyException("Album or selection changed. Refresh and try again.");
        }
        return true;
    });

    public void RemoveFromAlbum(Guid album, IReadOnlyList<Guid> photos) => Write(t =>
    {
        if (photos.Count > 100) throw new InventoryPolicyException("Select up to 100 photographs.");
        foreach (var id in photos) { using var q = Command(t, "DELETE FROM album_members WHERE album_id=@album AND occurrence=@id", ("album", Id(album)), ("id", Id(id))); q.ExecuteNonQuery(); }
        return true;
    });
    public IReadOnlyList<AlbumPhoto> AlbumPhotos(Guid album, int offset = 0)
    {
        using var c = Open(); using var q = Command(c, $"""
            SELECT {EventPhotoColumns},am.revision,am.revision=i.revision AND am.binding=i.binding AND i.binding=s.binding AND i.last_job>=s.authoritative_job
            FROM album_members am JOIN occurrences i ON i.id=am.occurrence JOIN sources s ON s.id=i.source_id LEFT JOIN metadata_current m ON m.occurrence_id=i.id
            WHERE am.album_id=@album ORDER BY i.row_id LIMIT 100 OFFSET @offset
            """, ("album", Id(album)), ("offset", Math.Max(0, offset))); using var r = q.ExecuteReader(); var result = new List<AlbumPhoto>();
        while (r.Read()) result.Add(new(ReadEventPhoto(r), r.GetInt64(10), r.GetBoolean(11))); return result;
    }
}
