using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Gallery;

/// <summary>
/// A manifest view and, when it could be pinned, the identity of the manifest file whose bytes it was read from
/// (see <see cref="RegularProfileFile.TryGetIdentity(string)"/>): equal identity later means equal bytes, so the view and its
/// generation can be reused without reading and hashing the file again. Null identity: never reused by identity.
/// </summary>
internal sealed record MediaManifestRead(MediaAssetSnapshot Snapshot, RegularProfileFileIdentity? Identity,
    RegularProfileFileIdentity? FileIdentity = null);

/// <summary>
/// How many manifest views the media page keeps, and roughly how much memory they may hold
/// (<see cref="MediaAssetSnapshot.EstimatedBytes"/>). The least recently used views go first.
/// </summary>
internal readonly record struct MediaManifestBudget(int MaximumViews, long MaximumBytes)
{
    internal const int DefaultViews = 256;
    internal const long DefaultBytes = 64L * 1024 * 1024;
    internal static MediaManifestBudget Default => new(DefaultViews, DefaultBytes);

    /// <summary>A budget from a setting in MiB; out-of-range values fall back to the default.</summary>
    internal static MediaManifestBudget FromMebibytes(int mebibytes, int views = DefaultViews) =>
        new(views is >= 1 and <= 100_000 ? views : DefaultViews,
            mebibytes is >= 1 and <= 4096 ? mebibytes * 1024L * 1024 : DefaultBytes);
}

/// <summary>
/// The media page's manifest views, shared by thumbnails, the sound check and the index build. A view read in the
/// current round (since the last <see cref="Invalidate"/>) is returned as is, like the page always did. A view from an
/// earlier round is returned again only when its manifest file still has the identity it had while it was read; anything
/// else is read again. Only views the page itself asked for are kept: the index build looks views up but does not add
/// its own reads, so building over 200,000 files does not pin every manifest in memory. Kept views are bounded by a
/// <see cref="MediaManifestBudget"/>: beyond it the least recently used views are dropped and read again when needed.
/// Identity checks are only used for the real manifest reader; a custom opener (tests, fakes) gets the earlier "until the
/// next round" behavior and no identity at all. The real reader here is the preview reader
/// (<see cref="MediaAssetReader.OpenForPreviewAsync"/>): the page's tiles and sound check never read a folder source file in
/// full just to learn its identity (W3-02); the gallery and menu actions open manifests themselves.
/// </summary>
internal sealed class MediaManifestCache
{
    private readonly Func<string, CancellationToken, Task<MediaAssetSnapshot>> _open;
    private readonly bool _identity;
    private readonly bool _realReader;
    private readonly string? _profileDirectory;
    private Lazy<LegacyTrashReservations>? _reservations;

    internal LegacyTrashReservations? Reservations => _reservations?.Value;

    internal bool HasNoReservationsWithoutIo => _profileDirectory == null
        || _reservations is { IsValueCreated: true, Value.IsEmpty: true }
        || !File.Exists(Path.Combine(_profileDirectory, LegacyTrashStore.FileName));

    internal bool MayReuseDirectory(string? directory) => string.IsNullOrEmpty(directory)
        || _reservations?.Value.ContainsDirectory(directory) != true;

    internal async Task<MediaLibrarySnapshot> ForCachedDisplayAsync(MediaLibrarySnapshot cached, CancellationToken token)
    {
        if (_reservations?.Value.IsEmpty != false) return cached;
        Dictionary<string, MediaAssetSnapshot> refreshed = new(LegacyTrashReservations.Paths);
        foreach (string directory in cached.Entries.Select(entry => entry.Directory).OfType<string>()
            .Distinct(LegacyTrashReservations.Paths).Where(directory => !MayReuseDirectory(directory)))
        {
            token.ThrowIfCancellationRequested();
            // The manifest owns the exact on-disk leaf name. A cached caption can be the provider's original filename.
            refreshed.Add(directory, (await ReadAsync(directory, token).ConfigureAwait(false)).Snapshot);
        }
        if (refreshed.Count == 0) return cached;
        var visible = cached.Entries.Where(entry => entry.Directory is not { } dir
            || !refreshed.TryGetValue(dir, out var manifest)
            || (entry.AssetId is { } asset ? manifest.FindById(asset) != null
                : entry.Presence != MediaLibraryPresence.Present)).ToArray();
        return visible.Length == cached.Entries.Count ? cached
            : new(visible, cached.Threads, cached.Warnings, complete: false, cached.ProviderManifests, cached.ArchiveThreads);
    }


