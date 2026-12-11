using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Effects;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Gallery;
using MeowChan.Storage;
using SkiaSharp;

namespace MeowChan.DesktopTests;

/// <summary>
/// FX-07 verification: viewer ambient glow (opt-in Ambient mode; default Solid in 1.2.0),
/// intensity slider (0–100 %, default 40 %), light-theme damping (Light &amp; Sepia),
/// battery/power-saver/RDP/high-contrast fallback chain, 64×64 radial-faded Skia renderer,
/// isolated cache keys on the shared bounded LRU cache, video-poster-only rendering with
/// opaque LibVLC airspace, zero-cost off path, settings UI, and 12-language localization.
/// </summary>
[Collection("Gallery viewer construction")]
public sealed class ViewerAmbientGlowEffectsTests
{
    [Fact]
    public void ConfigAmbientModeDefaultsToSolidAndSurvivesCloneCopySaveAndPortableTransfer()
    {
        Config defaults = new();
        Assert.Equal(Config.ViewerBackdropModeSolid, defaults.ViewerBackdropMode);
        Assert.Equal(
            new[] { Config.ViewerBackdropModeSolid, Config.ViewerBackdropModeBlurredMedia, Config.ViewerBackdropModeAmbient },
            Config.ViewerBackdropModes);

        using TempDirectory directory = new();
        Config original = new()
        {
            DownloadPath = directory.Path,
            ViewerBackdropMode = " ambient ",
            ViewerBackdropIntensityPercent = 55,
            DisableEffectsOnBatteryOrRdp = false,
            ViewerBackdropCacheEntries = 96,
        };
        Assert.Equal(Config.ViewerBackdropModeAmbient, original.ViewerBackdropMode);

        Config edited = new();
        edited.CopySettingsFieldsFrom(original.Clone());
        Config saved = new();
        saved.CopyFrom(edited);
        saved.SaveConfig(directory.Path);

        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal(Config.ViewerBackdropModeAmbient, loaded.ViewerBackdropMode);
        Assert.Equal(55, loaded.ViewerBackdropIntensityPercent);
        Assert.False(loaded.DisableEffectsOnBatteryOrRdp);
        Assert.Equal(96, loaded.ViewerBackdropCacheEntries);

        Config transferred = JsonSerializer.Deserialize(
            SettingsTransfer.Export(loaded, "1.2.0").ToJsonString(),
            ConfigJsonContext.Default.Config)!;
        Assert.Equal(Config.ViewerBackdropModeAmbient, transferred.ViewerBackdropMode);
        Assert.Equal(55, transferred.ViewerBackdropIntensityPercent);
        Assert.False(transferred.DisableEffectsOnBatteryOrRdp);
        Assert.Equal(96, transferred.ViewerBackdropCacheEntries);
    }

