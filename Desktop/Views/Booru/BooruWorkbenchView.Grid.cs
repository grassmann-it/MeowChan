using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Booru;

/// <summary>How the Booru page shows its results (E1): the list of cards, a grid of tiles, or the inline gallery (one large image). A view preference of the profile.</summary>
internal enum BooruResultView { List, Grid, Gallery }

/// <summary>The saved spelling of <see cref="BooruResultView"/> (<c>Config.BooruPageView</c>): unknown or empty text means the list.</summary>
internal static class BooruResultViews
{
    internal static BooruResultView Parse(string? text) =>
        Enum.TryParse(text?.Trim(), ignoreCase: true, out BooruResultView view) && Enum.IsDefined(view) ? view : BooruResultView.List;
}

internal enum BooruTileFit { Crop, Letterbox }
internal enum BooruTileInfo { Always, Hover, Off }

internal static class BooruTilePreferences
{
    internal static BooruTileFit ParseFit(string? text) => text?.Trim().ToLowerInvariant() == "letterbox"
        ? BooruTileFit.Letterbox : BooruTileFit.Crop;

    internal static BooruTileInfo ParseInfo(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        "always" => BooruTileInfo.Always,
        "off" => BooruTileInfo.Off,
        _ => BooruTileInfo.Hover
    };
}

/// <summary>Square Booru slots use the Media grid's small, default and large widths as their minimums.</summary>
internal static class BooruTileMetrics
{
    /// <summary>The border of the card style on each side, in dip.</summary>
    internal const double Border = 1;
    /// <summary>The accent bar at the start edge of a selected tile, in dip (the media page's selection bar).</summary>
    internal const double SelectionBar = Theming.DesignTokenBounds.SelectionBarWidthDip;
    /// <summary>The space between tiles, in dip.</summary>
    internal const double Spacing = WorkspaceMetrics.Space8;

    /// <summary>Selection mark in the gallery hits dock.</summary>
    internal const string LocalMark = "M2,6.5 L5,9.5 L10,2.5";

    internal static double CellWidth(MediaTileSize size) => size switch
    {
        MediaTileSize.Small => MediaTileMetrics.SmallCellWidth,
        MediaTileSize.Large => MediaTileMetrics.LargeCellWidth,
        _ => MediaTileMetrics.MediumCellWidth
    };

    /// <summary>The edge of the square picture of a tile at <paramref name="size"/>.</summary>
    internal static double PictureSize(MediaTileSize size) => CellWidth(size) - 2 * Border;

    /// <summary>How many tiles of <paramref name="cellWidth"/> fit into <paramref name="available"/> (at least one; an unbounded width gives one column).</summary>
    internal static int Columns(double available, double cellWidth, double spacing = Spacing)
    {
        if (double.IsNaN(available) || double.IsInfinity(available) || cellWidth <= 0) return 1;
        return Math.Max(1, (int)Math.Floor((available + spacing) / (cellWidth + spacing)));
    }

    /// <summary>The rating as the provider's one-letter code (G, S, Q, E; a question mark when unknown): a code of the provider, the same in every language.</summary>
    internal static string RatingCode(BooruRating rating) => rating switch
    {
        BooruRating.General => "G",
        BooruRating.Sensitive => "S",
        BooruRating.Questionable => "Q",
        BooruRating.Explicit => "E",
        _ => "?"
    };

    /// <summary>The caption over the picture, with the score when supplied by the provider.</summary>
    internal static string Line(BooruRating rating, int? score) =>
        score is { } value
            ? string.Join(" · ", RatingCode(rating), value.ToString(Texts.Culture))
            : RatingCode(rating);
}

/// <summary>
/// The panel fits square tiles to the viewport using uniform column tracks for the chosen tile size.
/// </summary>
internal sealed class BooruTilePanel : Panel
{
    private const double MaximumColumnWidthFactor = 2.25;
    private double _measuredWidth;
    private int _measuredColumns;

    internal static readonly StyledProperty<double> MinimumColumnWidthProperty =
        AvaloniaProperty.Register<BooruTilePanel, double>(nameof(MinimumColumnWidth), BooruTileMetrics.CellWidth(MediaTileSize.Medium));

    /// <summary>The width that determines how many columns fit. A single column can shrink to fit a narrower surface.</summary>
    internal double MinimumColumnWidth { get => GetValue(MinimumColumnWidthProperty); set => SetValue(MinimumColumnWidthProperty, value); }

    /// <summary>A full results page with several tiles also fills the width when all tiles fit in one row.</summary>
    internal bool FillSingleRow { get; init; }
    internal int MeasuredColumns => _measuredColumns;
    internal int MeasuredRows { get; private set; }

    static BooruTilePanel() => AffectsMeasure<BooruTilePanel>(MinimumColumnWidthProperty);

