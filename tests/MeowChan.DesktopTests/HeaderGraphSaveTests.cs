using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class HeaderGraphSaveTests
{
    [Fact]
    public void PendingChoiceBlocksAnotherCommandAndWriteFailureRestoresTheOriginal() =>
        DownloadWindowFixture.Run(async fixture =>
        {
            fixture.Layout();
            DesktopSessionHost host = fixture.Window.SessionHost;
            ContextMenuHost menu = fixture.Window.HeaderIoMenuHost!;
            string original = host.Config.StatsHeaderGraph;
            menu.Show();
            ContextMenu choices = Assert.IsType<ContextMenu>(menu.OpenMenu);
            host.BeforeFinalWriteIoForTests = unit =>
            {
                if (unit == "view") throw new IOException("Simulated write failure");
            };
            try
            {
                Choose(choices, "Disk");
                Choose(choices, "Network");
                Assert.Equal("Disk", host.Config.StatsHeaderGraph);
                menu.Show();
                Assert.Null(menu.OpenMenu);
                await BooruComponentDispatcher.WaitUntilAsync(() => host.Config.StatsHeaderGraph == original, "header rollback");
                Assert.Equal(original, Config.LoadConfig(host.ProfileDirectory).StatsHeaderGraph);
            }
            finally { host.BeforeFinalWriteIoForTests = null; }

            menu.Show();
            Choose(Assert.IsType<ContextMenu>(menu.OpenMenu), "Network");
            menu.Close();
            await BooruComponentDispatcher.WaitUntilAsync(() => host.ViewPreferenceWrites > 0 && host.PreferenceWriteCounts == (0, 0, 0),
                "successful retry");
            Assert.Equal("Network", Config.LoadConfig(host.ProfileDirectory).StatsHeaderGraph);
        });

    [Fact]
    public void FailedEditorRefreshKeepsTheSavedChoice() => DownloadWindowFixture.Run(async fixture =>
    {
        MainWindow window = fixture.Window;
        SettingsEditor editor = window.SettingsEditor;
        fixture.Layout();
        bool refreshed = false;
        editor.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName != nameof(editor.SelectedStatsHeaderGraph) || refreshed) return;
            refreshed = true;
            throw new InvalidOperationException("Simulated refresh failure");
        };

        ContextMenuHost menu = window.HeaderIoMenuHost!;
        menu.Show();
        Choose(Assert.IsType<ContextMenu>(menu.OpenMenu), "Disk");
        menu.Close();
        await BooruComponentDispatcher.WaitUntilAsync(() => refreshed, "settings refresh");
        Assert.Equal("Disk", window.SessionHost.Config.StatsHeaderGraph);
        Assert.Equal("Disk", Config.LoadConfig(window.SessionHost.ProfileDirectory).StatsHeaderGraph);
        menu.Show();
        Assert.NotNull(menu.OpenMenu);
        menu.Close();
    });

    private static void Choose(ContextMenu menu, string graph) =>
        Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, HeaderIoMenu.EntryId(graph)))
            .Command!.Execute(null);
}
