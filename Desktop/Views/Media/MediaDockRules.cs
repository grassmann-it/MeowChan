using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Gallery;

namespace MeowChan;

/// <summary>
/// BD-06: what the Media library's bottom dock shows. The grid is the main area (the collection of tiles), so the dock never shows
/// that collection again: it shows what lies around the selected medium. "Post" is the post the medium came from (its text and a small
/// picture), "Aus diesem Thread" is the other media of the same thread. Pure rules, no control, so tests hold them without a window.
/// </summary>
internal static class MediaDockRules
{
    internal const string PostTab = "post", ThreadTab = "thread";

    /// <summary>
    /// The least width of the page at which the half-size dock stays pinned. The media panel hides below 1000 DIP, the dock pins a little
    /// earlier so a 1120 DIP window (a 1280 DIP window minus the navigation) keeps it; narrower windows get the rail or the overlay.
    /// </summary>
    internal const double MinPinWidth = 900;

    /// <summary>The shown size of one picture of the strip and of the post picture (dip).</summary>
    internal const double StripSlot = 88, PostSlot = 72;

    /// <summary>How much of the post text the Post tab reads (a bounded excerpt; the reader and the gallery show it in full).</summary>
    internal const int PostMaxLines = 12, PostMaxCharacters = 1200;

    /// <summary>The dock belongs to a library that has tiles; an empty library, the focus mode and a hidden page have nothing to show around.</summary>
    internal static bool ShowsDock(bool hasTiles, bool focusMode) => hasTiles && !focusMode;

    /// <summary>Whether the dock may read: its body is open (not rail, not closed) and it is not suppressed. A closed dock reads and decodes nothing.</summary>
    internal static bool MayRead(bool bodyOpen, bool suppressed) => bodyOpen && !suppressed;

    /// <summary>Whether the medium has a chan post to show: provider media, imports and folder files are loose files without one.</summary>
    internal static bool HasPost(MediaLibraryEntry? entry) => HasThread(entry) && entry!.PostId != null;

    /// <summary>Whether the medium belongs to an archived thread whose other media the dock can list.</summary>
    internal static bool HasThread(MediaLibraryEntry? entry) => entry is { IsCatalogMedium: false, BooruPostId: null }
        && !BooruMediaIdentity.IsBooruThread(entry.Thread);

    /// <summary>What the Post tab says for a medium that has no post to show (null when it has one).</summary>
    internal static string? PostEmptyKey(MediaLibraryEntry? entry) => entry == null ? "bottomDock.media.noSelection"
        : HasPost(entry) ? null : "bottomDock.media.noPost";

    /// <summary>What the thread tab says when it has nothing to list (null when it lists the thread).</summary>
    internal static string? ThreadEmptyKey(MediaLibraryEntry? entry) => entry == null ? "bottomDock.media.noSelection"
        : HasThread(entry) ? null : "bottomDock.media.noThread";
}

/// <summary>
/// The media of every archived thread of an index, grouped once per snapshot (one pass) so a selection finds "the other media of this
/// thread" without scanning the library again. A thread's list is sorted by post and position and made when first asked for.
/// </summary>
internal sealed class MediaDockThreadIndex
{
    private readonly Dictionary<ResourceId, List<MediaLibraryEntry>> _byThread = new();
    private readonly Dictionary<ResourceId, MediaDockThreadMedia> _made = new();

    internal MediaDockThreadIndex(IReadOnlyList<MediaLibraryEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        foreach (MediaLibraryEntry entry in entries)
        {
            if (!MediaDockRules.HasThread(entry)) continue;
            if (!_byThread.TryGetValue(entry.Thread, out List<MediaLibraryEntry>? list)) _byThread.Add(entry.Thread, list = new List<MediaLibraryEntry>());
            list.Add(entry);
        }
    }

    internal int ThreadCount => _byThread.Count;

    /// <summary>The media of the thread in post order; empty for a thread the index does not know.</summary>
    internal MediaDockThreadMedia For(ResourceId thread)
    {
        if (_made.TryGetValue(thread, out MediaDockThreadMedia? made)) return made;
        List<MediaLibraryEntry> list = _byThread.TryGetValue(thread, out List<MediaLibraryEntry>? found) ? found : new List<MediaLibraryEntry>();
        MediaDockThreadMedia media = new(thread, [.. list.OrderBy(entry => entry.PostOrdinal ?? long.MaxValue).ThenBy(entry => entry.Position ?? int.MaxValue)]);
        _made.Add(thread, media);
        return media;
    }
}

/// <summary>The other media of one thread, as the strip's list source (a plain read-only list; the strip virtualizes it).</summary>
internal sealed class MediaDockThreadMedia(ResourceId thread, IReadOnlyList<MediaLibraryEntry> entries) : IReadOnlyList<MediaLibraryEntry>, IList
{
    internal ResourceId Thread => thread;
    public int Count => entries.Count;
    public MediaLibraryEntry this[int index] => entries[index];
    public IEnumerator<MediaLibraryEntry> GetEnumerator() => entries.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>The position of the same medium (post and position, else the identity of the entry), or -1.</summary>
    internal int IndexOfMedium(MediaLibraryEntry? entry)
    {
        if (entry == null) return -1;
        for (int index = 0; index < entries.Count; index++)
        {
            MediaLibraryEntry own = entries[index];
            if (own.PostId == entry.PostId && own.Position == entry.Position && own.Thread == entry.Thread && own.AssetId == entry.AssetId) return index;
        }
        return -1;
    }

    object? IList.this[int index] { get => entries[index]; set => throw new NotSupportedException(); }
    int IList.IndexOf(object? item) => item is MediaLibraryEntry entry ? IndexOfMedium(entry) : -1;
    bool IList.Contains(object? item) => ((IList)this).IndexOf(item) >= 0;
    bool IList.IsReadOnly => true;
    bool IList.IsFixedSize => true;
    bool ICollection.IsSynchronized => false;
    object ICollection.SyncRoot => this;
    void ICollection.CopyTo(Array array, int index)
    {
        foreach (MediaLibraryEntry entry in entries) array.SetValue(entry, index++);
    }
    int IList.Add(object? value) => throw new NotSupportedException();
    void IList.Clear() => throw new NotSupportedException();
    void IList.Insert(int index, object? value) => throw new NotSupportedException();
    void IList.Remove(object? value) => throw new NotSupportedException();
    void IList.RemoveAt(int index) => throw new NotSupportedException();
}
