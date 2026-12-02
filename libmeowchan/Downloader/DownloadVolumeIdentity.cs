namespace MeowChan.Downloader;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

/// <summary>Identifies the filesystem actually reached by a download directory, not its drive letter or mount path.</summary>
internal static class DownloadVolumeIdentity
{
    internal static string? Read(string path) => Read(path, requireExistingDirectory: false);

    internal static string? Read(string path, bool requireExistingDirectory)
    {
        try
        {
            string? existing = requireExistingDirectory
                ? (Directory.Exists(path) ? path : null)
                : FindExistingDirectory(path);
            if (existing == null) return null;

            if (OperatingSystem.IsLinux()) return ReadLinux(existing);
            if (OperatingSystem.IsMacOS())
            {
                // ATTR_VOL_INFO | ATTR_VOL_UUID. The volume UUID is independent of the
                // mount path and of the device number assigned on this boot.
                VolumeAttributes attributes = new() { BitmapCount = 5, Volume = 0x80040000 };
                if (GetAttrList(existing, ref attributes, out VolumeUuid uuid, 20, 0) == 0
                    && uuid.Length == 20 && uuid.Id != Guid.Empty)
                    return $"mac:{uuid.Id:N}";
            }
            else if (OperatingSystem.IsWindows()) return ReadWindows(existing);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // An inaccessible filesystem is not a new identity.
        }
        return null;
    }

