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
    [InlineData(ThreadPreviewPlacement.Top)]
    public void TheReadingLayoutResizesAndOnlyItsPostsTabShowsTheSplitGrip(ThreadPreviewPlacement placement) => RunWithGrid(async fixture =>
    {
        using DockLayoutCycleProbe cycles = new();
        MainWindow window = fixture.Window;
        Config config = window.SessionHost.Config;
        config.ThreadPreviewPlacement = placement;
        bool horizontal = placement is ThreadPreviewPlacement.Bottom or ThreadPreviewPlacement.Top;
        int previousStackedPercent = config.InspectorStageStackedPercent;
        if (horizontal)
        {
            config.DownloadsDetailsDockSize = DetailsDockSize.Custom;
            config.DownloadsDetailsDockHeight = 440;
        }
        // The test sets the dock by hand at 1920 and 1380 DIP: the automatic opening of wide pages must not decide for it.
        config.WideSidebarAutoOpen = false;
        window.PlatformImpl!.Resize(new Size(1920, 1080), WindowResizeReason.Application);
        using var saved = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false);
        DesktopThreadEntry entry = Thread(1, directory: saved.Directory);
        entry = entry with { Snapshot = entry.Snapshot with { KnownMedia = 1, CompletedMedia = 1 } };
        ResourceId thread = entry.Snapshot.Id;
        CapturedPost openingPost = new(thread.Thread!, 0, PostFieldPresence.All, Html: "Opening post", Attachments: [saved.Attachment]);
        ArchiveThreadSummary summary = new(thread, entry.Snapshot.Url, "", "", ThreadSourceState.Archived, true,
            DateTimeOffset.UnixEpoch, null, 1, 1);
        ArchivedThreadExcerpt excerpt = new(summary, [saved.Directory], true, true, null, 1, thread.Thread, [0], [openingPost]);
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
        AssertStageGeometry(stacked: false);
        int startPercent = 100 - config.InspectorStagePercent(horizontal, stacked: false, posts: true);
        double available = recent.Bounds.Width - grip.Bounds.Width;

        // Headless pointer input uses the last rendered frame, not the latest layout.
        ContextGestures.CommitRender(window);
        Point start = grip.TranslatePoint(new Rect(grip.Bounds.Size).Center, window)!.Value;
        Point end = start + new Vector(available * .06, 0);
        window.MouseMove(start);
        ContextGestures.CommitRender(window);
        Assert.True(window.InputHitTest(start) is Visual hit && (ReferenceEquals(hit, grip) || grip.IsVisualAncestorOf(hit)));
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        fixture.Layout();
        Assert.Equal(startPercent + 6, config.InspectorSplitPostsPercent);
        Assert.Equal(100 - (startPercent + 6), config.InspectorStagePercent(horizontal, stacked: false, posts: true));
        AssertStageGeometry(stacked: false);
        window.MouseUp(end, MouseButton.Left);
        await window.SessionHost.FlushPreferencesAsync();
        Assert.Equal(100 - (startPercent + 6), Config.LoadConfig(config.ProfileDirectory!).InspectorStagePercent(horizontal, stacked: false, posts: true));

        Assert.True(grip.Focus());
        int before = config.InspectorSplitPostsPercent;
        await PressGripKeyAsync(Key.Left);
        Assert.True(config.InspectorSplitPostsPercent < before);
        await PressGripKeyAsync(Key.Right);
        Assert.Equal(before, config.InspectorSplitPostsPercent);
        foreach ((Key key, int expected) in new[]
                 {
                     (Key.Home, Config.InspectorSplitPostsPercentMinimum), (Key.End, Config.InspectorSplitPostsPercentMaximum),
                     (Key.Enter, 100 - Config.InspectorStagePercentDefault(horizontal, stacked: false, posts: true))
                 })
        {
            await PressGripKeyAsync(key);
            Assert.Equal(expected, config.InspectorSplitPostsPercent);
            Assert.Equal(100 - expected, config.InspectorStagePercent(horizontal, stacked: false, posts: true));
        }

        // Also cover a reset while the preceding save can still publish its old value.
        PressGripKey(Key.End);
        PressGripKey(Key.Enter);
        await window.SessionHost.FlushPreferencesAsync();
        int reset = 100 - Config.InspectorStagePercentDefault(horizontal, stacked: false, posts: true);
        Assert.Equal(reset, config.InspectorSplitPostsPercent);
        Assert.Equal(reset, Config.LoadConfig(config.ProfileDirectory!).InspectorSplitPostsPercent);

        fixture.SelectInspectorTab("InspectorInfoTab");
        Assert.True(fixture.Find<Grid>("InspectorLayout").RowDefinitions[3].Height.IsStar);
        Assert.False(grip.IsEffectivelyVisible);
        fixture.SelectInspectorTab("InspectorPostTab");
        await BooruTestSupport.WaitAsync(() =>
        {
            fixture.Layout();
            return grip.IsEffectivelyVisible;
        }, "the remembered Posts width after reopening the split");
        AssertStageGeometry(stacked: false);

        BooruReviewTestPlatform.Resize(window, 1380);
        // The user-reason resize leaves a quiet timer that would re-lay the workspace out under the widths set below: apply it now.
        fixture.WindowField<WideSidebarLayout>("_wideDownloadsInspector").FinishWindowResize();
        fixture.Layout();
        if (!horizontal)
        {
            AssertStageGeometry(stacked: false);
            // The right dock still has room beside Posts after the window resize. Shrink the dock itself to cross its threshold.
            width.Width = new GridLength(620);
            fixture.Layout();
            Assert.InRange(width.ActualWidth, ThreadPreviewRules.SplitAutoWidth,
                Config.InspectorStageRightSideBySideMinimumWidth - 1);
        }
        AssertStageGeometry(stacked: !horizontal);
        Assert.Equal(Config.InspectorStagePercentDefault(horizontal, stacked: false, posts: true),
            config.InspectorStagePercent(horizontal, stacked: false, posts: true));
        Assert.Equal(previousStackedPercent, config.InspectorStageStackedPercent);

        void AssertStageGeometry(bool stacked)
        {
            Assert.True(list.SplitMode);
            Assert.Equal(stacked, window.InspectorSplitStacked);
            if (!stacked)
            {
                Assert.True(postsHost.Bounds.Width >= ThreadPreviewRules.SplitPostsMinimum);
                Assert.True(media.Bounds.Width >= ThreadPreviewRules.SplitMediaMinimum);
                Assert.Equal(recent.Bounds.Height, media.Bounds.Height, 0.5);
                Assert.Equal(DetailsDockRules.Grip, grip.Bounds.Width, 0.5);
                Assert.True(postsHost.Bounds.Right <= grip.Bounds.Left && grip.Bounds.Right <= media.Bounds.Left);
            }
            else
            {
                Assert.Equal(recent.Bounds.Width, media.Bounds.Width, 0.5);
                Assert.Equal(recent.Bounds.Width, postsHost.Bounds.Width, 0.5);
                Assert.Equal(DetailsDockRules.Grip, grip.Bounds.Height, 0.5);
                Assert.True(media.Bounds.Bottom <= grip.Bounds.Top && grip.Bounds.Bottom <= postsHost.Bounds.Top);
                Assert.True(list.Bounds.Height >= DockStageMetrics.PostsVisibleMinimum);
            }
        }

        // Finish the tab save before directly changing the fixture's placement.
        await window.SessionHost.FlushPreferencesAsync();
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
            Assert.Same(grip, window.FocusManager?.GetFocusedElement());
        }

        async Task PressGripKeyAsync(Key key)
        {
            PressGripKey(key);
            int applied = config.InspectorSplitPostsPercent;
            await window.SessionHost.FlushPreferencesAsync();
            Config saved = Config.LoadConfig(config.ProfileDirectory!);
            Assert.Equal(applied, saved.InspectorSplitPostsPercent);
            Assert.Equal(100 - applied, saved.InspectorStagePercent(horizontal, stacked: false, posts: true));
            Assert.Equal(applied, config.InspectorSplitPostsPercent);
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
