using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.FolderSources;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Desktop;

/// <summary>Session-only observation, not a verification receipt or a repair policy.</summary>
internal sealed class MediaInventorySweep(string profile, Action<string, string> warn)
{
    internal sealed record Original(string Directory, string? Name, string AssetId, string? Path,
        string? MediaId, string Variant, VerifiedOriginalStamp? Receipt = null, LocalOriginalReceipt? LocalReceipt = null);

    private readonly record struct Key(string Directory, string AssetId);
    private readonly record struct Metadata(RegularProfileFileIdentity? File, RegularProfileFileIdentity? Manifest);
    private sealed record Observation(string Path, Metadata Metadata, DateTimeOffset CheckedAt,
        Metadata Receipt, DateTimeOffset SampledAt, string? Failure = null);
    private sealed record PassManifestCache(string Directory, string DirectoryToken,
        RegularProfileFileIdentity ManifestFile, MediaAssetSnapshot Manifest);
    private static readonly TimeSpan MinimumSampleInterval = TimeSpan.FromHours(6);
    private readonly Dictionary<Key, Observation> _observations = new();
    private readonly Queue<Key> _order = new();
    private PassManifestCache? _passManifest;
    private long _manifestReads;
    private const int MaximumObservations = 65_536;

    /// <summary>Total manifest disk reads performed by this sweep (diagnostics, tests).</summary>
    internal long ManifestReads => Interlocked.Read(ref _manifestReads);

    /// <summary>Drops the short-lived 1-directory pass cache so no manifest stays resident between sweeps.</summary>
    internal void ClearPassCache() => _passManifest = null;

