using System;
using Avalonia;
using Avalonia.Controls;

namespace MeowChan;

/// <summary>Refresh and Folder return to the header whenever their localized buttons fit.</summary>
internal sealed class PluginHeaderActions : WrapPanel
{
    protected override Type StyleKeyOverride => typeof(WrapPanel);

    internal Action<bool>? ApplyFit { get; set; }
    /// <summary>True when More already carries entries that are not about the overflow (for example the Barebones filter).</summary>
    internal Func<bool>? MoreAlwaysNeeded { get; set; }
    private double _fullWidth;
    private bool _unconstrained;

    protected override Size MeasureOverride(Size availableSize)
    {
        // Measure the buttons inside their slots: a hidden slot must not keep its action in More on grow.
        double width = 0;
        int count = 0;
        foreach (Control child in Children)
        {
            // More is reserved only after the full row fails, unless it is already needed for non-overflow entries.
            if (ReferenceEquals(child, Children[^1]) && MoreAlwaysNeeded?.Invoke() != true) continue;
            Control button = child is Border { Child: Button action } ? action : child;
            if (!button.IsVisible) continue;
            button.Measure(Size.Infinity);
            width += button.DesiredSize.Width;
            count++;
        }
        _fullWidth = width + Math.Max(0, count - 1) * ItemSpacing;
        // PageHeader probes the natural width first. Do not change the popup for that probe.
        _unconstrained = double.IsPositiveInfinity(availableSize.Width);
        if (!_unconstrained) ApplyFit?.Invoke(_fullWidth > availableSize.Width);
        Size measured = base.MeasureOverride(availableSize);
        return _unconstrained ? new Size(Math.Max(_fullWidth, measured.Width), measured.Height) : measured;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_unconstrained) ApplyFit?.Invoke(_fullWidth > finalSize.Width);
        return base.ArrangeOverride(finalSize);
    }
}
