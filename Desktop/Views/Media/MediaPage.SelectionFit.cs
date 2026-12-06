using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.WorkViews;

namespace MeowChan;

public sealed partial class MediaPage
{
    private static readonly StyledProperty<bool> ShowSelectionActionLabelsProperty =
        AvaloniaProperty.Register<MediaPage, bool>("ShowSelectionActionLabels", defaultValue: true);

    private List<Control> _selectionOverflow = new();
    private Control? _selectionOverflowFocus;

    internal IReadOnlyList<Control> SelectionActionsMovedByWidth => _selectionOverflow;

    private Button[] SecondarySelectionTools() =>
    [
        _selAddToAlbum, _selExport, _selCopyTable, _selSimilar, _selCompare, _selStamp,
        _selContactSheet, _checkCollection, _selInvert
    ];

    private Button[] SelectionTools() => [_selGallery, _selTrash, _selTag, _selQueue, .. SecondarySelectionTools()];

    private static void SetSelectionAvailability(Button button, bool available)
    {
        WorkViewElement.SetStateVisible(button, available);
        WorkViewElement.SetGated(button, true);
    }

    private bool OffersSelectionAction(Button button) =>
        _selectionRow.IsVisible && WorkViewElement.GetStateVisible(button)
        && WorkViewPolicy.Resolve(WorkViewElement.GetId(button)!, _workView) != Presence.Hidden;

    private void FitSelectionLine()
    {
        if (!_workViewRegistered || _lifetime.IsCancellationRequested) return;
        Control? previousFocus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        NavigationMethod method = WorkspaceFocusInput.ForTransfer(previousFocus);
        Button[] preferred = _grid.Selection.Count == 1
            ? [_selGallery, _selTrash, _selTag, _selQueue]
            : [_selQueue, _selTrash, _selGallery, _selTag];
        Button[] available = preferred.Concat(SecondarySelectionTools()).Where(OffersSelectionAction).ToArray();
        Button? primary = preferred.FirstOrDefault(button => button != _selTrash && available.Contains(button));
        bool Required(Button button) => button == primary || button == _selTrash;
        string Id(Button button) => WorkViewElement.GetId(button)!;
        Button[] candidates = available.Where(button => Required(button)
                || !ToolbarCustomization.IsForcedMenu(ToolbarCustomization.Current, Id(button)))
            .OrderBy(button => Required(button) ? 0 : WorkViewGate.Visible(button, _workView) ? 1 : 2)
            .ThenBy(button => Required(button) ? 0 : ToolbarCustomization.Priority(Id(button), Array.IndexOf(available, button)))
            .ToArray();
        int required = candidates.Count(Required);
        double width = _selectionRow.Bounds.Width;
        SetSelectionActionLabels(preferred, show: true);
        foreach (Button button in available)
        {
            button.IsVisible = true;
            button.Classes.Set("primary", button == primary);
        }
        bool compact = width > 0 && width < MediaToolbarLayout.CompactWidth;
        double space = width > 0 ? FitSelectionEnd(width, compact) : double.PositiveInfinity;
        double menuWidth = MenuButtonWidth(_selMore);
        double[] widths = candidates.Select(NaturalWidth).ToArray();
        int count = SelectionActionCount(widths, required, available.Length, space, menuWidth);
        if (count == required && required > 0)
        {
            double requiredWidth = SelectionOccupied(widths.Take(required).Sum(), required, available.Length, menuWidth);
            if (requiredWidth > space)
            {
                SetSelectionActionLabels(preferred, show: false);
                widths = candidates.Select(NaturalWidth).ToArray();
                double minimum = SelectionOccupied(widths.Take(required).Sum(), required, available.Length, menuWidth);
                if (minimum > space) space = FitSelectionEnd(width, compact, minimum);
                count = SelectionActionCount(widths, required, available.Length, space, menuWidth);
            }
        }
        List<Button> direct = candidates.Take(count).ToList();
        List<Control> overflow = [.. available.Except(direct)];
        if (overflow.Count == 1)
        {
            direct.Add((Button)overflow[0]);
            overflow.Clear();
        }
        bool menuChanged = !_selectionOverflow.SequenceEqual(overflow) && _selMore.Flyout?.IsOpen == true;
        Control? openedAction = menuChanged
            ? _selectionMenuSources.FirstOrDefault(pair => pair.Key.IsKeyboardFocusWithin).Value
            : null;
        Control? returnAction = openedAction ?? (_selMore.IsKeyboardFocusWithin ? _selectionOverflowFocus : null);
        if (menuChanged) CloseSelectionMenu();
        _selectionOverflow = overflow;
        foreach (Button button in SelectionTools())
        {
            button.IsVisible = direct.Contains(button);
            button.Classes.Set("primary", button == primary);
        }

        // The same button instances keep their handlers and follow visual order in keyboard navigation.
        for (int index = 0; index < direct.Count; index++)
        {
            int current = _selectionActions.Children.IndexOf(direct[index]);
            if (current != index) _selectionActions.Children.Move(current, index);
        }
        UpdateMore(_selMore, overflow);
        if (!_selectionRow.IsEffectivelyVisible) return;
        if (previousFocus is Button focused && direct.Contains(focused) && !focused.IsKeyboardFocusWithin)
            focused.Focus(method);

        if (returnAction != null && !overflow.Contains(returnAction))
        {
            _selectionOverflowFocus = null;
            if (returnAction.IsEffectivelyVisible && returnAction.Focus(method)) return;
        }
        bool lostInlineFocus = previousFocus != null && _selectionActions.Children.Contains(previousFocus)
            && !previousFocus.IsEffectivelyVisible;
        if (openedAction == null && !lostInlineFocus) return;
        if (_selMore.IsEffectivelyVisible && (_selMore.IsFocused || _selMore.Focus(method)))
        {
            Control? displaced = openedAction ?? previousFocus;
            _selectionOverflowFocus = displaced != null && overflow.Contains(displaced) ? displaced : null;
        }
        else if (!_selClear.Focus(method)) FocusGrid(method: method);
    }

