using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.WorkViews;
using Ursa.Controls;

namespace MeowChan.Desktop;

public sealed partial class ActionToolBar
{
    private const int CompactLabelTier = 3;
    private readonly double[] _labelNeeds = new double[CompactLabelTier + 1];
    private (Control Item, int CompactFrom)[]? _tierItems;
    private double[,]? _tierWidths;
    private int _minimumLabelTier;
    private double _labelMeasureScale;

    internal bool UsesLabelTiers => _tierItems != null;
    internal int LabelTier { get; private set; }
    internal double LabelDecisionWidth { get; private set; } = double.PositiveInfinity;
    internal double LabelMoreWidth { get; private set; }
    internal IReadOnlyList<double> LabelNeeds => _labelNeeds;

    internal void UseLabelTiers(params (Control Item, int CompactFrom)[] items)
    {
        _tierItems = items;
        foreach (var (item, _) in items)
            if (item is SidebarToggleGroup group)
                foreach (Control segment in group.Children) segment.PropertyChanged += OnLabelSegmentChanged;
        ActualThemeVariantChanged += (_, _) => InvalidateLabelWidths();
        Theming.ThemeRuntime.FollowApplied(this, InvalidateLabelWidths);
        InvalidateLabelWidths();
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

    internal void InvalidateLabelWidths()
    {
        if (!UsesLabelTiers) return;
        _tierWidths = null;
        DirectHost?.InvalidateMeasure();
        InvalidateMeasure();
    }

    private void ApplyLabelTier(int tier)
    {
        foreach (var (item, compactFrom) in _tierItems!)
        {
            bool compact = tier >= compactFrom;
            if (item is SidebarToggleGroup sidebars) sidebars.ShowLabels = !compact;
            else item.Classes.Set(ToolbarBarPresenter.IconsOnlyClass, compact);
        }
    }

    private void MeasureLabelWidths()
    {
        var widths = new double[_labelNeeds.Length, GeneratedItems.Length];
        LabelMoreWidth = MoreWidth();
        for (int tier = 0; tier < _labelNeeds.Length; tier++)
        {
            ApplyLabelTier(tier);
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
                if (!IsRequiredInline(item) && ToolBar.GetOverflowMode(item) == OverflowMode.Always)
                {
                    menu++;
                    singleWidth = widths[tier, i] + ActionToolBarPanel.ItemGap;
                    continue;
                }
                need += ActionToolBarPanel.LeadingGap(previous, item) + widths[tier, i];
                previous = item;
            }
            double menuWidth = HasOverflow(menu) ? LabelMoreWidth : menu == 1 ? singleWidth : 0;
            _labelNeeds[tier] = Math.Ceiling(need + menuWidth);
        }
        _tierWidths = widths;
    }

    internal double TierDecisionWidth(int itemIndex) =>
        _tierWidths![Math.Min(LabelTier, CompactLabelTier), itemIndex];

    protected override Size MeasureOverride(Size availableSize)
    {
        if (UsesLabelTiers)
        {
            ApplyTemplate();
            double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            bool remeasure = _tierWidths == null || _labelMeasureScale != scale;
            if (remeasure)
            {
                _labelMeasureScale = scale;
                MeasureLabelWidths();
            }
            int tier = double.IsFinite(availableSize.Width)
                ? ToolbarLabelTiers.Resolve(availableSize.Width, LabelTier, _labelNeeds, _minimumLabelTier)
                : Math.Max(LabelTier, _minimumLabelTier);
            if (remeasure || tier != LabelTier) ApplyLabelTier(tier);
            bool projectionChanged = remeasure || tier != LabelTier || LabelDecisionWidth != availableSize.Width;
            LabelTier = tier;
            LabelDecisionWidth = availableSize.Width;
            if (projectionChanged && DirectHost is { } panel)
            {
                // Commit More before Ursa measures its presenter and the overflow toggle.
                panel.PrepareTieredActions(this);
                panel.InvalidateMeasure();
            }
        }
        return base.MeasureOverride(availableSize);
    }
}
