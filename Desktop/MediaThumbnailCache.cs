using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MeowChan.Desktop;

/// <summary>
/// A small least-recently-used set of decoded tile previews of the media page, keyed by the bytes they were made from (hash and
/// length), so scrolling back shows a tile at once instead of reading, hashing and decoding its file again, and equal bytes in
/// several threads share one preview. A tile view takes a lease with <see cref="TryAcquire"/> or <see cref="Add"/> and gives it back
/// with <see cref="Release"/>; a preview that was pushed out of the set is disposed when its last view lets go of it, never while a
/// tile still shows it. The configured tile count and the retained decoded bytes have independent upper bounds. No file is
/// read here.
/// </summary>
internal sealed class MediaThumbnailCache<T> where T : class, IDisposable
{
    private sealed class Slot(string key, T bitmap, long bytes)
    {
        internal string Key { get; } = key;
        internal T Bitmap { get; } = bitmap;
        internal long Bytes { get; } = bytes;
        internal int Leases;
        internal bool Evicted;
        internal LinkedListNode<Slot>? Node;
    }

    private readonly object _gate = new();
    private readonly Func<T, long> _bytesOf;
    private readonly Dictionary<string, Slot> _byKey = new(StringComparer.Ordinal);
    private readonly Dictionary<T, Slot> _byBitmap = new(ReferenceEqualityComparer.Instance);
    private readonly LinkedList<Slot> _recent = new(); // front: most recently used
    private int _capacity;
    private long _budgetBytes;
    private long _bytes;
    private long _liveBytes;
    private readonly bool _boundLiveBytes;

    // This overload preserves the count-only cache used by the non-bitmap contract tests. The production cache supplies a
    // decoded-size function and a byte budget, while these callers continue to exercise the lease/LRU contract itself.
    internal MediaThumbnailCache(int capacity = MediaThumbnailCache.DefaultCapacity)
        : this(static _ => 1, capacity, long.MaxValue) { }

    internal MediaThumbnailCache(Func<T, long> bytesOf, int capacity = MediaThumbnailCache.DefaultCapacity,
        long budgetBytes = long.MaxValue, bool boundLiveBytes = false)
    {
        _bytesOf = bytesOf ?? throw new ArgumentNullException(nameof(bytesOf));
        _capacity = Math.Max(1, capacity);
        _budgetBytes = Math.Max(0, budgetBytes);
        _boundLiveBytes = boundLiveBytes;
    }

    /// <summary>How many previews are kept; lowering it drops the least recently used ones at once.</summary>
    internal int Capacity
    {
        get { lock (_gate) return _capacity; }
        set
        {
            List<T> dropped;
            lock (_gate) { _capacity = Math.Max(1, value); dropped = Trim(); }
            foreach (T bitmap in dropped) bitmap.Dispose();
        }
    }

    /// <summary>
    /// The maximum decoded bytes retained by this set; lowering it drops the least recently used previews at once. A preview that is
    /// still leased is removed from the retained set but remains alive until its last lease is released.
    /// </summary>
    internal long BudgetBytes
    {
        get { lock (_gate) return _budgetBytes; }
        set
        {
            List<T> dropped;
            lock (_gate) { _budgetBytes = Math.Max(0, value); dropped = Trim(); }
            foreach (T bitmap in dropped) bitmap.Dispose();
        }
    }

    /// <summary>Decoded bytes of previews still retained in the set; leased and unleased previews both count.</summary>
    internal long Bytes { get { lock (_gate) return _bytes; } }

    /// <summary>Unique leased and unleased pixels, including active previews evicted from the LRU.</summary>
    internal (long Active, long Warm) PixelBytes
    {
        get { var usage = Usage; return (usage.Active, usage.Warm); }
    }

    internal (int Entries, long Active, long Warm, long EvictedActive, int Leases) Usage
    {
        get
        {
            lock (_gate)
            {
                long active = 0, warm = 0, evicted = 0;
                int leases = 0;
                foreach (Slot slot in _byBitmap.Values)
                {
                    leases += slot.Leases;
                    if (slot.Leases > 0) active = SaturatingAdd(active, slot.Bytes);
                    else warm = SaturatingAdd(warm, slot.Bytes);
                    if (slot.Evicted) evicted = SaturatingAdd(evicted, slot.Bytes);
                }
                return (_byKey.Count, active, warm, evicted, leases);
            }
        }
    }

