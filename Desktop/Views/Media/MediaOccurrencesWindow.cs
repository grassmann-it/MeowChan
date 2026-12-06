using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop.Booru;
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
    internal bool HasProviderEntries { get; }
    private readonly Func<MediaLibraryEntry, bool>? _allowsEntry;
    private readonly Func<bool, CancellationToken, Task<Dictionary<MediaLibraryEntry, IReadOnlyList<BooruPostClaimTag>>?>>? _readSourceTags;
    private sealed record SourceTagRow(StackPanel Row, Button Show, TextBlock Text, Button Copy, TextBlock Where)
    {
        internal string Description { get; set; } = string.Empty;
        internal IReadOnlyList<BooruPostClaimTag>? Tags { get; set; }
    }
    private readonly Dictionary<MediaLibraryEntry, SourceTagRow> _sourceTagRows = new();
    private readonly TextBlock _copyStatus = new()
    {
        TextWrapping = Avalonia.Media.TextWrapping.Wrap, Classes = { "workspace-meta" }, IsVisible = false
    };
    private CancellationTokenSource? _sourceTagRead;
    private int? _copiedCount;

    internal MediaOccurrencesWindow(MediaLibraryTile tile, Func<MediaLibraryEntry, string> tagsOf, Func<MediaLibraryEntry, bool> canJump,
        Action<MediaLibraryEntry> showInThread, Func<MediaLibraryEntry, string?>? providerOf = null,
        Func<MediaLibraryEntry, Action, Control?>? extraOf = null,
        Func<bool, CancellationToken, Task<Dictionary<MediaLibraryEntry, IReadOnlyList<BooruPostClaimTag>>?>>? readSourceTags = null,
        Func<MediaLibraryEntry, bool>? allowsEntry = null)
    {
        _readSourceTags = readSourceTags;
        _allowsEntry = allowsEntry;
        HasProviderEntries = tile.Entry.BooruPostId != null || tile.Occurrences.Any(entry => entry.BooruPostId != null);
        Name = "MediaOccurrences";
        // Modals plan MD1: modeless (minimize and taskbar stay), the list step, fitted to the screen.
        DialogWindow.Configure(this, DialogSize.M, modal: false);
        TextBlock summary = new() { Name = "MediaOccurrencesSummary", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        summary.Classes.Add("workspace-meta");
        TextBlock favorite = new() { Name = "MediaOccurrencesFavorite", IsVisible = tile.IsGroup };
        favorite.Classes.Add("workspace-meta");
        StackPanel rows = new()
        {
            Spacing = WorkspaceMetrics.Space8,
            Margin = new Thickness(WorkspaceMetrics.SectionInset, 0, WorkspaceMetrics.SectionInset, WorkspaceMetrics.SectionInset)
        };
        List<FolderVersionNoticeControl> versionNotices = [];
        List<Action> localizeRows = new(tile.Occurrences.Count);
        foreach (MediaLibraryEntry entry in tile.Occurrences)
        {
            // A folder file is told apart by its folder's name; it has no board or thread.
            bool folderFile = entry.FolderItemId != null;
            bool threadOccurrence = !folderFile && entry.BooruPostId == null;
            string thread = string.IsNullOrWhiteSpace(entry.ThreadTitle) ? "#" + entry.Thread.Thread : entry.ThreadTitle;
            SelectableTextBlock where = new()
            {
                Name = "MediaOccurrenceWhere",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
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
            // Every row has its own Show in thread: the name says which occurrence it opens.
            string Description() => string.Join(Environment.NewLine, new[] { where.Text, file.Text, tags.Text, claims.Text }.Where(part => !string.IsNullOrEmpty(part)));
            StackPanel row = new() { Name = "MediaOccurrence", Spacing = WorkspaceMetrics.Space4, Children = { where, file, claims, tags, show } };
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
            localizeRows.Add(() =>
            {
                where.Text = folderFile
                    ? Texts.T("folderSource.media.board", string.IsNullOrWhiteSpace(entry.ThreadTitle) ? Texts.T("folderSource.media.unknown") : entry.ThreadTitle)
                    : entry.BooruIdentity is { } identity
                        ? string.Join(" · ", identity.SourceId == BooruMediaIdentity.Source ? Texts.T("booru.media.source") : identity.SourceId,
                            identity.InstanceId, Texts.T("booru.ui.post.title", identity.PostId))
                        : Texts.T("media.filter.boardOfSource", entry.Thread.Board, entry.Thread.Source) + " · " + thread;
                file.Text = string.Join(" · ", new[] { entry.Name ?? entry.MediaId ?? string.Empty,
                    entry.BooruPostId != null || folderFile ? string.Empty : entry.PostId == null ? Texts.T("media.tile.unassigned") : "#" + entry.PostId }
                    .Where(part => part.Length > 0));
                tags.Text = tagsOf(entry);
                claims.Text = entry.BooruPostId == null ? null : providerOf?.Invoke(entry);
                claims.IsVisible = !string.IsNullOrEmpty(claims.Text);
                show.Content = Texts.T("media.showInThread");
                AutomationProperties.SetName(show, ShowName((string)show.Content, where.Text));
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
        AutomationProperties.SetAutomationId(_copyStatus, "MediaOccurrenceCopyStatus");
        AutomationProperties.SetLiveSetting(_copyStatus, AutomationLiveSetting.Polite);
        header.Children.Add(_copyStatus);
        DialogWindow.Frame(this, DialogFrame.Build(header, rows, footer: null), modal: false);
        DialogEscape.Attach(this, tryCancelLocal: () => versionNotices.Any(notice => notice.TryCancel()));
        Localize();
        Opened += (_, _) =>
        {
            Texts.Changed += OnLanguageChanged;
            Control? firstAction = rows.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Focusable && button.IsTabStop);
            if (firstAction == null || !firstAction.Focus()) Focus();
        };
        Closed += (_, _) => Texts.Changed -= OnLanguageChanged;

        if (_sourceTagRows.Count != 0)
        {
            // The local rules and files can change while this modeless window stays open.
            DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (_, _) => RefreshSourceTags();
            Opened += (_, _) => { timer.Start(); RefreshSourceTags(); };
            Closed += (_, _) => { timer.Stop(); _sourceTagRead?.Cancel(); };
        }

        void OnLanguageChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() => { if (IsVisible) Localize(); });

        void Localize()
        {
            Title = Texts.T("media.occurrences.title", tile.Entry.Name ?? tile.Entry.MediaId ?? string.Empty);
            AutomationProperties.SetName(rows, Title);
            summary.Text = tile.ProviderPostCount == 0 ? Texts.T("media.occurrences.summary", tile.Occurrences.Count, tile.ThreadCount)
                : tile.ArchivedThreadCount == 0 ? Texts.T("booru.media.occurrences.summaryPosts", tile.Occurrences.Count, tile.ProviderPostCount)
                : Texts.T("booru.media.occurrences.summaryMixed", tile.Occurrences.Count, tile.ArchivedThreadCount, tile.ProviderPostCount);
            favorite.Text = MediaLibraryStateText.Favorite(tile.Favorite);
            foreach (Action localizeRow in localizeRows) localizeRow();
            if (_copyStatus.IsVisible) RenderCopyStatus();
        }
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

    private void RefreshSourceTags(MediaLibraryEntry? copy = null) =>
        OpenActions.Start(() => RefreshSourceTagsAsync(copy), "media.occurrences.sourceTags");

    private async Task RefreshSourceTagsAsync(MediaLibraryEntry? copy)
    {
        if (_readSourceTags == null || !IsVisible || (copy == null && _sourceTagRead != null)) return;
        // Copy starts a new local read even if a periodic refresh is already in flight.
        _sourceTagRead?.Cancel();
        using CancellationTokenSource reading = new();
        _sourceTagRead = reading;
        try
        {
            if (copy != null) _copyStatus.IsVisible = false;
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
            if (!reading.IsCancellationRequested)
            {
                _copyStatus.IsVisible = true;
                _copiedCount = success ? copied!.Count : null;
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

    private void RenderCopyStatus() => _copyStatus.Text = _copiedCount is { } count
        ? Texts.Count("booru.media.tags.copied", count) : Texts.T("booru.media.tags.copyFailed");

    // A refused or failing clipboard is told in words (copyFailed); it never throws into the caller.
    private async Task<bool> CopyTextAsync(string text)
    {
        try
        {
            if (Clipboard is not { } clipboard) return false;
            await clipboard.SetTextAsync(text);
            return true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return false;
        }
    }

    private static string SourceTagText(string? source, IReadOnlyList<BooruPostClaimTag> tags) => string.Join(Environment.NewLine,
        tags.GroupBy(tag => tag.Category).Select(group => BooruMessages.TagCategory(group.Key) + " · " + string.Join(", ", group.Select(tag => tag.Name)))
            .Prepend(Texts.T("booru.media.tags.listFor", source ?? string.Empty)));

    /// <summary>The accessible name of a row's action: the action, then the occurrence it applies to.</summary>
    internal static string ShowName(string action, string? where) =>
        string.IsNullOrEmpty(where) ? action : action + ", " + where;
}
