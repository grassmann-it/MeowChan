using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;

namespace MeowChan;

// The thread list as a strip above or below the reader (Archive and large reader), following Carbon's Runde 2 layout:
// full-width search field (240 DIP >= 1120, 208 DIP < 1120) + mode/filter/sort/menu tool row on the left;
// calm 18 DIP header bar over the cards (filter summary/Reset or multi-selection left, clickable "Page X of Y · N threads"
// with inline page jump right) and borderless ‹ / › arrows framing N exact integer cards with zero horizontal scrollbar.
public partial class ArchivePage
{
    internal const double ThreadStripHeightMinimum = Config.ArchiveThreadStripHeightMinimum;
    internal const double ThreadStripHeightMaximum = Config.ArchiveThreadStripHeightMaximum;
    internal const double ThreadStripMinimumPageWidth = 720;
    private const double ThreadStripWideBelow = 1120;
    private const double ThreadStripToolsWide = 240;
    private const double ThreadStripToolsNarrow = 208;
    private const double ThreadStripColumnGap = WorkspaceMetrics.Space12;
    private const double ThreadStripArrowWidth = 24;
    private const double ThreadStripArrowGap = 4;
    private const double ThreadStripArrowSlotWidth = ThreadStripArrowWidth + ThreadStripArrowGap;
    private const double ThreadStripHeaderHeight = 18;
    private const double ThreadStripGripHeight = PanelResizeGrip.Gutter;
    private const double ThreadStripReaderMinimum = 240, ThreadStripFilterWidth = 560;
    private const double ThreadStripGap = 8;
    private const long ThreadStripWheelCooldownMs = 140;
    // One target at each display scale for every strip height. A 2:1 original can still fill the tallest slot.
    private const int ThreadStripThumbnail = (int)(2 * (ThreadStripHeightMaximum - 2 * WorkspaceMetrics.Space8));

    private readonly Button _stripPrevious = new() { Name = "ArchiveStripPrevious", Classes = { "strip-edge-arrow" } };
    private readonly Button _stripNext = new() { Name = "ArchiveStripNext", Classes = { "strip-edge-arrow" } };
    private readonly Button _stripSort = new() { Name = "ArchiveStripSort", Classes = { "strip-tool-button" } };
    private readonly Grid _stripToolRow = new()
    {
        Name = "ArchiveStripToolRow",
        ColumnDefinitions = new ColumnDefinitions("Auto,*,32,32"),
        ColumnSpacing = 4,
        IsVisible = false
    };
    private readonly Grid _stripHeader = new()
    {
        Name = "ArchiveStripHeader",
        ColumnDefinitions = new ColumnDefinitions("*,Auto"),
        Height = ThreadStripHeaderHeight,
        VerticalAlignment = VerticalAlignment.Top,
        IsVisible = false
    };
    private readonly Grid _stripHeaderContext = new()
    {
        ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto"),
        ColumnSpacing = WorkspaceMetrics.Space4,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly TextBlock _stripSelectionLabel = new() { Classes = { "strip-header-meta" }, IsVisible = false };
    private readonly TextBlock _stripContextSep = new() { Classes = { "strip-header-sep" }, Text = "·", IsVisible = false };
    private readonly TrimTipTextBlock _stripFilterSummary = new() { Classes = { "strip-header-meta" }, TextTrimming = TextTrimming.CharacterEllipsis, IsVisible = false };
    private readonly TextBlock _stripFilterSep = new() { Classes = { "strip-header-sep" }, Text = "·", IsVisible = false };
    private readonly Button _stripFilterReset = new() { Name = "ArchiveStripFilterReset", Classes = { "strip-filter-reset" }, IsVisible = false };
    private readonly StackPanel _stripHeaderStatus = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = WorkspaceMetrics.Space4,
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(12, 0, 0, 0)
    };
    private readonly Button _stripPageTrigger = new() { Name = "ArchiveStripPageTrigger", Classes = { "strip-page-trigger" }, IsVisible = false };
    private readonly TextBlock _stripPagePrefix = new() { Classes = { "strip-page-word" } };
    private readonly TextBlock _stripPageCurrent = new() { Classes = { "strip-page-num" } };
    private readonly TextBlock _stripPageMiddle = new() { Classes = { "strip-page-word" } };
    private readonly TextBlock _stripPageTotal = new() { Classes = { "strip-page-num" } };
    private readonly TextBlock _stripPageSuffix = new() { Classes = { "strip-page-word" }, IsVisible = false };
    private readonly StackPanel _stripJumpPanel = new()
    {
        Name = "ArchiveStripPageJump",
        Orientation = Orientation.Horizontal,
        Spacing = 4,
        VerticalAlignment = VerticalAlignment.Center,
        IsVisible = false
    };
    private readonly TextBlock _stripJumpPrefix = new() { Classes = { "strip-page-word" } };
    private readonly TextBox _stripPageInput = new() { Name = "ArchiveStripPageInput", Classes = { "strip-inline-page-input", "tnum" }, MaxLength = 8 };
    private readonly TextBlock _stripJumpMiddle = new() { Classes = { "strip-page-word" } };
    private readonly TextBlock _stripJumpTotal = new() { Classes = { "strip-page-num" } };
    private readonly TextBlock _stripJumpSuffix = new() { Classes = { "strip-page-word" }, IsVisible = false };
    private readonly TextBlock _stripPageDot = new() { Classes = { "strip-header-sep" }, Text = "·", IsVisible = false };
    private readonly TextBlock _stripTotal = new() { Name = "ArchiveStripTotal", Classes = { "strip-header-meta" } };
    private readonly TextBlock _stripJumpHint = new() { Classes = { "strip-header-hint" }, Text = "(Enter · Esc)", IsVisible = false };

    private Grid? _sideFilterRow;
    private int _stripPageSize;
    private double _stripCardWidth;
    private long _stripWheelAt;
    private bool _stripJumpEditing;
    private bool _stripPageControlsReady;
    private int _threadStripCardMinWidth = Config.ArchiveThreadStripCardMinWidthDefault;

