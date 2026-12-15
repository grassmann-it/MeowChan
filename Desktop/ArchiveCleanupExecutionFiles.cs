using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Http;
using MeowChan.Storage;
using MeowChan.Persistence;
using MeowChan.Downloader;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Desktop;

internal sealed record ArchiveCleanupDirectoryFiles(ArchiveCleanupDirectoryEvidence Evidence,
    IReadOnlyList<ArchiveCleanupFile> Files, string? DirectoryIdentity = null);

// Cleanup deliberately does not use the manual deletion helper's missing-directory/temporary-file rules.
internal static class ArchiveCleanupExecutionFiles
{
    // Ownership goes to the caller's using declaration; on Windows the delete handle closes earlier inside the commit fence.
    private static FileStream OpenHeldFile(SafeFileHandle? staged, SafeFileHandle media, string path) =>
        staged != null ? RegularProfileFile.OpenReadRelative(staged, ArchiveCleanupJournal.StageEntryName)
            : RegularProfileFile.OpenReadRelative(media, Path.GetFileName(path), pinName: OperatingSystem.IsWindows(),
                forDelete: OperatingSystem.IsWindows());

    internal static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private const string Manifest = ".meowchan-manifest.json";
    private const string LegacyManifest = ".ochan-manifest.json";
    private const string Lease = ".meowchan-store.lock";
    private const string LegacyLease = ".ochan-store.lock";

    internal static async Task<IReadOnlyList<ArchiveCleanupDirectoryFiles>> PrepareAsync(
        ArchiveCleanupPreviewRow row, string profile, CancellationToken token)
    {
        List<ArchiveCleanupDirectoryFiles> plans = new();
        foreach (ArchiveCleanupDirectoryEvidence evidence in row.Media.Directories)
        {
            token.ThrowIfCancellationRequested();
            EnsureSafeDirectory(evidence.Directory, profile);
            List<ArchiveCleanupFile> files = new();
            string? directoryIdentity = null;
            if (evidence.Missing)
            {
                if (Directory.Exists(evidence.Directory) || File.Exists(evidence.Directory) || evidence.StorageAnchor == null)
                    throw new InvalidDataException("The missing-directory storage evidence changed.");
            }
            else
            {
                if (!Directory.Exists(evidence.Directory)) throw new InvalidDataException("A media directory is unavailable.");
                directoryIdentity = ProfileDirectoryIdentity.Capture(evidence.Directory).RelocationToken;
                if (evidence.Journal is { } journal)
                {
                    if (!journal.MatchesDirectory(ProfileDirectoryIdentity.Capture(evidence.Directory),
                        DownloadVolumeIdentity.Read(evidence.Directory, requireExistingDirectory: true)))
                        throw new InvalidDataException("The media directory changed since cleanup began.");
                    files.AddRange(journal.Files.Where(file => evidence.IsPresent(file.Path)));
                }
                else
                {
                    foreach (MediaAssetReference asset in evidence.Assets)
                    {
                        if (!PathComparer.Equals(Path.GetDirectoryName(Path.GetFullPath(asset.Path)), Path.GetFullPath(evidence.Directory)))
                            throw new InvalidDataException("An asset path is outside its owned media directory.");
                        ArchiveCleanupFile file = new(asset.Path, asset.Length, asset.Sha256, false);
                        ArchiveCleanupFile? previous = files.FirstOrDefault(item => PathComparer.Equals(item.Path, file.Path));
                        if (previous != null && previous != file) throw new InvalidDataException("Conflicting physical asset ownership.");
                        if (previous == null) files.Add(file);
                    }
                    if (evidence.ManifestGeneration != null)
                    {
                        string[] manifests = new[] { Path.Combine(evidence.Directory, Manifest), Path.Combine(evidence.Directory, LegacyManifest) }
                            .Where(File.Exists).ToArray();
                        if (manifests.Length != 1) throw new InvalidDataException("The media manifest ownership changed.");
                        files.Add(new(manifests[0], new FileInfo(manifests[0]).Length, evidence.ManifestGeneration, true));
                    }
                }
                ValidateEntries(evidence.Directory, files, evidence.Journal?.StageName, StagedFile(evidence));
                for (int i = 0; i < files.Count; i++)
                {
                    ArchiveCleanupFile file = files[i];
                    string? stagedPath = StagedPath(evidence, file);
                    if (stagedPath == null)
                        files[i] = file with { Identity = await VerifyAsync(file, token).ConfigureAwait(false) };
                    else
                        await VerifyAsync(file, token, stagedPath, evidence.StagedIdentity).ConfigureAwait(false);
                }
            }
            plans.Add(new(evidence, Array.AsReadOnly(files.ToArray()), directoryIdentity));
        }
        return Array.AsReadOnly(plans.ToArray());
    }

