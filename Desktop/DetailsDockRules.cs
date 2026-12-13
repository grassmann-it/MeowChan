using System;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls.Docking;

namespace MeowChan;

internal enum DetailsDockDensity { Line, Medium, Full }

internal readonly record struct DetailsDockFit(double Height, DetailsDockSize Effective, bool ListHidden);

internal static class DetailsDockRules
{
    internal const double Grip = PanelResizeGrip.DockGap, Head = 48, Tabs = 32, Chrome = Grip + Head + Tabs;
    internal const double BarHeight = Grip + Head, CompactHeight = 160;
    internal const double Magnet = 12, KeyStep = WorkspaceMetrics.Space8, StageGap = 48, SingleLineHeadWidth = 640;
    internal const double SplitMinimumContentHeight = 160, InfoColumnsWidth = 720;
    /// <summary>Table rows that stay visible below a dock at the top of the page.</summary>
    internal const int TopListRows = 3;

    internal static double ListMinimum(double listHeader, double tableHeader, double rowHeight, int rows) =>
        listHeader + tableHeader + rowHeight * rows;

    internal static DetailsDockFit Fit(DetailsDockSize wish, double customHeight, bool fullHeight, double available, double listMinimum)
    {
        if (fullHeight) return new(available, wish, true);
        double maximum = available - listMinimum;
        if (wish == DetailsDockSize.Bar || maximum < CompactHeight)
            return new(Math.Min(BarHeight, available), DetailsDockSize.Bar, false);

        double height = wish switch
        {
            DetailsDockSize.Compact => CompactHeight,
            DetailsDockSize.Large => maximum,
            DetailsDockSize.Custom => customHeight,
            _ => Math.Floor(available / 2)
        };
        return new(Math.Clamp(height, CompactHeight, maximum), wish, false);
    }

    internal static (DetailsDockSize Size, double Height) Snap(double rawHeight, double available, double listMinimum, bool magnet)
    {
        double largest = available - listMinimum;
        if (largest < CompactHeight || rawHeight < (BarHeight + CompactHeight) / 2)
            return (DetailsDockSize.Bar, BarHeight);
        if (rawHeight <= CompactHeight) return (DetailsDockSize.Compact, CompactHeight);
        if (rawHeight >= largest) return (DetailsDockSize.Large, largest);
        if (magnet)
        {
            double half = Fit(DetailsDockSize.Half, 0, false, available, listMinimum).Height;
            double distance = Math.Abs(rawHeight - half);
            if (distance <= Magnet && distance <= rawHeight - CompactHeight && distance <= largest - rawHeight)
                return (DetailsDockSize.Half, half);
            if (rawHeight - CompactHeight <= Magnet) return (DetailsDockSize.Compact, CompactHeight);
            if (largest - rawHeight <= Magnet) return (DetailsDockSize.Large, largest);
        }
        return (DetailsDockSize.Custom, rawHeight);
    }

    internal static DetailsDockSize Next(DetailsDockSize current, double available, double listMinimum)
    {
        double largest = available - listMinimum;
        double half = Fit(DetailsDockSize.Half, 0, false, available, listMinimum).Height;
        bool distinctHalf = half - CompactHeight >= StageGap && largest - half >= StageGap;
        return current switch
        {
            DetailsDockSize.Compact => distinctHalf ? DetailsDockSize.Half
                : largest - CompactHeight >= StageGap ? DetailsDockSize.Large : DetailsDockSize.Compact,
            DetailsDockSize.Half => largest - half >= StageGap ? DetailsDockSize.Large : DetailsDockSize.Compact,
            DetailsDockSize.Large => DetailsDockSize.Compact,
            _ => DetailsDockSize.Half
        };
    }

    internal static DetailsDockSize Step(DetailsDockSize current, bool larger, double available, double listMinimum, out bool fullHeight)
    {
        fullHeight = larger && (current == DetailsDockSize.Large || available < listMinimum + CompactHeight);
        if (fullHeight) return current;
        return (current, larger) switch
        {
            (DetailsDockSize.Bar, true) or (DetailsDockSize.Half, false) => DetailsDockSize.Compact,
            (DetailsDockSize.Compact, true) or (DetailsDockSize.Large, false) => DetailsDockSize.Half,
            (DetailsDockSize.Half, true) or (DetailsDockSize.Custom, true) => DetailsDockSize.Large,
            (DetailsDockSize.Custom, false) => DetailsDockSize.Compact,
            _ => DetailsDockSize.Bar
        };
    }

    internal static DetailsDockDensity Density(double contentHeight) =>
        contentHeight < 120 ? DetailsDockDensity.Line : contentHeight < 220 ? DetailsDockDensity.Medium : DetailsDockDensity.Full;
}
