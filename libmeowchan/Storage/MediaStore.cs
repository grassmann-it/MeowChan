using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.Persistence;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Storage;

public sealed record MediaCommitResult(string Path, long Length, string Sha256, bool Reused)
{
    /// <summary>The concrete asset in the thread manifest, set by MediaStore after commit or restore.</summary>
    public string? AssetId { get; init; }
    public string? AcquisitionRevisionKey { get; init; }
    public IReadOnlyList<string> AttachmentRevisionKeys { get; init; } = Array.Empty<string>();

    /// <summary>
    /// Media-tag hand-overs from earlier keys of the same attachment and bytes to the keys this commit newly
    /// bound; empty when nothing was newly bound. Computed from the manifest already in memory at commit time.
    /// </summary>
    internal IReadOnlyList<MeowChan.Tags.MediaTagKeyHandover> TagHandovers { get; init; } = Array.Empty<MeowChan.Tags.MediaTagKeyHandover>();
    internal LocalOriginalReceipt? LocalOriginal { get; init; }
}

/// <summary>
/// Commits verified media and a versioned per-thread manifest. Directory leases serialize
/// publication and manifest changes between cooperating instances and processes. Network body
/// copying happens before the lease is acquired. Programs that ignore file locks are outside
/// this coordination contract. Successfully verified files may reuse in-memory proof for at
/// most ten minutes while file timestamps, length, expectations and manifest entry are unchanged.
/// Changes preserving every fingerprint field are detected by the first restore at or after
/// that fixed deadline. Cache hits do not extend it; restarting the store discards all proof.
/// </summary>
public sealed partial class MediaStore
{
    internal const string ManifestFileName = ".meowchan-manifest.json";
    internal const string LegacyManifestFileName = ".ochan-manifest.json";
    private const string DirectoryLeaseFileName = ".meowchan-store.lock";
    private const string LegacyDirectoryLeaseFileName = ".ochan-store.lock";
    private const int ManifestVersion = 5;
    private const int MaximumManifestBytes = 32 * 1024 * 1024;
    private const int MaximumRecoveryCandidates = 256;
    private const int MaximumVerificationCacheEntries = 4096;
    private static readonly TimeSpan VerificationCacheLifetime = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _directoryLocks = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly Action<string, string, bool> _moveFile;
    private readonly Func<string, string?> _readTargetVolume;
    private readonly TimeSpan _directoryLeaseTimeout;
    private readonly TimeProvider _timeProvider;
    private readonly Action<string>? _onFileHashStarting;
    private readonly int _verificationCacheCapacity;
    private readonly object _verificationCacheSync = new object();
    private readonly Dictionary<string, VerifiedFile> _verifiedFiles = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public MediaStore(TimeProvider? timeProvider = null) : this(File.Move, timeProvider: timeProvider)
    {
    }

    // The internal observer counts real disk hashing; it never substitutes verification results.
    internal MediaStore(Action<string, string, bool> moveFile, TimeSpan? directoryLeaseTimeout = null,
        TimeProvider? timeProvider = null, Action<string>? onFileHashStarting = null,
        int verificationCacheCapacity = MaximumVerificationCacheEntries, Func<string, string?>? readTargetVolume = null)
    {
        _moveFile = moveFile ?? throw new ArgumentNullException(nameof(moveFile));
        _readTargetVolume = readTargetVolume ?? DownloadVolumeIdentity.Read;
        _directoryLeaseTimeout = directoryLeaseTimeout ?? TimeSpan.FromSeconds(30);
        if (_directoryLeaseTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(directoryLeaseTimeout));
        }

        if (verificationCacheCapacity < 1 || verificationCacheCapacity > MaximumVerificationCacheEntries)
        {
            throw new ArgumentOutOfRangeException(nameof(verificationCacheCapacity));
        }

