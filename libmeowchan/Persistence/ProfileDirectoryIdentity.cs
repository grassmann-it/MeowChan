using System;
using System.IO;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Persistence;

/// <summary>
/// In-process physical directory fence. Not a durable profile incarnation, owner
/// capability or hostile-process race-proof sandbox. No path is serialized.
/// </summary>
internal sealed class ProfileDirectoryIdentity
{
    private readonly ulong _volume;
    private readonly ulong _file;
    private readonly ulong _birthTime;
    private readonly ulong _birthFraction;

    internal (ulong Device, ulong Inode) Key => (_volume, _file);

    internal (ulong Device, ulong Inode, ulong BirthTime, ulong BirthFraction) AdmissionKey =>
        (_volume, _file, _birthTime, _birthFraction);

    internal string DiscardToken => FormattableString.Invariant($"{_volume:x16}-{_file:x16}");

    // When the filesystem exposes a birth time, it also fences inode reuse
    // after a directory or device is replaced. This token is still local to the
    // mounted filesystem and does not serve as a portable profile identity.
    internal string RelocationToken => FormattableString.Invariant(
        $"{_volume:x16}-{_file:x16}-{_birthTime:x16}-{_birthFraction:x16}");

    internal static bool UsesBootLocalDeviceNumber => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    // A caller can ignore the boot-local POSIX device number (Linux or macOS st_dev)
    // only after matching independent, durable filesystem evidence.
    internal bool MatchesRelocationToken(string recorded, bool confirmedVolume) =>
        MatchesRelocationToken(RelocationToken, recorded, confirmedVolume, UsesBootLocalDeviceNumber);

    internal static bool MatchesRelocationToken(string actual, string recorded, bool confirmedVolume,
        bool allowsDeviceReassignment)
    {
        const int devicePrefixLength = 17;
        return actual == recorded || confirmedVolume && allowsDeviceReassignment && actual.Length == recorded.Length
            && actual.Length > devicePrefixLength
            && actual.AsSpan(devicePrefixLength).SequenceEqual(recorded.AsSpan(devicePrefixLength));
    }

    private ProfileDirectoryIdentity(ulong volume, ulong file, ulong birthTime, ulong birthFraction)
    { _volume = volume; _file = file; _birthTime = birthTime; _birthFraction = birthFraction; }

    // Ordinary legacy lease acquisition remains supported even if this optional
    // stricter fence cannot be established. Journal admission must require it.
    internal static ProfileDirectoryIdentity? TryCapture(string path)
    {
        try { return Capture(path); }
        catch (InvalidDataException) { return null; }
    }

    internal static ProfileDirectoryIdentity? TryCaptureEntry(string path)
    {
        try { return Capture(path, allowLinks: true); }
        catch (InvalidDataException) { return null; }
    }

    internal static ProfileDirectoryIdentity Capture(string path) => Capture(path, allowLinks: false);

    private static ProfileDirectoryIdentity Capture(string path, bool allowLinks)
    {
        try
        {
            if (OperatingSystem.IsWindows()) return CaptureWindows(path, allowLinks);
            if ((!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
                || RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64)) throw Invalid();
            if (UnixLStat(path, out FileStatus status) != 0 || status.Ino == 0) throw Invalid();
            int kind = status.Mode & 0xF000;
            if (kind != 0x4000 && !(allowLinks && kind == 0xA000)) throw Invalid();
            return new(unchecked((ulong)status.Dev), unchecked((ulong)status.Ino),
                unchecked((ulong)status.BirthTime), unchecked((ulong)status.BirthTimeNsec));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or DllNotFoundException or EntryPointNotFoundException or PlatformNotSupportedException)
        { throw Invalid(); }
    }

    internal void EnsureMatches(string path)
    {
        ProfileDirectoryIdentity current = Capture(path);
        if (!SameDirectory(current)) throw Invalid();
    }

    internal bool Matches(string path) => TryCapture(path) is { } current && SameDirectory(current);

    internal bool SameDirectory(ProfileDirectoryIdentity other) => _volume == other._volume && _file == other._file;

