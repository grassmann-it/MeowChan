using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// Responsive filter bar for Downloads -> Posts (D51, Astra design):
/// flat underlined segment switches on the left, flexible search field in the middle,
/// and frameless ghost actions on the right that collapse to 32x32 icons and wrap search
/// onto a full-width second row before any control clips.
/// </summary>
internal sealed class InspectorPostFilterBar : Panel
{
    private const double ControlHeight = WorkspaceMetrics.InputHeight;
    private const double RowGap = WorkspaceMetrics.Space8;
    private const double ActionIconSize = WorkspaceMetrics.IconNormal;

    private DownloadsPostsLayoutSettings _settings = new();
    private PostsFilterBarLayout _layout = new(false, false, DownloadsPostsLayoutRules.FilterNarrowGroupGap);
    private bool? _appliedActionLabels;
    private bool? _appliedWrapped;

    public InspectorPostFilterBar()
    {
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Local);
    }

    internal DownloadsPostsLayoutSettings Settings
    {
        get => _settings;
        set
        {
            DownloadsPostsLayoutSettings next = value ?? new DownloadsPostsLayoutSettings();
            if (_settings == next) return;
            _settings = next;
            InvalidateMeasure();
        }
    }

    internal bool ActionLabelsVisible => _layout.ShowActionLabels;
    internal bool SearchWrapped => _layout.WrapSearchToSecondRow;
    internal double GroupGap => _layout.GroupGap;

    internal static void ConfigureSegment(ToggleButton segment, string labelText, int count, string accessibleName, bool isChecked)
    {
        segment.IsChecked = isChecked;
        segment.IsTabStop = isChecked;
        AutomationProperties.SetName(segment, accessibleName);

        if (segment.Content is not StackPanel panel || panel.Children.Count != 2
            || panel.Children[0] is not TextBlock label || panel.Children[1] is not TextBlock counter)
        {
            label = new TextBlock { Classes = { "posts-filter-label" } };
            counter = new TextBlock { Classes = { "posts-filter-count", "tnum" } };
            panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = WorkspaceMetrics.Space8,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { label, counter }
            };
            segment.Content = panel;
        }

        string formattedCount = count.ToString("N0", Texts.Culture);
        if (label.Text != labelText) label.Text = labelText;
        if (counter.Text != formattedCount) counter.Text = formattedCount;
    }

    internal static void ConfigureActionButton(Button button, string iconKey, string shortLabel, string fullAccessibleName)
    {
        IconButtons.Record(button, iconKey);
        ToolTip.SetTip(button, fullAccessibleName);
        AutomationProperties.SetName(button, fullAccessibleName);

        if (button.Content is IconLabel existing)
        {
            existing.Text = shortLabel;
            return;
        }

        TextBlock text = new()
        {
            Text = shortLabel,
            TextWrapping = TextWrapping.NoWrap,
            MaxLines = 1,
            TextTrimming = Avalonia.Media.TextTrimming.None
        };
        IconLabel content = new(CommandBindings.NamedIcon(iconKey, ActionIconSize), text)
        {
            FixedSlotWidth = ActionIconSize,
            LabelGap = WorkspaceMetrics.IconTextGap
        };
        button.Content = content;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count < 3) return default;

        Control filters = Children[0];
        Control search = Children[1];
        Control actions = Children[2];

        double width = double.IsFinite(availableSize.Width) ? Math.Max(0, availableSize.Width) : 0;

        filters.Measure(Size.Infinity);
        double filtersWidth = filters.DesiredSize.Width;

        (double actionsWithLabelsWidth, double actionsIconOnlyWidth) = MeasureActionsWidths(actions);

        PostsFilterBarLayout next = width > 0
            ? DownloadsPostsLayoutRules.EvaluateFilterBar(width, filtersWidth, actionsWithLabelsWidth, actionsIconOnlyWidth, _settings)
            : new PostsFilterBarLayout(true, false, DownloadsPostsLayoutRules.FilterWideGroupGap);
        _layout = next;

        ApplyActionPresentation(actions, next.ShowActionLabels);
        ApplyTabOrder(filters, search, actions, next.WrapSearchToSecondRow);

        actions.Measure(Size.Infinity);
        double actionsWidth = actions.DesiredSize.Width;

        if (!next.WrapSearchToSecondRow)
        {
            double searchWidth = width > 0
                ? Math.Max(0, width - filtersWidth - actionsWidth - 2 * next.GroupGap)
                : _settings.FilterSearchMinWidth;
            search.Measure(new Size(searchWidth, ControlHeight));
            double rowHeight = Math.Max(ControlHeight,
                Math.Max(filters.DesiredSize.Height, Math.Max(search.DesiredSize.Height, actions.DesiredSize.Height)));
            double desiredWidth = width > 0 ? width : filtersWidth + search.DesiredSize.Width + actionsWidth + 2 * next.GroupGap;
            return new Size(desiredWidth, rowHeight);
        }

        double row1Width = width > 0 ? Math.Max(0, width - actionsWidth - next.GroupGap) : double.PositiveInfinity;
        filters.Measure(new Size(row1Width, double.PositiveInfinity));
        double row1Height = Math.Max(ControlHeight, Math.Max(filters.DesiredSize.Height, actions.DesiredSize.Height));
        search.Measure(new Size(width > 0 ? width : _settings.FilterSearchMinWidth, ControlHeight));
        double row2Height = Math.Max(ControlHeight, search.DesiredSize.Height);
        return new Size(width > 0 ? width : Math.Max(filtersWidth + actionsWidth + next.GroupGap, search.DesiredSize.Width),
            row1Height + RowGap + row2Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count < 3) return finalSize;

        Control filters = Children[0];
        Control search = Children[1];
        Control actions = Children[2];

        double width = Math.Max(0, finalSize.Width);
        double filtersWidth = Math.Min(width, filters.DesiredSize.Width);
        double actionsWidth = Math.Min(width, actions.DesiredSize.Width);

        if (!_layout.WrapSearchToSecondRow)
        {
            double rowHeight = Math.Max(ControlHeight,
                Math.Max(filters.DesiredSize.Height, Math.Max(search.DesiredSize.Height, actions.DesiredSize.Height)));
            double filtersY = (rowHeight - filters.DesiredSize.Height) / 2;
            double searchY = (rowHeight - search.DesiredSize.Height) / 2;
            double actionsY = (rowHeight - actions.DesiredSize.Height) / 2;

            filters.Arrange(new Rect(0, Math.Max(0, filtersY), filtersWidth, filters.DesiredSize.Height));
            double searchLeft = filtersWidth + _layout.GroupGap;
            double actionsLeft = Math.Max(searchLeft, width - actionsWidth);
            double searchWidth = Math.Max(0, actionsLeft - _layout.GroupGap - searchLeft);
            search.Arrange(new Rect(searchLeft, Math.Max(0, searchY), searchWidth, search.DesiredSize.Height));
            actions.Arrange(new Rect(actionsLeft, Math.Max(0, actionsY), actionsWidth, actions.DesiredSize.Height));
            return finalSize;
        }

        double row1Height = Math.Max(ControlHeight, Math.Max(filters.DesiredSize.Height, actions.DesiredSize.Height));
        double row1FiltersY = (row1Height - filters.DesiredSize.Height) / 2;
        double row1ActionsY = (row1Height - actions.DesiredSize.Height) / 2;
        double maxFiltersWidth = Math.Max(0, width - actionsWidth - _layout.GroupGap);
        filters.Arrange(new Rect(0, Math.Max(0, row1FiltersY), Math.Min(filtersWidth, maxFiltersWidth), filters.DesiredSize.Height));
        actions.Arrange(new Rect(Math.Max(0, width - actionsWidth), Math.Max(0, row1ActionsY), actionsWidth, actions.DesiredSize.Height));

        double row2Top = row1Height + RowGap;
        double row2Height = Math.Max(ControlHeight, search.DesiredSize.Height);
        search.Arrange(new Rect(0, row2Top, width, row2Height));
        return finalSize;
    }

    private static (double WithLabels, double IconOnly) MeasureActionsWidths(Control actions)
    {
        if (actions is not Panel panel)
        {
            actions.Measure(Size.Infinity);
            return (actions.DesiredSize.Width, actions.DesiredSize.Width);
        }

        double spacing = panel is StackPanel stack ? stack.Spacing : WorkspaceMetrics.Space4;
        double withLabels = 0;
        double iconOnly = 0;
        int visibleCount = 0;

        foreach (Control child in panel.Children)
        {
            if (!child.IsVisible) continue;
            if (visibleCount > 0)
            {
                withLabels += spacing;
                iconOnly += spacing;
            }
            visibleCount++;
            if (child is Button { Content: IconLabel label })
            {
                double labeled = Math.Max(ControlHeight, Math.Ceiling(label.WidthForLabel(true)) + 2 * WorkspaceMetrics.Space8);
                withLabels += labeled;
                iconOnly += ControlHeight;
            }
            else
            {
                child.Measure(Size.Infinity);
                withLabels += Math.Max(ControlHeight, child.DesiredSize.Width);
                iconOnly += ControlHeight;
            }
        }

        return (withLabels, iconOnly);
    }

    private void ApplyActionPresentation(Control actions, bool showLabels)
    {
        if (_appliedActionLabels == showLabels) return;
        _appliedActionLabels = showLabels;
        if (actions is not Panel panel) return;

        foreach (Button button in panel.Children.OfType<Button>())
        {
            if (button.Content is IconLabel label)
                label.ShowLabel = showLabels;
            button.Padding = showLabels ? new Thickness(WorkspaceMetrics.Space8, 0) : default;
            button.Width = showLabels ? double.NaN : ControlHeight;
        }
    }

    private void ApplyTabOrder(Control filters, Control search, Control actions, bool wrapped)
    {
        if (_appliedWrapped == wrapped) return;
        _appliedWrapped = wrapped;

        int searchOrder = wrapped ? 2 : 1;
        int actionsOrder = wrapped ? 1 : 2;
        KeyboardNavigation.SetTabIndex(filters, 0);
        KeyboardNavigation.SetTabIndex(search, searchOrder);
        KeyboardNavigation.SetTabIndex(actions, actionsOrder);

        SetDescendantTabIndex(filters, 0);
        SetDescendantTabIndex(actions, actionsOrder);
    }

    private static void SetDescendantTabIndex(Control root, int index)
    {
        if (root is Panel panel)
        {
            foreach (Control child in panel.Children)
                KeyboardNavigation.SetTabIndex(child, index);
        }
    }
}
