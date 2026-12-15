using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

/// <summary>
/// 1.2.0: a source whose plugin withholds automatic watchers (gelbooru.com) keeps its stored watchers and the manual
/// paths, creates nothing new and says why wherever a watcher command would have been offered.
/// </summary>
[Collection("Localization")]
public sealed class BooruWatchersWithheldTests
{
    [Fact]
    public async Task AWithheldSourceKeepsItsStoredWatchersButRefusesEveryCommandWithTheReason()
    {
        BooruUiHarness harness = new();
        harness.Watchers.IsWithheld = true;
        harness.Watchers.Seed(BooruUiFixtures.Watcher("w1", "scenery", clock: harness.Clock),
            BooruUiFixtures.Watcher("w2", "cat", BooruWatcherStatus.Paused, harness.Clock));
        using BooruWatcherListModel model = new(harness.Watchers, harness.Clock);
        await model.RefreshAsync();

        Assert.Equal(2, model.View.Rows.Length);
        Assert.True(model.SourceWithheld);
        foreach (BooruWatcherRowView row in model.View.Rows)
        {
            Assert.Equal(BooruWatcherBlock.SourceWithheld, model.CheckBlock(row));
            Assert.Equal(BooruWatcherBlock.SourceWithheld, model.PauseBlock(row));
            Assert.Equal(BooruWatcherBlock.SourceWithheld, model.ResumeBlock(row));
            Assert.Equal(BooruWatcherBlock.SourceWithheld, model.RemoveBlock(row));
            Assert.Equal(BooruWatcherBlock.SourceWithheld, model.RestartBlock(row));
        }
        Assert.Equal(Texts.T("booru.ui.watcher.why.SourceWithheld"), BooruText.WatcherBlock(BooruWatcherBlock.SourceWithheld, null));

        BooruWatcherCommandResult created = await model.CreateAsync("dog");
        Assert.Equal(BooruWatcherCommandStatus.Rejected, created.Status);
        Assert.Equal("source-withheld", created.Code);
        var notice = new BooruNotice(BooruNoticeKind.Error, "booru.ui.watcher.createFailed", [created.Code]);
        var previousCodeText = BooruText.CodeText;
        try
        {
            BooruText.CodeText = BooruCodeTexts.Localized;
            Assert.Equal(Texts.T(notice.Key, Texts.T("booru.ui.watcher.createWithheld")), BooruText.Notice(notice));
        }
        finally { BooruText.CodeText = previousCodeText; }
        Assert.Equal(new[] { "list" }, harness.Watchers.Calls);
        Assert.Equal(2, harness.Watchers.Snapshot.Count);
    }

    [Fact]
    public async Task ASourceThatRunsWatchersIsNotAffected()
    {
        BooruUiHarness harness = new();
        harness.Watchers.Seed(BooruUiFixtures.Watcher("w1", "scenery", clock: harness.Clock));
        using BooruWatcherListModel model = new(harness.Watchers, harness.Clock);
        await model.RefreshAsync();
        Assert.False(model.SourceWithheld);
        Assert.Equal(BooruWatcherBlock.None, model.CheckBlock(model.View.Rows[0]));
        Assert.Equal(BooruWatcherBlock.None, model.PauseBlock(model.View.Rows[0]));
        Assert.Equal(BooruWatcherBlock.None, model.RemoveBlock(model.View.Rows[0]));
        Assert.Equal(BooruWatcherCommandStatus.Done, (await model.CreateAsync("dog")).Status);
    }

    [Theory]
    [InlineData("en", true)]
    [InlineData("de", true)]
    [InlineData("ja", true)]
    [InlineData("en", false)]
    public void TheWatchMenuEntryStaysVisibleButDisabledWithTheReason(string language, bool withheld) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage(language);
        BooruUiHarness harness = new();
        harness.Watchers.IsWithheld = withheld;
        BooruWorkbenchServices services = new(harness.Search, harness.Queue, harness.Watchers, harness.Previews, harness.Clock)
        {
            WatchersWithheld = withheld
        };
        using BooruPage page = new(services);
        Window window = new() { Content = page, Width = 1920, Height = 700 };
        try
        {
            window.Show();
            TextBox input = Assert.Single(page.GetVisualDescendants().OfType<TextBox>(), control => control.Name == BooruWorkbenchView.InputName);
            input.Text = "cat";
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Button filter = SidePanelDesignTests.ById<Button>(page, BooruWorkbenchView.SearchOverflowName);
            MenuFlyout menu = Assert.IsType<MenuFlyout>(filter.Flyout);
            menu.ShowAt(filter);
            ContextGestures.Settle(window);
            MenuItem watch = Assert.Single(menu.Items.OfType<MenuItem>(), item => AutomationProperties.GetAutomationId(item) == "booru.search.watch");
            string reason = Texts.T("booru.ui.watcher.createWithheld");
            Assert.True(watch.IsVisible);
            if (withheld)
            {
                Assert.False(watch.IsEnabled);
                Assert.Contains(reason, Assert.IsType<string>(ToolTip.GetTip(watch)));
                Assert.Contains(reason, AutomationProperties.GetHelpText(watch));
                Assert.False(page.Model.Search.CanCreateWatcher);
                Assert.True(page.Model.Search.WatchersWithheld(page.Model.Search.View));
            }
            else
            {
                Assert.True(watch.IsEnabled);
                Assert.DoesNotContain(reason, Assert.IsType<string>(ToolTip.GetTip(watch)));
            }
            Assert.DoesNotContain(harness.Watchers.Calls, call => call.StartsWith("create:", StringComparison.Ordinal));
        }
        finally { window.Close(); }
    });
}
