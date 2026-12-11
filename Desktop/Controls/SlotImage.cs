using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace MeowChan.Desktop.Controls;

/// <summary>Draws a tile bitmap flush with the caption in fixed bounds, allowing a source swap with only a redraw.</summary>
internal sealed class SlotImage : Image
{
    private readonly SlotSource _source = new();

    internal SlotImage()
    {
        Stretch = Stretch.Fill;
        Source = _source;
    }

    protected override Type StyleKeyOverride => typeof(Image);

    // Keep Arrange independent of the current bitmap's aspect ratio.
    protected override Size ArrangeOverride(Size finalSize) => finalSize;

    internal Rect PictureBounds => MediaSlotGeometry.Letterbox(Bounds.Size, MediaSlotGeometry.AspectOf(Bitmap), alignLeft: true);

    internal Bitmap? Bitmap
    {
        get => _source.Bitmap;
        set
        {
            if (ReferenceEquals(_source.Bitmap, value)) return;
            _source.Bitmap = value;
            InvalidateVisual();
        }
    }

    private sealed class SlotSource : IImage
    {
        internal Bitmap? Bitmap { get; set; }
        public Size Size => new(1, 1);

        public void Draw(DrawingContext context, Rect sourceRect, Rect destRect)
        {
            if (Bitmap is not { } bitmap || destRect.Width <= 0 || destRect.Height <= 0) return;
            Rect picture = MediaSlotGeometry.Letterbox(destRect.Size, MediaSlotGeometry.AspectOf(bitmap), alignLeft: true);
            context.DrawImage(bitmap, new Rect(bitmap.Size), new Rect(destRect.X + picture.X, destRect.Y + picture.Y, picture.Width, picture.Height));
        }
    }
}
