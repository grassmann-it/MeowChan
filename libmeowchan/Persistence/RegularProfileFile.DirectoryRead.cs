using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Persistence;

internal static partial class RegularProfileFile
{
    internal static SafeFileHandle OpenReadDirectory(string path)
    {
        // The configured profile path can be an alias. Resolve it once, then use only relative opens.
        SafeFileHandle handle = ProfileDirectoryIdentity.OpenDirectory(Path.GetFullPath(path));
        try
        {
            if (handle.IsInvalid || !IsReadDirectory(handle))
                throw new IOException("The profile directory could not be opened.");
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    internal static SafeFileHandle OpenReadDirectoryRelative(SafeFileHandle parent, string name)
    {
        SafeFileHandle handle = OpenReadEntryRelative(parent, name, out bool isDirectory);
        if (isDirectory) return handle;
        handle.Dispose();
        throw new IOException("An ordinary profile directory was expected.");
    }

    internal static SafeFileHandle OpenReadEntryRelative(SafeFileHandle parent, string name, out bool isDirectory)
    {
        RequireRelativeName(name);
        bool windows = OperatingSystem.IsWindows();
        SafeFileHandle handle = windows
            ? OpenWindowsRelative(parent, name, allowRecall: true, forRename: false, pinName: false, forDelete: false, requireFile: false)
            : OpenUnixRelative(parent, name);
        try
        {
            isDirectory = IsReadDirectory(handle);
            if (!isDirectory && !windows) LockUnixRead(handle);
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    // Classify the opened object. A reparse point or a special file is never a readable entry.
    private static bool IsReadDirectory(SafeFileHandle handle)
    {
        if (OperatingSystem.IsWindows())
        {
            if (WindowsGetFileType(handle) == 1
                && WindowsGetAttributeTag(handle, 9 /* FileAttributeTagInfo */, out WindowsAttributeTag tag,
                    (uint)Marshal.SizeOf<WindowsAttributeTag>())
                && (tag.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) == 0)
                return (tag.Attributes & FileAttributes.Directory) != 0;
        }
        else if (UnixFStat(handle, out FileStatus status) == 0)
        {
            int kind = status.Mode & UnixSpecialFileMask;
            if (kind == 0x4000 /* S_IFDIR */) return true;
            if (kind == UnixRegularFileMode) return false;
        }
        throw new IOException("The profile entry is neither a regular file nor an ordinary directory.");
    }

    internal static IEnumerable<string> EnumerateReadDirectoryNames(SafeFileHandle directory) =>
        OperatingSystem.IsWindows() ? EnumerateWindowsNames(directory) : EnumerateUnixNames(directory);

    private static IEnumerable<string> EnumerateUnixNames(SafeFileHandle directory)
    {
        // fdopendir takes ownership. Open a separate descriptor relative to the held directory.
        bool macOS = OperatingSystem.IsMacOS();
        bool arm64 = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
        int directoryFlag = macOS ? 0x100000 : (arm64 ? 0x4000 : 0x10000); // O_DIRECTORY
        using SafeFileHandle listing = OpenUnixRelative(directory, ".", directoryFlag);
        int descriptor = listing.DangerousGetHandle().ToInt32();
        IntPtr stream = macOS && !arm64 ? OpenDirectoryStreamInode64(descriptor) : OpenDirectoryStream(descriptor);
        if (stream == IntPtr.Zero) throw new IOException("The profile directory could not be enumerated.");
        listing.SetHandleAsInvalid();
        try
        {
            int result;
            while ((result = ReadDirectoryStream(stream, out DirectoryEntry entry)) == 0)
            {
                string? name = entry.NameLength < 0 ? Marshal.PtrToStringUTF8(entry.Name)
                    : Marshal.PtrToStringUTF8(entry.Name, entry.NameLength);
                if (string.IsNullOrEmpty(name)) throw new IOException("The profile directory returned an invalid name.");
                if (name is not ("." or "..")) yield return name;
            }
            if (result != -1) throw new IOException("The profile directory could not be read.");
        }
        finally { _ = CloseDirectoryStream(stream); }
    }

    private static IEnumerable<string> EnumerateWindowsNames(SafeFileHandle directory)
    {
        byte[] buffer = new byte[1024];
        bool restart = true;
        while (true)
        {
            int status = NtQueryDirectoryFile(directory, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out IoStatusBlock info,
                buffer, (uint)buffer.Length, 12 /* FileNamesInformation */, true, IntPtr.Zero, restart);
            if (status == unchecked((int)0x80000006) /* STATUS_NO_MORE_FILES */
                || restart && status == unchecked((int)0xC000000F) /* STATUS_NO_SUCH_FILE */)
                yield break;
            if (status != 0) throw WindowsOpenError(unchecked((int)RtlNtStatusToDosError(status)));
            restart = false;

            const int headerSize = 12;
            long written = info.Information.ToInt64();
            int length = BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(8, 4));
            if (written < headerSize || written > buffer.Length || length <= 0 || length > written - headerSize || (length & 1) != 0)
                throw new IOException("The profile directory returned an invalid name.");
            string name = Encoding.Unicode.GetString(buffer, headerSize, length);
            if (name is not ("." or "..")) yield return name;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DirectoryEntry
    {
        internal IntPtr Name;
        internal int NameLength, InodeType;
    }

    [DllImport("libc", EntryPoint = "fdopendir", SetLastError = true)]
    private static extern IntPtr OpenDirectoryStream(int descriptor);

    // Intel Darwin's fdopendir must use the inode64 layout also used by SystemNative_ReadDir.
    [DllImport("libc", EntryPoint = "fdopendir$INODE64", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr OpenDirectoryStreamInode64(int descriptor);

    [DllImport("System.Native", EntryPoint = "SystemNative_ReadDir")]
    private static extern int ReadDirectoryStream(IntPtr directory, out DirectoryEntry entry);

    [DllImport("System.Native", EntryPoint = "SystemNative_CloseDir")]
    private static extern int CloseDirectoryStream(IntPtr directory);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtQueryDirectoryFile(SafeFileHandle file, IntPtr completedEvent, IntPtr apcRoutine, IntPtr apcContext,
        out IoStatusBlock ioStatus, [Out] byte[] information, uint size, int informationClass,
        [MarshalAs(UnmanagedType.U1)] bool returnSingleEntry, IntPtr fileName, [MarshalAs(UnmanagedType.U1)] bool restartScan);
}
