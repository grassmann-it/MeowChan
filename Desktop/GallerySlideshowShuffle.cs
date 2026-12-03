using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

// Keep the shown entries across pauses and list revisions. Rebuild only the pending
// indices when the list changes, so a deletion can never redirect a shuffled step.
internal sealed class GallerySlideshowShuffle(Random random)
{
    private readonly HashSet<GalleryEntryKey> _seen = new();
    private GalleryEntryKey? _current;
    private (int Index, GalleryEntryKey Key)[] _pending = [];
    private IReadOnlyList<GalleryEntry>? _entries;
    private long _revision;
    private int _count;
    private int _next;

    internal void Show(GalleryEntry entry)
    {
        _current = entry.EntryKey;
        _seen.Add(_current);
    }

    internal int? Next(IReadOnlyList<GalleryEntry> entries, long revision)
    {
        if (!ReferenceEquals(entries, _entries) || revision != _revision || entries.Count != _count)
        {
            _entries = entries;
            _revision = revision;
            _count = entries.Count;
            _pending = entries.Select((entry, index) => (Index: index, Key: entry.EntryKey))
                .Where(candidate => !_seen.Contains(candidate.Key)).ToArray();
            random.Shuffle(_pending.AsSpan());
            _next = 0;
        }
        while (_next < _pending.Length && _seen.Contains(_pending[_next].Key)) ++_next;
        return _next < _pending.Length ? _pending[_next].Index : null;
    }

    internal void Restart()
    {
        _seen.Clear();
        if (_current != null) _seen.Add(_current);
        _entries = null;
        _pending = [];
        _next = 0;
    }
}
