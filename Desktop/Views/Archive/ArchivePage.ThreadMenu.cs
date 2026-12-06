using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

// R2 (plan PLAN-READER-MEDIEN-UND-LEISTE, 14.11.2026): the "Thread" menu next to the settings gear holds what concerns the open thread as
// a download and as a file on disk: post capture, check now, retry media, media rules, post bookmarks, details, folder, source, link and
// removing the watch. The gear (RL1, formerly "View") stays the reader's own look. Every entry is the same command and the same shell callback the archive
// list's context menu uses (target: the open thread), so the reader needs no download logic of its own. An entry that cannot run
// is disabled with its reason in the tip. Deleting a thread permanently stays in the lists.
public partial class ArchivePage
{
    /// <summary>The unconditional catalog commands in the "Thread" menu, in order.</summary>
    internal static readonly string[] ReaderThreadMenuIds =
    {
        "archive.capture-toggle", "watch.check", "watch.retry-media", "rules.edit-scope",
        "reader.jump-to-day", "post-bookmarks.open-manager", "thread.details", "thread.show-in-media", "location.open-folder", "archive.check-local-files", "location.open-source", "selection.copy-links",
        "watch.remove"
    };

    private void OnReaderThreadMenuClick(object? sender, RoutedEventArgs e)
    {
        if (_ended || sender is not Button origin) return;
        Button anchor = ToolbarPopupAnchor(origin, ReaderToolbar, origin) as Button ?? origin;
        if (PopupToggle.ConsumeActivation(anchor)) return;
        if (ReferenceEquals(anchor, ReaderToolbar.More)) ReaderToolbar.More!.IsChecked = false;
        ContextMenu menu = BuildReaderThreadMenu();
        menu.AddHandler(KeyDownEvent, (_, key) =>
        {
            if (!PopupToggle.CanToggleMenuFromKey(menu, key) || !ShortcutService.Current.Matches(key, "reader.thread-menu", "reader")) return;
            key.Handled = true;
            menu.Close();
        }, RoutingStrategies.Tunnel);
        menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
        anchor.ContextMenu = menu;
        PopupToggle.Track(anchor, menu);
        if (!ReferenceEquals(anchor, origin))
        {
            menu.Opened += (_, _) => PopupToggle.Present(origin, true);
            menu.Closed += (_, _) => PopupToggle.Present(origin, false);
        }
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(anchor.ContextMenu, menu)) anchor.ContextMenu = null;
            ReturnFocusFromToolbarPopup(anchor, ReaderToolbar, ArchiveReaderPane, FocusSelectedPostOrList);
        };
        ShowThreadMenu(menu, anchor);
    }

    /// <summary>How the "Thread" menu is shown at its button (a test records it instead of opening a popup).</summary>
    internal Action<ContextMenu, Control> ShowThreadMenu { get; set; } = static (menu, origin) => menu.Open(origin);

    private bool DismissReaderThreadMenu() => PopupToggle.Close(ReaderThreadOpen)
        || ReaderToolbar.More is { } more && PopupToggle.Close(more);

    /// <summary>Nothing runs and no dialog is open: the open thread is shown and the page is idle.</summary>
    private bool ThreadMenuReady => !_ended && !IsFilenameSearchOpen && _available && !_busy && !IsReaderDialogOpen && _thread != null;

    private bool OpenThreadIsWatched => _thread != null && CanRemoveWatch?.Invoke(_thread.Summary.Id) == true;

    internal ContextMenu BuildReaderThreadMenu()
    {
        ArchiveThreadSummary? summary = _thread?.Summary;
        // The row the shell callbacks resolve folder and source from when the thread is not (or no longer) in the lists.
        ArchiveThreadRow? row = summary == null ? null : new ArchiveThreadRow(summary);
        ResourceId? id = summary?.Id;
        ContextMenuBuilder builder = new ContextMenuBuilder().Named(Texts.T("reader.thread.menu"));

        void Add(string commandId, Action execute, Func<bool>? eligible = null, Func<string?>? whyNot = null,
            Func<string>? label = null, bool showShortcut = false)
        {
            bool CanExecute() => ThreadMenuReady && (eligible?.Invoke() ?? true);
            string? Reason() => !ThreadMenuReady ? ReaderThreadActionsReason ?? Texts.T("archive.command.busy")
                : eligible?.Invoke() == false ? whyNot?.Invoke() : null;
            builder.Command(commandId, execute, CanExecute(), Reason(), label?.Invoke(), showShortcut: showShortcut,
                availableWhen: CanExecute, reasonWhen: Reason, labelWhen: label);
        }

        bool capturing = summary?.CaptureEnabled == true;
        Add("archive.capture-toggle", () => _ = ToggleThreadCaptureAsync(), () => _setCapture != null,
            () => null, () => Texts.T("archive.captureOn"));
        Add("watch.check", () => _ = CheckThreadNowAsync(retry: false), CanRunThreadWatchAction, () => NoWatchActionReason("archive.command.noCheck"));
        Add("watch.retry-media", () => _ = CheckThreadNowAsync(retry: true), CanRunThreadWatchAction, () => NoWatchActionReason("archive.command.noRetry"));
        Add("rules.edit-scope", EditThreadRulesFromReader, () => CanEditThreadRules, () => Texts.T("archive.command.noWatch"),
            () => Texts.T("rules.thisThread"), showShortcut: true);
        builder.Section();

        // R15: the day calendar of the thread-info popover; it opens at the toolbar's date button (or under More).
        Add("reader.jump-to-day", () => OpenReaderThreadInfo(ReaderThreadDayOpen, ThreadInfoPage.Days), () => VisibleThreadProjection != null,
            () => Texts.T(IsProjectionPending ? "readerThreadInfo.loading" : "readerThreadInfo.empty"), showShortcut: true);

        // RL1: the post bookmarks manager (the archive list's button and the app menu open the same dialog); not from the large reader,
        // where the shell does not open it.
        // QW-A #10 (glue wave8): one entry for RL1 and QW-A; RL1's place and large-reader guard, QW-A's menu label.
        Add("post-bookmarks.open-manager", () => OpenPostBookmarks?.Invoke(), () => OpenPostBookmarks != null && !_largeReader,
            () => Texts.T("reader.thread.bookmarksUnavailable"), () => Texts.T("reader.thread.postBookmarks"));
        Add("thread.details", () => { if (row != null) _ = ShowArchiveDetailsAsync(row); });
        builder.Item("reader.review-changes", Texts.T("reader.changes.title"),
            () => OpenActions.Start(ReviewReaderChangesAsync, "reader.reviewChanges"),
            CanReviewReaderChanges, availableWhen: () => CanReviewReaderChanges,
            reasonWhen: () => ThreadMenuReady ? Texts.T("reader.changes.unavailable")
                : ReaderThreadActionsReason ?? Texts.T("archive.command.busy"),
            icon: CommandCatalog.Get("navigation.reading-history").Icon);
        // QW-A #7: the thread's media on the Media page (the thread: chip).
        // Alt+M acts in the reader (TryRouteReaderThreadKey), so the menu names it; the keys that only act in the lists stay unnamed here.
        Add("thread.show-in-media", () => { if (id != null) ShowThreadInMediaRequested?.Invoke(id, summary?.Title); }, () => ShowThreadInMediaRequested != null && id?.Thread != null,
            showShortcut: true);
        builder.Section();
        Add("location.open-folder", () => { if (row != null) RunArchiveLeadAction(row, "folder"); },
            () => SelectionLeadAction != null && !string.IsNullOrWhiteSpace(summary?.MediaDirectory), () => Texts.T("archive.command.noFolder"));
        Add("archive.check-local-files", () =>
        {
            if (id != null && CheckLocalFiles is { } checkLocal)
                OpenActions.Start(() => checkLocal(id, ArchiveReaderPane), "archive.check-local-files");
        }, () => id != null && _thread?.Summary.Id == id && CheckLocalFiles != null,
            () => Texts.T("archive.localCheck.unavailable"));
        Add("location.open-source", () => { if (row != null) RunArchiveLeadAction(row, "browser"); },
            () => SelectionLeadAction != null && !string.IsNullOrWhiteSpace(summary?.Url), () => Texts.T("archive.command.noSource"));
        Uri? thirdPartyArchive = OpenThirdPartyArchive is { } openArchive
            ? ThirdPartyThreadArchiveMenu.Add(builder, id, openArchive, () => ThreadMenuReady && _thread?.Summary.Id == id)
            : null;
        Add("selection.copy-links", () => { if (summary != null && CopySelectedUrls != null) _ = CopySelectedUrls(new[] { summary.Url }); },
            () => CopySelectedUrls != null && !string.IsNullOrWhiteSpace(summary?.Url), () => Texts.T("archive.command.noSource"),
            () => Texts.T("reader.thread.copyLink"));
        builder.Section();
        Add("watch.remove", () => { if (id != null && RemoveSelectedWatches != null) _ = RemoveSelectedWatches(new[] { id }); },
            () => RemoveSelectedWatches != null && OpenThreadIsWatched, () => Texts.T("archive.command.noWatch"));

        ContextMenu menu = builder.Build()!;
        ThirdPartyThreadArchiveMenu.Present(menu, thirdPartyArchive);
        MenuItem? capture = menu.Items.OfType<MenuItem>().FirstOrDefault(item => Equals(item.Tag, "archive.capture-toggle"));
        if (capture != null)
        {
            capture.ToggleType = MenuItemToggleType.CheckBox;
            capture.IsChecked = capturing;
            string captureTip = Texts.T("archive.captureOn") + " · " + Texts.T("archive.captureHint");
            ToolTip.SetTip(capture, captureTip);
            Avalonia.Automation.AutomationProperties.SetHelpText(capture, captureTip);
        }
        return menu;
    }

    // Installed once on the pane (it moves between the archive view and the large reader). The large reader's tunnel (OnReaderKeyDown) has already taken
    // "Rules for this thread" there; the archive view's reader had no handler for either key (audit 16.11.2026: Alt+M claimed the reader and did nothing).
    private void InitializeReaderThreadKeys()
    {
        PopupToggle.Prepare(ReaderThreadOpen);
        ReaderThreadOpen.Focusable = true;
        CommandBindings.ObservePresentation(ReaderThreadOpen, UpdateReaderThreadActions);
        InitializeToolbarPopupAnchor(ReaderToolbar);
        ArchiveReaderPane.AddHandler(KeyDownEvent, (_, e) => TryRouteReaderThreadKey(e), RoutingStrategies.Bubble);
    }

    /// <summary>
    /// "Show in Media" (Alt+M) and "Rules for this thread" for the thread the reader shows, the Thread menu's own entries, from any focus in the reader
    /// that is not a native editor. Unavailable: a message says why instead of nothing.
    /// </summary>
    internal bool TryRouteReaderThreadKey(KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.IsCapturing || CommandRouter.IsNativeInput(e.Source, e.Key) || IsReaderDialogOpen || _ended || _thread == null) return false;
        if (CommandBindings.Matches(e, "reader.thread-menu") && ReaderThreadOpen.IsEffectivelyEnabled
            && CommandRouter.IsRoutingContextActive(ArchiveReaderPane, e.Source))
        {
            e.Handled = true;
            OnReaderThreadMenuClick(ReaderThreadOpen, e);
            return true;
        }
        // The overview has no default key; a user shortcut (or the command palette's route through it) opens it like the toolbar button does.
        if (CommandBindings.Matches(e, "reader.thread-info") && ReaderThreadInfoOpen.IsEffectivelyEnabled
            && CommandRouter.IsRoutingContextActive(ArchiveReaderPane, e.Source))
        {
            e.Handled = true;
            OpenReaderThreadInfo(ReaderThreadInfoOpen, ThreadInfoPage.Overview);
            return true;
        }
        if (CommandBindings.Matches(e, "reader.jump-to-day") && ReaderThreadDayOpen.IsEffectivelyEnabled
            && CommandRouter.IsRoutingContextActive(ArchiveReaderPane, e.Source))
        {
            e.Handled = true;
            OpenReaderThreadInfo(ReaderThreadDayOpen, ThreadInfoPage.Days);
            return true;
        }
        if (CommandBindings.Matches(e, "thread.show-in-media"))
        {
            e.Handled = true;
            if (ThreadMenuReady && ShowThreadInMediaRequested != null && _thread.Summary.Id.Thread != null)
                ShowThreadInMediaRequested(_thread.Summary.Id, _thread.Summary.Title);
            else Message(Texts.T("archive.command.busy"));
            return true;
        }
        if (!_largeReader && CommandBindings.Matches(e, "rules.edit-scope"))
        {
            e.Handled = true;
            if (CanEditThreadRules) EditThreadRulesFromReader(); else Message(Texts.T("archive.command.noWatch"));
            return true;
        }
        return false;
    }

    private string NoWatchActionReason(string fallbackKey) => Texts.T(OpenThreadIsWatched ? fallbackKey : "archive.command.noWatch");

    /// <summary>Check now / retry missing media act on a watched thread; the host decides what is due and says so in its notice.</summary>
    private bool CanRunThreadWatchAction() => CheckSelectedWatches != null && OpenThreadIsWatched;

    internal Task CheckThreadNowAsync(bool retry)
    {
        if (!ThreadMenuReady || _thread == null || !CanRunThreadWatchAction()) return Task.CompletedTask;
        return CheckSelectedWatches!(new[] { _thread.Summary.Id }, retry);
    }
}
