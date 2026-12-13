using System;
using System.Linq;
using System.Globalization;
using Avalonia.Automation;
using Avalonia.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;

namespace MeowChan;

// The thread list as a strip above or below the reader (Archive and large reader). The same list control, rows, selection,
// commands, virtualization and preview privacy as the side list: only its panel, card template and the surrounding tracks change.
// A strip is one row of cards; search and "Filters and sorting" stand in a column at its start, the pager at its end.
public partial class ArchivePage
{
    internal const double ThreadStripHeightMinimum = Config.ArchiveThreadStripHeightMinimum;
    internal const double ThreadStripHeightMaximum = Config.ArchiveThreadStripHeightMaximum;
    internal const double ThreadStripMinimumPageWidth = 720;
    private const double ThreadStripCompactBelow = 1160;
    private const double ThreadStripReaderMinimum = 240, ThreadStripFilterWidth = 560;
    private const double ThreadStripGap = 8;
    // One target at each display scale for every strip height. A 2:1 original can still fill the tallest slot.
    private const int ThreadStripThumbnail = (int)(2 * (ThreadStripHeightMaximum - 2 * WorkspaceMetrics.Space8));
    private const int ThreadStripWheelThreshold = 3;
    private readonly Button _stripPrevious = new(), _stripNext = new(), _stripPage = new(), _stripSearch = new(), _stripSort = new();
    private readonly TextBlock _stripTotal = new() { Classes = { "workspace-meta", "tnum" }, TextAlignment = TextAlignment.Right };
    private readonly TextBlock _stripRange = new() { Classes = { "workspace-meta", "tnum" }, TextAlignment = TextAlignment.Right };
    private StackPanel? _stripPager;
    private Grid? _stripFilterRow;
    private readonly Grid _stripCompactTools = new() { ColumnDefinitions = new("32,32"), RowDefinitions = new("32,32"), ColumnSpacing = 4, RowSpacing = 8, IsVisible = false };
    private Flyout? _stripSearchFlyout;
    private SearchBox? _stripSubmitOwner;
    private int _stripPageSize;
    private double _stripCardWidth, _stripWheel;
    private long _stripWheelAt;
    private bool _stripCompact;
    internal int ThreadStripCardMinWidthPreference { get; set; } = Config.ArchiveThreadStripCardMinWidthDefault;

    private ThreadListEdge? _threadListStrip;
    private bool _threadStripApplied;
    private Grid? _threadStripHost;
    private PanelResizeGrip? _threadStripGrip;
    private ITemplate<Panel?>? _threadListPanel;
    private IDataTemplate? _threadListTemplate;
    private IDataTemplate? _threadStripTemplate;
    private double _threadListRowSpacing;

    /// <summary>A strip shows cards, so it is offered for the card list (not the table).</summary>
    private bool ThreadStripOffered => _archiveLayout == "List";
    private bool ThreadStripWanted => _threadListStrip != null && ThreadStripOffered;
    internal bool IsThreadListStrip => _threadStripApplied;
    internal bool IsThreadListStripAtTop => _threadStripApplied && _threadListStrip == ThreadListEdge.Top;
    internal double ArchiveThreadStripHeightPreference { get; set; } = Config.ArchiveThreadStripHeightDefault;

