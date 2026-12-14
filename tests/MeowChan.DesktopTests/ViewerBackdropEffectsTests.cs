using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Effects;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Storage;
using SkiaSharp;

namespace MeowChan.DesktopTests;

/// <summary>
/// FX-05 verification: viewer blurred-medium backdrop (default Solid in 1.2.0), settings and bounds,
/// battery/power-saver/RDP/high-contrast fallback chain, Skia 64-px blur pipeline, leased LRU cache,
/// zero-cost off path, opaque viewer/video airspace, settings UI, and 12-language localization.
/// </summary>
[Collection("Gallery viewer construction")]
public sealed class ViewerBackdropEffectsTests
{
    private sealed class CountingDisposable : IDisposable
    {
        public int DisposeCount { get; private set; }
        public void Dispose() => DisposeCount++;
    }

    [Fact]
    public void ConfigDefaultsFollow120SpecAndSurviveCloneCopySaveAndPortableTransfer()
    {
        Config defaults = new();
        Assert.Equal(Config.ViewerBackdropModeSolid, defaults.ViewerBackdropMode);
        Assert.Equal(40, defaults.ViewerBackdropIntensityPercent);
        Assert.True(defaults.DisableEffectsOnBatteryOrRdp);
        Assert.Equal(64, defaults.ViewerBackdropCacheEntries);
        defaults.Validate();

        using TempDirectory directory = new();
        Config original = new()
        {
            DownloadPath = directory.Path,
            ViewerBackdropMode = " blurredmedia ",
            ViewerBackdropIntensityPercent = 75,
            DisableEffectsOnBatteryOrRdp = false,
            ViewerBackdropCacheEntries = 128,
        };
        Config edited = new();
        edited.CopySettingsFieldsFrom(original.Clone());
        Config saved = new();
        saved.CopyFrom(edited);
        saved.SaveConfig(directory.Path);

        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal(Config.ViewerBackdropModeBlurredMedia, loaded.ViewerBackdropMode);
        Assert.Equal(75, loaded.ViewerBackdropIntensityPercent);
        Assert.False(loaded.DisableEffectsOnBatteryOrRdp);
        Assert.Equal(128, loaded.ViewerBackdropCacheEntries);

        Config transferred = JsonSerializer.Deserialize(
            SettingsTransfer.Export(loaded, "1.2.0").ToJsonString(),
            ConfigJsonContext.Default.Config)!;
        Assert.Equal(Config.ViewerBackdropModeBlurredMedia, transferred.ViewerBackdropMode);
        Assert.Equal(75, transferred.ViewerBackdropIntensityPercent);
        Assert.False(transferred.DisableEffectsOnBatteryOrRdp);
        Assert.Equal(128, transferred.ViewerBackdropCacheEntries);
    }

