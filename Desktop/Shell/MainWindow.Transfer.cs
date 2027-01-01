using System;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Stats;
using MeowChan.Desktop.Theming;

namespace MeowChan;

public partial class MainWindow
{
    // The header graph and the statistics page share the hub. An open but hidden window collects history only.
    private IoStatsHub? _ioStats;
    private IoStatsSubscription? _ioClaim;
    private CoalescedUiUpdate? _ioUpdate;
    private string? _graphDescription;
    private IoStatsDisplay.HeaderLayout _headerLayout = IoStatsDisplay.ResolveHeaderLayout(null);
    private bool _headerLayoutApplied;
    private bool _headerIcons;
    private HeaderRateTypography _headerRateType;
    private bool _headerTypeRefreshPending;

    /// <summary>The claim this window currently holds on the statistics hub (None while nothing needs samples).</summary>
    internal IoStatsVisibility IoStatsClaim => _ioClaim?.Visibility ?? IoStatsVisibility.None;

    private void StartSpeedSampling()
    {
        Control downloadIcon = CommandBindings.NamedIcon("download", (int)WorkspaceMetrics.IconCompact);
        // The tray shifts the 48 px mask's centroid down by 0.73 source pixels.
        // Correct by the nearest mask pixel so the offset survives 2x rasterization.
        downloadIcon.RenderTransform = new TranslateTransform(0, -WorkspaceMetrics.IconCompact / 48d);
        TitleBarDownloadIcon.Content = downloadIcon;
        TitleBarProblemIcon.Content = CommandBindings.NamedIcon("x-circle", (int)WorkspaceMetrics.IconCompact);
        TitleBarMonitor.Status = TitleBarStatus;
        TitleBarMonitor.Network = new TitleBarMonitorPanel.RateBlock(TransferSpeedGraph, TransferDownMark,
            TransferSpeedLabel, TransferUpMark, TransferUploadLabel);
        TitleBarMonitor.Disk = new TitleBarMonitorPanel.RateBlock(TransferDiskGraph, TransferReadMark,
            TransferDiskReadLabel, TransferWriteMark, TransferDiskLabel);
        TransferCompactIcon.Content = CommandBindings.NamedIcon("activity", (int)WorkspaceMetrics.IconCompact);
        WorkspaceStoreWarningIcon.Content = CommandBindings.NamedIcon("hard-drive", (int)WorkspaceMetrics.IconCompact);
        _ioStats = _session.IoStats;
        _ioUpdate = new CoalescedUiUpdate(ApplyIoSnapshot);
        _ioClaim = _ioStats.Subscribe(IoStatsVisibility.None);
        PropertyChanged += OnSpeedWindowPropertyChanged;
        TransferSpeedLabel.PropertyChanged += OnHeaderTypeChanged;
        TitleBarDownloadCount.PropertyChanged += OnHeaderTypeChanged;
        ApplyHeaderGraphMode();
        RefreshSpeedLabel();
        UpdateSpeedSamplingState();
        StartPerformanceSampling();
        StartHeaderTagline();
    }

    // Keep space between graphs and text even on the very first layout. Shared grid columns align
    // the direction words and right-aligned rates across both blocks, independently of their values.
    private const double RowGraphWidth = 128;
    private const double BlockGraphWidth = 120, BlockGraphHeight = 30, BlockGap = 24, TextGap = 8;

