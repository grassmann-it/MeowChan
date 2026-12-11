using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;

namespace MeowChan;

public partial class MainWindow
{
    private readonly record struct PaneFocus(Control? Target, Control? Scope = null,
        Func<NavigationMethod, bool>? Focus = null, Control? OrderAnchor = null);

    private Control DownloadsPaneTarget => IsDownloadsWatcherTab ? DownloadsWatcherList : DownloadList(BoardsTab.IsSelected);

    // Targets are resolved against the current page and dock without opening or selecting anything.
    private PaneFocus[] WorkspaceFocusPanes() => (_selectedPage, _largeReaderOpen) switch
    {
        (_, true) when _archivePage is { } reader =>
        [
            new(reader.ThreadListFocusTarget, reader.ThreadListFocusScope),
            new(reader.ReaderTabFocusTarget, reader.ReaderPane, OrderAnchor: reader.ReaderPaneOrderAnchor),
            new(reader.MediaSidebar)
        ],
        (WorkspacePage.Downloads, false) =>
        [
            new(DownloadsPaneTarget, DownloadsListColumn, OrderAnchor: DownloadsListColumn),
            new(InspectorPreviewTabs.SelectedItem as TabItem, InspectorLayout, OrderAnchor: WorkspaceInspector),
            InspectorMediaStageHost.IsEffectivelyVisible
                ? new(InspectorMediaStage, InspectorMediaStageHost, OrderAnchor: WorkspaceInspector)
                : new(InspectorSplitMedia, OrderAnchor: WorkspaceInspector)
        ],
        (WorkspacePage.Media, false) when _mediaPage is { } media =>
        [
            new(media.Grid, Focus: media.FocusGridNow),
            new(media.Panel)
        ],
        (WorkspacePage.Archive, false) when _archivePage is { } archive =>
        [
            new(archive.ThreadListFocusTarget, archive.ThreadListFocusScope),
            new(archive.ReaderTabFocusTarget, archive.ReaderPane, OrderAnchor: archive.ReaderPaneOrderAnchor),
            new(archive.MediaSidebar)
        ],
        (WorkspacePage.Booru, false) when _booruPage?.View is { } booru =>
        [
            new(booru.ResultsPaneFocusTarget, booru.ResultsPaneFocusScope),
            new(booru.DetailsPaneFocusTarget, booru.DetailsPaneFocusScope)
        ],
        (WorkspacePage.Tagging, false) when _taggingPage is { } tagging =>
        [
            new(tagging.ListPaneFocusTarget),
            new(tagging.DetailsPaneFocusTarget)
        ],
        _ => []
    };

    private int[] VisualPaneOrder(PaneFocus[] panes)
    {
        var visible = panes.Select((pane, index) =>
        {
            Control? anchor = pane.OrderAnchor ?? pane.Scope ?? pane.Target;
            Rect? bounds = pane.Target is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } target
                && TopLevel.GetTopLevel(target) == this && anchor is { Bounds.Height: > 0 }
                && anchor.TranslatePoint(default, this) is { } origin
                ? new Rect(origin, anchor.Bounds.Size) : null;
            return (Index: index, Bounds: bounds);
        }).Where(pane => pane.Bounds.HasValue).Select(pane => (pane.Index, Bounds: pane.Bounds.GetValueOrDefault())).ToArray();

        return visible.OrderBy(pane => visible.Count(other => other.Bounds.Height > 0
                && other.Bounds.Bottom <= pane.Bounds.Top
                && other.Bounds.Left < pane.Bounds.Right && other.Bounds.Right > pane.Bounds.Left))
            .ThenBy(pane => pane.Bounds.Left)
            .Select(pane => pane.Index).ToArray();
    }

    private void RoutePaneCycle(KeyEventArgs e)
    {
        // The tunnel and the focused controls have already handled their own F6 gestures.
        if (e.Key != Key.F6 || e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift)
            || ShortcutService.IsCapturing || _isClosing || HasVisibleShellDialog() || ShellHelpOverlay.IsVisible
            || _archivePage?.IsReaderDialogOpen == true || _admissionFlyout.IsOpen
            || QuickTagPopover.Current is { } popover && (popover.HasKeyScope(this) || popover.OwnsKeySource(e.Source))
            || !CommandRouter.IsRoutingContextActive(this, e.Source)) return;

        PaneFocus[] panes = WorkspaceFocusPanes();
        // The stage can sit inside the dock. Its scope takes precedence over the dock's broader one.
        int focusedPane = Array.FindLastIndex(panes, pane => (pane.Scope ?? pane.Target)?.IsKeyboardFocusWithin == true);
        int[] order = VisualPaneOrder(panes);
        int current = Array.IndexOf(order, focusedPane);
        int direction = e.KeyModifiers == KeyModifiers.Shift ? -1 : 1;
        int index = current >= 0 ? current : direction > 0 ? order.Length - 1 : 0;
        for (int visited = 0; visited < order.Length; visited++)
        {
            index = (index + direction + order.Length) % order.Length;
            if (index == current) return;
            PaneFocus pane = panes[order[index]];
            if (pane.Target is { } target
                && (pane.Focus?.Invoke(NavigationMethod.Tab) ?? (target.Focusable && target.Focus(NavigationMethod.Tab))))
            {
                e.Handled = true;
                return;
            }
        }
    }
}