    protected override Size MeasureOverride(Size availableSize)
    {
        using var phase = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.Measure);
        _measuredWidth = double.IsFinite(availableSize.Width) ? availableSize.Width : MinimumColumnWidth;
        _measuredColumns = BooruTileMetrics.Columns(_measuredWidth, MinimumColumnWidth);
        int count = Children.Count;
        MeasuredRows = count == 0 ? 0 : (count - 1) / _measuredColumns + 1;
        return new Size(_measuredWidth, LayoutTiles(_measuredWidth, arrange: false));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        using var phase = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.Arrange);
        // The parent allocated the height of the measured rows. Keep their column breaks even if arrange supplies a different width.
        double scale = _measuredWidth > 0 ? Math.Min(1, finalSize.Width / _measuredWidth) : 1;
        LayoutTiles(_measuredWidth, arrange: true, scale);
        return finalSize;
    }

    private int SingleRowSlots(int count, int columns) => FillSingleRow && count > 1 ? count : columns;

    private double TileEdge(double width, int slots)
    {
        double edge = Math.Max(0, (width + BooruTileMetrics.Spacing) / slots - BooruTileMetrics.Spacing);
        // Keep a lone tile in a row from stretching into a viewport-wide square.
        return slots == 1 ? Math.Min(edge, MinimumColumnWidth * MaximumColumnWidthFactor) : edge;
    }

    private double LayoutTiles(double width, bool arrange, double scale = 1)
    {
        int count = Children.Count;
        int rows = MeasuredRows;
        if (rows == 0) return 0;
        const double spacing = BooruTileMetrics.Spacing;
        // Sparse pages and single hits keep the usual tile size when they form one row; multi-row pages keep uniform column tracks.
        int slots = rows == 1 ? SingleRowSlots(count, _measuredColumns) : _measuredColumns;
        double edge = TileEdge(width, slots);
        double top = 0;
        int index = 0;
        for (int row = 0; row < rows; row++)
        {
            int tiles = Math.Min(_measuredColumns, count - index);
            for (int column = 0; column < tiles; column++, index++)
            {
                Control child = Children[index];
                if (arrange) child.Arrange(new Rect(column * (edge + spacing) * scale, top * scale, edge * scale, edge * scale));
                else child.Measure(new Size(edge, edge));
            }
            top += edge + spacing;
        }
        return top - spacing;
    }

    internal int AdjacentRowTile(int index, bool down) => BooruHitKeys.TargetRow(Children, index, down);
}

/// <summary>
/// Grid view preferences and the mounted result tiles. The Media grid's size commands also work over Booru tiles.
/// </summary>
internal sealed partial class BooruWorkbenchView
{
    private const double TileRatingDotSize = 8;
    private const double TileRatingBadgeSize = 12;

    private readonly ThreeWayToggle _viewToggle = new() { Name = "BooruViewToggle" };
    private readonly ToggleButton _sizeSmall = new() { Name = "BooruTileSmall", Classes = { "segment", "segment-first" } };
    private readonly ToggleButton _sizeMedium = new() { Name = "BooruTileMedium", Classes = { "segment" } };
    private readonly ToggleButton _sizeLarge = new() { Name = "BooruTileLarge", Classes = { "segment", "segment-last" } };
    private readonly StackPanel _sizeGroup = new() { Name = "BooruTileSize", Orientation = Orientation.Horizontal };
    private readonly StackPanel _viewBar = new()
    {
        Name = "BooruViewBar", Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space8, IsVisible = false
    };
    private BooruResultView _resultView = BooruResultView.List;
    private MediaTileSize _tileSize = MediaTileSize.Medium;
    private BooruTileFit _tileFit;
    private BooruTileInfo _tileInfo = BooruTileInfo.Hover;
    private BooruTilePanel? _tiles;
    private readonly TileHoverPreview _tileHoverPreview = new();
    private TopLevel? _gridPreviewScaleOwner;
    private (double Width, int Columns, int Rows, double Scale, int BudgetMiB, MediaTileSize Size, BooruTileFit Fit, int MaximumWidth)? _gridPreviewLayout;
    private (BooruTilePanel Panel, BooruResultRevision Revision, Control Tile, IInputElement Focused)? _pendingFocusedTileReveal;
    private IDisposable? _gridPreviewResize;
    private bool _syncingView;

    internal void ConfigureTileHoverPreview(bool enabled, int delayMilliseconds = Config.TileHoverDelayMillisecondsDefault,
        int maximumEdgePixels = Config.TileHoverMaximumEdgePixelsDefault)
    {
        _tileHoverPreview.Viewport = _resultScroll;
        _tileHoverPreview.Configure(enabled, delayMilliseconds, maximumEdgePixels);
        foreach (Control card in ResultCards)
            if (card is ResultTile tile) tile.RefreshToolTip();
    }
    internal void DismissTileHoverPreview() => _tileHoverPreview.Clear();

