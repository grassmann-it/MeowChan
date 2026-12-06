using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Interfaces;
using MeowChan.Desktop.Localization;
using Semi.Avalonia.DataGrid;
using static MeowChan.DesktopTests.DownloadWindowFixture;

namespace MeowChan.DesktopTests;

// BD-04: Posts and Media moved from the narrow details panel into the bottom dock under the Downloads table. The panel keeps what the
// selected thread is; the dock keeps what lies around it. A closed dock starts no read.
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
    public void PostsAndMediaAreTabsOfTheDockUnderTheTableNotOfTheDetailsPanel() => RunWithGrid(fixture =>
    {
        MainWindow window = fixture.Window;
        BottomDockHost dock = window.DownloadsDock;
        fixture.Layout();

        Assert.Equal(new[] { MainWindow.DockPostsTab, MainWindow.DockMediaTab, MainWindow.DockRepliesTab }, dock.Tabs.Select(tab => tab.Id));
        // The thread table is the dock's main area, so the dock sits under it and beside the details panel.
        Assert.Same(fixture.Find<Border>("DownloadsPanel"), dock.MainContent);
        Assert.Same(fixture.Find<Grid>("WorkspaceContentGrid"), dock.GetVisualParent());
        // Downloads starts half open: Posts and Media were visible there before.
        Assert.True(dock.Plan.IsPinned);
        Assert.Equal(MainWindow.DockPostsTab, dock.ActiveTabId);
        // Nothing of the old header is left in the panel: no tab strip, no post list, no media grid.
        Assert.Null(window.FindControl<Control>("InspectorPreviewTabs"));
        Border panel = fixture.Find<Border>("WorkspaceInspector");
        Assert.False(panel.GetVisualDescendants().Contains(fixture.Find<Control>("InspectorRecentList")));
        Assert.False(panel.GetVisualDescendants().Contains(fixture.Find<Control>("InspectorMediaGrid")));
        Assert.True(dock.GetVisualDescendants().Contains(fixture.Find<Control>("InspectorRecentList")));
        return Task.CompletedTask;
    });

    [Fact]
    public void AClosedDockReadsNothingAndTheTabsAndTheirTextsFollowTheLanguage() => RunWithGrid(fixture =>
    {
        MainWindow window = fixture.Window;
        BottomDockHost dock = window.DownloadsDock;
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
        if (!fixture.Find<Border>("WorkspaceInspector").IsVisible) fixture.CallWindow("OpenWorkspaceDetails");
        ReaderBodyTextBlock op = fixture.Find<ReaderBodyTextBlock>("InspectorPostText");
        await BooruTestSupport.WaitAsync(() => op.Document?.Text == "Opening 101", "the opening post of the first thread");
        Assert.True(window.DownloadsDock.Plan.IsBodyOpen);
        window.DownloadsDock.CollapseToRail();
        fixture.Layout();
        long started = reads.FullReads + reads.ExcerptReads + reads.ManifestReads;
        fixture.Select(2);
        Assert.Null(op.Document);
        Assert.False(fixture.Find<Border>("InspectorOpeningPost").IsVisible);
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
    public void TheDockStateIsRememberedForTheViewAndTheOpeningPostStaysInThePanel() => RunWithGrid(fixture =>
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

        // The opening post's short form (its tile) and the way to the dock live in the details panel.
        Border panel = fixture.Find<Border>("WorkspaceInspector");
        Assert.Contains(fixture.Find<Border>("InspectorOpeningPost"), panel.GetVisualDescendants());
        Assert.Contains(fixture.Find<Button>("InspectorDockLink"), panel.GetVisualDescendants());
        Assert.Equal(Texts.T("bottomDock.openPostsMedia"), fixture.Find<Button>("InspectorDockLink").Content);
        return Task.CompletedTask;
    });

    [Fact]
    public void TheNewTextsExistInEveryLanguage()
    {
        foreach (string code in new[] { "cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans" })
        {
            Texts.SetLanguage(code);
            foreach (string key in new[] { "bottomDock.tab.posts", "bottomDock.tab.media", "bottomDock.tab.replies", "bottomDock.noReplies", "bottomDock.openPostsMedia" })
                Assert.NotEqual(key, Texts.T(key));
        }
    }

    private static void RunWithGrid(Func<DownloadWindowFixture, Task> exercise) =>
        Run(exercise, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()));
}
