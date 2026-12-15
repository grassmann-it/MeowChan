using MeowChan.Gallery;

namespace MeowChan;

// P-058: filter revisions of the media page. Every presentation (a filter, tag, order or data change) takes the next revision; a background
// run publishes its rows only while its revision is still the newest one. A replaced run is cancelled (its filter scan stops inside the loop,
// see MediaLibraryFilterEngine.Evaluate) or, when it finished anyway, its result is dropped. The counters let tests prove both.
public sealed partial class MediaPage
{
    private long _filterRevision;

    /// <summary>The revision of the newest presentation that was asked for.</summary>
    internal long FilterRevision => _filterRevision;
    /// <summary>The revision whose rows the grid shows now (0: none yet). Equal to <see cref="FilterRevision"/> once the newest run applied.</summary>
    internal long PublishedFilterRevision { get; private set; }
    /// <summary>Background presentations that ended cancelled (in the filter scan, the grouping or before publishing) because a newer revision replaced them.</summary>
    internal int CancelledPresentRuns { get; private set; }
    /// <summary>Background presentations that finished but were not published because a newer revision existed meanwhile.</summary>
    internal int DiscardedPresentResults { get; private set; }

    private long NextFilterRevision() => ++_filterRevision;

    private bool IsCurrentFilterRevision(long revision) => revision == _filterRevision;

    private void NotePublished(long revision)
    {
        if (revision > PublishedFilterRevision) PublishedFilterRevision = revision;
    }

    private void NoteCancelled() => CancelledPresentRuns++;

    private void NoteDiscarded() => DiscardedPresentResults++;

    /// <summary>Test seam: shows <paramref name="snapshot"/> as the page's index without reading the archive, as a loaded index cache would.</summary>
    internal void ShowSnapshotForTests(MediaLibrarySnapshot snapshot)
    {
        System.ArgumentNullException.ThrowIfNull(snapshot);
        SetSnapshot(snapshot);
        Present(keepView: true);
    }
}
