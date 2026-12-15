using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

/// <summary>
/// Lists every occurrence of one tile's bytes: source, board, thread, file name, the occurrence's own
/// tags and a jump into the thread. Read-only; tags are shown per occurrence and never merged.
/// </summary>
internal sealed class MediaOccurrencesWindow : Window
{
    private enum CopyFeedback { None, SourceTagsCopied, SourceTagsFailed, OccurrenceCopied, OccurrenceFailed }

    internal bool HasProviderEntries { get; }
    private readonly Func<MediaLibraryEntry, bool>? _allowsEntry;
    private readonly Func<bool, CancellationToken, Task<Dictionary<MediaLibraryEntry, IReadOnlyList<BooruPostClaimTag>>?>>? _readSourceTags;
    private readonly Func<IClipboard?> _getClipboard;
    private sealed record SourceTagRow(StackPanel Row, Button Show, TextBlock Text, Button Copy, TextBlock Where)
    {
        internal string Description { get; set; } = string.Empty;
        internal IReadOnlyList<BooruPostClaimTag>? Tags { get; set; }
    }
    private readonly Dictionary<MediaLibraryEntry, SourceTagRow> _sourceTagRows = new();
    private readonly List<ThreadTitleSlot> _threadTitles = [];
    private readonly TextBlock _copyStatus = new()
    {
        TextWrapping = Avalonia.Media.TextWrapping.Wrap, Classes = { "workspace-meta" }, IsVisible = false
    };
    private CancellationTokenSource? _sourceTagRead;
    private CopyFeedback _copyFeedback;
    private int _copiedCount;
    private int _copyGeneration;
    private bool _closed;

