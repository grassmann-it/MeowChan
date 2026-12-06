using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    private bool _inspectorCheckIsThread = true;
    private DownloadMenuTarget? _inspectorMenuTarget;

    // The local-action refresh also supplies the availability of the inspector's export entry.
    private MenuItem InspectorExportAction => InspectorHtmlExport;

    private void LocalizeInspectorActions()
    {
        ApplyInspectorReadAndGallery();
        RefreshInspectorRemoveLabel();
        LocalizeInspectorCheck();
        LocalizeInspectorOpenFolder();
        CommandBindings.Apply(InspectorOpenBrowserButton, "location.open-source",
            () => WorkspaceCommandBusy ? Texts.T("menu.unavailable.busy") : null);
        PresentInspectorAction(InspectorRetryAction, "watch.retry-media", CommandCatalog.Label("watch.retry-media"));
        CommandBindings.Apply(InspectorHtmlExport, "export.open-html-dialog", () => InspectorLocalActionReason(SingleSelectedThread()));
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

    private string InspectorRemoveLabel()
    {
        int count = DownloadList(DownloadsTabs.SelectedIndex == 1).SelectedItems.Count;
        string label = CommandCatalog.Label("watch.remove");
        return count > 1 ? label + $" ({count})" : label;
    }

    private void RefreshInspectorRemoveLabel()
    {
        if (AutomationProperties.GetName(InspectorRemoveButton) != InspectorRemoveLabel())
            CommandBindings.Apply(InspectorRemoveButton, "watch.remove", InspectorRemoveHelp,
                InspectorRemoveLabel);
    }

    private string InspectorRemoveHelp()
    {
        string hint = Texts.T(DownloadsTabs.SelectedIndex == 1 ? "detail.boardRemoveHint" : "detail.removeHint");
        if (!_restoreCompleted) return Texts.T("menu.unavailable.restoring") + " · " + hint;
        return CanRemoveFromInspector ? hint : Texts.T("menu.unavailable.busy") + " · " + hint;
    }

    private bool CanRemoveFromInspector => _restoreCompleted && !RowCommandBusy && !_selectionCommandRunning;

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
        if (!InspectorMenuStillApplies() || InspectorCheckMenu.IsEnabled != InspectorCheckButton.IsEnabled)
            InspectorMoreActions.Flyout.Hide();
    }

    private string InspectorCheckLabel()
    {
        string label = Texts.T(_inspectorCheckIsThread ? "check.action" : "check.boardAction");
        if (_inspectorMenuTarget is not { WatchIds.Length: > 1 } target) return label;
        return Texts.T("selection.actionSubset", label, target.Checkable.Length, target.WatchIds.Length);
    }

    private string InspectorRetryLabel()
    {
        string label = CommandCatalog.Label("watch.retry-media");
        if (_inspectorMenuTarget is not { WatchIds.Length: > 1 } target) return label;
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

    private void RefreshInspectorOptions(ThreadRow[] threads, bool retryShownInErrorSection)
    {
        bool watchingThread = DownloadsTabs.SelectedIndex == 0 && threads.Length == 1;
        bool canRead = watchingThread && !NothingCaptured(threads[0]);
        bool showRead = canRead && !retryShownInErrorSection;
        bool showRetry = watchingThread && !canRead && !retryShownInErrorSection && threads[0].CanRetryMedia;
        bool showCheck = GetWorkspaceSelection() != null && !showRead && !showRetry && !retryShownInErrorSection;
        bool moveFocus = (!showRead && InspectorReadPosts.IsKeyboardFocusWithin)
            || (!showRetry && InspectorRetryAction.IsKeyboardFocusWithin)
            || (!showCheck && InspectorCheckButton.IsKeyboardFocusWithin);

        InspectorLocalActions.IsVisible = showRead;
        InspectorRetryAction.IsVisible = showRetry;
        InspectorCheckButton.IsVisible = showCheck;
        InspectorMoreActions.IsVisible = GetWorkspaceSelection() != null;
        if (InspectorMoreActions.IsVisible)
        {
            string name = Texts.T("detail.moreActions") + " · " + InspectorTitle.Text;
            SetInspectorControlText(InspectorMoreActions, name, name);
        }
        if (moveFocus) InspectorMoreActions.Focus();

        if (InspectorMoreActions.Flyout?.IsOpen == true && !InspectorMenuStillApplies()) InspectorMoreActions.Flyout.Hide();
        RefreshMediaRetryControls();
    }

    private bool InspectorMenuStillApplies()
    {
        if (_inspectorMenuTarget is not { } target || _isClosing || _selectedPage != WorkspacePage.Downloads || _largeReaderOpen
            || IsDownloadsWatcherTab || target.Boards != (DownloadsTabs.SelectedIndex == 1) || _sessionRowsApplying)
            return false;
        if (target.Boards)
            return LeadBoard is { } board && board.WatchId == target.LeadWatch
                && board.Url == target.Url && board.DownloadDirectory == target.Folder
                && target.WatchIds.SequenceEqual(SelectedBoards().Select(row => row.WatchId));
        return LeadThread is { } thread && thread.WatchId == target.LeadWatch
            && thread.Url == target.Url && thread.DownloadDirectory == target.Folder
            && target.WatchIds.SequenceEqual(SelectedThreads().Select(row => row.WatchId));
    }

    // The same handlers serve the repair action, the error section and the overflow.
    private void OnInspectorRetryActionClick(object? sender, RoutedEventArgs e) => OnRetryMissingMediaClick(InspectorRetryMenu, e);

    private void OnInspectorMoreActionsOpening(object? sender, EventArgs e)
    {
        _inspectorMenuTarget = CaptureDownloadMenu(DownloadsTabs.SelectedIndex == 1);
        bool hasThreads = _inspectorMenuTarget is { Boards: false };
        bool singleThread = hasThreads && _inspectorMenuTarget!.WatchIds.Length == 1;
        bool single = _inspectorMenuTarget?.WatchIds.Length == 1;

        InspectorReadMenu.IsVisible = singleThread && !InspectorLocalActions.IsVisible;
        InspectorReadMenu.IsEnabled = InspectorReadPosts.IsEnabled;
        InspectorCheckMenu.IsVisible = !InspectorCheckButton.IsVisible;
        InspectorCheckMenu.IsEnabled = InspectorCheckButton.IsEnabled;
        InspectorRetryMenu.IsVisible = hasThreads && !InspectorRetryAction.IsVisible && !InspectorMediaRetryButton.IsEffectivelyVisible;
        InspectorGallery.IsVisible = singleThread;
        InspectorHtmlExport.IsVisible = singleThread;
        InspectorSourceDetailsMenu.IsVisible = singleThread;
        InspectorCopyUrlMenu.IsVisible = InspectorCopyDirectoryMenu.IsVisible = single && !InspectorSourceDetails.IsVisible;
        SetInspectorSourceDetailsMenuText();

        ThreadRow[] rows = hasThreads ? SelectedThreads() : [];
        bool CanPrioritize() => InspectorMenuStillApplies() && _restoreCompleted && !RowCommandBusy
            && !_selectionCommandRunning && UserPriorityAvailable();
        InspectorPriorityMenu.IsVisible = hasThreads && UserPriorityAvailable();
        InspectorPriorityMenu.Header = Texts.T("detail.priority");
        InspectorPriorityMenu.Icon ??= CommandBindings.NamedIcon("arrow-up");
        InspectorPriorityMenu.ItemsSource = hasThreads
            ? CreateUserPriorityMenuItems(rows, CanPrioritize(), CanPrioritize, IsCurrentUserPriorityRow,
                (targets, high) => ApplyFrozenUserPriority(targets, high))
            : null;
        RefreshMediaRetryControls();
        CommandBindings.Refresh(InspectorReadMenu);
        CommandBindings.Refresh(InspectorCheckMenu);
        CommandBindings.Refresh(InspectorRetryMenu);
        CommandBindings.Refresh(InspectorOpenFolderButton);
        CommandBindings.Refresh(InspectorOpenBrowserButton);
        CommandBindings.Refresh(InspectorRemoveButton);
    }

    private void OnInspectorMoreItemClick(object? sender, RoutedEventArgs e)
    {
        if (!InspectorMenuStillApplies() || !_restoreCompleted || RowCommandBusy || _selectionCommandRunning
            || sender is not MenuItem { IsEnabled: true, IsVisible: true }) return;

        DownloadMenuTarget target = _inspectorMenuTarget!;
        if (ReferenceEquals(sender, InspectorReadMenu) && InspectorReadPosts.IsEnabled) OnInspectorReadPosts(InspectorMoreActions, e);
        else if (ReferenceEquals(sender, InspectorCheckMenu) && InspectorCheckButton.IsEnabled)
            OpenActions.Start(() => RunCheckTargetsAsync(target.Checkable, retry: false, IsCurrentDownloadTarget), "watch.check");
        else if (ReferenceEquals(sender, InspectorRetryMenu)) OnRetryMissingMediaClick(sender, e);
        else if (ReferenceEquals(sender, InspectorGallery)) OnInspectorGallery(InspectorMoreActions, e);
        else if (ReferenceEquals(sender, InspectorHtmlExport)) OnInspectorHtmlExport(InspectorMoreActions, e);
        else if (ReferenceEquals(sender, InspectorOpenFolderButton)) OnInspectorOpenFolderClick(sender, e);
        else if (ReferenceEquals(sender, InspectorOpenBrowserButton)) OnInspectorOpenBrowserClick(sender, e);
        else if (ReferenceEquals(sender, InspectorSourceDetailsMenu)) OnInspectorSourceDetailsMenuClick(sender, e);
        else if (ReferenceEquals(sender, InspectorCopyUrlMenu)) OnInspectorCopyUrlClick(sender, e);
        else if (ReferenceEquals(sender, InspectorCopyDirectoryMenu)) OnInspectorCopyDirectoryClick(sender, e);
        else if (ReferenceEquals(sender, InspectorRemoveButton))
            OpenActions.Start(() => StopWatchingFromInspectorAsync(target.Boards), "watch.remove");
    }

    private async Task StopWatchingFromInspectorAsync(bool boards)
    {
        await RemoveDownloadSelectionAsync(boards);
        if (_isClosing || _selectedPage != WorkspacePage.Downloads || IsDownloadsWatcherTab
            || boards != (DownloadsTabs.SelectedIndex == 1) || InspectorMoreActions.IsEffectivelyVisible) return;
        if (FocusManager?.GetFocusedElement() is null || InspectorMoreActions.IsKeyboardFocusWithin)
            DownloadList(boards).Focus();
    }
}
