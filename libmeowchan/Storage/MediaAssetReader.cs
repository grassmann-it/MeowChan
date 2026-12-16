using System;
using System.Buffers;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using MeowChan.Http;
using MeowChan.Persistence;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Storage;

public enum MediaManifestStatus { Missing, Available, Corrupt }

/// <summary>
/// One manifest-published asset. Path is the actual published file, including any conflict suffix.
/// Length and Sha256 describe its bytes at commit time; use OpenVerifiedReadAsync before consuming it.
/// IsCurrent is the last committed stand for RequestedFileName in this manifest view, not the latest
/// observed post or a live pointer. The current store records originals.
/// </summary>
public sealed record MediaAssetReference(string AssetId, string MediaIdentifier, string Variant,
    string RequestedFileName, string Path, long Length, string Sha256, string SourceUrl,
    string? OriginalFileName, bool IsCurrent)
{
    internal string PreviewFileName => PreviewOnly ? Path : OriginalFileName ?? Path;

    /// <summary>The checksum of the published bytes; permits matching a captured provider attachment.</summary>
    public string Md5 { get; init; } = string.Empty;
    public string? Sha1 { get; init; }
    /// <summary>True when this asset is a clearly marked preview-only fallback thumbnail, never an original.</summary>
    internal bool PreviewOnly { get; init; }
    /// <summary>Newline-delimited original attachment revision keys this preview fallback stands in for.</summary>
    internal string? PreviewForRevisionKeys { get; init; }
}

/// <summary>
/// An immutable manifest view independent of providers, watches and the profile writer.
/// Later media commits do not change its pages, current flags or asset references.
/// </summary>
public sealed class MediaAssetSnapshot
{
    private MediaAssetReference[] _assets;
    internal string? ProfileDirectory { get; private set; }
    internal bool HasReservedAssets { get; private set; }
    // A folder-source item has one real file outside its virtual manifest directory.
    internal string OriginalDirectory => _assets.Length == 0 ? Directory : Path.GetDirectoryName(_assets[0].Path)!;
    private Dictionary<string, MediaAssetReference> _byId;
    private readonly IReadOnlyDictionary<string, MediaAttachmentBinding> _attachmentBindings;

