using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan;

/// <summary>Reader find v2: text options, post filters, search history, hit rows and the in-post highlight.</summary>
public partial class ArchivePage
{
    private readonly ReaderFindHistory _findHistory = new();
    private ReaderBodyTextBlock? _findHighlightedBody;

    /// <summary>The setting <c>ReaderFindHistoryLimit</c>; lowering it only trims what is kept, a running search stays.</summary>
    internal int ReaderFindHistoryLimitPreference
    {
        get => _findHistory.Limit;
        set
        {
            _findHistory.Limit = value;
            if (ReaderFindHistoryButton != null) UpdateReaderFindHistoryVisibility();
        }
    }

    internal IReadOnlyList<string> ReaderFindHistoryItems => _findHistory.Items;

    private void InitializeThreadFindBar()
    {
        // Option toggles and filter pills search at once; the author field waits like the query does.
        foreach (ToggleButton toggle in new[] { ReaderFindMatchCase, ReaderFindWholeWord, ReaderFindRegex,
                     ReaderFindFilterMedia, ReaderFindFilterReplies, ReaderFindFilterOwnTags })
            toggle.Click += (_, _) => RefreshThreadFindNow();
        ReaderFindAuthor.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty) ScheduleThreadFindSearch();
        };
        MenuFlyout history = new() { Placement = PlacementMode.BottomEdgeAlignedLeft };
        MenuFlyoutContent.PopulateOnOpening(history, () => FillThreadFindHistory(history));
        PopupToggle.BindFlyout(ReaderFindHistoryButton, history, "ReaderFindHistoryFlyout");
        // BindFlyout makes the button non-focusable; the history opener stays a Tab stop so the focus returns to it on close.
        ReaderFindHistoryButton.Focusable = true;
        ReaderFindScope.ScopeChanged += (_, _) => UpdateThreadFindBarState();
    }

    private void LocalizeThreadFindBar()
    {
        WorkspaceIcons.MakeSquare(ReaderFindPrevious, WorkspaceIcons.ChevronUp, Texts.T("readerFind.previous"),
            CommandBindings.Tooltip("reader.find-previous", visibleLabel: Texts.T("readerFind.previous")));
        WorkspaceIcons.MakeSquare(ReaderFindNext, WorkspaceIcons.ChevronDown, Texts.T("readerFind.next"),
            CommandBindings.Tooltip("reader.find-next", visibleLabel: Texts.T("readerFind.next")));
        ReaderFindHistoryButton.Content ??= WorkspaceIcons.CreateChevron();
        WorkspaceIcons.MakeSquare(ReaderFindHistoryButton, WorkspaceIcons.ChevronDown, Texts.T("readerFind.history"));
        ReaderFindClose.LocalizeWithEscape(Texts.T("readerFind.closeSearch"));
        ToolTip.SetTip(ReaderFindQuery, Texts.T("readerFind.ready"));
        foreach ((ToggleButton toggle, string key) in new[] { (ReaderFindMatchCase, "readerFind.matchCase"),
                     (ReaderFindWholeWord, "readerFind.wholeWord"), (ReaderFindRegex, "readerFind.regex") })
        {
            Avalonia.Automation.AutomationProperties.SetName(toggle, Texts.T(key));
            ToolTip.SetTip(toggle, Texts.T(key));
        }
        ReaderFindFilterMedia.Content = Texts.T("readerFind.filterMedia");
        ReaderFindFilterReplies.Content = Texts.T("readerFind.filterReplies");
        ReaderFindFilterOwnTags.Content = Texts.T("readerFind.filterOwnTags");
        ToolTip.SetTip(ReaderFindFilterOwnTags, Texts.T("readerFind.filterOwnTagsTip"));
        ReaderFindAuthor.PlaceholderText = Texts.T("readerFind.filterAuthor");
        Avalonia.Automation.AutomationProperties.SetName(ReaderFindAuthor, Texts.T("readerFind.filterAuthor"));
        ReaderFindFilterReset.Content = Texts.T("readerFind.filterReset");
    }

    private void UpdateThreadFindBarState()
    {
        bool text = ReaderScope == SearchScope.Text;
        UpdateReaderFindHistoryVisibility();
        ReaderFindOptionToggles.IsVisible = text;
        ReaderFindFilters.IsVisible = text;
        ReaderFindFilterReset.IsVisible = text && CurrentThreadFindOptions() is { IsDefault: false };
        int count = _threadFindResult?.Hits.Count ?? 0;
        ReaderFindListToggle.IsVisible = text && count > 0;
        string number = count.ToString(Texts.Culture);
        ReaderFindListToggle.Content = number;
        string list = Texts.T("readerFind.list");
        Avalonia.Automation.AutomationProperties.SetName(ReaderFindListToggle, list + " " + number);
        ToolTip.SetTip(ReaderFindListToggle, list);
    }

    internal ReaderFindOptions CurrentThreadFindOptions() => new(
        MatchCase: ReaderFindMatchCase.IsChecked == true,
        WholeWord: ReaderFindWholeWord.IsChecked == true,
        UseRegex: ReaderFindRegex.IsChecked == true,
        HasMedia: ReaderFindFilterMedia.IsChecked == true,
        HasReplies: ReaderFindFilterReplies.IsChecked == true,
        AuthorOrIdQuery: string.IsNullOrWhiteSpace(ReaderFindAuthor.Text) ? null : ReaderFindAuthor.Text.Trim(),
        OwnTagsOnly: ReaderFindFilterOwnTags.IsChecked == true);

    private void OnThreadFindResetFilters(object? sender, RoutedEventArgs e)
    {
        foreach (ToggleButton toggle in new[] { ReaderFindMatchCase, ReaderFindWholeWord, ReaderFindRegex,
                     ReaderFindFilterMedia, ReaderFindFilterReplies, ReaderFindFilterOwnTags })
            toggle.IsChecked = false;
        ReaderFindAuthor.Text = string.Empty;
        RefreshThreadFindNow();
        ReaderFindQuery.Focus();
    }

    // ---- debounce -------------------------------------------------------------------------------------------------------------------

    private void ScheduleThreadFindSearch()
    {
        if (_ended || !ReaderFindBar.IsVisible || ReaderScope != SearchScope.Text) return;
        CancelThreadFindDebounce();
        ThreadFindTask = DebouncedThreadFindAsync();
    }

    // The wait belongs to the page lifetime: closing the page ends it, and the source is disposed exactly once here.
    private async Task DebouncedThreadFindAsync()
    {
        using CancellationTokenSource debounce = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _threadFindDebounce = debounce;
        try
        {
            await Task.Delay(ThreadFindDebounce, debounce.Token);
        }
        catch (OperationCanceledException) { return; }
        finally
        {
            if (ReferenceEquals(_threadFindDebounce, debounce)) _threadFindDebounce = null;
        }
        if (_ended || !ReaderFindBar.IsVisible || ReaderScope != SearchScope.Text) return;
        await SearchThreadFindAsync();
    }

    private void CancelThreadFindDebounce()
    {
        CancellationTokenSource? pending = _threadFindDebounce;
        _threadFindDebounce = null;
        pending?.Cancel();
    }

    // Option and filter clicks, a history pick and Reset: search now, no waiting.
    private void RefreshThreadFindNow()
    {
        if (_ended || !ReaderFindBar.IsVisible || ReaderScope != SearchScope.Text || _thread == null) return;
        CancelThreadFindDebounce();
        ThreadFindTask = SearchThreadFindAsync();
    }

    // ---- history --------------------------------------------------------------------------------------------------------------------

    private void RememberThreadFindQuery()
    {
        _findHistory.Add(ReaderFindQuery.Text);
        UpdateReaderFindHistoryVisibility();
    }

    private void UpdateReaderFindHistoryVisibility() =>
        ReaderFindHistoryButton.IsVisible = ReaderScope == SearchScope.Text && _findHistory.Items.Count > 0;

    private void FillThreadFindHistory(MenuFlyout flyout)
    {
        flyout.Items.Clear();
        foreach (string query in _findHistory.Items.ToArray())
        {
            string chosen = query;
            MenuItem item = new()
            {
                Header = chosen.Length > 80 ? chosen[..80] + "…" : chosen, Icon = CommandBindings.NamedIcon("search")
            };
            Avalonia.Automation.AutomationProperties.SetName(item, chosen);
            item.Click += (_, _) =>
            {
                ReaderFindQuery.Text = chosen;
                RefreshThreadFindNow();
                RestoreThreadFindQueryFocus();
            };
            flyout.Items.Add(item);
        }
        if (flyout.Items.Count == 0) return;
        flyout.Items.Add(new Separator());
        MenuItem clear = new() { Header = Texts.T("readerFind.historyClear"), Icon = CommandBindings.NamedIcon("trash-2") };
        clear.Click += (_, _) =>
        {
            _findHistory.Clear();
            UpdateReaderFindHistoryVisibility();
            RestoreThreadFindQueryFocus();
        };
        flyout.Items.Add(clear);
    }

    private void RestoreThreadFindQueryFocus()
    {
        // The menu restores its opener as it closes.
        Dispatcher.UIThread.Post(() =>
        {
            if (ReaderFindQuery.IsEffectivelyVisible && ReaderScope == SearchScope.Text)
                ReaderFindQuery.Focus();
        }, DispatcherPriority.Input);
    }

    // ---- own-tag filter ---------------------------------------------------------------------------------------------------------------

    // Pure CPU on the already loaded snapshot and asset rows; no disk access. Legacy bindings carry no exact media target and never match.
    private ReaderFindPostContext ThreadFindPostContext(ArchivedThreadView thread)
    {
        PrivateTagStoreSnapshot? tags = _privateTags;
        IReadOnlyList<ArchiveAssetRow> assets = _assets;
        if (tags == null || assets.Count == 0) return new ReaderFindPostContext();
        ResourceId resource = thread.Summary.Id;
        MediaAssetSnapshot[] manifests = assets.Select(asset => asset.Manifest).Distinct().ToArray();
        return new ReaderFindPostContext((postId, attachment, wanted) =>
        {
            ResolvedMediaAttachment? resolved = MediaAttachmentResolver.ResolveOrPreview(manifests, resource, postId, attachment);
            if (resolved == null || resolved.IsLegacy) return false;
            ArchiveAssetRow? saved = assets.FirstOrDefault(asset => ReferenceEquals(asset.Manifest, resolved.Snapshot) && asset.Asset == resolved.Asset);
            if (saved == null) return false;
            GalleryEntry entry = new(new(resource, saved.Manifest.Directory, saved.Asset.AssetId), saved.Manifest, saved.Asset, null,
                attachment, !saved.Asset.IsCurrent, false) { AttachmentResolution = resolved };
            if (MediaTagSubjects.Of(entry) is not { } subject) return false;
            var own = tags.TagsOf(subject);
            return wanted is { } id ? own.Any(tag => tag.Id == id) : own.Count > 0;
        });
    }

    // ---- hit rows -------------------------------------------------------------------------------------------------------------------

    private Control BuildThreadFindRow(int index)
    {
        Grid row = new() { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), ColumnSpacing = WorkspaceMetrics.Space8 };
        if (_threadFindResult is not { } result || !CanUseThreadFind(result) || (uint)index >= (uint)result.Hits.Count)
            return row;
        var hit = result.Hits[index];
        var text = result.Texts[hit.TextIndex];
        bool filter = hit.Kind == ReaderFindHitKind.Filter;
        string badge = Texts.T(filter ? "readerFind.badgeFilter"
            : text.Field == ReaderFindField.Body ? "readerFind.badgeBody" : "readerFind.badgeSubject");
        TextBlock id = new() { Text = "#" + text.PostId, MinWidth = 72, FontWeight = FontWeight.SemiBold, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
        id.Classes.Add("tnum");
        TextBlock label = new() { Text = badge };
        label.Classes.Add("chip-label");
        Border chip = new() { Child = label, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
        chip.Classes.Add("chip-badge");
        chip.Classes.Add("chip-neutral");
        TextBlock snippetBlock = new() { TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
        string accessible;
        if (filter)
        {
            string excerpt = ThreadFindFilterSnippet(text.Text);
            snippetBlock.Inlines!.Add(new Run { Text = excerpt });
            accessible = Texts.T("readerFind.filterHit", text.PostId) + " " + excerpt;
        }
        else
        {
            var snippet = ThreadFindSnippet(text.Text, hit.Offset, hit.Length);
            AddThreadFindSnippet(snippetBlock, snippet);
            string limitation = ThreadFindDisplayLimitation(text, hit);
            if (limitation.Length > 0)
            {
                // Allow the display-limit notice to wrap below the match at narrow widths.
                snippetBlock.MaxLines = 0;
                snippetBlock.Inlines!.Add(new Run { Text = "\n" + limitation });
            }
            string field = Texts.T(text.Field == ReaderFindField.Body ? "readerFind.body" : "readerFind.subject");
            accessible = Texts.T("readerFind.row", text.PostId, field, hit.Offset + 1) + " " + snippet.Before + snippet.Match + snippet.After + " " + limitation;
        }
        Grid.SetColumn(chip, 1);
        Grid.SetColumn(snippetBlock, 2);
        row.Children.Add(id);
        row.Children.Add(chip);
        row.Children.Add(snippetBlock);
        Avalonia.Automation.AutomationProperties.SetName(row, accessible);
        return row;
    }

    internal static string ThreadFindFilterSnippet(string text)
    {
        string flat = text.Replace('\n', ' ').Replace('\r', ' ').Trim();
        if (flat.Length <= 120) return flat;
        int end = 120;
        if (char.IsHighSurrogate(flat[end - 1])) end--;
        return flat[..end] + "…";
    }

    // ---- in-post highlight ----------------------------------------------------------------------------------------------------------

    private void ClearFindHighlight()
    {
        _findHighlightedBody?.SetFindHighlights(null, -1);
        _findHighlightedBody = null;
    }

    private void ApplyFindHighlight(ReaderThreadFindIndex result, int cursor)
    {
        ClearFindHighlight();
        var hit = result.Hits[cursor];
        var text = result.Texts[hit.TextIndex];
        // A subject hit is shown by the selected post itself; only the body carries painted ranges.
        if (hit.Kind != ReaderFindHitKind.Text || text.Field != ReaderFindField.Body) return;
        if (!TryPaintFindHighlight(result, cursor, text.PostId))
            Dispatcher.UIThread.Post(() =>
            {
                if (_ended || _threadFindCursor != cursor || !ReferenceEquals(_threadFindResult, result)) return;
                TryPaintFindHighlight(result, cursor, text.PostId);
            }, DispatcherPriority.Loaded);
    }

    private bool TryPaintFindHighlight(ReaderThreadFindIndex result, int cursor, string postId)
    {
        if (ArchivePosts.SelectedItem is not ArchivePostRow row || row.Id != postId || row.IsStub || row.IsDeleted) return false;
        ReaderBodyDocument document = row.BodyDocument;
        var (ranges, active) = ReaderFindHighlights.ForText(result.Hits, cursor,
            (offset, length) => ReaderBookmarkText.DisplayRanges(document, offset, length));
        if (ranges.Count == 0) return true; // beyond the display limit or inside a hidden spoiler: nothing to paint
        if (FindPostBody(row) is not { } body || !ReferenceEquals(body.Document, document)) return false;
        body.SetFindHighlights(ranges, active);
        _findHighlightedBody = body;
        body.ScrollToFindHit(active);
        return true;
    }
}
