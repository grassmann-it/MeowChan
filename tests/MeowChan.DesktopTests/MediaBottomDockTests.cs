using MeowChan.Tests.Shared;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.DesktopTests;

// BD-06: the Media library's bottom dock. The grid is the main area, so the dock shows what lies around the selected medium: the post it
// came from and the other media of its thread. It starts on its rail, remembers state, height and tab for the view, and reads nothing
// while it is closed.
[Collection("Localization")]
public sealed class MediaBottomDockTests : IDisposable
{
    public MediaBottomDockTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    private static MediaLibraryEntry Entry(string thread, string post, int position, long ordinal, string? booru = null) => new(
        new ResourceId("4chan", "g", thread), "Thread " + thread, 1, DateTimeOffset.UnixEpoch, null,
        booru == null ? post : null, ordinal, null, position, null, "/synthetic/" + thread, "asset" + post + position,
        new string('a', 64), 10, "m" + post + position, "original", "f" + post + position + ".jpg",
        SavedMediaKind.Image, MediaLibraryPresence.Present, booru != null, false) { BooruPostId = booru };

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]   // an empty library: nothing to show around
    [InlineData(true, true, false)]     // the focus mode hides everything but the grid
    public void TheDockBelongsToALibraryWithTilesOutsideTheFocusMode(bool hasTiles, bool focusMode, bool expected) =>
        Assert.Equal(expected, MediaDockRules.ShowsDock(hasTiles, focusMode));

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]   // rail or zu: no read, no decode
    [InlineData(true, true, false)]
    public void OnlyAnOpenDockMayRead(bool bodyOpen, bool suppressed, bool expected) =>
        Assert.Equal(expected, MediaDockRules.MayRead(bodyOpen, suppressed));

    [Fact]
    public void OnlyAnArchivedMediumHasAPostAndAThread()
    {
        MediaLibraryEntry archived = Entry("100", "1", 0, 1);
        MediaLibraryEntry provider = Entry("100", "1", 0, 1, booru: "42");
        Assert.True(MediaDockRules.HasPost(archived));
        Assert.True(MediaDockRules.HasThread(archived));
        Assert.False(MediaDockRules.HasPost(provider));   // a Danbooru medium is a loose file with a post of the provider
        Assert.False(MediaDockRules.HasThread(provider));
        Assert.False(MediaDockRules.HasPost(null));

        Assert.Null(MediaDockRules.PostEmptyKey(archived));
        Assert.Equal("bottomDock.media.noPost", MediaDockRules.PostEmptyKey(provider));
        Assert.Equal("bottomDock.media.noSelection", MediaDockRules.PostEmptyKey(null));
        Assert.Null(MediaDockRules.ThreadEmptyKey(archived));
        Assert.Equal("bottomDock.media.noThread", MediaDockRules.ThreadEmptyKey(provider));
        Assert.Equal("bottomDock.media.noSelection", MediaDockRules.ThreadEmptyKey(null));
    }

    [Fact]
    public void AReservedProviderNamespaceWithAnInvalidIdentityDoesNotBecomeAnArchivedMedium()
    {
        MediaLibraryEntry malformed = Entry("100", "1", 0, 1) with
        {
            Thread = new ResourceId("danbooru", "posts", "invalid-post")
        };
        Assert.False(MediaDockRules.HasPost(malformed));
        Assert.False(MediaDockRules.HasThread(malformed));
        Assert.Equal(0, new MediaDockThreadIndex([malformed]).ThreadCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreviewPermissionIsRecheckedBeforePublishingDecodedPixels(bool indeterminate) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TaskCompletionSource<Bitmap?> decoder = new();
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool? allowed = true;
        MediaDockThumb thumb = new(72, withName: false)
        {
            Allowed = (_, wait) => wait ? false : allowed,
            Treatment = _ => BooruPreviewTreatment.Show,
            Loader = (_, _) => { started.TrySetResult(); return decoder.Task; }
        };
        Window window = new() { Content = thumb, Width = 200, Height = 200 };
        try
        {
            thumb.Show(Entry("100", "1", 0, 1, booru: "42"));
            window.Show();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            allowed = indeterminate ? null : false;
            using MemoryStream pixels = new(BooruUiFixtures.Png(42));
            decoder.SetResult(new Bitmap(pixels));
            await Dispatcher.UIThread.InvokeAsync(() => Assert.Null(thumb.GetVisualDescendants().OfType<Image>().Single().Source),
                DispatcherPriority.Background);
            Assert.False(thumb.HasThumbnail);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void AnAllowedSensitiveDockPreviewUsesTheBlurAndRevocationReleasesItsBitmap() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        bool allowed = true;
        using MemoryStream pixels = new(BooruUiFixtures.Png(42));
        MediaDockThumb thumb = new(72, withName: false)
        {
            Allowed = (_, _) => allowed,
            Treatment = _ => BooruPreviewTreatment.Blur,
            Loader = (_, _) => Task.FromResult<Avalonia.Media.Imaging.Bitmap?>(new(pixels))
        };
        Window window = new() { Content = thumb, Width = 200, Height = 200 };
        try
        {
            thumb.Show(Entry("100", "1", 0, 1, booru: "42"));
            window.Show();
            await BooruTestSupport.WaitAsync(() => thumb.HasThumbnail, "the blurred dock bitmap");
            BooruPreviewPresentation presentation = thumb.GetVisualDescendants().OfType<BooruPreviewPresentation>().Single();
            Assert.Equal(BooruPreviewTreatment.Blur, presentation.Treatment);
            allowed = false;
            thumb.RefreshPolicy();
            Assert.False(thumb.HasThumbnail);
            Assert.Null(thumb.GetVisualDescendants().OfType<Image>().Single().Source);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void TheThreadIndexGroupsOnceAndListsAThreadInPostOrder()
    {
        MediaLibraryEntry a2 = Entry("100", "3", 0, 3), a0 = Entry("100", "1", 0, 1), a1 = Entry("100", "1", 1, 1), b0 = Entry("200", "1", 0, 1);
        MediaLibraryEntry loose = Entry("300", "9", 0, 9, booru: "7");
        MediaDockThreadIndex index = new([a2, b0, a1, loose, a0]);

        Assert.Equal(2, index.ThreadCount);   // the provider medium belongs to no thread
        MediaDockThreadMedia thread = index.For(a0.Thread);
        Assert.Equal(new[] { a0, a1, a2 }, thread);
        Assert.Same(thread, index.For(a0.Thread));   // made once per thread
        Assert.Empty(index.For(new ResourceId("4chan", "g", "999")));

        Assert.Equal(1, thread.IndexOfMedium(a1));
        Assert.Equal(-1, thread.IndexOfMedium(b0));
        Assert.Equal(-1, thread.IndexOfMedium(null));
        System.Collections.IList list = thread;
        Assert.Equal(2, list.IndexOf(a2));
        Assert.True(list.Contains(a0));
        Assert.Throws<NotSupportedException>(() => list.Add(a0));
    }

    [Fact]
    public void ALargeLibraryIsGroupedInOnePassAndAThreadIsMadeWhenAsked()
    {
        MediaLibraryEntry[] entries = [.. Enumerable.Range(0, 3000).Select(i => Entry((i % 100).ToString(), (i / 100).ToString(), i % 3, i / 100))];
        MediaDockThreadIndex index = new(entries);
        Assert.Equal(100, index.ThreadCount);
        Assert.Equal(30, index.For(new ResourceId("4chan", "g", "7")).Count);
    }

    [Fact]
    public void TheMediaDockStartsOnItsRailAndRemembersItsStatePerView()
    {
        Config config = new();
        BottomDockViewState start = config.GetBottomDockState(BottomDockViewKind.Media);
        Assert.Equal(DockMode.Rail, start.Mode);

        BottomDockViewState chosen = new(DockMode.Pinned, 300, MediaDockRules.ThreadTab);
        config.SetBottomDockState(BottomDockViewKind.Media, chosen);
        Assert.Equal(chosen, config.GetBottomDockState(BottomDockViewKind.Media));
        Assert.Equal(DockMode.Hidden, config.GetBottomDockState(BottomDockViewKind.Downloads).Mode);
        Assert.Equal(DockMode.Rail, config.GetBottomDockState(BottomDockViewKind.Archive).Mode);
    }

    [Fact]
    public void ThePageHasTheDockAroundItsBodyWithTwoTabsAndBuildsNothingWhileClosed() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaPage page = new(_ => throw new InvalidOperationException("No index is read in this test"));
        BottomDockHost dock = page.Dock;

        Assert.Same(dock, page.Content);
        Assert.Equal("MediaBodyRow", (dock.MainContent as Grid)?.Name);   // tag list, grid and panel keep their places inside the dock
        Assert.Equal(new[] { MediaDockRules.PostTab, MediaDockRules.ThreadTab }, dock.Tabs.Select(tab => tab.Id));
        Assert.All(dock.Tabs, tab => Assert.True(tab.IsVisible));

        // No tile yet: no dock to show, and nothing of either tab was built.
        Assert.True(dock.Suppressed);
        Assert.False(dock.IsTabRealized(MediaDockRules.PostTab));
        Assert.False(dock.IsTabRealized(MediaDockRules.ThreadTab));
        Assert.False(page.ToggleDockFromShortcut());
    });

    [Fact]
    public void TheDockHostIsConfiguredLikeADockInTheLibraryAndTakesTheSettingsWithoutReportingThemBack() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaPage page = new(_ => throw new InvalidOperationException("No index is read in this test"));
        BottomDockHost dock = page.Dock;
        Assert.Equal(MediaDockRules.MinPinWidth, dock.MinPinWidth);
        Assert.False(dock.HandleToggleShortcut);   // the shell routes the saved bindings

        List<BottomDockViewState> reported = new();
        page.DockStateChanged += reported.Add;
        BottomDockLimits limits = new Config { BottomDockDefaultHeight = 320, BottomDockMinHeight = 140, BottomDockMaxHeightPercent = 60 }.GetBottomDockLimits();
        page.ApplyDockPreferences(limits, new BottomDockViewState(DockMode.Pinned, 300, MediaDockRules.ThreadTab));
        Assert.Equal(limits, dock.Limits);
        Assert.Equal(DockMode.Pinned, dock.Wish.Mode);
        Assert.Equal(300, dock.Wish.Extent);
        Assert.Equal(MediaDockRules.ThreadTab, dock.ActiveTabId);
        Assert.Empty(reported);
    });

    [Fact]
    public void TheNewTextsExistInEveryLanguage()
    {
        string[] keys =
        [
            "bottomDock.tab.post", "bottomDock.tab.thread", "bottomDock.media.postText", "bottomDock.media.threadList",
            "bottomDock.media.noSelection", "bottomDock.media.noPost", "bottomDock.media.noThread", "bottomDock.media.postUnavailable"
        ];
        foreach (string code in new[] { "en", "de", "cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans" })
        {
            Texts.SetLanguage(code);
            foreach (string key in keys)
                Assert.NotEqual(key, Texts.T(key));
        }
        Texts.SetLanguage("en");
        Assert.Equal("From this thread", Texts.T("bottomDock.tab.thread"));
        Texts.SetLanguage("de");
        Assert.Equal("Aus diesem Thread", Texts.T("bottomDock.tab.thread"));
    }
}
