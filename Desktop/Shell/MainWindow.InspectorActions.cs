using System;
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
    private bool _inspectorCompactActions;

    private void LocalizeInspectorActions()
    {
        ApplyInspectorReadAndGallery();
        RefreshInspectorRemoveLabel();
        LocalizeInspectorCheck();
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
        if (_inspectorCompactActions)
            CommandBindings.Apply(InspectorReadPosts, "thread.read", InspectorReadReason, iconOnly: true);
        else
            CommandBindings.ApplyLabeled(InspectorReadPosts, "thread.read", Texts.T("detail.read"));
        InspectorReadPosts.Classes.Set("icon-square", _inspectorCompactActions);
        InspectorGallery.Classes.Set("icon-square", _inspectorCompactActions);
        CommandBindings.Apply(InspectorGallery, "gallery.open",
            iconOnly: _inspectorCompactActions, iconWithLabel: !_inspectorCompactActions);
    }

    private void LocalizeInspectorCheck()
    {
        string label = Texts.T(_inspectorCheckIsThread ? "check.action" : "check.boardAction");
        CommandBindings.Apply(InspectorCheckButton, "watch.check", iconOnly: true);
        string tip = CommandBindings.Tooltip("watch.check", visibleLabel: label);
        SetInspectorControlText(InspectorCheckButton, label, tip);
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
        bool compact = e.NewSize.Width < 320;
        if (_inspectorCompactActions != compact)
        {
            _inspectorCompactActions = compact;
            ApplyInspectorReadAndGallery();
        }
        InspectorStatusChip.MaxWidth = Math.Max(80, e.NewSize.Width * .43);
        ApplyInspectorHeight(Bounds.Height is > 0 and < 760);
    }

    private void OnInspectorMoreActionsOpening(object? sender, EventArgs e)
    {
        ThreadRow[] rows = SelectedThreads();
        bool hasThreads = DownloadsTabs.SelectedIndex != 1 && rows.Length > 0;
        bool single = hasThreads && rows.Length == 1;
        bool CanPrioritize() => _restoreCompleted && !RowCommandBusy && !_selectionCommandRunning && UserPriorityAvailable();
        InspectorPriorityMenu.IsVisible = hasThreads && UserPriorityAvailable();
        InspectorPriorityMenu.Header = Texts.T("detail.priority");
        InspectorPriorityMenu.Icon ??= CommandBindings.NamedIcon("arrow-up");
        InspectorPriorityMenu.ItemsSource = hasThreads
            ? CreateUserPriorityMenuItems(rows, CanPrioritize(), CanPrioritize, IsCurrentUserPriorityRow,
                (targets, high) => ApplyFrozenUserPriority(targets, high))
            : null;
        InspectorHtmlExport.IsVisible = single;
        InspectorCopyUrlMenu.IsVisible = InspectorCopyDirectoryMenu.IsVisible = InspectorSourceDetails.IsVisible;
        InspectorRetryMenu.IsVisible = hasThreads && (!single || !InspectorMediaRetryButton.IsEffectivelyVisible);
        RefreshMediaRetryControls();
    }
}
