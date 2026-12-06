using System;
using System.Collections.Generic;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;

namespace MeowChan;

// The toolbar switches trade their short labels for icons as the row narrows. Their names and hints stay available.
public sealed partial class MediaPage
{
    private readonly MediaToolbarLabels.SidebarContent _tagsLabelContent = new();
    private readonly MediaToolbarLabels.SidebarContent _mediaLabelContent = new();
    private string? _labelsKey;
    private int _toolbarLabelTier;
    private readonly double[] _toolbarLabelNeeds = new double[2];
    private readonly record struct LabelInputs(string Language, WorkView View, ToolbarLayoutSet Layouts,
        MediaTagListSide TagsSide, MediaPanelSide PanelSide, bool Shuffle, string Badge, double Scale);
    private LabelInputs? _labelInputs;

    /// <summary>Whether the filter toggle shows its text now (tests and smokes).</summary>
    internal bool FilterLabelShown => _filters.LabelVisible;

    /// <summary>Whether the tag list and media panel switches show their words now (tests and smokes).</summary>
    internal bool SidebarLabelsShown => _sidebarToggles.ShowLabels;
    internal int ToolbarLabelTier => _toolbarLabelTier;
    internal IReadOnlyList<double> ToolbarLabelNeeds => _toolbarLabelNeeds;

    private void ApplyToolbarLabels(double rowWidth)
    {
        if (!_workViewRegistered || _toolbarQuery is not { } query || _toolbarOrder is not { } order || _toolbarView is not { } view) return;
        bool shuffle = _scopedAlbum is null && Sort == MediaLibrarySort.Random && WorkViewGate.Visible(_shuffle, _workView);
        var inputs = new LabelInputs(Texts.Language, _workView, ToolbarCustomization.Current, _layout.TagListSide,
            _layout.PanelSide, shuffle, _filters.BadgeText, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
        if (_labelInputs != inputs)
        {
            MeasureToolbarLabelNeeds(query, order, view, shuffle);
            _labelInputs = inputs;
        }
        if (double.IsFinite(rowWidth))
            _toolbarLabelTier = ToolbarLabelTiers.Resolve(rowWidth, _toolbarLabelTier, _toolbarLabelNeeds);
        ApplyToolbarLabelTier(_toolbarLabelTier);
    }

    private void MeasureToolbarLabelNeeds(Control query, Control order, Control view, bool shuffle)
    {
        // Measure the full controls without the row's current narrow-width reductions.
        var layout = (_layoutButton.IsVisible, _layoutLabel.IsVisible);
        var sort = (_sort.ShowsPrefix, _sort.MinWidth, _sort.MaxWidth, _shuffle.IsVisible, _sortDirection.IsVisible);
        _layoutButton.IsVisible = WorkViewGate.Visible(_layoutButton, _workView);
        _layoutLabel.IsVisible = true;
        _shuffle.IsVisible = shuffle;
        _sortDirection.IsVisible = !shuffle;
        ApplySortPrefix(true, MediaToolbarLayout.Level.Wide);
        for (int tier = 0; tier < _toolbarLabelNeeds.Length; tier++)
        {
            ApplyToolbarLabelTier(tier);
            // The optional sidebar words use surplus room after the search field has reached its preferred width.
            double search = tier == 0 ? MediaToolbarLayout.SearchMaxWidth : MediaToolbarLayout.SearchMinWidth;
            _toolbarLabelNeeds[tier] = Math.Ceiling(search + MediaToolbarLayout.GroupGap + NaturalWidth(query) + NaturalWidth(order) + NaturalWidth(view) + NaturalWidth(_leadingSidebarToggles));
        }
        (_layoutButton.IsVisible, _layoutLabel.IsVisible) = layout;
        (_sort.ShowsPrefix, _sort.MinWidth, _sort.MaxWidth, _shuffle.IsVisible, _sortDirection.IsVisible) = sort;
    }

    private void ApplyToolbarLabelTier(int tier)
    {
        _sidebarToggles.ShowLabels = _leadingSidebarToggles.ShowLabels = tier == 0;
        _filters.LabelVisible = tier <= 1;
    }

    private void InvalidateToolbarLabelNeeds()
    {
        _labelInputs = null;
        _toolbar?.InvalidateMeasure();
    }

    private void ReapplyToolbarLabels(bool force = true)
    {
        UpdateSidebarTogglePlacement();
        ((SidebarToggleGroup)_booruMode.Parent!).Describe(_booruMode, Texts.T("media.tagList"), Texts.T("media.tagList.tip", PlatformKeyNames.Alt()));
        ((SidebarToggleGroup)_panelToggle.Parent!).Describe(_panelToggle, CommandCatalog.Label(MediaPanelKeys.ToggleCommandId),
            CommandBindings.Tooltip(MediaPanelKeys.ToggleCommandId, PanelHint()));
        string key = Texts.Language + _layout.PanelSide + _layout.TagListSide;
        if (!force && key == _labelsKey) return;
        _labelsKey = key;
        // The tag list is a tag icon (the media panel keeps its half-frame icon), so the two switches differ even when their labels are hidden.
        const string tagsIcon = "tag";
        if (IconButtons.KeyOf(_booruMode) != tagsIcon)
        {
            IconButtons.Record(_booruMode, tagsIcon);
            _tagsLabelContent.SetIcon(CommandBindings.NamedIcon(tagsIcon));
        }
        _tagsLabelContent.Apply(Texts.T("media.toolbar.tagsLabel"));
        _mediaLabelContent.Apply(Texts.T("media.toolbar.mediaLabel"));
        InvalidateToolbarLabelNeeds();
    }
}
