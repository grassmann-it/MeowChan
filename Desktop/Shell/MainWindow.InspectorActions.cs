using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;

namespace MeowChan;

public partial class MainWindow
{
    private bool _inspectorCheckIsThread = true;
    private sealed record InspectorMenuSelection(DownloadMenuTarget Target, HashSet<object> Rows, WorkView View);
    private InspectorMenuSelection? _inspectorMenuSelection;
    private MenuItem? _inspectorPriorityAction;
    private bool _inspectorRemoveConfirming;

    private void InitializeInspectorActions()
    {
        BindInspectorCopyValues(null, null, null);
        InspectorActionRow.HoldProjection = () => InspectorMoreActions.Flyout?.IsOpen == true;
        foreach (Control action in InspectorActionRow.Children.Where(ActionLabelRow.GetOptional))
            action.PropertyChanged += (_, e) =>
            {
                if (e.Property != IsVisibleProperty) return;
                InspectorMoreActions.Flyout?.Hide();
                RefreshInspectorOverflow();
            };
    }

    private void LocalizeInspectorActions()
    {
        ApplyInspectorReadAndGallery();
        RefreshInspectorRemoveLabel(DownloadList(DownloadsTabs.SelectedIndex == 1).SelectedItems.Count);
        LocalizeInspectorCheck();
        LocalizeInspectorOpenFolder();
        PresentInspectorAction(InspectorBrowserAction, "location.open-source", Texts.T("detail.browser"));
        CommandBindings.Apply(InspectorOpenBrowserButton, "location.open-source",
            () => WorkspaceCommandBusy ? Texts.T("menu.unavailable.busy") : null);
        PresentInspectorPause();
        CommandBindings.Apply(InspectorRulesMenu, "rules.edit-scope");
        LocalizeInspectorMenuItem(InspectorArchiveMenu, "downloads.completed.showInArchive", "archive");
        LocalizeInspectorMenuItem(InspectorWatchSettingsMenu, "detail.watchSettings", "sliders");
        PresentInspectorAction(InspectorRetryAction, "watch.retry-media", CommandCatalog.Label("watch.retry-media"));
        CommandBindings.Apply(InspectorHtmlExport, "export.open-html-dialog", InspectorLocalActionBusyReason);
        CommandBindings.ApplyLabeled(InspectorInfoGallery, "gallery.open", Texts.T("detail.infoOpenGallery"), describe: null, wrapLabel: true);
        CommandBindings.ApplyLabeled(InspectorInfoExport, "export.open-html-dialog", Texts.T("detail.infoExportHtml"), describe: null, wrapLabel: true);
        InspectorInfoArchive.Content = Texts.T("downloads.completed.showInArchive");
        CommandBindings.Apply(InspectorReadMenu, "thread.read", () => InspectorLocalActionReason(SingleSelectedThread()));
        CommandBindings.Apply(InspectorRetryMenu, "watch.retry-media",
            () => InspectorRetryMenu.IsEnabled ? null : Texts.T("menu.unavailable.nothingToRetry"),
            InspectorRetryLabel);
        SetInspectorIcon(InspectorMoreActions, "more-horizontal", "detail.moreActions");
        SetInspectorIcon(InspectorCopyUrlButton, "copy", "action.copyUrl");
        SetInspectorIcon(InspectorCopyDirectoryButton, "copy", "detail.copyDirectory");
        InspectorUrlIcon.Content ??= CommandBindings.NamedIcon("link", 14);
        InspectorDirectoryIcon.Content ??= CommandBindings.NamedIcon("folder", 14);
        AutomationProperties.SetName(InspectorUrl, Texts.T("detail.url"));
        AutomationProperties.SetName(InspectorDirectory, Texts.T("detail.directory"));
        LocalizeInspectorCopyMenu(InspectorCopyUrlMenu, "action.copyUrl");
        LocalizeInspectorCopyMenu(InspectorCopyDirectoryMenu, "detail.copyDirectory");
        UpdateInspectorCopyDirectoryTip(_inspectorCopyValues == null || !string.IsNullOrWhiteSpace(_inspectorCopyValues.Directory));
        LocalizeInspectorMedia();
        RefreshInspectorLocalActions(SingleSelectedThread());
    }

