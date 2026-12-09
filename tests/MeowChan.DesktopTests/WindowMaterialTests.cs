using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.Updates;

namespace MeowChan.DesktopTests;

public sealed class WindowMaterialTests
{
    [Theory]
    [InlineData("Off", "Windows", false, false, false, false, "None")]
    [InlineData("Mica", "Windows", true, true, false, false, "Mica,AcrylicBlur,Blur,None")]
    [InlineData("Mica", "Windows", false, true, false, false, "None")]
    [InlineData("Acrylic", "Windows", true, true, false, false, "AcrylicBlur,Blur,None")]
    [InlineData("Acrylic", "Windows", false, true, false, false, "AcrylicBlur,Blur,None")]
    [InlineData("Acrylic", "Windows", false, false, false, false, "None")]
    [InlineData("Blur", "Windows", false, true, false, false, "Blur,None")]
    [InlineData("Blur", "Mac", false, false, false, false, "Mica,AcrylicBlur,Blur")]
    [InlineData("Transparent", "Linux", false, false, false, true, "Transparent,None")]
    [InlineData("Transparent", "Linux", false, false, false, false, "None")]
    [InlineData("Automatic", "Windows", true, true, false, false, "Mica,AcrylicBlur,Blur")]
    [InlineData("Automatic", "Windows", false, true, false, false, "Mica,AcrylicBlur,Blur")]
    [InlineData("Automatic", "Windows", false, false, false, false, "Mica,AcrylicBlur,Blur")]
    [InlineData("Automatic", "Mac", false, false, false, false, "Mica,AcrylicBlur,Blur")]
    [InlineData("Automatic", "Linux", false, false, true, false, "Mica,AcrylicBlur,Blur")]
    [InlineData("Automatic", "Linux", false, false, false, false, "Mica,AcrylicBlur,Blur")]
    [InlineData("Automatic", "Other", false, false, false, false, "Mica,AcrylicBlur,Blur")]
    [InlineData("Mica", "Mac", false, false, false, false, "None")]
    [InlineData("Mica", "Linux", false, false, true, true, "None")]
    public void OrderedHintsHonorAvailability(string mode, string platform, bool windows11, bool acrylic, bool kwin, bool composited, string expected)
    {
        var capabilities = new WindowMaterialCapabilities(Enum.Parse<WindowMaterialPlatform>(platform), windows11, acrylic, kwin, composited);
        IReadOnlyList<WindowTransparencyLevel> hints = WindowMaterialPolicy.Hints(Enum.Parse<WindowMaterialMode>(mode), capabilities);
        Assert.Equal(expected, string.Join(",", hints));
    }

    [Fact]
    public void EffectiveLevelIgnoresUnrequestedTranslucency()
    {
        var mica = WindowMaterialPolicy.Hints(WindowMaterialMode.Mica, new WindowMaterialCapabilities(WindowMaterialPlatform.Windows, Windows11: true, WindowsAcrylic: true));
        Assert.Equal(WindowTransparencyLevel.Mica, WindowMaterialPolicy.EffectiveLevel(mica, WindowTransparencyLevel.Mica));
        Assert.Equal(WindowTransparencyLevel.None, WindowMaterialPolicy.EffectiveLevel(mica, WindowTransparencyLevel.Transparent));
        Assert.Equal(WindowTransparencyLevel.None, WindowMaterialPolicy.EffectiveLevel(mica, WindowTransparencyLevel.None));

        var transparent = WindowMaterialPolicy.Hints(WindowMaterialMode.Transparent, new WindowMaterialCapabilities(WindowMaterialPlatform.Linux, X11Composited: true));
        Assert.Equal(WindowTransparencyLevel.Transparent, WindowMaterialPolicy.EffectiveLevel(transparent, WindowTransparencyLevel.Transparent));
        Assert.Equal(WindowTransparencyLevel.None, WindowMaterialPolicy.EffectiveLevel(transparent, WindowTransparencyLevel.Mica));
    }

    [Fact]
    public void AutomaticReportsTheAchievedLevelOrOpaqueAndMacBlurStillUsesVibrancy()
    {
        var caps = new WindowMaterialCapabilities(WindowMaterialPlatform.Windows, Windows11: true, WindowsAcrylic: true);
        var hints = WindowMaterialPolicy.Hints(WindowMaterialMode.Automatic, caps);
        Assert.Equal(WindowTransparencyLevel.Mica, WindowMaterialPolicy.EffectiveLevel(hints, WindowTransparencyLevel.Mica));
        Assert.Equal(WindowTransparencyLevel.AcrylicBlur, WindowMaterialPolicy.EffectiveLevel(hints, WindowTransparencyLevel.AcrylicBlur));
        Assert.Equal(WindowTransparencyLevel.Blur, WindowMaterialPolicy.EffectiveLevel(hints, WindowTransparencyLevel.Blur));
        Assert.Equal(WindowTransparencyLevel.None, WindowMaterialPolicy.EffectiveLevel(hints, WindowTransparencyLevel.None));
        Assert.Equal(WindowTransparencyLevel.None, WindowMaterialPolicy.EffectiveLevel(hints, WindowTransparencyLevel.Transparent));

        var mac = new WindowMaterialCapabilities(WindowMaterialPlatform.Mac);
        var macBlur = WindowMaterialPolicy.Hints(WindowMaterialMode.Blur, mac);
        Assert.Same(WindowMaterialPolicy.Hints(WindowMaterialMode.Automatic, mac), macBlur);
        Assert.Equal(WindowTransparencyLevel.AcrylicBlur, WindowMaterialPolicy.PreferredLevel(WindowMaterialMode.Blur, mac.Platform, macBlur));
    }

    [Fact]
    public void UnavailableExplainsEachGrayedOutLevel()
    {
        var win11 = new WindowMaterialCapabilities(WindowMaterialPlatform.Windows, Windows11: true, WindowsAcrylic: true);
        var win10 = new WindowMaterialCapabilities(WindowMaterialPlatform.Windows);
        var mac = new WindowMaterialCapabilities(WindowMaterialPlatform.Mac);
        var linux = new WindowMaterialCapabilities(WindowMaterialPlatform.Linux, KWinBlur: true, X11Composited: true);
        var linuxPlain = new WindowMaterialCapabilities(WindowMaterialPlatform.Linux);
        var other = new WindowMaterialCapabilities(WindowMaterialPlatform.Other);

        Assert.Equal(WindowMaterialUnavailable.None, win11.Unavailable(WindowMaterialMode.Off));
        Assert.Equal(WindowMaterialUnavailable.Windows11, win10.Unavailable(WindowMaterialMode.Mica));
        Assert.Equal(WindowMaterialUnavailable.WindowsComposition, win10.Unavailable(WindowMaterialMode.Acrylic));
        Assert.Equal(WindowMaterialUnavailable.MacVibrancyOnly, mac.Unavailable(WindowMaterialMode.Mica));
        Assert.Equal(WindowMaterialUnavailable.None, mac.Unavailable(WindowMaterialMode.Blur));
        Assert.Equal(WindowMaterialUnavailable.NeedsKWin, linuxPlain.Unavailable(WindowMaterialMode.Blur));
        Assert.Equal(WindowMaterialUnavailable.NeedsCompositor, linuxPlain.Unavailable(WindowMaterialMode.Transparent));
        Assert.Equal(WindowMaterialUnavailable.None, linux.Unavailable(WindowMaterialMode.Blur));
        Assert.Equal(WindowMaterialUnavailable.Platform, other.Unavailable(WindowMaterialMode.Mica));
    }