    internal MediaManifestCache NewRound(CancellationToken lifetime = default) =>
        new(_realReader ? null : _open, lifetime, _identity, _profileDirectory, _budget);

    private Lazy<LegacyTrashReservations>? NewReservations() =>
        _profileDirectory is not { } profile ? null : new(() => LegacyTrashStore.ReadReservations(profile));

    private readonly CancellationToken _lifetime;
    private readonly MediaManifestBudget _budget;
    private readonly Dictionary<string, Slot> _slots = new(StringComparer.Ordinal);
    // Most recently used first; every kept slot has exactly one node.
    private readonly LinkedList<string> _recency = new();
    private long _round;
    private long _keptBytes;
    private long _evictions;

    private sealed class Slot(long round, LinkedListNode<string> node)
    {
        // Set right after construction, under the cache lock, before anyone else can see the slot.
        internal Task<MediaManifestRead> Read { get; set; } = null!;
        internal long Round { get; } = round;
        internal LinkedListNode<string> Node { get; } = node;
        // Zero until the read completed; then its estimate, counted in _keptBytes while the slot is kept.
        internal long Bytes { get; set; }
    }

    /// <param name="open">Reads one manifest; null means the real (preview) reader with file identity checks.</param>
    /// <param name="lifetime">Ends the reads the cache keeps; a caller's own token only ends its wait.</param>
    /// <param name="identity">Whether file identities validate views; by default only for the real reader.</param>
    /// <param name="profileDirectory">The profile whose active and purged media names affect this projection.</param>
    /// <param name="budget">How many views, and how much estimated memory, stay kept (default: <see cref="MediaManifestBudget.Default"/>).</param>
    internal MediaManifestCache(Func<string, CancellationToken, Task<MediaAssetSnapshot>>? open = null, CancellationToken lifetime = default,
        bool? identity = null, string? profileDirectory = null, MediaManifestBudget? budget = null)
    {
        _budget = budget ?? MediaManifestBudget.Default;
        _realReader = open == null;
        _open = open ?? MediaAssetReader.OpenForPreviewAsync;
        _profileDirectory = profileDirectory;
        _reservations = NewReservations();
        _identity = identity ?? open == null;
        _lifetime = lifetime;
    }

    /// <summary>Whether this cache pins views to manifest file identities.</summary>
    internal bool UsesIdentity => _identity;

    /// <summary>Kept views, their estimated memory and how many were dropped for the budget (diagnostics and tests).</summary>
    internal (int Views, long Bytes, long Evictions) KeptForTests { get { lock (_slots) return (_slots.Count, _keptBytes, _evictions); } }

    /// <summary>Files may have changed: earlier views must prove their identity before they are used again.</summary>
    internal void Invalidate()
    {
        lock (_slots)
        {
            _round++;
            _reservations = NewReservations();
        }
    }

    /// <summary>
    /// Drops every kept view, for example while the media page is hidden in the tray. Kept views are derived from the
    /// manifests and are read again when needed; clearing the budget counter makes the next read start from zero.
    /// </summary>
    internal void Clear()
    {
        lock (_slots)
        {
            _slots.Clear();
            _recency.Clear();
            _keptBytes = 0;
            _round++;
            _reservations = NewReservations();
        }
    }

    /// <summary>
    /// The identity the manifest file has right now, or null when it cannot be pinned (missing, not a regular file, an
    /// unsupported platform, a custom opener). The legacy name counts only when the current name is absent.
    /// </summary>
    internal RegularProfileFileIdentity? Probe(string directory)
    {
        if (!_identity || string.IsNullOrWhiteSpace(directory)) return null;
        try
        {
            directory = Path.GetFullPath(directory);
            if (!MayReuseDirectory(directory)) return null;
            return ProbeFileIdentityFull(directory);
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException) { return null; }
    }

