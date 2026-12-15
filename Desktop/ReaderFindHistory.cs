using System;
using System.Collections.Generic;

namespace MeowChan.Desktop;

/// <summary>
/// The recent in-thread search queries, newest first. A bounded ring: the oldest entry falls out when the limit is reached.
/// A limit of 0 turns the history off. Lowering the limit only trims what is kept; it never touches a running search.
/// </summary>
internal sealed class ReaderFindHistory
{
    internal const int DefaultLimit = 12;
    internal const int MinimumLimit = 0;
    internal const int MaximumLimit = 50;
    internal const int MaximumQueryLength = 512;

    private readonly List<string> _items = new();
    private int _limit;

    internal ReaderFindHistory(int limit = DefaultLimit) => _limit = Clamp(limit);

    internal static int Clamp(int limit) => Math.Clamp(limit, MinimumLimit, MaximumLimit);

    internal int Limit
    {
        get => _limit;
        set
        {
            _limit = Clamp(value);
            Trim();
        }
    }

    /// <summary>Newest first; never more than <see cref="Limit"/> entries.</summary>
    internal IReadOnlyList<string> Items => _items;

    /// <summary>Remembers a query. Blank, over-long or NUL-containing text and a disabled history are ignored; a repeat moves to the front.</summary>
    internal bool Add(string? query)
    {
        if (_limit == 0 || string.IsNullOrWhiteSpace(query) || query.Length > MaximumQueryLength
            || query.IndexOf('\0') >= 0) return false;
        _items.RemoveAll(item => string.Equals(item, query, StringComparison.Ordinal));
        _items.Insert(0, query);
        Trim();
        return true;
    }

    internal void Clear() => _items.Clear();

    private void Trim()
    {
        if (_items.Count > _limit) _items.RemoveRange(_limit, _items.Count - _limit);
    }
}
