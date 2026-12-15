using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using MeowChan.Desktop.Controls.Docking;

namespace MeowChan.Desktop.Controls;

internal sealed class MediaFactsFlyout : Flyout
{
    internal ScrollViewer Body { get; }
    private readonly Border _frame;
    private readonly TextBlock _summary = new()
    {
        Name = "MediaFactsSize", Classes = { "workspace-meta", "tnum" }, IsVisible = false,
        Margin = new Thickness(WorkspaceMetrics.Space8, WorkspaceMetrics.Space4)
    };

    internal string? Summary
    {
        set
        {
            _summary.Text = value;
            _summary.IsVisible = !string.IsNullOrEmpty(value);
        }
    }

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
        Grid.SetRow(Body, 1);
        Content = _frame = new Border
        {
            Classes = { "dock-media-flyout-frame" },
            Child = new Grid { RowDefinitions = new("Auto,*"), Children = { _summary, Body } }
        };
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
