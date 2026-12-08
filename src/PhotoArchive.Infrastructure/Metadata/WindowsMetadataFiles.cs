using Microsoft.Win32.SafeHandles;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Infrastructure.Metadata;

public sealed class WindowsMetadataFiles(WindowsArchiveFileSystem archives) : IMetadataFiles
{
    public MetadataInputs Observe(RootEvidence root, MetadataTarget target)
    {
        try
        {
            var separator = target.RelativePath.LastIndexOf('/');
            var parent = separator < 0 ? "" : target.RelativePath[..separator];
            var directory = archives.InspectDirectory(root, parent);
            var folder = ArchivePaths.Resolve(root.ObservedPath, parent);
            var imagePath = ArchivePaths.Resolve(root.ObservedPath, target.RelativePath);
            using var handle = WindowsDirectoryHandles.Open(imagePath);
            var image = Stamp(handle, imagePath, target.RelativePath);
            var comparison = directory.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            var basename = Path.GetFileNameWithoutExtension(target.FileName);
            var full = target.FileName + ".xmp";
            var shortName = basename + ".xmp";
            var candidates = new List<string>();
            var competingImage = false;
            var options = new EnumerationOptions { AttributesToSkip = 0, MatchCasing = MatchCasing.CaseInsensitive };
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder, basename + ".*", options)
                         .Concat(Directory.EnumerateFileSystemEntries(folder, full, options))
                         .Distinct(StringComparer.Ordinal))
            {
                var name = Path.GetFileName(entry);
                if (!ArchivePaths.SafeSegment(name))
                {
                    continue;
                }
                var extension = Path.GetExtension(name);
                var stem = Path.GetFileNameWithoutExtension(name);
                if (extension.Equals(".xmp", StringComparison.OrdinalIgnoreCase) &&
                    (stem.Equals(target.FileName, comparison) || stem.Equals(basename, comparison)))
                {
                    candidates.Add(name);
                    if (candidates.Count > 32)
                    {
                        throw new ArchiveReadException("CompanionLimit");
                    }
                }
                else if (!name.Equals(target.FileName, comparison) && stem.Equals(basename, comparison) &&
                    CandidateFormats.Recognize(new WorkDirectory("", ""), name,
                        new FileObservation(name, 0, null, DateTimeOffset.UnixEpoch, FileAttributes.Normal)) is not null)
                {
                    competingImage = true;
                }
            }
            var observations = new List<CompanionObservation>();
            foreach (var name in candidates.Order(StringComparer.Ordinal))
            {
                var path = ArchivePaths.Append(parent, name);
                var selected = name.Equals(full, StringComparison.OrdinalIgnoreCase) &&
                    Path.GetFileNameWithoutExtension(name).Equals(target.FileName, comparison);
                var ambiguous = candidates.Count > 1 || (!selected && competingImage);
                try
                {
                    var absolute = ArchivePaths.Resolve(root.ObservedPath, path);
                    using var companion = WindowsDirectoryHandles.Open(absolute);
                    var stamp = Stamp(companion, absolute, path);
                    observations.Add(new CompanionObservation(path, ambiguous ? CompanionBinding.Ambiguous :
                        selected ? CompanionBinding.FullName : CompanionBinding.UniqueBasename, stamp));
                }
                catch (ArchiveReadException exception) when (exception.Category is "UnsafeMetadataPath")
                {
                    observations.Add(new CompanionObservation(path, CompanionBinding.Unsafe, null));
                }
            }

            return new MetadataInputs(image, observations);
        }
        catch (Exception exception) when (WindowsArchiveFileSystem.IsReadFailure(exception))
        {
            throw WindowsArchiveFileSystem.Translate(exception);
        }
    }

    public IDisposable Pin(RootEvidence root, FileStamp image)
    {
        var absolute = ArchivePaths.Resolve(root.ObservedPath, image.Path);
        try
        {
            var handle = WindowsDirectoryHandles.OpenRead(absolute);
            try
            {
                if (Stamp(handle, absolute, image.Path) != image)
                {
                    throw new ArchiveReadException("ImageChanged");
                }
                return handle;
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }
        catch (Exception exception) when (WindowsArchiveFileSystem.IsReadFailure(exception))
        {
            throw WindowsArchiveFileSystem.Translate(exception);
        }
    }

    public ProviderRead ReadCompanion(RootEvidence root, CompanionObservation companion)
    {
        if (companion.Stamp is not { } stamp || stamp.Size > XmpReader.InputLimit)
        {
            return new ProviderRead([], "CompanionSizeLimit");
        }
        try
        {
            var absolute = ArchivePaths.Resolve(root.ObservedPath, companion.Path);
            using var handle = WindowsDirectoryHandles.OpenRead(absolute);
            if (Stamp(handle, absolute, stamp.Path) != stamp)
            {
                return new ProviderRead([], "CompanionChanged");
            }
            using var stream = new FileStream(handle, FileAccess.Read);
            return XmpReader.Read(stream);
        }
        catch (Exception exception) when (WindowsArchiveFileSystem.IsReadFailure(exception))
        {
            return new ProviderRead([], WindowsArchiveFileSystem.Translate(exception).Category);
        }
    }

    private static FileStamp Stamp(SafeFileHandle handle, string absolute, string relative)
    {
        var info = WindowsDirectoryHandles.Information(handle);
        var attributes = (FileAttributes)info.Attributes;
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0 ||
            !string.Equals(WindowsArchiveFileSystem.ReadDosPath(handle), absolute, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArchiveReadException("UnsafeMetadataPath");
        }
        var identity = WindowsDirectoryHandles.Identity(handle, info);
        if (identity.Length == 0)
        {
            throw new ArchiveReadException("IdentityUnavailable");
        }
        return new FileStamp(relative, identity, info.Size, DateTime.FromFileTimeUtc(info.Modified).Ticks,
            info.Created > 0 ? DateTime.FromFileTimeUtc(info.Created).Ticks : null, attributes);
    }
}
