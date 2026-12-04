using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Boards.Base;
using MeowChan.Downloader;
using MeowChan.FolderSources;
using MeowChan.Http;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Storage;

internal sealed record LocalOriginalTargetProof(string DirectoryIdentity, RegularProfileFileIdentity ManifestIdentity, string Sha256 = "");

public sealed partial class MediaStore
{
    // A strict destination SHA-256 is required. A provider URL, type or legacy checksum by
    // itself cannot identify the original bytes from a different thread.
    internal async Task<MediaCommitResult?> TryCopyLocalOriginalAsync(DownloadItem item, WorkStateStore work,
        LocalOriginalTargetProof? targetProof, CancellationToken token)
    {
        string? expected = item.ExpectedSha256 ?? targetProof?.Sha256;
        if (item.ContentProfileLease is not { } lease || !ReferenceEquals(lease, work.ProfileLease)
            || item.WorkResourceUrl is not { } targetUrl || item.ExpectedTargetVolume == null
            || expected == null || !MediaIntegrityValidation.IsSha256(expected)
            || item.ExpectedMimeType != null || item.Filter != null || item.AttachmentReferences.Count == 0
            || !AllowsLocalOriginal(item)) return null;
        _ = item.RequireProfileWriteAdmission(lease);
        ResourceId target = MediaIntegrityValidation.Resource(item);

        string targetDirectory = Path.GetDirectoryName(Path.GetFullPath(item.DestinationPath))!;
        string? initialTargetIdentity;
        IReadOnlyList<MediaWork> candidates;
        try
        {
            // Alias destinations retain the ordinary HTTP writer's existing behavior.
            initialTargetIdentity = ReadLocalDestinationIdentity(targetDirectory, allowMissing: true);
            candidates = work.FindLocalOriginals(expected.ToLowerInvariant(), targetUrl, token);
        }
        catch (Exception error) when (IsMissingLocalEvidence(error)) { return null; }
        foreach (MediaWork candidate in candidates)
        {
            token.ThrowIfCancellationRequested();
            using LocalOriginalSource? origin = await OpenLocalOriginalAsync(item, work, candidate, target, targetProof,
                targetDirectory, initialTargetIdentity, token).ConfigureAwait(false);
            if (origin == null) continue;
            try
            {
                return await CommitCoreAsync(item, origin, token, null, null, null, null, localSource: origin).ConfigureAwait(false);
            }
            catch (LocalOriginalUnavailableException error)
            {
                if (error.TargetChanged) return null;
            }
        }
        return null;
    }

