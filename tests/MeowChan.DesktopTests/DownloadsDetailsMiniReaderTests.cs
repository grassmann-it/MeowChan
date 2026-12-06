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
    public void DownloadsStartsWithTheMiniReaderInDetailsAndTheFullHeightForTheTable() => RunWithGrid(fixture =>
    {
        fixture.ShowThreads([Thread(1)]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();

        Border table = fixture.Find<Border>("DownloadsPanel");
        Grid workspace = fixture.Find<Grid>("WorkspaceContentGrid");
        Assert.Same(workspace, table.GetVisualParent());
        Assert.Same(workspace, fixture.Window.DownloadsDock.MainContent);
        Assert.False(fixture.Window.DownloadsDock.Plan.IsVisible);
        Assert.Equal(workspace.Bounds.Height, table.Bounds.Height, 1);

        Border panel = fixture.Find<Border>("WorkspaceInspector");
        TabControl tabs = fixture.Find<TabControl>("InspectorPreviewTabs");
        var posts = fixture.Find<InspectorRecentPostList>("InspectorRecentList");
        Assert.True(panel.IsVisualAncestorOf(tabs));
        Assert.True(panel.IsVisualAncestorOf(posts));
        Assert.True(fixture.Find<Grid>("InspectorPostBody").IsEffectivelyVisible);
        Assert.Equal(new[] { "InspectorPostTab", "InspectorMediaTab", "InspectorRepliesTab" },
            tabs.Items.OfType<TabItem>().Select(tab => tab.Name));
        Assert.Null(fixture.Window.FindControl<Control>("InspectorDockLink"));
        return Task.CompletedTask;
    });

    [Fact]
    public void TheBottomPlacementGripResizesTheDockAndGivesItsPreviewTheExtraSpace() => RunWithGrid(async fixture =>
    {
        MainWindow window = fixture.Window;
        Config config = window.SessionHost.Config;
        config.ThreadPreviewPlacement = ThreadPreviewPlacement.Bottom;
        window.PlatformImpl!.Resize(new Size(1240, 1000), WindowResizeReason.User);
        fixture.ShowThreads([Thread(1)]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();

        BottomDockHost dock = window.DownloadsDock;
        Assert.True(dock.Plan.IsPinned);
        Assert.False(fixture.Find<PanelResizeGrip>("InspectorPreviewGrip").IsEffectivelyVisible);
        GridSplitter grip = dock.GetVisualDescendants().OfType<GridSplitter>().Single(child => child.Name == "BottomDockGrip");
        Border frame = dock.GetVisualDescendants().OfType<Border>().Single(child => child.Name == "BottomDockFrame");
        Grid preview = fixture.Find<Grid>("InspectorPostBody");
        Assert.True(frame.IsVisualAncestorOf(preview));
        Border table = fixture.Find<Border>("DownloadsPanel");
        double startFrame = frame.Bounds.Height;
        double startPreview = preview.Bounds.Height;
        double startTable = table.Bounds.Height;
        Point start = grip.TranslatePoint(new Rect(grip.Bounds.Size).Center, window)!.Value;
        Point end = start - new Vector(0, 200);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(start - new Vector(0, 90), RawInputModifiers.LeftMouseButton);
        fixture.Layout();
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        fixture.Layout();
        window.MouseUp(end, MouseButton.Left);
        fixture.Layout();

        Assert.InRange(frame.Bounds.Height - startFrame, 199, 201);
        Assert.InRange(preview.Bounds.Height - startPreview, 199, 201);
        Assert.InRange(startTable - table.Bounds.Height, 199, 201);
        Assert.InRange(dock.Wish.Extent, startFrame + 199, startFrame + 201);
        double tableEnd = table.TranslatePoint(new Point(0, table.Bounds.Height), window)!.Value.Y;
        double frameStart = frame.TranslatePoint(default, window)!.Value.Y;
        Assert.InRange(frameStart - tableEnd, -1, 1);
        Assert.Equal(Config.InspectorHeaderPercentDefault, config.InspectorHeaderPercent);
        await (Task)fixture.CallWindow("FlushWindowPreferencesAsync")!;
        await window.SessionHost.FlushPreferencesAsync();
        Assert.Equal(dock.Wish.Extent, Config.LoadConfig(config.ProfileDirectory!).DownloadsPreviewDockHeight, 5);
    });

    [Fact]
    public void TheReadingLayoutResizesAndThePreviewCollapseIsRememberedPerProfile() => RunWithGrid(async fixture =>
    {
        MainWindow window = fixture.Window;
        Config config = window.SessionHost.Config;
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
        fixture.Layout();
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
        Assert.Equal(880, width.ActualWidth, 0);
        Assert.True(workspace.ColumnDefinitions[0].ActualWidth >= 480);
        Assert.Equal(42, recent.ColumnDefinitions[0].Width.Value);
        Assert.Equal(58, recent.ColumnDefinitions[2].Width.Value);
        double available = recent.Bounds.Width - 6;
        Assert.InRange(recent.ColumnDefinitions[0].ActualWidth, available * .42 - 1, available * .42 + 1);

        Point start = grip.TranslatePoint(new Rect(grip.Bounds.Size).Center, window)!.Value;
        Point end = start + new Vector(available * .06, 0);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        fixture.Layout();
        Assert.Equal(48, config.InspectorSplitPostsPercent);
        window.MouseUp(end, MouseButton.Left);
        await window.SessionHost.FlushPreferencesAsync();
        Assert.Equal(48, Config.LoadConfig(config.ProfileDirectory!).InspectorSplitPostsPercent);
        Assert.True(grip.Focus());
        foreach ((Key key, int expected) in new[] { (Key.Left, 46), (Key.Right, 48), (Key.Home, 30), (Key.End, 70), (Key.Enter, 42) })
        {
            window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
            window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
            fixture.Layout();
            Assert.Equal(expected, config.InspectorSplitPostsPercent);
        }

        Button collapse = fixture.Find<Button>("InspectorPreviewCollapse");
        collapse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        fixture.Layout();
        Grid layout = fixture.Find<Grid>("InspectorLayout");
        Assert.Equal(GridLength.Star, layout.RowDefinitions[1].Height);
        Assert.Equal(0, layout.RowDefinitions[3].Height.Value);
        Assert.True(collapse.IsEffectivelyVisible);
        Assert.False(grip.IsEffectivelyVisible);
        Assert.False(fixture.Find<PanelResizeGrip>("InspectorPreviewGrip").IsVisible);
        await window.SessionHost.FlushPreferencesAsync();
        Config saved = Config.LoadConfig(config.ProfileDirectory!);
        Assert.True(saved.GetLayoutProfile("Advanced").InspectorPreviewCollapsed);
        Assert.False(saved.GetLayoutProfile("Simple").InspectorPreviewCollapsed);

        collapse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        width.Width = new GridLength(320);
        fixture.Layout();
        Assert.True(layout.RowDefinitions[3].Height.IsStar);
        Assert.False(list.SplitMode);
        Assert.False(fixture.Find<ToggleButton>("InspectorSplitToggle").IsVisible);

        config.ThreadPreviewPlacement = ThreadPreviewPlacement.Right;
        BooruReviewTestPlatform.Resize(window, 800);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();
        Assert.Equal(320, fixture.Find<Border>("WorkspaceInspector").Bounds.Width);
        Assert.False(fixture.Find<GridSplitter>("WorkspaceInspectorSplitter").IsVisible);
        Assert.False(list.SplitMode);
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
        fixture.Layout();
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
            foreach (string key in new[] { "detail.postsTab", "detail.mediaTab", "detail.repliesLabel", "detail.previewTabs", "bottomDock.noReplies",
                "detail.split", "detail.splitMode", "detail.splitAuto", "detail.splitOn", "detail.splitOff", "detail.splitShare", "detail.excerptLines",
                "detail.previewResize", "detail.previewResizeHint", "detail.splitResize", "detail.splitResizeHint", "detail.mediaPane", "detail.mediaPaneEmpty",
                "detail.previewCollapse", "detail.previewExpand" })
                Assert.False(string.IsNullOrWhiteSpace(Texts.Own(key)), $"{code}: {key}");
        }
    }

    private static void RunWithGrid(Func<DownloadWindowFixture, Task> exercise) =>
        Run(exercise, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()));
}
