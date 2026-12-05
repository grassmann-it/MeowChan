using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Persistence;

internal static partial class RegularProfileFile
{
    // "UNIX" in the high half keeps this proof domain apart from Windows change-journal ids.
    private const ulong UnixReceiptDomain = 0x554E_4958UL << 32;
    private const uint MacLocalMount = 0x0000_1000; // MNT_LOCAL

    /// <summary>
    /// The receipt version of the regular Unix file opened by <paramref name="file"/>: its handle identity (device, inode,
    /// size, modification and status-change time in nanoseconds), tagged with its filesystem and with the status-change
    /// time as change sequence. A process cannot set the status-change time, and writes, truncation, renames, link and
    /// attribute changes all advance it, so the version is a strong change detector. It is no proof of the bytes: a
    /// change without a metadata change (bit rot, a writer through a mapping kept dirty since before the check) is only
    /// found by the periodic full renewal of the receipt. Kernels without multigrain timestamps (before Linux 6.13)
    /// advance file times once per timer tick, so a further change within the tick of the captured one looks equal.
    /// Null for network, FUSE and other filesystems that are not known to keep local nanosecond timestamps, and for a
    /// file whose status-change time has no sub-second part; those files are hashed at every recheck as before.
    /// </summary>
    internal static RegularProfileFileIdentity? TryGetUnixReceiptIdentity(FileStream file)
    {
        if ((!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            || RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64)) return null;
        if (TryGetIdentity(file) is not { } identity || identity.ChangedNanoseconds is <= 0 or >= 1_000_000_000) return null;
        try
        {
            uint? fileSystem = OperatingSystem.IsMacOS() ? TryGetMacReceiptFileSystem(file.SafeFileHandle)
                : TryGetLinuxReceiptFileSystem(file.SafeFileHandle);
            if (fileSystem is not { } type || identity.ChangedSeconds is < 0 or > long.MaxValue / 1_000_000_000 - 1) return null;
            return identity with
            {
                ChangeJournal = UnixReceiptDomain | type,
                ChangeSequence = identity.ChangedSeconds * 1_000_000_000 + identity.ChangedNanoseconds
            };
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or ObjectDisposedException)
        { return null; }
    }

    private static uint? TryGetLinuxReceiptFileSystem(SafeFileHandle file)
    {
        uint type = UnixFileSystemType(file); // zero when fstatfs fails
        return IsLinuxReceiptFileSystem(type) ? type : null;
    }

    /// <summary>
    /// Local Linux filesystems that keep nanosecond status-change times and stable device and inode numbers. Everything
    /// else, notably NFS, SMB/CIFS, FUSE (sshfs, ntfs-3g, rclone, …), 9p, Ceph and overlayfs, stays on hashing.
    /// </summary>
    internal static bool IsLinuxReceiptFileSystem(uint type) => type switch
    {
        0xEF53 => true,        // ext2/ext3/ext4
        0x5846_5342 => true,   // XFS
        0x9123_683E => true,   // Btrfs
        0xF2F5_2010 => true,   // F2FS
        0x2FC1_2FC1 => true,   // ZFS
        0xCA45_1A4E => true,   // bcachefs
        0x0102_1994 => true,   // tmpfs
        _ => false
    };

    private static uint? TryGetMacReceiptFileSystem(SafeFileHandle file)
    {
        // struct statfs with 64-bit inodes: f_flags at 64, f_fstypename[16] at 72; 2168 bytes in total.
        byte[] buffer = new byte[4096];
        int result = RuntimeInformation.ProcessArchitecture == Architecture.X64
            ? MacFStatFs64(file, buffer) : MacFStatFs(file, buffer);
        if (result != 0) return null;
        uint flags = BitConverter.ToUInt32(buffer, 64);
        int end = Array.IndexOf(buffer, (byte)0, 72, 16);
        string name = Encoding.ASCII.GetString(buffer, 72, (end < 0 ? 88 : end) - 72);
        return IsMacReceiptFileSystem(name, flags) ? 0x6170_6673u /* "apfs" */ : null;
    }

    /// <summary>Only local APFS: HFS+ keeps whole seconds, and network or FUSE mounts stay on hashing.</summary>
    internal static bool IsMacReceiptFileSystem(string name, uint flags)
        => (flags & MacLocalMount) != 0 && string.Equals(name, "apfs", StringComparison.Ordinal);

    [DllImport("System.Native", EntryPoint = "SystemNative_GetFileSystemType")]
    private static extern uint UnixFileSystemType(SafeFileHandle descriptor);

    [DllImport("libc", EntryPoint = "fstatfs", CallingConvention = CallingConvention.Cdecl)]
    private static extern int MacFStatFs(SafeFileHandle descriptor, [Out] byte[] buffer);

    // On Intel Macs the unsuffixed symbol fills the legacy 32-bit-inode layout.
    [DllImport("libc", EntryPoint = "fstatfs$INODE64", CallingConvention = CallingConvention.Cdecl)]
    private static extern int MacFStatFs64(SafeFileHandle descriptor, [Out] byte[] buffer);
}
