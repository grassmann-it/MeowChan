using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class ArchivePage
{
    private FilterSurfaceController _filterSurface = null!;

    private void InitializeFilterSurface()
    {
        ShapeFilterSurface();
        ArchiveFilterLayout.ReserveResultsHeight = ReserveFilterResultsHeight;
        ArchiveSearchPanelScroll.SizeChanged += (_, e) =>
        {
            if (e.HeightChanged && _mediaSidebarAtTop) QueueMediaSidebarLayout();
        };
        ArchiveResultsBar.SizeChanged += (_, e) => { if (e.HeightChanged) InvalidateFilterResultsReserve(); };
        PopupToggle.Prepare(ArchiveFilters);
        ArchiveFilters.Classes.Add("surface-toggle");
        ArchiveSourceFilter.ReleaseEscape = true;
        ArchiveBoardFilter.ReleaseEscape = true;
        ArchiveSourceFilter.ProtectComposition = true;
        ArchiveBoardFilter.ProtectComposition = true;
        _filterSurface = new FilterSurfaceController(this, ArchiveFilters, ArchiveFilterSurface, () => _ended,
            drivesVisibility: false, restoreContentFocus: RestoreArchiveFilterFocus);
        ArchiveFilters.IsCheckedChanged += (_, _) => PopupToggle.Present(ArchiveFilters, IsFilterSurfaceOpen);
    }

    internal const double FilterSurfaceMinWidth = 300, FilterSurfaceMaxHeight = 560;

    private void InvalidateFilterResultsReserve()
    {
        // The results grid can absorb footer and row changes inside its scrolling row.
        if (IsFilterSurfaceOpen) ArchiveFilterLayout.InvalidateMeasure();
        if (_mediaSidebarAtTop) QueueMediaSidebarLayout();
    }

    private void ShapeFilterSurface()
    {
        ArchiveDateTitle.Classes.Add("workspace-field-label");
        ArchiveFilterApply.Classes.Add("primary");
        ArchiveFilterApply.HorizontalAlignment = HorizontalAlignment.Right;
        ArchiveFilterSurface.MinWidth = FilterSurfaceMinWidth;
        ArchiveFilterSurface.MaxHeight = FilterSurfaceMaxHeight;
        ArchiveFilterSurface.Margin = new Thickness(4, 4, 4, 0);
    }

    private double ReserveFilterResultsHeight(double width)
    {
        // Allow one partly visible row when a scrolled list starts between rows.
        const int rowSlots = DetailsDockRules.TopListRows + 1;
        // The pager and selection summary dock under the viewport. Measure their
        // actual height so paging, density and selection changes use the same budget.
        Thickness border = ArchiveResultsSurface.BorderThickness;
        ArchiveResultsBar.Measure(new Size(Math.Max(0, width - border.Left - border.Right), double.PositiveInfinity));
        return ThreadResultsHeight(rowSlots);
    }

    private double ThreadResultsHeight(int rowSlots)
    {
        Thickness border = ArchiveResultsSurface.BorderThickness;
        double chrome = ArchiveResultsBar.DesiredSize.Height + border.Top + border.Bottom;
        if (_threadTable)
        {
            double header = ArchiveThreadTable.ColumnHeaderHeight;
            double row = ArchiveThreadTable.RowHeight;
            if (!double.IsFinite(header)) header = WorkspaceMetrics.CompactRowHeight;
            if (!double.IsFinite(row)) row = WorkspaceMetrics.CompactRowHeight;
            return chrome + header + rowSlots * row + WorkspaceMetrics.Space24;
        }

        double smallLine = ReadFilterLayoutMetric("Workspace.LineHeight.Small", 16);
        double bodyLine = ReadFilterLayoutMetric("Workspace.LineHeight.Body", 18);
        double textHeight = bodyLine + 4 * (smallLine + WorkspaceMetrics.Space2);
        Thickness inset = this.TryFindResource("Workspace.Inset.ListItem", ActualThemeVariant, out object? value) && value is Thickness margin
            ? margin : new Thickness(0, 4);
        // The card can show four metadata lines. Relevance can add up to three tier headings per page.
        double heading = _matchTierCounts == null ? 0 : smallLine + WorkspaceMetrics.Space8 + WorkspaceMetrics.Space2;
        double card = Math.Max(ArchiveThreadPreviewSizePreference, textHeight) + inset.Top + inset.Bottom;
        const int relevanceTiers = 3;
        return chrome + rowSlots * (Math.Ceiling(card) + WorkspaceMetrics.Space2) + relevanceTiers * Math.Ceiling(heading);
    }

    private double ReadFilterLayoutMetric(string key, double fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out object? value) && value is double number ? number : fallback;

    private void RestoreArchiveFilterFocus(NavigationMethod method) => Dispatcher.UIThread.Post(() =>
    {
        if (_ended || IsFilterSurfaceOpen) return;
        Control target = _threadTable ? ArchiveThreadTable : ItemOrList(ArchiveThreads, ArchiveLead);
        if (!target.IsKeyboardFocusWithin && !target.Focus(method)) ArchiveScopedBox.Focus(method);
    }, DispatcherPriority.Input);

    // The surface names itself and carries its cross (MD4 overlay header); both follow the language and the cross keeps its name.
    private void LocalizeFilterSurface()
    {
        ArchiveFilterSurfaceTitle.Text = Texts.T("archive.filters");
        OverlayFrame.MakeClose(ArchiveFilterSurfaceClose, Texts.T("action.close"));
    }

    internal bool IsFilterSurfaceOpen => ArchiveFilters.IsChecked == true;

    /// <summary>The filters shortcut: opens the surface and moves into it, or closes it and returns to results.</summary>
    internal void ToggleFilterSurfaceByShortcut()
    {
        if (_ended || _largeReader && !IsThreadListVisible) return;
        if (IsFilterSurfaceOpen) { _filterSurface.Close(restoreFocus: true, NavigationMethod.Tab); return; }
        ShowThreadListForListCommand();
        ArchiveFilters.IsChecked = true;
        _filterSurface.FocusFirstField(NavigationMethod.Tab);
    }

    internal void CloseFilterSurface(bool restoreFocus) => _filterSurface.Close(restoreFocus);

    private void OnFilterCloseClick(object? sender, RoutedEventArgs e) => CloseFilterSurface(restoreFocus: true);

    // Same apply path as the main Search button; the surface closes only when a
    // new request was actually applied, so invalid drafts stay visible for repair.
    private async void OnFilterApplyClick(object? sender, RoutedEventArgs e)
    {
        NavigationMethod method = WorkspaceFocusInput.Current;
        var before = _appliedSearch;
        await ApplySearchAsync();
        if (!_ended && _invalidSearchEditor == null && !ReferenceEquals(before, _appliedSearch))
            _filterSurface.Close(restoreFocus: true, method);
    }
}

