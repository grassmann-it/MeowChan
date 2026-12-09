using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    private bool _downloadsDetailsAtBottom;
    private bool _downloadsDetailsBar;
    private bool _downloadsDetailsFullHeight;
    private bool _downloadsDetailsKeepSelectionQueued;
    private DetailsDockSize _downloadsDetailsLastExpanded = DetailsDockSize.Half;
    private (DetailsDockSize Size, double Height)? _downloadsDetailsDrag;
    private double _downloadsDetailsDragOrigin;
    private double _downloadsDetailsAvailable;
    private double _downloadsDetailsListMinimum;
    private DetailsDockFit _downloadsDetailsFit;
    private bool DownloadsDetailsVisible => WorkspaceInspector.IsVisible;
    private bool UseNarrowInspectorVisibility => _workspaceNarrowLayout && _config.ThreadPreviewPlacement == ThreadPreviewPlacement.Right;

    private void InitializeDownloadsDetailsDock()
    {
        if (_config.DownloadsDetailsDockSize != DetailsDockSize.Bar)
            _downloadsDetailsLastExpanded = _config.DownloadsDetailsDockSize;
        DownloadsIntakeSection.SizeChanged += (_, e) => { if (e.HeightChanged) QueueWorkspaceLayout(); };
        DownloadsResultsHeader.SizeChanged += (_, e) => { if (e.HeightChanged) QueueWorkspaceLayout(); };
        DownloadsDetailsGrip.AllowShiftDrag = true;
        DownloadsDetailsGrip.ResizeStarted = () => _downloadsDetailsDragOrigin = _downloadsDetailsFit.Height;
        DownloadsDetailsGrip.ResizeMoved = delta =>
        {
            _downloadsDetailsDrag = DetailsDockRules.Snap(_downloadsDetailsDragOrigin - delta, _downloadsDetailsAvailable,
                _downloadsDetailsListMinimum, !DownloadsDetailsGrip.ShiftDown);
            UpdateWorkspaceLayout();
        };
        DownloadsDetailsGrip.ResizeCompleted = () =>
        {
            if (_downloadsDetailsDrag is not { } drag) return;
            _downloadsDetailsDrag = null;
            SetDownloadsDetailsSize(drag.Size, drag.Height);
        };
        DownloadsDetailsGrip.ResizeKey = ResizeDownloadsDetailsByKey;
        DownloadsDetailsGrip.ResetRequested = CycleDownloadsDetailsSize;
    }

    private void ApplyDownloadsDetailsPlacement(bool bottom, double tableHeaderHeight)
    {
        if (bottom != _downloadsDetailsAtBottom)
        {
            _downloadsDetailsAtBottom = bottom;
            Control? origin = WorkspaceInspector.IsKeyboardFocusWithin
                ? FocusManager?.GetFocusedElement() as Control : null;
            NavigationMethod method = WorkspaceFocusInput.ForTransfer(origin);
            object? selection = IsDownloadsWatcherTab ? DownloadsWatcherList.SelectedItem : GetWorkspaceSelection();
            int tab = DownloadsTabs.SelectedIndex;
            SetInspectorSplitPaused(true);
            StopInspectorMediaStage();
            InspectorMediaSettings.Flyout?.Hide();
            InspectorMoreActions.Flyout?.Hide();
            _downloadsWatcherDetailsMenu?.Close();
            if (bottom)
            {
                WorkspaceContentGrid.Children.Remove(WorkspaceInspector);
                WorkspaceBody.RowDefinitions.Add(new RowDefinition(new GridLength(0)));
                WorkspaceBody.RowDefinitions.Add(new RowDefinition(new GridLength(0)));
                Grid.SetRow(DownloadsDetailsGrip, 2);
                Grid.SetRow(WorkspaceInspector, 3);
                Grid.SetColumn(WorkspaceInspector, 0);
                Grid.SetColumnSpan(WorkspaceInspector, 1);
                WorkspaceBody.Children.Add(WorkspaceInspector);
            }
            else
            {
                _downloadsDetailsFullHeight = false;
                _downloadsDetailsDrag = null;
                WorkspaceBody.Children.Remove(WorkspaceInspector);
                Grid.SetRow(DownloadsDetailsGrip, 0);
                WorkspaceBody.RowDefinitions.RemoveAt(3);
                WorkspaceBody.RowDefinitions.RemoveAt(2);
                Grid.SetRow(WorkspaceInspector, 0);
                Grid.SetColumn(WorkspaceInspector, 2);
                WorkspaceContentGrid.Children.Add(WorkspaceInspector);
            }

            UpdateInspectorInfoSectionsLayout();
            _workspaceRefresh?.Request();
            if (origin != null)
                Dispatcher.UIThread.Post(() =>
                {
                    if (_isClosing || _downloadsDetailsAtBottom != bottom || DownloadsTabs.SelectedIndex != tab
                        || !ReferenceEquals(selection, IsDownloadsWatcherTab ? DownloadsWatcherList.SelectedItem : GetWorkspaceSelection())
                        || FocusManager?.GetFocusedElement() is Control { IsEffectivelyVisible: true } focused
                            && !ReferenceEquals(focused, this)) return;
                    if (_downloadsDetailsBar && DownloadsDetailsCollapse.Focus(method)) return;
                    if (origin.IsEffectivelyVisible && origin.IsEffectivelyEnabled && WorkspaceInspector.IsVisualAncestorOf(origin)
                        && ReferenceEquals(TopLevel.GetTopLevel(origin), this) && origin.Focus(method)) return;
                    if (FocusInspectorPreviewTabs()) return;
                    if (IsDownloadsWatcherTab) FocusDownloadsWatcherList();
                    else DownloadList(DownloadsTabs.SelectedIndex == 1).Focus(method);
                }, DispatcherPriority.Loaded);
        }

        DataGrid list = DownloadList(DownloadsTabs.SelectedIndex == 1);
        _downloadsDetailsAvailable = Math.Max(0, WorkspaceBody.Bounds.Height - DownloadsIntakeSection.Bounds.Height
            - DownloadsIntakeSection.Margin.Bottom);
        double rowHeight = list.RowHeight;
        if (IsDownloadsWatcherTab && DownloadsWatcherList.ContainerFromIndex(0) is Control { Bounds.Height: > 0 } watcher)
            rowHeight = watcher.Bounds.Height;
        if (!double.IsFinite(rowHeight) || rowHeight <= 0) rowHeight = tableHeaderHeight;
        double header = double.IsFinite(list.ColumnHeaderHeight) && list.ColumnHeaderHeight > 0
            ? list.ColumnHeaderHeight : tableHeaderHeight;
        _downloadsDetailsListMinimum = DetailsDockRules.ListMinimum(
            Math.Max(DownloadsListHeader.Bounds.Height, DownloadsResultsHeader.Bounds.Height),
            IsDownloadsWatcherTab ? 0 : header, rowHeight, _config.DownloadsDetailsListRows);
        var wish = _downloadsDetailsDrag ?? (_config.DownloadsDetailsDockSize, _config.DownloadsDetailsDockHeight);
        DetailsDockFit fit = bottom
            ? DetailsDockRules.Fit(wish.Item1, wish.Item2, _downloadsDetailsFullHeight, _downloadsDetailsAvailable, _downloadsDetailsListMinimum)
            : default;
        bool bar = bottom && !fit.ListHidden && fit.Effective == DetailsDockSize.Bar;
        bool focusContent = bar && !_downloadsDetailsBar && (InspectorPreviewSlot.IsKeyboardFocusWithin
            || InspectorPreviewHeader.IsKeyboardFocusWithin || InspectorProblemsBody.IsKeyboardFocusWithin
            || DownloadsWatcherInspector.IsKeyboardFocusWithin
            || DownloadsWatcherResultsBody.IsKeyboardFocusWithin);
        bool focusList = fit.ListHidden && WorkspaceContentGrid.IsKeyboardFocusWithin && !WorkspaceInspector.IsKeyboardFocusWithin;
        bool barChanged = _downloadsDetailsBar != bar;
        bool fitChanged = _downloadsDetailsFit != fit;
        _downloadsDetailsFit = fit;
        _downloadsDetailsBar = bar;
        if (fitChanged) QueueKeepDownloadsSelectionVisible();
        if (barChanged)
        {
            if (bar)
            {
                InspectorMediaSettings.Flyout?.Hide();
                InspectorPreviewHeader.IsVisible = InspectorPreviewSlot.IsVisible = InspectorProblemsBody.IsVisible = false;
                DownloadsWatcherInspector.IsVisible = DownloadsWatcherResultsBody.IsVisible = false;
            }
            UpdateInspectorPreviewVisibility();
            if (bar && !IsDownloadsWatcherTab && _inspectorMediaEntries.Length > 0) ApplyInspectorMediaEntries();
            if (IsDownloadsWatcherTab) _workspaceRefresh?.Request();
        }

        RowDefinitions rows = WorkspaceBody.RowDefinitions;
        rows[1].MinHeight = bottom && !fit.ListHidden
            ? Math.Min(_downloadsDetailsListMinimum, Math.Max(0, _downloadsDetailsAvailable - fit.Height)) : 0;
        rows[1].Height = fit.ListHidden ? new GridLength(0) : GridLength.Star;
        WorkspaceContentGrid.IsVisible = !fit.ListHidden;
        double grip = bottom && !fit.ListHidden ? Math.Min(DetailsDockRules.Grip, fit.Height) : 0;
        if (bottom)
        {
            rows[2].Height = new GridLength(grip);
            rows[3].Height = new GridLength(Math.Max(0, fit.Height - grip));
        }
        DownloadsDetailsGrip.IsVisible = grip > 0;
        DownloadsDetailsControls.IsVisible = bottom;
        DownloadsDetailsCollapse.IsVisible = bottom && !fit.ListHidden;
        RefreshDownloadsDetailsNavigation();
        ArrangeInspectorHeader();

        if (fitChanged || barChanged) LocalizeDownloadsDetailsDock();
        if (focusContent) DownloadsDetailsCollapse.Focus();
        if (focusList) DownloadsDetailsFull.Focus();
    }

    private void QueueKeepDownloadsSelectionVisible()
    {
        if (_downloadsDetailsKeepSelectionQueued) return;
        _downloadsDetailsKeepSelectionQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _downloadsDetailsKeepSelectionQueued = false;
            KeepSelectedDownloadVisible();
        }, DispatcherPriority.Loaded);
    }

    private void SetDownloadsDetailsSize(DetailsDockSize size, double? height = null)
    {
        _downloadsDetailsFullHeight = false;
        if (size != DetailsDockSize.Bar) _downloadsDetailsLastExpanded = size;
        _config.DownloadsDetailsDockSize = size;
        if (size == DetailsDockSize.Custom && height is { } custom) _config.DownloadsDetailsDockHeight = custom;
        SaveDownloadsDetailsDock();
        UpdateWorkspaceLayout();
    }

    private void SaveDownloadsDetailsDock()
    {
        _pendingDownloadsDetailsDock = (_config.DownloadsDetailsDockSize, _config.DownloadsDetailsDockHeight, _config.DownloadsDetailsListRows);
        QueueWindowPreferences();
    }

    private void CycleDownloadsDetailsSize()
    {
        if (_downloadsDetailsBar && _downloadsDetailsAvailable < _downloadsDetailsListMinimum + DetailsDockRules.CompactHeight)
        {
            ToggleDownloadsDetailsFull();
            return;
        }
        SetDownloadsDetailsSize(DetailsDockRules.Next(_downloadsDetailsFit.Effective, _downloadsDetailsAvailable, _downloadsDetailsListMinimum));
    }

    private static readonly string[] DownloadsDetailsSizeCommands =
        ["details.size.larger", "details.size.smaller", "details.size.full"];

    private bool CanSizeDownloadsDetails => _selectedPage == WorkspacePage.Downloads && _downloadsDetailsAtBottom
        && WorkspaceInspector.IsEffectivelyVisible && !_largeReaderOpen && (_gallery == null || _gallerySuspended);

    private bool RunDownloadsDetailsSizeCommand(string command)
    {
        if (!CanSizeDownloadsDetails) return false;
        if (command == "details.size.full" || _downloadsDetailsFullHeight && command == "details.size.smaller")
            ToggleDownloadsDetailsFull();
        else if (!_downloadsDetailsFullHeight)
        {
            bool larger = command == "details.size.larger";
            DetailsDockSize next = DetailsDockRules.Step(_downloadsDetailsFit.Effective, larger, _downloadsDetailsAvailable,
                _downloadsDetailsListMinimum, out bool full);
            if (full) ToggleDownloadsDetailsFull();
            else SetDownloadsDetailsSize(next);
        }
        return true;
    }

    private bool RouteDownloadsDetailsSizeKey(KeyEventArgs e)
    {
        if (!CanSizeDownloadsDetails || CommandRouter.HasOpenPopup(this)) return false;
        // Modified dock shortcuts work from list rows and buttons. Editors and native transport keep their keys.
        const KeyModifiers commandModifiers = KeyModifiers.Alt | KeyModifiers.Control | KeyModifiers.Meta;
        if (CommandRouter.IsNativeInput(e.Source, e.Key) && ((e.KeyModifiers & commandModifiers) == 0
            || e.Source is Visual visual && visual.GetSelfAndVisualAncestors().Any(control =>
                PointerFocusReclaim.IsTextInput(control) || control is ScrollBar or Slider or ComboBox or MenuItem
                || control is SelectableTextBlock text && text.SelectionStart != text.SelectionEnd))) return false;
        foreach (string command in DownloadsDetailsSizeCommands)
        {
            if (!ShortcutService.Current.Matches(e, command, "downloads")) continue;
            e.Handled = RunDownloadsDetailsSizeCommand(command);
            return e.Handled;
        }
        return false;
    }

    private bool ResizeDownloadsDetailsByKey(Key key)
    {
        switch (key)
        {
            case Key.Enter: CycleDownloadsDetailsSize(); return true;
            case Key.Home: SetDownloadsDetailsSize(DetailsDockSize.Large); return true;
            case Key.End: SetDownloadsDetailsSize(DetailsDockSize.Compact); return true;
            case Key.Up:
            case Key.Down:
                double height = _downloadsDetailsFit.Height + (key == Key.Up ? DetailsDockRules.KeyStep : -DetailsDockRules.KeyStep);
                if (_downloadsDetailsBar && key == Key.Up) ToggleDownloadsDetailsCollapsed();
                else
                {
                    var snap = DetailsDockRules.Snap(height, _downloadsDetailsAvailable, _downloadsDetailsListMinimum, magnet: false);
                    SetDownloadsDetailsSize(snap.Size, snap.Height);
                }
                return true;
            default: return false;
        }
    }

    private void OnDownloadsDetailsCollapse(object? sender, RoutedEventArgs e) => ToggleDownloadsDetailsCollapsed();

    private void ToggleDownloadsDetailsCollapsed()
    {
        if (!_downloadsDetailsBar) SetDownloadsDetailsSize(DetailsDockSize.Bar);
        else if (_downloadsDetailsAvailable < _downloadsDetailsListMinimum + DetailsDockRules.CompactHeight) ToggleDownloadsDetailsFull();
        else SetDownloadsDetailsSize(_downloadsDetailsLastExpanded);
    }

    private void OnDownloadsDetailsFull(object? sender, RoutedEventArgs e) => ToggleDownloadsDetailsFull();

    private void ToggleDownloadsDetailsFull()
    {
        _downloadsDetailsFullHeight = !_downloadsDetailsFullHeight;
        UpdateWorkspaceLayout();
    }

    private (DataGrid? List, object[] Items, int Index) DownloadsDetailsNavigation()
    {
        if (IsDownloadsWatcherTab)
            return (null, _downloadsWatcherRows, DownloadsWatcherList.SelectedIndex);
        DataGrid list = DownloadList(DownloadsTabs.SelectedIndex == 1);
        object[] items = list.CollectionView?.Cast<object>().ToArray() ?? [];
        return (list, items, Array.IndexOf(items, list.SelectedItem));
    }

    private void RefreshDownloadsDetailsNavigation()
    {
        bool full = _downloadsDetailsFullHeight;
        DownloadsDetailsPrevious.IsVisible = DownloadsDetailsNext.IsVisible = DownloadsDetailsPosition.IsVisible = full;
        if (!full) return;
        var (_, items, index) = DownloadsDetailsNavigation();
        DownloadsDetailsPrevious.IsEnabled = index > 0;
        DownloadsDetailsNext.IsEnabled = index < items.Length - 1;
        SetInspectorText(DownloadsDetailsPosition, Texts.T("detail.dock.position", index + 1, items.Length));
    }

    private void OnDownloadsDetailsNavigate(object? sender, RoutedEventArgs e)
    {
        if (!_downloadsDetailsFullHeight) return;
        var (list, items, index) = DownloadsDetailsNavigation();
        int target = index + (ReferenceEquals(sender, DownloadsDetailsPrevious) ? -1 : 1);
        if (target < 0 || target >= items.Length) return;
        if (list != null) list.SelectedItem = items[target];
        else DownloadsWatcherList.SelectedIndex = target;
        RefreshDownloadsDetailsNavigation();
        if (sender is Button { IsEnabled: false }) DownloadsDetailsFull.Focus();
    }

    private static string DownloadsDetailsSizeLabel(DetailsDockSize size) => Texts.T(size switch
    {
        DetailsDockSize.Bar => "detail.dock.size.bar",
        DetailsDockSize.Compact => "detail.dock.size.compact",
        DetailsDockSize.Large => "detail.dock.size.large",
        DetailsDockSize.Custom => "detail.dock.size.custom",
        _ => "detail.dock.size.half"
    });

    private void LocalizeDownloadsDetailsDock()
    {
        string size = _downloadsDetailsFullHeight ? Texts.T("detail.dock.size.full") : DownloadsDetailsSizeLabel(_downloadsDetailsFit.Effective);
        DownloadsDetailsGrip.SetText(Texts.T("detail.dock.resize"), Texts.T("detail.dock.resizeHint"));
        AutomationProperties.SetItemStatus(DownloadsDetailsGrip, size);
        SetInspectorText(DownloadsDetailsAnnouncement, _downloadsDetailsAtBottom ? size : null);
        ApplyDownloadsDetailsButton(DownloadsDetailsCollapse, _downloadsDetailsBar ? "chevron-up" : "chevron-down",
            _downloadsDetailsBar ? "detail.dock.expand" : "detail.dock.collapse");
        ApplyDownloadsDetailsButton(DownloadsDetailsFull, _downloadsDetailsFullHeight ? "chevrons-down" : "chevrons-up",
            _downloadsDetailsFullHeight ? "detail.dock.restore" : "detail.dock.maximize");
        ApplyDownloadsDetailsButton(DownloadsDetailsPrevious, "chevron-left", "detail.dock.previous");
        ApplyDownloadsDetailsButton(DownloadsDetailsNext, "chevron-right", "detail.dock.next");
        RefreshDownloadsDetailsNavigation();
    }

    private static void ApplyDownloadsDetailsButton(Button button, string icon, string key)
    {
        if (!Equals(button.Tag, icon))
        {
            button.Tag = icon;
            button.Content = CommandBindings.NamedIcon(icon);
        }
        string label = Texts.T(key);
        AutomationProperties.SetName(button, label);
        SetInspectorTip(button, label);
    }
}
