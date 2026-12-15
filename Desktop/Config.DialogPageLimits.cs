using System;

namespace MeowChan;

public partial class Config
{
    /// <summary>
    /// Rows per page of the archive file-name search dialog (Archive scope "File name"). The effective
    /// value is clamped on read; see <see cref="GetDialogPageLimitOptions"/> and the backend bounds
    /// (<see cref="MeowChan.Archive.ArchiveReader.SearchFilenamesAsync"/> allows at most 500).
    /// </summary>
    public int FilenameSearchPageSize { get; set; } = FilenameSearchPageSizeDefault;
    internal const int FilenameSearchPageSizeDefault = 100;
    /// <summary>Rows per page of the SHA-256 media hash search dialog.</summary>
    public int MediaHashSearchPageSize { get; set; } = MediaHashSearchPageSizeDefault;
    internal const int MediaHashSearchPageSizeDefault = 100;
    /// <summary>Entries per page of the media conflicts dialog; the ledger page cap follows the same ceiling.</summary>
    public int MediaConflictsPageSize { get; set; } = MediaConflictsPageSizeDefault;
    internal const int MediaConflictsPageSizeDefault = 100;
    /// <summary>Findings per page of the local archive file check dialog.</summary>
    public int ArchiveLocalFileCheckPageSize { get; set; } = ArchiveLocalFileCheckPageSizeDefault;
    internal const int ArchiveLocalFileCheckPageSizeDefault = 50;

    /// <summary>Shared bounds of every dialog page size above (Settings › Storage &amp; limits › Archive &amp; media index).</summary>
    internal const int DialogPageLimitMinimum = 10;
    internal const int DialogPageLimitMaximum = 500;

    internal readonly record struct DialogPageLimitOptions(int FilenameSearchPageSize, int MediaHashSearchPageSize,
        int MediaConflictsPageSize, int ArchiveLocalFileCheckPageSize)
    {
        internal DialogPageLimitOptions Clamped() => new(
            Math.Clamp(FilenameSearchPageSize, DialogPageLimitMinimum, DialogPageLimitMaximum),
            Math.Clamp(MediaHashSearchPageSize, DialogPageLimitMinimum, DialogPageLimitMaximum),
            Math.Clamp(MediaConflictsPageSize, DialogPageLimitMinimum, DialogPageLimitMaximum),
            Math.Clamp(ArchiveLocalFileCheckPageSize, DialogPageLimitMinimum, DialogPageLimitMaximum));
    }

    internal DialogPageLimitOptions GetDialogPageLimitOptions() => new(FilenameSearchPageSize,
        MediaHashSearchPageSize, MediaConflictsPageSize, ArchiveLocalFileCheckPageSize);

    internal void SetDialogPageLimitOptions(DialogPageLimitOptions options)
    {
        FilenameSearchPageSize = options.FilenameSearchPageSize;
        MediaHashSearchPageSize = options.MediaHashSearchPageSize;
        MediaConflictsPageSize = options.MediaConflictsPageSize;
        ArchiveLocalFileCheckPageSize = options.ArchiveLocalFileCheckPageSize;
    }
}
