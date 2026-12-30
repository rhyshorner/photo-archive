using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.VisualIdentity;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed record ComparisonPhoto(PhotoHit Photo, string? Folder, long Size, string? Binary,
    VisualStatus Status, ulong? Perceptual, int? Width, int? Height, string? PhysicalIdentity);

public sealed partial class SqliteCatalogue
{
    public ComparisonPhoto Comparison(Guid id)
    {
        using var connection = Open();
        using var query = Command(connection, $"""
            SELECT {EventPhotoColumns},s.bound_path,i.size,({BinaryStatusSql}),b.digest,
                ({VisualStatusSql}),v.perceptual,v.width,v.height,b.physical_identity,v.physical_identity
            FROM occurrences i JOIN sources s ON s.id=i.source_id
            LEFT JOIN metadata_current m ON m.occurrence_id=i.id
            LEFT JOIN binary_current p ON p.occurrence_id=i.id LEFT JOIN binary_attempts b ON b.id=p.attempt_id
            LEFT JOIN visual_current c ON c.occurrence_id=i.id LEFT JOIN visual_runs v ON v.id=c.run_id
            WHERE i.id=@id
            """, ("id", Id(id)), ("visualProtocol", VisualPolicy.Key));
        using var row = query.ExecuteReader();
        if (!row.Read()) throw new InventoryPolicyException("Photograph no longer available.");
        var photo = ReadEventPhoto(row);
        var present = photo.Availability == FileAvailability.Present;
        var verified = present && row.GetInt32(12) == 1;
        var status = (VisualStatus)row.GetInt32(14);
        var visual = present && status == VisualStatus.Complete;
        var physical = verified ? Text(row, 18) : null;
        if (visual && physical is not null && Text(row, 19) != physical)
            throw new InventoryPolicyException("File identity changed. Check the source and reprocess.");
        return new(photo, photo.Availability == FileAvailability.PreviousBinding ? null : row.GetString(10),
            row.GetInt64(11), verified ? Hex(row, 13) : null, status, visual ? ReadPerceptual(row, 15) : null,
            visual ? row.GetInt32(16) : null, visual ? row.GetInt32(17) : null, physical ?? (visual ? Text(row, 19) : null));
    }
}
