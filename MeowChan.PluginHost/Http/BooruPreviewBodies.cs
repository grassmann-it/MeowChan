using System;
using System.Collections.Generic;

namespace MeowChan.PluginHost.Http;

/// <summary>One strong reference per encoded preview. Transport and tab metadata hold only its handle.</summary>
internal sealed class BooruPreviewBodies(Func<long> limit)
{
    private const int MaximumEntries = 2048;
    internal readonly record struct Handle(BooruPreviewBodies? Owner, long Id)
    {
        internal byte[]? Read() => Owner?.Read(Id);
        internal int Length => Owner?.LengthOf(Id) ?? 0;
        internal int Forget() => Owner?.Forget(Id) ?? 0;
    }

    private sealed record Entry(long Id, byte[] Body);
    private readonly Dictionary<byte[], LinkedListNode<Entry>> _byBody = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<long, LinkedListNode<Entry>> _byId = new();
    private readonly LinkedList<Entry> _recent = new();
    private long _nextId, _bytes;

    internal Handle Keep(byte[] body)
    {
        lock (_byBody)
        {
            long budget = limit();
            if (body.Length > budget || body.Length is 0 or > BooruPreviewHttp.MaximumPreviewBytes)
            {
                Trim(budget);
                return default;
            }
            if (!_byBody.TryGetValue(body, out LinkedListNode<Entry>? node))
            {
                Trim(budget - body.Length);
                if (_byId.Count == MaximumEntries) Remove(_recent.Last!);
                node = _recent.AddFirst(new Entry(++_nextId, body));
                _byBody.Add(body, node);
                _byId.Add(node.Value.Id, node);
                _bytes += body.Length;
            }
            else
            {
                Touch(node);
                Trim(budget);
            }
            return new(this, node.Value.Id);
        }
    }

    internal long Bytes
    {
        get { lock (_byBody) { Trim(limit()); return _bytes; } }
    }

    internal bool Contains(byte[] body)
    {
        lock (_byBody)
        {
            Trim(limit());
            return _byBody.ContainsKey(body);
        }
    }

    internal void Clear()
    {
        lock (_byBody) Trim(0);
    }

    private byte[]? Read(long id)
    {
        lock (_byBody)
        {
            Trim(limit());
            if (!_byId.TryGetValue(id, out LinkedListNode<Entry>? node)) return null;
            Touch(node);
            return node.Value.Body;
        }
    }

    private int Forget(long id)
    {
        lock (_byBody)
            return _byId.TryGetValue(id, out LinkedListNode<Entry>? node) ? Remove(node) : 0;
    }

    private int LengthOf(long id)
    {
        lock (_byBody)
        {
            Trim(limit());
            return _byId.TryGetValue(id, out LinkedListNode<Entry>? node) ? node.Value.Body.Length : 0;
        }
    }

    private void Touch(LinkedListNode<Entry> node)
    {
        _recent.Remove(node);
        _recent.AddFirst(node);
    }

    private void Trim(long budget)
    {
        while (_bytes > budget && _recent.Last is { } node) Remove(node);
    }

    private int Remove(LinkedListNode<Entry> node)
    {
        Entry entry = node.Value;
        _byId.Remove(entry.Id);
        _byBody.Remove(entry.Body);
        _recent.Remove(node);
        _bytes -= entry.Body.Length;
        return entry.Body.Length;
    }
}
