using System;
using System.Buffers;
using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using MeowChan.Http;
using MeowChan.Persistence;
using Microsoft.Win32.SafeHandles;
using static MeowChan.Persistence.RegularProfileFile;

namespace MeowChan.Storage;

[SupportedOSPlatform("windows")]
internal sealed class LegacyMediaWindowsFile : ILegacyTrashFile
{
    private const uint ReadData = 0x0001, AddFile = 0x0002, AddSubdirectory = 0x0004, Traverse = 0x0020,
        ReadAttributes = 0x0080, Delete = 0x00010000, ReadControl = 0x00020000, Synchronize = 0x00100000;
    private const uint ShareReadWrite = 3, ShareAll = 7;
    private const uint Open = 1, Create = 2, DirectoryFile = 1, NonDirectoryFile = 0x40,
        SynchronousIo = 0x20, OpenReparsePoint = 0x00200000, BackupSemantics = 0x02000000;
    private const int NoSuchFile = unchecked((int)0xc000000f), NameNotFound = unchecked((int)0xc0000034),
        NameCollision = unchecked((int)0xc0000035), NoMoreFiles = unchecked((int)0x80000006);
    private const int FileRenameInformation = 10, FileNamesInformation = 12, FileDispositionInfoEx = 21;
    private const uint PosixDelete = 0x1 | 0x2 | 0x4; // DELETE, POSIX_SEMANTICS, FORCE_IMAGE_SECTION_CHECK
    private const uint SymbolicLinkTag = 0xa000000c;

    private readonly SafeFileHandle _directory;
    private readonly SafeFileHandle _file;
    private readonly string _name;
    private readonly FileVersion _version;
    private readonly bool _confirmed;
    private bool _finished;

    public LegacyTrashFileEvidence Evidence { get; }

    private LegacyMediaWindowsFile(SafeFileHandle directory, SafeFileHandle file, string name, FileVersion version,
        LegacyTrashFileEvidence evidence, bool confirmed)
        => (_directory, _file, _name, _version, Evidence, _confirmed) = (directory, file, name, version, evidence, confirmed);

    public bool CanParkUnder(string root, string rootIdentity)
    {
        using SafeFileHandle handle = OpenDirectory(root, 0, rootIdentity);
        return ReadIdentity(handle).VolumeId == Evidence.Identity.VolumeId;
    }

    internal static string CaptureDirectoryToken(string directory)
    {
        using SafeFileHandle handle = OpenDirectory(directory, 0, expectedToken: null, captureIdentity: true);
        return DirectoryToken(ReadIdentity(handle));
    }

    internal static string CreateStageDirectory(string parentDirectory, string parentDirectoryToken, string stageName)
    {
        using SafeFileHandle parent = OpenDirectory(parentDirectory, AddSubdirectory, parentDirectoryToken);
        using WindowsIdentity user = WindowsIdentity.GetCurrent();
        SecurityIdentifier owner = user.User ?? throw new IOException("The trash directory owner is unavailable.");
        DirectorySecurity permissions = new();
        permissions.SetOwner(owner);
        permissions.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        permissions.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        byte[] security = permissions.GetSecurityDescriptorBinaryForm();
        GCHandle descriptor = GCHandle.Alloc(security, GCHandleType.Pinned);
        try
        {
            using SafeFileHandle stage = OpenRelative(parent, stageName, ReadAttributes | Traverse | Synchronize,
                ShareReadWrite, Create, DirectoryFile, descriptor.AddrOfPinnedObject())
                ?? throw new IOException("The private trash directory was not created.");
            RequireDirectory(stage);
            return DirectoryToken(ReadIdentity(stage));
        }
        finally { descriptor.Free(); }
    }

    internal static LegacyTrashEntryObservation Inspect(LegacyTrashLocation location)
    {
        using SafeFileHandle directory = OpenDirectory(location.AbsoluteDirectory, 0, location.DirectoryIdentity);
        return InspectRelative(directory, location.Name);
    }

    internal static bool IsStageEmpty(string directory, string directoryToken)
    {
        // For a directory, ReadData is FILE_LIST_DIRECTORY. The handle pins the recorded stage and denies deletion.
        using SafeFileHandle stage = OpenDirectory(directory, ReadData | Synchronize, directoryToken);
        return HasOnlyEntries(stage);
    }