    internal static string? FindExistingDirectory(string path, bool stopAtInvalidComponent = true)
    {
        for (string? current = Path.GetFullPath(path); current != null; current = Path.GetDirectoryName(current))
        {
            if (!stopAtInvalidComponent)
            {
                if (Directory.Exists(current)) return current;
                continue;
            }
            // Only a missing component may be walked past. Don't fall back through a
            // dangling symlink, a file in place of a directory, or an inaccessible prefix.
            try
            {
                // A media worker may create this directory while another probes the target.
                FileAttributes attributes = File.GetAttributes(current);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    return Directory.Exists(current) ? current : null;
                return (attributes & FileAttributes.Directory) != 0 ? current : null;
            }
            catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException) { }
        }
        return null;
    }

    private static string? ReadLinux(string existing)
    {
        if (Environment.Is64BitProcess)
        {
            if (LinuxStatFs(existing, out FileSystemStat stat) != 0) return null;
            // FAT/exFAT use the transient kernel device number for f_fsid.
            if (stat.LinuxId != 0 && stat.LinuxType is not (0x4d44 or 0x2011bab0))
                return $"linux:{stat.LinuxType:x}:{stat.LinuxId:x16}";
        }

        string? mountId = null;
        try
        {
            const uint statxMountId = 0x1000;
            if (LinuxStatx(-100, existing, 0, statxMountId, out LinuxMountStat stat) == 0
                && (stat.Mask & statxMountId) != 0)
                mountId = stat.MountId.ToString(CultureInfo.InvariantCulture);
        }
        catch (EntryPointNotFoundException) { } // Older libc: fall back to the resolved mount path.

        string? resolved = mountId == null ? ResolveLinuxPath(existing) : null;
        if (mountId == null && resolved == null) return null;
        return ReadLinuxMountIdentity(File.ReadLines("/proc/self/mountinfo"), mountId, resolved, ReadLinuxBlockId);
    }

    internal static string? ReadLinuxMountIdentity(IEnumerable<string> mounts, string? mountId, string? resolvedPath,
        Func<string, string?> blockId)
    {
        string[]? selected = null;
        string? selectedMount = null;
        bool ambiguous = false;
        foreach (string line in mounts)
        {
            // mountinfo: id parent major:minor root mount options [optional...] - type source super-options
            string[] fields = line.Split(' ');
            if (fields.Length < 10) continue;
            if (mountId != null)
            {
                if (fields[0] != mountId) continue;
                selected = fields;
                break;
            }
            string mount = UnescapeMountField(fields[4]);
            // /proc/self/mountinfo uses '/' even when its records are parsed on a different OS.
            string prefix = mount.EndsWith('/') ? mount : mount + "/";
            if (resolvedPath == null || (resolvedPath != mount && !resolvedPath.StartsWith(prefix, StringComparison.Ordinal))) continue;
            if (mount.Length == selectedMount?.Length) ambiguous = true;
            else if (selectedMount == null || mount.Length > selectedMount.Length)
            {
                selected = fields;
                selectedMount = mount;
                ambiguous = false;
            }
        }
        if (selected == null || ambiguous) return null;

        int separator = Array.IndexOf(selected, "-", 6);
        if (separator < 0 || separator + 3 >= selected.Length) return null;
        string type = selected[separator + 1];
        string source = UnescapeMountField(selected[separator + 2]);
        if (type is "vfat" or "msdos" or "exfat" ||
            (source.StartsWith("/dev/", StringComparison.Ordinal) && source != "/dev/fuse") ||
            !selected[2].StartsWith("0:", StringComparison.Ordinal))
        {
            // Never pin a block filesystem to /dev/sdX or major:minor.
            string? id = blockId(source);
            return id == null ? null : "linux:block:" + id;
        }

        // Network and userspace filesystems may expose no fsid. Pin their logical
        // endpoint, not a boot-local mount number. For anonymous mounts also distinguish
        // mount locations (and overlay backing configuration).
        bool anonymous = source is "" or "none" or "/dev/fuse" || source == type
            || (type.StartsWith("fuse.", StringComparison.Ordinal) && source == type[5..]);
        string logical = anonymous
            ? $"{source}\0{UnescapeMountField(selected[3])}\0{UnescapeMountField(selected[4])}" : source;
        if (type == "overlay") logical += "\0" + selected[separator + 3];
        return HashIdentity("linux:source:", type + "\0" + logical);
    }

    private static string UnescapeMountField(string field) => field.Replace(@"\040", " ", StringComparison.Ordinal)
        .Replace(@"\011", "\t", StringComparison.Ordinal).Replace(@"\012", "\n", StringComparison.Ordinal)
        .Replace(@"\134", "\\", StringComparison.Ordinal);

    private static string? ReadLinuxBlockId(string source)
    {
        if (!source.StartsWith("/dev/", StringComparison.Ordinal) || ResolveLinuxPath(source) is not { } device)
            return null;
        foreach (string kind in new[] { "uuid", "partuuid" })
        {
            string aliases = "/dev/disk/by-" + kind;
            if (!Directory.Exists(aliases)) continue;
            foreach (string alias in Directory.EnumerateFileSystemEntries(aliases).Order(StringComparer.Ordinal))
                if (ResolveLinuxPath(alias) == device)
                    return HashIdentity(kind + ":", Path.GetFileName(alias));
        }
        return null;
    }

    private static string? ResolveLinuxPath(string path)
    {
        IntPtr resolved = LinuxRealPath(path, IntPtr.Zero);
        if (resolved == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUTF8(resolved); }
        finally { LinuxFree(resolved); }
    }

    private static string? ReadWindows(string existing, int remainingAliases = 8)
    {
        string? unc = WindowsShareIdentity(existing);
        if (unc != null) return unc;

        string nativePath = WindowsNativePath(existing);
        StringBuilder root = new(Math.Max(4096, nativePath.Length + 2));
        StringBuilder volume = new(64);
        string? mount = GetVolumePathName(nativePath, root, root.Capacity) ? root.ToString() : null;
        if (mount != null && GetVolumeNameForVolumeMountPoint(mount, volume, volume.Capacity))
            return "win:" + volume.ToString().ToUpperInvariant();

        if (existing.StartsWith(@"\\?\", StringComparison.Ordinal) && existing.Length >= 7 && existing[5] == ':')
            existing = existing[4..];
        string? drive = Path.GetPathRoot(existing);
        if (drive is [_, ':', '\\'])
        {
            string letter = drive[..2];
            StringBuilder mapping = new(32768);
            int length = mapping.Capacity;
            if (WNetGetConnection(letter, mapping, ref length) == 0)
                return WindowsShareIdentity(mapping.ToString());
            mapping.Clear();
            if (QueryDosDevice(letter, mapping, mapping.Capacity) != 0)
            {
                string target = mapping.ToString();
                if (target.StartsWith(@"\??\", StringComparison.Ordinal) &&
                    target.Length >= 7 && target[5] == ':' && target[6] == '\\')
                    return remainingAliases == 0 ? null
                        : ReadWindows(Path.Combine(target[4..], existing[drive.Length..]), remainingAliases - 1);
            }
        }

        if (mount != null &&
            GetVolumeInformation(mount, IntPtr.Zero, 0, out uint serial, out _, out _, volume, volume.Capacity) && serial != 0)
            return $"win:serial:{serial:x8}:{volume.ToString().ToUpperInvariant()}";
        return null;
    }

    internal static string? WindowsShareIdentity(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) path = @"\\" + path[8..];
        if (!path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith(@"\\?\", StringComparison.Ordinal)
            || path.StartsWith(@"\\.\", StringComparison.Ordinal)) return null;
        string[] parts = path[2..].Split('\\', 3);
        return parts.Length >= 2 && parts[0].Length != 0 && parts[1].Length != 0
            ? HashIdentity("win:share:", (parts[0] + "\\" + parts[1]).ToUpperInvariant()) : null;
    }

    private static string HashIdentity(string prefix, string value) =>
        prefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    internal static bool TryGetWindowsFreeSpace(string path, out long available)
    {
        string directory = Path.EndsInDirectorySeparator(path) ? path : path + '\\';
        bool ok = GetDiskFreeSpaceEx(WindowsNativePath(directory), out ulong free, out _, out _);
        available = (long)Math.Min(free, (ulong)long.MaxValue);
        return ok;
    }

    // Managed directory creation supports long paths. Use the same path for native volume checks
    // even when the host process has not opted in to Win32 long-path behavior.
    private static string WindowsNativePath(string path)
    {
        string full = Path.GetFullPath(path);
        if (full.Length < 260 || full.StartsWith(@"\\?\", StringComparison.Ordinal)
            || full.StartsWith(@"\\.\", StringComparison.Ordinal)) return full;
        return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
    }

    // Reserve room for the native struct and read only its fixed-width fields.
    // Linux LP64: f_type at 0, f_fsid after seven machine words.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct FileSystemStat
    {
        [FieldOffset(0)] internal ulong LinuxType;
        [FieldOffset(56)] internal ulong LinuxId;
    }

    [DllImport("libc", EntryPoint = "statfs")]
    private static extern int LinuxStatFs([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out FileSystemStat stat);

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxMountStat
    {
        [FieldOffset(0)] internal uint Mask;
        [FieldOffset(144)] internal ulong MountId;
    }

    [DllImport("libc", EntryPoint = "statx")]
    private static extern int LinuxStatx(int dirFd, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask,
        out LinuxMountStat stat);

    [DllImport("libc", EntryPoint = "realpath")]
    private static extern IntPtr LinuxRealPath([MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr buffer);

    [DllImport("libc", EntryPoint = "free")]
    private static extern void LinuxFree(IntPtr pointer);

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct VolumeAttributes
    {
        [FieldOffset(0)] internal ushort BitmapCount;
        [FieldOffset(8)] internal uint Volume;
    }

    [StructLayout(LayoutKind.Explicit, Size = 20)]
    private struct VolumeUuid
    {
        [FieldOffset(0)] internal uint Length;
        [FieldOffset(4)] internal Guid Id;
    }

    [DllImport("libSystem.B.dylib", EntryPoint = "getattrlist")]
    private static extern int GetAttrList([MarshalAs(UnmanagedType.LPUTF8Str)] string path, ref VolumeAttributes attributes,
        out VolumeUuid buffer, nuint length, nuint options);

    [DllImport("kernel32.dll", EntryPoint = "GetVolumePathNameW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumePathName(string path, StringBuilder root, int length);

    [DllImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string root, StringBuilder volume, int length);

    [DllImport("mpr.dll", EntryPoint = "WNetGetConnectionW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int WNetGetConnection(string localName, StringBuilder remoteName, ref int length);

    [DllImport("kernel32.dll", EntryPoint = "QueryDosDeviceW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint QueryDosDevice(string deviceName, StringBuilder targetPath, int length);

    [DllImport("kernel32.dll", EntryPoint = "GetVolumeInformationW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformation(string root, IntPtr label, int labelLength, out uint serial,
        out uint maxComponentLength, out uint flags, StringBuilder fileSystem, int fileSystemLength);

    [DllImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(string path, out ulong available, out ulong capacity, out ulong totalFree);
}