    /// <summary>
    /// Sets what the header shows and how from the "Header graph" setting and the window width
    /// (<see cref="IoStatsDisplay.ResolveHeaderLayout"/>): which labelled values, which graphs, and the arrangement. A setting change
    /// or a resize updates it at once; the accessible name follows the values shown. Nothing here can move the window controls:
    /// the header sits in the shrinkable column, the controls in their own.
    /// </summary>
    private void ApplyHeaderGraphMode(bool refreshDisplays = true)
    {
        double width = ClientSize.Width;
        IoStatsDisplay.HeaderLayout layout = ResolveTitleBarLayout(_config, width <= 0 ? double.PositiveInfinity : width);
        HeaderRateTypography type = HeaderRateTypography.Resolve(DesignTokenRuntime.Current(ActualThemeVariant).Typography, layout);
        if (!IoStatsDisplay.HeaderIsOff(_config.StatsHeaderGraph)) _lastShownHeaderGraph = _config.StatsHeaderGraph;
        if (_headerLayoutApplied && _headerIcons == _config.StatsHeaderIcons && layout == _headerLayout && type == _headerRateType
            && TransferDiskText.IsVisible == layout.DiskValue && TransferSpeedText.IsVisible == layout.NetValue) return;
        _headerLayout = layout;
        _headerRateType = type;
        _headerLayoutApplied = true;
        _headerIcons = _config.StatsHeaderIcons;
        SetHeaderMarkerMode(TransferDownMark, TransferDownMarker, _headerIcons);
        SetHeaderMarkerMode(TransferUpMark, TransferUpMarker, _headerIcons);
        SetHeaderMarkerMode(TransferReadMark, TransferReadMarker, _headerIcons);
        SetHeaderMarkerMode(TransferWriteMark, TransferWriteMarker, _headerIcons);
        bool blocks = layout.Arrangement == IoStatsDisplay.HeaderArrangement.GraphBlocks;
        bool twoLine = layout.TwoLineLabels;
        TitleBarMonitor.StackedRates = twoLine;
        TitleBarMonitor.InvalidateArrange();
        bool diskGraphShown = layout.DiskGraph;
        TransferSpeedGraph.IsVisible = layout.NetGraph;
        TransferDiskGraph.IsVisible = diskGraphShown;
        TransferSpeedText.IsVisible = layout.NetValue;
        TransferDiskText.IsVisible = layout.DiskValue;
        double graphHeight = blocks ? BlockGraphHeight : type.RateLineHeight;
        TransferSpeedGraph.Width = TransferDiskGraph.Width = blocks ? BlockGraphWidth : RowGraphWidth;
        TransferSpeedGraph.Height = TransferDiskGraph.Height = graphHeight;
        TransferNetworkTitle.IsVisible = type.ShowTitle && layout.NetValue;
        TransferDiskTitle.IsVisible = type.ShowTitle && layout.DiskValue;
        ArrangeHeaderRates(TransferSpeedText, TransferNetworkTitle, TransferDownCell, TransferSpeedLabel,
            TransferUpCell, TransferUploadLabel, twoLine, type);
        ArrangeHeaderRates(TransferDiskText, TransferDiskTitle, TransferReadCell, TransferDiskReadLabel,
            TransferWriteCell, TransferDiskLabel, twoLine, type);
        // Solid series first, dashed second: Down over Up / Read over Write in blocks,
        // Down above Read / Up above Write in compact rows. Remove unused tracks so
        // their spacing cannot survive a layout switch or enlarge a single block.
        TransferLayoutGrid.RowDefinitions = new RowDefinitions(twoLine ? "Auto" : "Auto,Auto");
        TransferLayoutGrid.RowSpacing = type.RowSpacing;
        Grid.SetRow(TransferSpeedGraph, 0); Grid.SetColumn(TransferSpeedGraph, 0);
        Grid.SetRow(TransferSpeedText, 0); Grid.SetColumn(TransferSpeedText, 1);
        Grid.SetRow(TransferDiskGraph, twoLine ? 0 : 1); Grid.SetColumn(TransferDiskGraph, twoLine ? 2 : 0);
        Grid.SetRow(TransferDiskText, twoLine ? 0 : 1); Grid.SetColumn(TransferDiskText, twoLine ? 3 : 1);
        TransferSpeedText.Margin = new Thickness(layout.NetGraph ? TextGap : 0, 0, 0, 0);
        double diskGap = twoLine && (layout.NetGraph || layout.NetValue) ? BlockGap : 0;
        TransferDiskGraph.Margin = new Thickness(diskGap, 0, 0, 0);
        TransferDiskText.Margin = new Thickness(layout.DiskGraph ? TextGap : diskGap, 0, 0, 0);
        _graphDescription = null; // refresh the accessible description for the current meter settings
        if (!refreshDisplays) return;
        ApplyHeaderMonitorVisibility();
        if (_ioStats != null) ApplyIoSnapshot(force: true);
    }

    internal const double CompactTitleBarMaxWidth = 900;

