using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class WorkspaceViewResetTests
{
    private static Config Reload(Config saved) => JsonSerializer.Deserialize(
        JsonSerializer.Serialize(saved, ConfigJsonContext.Default.Config), ConfigJsonContext.Default.Config)!;

    [Fact]
    public void OnlyExplicitResetReplacesSavedAlwaysWithTheNewProfileDefault() => BooruComponentDispatcher.Run(() =>
    {
        using var platform = BooruReviewTestPlatform.Enter();
        Config saved = Reload(new Config { BooruTileInfo = "Always" });
        BooruUiHarness harness = new();
        harness.Serve(pages: 1);
        using BooruWorkbenchModel model = new(harness.Services);
        using BooruWorkbenchView view = new(model, ownsModel: false);
        view.SaveTileInfo = info => saved.BooruTileInfo = info.ToString();
        view.RestoreResultView(BooruResultView.Grid, MediaTileSize.Medium, info: BooruTilePreferences.ParseInfo(saved.BooruTileInfo));
        var window = new Window { Content = view, Width = 1440, Height = 900 };
        try
        {
            window.Show();
            BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(model.Search, "cat"));
            ContextGestures.Settle(window);
            var trigger = Assert.Single(view.GetVisualDescendants().OfType<Button>(), b => b.Name == "BooruViewButton");
            var menu = Assert.IsType<ViewFlyout>(typeof(BooruWorkbenchView)
                .GetField("_booruView", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view));
            menu.Show(trigger);
            Assert.True(menu.Model.Find("booru.tiles.info.always")!.Checked);
            Assert.Equal("Always", saved.BooruTileInfo);
            Assert.IsType<Button>(menu.EditorOf("booru.view.reset")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContextGestures.Settle(window);
            menu.Show(trigger);
            Assert.True(menu.Model.Find("booru.tiles.info.hover")!.Checked);
            Assert.Equal(new Config().BooruTileInfo, Reload(saved).BooruTileInfo);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ThreadVisibilityResetOnlyChangesTheActiveView(bool largeReader) => BooruComponentDispatcher.Run(() =>
    {
        using var platform = BooruReviewTestPlatform.Enter();
        Config saved = new() { ArchiveThreadListHidden = true, ReaderLargeThreadListShown = true };
        ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
        page.ArchiveThreadListHiddenPreference = saved.ArchiveThreadListHidden;
        page.ReaderLargeThreadListShownPreference = saved.ReaderLargeThreadListShown;
        page.QuickSettingsHost = new QuickSettingsHost
        {
            CurrentConfig = () => saved,
            SaveAsync = change => { change(saved); return Task.CompletedTask; }
        };
        Control content = largeReader ? page.DetachReader() : page;
        var window = new Window { Content = content, Width = 1600, Height = 900 };
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            page.OpenReaderQuickSettings();
            var menu = Assert.IsType<ViewFlyout>(page.ReaderQuickSettings);
            Assert.Equal(largeReader, menu.Model.Find("archive.thread-list.toggle")!.Checked);
            Assert.IsType<Button>(menu.EditorOf("reader.view.reset")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContextGestures.Settle(window);
            page.OpenReaderQuickSettings();
            Assert.Equal(!largeReader, page.ReaderQuickSettings!.Model.Find("archive.thread-list.toggle")!.Checked);
            Config reloaded = Reload(saved);
            Assert.Equal(largeReader, reloaded.ArchiveThreadListHidden);
            Assert.Equal(!largeReader, reloaded.ReaderLargeThreadListShown);
            Assert.Equal(reloaded.ArchiveThreadListHidden, page.ArchiveThreadListHiddenPreference);
            Assert.Equal(reloaded.ReaderLargeThreadListShown, page.ReaderLargeThreadListShownPreference);
        }
        finally
        {
            window.Content = null;
            if (largeReader) page.AttachReader(content);
            window.Close();
            page.EndLifetime();
        }
    });
}
