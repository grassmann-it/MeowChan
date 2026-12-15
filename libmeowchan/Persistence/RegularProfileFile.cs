using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using MeowChan.Http;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Persistence;

internal sealed class ProfileDocumentTooLargeException() : IOException("The profile document exceeds its size limit.");

/// <summary>
/// Opens a profile-owned read file without allowing a Unix special file to turn a
/// synchronous metadata read into a blocking operation. The returned stream owns
/// the already-validated handle; callers still perform their normal bounded and
/// EOF-checked read.
/// </summary>
internal static partial class RegularProfileFile
{
    private const int UnixRegularFileMode = 0x8000;
    private const int UnixSpecialFileMask = 0xF000;

    // errno values shared by the supported Unix targets.
    private const int ErrorPermissionDenied = 1;
    private const int ErrorNoSuchFile = 2;
    private const int ErrorAccessDenied = 13;
    private const int ErrorLoop = 40; // Linux ELOOP; lstat catches final links first.
    private static readonly bool FileLockingDisabled = ReadFileLockingDisabled();

    internal static FileStream OpenRead(string path, bool lockSharedOnUnix = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return OperatingSystem.IsWindows() ? OpenWindows(path, FileShare.Read) : OpenUnix(path, lockSharedOnUnix);
    }

    internal static FileStream OpenForeignProfileRead(string path) => OperatingSystem.IsWindows()
        ? OpenWindows(path, FileShare.ReadWrite | FileShare.Delete) : OpenUnix(path, lockShared: false);

    // SQLite keeps a write handle while a profile is open. Header and format probes only read
    // the file and must coexist with it. Keep the final-component and regular-file checks.
    internal static FileStream OpenSqliteRead(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return OperatingSystem.IsWindows() ? OpenWindows(path, FileShare.ReadWrite) : OpenUnix(path, lockShared: true);
    }

    internal static bool IsUnixRegularHandle(SafeFileHandle handle) => UnixFStat(handle, out FileStatus status) == 0
        && (status.Mode & UnixSpecialFileMask) == UnixRegularFileMode;

