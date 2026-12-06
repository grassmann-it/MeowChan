using System;

namespace MeowChan;

public partial class Config
{
    internal const int BooruClosedTabsDepthDefault = 10;
    internal const int BooruClosedTabsDepthMinimum = 1;
    internal const int BooruClosedTabsDepthMaximum = 50;

    public int BooruClosedTabsDepth { get; set; } = BooruClosedTabsDepthDefault;

    private void NormalizeBooruTabs() =>
        BooruClosedTabsDepth = Math.Clamp(BooruClosedTabsDepth, BooruClosedTabsDepthMinimum, BooruClosedTabsDepthMaximum);

    private void ValidateBooruTabs()
    {
        if (BooruClosedTabsDepth is < BooruClosedTabsDepthMinimum or > BooruClosedTabsDepthMaximum)
            throw new ArgumentOutOfRangeException(nameof(BooruClosedTabsDepth),
                $"Supported range is {BooruClosedTabsDepthMinimum} to {BooruClosedTabsDepthMaximum}.");
    }

    private void CopyBooruTabsFrom(Config source) =>
        BooruClosedTabsDepth = source.BooruClosedTabsDepth;
}
