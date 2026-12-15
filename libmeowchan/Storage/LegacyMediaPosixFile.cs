using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using MeowChan.Http;
using MeowChan.Persistence;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Storage;

/// <summary>
/// Linux and Darwin legacy moves keep the chosen file and both directory objects open. The
/// kernel's exclusive rename still selects its source by name. Verify the object it actually
/// moved, and record a mismatched entry before attempting its non-replacing return.
/// </summary>
internal sealed class LegacyMediaPosixFile : ILegacyTrashFile
{
    private const int NoEntry = 2;
    private const int AtEmptyPath = 0x1000, AtSymlinkNoFollow = 0x100;
    private const int RegularMode = 0x8000, DirectoryMode = 0x4000, SymlinkMode = 0xA000, TypeMask = 0xF000;
    private const uint PrivateDirectoryMode = 0x1C0; // 0700
    private const uint AccessModeMask = 0xFFF; // 07777
    private const uint LinuxRequiredStatus = 0x3CF; // type, mode, nlink, uid, mtime, ctime, ino, size
    private const uint LinuxBirthTime = 0x800;
    private readonly LegacyTrashLocation _original;
    private readonly SafeFileHandle _directory;
    private readonly FileStream _file;

    private LegacyMediaPosixFile(LegacyTrashLocation original, SafeFileHandle directory, FileStream file,
        LegacyTrashFileEvidence evidence)
    {
        _original = original;
        _directory = directory;
        _file = file;
        Evidence = evidence;
    }

