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
    private readonly Border _matchScopeSlot = new() { Margin = new Thickness(2 * ToolbarGap, 0, 0, 0), IsVisible = false };
    private MatchContextLine _statusContext = null!, _selectionContext = null!;

    private void PlaceMatchScope()
    {
        MatchContextLine destination = _selectionShown ? _selectionContext : _statusContext;
        if (ReferenceEquals(_matchScopeSlot.Parent, destination)) return;
        if (_matchScopeSlot.Parent is Panel current) current.Children.Remove(_matchScopeSlot);
        destination.Children.Add(_matchScopeSlot);
    }

    private void UpdateMatchContext(string? caption, string? reserve)
    {
        if (_stampScope.Text == caption && _stampScope.ReserveText == reserve) return;
        _stampScope.Text = caption;
        _stampScope.ReserveText = reserve;
        ToolTip.SetTip(_stampScope, caption);
        (_matchScopeSlot.Parent as Panel)?.InvalidateMeasure();
    }

    // Measure the status or actions at their full available width. The trailing count only uses the space they leave.
    private sealed class MatchContextLine : Panel
    {
        private readonly Control _leading;
        private readonly Func<bool>? _allowsScope;

        internal MatchContextLine(Control leading, Func<bool>? allowsScope = null)
        {
            _leading = leading;
            _allowsScope = allowsScope;
            Children.Add(leading);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            _leading.Measure(availableSize);
            Size occupied = _leading.DesiredSize;
            if (Children.Count == 1) return occupied;

            var slot = (Border)Children[1];
            var caption = (TextBlock)slot.Child!;
            if (string.IsNullOrEmpty(caption.Text) || _allowsScope?.Invoke() == false)
            {
                slot.IsVisible = false;
                return occupied;
            }

            // The caption remains measurable inside its collapsed slot, including on resize or language change.
            caption.Measure(Size.Infinity);
            double width = Math.Ceiling(caption.DesiredSize.Width) + slot.Margin.Left;
            slot.IsVisible = occupied.Width + width <= availableSize.Width;
            if (!slot.IsVisible) return occupied;
            slot.Measure(new Size(width, availableSize.Height));
            return new Size(occupied.Width + slot.DesiredSize.Width, Math.Max(occupied.Height, slot.DesiredSize.Height));
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            _leading.Arrange(new Rect(finalSize));
            if (Children.Count > 1 && Children[1] is { IsVisible: true } slot)
            {
                double width = slot.DesiredSize.Width;
                slot.Arrange(new Rect(finalSize.Width - width, 0, width, finalSize.Height));
            }
            return finalSize;
        }
    }
}
