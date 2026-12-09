using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.WorkViews;
using Ursa.Controls;

namespace MeowChan.Desktop;

public sealed partial class ActionToolBar
{
    private const int CompactLabelTier = 3;
    private const string CompactLabelClass = "bar-label-compact";
    private readonly double[] _legacyLabelNeeds = new double[CompactLabelTier + 1];
    private Dictionary<Control, int>? _legacyLabelItems;
    private int _legacyLabelTier;
    private (long Revision, double MoreWidth)? _legacyNeedsKey;
    private ActionWidth[]? _actionWidths;
    private readonly HashSet<(int Index, bool Icon)> _narrowedInlineWidths = new();
    private double _labelMeasureScale;
    private ToolbarLabelPlan? _labelPlan;
    private ToolbarLayout _labelLayout = ToolbarLayout.Default;
    private int _customizationRevision;
    private ToolbarSpacePlan? _spacePlan;
    private ToolbarSpacePlan? _appliedSpacePlan;
    private bool _resetSpaceStep;
    private (long Revision, double MoreWidth)? _spacePlanKey;

    internal readonly record struct ActionWidth(double Text, double Icon, bool Adaptive);

    internal bool MeasuringActions { get; set; }
    internal bool UsesLabelPlan => _labelPlan != null;
    internal int SpaceStep { get; private set; }
    internal double LabelDecisionWidth { get; set; } = double.PositiveInfinity;
    internal IReadOnlyList<ToolbarSpaceStep> Steps => _appliedSpacePlan?.Steps ?? Array.Empty<ToolbarSpaceStep>();
    internal IReadOnlyList<double> StepNeeds => _appliedSpacePlan?.Needs ?? Array.Empty<double>();
    internal long LayoutRevision { get; private set; }
    internal long ActionInputsRevision { get; private set; }

    internal void UseLabelPlan(ToolbarLabelPlan plan)
    {
        _labelPlan = plan;
        _labelLayout = ToolbarCustomization.Current.For(plan.Key);
        _customizationRevision = ToolbarCustomization.Revision;
        InvalidateLabelItems();
    }

    internal bool SetLabelLayout(ToolbarLayout layout)
    {
        int revision = ToolbarCustomization.Revision;
        if (ReferenceEquals(_labelLayout, layout) && _customizationRevision == revision) return false;
        _labelLayout = layout;
        _customizationRevision = revision;
        if (UsesLabelPlan)
        {
            ActionInputsRevision++;
            InvalidateActionFit();
        }
        else InvalidateLabelItems();
        return true;
    }

    private void InvalidateLabelItems()
    {
        _legacyLabelItems = null;
        _spacePlan = null;
        _resetSpaceStep = true;
        InvalidateLabelWidths();
    }

    internal void InvalidateLabelWidths()
    {
        if (MeasuringActions) return;
        ActionInputsRevision++;
        InvalidateActionMetrics();
    }

    internal void InvalidateActionMetrics()
    {
        if (MeasuringActions) return;
        // A style or focus change can invalidate the measurements without changing the offered actions.
        _actionWidths = null;
        InvalidateActionFit();
    }

    private void InvalidateActionFit()
    {
        LayoutRevision++;
        DirectHost?.InvalidateMeasure();
        InvalidateMeasure();
    }

    private static bool IsCompactLabel(Control item) => item.Classes.Contains(CompactLabelClass);

    private Dictionary<Control, int> GetLegacyLabelItems()
    {
        var labelled = GeneratedItems.Where(ToolbarBarPresenter.IsLabelled);
        Control[] ranked = (PrioritizedOverflow ? labelled.OrderBy(GetOverflowPriority) : labelled).ToArray();
        return ranked.Select((item, index) => (Item: item, Tier: CompactLabelTier - index * CompactLabelTier / ranked.Length))
            .Where(entry => _labelLayout.LabelFor(WorkViewElement.GetId(entry.Item)) != ToolbarItemLabel.Text)
            .ToDictionary(entry => entry.Item, entry => entry.Tier);
    }