    private async Task<LocalOriginalSource?> OpenLocalOriginalAsync(DownloadItem item, WorkStateStore work,
        MediaWork row, ResourceId target, LocalOriginalTargetProof? targetProof, string targetDirectory,
        string? initialTargetIdentity, CancellationToken token)
    {
        if (row.LocalOriginal is not { } receipt || row.CommittedAssetId is not { } assetId || row.TargetVolume == null
            || row.AttachmentReferences.Count == 0 || row.AttachmentReferences.Any(reference => reference.Resource == target)
            || row.Variant != item.Variant || !IsSafeFileName(receipt.Name) || IsMetadataName(receipt.Name)
            || item.MaximumActualBytes is long cap && receipt.FileIdentity.Size > cap) return null;

        LocalOriginalSource? source = null;
        SafeFileHandle? directoryHandle = null;
        FileStream? file = null;
        try
        {
            string directory = Path.GetDirectoryName(row.DestinationPath)!;
            ProfileLease lease = work.ProfileLease;
            lease.EnsureDirectoryIdentity();
            if (LegacyTrashReservations.Paths.Equals(directory, targetDirectory)
                || ProfileDirectoryIdentity.Capture(lease.ProfileDirectory).RelocationToken != receipt.ProfileIdentity
                || ProfileSnapshot.FindLinkedEntry(directory) != null || _readTargetVolume(directory) != row.TargetVolume) return null;

            directoryHandle = ProfileDirectoryIdentity.OpenDirectory(directory);
            ProfileDirectoryIdentity identity = ProfileDirectoryIdentity.Capture(directoryHandle);
            if (identity.RelocationToken != receipt.DirectoryIdentity
                || ProfileDirectoryIdentity.TryCapture(targetDirectory) is { } targetIdentity && targetIdentity.SameDirectory(identity))
                return null;
            string path = Path.Combine(directory, receipt.Name);
            string manifestPath = Path.Combine(directory, ManifestFileName);
            lease.RunExclusive(() =>
            {
                LegacyTrashStore.RequireDirectoryAvailable(lease, directory);
                LegacyTrashMediaAccess.RequireAvailable(lease.ProfileDirectory, path);
                return true;
            });
            if (!IsPlainLocalFile(path, directoryHandle) || !IsPlainLocalFile(manifestPath, directoryHandle)
                || RegularProfileFile.TryGetIdentity(manifestPath) is not { } manifestIdentity) return null;
            MediaAssetSnapshot manifest = await MediaAssetReader.OpenInDirectoryAsync(directory, directoryHandle, token,
                allowRecall: false, includeLegacy: false).ConfigureAwait(false);
            if (manifest.FindById(assetId) is not { } asset
                || asset.Path != path || asset.Length != receipt.FileIdentity.Size || asset.Sha256 != receipt.Sha256
                || !row.AttachmentReferences.Any(reference => IsMatchingLocalBinding(item, row, manifest, reference, receipt))) return null;

            file = RegularProfileFile.OpenReadRelative(directoryHandle, receipt.Name, allowRecall: false);
#pragma warning disable CA2000 // Ownership of the handles transfers to the source object.
            var opened = new LocalOriginalSource(this, work, row, file, directoryHandle, manifestIdentity, targetDirectory,
                initialTargetIdentity, targetProof);
            source = opened;
#pragma warning restore CA2000
            file = null;
            directoryHandle = null;
            work.ProfileLease.RunExclusive(() => { opened.EnsureCurrent(); return true; });
            source = null;
            return opened;
        }
        catch (Exception error) when (IsMissingLocalEvidence(error)) { return null; }
        finally
        {
            source?.Dispose();
            file?.Dispose();
            directoryHandle?.Dispose();
        }
    }

    private static bool IsMatchingLocalBinding(DownloadItem target, MediaWork row, MediaAssetSnapshot manifest,
        AttachmentRevisionReference reference, LocalOriginalReceipt receipt) =>
        manifest.FindAttachmentBinding(reference.RevisionKey) is { } bound
        && bound.Reference == reference && bound.AssetId == row.CommittedAssetId
        && bound.AcquisitionRevisionKey == row.AcquisitionRevisionKey && bound.Acceptance.Kind == MediaAcceptanceKind.Strict
        && bound.Actual.Sha256 == receipt.Sha256 && bound.Actual.Length == receipt.FileIdentity.Size
        && ProviderIntegrityAssessment.Assess(MediaIntegrityValidation.Provider(target), bound.Actual).IsStrictMatch;

    // Capture only when the ordinary restore path already found an existing directory and
    // will read its manifest. The same manifest and directory must survive through publication.
    private LocalOriginalTargetProof? ReadLocalOriginalTarget(DownloadItem item, string directory)
    {
        if (item.ExpectedSha256 != null || item.Filter != null || item.ExpectedMimeType != null
            || item.AttachmentReferences.Count == 0 || item.ExpectedTargetVolume == null
            || item.ContentProfileLease is not { } lease) return null;
        try
        {
            lease.EnsureDirectoryIdentity();
            RequireTargetVolume(directory, item);
            if (RegularProfileFile.TryGetIdentity(Path.Combine(directory, ManifestFileName)) is not { } manifest) return null;
            return new(ProfileDirectoryIdentity.Capture(directory).RelocationToken, manifest);
        }
        catch (Exception error) when (IsMissingLocalEvidence(error)) { return null; }
    }

