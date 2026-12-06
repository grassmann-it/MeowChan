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
        _selSimilar, _selCompare, _selStamp, _selAddToAlbum, _selExport, _selContactSheet,
        _selCopyTable, _checkCollection, _selInvert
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
        Button[] preferred = _grid.Selection.Count == 1
            ? [_selGallery, _selTrash, _selTag, _selQueue]
            : [_selQueue, _selTrash, _selGallery, _selTag];
        Button[] available = preferred.Where(OffersSelectionAction).ToArray();
        Button[] secondary = SecondarySelectionTools().Where(OffersSelectionAction).ToArray();
        Button? primary = available.FirstOrDefault(button => button != _selTrash);
        List<Button> direct = available.Where(button => button == primary || WorkViewGate.Visible(button, _workView)).ToList();
        int required = direct.Count(button => button == primary || button == _selTrash);
        double width = _selectionRow.Bounds.Width;
        SetSelectionActionLabels(preferred, show: true);
        if (_selectionRow.IsVisible)
        {
            bool compact = width > 0 && width < MediaToolbarLayout.CompactWidth;
            const double threeSelectionActionsWidth = 1280;
            int limit = compact ? Math.Max(1, required) : width < threeSelectionActionsWidth ? 2 : 3;
            if (direct.Count > limit) direct.RemoveRange(limit, direct.Count - limit);
            double space = width > 0 ? FitSelectionEnd(width, compact) : double.PositiveInfinity;
            foreach (Button button in direct)
            {
                button.IsVisible = true;
                button.Classes.Set("primary", button == primary);
            }

            double WidthFor(int count)
            {
                bool menuNeeded = secondary.Length > 0 || available.Length > count;
                return direct.Take(count).Sum(NaturalWidth) + Math.Max(0, count - 1) * ToolbarGap
                    + (menuNeeded ? MenuButtonWidth(_selMore) + ToolbarGap : 0);
            }
            while (direct.Count > required && WidthFor(direct.Count) > space) direct.RemoveAt(direct.Count - 1);
            if (required > 0 && WidthFor(required) > space) SetSelectionActionLabels(preferred, show: false);
        }

        List<Control> overflow = [.. available.Except(direct), .. secondary];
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
        for (int index = 0; index < preferred.Length; index++)
        {
            int current = _selectionActions.Children.IndexOf(preferred[index]);
            if (current != index) _selectionActions.Children.Move(current, index);
        }
        UpdateMore(_selMore, overflow);
        if (!_selectionRow.IsEffectivelyVisible) return;
        if (previousFocus is Button focused && direct.Contains(focused) && !focused.IsKeyboardFocusWithin)
            focused.Focus(NavigationMethod.Tab);

        if (returnAction != null && !overflow.Contains(returnAction))
        {
            _selectionOverflowFocus = null;
            if (returnAction.IsEffectivelyVisible && returnAction.Focus(NavigationMethod.Tab)) return;
        }
        bool lostInlineFocus = previousFocus != null && _selectionActions.Children.Contains(previousFocus)
            && !previousFocus.IsEffectivelyVisible;
        if (openedAction == null && !lostInlineFocus) return;
        if (_selMore.IsEffectivelyVisible && (_selMore.IsFocused || _selMore.Focus(NavigationMethod.Tab)))
        {
            Control? displaced = openedAction ?? previousFocus;
            _selectionOverflowFocus = displaced != null && overflow.Contains(displaced) ? displaced : null;
        }
        else if (!_selClear.Focus(NavigationMethod.Tab)) FocusGrid();
    }

    private void SetSelectionActionLabels(IEnumerable<Button> buttons, bool show)
    {
        SetValue(ShowSelectionActionLabelsProperty, show);
        foreach (Button button in buttons) button.Classes.Set(WorkspaceIcons.SquareClass, !show);
    }

    private double FitSelectionEnd(double width, bool compact)
    {
        _clearLabel.IsVisible = !compact;
        _selClear.Classes.Set(WorkspaceIcons.SquareClass, compact);
        double frameDivider = _selectionEnd.ColumnDefinitions[1].Width.Value;
        double gaps = 2 * _selectionRow.ColumnSpacing;
        _selectionText.MaxWidth = Math.Max(0, width - NaturalWidth(_selClear) - frameDivider - gaps - MenuButtonWidth(_selMore));
        return width - NaturalWidth(_selectionEnd) - gaps;
    }

    private void CloseSelectionMenu()
    {
        if (_selMore.Flyout?.IsOpen != true) return;
        bool menuFocused = _selectionMenuSources.Keys.Any(item => item.IsKeyboardFocusWithin);
        _selMore.Flyout.Hide();
        if (menuFocused && _selMore.IsEffectivelyVisible) _selMore.Focus(NavigationMethod.Tab);
    }

}