    public LegacyTrashFileEvidence Evidence { get; }
    internal static bool IsSupported => (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        && RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64;

    public bool CanParkUnder(string root, string rootIdentity)
    {
        using SafeFileHandle handle = OpenMatchingDirectory(root, rootIdentity);
        if (ReadHandle(handle).Identity.VolumeId != Evidence.Identity.VolumeId) return false;
        // Linux also rejects rename across bind mounts of the same device.
        return !OperatingSystem.IsLinux() || TryReadMountId(handle) == TryReadMountId(_directory);
    }

    internal static string CaptureDirectoryToken(string directory)
    {
        using SafeFileHandle handle = OpenDirectory(directory);
        return ProfileDirectoryIdentity.Capture(handle).RelocationToken;
    }

    internal static string CreateStageDirectory(string parentDirectory, string parentDirectoryToken, string stageName)
    {
        RequireName(stageName);
        if (!stageName.StartsWith(LegacyTrashEntry.StageNamePrefix, StringComparison.Ordinal))
            throw new InvalidDataException("A legacy trash stage needs a reserved stage name.");
        using SafeFileHandle parent = OpenMatchingDirectory(parentDirectory, parentDirectoryToken);
        FlushDirectory(parent);
        using SafeFileHandle child = CreatePrivateChild(parent, stageName);
        string token = ProfileDirectoryIdentity.Capture(child).RelocationToken;
        FlushDirectory(child);
        FlushDirectory(parent);
        EnsureDirectoryName(new(parentDirectory, parentDirectoryToken, stageName));
        using SafeFileHandle resolved = OpenMatchingDirectory(Path.Combine(parentDirectory, stageName), token);
        return token;
    }

    internal static SafeFileHandle CreatePrivateChild(SafeFileHandle parent, string name)
    {
        RequireName(name);
        if (MakeDirectoryAt(parent, name, PrivateDirectoryMode) != 0)
            throw NativeFailure("The private stage could not be created exclusively.", Marshal.GetLastPInvokeError());
        return TryOpenPrivateChild(parent, name) ?? throw new InvalidDataException("The private stage directory changed.");
    }

    internal static SafeFileHandle? TryOpenPrivateChild(SafeFileHandle parent, string name)
    {
        RequireName(name);
        int descriptor = OpenAt(parent, name, DirectoryFlags, 0);
        if (descriptor < 0 && Marshal.GetLastPInvokeError() == NoEntry) return null;
        SafeFileHandle child = CheckedHandle(descriptor);
        try
        {
            PosixStatus opened = RequirePrivateStage(child);
            if (opened.Identity.VolumeId != ReadHandle(parent).Identity.VolumeId || !SameEntry(ReadAt(parent, name), opened))
                throw new InvalidDataException("The private stage directory changed.");
            return child;
        }
        catch
        {
            child.Dispose();
            throw;
        }
    }

    internal static LegacyTrashEntryObservation Inspect(LegacyTrashLocation location)
    {
        RequireName(location.Name);
        using SafeFileHandle directory = OpenMatchingDirectory(location.AbsoluteDirectory, location.DirectoryIdentity);
        return Observe(ReadAt(directory, location.Name));
    }

    internal static bool IsStageEmpty(string directory, string directoryToken)
    {
        using SafeFileHandle stage = OpenMatchingDirectory(directory, directoryToken);
        PosixStatus before = RequirePrivateStage(stage);
        if (!HasOnlyEntries(stage)) return false;
        using SafeFileHandle resolved = OpenMatchingDirectory(directory, directoryToken);
        return RequirePrivateStage(stage) == before && RequirePrivateStage(resolved) == before;
    }

    internal static bool HasOnlyEntries(SafeFileHandle stage, string? first = null, string? second = null)
    {
        // Open a separate stream by the held directory object. Do not enumerate a re-resolved path.
        using SafeFileHandle listing = CheckedHandle(OpenAt(stage, ".", DirectoryFlags, 0));
        int descriptor = listing.DangerousGetHandle().ToInt32();
        // Intel Darwin's fdopendir must preload records in the inode64 layout used by .NET's readdir.
        IntPtr stream = OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.X64
            ? OpenDirectoryStreamInode64(descriptor)
            : OpenDirectoryStream(descriptor);
        if (stream == IntPtr.Zero)
            throw NativeFailure("The legacy trash stage could not be enumerated.", Marshal.GetLastPInvokeError());
        listing.SetHandleAsInvalid(); // fdopendir owns the descriptor on success.
        try
        {
            int result;
            while ((result = ReadDirectoryStream(stream, out DirectoryEntry entry)) == 0)
            {
                string? name = entry.NameLength < 0 ? Marshal.PtrToStringUTF8(entry.Name)
                    : Marshal.PtrToStringUTF8(entry.Name, entry.NameLength);
                if (name is null || (name is not ("." or "..") && name != first && name != second)) return false;
            }
            if (result != -1) throw NativeFailure("The legacy trash stage could not be read.", result);
            return true;
        }
        finally { _ = CloseDirectoryStream(stream); }
    }

    internal static ILegacyTrashFile? OpenVerified(LegacyTrashLocation location, LegacyTrashFileEvidence? expected,
        CancellationToken token)
    {
        RequireName(location.Name);
        token.ThrowIfCancellationRequested();
        SafeFileHandle? directory = OpenMatchingDirectory(location.AbsoluteDirectory, location.DirectoryIdentity);
        FileStream? file = null;
        try
        {
            if (ReadAt(directory, location.Name) is not { } entry) return null;
            if (entry.Kind != LegacyTrashEntryKind.Regular || entry.Links != 1)
                throw new InvalidDataException("Legacy trash requires a single-link regular original.");

            file = RegularProfileFile.OpenReadRelative(directory, location.Name);
            if (ReadHandle(file.SafeFileHandle) != entry)
                throw new InvalidDataException("The legacy original changed while it was opened.");
            LegacyTrashFileEvidence evidence = ReadEvidence(file, token);
            if ((expected is not null && evidence != expected) || ReadAt(directory, location.Name) != entry)
                throw new InvalidDataException("The legacy original changed while it was verified.");
            LegacyMediaPosixFile result = new(location, directory, file, evidence);
            directory = null;
            file = null;
            return result;
        }
        finally
        {
            file?.Dispose();
            directory?.Dispose();
        }
    }

    public LegacyTrashNativeResult RenameNoReplace(LegacyTrashLocation target,
        Action<LegacyTrashEntryObservation> recordDisplaced, CancellationToken token)
        => RenameNoReplace(target, recordDisplaced, token, beforeRename: null);

    internal LegacyTrashNativeResult RenameNoReplace(LegacyTrashLocation target,
        Action<LegacyTrashEntryObservation> recordDisplaced, CancellationToken token, Action? beforeRename)
    {
        ArgumentNullException.ThrowIfNull(recordDisplaced);
        RequireName(target.Name);
        using SafeFileHandle destination = OpenMatchingDirectory(target.AbsoluteDirectory, target.DirectoryIdentity);
        if (ReadHandle(destination).Identity.VolumeId != Evidence.Identity.VolumeId)
            throw new IOException("The legacy trash stage must be on the original filesystem.");
        if (_original.DirectoryIdentity == target.DirectoryIdentity && _original.Name == target.Name)
            throw new InvalidDataException("A legacy trash move needs a different destination name.");

        // Check directory syncing support before moving anything. The coordinator has already
        // made the forward intent durable and retains it on every uncertain outcome.
        FlushDirectory(_directory);
        FlushDirectory(destination);
        if (ReadEvidence(_file, token) != Evidence)
            throw new InvalidDataException("The held legacy original changed before the move.");
        EnsureDirectoryName(_original);
        EnsureDirectoryName(target);
        if (ReadAt(_directory, _original.Name) != ReadHandle(_file.SafeFileHandle))
            return new(LegacyTrashNativeOutcome.NotMoved);

        // A per-call test callback can deterministically exercise the remaining source-name race.
        beforeRename?.Invoke();
        token.ThrowIfCancellationRequested();
        bool moved = Rename(_directory, _original.Name, destination, target.Name);
        PosixStatus? captured = null;
        try
        {
            captured = ReadAt(destination, target.Name);
            if (!moved)
            {
                // A failed syscall can be ambiguous on a remote filesystem. Never return
                // a target entry on that basis alone, even if it is in our stage directory.
                bool stayed = SameEntry(ReadAt(_directory, _original.Name), ReadHandle(_file.SafeFileHandle));
                return stayed && captured?.Identity != Evidence.Identity
                    ? new(LegacyTrashNativeOutcome.NotMoved)
                    : new(LegacyTrashNativeOutcome.ReturnConflict, Observe(captured));
            }

            // After a successful rename, cancellation must not interrupt verification or a
            // safe attempted return. An unavailable observation leaves the journal unresolved.
            if (captured is { } actual && IsExpectedAt(destination, target.Name, actual))
            {
                FlushDirectory(_directory);
                FlushDirectory(destination);
                EnsureDirectoryName(_original);
                EnsureDirectoryName(target);
                if (ReadAt(destination, target.Name) == actual && ReadHandle(_file.SafeFileHandle) == actual
                    && !SameEntry(ReadAt(_directory, _original.Name), actual))
                    return new(LegacyTrashNativeOutcome.VerifiedMoved);
            }
            return ReturnDisplaced(destination, target, captured, recordDisplaced);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new(LegacyTrashNativeOutcome.ReturnConflict, captured is null ? null : Observe(captured));
        }
    }

    private bool IsExpectedAt(SafeFileHandle target, string name, PosixStatus captured)
    {
        if (captured.Kind != LegacyTrashEntryKind.Regular || captured.Identity != Evidence.Identity
            || captured.Length != Evidence.Length || captured.Links != Evidence.LinkCount
            || ReadHandle(_file.SafeFileHandle) != captured) return false;
        try
        {
            return ReadEvidence(_file, CancellationToken.None) == Evidence
                && ReadAt(target, name) == captured && ReadHandle(_file.SafeFileHandle) == captured;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
    }

    private LegacyTrashNativeResult ReturnDisplaced(SafeFileHandle destination, LegacyTrashLocation target,
        PosixStatus? captured, Action<LegacyTrashEntryObservation> recordDisplaced)
    {
        LegacyTrashEntryObservation displaced = Observe(captured);
        recordDisplaced(displaced);
        if (captured is not { } entry) return new(LegacyTrashNativeOutcome.ReturnConflict, displaced);
        EnsureDirectoryName(_original);
        EnsureDirectoryName(target);
        if (!SameEntry(ReadAt(destination, target.Name), entry)
            || !Rename(destination, target.Name, _directory, _original.Name))
            return new(LegacyTrashNativeOutcome.ReturnConflict, displaced);

        FlushDirectory(destination);
        FlushDirectory(_directory);
        EnsureDirectoryName(_original);
        EnsureDirectoryName(target);
        return SameEntry(ReadAt(_directory, _original.Name), entry) && ReadAt(destination, target.Name) is null
            ? new(LegacyTrashNativeOutcome.MismatchReturned, displaced)
            : new(LegacyTrashNativeOutcome.ReturnConflict, displaced);
    }

    public void Purge() => throw new PlatformNotSupportedException(
        "POSIX cannot exclusively unlink this opened original by file identity.");

    internal static void CheckOrPurgeParked(LegacyTrashEntry parked, Action? commitIntent, CancellationToken token)
    {
        if (parked.Phase != LegacyTrashPhase.Parked) throw new LegacyTrashRecoveryRequiredException();
        LegacyTrashService.ValidateSnapshot(parked.Snapshot);
        const string name = "payload";
        var snapshot = parked.Snapshot;
        using SafeFileHandle root = OpenMatchingDirectory(snapshot.Root, snapshot.RootIdentity);
        using SafeFileHandle stage = TryOpenPrivateChild(root, parked.StageName)
            ?? throw new LegacyTrashRecoveryRequiredException();
        using SafeFileHandle original = OpenMatchingDirectory(snapshot.Original.AbsoluteDirectory, snapshot.Original.DirectoryIdentity);
        LegacyTrashFileEvidence expected = snapshot.Evidence;
        if (ProfileDirectoryIdentity.Capture(stage).RelocationToken != parked.StageIdentity
            || ReadHandle(stage).Identity.VolumeId != expected.Identity.VolumeId)
            throw new LegacyTrashRecoveryRequiredException();

        RequireLocalVolume(root, original);
        RequireAttachedStage();
        if (ReadAt(stage, name) is not { Kind: LegacyTrashEntryKind.Regular, Links: 1 } entry
            || entry.Identity != expected.Identity || entry.Length != expected.Length)
            throw new LegacyTrashRecoveryRequiredException();
        using FileStream file = RegularProfileFile.OpenReadRelative(stage, name);
        if (ReadHandle(file.SafeFileHandle) != entry || ReadEvidence(file, token) != expected)
            throw new LegacyTrashRecoveryRequiredException();

        VerifyNamesAndIdentity();
        if (commitIntent == null) return;

        // Test syncing support before recording intent, then repeat validation at the destructive boundary.
        FlushDirectory(stage);
        commitIntent();
        // After the durable intent, finish verification and deletion even if the caller cancels.
        if (ReadEvidence(file, CancellationToken.None) != expected) throw new LegacyTrashRecoveryRequiredException();
        VerifyNamesAndIdentity();
        // The owned 0700 stage is the deletion boundary. Linux may not supply a birth ID:
        // the held file, length and SHA-256 are checked again after recording the intent.
        // A same-UID writer can still race this name-based syscall. An ambiguous result
        // must never commit a tombstone.
        if (UnlinkAt(stage, name, 0) != 0)
            throw NativeFailure("The verified legacy trash payload could not be removed.", Marshal.GetLastPInvokeError());
        if (ReadHandle(file.SafeFileHandle) is not { Links: 0 } removed || removed.Identity != expected.Identity)
            throw new LegacyTrashRecoveryRequiredException();
        FlushDirectory(stage);
        RequireAttachedStage();
        if (ReadAt(stage, name) is not null) throw new LegacyTrashRecoveryRequiredException();

        void VerifyNamesAndIdentity()
        {
            RequireAttachedStage();
            using var namedRoot = OpenMatchingDirectory(snapshot.Root, snapshot.RootIdentity);
            using var namedOriginal = OpenMatchingDirectory(snapshot.Original.AbsoluteDirectory, snapshot.Original.DirectoryIdentity);
            RequireLocalVolume(namedRoot, namedOriginal);
            if (OperatingSystem.IsLinux() && ReadLinuxPurgeMountId(file.SafeFileHandle) != ReadLinuxPurgeMountId(stage))
                throw new LegacyTrashRecoveryRequiredException();
            RequireVacantOriginal();
            if (ReadHandle(file.SafeFileHandle) != entry || ReadAt(stage, name) != entry)
                throw new LegacyTrashRecoveryRequiredException();
        }

        void RequireAttachedStage()
        {
            using SafeFileHandle resolvedRoot = OpenMatchingDirectory(snapshot.Root, snapshot.RootIdentity);
            PosixStatus status = RequirePrivateStage(stage);
            if (!SameEntry(ReadAt(root, parked.StageName), status) || !HasOnlyEntries(stage, name)
                || RequirePrivateStage(stage) != status || ReadAt(root, parked.StageName) != status)
                throw new LegacyTrashRecoveryRequiredException();
        }

        void RequireLocalVolume(SafeFileHandle namedRoot, SafeFileHandle namedOriginal)
        {
            bool local;
            if (OperatingSystem.IsLinux())
            {
                ulong mount = ReadLinuxPurgeMountId(root);
                local = mount == ReadLinuxPurgeMountId(original) && mount == ReadLinuxPurgeMountId(stage)
                    && mount == ReadLinuxPurgeMountId(namedRoot) && mount == ReadLinuxPurgeMountId(namedOriginal)
                    && mount == ReadLinuxPurgeMountId(root, parked.StageName) && mount == ReadLinuxPurgeMountId(stage, name)
                    && IsLocalLinuxPurgeMount(File.ReadLines("/proc/self/mountinfo"), mount);
            }
            else
            {
                local = ProfileStorageClass.IsLocalDarwinPurgeVolume(namedRoot)
                    && ProfileStorageClass.IsLocalDarwinPurgeVolume(namedOriginal)
                    && ProfileStorageClass.IsLocalDarwinPurgeVolume(stage);
            }
            if (!local) throw new LegacyTrashRecoveryRequiredException();
        }

        void RequireVacantOriginal()
        {
            EnsureDirectoryName(snapshot.Original);
            if (ReadAt(original, snapshot.Original.Name) is not null) throw new LegacyTrashNameConflictException();
        }
    }

    private static ulong ReadLinuxPurgeMountId(SafeFileHandle directory, string? name = null) =>
        TryReadMountId(directory, name) ?? throw new LegacyTrashRecoveryRequiredException();

    private static ulong? TryReadMountId(SafeFileHandle directory, string? name = null)
    {
        const uint mountIdMask = 0x1000;
        if (LinuxStatx(directory, name ?? string.Empty, name == null ? AtEmptyPath : AtSymlinkNoFollow, mountIdMask, out var status) != 0
            || (status.Mask & mountIdMask) == 0 || status.MountId == 0)
            return null;
        return status.MountId;
    }

    internal readonly record struct LinuxMountDirectory(string Device, string FileSystemRoot, string MountPoint);

    internal static IReadOnlyList<LinuxMountDirectory> ParseLinuxMountDirectories(IEnumerable<string> lines)
    {
        List<LinuxMountDirectory> mounts = new();
        foreach (string line in lines)
        {
            string[] fields = line.Split(' ');
            if (fields.Length < 10 || !fields[4].StartsWith('/'))
                throw new InvalidDataException("A Linux mount directory could not be verified.");
            // Namespace handles are mounted files, with roots such as net:[4026531992].
            // They cannot contain a directory from a recursive source.
            if (!fields[3].StartsWith('/'))
            {
                int separator = Array.IndexOf(fields, "-", 6);
                if (separator >= 0 && separator + 1 < fields.Length && fields[separator + 1] == "nsfs") continue;
                throw new InvalidDataException("A Linux mount directory could not be verified.");
            }
            mounts.Add(new(fields[2], Decode(fields[3]), Decode(fields[4])));
        }
        if (mounts.Count == 0) throw new InvalidDataException("The Linux mount inventory is unavailable.");
        return mounts;

        static string Decode(string path) => path.Replace(@"\040", " ", StringComparison.Ordinal)
            .Replace(@"\011", "\t", StringComparison.Ordinal).Replace(@"\012", "\n", StringComparison.Ordinal)
            .Replace(@"\134", "\\", StringComparison.Ordinal);
    }

    internal static bool LinuxMountSharesDirectory(IReadOnlyList<LinuxMountDirectory> mounts,
        string registeredRoot, string target, bool recursive)
    {
        var targetMounts = VisibleMounts(target);
        var rootMounts = VisibleMounts(registeredRoot);
        foreach (var targetMount in targetMounts)
        {
            string targetLocation = LocalPath(targetMount, target);
            if (rootMounts.Any(root => root.Device == targetMount.Device
                && (recursive ? Under(LocalPath(root, registeredRoot), targetLocation)
                    : LocalPath(root, registeredRoot) == targetLocation)))
                return true;
            if (recursive && mounts.Any(mount => mount.Device == targetMount.Device
                && Under(registeredRoot, mount.MountPoint) && Under(mount.FileSystemRoot, targetLocation)))
                return true;
        }
        return false;

        LinuxMountDirectory[] VisibleMounts(string path)
        {
            var covering = mounts.Where(mount => Under(mount.MountPoint, path)).ToArray();
            if (covering.Length == 0) throw new InvalidDataException("A Linux mount directory was not found.");
            int longest = covering.Max(mount => mount.MountPoint.Length);
            return covering.Where(mount => mount.MountPoint.Length == longest).ToArray();
        }

        static string LocalPath(LinuxMountDirectory mount, string path) => path == mount.MountPoint
            ? mount.FileSystemRoot : Path.Combine(mount.FileSystemRoot, Path.GetRelativePath(mount.MountPoint, path));

        static bool Under(string root, string path) => path == root || root == "/" || path.StartsWith(root + "/", StringComparison.Ordinal);
    }

    internal static bool IsLocalLinuxPurgeMount(IEnumerable<string> mountInfo, ulong mountId)
    {
        string id = mountId.ToString(CultureInfo.InvariantCulture);
        bool found = false;
        foreach (string line in mountInfo)
        {
            string[] fields = line.Split(' ');
            if (fields[0] != id) continue;
            // A Linux Btrfs subvolume mounted at its own root is equivalent to a whole filesystem here.
            // A bind of a directory inside that subvolume has a different mount root.
            if (found || fields.Length < 10 || !fields[4].StartsWith('/')
                || Array.IndexOf(fields[5].Split(','), "rw") < 0)
                return false;
            int separator = Array.IndexOf(fields, "-", 6);
            if (separator < 0 || separator + 3 >= fields.Length
                || fields[separator + 1] is not ("ext2" or "ext3" or "ext4" or "xfs" or "f2fs" or "btrfs" or "zfs" or "bcachefs" or "tmpfs"))
                return false;
            string[] options = fields[separator + 3].Split(',');
            if (!options.Contains("rw", StringComparer.Ordinal)
                || fields[3] != "/" && (fields[separator + 1] != "btrfs"
                    || !options.Contains("subvol=" + fields[3], StringComparer.Ordinal)
                    || !options.Any(option => option.StartsWith("subvolid=", StringComparison.Ordinal)
                        && ulong.TryParse(option.AsSpan("subvolid=".Length), NumberStyles.None, CultureInfo.InvariantCulture, out ulong number)
                        && number > 0)))
                return false;
            found = true;
        }
        return found;
    }

    public void Dispose()
    {
        try { _file.Dispose(); }
        finally { _directory.Dispose(); }
    }

    private static LegacyTrashFileEvidence ReadEvidence(FileStream file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        PosixStatus before = ReadHandle(file.SafeFileHandle);
        if (before.Kind != LegacyTrashEntryKind.Regular || before.Links != 1 || before.Length < 0)
            throw new InvalidDataException("Legacy trash requires a single-link regular original.");
        SafeFileHandle handle = file.SafeFileHandle;
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        SourceCounters counters = TransferMeter.For(TransferMeter.LocalKey);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            long offset = 0;
            while (offset < before.Length)
            {
                token.ThrowIfCancellationRequested();
                int read = RandomAccess.Read(handle, buffer.AsSpan(0, (int)Math.Min(buffer.Length, before.Length - offset)), offset);
                if (read == 0) throw new InvalidDataException("The legacy original ended during verification.");
                Interlocked.Add(ref counters.DiskRead, read);
                hash.AppendData(buffer, 0, read);
                offset += read;
            }
            int extra = RandomAccess.Read(handle, buffer.AsSpan(0, 1), offset);
            if (extra > 0) Interlocked.Add(ref counters.DiskRead, extra);
            if (extra != 0 || ReadHandle(handle) != before)
                throw new InvalidDataException("The legacy original changed during verification.");
            return new(before.Identity, before.Length, Convert.ToHexString(hash.GetHashAndReset()), before.Links);
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static void EnsureDirectoryName(LegacyTrashLocation location)
    {
        using SafeFileHandle directory = OpenMatchingDirectory(location.AbsoluteDirectory, location.DirectoryIdentity);
    }

    private static SafeFileHandle OpenMatchingDirectory(string path, string expected)
    {
        SafeFileHandle directory = OpenDirectory(path);
        try
        {
            if (ProfileDirectoryIdentity.Capture(directory).RelocationToken != expected)
                throw new InvalidDataException("The legacy trash directory identity changed.");
            if (Path.GetFileName(Path.TrimEndingDirectorySeparator(path)).StartsWith(LegacyTrashEntry.StageNamePrefix,
                StringComparison.OrdinalIgnoreCase))
                RequirePrivateStage(directory);
            return directory;
        }
        catch
        {
            directory.Dispose();
            throw;
        }
    }

    private static PosixStatus RequirePrivateStage(SafeFileHandle directory)
    {
        PosixStatus status = ReadHandle(directory);
        if (status.Kind != LegacyTrashEntryKind.Directory || status.Uid != EffectiveUserId()
            || (status.Mode & AccessModeMask) != PrivateDirectoryMode
            || (OperatingSystem.IsMacOS() && DarwinHasExtendedAcl(directory)))
            throw new InvalidDataException("The legacy trash stage directory is not private.");
        return status;
    }

    private static bool DarwinHasExtendedAcl(SafeFileHandle directory)
    {
        // A Darwin directory can inherit an ACL granting access in addition to the 0700 mode.
        // Refuse an attached ACL or an unsuccessful descriptor-bound ACL query.
        IntPtr security = DarwinFileSecInit();
        if (security == IntPtr.Zero)
            throw NativeFailure("The legacy trash stage security could not be inspected.", Marshal.GetLastPInvokeError());
        try
        {
            int rc = RuntimeInformation.ProcessArchitecture == Architecture.X64
                ? DarwinFStatSecurityInode64(directory, out _, security)
                : DarwinFStatSecurity(directory, out _, security);
            if (rc != 0 || DarwinFileSecQuery(security, 5 /* FILESEC_ACL */, out int hasAcl) != 0)
                throw NativeFailure("The legacy trash stage security could not be inspected.", Marshal.GetLastPInvokeError());
            return hasAcl != 0;
        }
        finally { DarwinFileSecFree(security); }
    }

    private static SafeFileHandle OpenDirectory(string path)
    {
        if (!IsSupported)
            throw new PlatformNotSupportedException("The legacy trash POSIX backend requires Linux or macOS on x64 or arm64.");
        if (!Path.IsPathFullyQualified(path) || path.Contains('\0'))
            throw new InvalidDataException("Legacy trash requires an absolute directory.");
        SafeFileHandle current = CheckedHandle(Open("/", DirectoryFlags, 0));
        try
        {
            foreach (string part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part is "." or "..") throw new InvalidDataException("A normalized legacy trash directory is required.");
                SafeFileHandle child = CheckedHandle(OpenAt(current, part, DirectoryFlags, 0));
                current.Dispose();
                current = child;
            }
            return current;
        }
        catch
        {
            current.Dispose();
            throw;
        }
    }

    private static int DirectoryFlags => OperatingSystem.IsMacOS() ? 0x100000 | 0x100 | 0x1000000
        : (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 0x4000 | 0x8000 : 0x10000 | 0x20000) | 0x80000;

    private static SafeFileHandle CheckedHandle(int fd) => fd >= 0 ? new((IntPtr)fd, ownsHandle: true)
        : throw NativeFailure("The legacy trash directory could not be pinned without following its name.", Marshal.GetLastPInvokeError());

    private static void RequireName(string name)
    {
        if (string.IsNullOrEmpty(name) || name is "." or ".." || name.IndexOfAny(['/', '\\', ':', '\0']) >= 0)
            throw new InvalidDataException("Legacy trash requires a single native entry name.");
    }

    private static bool Rename(SafeFileHandle source, string sourceName, SafeFileHandle target, string targetName) =>
        PosixExclusiveRename.Move(source, sourceName, target, targetName) == 0;

    private static void FlushDirectory(SafeFileHandle directory)
        => ProfileDirectoryIdentity.FlushPosixDirectory(directory);

    private static IOException NativeFailure(string message, int error) => new($"{message} (native error {error})");

    private static bool SameEntry(PosixStatus? observed, PosixStatus expected) =>
        observed is { } known && known.Kind == expected.Kind && known.Identity == expected.Identity;

    private static LegacyTrashEntryObservation Observe(PosixStatus? status) => status is { } known
        ? new(known.Kind, known.Identity) : new(LegacyTrashEntryKind.Missing, null);

    // System.Native in .NET 10 only exposes UF_HIDDEN. Read SF_DATALESS from the
    // real Darwin metadata to avoid implicitly fetching an optional local-copy source.
    internal static bool IsMaterializedDarwinFile(SafeFileHandle directory, string? name, bool distinguishMissing = false)
    {
        const int noFollow = 0x20;
        const uint dataless = 0x40000000;
        bool intel = RuntimeInformation.ProcessArchitecture == Architecture.X64;
        DarwinStatus status;
        int result = name == null
            ? (intel ? DarwinFStatInode64(directory, out status) : DarwinFStat(directory, out status))
            : (intel ? DarwinFStatAtInode64(directory, name, out status, noFollow) : DarwinFStatAt(directory, name, out status, noFollow));
        if (result != 0 && distinguishMissing && name != null && Marshal.GetLastPInvokeError() == NoEntry)
            throw new FileNotFoundException("The saved file is missing.");
        return result == 0 && (status.Mode & TypeMask) == RegularMode && (status.Flags & dataless) == 0;
    }

    private static PosixStatus ReadHandle(SafeFileHandle file) =>
        ReadStatus(file, null) ?? throw new InvalidDataException("The held legacy trash object could not be identified.");

    internal static bool HasSingleLink(SafeFileHandle file) => ReadHandle(file).Links == 1;

    private static PosixStatus? ReadAt(SafeFileHandle directory, string name) => ReadStatus(directory, name);

    private static PosixStatus? ReadStatus(SafeFileHandle file, string? name)
    {
        int rc;
        if (OperatingSystem.IsLinux())
        {
            rc = LinuxStatx(file, name ?? string.Empty, name is null ? AtEmptyPath : AtSymlinkNoFollow,
                LinuxRequiredStatus | LinuxBirthTime, out LinuxStatus value);
            if (rc == 0)
            {
                if ((value.Mask & LinuxRequiredStatus) != LinuxRequiredStatus || value.Inode == 0)
                    throw new InvalidDataException("The filesystem did not supply the required legacy trash identity.");
                string volume = FormattableString.Invariant($"linux:{value.DeviceMajor:x8}:{value.DeviceMinor:x8}");
                return PosixStatus.Create(volume, value.Inode, value.Mode, value.Uid, value.Links, value.Length,
                    value.Modified, value.Changed, (value.Mask & LinuxBirthTime) != 0 ? value.Birth : null);
            }
        }
        else
        {
            const int noFollow = 0x20;
            bool intel = RuntimeInformation.ProcessArchitecture == Architecture.X64;
            DarwinStatus value;
            rc = name is null
                ? (intel ? DarwinFStatInode64(file, out value) : DarwinFStat(file, out value))
                : (intel ? DarwinFStatAtInode64(file, name, out value, noFollow) : DarwinFStatAt(file, name, out value, noFollow));
            if (rc == 0)
            {
                if (value.Inode == 0) throw new InvalidDataException("macOS did not supply the legacy trash inode.");
                return PosixStatus.Create(FormattableString.Invariant($"darwin:{value.Device:x8}"), value.Inode, value.Mode,
                    value.Uid, value.Links, value.Length, value.Modified, value.Changed, value.Birth == default ? null : value.Birth);
            }
        }
        int error = Marshal.GetLastPInvokeError();
        if (name is not null && error == NoEntry) return null;
        throw NativeFailure("A legacy trash entry could not be identified without following links.", error);
    }

    private readonly record struct PosixStatus(LegacyTrashObjectId Identity, LegacyTrashEntryKind Kind, uint Mode,
        uint Uid, uint Links, long Length, NativeTime Modified, NativeTime Changed)
    {
        internal static PosixStatus Create(string device, ulong inode, uint mode, uint uid, uint links, long length,
            NativeTime modified, NativeTime changed, NativeTime? birth)
        {
            LegacyTrashObjectId id = new(device, FormattableString.Invariant($"{inode:x16}"),
                birth is { } time ? FormattableString.Invariant($"{time.Seconds:x16}:{time.Nanoseconds:x16}") : null);
            LegacyTrashEntryKind kind = (mode & TypeMask) switch
            {
                RegularMode => LegacyTrashEntryKind.Regular,
                DirectoryMode => LegacyTrashEntryKind.Directory,
                SymlinkMode => LegacyTrashEntryKind.SymbolicLink,
                _ => LegacyTrashEntryKind.Other
            };
            return new(id, kind, mode, uid, links, length, modified, changed);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativeTime(long Seconds, long Nanoseconds);

    [StructLayout(LayoutKind.Sequential)]
    private struct DirectoryEntry
    {
        internal IntPtr Name;
        internal int NameLength, InodeType;
    }

    // Linux UAPI's statx layout is fixed across x64 and arm64.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxStatus
    {
        [FieldOffset(0)] internal uint Mask;
        [FieldOffset(16)] internal uint Links;
        [FieldOffset(20)] internal uint Uid;
        [FieldOffset(28)] internal ushort Mode;
        [FieldOffset(32)] internal ulong Inode;
        [FieldOffset(40)] internal long Length;
        [FieldOffset(80)] internal LinuxTime Birth;
        [FieldOffset(96)] internal LinuxTime Changed;
        [FieldOffset(112)] internal LinuxTime Modified;
        [FieldOffset(136)] internal uint DeviceMajor;
        [FieldOffset(140)] internal uint DeviceMinor;
        [FieldOffset(144)] internal ulong MountId;
    }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct LinuxTime
    {
        [FieldOffset(0)] internal long Seconds;
        [FieldOffset(8)] internal uint Nanoseconds;
        public static implicit operator NativeTime(LinuxTime value) => new(value.Seconds, value.Nanoseconds);
    }

    // Darwin LP64 inode64 struct stat. macOS x64 uses the suffixed symbols; arm64
    // has only the inode64 layout and exports the unsuffixed names.
    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct DarwinStatus
    {
        [FieldOffset(0)] internal uint Device;
        [FieldOffset(4)] internal ushort Mode;
        [FieldOffset(6)] internal ushort Links;
        [FieldOffset(8)] internal ulong Inode;
        [FieldOffset(16)] internal uint Uid;
        [FieldOffset(48)] internal NativeTime Modified;
        [FieldOffset(64)] internal NativeTime Changed;
        [FieldOffset(80)] internal NativeTime Birth;
        [FieldOffset(96)] internal long Length;
        [FieldOffset(116)] internal uint Flags;
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, int mode);

    [DllImport("libc", EntryPoint = "openat", SetLastError = true)]
    private static extern int OpenAt(SafeFileHandle parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags, int mode);

    [DllImport("libc", EntryPoint = "mkdirat", SetLastError = true)]
    private static extern int MakeDirectoryAt(SafeFileHandle parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, uint mode);

    [DllImport("libc", EntryPoint = "unlinkat", SetLastError = true)]
    private static extern int UnlinkAt(SafeFileHandle parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags);

    [DllImport("libc", EntryPoint = "fdopendir", SetLastError = true)]
    private static extern IntPtr OpenDirectoryStream(int descriptor);

    [DllImport("libc", EntryPoint = "fdopendir$INODE64", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr OpenDirectoryStreamInode64(int descriptor);

    [DllImport("System.Native", EntryPoint = "SystemNative_ReadDir")]
    private static extern int ReadDirectoryStream(IntPtr directory, out DirectoryEntry entry);

    [DllImport("System.Native", EntryPoint = "SystemNative_CloseDir")]
    private static extern int CloseDirectoryStream(IntPtr directory);

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint EffectiveUserId();

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int LinuxStatx(SafeFileHandle file, [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        int flags, uint mask, out LinuxStatus status);

    [DllImport("libc", EntryPoint = "fstat", SetLastError = true)]
    private static extern int DarwinFStat(SafeFileHandle file, out DarwinStatus status);

    [DllImport("libc", EntryPoint = "fstat$INODE64", SetLastError = true)]
    private static extern int DarwinFStatInode64(SafeFileHandle file, out DarwinStatus status);

    [DllImport("libc", EntryPoint = "fstatat", SetLastError = true)]
    private static extern int DarwinFStatAt(SafeFileHandle file, [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        out DarwinStatus status, int flags);

    [DllImport("libc", EntryPoint = "fstatat$INODE64", SetLastError = true)]
    private static extern int DarwinFStatAtInode64(SafeFileHandle file, [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        out DarwinStatus status, int flags);

    [DllImport("libc", EntryPoint = "filesec_init", SetLastError = true)]
    private static extern IntPtr DarwinFileSecInit();

    [DllImport("libc", EntryPoint = "filesec_free")]
    private static extern void DarwinFileSecFree(IntPtr security);

    [DllImport("libc", EntryPoint = "filesec_query_property", SetLastError = true)]
    private static extern int DarwinFileSecQuery(IntPtr security, int property, out int present);

    [DllImport("libc", EntryPoint = "fstatx_np", SetLastError = true)]
    private static extern int DarwinFStatSecurity(SafeFileHandle file, out DarwinStatus status, IntPtr security);

    [DllImport("libc", EntryPoint = "fstatx_np$INODE64", SetLastError = true)]
    private static extern int DarwinFStatSecurityInode64(SafeFileHandle file, out DarwinStatus status, IntPtr security);
}
