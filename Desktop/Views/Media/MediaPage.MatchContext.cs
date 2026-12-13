using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Desktop.Controls;

namespace MeowChan;

public sealed partial class MediaPage
{
    private readonly ReservedTextBlock _stampScope = new()
    {
        Name = "MediaMatchesScope", Classes = { "muted", "tnum" },
        TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.None, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly TextBlock _indexProgress = new()
    {
        Name = "MediaIndexProgress", Classes = { "muted", "tnum" },
        TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.None, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Border _matchScopeSlot = new() { Margin = new Thickness(2 * ToolbarGap, 0, 0, 0), IsVisible = false };
    private readonly Border _indexProgressSlot = new() { Margin = new Thickness(2 * ToolbarGap, 0, 0, 0), IsVisible = false };
    private MatchContextLine _statusContext = null!;

    private void UpdateMatchContext(string? caption, string? reserve)
    {
        if (_stampScope.Text == caption && _stampScope.ReserveText == reserve) return;
        _stampScope.Text = caption;
        _stampScope.ReserveText = reserve;
        ToolTip.SetTip(_stampScope, caption);
        _statusContext?.InvalidateMeasure();
    }

    private void UpdateIndexProgressContext(string? caption)
    {
        if (_indexProgress.Text == caption) return;
        _indexProgress.Text = caption;
        ToolTip.SetTip(_indexProgress, caption);
        _statusContext?.InvalidateMeasure();
    }

    // Trailing captions (match count, subtle index progress) only use the single-line space left by the status.
    private sealed class MatchContextLine : Panel
    {
        private readonly Control _leading;

        internal MatchContextLine(Control leading)
        {
            _leading = leading;
            Children.Add(leading);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            _leading.Measure(availableSize);
            Size occupied = _leading.DesiredSize;
            if (Children.Count == 1) return occupied;

            double usedWidth = occupied.Width;
            double maxHeight = occupied.Height;
            for (int i = 1; i < Children.Count; i++)
            {
                var slot = (Border)Children[i];
                var caption = (TextBlock)slot.Child!;
                if (string.IsNullOrEmpty(caption.Text))
                {
                    slot.IsVisible = false;
                    continue;
                }

                // The caption remains measurable inside its collapsed slot, including on resize or language change.
                caption.Measure(Size.Infinity);
                double width = Math.Ceiling(caption.DesiredSize.Width) + slot.Margin.Left;
                slot.IsVisible = usedWidth + width <= availableSize.Width;
                if (!slot.IsVisible) continue;
                slot.Measure(new Size(width, availableSize.Height));
                usedWidth += slot.DesiredSize.Width;
                maxHeight = Math.Max(maxHeight, slot.DesiredSize.Height);
            }
            return new Size(usedWidth, maxHeight);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            _leading.Arrange(new Rect(finalSize));
            double right = finalSize.Width;
            for (int i = Children.Count - 1; i >= 1; i--)
            {
                if (Children[i] is not { IsVisible: true } slot) continue;
                double width = slot.DesiredSize.Width;
                right -= width;
                slot.Arrange(new Rect(right, 0, width, finalSize.Height));
            }
            return finalSize;
        }
    }
}
