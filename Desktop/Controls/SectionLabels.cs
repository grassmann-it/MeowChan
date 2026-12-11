using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Ratings;

namespace MeowChan.Desktop.Controls;

internal static class SectionLabels
{
    internal static Control Create(Control anchor, string? selected, Func<bool> current,
        Func<CancellationToken, Task<bool>> verify, Func<string?, Task> write)
    {
        StackPanel row = new() { Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space4 };
        row.Children.Add(new TextBlock
        {
            Text = Texts.T("media.filter.label"), Classes = { "workspace-meta" },
            VerticalAlignment = VerticalAlignment.Center
        });
        bool writing = false;
        foreach (string color in MediaLabelColors.All)
        {
            ToggleButton button = new()
            {
                Classes = { "ghost" }, Width = 24, Height = 24, MinWidth = 0, MinHeight = 0,
                Padding = new Thickness(3),
                Content = new Ellipse { Width = 18, Height = 18, Fill = new SolidColorBrush(MediaLabelText.Of(anchor, color)) },
                IsChecked = color == selected
            };
            string label = CommandCatalog.Label(MediaLabelText.CommandId(color));
            AutomationProperties.SetName(button, label);
            ToolTip.SetTip(button, label);
            button.Click += (_, _) =>
            {
                button.IsChecked = color == selected;
                bool Current() => current() && row.IsAttachedToVisualTree() && row.IsEffectivelyVisible;
                if (writing || !Current()) return;
                OpenActions.Start(async () =>
                {
                    if (writing || !Current()) return;
                    writing = true;
                    try
                    {
                        if (!await verify(CancellationToken.None) || !Current()) return;
                        string? next = color == selected ? null : color;
                        await write(next);
                        if (!Current()) return;
                        selected = next;
                        foreach (var (candidate, swatch) in MediaLabelColors.All.Zip(row.Children.OfType<ToggleButton>()))
                            swatch.IsChecked = candidate == selected;
                    }
                    finally { writing = false; }
                }, "media.section.label");
            };
            row.Children.Add(button);
        }
        return row;
    }
}