    [Theory]
    [InlineData("Windows", false, false, false)]
    [InlineData("Windows", true, false, false)]
    [InlineData("Windows", true, true, true)]
    [InlineData("Mac", false, false, false)]
    [InlineData("Linux", false, false, false)]
    [InlineData("Other", false, false, false)]
    public void MicaAltRequiresWindows11Build22621(string platform, bool windows11, bool windowsMicaAlt, bool available)
    {
        var caps = new WindowMaterialCapabilities(Enum.Parse<WindowMaterialPlatform>(platform), Windows11: windows11,
            WindowsMicaAlt: windowsMicaAlt);
        Assert.Equal(available ? WindowMaterialUnavailable.None : WindowMaterialUnavailable.Windows11Build22621,
            caps.Unavailable(WindowMaterialMode.MicaAlt));
        Assert.Equal(available ? "Transparent,None" : "None", string.Join(",", WindowMaterialPolicy.Hints(WindowMaterialMode.MicaAlt, caps)));
    }

    [Fact]
    public void PreferencesOnlyWantBackdropWhenNotOffAndNotFullyOpaque()
    {
        Assert.False(new WindowMaterialPreferences(WindowMaterialMode.Off, 80, true, true).WantsBackdrop);
        Assert.True(new WindowMaterialPreferences(WindowMaterialMode.Mica, 80, true, true).WantsBackdrop);
        Assert.False(new WindowMaterialPreferences(WindowMaterialMode.Mica, 100, true, true).WantsBackdrop);
        Assert.True(new WindowMaterialPreferences(WindowMaterialMode.Mica, 50, true, true).WantsBackdrop);
        Assert.False(new WindowMaterialPreferences(WindowMaterialMode.Automatic, 80, true, true, WindowMaterialZones.None).WantsBackdrop);
    }

    [Theory]
    [InlineData(" micaALT ", "MicaAlt")]
    [InlineData("2", "Off")]
    [InlineData(null, "Off")]
    [InlineData("bogus", "Off")]
    [InlineData("", "Off")]
    public void ParseOnlyAcceptsNamedModes(string? input, string expected) =>
        Assert.Equal(expected, WindowMaterialPreferences.Parse(input).ToString());

    [Fact]
    public void EnvironmentPausesFullscreenContrastSaverThenBatteryOrRemote()
    {
        var settings = new WindowMaterialPreferences(WindowMaterialMode.Mica, 80, true, DisableOnBatteryOrRdp: true);
        Assert.Equal(WindowMaterialPause.Fullscreen, new WindowMaterialEnvironment(false, false, false, false).Pause(settings, fullscreen: true));
        Assert.Equal(WindowMaterialPause.HighContrast, new WindowMaterialEnvironment(true, true, true, true).Pause(settings, fullscreen: false));
        Assert.Equal(WindowMaterialPause.ReducedTransparency,
            new WindowMaterialEnvironment(false, true, true, true, ReducedTransparency: true).Pause(settings, fullscreen: false));
        Assert.Equal(WindowMaterialPause.PowerSaver, new WindowMaterialEnvironment(false, true, true, true).Pause(settings, fullscreen: false));
        Assert.Equal(WindowMaterialPause.Battery, new WindowMaterialEnvironment(false, false, true, true).Pause(settings, fullscreen: false));
        Assert.Equal(WindowMaterialPause.RemoteSession, new WindowMaterialEnvironment(false, false, false, true).Pause(settings, fullscreen: false));
        Assert.Equal(WindowMaterialPause.None, new WindowMaterialEnvironment(false, false, false, false).Pause(settings, fullscreen: false));

        var keepOnBattery = settings with { DisableOnBatteryOrRdp = false };
        Assert.Equal(WindowMaterialPause.None, new WindowMaterialEnvironment(false, false, true, true).Pause(keepOnBattery, fullscreen: false));
    }

    [Fact]
    public void ConfigDefaultsToOff()
    {
        var config = new Config();
        Assert.Equal("Off", config.WindowMaterial);
        Assert.False(WindowMaterialPreferences.FromConfig(config).WantsBackdrop);
        Assert.Equal(WindowMaterialPreferences.OpacityDefault, config.WindowMaterialOpacity);
        Assert.True(config.WindowMaterialPauseDuringActivity);
        Assert.Equal(WindowMaterialPreferences.RestoreDelayDefault, config.WindowMaterialRestoreDelayMs);
        Assert.True(config.WindowMaterialGrain);
        Assert.True(config.DisableEffectsOnBatteryOrRdp);
        Assert.Equal(WindowMaterialZones.TitleBar | WindowMaterialZones.Navigation, WindowMaterialPreferences.FromConfig(config).Zones);
    }