    private static bool HasOnlyEntries(SafeFileHandle stage, bool allowPayload = false)
    {
        WindowsFileBasicInfo before = ReadBasic(stage);
        byte[] names = new byte[1024];
        for (int attempt = 0; attempt < (allowPayload ? 4 : 3); attempt++)
        {
            int status = NtQueryDirectoryFile(stage, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out IoStatusBlock info,
                names, (uint)names.Length, FileNamesInformation, returnSingleEntry: true, IntPtr.Zero, restartScan: attempt == 0);
            if (status == NoMoreFiles || (attempt == 0 && status == NoSuchFile))
            {
                WindowsFileBasicInfo after = ReadBasic(stage);
                return after.ChangeTime == before.ChangeTime && after.LastWriteTime == before.LastWriteTime
                    && after.FileAttributes == before.FileAttributes;
            }
            if (status != 0)
                throw NativeError("The legacy trash stage could not be enumerated.", unchecked((int)RtlNtStatusToDosError(status)));
            const int headerSize = 12;
            long written = info.Information.ToInt64();
            int length = BinaryPrimitives.ReadInt32LittleEndian(names.AsSpan(8, 4));
            if (written < headerSize || written > names.Length || length <= 0 || length > written - headerSize || (length & 1) != 0)
                throw new InvalidDataException("The legacy trash stage returned an incomplete entry name.");
            ReadOnlySpan<byte> name = names.AsSpan(headerSize, length);
            if (name is not ([0x2e, 0] or [0x2e, 0, 0x2e, 0])
                && !(allowPayload && name is [0x70, 0, 0x61, 0, 0x79, 0, 0x6c, 0, 0x6f, 0, 0x61, 0, 0x64, 0]))
                return false;
        }
        return false;
    }

    internal static LegacyMediaWindowsFile? OpenVerified(LegacyTrashLocation location, LegacyTrashFileEvidence? expected,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        SafeFileHandle? directory = null, file = null;
        try
        {
            directory = OpenDirectory(location.AbsoluteDirectory, expected is null ? 0 : AddFile, location.DirectoryIdentity);
            file = OpenRelative(directory, location.Name, ReadAttributes | ReadData | Delete | Synchronize, 0,
                Open, NonDirectoryFile);
            if (file is null) return null;
            (FileVersion version, LegacyTrashFileEvidence evidence) = ReadEvidence(file, token);
            if (expected is not null && expected != evidence)
                throw new InvalidDataException("The selected file has changed since confirmation.");
            LegacyMediaWindowsFile bound = new(directory, file, location.Name, version, evidence, expected is not null);
            directory = null;
            file = null;
            return bound;
        }
        finally
        {
            file?.Dispose();
            directory?.Dispose();
        }
    }

    public LegacyTrashNativeResult RenameNoReplace(LegacyTrashLocation target,
        Action<LegacyTrashEntryObservation> recordDisplaced, CancellationToken token)
    {
        // Unlike the POSIX name-based operations, the Windows request cannot displace a source entry.
        RequireConfirmedFile();
        using SafeFileHandle destination = OpenDirectory(target.AbsoluteDirectory, AddFile, target.DirectoryIdentity);
        if (ReadIdentity(destination).VolumeId != Evidence.Identity.VolumeId)
            throw new IOException("The original and trash directories are on different volumes.");
        if (InspectRelative(destination, target.Name).Kind != LegacyTrashEntryKind.Missing)
            return new(LegacyTrashNativeOutcome.NotMoved);
        RequireConfirmedFile();
        token.ThrowIfCancellationRequested();
        if (!Rename(_file, destination, target.Name)) return new(LegacyTrashNativeOutcome.NotMoved);
        _finished = true;

        // The rename is already durable journal work. Reconcile both names even if cancellation arrives now.
        LegacyTrashEntryObservation arrived = InspectRelative(destination, target.Name);
        LegacyTrashEntryObservation original = InspectRelative(_directory, _name);
        if (!NamesIdentity(arrived, Evidence.Identity) || original.Kind != LegacyTrashEntryKind.Missing)
            return new(LegacyTrashNativeOutcome.ReturnConflict);
        var after = ReadEvidence(_file, CancellationToken.None);
        if (after.Evidence == Evidence)
            return new(LegacyTrashNativeOutcome.VerifiedMoved);

        // Even a concurrent hard-link addition cannot cause this rollback to take a different file or overwrite a name.
        return Rename(_file, _directory, _name)
            && NamesIdentity(InspectRelative(_directory, _name), Evidence.Identity)
            && InspectRelative(destination, target.Name).Kind == LegacyTrashEntryKind.Missing
            ? new(LegacyTrashNativeOutcome.MismatchReturned)
            : new(LegacyTrashNativeOutcome.ReturnConflict);
    }

