using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace MeowChan.Desktop.Controls;

internal sealed class MediaFactsFlyout : Flyout
{
    internal ScrollViewer Body { get; }

    internal MediaFactsFlyout(string name)
    {
        Placement = PlacementMode.BottomEdgeAlignedRight;
        FlyoutPresenterClasses.Add("workspace-popover");
        Content = Body = new ScrollViewer
        {
            Name = name,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Avalonia.Automation.AutomationProperties.SetAutomationId(Body, name);
    }

    internal void Toggle(ToggleButton anchor, int maximumShare)
    {
        if (IsOpen)
        {
            Hide();
            return;
        }
        if (!anchor.IsEffectivelyVisible || TopLevel.GetTopLevel(anchor) is not { } top)
        {
            anchor.IsChecked = false;
            return;
        }
        Size room = top.ClientSize;
        Body.Width = Math.Clamp(room.Width - 2 * WorkspaceMetrics.Space16, 0, 400);
        Body.MaxHeight = Math.Max(0, room.Height * maximumShare / 100);
        Body.Offset = default;
        OverlayInputPassThroughElement = anchor;
        ShowAt(anchor);
        anchor.IsChecked = IsOpen;
    }
}