    /// <summary>The shell saves the view the person picked (the profile's <c>BooruPageView</c>).</summary>
    internal Action<BooruResultView>? SaveResultView { get; set; }
    /// <summary>The shell saves the tile size the person chose (the profile's <c>BooruTileSize</c>).</summary>
    internal Action<MediaTileSize>? SaveTileSize { get; set; }
    internal Action<BooruTileFit>? SaveTileFit { get; set; }
    internal Action<BooruTileInfo>? SaveTileInfo { get; set; }
    internal BooruResultView ResultView => _resultView;
    internal MediaTileSize TileSize => _tileSize;
    /// <summary>The tile panel while the tiles are shown and there are hits (tests and smokes).</summary>
    internal BooruTilePanel? TilePanel => _tiles;
    internal ThreeWayToggle ViewToggle => _viewToggle;

    /// <summary>The hit cards or tiles that are shown now, in order.</summary>
    private IReadOnlyList<Control> ResultCards => _tiles is { } tiles && ReferenceEquals(tiles.Parent, _results) ? tiles.Children : _results.Children;

    /// <summary>Restores the saved view and tile size (the shell, when the page is built); nothing is saved back.</summary>
    internal void RestoreResultView(BooruResultView view, MediaTileSize size,
        BooruTileFit fit = BooruTileFit.Crop, BooruTileInfo info = BooruTileInfo.Hover)
    {
        if (_closed) return;
        _resultView = view;
        _tileSize = Enum.IsDefined(size) ? size : MediaTileSize.Medium;
        _tileFit = fit;
        _tileInfo = info;
        Render(force: true);
    }

    /// <summary>Shows the hits as the list or as tiles; the choice is saved when it came from the person.</summary>
    internal void SetResultView(BooruResultView view, bool save)
    {
        if (_closed || view == _resultView) { SyncViewBar(); return; }
        if (view == BooruResultView.Gallery)
        {
            _galleryReturn = _resultView;
            _resultScroll.ScrollToHome();
        }
        bool focus = _results.IsKeyboardFocusWithin;
        string? focused = focus ? (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual)?.GetSelfAndVisualAncestors()
            .OfType<Control>().FirstOrDefault(control => control.Name?.StartsWith("BooruResult:", StringComparison.Ordinal) == true)?.Name : null;
        if (focused is null && focus && _resultView == BooruResultView.Gallery && _cursorPostId is { } leaving) focused = "BooruResult:" + leaving;
        _resultView = view;
        Render(force: true);
        if (save)
        {
            SaveResultView?.Invoke(view);
            if (view == BooruResultView.Gallery) ShowInGallery(_model.Search.View, requestSample: true);
        }
        if (view == BooruResultView.Gallery)
        {
            FocusGalleryStage();
            // The segmented control moves focus to the newly selected segment after its keyboard handler runs.
            Dispatcher.UIThread.Post(() => { if (_viewToggle.IsKeyboardFocusWithin) FocusGalleryStage(); }, DispatcherPriority.Loaded);
        }
        else if (focused is not null) FocusHit(focused["BooruResult:".Length..]);
    }

    private bool CanUpdateGridInPlace(BooruSearchView view)
    {
        if (_renderedResultRevision != view.ResultRevision) return false;
        ImmutableArray<BooruResultRowView> shown = view.VisibleRows;
        bool mediaEvidenceCurrent = _model.Search.ResultMediaEvidenceCurrent(view);
        if (_renderedMediaEvidenceCurrent != mediaEvidenceCurrent
            && shown.Any(row => row.Load == BooruRowLoad.AlreadyLoaded))
            return false;
        if (ResultActionsChanged(shown)) return false;
        return _resultView != BooruResultView.Grid
            || shown.IsEmpty
            || (_tiles is { } tiles && ReferenceEquals(tiles.Parent, _results) && tiles.Children.Count == shown.Length);
    }

    /// <summary>Sets the tile size (shown at once, saved once); false when it is the current one.</summary>
    internal bool ChooseTileSize(MediaTileSize size) => ChooseTileSize(size, revealFocusedTile: false);

    private bool ChooseTileSize(MediaTileSize size, bool revealFocusedTile)
    {
        if (_closed || !Enum.IsDefined(size) || size == _tileSize) { SyncViewBar(); return false; }
        bool wasLarge = _tileSize == MediaTileSize.Large;
        _tileSize = size;
        BooruSearchView view = _model.Search.View;
        if (!CanUpdateGridInPlace(view))
        {
            _pendingFocusedTileReveal = null;
            Render(force: true);
        }
        else
        {
            _tileHoverPreview.Clear();
            _resultMiddleClick.Cancel();
            if (_resultView == BooruResultView.Grid && _tiles is { } tiles)
            {
                _pendingFocusedTileReveal = revealFocusedTile
                    && FocusedResultTile(tiles, out IInputElement? focused) is { } focusedTile
                    && focused is not null
                    ? (tiles, _renderedResultRevision, focusedTile, focused)
                    : null;
                tiles.MinimumColumnWidth = BooruTileMetrics.CellWidth(_tileSize);
                ResetGridPreviewLayout();
                if (wasLarge && _tileSize != MediaTileSize.Large) ReleaseSavedTileOriginalsAndRebind();
            }
            else
            {
                _pendingFocusedTileReveal = null;
            }
            SyncViewBar();
            _booruView?.Refresh();
        }
        SaveTileSize?.Invoke(size);
        return true;
    }