    private static string InspectorRemoveLabel(int count)
    {
        string label = CommandCatalog.Label("watch.remove");
        return count > 1 ? label + $" ({count})" : label;
    }

    private void RefreshInspectorRemoveLabel(int count)
    {
        string label = InspectorRemoveLabel(count);
        if (AutomationProperties.GetName(InspectorRemoveButton) != label)
            CommandBindings.Apply(InspectorRemoveButton, "watch.remove", InspectorRemoveHelp, () => InspectorRemoveLabel(count));
        PresentInspectorAction(InspectorRemoveAction, "watch.remove", label, name: label, tip: InspectorRemoveHelp());
    }

    private string InspectorRemoveHelp()
    {
        string hint = Texts.T(DownloadsTabs.SelectedIndex == 1 ? "detail.boardRemoveHint" : "detail.removeHint");
        if (!_restoreCompleted) return Texts.T("menu.unavailable.restoring") + " · " + hint;
        return CanRemoveFromInspector ? hint : Texts.T("menu.unavailable.busy") + " · " + hint;
    }

    private bool CanRemoveFromInspector => _restoreCompleted && !RowCommandBusy && !_selectionCommandRunning
        && !_massRetryConfirming && !_inspectorRemoveConfirming;

    private void ApplyInspectorReadAndGallery()
    {
        if (_isClosing) return;
        LocalizeInspectorRead();
        CommandBindings.Apply(InspectorGallery, "gallery.open", () => InspectorLocalActionReason(SingleSelectedThread()));
    }

    private void LocalizeInspectorRead()
    {
        if (_isClosing) return;
        string? reason = InspectorLocalActionReason(SingleSelectedThread());
        PresentInspectorAction(InspectorReadPosts, "thread.read", CommandCatalog.Label("thread.read"),
            tip: CommandBindings.Tooltip("thread.read", reason));
        ToolTip.SetShowOnDisabled(InspectorReadPosts, true);
        CommandBindings.ObservePresentation(InspectorReadPosts, LocalizeInspectorRead);
    }

    private string? InspectorCheckReason(bool hasSelection, bool canCheck)
    {
        if (!hasSelection) return null;
        if (!_restoreCompleted) return Texts.T("menu.unavailable.restoring");
        if (WorkspaceCommandBusy) return Texts.T("menu.unavailable.busy");
        if (canCheck) return null;
        return Texts.T(_session.Projection.IsPaused ? "check.paused" : "menu.unavailable.nothingToCheck");
    }

    private string? InspectorCheckReason()
    {
        object? selected = GetWorkspaceSelection();
        if (selected == null) return null;
        if (!_restoreCompleted) return Texts.T("menu.unavailable.restoring");
        if (WorkspaceCommandBusy) return Texts.T("menu.unavailable.busy");
        bool canCheck = selected is ThreadRow
            ? SelectedThreads().Any(row => _session.CanRequestCheck(new(DiagnosticTargetKind.Thread, row.WatchId)))
            : SelectedBoards().Any(row => _session.CanRequestCheck(new(DiagnosticTargetKind.Board, row.WatchId)));
        return InspectorCheckReason(hasSelection: true, canCheck);
    }

    private void LocalizeInspectorCheck()
    {
        PresentInspectorCheck(InspectorCheckReason());
        CommandBindings.Apply(InspectorCheckMenu, "watch.check", InspectorCheckReason, InspectorCheckLabel);
    }

    private void ApplyInspectorCheck(bool canCheck)
    {
        PresentInspectorCheck(InspectorCheckReason(hasSelection: true, canCheck));
        InspectorRemoveAction.IsEnabled = InspectorRemoveButton.IsEnabled = CanRemoveFromInspector;
        if (InspectorMoreActions.Flyout?.IsOpen != true) return;
        if (InspectorCheckMenu.IsVisible && InspectorCheckMenu.IsEnabled != InspectorCheckButton.IsEnabled)
            InspectorMoreActions.Flyout.Hide();
    }

