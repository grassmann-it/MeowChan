using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Gallery;
using MeowChan.Storage;
using SkiaSharp;

namespace MeowChan.DesktopTests;

/// <summary>
/// FX-06 (“Accent color: From medium”) unit and contract tests: quantization, WCAG contrast clamping,
/// fallback policy (System/Custom/Sepia/High Contrast/Battery/RDP), LRU cache, 200 ms in-place brush transition,
/// controller lifecycle, cached video poster reading without LibVLC, Config/Transfer bounds, and airspace/scroll invariants.
/// </summary>
[Collection("Theme runtime")]
public sealed class MediaAccentEffectsTests
{
    private static readonly MediaAccentEffectsEnvironment NormalEnv = new(
        HighContrast: false, OnBattery: false, PowerSaver: false, RemoteDesktop: false);

    [Theory]
    [InlineData(null, AccentColorMode.System)]
    [InlineData("", AccentColorMode.System)]
    [InlineData("unknown", AccentColorMode.System)]
    [InlineData(" system ", AccentColorMode.System)]
    [InlineData("MEDIA", AccentColorMode.Media)]
    [InlineData(" media ", AccentColorMode.Media)]
    [InlineData("custom", AccentColorMode.Custom)]
    public void AccentColorModeNormalizesUnknownValuesToSystem(string? raw, string expected)
    {
        Assert.Equal(expected, AccentColorMode.Normalize(raw));
        Assert.Equal(expected == AccentColorMode.Media, AccentColorMode.IsFromMedia(raw));
    }