    internal MediaAssetSnapshot(string directory, MediaManifestStatus status, int? manifestVersion,
        string? generation, IEnumerable<MediaAssetReference> assets, string? warning = null,
        IReadOnlyDictionary<string, MediaAttachmentBinding>? attachmentBindings = null,
        IEnumerable<MediaOriginalEvidence>? originalEvidence = null,
        IEnumerable<MediaDerivedRepresentation>? derivedRepresentations = null,
        IEnumerable<MediaSupersession>? supersedes = null)
    {
        Directory = directory;
        Status = status;
        ManifestVersion = manifestVersion;
        Generation = generation;
        Warning = warning;
        OriginalEvidence = originalEvidence?.ToImmutableArray() ?? ImmutableArray<MediaOriginalEvidence>.Empty;
        DerivedRepresentations = derivedRepresentations?.ToImmutableArray() ?? ImmutableArray<MediaDerivedRepresentation>.Empty;
        Supersedes = supersedes?.ToImmutableArray() ?? ImmutableArray<MediaSupersession>.Empty;
        _assets = assets.OrderBy(asset => asset.MediaIdentifier, StringComparer.Ordinal)
            .ThenBy(asset => asset.RequestedFileName, StringComparer.Ordinal)
            .ThenBy(asset => asset.AssetId, StringComparer.Ordinal).ToArray();
        _byId = _assets.ToDictionary(asset => asset.AssetId, StringComparer.Ordinal);
        _attachmentBindings = new ReadOnlyDictionary<string, MediaAttachmentBinding>(attachmentBindings == null
            ? new Dictionary<string, MediaAttachmentBinding>(StringComparer.Ordinal)
            : attachmentBindings.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));
    }

    // Metadata-only inventory and mutation proofs retain all declared assets. Presentation also omits
    // reserved originals. Both profile-aware views consult the current journal before handing out bytes.
    internal MediaAssetSnapshot ForProfile(string? profileDirectory, IReadOnlySet<string>? reserved = null)
    {
        if (profileDirectory == null) return this;
        var view = (MediaAssetSnapshot)MemberwiseClone();
        view.ProfileDirectory = profileDirectory;
        if (reserved is { Count: > 0 } && _assets.Any(asset => reserved.Contains(asset.Path)))
        {
            view.HasReservedAssets = true;
            view._assets = _assets.Where(asset => !reserved.Contains(asset.Path)).ToArray();
            view._byId = view._assets.ToDictionary(asset => asset.AssetId, StringComparer.Ordinal);
        }
        return view;
    }

    internal void RequireReadableOriginal(string path) =>
        LegacyTrashMediaAccess.RequireAvailable(ProfileDirectory, path);

    /// <summary>
    /// A rough upper estimate of the managed memory this view keeps alive (records, strings, dictionaries), used
    /// to budget caches of views. It grows with every asset, binding and evidence entry.
    /// </summary>
    internal long EstimatedBytes => 1024 + 768L * (_assets.Length + _attachmentBindings.Count
        + OriginalEvidence.Length + DerivedRepresentations.Length + Supersedes.Length);

    public string Directory { get; }
    public MediaManifestStatus Status { get; }
    public int? ManifestVersion { get; }
    /// <summary>SHA-256 of the exact manifest bytes read, or null when no valid manifest was loaded.</summary>
    public string? Generation { get; }
    internal (string Name, RegularProfileFileIdentity? Identity)? PhysicalManifest { get; init; }
    public string? Warning { get; }
    internal ImmutableArray<MediaOriginalEvidence> OriginalEvidence { get; }
    internal ImmutableArray<MediaDerivedRepresentation> DerivedRepresentations { get; }
    /// <summary>Bindings of this root that replace older roots' bindings for the same key (promote roots only).</summary>
    internal ImmutableArray<MediaSupersession> Supersedes { get; }

    // Value equality covers the entire exact semantic member, not only its digest or filename.
    // Internal inventory intentionally stays outside the Original asset and resolver API.
    internal Task<Stream> OpenVerifiedDerivedReadAsync(MediaDerivedRepresentation member,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(member);
        if (Status != MediaManifestStatus.Available || !DerivedRepresentations.Contains(member))
            throw new ArgumentException("The representation does not belong to this manifest snapshot.", nameof(member));
        return MediaStore.OpenVerifiedDerivedFileAsync(Directory, member, cancellationToken);
    }

    public int Count => _assets.Length;
    public IReadOnlyDictionary<string, MediaAttachmentBinding> AttachmentBindings => _attachmentBindings;

    public MediaAttachmentBinding? FindAttachmentBinding(string revisionKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(revisionKey);
        return _attachmentBindings.GetValueOrDefault(revisionKey);
    }

    /// <summary>Returns at most 500 references from this same immutable view. No filesystem work occurs.</summary>
    public IReadOnlyList<MediaAssetReference> GetPage(int offset = 0, int limit = 100)
    {
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        if (limit < 1 || limit > 500) throw new ArgumentOutOfRangeException(nameof(limit));
        if (offset >= _assets.Length) return Array.Empty<MediaAssetReference>();
        int count = Math.Min(limit, _assets.Length - offset);
        MediaAssetReference[] page = new MediaAssetReference[count];
        Array.Copy(_assets, offset, page, 0, count);
        return Array.AsReadOnly(page);
    }

    public MediaAssetReference? FindById(string assetId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assetId);
        return _byId.GetValueOrDefault(assetId);
    }

    /// <summary>
    /// Opens an asset belonging to this view, verifies its length and complete SHA-256, and returns
    /// that same handle positioned at zero. The caller disposes the stream. Missing/modified assets
    /// fail without repair or network access; external programs ignoring file sharing remain outside
    /// the store's coordination contract. Symlink files are not followed.
    /// </summary>
    public Task<Stream> OpenVerifiedReadAsync(string assetId, CancellationToken cancellationToken = default) =>
        OpenVerifiedReadCoreAsync(assetId, null, cancellationToken);

    internal Task<Stream> OpenVerifiedReadGuardedAsync(string assetId, Func<Func<FileStream>, FileStream>? guardedOpen,
        CancellationToken token) => OpenVerifiedReadCoreAsync(assetId, null, token, guardedOpen: guardedOpen);

    internal Task<Stream> OpenVerifiedReadInDirectoryAsync(string assetId, ProfileDirectoryIdentity identity,
        CancellationToken token) => OpenVerifiedReadCoreAsync(assetId, null, token, identity);

    internal Task<Stream> OpenVerifiedReadObservedAsync(string assetId, Action<string>? hashed, CancellationToken token) =>
        OpenVerifiedReadCoreAsync(assetId, null, token, hashed: hashed);

    /// <summary>
    /// Like <see cref="OpenVerifiedReadAsync"/>, but a file that <paramref name="memo"/> remembers as fully verified with the same file identity
    /// (inode or file id, length, last write and status-change time) is not hashed again. For derived previews only; opening a file for the user keeps the full check.
    /// </summary>
    internal Task<Stream> OpenSessionVerifiedReadAsync(string assetId, VerifiedFileMemo? memo, CancellationToken cancellationToken = default) =>
        OpenVerifiedReadCoreAsync(assetId, memo, cancellationToken);

    internal Task<(FileStream Stream, bool Remembered)> OpenVerifiedAnimationProbeAsync(string assetId, VerifiedFileMemo memo,
        CancellationToken token) => OpenVerifiedReadCoreWithProofAsync(assetId, memo, token);

    internal Task<Stream> OpenSessionVerifiedReadAsync(string assetId, VerifiedFileMemo? memo,
        Func<bool>? allowsOpen, CancellationToken token) =>
        OpenVerifiedReadCoreAsync(assetId, memo, token, allowsOpen: allowsOpen);

    internal Task<Stream> OpenSessionVerifiedReadAsync(string assetId, VerifiedFileMemo memo,
        Func<int, CancellationToken, Task> reserveRead, Func<Func<FileStream>, FileStream> guardedOpen, CancellationToken token) =>
        OpenVerifiedReadCoreAsync(assetId, memo, token, reserveRead: reserveRead, guardedOpen: guardedOpen);

    internal async Task<Stream> OpenBufferedVerifiedReadAsync(string assetId, long maximumBytes, CancellationToken token,
        VerifiedFileMemo? memo = null)
    {
        var buffered = new PooledMediaSource();
        try
        {
            await using (await OpenVerifiedReadCoreAsync(assetId, memo, token, buffered: buffered, maximumBytes: maximumBytes)
                .ConfigureAwait(false)) { }
            return buffered;
        }
        catch
        {
            buffered.Dispose();
            throw;
        }
    }

    internal readonly record struct PreloadVerifiedRead(Stream Source, bool IsBuffered);

    /// <summary>
    /// Opens a preload source under the same verification fence as a normal read. A remembered stable handle is enough when the caller only
    /// needs to reuse a decoded cache entry; otherwise the exact bytes are buffered once, without hashing again on a remembered handle.
    /// </summary>
    internal async Task<PreloadVerifiedRead> OpenPreloadVerifiedReadAsync(string assetId, long maximumBytes,
        VerifiedFileMemo memo, bool requireBuffered, CancellationToken token)
    {
        var buffered = new PooledMediaSource();
        FileStream? opened = null;
        try
        {
            var proof = await OpenVerifiedReadCoreWithProofAsync(assetId, memo, token, buffered: buffered,
                maximumBytes: maximumBytes, allowRememberedHandle: !requireBuffered).ConfigureAwait(false);
            opened = proof.Stream;
            if (proof.Remembered && !requireBuffered)
            {
                buffered.Dispose();
                return new(opened, IsBuffered: false);
            }
            await opened.DisposeAsync().ConfigureAwait(false);
            opened = null;
            return new(buffered, IsBuffered: true);
        }
        catch
        {
            buffered.Dispose();
            opened?.Dispose();
            throw;
        }
    }

    private async Task<Stream> OpenVerifiedReadCoreAsync(string assetId, VerifiedFileMemo? memo,
        CancellationToken cancellationToken, ProfileDirectoryIdentity? directoryIdentity = null, Action<string>? hashed = null,
        Func<int, CancellationToken, Task>? reserveRead = null, Func<Func<FileStream>, FileStream>? guardedOpen = null,
        PooledMediaSource? buffered = null, long maximumBytes = 0, Func<bool>? allowsOpen = null) =>
        (await OpenVerifiedReadCoreWithProofAsync(assetId, memo, cancellationToken, directoryIdentity, hashed,
            reserveRead, guardedOpen, buffered, maximumBytes, allowsOpen: allowsOpen).ConfigureAwait(false)).Stream;

    private async Task<(FileStream Stream, bool Remembered)> OpenVerifiedReadCoreWithProofAsync(string assetId, VerifiedFileMemo? memo,
        CancellationToken cancellationToken, ProfileDirectoryIdentity? directoryIdentity = null, Action<string>? hashed = null,
        Func<int, CancellationToken, Task>? reserveRead = null, Func<Func<FileStream>, FileStream>? guardedOpen = null,
        PooledMediaSource? buffered = null, long maximumBytes = 0, bool allowRememberedHandle = false, Func<bool>? allowsOpen = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        FileStream? ownedStream = null;
        FileStream verifiedStream;
        bool remembered = false;
        try
        {
            using (Diagnostics.PerformanceDiagnostics.Measure("media.original.verify", asset: assetId))
            {
                MediaAssetReference asset = FindById(assetId)
                    ?? throw new ArgumentException("The asset does not belong to this manifest snapshot.", nameof(assetId));
                if (buffered != null && (asset.Length < 0 || asset.Length > maximumBytes))
                    throw new InvalidDataException();
                RequireReadableOriginal(asset.Path);
                if (directoryIdentity == null && (File.GetAttributes(asset.Path) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("A recorded media asset must not be a symbolic link.");
                cancellationToken.ThrowIfCancellationRequested();
                if (allowsOpen?.Invoke() == false)
                    throw new UnauthorizedAccessException("The media occurrence is no longer authorized.");
#pragma warning disable CA2000 // The finally closes the handle until successful verification transfers it to the caller.
                ownedStream = OpenAssetForVerification(asset.Path, directoryIdentity, reserveRead != null, buffered != null, guardedOpen);
#pragma warning restore CA2000
                remembered = await VerifyOpenAssetAsync(asset, ownedStream, memo, directoryIdentity, reserveRead, buffered, hashed,
                    allowRememberedHandle, cancellationToken)
                    .ConfigureAwait(false);
                verifiedStream = ownedStream;
            }
            ownedStream = null; // The caller owns the stream only once verification and its scope have completed.
        }
        finally
        {
            ownedStream?.Dispose();
        }
        return (verifiedStream, remembered);
    }

    private FileStream OpenAssetForVerification(string path, ProfileDirectoryIdentity? directoryIdentity, bool relative,
        bool buffered, Func<Func<FileStream>, FileStream>? guardedOpen)
    {
        if (relative)
        {
            using var parent = ProfileDirectoryIdentity.OpenDirectory(Path.GetDirectoryName(path)!);
            return guardedOpen!(() => RegularProfileFile.OpenReadRelative(parent, Path.GetFileName(path),
                allowRecall: false, bufferSize: 1));
        }
        if (guardedOpen != null)
            return guardedOpen(() => OpenAssetStream(path, directoryIdentity, buffered));

#pragma warning disable CA2000 // The returned handle is owned by OpenVerifiedReadCoreAsync and passed on only after verification.
        return OpenAssetStream(path, directoryIdentity, buffered);
#pragma warning restore CA2000
    }

    private async Task<bool> VerifyOpenAssetAsync(MediaAssetReference asset, FileStream stream, VerifiedFileMemo? memo,
        ProfileDirectoryIdentity? directoryIdentity, Func<int, CancellationToken, Task>? reserveRead,
        PooledMediaSource? buffered, Action<string>? hashed, bool allowRememberedHandle, CancellationToken cancellationToken)
    {
        // The identity is read before the bytes and again after them: a file that changes while it is hashed is not remembered, and a file
        // whose identity cannot be read (null) never counts as verified. On Windows a path identity is not a safe cache fence for rapid
        // same-size rewrites (the filesystem can expose the old change time while the writer's handle is still open), so there the
        // memo only uses the identity of this very handle (P-041): volume serial number and file id read from a handle that denies
        // write sharing. Its open proves that no writer handle exists, and none can appear while it is held; the path must still name
        // that handle. Without such an identity (another file system, refused query) the file is hashed as before.
        bool windows = OperatingSystem.IsWindows();
        bool useIdentityMemo = memo != null && (!windows || directoryIdentity == null);
        RegularProfileFileIdentity? identity = null;
        long? changeSequence = null;
        if (useIdentityMemo)
        {
            if (!windows) identity = RegularProfileFile.TryGetIdentity(stream);
            else if (RegularProfileFile.TryGetStableWindowsHandleIdentity(stream, deniesWriters: true) is { } stable)
                (identity, changeSequence) = (stable.Identity, stable.ChangeSequence);
        }
        RequireReadableOriginal(asset.Path);
        if (stream.Length != asset.Length)
            throw new InvalidDataException("The recorded media asset has changed length.");
        // The identity is confirmed once more after the open, so a file swapped in between is hashed like any other.
        bool remembered = useIdentityMemo && memo!.IsVerified(asset.Path, identity, asset.Sha256, changeSequence)
            && RegularProfileFile.TryGetIdentity(asset.Path) == identity;
        if (remembered)
        {
            if (buffered != null && !allowRememberedHandle)
            {
                await buffered.LoadAsync(stream, asset.Length, cancellationToken).ConfigureAwait(false);
                if (RegularProfileFile.TryGetIdentity(stream) != identity || RegularProfileFile.TryGetIdentity(asset.Path) != identity)
                    throw new IOException("The recorded media file changed while it was being opened.");
            }
            Diagnostics.PerformanceDiagnostics.Record("media.original.verify", "remembered", asset: asset.AssetId, value: asset.Length);
        }
        else
        {
            using var budgeted = reserveRead == null ? null : new BudgetedMediaReadStream(stream, reserveRead, cancellationToken,
                lane: MediaReadLane.FolderAndPhotoHash);
            byte[] digest = buffered != null
                ? await buffered.LoadAndHashAsync(stream, asset.Length, cancellationToken).ConfigureAwait(false)
                : await HashAssetAsync(asset.Path, budgeted ?? (Stream)stream, cancellationToken, hashed).ConfigureAwait(false);
            if (!string.Equals(Convert.ToHexString(digest), asset.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The recorded media asset no longer matches its committed checksum.");
            cancellationToken.ThrowIfCancellationRequested();
            if (useIdentityMemo && identity is { } before && before.Size == asset.Length
                && RegularProfileFile.TryGetIdentity(stream) == before && RegularProfileFile.TryGetIdentity(asset.Path) == before)
                memo!.Remember(asset.Path, before, asset.Sha256, changeSequence);
            if (buffered == null) stream.Position = 0;
            Diagnostics.PerformanceDiagnostics.Record("media.original.verify", "verified", asset: asset.AssetId, value: asset.Length);
        }
        RequireReadableOriginal(asset.Path);
        // A park and restore may both finish while bytes are being verified. The handle must
        // still name the restored original, including when a displaced file had identical bytes.
        if (ProfileDirectory != null && RegularProfileFile.TryGetIdentity(stream) is { } opened
            && RegularProfileFile.TryGetIdentity(asset.Path) != opened)
            throw new IOException("The recorded media file changed while it was being opened.");
        return remembered;
    }

    internal static async Task<byte[]> HashAssetAsync(string path, Stream stream, CancellationToken token, Action<string>? hashed)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var meter = new AssetReadMeter(stream);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            int read;
            while ((read = await meter.ReadAsync(buffer.AsMemory(0, 64 * 1024), token).ConfigureAwait(false)) != 0)
                hash.AppendData(buffer, 0, read);
            token.ThrowIfCancellationRequested();
            byte[] digest = hash.GetHashAndReset();
            hashed?.Invoke(path);
            return digest;
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    internal readonly struct AssetReadMeter(Stream stream, MediaReadLane lane = MediaReadLane.OriginalSha)
    {
        private readonly SourceCounters? _counters = stream is FileStream ? TransferMeter.For(TransferMeter.LocalKey) : null;
        private readonly Downloader.BandwidthLimiter? _limit = stream is FileStream ? IntegrityReadMeter.ReadLimit : null;

        internal async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token)
        {
            int read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (_counters != null)
            {
                Interlocked.Add(ref _counters.DiskRead, read);
                IntegrityReadMeter.Add(read, lane);
            }
            if (read > 0 && _limit != null) await _limit.ThrottleAsync(read, token).ConfigureAwait(false);
            return read;
        }
    }

    private FileStream OpenAssetStream(string path, ProfileDirectoryIdentity? directoryIdentity, bool buffered)
    {
        if (directoryIdentity != null) return directoryIdentity.OpenRegularFile(Directory, Path.GetFileName(path));
        if (ProfileDirectory != null || buffered) return RegularProfileFile.OpenRead(path);
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
    }
}

/// <summary>Reads only manifest-declared assets. It never creates directories, locks, imports or repairs files.</summary>
public static class MediaAssetReader
{
    /// <summary>
    /// Reads one complete manifest of at most 32 MiB. Version 1 is projected without rewriting it.
    /// Missing/corrupt manifests are explicit states; unsupported versions and IO failures throw.
    /// Unknown files, including pre-existing conflict files, are not assigned to any media identity.
    /// </summary>
    public static Task<MediaAssetSnapshot> OpenAsync(string threadDirectory, CancellationToken cancellationToken = default) =>
        Open(threadDirectory, preview: false, cancellationToken);

    internal static Task<MediaAssetSnapshot> OpenBudgetedAsync(string directory, CancellationToken token) =>
        Open(directory, preview: false, token, throttle: true);

    internal static async Task<MediaAssetSnapshot> OpenAsync(string directory, string? profileDirectory,
        CancellationToken token, bool presentation = true, bool throttle = false)
    {
        MediaAssetSnapshot snapshot = await Open(directory, preview: false, token, throttle).ConfigureAwait(false);
        var reserved = presentation && profileDirectory != null
            ? LegacyTrashService.ReadReservedPaths(profileDirectory, snapshot.OriginalDirectory) : null;
        return snapshot.ForProfile(profileDirectory, reserved);
    }

    // The exclusive export fallback is evidence about physical files, never a virtual provider.
    internal static Task<MediaAssetSnapshot> OpenInDirectoryAsync(string threadDirectory, SafeFileHandle directory,
        CancellationToken token, bool allowRecall = true, bool includeLegacy = true,
        Action<string, RegularProfileFileIdentity>? onManifestRead = null, bool throttle = false) =>
        MediaStore.ReadAssetSnapshotAsync(Path.GetFullPath(threadDirectory), token, directory, allowRecall, includeLegacy, onManifestRead,
            throttle: throttle);

    /// <summary>
    /// <see cref="OpenAsync(string, CancellationToken)"/> for a preview (media tiles, the sound check): a folder source file whose bytes were not read yet is
    /// missing here instead of being read in full to learn its identity, so scrolling past a folder of videos reads none of them.
    /// Every other manifest reads exactly as with <see cref="OpenAsync(string, CancellationToken)"/>.
    /// </summary>
    internal static Task<MediaAssetSnapshot> OpenForPreviewAsync(string threadDirectory, CancellationToken cancellationToken = default) =>
        Open(threadDirectory, preview: true, cancellationToken);

    internal static Task<MediaAssetSnapshot> OpenForBudgetedPreviewAsync(string directory, CancellationToken token) =>
        Open(directory, preview: true, token, throttle: true);

    internal static async Task<MediaAssetSnapshot> OpenLocalForPhotoHashAsync(string directory, string profile, CancellationToken token,
        Func<Func<FileStream>, FileStream> guardedOpen, bool includeReservations = true,
        Action<string, RegularProfileFileIdentity>? onManifestRead = null, Func<int, CancellationToken, Task>? chargeRead = null)
    {
        string full = Path.GetFullPath(directory);
        MediaAssetSnapshot snapshot;
        if (VirtualMediaManifests.TryOpen(full, token, out Task<MediaAssetSnapshot> virtualManifest, preview: true))
            snapshot = await virtualManifest.ConfigureAwait(false);
        else
        {
            token.ThrowIfCancellationRequested();
            if (!System.IO.Directory.Exists(full))
                return new(full, MediaManifestStatus.Missing, null, null, Array.Empty<MediaAssetReference>());
            using var root = ProfileDirectoryIdentity.OpenDirectory(full);
            snapshot = await MediaStore.ReadAssetSnapshotAsync(full, token, root, allowRecall: false,
                onManifestRead: onManifestRead, guardedOpen: guardedOpen, chargeRead: chargeRead).ConfigureAwait(false);
        }
        return snapshot.ForProfile(profile, includeReservations ? LegacyTrashService.ReadReservedPaths(profile, snapshot.OriginalDirectory) : null);
    }

    private static Task<MediaAssetSnapshot> Open(string threadDirectory, bool preview, CancellationToken cancellationToken, bool throttle = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(threadDirectory);
        string directory = Path.GetFullPath(threadDirectory);
        // A folder source item has no manifest file: its catalog answers (and nothing is read from or written to a folder).
        if (VirtualMediaManifests.TryOpen(directory, cancellationToken, out Task<MediaAssetSnapshot> virtualManifest, preview)) return virtualManifest;
        return MediaStore.ReadAssetSnapshotAsync(directory, cancellationToken, throttle: throttle);
    }
}

public sealed partial class MediaStore
{
    // The generation is the digest of the pinned, already parsed manifest. Recheck the
    // bytes directly when an operation only needs to reject a stale generation.
    internal static async Task<bool> IsAssetSnapshotCurrentAsync(string directory, SafeFileHandle root,
        string generation, CancellationToken token, bool allowRecall = true, bool throttle = false)
    {
        string current;
        try { current = await ReadManifestGenerationAsync(Path.Combine(directory, ManifestFileName), token, root, allowRecall, throttle).ConfigureAwait(false); }
        catch (FileNotFoundException)
        {
            try { current = await ReadManifestGenerationAsync(Path.Combine(directory, LegacyManifestFileName), token, root, allowRecall, throttle).ConfigureAwait(false); }
            catch (FileNotFoundException) { return false; }
        }
        return string.Equals(current, generation, StringComparison.OrdinalIgnoreCase);
    }

    internal static async Task<MediaAssetSnapshot> ReadAssetSnapshotAsync(string directory, CancellationToken cancellationToken,
        SafeFileHandle? root = null, bool allowRecall = true, bool includeLegacy = true,
        Action<string, RegularProfileFileIdentity>? onManifestRead = null, Func<Func<FileStream>, FileStream>? guardedOpen = null,
        bool throttle = false, Func<int, CancellationToken, Task>? chargeRead = null)
    {
        string fileName = ManifestFileName;
        ManifestRead read = await ReadManifestAsync(directory, fileName, cancellationToken, root, allowRecall,
            throttle: throttle, guardedOpen: guardedOpen, chargeRead: chargeRead).ConfigureAwait(false);
        if (read.Missing && includeLegacy)
        {
            fileName = LegacyManifestFileName;
            read = await ReadManifestAsync(directory, fileName, cancellationToken, root, allowRecall,
                throttle: throttle, guardedOpen: guardedOpen, chargeRead: chargeRead).ConfigureAwait(false);
        }
        if (read.Missing)
            return new MediaAssetSnapshot(directory, MediaManifestStatus.Missing, null, null,
                Array.Empty<MediaAssetReference>());
        if (read.Corrupt)
            return CorruptAssetSnapshot(directory);

        foreach (KeyValuePair<string, MediaManifestEntry> current in read.Manifest.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsValidAssetEntry(directory, current.Key, current.Value)) return CorruptAssetSnapshot(directory);
        }
        List<MediaAssetReference> assets = new List<MediaAssetReference>(read.Manifest.Assets.Count);
        foreach (KeyValuePair<string, MediaManifestAsset> pair in read.Manifest.Assets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            MediaManifestAsset? asset = pair.Value;
            if (asset == null || !IsValidAssetEntry(directory, asset.RequestedFileName, asset.Entry)
                || pair.Key != GetAssetId(asset.RequestedFileName, asset.Entry))
                return CorruptAssetSnapshot(directory);
            MediaManifestEntry entry = asset.Entry;
            // ReadManifestAsync projects each current entry into Assets with AddAsset, retaining
            // this exact object. Historical wire entries are independent, even for the same name.
            bool current = ReferenceEquals(entry, read.Manifest.Entries.GetValueOrDefault(asset.RequestedFileName));
            assets.Add(new MediaAssetReference(pair.Key, entry.MediaIdentifier, entry.Variant, asset.RequestedFileName,
                Path.Combine(directory, entry.FileName), entry.Length, entry.Sha256.ToLowerInvariant(),
                entry.SourceUrl, entry.OriginalFileName, current)
            {
                Md5 = entry.Md5,
                Sha1 = entry.Sha1,
                PreviewOnly = entry.PreviewOnly || ArchivePreviewMedia.IsPreviewVariant(entry.Variant),
                PreviewForRevisionKeys = entry.PreviewForRevisionKeys
            });
        }
        MediaAssetSnapshot snapshot = new(directory, MediaManifestStatus.Available, read.SourceVersion,
            read.Generation, assets, attachmentBindings: read.Manifest.AttachmentBindings,
            originalEvidence: read.Manifest.OriginalEvidence, derivedRepresentations: read.Manifest.DerivedRepresentations,
            supersedes: read.Manifest.Supersedes)
        {
            PhysicalManifest = (fileName, read.Identity)
        };
        try
        {
            foreach (var pair in read.Manifest.AttachmentBindings)
            {
                MediaIntegrityValidation.ValidateBinding(pair.Key, pair.Value);
                MediaAttachmentBinding binding = pair.Value;
                if (snapshot.FindById(binding.AssetId) is not { } asset
                    || !MediaAttachmentResolver.BindingMatchesAsset(binding, asset)) return CorruptAssetSnapshot(directory);
            }
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or FormatException or NullReferenceException)
        { return CorruptAssetSnapshot(directory); }
        if (read.Identity is { } identity) onManifestRead?.Invoke(fileName, identity);
        return snapshot;
    }

    private static MediaAssetSnapshot CorruptAssetSnapshot(string directory)
        => new MediaAssetSnapshot(directory, MediaManifestStatus.Corrupt, null, null,
            Array.Empty<MediaAssetReference>(), "The media manifest is invalid; no assets were inferred or repaired.");

    private static bool IsValidAssetEntry(string directory, string requestedName, MediaManifestEntry? entry)
    {
        if (!TryGetEntryPath(directory, requestedName, out _) || entry == null
            || !TryGetEntryPath(directory, entry.FileName, out _) || string.IsNullOrWhiteSpace(entry.MediaIdentifier) || string.IsNullOrWhiteSpace(entry.Variant)
            || (entry.PreviewOnly && entry.Variant == "original")
            || entry.Length < 0 || entry.Sha256 == null || entry.Sha256.Length != 64
            || !Uri.TryCreate(entry.SourceUrl, UriKind.Absolute, out _)) return false;
        try { MediaIntegrityValidation.ValidateSha1(entry.Sha1); }
        catch (InvalidDataException) { return false; }
        foreach (char character in entry.Sha256)
            if (!Uri.IsHexDigit(character)) return false;
        return true;
    }
}
