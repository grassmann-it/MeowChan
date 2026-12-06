using Avalonia.Controls;
using Avalonia.LogicalTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;
using static MeowChan.DesktopTests.ReaderMediaSidebarLayoutTests;

namespace MeowChan.DesktopTests;

// BD-05: the Archive reader's bottom dock under the posts area. It shows the counterpart of what the reader shows (media beside Posts,
// posts beside Saved media), starts on its rail, remembers state, height and tab for the view, and reads nothing while it is closed.
[Collection("Localization")]
public sealed class ArchiveBottomDockTests : IDisposable
{
    private static readonly ResourceId Thread = new("4chan", "g", "100");

    public ArchiveBottomDockTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    private static ArchivedThreadView View(int count) => new(
        new ArchiveThreadSummary(Thread, "https://boards.4chan.org/g/thread/100", "", "",
            ThreadSourceState.Archived, true, DateTimeOffset.UnixEpoch, null, count, 7),
        Enumerable.Range(0, count).Select(index => new CapturedPost((100 + index).ToString(), index, PostFieldPresence.All,
            Html: "post " + index, Author: "anon",
            Attachments: index % 2 == 0 ? new[] { new CapturedAttachment(0, "m" + index, OriginalFileName: index + ".png") } : null))
            .ToArray(),
        decimalPostOrder: true);

