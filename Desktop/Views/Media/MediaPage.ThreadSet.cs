using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan;

// The thread set of the Media page (MediaFilterField.Threads): the media of exactly the threads another page handed over, the results of
// an Archive search or the threads picked in a list. It is runtime state in the term set, so it shows as a chip ("12 threads from
// Archive search"), can be removed with the chip's mark, narrows together with every other filter and the in: scope, and has no query text.
public sealed partial class MediaPage
{
    /// <summary>
    /// How many thread titles the chip's tip lists before it says "+N more". A presentation limit of the tip only: the filter itself holds every
    /// thread of the set, however many (it is a set lookup), so this decides how much text a tip shows, not what is filtered.
    /// </summary>
    internal const int ThreadSetTipTitles = 10;

    private ResourceId? _mediaCountThread;
    private MediaLibrarySnapshot? _mediaCountIndex;
    private ThreadMediaPositions? _threadMedia;
    private (ThreadMediaPositions Media, IReadOnlyList<MediaLibraryEntry> Shown, IReadOnlyDictionary<int, int> Ranks)? _mediaViewRanks;
    private CancellationTokenSource? _mediaCountRequest;
    private Task _mediaCountTask = Task.CompletedTask;

    private void RefreshThreadMedia(MediaLibraryFilter? filter)
    {
        ResourceId? thread = filter?.Thread;
        if (filter?.Threads is { } threads)
            thread = thread != null ? (threads.Contains(thread) ? thread : null) : threads.Count == 1 ? threads.First() : null;
        if (thread == _mediaCountThread && (thread == null || ReferenceEquals(_mediaCountIndex, _snapshot))) return;
        _mediaCountRequest?.Cancel();
        _mediaCountRequest = null;
        if (thread != _mediaCountThread) _threadMedia = null;
        _mediaCountThread = thread;
        _mediaCountIndex = thread == null ? null : _snapshot;
        if (thread == null || _lifetime.IsCancellationRequested) return;

        // The catalog has the captured posts before a library scan can reach this thread or open its media volumes.
        CancellationTokenSource request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        _mediaCountRequest = request;
        _mediaCountTask = CancellationWork.RunAsync(request, token => ReadThreadMediaAsync(thread, token), () =>
        {
            if (ReferenceEquals(_mediaCountRequest, request)) _mediaCountRequest = null;
        });
    }