    [Fact]
    public void AmbientPolicyAppliesIntensitySliderLightThemeDampingAndFallbackChain()
    {
        Assert.True(ViewerBackdropPolicy.IsEffectMode(Config.ViewerBackdropModeAmbient));
        Assert.True(ViewerBackdropPolicy.IsEffectMode(Config.ViewerBackdropModeBlurredMedia));
        Assert.False(ViewerBackdropPolicy.IsEffectMode(Config.ViewerBackdropModeSolid));

        ViewerBackdropSettings ambientDefault = new(Config.ViewerBackdropModeAmbient, 40, DisableOnBatteryOrRdp: true);
        Assert.True(ViewerBackdropPolicy.IsConfiguredEnabled(ambientDefault));
        Assert.True(ViewerBackdropPolicy.WantsBackdrop(ambientDefault, EffectsEnvironmentSnapshot.Normal));

        foreach (int percent in new[] { 10, 40, 100 })
        {
            ViewerBackdropSettings settings = new(Config.ViewerBackdropModeAmbient, percent, DisableOnBatteryOrRdp: true);
            ViewerBackdropDecision dark = ViewerBackdropPolicy.Evaluate(
                settings, EffectsEnvironmentSnapshot.Normal, isLightTheme: false, mediaEligible: true);
            ViewerBackdropDecision light = ViewerBackdropPolicy.Evaluate(
                settings, EffectsEnvironmentSnapshot.Normal, isLightTheme: true, mediaEligible: true);

            Assert.True(dark.Active);
            Assert.True(dark.IsAmbient);
            Assert.Equal(Config.ViewerBackdropModeAmbient, dark.Mode);
            Assert.False(dark.LightThemeDamped);
            Assert.Equal(0, dark.ScrimOpacity, 6);
            Assert.Equal((percent / 100.0) * ViewerBackdropPolicy.DarkAmbientOpacityScale, dark.BackdropOpacity, 6);

            Assert.True(light.Active);
            Assert.True(light.IsAmbient);
            Assert.Equal(Config.ViewerBackdropModeAmbient, light.Mode);
            Assert.True(light.LightThemeDamped);
            Assert.Equal(0, light.ScrimOpacity, 6);
            Assert.Equal((percent / 100.0) * ViewerBackdropPolicy.LightAmbientOpacityScale, light.BackdropOpacity, 6);

            Assert.True(light.BackdropOpacity > 0 && light.BackdropOpacity < dark.BackdropOpacity,
                $"Light theme ambient glow ({light.BackdropOpacity}) must be strictly damped below dark ({dark.BackdropOpacity}).");
        }

        // Zero intensity turns off ambient glow with zero work.
        ViewerBackdropSettings zero = new(Config.ViewerBackdropModeAmbient, 0, DisableOnBatteryOrRdp: false);
        Assert.False(ViewerBackdropPolicy.IsConfiguredEnabled(zero));
        Assert.Equal(ViewerBackdropSuppression.ZeroIntensity,
            ViewerBackdropPolicy.Evaluate(zero, EffectsEnvironmentSnapshot.Normal, isLightTheme: false, mediaEligible: true).Suppression);

        // High contrast always disables ambient glow regardless of battery/RDP switch.
        ViewerBackdropSettings allowBattery = new(Config.ViewerBackdropModeAmbient, 70, DisableOnBatteryOrRdp: false);
        Assert.Equal(ViewerBackdropSuppression.HighContrast,
            ViewerBackdropPolicy.Evaluate(allowBattery, new(false, false, false, HighContrast: true), isLightTheme: false, mediaEligible: true).Suppression);

        // Battery, power saver, and RDP obey DisableOnBatteryOrRdp.
        Assert.Equal(ViewerBackdropSuppression.BatteryOrPowerSaver,
            ViewerBackdropPolicy.Evaluate(ambientDefault, new(OnBattery: true, false, false, false), isLightTheme: false, mediaEligible: true).Suppression);
        Assert.Equal(ViewerBackdropSuppression.BatteryOrPowerSaver,
            ViewerBackdropPolicy.Evaluate(ambientDefault, new(false, PowerSaver: true, false, false), isLightTheme: false, mediaEligible: true).Suppression);
        Assert.Equal(ViewerBackdropSuppression.RemoteDesktop,
            ViewerBackdropPolicy.Evaluate(ambientDefault, new(false, false, RemoteSession: true, false), isLightTheme: false, mediaEligible: true).Suppression);
        Assert.True(ViewerBackdropPolicy.WantsBackdrop(allowBattery, new(OnBattery: true, PowerSaver: true, RemoteSession: true, HighContrast: false)));

        Assert.Equal(ViewerBackdropSuppression.MediaUnsupported,
            ViewerBackdropPolicy.Evaluate(ambientDefault, EffectsEnvironmentSnapshot.Normal, isLightTheme: false, mediaEligible: false).Suppression);
    }