    [Fact]
    public void QuantizerExtractsDominantVibrantColorFromSolidAndMixedImages()
    {
        byte[] solidBlue = SolidBgra(64, 48, r: 32, g: 130, b: 235);
        Color? extracted = MediaAccentQuantizer.QuantizeBgra(solidBlue, 64, 48, 64 * 4);
        Assert.NotNull(extracted);
        Assert.InRange(extracted.Value.R, 24, 40);
        Assert.InRange(extracted.Value.G, 122, 138);
        Assert.InRange(extracted.Value.B, 227, 243);

        // Deterministic across repeated runs.
        Assert.Equal(extracted, MediaAccentQuantizer.QuantizeBgra(solidBlue, 64, 48, 64 * 4));

        // Mixed image: 65% vivid emerald green, 25% pure black border, 10% small red accent -> dominant emerald wins.
        const int w = 64, h = 64;
        byte[] mixed = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                byte r, g, b, a = 255;
                if (x < 16) { r = 0; g = 0; b = 0; }
                else if (x >= 58) { r = 220; g = 40; b = 40; }
                else { r = 30; g = 185; b = 110; }
                int idx = (y * w + x) * 4;
                mixed[idx] = b;
                mixed[idx + 1] = g;
                mixed[idx + 2] = r;
                mixed[idx + 3] = a;
            }
        }
        Color? dominant = MediaAccentQuantizer.QuantizeBgra(mixed, w, h, w * 4);
        Assert.NotNull(dominant);
        Assert.True(dominant.Value.G > dominant.Value.R + 80 && dominant.Value.G > dominant.Value.B + 30,
            $"Expected dominant emerald green, got {ThemePalette.Hex(dominant.Value)}.");
    }

    [Fact]
    public void QuantizerReturnsNullForAchromaticAndTransparentImages()
    {
        byte[] gray = SolidBgra(48, 48, r: 128, g: 128, b: 128);
        byte[] black = SolidBgra(48, 48, r: 0, g: 0, b: 0);
        byte[] white = SolidBgra(48, 48, r: 255, g: 255, b: 255);
        byte[] transparent = SolidBgra(48, 48, r: 255, g: 0, b: 128, a: 0);

        Assert.Null(MediaAccentQuantizer.QuantizeBgra(gray, 48, 48, 48 * 4));
        Assert.Null(MediaAccentQuantizer.QuantizeBgra(black, 48, 48, 48 * 4));
        Assert.Null(MediaAccentQuantizer.QuantizeBgra(white, 48, 48, 48 * 4));
        Assert.Null(MediaAccentQuantizer.QuantizeBgra(transparent, 48, 48, 48 * 4));
    }

    [Fact]
    public void QuantizerTreatsRgbaAndBgraEquivalentlyAndDecodesEncodedPng()
    {
        byte[] bgra = SolidBgra(40, 40, r: 210, g: 85, b: 40);
        byte[] rgba = new byte[bgra.Length];
        for (int i = 0; i < bgra.Length; i += 4)
        {
            rgba[i] = bgra[i + 2];
            rgba[i + 1] = bgra[i + 1];
            rgba[i + 2] = bgra[i];
            rgba[i + 3] = bgra[i + 3];
        }

        Color? fromBgra = MediaAccentQuantizer.QuantizeBgra(bgra, 40, 40, 40 * 4, isRgba: false);
        Color? fromRgba = MediaAccentQuantizer.QuantizeBgra(rgba, 40, 40, 40 * 4, isRgba: true);
        Assert.NotNull(fromBgra);
        Assert.Equal(fromBgra, fromRgba);

        byte[] png = EncodeSolidPng(96, 64, new SKColor(210, 85, 40));
        Color? fromPng = MediaAccentQuantizer.QuantizeEncoded(png);
        Assert.NotNull(fromPng);
        Assert.InRange(fromPng.Value.R, 198, 222);
        Assert.InRange(fromPng.Value.G, 75, 95);
        Assert.InRange(fromPng.Value.B, 30, 50);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ContrastClampGuaranteesAcceptedPaletteAcrossFullHueLightnessSaturationSweep(bool dark)
    {
        ThemeTokenTheme theme = dark ? ThemeTokenTheme.Dark : ThemeTokenTheme.Light;
        ThemePaletteBase basePalette = ThemePaletteTests.Base(theme);
        double[] lightnesses = [0.05, 0.25, 0.50, 0.75, 0.95];
        double[] saturations = [0.25, 0.65, 1.0];

        int tested = 0;
        for (int hue = 0; hue < 360; hue += 10)
        {
            foreach (double lightness in lightnesses)
            {
                foreach (double saturation in saturations)
                {
                    Color raw = new HslColor(1.0, hue, saturation, lightness).ToRgb();
                    MediaAccentClampResult? clamped = MediaAccentContrastClamp.Clamp(basePalette, null, raw);
                    Assert.NotNull(clamped);

                    ThemePreview verification = ThemeCustomization.Preview(basePalette,
                        new Dictionary<string, Color>(StringComparer.Ordinal) { ["Workspace.Accent"] = clamped.ClampedAccent });
                    Assert.True(verification.Accepted,
                        $"{theme} H={hue} S={saturation:0.##} L={lightness:0.##} -> {ThemePalette.Hex(clamped.ClampedAccent)} failed contrast: "
                        + string.Join(", ", verification.Contrast.Errors.Select(e => e.Foreground + "/" + e.Background)));
                    Assert.Contains(ThemePalette.Hex(clamped.Palette.Colors["Workspace.OnAccent"]), new[] { "#000000", "#FFFFFF" });
                    tested++;
                }
            }
        }
        Assert.Equal(540, tested);
    }

    [Fact]
    public void ContrastClampPreservesNonAccentUserOverridesAndReplacesOnlyAccentRole()
    {
        ThemePaletteBase dark = ThemePaletteTests.Base(ThemeTokenTheme.Dark);
        Color customPanel = Color.Parse("#202024");
        Color savedAccent = Color.Parse("#4CC38A");
        var userOverrides = new Dictionary<string, Color>(StringComparer.Ordinal)
        {
            ["Workspace.Panel"] = customPanel,
            ["Workspace.Accent"] = savedAccent,
        };

        Color mediaSeed = Color.Parse("#3B82F6");
        ThemePreview customSurface = ThemeCustomization.Preview(dark,
            new Dictionary<string, Color>(StringComparer.Ordinal) { ["Workspace.Panel"] = customPanel });
        Assert.Empty(customSurface.Contrast.Errors);

        MediaAccentClampResult? clamped = MediaAccentContrastClamp.Clamp(dark, userOverrides, mediaSeed);
        Assert.NotNull(clamped);
        foreach (string key in ThemeUserColors.Require(ThemeUserColors.Surface).Seeds)
            Assert.Equal(customSurface.Palette.Colors[key], clamped.Palette.Colors[key]);
        Assert.NotEqual(savedAccent, clamped.Palette.Colors["Workspace.Accent"]);
        double hueDiff = HueDistance(mediaSeed.ToHsl().H, clamped.ClampedAccent.ToHsl().H);
        Assert.InRange(hueDiff, 0, 12);

        userOverrides["Workspace.Panel"] = Color.Parse("#232A3A");
        ThemePreview invalidSurface = ThemeCustomization.Preview(dark, userOverrides);
        Assert.Contains(invalidSurface.Contrast.Errors,
            issue => issue.Foreground == "Workspace.Muted" && issue.Background == "Workspace.Hover");
        Assert.Null(MediaAccentContrastClamp.Clamp(dark, userOverrides, mediaSeed));
    }

    [Fact]
    public void MediaAccentEffectsPolicyEnforcesCompleteFallbackChain()
    {
        // System & Custom always disabled (zero overhead).
        Assert.Equal(new MediaAccentEffectsDecision(false, MediaAccentEffectsBlockReason.DisabledBySetting),
            MediaAccentEffectsPolicy.Evaluate(AccentColorMode.System, true, false, NormalEnv));
        Assert.Equal(new MediaAccentEffectsDecision(false, MediaAccentEffectsBlockReason.DisabledBySetting),
            MediaAccentEffectsPolicy.Evaluate(AccentColorMode.Custom, false, false, NormalEnv));

        // Media allowed on normal Dark/Light desktop.
        Assert.Equal(new MediaAccentEffectsDecision(true, MediaAccentEffectsBlockReason.None),
            MediaAccentEffectsPolicy.Evaluate(AccentColorMode.Media, true, false, NormalEnv));

        // Sepia keeps its fixed palette.
        Assert.Equal(new MediaAccentEffectsDecision(false, MediaAccentEffectsBlockReason.SepiaTheme),
            MediaAccentEffectsPolicy.Evaluate(AccentColorMode.Media, false, isSepiaTheme: true, NormalEnv));

        // High Contrast ALWAYS disables effects, even when disableOnBatteryOrRdp is false.
        MediaAccentEffectsEnvironment highContrast = NormalEnv with { HighContrast = true };
        Assert.Equal(new MediaAccentEffectsDecision(false, MediaAccentEffectsBlockReason.HighContrast),
            MediaAccentEffectsPolicy.Evaluate(AccentColorMode.Media, disableOnBatteryOrRdp: false, false, highContrast));

        // Battery, power saver, and Remote Desktop respect disableOnBatteryOrRdp.
        MediaAccentEffectsEnvironment onBattery = NormalEnv with { OnBattery = true };
        MediaAccentEffectsEnvironment powerSaver = NormalEnv with { PowerSaver = true };
        MediaAccentEffectsEnvironment rdp = NormalEnv with { RemoteDesktop = true };
        Assert.Equal(new MediaAccentEffectsDecision(false, MediaAccentEffectsBlockReason.BatteryOrPowerSaver),
            MediaAccentEffectsPolicy.Evaluate(AccentColorMode.Media, disableOnBatteryOrRdp: true, false, onBattery));
        Assert.Equal(new MediaAccentEffectsDecision(true, MediaAccentEffectsBlockReason.None),
            MediaAccentEffectsPolicy.Evaluate(AccentColorMode.Media, disableOnBatteryOrRdp: false, false, onBattery));
        Assert.Equal(new MediaAccentEffectsDecision(false, MediaAccentEffectsBlockReason.BatteryOrPowerSaver),
            MediaAccentEffectsPolicy.Evaluate(AccentColorMode.Media, disableOnBatteryOrRdp: true, false, powerSaver));
        Assert.Equal(new MediaAccentEffectsDecision(false, MediaAccentEffectsBlockReason.RemoteDesktop),
            MediaAccentEffectsPolicy.Evaluate(AccentColorMode.Media, disableOnBatteryOrRdp: true, false, rdp));
        Assert.Equal(new MediaAccentEffectsDecision(true, MediaAccentEffectsBlockReason.None),
            MediaAccentEffectsPolicy.Evaluate(AccentColorMode.Media, disableOnBatteryOrRdp: false, false, rdp));

        // Windows power status helper.
        Assert.Equal((false, false), MediaAccentEffectsPolicy.EvaluateWindowsPowerStatus(acLineStatus: 1, systemStatusFlag: 0));
        Assert.Equal((true, false), MediaAccentEffectsPolicy.EvaluateWindowsPowerStatus(acLineStatus: 0, systemStatusFlag: 0));
        Assert.Equal((false, true), MediaAccentEffectsPolicy.EvaluateWindowsPowerStatus(acLineStatus: 1, systemStatusFlag: 1));
    }

    [Fact]
    public void MacBookOnBatteryWithLowPowerModeOffIsTreatedAsOnBattery()
    {
        const string battery = "Now drawing from 'Battery Power'\n -InternalBattery-0 (id=1)\t83%; discharging; 5:10 remaining present: true";
        const string ac = "Now drawing from 'AC Power'\n -InternalBattery-0 (id=1)\t100%; charged; 0:00 remaining present: true";
        Assert.True(MediaAccentEffectsPolicy.ParseMacPmsetOnBattery(battery));
        Assert.False(MediaAccentEffectsPolicy.ParseMacPmsetOnBattery(ac));
        Assert.False(MediaAccentEffectsPolicy.ParseMacPmsetOnBattery(null));

        MediaAccentEffectsEnvironment env = new(HighContrast: false, OnBattery: true, PowerSaver: false, RemoteDesktop: false);
        Assert.Equal(MediaAccentEffectsBlockReason.BatteryOrPowerSaver,
            MediaAccentEffectsPolicy.Evaluate(AccentColorMode.Media, true, false, env).Reason);
    }

    [Fact]
    public void LinuxSysfsBatteryAndUnixRemoteDesktopDetectionWorkDeterministically()
    {
        using TempDirectory temp = new();

        // Desktop: no batteries.
        string desktopRoot = Path.Combine(temp.Path, "desktop");
        Directory.CreateDirectory(desktopRoot);
        Assert.False(MediaAccentEffectsPolicy.DetectLinuxBattery(desktopRoot));

        // Laptop on AC power.
        string acRoot = Path.Combine(temp.Path, "ac");
        Directory.CreateDirectory(Path.Combine(acRoot, "AC0"));
        File.WriteAllText(Path.Combine(acRoot, "AC0", "type"), "Mains\n");
        File.WriteAllText(Path.Combine(acRoot, "AC0", "online"), "1\n");
        Directory.CreateDirectory(Path.Combine(acRoot, "BAT0"));
        File.WriteAllText(Path.Combine(acRoot, "BAT0", "type"), "Battery\n");
        File.WriteAllText(Path.Combine(acRoot, "BAT0", "status"), "Charging\n");
        Assert.False(MediaAccentEffectsPolicy.DetectLinuxBattery(acRoot));

        // Laptop discharging on battery.
        string batRoot = Path.Combine(temp.Path, "battery");
        Directory.CreateDirectory(Path.Combine(batRoot, "AC0"));
        File.WriteAllText(Path.Combine(batRoot, "AC0", "type"), "Mains\n");
        File.WriteAllText(Path.Combine(batRoot, "AC0", "online"), "0\n");
        Directory.CreateDirectory(Path.Combine(batRoot, "BAT0"));
        File.WriteAllText(Path.Combine(batRoot, "BAT0", "type"), "Battery\n");
        File.WriteAllText(Path.Combine(batRoot, "BAT0", "status"), "Discharging\n");
        Assert.True(MediaAccentEffectsPolicy.DetectLinuxBattery(batRoot));

        // Unix remote session detection.
        Assert.False(MediaAccentEffectsPolicy.IsRemoteDesktopEnvironment(_ => null));
        Assert.True(MediaAccentEffectsPolicy.IsRemoteDesktopEnvironment(k => k == "XRDP_SESSION" ? "1" : null));
        Assert.True(MediaAccentEffectsPolicy.IsRemoteDesktopEnvironment(k => k == "VNCDESKTOP" ? "host:1" : null));
        Assert.True(MediaAccentEffectsPolicy.IsRemoteDesktopEnvironment(k => k == "X2GO_SESSION" ? "s1" : null));
        Assert.True(MediaAccentEffectsPolicy.IsRemoteDesktopEnvironment(k => k switch
        {
            "SSH_CONNECTION" => "10.0.0.1 51234 10.0.0.2 22",
            "DISPLAY" => "localhost:10.0",
            _ => null
        }));
        Assert.False(MediaAccentEffectsPolicy.IsRemoteDesktopEnvironment(k => k switch
        {
            "SSH_CONNECTION" => "10.0.0.1 51234 10.0.0.2 22",
            "DISPLAY" => ":0",
            _ => null
        }));
    }

    [Fact]
    public void MediaAccentCacheEvictsLruMemoizesNullAndTrimsOnConfigure()
    {
        MediaAccentCache cache = new(Config.MediaAccentCacheEntriesMinimum);
        Assert.Equal(Config.MediaAccentCacheEntriesMinimum, cache.Capacity);

        // Fill capacity + 1 entries; read "k0" before overflow so "k1" becomes oldest.
        for (int i = 0; i < Config.MediaAccentCacheEntriesMinimum; i++)
            cache.Set("k" + i, i == 0 ? (Color?)null : Color.FromRgb((byte)(i * 10), 100, 150));
        Assert.True(cache.TryGet("k0", out Color? memoizedNull));
        Assert.Null(memoizedNull);

        cache.Set("overflow", Color.Parse("#FF00AA"));
        Assert.Equal(Config.MediaAccentCacheEntriesMinimum, cache.Count);
        Assert.True(cache.TryGet("k0", out _));
        Assert.False(cache.TryGet("k1", out _));

        // Capacity clamps and trims cleanly.
        cache.Configure(999_999);
        Assert.Equal(Config.MediaAccentCacheEntriesMaximum, cache.Capacity);
        cache.Configure(1);
        Assert.Equal(Config.MediaAccentCacheEntriesMinimum, cache.Capacity);
        Assert.Equal(Config.MediaAccentCacheEntriesMinimum, cache.Count);
    }

    [Fact]
    public void TransitionUpdatesAccentBrushesInPlaceWithoutSwappingDictionariesOrModifyingOpaqueSurfaces()
    {
        ThemePaletteBase dark = ThemePaletteTests.Base(ThemeTokenTheme.Dark);
        ThemePaletteBase light = ThemePaletteTests.Base(ThemeTokenTheme.Light);
        ResourceDictionary target = new();
        ThemeRuntimeHost host = new(target, dark, light);
        host.Apply(ThemeTokenTheme.Dark, null);
        host.Apply(ThemeTokenTheme.Light, null);
        ResourceDictionary generatedBefore = host.Generated!;
        ThemePalette startPalette = host.Current(ThemeTokenTheme.Dark)!;

        MediaAccentClampResult? clamped = MediaAccentContrastClamp.Clamp(dark, null, Color.Parse("#22C55E"));
        Assert.NotNull(clamped);

        IReadOnlyList<AccentColorTransitionEntry> diff = MediaAccentTransition.DiffColors(startPalette.Colors, clamped.Palette.Colors);
        Assert.NotEmpty(diff);
        // Opaque base surfaces and body text must NEVER change during a media accent transition.
        Assert.DoesNotContain(diff, entry => entry.Key is "Workspace.Background" or "Workspace.Panel" or "Workspace.Text" or "Workspace.Muted");

        long now = 1_000_000;
        long ticksPerMs = Stopwatch.Frequency / 1000;
        int framesApplied = 0;
        int commits = 0;
        using MediaAccentTransition.Animator animator = new(
            applyFrame: (theme, colors) => { framesApplied++; host.UpdateBrushesInPlace(theme, colors); },
            commitFinal: palette => { commits++; host.UpdateBrushesInPlace(palette.Theme, palette.Colors, palette); },
            timestamp: () => now,
            enableTimer: false);

        // Reduced motion -> immediate single-step commit, zero running timer.
        animator.TransitionTo(startPalette, clamped.Palette, durationMs: 200, reducedMotion: true);
        Assert.False(animator.IsRunning);
        Assert.Equal(0, framesApplied);
        Assert.Equal(1, commits);
        Assert.Same(generatedBefore, host.Generated);
        Assert.Equal(clamped.ClampedAccent, Brush(target, "Workspace.Accent", ThemeVariant.Dark));
        Assert.Equal(startPalette.Colors["Workspace.Accent"], host.BaseApplied(ThemeTokenTheme.Dark)!.Colors["Workspace.Accent"]);
        Assert.False(host.NeedsApply(ThemeColorOverrides.Empty));

        // Animated 200 ms transition back to base palette.
        animator.TransitionTo(clamped.Palette, startPalette, durationMs: 200, reducedMotion: false);
        Assert.True(animator.IsRunning);
        animator.StepAt(now + 100 * ticksPerMs);
        Assert.True(animator.IsRunning);
        Assert.Equal(1, framesApplied);
        Color midAccent = Brush(target, "Workspace.Accent", ThemeVariant.Dark);
        Assert.NotEqual(clamped.ClampedAccent, midAccent);
        Assert.NotEqual(startPalette.Colors["Workspace.Accent"], midAccent);

        // Complete at 200 ms -> settles, stops running, restores base color in place.
        animator.StepAt(now + 200 * ticksPerMs);
        Assert.False(animator.IsRunning);
        Assert.Equal(2, commits);
        Assert.Same(generatedBefore, host.Generated);
        Assert.Equal(startPalette.Colors["Workspace.Accent"], Brush(target, "Workspace.Accent", ThemeVariant.Dark));
    }

    [Fact]
    public void ControllerRespectsOptInVideoPosterCacheThemeSwitchAndFallbackRestoration() => BooruComponentDispatcher.Run(async () =>
    {
        ThemePaletteBase dark = ThemePaletteTests.Base(ThemeTokenTheme.Dark);
        ThemePaletteBase light = ThemePaletteTests.Base(ThemeTokenTheme.Light);
        ResourceDictionary target = new();
        ThemeRuntimeHost host = new(target, dark, light);
        host.Apply(ThemeTokenTheme.Dark, null);
        host.Apply(ThemeTokenTheme.Light, null);

        using TempDirectory temp = new();
        GalleryEntry videoEntry = await CreateVideoEntryWithManifestAsync(temp.Path, "clip.webm");
        byte[] bluePoster = EncodeSolidPng(64, 48, new SKColor(30, 120, 240));
        byte[] grayPoster = EncodeSolidPng(64, 48, new SKColor(120, 120, 120));

        MediaAccentEffectsEnvironment env = NormalEnv;
        int envReads = 0;
        int posterReads = 0;
        byte[]? currentPoster = bluePoster;
        MediaAccentCache cache = new(Config.MediaAccentCacheEntriesMinimum);

        using MediaAccentController controller = new(
            getBaseOverrides: _ => new Dictionary<string, Color>(StringComparer.Ordinal),
            cache: cache,
            readEnvironment: () => { envReads++; return env; },
            isMotionReduced: () => true,
            getBasePalette: host.BaseOf,
            getBaseApplied: host.BaseApplied,
            getCurrentPalette: host.Current,
            readVideoPosterAsync: (_, _, _) => { posterReads++; return Task.FromResult(currentPoster); },
            applyFrame: (theme, colors) => host.UpdateBrushesInPlace(theme, colors),
            commitFinal: palette => host.UpdateBrushesInPlace(palette.Theme, palette.Colors, palette),
            enableTransitionTimer: false);

        // Default System mode: zero work, zero environment probes, zero poster reads.
        controller.Configure(AccentColorMode.System, true, 200, 256, ThemeVariant.Dark);
        controller.OnMediaVideoShown(videoEntry);
        await controller.PendingWork;
        Assert.Equal(0, envReads);
        Assert.Equal(0, posterReads);
        Assert.False(controller.HasDynamicAccent);

        // Enable Media mode: quantizes cached video poster in background and applies clamped blue accent.
        controller.Configure(AccentColorMode.Media, true, 200, 256, ThemeVariant.Dark);
        controller.OnMediaVideoShown(videoEntry);
        await controller.PendingWork;
        Assert.Equal(1, posterReads);
        Assert.True(controller.HasDynamicAccent);
        Color darkBlueAccent = Brush(target, "Workspace.Accent", ThemeVariant.Dark);
        Assert.NotEqual(dark.Colors["Workspace.Accent"], darkBlueAccent);
        Assert.True(darkBlueAccent.B > darkBlueAccent.R, $"Expected bluish Dark accent, got {ThemePalette.Hex(darkBlueAccent)}.");

        // Switching Dark -> Light immediately restores Dark's base accent and re-clamps seed onto Light.
        controller.OnEnvironmentOrThemeChanged(ThemeVariant.Light);
        Assert.Equal(dark.Colors["Workspace.Accent"], Brush(target, "Workspace.Accent", ThemeVariant.Dark));
        Color lightBlueAccent = Brush(target, "Workspace.Accent", ThemeVariant.Light);
        Assert.NotEqual(light.Colors["Workspace.Accent"], lightBlueAccent);
        Assert.True(lightBlueAccent.B > lightBlueAccent.R, $"Expected bluish Light accent, got {ThemePalette.Hex(lightBlueAccent)}.");

        // Switching to Sepia immediately restores Light's base accent.
        controller.OnEnvironmentOrThemeChanged(ThemePreference.SepiaVariant);
        Assert.False(controller.HasDynamicAccent);
        Assert.Equal(light.Colors["Workspace.Accent"], Brush(target, "Workspace.Accent", ThemeVariant.Light));

        // Return to Dark and simulate Battery -> disabled and restored.
        controller.OnEnvironmentOrThemeChanged(ThemeVariant.Dark);
        Assert.True(controller.HasDynamicAccent);
        env = NormalEnv with { OnBattery = true };
        controller.OnEnvironmentOrThemeChanged(ThemeVariant.Dark);
        Assert.False(controller.HasDynamicAccent);
        Assert.Equal(dark.Colors["Workspace.Accent"], Brush(target, "Workspace.Accent", ThemeVariant.Dark));

        // Achromatic poster clears dynamic accent and memoizes null in cache.
        env = NormalEnv;
        GalleryEntry grayEntry = await CreateVideoEntryWithManifestAsync(temp.Path, "mono.webm", payload: [9, 8, 7, 6]);
        currentPoster = grayPoster;
        controller.OnMediaVideoShown(grayEntry);
        await controller.PendingWork;
        Assert.False(controller.HasDynamicAccent);
        Assert.True(cache.TryGet(grayEntry.Asset.Sha256, out Color? cachedGray));
        Assert.Null(cachedGray);
    });

    [Fact]
    public async Task VideoPosterCacheTryGetCachedPngReadsVerifiedWarmHitAndNeverDecodesMisses()
    {
        using TempDirectory temp = new();
        GalleryEntry video = await CreateVideoEntryWithManifestAsync(temp.Path, "clip.webm");
        string cacheDir = Path.Combine(temp.Path, "posters");
        Directory.CreateDirectory(cacheDir);

        // Cache miss -> returns null immediately without creating a file or launching LibVLC.
        Assert.Null(await VideoPosterCache.TryGetCachedPngAsync(video.Manifest, video.Asset, cacheDir, CancellationToken.None));
        Assert.Empty(Directory.GetFiles(cacheDir));

        // Warm cached PNG with verified original -> returns exact bytes.
        byte[] posterPng = EncodeSolidPng(32, 32, new SKColor(220, 90, 40));
        string cachedPath = Path.Combine(cacheDir, video.Asset.Sha256.ToLowerInvariant() + ".png");
        await File.WriteAllBytesAsync(cachedPath, posterPng);
        Assert.Equal(posterPng, await VideoPosterCache.TryGetCachedPngAsync(video.Manifest, video.Asset, cacheDir, CancellationToken.None));

        // Missing original -> refused even with warm poster on disk.
        File.Delete(video.Asset.Path);
        Assert.Null(await VideoPosterCache.TryGetCachedPngAsync(video.Manifest, video.Asset, cacheDir, CancellationToken.None));
    }

    [Fact]
    public void ConfigDefaultsBoundsCopyAndPortableTransferRoundTripAllFx06Settings()
    {
        Config defaults = new();
        Assert.Equal(AccentColorMode.System, defaults.AccentColorMode);
        Assert.True(defaults.DisableEffectsOnBatteryOrRdp);
        Assert.Equal(Config.MediaAccentTransitionMsDefault, defaults.MediaAccentTransitionMs);
        Assert.Equal(200, defaults.MediaAccentTransitionMs);
        Assert.Equal(Config.MediaAccentCacheEntriesDefault, defaults.MediaAccentCacheEntries);
        Assert.Equal(256, defaults.MediaAccentCacheEntries);

        Config source = new()
        {
            DownloadPath = Path.GetTempPath(),
            AccentColorMode = AccentColorMode.Media,
            DisableEffectsOnBatteryOrRdp = false,
            MediaAccentTransitionMs = 350,
            MediaAccentCacheEntries = 512,
        };
        source.Validate();

        Config clone = source.Clone();
        Config fullCopy = new();
        fullCopy.CopyFrom(source);
        Config settingsCopy = new();
        settingsCopy.CopySettingsFieldsFrom(source);
        Config transferred = JsonSerializer.Deserialize(
            SettingsTransfer.Export(source, "1.2.0").ToJsonString(), ConfigJsonContext.Default.Config)!;

        foreach (Config copy in new[] { clone, fullCopy, settingsCopy, transferred })
        {
            Assert.Equal(AccentColorMode.Media, copy.AccentColorMode);
            Assert.False(copy.DisableEffectsOnBatteryOrRdp);
            Assert.Equal(350, copy.MediaAccentTransitionMs);
            Assert.Equal(512, copy.MediaAccentCacheEntries);
        }

        // Out-of-range values fail Validate with exact ParamName.
        source.MediaAccentTransitionMs = Config.MediaAccentTransitionMsMinimum - 1;
        Assert.Equal(nameof(Config.MediaAccentTransitionMs), Assert.Throws<ArgumentOutOfRangeException>(source.Validate).ParamName);
        source.MediaAccentTransitionMs = Config.MediaAccentTransitionMsMaximum + 1;
        Assert.Equal(nameof(Config.MediaAccentTransitionMs), Assert.Throws<ArgumentOutOfRangeException>(source.Validate).ParamName);
        source.MediaAccentTransitionMs = Config.MediaAccentTransitionMsDefault;

        source.MediaAccentCacheEntries = Config.MediaAccentCacheEntriesMinimum - 1;
        Assert.Equal(nameof(Config.MediaAccentCacheEntries), Assert.Throws<ArgumentOutOfRangeException>(source.Validate).ParamName);
        source.MediaAccentCacheEntries = Config.MediaAccentCacheEntriesMaximum + 1;
        Assert.Equal(nameof(Config.MediaAccentCacheEntries), Assert.Throws<ArgumentOutOfRangeException>(source.Validate).ParamName);

        // Hand-edited out-of-range JSON clamps safely on deserialization.
        Config clamped = JsonSerializer.Deserialize(
            """{"AccentColorMode":"bogus","MediaAccentTransitionMs":99999,"MediaAccentCacheEntries":1}""",
            ConfigJsonContext.Default.Config)!;
        Assert.Equal(AccentColorMode.System, clamped.AccentColorMode);
        Assert.Equal(Config.MediaAccentTransitionMsMaximum, clamped.MediaAccentTransitionMs);
        Assert.Equal(Config.MediaAccentCacheEntriesMinimum, clamped.MediaAccentCacheEntries);
    }

    [Fact]
    public void AirspaceOpacityAndGalleryScrollingIsolationInvariantsHold()
    {
        // LibVLC airspace: GalleryViewer keeps opaque backdrop & native overlay transparency guard untouched.
        string viewer = File.ReadAllText(ThemePaletteTests.Root("Desktop/GalleryViewer.cs"));
        Assert.Contains("CheckNativeOverlayTransparency", viewer, StringComparison.Ordinal);
        string background = File.ReadAllText(ThemePaletteTests.Root("Desktop/GalleryViewer.Background.cs"));
        Assert.Contains("LetterboxBrush", background, StringComparison.Ordinal);

        // Scrolling surfaces (MediaPage, ArchivePage, GalleryFilmstrip) never trigger media accent quantization.
        foreach (string relative in new[]
        {
            "Desktop/Controls/GalleryFilmstrip.cs",
            "Desktop/Views/Media/MediaPage.cs",
            "Desktop/Views/Archive/ArchivePage.axaml.cs",
        })
        {
            string source = File.ReadAllText(ThemePaletteTests.Root(relative));
            Assert.DoesNotContain("MediaAccent", source, StringComparison.Ordinal);
        }

        // SettingsEditor XAML places all 4 FX-06 controls inside SettingsInterfaceMoreGroup with uniform structure.
        XDocument xaml = XDocument.Load(ThemePaletteTests.Root("Desktop/Views/Settings/SettingsEditor.axaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement group = Assert.Single(xaml.Descendants(), e => (string?)e.Attribute(x + "Name") == "SettingsInterfaceMoreGroup");
        foreach (string inputName in new[]
        {
            "AccentColorModeInput", "DisableEffectsOnBatteryOrRdpInput",
            "MediaAccentTransitionMsInput", "MediaAccentCacheEntriesInput"
        })
        {
            XElement input = Assert.Single(group.Descendants(), e => (string?)e.Attribute(x + "Name") == inputName);
            Assert.NotNull(input.Attribute("AutomationProperties.Name"));
            Assert.NotNull(input.Attribute("AutomationProperties.HelpText"));
        }
    }

    [Fact]
    public void PowerProbePolicyEliminatesProcessLaunchEnforcesTtlBoundsAndKeepsUiSignalsSeparate()
    {
        string policySource = File.ReadAllText(ThemePaletteTests.Root("Desktop/Theming/MediaAccentEffectsPolicy.cs"));
        Assert.DoesNotContain("Process.Start", policySource, StringComparison.Ordinal);
        Assert.DoesNotContain("/usr/bin/pmset", policySource, StringComparison.Ordinal);
        Assert.Contains("IOPSCopyPowerSourcesInfo", policySource, StringComparison.Ordinal);

        string controllerSource = File.ReadAllText(ThemePaletteTests.Root("Desktop/Theming/MediaAccentController.cs"));
        Assert.Contains("Task.Run(MediaAccentEffectsPolicy.ReadPowerAndRemoteEnvironment, token)", controllerSource, StringComparison.Ordinal);
        Assert.DoesNotContain("MediaAccentEffectsPolicy.ReadEnvironment", controllerSource, StringComparison.Ordinal);

        string windowSource = File.ReadAllText(ThemePaletteTests.Root("Desktop/Shell/MainWindow.MediaAccent.cs"));
        Assert.Contains("NotifyMediaAccentEnvironmentChanged(refreshPower: true)", windowSource, StringComparison.Ordinal);
        Assert.Contains("NotifyMediaAccentEnvironmentChanged(refreshPower: false)", windowSource, StringComparison.Ordinal);

        Assert.Equal(5_000, MediaAccentEffectsPolicy.PowerProbeCacheTtlMsDefault);
        Assert.Equal(0, MediaAccentEffectsPolicy.PowerProbeCacheTtlMsMinimum);
        Assert.Equal(60_000, MediaAccentEffectsPolicy.PowerProbeCacheTtlMsMaximum);
        Assert.Equal(MediaAccentEffectsPolicy.PowerProbeCacheTtlMsMinimum, MediaAccentEffectsPolicy.ClampPowerProbeCacheTtlMs(-100));
        Assert.Equal(MediaAccentEffectsPolicy.PowerProbeCacheTtlMsMaximum, MediaAccentEffectsPolicy.ClampPowerProbeCacheTtlMs(1_000_000));
        Assert.Equal(2_500, MediaAccentEffectsPolicy.ClampPowerProbeCacheTtlMs(2_500));
    }

    [Fact]
    public void BatteryRuleDisabledRunsZeroPowerProbesWhileHighContrastBlocksImmediatelyOnUiThread() => BooruComponentDispatcher.Run(async () =>
    {
        ThemePaletteBase dark = ThemePaletteTests.Base(ThemeTokenTheme.Dark);
        ThemePaletteBase light = ThemePaletteTests.Base(ThemeTokenTheme.Light);
        ResourceDictionary target = new();
        ThemeRuntimeHost host = new(target, dark, light);
        host.Apply(ThemeTokenTheme.Dark, null);
        host.Apply(ThemeTokenTheme.Light, null);

        using TempDirectory temp = new();
        GalleryEntry blueEntry = await CreateVideoEntryWithManifestAsync(temp.Path, "blue.webm", payload: [21, 1, 2, 3]);
        byte[] bluePoster = EncodeSolidPng(64, 48, new SKColor(30, 120, 240));
        MediaAccentCache cache = new(Config.MediaAccentCacheEntriesMinimum);

        bool highContrast = false;
        int highContrastReads = 0;
        int powerProbes = 0;

        using MediaAccentController controller = new(
            getBaseOverrides: _ => new Dictionary<string, Color>(StringComparer.Ordinal),
            cache: cache,
            isMotionReduced: () => true,
            getBasePalette: host.BaseOf,
            getBaseApplied: host.BaseApplied,
            getCurrentPalette: host.Current,
            readVideoPosterAsync: (_, _, _) => Task.FromResult<byte[]?>(bluePoster),
            applyFrame: (theme, colors) => host.UpdateBrushesInPlace(theme, colors),
            commitFinal: palette => host.UpdateBrushesInPlace(palette.Theme, palette.Colors, palette),
            enableTransitionTimer: false,
            readHighContrast: () => { highContrastReads++; return highContrast; },
            readPowerAndRemoteAsync: _ => { powerProbes++; return Task.FromResult(MediaAccentPowerEnvironment.Normal); });

        controller.Configure(AccentColorMode.Media, disableOnBatteryOrRdp: false, 200, 256, ThemeVariant.Dark);
        controller.OnMediaVideoShown(blueEntry); // Cold accent cache miss.
        await controller.PendingWork;
        Assert.True(controller.HasDynamicAccent);

        controller.OnMediaVideoShown(blueEntry); // Warm accent cache hit.
        Assert.True(controller.HasDynamicAccent);

        // High Contrast is still evaluated synchronously on the UI thread even with battery/RDP rule off.
        highContrast = true;
        controller.OnEnvironmentOrThemeChanged(ThemeVariant.Dark, refreshPower: false);
        Assert.False(controller.HasDynamicAccent);
        Assert.Equal(dark.Colors["Workspace.Accent"], Brush(target, "Workspace.Accent", ThemeVariant.Dark));

        highContrast = false;
        controller.OnEnvironmentOrThemeChanged(ThemeVariant.Dark, refreshPower: false);
        Assert.True(controller.HasDynamicAccent);

        Assert.Equal(0, powerProbes);
        Assert.Equal(0, controller.PowerProbeCount);
        Assert.True(highContrastReads > 0);
    });

    [Fact]
    public void SlowPowerProbeCoalescesRapidMediaChangesReusesTtlCacheAndAppliesOnlyLatestMedium() => BooruComponentDispatcher.Run(async () =>
    {
        ThemePaletteBase dark = ThemePaletteTests.Base(ThemeTokenTheme.Dark);
        ThemePaletteBase light = ThemePaletteTests.Base(ThemeTokenTheme.Light);
        ResourceDictionary target = new();
        ThemeRuntimeHost host = new(target, dark, light);
        host.Apply(ThemeTokenTheme.Dark, null);
        host.Apply(ThemeTokenTheme.Light, null);

        using TempDirectory temp = new();
        GalleryEntry blueEntry = await CreateVideoEntryWithManifestAsync(temp.Path, "blue.webm", payload: [31, 1, 2, 3]);
        GalleryEntry greenEntry = await CreateVideoEntryWithManifestAsync(temp.Path, "green.webm", payload: [32, 1, 2, 3]);
        GalleryEntry cachedRedEntry = await CreateVideoEntryWithManifestAsync(temp.Path, "red.webm", payload: [33, 1, 2, 3]);

        byte[] bluePoster = EncodeSolidPng(64, 48, new SKColor(30, 120, 240));
        byte[] greenPoster = EncodeSolidPng(64, 48, new SKColor(35, 195, 110));

        MediaAccentCache cache = new(Config.MediaAccentCacheEntriesMinimum);
        cache.Set(cachedRedEntry.Asset.Sha256, Color.FromRgb(220, 45, 45));

        long ticksPerMs = Stopwatch.Frequency / 1000;
        long now = 10_000 * ticksPerMs;
        int posterReads = 0;

        TaskCompletionSource<MediaAccentPowerEnvironment> probe1 = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<MediaAccentPowerEnvironment> probe2 = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int probeIndex = 0;

        using MediaAccentController controller = new(
            getBaseOverrides: _ => new Dictionary<string, Color>(StringComparer.Ordinal),
            cache: cache,
            isMotionReduced: () => true,
            getBasePalette: host.BaseOf,
            getBaseApplied: host.BaseApplied,
            getCurrentPalette: host.Current,
            readVideoPosterAsync: (entry, _, _) =>
            {
                Interlocked.Increment(ref posterReads);
                return Task.FromResult<byte[]?>(entry.Asset.Sha256 == blueEntry.Asset.Sha256 ? bluePoster : greenPoster);
            },
            applyFrame: (theme, colors) => host.UpdateBrushesInPlace(theme, colors),
            commitFinal: palette => host.UpdateBrushesInPlace(palette.Theme, palette.Colors, palette),
            timestamp: () => Volatile.Read(ref now),
            enableTransitionTimer: false,
            readHighContrast: () => false,
            readPowerAndRemoteAsync: token =>
            {
                int current = Interlocked.Increment(ref probeIndex);
                Task<MediaAccentPowerEnvironment> pending = current == 1 ? probe1.Task : probe2.Task;
                return pending.WaitAsync(token);
            },
            powerCacheTtlMs: MediaAccentEffectsPolicy.PowerProbeCacheTtlMsDefault);

        controller.Configure(AccentColorMode.Media, disableOnBatteryOrRdp: true, 200, 256, ThemeVariant.Dark);
        Assert.Equal(0, controller.PowerProbeCount);

        // Six rapid media switches (cold + warm cache) while the slow probe is still pending must never block
        // and must coalesce onto a single in-flight OS power probe.
        controller.OnMediaVideoShown(blueEntry);
        controller.OnMediaVideoShown(cachedRedEntry);
        controller.OnMediaVideoShown(greenEntry);
        controller.OnMediaVideoShown(blueEntry);
        controller.OnMediaVideoShown(cachedRedEntry);
        controller.OnMediaVideoShown(greenEntry);

        Assert.Equal(1, controller.PowerProbeCount);
        Assert.Equal(0, Volatile.Read(ref posterReads));
        Assert.False(controller.HasDynamicAccent);

        probe1.SetResult(MediaAccentPowerEnvironment.Normal);
        await controller.PendingWork;

        Assert.Equal(1, controller.PowerProbeCount);
        Assert.Equal(1, Volatile.Read(ref posterReads));
        Assert.True(controller.HasDynamicAccent);
        Color greenAccent = Brush(target, "Workspace.Accent", ThemeVariant.Dark);
        Assert.True(greenAccent.G > greenAccent.R && greenAccent.G > greenAccent.B,
            $"Expected final green accent, got {ThemePalette.Hex(greenAccent)}.");

        // Subsequent switches within TTL reuse the cached power snapshot with zero additional OS probes.
        for (int i = 0; i < 10; i++)
        {
            Volatile.Write(ref now, Volatile.Read(ref now) + 200 * ticksPerMs);
            controller.OnMediaVideoShown(i % 2 == 0 ? cachedRedEntry : greenEntry);
        }
        Assert.Equal(1, controller.PowerProbeCount);

        // Advancing past TTL triggers one non-blocking refresh on the next warm cache hit.
        Volatile.Write(ref now, Volatile.Read(ref now) + 6_000 * ticksPerMs);
        controller.OnMediaVideoShown(cachedRedEntry);
        Assert.Equal(2, controller.PowerProbeCount);

        probe2.SetResult(MediaAccentPowerEnvironment.Normal);
        await controller.PendingWork;
        Color redAccent = Brush(target, "Workspace.Accent", ThemeVariant.Dark);
        Assert.True(redAccent.R > redAccent.G && redAccent.R > redAccent.B,
            $"Expected red accent after TTL refresh, got {ThemePalette.Hex(redAccent)}.");
    });

    [Fact]
    public void BatterySwitchHighContrastMediaReturnRuleToggleAndDisposeDiscardStaleResults() => BooruComponentDispatcher.Run(async () =>
    {
        ThemePaletteBase dark = ThemePaletteTests.Base(ThemeTokenTheme.Dark);
        ThemePaletteBase light = ThemePaletteTests.Base(ThemeTokenTheme.Light);
        ResourceDictionary target = new();
        ThemeRuntimeHost host = new(target, dark, light);
        host.Apply(ThemeTokenTheme.Dark, null);
        host.Apply(ThemeTokenTheme.Light, null);

        using TempDirectory temp = new();
        GalleryEntry blueEntry = await CreateVideoEntryWithManifestAsync(temp.Path, "blue.webm", payload: [41, 1, 2, 3]);
        GalleryEntry redEntry = await CreateVideoEntryWithManifestAsync(temp.Path, "red.webm", payload: [42, 1, 2, 3]);
        GalleryEntry greenEntry = await CreateVideoEntryWithManifestAsync(temp.Path, "green.webm", payload: [43, 1, 2, 3]);
        GalleryEntry yellowEntry = await CreateVideoEntryWithManifestAsync(temp.Path, "yellow.webm", payload: [44, 1, 2, 3]);

        byte[] bluePoster = EncodeSolidPng(64, 48, new SKColor(30, 120, 240));
        byte[] redPoster = EncodeSolidPng(64, 48, new SKColor(225, 45, 45));
        byte[] greenPoster = EncodeSolidPng(64, 48, new SKColor(35, 195, 110));
        byte[] yellowPoster = EncodeSolidPng(64, 48, new SKColor(235, 195, 30));

        MediaAccentCache cache = new(Config.MediaAccentCacheEntriesMinimum);
        bool highContrast = false;
        int commits = 0;

        TaskCompletionSource<MediaAccentPowerEnvironment>? pendingPowerTcs = null;
        MediaAccentPowerEnvironment immediatePower = MediaAccentPowerEnvironment.Normal;

        TaskCompletionSource<byte[]?> redPosterGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<byte[]?> greenPosterGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<byte[]?> yellowPosterGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource redAppliedLatch = new(TaskCreationOptions.RunContinuationsAsynchronously);

        using MediaAccentController controller = new(
            getBaseOverrides: _ => new Dictionary<string, Color>(StringComparer.Ordinal),
            cache: cache,
            isMotionReduced: () => true,
            getBasePalette: host.BaseOf,
            getBaseApplied: host.BaseApplied,
            getCurrentPalette: host.Current,
            readVideoPosterAsync: (entry, _, token) =>
            {
                if (entry.Asset.Sha256 == blueEntry.Asset.Sha256) return Task.FromResult<byte[]?>(bluePoster);
                if (entry.Asset.Sha256 == redEntry.Asset.Sha256) return redPosterGate.Task.WaitAsync(token);
                if (entry.Asset.Sha256 == greenEntry.Asset.Sha256) return greenPosterGate.Task.WaitAsync(token);
                return yellowPosterGate.Task.WaitAsync(token);
            },
            applyFrame: (theme, colors) => host.UpdateBrushesInPlace(theme, colors),
            commitFinal: palette => { commits++; host.UpdateBrushesInPlace(palette.Theme, palette.Colors, palette); },
            dispatchToUi: action => Dispatcher.UIThread.InvokeAsync(() =>
            {
                action();
                if (cache.TryGet(redEntry.Asset.Sha256, out _))
                    redAppliedLatch.TrySetResult();
            }, DispatcherPriority.Background).GetTask(),
            enableTransitionTimer: false,
            readHighContrast: () => highContrast,
            readPowerAndRemoteAsync: token => pendingPowerTcs is { } tcs
                ? tcs.Task.WaitAsync(token)
                : Task.FromResult(immediatePower));

        // Seed warm blue accent on AC power.
        controller.Configure(AccentColorMode.Media, disableOnBatteryOrRdp: true, 200, 256, ThemeVariant.Dark);
        controller.OnMediaVideoShown(blueEntry);
        await controller.PendingWork;
        Color blueAccent = Brush(target, "Workspace.Accent", ThemeVariant.Dark);
        Assert.True(controller.HasDynamicAccent && blueAccent.B > blueAccent.R);

        // 1. Battery switch during extraction: extraction finishes while battery probe is still in flight,
        //    must not apply the new red accent before battery status resolves, and battery restores base palette.
        controller.OnMediaVideoShown(redEntry);
        TaskCompletionSource<MediaAccentPowerEnvironment> batteryProbeTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        pendingPowerTcs = batteryProbeTcs;
        controller.OnEnvironmentOrThemeChanged(ThemeVariant.Dark, refreshPower: true);

        redPosterGate.SetResult(redPoster);
        await redAppliedLatch.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(blueAccent, Brush(target, "Workspace.Accent", ThemeVariant.Dark));

        batteryProbeTcs.SetResult(new MediaAccentPowerEnvironment(OnBattery: true, PowerSaver: false, RemoteDesktop: false));
        pendingPowerTcs = null;
        await controller.PendingWork;
        Assert.False(controller.HasDynamicAccent);
        Assert.Equal(dark.Colors["Workspace.Accent"], Brush(target, "Workspace.Accent", ThemeVariant.Dark));

        // 2. High Contrast enabled during extraction blocks immediately on UI thread and discards extraction result.
        immediatePower = MediaAccentPowerEnvironment.Normal;
        controller.OnEnvironmentOrThemeChanged(ThemeVariant.Dark, refreshPower: true);
        await controller.PendingWork;
        Assert.True(controller.HasDynamicAccent);

        controller.OnMediaVideoShown(greenEntry);
        highContrast = true;
        controller.OnEnvironmentOrThemeChanged(ThemeVariant.Dark, refreshPower: false);
        Assert.False(controller.HasDynamicAccent);
        greenPosterGate.SetResult(greenPoster);
        await controller.PendingWork;
        Assert.False(controller.HasDynamicAccent);

        // 3. Switching back to the previous cached image while a cold extraction is in flight restores blue immediately
        //    and discards the stale yellow extraction when it finishes.
        highContrast = false;
        controller.OnEnvironmentOrThemeChanged(ThemeVariant.Dark, refreshPower: false);
        controller.OnMediaVideoShown(blueEntry);
        Assert.Equal(blueAccent, Brush(target, "Workspace.Accent", ThemeVariant.Dark));

        controller.OnMediaVideoShown(yellowEntry);
        controller.OnMediaVideoShown(blueEntry);
        Assert.Equal(blueAccent, Brush(target, "Workspace.Accent", ThemeVariant.Dark));
        yellowPosterGate.SetResult(yellowPoster);
        await controller.PendingWork;
        Assert.True(controller.HasDynamicAccent);
        Assert.Equal(blueAccent, Brush(target, "Workspace.Accent", ThemeVariant.Dark));

        // 4. Disabling battery/RDP rule discards an in-flight OnBattery response.
        TaskCompletionSource<MediaAccentPowerEnvironment> staleRuleProbe = new(TaskCreationOptions.RunContinuationsAsynchronously);
        pendingPowerTcs = staleRuleProbe;
        controller.OnEnvironmentOrThemeChanged(ThemeVariant.Dark, refreshPower: true);
        controller.Configure(AccentColorMode.Media, disableOnBatteryOrRdp: false, 200, 256, ThemeVariant.Dark);
        staleRuleProbe.SetResult(new MediaAccentPowerEnvironment(OnBattery: true, PowerSaver: false, RemoteDesktop: false));
        pendingPowerTcs = null;
        await controller.PendingWork;
        Assert.True(controller.HasDynamicAccent);
        Assert.Equal(blueAccent, Brush(target, "Workspace.Accent", ThemeVariant.Dark));

        // 5. Disposing the controller discards a late slow power probe with zero post-dispose commits.
        TaskCompletionSource<MediaAccentPowerEnvironment> disposeProbe = new(TaskCreationOptions.RunContinuationsAsynchronously);
        pendingPowerTcs = disposeProbe;
        controller.Configure(AccentColorMode.Media, disableOnBatteryOrRdp: true, 200, 256, ThemeVariant.Dark);
        int commitsBeforeDispose = commits;
        controller.Dispose();
        disposeProbe.SetResult(MediaAccentPowerEnvironment.Normal);
        await controller.PendingWork;
        Assert.Equal(commitsBeforeDispose, commits);
    });

    [Fact]
    public void DefaultPowerProbeRunsOnBackgroundThreadWithoutBlockingCaller() => BooruComponentDispatcher.Run(async () =>
    {
        ThemePaletteBase dark = ThemePaletteTests.Base(ThemeTokenTheme.Dark);
        ThemePaletteBase light = ThemePaletteTests.Base(ThemeTokenTheme.Light);
        ResourceDictionary target = new();
        ThemeRuntimeHost host = new(target, dark, light);
        host.Apply(ThemeTokenTheme.Dark, null);
        host.Apply(ThemeTokenTheme.Light, null);

        using TempDirectory temp = new();
        GalleryEntry blueEntry = await CreateVideoEntryWithManifestAsync(temp.Path, "bg-probe.webm", payload: [51, 1, 2, 3]);
        byte[] bluePoster = EncodeSolidPng(64, 48, new SKColor(30, 120, 240));
        MediaAccentCache cache = new(Config.MediaAccentCacheEntriesMinimum);

        using MediaAccentController controller = new(
            getBaseOverrides: _ => new Dictionary<string, Color>(StringComparer.Ordinal),
            cache: cache,
            isMotionReduced: () => true,
            getBasePalette: host.BaseOf,
            getBaseApplied: host.BaseApplied,
            getCurrentPalette: host.Current,
            readVideoPosterAsync: (_, _, _) => Task.FromResult<byte[]?>(bluePoster),
            applyFrame: (theme, colors) => host.UpdateBrushesInPlace(theme, colors),
            commitFinal: palette => host.UpdateBrushesInPlace(palette.Theme, palette.Colors, palette),
            enableTransitionTimer: false,
            readHighContrast: () => false);

        controller.Configure(AccentColorMode.Media, disableOnBatteryOrRdp: true, 200, 256, ThemeVariant.Dark);
        controller.OnMediaVideoShown(blueEntry);
        await controller.PendingWork;
        Assert.Equal(1, controller.PowerProbeCount);
    });

    private static byte[] SolidBgra(int width, int height, byte r, byte g, byte b, byte a = 255)
    {
        byte[] bytes = new byte[width * height * 4];
        for (int i = 0; i < bytes.Length; i += 4)
        {
            bytes[i] = b;
            bytes[i + 1] = g;
            bytes[i + 2] = r;
            bytes[i + 3] = a;
        }
        return bytes;
    }

    internal static byte[] EncodeSolidPng(int width, int height, SKColor color)
    {
        using SKBitmap bitmap = new(width, height);
        using SKCanvas canvas = new(bitmap);
        canvas.Clear(color);
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }

    private static async Task<GalleryEntry> CreateVideoEntryWithManifestAsync(string root, string fileName, byte[]? payload = null)
    {
        string folder = Path.Combine(root, Path.GetFileNameWithoutExtension(fileName));
        Directory.CreateDirectory(folder);
        byte[] bytes = payload ?? [1, 2, 3, 4];
        await File.WriteAllBytesAsync(Path.Combine(folder, fileName), bytes);
        await File.WriteAllTextAsync(Path.Combine(folder, ".meowchan-manifest.json"), JsonSerializer.Serialize(new
        {
            Version = 1,
            Entries = new Dictionary<string, object>
            {
                [fileName] = new
                {
                    MediaIdentifier = Path.GetFileNameWithoutExtension(fileName),
                    SourceUrl = "https://offline.invalid/" + fileName,
                    FileName = fileName,
                    Length = bytes.Length,
                    Sha256 = Convert.ToHexString(SHA256.HashData(bytes)),
                    Md5 = Convert.ToBase64String(MD5.HashData(bytes)),
                }
            }
        }));
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(folder);
        MediaAssetReference asset = Assert.Single(manifest.GetPage());
        GalleryAssetKey key = new(new ResourceId("test", "b", "1"), folder, asset.AssetId);
        return new GalleryEntry(key, manifest, asset, null, null, Historical: false, Unassigned: true);
    }

    private static double HueDistance(double a, double b)
    {
        double diff = Math.Abs(((a - b) % 360.0 + 540.0) % 360.0 - 180.0);
        return diff;
    }

    private static Color Brush(IResourceNode resources, string key, ThemeVariant variant) =>
        Assert.IsAssignableFrom<ISolidColorBrush>(resources.TryGetResource(key, variant, out object? value) ? value : null).Color;
}

[Collection("Localization")]
public sealed class MediaAccentLocalizationTests : IDisposable
{
    public MediaAccentLocalizationTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    [Fact]
    public void AllFx06KeysExistFormatCleanlyAndAvoidExactEnglishCollisionsAcrossAll12Languages()
    {
        Assert.Equal(12, AccentEffectsCatalog.Entries.Length);
        Assert.Equal(AccentEffectsCatalog.Entries.Length, AccentEffectsCatalog.Entries.Select(e => e.Key).Distinct(StringComparer.Ordinal).Count());

        foreach (LanguageInfo language in Texts.Languages)
        {
            Texts.SetLanguage(language.Code);
            foreach (var (key, english, _) in AccentEffectsCatalog.Entries)
            {
                string formatted = Texts.T(key, 200, 0, 1000);
                Assert.False(string.IsNullOrWhiteSpace(formatted), $"{language.Code}/{key} is empty.");
                Assert.NotEqual(key, formatted);
                Assert.DoesNotContain("{0}", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{1}", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{2}", formatted, StringComparison.Ordinal);

                // Bundled packs must not duplicate English literally (preserves IdenticalLocalizationStringsAuditTests digest).
                if (language.Code is not ("en" or "de"))
                {
                    string raw = Texts.T(key);
                    Assert.NotEqual(english, raw);
                }
            }
        }
    }
}

[Collection("Gallery viewer construction")]
public sealed class MediaAccentSettingsEditorTests : IDisposable
{
    public MediaAccentSettingsEditorTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    [Fact]
    public void SettingsEditorLoadsValidatesSavesDiscardsAndResetsFx06Inputs() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        TokenApplication.Bind();

        using TempDirectory profile = new();
        new Config
        {
            WorkspaceMode = "Advanced",
            DownloadPath = profile.Path,
            AccentColorMode = AccentColorMode.Media,
            DisableEffectsOnBatteryOrRdp = false,
            MediaAccentTransitionMs = 350,
            MediaAccentCacheEntries = 512,
        }.SaveConfig(profile.Path);

        Config loaded = Config.LoadConfig(profile.Path);
        SettingsEditor editor = new(loaded);
        try
        {
            editor.IsAvailable = true;
            ComboBox mode = editor.FindControl<ComboBox>("AccentColorModeInput")!;
            ToggleSwitch battery = editor.FindControl<ToggleSwitch>("DisableEffectsOnBatteryOrRdpInput")!;
            NumericUpDown transition = editor.FindControl<NumericUpDown>("MediaAccentTransitionMsInput")!;
            NumericUpDown cache = editor.FindControl<NumericUpDown>("MediaAccentCacheEntriesInput")!;
            Button save = editor.FindControl<Button>("SaveSettingsButton")!;

            Assert.Equal(AccentColorMode.Media, ((SettingsChoice?)mode.SelectedItem)?.Value);
            Assert.False(battery.IsChecked);
            Assert.Equal((0m, (decimal?)350m, 1000m), (transition.Minimum, transition.Value, transition.Maximum));
            Assert.Equal((16m, (decimal?)512m, 2048m), (cache.Minimum, cache.Value, cache.Maximum));
            Assert.Contains("AccentColorModeInput", editor.ResettableInputNames);
            Assert.Contains("DisableEffectsOnBatteryOrRdpInput", editor.ResettableInputNames);
            Assert.Contains("MediaAccentTransitionMsInput", editor.ResettableInputNames);
            Assert.Contains("MediaAccentCacheEntriesInput", editor.ResettableInputNames);

            // Invalid draft blocks save and displays inline field errors.
            transition.Text = "5000";
            cache.Text = "4";
            Save();
            Assert.True(editor.HasError);
            Assert.True(editor.FindControl<TextBlock>("MediaAccentTransitionMsInputError")!.IsVisible);
            Assert.True(editor.FindControl<TextBlock>("MediaAccentCacheEntriesInputError")!.IsVisible);

            // Discard restores loaded profile values.
            editor.CancelChanges();
            Assert.Equal(350m, transition.Value);
            Assert.Equal(512m, cache.Value);
            Assert.False(battery.IsChecked);

            // Section reset restores defaults into the draft without saving.
            editor.ResetDraft(SettingsEditor.SettingsResetScope.Interface);
            Assert.Equal(AccentColorMode.System, ((SettingsChoice?)mode.SelectedItem)?.Value);
            Assert.True(battery.IsChecked);
            Assert.Equal(200m, transition.Value);
            Assert.Equal(256m, cache.Value);

            // Save persists the reset defaults.
            editor.DownloadPath = profile.Path;
            Save();
            Assert.False(editor.HasError, editor.ErrorMessage);
            Config persisted = Config.LoadConfig(profile.Path);
            Assert.Equal(AccentColorMode.System, persisted.AccentColorMode);
            Assert.True(persisted.DisableEffectsOnBatteryOrRdp);
            Assert.Equal(200, persisted.MediaAccentTransitionMs);
            Assert.Equal(256, persisted.MediaAccentCacheEntries);

            void Save()
            {
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                BooruComponentDispatcher.Wait(WaitForSaveAsync(editor));
            }
        }
        finally { editor.Dispose(); }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CaptureSampleExtracts32x32SubsampleFromWriteableBitmaps(bool rgba) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        TokenApplication.Bind();
        PixelFormat format = rgba ? PixelFormat.Rgba8888 : PixelFormat.Bgra8888;
        using WriteableBitmap bitmap = new(new PixelSize(80, 60), new Vector(96, 96), format, AlphaFormat.Premul);
        using (ILockedFramebuffer fb = bitmap.Lock())
        {
            const byte r = 45, g = 180, b = 120, a = 255;
            int packed = rgba
                ? (r | (g << 8) | (b << 16) | (a << 24))
                : (b | (g << 8) | (r << 16) | (a << 24));
            for (int y = 0; y < fb.Size.Height; y++)
            {
                IntPtr row = IntPtr.Add(fb.Address, y * fb.RowBytes);
                for (int x = 0; x < fb.Size.Width; x++)
                    Marshal.WriteInt32(row, x * 4, packed);
            }
        }

        MediaAccentPixelSample? sample = MediaAccentQuantizer.CaptureSample(bitmap);
        Assert.NotNull(sample);
        Assert.Equal(MediaAccentQuantizer.SampleSide, sample.Width);
        Assert.Equal(MediaAccentQuantizer.SampleSide, sample.Height);

        Color? color = MediaAccentQuantizer.QuantizeSample(sample);
        Assert.NotNull(color);
        Assert.Equal(Color.FromRgb(45, 180, 120), color.Value);
    });

    [Fact]
    public void CaptureSampleBoundsRegularDecodedBitmapsToMiniatureInsteadOfFullFrameCopy() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        TokenApplication.Bind();
        using MemoryStream stream = new(MediaAccentEffectsTests.EncodeSolidPng(1600, 1200, new SKColor(45, 180, 120)));
        using Bitmap bitmap = new(stream);
        Assert.IsNotType<WriteableBitmap>(bitmap);

        MediaAccentPixelSample? sample = MediaAccentQuantizer.CaptureSample(bitmap);
        Assert.NotNull(sample);
        Assert.Equal(MediaAccentQuantizer.SampleSide, sample.Width);
        Assert.Equal(MediaAccentQuantizer.SampleSide, sample.Height);
        Assert.True(sample.Pixels.Length <= MediaAccentQuantizer.SampleSide * MediaAccentQuantizer.SampleSide * 4);
        Assert.NotNull(MediaAccentQuantizer.QuantizeSample(sample));
    });

    private static async Task<bool> WaitForSaveAsync(SettingsEditor editor)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        while (editor.IsBusy) await Task.Delay(1, timeout.Token);
        return true;
    }
}
