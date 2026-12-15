using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using LayoutGrid = Avalonia.Controls.Grid;

namespace MeowChan;

public sealed partial class MediaPage
{
    private bool _tagStripShown;
    private double _appliedTagStripHeight;

    private static double TagStripMaximum(double room, double gridMinimum, bool reserveMediaDock)
    {
        if (room <= 0) return Config.MediaTagListHeightMaximum;
        double besideGrid = room - gridMinimum - AdaptiveMediaDockRules.GripHeight;
        if (reserveMediaDock)
        {
            const double preferredMediaHeight = 220;
            double roomForDocks = besideGrid - AdaptiveMediaDockRules.GripHeight;
            if (roomForDocks >= Config.MediaTagListHeightMinimum + AdaptiveMediaDockRules.BottomHeightMinimum)
            {
                // Leave room for the preview inside the media dock while the strip can still show full tag rows.
                return Math.Clamp(roomForDocks - preferredMediaHeight,
                    Config.MediaTagListHeightMinimum, Config.MediaTagListHeightMaximum);
            }
        }

        // On very short windows the media dock can collapse. Keep room for the tag header and rows and the tile grid.
        const double compactHeight = Config.MediaTagListHeightMinimum;
        double maximum = Math.Max(besideGrid, Math.Min(Config.MediaTagListHeightMinimum, room - 96 - AdaptiveMediaDockRules.GripHeight));
        return maximum < compactHeight ? 0 : Math.Min(maximum, Config.MediaTagListHeightMaximum);
    }

    internal static double TagStripHeight(double width, int entries, double header, int autoLimit, int? fixedHeight, double room, double inset)
    {
        int columns = MediaTagColumnsPanel.ColumnCount(width);
        int rows = Math.Max(1, (int)Math.Ceiling((double)entries / columns));
        double automatic = Math.Clamp(inset + Math.Max(header, rows * MediaTagColumnsPanel.MinimumRowHeight), Config.MediaTagListHeightMinimum, autoLimit);
        return Math.Min(fixedHeight ?? automatic, room);
    }

    private double MeasureTagStripHeight(MediaPageLayoutPlan plan, double width, double maximum)
    {
        if (!plan.TagList || !_layout.TagListAtHorizontalEdge || maximum <= 0) return 0;
        var (header, contentWidth, inset) = _tagSidebar.HorizontalExtent(width - 2 * SidebarMargin);
        return TagStripHeight(contentWidth, _tagSidebar.Items.Count, header, _layout.TagListHeight,
            _layout.TagListFixedHeight, maximum, inset);
    }

    private void ApplyTagStrip(LayoutGrid body, LayoutGrid content, double height, double maximum)
    {
        bool shown = height > 0;
        bool atTop = _layout.TagListSide == MediaTagListSide.Top;
        RowDefinitions rows = body.RowDefinitions;
        if (shown)
        {
            HorizontalDockRows tracks = HorizontalDockRows.Apply(rows, 0, atTop, height, 0);
            rows[tracks.Content].MaxHeight = double.PositiveInfinity;
            rows[tracks.Dock].MinHeight = Math.Min(Config.MediaTagListHeightMinimum, height);
            rows[tracks.Dock].MaxHeight = maximum;
            LayoutGrid.SetRow(content, tracks.Content);
            LayoutGrid.SetRow(_tagSidebar, tracks.Dock);
            LayoutGrid.SetRow(_tagHandle, tracks.Grip);
            LayoutGrid.SetRowSpan(_tagSidebar, 1);
            LayoutGrid.SetRowSpan(_tagHandle, 1);
            LayoutGrid.SetColumn(_tagSidebar, 0);
            LayoutGrid.SetColumn(_tagHandle, 0);
        }
        else if (_tagStripShown)
        {
            HorizontalDockRows.Restore(rows, 0);
            rows[0].MaxHeight = double.PositiveInfinity;
            LayoutGrid.SetRow(content, 0);
            LayoutGrid.SetRow(_tagSidebar, 0);
            LayoutGrid.SetRow(_tagHandle, 0);
        }

        if (_tagStripShown != shown)
        {
            _tagStripShown = shown;
            _tagHandle.Orientation = shown ? Orientation.Horizontal : Orientation.Vertical;
            LocalizeTagListHandle();
        }
        _tagSidebar.SetHorizontal(shown);
        _appliedTagStripHeight = height;
        KeyboardNavigation.SetTabIndex(_tagSidebar, shown ? atTop ? -20 : 20 : 0);
        KeyboardNavigation.SetTabIndex(_tagHandle, shown ? atTop ? -19 : 19 : 0);
    }

    private void LocalizeTagListHandle()
    {
        string resize = Texts.T(_tagStripShown ? "media.layout.tagList.resizeHeight" : "media.layout.resize");
        AutomationProperties.SetName(_tagHandle, resize);
        ToolTip.SetTip(_tagHandle, resize);
    }
}