    // Called in the same profile monitor section as publishing the target's no-replace rename.
    // Only physical originals published by this profile can seed the index.
    private static bool CanRecordLocalOriginal(DownloadItem item) => item.ContentProfileLease != null
        && item.WorkResourceUrl != null && item.ExpectedTargetVolume != null && item.AttachmentReferences.Count != 0;

    private static LocalOriginalReceipt? CaptureLocalOriginal(ProfileLease lease, string directory, string path, FileDigest digest,
        RegularProfileFileIdentity written)
    {
        try
        {
            lease.EnsureDirectoryIdentity();
            if (RegularProfileFile.TryGetIdentity(path) is not { } file || file.Size != digest.Length
                || !NamesSameLocalFile(written, file)) return null;
            return new(digest.Sha256, Path.GetFileName(path), ProfileDirectoryIdentity.Capture(lease.ProfileDirectory).RelocationToken,
                ProfileDirectoryIdentity.Capture(directory).RelocationToken, file);
        }
        catch (Exception error) when (IsMissingLocalEvidence(error)) { return null; }
    }

    private static string? ReadLocalDestinationIdentity(string directory, bool allowMissing = false)
    {
        if (ProfileSnapshot.FindLinkedEntry(directory) != null) throw new LocalOriginalUnavailableException();
        try
        {
            if ((RegularProfileFile.GetEntryAttributes(directory) & FileAttributes.Directory) == 0)
                throw new LocalOriginalUnavailableException();
        }
        catch (Exception error) when (allowMissing && error is FileNotFoundException or DirectoryNotFoundException)
        { return null; }
        return ProfileDirectoryIdentity.Capture(directory).RelocationToken;
    }

    private static bool NamesSameLocalFile(RegularProfileFileIdentity written, RegularProfileFileIdentity current) =>
        (written.Inode != 0 || written.InodeHigh != 0) && written.Device == current.Device
        && written.Inode == current.Inode && written.InodeHigh == current.InodeHigh;

    private static bool IsPlainLocalFile(string path, SafeFileHandle directory)
    {
        FileAttributes attributes = RegularProfileFile.GetEntryAttributes(path);
        return (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0
            && !FolderSourceEntries.NeedsRecall(attributes)
            && (!OperatingSystem.IsMacOS() || LegacyMediaPosixFile.IsMaterializedDarwinFile(directory, Path.GetFileName(path)));
    }

    private static RegularProfileFileIdentity? ReadLocalCandidateIdentity(string path, SafeFileHandle directory)
    {
        try
        {
            if (IsPlainLocalFile(path, directory) && RegularProfileFile.TryGetIdentity(path) is { } identity
                && (identity.Inode != 0 || identity.InodeHigh != 0)) return identity;
            throw new LocalOriginalUnavailableException(targetChanged: true);
        }
        catch (FileNotFoundException) { return null; }
        catch (Exception error) when (error is not LocalOriginalUnavailableException && IsMissingLocalEvidence(error))
        { throw new LocalOriginalUnavailableException(targetChanged: true); }
    }

    private async Task<ManifestRead> ReadLocalWriterManifestAsync(string directory, SafeFileHandle root, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            string path = Path.Combine(directory, ManifestFileName);
            RegularProfileFileIdentity? current = ReadLocalCandidateIdentity(path, root);
            ManifestRead? cached = FindWriterManifest(directory, current);
            if (cached != null)
            {
                // A cache hit must still name the same file through the pinned target directory.
                using FileStream file = RegularProfileFile.OpenReadRelative(root, ManifestFileName, allowRecall: false);
                if (RegularProfileFile.TryGetIdentity(file) != current || ReadLocalCandidateIdentity(path, root) != current)
                    throw new LocalOriginalUnavailableException(targetChanged: true);
                return cached;
            }

            ManifestRead read = await ReadManifestAsync(directory, ManifestFileName, token, root, allowRecall: false).ConfigureAwait(false);
            if (read.Missing != (current == null) || ReadLocalCandidateIdentity(path, root) != current)
                throw new LocalOriginalUnavailableException(targetChanged: true);
            if (!read.Corrupt && read.Identity == current) RememberWriterManifest(directory, read);
            return read;
        }
        catch (Exception error) when (error is not LocalOriginalUnavailableException && IsMissingLocalEvidence(error))
        { throw new LocalOriginalUnavailableException(targetChanged: true); }
    }