    /// <summary>Decoded bytes attributed to a preview. The production bitmap implementation uses its pixel dimensions.</summary>
    internal long BytesOf(T bitmap) => CostOf(bitmap);

    /// <summary>Previews in the set (leased and not).</summary>
    internal int Count { get { lock (_gate) return _byKey.Count; } }

    /// <summary>Whether a preview is kept under <paramref name="key"/>; no lease and no use (P-064 decides on its warm path with it).</summary>
    internal bool Contains(string key)
    {
        lock (_gate) return _byKey.ContainsKey(key);
    }

    /// <summary>The preview of these bytes if one is kept, leased to the caller; null otherwise. Counts as a use.</summary>
    internal T? TryAcquire(string key)
    {
        lock (_gate)
        {
            if (!_byKey.TryGetValue(key, out Slot? slot)) return null;
            slot.Leases++;
            Touch(slot);
            return slot.Bitmap;
        }
    }

    /// <summary>
    /// Keeps a freshly decoded preview and leases it to the caller. When another view stored the same bytes in the meantime, that
    /// preview is leased instead and <paramref name="bitmap"/> is disposed, so the result is the bitmap to show. A preview larger
    /// than the whole byte budget is returned to the caller without retaining it; <see cref="Release"/> still disposes it.
    /// </summary>
    internal T Add(string key, T bitmap) => Store(key, bitmap, bounded: false)!;

    internal T? Keep(string key, T bitmap) => Store(key, bitmap, _boundLiveBytes);

    private T? Store(string key, T bitmap, bool bounded)
    {
        long bytes = CostOf(bitmap);
        List<T> dropped = new();
        T? shown = bitmap;
        lock (_gate)
        {
            if (_byKey.TryGetValue(key, out Slot? existing))
            {
                existing.Leases++;
                Touch(existing);
                shown = existing.Bitmap;
            }
            else if (bounded && !MakeRoom(bytes, dropped))
                shown = null;
            else if (bytes <= _budgetBytes)
            {
                Slot slot = new(key, bitmap, bytes) { Leases = 1 };
                slot.Node = _recent.AddFirst(slot);
                _byKey[key] = slot;
                _byBitmap[bitmap] = slot;
                _bytes = SaturatingAdd(_bytes, bytes);
                _liveBytes = SaturatingAdd(_liveBytes, bytes);
                TrimInto(dropped);
            }
            else
            {
                // Not retained, but its leases are counted like those of a pushed-out preview, so a shared decode can hand
                // the same bitmap to several views (TryLease) and the last Release disposes it.
                _byBitmap[bitmap] = new Slot(key, bitmap, bytes) { Leases = 1, Evicted = true };
                _liveBytes = SaturatingAdd(_liveBytes, bytes);
            }
        }
        if (!ReferenceEquals(shown, bitmap)) bitmap.Dispose();
        foreach (T old in dropped) old.Dispose();
        return shown;
    }

    /// <summary>
    /// One more lease on a bitmap the caller already holds a lease on (from <see cref="TryAcquire"/> or <see cref="Add"/>), for a
    /// second view of the same decode. False when this set does not know the bitmap; then nothing changes.
    /// </summary>
    internal bool TryLease(T bitmap)
    {
        lock (_gate)
        {
            if (!_byBitmap.TryGetValue(bitmap, out Slot? slot) || slot.Leases == 0) return false;
            slot.Leases++;
            return true;
        }
    }

    /// <summary>Open leases on a bitmap (0 when unknown); test and diagnostic aid.</summary>
    internal int LeasesOf(T bitmap)
    {
        lock (_gate) return _byBitmap.TryGetValue(bitmap, out Slot? slot) ? slot.Leases : 0;
    }