    internal ActionWidth[] GetActionWidths(double scale)
    {
        if (_actionWidths != null && _labelMeasureScale == scale) return _actionWidths;
        _labelMeasureScale = scale;
        _narrowedInlineWidths.Clear();
        _spacePlanKey = _legacyNeedsKey = null;
        if (!UsesLabelPlan) _legacyLabelItems ??= GetLegacyLabelItems();
        var widths = new ActionWidth[GeneratedItems.Length];
        for (int i = 0; i < widths.Length; i++)
        {
            Control item = GeneratedItems[i];
            if (!item.IsVisible || IsOmitted(item)) continue;
            bool adaptive = UsesLabelPlan ? CanCustomizeLabel(item) : _legacyLabelItems!.ContainsKey(item);
            // Use each real inline template, including segment and flyout styling.
            bool reduced = item.Classes.Contains(ActionToolBarPanel.ReducedPseudoClass);
            bool compact = IsCompactLabel(item);
            if (reduced) ActionToolBarPanel.MarkReduced(item, false);
            if (adaptive) item.Classes.Set(CompactLabelClass, false);
            item.Measure(Size.Infinity);
            double text = item.DesiredSize.Width;
            double icon = text;
            if (adaptive)
            {
                item.Classes.Set(CompactLabelClass, true);
                item.Measure(Size.Infinity);
                icon = item.DesiredSize.Width;
                item.Classes.Set(CompactLabelClass, compact);
            }
            if (reduced) ActionToolBarPanel.MarkReduced(item, true);
            widths[i] = new(text, icon, adaptive);
        }
        return _actionWidths = widths;
    }

    internal ToolbarSpacePlan GetSpacePlan(ActionWidth[] widths, double moreWidth)
    {
        var key = (LayoutRevision, moreWidth);
        if (_spacePlanKey == key && _spacePlan != null) return _spacePlan;
        var items = new ToolbarSpaceItem[widths.Length];
        for (int i = 0; i < items.Length; i++)
        {
            Control item = GeneratedItems[i];
            if (!item.IsVisible || IsOmitted(item)) continue;
            string? id = WorkViewElement.GetId(item);
            ToolbarItemChoice? choice = id == null ? null : _labelLayout.Choice(id);
            var (labelClass, rank) = _labelPlan!.RankOf(id);
            ToolbarSpaceMode mode = IsRequiredInline(item) ? ToolbarSpaceMode.Required
                : ToolBar.GetOverflowMode(item) != OverflowMode.Always ? ToolbarSpaceMode.Optional
                : item.GetValue(PreferOverflowProperty) ? ToolbarSpaceMode.Preferred : ToolbarSpaceMode.Menu;
            items[i] = new(widths[i].Icon, widths[i].Text, GetGroup(item),
                item.Classes.Contains(ActionToolBarPanel.SegmentClass), mode, PrioritizedOverflow ? GetOverflowPriority(item) : i,
                labelClass, rank, widths[i].Adaptive ? _labelLayout.LabelFor(id) : ToolbarItemLabel.Icon, choice?.Pinned == true);
        }
        ToolbarSpacePlan plan = ToolbarSpacePlan.Build(items, moreWidth, ActionToolBarPanel.ItemGap, ActionToolBarPanel.GroupGap,
            _labelPlan!.ShowIconsBeforeLabels);
        _spacePlan = plan;
        _spacePlanKey = key;
        return plan;
    }

    internal void ApplySpaceLabels(ToolbarSpacePlan plan, double width, bool[] shown, bool[] labelled,
        bool[] returning, double reentryMargin)
    {
        // Header width probes may build a plan, but only a fit can advance the applied step.
        int previous = !_resetSpaceStep && _appliedSpacePlan is { } applied && applied.Steps.SequenceEqual(plan.Steps)
            ? SpaceStep : plan.Steps.Count;
        SpaceStep = plan.Resolve(width, previous);
        _appliedSpacePlan = plan;
        _resetSpaceStep = false;
        plan.Project(SpaceStep, width, shown, labelled, returning, reentryMargin);
        for (int i = 0; i < GeneratedItems.Length; i++)
        {
            Control item = GeneratedItems[i];
            bool compact = _actionWidths![i].Adaptive && !labelled[i];
            item.Classes.Set(CompactLabelClass, compact);
            ToolbarBarPresenter.UpdateIconOnlyName(item, compact);
        }
    }

    internal bool HasUnplacedCoreAction(bool[] shown)
    {
        foreach (ToolbarSpaceStep step in Steps)
        {
            if (step.Operation == ToolbarSpaceOperation.Show && !shown[step.Item]
                && _labelPlan!.RankOf(WorkViewElement.GetId(GeneratedItems[step.Item])).Class == ToolbarLabelClass.Core)
                return true;
        }
        return false;
    }

