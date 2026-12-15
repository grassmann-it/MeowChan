using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.WorkViews;

namespace MeowChan.Desktop.Views.Settings;

/// <summary>
/// Standalone, read-only WV11 settings category. All methods (including Dispose) require the UI thread.
/// Parent: create once, call EnsureLoaded when selecting settings.workviews (not while indexing settings search),
/// SetActiveView on applied view changes, SetPageFilter for a page deep-link, SetDifferenceFilter for WV12 Details,
/// and LocaleRefresh after Texts changes. Difference filtering never changes the actually applied view.
/// Dispose with the settings editor, NOT on category switches. No global event subscription, config writes or page creation.
/// Prefer a bounded-height host; a vertical ScrollViewer gets a finite 480-dip measuring viewport to retain virtualization.
/// </summary>
internal sealed class WorkViewOverviewControl : UserControl, IDisposable
{
    private readonly HashSet<OverviewCell> _cells = new();
    private readonly Dictionary<WorkView, DataGridTemplateColumn> _headers = new();
    private IReadOnlyList<WorkViewOverview.Row> _rows = Array.Empty<WorkViewOverview.Row>();
    private DataGridCollectionView? _view;
    private DataGrid? _table;
    private ComboBox? _pages;
    private TextBox? _filter;
    private Button? _clearFilters;
    private HashSet<string>? _differenceIds;
    private TextBlock? _description, _status, _pageLabel, _textLabel;
    private WorkView _activeView;
    private WorkViewPage? _pageFilter;
    private string _textFilter = "";
    private bool _updating, _disposed;

    internal WorkViewOverviewControl(WorkView activeView = WorkView.Barebones)
    {
        Dispatcher.UIThread.VerifyAccess();
        Name = "WorkViewOverview";
        if (!WorkViewSetting.All.Contains(activeView)) throw new ArgumentOutOfRangeException(nameof(activeView));
        _activeView = activeView;
        AttachedToVisualTree += OnAttached;
        KeyDown += OnKeyDown;
    }

    internal bool IsOverviewLoaded => _table != null;
    internal WorkView ActiveView => _activeView;
    internal WorkViewPage? PageFilter => _pageFilter;
    internal string TextFilter => _textFilter;

    /// <summary>Idempotent first-open hook. No policy projection or DataGrid exists before this call.</summary>
    internal void EnsureLoaded()
    {
        VerifyUsable();
        if (IsOverviewLoaded) return;
        _description = Wrap("");
        _description.Classes.Add("workspace-help");
        _description.MaxWidth = 720;
        _description.HorizontalAlignment = HorizontalAlignment.Left;
        _pageLabel = Wrap("");
        _pageLabel.Classes.Add("workspace-field-label");
        // Polish 05.12.: a fixed 220 under its label. Stretch with MaxWidth 220 centred the box in its wider star column, 80 dip right of "Page".
        _pages = new ComboBox { Name = "WorkViewOverviewPageFilter", MinWidth = 0, Width = 220,
            HorizontalAlignment = HorizontalAlignment.Left };
        _filter = new TextBox { Name = "WorkViewOverviewTextFilter", MinWidth = 0, Text = _textFilter,
            HorizontalAlignment = HorizontalAlignment.Stretch };
        _pages.SelectionChanged += OnPageChanged;
        _filter.TextChanged += OnTextChanged;
        var pageField = new StackPanel { Spacing = WorkspaceMetrics.Space4, Children = { _pageLabel, _pages } };
        var fields = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8 };
        fields.Children.Add(pageField);
        // A visible label, not only a placeholder which disappears while searching.
        _textLabel = Wrap("");
        _textLabel.Name = "WorkViewOverviewTextLabel";
        _textLabel.Classes.Add("workspace-field-label");
        var textField = new StackPanel { Spacing = WorkspaceMetrics.Space4, Children = { _textLabel, _filter } };
        Grid.SetColumn(textField, 1); fields.Children.Add(textField);
        _clearFilters = new Button { Name = "WorkViewOverviewClearFilters", MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Bottom };
        _clearFilters.Classes.Add("subtle");
        _clearFilters.Click += OnClearFilters;
        Grid.SetColumn(_clearFilters, 2); fields.Children.Add(_clearFilters);

