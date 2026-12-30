using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.Motion;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan;

public partial class MainWindow
{
    internal ReaderMediaSidebar? InspectorMediaStage { get; private set; }
    internal ReaderInlineVideoSlot? InspectorMediaStageVideo { get; private set; }
    // r93: a video handed over from the Posts stage before the Media stage existed.
    private InlineVideoResume? _pendingInspectorStageResume;
    private MediaStageBar? _inspectorStageBar;
    private Button? _inspectorStageRate, _inspectorStageGallery, _inspectorStageMore;
    private ArchiveFavoriteButton? _inspectorStageFavorite;
    private (int Index, int Count)? _lastInspectorMediaPosition;
    private ScrollViewer? _inspectorStagePost;
    private Grid? _inspectorStageSurface;
    private MediaInfoSection? _inspectorStageDrawerPost;
    private bool _inspectorStageFactsExpanded = true;
    private bool _inspectorStageInfoHidden, _inspectorStageInfoFits;
    private GalleryEntry? _inspectorStagePostEntry;
    private ContextMenuHost? _inspectorStageMenu;
    private readonly MiddleClickTracker _inspectorStageMiddleClick = new();
    private readonly WheelSteps _inspectorStageWheel = new();
    private DispatcherTimer? _inspectorMediaStageUpdate;
    private readonly ThumbnailDecodeGate _inspectorStagePreviewGate = new(1);
    private InspectorVideoPosters? _inspectorStageVideoPosters;
    private GalleryEntry? _inspectorStagedEntry;
    private bool _inspectorStageGalleryOpening;
    private GalleryFitPreferences _inspectorStageFit;
    private (string Key, double Width, double Height)? _inspectorStageAttempt;
    private int _inspectorStageDragStartPercent;
    private (int Share, bool Manual) _stageBeforeDrag;
    private int _inspectorStageDragPercent;
    private double _inspectorStageDragStartWidth;
    private bool _inspectorStageDragBottom, _inspectorStageDragBeside, _inspectorStageDragOnRight, _inspectorStageBeside, _inspectorStageOnRight;
    private bool _inspectorStageDragging, _inspectorStageDragChanged;
    private bool _inspectorMediaDockPlacementPending;
    private bool _inspectorStageTransitionQueued;
    private int _inspectorStagePendingVisit;
    private (int Index, double Offset)? _inspectorStagePendingAnchor;
    private bool _inspectorStagePendingReveal;
    private bool _inspectorStagePendingFocus;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213", Justification = "The running picture load owns and disposes its request.")]
    private CancellationTokenSource? _inspectorStageLoad;

    private DispatcherTimer? _inspectorVideoHoverTimer;
    private (Panel Frame, GalleryEntry Entry)? _inspectorVideoHoverTarget;
    private (Panel Frame, Panel Host, ReaderInlineVideoSlot Slot)? _inspectorVideoHover;
    private Task _inspectorVideoHoverRelease = Task.CompletedTask;

    internal static bool InspectorStageFits(bool bottom, double tabWidth, double tabHeight) => bottom
        ? tabHeight >= Config.InspectorStageBottomMinimumHeight
            && tabWidth >= Config.InspectorStageBottomMinimumWidth
        : tabHeight >= Config.InspectorStageRightMinimumHeight
            && tabWidth >= Config.InspectorStageRightMinimumWidth;

    private void InitializeInspectorMediaStage()
    {
        InspectorMediaGrid.PreviewSelectionChanged += () =>
        {
            EndInspectorVideoHover(resumeStage: false);
            if (InspectorMediaStageHost.IsVisible && InspectorMediaGrid.PreviewIndex >= 0)
                _inspectorStagePendingAnchor = null;
            UpdateInspectorMediaLayout();
        };
        InspectorMediaGrid.VideoHovered = RequestInspectorVideoHover;
        InspectorMediaGrid.VideoHoverEnded = frame =>
        {
            if (_inspectorVideoHoverTarget is { } target && ReferenceEquals(frame, target.Frame))
                EndInspectorVideoHover();
        };
        AutomationProperties.SetAutomationId(InspectorMediaStageGrip, InspectorMediaStageGrip.Name);
        InspectorMediaStageGrip.ResizeStarted = () =>
        {
            bool bottom = _downloadsDetailsAtBottom;
            _inspectorStageDragBottom = bottom;
            _inspectorStageDragging = true;
            _inspectorStageDragChanged = false;
            _inspectorStageDragBeside = _inspectorStageBeside;
            _inspectorStageDragOnRight = _inspectorStageOnRight;
            _stageBeforeDrag = (_config.InspectorStageBottomPercent, _config.InspectorStageBottomPercentManual);
            _inspectorStageDragStartPercent = _inspectorStageDragPercent = bottom && _inspectorStageBeside
                ? HorizontalStagePercent(InspectorMediaGrid.PreviewSelection) : _config.InspectorStagePercent(bottom, !_inspectorStageBeside);
            if (_inspectorStageBeside)
            {
                double total = InspectorMediaContent.Bounds.Width - DetailsDockRules.Grip;
                var (minStage, minOther) = InspectorStageBesideMinimums(bottom, _inspectorStageOnRight);
                _inspectorStageDragStartWidth = ThreadPreviewRules.EffectiveBesideStageWidth(
                    total, _inspectorStageDragStartPercent, minStage, minOther);
            }
        };
        InspectorMediaStageGrip.ResizeMoved = delta =>
        {
            if (!_inspectorStageDragging || _downloadsDetailsAtBottom != _inspectorStageDragBottom
                || _inspectorStageBeside != _inspectorStageDragBeside
                || _inspectorStageOnRight != _inspectorStageDragOnRight)
            {
                CancelInspectorStageDrag();
                return;
            }
            bool bottom = _inspectorStageDragBottom;
            double total = (_inspectorStageBeside ? InspectorMediaContent.Bounds.Width : InspectorMediaContent.Bounds.Height) - DetailsDockRules.Grip;
            if (total <= 0) return;
            double signedDelta = _inspectorStageDragOnRight ? -delta : delta;
            int? next;
            if (_inspectorStageBeside)
            {
                var (minStage, minOther) = InspectorStageBesideMinimums(bottom, _inspectorStageDragOnRight);
                int current = bottom ? HorizontalStagePercent(InspectorMediaGrid.PreviewSelection) : _config.InspectorStagePercent(bottom);
                next = ThreadPreviewRules.DragBesideStagePercent(total, _inspectorStageDragStartWidth, signedDelta,
                    _inspectorStageDragStartPercent, current, minStage, minOther,
                    Config.InspectorStagePercentMinimum, Config.InspectorStagePercentMaximum);
            }
            else next = InspectorDividerPercent(_inspectorStageDragStartPercent, signedDelta, total);
            if (next is not int percent) return;
            if (bottom && _inspectorStageBeside && percent == _inspectorStageDragStartPercent)
            {
                _inspectorStageDragChanged = false;
                SetInspectorStagePercent(true, _stageBeforeDrag.Share, _stageBeforeDrag.Manual);
                return;
            }
            SetInspectorStagePercent(bottom, percent);
            _inspectorStageDragPercent = _config.InspectorStagePercent(bottom, !_inspectorStageBeside);
            _inspectorStageDragChanged = _inspectorStageDragPercent != _inspectorStageDragStartPercent;
        };
        InspectorMediaStageGrip.ResizeCompleted = () =>
        {
            bool active = _inspectorStageDragging && _downloadsDetailsAtBottom == _inspectorStageDragBottom
                && _inspectorStageBeside == _inspectorStageDragBeside
                && _inspectorStageOnRight == _inspectorStageDragOnRight;
            bool bottom = _inspectorStageDragBottom;
            bool changed = _inspectorStageDragChanged;
            _inspectorStageDragging = false;
            _inspectorStageDragChanged = false;
            if (!active || !changed) return;
            SetInspectorStagePercent(bottom, _inspectorStageDragPercent);
            SaveInspectorStagePercent(bottom);
        };
        InspectorMediaStageGrip.ResizeKey = ResizeInspectorStageWithKey;
        InspectorMediaStageGrip.ResetRequested = () => ResizeInspectorStageWithKey(Key.Enter);
    }

