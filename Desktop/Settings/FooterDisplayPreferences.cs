namespace MeowChan.Desktop;

internal readonly record struct FooterDisplayPreferences(bool IconsOnly = false, bool TitleBarStatus = true,
    bool TitleBarGraph = true, bool TitleBarNetwork = true, bool TitleBarDisk = true, bool TitleBarDownloads = true, bool TitleBarProblems = true)
{
    internal static FooterDisplayPreferences FromConfig(Config config) =>
        new(config.FooterIconsOnly, config.ShowTitleBarStatus, config.ShowTitleBarGraph,
            config.ShowTitleBarNetwork, config.ShowTitleBarDisk, config.ShowTitleBarDownloads, config.ShowTitleBarProblems);

    // Settings drafts and the quick menu edit the same preferences. Only changed
    // draft fields should replace a newer choice from the menu.
    internal void ApplyChangesTo(Config config, FooterDisplayPreferences? baseline)
    {
        if (TitleBarStatus != baseline?.TitleBarStatus) config.ShowTitleBarStatus = TitleBarStatus;
        if (TitleBarGraph != baseline?.TitleBarGraph) config.ShowTitleBarGraph = TitleBarGraph;
        if (TitleBarNetwork != baseline?.TitleBarNetwork) config.ShowTitleBarNetwork = TitleBarNetwork;
        if (TitleBarDisk != baseline?.TitleBarDisk) config.ShowTitleBarDisk = TitleBarDisk;
        if (TitleBarDownloads != baseline?.TitleBarDownloads) config.ShowTitleBarDownloads = TitleBarDownloads;
        if (TitleBarProblems != baseline?.TitleBarProblems) config.ShowTitleBarProblems = TitleBarProblems;
        if (IconsOnly != baseline?.IconsOnly) config.FooterIconsOnly = IconsOnly;
    }
}
