using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.WorkViews;
using Ursa.Controls;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ToolbarWidthRegressionTests
{
    [Fact]
    public void TheReaderAndArchiveSelectionKeepEveryFittingActionAtWorkspaceWidths() =>
        SavedMediaReaderTests.Run((page, window) =>
        {
            page.ArchiveColumnModePreference = WorkViewSetting.AdvancedName;
            page.OpenGallery = (_, _, _) => Task.CompletedTask;
            page.OpenMediaGallery = (_, _, _) => Task.CompletedTask;
            page.AddToTagQueue = _ => Task.FromResult(string.Empty);
            page.FindSimilarMediaRequested = _ => { };
            page.MediaTilesPreference = true;
            var tabs = page.FindControl<TabControl>("ArchiveContentTabs")!;
            var reader = page.FindControl<ActionToolBar>("ReaderToolbar")!;
            var selection = page.FindControl<ActionToolBar>("ReaderMediaActions")!;
            foreach (int width in new[] { 1920, 1280, 800 })
            {
                BooruReviewTestPlatform.Resize(window, width);
                tabs.SelectedIndex = 0;
                ContextGestures.Settle(window);
                Assert.Contains(reader.DirectHost!.Children, item => item.Name == "ReaderThreadOpen");
                CheckFit(reader);

                tabs.SelectedItem = page.FindControl<TabItem>("ArchiveMediaTab");
                ContextGestures.Settle(window);
                var tiles = page.FindControl<ListBox>("ArchiveMediaTiles")!;
                tiles.SelectedIndex = 0;
                ContextGestures.Settle(window);
                Assert.Contains(selection.DirectHost!.Children, item => item.Name == "ArchiveMediaSelectionGallery");
                Assert.Contains(selection.GeneratedItems, item => item.IsVisible && item.Name == "ArchiveMediaSelectionQueue");
                CheckFit(selection);
            }
        });

    [Fact]
    public void TheDownloadsDetailHeadKeepsFittingActionsInlineAndMovesOnlyUnfittingActions() =>
        DownloadWindowFixture.Run(fixture =>
        {
            var thread = DownloadWindowFixture.Thread(1, directory: "offline-fixture");
            fixture.ShowThreads([thread with
            {
                Snapshot = thread.Snapshot with { Content = new ThreadContentStatus(true, DateTimeOffset.UnixEpoch, null, null, 2) }
            }]);
            fixture.Select(1);
            fixture.CallWindow("OpenWorkspaceDetails");
            var row = fixture.Find<ActionLabelRow>("InspectorActionRow");
            var more = fixture.Find<Button>("InspectorMoreActions");
            MenuFlyout menu = Assert.IsType<MenuFlyout>(more.Flyout);
            (Button Inline, MenuItem Entry)[] actions =
            [
                Pair("InspectorGalleryInline", "InspectorGallery"),
                Pair("InspectorFolderInline", "InspectorOpenFolderButton"),
                Pair("InspectorBrowserInline", "InspectorOpenBrowserButton")
            ];
            foreach (int width in new[] { 800, 1280, 1920 })
            {
                BooruReviewTestPlatform.Resize(fixture.Window, width);
                fixture.Layout();
                Assert.True(row.IsEffectivelyVisible);
                Assert.All(actions, action =>
                {
                    Assert.True(action.Inline.IsEffectivelyVisible);
                    Assert.False(action.Entry.IsVisible);
                    Assert.True(action.Inline.Bounds.Right <= row.Bounds.Width + 0.5);
                });
            }

            row.MaxWidth = 128;
            fixture.Layout();
            Assert.Contains(actions, action => action.Inline.IsEffectivelyVisible);
            Assert.Contains(actions, action => action.Entry.IsVisible);
            var shown = row.Children.Where(child => child.IsVisible).ToArray();
            double free = row.Bounds.Width - shown.Sum(child => child.DesiredSize.Width) - ActionLabelRow.ItemGap * (shown.Length - 1);
            foreach ((Button inline, MenuItem entry) in actions)
            {
                Assert.NotEqual(inline.IsEffectivelyVisible, entry.IsVisible);
                if (!entry.IsVisible) continue;
                var content = Assert.IsType<GalleryToolbarActionContent>(inline.Content);
                double compact = MeasureInlineWidth(inline, content);
                Assert.True(compact + ActionLabelRow.ItemGap > free - 0.5);
            }
            row.MaxWidth = double.PositiveInfinity;
            fixture.Layout();
            Assert.All(actions, action => Assert.True(action.Inline.IsEffectivelyVisible && !action.Entry.IsVisible));
            return Task.CompletedTask;

            (Button, MenuItem) Pair(string button, string item) =>
                (fixture.Find<Button>(button), Assert.Single(menu.Items.OfType<MenuItem>(), entry => entry.Name == item));
        });

    private static double MeasureInlineWidth(Button button, GalleryToolbarActionContent content)
    {
        bool showLabel = content.ShowLabel;
        try
        {
            button.IsVisible = true;
            content.ShowLabel = false;
            button.Measure(Size.Infinity);
            return button.DesiredSize.Width;
        }
        finally
        {
            button.IsVisible = false;
            content.ShowLabel = showLabel;
        }
    }

    private static void CheckFit(ActionToolBar bar)
    {
        Assert.True(bar.IsEffectivelyVisible);
        var host = bar.DirectHost!;
        Control[] actions = bar.GeneratedItems.Where(item => item.IsVisible && !ActionToolBar.IsOmitted(item)).ToArray();
        Panel menu = bar.OverflowHost!;
        Control[] parked = menu.Children.Where(item => item.IsVisible).ToArray();
        Assert.Equal(parked.Length > 0, bar.More!.IsVisible);
        Assert.All(actions, item => Assert.NotEqual(host.Children.Contains(item), parked.Contains(item)));
        Assert.All(host.Children.Where(child => child.IsVisible), child => Assert.True(child.Bounds.Right <= host.Bounds.Width + 0.5));

        foreach (Control candidate in parked.Where(item => ToolBar.GetOverflowMode(item) == OverflowMode.AsNeeded
            || item.GetValue(ActionToolBar.PreferOverflowProperty)))
        {
            double width = 0;
            Control? previous = null;
            foreach (Control item in actions.Where(item => host.Children.Contains(item) || item == candidate))
            {
                if (item == candidate) ActionToolBarPanel.MarkReduced(item, false);
                try
                {
                    item.Measure(Size.Infinity);
                    width += ActionToolBarPanel.LeadingGap(previous, item) + item.DesiredSize.Width;
                }
                finally
                {
                    if (item == candidate) ActionToolBarPanel.MarkReduced(item, true);
                }
                previous = item;
            }
            if (parked.Length > 1) width += bar.MoreWidth();
            Assert.True(width > host.Bounds.Width - 0.5,
                $"{bar.Name}: {candidate.Name} needs a {width} DIP row in a {host.Bounds.Width} DIP slot.");
        }
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(parked, menu.Children.Where(item => item.IsVisible));
    }
}
