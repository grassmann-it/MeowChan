using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Gallery;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan;

public sealed partial class TaggingPage
{
    private const string PanelCommand = MediaPanelKeys.ToggleCommandId;
    private const double MinimumListWidth = 640;
    private StackPanel? _sectionsHeader;
    private readonly Grid _panelBody = new() { RowDefinitions = new RowDefinitions("Auto,*"), ColumnDefinitions = new ColumnDefinitions("*,0,0") };
    private readonly PanelResizeGrip _panelHandle = new()
    {
        Name = "TaggingPanelHandle", Width = MediaPage.HandleWidth, IsVisible = false,
        Orientation = Avalonia.Layout.Orientation.Vertical,
        ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
        Background = Brushes.Transparent
    };
    private readonly SidebarToggleGroup _panelSlot = new() { Name = "TaggingSidebarToggles" };
    private readonly ToggleButton _panelToggle = new()
    {
        Name = "TaggingPanelToggle", Padding = new Thickness(0),
        Width = WorkspaceMetrics.InputHeight, Height = WorkspaceMetrics.InputHeight
    };
    private readonly ReaderMediaFollowThrottle _panelThrottle = new();
    private readonly HeldKeyLatch _panelFavoriteKey = new();
    private readonly AdaptiveMediaDockState _panelDockState = new();
    private readonly MiddleClickTracker _panelMiddleClick = new();
    private ContextMenuHost? _panelPictureMenu;
    private PointerFocusReclaim? _panelPointerFocus;
    private ReaderMediaSidebar? _taggingPanel;
    private AdaptivePanelDock? _taggingDock;
    private DispatcherTimer? _panelAnnounceTimer;
    private CancellationTokenSource? _panelFollowDelay;
    private Action? _cancelPanelLoading;
    private TaggingQueueRow? _panelRow, _panelWanted;
    private TagQueueKey? _queuedPanelCursor;
    private bool _panelEnabled = true, _panelTooNarrow, _panelCollapsedByHeight, _panelAtBottom, _panelFollowsPosted, _panelCursorPending, _panelResizePending;
    private MediaSidebarPlacement _panelPlacement = MediaSidebarPlacement.Auto;
    private bool _panelLayoutLocked;
    private bool _panelDockHeightManual;
    private int _panelDockHeight = Config.TaggingPanelDockHeightDefault;
    private bool _panelWriting, _panelOpening;
    private bool? _panelFileAvailable;
    private string? _panelMediaKey;
    private string _panelAnnouncement = string.Empty;
    private MediaPanelSide? _panelIconSide;
    private ReaderMediaPreferences _panelInfo = ReaderMediaPreferences.Default;
    private WideSidebarLayout? _widePanelLayout;
    private bool _useWidePanel;
    private bool PanelEnabled => WideSidebarRule.IsOpen(_useWidePanel, _panelInfo.TaggingPagePanelClosedWide, _panelEnabled);
    private GalleryFitPreferences _panelFit;

    internal TimeProvider PanelClock { get; init; } = TimeProvider.System;
    internal Func<GalleryEntry, GalleryDecodeRequest, CancellationToken, Task<(Bitmap Image, GalleryImageInfo Info)>>? DecodePanelImageForTests
        { get; init; }
    internal Func<string, CancellationToken, Task<MediaAssetSnapshot>> OpenPanelManifestAsync { get; init; } = MediaAssetReader.OpenAsync;
    internal Func<MediaPageLayout>? ReadPanelLayout { get; set; }
    internal Action<int>? SavePanelWidth { get; set; }
    internal Action<bool?, bool>? SavePanelEnabled { get; set; }
    internal Action<MediaSidebarPlacement, int, bool>? SavePanelDock { get; set; }
    internal Action<bool>? SavePanelLayoutLock { get; set; }
    internal Action<Action<Config>>? SavePanelSetting { get; set; }
    internal Func<int, Task>? SavePanelStageWidthAsync { get; set; }

    internal void RefreshPanelStageWidth() => _taggingPanel?.RefreshBottomStageWidth();
    internal QuickSettingsHost? SidebarVideoSettings { get; init; }
    internal Func<string, MediaLibraryEntry, Func<bool>, Task>? ExecutePanelDecisionAsync { get; set; }
    internal ToggleButton PanelToggle => _panelToggle;
    internal Control ListPaneFocusTarget => ActiveList;
    internal ReaderMediaSidebar? DetailsPaneFocusTarget => _taggingPanel;
    internal ReaderMediaSidebar? PanelForTests => _taggingPanel;
    internal PanelResizeGrip PanelResizeGrip => _panelHandle;
    internal bool IsInlinePanelTagSource(object? source) => _taggingPanel?.IsInlineTagSource(source) == true;
    internal bool IsPanelShown => !_queueWork.Ended && _taggingPanel is { IsEffectivelyVisible: true };
    private bool _panelAtTop;
    internal bool IsPanelAtBottom => IsPanelShown && _panelAtBottom && !_panelAtTop;
    internal bool IsPanelCollapsedByWidth => _panelTooNarrow;
    internal bool IsPanelCollapsedByHeight => _panelCollapsedByHeight;
    internal MediaSidebarPlacement PanelPlacement => _panelPlacement;
    internal int PanelDockHeight => _panelDockHeight;
    internal bool TryCancelPanelDockDrag() => _taggingDock?.TryCancel() == true;
    /// <summary>The sidebar's header as read aloud and shown (tests); empty without a sidebar.</summary>
    internal string PanelHeaderLine => _taggingPanel?.HeaderLine ?? string.Empty;

    internal void ConfigurePanelInfo(ReaderMediaPreferences preferences)
    {
        bool heightChanged = _panelInfo.MediaDockAutoHeightPercent != preferences.MediaDockAutoHeightPercent;
        bool closedChanged = _panelInfo.TaggingPagePanelClosedWide != preferences.TaggingPagePanelClosedWide;
        _panelInfo = preferences;
        _widePanelLayout?.Request();
        _taggingPanel?.ConfigureInfo(preferences);
        if (closedChanged || heightChanged && _panelAtBottom) ApplyPanelLayout();
    }

    internal void ConfigurePanelFit(GalleryFitPreferences fit)
    {
        GalleryFitPreferences previous = _panelFit;
        bool fitChanged = previous != fit;
        bool limitChanged = previous.PreviewMaximumPixels != fit.PreviewMaximumPixels;
        _panelFit = fit;
        if (!IsPanelShown || _taggingPanel is not { } panel) return;
        if (limitChanged && panel.Load.ShownSource is { } source
            && (long)source.Width * source.Height > fit.PreviewMaximumPixels)
        {
            CancelPanelLoad();
            panel.ShowUnavailable(Texts.T("archive.tooLarge"));
        }
        else if (limitChanged && (panel.Load.Awaiting || (fit.PreviewMaximumPixels > previous.PreviewMaximumPixels && !panel.Load.HasPicture))
            && _panelRow is { } row)
        {
            if (panel.Load.Awaiting) CancelPanelLoad();
            SetPanelTarget(row);
        }
        else if (fitChanged && panel.Load.ShownSource is { } shown)
        {
            panel.LimitPicture(ReaderMediaSidebarRules.MaximumDisplay(shown.Width, fit),
                ReaderMediaSidebarRules.MaximumDisplay(shown.Height, fit));
        }
    }

