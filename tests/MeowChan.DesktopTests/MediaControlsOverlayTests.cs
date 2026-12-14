using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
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
        foreach (string legacyJson in new[]
        {
            """{"MediaSidebarAutoHide":false}""",
            """{"PreferenceDefaultsRevision":2,"MediaSidebarAutoHide":false}""",
            """{"PreferenceDefaultsRevision":10,"MediaSidebarAutoHide":false}"""
        })
        {
            Config old = JsonSerializer.Deserialize<Config>(legacyJson)!;
            Assert.Equal(Config.CurrentPreferenceDefaultsRevision, old.PreferenceDefaultsRevision);
            Assert.Equal("Overlay", old.MediaControls);
            Assert.True(old.MediaSidebarAutoHide);
            Assert.Equal(1500, old.MediaControlsHideMs);
        }

        Config deliberateOff = JsonSerializer.Deserialize<Config>(
            $$"""{"PreferenceDefaultsRevision":{{Config.CurrentPreferenceDefaultsRevision}},"MediaSidebarAutoHide":false}""")!;
        Assert.False(deliberateOff.MediaSidebarAutoHide);
        SettingsImportResult importedOff = SettingsTransfer.TryImport(SettingsTransfer.Export(deliberateOff).ToJsonString());
        Assert.True(importedOff.IsSuccess);
        Assert.False(importedOff.Settings!.MediaSidebarAutoHide);

        foreach (var (stored, expected) in new[] { (-1, 0), (0, 0), (10000, 10000), (10001, 10000) })
        {
            Config config = new() { MediaControls = " fixed ", MediaSidebarAutoHide = false, MediaControlsHideMs = stored };
            Config copy = new();
            copy.CopySettingsFieldsFrom(config);
            foreach (Config result in new[] { config.Clone(), copy, SettingsTransfer.CreatePortableSnapshot(config),
                JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(config))! })
            {
                Assert.Equal("Fixed", result.MediaControls);
                Assert.False(result.MediaSidebarAutoHide);
                Assert.Equal(expected, result.MediaControlsHideMs);
                ReaderMediaPreferences preferences = ReaderMediaPreferences.From(result);
                Assert.False(preferences.UseMediaControlsOverlay);
                Assert.False(preferences.MediaSidebarAutoHide);
                Assert.Equal(expected, preferences.MediaControlsHideMs);
            }
        }
    }

    [Fact]
    public void AutoHideSwitchControlsCompactOverlayIdleAndLivesInCompactMoreMenu() =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using RenderTargetBitmap bitmap = new(new PixelSize(800, 1200));
            Config saved = new() { MediaSidebarAutoHide = false, MediaControls = Config.MediaControlsOverlay, MediaControlsHideMs = 1500 };
            ReaderMediaSidebar sidebar = new()
            {
                Focusable = true,
                SaveSidebarSetting = update => update(saved)
            };
            MediaStageBar bar = sidebar.AttachStageBar("OverlayAutoHideContract", sections: true);
            sidebar.ConfigureMediaDockMenu(
                () => new LayoutMenuModel("Layout", [new LayoutMenuRow(LayoutMenuRowKind.Choice, "dock-right", "Dock right") { Checked = true, Group = "dock" }]),
                _ => { },
                () => false);
            sidebar.ConfigureInfo(ReaderMediaPreferences.From(saved));
            Window window = new() { Content = sidebar, Width = 520, Height = 900, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                sidebar.Describe("#7", "portrait.png", "800 × 1200", true, savedBytes: 240_000, mediumKey: "portrait");
                sidebar.DescribeMediaHeader("#7");
                sidebar.ShowPicture(bitmap, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity, "portrait", bitmap.PixelSize);
                ContextGestures.Settle(window);

                // With Auto-hide disabled, overlay controls stay visible past the idle deadline.
                sidebar.Focus(NavigationMethod.Pointer);
                window.MouseMove(new Point(260, 400), RawInputModifiers.None);
                sidebar.RevealBars();
                long deadline = Stopwatch.GetTimestamp() + 10 * Stopwatch.Frequency;
                sidebar.ObserveIdle(deadline);
                sidebar.ObserveIdle(deadline + Stopwatch.Frequency);
                Assert.Equal(1, bar.Opacity);
                Assert.True(bar.IsHitTestVisible);
                Assert.Equal(1, sidebar.PopupHeader.Opacity);

                // Open the compact sidebar ⋯-menu and verify Auto-hide + Overlay entries.
                MenuFlyout menu = Assert.IsType<MenuFlyout>(sidebar.SettingsButton.Flyout);
                menu.ShowAt(sidebar.SettingsButton);
                ContextGestures.Settle(window);
                MenuItem[] items = menu.Items.OfType<MenuItem>().Where(item => item.IsVisible).ToArray();
                MenuItem autoHideItem = Assert.Single(items, item => AutomationProperties.GetAutomationId(item) == "ReaderMediaSidebarSettingsAutoHide");
                MenuItem overlayItem = Assert.Single(items, item => AutomationProperties.GetAutomationId(item) == "ReaderMediaSidebarMediaControls");
                Assert.True(autoHideItem.IsEnabled);
                Assert.False(autoHideItem.IsChecked);
                Assert.True(overlayItem.IsChecked);

                // Toggling Auto-hide on persists to Config and resumes idle hiding.
                autoHideItem.Command!.Execute(null);
                ContextGestures.Settle(window);
                Assert.True(saved.MediaSidebarAutoHide);
                Assert.False(menu.IsOpen);

                sidebar.Focus(NavigationMethod.Pointer);
                window.MouseMove(new Point(260, 400), RawInputModifiers.None);
                sidebar.RevealBars();
                long nextDeadline = deadline + 20 * Stopwatch.Frequency;
                sidebar.ObserveIdle(nextDeadline);
                sidebar.ObserveIdle(nextDeadline + Stopwatch.Frequency);
                Assert.Equal(0, bar.Opacity);
                Assert.False(bar.IsHitTestVisible);

                // Switching to Fixed disables Auto-hide in the ⋯-menu.
                menu.ShowAt(sidebar.SettingsButton);
                ContextGestures.Settle(window);
                Assert.True(autoHideItem.IsChecked);
                overlayItem.Command!.Execute(null);
                ContextGestures.Settle(window);
                Assert.Equal(Config.MediaControlsFixed, saved.MediaControls);

                menu.ShowAt(sidebar.SettingsButton);
                ContextGestures.Settle(window);
                Assert.False(overlayItem.IsChecked);
                Assert.False(autoHideItem.IsEnabled);
                menu.Hide();
            }
            finally
            {
                window.Close();
                sidebar.ReleasePicture();
            }
        });

    [Fact]
    public void SettingsExposesMediaControlsAutoHideAndDelayInUniformRowsWithReset() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage("en");
        try
        {
            Config config = new();
            using SettingsEditor editor = new(config) { IsAvailable = true };
            Window window = new() { Width = 1100, Height = 900, Content = editor, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                editor.SelectCategory("settings.reading-media");
                ContextGestures.Settle(window);

                Expander longPosts = editor.FindControl<Expander>("ReaderLongPostsSettings")!;
                Assert.False(longPosts.IsExpanded);

                ComboBox modeInput = editor.FindControl<ComboBox>("MediaControlsInput")!;
                ToggleSwitch autoHideInput = editor.FindControl<ToggleSwitch>("MediaSidebarAutoHideInput")!;
                NumericUpDown delayInput = editor.FindControl<NumericUpDown>("MediaControlsHideMsInput")!;

                // Directly visible under Reading & media, outside the collapsed expander.
                Assert.True(modeInput.IsEffectivelyVisible);
                Assert.True(autoHideInput.IsEffectivelyVisible);
                Assert.True(delayInput.IsEffectivelyVisible);
                Assert.DoesNotContain(longPosts, modeInput.GetLogicalAncestors());
                Assert.DoesNotContain(longPosts, autoHideInput.GetLogicalAncestors());
                Assert.DoesNotContain(longPosts, delayInput.GetLogicalAncestors());

                // 1.1 uniform row contract: label on the left, control on the right.
                foreach (Control input in new Control[] { modeInput, autoHideInput, delayInput })
                {
                    Border row = input.GetLogicalAncestors().OfType<Border>()
                        .First(border => border.Classes.Contains(SettingsRowFactory.DividerClass));
                    Control label = row.GetLogicalDescendants().OfType<StackPanel>()
                        .First(panel => panel.Classes.Contains(SettingsRowFactory.LabelClass));
                    Point labelPos = label.TranslatePoint(default, row)!.Value;
                    Point inputPos = input.TranslatePoint(default, row)!.Value;
                    Assert.True(labelPos.X < inputPos.X, $"{input.Name} must sit right of its label.");
                }

                Assert.Equal(Config.MediaControlsOverlay, editor.SelectedMediaControls?.Value);
                Assert.True(autoHideInput.IsChecked);
                Assert.True(autoHideInput.IsEnabled);
                Assert.True(delayInput.IsEnabled);
                Assert.Equal(0m, delayInput.Minimum);
                Assert.Equal(10000m, delayInput.Maximum);
                Assert.Equal(1500m, delayInput.Value);

                // Turning Auto-hide off marks modified, disables delay, and ↺ resets back to true.
                Button autoHideReset = FindReset(autoHideInput);
                Assert.False(autoHideReset.IsVisible);
                editor.MediaSidebarAutoHide = false;
                ContextGestures.Settle(window);
                Assert.True(autoHideReset.IsVisible);
                Assert.False(delayInput.IsEnabled);
                autoHideReset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ContextGestures.Settle(window);
                Assert.True(editor.MediaSidebarAutoHide);
                Assert.False(autoHideReset.IsVisible);
                Assert.True(delayInput.IsEnabled);

                // Changing delay shows ↺ and resets back to 1500 ms.
                Button delayReset = FindReset(delayInput);
                Assert.False(delayReset.IsVisible);
                editor.MediaControlsHideMs = 2500m;
                ContextGestures.Settle(window);
                Assert.True(delayReset.IsVisible);
                delayReset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ContextGestures.Settle(window);
                Assert.Equal(1500m, editor.MediaControlsHideMs);
                Assert.False(delayReset.IsVisible);

                // Switching to Fixed disables Auto-hide + delay, and ↺ restores Overlay.
                Button modeReset = FindReset(modeInput);
                Assert.False(modeReset.IsVisible);
                editor.SelectedMediaControls = editor.MediaControlsChoices.Single(c => c.Value == Config.MediaControlsFixed);
                ContextGestures.Settle(window);
                Assert.True(modeReset.IsVisible);
                Assert.False(autoHideInput.IsEnabled);
                Assert.False(delayInput.IsEnabled);
                modeReset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ContextGestures.Settle(window);
                Assert.Equal(Config.MediaControlsOverlay, editor.SelectedMediaControls?.Value);
                Assert.False(modeReset.IsVisible);
                Assert.True(autoHideInput.IsEnabled);
                Assert.True(delayInput.IsEnabled);
            }
            finally { window.Close(); }
        }
        finally { Texts.SetLanguage(previousLanguage); }

        static Button FindReset(Control input) =>
            Assert.Single(Assert.IsType<DockPanel>(input.Parent).Children.OfType<Border>()
                .Select(border => border.Child).OfType<Button>(),
                button => button.Name == "SettingModifiedResetButton");
    });

    [Fact]
    public void MediaControlsAndAutoHideKeysAreTranslatedAcrossAllTwelveLanguages()
    {
        string[] keys =
        [
            "settings.topic.mediaControls",
            "settings.mediaControls",
            "settings.mediaControls.hint",
            "settings.mediaControls.overlay",
            "settings.mediaControls.fixed",
            "command.media.sidebar.autohide",
            "settings.mediaControls.autoHide.hint",
            "settings.mediaControls.delay",
            "settings.mediaControls.delay.hint"
        ];
        string previous = Texts.Language;
        Texts.Initialize();
        try
        {
            List<string> checkedLanguages = ["en", "de"];
            foreach (string key in keys)
            {
                Assert.True(BuiltInCatalog.English.TryGetValue(key, out string? english), "Missing EN key: " + key);
                Assert.True(BuiltInCatalog.German.TryGetValue(key, out string? german), "Missing DE key: " + key);
                Assert.False(string.IsNullOrWhiteSpace(english), key);
                Assert.False(string.IsNullOrWhiteSpace(german), key);
                Assert.NotEqual(english, german);
            }

            foreach (string code in Texts.BundledPackCodes())
            {
                checkedLanguages.Add(code);
                Texts.SetLanguage(code);
                Assert.Empty(Texts.Warnings);
                foreach (string key in keys)
                {
                    string translated = Texts.T(key);
                    Assert.False(string.IsNullOrWhiteSpace(translated), code + "/" + key);
                    Assert.NotEqual(key, translated);
                    Assert.NotEqual(BuiltInCatalog.English[key], translated);
                }
            }

            Assert.Equal(12, checkedLanguages.Count);
        }
        finally { Texts.SetLanguage(previous); }
    }

    private static Rect Bounds(Control child, Control root) => new(child.TranslatePoint(default, root)!.Value, child.Bounds.Size);
}
