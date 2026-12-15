using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;

namespace MeowChan.Desktop.Controls;

/// <summary>The segment rules every segmented control shares: one tab stop on the selected segment and the Group role.</summary>
internal static class SegmentOperation
{
    /// <summary>Gives the group its accessible role (the selected segment is the one tab stop, the arrows move between segments).</summary>
    internal static void Describe(Control group) =>
        AutomationProperties.SetControlTypeOverride(group, AutomationControlType.Group);

    /// <summary>Checks the selected segment and leaves only it in the tab order.</summary>
    internal static void ApplySelection(System.Collections.Generic.IReadOnlyList<ToggleButton> buttons, int selected)
    {
        for (int i = 0; i < buttons.Count; i++)
        {
            buttons[i].IsChecked = i == selected;
            KeyboardNavigation.SetIsTabStop(buttons[i], i == selected);
        }
    }
}

/// <summary>A joined group with one selected segment, one tab stop and directional keyboard navigation.</summary>
internal abstract class WorkspaceSegments : Grid
{
    private readonly ToggleButton[] _buttons;
    private int _selected;

    protected WorkspaceSegments(int count, bool equalWidth = false)
    {
        SegmentOperation.Describe(this);
        _buttons = new ToggleButton[count];
        for (int index = 0; index < count; index++)
        {
            ToggleButton button = new() { Classes = { "segment" }, HorizontalAlignment = HorizontalAlignment.Stretch };
            if (index == 0) button.Classes.Add("segment-first");
            if (index == count - 1) button.Classes.Add("segment-last");
            _buttons[index] = button;
            ColumnDefinitions.Add(new ColumnDefinition(equalWidth ? GridLength.Star : GridLength.Auto));
            SetColumn(button, index);
            Children.Add(button);

            int target = index;
            button.AttachedToVisualTree += (_, _) => ShowIcon(button);
            button.Click += (_, _) => Select(target);
        }

        AddHandler(KeyDownEvent, OnSegmentKeyDown);
        Select(0);
    }

    internal event EventHandler? SelectionChanged;
    internal int SelectedIndex { get => _selected; set => Select(value); }
    internal ToggleButton First => _buttons[0];
    internal ToggleButton Second => _buttons[1];

    protected ToggleButton SegmentAt(int index) => _buttons[index];

    internal double SegmentOverlap => UseLayoutRounding
        ? LayoutHelper.RoundLayoutValue(First.BorderThickness.Right, LayoutHelper.GetLayoutScale(this))
        : First.BorderThickness.Right;

    protected override Size MeasureOverride(Size availableSize)
    {
        // Measure and arrange with the same rounded overlap at every seam.
        Thickness join = new(-SegmentOverlap, 0, 0, 0);
        for (int index = 1; index < _buttons.Length; index++) _buttons[index].Margin = join;
        return base.MeasureOverride(availableSize);
    }

    internal void SetIconItem(int index, string icon, string text, string? hint) =>
        Describe(_buttons[index], text, hint, icon);

    protected static void Describe(ToggleButton button, string text, string? hint, string? icon = null)
    {
        button.Tag = icon;
        button.Content = icon == null ? text : null;
        if (icon != null && button.IsAttachedToVisualTree()) ShowIcon(button);
        DescribeAccessibility(button, text, hint);
    }

    protected static void DescribeAccessibility(ToggleButton button, string text, string? hint)
    {
        AutomationProperties.SetName(button, text);
        ToolTip.SetTip(button, hint);
        AutomationProperties.SetHelpText(button, hint ?? string.Empty);
    }

    protected static void ShowIcon(ToggleButton button)
    {
        if (button.Tag is not string icon) return;
        if (button.Content is StackPanel { Children: [ContentControl slot, _] })
            slot.Content ??= CommandBindings.NamedIcon(icon);
        else if (button.Content is not Control) button.Content = CommandBindings.NamedIcon(icon);
    }

    private void Select(int index)
    {
        index = Math.Clamp(index, 0, _buttons.Length - 1);
        bool changed = index != _selected;
        _selected = index;
        SegmentOperation.ApplySelection(_buttons, index);
        if (changed) SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnSegmentKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right)) return;
        int direction = e.Key == Key.Left ? -1 : 1;
        for (int next = _selected + direction; next >= 0 && next < _buttons.Length; next += direction)
        {
            if (!_buttons[next].IsEffectivelyEnabled) continue;
            Select(next);
            _buttons[next].Focus(NavigationMethod.Directional);
            break;
        }
        e.Handled = true;
    }
}
