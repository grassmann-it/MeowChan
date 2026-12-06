using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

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
    [InlineData("Blur", "Mac", false, false, false, false, "AcrylicBlur,None")]
    [InlineData("Transparent", "Linux", false, false, false, true, "Transparent,None")]
    [InlineData("Transparent", "Linux", false, false, false, false, "None")]
    [InlineData("Automatic", "Windows", true, true, false, false, "Mica,AcrylicBlur,Blur,None")]
    [InlineData("Automatic", "Windows", false, true, false, false, "AcrylicBlur,Blur,None")]
    [InlineData("Automatic", "Windows", false, false, false, false, "Blur,None")]
    [InlineData("Automatic", "Mac", false, false, false, false, "AcrylicBlur,None")]
    [InlineData("Automatic", "Linux", false, false, true, false, "Blur,None")]
    [InlineData("Automatic", "Linux", false, false, false, false, "None")]
    [InlineData("MicaAlt", "Windows", true, true, false, false, "None")]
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
    public void UnavailableExplainsEachGrayedOutLevel()
    {
        var win11 = new WindowMaterialCapabilities(WindowMaterialPlatform.Windows, Windows11: true, WindowsAcrylic: true);
        var win10 = new WindowMaterialCapabilities(WindowMaterialPlatform.Windows);
        var mac = new WindowMaterialCapabilities(WindowMaterialPlatform.Mac);
        var linux = new WindowMaterialCapabilities(WindowMaterialPlatform.Linux, KWinBlur: true, X11Composited: true);
        var linuxPlain = new WindowMaterialCapabilities(WindowMaterialPlatform.Linux);
        var other = new WindowMaterialCapabilities(WindowMaterialPlatform.Other);

        Assert.Equal(WindowMaterialUnavailable.None, win11.Unavailable(WindowMaterialMode.Off));
        Assert.Equal(WindowMaterialUnavailable.LaterRelease, win11.Unavailable(WindowMaterialMode.MicaAlt));
        Assert.Equal(WindowMaterialUnavailable.Windows11, win10.Unavailable(WindowMaterialMode.Mica));
        Assert.Equal(WindowMaterialUnavailable.WindowsComposition, win10.Unavailable(WindowMaterialMode.Acrylic));
        Assert.Equal(WindowMaterialUnavailable.MacVibrancyOnly, mac.Unavailable(WindowMaterialMode.Mica));
        Assert.Equal(WindowMaterialUnavailable.None, mac.Unavailable(WindowMaterialMode.Blur));
        Assert.Equal(WindowMaterialUnavailable.NeedsKWin, linuxPlain.Unavailable(WindowMaterialMode.Blur));
        Assert.Equal(WindowMaterialUnavailable.NeedsCompositor, linuxPlain.Unavailable(WindowMaterialMode.Transparent));
        Assert.Equal(WindowMaterialUnavailable.None, linux.Unavailable(WindowMaterialMode.Blur));
        Assert.Equal(WindowMaterialUnavailable.Platform, other.Unavailable(WindowMaterialMode.Mica));
    }

    [Fact]
    public void PreferencesOnlyWantBackdropWhenNotOffAndNotFullyOpaque()
    {
        Assert.False(new WindowMaterialPreferences(WindowMaterialMode.Off, 80, true, true).WantsBackdrop);
        Assert.True(new WindowMaterialPreferences(WindowMaterialMode.Mica, 80, true, true).WantsBackdrop);
        Assert.False(new WindowMaterialPreferences(WindowMaterialMode.Mica, 100, true, true).WantsBackdrop);
        Assert.True(new WindowMaterialPreferences(WindowMaterialMode.Mica, 50, true, true).WantsBackdrop);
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
        Assert.Equal(WindowMaterialPause.ReduceTransparency,
            new WindowMaterialEnvironment(false, true, true, true, ReduceTransparency: true).Pause(settings, fullscreen: false));
        Assert.Equal(WindowMaterialPause.PowerSaver, new WindowMaterialEnvironment(false, true, true, true).Pause(settings, fullscreen: false));
        Assert.Equal(WindowMaterialPause.Battery, new WindowMaterialEnvironment(false, false, true, true).Pause(settings, fullscreen: false));
        Assert.Equal(WindowMaterialPause.RemoteSession, new WindowMaterialEnvironment(false, false, false, true).Pause(settings, fullscreen: false));
        Assert.Equal(WindowMaterialPause.None, new WindowMaterialEnvironment(false, false, false, false).Pause(settings, fullscreen: false));

        var keepOnBattery = settings with { DisableOnBatteryOrRdp = false };
        Assert.Equal(WindowMaterialPause.None, new WindowMaterialEnvironment(false, false, true, true).Pause(keepOnBattery, fullscreen: false));
    }

    [Fact]
    public void ConfigDefaultsAreOptInAndClampToConceptBounds()
    {
        var config = new Config();
        Assert.Equal("Off", config.WindowMaterial);
        Assert.Equal(WindowMaterialPreferences.OpacityDefault, config.WindowMaterialOpacity);
        Assert.True(config.WindowMaterialGrain);
        Assert.True(config.DisableEffectsOnBatteryOrRdp);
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
        var expected = new WindowMaterialPreferences(WindowMaterialMode.Blur, 87, true, false);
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
    [MemberData(nameof(BundledLanguagePackCompletenessTests.BundledCodes), MemberType = typeof(BundledLanguagePackCompletenessTests))]
    public void EveryWindowMaterialTextIsTranslatedInEachPack(string code)
    {
        using Stream stream = Texts.OpenBundledPack(code)!;
        using JsonDocument pack = JsonDocument.Parse(stream);
        JsonElement strings = pack.RootElement.GetProperty("strings");
        var keys = BuiltInCatalog.English.Keys.Where(key => key.StartsWith(WindowMaterialTexts.Prefix, StringComparison.Ordinal)).ToArray();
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

            var micaAlt = editor.WindowMaterialChoices.Single(choice => choice.Value == "MicaAlt");
            Assert.False(micaAlt.IsEnabled);
            editor.SelectedWindowMaterial = micaAlt;
            Assert.NotEqual(WindowMaterialMode.MicaAlt, editor.WindowMaterialDraft.Mode);

            int changes = 0;
            editor.WindowMaterialDraftChanged += () => changes++;
            editor.WindowMaterialOpacity = 95;
            editor.WindowMaterialGrain = false;
            editor.DisableEffectsOnBatteryOrRdp = false;
            Assert.Equal(3, changes);
            Assert.Equal(new WindowMaterialPreferences(WindowMaterialMode.Blur, 95, false, false), editor.WindowMaterialDraft);
            Assert.Equal("Blur", config.WindowMaterial);
            Assert.Equal(87, config.WindowMaterialOpacity);

            editor.ShowWindowMaterialState(new WindowMaterialState(WindowTransparencyLevel.Transparent, Fallback: true));
            Assert.Equal("Active: Transparent (fallback)", editor.WindowMaterialStatus);
            editor.ShowWindowMaterialState(new WindowMaterialState(WindowTransparencyLevel.None, Pause: WindowMaterialPause.Battery));
            Assert.Equal("Opaque · Battery power", editor.WindowMaterialStatus);

            Texts.SetLanguage("de");
            Assert.Contains("Akkubetrieb", editor.WindowMaterialStatus);
            Assert.Equal(new WindowMaterialPreferences(WindowMaterialMode.Blur, 95, false, false), editor.WindowMaterialDraft);

            editor.CancelChanges();
            Assert.Equal(WindowMaterialPreferences.FromConfig(config), editor.WindowMaterialDraft);
            Assert.False(editor.HasUnsavedChanges);
        }
        finally { Texts.Initialize(); Texts.SetLanguage("en"); }
    });
}
