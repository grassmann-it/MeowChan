using System.Linq;
using Avalonia.Controls;
using MeowChan.Archive;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan;

public partial class ArchivePage
{
    private static readonly ArchiveSearchSpec DefaultIndexSearch = new();
    private int _archiveIndexListRequest = -1;
    private object? _archiveRefreshTip;
    private bool _archiveListProvisional;
    internal ArchiveIndexSession? ArchiveIndex { get; set; }

    internal void ArchiveIndexChanged(MediaLibrarySnapshot? snapshot)
    {
        if (_ended || _busy || _runningList != null || _showReader || _obscuredByGallery || !CanRead
            || IsFilenameSearchOpen || !_listLoaded || _appliedSearch?.Spec.Equals(DefaultIndexSearch) != true) return;
        if (snapshot != null && _listTotal == snapshot.ArchiveThreads.Count
            && ArchiveVisibleRows.Select(row => row.Summary).SequenceEqual(snapshot.ArchiveThreads.Skip(_listOffset).Take(_archivePageSize))) return;
        _ = LoadListAsync(indexRefresh: true);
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