    private string InspectorCheckLabel()
    {
        string label = Texts.T(_inspectorCheckIsThread ? "check.action" : "check.boardAction");
        if (_inspectorMenuSelection?.Target is not { WatchIds.Length: > 1 } target) return label;
        return Texts.T("selection.actionSubset", label, target.Checkable.Length, target.WatchIds.Length);
    }

    private string InspectorRetryLabel()
    {
        string label = CommandCatalog.Label("watch.retry-media");
        if (_inspectorMenuSelection?.Target is not { WatchIds.Length: > 1 } target) return label;
        return Texts.T("selection.actionSubset", label, target.Retriable.Length, target.WatchIds.Length);
    }

    private void PresentInspectorCheck(string? reason)
    {
        if (_isClosing) return;
        string label = Texts.T(_inspectorCheckIsThread ? "check.action" : "check.boardAction");
        PresentInspectorAction(InspectorCheckButton, "watch.check", Texts.T("detail.check"), name: label,
            tip: CommandBindings.Tooltip("watch.check", reason, visibleLabel: label));
        ToolTip.SetShowOnDisabled(InspectorCheckButton, true);
        CommandBindings.ObservePresentation(InspectorCheckButton, LocalizeInspectorCheck);
    }

    private void ApplyInspectorOpenFolder(bool single, string? directory)
    {
        string? reason = InspectorOpenFolderReason(single, directory);
        string tip = CommandBindings.Tooltip("location.open-folder", reason);
        SetInspectorControlText(InspectorFolderAction, CommandCatalog.Label("location.open-folder"), tip);
        ToolTip.SetShowOnDisabled(InspectorFolderAction, true);
    }

    private void LocalizeInspectorOpenFolder()
    {
        PresentInspectorAction(InspectorFolderAction, "location.open-folder", Texts.T("detail.folder"));
        object? selection = GetWorkspaceSelection();
        string? directory = selection switch
        {
            ThreadRow thread => thread.DownloadDirectory,
            BoardRow board => board.DownloadDirectory,
            _ => null
        };
        bool single = selection != null && DownloadList(selection is BoardRow).SelectedItems.Count == 1;
        ApplyInspectorOpenFolder(single, directory);
        CommandBindings.Apply(InspectorOpenFolderButton, "location.open-folder", () => InspectorOpenFolderReason(single, directory));
    }

    private string? InspectorOpenFolderReason(bool single, string? directory) => !single ? null
        : WorkspaceCommandBusy ? Texts.T("menu.unavailable.busy")
        : string.IsNullOrWhiteSpace(directory) ? Texts.T("detail.noDirectory") : null;

    private static void PresentInspectorAction(Button button, string id, string label, string? name = null, string? tip = null)
    {
        if (button.Content is GalleryToolbarActionContent content) content.Text = label;
        else button.Content = new GalleryToolbarActionContent(CommandBindings.Icon(id, 16), label);
        CommandBindings.BindExisting(button, id);
        SetInspectorControlText(button, name ?? CommandCatalog.Label(id), tip ?? CommandBindings.Tooltip(id));
    }

    // ReaderActions updates both surfaces while applying the current selection.
    private static void ApplyInspectorLocalActionTip(MenuItem item, string commandId, string? reason)
    {
        string tip = CommandBindings.Tooltip(commandId, reason);
        ToolTip.SetTip(item, tip);
        AutomationProperties.SetHelpText(item, tip);
    }

    private static void SetInspectorIcon(ContentControl control, string icon, string labelKey, bool opensMenu = false)
    {
        control.Content ??= opensMenu
            ? WorkspaceIcons.WithFlyoutChevron(CommandBindings.NamedIcon(icon), compact: true)
            : CommandBindings.NamedIcon(icon);
        string label = Texts.T(labelKey);
        SetInspectorControlText(control, label, label);
    }

    private static void SetInspectorControlText(Control control, string label, string tip)
    {
        if (AutomationProperties.GetName(control) != label) AutomationProperties.SetName(control, label);
        if (AutomationProperties.GetHelpText(control) != tip) AutomationProperties.SetHelpText(control, tip);
        SetInspectorTip(control, tip);
    }

