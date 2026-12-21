using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PhotoArchive.Infrastructure.Inventory;

internal static class WindowsDirectoryHandles
{
    private const uint ReadAttributes = 0x80;
    private const uint ShareAll = 7;
    private const uint OpenExisting = 3;
    private const uint OpenDirectory = 0x02000000;
    private const uint OpenReparsePoint = 0x00200000;
    private const int FileIdInfo = 18;
    private const int FileCaseSensitiveInfo = 23;

    internal static SafeFileHandle Open(string path) => Open(path, ReadAttributes, ShareAll);

    internal static SafeFileHandle OpenRead(string path) => Open(path, 0x80000000, 1);
    internal static SafeFileHandle OpenBinary(string path) => Open(path, 0x80000000, 1, 0x40000000 | 0x08000000);
    internal static SafeFileHandle PinDirectory(string path) => Open(path, ReadAttributes, 3);
    internal static SafeFileHandle OpenForPublication(string path) => Open(path, 0x80010000, 1);
    internal static SafeFileHandle OpenForRelocation(string path) => Open(path, 0x80010100, 1);

    internal static void RestoreCreationTime(SafeFileHandle handle, long fileTime)
    {
        if (!SetFileTime(handle, ref fileTime, IntPtr.Zero, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    internal static SafeFileHandle OpenForPacketUpdate(string path) => Open(path, 0xC0000000, 0, 0x80000000);

    internal static bool HasOnlyDefaultStream(SafeFileHandle handle)
    {
        var buffer = Marshal.AllocHGlobal(65536);
        try
        {
            if (!ReadStreams(handle, 7, buffer, 65536)) return false;
            var nameLength = Marshal.ReadInt32(buffer, 4);
            return Marshal.ReadInt32(buffer) == 0 && nameLength == 14 &&
                Marshal.PtrToStringUni(IntPtr.Add(buffer, 24), nameLength / 2) == "::$DATA";
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    // FILE_RENAME_INFO, Windows x64 layout. Rename the verified open file, with replacement disabled.
    internal static void PublishNewFile(SafeFileHandle handle, string destination)
    {
        if (IntPtr.Size != 8) throw new PlatformNotSupportedException("Archive publication requires Windows x64.");
        var name = Encoding.Unicode.GetBytes(destination);
        var size = 22 + name.Length;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.WriteInt64(buffer, 0, 0);
            Marshal.WriteIntPtr(buffer, 8, IntPtr.Zero);
            Marshal.WriteInt32(buffer, 16, name.Length);
            Marshal.Copy(name, 0, IntPtr.Add(buffer, 20), name.Length);
            Marshal.WriteInt16(buffer, 20 + name.Length, 0);
            if (!SetFileInformationByHandle(handle, 3, buffer, (uint)size)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static SafeFileHandle Open(string path, uint access, uint share, uint extraFlags = 0)
    {
        var extended = path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
        var handle = CreateFile(extended, access, share, 0, OpenExisting, OpenDirectory | OpenReparsePoint | extraFlags, 0);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error);
        }

        return handle;
    }

    internal static FileInformation Information(SafeFileHandle handle) =>
        GetFileInformationByHandle(handle, out var info)
            ? info
            : throw new Win32Exception(Marshal.GetLastWin32Error());

    internal static string Identity(SafeFileHandle handle, FileInformation info)
    {
        if (ReadFileId(handle, FileIdInfo, out var id, (uint)Marshal.SizeOf<ExtendedFileId>()))
        {
            return id.Low == 0 && id.High == 0
                ? ""
                : FormattableString.Invariant($"ex:{id.Volume:X16}:{id.High:X16}{id.Low:X16}");
        }

        return info.IndexHigh == 0 && info.IndexLow == 0
            ? ""
            : FormattableString.Invariant($"legacy:{info.Volume:X8}:{info.IndexHigh:X8}{info.IndexLow:X8}");
    }

    // Unknown per-directory semantics retain exact spelling to avoid collapsing distinct files.
    internal static bool CaseSensitive(SafeFileHandle handle) =>
        !ReadCaseFlags(handle, FileCaseSensitiveInfo, out var flags, sizeof(uint)) || (flags & 1) != 0;

    internal static string? FinalPath(SafeFileHandle handle, uint flags)
    {
        var buffer = new StringBuilder(512);
        var length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, flags);
        if (length >= buffer.Capacity && length < 32768)
        {
            buffer.EnsureCapacity((int)length + 1);
            length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, flags);
        }

        return length == 0 || length >= buffer.Capacity ? null : buffer.ToString();
    }

    internal static string? NetworkPath(string drivePath)
    {
        if (drivePath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return drivePath;
        }

        var path = new StringBuilder(32768);
        var length = path.Capacity;
        return WNetGetConnection(drivePath[..2], path, ref length) == 0
            ? Path.Combine(path.ToString(), drivePath[3..])
            : null;
    }

    internal static (string FileSystem, string Capabilities) VolumeDetails(SafeFileHandle handle)
    {
        var filesystem = new StringBuilder(64);
        return GetVolumeInformationByHandle(handle, null, 0, out _, out var max, out var flags,
                filesystem, (uint)filesystem.Capacity)
            ? (filesystem.ToString(), FormattableString.Invariant($"flags=0x{flags:X8}, max component={max}"))
            : ("Unknown", "Unavailable");
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FileInformation
    {
        public uint Attributes;
        public uint CreatedLow;
        public uint CreatedHigh;
        public uint AccessedLow;
        public uint AccessedHigh;
        public uint ModifiedLow;
        public uint ModifiedHigh;
        public uint Volume;
        public uint SizeHigh;
        public uint SizeLow;
        public uint Links;
        public uint IndexHigh;
        public uint IndexLow;

        public readonly long Modified => ((long)ModifiedHigh << 32) | ModifiedLow;
        public readonly long Created => ((long)CreatedHigh << 32) | CreatedLow;
        public readonly long Size => ((long)SizeHigh << 32) | SizeLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedFileId
    {
        public ulong Volume;
        public ulong Low;
        public ulong High;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileTime(SafeFileHandle handle, ref long creation, nint accessed, nint modified);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass, nint information, uint size);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    private static extern bool ReadFileId(SafeFileHandle handle, int kind, out ExtendedFileId id, uint size);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    private static extern bool ReadCaseFlags(SafeFileHandle handle, int kind, out uint flags, uint size);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    private static extern bool ReadStreams(SafeFileHandle handle, int kind, nint buffer, uint size);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint size, uint flags);

    [DllImport("kernel32.dll", EntryPoint = "GetVolumeInformationByHandleW", CharSet = CharSet.Unicode)]
    private static extern bool GetVolumeInformationByHandle(SafeFileHandle handle, StringBuilder? volumeName,
        uint volumeNameSize, out uint serial, out uint maximumComponent, out uint fileSystemFlags,
        StringBuilder filesystemName, uint filesystemNameSize);

    [DllImport("mpr.dll", EntryPoint = "WNetGetConnectionW", CharSet = CharSet.Unicode)]
    private static extern int WNetGetConnection(string local, StringBuilder remote, ref int length);
}