    private async Task ReadThreadMediaAsync(ResourceId thread, CancellationToken token)
    {
        ThreadMediaPositions? media;
        try
        {
            media = await Task.Run(async () =>
            {
                await using ArchiveReader reader = await _openReader(token).ConfigureAwait(false);
                ArchivedThreadView? view = await reader.ReadThreadAsync(thread, token).ConfigureAwait(false);
                return view?.MediaPositions;
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            return; // The library's own index operation reports read errors.
        }
        if (token.IsCancellationRequested) return;
        _threadMedia = media;
        UpdateStatusText();
        if (_panel is { } panel && _panelRow is { } row) panel.SetThreadPosition(PanelPositionOf(row));
    }

    private string? ThreadMediaSummary() => _threadMedia is { Count: > 0 } media
        ? Texts.T("thread.media.total", media.Count) : null;

    private int? ThreadMediaNumberOf(MediaLibraryEntry entry)
    {
        if (entry.Thread != _mediaCountThread || _threadMedia is not { } media
            || media.NumberOf(entry.PostId, entry.Position) is not int number) return null;
        if (entry.Presence == MediaLibraryPresence.Present && IsUnfilteredThreadMedia
            && MediaViewRanks(media, _shown).TryGetValue(number, out int rank))
            return rank;
        return number;
    }

    private GalleryTagPanelPosition PanelPositionOf(MediaLibraryTileRow row) => ThreadMediaNumberOf(row.Entry) is int number
        ? new(number, _threadMedia!.Count, false) : new(row.Index + 1, _tiles.Count, false);

    private bool IsUnfilteredThreadMedia => _mediaCountThread != null
        && _terms.All(term => term.Field is MediaFilterField.Thread or MediaFilterField.Threads or MediaFilterField.Missing)
        && !MediaLibraryFilter.HasText(_nameFilter.Text);

    private IReadOnlyDictionary<int, int> MediaViewRanks(ThreadMediaPositions media, IReadOnlyList<MediaLibraryEntry> shown)
    {
        if (_mediaViewRanks is { } cached && ReferenceEquals(cached.Media, media) && ReferenceEquals(cached.Shown, shown))
            return cached.Ranks;
        IReadOnlyDictionary<int, int> ranks = ThreadGalleryPositions.RankMediaView(media, shown);
        _mediaViewRanks = (media, shown, ranks);
        return ranks;
    }

    internal async Task<ThreadGalleryPositions?> ThreadPositionsForGalleryAsync(IReadOnlyList<MediaLibraryEntry> shown,
        IReadOnlyList<MediaLibraryTile> tiles, IReadOnlyList<MediaLibraryEntry> window, IReadOnlyList<GalleryEntry> entries,
        CancellationToken token)
    {
        ResourceId? thread = _mediaCountThread;
        if (!IsUnfilteredThreadMedia || shown.Any(entry => entry.Thread != thread)) return null;
        await _mediaCountTask.WaitAsync(token);
        if (thread != _mediaCountThread || !IsUnfilteredThreadMedia || _threadMedia is not { } media) return null;
        IEnumerable<MediaLibraryEntry> groupedOccurrences = tiles.Where(tile => tile.IsGroup)
            .SelectMany(tile => tile.Occurrences).Where(entry => entry.Thread == thread);
        return ThreadGalleryPositions.ForMediaView(media, MediaViewRanks(media, shown), window, entries, groupedOccurrences);
    }

    /// <summary>
    /// "Open in Media" / "Show in Media" of several threads: the thread set becomes the only filter (a clean view of these threads' media),
    /// like <see cref="ShowOnlyThread"/> does for one thread. An empty set is allowed and shows nothing, which the page then explains like any
    /// filter without a match.
    /// </summary>
    internal void ShowOnlyThreads(MediaThreadSet threads)
    {
        ArgumentNullException.ThrowIfNull(threads);
        ResetFilters();
        EditTerms(terms => MediaFilterTermSet.With(terms, MediaFilterTerm.InThreads(threads)));
    }

    /// <summary>The chip text of a thread set: "12 threads from Archive search" or "3 selected threads" (the plural forms of the language).</summary>
    internal static string ThreadSetChipText(MediaThreadSet threads) => threads.Origin == MediaThreadSetOrigin.ArchiveSearch
        ? Texts.Count("media.filter.threadsChip.archive", threads.Count) : Texts.Count("media.filter.threadsChip.selection", threads.Count);

    /// <summary>
    /// The tip of the chip: the titles of the first <see cref="ThreadSetTipTitles"/> threads of the set (the number of a thread the index has
    /// no title for), then "+N more" for the rest. Null for an empty set.
    /// </summary>
    internal string? ThreadSetTip(MediaThreadSet threads)
    {
        if (threads.Count == 0) return null;
        List<string> lines = new(ThreadSetTipTitles + 1);
        int more = 0;
        foreach (ResourceId thread in threads.Ordered)
        {
            if (BooruMediaIdentity.IsProviderNamespace(thread) && _filterOptions?.ThreadIds.Contains(thread) != true) continue;
            if (lines.Count < ThreadSetTipTitles)
                lines.Add(ThreadTitlePresentation.Display(thread, _filterOptions?.ThreadTitles.GetValueOrDefault(thread)));
            else more++;
        }
        if (more > 0) lines.Add(Texts.T("media.filter.threadsMore", more));
        return lines.Count == 0 ? null : string.Join('\n', lines);
    }
}