    internal static async Task<IAsyncDisposable> AcquireAsync(IEnumerable<ArchiveCleanupDirectoryEvidence> evidence,
        string profile, CancellationToken token, IEnumerable<string>? albumDirectories = null)
    {
        List<FileStream> handles = new();
        try
        {
            string[] directories = evidence.SelectMany(item => item.StorageAnchor == null
                    ? new[] { item.Directory } : new[] { item.Directory, item.StorageAnchor.Directory })
                .Concat(albumDirectories ?? Array.Empty<string>()).Select(Path.GetFullPath)
                .Distinct(PathComparer).Order(PathComparer).ToArray();
            foreach (string directory in directories)
            {
                EnsureSafeDirectory(directory, profile);
                if (!Directory.Exists(directory)) continue; // Missing is revalidated by the same-board anchor collector.
                // Take both protocols even for empty directories: a legacy writer may start for the first time.
                string[] leaseNames = [Lease, LegacyLease];
                foreach (string leaseName in leaseNames)
                {
                    string path = Path.Combine(directory, leaseName);
                    if ((File.Exists(path) || Directory.Exists(path))
                        && (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                        throw new InvalidDataException("The media lease path is a link or directory.");
                    token.ThrowIfCancellationRequested();
                    // Current then legacy lease matches MediaStore's adoption lock order.
                    // A busy writer is a changed prerequisite, never stopped or waited out.
                    handles.Add(new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
                }
            }
            await Task.CompletedTask;
            return new DirectoryLeases(handles);
        }
        catch { foreach (FileStream handle in handles) handle.Dispose(); throw; }
    }

    internal static Task DeleteAsync(IReadOnlyList<ArchiveCleanupDirectoryFiles> directories,
        string profile, Func<Task> revalidate, Action<long> committed, CancellationToken token) =>
        DeleteAsync(directories, profile, revalidate, committed, null, null, null, token);

    internal static async Task DeleteAsync(IReadOnlyList<ArchiveCleanupDirectoryFiles> directories,
        string profile, Func<Task> revalidate, Action<long> committed, Action<Action>? commitFile,
        string? journalBinding, Action? checkAuthority, CancellationToken token,
        Action? atDeletionBoundaryForTests = null, Action? afterStagingForTests = null,
        Action? beforeJournalFlushForTests = null, Action? afterUnlinkForTests = null,
        Action? beforeFileCommitForTests = null)
    {
        void RunFileCommit(Action operation)
        {
            if (commitFile is null) operation();
            else commitFile(operation);
        }

        var reservations = LegacyTrashStore.ReadDirectoryReservations(profile);
        foreach (ArchiveCleanupDirectoryFiles directory in directories)
        {
            if (reservations.Contains(directory.Evidence.Directory))
                throw new InvalidDataException(Localization.Texts.T("archive.delete.recycleReservation"));
            EnsureSafeDirectory(directory.Evidence.Directory, profile);
            if (directory.Evidence.Missing)
            {
                if (Directory.Exists(directory.Evidence.Directory) || File.Exists(directory.Evidence.Directory))
                    throw new InvalidDataException("The previously missing media directory changed.");
                continue;
            }
            ArchiveCleanupJournal? journal = directory.Evidence.Journal;
            bool resuming = journal != null;
            if (journal == null && journalBinding != null && directory.Files.Count != 0)
            {
                MediaAssetSnapshot manifest = directory.Evidence.Manifest
                    ?? throw new InvalidDataException("The cleanup journal requires a verified media manifest.");
                journal = new(2, journalBinding, ProfileDirectoryIdentity.Capture(profile).RelocationToken,
                    directory.DirectoryIdentity!, DownloadVolumeIdentity.Read(directory.Evidence.Directory, requireExistingDirectory: true),
                    directory.Files.OrderBy(file => file.Manifest).ToArray(), 0, manifest.ManifestVersion,
                    directory.Evidence.Assets.ToArray(), manifest.AttachmentBindings, manifest.Supersedes.ToArray());
            }
            string? stagedFile = StagedFile(directory.Evidence);
            List<ArchiveCleanupFile> remaining = directory.Files.OrderBy(file => file.Manifest).ToList();
            foreach (ArchiveCleanupFile file in remaining.ToArray())
            {
                token.ThrowIfCancellationRequested();
                await revalidate().ConfigureAwait(false);
                ProfileDirectoryIdentity parent = RequireDirectoryIdentity(directory, profile);
                using SafeFileHandle media = parent.OpenMatchingDirectory(directory.Evidence.Directory);
                ValidateEntries(directory.Evidence.Directory, remaining, journal?.StageName, stagedFile);
                ArchiveCleanupFile? manifest = file.Manifest ? null : remaining.SingleOrDefault(item => item.Manifest);
                if (manifest != null)
                {
                    await VerifyAsync(manifest, token).ConfigureAwait(false);
                }
                bool alreadyStaged = PathComparer.Equals(stagedFile, file.Path);
                using SafeFileHandle? staged = alreadyStaged
                    ? LegacyMediaPosixFile.TryOpenPrivateChild(media, journal!.StageName!)
                        ?? throw new InvalidDataException("The recorded cleanup stage is missing.") : null;
#pragma warning disable CA2000 // False positive: the using declaration always releases the stream; it is captured by the local delete functions.
                using FileStream held = OpenHeldFile(staged, media, file.Path);
#pragma warning restore CA2000
                string path = alreadyStaged ? StagedPath(directory.Evidence, file)! : file.Path;
                RegularProfileFileIdentity identity = await VerifyAsync(file, held, path,
                    alreadyStaged ? directory.Evidence.StagedIdentity : file.Identity, token).ConfigureAwait(false);
                bool removed = false;
                void RequireCurrentFiles()
                {
                    RequireDirectoryIdentity(directory, profile);
                    ValidateEntries(directory.Evidence.Directory, remaining, journal?.StageName, stagedFile);
                    if (RegularProfileFile.TryGetIdentity(held) != identity || RegularProfileFile.TryGetIdentity(path) != identity
                        || manifest != null && RegularProfileFile.TryGetIdentity(manifest.Path) != manifest.Identity)
                        throw new InvalidDataException("Owned media changed before deletion.");
                }
                void BeginDeletion(Action stageOrDelete)
                {
                    token.ThrowIfCancellationRequested();
                    RequireCurrentFiles();
                    try
                    {
                        // A prior run may have unlinked its staged file and stopped before the
                        // directory flush. Make that removal durable while the old step still owns it.
                        if (journal != null)
                        {
                            if (resuming && journal.PendingFile != file && !OperatingSystem.IsWindows())
                                ArchiveCleanupPosixStage.Finish(media, journal.StageName);
                            journal = journal.StartDeletion(file);
                            journal.Write(profile, directory.Evidence.Directory, checkAuthority!, token, beforeJournalFlushForTests);
                            RequireCurrentFiles();
                        }
                        stageOrDelete();
                    }
                    catch
                    {
                        // In a fresh operation, Started == 1 with removed == false proves that this
                        // call did not consume the first original. Do not infer this for a resumed stage.
                        if (!resuming && !removed && journal is { Started: 1 } && journalBinding != null)
                            ArchiveCleanupJournal.RetireBeforeFirstDeletion(profile, directory.Evidence.Directory, journalBinding);
                        throw;
                    }
                }
                try
                {
                    beforeFileCommitForTests?.Invoke();
                    if (OperatingSystem.IsWindows())
                    {
                        RunFileCommit(() => BeginDeletion(() =>
                        {
                            atDeletionBoundaryForTests?.Invoke();
                            checkAuthority?.Invoke();
                            if (RegularProfileFile.TryGetIdentity(file.Path) != identity || RegularProfileFile.TryGetIdentity(held) != identity)
                                throw new InvalidDataException("Owned media changed at the deletion boundary.");
                            DeleteWindowsFile(held.SafeFileHandle);
                            removed = true;
                        }));
                    }
                    else
                    {
                        SafeFileHandle? stage = null;
                        string stageName = string.Empty;
                        RegularProfileFileIdentity stagedIdentity = default;
                        try
                        {
                            RunFileCommit(() => BeginDeletion(() =>
                            {
                                stageName = journal?.StageName ?? ".meowchan-cleanup-" + Guid.NewGuid().ToString("N");
                                stage = ArchiveCleanupPosixStage.Move(media, stageName, file, held, identity, alreadyStaged,
                                    atDeletionBoundaryForTests, out stagedIdentity);
                            }));

                            await ArchiveCleanupPosixStage.VerifyAsync(held, stagedIdentity, file.Sha256, token).ConfigureAwait(false);
                            afterStagingForTests?.Invoke();
                            await revalidate().ConfigureAwait(false);
                            RunFileCommit(() =>
                            {
                                checkAuthority?.Invoke();
                                RequireDirectoryIdentity(directory, profile).EnsureMatches(media);
                                ValidateEntries(directory.Evidence.Directory, remaining, stageName, file.Path);
                                if (manifest != null && RegularProfileFile.TryGetIdentity(manifest.Path) != manifest.Identity)
                                    throw new InvalidDataException("Owned media changed before deletion.");
                                token.ThrowIfCancellationRequested();
                                ArchiveCleanupPosixStage.Delete(media, stage!, stageName, held, stagedIdentity,
                                    afterUnlinkForTests, ref removed);
                            });
                        }
                        finally { stage?.Dispose(); }
                    }
                }
                finally
                {
                    if (removed) committed(file.Length);
                }
                remaining.Remove(file);
                stagedFile = null;
                resuming = false;
            }
            if (!OperatingSystem.IsWindows() && directory.Files.Count == 0 && journal != null)
            {
                beforeFileCommitForTests?.Invoke();
                RunFileCommit(() =>
                {
                    using SafeFileHandle media = RequireDirectoryIdentity(directory, profile).OpenMatchingDirectory(directory.Evidence.Directory);
                    ArchiveCleanupPosixStage.Finish(media, journal.StageName);
                });
            }
        }
    }

    internal static class VerifiedAlbumCopies
    {
        private sealed record Copy(ArchiveCleanupAlbumWitness Witness, FileStream Stream,
            RegularProfileFileIdentity Identity, ProfileDirectoryIdentity Directory);

        internal static async Task RunAsync(IReadOnlyList<ArchiveCleanupAlbumWitness> witnesses,
            string profile, Action<string>? assetHashed, Func<Action, Task> execute, CancellationToken token)
        {
            List<Copy> copies = new();
            try
            {
                foreach (ArchiveCleanupAlbumWitness witness in witnesses)
                {
                    token.ThrowIfCancellationRequested();
                    EnsureSafeDirectory(witness.Directory, profile);
                    if (!PathComparer.Equals(Path.GetDirectoryName(witness.Path), witness.Directory)
                        || LegacyTrashStore.IsOriginalReserved(profile, witness.Path))
                        throw new InvalidDataException("A verified saved album copy is no longer available.");
                    ProfileDirectoryIdentity directory = ProfileDirectoryIdentity.Capture(witness.Directory);
                    FileStream? stream = null;
                    try
                    {
                        stream = directory.OpenRegularFile(witness.Directory, Path.GetFileName(witness.Path));
                        if (RegularProfileFile.TryGetIdentity(stream) is not { } identity || identity.Size != witness.Key.Length
                            || !string.Equals(Convert.ToHexString(await MediaAssetSnapshot.HashAssetAsync(witness.Path, stream, token, assetHashed).ConfigureAwait(false)),
                                witness.Key.Sha256, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("A verified saved album copy changed.");
                        Copy copy = new(witness, stream, identity, directory);
                        RequireCurrent(copy, profile);
                        copies.Add(copy);
                        stream = null;
                    }
                    finally { stream?.Dispose(); }
                }

                // The commit fence checks that each hashed object still owns its name.
                await execute(() =>
                {
                    foreach (Copy copy in copies) RequireCurrent(copy, profile);
                }).ConfigureAwait(false);
            }
            finally
            {
                foreach (Copy copy in copies) copy.Stream.Dispose();
            }
        }

        private static void RequireCurrent(Copy copy, string profile)
        {
            EnsureSafeDirectory(copy.Witness.Directory, profile);
            copy.Directory.EnsureMatches(copy.Witness.Directory);
            if (LegacyTrashStore.IsOriginalReserved(profile, copy.Witness.Path)
                || RegularProfileFile.TryGetIdentity(copy.Stream) != copy.Identity
                || RegularProfileFile.TryGetIdentity(copy.Witness.Path) != copy.Identity)
                throw new InvalidDataException("A verified saved album copy changed.");
        }
    }

    internal static void ValidateCompleted(IReadOnlyList<ArchiveCleanupDirectoryFiles> directories, string profile)
    {
        foreach (ArchiveCleanupDirectoryFiles directory in directories)
        {
            EnsureSafeDirectory(directory.Evidence.Directory, profile);
            if (directory.Evidence.Missing)
            {
                if (Directory.Exists(directory.Evidence.Directory) || File.Exists(directory.Evidence.Directory))
                    throw new InvalidDataException("The missing media directory changed before the catalog commit.");
            }
            else
            {
                RequireDirectoryIdentity(directory, profile);
                ValidateEntries(directory.Evidence.Directory, Array.Empty<ArchiveCleanupFile>());
            }
        }
    }

    private static string? StagedFile(ArchiveCleanupDirectoryEvidence evidence) =>
        evidence.StagedIdentity != null ? evidence.Journal!.PendingFile.Path : null;

    private static string? StagedPath(ArchiveCleanupDirectoryEvidence evidence, ArchiveCleanupFile file) =>
        PathComparer.Equals(StagedFile(evidence), file.Path)
            ? Path.Combine(evidence.Directory, evidence.Journal!.StageName!, ArchiveCleanupJournal.StageEntryName) : null;

    private static void ValidateEntries(string directory, IReadOnlyList<ArchiveCleanupFile> owned, string? stageName = null,
        string? stagedFile = null)
    {
        string[] entries = Directory.GetFileSystemEntries(directory);
        foreach (string path in entries)
        {
            if (PathComparer.Equals(path, stagedFile))
                throw new InvalidDataException("A media path was occupied again during cleanup.");
            FileAttributes attributes = File.GetAttributes(path);
            if (Path.GetFileName(path) == stageName && (attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) == FileAttributes.Directory)
                continue;
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new InvalidDataException("A media directory contains a link or foreign subdirectory.");
            if (Path.GetFileName(path) is Lease or LegacyLease) continue;
            if (!owned.Any(file => PathComparer.Equals(file.Path, path)))
                throw new InvalidDataException("A media directory contains a foreign or staged file.");
        }
        if (owned.Any(file => !PathComparer.Equals(file.Path, stagedFile) && !entries.Contains(file.Path, PathComparer)))
            throw new InvalidDataException("An owned media file is no longer available.");
    }

    internal static async Task<RegularProfileFileIdentity> VerifyAsync(ArchiveCleanupFile file, CancellationToken token,
        string? stagedPath = null, RegularProfileFileIdentity? stagedIdentity = null)
    {
        string path = stagedPath ?? file.Path;
        await using FileStream stream = RegularProfileFile.OpenRead(path);
        return await VerifyAsync(file, stream, path, stagedIdentity ?? file.Identity, token).ConfigureAwait(false);
    }

    private static async Task<RegularProfileFileIdentity> VerifyAsync(ArchiveCleanupFile file, FileStream stream, string path,
        RegularProfileFileIdentity? expected, CancellationToken token)
    {
        bool singleLink = OperatingSystem.IsWindows()
            ? RegularProfileFile.WindowsGetStandardInfo(stream.SafeFileHandle, 1 /* FileStandardInfo */, out var information,
                (uint)Marshal.SizeOf<RegularProfileFile.WindowsFileStandardInfo>()) && information.NumberOfLinks == 1
            : LegacyMediaPosixFile.HasSingleLink(stream.SafeFileHandle);
        if (!singleLink) throw new InvalidDataException("Archive cleanup requires owned media files without hardlinks.");
        if (RegularProfileFile.TryGetIdentity(stream) is not { } identity || identity.Size != file.Length
            || expected is { } required && identity != required
            || !string.Equals(Convert.ToHexString(await HashCleanupFileAsync(stream, token).ConfigureAwait(false)),
                file.Sha256, StringComparison.OrdinalIgnoreCase)
            || RegularProfileFile.TryGetIdentity(stream) != identity || RegularProfileFile.TryGetIdentity(path) != identity)
            throw new InvalidDataException("Owned media bytes changed after confirmation.");
        return identity;
    }

    internal static async Task<byte[]> HashCleanupFileAsync(FileStream stream, CancellationToken token)
    {
        const int bufferSize = 64 * 1024;
        SourceCounters counters = TransferMeter.For(TransferMeter.LocalKey);
        BandwidthLimiter? readLimit = IntegrityReadMeter.ReadLimit;
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(bufferSize);
        long total = 0;
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int read = await stream.ReadAsync(buffer.AsMemory(0, bufferSize), token).ConfigureAwait(false);
                if (read == 0) break;
                Interlocked.Add(ref counters.DiskRead, read);
                total += read;
                if (readLimit != null) await readLimit.ThrottleAsync(read, token).ConfigureAwait(false);
                hash.AppendData(buffer, 0, read);
            }
            token.ThrowIfCancellationRequested();
            return hash.GetHashAndReset();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            IntegrityReadMeter.Add(total);
        }
    }

    private static ProfileDirectoryIdentity RequireDirectoryIdentity(ArchiveCleanupDirectoryFiles directory, string profile)
    {
        string path = directory.Evidence.Directory;
        EnsureSafeDirectory(path, profile);
        ProfileDirectoryIdentity identity = ProfileDirectoryIdentity.Capture(path);
        bool matches = directory.Evidence.Journal is { } journal
            ? journal.MatchesDirectory(identity, DownloadVolumeIdentity.Read(path, requireExistingDirectory: true))
            : identity.RelocationToken == directory.DirectoryIdentity;
        if (!matches)
            throw new InvalidDataException("The owned media directory changed after confirmation.");
        return identity;
    }

    internal static bool ShouldFallbackToLegacyDisposition(int win32Error) =>
        win32Error is 1 /* ERROR_INVALID_FUNCTION */ or 50 /* ERROR_NOT_SUPPORTED */ or 87 /* ERROR_INVALID_PARAMETER */;

    private static void DeleteWindowsFile(SafeFileHandle deleteHandle)
    {
        uint posixFlags = 0x1 | 0x2 | 0x4; // DELETE | POSIX_SEMANTICS | FORCE_IMAGE_SECTION_CHECK
        if (!SetDispositionEx(deleteHandle, 21 /* FileDispositionInfoEx */, ref posixFlags, sizeof(uint)))
        {
            int posixError = Marshal.GetLastPInvokeError();
            if (!ShouldFallbackToLegacyDisposition(posixError))
                throw new IOException($"The owned media could not be deleted (native error {posixError}).");
            byte delete = 1;
            if (!SetDisposition(deleteHandle, 4 /* FileDispositionInfo */, ref delete, 1))
                throw new IOException($"The owned media could not be deleted (native error {Marshal.GetLastPInvokeError()}).");
        }
        // Close the marked handle inside the commit fence. The enclosing scope owns the stream.
        deleteHandle.Dispose();
    }

    [DllImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDispositionEx(SafeFileHandle file, int informationClass, ref uint flags, uint size);

    [DllImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDisposition(SafeFileHandle file, int informationClass, ref byte delete, uint size);

    internal static bool IsUnsafeCleanupDirectoryPath(string full, string root, string profilePath, char separator,
        bool caseInsensitive)
    {
        StringComparison comparison = caseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(full, root, comparison) || string.Equals(full, profilePath, comparison)
            || profilePath.StartsWith(full + separator, comparison);
    }

    private static void EnsureSafeDirectory(string directory, string profile)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        string root = Path.TrimEndingDirectorySeparator(Path.GetPathRoot(full)!);
        string profilePath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile));
        if (IsUnsafeCleanupDirectoryPath(full, root, profilePath, Path.DirectorySeparatorChar,
            caseInsensitive: OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()))
            throw new InvalidDataException("A media directory cannot be a root, profile, or profile ancestor.");
        for (string? cursor = full; cursor != null; cursor = Path.GetDirectoryName(cursor))
            if ((Directory.Exists(cursor) || File.Exists(cursor)) && (File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("A media directory path contains a link.");
    }

    private sealed class DirectoryLeases(List<FileStream> handles) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            foreach (FileStream handle in handles) handle.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
