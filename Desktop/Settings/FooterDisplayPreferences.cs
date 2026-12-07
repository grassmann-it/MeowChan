using System;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

internal enum FooterStatisticsMode { Off, Compact, Detailed }

internal enum FooterIoPlacement { Auto, Always, Off }

internal static class FooterIoPlacementCatalog
{
    internal static FooterIoPlacement Parse(string? value) => value?.Trim() switch
    {
        string mode when mode.Equals(nameof(FooterIoPlacement.Always), StringComparison.OrdinalIgnoreCase) => FooterIoPlacement.Always,
        string mode when mode.Equals(nameof(FooterIoPlacement.Off), StringComparison.OrdinalIgnoreCase) => FooterIoPlacement.Off,
        _ => FooterIoPlacement.Auto
    };

    internal static string Label(FooterIoPlacement value) => Texts.T(value switch
    {
        FooterIoPlacement.Always => "settings.footer.io.always",
        FooterIoPlacement.Off => "settings.footer.statistics.off",
        _ => "settings.footer.io.auto"
    });
}

internal readonly record struct FooterDisplayPreferences(bool Network, bool Disk, bool Status, bool IconsOnly = false, bool Detailed = false,
    FooterIoPlacement IoPlacement = FooterIoPlacement.Auto, bool TitleBarStatus = true,
    bool TitleBarGraph = true, bool TitleBarNetwork = true, bool TitleBarDisk = true, bool TitleBarDownloads = true, bool TitleBarProblems = true)
{
    internal static FooterDisplayPreferences FromConfig(Config config) =>
        new(config.ShowFooterNetwork, config.ShowFooterDisk, config.ShowFooterStatus, config.FooterIconsOnly, config.FooterStatisticsDetailed,
            FooterIoPlacementCatalog.Parse(config.FooterIoMode), config.ShowTitleBarStatus, config.ShowTitleBarGraph,
            config.ShowTitleBarNetwork, config.ShowTitleBarDisk, config.ShowTitleBarDownloads, config.ShowTitleBarProblems);

    internal bool ShowRates(bool headerVisible) =>
        IoPlacement == FooterIoPlacement.Always || IoPlacement == FooterIoPlacement.Auto && !headerVisible;

    internal FooterStatisticsMode StatisticsMode => !Status ? FooterStatisticsMode.Off
        : Detailed ? FooterStatisticsMode.Detailed : FooterStatisticsMode.Compact;

    // Settings drafts and the quick menu edit the same preferences. Only changed
    // draft fields should replace a newer choice from the menu.
    internal void ApplyChangesTo(Config config, FooterDisplayPreferences? baseline)
    {
        if (Network != baseline?.Network) config.ShowFooterNetwork = Network;
        if (Disk != baseline?.Disk) config.ShowFooterDisk = Disk;
        if (IoPlacement != baseline?.IoPlacement) config.FooterIoMode = IoPlacement.ToString();
        if (TitleBarStatus != baseline?.TitleBarStatus) config.ShowTitleBarStatus = TitleBarStatus;
        if (TitleBarGraph != baseline?.TitleBarGraph) config.ShowTitleBarGraph = TitleBarGraph;
        if (TitleBarNetwork != baseline?.TitleBarNetwork) config.ShowTitleBarNetwork = TitleBarNetwork;
        if (TitleBarDisk != baseline?.TitleBarDisk) config.ShowTitleBarDisk = TitleBarDisk;
        if (TitleBarDownloads != baseline?.TitleBarDownloads) config.ShowTitleBarDownloads = TitleBarDownloads;
        if (TitleBarProblems != baseline?.TitleBarProblems) config.ShowTitleBarProblems = TitleBarProblems;
        if (StatisticsMode != baseline?.StatisticsMode)
        {
            config.ShowFooterStatus = Status;
            config.FooterStatisticsDetailed = Detailed;
        }
        if (IconsOnly != baseline?.IconsOnly) config.FooterIconsOnly = IconsOnly;
    }
}