    private static void LocalizeInspectorCopyMenu(MenuItem menu, string key) =>
        LocalizeInspectorMenuItem(menu, key, "copy");

    private static void LocalizeInspectorMenuItem(MenuItem menu, string key, string icon)
    {
        string label = Texts.T(key);
        menu.Header = label;
        AutomationProperties.SetName(menu, label);
        menu.Icon ??= CommandBindings.NamedIcon(icon);
    }

    private void PresentInspectorPause()
    {
        bool paused = _session.Projection.IsPaused;
        bool transitioning = _session.Projection.IsPauseTransitioning;
        string state = paused ? "paused" : "running";
        string label = Texts.T(transitioning ? "action.pausingShort" : paused ? "action.resume" : "action.pause");
        string tip = CommandBindings.Tooltip("session.pause");
        string shortLabel = _inspectorSingleLineHead && !transitioning && !paused ? Texts.T("detail.pauseShort") : label;
        InspectorPauseButton.IsEnabled = _restoreCompleted && !WorkspaceCommandBusy && !transitioning;
        if (!Equals(InspectorPauseButton.Tag, state))
        {
            InspectorPauseButton.Tag = state;
            InspectorPauseButton.Content = new GalleryToolbarActionContent(CommandBindings.Icon("session.pause", 16, state), label);
        }
        PresentInspectorAction(InspectorPauseButton, "session.pause", shortLabel, name: label, tip: tip);
        if (AutomationProperties.GetName(InspectorPauseMenu) != label)
            CommandBindings.ApplyStateful(InspectorPauseMenu, "session.pause", state: () => state, label: () => label);
        InspectorPauseMenu.IsEnabled = InspectorPauseButton.IsEnabled;
    }

    private bool _inspectorRetryInMenu;

    private void RefreshInspectorOptions(ThreadRow[] threads, int boardCount, bool retryOfferedInProblems)
    {
        WorkView view = ConfiguredWorkView;
        int count = threads.Length + boardCount;
        bool single = count == 1;
        bool singleThread = threads.Length == 1;
        bool Allowed(Control control) => WorkViewPolicy.Resolve(WorkViewElement.GetId(control)!, view) != Presence.Hidden;

        if (_inspectorMenuSelection is { } menu && !IsInspectorSelectionCurrent(menu))
        {
            _inspectorMenuSelection = null;
            InspectorMoreActions.Flyout?.Hide();
        }

        // Core actions keep their order and get the width for an icon before any label is added.
        SetInspectorCoreAction(InspectorReadPosts, singleThread && Allowed(InspectorReadPosts));
        SetInspectorCoreAction(InspectorPauseButton, threads.Length > 0);
        SetInspectorCoreAction(InspectorCheckButton, count > 0 && Allowed(InspectorCheckButton));
        ActionLabelRow.SetOffered(InspectorFolderAction, single && Allowed(InspectorFolderAction));
        ActionLabelRow.SetOffered(InspectorBrowserAction, single && Allowed(InspectorBrowserAction));
        bool canRetry = !retryOfferedInProblems && threads.Any(row => row.CanRetryMedia) && Allowed(InspectorMediaRetryButton);
        ActionLabelRow.SetOffered(InspectorRetryAction, singleThread && canRetry);
        _inspectorRetryInMenu = canRetry && !singleThread;

        InspectorInfoActions.IsVisible = singleThread && InspectorLocalActionsAllowed;
        UpdateInspectorInfoSectionsLayout();
        RefreshInspectorSecondaryMenu(single, singleThread, threads.Length > 0);
        RefreshInspectorRemoval(count, boardCount > 1);
        InspectorMoreActions.IsVisible = single || threads.Length > 0;
        if (InspectorMoreActions.IsVisible)
        {
            string name = Texts.T("detail.moreActions") + " · " + InspectorTitle.Text;
            SetInspectorControlText(InspectorMoreActions, name, name);
        }
        PresentInspectorPause();
        RefreshInspectorOverflow();
        RefreshMediaRetryControls();
    }

