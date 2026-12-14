using MeowChan.Desktop.WorkViews;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;

namespace MeowChan;

public partial class ArchivePage
{
    private ArchiveSearchSpec _query = new ArchiveSearchSpec();
    private sealed record InlineReplyState(string PostId, bool Loaded, int? Count,
        int Offset, IReadOnlyList<ArchiveQuote> Replies, string? Error);
    private sealed record InlineRepliesSnapshot(InlineReplyState[] Pages, KeyValuePair<string, bool>[] ManualChoices);
    private sealed record ReaderHistoryEntry(ResourceId Thread, ReaderAnchor? Anchor, ArchivedThreadView? View = null,
        InlineRepliesSnapshot? Replies = null, long Bytes = 0);

    private sealed class PostInteraction
    {
        internal Dictionary<string, InlineReplyState> Replies { get; } = new(StringComparer.Ordinal);
    }

    private PostInteraction _postInteraction = new();
    private ArchivedThreadView? _postInteractionThread;

    private static InlineReplyState ReplyState(ArchivePostRow row) => new(row.Id, row.RepliesLoaded,
        row.BacklinkCount, row.RepliesOffset, row.Replies.Select(reply => reply.Quote).ToArray(), row.RepliesError);

    private InlineRepliesSnapshot CaptureInlineReplyState()
    {
        IEnumerable<InlineReplyState> pages = _postInteraction.Replies.Values;
        if (ArchivePosts.ItemsSource is ReaderPostRows rows)
            pages = pages.Concat(rows.Materialized
                .Where(row => row.RepliesExpanded || row.RepliesLoaded || row.HasRepliesError).Select(ReplyState));
        return new(pages.ToArray(), _replyAutoExpand.CaptureManualChoices());
    }

    private void BeginPostInteraction(ResourceId? threadId, InlineRepliesSnapshot? restored)
    {
        _replyAutoExpand.Focus(null);
        _replyAutoExpand.SwitchThread(threadId);
        bool sameSnapshot = ReferenceEquals(_postInteractionThread, _thread);
        if (restored == null && sameSnapshot && ArchivePosts.ItemsSource is ReaderPostRows)
            restored = CaptureInlineReplyState();
        // A pending projection has no rows yet. Keep its seeded reply pages until the first rows are built.
        if (restored != null || !sameSnapshot || ArchivePosts.ItemsSource != null)
            _postInteraction = new();
        _postInteractionThread = _thread;
        if (restored == null) return;
        _replyAutoExpand.RestoreManualChoices(restored.ManualChoices);
        foreach (InlineReplyState state in restored.Pages) _postInteraction.Replies[state.PostId] = state;
    }

    private void RestorePostInteraction(ArchivePostRow row, PostInteraction interaction, ResourceId thread)
    {
        if (row.IsStub) return;
        // Rebuild the displayed reply cards against the current filter before expanding the saved pages.
        if (interaction.Replies.Remove(row.Id, out InlineReplyState? state))
        {
            if (state.Loaded)
            {
                ArchiveQuoteRow[] replies = state.Replies.Select(quote => ReplyCard(quote, thread)).ToArray();
                row.SetReplies(Array.AsReadOnly(replies), state.Count ?? replies.Length, state.Offset);
            }
            else if (state.Count.HasValue) row.SetBacklinkCount(state.Count.Value);
            row.SetRepliesError(state.Error);
        }
        if (ReferenceEquals(interaction, _postInteraction) && !row.SuppressReplyToggle)
            _replyAutoExpand.RestoreChoice(row);
    }
    private readonly LinkedList<ReaderHistoryEntry> _history = new();
    private readonly LinkedList<ReaderHistoryEntry> _forwardHistory = new();
    private (int Content, int Interaction, ReaderAnchor Anchor)? _quoteHistoryRestore;
    private ReaderAnchor? _backlinkOriginAnchor;
    private CancellationTokenSource? _referenceCancellation;
    private int _referenceRequest;
    private ArchivePostId? _backlinkPost;
    private int _referenceOffset;
    private int _referenceTotal;

