using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Ursa.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using SearchBox = MeowChan.Desktop.Controls.SearchBox;
using MeowChan.Desktop.Plugins;

namespace MeowChan.DesktopSmoke;

/// <summary>
/// One card per plugin or undescribed candidate, active plugins before disabled ones, a "needs attention" chip that the ordering
/// never hides, and the files chosen inside the detail. Passive fixture: nothing is compiled, described or started.
/// </summary>
internal static class PluginGroupChecks
{
    internal static async Task RunAsync(MainWindow window)
    {
        PluginUxFixture fixture = await PluginUxFixture.CreateAsync(Path.Combine(Config.GetConfigDirectory(), "plugin-group-checks"));
        await fixture.AddSecondSourceFileAsync();
        // The image filter (alphabetically after the source) is the active one, the source plugin is disabled: order is by state.
        var state = await fixture.Store.ReadAsync();
        state = await fixture.Store.SetEnabledAsync(PluginUxFixture.FilterPluginId, true, state.Revision);
        await fixture.Store.SetEnabledAsync(PluginUxFixture.SourcePluginId, false, state.Revision);
        string language = Texts.Language;
        ContentControl host = MergedSourcesSmoke.EnsureSourcesHost(window);
        object? retained = host.Content;
        SourcesPage sources = MergedSourcesSmoke.Create(fixture.Services, out PluginsPage page); host.Content = sources;
        try
        {
            Texts.SetLanguage("en");
            MergedSourcesSmoke.OpenPlugins(window);
            await page.ActivateAsync();
            var list = page.FindControl<PluginSelectionList>("PluginCards")!;
            const int expectedRowCount = 3;
            Require(list.Matches.Count == expectedRowCount && list.Matches.Count(row => row.Id == "plugin:" + PluginUxFixture.SourcePluginId) == 1,
                "Candidates of one plugin did not share a row, or an unknown candidate disappeared.");
            Require(list.Items.OfType<PluginListRow>().Where(row => row.IsGroup).Select(row => row.Group)
                .SequenceEqual([PluginListGroup.Chans, PluginListGroup.Other]), "The grouped plugin order is incorrect.");
            SearchBox search = page.FindControl<SearchBox>("PluginListSearch")!;
            Require(search.ResultText == null && Equals(ToolTip.GetTip(search), Texts.T("plugins.list.results", expectedRowCount, expectedRowCount)),
                "The unfiltered count is missing from the search tooltip or duplicated in the field.");
            page.Select(PluginUxFixture.SourceKey);
            string? sourceRow = list.Current?.Id;
            // The detail lists both files; choosing the other one shows its entry while the card stays the same.
            StackPanel files = page.FindControl<StackPanel>("PluginFilesPanel")!;
            Require(files.IsVisible && page.FindControl<TextBlock>("PluginFilesHeading")!.Text == Texts.T("plugins.files", 2), "The detail does not list the plugin's files.");
            Button[] choices = page.FindControl<StackPanel>("PluginFileChoices")!.Children.OfType<Button>()
                .Concat(page.FindControl<StackPanel>("PluginOlderBuilds")!.Children.OfType<Button>()).ToArray();
            Button? secondFile = choices.FirstOrDefault(button => (string?)button.Tag == PluginUxFixture.SecondSourceKey);
            Require(choices.Length == 2 && secondFile != null && choices.Any(button => (string?)button.Tag == PluginUxFixture.SourceKey),
                "The build list must contain the current build and exactly the other source candidate.");
            secondFile!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Settle();
            Require(page.Selected is { Key: PluginUxFixture.SecondSourceKey, PluginId: PluginUxFixture.SourcePluginId }
                && list.Current?.Id == sourceRow && list.Matches.Count == expectedRowCount,
                "Choosing the second file did not show it under the same card.");
            // A problem is shown on the card, wherever the ordering puts it. A switched-off source stays quiet, so turn it on
            // before the failing observation.
            long revision = (await fixture.Store.ReadAsync()).Revision;
            await fixture.Store.SetEnabledAsync(PluginUxFixture.SourcePluginId, true, revision);
            await fixture.FailSourceAsync(missing: false);
            await page.RefreshAsync();
            // The failed build is the selected one, so the representative row asks for a step; the valid older candidate
            // alone stays quiet.
            page.Select(PluginUxFixture.SourceKey);
            await Settle();
            Require(list.Current?.Problem == true && list.Current.Warning,
                "The selected failed build did not show a warning on its row.");

            Texts.SetLanguage("de");
            await page.RefreshAsync();
            Require(page.FindControl<TextBlock>("PluginFilesHeading")!.Text == Texts.T("plugins.files", 2), "The files heading did not follow the language.");
            Require(fixture.ForbiddenCalls == 0, "The group checks compiled, described, started or probed a plugin.");
            Console.WriteLine("PLUGIN_GROUP_CHECKS PASS: plugin IDs, separate undescribed candidate, SDK groups, files in the detail, warning status.");
        }
        finally { sources.EndLifetime(); host.Content = retained; Texts.SetLanguage(language); }
    }

    private static async Task Settle()
    {
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
    }

    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
