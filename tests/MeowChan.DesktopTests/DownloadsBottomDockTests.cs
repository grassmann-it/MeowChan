using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Interfaces;
using MeowChan.Desktop.Localization;
using Semi.Avalonia.DataGrid;
using static MeowChan.DesktopTests.DownloadWindowFixture;

namespace MeowChan.DesktopTests;

// Downloads uses the right-hand Mini-Reader and can move it to the optional bottom dock.
[Collection("Localization")]
public sealed class DownloadsBottomDockTests : IDisposable
{
    public DownloadsBottomDockTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    [Fact]
    public void TheDockPlanPinsTheTableColumnOfADetailsWindowAndTheWholeWindowRuleStaysTheDefault()
    {
        // 1240 DIP window: the table column beside the 320 DIP details panel is about 880 wide - pinned with the Downloads threshold,
        // but not with the 1000 DIP rule of a host that owns the whole window.
        Size column = new(880, 560);
        DockWish half = new(DockMode.Pinned, 280);
        Assert.True(BottomDockPlan.Fit(column, half, BottomDockLimits.Default, minPinWidth: MainWindow.DownloadsDockMinPinWidth).CanPinHalf);
        Assert.False(BottomDockPlan.Fit(column, half, BottomDockLimits.Default).CanPinHalf);
        // The threshold is a width: a narrower column or a forced overlay still goes to the rail.
        Assert.False(BottomDockPlan.Fit(new Size(MainWindow.DownloadsDockMinPinWidth - 1, 560), half, BottomDockLimits.Default,
            minPinWidth: MainWindow.DownloadsDockMinPinWidth).CanPinHalf);
        Assert.False(BottomDockPlan.Fit(column, half, BottomDockLimits.Default, forceOverlay: true,
            minPinWidth: MainWindow.DownloadsDockMinPinWidth).CanPinHalf);
    }