    internal static int SelectionActionCount(double[] widths, int required, int total, double available, double menuWidth)
    {
        double actions = widths.Sum();
        for (int count = widths.Length; count > required; count--)
        {
            if (total - count != 1 && SelectionOccupied(actions, count, total, menuWidth) <= available) return count;
            actions -= widths[count - 1];
        }
        return required;
    }

    private static double SelectionOccupied(double actions, int count, int total, double menuWidth) =>
        actions + Math.Max(0, count - 1) * ToolbarGap + (count < total ? menuWidth + (count > 0 ? ToolbarGap : 0) : 0);

    private void SetSelectionActionLabels(IEnumerable<Button> buttons, bool show)
    {
        SetValue(ShowSelectionActionLabelsProperty, show);
        foreach (Button button in buttons) button.Classes.Set(WorkspaceIcons.SquareClass, !show);
    }

    private double FitSelectionEnd(double width, bool compact, double actionWidth = 0)
    {
        _clearLabel.IsVisible = !compact;
        _selClear.Classes.Set(WorkspaceIcons.SquareClass, compact);
        double frameDivider = _selectionEnd.ColumnDefinitions[1].Width.Value;
        double gaps = 2 * _selectionRow.ColumnSpacing;
        _selectionText.MaxWidth = Math.Max(0, width - NaturalWidth(_selClear) - frameDivider - gaps - actionWidth);
        return width - NaturalWidth(_selectionEnd) - gaps;
    }

    private void CloseSelectionMenu()
    {
        if (_selMore.Flyout?.IsOpen != true) return;
        bool menuFocused = _selectionMenuSources.Keys.Any(item => item.IsKeyboardFocusWithin);
        _selMore.Flyout.Hide();
        if (menuFocused && _selMore.IsEffectivelyVisible) _selMore.Focus(WorkspaceFocusInput.Current);
    }

}