    [Theory]
    [InlineData(0, ArchiveDockRules.MediaTab)]      // Posts in front: the dock has the media
    [InlineData(1, ArchiveDockRules.PostsTab)]      // Saved media in front: the dock has the posts
    [InlineData(2, ArchiveDockRules.MediaTab)]      // References in front: posts-like, the dock has the media
    [InlineData(-1, ArchiveDockRules.MediaTab)]     // nothing selected yet: the start state
    public void TheDockShowsTheCounterpartOfTheFrontTab(int frontTab, string expected) =>
        Assert.Equal(expected, ArchiveDockRules.CounterpartTab(frontTab));

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]   // no thread open: nothing to show around
    [InlineData(true, true, false)]     // the large reader has its own host (1.3)
    public void TheDockBelongsToAnOpenThreadOfTheEmbeddedReader(bool hasThread, bool largeReader, bool expected) =>
        Assert.Equal(expected, ArchiveDockRules.ShowsDock(hasThread, largeReader));

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]   // rail or zu: no query, no list, no decode
    [InlineData(true, true, false)]
    public void OnlyAnOpenDockMayRead(bool bodyOpen, bool suppressed, bool expected) =>
        Assert.Equal(expected, ArchiveDockRules.MayRead(bodyOpen, suppressed));

    [Fact]
    public void ALongThreadMakesOnlyTheLinesTheListAsksFor()
    {
        ReaderPostProjection projection = ReaderPostProjection.Identity(View(3000));
        ArchiveDockPostLines lines = new(projection);
        Assert.Equal(3000, lines.Count);
        Assert.Equal(0, lines.BuiltCount);

        ArchiveDockPostLine line = lines[1500];
        Assert.Equal("1600", line.PostId);
        Assert.Equal(1500, line.Position);
        Assert.Contains("1600", line.Header);
        Assert.Equal("post 1500", line.Body);
        Assert.Equal(1, line.MediaCount);
        Assert.Contains("post 1500", line.Description);
        // The same row again is the same object (the list keeps its selection), and nothing else was built.
        Assert.Same(line, lines[1500]);
        Assert.Equal(1, lines.BuiltCount);
        Assert.Equal(1500, ((System.Collections.IList)lines).IndexOf(line));
        Assert.Equal(-1, ((System.Collections.IList)lines).IndexOf(new ArchiveDockPostLine("x", 1500, "", "", 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => lines[3000]);
    }

    [Fact]
    public void AFilteredRowUsesTheReaderPlaceholderEvenAfterRecycling() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ArchivedThreadView view = View(30);
        ReaderPostEntry shown = new(0, view.Posts[0], 0, -1, default);
        ReaderPostEntry stub = new(24, view.Posts[24], 0, -1,
            new ReaderPostVerdict(ReaderPostVisibility.Stub, ReaderPostMarks.None, "test rule"));
        Control row = ArchivePage.BuildDockPostLine();
        row.DataContext = ArchiveDockRules.PostLine(shown, 0);
        Assert.Contains("post 0", Avalonia.Automation.AutomationProperties.GetName(row));
        ArchiveDockPostLine filtered = ArchiveDockRules.PostLine(stub, 24);
        row.DataContext = filtered;
        string expected = ArchivePage.ReaderStubText(stub.Post.PostId, stub.Verdict.Reason);
        Assert.Equal(expected, Avalonia.Automation.AutomationProperties.GetName(row));
        Assert.Equal(expected, ToolTip.GetTip(row));
        Assert.Equal(expected, ((TextBlock)((StackPanel)row).Children[0]).Text);
        Assert.False(((TextBlock)((StackPanel)row).Children[1]).IsVisible);
        Assert.Empty(filtered.Body);
        Assert.Equal(0, filtered.MediaCount);
        Assert.Equal("124", filtered.PostId);
    });

    [Fact]
    public void TheArchiveDockStartsOnItsRailAndNewProfilesKeepTheSidebarOnTheRight()
    {
        Config config = new();
        BottomDockViewState start = config.GetBottomDockState(BottomDockViewKind.Archive);
        Assert.Equal(DockMode.Rail, start.Mode);
        Assert.Equal("Right", config.ReaderMediaSidebarSide);
        // A saved "Left" stays left.
        Assert.Equal("Left", new Config { ReaderMediaSidebarSide = "Left" }.ReaderMediaSidebarSide);

        BottomDockViewState chosen = new(DockMode.Pinned, 300, ArchiveDockRules.PostsTab);
        config.SetBottomDockState(BottomDockViewKind.Archive, chosen);
        Assert.Equal(chosen, config.GetBottomDockState(BottomDockViewKind.Archive));
        // Per view: the Downloads dock keeps its own start state.
        Assert.Equal(DockMode.Hidden, config.GetBottomDockState(BottomDockViewKind.Downloads).Mode);
    }

    [Fact]
    public void ThePageOffersTheCounterpartAndRepliesInTheDock() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ArchivePage page = Page();
        BottomDockHost dock = page.Dock;
        Border content = page.FindControl<Border>("ArchiveReaderContent")!;
        TabControl tabs = page.FindControl<TabControl>("ArchiveContentTabs")!;

        // The dock sits in the reader's content box (header, toolbar and sidebar columns stay as they were) and carries the tabs.
        Assert.Same(dock, content.Child);
        Assert.Contains(tabs, dock.MainContent!.GetLogicalDescendants());
        Assert.Equal(new[] { ArchiveDockRules.PostsTab, ArchiveDockRules.MediaTab, ArchiveDockRules.RepliesTab }, dock.Tabs.Select(tab => tab.Id));

        // Posts in front: the dock offers the media; Saved media in front: the posts.
        Assert.Equal(new[] { ArchiveDockRules.MediaTab, ArchiveDockRules.RepliesTab }, dock.Tabs.Where(tab => tab.IsVisible).Select(tab => tab.Id));
        tabs.SelectedIndex = ArchiveDockRules.MediaTabIndex;
        Assert.Equal(new[] { ArchiveDockRules.PostsTab, ArchiveDockRules.RepliesTab }, dock.Tabs.Where(tab => tab.IsVisible).Select(tab => tab.Id));
        Assert.Equal(ArchiveDockRules.PostsTab, dock.ActiveTabId);
        tabs.SelectedIndex = ArchiveDockRules.PostsTabIndex;
        Assert.Equal(new[] { ArchiveDockRules.MediaTab, ArchiveDockRules.RepliesTab }, dock.Tabs.Where(tab => tab.IsVisible).Select(tab => tab.Id));
        Assert.Equal(ArchiveDockRules.MediaTab, dock.ActiveTabId);

        // No thread open: no dock to show, and a closed dock built nothing.
        Assert.True(dock.Suppressed);
        Assert.False(dock.IsTabRealized(ArchiveDockRules.MediaTab));
        Assert.False(dock.IsTabRealized(ArchiveDockRules.PostsTab));
    });

    [Fact]
    public void TheDockHostIsConfiguredLikeADockInAColumnAndTheShellRoutesItsShortcut() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ArchivePage page = Page();
        BottomDockHost dock = page.Dock;
        Assert.Equal(ArchiveDockRules.MinPinWidth, dock.MinPinWidth);
        // The shell's saved bindings route the toggle (so a rebound key works); the host's own fixed gesture is off.
        Assert.False(dock.HandleToggleShortcut);
        // Nothing to toggle without an open thread.
        Assert.False(page.ToggleDockFromShortcut());

        // The limits come from the settings and the remembered state is applied without being reported back as a change.
        List<BottomDockViewState> reported = new();
        page.DockStateChanged += reported.Add;
        BottomDockLimits limits = new Config { BottomDockDefaultHeight = 320, BottomDockMinHeight = 140, BottomDockMaxHeightPercent = 60 }.GetBottomDockLimits();
        page.ApplyDockPreferences(limits, new BottomDockViewState(DockMode.Pinned, 300, null));
        Assert.Equal(limits, dock.Limits);
        Assert.Equal(DockMode.Pinned, dock.Wish.Mode);
        Assert.Equal(300, dock.Wish.Extent);
        Assert.Empty(reported);
    });

    [Fact]
    public void TheNewTextsExistInEveryLanguage()
    {
        string[] keys = ["bottomDock.archive.mediaList", "bottomDock.archive.postList", "bottomDock.archive.noMedia", "bottomDock.archive.noPosts", "bottomDock.tab.replies", "bottomDock.noReplies"];
        foreach (string code in new[] { "en", "de", "cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans" })
        {
            Texts.SetLanguage(code);
            foreach (string key in keys)
                Assert.NotEqual(key, Texts.T(key));
        }
        Texts.SetLanguage("en");
        Assert.Equal("Media of this thread", Texts.T("bottomDock.archive.mediaList"));
        Texts.SetLanguage("de");
        Assert.Equal("Medien dieses Threads", Texts.T("bottomDock.archive.mediaList"));
    }
}