    private void LocalizeSearch()
    {
        UpdateSuggestionHint();
        ArchiveSearchText.PlaceholderText = Texts.T(_threadStripApplied ? "archive.strip.searchHint" : "archive.searchHint");
        // Short placeholders; the visible label above each field names what it filters.
        ArchiveSourceFilter.PlaceholderText = Texts.T("media.filter.sourceKind.imageboard");
        ArchiveBoardFilter.PlaceholderText = Texts.T("archive.filter.all");
        foreach ((string field, string key) in new[] {
            ("ArchiveSourceFilter", "archive.filter.source"), ("ArchiveBoardFilter", "archive.filter.board"),
            ("ArchiveStateFilter", "archive.filter.state"), ("ArchiveTagChoice", "tags.filter.label"),
            ("ArchiveTagMode", "tags.filter.matchLabel"), ("ArchiveCaptureFilter", "archive.filter.capture"),
            ("ArchivePostsFilter", "archive.filter.content"), ("ArchiveWorkFilter", "archive.filter.work"),
            ("ArchiveSort", "archive.filter.sort") })
        {
            Control<TextBlock>(field + "Label").Text = Texts.T(key);
            // The tag picker names itself ("Add tag…", labelled by this label); the others carry the label as their name.
            if (field != "ArchiveTagChoice") AutomationProperties.SetName(Control<Control>(field), Texts.T(key));
        }
        UpdateArchiveFilterToggle();
        SetOptions("ArchiveStateFilter", "archive.allStates", "archive.sourceActive", "archive.sourceArchived", "archive.sourceMissing");
        SetOptions("ArchiveCaptureFilter", "archive.allCapture", "archive.captureEnabled", "archive.captureDisabled");
        SetOptions("ArchivePostsFilter", "archive.allContent", "archive.withPosts", "archive.withoutPosts");
        SetOptions("ArchiveWorkFilter", "gallery.allWork", "gallery.watching", "gallery.followup",
            "gallery.intervention", "gallery.completed", "gallery.stopped");
        SetOptions("ArchiveSort", "archive.latest", "archive.oldest", "archive.titleSort", "archive.relevanceSort");
        LocalizeTextScope();
        LocalizeSearchEditors(); UpdateAppliedFilters(); UpdateSuggestionHint();
        LocalizeThreadStripControls();
    }
    private void SetOptions(string name, params string[] keys)
    {
        ComboBox combo = Control<ComboBox>(name);
        int index = Math.Max(0, combo.SelectedIndex);
        _localizingSearchOptions = true;
        try
        {
            combo.ItemsSource = keys.Select(key => Texts.T(key)).ToArray();
            combo.SelectedIndex = index;
        }
        finally { _localizingSearchOptions = false; }
    }
    private async void OnSearchClick(object? sender, RoutedEventArgs e)
    {
        // AP2: in the File name and SHA-256 scopes the one Search button opens that scope's results.
        if (ArchiveScope != MeowChan.Desktop.Controls.SearchScope.Text) { RunArchiveScope(ArchiveScopedBox); return; }
        await ApplySearchAsync();
    }
    private async void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        // Enter in a source or board field with text adds it; the user sees the chip before searching.
        // Enter on an empty field or in the text field searches.
        if (sender is IdentitySuggestionBox editor && !string.IsNullOrWhiteSpace(editor.Text))
        { await AddIdentityAsync(ReferenceEquals(editor, ArchiveBoardFilter)); return; }
        await ApplySearchAsync();
    }
    internal async Task ApplySearchAsync()
    {
        if (IsFilenameSearchOpen || _busy || _ended || !CanRead) return;
        long validation = ++_searchValidationGeneration;
        // Leftover state, source or board input is added first, exactly like Enter in its field. Only an invalid
        // value stops the search; its message stays under that field alone while the field can be shown.
        AddChosenState();
        foreach (IdentitySuggestionBox editor in new[] { ArchiveSourceFilter, ArchiveBoardFilter })
        {
            if (await AddIdentityAsync(ReferenceEquals(editor, ArchiveBoardFilter))) continue;
            if (validation != _searchValidationGeneration || !DataValidationErrors.GetHasErrors(editor)) return;
            _invalidSearchEditor = editor;
            ShowSearchError(DataValidationErrors.GetErrors(editor)?.OfType<object>().FirstOrDefault()?.ToString() ?? string.Empty, validation);
            return;
        }
        if (validation != _searchValidationGeneration || _busy || _ended || !CanRead) return;
        try
        {
            ArchiveSearchRequest request = CreateSearchRequest(ReadSearchDraft());
            SearchEditorError(string.Empty);
            _showReader = false; UpdateLayoutMode();
            await LoadListAsync(NewListLoad(request));
        }
        catch (Exception exception) { ShowSearchError(exception.Message, validation); }
    }
    // A field error stands once, directly under its field. The line above the toolbar carries it only when
    // the field cannot show it (filter surface closed, field hidden) and for errors without a field.
    private void ShowSearchError(string message, long validation)
    {
        RevealSearchValidationError(validation); // Opens the filter surface for a field error.
        Control? field = _invalidSearchEditor == null ? null : ValidationFocusTarget(_invalidSearchEditor);
        bool underField = field != null && IsFilterSurfaceOpen && field.IsEffectivelyVisible
            && (DataValidationErrors.GetHasErrors(field) || DataValidationErrors.GetHasErrors(_invalidSearchEditor!));
        SearchEditorError(underField ? string.Empty : message);
    }
    private void ResetReferencesView()
    {
        _backlinkPost = null;
        _referenceOffset = 0;
        _referenceTotal = 0;
        ArchiveReferences.ItemsSource = null;
        ArchiveReferencesTitle.Text = string.Empty;
        ArchiveReferencesPage.Text = string.Empty;
        ArchiveReferencesNavigation.IsVisible = false;
        ShowReferencesTab(null);
        PreviousReferences.IsEnabled = false;
        NextReferences.IsEnabled = false;
    }
    private void CancelReferences()
    {
        ++_referenceRequest;
        _referenceCancellation?.Cancel();
        ResetReferencesView();
    }
    private async void OnQuoteClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ArchiveQuoteRow row }) await NavigateQuoteAsync(row);
    }
    internal async Task NavigateQuoteAsync(ArchiveQuoteRow row, bool reveal = true)
    {
        if (_ended || IsReaderDialogOpen || _busy || !CanRead || _openReader == null) return;
        ResourceId? originThread = _thread?.Summary.Id;
        ReaderAnchor? originAnchor = row.Backlink && ArchiveContentTabs.SelectedIndex == 2
            ? _backlinkOriginAnchor ?? CaptureQuoteHistoryAnchor() : CaptureQuoteHistoryAnchor();
        CancelReferences();
        CloseQuotePreview();
        int request = _referenceRequest;
        using CancellationTokenSource loading = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _referenceCancellation = loading;
        ClearOperationError("reference");
        try
        {
            await using ArchiveReader reader = await _openReader(loading.Token);
            ArchiveQuote quote = row.Backlink ? new ArchiveQuote(row.Quote.Origin, row.Quote.Origin, row.Label, null) : row.Quote;
            ArchiveQuoteResolution resolved = await reader.ResolveQuoteAsync(quote, loading.Token);
            if (_ended || request != _referenceRequest || originThread != _thread?.Summary.Id) return;
            if (resolved.State != ArchiveQuoteState.Captured || resolved.View == null || resolved.PostIndex == null)
            {
                Message(Texts.T("archive.quote" + resolved.State) + (row.Quote.Url == null ? "" : "\n" + row.Quote.Url));
                return;
            }
            _forwardHistory.Clear();
            if (_thread is { } current)
            {
                // Keep the existing way back across threads. The sequence of posts inside
                // the thread we are leaving belongs to that visit only.
                if (current.Summary.Id != resolved.View.Summary.Id)
                    while (_history.Last is { Value: var entry } && entry.Thread == current.Summary.Id)
                        _history.RemoveLast();
                PushQuoteHistory(_history, current, originAnchor);
            }
            string postId = resolved.Post!.PostId;
            ShowCapturedView(resolved.View, postId);
            int content = _contentRequest;
            bool Current() => !_ended && request == _referenceRequest && content == _contentRequest;
            if (reveal) await RevealPostAsync(postId, Current);
            await FocusPostAsync(postId, null, stillRequested: Current);
            if (Current()) _ = FlashPostAsync(postId);
        }
        catch (OperationCanceledException) when (loading.IsCancellationRequested) { }
        catch (Exception exception) { if (!_ended && request == _referenceRequest) OperationMessage("reference", UserFacingError.Report(exception, "Opening an archive reference"), true); }
        finally { if (ReferenceEquals(_referenceCancellation, loading)) _referenceCancellation = null; }
    }
    /// <summary>
    /// The large reader's entry for a thread (the "Large reader" button, Enter and double-click on a row, the menu entries, Downloads): the embedded
    /// reader's own thread keeps its selected post and scroll place (the same anchor live refresh keeps); another thread starts
    /// at its first post, a jump of any kind (a quote, "Show in thread", a bookmark) goes its own way and wins over both.
    /// <paramref name="openReader"/> moves the pane to the large reader; the place is taken before that, while the pane still lies where the user left it.
    /// </summary>
    internal Task OpenReaderOnThreadAsync(ResourceId id, Action openReader, ArchivedThreadView? preparedThread = null)
    {
        ArgumentNullException.ThrowIfNull(openReader);
        ReaderAnchor? kept = !_largeReader && !_busy && !_ended && _thread?.Summary.Id == id ? CaptureReaderAnchor() : null;
        if (kept == null && _selectedThread != id)
        {
            ArchiveContentTabs.SelectedItem = ArchivePostsTab;
            OfferSidebarVideo(null, null);
        }
        openReader();
        return LoadThreadAsync(id, resetPage: kept == null, preparedThread, null, entryAnchor: kept);
    }

    internal async Task<bool> OpenReaderAtPostAsync(ArchivedThreadView view, string postId, Func<bool> openReader, Func<bool> filtersCurrent)
    {
        if (_ended || IsFilenameSearchOpen || _busy || !_available || view.FindPostIndex(postId) < 0 || !filtersCurrent() || !openReader())
            return false;
        ClearQuoteHistory();
        CancelReferences();
        ShowCapturedView(view, postId);
        bool Current() => !_ended && _largeReader && ReferenceEquals(_thread, view) && filtersCurrent();
        if (_projectionReady is { } pending) await pending.Task;
        bool Shown() => Current() && Projection?.IsConcealed(postId) != true;
        if (!Shown()) return false;
        await RestoreReaderAnchorAsync(new ReaderAnchor(view.Summary.Id, postId, 0, postId), stillRequested: Shown);
        return Shown();
    }

    // Explicit jumps reveal the target even when the current reader view conceals it.
    private async Task<bool> ShowExactArchivedPostAsync(ArchivedThreadView view, string postId,
        CancellationToken token, MeowChan.Persistence.PostBookmarkTextAnchor? textAnchor = null)
    {
        ClearQuoteHistory();
        CancelReferences();
        ShowCapturedView(view, postId);
        int shownRequest = _contentRequest;
        int interaction = _readerInteractionRevision;
        bool Current() => !_ended && !token.IsCancellationRequested && shownRequest == _contentRequest
            && ReferenceEquals(_thread, view) && interaction == _readerInteractionRevision;
        await RevealPostAsync(postId, Current);
        await RestoreReaderAnchorAsync(new ReaderAnchor(view.Summary.Id, postId, 0, postId), stillRequested: Current);
        if (textAnchor != null && Current()) await ShowBookmarkTextAsync(new(view.Summary.Id, postId), textAnchor, Current);
        return !_ended && shownRequest == _contentRequest && ReferenceEquals(_thread, view);
    }

    private void ShowCapturedView(ArchivedThreadView view, string? postId) => ShowCapturedViewWithReplies(view, postId, null);

    private void ShowCapturedViewWithReplies(ArchivedThreadView view, string? postId, InlineRepliesSnapshot? replies)
    {
        _readerProjectionParked = false;
        _parkedReaderAnchor = null;
        InvalidateFilenameSearch();
        if (_unreadMark?.Thread != view.Summary.Id) _unreadMark = null;
        ++_contentRequest;
        BeginContentFeedback();
        _contentCancellation?.Cancel();
        CancelMediaLoad();
        ClosePreview();
        _selectedThread = view.Summary.Id;
        CloseThreadFind();
        _thread = view;
        ReaderSnapshotLoaded();
        _readerPostId = null;
        _projectionSelectionPost = postId;
        _postsAnchorOnShow = null;
        _assets = Array.Empty<ArchiveAssetRow>();
        _showReader = true;
        RenderThreadWithReplies(replies);
        UpdateLayoutMode();
        ArchiveContentTabs.SelectedIndex = 0;
        Message(string.Empty);
        MediaLoadTask = LoadMediaAsync(view);
    }
    // The visible origin is the page name. The tooltip keeps the localized return action and its shortcut.
    private string? _readerCloseTargetKey;

    internal string ReaderCloseLabel => _readerCloseTargetKey is { } key ? Texts.T(key) : CommandCatalog.Label("reader.close");

    internal void SetReaderCloseTarget(string? textKey)
    {
        if (_readerCloseTargetKey == textKey) return;
        _readerCloseTargetKey = textKey;
        ApplyReaderCloseLabel();
    }

    private void ApplyReaderCloseLabel()
    {
        if (_readerCloseTargetKey is { } key)
        {
            CommandBindings.ApplyLabeled(ArchiveCloseReader, "reader.close", Texts.T(key));
            if (ArchiveCloseReader.Content is IconLabel label) label.LabelGap = WorkspaceMetrics.IconTextGapCompact;
        }
        else CommandBindings.Apply(ArchiveCloseReader, "reader.close", iconWithLabel: true);
    }

    private void PushQuoteHistory(LinkedList<ReaderHistoryEntry> history, ArchivedThreadView thread, ReaderAnchor? anchor)
    {
        long budget = ReaderProjectionLimit;
        long bytes = budget > 0 ? ReaderProjectionMemory.Estimate(thread) : 1;
        InlineRepliesSnapshot? replies = bytes <= budget ? CaptureInlineReplyState() : null;
        if (replies != null)
            bytes += (long)replies.ManualChoices.Length * 128
                + replies.Pages.Sum(page => 128 + page.Replies.Count * 512L);
        ReaderHistoryEntry entry = bytes <= budget ? new(thread.Summary.Id, anchor, thread, replies, bytes)
            : new(thread.Summary.Id, anchor);
        if (history.Count == 32) history.RemoveFirst();
        history.AddLast(entry);
        long remaining = TrimQuoteHistory(history, budget);
        TrimQuoteHistory(ReferenceEquals(history, _history) ? _forwardHistory : _history, remaining);
    }

    private static long TrimQuoteHistory(LinkedList<ReaderHistoryEntry> history, long budget)
    {
        for (LinkedListNode<ReaderHistoryEntry>? node = history.Last; node != null; node = node.Previous)
        {
            ReaderHistoryEntry entry = node.Value;
            if (entry.Bytes > budget) node.Value = new(entry.Thread, entry.Anchor);
            else budget -= entry.Bytes;
        }
        return budget;
    }

    private void ClearQuoteHistory()
    {
        _history.Clear();
        _forwardHistory.Clear();
    }

    // A second history step can arrive while the first is still laying out. Keep
    // its requested position until the virtualized viewport has settled.
    private ReaderAnchor? CaptureQuoteHistoryAnchor() => _quoteHistoryRestore is { } restore
        && restore.Content == _contentRequest && restore.Interaction == _readerInteractionRevision
        ? restore.Anchor : CaptureReaderAnchor();

    private bool CanNavigateQuoteHistory => !_busy && !_ended && _showReader && _thread != null && !IsReaderDialogOpen;

    // The toolbar may keep these actions under More. The shortcuts follow the history itself.
    internal bool CanGoHistoryBack => CanNavigateQuoteHistory && _history.Last != null;
    internal bool CanGoHistoryForward => CanNavigateQuoteHistory && _forwardHistory.Last != null;

    private void UpdateQuoteHistoryActions()
    {
        ArchiveHistoryBack.IsVisible = _history.Count > 0;
        ArchiveHistoryBack.IsEnabled = CanGoHistoryBack;
        ArchiveHistoryForward.IsVisible = _forwardHistory.Count > 0;
        ArchiveHistoryForward.IsEnabled = CanGoHistoryForward;
    }

    private void OnHistoryBack(object? sender, RoutedEventArgs e) => GoHistoryBackByShortcut();
    private void OnHistoryForward(object? sender, RoutedEventArgs e) => GoHistoryForwardByShortcut();

    internal void GoHistoryBackByShortcut() =>
        OpenActions.Start(() => NavigateQuoteHistoryAsync(forward: false), "reader.history-back");

    internal void GoHistoryForwardByShortcut() =>
        OpenActions.Start(() => NavigateQuoteHistoryAsync(forward: true), "reader.history-forward");

    private async Task NavigateQuoteHistoryAsync(bool forward)
    {
        LinkedList<ReaderHistoryEntry> source = forward ? _forwardHistory : _history;
        if (!CanNavigateQuoteHistory || _thread is not { } current || source.Last is not { Value: var target }) return;
        CancelReferences();
        CloseQuotePreview();
        ArchivedThreadView? targetView = target.View ?? (target.Thread == current.Summary.Id
            ? current : await ReadQuoteHistoryViewAsync(target.Thread));
        if (targetView == null || !CanNavigateQuoteHistory || !ReferenceEquals(_thread, current)
            || !ReferenceEquals(source.Last?.Value, target)) return;
        source.RemoveLast();
        if (target.Thread == current.Summary.Id)
            PushQuoteHistory(forward ? _history : _forwardHistory, current, CaptureQuoteHistoryAnchor());
        else _forwardHistory.Clear();
        ShowCapturedViewWithReplies(targetView, target.Anchor?.SelectedPostId ?? target.Anchor?.PostId, target.Replies);
        int content = _contentRequest;
        if (target.Anchor is { } anchor)
        {
            _quoteHistoryRestore = (content, _readerInteractionRevision, anchor);
            try { await RestoreReaderAnchorAsync(anchor); }
            finally { if (_quoteHistoryRestore?.Content == content) _quoteHistoryRestore = null; }
        }
        if (!_ended && content == _contentRequest) ReaderPositionChanged(deliberate: true);
    }

    private async Task<ArchivedThreadView?> ReadQuoteHistoryViewAsync(ResourceId thread)
    {
        if (_openReader == null) return null;
        using CancellationTokenSource loading = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _referenceCancellation = loading;
        try
        {
            await using ArchiveReader reader = await _openReader(loading.Token);
            ArchivedThreadView? view = await reader.ReadThreadAsync(thread, loading.Token);
            return loading.IsCancellationRequested ? null : view;
        }
        catch (OperationCanceledException) when (loading.IsCancellationRequested) { return null; }
        catch (Exception exception)
        {
            if (!_ended && !loading.IsCancellationRequested)
                OperationMessage("reference", UserFacingError.Report(exception, "Opening archive history"), true);
            return null;
        }
        finally { if (ReferenceEquals(_referenceCancellation, loading)) _referenceCancellation = null; }
    }
    /// <summary>
    /// The References tab exists only while captured replies are listed. A known count above zero shows it as "References (n)";
    /// null hides it (or, with present, keeps it shown while the list loads); zero hides it.
    /// </summary>
    private void ShowReferencesTab(int? total, bool present = false)
    {
        _referencesCount = total;
        bool show = present || total is > 0;
        if (!show && ArchiveContentTabs.SelectedItem == ArchiveReferencesTab) ArchiveContentTabs.SelectedIndex = 0;
        WorkViewGate.Apply(ArchiveReferencesTab, ArchiveWorkView, show); // data access: shown in every view whenever it has replies
        ArchiveReferencesTab.Header = ReferencesTabHeader();
    }
    private int? _referencesCount;
    private string ReferencesTabHeader() => _referencesCount is > 0 and var count
        ? Texts.T("archive.referencesCount", count.ToString(Texts.Culture)) : Texts.T("archive.references");
    internal async Task LoadBacklinksAsync(ArchivePostId post, int offset = 0)
    {
        if (_busy || _ended || !CanRead || _openReader == null) return;
        int request = ++_referenceRequest;
        _referenceCancellation?.Cancel();
        using CancellationTokenSource loading = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _referenceCancellation = loading;
        // A page turn must not replace the only rollback state with another loading state.
        PreviousReferences.IsEnabled = false;
        NextReferences.IsEnabled = false;
        ClearOperationError("reference");
        ArchivePostId? previousPost = _backlinkPost;
        int previousOffset = _referenceOffset;
        int? previousCount = _referencesCount;
        _backlinkPost = post;
        _referenceOffset = offset;
        ShowReferencesTab(null, present: true); // present while loading, so the selection below is a visible tab
        ArchiveContentTabs.SelectedIndex = 2;
        ArchiveReferencesTitle.Text = Texts.T("archive.loading");
        try
        {
            await using ArchiveReader reader = await _openReader(loading.Token);
            ArchiveQuotePage result = await reader.GetBacklinksAsync(post, offset, BacklinksPageSize, loading.Token);
            if (_ended || request != _referenceRequest) return;
            _referenceTotal = result.TotalCount;
            ArchiveReferences.ItemsSource = result.Items.Select(quote => new ArchiveQuoteRow(quote, true)).ToArray();
            ArchiveReferencesTitle.Text = Texts.T(result.TotalCount == 0 ? "archive.noBacklinks" : "archive.backlinks", post.PostId);
            ArchiveReferencesPage.Text = PageLabel(_referenceOffset, _referenceTotal, BacklinksPageSize);
            // A5: no "0–0 of 0" pager under an empty reference list.
            ArchiveReferencesNavigation.IsVisible = _referenceTotal > 0;
            // A post nobody replied to has nothing to list: the tab goes away and the reader shows the posts again.
            ShowReferencesTab(_referenceTotal);
            if (_referenceTotal == 0) ArchiveContentTabs.SelectedIndex = 0;
        }
        catch (OperationCanceledException) when (loading.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (!_ended && request == _referenceRequest)
            {
                if (previousPost == post && previousCount is > 0)
                {
                    _referenceOffset = previousOffset;
                    ArchiveReferencesTitle.Text = Texts.T("archive.backlinks", post.PostId);
                    ShowReferencesTab(previousCount);
                }
                else ResetReferencesView();
                OperationMessage("reference", UserFacingError.Report(exception, "Opening an archive reference"), true);
            }
        }
        finally
        {
            if (ReferenceEquals(_referenceCancellation, loading))
            {
                _referenceCancellation = null;
                if (!_ended && request == _referenceRequest && _referenceTotal > 0)
                {
                    PreviousReferences.IsEnabled = _referenceOffset > 0;
                    NextReferences.IsEnabled = _referenceOffset + BacklinksPageSize < _referenceTotal;
                }
            }
        }
    }
    private async void OnPreviousReferences(object? sender, RoutedEventArgs e)
    { if (_referenceCancellation == null && _backlinkPost is { } post && _referenceOffset > 0) await LoadBacklinksAsync(post, Math.Max(0, _referenceOffset - BacklinksPageSize)); }
    private async void OnNextReferences(object? sender, RoutedEventArgs e)
    { if (_referenceCancellation == null && _backlinkPost is { } post && _referenceOffset + BacklinksPageSize < _referenceTotal) await LoadBacklinksAsync(post, _referenceOffset + BacklinksPageSize); }
}
