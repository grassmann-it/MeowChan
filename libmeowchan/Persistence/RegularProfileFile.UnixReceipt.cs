using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Persistence;

internal static partial class RegularProfileFile
{
    // "UNIX" in the high half keeps this proof domain apart from Windows change-journal ids.
    private const ulong UnixReceiptDomain = 0x554E_4958UL << 32;
    private const long NanosecondsPerSecond = 1_000_000_000;

    // statx(2): type, mode, nlink, uid, gid, mtime, ctime, ino and size are required; birth time and mount id are used
    // where the filesystem supplies them.
    private const uint StatxReceiptRequired = 0x1 | 0x2 | 0x4 | 0x8 | 0x10 | 0x40 | 0x80 | 0x100 | 0x200;
    private const uint StatxBirthTime = 0x800, StatxMountId = 0x1000;
    private const int AtEmptyPath = 0x1000, AtSymlinkNoFollow = 0x100, AtCurrentDirectory = -100;
    // Persistent inode flags: compressed, immutable, append-only, nodump, encrypted, verity. Mount-dependent bits stay out.
    private const ulong StatxPersistentAttributes = 0x4 | 0x10 | 0x20 | 0x40 | 0x800 | 0x10_0000;

    private const int CoarseRealtimeClock = 5; // CLOCK_REALTIME_COARSE: the clock non-multigrain file times come from
    private const int FcntlSetSignal = 10, FcntlSetLease = 1024, LeaseRead = 0, LeaseRemove = 2;
    private const int UrgentSignal = 23; // SIGURG on Linux x64 and arm64; ignored by default

    /// <summary>The longest a capture waits for a fresh file's last change to leave the timestamp granularity.</summary>
    internal const long ReceiptSettleLimitNanoseconds = 25_000_000;
    private const int ReceiptSettleAttempts = 3;
    private static long _coarseTick; // 0 = not read yet, -1 = unavailable

