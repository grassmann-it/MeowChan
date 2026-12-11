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

    internal static void Clear(RowDefinitions rows, int firstRow)
    {
        while (rows.Count > firstRow + 1) rows.RemoveAt(rows.Count - 1);
        rows[firstRow].MinHeight = 0;
        rows[firstRow].Height = GridLength.Star;
    }
}