    private void LocalizeInspectorMediaStage()
    {
        InspectorMediaStageGrip.SetText(Texts.T("detail.stageResize"), Texts.T("detail.stageResizeHint"));
        if (InspectorMediaStage is { } stage)
        {
            stage.Localize();
            CommandBindings.Apply(stage.Open, "gallery.open", iconOnly: true);
            AutomationProperties.SetHelpText(stage,
                Texts.T(InspectorMediaStageVideo?.IsOffered == true ? "detail.stageVideoHint" : "detail.stageKeys"));
        }
        _lastInspectorMediaPosition = null;
        PresentInspectorStageBar();
        PresentInspectorMediaPosition();
    }

    private void UpdateInspectorMediaLayout()
    {
        bool previewVisible = InspectorPreviewSlot.IsEffectivelyVisible && CanShowInspectorPreviews();
        bool tabVisible = ActiveInspectorTab == InspectorDetailTab.Media
            && InspectorMediaBody.IsEffectivelyVisible && previewVisible;
        bool wasShowing = InspectorMediaStageHost.IsVisible || InspectorMediaStageGrip.IsVisible;
        bool gridInSplitSlot = Grid.GetRow(InspectorMediaGrid) != 0 || Grid.GetColumn(InspectorMediaGrid) != 0
            || Grid.GetColumn(InspectorMediaStageHost) != 0
            || InspectorMediaContent.ColumnDefinitions[2].Width.Value > 0
            || InspectorMediaContent.RowDefinitions[2].Height.Value > 0;
        if (!tabVisible && !wasShowing && !gridInSplitSlot) return;
        // The current slot still has the size of the old dock until the new placement is arranged.
        if (_inspectorMediaDockPlacementPending && tabVisible && wasShowing && _inspectorStagedEntry is { } current
            && ReferenceEquals(InspectorMediaGrid.PreviewSelection, current) && CanPresentInspectorStage(current)) return;

        bool bottom = _downloadsDetailsAtBottom;
        Size slotSize = InspectorPreviewSlot.Bounds.Size;
        bool fits = tabVisible && InspectorStageFits(bottom, slotSize.Width, InspectorListHeight);
        bool hasSelection = InspectorMediaGrid.IsVisible && InspectorMediaGrid.PreviewSelection != null;
        bool showStage = fits && hasSelection;
        bool wasSplit = wasShowing || gridInSplitSlot;
        bool returnFocus = !showStage && (InspectorMediaStageHost.IsKeyboardFocusWithin || InspectorMediaStageGrip.IsFocused);
        (int Index, double Offset)? scrollAnchor = wasSplit != showStage ? InspectorMediaGrid.CaptureScrollAnchor() : null;

        var columns = InspectorMediaContent.ColumnDefinitions;
        var rows = InspectorMediaContent.RowDefinitions;
        bool beside = showStage && (bottom || ThreadPreviewRules.FitsBeside(slotSize.Width));
        bool above = showStage && !beside;
        bool stageOnRight = beside && !_downloadsDetailsOnLeft;
        if (_inspectorStageDragging && (!showStage || bottom != _inspectorStageDragBottom
            || beside != _inspectorStageDragBeside || stageOnRight != _inspectorStageDragOnRight))
            CancelInspectorStageDrag();
        _inspectorStageBeside = beside;
        _inspectorStageOnRight = stageOnRight;
        bool rightSideBySide = beside && !bottom && stageOnRight;
        columns[0].MinWidth = beside ? (rightSideBySide ? ThreadPreviewRules.SplitPostsMinimum : Config.InspectorStageMinimumPaneWidth) : 0;
        columns[2].MinWidth = beside ? (rightSideBySide ? ThreadPreviewRules.SplitMediaMinimum : Config.InspectorStageMinimumPaneWidth) : 0;
        columns[1].Width = new GridLength(beside ? DetailsDockRules.Grip : 0);
        ApplyInspectorStageShare(beside: true, split: beside);

        rows[0].MinHeight = above ? Config.InspectorStageMinimumPaneHeight : 0;
        rows[2].MinHeight = above ? InspectorMediaGrid.MinimumRowSpace(slotSize.Width, slotSize.Height,
            _config.InspectorTileMinimumEdge, _config.InspectorTileMaximumEdge) : 0;
        rows[1].Height = new GridLength(above ? DetailsDockRules.Grip : 0);
        ApplyInspectorStageShare(beside: false, split: above);

        OrderInspectorMediaChildren(stageOnRight);

        Grid.SetRow(InspectorMediaStageHost, 0);
        Grid.SetColumn(InspectorMediaStageHost, stageOnRight ? 2 : 0);
        Grid.SetRow(InspectorMediaStageGrip, above ? 1 : 0);
        Grid.SetColumn(InspectorMediaStageGrip, beside ? 1 : 0);
        InspectorMediaStageGrip.Orientation = beside ? Orientation.Vertical : Orientation.Horizontal;
        InspectorMediaStageGrip.ResizeDirection = beside ? GridResizeDirection.Columns : GridResizeDirection.Rows;
        InspectorMediaStageGrip.IsVisible = showStage;

        Grid.SetRow(InspectorMediaGrid, above ? 2 : 0);
        Grid.SetColumn(InspectorMediaGrid, beside && !stageOnRight ? 2 : 0);
        InspectorMediaStageHost.Margin = default;
        if (tabVisible)
        {
            double span = slotSize.Width - DetailsDockRules.Grip;
            FitInspectorHeadBesideStage(bottom && !_downloadsDetailsFullHeight && stageOnRight && !InspectorMediaNotice.IsVisible
                ? ThreadPreviewRules.EffectiveBesideStageWidth(span, HorizontalStagePercent(InspectorMediaGrid.PreviewSelection),
                    Config.InspectorStageMinimumPaneWidth, Config.InspectorStageMinimumPaneWidth) : 0);
        }
        InspectorMediaGrid.Height = double.NaN;
        InspectorMediaGrid.VerticalAlignment = VerticalAlignment.Stretch;

        if (showStage)
        {
            if (!_config.ReaderHoverVideoAutoplay) EndInspectorVideoHover();
            PrepareInspectorMediaStage();
            InspectorMediaStageHost.IsVisible = true;
            InspectorMediaStage!.SetDockPlacement(bottom, InspectorMediaStageHost.Bounds.Width);
            RefreshInspectorStagedEntry();
        }
        else StopInspectorMediaStage();

        if (wasSplit != showStage)
            QueueInspectorStageTransitionSync(scrollAnchor, revealSelection: showStage, returnFocus);
    }

    private void CancelInspectorStageDrag()
    {
        bool revert = _inspectorStageDragging && _inspectorStageDragChanged;
        int startPercent = _inspectorStageDragStartPercent;
        bool startBottom = _inspectorStageDragBottom;
        bool startStacked = !_inspectorStageDragBeside;
        _inspectorStageDragging = false;
        _inspectorStageDragChanged = false;
        InspectorMediaStageGrip.CancelDrag();
        if (revert && startBottom && !startStacked)
            _config.SetInspectorStagePercent(true, _stageBeforeDrag.Share, manual: _stageBeforeDrag.Manual);
        else if (revert)
            _config.SetInspectorStagePercent(startBottom, startPercent, startStacked);
    }

    private void CancelInspectorStageTransitionSync()
    {
        _inspectorStagePendingAnchor = null;
        _inspectorStagePendingReveal = false;
        _inspectorStagePendingFocus = false;
    }

