using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Diagnostics;
using MeowChan.Gallery;

namespace MeowChan;

public partial class ArchivePage
{
    private static readonly ArchiveSearchSpec DefaultIndexSearch = new();
    private int _archiveIndexListRequest = -1;
    private int _archiveIndexPreviewRevision;
    private object? _archiveRefreshTip;
    private bool _archiveListProvisional;
    internal ArchiveIndexSession? ArchiveIndex { get; set; }

    private Task RefreshArchiveAsync()
    {
        if (ArchiveIndex is { } index) OpenActions.Start(() => RefreshIndexAsync(index), "archive.index.refresh");
        return ActivateAsync();
    }

    private static async Task RefreshIndexAsync(ArchiveIndexSession index)
    {
        try { await index.RefreshAsync(force: true); }
        catch (OperationCanceledException) { }
        catch (Exception error) when (ArchiveIndexCache.IsCacheError(error)) { }
    }

    internal void ArchiveIndexChanged(MediaLibrarySnapshot? snapshot, bool visible = true)
    {
        if (_ended) return;
        if (snapshot == null)
        {
            ++_archiveIndexPreviewRevision;
            if (ClearArchiveIndexPreview()) UpdateActions();
        }
        if (!visible || LargeReaderListBlocked || _busy || _runningList != null || _showReader || _obscuredByGallery || !CanRead
            || IsFilenameSearchOpen || !_listLoaded || _appliedSearch?.Spec.Equals(DefaultIndexSearch) != true) return;
        if (snapshot != null && _listTotal == snapshot.ArchiveThreads.Count
            && ArchiveVisibleRows.Select(row => row.Summary).SequenceEqual(snapshot.ArchiveThreads.Skip(_listOffset).Take(_archivePageSize))) return;
        OpenActions.Start(() => LoadListAsync(indexRefresh: true), "archive.list.index-refresh");
    }

    private bool ClearArchiveIndexPreview()
    {
        if (!_archiveListProvisional) return false;
        _archiveListProvisional = false;
        BindArchiveIndexRows(null);
        ArchiveThreads.IsEnabled = ArchiveThreadTable.IsEnabled = true;
        return true;
    }

    private void ShowArchiveIndexPreview(ArchiveThreadRow[] rows)
    {
        _archiveListProvisional = true;
        ArchiveThreads.IsEnabled = ArchiveThreadTable.IsEnabled = false;
        BindArchiveIndexRows(rows);
        PerformanceDiagnostics.Record("archive.list.first-rows", "prefix", value: rows.Length);
        UpdateActions();
    }

    // The cache supplies display rows only. The live catalog owns the applied query,
    // selection, total count and pagination even when the file contains a full page.
    private void BindArchiveIndexRows(ArchiveThreadRow[]? rows)
    {
        _updatingList = true;
        try
        {
            using (rows == null ? default : PerformanceDiagnostics.Measure("archive.list.cache.bind.list", request: _contentRequest))
                ArchiveThreads.ItemsSource = rows;
            using (rows == null ? default : PerformanceDiagnostics.Measure("archive.list.cache.bind.table", request: _contentRequest))
                ArchiveThreadTable.ItemsSource = rows;
            if (rows != null)
            {
                PerformanceDiagnostics.Record("archive.list.cache.layout-mode", _threadTable ? "table" : "list", request: _contentRequest);
                RecordArchiveIndexContainers("bound");
            }
        }
        finally { _updatingList = false; }
    }

    private void RecordArchiveIndexContainers(string stage)
    {
        if (!_archiveListProvisional || !PerformanceDiagnostics.Enabled) return;

        int listCount = (ArchiveThreads.ItemsPanelRoot as MountedStackPanel)?.RealizedRowCount ?? 0;
        DataGridRowsPresenter? presenter = ArchiveThreadTable.GetVisualDescendants().OfType<DataGridRowsPresenter>().FirstOrDefault();
        // Local row visibility excludes recycled rows even when the entire table is hidden.
        int tableCount = presenter?.GetVisualChildren().Count(child => child is DataGridRow { IsVisible: true, DataContext: ArchiveThreadRow }) ?? 0;
        PerformanceDiagnostics.Record("archive.list.cache.containers.list", stage, request: _contentRequest, value: listCount);
        PerformanceDiagnostics.Record("archive.list.cache.containers.table", stage, request: _contentRequest, value: tableCount);
    }

    private void InitializeArchiveIndexDiagnostics()
    {
        if (!PerformanceDiagnostics.Enabled) return;

        // A child can lay out again after the page's own overrides return.
        LayoutUpdated += (_, _) => RecordArchiveIndexContainers("layout-updated");
        ArchiveThreadTable.LoadingRow += (_, _) =>
        {
            if (_archiveListProvisional)
                PerformanceDiagnostics.Record("archive.list.cache.table.load-row", ArchiveThreadTable.IsEffectivelyVisible ? "visible" : "hidden",
                    request: _contentRequest);
        };
    }

    private void SetArchiveIndexUpdating(bool updating)
    {
        if (updating)
        {
            if (_archiveIndexListRequest < 0) _archiveRefreshTip = ToolTip.GetTip(RefreshArchiveButton);
            _archiveIndexListRequest = _contentRequest;
            ToolTip.SetTip(RefreshArchiveButton, Texts.T("archive.index.updating"));
        }
        else
        {
            _archiveIndexListRequest = -1;
            ToolTip.SetTip(RefreshArchiveButton, _archiveRefreshTip);
            _archiveRefreshTip = null;
        }
    }
}
