using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    private bool _downloadsDetailsAtBottom;
    private bool _downloadsDetailsAtTop;
    private bool _downloadsDetailsOnLeft;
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

    private void InitializeDownloadsDetailsDock()
    {
        if (_config.DownloadsDetailsDockSize != DetailsDockSize.Bar)
            _downloadsDetailsLastExpanded = _config.DownloadsDetailsDockSize;
        DownloadsIntakeSection.SizeChanged += (_, e) => { if (e.HeightChanged) QueueWorkspaceLayout(); };
        DownloadsResultsHeader.SizeChanged += (_, e) => { if (e.HeightChanged) QueueWorkspaceLayout(); };
        InspectorInfoNotice.SizeChanged += (_, e) => { if (e.HeightChanged && _downloadsDetailsAtBottom) QueueWorkspaceLayout(); };
        InspectorInfoNotice.PropertyChanged += NoticeVisibilityChanged;
        InspectorInfoBody.PropertyChanged += NoticeVisibilityChanged;
        void NoticeVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (_downloadsDetailsAtBottom && e.Property == Visual.IsVisibleProperty) QueueWorkspaceLayout();
        }
        DownloadsDetailsGrip.AllowShiftDrag = true;
        DownloadsDetailsGrip.ResizeStarted = () => _downloadsDetailsDragOrigin = _downloadsDetailsFit.Height;
        DownloadsDetailsGrip.ResizeMoved = delta =>
        {
            _downloadsDetailsDrag = DetailsDockRules.Snap(_downloadsDetailsDragOrigin + (_downloadsDetailsAtTop ? delta : -delta), _downloadsDetailsAvailable,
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

    private double MeasureDownloadsDockListMinimum(DataGrid list, double tableHeaderHeight, bool top, double intakeHeight)
    {
        double rowHeight = list.RowHeight;
        if (IsDownloadsWatcherTab && DownloadsWatcherList.ContainerFromIndex(0) is Control { Bounds.Height: > 0 } watcher)
            rowHeight = watcher.Bounds.Height;
        if (!double.IsFinite(rowHeight) || rowHeight <= 0) rowHeight = tableHeaderHeight;
        double header = double.IsFinite(list.ColumnHeaderHeight) && list.ColumnHeaderHeight > 0
            ? list.ColumnHeaderHeight : tableHeaderHeight;
        return DetailsDockRules.ListMinimum(Math.Max(DownloadsListHeader.Bounds.Height, DownloadsResultsHeader.Bounds.Height),
            IsDownloadsWatcherTab ? DownloadsWatcherColumns.Bounds.Height
                + (DownloadsWatcherListHeader.IsVisible ? DownloadsWatcherListHeader.Bounds.Height + DownloadsWatcherListHeader.Margin.Top + DownloadsWatcherListHeader.Margin.Bottom : 0)
                : header, rowHeight,
            top ? Math.Max(DetailsDockRules.TopListRows, _config.DownloadsDetailsListRows) : _config.DownloadsDetailsListRows)
            + (top ? intakeHeight : 0);
    }

    private DetailsDockFit FitDownloadsDock((DetailsDockSize Size, double Height) wish, bool fullHeight, double available,
        double listMinimum, double intakeAboveList, bool keepContent)
    {
        DetailsDockFit fit = DetailsDockRules.Fit(wish.Size, wish.Height, fullHeight, available, listMinimum);
        if (fit.ListHidden) return fit with { Height = Math.Max(0, fit.Height - intakeAboveList) };
        // A warning and its actions share the Info scroll area. Enlarge only the automatic
        // half-height preset, respecting both the configured row count and explicit drag sizes.
        if (fit.Effective == DetailsDockSize.Half && _downloadsDetailsDrag == null && !IsDownloadsWatcherTab
            && InspectorInfoBody.IsVisible && InspectorInfoNotice.IsVisible && InspectorInfoNotice.Bounds.Height > 0)
        {
            RowDefinitions rows = InspectorLayout.RowDefinitions;
            double chrome = DetailsDockRules.Grip + rows[0].ActualHeight + rows[1].ActualHeight + rows[2].ActualHeight;
            double notice = InspectorInfoContent.Margin.Top + InspectorInfoNotice.Bounds.Height + InspectorInfoContent.Spacing;
            double minimum = Math.Min(available - listMinimum, chrome + notice + _config.DownloadsInfoLayout.NoticeReadingHeight);
            if (fit.Height < minimum) fit = fit with { Height = minimum };
        }
        if (keepContent)
        {
            double minimum = Math.Min(DownloadsActivePreviewMinimumHeight(bottom: true), available - listMinimum);
            if (minimum >= DetailsDockRules.CompactHeight && fit.Height < minimum)
                return fit with { Height = minimum, Effective = fit.Effective == DetailsDockSize.Bar ? DetailsDockSize.Compact : fit.Effective };
        }
        return fit;
    }

    private void ApplyDownloadsDetailsPlacement(bool bottom, bool top, bool left, bool visible, double tableHeaderHeight, double feedbackListMinimum)
    {
        if (!visible) ClearInspectorMediaPostOrigin();
        bool returnGripFocus = !bottom && (DownloadsDetailsGrip.IsFocused || DownloadsDetailsControls.IsKeyboardFocusWithin)
            || bottom && WorkspaceInspectorSplitter.IsFocused;
        bool contentOpen = visible && (DownloadsStageOpen || DownloadsSplitInUse);
        if (!contentOpen) _keepDownloadsDockContent = false;
        if (bottom != _downloadsDetailsAtBottom || top != _downloadsDetailsAtTop || left != _downloadsDetailsOnLeft)
        {
            if (visible && WorkspaceInspector.IsVisible) BeginDownloadsDockMove();
            _downloadsDetailsAtBottom = bottom;
            bool changedVerticalEdge = top != _downloadsDetailsAtTop;
            _downloadsDetailsAtTop = top;
            _downloadsDetailsOnLeft = left;
            if (!bottom || changedVerticalEdge)
            {
                _downloadsDetailsFullHeight = false;
                _downloadsDetailsDrag = null;
            }
            // Keep the preview in the visual tree while the dock changes edges.
            Grid.SetRow(WorkspaceInspector, bottom && !top ? 2 : 0);
            UpdateInspectorInfoSectionsLayout();
            QueueInspectorContentLayout();
        }

        DataGrid list = DownloadList(DownloadsTabs.SelectedIndex == 1);
        double intakeHeight = DownloadsIntakeSection.Bounds.Height + DownloadsIntakeSection.Margin.Bottom;
        // At the top the dock sits above the whole page, so the intake belongs to the space below it.
        _downloadsDetailsAvailable = top ? Math.Max(0, WorkspaceBody.Bounds.Height) : DownloadsDockAvailableHeight;
        _downloadsDetailsListMinimum = MeasureDownloadsDockListMinimum(list, tableHeaderHeight, top, intakeHeight);
        var wish = _downloadsDetailsDrag ?? (_config.DownloadsDetailsDockSize, _config.DownloadsDetailsDockHeight);
        DetailsDockFit fit = bottom
            ? FitDownloadsDock(wish, _downloadsDetailsFullHeight, _downloadsDetailsAvailable, _downloadsDetailsListMinimum,
                top ? intakeHeight : 0, _keepDownloadsDockContent && !_downloadsDetailsDrag.HasValue)
            : default;
        bool bar = bottom && !fit.ListHidden && fit.Effective == DetailsDockSize.Bar;
        bool focusContent = bar && !_downloadsDetailsBar && (InspectorPreviewSlot.IsKeyboardFocusWithin
            || InspectorPreviewHeader.IsKeyboardFocusWithin || InspectorProblemsBody.IsKeyboardFocusWithin
            || DownloadsWatcherInspector.IsKeyboardFocusWithin
            || DownloadsWatcherResultsBody.IsKeyboardFocusWithin);
        bool focusList = fit.ListHidden && DownloadsPanel.IsKeyboardFocusWithin;
        bool barChanged = _downloadsDetailsBar != bar;
        bool fitChanged = _downloadsDetailsFit != fit;
        bool wasListHidden = _downloadsDetailsFit.ListHidden;
        _downloadsDetailsFit = fit;
        _downloadsDetailsBar = bar;
        if (fitChanged && (!_inspectorMediaDockPlacementPending || fit.ListHidden != wasListHidden))
            QueueKeepDownloadsSelectionVisible();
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

        // Rows: list column, grip and dock; at the top the dock and the list column trade places.
        RowDefinitions rows = WorkspaceContentGrid.RowDefinitions;
        double listMinimum = bottom ? Math.Min(_downloadsDetailsListMinimum, Math.Max(0, _downloadsDetailsAvailable - fit.Height)) : 0;
        double grip = bottom && !fit.ListHidden ? Math.Min(DetailsDockRules.Grip, fit.Height) : 0;
        double dockHeight = Math.Max(0, fit.Height - grip);
        int listRow = top ? 2 : 0, dockRow = top ? 0 : 2;
        Grid.SetRow(DownloadsListColumn, listRow);
        Grid.SetRow(WorkspaceInspector, bottom ? dockRow : 0);
        rows[listRow].MinHeight = fit.ListHidden ? 0 : (top ? listMinimum : intakeHeight + Math.Max(listMinimum, feedbackListMinimum));
        rows[listRow].Height = fit.ListHidden ? GridLength.Auto : GridLength.Star;
        rows[1].Height = new GridLength(grip);
        rows[dockRow].MinHeight = 0;
        if (bottom) rows[dockRow].Height = new GridLength(dockHeight);
        else if (listRow != dockRow) rows[dockRow].Height = new GridLength(0);
        DownloadsPanel.IsVisible = !fit.ListHidden;
        DownloadsResultsLayout.RowDefinitions[1].Height = new GridLength(0);
        WorkspaceInspector.VerticalAlignment = DownloadsDetailsGrip.VerticalAlignment = VerticalAlignment.Stretch;
        WorkspaceInspector.Height = double.NaN;
        if (top) WorkspaceInspector.Margin = default;
        Grid.SetRow(DownloadsDetailsGrip, 1);
        DownloadsDetailsGrip.Height = double.NaN;
        DownloadsDetailsGrip.Margin = default;
        DownloadsDetailsGrip.IsVisible = grip > 0;
        DownloadsDetailsControls.IsVisible = bottom;
        DownloadsDetailsCollapse.IsVisible = bottom && !fit.ListHidden;
        RefreshDownloadsDetailsNavigation();
        ArrangeInspectorHeader();

        if (fitChanged || barChanged) LocalizeDownloadsDetailsDock();
        if (focusContent) DownloadsDetailsCollapse.Focus();
        if (focusList) DownloadsDetailsFull.Focus();
        if (returnGripFocus && visible) (UseDownloadsDockSubmenu ? InspectorMoreActions : DownloadsDockLayoutButton).Focus();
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
        if (_config.DownloadsLayoutLocked) return;
        _keepDownloadsDockContent = false;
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

    private bool CanSizeDownloadsDetails => CanUseDownloadsDockLayout && _downloadsDetailsAtBottom && !_config.DownloadsLayoutLocked;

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
                bool grow = _downloadsDetailsAtTop ? key == Key.Down : key == Key.Up;
                double height = _downloadsDetailsFit.Height + (grow ? DetailsDockRules.KeyStep : -DetailsDockRules.KeyStep);
                if (_downloadsDetailsBar && grow) ToggleDownloadsDetailsCollapsed();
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
        bool expandDown = _downloadsDetailsAtTop;
        ApplyDownloadsDetailsButton(DownloadsDetailsCollapse, _downloadsDetailsBar != expandDown ? "chevron-up" : "chevron-down",
            _downloadsDetailsBar ? "detail.dock.expand" : "detail.dock.collapse");
        ApplyDownloadsDetailsButton(DownloadsDetailsFull, _downloadsDetailsFullHeight != expandDown ? "chevrons-down" : "chevrons-up",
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