    internal static IoStatsDisplay.HeaderLayout ResolveTitleBarLayout(Config config, double width)
    {
        var layout = IoStatsDisplay.ResolveHeaderLayout(config.StatsHeaderGraph, width);
        bool network = config.ShowTitleBarNetwork && layout.NetValue;
        bool disk = width > CompactTitleBarMaxWidth && config.ShowTitleBarDisk && layout.DiskValue;
        bool netGraph = config.ShowTitleBarGraph && layout.NetGraph;
        bool diskGraph = width > CompactTitleBarMaxWidth && config.ShowTitleBarGraph && layout.DiskGraph;
        return layout with
        {
            NetValue = network, DiskValue = disk, NetGraph = netGraph, DiskGraph = diskGraph,
            Hidden = !(network || disk || netGraph || diskGraph)
        };
    }

    internal static void ArrangeHeaderRates(Grid grid, Control firstWord, TextBlock firstValue,
        Control secondWord, TextBlock secondValue, bool stacked)
    {
        grid.ColumnDefinitions = new ColumnDefinitions(stacked ? "Auto,Auto" : "Auto,Auto,Auto,Auto");
        grid.RowDefinitions = new RowDefinitions(stacked ? "Auto,Auto" : "Auto");
        grid.ColumnSpacing = 4;
        grid.RowSpacing = 0;
        grid.ColumnDefinitions[0].SharedSizeGroup = "HeaderIoLabel";
        grid.ColumnDefinitions[1].SharedSizeGroup = "HeaderIoRate";
        grid.ColumnDefinitions[1].MinWidth = HeaderMonitorFit.RateMinimum;
        if (!stacked)
        {
            grid.ColumnDefinitions[2].SharedSizeGroup = "HeaderIoLabel2";
            grid.ColumnDefinitions[3].SharedSizeGroup = "HeaderIoRate";
            grid.ColumnDefinitions[3].MinWidth = HeaderMonitorFit.RateMinimum;
        }
        Grid.SetRow(firstWord, 0); Grid.SetColumn(firstWord, 0);
        Grid.SetRow(firstValue, 0); Grid.SetColumn(firstValue, 1);
        Grid.SetRow(secondWord, stacked ? 1 : 0); Grid.SetColumn(secondWord, stacked ? 0 : 2);
        Grid.SetRow(secondValue, stacked ? 1 : 0); Grid.SetColumn(secondValue, stacked ? 1 : 3);
        // Four from ColumnSpacing + eight from this margin = twelve between pairs;
        // the direction-to-value gap stays compact in both arrangements.
        secondWord.Margin = new Thickness(stacked ? 0 : 8, 0, 0, 0);
    }

    /// <summary>
    /// Arranges a metric block's optional title above its two directional rates. The title is part of the block only in the
    /// stacked/wide form; in compact rows it is hidden and the legacy one-line matrix remains unchanged.
    /// </summary>
    internal static void ArrangeHeaderRates(Grid grid, TextBlock title, Control firstWord, TextBlock firstValue,
        Control secondWord, TextBlock secondValue, bool stacked, HeaderRateTypography type)
    {
        ArrangeHeaderRates(grid, firstWord, firstValue, secondWord, secondValue, stacked);
        title.LineHeight = type.TitleLineHeight;
        SetRateLineHeight(type.RateLineHeight, firstWord, firstValue, secondWord, secondValue);
        Grid.SetRow(title, 0);
        Grid.SetColumn(title, 0);
        Grid.SetColumnSpan(title, 2);
        if (type.ShowTitle)
        {
            grid.RowDefinitions = new RowDefinitions("Auto,Auto,Auto");
            grid.RowDefinitions[0].Height = new GridLength(type.TitleLineHeight);
            Grid.SetRow(firstWord, 1);
            Grid.SetRow(firstValue, 1);
            Grid.SetRow(secondWord, 2);
            Grid.SetRow(secondValue, 2);
        }

        // A fixed label alone still receives an infinite measure constraint
        // from an Auto row. Give the grid the same line box as the renderer.
        bool icons = firstWord is Panel cell && cell.Children.OfType<HeaderIoMarker>().Any(marker => marker.IsVisible);
        GridLength row = new(icons ? Math.Max(HeaderIoMarker.DefaultHeight, type.RateLineHeight) : type.RateLineHeight);
        grid.RowDefinitions[Grid.GetRow(firstValue)].Height = row;
        grid.RowDefinitions[Grid.GetRow(secondValue)].Height = row;
    }

