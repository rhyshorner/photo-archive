using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;

namespace PhotoArchive.Application.Management;

public sealed record ReviewedDescription(Guid Photograph, long Revision, long Version, string? Title, string? Description,
    string[] Keywords, string Provenance, DateTimeOffset ReviewedAt, bool Rejected = false, string? Rights = null, string? Headline = null, string[]? Creators = null, string? Credit = null);

[Flags]
public enum PortableFields
{
    None = 0, Title = 1, Description = 2, Keywords = 4, Rights = 8, Headline = 16, Creators = 32, Credit = 64,
    All = Title | Description | Keywords | Rights | Headline | Creators | Credit
}

public enum ArchiveOperationKind { Sidecar, Copy, EmbeddedJpegCopy, EmbeddedJpegReplace, Relocate }
public enum ArchiveOperationState { Draft, Approved, Running, Attention, Complete, RolledBack, Restoring, Dismissed }
public enum ArchiveOperationBoundary { StageWritten, StageReady, FileRenamed, OriginalWritten, OriginalWriteIntent }
public sealed record OperationRoot(string Path, RootEvidence Evidence);
public sealed record OperationFile(FileStamp Source, string Digest, string? Destination);
public sealed record EmbeddedJpegPayload(string Packet, string OutputDigest, long? OutputSize = null, bool Resized = false);
public sealed record RelocationEvidence(string OriginalKey, string DestinationKey, string OriginalDirectory, string DestinationDirectory,
    Guid? DestinationSource = null, int? DestinationBinding = null);
public sealed record ArchiveOperationPlan(Guid Id, ArchiveOperationKind Kind, Guid Photograph, long Revision, Guid Source,
    int Binding, OperationRoot Original, OperationRoot Destination, OperationRoot Backup, IReadOnlyList<OperationFile> Files,
    string? SidecarPath, string? SidecarXml, string? SidecarDigest, long? ReviewVersion, IReadOnlyList<string> PublishedPeople,
    IReadOnlyList<string> PublishedEvents, DateTimeOffset CreatedAt, string? MetadataKey = null, string? RetainedSidecarPath = null, EmbeddedJpegPayload? EmbeddedJpeg = null, PortableFields Fields = PortableFields.All, PortableFields ReplaceFields = PortableFields.None, RelocationEvidence? Relocation = null);
public sealed record ArchiveOperationRecord(ArchiveOperationPlan Plan, ArchiveOperationState State, string? Issue);
public sealed record ArchiveOperationStep(int Index, string Role, string Destination, string Digest, string? StagingPath, bool Complete, string? StagingIdentity = null);

public sealed record OrganisationRule(string FolderTemplate, string FileTemplate)
{
    public string Destination(string file, string? captureDate)
    {
        var date = captureDate is { Length: >= 10 } && DateOnly.TryParseExact(captureDate[..10], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsed) ? parsed : (DateOnly?)null;
        var year = date?.Year.ToString("0000") ?? "Unknown-year";
        var month = date?.Month.ToString("00") ?? "Unknown-month";
        var stem = Path.GetFileNameWithoutExtension(file); var extension = Path.GetExtension(file);
        string Expand(string template) => template.Replace("{year}", year, StringComparison.Ordinal).Replace("{month}", month, StringComparison.Ordinal)
            .Replace("{date}", date?.ToString("yyyy-MM-dd") ?? "Unknown-date", StringComparison.Ordinal).Replace("{name}", stem, StringComparison.Ordinal).Replace("{ext}", extension, StringComparison.Ordinal);
        var folder = Expand(FolderTemplate.Trim()); var name = Expand(FileTemplate.Trim());
        if (name.Length == 0 || name.Contains('{') || name.Contains('}') || folder.Contains('{') || folder.Contains('}') ||
            !Safe(name) || !string.Equals(Path.GetExtension(name), extension, StringComparison.OrdinalIgnoreCase) ||
            folder.Length > 0 && !folder.Split('/').All(Safe)) throw new InventoryPolicyException("Use safe relative folders and retain the original file extension.");
        return ArchivePaths.Append(folder, name);
    }

    private static bool Safe(string segment)
    {
        var device = segment.Split('.')[0].ToUpperInvariant();
        return ArchivePaths.SafeSegment(segment) && segment.Length <= 200 && device is not ("CON" or "PRN" or "AUX" or "NUL") &&
            !(device.Length == 4 && (device.StartsWith("COM", StringComparison.Ordinal) || device.StartsWith("LPT", StringComparison.Ordinal)) && char.IsDigit(device[3]));
    }
}
