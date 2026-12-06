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
        Assert.Empty(workspace.GetVisualDescendants().OfType<BottomDockHost>());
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
            foreach (string key in new[] { "detail.postsTab", "detail.mediaTab", "detail.repliesLabel", "detail.previewTabs", "bottomDock.noReplies" })
                Assert.False(string.IsNullOrWhiteSpace(Texts.Own(key)), $"{code}: {key}");
        }
    }

    private static void RunWithGrid(Func<DownloadWindowFixture, Task> exercise) =>
        Run(exercise, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()));
}
