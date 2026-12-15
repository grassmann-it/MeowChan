using System;
using Avalonia;
using Avalonia.Media.Imaging;
using MeowChan.Gallery;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// MR-03: decode an opened post's media at the physical size of its panel cell. The gallery decoder never enlarges a
/// source, and <see cref="DisplaySize"/> keeps the drawn bitmap at one physical pixel per source pixel at most.
/// </summary>
internal static class InspectorPostMedia
{
    /// <summary>Every post with at least one medium has one large preview field; additional media sit in the horizontal filmstrip below it.</summary>
    internal static int LargeSlotCount(int total) => total > 0 ? 1 : 0;

    internal static GalleryDecodeRequest.Fit Request(Size box, double scaling)
    {
        double scale = Scale(scaling);
        double width = double.IsFinite(box.Width) ? Math.Max(1, box.Width) : 1;
        double height = double.IsFinite(box.Height) ? Math.Max(1, box.Height) : 1;
        return new(Math.Max(1, Math.Ceiling(width * scale)), Math.Max(1, Math.Ceiling(height * scale)));
    }

    internal static PixelSize Target(GalleryImageInfo source, Size box, double scaling) =>
        GalleryFitTarget.Calculate(source, Request(box, scaling));

    internal static bool Covers(PixelSize decoded, GalleryImageInfo source, Size box, double scaling) =>
        decoded.Width > 0 && decoded.Height > 0 && GalleryFitTarget.Covers(decoded, Target(source, box, scaling));

    /// <summary>The largest DIP size that does not enlarge the decoded pixels and still fits the cell.</summary>
    internal static Size DisplaySize(PixelSize decoded, Size box, double scaling)
    {
        if (decoded.Width <= 0 || decoded.Height <= 0) return default;
        double scale = Scale(scaling);
        double width = Math.Min(double.IsFinite(box.Width) ? Math.Max(1, box.Width) : 1, decoded.Width / scale);
        double height = Math.Min(double.IsFinite(box.Height) ? Math.Max(1, box.Height) : 1, decoded.Height / scale);
        double factor = Math.Min(width / decoded.Width, height / decoded.Height);
        return new Size(decoded.Width * factor, decoded.Height * factor);
    }

    private static double Scale(double scaling) => double.IsFinite(scaling) && scaling > 0 ? scaling : 1;
}

/// <summary>A decoded first image of the next post, held until that post opens or the selection changes.</summary>
internal sealed record InspectorPostMediaPreload(GalleryEntryKey Entry, Bitmap Bitmap, GalleryImageInfo Info)
{
    internal bool Covers(Size box, double scaling) => InspectorPostMedia.Covers(Bitmap.PixelSize, Info, box, scaling);
}

/// <summary>One view-owned bitmap lease. Replacing or clearing it returns the previous bitmap exactly once.</summary>
internal sealed class InspectorPostMediaLease<T> where T : class
{
    private readonly Action<T> _release;
    private T? _value;

    internal InspectorPostMediaLease(Action<T> release) => _release = release;
    internal T? Value => _value;

    internal void Set(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        T? previous = _value;
        _value = value;
        if (!ReferenceEquals(previous, value) && previous != null) _release(previous);
    }

    internal void Clear()
    {
        T? previous = _value;
        _value = null;
        if (previous != null) _release(previous);
    }
}
