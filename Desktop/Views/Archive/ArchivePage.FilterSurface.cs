using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

// UX103 P2, S2: the archive filter drafts open as a local surface over the result
// list (an overlay until the full-width header, L1). Presentation only: the filter toggle
// (a FilterToggleButton) keeps the toggle command, IsChecked and the draft marker; drafts,
// Search and the applied chips keep their contracts.
public partial class ArchivePage
{
    private FilterSurfaceController _filterSurface = null!;

    private void InitializeFilterSurface()
    {
        ShapeFilterSurface();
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

    // The surface in the narrow results column (about 330 dip): sections named like every other field, one loud button (Apply, at the
    // right edge like a dialog's primary action), and a frame that neither collapses below a usable width nor outgrows the page.
    // The fields scroll inside it (ArchiveFilterSurfaceScroll), so the ceiling keeps the results visible beneath.
    internal const double FilterSurfaceMinWidth = 300, FilterSurfaceMaxHeight = 560;

    private void ShapeFilterSurface()
    {
        foreach (var label in new[] { ArchiveDateTitle, ArchiveDateFromLabel, ArchiveDateToLabel })
            if (!label.Classes.Contains("workspace-field-label")) label.Classes.Add("workspace-field-label");
        ArchiveFilterApply.Classes.Add("primary");
        ArchiveFilterApply.HorizontalAlignment = HorizontalAlignment.Right;
        ArchiveFilterSurface.MinWidth = FilterSurfaceMinWidth;
        ArchiveFilterSurface.MaxHeight = FilterSurfaceMaxHeight;
        ArchiveFilterSurface.Margin = new Thickness(4, 4, 4, 0);
    }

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
        if (_ended) return;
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