// The filter, results and empty state keep their visual parents through a resize.
// The measured result reserve decides whether the filter takes space or overlays the result slot.
internal sealed class ArchiveFilterListLayout : Panel
{
    // Keep a usable scrolling area after the fixed header and footer.
    private const double MinimumInlineFilterHeight = 192;
    // Fractional scaling can round DesiredSize up by less than 1 DIP above the inline budget.
    private const double InlineHeightTolerance = 1;
    private double _resultsTop;
    private double _reservedResultsHeight;
    private double _measuredHeight;
    private bool _inline;

    internal Func<double, double> ReserveResultsHeight { get; set; } = _ => 0;

    /// <summary>In the thread strip the surface floats over the page with this height (0: inline or over the results as usual).</summary>
    internal double FloatingHeight
    {
        get => _floatingHeight;
        set { if (_floatingHeight != value) { _floatingHeight = value; InvalidateMeasure(); } }
    }

    /// <summary>A strip at the bottom opens the floating surface upwards.</summary>
    internal bool FloatUp
    {
        get => _floatUp;
        set { if (_floatUp != value) { _floatUp = value; InvalidateArrange(); } }
    }

    private double _floatingHeight;
    private bool _floatUp;

    protected override Size MeasureOverride(Size availableSize)
    {
        Control filter = Children[0], results = Children[1], empty = Children[2];
        if (_floatingHeight > 0)
        {
            _inline = false;
            _resultsTop = 0;
            _reservedResultsHeight = 0;
            _measuredHeight = availableSize.Height;
            filter.Measure(new Size(availableSize.Width, _floatingHeight));
            results.Measure(availableSize);
            empty.Measure(availableSize);
            return new Size(Math.Max(results.DesiredSize.Width, empty.DesiredSize.Width),
                Math.Max(results.DesiredSize.Height, empty.DesiredSize.Height));
        }
        _reservedResultsHeight = filter.IsVisible && !empty.IsVisible ? ReserveResultsHeight(availableSize.Width) : 0;
        double inlineHeight = availableSize.Height - _reservedResultsHeight - WorkspaceMetrics.Space8;
        bool inline = _reservedResultsHeight > 0 && inlineHeight >= MinimumInlineFilterHeight;
        filter.Measure(new Size(availableSize.Width, inline ? inlineHeight : availableSize.Height));
        if (inline && filter.DesiredSize.Height + WorkspaceMetrics.Space8 + _reservedResultsHeight > availableSize.Height + InlineHeightTolerance)
        {
            inline = false;
            filter.Measure(availableSize);
        }
        _inline = inline;
        _measuredHeight = availableSize.Height;
        _resultsTop = inline ? filter.DesiredSize.Height + WorkspaceMetrics.Space8 : 0;
        Size resultsSize = new(availableSize.Width, Math.Max(0, availableSize.Height - _resultsTop));
        results.Measure(resultsSize);
        empty.Measure(resultsSize);
        return new Size(Math.Max(filter.DesiredSize.Width, Math.Max(results.DesiredSize.Width, empty.DesiredSize.Width)),
            Math.Max(filter.DesiredSize.Height, _resultsTop + Math.Max(results.DesiredSize.Height, empty.DesiredSize.Height)));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Control filter = Children[0];
        if (_floatingHeight > 0)
        {
            Rect all = new(finalSize);
            Children[1].Arrange(all);
            Children[2].Arrange(all);
            double height = Math.Min(filter.DesiredSize.Height, _floatingHeight);
            filter.Arrange(new Rect(0, _floatUp ? finalSize.Height - height : 0, finalSize.Width, height));
            return finalSize;
        }
        double filterHeight = Math.Min(filter.DesiredSize.Height, finalSize.Height);
        bool keepInline = _inline && _resultsTop <= finalSize.Height
            && (finalSize.Height >= _measuredHeight - InlineHeightTolerance
                || _resultsTop + _reservedResultsHeight <= finalSize.Height + InlineHeightTolerance);
        double resultsTop = keepInline ? _resultsTop : 0;
        Rect results = new(0, resultsTop, finalSize.Width, finalSize.Height - resultsTop);
        Children[1].Arrange(results);
        Children[2].Arrange(results);
        filter.Arrange(new Rect(0, 0, finalSize.Width, filterHeight));
        return finalSize;
    }
}
