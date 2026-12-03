using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.InteropServices;

namespace MeowChan.Persistence;

internal static partial class RegularProfileFile
{
    // The managed Unix directory enumerator and File.GetAttributes can both stat a
    // symlink's target to report its type. The snapshot only needs the entry itself.
    internal static IEnumerable<string> EnumerateEntryPaths(string directory) =>
        OperatingSystem.IsWindows() ? Directory.EnumerateFileSystemEntries(directory) : EnumerateUnixEntryPaths(directory);

    internal static FileAttributes GetEntryAttributes(string path)
    {
        if (OperatingSystem.IsWindows()) return File.GetAttributes(path);
        if (UnixLStat(path, out FileStatus status) == 0)
            return (status.Mode & UnixSpecialFileMask) switch
            {
                0x4000 => FileAttributes.Directory,
                0xA000 => FileAttributes.ReparsePoint,
                _ => FileAttributes.Normal,
            };
        int error = Marshal.GetLastPInvokeError();
        throw error switch
        {
            ErrorNoSuchFile => new FileNotFoundException("The snapshot entry is missing.", path),
            20 /* ENOTDIR */ => new DirectoryNotFoundException($"A parent of '{path}' is not a directory."),
            ErrorPermissionDenied or ErrorAccessDenied => new UnauthorizedAccessException($"Cannot inspect snapshot entry '{path}'."),
            _ => new IOException($"Cannot inspect snapshot entry '{path}' (errno {error})."),
        };
    }

    internal static bool HasSqliteApplicationId(string path, int applicationId)
    {
        try
        {
            if ((GetEntryAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                return false;
            using FileStream file = OpenRead(path);
            return HasSqliteApplicationId(file, applicationId);
        }
        catch (FileNotFoundException) { return false; }
    }

    internal static bool HasSqliteApplicationId(FileStream file, int applicationId)
    {
        Span<byte> header = stackalloc byte[72];
        long offset = file.Position;
        try
        {
            file.Position = 0;
            return file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length
                && header.StartsWith("SQLite format 3\0"u8)
                && BinaryPrimitives.ReadInt32BigEndian(header[68..]) == applicationId;
        }
        finally { file.Position = offset; }
    }

    internal static (long Device, long Inode)? GetUnixLinkIdentity(string path) =>
        !OperatingSystem.IsWindows() && UnixLStat(path, out FileStatus status) == 0
            && (status.Mode & UnixSpecialFileMask) == 0xA000 && status.Ino != 0
            ? (status.Dev, status.Ino) : null;

    private static IEnumerable<string> EnumerateUnixEntryPaths(string directory)
    {
        IntPtr handle = UnixOpenDirectory(directory);
        if (handle == IntPtr.Zero)
            throw new IOException($"Could not open snapshot directory '{directory}' (errno {Marshal.GetLastPInvokeError()}).");
        try
        {
            int result;
            while ((result = UnixReadDirectory(handle, out UnixDirectoryEntry entry)) == 0)
            {
                string? name = entry.NameLength < 0 ? Marshal.PtrToStringUTF8(entry.Name)
                    : Marshal.PtrToStringUTF8(entry.Name, entry.NameLength);
                if (name is not (null or "." or "..")) yield return Path.Combine(directory, name);
            }
            if (result != -1) // The System.Native ABI returns -1 at end of stream, or errno on failure.
                throw new IOException($"Could not read snapshot directory '{directory}' (errno {result}).");
        }
        finally { _ = UnixCloseDirectory(handle); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnixDirectoryEntry
    {
        internal IntPtr Name;
        internal int NameLength;
        internal int InodeType;
    }

    [DllImport("System.Native", EntryPoint = "SystemNative_OpenDir", SetLastError = true)]
    [SuppressMessage("Globalization", "CA2101", Justification = "System.Native expects a UTF-8 path.")]
    private static extern IntPtr UnixOpenDirectory([MarshalAs(UnmanagedType.LPUTF8Str)] string path);

    [DllImport("System.Native", EntryPoint = "SystemNative_ReadDir")]
    private static extern int UnixReadDirectory(IntPtr directory, out UnixDirectoryEntry entry);

    [DllImport("System.Native", EntryPoint = "SystemNative_CloseDir")]
    private static extern int UnixCloseDirectory(IntPtr directory);
}
