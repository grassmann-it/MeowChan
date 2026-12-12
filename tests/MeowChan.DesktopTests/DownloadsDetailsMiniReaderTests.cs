using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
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

[Collection("Localization")]
public sealed class DownloadsDetailsMiniReaderTests : IDisposable
{
    public DownloadsDetailsMiniReaderTests()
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
    public void DownloadsStartsWithPostsAndTheTableKeepsItsFullHeight() => RunWithGrid(fixture =>
    {
        fixture.ShowThreads([Thread(1)]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();

        Border table = fixture.Find<Border>("DownloadsPanel");
        Border intake = fixture.Find<Border>("DownloadsIntakeSection");
        Grid listColumn = fixture.Find<Grid>("DownloadsListColumn");
        Grid workspace = fixture.Find<Grid>("WorkspaceContentGrid");
        Border panel = fixture.Find<Border>("WorkspaceInspector");
        Assert.Same(workspace, panel.GetVisualParent());
        Rect InWorkspace(Control control) => new(control.TranslatePoint(default, workspace)!.Value, control.Bounds.Size);
        Assert.Equal(workspace.Bounds.Height, listColumn.Bounds.Height, 1);
        Assert.Equal(InWorkspace(listColumn).Bottom, InWorkspace(table).Bottom, 1);
        Assert.True(InWorkspace(intake).Bottom <= InWorkspace(table).Top + 1);
        Assert.True(InWorkspace(table).Right <= InWorkspace(panel).Left);

        TabControl tabs = fixture.Find<TabControl>("InspectorPreviewTabs");
        Assert.Equal(new[] { "InspectorInfoTab", "InspectorPostTab", "InspectorMediaTab" },
            tabs.Items.OfType<TabItem>().Where(tab => tab.IsVisible).Select(tab => tab.Name));
        Assert.Same(fixture.Find<TabItem>("InspectorPostTab"), tabs.SelectedItem);
        Assert.True(fixture.Find<Control>("InspectorPostBody").IsEffectivelyVisible);
        Assert.True(fixture.Find<Control>("InspectorCondensedStatistics").IsEffectivelyVisible);
        Assert.Null(fixture.Window.FindControl<Control>("InspectorPreviewGrip"));
        Assert.Null(fixture.Window.FindControl<Control>("InspectorPreviewCollapse"));

        Assert.True(fixture.Find<TabItem>("InspectorPostTab").Focus());
        fixture.Window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.None, null);
        fixture.Window.KeyRelease(Key.Left, RawInputModifiers.None, PhysicalKey.None, null);
        Assert.Same(fixture.Find<TabItem>("InspectorInfoTab"), tabs.SelectedItem);
        Assert.True(fixture.Find<Control>("InspectorInfoBody").IsEffectivelyVisible);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(InspectorDetailTab.Info, InspectorDetailTab.Media, "InspectorInfoTab")]
    [InlineData(InspectorDetailTab.Posts, InspectorDetailTab.Media, "InspectorPostTab")]
    [InlineData(InspectorDetailTab.Media, InspectorDetailTab.Posts, "InspectorMediaTab")]
    [InlineData(InspectorDetailTab.Last, InspectorDetailTab.Media, "InspectorMediaTab")]
    [InlineData(InspectorDetailTab.Last, InspectorDetailTab.Info, "InspectorInfoTab")]
    public void TheStartupTabAppliesAndAnExplicitSelectionSurvivesNavigation(
        InspectorDetailTab startup, InspectorDetailTab last, string expectedTab) => RunWithGrid(async fixture =>
    {
        Config config = fixture.Window.SessionHost.Config;
        await fixture.Window.SessionHost.SaveViewPreferencesAsync(saved =>
        {
            saved.InspectorStartupTab = startup;
            saved.LastInspectorTab = last;
        });
        fixture.ShowThreads([Thread(1), Thread(2)]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();

        TabControl tabs = fixture.Find<TabControl>("InspectorPreviewTabs");
        Assert.Same(fixture.Find<TabItem>(expectedTab), tabs.SelectedItem);
        string chosen = expectedTab == "InspectorMediaTab" ? "InspectorPostTab" : "InspectorMediaTab";
        fixture.SelectInspectorTab(chosen);
        fixture.Select(2);
        fixture.CallWindow("ToggleWorkspaceDetails");
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();
        Assert.Same(fixture.Find<TabItem>(chosen), tabs.SelectedItem);
        await fixture.Window.SessionHost.FlushPreferencesAsync();
        Config persisted = Config.LoadConfig(config.ProfileDirectory!);
        Assert.Equal(chosen == "InspectorMediaTab" ? InspectorDetailTab.Media : InspectorDetailTab.Posts, persisted.LastInspectorTab);
        Assert.Equal(startup, persisted.InspectorStartupTab);
    });

    [Theory]
    [InlineData("Info", InspectorDetailTab.Info, "InspectorInfoTab")]
    [InlineData("Last used", InspectorDetailTab.Last, "InspectorMediaTab")]
    public void DetailPanelSettingsSaveTheStartupTab(string label, InspectorDetailTab startup, string expectedTab) => RunWithGrid(async fixture =>
    {
        fixture.ShowThreads([Thread(1)]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.SelectInspectorTab("InspectorMediaTab");

        Button settings = fixture.Find<Button>("InspectorMediaSettings");
        var settingsFlyout = Assert.IsType<Flyout>(settings.Flyout);
        settingsFlyout.ShowAt(settings);
        fixture.Layout();
        PopupContentAssertions.Rendered(settingsFlyout.Popup, "Downloads inspector settings");
        ComboBox policy = fixture.Find<ComboBox>("InspectorStartupTabChoice");
        Assert.Equal(new[] { "Info", "Posts", "Media", "Last used" }, policy.Items.OfType<string>());
        Assert.Equal("Posts", policy.SelectedItem);
        policy.SelectedItem = label;
        fixture.Find<Button>("InspectorMediaApply").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await BooruTestSupport.WaitAsync(() =>
        {
            fixture.Layout();
            return !settings.Flyout.IsOpen && ReferenceEquals(fixture.Find<TabControl>("InspectorPreviewTabs").SelectedItem,
                fixture.Find<TabItem>(expectedTab));
        }, "the saved startup tab");
        await fixture.Window.SessionHost.FlushPreferencesAsync();
        Config saved = Config.LoadConfig(fixture.Window.SessionHost.Config.ProfileDirectory!);
        Assert.Equal(startup, saved.InspectorStartupTab);
        if (startup == InspectorDetailTab.Last)
            Assert.Equal(InspectorDetailTab.Media, saved.GetInspectorStartupTab(watcher: false));
    });

    [Fact]
    public void SwitchingToBottomKeepsTheSamePanelAndSelectedTab() => RunWithGrid(fixture =>
    {
        MainWindow window = fixture.Window;
        fixture.ShowThreads([Thread(1)]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.SelectInspectorTab("InspectorMediaTab");

        Border panel = fixture.Find<Border>("WorkspaceInspector");
        TabControl tabs = fixture.Find<TabControl>("InspectorPreviewTabs");
        Grid body = fixture.Find<Grid>("WorkspaceBody");
        Grid host = fixture.Find<Grid>("WorkspaceContentGrid");
        Border table = fixture.Find<Border>("DownloadsPanel");
        Assert.Same(host, panel.GetVisualParent());
        Assert.Equal(0, Grid.GetRow(panel));
        window.PlatformImpl!.Resize(new Size(800, 720), WindowResizeReason.User);
        fixture.Layout();

        Assert.Same(host, panel.GetVisualParent());
        Assert.Equal(2, Grid.GetRow(panel));
        Assert.Same(fixture.Find<TabItem>("InspectorMediaTab"), tabs.SelectedItem);
        Assert.True(panel.IsVisualAncestorOf(tabs));
        Assert.True(fixture.Find<Control>("InspectorMediaBody").IsEffectivelyVisible);
        Assert.False(fixture.Find<GridSplitter>("WorkspaceInspectorSplitter").IsVisible);
        Assert.DoesNotContain(body.GetVisualDescendants(), child => child is BottomDockHost);
        double tableEnd = table.TranslatePoint(new Point(0, table.Bounds.Height), window)!.Value.Y;
        double panelStart = panel.TranslatePoint(default, window)!.Value.Y;
        Control grip = fixture.Find<Control>("DownloadsDetailsGrip");
        Assert.True(grip.IsEffectivelyVisible);
        Assert.Equal(DetailsDockRules.Grip, grip.Bounds.Height, 1);
        Assert.InRange(panelStart - tableEnd, grip.Bounds.Height - 1, grip.Bounds.Height + 1);

        fixture.CallWindow("ToggleWorkspaceDetails");
        fixture.Layout();
        Assert.False(panel.IsEffectivelyVisible);
        Assert.Equal(new GridLength(0), host.RowDefinitions[1].Height);
        Assert.Equal(new GridLength(0), host.RowDefinitions[2].Height);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(ThreadPreviewPlacement.Right)]
    [InlineData(ThreadPreviewPlacement.Bottom)]
    public void TheReadingLayoutResizesAndOnlyItsPostsTabShowsTheSplitGrip(ThreadPreviewPlacement placement) => RunWithGrid(async fixture =>
    {
        using DockLayoutCycleProbe cycles = new();
        MainWindow window = fixture.Window;
        Config config = window.SessionHost.Config;
        config.ThreadPreviewPlacement = placement;
        window.PlatformImpl!.Resize(new Size(1920, 1080), WindowResizeReason.User);
        DesktopThreadEntry entry = Thread(1);
        ResourceId thread = entry.Snapshot.Id;
        CapturedPost openingPost = new(thread.Thread!, 0, PostFieldPresence.All, Html: "Opening post");
        ArchiveThreadSummary summary = new(thread, entry.Snapshot.Url, "", "", ThreadSourceState.Archived, true,
            DateTimeOffset.UnixEpoch, null, 1, 1);
        ArchivedThreadExcerpt excerpt = new(summary, [], true, true, null, 1, thread.Thread, [0], [openingPost]);
        using InspectorThreadReads reads = new((_, _) => Task.FromResult<ArchivedThreadView?>(excerpt.ToView()),
            (_, _, _) => Task.FromResult<ArchivedThreadExcerpt?>(excerpt));
        typeof(MainWindow).GetField("_inspectorThreadReads", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(window, reads);
        fixture.ShowThreads([entry]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        Grid workspace = fixture.Find<Grid>("WorkspaceContentGrid");
        ColumnDefinition width = workspace.ColumnDefinitions[2];
        width.Width = new GridLength(880);
        fixture.SelectInspectorTab("InspectorPostTab");
        var list = fixture.Find<InspectorRecentPostList>("InspectorRecentList");
        Grid recent = fixture.Find<Grid>("InspectorRecentPosts");
        PanelResizeGrip grip = fixture.Find<PanelResizeGrip>("InspectorSplitGrip");
        await BooruTestSupport.WaitAsync(() =>
        {
            fixture.Layout();
            return list.ItemCount == 1 && grip.IsEffectivelyVisible;
        }, "the opening post in the reading layout");
        Assert.True(list.SplitMode);
        Assert.Equal("1", list.OpenPostId);
        if (placement == ThreadPreviewPlacement.Right)
        {
            Assert.Equal(880, width.ActualWidth, 0);
            Assert.True(workspace.ColumnDefinitions[0].ActualWidth >= 480);
        }
        Border inspector = fixture.Find<Border>("WorkspaceInspector");
        Assert.Same(workspace, inspector.GetVisualParent());
        Assert.Equal(placement == ThreadPreviewPlacement.Bottom ? 2 : 0, Grid.GetRow(inspector));
        Grid media = fixture.Find<Grid>("InspectorSplitPane");
        Grid postsHost = fixture.Find<Grid>("InspectorPostListHost");
        Assert.Equal(0, Grid.GetColumn(postsHost));
        Assert.Equal(1, Grid.GetColumn(grip));
        Assert.Equal(2, Grid.GetColumn(media));
        Rect postsBounds = new(list.TranslatePoint(default, recent)!.Value, list.Bounds.Size);
        Assert.Equal(postsHost.Bounds.Height, list.Bounds.Height, 1);
        Assert.True(postsBounds.Right <= grip.Bounds.Left && grip.Bounds.Right <= media.Bounds.Left);
        Assert.Equal(8, grip.Bounds.Width, 0);
        // r87: Posts and Media share one divider; the Posts share mirrors the stage share of the current edge.
        bool bottom = placement == ThreadPreviewPlacement.Bottom;
        int startPercent = Math.Clamp(100 - config.InspectorStagePercent(bottom),
            Config.InspectorSplitPostsPercentMinimum, Config.InspectorSplitPostsPercentMaximum);
        Assert.Equal(startPercent, recent.ColumnDefinitions[0].Width.Value);
        Assert.Equal(100 - startPercent, recent.ColumnDefinitions[2].Width.Value);
        double available = recent.Bounds.Width - grip.Bounds.Width;
        Assert.InRange(list.Bounds.Width, available * startPercent / 100 - 1, available * startPercent / 100 + 1);
        Assert.InRange(media.Bounds.Width, available * (100 - startPercent) / 100 - 1, available * (100 - startPercent) / 100 + 1);

        Point start = grip.TranslatePoint(new Rect(grip.Bounds.Size).Center, window)!.Value;
        Point end = start + new Vector(available * .06, 0);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        fixture.Layout();
        Assert.Equal(startPercent + 6, config.InspectorSplitPostsPercent);
        Assert.Equal(100 - (startPercent + 6), config.InspectorStagePercent(bottom));
        Assert.InRange(list.Bounds.Width, available * (startPercent + 6) / 100 - 1, available * (startPercent + 6) / 100 + 1);
        window.MouseUp(end, MouseButton.Left);
        await window.SessionHost.FlushPreferencesAsync();
        Assert.Equal(startPercent + 6, Config.LoadConfig(config.ProfileDirectory!).InspectorSplitPostsPercent);
        Assert.Equal(100 - (startPercent + 6), Config.LoadConfig(config.ProfileDirectory!).InspectorStagePercent(bottom));

        Assert.True(grip.Focus());
        double gripPosition = grip.Bounds.Left;
        double mediaWidth = media.Bounds.Width;
        PressGripKey(Key.Left);
        Assert.Equal(startPercent + 5, config.InspectorSplitPostsPercent);
        Assert.True(grip.Bounds.Left < gripPosition && media.Bounds.Width > mediaWidth);
        if (placement == ThreadPreviewPlacement.Right)
            Assert.InRange(gripPosition - grip.Bounds.Left, 7, 9);
        PressGripKey(Key.Right);
        Assert.Equal(startPercent + 6, config.InspectorSplitPostsPercent);
        Assert.InRange(grip.Bounds.Left, gripPosition - 1, gripPosition + 1);
        Assert.InRange(media.Bounds.Width, mediaWidth - 1, mediaWidth + 1);
        foreach ((Key key, int expected) in new[] { (Key.Home, 30), (Key.End, 70), (Key.Enter, 42), (Key.Right, 43) })
        {
            PressGripKey(key);
            Assert.Equal(expected, config.InspectorSplitPostsPercent);
            Assert.Equal(100 - expected, config.InspectorStagePercent(bottom));
        }
        await window.SessionHost.FlushPreferencesAsync();
        Assert.Equal(43, Config.LoadConfig(config.ProfileDirectory!).InspectorSplitPostsPercent);
        Assert.Equal(57, Config.LoadConfig(config.ProfileDirectory!).InspectorStagePercent(bottom));

        fixture.SelectInspectorTab("InspectorInfoTab");
        Assert.True(fixture.Find<Grid>("InspectorLayout").RowDefinitions[3].Height.IsStar);
        Assert.False(grip.IsEffectivelyVisible);
        fixture.SelectInspectorTab("InspectorPostTab");

        if (placement == ThreadPreviewPlacement.Right)
        {
            width.Width = new GridLength(320);
            fixture.Layout();
            // The same divider now resizes the stage above the posts.
            Assert.Equal(GridLength.Star, recent.ColumnDefinitions[0].Width);
            Assert.Equal(new GridLength(0), recent.ColumnDefinitions[2].Width);
            Assert.True(list.SplitMode);
            Assert.True(grip.IsEffectivelyVisible && window.InspectorSplitStacked);
            Assert.Equal(1, Grid.GetRow(grip));
            Assert.Equal(2, Grid.GetRow(postsHost));
            Assert.True(media.Bounds.Bottom <= grip.Bounds.Top && grip.Bounds.Bottom <= postsHost.Bounds.Top);
            Assert.True(media.Bounds.Height - DockStageMetrics.BandHeight >= recent.Bounds.Height * 0.70);
            width.Width = new GridLength(880);
            fixture.Layout();
        }
        await BooruTestSupport.WaitAsync(() =>
        {
            fixture.Layout();
            return grip.IsEffectivelyVisible && recent.ColumnDefinitions[0].Width.Value == 43;
        }, "the remembered Posts share after reopening the split");
        Assert.Equal(57, recent.ColumnDefinitions[2].Width.Value);
        Assert.InRange(list.Bounds.Width, available * .43 - 1, available * .43 + 1);

        config.ThreadPreviewPlacement = ThreadPreviewPlacement.Right;
        BooruReviewTestPlatform.Resize(window, 800);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();
        Assert.Equal(320, fixture.Find<Border>("WorkspaceInspector").Bounds.Width);
        Assert.False(fixture.Find<GridSplitter>("WorkspaceInspectorSplitter").IsVisible);
        Assert.True(list.SplitMode);
        Assert.True(grip.IsEffectivelyVisible && window.InspectorSplitStacked);
        Assert.Equal(0, Grid.GetColumn(grip));
        Assert.Equal(1, Grid.GetRow(grip));
        cycles.AssertNoCycles("Downloads Posts split sizing");

        void PressGripKey(Key key)
        {
            window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
            window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
            fixture.Layout();
        }
    });

    [Fact]
    public void ChangingSelectionWithDetailsClosedClearsTheOldOpeningPostWithoutReading() => RunWithGrid(async fixture =>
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
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.SelectInspectorTab("InspectorPostTab");
        var posts = fixture.Find<InspectorRecentPostList>("InspectorRecentList");
        await BooruTestSupport.WaitAsync(() => (posts.Items.OfType<InspectorRecentPost>().FirstOrDefault())?.ExpandedText == "Opening 101",
            "the opening post of the first thread");
        Assert.True(fixture.Find<Border>("WorkspaceInspector").IsVisualAncestorOf(posts));
        fixture.CallWindow("ToggleWorkspaceDetails");
        fixture.Layout();
        long started = reads.FullReads + reads.ExcerptReads + reads.ManifestReads;
        fixture.Select(2);
        Assert.Empty(posts.Items);
        Assert.False(fixture.Find<Grid>("InspectorPostBody").IsVisible);
        Assert.Equal(started, reads.FullReads + reads.ExcerptReads + reads.ManifestReads);
    });

    [Fact]
    public void TheNewTextsExistInEveryLanguage()
    {
        foreach (string code in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
        {
            Texts.SetLanguage(code);
            foreach (string key in new[] { "detail.infoTab", "detail.postsTab", "detail.mediaTab", "detail.previewTabs",
                "detail.previewSettings", "detail.previewPlacement", "detail.dock.drag", "detail.dock.dragHint", "detail.startupTab", "detail.startupTabLast",
                "detail.infoThread", "detail.infoBoardSource", "detail.infoCreated", "detail.infoLastPost", "detail.infoCounts",
                "detail.infoCountsValue", "detail.infoStorage", "detail.infoWatch", "detail.infoLastCheck", "detail.infoNextCheck",
                "detail.infoCheckInterval", "detail.infoAdaptiveInterval", "detail.infoDownloadStatus",
                "detail.infoProblems", "detail.infoRetry", "detail.infoOpeningPost", "detail.watchSettings", "downloads.watcher.findings",
                "detail.split", "detail.splitMode", "detail.splitAuto", "detail.splitOn", "detail.splitOff", "detail.splitShare",
                "detail.excerptLines", "detail.repliesLabel", "detail.splitResize", "detail.splitResizeHint", "detail.mediaPane",
                "detail.mediaPaneEmpty", "detail.openRecentPost", "detail.moreActions", "media.selection.openGallery",
                "media.selection.queue", "reader.thread.copyLink", "command.media.show-in-folder", "post.copy.linkDone",
                "post.copy.failed" })
                Assert.False(string.IsNullOrWhiteSpace(Texts.Own(key)), $"{code}: {key}");
        }
    }

    private static void RunWithGrid(Func<DownloadWindowFixture, Task> exercise) =>
        Run(exercise, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()));
}