    // Returns true if this item spent the pass's one full-verification slot. A missing file is
    // diagnosed through the same lane; a vanished/offline volume is filtered by the caller.
    internal async Task<bool> ObserveAsync(Original original, Func<bool> allowed, Func<bool> periodicAllowed,
        bool verificationSlot, TimeSpan period, DateTimeOffset now, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!allowed()) return false;
        Key key = new(original.Directory, original.AssetId);
        _observations.TryGetValue(key, out Observation? previous);
        string? path = original.Path ?? original.Receipt?.OriginalPath ?? previous?.Path;
        if (previous != null && path != null && SamePath(previous.Path, path)
            && now >= previous.SampledAt && now - previous.SampledAt < MinimumSampleInterval) return false;
        bool attempted = false;
        try
        {
            if (path == null)
            {
                var (asset, _) = await ResolveAsync(original, usePassCache: true, token).ConfigureAwait(false);
                path = asset?.Path;
                if (path == null || !allowed()) return false;
            }
            if (LegacyTrashMediaAccess.IsReserved(profile, path) || !TrySample(path, out var observed)) return false;

            Metadata receipt = original.Receipt is { } verified && SamePath(verified.OriginalPath, path)
                ? new(ObservableIdentity(verified.File), ObservableIdentity(verified.Manifest))
                : original.LocalReceipt is { } local && local.Name == Path.GetFileName(path)
                    ? new(ObservableIdentity(local.FileIdentity), null) : previous?.Receipt ?? default;
            // A newly issued receipt supersedes the in-memory sample. New, receiptless links are
            // deliberately baselined without hashing, even if their watcher is already running.
            bool sameReceipt = previous != null && previous.Receipt == receipt && SamePath(previous.Path, path);
            DateTimeOffset checkedAt = sameReceipt ? previous!.CheckedAt : now;
            // A directory manifest changes whenever any sibling is published. That alone is not
            // evidence that this original changed. Use the manifest stamp only to fence a byte check.
            bool changed = sameReceipt ? previous!.Metadata.File != observed.File
                : receipt.File != null && receipt.File != observed.File;
            bool due = sameReceipt && now - checkedAt >= period;
            if (!changed && (!due || !periodicAllowed()))
            {
                Remember(key, new(path, observed, checkedAt, receipt, now, sameReceipt ? previous!.Failure : null));
                return false;
            }
            if (!verificationSlot || !allowed()) return false;

            bool CanVerify() => (changed || periodicAllowed()) && allowed();
            attempted = true;
            var (resolved, directory) = await ResolveAsync(original, usePassCache: false, token).ConfigureAwait(false);
            if (!CanVerify()) return true;
            if (resolved == null || !SamePath(resolved.Path, path))
            {
                // A saved identity without a corresponding manifest asset is not proof about any file's bytes.
                const string unavailable = "committed media manifest entry unavailable";
                if (changed || previous?.Failure != unavailable) warn(path, unavailable);
                Remember(key, new(path, observed, now, receipt, now, unavailable));
                return true;
            }
            if (!TrySample(path, out var current) || current != observed) return true;
            string? failure = null;
            if (observed.File == null) failure = "recorded original missing";
            else
            {
                failure = await CheckBytesAsync(resolved, directory, CanVerify, token).ConfigureAwait(false);
                if (failure == Deferred || !CanVerify() || !TrySample(path, out current) || current != observed) return true;
            }
            token.ThrowIfCancellationRequested();
            if (!LegacyTrashMediaAccess.IsReserved(profile, path) && CanVerify())
            {
                if (failure != null && (changed || previous?.Failure != failure)) warn(path, failure);
                Remember(key, new(path, observed, now, receipt, now, failure));
            }
            return true;
        }
        catch (Exception error) when (ArchiveLocalFileCheck.IsReadFailure(error))
        {
            // Unreadable/disconnected/actively written is not a checksum mismatch. Retry on a later pass.
            return attempted;
        }
    }

    // Compare only fields available to the metadata sampler. A receipt may additionally carry
    // a platform-specific version proof; this comparison never validates or refreshes it.
    private static RegularProfileFileIdentity ObservableIdentity(RegularProfileFileIdentity identity) =>
        new(identity.Device, identity.Inode, identity.Size, identity.ModifiedSeconds,
            identity.ModifiedNanoseconds, identity.ChangedSeconds, identity.ChangedNanoseconds, identity.InodeHigh);

    private static bool SamePath(string first, string second) => ProfileSnapshot.PathComparer.Equals(first, second);

    private void Remember(Key key, Observation value)
    {
        if (!_observations.ContainsKey(key))
        {
            if (_observations.Count == MaximumObservations) _observations.Remove(_order.Dequeue());
            _order.Enqueue(key);
        }
        _observations[key] = value;
    }

    private static bool TrySample(string path, out Metadata sample)
    {
        sample = default;
        if (!TryFileIdentity(path, out var file)) return false;
        string directory = Path.GetDirectoryName(path)!;
        if (!TryManifestIdentity(directory, out var manifest)) return false;
        sample = new(file, manifest);
        return true;
    }

    private static bool TryManifestIdentity(string directory, out RegularProfileFileIdentity? manifest)
    {
        if (!TryFileIdentity(Path.Combine(directory, MediaStore.ManifestFileName), out manifest)) return false;
        if (manifest == null && !TryFileIdentity(Path.Combine(directory, MediaStore.LegacyManifestFileName), out manifest)) return false;
        return true;
    }

    private static bool TryFileIdentity(string path, out RegularProfileFileIdentity? file)
    {
        file = null;
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0
                || FolderSourceEntries.NeedsRecall(attributes)) return false;
            file = RegularProfileFile.TryGetIdentity(path);
            return file != null;
        }
        catch (FileNotFoundException) { return true; }
    }

    private async Task<(MediaAssetReference? Asset, ProfileDirectoryIdentity Directory)> ResolveAsync(
        Original original, bool usePassCache, CancellationToken token)
    {
        var identity = ProfileDirectoryIdentity.Capture(original.Directory);
        string directoryToken = identity.RelocationToken;
        MediaAssetSnapshot? manifest = null;
        if (usePassCache && _passManifest is { } cached && SamePath(cached.Directory, original.Directory)
            && cached.DirectoryToken == directoryToken
            && TryManifestIdentity(original.Directory, out var currentManifest)
            && currentManifest != null && currentManifest == cached.ManifestFile)
        {
            manifest = cached.Manifest;
        }
        if (manifest == null)
        {
            using var root = identity.OpenMatchingDirectory(original.Directory);
            RegularProfileFileIdentity? beforeManifest = null;
            bool sampledBefore = usePassCache && TryManifestIdentity(original.Directory, out beforeManifest)
                && beforeManifest != null;
            manifest = await MediaAssetReader.OpenInDirectoryAsync(original.Directory, root, token, allowRecall: false).ConfigureAwait(false);
            Interlocked.Increment(ref _manifestReads);
            if (sampledBefore && TryManifestIdentity(original.Directory, out var afterManifest)
                && afterManifest == beforeManifest)
            {
                _passManifest = new(original.Directory, directoryToken, beforeManifest!.Value, manifest);
            }
            else if (_passManifest is { } stale && SamePath(stale.Directory, original.Directory))
            {
                _passManifest = null;
            }
        }
        var asset = manifest.FindById(original.AssetId);
        return (asset != null && asset.Variant == original.Variant
            && (original.Name == null || asset.RequestedFileName == original.Name)
            && (original.MediaId == null || asset.MediaIdentifier == original.MediaId) ? asset : null, identity);
    }

    private const string Deferred = "deferred";

    private static async Task<string?> CheckBytesAsync(MediaAssetReference asset, ProfileDirectoryIdentity directory,
        Func<bool> allowed, CancellationToken token)
    {
        using var root = directory.OpenMatchingDirectory(Path.GetDirectoryName(asset.Path)!);
        if (!allowed()) return Deferred;
        await using var file = RegularProfileFile.OpenReadRelative(root, Path.GetFileName(asset.Path), allowRecall: false);
        var before = RegularProfileFile.TryGetIdentity(file);
        if (before == null) return Deferred;
        bool matches = file.Length == asset.Length;
        if (matches)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
            try
            {
                int untilPolicyCheck = 0;
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    if (untilPolicyCheck <= 0)
                    {
                        if (!allowed()) return Deferred;
                        untilPolicyCheck = 4 * 1024 * 1024;
                    }
                    int read = await file.ReadAsync(buffer.AsMemory(0, 128 * 1024), token).ConfigureAwait(false);
                    if (read == 0) break;
                    hash.AppendData(buffer, 0, read);
                    untilPolicyCheck -= read;
                }
                matches = string.Equals(Convert.ToHexString(hash.GetHashAndReset()), asset.Sha256, StringComparison.OrdinalIgnoreCase);
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        }
        if (RegularProfileFile.TryGetIdentity(file) != before || RegularProfileFile.TryGetIdentity(asset.Path) != before)
            return Deferred;
        return matches ? null : "recorded original changed length or checksum";
    }
}