    [Theory]
    [InlineData("{}", "Solid", 40, true, 64)]
    [InlineData("{\"ViewerBackdropMode\":null,\"ViewerBackdropIntensityPercent\":null,\"DisableEffectsOnBatteryOrRdp\":null,\"ViewerBackdropCacheEntries\":null}", "Solid", 40, true, 64)]
    [InlineData("{\"ViewerBackdropMode\":\"UnknownBackdrop\",\"ViewerBackdropIntensityPercent\":-15,\"DisableEffectsOnBatteryOrRdp\":\"bad\",\"ViewerBackdropCacheEntries\":-3}", "Solid", 0, true, 0)]
    [InlineData("{\"ViewerBackdropMode\":\" blurredmedia \",\"ViewerBackdropIntensityPercent\":250,\"DisableEffectsOnBatteryOrRdp\":false,\"ViewerBackdropCacheEntries\":9999}", "BlurredMedia", 100, false, 512)]
    [InlineData("{\"ViewerBackdropMode\":\" ambient \",\"ViewerBackdropIntensityPercent\":65,\"DisableEffectsOnBatteryOrRdp\":true,\"ViewerBackdropCacheEntries\":128}", "Ambient", 65, true, 128)]
    [InlineData("{\"ViewerBackdropMode\":42,\"ViewerBackdropIntensityPercent\":\"nope\",\"ViewerBackdropCacheEntries\":\"nope\"}", "Solid", 40, true, 64)]
    public void ConfigJsonRepairsAndClampsMalformedFx05Values(
        string json, string expectedMode, int expectedIntensity, bool expectedBatteryGuard, int expectedCache)
    {
        Config parsed = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.Config)!;
        Assert.Equal(expectedMode, parsed.ViewerBackdropMode);
        Assert.Equal(expectedIntensity, parsed.ViewerBackdropIntensityPercent);
        Assert.Equal(expectedBatteryGuard, parsed.DisableEffectsOnBatteryOrRdp);
        Assert.Equal(expectedCache, parsed.ViewerBackdropCacheEntries);
    }

    [Fact]
    public void ConfigValidateEnforcesIntensityAndCacheBounds()
    {
        foreach (int validIntensity in new[] { Config.ViewerBackdropIntensityPercentMinimum, Config.ViewerBackdropIntensityPercentMaximum })
        {
            Config candidate = new() { ViewerBackdropIntensityPercent = validIntensity };
            candidate.Validate();
        }
        foreach (int invalidIntensity in new[] { Config.ViewerBackdropIntensityPercentMinimum - 1, Config.ViewerBackdropIntensityPercentMaximum + 1 })
        {
            Config candidate = new() { ViewerBackdropIntensityPercent = invalidIntensity };
            Assert.Throws<ArgumentOutOfRangeException>(() => candidate.Validate());
        }

        foreach (int validCache in new[] { Config.ViewerBackdropCacheEntriesMinimum, Config.ViewerBackdropCacheEntriesMaximum })
        {
            Config candidate = new() { ViewerBackdropCacheEntries = validCache };
            candidate.Validate();
        }
        foreach (int invalidCache in new[] { Config.ViewerBackdropCacheEntriesMinimum - 1, Config.ViewerBackdropCacheEntriesMaximum + 1 })
        {
            Config candidate = new() { ViewerBackdropCacheEntries = invalidCache };
            Assert.Throws<ArgumentOutOfRangeException>(() => candidate.Validate());
        }
    }

    [Fact]
    public void PolicyEvaluatesFallbackChainForSolidZeroIntensityHighContrastBatteryRdpAndThemes()
    {
        ViewerBackdropDecision solid = ViewerBackdropPolicy.Evaluate(
            ViewerBackdropSettings.Default, EffectsEnvironmentSnapshot.Normal, isLightTheme: false, mediaEligible: true);
        Assert.False(solid.Active);
        Assert.Equal(ViewerBackdropSuppression.ModeSolid, solid.Suppression);
        Assert.False(ViewerBackdropPolicy.IsConfiguredEnabled(ViewerBackdropSettings.Default));

        ViewerBackdropSettings blurred40 = new(Config.ViewerBackdropModeBlurredMedia, 40, DisableOnBatteryOrRdp: true);
        Assert.True(ViewerBackdropPolicy.IsConfiguredEnabled(blurred40));
        ViewerBackdropDecision darkActive = ViewerBackdropPolicy.Evaluate(
            blurred40, EffectsEnvironmentSnapshot.Normal, isLightTheme: false, mediaEligible: true);
        Assert.True(darkActive.Active);
        Assert.Equal(0.4, darkActive.BackdropOpacity, 6);
        Assert.Equal(ViewerBackdropPolicy.DarkScrimOpacity, darkActive.ScrimOpacity, 6);
        Assert.Equal(ViewerBackdropSuppression.None, darkActive.Suppression);

        ViewerBackdropSettings blurred100 = new(Config.ViewerBackdropModeBlurredMedia, 100, DisableOnBatteryOrRdp: true);
        ViewerBackdropDecision lightActive = ViewerBackdropPolicy.Evaluate(
            blurred100, EffectsEnvironmentSnapshot.Normal, isLightTheme: true, mediaEligible: true);
        Assert.True(lightActive.Active);
        Assert.Equal(1.0, lightActive.BackdropOpacity, 6);
        Assert.Equal(ViewerBackdropPolicy.LightScrimOpacity, lightActive.ScrimOpacity, 6);

        ViewerBackdropSettings blurredZero = new(Config.ViewerBackdropModeBlurredMedia, 0, DisableOnBatteryOrRdp: false);
        Assert.False(ViewerBackdropPolicy.IsConfiguredEnabled(blurredZero));
        Assert.Equal(ViewerBackdropSuppression.ZeroIntensity,
            ViewerBackdropPolicy.Evaluate(blurredZero, EffectsEnvironmentSnapshot.Normal, isLightTheme: false, mediaEligible: true).Suppression);

        // High contrast always suppresses effects, even when the battery/RDP toggle is off.
        ViewerBackdropSettings allowBattery = new(Config.ViewerBackdropModeBlurredMedia, 60, DisableOnBatteryOrRdp: false);
        Assert.Equal(ViewerBackdropSuppression.HighContrast,
            ViewerBackdropPolicy.Evaluate(allowBattery, new(false, false, false, HighContrast: true), isLightTheme: false, mediaEligible: true).Suppression);

        // Battery, power saver, and remote desktop obey DisableOnBatteryOrRdp.
        Assert.Equal(ViewerBackdropSuppression.BatteryOrPowerSaver,
            ViewerBackdropPolicy.Evaluate(blurred40, new(OnBattery: true, false, false, false), isLightTheme: false, mediaEligible: true).Suppression);
        Assert.Equal(ViewerBackdropSuppression.BatteryOrPowerSaver,
            ViewerBackdropPolicy.Evaluate(blurred40, new(false, PowerSaver: true, false, false), isLightTheme: false, mediaEligible: true).Suppression);
        Assert.Equal(ViewerBackdropSuppression.RemoteDesktop,
            ViewerBackdropPolicy.Evaluate(blurred40, new(false, false, RemoteSession: true, false), isLightTheme: false, mediaEligible: true).Suppression);

        Assert.True(ViewerBackdropPolicy.WantsBackdrop(allowBattery, new(OnBattery: true, PowerSaver: true, RemoteSession: true, HighContrast: false)));

        Assert.Equal(ViewerBackdropSuppression.MediaUnsupported,
            ViewerBackdropPolicy.Evaluate(blurred40, EffectsEnvironmentSnapshot.Normal, isLightTheme: false, mediaEligible: false).Suppression);
    }

    [Fact]
    public void LinuxEnvironmentProbesDetectBatteryMainsAndRemoteSessions()
    {
        using TempDirectory root = new();
        Assert.False(EffectsEnvironment.ReadLinuxOnBattery(Path.Combine(root.Path, "missing")));
        Assert.False(EffectsEnvironment.ReadLinuxOnBattery(root.Path));

        string bat = Path.Combine(root.Path, "BAT0");
        Directory.CreateDirectory(bat);
        File.WriteAllText(Path.Combine(bat, "type"), "Battery\n");
        File.WriteAllText(Path.Combine(bat, "status"), "Discharging\n");
        Assert.True(EffectsEnvironment.ReadLinuxOnBattery(root.Path));

        string ac = Path.Combine(root.Path, "AC0");
        Directory.CreateDirectory(ac);
        File.WriteAllText(Path.Combine(ac, "type"), "Mains\n");
        File.WriteAllText(Path.Combine(ac, "online"), "1\n");
        Assert.False(EffectsEnvironment.ReadLinuxOnBattery(root.Path));

        File.WriteAllText(Path.Combine(ac, "online"), "0\n");
        Assert.True(EffectsEnvironment.ReadLinuxOnBattery(root.Path));

        string usb = Path.Combine(root.Path, "USB0");
        Directory.CreateDirectory(usb);
        File.WriteAllText(Path.Combine(usb, "type"), "USB\n");
        File.WriteAllText(Path.Combine(usb, "online"), "1\n");
        Assert.False(EffectsEnvironment.ReadLinuxOnBattery(root.Path));

        File.WriteAllText(Path.Combine(usb, "online"), "0\n");
        File.WriteAllText(Path.Combine(bat, "status"), "Charging\n");
        Assert.False(EffectsEnvironment.ReadLinuxOnBattery(root.Path));

        Assert.True(EffectsEnvironment.ReadLinuxRemoteSession(key => key == "XRDP_SESSION" ? "1" : null));
        Assert.True(EffectsEnvironment.ReadLinuxRemoteSession(key => key == "X2GO_SESSION" ? "session-1" : null));
        Assert.False(EffectsEnvironment.ReadLinuxRemoteSession(_ => null));
        Assert.False(EffectsEnvironment.ReadLinuxRemoteSession(_ => "   "));
    }

    [Fact]
    public void BlurRendererDownscalesToAtMost64PxBlursAndFollowsRotationAndFlip() => Run(() =>
    {
        Assert.Equal(new PixelSize(64, 32), ViewerBlurredBackdropRenderer.TargetSize(new PixelSize(4000, 2000)));
        Assert.Equal(new PixelSize(16, 64), ViewerBlurredBackdropRenderer.TargetSize(new PixelSize(1000, 4000)));
        Assert.Equal(new PixelSize(48, 32), ViewerBlurredBackdropRenderer.TargetSize(new PixelSize(48, 32)));
        Assert.Equal(new PixelSize(1, 1), ViewerBlurredBackdropRenderer.TargetSize(new PixelSize(0, 0)));

        byte[] png = CreateTwoTonePng(256, 128, SKColors.Red, SKColors.Blue);
        using Bitmap? fromEncoded = ViewerBlurredBackdropRenderer.BlurEncodedImage(png);
        Assert.NotNull(fromEncoded);
        Assert.Equal(new PixelSize(64, 32), fromEncoded.PixelSize);

        GalleryFramePixels encodedPixels = GalleryFramePng.Capture(fromEncoded);
        (byte leftB, byte leftR) = SampleBR(encodedPixels, 2, 16);
        (byte seamB, byte seamR) = SampleBR(encodedPixels, 32, 16);
        (byte rightB, byte rightR) = SampleBR(encodedPixels, 61, 16);
        Assert.True(leftR > leftB, $"Expected red-dominant left edge, got R={leftR}, B={leftB}.");
        Assert.True(rightB > rightR, $"Expected blue-dominant right edge, got R={rightR}, B={rightB}.");
        Assert.True(seamR > 40 && seamB > 40, $"Expected blurred blend at center seam, got R={seamR}, B={seamB}.");

        using Bitmap? rotated = ViewerBlurredBackdropRenderer.BlurEncodedImage(png, rotationDegrees: 90, flipped: false);
        Assert.NotNull(rotated);
        Assert.Equal(new PixelSize(32, 64), rotated.PixelSize);

        using Bitmap? flipped = ViewerBlurredBackdropRenderer.BlurEncodedImage(png, rotationDegrees: 0, flipped: true);
        Assert.NotNull(flipped);
        Assert.Equal(new PixelSize(64, 32), flipped.PixelSize);
        GalleryFramePixels flippedPixels = GalleryFramePng.Capture(flipped);
        (byte flippedLeftB, byte flippedLeftR) = SampleBR(flippedPixels, 2, 16);
        Assert.True(flippedLeftB > flippedLeftR, $"Expected blue-dominant left edge after flip, got R={flippedLeftR}, B={flippedLeftB}.");

        Assert.Null(ViewerBlurredBackdropRenderer.BlurEncodedImage(Array.Empty<byte>()));
        Assert.Null(ViewerBlurredBackdropRenderer.BlurEncodedImage([1, 2, 3, 4]));
    });

    [Fact]
    [SuppressMessage("Reliability", "CA2000", Justification = "The cache owns the fake bitmaps and the disposal assertions verify the release of their leases.")]
    public void BackdropCacheEnforcesLruEvictionDeferredLeaseDisposalAndZeroCapacity()
    {
        ViewerBlurredBackdropCache<CountingDisposable> cache = new(capacity: 2);
        CountingDisposable a = new();
        CountingDisposable b = new();
        CountingDisposable c = new();
        CountingDisposable d = new();

        Assert.Null(cache.TryAcquire("missing"));
        Assert.Equal(1, cache.Misses);

        Assert.Same(a, cache.Add("a", a));
        Assert.Same(b, cache.Add("b", b));
        Assert.Equal(2, cache.Count);

        // Keep "a" leased while evicting it; disposal must wait until its lease is released.
        cache.Release(b);
        Assert.Same(c, cache.Add("c", c));
        Assert.Equal(2, cache.Count);
        Assert.False(cache.Contains("a"));
        Assert.Equal(0, a.DisposeCount);

        // Touching "b" moves it ahead of "c", so adding "d" evicts "c" (once released) rather than "b".
        CountingDisposable? hitB = cache.TryAcquire("b");
        Assert.Same(b, hitB);
        Assert.Equal(1, cache.Hits);
        cache.Release(hitB);
        cache.Release(c);

        Assert.Same(d, cache.Add("d", d));
        Assert.True(cache.Contains("b"));
        Assert.False(cache.Contains("c"));
        Assert.Equal(1, c.DisposeCount);

        // Releasing evicted "a" now disposes it.
        cache.Release(a);
        Assert.Equal(1, a.DisposeCount);

        // Duplicate key race returns the existing instance and disposes the redundant one immediately.
        CountingDisposable duplicate = new();
        CountingDisposable? leasedD = cache.Add("d", duplicate);
        Assert.Same(d, leasedD);
        Assert.Equal(1, duplicate.DisposeCount);
        cache.Release(leasedD);

        // Lowering capacity to 1 trims unleased entries immediately; leased "d" waits for its release.
        cache.Capacity = 1;
        Assert.Equal(1, cache.Count);
        Assert.Equal(1, b.DisposeCount);
        cache.Release(d);
        cache.Clear();
        Assert.Equal(0, cache.Count);
        Assert.Equal(1, d.DisposeCount);

        // Capacity 0 disables caching and disposes immediately upon release.
        cache.Capacity = 0;
        CountingDisposable uncached = new();
        Assert.Same(uncached, cache.Add("uncached", uncached));
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, uncached.DisposeCount);
        cache.Release(uncached);
        Assert.Equal(1, uncached.DisposeCount);
    }

    [Fact]
    public void GalleryViewerDefaultSolidDoesZeroBackdropWorkAndPreservesGalleryBackgroundPicker() => Run(() =>
    {
        using TempDirectory directory = new();
        ViewerBlurredBackdropCache<Bitmap> cache = new(capacity: 8);
        int workStarts = 0;
        int posterCalls = 0;
        GalleryViewer viewer = new()
        {
            BackdropCacheForTests = cache,
            BlurredBackdropWorkStartedForTests = () => workStarts++,
            LoadVideoBackdropPosterPngAsync = (_, _) =>
            {
                posterCalls++;
                return Task.FromResult<byte[]?>(CreateTwoTonePng(64, 64, SKColors.Orange, SKColors.Purple));
            }
        };
        try
        {
            GalleryEntry picture = ImageEntry(directory.Path, "solid-picture", SKColors.Red, SKColors.Blue);
            BooruComponentDispatcher.Wait(viewer.ShowAsync(picture, CancellationToken.None));
            BooruComponentDispatcher.Wait(viewer.PendingBlurredBackdropForTests);

            // Solid allocates no host, image or scrim at all.
            Assert.Empty(viewer.GetLogicalDescendants().OfType<Grid>().Where(control => control.Name == "GalleryBlurredBackdrop"));
            Assert.Empty(viewer.GetLogicalDescendants().OfType<Image>().Where(control => control.Name == "GalleryBlurredBackdropImage"));
            Assert.Empty(viewer.GetLogicalDescendants().OfType<Border>().Where(control => control.Name == "GalleryBlurredBackdropScrim"));
            Assert.Equal(0, workStarts);
            Assert.Equal(0, cache.Count);
            Assert.Equal(0, cache.Hits);
            Assert.Equal(0, cache.Misses);
            Assert.Equal(ViewerBackdropSuppression.ModeSolid, viewer.CurrentBlurredBackdropDecision.Suppression);

            CascadingMenu picker = ById<CascadingMenu>(viewer.OverflowMenuContent, "gallery.background");
            Assert.Equal(new[] { "Black", "Theme", "White", "Checkerboard" }, picker.ChoiceLabels);

            GalleryEntry video = Entry(directory.Path, "solid-video.webm", []);
            BooruComponentDispatcher.Wait(viewer.ShowAsync(video, CancellationToken.None));
            BooruComponentDispatcher.Wait(viewer.PendingBlurredBackdropForTests);
            Assert.Empty(viewer.GetLogicalDescendants().OfType<Grid>().Where(control => control.Name == "GalleryBlurredBackdrop"));
            Assert.Equal(0, workStarts);
            Assert.Equal(0, posterCalls);
        }
        finally
        {
            BooruComponentDispatcher.Wait(viewer.DisposeAsync().AsTask());
            cache.Clear();
        }
    });

    [Fact]
    public void GalleryViewerWarmBackdropCacheDoesNotBypassRevokedMediaRelease() => Run(() =>
    {
        EffectsEnvironment.ProbeForTests = () => EffectsEnvironmentSnapshot.Normal;
        using TempDirectory directory = new();
        ViewerBlurredBackdropCache<Bitmap> cache = new(capacity: 8);
        bool released = true;
        GalleryViewer viewer = new()
        {
            BackdropCacheForTests = cache,
            AllowsMedia = _ => released
        };
        try
        {
            viewer.ConfigureViewerBackdrop(new ViewerBackdropSettings(
                Config.ViewerBackdropModeBlurredMedia, 60, DisableOnBatteryOrRdp: true));
            GalleryEntry picture = ImageEntry(directory.Path, "revoked", SKColors.Crimson, SKColors.Navy);
            BooruComponentDispatcher.Wait(viewer.ShowAsync(picture, CancellationToken.None));
            BooruComponentDispatcher.Wait(viewer.PendingBlurredBackdropForTests);
            Dispatcher.UIThread.RunJobs();

            // Warm the cache for all four orientations while the release is intact.
            Button rotate = ById<Button>(viewer.OverflowMenuContent, "gallery.rotate");
            for (int turn = 0; turn < 3; turn++)
            {
                rotate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                BooruComponentDispatcher.Wait(viewer.PendingBlurredBackdropForTests);
                Dispatcher.UIThread.RunJobs();
            }
            Grid backdrop = ByName<Grid>(viewer, "GalleryBlurredBackdrop");
            Image backdropImage = ByName<Image>(viewer, "GalleryBlurredBackdropImage");
            Assert.True(backdrop.IsVisible);
            long hitsBefore = cache.Hits;

            released = false;
            rotate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); // back to the warm 0-degree entry
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(hitsBefore, cache.Hits);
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
    public void GalleryViewerBlurredBackdropRendersBehindOpaqueImageCachesSwitchesAndTracksTransforms() => Run(() =>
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
        try
        {
            viewer.ConfigureViewerBackdrop(new ViewerBackdropSettings(
                Config.ViewerBackdropModeBlurredMedia, 60, DisableOnBatteryOrRdp: true));

            GalleryEntry first = ImageEntry(directory.Path, "first", SKColors.Crimson, SKColors.Navy);
            GalleryEntry second = ImageEntry(directory.Path, "second", SKColors.ForestGreen, SKColors.Gold);

            BooruComponentDispatcher.Wait(viewer.ShowAsync(first, CancellationToken.None));
            BooruComponentDispatcher.Wait(viewer.PendingBlurredBackdropForTests);
            Dispatcher.UIThread.RunJobs();

            Grid viewport = ById<Grid>(viewer, "GalleryViewport");
            Grid backdrop = ByName<Grid>(viewer, "GalleryBlurredBackdrop");
            Image backdropImage = ByName<Image>(viewer, "GalleryBlurredBackdropImage");
            Image foregroundImage = ById<Image>(viewer, "GalleryImage");

            Assert.True(backdrop.IsVisible);
            Assert.False(backdrop.IsHitTestVisible);
            Assert.Equal(0.6, backdrop.Opacity, 6);
            Bitmap shownBackdrop = Assert.IsAssignableFrom<Bitmap>(backdropImage.Source);
            Assert.True(Math.Max(shownBackdrop.PixelSize.Width, shownBackdrop.PixelSize.Height) <= ViewerBlurredBackdropRenderer.MaximumDimension);
            Assert.True(viewport.Children.IndexOf(backdrop) < viewport.Children.IndexOf(foregroundImage),
                "Blurred backdrop must render behind the opaque foreground image.");
            Assert.Equal(Colors.Black, Assert.IsAssignableFrom<ISolidColorBrush>(viewport.Background).Color);
            Assert.Equal(1, workStarts);
            Assert.Equal(1, cache.Count);

            BooruComponentDispatcher.Wait(viewer.ShowAsync(second, CancellationToken.None));
            BooruComponentDispatcher.Wait(viewer.PendingBlurredBackdropForTests);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, workStarts);
            Assert.Equal(2, cache.Count);

            // Returning to the first image hits the LRU cache synchronously without starting blur work.
            BooruComponentDispatcher.Wait(viewer.ShowAsync(first, CancellationToken.None));
            Assert.Equal(2, workStarts);
            Assert.True(cache.Hits >= 1);
            Assert.True(backdrop.IsVisible);
            Assert.NotNull(backdropImage.Source);

            // Rotating generates a rotation-keyed blurred backdrop aligned with the transformed image.
            Button rotate = ById<Button>(viewer.OverflowMenuContent, "gallery.rotate");
            rotate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BooruComponentDispatcher.Wait(viewer.PendingBlurredBackdropForTests);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(3, workStarts);
            Assert.True(backdrop.IsVisible);

            // Switching back to Solid immediately hides the layer and clears its source.
            viewer.ConfigureViewerBackdrop(ViewerBackdropSettings.Default);
            Assert.False(backdrop.IsVisible);
            Assert.Null(backdropImage.Source);
            Assert.Equal(ViewerBackdropSuppression.ModeSolid, viewer.CurrentBlurredBackdropDecision.Suppression);

            // Re-enabling on an unsupported file-only entry keeps the backdrop hidden.
            viewer.ConfigureViewerBackdrop(new ViewerBackdropSettings(
                Config.ViewerBackdropModeBlurredMedia, 50, DisableOnBatteryOrRdp: true));
            GalleryEntry unsupported = Entry(directory.Path, "archive.bin", [1, 2, 3, 4]);
            BooruComponentDispatcher.Wait(viewer.ShowAsync(unsupported, CancellationToken.None));
            Assert.False(backdrop.IsVisible);
            Assert.Equal(ViewerBackdropSuppression.MediaUnsupported, viewer.CurrentBlurredBackdropDecision.Suppression);
        }
        finally
        {
            EffectsEnvironment.ProbeForTests = null;
            BooruComponentDispatcher.Wait(viewer.DisposeAsync().AsTask());
            cache.Clear();
        }
    });

    [Fact]
    public void GalleryViewerBlurredBackdropUsesVideoPosterAndKeepsVideoViewportOpaque() => Run(() =>
    {
        EffectsEnvironment.ProbeForTests = () => EffectsEnvironmentSnapshot.Normal;
        using TempDirectory directory = new();
        ViewerBlurredBackdropCache<Bitmap> cache = new(capacity: 4);
        byte[] posterPng = CreateTwoTonePng(160, 90, SKColors.DeepSkyBlue, SKColors.DarkMagenta);
        int posterCalls = 0;
        GalleryViewer viewer = new()
        {
            BackdropCacheForTests = cache,
            LoadVideoBackdropPosterPngAsync = (entry, _) =>
            {
                posterCalls++;
                return Task.FromResult<byte[]?>(Path.GetFileName(entry.Asset.Path) == "with-poster.webm" ? posterPng : null);
            }
        };
        try
        {
            GalleryEntry withPoster = Entry(directory.Path, "with-poster.webm", [0x1A, 0x45, 0xDF, 0xA3]);
            BooruComponentDispatcher.Wait(viewer.ShowAsync(withPoster, CancellationToken.None));
            // An unattached viewer suspends playback. Apply the effect to the selected video through
            // the settings entry point so this check exercises the poster without starting a decoder.
            viewer.ConfigureViewerBackdrop(new ViewerBackdropSettings(
                Config.ViewerBackdropModeBlurredMedia, 50, DisableOnBatteryOrRdp: true));
            BooruComponentDispatcher.Wait(viewer.PendingBlurredBackdropForTests);
            Dispatcher.UIThread.RunJobs();

            Grid viewport = ById<Grid>(viewer, "GalleryViewport");
            Grid backdrop = Assert.Single(viewport.Children.OfType<Grid>(), child => child.Name == "GalleryBlurredBackdrop");
            Image backdropImage = ByName<Image>(backdrop, "GalleryBlurredBackdropImage");
            Assert.Equal(1, posterCalls);
            Assert.True(backdrop.IsVisible);
            Assert.Equal(0.5, backdrop.Opacity, 6);
            Bitmap shown = Assert.IsAssignableFrom<Bitmap>(backdropImage.Source);
            Assert.True(Math.Max(shown.PixelSize.Width, shown.PixelSize.Height) <= ViewerBlurredBackdropRenderer.MaximumDimension);
            // LibVLC Airspace invariant: video viewport surface remains opaque black.
            Assert.Equal(Colors.Black, Assert.IsAssignableFrom<ISolidColorBrush>(viewport.Background).Color);

            // Missing poster keeps the backdrop cleanly hidden without errors.
            GalleryEntry noPoster = Entry(directory.Path, "without-poster.webm", [0x1A, 0x45, 0xDF, 0xA4]);
            BooruComponentDispatcher.Wait(viewer.ShowAsync(noPoster, CancellationToken.None));
            viewer.ConfigureViewerBackdrop(new ViewerBackdropSettings(
                Config.ViewerBackdropModeBlurredMedia, 60, DisableOnBatteryOrRdp: true));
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
    public void GalleryViewerRespectsBatteryRdpAndHighContrastFallback() => Run(() =>
    {
        EffectsEnvironmentSnapshot env = EffectsEnvironmentSnapshot.Normal;
        EffectsEnvironment.ProbeForTests = () => env;
        using TempDirectory directory = new();
        ViewerBlurredBackdropCache<Bitmap> cache = new(capacity: 4);
        GalleryViewer viewer = new() { BackdropCacheForTests = cache };
        try
        {
            GalleryEntry picture = ImageEntry(directory.Path, "fallback", SKColors.Teal, SKColors.Coral);
            viewer.ConfigureViewerBackdrop(new ViewerBackdropSettings(
                Config.ViewerBackdropModeBlurredMedia, 45, DisableOnBatteryOrRdp: true));

            BooruComponentDispatcher.Wait(viewer.ShowAsync(picture, CancellationToken.None));
            BooruComponentDispatcher.Wait(viewer.PendingBlurredBackdropForTests);
            Dispatcher.UIThread.RunJobs();

            Grid backdrop = ByName<Grid>(viewer, "GalleryBlurredBackdrop");
            Assert.True(backdrop.IsVisible);

            env = new(OnBattery: true, PowerSaver: false, RemoteSession: false, HighContrast: false);
            viewer.RefreshBlurredBackdropEnvironment();
            Assert.False(backdrop.IsVisible);
            Assert.Equal(ViewerBackdropSuppression.BatteryOrPowerSaver, viewer.CurrentBlurredBackdropDecision.Suppression);

            env = new(OnBattery: false, PowerSaver: false, RemoteSession: true, HighContrast: false);
            viewer.RefreshBlurredBackdropEnvironment();
            Assert.False(backdrop.IsVisible);
            Assert.Equal(ViewerBackdropSuppression.RemoteDesktop, viewer.CurrentBlurredBackdropDecision.Suppression);

            // Disabling the battery/RDP guard permits the backdrop under RDP.
            viewer.ConfigureViewerBackdrop(new ViewerBackdropSettings(
                Config.ViewerBackdropModeBlurredMedia, 45, DisableOnBatteryOrRdp: false));
            BooruComponentDispatcher.Wait(viewer.PendingBlurredBackdropForTests);
            Dispatcher.UIThread.RunJobs();
            Assert.True(backdrop.IsVisible);

            // High Contrast always turns off the blurred backdrop regardless of the battery/RDP switch.
            env = new(OnBattery: false, PowerSaver: false, RemoteSession: false, HighContrast: true);
            viewer.RefreshBlurredBackdropEnvironment();
            Assert.False(backdrop.IsVisible);
            Assert.Equal(ViewerBackdropSuppression.HighContrast, viewer.CurrentBlurredBackdropDecision.Suppression);
        }
        finally
        {
            EffectsEnvironment.ProbeForTests = null;
            BooruComponentDispatcher.Wait(viewer.DisposeAsync().AsTask());
            cache.Clear();
        }
    });

    [Fact]
    public void SettingsEditorExposesFx05ControlsDefaultsSearchResetValidationAndLocalization() => Run(() =>
    {
        using TempDirectory profile = new();
        new Config { WorkspaceMode = "Advanced", DownloadPath = profile.Path }.SaveConfig(profile.Path);
        Config config = Config.LoadConfig(profile.Path);

        using SettingsEditor editor = new(config);
        editor.IsAvailable = true;
        ById<SearchBox>(editor, "SettingsSearchBox").Debounce = TimeSpan.Zero;

        ComboBox modeInput = ById<ComboBox>(editor, "ViewerBackdropModeInput");
        Slider intensityInput = ById<Slider>(editor, "ViewerBackdropIntensityPercentInput");
        ToggleSwitch batteryGuardInput = ByName<ToggleSwitch>(editor, "DisableEffectsOnBatteryOrRdpInput");
        Assert.Equal(editor.DisableEffectsOnBatteryOrRdpLabel, AutomationProperties.GetName(batteryGuardInput));
        NumericUpDown cacheInput = Assert.Single(editor.SettingsFormControls().OfType<NumericUpDown>(),
            control => AutomationProperties.GetAutomationId(control) == "ViewerBackdropCacheEntriesInput");
        Button save = editor.FindControl<Button>("SaveSettingsButton")!;

        Assert.Equal(Config.ViewerBackdropModeSolid, Assert.IsType<SettingsChoice>(modeInput.SelectedItem).Value);
        Assert.Equal((0d, 40d, 100d), (intensityInput.Minimum, intensityInput.Value, intensityInput.Maximum));
        Assert.True(batteryGuardInput.IsChecked);
        Assert.Equal((0m, (decimal?)64m, 512m), (cacheInput.Minimum, cacheInput.Value, cacheInput.Maximum));

        // Search finds the new controls in English and German.
        Assert.NotNull(editor.ProbeSearchJump("blurred"));
        Assert.NotNull(editor.ProbeSearchJump("rdp"));
        Assert.NotNull(editor.ProbeSearchJump("unscharfes medium"));

        // Edit and switch language while preserving unsaved draft choice.
        modeInput.SelectedIndex = 1;
        intensityInput.Value = 70d;
        batteryGuardInput.IsChecked = false;
        cacheInput.Value = 128;
        Assert.Equal(Config.ViewerBackdropModeBlurredMedia, editor.SelectedViewerBackdropMode?.Value);

        Texts.SetLanguage("de");
        Assert.Equal("Betrachter-Hintergrund", editor.ViewerBackdropModeLabel);
        Assert.Equal("Unscharfes Medium", Assert.IsType<SettingsChoice>(modeInput.SelectedItem).Label);
        Assert.Equal("Effekte im Akkubetrieb/RDP aus", editor.DisableEffectsOnBatteryOrRdpLabel);
        Assert.Equal(70d, intensityInput.Value);
        Assert.False(batteryGuardInput.IsChecked);

        // Save persists all four FX-05 settings to disk.
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BooruComponentDispatcher.Wait(WaitForSaveAsync(editor));
        Assert.False(editor.HasError, editor.ErrorMessage);

        Config stored = Config.LoadConfig(profile.Path);
        Assert.Equal(Config.ViewerBackdropModeBlurredMedia, stored.ViewerBackdropMode);
        Assert.Equal(70, stored.ViewerBackdropIntensityPercent);
        Assert.False(stored.DisableEffectsOnBatteryOrRdp);
        Assert.Equal(128, stored.ViewerBackdropCacheEntries);

        // Out-of-range cache entry fails validation with inline error.
        cacheInput.Text = "999";
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BooruComponentDispatcher.Wait(WaitForSaveAsync(editor));
        Assert.True(editor.HasError);
        Assert.True(editor.FindControl<TextBlock>("ViewerBackdropCacheEntriesInputError")!.IsVisible);

        // ResetInterface restores only the 3 Interface Effects controls; LimitsPreviews restores the cache bound.
        editor.ResetDraft(SettingsEditor.SettingsResetScope.Interface);
        Assert.Equal(Config.ViewerBackdropModeSolid, Assert.IsType<SettingsChoice>(modeInput.SelectedItem).Value);
        Assert.Equal(40d, intensityInput.Value);
        Assert.True(batteryGuardInput.IsChecked);

        editor.ResetDraft(SettingsEditor.SettingsResetScope.LimitsPreviews);
        Assert.Equal(64m, cacheInput.Value);
        Assert.False(editor.FindControl<TextBlock>("ViewerBackdropCacheEntriesInputError")!.IsVisible);
    });

    [Fact]
    public void AllFx05LocalizationKeysExistNonEmptyAndNonEnglishInAllTwelveLanguages()
    {
        Texts.Initialize();
        try
        {
            string[] expectedCodes = ["cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans"];
            Assert.Equal(12, ViewerBackdropCatalog.Entries.Length);

            foreach ((string key, string english, string german) in ViewerBackdropCatalog.Entries)
            {
                Assert.True(BuiltInCatalog.English.TryGetValue(key, out string? enValue) && enValue == english, key);
                Assert.True(BuiltInCatalog.German.TryGetValue(key, out string? deValue) && deValue == german, key);
                Assert.False(string.IsNullOrWhiteSpace(english), key);
                Assert.False(string.IsNullOrWhiteSpace(german), key);
                Assert.NotEqual(english, german);
            }

            foreach (string code in expectedCodes)
            {
                using Stream? stream = Texts.OpenBundledPack(code);
                Assert.NotNull(stream);
                using JsonDocument pack = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = false });
                JsonElement strings = pack.RootElement.GetProperty("strings");

                foreach ((string key, string english, _) in ViewerBackdropCatalog.Entries)
                {
                    Assert.True(strings.TryGetProperty(key, out JsonElement element), $"Missing {key} in {code}.json");
                    string? localized = element.GetString();
                    Assert.False(string.IsNullOrWhiteSpace(localized), $"Empty {key} in {code}.json");
                    Assert.NotEqual(english, localized);
                }

                Texts.SetLanguage(code);
                string intensityHint = Texts.T("settings.viewerBackdropIntensity.hint", 40, 0, 100);
                Assert.DoesNotContain("{0}", intensityHint, StringComparison.Ordinal);
                Assert.DoesNotContain("{1}", intensityHint, StringComparison.Ordinal);
                Assert.DoesNotContain("{2}", intensityHint, StringComparison.Ordinal);
                Assert.Contains("40", intensityHint, StringComparison.Ordinal);
                Assert.Contains("100", intensityHint, StringComparison.Ordinal);

                string cacheHint = Texts.T("budgets.viewerBackdropCacheEntriesHint", 64, 0, 512);
                Assert.DoesNotContain("{0}", cacheHint, StringComparison.Ordinal);
                Assert.DoesNotContain("{1}", cacheHint, StringComparison.Ordinal);
                Assert.DoesNotContain("{2}", cacheHint, StringComparison.Ordinal);
                Assert.Contains("64", cacheHint, StringComparison.Ordinal);
                Assert.Contains("512", cacheHint, StringComparison.Ordinal);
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

    private static (byte Blue, byte Red) SampleBR(GalleryFramePixels pixels, int x, int y)
    {
        int offset = y * pixels.RowBytes + x * 4;
        return (pixels.Bgra[offset], pixels.Bgra[offset + 2]);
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
