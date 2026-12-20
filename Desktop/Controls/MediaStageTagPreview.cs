using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace MeowChan.Desktop.Controls;

/// <summary>Wraps whole tag rows, reserving room for the disclosure only when there are hidden tags.</summary>
internal sealed class MediaStageTagPreview : WrapPanel
{
    private readonly Button _more;
    private readonly Func<int> _rows;
    private double _room = double.PositiveInfinity;
    private bool _expanded;

    internal MediaStageTagPreview(IReadOnlyList<string> names, Func<int> rows, Action showAll)
    {
        _rows = rows;
        ItemSpacing = LineSpacing = WorkspaceMetrics.IconTextGap;
        foreach (string name in names)
        {
            Border badge = WorkspaceChips.CreateBadge("MediaSectionTagBadge", name, compact: true);
            ((TextBlock)badge.Child!).TextWrapping = TextWrapping.Wrap;
            Children.Add(badge);
        }
        _more = MediaInfoBar.MoreTagsButton("MediaSectionMoreTags", showAll);
        Children.Add(_more);
    }

    internal void SetRoom(double height)
    {
        if (_room == height) return;
        _room = height;
        InvalidateMeasure();
    }

    internal void ShowAll()
    {
        _expanded = true;
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        int count = Children.Count - 1;
        int visible = 0;
        int rows = _rows();
        double width = availableSize.Width;
        Size unconstrained = new(width, double.PositiveInfinity);
        var lines = new List<(int Row, double Top, double Used, double Height)> { (1, 0, 0, 0) };
        bool Fits(Size size, bool append)
        {
            var (row, top, used, height) = lines[visible];
            if (used > 0 && used + ItemSpacing + size.Width > width)
            {
                row++;
                top += height + LineSpacing;
                used = height = 0;
            }
            if (row > rows || top + size.Height > _room) return false;
            if (append)
                lines.Add((row, top, used + (used > 0 ? ItemSpacing : 0) + size.Width, Math.Max(height, size.Height)));
            return true;
        }

        for (; visible < count; visible++)
        {
            Control badge = Children[visible];
            badge.IsVisible = true;
            if (_expanded) continue;
            badge.Measure(unconstrained);
            if (!Fits(badge.DesiredSize, append: true)) break;
        }

        _more.IsVisible = visible < count;
        if (_more.IsVisible)
        {
            // Giving back one badge can increase the number of digits on the disclosure.
            while (true)
            {
                MediaInfoBar.PresentMoreTags(_more, count - visible);
                _more.Measure(Size.Infinity);
                if (visible == 0 || Fits(_more.DesiredSize, append: false)) break;
                visible--;
            }
        }
        for (int i = visible; i < count; i++) Children[i].IsVisible = false;
        return base.MeasureOverride(availableSize);
    }
}