    [Theory]
    [InlineData("{}", "Off")]
    [InlineData("""{"PreferenceDefaultsRevision":3,"WindowMaterialOpacity":90}""", "Off")]
    [InlineData("""{"WindowMaterial":"Off"}""", "Off")]
    [InlineData("""{"PreferenceDefaultsRevision":3,"WindowMaterial":"Off"}""", "Off")]
    [InlineData("""{"WindowMaterial":"Acrylic"}""", "Acrylic")]
    [InlineData("""{"WindowMaterial":"Automatic"}""", "Automatic")]
    [InlineData("""{"PreferenceDefaultsRevision":3,"WindowMaterial":"Automatic"}""", "Automatic")]
    public void ExistingProfilesInheritOffUnlessTheyHaveAStoredMode(string json, string expected)
    {
        Config config = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.Config)!;
        Assert.Equal(expected, config.WindowMaterial);
        Config fullCopy = new(), settingsCopy = new();
        fullCopy.CopyFrom(config);
        settingsCopy.CopySettingsFieldsFrom(config);
        Config roundTrip = JsonSerializer.Deserialize(JsonSerializer.Serialize(config, ConfigJsonContext.Default.Config), ConfigJsonContext.Default.Config)!;
        Config portable = SettingsTransfer.Export(config, "1.2.0").Deserialize(ConfigJsonContext.Default.Config)!;
        foreach (Config copy in new[] { config.Clone(), fullCopy, settingsCopy, roundTrip, portable })
            Assert.Equal(expected, copy.WindowMaterial);
    }

    [Theory]
    [InlineData("""{"WindowMaterial":" micaALT ","WindowMaterialOpacity":0,"WindowMaterialGrain":false}""", "MicaAlt", 50, false)]
    [InlineData("""{"WindowMaterial":"2","WindowMaterialOpacity":101}""", "Off", 100, true)]
    [InlineData("""{"WindowMaterial":{}}""", "Off", 80, true)]
    public void ConfigNormalizesInvalidMaterialWithoutInvalidatingTheProfile(string json, string mode, int opacity, bool grain)
    {
        Config config = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.Config)!;
        Assert.Equal(mode, config.WindowMaterial);
        Assert.Equal(opacity, config.WindowMaterialOpacity);
        Assert.Equal(grain, config.WindowMaterialGrain);
    }

    [Fact]
    public void MaterialSurvivesAllConfigCopiesAndPortableExport()
    {
        var expected = new WindowMaterialPreferences(WindowMaterialMode.Blur, 87, true, false,
            WindowMaterialZones.Docks | WindowMaterialZones.SettingsAndAbout, PauseDuringActivity: false, RestoreDelayMs: 650);
        Config source = new();
        expected.ApplyTo(source);
        Config fullCopy = new(), settingsCopy = new();
        fullCopy.CopyFrom(source);
        settingsCopy.CopySettingsFieldsFrom(source);
        Config serialized = JsonSerializer.Deserialize(JsonSerializer.Serialize(source, ConfigJsonContext.Default.Config), ConfigJsonContext.Default.Config)!;
        Config portable = SettingsTransfer.Export(source, "1.2.0").Deserialize(ConfigJsonContext.Default.Config)!;
        foreach (Config copy in new[] { source.Clone(), fullCopy, settingsCopy, serialized, portable })
            Assert.Equal(expected, WindowMaterialPreferences.FromConfig(copy));
    }

    [Theory]
    [InlineData("{}", "TitleBar, Navigation")]
    [InlineData("""{"WindowMaterialZones":" Docks, titleBAR, future, Docks "}""", "TitleBar, Docks")]
    [InlineData("""{"WindowMaterialZones":"None"}""", "None")]
    [InlineData("""{"WindowMaterialZones":"31"}""", "TitleBar, Navigation")]
    [InlineData("""{"WindowMaterialZones":null}""", "TitleBar, Navigation")]
    [InlineData("""{"WindowMaterialZones":{}}""", "TitleBar, Navigation")]
    // Popups was a zone in earlier builds; the stored token still loads and has no effect.
    [InlineData("""{"WindowMaterialZones":"TitleBar, Navigation, Popups"}""", "TitleBar, Navigation")]
    [InlineData("""{"WindowMaterialZones":"Docks, Popups"}""", "Docks")]
    [InlineData("""{"WindowMaterialZones":"Popups"}""", "TitleBar, Navigation")]
    public void ZoneSelectionNormalizesAndRoundTrips(string json, string expected)
    {
        Config config = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.Config)!;
        Assert.Equal(expected, config.WindowMaterialZones);
        string serialized = JsonSerializer.Serialize(config, ConfigJsonContext.Default.Config);
        Assert.Equal(expected, JsonSerializer.Deserialize(serialized, ConfigJsonContext.Default.Config)!.WindowMaterialZones);
    }

    [Fact]
    public void ContrastSafeAlphaTurnsOffMaterialAtFullOpacityAndNeverUnderfillsTheFloor()
    {
        var full = new WindowMaterialPreferences(WindowMaterialMode.Mica, 100, true, true);
        Assert.Equal((byte)255, WindowMaterialPolicy.ContrastSafeAlpha(Colors.Black, full, Colors.White));

        var half = new WindowMaterialPreferences(WindowMaterialMode.Mica, 50, false, true);
        byte alpha = WindowMaterialPolicy.ContrastSafeAlpha(Colors.Black, half, Colors.White);
        Assert.InRange(alpha, (byte)128, (byte)255);

        // Grain widens the effective backdrop range, so it may raise (never lower) the required opacity.
        byte grainy = WindowMaterialPolicy.ContrastSafeAlpha(Colors.Black, half with { Grain = true }, Colors.White);
        Assert.True(grainy >= alpha, "grain must not reduce the required opacity");
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData(1.00, 100)]
    [InlineData(0.72, 72)]
    [InlineData(0.90, 90)]
    [InlineData(0.905, 91)]
    [InlineData(0.10, 72)]
    [InlineData(double.NaN, 0)]
    public void ThemeTintHintIsAFloorInWholePercentAndOneMeansFullyOpaque(double? hint, int percent) =>
        Assert.Equal(percent, WindowMaterialPolicy.HintPercent(hint));

    [Fact]
    public void ThemeTintHintCanOnlyMakeTheTintMoreOpaqueNeverLess()
    {
        var slider = new WindowMaterialPreferences(WindowMaterialMode.Mica, 60, false, true);
        Assert.Equal(90, WindowMaterialPolicy.WithThemeHint(slider, 0.90).Opacity);
        Assert.Equal(72, WindowMaterialPolicy.WithThemeHint(slider, 0.72).Opacity);
        // No hint leaves the user's slider alone; an explicit maximum asks for an opaque surface.
        Assert.Equal(60, WindowMaterialPolicy.WithThemeHint(slider, null).Opacity);
        Assert.Equal(100, WindowMaterialPolicy.WithThemeHint(slider, 1.0).Opacity);
        Assert.Equal(slider with { Opacity = 95 }, WindowMaterialPolicy.WithThemeHint(slider with { Opacity = 95 }, 0.80));
    }

    [Fact]
    public void AnOpaqueThemeHintTurnsTheMaterialOffAndNamesTheReason()
    {
        var slider = new WindowMaterialPreferences(WindowMaterialMode.Mica, 60, false, true);
        var opaque = WindowMaterialPolicy.WithThemeHint(slider, 1.0);
        Assert.Equal(100, opaque.Opacity);
        Assert.False(opaque.WantsBackdrop, "a fully opaque tint leaves no backdrop to show");
        WindowMaterialTint tint = WindowMaterialPolicy.DescribeTint(slider, 1.0, 255);
        Assert.Equal(WindowMaterialTintReason.ThemeHint, tint.Reason);
        Assert.Equal(100, tint.HintPercent);
        // Without a hint the slider value is the painted tint and nothing is named.
        WindowMaterialTint plain = WindowMaterialPolicy.DescribeTint(slider, null, (byte)Math.Round(0.60 * 255));
        Assert.Equal(WindowMaterialTintReason.None, plain.Reason);
    }

    [Fact]
    public void ContrastGateRejectsHalfOpaqueDarkTintAndKeepsEightyPercent()
    {
        Color background = Color.Parse("#101014"), text = Color.Parse("#F2F1F6");
        var half = new WindowMaterialPreferences(WindowMaterialMode.Mica, 50, false, true);
        var eighty = half with { Opacity = 80 };
        Assert.True(WindowMaterialPolicy.ContrastSafeAlpha(background, half, text) > (byte)Math.Round(0.50 * 255), "50 % is raised");
        Assert.Equal((byte)204, WindowMaterialPolicy.ContrastSafeAlpha(background, eighty, text));
    }

    [Theory]
    [InlineData("#101014", "#F2F1F6")]
    [InlineData("#EFECE6", "#1A1A1A")]
    [InlineData("#202020", "#FFFFFF")]
    public void TheRuntimeAlphaIsNeverMoreGenerousThanTheWorstCaseGate(string background, string foreground)
    {
        var settings = new WindowMaterialPreferences(WindowMaterialMode.Mica, 50, false, true);
        byte alpha = WindowMaterialPolicy.ContrastSafeAlpha(Color.Parse(background), settings, Color.Parse(foreground));
        Assert.True(ContrastRules.WorstCaseComposite(foreground, background, alpha / 255d) >= ContrastRules.MaterialMinimum - 0.05);
    }

    [Theory]
    [InlineData("#101014", "#F2F1F6", false)]
    [InlineData("#101014", "#F2F1F6", true)]
    [InlineData("#EFECE6", "#1A1A1A", false)]
    [InlineData("#EFECE6", "#1A1A1A", true)]
    public void TheRuntimeAlphaAndThePublicGateAgreeOnEveryPalette(string background, string foreground, bool grain)
    {
        // The paint path and the published gate read the same interval, so the alpha the runtime picks is exactly the
        // lowest one the public gate accepts.
        var settings = new WindowMaterialPreferences(WindowMaterialMode.Mica, 50, grain, true);
        byte alpha = WindowMaterialPolicy.ContrastSafeAlpha(Color.Parse(background), settings, Color.Parse(foreground));
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Workspace.Background"] = background, ["Workspace.Text"] = foreground,
            ["Workspace.Muted"] = foreground, ["Workspace.Accent"] = foreground,
        };
        Assert.Empty(ContrastRules.CheckMaterial(values, alpha / 255d, grain));
        // The runtime never paints below the slider, so a lower alpha is only comparable when it is still above the floor.
        int floor = (int)Math.Round(settings.Opacity * 255 / 100d);
        if (alpha - 1 >= floor)
            Assert.NotEmpty(ContrastRules.CheckMaterial(values, (alpha - 1) / 255d, grain));
    }

    [Fact]
    public void AForegroundOfTheTintsOwnColourIsRefusedAtEveryOpacity()
    {
        // The foreground lies inside the interval the tint reaches, so a backdrop of its own colour meets it at 1:1.
        // No opacity can rescue that palette; the runtime paints it opaque and the gate says so.
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Workspace.Background"] = "#757575", ["Workspace.Text"] = "#757575",
            ["Workspace.Muted"] = "#757575", ["Workspace.Accent"] = "#757575",
        };
        foreach (double opacity in new[] { 0.0, 0.5, 0.8, 1.0 })
            Assert.NotEmpty(ContrastRules.CheckMaterial(values, opacity));
        var settings = new WindowMaterialPreferences(WindowMaterialMode.Mica, 50, false, true);
        Assert.Equal((byte)255, WindowMaterialPolicy.ContrastSafeAlpha(Color.Parse("#757575"), settings, Color.Parse("#757575")));
    }

    [Fact]
    public void TheGrainDemandsMoreOpacityThanThePlainTint()
    {
        // The grain layer widens the interval the tint reaches, so it can only raise the required opacity.
        Color background = Color.Parse("#101014"), text = Color.Parse("#F2F1F6");
        var plain = new WindowMaterialPreferences(WindowMaterialMode.Mica, 50, false, true);
        var grainy = plain with { Grain = true };
        byte withoutGrain = WindowMaterialPolicy.ContrastSafeAlpha(background, plain, text);
        byte withGrain = WindowMaterialPolicy.ContrastSafeAlpha(background, grainy, text);
        Assert.True(withGrain >= withoutGrain, "grain must not reduce the required opacity");
        Assert.True(ContrastRules.MinimumMaterialPercent(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["Workspace.Background"] = "#101014", ["Workspace.Text"] = "#F2F1F6",
                ["Workspace.Muted"] = "#F2F1F6", ["Workspace.Accent"] = "#F2F1F6",
            }, grain: true) >= 62);
    }

    [Theory]
    [InlineData(60, null, 153, (int)WindowMaterialTintReason.None)]
    [InlineData(60, 0.90, 230, (int)WindowMaterialTintReason.ThemeHint)]
    [InlineData(60, 0.80, 240, (int)WindowMaterialTintReason.Legibility)]
    public void TintDescriptionNamesWhyThePaintedTintIsMoreOpaqueThanTheSlider(int slider, double? hint, int alpha, int reasonValue)
    {
        WindowMaterialTintReason reason = (WindowMaterialTintReason)reasonValue;
        var settings = new WindowMaterialPreferences(WindowMaterialMode.Mica, slider, false, true);
        WindowMaterialTint tint = WindowMaterialPolicy.DescribeTint(settings, hint, (byte)alpha);
        Assert.Equal(reason, tint.Reason);
        Assert.Equal((int)Math.Round(alpha * 100 / 255d), tint.Percent);
    }

    [Fact]
    public void ReducedTransparencyPausesMaterialAfterHighContrastAndBeforePowerSaving()
    {
        var settings = new WindowMaterialPreferences(WindowMaterialMode.Mica, 80, true, true);
        Assert.Equal(WindowMaterialPause.ReducedTransparency, new WindowMaterialEnvironment(false, true, true, true, ReducedTransparency: true).Pause(settings, fullscreen: false));
        Assert.Equal(WindowMaterialPause.HighContrast, new WindowMaterialEnvironment(true, false, false, false, ReducedTransparency: true).Pause(settings, fullscreen: false));
        Assert.Equal(WindowMaterialPause.None, new WindowMaterialEnvironment(false, false, false, false).Pause(settings, fullscreen: false));
        // Even when "disable on battery/RDP" is off the OS accessibility signal wins.
        Assert.Equal(WindowMaterialPause.ReducedTransparency,
            new WindowMaterialEnvironment(false, false, false, false, true).Pause(settings with { DisableOnBatteryOrRdp = false }, fullscreen: false));
    }

    [Fact]
    public void StatusNamesReducedTransparencyAsTheReasonForTheOpaqueSubstitute()
    {
        Texts.SetLanguage("en");
        var settings = new WindowMaterialPreferences(WindowMaterialMode.Mica, 80, true, true);
        string status = WindowMaterialTexts.Status(settings, new WindowMaterialState(WindowTransparencyLevel.None, Pause: WindowMaterialPause.ReducedTransparency));
        Assert.Equal(Texts.T("settings.windowMaterial.opaque") + " · " + Texts.T("settings.windowMaterial.pause.ReducedTransparency"), status);
    }

    [Fact]
    public void StatusAppendsTheTintReasonOnlyWhenTheTintWasRaised()
    {
        Texts.SetLanguage("en");
        var settings = new WindowMaterialPreferences(WindowMaterialMode.Mica, 60, false, true);
        var state = new WindowMaterialState(WindowTransparencyLevel.Mica);
        string plain = WindowMaterialTexts.Status(settings, state, new WindowMaterialTint(60, WindowMaterialTintReason.None));
        Assert.Equal(plain, WindowMaterialTexts.Status(settings, state));
        Assert.Equal(plain + " · " + Texts.T("settings.windowMaterial.tint.themeHint", 90),
            WindowMaterialTexts.Status(settings, state, new WindowMaterialTint(90, WindowMaterialTintReason.ThemeHint, 90)));
        Assert.EndsWith(Texts.T("settings.windowMaterial.tint.legibility", 75),
            WindowMaterialTexts.Status(settings, state, new WindowMaterialTint(75, WindowMaterialTintReason.Legibility)));
        // An unavailable backend keeps its own reason; the tint note never competes with it.
        Assert.DoesNotContain("90", WindowMaterialTexts.Status(settings,
            new WindowMaterialState(WindowTransparencyLevel.None, WindowMaterialUnavailable.NeedsKWin), new WindowMaterialTint(90, WindowMaterialTintReason.ThemeHint)));
    }

    [Fact]
    public void MaterialZonesStayChromeOnlyAndNeverCoverTheViewerOrVideoSurface()
    {
        // The theme tint hint reaches only these chrome zones; the viewer and video surfaces are not a material zone.
        Assert.Equal(new[] { "None", "TitleBar", "Navigation", "Docks", "SettingsAndAbout" },
            Enum.GetNames<WindowMaterialZones>());
    }

    [Theory]
    [MemberData(nameof(BundledLanguagePackCompletenessTests.BundledCodes), MemberType = typeof(BundledLanguagePackCompletenessTests))]
    public void EveryWindowMaterialTextIsTranslatedInEachPack(string code)
    {
        using Stream stream = Texts.OpenBundledPack(code)!;
        using JsonDocument pack = JsonDocument.Parse(stream);
        JsonElement strings = pack.RootElement.GetProperty("strings");
        var keys = BuiltInCatalog.English.Keys.Where(key => key.StartsWith(WindowMaterialTexts.Prefix, StringComparison.Ordinal)
            || key.StartsWith("perf.windowMaterial.", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(keys);
        foreach (string key in keys)
        {
            Assert.False(string.IsNullOrWhiteSpace(strings.GetProperty(key).GetString()));
            Assert.False(string.IsNullOrWhiteSpace(BuiltInCatalog.German[key]));
        }
    }
}

[Collection("Localization")]
public sealed class WindowMaterialStatusLocalizationTests
{
    public static IEnumerable<object[]> Languages() =>
        new[] { "en", "de" }.Concat(Texts.BundledPackCodes()).Select(code => new object[] { code });

    [Theory]
    [MemberData(nameof(Languages))]
    public void PausedStatusUsesTheActiveLanguagesTextForEveryReason(string code)
    {
        string previousLanguage = Texts.Language;
        Texts.Initialize();
        try
        {
            Texts.SetLanguage(code);
            Assert.Equal(code, Texts.Language);
            var settings = new WindowMaterialPreferences(WindowMaterialMode.Blur, 80, true, true);
            string opaque = Texts.T(WindowMaterialTexts.Prefix + "opaque");
            foreach (WindowMaterialPause pause in Enum.GetValues<WindowMaterialPause>())
            {
                if (pause == WindowMaterialPause.None) continue;
                string key = WindowMaterialTexts.Prefix + "pause." + pause;
                string? reason = Texts.Own(key);
                Assert.False(string.IsNullOrWhiteSpace(reason), $"Missing {code} text for {key}");
                Assert.NotEqual(key, reason);
                var state = new WindowMaterialState(WindowTransparencyLevel.None, Pause: pause);
                Assert.Equal($"{opaque} · {reason}", WindowMaterialTexts.Status(settings, state));
            }
        }
        finally { Texts.SetLanguage(previousLanguage); }
    }
}

[Collection("Gallery viewer construction")]
public sealed class WindowMaterialEditorTests
{
    private static readonly WindowMaterialCapabilities MicaAltCapabilities = new(WindowMaterialPlatform.Windows,
        Windows11: true, WindowsAcrylic: true, WindowsMicaAlt: true);

    private sealed class RecordingBackdrop : IWindowMaterialBackdrop
    {
        internal List<bool> DarkMode { get; } = [];
        internal bool Succeeds { get; set; } = true;
        internal int Clears { get; private set; }

        public bool TryApplyMicaAlt(Window window, bool dark)
        {
            Assert.Equal(WindowTransparencyLevel.Transparent, window.TransparencyLevelHint[0]);
            Assert.Equal(WindowTransparencyLevel.Transparent, window.ActualTransparencyLevel);
            DarkMode.Add(dark);
            return Succeeds;
        }

        public void ClearMicaAlt(Window window) => Clears++;
    }

    [Fact]
    public void MainWindowRestoresMaterialOnlyAfterTheLastVideoBecomesInvisible() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var temp = new TempDirectory();
        string profile = Path.Combine(temp.Path, "profile");
        new Config
        {
            DownloadPath = Path.Combine(temp.Path, "downloads"), DownloadsPaused = true, FirstRunSetupVersion = 1,
            Language = "en", AutomaticUpdateChecks = false, WorkspaceMode = "Advanced",
            WindowMaterial = "Automatic", WindowMaterialZones = "TitleBar", WindowMaterialGrain = false,
            WindowMaterialPauseDuringActivity = false, DisableEffectsOnBatteryOrRdp = false,
        }.SaveConfig(profile);
        await using var host = new DesktopSessionHost(profile, [],
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
        await using var main = new MainWindow(host)
        {
            ProfileRegistryPath = Path.Combine(temp.Path, "profiles.json"), Classes = { MotionPolicy.OffClass },
        };
        // Keep the presentation owned by MainWindow and supply a neutral environment to its existing test seam.
        const BindingFlags instancePrivate = BindingFlags.Instance | BindingFlags.NonPublic;
        FieldInfo presentationField = typeof(MainWindow).GetField("_windowMaterial", instancePrivate)!;
        var material = Assert.IsType<WindowMaterialPresentation>(presentationField.GetValue(main));
        Func<bool, WindowMaterialEnvironment> readEnvironment = static _ => default;
        typeof(WindowMaterialPresentation).GetProperty(nameof(WindowMaterialPresentation.ReadEnvironment), instancePrivate)!
            .SetValue(material, readEnvironment);

        main.Show();
        main.PlatformImpl!.Activated?.Invoke();
        await main.StartupTimingRestoreTask.WaitAsync(TimeSpan.FromSeconds(10));

        main.Resources["Workspace.Background"] = Brushes.Black;
        main.Resources["Workspace.Panel"] = Brushes.Black;
        main.Resources["Workspace.Text"] = Brushes.White;
        main.Resources["Workspace.Muted"] = Brushes.White;
        main.Resources["Workspace.Accent"] = Brushes.White;
        var title = main.FindControl<Border>("WorkspaceTitleBarFrame")!;
        var root = main.FindControl<Grid>("WorkspaceRoot")!;
        var image = new Image();
        var inlineHost = new Grid { Children = { image } };
        var galleryHost = new Grid { IsVisible = false };
        Grid.SetRow(inlineHost, 1);
        Grid.SetRow(galleryHost, 1);
        root.Children.Add(inlineHost);
        root.Children.Add(galleryHost);

        await using var inlineVideo = new GalleryVideoPlayer();
        await using var galleryVideo = new GalleryVideoPlayer();
        bool softwareVideo = OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();
        try
        {
            AssertMaterial();
            if (softwareVideo)
            {
                inlineHost.Children.Add(inlineVideo);
                Assert.True(inlineVideo.IsEffectivelyVisible);
                AssertMaterial();
                inlineHost.Children.Remove(inlineVideo);
            }
            image.IsVisible = false;
            ChangeNativeVideo(() => inlineHost.Children.Add(inlineVideo), visible: true);
            AssertOpaque();

            galleryHost.Children.Add(galleryVideo);
            ChangeNativeVideo(() => galleryHost.IsVisible = true, visible: true);
            ChangeNativeVideo(() => inlineHost.Children.Remove(inlineVideo), visible: false);
            Dispatcher.UIThread.RunJobs();
            AssertOpaque();

            ChangeNativeVideo(() => galleryHost.IsVisible = false, visible: false);
            image.IsVisible = true;
            AssertOpaque();
            AssertMaterial();

            ChangeNativeVideo(() => galleryHost.IsVisible = true, visible: true);
            AssertOpaque();
            ChangeNativeVideo(() => galleryVideo.IsVisible = false, visible: false);
            AssertMaterial();
        }
        finally
        {
            inlineHost.Children.Remove(inlineVideo);
            galleryHost.Children.Remove(galleryVideo);
            root.Children.Remove(inlineHost);
            root.Children.Remove(galleryHost);
        }

        void ChangeNativeVideo(Action change, bool visible)
        {
            change();
            // Software-video platforms still exercise the shell's native-surface handoff with the same notifications.
            if (softwareVideo) main.ChangeWindowMaterialVideoCount(visible);
        }

        void AssertOpaque()
        {
            Assert.True(title.IsEffectivelyVisible);
            Assert.Equal(new WindowMaterialState(WindowTransparencyLevel.None, Pause: WindowMaterialPause.Video), material.State);
            Assert.Equal([WindowTransparencyLevel.None], main.TransparencyLevelHint);
            Assert.Equal(byte.MaxValue, Assert.IsAssignableFrom<ISolidColorBrush>(root.Background).Color.A);
        }

        void AssertMaterial()
        {
            Dispatcher.UIThread.RunJobs();
            main.PlatformImpl!.TransparencyLevelChanged!(WindowTransparencyLevel.AcrylicBlur);
            Dispatcher.UIThread.RunJobs();
            Assert.True(title.IsEffectivelyVisible);
            Assert.Equal(new WindowMaterialState(WindowTransparencyLevel.AcrylicBlur, Fallback: true), material.State);
            // Automatic requests this chain on every platform, regardless of optional native capabilities.
            Assert.Equal([WindowTransparencyLevel.Mica, WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur],
                main.TransparencyLevelHint);
            Assert.InRange(Assert.IsType<SolidColorBrush>(title.Background).Color.A, (byte)204, (byte)254);
            Assert.Same(Brushes.Transparent, root.Background);
        }
    });

    [Fact]
    public void MicaAltReappliesAfterAvaloniaChangesAndClearsDuringVideoAndWhenDisabled() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        var opaque = new SolidColorBrush(Colors.Black);
        var chrome = new Border { Background = opaque };
        var video = new Border { Background = opaque };
        var root = new Grid { Background = opaque, Children = { chrome, video } };
        var window = new Window { Content = root, RequestedThemeVariant = ThemeVariant.Light };
        window.Resources["Workspace.Background"] = Brushes.Black;
        window.Resources["Workspace.Text"] = Brushes.White;
        window.Resources["Workspace.Muted"] = Brushes.White;
        window.Resources["Workspace.Accent"] = Brushes.White;
        var backdrop = new RecordingBackdrop();
        try
        {
            using var material = new WindowMaterialPresentation(window, root, () => { }, new WindowMaterialSurface(WindowMaterialZones.TitleBar, chrome))
            {
                Backdrop = backdrop, ReadCapabilities = static () => MicaAltCapabilities, ReadEnvironment = static _ => default,
            };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var impl = window.PlatformImpl!;
            impl.TransparencyLevelChanged!(WindowTransparencyLevel.Transparent);
            var settings = new WindowMaterialPreferences(WindowMaterialMode.MicaAlt, 80, false, false, WindowMaterialZones.TitleBar);
            material.Update(settings);

            Assert.Equal(new WindowMaterialState(WindowTransparencyLevel.Transparent, MicaAlt: true), material.State);
            Assert.Equal(new[] { false }, backdrop.DarkMode);
            Assert.InRange(Assert.IsType<SolidColorBrush>(chrome.Background).Color.A, (byte)204, (byte)254);
            Assert.Same(opaque, video.Background);

            impl.Deactivated!();
            Dispatcher.UIThread.RunJobs();
            impl.Activated!();
            Dispatcher.UIThread.RunJobs();
            impl.ScalingChanged!(1.5);
            Dispatcher.UIThread.RunJobs();
            impl.TransparencyLevelChanged!(WindowTransparencyLevel.None);
            impl.TransparencyLevelChanged!(WindowTransparencyLevel.Transparent);
            Dispatcher.UIThread.RunJobs();
            window.RequestedThemeVariant = ThemeVariant.Dark;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { false, false, false, false, false, true }, backdrop.DarkMode);

            material.Update(settings, videoVisible: true);
            Assert.Equal(1, backdrop.Clears);
            Assert.Equal(new WindowMaterialState(WindowTransparencyLevel.None, Pause: WindowMaterialPause.Video), material.State);
            Assert.Equal([WindowTransparencyLevel.None], window.TransparencyLevelHint);
            Assert.Same(opaque, chrome.Background);
            Assert.Same(opaque, root.Background);

            material.Update(settings);
            Assert.Equal(WindowTransparencyLevel.Transparent, window.TransparencyLevelHint[0]);
            impl.TransparencyLevelChanged!(WindowTransparencyLevel.Transparent);
            Dispatcher.UIThread.RunJobs();
            Assert.True(material.State.MicaAlt);

            material.Update(settings with { Mode = WindowMaterialMode.Off });
            Assert.Equal(2, backdrop.Clears);
            Assert.Equal(WindowMaterialState.Opaque, material.State);
            Assert.Same(opaque, chrome.Background);
            Assert.Same(opaque, video.Background);
            Assert.Same(opaque, root.Background);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedMicaAltUsesAvaloniaMicaAndPublishesFallback(bool failOnReapply) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        var opaque = new SolidColorBrush(Colors.Black);
        var chrome = new Border { Background = opaque };
        var root = new Grid { Background = opaque, Children = { chrome } };
        var window = new Window { Content = root, RequestedThemeVariant = ThemeVariant.Dark };
        window.Resources["Workspace.Background"] = opaque;
        window.Resources["Workspace.Text"] = Brushes.White;
        window.Resources["Workspace.Muted"] = Brushes.White;
        window.Resources["Workspace.Accent"] = Brushes.White;
        var backdrop = new RecordingBackdrop { Succeeds = failOnReapply };
        try
        {
            using var material = new WindowMaterialPresentation(window, root, () => { }, new WindowMaterialSurface(WindowMaterialZones.TitleBar, chrome))
            {
                Backdrop = backdrop, ReadCapabilities = static () => MicaAltCapabilities, ReadEnvironment = static _ => default,
            };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var impl = window.PlatformImpl!;
            impl.TransparencyLevelChanged!(WindowTransparencyLevel.Transparent);
            var settings = new WindowMaterialPreferences(WindowMaterialMode.MicaAlt, 80, false, false, WindowMaterialZones.TitleBar);
            material.Update(settings);
            if (failOnReapply)
            {
                Assert.True(material.State.MicaAlt);
                backdrop.Succeeds = false;
                impl.ScalingChanged!(1.5);
                Dispatcher.UIThread.RunJobs();
            }
            Assert.Equal(1, backdrop.Clears);
            Assert.Equal(WindowTransparencyLevel.Mica, window.TransparencyLevelHint[0]);
            Assert.Equal(new WindowMaterialState(WindowTransparencyLevel.None, Fallback: true), material.State);
            Assert.Same(opaque, chrome.Background);

            impl.TransparencyLevelChanged!(WindowTransparencyLevel.Mica);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new WindowMaterialState(WindowTransparencyLevel.Mica, Fallback: true), material.State);
            Assert.Equal(failOnReapply ? 2 : 1, backdrop.DarkMode.Count);
            Assert.NotSame(opaque, chrome.Background);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ActiveMaterialOnlyPaintsSelectedVisibleSurfacesAndRestoresTheirBrushes() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        var bodyBrush = new SolidColorBrush(Colors.Black);
        var chromeBrush = new SolidColorBrush(Color.FromRgb(25, 28, 32));
        var title = new Border { Background = chromeBrush };
        var navigation = new Border { Background = chromeBrush };
        var dock = new Border { Background = chromeBrush };
        var settings = new Border { Background = chromeBrush };
        var content = new Border { Background = bodyBrush };
        var root = new Grid { Background = bodyBrush, Children = { title, navigation, dock, settings, content } };
        var window = new Window { Content = root, Background = bodyBrush, RequestedThemeVariant = ThemeVariant.Dark };
        window.Resources["Workspace.Background"] = bodyBrush;
        window.Resources["Workspace.Text"] = Brushes.White;
        window.Resources["Workspace.Muted"] = Brushes.White;
        window.Resources["Workspace.Accent"] = Brushes.White;
        try
        {
            using var material = new WindowMaterialPresentation(window, root, () => { },
                new(WindowMaterialZones.TitleBar, title), new(WindowMaterialZones.Navigation, navigation),
                new(WindowMaterialZones.Docks, dock), new(WindowMaterialZones.SettingsAndAbout, settings))
                { ReadEnvironment = static _ => default };
            window.Show();
            var preferences = new WindowMaterialPreferences(WindowMaterialMode.Automatic, 80, true, false);
            material.Update(preferences);
            window.PlatformImpl!.TransparencyLevelChanged!(WindowTransparencyLevel.AcrylicBlur);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(WindowTransparencyLevel.AcrylicBlur, material.WindowLevel);
            Assert.IsType<DrawingBrush>(title.Background);
            Assert.Same(title.Background, navigation.Background);
            Assert.Same(chromeBrush, dock.Background);
            Assert.Same(chromeBrush, settings.Background);
            Assert.Same(bodyBrush, content.Background);

            material.Update(preferences, activityPause: WindowMaterialPause.Scrolling);
            Assert.Equal(new WindowMaterialState(WindowTransparencyLevel.None, Pause: WindowMaterialPause.Scrolling), material.State);
            Assert.Equal([WindowTransparencyLevel.None], window.TransparencyLevelHint);
            Assert.Equal(bodyBrush.Color, Assert.IsType<SolidColorBrush>(title.Background).Color);
            Assert.Same(title.Background, navigation.Background);
            Assert.Same(bodyBrush, root.Background);
            Assert.Same(bodyBrush, content.Background);

            material.Update(preferences with { PauseDuringActivity = false }, activityPause: WindowMaterialPause.Playback);
            window.PlatformImpl!.TransparencyLevelChanged!(WindowTransparencyLevel.AcrylicBlur);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(WindowMaterialPause.None, material.State.Pause);
            Assert.Equal(WindowTransparencyLevel.AcrylicBlur, material.WindowLevel);
            Assert.IsType<DrawingBrush>(title.Background);

            material.Update(preferences with { Zones = WindowMaterialZones.Docks | WindowMaterialZones.SettingsAndAbout, Grain = false },
                WindowMaterialZones.Docks);
            Assert.Same(chromeBrush, title.Background);
            Assert.Same(chromeBrush, navigation.Background);
            Assert.InRange(Assert.IsType<SolidColorBrush>(dock.Background).Color.A, (byte)204, (byte)254);
            Assert.Same(chromeBrush, settings.Background);
            Assert.Same(bodyBrush, content.Background);

            material.Update(preferences with { Zones = WindowMaterialZones.None });
            Assert.Equal(WindowTransparencyLevel.None, material.WindowLevel);
            Assert.Equal([WindowTransparencyLevel.None], window.TransparencyLevelHint);
            Assert.Same(chromeBrush, dock.Background);
            Assert.Same(bodyBrush, root.Background);

            material.Update(preferences);
            window.PlatformImpl!.TransparencyLevelChanged!(WindowTransparencyLevel.AcrylicBlur);
            Dispatcher.UIThread.RunJobs();
            window.PlatformImpl!.TransparencyLevelChanged!(WindowTransparencyLevel.None);
            Dispatcher.UIThread.RunJobs();
            Assert.True(material.State.Fallback);
            Assert.Same(chromeBrush, title.Background);
            Assert.Same(bodyBrush, root.Background);
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FlyoutsStayOpaqueWhileChromeMaterialIsActive(bool openBeforeMaterial) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter(overlayPopups: false);
        var opaque = new SolidColorBrush(Colors.Black);
        var chrome = new SolidColorBrush(Color.FromRgb(25, 28, 32));
        var title = new Border { Background = chrome };
        var navigation = new Border { Background = chrome };
        var anchor = new Button { Content = "Open", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        var root = new Grid { Background = opaque, Children = { title, navigation, anchor } };
        var window = new Window { Content = root, Background = opaque };
        window.Resources["Workspace.Background"] = opaque;
        window.Resources["Workspace.Text"] = Brushes.White;
        window.Resources["Workspace.Muted"] = Brushes.White;
        window.Resources["Workspace.Accent"] = Brushes.White;
        var flyout = new Flyout { Content = new TextBlock { Text = "Popup" }, FlyoutPresenterClasses = { "gallery-overflow" } };
        try
        {
            using var material = new WindowMaterialPresentation(window, root, () => { },
                new(WindowMaterialZones.TitleBar, title), new(WindowMaterialZones.Navigation, navigation))
                { ReadEnvironment = static _ => default };
            window.Show();
            flyout.ShowAt(anchor);
            Dispatcher.UIThread.RunJobs();
            IBrush? themed = Assert.IsType<FlyoutPresenter>(Assert.Single(window.OpenedPopups).Child).Background;
            Assert.Equal(byte.MaxValue, Assert.IsAssignableFrom<ISolidColorBrush>(themed).Color.A);
            if (!openBeforeMaterial)
            {
                flyout.Hide();
                Dispatcher.UIThread.RunJobs();
            }

            // The legacy Popups bit in a stored list is ignored; only chrome zones receive material.
            var preferences = new WindowMaterialPreferences(WindowMaterialMode.Automatic, 80, true, false,
                WindowMaterialPreferences.ParseZones("TitleBar, Navigation, Popups"));
            Assert.Equal(WindowMaterialPreferences.DefaultZones, preferences.Zones);
            material.Update(preferences);
            window.PlatformImpl!.TransparencyLevelChanged!(WindowTransparencyLevel.AcrylicBlur);
            Dispatcher.UIThread.RunJobs();
            if (!openBeforeMaterial)
            {
                flyout.ShowAt(anchor);
                Dispatcher.UIThread.RunJobs();
            }
            Assert.Equal(WindowTransparencyLevel.AcrylicBlur, material.WindowLevel);
            Assert.IsType<DrawingBrush>(title.Background);

            var plate = Assert.IsType<FlyoutPresenter>(Assert.Single(window.OpenedPopups).Child);
            var native = Assert.IsType<PopupRoot>(TopLevel.GetTopLevel(plate));
            Assert.Same(themed, plate.Background);
            Assert.Equal(byte.MaxValue, Assert.IsAssignableFrom<ISolidColorBrush>(plate.Background).Color.A);
            // Avalonia composites transparent rounded corners around the opaque flyout plate.
            Assert.Equal([WindowTransparencyLevel.Transparent], native.TransparencyLevelHint);
        }
        finally
        {
            flyout.Hide();
            window.Close();
        }
    });

    [Fact]
    public void WindowsMonitorReadsOnceAndPublishesTheSameSampleToEveryPresentation() => BooruComponentDispatcher.Run(() =>
    {
        bool reduceTransparency = false;
        int reads = 0;
        var monitor = new WindowMaterialWindowsMonitor(() =>
        {
            reads++;
            return reduceTransparency;
        });
        List<bool> first = [], second = [];
        void RefreshFirst() => first.Add(monitor.ReduceTransparency);
        void RefreshSecond() => second.Add(monitor.ReduceTransparency);

        monitor.Subscribe(RefreshFirst);
        monitor.Subscribe(RefreshSecond);
        try
        {
            Assert.Equal(1, reads);
            Assert.False(monitor.ReduceTransparency);
            reduceTransparency = true;
            monitor.Poll();
            Assert.Equal(2, reads);
            Assert.True(Assert.Single(first));
            Assert.True(Assert.Single(second));

            monitor.Unsubscribe(RefreshFirst);
            reduceTransparency = false;
            monitor.Poll();
            Assert.Equal(3, reads);
            Assert.Single(first);
            Assert.Equal(new[] { true, false }, second);
        }
        finally
        {
            monitor.Unsubscribe(RefreshFirst);
            monitor.Unsubscribe(RefreshSecond);
        }
        monitor.Poll();
        Assert.Equal(3, reads);
    });

    [Fact]
    public void DraftTracksChangesAndUnavailableModesStayUnselectable() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        TokenApplication.Bind();
        Texts.Initialize();
        Texts.SetLanguage("en");
        try
        {
            Config config = new() { WindowMaterial = "Blur", WindowMaterialOpacity = 87, WindowMaterialGrain = true, DisableEffectsOnBatteryOrRdp = true };
            using SettingsEditor editor = new(config) { IsAvailable = true };

            // The saved mode stays in the draft even when the current machine cannot render it.
            Assert.Equal(WindowMaterialMode.Blur, editor.WindowMaterialDraft.Mode);
            Assert.Equal(87, editor.WindowMaterialDraft.Opacity);
            Assert.True(editor.WindowMaterialChoices.Single(choice => choice.Value == "Automatic").IsEnabled);

            var micaAlt = editor.WindowMaterialChoices.Single(choice => choice.Value == "MicaAlt");
            Assert.Equal(WindowMaterialSystem.SupportsMicaAlt, micaAlt.IsEnabled);
            var unavailable = micaAlt.IsEnabled
                ? new SettingsEditor.WindowMaterialChoice(WindowMaterialMode.MicaAlt, WindowMaterialUnavailable.Windows11Build22621)
                : micaAlt;
            Assert.False(unavailable.IsEnabled);
            Assert.Equal("Mica Alt (experimental)", unavailable.Content);
            Assert.Equal("Requires Windows 11 build 22621 or later", AutomationProperties.GetHelpText(unavailable));
            editor.SelectedWindowMaterial = unavailable;
            Assert.NotEqual(WindowMaterialMode.MicaAlt, editor.WindowMaterialDraft.Mode);

            int changes = 0;
            editor.WindowMaterialDraftChanged += () => changes++;
            editor.WindowMaterialOpacity = 95;
            editor.WindowMaterialGrain = false;
            editor.DisableEffectsOnBatteryOrRdp = false;
            Assert.Equal(3, changes);
            Assert.Equal(new WindowMaterialPreferences(WindowMaterialMode.Blur, 95, false, false), editor.WindowMaterialDraft);
            Assert.True(editor.WindowMaterialTitleBar);
            Assert.True(editor.WindowMaterialNavigation);
            Assert.False(editor.WindowMaterialDocks);
            Assert.False(editor.WindowMaterialSettingsAndAbout);
            editor.WindowMaterialTitleBar = false;
            editor.WindowMaterialDocks = true;
            Assert.Equal(WindowMaterialZones.Navigation | WindowMaterialZones.Docks, editor.WindowMaterialDraft.Zones);
            Assert.Equal(5, changes);
            Assert.Equal("Blur", config.WindowMaterial);
            Assert.Equal(87, config.WindowMaterialOpacity);
            Assert.Equal(WindowMaterialPreferences.DefaultZones, config.WindowMaterialZoneMask);

            editor.ShowWindowMaterialState(new WindowMaterialState(WindowTransparencyLevel.Transparent, Fallback: true));
            Assert.Equal("Active: Transparent (fallback)", editor.WindowMaterialStatus);
            var micaAltSettings = editor.WindowMaterialDraft with { Mode = WindowMaterialMode.MicaAlt };
            Assert.Equal("Active: Mica Alt (experimental)", WindowMaterialTexts.Status(micaAltSettings,
                new(WindowTransparencyLevel.Transparent, MicaAlt: true)));
            Assert.Equal("Active: System Mica (fallback)", WindowMaterialTexts.Status(micaAltSettings,
                new(WindowTransparencyLevel.Mica, Fallback: true)));
            Assert.Equal("Opaque · Video visible", WindowMaterialTexts.Status(micaAltSettings,
                new(WindowTransparencyLevel.None, Pause: WindowMaterialPause.Video)));
            editor.ShowWindowMaterialState(new WindowMaterialState(WindowTransparencyLevel.None, Pause: WindowMaterialPause.Battery));
            Assert.Equal("Opaque · Battery power", editor.WindowMaterialStatus);

            Texts.SetLanguage("de");
            Assert.Contains("Akkubetrieb", editor.WindowMaterialStatus);
            Assert.Equal("Material-Zonen", editor.WindowMaterialZonesLabel);
            Assert.Equal(new WindowMaterialPreferences(WindowMaterialMode.Blur, 95, false, false,
                WindowMaterialZones.Navigation | WindowMaterialZones.Docks), editor.WindowMaterialDraft);

            editor.CancelChanges();
            Assert.Equal(WindowMaterialPreferences.FromConfig(config), editor.WindowMaterialDraft);
            Assert.False(editor.HasUnsavedChanges);
        }
        finally { Texts.Initialize(); Texts.SetLanguage("en"); }
    });
}