    private async Task<bool> HasSameLocalContentAsync(string path, SafeFileHandle directory, FileDigest expected,
        CancellationToken token, SourceCounters counters)
    {
        try
        {
            if (ReadLocalCandidateIdentity(path, directory) is not { } identity || identity.Size != expected.Length) return false;
            await using FileStream file = RegularProfileFile.OpenReadRelative(directory, Path.GetFileName(path), allowRecall: false);
            if (RegularProfileFile.TryGetIdentity(file) != identity
                || OperatingSystem.IsMacOS() && !LegacyMediaPosixFile.IsMaterializedDarwinFile(file.SafeFileHandle, null))
                throw new LocalOriginalUnavailableException(targetChanged: true);

            ObserveFileHash(path, AdditionalDigests.None);
            FileDigest actual = await Task.Run(() => HashFile(file, token, counters, AdditionalDigests.None), token).ConfigureAwait(false);
            if (RegularProfileFile.TryGetIdentity(file) != identity || ReadLocalCandidateIdentity(path, directory) != identity)
                throw new LocalOriginalUnavailableException(targetChanged: true);
            return actual.Length == expected.Length && actual.Sha256 == expected.Sha256;
        }
        catch (Exception error) when (error is not LocalOriginalUnavailableException && IsMissingLocalEvidence(error))
        { throw new LocalOriginalUnavailableException(targetChanged: true); }
    }

    private static bool AllowsLocalOriginal(DownloadItem item) =>
        item.ImageBoard is BaseImageBoard source && source.AllowsLocalOriginal(item.DownloadUri);

    private static bool IsMissingLocalEvidence(Exception error) => error is IOException or InvalidDataException
        or UnauthorizedAccessException or SqliteException or JsonException or ArgumentException or NotSupportedException;

    private sealed class LocalOriginalUnavailableException(bool preserveTemporary = false, bool targetChanged = false)
        : IOException("The local original could not be verified.")
    {
        internal bool PreserveTemporary { get; } = preserveTemporary;
        internal bool TargetChanged { get; } = targetChanged;
    }