    internal readonly record struct HeaderRateTypography(double RateLineHeight, double TitleLineHeight, double RowSpacing, bool ShowTitle)
    {
        internal static HeaderRateTypography Resolve(TypographyTokens type, IoStatsDisplay.HeaderLayout layout)
        {
            // The button uses 2 DIP padding on each side inside the fixed title band.
            const double room = WorkspaceMetrics.TitleBarHeight - 4;
            double normal = type.Caption.LineHeightDip;
            double compact = Math.Min(normal, room / 2);
            bool both = layout.NetValue && layout.DiskValue;
            if (layout.TwoLineLabels) return new(compact, compact, 0, 3 * compact <= room);
            if (both && 2 * normal + 2 > room) return new(compact, compact, 0, false);
            return new(normal, compact, 2, false);
        }
    }

    private static void SetRateLineHeight(double height, Control firstWord, TextBlock firstValue, Control secondWord, TextBlock secondValue)
    {
        firstValue.Height = secondValue.Height = height;
        firstValue.LineHeight = secondValue.LineHeight = height;
        foreach (Control word in new[] { firstWord, secondWord })
        {
            if (word is TextBlock text) text.LineHeight = height;
            else if (word is Panel panel)
                foreach (TextBlock child in panel.Children.OfType<TextBlock>()) child.LineHeight = height;
        }
    }

    /// <summary>Only presentation changes: the button retains its name, action and keyboard target.</summary>
    internal static void SetHeaderMarkerMode(TextBlock word, Control marker, bool icons)
    {
        word.IsVisible = !icons;
        marker.IsVisible = icons;
    }

    /// <summary>The arrangement shown before "Off", for the Settings › Appearance checkbox that shows the display again (Auto when none).</summary>
    private string? _lastShownHeaderGraph;

    /// <summary>The narrowest window (DIPs) that has room for the header display beside the fixed header icons.</summary>
    internal const double HeaderMonitorMinimumWidth = 760;
    /// <summary>The room one optional header icon takes: the 32-dip icon and the 8-dip spacing of the utility row.</summary>
    internal const double HeaderIconRoom = 40;
    private const double ReadingHeaderDragRoom = 8;
    private double ReadingControlsWidth => ContinueReadingButton.Width + ContinueReadingHistoryButton.Width;

    /// <summary>
    /// Whether the header display is shown at this window width. Each optional icon in the utility row ("Continue reading", shown
    /// with a saved position) takes room the display would otherwise have, so the display goes earlier; without that the row ran
    /// past the header into the window controls at the Simple minimum width (760 DIPs).
    /// </summary>
    internal static bool HeaderMonitorShown(bool hiddenBySetting, double windowWidth, double optionalIcons) =>
        !hiddenBySetting && (windowWidth <= 0 || windowWidth >= HeaderMonitorMinimumWidth + optionalIcons * HeaderIconRoom);

