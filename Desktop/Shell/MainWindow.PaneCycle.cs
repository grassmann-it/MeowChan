using System;
using Avalonia.Controls;
using Avalonia.Input;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;

namespace MeowChan;

public partial class MainWindow
{
    private readonly record struct PaneFocus(Control? Target, Control? Scope = null, Func<NavigationMethod, bool>? Focus = null);

    // Targets are resolved against the current page and dock without opening or selecting anything.
    private PaneFocus[] WorkspaceFocusPanes() => _selectedPage switch
    {
        WorkspacePage.Downloads =>
        [
            new(IsDownloadsWatcherTab ? (Control)DownloadsWatcherList : DownloadList(BoardsTab.IsSelected)),
            new(InspectorPreviewTabs.SelectedItem as TabItem, InspectorLayout),
            InspectorMediaStageHost.IsEffectivelyVisible
                ? new(InspectorMediaStage, InspectorMediaStageHost)
                : new(InspectorSplitMedia)
        ],
        WorkspacePage.Media when _mediaPage is { } media => [new(media.Grid, Focus: media.FocusGridNow), new(media.Panel)],
        WorkspacePage.Archive when _archivePage is { } archive =>
        [
            new(archive.ThreadListFocusTarget, archive.ThreadListFocusScope),
            new(archive.ReaderTabFocusTarget, archive.ReaderPane),
            new(archive.MediaSidebar)
        ],
        _ => []
    };

    private void RoutePaneCycle(KeyEventArgs e)
    {
        // The tunnel and the focused controls have already handled their own F6 gestures.
        if (e.Key != Key.F6 || e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift)
            || _selectedPage is not (WorkspacePage.Downloads or WorkspacePage.Media or WorkspacePage.Archive)
            || ShortcutService.IsCapturing || _isClosing || HasVisibleShellDialog() || ShellHelpOverlay.IsVisible
            || _archivePage?.IsReaderDialogOpen == true || _admissionFlyout.IsOpen
            || QuickTagPopover.Current is { } popover && (popover.HasKeyScope(this) || popover.OwnsKeySource(e.Source))
            || !CommandRouter.IsRoutingContextActive(this, e.Source)) return;

        PaneFocus[] panes = WorkspaceFocusPanes();
        // The stage can sit inside the dock. Its scope takes precedence over the dock's broader one.
        int current = Array.FindLastIndex(panes, pane => (pane.Scope ?? pane.Target)?.IsKeyboardFocusWithin == true);
        int direction = e.KeyModifiers == KeyModifiers.Shift ? -1 : 1;
        int index = current >= 0 ? current : direction > 0 ? panes.Length - 1 : 0;
        for (int visited = 0; visited < panes.Length; visited++)
        {
            index = (index + direction + panes.Length) % panes.Length;
            if (index == current) return;
            PaneFocus pane = panes[index];
            if (pane.Target is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } target
                && TopLevel.GetTopLevel(target) == this
                && (pane.Focus?.Invoke(NavigationMethod.Tab) ?? (target.Focusable && target.Focus(NavigationMethod.Tab))))
            {
                e.Handled = true;
                return;
            }
        }
    }
}
