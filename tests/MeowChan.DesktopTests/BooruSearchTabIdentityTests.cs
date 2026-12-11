using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Persistence;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BooruSearchTabIdentityTests
{
    [Theory]
    [InlineData(BooruPostKey.DefaultInstance, "https://e926.net/posts/42")]
    [InlineData("other", null)]
    public void WatcherActionsUseTheObservationSourceForEqualPostIds(string instance, string? expectedUrl)
    {
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruUiHarness danbooru = new();
            BooruUiHarness e926 = new();
            danbooru.Watchers.Seed(BooruUiFixtures.Watcher("danbooru-watch", "cat", clock: danbooru.Clock) with { LatestPostId = "42" });
            e926.Watchers.Seed(BooruUiFixtures.Watcher("e926-watch", "cat", clock: e926.Clock) with { LatestPostId = "42" });
            FakeBooruSearchPort source = new() { ProviderId = "e926", ProviderName = "e926", InstanceId = instance };
            BooruWorkbenchServices other = new(source, e926.Queue, e926.Watchers, e926.Previews, e926.Clock);
            using BooruPage page = new(danbooru.Services, [danbooru.Services, other]);
            BooruPostKey expected = new("e926", instance, "42");
            Dictionary<BooruPostKey, string> saved = new()
            {
                [BooruPostKey.FromLegacy("danbooru", "42")] = "danbooru-asset",
                [expected] = "e926-asset"
            };
            List<string> shown = [];
            page.View.IsPostSavedInMedia = saved.ContainsKey;
            page.View.ShowInMedia = (identity, isCurrent) =>
            {
                Assert.True(isCurrent());
                shown.Add(saved[identity]);
                return Task.FromResult(true);
            };
            Window window = new() { Content = page, Width = 1200, Height = 800 };
            window.Show();
            try
            {
                window.PlatformImpl!.Activated?.Invoke();
                await page.View.ActivateAsync();
                Assert.True(page.View.TryShowQueryInNewTab("cat"));
                Dispatcher.UIThread.RunJobs();
                TabControl tabs = page.View.Tabs;
                TabItem search = Assert.IsType<TabItem>(tabs.SelectedItem);
                int searchTab = Assert.IsType<int>(search.Tag);
                Assert.Equal(searchTab, page.View.SearchTabs.ActiveId);
                Assert.Equal("danbooru", page.Model.Search.View.ProviderId);

                page.View.ShowWatchers(source);
                ContextGestures.Settle(window);
                TabItem watchers = Assert.IsType<TabItem>(tabs.SelectedItem);
                Assert.NotSame(search, watchers);
                Assert.Equal(searchTab, page.View.SearchTabs.ActiveId);
                Assert.Equal("danbooru", page.Model.Search.View.ProviderId);
                ContextMenu OpenActions()
                {
                    ContextGestures.Settle(window);
                    Border card = Assert.Single(page.View.Body.GetVisualDescendants().OfType<Border>(),
                        border => border.Name == "BooruWatcher:e926-watch" && border.IsEffectivelyVisible);
                    card.BringIntoView();
                    ContextGestures.RightClick(card);
                    ContextMenu menu = Assert.IsType<ContextMenu>(card.ContextMenu);
                    Assert.True(menu.IsOpen);
                    PopupContentAssertions.Rendered(menu, "e926 watcher actions");
                    return menu;
                }

                void ClickAction(string id)
                {
                    ContextMenu menu = OpenActions();
                    MenuItem action = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, id));
                    Assert.True(action.IsEffectivelyVisible && action.IsEffectivelyEnabled);
                    ContextGestures.Click(action);
                    Assert.False(menu.IsOpen);
                }

                if (expectedUrl is null)
                {
                    ContextMenu menu = OpenActions();
                    Assert.DoesNotContain(menu.Items.OfType<MenuItem>(),
                        item => item.Tag is BooruWorkbenchView.MenuOpenPost or BooruWorkbenchView.MenuCopyLink);
                    menu.Close();
                }
                else
                {
                    int denied = 0;
                    e926.Watchers.OnOpenFinding = (id, identity) =>
                    {
                        Assert.Equal("e926-watch", id);
                        Assert.Equal(expected, identity);
                        denied++;
                        return false;
                    };
                    ClickAction(BooruWorkbenchView.MenuOpenPost);
                    ClickAction(BooruWorkbenchView.MenuCopyLink);
                    ClickAction(BooruWorkbenchView.MenuShowInMedia);
                    Assert.Equal(3, denied);
                    Assert.Empty(danbooru.Links.Opened);
                    Assert.Empty(danbooru.Links.Copied);
                    Assert.Empty(shown);
                    e926.Watchers.OnOpenFinding = null;
                    ClickAction(BooruWorkbenchView.MenuOpenPost);
                    ClickAction(BooruWorkbenchView.MenuCopyLink);
                    await BooruTestSupport.WaitAsync(() => danbooru.Links.Opened.Count > 0 && danbooru.Links.Copied.Count > 0,
                        "the e926 watcher links");
                    Assert.Equal(expectedUrl, Assert.Single(danbooru.Links.Opened));
                    Assert.Equal(expectedUrl, Assert.Single(danbooru.Links.Copied));
                }
                ClickAction(BooruWorkbenchView.MenuShowInMedia);
                await BooruTestSupport.WaitAsync(() => shown.Count > 0, "the observation source to open its saved medium");
                Assert.Equal("e926-asset", Assert.Single(shown));
                Assert.Equal(0, source.Requests);
                Assert.Equal(0, danbooru.Search.Requests);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void SourcePickerRoutesEqualPostIdsAndRestoresTheirOwnRows()
    {
        BooruComponentDispatcher.Run(() =>
        {
            BooruUiHarness legacy = new();
            BooruUiHarness second = new();
            BooruPostView firstPost = BooruUiFixtures.Post("42", preview: false);
            BooruPostView secondPost = BooruPostView.From(firstPost.Post with { Id = new("test-source", "42") });
            FakeBooruSearchPort provider = new() { ProviderId = "test-source", ProviderName = "Fixture" };
            legacy.Search.OnSearch = (query, page, _) => Task.FromResult(
                BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, page, true, firstPost)));
            provider.OnSearch = (query, page, _) => Task.FromResult(
                BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, page, true, secondPost)));
            BooruWorkbenchServices first = new(legacy.Search, legacy.Queue, legacy.Watchers, legacy.Previews, legacy.Clock);
            BooruWorkbenchServices other = new(provider, second.Queue, second.Watchers, second.Previews, second.Clock);
            using BooruPage single = new(first);
            ComboBox Picker(BooruPage page)
            {
                return Assert.Single(page.View.Header.GetVisualDescendants().OfType<ComboBox>(), control => control.Name == "BooruSourcePicker");
            }
            Assert.False(Picker(single).IsVisible);
            using BooruPage page = new(first, [first, other]);
            ComboBox picker = Picker(page);
            Assert.True(picker.IsVisible);

            BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(page.Model.Search, "cat"));
            int secondTab = page.View.SearchTabs.Add(copyCurrent: false);
            picker.SelectedIndex = 1;
            Assert.Equal(0, provider.Requests);
            BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(page.Model.Search, "cat"));
            Assert.Equal(secondPost.Identity, Assert.Single(page.Model.Search.View.Rows).Post.Identity);
            BooruComponentDispatcher.Wait(page.Model.Search.LoadOriginalAsync("42", firstPost.Identity));
            Assert.Empty(second.Queue.Loads);
            BooruComponentDispatcher.Wait(page.Model.Search.LoadOriginalAsync("42", secondPost.Identity));
            Assert.Single(second.Queue.Loads);
            Assert.Empty(legacy.Queue.Loads);

            Assert.True(page.View.SearchTabs.Select(BooruSearchTabs.PrimaryId));
            Assert.Equal(firstPost.Identity, Assert.Single(page.Model.Search.View.Rows).Post.Identity);
            Assert.True(page.View.SearchTabs.Select(secondTab));
            Assert.Equal(secondPost.Identity, Assert.Single(page.Model.Search.View.Rows).Post.Identity);
            Assert.Equal(1, provider.Requests);
            Assert.Equal(1, legacy.Search.Requests);
        });
    }

    [Theory]
    [InlineData("test-source")]
    [InlineData(BooruUiFixtures.Source)]
    public async Task LoadFilterAndFollowTagStayWithTheirOwnPageForEqualIds(string secondSource)
    {
        BooruUiHarness first = new();
        BooruUiHarness second = new();
        BooruPostView firstPost = BooruUiFixtures.Post("42", preview: false, tags: ["cat"]);
        FakeBooruSearchPort source = new() { ProviderId = secondSource, InstanceId = "second" };
        BooruPostView secondPost = BooruPostView.From(firstPost.Post with { Id = new(source.ProviderId, "42") }, source.InstanceId);
        first.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, firstPost)));
        source.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, secondPost)));
        first.Queue.States["42"] = BooruLocalState.Loaded;
        second.Queue.States["42"] = BooruLocalState.NotLoaded;
        BooruWorkbenchServices other = new(source, second.Queue, second.Watchers, second.Previews, second.Clock);
        using BooruWorkbenchModel model = new(first.Services, [first.Services, other]);

        await BooruTestSupport.SearchAsync(model.Search, "sky");
        await model.Search.RefreshLocalStatesAsync();
        model.Search.SetLoadFilter(BooruLoadFilter.Saved);
        BooruSearchView savedPage = model.Search.View;
        BooruResultTarget stale = BooruResultTarget.From(savedPage, Assert.Single(savedPage.VisibleRows));

        model.Search.Restore(model.Search.NewSourceView(source.ProviderId, source.InstanceId), 2);
        await BooruTestSupport.SearchAsync(model.Search, "sky");
        await model.Search.RefreshLocalStatesAsync();
        model.Search.SetLoadFilter(BooruLoadFilter.Saved);
        Assert.Empty(model.Search.View.VisibleRows);
        model.Search.SetLoadFilter(BooruLoadFilter.ToLoad);
        BooruSearchView pendingPage = model.Search.View;
        BooruResultTarget current = BooruResultTarget.From(pendingPage, Assert.Single(pendingPage.VisibleRows));
        Assert.Equal(secondPost.Identity, current.Post.Identity);
        Assert.False(await model.FollowTagAsync("cat", stale));
        Assert.False(await model.FollowTagAsync("sky", current));
        Assert.True(await model.FollowTagAsync("cat", current));
        Assert.False(await model.FollowTagAsync("cat", current));
        Assert.Empty(first.Watchers.Snapshot);
        Assert.Equal("cat", Assert.Single(second.Watchers.Snapshot).Query);
        Assert.Equal(0, second.Watchers.Checks);
        Assert.Empty(second.Queue.Loads);

        model.Search.Restore(savedPage, 1);
        Assert.Equal(BooruLoadFilter.Saved, model.Search.View.LoadFilter);
        await model.Search.RefreshLocalStatesAsync();
        Assert.Equal(firstPost.Identity, Assert.Single(model.Search.View.VisibleRows).Post.Identity);
        Assert.Equal(1, first.Search.Requests);
        Assert.Equal(1, source.Requests);
    }

    [Fact]
    public void Scoped120VersionOneMigratesBothExplicitAndImplicitIdentities()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        string path = Path.Combine(directory.Path, BooruSearchTabStore.FileName);
        File.WriteAllText(path, """
            {"Version":1,"State":{"ActiveIndex":1,"Tabs":[
                {"PostId":"42","Query":null,"Page":1},
                {"SourceId":"danbooru","InstanceId":"other","PostId":"42","Query":null,"Page":1},
                {"SourceId":"test-source","InstanceId":"other","PostId":"42","Query":null,"Page":1}
            ]}}
            """);
        BooruSearchTabStore store = new(lease);
        BooruSearchTabState state = Assert.IsType<BooruSearchTabState>(store.Read());
        Assert.Equal(1, state.ActiveIndex);
        Assert.Equal(new BooruPostKey("danbooru", BooruPostKey.DefaultInstance, "42"), state.Tabs[0]!.PostIdentity);
        Assert.Equal(new BooruPostKey("danbooru", "other", "42"), state.Tabs[1]!.PostIdentity);
        Assert.Equal(new BooruPostKey("test-source", "other", "42"), state.Tabs[2]!.PostIdentity);
        using JsonDocument migrated = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(BooruTabDocument.Version, migrated.RootElement.GetProperty("version").GetInt32());
        BooruSearchTabState reopened = Assert.IsType<BooruSearchTabState>(new BooruSearchTabStore(lease).Read());
        Assert.Equal(state.ActiveIndex, reopened.ActiveIndex);
        Assert.Equal(state.Tabs.Select(tab => tab!.PostIdentity), reopened.Tabs.Select(tab => tab!.PostIdentity));
    }

    [Fact]
    public async Task RestoredPost42TabsRetainTheirScopeWithoutCallingEitherProvider()
    {
        using TempDirectory directory = new();
        BooruPostKey legacy = new("danbooru", BooruPostKey.DefaultInstance, "42");
        BooruPostKey second = new("test-source", "public", "42");
        var cachedSecond = BooruUiFixtures.Post("42").Post with { Id = new(second.SourceId, second.PostId) };
        BooruUiHarness ports = new();
        using (ProfileLease lease = ProfileLease.Acquire(directory.Path))
        using (BooruSearchModel model = new(ports.Search, ports.Queue, ports.Previews, ports.Clock))
        {
            lease.Admission.CompleteStartup();
            BooruSearchTabs tabs = new(model);
            // Missing source and instance are the legacy Danbooru post target.
            tabs.RestoreTargets(new(1,
                [new(null, null, "42", null), new(second.SourceId, second.InstanceId, "42", null, Rows: [new(cachedSecond, null)])]));
            new BooruSearchTabStore(lease).Write(tabs.CaptureTargets());
        }

        using ProfileLease reopened = ProfileLease.Acquire(directory.Path);
        BooruSearchTabState saved = Assert.IsType<BooruSearchTabState>(new BooruSearchTabStore(reopened).Read());
        using BooruSearchModel restored = new(ports.Search, ports.Queue, ports.Previews, ports.Clock);
        BooruSearchTabs restoredTabs = new(restored);
        restoredTabs.RestoreTargets(saved);

        Assert.Equal(1, restoredTabs.ActiveId);
        Assert.Equal(second, restored.View.ExecutedPostIdentity);
        Assert.Equal(BooruSearchStatus.Unavailable, restored.View.Status);
        Assert.Empty(restored.View.Rows);
        Assert.Equal(second.SourceId, Assert.Single(restoredTabs.CaptureTargets().Tabs[1]!.Rows!).Post.Id.SourceId);
        Assert.False(restored.CanSubmit);
        await restored.SubmitAsync();
        await restored.RetryAsync();
        Assert.Equal(0, ports.Search.Requests);
        Assert.Equal(0, ports.Previews.Requests);

        Assert.True(restoredTabs.Select(BooruSearchTabs.PrimaryId));
        Assert.Equal(legacy, restored.View.ExecutedPostIdentity);
        Assert.Equal(BooruSearchStatus.Idle, restored.View.Status);
        Assert.Equal(0, ports.Search.Requests);
        await restored.RetryAsync();
        Assert.Equal(["42"], ports.Search.PostReads);
    }
}
