using System;
using Avalonia.Automation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Motion;

namespace MeowChan.Desktop.Controls;

/// <summary>Tile presentation over a host-owned preview, badge state and actions.</summary>
internal sealed class MediaTileView : Grid
{
    private const double CornerInset = WorkspaceMetrics.Space4;
    private const double CornerGap = WorkspaceMetrics.Space4;
    internal const string QuietFavoriteClass = "tile-favorite-quiet";

    private readonly LetterboxPanel _preview = new() { MarksOnSlot = true };
    private readonly TileLoadingSkeleton _loadingSkeleton = new();
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly BooruPreviewPresentation? _booruPreview;
    private readonly Border _selectionCheck;
    private readonly Border? _selectionRing;
    private IDisposable? _selection;
    private bool _hasThumbnailFade;
    private bool _hoverScaleActive;

    protected override Type StyleKeyOverride => typeof(Grid);

    internal MediaTileView(Control placeholder, ToggleButton favorite, MediaBadgeView badges, string selectionName,
        bool favoriteAtTopLeft = false, Func<bool>? canRevealBooruPreview = null, bool selectionRing = false)
    {
        Badges = badges;
        _selectionCheck = WorkspaceChips.CreateSelectionCheck(selectionName);
        _selectionRing = selectionRing ? new Border
        {
            Name = selectionName + "Ring", Classes = { "tile-selection-ring" }, IsVisible = false,
            IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch
        } : null;
        if (_selectionRing != null) AutomationProperties.SetAccessibilityView(_selectionRing, AccessibilityView.Raw);
        _selectionCheck.HorizontalAlignment = HorizontalAlignment.Right;
        UpdateSelectionInset();
        Badges.PlanChanged += UpdateSelectionInset;
        favorite.Classes.Add(QuietFavoriteClass);
        favorite.HorizontalAlignment = favoriteAtTopLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        favorite.VerticalAlignment = favoriteAtTopLeft ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        favorite.Margin = favoriteAtTopLeft ? new Thickness(CornerInset, CornerInset, 0, 0) : new Thickness(0, 0, CornerInset, CornerInset);

        _preview.Children.Add(_loadingSkeleton);
        if (canRevealBooruPreview is not null)
        {
            _booruPreview = new(_image, canRevealBooruPreview);
            _preview.PictureHost = _booruPreview;
            _preview.Children.Add(_booruPreview);
        }
        else _preview.Children.Add(_image);
        _preview.Children.Add(placeholder);
        _preview.Children.Add(Badges);
        _preview.Children.Add(_selectionCheck);
        _preview.Children.Add(favorite);
        _preview.PointerEntered += OnPreviewPointerEntered;
        _preview.PointerExited += OnPreviewPointerExited;
        Children.Add(_preview);
        SetRow(Title, 1);
        Children.Add(Title);
        if (_selectionRing != null)
        {
            Grid.SetRowSpan(_selectionRing, 5);
            Children.Add(_selectionRing);
        }
    }

    internal TextBlock Title { get; } = new() { MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis };
    internal MediaBadgeView Badges { get; }
    internal Rect PictureBounds => _preview.PictureBounds;
    internal Control PictureSlot => _preview;
    internal TileLoadingSkeleton LoadingSkeleton => _loadingSkeleton;
    internal bool IsLoading => _loadingSkeleton.IsLoading;
    internal void SetLoading(bool loading) => _loadingSkeleton.IsLoading = loading;
    internal BooruPreviewTreatment PresentedThumbnailTreatment => _booruPreview?.Treatment ?? BooruPreviewTreatment.Show;

    internal void SetPreviewTreatment(BooruPreviewTreatment treatment, bool resetReveal)
    {
        if (treatment != BooruPreviewTreatment.Show) ResetHoverScale();
        _booruPreview?.SetTreatment(treatment, resetReveal);
    }

    // The host keeps the lease, including when the visual is detached or reused.
    internal Bitmap? Thumbnail
    {
        set => ShowThumbnail(value, arrivedAsync: false);
    }

