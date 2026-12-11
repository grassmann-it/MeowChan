using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Persistence;

/// <summary>
/// Where a profile's SQLite files live. A local filesystem can be identified without knowing its storage bus.
/// </summary>
internal enum ProfileStorageKind
{
    /// <summary>Local fixed storage: WAL with FULL.</summary>
    LocalFixed,
    /// <summary>Local removable or USB-backed storage: WAL with FULL.</summary>
    Removable,
    /// <summary>Remote storage: DELETE with FULL, because SQLite's WAL shared memory is not reliable there.</summary>
    Network,
    /// <summary>Locality could not be established.</summary>
    Unknown,
    /// <summary>Local filesystem, with no evidence about the storage bus.</summary>
    Local
}

/// <summary>
/// Classifies the volume holding a profile. FULL syncs the WAL on every commit. Both journal modes depend on the
/// device honoring flushes, so the policy can request WAL on any local volume, including removable storage.
/// </summary>
internal static class ProfileStorageClass
{
    /// <summary>Test seam: a directory listed here (by full path) is classified as given instead of detected.</summary>
    internal static System.Collections.Concurrent.ConcurrentDictionary<string, ProfileStorageKind> OverridesForTests { get; } =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private static readonly HashSet<string> NetworkFileSystems = new(StringComparer.OrdinalIgnoreCase)
    {
        "cifs", "smb", "smb2", "smb3", "smbfs", "nfs", "nfs4", "fuse.sshfs", "sshfs", "davfs", "fuse.davfs", "9p",
        "ceph", "glusterfs", "fuse.glusterfs", "afs", "ncpfs", "vboxsf", "prl_fs", "fuse.rclone", "fuse.s3fs",
        "fuse.smbnetfs", "afpfs", "fuse.afpfs", "webdav", "virtiofs", "macfuse_sshfs", "osxfuse_sshfs"
    };

    internal static ProfileStorageKind Classify(string directory)
    {
        try
        {
            string full = Path.GetFullPath(directory);
            if (!OverridesForTests.IsEmpty && OverridesForTests.TryGetValue(Path.TrimEndingDirectorySeparator(full), out ProfileStorageKind forced))
                return forced;
            // SMB may deny final-path resolution even when the profile itself is accessible.
            if (OperatingSystem.IsWindows() && ClassifyWindows(full) == ProfileStorageKind.Network)
                return ProfileStorageKind.Network;
            if (OperatingSystem.IsMacOS()) return ClassifyMac(full); // statfs follows directory links.
            full = ProfileDirectoryIdentity.ResolvePhysicalDirectory(full).Path;
            if (OperatingSystem.IsWindows()) return ClassifyWindows(full);
            if (OperatingSystem.IsLinux()) return ClassifyLinux(full);
            return ProfileStorageKind.Unknown;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException or DllNotFoundException or EntryPointNotFoundException)
        {
            return ProfileStorageKind.Unknown;
        }
    }

    internal static bool IsRemoteFileSystem(string type) => NetworkFileSystems.Contains(type);

