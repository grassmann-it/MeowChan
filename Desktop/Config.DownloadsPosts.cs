using System;

namespace MeowChan;

public partial class Config
{
    private DownloadsPostsLayoutSettings _downloadsPostsLayout = new();

    public DownloadsPostsLayoutSettings DownloadsPostsLayout
    {
        get => _downloadsPostsLayout;
        set => _downloadsPostsLayout = value ?? throw new ArgumentNullException(nameof(value));
    }
}

public sealed record DownloadsPostsLayoutSettings
{
    internal const bool SideRepliesEnabledDefault = true;
    public bool SideRepliesEnabled { get; init; } = SideRepliesEnabledDefault;

    internal const int ShortPostMaxCharsDefault = 100, ShortPostMaxCharsMinimum = 20, ShortPostMaxCharsMaximum = 240;
    private int _shortPostMaxChars = ShortPostMaxCharsDefault;
    public int ShortPostMaxChars { get => _shortPostMaxChars; init => _shortPostMaxChars = Math.Clamp(value, ShortPostMaxCharsMinimum, ShortPostMaxCharsMaximum); }

    internal const int ShortPostMaxLinesDefault = 2, ShortPostMaxLinesMinimum = 1, ShortPostMaxLinesMaximum = 4;
    private int _shortPostMaxLines = ShortPostMaxLinesDefault;
    public int ShortPostMaxLines { get => _shortPostMaxLines; init => _shortPostMaxLines = Math.Clamp(value, ShortPostMaxLinesMinimum, ShortPostMaxLinesMaximum); }

    internal const int SidePostTextMinWidthDefault = 280, SidePostTextMinWidthMinimum = 240, SidePostTextMinWidthMaximum = 480;
    private int _sidePostTextMinWidth = SidePostTextMinWidthDefault;
    public int SidePostTextMinWidth { get => _sidePostTextMinWidth; init => _sidePostTextMinWidth = Math.Clamp(value, SidePostTextMinWidthMinimum, SidePostTextMinWidthMaximum); }

    internal const int SideReplyMinWidthDefault = 320, SideReplyMinWidthMinimum = 280, SideReplyMinWidthMaximum = 480;
    private int _sideReplyMinWidth = SideReplyMinWidthDefault;
    public int SideReplyMinWidth { get => _sideReplyMinWidth; init => _sideReplyMinWidth = Math.Clamp(value, SideReplyMinWidthMinimum, SideReplyMinWidthMaximum); }

    internal const int SideReplyMaxWidthDefault = 440, SideReplyMaxWidthMinimum = 320, SideReplyMaxWidthMaximum = 640;
    private int _sideReplyMaxWidth = SideReplyMaxWidthDefault;
    public int SideReplyMaxWidth
    {
        get => Math.Max(_sideReplyMinWidth, _sideReplyMaxWidth);
        init => _sideReplyMaxWidth = Math.Clamp(value, SideReplyMaxWidthMinimum, SideReplyMaxWidthMaximum);
    }

    internal const int ReplyPreviewMaxLinesDefault = 3, ReplyPreviewMaxLinesMinimum = 1, ReplyPreviewMaxLinesMaximum = 6;
    private int _replyPreviewMaxLines = ReplyPreviewMaxLinesDefault;
    public int ReplyPreviewMaxLines { get => _replyPreviewMaxLines; init => _replyPreviewMaxLines = Math.Clamp(value, ReplyPreviewMaxLinesMinimum, ReplyPreviewMaxLinesMaximum); }

    internal const int InitialVisibleRepliesDefault = 2, InitialVisibleRepliesMinimum = 1, InitialVisibleRepliesMaximum = 5;
    private int _initialVisibleReplies = InitialVisibleRepliesDefault;
    public int InitialVisibleReplies { get => _initialVisibleReplies; init => _initialVisibleReplies = Math.Clamp(value, InitialVisibleRepliesMinimum, InitialVisibleRepliesMaximum); }

    internal const int FilterActionLabelsWidthDefault = 600, FilterActionLabelsWidthMinimum = 480, FilterActionLabelsWidthMaximum = 800;
    private int _filterActionLabelsWidth = FilterActionLabelsWidthDefault;
    public int FilterActionLabelsWidth { get => _filterActionLabelsWidth; init => _filterActionLabelsWidth = Math.Clamp(value, FilterActionLabelsWidthMinimum, FilterActionLabelsWidthMaximum); }

    internal const int FilterSearchMinWidthDefault = 160, FilterSearchMinWidthMinimum = 120, FilterSearchMinWidthMaximum = 280;
    private int _filterSearchMinWidth = FilterSearchMinWidthDefault;
    public int FilterSearchMinWidth { get => _filterSearchMinWidth; init => _filterSearchMinWidth = Math.Clamp(value, FilterSearchMinWidthMinimum, FilterSearchMinWidthMaximum); }
}
