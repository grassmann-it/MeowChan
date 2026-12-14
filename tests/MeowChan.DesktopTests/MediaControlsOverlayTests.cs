using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaControlsOverlayTests
{
    [Theory]
    [InlineData(450)]
    [InlineData(690)]
    public void OverlayLeavesTheWholePictureSlotAndFixedBarsTakeSixtyFourDip(int width) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using RenderTargetBitmap bitmap = new(new PixelSize(800, 1200));
            ReaderMediaSidebar sidebar = new() { Focusable = true };
            MediaStageBar bar = sidebar.AttachStageBar("OverlayContract", sections: true);
            Window window = new() { Content = sidebar, Width = width, Height = 950, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                sidebar.Describe("#7", "portrait.png", "800 × 1200", true, savedBytes: 240_000, mediumKey: "portrait");
                sidebar.DescribeMediaHeader("#7");
                sidebar.SetImageVerification(true);
                sidebar.SetTags(["portrait", "test"], null);
                sidebar.SetSectionTagTarget(() => true, null);
                sidebar.ShowPicture(bitmap, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity, "portrait", bitmap.PixelSize);
                ContextGestures.Settle(window);

                MediaStageLayout stage = Assert.IsType<MediaStageLayout>(bar.Parent);
                MediaInfoSection tags = Assert.Single(stage.Sections.Sections, s => s.Kind == MediaInfoSectionKind.Tags);
                MediaInfoSection file = Assert.Single(stage.Sections.Sections, s => s.Kind == MediaInfoSectionKind.File);
                Assert.True(tags.Header.IsEffectivelyVisible && file.Header.IsEffectivelyVisible);
                Assert.True(sidebar.HeaderRow.IsVisualAncestorOf(sidebar.InfoToggle));
                Rect frame = Bounds(sidebar.Frame, sidebar);
                Rect barBounds = Bounds(bar, sidebar);
                Rect tagsBounds = Bounds(tags.Header, sidebar);
                Assert.True(stage.IsOverlay);
                Border footer = Assert.Single(stage.Children.OfType<Border>(), b => b.Classes.Contains("dock-controls-scrim"));
                Assert.True(footer.IsEffectivelyVisible && footer.Bounds.Contains(Bounds(bar, stage)));
                Color scrim = Assert.IsAssignableFrom<ISolidColorBrush>(footer.Background).Color;
                Assert.InRange(scrim.A, (byte)1, (byte)254);
                Assert.Equal(new Rect(sidebar.Bounds.Size), frame);
                Assert.Equal(36, barBounds.Height);
                Assert.Equal(28, tagsBounds.Height);
                Assert.Equal(tagsBounds.Bottom, barBounds.Top);
                Assert.Equal(tagsBounds.Top, Bounds(file.Header, sidebar).Top);
                Assert.True(tagsBounds.Right <= Bounds(file.Header, sidebar).Left);

                ContextGestures.Click(tags.Header);
                ContextGestures.Settle(window);
                Assert.True(tags.Expanded);
                Assert.Equal(frame, Bounds(sidebar.Frame, sidebar));
                Assert.Equal(barBounds, Bounds(bar, sidebar));
                Assert.Equal(tagsBounds, Bounds(tags.Header, sidebar));
                sidebar.Focus(NavigationMethod.Pointer);
                Assert.True(sidebar.IsFocused);
                window.MouseMove(new Point(width / 2, 400), RawInputModifiers.None);
                long deadline = Stopwatch.GetTimestamp() + 10 * Stopwatch.Frequency;
                sidebar.ObserveIdle(deadline);
                sidebar.ObserveIdle(deadline + Stopwatch.Frequency);
                Assert.Equal(1, bar.Opacity);

                ContextGestures.Click(file.Header);
                ContextGestures.Settle(window);
                Assert.Same(file, Assert.Single(stage.Sections.Sections, section => section.Expanded));
                sidebar.Focus(NavigationMethod.Pointer);
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Assert.False(stage.Sections.HasOpenDrawer);
                Assert.True(sidebar.IsKeyboardFocusWithin);

                sidebar.ToggleDetails();
                ContextGestures.Settle(window);
                Assert.True(sidebar.FactsFlyout.IsOpen);
                sidebar.ObserveIdle(deadline);
                sidebar.ObserveIdle(deadline + Stopwatch.Frequency);
                Assert.True(bar.IsHitTestVisible);
                sidebar.FactsFlyout.Hide();
                sidebar.Focus(NavigationMethod.Pointer);

                window.MouseMove(new Point(width / 2, 400), RawInputModifiers.None);
                sidebar.RevealBars();
                sidebar.ObserveIdle(deadline);
                sidebar.ObserveIdle(deadline + Stopwatch.Frequency);
                Assert.Equal(0, bar.Opacity);
                Assert.False(bar.IsHitTestVisible);
                Assert.False(stage.Sections.IsHitTestVisible);
                Assert.True(sidebar.HeaderRow.IsEffectivelyVisible);
                Assert.Equal(frame, Bounds(sidebar.Frame, sidebar));
                Assert.Equal(barBounds, Bounds(bar, sidebar));
                window.MouseMove(new Point(width / 2, 399), RawInputModifiers.None);
                ContextGestures.Settle(window);
                Assert.True(bar.IsHitTestVisible);
                Assert.Equal(frame, Bounds(sidebar.Frame, sidebar));

                sidebar.ConfigureInfo(ReaderMediaPreferences.Default with { MediaControlsHideMs = 0 });
                sidebar.ObserveIdle(deadline + 20 * Stopwatch.Frequency);
                Assert.True(bar.IsHitTestVisible);
                Assert.Equal(frame, Bounds(sidebar.Frame, sidebar));

                sidebar.ConfigureInfo(ReaderMediaPreferences.Default with { UseMediaControlsOverlay = false });
                ContextGestures.Settle(window);
                Assert.False(stage.IsOverlay);
                double header = Bounds(sidebar.HeaderRow, sidebar).Bottom;
                Assert.Equal(header, Bounds(sidebar.Frame, sidebar).Top, 0);
                Assert.Equal(64, sidebar.Bounds.Height - Bounds(sidebar.Frame, sidebar).Bottom, 0);
                Assert.Equal(36, bar.Bounds.Height);
                Assert.Equal(28, tags.Header.Bounds.Height);
            }
            finally
            {
                window.Close();
                sidebar.ReleasePicture();
            }
        });

    [Theory]
    [InlineData(1)]
    [InlineData(1500)]
    [InlineData(10000)]
    public void IdleRespectsTheExactDelayAndRestartsAfterAnInteraction(int delay)
    {
        static long At(int milliseconds) => Stopwatch.Frequency * milliseconds / 1000;
        var idle = new SidebarOverlayIdle(0);
        idle.Observe(At(delay - 1), delay, false, false, false, out bool hide, compact: true);
        Assert.False(hide);
        idle.Observe(At(delay), delay, false, false, false, out hide, compact: true);
        Assert.True(hide);

        var held = idle.Observe(At(delay + 100), delay, false, false, true, out hide, compact: true);
        Assert.False(hide);
        var released = held.Observe(At(delay + 200), delay, false, false, false, out hide, compact: true);
        Assert.False(hide);
        released.Observe(At(2 * delay + 199), delay, false, false, false, out hide, compact: true);
        Assert.False(hide);
        released.Observe(At(2 * delay + 200), delay, false, false, false, out hide, compact: true);
        Assert.True(hide);

        int exitDelay = Math.Min(400, delay);
        var leaving = new SidebarOverlayIdle(0, Leaving: true);
        leaving.Observe(At(exitDelay - 1), delay, false, false, false, out hide, compact: true);
        Assert.False(hide);
        leaving.Observe(At(exitDelay), delay, false, false, false, out hide, compact: true);
        Assert.True(hide);
    }

    [Fact]
    public void AZeroDelayKeepsTheControlsVisibleEvenAfterThePointerLeaves()
    {
        new SidebarOverlayIdle(0, Leaving: true).Observe(60 * Stopwatch.Frequency,
            Config.MediaControlsHideMsMinimum, false, false, false, out bool hide, compact: true);
        Assert.False(hide);
    }

    [Fact]
    public void SettingsDefaultForOldProfilesAndRoundTripAtBothLimits()
    {
        Config old = JsonSerializer.Deserialize<Config>("""{"MediaSidebarAutoHide":false}""")!;
        Assert.Equal("Overlay", old.MediaControls);
        Assert.Equal(1500, old.MediaControlsHideMs);
        foreach (var (stored, expected) in new[] { (-1, 0), (0, 0), (10000, 10000), (10001, 10000) })
        {
            Config config = new() { MediaControls = " fixed ", MediaControlsHideMs = stored };
            Config copy = new();
            copy.CopySettingsFieldsFrom(config);
            foreach (Config result in new[] { config.Clone(), copy, SettingsTransfer.CreatePortableSnapshot(config),
                JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(config))! })
            {
                Assert.Equal("Fixed", result.MediaControls);
                Assert.Equal(expected, result.MediaControlsHideMs);
                ReaderMediaPreferences preferences = ReaderMediaPreferences.From(result);
                Assert.False(preferences.UseMediaControlsOverlay);
                Assert.Equal(expected, preferences.MediaControlsHideMs);
            }
        }
    }

    private static Rect Bounds(Control child, Control root) => new(child.TranslatePoint(default, root)!.Value, child.Bounds.Size);
}