    internal void ChooseTileFit(BooruTileFit fit)
    {
        if (_closed || fit == _tileFit) return;
        _tileFit = fit;
        BooruSearchView view = _model.Search.View;
        if (!CanUpdateGridInPlace(view))
        {
            Render(force: true);
        }
        else
        {
            _tileHoverPreview.Clear();
            _resultMiddleClick.Cancel();
            if (_resultView == BooruResultView.Grid && _tiles is { } tiles)
            {
                bool crop = _tileFit == BooruTileFit.Crop;
                Stretch stretch = crop ? Stretch.UniformToFill : Stretch.Uniform;
                foreach (ResultPreview preview in _resultPreviews.Values) preview.Image.Stretch = stretch;
                ResetGridPreviewLayout();
                if (tiles is { IsArrangeValid: true, Bounds.Width: > 0 })
                {
                    var layout = (Width: tiles.Bounds.Width, Columns: tiles.MeasuredColumns, Rows: tiles.MeasuredRows,
                        Scale: _gridPreviewScaleOwner?.RenderScaling ?? 1,
                        BudgetMiB: Config.MediaDecoderOptions.Current.ActivePreviewMiB,
                        Size: _tileSize, Fit: _tileFit,
                        MaximumWidth: ReadGallerySampleSettings().MaximumWidth);
                    _gridPreviewLayout = layout;
                    UpdateGridPreviewTargets(layout.Scale, layout.BudgetMiB);
                }
            }
            SyncViewBar();
            _booruView?.Refresh();
        }
        SaveTileFit?.Invoke(fit);
    }

    internal void ChooseTileInfo(BooruTileInfo info)
    {
        if (_closed || info == _tileInfo) return;
        _tileInfo = info;
        foreach (Control child in ResultCards)
            if (child is ResultTile tile) tile.SetInfo(info);
        SaveTileInfo?.Invoke(info);
    }

