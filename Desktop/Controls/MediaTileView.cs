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
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly SlotImage? _slotImage;
    private readonly Func<bool>? _canRevealBooruPreview;
    private TileLoadingSkeleton? _loadingSkeleton;
    private BooruPreviewPresentation? _booruPreview;
    private readonly Border _selectionCheck;
    private readonly Border? _selectionRing;
    private IDisposable? _selection;
    private bool _hasThumbnailFade;
    private bool _hoverScaleActive;

    protected override Type StyleKeyOverride => typeof(Grid);

    internal MediaTileView(Control placeholder, ToggleButton favorite, MediaBadgeView badges, string selectionName,
        bool favoriteAtTopLeft = false, Func<bool>? canRevealBooruPreview = null, bool selectionRing = false,
        Control? titleBadge = null)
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
        if (Badges.FixedSlot)
        {
            _selectionCheck.Margin = new Thickness(0, CornerInset, CornerInset, 0);
            _preview.InsetMark = _selectionCheck;
            // Keep Image.Source stable in a fixed slot. Updating a cached bitmap
            // only redraws the image and the badges at the current slot size.
            _slotImage = new SlotImage();
            _image.Source = _slotImage;
            _preview.PictureUsesSlot = true;
        }
        UpdateSelectionInset();
        Badges.PlanChanged += UpdateSelectionInset;
        favorite.Classes.Add(QuietFavoriteClass);
        favorite.HorizontalAlignment = favoriteAtTopLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        favorite.VerticalAlignment = favoriteAtTopLeft ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        favorite.Margin = favoriteAtTopLeft ? new Thickness(CornerInset, CornerInset, 0, 0) : new Thickness(0, 0, CornerInset, CornerInset);

        _canRevealBooruPreview = canRevealBooruPreview;
        _preview.Children.Add(_image);
        _preview.Children.Add(placeholder);
        _preview.Children.Add(Badges);
        _preview.Children.Add(_selectionCheck);
        _preview.Children.Add(favorite);
        _preview.PointerEntered += OnPreviewPointerEntered;
        _preview.PointerExited += OnPreviewPointerExited;
        Children.Add(_preview);
        Control titleLine = Title;
        if (titleBadge != null)
        {
            DockPanel.SetDock(titleBadge, Dock.Right);
            titleLine = new DockPanel { Children = { titleBadge, Title } };
        }
        SetRow(titleLine, 1);
        Children.Add(titleLine);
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
    internal TileLoadingSkeleton LoadingSkeleton
    {
        get
        {
            if (_loadingSkeleton is null)
            {
                _loadingSkeleton = new TileLoadingSkeleton();
                _preview.Children.Insert(0, _loadingSkeleton);
            }
            return _loadingSkeleton;
        }
    }

    internal bool IsLoading => _loadingSkeleton?.IsLoading == true;

    internal void SetLoading(bool loading)
    {
        if (loading) LoadingSkeleton.IsLoading = true;
        else if (_loadingSkeleton is { } skeleton) skeleton.IsLoading = false;
    }
    internal BooruPreviewTreatment PresentedThumbnailTreatment => _booruPreview?.Treatment ?? BooruPreviewTreatment.Show;

    internal void SetPreviewTreatment(BooruPreviewTreatment treatment, bool resetReveal)
    {
        if (treatment != BooruPreviewTreatment.Show)
        {
            ResetHoverScale();
            if (_booruPreview is null && _canRevealBooruPreview is { } canReveal)
            {
                int index = _preview.Children.IndexOf(_image);
                _preview.Children.RemoveAt(index);
                _booruPreview = new BooruPreviewPresentation(_image, canReveal, shortcutContext: "media");
                _booruPreview.SetTreatment(treatment, resetReveal);
                _preview.PictureHost = _booruPreview;
                _preview.Children.Insert(index, _booruPreview);
                return;
            }
        }
        _booruPreview?.SetTreatment(treatment, resetReveal);
    }

    // The host keeps the lease, including when the visual is detached or reused.
    internal Bitmap? Thumbnail
    {
        set => ShowThumbnail(value, arrivedAsync: false);
    }

    /// <summary>
    /// Sets the tile's thumbnail bitmap. An asynchronous arrival can fade via Composition once scrolling rests.
    /// </summary>
    internal void ShowThumbnail(Bitmap? value, bool arrivedAsync)
    {
        if (value == null)
        {
            CompositionMotion.ClearThumbnailFade(_image, _hasThumbnailFade);
            _hasThumbnailFade = false;
            ResetHoverScale();
            SetPicture(null);
            return;
        }

        SetLoading(false);
        SetPicture(value);
        CompositionMotion.ClearThumbnailFade(_image, _hasThumbnailFade);
        _hasThumbnailFade = arrivedAsync && CompositionMotion.FadeInThumbnail(_image, arrivedAsync: true, hasSource: true);
    }

    private bool HasBitmap => _slotImage is { } slot ? slot.Bitmap != null : _image.Source != null;

    private void SetPicture(Bitmap? bitmap)
    {
        double? aspect = bitmap is null ? null : MediaSlotGeometry.AspectOf(bitmap);
        if (_slotImage is not { } slot)
        {
            _image.Source = bitmap;
            _preview.Aspect = aspect;
            return;
        }
        if (ReferenceEquals(slot.Bitmap, bitmap)) return;
        slot.Bitmap = bitmap;
        _image.InvalidateVisual();
        _preview.Aspect = aspect;
        ShowBadges(Badges.State);
    }

    private sealed class SlotImage : IImage
    {
        internal Bitmap? Bitmap { get; set; }
        public Size Size => Bitmap?.Size ?? new Size(1, 1);
        public void Draw(DrawingContext context, Rect sourceRect, Rect destRect)
        {
            if (Bitmap is { } bitmap) context.DrawImage(bitmap, sourceRect, destRect);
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
        if (!MotionPolicy.IsFull || !HasBitmap || PresentedThumbnailTreatment != BooruPreviewTreatment.Show)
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
        _hoverScaleActive = CompositionMotion.ApplyTileHover(_image, hovered: false, hasVisualContent: HasBitmap, _hoverScaleActive);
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
        if (Badges.FixedSlot) _preview.MarkEndInset = inset - CornerInset;
        else if (_selectionCheck.Margin.Top != CornerInset || _selectionCheck.Margin.Right != inset)
            _selectionCheck.Margin = new Thickness(0, CornerInset, inset, 0);
    }
}
