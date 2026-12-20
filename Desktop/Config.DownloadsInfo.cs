using System;

namespace MeowChan;

public partial class Config
{
    private DownloadsInfoLayoutSettings _downloadsInfoLayout = new();

    public DownloadsInfoLayoutSettings DownloadsInfoLayout
    {
        get => _downloadsInfoLayout;
        set => _downloadsInfoLayout = value ?? throw new ArgumentNullException(nameof(value));
    }
}

public sealed record DownloadsInfoLayoutSettings
{
    internal const int HeaderWidthDefault = 760, HeaderWidthMinimum = 640, HeaderWidthMaximum = 1100;
    private int _headerWidth = HeaderWidthDefault;
    public int HeaderWidth { get => _headerWidth; init => _headerWidth = Math.Clamp(value, HeaderWidthMinimum, HeaderWidthMaximum); }

    internal const int HeaderLabelsWidthDefault = 820, HeaderLabelsWidthMinimum = 700, HeaderLabelsWidthMaximum = 1200;
    private int _headerLabelsWidth = HeaderLabelsWidthDefault;
    public int HeaderLabelsWidth { get => _headerLabelsWidth; init => _headerLabelsWidth = Math.Clamp(value, HeaderLabelsWidthMinimum, HeaderLabelsWidthMaximum); }

    internal const int TwoColumnsWidthDefault = 760, TwoColumnsWidthMinimum = 640, TwoColumnsWidthMaximum = 1100;
    private int _twoColumnsWidth = TwoColumnsWidthDefault;
    public int TwoColumnsWidth { get => _twoColumnsWidth; init => _twoColumnsWidth = Math.Clamp(value, TwoColumnsWidthMinimum, TwoColumnsWidthMaximum); }

    internal const int ThreeColumnsWidthDefault = 1100, ThreeColumnsWidthMinimum = 920, ThreeColumnsWidthMaximum = 1600;
    private int _threeColumnsWidth = ThreeColumnsWidthDefault;
    public int ThreeColumnsWidth { get => _threeColumnsWidth; init => _threeColumnsWidth = Math.Clamp(value, ThreeColumnsWidthMinimum, ThreeColumnsWidthMaximum); }

    internal const int WatchHeightDefault = 410, WatchHeightMinimum = 240, WatchHeightMaximum = 700;
    private int _watchHeight = WatchHeightDefault;
    public int WatchHeight { get => _watchHeight; init => _watchHeight = Math.Clamp(value, WatchHeightMinimum, WatchHeightMaximum); }

    internal const int SourceHeightDefault = 520, SourceHeightMinimum = 320, SourceHeightMaximum = 800;
    private int _sourceHeight = SourceHeightDefault;
    public int SourceHeight { get => _sourceHeight; init => _sourceHeight = Math.Clamp(value, SourceHeightMinimum, SourceHeightMaximum); }

    internal const int NoticeReadingHeightDefault = 140, NoticeReadingHeightMinimum = 72, NoticeReadingHeightMaximum = 320;
    private int _noticeReadingHeight = NoticeReadingHeightDefault;
    public int NoticeReadingHeight { get => _noticeReadingHeight; init => _noticeReadingHeight = Math.Clamp(value, NoticeReadingHeightMinimum, NoticeReadingHeightMaximum); }

    internal const int ReplyLimitDefault = 4, ReplyLimitMinimum = 0, ReplyLimitMaximum = 8;
    private int _replyLimit = ReplyLimitDefault;
    public int ReplyLimit { get => _replyLimit; init => _replyLimit = Math.Clamp(value, ReplyLimitMinimum, ReplyLimitMaximum); }
}
