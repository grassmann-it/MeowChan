using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using MeowChan.Desktop;
using MeowChan.Desktop.WorkViews;

namespace MeowChan;

public sealed partial class MediaPage
{
    private readonly TextBlock _selectionLabelMeasure = new();
    private List<Control> _selectionOverflow = new();
    private Control? _selectionOverflowFocus;

    internal IReadOnlyList<Control> SelectionActionsMovedByWidth => _selectionOverflow;

    private static void SetSelectionAvailability(Button button, bool available)
    {
        WorkViewElement.SetStateVisible(button, available);
        WorkViewElement.SetGated(button, true);
    }

    private void FitSelectionLine()
    {
        if (!_workViewRegistered || _lifetime.IsCancellationRequested) return;
        var actions = _selectionActions.Children.OfType<Button>().Where(button => button != _selMore).ToArray();
        var direct = actions.Where(button => _selectionRow.IsVisible && WorkViewElement.GetStateVisible(button)
            && WorkViewPolicy.Resolve(WorkViewElement.GetId(button)!, _workView) != Presence.Hidden).ToList();
        List<Control> overflow = new();
        if (_selectionRow.Bounds.Width > 0 && TopLevel.GetTopLevel(_selectionRow) != null && direct.Count > 0)
        {
            _selectionText.Measure(Size.Infinity);
            double trailing = _selectionText.DesiredSize.Width + _selectionEnd.ColumnDefinitions[1].Width.Value + SelectionActionWidth(_selClear);
            double available = _selectionRow.Bounds.Width - trailing - 2 * _selectionRow.ColumnSpacing;
            Dictionary<Button, double> widths = direct.ToDictionary(button => button, SelectionActionWidth);
            double total = widths.Values.Sum();
            if (total + (direct.Count - 1) * ToolbarGap > available)
            {
                // Keep the work view's primary actions longest, then use the selection bar's action order within each tier.
                Button[] demotionOrder = [_selCopyTable, _selContactSheet, _selExport, _selAddToAlbum, _selStamp, _selCompare, _selGallery, _selTag, _selQueue];
                foreach (Button button in demotionOrder.Where(widths.ContainsKey)
                             .OrderBy(button => WorkViewGate.Visible(button, _workView))
                             .ThenBy(button => WorkViewPolicy.Resolve(WorkViewElement.GetId(button)!, _workView) == Presence.Required))
                {
                    overflow.Add(button);
                    direct.Remove(button);
                    total -= widths[button];
                    if (total + direct.Count * ToolbarGap + WorkspaceMetrics.InputHeight <= available) break;
                }
            }
        }

        Control? previousFocus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        bool menuChanged = !_selectionOverflow.SequenceEqual(overflow) && _selMore.Flyout?.IsOpen == true;
        Control? openedAction = menuChanged && previousFocus is MenuItem item
            ? _selectionOverflow.FirstOrDefault(button => WorkViewElement.GetId(button) == item.Tag as string || button.Name == item.Name)
            : null;
        Control? returnAction = openedAction ?? (_selMore.IsKeyboardFocusWithin ? _selectionOverflowFocus : null);
        if (menuChanged) _selMore.Flyout?.Hide();
        _selectionOverflow = overflow;
        foreach (Button button in actions) button.IsVisible = direct.Contains(button);
        UpdateMore(_selMore, overflow);
        if (!_selectionRow.IsEffectivelyVisible) return;

        if (returnAction != null && !overflow.Contains(returnAction))
        {
            _selectionOverflowFocus = null;
            if (returnAction.IsEffectivelyVisible && returnAction.Focus(NavigationMethod.Tab)) return;
        }

        bool lostInlineFocus = previousFocus != null && _selectionActions.Children.Contains(previousFocus) && !previousFocus.IsEffectivelyVisible;
        if (openedAction == null && !lostInlineFocus) return;
        if (_selMore.IsEffectivelyVisible && (_selMore.IsFocused || _selMore.Focus(NavigationMethod.Tab)))
        {
            Control? displaced = openedAction ?? previousFocus;
            _selectionOverflowFocus = displaced != null && overflow.Contains(displaced) ? displaced : null;
            return;
        }
        if (!_selClear.Focus(NavigationMethod.Tab)) FocusGrid();
    }

    private double SelectionActionWidth(Button button)
    {
        _selectionLabelMeasure.Text = button.Content as string;
        _selectionLabelMeasure.FontFamily = button.FontFamily;
        _selectionLabelMeasure.FontSize = button.FontSize;
        _selectionLabelMeasure.FontWeight = button.FontWeight;
        _selectionLabelMeasure.FontStyle = button.FontStyle;
        _selectionLabelMeasure.FontStretch = button.FontStretch;
        _selectionLabelMeasure.Measure(Size.Infinity);
        // The selection actions use CommandBindings.EnsureIconBeforeText: a 16 DIP icon and a 4 DIP gap.
        double width = _selectionLabelMeasure.DesiredSize.Width + 20
            + button.Padding.Left + button.Padding.Right + button.BorderThickness.Left + button.BorderThickness.Right;
        if (button.IsVisible && button.IsMeasureValid) width = Math.Max(width, button.DesiredSize.Width);
        return Math.Ceiling(Math.Max(width, button.MinWidth));
    }
}
