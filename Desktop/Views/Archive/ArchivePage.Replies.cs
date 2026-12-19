using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;

namespace MeowChan;

public partial class ArchivePage
{
    // InlineReplyPageSize, ReplyCardMaxLines and ReplyCardMaxCharacters are clamped instance properties (ArchivePage.ReaderLimits.cs).
    private CancellationTokenSource? _inlineRepliesCancellation;
    private readonly HashSet<Task> _inlineReplyReads = new();
    private bool _inlineRepliesStopped;
    private bool _loadingReplyCounts;
    private ReaderPreviewReservation.PostWindow _inlineReplyWindow;
    private ReaderPreviewReservation.PostWindow _visibleInlineReplyWindow;
    private ArchivedThreadView? _replyCountSnapshot;
    private IReadOnlyDictionary<string, int>? _legacyReplyCounts;
    internal Task InlineReplyCountsTask { get; private set; } = Task.CompletedTask;
    internal Func<ResourceId, IReadOnlyList<string>, CancellationToken, Task>? BeforeInlineReplyCountsPublicationAsync { get; set; }

    private void SwitchReplyCountSnapshot()
    {
        if (ReferenceEquals(_replyCountSnapshot, _thread)) return;
        _replyCountSnapshot = _thread;
        _legacyReplyCounts = null;
    }

    private void BeginInlineReplies(ReaderPostRows? rows)
    {
        if (rows is { Count: > 0 } && _openReader != null && CanRead && !_ended && !_inlineRepliesStopped)
            _inlineRepliesCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
    }

    // A previous row generation can still be releasing its reader after cancellation.
    internal Task StopInlineRepliesAsync()
    {
        _inlineRepliesStopped = true;
        CancelInlineReplies();
        return Task.WhenAll(_inlineReplyReads);
    }

    private async Task TrackInlineReplyReadAsync(Task read)
    {
        _inlineReplyReads.Add(read);
        try { await read; }
        finally { _inlineReplyReads.Remove(read); }
    }

    private void CancelInlineReplies()
    {
        _inlineRepliesCancellation?.Cancel();
        _inlineRepliesCancellation?.Dispose();
        _inlineRepliesCancellation = null;
        _loadingReplyCounts = false;
        _inlineReplyWindow = default;
        _visibleInlineReplyWindow = default;
        _replyAutoExpand.CloseAutomatic();
    }

    private void RequestInlineReplyCounts(ReaderPostRows source, ReaderPreviewReservation.PostWindow window,
        ReaderPreviewReservation.PostWindow visibleWindow)
    {
        _inlineReplyWindow = window;
        _visibleInlineReplyWindow = visibleWindow;
        UpdateVisibleReplyExpansions(source, visibleWindow);
        if (_loadingReplyCounts || _inlineRepliesCancellation is not { } loading || _thread is not { } snapshot) return;
        List<ArchivePostRow> pending = new();
        // GetBacklinkCountsAsync accepts at most 500 IDs per read. A larger viewport is picked up in the next pass.
        for (int index = window.Start; index < window.End && pending.Count < 500; index++)
        {
            ArchivePostRow row = source[index];
            if (!row.IsStub && !row.SuppressReplyToggle && row.BacklinkCount == null && !row.HasRepliesError && !row.RepliesLoading)
                pending.Add(row);
        }
        if (pending.Count == 0) return;
        _loadingReplyCounts = true;
        InlineReplyCountsTask = TrackInlineReplyReadAsync(
            LoadInlineReplyCountsAsync(source, pending, snapshot.Summary.Id, loading.Token));
    }

    private async Task LoadInlineReplyCountsAsync(ReaderPostRows source, List<ArchivePostRow> pending, ResourceId thread,
        CancellationToken token)
    {
        bool InWindow(ArchivePostRow row) => _inlineReplyWindow.Contains(source.IndexOf(row));
        try
        {
            string[] ids = pending.Select(row => row.Id).ToArray();
            IReadOnlyDictionary<string, int> counts;
            if (_legacyReplyCounts is { } cached) counts = cached;
            else
            {
                await using ArchiveReader reader = await _openReader!(token);
                counts = reader.HasIndexedBacklinks
                    ? await reader.GetBacklinkCountsAsync(thread, ids, token)
                    : await reader.GetThreadBacklinkCountsAsync(thread, token);
                if (!InlineReplyRowsCurrent(source, token)) return;
                // Schema 1 scans the archive. Later viewport windows reuse the counts for this reader generation.
                if (!reader.HasIndexedBacklinks) _legacyReplyCounts = counts;
            }
            if (!InlineReplyRowsCurrent(source, token)) return;
            if (BeforeInlineReplyCountsPublicationAsync is { } beforePublication) await beforePublication(thread, ids, token);
            if (!InlineReplyRowsCurrent(source, token)) return;
            ArchivePostRow[] applicable = pending.Where(InWindow).ToArray();
            if (applicable.Length == 0) return;
            Func<Task>? restoreLayout = CaptureReaderCountLayoutCorrection();
            foreach (ArchivePostRow row in applicable)
                if (row.BacklinkCount == null) row.SetBacklinkCount(counts.GetValueOrDefault(row.Id));
            UpdateFocusedReplies();
            UpdateVisibleReplyExpansions(source, _visibleInlineReplyWindow);
            foreach (ArchivePostRow row in applicable)
                if (ArchivePosts.ContainerFromItem(row) != null) LoadExpandedReplies(row);
            if (restoreLayout != null) await restoreLayout();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (!InlineReplyRowsCurrent(source, token)) return;
            foreach (ArchivePostRow row in pending)
                if (row.BacklinkCount == null && InWindow(row)) row.SetRepliesError(exception.Message);
        }
        finally
        {
            if (InlineReplyRowsCurrent(source, token))
            {
                _loadingReplyCounts = false;
                SchedulePreviewPrefetch();
            }
        }
    }

