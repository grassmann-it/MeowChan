using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

// TS-25: motion factor, easing presets and the three category switches. The factor and the 300 ms ceiling are resolved with the
// design tokens (ThemeTokenResolver); the switches are personal. Environment, OS signal and a factor of 0 always win.
[Collection("Localization")]
public sealed class MotionRuntimeTests
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";

    [Fact]
    public void TheVisibleImageUsesTheMotionScaleOfItsOwnVariantBeforeTheRenderCallback() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string? environment = Environment.GetEnvironmentVariable("MEOWCHAN_MOTION");
        string? reduced = Environment.GetEnvironmentVariable("MEOWCHAN_REDUCED_MOTION");
        MotionCategorySwitches switches = MotionRuntime.Switches;
        var image = new Image();
        var window = new Window { Width = 200, Height = 120, Content = image, RequestedThemeVariant = ThemeVariant.Light };
        try
        {
            Environment.SetEnvironmentVariable("MEOWCHAN_MOTION", "on");
            Environment.SetEnvironmentVariable("MEOWCHAN_REDUCED_MOTION", null);
            MotionRuntime.SetCategories(MotionCategorySwitches.Default);
            ThemeTokenParseResult parsed = ThemeTokenDocumentFile.Parse("""
                {"format":"meowchan-theme","version":2,"tokens":1,"base":"Light",
                 "meta":{"id":"fixture.still","name":"Still","version":"1.0.0"},"motion":{"scale":0}}
                """u8.ToArray());
            Assert.True(parsed.Success);
            var light = new ResourceDictionary();
            DesignTokenRuntime.WriteResources(light, ThemeTokenResolver.Resolve(parsed.Document, ThemeTokenTheme.Light, PersonalDesignOverrides.Empty).Tokens!);
            window.Resources.ThemeDictionaries[ThemeVariant.Light] = light;
            var dark = new ResourceDictionary();
            DesignTokenRuntime.WriteResources(dark, DesignTokenCatalog.BuiltIn(ThemeTokenTheme.Dark));
            window.Resources.ThemeDictionaries[ThemeVariant.Dark] = dark;

            var source = new DrawingImage();
            window.Show();
            Assert.True(image.IsEffectivelyVisible);
            ImageFade.Show(image, source, arrivedAsync: true);
            Assert.Same(source, image.Source);
            Assert.Equal(1, image.Opacity);
            Assert.DoesNotContain(ImageFade.FadeClass, image.Classes);

            window.RequestedThemeVariant = ThemeVariant.Dark;
            Assert.Equal(ThemeVariant.Dark, image.ActualThemeVariant);
            ImageFade.Show(image, source, arrivedAsync: true);
            Assert.Equal(0, image.Opacity);
        }
        finally
        {
            window.Close();
            MotionRuntime.SetCategories(switches);
            Environment.SetEnvironmentVariable("MEOWCHAN_MOTION", environment);
            Environment.SetEnvironmentVariable("MEOWCHAN_REDUCED_MOTION", reduced);
        }
    });

    [Theory]
    [InlineData(false, true, true, true, (int)MotionCategory.Feedback, false)]
    [InlineData(true, true, true, true, (int)MotionCategory.Feedback, true)]    // policy off beats every switch
    [InlineData(true, true, true, true, (int)MotionCategory.Content, true)]
    [InlineData(false, false, true, true, (int)MotionCategory.Feedback, true)]
    [InlineData(false, false, true, true, (int)MotionCategory.Surfaces, false)] // one switch silences only its own group
    [InlineData(false, false, true, true, (int)MotionCategory.Content, false)]
    [InlineData(false, true, false, true, (int)MotionCategory.Surfaces, true)]
    [InlineData(false, true, true, false, (int)MotionCategory.Content, true)]
    [InlineData(false, true, true, false, (int)MotionCategory.Feedback, false)]
    public void ASwitchSilencesOnlyItsOwnCategoryAndThePolicyAlwaysWins(bool policyOff, bool feedback, bool surfaces, bool content,
        int category, bool expectedOff) =>
        Assert.Equal(expectedOff, MotionRuntime.IsOff(policyOff, new MotionCategorySwitches(feedback, surfaces, content), (MotionCategory)category));

    [Fact]
    public void EnvironmentAndSettingOffReachEveryCategoryWhateverTheSwitchesSay()
    {
        // The pure policy: environment first, then the setting, then the OS signal; MEOWCHAN_MOTION=off cannot be overridden by a switch.
        bool envOff = MotionPolicy.Resolve(MotionPolicy.FromEnvironment(name => name == "MEOWCHAN_MOTION" ? "off" : null), MotionPolicy.On, osReduced: false);
        Assert.True(envOff);
        bool osOff = MotionPolicy.Resolve(null, MotionPolicy.System, osReduced: true);
        Assert.True(osOff);
        foreach (MotionCategory category in Enum.GetValues<MotionCategory>())
        {
            Assert.True(MotionRuntime.IsOff(envOff, MotionCategorySwitches.Default, category));
            Assert.True(MotionRuntime.IsOff(osOff, MotionCategorySwitches.Default, category));
            Assert.False(MotionRuntime.IsOff(false, MotionCategorySwitches.Default, category));
        }
    }

    [Fact]
    public void EveryCategoryHasItsOwnClassAndTheSwitchesCoverAllOfThem()
    {
        MotionCategory[] all = Enum.GetValues<MotionCategory>();
        Assert.Equal(3, all.Length);
        Assert.Equal(all.Length, all.Select(MotionRuntime.OffClass).Distinct().Count());
        Assert.All(all, category => Assert.True(MotionCategorySwitches.Default.IsEnabled(category)));
        foreach (MotionCategory category in all)
        {
            MotionCategorySwitches off = MotionCategorySwitches.Default.With(category, false);
            Assert.False(off.IsEnabled(category));
            Assert.All(all.Where(other => other != category), other => Assert.True(off.IsEnabled(other)));
        }
    }

    [Fact]
    public void PolicyApplyPutsAndRemovesTheCategoryClassesLive()
    {
        MotionCategorySwitches saved = MotionRuntime.Switches;
        try
        {
            Border element = new();
            MotionRuntime.SetCategories(MotionCategorySwitches.Default);
            MotionPolicy.Apply(element);
            foreach (MotionCategory category in Enum.GetValues<MotionCategory>())
                Assert.DoesNotContain(MotionRuntime.OffClass(category), element.Classes);

            MotionRuntime.SetCategories(new MotionCategorySwitches(Feedback: false));
            MotionPolicy.Apply(element);
            Assert.Contains("motion-off-feedback", element.Classes);
            Assert.DoesNotContain("motion-off-surfaces", element.Classes);
            Assert.DoesNotContain("motion-off-content", element.Classes);

            MotionRuntime.SetCategories(new MotionCategorySwitches(Surfaces: false, Content: false));
            MotionPolicy.Apply(element);
            Assert.DoesNotContain("motion-off-feedback", element.Classes);
            Assert.Contains("motion-off-surfaces", element.Classes);
            Assert.Contains("motion-off-content", element.Classes);
        }
        finally { MotionRuntime.SetCategories(saved); }
    }

    [Theory]
    [InlineData(400, 1.0, 300)]   // the reader highlight at the default factor: capped at the ceiling
    [InlineData(400, 0.5, 200)]
    [InlineData(400, 0.0, 0)]     // factor 0: instant
    [InlineData(400, 1.5, 300)]
    [InlineData(150, 1.5, 225)]
    [InlineData(240, 1.5, 300)]
    [InlineData(80, 1.0, 80)]
    [InlineData(150, -3.0, 0)]    // out-of-range factors are clamped, never negative durations
    [InlineData(150, 9.0, 225)]   // 150 % at most
    [InlineData(1000, 1.0, 300)]
    public void ScaledDurationsNeverExceedTheCeiling(int nominalMs, double scale, int expectedMs)
    {
        TimeSpan result = MotionRuntime.Scaled(TimeSpan.FromMilliseconds(nominalMs), scale);
        Assert.Equal(expectedMs, result.TotalMilliseconds);
        Assert.True(result <= MotionRuntime.Ceiling);
        Assert.Equal(300, MotionRuntime.Ceiling.TotalMilliseconds);
    }

    [Fact]
    public void TheReaderHighlightRunsScaledAndCappedAndFollowsTheContentSwitch()
    {
        Assert.Equal(400, ReaderMotion.Highlight.TotalMilliseconds); // nominal length is unchanged
        string reader = File.ReadAllText(Root("Desktop/ReaderMotion.cs"));
        Assert.Contains("MotionRuntime.Scaled(Highlight)", reader);
        Assert.Contains("MotionPolicy.IsOff || MotionRuntime.IsOff(MotionCategory.Content)", reader);
        string quote = File.ReadAllText(Root("Desktop/Views/Archive/ArchivePage.QuotePreview.cs"));
        Assert.Contains("Duration = ReaderMotion.HighlightDuration", quote);
        Assert.DoesNotContain("Duration = ReaderMotion.Highlight }", quote);
    }

    [Theory]
    [InlineData(MotionEasingPreset.Standard)]
    [InlineData(MotionEasingPreset.CubicOut)]
    [InlineData(MotionEasingPreset.Linear)]
    public void ThePersonalEasingBeatsTheBuiltInAndTheFactorStaysBelowTheCeiling(MotionEasingPreset preset)
    {
        foreach (ThemeTokenTheme theme in new[] { ThemeTokenTheme.Dark, ThemeTokenTheme.Light })
        {
            MotionTokens motion = ThemeTokenResolver.Resolve(null, theme, new PersonalDesignOverrides(MotionScale: 1.5, MotionEasing: preset)).Tokens!.Motion;
            Assert.Equal(preset, motion.Easing.Preset);
            Assert.Equal(1.5, motion.Scale);
            Assert.True(motion.FastMs <= 300 && motion.NormalMs <= 300 && motion.SlowMs <= 300);
            Assert.Equal(300, motion.SlowMs);
            Assert.Equal(0, motion.InstantMs);
        }
    }

    [Fact]
    public void TheOsSignalAndAFactorOfZeroBeatEveryValue()
    {
        MotionTokens reduced = ThemeTokenResolver.Resolve(null, ThemeTokenTheme.Dark,
            new PersonalDesignOverrides(MotionScale: 1.5, MotionEasing: MotionEasingPreset.Linear), new SystemDesignSignals(ReducedMotion: true)).Tokens!.Motion;
        Assert.Equal((0, 0, 0, 0), (reduced.InstantMs, reduced.FastMs, reduced.NormalMs, reduced.SlowMs));
        Assert.True(reduced.ReducedByPolicy);

        MotionTokens zero = ThemeTokenResolver.Resolve(null, ThemeTokenTheme.Dark, new PersonalDesignOverrides(MotionScale: 0)).Tokens!.Motion;
        Assert.Equal((0, 0, 0), (zero.FastMs, zero.NormalMs, zero.SlowMs));
        Assert.True(Config.MotionDurationPercentMinimum == 0 && Config.MotionDurationPercentMaximum == 150);
        Assert.True(new Config { MotionDurationPercent = 0 }.PersonalDesignTokens.MotionScale is 0);
        // A personal factor of 0 % makes DecorationsOff true through ThemeRuntime.PersonalMotionOff, which every category asks.
        Assert.Contains("IsOff || Theming.DesignTokenRuntime.PersonalMotionOff", File.ReadAllText(Root("Desktop/Motion/MotionPolicy.cs")));
    }

    [Fact]
    public void PublishedTransitionsCarryTheChosenEasingAndNoDurationAboveTheCeiling() => BooruComponentDispatcher.Run(() =>
    {
        var resources = new ResourceDictionary();
        var runtime = new ThemeRuntimeHost(resources, ThemePaletteTests.Base(ThemeTokenTheme.Dark), ThemePaletteTests.Base(ThemeTokenTheme.Light));
        var personal = new PersonalDesignOverrides(MotionScale: 1.5, MotionEasing: MotionEasingPreset.CubicOut);
        Assert.True(runtime.TryApplyConfiguration(null, ThemeColorOverrides.Empty, personal, SystemDesignSignals.None, out _));
        var published = Assert.IsType<ResourceDictionary>(Assert.Single(resources.MergedDictionaries));
        MotionEasingCurve curve = MotionEasingCurve.CubicOut;
        (string Key, int Count, int Milliseconds)[] expected =
        [
            (DesignTokenKeys.MotionBrushTransitions, 3, 120),
            (DesignTokenKeys.MotionChipTransitions, 2, 120),
            (DesignTokenKeys.MotionFastOpacity, 1, 120),
            (DesignTokenKeys.MotionNormalOpacity, 1, 225)
        ];
        foreach (ThemeVariant variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
        {
            var dictionary = Assert.IsType<ResourceDictionary>(published.ThemeDictionaries[variant]);
            foreach (var (key, count, milliseconds) in expected)
            {
                Transitions transitions = Assert.IsType<Transitions>(dictionary[key]);
                Assert.Equal(count, transitions.Count);
                foreach (object transition in transitions)
                {
                    (TimeSpan duration, Easing? easing) = Parts(transition);
                    SplineEasing spline = Assert.IsType<SplineEasing>(easing);
                    Assert.Equal((curve.X1, curve.Y1, curve.X2, curve.Y2), (spline.X1, spline.Y1, spline.X2, spline.Y2));
                    Assert.Equal(TimeSpan.FromMilliseconds(milliseconds), duration);
                    Assert.True(duration <= MotionRuntime.Ceiling);
                }
            }
        }
        // A new factor replaces the published durations in one atomic swap.
        Assert.True(runtime.TryApplyConfiguration(null, ThemeColorOverrides.Empty, new PersonalDesignOverrides(MotionScale: 0), SystemDesignSignals.None, out _));
        var again = Assert.IsType<ResourceDictionary>(Assert.Single(resources.MergedDictionaries));
        Assert.NotSame(published, again);
        foreach (ThemeVariant variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
        {
            var dictionary = Assert.IsType<ResourceDictionary>(again.ThemeDictionaries[variant]);
            foreach (var (key, count, _) in expected)
            {
                Transitions transitions = Assert.IsType<Transitions>(dictionary[key]);
                Assert.Equal(count, transitions.Count);
                Assert.All(transitions, transition => Assert.Equal(TimeSpan.Zero, Parts(transition).Duration));
            }
        }
    });

    private static (TimeSpan Duration, Easing? Easing) Parts(object transition) => transition switch
    {
        BrushTransition brush => (brush.Duration, brush.Easing),
        DoubleTransition number => (number.Duration, number.Easing),
        _ => throw new InvalidOperationException("Unexpected transition type " + transition.GetType().Name)
    };

    [Fact]
    public void EasingAndSwitchesPersistCopyAndNormalise()
    {
        Config config = new();
        Assert.Equal("theme", config.MotionEasing);
        Assert.Equal(MotionCategorySwitches.Default, config.MotionCategories);
        Assert.Null(config.PersonalDesignTokens.MotionEasing); // "theme" decides: no personal override
        config.MotionEasing = "CUBICOUT";
        config.MotionCategories = new MotionCategorySwitches(Feedback: true, Surfaces: false, Content: false);
        Assert.Equal("cubicOut", config.MotionEasing);
        Assert.Equal(MotionEasingPreset.CubicOut, config.PersonalDesignTokens.MotionEasing);
        config.MotionEasing = "bounce"; // springs and unknown names are not in the allowlist
        Assert.Equal("theme", config.MotionEasing);
        config.MotionEasing = "linear";
        config.MotionCategories = null!;
        Assert.Equal(MotionCategorySwitches.Default, config.MotionCategories);
        config.MotionCategories = new MotionCategorySwitches(false, true, false);

        Assert.Equal(("linear", config.MotionCategories), (config.Clone().MotionEasing, config.Clone().MotionCategories));
        Config copy = new();
        copy.CopyFrom(config);
        Assert.Equal(("linear", config.MotionCategories), (copy.MotionEasing, copy.MotionCategories));
        Config settings = new();
        settings.CopySettingsFieldsFrom(config);
        Assert.Equal(("linear", config.MotionCategories), (settings.MotionEasing, settings.MotionCategories));
        byte[] saved = JsonSerializer.SerializeToUtf8Bytes(config, ConfigJsonContext.Default.Config);
        Config loaded = JsonSerializer.Deserialize(saved, ConfigJsonContext.Default.Config)!;
        Assert.Equal(("linear", config.MotionCategories), (loaded.MotionEasing, loaded.MotionCategories));
        // An old profile without the new fields keeps today's behaviour.
        Config old = JsonSerializer.Deserialize("{}"u8, ConfigJsonContext.Default.Config)!;
        Assert.Equal(("theme", MotionCategorySwitches.Default), (old.MotionEasing, old.MotionCategories));
    }

    [Fact]
    public void SettingsTransferCarriesEasingAndSwitches()
    {
        string transfer = File.ReadAllText(Root("Desktop/Settings/SettingsTransfer.cs"));
        Assert.Contains("MotionEasing = source.MotionEasing,", transfer);
        Assert.Contains("MotionCategories = source.MotionCategories,", transfer);
        string config = File.ReadAllText(Root("Desktop/Config.cs"));
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(config, "MotionEasing = MotionEasing,").Count);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(config, "MotionEasing = source.MotionEasing;").Count);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(config, "MotionCategories = source.MotionCategories;").Count);
        string main = File.ReadAllText(Root("Desktop/Shell/MainWindow.axaml.cs"));
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(main, @"MotionRuntime\.SetCategories\(_config\.MotionCategories\)").Count);
    }

    [Fact]
    public void EachMotionRuleIsGatedByTheCategoryItBelongsTo()
    {
        XElement[] styles = XDocument.Load(Root("Desktop/WorkspaceStyles.axaml")).Root!.Elements(A + "Style")
            .Where(style => style.Elements(A + "Setter").Any(setter => (string?)setter.Attribute("Property") == "Transitions")
                || style.Element(A + "Style.Animations") != null).ToArray();
        (string Fragment, string Category)[] expected =
        {
            ("Button /template/ ContentPresenter#PART_ContentPresenter", "feedback"),
            ("ToggleButton /template/ ContentPresenter#PART_ContentPresenter", "feedback"),
            ("ursa|ClosableTag.chip", "feedback"),
            ("WrapPanel.reader-cross", "surfaces"),
            ("Border.media-sidebar-overlay", "surfaces"),
            (":is(Panel).dock-controls-fade", "surfaces"),
            ("Border.dock-controls-fade", "surfaces"),
            ("Border.motion-overlay", "surfaces"),
            ("Button.filmstrip-chevron", "surfaces"),
            ("ursa|ClosableTag.chip.chip-filter", "content"),
            ("Grid.toast-content", "content"),
            ("Image.motion-fade-in", "content"),
        };
        foreach ((string fragment, string category) in expected)
        {
            string gate = ":is(TopLevel):not(.motion-off):not(.motion-off-" + category + ") " + fragment;
            Assert.Contains(styles, style => ((string)style.Attribute("Selector")!).Contains(gate, StringComparison.Ordinal));
        }
        // Nothing is gated by a category that is not its own: every gated selector is exactly one of the expected pairs.
        foreach (XElement style in styles)
        {
            string selector = (string)style.Attribute("Selector")!;
            foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(selector,
                         @":not\(\.motion-off-(feedback|surfaces|content)\) ([^,]+)"))
                Assert.Contains(expected, pair => pair.Category == match.Groups[1].Value && match.Groups[2].Value.Trim() == pair.Fragment);
        }
    }

    [Fact]
    public void ListRowsKeepTheirDisabledTransitionsAndFeedbackOffSilencesTheThemeOwnOnes()
    {
        XElement[] styles = XDocument.Load(Root("Desktop/WorkspaceStyles.axaml")).Root!.Elements(A + "Style").ToArray();
        string[] selectors = styles.Select(style => (string?)style.Attribute("Selector") ?? "").ToArray();
        foreach (string container in new[] { "ListBoxItem Button", "ListBoxItem ToggleButton", "DataGridRow Button", "DataGridRow ToggleButton" })
        {
            string wanted = ":is(TopLevel):not(.motion-off) " + container + " /template/ ContentPresenter#PART_ContentPresenter";
            XElement style = Assert.Single(styles, candidate => (string?)candidate.Attribute("Selector") == wanted);
            XElement setter = Assert.Single(style.Elements(A + "Setter"), item => (string?)item.Attribute("Property") == "Transitions");
            Assert.True(setter.Element(A + "Transitions") is { HasElements: false }, container + " must keep an empty Transitions list");
        }
        foreach (string control in new[] { "Button", "ToggleButton" })
        {
            string selector = Assert.Single(selectors, text => text.StartsWith(":is(TopLevel).motion-off " + control + " /template/", StringComparison.Ordinal));
            Assert.Contains(":is(TopLevel).motion-off-feedback " + control + " /template/ ContentPresenter#PART_ContentPresenter", selector);
        }
    }

    [Fact]
    public void ThemeChangesStillRunWithoutACrossfadeAndNoCategoryCanReEnableIt()
    {
        // WhileThemeChanges raises the counter that makes IsOff (and so DecorationsOff and every category) true until the change settled.
        string policy = File.ReadAllText(Root("Desktop/Motion/MotionPolicy.cs"));
        Assert.Contains("_themeChanges > 0", policy);
        Assert.Contains("internal static bool IsOff => Level == MotionLevel.Off;", policy);
        Assert.Contains("DecorationsOff => IsOff ||", policy);
        Assert.Contains("MotionRuntime.NormalDuration(image, MotionCategory.Content) <= TimeSpan.Zero", File.ReadAllText(Root("Desktop/Motion/ImageFade.cs")));
        Assert.Contains("MotionRuntime.IsOff(MotionCategory.Surfaces)", File.ReadAllText(Root("Desktop/Motion/OverlayReveal.cs")));
        Assert.Contains("ThemeRuntime.TryApplyConfiguration(", File.ReadAllText(Root("Desktop/Views/Settings/SettingsEditor.ThemeColors.cs")));
    }

    [Fact]
    public void SettingsPageOffersTheCurveAndThreeSwitchesWithLabelsAndEveryLanguageHasTheirTexts()
    {
        string axaml = File.ReadAllText(Root("Desktop/Views/Settings/SettingsEditor.axaml"));
        foreach (string name in new[] { "MotionEasing", "MotionFeedback", "MotionSurfaces", "MotionContent" })
        {
            Assert.Contains($"x:Name=\"{name}Input\"", axaml);
            Assert.Contains($"AutomationProperties.LabeledBy=\"{{Binding ElementName={name}FieldLabel}}\"", axaml);
        }
        Assert.Contains("SelectedItem=\"{Binding SelectedMotionEasing, Mode=TwoWay}\"", axaml);
        string[] keys =
        {
            "easing", "easingHint", "easingTheme", "easingStandard", "easingCubicOut", "easingLinear", "feedback", "feedbackHint",
            "surfaces", "surfacesHint", "content", "contentHint", "categoriesHint"
        };
        string catalog = File.ReadAllText(Root("Desktop/Localization/R08dSettingsCatalog.cs"));
        foreach (string key in keys) Assert.Contains($"(\"settings.motion.{key}\"", catalog);
        string[] packs = Directory.GetFiles(Root("Desktop/Localization/Packs"), "*.json");
        Assert.Equal(10, packs.Length);
        foreach (string pack in packs)
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(pack));
            JsonElement strings = document.RootElement.TryGetProperty("strings", out JsonElement nested) ? nested : document.RootElement;
            foreach (string key in keys)
                Assert.True(strings.TryGetProperty("settings.motion." + key, out JsonElement value) && !string.IsNullOrWhiteSpace(value.GetString()),
                    Path.GetFileName(pack) + " lacks settings.motion." + key);
        }
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using var editor = new SettingsEditor(new Config { MotionEasing = "cubicOut" });
            Assert.Equal("cubicOut", editor.SelectedMotionEasing?.Value);
            Assert.Equal("Soft stop", editor.SelectedMotionEasing?.Label);
            Texts.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("cubicOut", editor.SelectedMotionEasing?.Value);
            Assert.Equal("Sanftes Abbremsen", editor.SelectedMotionEasing?.Label);
        });
    }

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}