    public void Purge()
    {
        RequireConfirmedFile();
        DeleteVerifiedHandle(_file);
        _finished = true;
        // POSIX disposition removes this opened link when its handle closes, even if a metadata handle remains open.
        _file.Dispose();
        if (InspectRelative(_directory, _name).Kind != LegacyTrashEntryKind.Missing)
            throw new IOException("The former trash name is occupied after purge.");
    }

    internal static void CheckOrPurgeParked(LegacyTrashEntry parked, Action? commitIntent, CancellationToken token)
    {
        if (parked.Phase != LegacyTrashPhase.Parked) throw new LegacyTrashRecoveryRequiredException();
        LegacyTrashService.ValidateSnapshot(parked.Snapshot);
        var snapshot = parked.Snapshot;
        using SafeFileHandle root = OpenDirectory(snapshot.Root, 0, snapshot.RootIdentity);
        using SafeFileHandle stage = OpenRelative(root, parked.StageName, ReadAttributes | ReadData | Traverse | ReadControl | Synchronize,
            ShareReadWrite, Open, DirectoryFile) ?? throw new LegacyTrashRecoveryRequiredException();
        RequireDirectory(stage);
        if (DirectoryToken(ReadIdentity(stage)) != parked.StageIdentity || !HasOnlyEntries(stage, allowPayload: true))
            throw new LegacyTrashRecoveryRequiredException();
        using SafeFileHandle original = OpenDirectory(snapshot.Original.AbsoluteDirectory, 0, snapshot.Original.DirectoryIdentity);
        using LegacyMediaWindowsFile payload = OpenVerified(parked.Payload, snapshot.Evidence, token)
            ?? throw new LegacyTrashRecoveryRequiredException();
        VerifyNames();
        payload.RequireConfirmedFile();
        if (commitIntent == null) return;

        commitIntent();
        if (ReadEvidence(payload._file, CancellationToken.None).Evidence != snapshot.Evidence)
            throw new LegacyTrashRecoveryRequiredException();
        VerifyNames();
        payload.Purge();
        if (!HasOnlyEntries(stage)) throw new LegacyTrashRecoveryRequiredException();

        void VerifyNames()
        {
            RequirePrivateStage(stage);
            if (!HasOnlyEntries(stage, allowPayload: true)) throw new LegacyTrashRecoveryRequiredException();
            if (InspectRelative(original, snapshot.Original.Name).Kind != LegacyTrashEntryKind.Missing)
                throw new LegacyTrashNameConflictException();
        }
    }

    private static void RequirePrivateStage(SafeFileHandle stage)
    {
        const int fileObject = 1;
        const uint ownerAndDacl = 0x1 | 0x4;
        IntPtr descriptor = IntPtr.Zero;
        try
        {
            if (GetSecurityInfo(stage, fileObject, ownerAndDacl, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    out descriptor) != 0 || descriptor == IntPtr.Zero)
                throw new LegacyTrashRecoveryRequiredException();
            uint length = GetSecurityDescriptorLength(descriptor);
            if (length is < 20 or > 131072) throw new LegacyTrashRecoveryRequiredException();
            byte[] binary = new byte[length];
            Marshal.Copy(descriptor, binary, 0, binary.Length);
            var security = new RawSecurityDescriptor(binary, 0);
            using WindowsIdentity user = WindowsIdentity.GetCurrent();
            if (user.User is not { } current || security.Owner is not { } owner || !current.Equals(owner)
                || (security.ControlFlags & ControlFlags.DiscretionaryAclProtected) == 0
                || security.DiscretionaryAcl is not { } rules)
                throw new LegacyTrashRecoveryRequiredException();
            foreach (GenericAce rule in rules)
            {
                if (rule is not CommonAce access || access.IsCallback
                    || access.AceQualifier == AceQualifier.AccessAllowed && !current.Equals(access.SecurityIdentifier))
                    throw new LegacyTrashRecoveryRequiredException();
            }
        }
        finally
        {
            if (descriptor != IntPtr.Zero) _ = LocalFree(descriptor);
        }
    }

