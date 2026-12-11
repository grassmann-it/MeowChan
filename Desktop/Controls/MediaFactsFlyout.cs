using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using MeowChan.Desktop.Controls.Docking;

namespace MeowChan.Desktop.Controls;

internal sealed class MediaFactsFlyout : Flyout
{
    internal ScrollViewer Body { get; }
    private readonly Border _frame;

    internal MediaFactsFlyout(string name)
    {
        FlyoutPresenterClasses.Add("dock-media-flyout");
        Body = new ScrollViewer
        {
            Name = name,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Avalonia.Automation.AutomationProperties.SetAutomationId(Body, name);
        Content = _frame = new Border { Classes = { "dock-media-flyout-frame" }, Child = Body };
    }

    internal void Toggle(ToggleButton anchor, Control region, Control? header, int maximumShare)
    {
        if (IsOpen)
        {
            Hide();
            return;
        }
        if (!anchor.IsEffectivelyVisible
            || !DockFlyoutPlacement.Prepare(this, _frame, anchor, region, header, DockFlyoutPlacement.FactsWidth, maximumShare))
        {
            anchor.IsChecked = false;
            return;
        }
        Body.Offset = default;
        OverlayInputPassThroughElement = anchor;
        ShowAt(anchor);
        anchor.IsChecked = IsOpen;
    }
}