    /// <summary>
    /// Fits the status and I/O sections of the widget. The badges take precedence when only one section fits.
    /// The sampling claim follows the visible rate displays and the Statistics segment.
    /// </summary>
    private void ApplyHeaderMonitorVisibility()
    {
        var (room, fixedParts, gap) = HeaderDisplayRoom();
        TitleBarActiveDownloads.IsVisible = _config.ShowTitleBarStatus && _config.ShowTitleBarDownloads;
        TitleBarProblems.IsVisible = _config.ShowTitleBarStatus && _config.ShowTitleBarProblems;
        double statusWidth = _config.ShowTitleBarStatus ? TitleBarStatusWidth() : 0;
        bool statusFits = statusWidth > 0 && WorkspaceTitleBarFrame.IsVisible
            && HeaderMonitorFit.Fits(room, fixedParts, statusWidth, gap);
        TitleBarStatus.IsVisible = statusFits;
        if (statusFits) fixedParts += statusWidth + TitleBarMonitor.Spacing;

        double readingRoom = ContinueReadingGroup.IsVisible ? ReadingControlsWidth + WorkspaceHeaderTools.Spacing : 0;
        bool full = HeaderMonitorShown(_headerLayout.Hidden, ClientSize.Width, readingRoom / HeaderIconRoom)
            && HeaderMonitorFitsMeasured(room, fixedParts, gap);
        Thickness padding = TransferSpeed.Padding, border = TransferSpeed.BorderThickness;
        double iconWidth = TransferCompactIcon.Width + padding.Left + padding.Right + border.Left + border.Right;
        bool compact = !full && !ResolveTitleBarLayout(_config, double.PositiveInfinity).Hidden
            && HeaderMonitorFit.Fits(room, fixedParts, iconWidth, gap);
        bool show = full || compact;
        bool layoutChanged = TransferSpeed.IsVisible != show || TransferLayoutGrid.IsVisible != full;
        TransferLayoutGrid.IsVisible = full;
        TransferCompactIcon.IsVisible = compact;
        TransferSpeed.IsVisible = show;
        TitleBarMonitor.IsVisible = statusFits || show;
        UpdateSpeedSamplingState();
        if (layoutChanged)
        {
            TitleBarMonitor.InvalidateArrange();
            if (HeaderIoShown && SpeedSamplingWanted) _ioUpdate?.RequestImmediate();
        }
    }

    private readonly record struct HeaderTextStyle(Typeface Typeface, double Size, FontFeatureCollection? Features,
        double LetterSpacing, FlowDirection FlowDirection)
    {
        internal static HeaderTextStyle For(TextBlock text) =>
            new(new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontSize,
                text.FontFeatures, text.LetterSpacing, text.FlowDirection);
    }

    private readonly System.Collections.Generic.Dictionary<(string Text, HeaderTextStyle Style), double> _headerTextWidths = new();
    private (HeaderTextStyle Style, string DecimalSeparator)? _headerRateWidthKey;
    private double _headerRateWidth;

    private double TitleBarStatusWidth()
    {
        double width = 0;
        foreach (Control badge in TitleBarStatus.Children)
        {
            if (!badge.IsVisible) continue;
            // The horizontal panel already measures each badge with unconstrained width. Use the latest
            // desired size even when a layout pass has already remeasured it after its contents changed.
            if (!badge.IsMeasureValid) badge.Measure(Size.Infinity);
            width += badge.DesiredSize.Width + (width > 0 ? TitleBarStatus.Spacing : 0);
        }
        return width;
    }

    // The widget has to fit beside branding, the menu, and the window controls.
    private (double Room, double FixedParts, double Gap) HeaderDisplayRoom()
    {
        double width = ClientSize.Width;
        bool captions = WindowCaptionButtons.IsVisible;
        if (width <= 0 || WorkspaceBrand.DesiredSize.Width <= 0 || WorkspaceMenuBar.DesiredSize.Width <= 0
            || (captions && WindowCaptionButtons.DesiredSize.Width <= 0)) return default;
        double room = width - WorkspaceTitleBarFrame.Padding.Left - WorkspaceTitleBarFrame.Padding.Right
            - (captions ? WindowCaptionButtons.DesiredSize.Width : 0) - WorkspaceHeader.Margin.Left - WorkspaceHeader.Margin.Right;
        double tools = 0;
        int toolCount = 0;
        foreach (Control child in WorkspaceHeaderTools.Children)
        {
            if (child == TitleBarMonitor || !child.IsVisible) continue;
            if ((child == _startupVerificationIndicator || child == WorkspaceStoreWarningButton) && !child.IsMeasureValid)
                child.Measure(Size.Infinity);
            // The reading buttons may have just become visible, before the group has a desired size.
            tools += ReferenceEquals(child, ContinueReadingGroup) ? ReadingControlsWidth
                : double.IsNaN(child.Width) ? child.DesiredSize.Width : child.Width + child.Margin.Left + child.Margin.Right;
            toolCount++;
        }
        double fixedParts = WorkspaceBrand.DesiredSize.Width + WorkspaceMenuBar.DesiredSize.Width + tools
            + WorkspaceHeaderTools.Spacing * Math.Max(0, toolCount - 1)
            + WorkspaceHeader.ColumnSpacing * Math.Max(0, WorkspaceHeader.ColumnDefinitions.Count - 1);
        if (ContinueReadingGroup.IsVisible) fixedParts += ReadingHeaderDragRoom;
        return (room, fixedParts, toolCount > 0 ? WorkspaceHeaderTools.Spacing : 0);
    }