    private void RefreshInspectorRemoval(int count, bool multipleBoards)
    {
        bool remove = count > 0
            && WorkViewPolicy.Resolve(WorkViewElement.GetId(InspectorRemoveButton)!, ConfiguredWorkView) != Presence.Hidden;
        InspectorRemoveAction.IsVisible = remove && multipleBoards;
        InspectorRemoveButton.IsVisible = remove && !multipleBoards;
        InspectorRemoveAction.IsEnabled = InspectorRemoveButton.IsEnabled = remove && CanRemoveFromInspector;
        RefreshInspectorRemoveLabel(count);
    }

    private bool InspectorLocalActionsAllowed => WorkViewGate.Visible(InspectorReadPosts, ConfiguredWorkView);

    private void RefreshInspectorSecondaryMenu(bool single, bool singleThread, bool hasThreads)
    {
        bool local = singleThread && InspectorLocalActionsAllowed;
        bool info = ActiveInspectorTab == InspectorDetailTab.Info;
        bool MissingFromInfo(Control action) => !info || !action.IsEffectivelyVisible;
        InspectorGallery.IsVisible = local && MissingFromInfo(InspectorInfoGallery);
        InspectorArchiveMenu.IsVisible = local && MissingFromInfo(InspectorInfoArchive);
        InspectorHtmlExport.IsVisible = local && MissingFromInfo(InspectorInfoExport);
        InspectorRulesMenu.IsVisible = single && MissingFromInfo(InspectorInfoRules);
        InspectorWatchSettingsMenu.IsVisible = (single || hasThreads) && MissingFromInfo(InspectorInfoWatchSettings);

        bool copy = single && WorkViewGate.Visible(InspectorSourceDetails, ConfiguredWorkView);
        InspectorCopyUrlMenu.IsVisible = copy && InspectorCopyUrlButton.IsEnabled && MissingFromInfo(InspectorCopyUrlButton);
        InspectorCopyDirectoryMenu.IsVisible = copy && InspectorCopyDirectoryButton.IsEnabled && MissingFromInfo(InspectorCopyDirectoryButton);
    }

    private static void SetInspectorCoreAction(Button button, bool offered)
    {
        ActionLabelRow.SetOffered(button, offered);
        if (!ActionLabelRow.GetOptional(button)) button.IsVisible = offered;
    }

    private void RefreshInspectorOverflow()
    {
        static bool Overflowed(Control control) => ActionLabelRow.GetOffered(control) && !ActionLabelRow.OnRow(control);
        InspectorReadMenu.IsVisible = Overflowed(InspectorReadPosts);
        InspectorPauseMenu.IsVisible = Overflowed(InspectorPauseButton);
        InspectorCheckMenu.IsVisible = Overflowed(InspectorCheckButton);
        InspectorOpenFolderButton.IsVisible = Overflowed(InspectorFolderAction);
        InspectorOpenBrowserButton.IsVisible = Overflowed(InspectorBrowserAction);
        InspectorRetryMenu.IsVisible = _inspectorRetryInMenu || Overflowed(InspectorRetryAction);
        RefreshInspectorMenuSeparators();
    }

    private void RefreshInspectorMenuSeparators()
    {
        bool work = InspectorReadMenu.IsVisible || InspectorPauseMenu.IsVisible || InspectorCheckMenu.IsVisible
            || InspectorRetryMenu.IsVisible || InspectorGallery.IsVisible || InspectorHtmlExport.IsVisible || InspectorArchiveMenu.IsVisible;
        bool locations = InspectorOpenFolderButton.IsVisible || InspectorOpenBrowserButton.IsVisible
            || InspectorCopyUrlMenu.IsVisible || InspectorCopyDirectoryMenu.IsVisible;
        InspectorLocationSeparator.IsVisible = work && locations;
        InspectorWatchSeparator.IsVisible = (work || locations) && (InspectorRulesMenu.IsVisible || InspectorWatchSettingsMenu.IsVisible
            || InspectorRemoveButton.IsVisible || InspectorPriorityMenu.IsVisible || _inspectorPriorityAction?.IsVisible == true);
    }

