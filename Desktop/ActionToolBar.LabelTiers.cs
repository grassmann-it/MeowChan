using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop.Localization;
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
    private bool[]? _estimatedWidths;
    private (long Revision, double Width)? _inlineCorrection;
    private bool[] _previousLabels = Array.Empty<bool>();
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
    internal double LabelBudget { get; private set; }
    internal double ProjectedActionWidth { get; private set; }
    internal double UnusedWidth => LabelDecisionWidth - ProjectedActionWidth;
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
        _spacePlanKey = _legacyNeedsKey = null;
        var widths = new ActionWidth[GeneratedItems.Length];
        _estimatedWidths = new bool[widths.Length];
        if (!UsesLabelPlan) _legacyLabelItems ??= GetLegacyLabelItems();
        for (int i = 0; i < widths.Length; i++)
        {
            Control item = GeneratedItems[i];
            if (!item.IsVisible || IsOmitted(item)) continue;
            bool adaptive = UsesLabelPlan ? CanCustomizeLabel(item) : _legacyLabelItems!.ContainsKey(item);
            bool inline = item.IsAttachedToVisualTree() && item.GetVisualParent() is ActionToolBarPanel;
            _estimatedWidths[i] = !inline;
            widths[i] = inline ? MeasureInlineVariants(item, adaptive) : EstimateInlineVariants(item, adaptive);
        }
        return _actionWidths = widths;
    }

    private static ActionWidth MeasureInlineVariants(Control item, bool adaptive)
    {
        bool compact = IsCompactLabel(item);
        if (adaptive) item.Classes.Set(CompactLabelClass, false);
        item.Measure(Size.Infinity);
        double text = item.DesiredSize.Width;
        if (!adaptive) return new(text, text, false);

        item.Classes.Set(CompactLabelClass, true);
        item.Measure(Size.Infinity);
        double icon = item.DesiredSize.Width;
        if (!compact)
        {
            item.Classes.Set(CompactLabelClass, false);
            item.Measure(Size.Infinity);
        }
        return new(text, icon, true);
    }

    private static ActionWidth EstimateInlineVariants(Control item, bool adaptive)
    {
        if (item is SidebarToggleGroup group)
        {
            double segments = group.Children.Where(child => child.IsVisible).Sum(child => EstimateInlineVariants(child, false).Text);
            double width = WithMargin(segments);
            return new(width, width, false);
        }

        double icon = WorkspaceMetrics.InputHeight;
        double text = icon;
        if (item is TemplatedControl control)
        {
            var face = (control as ContentControl)?.Content as IconLabel;
            TextBlock? label = face?.Label;
            string? caption = label?.Text ?? (control as ContentControl)?.Content as string
                ?? (control as SelectingItemsControl)?.SelectedItem?.ToString();
            double fontSize = label?.FontSize ?? control.FontSize;
            bool hasIcon = face != null || control is Button button && IconButtons.KeyOf(button) != null;
            double slot = face?.SlotWidth ?? IconLabel.SlotForFont(fontSize);
            double gap = face?.LabelGap ?? WorkspaceMetrics.IconTextGap;
            bool menu = ShowsFlyoutChevron(item);
            double tail = face?.Children.LastOrDefault() is IconGlyph trailing ? trailing.SlotSize + gap
                : menu ? WorkspaceMetrics.ChevronNormal + gap : 0;
            double padding = control.Padding.Left + control.Padding.Right
                + control.BorderThickness.Left + control.BorderThickness.Right;
            icon = face != null && menu ? WorkspaceMetrics.InputHeight + WorkspaceMetrics.ChevronCompact
                : Math.Max(icon, slot + (menu ? WorkspaceMetrics.ChevronCompact + gap : tail));
            if (!string.IsNullOrEmpty(caption) && (adaptive || !control.Classes.Contains("icon-only")))
            {
                var typeface = new Typeface(label?.FontFamily ?? control.FontFamily, label?.FontStyle ?? control.FontStyle,
                    label?.FontWeight ?? control.FontWeight, label?.FontStretch ?? control.FontStretch);
                double captionWidth = new FormattedText(caption, Texts.Culture, label?.FlowDirection ?? control.FlowDirection,
                    typeface, fontSize, label?.Foreground ?? control.Foreground).WidthIncludingTrailingWhitespace;
                double inset = face == null ? 0 : face.LabelInset.Left + face.LabelInset.Right;
                text = Math.Max(text, Math.Ceiling(captionWidth + (hasIcon ? slot + gap : 0) + inset + tail + padding));
            }
        }
        return new(WithMargin(text), WithMargin(adaptive ? icon : text), adaptive);

        double WithMargin(double estimate)
        {
            double width = double.IsNaN(item.Width) ? estimate : item.Width;
            return Math.Max(0, Math.Clamp(width, item.MinWidth, Math.Max(item.MinWidth, item.MaxWidth))
                + item.Margin.Left + item.Margin.Right);
        }
    }

    internal ToolbarSpacePlan GetSpacePlan(ActionWidth[] widths, double moreWidth)
    {
        var key = (LayoutRevision, moreWidth);
        if (_spacePlanKey == key && _spacePlan != null) return _spacePlan;
        var items = new ToolbarSpaceItem[widths.Length];
        string?[] ids = GeneratedItems.Select(WorkViewElement.GetId).ToArray();
        ToolbarLabelPlan labels = _labelPlan!;
        for (int i = 0; i < items.Length; i++)
        {
            Control item = GeneratedItems[i];
            if (!item.IsVisible || IsOmitted(item)) continue;
            string? id = ids[i];
            ToolbarItemChoice? choice = id == null ? null : _labelLayout.Choice(id);
            var (labelClass, rank) = labels.RankOf(id);
            ToolbarSpaceMode mode = IsRequiredInline(item) ? ToolbarSpaceMode.Required
                : ToolBar.GetOverflowMode(item) != OverflowMode.Always ? ToolbarSpaceMode.Optional
                : item.GetValue(PreferOverflowProperty) ? ToolbarSpaceMode.Preferred : ToolbarSpaceMode.Menu;
            items[i] = new(widths[i].Icon, widths[i].Text, GetGroup(item),
                item.Classes.Contains(ActionToolBarPanel.SegmentClass), mode, PrioritizedOverflow ? GetOverflowPriority(item) : i,
                labelClass, rank, widths[i].Adaptive ? _labelLayout.LabelFor(id) : ToolbarItemLabel.Icon, choice?.Pinned == true,
                Core: Array.IndexOf(labels.CoreIcons ?? Array.Empty<string>(), id) >= 0,
                Fixed: GetPanelSlot(item) != ToolBarPanelSlot.None,
                RestoreWhenAlone: mode == ToolbarSpaceMode.Menu && !IsExplicitMenuAction(item));
        }
        var dependencies = new Dictionary<int, int>();
        foreach (var (show, label) in labels.ShowAfterLabel ?? [])
        {
            int index = Array.IndexOf(ids, show);
            if (index >= 0) dependencies.Add(index, Array.IndexOf(ids, label));
        }
        ToolbarSpacePlan plan = ToolbarSpacePlan.Build(items, moreWidth, ActionToolBarPanel.ItemGap, ActionToolBarPanel.GroupGap,
            dependencies);
        _spacePlan = plan;
        _spacePlanKey = key;
        return plan;
    }

    internal void ApplySpaceLabels(ToolbarSpacePlan plan, double width, bool[] shown, bool[] labelled,
        bool[] returning, double reentryMargin)
    {
        // Header width probes may build a plan, but only a fit can advance the applied step.
        bool continuing = !_resetSpaceStep && _appliedSpacePlan is { } applied && applied.Steps.SequenceEqual(plan.Steps);
        int previous = continuing ? SpaceStep : plan.Steps.Count;
        if (_previousLabels.Length < GeneratedItems.Length) _previousLabels = new bool[GeneratedItems.Length];
        if (continuing)
        {
            for (int i = 0; i < GeneratedItems.Length; i++)
            {
                Control item = GeneratedItems[i];
                _previousLabels[i] = DirectHost?.Children.Contains(item) == true && !IsCompactLabel(item);
            }
        }
        LabelBudget = width - plan.FixedWidth;
        SpaceStep = plan.Resolve(LabelBudget, previous, reentryMargin);
        _appliedSpacePlan = plan;
        _resetSpaceStep = false;
        plan.Project(SpaceStep, LabelBudget, shown, labelled, returning, reentryMargin, continuing ? _previousLabels : null);
        ProjectedActionWidth = plan.FixedWidth + plan.WidthOf(shown, labelled);
        for (int i = 0; i < GeneratedItems.Length; i++)
        {
            Control item = GeneratedItems[i];
            bool compact = _actionWidths![i].Adaptive && !labelled[i];
            item.Classes.Set(CompactLabelClass, compact);
            ToolbarBarPresenter.UpdateIconOnlyName(item, compact);
        }
    }

    internal bool CanCustomizeLabel(Control item) => GetPanelSlot(item) == ToolBarPanelSlot.None
        && ToolbarBarPresenter.IsLabelled(item) && !item.Classes.Contains("icon-only");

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

    // Refresh estimates as soon as the real inline templates are available. A correction can
    // update the cache again, but only the first change for this revision and slot queues layout.
    internal bool RecordInlineActionWidths(double slot)
    {
        if (_actionWidths is not { } widths || DirectHost is not { } host) return false;
        bool changed = false;
        for (int i = 0; i < widths.Length; i++)
        {
            Control item = GeneratedItems[i];
            if (!item.IsVisible || !host.Children.Contains(item) || !item.IsAttachedToVisualTree()) continue;
            ActionWidth old = widths[i];
            ActionWidth actual;
            if (_estimatedWidths![i])
            {
                actual = MeasureInlineVariants(item, old.Adaptive);
                _estimatedWidths[i] = false;
            }
            else
            {
                double width = item.DesiredSize.Width;
                actual = !old.Adaptive ? new(width, width, false)
                    : IsCompactLabel(item) ? old with { Icon = width } : old with { Text = width };
            }
            if (Math.Abs(actual.Text - old.Text) <= ActionToolBarPanel.SlotTolerance
                && Math.Abs(actual.Icon - old.Icon) <= ActionToolBarPanel.SlotTolerance) continue;
            widths[i] = actual;
            changed = true;
        }
        if (!changed) return false;
        _spacePlanKey = _legacyNeedsKey = null;
        if (_inlineCorrection == (LayoutRevision, slot)) return false;
        _inlineCorrection = (++LayoutRevision, slot);
        return true;
    }
}
