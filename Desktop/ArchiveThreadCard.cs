using System;
using Avalonia;
using Avalonia.Controls;

namespace MeowChan.Desktop;

internal sealed class ArchiveThreadCard : Grid
{
    protected override Type StyleKeyOverride => typeof(Grid);

    // Reserve room for the excerpt and tags even before the catalog has supplied them.
    // The text stack stays centered at its natural size inside that footprint.
    protected override Size MeasureOverride(Size availableSize)
    {
        Size measured = base.MeasureOverride(availableSize);
        return new Size(measured.Width, Math.Max(measured.Height, TextHeight(this)));
    }

    internal static double TextHeight(Control control) =>
        LineHeight(control, "Workspace.LineHeight.Body", 18)
        + 4 * (SmallLineHeight(control) + WorkspaceMetrics.Space2);

    internal static double SmallLineHeight(Control control) => LineHeight(control, "Workspace.LineHeight.Small", 16);

    private static double LineHeight(Control control, string key, double fallback) =>
        control.TryFindResource(key, control.ActualThemeVariant, out object? value) && value is double height ? height : fallback;
}
