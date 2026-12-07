using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace MeowChan.Desktop.Controls;

/// <summary>Letterboxes a bitmap in fixed bounds, allowing a source swap with only a redraw.</summary>
internal sealed class SlotImage : Image
{
    private readonly SlotSource _source = new();

    internal SlotImage() => Source = _source;

    protected override Type StyleKeyOverride => typeof(Image);

    // Image.Render fits the current bitmap inside these bounds. Keep Arrange
    // from fitting the control itself to the previous bitmap's aspect ratio.
    protected override Size ArrangeOverride(Size finalSize) => finalSize;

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
