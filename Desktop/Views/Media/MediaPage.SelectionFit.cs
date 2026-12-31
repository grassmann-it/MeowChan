using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.WorkViews;
using MeowChan.Diagnostics;
using Ursa.Controls;

namespace MeowChan;

public sealed partial class MediaPage
{
    private List<Control> _selectionOverflow = new();
    private Control? _selectionOverflowFocus;

    internal IReadOnlyList<Control> SelectionActionsMovedByWidth => _selectionOverflow.Intersect(SelectionTools().Take(6)).ToArray();

    private Button[]? _selectionTools;
    private Button[] SelectionTools() => _selectionTools ??=
    [
        _selGallery, _selTrash, _selTag, _selQueue, _selAddToAlbum, _selExport, _selCopyTable,
        _selSimilar, _selCompare, _selStamp, _selContactSheet, _checkCollection, _selInvert
    ];

    private sealed class SelectionFitScratch(int count)
    {
        internal readonly double[] Labelled = new double[count], Compact = new double[count];
        internal readonly bool[] Parked = new bool[count], Shown = new bool[count], Labels = new bool[count], Flags = new bool[count];
        internal readonly bool[] Returning = new bool[count];
        internal readonly int[] Groups = new int[count], Order = new int[count];
        internal readonly OverflowMode[] Modes = new OverflowMode[count];
        internal readonly ActionOverflowLayout.FitScratch Fit = new();
    }

    private SelectionFitScratch? _selectionFitScratch;
    private (double RowWidth, int Offered, bool Single, WorkView View, int Customization,
        int Measurements, double CounterWidth, double ClearWidth)? _selectionFitKey;
    private bool _selectionFitPosted;
    internal int SelectionFitPasses { get; private set; }
    internal int ToolbarWidthProbes { get; private set; }

    private readonly record struct ToolWidthKey(object? Content, string? Text, object? Template, string? Icon, double Scale,
        FontFamily Font, double Size, FontWeight Weight, FontStyle Style, FontStretch Stretch);
    private readonly Dictionary<(Button Button, bool Primary), (ToolWidthKey Key, double Labelled, double Compact)> _toolbarActionWidths = new();
    private int _toolbarWidthRevision;

    private (double Labelled, double Compact) ToolbarActionWidths(Button button, bool? primary = null)
    {
        bool usePrimary = primary ?? button.Classes.Contains("primary");
        string? text = button.Content is IconLabel label ? label.Text : button == _selClear ? _clearLabel.Text : button.Content as string;
        ToolWidthKey key = new(button.Content, text, button.ContentTemplate, IconButtons.KeyOf(button),
            TopLevel.GetTopLevel(this)?.RenderScaling ?? 1, button.FontFamily, button.FontSize, button.FontWeight, button.FontStyle,
            button.GetValue(TextElement.FontStretchProperty));
        if (_toolbarActionWidths.TryGetValue((button, usePrimary), out var previous) && previous.Key == key)
            return (previous.Labelled, previous.Compact);

        bool visible = button.IsVisible, wasPrimary = button.Classes.Contains("primary");
        bool wasLabelled = button == _selClear ? _clearLabel.IsVisible : !button.Classes.Contains(ToolbarBarPresenter.IconsOnlyClass);
        button.IsVisible = true;
        button.Classes.Set("primary", usePrimary);
        ApplyLabel(true);
        double labelled = NaturalWidth(button);
        ApplyLabel(false);
        double compact = NaturalWidth(button);
        ApplyLabel(wasLabelled);
        button.Classes.Set("primary", wasPrimary);
        button.IsVisible = visible;
        ToolbarWidthProbes += 2;
        _toolbarWidthRevision++;
        _toolbarActionWidths[(button, usePrimary)] = (key, labelled, compact);
        return (labelled, compact);

        void ApplyLabel(bool show)
        {
            if (button == _selClear)
            {
                _clearLabel.IsVisible = show;
                button.Classes.Set(WorkspaceIcons.SquareClass, !show);
            }
            else SetToolbarActionLabel(button, show);
        }
    }

    private void InvalidateFitWidths()
    {
        _toolbarActionWidths.Clear();
        _selectionCounterKey = null;
        _toolbarWidthRevision++;
        QueueSelectionFit();
        ScheduleHeaderFit();
    }