    /// <summary>Gives a lease back. A bitmap this set does not know (or one that was pushed out and has no other view) is disposed.</summary>
    internal void Release(T bitmap)
    {
        bool dispose;
        lock (_gate)
        {
            if (!_byBitmap.TryGetValue(bitmap, out Slot? slot)) dispose = true;
            else
            {
                if (slot.Leases > 0) slot.Leases--;
                dispose = slot.Leases == 0 && (slot.Evicted || _boundLiveBytes && _liveBytes > _budgetBytes);
                if (dispose)
                {
                    if (slot.Evicted) RemoveLive(slot);
                    else Evict(slot);
                }
            }
        }
        if (dispose) bitmap.Dispose();
    }


    /// <summary>
    /// P-065: drops every kept preview that no view leases right now and returns how many were dropped. Leased ones stay kept and
    /// valid until they are given back. Called by <see cref="PixelBufferRelease"/> once the set or the window was unused for the
    /// configured time.
    /// </summary>
    internal int ReleaseUnused()
    {
        List<T> dropped = new();
        lock (_gate)
        {
            for (LinkedListNode<Slot>? node = _recent.Last; node != null;)
            {
                LinkedListNode<Slot>? previous = node.Previous;
                if (node.Value.Leases == 0 && Evict(node.Value) is { } bitmap) dropped.Add(bitmap);
                node = previous;
            }
        }
        foreach (T bitmap in dropped) bitmap.Dispose();
        return dropped.Count;
    }

    /// <summary>Open leases over all kept and pushed-out previews (P-065: a set without any lease is unused).</summary>
    internal int OpenLeases
    {
        get
        {
            lock (_gate)
            {
                int leases = 0;
                foreach (Slot slot in _byBitmap.Values) leases += slot.Leases;
                return leases;
            }
        }
    }

    private long CostOf(T bitmap) => Math.Max(0, _bytesOf(bitmap));

    private static long SaturatingAdd(long left, long right) =>
        right > long.MaxValue - left ? long.MaxValue : left + right;

    private void Touch(Slot slot)
    {
        _recent.Remove(slot.Node!);
        slot.Node = _recent.AddFirst(slot);
    }

    // Under the lock. Takes a slot out of the set; a leased preview is disposed by its last Release.
    private T? Evict(Slot slot)
    {
        _recent.Remove(slot.Node!);
        _byKey.Remove(slot.Key);
        _bytes = Math.Max(0, _bytes - slot.Bytes);
        slot.Evicted = true;
        if (slot.Leases > 0) return null;
        RemoveLive(slot);
        return slot.Bitmap;
    }

    private void RemoveLive(Slot slot)
    {
        _byBitmap.Remove(slot.Bitmap);
        _liveBytes -= slot.Bytes;
    }

    private bool MakeRoom(long bytes, List<T> dropped)
    {
        if (bytes > _budgetBytes) return false;
        for (LinkedListNode<Slot>? node = _recent.Last; _liveBytes > _budgetBytes - bytes && node != null;)
        {
            LinkedListNode<Slot>? previous = node.Previous;
            if (node.Value.Leases == 0 && Evict(node.Value) is { } bitmap) dropped.Add(bitmap);
            node = previous;
        }
        return _liveBytes <= _budgetBytes - bytes;
    }

    // Under the lock. Returns the previews to dispose now; one that is still shown is disposed by its last Release.
    private List<T> Trim()
    {
        List<T> dropped = new();
        TrimInto(dropped);
        return dropped;
    }

    private void TrimInto(List<T> dropped)
    {
        if (_boundLiveBytes) MakeRoom(0, dropped);
        while ((_byKey.Count > _capacity || _bytes > _budgetBytes) && _recent.Last is { } oldest)
            if (Evict(oldest.Value) is { } bitmap) dropped.Add(bitmap);
    }
}

/// <summary>The defaults and byte-budget conversion of <see cref="MediaThumbnailCache{T}"/>.</summary>
internal static class MediaThumbnailCache
{
    /// <summary>Default number of previews kept (the limit is a setting).</summary>
    internal const int DefaultCapacity = 384;

    internal const long DefaultBudgetBytes = Config.ThumbnailCacheMiBDefault * 1048576L;

    internal static long ByteBudget(int mib) =>
        Math.Clamp(mib, Config.ThumbnailCacheMiBMinimum, Config.ThumbnailCacheMiBMaximum) * 1048576L;
}

