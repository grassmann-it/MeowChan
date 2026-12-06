using System;
using System.Collections;
using System.Collections.Generic;
using MeowChan.Desktop;

namespace MeowChan;

/// <summary>
/// BD-05: what the Archive's bottom dock shows. The dock never shows the collection the main area already shows (the counterpart rule):
/// the reader's Posts tab in front gives the dock the thread's media, the Saved media tab in front gives it the thread's posts.
/// Pure rules, no control, so the tests hold them without a window.
/// </summary>
internal static class ArchiveDockRules
{
    internal const string PostsTab = "posts", MediaTab = "media", RepliesTab = "replies";

    /// <summary>
    /// The least width of the reader column at which the half-size dock stays pinned. The reader sits beside the 330 DIP thread list, so
    /// the plan's 1000 DIP (a whole window) would send every 1280 DIP window to the overlay; 700 keeps it pinned from about 1120 DIP.
    /// </summary>
    internal const double MinPinWidth = 700;

    /// <summary>The tab indices of the reader's content tabs: 0 Posts, 1 Saved media, 2 References.</summary>
    internal const int PostsTabIndex = 0, MediaTabIndex = 1;

    /// <summary>The counterpart of what the main area shows: Saved media in front gives the dock's Posts; Posts (or References) in front gives the dock's Media.</summary>
    internal static string CounterpartTab(int mainTabIndex) => mainTabIndex == MediaTabIndex ? PostsTab : MediaTab;

    /// <summary>The dock belongs to an open thread in the embedded reader; the large reader (its own host, 1.3) and an empty reader have none.</summary>
    internal static bool ShowsDock(bool hasThread, bool largeReader) => hasThread && !largeReader;

    /// <summary>
    /// Whether the dock may read: its body is open (not rail, not closed) and it is not suppressed. A closed dock builds no list and
    /// decodes no thumbnail.
    /// </summary>
    internal static bool MayRead(bool bodyOpen, bool suppressed) => bodyOpen && !suppressed;

    /// <summary>One line of the dock's post list: the header (number, author, date), the first line of the text, the picture count.</summary>
    internal static ArchiveDockPostLine PostLine(ReaderPostEntry entry, int position,
        int lines = ReaderDisplayLimits.ReplyLinesDefault, int characters = 260,
        ReaderSpoilerMode spoilers = ReaderSpoilerMode.Hide, bool hideMedia = false)
    {
        if (entry.Verdict.Visibility != ReaderPostVisibility.Shown)
            return new ArchiveDockPostLine(entry.Post.PostId, position,
                ArchivePage.ReaderStubText(entry.Post.PostId, entry.Verdict.Reason), string.Empty, 0);
        (string header, string body) = ArchivePresentation.PostExcerpt(hideMedia ? entry.Post with { Attachments = null } : entry.Post, lines, characters, spoilers: spoilers);
        int media = hideMedia ? 0 : entry.Post.Attachments?.Count ?? 0;
        return new ArchiveDockPostLine(entry.Post.PostId, position, header, body, media);
    }
}

/// <summary>A row of the dock's post list. It carries text only: no card, no picture, no preview reservation.</summary>
internal sealed record ArchiveDockPostLine(string PostId, int Position, string Header, string Body, int MediaCount)
{
    /// <summary>The text a screen reader reads for the row.</summary>
    internal string Description => string.IsNullOrEmpty(Body) ? Header : Header + ". " + Body;
}

/// <summary>
/// The post list of the dock over the reader's projection: a row is made when the list asks for it (a virtualized list asks only for
/// the rows it shows), never for the whole thread. ItemsSourceView uses <see cref="IList"/> directly, so a thread of a thousand posts
/// is not copied.
/// </summary>
internal sealed class ArchiveDockPostLines(ReaderPostProjection projection,
    int lines = ReaderDisplayLimits.ReplyLinesDefault, int characters = 260, ReaderSpoilerMode spoilers = ReaderSpoilerMode.Hide,
    bool hideMedia = false) : IReadOnlyList<ArchiveDockPostLine>, IList
{
    private readonly Dictionary<int, ArchiveDockPostLine> _lines = new();

    public int Count => projection.Count;
    /// <summary>The lines made so far (the tests hold that a long thread builds only what is asked).</summary>
    internal int BuiltCount => _lines.Count;

    public ArchiveDockPostLine this[int index]
    {
        get
        {
            if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
            if (_lines.TryGetValue(index, out ArchiveDockPostLine? line)) return line;
            line = ArchiveDockRules.PostLine(projection[index], index, lines, characters, spoilers, hideMedia);
            _lines.Add(index, line);
            return line;
        }
    }

    public IEnumerator<ArchiveDockPostLine> GetEnumerator()
    {
        for (int index = 0; index < Count; index++) yield return this[index];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    object? IList.this[int index] { get => this[index]; set => throw new NotSupportedException(); }
    int IList.IndexOf(object? item) =>
        item is ArchiveDockPostLine line && _lines.TryGetValue(line.Position, out ArchiveDockPostLine? own) && ReferenceEquals(own, line) ? line.Position : -1;
    bool IList.Contains(object? item) => ((IList)this).IndexOf(item) >= 0;
    bool IList.IsReadOnly => true;
    bool IList.IsFixedSize => true;
    bool ICollection.IsSynchronized => false;
    object ICollection.SyncRoot => this;
    void ICollection.CopyTo(Array array, int index)
    {
        foreach (ArchiveDockPostLine line in this) array.SetValue(line, index++);
    }
    int IList.Add(object? value) => throw new NotSupportedException();
    void IList.Clear() => throw new NotSupportedException();
    void IList.Insert(int index, object? value) => throw new NotSupportedException();
    void IList.Remove(object? value) => throw new NotSupportedException();
    void IList.RemoveAt(int index) => throw new NotSupportedException();
}