    private void QueueSelectionFit()
    {
        if (_selectionFitPosted || _lifetime.IsCancellationRequested) return;
        _selectionFitPosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _selectionFitPosted = false;
            FitSelectionLine();
        }, _deferSetup ? DispatcherPriority.Background : DispatcherPriority.Loaded);
    }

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
        if (!_workViewRegistered || _lifetime.IsCancellationRequested || _selMore.Flyout?.IsOpen == true) return;
        using var phase = PerformanceDiagnostics.Measure("media.selection.fit");
        Button[] tools = SelectionTools();
        bool single = _grid.Selection.Count == 1;
        Button first = single ? _selGallery : _selQueue;
        Button second = single ? _selTag : _selGallery;
        Button third = single ? _selQueue : _selTag;
        Button? primary = OffersSelectionAction(first) ? first : OffersSelectionAction(second) ? second
            : OffersSelectionAction(third) ? third : null;
        bool Required(Button button) => button == primary || button == _selTrash;
        string Id(Button button) => WorkViewElement.GetId(button)!;
        ToolbarLayoutSet layout = ToolbarCustomization.Current;
        int offered = 0, eligible = 0;
        for (int i = 0; i < tools.Length; i++)
        {
            Button button = tools[i];
            if (!OffersSelectionAction(button)) continue;
            offered |= 1 << i;
            string id = Id(button);
            if (!Required(button) && (ToolbarCustomization.IsForcedMenu(layout, id)
                || i >= 6 && layout.ChoiceOf(id)?.Placement != ToolbarPlacement.Bar)) continue;
            eligible |= 1 << i;
            ToolbarActionWidths(button, primary: button == primary);
        }
        double width = _selectionRow.Bounds.Width;
        bool compact = width > 0 && width < MediaToolbarLayout.CompactWidth;
        var clear = width > 0 && _selectionRow.IsVisible ? ToolbarActionWidths(_selClear) : default;
        double clearWidth = compact ? clear.Compact : clear.Labelled;
        double counter = width > 0 && _selectionRow.IsVisible ? SelectionCounterWidth() : 0;
        var key = (width, offered, single, _workView, ToolbarCustomization.Revision, _toolbarWidthRevision, counter, clearWidth);
        if (_selectionFitKey == key) return;
        // A single selection and a batch have different priorities. A command in the
        // batch menu must not need extra resize clearance to return to the single row.
        bool sameSelectionMode = _selectionFitKey?.Single == single;
        _selectionFitKey = key;
        SelectionFitPasses++;
        Control? previousFocus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        NavigationMethod method = WorkspaceFocusInput.ForTransfer(previousFocus);

        Button[] available = (single ? tools.AsEnumerable()
                : new[] { _selQueue, _selTrash, _selGallery, _selTag }.Concat(tools.Skip(4)))
            .Where(OffersSelectionAction).ToArray();
        Button[] candidates = available.Where(button => (eligible & (1 << Array.IndexOf(tools, button))) != 0)
            .OrderBy(button => Required(button) ? 0 : WorkViewGate.Visible(button, _workView) ? 1 : 2)
            .ThenBy(button => Required(button) ? 0 : ToolbarCustomization.Priority(Id(button), Array.IndexOf(available, button)))
            .ToArray();
        Button[] ranked = [.. candidates, .. available.Except(candidates)];
        int required = candidates.Count(Required);
        // The candidates start with the required actions and those the view (or the person) puts on the bar; the rest are More's own.
        int surface = candidates.Count(button => Required(button) || WorkViewGate.Visible(button, _workView));
        double endWidth = clearWidth + _selectionEnd.ColumnDefinitions[1].Width.Value;
        double capacity = width - endWidth - 2 * _selectionRow.ColumnSpacing;
        double maxCounter = Math.Max(0, capacity);
        double space = width > 0 ? capacity - Math.Min(maxCounter, counter) : double.PositiveInfinity;
        double menuWidth = MenuButtonWidth(_selMore);
        int count = ranked.Length;
        SelectionFitScratch scratch = _selectionFitScratch ??= new(tools.Length);
        Array.Clear(scratch.Parked, 0, count);
        Array.Fill(scratch.Labels, true, 0, candidates.Length);
        double labelledTotal = 0, compactRequired = 0, returnRoom = 0;
        for (int i = 0; i < count; i++)
        {
            scratch.Shown[i] = true;
            scratch.Modes[i] = i < required ? OverflowMode.Never : i < candidates.Length ? OverflowMode.AsNeeded : OverflowMode.Always;
            scratch.Returning[i] = sameSelectionMode && scratch.Modes[i] == OverflowMode.AsNeeded && _selectionOverflow.Contains(ranked[i]);
            if (scratch.Returning[i]) returnRoom = ToolbarLabelTiers.OverflowReturnRoom;
            if (i >= candidates.Length) continue;
            (scratch.Labelled[i], scratch.Compact[i]) = ToolbarActionWidths(ranked[i], primary: ranked[i] == primary);
            labelledTotal += scratch.Labelled[i];
            if (i < required) compactRequired += scratch.Compact[i];
        }
        double occupied = SelectionOccupied(labelledTotal, candidates.Length, count, menuWidth);
        if (occupied + returnRoom > space)
        {
            double minimum = SelectionOccupied(compactRequired, required, count, menuWidth);
            if (minimum > space)
            {
                maxCounter = Math.Max(0, capacity - minimum);
                space = capacity - Math.Min(maxCounter, counter);
            }
            // The bar's own actions come first, as symbols when the row is short. An action the view keeps under More joins them
            // only with its words, and only once the bar's own actions show theirs: a row of bare symbols (two "+", two
            // magnifiers side by side) explains nothing.
            for (int i = surface; i < candidates.Length; i++) scratch.Modes[i] = OverflowMode.Always;

            // Reserve the tag action with its label before optional symbols spend the remaining space.
            int tagIndex = Array.IndexOf(candidates, _selTag);
            bool keepTagLabel = false;
            if (tagIndex >= 0 && tagIndex < surface)
            {
                bool tagRequired = tagIndex < required;
                double withTag = compactRequired + scratch.Labelled[tagIndex] - (tagRequired ? scratch.Compact[tagIndex] : 0);
                int withTagCount = required + (tagRequired ? 0 : 1);
                if (SelectionOccupied(withTag, withTagCount, count, menuWidth) <= space)
                {
                    scratch.Compact[tagIndex] = scratch.Labelled[tagIndex];
                    scratch.Modes[tagIndex] = OverflowMode.Never;
                    keepTagLabel = true;
                }
            }
            double toolsWidth = ActionOverflowLayout.Fit(count, scratch.Compact, scratch.Groups, scratch.Flags, scratch.Modes,
                scratch.Shown, space, menuWidth + ToolbarGap, null, scratch.Parked, scratch.Order, scratch.Flags, scratch.Returning, returnRoom, scratch.Fit);
            double labelRoom = space - toolsWidth
                - ActionOverflowLayout.MenuSlot(Array.IndexOf(scratch.Parked, true, 0, count) >= 0, toolsWidth, menuWidth + ToolbarGap);
            bool worded = true;
            for (int i = 0; i < candidates.Length; i++)
            {
                double extra = scratch.Labelled[i] - scratch.Compact[i];
                bool show = !scratch.Parked[i] && ((i == tagIndex && keepTagLabel) || extra <= labelRoom);
                scratch.Labels[i] = show;
                if (show) labelRoom -= extra;
                else if (i < surface) worded = false;
            }
            if (worded && surface < candidates.Length)
            {
                for (int i = 0; i < candidates.Length; i++)
                {
                    scratch.Compact[i] = scratch.Labelled[i];
                    scratch.Labels[i] = true;
                    if (i >= surface) scratch.Modes[i] = OverflowMode.AsNeeded;
                }
                ActionOverflowLayout.Fit(count, scratch.Compact, scratch.Groups, scratch.Flags, scratch.Modes,
                    scratch.Shown, space, menuWidth + ToolbarGap, null, scratch.Parked, scratch.Order, scratch.Flags, scratch.Returning, returnRoom, scratch.Fit);
            }
        }
        else Array.Fill(scratch.Parked, true, candidates.Length, count - candidates.Length);
        int last = Array.IndexOf(scratch.Parked, true, 0, count);
        if (last >= 0 && last < candidates.Length && Array.IndexOf(scratch.Parked, true, last + 1, count - last - 1) < 0)
        {
            for (int i = 0; i < candidates.Length; i++)
            {
                if (scratch.Parked[i] && i != last) continue;
                var widths = ToolbarActionWidths(ranked[i], primary: ranked[i] == primary);
                scratch.Compact[i] = i == last || scratch.Labels[i] ? widths.Labelled : widths.Compact;
            }
            double compactWidth = ToolbarActionWidths(ranked[last], primary: ranked[last] == primary).Compact;
            double room = space - (scratch.Returning[last] ? returnRoom : 0);
            ActionOverflowLayout.RestoreSingle(count, last, compactWidth, room, scratch.Compact,
                scratch.Groups, scratch.Flags, scratch.Shown, scratch.Parked);
            if (!scratch.Parked[last]) scratch.Labels[last] = scratch.Compact[last] > compactWidth;
        }
        List<Button> direct = [.. ranked.Where((_, i) => !scratch.Parked[i])];
        List<Control> overflow = [.. available.Except(direct).OrderBy(SelectionMoreGroup)];
        _clearLabel.IsVisible = !compact;
        _selClear.Classes.Set(WorkspaceIcons.SquareClass, compact);
        _selectionText.MaxWidth = width > 0 ? maxCounter : double.PositiveInfinity;
        Control? returnAction = _selMore.IsKeyboardFocusWithin ? _selectionOverflowFocus : null;
        _selectionOverflow = overflow;
        foreach (Button button in SelectionTools())
        {
            button.IsVisible = direct.Contains(button);
            button.Classes.Set("primary", button == primary);
            int index = Array.IndexOf(candidates, button);
            if (index >= 0) SetToolbarActionLabel(button, show: scratch.Labels[index]);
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
        if (!lostInlineFocus) return;
        if (_selMore.IsEffectivelyVisible && (_selMore.IsFocused || _selMore.Focus(method)))
            _selectionOverflowFocus = previousFocus != null && overflow.Contains(previousFocus) ? previousFocus : null;
        else if (!_selClear.Focus(method)) FocusGrid(method: method);
    }

    // The sections of the selection's More: tagging, organising, finding, output, then the selection itself.
    private static int SelectionMoreGroup(Control control) => WorkViewElement.GetId(control) switch
    {
        "media.selection.gallery" or "media.selection.trash" => 0,
        "media.selection.tag" or "media.selection.queue" or "media.selection.stamp" => 1,
        "media.selection.album-add" or "media.selection.collection-check" => 2,
        "media.selection.similar" or CompareAction => 3,
        "media.selection.export" or "media.selection.copy-table" or "media.selection.contact-sheet" => 4,
        _ => 5
    };

    private static double SelectionOccupied(double actions, int count, int total, double menuWidth) =>
        actions + Math.Max(0, count - 1) * ToolbarGap + (count < total ? menuWidth + (count > 0 ? ToolbarGap : 0) : 0);

    private static void SetToolbarActionLabel(Button button, bool show)
    {
        if (!ToolbarBarPresenter.IsLabelled(button)) return;
        button.Classes.Set(ToolbarBarPresenter.IconsOnlyClass, !show);
    }

    private (string? Value, string? Reserve, IReadOnlyList<string>? Alternatives, FontFamily Font,
        double Size, FontWeight Weight, double Scale)? _selectionCounterKey;
    private double _selectionCounterWidth;

    private double SelectionCounterWidth()
    {
        var key = (_selectionText.Text, _selectionText.ReserveText, _selectionText.ReserveTexts,
            _selectionText.FontFamily, _selectionText.FontSize, _selectionText.FontWeight,
            TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
        if (_selectionCounterKey == key) return _selectionCounterWidth;
        double previous = _selectionText.MaxWidth;
        _selectionText.MaxWidth = double.PositiveInfinity;
        _selectionCounterWidth = NaturalWidth(_selectionText);
        _selectionText.MaxWidth = previous;
        _selectionCounterKey = key;
        return _selectionCounterWidth;
    }

    private void CloseSelectionMenu()
    {
        if (_selMore.Flyout?.IsOpen != true) return;
        bool menuFocused = _selectionMenuSources.Keys.Any(item => item.IsKeyboardFocusWithin);
        _selMore.Flyout.Hide();
        if (menuFocused && _selMore.IsEffectivelyVisible) _selMore.Focus(WorkspaceFocusInput.Current);
    }

}
