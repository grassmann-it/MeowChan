using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace MeowChan.Desktop.Booru;

internal sealed class BooruSidebarTagGroups : Panel
{
    private const double GroupSpacing = WorkspaceMetrics.Space8;
    private const double ColumnSpacing = WorkspaceMetrics.Space16;
    private const double HorizontalDockLeftShare = 0.4;
    private Control? _general;
    private int _minimumWidth;
    private bool _horizontalDock;
    private bool _twoColumns;

    internal BooruSidebarTagGroups()
    {
        Name = "BooruMediaTagGroups";
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Local);
    }

    internal void AddGroup(Control group, bool general = false)
    {
        // Keep the same controls when the sidebar is resized so a focused chip keeps focus.
        KeyboardNavigation.SetTabNavigation(group, KeyboardNavigationMode.Local);
        group.TabIndex = Children.Count;
        Children.Add(group);
        if (general) _general = group;
    }

    internal void Configure(int minimumWidth, bool horizontalDock)
    {
        if (_minimumWidth == minimumWidth && _horizontalDock == horizontalDock) return;
        _minimumWidth = minimumWidth;
        _horizontalDock = horizontalDock;
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _twoColumns = _general != null && Children.Count > 1 && double.IsFinite(availableSize.Width)
            && availableSize.Width >= _minimumWidth;
        if (_general != null)
            _general.TabIndex = _twoColumns ? Children.Count : Children.IndexOf(_general);

        double leftWidth = LeftColumnWidth(availableSize.Width);
        double rightWidth = availableSize.Width - leftWidth - ColumnSpacing;
        double leftHeight = 0, rightHeight = 0, width = 0;
        foreach (Control child in Children)
        {
            bool right = IsRightColumn(child);
            child.Measure(new Size(right ? rightWidth : leftWidth, availableSize.Height));
            if (right) rightHeight = child.DesiredSize.Height;
            else leftHeight = NextTop(leftHeight) + child.DesiredSize.Height;
            width = Math.Max(width, child.DesiredSize.Width);
        }
        return new Size(_twoColumns ? availableSize.Width : width, Math.Max(leftHeight, rightHeight));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double leftWidth = LeftColumnWidth(finalSize.Width);
        double rightStart = leftWidth + ColumnSpacing;
        double leftHeight = 0;
        foreach (Control child in Children)
        {
            double height = child.DesiredSize.Height;
            if (IsRightColumn(child))
                child.Arrange(new Rect(rightStart, 0, finalSize.Width - rightStart, height));
            else
            {
                double top = NextTop(leftHeight);
                child.Arrange(new Rect(0, top, leftWidth, height));
                leftHeight = top + height;
            }
        }
        return finalSize;
    }

    private bool IsRightColumn(Control group) => _twoColumns && group == _general;
    private double LeftColumnWidth(double width) => _twoColumns
        ? (width - ColumnSpacing) * (_horizontalDock ? HorizontalDockLeftShare : 0.5)
        : width;
    private static double NextTop(double height) => height == 0 ? 0 : height + GroupSpacing;
}