    // Keep ancestor links as spelled. Only accept a different case when it names the same entry.
    internal string? TryGetOnDiskSpelling(string directory)
    {
        if (OperatingSystem.IsWindows()) return null; // Existing path fingerprints already normalize case.
        string parent = Path.GetPathRoot(directory)!;
        try
        {
            foreach (string part in directory[parent.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                string requested = Path.Combine(parent, part);
                string? found = null;
                foreach (string entry in Directory.EnumerateFileSystemEntries(parent))
                {
                    string name = Path.GetFileName(entry);
                    if (name == part) { found = entry; break; }
                    if (found is null && name.Equals(part, StringComparison.OrdinalIgnoreCase)
                        && TryCaptureEntry(requested) is { } requestedIdentity
                        && TryCaptureEntry(entry) is { } entryIdentity
                        && requestedIdentity.SameDirectory(entryIdentity))
                        found = entry;
                }
                if (found is null) return null;
                parent = found;
            }
            return Matches(parent) ? parent : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    // Follow the registered path (which may be an alias). Callers must identify the object and
    // open its children using this handle, not by resolving the registered path again.
    internal static SafeFileHandle OpenDirectory(string path, bool linuxPathOnly = false)
    {
        if (OperatingSystem.IsWindows())
        {
            return CreateFile(RegularProfileFile.WindowsReadPath(path), 0xA0 /* FILE_READ_ATTRIBUTES | FILE_TRAVERSE */,
                7 /* SHARE_READ | SHARE_WRITE | SHARE_DELETE */, IntPtr.Zero, 3 /* OPEN_EXISTING */,
                0x02000000 /* BACKUP_SEMANTICS */, IntPtr.Zero);
        }
        Architecture architecture = RuntimeInformation.ProcessArchitecture;
        if ((!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux())
            || architecture is not (Architecture.X64 or Architecture.Arm64)) throw Invalid();
        // Linux ARM64 inherits ARM's O_DIRECTORY bit, not the asm-generic bit used by x64.
        int flags = OperatingSystem.IsMacOS()
            ? 0x100000 | 0x1000000 // O_DIRECTORY | O_CLOEXEC (Darwin)
            : (architecture == Architecture.Arm64 ? 0x4000 : 0x10000) | 0x80000; // Linux
        if (linuxPathOnly && OperatingSystem.IsLinux()) flags |= 0x200000; // O_PATH needs traversal permission only.
        int descriptor = UnixOpen(path, flags, 0);
        if (descriptor < 0) throw Invalid();
        return new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
    }

    internal SafeFileHandle OpenMatchingDirectory(string path, bool linuxPathOnly = false)
    {
        SafeFileHandle handle = OpenDirectory(path, linuxPathOnly);
        try
        {
            EnsureMatches(handle);
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    internal static void FlushPosixDirectory(SafeFileHandle handle,
        Func<SafeFileHandle, SafeFileHandle>? syncHandleForTests = null)
    {
        int error;
        do
        {
            if (UnixSync(syncHandleForTests?.Invoke(handle) ?? handle) == 0) return;
            error = Marshal.GetLastPInvokeError();
        }
        while (error == 4 /* EINTR */);
        throw new IOException($"A directory could not be flushed to disk (native error {error}).");
    }

    [DllImport("libc", EntryPoint = "fsync", SetLastError = true)]
    private static extern int UnixSync(SafeFileHandle directory);

    internal FileStream OpenRegularFile(string path, string name)
    {
        using SafeFileHandle directory = OpenMatchingDirectory(path);
        return RegularProfileFile.OpenReadRelative(directory, name);
    }

    internal void EnsureMatches(SafeFileHandle handle)
    {
        ProfileDirectoryIdentity current = Capture(handle);
        if (!SameDirectory(current)) throw Invalid();
    }

    internal static ProfileDirectoryIdentity Capture(SafeFileHandle handle)
    {
        if (OperatingSystem.IsWindows()) return CaptureWindows(handle);
        if (UnixFStat(handle, out FileStatus status) != 0 || (status.Mode & 0xF000) != 0x4000 || status.Ino == 0)
            throw Invalid();
        return new(unchecked((ulong)status.Dev), unchecked((ulong)status.Ino),
            unchecked((ulong)status.BirthTime), unchecked((ulong)status.BirthTimeNsec));
    }

    internal static (string Path, ProfileDirectoryIdentity Identity) ResolvePhysicalDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            using SafeFileHandle handle = CreateFile(RegularProfileFile.WindowsReadPath(path), 0x80 /* FILE_READ_ATTRIBUTES */,
                7 /* SHARE_READ | SHARE_WRITE | SHARE_DELETE */, IntPtr.Zero, 3 /* OPEN_EXISTING */,
                0x02000000 /* BACKUP_SEMANTICS */, IntPtr.Zero);
            ProfileDirectoryIdentity identity = Capture(handle);
            char[] buffer = new char[32768];
            uint length = GetFinalPathName(handle, buffer, (uint)buffer.Length, 0);
            if (length == 0 || length >= buffer.Length) throw Invalid();
            string physical = new(buffer, 0, (int)length);
            if (physical.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                physical = @"\\" + physical[8..];
            else if (physical.StartsWith(@"\\?\", StringComparison.Ordinal))
                physical = physical[4..];
            identity.EnsureMatches(physical);
            return (physical, identity);
        }

        // The trailing component asks the OS for the target directory's identity.
        // realpath follows the original link target, including dot components, in order.
        ProfileDirectoryIdentity source = Capture(path + "/.");
        IntPtr resolved = UnixRealPath(path, IntPtr.Zero);
        if (resolved == IntPtr.Zero) throw Invalid();
        try
        {
            string physical = Marshal.PtrToStringUTF8(resolved) ?? throw Invalid();
            source.EnsureMatches(physical);
            return (physical, source);
        }
        finally { UnixFree(resolved); }
    }

    internal static bool IsOwnedByCurrentUser(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            using WindowsIdentity user = WindowsIdentity.GetCurrent();
            var owner = new DirectoryInfo(path).GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier));
            return user.User?.Equals(owner) == true || user.Owner?.Equals(owner) == true;
        }
        return UnixLStat(path, out FileStatus status) == 0 && status.Uid == UnixEffectiveUserId();
    }

    private static ProfileDirectoryIdentity CaptureWindows(string path, bool allowLinks)
    {
        using SafeFileHandle handle = CreateFile(RegularProfileFile.WindowsReadPath(path), 0x80 /* FILE_READ_ATTRIBUTES */,
            7 /* SHARE_READ | SHARE_WRITE | SHARE_DELETE */, IntPtr.Zero, 3 /* OPEN_EXISTING */,
            0x02200000 /* BACKUP_SEMANTICS | OPEN_REPARSE_POINT */, IntPtr.Zero);
        return CaptureWindows(handle, allowLinks);
    }

    private static ProfileDirectoryIdentity CaptureWindows(SafeFileHandle handle, bool allowLinks = false)
    {
        if (handle.IsInvalid || !GetFileInformation(handle, out WindowsFileInformation information)
            || (information.Attributes & FileAttributes.Device) != 0) throw Invalid();
        bool isReparsePoint = (information.Attributes & FileAttributes.ReparsePoint) != 0;
        if (isReparsePoint ? !allowLinks : (information.Attributes & FileAttributes.Directory) == 0) throw Invalid();
        ulong file = ((ulong)information.FileIndexHigh << 32) | information.FileIndexLow;
        if (file == 0) throw Invalid();
        ulong creation = ((ulong)information.CreationHigh << 32) | information.CreationLow;
        return new(information.VolumeSerialNumber, file, creation, 0);
    }

    private static InvalidDataException Invalid() => new("The profile directory identity is unavailable or changed.");

    [DllImport("System.Native", EntryPoint = "SystemNative_LStat", SetLastError = true)]
    private static extern int UnixLStat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out FileStatus output);

    [DllImport("System.Native", EntryPoint = "SystemNative_FStat", SetLastError = true)]
    private static extern int UnixFStat(SafeFileHandle handle, out FileStatus output);

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int UnixOpen([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, int mode);

    [DllImport("libc", EntryPoint = "realpath", SetLastError = true)]
    [SuppressMessage("Globalization", "CA2101", Justification = "The Unix filesystem API accepts a UTF-8 path.")]
    private static extern IntPtr UnixRealPath([MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr resolved);

    [DllImport("libc", EntryPoint = "free")]
    private static extern void UnixFree(IntPtr allocation);

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint UnixEffectiveUserId();

    // Normalized .NET PAL ABI, not platform-libc struct stat.
    [StructLayout(LayoutKind.Sequential)]
    private struct FileStatus
    {
        internal int Flags, Mode;
        internal uint Uid, Gid;
        internal long Size, ATime, ATimeNsec, MTime, MTimeNsec, CTime, CTimeNsec;
        internal long BirthTime, BirthTimeNsec, Dev, RDev, Ino;
        internal uint UserFlags;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share,
        IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathName(SafeFileHandle handle, [Out] char[] path, uint length, uint flags);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformation(SafeFileHandle handle, out WindowsFileInformation information);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsFileInformation
    {
        internal FileAttributes Attributes;
        // FILETIME consists of two DWORDs (alignment 4), not an aligned Int64.
        internal uint CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        internal uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }
}
