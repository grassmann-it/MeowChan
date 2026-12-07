using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruWorkbenchView
{
    private readonly Grid _tabRow = new() { Name = "BooruHeaderTabs", ColumnDefinitions = new("*,Auto,Auto") };
    private readonly Button _scrollTabsLeft = new()
    {
        Name = "BooruScrollTabsLeft", Classes = { "ghost", "booru-pager-button" }, IsVisible = false,
        Content = WorkspaceIcons.CreateChevron(WorkspaceIcons.ChevronLeft)
    };
    private readonly Button _scrollTabsRight = new()
    {
        Name = "BooruScrollTabsRight", Classes = { "ghost", "booru-pager-button" }, IsVisible = false,
        Content = WorkspaceIcons.CreateChevron(WorkspaceIcons.ChevronRight)
    };
    private ScrollViewer? _tabStrip;
    private TabItem? _clippedLeadingTab;
    private bool _tabRevealQueued;

    private sealed record TabDrag(TabItem Item, int Id, IPointer Pointer, Point Start);
    private TabDrag? _tabDrag;
    private bool _tabDragging;
    private TabItem? _dropTarget;
    private DispatcherTimer? _tabDragScroll;
    private Point _tabDragPosition;

    private void InitializeTabStrip()
    {
        _scrollTabsLeft.Click += (_, _) => PageTabStrip(-1);
        _scrollTabsRight.Click += (_, _) => PageTabStrip(1);
        _tabRow.SizeChanged += (_, e) => { if (e.WidthChanged) UpdateTabScrollButtons(); };
        _tabs.SizeChanged += (_, e) => { if (e.WidthChanged) QueueActiveTabReveal(); };
        _tabs.AddHandler(PointerMovedEvent, OnTabDragMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        _tabs.PointerCaptureLost += (_, e) =>
        {
            if (_tabDragging && _tabDrag?.Pointer == e.Pointer && e.Pointer.Captured != _tabs) CancelTabDrag();
        };
        _tabs.DetachedFromVisualTree += (_, _) => CancelTabDrag();
        _tabs.TemplateApplied += (_, e) =>
        {
            if (_tabStrip is { } previous)
            {
                previous.ScrollChanged -= OnTabStripScrollChanged;
                previous.RemoveHandler(PointerWheelChangedEvent, OnTabStripWheel);
            }
            _tabStrip = e.NameScope.Find<ScrollViewer>("BooruTabStrip");
            if (_tabStrip is not { } strip) return;
            strip.ScrollChanged += OnTabStripScrollChanged;
            strip.AddHandler(PointerWheelChangedEvent, OnTabStripWheel, RoutingStrategies.Tunnel);
            QueueActiveTabReveal();
        };
    }

    private void ApplyTabWidth(TabItem item)
    {
        item.MinWidth = _listProfile?.BooruTabMinWidth ?? Config.BooruTabMinWidthDefault;
        item.MaxWidth = _listProfile?.BooruTabMaxWidth ?? Config.BooruTabMaxWidthDefault;
    }

    private void RenderTabScrollButtons()
    {
        string left = Texts.T("booru.tabs.scrollLeft"), right = Texts.T("booru.tabs.scrollRight");
        AutomationProperties.SetAutomationId(_scrollTabsLeft, _scrollTabsLeft.Name);
        AutomationProperties.SetAutomationId(_scrollTabsRight, _scrollTabsRight.Name);
        AutomationProperties.SetName(_scrollTabsLeft, left);
        AutomationProperties.SetName(_scrollTabsRight, right);
        ToolTip.SetTip(_scrollTabsLeft, left);
        ToolTip.SetTip(_scrollTabsRight, right);
    }

    private void OnTabStripScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        UpdateTabScrollButtons();
        HideClippedLeadingTab();
    }

    private void HideClippedLeadingTab()
    {
        TabItem? clipped = null;
        if (_tabStrip is { Offset.X: > 0 } strip)
        {
            foreach (object? entry in _tabs.Items)
            {
                if (entry is not TabItem item || item.TranslatePoint(default, strip) is not { } start) continue;
                if (start.X >= 0 || item == _addTab) break;
                if (start.X + item.Bounds.Width <= 0) continue;
                TabHeader? header = item.Tag is int id && _searchItems.TryGetValue(id, out SearchTabControl? tab)
                    ? tab.Header : _watcherHeader;
                // When only a trailing symbol would fit, leave the clipped part of the header blank.
                if (header?.Title is { } title
                    && title.TranslatePoint(new Point(title.Bounds.Width, 0), strip) is { } end
                    && end.X < WorkspaceTokens.Space(8))
                    clipped = item;
                break;
            }
        }
        if (_clippedLeadingTab == clipped) return;
        _clippedLeadingTab?.Classes.Remove("booru-tab-clipped");
        _clippedLeadingTab = clipped;
        clipped?.Classes.Add("booru-tab-clipped");
    }

    private void UpdateTabScrollButtons()
    {
        if (_tabStrip is not { } strip || _tabRow.Bounds.Width <= 0) return;
        // Test against the space before subtracting the arrow widths, so the arrows disappear when everything fits.
        bool overflow = strip.Extent.Width > _tabRow.Bounds.Width + 0.5;
        _scrollTabsLeft.IsVisible = _scrollTabsRight.IsVisible = overflow;
        _scrollTabsLeft.IsEnabled = strip.Offset.X > 0.5;
        _scrollTabsRight.IsEnabled = RemainingTabScroll(strip) > 0.5;
    }

    private static double RemainingTabScroll(ScrollViewer strip) => strip.Extent.Width - strip.Viewport.Width - strip.Offset.X;

    private void PageTabStrip(int direction)
    {
        if (_tabStrip is not { } strip) return;
        ScrollTabStrip(strip, direction * Math.Max(WorkspaceTokens.Space(32), strip.Viewport.Width * 0.8));
    }

    private void OnTabStripWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || sender is not ScrollViewer strip
            || strip.Extent.Width <= strip.Viewport.Width) return;
        double direction = e.Delta.X == 0 ? e.Delta.Y : e.Delta.X;
        ScrollTabStrip(strip, -direction * WorkspaceTokens.Space(32));
        e.Handled = true;
    }

    private static void ScrollTabStrip(ScrollViewer strip, double delta)
    {
        double max = Math.Max(0, strip.Extent.Width - strip.Viewport.Width);
        strip.Offset = new Vector(Math.Clamp(strip.Offset.X + delta, 0, max), 0);
    }

    private void QueueActiveTabReveal()
    {
        if (_tabRevealQueued) return;
        _tabRevealQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _tabRevealQueued = false;
            if (!_closed && !_tabDragging) RevealActiveTab();
        }, DispatcherPriority.Loaded);
    }

    private void RevealActiveTab()
    {
        if (_tabStrip is not { Viewport.Width: > 0 } strip
            || _tabs.SelectedItem is not TabItem { IsEffectivelyVisible: true } item
            || item.TranslatePoint(default, strip) is not { } start) return;
        double end = start.X + item.Bounds.Width;
        // The last tab and its trailing plus stay together when the viewport has room for both.
        if (_tabs.Items.IndexOf(item) == _tabs.ItemCount - 2
            && _addTab.TranslatePoint(default, strip) is { } plus
            && plus.X + _addTab.Bounds.Width - start.X <= strip.Viewport.Width)
            end = plus.X + _addTab.Bounds.Width;

        if (end > strip.Viewport.Width) ScrollTabStrip(strip, end - strip.Viewport.Width);
        else if (start.X < 0 && end - start.X <= strip.Viewport.Width) ScrollTabStrip(strip, start.X);
    }

    private void BeginTabDrag(PointerPressedEventArgs e)
    {
        if (_closed || _tabStrip is not { } strip || e.Pointer.Type != PointerType.Mouse
            || e.KeyModifiers != KeyModifiers.None
            || e.GetCurrentPoint(strip).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed
            || ClosableTabAt(e.Source) is not { Tag: int id } item) return;
        CancelTabDrag();
        _tabDrag = new(item, id, e.Pointer, e.GetPosition(strip));
    }

    private void OnTabDragMoved(object? sender, PointerEventArgs e)
    {
        if (_tabDrag is not { } drag || e.Pointer != drag.Pointer || _tabStrip is not { } strip) return;
        if (!e.GetCurrentPoint(strip).Properties.IsLeftButtonPressed || !_searchItems.ContainsKey(drag.Id))
        {
            CancelTabDrag();
            return;
        }
        Point point = e.GetPosition(strip);
        if (!_tabDragging)
        {
            if (Math.Abs(point.X - drag.Start.X) < WorkspaceTokens.Space(8)) return;
            _tabDragging = true;
            e.Pointer.Capture(_tabs);
        }

        _tabDragPosition = point;
        UpdateTabDropTarget(drag, strip);
        int direction = TabDragScrollDirection(strip);
        if (direction == 0) _tabDragScroll?.Stop();
        else
        {
            _tabDragScroll ??= new DispatcherTimer(TimeSpan.FromMilliseconds(35), DispatcherPriority.Input, OnTabDragScroll);
            _tabDragScroll.Start();
        }
        e.Handled = true;
    }

    private void OnTabDragScroll(object? sender, EventArgs e)
    {
        if (_tabDrag is not { } active || _tabStrip is not { } strip) return;
        int direction = TabDragScrollDirection(strip);
        if (direction == 0)
        {
            _tabDragScroll?.Stop();
            return;
        }
        ScrollTabStrip(strip, direction * WorkspaceTokens.Space(16));
        // Recompute the drop target under the stationary pointer after applying the new offset.
        Dispatcher.UIThread.Post(() =>
        {
            if (_tabDrag == active) UpdateTabDropTarget(active, strip);
        }, DispatcherPriority.Loaded);
    }

    private int TabDragScrollDirection(ScrollViewer strip)
    {
        if (_tabDragPosition.Y < 0 || _tabDragPosition.Y > strip.Bounds.Height) return 0;
        double edge = Math.Min(WorkspaceTokens.Space(32), strip.Viewport.Width / 4);
        if (_tabDragPosition.X <= edge && strip.Offset.X > 0.5) return -1;
        if (_tabDragPosition.X >= strip.Viewport.Width - edge && RemainingTabScroll(strip) > 0.5) return 1;
        return 0;
    }

    private void UpdateTabDropTarget(TabDrag drag, ScrollViewer strip)
    {
        var ids = SearchTabs.Ids;
        if (ids.Count < 2 || !_searchItems.ContainsKey(drag.Id)
            || _tabDragPosition.Y < 0 || _tabDragPosition.Y > strip.Bounds.Height)
        {
            SetTabDropTarget(null);
            return;
        }
        int target = 0;
        foreach (int id in ids)
        {
            if (id == drag.Id) continue;
            TabItem item = _searchItems[id].Item;
            if (item.TranslatePoint(new Point(item.Bounds.Width / 2, 0), strip) is { } center && center.X < _tabDragPosition.X)
                target++;
        }
        TabItem destination = _searchItems[ids[target]].Item;
        SetTabDropTarget(destination != drag.Item ? destination : null);
    }

    private bool CompleteTabDrag(PointerReleasedEventArgs e)
    {
        if (_tabDrag is not { } drag || drag.Pointer != e.Pointer || e.InitialPressMouseButton != MouseButton.Left) return false;
        bool dragged = _tabDragging;
        if (dragged && _tabStrip is { } strip && new Rect(_tabRow.Bounds.Size).Contains(e.GetPosition(_tabRow)))
        {
            _tabDragPosition = e.GetPosition(strip);
            UpdateTabDropTarget(drag, strip);
            TabItem? destination = _dropTarget;
            CancelTabDrag();
            if (destination is not null && MoveSearchTab(drag.Id, _tabs.Items.IndexOf(destination) - _tabs.Items.IndexOf(drag.Item)))
                drag.Item.Focus(NavigationMethod.Pointer);
        }
        else CancelTabDrag();
        if (dragged) e.Handled = true;
        return dragged;
    }

    private void SetTabDropTarget(TabItem? item)
    {
        if (_dropTarget == item) return;
        _dropTarget?.Classes.Remove("booru-tab-drop-target");
        _dropTarget = item;
        _dropTarget?.Classes.Add("booru-tab-drop-target");
    }

    private void CancelTabDrag()
    {
        IPointer? pointer = _tabDrag?.Pointer;
        _tabDrag = null;
        _tabDragging = false;
        _tabDragScroll?.Stop();
        SetTabDropTarget(null);
        if (pointer?.Captured == _tabs) pointer.Capture(null);
    }
}
