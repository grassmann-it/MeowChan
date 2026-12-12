using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Desktop.WorkViews;

namespace MeowChan.Desktop.Controls;

internal enum ToolbarSpaceMode { Unavailable, Required, Optional, Preferred, Menu }
internal enum ToolbarLabelClass { Always, Core, Secondary, Symbol, Never }
internal enum ToolbarSpaceOperation { Show, Label, ShowAndLabel }

internal readonly record struct ToolbarSpaceItem(double IconWidth, double TextWidth, int Group, bool Segment,
    ToolbarSpaceMode Mode, int Priority, ToolbarLabelClass LabelClass = ToolbarLabelClass.Symbol, int LabelRank = 0,
    ToolbarItemLabel Label = ToolbarItemLabel.Default, bool Pinned = false, bool Core = false, bool Fixed = false,
    bool RestoreWhenAlone = false);

internal readonly record struct ToolbarSpaceStep(int Item, ToolbarSpaceOperation Operation);

/// <summary>Fits ranked visibility and label choices using only the toolbar's measured widths.</summary>
internal sealed class ToolbarSpacePlan
{
    private enum Phase { Always, CoreIcons, PreferredLabels, OptionalIcons, SecondaryLabels }

    private readonly bool[] _baseShown;
    private readonly bool[] _baseLabelled;
    private readonly ToolbarSpaceStep[] _steps;
    private readonly Phase[] _phases;
    private readonly double[] _needs;
    private readonly Func<bool[], bool[], double> _measure;
    private readonly IReadOnlyList<ToolbarSpaceItem> _items;
    private readonly int[][] _units;
    private readonly IReadOnlyDictionary<int, int> _showAfterLabel;
    private readonly bool _allowBackfill;

    private ToolbarSpacePlan(bool[] baseShown, bool[] baseLabelled, ToolbarSpaceStep[] steps, Phase[] phases,
        double[] needs, double fixedWidth, Func<bool[], bool[], double> measure, IReadOnlyList<ToolbarSpaceItem> items,
        int[][] units, IReadOnlyDictionary<int, int> showAfterLabel, bool allowBackfill)
    {
        _baseShown = baseShown;
        _baseLabelled = baseLabelled;
        _steps = steps;
        _phases = phases;
        _needs = needs;
        FixedWidth = fixedWidth;
        _measure = measure;
        _items = items;
        _units = units;
        _showAfterLabel = showAfterLabel;
        _allowBackfill = allowBackfill;
    }

    internal IReadOnlyList<ToolbarSpaceStep> Steps => _steps;
    internal IReadOnlyList<double> Needs => _needs;
    internal double FixedWidth { get; }
    internal double WidthOf(bool[] shown, bool[] labelled) => _measure(shown, labelled);

    internal bool CanBackfillStep(int prefix, int index) => _allowBackfill && prefix < _phases.Length && index >= prefix
        && index < _phases.Length && _phases[prefix] != Phase.Always && _phases[prefix] == _phases[index];

