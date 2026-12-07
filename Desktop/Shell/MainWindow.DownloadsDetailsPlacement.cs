using Avalonia.Controls;
using Avalonia.Threading;

namespace MeowChan;

public partial class MainWindow
{
    private bool _downloadsDetailsAtBottom;
    private bool DownloadsDetailsVisible => WorkspaceInspector.IsVisible;
    private bool UseNarrowInspectorVisibility => _workspaceNarrowLayout && _config.ThreadPreviewPlacement == ThreadPreviewPlacement.Right;

    private void ApplyDownloadsDetailsPlacement(bool bottom)
    {
        if (bottom == _downloadsDetailsAtBottom) return;
        _downloadsDetailsAtBottom = bottom;
        bool hadFocus = WorkspaceInspector.IsKeyboardFocusWithin;
        SetInspectorSplitPaused(true);
        InspectorMediaSettings.Flyout?.Hide();
        InspectorMoreActions.Flyout?.Hide();
        _downloadsWatcherDetailsMenu?.Close();
        if (bottom)
        {
            WorkspaceContentGrid.Children.Remove(WorkspaceInspector);
            WorkspaceBody.RowDefinitions[1].Height = new GridLength(2, GridUnitType.Star);
            WorkspaceBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });
            Grid.SetRow(WorkspaceInspector, 2);
            Grid.SetColumn(WorkspaceInspector, 0);
            Grid.SetColumnSpan(WorkspaceInspector, 1);
            WorkspaceBody.Children.Add(WorkspaceInspector);
        }
        else
        {
            WorkspaceBody.Children.Remove(WorkspaceInspector);
            WorkspaceBody.RowDefinitions.RemoveAt(2);
            WorkspaceBody.RowDefinitions[1].Height = GridLength.Star;
            Grid.SetRow(WorkspaceInspector, 0);
            WorkspaceContentGrid.Children.Add(WorkspaceInspector);
        }

        _workspaceRefresh?.Request();
        if (hadFocus)
            Dispatcher.UIThread.Post(() =>
            {
                if (_isClosing || FocusManager?.GetFocusedElement() is Control { IsEffectivelyVisible: true } focused
                    && !ReferenceEquals(focused, this)) return;
                if (FocusInspectorPreviewTabs()) return;
                if (IsDownloadsWatcherTab) FocusDownloadsWatcherList();
                else DownloadList(DownloadsTabs.SelectedIndex == 1).Focus();
            }, DispatcherPriority.Loaded);
    }
}