    /// <summary>
    /// The receipt version of the regular Linux file opened by <paramref name="file"/>: its handle identity (device,
    /// inode, size, modification and status-change time in nanoseconds), tagged with its filesystem, with the
    /// status-change time as change sequence and a digest of the statx metadata (mode, owner, group, link count,
    /// persistent inode flags, birth time) as <see cref="RegularProfileFileIdentity.ReceiptMetadata"/>. A process cannot
    /// set the status-change time, and writes, truncation, renames, link and attribute changes all advance it.
    /// <para>
    /// A version is only issued when a later change is bound to produce a different one:
    /// the last change must be older than the timestamp granularity (the coarse timer tick on kernels without
    /// multigrain timestamps and on OpenZFS, whole seconds on old ext inodes), so a further change cannot share its
    /// time stamp; a fresh file is waited for up to <see cref="ReceiptSettleLimitNanoseconds"/>. And no process may hold
    /// the file open for writing, including through a shared writable mapping: a read lease is granted only then. A
    /// writer that opens later advances the status-change time with its first write.
    /// </para>
    /// It is no proof of the bytes: bit rot without a metadata change is only found by the periodic full renewal of
    /// the receipt. Null on macOS (no writer check is available there), for network, FUSE and other filesystems that
    /// are not known to keep local fine-grained timestamps, for files held open by a writer, owned by another user (no
    /// lease) or changed too recently; those files are hashed at every recheck as before.
    /// </summary>
    internal static RegularProfileFileIdentity? TryGetUnixReceiptIdentity(FileStream file)
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64))
            return null;
        try
        {
            for (int attempt = 1; ; attempt++)
            {
                long wait = TryCaptureLinuxReceipt(file, out RegularProfileFileIdentity? receipt);
                if (wait == 0) return receipt;
                if (attempt == ReceiptSettleAttempts) return null;
                Thread.Sleep(TimeSpan.FromTicks((wait + 99) / 100));
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or ObjectDisposedException)
        { return null; }
    }

    /// <summary>Zero with the receipt (or null when none can be issued), or the nanoseconds to wait before a retry.</summary>
    private static long TryCaptureLinuxReceipt(FileStream file, out RegularProfileFileIdentity? receipt)
    {
        receipt = null;
        SafeFileHandle handle = file.SafeFileHandle;
        if (TryGetIdentity(file) is not { } identity || identity.ChangedNanoseconds is < 0 or >= NanosecondsPerSecond
            || identity.ChangedSeconds is < 0 or > long.MaxValue / NanosecondsPerSecond - 2)
            return 0;
        uint fileSystem = LinuxFileSystemType(handle);
        if (!IsLinuxReceiptFileSystem(fileSystem) || ReadLinuxReceiptStatus(handle) is not { } status || !status.Describes(identity))
            return 0;
        long tick = CoarseTick();
        if (tick <= 0 || ReadCoarseClock() is not { } now) return 0;
        long changed = identity.ChangedSeconds * NanosecondsPerSecond + identity.ChangedNanoseconds;
        long wait = ReceiptSettleDelay(now, changed, ReceiptTimestampGranularity(fileSystem, identity.ChangedNanoseconds,
            status.HasBirthTime), tick);
        if (wait != 0) return wait <= ReceiptSettleLimitNanoseconds ? wait : 0;
        // The writer check and the second look both follow the age check: a change after it gets a later time stamp.
        if (!HasNoLinuxWriter(handle) || ReadLinuxReceiptStatus(handle) != status || TryGetIdentity(file) != identity)
            return 0;
        receipt = identity with
        {
            ChangeJournal = UnixReceiptDomain | fileSystem,
            ChangeSequence = changed,
            ReceiptMetadata = status.Digest()
        };
        return 0;
    }

    /// <summary>
    /// Zero when the last change (<paramref name="changedNanoseconds"/>) is at least one timestamp granularity, and
    /// at least one coarse timer tick, older than the coarse clock reading <paramref name="nowNanoseconds"/>, so any
    /// later change must carry another time stamp; otherwise the nanoseconds to wait, including one tick for the lag
    /// of the coarse clock. A last change far in the future (clock stepped back) yields <see cref="long.MaxValue"/>.
    /// </summary>
    internal static long ReceiptSettleDelay(long nowNanoseconds, long changedNanoseconds, long granularityNanoseconds,
        long tickNanoseconds)
    {
        long required = Math.Max(granularityNanoseconds, tickNanoseconds);
        long elapsed = nowNanoseconds - changedNanoseconds;
        if (elapsed >= required) return 0;
        // Multigrain kernels stamp a queried file with the fine clock, slightly ahead of the coarse one.
        if (elapsed < -ReceiptSettleLimitNanoseconds) return long.MaxValue;
        return required - elapsed + tickNanoseconds;
    }

    /// <summary>
    /// The coarsest step at which the filesystem may record a status-change time. XFS, Btrfs, F2FS, ZFS and tmpfs keep
    /// nanoseconds, as does an ext4 inode with room for a birth time. Otherwise (ext2/ext3-sized inodes, bcachefs with a
    /// configurable precision) the largest decimal unit that divides the recorded nanoseconds is assumed, so a
    /// whole-second time counts as one-second granularity instead of being rejected or trusted.
    /// </summary>
    internal static long ReceiptTimestampGranularity(uint fileSystem, long changedNanoseconds, bool hasBirthTime)
    {
        if (fileSystem is 0x5846_5342 or 0x9123_683E or 0xF2F5_2010 or 0x2FC1_2FC1 or 0x0102_1994
            || fileSystem == 0xEF53 && hasBirthTime)
            return 1;
        long unit = 1;
        while (unit < NanosecondsPerSecond && changedNanoseconds % (unit * 10) == 0) unit *= 10;
        return unit;
    }

    /// <summary>
    /// True when the name <paramref name="path"/> resolves through the same mount to the inode opened by
    /// <paramref name="file"/>. Mount ids are compared only within a session and are not part of the persisted version:
    /// they are reassigned at every boot, which would void every receipt after a restart.
    /// </summary>
    internal static bool UnixReceiptNameOnHandleMount(string path, FileStream file)
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64))
            return true;
        try
        {
            if (LinuxReceiptStat(file.SafeFileHandle, string.Empty, AtEmptyPath, StatxReceiptRequired | StatxMountId,
                    out LinuxReceiptStatx opened) != 0
                || LinuxReceiptStatPath(AtCurrentDirectory, path, AtSymlinkNoFollow, StatxReceiptRequired | StatxMountId,
                    out LinuxReceiptStatx named) != 0)
                return false;
            if (opened.Inode != named.Inode || opened.DeviceMajor != named.DeviceMajor || opened.DeviceMinor != named.DeviceMinor)
                return false;
            return (opened.Mask & named.Mask & StatxMountId) == 0 || opened.MountId == named.MountId;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or ObjectDisposedException)
        { return false; }
    }

    private static LinuxReceiptStatus? ReadLinuxReceiptStatus(SafeFileHandle file)
    {
        if (LinuxReceiptStat(file, string.Empty, AtEmptyPath, StatxReceiptRequired | StatxBirthTime, out LinuxReceiptStatx value) != 0
            || (value.Mask & StatxReceiptRequired) != StatxReceiptRequired || (value.Mode & UnixSpecialFileMask) != UnixRegularFileMode)
            return null;
        bool birth = (value.Mask & StatxBirthTime) != 0;
        return new(value.Inode, value.Size, value.Modified.Seconds, value.Modified.Nanoseconds, value.Changed.Seconds,
            value.Changed.Nanoseconds, value.Mode, value.Uid, value.Gid, value.Links,
            value.Attributes & value.AttributesMask & StatxPersistentAttributes,
            birth, birth ? value.Birth.Seconds : 0, birth ? value.Birth.Nanoseconds : 0);
    }

    /// <summary>
    /// A read lease is granted only while no process holds the file open for writing, which includes every shared
    /// writable mapping, and only to the file's owner. It is dropped at once. A lease break in between is signalled
    /// with SIGURG, ignored by default, instead of SIGIO, whose default action would end the process.
    /// </summary>
    private static bool HasNoLinuxWriter(SafeFileHandle file)
    {
        if (LinuxFcntl(file, FcntlSetSignal, UrgentSignal) != 0 || LinuxFcntl(file, FcntlSetLease, LeaseRead) != 0) return false;
        _ = LinuxFcntl(file, FcntlSetLease, LeaseRemove);
        return true;
    }

    private static long CoarseTick()
    {
        long tick = Volatile.Read(ref _coarseTick);
        if (tick != 0) return tick;
        bool known = LinuxClockResolution(CoarseRealtimeClock, out LinuxTimeSpec resolution) == 0
            && resolution.Seconds == 0 && resolution.Nanoseconds is > 0 and < NanosecondsPerSecond;
        tick = known ? resolution.Nanoseconds : -1;
        Volatile.Write(ref _coarseTick, tick);
        return tick;
    }

    private static long? ReadCoarseClock()
    {
        if (LinuxClockTime(CoarseRealtimeClock, out LinuxTimeSpec now) != 0
            || now.Seconds is < 0 or > long.MaxValue / NanosecondsPerSecond - 2 || now.Nanoseconds is < 0 or >= NanosecondsPerSecond)
            return null;
        return now.Seconds * NanosecondsPerSecond + now.Nanoseconds;
    }

    private static uint LinuxFileSystemType(SafeFileHandle file)
    {
        // struct statfs on 64-bit Linux starts with the 8-byte f_type and spans 120 bytes.
        byte[] buffer = new byte[256];
        return LinuxFStatFs(file, buffer) == 0 ? unchecked((uint)BinaryPrimitives.ReadInt64LittleEndian(buffer)) : 0;
    }

    /// <summary>
    /// Local Linux filesystems that keep fine-grained status-change times and stable device and inode numbers.
    /// Everything else, notably NFS, SMB/CIFS, FUSE (sshfs, ntfs-3g, rclone, …), 9p, Ceph and overlayfs, stays on hashing.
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

    private readonly record struct LinuxReceiptStatus(ulong Inode, long Size, long ModifiedSeconds, uint ModifiedNanoseconds,
        long ChangedSeconds, uint ChangedNanoseconds, ushort Mode, uint Uid, uint Gid, uint Links, ulong Attributes,
        bool HasBirthTime, long BirthSeconds, uint BirthNanoseconds)
    {
        internal bool Describes(RegularProfileFileIdentity identity) => Inode == unchecked((ulong)identity.Inode)
            && Size == identity.Size && ModifiedSeconds == identity.ModifiedSeconds && ModifiedNanoseconds == identity.ModifiedNanoseconds
            && ChangedSeconds == identity.ChangedSeconds && ChangedNanoseconds == identity.ChangedNanoseconds;

        internal ulong Digest()
        {
            Span<byte> bytes = stackalloc byte[48];
            BinaryPrimitives.WriteUInt16LittleEndian(bytes, Mode);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes[2..], HasBirthTime ? (ushort)1 : (ushort)0);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes[4..], Uid);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes[8..], Gid);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes[12..], Links);
            BinaryPrimitives.WriteUInt64LittleEndian(bytes[16..], Attributes);
            BinaryPrimitives.WriteInt64LittleEndian(bytes[24..], BirthSeconds);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes[32..], BirthNanoseconds);
            Span<byte> hash = stackalloc byte[32];
            SHA256.HashData(bytes, hash);
            return BinaryPrimitives.ReadUInt64LittleEndian(hash);
        }
    }

    // Linux UAPI's struct statx is fixed across x64 and arm64.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxReceiptStatx
    {
        [FieldOffset(0)] internal uint Mask;
        [FieldOffset(8)] internal ulong Attributes;
        [FieldOffset(16)] internal uint Links;
        [FieldOffset(20)] internal uint Uid;
        [FieldOffset(24)] internal uint Gid;
        [FieldOffset(28)] internal ushort Mode;
        [FieldOffset(32)] internal ulong Inode;
        [FieldOffset(40)] internal long Size;
        [FieldOffset(56)] internal ulong AttributesMask;
        [FieldOffset(80)] internal LinuxReceiptTime Birth;
        [FieldOffset(96)] internal LinuxReceiptTime Changed;
        [FieldOffset(112)] internal LinuxReceiptTime Modified;
        [FieldOffset(136)] internal uint DeviceMajor;
        [FieldOffset(140)] internal uint DeviceMinor;
        [FieldOffset(144)] internal ulong MountId;
    }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct LinuxReceiptTime
    {
        [FieldOffset(0)] internal long Seconds;
        [FieldOffset(8)] internal uint Nanoseconds;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LinuxTimeSpec
    {
        internal long Seconds;
        internal long Nanoseconds;
    }

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int LinuxReceiptStat(SafeFileHandle file, [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        int flags, uint mask, out LinuxReceiptStatx status);

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int LinuxReceiptStatPath(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        int flags, uint mask, out LinuxReceiptStatx status);

    [DllImport("libc", EntryPoint = "fstatfs", SetLastError = true)]
    private static extern int LinuxFStatFs(SafeFileHandle descriptor, [Out] byte[] buffer);

    [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static extern int LinuxFcntl(SafeFileHandle descriptor, int command, int argument);

    [DllImport("libc", EntryPoint = "clock_gettime")]
    private static extern int LinuxClockTime(int clock, out LinuxTimeSpec time);

    [DllImport("libc", EntryPoint = "clock_getres")]
    private static extern int LinuxClockResolution(int clock, out LinuxTimeSpec resolution);
}
