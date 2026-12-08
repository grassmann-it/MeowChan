using System;

namespace MeowChan;

public partial class Config
{
    internal const int BooruClosedTabsDepthDefault = 10;
    internal const int BooruClosedTabsDepthMinimum = 1;
    internal const int BooruClosedTabsDepthMaximum = 50;

    internal const int BooruTabMinWidthDefault = 112;
    internal const int BooruTabMaxWidthDefault = 240;
    internal const int BooruTabWidthMinimum = 80;
    internal const int BooruTabWidthMaximum = 480;

    public int BooruTabMinWidth { get; set; } = BooruTabMinWidthDefault;
    public int BooruTabMaxWidth { get; set; } = BooruTabMaxWidthDefault;
    public int BooruClosedTabsDepth { get; set; } = BooruClosedTabsDepthDefault;

    internal const int BooruActiveTabPreviewKiBDefault = 2048;
    internal const int BooruActiveTabPreviewKiBMinimum = 0;
    internal const int BooruActiveTabPreviewKiBMaximum = 4096;
    internal const int BooruOtherTabPreviewKiBDefault = 448;
    internal const int BooruOtherTabPreviewKiBMinimum = 0;
    internal const int BooruOtherTabPreviewKiBMaximum = 1024;
    public int BooruActiveTabPreviewKiB { get; set; } = BooruActiveTabPreviewKiBDefault;
    public int BooruOtherTabPreviewKiB { get; set; } = BooruOtherTabPreviewKiBDefault;

    private void NormalizeBooruTabs()
    {
        BooruActiveTabPreviewKiB = Math.Clamp(BooruActiveTabPreviewKiB, BooruActiveTabPreviewKiBMinimum, BooruActiveTabPreviewKiBMaximum);
        BooruOtherTabPreviewKiB = Math.Clamp(BooruOtherTabPreviewKiB, BooruOtherTabPreviewKiBMinimum, BooruOtherTabPreviewKiBMaximum);
        BooruClosedTabsDepth = Math.Clamp(BooruClosedTabsDepth, BooruClosedTabsDepthMinimum, BooruClosedTabsDepthMaximum);
        BooruTabMaxWidth = Math.Clamp(BooruTabMaxWidth, BooruTabWidthMinimum, BooruTabWidthMaximum);
        BooruTabMinWidth = Math.Clamp(BooruTabMinWidth, BooruTabWidthMinimum, BooruTabMaxWidth);
    }

    private void ValidateBooruTabs()
    {
        if (BooruActiveTabPreviewKiB is < BooruActiveTabPreviewKiBMinimum or > BooruActiveTabPreviewKiBMaximum)
            throw new ArgumentOutOfRangeException(nameof(BooruActiveTabPreviewKiB));
        if (BooruOtherTabPreviewKiB is < BooruOtherTabPreviewKiBMinimum or > BooruOtherTabPreviewKiBMaximum)
            throw new ArgumentOutOfRangeException(nameof(BooruOtherTabPreviewKiB));
        if (BooruClosedTabsDepth is < BooruClosedTabsDepthMinimum or > BooruClosedTabsDepthMaximum)
            throw new ArgumentOutOfRangeException(nameof(BooruClosedTabsDepth),
                $"Supported range is {BooruClosedTabsDepthMinimum} to {BooruClosedTabsDepthMaximum}.");
        if (BooruTabMaxWidth is < BooruTabWidthMinimum or > BooruTabWidthMaximum)
            throw new ArgumentOutOfRangeException(nameof(BooruTabMaxWidth));
        if (BooruTabMinWidth < BooruTabWidthMinimum || BooruTabMinWidth > BooruTabMaxWidth)
            throw new ArgumentOutOfRangeException(nameof(BooruTabMinWidth));
    }

    private void CopyBooruTabsFrom(Config source)
    {
        BooruActiveTabPreviewKiB = source.BooruActiveTabPreviewKiB;
        BooruOtherTabPreviewKiB = source.BooruOtherTabPreviewKiB;
        BooruClosedTabsDepth = source.BooruClosedTabsDepth;
        BooruTabMinWidth = source.BooruTabMinWidth;
        BooruTabMaxWidth = source.BooruTabMaxWidth;
    }
}
