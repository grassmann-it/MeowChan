using System;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Stats;

namespace MeowChan.Desktop;

/// <summary>
/// The title bar widget's menu shares the arrangement and element visibility preferences with Settings.
/// </summary>
internal static class HeaderIoMenu
{
    /// <summary>The radio group of the arrangement.</summary>
    internal const string Group = "header.io.graph";

    /// <summary>The id of the entry that selects <paramref name="value"/> (a value of <see cref="IoStatsDisplay.HeaderGraphChoices"/>).</summary>
    internal static string EntryId(string value) => Group + "." + value;

    /// <summary>The text key of a value: the one the settings list shows for it.</summary>
    internal static string TextKey(string value) => value switch
    {
        IoStatsDisplay.HeaderGraphNetwork => "stats.headerGraph.network",
        IoStatsDisplay.HeaderGraphDisk => "stats.headerGraph.disk",
        IoStatsDisplay.HeaderGraphNetworkAndDisk => "stats.headerGraph.networkAndDisk",
        IoStatsDisplay.HeaderGraphSideBySide => "stats.headerGraph.sideBySide",
        IoStatsDisplay.HeaderGraphText => "stats.headerGraph.text",
        IoStatsDisplay.HeaderGraphOff => "stats.headerGraph.off",
        _ => "stats.headerGraph.auto"
    };

    /// <param name="current">The confirmed header settings.</param>
    /// <param name="choose">Selects a value of <see cref="IoStatsDisplay.HeaderGraphChoices"/>; it is not called for the value already selected.</param>
    /// <param name="saveElement">Stores the new visibility of one element.</param>
    /// <param name="openStatistics">Opens the statistics page on the Status page (command <c>navigation.status</c>).</param>
    /// <param name="openSettings">Opens the settings at the statistics block (command <c>navigation.settings</c>).</param>
    internal static ContextMenuBuilder Compose(Config current, Action<string> choose, Action<Action<Config>> saveElement,
        Action openStatistics, Action openSettings)
    {
        ArgumentNullException.ThrowIfNull(choose);
        ArgumentNullException.ThrowIfNull(saveElement);
        ArgumentNullException.ThrowIfNull(openStatistics);
        ArgumentNullException.ThrowIfNull(openSettings);
        string selected = IoStatsDisplay.NormalizeHeaderGraph(current.StatsHeaderGraph);
        FooterDisplayPreferences visibility = FooterDisplayPreferences.FromConfig(current);
        ContextMenuBuilder menu = new ContextMenuBuilder().Named(Texts.T("header.io.menu.name"));
        foreach (string value in IoStatsDisplay.HeaderGraphChoices)
        {
            string chosen = value;
            menu.Radio(Group, EntryId(value), Texts.T(TextKey(value)), value == selected, () => { if (chosen != selected) choose(chosen); });
        }
        return menu.Section()
            .Check("header.io.show.graph", Texts.T("settings.titleBar.elements.graph"), visibility.TitleBarGraph,
                () => saveElement(config => config.ShowTitleBarGraph = !visibility.TitleBarGraph), icon: "monitor")
            .Check("header.io.show.network", Texts.T("settings.titleBar.elements.network"), visibility.TitleBarNetwork,
                () => saveElement(config => config.ShowTitleBarNetwork = !visibility.TitleBarNetwork), icon: "activity")
            .Check("header.io.show.disk", Texts.T("settings.titleBar.elements.disk"), visibility.TitleBarDisk,
                () => saveElement(config => config.ShowTitleBarDisk = !visibility.TitleBarDisk), icon: "hard-drive")
            .Check("header.io.show.downloads", Texts.T("footer.statistics.active"), visibility.TitleBarDownloads,
                () => saveElement(config => config.ShowTitleBarDownloads = !visibility.TitleBarDownloads), icon: "download")
            .Check("header.io.show.problems", Texts.T("footer.statistics.problems"), visibility.TitleBarProblems,
                () => saveElement(config => config.ShowTitleBarProblems = !visibility.TitleBarProblems), icon: "x-circle")
            .Section()
            .Command("navigation.status", openStatistics, label: Texts.T("header.io.menu.openStatistics"))
            .Command("navigation.settings", openSettings, label: Texts.T("header.io.menu.settings"));
    }
}
