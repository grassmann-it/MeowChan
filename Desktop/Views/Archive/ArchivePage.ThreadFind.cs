using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using System.Linq;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.WorkViews;

namespace MeowChan;

public partial class ArchivePage
{
    private CancellationTokenSource? _threadFindCancellation;
    private long _threadFindRequest;
    private ReaderThreadFindIndex? _threadFindResult;
    private ReaderPostProjection? _threadFindProjection;
    private HashSet<string>? _threadFindRevealedSpoilers;
    private int _threadFindCursor = -1;
    private CancellationTokenSource? _threadFindDebounce;
    private int _threadFindPendingMove;
    private bool _threadFindSyncingSelection;
    private string _threadFindStatus = "readerFind.ready";
    internal Task ThreadFindTask { get; private set; } = Task.CompletedTask;
    // Typing waits this long before one search starts; Enter, option and filter clicks and history picks start at once. Zero: no wait.
    internal TimeSpan ThreadFindDebounce { get; set; } = TimeSpan.FromMilliseconds(140);

    private void InitializeThreadFind()
    {
        // One local tunnel registration, before native Button.Enter click handling.
        // No XAML bubble registration and no handledEventsToo replay after a click.
        ReaderFindBar.AddHandler(KeyDownEvent,
            OnThreadFindKeyDown, RoutingStrategies.Tunnel);
        ReaderFindQuery.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty) ScheduleThreadFindSearch();
        };
        ReaderFindDetails.AddHandler(KeyDownEvent, OnThreadFindKeyDown, RoutingStrategies.Tunnel);
        ReaderFindResults.ItemTemplate = new FuncDataTemplate<int?>((item, _) =>
            item is int index ? BuildThreadFindRow(index) : new Control());
        ListRowActions.OnActivate(ReaderFindResults, ActivateSelectedThreadFindRow);
        // A click on a hit row jumps straight to it; programmatic selection (cursor sync) does not.
        ReaderFindResults.SelectionChanged += (_, _) =>
        {
            if (!_threadFindSyncingSelection && ReaderFindResults.IsVisible) ActivateThreadFindHit(ReaderFindResults.SelectedIndex);
        };
        InitializeThreadFindBar();
        VisibleThreadProjectionChanged += (_, _) => RefreshThreadFindVisibility();
        WireThreadToolsRow();
        LocalizeThreadFind();
    }

    // Find and Tags share a host. Each surface owns its close button.
    private void WireThreadToolsRow()
    {
        WorkViewMoreSurface.PrepareKeyboardToggle(ReaderFindOpen);
        WorkViewMoreSurface.PrepareKeyboardToggle(ReaderTagsOpen);
        void OnChange(object? sender, Avalonia.AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Avalonia.Visual.IsVisibleProperty) UpdateThreadToolsRow();
        }
        ReaderFindBar.PropertyChanged += OnChange;
        ReaderTagBar.PropertyChanged += OnChange;
        // F17: Escape on either toggle closes the open groups; a click on the Tags toggle is handled in Tags.cs, the state is synced after it.
        ReaderFindOpen.AddHandler(KeyDownEvent, OnThreadToolsCloseKeyDown, RoutingStrategies.Tunnel);
        ReaderTagsOpen.AddHandler(KeyDownEvent, OnThreadToolsCloseKeyDown, RoutingStrategies.Tunnel);
        ReaderTagsOpen.Click += (_, _) => UpdateThreadToolsRow();
    }

    private void UpdateThreadToolsRow()
    {
        if (_ended) return;
        bool find = ReaderFindBar.IsVisible, tags = ReaderTagBar.IsVisible;
        ReaderToolsRow.IsVisible = find || tags;
        ReaderTagDetails.IsVisible = tags;
        // The toolbar toggles tint the active button and keep its icon. The accessible name and tip also report the open state.
        ReaderFindOpen.IsChecked = find;
        ReaderTagsOpen.IsChecked = tags;
        PopupToggle.Present(ReaderFindOpen, find);
        PopupToggle.Present(ReaderTagsOpen, tags);
        string open = Texts.T("readerTool.stateOpen");
        Avalonia.Automation.AutomationProperties.SetName(ReaderFindOpen, CommandCatalog.Label("reader.find") + (find ? ", " + open : ""));
        SetReaderActionTip(ReaderFindOpen, ReaderFindTip());
        SetReaderActionTip(ReaderTagsOpen, ReaderTagsTip());
    }

    private bool IsThreadToolsCloseSource(object? source) => source is Avalonia.Visual visual
        && visual.GetSelfAndVisualAncestors().Any(v => ReferenceEquals(v, ReaderFindOpen) || ReferenceEquals(v, ReaderTagsOpen));

    private void CloseThreadTools()
    {
        bool tags = ReaderTagBar.IsVisible;
        if (ReaderFindBar.IsVisible) CloseThreadFind();
        if (tags) CloseTagBar(restoreFocus: true);
    }

    // Escape on either toolbar toggle closes the open groups.
    private void OnThreadToolsCloseKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _ended || ShortcutService.IsCapturing || IsReaderDialogOpen
            || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || !IsThreadToolsCloseSource(e.Source)
            || !(ReaderFindBar.IsVisible || ReaderTagBar.IsVisible)) return;
        e.Handled = true;
        CloseThreadTools();
    }

    internal bool IsThreadFindSource(object? source) => source is Avalonia.Visual visual
        && visual.GetSelfAndVisualAncestors().Contains(ReaderFindSurface);

    internal static bool ReaderInputIsComposing(object? source) => source is Avalonia.Visual visual
        && visual.GetSelfAndVisualAncestors().OfType<TextBox>().FirstOrDefault() is { } editor
        && editor.GetVisualDescendants().OfType<TextPresenter>().Any(presenter => !string.IsNullOrEmpty(presenter.PreeditText));

    // Test seam: lets a harness make the one index build fail without touching real data.
    internal Func<ArchivedThreadView, string, CancellationToken, ReaderThreadFindIndex>? ThreadFindIndexFactory { get; set; }

    private void OnThreadFindToggleClick(object? sender, RoutedEventArgs e)
    {
        ToggleThreadFind(e);
        UpdateThreadToolsRow();
    }

    private bool ToggleThreadFind(RoutedEventArgs e)
    {
        if (_ended || IsReaderDialogOpen || _thread == null) return false;
        if (ReaderFindBar.IsVisible) DismissThreadFind();
        else
        {
            if (_busy) return false;
            OnOpenThreadFind(null, e);
        }
        return true;
    }

    private void DismissThreadFind()
    {
        CloseThreadFind();
        FocusSelectedPostOrList();
    }

    private void OnOpenThreadFind(object? sender, RoutedEventArgs e)
    {
        if (_ended || _busy || IsReaderDialogOpen || _thread == null) return;
        // AP2: "Find in saved thread" and its reader.find shortcut always open the bar in the Text scope; the
        // scope chip switches to File name or SHA-256 while it stays open.
        ReaderFindScope.Scope = SearchScope.Text;
        ReaderFindBar.IsVisible = true;
        // Opening is explicit; asynchronous completion and hit navigation never take focus.
        ReaderFindQuery.Focus();
        ThreadFindTask = SearchThreadFindAsync();
    }

    private void CloseThreadFind()
    {
        RememberThreadFindQuery();
        CancelThreadFindDebounce();
        _threadFindPendingMove = 0;
        ++_threadFindRequest;
        _threadFindCancellation?.Cancel();
        _threadFindResult = null;
        _threadFindProjection = null;
        _threadFindRevealedSpoilers = null;
        _threadFindCursor = -1;
        ClearFindHighlight();
        ReaderFindListToggle.IsChecked = false;
        _threadFindStatus = "readerFind.ready";
        ReaderFindCarryOffer.Hide();
        ReaderFindBar.IsVisible = false;
        LocalizeThreadFind();
    }

    private bool AcceptThreadFind(long request, ReaderThreadFindIndex result) => !_ended
        && request == _threadFindRequest && ReaderFindBar.IsVisible && ReaderScope == SearchScope.Text
        && string.Equals(result.Query, ReaderFindQuery.Text, StringComparison.Ordinal)
        && result.Options == CurrentThreadFindOptions()
        && _thread != null && result.Matches(_thread.Summary.Id, _thread.Summary.Revision);

    // Validate the original input, not a prefix truncated by TextBox.MaxLength.
    // Length is UTF-16 code units; do not trim, normalize or alter query semantics.
    internal static string ThreadFindQueryStatus(string query) => query.Length > 512 || query.IndexOf('\0') >= 0
        ? "readerFind.invalid" : query.Length == 0 ? "readerFind.ready" : "readerFind.searching";

    private void RefreshThreadFindVisibility()
    {
        if (!_ended && ReaderFindBar.IsVisible && ReaderScope == SearchScope.Text)
            ThreadFindTask = SearchThreadFindAsync();
    }

    private void RefreshThreadFindSpoilers()
    {
        if (_threadFindRevealedSpoilers is { } revealed
            && !revealed.SetEquals(CaptureReaderRevealedSpoilers()))
            RefreshThreadFindVisibility();
    }

    private async Task SearchThreadFindAsync()
    {
        long request = ++_threadFindRequest;
        _threadFindCancellation?.Cancel();
        _threadFindResult = null;
        _threadFindProjection = null;
        _threadFindRevealedSpoilers = null;
        _threadFindCursor = -1;
        ClearFindHighlight();
        var thread = _thread;
        string query = ReaderFindQuery.Text ?? "";
        var projection = VisibleThreadProjection;
        var options = CurrentThreadFindOptions();
        _threadFindStatus = ThreadFindQueryStatus(query);
        // No text but an active filter is a real search: every matching visible post counts once.
        if (_threadFindStatus == "readerFind.ready" && options.HasFilters) _threadFindStatus = "readerFind.searching";
        if (_threadFindStatus is "readerFind.ready" or "readerFind.invalid") _threadFindPendingMove = 0;
        if (_threadFindStatus == "readerFind.searching" && projection == null)
            _threadFindStatus = "readerFind.waitForView";
        LocalizeThreadFind();
        if (_ended || thread == null || projection == null || _threadFindStatus != "readerFind.searching") return;
        bool hideSpoilers = ReaderSpoilerModePreference != ReaderSpoilerMode.Always;
        var revealedSpoilers = hideSpoilers ? CaptureReaderRevealedSpoilers() : null;
        _threadFindRevealedSpoilers = revealedSpoilers;
        var postContext = options.OwnTagsOnly ? ThreadFindPostContext(thread) : null;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _threadFindCancellation = cancellation;
        try
        {
            var factory = ThreadFindIndexFactory;
            ReaderFindLimits limits = _readerFindLimits;
            var result = await Task.Run(() => factory != null ? factory(thread, query, cancellation.Token)
                : ReaderThreadFindIndex.Create(thread, query, limits: limits, cancellationToken: cancellation.Token,
                    visiblePosts: projection, hideSpoilers: hideSpoilers, revealedSpoilers: revealedSpoilers,
                    options: options, context: postContext), cancellation.Token);
            if (!AcceptThreadFind(request, result) || cancellation.IsCancellationRequested
                || !ReferenceEquals(VisibleThreadProjection, projection)) return;
            _threadFindProjection = projection;
            _threadFindResult = result;
            _threadFindStatus = "readerFind.count";
            LocalizeThreadFind();
            int pendingMove = _threadFindPendingMove;
            _threadFindPendingMove = 0;
            if (pendingMove != 0) MoveThreadFind(pendingMove > 0);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!_ended && request == _threadFindRequest)
            { _threadFindStatus = "readerFind.failed"; LocalizeThreadFind(); }
        }
        finally
        {
            if (ReferenceEquals(_threadFindCancellation, cancellation)) _threadFindCancellation = null;
        }
    }

    private bool CanUseThreadFind(ReaderThreadFindIndex result) => _threadFindProjection != null
        && ReferenceEquals(VisibleThreadProjection, _threadFindProjection) && AcceptThreadFind(_threadFindRequest, result);

    private void MoveThreadFind(bool forward)
    {
        RememberThreadFindQuery();
        if (_threadFindDebounce != null)
        {
            // Enter while a typed query still waits: search now, then move.
            _threadFindPendingMove = forward ? 1 : -1;
            CancelThreadFindDebounce();
            ThreadFindTask = SearchThreadFindAsync();
            return;
        }
        if (_threadFindResult is not { } result || !CanUseThreadFind(result)) return;
        int cursor = forward ? ReaderThreadFindIndex.Next(_threadFindCursor, result.Hits.Count)
            : ReaderThreadFindIndex.Previous(_threadFindCursor, result.Hits.Count);
        ActivateThreadFindHit(cursor);
    }

    private void ActivateThreadFindHit(int cursor)
    {
        if (_threadFindResult is not { } result || !CanUseThreadFind(result)
            || (uint)cursor >= (uint)result.Hits.Count) return;
        ReaderFindText hit = result.Texts[result.Hits[cursor].TextIndex];
        if (_threadFindProjection!.IsConcealed(hit.PostId)) return;
        _threadFindCursor = cursor;
        if (hit.Field == ReaderFindField.Body) ExpandPostForFind(hit.PostId);
        OpenActions.Start(() => FocusPostAsync(hit.PostId, interactionRevision: null, restoreFocus: false,
            stillRequested: () => _threadFindCursor == cursor && CanUseThreadFind(result)), "reader.find-position");
        if (hit.Field == ReaderFindField.Body) ExpandPostForFind(hit.PostId);
        UpdateThreadFindPresentation(resetRows: false);
        if (ReaderFindResults.IsVisible && ReaderFindResults.SelectedIndex != cursor)
        {
            SelectThreadFindRow(cursor);
            ReaderFindResults.ScrollIntoView(cursor);
        }
        ApplyFindHighlight(result, cursor);
    }

    private void SelectThreadFindRow(int index)
    {
        bool previous = _threadFindSyncingSelection;
        _threadFindSyncingSelection = true;
        try { ReaderFindResults.SelectedIndex = index; }
        finally { _threadFindSyncingSelection = previous; }
    }

    private void OnThreadFindListToggleClick(object? sender, RoutedEventArgs e)
    {
        UpdateThreadFindList(resetRows: false);
        if (!ReaderFindResults.IsVisible) return;
        if (ReaderFindResults.SelectedIndex < 0) SelectThreadFindRow(0);
        ReaderFindResults.ScrollIntoView(ReaderFindResults.SelectedIndex);
        ReaderFindResults.Focus();
    }

    private void ActivateSelectedThreadFindRow()
    {
        if (ReaderFindResults.IsVisible) ActivateThreadFindHit(ReaderFindResults.SelectedIndex);
    }

    private void UpdateThreadFindList(bool resetRows)
    {
        var result = _threadFindResult;
        bool hasHits = result?.Hits.Count > 0;
        bool show = hasHits && ReaderFindListToggle.IsChecked == true;
        bool returnFocus = !show && (ReaderFindResults.IsKeyboardFocusWithin
            || !hasHits && ReaderFindListToggle.IsKeyboardFocusWithin);
        ReaderFindListToggle.IsVisible = hasHits;
        if (resetRows || !show || ReaderFindResults.ItemsSource == null)
        {
            int selected = ReaderFindResults.SelectedIndex;
            bool syncing = _threadFindSyncingSelection;
            _threadFindSyncingSelection = true;
            try
            {
                ReaderFindResults.ItemsSource = show ? Enumerable.Range(0, result!.Hits.Count).ToArray() : null;
                if (show) ReaderFindResults.SelectedIndex = selected >= 0 ? selected : _threadFindCursor;
            }
            finally { _threadFindSyncingSelection = syncing; }
        }
        ReaderFindResults.IsVisible = show;
        ReaderFindExcerpt.IsVisible = !show && ReaderFindExcerpt.Inlines?.Count > 0;
        if (returnFocus && ReaderFindBar.IsVisible && ReaderScope == SearchScope.Text) ReaderFindQuery.Focus();
    }

    private void OnNextThreadFind(object? sender, RoutedEventArgs e) => MoveThreadFind(true);
    private void OnPreviousThreadFind(object? sender, RoutedEventArgs e) => MoveThreadFind(false);
    private void OnThreadFindCloseClick(object? sender, RoutedEventArgs e) => DismissThreadFind();
    // One explicit attempt with the unchanged query against the current thread and revision. Never automatic.
    private void OnRetryThreadFind(object? sender, RoutedEventArgs e)
    {
        if (_ended || _threadFindStatus != "readerFind.failed" || _thread == null) return;
        ThreadFindTask = SearchThreadFindAsync();
    }
    internal static int ThreadFindGesture(Key key, KeyModifiers modifiers) => (key, modifiers) switch
    {
        (Key.Escape, KeyModifiers.None) => 2,
        (Key.Enter, KeyModifiers.None) => 1,
        (Key.Enter, KeyModifiers.Shift) => -1,
        _ => 0
    };

    private void OnThreadFindKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _ended || ShortcutService.IsCapturing || IsReaderDialogOpen
            || !ReaderFindBar.IsVisible || !IsThreadFindSource(e.Source)) return;
        if (ReaderInputIsComposing(e.Source)) return;
        if (TryOpenReaderFindByKey(e)) { e.Handled = true; return; }
        if (TryMoveThreadFindByShortcut(e)) return;
        int gesture = ThreadFindGesture(e.Key, e.KeyModifiers);
        if (gesture == 0) return; // Space, Tab, modified Enter/Escape retain native ownership.
        // List navigation and native activation stay with the details controls.
        if (gesture != 2 && e.Source is Avalonia.Visual details
            && details.GetSelfAndVisualAncestors().Contains(ReaderFindDetails)) return;
        // The scope chip keeps its own Enter (opens the scope menu).
        if (gesture != 2 && e.Source is Avalonia.Visual chip && chip.GetSelfAndVisualAncestors().Contains(ReaderFindScope)) return;
        if (gesture != 2 && ReaderScope != SearchScope.Text)
        {
            // File name and SHA-256: Enter in the field or on Search opens the result dialog; Enter on another
            // button runs that button; Shift+Enter has no hit to go back to.
            if (gesture != 1) return;
            e.Handled = true;
            RunReaderScope(ReaderScopedBox);
            return;
        }
        // The option toggles, filter pills, history, list and close buttons keep their own Enter (they toggle or open).
        if (gesture == 1 && FocusedFindButton(e.Source) is { Name: { } owner } && ThreadFindNativeEnterButtons.Contains(owner)) return;
        e.Handled = true;
        if (gesture == 2) DismissThreadFind();
        else if (gesture == 1 && FocusedFindButton(e.Source) is { } button)
        {
            // Enter on a focused find button runs that button's labeled action, not "next hit".
            switch (button.Name)
            {
                case "ReaderFindPrevious": MoveThreadFind(false); break;
                case "ReaderFindRetry": OnRetryThreadFind(button, e); break;
                default: MoveThreadFind(true); break;
            }
        }
        else MoveThreadFind(gesture == 1);
    }

    private static readonly string[] ThreadFindNativeEnterButtons =
    {
        "ReaderFindMatchCase", "ReaderFindWholeWord", "ReaderFindRegex", "ReaderFindFilterMedia", "ReaderFindFilterReplies",
        "ReaderFindFilterOwnTags", "ReaderFindFilterReset", "ReaderFindHistoryButton", "ReaderFindListToggle", "ReaderFindClose"
    };

    private static Button? FocusedFindButton(object? source) => (source as Avalonia.Visual)?
        .GetSelfAndVisualAncestors().OfType<Button>().FirstOrDefault(b => b.Name?.StartsWith("ReaderFind", StringComparison.Ordinal) == true);

    private void LocalizeThreadFind() => UpdateThreadFindPresentation(resetRows: true);

    private void UpdateThreadFindPresentation(bool resetRows)
    {
        ReaderFindOpen.Content = Texts.T("readerFind.open");
        Avalonia.Automation.AutomationProperties.SetName(ReaderFindResults, Texts.T("readerFind.list"));
        ReaderFindQuery.PlaceholderText = Texts.T("readerFind.query");
        LocalizeThreadFindBar();
        UpdateThreadToolsRow();
        ReaderFindRetry.Content = Texts.T("readerFind.retry");
        ReaderFindRetry.IsVisible = _threadFindStatus == "readerFind.failed";
        var result = _threadFindResult;
        bool hits = result?.Hits.Count > 0;
        bool failed = result?.Error is { } error && error != ReaderFindError.None;
        ReaderFindPrevious.IsEnabled = hits;
        ReaderFindNext.IsEnabled = hits;
        ReaderFindPosition.IsVisible = result != null && !failed;
        ReaderFindPosition.Text = result == null || failed ? null
            : !hits ? Texts.T("readerFind.noHits")
            : (_threadFindCursor + 1).ToString(Texts.Culture) + " / " + result.Hits.Count.ToString(Texts.Culture);
        // The keyboard hint lives in the field's tooltip; the line below the bar only speaks when there is something to say.
        ReaderFindStatus.Text = result == null ? (_threadFindStatus == "readerFind.ready" ? null : Texts.T(_threadFindStatus))
            : result.Error == ReaderFindError.RegexInvalid ? Texts.T("readerFind.regexInvalid")
            : result.Error == ReaderFindError.RegexTimedOut ? Texts.T("readerFind.regexTimedOut")
            : result.Truncation == ReaderFindTruncation.None ? null : Texts.T("readerFind.truncated");
        TextBlock excerpt = ReaderFindExcerpt;
        excerpt.Inlines!.Clear();
        if (result != null && _threadFindCursor >= 0)
        {
            var hit = result.Hits[_threadFindCursor];
            var text = result.Texts[hit.TextIndex];
            // Offsets address the index's full plaintext, NEVER the truncated reader body.
            // ShowPost selects the containing post and the body highlights the hit; this inert excerpt names it in words.
            if (hit.Kind == ReaderFindHitKind.Filter)
            {
                excerpt.Inlines.Add(new Run { Text = Texts.T("readerFind.filterHit", text.PostId) + "\n" });
                excerpt.Inlines.Add(new Run { Text = ThreadFindFilterSnippet(text.Text) });
            }
            else
            {
                var snippet = ThreadFindSnippet(text.Text, hit.Offset, hit.Length);
                string field = Texts.T(text.Field == ReaderFindField.Body ? "readerFind.badgeBody" : "readerFind.badgeSubject");
                excerpt.Inlines.Add(new Run { Text = Texts.T("readerFind.location", text.PostId,
                    field, _threadFindCursor + 1, result.Hits.Count) + "\n" });
                AddThreadFindSnippet(excerpt, snippet);
                string limitation = ThreadFindDisplayLimitation(text, hit);
                if (limitation.Length > 0) excerpt.Inlines.Add(new Run { Text = "\n" + limitation });
            }
        }
        UpdateThreadFindList(resetRows);
        UpdateUnifiedSearch(); // the File name and SHA-256 scopes replace status and actions
        if (failed) ReaderFindStatus.Classes.Set("workspace-error", true);
        UpdateThreadFindBarState();
    }

    private static string ThreadFindDisplayLimitation(ReaderFindText text, ReaderFindHit hit) =>
        text.Field == ReaderFindField.Body && hit.Offset + hit.Length > ReaderBodyFormatting.DisplayTextLimit
            ? Texts.T("readerFind.beyondDisplay") : string.Empty;

    private static void AddThreadFindSnippet(TextBlock block, (string Before, string Match, string After) snippet)
    {
        block.Inlines!.Add(new Run { Text = snippet.Before });
        Run match = new() { Text = snippet.Match, FontWeight = FontWeight.SemiBold };
        match[!TextElement.BackgroundProperty] = new DynamicResourceExtension("Workspace.AccentSurface");
        block.Inlines.Add(match);
        block.Inlines.Add(new Run { Text = snippet.After });
    }

    internal static (string Before, string Match, string After) ThreadFindSnippet(string text, int offset, int length)
    {
        // Keep the exact UTF-16 hit intact, including overlaps and supplementary characters.
        if (offset < 0 || length < 1 || offset > text.Length - length)
            throw new ArgumentOutOfRangeException(nameof(offset));
        int start = Math.Max(0, offset - 60);
        int end = Math.Min(text.Length, offset + length + 60);
        // Only expand the outer context by at most one UTF-16 unit per side.
        // Match offset/length and the index's literal query semantics stay untouched.
        if (start > 0 && start < text.Length
            && char.IsLowSurrogate(text[start]) && char.IsHighSurrogate(text[start - 1]))
            start--;
        if (end > 0 && end < text.Length
            && char.IsHighSurrogate(text[end - 1]) && char.IsLowSurrogate(text[end]))
            end++;
        return ((start > 0 ? "…" : "") + text.Substring(start, offset - start),
            text.Substring(offset, length),
            text.Substring(offset + length, end - offset - length) + (end < text.Length ? "…" : ""));
    }
}
