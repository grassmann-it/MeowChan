using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;

namespace MeowChan;

// Work views (AP5/WV7): what the view changes on this page is the filter group (closed in Barebones) and where "retry filtered"
// and "copy details" sit (under More). Rows, errors and the filters' default values are the same in every view; the policy
// decides the rest, and a button the view moved keeps its command, its disabled state and its shortcut.
public partial class DiagnosticsPage
{
    // Until a window applies a view the page shows everything (Advanced), so a page used on its own is complete.
    private WorkView _workView = WorkView.Advanced;
    private bool _workViewApplied;
    private bool? _narrowFilters;
    private bool _filtersUserOverridden;
    private bool _updatingFiltersExpanded;
    private readonly Dictionary<(WorkView View, bool Problems), bool> _diagnosticLayoutEdits = [];
    internal Func<WorkView, PresentationProfile>? LoadDiagnosticLayout { get; set; }
    internal Func<WorkView, bool, bool, Task>? SaveDiagnosticLayoutAsync { get; set; }

    /// <summary>Width below which the filter section collapses by default so narrow viewports keep room for the list and empty state.</summary>
    internal const double NarrowFiltersThreshold = 900;

    internal static bool ShouldCollapseFiltersByDefault(double width) =>
        double.IsFinite(width) && width > 0 && width < NarrowFiltersThreshold;

    private Expander FiltersSection => this.FindControl<Expander>("DiagnosticFiltersSection")!;
    private Button MoreButton => this.FindControl<Button>("DiagnosticMoreButton")!;
    private Button[] ReducibleActions => new[] { "RetryDiagnosticFilteredButton", "CopyDiagnosticButton" }
        .Select(name => this.FindControl<Button>(name)!).ToArray();

    private void InitializeNarrowFilters()
    {
        FiltersSection.PropertyChanged += (_, args) =>
        {
            if (args.Property == Expander.IsExpandedProperty && !_updatingFiltersExpanded)
                _filtersUserOverridden = true;
        };
    }

    private void SetFiltersExpanded(bool expanded)
    {
        if (FiltersSection.IsExpanded == expanded) return;
        _updatingFiltersExpanded = true;
        try { FiltersSection.IsExpanded = expanded; }
        finally { _updatingFiltersExpanded = false; }
    }

    private void ApplyFiltersExpansion(bool viewChanged)
    {
        bool active = ActiveDiagnosticFilterCount > 0;
        if (viewChanged) _filtersUserOverridden = false;
        Presence presence = WorkViewPolicy.Resolve("diagnostics.filters", _workView, active);
        if (active)
        {
            SetFiltersExpanded(true);
            return;
        }
        if (viewChanged)
        {
            bool narrow = _narrowFilters ?? ShouldCollapseFiltersByDefault(Bounds.Width);
            SetFiltersExpanded(presence != Presence.Collapsed && !narrow);
        }
    }

    private void SyncNarrowFilters(double width)
    {
        if (_ended || !double.IsFinite(width) || width <= 0) return;
        bool narrow = ShouldCollapseFiltersByDefault(width);
        if (_narrowFilters == narrow) return;
        _narrowFilters = narrow;
        if (_filtersUserOverridden || ActiveDiagnosticFilterCount > 0) return;
        if (narrow)
        {
            if (!FiltersSection.IsKeyboardFocusWithin) SetFiltersExpanded(false);
        }
        else
        {
            bool policyOpen = WorkViewPolicy.Resolve("diagnostics.filters", _workView, nonDefaultState: false) != Presence.Collapsed;
            SetFiltersExpanded(policyOpen);
        }
    }

    /// <summary>Applies <paramref name="view"/>: on entering a view the groups take their default, afterwards the user's choice stays.</summary>
    internal void ApplyWorkView(WorkView view)
    {
        bool changed = !_workViewApplied || view != _workView;
        _workView = view;
        _workViewApplied = true;
        if (changed)
        {
            PopupToggle.Close(MoreButton);
            ApplyDiagnosticLayout();
        }
        ApplyWorkViewPresence(changed);
    }

