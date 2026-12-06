using System.Text.RegularExpressions;
using System.Runtime.CompilerServices;

namespace MeowChan.DesktopTests;

// UIX-03 (accent budget): the filled accent button is the one primary action of a view. Empty-state buttons are normal buttons (the Rules
// overview is the documented exception: while its empty state shows, that button is the page's only primary, see RulesOverviewTests), and
// the wordmark no longer spends the accent. Selection stays the tinted AccentSurface with the accent bar (UIX-01/02 styles). Parsed sources only.
public sealed class AccentBudgetTests
{
    [Theory,
     InlineData("Desktop/Shell/MainWindow.axaml", "ThreadsEmptyImportButton"), InlineData("Desktop/Shell/MainWindow.axaml", "ThreadsEmptySearchButton"),
     InlineData("Desktop/Shell/MainWindow.axaml", "BoardsEmptyImportButton"), InlineData("Desktop/Shell/MainWindow.axaml", "BoardsEmptySearchButton"),
     InlineData("Desktop/Views/Sources/SourcesPage.axaml", "SourcesEmptyAdd"),
     InlineData("Desktop/Views/Plugins/PluginsPage.axaml", "PluginsEmptyAdd"), InlineData("Desktop/Views/Plugins/PluginsPage.axaml", "PluginsEmptyReset"),
     InlineData("Desktop/Views/Archive/ArchivePage.axaml", "ArchiveGoDownloads"), InlineData("Desktop/Views/Archive/ArchivePage.axaml", "ArchiveResetFilters")]
    public void AnEmptyStateButtonIsANormalButton(string file, string name)
    {
        Match tag = Regex.Match(File.ReadAllText(Root(file)), @"<Button x:Name=""" + name + @"""[^>]*>");
        Assert.True(tag.Success, name);
        Assert.DoesNotContain("primary", tag.Value);
    }

    [Fact]
    public void TheWordmarkDoesNotSpendTheAccent()
    {
        string line = File.ReadAllLines(Root("Desktop/Shell/MainWindow.axaml")).Single(text => text.Contains("x:Name=\"WorkspaceWordmark\""));
        Assert.DoesNotContain("Workspace.Accent", line);
    }

    private static string Root(string path, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", path));
}