    private void InitializeThreadStrip()
    {
        // Two columns and the results bar's column exist from the start: the strip only changes widths, never the definitions.
        ArchiveListPane.ColumnDefinitions = new ColumnDefinitions("*,0");
        if (ArchiveResultsSurface.Child is Grid results) results.ColumnDefinitions = new ColumnDefinitions("*,0");
        ArchiveThreads.Styles.Add(new Style(s => s.OfType<ListBox>().Class("thread-strip").Descendant().OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Stretch),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(0)),
                new Setter(MarginProperty, new Thickness(0))
            }
        });
        _threadListRowSpacing = ArchiveListPane.RowSpacing;
        PanelResizeGrip grip = _threadStripGrip = new PanelResizeGrip
        {
            Name = "ArchiveThreadStripGrip", Orientation = Orientation.Horizontal, ResizeDirection = GridResizeDirection.Rows,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext, DrawHandleOnly = true, Background = Brushes.Transparent,
            KeyboardIncrement = PanelResizeGrip.KeyboardStep, IsVisible = false
        };
        grip.SetText(Texts.T("archive.threadList.resize"), Texts.T("archive.threadList.resize"));
        grip.DragCompleted += (_, _) => CommitThreadStripHeight();
        // Loading swaps the list's template (index preview, live rows). In the strip the cards stay; the wished list template
        // is kept for the way back to the side.
        ArchiveThreads.PropertyChanged += (_, change) =>
        {
            if (change.Property != ItemsControl.ItemTemplateProperty || !_threadStripApplied
                || ReferenceEquals(change.NewValue, _threadStripTemplate)) return;
            _threadListTemplate = change.NewValue as IDataTemplate;
            ArchiveThreads.ItemTemplate = _threadStripTemplate;
        };
        grip.KeyUp += (_, _) => CommitThreadStripHeight();
        InitializeThreadStripControls();
        ArchiveListPane.SizeChanged += (_, e) =>
        {
            if (_threadStripApplied && e.WidthChanged) FitThreadStrip(e.NewSize.Width);
        };
        ArchiveThreads.AddHandler(PointerWheelChangedEvent, ThreadStripWheel, RoutingStrategies.Tunnel);
        ArchiveResultsFooter.AddHandler(PointerWheelChangedEvent, ThreadStripWheel, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, ThreadStripKeyDown, RoutingStrategies.Tunnel);
    }

    private void InitializeThreadStripControls()
    {
        Grid pageButtons = new() { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 2,
            Children = { _stripPrevious, _stripPage, _stripNext } };
        Grid.SetColumn(_stripPage, 1);
        Grid.SetColumn(_stripNext, 2);
        _stripPage.MinWidth = 52;
        _stripPage.Height = 32;
        _stripPage.Padding = new Thickness(4, 0);
        _stripPage.Classes.Add("tnum");
        _stripPage.Flyout = CreateThreadPageJump();
        foreach (Button button in new[] { _stripPrevious, _stripNext })
        {
            button.Width = 22;
            button.MinWidth = 0;
            button.Height = 32;
        }
        WireArrow(_stripPrevious, -1);
        WireArrow(_stripNext, 1);
        void WireArrow(Button button, int direction)
        {
            bool shift = false;
            button.AddHandler(PointerPressedEvent, (_, e) => shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift), RoutingStrategies.Tunnel);
            button.AddHandler(KeyDownEvent, (_, e) => shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift), RoutingStrategies.Tunnel);
            button.Click += (_, _) =>
            {
                StepStripPage(direction * (shift ? 5 : 1));
                shift = false;
            };
        }
        _stripPager = new StackPanel { IsVisible = false, Spacing = WorkspaceMetrics.Space4,
            Children = { pageButtons, _stripTotal, _stripRange } };
        ArchiveResultsFooter.Children.Insert(0, _stripPager);

        if (ArchiveFilters.Parent is Grid filterRow)
        {
            filterRow.ColumnSpacing = 4;
            _stripFilterRow = filterRow;
            filterRow.ColumnDefinitions.Insert(1, new ColumnDefinition(GridLength.Auto));
            Grid.SetColumn(ArchiveListLoadingStatus, 2);
            Grid.SetColumn(ArchivePageMenu, 3);
            Grid.SetColumn(_stripSort, 1);
            filterRow.Children.Add(_stripSort);
        }
        _stripSort.IsVisible = false;
        _stripSort.Click += (_, _) =>
        {
            ContextMenu menu = new();
            for (int i = 0; i < ArchiveSort.ItemCount; i++)
            {
                int index = i;
                MenuItem item = new() { Header = ArchiveSort.Items[i], ToggleType = MenuItemToggleType.Radio,
                    IsChecked = ArchiveSort.SelectedIndex == i };
                item.Click += (_, _) =>
                {
                    ArchiveSort.SelectedIndex = index;
                    OnFilterApplyClick(item, new RoutedEventArgs(MenuItem.ClickEvent));
                };
                menu.Items.Add(item);
            }
            menu.Open(_stripSort);
        };
        _stripSearch.IsVisible = false;
        _stripSearchFlyout = new Flyout { Placement = PlacementMode.TopEdgeAlignedLeft };
        _stripSearch.Flyout = _stripSearchFlyout;
        _stripSearchFlyout.Opened += (_, _) => ArchiveScopedBox.Focus();
        ArchiveSearchRow.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!_stripCompact || e.Key != Key.Enter) return;
            Dispatcher.UIThread.Post(() => _stripSearchFlyout.Hide(), DispatcherPriority.Background);
        }, RoutingStrategies.Tunnel);
        SearchArchiveButton.Click += (_, _) =>
        {
            if (_stripCompact) _stripSearchFlyout.Hide();
        };
        if (ArchiveSearchRow.Parent is Grid header)
        {
            header.Children.Add(_stripCompactTools);
            _stripCompactTools.Children.Add(_stripSearch);
        }
        foreach (Button button in new[] { _stripSearch, _stripSort, ArchivePageMenu })
        {
            button.Width = 32;
            button.MinWidth = 0;
            button.Height = 32;
            button.Padding = default;
        }
    }

    private Flyout CreateThreadPageJump()
    {
        TextBox input = new() { MinWidth = 0, Width = 60 };
        TextBlock range = new() { Classes = { "workspace-meta", "tnum" }, VerticalAlignment = VerticalAlignment.Center };
        Button go = new() { Classes = { "primary" } };
        Button first = new() { Content = "1" }, last = new();
        Flyout flyout = new()
        {
            Placement = PlacementMode.TopEdgeAlignedRight,
            Content = new StackPanel { Spacing = WorkspaceMetrics.Space8,
                Children = { range, new StackPanel { Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space4,
                    Children = { input, go, first, last } } } }
        };
        void Navigate(int page)
        {
            flyout.Hide();
            OpenActions.Start(() => NavigateResultsPage(Math.Clamp(page, 1, Math.Max(1, ResultsPageCount(_listTotal, _archivePageSize)))),
                "archive.pageAction");
        }
        void Submit()
        {
            if (int.TryParse(input.Text, NumberStyles.Integer, Texts.Culture, out int page)) Navigate(page);
            else input.SelectAll();
        }
        flyout.Opened += (_, _) =>
        {
            int pages = Math.Max(1, ResultsPageCount(_listTotal, _archivePageSize));
            range.Text = Texts.T("archive.strip.jump") + $" · 1–{pages:N0}";
            go.Content = Texts.T("archive.strip.jump");
            last.Content = pages.ToString(Texts.Culture);
            input.Text = (_listOffset / _archivePageSize + 1).ToString(Texts.Culture);
            AutomationProperties.SetName(input, Texts.T("archive.strip.jump"));
            input.Focus();
            input.SelectAll();
        };
        input.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Submit();
        };
        go.Click += (_, _) => Submit();
        first.Click += (_, _) => Navigate(1);
        last.Click += (_, _) => Navigate(ResultsPageCount(_listTotal, _archivePageSize));
        return flyout;
    }

    private void StepStripPage(int delta)
    {
        int page = _listOffset / _archivePageSize + 1;
        OpenActions.Start(() => NavigateResultsPage(Math.Clamp(page + delta, 1, Math.Max(1, ResultsPageCount(_listTotal, _archivePageSize)))),
            "archive.pageAction");
    }

    private void ThreadStripWheel(object? sender, PointerWheelEventArgs e)
    {
        if (!_threadStripApplied || _busy) return;
        double delta = Math.Abs(e.Delta.Y) >= Math.Abs(e.Delta.X) ? e.Delta.Y : e.Delta.X;
        if (delta == 0) return;
        long now = Environment.TickCount64;
        if (now - _stripWheelAt > 600 || _stripWheel != 0 && Math.Sign(_stripWheel) != Math.Sign(delta)) _stripWheel = 0;
        _stripWheelAt = now;
        _stripWheel += delta;
        if (ReferenceEquals(sender, ArchiveResultsFooter) || e.KeyModifiers.HasFlag(KeyModifiers.Alt)
            || e.KeyModifiers.HasFlag(KeyModifiers.Shift) || Math.Abs(_stripWheel) >= ThreadStripWheelThreshold)
        {
            _stripWheel = 0;
            StepStripPage(-Math.Sign(delta));
        }
        e.Handled = true;
    }

    private void ThreadStripKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_threadStripApplied || e.Handled || _busy || ShortcutService.IsCapturing) return;
        bool inCards = ArchiveThreads.IsKeyboardFocusWithin;
        bool cmd = e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta;
        int direction = e.Key is Key.PageUp or Key.Left ? -1 : 1;
        if (cmd && e.Key == Key.G && (inCards || ArchiveResultsFooter.IsKeyboardFocusWithin))
            _stripPage.Flyout!.ShowAt(_stripPage);
        else if (cmd && e.Key == Key.F && _stripCompact && !ReaderOwnsArchiveFind())
            _stripSearchFlyout!.ShowAt(_stripSearch);
        else if (e.Key is Key.PageUp or Key.PageDown && (inCards || e.KeyModifiers == KeyModifiers.Alt))
            StepStripPage(direction);
        else if (inCards && cmd && e.Key is Key.Home or Key.End)
            OpenActions.Start(() => NavigateResultsPage(e.Key == Key.Home ? 1 : ResultsPageCount(_listTotal, _archivePageSize)), "archive.pageAction");
        else if (inCards && e.KeyModifiers == KeyModifiers.None && e.Key is Key.Left or Key.Right
            && ArchiveThreads.SelectedIndex + direction is int next && (next < 0 || next >= ArchiveThreads.ItemCount))
            StepStripPage(direction);
        else return;
        e.Handled = true;
    }

    private bool ReaderOwnsArchiveFind() => ArchiveReaderPane.IsKeyboardFocusWithin;

    internal static (int Count, double CardWidth) ThreadStripMetrics(double width, int minimum)
    {
        bool compact = width < ThreadStripCompactBelow - 24;
        double cardSpace = Math.Max(0, width - (compact ? 68 + 105 : 180 + 109) - 2 * ThreadStripGap);
        // The 960-DIP layout has 747 DIP available, within one DIP of three nominal 244-DIP cards.
        int count = Math.Max(1, (int)Math.Floor((cardSpace + ThreadStripGap + 1) / (minimum + ThreadStripGap)));
        return (count, (cardSpace - (count - 1) * ThreadStripGap) / count);
    }

    private void FitThreadStrip(double width)
    {
        if (width <= 0) return;
        bool compact = width < ThreadStripCompactBelow - 24;
        SetCompactStripTools(compact);
        ArchiveListPane.ColumnDefinitions[0].Width = new GridLength(compact ? 68 : 180);
        ArchiveResultsBar.Width = compact ? 105 : 109;
        ArchiveResultsBar.Padding = new Thickness(4, 2, 0, 2);
        ArchiveFilters.LabelVisible = !compact;
        _stripSort.IsVisible = true;
        // Keep a single list and its existing keyboard, selection and thumbnail behavior.
        var (count, cardWidth) = ThreadStripMetrics(width, ThreadStripCardMinWidthPreference);
        bool pageChanged = count != _stripPageSize;
        _stripPageSize = count;
        if (Math.Abs(_stripCardWidth - cardWidth) > 0.1)
        {
            _stripCardWidth = cardWidth - ThreadStripGap / count;
            foreach (ThreadStripCard card in ArchiveThreads.GetVisualDescendants().OfType<ThreadStripCard>())
                card.Width = cardWidth - ThreadStripGap / count;
        }
        if (pageChanged) QueueThreadStripPageResize();
        LocalizeThreadStripControls();
    }

    private void SetCompactStripTools(bool compact)
    {
        if (_stripCompact == compact || _stripFilterRow is not { } tools) return;
        _stripCompact = compact;
        _stripCompactTools.IsVisible = _stripSearch.IsVisible = compact;
        tools.IsVisible = !compact;
        if (compact)
        {
            ((Grid)ArchiveSearchRow.Parent!).Children.Remove(ArchiveSearchRow);
            ArchiveSearchRow.Width = 260;
            _stripSearchFlyout!.Content = ArchiveSearchRow;
        }
        else
        {
            _stripSearchFlyout!.Hide();
            _stripSearchFlyout.Content = null;
            ArchiveSearchRow.ClearValue(WidthProperty);
            ArchiveThreadListHeader.Children.Insert(0, ArchiveSearchRow);
        }

        Grid host = compact ? _stripCompactTools : tools;
        MoveTool(ArchiveFilters, 0, compact ? 1 : 0);
        MoveTool(_stripSort, compact ? 1 : 0, compact ? 0 : 1);
        MoveTool(ArchivePageMenu, compact ? 1 : 0, compact ? 1 : 3);
        ArchiveFilters.Width = compact ? 32 : double.NaN;
        ArchiveFilters.MinWidth = 0;
        ArchiveFilters.Padding = compact ? default : new Thickness(6, 0);

        void MoveTool(Control button, int row, int column)
        {
            ((Panel)button.Parent!).Children.Remove(button);
            Grid.SetRow(button, row);
            Grid.SetColumn(button, column);
            host.Children.Add(button);
        }
    }

    private bool _stripResizePending;
    private void QueueThreadStripPageResize()
    {
        if (_stripResizePending) return;
        _stripResizePending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _stripResizePending = false;
            if (_busy || _ended || !CanRead || !_listLoaded || _appliedSearch == null || IsFilenameSearchOpen) return;
            int aligned = AlignListOffset(CurrentListAnchorOffset(), _listTotal, _archivePageSize);
            OpenActions.Start(() => LoadListAsync(new ListLoad(_appliedSearch, aligned, _appliedWork, ReloadShownThread: false)),
                "archive.reader.reload-list");
        }, DispatcherPriority.Background);
    }

    private void LocalizeThreadStripControls()
    {
        WorkspaceIcons.MakeSquare(_stripPrevious, WorkspaceIcons.ChevronLeft, Texts.T("archive.previous"));
        WorkspaceIcons.MakeSquare(_stripNext, WorkspaceIcons.ChevronRight, Texts.T("archive.next"));
        IconButtons.Apply(_stripSearch, "search", Texts.T("archive.search"));
        IconButtons.Apply(_stripSort, "sliders", Texts.T("archive.strip.sort"));
        AutomationProperties.SetName(_stripPage, Texts.T("archive.strip.jump"));
        ToolTip.SetTip(_stripPage, Texts.T("archive.strip.jump"));
    }

    private void UpdateStripPager(bool ready)
    {
        if (_stripPager == null) return;
        int pages = Math.Max(1, ResultsPageCount(_listTotal, _archivePageSize));
        int page = Math.Clamp(_listOffset / _archivePageSize + 1, 1, pages);
        _stripPager.IsVisible = _threadStripApplied && _listLoaded;
        _stripPrevious.IsVisible = _stripNext.IsVisible = pages > 1;
        _stripPrevious.IsEnabled = ready && page > 1;
        _stripNext.IsEnabled = ready && page < pages;
        _stripPage.IsEnabled = ready && pages > 1;
        _stripPage.Content = $"{page:N0}/{pages:N0}";
        _stripTotal.Text = _archiveSelectionIds.Count > 1
            ? Texts.T("media.selection.count", _archiveSelectionIds.Count.ToString("N0", Texts.Culture))
            : Texts.T("archive.strip.total", _listTotal);
        _stripRange.Text = Texts.T("archive.itemRange", _listTotal == 0 ? 0 : _listOffset + 1,
            Math.Min(_listTotal, _listOffset + _archivePageSize), _listTotal);
    }

    private void CommitThreadStripHeight()
    {
        if (!_threadStripApplied || _threadStripHost is not { } host || ArchiveListPane.Parent != host) return;
        int row = Grid.GetRow(ArchiveListPane);
        if (row < 0 || row >= host.RowDefinitions.Count) return;
        double height = host.RowDefinitions[row].ActualHeight;
        if (!double.IsFinite(height) || height <= 0) return;
        height = Config.NormalizeArchiveThreadStripHeight(Math.Round(height));
        if (height == ArchiveThreadStripHeightPreference) return;
        ArchiveThreadStripHeightPreference = height;
        UpdateLayoutMode();
        if (SaveReaderMediaSwitches is { } save)
            OpenActions.Start(() => SaveMediaSwitchAsync(save(config => config.ArchiveThreadStripHeight = height, [])),
                "archive.threadList.resize");
    }

    // Lays the list out as a strip in host (true) or takes a strip back to the side layout (false).
    private bool ApplyThreadStrip(Grid host, bool on)
    {
        if (_threadStripApplied && _threadStripHost != null && (!on || !ReferenceEquals(_threadStripHost, host)))
            LeaveThreadStrip(_threadStripHost);
        if (!on || _threadStripGrip is not { } grip) return false;

        bool atTop = _threadListStrip == ThreadListEdge.Top;
        foreach (ColumnDefinition column in host.ColumnDefinitions) { column.MinWidth = 0; column.MaxWidth = double.PositiveInfinity; }
        host.ColumnDefinitions[0].Width = GridLength.Star;
        host.ColumnDefinitions[1].Width = host.ColumnDefinitions[2].Width = new GridLength(0);
        host.ColumnSpacing = 0;
        Grid.SetIsSharedSizeScope(host, false);
        double height = Config.NormalizeArchiveThreadStripHeight(ArchiveThreadStripHeightPreference);
        double reader = host.Bounds.Height > 0
            ? Math.Min(ThreadStripReaderMinimum, Math.Max(0, host.Bounds.Height - height - AdaptiveMediaDockRules.GripHeight))
            : ThreadStripReaderMinimum;
        // The strip's limits move with it when it changes edge.
        foreach (RowDefinition track in host.RowDefinitions) track.MaxHeight = double.PositiveInfinity;
        HorizontalDockRows tracks = HorizontalDockRows.Apply(host.RowDefinitions, 0, atTop, height, reader);
        host.RowDefinitions[tracks.Dock].MinHeight = ThreadStripHeightMinimum;
        host.RowDefinitions[tracks.Dock].MaxHeight = ThreadStripHeightMaximum;
        if (!ReferenceEquals(grip.Parent, host))
        {
            (grip.Parent as Panel)?.Children.Remove(grip);
            host.Children.Add(grip);
        }
        foreach (Control child in host.Children)
        {
            if (child is PanelDragZones || ReferenceEquals(child, ArchiveSplitter)) continue;
            Grid.SetRow(child, ReferenceEquals(child, ArchiveListPane) ? tracks.Dock
                : ReferenceEquals(child, grip) ? tracks.Grip : tracks.Content);
            Grid.SetColumn(child, 0);
            Grid.SetColumnSpan(child, 3);
        }
        Grid.SetRow(ArchiveSplitter, 0);
        Grid.SetColumn(ArchiveSplitter, 1);
        Grid.SetColumnSpan(ArchiveSplitter, 1);
        grip.IsVisible = !ReaderMedia.SidebarLayoutLocked;
        grip.IsEnabled = !ReaderMedia.SidebarLayoutLocked;
        ArchiveSplitter.IsVisible = false;
        ArchiveListPane.IsVisible = true;
        if (!_threadStripApplied) EnterThreadStripLayout();
        _threadStripApplied = true;
        _threadStripHost = host;
        // The chosen card stays in view when the strip appears or the window changes width.
        if (ArchiveThreads.SelectedItem is { } chosen)
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!_ended && _threadStripApplied && ReferenceEquals(ArchiveThreads.SelectedItem, chosen)) ArchiveThreads.ScrollIntoView(chosen);
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        ArchiveFilterLayout.FloatUp = !atTop;
        ArchiveFilterLayout.FloatingHeight = Math.Max(ThreadStripHeightMinimum,
            Math.Min(FilterSurfaceMaxHeight, (host.Bounds.Height > 0 ? host.Bounds.Height : 800) - 32));
        return true;
    }

    private void LeaveThreadStrip(Grid host)
    {
        // The pane may already have moved to the reader frame: it leaves the strip's span behind as well.
        Grid.SetColumnSpan(ArchiveReaderPane, 1);
        if (host.RowDefinitions.Count > 0) host.RowDefinitions.Clear();
        foreach (Control child in host.Children)
        {
            if (child is PanelDragZones) continue;
            Grid.SetRow(child, 0);
            Grid.SetColumnSpan(child, 1);
        }
        Grid.SetRow(ArchiveSplitter, 0);
        Grid.SetColumn(ArchiveSplitter, 1);
        Grid.SetColumnSpan(ArchiveSplitter, 1);
        if (_threadStripGrip is { } grip) grip.IsVisible = false;
        ExitThreadStripLayout();
        _threadStripApplied = false;
        _threadStripHost = null;
    }

    // Search column at the start, cards in one row, the pager at the end.
    private void EnterThreadStripLayout()
    {
        ArchiveListPane.RowSpacing = 0;
        // The archive page already has a 16-DIP inset. Give the strip the 12-DIP inset of its card layout.
        ArchiveListPane.Margin = new Thickness(-4, 0);
        ArchiveListPane.ColumnSpacing = WorkspaceMetrics.Space8;
        ArchiveListPane.RowDefinitions[0].Height = GridLength.Star;
        ArchiveListPane.RowDefinitions[1].Height = new GridLength(0);
        ArchiveListPane.ColumnDefinitions[0].Width = new GridLength(180);
        ArchiveListPane.ColumnDefinitions[1].Width = GridLength.Star;
        ArchiveListPane.ZIndex = 5;
        ArchiveSearchPanelScroll.VerticalAlignment = VerticalAlignment.Center;
        UpdateThreadStripSearchPlaceholders(inStrip: true);
        Grid.SetRow(ArchiveFilterLayout, 0);
        Grid.SetColumn(ArchiveFilterLayout, 1);
        ArchiveFilterLayout.ClipToBounds = false;
        ArchiveFilterSurface.HorizontalAlignment = HorizontalAlignment.Left;
        ArchiveFilterSurface.MaxWidth = ThreadStripFilterWidth;
        if (ArchiveResultsSurface.Child is Grid results)
        {
            results.ColumnDefinitions[1].Width = GridLength.Auto;
            Grid.SetRow(ArchiveResultsBar, 0);
            Grid.SetColumn(ArchiveResultsBar, 1);
            ArchiveResultsBar.BorderThickness = new Thickness(1, 0, 0, 0);
            ArchiveResultsBar.MaxWidth = 160;
            ArchiveResultsFooter.VerticalAlignment = VerticalAlignment.Center;
        }
        _threadListPanel ??= ArchiveThreads.ItemsPanel;
        if (!ReferenceEquals(ArchiveThreads.ItemTemplate, _threadStripTemplate)) _threadListTemplate = ArchiveThreads.ItemTemplate;
        _threadStripTemplate ??= new FuncDataTemplate<ArchiveThreadRow>((_, _) => CreateThreadStripCard(), supportsRecycling: true);
        ArchiveThreads.ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel { Orientation = Orientation.Horizontal });
        _threadStripApplied = true;
        PlaceThreadStripSearchButton();
        ArchiveThreads.ItemTemplate = _threadStripTemplate;
        ScrollViewer.SetHorizontalScrollBarVisibility(ArchiveThreads, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(ArchiveThreads, ScrollBarVisibility.Disabled);
        ArchiveThreads.Classes.Add("thread-strip");
        FitThreadStrip(_threadStripHost?.Bounds.Width ?? ArchiveListPane.Bounds.Width);
        UpdateSearchActions(CanRead && !_busy);
    }

    private void ExitThreadStripLayout()
    {
        _threadStripApplied = false;
        SetCompactStripTools(false);
        PlaceThreadStripSearchButton();
        ArchiveFilters.ClearValue(WidthProperty);
        ArchiveFilters.ClearValue(MinWidthProperty);
        ArchiveFilters.ClearValue(TemplatedControl.PaddingProperty);
        ArchiveFilters.LabelVisible = true;
        _stripSearch.IsVisible = _stripSort.IsVisible = false;
        ArchiveResultsBar.ClearValue(WidthProperty);
        ArchiveResultsBar.Padding = new Thickness(8, 4);
        ArchiveListPane.ClearValue(MarginProperty);
        ArchiveListPane.RowSpacing = _threadListRowSpacing;
        ArchiveListPane.ColumnSpacing = 0;
        ArchiveListPane.RowDefinitions[0].Height = GridLength.Auto;
        ArchiveListPane.RowDefinitions[1].Height = GridLength.Star;
        ArchiveListPane.ColumnDefinitions[0].Width = GridLength.Star;
        ArchiveListPane.ColumnDefinitions[1].Width = new GridLength(0);
        ArchiveListPane.ClearValue(ZIndexProperty);
        ArchiveSearchPanelScroll.ClearValue(VerticalAlignmentProperty);
        UpdateThreadStripSearchPlaceholders(inStrip: false);
        Grid.SetRow(ArchiveFilterLayout, 1);
        Grid.SetColumn(ArchiveFilterLayout, 0);
        ArchiveFilterLayout.ClipToBounds = true;
        ArchiveFilterLayout.FloatingHeight = 0;
        ArchiveFilterSurface.ClearValue(HorizontalAlignmentProperty);
        ArchiveFilterSurface.ClearValue(MaxWidthProperty);
        if (ArchiveResultsSurface.Child is Grid results)
        {
            results.ColumnDefinitions[1].Width = new GridLength(0);
            Grid.SetRow(ArchiveResultsBar, 1);
            Grid.SetColumn(ArchiveResultsBar, 0);
            ArchiveResultsBar.BorderThickness = new Thickness(0, 1, 0, 0);
            ArchiveResultsBar.ClearValue(MaxWidthProperty);
            ArchiveResultsFooter.ClearValue(VerticalAlignmentProperty);
        }
        if (_threadListPanel != null) ArchiveThreads.ItemsPanel = _threadListPanel;
        _threadStripApplied = false;
        if (_threadListTemplate != null) ArchiveThreads.ItemTemplate = _threadListTemplate;
        ScrollViewer.SetHorizontalScrollBarVisibility(ArchiveThreads, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(ArchiveThreads, ScrollBarVisibility.Auto);
        ArchiveThreads.Classes.Remove("thread-strip");
        QueueThreadStripPageResize();
        UpdateSearchActions(CanRead && !_busy);
    }

    private void PlaceThreadStripSearchButton()
    {
        SearchBox? field = _threadStripApplied ? ArchiveScopedBox : null;
        if (ReferenceEquals(field, _stripSubmitOwner)) return;
        if (_stripSubmitOwner != null) _stripSubmitOwner.SetSubmitButton(null);
        else ArchiveSearchRow.Children.Remove(SearchArchiveButton);
        _stripSubmitOwner = field;
        if (field != null)
        {
            SearchArchiveButton.Width = SearchArchiveButton.Height = 22;
            SearchArchiveButton.MinWidth = SearchArchiveButton.MinHeight = 0;
            SearchArchiveButton.Padding = default;
            field.SetSubmitButton(SearchArchiveButton);
        }
        else
        {
            SearchArchiveButton.ClearValue(WidthProperty);
            SearchArchiveButton.ClearValue(HeightProperty);
            SearchArchiveButton.ClearValue(MinWidthProperty);
            SearchArchiveButton.ClearValue(MinHeightProperty);
            SearchArchiveButton.ClearValue(TemplatedControl.PaddingProperty);
            ArchiveSearchRow.Children.Add(SearchArchiveButton);
        }
    }

    private void UpdateThreadStripSearchPlaceholders(bool inStrip)
    {
        string search = Texts.T("archive.search");
        ArchiveSearchText.PlaceholderText = inStrip ? search : Texts.T("archive.searchHint");
        ArchiveFilenameQuery.PlaceholderText = inStrip ? search : Texts.T("search.scope.filename.placeholder");
        ArchiveHashQuery.PlaceholderText = inStrip ? search : Texts.T("search.scope.hash.placeholder");
    }

    // One card: preview (blurred like the list's when privacy asks for it), title in at most two lines, source and board, posts, ♡.
    private Control CreateThreadStripCard()
    {
        Border placeholder = new()
        {
            [!IsVisibleProperty] = new Binding("!" + nameof(ArchiveThreadRow.HasPreviewAttachment)),
            [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.LoadingPlaceholder"),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.CardEdge"),
            [!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control"),
            BorderThickness = new Thickness(1), IsHitTestVisible = false
        };
        Panel preview = new()
        {
            [!IsVisibleProperty] = new Binding(nameof(ArchiveThreadRow.HasPreviewAttachment)),
            Children =
            {
                new ArchiveAttachmentView(threadStripPreview: true)
                {
                    [!DataContextProperty] = new Binding(nameof(ArchiveThreadRow.PreviewAttachment)),
                    [ArchiveAttachmentView.ThreadListPreviewSizeProperty] = ThreadStripThumbnail
                }
            }
        };
        TextBlock title = new()
        {
            [!TextBlock.TextProperty] = new Binding(nameof(ArchiveThreadRow.TitleOrId)),
            [!ToolTip.TipProperty] = new Binding(nameof(ArchiveThreadRow.TitleOrId)),
            TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeight.SemiBold
        };
        TextBlock identity = new()
        {
            [!TextBlock.TextProperty] = new Binding(nameof(ArchiveThreadRow.Identity)),
            TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, Classes = { "workspace-meta" }
        };
        TrimTipTextBlock status = new() { [!TextBlock.TextProperty] = new Binding(nameof(ArchiveThreadRow.Status)), Classes = { "workspace-meta", "tnum" } };
        StackPanel text = new()
        {
            Spacing = WorkspaceMetrics.Space2, VerticalAlignment = VerticalAlignment.Center, Children = { title, identity, status }
        };
        ArchiveThreadFavoriteButton favorite = new() { VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(4), Width = 22, Height = 22, MinWidth = 22, MinHeight = 22 };
        Grid details = new()
        {
            Margin = new Thickness(6, 0, 4, 0),
            Children = { text }
        };
        Grid.SetColumn(details, 1);
        return new ThreadStripCard
        {
            Name = "ArchiveThreadStripCard", ClipToBounds = true,
            Width = _stripCardWidth > 0 ? _stripCardWidth : Config.ArchiveThreadStripCardMinWidthDefault,
            ColumnDefinitions = new ColumnDefinitions("0,*"),
            Margin = new Thickness(0, 7, ThreadStripGap, 13),
            Children = { placeholder, preview, favorite, details }
        };
    }

    private sealed class ThreadStripCard : Grid
    {
        protected override Size MeasureOverride(Size availableSize)
        {
            double height = double.IsFinite(availableSize.Height)
                ? availableSize.Height : Config.ArchiveThreadStripHeightDefault - 2 * WorkspaceMetrics.Space8;
            ColumnDefinitions[0].Width = new GridLength(Width >= 250 ? Math.Max(96, Math.Min(Width * 0.42, height * 4 / 3)) : 88);
            return base.MeasureOverride(availableSize);
        }
    }
}
