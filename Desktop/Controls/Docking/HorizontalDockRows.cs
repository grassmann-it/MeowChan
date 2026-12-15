using Avalonia;
using Avalonia.Controls;

namespace MeowChan.Desktop.Controls.Docking;

/// <summary>Three tracks for the dock, splitter and content below any reserved header rows.</summary>
internal readonly record struct HorizontalDockRows(int Content, int Grip, int Dock)
{
    internal static HorizontalDockRows Apply(RowDefinitions rows, int firstRow, bool atTop,
        double dockHeight, double contentMinimum)
    {
        while (rows.Count < firstRow + 3) rows.Add(new RowDefinition(new GridLength(0)));
        var tracks = new HorizontalDockRows(atTop ? firstRow + 2 : firstRow, firstRow + 1, atTop ? firstRow : firstRow + 2);
        rows[tracks.Dock].MinHeight = 0;
        rows[tracks.Dock].Height = new GridLength(dockHeight);
        rows[tracks.Grip].Height = new GridLength(AdaptiveMediaDockRules.GripHeight);
        rows[tracks.Content].MinHeight = contentMinimum;
        rows[tracks.Content].Height = GridLength.Star;
        return tracks;
    }

    /// <summary>
    /// A dock at the very top of a page: dock, splitter, the page's own header rows (auto height) and the content.
    /// The header rows keep their order, so every tool row of the page stays below the dock.
    /// </summary>
    internal static HorizontalDockRows ApplyAbove(RowDefinitions rows, int headerRows, double dockHeight, double contentMinimum)
    {
        int count = headerRows + 3;
        while (rows.Count < count) rows.Add(new RowDefinition(new GridLength(0)));
        while (rows.Count > count) rows.RemoveAt(rows.Count - 1);
        rows[0].MinHeight = 0;
        rows[0].Height = new GridLength(dockHeight);
        rows[1].MinHeight = 0;
        rows[1].Height = new GridLength(AdaptiveMediaDockRules.GripHeight);
        for (int i = 0; i < headerRows; i++)
        {
            rows[2 + i].MinHeight = 0;
            rows[2 + i].Height = GridLength.Auto;
        }
        rows[count - 1].MinHeight = contentMinimum;
        rows[count - 1].Height = GridLength.Star;
        return new HorizontalDockRows(count - 1, 1, 0);
    }

    /// <summary>The first header row while the dock sits above the page (see <see cref="ApplyAbove"/>).</summary>
    internal const int FirstHeaderRowBelowDock = 2;

    /// <summary>Restores the page's own rows after <see cref="ApplyAbove"/>: auto header rows and one content row.</summary>
    internal static void Restore(RowDefinitions rows, int headerRows)
    {
        while (rows.Count > headerRows + 1) rows.RemoveAt(rows.Count - 1);
        while (rows.Count < headerRows + 1) rows.Add(new RowDefinition());
        for (int i = 0; i < headerRows; i++)
        {
            rows[i].MinHeight = 0;
            rows[i].Height = GridLength.Auto;
        }
        rows[headerRows].MinHeight = 0;
        rows[headerRows].Height = GridLength.Star;
    }

    internal static void Clear(RowDefinitions rows, int firstRow)
    {
        while (rows.Count > firstRow + 1) rows.RemoveAt(rows.Count - 1);
        rows[firstRow].MinHeight = 0;
        rows[firstRow].Height = GridLength.Star;
    }
}
