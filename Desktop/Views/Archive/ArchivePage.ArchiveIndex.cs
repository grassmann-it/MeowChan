using System.Linq;
using Avalonia.Controls;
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

    internal void ArchiveIndexChanged(MediaLibrarySnapshot? snapshot, bool visible = true)
    {
        if (_ended) return;
        if (snapshot == null)
        {
            ++_archiveIndexPreviewRevision;
            if (ClearArchiveIndexPreview()) UpdateActions();
        }
        if (!visible || _busy || _runningList != null || _showReader || _obscuredByGallery || !CanRead
            || IsFilenameSearchOpen || !_listLoaded || _appliedSearch?.Spec.Equals(DefaultIndexSearch) != true) return;
        if (snapshot != null && _listTotal == snapshot.ArchiveThreads.Count
            && ArchiveVisibleRows.Select(row => row.Summary).SequenceEqual(snapshot.ArchiveThreads.Skip(_listOffset).Take(_archivePageSize))) return;
        _ = LoadListAsync(indexRefresh: true);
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
            ArchiveThreads.ItemsSource = rows;
            ArchiveThreadTable.ItemsSource = rows;
        }
        finally { _updatingList = false; }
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
