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
    private readonly double[] _labelNeeds = new double[CompactLabelTier + 1];
    private (Control Item, int CompactFrom)[]? _tierItems;
    private double[,]? _tierWidths;
    private int _minimumLabelTier;
    private double _labelMeasureScale;
    private double _tierMoreWidth;

    internal bool UsesLabelTiers => _tierItems != null;
    internal int LabelTier { get; private set; }
    internal double LabelDecisionWidth { get; private set; } = double.PositiveInfinity;
    internal IReadOnlyList<double> LabelNeeds => _labelNeeds;

    internal void UseLabelTiers(params (Control Item, int CompactFrom)[] items)
    {
        _tierItems = items;
        foreach (var (item, _) in items)
            if (item is SidebarToggleGroup group)
                foreach (Control segment in group.Children) segment.PropertyChanged += OnLabelSegmentChanged;
        InvalidateLabelItems();
    }

    private void OnLabelSegmentChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty || e.Property == ContentControl.ContentProperty
            || e.Property == ContentControl.ContentTemplateProperty)
            InvalidateLabelWidths();
    }

    internal bool SetLabelMinimum(ToolbarLabels labels)
    {
        int minimum = labels == ToolbarLabels.Icons ? CompactLabelTier : 0;
        if (_minimumLabelTier == minimum) return false;
        _minimumLabelTier = minimum;
        InvalidateLabelWidths();
        return true;
    }

    internal long LayoutRevision { get; private set; }

    private void InvalidateLabelItems()
    {
        _labelItems = null;
        InvalidateLabelWidths();
    }

    internal void InvalidateLabelWidths()
    {
        _tierWidths = null;
        LayoutRevision++;
        DirectHost?.InvalidateMeasure();
        InvalidateMeasure();
    }

    private void ApplyLabelTier(int tier, (Control Item, int CompactFrom)[] items)
    {
        foreach (var (item, compactFrom) in items)
        {
            bool compact = tier >= compactFrom;
            if (item is SidebarToggleGroup sidebars) sidebars.ShowLabels = !compact;
            else item.Classes.Set(CompactLabelClass, compact);
        }
    }

    private (Control Item, int CompactFrom)[] GetLabelItems()
    {
        if (_tierItems != null) return _tierItems;
        var labelled = GeneratedItems.Where(ToolbarBarPresenter.IsLabelled);
        Control[] ranked = (PrioritizedOverflow ? labelled.OrderBy(GetOverflowPriority) : labelled).ToArray();
        return ranked.Select((item, index) => (item, CompactLabelTier - index * CompactLabelTier / ranked.Length)).ToArray();
    }

    private void MeasureLabelWidths((Control Item, int CompactFrom)[] items)
    {
        var widths = new double[_labelNeeds.Length, GeneratedItems.Length];
        double moreWidth = _tierMoreWidth = MoreWidth();
        for (int tier = 0; tier < _labelNeeds.Length; tier++)
        {
            ApplyLabelTier(tier, items);
            double need = 0;
            Control? previous = null;
            int menu = 0;
            double singleWidth = 0;
            for (int i = 0; i < GeneratedItems.Length; i++)
            {
                Control item = GeneratedItems[i];
                if (!item.IsVisible || IsOmitted(item)) continue;
                // An item's popup presentation has different padding and shows its label.
                // Probe its inline styling without moving it or touching More.
                bool reduced = item.Classes.Contains(ActionToolBarPanel.ReducedPseudoClass);
                if (reduced) ActionToolBarPanel.MarkReduced(item, false);
                item.Measure(Size.Infinity);
                widths[tier, i] = item.DesiredSize.Width;
                if (reduced) ActionToolBarPanel.MarkReduced(item, true);
                if (!IsRequiredInline(item) && ToolBar.GetOverflowMode(item) == OverflowMode.Always
                    && !item.GetValue(PreferOverflowProperty))
                {
                    menu++;
                    singleWidth = IsExplicitMenuAction(item) ? moreWidth : widths[tier, i] + ActionToolBarPanel.ItemGap;
                    continue;
                }
                need += ActionToolBarPanel.LeadingGap(previous, item) + widths[tier, i];
                previous = item;
            }
            _labelNeeds[tier] = need + (menu > 1 ? ActionOverflowLayout.MenuSlot(true, need, moreWidth) : menu == 1 ? singleWidth : 0);
        }
        _tierWidths = widths;
    }

    internal double TierDecisionWidth(int itemIndex) =>
        _tierWidths![Math.Min(LabelTier, CompactLabelTier), itemIndex];

    private double CompactDecisionWidth(int itemIndex, Control item) =>
        _tierWidths is { } widths ? widths[CompactLabelTier, itemIndex] : ActionToolBarPanel.DecisionWidth(item);

    internal bool PrepareLabelProjection(ActionToolBarPanel panel, double width)
    {
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        _labelItems ??= GetLabelItems();
        if (_labelItems.Length == 0) return false;
        bool remeasure = _tierWidths == null || _labelMeasureScale != scale;
        if (remeasure)
        {
            _labelMeasureScale = scale;
            MeasureLabelWidths(_labelItems);
        }
        int tier = double.IsFinite(width)
            ? ToolbarLabelTiers.Resolve(width, LabelTier, _labelNeeds, _minimumLabelTier)
            : Math.Max(LabelTier, _minimumLabelTier);
        if (remeasure || tier != LabelTier) ApplyLabelTier(tier, _labelItems!);
        LabelTier = tier;
        LabelDecisionWidth = width;
        panel.PrepareTieredActions(this, _tierWidths!, _tierMoreWidth);
        return true;
    }

    private (Control Item, int CompactFrom)[]? _labelItems;
}