    internal int ThreadStripCardMinWidthPreference
    {
        get => _threadStripCardMinWidth;
        set
        {
            int next = Math.Clamp(value, Config.ArchiveThreadStripCardMinWidthMinimum, Config.ArchiveThreadStripCardMinWidthMaximum);
            if (_threadStripCardMinWidth == next) return;
            _threadStripCardMinWidth = next;
            if (_threadStripApplied) FitThreadStrip(CurrentStripPaneWidth(), CurrentStripPaneHeight());
        }
    }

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
        // Two columns exist from the start: the strip only changes widths, never the definitions.
        ArchiveListPane.ColumnDefinitions = new ColumnDefinitions("*,0");
        if (ArchiveResultsSurface.Child is Grid results)
        {
            results.RowDefinitions = new RowDefinitions("0,*,Auto");
            results.ColumnDefinitions = new ColumnDefinitions("0,*,0");
            Grid.SetRow(ArchiveThreads, 1);
            Grid.SetColumn(ArchiveThreads, 1);
            Grid.SetRow(ArchiveThreadTable, 1);
            Grid.SetColumn(ArchiveThreadTable, 1);
            Grid.SetRow(ArchiveResultsBar, 2);
            Grid.SetColumn(ArchiveResultsBar, 1);
        }
        ArchiveThreads.ContainerPrepared += (_, e) => UpdateThreadStripContainerMargin(e.Container, e.Index);
        ArchiveThreads.ContainerIndexChanged += (_, e) => UpdateThreadStripContainerMargin(e.Container, e.NewIndex);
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
            if (_threadStripApplied && (e.WidthChanged || e.HeightChanged))
                FitThreadStrip(e.NewSize.Width, e.NewSize.Height);
        };
        ArchiveThreads.AddHandler(PointerWheelChangedEvent, ThreadStripWheel, RoutingStrategies.Tunnel);
        _stripHeader.AddHandler(PointerWheelChangedEvent, ThreadStripWheel, RoutingStrategies.Tunnel);
        _stripPrevious.AddHandler(PointerWheelChangedEvent, ThreadStripWheel, RoutingStrategies.Tunnel);
        _stripNext.AddHandler(PointerWheelChangedEvent, ThreadStripWheel, RoutingStrategies.Tunnel);
        ArchiveListPane.AddHandler(KeyDownEvent, ThreadStripKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, ThreadStripKeyDown, RoutingStrategies.Tunnel);
    }

    private void InitializeThreadStripControls()
    {
        _stripPrevious.Width = ThreadStripArrowWidth;
        _stripPrevious.HorizontalAlignment = HorizontalAlignment.Left;
        _stripPrevious.VerticalAlignment = VerticalAlignment.Stretch;
        _stripPrevious.IsVisible = false;
        _stripNext.Width = ThreadStripArrowWidth;
        _stripNext.HorizontalAlignment = HorizontalAlignment.Right;
        _stripNext.VerticalAlignment = VerticalAlignment.Stretch;
        _stripNext.IsVisible = false;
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

        // Left context over Card 1: multi-selection and/or active filter summary + Reset link.
        Grid.SetColumn(_stripSelectionLabel, 0);
        Grid.SetColumn(_stripContextSep, 1);
        Grid.SetColumn(_stripFilterSummary, 2);
        Grid.SetColumn(_stripFilterSep, 3);
        Grid.SetColumn(_stripFilterReset, 4);
        _stripHeaderContext.Children.Add(_stripSelectionLabel);
        _stripHeaderContext.Children.Add(_stripContextSep);
        _stripHeaderContext.Children.Add(_stripFilterSummary);
        _stripHeaderContext.Children.Add(_stripFilterSep);
        _stripHeaderContext.Children.Add(_stripFilterReset);
        _stripFilterReset.Click += (_, e) => OnResetArchiveFiltersClick(_stripFilterReset, e);

        // Right pagination trigger & inline page jump over Card N.
        _stripPageTrigger.Content = new Border
        {
            Classes = { "strip-page-underline" },
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 0,
                Children = { _stripPagePrefix, _stripPageCurrent, _stripPageMiddle, _stripPageTotal, _stripPageSuffix }
            }
        };
        _stripPageTrigger.Click += (_, _) => OpenStripPageJump();

        _stripJumpPanel.Children.Add(_stripJumpPrefix);
        _stripJumpPanel.Children.Add(_stripPageInput);
        _stripJumpPanel.Children.Add(_stripJumpMiddle);
        _stripJumpPanel.Children.Add(_stripJumpTotal);
        _stripJumpPanel.Children.Add(_stripJumpSuffix);

        _stripPageInput.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (TextComposition.IsComposing(_stripPageInput)) return;
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                CommitStripPageJump();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CloseStripPageJump(restoreFocus: true);
            }
        }, RoutingStrategies.Tunnel);
        _stripPageInput.LostFocus += (_, _) =>
        {
            if (_stripJumpEditing) CloseStripPageJump(restoreFocus: false);
        };

        _stripHeaderStatus.Children.Add(_stripPageTrigger);
        _stripHeaderStatus.Children.Add(_stripJumpPanel);
        _stripHeaderStatus.Children.Add(_stripPageDot);
        _stripHeaderStatus.Children.Add(_stripTotal);
        _stripHeaderStatus.Children.Add(_stripJumpHint);

        Grid.SetColumn(_stripHeaderContext, 0);
        Grid.SetColumn(_stripHeaderStatus, 1);
        _stripHeader.Children.Add(_stripHeaderContext);
        _stripHeader.Children.Add(_stripHeaderStatus);

        if (ArchiveResultsSurface.Child is Grid results)
        {
            Grid.SetRow(_stripHeader, 0);
            Grid.SetColumn(_stripHeader, 1);
            Grid.SetRow(_stripPrevious, 1);
            Grid.SetColumn(_stripPrevious, 0);
            Grid.SetRow(_stripNext, 1);
            Grid.SetColumn(_stripNext, 2);
            results.Children.Add(_stripHeader);
            results.Children.Add(_stripPrevious);
            results.Children.Add(_stripNext);
        }

        _sideFilterRow = ArchiveFilters.Parent as Grid;
        Grid.SetRow(_stripToolRow, 1);
        ArchiveThreadListHeader.Children.Add(_stripToolRow);

        _stripSort.Click += (_, _) =>
        {
            ContextMenu menu = new();
            for (int i = 0; i < ArchiveSort.ItemCount; i++)
            {
                int index = i;
                MenuItem item = new()
                {
                    Header = ArchiveSort.Items[i],
                    ToggleType = MenuItemToggleType.Radio,
                    IsChecked = ArchiveSort.SelectedIndex == i
                };
                item.Click += (_, _) =>
                {
                    ArchiveSort.SelectedIndex = index;
                    OnFilterApplyClick(item, new RoutedEventArgs(MenuItem.ClickEvent));
                };
                menu.Items.Add(item);
            }
            _stripSort.ContextMenu = menu;
            menu.Closed += (_, _) => _stripSort.ContextMenu = null;
            menu.Open(_stripSort);
        };
        _stripPageControlsReady = true;
        LocalizeThreadStripControls();
    }

    internal static (string Prefix, string Middle, string Suffix) ParsePageOfTemplate(string template)
    {
        if (string.IsNullOrEmpty(template)) return ("Page ", " of ", string.Empty);
        int first = template.IndexOf("{0}", StringComparison.Ordinal);
        int second = template.IndexOf("{1}", StringComparison.Ordinal);
        if (first < 0 || second < 0 || second < first)
            return (string.Empty, " / ", string.Empty);
        return (template[..first], template[(first + 3)..second], template[(second + 3)..]);
    }

    private void OpenStripPageJump()
    {
        if (!_threadStripApplied || _busy || !_listLoaded) return;
        int pages = Math.Max(1, ResultsPageCount(_listTotal, _archivePageSize));
        if (pages <= 1) return;
        int page = Math.Clamp(_listOffset / _archivePageSize + 1, 1, pages);
        _stripJumpEditing = true;
        _stripPageInput.Text = page.ToString(CultureInfo.InvariantCulture);
        UpdateStripPager(CanRead && !_busy);
        Dispatcher.UIThread.Post(() =>
        {
            if (!_ended && _stripJumpEditing && _stripPageInput.IsEffectivelyVisible)
            {
                _stripPageInput.Focus();
                _stripPageInput.SelectAll();
            }
        }, DispatcherPriority.Input);
    }

    private void CommitStripPageJump()
    {
        int pages = Math.Max(1, ResultsPageCount(_listTotal, _archivePageSize));
        string raw = (_stripPageInput.Text ?? string.Empty).Trim();
        if (int.TryParse(raw, NumberStyles.Integer | NumberStyles.AllowThousands, Texts.Culture, out int page)
            || int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out page))
        {
            int target = Math.Clamp(page, 1, pages);
            CloseStripPageJump(restoreFocus: true);
            OpenActions.Start(() => NavigateResultsPage(target), "archive.pageAction");
            return;
        }
        _stripPageInput.SelectAll();
    }

    private void CloseStripPageJump(bool restoreFocus)
    {
        if (!_stripJumpEditing) return;
        _stripJumpEditing = false;
        UpdateStripPager(CanRead && !_busy);
        if (restoreFocus && _stripPageTrigger.IsEffectivelyVisible)
            _stripPageTrigger.Focus();
    }

    private bool DismissThreadStripFlyout()
    {
        if (!_threadStripApplied) return false;
        if (ArchiveSearchScope.OpenMenu is { IsOpen: true } scope) { scope.Close(); return true; }
        if (_stripSort.ContextMenu is { IsOpen: true } sort) { sort.Close(); return true; }
        if (_stripJumpEditing) { CloseStripPageJump(restoreFocus: true); return true; }
        return false;
    }

    private void StepStripPage(int delta)
    {
        int pages = Math.Max(1, ResultsPageCount(_listTotal, _archivePageSize));
        int page = Math.Clamp(_listOffset / _archivePageSize + 1, 1, pages);
        OpenActions.Start(() => NavigateResultsPage(Math.Clamp(page + delta, 1, pages)), "archive.pageAction");
    }

    private void ThreadStripWheel(object? sender, PointerWheelEventArgs e)
    {
        if (!_threadStripApplied || _busy) return;
        double delta = Math.Abs(e.Delta.Y) >= Math.Abs(e.Delta.X) ? e.Delta.Y : e.Delta.X;
        if (delta == 0) return;
        e.Handled = true;
        long now = Environment.TickCount64;
        if (now - _stripWheelAt < ThreadStripWheelCooldownMs) return;
        _stripWheelAt = now;
        StepStripPage(-Math.Sign(delta));
    }

    private void ThreadStripKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_threadStripApplied || e.Handled || _busy || ShortcutService.IsCapturing) return;
        bool inCards = ArchiveThreads.IsKeyboardFocusWithin;
        bool inStrip = ArchiveListPane.IsKeyboardFocusWithin;
        bool cmd = e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta;
        int direction = e.Key is Key.PageUp or Key.Left ? -1 : 1;
        if (cmd && e.Key == Key.G && inStrip)
            OpenStripPageJump();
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

    internal static double ThreadStripToolsWidth(double paneWidth) =>
        paneWidth >= ThreadStripWideBelow - 2 * WorkspaceMetrics.Space12 ? ThreadStripToolsWide : ThreadStripToolsNarrow;

    internal static (int Count, double CardWidth) ThreadStripMetrics(double width, int minimum)
    {
        double toolsWidth = ThreadStripToolsWidth(width);
        double cardSpace = Math.Max(0, width - toolsWidth - ThreadStripColumnGap - 2 * ThreadStripArrowSlotWidth);
        int count = Math.Max(1, (int)Math.Floor((cardSpace + ThreadStripGap) / (minimum + ThreadStripGap)));
        double cardWidth = count > 0 ? Math.Max(0, (cardSpace - (count - 1) * ThreadStripGap) / count) : 0;
        return (count, cardWidth);
    }

    private double CurrentStripPaneWidth()
    {
        if (ArchiveListPane.Bounds.Width > 0) return ArchiveListPane.Bounds.Width;
        if (_threadStripHost is { Bounds.Width: > 0 } host)
            return Math.Max(0, host.Bounds.Width - (_largeReader ? ArchiveRoot.Margin.Left + ArchiveRoot.Margin.Right : 0));
        return Math.Max(0, ThreadListViewportWidth - 2 * WorkspaceMetrics.Space12);
    }

    private double CurrentStripPaneHeight()
    {
        if (ArchiveListPane.Bounds.Height > 0) return ArchiveListPane.Bounds.Height;
        return Config.NormalizeArchiveThreadStripHeight(ArchiveThreadStripHeightPreference);
    }

    private void FitThreadStrip(double width, double height = 0)
    {
        if (width <= 0) return;
        double stripHeight = height > 0 ? height : Config.NormalizeArchiveThreadStripHeight(ArchiveThreadStripHeightPreference);
        double toolsWidth = ThreadStripToolsWidth(width);
        bool narrowTools = toolsWidth < ThreadStripToolsWide;
        bool compactHeight = stripHeight < 96;
        double controlHeight = compactHeight ? 28 : 32;
        double toolRowGap = compactHeight ? 4 : 8;
        double topInset = stripHeight >= 104 ? 5 : 2;
        double headGap = stripHeight >= 104 ? 3 : 2;
        double bottomInset = stripHeight >= 104 ? 6 : 2;
        double bandTop = topInset + ThreadStripHeaderHeight + headGap;

        ArchiveListPane.ColumnDefinitions[0].Width = new GridLength(toolsWidth);
        ArchiveSearchPanelScroll.Margin = new Thickness(0, bandTop, 0, bottomInset);
        ArchiveSearchRow.Height = controlHeight;
        foreach (SearchBox box in new[] { ArchiveSearchText, ArchiveFilenameQuery, ArchiveHashQuery })
            box.Height = controlHeight;

        _stripToolRow.Height = controlHeight;
        _stripToolRow.Margin = new Thickness(0, toolRowGap, 0, 0);
        _stripToolRow.ColumnDefinitions[2].Width = new GridLength(controlHeight);
        _stripToolRow.ColumnDefinitions[3].Width = new GridLength(controlHeight);
        _stripSort.Width = _stripSort.Height = controlHeight;
        ArchivePageMenu.Width = ArchivePageMenu.Height = controlHeight;
        ArchiveSearchScope.Height = controlHeight;
        ArchiveSearchScope.Classes.Set("strip-scope-narrow", narrowTools);
        ArchiveFilters.Height = controlHeight;

        ArchiveFilters.LabelVisible = false;

        ArchiveResultsSurface.Margin = new Thickness(0, topInset, 0, bottomInset);
        if (ArchiveResultsSurface.Child is Grid results)
            results.RowDefinitions[0].Height = new GridLength(ThreadStripHeaderHeight + headGap);

        var (count, cardWidth) = ThreadStripMetrics(width, _threadStripCardMinWidth);
        bool pageChanged = count != _stripPageSize;
        _stripPageSize = count;
        if (cardWidth > 0 && Math.Abs(_stripCardWidth - cardWidth) > 0.1)
        {
            _stripCardWidth = cardWidth;
            foreach (ThreadStripCard card in ArchiveThreads.GetVisualDescendants().OfType<ThreadStripCard>())
                card.Width = cardWidth;
        }
        if (pageChanged) QueueThreadStripPageResize();
        LocalizeThreadStripControls();
    }

    private bool _stripResizePending;
    private bool _stripResizeDeferred;
    private int _threadListReveals;

    private void QueueThreadStripPageResize()
    {
        if (_stripResizePending) return;
        _stripResizePending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _stripResizePending = false;
            if (_ended || !CanRead || !_listLoaded || _appliedSearch == null || IsFilenameSearchOpen) return;
            // Reparenting the strip queues a resize even when it returns to the
            // same width. Loading the old query here would cancel the jump.
            if (_threadListReveals > 0) { _stripResizeDeferred = true; return; }
            if (_busy || _runningList != null) return; // LoadListAsync already realigns a resized page.
            int aligned = AlignListOffset(CurrentListAnchorOffset(), _listTotal, _archivePageSize);
            int expected = Math.Min(_archivePageSize, Math.Max(0, _listTotal - aligned));
            if (!_archiveListProvisional && aligned == _listOffset && ArchiveThreads.ItemCount == expected) return;
            OpenActions.Start(() => LoadListAsync(new ListLoad(_appliedSearch, aligned, _appliedWork, ReloadShownThread: false),
                preserveReader: _largeReader),
                "archive.reader.reload-list");
        }, DispatcherPriority.Background);
    }

    private void LocalizeThreadStripControls()
    {
        if (!_stripPageControlsReady) return;
        if (_threadStripGrip is { } grip)
            grip.SetText(Texts.T("archive.threadList.resize"), Texts.T("archive.threadList.resize"));
        SetStripArrow(_stripPrevious, WorkspaceIcons.ChevronLeft, Texts.T("archive.previous"));
        SetStripArrow(_stripNext, WorkspaceIcons.ChevronRight, Texts.T("archive.next"));
        IconButtons.Apply(_stripSort, "sliders", Texts.T("archive.strip.sort"));
        string jumpTip = Texts.T("archive.strip.jump") + " (" + ShortcutGesture.Parse("Primary+G").Display(EffectiveShortcutBindings.CurrentPlatform) + ")";
        AutomationProperties.SetName(_stripPageTrigger, Texts.T("archive.strip.jump"));
        ToolTip.SetTip(_stripPageTrigger, jumpTip);
        AutomationProperties.SetName(_stripPageInput, Texts.T("archive.strip.jump"));
        _stripFilterReset.Content = Texts.T("archive.strip.filteredReset");
        ToolTip.SetTip(_stripFilterReset, Texts.T("media.filter.resetAllHint"));
        AutomationProperties.SetName(_stripFilterReset, Texts.T("media.filter.resetAllHint"));
        UpdateStripHeaderContext();
        UpdateStripPager(CanRead && !_busy);

        static void SetStripArrow(Button arrow, string glyphKey, string label)
        {
            if (WorkspaceIcons.KeyOf(arrow.Content) != glyphKey)
                arrow.Content = WorkspaceIcons.Create(glyphKey);
            AutomationProperties.SetName(arrow, label);
            ToolTip.SetTip(arrow, label);
        }
    }

    private void UpdateStripHeaderContext()
    {
        if (!_stripPageControlsReady) return;
        int selectedCount = _archiveSelectionIds.Count;
        bool hasSelection = selectedCount > 1;
        _stripSelectionLabel.IsVisible = hasSelection;
        _stripSelectionLabel.Text = hasSelection ? Texts.T("archive.selectionCount", selectedCount) : string.Empty;

        string? filterSummary = BuildStripFilterSummary();
        bool hasFilters = !string.IsNullOrEmpty(filterSummary);
        _stripContextSep.IsVisible = hasSelection && hasFilters;
        _stripFilterSummary.IsVisible = hasFilters;
        _stripFilterSummary.Text = hasFilters ? Texts.T("archive.strip.filtered", filterSummary!) : string.Empty;
        ToolTip.SetTip(_stripFilterSummary, hasFilters ? _stripFilterSummary.Text : null);
        _stripFilterSep.IsVisible = hasFilters;
        _stripFilterReset.IsVisible = hasFilters;

        bool customSort = _appliedSearch != null && _appliedSearch.Spec.Sort != DefaultSortFor(_appliedSearch.Spec.Text);
        _stripSort.Classes.Set("strip-sort-active", customSort);
    }

    private string? BuildStripFilterSummary()
    {
        if (_appliedSearch == null) return null;
        ArchiveSearchSpec spec = _appliedSearch.Spec;
        List<string> parts = new();
        if (!string.IsNullOrWhiteSpace(spec.Text)) parts.Add(spec.Text);
        foreach (string source in spec.Sources) parts.Add(source);
        foreach (ArchiveBoardConstraint board in spec.Boards) parts.Add(BoardLabel(board));
        foreach (ThreadSourceState state in spec.SourceStates) parts.Add(StateLabel(state));
        if (spec.CaptureEnabled.HasValue)
            parts.Add(Texts.T(spec.CaptureEnabled.Value ? "archive.captureEnabled" : "archive.captureDisabled"));
        if (spec.HasPosts.HasValue)
            parts.Add(Texts.T(spec.HasPosts.Value ? "archive.withPosts" : "archive.withoutPosts"));
        if (spec.WorkFilter != MeowChan.Archive.ArchiveWorkFilter.All)
            parts.Add(Texts.T(new[] { "gallery.allWork", "gallery.watching", "gallery.followup", "gallery.intervention", "gallery.completed", "gallery.stopped" }[WorkIndex(spec.WorkFilter)]));
        if (spec.Scope != MeowChan.Archive.ArchiveSearchScope.AllPosts)
            parts.Add(TextScopeLabel(spec.Scope));
        if (spec.DateRange is { } date)
            parts.Add(Texts.T("archive.dateChip", TimestampText.Date(date.StartDate) ?? "…", TimestampText.Date(date.EndDate) ?? "…", date.TimeZoneId));
        if (spec.Tags is { } ownTags)
        {
            string Name(Guid id) => TagFilterName(id) ?? Texts.T("tags.filter.deleted");
            foreach (Guid id in ownTags.Include) parts.Add(Texts.T("tags.filter.includeChip", Name(id)));
            foreach (Guid id in ownTags.Exclude) parts.Add(Texts.T("tags.filter.excludeChip", Name(id)));
            if (ownTags.Match == ArchiveTagMatch.Any) parts.Add(Texts.T("tags.filter.anyChip"));
        }
        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private void UpdateStripPager(bool ready)
    {
        if (!_stripPageControlsReady) return;
        bool active = _threadStripApplied && _listLoaded;
        int pages = Math.Max(1, ResultsPageCount(_listTotal, _archivePageSize));
        int page = Math.Clamp(_listOffset / _archivePageSize + 1, 1, pages);
        bool multiPage = active && pages > 1;
        if (!multiPage) _stripJumpEditing = false;

        _stripHeader.IsVisible = _threadStripApplied;
        _stripHeaderStatus.IsVisible = active;
        _stripPrevious.IsVisible = _stripNext.IsVisible = _threadStripApplied;

        ConfigureArrow(_stripPrevious, visible: multiPage, enabled: ready && page > 1);
        ConfigureArrow(_stripNext, visible: multiPage, enabled: ready && page < pages);

        var (prefix, middle, suffix) = ParsePageOfTemplate(Texts.T("archive.strip.pageOf"));
        string pageText = page.ToString("N0", Texts.Culture);
        string pagesText = pages.ToString("N0", Texts.Culture);

        _stripPagePrefix.Text = prefix;
        _stripPagePrefix.IsVisible = !string.IsNullOrEmpty(prefix);
        _stripPageCurrent.Text = pageText;
        _stripPageMiddle.Text = middle;
        _stripPageTotal.Text = pagesText;
        _stripPageSuffix.Text = suffix;
        _stripPageSuffix.IsVisible = !string.IsNullOrEmpty(suffix);

        string trimmedPrefix = prefix.Trim();
        string trimmedMiddle = middle.Trim();
        string trimmedSuffix = suffix.Trim();
        _stripJumpPrefix.Text = trimmedPrefix;
        _stripJumpPrefix.IsVisible = !string.IsNullOrEmpty(trimmedPrefix);
        _stripJumpMiddle.Text = trimmedMiddle;
        _stripJumpMiddle.IsVisible = !string.IsNullOrEmpty(trimmedMiddle);
        _stripJumpTotal.Text = pagesText;
        _stripJumpSuffix.Text = trimmedSuffix;
        _stripJumpSuffix.IsVisible = !string.IsNullOrEmpty(trimmedSuffix);

        _stripPageTrigger.IsVisible = multiPage && !_stripJumpEditing;
        _stripPageTrigger.IsEnabled = ready && multiPage;
        _stripJumpPanel.IsVisible = multiPage && _stripJumpEditing;
        _stripPageDot.IsVisible = multiPage;
        _stripJumpHint.IsVisible = multiPage && _stripJumpEditing;
        _stripTotal.Text = Texts.T("archive.strip.total", _listTotal);

        static void ConfigureArrow(Button arrow, bool visible, bool enabled)
        {
            arrow.IsEnabled = visible && enabled;
            arrow.IsHitTestVisible = visible;
            arrow.Focusable = visible;
            arrow.IsTabStop = visible;
            if (!visible) arrow.Opacity = 0;
            else arrow.ClearValue(OpacityProperty);
        }
    }

    private void CommitThreadStripHeight()
    {
        if (!_threadStripApplied || _threadStripHost is not { } host || ArchiveListPane.Parent != host) return;
        int row = Grid.GetRow(ArchiveListPane);
        if (row < 0 || row >= host.RowDefinitions.Count) return;
        double bottomInset = _largeReader && !IsThreadListStripAtTop ? ArchiveRoot.Margin.Bottom : 0;
        double height = host.RowDefinitions[row].ActualHeight - bottomInset;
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
        double bottomInset = _largeReader && !atTop ? ArchiveRoot.Margin.Bottom : 0;
        double height = Config.NormalizeArchiveThreadStripHeight(ArchiveThreadStripHeightPreference) + bottomInset;
        double reader = host.Bounds.Height > 0
            ? Math.Min(ThreadStripReaderMinimum, Math.Max(0, host.Bounds.Height - height - ThreadStripGripHeight))
            : ThreadStripReaderMinimum;
        // The strip's limits move with it when it changes edge.
        foreach (RowDefinition track in host.RowDefinitions) track.MaxHeight = double.PositiveInfinity;
        HorizontalDockRows tracks = HorizontalDockRows.Apply(host.RowDefinitions, 0, atTop, height, reader);
        host.RowDefinitions[tracks.Grip].Height = new GridLength(ThreadStripGripHeight);
        host.RowDefinitions[tracks.Dock].MinHeight = ThreadStripHeightMinimum + bottomInset;
        host.RowDefinitions[tracks.Dock].MaxHeight = ThreadStripHeightMaximum + bottomInset;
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
        _threadStripHost = host;
        if (!_threadStripApplied) EnterThreadStripLayout();
        else FitThreadStrip(CurrentStripPaneWidth(), CurrentStripPaneHeight());
        _threadStripApplied = true;
        // The chosen card stays in view when the strip appears or the window changes width.
        if (ArchiveThreads.SelectedItem is { } chosen)
            Dispatcher.UIThread.Post(() =>
            {
                if (!_ended && _threadStripApplied && ReferenceEquals(ArchiveThreads.SelectedItem, chosen)) ArchiveThreads.ScrollIntoView(chosen);
            }, DispatcherPriority.Loaded);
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

    // Left: 240/208 DIP full-width search + mode/filter/sort/menu row.
    // Right: 18 DIP quiet header over N cards framed by borderless ‹ / › arrows.
    private void EnterThreadStripLayout()
    {
        ArchiveListPane.RowSpacing = 0;
        ArchiveListPane.ColumnSpacing = ThreadStripColumnGap;
        ArchiveListPane.RowDefinitions[0].Height = GridLength.Star;
        ArchiveListPane.RowDefinitions[1].Height = new GridLength(0);
        ArchiveListPane.ColumnDefinitions[0].Width = new GridLength(ThreadStripToolsWide);
        ArchiveListPane.ColumnDefinitions[1].Width = GridLength.Star;
        ArchiveListPane.ZIndex = 5;

        ArchiveSearchPanelScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        ArchiveSearchPanelScroll.VerticalAlignment = VerticalAlignment.Top;
        ArchiveAppliedFilters.IsVisible = false;
        ArchiveResultActions.IsVisible = false;
        SyncSearchPanelGaps();

        foreach (SearchBox box in new[] { ArchiveSearchText, ArchiveFilenameQuery, ArchiveHashQuery })
            box.Classes.Add("strip-search-box");

        _threadStripApplied = true;
        UpdateUnifiedSearch();
        UpdateThreadStripSearchPlaceholders(inStrip: true);
        AttachStripToolRow();

        Grid.SetRow(ArchiveFilterLayout, 0);
        Grid.SetColumn(ArchiveFilterLayout, 1);
        ArchiveFilterLayout.ClipToBounds = false;
        ArchiveFilterSurface.HorizontalAlignment = HorizontalAlignment.Left;
        ArchiveFilterSurface.MaxWidth = ThreadStripFilterWidth;

        ArchiveResultsSurface.Background = Brushes.Transparent;
        ArchiveResultsSurface.BorderThickness = default;
        if (ArchiveResultsSurface.Child is Grid results)
        {
            results.RowDefinitions[0].Height = new GridLength(ThreadStripHeaderHeight + 3);
            results.RowDefinitions[1].Height = GridLength.Star;
            results.RowDefinitions[2].Height = new GridLength(0);
            results.ColumnDefinitions[0].Width = new GridLength(ThreadStripArrowSlotWidth);
            results.ColumnDefinitions[1].Width = GridLength.Star;
            results.ColumnDefinitions[2].Width = new GridLength(ThreadStripArrowSlotWidth);
        }

        _threadListPanel ??= ArchiveThreads.ItemsPanel;
        if (!ReferenceEquals(ArchiveThreads.ItemTemplate, _threadStripTemplate)) _threadListTemplate = ArchiveThreads.ItemTemplate;
        _threadStripTemplate ??= new FuncDataTemplate<ArchiveThreadRow>((_, _) => CreateThreadStripCard(), supportsRecycling: true);
        ArchiveThreads.ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel { Orientation = Orientation.Horizontal });
        ArchiveThreads.ItemTemplate = _threadStripTemplate;
        ArchiveThreads.Background = Brushes.Transparent;
        ScrollViewer.SetHorizontalScrollBarVisibility(ArchiveThreads, ScrollBarVisibility.Hidden);
        ScrollViewer.SetVerticalScrollBarVisibility(ArchiveThreads, ScrollBarVisibility.Disabled);
        ArchiveThreads.Classes.Add("thread-strip");
        RefreshThreadStripContainerMargins();

        FitThreadStrip(CurrentStripPaneWidth(), CurrentStripPaneHeight());
        UpdateArchiveFilterToggle();
        UpdateStripHeaderContext();
        UpdateSearchActions(CanRead && !_busy);
    }

    private void ExitThreadStripLayout()
    {
        CloseStripPageJump(restoreFocus: false);
        _threadStripApplied = false;
        DetachStripToolRow();

        foreach (SearchBox box in new[] { ArchiveSearchText, ArchiveFilenameQuery, ArchiveHashQuery })
        {
            box.Classes.Remove("strip-search-box");
            box.ClearValue(HeightProperty);
        }
        ArchiveSearchRow.ClearValue(HeightProperty);
        ArchiveSearchRow.ColumnSpacing = WorkspaceMetrics.Space8;

        ArchiveSearchPanelScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        ArchiveSearchPanelScroll.ClearValue(VerticalAlignmentProperty);
        ArchiveSearchPanelScroll.ClearValue(MarginProperty);
        ArchiveAppliedFilters.IsVisible = true;
        SyncSearchPanelGaps();

        UpdateUnifiedSearch();
        UpdateThreadStripSearchPlaceholders(inStrip: false);

        ArchiveListPane.ClearValue(MarginProperty);
        ArchiveListPane.RowSpacing = _threadListRowSpacing;
        ArchiveListPane.ColumnSpacing = 0;
        ArchiveListPane.RowDefinitions[0].Height = GridLength.Auto;
        ArchiveListPane.RowDefinitions[1].Height = GridLength.Star;
        ArchiveListPane.ColumnDefinitions[0].Width = GridLength.Star;
        ArchiveListPane.ColumnDefinitions[1].Width = new GridLength(0);
        ArchiveListPane.ClearValue(ZIndexProperty);

        Grid.SetRow(ArchiveFilterLayout, 1);
        Grid.SetColumn(ArchiveFilterLayout, 0);
        ArchiveFilterLayout.ClipToBounds = true;
        ArchiveFilterLayout.FloatingHeight = 0;
        ArchiveFilterSurface.ClearValue(HorizontalAlignmentProperty);
        ArchiveFilterSurface.ClearValue(MaxWidthProperty);

        ArchiveResultsSurface.ClearValue(Border.BackgroundProperty);
        ArchiveResultsSurface.ClearValue(Border.BorderThicknessProperty);
        ArchiveResultsSurface.ClearValue(MarginProperty);
        _stripHeader.IsVisible = false;
        _stripPrevious.IsVisible = false;
        _stripNext.IsVisible = false;
        if (ArchiveResultsSurface.Child is Grid results)
        {
            results.RowDefinitions[0].Height = new GridLength(0);
            results.RowDefinitions[1].Height = GridLength.Star;
            results.RowDefinitions[2].Height = GridLength.Auto;
            results.ColumnDefinitions[0].Width = new GridLength(0);
            results.ColumnDefinitions[1].Width = GridLength.Star;
            results.ColumnDefinitions[2].Width = new GridLength(0);
        }

        if (_threadListPanel != null) ArchiveThreads.ItemsPanel = _threadListPanel;
        if (_threadListTemplate != null) ArchiveThreads.ItemTemplate = _threadListTemplate;
        ArchiveThreads.ClearValue(BackgroundProperty);
        ScrollViewer.SetHorizontalScrollBarVisibility(ArchiveThreads, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(ArchiveThreads, ScrollBarVisibility.Auto);
        ArchiveThreads.Classes.Remove("thread-strip");
        RefreshThreadStripContainerMargins();

        UpdateArchiveFilterToggle();
        RefreshArchiveResultActions();
        QueueThreadStripPageResize();
        UpdateSearchActions(CanRead && !_busy);
    }

    private void AttachStripToolRow()
    {
        if (_sideFilterRow != null) _sideFilterRow.IsVisible = false;
        _stripToolRow.IsVisible = true;
        ArchiveSearchScope.Standalone = true;
        ArchiveFilters.StripCompactStyle = true;
        ArchivePageMenu.Classes.Add("strip-tool-button");
        ArchivePageMenu.Classes.Remove("bar-flat");
        ArchivePageMenu.Classes.Remove("icon-square");

        PlaceInToolRow(ArchiveSearchScope, 0);
        PlaceInToolRow(ArchiveFilters, 1);
        PlaceInToolRow(_stripSort, 2);
        PlaceInToolRow(ArchivePageMenu, 3);
    }

    private void DetachStripToolRow()
    {
        _stripToolRow.Children.Clear();
        _stripToolRow.IsVisible = false;

        ArchiveSearchScope.Standalone = false;
        ArchiveSearchScope.Classes.Remove("strip-scope-narrow");
        ArchiveSearchScope.ClearValue(HeightProperty);

        ArchiveFilters.StripCompactStyle = false;
        ArchiveFilters.LabelVisible = true;
        ArchiveFilters.ClearValue(HeightProperty);
        ArchiveFilters.ClearValue(WidthProperty);
        ArchiveFilters.ClearValue(MinWidthProperty);
        ArchiveFilters.ClearValue(TemplatedControl.PaddingProperty);

        ArchivePageMenu.Classes.Remove("strip-tool-button");
        if (!ArchivePageMenu.Classes.Contains("bar-flat")) ArchivePageMenu.Classes.Add("bar-flat");
        if (!ArchivePageMenu.Classes.Contains("icon-square")) ArchivePageMenu.Classes.Add("icon-square");
        ArchivePageMenu.ClearValue(WidthProperty);
        ArchivePageMenu.ClearValue(HeightProperty);
        ArchivePageMenu.ClearValue(MinWidthProperty);
        ArchivePageMenu.ClearValue(MinHeightProperty);
        ArchivePageMenu.ClearValue(TemplatedControl.PaddingProperty);

        if (_sideFilterRow != null)
        {
            if (ArchiveFilters.Parent is Panel fp && !ReferenceEquals(fp, _sideFilterRow)) fp.Children.Remove(ArchiveFilters);
            Grid.SetRow(ArchiveFilters, 0);
            Grid.SetColumn(ArchiveFilters, 0);
            if (!_sideFilterRow.Children.Contains(ArchiveFilters)) _sideFilterRow.Children.Insert(0, ArchiveFilters);

            if (ArchivePageMenu.Parent is Panel mp && !ReferenceEquals(mp, _sideFilterRow)) mp.Children.Remove(ArchivePageMenu);
            Grid.SetRow(ArchivePageMenu, 0);
            Grid.SetColumn(ArchivePageMenu, 2);
            if (!_sideFilterRow.Children.Contains(ArchivePageMenu)) _sideFilterRow.Children.Add(ArchivePageMenu);
            _sideFilterRow.IsVisible = true;
        }
    }

    private void PlaceInToolRow(Control control, int column)
    {
        if (control.Parent is Panel parent && !ReferenceEquals(parent, _stripToolRow))
            parent.Children.Remove(control);
        Grid.SetRow(control, 0);
        Grid.SetColumn(control, column);
        if (!_stripToolRow.Children.Contains(control))
            _stripToolRow.Children.Add(control);
    }

    private void PlaceThreadStripSearchButton()
    {
        if (_threadStripApplied)
        {
            SearchArchiveButton.IsVisible = false;
            ArchiveSearchRow.ColumnSpacing = 0;
            return;
        }
        SearchArchiveButton.IsVisible = true;
        ArchiveSearchRow.ColumnSpacing = WorkspaceMetrics.Space8;
    }

    private void UpdateThreadStripSearchPlaceholders(bool inStrip)
    {
        ArchiveSearchText.PlaceholderText = Texts.T(inStrip ? "archive.strip.searchHint" : "archive.searchHint");
        ArchiveFilenameQuery.PlaceholderText = Texts.T("search.scope.filename.placeholder");
        ArchiveHashQuery.PlaceholderText = Texts.T("search.scope.hash.placeholder");
    }

    private void UpdateThreadStripContainerMargin(Control container, int index)
    {
        if (_threadStripApplied)
            container.Margin = index == 0 ? default : new Thickness(ThreadStripGap, 0, 0, 0);
        else
            container.ClearValue(MarginProperty);
    }

    private void RefreshThreadStripContainerMargins()
    {
        foreach (Control container in ArchiveThreads.GetRealizedContainers())
        {
            int index = ArchiveThreads.IndexFromContainer(container);
            UpdateThreadStripContainerMargin(container, index);
        }
    }

    // One flat card: 4:3 thumbnail left (with 20x20 corner heart and centered play circle), title (2 lines, 3 when >= 104 DIP),
    // bottom-aligned source/board · ID and captured posts count, plus a 1 DIP full-card accent selection contour.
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
        ArchiveThreadFavoriteButton favorite = new()
        {
            Classes = { "thread-strip-fav" },
            Width = 20,
            Height = 20,
            MinWidth = 20,
            MinHeight = 20,
            Padding = default,
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(4)
        };
        Panel thumbSlot = new() { ClipToBounds = true, Children = { placeholder, preview, favorite } };

        TextBlock title = new()
        {
            Classes = { "thread-strip-title" },
            [!TextBlock.TextProperty] = new Binding(nameof(ArchiveThreadRow.TitleOrId)),
            [!ToolTip.TipProperty] = new Binding(nameof(ArchiveThreadRow.TitleOrId)),
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Top
        };
        TextBlock identity = new()
        {
            Classes = { "thread-strip-meta" },
            [!TextBlock.TextProperty] = new Binding(nameof(ArchiveThreadRow.Identity)),
            [!ToolTip.TipProperty] = new Binding(nameof(ArchiveThreadRow.Identity)),
            TextTrimming = TextTrimming.LeadingCharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        };
        TrimTipTextBlock status = new()
        {
            Classes = { "thread-strip-meta" },
            [!TextBlock.TextProperty] = new Binding(nameof(ArchiveThreadRow.Status))
        };
        StackPanel meta = new()
        {
            Spacing = 0,
            VerticalAlignment = VerticalAlignment.Bottom,
            Children = { identity, status }
        };
        Grid.SetRow(title, 0);
        Grid.SetRow(meta, 1);
        Grid body = new()
        {
            RowDefinitions = new RowDefinitions("*,Auto"),
            Margin = new Thickness(8, 4),
            Children = { title, meta }
        };
        Grid.SetColumn(body, 1);

        Grid layout = new()
        {
            ColumnDefinitions = new ColumnDefinitions("96,*"),
            Children = { thumbSlot, body }
        };
        Border contour = new() { Classes = { "thread-strip-card-contour" } };
        Panel layers = new() { Children = { layout, contour } };
        return new ThreadStripCard(layout, title)
        {
            Name = "ArchiveThreadStripCard",
            Classes = { "thread-strip-card" },
            Width = _stripCardWidth > 0 ? _stripCardWidth : _threadStripCardMinWidth,
            Child = layers
        };
    }

    private sealed class ThreadStripCard(Grid layout, TextBlock title) : Border
    {
        protected override Type StyleKeyOverride => typeof(Border);

        protected override Size MeasureOverride(Size availableSize)
        {
            double height = double.IsFinite(availableSize.Height) && availableSize.Height > 0
                ? availableSize.Height : Config.ArchiveThreadStripHeightDefault - 32;
            double width = double.IsFinite(Width) && Width > 0
                ? Width : Config.ArchiveThreadStripCardMinWidthDefault;
            double thumbWidth = Math.Round(Math.Min(height * ArchiveAttachmentView.ThreadStripPreviewAspect, width * 0.42));
            layout.ColumnDefinitions[0].Width = new GridLength(Math.Max(0, thumbWidth));
            int maxLines = height >= 104 ? 3 : 2;
            if (title.MaxLines != maxLines) title.MaxLines = maxLines;
            return base.MeasureOverride(availableSize);
        }
    }
}