    private void BuildResultViewBar()
    {
        _sizeGroup.Children.Add(_sizeSmall);
        _sizeGroup.Children.Add(_sizeMedium);
        _sizeGroup.Children.Add(_sizeLarge);
        AutomationProperties.SetControlTypeOverride(_sizeGroup, Avalonia.Automation.Peers.AutomationControlType.Group);
        foreach ((ToggleButton button, MediaTileSize size) in new[] { (_sizeSmall, MediaTileSize.Small), (_sizeMedium, MediaTileSize.Medium), (_sizeLarge, MediaTileSize.Large) })
            button.Click += (_, _) => ChooseTileSize(size);
        _viewToggle.SelectionChanged += (_, _) =>
        {
            if (!_syncingView) SetResultView(_viewToggle.SelectedIndex switch { 1 => BooruResultView.Grid, 2 => BooruResultView.Gallery, _ => BooruResultView.List }, save: true);
        };
        _viewBar.Children.AddRange([_sizeGroup, _viewToggle, _viewOptionsButton, _panelSlot]);
        _panelSlot.Children.Add(_mediaToggle);
        foreach ((ToggleButton button, ToolbarLabel label, _) in ResultSegments())
        {
            button.Content = label;
            button.Padding = default;
            button.MinWidth = button.MinHeight = 0;
            button[!HeightProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(WorkspaceTokens.SizeControl);
        }
    }

    private void RenderResultViewBar(BooruSearchView view)
    {
        _viewBar.IsVisible = IsCurrentSearchSurface();
        _viewToggle.IsVisible = !view.Rows.IsEmpty || CanPage(view);
        ViewFlyout.LocalizeTrigger(_viewOptionsButton, _viewOptionsLabel, "booru.view", "booru");
        _booruView?.Refresh();
        foreach ((ToggleButton button, ToolbarLabel content, string key) in ResultSegments())
        {
            string label = Texts.T(key);
            string hint = Texts.T(button == _viewToggle.First ? "booru.ui.view.listHint"
                : button == _viewToggle.Second ? "booru.ui.view.gridHint" : "booru.gallery.hint");
            SetSearchCaption(content, label);
            AutomationProperties.SetName(button, label);
            ToolTip.SetTip(button, label + " · " + hint);
            AutomationProperties.SetHelpText(button, hint);
        }
        AutomationProperties.SetName(_viewToggle, Texts.T("tagging.page.view"));
        AutomationProperties.SetName(_sizeGroup, Texts.T("booru.ui.tile.sizeName"));
        Describe(_sizeSmall, "S", "media.layout.size.small");
        Describe(_sizeMedium, "M", "media.layout.size.medium");
        Describe(_sizeLarge, "L", "media.layout.size.large");
        // Row 2 has no budget for the tile size: it is chosen in the view segments' context menu (booru-design-final 3.1).
        _sizeGroup.IsVisible = false;
        // Keep cards and tiles clear of the overlay scrollbar, including when it appears after a resize.
        _resultScroll.AllowAutoHide = _resultView != BooruResultView.Grid;
        _resultScroll.VerticalScrollBarVisibility = _resultView switch
        {
            BooruResultView.Grid => ScrollBarVisibility.Visible,
            BooruResultView.Gallery => ScrollBarVisibility.Hidden,
            _ => ScrollBarVisibility.Auto
        };
        SyncViewBar();

        // The letters S, M and L are the size marks themselves (the same in every language); the words are the tooltip and the accessible name.
        static void Describe(ToggleButton button, string letter, string nameKey)
        {
            button.Content = letter;
            AutomationProperties.SetName(button, Texts.T(nameKey));
            ToolTip.SetTip(button, Texts.T(nameKey));
        }
    }

    private void SyncViewBar()
    {
        _syncingView = true;
        try
        {
            _viewToggle.SelectedIndex = _resultView switch { BooruResultView.Grid => 1, BooruResultView.Gallery => 2, _ => 0 };
            _sizeSmall.IsChecked = _tileSize == MediaTileSize.Small;
            _sizeMedium.IsChecked = _tileSize == MediaTileSize.Medium;
            _sizeLarge.IsChecked = _tileSize == MediaTileSize.Large;
        }
        finally { _syncingView = false; }
    }

    /// <summary>Builds the hits of <paramref name="view"/> into the results panel: the cards of the list, or the one tile panel.</summary>
    private void RebuildResults(BooruSearchView view, bool preserveFocus)
    {
        _pendingFocusedTileReveal = null;
        ResetGridPreviewLayout();
        _tileHoverPreview.Clear();
        _resultMiddleClick.Cancel();
        if (_resultView == BooruResultView.Gallery && view.Rows.Any())
        {
            RebuildGallery(view);
            return;
        }
        bool returningFromGallery = ReferenceEquals(_gallery.Parent, _results);
        ReleaseGallery();
        if (_resultView != BooruResultView.Grid || !view.Rows.Any())
        {
            _tiles = null;
            RebuildPanel(_results, () => NumberHits(view.Rows.Select(row => CreateResultCard(row, BindResult(view, row))).ToList()),
                preserveFocus: preserveFocus && !returningFromGallery, resultRevision: view.ResultRevision);
            ApplyCursor();
            return;
        }
        BooruTilePanel tiles = new()
        {
            Name = "BooruTiles",
            MinimumColumnWidth = BooruTileMetrics.CellWidth(_tileSize),
            FillSingleRow = view.Rows.Length >= view.PagerLimits.PostsPerPage
        };
        // The size keys and Ctrl+wheel answer only over these tiles (the handlers sit on the panel, which is made again with every rebuild).
        TileSizeInput? sizeInput = null;
        sizeInput = TileSizeInput.Install(tiles, TileSizeCommands.Media, () => _tileSize,
            size => ChooseTileSize(size, revealFocusedTile: sizeInput?.IsHandlingKey == true));
        AutomationProperties.SetName(tiles, Texts.T("booru.ui.tile.listName"));
        AutomationProperties.SetControlTypeOverride(tiles, Avalonia.Automation.Peers.AutomationControlType.List);
        _tiles = tiles;
        RebuildPanel(_results, () =>
        {
            foreach (Control tile in NumberHits(view.Rows.Select(row => CreateResultTile(row, BindResult(view, row))).ToList())) tiles.Children.Add(tile);
            return new List<Control> { tiles };
        }, preserveFocus: preserveFocus && !returningFromGallery, resultRevision: view.ResultRevision);
        ApplyCursor();
    }

    private void AttachGridPreviewLayout()
    {
        LayoutUpdated += OnGridPreviewLayoutChanged;
        _gridPreviewScaleOwner = TopLevel.GetTopLevel(this);
        if (_gridPreviewScaleOwner is not null) _gridPreviewScaleOwner.ScalingChanged += OnGridPreviewLayoutChanged;
    }

    private void DetachGridPreviewLayout()
    {
        LayoutUpdated -= OnGridPreviewLayoutChanged;
        if (_gridPreviewScaleOwner is not null) _gridPreviewScaleOwner.ScalingChanged -= OnGridPreviewLayoutChanged;
        _gridPreviewScaleOwner = null;
        _pendingFocusedTileReveal = null;
        ResetGridPreviewLayout();
    }

    private void ResetGridPreviewLayout()
    {
        _gridPreviewResize?.Dispose();
        _gridPreviewResize = null;
        _gridPreviewLayout = null;
    }

    private void OnGridPreviewLayoutChanged(object? sender, EventArgs e)
    {
        if (_closed || _tiles is not { IsArrangeValid: true, Bounds.Width: > 0 } tiles) return;
        TryRevealPendingFocusedTile(tiles);
        var layout = (Width: tiles.Bounds.Width, Columns: tiles.MeasuredColumns, Rows: tiles.MeasuredRows, Scale: _gridPreviewScaleOwner?.RenderScaling ?? 1,
            BudgetMiB: Config.MediaDecoderOptions.Current.ActivePreviewMiB, Size: _tileSize, Fit: _tileFit,
            MaximumWidth: ReadGallerySampleSettings().MaximumWidth);
        if (_gridPreviewLayout == layout) return;
        bool immediate = _gridPreviewLayout is not { } previous || previous.MaximumWidth != layout.MaximumWidth;
        _gridPreviewLayout = layout;
        if (immediate)
        {
            UpdateGridPreviewTargets(layout.Scale, layout.BudgetMiB);
            return;
        }

        // Keep the existing bitmaps while a window or splitter drag changes the tile sizes.
        _gridPreviewResize?.Dispose();
        _gridPreviewResize = DispatcherTimer.RunOnce(() =>
        {
            _gridPreviewResize = null;
            UpdateGridPreviewTargets(layout.Scale, layout.BudgetMiB);
        }, TimeSpan.FromMilliseconds(120));
    }

    private void UpdateGridPreviewTargets(double scale, int budgetMiB)
    {
        if (_resultPreviews.Count == 0) return;
        // A crop retains up to two square slots' worth of pixels for the hover preview.
        int bytesPerSlotPixel = _tileFit == BooruTileFit.Crop ? 8 : 4;
        double budget = budgetMiB * 1048576d;
        double budgetEdge = Math.Floor(Math.Sqrt(budget / (_resultPreviews.Count * bytesPerSlotPixel)));
        BooruGallerySampleLimits limits = ReadGallerySampleSettings();
        bool crop = _tileFit == BooruTileFit.Crop;
        foreach (var (post, preview) in _resultPreviews)
        {
            Rect bounds = preview.Frame.Bounds;
            if (bounds.Width <= 0 || bounds.Height <= 0) continue;
            int edge = (int)Math.Min(Math.Ceiling(Math.Max(bounds.Width, bounds.Height) * scale), budgetEdge);
            ThumbnailTarget previous = preview.Target;
            ThumbnailTarget updated = new(edge, crop);
            bool targetChanged = previous != updated;
            if (targetChanged) preview.Target = updated;
            if (preview.Row is not { } row) continue;
            if (targetChanged)
            {
                _bitmaps.Remove((post, previous), out CachedBitmap? obsolete);
                _savedTileOriginals.Remove((post, previous), out SavedTileOriginal? obsoleteOriginal);
                using (obsolete)
                using (obsoleteOriginal)
                {
                    if (row.Preview == BooruPreviewState.Ready || CanUseSavedTileOriginal(row))
                        BindPreviewBitmap(row, preview, limits);
                    else
                        ShowPreview(preview, null, row.Preview);
                }
            }
            else if (CanUseSavedTileOriginal(row))
            {
                BooruPreviewState originalState = TryStartSavedTileOriginal(row, preview, limits);
                if (preview.Image.Source is null && originalState != BooruPreviewState.Ready)
                    ShowPreview(preview, null, CombineNoBitmapPreviewState(ProviderPreviewState(row, preview.Target, limits), originalState));
            }
        }
        PruneBitmaps();
    }

    private Control? FocusedResultTile(BooruTilePanel tiles, out IInputElement? focused)
    {
        focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        if (focused is not Visual visual) return null;
        return visual.GetSelfAndVisualAncestors().OfType<Control>()
            .FirstOrDefault(control => ReferenceEquals(control.Parent, tiles));
    }

    private void TryRevealPendingFocusedTile(BooruTilePanel tiles)
    {
        if (_pendingFocusedTileReveal is not { } pending) return;
        _pendingFocusedTileReveal = null;
        if (_closed || _resultView != BooruResultView.Grid
            || !ReferenceEquals(_tiles, pending.Panel) || !ReferenceEquals(tiles, pending.Panel)
            || !ReferenceEquals(tiles.Parent, _results)
            || _renderedResultRevision != pending.Revision || _model.Search.View.ResultRevision != pending.Revision
            || !ReferenceEquals(pending.Tile.Parent, tiles) || !pending.Tile.IsEffectivelyVisible)
            return;
        IInputElement? currentFocus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        if (!ReferenceEquals(currentFocus, pending.Focused)) return;
        pending.Tile.BringIntoView();
    }

    private Control CreateResultTile(BooruResultRowView row, ResultActions result)
    {
        using var phase = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.Template);
        BooruPostView post = row.Post;
        string postId = post.PostId;
        Stretch stretch = _tileFit == BooruTileFit.Crop ? Stretch.UniformToFill : Stretch.Uniform;
        Border preview = CreatePreview(result.Target.Revision, row, double.NaN, decodeEdge: 0, tileStretch: stretch);
        ResultPreview picturePreview = _resultPreviews[post.Identity];
        Func<Bitmap?> readThumbnail = () => result.IsCurrent()
            && _resultPreviews.TryGetValue(post.Identity, out ResultPreview? current) && ReferenceEquals(picturePreview, current)
            && current.Row is { } bound && (bound.Preview == BooruPreviewState.Ready || bound.Load == BooruRowLoad.AlreadyLoaded)
            && PreviewTreatment(bound.Post) == BooruPreviewTreatment.Show
                ? current.Image.Source as Bitmap : null;
        preview.PointerMoved += (_, pointer) => TrackResultTileHover(preview, pointer, picturePreview, result, readThumbnail);
        preview.PointerExited += (_, _) =>
        {
            if (ReferenceEquals(_hoverAnchor, preview)) ClearTilePlayback();
        };

        Panel badges = new() { IsHitTestVisible = false };
        WithPreviewCorners(preview, post, double.NaN, badges);
        bool hasLocal = row.Load == BooruRowLoad.AlreadyLoaded;
        Border local = CreateSavedLabel(postId, hasLocal);
        DockPanel.SetDock(local, Dock.Right);
        Border caption = CreateTileCaption(post);
        DockPanel footer = new() { VerticalAlignment = VerticalAlignment.Bottom, Children = { local, caption } };
        Panel details = new() { Children = { footer, badges } };
        if (CreateAttribution(post, result) is { IsVisible: true } attribution)
        {
            // Keep the source link within the picture and above the caption with a bordered overlay surface.
            Border attributionHost = new()
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(WorkspaceMetrics.Space4, 0, WorkspaceMetrics.Space4, WorkspaceTokens.Space(32)),
                Padding = new Thickness(WorkspaceMetrics.Space4, WorkspaceMetrics.Space2),
                MaxHeight = BooruListLayoutSettings.ActionHeight * 2,
                ClipToBounds = true,
                Child = attribution
            };
            BooruGalleryPanel.ApplyOverlaySurface(attributionHost);
            details.Children.Add(attributionHost);
        }
        Button save = CreateTileSaveButton(row, result);
        CheckBox select = CreateHitSelection(result);
        select.Focusable = select.IsTabStop = false;
        WrapPanel actions = new()
        {
            Name = "BooruViewerActions:" + postId, ItemSpacing = 4, LineSpacing = 4, Classes = { "booru-tile-actions" },
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 4, 4, 0), Children = { save, select }
        };
        Border bar = new()
        {
            Name = "BooruTileBar:" + postId, Classes = { "booru-tile-bar" }, Width = BooruTileMetrics.SelectionBar,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Stretch, IsHitTestVisible = false
        };
        AutomationProperties.SetAccessibilityView(bar, AccessibilityView.Raw);
        ResultTile tile = new(postId, details, caption, bar, save, select, () => _tileHoverPreview.Enabled)
        {
            Name = "BooruResult:" + postId,
            Child = new Panel { Children = { preview, details, bar, actions } },
            ClipToBounds = true, Classes = { "booru-tile" }
        };
        tile.ShowSelection(_selectedResults.Contains(postId));
        ConfigureHitCard(tile, row, result);
        string providerFacts = BooruText.ProviderRatingAndScore(post);
        string tooltip = Texts.T("booru.ui.post.title", postId) + " · " + providerFacts;
        string? tileName = AutomationProperties.GetName(tile);
        tile.SetDescription(BooruText.LocalLoad(row) is { } load ? tooltip + " · " + load : tooltip,
            tileName, AutomationProperties.GetHelpText(tile));
        tile.GotFocus += (_, e) => tile.Classes.Set("booru-tile-keyboard-focus", WorkspaceFocusInput.IsKeyboard(e.NavigationMethod));
        tile.AddHandler(InputElement.PointerPressedEvent, (_, _) => tile.Classes.Remove("booru-tile-keyboard-focus"),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        tile.SetInfo(_tileInfo);
        picturePreview.TreatmentChanged = tile.SetTreatment;
        tile.SetTreatment(picturePreview.Presentation.Treatment);
        _resultStatuses.Add(post.Identity, new(tile, current =>
        {
            bool saved = current.Load == BooruRowLoad.AlreadyLoaded;
            local.IsVisible = saved;
            PresentTileSaveStatus(save, current, result, result.LoadCommand(current));
            tile.SetDescription(BooruText.LocalLoad(current) is { } status ? tooltip + " · " + status : tooltip,
                tileName, DescribeHitStatus(current, result));
        }));
        return tile;
    }

    private static Border CreateSavedLabel(string postId, bool saved)
    {
        Border label = new()
        {
            Name = "BooruResultLocal:" + postId, IsVisible = saved, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Padding = new Thickness(WorkspaceMetrics.Space4, WorkspaceMetrics.Space4),
            [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.MediaOverlayScrim"),
            Child = new TextBlock
            {
                Text = "✓ " + Texts.T("booru.panel.saved"), Classes = { "workspace-meta" },
                TextTrimming = TextTrimming.CharacterEllipsis,
                [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.OnMediaOverlayScrim")
            }
        };
        AutomationProperties.SetName(label, Texts.T("booru.ui.tile.local"));
        return label;
    }

    private static Border CreateTileCaption(BooruPostView post)
    {
        TrimTipTextBlock line = new()
        {
            Name = "BooruTileLine:" + post.PostId, Text = BooruTileMetrics.Line(post.Rating, post.Score),
            Classes = { "workspace-meta", "tnum" }, VerticalAlignment = VerticalAlignment.Center,
            [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.OnMediaOverlayScrim")
        };
        Border dot = new()
        {
            Name = "BooruTileRatingDot:" + post.PostId,
            Width = TileRatingDotSize, Height = TileRatingDotSize,
            CornerRadius = new CornerRadius(TileRatingDotSize / 2),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            [!Border.BackgroundProperty] = new DynamicResourceExtension(BooruText.RatingBrush(post.Rating))
        };
        // A Raised well keeps dark Light-mode rating inks readable (>= 4.5:1) over the dark media scrim.
        Border dotWell = new()
        {
            Width = TileRatingBadgeSize, Height = TileRatingBadgeSize,
            CornerRadius = new CornerRadius(TileRatingBadgeSize / 2),
            BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center,
            [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Raised"),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.MediaOverlayBorder"),
            Child = dot
        };
        Border caption = new()
        {
            Name = "BooruTileCaption:" + post.PostId, Classes = { "booru-tile-caption" },
            IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Bottom,
            BorderThickness = new Thickness(0, 1, 0, 0),
            [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.MediaOverlayScrim"),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.MediaOverlayBorder"),
            Padding = new Thickness(WorkspaceMetrics.Space8, WorkspaceMetrics.Space8, WorkspaceMetrics.Space8, WorkspaceMetrics.Space4),
            Child = new DockPanel { HorizontalSpacing = WorkspaceMetrics.Space4, Children = { dotWell, line } }
        };
        AutomationProperties.SetAccessibilityView(caption, AccessibilityView.Raw);
        return caption;
    }

    private sealed class ResultTile(string postId, Panel details, Border caption, Border bar, Button save, CheckBox select, Func<bool> pictureHover) : Border
    {
        private string? _facts, _name, _help;
        private BooruTileInfo _info;
        private BooruPreviewTreatment? _treatment;

        protected override Type StyleKeyOverride => typeof(Border);
        internal string PostId { get; } = postId;

        internal void ShowSelection(bool selected)
        {
            select.IsChecked = selected;
            Classes.Set("booru-tile-selected", selected);
            bar.IsVisible = selected;
        }

        internal void SetDescription(string facts, string? name, string? help)
        {
            bool firstDescription = _facts is null;
            _facts = facts;
            _name = name;
            _help = help;
            if (firstDescription) ViewportToolTip.SetLazyText(this, facts);
            if (_treatment == BooruPreviewTreatment.Show) ApplyAccessibleDescription(exposed: true);
            RefreshToolTip();
        }

        internal void SetInfo(BooruTileInfo info)
        {
            _info = info;
            caption.IsVisible = info != BooruTileInfo.Off;
            Classes.Set("booru-tile-info-hover", info == BooruTileInfo.Hover);
            RefreshToolTip();
        }

        internal void SetTreatment(BooruPreviewTreatment treatment)
        {
            if (_treatment == treatment) return;
            _treatment = treatment;
            bool exposed = treatment == BooruPreviewTreatment.Show;
            details.IsVisible = exposed;
            save.IsVisible = treatment != BooruPreviewTreatment.Hide;
            ApplyAccessibleDescription(exposed);
            RefreshToolTip();
        }

        private void ApplyAccessibleDescription(bool exposed)
        {
            AutomationProperties.SetName(this, exposed ? _name : Texts.T("booru.ui.post.title", PostId));
            AutomationProperties.SetHelpText(this, exposed ? _help : null);
        }

        internal void RefreshToolTip()
        {
            ToolTip.SetIsOpen(this, false);
            string? tip = !pictureHover() && _info != BooruTileInfo.Off && _treatment == BooruPreviewTreatment.Show ? _facts : null;
            ToolTip.SetTip(this, tip);
        }
    }

    private void ToggleHitSelection(string postId)
    {
        bool selected = _selectedResults.Add(postId);
        if (!selected) _selectedResults.Remove(postId);
        BooruSearchView view = _model.Search.View;
        if (_tiles is { } tiles)
        {
            foreach (Control child in tiles.Children)
                if (child is ResultTile tile && tile.PostId == postId) { tile.ShowSelection(selected); break; }
            RenderResultSelection(view);
            RenderMediaSidebar(view);
        }
        else if (_resultView == BooruResultView.List)
        {
            ShowListSelection(postId, selected);
            RenderResultSelection(view);
        }
        else Render(force: true);
    }

}
