namespace MeowChan.Desktop;

internal enum FooterStatisticsMode { Off, Compact, Detailed }

internal readonly record struct FooterDisplayPreferences(bool Network, bool Disk, bool Status, bool IconsOnly = false, bool Detailed = false)
{
    internal static FooterDisplayPreferences FromConfig(Config config) =>
        new(config.ShowFooterNetwork, config.ShowFooterDisk, config.ShowFooterStatus, config.FooterIconsOnly, config.FooterStatisticsDetailed);

    internal FooterStatisticsMode StatisticsMode => !Status ? FooterStatisticsMode.Off
        : Detailed ? FooterStatisticsMode.Detailed : FooterStatisticsMode.Compact;

    // Settings drafts and the quick menu edit the same preferences. Only changed
    // draft fields should replace a newer choice from the menu.
    internal void ApplyChangesTo(Config config, FooterDisplayPreferences? baseline)
    {
        if (Network != baseline?.Network) config.ShowFooterNetwork = Network;
        if (Disk != baseline?.Disk) config.ShowFooterDisk = Disk;
        if (StatisticsMode != baseline?.StatisticsMode)
        {
            config.ShowFooterStatus = Status;
            config.FooterStatisticsDetailed = Detailed;
        }
        if (IconsOnly != baseline?.IconsOnly) config.FooterIconsOnly = IconsOnly;
    }
}
