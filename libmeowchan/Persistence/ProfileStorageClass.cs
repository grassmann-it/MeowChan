using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MeowChan.Persistence;

/// <summary>Where a profile's SQLite files live; it decides their journal and sync mode.</summary>
internal enum ProfileStorageKind
{
    /// <summary>An internal disk: write-ahead log with synchronous=NORMAL.</summary>
    LocalFixed,
    /// <summary>A removable drive that may be pulled without ejecting: write-ahead log, but synchronous=FULL.</summary>
    Removable,
    /// <summary>A network file system: the write-ahead log's shared memory is not reliable there, so rollback journal and FULL.</summary>
    Network
}

/// <summary>
/// Best-effort classification of the drive holding a profile. Anything not recognized as network or removable is a
/// local disk; a wrong "local" answer is still caught at run time, because a failed switch to WAL keeps the rollback
/// journal with synchronous=FULL.
/// </summary>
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
            if (OperatingSystem.IsWindows()) return ClassifyWindows(full);
            if (OperatingSystem.IsLinux()) return ClassifyLinux(full);
            return ClassifyByDriveFormat(full);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            return ProfileStorageKind.LocalFixed;
        }
    }

    private static ProfileStorageKind ClassifyWindows(string full)
    {
        if (full.StartsWith(@"\\", StringComparison.Ordinal)) return ProfileStorageKind.Network;
        string? root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root)) return ProfileStorageKind.LocalFixed;
        return new DriveInfo(root).DriveType switch
        {
            DriveType.Network => ProfileStorageKind.Network,
            DriveType.Removable => ProfileStorageKind.Removable,
            _ => ProfileStorageKind.LocalFixed
        };
    }

    private static ProfileStorageKind ClassifyLinux(string full)
    {
        (string Device, string Mount, string Type)? best = null;
        foreach (string line in File.ReadLines("/proc/self/mounts"))
        {
            string[] fields = line.Split(' ');
            if (fields.Length < 3) continue;
            string mount = UnescapeMount(fields[1]);
            if (!IsUnder(full, mount) || best is { } current && current.Mount.Length >= mount.Length) continue;
            best = (fields[0], mount, fields[2]);
        }
        if (best is not { } found) return ProfileStorageKind.LocalFixed;
        if (NetworkFileSystems.Contains(found.Type)) return ProfileStorageKind.Network;
        return IsRemovableBlockDevice(found.Device) ? ProfileStorageKind.Removable : ProfileStorageKind.LocalFixed;
    }

    private static ProfileStorageKind ClassifyByDriveFormat(string full)
    {
        DriveInfo? best = DriveInfo.GetDrives().Where(drive => IsUnder(full, drive.Name))
            .OrderByDescending(drive => drive.Name.Length).FirstOrDefault();
        if (best == null) return ProfileStorageKind.LocalFixed;
        if (best.DriveType == DriveType.Network || NetworkFileSystems.Contains(best.DriveFormat.ToLowerInvariant()))
            return ProfileStorageKind.Network;
        return best.DriveType == DriveType.Removable ? ProfileStorageKind.Removable : ProfileStorageKind.LocalFixed;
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

    private static bool IsRemovableBlockDevice(string device)
    {
        if (!device.StartsWith("/dev/", StringComparison.Ordinal)) return false;
        string name = Path.GetFileName(device);
        if (name.Length == 0) return false;
        // A partition has no flag of its own; its parent disk directory does ("sdb1/.." is "sdb").
        foreach (string flag in new[] { $"/sys/class/block/{name}/removable", $"/sys/class/block/{name}/../removable" })
        {
            try { return File.ReadAllText(flag).Trim() == "1"; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return false;
    }
}
