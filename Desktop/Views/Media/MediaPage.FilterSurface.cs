using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Diagnostics;

namespace MeowChan;

// UX103 P8, S1/S2: the media filter fields open as an inline section under the status line that pushes the tile grid down
// (no overlay; a header with its name, "Reset filters" and a cross; the toggle, Escape and the shortcut close it too). The toggle is a FilterToggleButton with the
// active-filter count as a badge. Presentation only: the fields, their names and their live filtering are those of
// MediaPage.Filters.cs; the applied chips, error, status and selection bar stay in the header around the section.
public sealed partial class MediaPage
{
    /// <summary>The most the open section may take; its fields scroll inside it, so the tiles always keep room. A layout measure,
    /// not a user limit (so no setting): it is a fixed ceiling by design (260 dip), and the section scrolls beyond it. On a page shorter
    /// than <see cref="MediaFilterGridLayout.CompactHeight"/> it takes only 40 % of the page height instead (M5, ApplyFilterSurfaceHeight).</summary>
    internal const double FilterSectionMaxHeight = 260;

    private readonly FilterToggleButton _filters = new() { Name = "MediaFilters", VerticalAlignment = VerticalAlignment.Center };
    private readonly ScrollViewer _filterScroll = new() { Name = "MediaFilterSurfaceScroll", MaxHeight = FilterSectionMaxHeight };
    // The surface's own header (like the archive's): its name, "Reset filters" while any filter is on, and the cross.
    private readonly TextBlock _filterSurfaceTitle = new() { Name = "MediaFilterSurfaceTitle", Classes = { "section-title" }, VerticalAlignment = VerticalAlignment.Center, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly Button _filterSurfaceReset = new() { Name = "MediaFilterSurfaceReset", Classes = { "link" }, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _filterSurfaceClose = new() { Name = "MediaFilterSurfaceClose" };
    private Border? _filterSurface;
    private FilterSurfaceController? _filterSurfaceController;
    private PerformanceDiagnostics.Measurement _firstFilterOpen;
    private bool _measuringFirstFilterOpen, _firstFilterOpenMeasured;

    internal bool IsFilterSurfaceOpen => _filters.IsChecked == true;

    /// <summary>The inline section in the header; its visibility follows the toggle. Holds the unchanged filter row.</summary>
    private Border BuildFilterSurface(Control fields)
    {
        Border surface = new()
        {
            Name = "MediaFilterSurface",
            Padding = new Thickness(WorkspaceMetrics.Space12),
            Margin = new Thickness(0, WorkspaceMetrics.Space4, 0, WorkspaceMetrics.Space4),
            IsVisible = false, Classes = { "workspace-section" }
        };
        KeyboardNavigation.SetTabNavigation(surface, KeyboardNavigationMode.Cycle);
        _filterSurfaceController = new FilterSurfaceController(this, _filters, surface, () => _lifetime.IsCancellationRequested, drivesVisibility: true, overlay: false);
        if (!_deferSetup) MountFilterSurfaceContent(surface, fields);
        return _filterSurface = surface;
    }

    private void MountFilterSurfaceContent(Border surface, Control fields)
    {
        ScrollViewer.SetHorizontalScrollBarVisibility(_filterScroll, ScrollBarVisibility.Disabled);
        StackPanel body = new() { Spacing = WorkspaceMetrics.Space8, Children = { fields, _savedFilters } };
        _filterScroll.Content = new Border { Padding = new Thickness(0, 0, WorkspaceMetrics.PanelScrollGutter, 0), Child = body };
        Grid header = new()
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
            ColumnSpacing = WorkspaceMetrics.Space8,
            Margin = new Thickness(0, 0, 0, WorkspaceMetrics.Space8)
        };
        header.Children.Add(_filterSurfaceTitle);
        header.Children.Add(_filterSurfaceReset); Avalonia.Controls.Grid.SetColumn(_filterSurfaceReset, 1);
        header.Children.Add(_filterSurfaceClose); Avalonia.Controls.Grid.SetColumn(_filterSurfaceClose, 2);
        _filterSurfaceReset.Click += (_, _) =>
        {
            ResetFilters(); // the surface stays open: the fields show the cleared state
            FocusWithinSurfaceOr(_filterSurfaceClose);
        };
        _filterSurfaceClose.Click += (_, _) => CloseFilterSurface(restoreFocus: true);
        Avalonia.Controls.Grid.SetRow(_filterScroll, 1);
        surface.Child = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { header, _filterScroll } };
    }