    private bool IsInspectorSelectionCurrent(InspectorMenuSelection menu)
    {
        DownloadMenuTarget target = menu.Target;
        if (_isClosing || _selectedPage != WorkspacePage.Downloads || _largeReaderOpen || _galleryCoversWorkspace
            || IsDownloadsWatcherTab || target.Boards != (DownloadsTabs.SelectedIndex == 1) || _sessionRowsApplying
            || !InspectorSelection.IsEffectivelyVisible || menu.View != ConfiguredWorkView) return false;
        if (target.Boards)
            return LeadBoard is { } board && board.WatchId == target.LeadWatch
                && board.Url == target.Url && board.DownloadDirectory == target.Folder
                && menu.Rows.SetEquals(SelectedBoards());
        return LeadThread is { } thread && thread.WatchId == target.LeadWatch
            && thread.Url == target.Url && thread.DownloadDirectory == target.Folder
            && menu.Rows.SetEquals(SelectedThreads());
    }

    // The inline repair and the error section share the same single-watch action.
    private void OnInspectorRetryActionClick(object? sender, RoutedEventArgs e) => OnRetryMissingMediaClick(InspectorRetryMenu, e);

    private void OnInspectorMoreActionsOpening(object? sender, EventArgs e)
    {
        if (sender is not MenuFlyout flyout) return;
        _inspectorMenuSelection = CaptureInspectorMenuSelection();
        DownloadMenuTarget? target = _inspectorMenuSelection?.Target;
        ThreadRow[] threads = target is { Boards: false } ? SelectedThreads() : [];
        int count = target?.WatchIds.Length ?? 0;
        RefreshInspectorSecondaryMenu(count == 1, threads.Length == 1, threads.Length > 0);
        RefreshInspectorRemoval(count, target is { Boards: true, WatchIds.Length: > 1 });
        RefreshInspectorOverflow();
        InspectorOpenFolderButton.IsEnabled = InspectorFolderAction.IsEnabled;
        InspectorOpenBrowserButton.IsEnabled = InspectorBrowserAction.IsEnabled;
        InspectorReadMenu.IsEnabled = InspectorReadPosts.IsEnabled;
        InspectorCheckMenu.IsEnabled = target?.Checkable.Length > 0 && InspectorCheckButton.IsEnabled;

        InspectorMenuSelection? menu = _inspectorMenuSelection;
        bool CanPrioritize() => menu != null && ReferenceEquals(menu, _inspectorMenuSelection)
            && CanUseInspectorMenu(menu) && UserPriorityAvailable();
        MenuItem[] priorities = threads.Length > 0 && UserPriorityAvailable()
            ? CreateUserPriorityMenuItems(threads, _restoreCompleted, CanPrioritize, IsCurrentUserPriorityRow,
                (rows, high) => ApplyFrozenUserPriority(rows, high)) : [];
        if (_inspectorPriorityAction != null) flyout.Items.Remove(_inspectorPriorityAction);
        _inspectorPriorityAction = priorities.Length == 1 ? priorities[0] : null;
        if (_inspectorPriorityAction != null)
            flyout.Items.Insert(flyout.Items.IndexOf(InspectorPriorityMenu), _inspectorPriorityAction);
        InspectorPriorityMenu.IsVisible = priorities.Length > 1;
        InspectorPriorityMenu.Header = Texts.T("detail.priority");
        InspectorPriorityMenu.Icon ??= CommandBindings.NamedIcon("arrow-up");
        InspectorPriorityMenu.ItemsSource = priorities.Length > 1 ? priorities : null;
        RefreshInspectorMenuSeparators();
        RefreshMediaRetryControls();
        CommandBindings.Refresh(InspectorReadMenu);
        CommandBindings.Refresh(InspectorCheckMenu);
        CommandBindings.Refresh(InspectorRetryMenu);
        CommandBindings.Apply(InspectorOpenFolderButton, "location.open-folder",
            () => InspectorOpenFolderReason(target?.WatchIds.Length == 1, target?.Folder));
        CommandBindings.Refresh(InspectorOpenBrowserButton);
        CommandBindings.Refresh(InspectorRemoveButton);
    }

