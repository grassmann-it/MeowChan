using System;
using System.Collections.Generic;
using System.Threading;
using Avalonia.Media.Imaging;
using MeowChan.Storage;

namespace MeowChan.Desktop.Effects;

/// <summary>
/// Thread-safe, leased LRU cache for tiny (~16 KiB) blurred viewer backdrop bitmaps.
/// Kept completely separate from the gallery image and thumbnail caches so blurred backdrops
/// never evict decoded media or affect gallery/filmstrip scrolling.
/// </summary>
internal sealed class ViewerBlurredBackdropCache<T> where T : class, IDisposable
{
    private sealed class Slot(string key, T bitmap)
    {
        internal string Key { get; } = key;
        internal T Bitmap { get; } = bitmap;
        internal int Leases;
        internal bool Evicted;
        internal LinkedListNode<Slot>? Node;
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Slot> _byKey = new(StringComparer.Ordinal);
    private readonly Dictionary<T, Slot> _byBitmap = new(ReferenceEqualityComparer.Instance);
    private readonly LinkedList<Slot> _recent = new();
    private int _capacity;
    private long _hits;
    private long _misses;

    internal ViewerBlurredBackdropCache(int capacity = Config.ViewerBackdropCacheEntriesDefault) =>
        _capacity = Math.Clamp(capacity, Config.ViewerBackdropCacheEntriesMinimum, Config.ViewerBackdropCacheEntriesMaximum);

    internal int Capacity
    {
        get { lock (_gate) return _capacity; }
        set
        {
            List<T> dropped;
            lock (_gate)
            {
                _capacity = Math.Clamp(value, Config.ViewerBackdropCacheEntriesMinimum, Config.ViewerBackdropCacheEntriesMaximum);
                dropped = TrimLocked();
            }
            foreach (T bitmap in dropped) bitmap.Dispose();
        }
    }

    internal int Count { get { lock (_gate) return _byKey.Count; } }
    internal long Hits => Interlocked.Read(ref _hits);
    internal long Misses => Interlocked.Read(ref _misses);

    internal bool Contains(string key)
    {
        lock (_gate) return _byKey.ContainsKey(key);
    }

    /// <summary>Returns a leased cached backdrop for <paramref name="key"/>, or null on miss.</summary>
    internal T? TryAcquire(string key)
    {
        lock (_gate)
        {
            if (!_byKey.TryGetValue(key, out Slot? slot))
            {
                Interlocked.Increment(ref _misses);
                return null;
            }
            slot.Leases++;
            TouchLocked(slot);
            Interlocked.Increment(ref _hits);
            return slot.Bitmap;
        }
    }

    /// <summary>
    /// Stores <paramref name="bitmap"/> under <paramref name="key"/> and returns a leased reference.
    /// If another request cached the same key concurrently, the existing bitmap is leased and
    /// <paramref name="bitmap"/> is disposed. When capacity is 0, <paramref name="bitmap"/> is
    /// returned unretained and disposed on <see cref="Release"/>.
    /// </summary>
    internal T Add(string key, T bitmap)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(bitmap);
        List<T> dropped = new();
        T shown = bitmap;
        lock (_gate)
        {
            if (_byKey.TryGetValue(key, out Slot? existing))
            {
                existing.Leases++;
                TouchLocked(existing);
                shown = existing.Bitmap;
                if (!ReferenceEquals(existing.Bitmap, bitmap)) dropped.Add(bitmap);
            }
            else if (_capacity > 0)
            {
                Slot slot = new(key, bitmap) { Leases = 1 };
                slot.Node = _recent.AddFirst(slot);
                _byKey.Add(key, slot);
                _byBitmap.Add(bitmap, slot);
                dropped.AddRange(TrimLocked());
            }
        }
        foreach (T stale in dropped) stale.Dispose();
        return shown;
    }

    /// <summary>Releases a lease acquired via <see cref="TryAcquire"/> or <see cref="Add"/>; disposes unretained or evicted bitmaps.</summary>
    internal void Release(T? bitmap)
    {
        if (bitmap == null) return;
        bool dispose = false;
        lock (_gate)
        {
            if (!_byBitmap.TryGetValue(bitmap, out Slot? slot))
            {
                dispose = true;
            }
            else
            {
                if (slot.Leases > 0) slot.Leases--;
                if (slot.Evicted && slot.Leases == 0)
                {
                    _byBitmap.Remove(bitmap);
                    dispose = true;
                }
            }
        }
        if (dispose) bitmap.Dispose();
    }

    /// <summary>Drops all cached entries; leased bitmaps stay alive until their last <see cref="Release"/>.</summary>
    internal void Clear()
    {
        List<T> dropped = new();
        lock (_gate)
        {
            while (_recent.Last is { } node)
            {
                Slot slot = node.Value;
                EvictLocked(slot, dropped);
            }
        }
        foreach (T bitmap in dropped) bitmap.Dispose();
    }

    internal void ResetStatsForTests()
    {
        Interlocked.Exchange(ref _hits, 0);
        Interlocked.Exchange(ref _misses, 0);
    }

    private void TouchLocked(Slot slot)
    {
        if (slot.Node == null || ReferenceEquals(_recent.First, slot.Node)) return;
        _recent.Remove(slot.Node);
        _recent.AddFirst(slot.Node);
    }

    private List<T> TrimLocked()
    {
        List<T> dropped = new();
        while (_byKey.Count > _capacity && _recent.Last is { } node)
            EvictLocked(node.Value, dropped);
        return dropped;
    }

    private void EvictLocked(Slot slot, List<T> dropped)
    {
        if (slot.Node != null)
        {
            _recent.Remove(slot.Node);
            slot.Node = null;
        }
        _byKey.Remove(slot.Key);
        slot.Evicted = true;
        if (slot.Leases == 0)
        {
            _byBitmap.Remove(slot.Bitmap);
            dropped.Add(slot.Bitmap);
        }
    }
}

internal static class ViewerBlurredBackdropCache
{
    internal static ViewerBlurredBackdropCache<Bitmap> Shared { get; } = new(Config.ViewerBackdropCacheEntriesDefault);

    internal static void Configure(int maxEntries) => Shared.Capacity = maxEntries;

    internal static string? KeyFor(MediaAssetReference asset, int rotationDegrees, bool flipped, string? mode = null)
    {
        ArgumentNullException.ThrowIfNull(asset);
        if (string.IsNullOrEmpty(asset.Sha256)) return null;
        string identity = asset.Sha256.ToLowerInvariant() + ":" + asset.Length;
        int normalized = GalleryRotation.Normalize(rotationDegrees);
        string oriented = normalized == 0 && !flipped
            ? identity
            : identity + ":r" + normalized + (flipped ? "f" : string.Empty);
        return WithMode(oriented, mode);
    }

    internal static string WithMode(string identity, string? mode) =>
        string.Equals(Config.NormalizeViewerBackdropMode(mode), Config.ViewerBackdropModeAmbient, StringComparison.Ordinal)
            ? "ambient:" + identity
            : identity;
}