    private bool HeaderMonitorFitsMeasured(double room, double fixedParts, double gap)
    {
        double rate = ReserveHeaderRateWidth();
        double first = Math.Max(_headerLayout.NetValue ? HeaderWordWidth(TransferDownMark, TransferDownMarker) : 0,
            _headerLayout.DiskValue ? HeaderWordWidth(TransferReadMark, TransferReadMarker) : 0);
        double second = Math.Max(_headerLayout.NetValue ? HeaderWordWidth(TransferUpMark, TransferUpMarker) : 0,
            _headerLayout.DiskValue ? HeaderWordWidth(TransferWriteMark, TransferWriteMarker) : 0);
        if (_headerLayout.TwoLineLabels)
        {
            double title = !_headerRateType.ShowTitle ? 0 : Math.Max(
                _headerLayout.NetValue ? HeaderTextWidth(TransferNetworkTitle.Text ?? string.Empty, TransferNetworkTitle) : 0,
                _headerLayout.DiskValue ? HeaderTextWidth(TransferDiskTitle.Text ?? string.Empty, TransferDiskTitle) : 0);
            first = second = Math.Max(Math.Max(first, second), title - HeaderMonitorFit.ColumnSpacing - rate);
        }
        // Both matrices belong to one shared-size scope. Give them the same
        // measured columns up front so neither can resize the other during layout.
        ReserveHeaderColumns(TransferSpeedText, first, second, rate);
        ReserveHeaderColumns(TransferDiskText, first, second, rate);
        double monitor = HeaderMonitorFit.Width(_headerLayout, first, second, first, second, rate);
        Thickness padding = TransferSpeed.Padding, border = TransferSpeed.BorderThickness;
        monitor += padding.Left + padding.Right - HeaderMonitorFit.ButtonPadding + border.Left + border.Right;
        return HeaderMonitorFit.Fits(room, fixedParts, monitor, gap);
    }

    private double HeaderWordWidth(TextBlock word, Control marker) =>
        _headerIcons ? (double.IsNaN(marker.Width) ? marker.DesiredSize.Width : marker.Width) : HeaderTextWidth(word.Text ?? string.Empty, word);

    private double ReserveHeaderRateWidth()
    {
        var key = (Style: HeaderTextStyle.For(TransferSpeedLabel), DecimalSeparator: Texts.Culture.NumberFormat.NumberDecimalSeparator);
        if (_headerRateWidthKey != key)
        {
            double width = HeaderMonitorFit.RateMinimum;
            // The labels share their typography. Check every digit for custom fonts without tabular figures.
            for (char digit = '0'; digit <= '9'; digit++)
                foreach (string sample in ByteUnits.RateWidthSamples(fixedDecimals: true, key.DecimalSeparator, digit))
                    width = Math.Max(width, MeasureHeaderText(sample, key.Style));

            TransferSpeedLabel.Width = TransferUploadLabel.Width = TransferDiskReadLabel.Width = TransferDiskLabel.Width = width;
            _headerRateWidthKey = key;
            _headerRateWidth = width;
        }

        return _headerRateWidth;
    }

    private static void ReserveHeaderColumns(Grid grid, double first, double second, double rate)
    {
        foreach (ColumnDefinition column in grid.ColumnDefinitions)
        {
            GridLength width = column.SharedSizeGroup switch
            {
                "HeaderIoLabel" => new GridLength(first),
                "HeaderIoLabel2" => new GridLength(second + HeaderMonitorFit.SecondPairGap),
                "HeaderIoRate" => new GridLength(rate),
                _ => column.Width
            };
            if (column.Width != width) column.Width = width;
        }
    }

    /// <summary>The natural width of <paramref name="text"/> in the font of <paramref name="reference"/> (tabular figures included), cached.</summary>
    private double HeaderTextWidth(string text, TextBlock reference)
    {
        if (text.Length == 0) return 0;
        var key = (Text: text, Style: HeaderTextStyle.For(reference));
        if (_headerTextWidths.TryGetValue(key, out double known)) return known;
        double width = MeasureHeaderText(text, key.Style);
        if (_headerTextWidths.Count >= 128) _headerTextWidths.Clear();
        _headerTextWidths[key] = width;
        return width;
    }