    private bool InlineReplyRowsCurrent(ReaderPostRows rows, CancellationToken token)
        => !_ended && !token.IsCancellationRequested && ReferenceEquals(rows, ArchivePosts.ItemsSource);

    // The header counter opens and closes the nested reply cards; the first opening loads the first page.
    private async void OnReplyToggleClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ArchivePostRow row }) await SetRepliesExpandedAsync(row, !row.RepliesExpanded);
    }

    internal async Task SetRepliesExpandedAsync(ArchivePostRow row, bool open)
    {
        if (_ended || ArchivePosts.ItemsSource is not ReaderPostRows rows || rows.IndexOf(row) < 0) return;
        // A neighboring card's expansion must preserve the reading anchor, which can differ from selection.
        Func<Task>? restore = !ReaderJumpOwnsScroll
            ? CaptureReaderCountLayoutCorrection(firstVisible: !ReferenceEquals(ArchivePosts.SelectedItem, row)) : null;
        _replyAutoExpand.RememberChoice(row, open);
        if (restore != null) await restore();
        if (open && !row.RepliesLoaded) await LoadInlineRepliesAsync(row);
    }
    private async void OnMoreRepliesClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ArchivePostRow row }) await LoadInlineRepliesAsync(row);
    }

    private void LoadExpandedReplies(ArchivePostRow row)
    {
        if (row is { RepliesExpanded: true, HasBacklinks: true, RepliesLoaded: false, RepliesLoading: false, HasRepliesError: false })
            OpenActions.Start(() => LoadInlineRepliesAsync(row), "archive.reader.replies");
    }

    private Task LoadInlineRepliesAsync(ArchivePostRow row) =>
        TrackInlineReplyReadAsync(ReadInlineRepliesAsync(row));

    private async Task ReadInlineRepliesAsync(ArchivePostRow row)
    {
        // The current rows can still read replies while a write is pending.
        if (_ended || _inlineRepliesStopped || !CanRead || _openReader == null || _thread == null || row.RepliesLoading ||
            ArchivePosts.ItemsSource is not ReaderPostRows rows || rows.IndexOf(row) < 0) return;
        ResourceId thread = _thread.Summary.Id;
        _inlineRepliesCancellation ??= CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        CancellationToken token = _inlineRepliesCancellation.Token;
        bool Current() => InlineReplyRowsCurrent(rows, token) && rows.IndexOf(row) >= 0;
        int loadedBefore = row.Replies.Count;
        row.SetRepliesLoading(true);
        row.SetRepliesError(null);
        Func<Task>? restore = null;
        try
        {
            await using ArchiveReader reader = await _openReader(token);
            ArchiveQuotePage page = await reader.GetBacklinksAsync(new ArchivePostId(thread, row.Id),
                loadedBefore, InlineReplyPageSize, token);
            // A history restore may have put loaded pages on the row while this one was on its way; its offset is then stale.
            if (!Current() || row.Replies.Count != loadedBefore) return;
            bool selected = ReferenceEquals(ArchivePosts.SelectedItem, row);
            if (!ReaderJumpOwnsScroll && (row.RepliesExpanded || selected && _replyAutoExpand.Enabled))
                restore = CaptureReaderCountLayoutCorrection(firstVisible: !selected || _readerReplyExpansion == Config.ReaderRepliesAlways);
            row.SetReplies(Array.AsReadOnly(row.Replies.Concat(page.Items.Select(quote => ReplyCard(quote, thread))).ToArray()),
                page.TotalCount, page.Offset);
            if (selected) UpdateFocusedReplies();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (Current())
            {
                if (!ReaderJumpOwnsScroll && row.RepliesExpanded)
                    restore = CaptureReaderCountLayoutCorrection(firstVisible: !ReferenceEquals(ArchivePosts.SelectedItem, row)
                        || _readerReplyExpansion == Config.ReaderRepliesAlways);
                row.SetRepliesError(exception.Message);
            }
        }
        finally
        {
            if (Current())
            {
                row.SetRepliesLoading(false);
            }
        }
        if (restore != null) await restore();
    }

    // A reply of this thread becomes a card with its header and the first lines of its text; a reply from another
    // thread (or one that was never captured) keeps the plain reference.
    private ArchiveQuoteRow ReplyCard(ArchiveQuote quote, ResourceId thread)
    {
        ArchiveQuoteRow row = new(quote, true, thread);
        if (PreviewPost(row) is not { } post) return row;
        (string header, string excerpt) = ArchivePresentation.PostExcerpt(post, ReplyCardMaxLines, ReplyCardMaxCharacters,
            ReaderDateStyle, ExcerptOpeningPostAt(row), DateTimeOffset.Now, includeNumber: false);
        return row with { ReplyHeader = header, ReplyExcerpt = PostFilterReplyExcerpt(post, excerpt) };
    }
}
