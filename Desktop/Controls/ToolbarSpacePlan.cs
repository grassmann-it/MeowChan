using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Desktop.WorkViews;

namespace MeowChan.Desktop.Controls;

internal enum ToolbarSpaceMode { Unavailable, Required, Optional, Preferred, Menu }
internal enum ToolbarLabelClass { Core, Secondary, Symbol, Never }
internal enum ToolbarSpaceOperation { Show, Label }

internal readonly record struct ToolbarSpaceItem(double IconWidth, double TextWidth, int Group, bool Segment,
    ToolbarSpaceMode Mode, int Priority, ToolbarLabelClass LabelClass = ToolbarLabelClass.Symbol, int LabelRank = 0,
    ToolbarItemLabel Label = ToolbarItemLabel.Default, bool Pinned = false);

internal readonly record struct ToolbarSpaceStep(int Item, ToolbarSpaceOperation Operation);

/// <summary>Fits ranked visibility and label choices using only the toolbar's measured widths.</summary>
internal sealed class ToolbarSpacePlan
{
    private readonly bool[] _baseShown;
    private readonly bool[] _baseLabelled;
    private readonly ToolbarSpaceStep[] _steps;
    private readonly double[] _needs;
    private readonly int _coreShowCount;
    private readonly Func<bool[], bool[], double> _measure;

    private ToolbarSpacePlan(bool[] baseShown, bool[] baseLabelled, ToolbarSpaceStep[] steps, double[] needs,
        int coreShowCount, Func<bool[], bool[], double> measure)
    {
        _baseShown = baseShown;
        _baseLabelled = baseLabelled;
        _steps = steps;
        _needs = needs;
        _coreShowCount = coreShowCount;
        _measure = measure;
    }

    internal IReadOnlyList<ToolbarSpaceStep> Steps => _steps;
    internal IReadOnlyList<double> Needs => _needs;

    internal static ToolbarSpacePlan Build(IReadOnlyList<ToolbarSpaceItem> items, double moreWidth, double itemGap, double groupGap,
        bool showIconsBeforeLabels = false)
    {
        int[] offered = Enumerable.Range(0, items.Count).Where(i => items[i].Mode != ToolbarSpaceMode.Unavailable).ToArray();
        int[] candidates = offered.Where(i => items[i].Mode != ToolbarSpaceMode.Menu)
            .OrderBy(i => !items[i].Pinned).ThenBy(i => items[i].Mode == ToolbarSpaceMode.Preferred)
            .ThenBy(i => items[i].Priority).ToArray();
        var baseShown = new bool[items.Count];
        var baseLabelled = new bool[items.Count];
        foreach (int i in candidates)
        {
            ToolbarSpaceItem item = items[i];
            baseShown[i] = item.Mode == ToolbarSpaceMode.Required;
            baseLabelled[i] = baseShown[i] && CanLabel(item) && item.Label == ToolbarItemLabel.Text;
        }

        var shown = (bool[])baseShown.Clone();
        var labelled = (bool[])baseLabelled.Clone();
        int[] core = candidates.Where(i => items[i].LabelClass == ToolbarLabelClass.Core)
            .OrderBy(i => items[i].LabelRank).ToArray();
        List<ToolbarSpaceStep> steps = [];
        List<double> needs = [Need(shown, labelled)];
        // Pinned actions take the first slots after the required controls.
        foreach (int i in candidates.Where(i => items[i].Pinned)) Show(i);
        foreach (int i in core) Show(i);
        int coreShowCount = steps.Count;
        foreach (int i in core)
            if (CanLabel(items[i]) && (!showIconsBeforeLabels || items[i].Label == ToolbarItemLabel.Text)) Label(i);
        foreach (int i in candidates)
        {
            Show(i);
            if (items[i].Label == ToolbarItemLabel.Text && CanLabel(items[i])) Label(i);
        }
        if (showIconsBeforeLabels)
            foreach (int i in core)
                if (CanLabel(items[i])) Label(i);
        foreach (int i in candidates.Where(i => items[i].LabelClass == ToolbarLabelClass.Secondary).OrderBy(i => items[i].LabelRank))
            if (CanLabel(items[i])) Label(i);
        foreach (int i in candidates)
            if (items[i].LabelClass == ToolbarLabelClass.Symbol && CanLabel(items[i])) Label(i);
        return new ToolbarSpacePlan(baseShown, baseLabelled, steps.ToArray(), needs.ToArray(), coreShowCount, Need);

        void Show(int i)
        {
            if (shown[i]) return;
            shown[i] = true;
            steps.Add(new(i, ToolbarSpaceOperation.Show));
            needs.Add(Need(shown, labelled));
        }

        void Label(int i)
        {
            if (labelled[i]) return;
            labelled[i] = true;
            steps.Add(new(i, ToolbarSpaceOperation.Label));
            needs.Add(Need(shown, labelled));
        }

        double Need(bool[] visible, bool[] withLabel)
        {
            double width = 0;
            int previous = -1;
            int hidden = 0;
            foreach (int i in offered)
            {
                if (!visible[i])
                {
                    hidden++;
                    continue;
                }
                ToolbarSpaceItem item = items[i];
                if (previous >= 0)
                {
                    ToolbarSpaceItem before = items[previous];
                    width += before.Group != item.Group ? groupGap : before.Segment && item.Segment ? 0 : itemGap;
                }
                width += withLabel[i] ? item.TextWidth : item.IconWidth;
                previous = i;
            }
            if (hidden > 0) width += width > 0 ? moreWidth : Math.Max(0, moreWidth - itemGap);
            return width;
        }
    }

    private static bool CanLabel(ToolbarSpaceItem item) =>
        item.LabelClass != ToolbarLabelClass.Never && item.Label != ToolbarItemLabel.Icon;

    internal int Resolve(double width, int current)
    {
        if (_needs[current] > width)
        {
            for (int step = _steps.Length; step > 0; step--)
                if (_needs[step] <= width) return step;
            return 0;
        }

        int best = current;
        double margin = ToolbarLabelTiers.OverflowReturnRoom;
        for (int step = current + 1; step <= _steps.Length; step++)
        {
            if (_steps[step - 1].Operation == ToolbarSpaceOperation.Label) margin = ToolbarLabelTiers.LabelReturnRoom;
            if (_needs[step] + (step <= _coreShowCount ? 0 : margin) <= width) best = step;
        }
        return best;
    }

    internal void Project(int step, bool[] shown, bool[] labelled)
    {
        _baseShown.CopyTo(shown, 0);
        _baseLabelled.CopyTo(labelled, 0);
        for (int i = 0; i < step; i++)
        {
            ToolbarSpaceStep action = _steps[i];
            (action.Operation == ToolbarSpaceOperation.Show ? shown : labelled)[action.Item] = true;
        }
    }

    internal void Project(int step, double width, bool[] shown, bool[] labelled, bool[]? returning = null, double reentryMargin = 0)
    {
        Project(step, shown, labelled);
        int end = step < _coreShowCount ? _coreShowCount : _steps.Length;
        // A label upgrade or a wider action can block the ranked prefix. Use any
        // remaining room for icons, including the slot freed by the last menu entry.
        bool added;
        do
        {
            added = false;
            for (int i = step; i < end; i++)
            {
                ToolbarSpaceStep action = _steps[i];
                if (action.Operation != ToolbarSpaceOperation.Show || shown[action.Item]) continue;
                shown[action.Item] = true;
                double clearance = returning?[action.Item] == true ? reentryMargin : 0;
                shown[action.Item] = _measure(shown, labelled) + clearance <= width;
                added |= shown[action.Item];
            }
        } while (added);
    }
}