    private void ApplyDiagnosticLayout()
    {
        PresentationProfile? layout = LoadDiagnosticLayout?.Invoke(_workView);
        _problemsCollapsed = _diagnosticLayoutEdits.GetValueOrDefault((_workView, true), layout?.DiagnosticsProblemsCollapsed ?? false);
        _activityCollapsed = _diagnosticLayoutEdits.GetValueOrDefault((_workView, false), layout?.DiagnosticsActivityCollapsed ?? false);
        ApplyDiagnosticGroupVisibility();
        ReloadSplitSizes();
    }

    private void RememberDiagnosticGroupLayout(bool problems, bool collapsed)
    {
        WorkView view = _workView;
        // The view can be switched back before the preference writer has confirmed this change.
        _diagnosticLayoutEdits[(view, problems)] = collapsed;
        if (SaveDiagnosticLayoutAsync is { } save)
            OpenActions.Start(() => save(view, problems, collapsed), "diagnostics.saveLayout");
    }

    // R6: a filter that differs from its default is shown whatever the view says. Value comparison, not a view test.
    private int ActiveDiagnosticFilterCount =>
        (_diagnosticSourceId != null ? 1 : 0)
        + (string.IsNullOrWhiteSpace(this.FindControl<TextBox>("DiagnosticTextFilter")!.Text) ? 0 : 1)
        + (this.FindControl<CheckBox>("DiagnosticProblemsOnly")!.IsChecked == true ? 1 : 0)
        + (this.FindControl<CheckBox>("DiagnosticIncludeWaiting")!.IsChecked == true ? 1 : 0)
        + (_statisticsFailures != null ? 1 : 0);

    private void ApplyWorkViewPresence(bool viewChanged)
    {
        ApplyFiltersExpansion(viewChanged);
        WorkViewPresenter.ApplyExpander(this.FindControl<Expander>("DiagnosticPlatformSection")!, _workView, viewChanged);
        WorkViewPresenter.ApplyExpander(this.FindControl<Expander>("SessionFeedbackSection")!, _workView, viewChanged);
        SyncDiagnosticsSectionHosts();
        // Free buttons: the gate hides what the view moved, the More menu lists it.
        bool selectionRetryVisible = this.FindControl<Button>("RetryDiagnosticSelectionButton")!.IsVisible;
        foreach (Button button in ReducibleActions)
            WorkViewGate.Apply(button, _workView, button.Name != "RetryDiagnosticFilteredButton" || !selectionRetryVisible);
        RefreshMoreButton();
        RefreshWorkViewTexts();
    }

    private WorkViewMoreSurface.Entry[] MoreEntries() =>
        WorkViewMoreSurface.ForButtons(ReducibleActions, _workView).ToArray();

    private void RefreshMoreButton() => WorkViewMoreSurface.Configure(MoreButton, MoreEntries());

    // The filter group's header carries how many filters are set, so a closed group never hides one.
    private void RefreshWorkViewTexts()
    {
        int active = ActiveDiagnosticFilterCount;
        FiltersSection.Header = Texts.T("media.filters") + (active > 0 ? " · " + Texts.Count("workview.activeCount", active) : string.Empty);
        // "Clear filters" is for a set filter; without one there is nothing to clear.
        this.FindControl<Button>("DiagnosticClearFilters")!.IsEnabled = active > 0;
        RefreshMoreButton();
    }

    // The entries are built when the menu opens, so their enabled state and counts are the buttons' current ones.
    private void OnDiagnosticMoreClick(object? sender, RoutedEventArgs e)
    {
        if (!_ended) WorkViewMoreSurface.Open(MoreButton, MoreEntries());
    }

    // A filter edit may make the group non-default (open it) or default again (the user's own choice stays).
    private void OnDiagnosticFilterStateChanged()
    {
        if (_ended) return;
        if (_workViewApplied) ApplyWorkViewPresence(viewChanged: false); else RefreshWorkViewTexts();
    }
}