    [Fact]
    public void AmbientGlowRendererProducesRadialFadedDirectionalGlowKeepsGraysNeutralAndTracksTransforms() => Run(() =>
    {
        byte[] twoTone = CreateTwoTonePng(256, 128, SKColors.Red, SKColors.Blue);
        using Bitmap? glow = ViewerAmbientGlowRenderer.RenderEncodedImage(twoTone);
        Assert.NotNull(glow);
        Assert.Equal(new PixelSize(ViewerAmbientGlowRenderer.GlowDimension, ViewerAmbientGlowRenderer.GlowDimension), glow.PixelSize);

        GalleryFramePixels pixels = GalleryFramePng.Capture(glow);
        // Directional color glow near left and right edges, blended in center.
        (byte leftB, _, byte leftR, byte leftA) = SampleBgra(pixels, 10, 32);
        (byte centerB, _, byte centerR, byte centerA) = SampleBgra(pixels, 32, 32);
        (byte rightB, _, byte rightR, byte rightA) = SampleBgra(pixels, 53, 32);
        Assert.True(leftA > 100 && leftR > leftB, $"Expected visible red-dominant left glow, got R={leftR}, B={leftB}, A={leftA}.");
        Assert.True(rightA > 100 && rightB > rightR, $"Expected visible blue-dominant right glow, got R={rightR}, B={rightB}, A={rightA}.");
        Assert.True(centerA > 220 && centerR > 40 && centerB > 40, $"Expected smooth blurred blend in center, got R={centerR}, B={centerB}, A={centerA}.");

        // Radial fade reaches exact 0 alpha on all outer border pixels and corners (no rectangular seam).
        foreach ((int x, int y) in new[] { (0, 0), (63, 0), (0, 63), (63, 63), (0, 32), (63, 32), (32, 0), (32, 63) })
        {
            (_, _, _, byte alpha) = SampleBgra(pixels, x, y);
            Assert.Equal(0, alpha);
        }

        // Neutral gray stays color-neutral under luminance-preserving saturation boost.
        byte[] neutralGray = CreateTwoTonePng(128, 128, new SKColor(128, 128, 128, 255), new SKColor(128, 128, 128, 255));
        using Bitmap? grayGlow = ViewerAmbientGlowRenderer.RenderEncodedImage(neutralGray);
        Assert.NotNull(grayGlow);
        GalleryFramePixels grayPixels = GalleryFramePng.Capture(grayGlow);
        (byte grayB, byte grayG, byte grayR, byte grayA) = SampleBgra(grayPixels, 32, 32);
        Assert.True(grayA > 220);
        Assert.InRange(Math.Abs(grayR - grayG), 0, 2);
        Assert.InRange(Math.Abs(grayG - grayB), 0, 2);

        // 90° clockwise rotation shifts red (left) to top and blue (right) to bottom.
        using Bitmap? rotated = ViewerAmbientGlowRenderer.RenderEncodedImage(twoTone, rotationDegrees: 90, flipped: false);
        Assert.NotNull(rotated);
        GalleryFramePixels rotatedPixels = GalleryFramePng.Capture(rotated);
        (byte topB, _, byte topR, byte topA) = SampleBgra(rotatedPixels, 32, 10);
        (byte bottomB, _, byte bottomR, byte bottomA) = SampleBgra(rotatedPixels, 32, 53);
        Assert.True(topA > 100 && topR > topB, $"Expected red-dominant top glow after 90° rotation, got R={topR}, B={topB}, A={topA}.");
        Assert.True(bottomA > 100 && bottomB > bottomR, $"Expected blue-dominant bottom glow after 90° rotation, got R={bottomR}, B={bottomB}, A={bottomA}.");

        // Horizontal flip swaps left and right glow colors.
        using Bitmap? flipped = ViewerAmbientGlowRenderer.RenderEncodedImage(twoTone, rotationDegrees: 0, flipped: true);
        Assert.NotNull(flipped);
        GalleryFramePixels flippedPixels = GalleryFramePng.Capture(flipped);
        (byte flipLeftB, _, byte flipLeftR, byte flipLeftA) = SampleBgra(flippedPixels, 10, 32);
        (byte flipRightB, _, byte flipRightR, byte flipRightA) = SampleBgra(flippedPixels, 53, 32);
        Assert.True(flipLeftA > 100 && flipLeftB > flipLeftR, $"Expected blue-dominant left glow after flip, got R={flipLeftR}, B={flipLeftB}, A={flipLeftA}.");
        Assert.True(flipRightA > 100 && flipRightR > flipRightB, $"Expected red-dominant right glow after flip, got R={flipRightR}, B={flipRightB}, A={flipRightA}.");

        // Empty or corrupt inputs fail safely with null.
        Assert.Null(ViewerAmbientGlowRenderer.RenderEncodedImage(Array.Empty<byte>()));
        Assert.Null(ViewerAmbientGlowRenderer.RenderEncodedImage([1, 2, 3, 4]));
    });

