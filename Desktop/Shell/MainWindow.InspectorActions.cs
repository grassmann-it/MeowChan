using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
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
    private bool _inspectorGalleryOffered, _inspectorFolderOffered, _inspectorBrowserOffered;

    private void InitializeInspectorActionFit()
    {
        InspectorActionRow.ProjectionChanged += (_, _) => RefreshInspectorActionProjection();
        InspectorGalleryInline.Click += (_, _) => RunInlineInspectorAction(InspectorGallery, InspectorGalleryInline);
        InspectorFolderInline.Click += (_, _) => RunInlineInspectorAction(InspectorOpenFolderButton, InspectorFolderInline);
        InspectorBrowserInline.Click += (_, _) => RunInlineInspectorAction(InspectorOpenBrowserButton, InspectorBrowserInline);
    }

    private void LocalizeInspectorActions()
    {
        ApplyInspectorReadAndGallery();
        RefreshInspectorRemoveLabel(DownloadList(DownloadsTabs.SelectedIndex == 1).SelectedItems.Count);
        LocalizeInspectorCheck();
        LocalizeInspectorOpenFolder();
        CommandBindings.Apply(InspectorOpenBrowserButton, "location.open-source",
            () => WorkspaceCommandBusy ? Texts.T("menu.unavailable.busy") : null);
        PresentInspectorAction(InspectorRetryAction, "watch.retry-media", CommandCatalog.Label("watch.retry-media"));
        CommandBindings.Apply(InspectorHtmlExport, "export.open-html-dialog", () => InspectorLocalActionReason(SingleSelectedThread()));
        LocalizeInlineInspectorAction(InspectorGalleryInline, "gallery.open");
        LocalizeInlineInspectorAction(InspectorFolderInline, "location.open-folder");
        LocalizeInlineInspectorAction(InspectorBrowserInline, "location.open-source");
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
        SetInspectorSourceDetailsMenuText();
        LocalizeInspectorCopyMenu(InspectorCopyUrlMenu, "action.copyUrl");
        LocalizeInspectorCopyMenu(InspectorCopyDirectoryMenu, "detail.copyDirectory");
        UpdateInspectorCopyDirectoryTip(_inspectorCopyValues == null || !string.IsNullOrWhiteSpace(_inspectorCopyValues.Directory));
        LocalizeInspectorMedia();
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
        InspectorRemoveButton.IsEnabled = CanRemoveFromInspector;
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
        ToolTip.SetTip(InspectorOpenFolderButton, tip);
        AutomationProperties.SetHelpText(InspectorOpenFolderButton, tip);
    }

    private void LocalizeInspectorOpenFolder() =>
        CommandBindings.Apply(InspectorOpenFolderButton, "location.open-folder", () =>
        {
            string? directory = GetWorkspaceSelection() switch
            {
                ThreadRow thread => thread.DownloadDirectory,
                BoardRow board => board.DownloadDirectory,
                _ => null
            };
            return InspectorOpenFolderReason(InspectorOpenFolderButton.IsVisible, directory);
        });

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

    private static void LocalizeInlineInspectorAction(Button button, string id)
    {
        PresentInspectorAction(button, id, CommandCatalog.Label(id));
        ActionLabelRow.ForgetWidth(button);
    }

    // ReaderActions updates both surfaces while applying the current selection.
    private static void ApplyInspectorLocalActionTip(MenuItem item, string commandId, string? reason)
    {
        string tip = CommandBindings.Tooltip(commandId, reason);
        ToolTip.SetTip(item, tip);
        AutomationProperties.SetHelpText(item, tip);
    }

    private static void SetInspectorIcon(ContentControl control, string icon, string labelKey)
    {
        control.Content ??= CommandBindings.NamedIcon(icon);
        string label = Texts.T(labelKey);
        SetInspectorControlText(control, label, label);
    }

    private static void SetInspectorControlText(Control control, string label, string tip)
    {
        AutomationProperties.SetName(control, label);
        AutomationProperties.SetHelpText(control, tip);
        ToolTip.SetTip(control, tip);
    }

    private static void LocalizeInspectorCopyMenu(MenuItem menu, string key)
    {
        string label = Texts.T(key);
        menu.Header = label;
        AutomationProperties.SetName(menu, label);
        menu.Icon ??= CommandBindings.NamedIcon("copy");
    }

    private void OnInspectorSizeChanged(object? sender, SizeChangedEventArgs e) =>
        InspectorStatusChip.MaxWidth = Math.Max(80, e.NewSize.Width * .43);

    private void RefreshInspectorOptions(ThreadRow[] threads, int boardCount, bool retryShownInErrorSection)
    {
        WorkView view = ConfiguredWorkView;
        bool watchingThread = threads.Length == 1;
        bool canRead = watchingThread && !NothingCaptured(threads[0]);
        bool showRead = canRead && !retryShownInErrorSection && WorkViewGate.Visible(InspectorLocalActions, view);
        bool showRetry = watchingThread && !canRead && !retryShownInErrorSection && threads[0].CanRetryMedia;
        int count = threads.Length + boardCount;
        bool showCheck = count > 0 && !showRead && !showRetry && !retryShownInErrorSection && WorkViewGate.Visible(InspectorCheckButton, view);
        bool moveFocus = (!showRead && InspectorReadPosts.IsKeyboardFocusWithin)
            || (!showRetry && InspectorRetryAction.IsKeyboardFocusWithin)
            || (!showCheck && InspectorCheckButton.IsKeyboardFocusWithin);

        InspectorLocalActions.IsVisible = showRead;
        InspectorRetryAction.IsVisible = showRetry;
        InspectorCheckButton.IsVisible = showCheck;
        if (_inspectorMenuSelection is { } menu && !IsInspectorSelectionCurrent(menu))
        {
            _inspectorMenuSelection = null;
            InspectorMoreActions.Flyout?.Hide();
        }
        bool priority = threads.Length > 0 && UserPriorityAvailable();
        bool otherActions = SetInspectorOverflowVisibility(view, count, watchingThread, threads.Any(row => row.CanRetryMedia));
        InspectorMoreActions.IsVisible = priority || otherActions;
        if (InspectorMoreActions.IsVisible)
        {
            string name = Texts.T("detail.moreActions") + " · " + InspectorTitle.Text;
            SetInspectorControlText(InspectorMoreActions, name, name);
        }
        if (moveFocus && !InspectorMoreActions.Focus() && count > 0) DownloadList(boardCount > 0).Focus();

        RefreshInspectorRemoveLabel(count);
        RefreshInspectorMenuSeparators();
        RefreshMediaRetryControls();
    }

    private bool SetInspectorOverflowVisibility(WorkView view, int count, bool singleThread, bool canRetry)
    {
        bool single = count == 1;
        bool Allowed(Control control) => WorkViewPolicy.Resolve(WorkViewElement.GetId(control)!, view) != Presence.Hidden;
        InspectorReadMenu.IsVisible = singleThread && !InspectorLocalActions.IsVisible && Allowed(InspectorLocalActions);
        InspectorCheckMenu.IsVisible = count > 0 && !InspectorCheckButton.IsVisible && Allowed(InspectorCheckButton);
        InspectorRetryMenu.IsVisible = canRetry && !InspectorRetryAction.IsVisible && !InspectorMediaRetryButton.IsVisible
            && Allowed(InspectorMediaRetryButton);
        InspectorHtmlExport.IsVisible = singleThread;
        _inspectorGalleryOffered = singleThread;
        _inspectorFolderOffered = single && Allowed(InspectorOpenFolderButton);
        _inspectorBrowserOffered = single && Allowed(InspectorOpenBrowserButton);
        ActionLabelRow.SetOffered(InspectorGalleryInline, _inspectorGalleryOffered && InspectorGallery.IsEnabled);
        ActionLabelRow.SetOffered(InspectorFolderInline, _inspectorFolderOffered && InspectorOpenFolderButton.IsEnabled);
        ActionLabelRow.SetOffered(InspectorBrowserInline, _inspectorBrowserOffered && InspectorOpenBrowserButton.IsEnabled);
        InspectorSourceDetailsMenu.IsVisible = singleThread && WorkViewGate.Visible(InspectorSourceDetails, view);
        InspectorCopyUrlMenu.IsVisible = InspectorCopyDirectoryMenu.IsVisible = single && !InspectorSourceDetails.IsVisible;
        InspectorRemoveButton.IsVisible = count > 0 && Allowed(InspectorRemoveButton);
        RefreshInspectorActionProjection();
        return InspectorHasWorkActions || InspectorHasLocationActions || InspectorRemoveButton.IsVisible;
    }

    private void RefreshInspectorActionProjection()
    {
        Button? restore = null;
        NavigationMethod method = NavigationMethod.Unspecified;
        Project(InspectorGallery, InspectorGalleryInline, _inspectorGalleryOffered);
        Project(InspectorOpenFolderButton, InspectorFolderInline, _inspectorFolderOffered);
        Project(InspectorOpenBrowserButton, InspectorBrowserInline, _inspectorBrowserOffered);
        RefreshInspectorMenuSeparators();
        if (restore is not { } target) return;
        InspectorMoreActions.Flyout?.Hide();
        Dispatcher.UIThread.Post(() =>
        {
            object? focus = FocusManager?.GetFocusedElement();
            if (target.IsEffectivelyVisible && (focus == null || focus == this || focus == InspectorMoreActions)) target.Focus(method);
        }, DispatcherPriority.Loaded);

        void Project(MenuItem entry, Button inline, bool offered)
        {
            bool onRow = ActionLabelRow.OnRow(inline);
            if (offered && onRow && entry.IsKeyboardFocusWithin)
            {
                restore = inline;
                method = WorkspaceFocusInput.ForTransfer(entry);
            }
            entry.IsVisible = offered && !onRow;
        }
    }

    private bool InspectorHasWorkActions => InspectorReadMenu.IsVisible || InspectorCheckMenu.IsVisible
        || InspectorRetryMenu.IsVisible || InspectorGallery.IsVisible || InspectorHtmlExport.IsVisible;
    private bool InspectorHasLocationActions => InspectorOpenFolderButton.IsVisible || InspectorOpenBrowserButton.IsVisible
        || InspectorSourceDetailsMenu.IsVisible || InspectorCopyUrlMenu.IsVisible || InspectorCopyDirectoryMenu.IsVisible;

    private void RefreshInspectorMenuSeparators()
    {
        InspectorLocationSeparator.IsVisible = InspectorHasWorkActions && InspectorHasLocationActions;
        InspectorWatchSeparator.IsVisible = (InspectorHasWorkActions || InspectorHasLocationActions)
            && (InspectorRemoveButton.IsVisible || InspectorPriorityMenu.IsVisible || _inspectorPriorityAction?.IsVisible == true);
    }

    private bool IsInspectorSelectionCurrent(InspectorMenuSelection menu)
    {
        DownloadMenuTarget target = menu.Target;
        if (_isClosing || _selectedPage != WorkspacePage.Downloads || _largeReaderOpen || _galleryCoversWorkspace
            || IsDownloadsWatcherTab || target.Boards != (DownloadsTabs.SelectedIndex == 1) || _sessionRowsApplying
            || !InspectorActionRow.IsEffectivelyVisible || menu.View != ConfiguredWorkView) return false;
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
        bool boards = DownloadsTabs.SelectedIndex == 1;
        DownloadMenuTarget? target = CaptureDownloadMenu(boards);
        ThreadRow[] threads = boards ? [] : SelectedThreads();
        WorkView view = ConfiguredWorkView;
        _inspectorMenuSelection = target is null ? null : new(target,
            new HashSet<object>(boards ? SelectedBoards() : threads, ReferenceEqualityComparer.Instance), view);
        SetInspectorOverflowVisibility(view, target?.WatchIds.Length ?? 0, threads.Length == 1,
            target?.Retriable.Length > 0);
        InspectorReadMenu.IsEnabled = InspectorReadPosts.IsEnabled;
        InspectorCheckMenu.IsEnabled = target?.Checkable.Length > 0 && InspectorCheckButton.IsEnabled;
        SetInspectorSourceDetailsMenuText();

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
        CommandBindings.Refresh(InspectorOpenFolderButton);
        CommandBindings.Refresh(InspectorOpenBrowserButton);
        CommandBindings.Refresh(InspectorRemoveButton);
    }

    private void OnInspectorMoreActionsClosed(object? sender, EventArgs e)
    {
        InspectorMenuSelection? closed = _inspectorMenuSelection;
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(closed, _inspectorMenuSelection) && InspectorMoreActions.Flyout?.IsOpen != true)
                _inspectorMenuSelection = null;
        });
    }

    private bool CanUseInspectorMenu(InspectorMenuSelection menu) =>
        _restoreCompleted && !RowCommandBusy && !_selectionCommandRunning && IsInspectorSelectionCurrent(menu);

    private void OnInspectorMoreItemClick(object? sender, RoutedEventArgs e)
    {
        if (_inspectorMenuSelection is not { } menu || !CanUseInspectorMenu(menu)
            || sender is not MenuItem { IsEnabled: true, IsVisible: true } action) return;
        RunInspectorAction(menu, action, InspectorMoreActions);
    }

    private void RunInlineInspectorAction(MenuItem action, Button origin)
    {
        bool boards = DownloadsTabs.SelectedIndex == 1;
        if (!origin.IsEffectivelyVisible || !action.IsEnabled || CaptureDownloadMenu(boards) is not { } target) return;
        var menu = new InspectorMenuSelection(target,
            new HashSet<object>(boards ? SelectedBoards() : SelectedThreads(), ReferenceEqualityComparer.Instance), ConfiguredWorkView);
        if (CanUseInspectorMenu(menu)) RunInspectorAction(menu, action, origin);
    }

    private void RunInspectorAction(InspectorMenuSelection menu, MenuItem sender, Control origin)
    {
        DownloadMenuTarget target = menu.Target;
        if (ReferenceEquals(sender, InspectorReadMenu) && InspectorReadPosts.IsEnabled)
            OpenActions.Start(() => OpenFrozenReaderAsync(target, origin), "inspector.read");
        else if (ReferenceEquals(sender, InspectorCheckMenu) && InspectorCheckButton.IsEnabled)
            OpenActions.Start(() => RunCheckTargetsAsync(target.Checkable, retry: false, item =>
                IsCurrentInspectorRow(menu, item.WatchId) && IsCurrentDownloadTarget(item) && _session.CanRequestCheck(item)), "watch.check");
        else if (ReferenceEquals(sender, InspectorRetryMenu))
            OpenActions.Start(() => RunCheckTargetsAsync(target.Retriable, retry: true, item =>
                IsCurrentInspectorRow(menu, item.WatchId) && IsCurrentDownloadTarget(item) && !_mediaRetryCommands.Contains(item.WatchId)
                && _session.CanRetryMissingMedia(item.WatchId)), "watch.retry-media");
        else if (ReferenceEquals(sender, InspectorGallery) && !NothingCaptured(LeadRowOf(target)))
            OpenActions.Start(() => OpenGalleryAsync(target.Lead, origin: origin), "inspector.gallery");
        else if (ReferenceEquals(sender, InspectorHtmlExport))
            OpenActions.Start(() => ExportFrozenThreadsAsync(target.Threads, origin), "inspector.export");
        else if (ReferenceEquals(sender, InspectorOpenFolderButton)) OpenWatchFolders(target.Lead, target.Folder);
        else if (ReferenceEquals(sender, InspectorOpenBrowserButton)) OpenTarget(target.Url);
        else if (ReferenceEquals(sender, InspectorSourceDetailsMenu)) SetInspectorSourceDetailsOpen(!_inspectorSourceDetailsOpen);
        else if (ReferenceEquals(sender, InspectorCopyUrlMenu)) CopyInspectorValue(target.Url, InspectorCopyUrlStatus, "detail.urlCopied");
        else if (ReferenceEquals(sender, InspectorCopyDirectoryMenu)) CopyInspectorValue(target.Folder, InspectorCopyDirectoryStatus, "media.copyPath.done");
        else if (ReferenceEquals(sender, InspectorRemoveButton) && CanRemoveFromInspector)
            OpenActions.Start(() => StopWatchingFromInspectorAsync(menu), "watch.remove");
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