/// <summary>
/// P-063: at most one running decode per preview key. Views that miss the same key while it is being decoded join that decode
/// instead of starting their own; each gets its own lease on the one result. Every view can be cancelled on its own: the decode
/// keeps running while any view still waits, and when the last one leaves it is cancelled, and a bitmap that still arrives is
/// handed back to the cache (so its native buffer is freed unless the set retains it). No file is read here.
/// </summary>
internal sealed class ThumbnailInflight<T> where T : class, IDisposable
{
    private sealed class Waiter
    {
        internal readonly TaskCompletionSource<T?> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Done;
    }

    private sealed class Flight(string key) : IDisposable
    {
        internal string Key { get; } = key;
        internal readonly CancellationTokenSource Cancel = new();
        internal readonly List<Waiter> Waiters = new();
        internal ThumbnailDecodeTicket Ticket { get; } = new();
        internal bool Finished;
        internal Task? Cancelling;

        public void Dispose() => Cancel.Dispose();
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Flight> _flights = new(StringComparer.Ordinal);
    private readonly MediaThumbnailCache<T> _cache;

    internal ThumbnailInflight(MediaThumbnailCache<T> cache) => _cache = cache ?? throw new ArgumentNullException(nameof(cache));

    /// <summary>Keys with a decode running or queued (test and diagnostic aid).</summary>
    internal int Running { get { lock (_gate) return _flights.Count; } }

    /// <summary>
    /// The preview under <paramref name="key"/>, leased to the caller. <paramref name="produce"/> runs once per key at a time and must
    /// return a bitmap that holds exactly one lease of the cache (from <see cref="MediaThumbnailCache{T}.TryAcquire"/> or
    /// <see cref="MediaThumbnailCache{T}.Add"/>), or null. It gets the decode's own token (cancelled when the last view leaves) and a
    /// ticket through which a later view with a higher priority moves a still queued decode forward.
    /// </summary>
    internal async Task<T?> RunAsync(string key, ThumbnailDecodePriority priority,
        Func<ThumbnailDecodeTicket, CancellationToken, Task<T?>> produce, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Waiter waiter = new();
        Flight? started = null;
        Flight flight;
        lock (_gate)
        {
            if (_flights.TryGetValue(key, out Flight? running)) flight = running;
            else
            {
                flight = started = new Flight(key);
                _flights[key] = flight;
            }
            flight.Waiters.Add(waiter);
        }
        flight.Ticket.Promote(priority);
        using CancellationTokenRegistration registration = token.Register(() => Leave(flight, waiter, token));
        if (started != null) OpenActions.Start(() => FlyAsync(started, produce), "media.thumbnail");
        return await waiter.Result.Task.ConfigureAwait(false);
    }

    private void Leave(Flight flight, Waiter waiter, CancellationToken token)
    {
        lock (_gate)
        {
            if (waiter.Done) return; // Already served: the caller owns its lease and gives it back itself.
            waiter.Done = true;
            flight.Waiters.Remove(waiter);
            if (flight.Waiters.Count == 0 && !flight.Finished)
            {
                flight.Finished = true; // A view arriving now starts a fresh decode instead of joining a cancelled one.
                if (_flights.TryGetValue(flight.Key, out Flight? current) && ReferenceEquals(current, flight)) _flights.Remove(flight.Key);
                flight.Cancelling = flight.Cancel.CancelAsync();
            }
        }
        waiter.Result.TrySetCanceled(token);
    }

