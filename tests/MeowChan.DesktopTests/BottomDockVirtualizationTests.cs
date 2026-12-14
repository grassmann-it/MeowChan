using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Motion;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class BottomDockVirtualizationTests
{
    // The obsolete BottomDockHost timing test was replaced by the Downloads WorkspaceInspector frame test.
    [Fact]
    public void LargeLegacyHostListsKeepBoundedVirtualization() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            const int postCount = 1_000;
            const int mediaCount = 3_000;
            string[] posts = Enumerable.Range(0, postCount)
                .Select(i => $"#{8500 + i} · Compact post excerpt {i.ToString("D4", CultureInfo.InvariantCulture)}")
                .ToArray();
            string[] media = Enumerable.Range(0, mediaCount)
                .Select(i => $"media-{i.ToString("D4", CultureInfo.InvariantCulture)}.png")
                .ToArray();

            ListBox? postList = null;
            ListBox? mediaList = null;

            BottomDockHost host = new()
            {
                MainContent = new Border { Child = new Button { Content = "Picture" } }
            };
            host.SetTabs(
            [
                new BottomDockTab("posts", () => postList = new ListBox
                {
                    Name = "GalleryScalePosts",
                    ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel { Orientation = Orientation.Vertical }),
                    ItemsSource = posts
                }, title: "Posts"),
                new BottomDockTab("media", () => mediaList = new ListBox
                {
                    Name = "GalleryScaleMedia",
                    ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel { Orientation = Orientation.Horizontal }),
                    [ScrollViewer.HorizontalScrollBarVisibilityProperty] = ScrollBarVisibility.Auto,
                    [ScrollViewer.VerticalScrollBarVisibilityProperty] = ScrollBarVisibility.Disabled,
                    ItemsSource = media
                }, title: "Media")
            ], "posts");

            Window window = new() { Width = 1280, Height = 720, Content = host, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                Settle(window);
                Assert.False(host.IsTabRealized("posts"));
                Assert.False(host.IsTabRealized("media"));

                host.Open("posts");
                Settle(window);
                Assert.NotNull(postList);

                int realizedPosts = postList!.GetVisualDescendants().OfType<ListBoxItem>().Count();
                Assert.True(realizedPosts > 0 && realizedPosts < 100,
                    $"Expected bounded virtualization for {postCount} posts, found {realizedPosts} realized rows.");

                ScrollThrough(window, postList, postCount);

                host.SelectTab("media");
                Settle(window);
                Assert.NotNull(mediaList);
                int realizedMedia = mediaList!.GetVisualDescendants().OfType<ListBoxItem>().Count();
                Assert.True(realizedMedia > 0 && realizedMedia < 100,
                    $"Expected bounded virtualization for {mediaCount} media, found {realizedMedia} realized tiles.");

                ScrollThrough(window, mediaList, mediaCount);
            }
            finally { window.Close(); }
        });

    private static void ScrollThrough(Window window, ListBox list, int total)
    {
        for (int step = 0; step <= 20; step++)
        {
            int index = step * (total - 1) / 20;
            list.ScrollIntoView(index);
            Settle(window);
        }
        Assert.NotNull(list.ContainerFromIndex(total - 1));
    }

    private static void Settle(Window window)
    {
        BooruComponentDispatcher.DrainJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        BooruComponentDispatcher.DrainJobs();
        window.UpdateLayout();
    }
}