    private sealed class LocalOriginalSource(MediaStore store, WorkStateStore work, MediaWork row, FileStream input,
        SafeFileHandle directoryHandle, RegularProfileFileIdentity manifestIdentity, string targetDirectory,
        string? initialTargetIdentity, LocalOriginalTargetProof? targetProof) : Stream
    {
        private readonly LocalOriginalReceipt _receipt = row.LocalOriginal!;
        private readonly string _directory = Path.GetDirectoryName(row.DestinationPath)!;
        private readonly SourceCounters _counters = TransferMeter.For(TransferMeter.LocalKey);
        private long _read;
        private string? _stagedTargetIdentity;

        internal void BindStagingDirectory()
        {
            try { _stagedTargetIdentity = RequireTargetDirectory(initialTargetIdentity); }
            catch (Exception error) when (error is not LocalOriginalUnavailableException && IsMissingLocalEvidence(error))
            { throw new LocalOriginalUnavailableException(targetChanged: true); }
        }

        internal string StagedTargetIdentity => _stagedTargetIdentity ?? throw new LocalOriginalUnavailableException(targetChanged: true);

        internal void EnsureStagingDirectory()
        {
            try { RequireTargetDirectory(StagedTargetIdentity); }
            catch (Exception error) when (error is not LocalOriginalUnavailableException && IsMissingLocalEvidence(error))
            { throw new LocalOriginalUnavailableException(targetChanged: true); }
        }

        internal SafeFileHandle OpenStagingDirectory()
        {
            EnsureStagingDirectory();
            SafeFileHandle? directory = null;
            try
            {
                directory = ProfileDirectoryIdentity.OpenDirectory(targetDirectory);
                if (ProfileDirectoryIdentity.Capture(directory).RelocationToken != StagedTargetIdentity)
                    throw new LocalOriginalUnavailableException(targetChanged: true);
                SafeFileHandle result = directory;
                directory = null;
                return result;
            }
            catch (Exception error) when (error is not LocalOriginalUnavailableException && IsMissingLocalEvidence(error))
            { throw new LocalOriginalUnavailableException(targetChanged: true); }
            finally { directory?.Dispose(); }
        }

        private string RequireTargetDirectory(string? expectedIdentity)
        {
            string targetIdentity = ReadLocalDestinationIdentity(targetDirectory) ?? throw new LocalOriginalUnavailableException(targetChanged: true);
            if (targetIdentity == _receipt.DirectoryIdentity || expectedIdentity != null && targetIdentity != expectedIdentity
                || targetProof is { } proof && (targetIdentity != proof.DirectoryIdentity
                    || RegularProfileFile.TryGetIdentity(Path.Combine(targetDirectory, ManifestFileName)) != proof.ManifestIdentity))
                throw new LocalOriginalUnavailableException(targetChanged: true);
            return targetIdentity;
        }

        internal void EnsureCurrent(bool publishing = false)
        {
            try
            {
                ProfileLease lease = work.ProfileLease;
                lease.EnsureDirectoryIdentity();
                string path = Path.Combine(_directory, _receipt.Name);
                LegacyTrashStore.RequireDirectoryAvailable(lease, _directory);
                LegacyTrashMediaAccess.RequireAvailable(lease.ProfileDirectory, path);
                if (publishing)
                    RequireTargetDirectory(_stagedTargetIdentity ?? throw new LocalOriginalUnavailableException());
                else if (targetProof != null)
                    RequireTargetDirectory(initialTargetIdentity);
                if (ProfileDirectoryIdentity.Capture(lease.ProfileDirectory).RelocationToken != _receipt.ProfileIdentity
                    || store._readTargetVolume(_directory) != row.TargetVolume
                    || ProfileDirectoryIdentity.Capture(directoryHandle).RelocationToken != _receipt.DirectoryIdentity
                    || ProfileDirectoryIdentity.Capture(_directory).RelocationToken != _receipt.DirectoryIdentity
                    || RegularProfileFile.TryGetIdentity(Path.Combine(_directory, ManifestFileName)) != manifestIdentity
                    || !RegularProfileFile.HasSingleLink(input.SafeFileHandle)
                    || RegularProfileFile.TryGetIdentity(input) != _receipt.FileIdentity
                    || RegularProfileFile.TryGetIdentity(path) != _receipt.FileIdentity
                    || !work.IsCurrentLocalOriginal(row)) throw new LocalOriginalUnavailableException();
            }
            catch (Exception error) when (error is not LocalOriginalUnavailableException && IsMissingLocalEvidence(error))
            { throw new LocalOriginalUnavailableException(); }
        }

        internal void EnsureDigest(DownloadItem target, FileDigest digest)
        {
            if (digest.Length != _receipt.FileIdentity.Size || digest.Sha256 != _receipt.Sha256
                || !ProviderIntegrityAssessment.Assess(MediaIntegrityValidation.Provider(target), Actual(digest)).IsStrictMatch)
                throw new LocalOriginalUnavailableException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try
            {
                int read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                Interlocked.Add(ref _counters.DiskRead, read);
                if (read > _receipt.FileIdentity.Size - _read) throw new LocalOriginalUnavailableException();
                _read += read;
                return read;
            }
            catch (Exception error) when (error is not LocalOriginalUnavailableException && IsMissingLocalEvidence(error))
            { throw new LocalOriginalUnavailableException(); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                input.Dispose();
                directoryHandle.Dispose();
            }
            base.Dispose(disposing);
        }

        public override bool CanRead => input.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _receipt.FileIdentity.Size;
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