    private async Task FlyAsync(Flight flight, Func<ThumbnailDecodeTicket, CancellationToken, Task<T?>> produce)
    {
        T? result = null;
        Exception? failure = null;
        try { result = await produce(flight.Ticket, flight.Cancel.Token).ConfigureAwait(false); }
        catch (Exception exception) { failure = exception; }
        List<Waiter> served;
        lock (_gate)
        {
            flight.Finished = true;
            if (_flights.TryGetValue(flight.Key, out Flight? current) && ReferenceEquals(current, flight)) _flights.Remove(flight.Key);
            served = new List<Waiter>(flight.Waiters);
            foreach (Waiter waiter in served) waiter.Done = true;
            flight.Waiters.Clear();
        }
        // A waiter may have left last while the decode was ending. Its cancellation callbacks must finish first.
        try { if (flight.Cancelling is { } cancelling) await cancelling.ConfigureAwait(false); }
        catch (AggregateException) { }
        finally { flight.Dispose(); }
        if (failure != null)
        {
            foreach (Waiter waiter in served)
                if (failure is OperationCanceledException) waiter.Result.TrySetCanceled();
                else waiter.Result.TrySetException(failure);
            return;
        }
        if (result == null)
        {
            foreach (Waiter waiter in served) waiter.Result.TrySetResult(null);
            return;
        }
        // The produced bitmap carries one lease: it goes to the first view, every further view takes its own.
        // All leases are taken before any view is woken, since a woken view may give its lease back at once.
        if (served.Count == 0) { _cache.Release(result); return; }
        bool[] leased = new bool[served.Count];
        leased[0] = true;
        for (int i = 1; i < served.Count; i++) leased[i] = _cache.TryLease(result);
        for (int i = 0; i < served.Count; i++) served[i].Result.TrySetResult(leased[i] ? result : null);
    }
}

/// <summary>
/// P-065: releases decoded pixel buffers nobody uses. A registered set (gallery images, tile previews, other preview caches)
/// whose previews have had no lease for the configured time (Settings, Storage and limits: "Release unused pixel buffers")
/// drops its unleased previews; when the main window is hidden or minimized for that time, every set does so even while hidden
/// views still hold leases on some previews. Leased previews are never touched: they stay valid until given back. A delay of 0
/// releases at the next check (at most a second later). The check is cheap and runs on a timer thread, never on the UI thread.
/// </summary>
internal sealed class PixelBufferRelease
{
    private sealed class Target(Func<int> openLeases, Func<int> releaseUnused)
    {
        internal Func<int> OpenLeases { get; } = openLeases;
        internal Func<int> ReleaseUnused { get; } = releaseUnused;
        internal long? IdleSince;
    }

    private sealed class Registration(PixelBufferRelease owner, Target target) : IDisposable
    {
        public void Dispose() { lock (owner._gate) owner._targets.Remove(target); }
    }

    private sealed class HiddenRegistration(PixelBufferRelease owner, Action action) : IDisposable
    {
        public void Dispose() { lock (owner._gate) owner._hiddenReleases.Remove(action); }
    }

    /// <summary>The process-wide release of the desktop's preview caches.</summary>
    internal static PixelBufferRelease Shared { get; } = CreateShared();

    private readonly object _gate = new();
    private readonly List<Target> _targets = new();
    private readonly List<Action> _hiddenReleases = new();
    private readonly Func<long> _now;
    private readonly Action<Action>? _queueTrim;
    private readonly Func<Func<bool>, bool> _returnMemory;
    private const long MinimumDownloadQuietMilliseconds = 15_000;
    private const long DownloadTrimCooldownMilliseconds = 120_000;
    private long _delayMilliseconds = Config.PixelBufferReleaseSecondsDefault * 1000L;
    private long? _hiddenSince;
    private long _visibilityVersion;
    private bool _hiddenReleaseDone;
    private bool _trimQueued;
    private long _lastTrimAt;
    private int _downloadTrimAfterJobs = Config.DownloadTrimAfterJobsDefault;
    private Func<(int Active, long Finished)>? _downloadProgress;
    private long _downloadJobsAtLastTrim;
    private long _lastObservedDownloadJobs;
    private long? _downloadsQuietSince;
    private long? _hiddenWaveFinishedAt;
    private static Timer? _timer;

    /// <param name="now">Milliseconds of a monotonic clock. Only the shared instance starts the periodic timer.</param>
    /// <param name="queueTrim">Dispatches a memory return after preview release.</param>
    /// <param name="returnMemory">Performs the memory return only while its eligibility check passes.</param>
    internal PixelBufferRelease(Func<long>? now = null, Action<Action>? queueTrim = null,
        Func<Func<bool>, bool>? returnMemory = null)
    {
        _now = now ?? (() => Environment.TickCount64);
        _queueTrim = queueTrim;
        _returnMemory = returnMemory ?? HiddenMemoryTrim.Run;
    }