    [Fact]
    public void CacheKeysSeparateAmbientFromBlurredMediaAcrossOrientations()
    {
        using TempDirectory directory = new();
        GalleryEntry entry = ImageEntry(directory.Path, "key-check", SKColors.Magenta, SKColors.Cyan);

        string? blur0 = ViewerBlurredBackdropCache.KeyFor(entry.Asset, 0, false, Config.ViewerBackdropModeBlurredMedia);
        string? ambient0 = ViewerBlurredBackdropCache.KeyFor(entry.Asset, 0, false, Config.ViewerBackdropModeAmbient);
        string? ambient90 = ViewerBlurredBackdropCache.KeyFor(entry.Asset, 90, false, Config.ViewerBackdropModeAmbient);
        string? ambient90Flip = ViewerBlurredBackdropCache.KeyFor(entry.Asset, 90, true, Config.ViewerBackdropModeAmbient);

        Assert.NotNull(blur0);
        Assert.NotNull(ambient0);
        Assert.NotEqual(blur0, ambient0);
        Assert.StartsWith("ambient:", ambient0, StringComparison.Ordinal);
        Assert.NotEqual(ambient0, ambient90);
        Assert.NotEqual(ambient90, ambient90Flip);
    }

    [Fact]
    public void GalleryViewerAmbientGlowRendersBehindOpaqueImageScalesWithSliderAndDampsLiveInLightTheme() => Run(() =>
    {
        EffectsEnvironment.ProbeForTests = () => EffectsEnvironmentSnapshot.Normal;
        using TempDirectory directory = new();
        ViewerBlurredBackdropCache<Bitmap> cache = new(capacity: 8);
        int workStarts = 0;
        GalleryViewer viewer = new()
        {
            BackdropCacheForTests = cache,
            BlurredBackdropWorkStartedForTests = () => workStarts++
        };
        Window window = new()
        {
            Width = 1000,
            Height = 700,
            Content = viewer,
            RequestedThemeVariant = ThemeVariant.Dark,
            Classes = { "motion-off" }
        };
        try
        {
            window.Show();
            window.UpdateLayout();

            viewer.ConfigureViewerBackdrop(new ViewerBackdropSettings(
                Config.ViewerBackdropModeAmbient, 40, DisableOnBatteryOrRdp: true));

            GalleryEntry first = ImageEntry(directory.Path, "ambient-first", SKColors.OrangeRed, SKColors.RoyalBlue);
            GalleryEntry second = ImageEntry(directory.Path, "ambient-second", SKColors.MediumSeaGreen, SKColors.Goldenrod);

            BooruComponentDispatcher.Wait(viewer.ShowAsync(first, CancellationToken.None));
            BooruComponentDispatcher.Wait(viewer.PendingBlurredBackdropForTests);
            Dispatcher.UIThread.RunJobs();

            Grid viewport = ById<Grid>(viewer, "GalleryViewport");
            Grid backdrop = ByName<Grid>(viewer, "GalleryBlurredBackdrop");
            Image backdropImage = ByName<Image>(viewer, "GalleryBlurredBackdropImage");
            Border scrim = ByName<Border>(viewer, "GalleryBlurredBackdropScrim");
            Image foregroundImage = ById<Image>(viewer, "GalleryImage");

            Assert.True(backdrop.IsVisible);
            Assert.False(backdrop.IsHitTestVisible);
            Assert.Equal(Stretch.Fill, backdropImage.Stretch);
            Assert.False(scrim.IsVisible);
            Assert.Equal(0, scrim.Opacity, 6);
            Assert.True(viewer.CurrentBlurredBackdropDecision.IsAmbient);
            Assert.False(viewer.CurrentBlurredBackdropDecision.LightThemeDamped);
            Assert.Equal(0.40 * ViewerBackdropPolicy.DarkAmbientOpacityScale, backdrop.Opacity, 6);
            Bitmap shownAmbient = Assert.IsAssignableFrom<Bitmap>(backdropImage.Source);
            Assert.Equal(new PixelSize(64, 64), shownAmbient.PixelSize);
            Assert.True(viewport.Children.IndexOf(backdrop) < viewport.Children.IndexOf(foregroundImage),
                "Ambient glow must render behind the opaque foreground image.");
            Assert.Equal(Colors.Black, Assert.IsAssignableFrom<ISolidColorBrush>(viewport.Background).Color);
            Assert.Equal(1, workStarts);
            Assert.Equal(1, cache.Count);

            // Adjusting intensity slider updates opacity synchronously without rerendering the glow bitmap.
            viewer.ConfigureViewerBackdrop(new ViewerBackdropSettings(
                Config.ViewerBackdropModeAmbient, 80, DisableOnBatteryOrRdp: true));
            double darkOpacity80 = 0.80 * ViewerBackdropPolicy.DarkAmbientOpacityScale;
            Assert.Equal(darkOpacity80, backdrop.Opacity, 6);
            Assert.Equal(1, workStarts);

            // Switching to Light theme immediately damps ambient glow without rerendering.
            window.RequestedThemeVariant = ThemeVariant.Light;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(ThemeVariant.Light, viewer.ActualThemeVariant);
            double lightOpacity80 = 0.80 * ViewerBackdropPolicy.LightAmbientOpacityScale;
            Assert.Equal(lightOpacity80, backdrop.Opacity, 6);
            Assert.True(backdrop.Opacity < darkOpacity80);
            Assert.True(viewer.CurrentBlurredBackdropDecision.LightThemeDamped);
            Assert.Equal(1, workStarts);

            // Sepia inherits from Light and remains damped.
            window.RequestedThemeVariant = ThemePreference.SepiaVariant;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(lightOpacity80, backdrop.Opacity, 6);
            Assert.True(viewer.CurrentBlurredBackdropDecision.LightThemeDamped);

            // Returning to Dark theme restores full dark-theme ambient opacity.
            window.RequestedThemeVariant = ThemeVariant.Dark;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(darkOpacity80, backdrop.Opacity, 6);
            Assert.False(viewer.CurrentBlurredBackdropDecision.LightThemeDamped);

            // Switching between BlurredMedia and Ambient keeps distinct cache entries and presentations.
            viewer.ConfigureViewerBackdrop(new ViewerBackdropSettings(
                Config.ViewerBackdropModeBlurredMedia, 80, DisableOnBatteryOrRdp: true));
            BooruComponentDispatcher.Wait(viewer.PendingBlurredBackdropForTests);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, workStarts);
            Assert.Equal(2, cache.Count);
            Assert.Equal(Stretch.UniformToFill, backdropImage.Stretch);
            Assert.True(scrim.IsVisible);
            Assert.Equal(ViewerBackdropPolicy.DarkScrimOpacity, scrim.Opacity, 6);

            // Switching back to Ambient hits the shared bounded cache synchronously without new worker work.
            viewer.ConfigureViewerBackdrop(new ViewerBackdropSettings(
                Config.ViewerBackdropModeAmbient, 80, DisableOnBatteryOrRdp: true));
            Assert.Equal(2, workStarts);
            Assert.True(cache.Hits >= 1);
            Assert.Equal(Stretch.Fill, backdropImage.Stretch);
            Assert.False(scrim.IsVisible);

            // Navigating to a second image and back hits the ambient cache synchronously.
            BooruComponentDispatcher.Wait(viewer.ShowAsync(second, CancellationToken.None));
            BooruComponentDispatcher.Wait(viewer.PendingBlurredBackdropForTests);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(3, workStarts);

            long hitsBeforeReturn = cache.Hits;
            BooruComponentDispatcher.Wait(viewer.ShowAsync(first, CancellationToken.None));
            Assert.Equal(3, workStarts);
            Assert.True(cache.Hits > hitsBeforeReturn);
            Assert.True(backdrop.IsVisible);

            // Rotating and flipping generate transform-aligned ambient glows.
            Button rotate = ById<Button>(viewer.OverflowMenuContent, "gallery.rotate");
            rotate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BooruComponentDispatcher.Wait(viewer.PendingBlurredBackdropForTests);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(4, workStarts);

            ToggleButton flip = ById<ToggleButton>(viewer.OverflowMenuContent, "gallery.flip-horizontal");
            flip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BooruComponentDispatcher.Wait(viewer.PendingBlurredBackdropForTests);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(5, workStarts);

            // Setting intensity to 0 % hides ambient glow and clears the bitmap reference.
            viewer.ConfigureViewerBackdrop(new ViewerBackdropSettings(
                Config.ViewerBackdropModeAmbient, 0, DisableOnBatteryOrRdp: true));
            Assert.False(backdrop.IsVisible);
            Assert.Null(backdropImage.Source);
            Assert.Equal(ViewerBackdropSuppression.ZeroIntensity, viewer.CurrentBlurredBackdropDecision.Suppression);

            // Unsupported file-only media keeps ambient glow hidden.
            viewer.ConfigureViewerBackdrop(new ViewerBackdropSettings(
                Config.ViewerBackdropModeAmbient, 50, DisableOnBatteryOrRdp: true));
            GalleryEntry unsupported = Entry(directory.Path, "archive.bin", [1, 2, 3, 4]);
            BooruComponentDispatcher.Wait(viewer.ShowAsync(unsupported, CancellationToken.None));
            Assert.False(backdrop.IsVisible);
            Assert.Equal(ViewerBackdropSuppression.MediaUnsupported, viewer.CurrentBlurredBackdropDecision.Suppression);
        }
        finally
        {
            EffectsEnvironment.ProbeForTests = null;
            BooruComponentDispatcher.Wait(viewer.DisposeAsync().AsTask());
            window.Close();
            cache.Clear();
        }
    });

    [Fact]
    public void GalleryViewerAmbientGlowUsesVideoPosterOnlyKeepsVideoOpaqueAndRespectsFallbacks() => Run(() =>
    {
        EffectsEnvironmentSnapshot env = EffectsEnvironmentSnapshot.Normal;
        EffectsEnvironment.ProbeForTests = () => env;
        using TempDirectory directory = new();
        ViewerBlurredBackdropCache<Bitmap> cache = new(capacity: 4);
        byte[] posterPng = CreateTwoTonePng(160, 90, SKColors.DeepSkyBlue, SKColors.Coral);
        int posterCalls = 0;
        int workStarts = 0;
        GalleryViewer viewer = new()
        {
            BackdropCacheForTests = cache,
            BlurredBackdropWorkStartedForTests = () => workStarts++,
            LoadVideoBackdropPosterPngAsync = (entry, _) =>
            {
                posterCalls++;
                return Task.FromResult<byte[]?>(entry.Asset.RequestedFileName == "ambient-poster.webm" ? posterPng : null);
            }
        };
        try
        {
            // Ambient at 0 % intensity does zero poster reads and zero work.
            viewer.ConfigureViewerBackdrop(new ViewerBackdropSettings(
                Config.ViewerBackdropModeAmbient, 0, DisableOnBatteryOrRdp: true));
            GalleryEntry withPoster = Entry(directory.Path, "ambient-poster.webm", [0x1A, 0x45, 0xDF, 0xA3]);
            BooruComponentDispatcher.Wait(viewer.ShowAsync(withPoster, CancellationToken.None));
            BooruComponentDispatcher.Wait(viewer.PendingBlurredBackdropForTests);
            Assert.Equal(0, posterCalls);
            Assert.Equal(0, workStarts);

            // Enabling Ambient renders video ambient glow from the verified poster only.
            viewer.ConfigureViewerBackdrop(new ViewerBackdropSettings(
                Config.ViewerBackdropModeAmbient, 60, DisableOnBatteryOrRdp: true));
            BooruComponentDispatcher.Wait(viewer.PendingBlurredBackdropForTests);
            Dispatcher.UIThread.RunJobs();

            Grid viewport = ById<Grid>(viewer, "GalleryViewport");
            Grid backdrop = ByName<Grid>(viewer, "GalleryBlurredBackdrop");
            Image backdropImage = ByName<Image>(viewer, "GalleryBlurredBackdropImage");
            Border scrim = ByName<Border>(viewer, "GalleryBlurredBackdropScrim");

            Assert.Equal(1, posterCalls);
            Assert.True(backdrop.IsVisible);
            Assert.Equal(Stretch.Fill, backdropImage.Stretch);
            Assert.False(scrim.IsVisible);
            Bitmap shown = Assert.IsAssignableFrom<Bitmap>(backdropImage.Source);
            Assert.Equal(new PixelSize(64, 64), shown.PixelSize);
            // LibVLC Airspace invariant: video viewport matte stays opaque black.
            Assert.Equal(Colors.Black, Assert.IsAssignableFrom<ISolidColorBrush>(viewport.Background).Color);

            // Battery and RDP suppress ambient glow when DisableOnBatteryOrRdp is true.
            env = new(OnBattery: true, PowerSaver: false, RemoteSession: false, HighContrast: false);
            viewer.RefreshBlurredBackdropEnvironment();
            Assert.False(backdrop.IsVisible);
            Assert.Equal(ViewerBackdropSuppression.BatteryOrPowerSaver, viewer.CurrentBlurredBackdropDecision.Suppression);

            env = new(OnBattery: false, PowerSaver: false, RemoteSession: true, HighContrast: false);
            viewer.RefreshBlurredBackdropEnvironment();
            Assert.False(backdrop.IsVisible);
            Assert.Equal(ViewerBackdropSuppression.RemoteDesktop, viewer.CurrentBlurredBackdropDecision.Suppression);

            // Turning off the battery/RDP guard restores ambient glow from cache under RDP.
            viewer.ConfigureViewerBackdrop(new ViewerBackdropSettings(
                Config.ViewerBackdropModeAmbient, 60, DisableOnBatteryOrRdp: false));
            Assert.True(backdrop.IsVisible);
            Assert.Equal(1, posterCalls);
            Assert.Same(shown, backdropImage.Source);

            // High Contrast always suppresses ambient glow even with battery/RDP guard off.
            env = new(OnBattery: false, PowerSaver: false, RemoteSession: false, HighContrast: true);
            viewer.RefreshBlurredBackdropEnvironment();
            Assert.False(backdrop.IsVisible);
            Assert.Equal(ViewerBackdropSuppression.HighContrast, viewer.CurrentBlurredBackdropDecision.Suppression);

            // Missing poster keeps ambient glow cleanly hidden without errors.
            GalleryEntry noPoster = Entry(directory.Path, "ambient-no-poster.webm", [0x1A, 0x45, 0xDF, 0xA3, 0x80]);
            Assert.Equal(SavedMediaKind.Video, noPoster.Kind);
            BooruComponentDispatcher.Wait(viewer.ShowAsync(noPoster, CancellationToken.None));
            // This detached viewer does not admit a native player. Resume the backdrop on the current video.
            env = EffectsEnvironmentSnapshot.Normal;
            viewer.RefreshBlurredBackdropEnvironment();
            BooruComponentDispatcher.Wait(viewer.PendingBlurredBackdropForTests);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, posterCalls);
            Assert.False(backdrop.IsVisible);
            Assert.Null(backdropImage.Source);
        }
        finally
        {
            EffectsEnvironment.ProbeForTests = null;
            BooruComponentDispatcher.Wait(viewer.DisposeAsync().AsTask());
            cache.Clear();
        }
    });

    [Fact]
    public void SettingsEditorExposesAmbientOptionIntensitySliderSearchResetAndLocalization() => Run(() =>
    {
        using TempDirectory profile = new();
        new Config { WorkspaceMode = "Advanced", DownloadPath = profile.Path }.SaveConfig(profile.Path);
        Config config = Config.LoadConfig(profile.Path);

        using SettingsEditor editor = new(config);
        editor.IsAvailable = true;
        ById<SearchBox>(editor, "SettingsSearchBox").Debounce = TimeSpan.Zero;

        ComboBox modeInput = ById<ComboBox>(editor, "ViewerBackdropModeInput");
        Slider intensityInput = ById<Slider>(editor, "ViewerBackdropIntensityPercentInput");
        Button save = editor.FindControl<Button>("SaveSettingsButton")!;

        Assert.Equal(3, editor.ViewerBackdropModeChoices.Count);
        Assert.Equal(
            new[] { Config.ViewerBackdropModeSolid, Config.ViewerBackdropModeBlurredMedia, Config.ViewerBackdropModeAmbient },
            editor.ViewerBackdropModeChoices.Select(choice => choice.Value).ToArray());
        Assert.Equal(Config.ViewerBackdropModeSolid, Assert.IsType<SettingsChoice>(modeInput.SelectedItem).Value);

        // Search finds Ambient glow in English and German.
        Assert.NotNull(editor.ProbeSearchJump("ambient"));
        Assert.NotNull(editor.ProbeSearchJump("glühen"));

        // Selecting Ambient and adjusting intensity survives live language switch to German.
        modeInput.SelectedIndex = 2;
        intensityInput.Value = 65d;
        Assert.Equal(Config.ViewerBackdropModeAmbient, editor.SelectedViewerBackdropMode?.Value);

        Texts.SetLanguage("de");
        Assert.Equal("Ambient-Glühen", Assert.IsType<SettingsChoice>(modeInput.SelectedItem).Label);
        Assert.Equal("Intensität (Unschärfe/Ambient)", editor.ViewerBackdropIntensityPercentLabel);
        Assert.Equal(65d, intensityInput.Value);

        // Saving persists Ambient mode and intensity to disk.
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BooruComponentDispatcher.Wait(WaitForSaveAsync(editor));
        Assert.False(editor.HasError, editor.ErrorMessage);

        Config stored = Config.LoadConfig(profile.Path);
        Assert.Equal(Config.ViewerBackdropModeAmbient, stored.ViewerBackdropMode);
        Assert.Equal(65, stored.ViewerBackdropIntensityPercent);

        // Interface reset restores 1.2.0 default Solid and 40 %.
        editor.ResetDraft(SettingsEditor.SettingsResetScope.Interface);
        Assert.Equal(Config.ViewerBackdropModeSolid, Assert.IsType<SettingsChoice>(modeInput.SelectedItem).Value);
        Assert.Equal(40d, intensityInput.Value);
    });

    [Fact]
    public void AmbientLocalizationKeyExistsNonEmptyAndNonEnglishInAllTwelveLanguages()
    {
        Texts.Initialize();
        try
        {
            const string key = "settings.viewerBackdrop.ambient";
            Assert.True(BuiltInCatalog.English.TryGetValue(key, out string? english));
            Assert.True(BuiltInCatalog.German.TryGetValue(key, out string? german));
            Assert.Equal("Ambient glow", english);
            Assert.Equal("Ambient-Glühen", german);
            Assert.NotEqual(english, german);

            foreach (string code in new[] { "cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans" })
            {
                using Stream? stream = Texts.OpenBundledPack(code);
                Assert.NotNull(stream);
                using JsonDocument pack = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = false });
                JsonElement strings = pack.RootElement.GetProperty("strings");
                Assert.True(strings.TryGetProperty(key, out JsonElement element), $"Missing {key} in {code}.json");
                string? localized = element.GetString();
                Assert.False(string.IsNullOrWhiteSpace(localized), $"Empty {key} in {code}.json");
                Assert.NotEqual(english, localized);
            }
        }
        finally
        {
            Texts.SetLanguage("en");
        }
    }

    private static void Run(Action test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        try { test(); }
        finally { Texts.SetLanguage("en"); }
    });

    private static async Task<bool> WaitForSaveAsync(SettingsEditor editor)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        while (editor.IsBusy) await Task.Delay(1, timeout.Token);
        return true;
    }

    private static T ById<T>(Control root, string id) where T : Control =>
        Assert.Single(root.GetLogicalDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);

    private static T ByName<T>(Control root, string name) where T : Control =>
        Assert.Single(root.GetLogicalDescendants().OfType<T>(), control => control.Name == name);

    private static (byte Blue, byte Green, byte Red, byte Alpha) SampleBgra(GalleryFramePixels pixels, int x, int y)
    {
        int offset = y * pixels.RowBytes + x * 4;
        return (pixels.Bgra[offset], pixels.Bgra[offset + 1], pixels.Bgra[offset + 2], pixels.Bgra[offset + 3]);
    }

    private static byte[] CreateTwoTonePng(int width, int height, SKColor left, SKColor right)
    {
        using SKBitmap bitmap = new(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                bitmap.SetPixel(x, y, x < width / 2 ? left : right);
        using SKData png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    private static GalleryEntry ImageEntry(string directory, string name, SKColor left, SKColor right) =>
        Entry(directory, name + ".png", CreateTwoTonePng(128, 96, left, right));

    private static GalleryEntry Entry(string directory, string file, byte[] bytes)
    {
        string path = Path.Combine(directory, file);
        File.WriteAllBytes(path, bytes);
        MediaAssetReference asset = new(file, file, "original", file, path, bytes.Length,
            Convert.ToHexString(SHA256.HashData(bytes)), "", file, true);
        MediaAssetSnapshot snapshot = new(directory, MediaManifestStatus.Available, 1, "fixture", [asset]);
        return new(new(new("fixture", "gallery", "1"), directory, asset.AssetId), snapshot, asset, null, null, false, false);
    }
}
