using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Desktop.Controls.Docking;

namespace MeowChan.DesktopTests;

/// <summary>
/// BD-02: what each view remembers about its bottom dock (state, height, active tab) travels from a real dock host into the
/// settings, through a saved profile and back into the host. The remembered height is the person's wish: a small window that
/// has to clamp the dock never overwrites it, and the overlay is not a state of its own.
/// </summary>
[Collection("Localization")]
public sealed class BottomDockPersistenceTests
{
    [Fact]
    public void EachViewsRememberedStateTravelsThroughTheProfileBackIntoTheHost()
    {
        Show((window, host) =>
        {
            using TempDirectory profile = new();
            Config config = new() { DownloadPath = Path.Combine(profile.Path, "media") };

            // Nothing remembered yet: Downloads starts half, every other view on its rail.
            host.Limits = config.GetBottomDockLimits();
            host.ApplyState(config.GetBottomDockState(BottomDockViewKind.Downloads));
            Settle(window);
            Assert.Equal(DockMode.Pinned, host.Plan.Placement.Mode);
            Assert.Equal(280, host.Plan.Placement.Extent);

            host.SelectTab("media");
            host.SetWish(new DockWish(DockMode.Pinned, 328));
            Settle(window);
            config.SetBottomDockState(BottomDockViewKind.Downloads, host.CaptureState());

            host.ApplyState(config.GetBottomDockState(BottomDockViewKind.Archive));
            Settle(window);
            Assert.Equal(DockMode.Rail, host.Plan.Placement.Mode);
            config.SetBottomDockState(BottomDockViewKind.Archive, host.CaptureState());

            host.ToggleFull();
            Settle(window);
            Assert.True(host.Plan.IsFull);
            config.SetBottomDockState(BottomDockViewKind.Gallery, host.CaptureState());

            host.SetWish(new DockWish(DockMode.Hidden, 280));
            Settle(window);
            Assert.Equal(DockMode.Hidden, host.Plan.Placement.Mode);
            config.SetBottomDockState(BottomDockViewKind.Media, host.CaptureState());

            config.SaveConfig(profile.Path);
            Config loaded = Config.LoadConfig(profile.Path);
            Assert.Null(loaded.LoadWarning);
            Assert.Equal(new BottomDockViewState(DockMode.Pinned, 328, "media"), loaded.GetBottomDockState(BottomDockViewKind.Downloads));
            Assert.Equal(new BottomDockViewState(DockMode.Rail, 280, "media"), loaded.GetBottomDockState(BottomDockViewKind.Archive));
            Assert.Equal(new BottomDockViewState(DockMode.Full, 280, "media"), loaded.GetBottomDockState(BottomDockViewKind.Gallery));
            Assert.Equal(new BottomDockViewState(DockMode.Hidden, 280, "media"), loaded.GetBottomDockState(BottomDockViewKind.Media));

            // The next start hands the loaded state to the host and gets the same dock back, per view.
            host.Limits = loaded.GetBottomDockLimits();
            host.ApplyState(loaded.GetBottomDockState(BottomDockViewKind.Downloads));
            Settle(window);
            Assert.Equal((DockMode.Pinned, 328d, (string?)"media"), (host.Plan.Placement.Mode, host.Plan.Placement.Extent, host.ActiveTabId));
            host.ApplyState(loaded.GetBottomDockState(BottomDockViewKind.Archive));
            Settle(window);
            Assert.Equal(DockMode.Rail, host.Plan.Placement.Mode);
            host.ApplyState(loaded.GetBottomDockState(BottomDockViewKind.Gallery));
            Settle(window);
            Assert.True(host.Plan.IsFull);
            host.ApplyState(loaded.GetBottomDockState(BottomDockViewKind.Media));
            Settle(window);
            Assert.Equal(DockMode.Hidden, host.Plan.Placement.Mode);
        });
    }

    [Fact]
    public void ASmallWindowNeverOverwritesTheRememberedHeightAndTheOverlayIsNotAState()
    {
        Show((window, host) =>
        {
            using TempDirectory profile = new();
            Config config = new() { DownloadPath = Path.Combine(profile.Path, "media") };
            host.Limits = config.GetBottomDockLimits();
            host.SetWish(new DockWish(DockMode.Pinned, 420));
            host.Open();
            Settle(window);
            Assert.Equal(420, host.Plan.Placement.Extent);

            // 1280×400: the dock can only show 160, but the wish stays 420 and so does what is remembered.
            Resize(window, 1280, 400);
            Assert.Equal(160, host.Plan.Placement.Extent);
            config.SetBottomDockState(BottomDockViewKind.Downloads, host.CaptureState());
            Assert.Equal(420, config.GetBottomDockState(BottomDockViewKind.Downloads).Height);
            config.SaveConfig(profile.Path);
            Resize(window, 1440, 720);
            Config loaded = Config.LoadConfig(profile.Path);
            Assert.Equal(new BottomDockViewState(DockMode.Pinned, 420, "posts"), loaded.GetBottomDockState(BottomDockViewKind.Downloads));
            host.Limits = loaded.GetBottomDockLimits();
            host.ApplyState(loaded.GetBottomDockState(BottomDockViewKind.Downloads));
            Settle(window);
            Assert.Equal(420, host.Plan.Placement.Extent);

            // 800×600: the dock opens as an overlay. It rests on the rail and is remembered as the half the person asked for.
            Resize(window, 800, 600);
            Assert.Equal(DockMode.Rail, host.Plan.Placement.Mode);
            host.Open();
            Settle(window);
            Assert.True(host.Plan.IsOverlay);
            Assert.Equal(DockMode.AutoHide, host.Plan.Placement.Mode);
            config.SetBottomDockState(BottomDockViewKind.Downloads, host.CaptureState());
            Assert.Equal("Pinned", config.BottomDockViews["Downloads"].Mode);
            Assert.Equal(new BottomDockViewState(DockMode.Pinned, 420, "posts"), config.GetBottomDockState(BottomDockViewKind.Downloads));
            Resize(window, 1440, 720);
            Settle(window);
            Assert.Equal(DockMode.Pinned, host.Plan.Placement.Mode);
            Assert.Equal(420, host.Plan.Placement.Extent);
        });
    }

    [Fact]
    public void TheSavedLimitsAreWhatTheHostApplies()
    {
        Show((window, host) =>
        {
            using TempDirectory profile = new();
            Config config = new() { DownloadPath = Path.Combine(profile.Path, "media"), BottomDockDefaultHeight = 600, BottomDockMinHeight = 96, BottomDockMaxHeightPercent = 40 };
            config.SaveConfig(profile.Path);
            Config loaded = Config.LoadConfig(profile.Path);
            Assert.Equal(new BottomDockLimits(600, 96, 40), loaded.GetBottomDockLimits());

            host.Limits = loaded.GetBottomDockLimits();
            host.ApplyState(loaded.GetBottomDockState(BottomDockViewKind.Downloads));
            Settle(window);
            // 40 % of 720 is the ceiling; the wish of 600 does not fit under it.
            Assert.Equal(288, host.Plan.Placement.Extent);
            Assert.Equal(600, host.Wish.Extent);
            Assert.Equal(96, host.Limits.MinHeight);
            Assert.Equal(48, BottomDockPlan.RailSnapThreshold(host.Limits)); // below half of 96 the grip snaps onto the rail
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