    [Fact]
    public void ASuppressedDockTakesNoRoomAndKeepsTheRememberedWish() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BottomDockHost host = new() { MainContent = new Border() };
        host.ApplyState(new BottomDockViewState(DockMode.Pinned, 300, null));
        Window window = new() { Width = 1000, Height = 720, Content = host };
        try
        {
            window.Show();
            window.UpdateLayout();
            Assert.True(host.Plan.IsPinned);

            host.Suppressed = true;
            window.UpdateLayout();
            Assert.False(host.Plan.IsVisible);
            Assert.Equal(new BottomDockViewState(DockMode.Pinned, 300, null), host.CaptureState());

            host.Suppressed = false;
            window.UpdateLayout();
            Assert.True(host.Plan.IsPinned);
            Assert.Equal(300, host.Plan.Placement.Extent);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void DownloadsStartsWithTheMiniReaderInDetailsAndTheFullHeightForTheTable() => RunWithGrid(fixture =>
    {
        MainWindow window = fixture.Window;
        BottomDockHost dock = window.DownloadsDock;
        fixture.ShowThreads([Thread(1)]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();

        Assert.Equal(new[] { MainWindow.DockPostsTab, MainWindow.DockMediaTab, MainWindow.DockRepliesTab }, dock.Tabs.Select(tab => tab.Id));
        Border table = fixture.Find<Border>("DownloadsPanel");
        Assert.Same(table, dock.MainContent);
        Assert.Same(fixture.Find<Grid>("WorkspaceContentGrid"), dock.GetVisualParent());
        Assert.False(dock.Plan.IsVisible);
        Assert.Equal(0, dock.Plan.ReservedHeight);
        Assert.Equal(dock.Bounds.Height, table.Bounds.Height, 1);

        Border panel = fixture.Find<Border>("WorkspaceInspector");
        TabControl tabs = fixture.Find<TabControl>("InspectorPreviewTabs");
        var posts = fixture.Find<InspectorRecentPostList>("InspectorRecentList");
        Assert.True(panel.IsVisualAncestorOf(tabs));
        Assert.True(panel.IsVisualAncestorOf(posts));
        Assert.True(fixture.Find<Grid>("InspectorPostBody").IsEffectivelyVisible);
        Assert.Equal(new[] { "InspectorPostTab", "InspectorMediaTab", "InspectorRepliesTab" },
            tabs.Items.OfType<TabItem>().Select(tab => tab.Name));
        Assert.Null(window.FindControl<Control>("InspectorDockLink"));
        return Task.CompletedTask;
    });

    [Fact]
    public void AClosedDockReadsNothingAndTheTabsAndTheirTextsFollowTheLanguage() => RunWithGrid(fixture =>
    {
        MainWindow window = fixture.Window;
        BottomDockHost dock = window.DownloadsDock;
        dock.Open();
        fixture.Layout();
        Assert.True(window.DownloadsDockShowsPreviews);

        dock.CollapseToRail();
        fixture.Layout();
        Assert.False(window.DownloadsDockShowsPreviews);
        Assert.False(fixture.Find<Grid>("InspectorPostBody").IsVisible);
        Assert.False(fixture.Find<Grid>("InspectorMediaBody").IsVisible);

        dock.Close();
        fixture.Layout();
        Assert.False(window.DownloadsDockShowsPreviews);

        dock.Open();
        fixture.Layout();
        Assert.True(window.DownloadsDockShowsPreviews);
        Assert.Equal(new[] { "Posts", "Media", "Replies" }, dock.Tabs.Select(tab => tab.ResolvedTitle()));
        Texts.SetLanguage("de");
        Assert.Equal(new[] { "Posts", "Medien", "Antworten" }, dock.Tabs.Select(tab => tab.ResolvedTitle()));
        return Task.CompletedTask;
    });

    [Fact]
    public void ChangingSelectionOnTheRailClearsTheOldOpeningPostWithoutReading() => RunWithGrid(async fixture =>
    {
        MainWindow window = fixture.Window;
        DesktopThreadEntry[] rows =
        [
            Thread(1, "https://boards.4chan.org/g/thread/101"),
            Thread(2, "https://boards.4chan.org/g/thread/102")
        ];
        for (int i = 0; i < rows.Length; i++)
            rows[i] = rows[i] with { Snapshot = rows[i].Snapshot with { Id = new("4chan", "g", (101 + i).ToString()) } };
        ArchivedThreadExcerpt Excerpt(ResourceId id)
        {
            CapturedPost post = new(id.Thread!, 0, PostFieldPresence.All, Html: "Opening " + id.Thread);
            ArchiveThreadSummary summary = new(id, "https://boards.4chan.org/g/thread/" + id.Thread, "", "",
                ThreadSourceState.Archived, true, DateTimeOffset.UnixEpoch, null, 1, 1);
            return new(summary, [], true, true, null, 1, id.Thread, [0], [post]);
        }

        using InspectorThreadReads reads = new((id, _) => Task.FromResult<ArchivedThreadView?>(Excerpt(id).ToView()),
            (id, _, _) => Task.FromResult<ArchivedThreadExcerpt?>(Excerpt(id)));
        typeof(MainWindow).GetField("_inspectorThreadReads", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(window, reads);
        fixture.ShowThreads(rows);
        fixture.Select(1);
        if (fixture.Find<Border>("WorkspaceInspector").IsVisible) fixture.CallWindow("ToggleWorkspaceDetails");
        window.DownloadsDock.Open();
        fixture.Layout();
        var posts = fixture.Find<InspectorRecentPostList>("InspectorRecentList");
        await BooruTestSupport.WaitAsync(() => (posts.Items.OfType<InspectorRecentPost>().FirstOrDefault())?.ExpandedText == "Opening 101",
            "the opening post of the first thread");
        Assert.True(window.DownloadsDock.Plan.IsBodyOpen);
        window.DownloadsDock.CollapseToRail();
        fixture.Layout();
        long started = reads.FullReads + reads.ExcerptReads + reads.ManifestReads;
        fixture.Select(2);
        Assert.Empty(posts.Items);
        Assert.False(fixture.Find<Grid>("InspectorPostBody").IsVisible);
        Assert.Equal(started, reads.FullReads + reads.ExcerptReads + reads.ManifestReads);
    });

    [Fact]
    public void TheDockTakesTheLimitsOfTheSettingsAndANarrowWindowOpensItAsAnOverlay() => RunWithGrid(fixture =>
    {
        MainWindow window = fixture.Window;
        BottomDockHost dock = window.DownloadsDock;
        fixture.Layout();
        Assert.Equal(BottomDockLimits.Default, dock.Limits);

        Config config = fixture.WindowField<Config>("_config");
        config.BottomDockDefaultHeight = 360;
        config.BottomDockMinHeight = 150;
        config.BottomDockMaxHeightPercent = 55;
        fixture.CallWindow("ApplyDownloadsDockPreferences");
        Assert.Equal(new BottomDockLimits(360, 150, 55), dock.Limits);
        Assert.False(dock.ForceOverlay);

        dock.Open();
        window.Width = 1000;
        fixture.Layout();
        Assert.True(dock.ForceOverlay);
        Assert.False(dock.Plan.IsPinned);
        Assert.True(dock.Plan.IsVisible);
        window.Width = 1240;
        fixture.Layout();
        Assert.False(dock.ForceOverlay);
        return Task.CompletedTask;
    });

    [Fact]
    public void TheDockStateIsRememberedAndTheMiniReaderReturnsToDetailsWhenClosed() => RunWithGrid(fixture =>
    {
        MainWindow window = fixture.Window;
        BottomDockHost dock = window.DownloadsDock;
        fixture.Layout();

        dock.SelectTab(MainWindow.DockMediaTab);
        dock.SetWish(new DockWish(DockMode.Pinned, 320));
        BottomDockViewState captured = dock.CaptureState();
        Assert.Equal(new BottomDockViewState(DockMode.Pinned, 320, MainWindow.DockMediaTab), captured);

        Config saved = new();
        saved.SetBottomDockState(BottomDockViewKind.Downloads, captured);
        Assert.Equal(captured, saved.GetBottomDockState(BottomDockViewKind.Downloads));

        fixture.ShowThreads([Thread(1)]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();
        var posts = fixture.Find<InspectorRecentPostList>("InspectorRecentList");
        Assert.True(dock.IsVisualAncestorOf(posts));

        dock.Close();
        fixture.Layout();
        Border panel = fixture.Find<Border>("WorkspaceInspector");
        Assert.True(panel.IsVisualAncestorOf(posts));
        Assert.True(fixture.Find<TabControl>("InspectorPreviewTabs").IsEffectivelyVisible);
        return Task.CompletedTask;
    });

    [Fact]
    public void TheNewTextsExistInEveryLanguage()
    {
        foreach (string code in new[] { "cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans" })
        {
            Texts.SetLanguage(code);
            foreach (string key in new[] { "bottomDock.tab.posts", "bottomDock.tab.media", "bottomDock.tab.replies", "bottomDock.noReplies", "bottomDock.name" })
                Assert.NotEqual(key, Texts.T(key));
        }
    }

    private static void RunWithGrid(Func<DownloadWindowFixture, Task> exercise) =>
        Run(exercise, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()));
}
