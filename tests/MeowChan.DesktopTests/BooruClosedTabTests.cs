using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class BooruClosedTabTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReopensAtThePreviousScrollOffsetAfterClosingTheActiveOrBackgroundTab(bool active) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruUiHarness harness = new();
            harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, page, page == 2, Enumerable.Range(1, 16)
                    .Select(index => BooruUiFixtures.Post((page * 100 + index).ToString(), preview: false)).ToArray())));
            using BooruPage page = new(harness.Services);
            BooruWorkbenchView view = page.View;
            Window window = new() { Content = page, Width = 1000, Height = 650 };
            try
            {
                window.Show();
                BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(page.Model.Search, "cat"));
                BooruComponentDispatcher.Wait(page.Model.Search.GoToPageAsync(2));
                Settle();
                BooruSearchTabs tabs = view.SearchTabs;
                int original = Assert.Single(tabs.Ids);
                Assert.True(tabs.Rename(original, "Cats"));
                ScrollViewer scroll = view.GetVisualDescendants().OfType<ScrollViewer>()
                    .Single(control => control.Name == "BooruResultScroll");
                double offset = Math.Min(400, (scroll.Extent.Height - scroll.Viewport.Height) / 2);
                Assert.True(offset > 0);
                scroll.Offset = new Vector(0, offset);

                if (!active)
                {
                    Assert.True(view.TryShowQueryInNewTab("dog"));
                    Settle();
                }
                TabItem tab = Assert.Single(view.Tabs.Items.OfType<TabItem>(), item => item.Tag is int id && id == original);
                Button close = Assert.Single(tab.GetVisualDescendants().OfType<Button>(), button => button.Name == BooruWorkbenchView.CloseSearchTabName);
                close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Settle();
                Assert.DoesNotContain(original, tabs.Ids);
                Assert.True(view.CanReopenSearchTab);
                view.ReopenSearchTab();
                Settle();

                Assert.False(view.CanReopenSearchTab);
                int reopened = Assert.IsType<int>(tabs.ActiveId);
                Assert.NotEqual(original, reopened);
                Assert.Equal("Cats", tabs.CustomTitleOf(reopened));
                Assert.Equal(("cat", 2), (page.Model.Search.View.ExecutedQuery, page.Model.Search.View.Page));
                Assert.Equal(offset, scroll.Offset.Y, precision: 2);
                Assert.Equal(2, harness.Search.Requests);
            }
            finally { window.Close(); }

            void Settle()
            {
                for (int pass = 0; pass < 3; pass++)
                {
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                }
            }
        });

    [Fact]
    public async Task HistoryIsMultiLevelLifoAndStaysInMemoryWhileAtCapacity()
    {
        BooruUiHarness harness = new();
        harness.Serve();
        using BooruSearchModel search = new(harness.Search, harness.Queue, harness.Previews, harness.Clock);
        int limit = 3;
        BooruSearchTabs tabs = new(search, () => limit);
        await BooruTestSupport.SearchAsync(search, "cat");
        int cat = Assert.Single(tabs.Ids);
        int dog = tabs.Add(copyCurrent: false);
        await BooruTestSupport.SearchAsync(search, "dog");
        int bird = tabs.Add(copyCurrent: false);
        await BooruTestSupport.SearchAsync(search, "bird");
        Assert.True(tabs.Close(cat));
        BooruTabPosition position = new(200, "101");
        Assert.True(tabs.Close(dog, position));
        Assert.Equal(2, tabs.ClosedTabCount);

        Assert.Equal("bird", Assert.Single(tabs.CaptureTargets().Tabs)!.Query);
        using BooruSearchModel nextSession = new(harness.Search, harness.Queue, harness.Previews, harness.Clock);
        BooruSearchTabs fresh = new(nextSession);
        fresh.RestoreTargets(tabs.CaptureTargets());
        Assert.Null(fresh.ReopenLast());

        Assert.True(tabs.Add(copyCurrent: true) >= 0);
        limit = 2;
        Assert.Null(tabs.ReopenLast());
        Assert.True(tabs.HasClosedTab);
        Assert.Equal(2, tabs.ClosedTabCount);
        limit = 3;
        var reopenedDog = Assert.IsType<(int Id, BooruTabPosition? Position, bool Refresh)>(tabs.ReopenLast());
        Assert.Equal(position, reopenedDog.Position);
        Assert.False(reopenedDog.Refresh);
        Assert.Equal("dog", search.View.ExecutedQuery);
        Assert.Contains(bird, tabs.Ids);
        Assert.Equal(1, tabs.ClosedTabCount);
        Assert.Null(tabs.ReopenLast());
        Assert.True(tabs.HasClosedTab);

        limit = 4;
        var reopenedCat = Assert.IsType<(int Id, BooruTabPosition? Position, bool Refresh)>(tabs.ReopenLast());
        Assert.False(reopenedCat.Refresh);
        Assert.Equal("cat", search.View.ExecutedQuery);
        Assert.Equal(0, tabs.ClosedTabCount);
        Assert.False(tabs.HasClosedTab);
        Assert.Null(tabs.ReopenLast());
    }

    [Fact]
    public async Task ClosedTabsDepthLimitsStackAndDropsOldestEntry()
    {
        BooruUiHarness harness = new();
        harness.Serve();
        using BooruSearchModel search = new(harness.Search, harness.Queue, harness.Previews, harness.Clock);
        int depth = 2;
        BooruSearchTabs tabs = new(search, () => 6, () => depth);
        await BooruTestSupport.SearchAsync(search, "cat");
        int cat = Assert.Single(tabs.Ids);
        int dog = tabs.Add(copyCurrent: false);
        await BooruTestSupport.SearchAsync(search, "dog");
        int bird = tabs.Add(copyCurrent: false);
        await BooruTestSupport.SearchAsync(search, "bird");
        int fox = tabs.Add(copyCurrent: false);
        await BooruTestSupport.SearchAsync(search, "fox");

        Assert.True(tabs.Close(cat));
        Assert.True(tabs.Close(dog));
        Assert.True(tabs.Close(bird));
        Assert.Equal(2, tabs.ClosedTabCount);
        Assert.Equal(fox, Assert.Single(tabs.Ids));

        Assert.NotNull(tabs.ReopenLast());
        Assert.Equal("bird", search.View.ExecutedQuery);
        Assert.NotNull(tabs.ReopenLast());
        Assert.Equal("dog", search.View.ExecutedQuery);
        Assert.Null(tabs.ReopenLast());
        Assert.False(tabs.HasClosedTab);

        depth = 0;
        Assert.Equal(Config.BooruClosedTabsDepthMinimum, tabs.ClosedDepth);
        depth = 999;
        Assert.Equal(Config.BooruClosedTabsDepthMaximum, tabs.ClosedDepth);
    }

    [Fact]
    public void CloseOtherTabsReopensAllClosedTabsInReverseOrder() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruUiHarness harness = new();
            harness.Serve();
            using BooruPage page = new(harness.Services);
            BooruWorkbenchView view = page.View;
            Window window = new() { Content = page, Width = 1000, Height = 650 };
            try
            {
                window.Show();
                BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(page.Model.Search, "cat"));
                int cat = Assert.Single(view.SearchTabs.Ids);
                Assert.True(view.TryShowQueryInNewTab("dog"));
                BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
                Assert.True(view.TryShowQueryInNewTab("bird"));
                BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
                Settle();

                TabItem catTab = Assert.Single(view.Tabs.Items.OfType<TabItem>(), item => item.Tag is int id && id == cat);
                catTab.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Apps });
                MenuItem closeOthers = Assert.Single(catTab.ContextMenu!.Items.OfType<MenuItem>(),
                    item => Equals(item.Tag, "booru.tabs.closeOthers"));
                Assert.True(closeOthers.Command!.CanExecute(closeOthers.CommandParameter));
                closeOthers.Command.Execute(closeOthers.CommandParameter);
                Settle();

                Assert.Equal([cat], view.SearchTabs.Ids);
                Assert.Equal(2, view.SearchTabs.ClosedTabCount);
                Assert.True(view.CanReopenSearchTab);

                view.ReopenSearchTab();
                Settle();
                Assert.Equal("bird", page.Model.Search.View.ExecutedQuery);
                Assert.Equal(1, view.SearchTabs.ClosedTabCount);

                view.ReopenSearchTab();
                Settle();
                Assert.Equal("dog", page.Model.Search.View.ExecutedQuery);
                Assert.Equal(0, view.SearchTabs.ClosedTabCount);
                Assert.False(view.CanReopenSearchTab);
            }
            finally { window.Close(); }

            void Settle()
            {
                for (int pass = 0; pass < 3; pass++)
                {
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                }
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReplacementCanNeverReceiveRowsOrAnAutomaticSearchFromTheOldPort(bool sameInstance)
    {
        BooruUiHarness harness = new();
        FakeBooruSearchPort oldSource = new() { InstanceId = "instance-a" };
        BooruPostView oldPost = BooruPostView.From(BooruUiFixtures.Post("42", preview: false).Post, oldSource.InstanceId);
        oldSource.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, oldPost)));
        using BooruSearchModel oldSearch = new(oldSource, harness.Queue, harness.Previews, harness.Clock);
        BooruSearchTabs oldTabs = new(oldSearch);
        await BooruTestSupport.SearchAsync(oldSearch, "cat");
        Assert.Equal(oldPost.Identity, Assert.Single(oldSearch.View.Rows).Post.Identity);
        oldSearch.SetInput("edited_draft");
        Assert.True(oldTabs.Close(Assert.Single(oldTabs.Ids)));
        FakeBooruSearchPort replacement = new() { InstanceId = sameInstance ? "instance-a" : "instance-b" };
        using BooruSearchModel newSearch = new(replacement, harness.Queue, harness.Previews, harness.Clock);
        BooruSearchTabs newTabs = new(newSearch) { ClosedTab = oldTabs.ClosedTab };

        var reopened = Assert.IsType<(int Id, BooruTabPosition? Position, bool Refresh)>(newTabs.ReopenLast());
        Assert.False(reopened.Refresh);
        Assert.Equal("instance-a", newSearch.View.InstanceId);
        Assert.Equal("edited_draft", newSearch.View.Input);
        Assert.Equal("cat", newSearch.View.ExecutedQuery);
        Assert.Equal(sameInstance ? BooruSearchStatus.Idle : BooruSearchStatus.Unavailable, newSearch.View.Status);
        Assert.Empty(newSearch.View.Rows);
        Assert.Equal(0, replacement.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReopeningRevalidatesContentAndAccountBeforeShowingResults(bool accountSource)
    {
        BooruUiHarness harness = new();
        BooruWorkspaceContent content = new(ContentRules(1, BooruPostClaimRating.Explicit));
        SourceDescription? source = accountSource
            ? DanbooruTestPlugin.Plugin.Describe().Sources.Single(source => source.SourceId == BooruUiFixtures.Source) : null;
        if (accountSource) Assert.NotNull(source!.Account);

        using BooruSearchModel search = new([new(harness.Search, harness.Queue, harness.Previews, source, content)], harness.Clock);
        BooruSearchTabs tabs = new(search);
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("42", rating: BooruRating.Explicit, preview: false))));
        await BooruTestSupport.SearchAsync(search, "cat");
        Assert.Single(search.View.Rows);
        Assert.True(tabs.Close(Assert.Single(tabs.Ids)));

        if (accountSource)
            harness.Search.OnSearch = (_, _, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Of(BooruCallStatus.Failed, "account_required"));
        else
            content.Publish(ContentRules(2, BooruPostClaimRating.General));

        var reopened = Assert.IsType<(int Id, BooruTabPosition? Position, bool Refresh)>(tabs.ReopenLast());
        Assert.True(reopened.Refresh);
        Assert.Empty(search.View.Rows);
        await search.RetryAsync(rememberSearch: false);
        Assert.Empty(search.View.Rows);
        Assert.Equal(accountSource, search.View.RequiresAccount);
        Assert.Equal(accountSource ? 0 : 1, search.View.HiddenCount);
        Assert.Equal(2, harness.Search.Requests);
    }

    [Theory]
    [InlineData(ShortcutPlatform.Linux, KeyModifiers.Control)]
    [InlineData(ShortcutPlatform.Windows, KeyModifiers.Control)]
    [InlineData(ShortcutPlatform.MacOS, KeyModifiers.Meta)]
    public void ReopenHasItsOwnContextAndYieldsToAnExistingBooruBinding(ShortcutPlatform platform, KeyModifiers primary)
    {
        const string reopen = BooruWorkbenchView.ReopenSearchTabCommand;
        const string mediaTags = "media.tags.edit";
        KeyEventArgs key = new() { Key = Key.T, KeyModifiers = primary | KeyModifiers.Shift };
        EffectiveShortcutBindings defaults = EffectiveShortcutBindings.Build(platform: platform);
        Assert.Equal("booru", Assert.Single(EffectiveShortcutBindings.ExecutionContexts(reopen)));
        Assert.DoesNotContain("booru", EffectiveShortcutBindings.ExecutionContexts(mediaTags));
        Assert.True(defaults.Matches(key, reopen, "booru"));
        Assert.True(defaults.Matches(key, mediaTags, "media"));
        ShortcutBindingsSection saved = new ShortcutBindingsSection().Set("booru.preview-privacy", [ShortcutGesture.Parse("Primary+Shift+T")]);
        EffectiveShortcutBindings overridden = EffectiveShortcutBindings.Build(saved, platform);
        Assert.False(overridden.Matches(key, reopen, "booru"));
        Assert.True(overridden.Matches(key, "booru.preview-privacy", "booru"));
        Assert.True(overridden.Matches(key, mediaTags, "media"));
    }

    private static BooruContentProfileSnapshot ContentRules(long revision, BooruPostClaimRating ceiling)
    {
        BooruContentSettings settings = new(ceiling, "", []);
        return new(BooruContentProfileState.Ready, settings, new BooruContentFilter(revision, settings));
    }
}
