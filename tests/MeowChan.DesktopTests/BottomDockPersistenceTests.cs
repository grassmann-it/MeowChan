using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Desktop.Controls.Docking;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BottomDockPersistenceTests
{
    [Theory]
    [InlineData((int)DockMode.Pinned, "media")]
    [InlineData((int)DockMode.Full, "media")]
    [InlineData((int)DockMode.Rail, "posts")]
    [InlineData((int)DockMode.Hidden, "posts")]
    public void TheInternalHostRoundTripsAnExplicitState(int mode, string tab)
    {
        Show((window, host) =>
        {
            BottomDockViewState state = new((DockMode)mode, 328, tab);
            host.ApplyState(state);
            Settle(window);
            Assert.Equal(state, host.CaptureState());
            Assert.Equal((DockMode)mode, host.Plan.Placement.Mode);
        });
    }

    [Fact]
    public void ConstrainedLayoutAndOverlayKeepTheRequestedPinnedHeight()
    {
        Show((window, host) =>
        {
            BottomDockViewState state = new(DockMode.Pinned, 420, "posts");
            host.ApplyState(state);
            Settle(window);
            Assert.Equal(420, host.Plan.Placement.Extent);

            Resize(window, 1280, 400);
            Assert.Equal(160, host.Plan.Placement.Extent);
            Assert.Equal(state, host.CaptureState());

            Resize(window, 800, 600);
            Assert.True(host.Plan.IsRail);
            host.Open();
            Settle(window);
            Assert.True(host.Plan.IsOverlay);
            Assert.Equal(state, host.CaptureState());

            Resize(window, 1440, 720);
            Assert.True(host.Plan.IsPinned);
            Assert.Equal(420, host.Plan.Placement.Extent);
        });
    }

    [Fact]
    public void ExplicitLimitsCapTheHostWithoutChangingItsRequestedHeight()
    {
        Show((window, host) =>
        {
            host.Limits = new BottomDockLimits(600, 96, 40);
            host.ApplyState(new BottomDockViewState(DockMode.Pinned, 600, "posts"));
            Settle(window);
            Assert.Equal(288, host.Plan.Placement.Extent);
            Assert.Equal(600, host.CaptureState().Height);
            Assert.Equal(48, BottomDockPlan.RailSnapThreshold(host.Limits));
        });
    }

    private static BottomDockHost BuildHost() => new()
    {
        MainContent = new Border { Name = "MainArea", Child = new Button { Name = "MainButton", Content = "Main", Focusable = true } }
    };

    private static void Resize(Window window, double width, double height)
    {
        window.PlatformImpl!.Resize(new Size(width, height), WindowResizeReason.User);
        Settle(window);
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void Show(Action<Window, BottomDockHost> exercise) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BottomDockHost host = BuildHost();
            host.SetTabs(new BottomDockTab[]
            {
                new("posts", () => new Border { Name = "PostsBody", Child = new ListBox { Name = "PostsList" } }, title: "Posts"),
                new("media", () => new Border { Name = "MediaBody", Child = new Button { Name = "MediaButton", Content = "Media", Focusable = true } }, title: "Media"),
            }, "posts");
            Window window = new() { Content = host, Width = 1440, Height = 720 };
            try
            {
                window.Show();
                Settle(window);
                exercise(window, host);
            }
            finally { window.Close(); }
        });
}