    internal MediaOccurrencesWindow(MediaLibraryTile tile, Func<MediaLibraryEntry, string> tagsOf, Func<MediaLibraryEntry, bool> canJump,
        Action<MediaLibraryEntry> showInThread, Func<MediaLibraryEntry, string?>? providerOf = null,
        Func<MediaLibraryEntry, Action, Control?>? extraOf = null,
        Func<bool, CancellationToken, Task<Dictionary<MediaLibraryEntry, IReadOnlyList<BooruPostClaimTag>>?>>? readSourceTags = null,
        Func<MediaLibraryEntry, bool>? allowsEntry = null,
        Func<IClipboard?>? getClipboard = null,
        Func<MediaLibraryEntry, CancellationToken, Task<string?>>? readThreadTitle = null)
    {
        _readSourceTags = readSourceTags;
        _allowsEntry = allowsEntry;
        _getClipboard = getClipboard ?? (() => Clipboard);
        HasProviderEntries = tile.Entry.BooruPostId != null || tile.Occurrences.Any(entry => entry.BooruPostId != null);
        Name = "MediaOccurrences";
        // Modals plan MD1: modeless (minimize and taskbar stay), the list step, fitted to the screen.
        DialogWindow.Configure(this, DialogSize.M, modal: false);
        TextBlock summary = new() { Name = "MediaOccurrencesSummary", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        DialogSections.Subtitle(summary);
        summary.Classes.Add("tnum");
        TextBlock favorite = new() { Name = "MediaOccurrencesFavorite", IsVisible = tile.IsGroup };
        favorite.Classes.Add("workspace-meta");
        StackPanel rows = new() { Spacing = WorkspaceMetrics.Space8 };
        List<FolderVersionNoticeControl> versionNotices = [];
        HashSet<Control> occurrenceCopyButtons = [];
        List<Action> localizeRows = new(tile.Occurrences.Count);
        foreach (MediaLibraryEntry entry in tile.Occurrences)
        {
            // A folder file is told apart by its folder's name; it has no board or thread.
            bool folderFile = entry.FolderItemId != null;
            bool threadOccurrence = !folderFile && entry.BooruPostId == null;
            string? loadedThreadTitle = null;
            SelectableTextBlock where = new()
            {
                Name = "MediaOccurrenceWhere",
                MaxLines = 1, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
                FontWeight = Avalonia.Media.FontWeight.SemiBold,
                Focusable = true,
                IsTabStop = false,
                [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("Workspace.Text.Section")
            };
            where.Classes.Add("section-title");
            SelectableTextBlock file = new()
            {
                Name = "MediaOccurrenceFile",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Focusable = true,
                IsTabStop = false
            };
            TextBlock tags = new() { Name = "MediaOccurrenceTags", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            TextBlock claims = new() { Name = "MediaOccurrenceFindings", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            foreach (TextBlock text in new TextBlock[] { file, tags, claims }) text.Classes.Add("workspace-meta");
            Button show = new()
            {
                Name = "MediaOccurrenceShow",
                IsVisible = threadOccurrence,
                IsEnabled = threadOccurrence && canJump(entry),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            ToolTip.SetShowOnDisabled(show, true);
            show.Click += (_, _) => showInThread(entry);
            // Keyboard-reachable copy action for this occurrence's origin and file name.
            // Wrapped in a panel so MediaOccurrenceShow stays the sole direct Button child of row.
            Button copyDetails = new()
            {
                Name = "MediaOccurrenceCopy",
                HorizontalAlignment = HorizontalAlignment.Left,
                Classes = { "subtle" }
            };
            CommandBindings.ShowIconBeforeText(copyDetails, "copy", wrapLabel: true);
            AutomationProperties.SetAutomationId(copyDetails, "MediaOccurrenceCopy");
            copyDetails.Click += (_, _) => CopyOccurrence(where.Text, file.Text);
            WrapPanel copyHost = new()
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                Classes = { "workspace-tool-group" },
                Children = { copyDetails }
            };
            occurrenceCopyButtons.Add(copyDetails);
            // Every row has its own Show in thread: the name says which occurrence it opens.
            string Description() => string.Join(Environment.NewLine, new[] { where.Text, file.Text, tags.Text, claims.Text }.Where(part => !string.IsNullOrEmpty(part)));
            StackPanel row = new() { Name = "MediaOccurrence", Spacing = WorkspaceMetrics.Space4, Children = { where, file, claims, tags, show, copyHost } };
            // Extra content of a row (the hint about a changed folder file) can ask for the row's own tags to be shown again.
            if (extraOf?.Invoke(entry, () => { tags.Text = tagsOf(entry); AutomationProperties.SetName(row, Description()); }) is { } extra)
            {
                row.Children.Add(extra);
                if (extra is FolderVersionNoticeControl notice)
                {
                    versionNotices.Add(notice);
                    row.Focusable = true;
                    row.IsTabStop = false;
                }
            }
            if (_readSourceTags != null && entry.BooruIdentity != null)
                AddSourceTagControls(row, show, entry, where);
            if (readThreadTitle != null && entry.SourceKind == MediaSourceKind.Imageboard && string.IsNullOrWhiteSpace(entry.ThreadTitle))
            {
                var threadTitle = new ThreadTitleSlot(where, title =>
                {
                    loadedThreadTitle = title;
                    PresentWhere();
                    AutomationProperties.SetName(row, Description());
                });
                threadTitle.Bind(token => readThreadTitle(entry, token));
                _threadTitles.Add(threadTitle);
            }
            void PresentWhere()
            {
                where.Text = folderFile
                    ? Texts.T("folderSource.media.board", string.IsNullOrWhiteSpace(entry.ThreadTitle) ? Texts.T("folderSource.media.unknown") : entry.ThreadTitle)
                    : entry.BooruIdentity is { } identity
                        ? string.Join(" · ", identity.SourceId == BooruMediaIdentity.Source ? Texts.T("booru.media.source") : identity.SourceId,
                            identity.InstanceId, Texts.T("booru.ui.post.title", identity.PostId))
                        : Texts.T("media.filter.boardOfSource", entry.Thread.Board, entry.Thread.Source) + " · "
                            + ThreadTitlePresentation.Display(entry.Thread, entry.ThreadTitle, loadedThreadTitle);
                ToolTip.SetTip(where, where.Text);
                AutomationProperties.SetName(show, ShowName(Texts.T("media.showInThread"), where.Text));
                AutomationProperties.SetName(copyDetails, ShowName(Texts.T("media.occurrence.copy"), where.Text));
            }
            localizeRows.Add(() =>
            {
                PresentWhere();
                file.Text = string.Join(" · ", new[] { entry.Name ?? entry.MediaId ?? string.Empty,
                    entry.BooruPostId != null || folderFile ? string.Empty : entry.PostId == null ? Texts.T("media.tile.unassigned") : "#" + entry.PostId }
                    .Where(part => part.Length > 0));
                tags.Text = tagsOf(entry);
                claims.Text = entry.BooruPostId == null ? null : providerOf?.Invoke(entry);
                claims.IsVisible = !string.IsNullOrEmpty(claims.Text);
                show.Content = Texts.T("media.showInThread");
                copyDetails.Content = Texts.T("media.occurrence.copy");
                string? showUnavailable = threadOccurrence && !show.IsEnabled && entry.PostId == null
                    ? Texts.T("media.tile.unassigned") : null;
                ToolTip.SetTip(show, showUnavailable);
                AutomationProperties.SetHelpText(show, showUnavailable);
                if (_sourceTagRows.TryGetValue(entry, out SourceTagRow? source))
                {
                    source.Description = Description();
                    source.Copy.Content = Texts.T("booru.media.tags.copyAll");
                    AutomationProperties.SetName(source.Copy, ShowName((string)source.Copy.Content, where.Text));
                    RenderSourceTagRow(source);
                }
                else AutomationProperties.SetName(row, Description());
            });
            rows.Children.Add(new Border { Child = row, Classes = { "workspace-card" } });
        }
        // The title (the file) stands in the title bar; the summary is the header. Read-only with Close as its only way
        // out, so there is no footer: × at the top right and Escape close it.
        // The list carries the window title (the file), which otherwise stands in the title bar only.
        StackPanel header = new() { Spacing = 2, Children = { summary, favorite } };
        // The copy feedback is its own line below the summary, set apart from it so the two never read as one message.
        _copyStatus.Margin = new Thickness(0, WorkspaceMetrics.Space4, 0, 0);
        _copyStatus.Classes.Add("tnum");
        AutomationProperties.SetAutomationId(_copyStatus, "MediaOccurrenceCopyStatus");
        AutomationProperties.SetLiveSetting(_copyStatus, AutomationLiveSetting.Polite);
        header.Children.Add(_copyStatus);
        Control frame = DialogFrame.Build(header, DialogFrame.Body(rows), footer: null);
        // Primary row actions (Show in thread, Booru source-tag copy, version notices) keep their direct
        // Tab / Shift+Tab order; per-occurrence copy actions follow right behind them in the same cycle.
        frame.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Handled || e.Key != Key.Tab || e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift)) return;
            List<Control> stops = CollectTabStops(rows, occurrenceCopyButtons);
            if (stops.Count == 0) return;
            bool reverse = e.KeyModifiers == KeyModifiers.Shift;
            IInputElement? focused = FocusManager?.GetFocusedElement();
            int current = focused is Control control ? stops.IndexOf(control) : -1;
            Control target = current >= 0
                ? stops[reverse ? (current - 1 + stops.Count) % stops.Count : (current + 1) % stops.Count]
                : stops[reverse ? ^1 : 0];
            if (target.Focus(NavigationMethod.Tab, e.KeyModifiers) || target.IsFocused) e.Handled = true;
        }, RoutingStrategies.Tunnel);
        DialogWindow.Frame(this, frame, modal: false);
        DialogEscape.Attach(this, tryCancelLocal: () => versionNotices.Any(notice => notice.TryCancel()));
        Localize();
        Opened += (_, _) =>
        {
            Texts.Changed += OnLanguageChanged;
            Control? firstAction = CollectTabStops(rows, occurrenceCopyButtons).FirstOrDefault();
            if (firstAction == null || !firstAction.Focus()) Focus();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            Texts.Changed -= OnLanguageChanged;
        };

        if (_sourceTagRows.Count != 0)
        {
            // The local rules and files can change while this modeless window stays open.
            DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (_, _) => RefreshSourceTags();
            Opened += (_, _) => { timer.Start(); RefreshSourceTags(); };
            Closed += (_, _) => { timer.Stop(); _sourceTagRead?.Cancel(); };
        }

        void OnLanguageChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() => { if (!_closed && IsVisible) Localize(); });

