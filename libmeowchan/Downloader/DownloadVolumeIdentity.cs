namespace MeowChan.Downloader;

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

/// <summary>Identifies the filesystem actually reached by a download directory, not its drive letter or mount path.</summary>
internal static class DownloadVolumeIdentity
{
    internal static string? Read(string path)
    {
        try
        {
            string? existing = Path.GetFullPath(path);
            while (existing != null && !Directory.Exists(existing)) existing = Path.GetDirectoryName(existing);
            if (existing == null) return null;

            if (OperatingSystem.IsLinux() && Environment.Is64BitProcess)
            {
                if (LinuxStatFs(existing, out FileSystemStat stat) == 0 && stat.LinuxId != 0)
                    return $"linux:{stat.LinuxType:x}:{stat.LinuxId:x16}";
            }
            else if (OperatingSystem.IsMacOS())
            {
                // ATTR_VOL_INFO | ATTR_VOL_UUID. The volume UUID is independent of the
                // mount path and of the device number assigned on this boot.
                VolumeAttributes attributes = new() { BitmapCount = 5, Volume = 0x80040000 };
                if (GetAttrList(existing, ref attributes, out VolumeUuid uuid, 20, 0) == 0
                    && uuid.Length == 20 && uuid.Id != Guid.Empty)
                    return $"mac:{uuid.Id:N}";
            }
            else if (OperatingSystem.IsWindows())
            {
                StringBuilder root = new(4096);
                StringBuilder volume = new(64);
                if (GetVolumePathName(existing, root, root.Capacity)
                    && GetVolumeNameForVolumeMountPoint(root.ToString(), volume, volume.Capacity))
                    return "win:" + volume.ToString().ToUpperInvariant();
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // An inaccessible filesystem is not a new identity.
        }
        return null;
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
}
