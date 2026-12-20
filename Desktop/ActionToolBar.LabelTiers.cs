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

    private SidebarToggleGroup? _changedSwitches;

    internal void InvalidateSwitchWidth(SidebarToggleGroup switches)
    {
        if (MeasuringActions) return;
        _changedSwitches = switches;
        InvalidateActionFit();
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
        // Refresh the fixed group after its segment styles have settled. Other actions keep
        // both measured variants, including those currently hosted under More.
        SidebarToggleGroup? switches = _changedSwitches;
        _changedSwitches = null;
        if (_actionWidths != null && _labelMeasureScale == scale)
        {
            int index = switches == null ? -1 : Array.IndexOf(GeneratedItems, switches);
            if (switches != null && index >= 0 && index < _actionWidths.Length)
            {
                switches.Measure(Size.Infinity);
                _actionWidths = (ActionWidth[])_actionWidths.Clone();
                _actionWidths[index] = WithMeasuredVariant(switches, default);
                _spacePlanKey = null;
            }
            return _actionWidths;
        }
        _labelMeasureScale = scale;
        _spacePlanKey = null;
        var widths = new ActionWidth[GeneratedItems.Length];
        for (int i = 0; i < widths.Length; i++)
        {
            Control item = GeneratedItems[i];
            if (!item.IsVisible || IsOmitted(item)) continue;
            bool adaptive = UsesLabelPlan && HasAdaptiveLabel(item);
            bool inline = item.IsAttachedToVisualTree() && item.GetVisualParent() is ActionToolBarPanel
                && !item.Classes.Contains(ActionToolBarPanel.ReducedPseudoClass);
            ActionWidth estimate = adaptive || !inline ? EstimateInlineVariants(item, adaptive) : default;
            if (inline)
            {
                item.Measure(Size.Infinity);
                estimate = WithMeasuredVariant(item, estimate);
            }
            widths[i] = estimate;
        }
        return _actionWidths = widths;
    }

    private static ActionWidth WithMeasuredVariant(Control item, ActionWidth width)
    {
        double actual = item.DesiredSize.Width;
        if (!width.Adaptive) return new(actual, actual, false);
        Control target = LabelTarget(item);
        bool compact = IsCompactLabel(target);
        IconLabel? face = InlineLabel(target);
        // A reparented item can still have the face measured under More until
        // its inline template has picked up the compact style.
        if (face == null || compact == (face.ShowLabel && face.Label.IsVisible)) return width;
        if (compact) return width with { Icon = actual };
        // A data template can supply the menu chevron only on the first measure.
        // Include its compact slot before the first move back from the overflow.
        if (target is Button button && double.IsNaN(button.Width)
            && face.Children.LastOrDefault() is IconGlyph { Role: WorkspaceIcons.ChevronDown or WorkspaceIcons.ChevronUp })
        {
            double slot = WorkspaceMetrics.InputHeight + WorkspaceMetrics.ChevronCompact
                + button.BorderThickness.Left + button.BorderThickness.Right;
            width = width with { Icon = Math.Clamp(slot, button.MinWidth, Math.Max(button.MinWidth, button.MaxWidth))
                + button.Margin.Left + button.Margin.Right };
        }
        return width with { Text = actual };
    }

    private static IconLabel? InlineLabel(Control item) =>
        (item as ContentControl)?.Content as IconLabel ?? item.GetVisualDescendants().OfType<IconLabel>().FirstOrDefault();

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
            var face = InlineLabel(control);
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
                + control.BorderThickness.Left + control.BorderThickness.Right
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
            int prerequisite = Array.IndexOf(ids, label);
            // Only disambiguate two actions that can actually share the bar. The large reader
            // has Copy post link but no archive page actions.
            if (index >= 0 && prerequisite >= 0
                && items[prerequisite].Mode is not (ToolbarSpaceMode.Unavailable or ToolbarSpaceMode.Menu)
                && items[prerequisite].Label != ToolbarItemLabel.Icon)
                dependencies.Add(index, prerequisite);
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
    }

    internal void PresentSpaceLabels(bool[] labelled)
    {
        for (int i = 0; i < GeneratedItems.Length; i++)
        {
            Control face = LabelTarget(GeneratedItems[i]);
            bool compact = _actionWidths![i].Adaptive && !labelled[i];
            bool changed = IsCompactLabel(face) != compact;
            face.Classes.Set(CompactLabelClass, compact);
            if (changed && DirectHost?.Children.Contains(GeneratedItems[i]) == true && InlineLabel(face) is { } label)
            {
                // Styling hides the nested caption during the toolbar's own measure.
                // Refresh the entire path now, before recording the new variant's width.
                for (Visual? node = label; node != null && node != DirectHost; node = node.GetVisualParent())
                    if (node is Control control) control.InvalidateMeasure();
            }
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

    // Capture only the face already on screen. Changing the compact class to measure
    // its alternative would invalidate the live template twice at the same width.
    internal bool RecordInlineActionWidths(double measuredWidth)
    {
        ProjectedActionWidth = measuredWidth;
        if (_actionWidths is not { } widths || DirectHost is not { } host) return false;
        ActionWidth[]? measured = null;
        for (int i = 0; i < widths.Length; i++)
        {
            Control item = GeneratedItems[i];
            if (!item.IsVisible || !host.Children.Contains(item) || !item.IsAttachedToVisualTree()
                || item.Classes.Contains(ActionToolBarPanel.ReducedPseudoClass)) continue;
            ActionWidth old = widths[i];
            ActionWidth actual = WithMeasuredVariant(item, old);
            if (Math.Abs(actual.Text - old.Text) <= ActionToolBarPanel.SlotTolerance
                && Math.Abs(actual.Icon - old.Icon) <= ActionToolBarPanel.SlotTolerance) continue;
            measured ??= (ActionWidth[])widths.Clone();
            measured[i] = actual;
        }
        if (measured == null) return false;
        _actionWidths = measured;
        _spacePlanKey = null;
        return true;
    }
}
