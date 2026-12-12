using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Motion;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class BottomDockVirtualizationTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void LargeDockListsMeets100MsFirstDisplayAnd50MsScrollBudgetWithBoundedVirtualization() =>
        BooruComponentDispatcher.Run(() =>
        {
            Stopwatch cold = Stopwatch.StartNew();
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

                output.WriteLine($"Cold window {cold.Elapsed.TotalMilliseconds:F1} ms");
                Stopwatch firstDisplay = Stopwatch.StartNew();
                host.Open("posts");
                Settle(window);
                double firstMs = firstDisplay.Elapsed.TotalMilliseconds;
                Assert.NotNull(postList);

                int realizedPosts = postList!.GetVisualDescendants().OfType<ListBoxItem>().Count();
                Assert.True(realizedPosts > 0 && realizedPosts < 100,
                    $"Expected bounded virtualization for {postCount} posts, found {realizedPosts} realized rows.");

                double worstPostScroll = MeasureScrollSteps(window, postList, postCount);

                host.SelectTab("media");
                Settle(window);
                Assert.NotNull(mediaList);
                int realizedMedia = mediaList!.GetVisualDescendants().OfType<ListBoxItem>().Count();
                Assert.True(realizedMedia > 0 && realizedMedia < 100,
                    $"Expected bounded virtualization for {mediaCount} media, found {realizedMedia} realized tiles.");

                double worstMediaScroll = MeasureScrollSteps(window, mediaList, mediaCount);
                output.WriteLine($"First display {firstMs:F1} ms, worst scroll posts {worstPostScroll:F1} ms, media {worstMediaScroll:F1} ms");
                Assert.True(firstMs <= 100, $"First dock posts render took {firstMs:0.0} ms > 100 ms.");
                Assert.True(worstPostScroll <= 50, $"Posts scroll step took {worstPostScroll:0.0} ms > 50 ms.");
                Assert.True(worstMediaScroll <= 50, $"Media scroll step took {worstMediaScroll:0.0} ms > 50 ms.");
            }
            finally { window.Close(); }
        });

    private static double MeasureScrollSteps(Window window, ListBox list, int total)
    {
        double worst = 0;
        for (int step = 0; step <= 20; step++)
        {
            int index = step * (total - 1) / 20;
            Stopwatch watch = Stopwatch.StartNew();
            list.ScrollIntoView(index);
            Settle(window);
            worst = Math.Max(worst, watch.Elapsed.TotalMilliseconds);
        }
        Assert.NotNull(list.ContainerFromIndex(total - 1));
        return worst;
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