    internal static SafeFileHandle OpenRelocationDirectory(string path, string expectedIdentity, bool forDeletion = false)
    {
        SafeFileHandle? directory = null;
        try
        {
            directory = OpenDirectory(path, forDeletion ? Delete : 0, expectedToken: null, captureIdentity: true);
            if (ProfileDirectoryIdentity.Capture(directory).RelocationToken != expectedIdentity)
                throw new InvalidDataException("The verified relocation directory changed.");
            SafeFileHandle verified = directory;
            directory = null;
            return verified;
        }
        finally { directory?.Dispose(); }
    }

    // The caller holds a verified handle opened with DELETE access and denying writes and renames.
    internal static void DeleteVerifiedHandle(SafeFileHandle file, CancellationToken token = default)
    {
        if (ReadVersion(file).LinkCount != 1)
            throw new InvalidDataException("The selected file is shared by multiple filesystem links.");
        token.ThrowIfCancellationRequested();
        DeleteByHandle(file);
    }

    internal static void DeleteEmptyRelocationDirectory(SafeFileHandle directory)
    {
        RequireDirectory(directory);
        // The native disposition rejects nonempty directories and addresses the opened object.
        DeleteByHandle(directory);
    }

    private static void DeleteByHandle(SafeFileHandle file)
    {
        uint flags = PosixDelete;
        if (!SetDisposition(file, FileDispositionInfoEx, ref flags, sizeof(uint)))
            throw NativeError("The verified file could not be deleted.", Marshal.GetLastPInvokeError());
    }

    public void Dispose()
    {
        _file.Dispose();
        _directory.Dispose();
    }

    private void RequireConfirmedFile()
    {
        ObjectDisposedException.ThrowIf(_file.IsClosed, this);
        if (!_confirmed || _finished)
            throw new InvalidOperationException("A fresh confirmed file handle is required for this trash action.");
        // Volume/ID and single-link policy must still hold immediately before a mutating syscall.
        if (_version.LinkCount != 1 || !NamesIdentity(InspectRelative(_directory, _name), Evidence.Identity)
            || ReadVersion(_file) != _version)
            throw new InvalidDataException("The selected file has changed or is shared by multiple filesystem links.");
    }

    private static bool NamesIdentity(LegacyTrashEntryObservation entry, LegacyTrashObjectId identity)
        => entry.Kind == LegacyTrashEntryKind.Regular && entry.Identity == identity;

    private static (FileVersion Version, LegacyTrashFileEvidence Evidence) ReadEvidence(SafeFileHandle file, CancellationToken token)
    {
        FileVersion version = ReadVersion(file);
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        SourceCounters counters = TransferMeter.For(TransferMeter.LocalKey);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            long length = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int read = RandomAccess.Read(file, buffer, length);
                if (read == 0) break;
                Interlocked.Add(ref counters.DiskRead, read);
                length += read;
                if (length > version.Length) throw new InvalidDataException("The selected file changed while being read.");
                hash.AppendData(buffer.AsSpan(0, read));
            }
            if (length != version.Length || ReadVersion(file) != version)
                throw new InvalidDataException("The selected file changed while being read.");
            return (version, new(version.Identity, length, Convert.ToHexString(hash.GetHashAndReset()), version.LinkCount));
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    private static FileVersion ReadVersion(SafeFileHandle file)
    {
        WindowsFileBasicInfo basic = ReadBasic(file);
        if (WindowsGetFileType(file) != 1 || !IsWindowsRegularFile((FileAttributes)basic.FileAttributes)
            || !WindowsGetStandardInfo(file, 1, out WindowsFileStandardInfo standard, (uint)Marshal.SizeOf<WindowsFileStandardInfo>())
            || standard.DeletePending != 0 || standard.Directory != 0 || standard.EndOfFile < 0 || standard.NumberOfLinks == 0)
            throw new InvalidDataException("Windows could not verify a regular live trash file.");
        return new(ReadIdentity(file, basic), standard.EndOfFile, standard.NumberOfLinks, basic.LastWriteTime,
            basic.ChangeTime, basic.FileAttributes);
    }

