using System;
using System.Collections.Generic;
using System.IO;

namespace MeowChan.Persistence;

/// <summary>Where a profile's SQLite files live; it decides their journal and sync mode.</summary>
internal enum ProfileStorageKind
{
    /// <summary>Positively identified local internal storage: WAL with FULL.</summary>
    LocalFixed,
    /// <summary>Removable or USB-backed: DELETE with FULL.</summary>
    Removable,
    /// <summary>Remote: DELETE with FULL.</summary>
    Network,
    /// <summary>Insufficient evidence for WAL: DELETE with FULL.</summary>
    Unknown
}

/// <summary>Only positive evidence of internal local storage enables WAL; a successful SQLite open is not evidence.</summary>
internal static class ProfileStorageClass
{
    /// <summary>Test seam: a directory listed here (by full path) is classified as given instead of detected.</summary>
    internal static System.Collections.Concurrent.ConcurrentDictionary<string, ProfileStorageKind> OverridesForTests { get; } =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private static readonly HashSet<string> NetworkFileSystems = new(StringComparer.Ordinal)
    {
        "cifs", "smb3", "smbfs", "nfs", "nfs4", "fuse.sshfs", "sshfs", "davfs", "fuse.davfs", "9p", "ceph", "glusterfs",
        "fuse.glusterfs", "afs", "ncpfs", "vboxsf", "fuse.rclone", "fuse.s3fs", "afpfs", "webdav"
    };

    internal static ProfileStorageKind Classify(string directory)
    {
        try
        {
            string full = Path.GetFullPath(directory);
            if (!OverridesForTests.IsEmpty && OverridesForTests.TryGetValue(Path.TrimEndingDirectorySeparator(full), out ProfileStorageKind forced))
                return forced;
            full = ProfileDirectoryIdentity.ResolvePhysicalDirectory(full).Path;
            if (OperatingSystem.IsWindows()) return ClassifyWindows(full);
            if (OperatingSystem.IsLinux()) return ClassifyLinux(full);
            return ProfileStorageKind.Unknown;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            return ProfileStorageKind.Unknown;
        }
    }

    private static ProfileStorageKind ClassifyWindows(string full)
    {
        if (full.StartsWith(@"\\", StringComparison.Ordinal)) return ProfileStorageKind.Network;
        string? root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root)) return ProfileStorageKind.Unknown;
        return new DriveInfo(root).DriveType switch
        {
            DriveType.Network => ProfileStorageKind.Network,
            DriveType.Removable => ProfileStorageKind.Removable,
            _ => ProfileStorageKind.Unknown
        };
    }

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
        if (NetworkFileSystems.Contains(found.Type)) return ProfileStorageKind.Network;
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
        // Only direct platform-backed media is treated as internal. A PCI device can be hot-plugged
        // through Thunderbolt/USB4; virtual/stacked devices don't identify their backing storage.
        return removable == "0" && sysfsDisk.StartsWith("/sys/devices/platform/", StringComparison.Ordinal)
            ? ProfileStorageKind.LocalFixed : ProfileStorageKind.Unknown;
    }

    // /proc/self/mounts escapes space, tab, newline and backslash as three octal digits.
    internal static string UnescapeMount(string value)
    {
        if (!value.Contains('\\', StringComparison.Ordinal)) return value;
        System.Text.StringBuilder result = new(value.Length);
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
        string trimmed = mount.TrimEnd('/', '\\');
        StringComparison comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return path.Equals(trimmed, comparison)
            || path.StartsWith(trimmed + Path.DirectorySeparatorChar, comparison)
            || path.StartsWith(trimmed + Path.AltDirectorySeparatorChar, comparison);
    }

}