    internal static void CountLocalDiskRead(long bytes)
    {
        if (bytes > 0) Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, bytes);
    }

    internal static byte[]? ReadBoundedBytes(string path, int maximumBytes, bool countDiskRead = true)
    {
        try
        {
            using FileStream file = OpenRead(path);
            long length = file.Length;
            if (length > maximumBytes) throw new ProfileDocumentTooLargeException();
            byte[] bytes = GC.AllocateUninitializedArray<byte>(checked((int)length));
            long start = file.Position;
            try
            {
                file.ReadExactly(bytes);
                if (file.ReadByte() != -1 || file.Length != length)
                    throw new InvalidDataException("The profile document changed while it was being read.");
                return bytes;
            }
            finally
            {
                if (countDiskRead) CountLocalDiskRead(file.Position - start);
            }
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    /// <summary>
    /// Returns UTF-8 JSON bytes without a leading BOM, avoiding UTF-16 string copies on the LOH for normal UTF-8 files
    /// while still supporting legacy UTF-16 BOM-encoded files like <see cref="ReadBoundedText"/>.
    /// </summary>
    internal static ReadOnlyMemory<byte> Utf8JsonMemory(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return bytes.AsMemory(3);
        if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
        {
            using MemoryStream input = new(bytes, writable: false);
            using StreamReader reader = new(input, Encoding.UTF8);
            return Encoding.UTF8.GetBytes(reader.ReadToEnd());
        }
        return bytes;
    }

    internal static string? ReadBoundedText(string path, int maximumBytes, bool countDiskRead = true)
    {
        byte[]? bytes = ReadBoundedBytes(path, maximumBytes, countDiskRead);
        if (bytes is null) return null;
        // Retain the BOM handling of File.ReadAllText for existing documents.
        using MemoryStream input = new(bytes, writable: false);
        using StreamReader reader = new(input, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// The identity of a regular file at <paramref name="path"/> without following a final link, for cache
    /// validation only: device, inode, size, modification and status-change time on Unix; volume serial number,
    /// 128-bit file id, size, last-write and change time of the opened object on Windows, falling back to size,
    /// last-write and creation time when those handle queries are unavailable. Null when the entry is missing, is
    /// not a regular file or cannot be inspected; a caller then reads the file through <see cref="OpenRead"/>,
    /// which reports the precise failure.
    /// </summary>
    internal static RegularProfileFileIdentity? TryGetIdentity(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            if (OperatingSystem.IsWindows()) return TryGetWindowsIdentity(path);
            if ((!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
                || RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64))
                return null;
            if (UnixLStat(path, out FileStatus status) != 0 || (status.Mode & UnixSpecialFileMask) != UnixRegularFileMode)
                return null;
            return new(status.Dev, status.Ino, status.Size, status.MTime, status.MTimeNsec, status.CTime, status.CTimeNsec);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or DllNotFoundException or EntryPointNotFoundException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Captures the identity of the object already opened by <paramref name="file"/>. Unlike the path overload,
    /// this never performs a second final-name lookup; callers use it immediately after CreateNew to bind ownership
    /// to the returned handle. Null means that the handle's regular-file identity could not be established.
    /// </summary>
    internal static RegularProfileFileIdentity? TryGetIdentity(FileStream file)
    {
        ArgumentNullException.ThrowIfNull(file);
        try
        {
            SafeFileHandle handle = file.SafeFileHandle;
            if (handle.IsClosed || handle.IsInvalid) return null;
            if (OperatingSystem.IsWindows())
                return TryGetWindowsHandleIdentity(handle, out RegularProfileFileIdentity? identity) ? identity : null;
            if ((!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
                || RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64))
                return null;
            if (UnixFStat(handle, out FileStatus status) != 0 || (status.Mode & UnixSpecialFileMask) != UnixRegularFileMode)
                return null;
            return new(status.Dev, status.Ino, status.Size, status.MTime, status.MTimeNsec, status.CTime, status.CTimeNsec);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or ObjectDisposedException or InvalidOperationException or DllNotFoundException
            or EntryPointNotFoundException or NotSupportedException)
        {
            return null;
        }
    }

    internal static bool TryGetWindowsHandleIdentity(SafeFileHandle handle, out RegularProfileFileIdentity? identity)
    {
        identity = null;
        if (handle.IsClosed || handle.IsInvalid) return false;
        if (WindowsGetFileType(handle) != 1 /* FILE_TYPE_DISK */) return true;
        if (!WindowsGetAttributeTag(handle, 9 /* FileAttributeTagInfo */, out WindowsAttributeTag tag,
                (uint)Marshal.SizeOf<WindowsAttributeTag>()))
            return false;
        if (!IsWindowsRegularFile(tag.Attributes)) return true;
        if (!WindowsGetBasicInfo(handle, 0 /* FileBasicInfo */, out WindowsFileBasicInfo basic,
                (uint)Marshal.SizeOf<WindowsFileBasicInfo>())
            || !WindowsGetStandardInfo(handle, 1 /* FileStandardInfo */, out WindowsFileStandardInfo standard,
                (uint)Marshal.SizeOf<WindowsFileStandardInfo>())
            || !WindowsGetIdInfo(handle, 18 /* FileIdInfo */, out WindowsFileIdInfo id,
                (uint)Marshal.SizeOf<WindowsFileIdInfo>()))
            return false;
        identity = WindowsHandleIdentity(id.VolumeSerialNumber, id.FileIdLow, id.FileIdHigh, standard.EndOfFile,
            basic.LastWriteTime, basic.ChangeTime);
        return true;
    }

    /// <summary>
    /// True when <paramref name="path"/> is, without following a final link, a Unix FIFO, socket, character or block device:
    /// an entry whose open can block or read endlessly. False for regular files, folders, links, missing entries, every
    /// error and all other platforms (the open itself is still guarded by <see cref="OpenRead"/>). Never opens the entry.
    /// </summary>
    internal static bool IsUnixSpecialFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            if ((!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
                || RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64))
                return false;
            if (UnixLStat(path, out FileStatus status) != 0) return false;
            // S_IFIFO, S_IFCHR, S_IFBLK, S_IFSOCK.
            return (status.Mode & UnixSpecialFileMask) is 0x1000 or 0x2000 or 0x6000 or 0xC000;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or DllNotFoundException or EntryPointNotFoundException or NotSupportedException)
        {
            return false;
        }
    }

    private static FileStream OpenWindows(string path, FileShare share)
    {
        // Inspect the opened object itself, never a second path lookup. Opening
        // the final reparse point rather than its target closes the name-swap gap.
        try
        {
            SafeFileHandle handle = WindowsCreateFile(WindowsReadPath(path), 0x80000000 /* GENERIC_READ */,
                (uint)share, IntPtr.Zero, 3 /* OPEN_EXISTING */,
                0x02200000 /* BACKUP_SEMANTICS | OPEN_REPARSE_POINT */, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastPInvokeError();
                handle.Dispose();
                throw WindowsOpenError(error);
            }
            try
            {
                if (WindowsGetFileType(handle) != 1 /* FILE_TYPE_DISK */
                    || !WindowsGetAttributeTag(handle, 9 /* FileAttributeTagInfo */,
                        out WindowsAttributeTag tag, (uint)Marshal.SizeOf<WindowsAttributeTag>()))
                    throw new InvalidDataException("The profile file is not a regular file.");
                if ((tag.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0)
                    throw new InvalidDataException("The profile file is not a regular file.");
                return new FileStream(handle, FileAccess.Read, 4096, isAsync: false);
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }
        catch (FileNotFoundException)
        {
            throw new FileNotFoundException("The profile file is missing.");
        }
        catch (UnauthorizedAccessException)
        {
            throw new UnauthorizedAccessException("The profile file could not be read.");
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (IOException error)
        {
            // Preserve the numeric cause, not a possibly path-bearing message or inner exception.
            throw new IOException("The profile file could not be read.", error.HResult);
        }
    }

    // Only the two CreateFileW reads use this spelling. Callers must still check
    // reservations and links against their original path; this neither resolves links
    // nor provides a new canonical name for storage or identity comparisons.
    internal static string WindowsReadPath(string path)
    {
        // Managed copy/restore can create paths beyond MAX_PATH even when the host
        // has not opted in to long paths for native Win32 calls. Normalize before
        // adding the prefix, which disables Win32's normal path processing.
        if (IsWindowsDevicePath(path)) return path;
        if (path.Length < 260 && Path.IsPathFullyQualified(path)) return path;
        string full = Path.GetFullPath(path);
        if (full.Length < 260 || IsWindowsDevicePath(full)) return full;
        return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
    }

    private static bool IsWindowsDevicePath(string path) =>
        path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal)
        || path.StartsWith(@"\??\", StringComparison.Ordinal);

    internal static Exception WindowsOpenError(int error) => error switch
    {
        2 /* ERROR_FILE_NOT_FOUND */ => new FileNotFoundException("The profile file is missing."),
        5 /* ERROR_ACCESS_DENIED */ => new UnauthorizedAccessException("The profile file could not be read."),
        // ERROR_PATH_NOT_FOUND is a read failure for an established profile, like a missing parent on Unix.
        _ => new IOException("The profile file could not be read.", unchecked((int)0x80070000) | error)
    };

    private static FileStream OpenUnix(string path, bool lockShared)
    {
        if ((!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            || RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64))
            throw new PlatformNotSupportedException("Safe profile reads are unavailable on this platform.");
        try { return OpenUnixCore(path, lockShared); }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        { throw new PlatformNotSupportedException("The runtime cannot safely inspect profile files."); }
    }

    private static int UnixReadFlags => GetUnixReadFlags(OperatingSystem.IsMacOS(), RuntimeInformation.ProcessArchitecture);

    internal static int GetUnixReadFlags(bool macOS, Architecture architecture)
    {
        // O_NONBLOCK | O_NOFOLLOW | O_CLOEXEC. Linux arm64 overrides the generic O_NOFOLLOW bit.
        if (macOS) return 0x0004 | 0x0100 | 0x1000000;
        int noFollow = architecture == Architecture.Arm64 ? 0x8000 : 0x20000;
        return 0x0800 | noFollow | 0x80000;
    }

    private static FileStream OpenUnixCore(string path, bool lockShared)
    {
        FileStatus status;
        if (UnixLStat(path, out status) != 0)
            ThrowUnixError(Marshal.GetLastPInvokeError(), path);
        if ((status.Mode & UnixSpecialFileMask) != UnixRegularFileMode)
            throw new InvalidDataException("The profile file is not a regular file.");

        // O_NONBLOCK is deliberately supplied to the real open. The lstat check is
        // needed for fail-closed diagnostics, while this handle-open boundary means
        // a path swap to a FIFO cannot park the thread before fstat can reject it.
        int descriptor = UnixOpen(path, UnixReadFlags, 0);
        if (descriptor == -1)
            ThrowUnixError(Marshal.GetLastPInvokeError(), path);

        SafeFileHandle? handle = null;
        try
        {
            handle = new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
            if (UnixFStat(handle, out status) != 0)
                ThrowUnixError(Marshal.GetLastPInvokeError(), path);
            if ((status.Mode & UnixSpecialFileMask) != UnixRegularFileMode)
                throw new InvalidDataException("The profile file is not a regular file.");

            if (lockShared) LockUnixRead(handle);

            // The descriptor points at the object validated by fstat, not merely at
            // the name that happened to pass lstat. FileStream owns this handle.
            FileStream stream = new(handle, FileAccess.Read, 4096, isAsync: false);
            handle = null;
            return stream;
        }
        finally { handle?.Dispose(); }
    }

    private static void LockUnixRead(SafeFileHandle handle)
    {
        // Match FileStream's cooperative sharing boundary for streams built from existing handles.
        // Like FileStream, only actual contention rejects the read.
        if (!FileLockingDisabled && UnixFLock(handle, 1 | 4 /* LOCK_SH | LOCK_NB */) != 0
            && Marshal.GetLastPInvokeError() == (OperatingSystem.IsMacOS() ? 35 : 11) /* EWOULDBLOCK */)
            throw new IOException("The profile file could not be read.");
    }

    private static bool ReadFileLockingDisabled()
    {
        if (AppContext.TryGetSwitch("System.IO.DisableFileLocking", out bool disabled)) return disabled;
        string? value = Environment.GetEnvironmentVariable("DOTNET_SYSTEM_IO_DISABLEFILELOCKING");
        return value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    private static void ThrowUnixError(int error, string path)
    {
        if (error == ErrorNoSuchFile)
        {
            // ENOENT is also returned when an ancestor disappeared. Treat only a
            // missing final entry under an established parent as store absence;
            // otherwise a live lease must fail closed instead of becoming empty.
            string? parent = Path.GetDirectoryName(path);
            if (parent == null || !Directory.Exists(parent))
                throw new IOException("The profile file could not be read.");
            throw new FileNotFoundException("The profile file is missing.");
        }
        if (error is ErrorPermissionDenied or ErrorAccessDenied)
            throw new UnauthorizedAccessException("The profile file could not be read.");
        if (error == ErrorLoop || OperatingSystem.IsMacOS() && error == 62)
            throw new InvalidDataException("The profile file is not a regular file.");
        throw new IOException("The profile file could not be read.");
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern SafeFileHandle WindowsCreateFile(string path, uint access, uint share,
        IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", EntryPoint = "GetFileType", SetLastError = true)]
    internal static extern uint WindowsGetFileType(SafeFileHandle handle);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool WindowsGetAttributeTag(SafeFileHandle handle, int informationClass,
        out WindowsAttributeTag information, uint size);

    [StructLayout(LayoutKind.Sequential)]
    internal struct WindowsAttributeTag
    {
        internal FileAttributes Attributes;
        internal uint ReparseTag;
    }

    // The normalized System.Native ABI is stable across the .NET Unix targets;
    // unlike libc's struct stat it is not target-libc-layout dependent.
    [DllImport("System.Native", EntryPoint = "SystemNative_LStat", SetLastError = true)]
    private static extern int UnixLStat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out FileStatus output);

    [DllImport("System.Native", EntryPoint = "SystemNative_FStat", SetLastError = true)]
    private static extern int UnixFStat(SafeFileHandle descriptor, out FileStatus output);

    [DllImport("System.Native", EntryPoint = "SystemNative_FLock", SetLastError = true)]
    private static extern int UnixFLock(SafeFileHandle descriptor, int operation);

    [DllImport("libc", EntryPoint = "open", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    private static extern int UnixOpen([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, int mode);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileStatus
    {
        internal int Flags, Mode;
        internal uint Uid, Gid;
        internal long Size, ATime, ATimeNsec, MTime, MTimeNsec, CTime, CTimeNsec;
        internal long BirthTime, BirthTimeNsec, Dev, RDev, Ino;
        internal uint UserFlags;
    }
}

/// <summary>
/// Cache-validation identity of a regular profile file (see <see cref="RegularProfileFile.TryGetIdentity(string)"/>).
/// <see cref="InodeHigh"/> is the high half of a 128-bit Windows file id and zero elsewhere. Receipt versions
/// (<see cref="MeowChan.Storage.MediaReceiptFile.Capture"/>) add <see cref="ChangeJournal"/> and <see cref="ChangeSequence"/>,
/// and on Linux <see cref="ReceiptMetadata"/>, a digest of the statx mode, owner, group, link count, inode flags and
/// birth time.
/// </summary>
internal readonly record struct RegularProfileFileIdentity(long Device, long Inode, long Size,
    long ModifiedSeconds, long ModifiedNanoseconds, long ChangedSeconds, long ChangedNanoseconds, long InodeHigh = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    long? ChangeSequence = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    ulong? ChangeJournal = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    ulong? ReceiptMetadata = null)
{
    /// <summary>The cache identity without the receipt version (change journal, sequence and Linux statx metadata).</summary>
    internal RegularProfileFileIdentity WithoutReceiptVersion => this with { ChangeSequence = null, ChangeJournal = null, ReceiptMetadata = null };
}
