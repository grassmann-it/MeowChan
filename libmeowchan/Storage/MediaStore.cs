using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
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
    internal RegularProfileFileIdentity? PublishedFile { get; init; }
    internal void RequirePublishedFile()
    {
        if (PublishedFile is { } expected && RegularProfileFile.TryGetIdentity(Path) != expected)
            throw new InvalidDataException("The committed file changed before its receipt was recorded.");
    }
    internal VerifiedOriginalStamp? Verification { get; init; }
    internal RegularProfileFileIdentity? MeasuredFile { get; init; }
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
    internal const int MaximumManifestBytes = 32 * 1024 * 1024;
    private const int MaximumRecoveryCandidates = 256;
    private const int MaximumVerificationCacheEntries = 4096;
    private static readonly TimeSpan VerificationCacheLifetime = TimeSpan.FromMinutes(10);
    private readonly KeyedGate _directoryLocks = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly Action<string, string, bool> _moveFile;
    private readonly Func<string, string?> _readTargetVolume;
    private readonly TimeSpan _directoryLeaseTimeout;
    private readonly TimeProvider _timeProvider;
    private readonly Action<string>? _onFileHashStarting;
    private readonly Func<FileStream, RegularProfileFileIdentity?> _readWriterManifestHandleIdentity;
    private readonly int _verificationCacheCapacity;
    private readonly object _verificationCacheSync = new object();
    private readonly Dictionary<string, VerifiedFile> _verifiedFiles = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);


    public MediaStore(TimeProvider? timeProvider = null) : this(File.Move, timeProvider: timeProvider)
    {
    }

    // The internal observer counts real disk hashing; it never substitutes verification results.
    internal MediaStore(Action<string, string, bool> moveFile, TimeSpan? directoryLeaseTimeout = null,
        TimeProvider? timeProvider = null, Action<string>? onFileHashStarting = null,
        int verificationCacheCapacity = MaximumVerificationCacheEntries, Func<string, string?>? readTargetVolume = null,
        Func<FileStream, RegularProfileFileIdentity?>? readWriterManifestHandleIdentity = null)
    {
        _moveFile = moveFile ?? throw new ArgumentNullException(nameof(moveFile));
        _readTargetVolume = readTargetVolume ?? DownloadVolumeIdentity.Read;
        _readWriterManifestHandleIdentity = readWriterManifestHandleIdentity ?? RegularProfileFile.TryGetIdentity;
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

        while (true)
        {
            try
            {
                RestoreManifestPreflight? preflight = IntegrityReadMeter.ReadLimit == null ? null
                    : await ReadRestoreManifestPreflightAsync(directory, item, cancellationToken).ConfigureAwait(false);
                var (result, tryLegacy) = await TryRestoreInDirectoryAsync(preflight).ConfigureAwait(false);
                if (!tryLegacy) return result;
                break;
            }
            catch (RetryRestoreManifestException)
            {
                // A publisher changed the generation. Do not wait for budget while holding either lease.
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (DirectoryNotFoundException)
            {
                // No current thread directory exists. Legacy import, if verified, will create it.
                ForgetVerifiedFile(destination);
                break;
            }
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
                    BandwidthLimiter? limit = IntegrityReadMeter.ReadLimit;
                    MediaCommitResult imported = await CommitAsync(item, legacyStream, cancellationToken,
                        throttleAsync: limit == null ? null : limit.ThrottleAsync).ConfigureAwait(false);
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

        async Task<(MediaCommitResult? Result, bool TryLegacy)> TryRestoreInDirectoryAsync(RestoreManifestPreflight? preflight)
        {
            using IDisposable directoryLock = await _directoryLocks.EnterAsync(directory, cancellationToken).ConfigureAwait(false);
            // Opening the lease never creates the thread directory. A missing destination can
            // still be imported from its legacy path below, without a read probe creating files.
            using FileStream directoryLease = await AcquireDirectoryLeaseAsync(directory, item, cancellationToken).ConfigureAwait(false);
            LocalOriginalTargetProof? localTarget = observeBoundTarget == null ? null : ReadLocalOriginalTarget(item, directory);
            ManifestRead manifestRead = await ReadWriterManifestAsync(directory, cancellationToken, item: item, preflight: preflight).ConfigureAwait(false);
            VerifiedManifestStamp? manifestStamp = GetVerifiedManifest(item, directory, manifestRead.ReceiptIdentity);
            if (manifestRead.Corrupt && item.AttachmentReferences.Count > 0)
                throw new InvalidDataException("Cannot bind media from a corrupt manifest.");
            RequireAvailableBindings(manifestRead.Manifest, item, directory);
            MediaCommitResult? bound = await TryRestoreBoundAsync(manifestRead.Manifest, item, directory, cancellationToken,
                localTarget is { } proof ? digest => observeBoundTarget!(proof with { Sha256 = digest }) : null,
                manifestStamp).ConfigureAwait(false);
            if (bound != null)
            {
                using IDisposable? publication = item.AcquirePublicationFence == null ? null
                    : await item.AcquirePublicationFence(cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                RequireTargetVolume(directory, item);
                item.AuthorizePublication?.Invoke();
                LegacyTrashMediaAccess.RequireAvailable(item.ContentProfileLease?.ProfileDirectory, bound.Path);
                return (bound, false);
            }
            // New observed references require their own binding. A relocated 2ch original can supply its verified bytes.
            if (item.AttachmentReferences.Count > 0)
            {
                if (await FindDvachArchiveOriginalAsync(manifestRead.Manifest, item, directory, expectedMd5, cancellationToken)
                    .ConfigureAwait(false) is not { } archive) return (null, false);
                using IDisposable? publication = item.AcquirePublicationFence == null ? null
                    : await item.AcquirePublicationFence(cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                RequireTargetVolume(directory, item);
                item.AuthorizePublication?.Invoke();
                LegacyTrashMediaAccess.RequireAvailable(item.ContentProfileLease?.ProfileDirectory, archive.Path);
                if (RegularProfileFile.TryGetIdentity(archive.Path) != archive.Digest.Identity) return (null, false);
                var restored = await SaveRestoredOriginalAsync(directory, manifestRead, item, archive.Path, archive.Digest).ConfigureAwait(false);
                return (restored with { PublishedFile = archive.Digest.Identity }, false);
            }
            (MediaCommitResult? strict, bool ambiguous) = await TryRestoreStrictAsync(manifestRead.Manifest, item,
                destination, directory, expectedMd5, cancellationToken, manifestStamp).ConfigureAwait(false);
            if (strict != null)
            {
                using IDisposable? publication = item.AcquirePublicationFence == null ? null
                    : await item.AcquirePublicationFence(cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                RequireTargetVolume(directory, item);
                item.AuthorizePublication?.Invoke();
                LegacyTrashMediaAccess.RequireAvailable(item.ContentProfileLease?.ProfileDirectory, strict.Path);
                return (strict, false);
            }
            if (ambiguous) return (null, false);
            ForgetVerifiedFile(destination);

            if (item.ExpectedSize.HasValue && expectedMd5 != null)
            {
                FileDigest? digest = await TryHashFileAsync(destination, cancellationToken, item.ExpectedSize.Value, CountersFor(item),
                    captureIdentity: item.WorkResourceUrl != null, releaseCache: true).ConfigureAwait(false);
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
                    return (await SaveRestoredOriginalAsync(directory, manifestRead, item, destination, digest).ConfigureAwait(false), false);
                }

                // A failed manifest commit can leave a complete file at a conflict path. Recover
                // only our bounded naming family, and require the provider's independent proof.
                foreach ((string candidatePath, string candidateSha256) in EnumerateConflictCandidates(destination))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (LegacyTrashMediaAccess.IsReserved(item.ContentProfileLease?.ProfileDirectory, candidatePath)) continue;
                    FileDigest? candidateDigest = await TryHashFileAsync(candidatePath, cancellationToken,
                        item.ExpectedSize.Value, CountersFor(item), captureIdentity: item.WorkResourceUrl != null,
                        releaseCache: true).ConfigureAwait(false);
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
                    return (await SaveRestoredOriginalAsync(directory, manifestRead, item, candidatePath, candidateDigest).ConfigureAwait(false), false);
                }
            }
            return (null, true);
        }
    }

    private async Task<MediaCommitResult> SaveRestoredOriginalAsync(string directory, ManifestRead read,
        DownloadItem item, string path, FileDigest digest)
    {
        MediaCommitResult restored = ToResult(item, path, digest, true);
        for (int attempt = 0; ; attempt++)
        {
            VerifiedManifestStamp? verifiedManifest = GetVerifiedManifest(item, directory, read.ReceiptIdentity);
            var fresh = item.AttachmentReferences.Where(reference => !read.Manifest.AttachmentBindings.ContainsKey(reference.RevisionKey)).ToArray();
            DetachWriterManifest(directory);
            bool changed = AddManifestEntry(read.Manifest, item, path, digest);
            var handoverIndex = fresh.Length == 0 ? null : AcquireHandoverIndex(read);
            var handovers = handoverIndex?.Handovers(read.Manifest.AttachmentBindings, fresh);
            try
            {
                var (identity, revision) = await SaveManifestAsync(directory, read, CancellationToken.None,
                    item: item, changed: changed, verifiedManifest: verifiedManifest, changedAssetId: restored.AssetId).ConfigureAwait(false);
                if (handoverIndex != null) handoverIndex.Identity = identity;
                return restored with
                {
                    TagHandovers = handovers ?? Array.Empty<MeowChan.Tags.MediaTagKeyHandover>(),
                    Verification = VerifiedOriginalStamp.Create(path, digest.ReceiptIdentity,
                        GetVerifiedManifest(item, directory, revision), restored.AssetId)
                };
            }
            catch (ManifestChangedException) when (attempt < 3)
            {
                read = await ReadWriterManifestAsync(directory, CancellationToken.None, item: item).ConfigureAwait(false);
                if (read.Corrupt) throw new InvalidDataException("The replacement media manifest is damaged.");
            }
        }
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
        CancellationToken cancellationToken, Func<int, CancellationToken, Task>? throttle,
        MediaRangeValidator validator, MediaDownloadPartial? prefix, Action<MediaDownloadPartial> retain,
        ChanMediaBodyValidation? chanValidation)
        => CommitCoreAsync(item, source, cancellationToken, throttle, null, null, null,
            validator: validator, prefix: prefix, retain: retain, chanValidation: chanValidation);

    internal bool CanResumeDownload(DownloadItem item, MediaDownloadPartial partial, ProfileLease? profile = null)
        => PathsEqual(Path.GetFullPath(item.DestinationPath), Path.GetFullPath(partial.Item.DestinationPath))
            && item.ExpectedTargetVolume == partial.Item.ExpectedTargetVolume
            && ReferenceEquals(profile ?? item.ContentProfileLease, partial.Item.ContentProfileLease)
            && MatchesProfileOwner(profile ?? item.ContentProfileLease, partial.ProfileIdentity, partial.ProfileVolume)
            && ReferenceEquals(item.Thread, partial.Item.Thread)
            && item.WorkGeneration == partial.Item.WorkGeneration
            && MediaIntegrityValidation.Acquisition(item) == partial.Revision
            && (item.MaximumActualBytes == null || partial.Validator.Length <= item.MaximumActualBytes)
            && MatchesTargetVolume(Path.GetDirectoryName(partial.Path)!, item)
            && MatchesDownloadPrefix(partial, RegularProfileFile.TryGetIdentity(partial.Path));

    private static bool MatchesProfileOwner(ProfileLease? lease, string? profileIdentity, string? profileVolume)
    {
        if (lease == null) return profileIdentity == null && profileVolume == null;
        // Receipts without physical profile binding or copied into another profile directory
        // must neither resume nor delete another profile's partial file in a shared download folder.
        if (profileIdentity == null) return false;
        return (profileVolume == null || DownloadVolumeIdentity.Read(lease.ProfileDirectory, requireExistingDirectory: true) == profileVolume)
            && ProfileDirectoryIdentity.TryCapture(lease.ProfileDirectory)?.MatchesRelocationToken(profileIdentity,
                confirmedVolume: profileVolume != null) == true;
    }

    private static bool MatchesDownloadPrefix(MediaDownloadPartial prefix, RegularProfileFileIdentity? observed) =>
        observed == prefix.Identity || prefix.PrefixSha256 is { Length: 64 } && observed is { } current
        && NamesSameLocalFile(current, prefix.Identity) && current.Size >= prefix.Offset && current.Size <= prefix.Validator.Length;

    internal MediaDownloadPartial? RestoreDownloadPartial(DownloadItem item, MediaDownloadResumeReceipt receipt, bool mayRetry)
    {
        const string prefix = ".meowchan-media-";
        const string suffix = ".part";
        string file = receipt.FileName;
        if (file == null || file.Length != prefix.Length + 32 + suffix.Length
            || !file.StartsWith(prefix, StringComparison.Ordinal) || !file.EndsWith(suffix, StringComparison.Ordinal)
            || !Guid.TryParseExact(file.AsSpan(prefix.Length, 32), "N", out _)
            || string.IsNullOrWhiteSpace(receipt.TargetVolume)) return null;
        if (!MatchesProfileOwner(item.ContentProfileLease, receipt.ProfileIdentity, receipt.ProfileVolume))
            return null;
        string directory = Path.GetDirectoryName(Path.GetFullPath(item.DestinationPath))!;
        string path = Path.Combine(directory, file);
        if (mayRetry && item.Filter == null && item.ExpectedMimeType == null
            && item.ExpectedTargetVolume == receipt.TargetVolume && receipt.ReadValidator() is { } validator
            && receipt.Revision == MediaIntegrityValidation.Acquisition(item))
        {
            MediaDownloadPartial partial = new(path, item, receipt.Revision, validator, receipt.Identity,
                receipt.PrefixSha256, receipt.ProfileIdentity, receipt.ProfileVolume);
            // A missing mount is a storage wait. Recheck the file when its volume returns.
            if (!MatchesTargetVolume(directory, item) || CanResumeDownload(item, partial)) return partial;
        }
        DiscardDownloadPartial(path, item.WithTargetVolume(receipt.TargetVolume), receipt.Identity,
            receipt.ProfileIdentity, receipt.ProfileVolume);
        return null;
    }

    internal void DiscardDownloadPartial(MediaDownloadPartial partial) =>
        DiscardDownloadPartial(partial.Path, partial.Item, partial.Identity, partial.ProfileIdentity, partial.ProfileVolume);

    private void DiscardDownloadPartial(string path, DownloadItem item, RegularProfileFileIdentity identity,
        string? profileIdentity, string? profileVolume)
    {
        if (item.ContentProfileLease is not { IsHeld: false }
            && MatchesProfileOwner(item.ContentProfileLease, profileIdentity, profileVolume)
            && MatchesTargetVolume(Path.GetDirectoryName(path)!, item))
            DeleteTemporaryGeneration(path, identity, BeforePartialDiscardForTests);
    }

    internal Task<MediaCommitResult> CommitVerifiedAsync(DownloadItem item, Stream source, string sha256,
        Action authorizeCommit, CancellationToken cancellationToken, Func<string, CancellationToken, Task>? recordTemporary = null)
        => CommitCoreAsync(item, source, cancellationToken, null, sha256, authorizeCommit, recordTemporary);

    private async Task<MediaCommitResult> CommitCoreAsync(DownloadItem item, Stream source,
        CancellationToken cancellationToken, Func<int, CancellationToken, Task>? throttleAsync,
        string? expectedSha256, Action? authorizeCommit, Func<string, CancellationToken, Task>? recordTemporary,
        LocalOriginalSource? localSource = null, MediaRangeValidator? validator = null,
        MediaDownloadPartial? prefix = null, Action<MediaDownloadPartial>? retain = null,
        ChanMediaBodyValidation? chanValidation = null)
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
        string temporaryPath = prefix?.Path ?? Path.Combine(directory, NewDownloadPartName(
            localSource == null && recordTemporary == null ? item : null, directory));
        bool ownsTemporary = false;
        RegularProfileFileIdentity? interruptedFile = null;
        FileDigest? interruptedDigest = null;
        bool committedPrefix = false;
        RegularProfileFileIdentity? stagedStamp = null;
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
                ? OpenPublicationTemporary(temporaryPath, ref ownsTemporary, bufferSize: 4096,
                    captureIdentity: true)
                : OpenDownloadPrefix(item, prefix))
            {
                ownsTemporary = true;
                localTemporaryIdentity = RegularProfileFile.TryGetIdentity(temporaryStream);
                try
                {
                    digest = await CopyAndHashAsync(source, temporaryStream, cancellationToken, throttleAsync,
                        item.MaximumActualBytes, counters, prefix?.Offset ?? 0, validator?.Length, prefix?.PrefixSha256,
                        validator == null ? null : partial => interruptedDigest = partial, chanValidation).ConfigureAwait(false);
                }
                catch (Exception error) when (validator != null && retain != null && !cancellationToken.IsCancellationRequested
                    && error is HttpIOException or HttpRequestException or TimeoutException)
                {
                    await temporaryStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                    temporaryStream.Flush(flushToDisk: true);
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
                stagedStamp = RegularProfileFile.TryGetIdentity(temporaryStream);
                if (policy == null && recordLocalOriginal)
                    localOriginalWritten = stagedStamp;
            }
            if (localSource != null)
            {
                if (localOriginalWritten is not { } flushed || RegularProfileFile.TryGetIdentity(temporaryPath) is not { } named
                    || !NamesSameLocalFile(flushed, named) || named.Size != digest.Length)
                    throw new LocalOriginalUnavailableException(preserveTemporary: true, targetChanged: true);
                localFlushedIdentity = named;
            }

            using (await _directoryLocks.EnterAsync(directory, cancellationToken).ConfigureAwait(false))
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
                RegularProfileFileIdentity? damagedOriginal = null;
                RegularProfileFileIdentity? publishedStamp = null;
                RegularProfileFileIdentity? originalProof = null;
                MediaActualIntegrity actual = Actual(digest);
                Dictionary<string, List<MediaAttachmentBinding>> bindingsByFileName = BoundOriginalsByFileName(manifestRead.Manifest);

                bool HasConflictingBinding(string path)
                {
                    if (!bindingsByFileName.TryGetValue(Path.GetFileName(path), out List<MediaAttachmentBinding>? bound)) return false;
                    foreach (MediaAttachmentBinding binding in bound)
                        if (!MediaIntegrityValidation.MatchesMeasured(binding.Actual, actual)) return true;
                    return false;
                }

                // New revisions may share verified bytes. A missing original still owns its name.
                bool IsReservedForBoundOriginal(string path) => bindingsByFileName.ContainsKey(Path.GetFileName(path))
                    && (!File.Exists(path) || HasConflictingBinding(path));

                bool destinationReserved = IsReservedForBoundOriginal(destination);
                async Task<bool> HasSamePublishContentAsync(string path)
                {
                    if (localTargetRoot != null)
                        return await HasSameLocalContentAsync(path, localTargetRoot, digest, cancellationToken, counters).ConfigureAwait(false);
                    FileDigest? matching = await FindSameContentAsync(path, digest, cancellationToken, counters,
                        captureIdentity: true).ConfigureAwait(false);
                    publishedStamp = matching?.Identity;
                    originalProof = matching?.ReceiptIdentity;
                    return matching != null;
                }

                // An exact prior binding is immutable, even when another version became current.
                string? boundPath = BoundPathForCommit(manifestRead.Manifest, item, digest, directory);
                if (boundPath != null)
                {
                    LegacyTrashMediaAccess.RequireAvailable(item.ContentProfileLease?.ProfileDirectory, boundPath);
                    publishedPath = boundPath;
                    RegularProfileFileIdentity? before = item.WorkResourceUrl == null ? null : RegularProfileFile.TryGetIdentity(boundPath);
                    reused = await HasSamePublishContentAsync(boundPath).ConfigureAwait(false);
                    if (!reused && (File.Exists(boundPath) || Directory.Exists(boundPath)))
                    {
                        if (before == null || RegularProfileFile.TryGetIdentity(boundPath) != before)
                            throw new InvalidDataException("The immutable bound asset was modified.");
                        // The immutable binding proved the newly downloaded bytes above.
                        // Keep the other file, even when it was placed here out of band.
                        if (localSource != null) throw new LocalOriginalUnavailableException();
                        damagedOriginal = before;
                    }
                }
                // Prefer a previously assigned conflict path when it still contains these exact bytes.
                else if (manifestRead.Manifest.Entries.TryGetValue(Path.GetFileName(destination), out MediaManifestEntry? entry)
                    && EntryMatchesItem(entry, item)
                    && TryGetEntryPath(directory, entry!.FileName, out string? recordedPath)
                    && !LegacyTrashMediaAccess.IsReserved(item.ContentProfileLease?.ProfileDirectory, recordedPath!)
                    && !IsReservedForBoundOriginal(recordedPath!)
                    && await HasSamePublishContentAsync(recordedPath!).ConfigureAwait(false))
                {
                    publishedPath = recordedPath!;
                    reused = true;
                }
                else if (destinationReserved || File.Exists(destination) || Directory.Exists(destination))
                {
                    if (!destinationReserved && !Directory.Exists(destination)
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
                            if (LegacyTrashMediaAccess.IsReserved(item.ContentProfileLease?.ProfileDirectory, publishedPath)
                                || IsReservedForBoundOriginal(publishedPath))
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
                ValidateBindingCollisions(manifestRead.Manifest, item, assetId, actual);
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
                using var networkDirectory = localSource == null ? ProfileDirectoryIdentity.OpenDirectory(directory) : null;
                bool windowsRepair = OperatingSystem.IsWindows() && damagedOriginal != null;
                using var stagedFile = networkDirectory == null || windowsRepair ? null
                    : RegularProfileFile.OpenReadRelative(networkDirectory, Path.GetFileName(temporaryPath));
                if (stagedFile != null) VerifyStagedFile(stagedFile);

                void VerifyStagedFile(FileStream file)
                {
                    if (stagedStamp is not { } flushed || RegularProfileFile.TryGetIdentity(file) is not { } opened
                        || !NamesSameLocalFile(flushed, opened) || opened.Size != digest.Length
                        || RegularProfileFile.TryGetIdentity(temporaryPath) != opened)
                        throw ChangedDownload();
                    // Closing a write handle can settle timestamps. Only a changed
                    // generation needs another measurement before accepting it.
                    if (flushed != opened && !reused)
                    {
                        var measured = HashFile(file, cancellationToken, counters, AdditionalDigests.None, digest.Length);
                        if (measured.Sha256 != digest.Sha256 || RegularProfileFile.TryGetIdentity(file) != opened)
                            throw ChangedDownload();
                    }
                    stagedStamp = opened;
                }
                using var reusedFile = !reused || networkDirectory == null ? null
                    : RegularProfileFile.OpenReadRelative(networkDirectory, Path.GetFileName(publishedPath));
                if (reusedFile != null && (publishedStamp == null || RegularProfileFile.TryGetIdentity(reusedFile) != publishedStamp))
                    throw ChangedDownload();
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
                        if (HasConflictingBinding(publishedPath))
                            throw new InvalidDataException("Another attachment binding claims different bytes at the original asset path.");
                        if (damagedOriginal is { } damaged)
                        {
                            if (windowsRepair)
                            {
                                // ReplaceFileW opens the replacement exclusively. Release our read handle
                                // under the publication lease, then recheck both names at the exchange.
                                using FileStream replacement = RegularProfileFile.OpenReadRelative(networkDirectory!, Path.GetFileName(temporaryPath));
                                VerifyStagedFile(replacement);
                            }
                            string backup = publishedPath + ".corrupt-" + Guid.NewGuid().ToString("N");
                            if (RegularProfileFile.TryGetIdentity(temporaryPath) != stagedStamp) throw ChangedDownload();
                            if (RegularProfileFile.TryGetIdentity(publishedPath) != damaged)
                                throw new InvalidDataException("The damaged bound asset changed during repair.");
                            try { File.Replace(temporaryPath, publishedPath, backup); }
                            catch (Exception error) when (windowsRepair && error is (IOException or UnauthorizedAccessException))
                            {
                                MeowChan.Diagnostics.PerformanceDiagnostics.Record("media.original.replace", "error", value: error.HResult);
                                throw;
                            }
                        }
                        else if (localPublication == null)
                        {
                            if (RegularProfileFile.TryGetIdentity(temporaryPath) != stagedStamp) throw ChangedDownload();
                            _moveFile(temporaryPath, publishedPath, false);
                        }
                        else localPublication.RenameTo(publishedPath);
                        ownsTemporary = false;
                        publishedStamp = ReadRenamedStamp(publishedPath, stagedStamp);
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

                // Reopen the installed replacement relative to the same parent and keep it
                // pinned while the manifest is saved, just as for other network publications.
                using var repairedFile = windowsRepair
                    ? RegularProfileFile.OpenReadRelative(networkDirectory!, Path.GetFileName(publishedPath), pinName: true) : null;
                FileStream? verifiedNetworkFile = repairedFile ?? reusedFile ?? stagedFile;
                Action? verifyLocalManifest = null;
                if (verifiedNetworkFile is { } verified)
                {
                    RequireTargetVolume(directory, item);
                    if (publishedStamp == null || RegularProfileFile.TryGetIdentity(verified) != publishedStamp)
                        throw ChangedDownload();
                    verifyLocalManifest = () =>
                    {
                        if (RegularProfileFile.TryGetIdentity(verified) != publishedStamp
                            || RegularProfileFile.TryGetIdentity(publishedPath) != publishedStamp)
                            throw ChangedDownload();
                    };
                    verifyLocalManifest();
                }
                if (localPublication != null)
                {
                    await localPublication.VerifyPublicationAsync(digest, reused, CancellationToken.None).ConfigureAwait(false);
                    ProfileLease localOwner = item.ContentProfileLease!;
                    verifyLocalManifest = () =>
                    {
                        RequireCurrentLocalSource(localSource!);
                        LegacyTrashMediaAccess.RequireAvailable(localOwner.ProfileDirectory, publishedPath);
                        RegularProfileFileIdentity verified = localPublication.EnsureCurrent();
                        publishedStamp = verified;
                        if (!reused) localOriginal = CaptureLocalOriginal(localOwner, directory, publishedPath, digest, verified);
                    };
                }

                for (int attempt = 0; ; attempt++)
                {
                    AttachmentRevisionReference[] fresh = System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Where(item.AttachmentReferences,
                        reference => !manifestRead.Manifest.AttachmentBindings.ContainsKey(reference.RevisionKey)));
                    VerifiedManifestStamp? verifiedManifest = GetVerifiedManifest(item, directory, manifestRead.ReceiptIdentity);
                    // Download commits only add bindings. The selected asset's metadata can also change.
                    MediaManifestEntry? previousAsset = verifiedManifest != null && manifestRead.Manifest.Assets.TryGetValue(assetId, out var savedAsset)
                        ? savedAsset.Entry with { } : null;
                    bool manifestChanged;
                    List<MediaManifestEntry>? retiredPreviewFiles = null;
                    if (boundAssetId == null)
                    {
                        DetachWriterManifest(directory);
                        manifestChanged = AddManifestEntry(manifestRead.Manifest, item, publishedPath, digest, acceptanceLease?.Snapshot);
                    }
                    else
                    {
                        bool needsEvidence = manifestRead.Manifest.Assets[boundAssetId].Entry.Sha1 == null;
                        manifestChanged = fresh.Length != 0 || needsEvidence;
                        if (manifestChanged)
                        {
                            DetachWriterManifest(directory);
                            AddBindings(manifestRead.Manifest, item, boundAssetId, digest, acceptanceLease?.Snapshot);
                        }
                    }
                    if (!item.PreviewOnly && item.Variant == "original")
                    {
                        List<MediaManifestEntry> retired = RetireSupersededPreviews(manifestRead.Manifest, item);
                        if (retired.Count > 0)
                        {
                            DetachWriterManifest(directory);
                            retiredPreviewFiles = retired;
                            manifestChanged = true;
                        }
                    }
                    // P-044: the index belongs to this parsed manifest and the identity it was last saved under.
                    MeowChan.Tags.MediaTagHandoverIndex? handoverIndex = fresh.Length == 0 ? null : AcquireHandoverIndex(manifestRead);
                    IReadOnlyList<MeowChan.Tags.MediaTagKeyHandover> handovers = handoverIndex == null
                        ? Array.Empty<MeowChan.Tags.MediaTagKeyHandover>()
                        : handoverIndex.Handovers(manifestRead.Manifest.AttachmentBindings, fresh);
                    string? changedAssetId = previousAsset != null && previousAsset != manifestRead.Manifest.Assets[assetId].Entry ? assetId : null;
                    RegularProfileFileIdentity? manifestIdentity;
                    RegularProfileFileIdentity? manifestProof;
                    try
                    {
                        (manifestIdentity, manifestProof) = await SaveManifestAsync(directory, manifestRead, CancellationToken.None,
                            item: item, verifyLocalPublication: verifyLocalManifest, changed: manifestChanged,
                            verifiedManifest: verifiedManifest, changedAssetId: changedAssetId).ConfigureAwait(false);
                    }
                    catch (ManifestChangedException) when (attempt < 3)
                    {
                        manifestRead = await ReadWriterManifestAsync(directory, CancellationToken.None, item: item,
                            localTargetRoot: localTargetRoot).ConfigureAwait(false);
                        if (manifestRead.Corrupt) throw new InvalidDataException("The replacement media manifest is damaged.");
                        string? latestBound = BoundPathForCommit(manifestRead.Manifest, item, digest, directory);
                        if (latestBound != null && !PathsEqual(latestBound, publishedPath))
                            throw new InvalidDataException("The replacement manifest bound the attachment to another file.");
                        bindingsByFileName = BoundOriginalsByFileName(manifestRead.Manifest);
                        if (HasConflictingBinding(publishedPath))
                            throw new InvalidDataException("The replacement manifest records other bytes for this path.");
                        ValidateOriginalPublicationPath(manifestRead.Manifest, publishedPath);
                        ValidateBindingCollisions(manifestRead.Manifest, item, assetId, actual);
                        boundAssetId = FindBoundAssetId(manifestRead.Manifest, item);
                        continue;
                    }
                    if (handoverIndex != null) handoverIndex.Identity = manifestIdentity;
                    if (retiredPreviewFiles != null) DeleteRetiredPreviewFiles(directory, publishedPath, retiredPreviewFiles);
                    if (verifiedNetworkFile != null) verifyLocalManifest!();
                    // A journalled download publishes its measured bytes now. If the rename invalidated
                    // the original proof, the next completed-media check can issue it under the read budget.
                    if (manifestProof != null && (item.AcquirePublicationFence == null || item.WorkResourceUrl == null)
                        && (!reused || localPublication != null))
                    {
                        // NTFS can advance the rename's USN at the last close. Release our publication
                        // handle before reading the final version. A local handle can also carry DELETE
                        // access, which is incompatible with the receipt's stronger sharing mode.
                        if (OperatingSystem.IsWindows()) verifiedNetworkFile?.Dispose();
                        localPublication?.Dispose();
                        originalProof = await ReadPublishedOriginalProofAsync(publishedPath, digest, counters).ConfigureAwait(false);
                    }
                    committedPrefix = prefix != null;
                    return ToResult(item, publishedPath, digest, reused) with
                    {
                        AssetId = assetId, TagHandovers = handovers, LocalOriginal = localOriginal, PublishedFile = publishedStamp,
                        Verification = VerifiedOriginalStamp.Create(publishedPath, originalProof, GetVerifiedManifest(item, directory, manifestProof), assetId)
                    };
                }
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
                && interruptedDigest is { } measured && written.Size == measured.Length
                && written.Size > 0 && written.Size < validator.Length
                && MatchesTargetVolume(directory, item) && RegularProfileFile.TryGetIdentity(temporaryPath) is { } named
                && written.Size == named.Size && NamesSameLocalFile(written, named))
            {
                ProfileLease? ownerLease = item.ContentProfileLease;
                string? profileIdentity = ownerLease == null ? null
                    : ProfileDirectoryIdentity.TryCapture(ownerLease.ProfileDirectory)?.RelocationToken;
                string? profileVolume = ownerLease == null ? null
                    : DownloadVolumeIdentity.Read(ownerLease.ProfileDirectory, requireExistingDirectory: true);
                retain(new MediaDownloadPartial(temporaryPath, item, MediaIntegrityValidation.Acquisition(item),
                    validator, named, measured.Sha256, profileIdentity, profileVolume));
                ownsTemporary = false;
            }
            throw;
        }
        finally
        {
            // A refused local attempt may have found that this spelling now reaches another
            // directory. It only owns the staging name if it still identifies its own file.
            if (ownsTemporary && (prefix == null || committedPrefix)
                && MatchesTargetVolume(directory, item)
                && localTemporaryIdentity is { } written && RegularProfileFile.TryGetIdentity(temporaryPath) is { } current
                && NamesSameLocalFile(written, current)
                && ((localFlushedIdentity ?? stagedStamp) is not { } flushed || current == flushed))
                DeleteTemporaryGeneration(temporaryPath, current);
        }
    }

    private static FileStream OpenPublicationTemporary(string path, ref bool ownsTemporary, int bufferSize, bool captureIdentity)
    {
        if (captureIdentity && OperatingSystem.IsWindows()
            && RegularProfileFile.TryCreateWindowsWriteWithIdentity(path) is { } handle)
        {
            ownsTemporary = true;
            try { return new FileStream(handle, FileAccess.Write, bufferSize, isAsync: true); }
            catch { handle.Dispose(); throw; }
        }
        return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    private FileStream OpenDownloadPrefix(DownloadItem item, MediaDownloadPartial prefix)
    {
        if (!CanResumeDownload(item, prefix)) throw new ResumeMediaFromStartException();
        FileStream stream;
        try { stream = new FileStream(prefix.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.Asynchronous); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        { throw new ResumeMediaFromStartException(); }
        if (MatchesDownloadPrefix(prefix, RegularProfileFile.TryGetIdentity(stream))) return stream;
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
        if (File.Exists(manifestPath) || File.Exists(Path.Combine(directory, ClaimedManifest)) || Directory.Exists(manifestPath)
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

    private static bool MatchesExpected(DownloadItem item, byte[]? expectedMd5, FileDigest digest,
        string? recordedMd5 = null, string? recordedSha1 = null)
    {
        return (!item.ExpectedSize.HasValue || item.ExpectedSize.Value == digest.Length)
            && (expectedMd5 == null || (string.IsNullOrEmpty(recordedMd5)
                ? CryptographicOperations.FixedTimeEquals(expectedMd5, digest.Md5)
                : SameBase64Digest(item.ExpectedMd5!, recordedMd5)))
            && (item.ExpectedSha256 == null || string.Equals(item.ExpectedSha256, digest.Sha256, StringComparison.OrdinalIgnoreCase))
            && (item.ExpectedSha1 == null || SameBase64Digest(item.ExpectedSha1, recordedSha1 ?? Convert.ToBase64String(digest.Sha1)));
    }

    /// <summary>
    /// The disk counters a download item's media work belongs to, resolved once per operation. The source is the
    /// item's board name, which is also the key of its network counters.
    /// </summary>
    private static SourceCounters CountersFor(DownloadItem item)
        => TransferMeter.For(item.ImageBoard.Name);

    // ArrayPool buckets round up to powers of two; 64 KiB avoids renting a LOH array.
    private const int MediaBufferSize = 64 * 1024;

    private static async Task<FileDigest> CopyAndHashAsync(Stream source, Stream destination,
        CancellationToken cancellationToken, Func<int, CancellationToken, Task>? throttleAsync = null, long? maximumBytes = null,
        SourceCounters? counters = null, long prefixLength = 0, long? downloadLength = null, string? prefixSha256 = null,
        Action<FileDigest>? interrupted = null, ChanMediaBodyValidation? chanValidation = null)
    {
        counters ??= TransferMeter.For(TransferMeter.LocalKey);
        using MediaFileHasher hasher = new(AdditionalDigests.All);
        // The timed HTTP wrapper can tell us when one of its reads has detached.
        // Keep the established read size for replays of a journaled prefix and
        // use transfer-owned memory for unknown stream implementations.
        IdleTimeoutReadStream? timedSource = source as IdleTimeoutReadStream;
        bool poolSourceBuffer = (timedSource != null && prefixLength == 0) || source.GetType() == typeof(FileStream)
            || source.GetType() == typeof(MemoryStream);
        const int unpooledChunkSize = 80 * 1024;
        int bufferSize = poolSourceBuffer ? MediaBufferSize : unpooledChunkSize;
        byte[] buffer = poolSourceBuffer ? ArrayPool<byte>.Shared.Rent(bufferSize)
            : GC.AllocateUninitializedArray<byte>(bufferSize);
        byte[]? previousTail = null;
        try
        {
            while (hasher.Length < prefixLength)
            {
                int count = (int)Math.Min(bufferSize, prefixLength - hasher.Length);
                await destination.ReadExactlyAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                Interlocked.Add(ref counters.DiskRead, count);
                hasher.Append(buffer.AsSpan(0, count));
                // Replay from the same held file as the hash, before the validator
                // sees any network bytes. Only the journaled prefix counts here.
                chanValidation?.AppendPrefix(buffer.AsSpan(0, count));
            }

            if (prefixSha256 != null && hasher.CurrentSha256 != prefixSha256)
                throw new ResumeMediaFromStartException();
            // The previous run may have appended bytes after the last journal receipt.
            // Compare their retransmission before extending the held object.
            long unconfirmed = prefixLength == 0 ? 0 : destination.Length - prefixLength;
            if (unconfirmed > 0) previousTail = ArrayPool<byte>.Shared.Rent((int)Math.Min(unconfirmed, MediaBufferSize));
            bool countSourceDiskRead = source is FileStream;
            int bytesRead;
            while ((bytesRead = await source.ReadAsync(buffer.AsMemory(0, bufferSize), cancellationToken).ConfigureAwait(false)) != 0)
            {
                if (countSourceDiskRead)
                {
                    Interlocked.Add(ref counters.DiskRead, bytesRead);
                    IntegrityReadMeter.Add(bytesRead, MediaReadLane.OriginalSha);
                }
                if (throttleAsync != null)
                    await throttleAsync(bytesRead, cancellationToken).ConfigureAwait(false);
                long nextLength = checked(hasher.Length + bytesRead);
                if (downloadLength is long advertisedLength && nextLength > advertisedLength)
                {
                    if (prefixLength > 0) throw new ResumeMediaFromStartException();
                    throw new InvalidDataException("The media body exceeds its transport length.");
                }
                if (maximumBytes is long maximum && nextLength > maximum)
                    throw new InvalidDataException("Actual media bytes exceed the effective rule limit.");
                int existing = (int)Math.Min(unconfirmed, bytesRead);
                if (existing != 0)
                {
                    for (int offset = 0; offset < existing;)
                    {
                        int count = Math.Min(existing - offset, MediaBufferSize);
                        await destination.ReadExactlyAsync(previousTail!.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                        Interlocked.Add(ref counters.DiskRead, count);
                        if (!previousTail.AsSpan(0, count).SequenceEqual(buffer.AsSpan(offset, count)))
                            throw new ResumeMediaFromStartException();
                        offset += count;
                    }
                    unconfirmed -= existing;
                }
                await destination.WriteAsync(buffer.AsMemory(existing, bytesRead - existing), cancellationToken).ConfigureAwait(false);
                Interlocked.Add(ref counters.DiskWritten, bytesRead - existing);
                hasher.Append(buffer.AsSpan(0, bytesRead));
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (downloadLength is long total && hasher.Length < total)
                throw new HttpIOException(HttpRequestError.ResponseEnded, "The media response ended before its advertised length.");
            return hasher.Complete();
        }
        catch (Exception error) when (interrupted != null && error is HttpIOException or HttpRequestException or TimeoutException)
        {
            interrupted(hasher.Complete());
            throw;
        }
        finally
        {
            if (previousTail != null) ArrayPool<byte>.Shared.Return(previousTail, clearArray: true);
            if (poolSourceBuffer && (timedSource?.CanReturnReadBuffer ?? true))
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    private static FileStream OpenRead(string path)
    {
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    // releaseCache: an integrity read of a saved original; see PageCacheAdvice.
    private static FileDigest HashFile(FileStream stream, CancellationToken token, SourceCounters? counters, AdditionalDigests additional,
        long? maximumBytes = null, bool releaseCache = false, bool budgeted = false)
    {
        counters ??= TransferMeter.For(TransferMeter.LocalKey);
        using MediaFileHasher hasher = new(additional);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(MediaBufferSize);
        var readLimit = releaseCache || budgeted ? IntegrityReadMeter.ReadLimit : null;
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int read = stream.Read(buffer.AsSpan(0, MediaBufferSize));
                if (read == 0) break;
                Interlocked.Add(ref counters.DiskRead, read);
                IntegrityReadMeter.Add(read, MediaReadLane.OriginalSha);
                readLimit?.ThrottleAsync(read, token).GetAwaiter().GetResult();
                if (maximumBytes is long maximum && checked(hasher.Length + read) > maximum)
                    throw new InvalidDataException("Actual media bytes exceed the effective rule limit.");
                hasher.Append(buffer.AsSpan(0, read));
            }

            token.ThrowIfCancellationRequested();
            return hasher.Complete();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            if (releaseCache) PageCacheAdvice.ReleaseRead(stream);
        }
    }

    private Task<FileDigest?> TryHashFileAsync(string path, CancellationToken cancellationToken,
        long? expectedLength = null, SourceCounters? counters = null, bool captureIdentity = false,
        AdditionalDigests additional = AdditionalDigests.All, bool releaseCache = false, bool budgeted = false) => Task.Run<FileDigest?>(() =>
    {
        if (Directory.Exists(path)) return null;

        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
            if (expectedLength.HasValue && stream.Length != expectedLength.Value) return null;

            RegularProfileFileIdentity? before = captureIdentity ? RegularProfileFile.TryGetIdentity(stream) : null;
            RegularProfileFileIdentity? proof = captureIdentity ? MediaReceiptFile.Capture(stream) : null;
            ObserveFileHash(path, additional);
            FileDigest digest = HashFile(stream, cancellationToken, counters, additional, releaseCache: releaseCache, budgeted: budgeted);
            return before is { } stamp && stamp.Size == digest.Length
                && RegularProfileFile.TryGetIdentity(stream) == stamp && RegularProfileFile.TryGetIdentity(path) == stamp
                ? digest with { Identity = stamp, ReceiptIdentity = MediaReceiptFile.StillNames(path, stream, proof) ? proof : null } : digest;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }, cancellationToken);

    private void ObserveFileHash(string path, AdditionalDigests additional)
    {
        _onFileHashStarting?.Invoke(path);
        MeowChan.Diagnostics.PerformanceDiagnostics.Record("media.file.hash", value: (long)additional);
    }

    [Flags]
    private enum AdditionalDigests { None = 0, Md5 = 1, Sha1 = 2, All = Md5 | Sha1 }

    private sealed class MediaFileHasher(AdditionalDigests additional) : IDisposable
    {
        private readonly IncrementalHash _sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly IncrementalHash? _md5 = (additional & AdditionalDigests.Md5) != 0
            ? IncrementalHash.CreateHash(HashAlgorithmName.MD5) : null;
        private readonly IncrementalHash? _sha1 = (additional & AdditionalDigests.Sha1) != 0
            ? IncrementalHash.CreateHash(HashAlgorithmName.SHA1) : null;

        internal long Length { get; private set; }
        internal string CurrentSha256 => Convert.ToHexStringLower(_sha256.GetCurrentHash());

        internal void Append(ReadOnlySpan<byte> bytes)
        {
            _sha256.AppendData(bytes);
            _md5?.AppendData(bytes);
            _sha1?.AppendData(bytes);
            Length = checked(Length + bytes.Length);
        }

        internal FileDigest Complete() => new(Length, Convert.ToHexStringLower(_sha256.GetHashAndReset()),
            _md5?.GetHashAndReset() ?? [], _sha1?.GetHashAndReset() ?? []);

        public void Dispose()
        {
            _sha256.Dispose();
            _md5?.Dispose();
            _sha1?.Dispose();
        }
    }

    private async Task<bool> HasSameContentAsync(string path, FileDigest expected, CancellationToken cancellationToken)
        => await FindSameContentAsync(path, expected, cancellationToken).ConfigureAwait(false) != null;

    private async Task<FileDigest?> FindSameContentAsync(string path, FileDigest expected, CancellationToken cancellationToken,
        SourceCounters? counters = null, bool captureIdentity = false)
    {
        FileDigest? actual = await TryHashFileAsync(path, cancellationToken, expected.Length, counters,
            captureIdentity: captureIdentity, additional: AdditionalDigests.None, releaseCache: IntegrityReadMeter.ReadLimit != null).ConfigureAwait(false);
        return actual != null && actual.Length == expected.Length && actual.Sha256 == expected.Sha256 ? actual : null;
    }

    private async Task<FileDigest?> VerifyManifestFileAsync(DownloadItem item, string cacheKey, string actualPath,
        MediaManifestEntry entry, byte[]? expectedMd5, CancellationToken cancellationToken, bool captureIdentity = false)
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
        FileDigest? cached = captureIdentity ? null : FindVerifiedFile(cacheKey, fingerprint);
        if (cached != null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return cached;
        }

        AdditionalDigests additional = AdditionalDigests.None;
        if (expectedMd5 != null && string.IsNullOrEmpty(entry.Md5)) additional |= AdditionalDigests.Md5;
        if (item.ExpectedSha1 != null && entry.Sha1 == null) additional |= AdditionalDigests.Sha1;
        FileDigest? digest = await TryHashFileAsync(actualPath, cancellationToken, entry.Length, CountersFor(item),
            captureIdentity, additional, releaseCache: true).ConfigureAwait(false);
        if (digest == null || digest.Length != entry.Length
            || !string.Equals(digest.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase)
            || !MatchesExpected(item, expectedMd5, digest, entry.Md5, entry.Sha1))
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

    internal int VerifiedFileCacheCount
    {
        get
        {
            lock (_verificationCacheSync) return _verifiedFiles.Count;
        }
    }

    internal void PruneExpiredVerifiedFiles()
    {
        lock (_verificationCacheSync)
        {
            if (_verifiedFiles.Count == 0)
            {
                _verifiedFiles.TrimExcess();
                return;
            }
            PruneExpiredVerifiedFilesLocked();
            _verifiedFiles.TrimExcess();
        }
    }

    private void PruneExpiredVerifiedFilesLocked()
    {
        List<string>? expired = null;
        foreach (KeyValuePair<string, VerifiedFile> entry in _verifiedFiles)
        {
            TimeSpan age = _timeProvider.GetElapsedTime(entry.Value.VerifiedAtTimestamp);
            if (age < TimeSpan.Zero || age >= VerificationCacheLifetime)
            {
                expired ??= new List<string>();
                expired.Add(entry.Key);
            }
        }
        if (expired != null)
        {
            foreach (string key in expired) _verifiedFiles.Remove(key);
        }
    }

    private void RememberVerifiedFile(string key, VerificationFingerprint fingerprint, FileDigest digest)
    {
        lock (_verificationCacheSync)
        {
            if (!_verifiedFiles.ContainsKey(key) && _verifiedFiles.Count >= _verificationCacheCapacity)
            {
                PruneExpiredVerifiedFilesLocked();
                if (_verifiedFiles.Count >= _verificationCacheCapacity)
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
            MeasuredFile = digest.Identity,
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

    private static bool AddManifestEntry(MediaManifest manifest, DownloadItem item, string actualPath, FileDigest digest,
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
            OriginalFileName = item.OriginalFileName,
            PreviewOnly = item.PreviewOnly || ArchivePreviewMedia.IsPreviewVariant(item.Variant),
            PreviewForRevisionKeys = item.PreviewForRevisionKeys
        };
        string id = GetAssetId(requestedName, entry);
        bool hasSameEntry = manifest.Entries.TryGetValue(requestedName, out MediaManifestEntry? current) && current == entry;
        bool bindingsChanged = AddBindings(manifest, item, id, digest, policy, entry.FileName);
        if (!hasSameEntry)
        {
            manifest.Entries[requestedName] = entry;
            AddAsset(manifest, requestedName, entry, id);
        }
        return !hasSameEntry || bindingsChanged;
    }

    private static void AddAsset(MediaManifest manifest, string requestedName, MediaManifestEntry entry, string? id = null)
    {
        manifest.Assets[id ?? GetAssetId(requestedName, entry)] = new MediaManifestAsset { RequestedFileName = requestedName, Entry = entry };
        manifest.AssetsByRequestedName = null;
    }

    private static List<MediaManifestEntry> RetireSupersededPreviews(MediaManifest manifest, DownloadItem originalItem)
    {
        string[] revisionKeys = originalItem.AttachmentReferences.Count == 0
            ? Array.Empty<string>()
            : System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(originalItem.AttachmentReferences, reference => reference.RevisionKey));
        bool Matches(MediaManifestEntry entry) =>
            (entry.PreviewOnly || ArchivePreviewMedia.IsPreviewVariant(entry.Variant))
            && (string.Equals(entry.MediaIdentifier, originalItem.MediaIdentifier, StringComparison.Ordinal)
                || (revisionKeys.Length > 0 && ArchivePreviewMedia.OverlapsRevisionKeys(entry.PreviewForRevisionKeys, revisionKeys)));

        List<string> removedKeys = new();
        Dictionary<string, MediaManifestEntry?> candidateFiles = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        void Remember(MediaManifestEntry entry)
        {
            // Conflicting records for the same name cannot establish which bytes belong to us.
            if (!candidateFiles.TryAdd(entry.FileName, entry) && candidateFiles[entry.FileName] is { } previous
                && (previous.Length != entry.Length || !string.Equals(previous.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase)))
                candidateFiles[entry.FileName] = null;
        }

        foreach (KeyValuePair<string, MediaManifestEntry> pair in manifest.Entries)
        {
            if (!Matches(pair.Value)) continue;
            removedKeys.Add(pair.Key);
            Remember(pair.Value);
        }
        List<string> removedAssetIds = new();
        foreach (KeyValuePair<string, MediaManifestAsset> pair in manifest.Assets)
        {
            if (!Matches(pair.Value.Entry)) continue;
            removedAssetIds.Add(pair.Key);
            Remember(pair.Value.Entry);
        }
        if (removedKeys.Count == 0 && removedAssetIds.Count == 0) return [];
        foreach (string key in removedKeys) manifest.Entries.Remove(key);
        foreach (string id in removedAssetIds) manifest.Assets.Remove(id);
        manifest.AssetsByRequestedName = null;
        manifest.BoundOriginalsByFileNameCache = null;

        foreach (MediaManifestAsset remaining in manifest.Assets.Values) candidateFiles.Remove(remaining.Entry.FileName);
        return candidateFiles.Values.OfType<MediaManifestEntry>().ToList();
    }

    private static void DeleteRetiredPreviewFiles(string directory, string publishedPath, List<MediaManifestEntry> previews)
    {
        foreach (MediaManifestEntry entry in previews)
        {
            if (!TryGetEntryPath(directory, entry.FileName, out string? fullPath) || fullPath == null || PathsEqual(fullPath, publishedPath)) continue;
            try
            {
                RegularProfileFileIdentity identity;
                using (FileStream file = RegularProfileFile.OpenRead(fullPath))
                {
                    if (RegularProfileFile.TryGetIdentity(file) is not { } stamp || stamp.Size != entry.Length) continue;
                    FileDigest digest = HashFile(file, CancellationToken.None, null, AdditionalDigests.None, entry.Length);
                    if (digest.Length != entry.Length || !string.Equals(digest.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase)
                        || RegularProfileFile.TryGetIdentity(file) != stamp) continue;
                    identity = stamp;
                }
                DeleteTemporaryGeneration(fullPath, identity);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or PlatformNotSupportedException) { }
        }
    }

    private static string GetAssetId(string requestedName, MediaManifestEntry entry)
    {
        // The identifier binds one published path and its bytes, not a mutable current-media pointer.
        byte[] identity = JsonSerializer.SerializeToUtf8Bytes(entry.Variant == "original"
            ? new[] { requestedName, entry.MediaIdentifier, entry.FileName, entry.Sha256?.ToLowerInvariant() }
            : new[] { requestedName, entry.MediaIdentifier, entry.FileName, entry.Sha256?.ToLowerInvariant(), entry.Variant });
        return Convert.ToHexStringLower(SHA256.HashData(identity));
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

    private static RegularProfileFileIdentity? ReadRenamedStamp(string path, RegularProfileFileIdentity? staged)
    {
        if (staged is not { } before || RegularProfileFile.TryGetIdentity(path) is not { } after) return null;
        // A no-replace rename can legitimately advance ctime. The same file object,
        // length and mtime must still be present under the final name.
        return NamesSameLocalFile(before, after) && before.Size == after.Size
            && before.ModifiedSeconds == after.ModifiedSeconds && before.ModifiedNanoseconds == after.ModifiedNanoseconds
            ? after : null;
    }

    private sealed record FileDigest(long Length, string Sha256, byte[] Md5, byte[] Sha1)
    {
        internal RegularProfileFileIdentity? Identity { get; init; }
        internal RegularProfileFileIdentity? ReceiptIdentity { get; init; }
    }
    private sealed record FileStamp(long Length, DateTime LastWriteTimeUtc, DateTime CreationTimeUtc);
    private sealed record ManifestEntryFingerprint(string MediaIdentifier, string Variant, string SourceUrl, string FileName,
        long Length, string Sha256, string Md5, string? ExpectedMd5, string? OriginalFileName, string? Sha1);
    private sealed record VerificationFingerprint(string ActualPath, FileStamp Stamp, long? ExpectedSize,
        string? ExpectedMd5, string? ExpectedSha256, string? ExpectedSha1, ManifestEntryFingerprint ManifestEntry);
    private sealed record VerifiedFile(VerificationFingerprint Fingerprint, FileDigest Digest, long VerifiedAtTimestamp);
}