    /// <summary>
    /// Sets the tile's thumbnail bitmap. Only asynchronous decode arrivals fade in via Composition;
    /// cache hits, handovers, resets and motion-off stay immediate with zero composition overhead.
    /// </summary>
    internal void ShowThumbnail(Bitmap? value, bool arrivedAsync)
    {
        if (value == null)
        {
            CompositionMotion.ClearThumbnailFade(_image, _hasThumbnailFade);
            _hasThumbnailFade = false;
            ResetHoverScale();
            _image.Source = null;
            _preview.Aspect = null;
            return;
        }

        _loadingSkeleton.IsLoading = false;
        _image.Source = value;
        _preview.Aspect = MediaSlotGeometry.AspectOf(value);
        if (arrivedAsync)
            _hasThumbnailFade = CompositionMotion.FadeInThumbnail(_image, arrivedAsync: true, hasSource: true);
        else
        {
            CompositionMotion.ClearThumbnailFade(_image, _hasThumbnailFade);
            _hasThumbnailFade = false;
        }
    }

    internal void SetPreviewSize(double width, double height, bool stretchWidth = false)
    {
        _preview.MaxWidth = _image.MaxWidth = stretchWidth ? double.PositiveInfinity : width;
        _preview.Height = _image.MaxHeight = height;
        RowDefinitions[0].Height = new GridLength(height);
    }

    internal void ShowBadges(in MediaBadgeState state) => Badges.Apply(state, _preview.PictureBounds.Size, _preview.Bounds.Size);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _selection = WorkspaceChips.ObserveSelection(this, _selectionCheck, _selectionRing);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ResetHoverScale();
        CompositionMotion.ClearThumbnailFade(_image, _hasThumbnailFade);
        _hasThumbnailFade = false;
        _selection?.Dispose();
        _selection = null;
        WorkspaceChips.ShowSelection(_selectionCheck, false, _selectionRing);
        base.OnDetachedFromVisualTree(e);
    }

    private void OnPreviewPointerEntered(object? sender, PointerEventArgs e)
    {
        if (!MotionPolicy.IsFull || _image.Source == null || PresentedThumbnailTreatment != BooruPreviewTreatment.Show)
            return;
        bool active = CompositionMotion.ApplyTileHover(_image, hovered: true, hasVisualContent: true, _hoverScaleActive);
        if (active && !_hoverScaleActive)
        {
            _hoverScaleActive = true;
            MotionPolicy.Changed += OnMotionPolicyChanged;
        }
    }

    private void OnPreviewPointerExited(object? sender, PointerEventArgs e)
    {
        if (!_hoverScaleActive) return;
        MotionPolicy.Changed -= OnMotionPolicyChanged;
        _hoverScaleActive = CompositionMotion.ApplyTileHover(_image, hovered: false, hasVisualContent: _image.Source != null, _hoverScaleActive);
    }

    private void OnMotionPolicyChanged(object? sender, EventArgs e)
    {
        if (!MotionPolicy.IsFull) ResetHoverScale();
    }

    private void ResetHoverScale()
    {
        if (!_hoverScaleActive) return;
        MotionPolicy.Changed -= OnMotionPolicyChanged;
        CompositionMotion.ResetTileHover(_image, _hoverScaleActive);
        _hoverScaleActive = false;
    }

    private void UpdateSelectionInset()
    {
        double reach = 0;
        foreach (PlacedBadge placed in Badges.Plan.Badges)
            if (placed.Badge.Corner == MediaBadgeCorner.TopRight)
                reach = Math.Max(reach, Badges.Slot.Width - placed.Bounds.Left);
        double inset = reach > 0 ? reach + CornerGap : CornerInset;
        if (_selectionCheck.Margin.Top != CornerInset || _selectionCheck.Margin.Right != inset)
            _selectionCheck.Margin = new Thickness(0, CornerInset, inset, 0);
    }
}
