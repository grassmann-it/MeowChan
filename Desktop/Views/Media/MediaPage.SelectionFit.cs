using System;
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.WorkViews;
using Ursa.Controls;

namespace MeowChan;

public sealed partial class MediaPage
{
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
        Button[] ranked = [.. candidates, .. available.Except(candidates)];
        int required = candidates.Count(Required);
        double width = _selectionRow.Bounds.Width;
        foreach (Button button in available)
        {
            button.IsVisible = true;
            button.Classes.Set("primary", button == primary);
            SetToolbarActionLabel(button, show: true);
        }
        bool compact = width > 0 && width < MediaToolbarLayout.CompactWidth;
        double space = width > 0 ? FitSelectionEnd(width, compact) : double.PositiveInfinity;
        double menuWidth = MenuButtonWidth(_selMore);
        int count = ranked.Length;
        double[] labelled = ranked.Select(NaturalWidth).ToArray();
        bool[] parked = new bool[count];
        double occupied = SelectionOccupied(labelled.Take(candidates.Length).Sum(), candidates.Length, count, menuWidth);
        if (occupied > space)
        {
            foreach (Button button in candidates) SetToolbarActionLabel(button, show: false);
            double[] compactWidths = ranked.Select(NaturalWidth).ToArray();
            double minimum = SelectionOccupied(compactWidths.Take(required).Sum(), required, count, menuWidth);
            if (minimum > space) space = FitSelectionEnd(width, compact, minimum);
            OverflowMode[] modes = ranked.Select((_, i) => i < required ? OverflowMode.Never
                : i < candidates.Length ? OverflowMode.AsNeeded : OverflowMode.Always).ToArray();
            double toolsWidth = ActionOverflowLayout.Fit(count, compactWidths, new int[count], new bool[count], modes,
                Enumerable.Repeat(true, count).ToArray(), space, menuWidth + ToolbarGap, null, parked,
                new int[count], new bool[count], new bool[count], 0);
            double labelRoom = space - toolsWidth - ActionOverflowLayout.MenuSlot(parked.Contains(true), toolsWidth, menuWidth + ToolbarGap);
            for (int i = 0; i < candidates.Length; i++)
            {
                double extra = labelled[i] - compactWidths[i];
                if (parked[i] || extra > labelRoom) continue;
                SetToolbarActionLabel(candidates[i], show: true);
                labelRoom -= extra;
            }
        }
        else Array.Fill(parked, true, candidates.Length, count - candidates.Length);
        List<Button> direct = [.. ranked.Where((_, i) => !parked[i])];
        List<Control> overflow = [.. available.Except(direct)];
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

    private static double SelectionOccupied(double actions, int count, int total, double menuWidth) =>
        actions + Math.Max(0, count - 1) * ToolbarGap + (count < total ? menuWidth + (count > 0 ? ToolbarGap : 0) : 0);

    private static void SetToolbarActionLabel(Button button, bool show)
    {
        if (!ToolbarBarPresenter.IsLabelled(button)) return;
        button.Classes.Set(ToolbarBarPresenter.IconsOnlyClass, !show);
        button.Classes.Set(WorkspaceIcons.SquareClass, !show);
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
