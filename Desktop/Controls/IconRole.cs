using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Controls;

/// <summary>Gives the existing vector presentations a role without changing their built-in layout or brush bindings.</summary>
internal sealed class IconRole : AvaloniaObject
{
    public static readonly AttachedProperty<string?> NameProperty =
        AvaloniaProperty.RegisterAttached<IconRole, Control, string?>("Name");

    public static readonly AttachedProperty<string?> GlyphProperty =
        AvaloniaProperty.RegisterAttached<IconRole, Path, string?>("Glyph");
    private static readonly ConditionalWeakTable<Dispatcher, Dictionary<string, Geometry>> InlineGeometry = new();

    static IconRole()
    {
        GlyphProperty.Changed.AddClassHandler<Path>((path, _) =>
        {
            if (GetGlyph(path) is { } glyph) FollowGlyph(path, glyph);
        });
        NameProperty.Changed.AddClassHandler<PathIcon>((icon, _) =>
        {
            if (GetName(icon) is { } role && !IconCatalog.Contains(role))
                IconCatalog.WarnUnknownRole(role, "path icon");
            Follow(icon, null);
        });
    }

    public static string? GetName(Control control) => control.GetValue(NameProperty);
    public static void SetName(Control control, string? value) => control.SetValue(NameProperty, value);
    public static string? GetGlyph(Path path) => path.GetValue(GlyphProperty);
    public static void SetGlyph(Path path, string? value) => path.SetValue(GlyphProperty, value);

    internal static void FollowGlyph(Path path, string glyph)
    {
        if (IconCatalog.FindInlineGlyph(glyph) is not { } definition)
        {
            IconCatalog.WarnUnknownRole(glyph, "inline vector");
            return;
        }
        Follow(path, definition.Role, () => GeometryFor(glyph, definition.Data));
    }

    internal static Geometry GeometryFor(string glyph)
    {
        if (IconCatalog.FindInlineGlyph(glyph) is { } definition) return GeometryFor(glyph, definition.Data);
        IconCatalog.WarnUnknownRole(glyph, "inline vector");
        return new StreamGeometry();
    }

    private static Geometry GeometryFor(string glyph, string data)
    {
        Dictionary<string, Geometry> cache = InlineGeometry.GetOrCreateValue(Dispatcher.CurrentDispatcher);
        if (!cache.TryGetValue(glyph, out Geometry? geometry)) cache.Add(glyph, geometry = Geometry.Parse(data));
        return geometry;
    }

    internal static void Follow(Path path, string role, Func<Geometry> fallback) => Follow(path, fallback, role);

    private static void Follow(Control control, Func<Geometry>? fallback, string? key = null)
    {
        IDisposable? data = null, opacity = null, fill = null, thickness = null;
        void Restore()
        {
            data?.Dispose();
            opacity?.Dispose();
            fill?.Dispose();
            thickness?.Dispose();
            data = opacity = fill = thickness = null;
        }

        void Refresh()
        {
            Restore();
            if (!control.IsAttachedToVisualTree()) return;
            if (control is Path vector && fallback != null) vector.Data ??= fallback();
            if ((key ?? GetName(control)) is not { } role || IconRuntime.Replacement(role) is not { } mask) return;

            var brush = new ImageBrush(mask) { Stretch = Stretch.Uniform };
            switch (control)
            {
                case Path { Data: { } geometry } path:
                    double width = double.IsNaN(path.Width) ? geometry.Bounds.Width + path.StrokeThickness : path.Width;
                    double height = double.IsNaN(path.Height) ? geometry.Bounds.Height + path.StrokeThickness : path.Height;
                    data = path.SetValue(Path.DataProperty, new RectangleGeometry(new Rect(new Size(width, height))), BindingPriority.Animation);
                    if (path.Fill == null) fill = path.Bind(Shape.FillProperty, path.GetObservable(Shape.StrokeProperty), BindingPriority.Animation);
                    thickness = path.SetValue(Shape.StrokeThicknessProperty, 0, BindingPriority.Animation);
                    break;
                case PathIcon icon:
                    data = icon.SetValue(PathIcon.DataProperty, new RectangleGeometry(new Rect(new Size(16, 16))), BindingPriority.Animation);
                    break;
                default:
                    return;
            }
            opacity = control.SetValue(Visual.OpacityMaskProperty, brush, BindingPriority.Animation);
        }

        IconRuntime.Follow(control, Refresh);
        control.AttachedToVisualTree += (_, _) => Refresh();
        control.DetachedFromVisualTree += (_, _) => Restore();
        if (control.IsAttachedToVisualTree()) Refresh();
    }
}