        _timeProvider = timeProvider ?? TimeProvider.System;
        _onFileHashStarting = onFileHashStarting;
        _verificationCacheCapacity = verificationCacheCapacity;
    }

    /// <summary>
    /// Reuses a manifest-verified file, or imports an existing file whose size and provider MD5
    /// both match. Unknown existing files are never accepted merely because they exist.
    /// </summary>
    public Task<MediaCommitResult?> TryRestoreAsync(DownloadItem item, CancellationToken cancellationToken) =>
        TryRestoreAsync(item, cancellationToken, null);

    internal async Task<MediaCommitResult?> TryRestoreAsync(DownloadItem item, CancellationToken cancellationToken,
        Action<LocalOriginalTargetProof>? observeBoundTarget)
    {
        string destination = GetDestination(item);
        if (ReservedDownloadPath(item.ContentProfileLease?.ProfileDirectory, item) is { } reserved)
            throw new LegacyTrashMediaUnavailableException(reserved);
        MediaIntegrityValidation.ValidateItem(item);
        byte[]? expectedMd5 = ValidateExpectedMetadata(item);
        cancellationToken.ThrowIfCancellationRequested();
        string directory = Path.GetDirectoryName(destination)!;
        if (!HasRestoreInputs(item, destination, expectedMd5))
        {
            ForgetVerifiedFile(destination);
            return null;
        }

        SemaphoreSlim directoryLock = _directoryLocks.GetOrAdd(directory, _ => new SemaphoreSlim(1, 1));

        await directoryLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Opening the lease never creates the thread directory. A missing destination can
            // still be imported from its legacy path below, without a read probe creating files.
            using FileStream directoryLease = await AcquireDirectoryLeaseAsync(directory, item, cancellationToken).ConfigureAwait(false);
            LocalOriginalTargetProof? localTarget = observeBoundTarget == null ? null : ReadLocalOriginalTarget(item, directory);
            ManifestRead manifestRead = await ReadWriterManifestAsync(directory, cancellationToken, item: item).ConfigureAwait(false);
            if (manifestRead.Corrupt && item.AttachmentReferences.Count > 0)
                throw new InvalidDataException("Cannot bind media from a corrupt manifest.");
            RequireAvailableBindings(manifestRead.Manifest, item, directory);
            MediaCommitResult? bound = await TryRestoreBoundAsync(manifestRead.Manifest, item, directory, cancellationToken,
                localTarget is { } proof ? digest => observeBoundTarget!(proof with { Sha256 = digest }) : null).ConfigureAwait(false);
            if (bound != null)
            {
                using IDisposable? publication = item.AcquirePublicationFence == null ? null
                    : await item.AcquirePublicationFence(cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                RequireTargetVolume(directory, item);
                item.AuthorizePublication?.Invoke();
                LegacyTrashMediaAccess.RequireAvailable(item.ContentProfileLease?.ProfileDirectory, bound.Path);
                return bound;
            }
            // New observed references require their own acquisition, never legacy size/mediaId inference.
            if (item.AttachmentReferences.Count > 0) return null;
            (MediaCommitResult? strict, bool ambiguous) = await TryRestoreStrictAsync(manifestRead.Manifest, item,
                destination, directory, expectedMd5, cancellationToken).ConfigureAwait(false);
            if (strict != null)
            {
                using IDisposable? publication = item.AcquirePublicationFence == null ? null
                    : await item.AcquirePublicationFence(cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                RequireTargetVolume(directory, item);
                item.AuthorizePublication?.Invoke();
                LegacyTrashMediaAccess.RequireAvailable(item.ContentProfileLease?.ProfileDirectory, strict.Path);
                return strict;
            }
            if (ambiguous) return null;
            ForgetVerifiedFile(destination);

            if (item.ExpectedSize.HasValue && expectedMd5 != null)
            {
                FileDigest? digest = await TryHashFileAsync(destination, cancellationToken, item.ExpectedSize.Value, CountersFor(item)).ConfigureAwait(false);
                if (digest != null && MatchesExpected(item, expectedMd5, digest))
                {
                    ValidateOriginalPublicationPath(manifestRead.Manifest, destination);
                    cancellationToken.ThrowIfCancellationRequested();
                    using IDisposable? publication = item.AcquirePublicationFence == null ? null
                        : await item.AcquirePublicationFence(cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    RequireTargetVolume(directory, item);
                    item.AuthorizePublication?.Invoke();
                    LegacyTrashMediaAccess.RequireAvailable(item.ContentProfileLease?.ProfileDirectory, destination);
                    AddManifestEntry(manifestRead.Manifest, item, destination, digest);
                    await SaveManifestAsync(directory, manifestRead, CancellationToken.None, item: item).ConfigureAwait(false);
                    return ToResult(item, destination, digest, true);
                }

                // A failed manifest commit can leave a complete file at a conflict path. Recover
                // only our bounded naming family, and require the provider's independent proof.
                foreach ((string candidatePath, string candidateSha256) in EnumerateConflictCandidates(destination))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (LegacyTrashMediaAccess.IsReserved(item.ContentProfileLease?.ProfileDirectory, candidatePath)) continue;
                    FileDigest? candidateDigest = await TryHashFileAsync(candidatePath, cancellationToken,
                        item.ExpectedSize.Value, CountersFor(item)).ConfigureAwait(false);
                    if (candidateDigest == null || candidateDigest.Sha256 != candidateSha256
                        || !MatchesExpected(item, expectedMd5, candidateDigest))
                    {
                        continue;
                    }

                    ValidateOriginalPublicationPath(manifestRead.Manifest, candidatePath);
                    cancellationToken.ThrowIfCancellationRequested();
                    using IDisposable? publication = item.AcquirePublicationFence == null ? null
                        : await item.AcquirePublicationFence(cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    RequireTargetVolume(directory, item);
                    item.AuthorizePublication?.Invoke();
                    LegacyTrashMediaAccess.RequireAvailable(item.ContentProfileLease?.ProfileDirectory, candidatePath);
                    AddManifestEntry(manifestRead.Manifest, item, candidatePath, candidateDigest);
                    await SaveManifestAsync(directory, manifestRead, CancellationToken.None, item: item).ConfigureAwait(false);
                    return ToResult(item, candidatePath, candidateDigest, true);
                }
            }
        }
        catch (DirectoryNotFoundException)
        {
            // No current thread directory exists. Legacy import, if verified, will create it.
            ForgetVerifiedFile(destination);
        }
        finally
        {
            directoryLock.Release();
        }

        if (item.ExpectedSize.HasValue && expectedMd5 != null && !string.IsNullOrWhiteSpace(item.LegacyPath))
        {
            string legacyPath = Path.GetFullPath(item.LegacyPath);
            if (!PathsEqual(legacyPath, destination) && File.Exists(legacyPath))
            {
                LegacyTrashMediaAccess.RequireAvailable(item.ContentProfileLease?.ProfileDirectory, legacyPath);
                try
                {
                    await using FileStream legacyStream = OpenRead(legacyPath);
                    LegacyTrashMediaAccess.RequireAvailable(item.ContentProfileLease?.ProfileDirectory, legacyPath);
                    MediaCommitResult imported = await CommitAsync(item, legacyStream, cancellationToken).ConfigureAwait(false);
                    return imported with { Reused = true };
                }
                catch (InvalidDataException)
                {
                    // An ambiguous or incomplete old download is preserved and needs a fresh source.
                    return null;
                }
                catch (FileNotFoundException)
                {
                    return null;
                }
                catch (DirectoryNotFoundException)
                {
                    return null;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Copies and verifies a complete stream before publication. After publication starts the
    /// manifest commit is deliberately not cancelled, so cancellation cannot split that step.
    /// On a manifest failure the complete file remains recoverable, but no success is returned.
    /// The source stream remains owned by the caller.
    /// </summary>
    public Task<MediaCommitResult> CommitAsync(DownloadItem item, Stream source,
        CancellationToken cancellationToken, Func<int, CancellationToken, Task>? throttleAsync = null)
        => CommitCoreAsync(item, source, cancellationToken, throttleAsync, null, null, null);

    internal Task<MediaCommitResult> CommitAuthorizedAsync(DownloadItem item, Stream source,
        Action authorizeCommit, CancellationToken cancellationToken, Func<int, CancellationToken, Task> throttle)
        => CommitCoreAsync(item, source, cancellationToken, throttle, null, authorizeCommit, null);

    internal Task<MediaCommitResult> CommitDownloadAsync(DownloadItem item, Stream source,
        CancellationToken cancellationToken, Func<int, CancellationToken, Task> throttle,
        MediaRangeValidator validator, MediaDownloadPartial? prefix, Action<MediaDownloadPartial> retain)
        => CommitCoreAsync(item, source, cancellationToken, throttle, null, null, null,
            validator: validator, prefix: prefix, retain: retain);

    internal bool CanResumeDownload(DownloadItem item, MediaDownloadPartial partial, ProfileLease? profile = null)
        => PathsEqual(Path.GetFullPath(item.DestinationPath), Path.GetFullPath(partial.Item.DestinationPath))
            && item.ExpectedTargetVolume == partial.Item.ExpectedTargetVolume
            && ReferenceEquals(profile ?? item.ContentProfileLease, partial.Item.ContentProfileLease)
            && ReferenceEquals(item.Thread, partial.Item.Thread)
            && item.WorkGeneration == partial.Item.WorkGeneration
            && MediaIntegrityValidation.Acquisition(item) == partial.Revision
            && (item.MaximumActualBytes == null || partial.Validator.Length <= item.MaximumActualBytes)
            && MatchesTargetVolume(Path.GetDirectoryName(partial.Path)!, item)
            && RegularProfileFile.TryGetIdentity(partial.Path) == partial.Identity;

    internal MediaDownloadPartial? RestoreDownloadPartial(DownloadItem item, MediaDownloadResumeReceipt receipt, bool mayRetry)
    {
        const string prefix = ".meowchan-media-";
        const string suffix = ".part";
        string file = receipt.FileName;
        if (file == null || file.Length != prefix.Length + 32 + suffix.Length
            || !file.StartsWith(prefix, StringComparison.Ordinal) || !file.EndsWith(suffix, StringComparison.Ordinal)
            || !Guid.TryParseExact(file.AsSpan(prefix.Length, 32), "N", out _)
            || string.IsNullOrWhiteSpace(receipt.TargetVolume)) return null;
        string directory = Path.GetDirectoryName(Path.GetFullPath(item.DestinationPath))!;
        string path = Path.Combine(directory, file);
        if (mayRetry && item.Filter == null && item.ExpectedMimeType == null
            && item.ExpectedTargetVolume == receipt.TargetVolume && receipt.ReadValidator() is { } validator
            && receipt.Revision == MediaIntegrityValidation.Acquisition(item))
        {
            MediaDownloadPartial partial = new(path, item, receipt.Revision, validator, receipt.Identity);
            // A missing mount is a storage wait. Recheck the file when its volume returns.
            if (!MatchesTargetVolume(directory, item) || CanResumeDownload(item, partial)) return partial;
        }
        DiscardDownloadPartial(path, item.WithTargetVolume(receipt.TargetVolume), receipt.Identity);
        return null;
    }

    internal void DiscardDownloadPartial(MediaDownloadPartial partial) => DiscardDownloadPartial(partial.Path, partial.Item, partial.Identity);

    private void DiscardDownloadPartial(string path, DownloadItem item, RegularProfileFileIdentity identity)
    {
        if (item.ContentProfileLease is not { IsHeld: false } && MatchesTargetVolume(Path.GetDirectoryName(path)!, item)
            && RegularProfileFile.TryGetIdentity(path) == identity)
            DeleteOwnTemporaryFile(path);
    }

    internal Task<MediaCommitResult> CommitVerifiedAsync(DownloadItem item, Stream source, string sha256,
        Action authorizeCommit, CancellationToken cancellationToken, Func<string, CancellationToken, Task>? recordTemporary = null)
        => CommitCoreAsync(item, source, cancellationToken, null, sha256, authorizeCommit, recordTemporary);

    private async Task<MediaCommitResult> CommitCoreAsync(DownloadItem item, Stream source,
        CancellationToken cancellationToken, Func<int, CancellationToken, Task>? throttleAsync,
        string? expectedSha256, Action? authorizeCommit, Func<string, CancellationToken, Task>? recordTemporary,
        LocalOriginalSource? localSource = null, MediaRangeValidator? validator = null,
        MediaDownloadPartial? prefix = null, Action<MediaDownloadPartial>? retain = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        SourceMediaIntegrityPolicySnapshot? startedPolicy = item.MediaIntegrityPolicy?.GetSnapshot();
        string destination = GetDestination(item);
        MediaIntegrityValidation.ValidateItem(item);
        byte[]? expectedMd5 = ValidateExpectedMetadata(item);
        SourceCounters counters = CountersFor(item);
        string directory = Path.GetDirectoryName(destination)!;
        PrepareDownloadDirectory(item, cancellationToken, createForCommit: true);
        localSource?.BindStagingDirectory();
        string temporaryPath = prefix?.Path ?? Path.Combine(directory, ".meowchan-media-" + Guid.NewGuid().ToString("N") + ".part");
        bool ownsTemporary = false;
        RegularProfileFileIdentity? interruptedFile = null;
        RegularProfileFileIdentity? localTemporaryIdentity = null;
        RegularProfileFileIdentity? localFlushedIdentity = null;

        try
        {
            if (recordTemporary != null) await recordTemporary(temporaryPath, cancellationToken).ConfigureAwait(false);
            FileDigest digest;
            SourceMediaIntegrityPolicySnapshot? policy;
            RegularProfileFileIdentity? localOriginalWritten = null;
            bool recordLocalOriginal = CanRecordLocalOriginal(item);
            RequireTargetVolume(directory, item);
            await using (FileStream temporaryStream = prefix == null
                ? OpenDownloadTemporary(temporaryPath, recordLocalOriginal || validator != null, ref ownsTemporary)
                : OpenDownloadPrefix(item, prefix))
            {
                ownsTemporary = true;
                if (localSource != null)
                    localTemporaryIdentity = RegularProfileFile.TryGetIdentity(temporaryStream);
                try
                {
                    digest = await CopyAndHashAsync(source, temporaryStream, cancellationToken, throttleAsync,
                        item.MaximumActualBytes, counters, prefix?.Offset ?? 0, validator?.Length).ConfigureAwait(false);
                }
                catch (Exception error) when (validator != null && retain != null && !cancellationToken.IsCancellationRequested
                    && error is HttpIOException or HttpRequestException or TimeoutException)
                {
                    await temporaryStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                    interruptedFile = RegularProfileFile.TryGetIdentity(temporaryStream);
                    throw;
                }
                localSource?.EnsureDigest(item, digest);
                policy = MediaIntegrityValidation.AuthorizeAssessment(item, Actual(digest));
                if (policy != null && policy != startedPolicy) throw new InvalidDataException("Source permission changed during transfer.");
                if (expectedSha256 != null && digest.Sha256 != expectedSha256)
                {
                    throw new InvalidDataException("The media copy differs from its verified stage SHA256.");
                }

                await temporaryStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                temporaryStream.Flush(flushToDisk: true);
                if (policy == null && recordLocalOriginal)
                    localOriginalWritten = RegularProfileFile.TryGetIdentity(temporaryStream);
            }
            if (localSource != null)
            {
                if (localOriginalWritten is not { } flushed || RegularProfileFile.TryGetIdentity(temporaryPath) is not { } named
                    || !NamesSameLocalFile(flushed, named) || named.Size != digest.Length)
                    throw new LocalOriginalUnavailableException(preserveTemporary: true, targetChanged: true);
                localFlushedIdentity = named;
            }

            SemaphoreSlim directoryLock = _directoryLocks.GetOrAdd(directory, _ => new SemaphoreSlim(1, 1));
            await directoryLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                using FileStream directoryLease = await AcquireDirectoryLeaseAsync(directory, item, cancellationToken).ConfigureAwait(false);
                using SafeFileHandle? localTargetRoot = localSource?.OpenStagingDirectory();
                ForgetVerifiedFile(destination);
                ManifestRead manifestRead = await ReadWriterManifestAsync(directory, cancellationToken, item: item,
                    localTargetRoot: localTargetRoot).ConfigureAwait(false);
                if (manifestRead.Corrupt && item.AttachmentReferences.Count > 0)
                    throw new InvalidDataException("Cannot publish attachment bindings over a corrupt manifest.");
                string publishedPath = destination;
                bool reused = false;

                Task<bool> HasSamePublishContentAsync(string path) => localTargetRoot == null
                    ? HasSameContentAsync(path, digest, cancellationToken, counters)
                    : HasSameLocalContentAsync(path, localTargetRoot, digest, cancellationToken, counters);

                // An exact prior binding is immutable, even when another version became current.
                string? boundPath = BoundPathForCommit(manifestRead.Manifest, item, digest, directory);
                if (boundPath != null)
                {
                    LegacyTrashMediaAccess.RequireAvailable(item.ContentProfileLease?.ProfileDirectory, boundPath);
                    publishedPath = boundPath;
                    reused = await HasSamePublishContentAsync(boundPath).ConfigureAwait(false);
                    if (!reused && (File.Exists(boundPath) || Directory.Exists(boundPath)))
                        throw new InvalidDataException("The immutable bound asset was modified.");
                }
                // Prefer a previously assigned conflict path when it still contains these exact bytes.
                else if (manifestRead.Manifest.Entries.TryGetValue(Path.GetFileName(destination), out MediaManifestEntry? entry)
                    && EntryMatchesItem(entry, item)
                    && TryGetEntryPath(directory, entry!.FileName, out string? recordedPath)
                    && !LegacyTrashMediaAccess.IsReserved(item.ContentProfileLease?.ProfileDirectory, recordedPath!)
                    && await HasSamePublishContentAsync(recordedPath!).ConfigureAwait(false))
                {
                    publishedPath = recordedPath!;
                    reused = true;
                }
                else if (File.Exists(destination) || Directory.Exists(destination))
                {
                    if (!Directory.Exists(destination)
                        && await HasSamePublishContentAsync(destination).ConfigureAwait(false))
                    {
                        reused = true;
                    }
                    else
                    {
                        int conflictNumber = 0;
                        while (true)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            publishedPath = GetConflictPath(destination, digest.Sha256, conflictNumber);
                            if (LegacyTrashMediaAccess.IsReserved(item.ContentProfileLease?.ProfileDirectory, publishedPath))
                            {
                                conflictNumber = checked(conflictNumber + 1);
                                continue;
                            }
                            if (!File.Exists(publishedPath) && !Directory.Exists(publishedPath))
                            {
                                break;
                            }

                            if (!Directory.Exists(publishedPath)
                                && await HasSamePublishContentAsync(publishedPath).ConfigureAwait(false))
                            {
                                reused = true;
                                break;
                            }

                            conflictNumber = checked(conflictNumber + 1);
                        }
                    }
                }

                // Recheck collision before publication and retain the permission gate through manifest save.
                string? boundAssetId = FindBoundAssetId(manifestRead.Manifest, item);
                string assetId = boundAssetId ?? GetAssetId(Path.GetFileName(item.DestinationPath), new MediaManifestEntry {
                    MediaIdentifier = item.MediaIdentifier, Variant = item.Variant, FileName = Path.GetFileName(publishedPath), Sha256 = digest.Sha256 });
                ValidateOriginalPublicationPath(manifestRead.Manifest, publishedPath);
                ValidateBindingCollisions(manifestRead.Manifest, item, assetId, digest);
                cancellationToken.ThrowIfCancellationRequested();
                await using MediaAcceptanceLease? acceptanceLease = policy == null ? null
                    : await item.MediaIntegrityPolicy!.AcquireAcceptanceLeaseAsync(policy.Revision, cancellationToken).ConfigureAwait(false);
                if (acceptanceLease != null && (acceptanceLease.Snapshot != policy || !acceptanceLease.Snapshot.AllowProviderSizeMd5Mismatch))
                    throw new InvalidDataException("Source permission changed before publication.");
                cancellationToken.ThrowIfCancellationRequested();
                using IDisposable? publication = item.AcquirePublicationFence == null ? null
                    : await item.AcquirePublicationFence(cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                RequireTargetVolume(directory, item);
                item.AuthorizePublication?.Invoke();
                authorizeCommit?.Invoke();
                localSource?.EnsureStagingDirectory();
                using LocalOriginalPublication? localPublication = localSource == null ? null
                    : await LocalOriginalPublication.OpenAsync(reused ? publishedPath : temporaryPath, localSource.StagedTargetIdentity,
                        localFlushedIdentity, digest, reused, cancellationToken).ConfigureAwait(false);
                // Park authorizes and journals its move under the same profile lease. Keep the final name
                // check and no-replace publish together, including files with a conflict suffix.
                LocalOriginalReceipt? localOriginal = null;
                if (item.ContentProfileLease is { } lease) lease.RunExclusive(Publish);
                else Publish();

                bool Publish()
                {
                    LegacyTrashMediaAccess.RequireAvailable(item.ContentProfileLease?.ProfileDirectory, publishedPath);
                    if (localSource != null) RequireCurrentLocalSource(localSource);
                    localPublication?.EnsureCurrent();
                    if (!reused)
                    {
                        RequireTargetVolume(directory, item);
                        if (localPublication == null) _moveFile(temporaryPath, publishedPath, false);
                        else localPublication.RenameTo(publishedPath);
                        ownsTemporary = false;
                        if (localPublication == null && localOriginalWritten is { } written && item.ContentProfileLease is { } owner)
                            localOriginal = CaptureLocalOriginal(owner, directory, publishedPath, digest, written);
                    }
                    return true;
                }

                void RequireCurrentLocalSource(LocalOriginalSource source)
                {
                    if (!AllowsLocalOriginal(item)) throw new LocalOriginalUnavailableException();
                    source.EnsureCurrent(publishing: true);
                }

                Action? verifyLocalManifest = null;
                if (localPublication != null)
                {
                    await localPublication.VerifyPublicationAsync(digest, reused, CancellationToken.None).ConfigureAwait(false);
                    ProfileLease localOwner = item.ContentProfileLease!;
                    verifyLocalManifest = () =>
                    {
                        RequireCurrentLocalSource(localSource!);
                        LegacyTrashMediaAccess.RequireAvailable(localOwner.ProfileDirectory, publishedPath);
                        RegularProfileFileIdentity verified = localPublication.EnsureCurrent();
                        if (!reused) localOriginal = CaptureLocalOriginal(localOwner, directory, publishedPath, digest, verified);
                    };
                }

                AttachmentRevisionReference[] fresh = System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Where(item.AttachmentReferences,
                    reference => !manifestRead.Manifest.AttachmentBindings.ContainsKey(reference.RevisionKey)));
                if (boundAssetId == null) AddManifestEntry(manifestRead.Manifest, item, publishedPath, digest, acceptanceLease?.Snapshot);
                else AddBindings(manifestRead.Manifest, item, boundAssetId, digest, acceptanceLease?.Snapshot);
                IReadOnlyList<MeowChan.Tags.MediaTagKeyHandover> handovers = fresh.Length == 0 || manifestRead.Manifest.AttachmentBindings.Count < 2
                    ? Array.Empty<MeowChan.Tags.MediaTagKeyHandover>()
                    : MeowChan.Tags.MediaTagKeyCarryOver.Handovers(manifestRead.Manifest.AttachmentBindings, fresh);
                await SaveManifestAsync(directory, manifestRead, CancellationToken.None, item: item,
                    verifyLocalPublication: verifyLocalManifest).ConfigureAwait(false);
                return ToResult(item, publishedPath, digest, reused) with
                { AssetId = assetId, TagHandovers = handovers, LocalOriginal = localOriginal };
            }
            finally
            {
                directoryLock.Release();
            }
        }
        catch (LocalOriginalUnavailableException error) when (error.PreserveTemporary)
        {
            ownsTemporary = false;
            throw;
        }
        catch (Exception error) when (interruptedFile != null && error is HttpIOException or HttpRequestException or TimeoutException)
        {
            // Some filesystems settle timestamps when the last write handle closes.
            if (validator != null && retain != null && interruptedFile is { } written
                && written.Size > 0 && written.Size < validator.Length
                && MatchesTargetVolume(directory, item) && RegularProfileFile.TryGetIdentity(temporaryPath) is { } named
                && written.Size == named.Size && NamesSameLocalFile(written, named))
            {
                retain(new MediaDownloadPartial(temporaryPath, item, MediaIntegrityValidation.Acquisition(item), validator, named));
                ownsTemporary = false;
            }
            throw;
        }
        finally
        {
            // A refused local attempt may have found that this spelling now reaches another
            // directory. It only owns the staging name if it still identifies its own file.
            if (ownsTemporary && MatchesTargetVolume(directory, item)
                && (localSource == null || localTemporaryIdentity is { } written
                    && RegularProfileFile.TryGetIdentity(temporaryPath) is { } current && NamesSameLocalFile(written, current)
                    && (localFlushedIdentity == null || current == localFlushedIdentity)))
                DeleteOwnTemporaryFile(temporaryPath);
        }
    }

    private static FileStream OpenDownloadTemporary(string path, bool captureIdentity, ref bool ownsTemporary)
    {
        if (captureIdentity && OperatingSystem.IsWindows()
            && RegularProfileFile.TryCreateWindowsWriteWithIdentity(path) is { } handle)
        {
            ownsTemporary = true;
            try { return new FileStream(handle, FileAccess.Write, 81920, isAsync: true); }
            catch { handle.Dispose(); throw; }
        }
        return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    private FileStream OpenDownloadPrefix(DownloadItem item, MediaDownloadPartial prefix)
    {
        if (!CanResumeDownload(item, prefix)) throw new ResumeMediaFromStartException();
        FileStream stream;
        try { stream = new FileStream(prefix.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        { throw new ResumeMediaFromStartException(); }
        if (RegularProfileFile.TryGetIdentity(stream) == prefix.Identity) return stream;
        stream.Dispose();
        throw new ResumeMediaFromStartException();
    }

    private bool MatchesTargetVolume(string directory, DownloadItem? item)
        => item?.ExpectedTargetVolume is not string expected || _readTargetVolume(directory) == expected;

    private void RequireTargetVolume(string directory, DownloadItem? item, LocalImportTargetVolume? localImportTarget = null)
    {
        if (!MatchesTargetVolume(directory, item))
            throw new DriveNotFoundException("The original download volume is unavailable.");
        localImportTarget?.Require(directory);
    }

    private static string GetDestination(DownloadItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        string destination = Path.GetFullPath(item.DestinationPath);
        string name = Path.GetFileName(destination);
        if (!IsSafeFileName(name) || IsMetadataName(name))
        {
            throw new ArgumentException("The media destination must be a portable file name outside the store's metadata namespace.", nameof(item));
        }

        return destination;
    }

    private static bool HasRestoreInputs(DownloadItem item, string destination, byte[]? expectedMd5)
    {
        string directory = Path.GetDirectoryName(destination)!;
        string manifestPath = Path.Combine(directory, ManifestFileName);
        string legacyManifestPath = Path.Combine(directory, LegacyManifestFileName);
        if (File.Exists(manifestPath) || Directory.Exists(manifestPath)
            || File.Exists(legacyManifestPath) || Directory.Exists(legacyManifestPath))
        {
            return true;
        }

        if (!item.ExpectedSize.HasValue || expectedMd5 == null)
        {
            return false;
        }

        if (File.Exists(destination) || Directory.Exists(destination) || File.Exists(item.LegacyPath))
        {
            return true;
        }

        try
        {
            foreach ((string _, string _) in EnumerateConflictCandidates(destination))
            {
                return true;
            }
        }
        catch (DirectoryNotFoundException)
        {
        }

        // A concurrent publication missed by this cheap probe only causes a redundant source
        // read: CommitAsync always rereads state under the lease before publishing anything.
        return false;
    }

    private static byte[]? ValidateExpectedMetadata(DownloadItem item)
    {
        if (item.ExpectedSize < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(item), "An expected media size cannot be negative.");
        }

        if (string.IsNullOrWhiteSpace(item.ExpectedMd5))
        {
            return null;
        }

        try
        {
            byte[] bytes = Convert.FromBase64String(item.ExpectedMd5);
            if (bytes.Length == 16)
            {
                return bytes;
            }
        }
        catch (FormatException)
        {
        }

        throw new ArgumentException("ExpectedMd5 must be a base64-encoded 16-byte MD5 checksum.", nameof(item));
    }

    private static bool MatchesExpected(DownloadItem item, byte[]? expectedMd5, FileDigest digest)
    {
        return (!item.ExpectedSize.HasValue || item.ExpectedSize.Value == digest.Length)
            && (expectedMd5 == null || CryptographicOperations.FixedTimeEquals(expectedMd5, digest.Md5))
            && (item.ExpectedSha256 == null || string.Equals(item.ExpectedSha256, digest.Sha256, StringComparison.OrdinalIgnoreCase))
            && (item.ExpectedSha1 == null || SameBase64Digest(item.ExpectedSha1, Convert.ToBase64String(digest.Sha1)));
    }

    /// <summary>
    /// The disk counters a download item's media work belongs to, resolved once per operation. The source is the
    /// item's board name, which is also the key of its network counters.
    /// </summary>
    private static SourceCounters CountersFor(DownloadItem item)
        => TransferMeter.For(item.ImageBoard.Name);

    /// <summary>
    /// With a <paramref name="destination"/> every written chunk counts as a disk write; without one the source is a
    /// file being read back and every chunk counts as a disk read. Work without a download item counts under
    /// <see cref="TransferMeter.LocalKey"/>.
    /// </summary>
    private static async Task<FileDigest> CopyAndHashAsync(Stream source, Stream? destination,
        CancellationToken cancellationToken, Func<int, CancellationToken, Task>? throttleAsync = null, long? maximumBytes = null,
        SourceCounters? counters = null, long prefixLength = 0, long? downloadLength = null)
    {
        counters ??= TransferMeter.For(TransferMeter.LocalKey);
        using IncrementalHash sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using IncrementalHash md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        using IncrementalHash sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        byte[] buffer = new byte[81920];
        long length = 0;
        while (length < prefixLength)
        {
            int count = (int)Math.Min(buffer.Length, prefixLength - length);
            await destination!.ReadExactlyAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
            Interlocked.Add(ref counters.DiskRead, count);
            Append(count);
        }
        int bytesRead;
        while ((bytesRead = await source.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) != 0)
        {
            if (throttleAsync != null)
            {
                await throttleAsync(bytesRead, cancellationToken).ConfigureAwait(false);
            }

            long nextLength = checked(length + bytesRead);
            if (downloadLength is long advertisedLength && nextLength > advertisedLength)
            {
                if (prefixLength > 0) throw new ResumeMediaFromStartException();
                throw new InvalidDataException("The media body exceeds its transport length.");
            }
            if (maximumBytes is long maximum && nextLength > maximum)
                throw new InvalidDataException("Actual media bytes exceed the effective rule limit.");
            if (destination != null)
            {
                await destination.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
                Interlocked.Add(ref counters.DiskWritten, bytesRead);
            }
            else
            {
                Interlocked.Add(ref counters.DiskRead, bytesRead);
            }

            Append(bytesRead);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (downloadLength is long total && length < total)
            throw new HttpIOException(HttpRequestError.ResponseEnded, "The media response ended before its advertised length.");
        return new FileDigest(length, Convert.ToHexString(sha256.GetHashAndReset()).ToLowerInvariant(), md5.GetHashAndReset(), sha1.GetHashAndReset());

        void Append(int count)
        {
            sha256.AppendData(buffer, 0, count);
            md5.AppendData(buffer, 0, count);
            sha1.AppendData(buffer, 0, count);
            length = checked(length + count);
        }
    }

    private static FileStream OpenRead(string path)
    {
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    private async Task<FileDigest?> TryHashFileAsync(string path, CancellationToken cancellationToken,
        long? expectedLength = null, SourceCounters? counters = null)
    {
        if (Directory.Exists(path))
        {
            return null;
        }

        try
        {
            await using FileStream stream = OpenRead(path);
            if (expectedLength.HasValue && stream.Length != expectedLength.Value)
            {
                return null;
            }

            _onFileHashStarting?.Invoke(path);
            return await CopyAndHashAsync(stream, null, cancellationToken, counters: counters).ConfigureAwait(false);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    private async Task<bool> HasSameContentAsync(string path, FileDigest expected, CancellationToken cancellationToken,
        SourceCounters? counters = null)
    {
        FileDigest? actual = await TryHashFileAsync(path, cancellationToken, expected.Length, counters).ConfigureAwait(false);
        return actual != null && actual.Length == expected.Length && actual.Sha256 == expected.Sha256;
    }

    private async Task<FileDigest?> VerifyManifestFileAsync(DownloadItem item, string cacheKey, string actualPath,
        MediaManifestEntry entry, byte[]? expectedMd5, CancellationToken cancellationToken)
    {
        FileStamp? before = ReadFileStamp(actualPath);
        if (before == null || before.Length != entry.Length
            || (item.ExpectedSize.HasValue && before.Length != item.ExpectedSize.Value))
        {
            ForgetVerifiedFile(cacheKey);
            return null;
        }

        VerificationFingerprint fingerprint = new VerificationFingerprint(actualPath, before,
            item.ExpectedSize, expectedMd5 == null ? null : Convert.ToBase64String(expectedMd5), item.ExpectedSha256, item.ExpectedSha1,
            new ManifestEntryFingerprint(entry.MediaIdentifier, entry.Variant, entry.SourceUrl, entry.FileName, entry.Length,
                entry.Sha256, entry.Md5, entry.ExpectedMd5, entry.OriginalFileName, entry.Sha1));
        FileDigest? cached = FindVerifiedFile(cacheKey, fingerprint);
        if (cached != null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return cached;
        }

        FileDigest? digest = await TryHashFileAsync(actualPath, cancellationToken, entry.Length, CountersFor(item)).ConfigureAwait(false);
        if (digest == null || !string.Equals(digest.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase)
            || !MatchesExpected(item, expectedMd5, digest))
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        FileStamp? after = ReadFileStamp(actualPath);
        if (before != after)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        RememberVerifiedFile(cacheKey, fingerprint, digest);
        return digest;
    }

    private static FileStamp? ReadFileStamp(string path)
    {
        try
        {
            FileInfo file = new FileInfo(path);
            file.Refresh();
            if (!file.Exists || (file.Attributes & FileAttributes.Directory) != 0)
            {
                return null;
            }

            return new FileStamp(file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    private FileDigest? FindVerifiedFile(string key, VerificationFingerprint fingerprint)
    {
        lock (_verificationCacheSync)
        {
            if (_verifiedFiles.TryGetValue(key, out VerifiedFile? verified))
            {
                TimeSpan age = _timeProvider.GetElapsedTime(verified.VerifiedAtTimestamp);
                if (verified.Fingerprint == fingerprint && age >= TimeSpan.Zero && age < VerificationCacheLifetime)
                {
                    return verified.Digest;
                }
            }

            _verifiedFiles.Remove(key);
            return null;
        }
    }

    private void RememberVerifiedFile(string key, VerificationFingerprint fingerprint, FileDigest digest)
    {
        lock (_verificationCacheSync)
        {
            if (!_verifiedFiles.ContainsKey(key) && _verifiedFiles.Count >= _verificationCacheCapacity)
            {
                string? evicted = null;
                foreach (string existing in _verifiedFiles.Keys)
                {
                    evicted = existing;
                    break;
                }

                if (evicted != null)
                {
                    _verifiedFiles.Remove(evicted);
                }
            }

            _verifiedFiles[key] = new VerifiedFile(fingerprint, digest, _timeProvider.GetTimestamp());
        }
    }

    private void ForgetVerifiedFile(string key)
    {
        lock (_verificationCacheSync)
        {
            _verifiedFiles.Remove(key);
        }
    }

    private static bool EntryMatchesItem(MediaManifestEntry? entry, DownloadItem item)
    {
        return entry != null && entry.MediaIdentifier == item.MediaIdentifier && entry.Variant == item.Variant && entry.Length >= 0
            && entry.Sha256 != null && entry.Sha256.Length == 64;
    }

    private static bool TryGetEntryPath(string directory, string? fileName, out string? path)
    {
        path = null;
        if (!IsSafeFileName(fileName) || IsMetadataName(fileName!))
        {
            return false;
        }

        path = Path.Combine(directory, fileName!);
        return true;
    }

    private static bool IsMetadataName(string fileName)
        => fileName.StartsWith(".ochan-", StringComparison.OrdinalIgnoreCase)
            || fileName.StartsWith(".meowchan-", StringComparison.OrdinalIgnoreCase);

    private static bool IsSafeFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName is "." or ".."
            || fileName.EndsWith('.') || fileName.EndsWith(' ') || fileName.Length > 255)
        {
            return false;
        }

        foreach (char character in fileName)
        {
            if (char.IsControl(character) || character is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
            {
                return false;
            }
        }

        string stem = fileName.Split('.')[0].ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL")
            && !(stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal)
                || stem.StartsWith("LPT", StringComparison.Ordinal)) && stem[3] >= '1' && stem[3] <= '9');
    }

    private static string GetConflictPath(string destination, string sha256, int conflictNumber)
    {
        string disambiguator = conflictNumber == 0 ? string.Empty : "." + conflictNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Path.Combine(Path.GetDirectoryName(destination)!,
            Path.GetFileNameWithoutExtension(destination) + "." + sha256 + disambiguator + Path.GetExtension(destination));
    }

    private static IEnumerable<(string Path, string Sha256)> EnumerateConflictCandidates(string destination)
    {
        string directory = Path.GetDirectoryName(destination)!;
        if (!Directory.Exists(directory))
        {
            yield break;
        }

        string prefix = Path.GetFileNameWithoutExtension(destination) + ".";
        string extension = Path.GetExtension(destination);
        int inspected = 0;
        foreach (string path in Directory.EnumerateFiles(directory, prefix + "*" + extension, SearchOption.TopDirectoryOnly))
        {
            if (++inspected > MaximumRecoveryCandidates)
            {
                yield break;
            }

            if (ConflictDigest(Path.GetFileName(path), prefix, extension) is { } sha256)
                yield return (path, sha256);
        }
    }

    private static string? ConflictDigest(string name, string prefix, string extension, bool matchJournalName = false)
    {
        var comparison = matchJournalName && (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!name.StartsWith(prefix, comparison) || !name.EndsWith(extension, comparison)
            || name.Length < prefix.Length + 64 + extension.Length) return null;
        string suffix = name.Substring(prefix.Length, name.Length - prefix.Length - extension.Length);
        string sha256 = suffix[..64];
        string digits = comparison == StringComparison.OrdinalIgnoreCase ? "0123456789abcdefABCDEF" : "0123456789abcdef";
        if (sha256.AsSpan().IndexOfAnyExcept(digits) >= 0) return null;
        if (suffix.Length > 64 && (suffix.Length < 66 || suffix[64] != '.' || suffix[65] == '0'
            || !int.TryParse(suffix.AsSpan(65), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out int conflictNumber) || conflictNumber <= 0)) return null;
        return sha256;
    }

    private static bool PathsEqual(string first, string second)
    {
        return string.Equals(first, second, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static MediaCommitResult ToResult(DownloadItem item, string path, FileDigest digest, bool reused)
    {
        MediaManifestEntry identity = new MediaManifestEntry
        {
            MediaIdentifier = item.MediaIdentifier, Variant = item.Variant, FileName = Path.GetFileName(path), Sha256 = digest.Sha256
        };
        return new MediaCommitResult(path, digest.Length, digest.Sha256, reused)
        {
            AssetId = GetAssetId(Path.GetFileName(item.DestinationPath), identity),
            AcquisitionRevisionKey = item.AcquisitionRevisionKey,
            AttachmentRevisionKeys = Array.AsReadOnly(System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(item.AttachmentReferences, reference => reference.RevisionKey)))
        };
    }

    private Task<FileStream> AcquireDirectoryLeaseAsync(string directory, CancellationToken cancellationToken)
        => AcquireDirectoryLeaseAsync(directory, DirectoryLeaseFileName, cancellationToken);

    private Task<FileStream> AcquireDirectoryLeaseAsync(string directory, DownloadItem item, CancellationToken cancellationToken)
        => AcquireDirectoryLeaseAsync(directory, DirectoryLeaseFileName, cancellationToken, item);

    private async Task<FileStream> AcquireDirectoryLeaseAsync(string directory, string fileName, CancellationToken cancellationToken,
        DownloadItem? item = null, LocalImportTargetVolume? localImportTarget = null)
    {
        string lockPath = Path.Combine(directory, fileName);
        Stopwatch elapsed = Stopwatch.StartNew();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequireTargetVolume(directory, item, localImportTarget);
            try
            {
                // Keep the empty lock file after disposing this handle. Deleting it can let a
                // second process lock a different inode while the first lease is still active.
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException exception) when (IsSharingViolation(exception))
            {
                TimeSpan remaining = _directoryLeaseTimeout - elapsed.Elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    throw new IOException($"Timed out waiting for the media directory lease at '{directory}'.", exception);
                }

                TimeSpan retryDelay = remaining < TimeSpan.FromMilliseconds(50) ? remaining : TimeSpan.FromMilliseconds(50);
                await Task.Delay(retryDelay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static bool IsSharingViolation(IOException exception)
    {
        // FileStream reports Windows ERROR_SHARING_VIOLATION as HRESULT 0x80070020.
        // Unix FileShare conflicts use flock's EWOULDBLOCK errno (Linux 11, macOS 35).
        // Other IO errors must propagate immediately rather than masquerading as contention.
        return exception.HResult == unchecked((int)0x80070020)
            || (OperatingSystem.IsLinux() && exception.HResult == 11)
            || (OperatingSystem.IsMacOS() && exception.HResult == 35);
    }

    private static void AddManifestEntry(MediaManifest manifest, DownloadItem item, string actualPath, FileDigest digest,
        SourceMediaIntegrityPolicySnapshot? policy = null)
    {
        ValidateOriginalPublicationPath(manifest, actualPath);
        string requestedName = Path.GetFileName(item.DestinationPath);
        MediaManifestEntry entry = new MediaManifestEntry
        {
            MediaIdentifier = item.MediaIdentifier,
            Variant = item.Variant,
            SourceUrl = item.DownloadUri.AbsoluteUri,
            FileName = Path.GetFileName(actualPath),
            Length = digest.Length,
            Sha256 = digest.Sha256,
            Md5 = Convert.ToBase64String(digest.Md5),
            Sha1 = Convert.ToBase64String(digest.Sha1),
            ExpectedMd5 = item.ExpectedMd5,
            OriginalFileName = item.OriginalFileName
        };
        AddBindings(manifest, item, GetAssetId(requestedName, entry), digest, policy);
        manifest.Entries[requestedName] = entry;
        AddAsset(manifest, requestedName, entry);
    }

    private static void AddAsset(MediaManifest manifest, string requestedName, MediaManifestEntry entry)
    {
        string id = GetAssetId(requestedName, entry);
        manifest.Assets[id] = new MediaManifestAsset { RequestedFileName = requestedName, Entry = entry };
    }

    private static string GetAssetId(string requestedName, MediaManifestEntry entry)
    {
        // The identifier binds one published path and its bytes, not a mutable current-media pointer.
        string identity = JsonSerializer.Serialize(entry.Variant == "original"
            ? new[] { requestedName, entry.MediaIdentifier, entry.FileName, entry.Sha256?.ToLowerInvariant() }
            : new[] { requestedName, entry.MediaIdentifier, entry.FileName, entry.Sha256?.ToLowerInvariant(), entry.Variant });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))).ToLowerInvariant();
    }

    // Called only while the new directory lease is held. The legacy lease spans the entire
    // adoption, including a failed publish, so an old owner cannot change the source mid-copy.
    private async Task<ManifestRead> ReadWriterManifestAsync(string directory, CancellationToken cancellationToken,
        LocalImportTargetVolume? localImportTarget = null, DownloadItem? item = null, SafeFileHandle? localTargetRoot = null)
    {
        RequireTargetVolume(directory, item, localImportTarget);
        ManifestRead current = localTargetRoot == null
            ? await ReadManifestAsync(directory, ManifestFileName, cancellationToken).ConfigureAwait(false)
            : await ReadLocalWriterManifestAsync(directory, localTargetRoot, cancellationToken).ConfigureAwait(false);
        if (current.Corrupt && (current.SourceVersion >= 3 || current.HasRepresentationFields || current.HasStructuredCorruption))
            throw new InvalidDataException("The media manifest has invalid attachment evidence and cannot be replaced.");
        if (!current.Missing) return current;
        string legacyPath = Path.Combine(directory, LegacyManifestFileName);
        FileAttributes legacyAttributes;
        try
        {
            legacyAttributes = File.GetAttributes(legacyPath);
        }
        catch (FileNotFoundException)
        {
            return current;
        }
        catch (DirectoryNotFoundException)
        {
            return current;
        }
        if (localTargetRoot != null) throw new LocalOriginalUnavailableException(targetChanged: true);
        if ((legacyAttributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidDataException("The legacy media manifest path is not a regular file.");

        using FileStream legacyLease = await AcquireDirectoryLeaseAsync(directory,
            LegacyDirectoryLeaseFileName, cancellationToken, item, localImportTarget).ConfigureAwait(false);
        // Recheck after acquiring the old lease; only a valid old manifest may be adopted.
        ManifestRead legacy = await ReadManifestAsync(directory, LegacyManifestFileName, cancellationToken).ConfigureAwait(false);
        if (legacy.Missing) return current;
        if (legacy.Corrupt)
            throw new InvalidDataException("The legacy media manifest is invalid and cannot be migrated.");
        foreach (KeyValuePair<string, MediaManifestEntry> entry in legacy.Manifest.Entries)
        {
            if (!IsValidAssetEntry(directory, entry.Key, entry.Value))
                throw new InvalidDataException("The legacy media manifest contains an invalid media entry.");
        }
        foreach (KeyValuePair<string, MediaManifestAsset> asset in legacy.Manifest.Assets)
        {
            if (asset.Value == null || !IsValidAssetEntry(directory, asset.Value.RequestedFileName, asset.Value.Entry)
                || asset.Key != GetAssetId(asset.Value.RequestedFileName, asset.Value.Entry))
                throw new InvalidDataException("The legacy media manifest contains an invalid asset inventory.");
        }
        await SaveManifestAsync(directory, legacy, CancellationToken.None, localImportTarget, item).ConfigureAwait(false);
        return legacy;
    }

    private static async Task<ManifestRead> ReadManifestAsync(string directory, string fileName,
        CancellationToken cancellationToken, SafeFileHandle? root = null, bool allowRecall = true)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string path = Path.Combine(directory, fileName);
        int? wireVersion = null;
        bool representationFields = false;
        bool wireParsed = false;
        byte[] bytes = Array.Empty<byte>();
        try
        {
            bytes = await ReadManifestBytesAsync(path, cancellationToken, root, allowRecall).ConfigureAwait(false);
            string generation = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            // Preserve the declared schema even if a typed field later fails deserialization.
            using JsonDocument wireDocument = JsonDocument.Parse(bytes);
            wireParsed = true;
            if (wireDocument.RootElement.ValueKind == JsonValueKind.Object
                && wireDocument.RootElement.TryGetProperty("Version", out JsonElement versionElement)
                && versionElement.ValueKind == JsonValueKind.Number && versionElement.TryGetInt32(out int declaredVersion))
                wireVersion = declaredVersion;
            representationFields = wireDocument.RootElement.ValueKind == JsonValueKind.Object
                && (wireDocument.RootElement.TryGetProperty("OriginalEvidence", out _)
                    || wireDocument.RootElement.TryGetProperty("DerivedRepresentations", out _));
            if (wireVersion > 0 && wireVersion != 1 && wireVersion != 2 && wireVersion != 3 && wireVersion != 4 && wireVersion != ManifestVersion && wireVersion != RepresentationManifestVersion)
                throw new InvalidDataException("This media manifest was written with an unsupported schema version.");
            // Check raw properties before DTO deserialization can hide an earlier passive
            // discriminator/inventory behind a later duplicate, including v1/2 projections.
            try
            {
                ValidateUniqueJson(wireDocument.RootElement);
                MediaRepresentationWire.Validate(wireDocument.RootElement, wireVersion ?? 0, cancellationToken);
            }
            catch (InvalidDataException) { return NewManifestRead(corrupt: true) with { SourceVersion = wireVersion, HasRepresentationFields = representationFields }; }
            MediaManifest? manifest = JsonSerializer.Deserialize<MediaManifest>(bytes, JsonOptions);
            if (manifest != null && manifest.Version > 0 && manifest.Version != 1 && manifest.Version != 2 && manifest.Version != 3 && manifest.Version != 4 && manifest.Version != ManifestVersion && manifest.Version != RepresentationManifestVersion)
            {
                throw new InvalidDataException("This media manifest was written with an unsupported schema version.");
            }

            if (manifest == null || manifest.Version < 1 || manifest.Entries == null || manifest.Assets == null)
            {
                return NewManifestRead(corrupt: true) with { SourceVersion = wireVersion, HasRepresentationFields = representationFields };
            }

            int sourceVersion = manifest.Version;
            // Never let the v1/2 legacy projection erase passive evidence under an old schema.
            if (sourceVersion < 5 && manifest.AttachmentBindings != null
                && System.Linq.Enumerable.Any(manifest.AttachmentBindings.Values,
                    binding => binding != null && (binding.Acceptance?.Kind == MediaAcceptanceKind.PassiveImport || binding.PassiveImport != null)))
                return NewManifestRead(corrupt: true) with { SourceVersion = sourceVersion, HasRepresentationFields = representationFields };
            try
            {
                if (sourceVersion >= 3)
                {
                    if (!wireDocument.RootElement.TryGetProperty("AttachmentBindings", out JsonElement bindings) || bindings.ValueKind != JsonValueKind.Object)
                        throw new InvalidDataException("A manifest with attachment evidence must contain its binding inventory.");
                }
                if (sourceVersion < 3) manifest.AttachmentBindings = new(StringComparer.Ordinal);
                // V6 is never repaired by an active writer. Check the entire original
                // inventory before legacy projection could replace a malformed entry.
                if (sourceVersion == RepresentationManifestVersion)
                {
                    foreach (var pair in manifest.Entries)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!IsValidAssetEntry(directory, pair.Key, pair.Value)) throw InvalidRepresentations();
                    }
                    foreach (var pair in manifest.Assets)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        MediaManifestAsset? asset = pair.Value;
                        if (asset == null || !IsValidAssetEntry(directory, asset.RequestedFileName, asset.Entry)
                            || pair.Key != GetAssetId(asset.RequestedFileName, asset.Entry)) throw InvalidRepresentations();
                    }
                }
                // Version 1 names only its current assets. Never infer ownership of other files.
                if (sourceVersion == 1) manifest.Assets.Clear();
                foreach (KeyValuePair<string, MediaManifestEntry> pair in manifest.Entries)
                {
                    if (pair.Value != null) AddAsset(manifest, pair.Key, pair.Value);
                }
                ValidateManifestBindings(manifest);
                if (manifest.Supersedes != null && sourceVersion != RepresentationManifestVersion)
                    throw new InvalidDataException("Only representation manifests may supersede.");
                ValidateManifestSupersession(manifest);
                ValidateManifestRepresentations(manifest, cancellationToken);
            }
            catch (Exception failure) when (sourceVersion >= 3 && (failure is InvalidDataException or ArgumentException))
            {
                return NewManifestRead(corrupt: true) with { SourceVersion = sourceVersion, HasRepresentationFields = representationFields };
            }
            manifest.Version = sourceVersion == RepresentationManifestVersion ? RepresentationManifestVersion : ManifestVersion;
            return new ManifestRead(manifest, false, false, generation, sourceVersion);
        }
        catch (JsonException)
        {
            // A full DOM parse can fail even after complete inventory/version fields
            // (e.g. trailing garbage). Never classify a partially structured document
            // as inventory-free legacy corruption and overwrite it. This probe only
            // controls repair, not validity: readers still expose no partial records.
            return NewManifestRead(corrupt: true) with
            {
                SourceVersion = wireVersion,
                HasRepresentationFields = representationFields,
                HasStructuredCorruption = !wireParsed && bytes.Length != 0
                    && MediaRepresentationWire.HasReadableProperty(bytes, cancellationToken)
            };
        }
        catch (FileNotFoundException)
        {
            return NewManifestRead(corrupt: false, missing: true);
        }
        catch (DirectoryNotFoundException)
        {
            return NewManifestRead(corrupt: false, missing: true);
        }
    }

    private static ManifestRead NewManifestRead(bool corrupt, bool missing = false)
    {
        return new ManifestRead(new MediaManifest { Version = ManifestVersion }, corrupt, missing, null, null);
    }

    private static async Task<byte[]> ReadManifestBytesAsync(string path, CancellationToken cancellationToken, SafeFileHandle? root = null,
        bool allowRecall = true)
    {
        // Readers need no writer lease and may retain the old complete file across atomic replacement.
        await using FileStream stream = root == null
            ? new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan)
            : RegularProfileFile.OpenReadRelative(root, Path.GetFileName(path), allowRecall);
        if (stream.Length > MaximumManifestBytes)
            throw new InvalidDataException("The media manifest exceeds the supported size limit.");
        using MemoryStream contents = new MemoryStream();
        byte[] buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) != 0)
        {
            if (contents.Length + read > MaximumManifestBytes)
                throw new InvalidDataException("The media manifest exceeds the supported size limit.");
            contents.Write(buffer, 0, read);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return contents.ToArray();
    }

    private async Task SaveManifestAsync(string directory, ManifestRead manifestRead, CancellationToken cancellationToken,
        LocalImportTargetVolume? localImportTarget = null, DownloadItem? item = null, Action? verifyLocalPublication = null)
    {
        // Old active-only writers retain their original v4 contract. A passive binding must
        // never be published under a schema whose readers could misinterpret its provenance.
        ValidateManifestRepresentations(manifestRead.Manifest, cancellationToken);
        manifestRead.Manifest.Version = manifestRead.Manifest.OriginalEvidence != null ? RepresentationManifestVersion
            : System.Linq.Enumerable.Any(manifestRead.Manifest.AttachmentBindings.Values,
                binding => binding.Acceptance.Kind == MediaAcceptanceKind.PassiveImport) ? ManifestVersion : 4;
        RequireTargetVolume(directory, item, localImportTarget);
        Directory.CreateDirectory(directory);
        string destination = Path.Combine(directory, ManifestFileName);
        string temporaryPath = Path.Combine(directory, ".meowchan-manifest-" + Guid.NewGuid().ToString("N") + ".part");
        bool ownsTemporary = false;
        try
        {
            RequireTargetVolume(directory, item, localImportTarget);
            await using (FileStream stream = new(temporaryPath, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.Asynchronous))
            {
                ownsTemporary = true;
                await JsonSerializer.SerializeAsync(stream, manifestRead.Manifest, JsonOptions, cancellationToken).ConfigureAwait(false);
                if (stream.Length > MaximumManifestBytes)
                    throw new InvalidDataException("The media manifest exceeds the supported size limit.");
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            if (manifestRead.Corrupt)
            {
                // Preserve the unreadable input before replacing it with a reconstructable manifest.
                RequireTargetVolume(directory, item, localImportTarget);
                File.Copy(destination, destination + ".corrupt-" + Guid.NewGuid().ToString("N"), false);
            }

            RequireTargetVolume(directory, item, localImportTarget);
            if (verifyLocalPublication == null) _moveFile(temporaryPath, destination, true);
            else item!.ContentProfileLease!.RunExclusive(() =>
            {
                verifyLocalPublication();
                _moveFile(temporaryPath, destination, true);
                return true;
            });
            ownsTemporary = false;
        }
        finally
        {
            if (ownsTemporary && MatchesTargetVolume(directory, item) && localImportTarget?.Matches(directory) != false)
                DeleteOwnTemporaryFile(temporaryPath);
        }
    }

    internal static bool TryRecoverFilterTemporary(string destinationPath, string temporaryPath)
    {
        string? directory = Path.GetDirectoryName(Path.GetFullPath(destinationPath));
        if (directory == null || !PathsEqual(directory, Path.GetDirectoryName(Path.GetFullPath(temporaryPath))!)) return false;
        string name = Path.GetFileName(temporaryPath);
        const string prefix = ".meowchan-media-";
        if (!name.StartsWith(prefix, StringComparison.Ordinal) || !name.EndsWith(".part", StringComparison.Ordinal)
            || !Guid.TryParseExact(name.Substring(prefix.Length, name.Length - prefix.Length - 5), "N", out _)) return false;
        try
        {
            using FileStream lease = new(Path.Combine(directory, DirectoryLeaseFileName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            FileAttributes attributes;
            try { attributes = File.GetAttributes(temporaryPath); }
            catch (FileNotFoundException) { return true; }
            catch (DirectoryNotFoundException) { return true; }
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return false;
            File.Delete(temporaryPath);
            // File.Exists also reports false for directories and inspection failures. Only
            // a positively missing path permits releasing its journal and temporary budget.
            try { _ = File.GetAttributes(temporaryPath); return false; }
            catch (FileNotFoundException) { return true; }
            catch (DirectoryNotFoundException) { return true; }
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static void DeleteOwnTemporaryFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // An unremovable .part is never a completion marker. Do not mask the original failure.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed record FileDigest(long Length, string Sha256, byte[] Md5, byte[] Sha1);
    private sealed record FileStamp(long Length, DateTime LastWriteTimeUtc, DateTime CreationTimeUtc);
    private sealed record ManifestEntryFingerprint(string MediaIdentifier, string Variant, string SourceUrl, string FileName,
        long Length, string Sha256, string Md5, string? ExpectedMd5, string? OriginalFileName, string? Sha1);
    private sealed record VerificationFingerprint(string ActualPath, FileStamp Stamp, long? ExpectedSize,
        string? ExpectedMd5, string? ExpectedSha256, string? ExpectedSha1, ManifestEntryFingerprint ManifestEntry);
    private sealed record VerifiedFile(VerificationFingerprint Fingerprint, FileDigest Digest, long VerifiedAtTimestamp);
    private sealed record ManifestRead(MediaManifest Manifest, bool Corrupt, bool Missing, string? Generation, int? SourceVersion)
    {
        internal bool HasRepresentationFields { get; init; }
        internal bool HasStructuredCorruption { get; init; }
    }

    private sealed class MediaManifest
    {
        public MediaManifest() { }
        public int Version { get; set; }
        public Dictionary<string, MediaManifestEntry> Entries { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, MediaManifestAsset> Assets { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, MediaAttachmentBinding> AttachmentBindings { get; set; } = new(StringComparer.Ordinal);
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public MediaOriginalEvidence[]? OriginalEvidence { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public MediaDerivedRepresentation[]? DerivedRepresentations { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public MediaSupersession[]? Supersedes { get; set; }
    }

    private sealed class MediaManifestAsset
    {
        public string RequestedFileName { get; set; } = string.Empty;
        public MediaManifestEntry Entry { get; set; } = new MediaManifestEntry();
    }

    private sealed class MediaManifestEntry
    {
        public MediaManifestEntry() { }
        public string MediaIdentifier { get; set; } = string.Empty;
        public string Variant { get; set; } = "original";
        public string SourceUrl { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public long Length { get; set; }
        public string Sha256 { get; set; } = string.Empty;
        public string Md5 { get; set; } = string.Empty;
        public string? Sha1 { get; set; }
        public string? ExpectedMd5 { get; set; }
        public string? OriginalFileName { get; set; }
    }
}