    private void BeginFilterOpenMeasurement()
    {
        if (!PerformanceDiagnostics.Enabled || _firstFilterOpenMeasured || _measuringFirstFilterOpen
            || _filterSurface is not { } surface) return;
        _firstFilterOpen = PerformanceDiagnostics.Measure("media.filter.firstOpen");
        _measuringFirstFilterOpen = true;
        surface.GotFocus += OnFilterSurfaceFocus;
        surface.LayoutUpdated += OnFilterSurfaceLayout;
    }

    private void OnFilterSurfaceFocus(object? sender, FocusChangedEventArgs e) => MeasureVisibleFilterSurface();

    private void OnFilterSurfaceLayout(object? sender, EventArgs e) => MeasureVisibleFilterSurface();

    private void MeasureVisibleFilterSurface()
    {
        if (!_measuringFirstFilterOpen || !IsFilterSurfaceOpen || _filterSurface is not { IsEffectivelyVisible: true } surface
            || surface.Bounds is not { Width: > 0, Height: > 0 } || !FocusWithin(surface)) return;
        _firstFilterOpenMeasured = true;
        EndFilterOpenMeasurement();
        PerformanceDiagnostics.Record("media.filter.firstOpen", "visible-focused");
    }

    private void EndFilterOpenMeasurement()
    {
        if (!_measuringFirstFilterOpen) return;
        _measuringFirstFilterOpen = false;
        if (_filterSurface is { } surface)
        {
            surface.GotFocus -= OnFilterSurfaceFocus;
            surface.LayoutUpdated -= OnFilterSurfaceLayout;
        }
        _firstFilterOpen.Dispose();
    }

    /// <summary>The most the section may take now (tests and smokes).</summary>
    internal double FilterSurfaceMaxHeight => _filterScroll.MaxHeight;

    // M5: on a short page the section takes at most 40 % of it, so the tiles keep their room; its fields scroll inside.
    private void ApplyFilterSurfaceHeight(double pageHeight) => _filterScroll.MaxHeight = MediaFilterGridLayout.MaxHeight(pageHeight, FilterSectionMaxHeight);

    // The reset link hides while nothing is filtered: keep the keyboard on the surface instead of on a vanished control.
    private void FocusWithinSurfaceOr(Control fallback)
    {
        if (!_filterSurfaceReset.IsVisible && _filterSurfaceReset.IsKeyboardFocusWithin) fallback.Focus(NavigationMethod.Tab);
    }

    private ToggleButton FilterSurfaceToggle => _filters;

    private bool FocusWithin(Control owner) => FilterSurfaceController.FocusWithin(this, owner);

    internal void CloseFilterSurface(bool restoreFocus) => _filterSurfaceController?.Close(restoreFocus);

    // Filters apply live, so the toggle says how many are on while the fields are hidden (C3: a badge with the count, one per chip).
    private void UpdateFilterToggle()
    {
        int count = ActiveFilterCount;
        if (count > 0) EnsureFilterFieldsBuilt();
        string label = Texts.T("media.filters");
        _filters.Show(label, count, count > 0 ? Texts.Count("media.filters.countName", count) : label);
        _filterSurfaceReset.IsVisible = count > 0;
    }

    private void LocalizeFilterSurface()
    {
        AutomationProperties.SetName(_filterSurface!, Texts.T("media.filters"));
        if (_filterSurface!.Child != null) LocalizeFilterSurfaceContent();
        UpdateFilterToggle();
    }

    private void LocalizeFilterSurfaceContent()
    {
        _savedFilters.Content = Texts.T("media.savedFilters.title");
        _filterSurfaceTitle.Text = Texts.T("media.filters");
        _filterSurfaceReset.Content = Texts.T("media.filter.resetAll");
        CommandBindings.EnsureIconBeforeText(_filterSurfaceReset, CommandCatalog.Get("media.filter.reset-all").Icon);
        ToolTip.SetTip(_filterSurfaceReset, Texts.T("media.filter.resetAllHint"));
        AutomationProperties.SetName(_filterSurfaceReset, Texts.T("media.filter.resetAllHint"));
        OverlayFrame.MakeClose(_filterSurfaceClose, Texts.T("action.close"));
    }
}
