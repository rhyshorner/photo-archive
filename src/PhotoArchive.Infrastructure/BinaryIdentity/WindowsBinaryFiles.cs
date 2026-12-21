using System.Buffers;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using PhotoArchive.Application.BinaryIdentity;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Infrastructure.BinaryIdentity;

public sealed class WindowsBinaryFiles(WindowsArchiveFileSystem archives) : IBinaryFiles, IVisualFiles
{
    public IBinaryRead Open(RootEvidence root, string relativePath) => OpenVisual(root, relativePath);

    public IVisualRead OpenVisual(RootEvidence root, string relativePath)
    {
        var separator = relativePath.LastIndexOf('/');
        var parent = separator < 0 ? "" : relativePath[..separator];
        archives.InspectDirectory(root, parent);
        var path = ArchivePaths.Resolve(root.ObservedPath, relativePath);
        try
        {
            var handle = WindowsDirectoryHandles.OpenBinary(path);
            try
            {
                var reader = new ReadHandle(path, VolumeIdentity(root), handle);
                reader.Observe();
                return reader;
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

    internal static string VolumeIdentity(RootEvidence root)
    {
        var slash = root.Identity.LastIndexOf('/');
        return slash < 0 ? root.Identity : root.Identity[..slash];
    }

    private sealed class ReadHandle(string path, string volume, SafeFileHandle handle) : IVisualRead
    {
        private const int BufferSize = 128 * 1024;
        private FileStream? stream;

        public BinaryStamp Observe()
        {
            try
            {
                return Stamp(handle);
            }
            catch (Exception exception) when (WindowsArchiveFileSystem.IsReadFailure(exception))
            {
                throw WindowsArchiveFileSystem.Translate(exception);
            }
        }

        public bool StillBound()
        {
            try
            {
                using var current = WindowsDirectoryHandles.Open(path);
                return Stamp(current) == Stamp(handle);
            }
            catch (Exception exception) when (WindowsArchiveFileSystem.IsReadFailure(exception))
            {
                throw WindowsArchiveFileSystem.Translate(exception);
            }
        }

        private BinaryStamp Stamp(SafeFileHandle observed)
        {
            var info = WindowsDirectoryHandles.Information(observed);
            var attributes = (FileAttributes)info.Attributes;
            // Skip cloud recall placeholders as well as directory and reparse targets.
            const FileAttributes recall = (FileAttributes)(0x40000 | 0x400000);
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Offline | recall)) != 0 ||
                !string.Equals(WindowsArchiveFileSystem.ReadDosPath(observed), path, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArchiveReadException("UnsafeBinaryPath");
            }
            var id = WindowsDirectoryHandles.Identity(observed, info);
            if (id.Length == 0)
            {
                throw new ArchiveReadException("IdentityUnavailable");
            }
            return new BinaryStamp(volume + "/" + id, info.Size, DateTime.FromFileTimeUtc(info.Modified).Ticks,
                info.Created > 0 ? DateTime.FromFileTimeUtc(info.Created).Ticks : null, attributes, info.Links);
        }

        public async Task<BinaryDigest> CalculateAsync(CancellationToken cancellation)
        {
            stream ??= new FileStream(handle, FileAccess.Read, bufferSize: 1, isAsync: true);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
            long length = 0;
            try
            {
                while (await stream.ReadAsync(buffer.AsMemory(0, BufferSize), cancellation).ConfigureAwait(false) is var read && read > 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                    hash.AppendData(buffer, 0, read);
                    length += read;
                }
                cancellation.ThrowIfCancellationRequested();
                return new BinaryDigest(hash.GetHashAndReset(), length);
            }
            catch (Exception exception) when (WindowsArchiveFileSystem.IsReadFailure(exception))
            {
                throw WindowsArchiveFileSystem.Translate(exception);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        }

        public DecodedImage Decode(IImageDecoder decoder, CancellationToken cancellation)
        {
            stream ??= new FileStream(handle, FileAccess.Read, bufferSize: 1, isAsync: true);
            stream.Position = 0;
            try
            {
                return decoder.Decode(stream, cancellation);
            }
            catch (Exception exception) when (exception is not DecodeException && WindowsArchiveFileSystem.IsReadFailure(exception))
            {
                throw WindowsArchiveFileSystem.Translate(exception);
            }
        }

        public void Dispose()
        {
            stream?.Dispose();
            handle.Dispose();
        }
    }
}
