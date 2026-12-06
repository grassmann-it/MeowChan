using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

/// <summary>
/// Thread-safe bounded memo of skipped perceptual-hash keys with O(1) lookup, FIFO/LRU eviction on overflow
/// and immediate trimming when <see cref="Capacity"/> is lowered.
/// </summary>
internal sealed class BoundedPhotoSkipMemo
{
    private readonly object _gate = new();
    private readonly Dictionary<PhotoHashKey, LinkedListNode<PhotoHashKey>> _entries = new();
    private readonly LinkedList<PhotoHashKey> _order = new();
    private ImmutableHashSet<PhotoHashKey> _snapshot = ImmutableHashSet<PhotoHashKey>.Empty;
    private int _capacity;

    internal BoundedPhotoSkipMemo(int capacity = Config.PhotoHashMemoEntriesDefault) =>
        _capacity = Math.Max(1, capacity);

    internal int Capacity
    {
        get { lock (_gate) return _capacity; }
        set
        {
            lock (_gate)
            {
                _capacity = Math.Max(1, value);
                TrimLocked();
            }
        }
    }

    internal int Count
    {
        get { lock (_gate) return _entries.Count; }
    }

    internal bool Contains(PhotoHashKey key)
    {
        lock (_gate) return _entries.ContainsKey(key);
    }

    internal ImmutableHashSet<PhotoHashKey> Snapshot()
    {
        lock (_gate) return _snapshot;
    }

    internal void Add(PhotoHashKey key)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out LinkedListNode<PhotoHashKey>? existing))
            {
                _order.Remove(existing);
                _order.AddLast(existing);
                return;
            }
            LinkedListNode<PhotoHashKey> node = _order.AddLast(key);
            _entries.Add(key, node);
            _snapshot = _snapshot.Add(key);
            TrimLocked();
        }
    }

    internal void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            _snapshot = _snapshot.Clear();
            _order.Clear();
        }
    }

    private void TrimLocked()
    {
        while (_entries.Count > _capacity && _order.First is { } oldest)
        {
            _order.RemoveFirst();
            _entries.Remove(oldest.Value);
            _snapshot = _snapshot.Remove(oldest.Value);
        }
    }
}