        void Localize()
        {
            Title = Texts.T("media.occurrences.title", tile.Entry.Name ?? tile.Entry.MediaId ?? string.Empty);
            AutomationProperties.SetName(rows, Title);
            summary.Text = tile.ProviderPostCount == 0 ? Texts.T("media.occurrences.summary", tile.Occurrences.Count, tile.ThreadCount)
                : tile.ArchivedThreadCount == 0 ? Texts.T("booru.media.occurrences.summaryPosts", tile.Occurrences.Count, tile.ProviderPostCount)
                : Texts.T("booru.media.occurrences.summaryMixed", tile.Occurrences.Count, tile.ArchivedThreadCount, tile.ProviderPostCount);
            favorite.Text = MediaLibraryStateText.Favorite(tile.Favorite);
            foreach (Action localizeRow in localizeRows) localizeRow();
            if (_copyFeedback != CopyFeedback.None) RenderCopyStatus();
        }
    }

    internal void RefreshThreadTitles()
    {
        foreach (ThreadTitleSlot title in _threadTitles) title.Restart();
    }

    private void AddSourceTagControls(StackPanel row, Button show, MediaLibraryEntry entry, TextBlock where)
    {
        TextBlock text = new() { IsVisible = false, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Classes = { "workspace-meta" } };
        AutomationProperties.SetAutomationId(text, "MediaOccurrenceSourceTags");
        Button copy = new() { IsVisible = false, IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetAutomationId(copy, "MediaOccurrenceCopySourceTags");
        copy.Click += (_, _) => RefreshSourceTags(entry);
        row.Children.Add(text);
        row.Children.Add(copy);
        row.Focusable = true;
        row.IsTabStop = false;
        _sourceTagRows.Add(entry, new(row, show, text, copy, where));
    }

    private void CopyOccurrence(string? where, string? file) =>
        OpenActions.Start(() => CopyOccurrenceAsync(where, file), "media.occurrences.copy");

    private async Task CopyOccurrenceAsync(string? where, string? file)
    {
        if (_closed || !IsVisible) return;
        int generation = ++_copyGeneration;
        _copyFeedback = CopyFeedback.None;
        RenderCopyStatus();
        string text = OccurrenceCopyText(where, file);
        bool success = text.Length > 0 && await CopyTextAsync(text);
        if (_closed || !IsVisible || _copyGeneration != generation) return;
        _copyFeedback = success ? CopyFeedback.OccurrenceCopied : CopyFeedback.OccurrenceFailed;
        RenderCopyStatus();
    }

    private void RefreshSourceTags(MediaLibraryEntry? copy = null) =>
        OpenActions.Start(() => RefreshSourceTagsAsync(copy), "media.occurrences.sourceTags");

    private async Task RefreshSourceTagsAsync(MediaLibraryEntry? copy)
    {
        if (_readSourceTags == null || _closed || !IsVisible || (copy == null && _sourceTagRead != null)) return;
        // Copy starts a new local read even if a periodic refresh is already in flight.
        _sourceTagRead?.Cancel();
        using CancellationTokenSource reading = new();
        _sourceTagRead = reading;
        int copyGeneration = 0;
        try
        {
            if (copy != null)
            {
                copyGeneration = ++_copyGeneration;
                _copyFeedback = CopyFeedback.None;
                RenderCopyStatus();
            }
            Dictionary<MediaLibraryEntry, IReadOnlyList<BooruPostClaimTag>>? tags = await _readSourceTags(copy != null, reading.Token);
            reading.Token.ThrowIfCancellationRequested();
            if (tags == null) return;
            foreach (var (entry, row) in _sourceTagRows)
            {
                row.Tags = tags.GetValueOrDefault(entry);
                RenderSourceTagRow(row);
            }
            if (copy == null) return;
            bool success = tags.TryGetValue(copy, out IReadOnlyList<BooruPostClaimTag>? copied) && _allowsEntry?.Invoke(copy) != false
                && await CopyTextAsync(BooruSourceTagSearch.Written(copied.Select(tag => tag.Name)));
            if (!reading.IsCancellationRequested && !_closed && _copyGeneration == copyGeneration)
            {
                _copiedCount = success ? copied!.Count : 0;
                _copyFeedback = success ? CopyFeedback.SourceTagsCopied : CopyFeedback.SourceTagsFailed;
                RenderCopyStatus();
            }
        }
        catch (OperationCanceledException) when (reading.IsCancellationRequested)
        {
            // A newer read (or closing the window) superseded this one; it owns the result.
        }
        finally
        {
            if (ReferenceEquals(_sourceTagRead, reading)) _sourceTagRead = null;
        }
    }

    private static void RenderSourceTagRow(SourceTagRow row)
    {
        bool available = row.Tags != null;
        row.Text.Text = available ? SourceTagText(row.Where.Text, row.Tags!) : null;
        AutomationProperties.SetName(row.Text, row.Text.Text);
        AutomationProperties.SetName(row.Row, row.Text.Text == null ? row.Description : row.Description + Environment.NewLine + row.Text.Text);
        if (!available && row.Copy.IsFocused && (!row.Show.IsEffectivelyEnabled || !row.Show.Focus())) row.Row.Focus();
        row.Text.IsVisible = row.Copy.IsVisible = row.Copy.IsEnabled = available;
    }

    private void RenderCopyStatus()
    {
        _copyStatus.IsVisible = _copyFeedback != CopyFeedback.None;
        _copyStatus.Classes.Set("workspace-error", _copyFeedback == CopyFeedback.OccurrenceFailed);
        _copyStatus.Text = _copyFeedback switch
        {
            CopyFeedback.SourceTagsCopied => Texts.Count("booru.media.tags.copied", _copiedCount),
            CopyFeedback.SourceTagsFailed => Texts.T("booru.media.tags.copyFailed"),
            CopyFeedback.OccurrenceCopied => Texts.T("media.occurrence.copied"),
            CopyFeedback.OccurrenceFailed => Texts.T("ctxmenu.copyFailed"),
            _ => null
        };
    }

    // A refused or failing clipboard is told in words (copyFailed); it never throws into the caller.
    private async Task<bool> CopyTextAsync(string text)
    {
        try
        {
            if (_getClipboard() is not { } clipboard) return false;
            await clipboard.SetTextAsync(text);
            return true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return false;
        }
    }

    private static bool IsReachableTabStop(Control control) =>
        control.IsEffectivelyVisible && control.IsEffectivelyEnabled && control.Focusable && control.IsTabStop;

    private static List<Control> CollectTabStops(Control root, HashSet<Control> occurrenceCopyButtons)
    {
        List<Control> primary = [];
        List<Control> copyActions = [];
        foreach (Control control in root.GetVisualDescendants().OfType<Control>())
        {
            if (!IsReachableTabStop(control)) continue;
            if (occurrenceCopyButtons.Contains(control)) copyActions.Add(control);
            else primary.Add(control);
        }
        primary.AddRange(copyActions);
        return primary;
    }

    /// <summary>The clipboard text of a single occurrence: its visible location and file name.</summary>
    internal static string OccurrenceCopyText(string? where, string? file) =>
        string.Join(Environment.NewLine, new[] { where, file }.Where(part => !string.IsNullOrWhiteSpace(part)));

    private static string SourceTagText(string? source, IReadOnlyList<BooruPostClaimTag> tags) => string.Join(Environment.NewLine,
        tags.GroupBy(tag => tag.Category).Select(group => BooruMessages.TagCategory(group.Key) + " · " + string.Join(", ", group.Select(tag => tag.Name)))
            .Prepend(Texts.T("booru.media.tags.listFor", source ?? string.Empty)));

    /// <summary>The accessible name of a row's action: the action, then the occurrence it applies to.</summary>
    internal static string ShowName(string action, string? where) =>
        string.IsNullOrEmpty(where) ? action : action + ", " + where;
}
