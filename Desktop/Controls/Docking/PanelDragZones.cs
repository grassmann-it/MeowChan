using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls.Docking;

internal enum PanelDragEdge { Left, Right, Bottom }

/// <summary>Drop targets drawn over the media grid without taking part in its sizing or pointer routing.</summary>
internal sealed class PanelDragZones : Panel
{
    private static readonly PanelDragEdge[] Edges = Enum.GetValues<PanelDragEdge>();

    internal PanelDragZones(bool includeLeft, string namePrefix)
    {
        Name = namePrefix + "Zones";
        IsVisible = false;
        IsHitTestVisible = false;
        ZIndex = 3;
        foreach (PanelDragEdge edge in Edges)
        {
            Children.Add(new Border
            {
                Name = namePrefix + edge,
                IsVisible = includeLeft || edge != PanelDragEdge.Left,
                Classes = { "panel-drag-zone" },
                Child = new TextBlock
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    FontWeight = FontWeight.SemiBold
                }
            });
        }
    }

    internal static Rect ZoneBounds(Size area, PanelDragEdge edge)
    {
        if (area.Width <= 0 || area.Height <= 0
            || !double.IsFinite(area.Width) || !double.IsFinite(area.Height)) return default;

        if (edge == PanelDragEdge.Bottom)
        {
            double bottomWidth = Math.Min(420, area.Width * .6);
            double bottomHeight = Math.Min(112, area.Height * .2);
            return new Rect((area.Width - bottomWidth) / 2, area.Height * .96 - bottomHeight, bottomWidth, bottomHeight);
        }

        double width = Math.Min(200, area.Width * .29);
        double height = Math.Min(220, area.Height * .55);
        double inset = Math.Min(14, area.Width * .035);
        double x = edge == PanelDragEdge.Left ? inset : area.Width - inset - width;
        return new Rect(x, area.Height * .45 - height / 2, width, height);
    }

    internal static PanelDragEdge? HitTest(Size area, Point point, bool sideFits, bool bottomFits, bool includeLeft = true)
    {
        foreach (PanelDragEdge edge in Edges)
        {
            if (edge == PanelDragEdge.Left && !includeLeft || !(edge == PanelDragEdge.Bottom ? bottomFits : sideFits)) continue;
            Rect bounds = ZoneBounds(area, edge);
            if (bounds.Width > 0 && bounds.Height > 0 && bounds.Contains(point)) return edge;
        }
        return null;
    }

    internal Control Zone(PanelDragEdge edge) => Children[(int)edge];

    internal void Show(bool sideFits, bool bottomFits, bool shortLabels)
    {
        SetZone(PanelDragEdge.Left, "media.layout.panelSide.left", sideFits);
        SetZone(PanelDragEdge.Right, shortLabels ? "detail.previewPlacementRight" : "media.layout.panelSide.right", sideFits);
        SetZone(PanelDragEdge.Bottom, shortLabels ? "detail.previewPlacementBottom" : "media.layout.panelPlacement.bottom", bottomFits);
        IsVisible = true;
    }

    private void SetZone(PanelDragEdge edge, string labelKey, bool enabled)
    {
        Border target = (Border)Zone(edge);
        target.IsEnabled = enabled;
        ((TextBlock)target.Child!).Text = Texts.T(labelKey);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (PanelDragEdge edge in Edges) Zone(edge).Measure(ZoneBounds(availableSize, edge).Size);
        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (PanelDragEdge edge in Edges) Zone(edge).Arrange(ZoneBounds(finalSize, edge));
        return finalSize;
    }
}