    internal RegularProfileFileIdentity? ProbeFileIdentity(string directory)
    {
        if (!_identity || string.IsNullOrWhiteSpace(directory)) return null;
        try
        {
            return ProbeFileIdentityFull(Path.GetFullPath(directory));
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException) { return null; }
    }

    private static RegularProfileFileIdentity? ProbeFileIdentityFull(string fullDirectory)
    {
        if (VirtualMediaManifests.OwnsDirectory(fullDirectory)) return null;
        string current = Path.Combine(fullDirectory, MediaStore.ManifestFileName);
        return RegularProfileFile.TryGetIdentity(current) ?? (IsMissing(current)
            ? RegularProfileFile.TryGetIdentity(Path.Combine(fullDirectory, MediaStore.LegacyManifestFileName)) : null);
    }

    internal bool AreManifestsMissing(string directory)
    {
        if (!_realReader || !_identity || string.IsNullOrWhiteSpace(directory)) return false;
        try
        {
            directory = Path.GetFullPath(directory);
            if (!MayReuseDirectory(directory) || VirtualMediaManifests.OwnsDirectory(directory)) return false;
            return IsMissing(Path.Combine(directory, MediaStore.ManifestFileName))
                && IsMissing(Path.Combine(directory, MediaStore.LegacyManifestFileName));
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException) { return false; }
    }

    private static bool IsMissing(string path)
    {
        try { _ = File.GetAttributes(path); return false; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return true; }
    }

    /// <summary>The page's own use (thumbnails, sound check, menus): kept until it is no longer valid.</summary>
    internal async Task<MediaAssetSnapshot> OpenAsync(string directory, CancellationToken cancellationToken = default) =>
        (await GetAsync(directory, keep: true, cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false)).Snapshot;

    /// <summary>A completed view from this round, without starting a read or probing the filesystem.</summary>
    internal MediaAssetSnapshot? TryGetCurrent(string directory)
    {
        lock (_slots)
        {
            if (!_slots.TryGetValue(directory, out Slot? slot) || slot.Round != _round || !slot.Read.IsCompletedSuccessfully)
                return null;
            _recency.Remove(slot.Node);
            _recency.AddFirst(slot.Node);
            return slot.Read.Result.Snapshot;
        }
    }

    /// <summary>The index build's use: a valid kept view or a fresh read, which is not kept.</summary>
    internal Task<MediaManifestRead> ReadAsync(string directory, CancellationToken cancellationToken = default) =>
        GetAsync(directory, keep: false, cancellationToken).WaitAsync(cancellationToken);

    private Task<MediaManifestRead> GetAsync(string directory, bool keep, CancellationToken cancellationToken)
    {
        Slot added;
        lock (_slots)
        {
            if (_slots.TryGetValue(directory, out Slot? slot))
            {
                _recency.Remove(slot.Node);
                _recency.AddFirst(slot.Node);
                if (slot.Round == _round) return slot.Read;
                // An earlier round's view is checked off the caller's thread (a stat can be slow on a network share).
                ForgetLocked(slot);
                Task<MediaManifestRead> earlier = slot.Read;
                added = KeepLocked(directory, _identity ? RevalidateAsync(directory, earlier) : ReadFreshAsync(directory, _lifetime));
            }
            else
            {
                if (!keep) return ReadFreshAsync(directory, cancellationToken);
                added = KeepLocked(directory, ReadFreshAsync(directory, _lifetime));
            }
        }
        return added.Read;
    }

    private Slot KeepLocked(string directory, Task<MediaManifestRead> read)
    {
        Slot slot = new(_round, _recency.AddFirst(directory));
        _slots[directory] = slot; // first, so even a read that already completed is counted
        slot.Read = AccountedAsync(slot, read);
        EnforceBudgetLocked(slot);
        return slot;
    }