    internal void RestorePanelEnabled(bool enabled)
    {
        _panelEnabled = enabled;
        ApplyPanelLayout();
    }

    internal void RestorePanelDock(MediaSidebarPlacement placement, int dockHeight, bool manual = false)
    {
        if (_queueWork.Ended) return;
        _panelPlacement = Enum.IsDefined(placement) ? placement : MediaSidebarPlacement.Auto;
        _panelDockHeight = AdaptiveMediaDockRules.ClampBottomHeight(dockHeight);
        _panelDockHeightManual = manual;
        ApplyPanelLayout();
    }

    internal void ApplyPanelPlacement(MediaSidebarPlacement placement, bool save = true)
    {
        if (_queueWork.Ended) return;
        MediaSidebarPlacement normalized = Enum.IsDefined(placement) ? placement : MediaSidebarPlacement.Auto;
        if (normalized == _panelPlacement) return;
        _panelPlacement = normalized;
        _panelDockState.ClearDrag();
        ApplyPanelLayout();
        if (save) SavePanelDock?.Invoke(_panelPlacement, _panelDockHeight, _panelDockHeightManual);
    }

    internal void ApplyPanelDockHeight(int dockHeight, bool save = true, bool manual = true)
    {
        if (_queueWork.Ended) return;
        int clamped = AdaptiveMediaDockRules.ClampBottomHeight(dockHeight);
        _panelDockState.ClearDrag();
        bool changed = clamped != _panelDockHeight || manual != _panelDockHeightManual;
        _panelDockHeight = clamped;
        _panelDockHeightManual = manual;
        ApplyPanelLayout();
        if (save && changed) SavePanelDock?.Invoke(_panelPlacement, _panelDockHeight, _panelDockHeightManual);
    }

    internal void SetPanelLayoutLock(bool locked, bool save = true)
    {
        if (_queueWork.Ended || _panelLayoutLocked == locked) return;
        _panelLayoutLocked = locked;
        _taggingPanel?.SetBottomStageLocked(locked);
        _panelDockState.ClearDrag();
        _taggingDock?.RefreshHeader();
        ApplyPanelLayout();
        if (save) SavePanelLayoutLock?.Invoke(locked);
    }

    private MediaPanelSide TaggingPanelSide(MediaPageLayout layout) => _panelPlacement switch
    {
        MediaSidebarPlacement.Left => MediaPanelSide.Left,
        MediaSidebarPlacement.FixedRight => MediaPanelSide.Right,
        _ => layout.PanelSide
    };

    internal void TogglePanel()
    {
        if (_queueWork.Ended || _tagBusy) return;
        bool opening = !PanelEnabled;
        _widePanelLayout?.FinishWindowResize();
        SetPanelChoices(_useWidePanel ? null : opening,
            WideSidebarRule.ClosedAfterToggle(_useWidePanel, _panelInfo.TaggingPagePanelClosedWide, opening));
    }

    private void SetPanelChoices(bool? narrow, bool closedWide)
    {
        if (_queueWork.Ended || _tagBusy) return;
        if (narrow.HasValue) _panelEnabled = narrow.Value;
        _panelInfo = _panelInfo with { TaggingPagePanelClosedWide = closedWide };
        ApplyPanelLayout();
        SavePanelEnabled?.Invoke(narrow, closedWide);
    }

    internal void ToggleSidebarFacts()
    {
        if (_queueWork.Ended || _tagBusy) return;
        bool wasShown = IsPanelShown;
        if (!wasShown && !PanelEnabled) TogglePanel();
        EnsureTaggingPanel().ToggleFactsFromShortcut(wasShown);
        if (PanelCollapseHint() is { } hint) ShowStatus(hint);
    }

