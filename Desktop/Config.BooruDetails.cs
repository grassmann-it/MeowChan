using System;
using System.Collections.Generic;

namespace MeowChan;

public partial class Config
{
    public int BooruDetailGroupCountThreshold { get; set; } = BooruDetailGroupCountThresholdDefault;
    internal const int BooruDetailGroupCountThresholdDefault = 5;
    public int BooruDetailFilterThreshold { get; set; } = BooruDetailFilterThresholdDefault;
    internal const int BooruDetailFilterThresholdDefault = 60;
    public int BooruDetailFilterInlineWidth { get; set; } = BooruDetailFilterInlineWidthDefault;
    internal const int BooruDetailFilterInlineWidthDefault = 420;
    public int BooruDetailFilterMinimumWidth { get; set; } = BooruDetailFilterMinimumWidthDefault;
    internal const int BooruDetailFilterMinimumWidthDefault = 224;
    public int BooruDetailFilterDelayMs { get; set; } = BooruDetailFilterDelayMsDefault;
    internal const int BooruDetailFilterDelayMsDefault = 150;
    public int BooruDetailMainTagLimit { get; set; } = BooruDetailMainTagLimitDefault;
    internal const int BooruDetailMainTagLimitDefault = 30;
    public int BooruDetailSecondaryTagLimit { get; set; } = BooruDetailSecondaryTagLimitDefault;
    internal const int BooruDetailSecondaryTagLimitDefault = 6;
    public int BooruDetailCreditTagLimit { get; set; } = BooruDetailCreditTagLimitDefault;
    internal const int BooruDetailCreditTagLimitDefault = 12;
    public int BooruDetailTagLimitTolerance { get; set; } = BooruDetailTagLimitToleranceDefault;
    internal const int BooruDetailTagLimitToleranceDefault = 4;
    public int BooruDetailVisibleTagRows { get; set; } = 3;
    public int BooruDetailFactStackWidth { get; set; } = BooruDetailFactStackWidthDefault;
    internal const int BooruDetailFactStackWidthDefault = 260;
    public int BooruDetailFactPairWidth { get; set; } = BooruDetailFactPairWidthDefault;
    internal const int BooruDetailFactPairWidthDefault = 480;
    public int BooruDetailHorizontalTagMinimumWidth { get; set; } = BooruDetailHorizontalTagMinimumWidthDefault;
    internal const int BooruDetailHorizontalTagMinimumWidthDefault = 260;
    public int BooruDetailInfoColumnWidth { get; set; } = BooruDetailInfoColumnWidthDefault;
    internal const int BooruDetailInfoColumnWidthDefault = 340;
    public int BooruDetailHorizontalDetailsMinimumWidth { get; set; } = BooruDetailHorizontalDetailsMinimumWidthDefault;
    internal const int BooruDetailHorizontalDetailsMinimumWidthDefault = 320;

    internal sealed record BooruDetailLimit(string Name, string Label, int Default, int Minimum, int Maximum,
        string Unit, Func<Config, int> Read, Action<Config, int> Write);