    internal static bool IsWindowsUncPath(string full) => full.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)
        || full.StartsWith(@"\\.\UNC\", StringComparison.OrdinalIgnoreCase)
        || full.StartsWith(@"\\", StringComparison.Ordinal) && !full.StartsWith(@"\\?\", StringComparison.Ordinal)
            && !full.StartsWith(@"\\.\", StringComparison.Ordinal);

    private static ProfileStorageKind ClassifyWindows(string full)
    {
        if (IsWindowsUncPath(full)) return ProfileStorageKind.Network;
        if (Path.GetPathRoot(full) is not { } root) return ProfileStorageKind.Unknown;
        if (root.StartsWith(@"\\?\", StringComparison.Ordinal) || root.StartsWith(@"\\.\", StringComparison.Ordinal))
            root = root[4..];
        // DriveInfo.DriveType uses GetDriveTypeW. A fixed drive result does not identify the storage bus.
        return root.Length == 3 && root[1] == ':' ? ClassifyWindowsDriveType(new DriveInfo(root).DriveType)
            : ProfileStorageKind.Unknown;
    }

    internal static ProfileStorageKind ClassifyWindowsDriveType(DriveType type) => type switch
    {
        DriveType.Network => ProfileStorageKind.Network,
        DriveType.Fixed => ProfileStorageKind.LocalFixed,
        DriveType.Removable => ProfileStorageKind.Removable,
        _ => ProfileStorageKind.Unknown
    };

    // These Linux filesystems can be backed directly by an identified platform block device.
    private static readonly HashSet<string> LocalBlockFileSystems = new(StringComparer.Ordinal)
    { "ext2", "ext3", "ext4", "xfs", "f2fs" };

    private static ProfileStorageKind ClassifyLinux(string full)
    {
        (string Device, string Mount, string Type)? best = null;
        foreach (string line in File.ReadLines("/proc/self/mounts"))
        {
            string[] fields = line.Split(' ');
            if (fields.Length < 3) continue;
            string mount = UnescapeMount(fields[1]);
            if (!IsUnder(full, mount) || best is { } current && current.Mount.Length > mount.Length) continue;
            best = (fields[0], mount, fields[2]);
        }
        if (best is not { } found) return ProfileStorageKind.Unknown;
        if (IsRemoteFileSystem(found.Type)) return ProfileStorageKind.Network;
        if (!LocalBlockFileSystems.Contains(found.Type) || !found.Device.StartsWith("/dev/", StringComparison.Ordinal))
            return ProfileStorageKind.Unknown;
        // Resolve aliases such as /dev/root first. Stacked devices and missing sysfs evidence remain unknown.
        string device = File.ResolveLinkTarget(found.Device, returnFinalTarget: true)?.FullName ?? found.Device;
        string name = Path.GetFileName(device);
        var sysfs = Directory.ResolveLinkTarget($"/sys/class/block/{name}", returnFinalTarget: true);
        if (sysfs == null) return ProfileStorageKind.Unknown;
        string disk = sysfs.FullName;
        if (File.Exists(Path.Combine(disk, "partition"))) disk = Path.GetDirectoryName(disk)!;
        return ClassifyLinuxBlockDevice(disk, File.ReadAllText(Path.Combine(disk, "removable")).Trim());
    }

    internal static ProfileStorageKind ClassifyLinuxBlockDevice(string sysfsDisk, string removable)
    {
        // USB SSDs often report removable=0. Check bus ancestry, not just the media flag.
        if (removable == "1" || Array.Exists(sysfsDisk.Split('/'), part => part.StartsWith("usb", StringComparison.Ordinal)))
            return ProfileStorageKind.Removable;
        // Only direct platform-backed media is marked as internal for diagnostics. A PCI device can be hot-plugged
        // through Thunderbolt/USB4; virtual/stacked devices don't identify their backing storage.
        return removable == "0" && sysfsDisk.StartsWith("/sys/devices/platform/", StringComparison.Ordinal)
            ? ProfileStorageKind.LocalFixed : ProfileStorageKind.Unknown;
    }

    private static ProfileStorageKind ClassifyMac(string full)
    {
        DarwinMount status;
        int result = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => DarwinStatFs(full, out status),
            Architecture.X64 => DarwinStatFs64(full, out status),
            _ => throw new PlatformNotSupportedException()
        };
        if (result != 0) return ProfileStorageKind.Unknown;
        return ClassifyDarwinMount(status.Flags, DecodeDarwinField(status.Type), DecodeDarwinField(status.Source));
    }

    internal static bool IsLocalDarwinPurgeVolume(SafeFileHandle directory)
    {
        DarwinMount status;
        int result = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => DarwinFStatFs(directory, out status),
            Architecture.X64 => DarwinFStatFs64(directory, out status),
            _ => throw new PlatformNotSupportedException()
        };
        if (result != 0) return false;
        string type = DecodeDarwinField(status.Type);
        const uint mountReadOnly = 0x1;
        return (type is "apfs" or "hfs" or "exfat" or "msdos")
            && (status.Flags & mountReadOnly) == 0
            && ClassifyDarwinMount(status.Flags, type, DecodeDarwinField(status.Source)) == ProfileStorageKind.Local;
    }

    private static string DecodeDarwinField(ReadOnlySpan<byte> buffer)
    {
        int end = buffer.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? buffer : buffer[..end]);
    }

    internal static ProfileStorageKind ClassifyDarwinMount(uint flags, string type, string source)
    {
        const uint mountLocal = 0x00001000; // Darwin MNT_LOCAL
        // Known remote formats still win if a driver advertises local semantics (e.g. a FUSE mount option).
        if ((flags & mountLocal) == 0 || IsRemoteFileSystem(type) || source.StartsWith("sshfs#", StringComparison.Ordinal))
            return ProfileStorageKind.Network;
        return ProfileStorageKind.Local;
    }

    // Darwin's 64-bit statfs ABI. The mounted-from name also identifies SSHFS mounts with a generic macFUSE type.
    [StructLayout(LayoutKind.Explicit, Size = 2168)]
    private struct DarwinMount
    {
        [FieldOffset(64)] internal uint Flags;
        [FieldOffset(72)] internal FileSystemName Type;
        [FieldOffset(1112)] internal MountSource Source;
    }

    [InlineArray(16)]
    private struct FileSystemName { private byte _element0; }

    [InlineArray(1024)]
    private struct MountSource { private byte _element0; }

    [DllImport("libc", EntryPoint = "statfs")]
    private static extern int DarwinStatFs([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out DarwinMount status);

    [DllImport("libc", EntryPoint = "statfs$INODE64")]
    private static extern int DarwinStatFs64([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out DarwinMount status);

    [DllImport("libc", EntryPoint = "fstatfs")]
    private static extern int DarwinFStatFs(SafeFileHandle directory, out DarwinMount status);

    [DllImport("libc", EntryPoint = "fstatfs$INODE64")]
    private static extern int DarwinFStatFs64(SafeFileHandle directory, out DarwinMount status);

    // /proc/self/mounts escapes space, tab, newline and backslash as three octal digits.
    internal static string UnescapeMount(string value)
    {
        if (!value.Contains('\\', StringComparison.Ordinal)) return value;
        StringBuilder result = new(value.Length);
        for (int index = 0; index < value.Length; index++)
        {
            if (value[index] == '\\' && IsOctal(value, index + 1))
            {
                result.Append((char)Convert.ToInt32(value.Substring(index + 1, 3), 8));
                index += 3;
            }
            else result.Append(value[index]);
        }
        return result.ToString();

        static bool IsOctal(string text, int start) => start + 3 <= text.Length
            && text[start] is >= '0' and <= '7' && text[start + 1] is >= '0' and <= '7' && text[start + 2] is >= '0' and <= '7';
    }

    private static bool IsUnder(string path, string mount)
    {
        if (mount == "/") return true;
        string trimmed = mount.TrimEnd('/');
        return path.Equals(trimmed, StringComparison.Ordinal) || path.StartsWith(trimmed + '/', StringComparison.Ordinal);
    }

}