    private static double MeasureHeaderText(string text, HeaderTextStyle style)
    {
        TextBlock probe = new()
        {
            Text = text, FontFamily = style.Typeface.FontFamily, FontSize = style.Size, FontWeight = style.Typeface.Weight,
            FontStyle = style.Typeface.Style, FontStretch = style.Typeface.Stretch, FontFeatures = style.Features,
            FlowDirection = style.FlowDirection, LetterSpacing = style.LetterSpacing
        };
        probe.Measure(Size.Infinity);
        return Math.Ceiling(probe.DesiredSize.Width);
    }

    private void StopSpeedSampling()
    {
        PropertyChanged -= OnSpeedWindowPropertyChanged;
        TransferSpeedLabel.PropertyChanged -= OnHeaderTypeChanged;
        TitleBarDownloadCount.PropertyChanged -= OnHeaderTypeChanged;
        StopHeaderTagline();
        if (_ioStats != null) _ioStats.Sampled -= OnIoStatsSampled;
        _ioClaim?.Dispose();
        _ioClaim = null;
        _ioUpdate?.Dispose();
        _ioUpdate = null;
        _titleBarStatusUpdate?.Dispose();
        _ioStats = null;
        StopPerformanceSampling();
    }

    private void OnHeaderTypeChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (_headerTypeRefreshPending || (e.Property != TextBlock.FontFamilyProperty && e.Property != TextBlock.FontSizeProperty
            && e.Property != TextBlock.FontWeightProperty && e.Property != TextBlock.FontStyleProperty
            && e.Property != TextBlock.FontStretchProperty && e.Property != TextBlock.FontFeaturesProperty
            && e.Property != TextBlock.LetterSpacingProperty && e.Property != FlowDirectionProperty)) return;
        _headerTypeRefreshPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _headerTypeRefreshPending = false;
            if (_isClosing) return;
            UpdatePageNavigation();
            ApplyHeaderGraphMode();
            TitleBarMonitor.InvalidateArrange();
            ApplyHeaderMonitorVisibility();
        }, DispatcherPriority.Loaded);
    }

    private bool SpeedSamplingWanted => !_isClosing && IsVisible && WindowState != WindowState.Minimized;
    private bool HeaderIoShown => TransferSpeed.IsVisible && WorkspaceTitleBarFrame.IsVisible;

    private void OnSpeedWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty || e.Property == WindowStateProperty)
        {
            UpdateSpeedSamplingState();
            UpdatePerformanceSamplingState();
        }
    }

    /// <summary>Updates the sampling claim and UI subscription when the window or a rate display changes visibility.</summary>
    private void UpdateSpeedSamplingState()
    {
        if (_ioClaim == null || _ioStats == null) return;
        IoStatsVisibility want = IoStatsDisplay.Claim(SpeedSamplingWanted, HeaderIoShown, StatisticsSegmentShown);
        IoStatsVisibility previous = _ioClaim.Visibility;
        if (previous == want) return;
        if (previous == IoStatsVisibility.Window) _ioStats.Sampled -= OnIoStatsSampled;
        _ioClaim.Visibility = want;
        if (want == IoStatsVisibility.Window)
        {
            _ioStats.Sampled += OnIoStatsSampled;
            _ioUpdate?.RequestImmediate(); // show the accumulated history on restore, without waiting for another sample
        }
        else if (SpeedSamplingWanted) _statusPage?.ClearRates();
    }

    // Pool thread: only post. The hub raises this only while something visible changes.
    private void OnIoStatsSampled() => Volatile.Read(ref _ioUpdate)?.Request();

    private void ApplyIoSnapshot() => ApplyIoSnapshot(force: false);

    private void ApplyIoSnapshot(bool force)
    {
        IoStatsHub? hub = _ioStats;
        if (!SpeedSamplingWanted || hub == null || (!force && IoStatsClaim != IoStatsVisibility.Window)) return;
        // P-093: the header and the status line read live rates only; the history (day buckets, retention sums and
        // per-source rows) is built only while the statistics segment is shown.
        bool statistics = StatisticsSegmentShown && _statisticsPage != null;
        IoStatsSnapshot? full = statistics ? hub.Snapshot() : null;
        bool headerFull = HeaderIoShown && TransferLayoutGrid.IsVisible;
        IoStatsLive snapshot = full != null
            ? new IoStatsLive(full.Rate, full.Activity, full.Series, full.HasFreshSample)
            : hub.Live(withSeries: headerFull && (_headerLayout.NetGraph || _headerLayout.DiskGraph));
        // Two graph surfaces, each with its own history and scale: network down (solid) and up (dashed), disk read (solid) and write (dashed).
        if (headerFull && _headerLayout.NetGraph) TransferSpeedGraph.SetSeries(snapshot.Series);
        if (headerFull && _headerLayout.DiskGraph) TransferDiskGraph.SetSeries(snapshot.Series);
        if (headerFull && _headerLayout.NetValue)
        {
            SetHeaderRate(TransferSpeedLabel, snapshot.Rate.NetDown);
            SetHeaderRate(TransferUploadLabel, snapshot.Rate.NetUp);
        }
        if (headerFull && _headerLayout.DiskValue)
        {
            SetHeaderRate(TransferDiskReadLabel, snapshot.Rate.DiskRead);
            SetHeaderRate(TransferDiskLabel, snapshot.Rate.DiskWrite);
        }
        if (full != null) _statisticsPage!.Apply(full);
        if (_selectedPage == WorkspacePage.Status) _statusPage?.ApplyRates(snapshot.Rate);
        if (!HeaderIoShown) return;
        // Set the name and tip only when the sentence changes: no live region, so nothing is read out every second.
        IoStatsDisplay.HeaderLayout tipLayout = ResolveTitleBarLayout(_config, double.PositiveInfinity);
        string description = IoStatsDisplay.GraphDescription(snapshot.Rate, snapshot.Activity,
            tipLayout.NetValue || tipLayout.NetGraph, tipLayout.DiskValue || tipLayout.DiskGraph);
        if (!string.Equals(description, _graphDescription, StringComparison.Ordinal))
        {
            _graphDescription = description;
            ToolTip.SetTip(TransferSpeed, description);
            // Local tips identify each symbol without requiring colour vision or guessing an arrow's meaning.
            ToolTip.SetTip(TransferDownCell, Texts.T("stats.headerIcons.downTip", ByteUnits.Rate(snapshot.Rate.NetDown)));
            ToolTip.SetTip(TransferUpCell, Texts.T("stats.headerIcons.upTip", ByteUnits.Rate(snapshot.Rate.NetUp)));
            ToolTip.SetTip(TransferReadCell, Texts.T("stats.headerIcons.readTip", ByteUnits.Rate(snapshot.Rate.DiskRead)));
            ToolTip.SetTip(TransferWriteCell, Texts.T("stats.headerIcons.writeTip", ByteUnits.Rate(snapshot.Rate.DiskWrite)));
            AutomationProperties.SetName(TransferSpeed, description);
        }
    }

    private static void SetHeaderRate(TextBlock label, double bytesPerSecond)
    {
        string text = ByteUnits.LiveRate(bytesPerSecond);
        if (label.Text != text) label.Text = text;
    }

    private void RefreshSpeedLabel()
    {
        // Refresh words even for a hidden metric or a hub that has not started yet:
        // a language change must not wait for the next sampled rate.
        TransferDownMark.Text = Texts.T("stats.header.down");
        TransferUpMark.Text = Texts.T("stats.header.up");
        TransferWriteMark.Text = Texts.T("stats.header.write");
        TransferReadMark.Text = Texts.T("stats.header.read");
        TransferNetworkTitle.Text = IoStatsDisplay.NetworkTitle();
        TransferDiskTitle.Text = IoStatsDisplay.DiskTitle();
        TitleBarMonitor.InvalidateArrange();
        AutomationProperties.SetName(WorkspaceNavigation, Texts.T(FooterDisplaysKey));
        ApplyIoSnapshot(force: true);
        ApplyHeaderMonitorVisibility(); // the words of another language may no longer fit beside the header icons
    }
}
