using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;

namespace MeowChan.DesktopTests;

/// <summary>
/// FX-09: Motion modes (Auto / Full / Reduced / Off), battery/RDP/high-contrast suppression,
/// Composition transitions (thumbnail fade-in, hover scale 1.02×, dock reveal, gallery image switch),
/// zero-cost Off path, gallery scroll isolation, LibVLC opaque airspace, settings draft/reset/transfer,
/// and localization across all built-in and bundled language packs.
/// </summary>
[Collection("Localization")]
public sealed class Fx09MotionTests : IDisposable
{
    private readonly string _savedLanguage;

    public Fx09MotionTests()
    {
        _savedLanguage = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(string.IsNullOrWhiteSpace(_savedLanguage) ? "en" : _savedLanguage);
    }

    private static Func<string, string?> Env(string? motion = null, string? reduced = null) => name => name switch
    {
        "MEOWCHAN_MOTION" => motion,
        "MEOWCHAN_REDUCED_MOTION" => reduced,
        _ => null
    };

    [Theory]
    [InlineData(null, "System")]
    [InlineData("", "System")]
    [InlineData("auto", "System")]
    [InlineData("AUTO", "System")]
    [InlineData("system", "System")]
    [InlineData("full", "On")]
    [InlineData("Full", "On")]
    [InlineData("on", "On")]
    [InlineData("reduced", "Reduced")]
    [InlineData(" REDUCED ", "Reduced")]
    [InlineData("off", "Off")]
    [InlineData("unknown", "System")]
    public void MotionSettingNormalizesAutoFullReducedAndOff(string? raw, string expected) =>
        Assert.Equal(expected, MotionPolicy.NormalizeSetting(raw));

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("off", null, "Off")]
    [InlineData("reduced", null, "Reduced")]
    [InlineData("REDUCED", null, "Reduced")]
    [InlineData("on", null, "Full")]
    [InlineData("full", null, "Full")]
    [InlineData(null, "1", "Off")]
    [InlineData(null, "0", "Full")]
    [InlineData("reduced", "1", "Off")] // Off wins when conflicting
    [InlineData("full", "1", "Off")]    // Off wins when conflicting
    [InlineData("junk", "junk", null)]
    public void EnvironmentSupportsThreeTiersAndOffWinsConflicts(string? motion, string? reduced, string? expected) =>
        Assert.Equal(ParseLevel(expected), MotionPolicy.LevelFromEnvironment(Env(motion, reduced)));

    [Theory]
    // environment, setting, osReduced, highContrast, batteryOrRdp, disableOnBatteryOrRdp -> expected level
    [InlineData(null, "System", false, false, false, true, "Full")]
    [InlineData(null, "System", true, false, false, true, "Off")]
    [InlineData(null, "On", true, false, false, true, "Full")]
    [InlineData(null, "Reduced", false, false, false, true, "Reduced")]
    [InlineData(null, "Reduced", true, false, false, true, "Reduced")]
    [InlineData(null, "Off", false, false, false, true, "Off")]
    // High contrast always disables effects regardless of setting or battery/RDP toggle
    [InlineData(null, "On", false, true, false, false, "Off")]
    [InlineData(null, "Reduced", false, true, false, false, "Off")]
    [InlineData(null, "System", false, true, false, false, "Off")]
    // Battery / power-saver / RDP suppresses effects when toggle is enabled (default true)
    [InlineData(null, "System", false, false, true, true, "Off")]
    [InlineData(null, "On", false, false, true, true, "Off")]
    [InlineData(null, "Reduced", false, false, true, true, "Off")]
    // When battery/RDP toggle is off, the chosen setting decides
    [InlineData(null, "System", false, false, true, false, "Full")]
    [InlineData(null, "On", false, false, true, false, "Full")]
    [InlineData(null, "Reduced", false, false, true, false, "Reduced")]
    // Explicit environment override wins over everything
    [InlineData("Full", "Off", true, true, true, true, "Full")]
    [InlineData("Reduced", "On", false, true, true, true, "Reduced")]
    [InlineData("Off", "On", false, false, false, false, "Off")]
    public void ResolveLevelAppliesFallbackChainInOrder(
        string? environment,
        string setting,
        bool osReduced,
        bool highContrast,
        bool batteryOrRdp,
        bool disableOnBatteryOrRdp,
        string expected) =>
        Assert.Equal(ParseLevel(expected), MotionPolicy.ResolveLevel(ParseLevel(environment), setting, osReduced, highContrast, batteryOrRdp, disableOnBatteryOrRdp));

    [Fact]
    public void PowerRefreshOnInputIsThrottledWithinSameWindowFocus()
    {
        TimeSpan interval = EffectsEnvironmentSignal.InputRefreshInterval;
        Assert.True(EffectsEnvironmentSignal.ShouldRefreshOnInput(1, 0, interval));
        Assert.False(EffectsEnvironmentSignal.ShouldRefreshOnInput(100, 1, interval));
        Assert.True(EffectsEnvironmentSignal.ShouldRefreshOnInput(1 + interval.Ticks, 1, interval));
    }

    private static MotionLevel? ParseLevel(string? name) =>
        name == null ? null : Enum.Parse<MotionLevel>(name);

    [Fact]
    public void ApplySetsOffAndReducedClassesForAllTiersAndSuppressions()
    {
        WithSavedMotionPolicy(() =>
        {
            Environment.SetEnvironmentVariable("MEOWCHAN_MOTION", null);
            Environment.SetEnvironmentVariable("MEOWCHAN_REDUCED_MOTION", null);
            MotionPolicy.SetOsReduced(false);
            MotionPolicy.SetHighContrast(false);
            MotionPolicy.SetBatteryOrRdpConstrained(false);
            MotionPolicy.SetDisableEffectsOnBatteryOrRdp(true);

            Border element = new();

            MotionPolicy.SetSetting(MotionPolicy.Full);
            MotionPolicy.Apply(element);
            Assert.Equal(MotionLevel.Full, MotionPolicy.Level);
            Assert.DoesNotContain(MotionPolicy.OffClass, element.Classes);
            Assert.DoesNotContain(MotionPolicy.ReducedClass, element.Classes);

            MotionPolicy.SetSetting(MotionPolicy.ReducedMode);
            MotionPolicy.Apply(element);
            Assert.Equal(MotionLevel.Reduced, MotionPolicy.Level);
            Assert.DoesNotContain(MotionPolicy.OffClass, element.Classes);
            Assert.Contains(MotionPolicy.ReducedClass, element.Classes);

            MotionPolicy.SetBatteryOrRdpConstrained(true);
            MotionPolicy.Apply(element);
            Assert.Equal(MotionLevel.Off, MotionPolicy.Level);
            Assert.Contains(MotionPolicy.OffClass, element.Classes);
            Assert.DoesNotContain(MotionPolicy.ReducedClass, element.Classes);

            MotionPolicy.SetDisableEffectsOnBatteryOrRdp(false);
            MotionPolicy.Apply(element);
            Assert.Equal(MotionLevel.Reduced, MotionPolicy.Level);
            Assert.DoesNotContain(MotionPolicy.OffClass, element.Classes);
            Assert.Contains(MotionPolicy.ReducedClass, element.Classes);

            MotionPolicy.SetHighContrast(true);
            MotionPolicy.Apply(element);
            Assert.Equal(MotionLevel.Off, MotionPolicy.Level);
            Assert.Contains(MotionPolicy.OffClass, element.Classes);
            Assert.DoesNotContain(MotionPolicy.ReducedClass, element.Classes);

            MotionPolicy.SetHighContrast(false);
            MotionPolicy.SetSetting(MotionPolicy.Off);
            MotionPolicy.Apply(element);
            Assert.Equal(MotionLevel.Off, MotionPolicy.Level);
            Assert.Contains(MotionPolicy.OffClass, element.Classes);
        });
    }

    [Fact]
    public void DescribeSourceReportsReducedHighContrastAndBatteryOrRdp()
    {
        OsMotionStatus osOff = OsMotionStatus.FromValue("test", false);
        Assert.Equal("animations REDUCED, decided by the setting (Reduced)",
            MotionPolicy.DescribeSource(Env(), MotionPolicy.ReducedMode, false, osOff));
        Assert.Equal("animations OFF, decided by high contrast",
            MotionPolicy.DescribeSource(Env(), MotionPolicy.Full, false, osOff, highContrast: true, batteryOrRdpConstrained: false, disableEffectsOnBatteryOrRdp: true));
        Assert.Equal("animations OFF, decided by battery/RDP",
            MotionPolicy.DescribeSource(Env(), MotionPolicy.Full, false, osOff, highContrast: false, batteryOrRdpConstrained: true, disableEffectsOnBatteryOrRdp: true));
        Assert.Equal("animations ON, decided by the setting (On)",
            MotionPolicy.DescribeSource(Env(), MotionPolicy.Full, false, osOff, highContrast: false, batteryOrRdpConstrained: true, disableEffectsOnBatteryOrRdp: false));
    }

    [Theory]
    [InlineData(1, 0, false, false)]   // AC online, normal
    [InlineData(0, 0, true, false)]    // On battery
    [InlineData(1, 1, false, true)]    // AC online, battery saver on
    [InlineData(0, 1, true, true)]     // Battery + battery saver
    [InlineData(255, 0, false, false)] // Unknown AC status (desktop/VM)
    public void WindowsPowerStatusEvaluationIdentifiesBatteryAndPowerSaver(byte acLine, byte statusFlag, bool expectedBattery, bool expectedSaver)
    {
        Assert.Equal((expectedBattery, expectedSaver), EffectsEnvironmentSignal.EvaluateWindowsPower(acLine, statusFlag));
    }

    [Theory]
    [InlineData("XRDP_SESSION", "1", true)]
    [InlineData("X2GO_SESSION", "session-1", true)]
    [InlineData("CHROME_REMOTE_DESKTOP_SESSION", "1", true)]
    [InlineData("VNCDESKTOP", "host:1", true)]
    [InlineData("VNC_DESKTOP", "host:1", true)]
    [InlineData("SSH_CONNECTION", "10.0.0.1 12345 10.0.0.2 22", false)]
    [InlineData("XRDP_SESSION", "   ", false)]
    public void RemoteSessionDetectionRecognizesRemoteDesktopWithoutSshFalsePositives(string variable, string value, bool expected)
    {
        bool detected = EffectsEnvironmentSignal.IsRemoteSessionFromEnvironment(name => name == variable ? value : null);
        Assert.Equal(expected, detected);
    }

    [Fact]
    public void LinuxPowerSupplyEvaluationDistinguishesMainsDischargingAndDesktop()
    {
        Assert.False(EffectsEnvironmentSignal.EvaluateLinuxPowerSupplies([]));
        Assert.False(EffectsEnvironmentSignal.EvaluateLinuxPowerSupplies([("Mains", "1", null), ("Battery", null, "Discharging")]));
        Assert.False(EffectsEnvironmentSignal.EvaluateLinuxPowerSupplies([("Mains", "0", null), ("Battery", null, "Charging")]));
        Assert.False(EffectsEnvironmentSignal.EvaluateLinuxPowerSupplies([("Battery", null, "Full")]));
        Assert.True(EffectsEnvironmentSignal.EvaluateLinuxPowerSupplies([("Mains", "0", null), ("Battery", null, "Discharging")]));
        Assert.True(EffectsEnvironmentSignal.EvaluateLinuxPowerSupplies([("Battery", null, "Discharging")]));
    }

    [Theory]
    [InlineData(-2.0, false)] // kIOPSTimeRemainingUnlimited (AC power / desktop Mac)
    [InlineData(-1.0, false)] // kIOPSTimeRemainingUnknown
    [InlineData(double.NaN, false)]
    [InlineData(double.PositiveInfinity, false)]
    [InlineData(0.0, true)]
    [InlineData(5400.0, true)]
    public void MacBatteryEstimateRecognizesDischargingOnly(double seconds, bool expected) =>
        Assert.Equal(expected, EffectsEnvironmentSignal.IsMacBatteryDischargingFromEstimate(seconds));

    [Fact]
    public void CompositionMotionPoliciesCoverAllFourTransitionsWithinBudget()
    {
        TimeSpan budget = TimeSpan.FromMilliseconds(260);

        // 1. Thumbnail fade-in: async arrival only, never cache hits, never hidden, never Off
        Assert.Equal(CompositionMotion.ThumbnailFadeFullDuration,
            CompositionMotion.ThumbnailFadeDuration(MotionLevel.Full, arrivedAsync: true, hasSource: true, visible: true));
        Assert.Equal(CompositionMotion.ThumbnailFadeReducedDuration,
            CompositionMotion.ThumbnailFadeDuration(MotionLevel.Reduced, arrivedAsync: true, hasSource: true, visible: true));
        Assert.Null(CompositionMotion.ThumbnailFadeDuration(MotionLevel.Off, arrivedAsync: true, hasSource: true, visible: true));
        Assert.Null(CompositionMotion.ThumbnailFadeDuration(MotionLevel.Full, arrivedAsync: false, hasSource: true, visible: true));
        Assert.Null(CompositionMotion.ThumbnailFadeDuration(MotionLevel.Full, arrivedAsync: true, hasSource: false, visible: true));
        Assert.Null(CompositionMotion.ThumbnailFadeDuration(MotionLevel.Full, arrivedAsync: true, hasSource: true, visible: false));
        Assert.True(CompositionMotion.ThumbnailFadeFullDuration <= budget);

        // 2. Tile hover scale 1.02×: Full mode only, never in Reduced/Off, never during recent gallery scroll
        Assert.Equal(1.02, CompositionMotion.TileHoverScaleFactor);
        Assert.True(CompositionMotion.ShouldAnimateHoverScale(MotionLevel.Full, hovered: true, hasVisualContent: true, recentlyScrolled: false));
        Assert.False(CompositionMotion.ShouldAnimateHoverScale(MotionLevel.Reduced, hovered: true, hasVisualContent: true, recentlyScrolled: false));
        Assert.False(CompositionMotion.ShouldAnimateHoverScale(MotionLevel.Off, hovered: true, hasVisualContent: true, recentlyScrolled: false));
        Assert.False(CompositionMotion.ShouldAnimateHoverScale(MotionLevel.Full, hovered: true, hasVisualContent: true, recentlyScrolled: true));
        Assert.False(CompositionMotion.ShouldAnimateHoverScale(MotionLevel.Full, hovered: true, hasVisualContent: false, recentlyScrolled: false));
        Assert.False(CompositionMotion.ShouldAnimateHoverScale(MotionLevel.Full, hovered: false, hasVisualContent: true, recentlyScrolled: false));
        Assert.True(CompositionMotion.HoverScaleDuration <= budget);

        // 3. Dock reveal: Full slides from anchor edge + fades; Reduced fades only (zero translation); Off returns null
        Assert.Null(CompositionMotion.DockRevealPlan(MotionLevel.Off, DockEdge.Right));
        var reducedDock = CompositionMotion.DockRevealPlan(MotionLevel.Reduced, DockEdge.Right);
        Assert.NotNull(reducedDock);
        Assert.Equal(default(Vector3D), reducedDock!.Value.InitialTranslation);
        Assert.True(reducedDock.Value.Duration <= budget);

        var rightDock = CompositionMotion.DockRevealPlan(MotionLevel.Full, DockEdge.Right);
        var leftDock = CompositionMotion.DockRevealPlan(MotionLevel.Full, DockEdge.Left);
        var bottomDock = CompositionMotion.DockRevealPlan(MotionLevel.Full, DockEdge.Bottom);
        Assert.True(rightDock!.Value.InitialTranslation.X > 0 && rightDock.Value.InitialTranslation.Y == 0);
        Assert.True(leftDock!.Value.InitialTranslation.X < 0 && leftDock.Value.InitialTranslation.Y == 0);
        Assert.True(bottomDock!.Value.InitialTranslation.X == 0 && bottomDock.Value.InitialTranslation.Y > 0);
        Assert.True(rightDock.Value.Duration <= budget);

        // 4. Image switch: never on LibVLC video, never in spread mode, never when Off
        Assert.Equal(CompositionMotion.ImageSwitchFullDuration,
            CompositionMotion.ImageSwitchDuration(MotionLevel.Full, isVideo: false, isSpreadVisible: false, hasSource: true));
        Assert.Equal(CompositionMotion.ImageSwitchReducedDuration,
            CompositionMotion.ImageSwitchDuration(MotionLevel.Reduced, isVideo: false, isSpreadVisible: false, hasSource: true));
        Assert.Null(CompositionMotion.ImageSwitchDuration(MotionLevel.Off, isVideo: false, isSpreadVisible: false, hasSource: true));
        Assert.Null(CompositionMotion.ImageSwitchDuration(MotionLevel.Full, isVideo: true, isSpreadVisible: false, hasSource: true));
        Assert.Null(CompositionMotion.ImageSwitchDuration(MotionLevel.Full, isVideo: false, isSpreadVisible: true, hasSource: true));
        Assert.Null(CompositionMotion.ImageSwitchDuration(MotionLevel.Full, isVideo: false, isSpreadVisible: false, hasSource: false));
        Assert.True(CompositionMotion.ImageSwitchFullDuration <= budget);
    }

    [Fact]
    public void OffModeDoesZeroCompositionWorkAndScrollSuppressesHoverOnlyWhenFull()
    {
        WithSavedMotionPolicy(() =>
        {
            Environment.SetEnvironmentVariable("MEOWCHAN_MOTION", null);
            Environment.SetEnvironmentVariable("MEOWCHAN_REDUCED_MOTION", null);
            MotionPolicy.SetOsReduced(false);
            MotionPolicy.SetHighContrast(false);
            MotionPolicy.SetBatteryOrRdpConstrained(false);
            MotionPolicy.SetDisableEffectsOnBatteryOrRdp(true);

            CompositionMotion.ResetScrollTimestampForTests();
            MotionPolicy.SetSetting(MotionPolicy.Off);

            CompositionMotion.NotifyGalleryScroll();
            Assert.False(CompositionMotion.IsGalleryScrollingRecently());

            OwnedUiDispatcher.Run(() =>
            {
                Image image = new();
                Border dock = new();
                Assert.False(CompositionMotion.FadeInThumbnail(image, arrivedAsync: true, hasSource: true));
                Assert.False(CompositionMotion.ApplyTileHover(image, hovered: true, hasVisualContent: true, wasActive: false));
                Assert.False(CompositionMotion.RevealDock(dock, DockEdge.Right));
                Assert.False(CompositionMotion.AnimateImageSwitch(image, isVideo: false, isSpreadVisible: false, hasSource: true));
            });

            MotionPolicy.SetSetting(MotionPolicy.Full);
            CompositionMotion.NotifyGalleryScroll();
            Assert.True(CompositionMotion.IsGalleryScrollingRecently());
            CompositionMotion.ResetScrollTimestampForTests();
        });
    }

    [Fact]
    public void GalleryVideoAirspaceRemainsOpaqueAndMediaTileScrollIsGuarded()
    {
        string viewer = File.ReadAllText(Root("Desktop/GalleryViewer.cs"));
        Assert.DoesNotContain("CompositionMotion.AnimateImageSwitch(_video", viewer);
        Assert.DoesNotContain("CompositionMotion.RevealDock(_video", viewer);
        Assert.Contains("Motion.CompositionMotion.ClearImageSwitch(_image);", viewer);

        string tilePanel = File.ReadAllText(Root("Desktop/MediaTilePanel.cs"));
        Assert.Contains("Motion.CompositionMotion.NotifyGalleryScroll();", tilePanel);

        string mediaTile = File.ReadAllText(Root("Desktop/MediaLibraryTileView.cs"));
        Assert.Contains("_tile.ShowThumbnail(_bitmap, arrivedAsync: true);", mediaTile);
        Assert.Contains("_tile.Thumbnail = cached;", mediaTile);

        string archiveTile = File.ReadAllText(Root("Desktop/ArchiveMediaTileView.cs"));
        Assert.Contains("_tile.ShowThumbnail(bitmap, arrivedAsync: true);", archiveTile);
        Assert.Contains("_tile.Thumbnail = kept;", archiveTile);
    }

    [Fact]
    public void ConfigDefaultsRoundTripThroughCloneCopyPersistenceAndPortableExport()
    {
        Config defaults = new();
        Assert.Equal(MotionPolicy.Auto, defaults.Animations);
        Assert.True(defaults.DisableEffectsOnBatteryOrRdp);

        Config edited = new()
        {
            Animations = "reduced",
            DisableEffectsOnBatteryOrRdp = false
        };
        Assert.Equal(MotionPolicy.ReducedMode, edited.Animations);
        Assert.False(edited.DisableEffectsOnBatteryOrRdp);

        Config cloned = edited.Clone();
        Assert.Equal(MotionPolicy.ReducedMode, cloned.Animations);
        Assert.False(cloned.DisableEffectsOnBatteryOrRdp);

        Config copied = new();
        copied.CopyFrom(edited);
        Assert.Equal(MotionPolicy.ReducedMode, copied.Animations);
        Assert.False(copied.DisableEffectsOnBatteryOrRdp);

        Config settingsCopy = new();
        settingsCopy.CopySettingsFieldsFrom(edited);
        Assert.Equal(MotionPolicy.ReducedMode, settingsCopy.Animations);
        Assert.False(settingsCopy.DisableEffectsOnBatteryOrRdp);

        JsonObject exported = SettingsTransfer.Export(edited, "1.2.0");
        Config imported = JsonSerializer.Deserialize(exported.ToJsonString(), ConfigJsonContext.Default.Config)!;
        Assert.Equal(MotionPolicy.ReducedMode, imported.Animations);
        Assert.False(imported.DisableEffectsOnBatteryOrRdp);

        using TempDirectory profile = new();
        edited.SaveConfig(profile.Path);
        Config reloaded = Config.LoadConfig(profile.Path);
        Assert.Equal(MotionPolicy.ReducedMode, reloaded.Animations);
        Assert.False(reloaded.DisableEffectsOnBatteryOrRdp);
    }

    [Fact]
    public void SettingsEditorOffersFourMotionModesBatteryRdpToggleResetAndLanguageSwitch()
    {
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable scope = AvaloniaLocator.EnterScope();
            AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
            TokenApplication.Bind();

            Config config = new()
            {
                Animations = MotionPolicy.ReducedMode,
                DisableEffectsOnBatteryOrRdp = false
            };
            using SettingsEditor editor = new(config);
            editor.IsAvailable = true;

            Assert.Equal(
                new[] { MotionPolicy.System, MotionPolicy.On, MotionPolicy.ReducedMode, MotionPolicy.Off },
                editor.AnimationsChoices.Select(choice => choice.Value).ToArray());
            Assert.Equal(new[] { "Auto", "Full", "Reduced", "Off" },
                editor.AnimationsChoices.Select(choice => choice.Label).ToArray());
            Assert.Equal(MotionPolicy.ReducedMode, editor.SelectedAnimations?.Value);
            Assert.False(editor.DisableEffectsOnBatteryOrRdp);

            ToggleSwitch batteryToggle = editor.FindControl<ToggleSwitch>("DisableEffectsOnBatteryOrRdpInput")!;
            Assert.NotNull(batteryToggle);
            Assert.False(batteryToggle.IsChecked);
            Assert.Contains("DisableEffectsOnBatteryOrRdpInput", editor.ResettableInputNames);

            // Language switch updates labels to German while preserving draft values.
            Texts.SetLanguage("de");
            Assert.Equal("Effekte", editor.EffectsTitleLabel);
            Assert.Equal("Bewegung", editor.AnimationsLabel);
            Assert.Equal("Effekte im Akkubetrieb/RDP aus", editor.DisableEffectsOnBatteryOrRdpLabel);
            Assert.Equal(new[] { "Auto", "Voll", "Reduziert", "Aus" },
                editor.AnimationsChoices.Select(choice => choice.Label).ToArray());
            Assert.Equal(MotionPolicy.ReducedMode, editor.SelectedAnimations?.Value);
            Assert.False(editor.DisableEffectsOnBatteryOrRdp);

            // Row reset restores only the targeted row to its default.
            ContextMenuEntry resetBattery = Assert.Single(
                editor.ComposeRowMenu(batteryToggle)!.ToModel().Entries,
                entry => entry.CommandId == SettingsRowMenu.Reset);
            Assert.True(resetBattery.Available, resetBattery.Reason);
            resetBattery.Invoke!();
            Assert.True(editor.DisableEffectsOnBatteryOrRdp);
            Assert.Equal(MotionPolicy.ReducedMode, editor.SelectedAnimations?.Value);

            // Interface section reset restores both Motion and Battery/RDP to defaults (Auto, true).
            editor.DisableEffectsOnBatteryOrRdp = false;
            editor.ResetDraft(SettingsEditor.SettingsResetScope.Interface);
            Assert.Equal(MotionPolicy.System, editor.SelectedAnimations?.Value);
            Assert.True(editor.DisableEffectsOnBatteryOrRdp);
        });
    }

    [Fact]
    public void EffectsLocalizationKeysExistAndAreTranslatedInAllBundledLanguagePacks()
    {
        string[] motionKeys =
        [
            "settings.effects.motion",
            "settings.effects.motion.hint",
            "settings.effects.motion.auto",
            "settings.effects.motion.full",
            "settings.effects.motion.reduced",
            "settings.effects.motion.off",
            "settings.effects.batteryRdp",
            "settings.effects.batteryRdp.hint",
        ];
        Assert.Equal(motionKeys.Order(StringComparer.Ordinal),
            EffectsMotionCatalog.Entries.Select(entry => entry.Key).Order(StringComparer.Ordinal));

        string[] keys = [.. motionKeys, "settings.effects.title"];
        foreach (string key in keys)
        {
            Assert.True(BuiltInCatalog.English.TryGetValue(key, out string? en) && !string.IsNullOrWhiteSpace(en), key);
            Assert.True(BuiltInCatalog.German.TryGetValue(key, out string? de) && !string.IsNullOrWhiteSpace(de), key);
        }

        string[] bundledCodes = Texts.BundledPackCodes().ToArray();
        Assert.Equal(10, bundledCodes.Length);

        foreach (string code in bundledCodes)
        {
            using Stream? stream = Texts.OpenBundledPack(code);
            Assert.NotNull(stream);
            using JsonDocument pack = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = false });
            JsonElement strings = pack.RootElement.GetProperty("strings");
            foreach (string key in keys)
            {
                Assert.True(strings.TryGetProperty(key, out JsonElement value), $"{code} is missing key {key}");
                string translated = value.GetString()!;
                Assert.False(string.IsNullOrWhiteSpace(translated), $"{code}/{key} is empty");
                Assert.NotEqual(BuiltInCatalog.English[key], translated);
            }
        }
    }

    private static void WithSavedMotionPolicy(Action test)
    {
        string? savedMotion = Environment.GetEnvironmentVariable("MEOWCHAN_MOTION");
        string? savedReduced = Environment.GetEnvironmentVariable("MEOWCHAN_REDUCED_MOTION");
        string savedSetting = MotionPolicy.Setting;
        bool savedOs = MotionPolicy.OsReduced;
        bool savedContrast = MotionPolicy.HighContrast;
        bool savedBattery = MotionPolicy.BatteryOrRdpConstrained;
        bool savedDisable = MotionPolicy.DisableEffectsOnBatteryOrRdp;
        try
        {
            test();
        }
        finally
        {
            Environment.SetEnvironmentVariable("MEOWCHAN_MOTION", savedMotion);
            Environment.SetEnvironmentVariable("MEOWCHAN_REDUCED_MOTION", savedReduced);
            MotionPolicy.SetSetting(savedSetting);
            MotionPolicy.SetOsReduced(savedOs);
            MotionPolicy.SetHighContrast(savedContrast);
            MotionPolicy.SetBatteryOrRdpConstrained(savedBattery);
            MotionPolicy.SetDisableEffectsOnBatteryOrRdp(savedDisable);
            CompositionMotion.ResetScrollTimestampForTests();
        }
    }

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}
