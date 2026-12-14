using System;
using System.Collections.Generic;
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

    internal void Add(PhotoHashKey key) => _ = TryAdd(key);

    internal bool TryAdd(PhotoHashKey key)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out LinkedListNode<PhotoHashKey>? existing))
            {
                _order.Remove(existing);
                _order.AddLast(existing);
                return false;
            }
            LinkedListNode<PhotoHashKey> node = _order.AddLast(key);
            _entries.Add(key, node);
            TrimLocked();
            return true;
        }
    }

    internal bool Remove(PhotoHashKey key)
    {
        lock (_gate)
        {
            if (!_entries.Remove(key, out LinkedListNode<PhotoHashKey>? existing)) return false;
            _order.Remove(existing);
            return true;
        }
    }

    internal void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            _entries.TrimExcess();
            _order.Clear();
        }
    }

    private void TrimLocked()
    {
        while (_entries.Count > _capacity && _order.First is { } oldest)
        {
            _order.RemoveFirst();
            _entries.Remove(oldest.Value);
        }
    }
}