    private InspectorMenuSelection? CaptureInspectorMenuSelection()
    {
        bool boards = DownloadsTabs.SelectedIndex == 1;
        if (CaptureDownloadMenu(boards) is not { } target) return null;
        return new(target, new HashSet<object>(boards ? SelectedBoards() : SelectedThreads(), ReferenceEqualityComparer.Instance),
            ConfiguredWorkView);
    }

    private void OnInspectorLocationClick(object? sender, RoutedEventArgs e)
    {
        if (WorkspaceCommandBusy || CaptureInspectorMenuSelection() is not { Target.WatchIds.Length: 1 } menu
            || !CanUseInspectorMenu(menu)) return;
        DownloadMenuTarget target = menu.Target;
        if (ReferenceEquals(sender, InspectorFolderAction) && InspectorFolderAction.IsEnabled) OpenWatchFolders(target.Lead, target.Folder);
        else if (ReferenceEquals(sender, InspectorBrowserAction) && InspectorBrowserAction.IsEnabled) OpenTarget(target.Url);
    }

    private void OnInspectorRemoveActionClick(object? sender, RoutedEventArgs e)
    {
        if (CaptureInspectorMenuSelection() is { } menu)
            OpenActions.Start(() => StopWatchingFromInspectorAsync(menu), "watch.remove");
    }

