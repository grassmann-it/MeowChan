using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class ArchivePage
{
    /// <summary>The unconditional catalog commands in the "Thread" menu, in order.</summary>
    internal static readonly string[] ReaderThreadMenuIds =
    {
        "reader.thread-info", "reader.jump-to-day", "thread.tags", "thread.favorite-toggle", "export.open-html-dialog",
        "archive.capture-toggle", "watch.check", "watch.retry-media", "rules.edit-scope",
        "thread.details", "thread.show-in-media", "location.open-folder", "location.open-source", "selection.copy-links",
        "watch.remove"
    };

    private void OnReaderThreadMenuClick(object? sender, RoutedEventArgs e)
    {
        if (!ThreadMenuReady || sender is not Button origin) return;
        Button anchor = ToolbarPopupAnchor(origin, ReaderToolbar, origin) as Button ?? origin;
        if (ReferenceEquals(_readerThreadInfo?.Target, anchor) && DismissReaderThreadInfo()) return;
        if (PopupToggle.ConsumeActivation(anchor)) return;
        if (ReferenceEquals(anchor, ReaderToolbar.More)) ReaderToolbar.More!.IsChecked = false;
        ContextMenu menu = BuildReaderThreadMenu(anchor);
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
            ReturnFocusFromToolbarPopup(anchor, ReaderToolbar, ArchiveReaderPane, () => FocusReaderThreadMenu(anchor));
        };
        ShowThreadMenu(menu, anchor);
    }

    /// <summary>How the "Thread" menu is shown at its button (a test records it instead of opening a popup).</summary>
    internal Action<ContextMenu, Control> ShowThreadMenu { get; set; } = static (menu, origin) => menu.Open(origin);

    private bool DismissReaderThreadMenu() =>
        CloseReaderDownloadMenu() || CloseReaderThreadMenu() || CloseReaderFindOptions(restoreFocus: true);

    private bool CloseReaderThreadMenu() => PopupToggle.Close(ReaderThreadOpen)
        || ReaderToolbar.More is { } more && PopupToggle.Close(more)
        || CloseReaderThreadSubmenu();

    private bool CloseReaderThreadSubmenu()
    {
        if (ReaderToolbar.OverflowPresentation(ReaderThreadOpen) is not CascadingMenu { Row.IsSubMenuOpen: true } submenu)
            return false;
        if (ReaderToolbar.More is { } more) more.IsChecked = false;
        submenu.Close();
        return true;
    }

    private void FocusReaderThreadMenu(Control anchor)
    {
        if (anchor.IsEffectivelyVisible && anchor.IsAttachedToVisualTree() && anchor.Focus()) return;
        if (ReaderThreadOpen.IsEffectivelyVisible && ReaderThreadOpen.IsAttachedToVisualTree() && ReaderThreadOpen.Focus()) return;
        FocusSelectedPostOrList();
    }

    /// <summary>Nothing runs and no dialog is open: the open thread is shown and the page is idle.</summary>
    private bool ThreadMenuReady => !_ended && !IsFilenameSearchOpen && _available && !_busy && !IsReaderDialogOpen && _thread != null;

    private bool OpenThreadIsWatched => _thread != null && CanRemoveWatch?.Invoke(_thread.Summary.Id) == true;

    private void AddReaderThreadCommand(ContextMenuBuilder builder, Func<bool> isCurrent, string commandId, Action execute,
        Func<bool>? eligible = null, Func<string?>? whyNot = null, Func<string>? label = null, bool showShortcut = false)
    {
        bool CanExecute() => isCurrent() && (eligible?.Invoke() ?? true);
        string? Reason() => !isCurrent() ? ReaderThreadActionsReason ?? Texts.T("archive.command.busy")
            : eligible?.Invoke() == false ? whyNot?.Invoke() : null;
        builder.Command(commandId, execute, CanExecute(), Reason(), label?.Invoke(), showShortcut: showShortcut,
            availableWhen: CanExecute, reasonWhen: Reason, labelWhen: label, keyContext: "reader");
    }

    private IReadOnlyList<Control> BuildReaderDownloadMenuItems(DesktopThreadEntry watch)
    {
        ResourceId id = watch.Snapshot.Id;
        int tab = ArchiveContentTabs.SelectedIndex;
        ContextMenuBuilder builder = new();
        // A newly added watch of the same thread has its own identity.
        bool IsCurrent() => ThreadMenuReady && tab == ArchiveContentTabs.SelectedIndex
            && ReadReaderDownloadWatch(out _)?.WatchId == watch.WatchId;

        AddReaderThreadCommand(builder, IsCurrent, "watch.check", () => OpenActions.Start(() => CheckThreadNowAsync(retry: false), "watch.check"),
            CanRunThreadWatchAction, () => NoWatchActionReason("archive.command.noCheck"));
        AddReaderThreadCommand(builder, IsCurrent, "watch.retry-media", () => OpenActions.Start(() => CheckThreadNowAsync(retry: true), "watch.retry-media"),
            CanRunThreadWatchAction, () => NoWatchActionReason("archive.command.noRetry"),
            () => Texts.T("reader.download.retryMedia"));
        AddReaderThreadCommand(builder, IsCurrent, "thread.details", () => SelectionDetailsRequested?.Invoke(id),
            label: () => CommandCatalog.Label("watch.show-in-downloads"));
        return builder.ComposeItems();
    }

    internal ContextMenu BuildReaderThreadMenu() => BuildReaderThreadMenu(ReaderThreadOpen);

    private ContextMenu BuildReaderThreadMenu(Control anchor)
    {
        ContextMenu menu = new() { ItemsSource = BuildReaderThreadMenuItems(anchor) };
        AutomationProperties.SetName(menu, Texts.T("reader.thread.menu"));
        return menu;
    }

    private IReadOnlyList<Control> BuildReaderThreadMenuItems(Control anchor)
    {
        ArchivedThreadView? thread = _thread;
        int tab = ArchiveContentTabs.SelectedIndex;
        ArchiveThreadSummary? summary = _thread?.Summary;
        // The row the shell callbacks resolve folder and source from when the thread is not (or no longer) in the lists.
        ArchiveThreadRow? row = summary == null ? null : new ArchiveThreadRow(summary);
        ResourceId? id = summary?.Id;
        ContextMenuBuilder builder = new();

        bool IsCurrent() => ThreadMenuReady && ReferenceEquals(thread, _thread) && tab == ArchiveContentTabs.SelectedIndex;

        void Add(string commandId, Action execute, Func<bool>? eligible = null, Func<string?>? whyNot = null,
            Func<string>? label = null, bool showShortcut = false) =>
            AddReaderThreadCommand(builder, IsCurrent, commandId, execute, eligible, whyNot, label, showShortcut);

        void OpenTool(Action action)
        {
            CloseReaderThreadMenu();
            if (IsCurrent()) action();
        }

        string ProjectionReason() => Texts.T(IsProjectionPending ? "readerThreadInfo.loading" : "readerThreadInfo.empty");
        if (InReaderThreadMenu(ReaderThreadInfoOpen))
            Add("reader.thread-info", () => OpenTool(() => OpenReaderThreadInfo(ReaderThreadInfoOpen, ThreadInfoPage.Overview, anchor)),
                () => VisibleThreadProjection != null, ProjectionReason, showShortcut: true);
        if (InReaderThreadMenu(ReaderThreadDayOpen))
            Add("reader.jump-to-day", () => OpenTool(() => OpenReaderThreadInfo(ReaderThreadDayOpen, ThreadInfoPage.Days, anchor)),
                () => VisibleThreadProjection != null, ProjectionReason, showShortcut: true);
        if (InReaderThreadMenu(ReaderTagsOpen))
            Add("thread.tags", () => OpenTool(() => OnOpenThreadTags(ReaderTagsOpen, new RoutedEventArgs())), showShortcut: true);
        if (InReaderThreadMenu(ArchiveCurrentThreadFavorite))
            Add("thread.favorite-toggle", () => { if (id != null) OpenActions.Start(() => ToggleThreadFavoriteAsync(id), "archive.thread.favorite"); },
                () => id != null && CanToggleThreadFavorite(id), () => Texts.T("media.selection.reason.unavailable"),
                () => Texts.T(id != null && _threadFavoriteIds.Contains(id) ? "archive.threadFavorite.remove" : "archive.threadFavorite.add"), showShortcut: true);
        if (InReaderThreadMenu(ExportArchiveButton))
            Add("export.open-html-dialog", () => OpenTool(() =>
            {
                if (id != null) OpenActions.Start(() => OpenExportCoreAsync(id, anchor, null, () => FocusReaderThreadMenu(anchor)), "archive.thread.export");
            }), () => id != null && _selectedThread == id && ExportArchiveButton.IsEnabled, () => Texts.T("archive.command.busy"),
                () => Texts.T("archive.export"), showShortcut: true);
        builder.Section();

        bool capturing = summary?.CaptureEnabled == true;
        Add("archive.capture-toggle", () => _ = ToggleThreadCaptureAsync(), () => _setCapture != null,
            () => null, () => Texts.T("archive.captureOn"));
        Add("watch.check", () => _ = CheckThreadNowAsync(retry: false), CanRunThreadWatchAction, () => NoWatchActionReason("archive.command.noCheck"));
        Add("watch.retry-media", () => _ = CheckThreadNowAsync(retry: true), CanRunThreadWatchAction, () => NoWatchActionReason("archive.command.noRetry"));
        Add("rules.edit-scope", EditThreadRulesFromReader, () => CanEditThreadRules, () => Texts.T("archive.command.noWatch"),
            () => Texts.T("rules.thisThread"), showShortcut: true);
        builder.Section();

        Add("thread.details", () => { if (row != null) _ = ShowArchiveDetailsAsync(row); });
        builder.Item("reader.review-changes", Texts.T("reader.changes.title"),
            () => OpenActions.Start(ReviewReaderChangesAsync, "reader.reviewChanges"),
            IsCurrent() && CanReviewReaderChanges, availableWhen: () => IsCurrent() && CanReviewReaderChanges,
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
        Add("location.open-source", () => { if (row != null) RunArchiveLeadAction(row, "browser"); },
            () => SelectionLeadAction != null && !string.IsNullOrWhiteSpace(summary?.Url), () => Texts.T("archive.command.noSource"));
        Uri? thirdPartyArchive = OpenThirdPartyArchive is { } openArchive
            ? ThirdPartyThreadArchiveMenu.Add(builder, id, openArchive, IsCurrent)
            : null;
        Add("selection.copy-links", () => { if (summary != null && CopySelectedUrls != null) _ = CopySelectedUrls(new[] { summary.Url }); },
            () => CopySelectedUrls != null && !string.IsNullOrWhiteSpace(summary?.Url), () => Texts.T("archive.command.noSource"),
            () => Texts.T("reader.thread.copyLink"));
        builder.Section();
        Add("watch.remove", () => { if (id != null && RemoveSelectedWatches != null) _ = RemoveSelectedWatches(new[] { id }); },
            () => RemoveSelectedWatches != null && OpenThreadIsWatched, () => Texts.T("archive.command.noWatch"));

        IReadOnlyList<Control> items = builder.ComposeItems();
        ThirdPartyThreadArchiveMenu.Present(items.OfType<MenuItem>(), thirdPartyArchive);
        MenuItem? capture = items.OfType<MenuItem>().FirstOrDefault(item => Equals(item.Tag, "archive.capture-toggle"));
        if (capture != null)
        {
            capture.ToggleType = MenuItemToggleType.CheckBox;
            capture.IsChecked = capturing;
            string captureTip = Texts.T("archive.captureOn") + " · " + Texts.T("archive.captureHint");
            ToolTip.SetTip(capture, captureTip);
            AutomationProperties.SetHelpText(capture, captureTip);
        }
        return items;
    }

    // Installed once on the pane (it moves between the archive view and the large reader). The large reader's tunnel (OnReaderKeyDown) has already taken
    // "Rules for this thread" there; the archive view's reader had no handler for either key (audit 16.11.2026: Alt+M claimed the reader and did nothing).
    private void InitializeReaderThreadKeys()
    {
        InitializeReaderDownloadStatus();
        PopupToggle.Prepare(ReaderThreadOpen);
        ReaderThreadOpen.Focusable = true;
        ReaderToolbar.UseOverflowSubmenu(ReaderThreadOpen, () => Texts.T("reader.thread.menu"),
            () => BuildReaderThreadMenuItems((Control?)ReaderToolbar.More ?? ReaderThreadOpen),
            CommandCatalog.Get("reader.thread-menu").Icon);
        CommandBindings.ObservePresentation(ReaderThreadOpen, UpdateReaderThreadActions);
        InitializeToolbarPopupAnchor(ReaderToolbar);
        VisibleThreadProjectionChanged += (_, _) => CloseReaderThreadMenu();
        ArchiveContentTabs.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, ArchiveContentTabs)) return;
            CloseReaderThreadMenu();
            CloseReaderDownloadMenu();
        };
        ArchiveReaderPane.DetachedFromVisualTree += (_, _) => CloseReaderThreadMenu();
        ArchiveReaderPane.AddHandler(KeyDownEvent, (_, e) => TryRouteReaderThreadKey(e), RoutingStrategies.Bubble);
    }

    /// <summary>
    /// "Show in Media" (Alt+M) and "Rules for this thread" for the thread the reader shows, the Thread menu's own entries, from any focus in the reader
    /// that is not a native editor. Unavailable: a message says why instead of nothing.
    /// </summary>
    internal bool TryRouteReaderThreadKey(KeyEventArgs e)
    {
        if (e.Handled || IsInlineMediaTagSource(e.Source) || ShortcutService.IsCapturing
            || CommandRouter.IsNativeInput(e.Source, e.Key) || IsReaderDialogOpen || _ended || _thread == null) return false;
        if (ShortcutService.Current.Matches(e, "thread.tags", "reader") && ThreadMenuReady
            && CommandRouter.IsRoutingContextActive(ArchiveReaderPane, e.Source))
        {
            e.Handled = true;
            OnOpenThreadTags(ReaderTagsOpen, e);
            return true;
        }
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
                ShowThreadInMediaRequested(_thread.Summary.Id, _thread.DisplayTitle);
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
