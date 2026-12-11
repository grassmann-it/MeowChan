using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using MeowChan.Desktop;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class DesignTokenContractTests
{
    private const string Envelope = """
        {"format":"meowchan-theme","version":2,"tokens":1,"base":"Dark",
         "meta":{"id":"example.test","name":"Test","version":"1.0.0"},CONTENT}
        """;

    [Theory]
    [InlineData(true, "#E9E7E3 #F6F5F2 #EEECE8 #FFFFFF #FFFFFF #FFFFFF")]
    [InlineData(false, "#131315 #1A1A1D #212125 #2A2A2F #323238 #323238")]
    public void BuiltInElevationAndTextContrastMatchTheDesign(bool light, string fills)
    {
        ThemeTokenTheme theme = light ? ThemeTokenTheme.Light : ThemeTokenTheme.Dark;
        ElevationTokens elevation = DesignTokenCatalog.BuiltIn(theme).Elevation;
        ElevationSurfaceTokens[] surfaces = Enum.GetValues<ElevationLevel>().Select(elevation.Surface).ToArray();
        Assert.Equal(fills.Split(' ').Select(Color.Parse), surfaces.Select(surface => surface.Fill));
        Assert.Equal(elevation.E2, elevation.E2MaterialFallback);
        Assert.Equal(ElevationLevel.E2, Assert.Single(surfaces.Where(surface => surface.MaterialCapable)).Level);
        Assert.All(surfaces[..4], surface => Assert.Equal(default, surface.Shadow));
        Assert.Equal(24d, elevation.E4ShadowSpec.Blur);
        Assert.Equal(48d, elevation.E5ShadowSpec.Blur);
        Assert.Equal(115, elevation.E5Scrim.A);
        Assert.Equal(light ? 0 : 36, elevation.E4Contour.A);
        Assert.True(ThemeTokenResolver.Resolve(null, theme).Accepted);
    }

    [Fact]
    public void CatalogSharesKeysAndVersionsWithXaml() => BooruComponentDispatcher.Run(() =>
    {
        XElement root = XDocument.Load(PathFromHere("Desktop/Theming/DesignTokens.axaml")).Root!;
        XName key = XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml");
        static IEnumerable<string> Keys(XElement element, XName key) =>
            element.Elements().Where(child => child.Attribute(key) != null).Select(child => (string)child.Attribute(key)!);

        Assert.Equal(DesignTokenKeys.SharedKeys.Order(), Keys(root, key).Order());
        foreach (XElement variant in root.Elements().Single(child => child.Name.LocalName == "ResourceDictionary.ThemeDictionaries").Elements())
            Assert.Equal(DesignTokenKeys.ThemeVariantKeys.Order(), Keys(variant, key).Order());

        ResolvedDesignTokens tokens = DesignTokenCatalog.BuiltIn(ThemeTokenTheme.Dark);
        Assert.Equal(DesignTokenContract.TokenCatalogVersion, tokens.CatalogVersion);
        Assert.Equal(new[] { 11d, 12, 13, 13, 15, 18, 24 }, tokens.Typography.AllRoles().Select(role => role.SizeDip));
        Assert.Equal(new[] { 14d, 16, 18, 18, 20, 24, 32 }, tokens.Typography.AllRoles().Select(role => role.LineHeightDip));
        Assert.Equal(FontWeight.Normal, tokens.Typography.Caption.Weight);
        Assert.Equal(FontWeight.SemiBold, tokens.Typography.Title.Weight);
        Assert.All(tokens.Typography.AllRoles(), role => Assert.False(role.ItalicAllowed));
        Assert.Equal("tnum", tokens.Typography.TabularFeatures);
        Assert.Equal(new[] { 0, 80, 150, 240 }, Enum.GetValues<MotionRole>().Select(tokens.Motion.EnterMs));
        Assert.Equal(105, tokens.Motion.ExitMs(MotionRole.Normal));
        Assert.Equal((0.2, 0d, 0d, 1d), (tokens.Motion.Easing.X1, tokens.Motion.Easing.Y1, tokens.Motion.Easing.X2, tokens.Motion.Easing.Y2));
        Assert.Equal(8d, tokens.Motion.DockShiftDip);
        Assert.Equal((40d, 40d, 24d), (tokens.Layout.BandTitleBar, tokens.Layout.BandFooter, tokens.Layout.BandStatusBar));
        Assert.Equal((28d, 32d, 40d), (tokens.Layout.RowHeightCompact, tokens.Layout.RowHeightNormal, tokens.Layout.RowHeightComfortable));
        Assert.Equal(3d, DesignTokenBounds.SelectionBarWidthDip);
        Assert.Equal(3d, tokens.AccentRole.SelectionBarWidthDip);

        var published = new ResourceDictionary();
        DesignTokenRuntime.WriteResources(published, tokens);
        Assert.Equal(3d, published[DesignTokenKeys.AccentSelectionBarWidth]);
        Assert.Equal(new Avalonia.Thickness(3, 0, 0, 0), published[DesignTokenKeys.AccentSelectionBarLeft]);
        Assert.Equal(new Avalonia.Thickness(0, 3, 0, 0), published[DesignTokenKeys.AccentSelectionBarTop]);
        Assert.Equal(new Avalonia.Thickness(0, 0, 3, 0), published[DesignTokenKeys.AccentSelectionBarRight]);
        Assert.Equal(new Avalonia.Thickness(0, 0, 0, 2), published[DesignTokenKeys.AccentSelectionBarBottom]);
        Assert.Equal(new Avalonia.Thickness(1, 1, 1, 3), published[DesignTokenKeys.AccentSelectionBarSegment]);
        Assert.Equal(new Avalonia.Thickness(3, 1, 1, 1), published[DesignTokenKeys.AccentSelectionBarCard]);
        Assert.Equal(new Avalonia.Thickness(9, 4, 12, 4), published["Workspace.Inset.ListItem"]);
        Assert.Equal(0.05d, published[DesignTokenKeys.MediaTileHoverTint]);
        Assert.Equal(20d, published[DesignTokenKeys.MediaBadgeSize]);
        Assert.Equal(6d, published[DesignTokenKeys.MediaBadgeInset]);
        Assert.Equal(12d, published[DesignTokenKeys.MediaBadgeIconSize]);
        Assert.Equal(0.55d, published[DesignTokenKeys.MediaFilmstripDimOpacity]);
        Assert.Equal(0.82d, published[DesignTokenKeys.DropZoneIdleOpacity]);
        Assert.Equal(0.75d, published[DesignTokenKeys.ViewerBackdropSmallStageFactor]);
        Assert.Equal(480d, published[DesignTokenKeys.ViewerBackdropSmallStageMaxWidth]);
    });

    [Fact]
    public void PersonalOverridesAndSystemSignalsKeepTheirPrecedence()
    {
        ThemeTokenDocument document = Parse("""
            "elevation":{"profile":"subtle"},"typography":{"scale":1.1},"motion":{"scale":0.5},
            "shape":{"scale":1.5},"density":{"scale":0.80},"surface":{"tintHint":0.8}
            """).Document!;
        var personal = new PersonalDesignOverrides(ElevationProfile: ElevationProfile.Standard, TypePersonalScale: 1.5, MotionScale: 1.5);
        ResolvedDesignTokens resolved = ThemeTokenResolver.Resolve(document, ThemeTokenTheme.Dark, personal).Tokens!;
        Assert.Equal(19.5, resolved.Typography.Body.SizeDip);
        Assert.Equal(ElevationProfile.Standard, resolved.Elevation.Profile);
        Assert.Equal(300, resolved.Motion.SlowMs);
        Assert.Equal(210, resolved.Motion.ExitMs(MotionRole.Slow));
        Assert.Equal(TimeSpan.Zero, resolved.Motion.Effective(MotionRole.Slow, motionOff: true));
        Assert.Equal(0d, resolved.Shape.OuterDip);
        Assert.Equal(0d, resolved.Shape.BandDip);
        Assert.Equal(6d, resolved.Shape.ControlDip);
        Assert.Equal(28d, resolved.Layout.ControlHeightCompact);
        Assert.Equal(0.8, DesignTokenContract.PhysicalHairlineDip(1.25));
        Assert.Equal(1d / 1.5, DesignTokenContract.PhysicalHairlineDip(1.5));

        ResolvedDesignTokens accessible = ThemeTokenResolver.Resolve(document, ThemeTokenTheme.Dark, personal,
            new SystemDesignSignals(ReducedMotion: true, ReducedTransparency: true, HighContrast: true)).Tokens!;
        Assert.Equal(19.5, accessible.Typography.Body.SizeDip);
        Assert.Equal(1d, accessible.Elevation.SurfaceTintHint!.Value);
        Assert.Equal(ElevationProfile.Flat, accessible.Elevation.Profile);
        Assert.Equal(default, accessible.Elevation.E4Shadow);
        Assert.All(Enum.GetValues<MotionRole>(), role => Assert.Equal(TimeSpan.Zero, accessible.Motion.Effective(role, motionOff: false)));
    }

    [Theory]
    [InlineData("\"motion\":{\"scale\":\"80ms\"}", ThemeTokenDiagnosticCode.InvalidType, "motion.scale")]
    [InlineData("\"typography\":{\"scale\":1.51}", ThemeTokenDiagnosticCode.OutOfRange, "typography.scale")]
    [InlineData("\"motion\":{\"scale\":1,\"scale\":0}", ThemeTokenDiagnosticCode.DuplicateKey, "motion.scale")]
    [InlineData("\"elevation\":{\"e2\":\"#70222222\"}", ThemeTokenDiagnosticCode.NonOpaqueColor, "elevation.e2")]
    [InlineData("\"elevation\":{\"e2\":\"{palette.missing}\"}", ThemeTokenDiagnosticCode.MissingReference, "elevation.e2")]
    [InlineData("\"palette\":{\"a\":\"{palette.b}\",\"b\":\"{palette.a}\"}", ThemeTokenDiagnosticCode.AliasCycle, "palette.a")]
    [InlineData("\"palette\":{\"a\":\"#131315\",\"b\":\"{palette.a}\",\"c\":\"{palette.b}\",\"d\":\"{palette.c}\",\"e\":\"{palette.d}\"}", ThemeTokenDiagnosticCode.AliasCycle, "palette.a")]
    [InlineData("\"shape\":{\"outerRadius\":0}", ThemeTokenDiagnosticCode.OuterChromeForbidden, "shape.outerRadius")]
    [InlineData("\"elevation\":{\"e3.shadow\":4}", ThemeTokenDiagnosticCode.ElevationShadowForbidden, "elevation.e3.shadow")]
    public void InvalidDocumentsFailWithATokenPath(string content, ThemeTokenDiagnosticCode code, string path)
    {
        ThemeTokenParseResult parsed = Parse(content);
        Assert.False(parsed.Success);
        Assert.Null(parsed.Document);
        Assert.Contains(parsed.Errors, item => item.Code == code && item.TokenPath == path);
    }

    [Fact]
    public void NativeFilesRoundTripAndV1SeedsSurviveMapping()
    {
        byte[] example = File.ReadAllBytes(PathFromHere("docs/theming/theme-v2.example.json"));
        ThemeTokenParseResult parsed = ThemeTokenDocumentFile.Parse(example);
        Assert.True(parsed.Success, string.Join("; ", parsed.Diagnostics));
        ThemeTokenDocument document = parsed.Document!;
        Assert.Equal("example.neutral", document.Meta.Id);
        foreach (ThemeTokenTheme theme in Enum.GetValues<ThemeTokenTheme>())
            Assert.True(ThemeTokenResolver.Resolve(document, theme).Accepted);

        byte[] canonical = ThemeTokenDocumentFile.SerializeV2(document);
        ThemeTokenParseResult reparsed = ThemeTokenDocumentFile.Parse(canonical);
        Assert.True(reparsed.Success);
        Assert.Equal(canonical, ThemeTokenDocumentFile.SerializeV2(reparsed.Document!));

        byte[] previous = """{"format":"meowchan-theme","version":1,"name":"Ocean","base":"Dark","seeds":{"Workspace.Accent":"#82B3FF"}}"""u8.ToArray();
        ThemeTokenDocument historic = ThemeTokenDocumentFile.Parse(previous).Document!;
        Assert.Equal(1, historic.SourceFormatVersion);
        Assert.Equal(ThemeFile.Parse(previous).Overrides, ThemeTokenResolver.Resolve(historic, ThemeTokenTheme.Dark).ColorOverrides);
        Assert.False(historic.HasVariant(ThemeTokenTheme.Light));
        Assert.True(ThemeTokenResolver.Resolve(historic, ThemeTokenTheme.Light).Accepted);
    }

    [Fact]
    public void UnsupportedVersionsAndByteOrEntryLimitsAreRejected()
    {
        string source = Envelope.Replace(",CONTENT", "", StringComparison.Ordinal);
        foreach (var (field, code) in new[] { ("version", ThemeTokenDiagnosticCode.UnsupportedFormatVersion), ("tokens", ThemeTokenDiagnosticCode.UnsupportedTokenCatalogVersion) })
        {
            using JsonDocument document = JsonDocument.Parse(source);
            string changed = source.Replace($"\"{field}\":{document.RootElement.GetProperty(field).GetInt32()}", $"\"{field}\":99", StringComparison.Ordinal);
            Assert.Equal(code, Assert.Single(ThemeTokenDocumentFile.Parse(Encoding.UTF8.GetBytes(changed)).Errors).Code);
        }
        int maximumBytes = DesignTokenBounds.ThemeFileLimitKiBDefault * 1024;
        Assert.True(ThemeTokenDocumentFile.Parse(Encoding.UTF8.GetBytes(source.PadRight(maximumBytes))).Success);
        Assert.Equal(ThemeTokenDiagnosticCode.TooLarge,
            Assert.Single(ThemeTokenDocumentFile.Parse(Encoding.UTF8.GetBytes(source.PadRight(maximumBytes + 1))).Errors).Code);

        int limit = DesignTokenBounds.ThemeTokenMaxEntriesMinimum;
        string palette = string.Join(',', Enumerable.Range(0, limit + 1).Select(index => $"\"color{index}\":\"#131315\""));
        Assert.Contains(Parse("\"palette\":{" + palette + "}", limit).Errors, error => error.Code == ThemeTokenDiagnosticCode.TooManyEntries);
    }

    [Fact]
    public void PublicationIsAtomicAndAnUnchangedPreferenceKeepsTheSameSnapshot() => BooruComponentDispatcher.Run(() =>
    {
        var resources = new ResourceDictionary();
        var runtime = new ThemeRuntimeHost(resources, ThemePaletteTests.Base(ThemeTokenTheme.Dark), ThemePaletteTests.Base(ThemeTokenTheme.Light));
        var personal = new PersonalDesignOverrides(MotionScale: 1.5);
        Assert.True(runtime.TryApplyConfiguration(null, ThemeColorOverrides.Empty, personal, SystemDesignSignals.None, out _));
        var published = Assert.IsType<ResourceDictionary>(Assert.Single(resources.MergedDictionaries));
        var dark = Assert.IsType<ResourceDictionary>(published.ThemeDictionaries[ThemeVariant.Dark]);
        Assert.Equal(300d, Assert.IsType<double>(dark[DesignTokenKeys.MotionSlowMs]));
        var transitions = Assert.IsType<Transitions>(dark[DesignTokenKeys.MotionNormalOpacity]);
        Assert.Equal(TimeSpan.FromMilliseconds(225), Assert.IsType<DoubleTransition>(Assert.Single(transitions)).Duration);
        Assert.Equal(TimeSpan.FromMilliseconds(210), Assert.IsType<TimeSpan>(dark[DesignTokenKeys.MotionSlowExitDuration]));
        ResolvedDesignTokens? before = runtime.CurrentTokens(ThemeTokenTheme.Dark);

        Assert.True(runtime.TryApplyConfiguration(null, ThemeColorOverrides.Empty, personal, SystemDesignSignals.None, out _));
        Assert.Same(before, runtime.CurrentTokens(ThemeTokenTheme.Dark));
        Assert.Same(published, Assert.Single(resources.MergedDictionaries));
        ThemeTokenDocument bad = ThemeTokenDocumentFile.Parse("""
            {"format":"meowchan-theme","version":2,"tokens":1,"meta":{"id":"example.test","name":"Test","version":"1.0.0"},
             "variants":{"Dark":{"elevation":{"e0":"#151515"}},"Light":{"elevation":{"e0":"#1D1C1A"}}}}
            """u8.ToArray()).Document!;
        Assert.False(runtime.TryApplyConfiguration(bad, ThemeColorOverrides.Empty, personal, SystemDesignSignals.None, out _));
        Assert.Same(before, runtime.CurrentTokens(ThemeTokenTheme.Dark));
        Assert.Same(published, Assert.Single(resources.MergedDictionaries));
    });

    [Fact]
    public void InstallationReadsTheOsMotionSignalAndRepublishesPublishedResourcesWhenItChanges() => BooruComponentDispatcher.Run(() =>
    {
        const BindingFlags privateStatic = BindingFlags.NonPublic | BindingFlags.Static;
        const string motionEnvironment = "MEOWCHAN_MOTION", reducedEnvironment = "MEOWCHAN_REDUCED_MOTION";
        TokenApplication app = TokenApplication.Bind();
        FieldInfo host = typeof(ThemeRuntime).GetField("s_host", privateStatic)!;
        FieldInfo runtimeMotion = typeof(ThemeRuntime).GetField("s_motionSetting", privateStatic)!;
        FieldInfo motionHandlers = typeof(MotionPolicy).GetField(nameof(MotionPolicy.Changed), privateStatic)!;
        object? previousHost = host.GetValue(null);
        object? previousRuntimeMotion = runtimeMotion.GetValue(null);
        object? previousHandlers = motionHandlers.GetValue(null);
        string previousSetting = MotionPolicy.Setting;
        bool previousOsReduced = MotionPolicy.OsReduced;
        string? previousEnvironment = Environment.GetEnvironmentVariable(motionEnvironment);
        string? previousReducedEnvironment = Environment.GetEnvironmentVariable(reducedEnvironment);
        try
        {
            // An install on this dispatcher must not notify observers from a previous fixture.
            motionHandlers.SetValue(null, null);
            host.SetValue(null, null);
            runtimeMotion.SetValue(null, MotionPolicy.System);
            Environment.SetEnvironmentVariable(motionEnvironment, null);
            Environment.SetEnvironmentVariable(reducedEnvironment, null);
            MotionPolicy.SetSetting(MotionPolicy.System);
            MotionPolicy.SetOsReduced(false);
            ThemeRuntime.Install(app);
            ResourceDictionary initial = Assert.IsType<ResourceDictionary>(Assert.Single(app.Resources.MergedDictionaries));
            ResourceDictionary dark = Assert.IsType<ResourceDictionary>(initial.ThemeDictionaries[ThemeVariant.Dark]);
            Assert.Equal(240d, Assert.IsType<double>(dark[DesignTokenKeys.MotionSlowMs]));
            Assert.Equal(TimeSpan.FromMilliseconds(168), Assert.IsType<TimeSpan>(dark[DesignTokenKeys.MotionSlowExitDuration]));

            MotionPolicy.SetOsReduced(true);
            BooruComponentDispatcher.DrainJobs();
            ResourceDictionary republished = Assert.IsType<ResourceDictionary>(Assert.Single(app.Resources.MergedDictionaries));
            Assert.NotSame(initial, republished);
            dark = Assert.IsType<ResourceDictionary>(republished.ThemeDictionaries[ThemeVariant.Dark]);
            Assert.Equal(0d, Assert.IsType<double>(dark[DesignTokenKeys.MotionSlowMs]));
            Assert.Equal(TimeSpan.Zero, Assert.IsType<TimeSpan>(dark[DesignTokenKeys.MotionSlowExitDuration]));
        }
        finally
        {
            motionHandlers.SetValue(null, null);
            host.SetValue(null, previousHost);
            runtimeMotion.SetValue(null, previousRuntimeMotion);
            Environment.SetEnvironmentVariable(motionEnvironment, previousEnvironment);
            Environment.SetEnvironmentVariable(reducedEnvironment, previousReducedEnvironment);
            MotionPolicy.SetSetting(previousSetting);
            MotionPolicy.SetOsReduced(previousOsReduced);
            motionHandlers.SetValue(null, previousHandlers);
        }
    });

    [Fact]
    public void SettingsPersistAndTheirBoundsAreAppliedWhenRead()
    {
        Assert.Equal((100, 100, 2), Values(new Config()));
        Config config = new() { UiTextPercent = 200, MotionDurationPercent = -1, OverlayDepth = 1 };
        Assert.Equal((150, 0, 1), Values(config.Clone()));
        Config copied = new();
        copied.CopySettingsFieldsFrom(config);
        Assert.Equal(Values(config), Values(copied));
        byte[] saved = JsonSerializer.SerializeToUtf8Bytes(config, ConfigJsonContext.Default.Config);
        Assert.Equal(Values(config), Values(JsonSerializer.Deserialize(saved, ConfigJsonContext.Default.Config)!));
        Assert.Equal((double?)0, config.PersonalDesignTokens.MotionScale);
        Assert.Equal(0d, DesignTokenContract.OuterWindowCornerRadiusDip);
        Assert.Equal(WindowChromeMode.NativeCaptionButtons, WindowChrome.Resolve(null, macOS: true));
        Assert.Equal(Win32Properties.WindowCornerPreference.DoNotRound, WindowChrome.CornerPreference(windows: true));
    }

    private static (int, int, int) Values(Config config) => (config.UiTextPercent, config.MotionDurationPercent, config.OverlayDepth);

    private static ThemeTokenParseResult Parse(string content, int maxEntries = DesignTokenBounds.ThemeTokenMaxEntriesDefault) =>
        ThemeTokenDocumentFile.Parse(Encoding.UTF8.GetBytes(Envelope.Replace("CONTENT", content, StringComparison.Ordinal)), maxEntries);

    private static string PathFromHere(string path, [CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../..", path));
}