    private void QueueInspectorStageTransitionSync((int Index, double Offset)? anchor, bool revealSelection, bool returnFocus)
    {
        _inspectorStagePendingVisit = _inspectorMediaVisit;
        if (anchor is not null) _inspectorStagePendingAnchor = anchor;
        _inspectorStagePendingReveal = revealSelection;
        _inspectorStagePendingFocus = returnFocus;
        if (_inspectorStageTransitionQueued) return;
        _inspectorStageTransitionQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _inspectorStageTransitionQueued = false;
            int pendingVisit = _inspectorStagePendingVisit;
            (int Index, double Offset)? pendingAnchor = _inspectorStagePendingAnchor;
            bool reveal = _inspectorStagePendingReveal;
            bool focus = _inspectorStagePendingFocus;
            CancelInspectorStageTransitionSync();
            if (_isClosing || pendingVisit != _inspectorMediaVisit || !InspectorMediaGrid.IsEffectivelyVisible) return;
            // The expanding raster can recycle the old tile during layout.
            if (focus && ActiveInspectorTab == InspectorDetailTab.Media && !InspectorMediaStageHost.IsVisible
                && !InspectorMediaGrid.IsKeyboardFocusWithin && !InspectorMediaGrid.FocusCursorContainer(NavigationMethod.Tab))
                FocusInspectorPreviewTabs();
            if (pendingAnchor is { } saved && (saved.Index > 0 || saved.Offset < -0.5))
                InspectorMediaGrid.RestoreScrollAnchor(saved);
            if (reveal && InspectorMediaStageHost.IsEffectivelyVisible)
                InspectorMediaGrid.RevealPreviewCell();
        }, DispatcherPriority.Loaded);
    }

    private void SetInspectorStagePercent(bool bottom, int percent, bool manual = true)
    {
        _config.SetInspectorStagePercent(bottom, percent, !_inspectorStageBeside, manual: manual);
        if (InspectorMediaStageGrip.IsVisible && _downloadsDetailsAtBottom == bottom)
        {
            ApplyInspectorStageShare(_inspectorStageBeside, split: true);
            if (bottom) UpdateInspectorMediaLayout();
        }
    }

    private void OrderInspectorMediaChildren(bool stageOnRight)
    {
        Control first = stageOnRight ? InspectorMediaGrid : InspectorMediaStageHost;
        Control last = stageOnRight ? InspectorMediaStageHost : InspectorMediaGrid;
        MoveInspectorMediaChild(first, 0);
        MoveInspectorMediaChild(InspectorMediaStageGrip, 1);
        MoveInspectorMediaChild(last, 2);
    }

    private void MoveInspectorMediaChild(Control child, int targetIndex)
    {
        int currentIndex = InspectorMediaContent.Children.IndexOf(child);
        if (currentIndex >= 0 && currentIndex != targetIndex)
            InspectorMediaContent.Children.Move(currentIndex, targetIndex);
    }

    private void ApplyInspectorStageShare(bool beside, bool split)
    {
        int share = beside && _downloadsDetailsAtBottom ? HorizontalStagePercent(InspectorMediaGrid.PreviewSelection)
            : _config.InspectorStagePercent(_downloadsDetailsAtBottom, !beside);
        double percent = beside ? share : DockStageMetrics.StackedStageWeight(InspectorMediaContent.Bounds.Height, share);
        GridLength stage = split ? new GridLength(percent, GridUnitType.Star) : GridLength.Star;
        GridLength tiles = split ? new GridLength(100 - percent, GridUnitType.Star) : new GridLength(0);
        if (beside)
        {
            bool stageRightColumn = split && _inspectorStageOnRight;
            InspectorMediaContent.ColumnDefinitions[0].Width = stageRightColumn ? tiles : stage;
            InspectorMediaContent.ColumnDefinitions[2].Width = stageRightColumn ? stage : tiles;
        }
        else
        {
            InspectorMediaContent.RowDefinitions[0].Height = stage;
            InspectorMediaContent.RowDefinitions[2].Height = tiles;
        }
    }

    private void SaveInspectorStagePercent(bool bottom, bool manual = true)
    {
        bool stacked = !_inspectorStageBeside;
        int percent = _config.InspectorStagePercent(bottom, stacked);
        // r87: the Posts divider mirrors the stage share (one remembered width for both tabs).
        int posts = Math.Clamp(100 - percent, Config.InspectorSplitPostsPercentMinimum, Config.InspectorSplitPostsPercentMaximum);
        _config.InspectorSplitPostsPercent = posts;
        OpenActions.Start(() => _session.SaveViewPreferencesAsync(config =>
        {
            config.SetInspectorStagePercent(bottom, percent, stacked, manual: manual);
            config.InspectorSplitPostsPercent = posts;
        }), "inspector.media-stage-share");
    }

    private (double MinStage, double MinOther) InspectorStageBesideMinimums(bool bottom, bool stageOnRight) =>
        !bottom && stageOnRight
            ? (ThreadPreviewRules.SplitMediaMinimum, ThreadPreviewRules.SplitPostsMinimum)
            : (Config.InspectorStageMinimumPaneWidth, Config.InspectorStageMinimumPaneWidth);

    private bool ResizeInspectorStageWithKey(Key key)
    {
        bool bottom = _downloadsDetailsAtBottom;
        bool beside = _inspectorStageBeside;
        int current = bottom && beside ? HorizontalStagePercent(InspectorMediaGrid.PreviewSelection)
            : _config.InspectorStagePercent(bottom, !beside);
        int? percent;
        if (beside)
        {
            double span = InspectorMediaContent.Bounds.Width - DetailsDockRules.Grip;
            var (minStage, minOther) = InspectorStageBesideMinimums(bottom, _inspectorStageOnRight);
            switch (key)
            {
                case Key.Left:
                    percent = ThreadPreviewRules.StepBesideStagePercent(span, current, _inspectorStageOnRight ? 1 : -1, DetailsDockRules.KeyStep,
                        minStage, minOther, Config.InspectorStagePercentMinimum, Config.InspectorStagePercentMaximum);
                    break;
                case Key.Right:
                    percent = ThreadPreviewRules.StepBesideStagePercent(span, current, _inspectorStageOnRight ? -1 : 1, DetailsDockRules.KeyStep,
                        minStage, minOther, Config.InspectorStagePercentMinimum, Config.InspectorStagePercentMaximum);
                    break;
                case Key.Home:
                    percent = ThreadPreviewRules.ExtremeBesideStagePercent(span, current, toMaximum: _inspectorStageOnRight,
                        minStage, minOther, Config.InspectorStagePercentMinimum, Config.InspectorStagePercentMaximum);
                    break;
                case Key.End:
                    percent = ThreadPreviewRules.ExtremeBesideStagePercent(span, current, toMaximum: !_inspectorStageOnRight,
                        minStage, minOther, Config.InspectorStagePercentMinimum, Config.InspectorStagePercentMaximum);
                    break;
                case Key.Enter:
                    percent = Config.InspectorStagePercentDefault(bottom, stacked: false);
                    break;
                default:
                    return false;
            }
        }
        else
        {
            double span = InspectorMediaContent.Bounds.Height - DetailsDockRules.Grip;
            int step = Math.Max(1, InspectorDividerPercent(0, DetailsDockRules.KeyStep, Math.Max(1, span)));
            percent = key switch
            {
                Key.Up => current - step,
                Key.Down => current + step,
                Key.Home => Config.InspectorStagePercentMinimum,
                Key.End => Config.InspectorStagePercentMaximum,
                Key.Enter => Config.InspectorStagePercentDefault(bottom, stacked: true),
                _ => null
            };
            if (percent == null) return false;
        }
        if (percent is int next)
        {
            bool reset = key == Key.Enter;
            SetInspectorStagePercent(bottom, next, manual: !reset);
            if (_config.InspectorStagePercent(bottom, !beside) != current || reset && bottom && beside)
                SaveInspectorStagePercent(bottom, manual: !reset);
        }
        return true;
    }

    internal bool TryDismissInspectorMediaStage()
    {
        if (ActiveInspectorTab != InspectorDetailTab.Media || !InspectorMediaBody.IsEffectivelyVisible)
            return false;
        if (!InspectorMediaStageHost.IsVisible
            && !(InspectorMediaGrid.IsKeyboardFocusWithin && InspectorMediaGrid.PreviewIndex >= 0))
            return false;
        CloseInspectorMediaStage();
        return true;
    }

    internal void CloseInspectorMediaStage()
    {
        if (InspectorMediaGrid.SelectedIndex < 0 && !InspectorMediaStageHost.IsVisible && !InspectorMediaStageGrip.IsVisible) return;
        InspectorMediaGrid.SelectPreviewIndex(-1);
        UpdateInspectorMediaLayout();
    }

    private void PrepareInspectorMediaStage()
    {
        if (InspectorMediaStage != null) return;
        DispatcherTimer update = new() { Interval = TimeSpan.FromMilliseconds(InspectorVideoPosters.ResizeDelayMilliseconds) };
        update.Tick += (_, _) =>
        {
            update.Stop();
            LoadInspectorStagePicture();
            PlayInspectorStageVideo();
        };

        ReaderMediaSidebar view = InspectorStagePicture.Create("InspectorMediaStage", docked: true, stageSurfaceOnly: true);
        view.RemovePosterPlayMark();
        view.SingleClickActs = true;
        view.DecisionKeyContext = "downloads";
        ConfigureInspectorMediaFacts(view);
        view.FactsPopupArea = InspectorMediaContent;
        view.ReadStageInfoColumnVisible = () => _inspectorStageInfoFits && !_inspectorStageInfoHidden;
        view.InfoVisibilityChanged += () => _downloadsView?.Refresh();
        view.ToggleStageInfoColumn = () =>
        {
            if (!_inspectorStageInfoFits) return false;
            _inspectorStageInfoHidden = !_inspectorStageInfoHidden;
            UpdateInspectorStagePost();
            view.InfoToggle.IsChecked = !_inspectorStageInfoHidden;
            return true;
        };
        view.AttachedToVisualTree += (_, _) => MotionPolicy.Changed += OnInspectorStageMotionChanged;
        view.DetachedFromVisualTree += (_, _) => MotionPolicy.Changed -= OnInspectorStageMotionChanged;
        AutomationProperties.SetAutomationId(view, view.Name);
        AutomationProperties.SetHelpText(view, Texts.T("detail.stageKeys"));
        view.PictureActivated += (_, _) => OpenInspectorStageGallery(view);
        view.GalleryRequested += (_, _) => OpenInspectorStageGallery(view);
        view.CloseKey = "detail.stageClose";
        view.Close.Click += (_, _) => CloseInspectorMediaStage();
        view.Frame.SizeChanged += (_, _) => QueueInspectorStageUpdate();
        view.Open.IsVisible = false;
        view.LocalPictureExposureChanged = () =>
        {
            PresentInspectorStageBar();
            if (view.IsLocalPictureExposed) PlayInspectorStageVideo();
        };

        MediaStageBar navigation = new("InspectorStageBar")
        {
            Step = StepInspectorStage, KeepFullPosition = true, DistributeActions = true,
            CompactNavigation = true
        };
        navigation.Position.TextTrimming = Avalonia.Media.TextTrimming.None;
        Button rate = new() { Name = "InspectorStageRateAndTag", Content = CommandBindings.Icon("media.rating.edit") };
        AutomationProperties.SetAutomationId(rate, rate.Name);
        rate.Click += (_, _) =>
        {
            if (_inspectorStagedEntry is { } entry)
                OpenActions.Start(() => OpenInspectorMediaRateAndTagAsync(entry, rate,
                    () => InspectorStageIsCurrent(entry)), "media.rating.edit");
        };
        ArchiveFavoriteButton favorite = new() { Name = "InspectorStageFavorite", KeyContext = "media" };
        AutomationProperties.SetAutomationId(favorite, favorite.Name);
        favorite.Configure(
            () => _inspectorStagedEntry is { } entry && InspectorStageIsCurrent(entry)
                && view.IsLocalPictureExposed && !view.IsShowingStalePicture && !_session.FavoritesUnreadable,
            () => _inspectorStagedEntry is { } entry && view.IsLocalPictureExposed && !view.IsShowingStalePicture
                && EffectiveArchiveFavorite(entry),
            () => _inspectorStagedEntry is { } entry ? WriteInspectorStageFavoriteAsync(entry, FavoriteKeyAction.Toggle) : Task.CompletedTask,
            hold: () => !_isClosing && _session.FavoritesUnreadable ? FavoriteStarHold.Unreadable : FavoriteStarHold.None);
        Button gallery = InspectorPreviewActions.Button("InspectorStageGallery", InspectorPreviewAction.Gallery,
            origin => InvokeInspectorStageAction(InspectorPreviewAction.Gallery, origin), toolbar: true);
        Button more = MediaStageBar.MoreButton("InspectorStageMore", origin => BuildInspectorStageMenu(origin));
        navigation.Attach(MediaStageSlot.Rate, rate);
        navigation.Attach(MediaStageSlot.Favorite, favorite);
        navigation.Attach(MediaStageSlot.More, more);
        navigation.Attach(MediaStageSlot.Enlarge, gallery);
        _inspectorStageRate = rate;
        _inspectorStageFavorite = favorite;
        _inspectorStageGallery = gallery;
        _inspectorStageMore = more;
        _inspectorStageDrawerPost = view.CreatePostSection();
        MediaStageLayout media = view.PlaceStageSections(view, navigation, _inspectorStageDrawerPost,
            allowAutomatic: false, compactTabs: true, deferHiddenChrome: true);
        ConfigureInspectorSections(view, posts: false);
        var content = _inspectorStageSurface = new Grid
        {
            ColumnDefinitions = new("*,0"),
            Children = { media }
        };
        content.SizeChanged += (_, _) => UpdateInspectorStagePost();
        navigation.BindPositionJump(content, number => StepInspectorStage(number - 1 - InspectorMediaGrid.PreviewIndex),
            source => !FromPost(source));
        bool FromPost(object? source) => source is Visual visual
            && _inspectorStagePost is { } post && (ReferenceEquals(post, visual) || post.IsVisualAncestorOf(visual));
        bool InStage(object? source) => !FromPost(source) && !MeowChan.Desktop.StageVideoKeys.IsSpeedControl(source)
            && source is Visual visual && (ReferenceEquals(visual, content) || content.IsVisualAncestorOf(visual));
        _inspectorStageMenu = ContextMenuHost.ForMedia(content, () => BuildInspectorStageMenu(view),
            resolveOrigin: () => view, acceptSource: InStage, allowItemControls: true, openOnPress: InStage, allowNativeContext: true);
        content.AddHandler(KeyDownEvent, OnInspectorStageKey, RoutingStrategies.Tunnel);
        view.Frame.AddHandler(PointerWheelChangedEvent, OnInspectorStageWheel, RoutingStrategies.Tunnel);
        view.Frame.AddHandler(PointerPressedEvent, OnInspectorStageMiddlePressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        view.Frame.AddHandler(PointerReleasedEvent, OnInspectorStageMiddleReleased, RoutingStrategies.Tunnel);

        _inspectorStageBar = navigation;
        _inspectorMediaStageUpdate = update;
        InspectorMediaStage = view;
        InspectorMediaStageHost.Children.Add(content);
    }

    private ReaderInlineVideoSlot EnsureInspectorMediaStageVideo(ReaderMediaSidebar view)
    {
        if (InspectorMediaStageVideo is { } existing) return existing;
        ReaderInlineVideoSlot video = new(view.FrameArea, activatorWhenIdle: false, centeredPlay: true)
        {
            // A native Windows drawable receives pointer input outside the stage's Avalonia route.
            ShortcutContext = "downloads", ContainVideoFrame = true, ForceSoftwareVideo = true, StageTransportOverlay = true,
            PictureActivated = () => OpenInspectorStageGallery(view), PointerPlayFocus = () => view.Focus(NavigationMethod.Pointer)
        };
        InspectorMediaStageVideo = video;
        view.VideoRow.Children.Add(video.Below);
        if (_pendingInspectorStageResume is { } handedOver)
        {
            _pendingInspectorStageResume = null;
            video.ResumeWhenOffered(handedOver);
        }
        return video;
    }

    private ScrollViewer CreateInspectorStagePost(Grid stage)
    {
        var post = new ScrollViewer
        {
            Name = "InspectorStagePost",
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
        AutomationProperties.SetAutomationId(post, post.Name);
        Border information = new()
        {
            Child = post, Padding = new Thickness(WorkspaceMetrics.Space12),
            [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Panel")
        };
        information.Bind(IsVisibleProperty, post.GetObservable(IsVisibleProperty));
        Grid.SetColumn(information, 1);
        stage.Children.Add(information);
        return post;
    }

    private bool CanPresentInspectorMedia(GalleryEntry entry) => InspectorMediaBody.IsEffectivelyVisible
        && ActiveInspectorTab == InspectorDetailTab.Media && DownloadsTabs.SelectedIndex == 0
        && CanShowInspectorPreviews() && _restoreCompleted
        && _inspectorMediaStamp is { } stamp && stamp.Thread == entry.Key.Thread
        && (_sessionRowsApplying
            // Row reconciliation temporarily withholds the selection from commands.
            // The stage still owns the last published selection until reconciliation completes.
            ? _inspectorSelectionWatch == stamp.Watch && _inspectorSelectionThread == stamp.Thread
            : SelectedThreads() is [var row] && row.WatchId == stamp.Watch && row.Snapshot.Id == stamp.Thread)
        && InspectorMediaGrid.PreviewAllowed?.Invoke(entry) == true;

    private bool CanPresentInspectorStage(GalleryEntry entry) => InspectorMediaStageHost.IsEffectivelyVisible
        && CanPresentInspectorMedia(entry);

    private bool InspectorStageIsCurrent(GalleryEntry entry) => !_isClosing && ReferenceEquals(entry, _inspectorStagedEntry)
        && CanPresentInspectorStage(entry) && _inspectorMediaStamp is { } stamp && CanActivateInspectorThread(stamp);

    private void RefreshInspectorStagedEntry()
    {
        if (InspectorMediaStage is not { } view || !InspectorMediaStageHost.IsVisible) return;
        if (InspectorMediaGrid.PreviewSelection is not { } entry || !CanPresentInspectorStage(entry))
        {
            ClearInspectorStagedEntry();
            return;
        }

        GalleryFitPreferences fit = ReaderSettingsPreferences.Gallery(_config);
        if (!ReferenceEquals(entry, _inspectorStagedEntry) || fit != _inspectorStageFit)
        {
            _inspectorStageMenu?.Close();
            _inspectorStageMore?.ContextMenu?.Close();
            _inspectorStageMiddleClick.Cancel();
            CancelInspectorStagePicture();
            _lastInspectorMediaPosition = null;
            _inspectorStagedEntry = entry;
            _inspectorStageFit = fit;
            // The shared picture loader shows the loading notice if the verified image takes longer.
            if (view.Shown != null || view.StatusText.Length > 0) view.ShowPlaceholder(string.Empty);
            string key = InspectorSplitKey(entry);
            string dimensions = entry.Attachment is { Width: int width, Height: int height } && width > 0 && height > 0
                ? MediaFactGrid.FormatDimensions(width, height) : string.Empty;
            string? postNumber = entry.Post == null ? null : Texts.T("reader.postNumber", entry.Post.PostId);
            view.Describe(postNumber ?? string.Empty, InspectorSplitFileName(entry), dimensions, canOpen: true, mediumKey: key,
                savedBytes: entry.Asset.Length);
            view.DescribeMediaHeader(postNumber);
            view.SetImageVerification(entry.Kind == SavedMediaKind.Image ? null : true, entry);
            bool playable = entry is { Kind: SavedMediaKind.Video, Asset.PreviewOnly: false };
            ReaderInlineVideoSlot? video = playable ? EnsureInspectorMediaStageVideo(view) : InspectorMediaStageVideo;
            view.BindLocalPicture(new(LocalPreviewIdentity.FromEntry(entry), BooruPreviewTreatment.Show,
                () => ReferenceEquals(_inspectorStagedEntry, entry) && CanPresentInspectorStage(entry)), video);
            view.SetVideoFrameAspect(entry.Kind == SavedMediaKind.Video
                ? InspectorPostMediaLayout.Aspect(entry.Attachment?.Width, entry.Attachment?.Height) ?? InspectorPostMediaLayout.DefaultVideoAspect
                : null, reservedTransportHeight: entry.Asset.PreviewOnly ? 0 : ReaderInlineVideoSlot.ReservedTransportHeight);
            if (playable)
                video!.Offer(_inspectorVideoController, key,
                    token => Task.FromResult<GalleryEntry?>(!token.IsCancellationRequested && ReferenceEquals(_inspectorStagedEntry, entry)
                        && CanPresentInspectorStage(entry) ? entry : null), InspectorSplitFileName(entry));
            else video?.WithdrawPreview();
            AutomationProperties.SetHelpText(view, Texts.T(playable ? "detail.stageVideoHint" : "detail.stageKeys"));
            // Start the foreground decode before updating media facts and the stage bar.
            LoadInspectorStagePicture();
            view.SetSourceFacts(InspectorMediaLocation(entry.Key.Thread), entry.Post?.Author, TimestampText.Detail(entry.Post?.PostedAt),
                entry.Asset.Length, entry.Attachment?.ExpectedSize, entry.Attachment?.ProviderSizeHint,
                provenance: MediaProvenanceText.Summary(entry.AttachmentResolution?.Binding, entry.Asset.PreviewOnly),
                historical: entry.Historical, hash: entry.Asset.Sha256, previewOnly: entry.Asset.PreviewOnly);
            view.SetBottomActions(new(Location: Uri.TryCreate(entry.ThreadUrl, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https"
                ? () => InspectorStageIsCurrent(entry) ? ExternalLauncher.OpenAsync(uri.AbsoluteUri) : Task.CompletedTask
                : null), entry.Post?.PostId);
            view.SetBottomVideoEntry(key, entry);
            PresentInspectorSections(view, _inspectorStageDrawerPost, entry, () => InspectorStageIsCurrent(entry));
            UpdateInspectorStagePost();
            PresentInspectorStageBar();
            PlayInspectorStageVideo();
        }
        PresentInspectorMediaPosition();
    }

    private void UpdateInspectorStagePost(bool refresh = false)
    {
        if (_inspectorStageSurface is not { } stage) return;
        GalleryEntry? entry = _inspectorStagedEntry;
        ReaderMediaSidebar? view = InspectorMediaStage;
        double? aspect = InspectorPostMediaLayout.Aspect(entry?.Attachment?.Width, entry?.Attachment?.Height)
            ?? InspectorPostMediaLayout.Aspect(view?.Load.ShownSource?.Width, view?.Load.ShownSource?.Height);
        double pictureWidth = aspect is > 0
            ? Math.Max(440, Math.Ceiling(aspect.Value * Math.Max(0, stage.Bounds.Height - DockStageMetrics.CompactFooterHeight)))
            : stage.Bounds.Width;
        double room = stage.Bounds.Width - pictureWidth;
        _inspectorStageInfoFits = _inspectorStageBeside && InspectorMediaGrid.Bounds.Width >= 336
            && entry != null && CanPresentInspectorStage(entry)
            && view is { IsLocalPictureExposed: true, IsShowingStalePicture: false, IsMediaControlsOverlay: false }
            && room >= _config.InspectorMediaInfoWidth + DetailsDockRules.Grip;
        bool shows = _inspectorStageInfoFits && !_inspectorStageInfoHidden;
        double infoWidth = shows ? _config.InspectorMediaInfoWidth : 0;
        if (view is not null && !view.FactsFlyout.IsOpen) view.InfoToggle.IsChecked = shows;
        GridLength width = new(infoWidth);
        bool wasVisible = _inspectorStagePost?.IsVisible == true;
        if (stage.ColumnDefinitions[1].Width != width) stage.ColumnDefinitions[1].Width = width;
        stage.ColumnSpacing = shows ? DetailsDockRules.Grip : 0;
        if (_inspectorStagePost is { } existing) existing.IsVisible = shows;
        if (!shows)
        {
            _inspectorStagePostEntry = null;
            if (_inspectorStagePost is { } hidden) hidden.Content = null;
            if (wasVisible) _downloadsView?.Refresh();
            return;
        }
        if (!refresh && ReferenceEquals(entry, _inspectorStagePostEntry)) return;
        ScrollViewer surface = _inspectorStagePost ??= CreateInspectorStagePost(stage);
        entry = _inspectorStagePostEntry = entry!;
        bool Current() => InspectorStageIsCurrent(entry) && view!.IsLocalPictureExposed && !view.IsShowingStalePicture;
        var content = new StackPanel { Spacing = WorkspaceMetrics.Space8 };
        if (entry.Post is { } post)
        {
            Button read = new()
            {
                Classes = { "ghost", "link" }, Content = Texts.T("media.post.read") + " →",
                HorizontalAlignment = HorizontalAlignment.Right
            };
            read.Click += (_, _) =>
            {
                if (Current()) OpenActions.Start(() => RunInspectorTileActionAsync(InspectorPreviewAction.Reader, entry, read, Current), "inspector.media-stage-action");
            };
            Grid heading = new()
            {
                ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8,
                Children = { new TextBlock { Text = Texts.T("media.sections.post") + " #" + post.PostId,
                    Classes = { "card-title" }, TextWrapping = Avalonia.Media.TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }, read }
            };
            Grid.SetColumn(read, 1);
            content.Children.Add(heading);
            content.Children.Add(new TextBlock
            {
                Classes = { "workspace-meta" }, TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Text = string.Join(" · ", new[] { post.Author, TimestampText.Detail(post.PostedAt) }.OfType<string>())
            });
            string body = InspectorPostProjection.VisibleText(post.Html, ReaderSettingsPreferences.Spoilers(_config));
            if (!string.IsNullOrWhiteSpace(body))
                content.Children.Add(new SelectableTextBlock { Text = body, TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                    Classes = { "workspace-post-body" } });
        }
        int? imageWidth = entry.Attachment?.Width ?? view!.Load.ShownSource?.Width;
        int? imageHeight = entry.Attachment?.Height ?? view!.Load.ShownSource?.Height;
        string dimensions = imageWidth is > 0 && imageHeight is > 0 ? MediaFactGrid.FormatDimensions(imageWidth.Value, imageHeight.Value) : string.Empty;
        MediaInfoSection facts = new(MediaInfoSectionKind.File, "media.fact.file");
        facts.Restore(_inspectorStageFactsExpanded);
        facts.ExpandedChanged = open => _inspectorStageFactsExpanded = open;
        facts.Present(() => ReaderMediaSidebar.BuildDockFileFacts(dimensions, entry.Asset.Length, entry.Asset.PreviewFileName,
            entry.Asset.Path, TimestampText.Detail(entry.Post?.PostedAt)));
        content.Children.Add(facts);
        string[]? tags = MediaTagSubjects.Of(entry) is { } subject ? _session.GetPublishedPrivateTagSnapshot().Snapshot?.TagsOf(subject)
            .Select(tag => tag.Name.Display).ToArray() : null;
        MediaInfoSection assignments = new(MediaInfoSectionKind.Tags, "media.sections.tags");
        assignments.Restore(true);
        if (_inspectorStageRate is { IsEnabled: true } button)
            assignments.AttachHeaderAction(ReaderMediaSidebar.CreateSectionTagAction(() =>
            {
                if (Current()) OpenActions.Start(() => OpenInspectorMediaRateAndTagAsync(entry, button, Current), "media.tags.edit");
            }), fitBesideTitle: true);
        assignments.Present(() => ReaderMediaSidebar.BuildReadOnlyStageTags(tags), tags?.Length.ToString("N0", Texts.Culture));
        content.Children.Add(assignments);
        surface.Content = content;
        if (!wasVisible) _downloadsView?.Refresh();
        surface.Offset = default;
    }

    private void PresentInspectorStageBar()
    {
        if (_inspectorStageRate is not { } rate || _inspectorStageGallery is not { } gallery) return;
        InspectorPreviewActions.Localize(gallery, InspectorPreviewAction.Gallery, shortText: Texts.T("workview.overview.page.gallery"));
        if (gallery.Content is IconLabel label) label.Label.IsVisible = false;
        _inspectorStageFavorite?.Refresh();
        if (_inspectorStageBar is { } bar && InspectorMediaStage is { } picture)
        {
            bar.SetPositionExposed(picture.IsLocalPictureExposed && !picture.IsShowingStalePicture);
            GalleryEntry? entry = _inspectorStagedEntry;
            PresentInspectorRateAndTag(bar, rate, entry, () => entry != null && InspectorStageIsCurrent(entry), picture);
            UpdateInspectorStagePost();
        }
    }

    private static string InspectorMediaLocation(ResourceId thread) => $"{thread.Source} /{thread.Board}/ {thread.Thread}";

    private void RefreshInspectorMediaFavorites()
    {
        if (_isClosing) return;
        InspectorMediaGrid?.RefreshFavoriteBadges();
        _openingPreviewMedia?.RefreshFavorite();
        InspectorMediaStage?.RefreshFavorite();
        RefreshInspectorSplitRateAndTag();
        PresentInspectorStageBar();
    }

    private void InvokeInspectorStageAction(InspectorPreviewAction action, Control origin)
    {
        if (_inspectorStagedEntry is not { } entry || !InspectorStageIsCurrent(entry)) return;
        if (action == InspectorPreviewAction.Gallery) OpenInspectorStageGallery(entry, origin);
        else if (action == InspectorPreviewAction.Reader && TryInspectMediaPost(entry, fromStage: true)) return;
        else OpenActions.Start(() => RunInspectorTileActionAsync(action, entry, origin, () => InspectorStageIsCurrent(entry)),
            "inspector.media-stage-action");
    }

    private ContextMenu? BuildInspectorStageMenu(Control origin)
    {
        if (_inspectorStagedEntry is not { } entry || !InspectorStageIsCurrent(entry) || _inspectorStageRate is not { } rate) return null;
        bool Current() => InspectorStageIsCurrent(entry);
        void ShowInThread()
        {
            if (!TryInspectMediaPost(entry, fromStage: true))
                OpenActions.Start(() => RunInspectorTileActionAsync(InspectorPreviewAction.Reader, entry, origin, Current), "inspector.media-stage-action");
        }
        MenuItem closeStage = new()
        {
            Tag = "detail.stageClose",
            Header = Texts.T("detail.stageClose"),
            Icon = WorkspaceIcons.Create(WorkspaceIcons.Close),
            Command = new DelegateCommand(() =>
            {
                CloseInspectorMediaStage();
                _inspectorStagePendingFocus = true;
            }, Current)
        };
        return BuildInspectorMediaMenu(entry, origin, Current, () => OpenInspectorStageGallery(entry, origin),
            entry.Post != null ? ShowInThread : null,
            rateAndTag: () => OpenInspectorMediaRateAndTagAsync(entry, rate, Current), extraItems: [closeStage],
            leadingItems: InspectorStageLeadingItems(_inspectorStageBar, InspectorMediaStageVideo, Current));
    }

    private List<Control> InspectorStageLeadingItems(MediaStageBar? bar, ReaderInlineVideoSlot? video, Func<bool> current)
    {
        List<Control> leading = bar?.OverflowItems(current) ?? [];
        ReaderPlaybackMenu.AddStageVideoMenu(leading, video, CreateQuickSettingsHost(), current);
        return leading;
    }

    private void PresentInspectorMediaPosition()
    {
        if (_inspectorStageBar is not { } bar || InspectorMediaStage is not { } stage
            || _inspectorStagedEntry == null) return;
        int index = InspectorMediaGrid.PreviewIndex + 1;
        int count = InspectorMediaGrid.ItemCount;
        if (index < 1 || count < 1)
        {
            bar.SetPosition(0, 0, null);
            return;
        }
        if (_lastInspectorMediaPosition == (index, count)) return;
        _lastInspectorMediaPosition = (index, count);
        string description = Texts.T("reader.sidebar.position", index, count);
        bar.SetPosition(index, count, description, _inspectorStagedEntry);
        stage.Announce(description + " · " + InspectorSplitFileName(_inspectorStagedEntry), includeTitleInName: true);
    }

    // The stage's own media commands take a key before the default speed command: a person's binding of one of them to X or C (the Media
    // context does not conflict with the speed keys) must not be taken by the video speed.
    internal static bool InspectorStageOwnerClaims(Func<string, bool> matches)
    {
        using var context = EffectiveShortcutBindings.EnterKeyContext("media");
        if (FavoriteKeys.Classify(matches) != FavoriteKeyAction.None) return true;
        string[] commands = ["media.rating.edit", "media.tags.edit", "media.rating.clear", "media.rating.set-1", "media.rating.set-2", "media.rating.set-3",
            "media.rating.set-4", "media.rating.set-5", CommandCatalog.MoveMediaToTrash, "media.show-in-folder", "media.copy-path", "media.export-original",
            "media.details", "media.queue.add", "gallery.show-in-thread"];
        return commands.Any(matches);
    }

    private void OnInspectorStageKey(object? sender, KeyEventArgs e)
    {
        if (MediaStageBar.IsPositionEditor(e.Source)) return;
        if (e.Handled || ShortcutService.IsCapturing || InspectorMediaStage?.IsInlineTagSource(e.Source) == true
            || e.Source is Visual source && _inspectorStagePost?.IsVisualAncestorOf(source) == true
            || _inspectorStagedEntry is not { } entry || !InspectorStageIsCurrent(entry)) return;
        if (_inspectorStageBar?.RouteRatingKey(e) == true) { e.Handled = true; return; }
        if (MeowChan.Desktop.StageVideoKeys.TryRoute(e, InspectorMediaStageVideo, InspectorStageOwnerClaims)) return;
        if (e.KeyModifiers == KeyModifiers.None && (e.Key is Key.Enter or Key.Space)
            && e.Source is Visual visual && _inspectorStageBar?.IsVisualAncestorOf(visual) == true) return;
        if (sender is Control content && InspectorMediaStage is { } stageView && CommandRouter.IsRoutingContextActive(content, e.Source)
            && TryRouteInspectorStageMediaCommand(e, entry, stageView)) return;
        if (e.KeyModifiers != KeyModifiers.None || InspectorMediaStage?.IsStageSectionSource(e.Source) == true
            || e.Source is MeowChan.Desktop.Controls.Docking.PanelResizeGrip
            || CommandRouter.IsNativeInput(e.Source, e.Key) && e.Source is not GalleryTransportSlider) return;
        switch (e.Key)
        {
            case Key.Left:
            case Key.Right:
                if (e.Source is GalleryTransportSlider && InspectorMediaStageVideo?.Player is { } player)
                    player.SeekByStep(forward: e.Key == Key.Right);
                else StepInspectorStage(e.Key == Key.Right ? 1 : -1);
                e.Handled = true;
                break;
            case Key.Space when entry.Kind == SavedMediaKind.Video
                && (ReferenceEquals(e.Source, InspectorMediaStage) || e.Source is GalleryTransportSlider):
                if (InspectorMediaStageVideo is { IsOffered: true } video)
                {
                    if (video.Player is { } stagePlayer)
                        OpenActions.Start(stagePlayer.TogglePlaybackAsync, "inspector.stage-video-toggle");
                    else
                    {
                        EndInspectorVideoHover(resumeStage: false);
                        OpenActions.Start(() => video.PlayAsync(muted: true), "inspector.stage-video");
                    }
                }
                e.Handled = true;
                break;
            case Key.Enter:
                if (InspectorMediaStage is not { } stage || !ReferenceEquals(e.Source, stage)) return;
                OpenInspectorStageGallery(stage);
                e.Handled = true;
                break;
        }
    }

    private void StepInspectorStage(int delta)
    {
        int index = InspectorMediaGrid.PreviewIndex;
        if (_inspectorStageBar is not { } position || index < 0) return;
        int target = (int)Math.Clamp(index + (long)delta, 0, InspectorMediaGrid.ItemCount - 1);
        if (target == index) return;
        Button? focusedArrow = position.Previous.IsFocused ? position.Previous : position.Next.IsFocused ? position.Next : null;
        InspectorMediaGrid.SelectAndReveal(target);
        if (focusedArrow is { IsEnabled: false } && !position.IsKeyboardFocusWithin)
            InspectorMediaStage?.Focus(NavigationMethod.Directional);
    }

    private void OpenInspectorStageGallery(Control origin)
    {
        if (_inspectorStagedEntry is { } entry) OpenInspectorStageGallery(entry, origin);
    }

    private void OpenInspectorStageGallery(GalleryEntry entry, Control origin)
    {
        if (_inspectorStageGalleryOpening || !InspectorStageIsCurrent(entry)) return;
        _inspectorStageGalleryOpening = true;
        OpenActions.Start(async () =>
        {
            try { await RunInspectorTileActionAsync(InspectorPreviewAction.Gallery, entry, origin, () => InspectorStageIsCurrent(entry)); }
            finally
            {
                _inspectorStageGalleryOpening = false;
                if (!_playbackGate.GalleryOwnsPlayback) PlayInspectorStageVideo();
            }
        }, "inspector.media-stage-gallery");
    }

    private void QueueInspectorStageUpdate()
    {
        if (_inspectorStagedEntry == null || _inspectorMediaStageUpdate is not { } timer) return;
        timer.Stop();
        // The first arranged frame has no decode to preserve. Only refinements need resize debouncing.
        timer.Interval = TimeSpan.FromMilliseconds(_inspectorStageAttempt == null ? 1 : InspectorVideoPosters.ResizeDelayMilliseconds);
        timer.Start();
    }

    private void LoadInspectorStagePicture()
    {
        if (_inspectorStageLoad != null || InspectorMediaStage is not { } view
            || _inspectorStagedEntry is not { } entry || !CanPresentInspectorStage(entry)) return;
        Size box = view.Frame.Bounds.Size;
        if ((box.Width < 1 || box.Height < 1) && _inspectorStageAttempt == null)
        {
            // The first click admits a foreground read before arranging the split.
            // The subsequent arrange can refine the decode size without hiding it.
            Size slot = InspectorPreviewSlot.Bounds.Size;
            double share = _config.InspectorStagePercent(_downloadsDetailsAtBottom, !_inspectorStageBeside) / 100d;
            double height = _inspectorStageBeside ? slot.Height : (slot.Height - DetailsDockRules.Grip) * share;
            double width = _inspectorStageBeside ? (slot.Width - DetailsDockRules.Grip) * share : slot.Width;
            double reservedChrome = view.IsMediaControlsOverlay ? 0 : DockStageMetrics.HeaderHeight + DockStageMetrics.CompactFooterHeight;
            box = new Size(width, height - reservedChrome);
        }
        if (box.Width < 1 || box.Height < 1) return;
        double scale = RenderScaling;
        var target = ReaderMediaSidebarRules.PhysicalTarget(box, scale);
        string key = InspectorSplitKey(entry);
        var attempt = (key, target.Width, target.Height);
        if (_inspectorStageAttempt == attempt) return;
        _inspectorStageAttempt = attempt;

        ReaderMediaLoadTicket ticket = view.Load.Begin(key, target);
        if (ticket.UpToDate) return;

        _inspectorStageLoad = new CancellationTokenSource();
        CancellationTokenSource request = _inspectorStageLoad;
        bool Current() => ReferenceEquals(_inspectorStageLoad, request) && ReferenceEquals(_inspectorStagedEntry, entry)
            && CanPresentInspectorStage(entry);
        OpenActions.Start(async () =>
        {
            try
            {
                // A clicked tile has a dedicated slot. Posts previews and speculative
                // posters may occupy their own slots while downloads arrive.
                await InspectorStagePicture.LoadAsync(view, entry, key, box, scale, ticket, _inspectorStageFit, Current,
                    request.Token, _inspectorStagePreviewGate,
                    _inspectorStageVideoPosters ??= new(_inspectorStagePreviewGate));
                if (Current())
                {
                    PresentInspectorStageBar();
                    // The first Play attempt ran before the lazy stage was arranged; retry once the picture is ready.
                    PlayInspectorStageVideo();
                }
            }
            finally
            {
                if (ReferenceEquals(_inspectorStageLoad, request))
                {
                    _inspectorStageLoad = null;
                    if (view.Frame.Bounds.Size != box || RenderScaling != scale) QueueInspectorStageUpdate();
                }
                request.Dispose();
            }
        }, "inspector.stage-picture");
    }

    private void OnInspectorStageMotionChanged(object? sender, EventArgs e)
    {
        if (MotionPolicy.Reduced || ReaderMotion.Reduced)
        {
            EndInspectorVideoHover(resumeStage: false);
            if (InspectorMediaStageVideo is { } stage)
                OpenActions.Start(stage.RetireForHostAsync, "inspector.stage-motion");
        }
        else QueueInspectorStageUpdate();
    }

    private void PlayInspectorStageVideo()
    {
        if (MotionPolicy.Reduced || ReaderMotion.Reduced || VideoPosterDecoder.NativeReleaseFailed
            || _inspectorVideoHover != null || _inspectorStagedEntry is not { } entry || !CanPresentInspectorStage(entry)
            || ReferenceEquals(entry, _inspectorStageTrashEntry)
            || InspectorMediaStage is not { IsLocalPictureExposed: true, Frame.Bounds: { Width: > 0, Height: > 0 } }
            || InspectorMediaStageVideo is not { IsOffered: true, IsLive: false } video) return;
        OpenActions.Start(() => video.PlayAsync(muted: true), "inspector.stage-video");
    }

    private void CancelInspectorStagePicture()
    {
        _inspectorMediaStageUpdate?.Stop();
        InspectorMediaStage?.Load.Cancel();
        _inspectorStageLoad?.Cancel();
        _inspectorStageLoad = null;
        _inspectorStageAttempt = null;
    }

    private void ClearInspectorStagedEntry()
    {
        if (_inspectorStagedEntry == null) return;
        _inspectorStageMenu?.Close();
        _inspectorStageMore?.ContextMenu?.Close();
        _inspectorStageMiddleClick.Cancel();
        _inspectorStageWheel.Reset();
        _inspectorStagedEntry = null;
        CancelInspectorStagePicture();
        InspectorMediaStageVideo?.WithdrawPreview();
        InspectorMediaStage?.SetVideoFrameAspect(null);
        InspectorMediaStage?.ClearMediaSelection();
        InspectorMediaStage?.BindLocalPicture(null);
        PresentInspectorStageBar();
        _inspectorStageBar?.SetPosition(0, 0, null);
        UpdateInspectorStagePost();
    }

    private void StopInspectorMediaStage()
    {
        _inspectorStageDragging = false;
        InspectorMediaStageHost.IsVisible = false;
        InspectorMediaStageGrip.IsVisible = false;
        EndInspectorVideoHover(resumeStage: false);
        ClearInspectorStagedEntry();
    }

    private void RequestInspectorVideoHover(Panel frame, GalleryEntry entry)
    {
        if (_inspectorVideoHoverTarget is { } target && ReferenceEquals(frame, target.Frame) && ReferenceEquals(entry, target.Entry)) return;
        if (!CanHoverInspectorVideo(entry)) return;
        EndInspectorVideoHover();
        ReaderHoverVideoOptions options = ReaderHoverVideoOptions.From(_config);
        if (entry.Asset.Length > options.MaxFileMiB * 1048576L
            || entry.Attachment is { Width: int width, Height: int height }
                && (long)width * height > options.MaxMegapixels * 1000000L) return;
        _inspectorVideoHoverTarget = (frame, entry);
        if (_inspectorVideoHoverTimer == null)
        {
            _inspectorVideoHoverTimer = new DispatcherTimer();
            _inspectorVideoHoverTimer.Tick += (_, _) => StartInspectorVideoHover();
        }
        _inspectorVideoHoverTimer.Interval = TimeSpan.FromMilliseconds(options.DelayMs);
        _inspectorVideoHoverTimer.Start();
    }

    private void StartInspectorVideoHover()
    {
        _inspectorVideoHoverTimer!.Stop();
        if (_inspectorVideoHoverTarget is not { } target) return;
        bool Current() => _inspectorVideoHoverTarget == target && target.Frame.IsPointerOver && CanHoverInspectorVideo(target.Entry);
        if (!Current()) return;

        Panel host = new() { IsHitTestVisible = false };
        AutomationProperties.SetAccessibilityView(host, AccessibilityView.Raw);
        target.Frame.Children.Add(host);
        ReaderInlineVideoSlot slot = new(host, activatorWhenIdle: false, silentPreview: true) { ShortcutContext = "downloads" };
        _inspectorVideoHover = (target.Frame, host, slot);
        slot.Offer(_inspectorVideoController, InspectorSplitKey(target.Entry), ResolveAsync, InspectorSplitFileName(target.Entry));
        OpenActions.Start(async () =>
        {
            await slot.PlayAsync(muted: true);
            if (!slot.IsLive && Current())
            {
                EndInspectorVideoHover();
                // Keep this target until the pointer leaves, so an unavailable preview is only attempted once.
                _inspectorVideoHoverTarget = target;
            }
        }, "inspector.strip-video");

        async Task<GalleryEntry?> ResolveAsync(CancellationToken token)
        {
            GalleryEntry entry = target.Entry;
            if (!VideoPosterCache.TryGetInfo(entry.Asset, out ReaderHoverVideoInfo info))
                info = await Task.Run(() => ReaderHoverVideoFrames.ReadInfoAsync(entry, token), token);
            if (token.IsCancellationRequested || !Current()
                || !ReaderHoverVideoOptions.From(_config).AllowsPlayback(entry.Asset.Length, info.Width, info.Height)) return null;
            slot.HoverPreviewInfo = info;
            return entry;
        }
    }

    private bool CanHoverInspectorVideo(GalleryEntry entry) => !_isClosing && _config.ReaderHoverVideoAutoplay && !MotionPolicy.Reduced
        && !ReaderMotion.Reduced && !VideoPosterDecoder.NativeReleaseFailed && !_playbackGate.GalleryOwnsPlayback
        && !ReferenceEquals(entry, _inspectorStagedEntry) && CanPresentInspectorMedia(entry);

    private void EndInspectorVideoHover(bool resumeStage = true)
    {
        _inspectorVideoHoverTimer?.Stop();
        _inspectorVideoHoverTarget = null;
        if (_inspectorVideoHover is not { } hover) return;
        _inspectorVideoHover = null;
        if (LocalPreviewPolicy.Get(InspectorMediaGrid)?.IsActive == true)
            hover.Host.IsVisible = false;
        Task release = ReleaseAsync();
        _inspectorVideoHoverRelease = _inspectorVideoHoverRelease.IsCompletedSuccessfully
            ? release : Task.WhenAll(_inspectorVideoHoverRelease, release);
        OpenActions.Start(() => release, "inspector.strip-video-release");

        async Task ReleaseAsync()
        {
            await hover.Slot.CloseForShutdownAsync();
            // A failed native cleanup keeps the drawable with its hidden owner until shutdown.
            if (hover.Host.Children.Count == 1) hover.Frame.Children.Remove(hover.Host);
            else hover.Host.IsVisible = false;
            if (resumeStage && !_isClosing) PlayInspectorStageVideo();
        }
    }
}