        _table = new RowFocusDataGrid
        {
            Name = "WorkViewOverviewTable", AutoGenerateColumns = false, IsReadOnly = true,
            CanUserReorderColumns = false, CanUserResizeColumns = false, CanUserSortColumns = false,
            HeadersVisibility = DataGridHeadersVisibility.Column, MinColumnWidth = 0,
            RowHeight = double.NaN, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            SelectionMode = DataGridSelectionMode.Single, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal
        };
        _table.Classes.Add("row-focus");
        AutomationProperties.SetAutomationId(_table, "WorkViewOverviewTable");
        // Row names follow recycled rows through bindings, not only a one-time LoadingRow callback.
        _table.Styles.Add(new Style(selector => selector.OfType<DataGridRow>())
        {
            Setters =
            {
                new Setter(AutomationProperties.NameProperty, new Binding(nameof(WorkViewOverview.Row.AccessibleName))),
                new Setter(DataGridRow.HeaderProperty, new Binding(nameof(WorkViewOverview.Row.Label))),
                new Setter(MinHeightProperty, new DynamicResourceExtension(DesignTokenKeys.LayoutRowHeightActive))
            }
        });
        _table.Columns.Add(new DataGridTemplateColumn
        {
            Width = new DataGridLength(2, DataGridLengthUnitType.Star), MinWidth = 220,
            Header = T("workview.overview.element"), HeaderTemplate = HeaderTemplate(),
            CellTemplate = new FuncDataTemplate<WorkViewOverview.Row>((row, _) => row == null ? null : new OverviewCell(this, row, null), supportsRecycling: false)
        });
        foreach (WorkView view in WorkViewSetting.All)
        {
            var column = new DataGridTemplateColumn
            {
                Header = WorkViewOverview.ViewLabel(view), HeaderTemplate = HeaderTemplate(),
                Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 76,
                CellTemplate = new FuncDataTemplate<WorkViewOverview.Row>((row, _) => row == null ? null : new OverviewCell(this, row, view), supportsRecycling: false)
            };
            _headers.Add(view, column);
            _table.Columns.Add(column);
        }
        _status = Wrap("");
        _status.Name = "WorkViewOverviewStatus";
        _status.Classes.Add("workspace-meta");
        _status.Classes.Add("tnum");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Off); // live only while the result is empty (UpdateStatus)
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"), RowSpacing = WorkspaceMetrics.Space8 };
        layout.Children.Add(_description);
        Grid.SetRow(fields, 1); layout.Children.Add(fields);
        Grid.SetRow(_table, 2); layout.Children.Add(_table);
        Grid.SetRow(_status, 3); layout.Children.Add(_status);
        Content = layout;
        RefreshTextAndRows();
    }

    /// <summary>Marks the actually applied view; this does not switch the app view or change the settings draft.</summary>
    internal void SetActiveView(WorkView view)
    {
        VerifyUsable();
        if (!WorkViewSetting.All.Contains(view)) throw new ArgumentOutOfRangeException(nameof(view));
        _activeView = view;
        UpdateActiveColumn();
    }

    /// <summary>Null = all pages. May be called before the category's first open; does not force loading.</summary>
    internal void SetPageFilter(WorkViewPage? page)
    {
        VerifyUsable();
        if (page.HasValue && !Enum.IsDefined(page.Value)) throw new ArgumentOutOfRangeException(nameof(page));
        _pageFilter = page;
        if (_pages != null)
        {
            _updating = true;
            try { _pages.SelectedItem = _pages.ItemsSource!.Cast<PageChoice>().First(choice => choice.Page == page); }
            finally { _updating = false; }
        }
        RefreshFilter();
    }

    internal void SetTextFilter(string? text)
    {
        VerifyUsable();
        _textFilter = text ?? "";
        _updating = true;
        try { if (_filter != null && _filter.Text != _textFilter) _filter.Text = _textFilter; }
        finally { _updating = false; }
        RefreshFilter();
    }

    /// <summary>
    /// WV12 Details: snapshot changed policy ids, not commands, labels or the current visual tree.
    /// May be set before EnsureLoaded without projecting rows or building UI. Null removes the difference restriction.
    /// Either call clears page/text so the entire selected set is shown; subsequent page/text filters AND with these ids.
    /// The filter survives locale reprojection and applied-view changes; it never switches the active column or writes config.
    /// </summary>
    internal void SetDifferenceFilter(DiffSummary? diff)
    {
        VerifyUsable();
        _differenceIds = diff == null ? null : new HashSet<string>(diff.Changes.Select(change => change.Entry.Id), StringComparer.Ordinal);
        _pageFilter = null;
        _textFilter = "";
        _updating = true;
        try
        {
            if (_pages != null)
                _pages.SelectedItem = _pages.ItemsSource!.Cast<PageChoice>().First(choice => choice.Page == null);
            if (_filter != null) _filter.Text = "";
        }
        finally { _updating = false; }
        RefreshFilter();
    }

    /// <summary>
    /// Parent forwards locale changes on UIThread. Re-captures names of already registered controls; never constructs pages.
    /// Retains active view, difference ids, literal filters and selected policy id. Before first open this remains lazy.
    /// </summary>
    internal void LocaleRefresh()
    {
        VerifyUsable();
        if (IsOverviewLoaded) RefreshTextAndRows();
    }

    private void RefreshTextAndRows()
    {
        string? selectedId = (_table!.SelectedItem as WorkViewOverview.Row)?.Id;
        // WorkViewElement.All and every Avalonia property read stay strictly on this UI thread.
        Dispatcher.UIThread.VerifyAccess();
        Dictionary<string, string> names = new(StringComparer.Ordinal);
        foreach (Control control in WorkViewElement.All())
        {
            string? name = AutomationProperties.GetName(control);
            if (string.IsNullOrWhiteSpace(name)) name = control switch
            {
                TextBlock text => text.Text,
                ContentControl { Content: string text } => text,
                ContentControl { Content: TextBlock text } => text.Text,
                _ => null
            };
            if (!string.IsNullOrWhiteSpace(name)) names.TryAdd(WorkViewElement.GetId(control)!, name.Trim());
        }
        _rows = WorkViewOverview.Build(id => names.GetValueOrDefault(id));
        // Lookup is only used during projection; no live controls or name closures are kept by the rows.
        _updating = true;
        try
        {
            _pages!.ItemsSource = new[] { new PageChoice(null, T("workview.overview.allPages")) }
                .Concat(Enum.GetValues<WorkViewPage>().Select(page => new PageChoice(page, WorkViewOverview.PageLabel(page)))).ToArray();
            _pages.SelectedItem = _pages.ItemsSource.Cast<PageChoice>().First(choice => choice.Page == _pageFilter);
        }
        finally { _updating = false; }
        _description!.Text = T("workview.overview.description");
        _pageLabel!.Text = T("workview.overview.page");
        string filterLabel = T("workview.overview.filter");
        _textLabel!.Text = filterLabel;
        _table.Columns[0].Header = T("workview.overview.element");
        AutomationProperties.SetName(this, T("settings.section.workViews"));
        AutomationProperties.SetName(_pages, T("workview.overview.page"));
        AutomationProperties.SetName(_filter!, filterLabel);
        ToolTip.SetTip(_filter!, filterLabel + " · " + ShortcutGesture.Parse("Primary+F").Display(EffectiveShortcutBindings.CurrentPlatform));
        // Reuse the existing generic filter-reset wording; no new catalog entry or raw UI text.
        string clearLabel = Texts.T("diagnostics.clearFilters");
        _clearFilters!.Content = clearLabel;
        CommandBindings.EnsureIconBeforeText(_clearFilters, "rotate-ccw");
        AutomationProperties.SetName(_clearFilters, clearLabel);
        AutomationProperties.SetName(_table, T("settings.section.workViews"));
        _view = new DataGridCollectionView(_rows) { Filter = item => MatchesFilter((WorkViewOverview.Row)item) };
        _view.GroupDescriptions.Add(new DataGridPathGroupDescription(nameof(WorkViewOverview.Row.PageLabel)));
        _table.ItemsSource = _view;
        _table.SelectedItem = _view.Cast<WorkViewOverview.Row>().FirstOrDefault(row => row.Id == selectedId);
        UpdateActiveColumn();
        UpdateStatus();
    }

    private void UpdateActiveColumn()
    {
        foreach (var (view, column) in _headers)
            column.Header = WorkViewOverview.ViewLabel(view, view == _activeView);
        foreach (OverviewCell cell in _cells) cell.Refresh();
    }

    private bool MatchesFilter(WorkViewOverview.Row row) =>
        (_differenceIds == null || _differenceIds.Contains(row.Id)) && WorkViewOverview.Matches(row, _pageFilter, _textFilter);

    private void RefreshFilter()
    {
        _view?.Refresh(); // Same projection and grid; filtering does not recreate rows or registered pages.
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        if (_clearFilters != null)
            _clearFilters.IsEnabled = _differenceIds != null || _pageFilter.HasValue || _textFilter.Length != 0;
        if (_status == null || _view == null) return;
        // The count changes with every key typed into the filter; only the empty result is worth a spoken line, so only then the region is live.
        bool empty = _view.Count == 0;
        AutomationProperties.SetLiveSetting(_status, empty ? AutomationLiveSetting.Polite : AutomationLiveSetting.Off);
        _status.Text = empty ? T("workview.overview.empty") : T("workview.overview.count", _view.Count, _rows.Count);
    }

    private void OnPageChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_updating || _disposed) return;
        _pageFilter = (_pages!.SelectedItem as PageChoice)?.Page;
        RefreshFilter();
    }

    private void OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_updating || _disposed) return;
        _textFilter = _filter!.Text ?? "";
        RefreshFilter();
    }

    private void OnClearFilters(object? sender, RoutedEventArgs e)
    {
        if (_disposed) return;
        bool returnFocus = _clearFilters?.IsKeyboardFocusWithin == true;
        SetDifferenceFilter(null);
        if (returnFocus) _filter?.Focus(NavigationMethod.Tab);
    }

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (!_disposed && IsEffectivelyVisible) EnsureLoaded();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_disposed || e.Handled) return;
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None
            && _filter is { IsKeyboardFocusWithin: true }
            && (_textFilter.Length != 0 || !string.IsNullOrEmpty(_filter.Text))
            && !IsComposing(_filter))
        {
            SetTextFilter("");
            e.Handled = true;
            return;
        }
        KeyModifiers primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (e.Key != Key.F || e.KeyModifiers != primary) return;
        EnsureLoaded();
        _filter!.Focus(); _filter.SelectAll(); e.Handled = true;
    }

    private static bool IsComposing(TextBox box) => box.GetVisualDescendants().OfType<TextPresenter>()
        .Any(presenter => !string.IsNullOrEmpty(presenter.PreeditText));

    protected override Size MeasureOverride(Size availableSize) => base.MeasureOverride(new Size(availableSize.Width,
        double.IsInfinity(availableSize.Height) ? 480 : availableSize.Height));

    private void VerifyUsable()
    {
        Dispatcher.UIThread.VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void Dispose()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_disposed) return;
        _disposed = true;
        AttachedToVisualTree -= OnAttached;
        KeyDown -= OnKeyDown;
        if (_pages != null) { _pages.SelectionChanged -= OnPageChanged; _pages.ItemsSource = null; }
        if (_filter != null) _filter.TextChanged -= OnTextChanged;
        if (_clearFilters != null) _clearFilters.Click -= OnClearFilters;
        if (_table != null) _table.ItemsSource = null;
        if (_view != null) _view.Filter = null;
        _view = null; _rows = Array.Empty<WorkViewOverview.Row>(); _differenceIds = null;
        Content = null;
        _cells.Clear(); _headers.Clear();
        _table = null; _pages = null; _filter = null; _clearFilters = null; _description = null; _pageLabel = null; _status = null; _textLabel = null;
    }

    private sealed record PageChoice(WorkViewPage? Page, string Label)
    {
        public override string ToString() => Label;
    }

    // Only realized cells are tracked, and only while attached. Active-column refresh never walks the application tree.
    private sealed class OverviewCell : TextBlock
    {
        private readonly WorkViewOverviewControl _owner;
        private readonly WorkViewOverview.Row _row;
        private readonly WorkView? _view;

        internal OverviewCell(WorkViewOverviewControl owner, WorkViewOverview.Row row, WorkView? view)
        {
            _owner = owner; _row = row; _view = view;
            TextWrapping = TextWrapping.Wrap; Margin = new Thickness(WorkspaceMetrics.Space8, WorkspaceMetrics.Space4); MinWidth = 0;
            AttachedToVisualTree += (_, _) => { _owner._cells.Add(this); Refresh(); };
            DetachedFromVisualTree += (_, _) => _owner._cells.Remove(this);
            Refresh();
        }

        internal void Refresh()
        {
            bool active = _view == _owner._activeView;
            Text = _view.HasValue ? _row.Cell(_view.Value) : _row.ElementText;
            FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal; // Design weights only (Regular/SemiBold): no Medium, no Bold
            string name = _view.HasValue ? _row.CellName(_view.Value, active) : _row.AccessibleName;
            AutomationProperties.SetName(this, name);
            // DataGrid's actual cell peer also needs the name, not only its TextBlock child.
            if (this.FindAncestorOfType<DataGridCell>() is { } cell) AutomationProperties.SetName(cell, name);
        }
    }

    private static IDataTemplate HeaderTemplate() => new FuncDataTemplate<string>((label, _) => Wrap(label ?? ""));

    private static TextBlock Wrap(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, MinWidth = 0 };
    private static string T(string key, params object?[] args) => WorkViewOverviewCatalog.T(key, args);
}