    private static LegacyTrashEntryObservation InspectRelative(SafeFileHandle directory, string name)
    {
        using SafeFileHandle? file = OpenRelative(directory, name, ReadAttributes | Synchronize, ShareAll, Open, 0);
        if (file is null) return new(LegacyTrashEntryKind.Missing, null);
        if (WindowsGetFileType(file) != 1) return new(LegacyTrashEntryKind.Other, null);
        if (!WindowsGetAttributeTag(file, 9, out WindowsAttributeTag tag, (uint)Marshal.SizeOf<WindowsAttributeTag>()))
            throw NativeError("The trash entry type could not be checked.", Marshal.GetLastPInvokeError());
        if ((tag.Attributes & FileAttributes.ReparsePoint) != 0)
            return new(tag.ReparseTag == SymbolicLinkTag ? LegacyTrashEntryKind.SymbolicLink : LegacyTrashEntryKind.Other, null);
        if ((tag.Attributes & FileAttributes.Directory) != 0) return new(LegacyTrashEntryKind.Directory, null);
        return IsWindowsRegularFile(tag.Attributes)
            ? new(LegacyTrashEntryKind.Regular, ReadIdentity(file))
            : new(LegacyTrashEntryKind.Other, null);
    }

    private static void RequireDirectory(SafeFileHandle directory)
    {
        FileAttributes attributes = (FileAttributes)ReadBasic(directory).FileAttributes;
        if (WindowsGetFileType(directory) != 1 || (attributes & FileAttributes.Directory) == 0
            || (attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
            throw new InvalidDataException("A regular trash directory was expected.");
    }

    private static WindowsFileBasicInfo ReadBasic(SafeFileHandle handle)
    {
        if (!WindowsGetBasicInfo(handle, 0, out WindowsFileBasicInfo basic, (uint)Marshal.SizeOf<WindowsFileBasicInfo>()))
            throw NativeError("The trash object attributes could not be checked.", Marshal.GetLastPInvokeError());
        return basic;
    }

    private static LegacyTrashObjectId ReadIdentity(SafeFileHandle handle) => ReadIdentity(handle, ReadBasic(handle));

    private static LegacyTrashObjectId ReadIdentity(SafeFileHandle handle, WindowsFileBasicInfo basic)
    {
        if (!WindowsGetIdInfo(handle, 18, out WindowsFileIdInfo id, (uint)Marshal.SizeOf<WindowsFileIdInfo>())
            || (id.FileIdLow == 0 && id.FileIdHigh == 0) || basic.CreationTime <= 0)
            throw new InvalidDataException("Windows could not verify a stable trash object identity.");
        return new(FormattableString.Invariant($"{ReadVolumeGuid(handle):N}:{id.VolumeSerialNumber:X16}"),
            FormattableString.Invariant($"{id.FileIdHigh:X16}{id.FileIdLow:X16}"),
            FormattableString.Invariant($"{basic.CreationTime:X16}"));
    }

    private static string DirectoryToken(LegacyTrashObjectId identity)
        => $"win:{identity.VolumeId}:{identity.FileId}:{identity.BirthId}";

    private static Guid ReadVolumeGuid(SafeFileHandle handle)
    {
        const uint openedNameWithVolumeGuid = 0x8 | 0x1;
        const string prefix = @"\\?\Volume{";
        const int guidLength = 36;
        char[] path = new char[512];
        uint length = GetFinalPath(handle, path, (uint)path.Length, openedNameWithVolumeGuid);
        if (length >= path.Length && length <= 32768)
        {
            path = new char[length + 1];
            length = GetFinalPath(handle, path, (uint)path.Length, openedNameWithVolumeGuid);
        }
        int end = prefix.Length + guidLength;
        if (length < end + 2 || length >= path.Length || path[end] != '}' || path[end + 1] != '\\'
            || !MemoryExtensions.Equals(path.AsSpan(0, prefix.Length), prefix, StringComparison.OrdinalIgnoreCase)
            || !Guid.TryParseExact(path.AsSpan(prefix.Length, guidLength), "D", out Guid volume))
            throw new InvalidDataException("A local Windows volume identity could not be verified.");
        return volume;
    }

    private static SafeFileHandle OpenDirectory(string path, uint writeAccess, string? expectedToken, bool captureIdentity = false)
    {
        if (!captureIdentity && string.IsNullOrEmpty(expectedToken))
            throw new InvalidDataException("A pinned trash directory identity is required.");
        if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException("An absolute trash directory is required.");
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (full.StartsWith(@"\\?\", StringComparison.Ordinal)) full = full[4..];
        string? root = Path.GetPathRoot(full);
        if (root is not [_, ':', '\\'])
            throw new InvalidDataException("The trash directory needs a local Windows volume.");
        SafeFileHandle directory = WindowsCreateFile(@"\\?\" + root, ReadAttributes | Traverse | (full == root ? writeAccess : 0),
            ShareReadWrite, IntPtr.Zero, 3 /* OPEN_EXISTING */, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        try
        {
            if (directory.IsInvalid)
                throw NativeError("The trash directory could not be opened.", Marshal.GetLastPInvokeError());
            RequireDirectory(directory);
            string[] parts = full[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                uint access = ReadAttributes | Traverse | Synchronize | (i == parts.Length - 1 ? writeAccess : 0);
                SafeFileHandle child = OpenRelative(directory, parts[i], access, ShareReadWrite, Open, DirectoryFile)
                    ?? throw new DirectoryNotFoundException("The trash directory no longer exists.");
                directory.Dispose();
                directory = child;
                RequireDirectory(directory);
            }
            if (expectedToken != null && DirectoryToken(ReadIdentity(directory)) != expectedToken)
                throw new InvalidDataException("The trash directory identity has changed.");
            char[] fileSystem = new char[32];
            if (!GetVolumeInformation(directory, IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    fileSystem, (uint)fileSystem.Length))
                throw NativeError("The trash directory filesystem could not be checked.", Marshal.GetLastPInvokeError());
            int kindLength = Array.IndexOf(fileSystem, '\0');
            if (kindLength < 0 || new string(fileSystem, 0, kindLength) is not ("NTFS" or "ReFS"))
                throw new InvalidDataException("The trash directory does not support stable Windows file identities.");
            return directory;
        }
        catch
        {
            directory.Dispose();
            throw;
        }
    }

    private static void RequireName(string name)
    {
        if (name.Length is 0 or > 255 || name is "." or ".." || name[^1] is ' ' or '.'
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("A single regular trash filename was expected.");
    }

    private static SafeFileHandle? OpenRelative(SafeFileHandle directory, string name, uint access, uint share,
        uint disposition, uint options, IntPtr descriptor = default)
    {
        RequireName(name);
        IntPtr text = Marshal.StringToHGlobalUni(name);
        IntPtr nameBuffer = IntPtr.Zero;
        bool retained = false;
        try
        {
            ushort length = checked((ushort)(name.Length * sizeof(char)));
            nameBuffer = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());
            Marshal.StructureToPtr(new UnicodeString { Length = length, MaximumLength = length, Buffer = text }, nameBuffer, false);
            directory.DangerousAddRef(ref retained);
            ObjectAttributes attributes = new()
            {
                Length = Marshal.SizeOf<ObjectAttributes>(), RootDirectory = directory.DangerousGetHandle(),
                ObjectName = nameBuffer, Attributes = 0x40 /* OBJ_CASE_INSENSITIVE */, SecurityDescriptor = descriptor
            };
            int status = NtCreateFile(out SafeFileHandle file, access, ref attributes, out _, IntPtr.Zero, 0, share,
                disposition, options | OpenReparsePoint | SynchronousIo, IntPtr.Zero, 0);
            if (status >= 0 && !file.IsInvalid) return file;
            file.Dispose();
            if (disposition == Open && status is NoSuchFile or NameNotFound) return null;
            throw NativeError("The trash entry could not be opened without following links.", unchecked((int)RtlNtStatusToDosError(status)));
        }
        finally
        {
            if (retained) directory.DangerousRelease();
            Marshal.FreeHGlobal(nameBuffer);
            Marshal.FreeHGlobal(text);
        }
    }

    internal static bool RenameLocalOriginal(SafeFileHandle file, string path, string directoryIdentity, string name)
    {
        using SafeFileHandle target = OpenDirectory(path, AddFile, expectedToken: null, captureIdentity: true);
        if (ProfileDirectoryIdentity.Capture(target).RelocationToken != directoryIdentity)
            throw new InvalidDataException("The download directory changed.");
        return Rename(file, target, name);
    }

    private static bool Rename(SafeFileHandle file, SafeFileHandle targetDirectory, string targetName)
    {
        // FILE_RENAME_INFORMATION carries a BOOLEAN, an aligned HANDLE, a ULONG, then the filename bytes.
        RequireName(targetName);
        int rootOffset = IntPtr.Size;
        int lengthOffset = rootOffset + IntPtr.Size;
        int nameOffset = lengthOffset + sizeof(uint);
        int byteLength = targetName.Length * sizeof(char);
        int size = nameOffset + byteLength + IntPtr.Size; // includes native tail padding
        IntPtr buffer = Marshal.AllocHGlobal(size);
        bool retained = false;
        try
        {
            for (int i = 0; i < size; i++) Marshal.WriteByte(buffer, i, 0);
            targetDirectory.DangerousAddRef(ref retained);
            Marshal.WriteIntPtr(buffer, rootOffset, targetDirectory.DangerousGetHandle());
            Marshal.WriteInt32(buffer, lengthOffset, byteLength);
            Marshal.Copy(targetName.ToCharArray(), 0, IntPtr.Add(buffer, nameOffset), targetName.Length);
            int status = NtSetInformationFile(file, out _, buffer, (uint)size, FileRenameInformation);
            if (status == NameCollision) return false;
            if (status < 0)
                throw NativeError("The confirmed file could not be renamed without replacing a name.", unchecked((int)RtlNtStatusToDosError(status)));
            return true;
        }
        finally
        {
            if (retained) targetDirectory.DangerousRelease();
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static IOException NativeError(string message, int error) => new(message, new Win32Exception(error));

    private readonly record struct FileVersion(LegacyTrashObjectId Identity, long Length, uint LinkCount,
        long LastWrite, long Change, uint Attributes);

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        internal ushort Length, MaximumLength;
        internal IntPtr Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        internal int Length;
        internal IntPtr RootDirectory, ObjectName;
        internal uint Attributes;
        internal IntPtr SecurityDescriptor, SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock
    {
        internal IntPtr Status, Information;
    }

    [DllImport("ntdll.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtCreateFile(out SafeFileHandle file, uint access, ref ObjectAttributes attributes,
        out IoStatusBlock status, IntPtr allocationSize, uint fileAttributes, uint share, uint disposition, uint options,
        IntPtr eaBuffer, uint eaLength);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtSetInformationFile(SafeFileHandle file, out IoStatusBlock ioStatus,
        IntPtr information, uint size, int informationClass);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtQueryDirectoryFile(SafeFileHandle file, IntPtr completedEvent, IntPtr apcRoutine, IntPtr apcContext,
        out IoStatusBlock ioStatus, [Out] byte[] information, uint size, int informationClass,
        [MarshalAs(UnmanagedType.U1)] bool returnSingleEntry, IntPtr fileName, [MarshalAs(UnmanagedType.U1)] bool restartScan);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint RtlNtStatusToDosError(int status);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetSecurityInfo(SafeFileHandle handle, int type, uint information,
        IntPtr owner, IntPtr group, IntPtr dacl, IntPtr sacl, out IntPtr descriptor);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetSecurityDescriptorLength(IntPtr descriptor);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr LocalFree(IntPtr memory);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode,
        ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetFinalPath(SafeFileHandle file, [Out] char[] path, uint length, uint flags);

    [DllImport("kernel32.dll", EntryPoint = "GetVolumeInformationByHandleW", CharSet = CharSet.Unicode,
        ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformation(SafeFileHandle directory, IntPtr volumeName, uint volumeNameLength,
        IntPtr serial, IntPtr componentLength, IntPtr flags, [Out] char[] fileSystem, uint fileSystemLength);

    [DllImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDisposition(SafeFileHandle file, int informationClass, ref uint flags, uint size);
}