    private void OnInspectorMoreActionsClosed(object? sender, EventArgs e)
    {
        InspectorMenuSelection? closed = _inspectorMenuSelection;
        InspectorActionRow.InvalidateMeasure();
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(closed, _inspectorMenuSelection) && InspectorMoreActions.Flyout?.IsOpen != true)
            {
                _inspectorMenuSelection = null;
                ArrangeInspectorHeader();
            }
        });
    }

    private bool CanUseInspectorMenu(InspectorMenuSelection menu) =>
        _restoreCompleted && !RowCommandBusy && !_selectionCommandRunning && IsInspectorSelectionCurrent(menu);

    private void OnInspectorMoreItemClick(object? sender, RoutedEventArgs e)
    {
        if (_inspectorMenuSelection is not { } menu || !CanUseInspectorMenu(menu)
            || sender is not MenuItem { IsEnabled: true, IsVisible: true }) return;
        DownloadMenuTarget target = menu.Target;
        if (ReferenceEquals(sender, InspectorReadMenu) && InspectorReadPosts.IsEnabled)
            OpenActions.Start(() => OpenFrozenReaderAsync(target, InspectorMoreActions), "inspector.read");
        else if (ReferenceEquals(sender, InspectorPauseMenu) && InspectorPauseButton.IsEnabled)
            OnPauseClick(sender, e);
        else if (ReferenceEquals(sender, InspectorCheckMenu) && InspectorCheckButton.IsEnabled)
            OpenActions.Start(() => RunCheckTargetsAsync(target.Checkable, retry: false, item =>
                IsCurrentInspectorRow(menu, item.WatchId) && IsCurrentDownloadTarget(item) && _session.CanRequestCheck(item)), "watch.check");
        else if (ReferenceEquals(sender, InspectorRetryMenu))
            OpenActions.Start(() => RunCheckTargetsAsync(target.Retriable, retry: true, item =>
                IsCurrentInspectorRow(menu, item.WatchId) && IsCurrentDownloadTarget(item) && !_mediaRetryCommands.Contains(item.WatchId)
                && _session.CanRetryMissingMedia(item.WatchId)), "watch.retry-media");
        else if (ReferenceEquals(sender, InspectorGallery) || ReferenceEquals(sender, InspectorHtmlExport) || ReferenceEquals(sender, InspectorArchiveMenu))
            InvokeInspectorLocalAction((Control)sender, menu, InspectorMoreActions);
        else if (ReferenceEquals(sender, InspectorRulesMenu)) EditFrozenRules(target.Lead);
        else if (ReferenceEquals(sender, InspectorWatchSettingsMenu)) ShowSettingsAt(SettingsFieldId.RecheckTimer);
        else if (ReferenceEquals(sender, InspectorOpenFolderButton)) OpenWatchFolders(target.Lead, target.Folder);
        else if (ReferenceEquals(sender, InspectorOpenBrowserButton)) OpenTarget(target.Url);
        else if (ReferenceEquals(sender, InspectorCopyUrlMenu)) CopyInspectorValue(target.Url, InspectorCopyUrlStatus, "detail.urlCopied");
        else if (ReferenceEquals(sender, InspectorCopyDirectoryMenu)) CopyInspectorValue(target.Folder, InspectorCopyDirectoryStatus, "media.copyPath.done");
        else if (ReferenceEquals(sender, InspectorRemoveButton) && CanRemoveFromInspector)
            OpenActions.Start(() => StopWatchingFromInspectorAsync(menu), "watch.remove");
    }

    private void OnInspectorInfoActionClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } button
            && CaptureInspectorMenuSelection() is { } menu)
            InvokeInspectorLocalAction(button, menu, button);
    }

    private void InvokeInspectorLocalAction(Control action, InspectorMenuSelection menu, Control origin)
    {
        if (menu.Target is not { Boards: false, Threads.Length: 1, WatchIds.Length: 1 } target
            || !CanUseInspectorMenu(menu) || !InspectorLocalActionsAllowed
            || LeadRowOf(target) is not { } row) return;

        if (ReferenceEquals(action, InspectorHtmlExport) || ReferenceEquals(action, InspectorInfoExport))
        {
            if (InspectorLocalActionBusyReason() == null)
                OpenActions.Start(() => ExportFrozenThreadsAsync(target.Threads, origin), "inspector.export");
        }
        else if (ReferenceEquals(action, InspectorGallery) || ReferenceEquals(action, InspectorInfoGallery))
        {
            bool Current() => CanUseInspectorMenu(menu) && InspectorLocalActionsAllowed
                && InspectorLocalActionReason(row) == null && AllowsInspectorPixels(target.Lead);
            if (Current())
                OpenActions.Start(() => OpenGalleryAsync(target.Lead, origin: origin, stillRequested: Current), "inspector.gallery");
        }
        else if (InspectorLocalActionReason(row) == null)
            OpenActions.Start(() => ShowThreadInArchiveAsync(target.Lead), "inspector.archive");
    }

    private bool IsCurrentInspectorRow(InspectorMenuSelection menu, long id)
    {
        object? row = menu.Target.Boards ? _boardRows.GetValueOrDefault(id) : _threadRows.GetValueOrDefault(id);
        return row != null && menu.Rows.Contains(row);
    }

    private async Task StopWatchingFromInspectorAsync(InspectorMenuSelection menu)
    {
        if (!CanRemoveFromInspector || !IsInspectorSelectionCurrent(menu)) return;
        DownloadMenuTarget target = menu.Target;
        bool boards = target.Boards;
        string label = InspectorRemoveLabel(target.WatchIds.Length);
        _inspectorRemoveConfirming = true;
        bool confirmed;
        try
        {
            confirmed = await DialogPrompt.ConfirmAsync(this, label,
                Texts.T(boards ? "detail.boardRemoveHint" : "detail.removeHint"),
                CommandCatalog.Label("watch.remove"), Texts.T("action.cancel"), danger: true, automationId: "InspectorRemoveConfirm");
        }
        finally { _inspectorRemoveConfirming = false; }
        if (!confirmed || !CanRemoveFromInspector || !IsInspectorSelectionCurrent(menu)) return;
        await RemoveWatchesWithUndoAsync(target.WatchIds, boards, id => IsCurrentInspectorRow(menu, id)
            ? RemoveVisibleDownloadWatchAsync(id, boards) : Task.FromResult(false));
        if (_isClosing || _selectedPage != WorkspacePage.Downloads || IsDownloadsWatcherTab
            || boards != (DownloadsTabs.SelectedIndex == 1) || InspectorMoreActions.IsEffectivelyVisible) return;
        if (FocusManager?.GetFocusedElement() is null || InspectorMoreActions.IsKeyboardFocusWithin)
            DownloadList(boards).Focus();
    }
}