    // Counts the view before its readers see it, so the budget already holds when an awaited open returns.
    // Failed or cancelled reads leave the cache before rethrowing so later callers retry instead of replaying a faulted task.
    private async Task<MediaManifestRead> AccountedAsync(Slot slot, Task<MediaManifestRead> read)
    {
        try
        {
            MediaManifestRead result = await read.ConfigureAwait(false);
            Account(slot, result);
            return result;
        }
        catch
        {
            Forget(slot);
            throw;
        }
    }

    private void Forget(Slot slot)
    {
        lock (_slots)
        {
            // A slot replaced or dropped meanwhile is already gone; never drop its successor.
            if (_slots.TryGetValue(slot.Node.Value, out Slot? current) && ReferenceEquals(current, slot))
                ForgetLocked(slot);
        }
    }

    private void Account(Slot slot, MediaManifestRead read)
    {
        lock (_slots)
        {
            // A slot replaced or dropped meanwhile no longer counts.
            if (!_slots.TryGetValue(slot.Node.Value, out Slot? current) || !ReferenceEquals(current, slot)) return;
            long bytes = read.Snapshot.EstimatedBytes;
            if (bytes > _budget.MaximumBytes)
            {
                // The caller still receives the completed read, but it cannot displace the whole cache.
                ForgetLocked(slot);
                _evictions++;
                return;
            }
            slot.Bytes = bytes;
            _keptBytes += bytes;
            EnforceBudgetLocked(slot);
        }
    }

    // The slot just used stays; older ones go from the least recently used end.
    private void EnforceBudgetLocked(Slot protectedSlot)
    {
        while (_slots.Count > Math.Max(1, _budget.MaximumViews) || _keptBytes > _budget.MaximumBytes && _slots.Count > 1)
        {
            LinkedListNode<string>? oldest = _recency.Last;
            if (oldest == null) return;
            Slot victim = _slots[oldest.Value];
            if (ReferenceEquals(victim, protectedSlot))
            {
                if (_recency.Count == 1) return;
                victim = _slots[oldest.Previous!.Value];
            }
            ForgetLocked(victim);
            _evictions++;
        }
    }

    private void ForgetLocked(Slot slot)
    {
        _slots.Remove(slot.Node.Value);
        _recency.Remove(slot.Node);
        _keptBytes -= slot.Bytes;
        slot.Bytes = 0;
    }

    private async Task<MediaManifestRead> RevalidateAsync(string directory, Task<MediaManifestRead> earlier)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding); // never on the caller's (UI) thread
        if (earlier.IsCompletedSuccessfully && earlier.Result.Identity is { } identity
            && !earlier.Result.Snapshot.HasReservedAssets && MayReuseDirectory(directory) && Probe(directory) == identity)
            return earlier.Result;
        return await ReadFreshAsync(directory, _lifetime).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads the manifest. Its identity is recorded only when the file kept the same identity across the whole read and
    /// the read produced a valid manifest, so a recorded identity always names exactly the bytes behind the view.
    /// </summary>
    internal async Task<MediaManifestRead> ReadFreshAsync(string directory, CancellationToken cancellationToken)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding); // the stat and the read stay off the UI thread
        RegularProfileFileIdentity? beforeFile = ProbeFileIdentity(directory);
        bool mayReuse = beforeFile != null && MayReuseDirectory(directory);
        MediaAssetSnapshot snapshot = await (_realReader && IntegrityReadMeter.ReadLimit != null
            ? MediaAssetReader.OpenForBudgetedPreviewAsync(directory, cancellationToken)
            : _open(directory, cancellationToken)).ConfigureAwait(false);
        snapshot = snapshot.ForProfile(_profileDirectory, _reservations?.Value.PathsIn(snapshot.OriginalDirectory));
        RegularProfileFileIdentity? fileIdentity = beforeFile is { } stableFile
            && snapshot is { Status: MediaManifestStatus.Available, Generation: not null }
            && ProbeFileIdentity(directory) == stableFile ? stableFile : null;
        RegularProfileFileIdentity? identity = mayReuse && !snapshot.HasReservedAssets ? fileIdentity : null;
        return new(snapshot, identity, fileIdentity);
    }
}
