using System;
using Avalonia;
using Avalonia.Controls;
using MeowChan.Desktop.Controls;

namespace MeowChan;

/// <summary>Keeps Add and the page menu together when the title has to stack above them.</summary>
internal sealed class PluginHeaderActions : WrapPanel, IPageHeaderOverflowActions
{
    protected override Type StyleKeyOverride => typeof(WrapPanel);

    double IPageHeaderOverflowActions.MeasureMinimumInlineWidth()
    {
        double width = 0;
        int count = 0;
        foreach (Control child in Children)
        {
            if (!child.IsVisible) continue;
            child.Measure(Size.Infinity);
            width += child.DesiredSize.Width;
            count++;
        }
        return width + Math.Max(0, count - 1) * ItemSpacing;
    }
}
