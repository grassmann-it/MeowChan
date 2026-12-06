using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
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
        Assert.Equal(WindowMaterialPause.PowerSaver, new WindowMaterialEnvironment(false, true, true, true).Pause(settings, fullscreen: false));
        Assert.Equal(WindowMaterialPause.Battery, new WindowMaterialEnvironment(false, false, true, true).Pause(settings, fullscreen: false));
        Assert.Equal(WindowMaterialPause.RemoteSession, new WindowMaterialEnvironment(false, false, false, true).Pause(settings, fullscreen: false));
        Assert.Equal(WindowMaterialPause.None, new WindowMaterialEnvironment(false, false, false, false).Pause(settings, fullscreen: false));

        var keepOnBattery = settings with { DisableOnBatteryOrRdp = false };
        Assert.Equal(WindowMaterialPause.None, new WindowMaterialEnvironment(false, false, true, true).Pause(keepOnBattery, fullscreen: false));
    }

    [Fact]
    public void ConfigDefaultsToAutomatic()
    {
        var config = new Config();
        Assert.Equal("Automatic", config.WindowMaterial);
        Assert.True(WindowMaterialPreferences.FromConfig(config).WantsBackdrop);
        Assert.Equal(WindowMaterialPreferences.OpacityDefault, config.WindowMaterialOpacity);
        Assert.True(config.WindowMaterialGrain);
        Assert.True(config.DisableEffectsOnBatteryOrRdp);
        Assert.Equal(WindowMaterialZones.TitleBar | WindowMaterialZones.Navigation | WindowMaterialZones.Popups,
            WindowMaterialPreferences.FromConfig(config).Zones);
    }

    [Theory]
    [InlineData("{}", "Automatic")]
    [InlineData("""{"PreferenceDefaultsRevision":3,"WindowMaterialOpacity":90}""", "Automatic")]
    [InlineData("""{"WindowMaterial":"Off"}""", "Off")]
    [InlineData("""{"PreferenceDefaultsRevision":3,"WindowMaterial":"Off"}""", "Off")]
    [InlineData("""{"WindowMaterial":"Acrylic"}""", "Acrylic")]
    [InlineData("""{"WindowMaterial":"Automatic"}""", "Automatic")]
    public void ExistingProfilesInheritAutomaticOnlyWithoutAStoredMode(string json, string expected)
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
            WindowMaterialZones.Docks | WindowMaterialZones.SettingsAndAbout);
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
    [InlineData("{}", "TitleBar, Navigation, Popups")]
    [InlineData("""{"WindowMaterialZones":" Docks, titleBAR, future, Docks "}""", "TitleBar, Docks")]
    [InlineData("""{"WindowMaterialZones":"None"}""", "None")]
    [InlineData("""{"WindowMaterialZones":"31"}""", "TitleBar, Navigation, Popups")]
    [InlineData("""{"WindowMaterialZones":null}""", "TitleBar, Navigation, Popups")]
    [InlineData("""{"WindowMaterialZones":{}}""", "TitleBar, Navigation, Popups")]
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

[Collection("Gallery viewer construction")]
public sealed class WindowMaterialEditorTests
{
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

            material.Update(preferences with { Zones = WindowMaterialZones.Docks | WindowMaterialZones.SettingsAndAbout, Grain = false },
                WindowMaterialZones.Docks);
            Assert.Same(chromeBrush, title.Background);
            Assert.Same(chromeBrush, navigation.Background);
            Assert.InRange(Assert.IsType<SolidColorBrush>(dock.Background).Color.A, (byte)204, (byte)254);
            Assert.Same(chromeBrush, settings.Background);
            Assert.Same(bodyBrush, content.Background);

            material.Update(preferences with { Zones = WindowMaterialZones.Popups });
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

