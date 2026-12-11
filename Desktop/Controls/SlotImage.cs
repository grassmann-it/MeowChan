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

    internal SlotImage() => Source = _source;

    protected override Type StyleKeyOverride => typeof(Image);

    // Keep Arrange independent of the current bitmap's aspect ratio.
    protected override Size ArrangeOverride(Size finalSize) => finalSize;

    internal Rect PictureBounds => MediaSlotGeometry.Letterbox(Bounds.Size, MediaSlotGeometry.AspectOf(Bitmap), alignLeft: true);

    public override void Render(DrawingContext context)
    {
        if (Bitmap is { } bitmap && Bounds.Width > 0 && Bounds.Height > 0)
            _source.Draw(context, new Rect(bitmap.Size), PictureBounds);
    }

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
        public Size Size => Bitmap?.Size ?? new Size(1, 1);

        public void Draw(DrawingContext context, Rect sourceRect, Rect destRect)
        {
            if (Bitmap is { } bitmap) context.DrawImage(bitmap, sourceRect, destRect);
        }
    }
}