    internal static ToolbarSpacePlan Build(IReadOnlyList<ToolbarSpaceItem> items, double moreWidth, double itemGap, double groupGap,
        IReadOnlyDictionary<int, int>? showAfterLabel = null, bool compactRequiredLabels = false,
        bool reserveMore = false, bool allowBackfill = true)
    {
        showAfterLabel ??= new Dictionary<int, int>();
        int[] offered = Enumerable.Range(0, items.Count).Where(i => items[i].Mode != ToolbarSpaceMode.Unavailable).ToArray();
        int[][] units = FindUnits(items, offered);
        int[] candidates = offered.Where(i => !items[i].Fixed && items[i].Mode != ToolbarSpaceMode.Menu)
            .OrderBy(i => items[i].Mode == ToolbarSpaceMode.Preferred).ThenBy(i => items[i].Priority).ToArray();
        int[] byLabelRank = candidates.OrderBy(i => items[i].LabelClass).ThenBy(i => items[i].LabelRank).ToArray();
        int[] dependent = candidates.Where(showAfterLabel.ContainsKey).ToArray();
        var baseShown = new bool[items.Count];
        var baseLabelled = new bool[items.Count];
        double fixedWidth = RowWidth(null, null);
        foreach (int i in offered)
        {
            baseShown[i] = items[i].Fixed || items[i].Mode == ToolbarSpaceMode.Required;
            baseLabelled[i] = baseShown[i] && !items[i].Fixed && AlwaysLabel(items[i])
                && (!compactRequiredLabels || items[i].Label == ToolbarItemLabel.Text);
        }

        var shown = (bool[])baseShown.Clone();
        var labelled = (bool[])baseLabelled.Clone();
        List<ToolbarSpaceStep> steps = [];
        List<Phase> phases = [];
        List<double> needs = [Need(shown, labelled)];
        Phase phase = Phase.Always;
        foreach (int i in candidates.Where(i => items[i].Pinned && !showAfterLabel.ContainsKey(i)))
            Add(i, AlwaysLabel(items[i]) ? ToolbarSpaceOperation.ShowAndLabel : ToolbarSpaceOperation.Show);
        foreach (int i in byLabelRank.Where(i => baseShown[i] && AlwaysLabel(items[i])))
            Add(i, ToolbarSpaceOperation.Label);
        foreach (int i in byLabelRank.Where(i => IsCore(items[i]) && IsAlways(items[i]) && !showAfterLabel.ContainsKey(i)))
        {
            Add(i, ToolbarSpaceOperation.Show);
            if (AlwaysLabel(items[i])) Add(i, ToolbarSpaceOperation.Label);
        }

        phase = Phase.CoreIcons;
        foreach (int i in candidates.Where(i => IsCore(items[i]) && !showAfterLabel.ContainsKey(i)))
            Add(i, ToolbarSpaceOperation.Show);

        phase = Phase.PreferredLabels;
        foreach (int i in byLabelRank.Where(i => items[i].LabelClass == ToolbarLabelClass.Core))
            if (CanLabel(items[i])) Add(i, ToolbarSpaceOperation.Label);

        phase = Phase.OptionalIcons;
        foreach (int i in candidates.Where(i => !showAfterLabel.ContainsKey(i)))
            Add(i, AlwaysLabel(items[i]) ? ToolbarSpaceOperation.ShowAndLabel : ToolbarSpaceOperation.Show);

        phase = Phase.SecondaryLabels;
        ShowDependents();
        foreach (int i in byLabelRank.Where(i => items[i].LabelClass is ToolbarLabelClass.Secondary or ToolbarLabelClass.Symbol))
        {
            if (CanLabel(items[i])) Add(i, ToolbarSpaceOperation.Label);
            ShowDependents();
        }
        return new ToolbarSpacePlan(baseShown, baseLabelled, steps.ToArray(), phases.ToArray(), needs.ToArray(),
            fixedWidth, Need, items, units, showAfterLabel, allowBackfill);

        void ShowDependents()
        {
            foreach (int i in dependent)
                if (showAfterLabel[i] >= 0 && labelled[showAfterLabel[i]])
                    Add(i, AlwaysLabel(items[i]) ? ToolbarSpaceOperation.ShowAndLabel : ToolbarSpaceOperation.Show);
        }

        void Add(int i, ToolbarSpaceOperation operation)
        {
            if (operation == ToolbarSpaceOperation.Label ? (!shown[i] || labelled[i]) : shown[i]) return;
            int[] unit = units[i];
            if (operation != ToolbarSpaceOperation.Label && unit.Length > 1)
            {
                if (unit.Any(member => !MeetsLabelDependency(showAfterLabel, member, labelled))) return;
                operation = unit.Any(member => AlwaysLabel(items[member]))
                    ? ToolbarSpaceOperation.ShowAndLabel : ToolbarSpaceOperation.Show;
            }
            ToolbarSpaceStep step = new(i, operation);
            Apply(step, units, items, shown, labelled);
            steps.Add(step);
            phases.Add(phase);
            needs.Add(Need(shown, labelled));
        }

        double Need(bool[] visible, bool[] withLabel)
        {
            double row = RowWidth(visible, withLabel);
            double menu = reserveMore || offered.Any(i => !visible[i])
                ? (row > 0 ? moreWidth : Math.Max(0, moreWidth - itemGap)) : 0;
            return row + menu - fixedWidth;
        }

        // Include the gaps across the panel-slot boundary in the projection while reserving
        // the fixed controls' own widths (and their internal gaps) outside the step budget.
        double RowWidth(bool[]? visible, bool[]? withLabel)
        {
            double width = 0;
            int previous = -1;
            foreach (int i in offered)
            {
                ToolbarSpaceItem item = items[i];
                if (!(visible?[i] ?? item.Fixed)) continue;
                if (previous >= 0)
                {
                    ToolbarSpaceItem before = items[previous];
                    width += before.Group != item.Group ? groupGap : before.Segment && item.Segment ? 0 : itemGap;
                }
                width += withLabel?[i] == true ? item.TextWidth : item.IconWidth;
                previous = i;
            }
            return width;
        }
    }

    private static int[][] FindUnits(IReadOnlyList<ToolbarSpaceItem> items, int[] offered)
    {
        var units = new int[items.Count][];
        for (int start = 0; start < offered.Length;)
        {
            ToolbarSpaceItem first = items[offered[start]];
            int end = start + 1;
            while (end < offered.Length && Joined(first, items[offered[end]])) end++;
            int[] unit = offered[start..end];
            foreach (int i in unit) units[i] = unit;
            start = end;
        }
        return units;

        static bool Joined(ToolbarSpaceItem first, ToolbarSpaceItem next) =>
            first.Segment && next.Segment && first.Group == next.Group && first.Mode == next.Mode && first.Fixed == next.Fixed;
    }

    private static bool IsCore(ToolbarSpaceItem item) => item.Core || item.LabelClass == ToolbarLabelClass.Core;