    private static PixelBufferRelease CreateShared()
    {
        PixelBufferRelease release = new(queueTrim: static work =>
            ThreadPool.UnsafeQueueUserWorkItem(static callback => callback(), work, preferLocal: false));
        release._targets.Add(new Target(() => MediaTileThumbnails.Cache.OpenLeases, MediaTileThumbnails.Cache.ReleaseUnused));
        release._targets.Add(new Target(() => GalleryImageCache.Shared.OpenLeases, GalleryImageCache.Shared.ReleaseUnused));
        release._targets.Add(new Target(() => Controls.InspectorVideoPosters.Cache.OpenLeases, Controls.InspectorVideoPosters.Cache.ReleaseUnused));
        return release;
    }

    /// <summary>The configured delay in seconds (0 = at the next check). Starts the periodic check on first use.</summary>
    internal void Configure(int seconds, int downloadTrimAfterJobs = Config.DownloadTrimAfterJobsDefault)
    {
        long delay = Math.Max(0, (long)seconds) * 1000;
        lock (_gate)
        {
            _delayMilliseconds = delay;
            _downloadTrimAfterJobs = downloadTrimAfterJobs;
            long period = Math.Clamp(delay / 4, 1000, 15_000);
            if (!ReferenceEquals(this, Shared)) return;
            if (_timer == null) _timer = new Timer(_ => Check(), null, period, period);
            else _timer.Change(period, period);
        }
    }

    internal TimeSpan Delay { get { lock (_gate) return TimeSpan.FromMilliseconds(_delayMilliseconds); } }

    internal bool IsWindowHidden { get { lock (_gate) return _hiddenSince.HasValue; } }

    /// <summary>
    /// Adds a set of previews: <paramref name="openLeases"/> reports its leases, <paramref name="releaseUnused"/> drops its unleased
    /// previews. Booru and other preview caches register here as well; dispose the result to leave.
    /// </summary>
    internal IDisposable Register(Func<int> openLeases, Func<int> releaseUnused)
    {
        Target target = new(openLeases, releaseUnused);
        lock (_gate) _targets.Add(target);
        return new Registration(this, target);
    }

    /// <summary>
    /// Registers a cache-release callback that runs ONLY when the window has been hidden/minimized for the configured
    /// release delay (and again after quiet background bursts), before <see cref="HiddenMemoryTrim"/> requests memory reclamation.
    /// Never runs while the window is visible. Dispose the returned handle to unregister.
    /// </summary>
    internal IDisposable RegisterHiddenRelease(Action release)
    {
        ArgumentNullException.ThrowIfNull(release);
        lock (_gate) _hiddenReleases.Add(release);
        return new HiddenRegistration(this, release);
    }

    /// <summary>The main window was hidden (tray, minimized) or shown again; with a delay of 0 a hide releases at once.</summary>
    internal void SetWindowHidden(bool hidden, Func<(int Active, long Finished)>? downloadProgress = null)
    {
        bool now;
        lock (_gate)
        {
            if (hidden == _hiddenSince.HasValue) return;
            _hiddenSince = hidden ? _now() : null;
            _visibilityVersion++;
            _hiddenReleaseDone = false;
            _hiddenWaveFinishedAt = null;
            _downloadProgress = hidden ? downloadProgress : null;
            (int active, long finished) = _downloadProgress?.Invoke() ?? default;
            _downloadJobsAtLastTrim = _lastObservedDownloadJobs = finished;
            _downloadsQuietSince = active == 0 ? _hiddenSince : null;
            now = hidden && _delayMilliseconds == 0 && !ReferenceEquals(this, Shared);
        }
        if (now) Check();
    }

    /// <summary>
    /// Re-arms the hidden memory return after substantial background work finishes while the window stays hidden
    /// in the tray, restarting the configured release delay from now. No-op while the window is visible.
    /// </summary>
    internal void RearmHiddenMemoryReturn()
    {
        lock (_gate)
        {
            if (_hiddenSince.HasValue) _hiddenWaveFinishedAt = _now();
        }
    }

