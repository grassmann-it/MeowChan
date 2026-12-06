using System;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Archive;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class ArchivePage
{
    private bool _listLoaded;

    internal static bool HasArchiveConstraints(ArchiveThreadQuery query, int workFilter) =>
        !string.IsNullOrWhiteSpace(query.Text) || query.Source != null || query.Board != null
        || query.SourceState != null || query.CaptureEnabled != null || query.HasPosts != null
        || workFilter != 0;

    internal static bool HasArchiveConstraints(ArchiveSearchSpec spec) =>
        !string.IsNullOrWhiteSpace(spec.Text) || spec.Sources.Count > 0 || spec.Boards.Count > 0
        || spec.SourceStates.Count > 0 || spec.CaptureEnabled != null || spec.HasPosts != null
        || spec.WorkFilter != MeowChan.Archive.ArchiveWorkFilter.All || spec.DateRange != null || spec.Tags != null;

    private void UpdateArchiveEmptyState()
    {
        bool constrained = HasArchiveConstraints(_query);
        ArchiveEmptyState.IsVisible = _listLoaded && _listTotal == 0;
        UpdateArchiveSelectHint();
        LocalizeArchiveMediaEmptyState();
        ArchiveEmpty.Text = Texts.T(constrained ? "archive.noResults" : "archive.empty");
        Button reset = ArchiveResetFilters;
        reset.Content = Texts.T("archive.resetFilters");
        reset.IsVisible = constrained;
        reset.Classes.Set("primary", constrained);
        // An archive that has nothing yet is filled from Downloads; a filter that matches nothing is reset instead.
        ArchiveGoDownloads.IsVisible = !constrained;
        ArchiveGoDownloads.Classes.Set("primary", !constrained);
        // AP2/A6: a text search that finds nothing here can be tried in Media in one step.
        string text = _query.Text ?? string.Empty;
        Button media = ArchiveEmptySearchInMedia;
        media.IsVisible = constrained && text.Length > 0 && SearchInMediaRequested != null;
        media.Classes.Set("subtle", true);
        if (media.IsVisible)
        {
            media.Content = Texts.T("search.carry.toMedia", text);
            Avalonia.Automation.AutomationProperties.SetName(media, Texts.T("search.carry.toMedia", text));
        }
    }

    /// <summary>
    /// A1: "Select an archived thread." only while there is a thread to select. An empty list (really or filtered empty) has its own centred
    /// state on the left; a second hint in the reader beside it would name an action that cannot be taken.
    /// </summary>
    private void UpdateArchiveSelectHint()
    {
        bool show = ShowsArchiveSelectHint(_thread != null, _busy, _listLoaded, _listTotal);
        ArchiveSelectHintState.IsVisible = show;
        ArchiveSelectHint.IsVisible = show;
        if (!show)
        {
            ArchiveSelectHintState.Title = null;
            return;
        }
        ArchiveSelectHintState.Title = Texts.T("emptyState.archive.title");
        ArchiveSelectHint.Text = Texts.T("emptyState.archive.description");
        ArchiveSelectHintState.RefreshAutomation();
        bool hasSelection = _selectedThread != null;
        string actionKey = hasSelection ? "emptyState.archive.openReader" : "archive.postLink.open";
        ArchiveSelectHintAction.Content = Texts.T(actionKey);
        AutomationProperties.SetName(ArchiveSelectHintAction, Texts.T(actionKey));
        ArchiveSelectHintAction.IsEnabled = hasSelection ? CanExpandReader : CanOpenPostLink;
    }

    internal static bool ShowsArchiveSelectHint(bool threadShown, bool busy, bool listLoaded, long listTotal) =>
        !threadShown && !busy && !(listLoaded && listTotal == 0);

    private void LocalizeArchiveMediaEmptyState()
    {
        bool themed = ArchiveNoMediaState.IsVisible && !_mediaLoading && !_archiveFavoritesOnly;
        ArchiveNoMediaState.Title = themed ? Texts.T("emptyState.archive.noMediaTitle") : null;
        ArchiveNoMediaAction.Content = Texts.T("emptyState.archive.showPosts");
        AutomationProperties.SetName(ArchiveNoMediaAction, Texts.T("emptyState.archive.showPosts"));
        ArchiveNoMediaAction.IsVisible = themed;
    }

    private void OnArchiveSelectHintActionClick(object? sender, RoutedEventArgs e)
    {
        if (_selectedThread != null) OnReadPostsClick(sender, e);
        else OnArchivePostLinkClick(sender, e);
    }

    private void OnArchiveNoMediaActionClick(object? sender, RoutedEventArgs e) => ArchiveContentTabs.SelectedIndex = 0;

    // ---- the reader toolbar without a thread (AR-03) ----------------------------------------------------------------------------------

    /// <summary>
    /// Why the actions of the open thread (Find, Thread, Tags) cannot run: no thread is open ("Open a thread first."), or one is still being
    /// read (the page is busy). Null while a thread is shown.
    /// </summary>
    internal string? ReaderThreadActionsReason => _thread != null ? null
        : Texts.T(_busy && _selectedThread != null ? "archive.command.busy" : "reader.thread.openFirst");

    // The reason of the actions that act on the selected thread (the reader may still be reading it): only "no thread" is named, a busy page keeps its own.
    private string? NoThreadSelectedReason() => _selectedThread == null ? Texts.T("reader.thread.openFirst") : null;

    private bool _noThreadSelectedTips;

    /// <summary>
    /// Find, Thread and Tags belong to the thread the reader shows: without one they are disabled and the tip says why (the empty reader no longer
    /// offers a Find that does nothing and a menu that blames a running operation). Read, Gallery and Export carry the same reason.
    /// Called with every change of the page's state and of the language; it only writes what changed.
    /// </summary>
    private void UpdateReaderThreadActions()
    {
        bool shown = !_ended && _thread != null;
        ReaderFindOpen.IsEnabled = shown && !_busy;
        ReaderThreadOpen.IsEnabled = shown;
        ReaderThreadInfoOpen.IsEnabled = ReaderThreadDayOpen.IsEnabled = shown;
        string? why = shown ? null : ReaderThreadActionsReason;
        SetReaderActionTip(ReaderFindOpen, ReaderFindTip());
        SetReaderActionTip(ReaderThreadOpen, CommandBindings.Tooltip("reader.thread-menu", why, keyContext: "reader"));
        // R15: the overview names its command and key; both thread-info buttons say why they are off while no thread is open.
        SetReaderActionTip(ReaderThreadInfoOpen, CommandBindings.Tooltip("reader.thread-info", why, keyContext: "reader"));
        string dayLabel = Texts.T("readerThreadInfo.openDay");
        SetReaderActionTip(ReaderThreadDayOpen, CommandBindings.Tooltip("reader.jump-to-day", why, keyContext: "reader"));
        Avalonia.Automation.AutomationProperties.SetName(ReaderThreadInfoOpen, CommandCatalog.Label("reader.thread-info"));
        Avalonia.Automation.AutomationProperties.SetName(ReaderThreadDayOpen, dayLabel);
        SetReaderActionTip(ReaderTagsOpen, ReaderTagsTip());
        // Read, Gallery and Export are applied from their commands: the reason is theirs to name, and they are applied again only when it appears or goes.
        bool noThread = _selectedThread == null;
        if (noThread != _noThreadSelectedTips)
        {
            _noThreadSelectedTips = noThread;
            ApplyThreadScopedCommands();
        }
    }

    private string ReaderTagsTip() =>
        CommandBindings.Tooltip("thread.tags", _thread == null ? ReaderThreadActionsReason : null) + Environment.NewLine + Texts.T("tags.openHint")
        + (ReaderTagBar.IsVisible ? Environment.NewLine + Texts.T("readerTool.closeHint") : "");

    // F17: the tip of the Find toggle names its state: while the bar is open, the same click closes it.
    private string ReaderFindTip()
    {
        string? why = !_ended && _thread != null ? null : ReaderThreadActionsReason;
        string? findWhy = ReaderFindOpen.IsEnabled ? null : why ?? Texts.T("archive.command.busy");
        return CommandBindings.Tooltip("reader.find", findWhy) + (ReaderFindBar.IsVisible ? Environment.NewLine + Texts.T("readerTool.closeHint") : "");
    }

    private void ApplyThreadScopedCommands()
    {
        CommandBindings.Apply(ArchiveOpenGallery, "gallery.open", NoThreadSelectedReason, iconWithLabel: true);
        ApplyReaderExpandCommand();
        CommandBindings.Apply(ExportArchiveButton, "export.open-html-dialog", NoThreadSelectedReason, iconWithLabel: true);
        foreach (Button button in new[] { ArchiveOpenGallery, ArchiveReadPosts, ExportArchiveButton }) ToolTip.SetShowOnDisabled(button, true);
    }

    private bool _readerExpandShowsContinuation;

    private void ApplyReaderExpandCommand()
    {
        bool continueReading = IsThreadListHiddenBySwitch;
        if (continueReading)
        {
            // Keep the inline label and explain the destination in the tooltip.
            CommandBindings.ApplyLabeled(ArchiveReadPosts, "reader.expand", Texts.T("command.reader.expand.compact"),
                _ => CommandBindings.Tooltip("reader.expand", NoThreadSelectedReason(), Texts.T("archive.reader.continue"), "reader"),
                keyContext: "reader");
        }
        else CommandBindings.Apply(ArchiveReadPosts, "reader.expand", NoThreadSelectedReason, iconWithLabel: true);
        _readerExpandShowsContinuation = continueReading;
    }

    private static void SetReaderActionTip(Button button, string tip)
    {
        if (!Equals(ToolTip.GetTip(button), tip)) ToolTip.SetTip(button, tip);
        ToolTip.SetShowOnDisabled(button, true);
        Avalonia.Automation.AutomationProperties.SetHelpText(button, tip);
    }

    private void OnEmptySearchInMediaClick(object? sender, RoutedEventArgs e)
    {
        string text = _query.Text ?? string.Empty;
        if (!_ended && text.Length > 0) SearchInMediaRequested?.Invoke(text);
    }

    /// <summary>The empty archive's next step: the Downloads command, labelled as a destination.</summary>
    private void LocalizeEmptyState() =>
        CommandBindings.ApplyLabeled(ArchiveGoDownloads, "navigation.downloads", Texts.T("nav.goDownloads"));

    /// <summary>Set by the shell: opens Downloads like the footer button does.</summary>
    internal Action? GoToDownloadsRequested { get; set; }

    private void OnGoDownloadsClick(object? sender, RoutedEventArgs e) => GoToDownloadsRequested?.Invoke();

    private async void OnResetArchiveFiltersClick(object? sender, RoutedEventArgs e)
    {
        if (_busy || _ended || !CanRead) return;
        // The sort stays, except a default Relevance order, which follows the cleared text back to its default.
        ArchiveSearchSpec reset = new(sort: SortAfterTextChange(_query.Sort, _query.Text, ""));
        WriteSearchDraft(reset);
        _showReader = false; UpdateLayoutMode();
        await LoadListAsync(NewListLoad(ArchiveSearchRequest.Create(reset)));
        ArchiveScopedBox.Focus();
    }
}
