using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    private bool _inspectorCheckIsThread = true;

    private void LocalizeInspectorActions()
    {
        ApplyInspectorReadAndGallery();
        RefreshInspectorRemoveLabel();
        LocalizeInspectorCheck();
        LocalizeInspectorOpenFolder();
        PresentInspectorAction(InspectorOpenBrowserButton, "location.open-source", Texts.T("detail.browser"));
        PresentInspectorOption(InspectorRetryAction, "watch.retry-media");
        PresentInspectorOption(InspectorExportAction, "export.open-html-dialog");
        InspectorActionRow.ForgetOptionalWidths();
        CommandBindings.Apply(InspectorHtmlExport, "export.open-html-dialog");
        CommandBindings.Apply(InspectorRetryMenu, "watch.retry-media");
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
    }

    private void RefreshInspectorRemoveLabel()
    {
        int count = DownloadList(DownloadsTabs.SelectedIndex == 1).SelectedItems.Count;
        string label = CommandCatalog.Label("watch.remove");
        if (count > 1) label += $" ({count})";
        if (AutomationProperties.GetName(InspectorRemoveButton) != label)
            CommandBindings.ApplyLabeled(InspectorRemoveButton, "watch.remove", label);
    }

    private void ApplyInspectorReadAndGallery()
    {
        LocalizeInspectorRead();
        LocalizeInspectorGallery();
    }

    private string? InspectorLocalActionReason(bool thread, bool single)
    {
        if (!thread || !single) return null;
        if (!_restoreCompleted) return Texts.T("menu.unavailable.restoring");
        if (WorkspaceCommandBusy || _selectionCommandRunning) return Texts.T("menu.unavailable.busy");
        return InspectorReadReason();
    }

    private void RefreshInspectorGalleryAction(bool thread, bool single)
    {
        string? reason = InspectorLocalActionReason(thread, single);
        bool ready = thread && single && _restoreCompleted && !WorkspaceCommandBusy && !_selectionCommandRunning;
        InspectorGallery.IsEnabled = ready && reason == null;
        string readTip = CommandBindings.Tooltip("thread.read", reason);
        ToolTip.SetTip(InspectorReadPosts, readTip);
        ToolTip.SetShowOnDisabled(InspectorReadPosts, true);
        AutomationProperties.SetHelpText(InspectorReadPosts, readTip);
        string galleryTip = CommandBindings.Tooltip("gallery.open", reason);
        ToolTip.SetTip(InspectorGallery, galleryTip);
        ToolTip.SetShowOnDisabled(InspectorGallery, true);
        AutomationProperties.SetHelpText(InspectorGallery, galleryTip);
    }

    private void LocalizeInspectorRead()
    {
        if (_isClosing) return;
        // Keep any disabled-reason tooltip ("Nothing captured yet" / busy / restoring) when localization runs independently of RefreshWorkspaceInspector.
        bool isSingleThread = GetWorkspaceSelection() is ThreadRow && SelectedThreads().Length == 1;
        string? reason = InspectorLocalActionReason(isSingleThread, isSingleThread);
        PresentInspectorAction(InspectorReadPosts, "thread.read", Texts.T("detail.read"),
            tip: CommandBindings.Tooltip("thread.read", reason));
        ToolTip.SetShowOnDisabled(InspectorReadPosts, true);
        CommandBindings.ObservePresentation(InspectorReadPosts, LocalizeInspectorRead);
    }

    private void LocalizeInspectorGallery()
    {
        if (_isClosing) return;
        bool isSingleThread = GetWorkspaceSelection() is ThreadRow && SelectedThreads().Length == 1;
        string? reason = InspectorLocalActionReason(isSingleThread, isSingleThread);
        PresentInspectorAction(InspectorGallery, "gallery.open", Texts.T("command.gallery.open.compact"),
            tip: CommandBindings.Tooltip("gallery.open", reason));
        ToolTip.SetShowOnDisabled(InspectorGallery, true);
        CommandBindings.ObservePresentation(InspectorGallery, LocalizeInspectorGallery);
    }

    private string? InspectorCheckReason(bool? canCheckOverride = null)
    {
        object? selected = GetWorkspaceSelection();
        if (selected == null) return null;
        if (!_restoreCompleted) return Texts.T("menu.unavailable.restoring");
        if (WorkspaceCommandBusy) return Texts.T("menu.unavailable.busy");
        bool canCheck = canCheckOverride ?? (selected is ThreadRow
            ? SelectedThreads().Any(row => _session.CanRequestCheck(new(DiagnosticTargetKind.Thread, row.WatchId)))
            : SelectedBoards().Any(row => _session.CanRequestCheck(new(DiagnosticTargetKind.Board, row.WatchId))));
        if (canCheck) return null;
        return Texts.T(_session.Projection.IsPaused ? "check.paused" : "menu.unavailable.nothingToCheck");
    }

    private void LocalizeInspectorCheck() => ApplyInspectorCheck(canCheck: null);

    private void ApplyInspectorCheck(bool? canCheck)
    {
        if (_isClosing) return;
        // The full label names the action in the accessible name and the tooltip (it also says why a board checks differently);
        // the row itself shows the short form, which buys a label in the languages whose full label does not fit.
        string label = Texts.T(_inspectorCheckIsThread ? "check.action" : "check.boardAction");
        PresentInspectorAction(InspectorCheckButton, "watch.check", Texts.T("detail.check"), name: label,
            tip: CommandBindings.Tooltip("watch.check", InspectorCheckReason(canCheck), visibleLabel: label));
        ToolTip.SetShowOnDisabled(InspectorCheckButton, true);
        CommandBindings.ObservePresentation(InspectorCheckButton, LocalizeInspectorCheck);
    }

    private string? InspectorOpenFolderReason(bool single, string? directory) =>
        !single ? null
        : string.IsNullOrWhiteSpace(directory) ? Texts.T("detail.noDirectory")
        : WorkspaceCommandBusy ? Texts.T("menu.unavailable.busy") : null;

    private string? InspectorOpenFolderReason()
    {
        object? selected = GetWorkspaceSelection();
        if (selected == null) return null;
        bool single = selected is ThreadRow ? SelectedThreads().Length == 1 : SelectedBoards().Length == 1;
        string? directory = selected switch
        {
            ThreadRow thread => thread.DownloadDirectory,
            BoardRow board => board.DownloadDirectory,
            _ => null
        };
        return InspectorOpenFolderReason(single, directory);
    }

    private void LocalizeInspectorOpenFolder() => PresentInspectorOpenFolder(InspectorOpenFolderReason());

    private void ApplyInspectorOpenFolder(bool single, string? directory) =>
        PresentInspectorOpenFolder(InspectorOpenFolderReason(single, directory));

    private void PresentInspectorOpenFolder(string? reason)
    {
        if (_isClosing) return;
        PresentInspectorAction(InspectorOpenFolderButton, "location.open-folder", Texts.T("detail.folder"),
            tip: CommandBindings.Tooltip("location.open-folder", reason));
        ToolTip.SetShowOnDisabled(InspectorOpenFolderButton, true);
        CommandBindings.ObservePresentation(InspectorOpenFolderButton, LocalizeInspectorOpenFolder);
    }

    /// <summary>
    /// An action of the details row (ActionLabelRow): the command's catalog icon and a short label the row shows while it has room.
    /// The accessible name is the command's full label (it contains the short one) and the tooltip names label and shortcut, so the
    /// action is named also while only its icon shows.
    /// </summary>
    private static void PresentInspectorAction(Button button, string id, string label, string? name = null, string? tip = null)
    {
        SetInspectorActionContent(button, id, label);
        CommandBindings.BindExisting(button, id);
        SetInspectorControlText(button, name ?? CommandCatalog.Label(id), tip ?? CommandBindings.Tooltip(id));
    }

    /// <summary>
    /// An optional action of the details row: the button of a command the row's "More" menu also carries. The Downloads page routes the
    /// command's shortcut to the selection itself, so the button is not registered as a shortcut target.
    /// </summary>
    private static void PresentInspectorOption(Button button, string id)
    {
        string label = CommandCatalog.Label(id);
        // A parked button is counted with the width it last had on the row; another label (language change) is another width.
        bool relabelled = button.Content is not MeowChan.Desktop.Controls.GalleryToolbarActionContent current || current.Text != label;
        SetInspectorActionContent(button, id, label);
        SetInspectorControlText(button, label, CommandBindings.Tooltip(id));
        if (relabelled) MeowChan.Desktop.Controls.ActionLabelRow.ForgetWidth(button);
    }

    private static void SetInspectorActionContent(Button button, string id, string label)
    {
        if (button.Content is MeowChan.Desktop.Controls.GalleryToolbarActionContent content) content.Text = label;
        else button.Content = new MeowChan.Desktop.Controls.GalleryToolbarActionContent(CommandBindings.Icon(id, 16), label);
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
        menu.Header = Texts.T(key);
        menu.Icon ??= CommandBindings.NamedIcon("copy");
    }

    private void OnInspectorSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        // The action row fits its labels to its own width (ActionLabelRow); nothing here switches them at a fixed panel width.
        InspectorStatusChip.MaxWidth = Math.Max(80, e.NewSize.Width * .43);
        ApplyInspectorHeight(Bounds.Height is > 0 and < 760);
    }

    /// <summary>
    /// Which optional actions the selection offers to the details row. Export: one thread. Retry: threads of which one can retry, unless the
    /// error section already shows its own retry button for the single thread. The row shows them only while it has room; the "More"
    /// menu carries each one exactly while the row does not (<see cref="OnInspectorMoreActionsOpening"/>).
    /// </summary>
    private void RefreshInspectorOptions(ThreadRow[] threads, bool retryShownInErrorSection)
    {
        bool hasThreads = DownloadsTabs.SelectedIndex == 0 && threads.Length > 0;
        bool single = hasThreads && threads.Length == 1;
        MeowChan.Desktop.Controls.ActionLabelRow.SetOffered(InspectorExportAction, single);
        MeowChan.Desktop.Controls.ActionLabelRow.SetOffered(InspectorRetryAction,
            hasThreads && !(single && retryShownInErrorSection) && Array.Exists(threads, thread => thread.CanRetryMedia));
        // The retry button mirrors the menu entry's enabled state, which the menu refreshed only when it opened.
        RefreshMediaRetryControls();
    }

    // The button stands for the menu entry of the same name: one thread retries that thread, several retry the selection.
    private void OnInspectorRetryActionClick(object? sender, RoutedEventArgs e) => OnRetryMissingMediaClick(InspectorRetryMenu, e);

    private void OnInspectorMoreActionsOpening(object? sender, EventArgs e)
    {
        ThreadRow[] rows = SelectedThreads();
        bool hasThreads = DownloadsTabs.SelectedIndex == 0 && rows.Length > 0;
        bool single = hasThreads && rows.Length == 1;
        bool CanPrioritize() => _restoreCompleted && !RowCommandBusy && !_selectionCommandRunning && UserPriorityAvailable();
        InspectorPriorityMenu.IsVisible = hasThreads && UserPriorityAvailable();
        InspectorPriorityMenu.Header = Texts.T("detail.priority");
        InspectorPriorityMenu.Icon ??= CommandBindings.NamedIcon("arrow-up");
        InspectorPriorityMenu.ItemsSource = hasThreads
            ? CreateUserPriorityMenuItems(rows, CanPrioritize(), CanPrioritize, IsCurrentUserPriorityRow,
                (targets, high) => ApplyFrozenUserPriority(targets, high))
            : null;
        // An action that stands on the row has no second entry here (one place per action at a time).
        bool exportEntry = single;
        bool retryEntry = hasThreads && (!single || !InspectorMediaRetryButton.IsEffectivelyVisible);
        InspectorHtmlExport.IsVisible = exportEntry && !MeowChan.Desktop.Controls.ActionLabelRow.OnRow(InspectorExportAction);
        InspectorCopyUrlMenu.IsVisible = InspectorCopyDirectoryMenu.IsVisible = InspectorSourceDetails.IsVisible;
        InspectorRetryMenu.IsVisible = retryEntry && !MeowChan.Desktop.Controls.ActionLabelRow.OnRow(InspectorRetryAction);
        // "More" never opens empty: when the row carries everything the menu would hold, the menu repeats those actions.
        if (!InspectorHtmlExport.IsVisible && !InspectorCopyUrlMenu.IsVisible && !InspectorPriorityMenu.IsVisible && !InspectorRetryMenu.IsVisible)
        {
            InspectorHtmlExport.IsVisible = exportEntry;
            InspectorRetryMenu.IsVisible = retryEntry;
        }
        RefreshMediaRetryControls();
    }
}