    internal bool CanCustomizeLabel(Control item) => GetPanelSlot(item) == ToolBarPanelSlot.None
        && ToolbarBarPresenter.IsLabelled(item) && !item.Classes.Contains("icon-only")
        && (_labelPlan == null || _labelPlan.RankOf(WorkViewElement.GetId(item)).Class != ToolbarLabelClass.Never);

    internal static void ClearCompactLabel(Control item) => item.Classes.Set(CompactLabelClass, false);

    // Existing bars retain their whole-row tiers until they have an explicit space plan.
    internal bool HasLegacyLabelItems => _legacyLabelItems is { Count: > 0 };

    internal void ApplyLegacyLabels(double width, double moreWidth, ActionWidth[] widths)
    {
        if (!HasLegacyLabelItems) { _legacyLabelTier = 0; return; }
        var key = (LayoutRevision, moreWidth);
        if (_legacyNeedsKey != key)
        {
            for (int tier = 0; tier < _legacyLabelNeeds.Length; tier++)
            {
                double need = 0;
                Control? previous = null;
                int menu = 0;
                double singleWidth = 0;
                for (int i = 0; i < widths.Length; i++)
                {
                    Control item = GeneratedItems[i];
                    if (!item.IsVisible || IsOmitted(item)) continue;
                    bool compact = tier >= _legacyLabelItems!.GetValueOrDefault(item, int.MaxValue);
                    double itemWidth = compact ? widths[i].Icon : widths[i].Text;
                    if (!IsRequiredInline(item) && ToolBar.GetOverflowMode(item) == OverflowMode.Always
                        && !item.GetValue(PreferOverflowProperty))
                    {
                        menu++;
                        singleWidth = IsExplicitMenuAction(item) ? moreWidth : itemWidth + ActionToolBarPanel.ItemGap;
                        continue;
                    }
                    need += ActionToolBarPanel.LeadingGap(previous, item) + itemWidth;
                    previous = item;
                }
                _legacyLabelNeeds[tier] = need + (menu > 1 ? ActionOverflowLayout.MenuSlot(true, need, moreWidth)
                    : menu == 1 ? singleWidth : 0);
            }
            _legacyNeedsKey = key;
        }
        if (double.IsFinite(width)) _legacyLabelTier = ToolbarLabelTiers.Resolve(width, _legacyLabelTier, _legacyLabelNeeds);
        foreach (var (item, compactFrom) in _legacyLabelItems!)
            item.Classes.Set(CompactLabelClass, _legacyLabelTier >= compactFrom);
    }

    internal static double FittedActionWidth(Control item, ActionWidth width) =>
        IsCompactLabel(item) ? width.Icon : width.Text;

    internal bool CanCompactSingleAction(Control item, ActionWidth width) => width.Adaptive
        && _labelLayout.LabelFor(WorkViewElement.GetId(item)) != ToolbarItemLabel.Text;

    internal static void CompactSingleAction(Control item)
    {
        item.Classes.Set(CompactLabelClass, true);
        ToolbarBarPresenter.UpdateIconOnlyName(item, true);
    }

    // Record the mounted variant and let the dispatcher coalesce a new fit.
    internal bool RecordInlineActionWidths(bool includeNarrower)
    {
        if (_actionWidths is not { } widths) return false;
        bool changed = false;
        for (int i = 0; i < widths.Length; i++)
        {
            Control item = GeneratedItems[i];
            if (!item.IsVisible || IsOmitted(item) || item.Classes.Contains(ActionToolBarPanel.ReducedPseudoClass)) continue;
            double actual = item.DesiredSize.Width;
            ActionWidth old = widths[i];
            double difference = actual - FittedActionWidth(item, old);
            if (actual <= 0 || Math.Abs(difference) <= ActionToolBarPanel.SlotTolerance
                || !includeNarrower && difference < 0) continue;
            bool icon = old.Adaptive && IsCompactLabel(item);
            // Once an inline variant has supplied a smaller width, retain later increases until
            // the natural widths are invalidated. Alternating templates cannot refit indefinitely.
            if (difference < 0 && !_narrowedInlineWidths.Add((i, icon))) continue;
            widths[i] = !old.Adaptive ? new(actual, actual, false)
                : icon ? old with { Icon = actual } : old with { Text = actual };
            changed = true;
        }
        if (changed) LayoutRevision++;
        return changed;
    }
}
