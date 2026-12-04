using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Persistence;

namespace MeowChan.Storage;

public sealed partial class MediaStore
{
    /// <summary>
    /// The neutral manifest source address for local files. Importers with a public web source may supply that address.
    /// </summary>
    internal const string LocalImportSourceUrl = "meowchan-import:local-file";

    /// <summary>
    /// Copies one local file into a managed media folder and publishes it in that folder's manifest, with the same steps as
    /// a download commit: a create-only temporary file, hashing while copying, flush, the directory lease, a create-only
    /// move and an atomic manifest replacement. The copy must have exactly <paramref name="expectedLength"/> bytes and
    /// <paramref name="expectedSha256"/> (measured when the import was checked); a source that changed since fails with
    /// <see cref="InvalidDataException"/> and leaves nothing behind. A foreign file at the destination is never
    /// overwritten (a conflict name is used); a retry of the same item with the same bytes reuses the published file.
    /// A damaged manifest is never replaced and, like a manifest that records other bytes for the item, fails with
    /// <see cref="ManagedImportFolderException"/> (a problem of the target, not of the source). After publication starts, cancellation no longer splits the commit.
    /// The source stream stays owned by the caller.
    /// </summary>
    internal async Task<MediaCommitResult> CommitLocalFileAsync(string directory, string requestedFileName, string mediaIdentifier,
        string? originalFileName, Stream source, string expectedSha256, long expectedLength, CancellationToken cancellationToken,
        Uri? publicSource = null, LocalImportTargetVolume? targetVolume = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaIdentifier);
        directory = Path.GetFullPath(directory);
        if (!IsSafeFileName(requestedFileName) || IsMetadataName(requestedFileName))
            throw new ArgumentException("The requested name must be a portable file name outside the store's metadata namespace.", nameof(requestedFileName));
        if (expectedSha256 is not { Length: 64 } || expectedLength < 0) throw new ArgumentException("A measured SHA-256 and length are required.");
        if (publicSource != null && (!publicSource.IsAbsoluteUri || publicSource.Scheme != Uri.UriSchemeHttps || publicSource.UserInfo.Length != 0))
            throw new ArgumentException("The import source must be a public HTTPS address.", nameof(publicSource));
        string sourceUrl = publicSource?.AbsoluteUri ?? LocalImportSourceUrl;
        cancellationToken.ThrowIfCancellationRequested();
        targetVolume?.Require(directory);
        bool createdDirectory = !Directory.Exists(directory);
        bool committed = false;
        Directory.CreateDirectory(directory);
        string destination = Path.Combine(directory, requestedFileName);
        string temporaryPath = Path.Combine(directory, ".meowchan-media-" + Guid.NewGuid().ToString("N") + ".part");
        try
        {
            FileDigest digest;
            targetVolume?.Require(directory);
            await using (FileStream temporaryStream = new(temporaryPath, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                digest = await CopyAndHashAsync(source, temporaryStream, cancellationToken, null, expectedLength).ConfigureAwait(false);
                if (digest.Length != expectedLength || digest.Sha256 != expectedSha256)
                    throw new InvalidDataException("The source file changed after it was checked.");
                await temporaryStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                temporaryStream.Flush(flushToDisk: true);
            }

            SemaphoreSlim directoryLock = _directoryLocks.GetOrAdd(directory, _ => new SemaphoreSlim(1, 1));
            await directoryLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                using (FileStream directoryLease = await AcquireDirectoryLeaseAsync(directory, DirectoryLeaseFileName,
                    cancellationToken, localImportTarget: targetVolume).ConfigureAwait(false))
                {
                    ForgetVerifiedFile(destination);
                    ManifestRead manifestRead = await ReadWriterManifestAsync(directory, cancellationToken, targetVolume).ConfigureAwait(false);
                    if (manifestRead.Corrupt) throw new ManagedImportFolderException("The managed import folder has a damaged manifest.");
                    string publishedPath = destination;
                    bool reused = false;
                    if (manifestRead.Manifest.Entries.TryGetValue(requestedFileName, out MediaManifestEntry? existing))
                    {
                        // Item ids are unique: an entry under this name is only ever an earlier attempt of this very item.
                        if (existing.MediaIdentifier != mediaIdentifier || existing.Sha256 != digest.Sha256 || existing.Length != digest.Length
                            || existing.SourceUrl != sourceUrl
                            || !TryGetEntryPath(directory, existing.FileName, out string? recorded)
                            || !await HasSameContentAsync(recorded!, digest, cancellationToken).ConfigureAwait(false))
                            throw new ManagedImportFolderException("The managed import folder already records other bytes for this item.");
                        targetVolume?.Require(directory);
                        committed = true;
                        return new MediaCommitResult(recorded!, digest.Length, digest.Sha256, true)
                        { AssetId = GetAssetId(requestedFileName, existing) };
                    }
                    if (File.Exists(destination) || Directory.Exists(destination))
                    {
                        if (!Directory.Exists(destination) && await HasSameContentAsync(destination, digest, cancellationToken).ConfigureAwait(false))
                            reused = true; // A stop between the move and the manifest save left exactly these bytes.
                        else
                        {
                            for (int conflictNumber = 0; ; conflictNumber = checked(conflictNumber + 1))
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                publishedPath = GetConflictPath(destination, digest.Sha256, conflictNumber);
                                if (!File.Exists(publishedPath) && !Directory.Exists(publishedPath)) break;
                                if (!Directory.Exists(publishedPath)
                                    && await HasSameContentAsync(publishedPath, digest, cancellationToken).ConfigureAwait(false)) { reused = true; break; }
                            }
                        }
                    }
                    MediaManifestEntry entry = new()
                    {
                        MediaIdentifier = mediaIdentifier,
                        Variant = "original",
                        SourceUrl = sourceUrl,
                        FileName = Path.GetFileName(publishedPath),
                        Length = digest.Length,
                        Sha256 = digest.Sha256,
                        Md5 = Convert.ToBase64String(digest.Md5),
                        Sha1 = Convert.ToBase64String(digest.Sha1),
                        OriginalFileName = originalFileName
                    };
                    ValidateOriginalPublicationPath(manifestRead.Manifest, publishedPath);
                    cancellationToken.ThrowIfCancellationRequested();
                    targetVolume?.Require(directory);
                    // No overwrite: a competing or foreign destination is never truncated.
                    bool moved = false;
                    if (!reused)
                    {
                        _moveFile(temporaryPath, publishedPath, false);
                        moved = true;
                    }
                    try
                    {
                        await SaveManifestEditAsync(directory, manifestRead, current =>
                        {
                            ValidateOriginalPublicationPath(current, publishedPath);
                            if (current.Entries.TryGetValue(requestedFileName, out var saved) && saved != entry)
                                throw new ManagedImportFolderException("The replacement manifest records another item under this name.");
                            current.Entries[requestedFileName] = entry;
                            AddAsset(current, requestedFileName, entry);
                            return true;
                        }, targetVolume).ConfigureAwait(false);
                        committed = true;
                        return new MediaCommitResult(publishedPath, digest.Length, digest.Sha256, reused) { AssetId = GetAssetId(requestedFileName, entry) };
                    }
                    catch
                    {
                        // Manifest publication failed after moving our own copy: remove it under the directory lease so no orphaned file remains.
                        if (moved && targetVolume?.Matches(directory) != false) DeleteOwnTemporaryFile(publishedPath);
                        throw;
                    }
                }
            }
            finally
            {
                if (!committed && targetVolume?.Matches(directory) != false)
                {
                    DeleteOwnTemporaryFile(temporaryPath);
                    if (createdDirectory) TryRemoveEmptyUnpublishedBatchDirectory(directory);
                }
                directoryLock.Release();
            }
        }
        finally
        {
            // After a mount change these paths may belong to somebody else's filesystem.
            if (targetVolume?.Matches(directory) != false)
            {
                DeleteOwnTemporaryFile(temporaryPath);
                if (!committed && createdDirectory) TryRemoveEmptyUnpublishedBatchDirectory(directory);
            }
        }
    }

    /// <summary>
    /// Recovery cleanup for an interrupted local import batch: under the directory lease, removes only
    /// unreferenced files whose exact name, length and SHA-256 match the interrupted items (never touching
    /// manifest-committed assets, corrupt folders or foreign files), plus orphaned store temporary files.
    /// </summary>
    internal async Task CleanupUnpublishedLocalImportFilesAsync(string directory,
        IReadOnlyList<(string RequestedFileName, string Sha256, long Length)> unpublishedItems,
        CancellationToken cancellationToken, LocalImportTargetVolume? targetVolume = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(unpublishedItems);
        directory = Path.GetFullPath(directory);
        targetVolume?.Require(directory);
        if (!Directory.Exists(directory)) return;
        SemaphoreSlim directoryLock = _directoryLocks.GetOrAdd(directory, _ => new SemaphoreSlim(1, 1));
        await directoryLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            bool removeEmptyDirectory = false;
            using (FileStream directoryLease = await AcquireDirectoryLeaseAsync(directory, DirectoryLeaseFileName,
                cancellationToken, localImportTarget: targetVolume).ConfigureAwait(false))
            {
                ManifestRead manifestRead = await ReadWriterManifestAsync(directory, cancellationToken, targetVolume).ConfigureAwait(false);
                targetVolume?.Require(directory);
                if (manifestRead.Corrupt) return;

                StringComparer nameComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
                HashSet<string> referenced = new(nameComparer);
                foreach (KeyValuePair<string, MediaManifestEntry> pair in manifestRead.Manifest.Entries)
                {
                    referenced.Add(pair.Key);
                    if (!string.IsNullOrEmpty(pair.Value.FileName)) referenced.Add(pair.Value.FileName);
                }
                foreach (MediaManifestAsset asset in manifestRead.Manifest.Assets.Values)
                {
                    if (!string.IsNullOrEmpty(asset.RequestedFileName)) referenced.Add(asset.RequestedFileName);
                    if (!string.IsNullOrEmpty(asset.Entry?.FileName)) referenced.Add(asset.Entry.FileName);
                }

                foreach ((string requestedFileName, string sha256, long length) in unpublishedItems)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!IsSafeFileName(requestedFileName) || IsMetadataName(requestedFileName)
                        || sha256 is not { Length: 64 } || length < 0) continue;
                    string destination = Path.Combine(directory, requestedFileName);
                    if (!referenced.Contains(requestedFileName))
                        await TryDeleteMatchingRegularFileAsync(directory, destination, sha256, length, cancellationToken, targetVolume).ConfigureAwait(false);
                    for (int conflictNumber = 0; conflictNumber < 64; conflictNumber++)
                    {
                        string conflictPath = GetConflictPath(destination, sha256, conflictNumber);
                        if (!File.Exists(conflictPath)) break;
                        if (!referenced.Contains(Path.GetFileName(conflictPath)))
                            await TryDeleteMatchingRegularFileAsync(directory, conflictPath, sha256, length, cancellationToken, targetVolume).ConfigureAwait(false);
                    }
                }

                CleanupOwnTemporaryParts(directory, targetVolume);
                removeEmptyDirectory = manifestRead.Missing && manifestRead.Manifest.Entries.Count == 0;
            }

            if (removeEmptyDirectory) TryRemoveEmptyUnpublishedBatchDirectory(directory, targetVolume);
            targetVolume?.Require(directory);
        }
        finally
        {
            directoryLock.Release();
        }
    }

    private static async Task TryDeleteMatchingRegularFileAsync(string directory, string path, string expectedSha256,
        long expectedLength, CancellationToken cancellationToken, LocalImportTargetVolume? targetVolume)
    {
        targetVolume?.Require(directory);
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return; }
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return;

        bool matches = false;
        try
        {
            await using FileStream stream = RegularProfileFile.OpenRead(path);
            if (stream.Length != expectedLength) return;
            FileDigest digest = await Task.Run(() => HashFile(stream, cancellationToken, null, AdditionalDigests.None, expectedLength),
                cancellationToken).ConfigureAwait(false);
            matches = digest.Length == expectedLength
                && string.Equals(digest.Sha256, expectedSha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return;
        }

        if (matches)
        {
            targetVolume?.Require(directory);
            DeleteOwnTemporaryFile(path);
        }
    }

    private static void CleanupOwnTemporaryParts(string directory, LocalImportTargetVolume? targetVolume)
    {
        targetVolume?.Require(directory);
        try
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                string name = Path.GetFileName(entry);
                if (!IsOwnTemporaryPartName(name)) continue;
                FileAttributes attributes;
                try { attributes = File.GetAttributes(entry); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) continue;
                targetVolume?.Require(directory);
                DeleteOwnTemporaryFile(entry);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static bool IsOwnTemporaryPartName(string name)
    {
        const string mediaPrefix = ".meowchan-media-";
        const string manifestPrefix = ".meowchan-manifest-";
        string? prefix = name.StartsWith(mediaPrefix, StringComparison.Ordinal) ? mediaPrefix
            : name.StartsWith(manifestPrefix, StringComparison.Ordinal) ? manifestPrefix : null;
        return prefix != null && name.EndsWith(".part", StringComparison.Ordinal)
            && name.Length == prefix.Length + 32 + 5
            && Guid.TryParseExact(name.AsSpan(prefix.Length, 32), "N", out _);
    }

    private static void TryRemoveEmptyUnpublishedBatchDirectory(string directory, LocalImportTargetVolume? targetVolume = null)
    {
        targetVolume?.Require(directory);
        try
        {
            if (!Directory.Exists(directory) || File.Exists(Path.Combine(directory, ManifestFileName))) return;
            StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            string? leasePath = null;
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                string name = Path.GetFileName(entry);
                if (string.Equals(name, DirectoryLeaseFileName, comparison))
                {
                    leasePath = entry;
                    continue;
                }
                return;
            }
            if (leasePath != null)
            {
                targetVolume?.Require(directory);
                DeleteOwnTemporaryFile(leasePath);
            }
            targetVolume?.Require(directory);
            Directory.Delete(directory, recursive: false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>
/// The managed import folder (not the source file) cannot take the copy: its manifest is damaged or records other bytes for
/// this item. Kept apart from <see cref="InvalidDataException"/>, which means "the source changed".
/// </summary>
internal sealed class ManagedImportFolderException(string message) : IOException(message);

/// <summary>Optional same-volume requirement for a local import with a user-confirmed destination.</summary>
internal sealed class LocalImportTargetVolume(string confirmedDirectory, Func<string, string?> readVolume)
{
    private readonly string? _identity = readVolume(confirmedDirectory);
    internal string? Identity => _identity;

    internal bool Matches(string directory) => _identity != null &&
        string.Equals(_identity, readVolume(directory), StringComparison.Ordinal);

    internal void Require(string directory)
    {
        if (!Matches(directory)) throw new LocalImportTargetChangedException();
    }
}

internal sealed class LocalImportTargetChangedException() : Exception("The confirmed import volume is unavailable.");
