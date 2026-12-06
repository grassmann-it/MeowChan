using System;
using System.Collections.Generic;
using Avalonia.Media;

namespace MeowChan.Desktop.Theming;

/// <summary>
/// Thread-safe bounded LRU cache of quantized media accent seeds keyed by content identity (e.g. SHA-256).
/// Also memoizes <c>null</c> for achromatic media so monochrome images are not re-quantized on revisit.
/// </summary>
internal sealed class MediaAccentCache
{
    private sealed record Entry(string Key, Color? Color);

    private readonly object _gate = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _entries = new(StringComparer.Ordinal);
    private readonly LinkedList<Entry> _lru = new();
    private int _capacity;

    internal static MediaAccentCache Shared { get; } = new(Config.MediaAccentCacheEntriesDefault);

    internal MediaAccentCache(int capacity)
    {
        _capacity = ClampCapacity(capacity);
    }

    internal int Capacity
    {
        get { lock (_gate) return _capacity; }
    }

    internal int Count
    {
        get { lock (_gate) return _entries.Count; }
    }

    internal void Configure(int maximumEntries)
    {
        int clamped = ClampCapacity(maximumEntries);
        lock (_gate)
        {
            _capacity = clamped;
            TrimLocked();
        }
    }

    internal bool TryGet(string key, out Color? color)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out LinkedListNode<Entry>? node))
            {
                color = null;
                return false;
            }
            if (!ReferenceEquals(node, _lru.First))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
            }
            color = node.Value.Color;
            return true;
        }
    }

    internal void Set(string key, Color? color)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out LinkedListNode<Entry>? existing))
            {
                existing.Value = new Entry(key, color);
                if (!ReferenceEquals(existing, _lru.First))
                {
                    _lru.Remove(existing);
                    _lru.AddFirst(existing);
                }
                return;
            }
            var node = new LinkedListNode<Entry>(new Entry(key, color));
            _lru.AddFirst(node);
            _entries[key] = node;
            TrimLocked();
        }
    }

    internal void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            _lru.Clear();
        }
    }

    private void TrimLocked()
    {
        while (_entries.Count > _capacity && _lru.Last is { } oldest)
        {
            _lru.RemoveLast();
            _entries.Remove(oldest.Value.Key);
        }
    }

    internal static int ClampCapacity(int value) =>
        Math.Clamp(value, Config.MediaAccentCacheEntriesMinimum, Config.MediaAccentCacheEntriesMaximum);
}