    private void InitializePanel()
    {
        _widePanelLayout = new(this, () => (_panelInfo.WideSidebarAutoOpen, _panelInfo.WideSidebarThreshold), ApplyPanelLayout);
        AutomationProperties.SetAutomationId(_panelToggle, "TaggingPanelToggle");
        AutomationProperties.SetAutomationId(_panelHandle, "TaggingPanelHandle");
        AutomationProperties.SetAutomationId(_actions, "TaggingActions");
        AutomationProperties.SetAutomationId(_listPresentation, "TaggingListPresentation");
        AutomationProperties.SetAutomationId(_status, "TaggingStatus");
        AutomationProperties.SetAutomationId(_grid, "TaggingGrid");
        foreach (ListBox list in new[] { _list, _grid })
            list.ContainerPrepared += (_, e) =>
                AutomationProperties.SetAutomationId(e.Container, list.Name + "Entry" + (e.Index + 1));
        _panelToggle.Click += (_, _) => TogglePanel();
        _panelHandle.DragCompleted += (_, _) => { if (!_panelAtBottom) CommitPanelWidth(); };
        _panelHandle.KeyUp += (_, _) => { if (!_panelAtBottom) CommitPanelWidth(); };
        _panelHandle.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!e.Handled && !ShortcutService.IsCapturing && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
            {
                e.Handled = true;
                FocusContent(_panelRow?.Key);
            }
        }, RoutingStrategies.Tunnel);
        DetachedFromVisualTree += (_, _) => StopPanel();
        foreach (ListBox list in new[] { _list, _grid })
        {
            list.GotFocus += (_, _) => QueuePanelFollow();
            list.SelectionChanged += (_, _) => QueuePanelFollow();
        }
        _grid.ContainerPrepared += (_, e) =>
        {
            if (e.Container.DataContext is not TaggingQueueRow row) return;
            (_, _, string? decisions) = DecisionOf(row.Item);
            AutomationProperties.SetHelpText(e.Container, decisions);
        };
    }

    private void LocalizePanel()
    {
        AdaptiveMediaDockGrip.Localize(_panelHandle, "media.panel.resize");
        _taggingPanel?.Localize();
        UpdatePanelToggle(GetPanelLayout());
    }

    private MediaPageLayout GetPanelLayout() =>
        ReadPanelLayout?.Invoke() ?? MediaPageLayout.Parse(_host.Config.MediaLayout, _host.Config.MediaBooruMode);

    private string? PanelCollapseHint() =>
        AdaptiveMediaDockGrip.CollapseHint(_panelTooNarrow, _panelCollapsedByHeight,
            "media.layout.panel.collapsed", "media.layout.panel.collapsedHeight", PanelMinimumWidth);

    private void UpdatePanelToggle(MediaPageLayout layout)
    {
        _panelToggle.IsChecked = PanelEnabled;
        MediaPanelSide side = TaggingPanelSide(layout);
        if (_panelIconSide != side)
        {
            _panelIconSide = side;
            string icon = CommandCatalog.IconForState(PanelCommand, side == MediaPanelSide.Left ? "left" : "right");
            _panelToggle.Content = CommandBindings.NamedIcon(icon);
            _panelToggle.Classes.Set(WorkspaceIcons.SquareClass, true);
        }

        string name = CommandCatalog.Label(PanelCommand);
        string? gesture = CommandCatalog.ShortcutTooltipDisplay(PanelCommand, "tagging");
        string tip = ReaderMediaSidebarRules.HeaderText(name, gesture ?? string.Empty,
            PanelCollapseHint() ?? string.Empty);
        _panelSlot.Describe(_panelToggle, name, tip);
    }

    private double HardMinimumSideWidth => MinimumListWidth + MediaPage.HandleWidth + Config.MediaPanelWidthMinimum;

    private double PanelMinimumWidth => Math.Max(_host.Config.MediaPanelMinimumPageWidth, HardMinimumSideWidth);

    private double TaggingPanelAvailableVertical() =>
        AdaptiveMediaDockRules.AvailableVerticalRoom(Bounds.Height, _sectionsHeader?.Bounds.Height ?? 0, headerVisible: true);

    private MediaPanelPlacementRoom TaggingPanelPlacementRoom() => MediaPanelPlacementRoom.Measure(
        Bounds.Width, PanelMinimumWidth, HardMinimumSideWidth, TaggingPanelAvailableVertical(),
        currentlyOnSide: _panelDockState.WasOnSide, currentlyAtBottom: _panelDockState.WasAtBottom);

    private void ConfigurePanelHandleMode(bool atBottom) =>
        AdaptiveMediaDockGrip.Configure(
            _panelHandle,
            () => _panelDockState,
            atBottom,
            MediaPage.HandleWidth,
            TaggingPanelAvailableVertical,
            () => _panelDockHeight,
            ApplyPanelLayout,
            (height, manual) => ApplyPanelDockHeight(height, manual: manual),
            () => IsPanelShown && _panelAtBottom,
            "media.panel.resize",
            canResize: () => !_panelLayoutLocked,
            atTop: () => _panelAtTop,
            defaultBottomHeight: Config.TaggingPanelDockHeightDefault);

    internal const double MinimumHorizontalEditorHeight = 232;

    internal void ApplyPanelLayout()
    {
        if (_queueWork.Ended) return;
        MediaPageLayout layout = GetPanelLayout();
        bool measured = double.IsFinite(Bounds.Width) && Bounds.Width > 0;
        double availableVertical = TaggingPanelAvailableVertical();
        bool previousWide = _useWidePanel;
        _useWidePanel = _widePanelLayout?.UsesWideChoice(_panelPlacement, PanelDockAvailability.SideAllowed && measured
            && AdaptiveMediaDockRules.FitsOnSide(Bounds.Width, PanelMinimumWidth, HardMinimumSideWidth, _panelDockState.WasOnSide)) == true;
        AdaptiveMediaDockPlan dockPlan = _panelDockState.Resolve(
            panelEnabled: PanelEnabled,
            placement: _panelPlacement,
            hostWidth: Bounds.Width,
            nominalSideWidth: PanelMinimumWidth,
            hardMinimumSideWidth: HardMinimumSideWidth,
            availableHeight: availableVertical,
            savedBottomHeight: _panelDockHeight,
            heightPercent: _panelInfo.MediaDockAutoHeightPercent, manualHeight: _panelDockHeightManual,
            recordHistory: measured);

        bool visible = measured && dockPlan.IsShown;
        bool atBottom = visible && dockPlan.IsHorizontal;
        bool atTop = visible && dockPlan.IsTop;
        bool onSide = visible && dockPlan.IsSide;
        _panelTooNarrow = measured && !dockPlan.IsShown && dockPlan.CollapsedByWidth;
        _panelCollapsedByHeight = measured && !dockPlan.IsShown && dockPlan.CollapsedByHeight;

        bool wasVisible = _taggingPanel?.IsVisible == true;
        bool right = PanelDockAvailability.UseRightSide(TaggingPanelSide(layout) == MediaPanelSide.Right);
        int pane = atBottom ? 0 : (right ? 2 : 0);
        bool dockEdgeChanged = previousWide != _useWidePanel && visible != wasVisible
            || visible && wasVisible
            && (atBottom != _panelAtBottom || atTop != _panelAtTop || _taggingPanel is { } currentPanel && Grid.GetColumn(currentPanel) != pane);
        (int Index, double Offset)? gridAnchor = dockEdgeChanged && _viewMode == TaggingViewMode.Grid
            ? _grid.GetVisualDescendants().OfType<MediaTilePanel>().FirstOrDefault()?.CaptureAnchor() : null;
        Vector? listOffset = dockEdgeChanged && _viewMode == TaggingViewMode.List
            ? _list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()?.Offset : null;
        bool reclaimFocus = !visible && (_taggingPanel?.IsKeyboardFocusWithin == true || _panelHandle.IsKeyboardFocusWithin);
        int list = atBottom ? 0 : (right ? 0 : 2);
        double room = Math.Max(Config.MediaPanelWidthMinimum, Bounds.Width - MinimumListWidth - MediaPage.HandleWidth);

        RowDefinitions rows = _panelBody.RowDefinitions;
        ColumnDefinitions columns = _panelBody.ColumnDefinitions;
        HorizontalDockRows tracks = default;
        if (atBottom)
        {
            double height = dockPlan.BottomHeight;
            double editorHeight = MinimumHorizontalEditorHeight + WorkspacePageGrid.TopInset;
            if (_rows.Count > 0 && AdaptiveMediaDockRules.FitsHorizontalContent(Bounds.Width, null)
                && AdaptiveMediaDockRules.MaximumBottomHeight(availableVertical) >= editorHeight)
                height = Math.Max(height, editorHeight);
            _panelDockState.AppliedBottomHeight = height;
            double minimum = Math.Min(AdaptiveMediaDockRules.ContentMinimumHeight,
                Math.Max(0, availableVertical - AdaptiveMediaDockRules.GripHeight - height));
            // At the top the dock sits above the sections header, so the page below stays whole.
            if (atTop) tracks = HorizontalDockRows.ApplyAbove(rows, 1, height, minimum);
            else
            {
                HorizontalDockRows.Restore(rows, 1);
                tracks = HorizontalDockRows.Apply(rows, 1, atTop: false, height, minimum);
            }
            for (int i = 0; i < 3; i++)
            {
                columns[i].MinWidth = 0;
                columns[i].MaxWidth = double.PositiveInfinity;
                columns[i].Width = i == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            }
            Grid.SetRow(_listColumn, tracks.Content);
            Grid.SetColumn(_listColumn, 0);
            Grid.SetRow(_panelHandle, tracks.Grip);
            Grid.SetRowSpan(_panelHandle, 1);
            Grid.SetColumn(_panelHandle, 0);
        }
        else
        {
            _panelDockState.ResetAppliedBottom();
            HorizontalDockRows.Restore(rows, 1);
            Grid.SetRow(_listColumn, 1);
            Grid.SetColumn(_listColumn, list);
            Grid.SetRow(_panelHandle, 0);
            Grid.SetRowSpan(_panelHandle, 2);
            Grid.SetColumn(_panelHandle, 1);
            columns[list].MinWidth = 0;
            columns[list].MaxWidth = double.PositiveInfinity;
            columns[list].Width = new GridLength(1, GridUnitType.Star);
            columns[pane].MinWidth = onSide ? Config.MediaPanelWidthMinimum : 0;
            columns[pane].MaxWidth = onSide ? Math.Min(Config.MediaPanelWidthMaximum, room) : double.PositiveInfinity;
            columns[pane].Width = new GridLength(onSide ? Math.Min(layout.PanelWidth, room) : 0);
            columns[1].Width = new GridLength(onSide ? MediaPage.HandleWidth : 0);
        }
        _listInset.Margin = new Thickness(WorkspacePageGrid.TopInset, 0, WorkspacePageGrid.TopInset, atBottom && !atTop ? 0 : WorkspacePageGrid.TopInset);
        if (_sectionsHeader is { } header)
        {
            if (atTop != _panelAtTop)
                header[!MarginProperty] = new DynamicResourceExtension(atTop
                    ? WorkspaceTokens.InsetPageHeadingBelowDock : WorkspaceTokens.InsetPageHeading);
            Grid.SetColumn(header, list);
            Grid.SetRow(header, atTop ? HorizontalDockRows.FirstHeaderRowBelowDock : 0);
        }
        ConfigurePanelHandleMode(atBottom);
        _panelHandle.IsEnabled = !_panelLayoutLocked;
        _panelHandle.IsVisible = visible && !_panelLayoutLocked;
        _panelAtBottom = atBottom;
        _panelAtTop = atTop;

        if (visible) EnsureTaggingPanel();
        if (_taggingPanel is { } panel)
        {
            Grid.SetRow(panel, atBottom ? tracks.Dock : 0);
            Grid.SetRowSpan(panel, atBottom ? 1 : 2);
            Grid.SetColumn(panel, pane);
            panel.SetBottomStageLocked(_panelLayoutLocked);
            panel.SetDockPlacement(atBottom, Bounds.Width);
            panel.Padding = default;
            double inset = WorkspacePageGrid.TopInset;
            panel.Margin = new Thickness(!onSide || !right ? inset : 0,
                onSide || atTop ? inset : 0, !onSide || right ? inset : 0, atTop ? 0 : inset);
            panel.BorderThickness = default;
            panel.Classes.Set(ToastHost.RightPaneClass, onSide && right);
            panel.Classes.Set(ToastHost.BottomBarClass, atBottom && !atTop);
            panel.Classes.Set(ToastHost.TopBarClass, atTop);
            panel.IsVisible = visible;
            if (visible && !wasVisible)
                MeowChan.Desktop.Motion.CompositionMotion.RevealDock(panel,
                    atTop ? MeowChan.Desktop.Motion.DockEdge.Top
                    : atBottom ? MeowChan.Desktop.Motion.DockEdge.Bottom
                    : right ? MeowChan.Desktop.Motion.DockEdge.Right : MeowChan.Desktop.Motion.DockEdge.Left);
            else if (!visible && wasVisible)
                MeowChan.Desktop.Motion.CompositionMotion.ResetDock(panel);
        }

        UpdatePanelToggle(layout);
        if (gridAnchor is { } keptGrid)
            Dispatcher.UIThread.Post(() =>
            {
                if (!_queueWork.Ended)
                    _grid.GetVisualDescendants().OfType<MediaTilePanel>().FirstOrDefault()?.RestoreAnchor(keptGrid.Index, keptGrid.Offset);
            }, DispatcherPriority.Loaded);
        if (listOffset is { } keptList)
            Dispatcher.UIThread.Post(() =>
            {
                if (!_queueWork.Ended && _list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } scroll)
                    scroll.Offset = new Vector(keptList.X, Math.Clamp(keptList.Y, 0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height)));
            }, DispatcherPriority.Loaded);
        if (reclaimFocus) FocusContent(_panelRow?.Key);
        if (visible && !wasVisible) RebindPanel();
        if (!visible && wasVisible) StopPanel();
    }

    private void CommitPanelWidth()
    {
        if (_panelLayoutLocked || !IsPanelShown || _panelAtBottom || _taggingPanel is not { } panel) return;
        double actual = _panelBody.ColumnDefinitions[Grid.GetColumn(panel)].ActualWidth;
        if (!double.IsFinite(actual) || actual <= 0) return;
        MediaPageLayout layout = GetPanelLayout();
        double displayed = Math.Min(layout.PanelWidth, Bounds.Width - MinimumListWidth - MediaPage.HandleWidth);
        if (Math.Abs(displayed - actual) < 1) return;
        SavePanelWidth?.Invoke(Math.Clamp((int)Math.Round(actual), Config.MediaPanelWidthMinimum, Config.MediaPanelWidthMaximum));
    }

    private ReaderMediaSidebar EnsureTaggingPanel()
    {
        if (_taggingPanel is { } existing) return existing;
        ReaderMediaSidebar panel = _taggingPanel = new(keyboardActions: true, bottomColorLabel: true, keepInlineEditor: true)
        {
            Name = "TaggingPanel", IsVisible = false, Focusable = true, IsTabStop = false,
            TitleKey = "media.layout.panel", EmptyKey = "tagging.page.panel.empty",
            CloseKey = "media.panel.close", ToggleCommandId = PanelCommand, DecisionKeyContext = "tagging",
            ShowPanelHeading = true, EmptyTitleKey = "emptyState.media.noPicture", UseGalleryCursor = true, PixelOwner = PreviewOwner.TaggingSidebar
        };
        panel.UseQuietEmptyState();
        panel.InfoVisibilityChanged += () => _taggingView?.Refresh();
        panel.ReadTagDockPreferences = () => _host.Config.TagDock;
        panel.EnableSideTagDock();
        // The Tagging editor owns the rating and tag controls.
        MediaStageBar stageBar = panel.AttachStageBar("TaggingStageBar", _ => ShowPanelStageMenu(), rate: false, fileOnly: true, post: CreateTaggingPostSection(panel));
        panel.ConfigureStageSections(_host.Config.TaggingSections,
            preferences => SavePanelSetting?.Invoke(config => config.TaggingSections = preferences));
        stageBar.Step = StepTaggingStage;
        stageBar.BindPositionJump(panel, number => SelectTaggingStagePosition(number - 1));
        panel.SingleClickActs = true;
        // r98: the stage beside the editor keeps its own (dragged, remembered) width instead of following each picture's aspect.
        panel.ConfigureBottomStageWidth(() => _host.Config.TaggingPanelStageWidth,
            width => SavePanelStageWidthAsync?.Invoke(width) ?? Task.CompletedTask);
        panel.ConfigureInfo(_panelInfo);
        panel.SidebarVideoSettings = SidebarVideoSettings;
        _taggingDock = new AdaptivePanelDock(panel, panel.HeaderRow, () => _panelBody, () => IsPanelShown,
            TaggingPanelPlacementRoom,
            () => (_panelPlacement is MediaSidebarPlacement.Left or MediaSidebarPlacement.FixedRight
                ? MediaSidebarPlacement.Right : _panelPlacement, TaggingPanelSide(GetPanelLayout())),
            (placement, side) => ApplyPanelPlacement(placement != MediaSidebarPlacement.Right ? placement
                : side == MediaPanelSide.Left ? MediaSidebarPlacement.Left : MediaSidebarPlacement.FixedRight),
            () => _panelLayoutLocked, locked => SetPanelLayoutLock(locked),
            () => panel.Title.Text ?? Texts.T("media.layout.panel"),
            includeLeft: true, namePrefix: "TaggingPanelDrag");
        panel.ConfigureAdaptiveDock(_taggingDock, OpenTaggingViewFromPanel);
        panel.SaveSidebarSetting = update =>
        {
            _panelInfo = panel.CopyBarSettingsTo(_panelInfo);
            SavePanelSetting?.Invoke(update);
        };
        AutomationProperties.SetAutomationId(panel, "TaggingPanel");
        AutomationProperties.SetAutomationId(panel.Frame, "ReaderMediaSidebarFrame");
        AutomationProperties.SetAutomationId(panel.Picture, "ReaderMediaSidebarPicture");
        AutomationProperties.SetAutomationId(panel.Badges, "ReaderMediaSidebarBadges");
        AutomationProperties.SetName(panel, CommandCatalog.Label(PanelCommand));
        panel.Open.Click += (_, _) => OpenPanelGallery();
        panel.PictureActivated += (_, _) => OnPanelPictureActivated();
        panel.GalleryRequested += (_, _) => OpenPanelGallery();
        InstallPanelPictureMenu(panel);
        panel.Close.Click += (_, _) =>
        {
            TagQueueKey? cursor = _panelRow?.Key;
            TogglePanel();
            FocusContent(cursor);
        };
        _panelPointerFocus = PointerFocusReclaim.Attach(panel, () =>
        {
            if (IsPanelShown) FocusContent(PendingPanelCursorKey ?? _panelRow?.Key);
        });
        panel.AddHandler(KeyDownEvent, OnPanelKeyDown, RoutingStrategies.Tunnel);
        panel.Frame.SizeChanged += (_, _) =>
        {
            if (panel.Shown is { } image && ReaderMediaSidebarRules.NeedsLargerDecode(image.PixelSize, PanelTarget(panel), panel.Load.ShownSource))
                QueuePanelFollow(resize: true);
        };
        InitializePanelVideo(panel);
        panel.LocalPictureExposureChanged = OnLocalPanelExposureChanged;
        panel.Localize();
        panel.ShowEmpty();
        _panelBody.Children.Add(panel);
        return panel;
    }

    internal void RestorePanelSections(MediaSectionPreferences preferences) => _taggingPanel?.ConfigureStageSections(preferences);

    private void InstallPanelPictureMenu(ReaderMediaSidebar panel)
    {
        Control frame = panel.Frame;
        PressOpenedContextGate press = new();
        frame.AddHandler(ContextRequestedEvent, (_, e) =>
        {
            if (e.TryGetPosition(frame, out Point _) && press.TryConsume()) e.Handled = true;
        }, RoutingStrategies.Tunnel);
        ContextMenuHost menu = _panelPictureMenu = ContextMenuHost.ForMedia(frame, () =>
        {
            if (!IsPanelShown || _tagBusy || panel.IsShowingStalePicture
                || RowForPanel(_panelRow?.Key) is not { } row || !Queue.Contains(row.Key)
                || PanelMediaKey(row, EntryOf(row.Item)) != _panelMediaKey)
                return null;

            SetContextLead(ActiveList, row);
            FocusContent(row.Key);
            return BuildRowMediaMenu(row, panel);
        }, fallbackFocus: () => FocusContent(_panelRow?.Key),
            acceptSource: source => panel.IsMediaSurfaceSource(source, _panelVideo));
        panel.AddHandler(PointerPressedEvent, (_, e) =>
        {
            press.BeginPress();
            _panelMiddleClick.Cancel();
            if (e.Handled) return;
            Point position = e.GetPosition(panel);
            if (!ContextClick.IsPress(e, panel)
                && e.GetCurrentPoint(panel).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed
                && _panelVideo?.Player is { } livePlayer
                && e.Source is Visual source && (ReferenceEquals(source, livePlayer) || livePlayer.IsVisualAncestorOf(source))
                && IsCurrentPanelMediaSurface(panel, source, position))
            {
                panel.Frame.Focusable = true;
                panel.Frame.Focus();
            }
            if (IsPanelShown && !_tagBusy && _panelFileAvailable == true && _panelRow is { } middleRow
                && MiddleClickTracker.IsPress(e, panel)
                && IsCurrentPanelMediaSurface(panel, e.Source, position))
                _panelMiddleClick.Pressed(middleRow);
            if (!ContextClick.IsPress(e, panel) || !panel.IsMediaSurfaceSource(e.Source, _panelVideo)) return;
            press.MenuOpenedByPress(ContextClick.Button(e, panel));
            e.Handled = true;
            if (IsCurrentPanelMediaSurface(panel, e.Source, position)) menu.Show(atPointer: true);
        }, RoutingStrategies.Tunnel);
        panel.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (!MiddleClickTracker.IsRelease(e)) return;
            TaggingQueueRow? row = !e.Handled && IsPanelShown && !_tagBusy && _panelFileAvailable == true
                && IsCurrentPanelMediaSurface(panel, MiddleClickTracker.HitAt(e, panel), e.GetPosition(panel))
                && RowForPanel(_panelRow?.Key) is { } current && ReferenceEquals(current, _panelRow) && Queue.Contains(current.Key)
                && PanelMediaKey(current, EntryOf(current.Item)) == _panelMediaKey
                && RowsAllowed([current])
                ? current : null;
            if (!_panelMiddleClick.Released(row) || row == null) return;
            e.Handled = true;
            OpenActions.Start(() => Leaving(OpenExternal, row.Item), "tagging.panel.middleClick");
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        frame.AddHandler(PointerReleasedEvent, (_, e) => press.Released(e.InitialPressMouseButton),
            RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private bool IsCurrentPanelMediaSurface(ReaderMediaSidebar panel, object? source, Point position) =>
        _panelVideo?.Player is { } livePlayer
            && source is Visual visual && (ReferenceEquals(visual, livePlayer) || livePlayer.IsVisualAncestorOf(visual))
            ? !panel.IsShowingStalePicture && _panelRow is { } row
                && _panelVideo.IsPlayerFor(livePlayer, PanelVideoKey(EntryOf(row.Item)))
            : panel.IsCurrentMediaSurface(source, position, _panelVideo);

    // r93: a click on the stage is one step larger (the gallery), as on every stage; Space and the play button play on the stage.
    private void OnPanelPictureActivated() => OpenPanelGallery();

    private bool ShowPanelStageMenu()
    {
        if (_panelPictureMenu is not { } menu || !IsPanelShown) return false;
        menu.Show();
        return true;
    }

    /// <summary>‹ ›: the previous or next row of the queue; the list and the stage stay in step.</summary>
    private void StepTaggingStage(int delta)
    {
        int index = _panelRow is { } current ? PanelIndex(current.Key) : -1;
        SelectTaggingStagePosition(index < 0 ? 0 : index + Math.Sign(delta));
    }

    private void SelectTaggingStagePosition(int target)
    {
        if (_queueWork.Ended || _tagBusy || !IsPanelShown || target < 0 || target >= _rows.Count) return;
        TaggingQueueRow row = _rows[target];
        if (_panelRow?.Key == row.Key) return;
        ListBox list = ActiveList;
        list.SelectedItems?.Clear();
        list.SelectedItem = row;
        list.ScrollIntoView(row);
        CancelPanelFollow();
        _panelThrottle.Reset();
        SetPanelTarget(row);
    }

    private void PresentTaggingStagePosition(GalleryTagPanelPosition? position)
    {
        if (_taggingPanel?.StageBar is not { } bar) return;
        if (position is not { } at) { bar.SetPosition(0, 0, null); return; }
        bar.SetPosition(at.Number, at.Count, MediaPositionText.Long(at), _panelRow?.Key);
    }

    private int PanelIndex(TagQueueKey key)
    {
        for (int index = 0; index < _rows.Count; index++)
            if (_rows[index].Key == key) return index;
        return -1;
    }

    private TaggingQueueRow? RowForPanel(TagQueueKey? key)
    {
        int index = key is { } value ? PanelIndex(value) : -1;
        return index >= 0 ? _rows[index] : null;
    }

    private TaggingQueueRow? PanelCursor() =>
        RowForPanel(FocusedResultKey()) ?? Lead ?? _rows.FirstOrDefault(row => row.Next) ?? _rows.FirstOrDefault();

    // A sidebar action can run while the panel still shows the previous row.
    private TagQueueKey? PendingPanelCursorKey => _panelThrottle.Pending ? _panelWanted?.Key : null;

    private void RebindPanel()
    {
        if (!IsPanelShown || _tagBusy) return;
        TaggingQueueRow? row = RowForPanel(_panelWanted?.Key) ?? PanelCursor();
        CancelPanelFollow();
        _panelThrottle.Reset();
        SetPanelTarget(row);
    }

    private void QueuePanelFollow(bool resize = false)
    {
        if (_rendering || _tagBusy || !IsPanelShown) return;
        _panelResizePending |= resize;
        _panelCursorPending |= !resize;
        // A rating refresh rebinds the rows and restores the cursor. By the time the
        // input post runs, focus may already have moved to that file's tag editor.
        if (!resize) _queuedPanelCursor = FocusedResultKey();
        if (_panelFollowsPosted) return;
        _panelFollowsPosted = true;
        Dispatcher.UIThread.Post(FollowPanel, DispatcherPriority.Input);
    }

    private void FollowPanel()
    {
        _panelFollowsPosted = false;
        bool resizing = _panelResizePending;
        bool followCursor = _panelCursorPending;
        TagQueueKey? cursor = _queuedPanelCursor;
        _panelResizePending = _panelCursorPending = false;
        _queuedPanelCursor = null;
        if ((!resizing && !followCursor) || _rendering || _tagBusy || !IsPanelShown) return;

        TaggingQueueRow? pending = RowForPanel(_panelWanted?.Key);
        TaggingQueueRow? wanted = followCursor
            ? RowForPanel(FocusedResultKey() ?? cursor) ?? (_panelThrottle.Pending ? pending : null) ?? PanelCursor()
            : pending ?? RowForPanel(_panelRow?.Key) ?? PanelCursor();
        if (!resizing && wanted?.Key == _panelWanted?.Key && wanted?.Key == _panelRow?.Key) return;
        if (wanted?.Key != _panelWanted?.Key)
        {
            CancelPanelLoad();
            OfferPanelVideo(null);
            _panelVideoOfferWithdrawn = true;
        }
        _panelWanted = wanted;
        long now = PanelMilliseconds();
        if (_panelThrottle.Request(now))
        {
            CancelPanelFollow();
            SetPanelTarget(wanted);
        }
        else if (_panelFollowDelay == null)
        {
            long wait = _panelThrottle.Remaining(now);
            OpenActions.Start(() => FollowPanelAfterDelayAsync(wait), "tagging.panel.follow");
        }
    }

    private long PanelMilliseconds() => (long)PanelClock.GetElapsedTime(0, PanelClock.GetTimestamp()).TotalMilliseconds;

    private async Task FollowPanelAfterDelayAsync(long milliseconds)
    {
        // Owned by the field: whoever takes it out of the field (here, a cancel or Dispose) disposes it.
        CancellationTokenSource delay = new();
        CancellationToken stopped = delay.Token;
        _panelFollowDelay = delay;
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(milliseconds), PanelClock, stopped);
            if (!ReferenceEquals(_panelFollowDelay, delay) || _tagBusy || !IsPanelShown) return;
            if (_panelThrottle.Tick(PanelMilliseconds())) SetPanelTarget(_panelWanted);
        }
        catch (OperationCanceledException) when (stopped.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_panelFollowDelay, delay))
            {
                _panelFollowDelay = null;
                delay.Dispose();
            }
        }
    }

    private void CancelPanelFollow()
    {
        CancellationTokenSource? delay = _panelFollowDelay;
        _panelFollowDelay = null;
        delay?.Cancel();
        delay?.Dispose();
    }

    private static DispatcherTimer PanelTimer(Action action)
    {
        DispatcherTimer timer = new();
        timer.Tick += (_, _) => { timer.Stop(); action(); };
        return timer;
    }

    internal void StopPanel()
    {
        _panelPictureMenu?.Close();
        _panelMiddleClick.Cancel();
        CancelPanelLoad();
        CancelPanelFollow();
        _panelAnnounceTimer?.Stop();
        _panelThrottle.Reset();
        _panelRow = _panelWanted = null;
        ResetTaggingThreadTitle();
        _panelMediaKey = null;
        _panelFileAvailable = null;
        _panelResizePending = _panelCursorPending = false;
        _queuedPanelCursor = null;
        _taggingPanel?.InvalidateTagEditor();
        ResetPanelLocalPreview();
        OfferPanelVideo(null);
        _taggingPanel?.ShowEmpty();
        PresentTaggingStagePosition(null);
        _taggingPanel?.SetBooruPictureTreatment(BooruPreviewTreatment.Show, resetReveal: true);
        _ = ReleasePanelVideos();
    }

    /// <summary>Releases previews and the cached queue key resolver while the main window is hidden.</summary>
    internal void ReleaseHiddenState()
    {
        if (_queueWork.Ended) return;
        StopPanel();
        _thumbnails.Clear();
        ReleaseKeyResolver();
    }

    /// <summary>Restores the panel's preview when returning from the tray or minimize if nothing is shown yet.</summary>
    internal void ResumeVisiblePanel()
    {
        if (_queueWork.Ended) return;
        Refresh();
        PrepareTaggingPreviews();
        if (!IsPanelShown || _taggingPanel is { Load.HasPicture: true } or { Load.Awaiting: true }) return;
        RebindPanel();
    }

    private void CancelPanelLoad()
    {
        _taggingPanel?.Load.Cancel();
        CancelPanelLoadSource();
    }

    private void CancelPanelLoadSource()
    {
        Action? cancel = _cancelPanelLoading;
        _cancelPanelLoading = null;
        cancel?.Invoke();
        // LoadTaggingPanelAsync owns disposal of its CancellationTokenSource once the decode unwinds.
    }

    private void SetPanelTarget(TaggingQueueRow? row)
    {
        if (_taggingPanel is not { } panel) return;
        _panelWanted = _panelRow = row;
        if (row == null)
        {
            bool hadMedium = _panelMediaKey != null;
            StopPanel();
            if (hadMedium) AnnouncePanel(Texts.T("tagging.page.panel.empty"));
            return;
        }

        MediaLibraryEntry entry = EntryOf(row.Item);
        string key = PanelMediaKey(row, entry);
        bool changed = key != _panelMediaKey;
        BooruPreviewTreatment treatment = TaggingPreviewTreatment(entry);
        if (changed)
        {
            _panelPictureMenu?.Close();
            _panelMiddleClick.Cancel();
            CancelPanelLoad();
            _panelMediaKey = key;
            _panelFileAvailable = null;
            panel.SetImageVerification(true);
            panel.ShowPlaceholder(treatment == BooruPreviewTreatment.Hide ? string.Empty : Texts.T("reader.sidebar.loading"));
        }
        // Clear the previous picture before changing the mask. A clear target must never unmask the outgoing picture.
        panel.SetBooruPictureTreatment(treatment, resetReveal: changed,
            canReveal: treatment == BooruPreviewTreatment.Blur
                ? () => IsPanelShown && _panelMediaKey == key && TaggingPreviewTreatment(entry) == BooruPreviewTreatment.Blur
                : null);
        BindPanelLocalPreview(panel, row, entry, key, treatment);

        GalleryTagPanelPosition position = DescribePanel(panel, row, entry, key);
        PresentTaggingStagePosition(position);
        if (changed || _panelVideoOfferWithdrawn) OfferPanelVideo(row);
        _panelVideoOfferWithdrawn = false;
        if (changed) AnnouncePanel(Texts.T("media.panel.region", position.Number, position.Count, row.Name));
        if (treatment == BooruPreviewTreatment.Hide)
        {
            // r98: no picture is decoded for a hidden preview, but rating and tags still need the saved file checked. Before, the check
            // only ran inside the picture load, so such entries stayed "loading" and the tag field never came.
            if (_panelFileAvailable == null) VerifyHiddenPanelFile(panel, entry, key);
            return;
        }
        if (panel.Load.Awaiting || _panelFileAvailable == false) return;
        (double Width, double Height) target = PanelTarget(panel);
        ReaderMediaLoadTicket ticket = panel.Load.Begin(key, target);
        if (ticket.UpToDate) return;
        OpenActions.Start(() => LoadTaggingPanelAsync(panel, entry, key, ticket, target, treatment), "tagging.panel.load");
    }

    private string? _panelVerifying;

    private void VerifyHiddenPanelFile(ReaderMediaSidebar panel, MediaLibraryEntry entry, string key)
    {
        if (_panelVerifying == key || entry.Directory is not { } directory) return;
        _panelVerifying = key;
        OpenActions.Start(VerifyAsync, "tagging.panel.verify");

        async Task VerifyAsync()
        {
            CancellationToken token = _lifetime.Token;
            bool verified = false;
            try
            {
                verified = await Task.Run(async () =>
                {
                    MediaAssetSnapshot snapshot = await OpenPanelManifestAsync(directory, token).ConfigureAwait(false);
                    MediaAssetReference? matching = MediaTileThumbnails.Matching(snapshot, entry);
                    if (matching == null || !File.Exists(matching.Path)) return false;
                    await using Stream original = await snapshot.OpenVerifiedReadAsync(matching.AssetId, token).ConfigureAwait(false);
                    return true;
                }, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                Serilog.Log.Debug(error, "Could not verify the hidden tagging panel file");
            }
            finally
            {
                if (_panelVerifying == key) _panelVerifying = null;
            }
            if (_queueWork.Ended || !IsPanelShown || _panelMediaKey != key || _panelFileAvailable != null || _panelRow is not { } row) return;
            _panelFileAvailable = verified;
            if (!verified)
            {
                panel.SetImageVerification(false);
                panel.InvalidateTagEditor();
            }
            DescribePanel(panel, row, entry, key);
        }
    }

    private static string PanelMediaKey(TaggingQueueRow row, MediaLibraryEntry entry) =>
        string.Join("\n", row.Key, entry.Sha256, entry.Length, entry.Variant, entry.AttachmentRevisionKey);

    private string? _panelLocalPreviewTarget;

    private void ResetPanelLocalPreview()
    {
        if (_panelLocalPreviewTarget is null) return;
        _panelLocalPreviewTarget = null;
        _taggingPanel?.BindLocalPicture(null);
    }

    private void BindPanelLocalPreview(ReaderMediaSidebar panel, TaggingQueueRow row, MediaLibraryEntry entry, string key,
        BooruPreviewTreatment treatment)
    {
        if (_localPreviewPolicy is null || treatment != BooruPreviewTreatment.Show)
        {
            ResetPanelLocalPreview();
            return;
        }
        if (_panelLocalPreviewTarget == key) return;
        _panelLocalPreviewTarget = key;
        GalleryAssetKey? asset = entry.Directory is { } directory && entry.AssetId is { } id
            ? new GalleryAssetKey(entry.Thread, directory, id) : null;
        LocalPreviewIdentity identity = new(asset, entry is { Sha256: { } sha, Length: { } length }
            ? new LocalPreviewVersion(sha, length) : null);
        panel.BindLocalPicture(new LocalPreviewBinding(identity, treatment,
            () => IsPanelShown && _panelRow?.Key == row.Key && _panelMediaKey == key && _panelFileAvailable != false
                && TaggingPreviewTreatment(entry) == BooruPreviewTreatment.Show), _panelVideo);
    }

    private void OnLocalPanelExposureChanged()
    {
        if (_taggingPanel?.IsLocalPictureExposed == false)
        {
            _panelVideo?.Player?.DismissScrubPreview();
            CancelPanelAutoplay();
        }
        else if (_panelRow is { } row) OfferPanelVideo(row);
    }

    private GalleryTagPanelPosition DescribePanel(ReaderMediaSidebar panel, TaggingQueueRow row, MediaLibraryEntry entry, string key)
    {
        GalleryTagPanelPosition position = new(PanelIndex(row.Key) + 1, _rows.Count, More: false);
        PixelSize? source = panel.Load.ShownKey == key ? panel.Load.ShownSource : null;
        string? blocked = PanelTagBlocked(entry);
        panel.OpenTagsAsync = blocked == null ? (anchor, token) => TagRowAsync(row, anchor, token) : null;
        panel.Describe(string.Empty, row.Name,
            source is { } size ? MediaFactGrid.FormatDimensions(size.Width, size.Height) : string.Empty, OpenGallery != null,
            threadPosition: position, savedBytes: entry.Length, mediumKey: key);
        DescribeTaggingThreadTitle(panel, row);
        panel.SetSourceFacts(TaggingQueueView.SourceText(row.Item, _taggingPanelTitle), null, TimestampText.Detail(entry.PostedAt), entry.Length, null, null,
            provenance: MediaProvenanceText.Summary(null, entry.IsPreviewOnly), hash: entry.Sha256, previewOnly: entry.IsPreviewOnly);
        RefreshPanelActions();
        return position;
    }

    private (double Width, double Height) PanelTarget(ReaderMediaSidebar panel)
    {
        Size frame = panel.Frame.Bounds.Size;
        if (frame.Width < 1 || frame.Height < 1)
            frame = _panelAtBottom
                ? new Size(Math.Max(1, Bounds.Width * 0.45), _panelDockState.CurrentBottomHeight(_panelDockHeight))
                : new Size(Config.MediaPanelWidthDefault, Math.Max(1, Bounds.Height));
        return ReaderMediaSidebarRules.PhysicalTarget(frame, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
    }

    private async Task LoadTaggingPanelAsync(ReaderMediaSidebar panel, MediaLibraryEntry entry, string key, ReaderMediaLoadTicket ticket,
        (double Width, double Height) target, BooruPreviewTreatment treatment)
    {
        // The field holds the newest load for cancelling; each load disposes its own source when it ends.
        using CancellationTokenSource loading = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        CancellationToken stopped = loading.Token;
        Action cancel = loading.Cancel;
        _cancelPanelLoading = cancel;
        long boundaryRevision = Volatile.Read(ref _booruPreviewRevision);
        bool providerPreview = entry.BooruPostId != null || BooruMediaIdentity.IsBooruThread(entry.Thread);
        bool Current() => IsPanelShown && panel.Load.IsCurrent(ticket.Request)
            && (!providerPreview || boundaryRevision == Volatile.Read(ref _booruPreviewRevision))
            && TaggingPreviewTreatment(entry) == treatment;
        ReaderMediaSidebarImageLoad request = new(panel, key, ticket, _panelFit, Current, stopped);
        try
        {
            await request.RunAsync(ReadContentAsync, picture =>
            {
                if (picture.Source is { } size) panel.SetDetail(MediaFactGrid.FormatDimensions(size.Width, size.Height));
                // The first decode may have started before a drag enlarged the frame. Retry only for a larger target.
                var needed = PanelTarget(panel);
                if ((needed.Width > target.Width || needed.Height > target.Height)
                    && ReaderMediaSidebarRules.NeedsLargerDecode(picture.Bitmap.PixelSize, needed, picture.Source))
                    QueuePanelFollow(resize: true);
            });
        }
        finally
        {
            if (ReferenceEquals(_cancelPanelLoading, cancel)) _cancelPanelLoading = null;
        }

        async Task<ReaderMediaSidebarContent> ReadContentAsync(CancellationToken token)
        {
            bool verified = false;
            try
            {
                var (manifest, asset) = await Task.Run(async () =>
                {
                    MediaAssetSnapshot snapshot = await OpenPanelManifestAsync(entry.Directory!, token).ConfigureAwait(false);
                    MediaAssetReference? matching = MediaTileThumbnails.Matching(snapshot, entry);
                    return (snapshot, matching != null && File.Exists(matching.Path) ? matching : null);
                }, token);
                if (asset == null)
                    return new ReaderMediaSidebarContent.Unavailable("archive.notSaved");
                if (entry.Kind == SavedMediaKind.Image)
                {
                    GalleryEntry saved = new(new GalleryAssetKey(entry.Thread, manifest.Directory, asset.AssetId),
                        manifest, asset, null, null, !asset.IsCurrent, entry.Unassigned);
                    return await request.ReadImageAsync(saved, new(target.Width, target.Height), token, value => verified = value,
                        DecodePanelImageForTests);
                }
                // A saved video can be rated even if it has no previewable poster.
                await Task.Run(async () =>
                {
                    await using Stream original = await manifest.OpenVerifiedReadAsync(asset.AssetId, token).ConfigureAwait(false);
                }, token);
                verified = true;
                Bitmap? poster = null;
                if (entry.Kind == SavedMediaKind.Video)
                {
                    int width = (int)target.Width, height = (int)target.Height;
                    poster = await MediaTileThumbnails.LoadPosterAsync(manifest, asset, _thumbnails.PosterCacheDirectory, width, height,
                        MediaTileThumbnails.PosterKey(asset, width, height), token, prioritizeInput: true);
                    if (Current() && !token.IsCancellationRequested && treatment == BooruPreviewTreatment.Show)
                        panel.SetBottomVideoEntry(key, new(new(entry.Thread, manifest.Directory, asset.AssetId),
                            manifest, asset, null, null, !asset.IsCurrent, entry.Unassigned));
                }
                return poster == null ? new ReaderMediaSidebarContent.Unavailable("reader.sidebar.unavailable")
                    : new ReaderMediaSidebarContent.Picture(poster, MediaTileThumbnails.Release, Playable: treatment == BooruPreviewTreatment.Show);
            }
            finally
            {
                if (Current() && !token.IsCancellationRequested && _panelFileAvailable != verified && _panelRow is { } row)
                {
                    _panelFileAvailable = verified;
                    if (!verified)
                    {
                        panel.SetImageVerification(false);
                        panel.InvalidateTagEditor();
                    }
                    DescribePanel(panel, row, entry, key);
                }
            }
        }
    }

    private void AnnouncePanel(string text)
    {
        _panelAnnouncement = text;
        DispatcherTimer timer = _panelAnnounceTimer ??= PanelTimer(() =>
        {
            if (!IsPanelShown || _taggingPanel is not { } panel) return;
            panel.Announce(_panelAnnouncement);
            AutomationProperties.SetName(panel, CommandCatalog.Label(PanelCommand));
        });
        timer.Stop();
        timer.Interval = TimeSpan.FromMilliseconds(ReaderMediaSidebarRules.AnnounceDelayMs);
        timer.Start();
    }
}
