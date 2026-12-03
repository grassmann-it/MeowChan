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

        IReadOnlyList<MediaWork> candidates;
        try { candidates = work.FindLocalOriginals(expected.ToLowerInvariant(), targetUrl, token); }
        catch (Exception error) when (IsMissingLocalEvidence(error)) { return null; }
        foreach (MediaWork candidate in candidates)
        {
            token.ThrowIfCancellationRequested();
            using LocalOriginalSource? origin = await OpenLocalOriginalAsync(item, work, candidate, target, targetProof, token).ConfigureAwait(false);
            if (origin == null) continue;
            try
            {
                return await CommitCoreAsync(item, origin, token, null, null, null, null, localSource: origin).ConfigureAwait(false);
            }
            catch (LocalOriginalUnavailableException) { }
        }
        return null;
    }

    private async Task<LocalOriginalSource?> OpenLocalOriginalAsync(DownloadItem item, WorkStateStore work,
        MediaWork row, ResourceId target, LocalOriginalTargetProof? targetProof, CancellationToken token)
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
            string targetDirectory = Path.GetDirectoryName(Path.GetFullPath(item.DestinationPath))!;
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
                allowRecall: false).ConfigureAwait(false);
            if (manifest.FindById(assetId) is not { } asset
                || asset.Path != path || asset.Length != receipt.FileIdentity.Size || asset.Sha256 != receipt.Sha256
                || !row.AttachmentReferences.Any(reference => IsMatchingLocalBinding(item, row, manifest, reference, receipt))) return null;

            file = RegularProfileFile.OpenReadRelative(directoryHandle, receipt.Name, allowRecall: false);
            if (OperatingSystem.IsMacOS() && !LegacyMediaPosixFile.IsMaterializedDarwinFile(file.SafeFileHandle, null)) return null;
#pragma warning disable CA2000 // Ownership of the handles transfers to the source object.
            var opened = new LocalOriginalSource(this, work, row, file, directoryHandle, manifestIdentity, targetDirectory, targetProof);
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
                || file.Device != written.Device || file.Inode != written.Inode || file.InodeHigh != written.InodeHigh
                || file.Inode == 0 && file.InodeHigh == 0) return null;
            return new(digest.Sha256, Path.GetFileName(path), ProfileDirectoryIdentity.Capture(lease.ProfileDirectory).RelocationToken,
                ProfileDirectoryIdentity.Capture(directory).RelocationToken, file);
        }
        catch (Exception error) when (IsMissingLocalEvidence(error)) { return null; }
    }

    private static bool IsPlainLocalFile(string path, SafeFileHandle directory)
    {
        FileAttributes attributes = RegularProfileFile.GetEntryAttributes(path);
        return (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0
            && !FolderSourceEntries.NeedsRecall(attributes)
            && (!OperatingSystem.IsMacOS() || LegacyMediaPosixFile.IsMaterializedDarwinFile(directory, Path.GetFileName(path)));
    }

    private static bool AllowsLocalOriginal(DownloadItem item) =>
        item.ImageBoard is BaseImageBoard source && source.AllowsLocalOriginal(item.DownloadUri);

    private static bool IsMissingLocalEvidence(Exception error) => error is IOException or InvalidDataException
        or UnauthorizedAccessException or SqliteException or JsonException or ArgumentException or NotSupportedException;

    private sealed class LocalOriginalUnavailableException() : IOException("The local original could not be verified.");

    private sealed class LocalOriginalSource(MediaStore store, WorkStateStore work, MediaWork row, FileStream input,
        SafeFileHandle directoryHandle, RegularProfileFileIdentity manifestIdentity, string targetDirectory,
        LocalOriginalTargetProof? targetProof) : Stream
    {
        private readonly LocalOriginalReceipt _receipt = row.LocalOriginal!;
        private readonly string _directory = Path.GetDirectoryName(row.DestinationPath)!;
        private readonly SourceCounters _counters = TransferMeter.For(TransferMeter.LocalKey);
        private long _read;

        internal void EnsureCurrent(bool publishing = false)
        {
            try
            {
                ProfileLease lease = work.ProfileLease;
                lease.EnsureDirectoryIdentity();
                string path = Path.Combine(_directory, _receipt.Name);
                LegacyTrashStore.RequireDirectoryAvailable(lease, _directory);
                LegacyTrashMediaAccess.RequireAvailable(lease.ProfileDirectory, path);
                if (publishing || targetProof != null)
                {
                    using var target = ProfileDirectoryIdentity.OpenDirectory(targetDirectory);
                    string targetIdentity = ProfileDirectoryIdentity.Capture(target).RelocationToken;
                    if (targetIdentity == _receipt.DirectoryIdentity
                        || targetProof is { } proof && (targetIdentity != proof.DirectoryIdentity
                            || RegularProfileFile.TryGetIdentity(Path.Combine(targetDirectory, ManifestFileName)) != proof.ManifestIdentity))
                        throw new LocalOriginalUnavailableException();
                }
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
