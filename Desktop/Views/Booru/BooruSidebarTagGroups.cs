using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;

namespace MeowChan.Desktop.Booru;

internal sealed class BooruSidebarTagGroups : StackPanel
{
    private readonly TagFlow _metadata = new() { Name = "BooruMediaCredits", IsVisible = false };
    private readonly TagFlow _remaining = new() { Name = "BooruMediaRemainingTags", IsVisible = false };
    private Control? _hint;
    private readonly Border _divider = new()
    {
        Height = 1, IsVisible = false,
        [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Line.Subtle")
    };

    internal BooruSidebarTagGroups()
    {
        Name = "BooruMediaTagGroups";
        Spacing = WorkspaceMetrics.Space12;
        Children.AddRange([_metadata, _divider, _remaining]);
    }

    internal int VisibleRows { get => _remaining.LeadingRows; set => _remaining.LeadingRows = value; }

    internal double LeadingHeight => (_metadata.IsVisible ? _metadata.DesiredSize.Height : 0)
        + (_remaining.IsVisible ? _remaining.LeadingHeight : _hint?.DesiredSize.Height ?? 0)
        + (_divider.IsVisible ? _divider.Height + 2 * Spacing
            : _metadata.IsVisible && (_remaining.IsVisible || _hint is not null) ? Spacing : 0);

    internal void AddGroup(bool metadata, Control heading, IReadOnlyList<Control> chips)
    {
        (metadata ? _metadata : _remaining).AddGroup(heading, chips);
        _divider.IsVisible = _metadata.IsVisible && _remaining.IsVisible;
    }

    internal void AddHint(Control hint)
    {
        _hint = hint;
        Children.Add(hint);
    }

    private sealed class TagFlow : Panel
    {
        private readonly HashSet<int> _headings = [];

        internal int LeadingRows { get; set; } = 3;
        internal double LeadingHeight { get; private set; }

        internal void AddGroup(Control heading, IReadOnlyList<Control> chips)
        {
            IsVisible = true;
            _headings.Add(Children.Count);
            Children.Add(heading);
            Children.AddRange(chips);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            foreach (Control child in Children)
                child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            return LayoutRows(availableSize.Width, arrange: false);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            LayoutRows(finalSize.Width, arrange: true);
            return finalSize;
        }

        private Size LayoutRows(double width, bool arrange)
        {
            double left = 0, top = 0, lineHeight = 0, usedWidth = 0;
            int first = 0, row = 0;
            LeadingHeight = 0;
            for (int i = 0; i < Children.Count; i++)
            {
                bool heading = _headings.Contains(i);
                double gap = heading ? WorkspaceMetrics.Space12 : WorkspaceMetrics.IconTextGap;
                Size size = Children[i].DesiredSize;
                double groupStartWidth = size.Width;
                if (heading && i + 1 < Children.Count && !_headings.Contains(i + 1))
                {
                    double pair = size.Width + WorkspaceMetrics.IconTextGap + Children[i + 1].DesiredSize.Width;
                    // If the pair cannot fit on any line, let the chip wrap on its own full line.
                    if (pair <= width) groupStartWidth = pair;
                }
                if (i > first && left + gap + groupStartWidth > width)
                {
                    FinishLine(i);
                    top += lineHeight + WorkspaceMetrics.IconTextGap;
                    first = i;
                    lineHeight = left = 0;
                }
                left += (i == first ? 0 : gap) + size.Width;
                lineHeight = Math.Max(lineHeight, size.Height);
            }
            FinishLine(Children.Count);
            return new Size(usedWidth, top + lineHeight);

            void FinishLine(int end)
            {
                if (++row <= LeadingRows) LeadingHeight = top + lineHeight;
                usedWidth = Math.Max(usedWidth, left);
                if (!arrange) return;
                double x = 0;
                for (int i = first; i < end; i++)
                {
                    if (i > first) x += _headings.Contains(i) ? WorkspaceMetrics.Space12 : WorkspaceMetrics.IconTextGap;
                    Control child = Children[i];
                    Size size = child.DesiredSize;
                    child.Arrange(new Rect(x, top + (lineHeight - size.Height) / 2, size.Width, size.Height));
                    x += size.Width;
                }
            }
        }
    }
}
