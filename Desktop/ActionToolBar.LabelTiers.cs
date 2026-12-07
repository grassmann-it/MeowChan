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
    private double _labelMoreWidth;
    internal bool MeasuringActions { get; set; }

    internal bool UsesLabelTiers => _tierItems != null;
    internal int LabelTier { get; private set; }
    internal double LabelDecisionWidth { get; private set; } = double.PositiveInfinity;
    internal IReadOnlyList<double> LabelNeeds => _labelNeeds;

    internal void UseLabelTiers(params (Control Item, int CompactFrom)[] items)
    {
        if (_tierItems != null)
            foreach (var (item, _) in _tierItems)
                if (item is SidebarToggleGroup group)
                    foreach (Control segment in group.Children) segment.PropertyChanged -= OnLabelSegmentChanged;
        _tierItems = items;
        foreach (var (item, _) in items)
            if (item is SidebarToggleGroup group)
                foreach (Control segment in group.Children) segment.PropertyChanged += OnLabelSegmentChanged;
        InvalidateLabelItems();
    }

    private void OnLabelSegmentChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (IsActionSizeProperty(e.Property))
            InvalidateLabelWidths();
    }

    internal bool SetLabelMinimum(ToolbarLabels labels)
    {
        int minimum = labels == ToolbarLabels.Icons ? CompactLabelTier : 0;
        if (_minimumLabelTier == minimum) return false;
        _minimumLabelTier = minimum;
        InvalidateActionFit();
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
        if (MeasuringActions) return;
        _tierWidths = null;
        InvalidateActionFit();
    }

    private void InvalidateActionFit()
    {
        LayoutRevision++;
        DirectHost?.InvalidateMeasure();
        InvalidateMeasure();
    }

    private void ApplyLabelTier(int tier, (Control Item, int CompactFrom)[] items)
    {
        foreach (var (item, compactFrom) in items)
            SetCompactLabel(item, tier >= compactFrom);
    }

    private static void SetCompactLabel(Control item, bool compact)
    {
        if (item is SidebarToggleGroup sidebars) sidebars.ShowLabels = !compact;
        else item.Classes.Set(CompactLabelClass, compact);
    }

    private (Control Item, int CompactFrom)[] GetLabelItems()
    {
        if (_tierItems != null) return _tierItems;
        var labelled = GeneratedItems.Where(ToolbarBarPresenter.IsLabelled);
        Control[] ranked = (PrioritizedOverflow ? labelled.OrderBy(GetOverflowPriority) : labelled).ToArray();
        return ranked.Select((item, index) => (item, CompactLabelTier - index * CompactLabelTier / ranked.Length)).ToArray();
    }

    private double[,] MeasureLabelWidths((Control Item, int CompactFrom)[] items)
    {
        int tiers = items.Length == 0 ? 1 : _labelNeeds.Length;
        var widths = new double[tiers, GeneratedItems.Length];
        var compactTiers = items.Length == 0 ? null : items.ToDictionary(entry => entry.Item, entry => entry.CompactFrom);
        for (int i = 0; i < GeneratedItems.Length; i++)
        {
            Control item = GeneratedItems[i];
            if (!item.IsVisible || IsOmitted(item)) continue;
            int compactFrom = compactTiers?.GetValueOrDefault(item, tiers) ?? tiers;
            // Read the two inline presentations with their real templates, including
            // the padding and segment styling that differ from the popup.
            bool reduced = item.Classes.Contains(ActionToolBarPanel.ReducedPseudoClass);
            if (reduced) ActionToolBarPanel.MarkReduced(item, false);
            if (compactFrom < tiers) SetCompactLabel(item, false);
            item.Measure(Size.Infinity);
            double fullWidth = item.DesiredSize.Width;
            double compactWidth = fullWidth;
            if (compactFrom < tiers)
            {
                SetCompactLabel(item, true);
                item.Measure(Size.Infinity);
                compactWidth = item.DesiredSize.Width;
                SetCompactLabel(item, LabelTier >= compactFrom);
            }
            if (reduced) ActionToolBarPanel.MarkReduced(item, true);
            for (int tier = 0; tier < tiers; tier++)
                widths[tier, i] = tier >= compactFrom ? compactWidth : fullWidth;
        }
        return widths;
    }

    private void UpdateLabelNeeds(double[,] widths, double moreWidth)
    {
        _labelMoreWidth = moreWidth;
        Array.Clear(_labelNeeds);
        for (int tier = 0; tier < widths.GetLength(0); tier++)
        {
            double need = 0;
            Control? previous = null;
            int menu = 0;
            double singleWidth = 0;
            for (int i = 0; i < GeneratedItems.Length; i++)
            {
                Control item = GeneratedItems[i];
                if (!item.IsVisible || IsOmitted(item)) continue;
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
    }

    private double[,] GetActionWidths(double scale, double moreWidth)
    {
        _labelItems ??= GetLabelItems();
        if (_tierWidths == null || _labelMeasureScale != scale)
        {
            _labelMeasureScale = scale;
            _tierWidths = MeasureLabelWidths(_labelItems);
            UpdateLabelNeeds(_tierWidths, moreWidth);
        }
        else if (_labelMoreWidth != moreWidth) UpdateLabelNeeds(_tierWidths, moreWidth);
        return _tierWidths;
    }

    internal double[,] MeasureActionWidths(double width, double scale, double moreWidth, out int widthTier)
    {
        double[,] widths = GetActionWidths(scale, moreWidth);
        LabelDecisionWidth = width;
        widthTier = 0;
        if (_labelItems is { Length: > 0 } items)
        {
            int tier = double.IsFinite(width)
                ? ToolbarLabelTiers.Resolve(width, LabelTier, _labelNeeds, _minimumLabelTier)
                : Math.Max(LabelTier, _minimumLabelTier);
            // Apply once on a change, or when the set of label-bearing actions has changed.
            if (tier != LabelTier || _appliedLabelItems != items) ApplyLabelTier(tier, items);
            _appliedLabelItems = items;
            LabelTier = tier;
            widthTier = Math.Min(tier, CompactLabelTier);
        }
        return widths;
    }

    // A control's real inline width can grow after the fit was calculated.
    // Keep the observed width for every tier that uses that same presentation.
    internal bool RecordWiderInlineActions()
    {
        if (_tierWidths is not { } widths || _labelItems is not { } labels) return false;
        int tierCount = widths.GetLength(0);
        int tier = Math.Min(LabelTier, tierCount - 1);
        bool changed = false;
        for (int i = 0; i < GeneratedItems.Length; i++)
        {
            Control item = GeneratedItems[i];
            if (!item.IsVisible || IsOmitted(item) || item.Classes.Contains(ActionToolBarPanel.ReducedPseudoClass)) continue;
            double actual = item.DesiredSize.Width;
            if (actual <= widths[tier, i]) continue;
            int label = Array.FindIndex(labels, entry => ReferenceEquals(entry.Item, item));
            int compactFrom = label < 0 ? tierCount : labels[label].CompactFrom;
            bool compact = tier >= compactFrom;
            int firstTier = compact ? compactFrom : 0;
            int lastTier = compact ? tierCount - 1 : compactFrom - 1;
            for (int j = firstTier; j <= lastTier; j++)
                widths[j, i] = actual;
            changed = true;
        }
        if (!changed) return false;
        UpdateLabelNeeds(widths, _labelMoreWidth);
        LayoutRevision++;
        return true;
    }

    private (Control Item, int CompactFrom)[]? _labelItems;
    private (Control Item, int CompactFrom)[]? _appliedLabelItems;
}