    [Fact]
    public void PopupOnlyMaterialKeepsTheOwnerOpaqueAndRestoresAnOpenFlyoutWhenToggledOff() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter(overlayPopups: false);
        WindowMaterialPopups.Install();
        var opaque = new SolidColorBrush(Colors.Black);
        var anchor = new Button { Content = "Open", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        var root = new Grid { Background = opaque, Children = { anchor } };
        var window = new Window { Content = root, Background = opaque };
        window.Resources["Workspace.Background"] = opaque;
        window.Resources["Workspace.Text"] = Brushes.White;
        window.Resources["Workspace.Muted"] = Brushes.White;
        window.Resources["Workspace.Accent"] = Brushes.White;
        var flyout = new Flyout { Content = new TextBlock { Text = "Popup" } };
        try
        {
            using var material = new WindowMaterialPresentation(window, root, () => { }) { ReadEnvironment = static _ => default };
            window.Show();
            flyout.ShowAt(anchor);
            Dispatcher.UIThread.RunJobs();
            var plate = Assert.IsType<FlyoutPresenter>(Assert.Single(window.OpenedPopups).Child);
            var native = Assert.IsType<PopupRoot>(TopLevel.GetTopLevel(plate));
            IBrush? original = plate.Background;

            var preferences = new WindowMaterialPreferences(WindowMaterialMode.Automatic, 80, false, false, WindowMaterialZones.Popups);
            material.Update(preferences);
            native.PlatformImpl!.TransparencyLevelChanged!(WindowTransparencyLevel.AcrylicBlur);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(WindowTransparencyLevel.AcrylicBlur, material.State.Level);
            Assert.Equal(WindowTransparencyLevel.None, material.WindowLevel);
            Assert.Same(opaque, root.Background);
            Assert.InRange(Assert.IsType<SolidColorBrush>(plate.Background).Color.A, (byte)204, (byte)254);

            material.Update(preferences with { Zones = WindowMaterialZones.None });
            Assert.Same(original, plate.Background);
            Assert.Equal(WindowMaterialState.Opaque, material.State);
        }
        finally
        {
            flyout.Hide();
            window.Close();
        }
    });

    [Fact]
    public void PopupPlatesAreRecognizedWithoutTreatingMediaPreviewBordersAsChrome() => BooruComponentDispatcher.Run(() =>
    {
        Assert.True(WindowMaterialPopups.IsMaterialSurface(new FlyoutPresenter(), null));
        Assert.True(WindowMaterialPopups.IsMaterialSurface(new MenuFlyoutPresenter(), null));
        Assert.True(WindowMaterialPopups.IsMaterialSurface(new Border(), new ComboBox()));
        Assert.True(WindowMaterialPopups.IsMaterialSurface(new Border(), new MenuItem()));
        Assert.False(WindowMaterialPopups.IsMaterialSurface(new Border { Child = new Image() }, null));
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
            Assert.True(editor.WindowMaterialTitleBar);
            Assert.True(editor.WindowMaterialNavigation);
            Assert.True(editor.WindowMaterialPopups);
            Assert.False(editor.WindowMaterialDocks);
            Assert.False(editor.WindowMaterialSettingsAndAbout);
            editor.WindowMaterialTitleBar = false;
            editor.WindowMaterialDocks = true;
            Assert.Equal(WindowMaterialZones.Navigation | WindowMaterialZones.Docks | WindowMaterialZones.Popups, editor.WindowMaterialDraft.Zones);
            Assert.Equal(5, changes);
            Assert.Equal("Blur", config.WindowMaterial);
            Assert.Equal(87, config.WindowMaterialOpacity);
            Assert.Equal(WindowMaterialPreferences.DefaultZones, config.WindowMaterialZoneMask);

            editor.ShowWindowMaterialState(new WindowMaterialState(WindowTransparencyLevel.Transparent, Fallback: true));
            Assert.Equal("Active: Transparent (fallback)", editor.WindowMaterialStatus);
            editor.ShowWindowMaterialState(new WindowMaterialState(WindowTransparencyLevel.None, Pause: WindowMaterialPause.Battery));
            Assert.Equal("Opaque · Battery power", editor.WindowMaterialStatus);

            Texts.SetLanguage("de");
            Assert.Contains("Akkubetrieb", editor.WindowMaterialStatus);
            Assert.Equal("Material-Zonen", editor.WindowMaterialZonesLabel);
            Assert.Equal(new WindowMaterialPreferences(WindowMaterialMode.Blur, 95, false, false,
                WindowMaterialZones.Navigation | WindowMaterialZones.Docks | WindowMaterialZones.Popups), editor.WindowMaterialDraft);

            editor.CancelChanges();
            Assert.Equal(WindowMaterialPreferences.FromConfig(config), editor.WindowMaterialDraft);
            Assert.False(editor.HasUnsavedChanges);
        }
        finally { Texts.Initialize(); Texts.SetLanguage("en"); }
    });
}
