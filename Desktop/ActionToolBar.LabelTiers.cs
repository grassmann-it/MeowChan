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
    private const string CompactLabelClass = "bar-label-compact";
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
    internal bool CanBackfillStep(int index) => _appliedSpacePlan?.CanBackfillStep(SpaceStep, index) == true;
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

    internal ActionWidth[] GetActionWidths(double scale)
    {
        if (_actionWidths != null && _labelMeasureScale == scale) return _actionWidths;
        _labelMeasureScale = scale;
        _spacePlanKey = null;
        var widths = new ActionWidth[GeneratedItems.Length];
        _estimatedWidths = new bool[widths.Length];
        for (int i = 0; i < widths.Length; i++)
        {
            Control item = GeneratedItems[i];
            if (!item.IsVisible || IsOmitted(item)) continue;
            bool adaptive = UsesLabelPlan && HasAdaptiveLabel(item);
            bool inline = item.IsAttachedToVisualTree() && item.GetVisualParent() is ActionToolBarPanel;
            _estimatedWidths[i] = !inline;
            widths[i] = inline ? MeasureInlineVariants(item, adaptive) : EstimateInlineVariants(item, adaptive);
        }
        return _actionWidths = widths;
    }

    private static ActionWidth MeasureInlineVariants(Control item, bool adaptive)
    {
        Control face = LabelTarget(item);
        bool compact = IsCompactLabel(face);
        if (adaptive) face.Classes.Set(CompactLabelClass, false);
        item.Measure(Size.Infinity);
        double text = item.DesiredSize.Width;
        if (!adaptive) return new(text, text, false);

        face.Classes.Set(CompactLabelClass, true);
        item.Measure(Size.Infinity);
        double icon = item.DesiredSize.Width;
        if (!compact)
        {
            face.Classes.Set(CompactLabelClass, false);
            item.Measure(Size.Infinity);
        }
        return new(text, icon, true);
    }

    private static ActionWidth EstimateInlineVariants(Control item, bool adaptive)
    {
        if (item is SidebarToggleGroup group)
        {
            double textSum = 0, iconSum = 0;
            foreach (Control child in group.Children.Where(child => child.IsVisible))
            {
                ActionWidth size = EstimateInlineVariants(child, adaptive);
                textSum += size.Text;
                iconSum += size.Icon;
            }
            return new(WithMargin(textSum), WithMargin(iconSum), adaptive);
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
        string?[] ids = GeneratedItems.Select(item => WorkViewElement.GetId(LabelTarget(item))).ToArray();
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
            dependencies, labels.CompactRequiredLabels, OverflowContextMenu != null, labels.AllowBackfill);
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
                _previousLabels[i] = DirectHost?.Children.Contains(item) == true && !IsCompactLabel(LabelTarget(item));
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
            Control face = LabelTarget(GeneratedItems[i]);
            bool compact = _actionWidths![i].Adaptive && !labelled[i];
            face.Classes.Set(CompactLabelClass, compact);
            ToolbarBarPresenter.UpdateIconOnlyName(face, compact);
        }
    }

    internal bool CanCustomizeLabel(Control item) => HasAdaptiveLabel(item)
        && _labelPlan?.RankOf(WorkViewElement.GetId(LabelTarget(item))).Class != ToolbarLabelClass.Never;

    private static bool HasAdaptiveLabel(Control item)
    {
        if (GetPanelSlot(item) != ToolBarPanelSlot.None) return false;
        Control face = LabelTarget(item);
        return ToolbarBarPresenter.IsLabelled(face) && !face.Classes.Contains("icon-only");
    }

    // A standalone disclosure group has one width in the row, with the label on its member.
    private static Control LabelTarget(Control item) =>
        item is SidebarToggleGroup { Children: [var button] } && GetPanelSlot(item) == ToolBarPanelSlot.None ? button : item;

    // Measure newly attached templates before settling the projection. Each estimate can
    // queue one correction, including when a previous correction just brought it inline.
    internal bool RecordInlineActionWidths(double slot, bool exceedsSlot)
    {
        if (_actionWidths is not { } widths || DirectHost is not { } host) return false;
        bool changed = false, correctedEstimate = false;
        for (int i = 0; i < widths.Length; i++)
        {
            Control item = GeneratedItems[i];
            if (!item.IsVisible || !host.Children.Contains(item) || !item.IsAttachedToVisualTree()) continue;
            ActionWidth old = widths[i];
            bool wasEstimated = _estimatedWidths![i];
            ActionWidth actual;
            if (wasEstimated)
            {
                actual = MeasureInlineVariants(item, old.Adaptive);
                _estimatedWidths[i] = false;
            }
            else
            {
                double width = item.DesiredSize.Width;
                actual = !old.Adaptive ? new(width, width, false)
                    : IsCompactLabel(LabelTarget(item)) ? old with { Icon = width } : old with { Text = width };
            }
            if (Math.Abs(actual.Text - old.Text) <= ActionToolBarPanel.SlotTolerance
                && Math.Abs(actual.Icon - old.Icon) <= ActionToolBarPanel.SlotTolerance) continue;
            widths[i] = actual;
            changed = true;
            correctedEstimate |= wasEstimated;
        }
        if (!changed) return false;
        _spacePlanKey = null;
        // A later template or visibility change can make the current row wider than its slot.
        // Refit when a measured width changed again and the current projection would clip.
        if (!correctedEstimate && !exceedsSlot && _inlineCorrection == (LayoutRevision, slot)) return false;
        _inlineCorrection = (++LayoutRevision, slot);
        return true;
    }
}