    /// <summary>One check (the timer calls it; tests call it with their clock). Returns the previews released.</summary>
    internal int Check()
    {
        List<Target> due = new();
        long now = _now();
        lock (_gate)
        {
            // Due sets are released at every check while they stay due: what was added since (a preload, a late decode) goes too,
            // and a set that is already empty costs one pass over nothing.
            bool hiddenDue = _hiddenSince is { } hidden && now - hidden >= _delayMilliseconds;
            foreach (Target target in _targets)
            {
                int leases;
                try { leases = target.OpenLeases(); }
                catch (Exception) { continue; }
                if (leases > 0) target.IdleSince = null;
                else target.IdleSince ??= now;
                bool idleDue = target.IdleSince is { } idle && now - idle >= _delayMilliseconds;
                if (hiddenDue || idleDue) due.Add(target);
            }
        }
        int released = 0;
        foreach (Target target in due)
        {
            try { released += target.ReleaseUnused(); }
            catch (Exception) { } // A failing set must not stop the others; it is tried again after its next use.
        }
        // After the release, so that what was just dropped is part of what goes back to the system.
        if (_queueTrim != null) QueueMemoryReturnIfDue();
        return released;
    }

    private void QueueMemoryReturnIfDue()
    {
        long visibility, finished;
        long? waveFinishedAt;
        Action[] hiddenReleases;
        bool afterDownloads;
        lock (_gate)
        {
            long now = _now();
            if (_hiddenSince is not { } hidden) return;
            ObserveDownloadProgressLocked(now);
            if (_trimQueued || now - hidden < _delayMilliseconds) return;
            afterDownloads = _hiddenReleaseDone;
            if (afterDownloads && !IsDownloadTrimDueLocked(now)) return;
            visibility = _visibilityVersion;
            finished = _lastObservedDownloadJobs;
            waveFinishedAt = _hiddenWaveFinishedAt;
            hiddenReleases = _hiddenReleases.ToArray();
            _trimQueued = true;
        }

        _queueTrim!(() =>
        {
            try
            {
                foreach (Action release in hiddenReleases)
                {
                    if (!CanTrim()) return;
                    try { release(); }
                    catch (Exception) { }
                }
                if (!_returnMemory(CanTrim)) return;
                lock (_gate)
                {
                    if (visibility != _visibilityVersion) return;
                    _hiddenReleaseDone = true;
                    if (afterDownloads)
                    {
                        _downloadJobsAtLastTrim = finished;
                        if (_hiddenWaveFinishedAt == waveFinishedAt) _hiddenWaveFinishedAt = null;
                    }
                    _lastTrimAt = _now();
                }
            }
            catch (Exception) { } // Memory return is best-effort.
            finally { lock (_gate) _trimQueued = false; }
        });

        bool CanTrim()
        {
            lock (_gate)
            {
                long now = _now();
                if (visibility != _visibilityVersion || _hiddenSince is not { } hidden || now - hidden < _delayMilliseconds)
                    return false;
                if (!afterDownloads) return true;
                ObserveDownloadProgressLocked(now);
                return _lastObservedDownloadJobs == finished && _hiddenWaveFinishedAt == waveFinishedAt
                    && IsDownloadTrimDueLocked(now);
            }
        }
    }

    private void ObserveDownloadProgressLocked(long now)
    {
        (int active, long finished) = _downloadProgress?.Invoke() ?? default;
        if (active > 0) _downloadsQuietSince = null;
        else if (_downloadsQuietSince == null || finished != _lastObservedDownloadJobs) _downloadsQuietSince = now;
        _lastObservedDownloadJobs = finished;
    }

    private bool IsDownloadTrimDueLocked(long now) =>
        _downloadTrimAfterJobs > 0
        && (_lastObservedDownloadJobs - _downloadJobsAtLastTrim >= _downloadTrimAfterJobs || _hiddenWaveFinishedAt.HasValue)
        && _downloadsQuietSince is { } quiet
        && now - Math.Max(quiet, _hiddenWaveFinishedAt ?? quiet) >= Math.Max(_delayMilliseconds, MinimumDownloadQuietMilliseconds)
        && now - _lastTrimAt >= DownloadTrimCooldownMilliseconds;
}
