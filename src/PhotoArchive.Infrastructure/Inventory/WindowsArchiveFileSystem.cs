using System.ComponentModel;
using Microsoft.Win32.SafeHandles;
using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed class WindowsArchiveFileSystem : IArchiveFileSystem
{
    public SourceProbe Probe(string rootPath)
    {
        try
        {
            var root = ArchivePaths.NormalizeRoot(rootPath);
            CheckAncestors(root);
            using var handle = WindowsDirectoryHandles.Open(root);
            var info = ReadDirectory(handle);
            var drive = root.StartsWith(@"\\", StringComparison.Ordinal)
                ? DriveType.Network
                : new DriveInfo(Path.GetPathRoot(root)!).DriveType;
            var expected = drive == DriveType.Network ? WindowsDirectoryHandles.NetworkPath(root) : root;
            var resolved = ReadDosPath(handle);
            if (resolved is null || expected is null ||
                !string.Equals(Path.TrimEndingDirectorySeparator(expected), resolved, StringComparison.OrdinalIgnoreCase))
            {
                return new SourceProbe(SourceAvailability.ReviewRequired, null, "RedirectedOrUnresolvedRoot");
            }

            var fileIdentity = WindowsDirectoryHandles.Identity(handle, info);
            var volume = drive == DriveType.Network ? Path.GetPathRoot(resolved)?.ToUpperInvariant() : VolumeGuid(handle);
            if (fileIdentity.Length == 0 || string.IsNullOrEmpty(volume))
            {
                return new SourceProbe(SourceAvailability.ReviewRequired, null, "IdentityUnavailable");
            }

            var kind = drive switch
            {
                DriveType.Fixed => SourceKind.Fixed,
                DriveType.Removable => SourceKind.Removable,
                DriveType.Network => SourceKind.Network,
                _ => SourceKind.Other
            };
            var (filesystem, capabilities) = WindowsDirectoryHandles.VolumeDetails(handle);
            return new SourceProbe(SourceAvailability.Available,
                new RootEvidence(volume + "/" + fileIdentity, resolved, kind, filesystem, capabilities,
                    WindowsDirectoryHandles.CaseSensitive(handle)));
        }
        catch (Exception exception) when (IsReadFailure(exception))
        {
            var error = Translate(exception);
            var status = error.Category switch
            {
                "ReparsePoint" or "UnsafePath" or "RedirectedDirectory" => SourceAvailability.ReviewRequired,
                "EntryUnavailable" or "StorageUnavailable" => SourceAvailability.Offline,
                _ => SourceAvailability.Inaccessible
            };
            return new SourceProbe(status, null, error.Category);
        }
    }

    public DirectoryStamp InspectDirectory(RootEvidence root, string relativePath)
    {
        try
        {
            var path = ArchivePaths.Resolve(root.ObservedPath, relativePath);
            CheckAncestors(path);
            using var directory = WindowsDirectoryHandles.Open(path);
            var info = ReadDirectory(directory);
            if (!string.Equals(path, ReadDosPath(directory), StringComparison.OrdinalIgnoreCase))
            {
                throw new ArchiveReadException("RedirectedDirectory");
            }

            var id = WindowsDirectoryHandles.Identity(directory, info);
            if (id.Length == 0)
            {
                throw new ArchiveReadException("IdentityUnavailable");
            }

            return new DirectoryStamp(id, info.Modified, WindowsDirectoryHandles.CaseSensitive(directory));
        }
        catch (Exception exception) when (IsReadFailure(exception))
        {
            throw Translate(exception);
        }
    }

    public IEnumerable<FileSystemEntry> Enumerate(RootEvidence root, string relativePath)
    {
        InspectDirectory(root, relativePath);
        var path = ArchivePaths.Resolve(root.ObservedPath, relativePath);
        using var entries = OpenEnumerator(path);
        while (Advance(entries))
        {
            yield return Describe(entries.Current);
        }
    }

    private static IEnumerator<FileSystemInfo> OpenEnumerator(string path)
    {
        try
        {
            return new DirectoryInfo(path).EnumerateFileSystemInfos("*", new EnumerationOptions
            {
                AttributesToSkip = 0, IgnoreInaccessible = false, BufferSize = 16 * 1024
            }).GetEnumerator();
        }
        catch (Exception exception) when (IsReadFailure(exception))
        {
            throw Translate(exception);
        }
    }

    private static bool Advance(IEnumerator<FileSystemInfo> entries)
    {
        try
        {
            return entries.MoveNext();
        }
        catch (Exception exception) when (IsReadFailure(exception))
        {
            throw Translate(exception);
        }
    }

    private static FileSystemEntry Describe(FileSystemInfo entry)
    {
        try
        {
            if (!ArchivePaths.SafeSegment(entry.Name))
            {
                return new FileSystemEntry(EntryKind.Error, entry.Name, Error: "UnsafePath");
            }

            var attributes = entry.Attributes;
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                return new FileSystemEntry(EntryKind.Skipped, entry.Name, Error: "ReparsePoint");
            }

            if ((attributes & FileAttributes.Directory) != 0)
            {
                return new FileSystemEntry(EntryKind.Directory, entry.Name);
            }

            if (entry is not FileInfo file)
            {
                return new FileSystemEntry(EntryKind.Error, entry.Name, Error: "EntryChanged");
            }

            file.Refresh();
            if (!file.Exists)
            {
                return new FileSystemEntry(EntryKind.Error, entry.Name, Error: "EntryUnavailable");
            }

            attributes = file.Attributes;
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                return new FileSystemEntry(EntryKind.Skipped, entry.Name, Error: "ReparsePoint");
            }

            var created = file.CreationTimeUtc;
            return new FileSystemEntry(EntryKind.File, entry.Name, new FileObservation(entry.Name, file.Length,
                created <= DateTime.FromFileTimeUtc(0) ? null : created, file.LastWriteTimeUtc, attributes));
        }
        catch (Exception exception) when (IsReadFailure(exception))
        {
            return new FileSystemEntry(EntryKind.Error, entry.Name, Error: Translate(exception).Category);
        }
    }

    private static void CheckAncestors(string path)
    {
        for (DirectoryInfo? directory = new(path); directory is not null; directory = directory.Parent)
        {
            if ((File.GetAttributes(directory.FullName) & FileAttributes.ReparsePoint) != 0)
            {
                throw new ArchiveReadException("ReparsePoint");
            }
        }
    }

    private static WindowsDirectoryHandles.FileInformation ReadDirectory(SafeFileHandle handle)
    {
        var info = WindowsDirectoryHandles.Information(handle);
        var attributes = (FileAttributes)info.Attributes;
        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new ArchiveReadException("ReparsePoint");
        }

        return (attributes & FileAttributes.Directory) != 0 ? info : throw new ArchiveReadException("EntryUnavailable");
    }

    internal static string? ReadDosPath(SafeFileHandle handle)
    {
        var path = WindowsDirectoryHandles.FinalPath(handle, 0);
        if (path is null)
        {
            return null;
        }

        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            return Path.TrimEndingDirectorySeparator(@"\\" + path[8..]);
        }

        return path.StartsWith(@"\\?\", StringComparison.Ordinal) && path.Length >= 7 && path[5] == ':'
            ? Path.TrimEndingDirectorySeparator(path[4..])
            : null;
    }

    private static string? VolumeGuid(SafeFileHandle handle)
    {
        var path = WindowsDirectoryHandles.FinalPath(handle, 1);
        var closing = path?.IndexOf('}') ?? -1;
        return closing >= 0 && path!.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase)
            ? path[..(closing + 1)].ToUpperInvariant()
            : null;
    }

    internal static bool IsReadFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or Win32Exception or InventoryPolicyException or ArgumentException;

    internal static ArchiveReadException Translate(Exception exception)
    {
        if (exception is ArchiveReadException known)
        {
            return known;
        }

        var code = exception is Win32Exception native ? native.NativeErrorCode : exception.HResult & 0xffff;
        return code switch
        {
            2 or 3 or 15 => new ArchiveReadException("EntryUnavailable"),
            5 => new ArchiveReadException("AccessDenied"),
            21 or 53 or 64 or 67 or 1167 => new ArchiveReadException("StorageUnavailable", true),
            32 or 33 or 121 or 1237 => new ArchiveReadException("TransientRead", true),
            206 => new ArchiveReadException("PathTooLong"),
            _ => new ArchiveReadException("ReadFailure")
        };
    }
}