    private static bool IsAlways(ToolbarSpaceItem item) =>
        item.LabelClass == ToolbarLabelClass.Always || item.Label == ToolbarItemLabel.Text;

    private static bool AlwaysLabel(ToolbarSpaceItem item) => IsAlways(item) && CanLabel(item);

    private static bool CanLabel(ToolbarSpaceItem item) =>
        item.LabelClass != ToolbarLabelClass.Never && item.Label != ToolbarItemLabel.Icon;

    internal int Resolve(double width, int current, double overflowReturnRoom = ToolbarLabelTiers.OverflowReturnRoom)
    {
        if (_needs[current] > width)
        {
            for (int step = current - 1; step > 0; step--)
                if (_needs[step] <= width) return step;
            return 0;
        }

        int best = current;
        double margin = overflowReturnRoom;
        for (int step = current + 1; step <= _steps.Length; step++)
        {
            if (_steps[step - 1].Operation != ToolbarSpaceOperation.Show)
                margin = Math.Max(margin, ToolbarLabelTiers.LabelReturnRoom);
            if (_needs[step] + margin > width) continue;
            best = step;
            // The prefix now includes every label whose clearance was required.
            // A subsequent icon needs only its own return margin, as on a second fit.
            margin = overflowReturnRoom;
        }
        return best;
    }

    internal void Project(int step, bool[] shown, bool[] labelled)
    {
        _baseShown.CopyTo(shown, 0);
        _baseLabelled.CopyTo(labelled, 0);
        for (int i = 0; i < step; i++) Apply(_steps[i], _units, _items, shown, labelled);
    }

    internal void Project(int step, double width, bool[] shown, bool[] labelled, bool[]? returning = null,
        double reentryMargin = ToolbarLabelTiers.OverflowReturnRoom, bool[]? previousLabels = null)
    {
        Project(step, shown, labelled);
        if (step < _steps.Length && _phases[step] == Phase.Always
            && _steps[step].Operation == ToolbarSpaceOperation.Label && !_baseShown[_steps[step].Item])
        {
            // The prefix can reach the icon threshold before the label threshold.
            // Keep the action under More until its complete face fits.
            shown[_steps[step].Item] = false;
        }
        if (CanBackfillStep(step, step))
        {
            // A wide step can block the prefix. Reuse the remaining space within that phase.
            bool added;
            do
            {
                added = false;
                for (int i = step; CanBackfillStep(step, i); i++)
                    added |= TryAdd(_steps[i]);
            } while (added);
        }

        // An automatic menu item can stand alone on the bar if that costs less than More.
        int last = -1;
        for (int i = 0; i < _items.Count; i++)
        {
            if (_items[i].Mode == ToolbarSpaceMode.Unavailable || shown[i]) continue;
            if (last >= 0 || !_items[i].RestoreWhenAlone) return;
            last = i;
        }
        if (last >= 0)
            TryAdd(new(last, AlwaysLabel(_items[last]) ? ToolbarSpaceOperation.ShowAndLabel : ToolbarSpaceOperation.Show));

        bool TryAdd(ToolbarSpaceStep action)
        {
            int i = action.Item;
            bool labelOnly = action.Operation == ToolbarSpaceOperation.Label;
            if (labelOnly ? (!shown[i] || labelled[i]) : shown[i]) return false;
            ReadOnlySpan<int> affected = labelOnly ? [i] : _units[i];
            double clearance = 0;
            foreach (int member in affected)
            {
                if (!MeetsLabelDependency(_showAfterLabel, member, labelled)) return false;
                if (!labelOnly && returning?[member] == true) clearance = Math.Max(clearance, reentryMargin);
                if (AddsLabel(action, _items[member]) && previousLabels?[member] == false)
                    clearance = Math.Max(clearance, ToolbarLabelTiers.LabelReturnRoom);
            }
            Apply(action, _units, _items, shown, labelled);
            if (_measure(shown, labelled) + clearance <= width) return true;
            Apply(action, _units, _items, shown, labelled, value: false);
            return false;
        }
    }

    private static bool MeetsLabelDependency(IReadOnlyDictionary<int, int> dependencies, int item, bool[] labelled) =>
        !dependencies.TryGetValue(item, out int prerequisite) || prerequisite >= 0 && labelled[prerequisite];

    private static bool AddsLabel(ToolbarSpaceStep action, ToolbarSpaceItem item) =>
        action.Operation == ToolbarSpaceOperation.Label || action.Operation == ToolbarSpaceOperation.ShowAndLabel && AlwaysLabel(item);

    private static void Apply(ToolbarSpaceStep action, int[][] units, IReadOnlyList<ToolbarSpaceItem> items,
        bool[] shown, bool[] labelled, bool value = true)
    {
        if (action.Operation == ToolbarSpaceOperation.Label)
        {
            labelled[action.Item] = value;
            return;
        }
        foreach (int i in units[action.Item])
        {
            shown[i] = value;
            if (AddsLabel(action, items[i])) labelled[i] = value;
        }
    }
}