    internal static IReadOnlyList<BooruDetailLimit> BooruDetailLimits { get; } =
    [
        new(nameof(BooruDetailGroupCountThreshold), "settings.booruDetails.groupCountThreshold",
            BooruDetailGroupCountThresholdDefault, 1, 50, "settings.unitCount",
            config => config.BooruDetailGroupCountThreshold, (config, value) => config.BooruDetailGroupCountThreshold = value),
        new(nameof(BooruDetailFilterThreshold), "settings.booruDetails.filterThreshold",
            BooruDetailFilterThresholdDefault, 1, 500, "settings.unitCount",
            config => config.BooruDetailFilterThreshold, (config, value) => config.BooruDetailFilterThreshold = value),
        new(nameof(BooruDetailFilterInlineWidth), "settings.booruDetails.filterInlineWidth",
            BooruDetailFilterInlineWidthDefault, 240, 800, "settings.unitDip",
            config => config.BooruDetailFilterInlineWidth, (config, value) => config.BooruDetailFilterInlineWidth = value),
        new(nameof(BooruDetailFilterMinimumWidth), "settings.booruDetails.filterMinimumWidth",
            BooruDetailFilterMinimumWidthDefault, 96, 360, "settings.unitDip",
            config => config.BooruDetailFilterMinimumWidth, (config, value) => config.BooruDetailFilterMinimumWidth = value),
        new(nameof(BooruDetailFilterDelayMs), "settings.booruDetails.filterDelayMs",
            BooruDetailFilterDelayMsDefault, 0, 1000, "settings.unitMilliseconds",
            config => config.BooruDetailFilterDelayMs, (config, value) => config.BooruDetailFilterDelayMs = value),
        new(nameof(BooruDetailMainTagLimit), "settings.booruDetails.mainTagLimit",
            BooruDetailMainTagLimitDefault, 10, 150, "settings.unitCount",
            config => config.BooruDetailMainTagLimit, (config, value) => config.BooruDetailMainTagLimit = value),
        new(nameof(BooruDetailSecondaryTagLimit), "settings.booruDetails.secondaryTagLimit",
            BooruDetailSecondaryTagLimitDefault, 1, 50, "settings.unitCount",
            config => config.BooruDetailSecondaryTagLimit, (config, value) => config.BooruDetailSecondaryTagLimit = value),
        new(nameof(BooruDetailCreditTagLimit), "settings.booruDetails.creditTagLimit",
            BooruDetailCreditTagLimitDefault, 4, 100, "settings.unitCount",
            config => config.BooruDetailCreditTagLimit, (config, value) => config.BooruDetailCreditTagLimit = value),
        new(nameof(BooruDetailTagLimitTolerance), "settings.booruDetails.tagLimitTolerance",
            BooruDetailTagLimitToleranceDefault, 0, 12, "settings.unitCount",
            config => config.BooruDetailTagLimitTolerance, (config, value) => config.BooruDetailTagLimitTolerance = value),
        new(nameof(BooruDetailVisibleTagRows), "settings.booruDetails.visibleTagRows",
            3, 2, 8, "settings.unitCount",
            config => config.BooruDetailVisibleTagRows, (config, value) => config.BooruDetailVisibleTagRows = value),
        new(nameof(BooruDetailFactStackWidth), "settings.booruDetails.factStackWidth",
            BooruDetailFactStackWidthDefault, 180, 480, "settings.unitDip",
            config => config.BooruDetailFactStackWidth, (config, value) => config.BooruDetailFactStackWidth = value),
        new(nameof(BooruDetailFactPairWidth), "settings.booruDetails.factPairWidth",
            BooruDetailFactPairWidthDefault, 320, 900, "settings.unitDip",
            config => config.BooruDetailFactPairWidth, (config, value) => config.BooruDetailFactPairWidth = value),
        new(nameof(BooruDetailHorizontalTagMinimumWidth), "settings.booruDetails.horizontalTagMinimumWidth",
            BooruDetailHorizontalTagMinimumWidthDefault, 200, 640, "settings.unitDip",
            config => config.BooruDetailHorizontalTagMinimumWidth, (config, value) => config.BooruDetailHorizontalTagMinimumWidth = value),
        new(nameof(BooruDetailInfoColumnWidth), "settings.booruDetails.infoColumnWidth",
            BooruDetailInfoColumnWidthDefault, 240, 600, "settings.unitDip",
            config => config.BooruDetailInfoColumnWidth, (config, value) => config.BooruDetailInfoColumnWidth = value),
        new(nameof(BooruDetailHorizontalDetailsMinimumWidth), "settings.booruDetails.horizontalDetailsMinimumWidth",
            BooruDetailHorizontalDetailsMinimumWidthDefault, 240, 640, "settings.unitDip",
            config => config.BooruDetailHorizontalDetailsMinimumWidth, (config, value) => config.BooruDetailHorizontalDetailsMinimumWidth = value),
    ];

    internal readonly record struct BooruDetailOptions(
        int GroupCountThreshold,
        int FilterThreshold,
        int FilterInlineWidth,
        int FilterMinimumWidth,
        int FilterDelayMs,
        int MainTagLimit,
        int SecondaryTagLimit,
        int CreditTagLimit,
        int TagLimitTolerance,
        int VisibleTagRows,
        int FactStackWidth,
        int FactPairWidth,
        int HorizontalTagMinimumWidth,
        int InfoColumnWidth,
        int HorizontalDetailsMinimumWidth);

    internal static BooruDetailOptions GetBooruDetailOptions(Config config) => new(
        config.BooruDetailGroupCountThreshold,
        config.BooruDetailFilterThreshold,
        config.BooruDetailFilterInlineWidth,
        config.BooruDetailFilterMinimumWidth,
        config.BooruDetailFilterDelayMs,
        config.BooruDetailMainTagLimit,
        config.BooruDetailSecondaryTagLimit,
        config.BooruDetailCreditTagLimit,
        config.BooruDetailTagLimitTolerance,
        config.BooruDetailVisibleTagRows,
        config.BooruDetailFactStackWidth,
        config.BooruDetailFactPairWidth,
        config.BooruDetailHorizontalTagMinimumWidth,
        config.BooruDetailInfoColumnWidth,
        config.BooruDetailHorizontalDetailsMinimumWidth);

    private void ValidateBooruDetailLimits()
    {
        foreach (BooruDetailLimit limit in BooruDetailLimits)
        {
            int value = limit.Read(this);
            if (value < limit.Minimum || value > limit.Maximum)
                throw new ArgumentOutOfRangeException(limit.Name);
        }
    }
}
