using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Theme runtime")]
public sealed class OsAppearanceSignalTests
{
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"FollowSystemAccent\":null}")]
    [InlineData("{\"FollowSystemAccent\":\"true\"}")]
    public void OlderAndDamagedProfilesKeepFollowingOff(string json)
    {
        Config config = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.Config)!;
        Assert.False(config.FollowSystemAccent);
        Assert.False(config.UsesSystemAccent);
        using JsonDocument saved = JsonDocument.Parse(JsonSerializer.Serialize(config, ConfigJsonContext.Default.Config));
        Assert.False(saved.RootElement.TryGetProperty(nameof(Config.FollowSystemAccent), out _));
    }

    [Fact]
    public void OptInSurvivesPersistenceCopiesAndThemeSelection()
    {
        using TempDirectory profile = new();
        Config original = new() { FollowSystemAccent = true, DownloadPath = Path.Combine(profile.Path, "media") };
        Config clone = original.Clone();
        Config settingsCopy = new();
        settingsCopy.CopySettingsFieldsFrom(clone);
        Config fullCopy = new();
        fullCopy.CopyFrom(settingsCopy);
        fullCopy.SaveConfig(profile.Path);
        Config loaded = Config.LoadConfig(profile.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.All(new[] { original, clone, settingsCopy, fullCopy, loaded }, config => Assert.True(config.FollowSystemAccent));

        Assert.Equal(UserThemeError.None, loaded.UserThemes.TryAdd("Custom", ThemeTokenTheme.Dark,
            ThemeColorOverrides.Empty, out UserThemeLibrary library, out UserTheme? custom));
        loaded.UserThemes = library;
        loaded.Theme = custom!.Preference;
        Assert.False(loaded.UsesSystemAccent);
        loaded.Theme = ThemePreference.Sepia;
        Assert.False(loaded.UsesSystemAccent);
        foreach (string preference in new[] { ThemePreference.System, ThemePreference.Dark, ThemePreference.Light })
        {
            loaded.Theme = preference;
            Assert.True(loaded.UsesSystemAccent);
        }
    }

    [Fact]
    public void SettingsMergePreservesAChangeMadeAfterTheDraftWasTaken()
    {
        Config live = new();
        Config draft = live.Clone();
        live.FollowSystemAccent = true;
        draft.MergeThemeSettings(live, draft.SettingsBaselineTheme);
        Assert.True(draft.FollowSystemAccent);

        draft = live.Clone();
        draft.FollowSystemAccent = false;
        draft.MergeThemeSettings(live, draft.SettingsBaselineTheme);
        Assert.False(draft.FollowSystemAccent);
    }

    [Fact]
    public void LinuxFallbackUsesNoAccentAndWindowsCanUseTheSameBlue()
    {
        var fallback = new PlatformColorValues();
        Assert.Null(OsAppearanceSignal.ReadAccent(fallback, linux: true));
        Assert.Equal(fallback.AccentColor1, OsAppearanceSignal.ReadAccent(fallback, linux: false));
        Assert.Null(OsAppearanceSignal.ReadAccent(null, linux: false));
        Assert.Null(OsAppearanceSignal.ReadAccent(new PlatformColorValues { AccentColor1 = default }, linux: false));
    }

    [Fact]
    public void OnlyPrimaryAccentChangesArePublishedAndDisposalUnsubscribes()
    {
        Color green = Color.Parse("#4CC38A"), orange = Color.Parse("#A66321");
        var platform = new TestPlatform(new PlatformColorValues { AccentColor1 = green });
        using var signal = new OsAppearanceSignal(platform, linux: true);
        var seen = new List<Color?>();
        signal.Changed += seen.Add;
        Assert.Equal(green, signal.Accent);
        platform.Publish(new PlatformColorValues { AccentColor1 = green, ThemeVariant = PlatformThemeVariant.Dark });
        platform.Publish(new PlatformColorValues { AccentColor1 = orange });
        platform.Publish(new PlatformColorValues { AccentColor1 = orange, AccentColor2 = green });
        platform.Publish(new PlatformColorValues());
        Assert.Equal(new Color?[] { orange, null }, seen);
        Assert.Null(signal.Accent);
        signal.Dispose();
        Assert.Empty(platform.ColorSubscriptions);
        platform.Publish(new PlatformColorValues { AccentColor1 = green });
        Assert.Equal(2, seen.Count);
    }

    [Theory]
    [InlineData(true, "#000000")]
    [InlineData(false, "#FFFFFF")]
    public void AccentFitAdjustsLowContrastAndKeepsEveryOtherSeed(bool dark, string hex)
    {
        ThemeTokenTheme theme = dark ? ThemeTokenTheme.Dark : ThemeTokenTheme.Light;
        ThemePaletteBase basis = ThemePaletteTests.Base(theme);
        var saved = ThemeCustomization.Preview(basis, new Dictionary<string, Color>
        {
            ["Workspace.Favorite"] = Color.Parse("#A66321"),
            ["Workspace.ChipSelectedBorder"] = Color.Parse("#4CC38A")
        });
        Assert.True(saved.Accepted);
        Color raw = Color.Parse(hex);
        ThemePreview? fitted = ExternalThemeContrast.Fit(basis, saved, raw, out bool adjusted);
        Assert.NotNull(fitted);
        Assert.True(adjusted);
        Assert.Empty(fitted.Contrast.Errors);
        Assert.NotEqual(raw, fitted.Palette.Colors["Workspace.Accent"]);
        Assert.DoesNotContain("Workspace.ChipSelectedBorder", fitted.Explicit.Keys);
        var accentSeeds = ThemeUserColors.Require(ThemeUserColors.Accent).Seeds.ToHashSet(StringComparer.Ordinal);
        Assert.All(ThemeTokens.Seeds.Where(seed => !accentSeeds.Contains(seed)),
            seed => Assert.Equal(saved.Palette.Colors[seed], fitted.Palette.Colors[seed]));
    }

    [Fact]
    public void ApplyingTheAccentReplacesResourcesOnceAndLeavingItRestoresTheSavedColors() => BooruComponentDispatcher.Run(() =>
    {
        const string accent = "Workspace.Accent";
        var target = new ResourceDictionary();
        var host = new ThemeRuntimeHost(target, ThemePaletteTests.Base(ThemeTokenTheme.Dark), ThemePaletteTests.Base(ThemeTokenTheme.Light));
        ThemeColorOverrides saved = ThemeColorOverrides.Empty.WithSeed(ThemeTokenTheme.Dark, accent, Color.Parse("#82B3FF"));
        Color osColor = Color.Parse("#4CC38A");
        host.ApplyOverrides(saved);
        ThemePalette baseline = host.Current(ThemeTokenTheme.Dark)!;
        ThemePalette? sepia = host.Current(ThemePreference.SepiaVariant);

        Assert.True(host.NeedsApply(saved, osColor));
        Assert.True(host.ApplyOverrides(saved, osColor).Changed);
        Assert.Single(target.MergedDictionaries);
        ThemePalette dark = host.Current(ThemeTokenTheme.Dark)!;
        Assert.Equal(osColor, dark.Colors[accent]);
        Assert.NotEqual(baseline.Colors["Workspace.AccentHover"], dark.Colors["Workspace.AccentHover"]);
        Assert.Same(sepia, host.Current(ThemePreference.SepiaVariant));

        ResourceDictionary generated = host.Generated!;
        Assert.False(host.NeedsApply(saved, osColor));
        Assert.False(host.ApplyOverrides(saved, osColor).Changed);
        Assert.Same(generated, host.Generated);

        Assert.True(host.ApplyOverrides(saved).Changed);
        Assert.Equal(baseline.Colors, host.Current(ThemeTokenTheme.Dark)!.Colors);
        Assert.Equal("#82B3FF", saved.Dark[accent]);
    });

    [Fact]
    public void TwoSystemAccentChangesKeepUnchangedInvalidOverridesRejected() => BooruComponentDispatcher.Run(() =>
    {
        const string accent = "Workspace.Accent", text = "Workspace.Text";
        ThemePaletteBase darkBase = ThemePaletteTests.Base(ThemeTokenTheme.Dark);
        var host = new ThemeRuntimeHost(new ResourceDictionary(), darkBase, ThemePaletteTests.Base(ThemeTokenTheme.Light));
        ThemeColorOverrides saved = ThemeColorOverrides.Empty.WithSeed(ThemeTokenTheme.Dark, text, Color.Parse("#1B1E22"));
        var platform = new TestPlatform(new PlatformColorValues { AccentColor1 = default });
        using var signal = new OsAppearanceSignal(platform, linux: true);
        Assert.Equal(ThemeApplyStatus.Rejected, host.ApplyOverrides(saved, signal.Accent).Dark.Status);

        var changes = new List<(ThemeOverridesApplyResult Result, ThemePalette Dark)>();
        signal.Changed += color => changes.Add((host.ApplyOverrides(saved, color), host.Current(ThemeTokenTheme.Dark)!));

        Color green = Color.Parse("#4CC38A"), builtin = darkBase.Colors[accent];
        platform.Publish(new PlatformColorValues { AccentColor1 = green });
        platform.Publish(new PlatformColorValues { AccentColor1 = builtin });

        Assert.Equal(new[] { green, builtin }, changes.Select(change => change.Dark.Colors[accent]));
        Assert.All(changes, change =>
        {
            Assert.Equal(ThemeApplyStatus.Rejected, change.Result.Dark.Status);
            Assert.False(change.Result.Accepted);
            Assert.NotEmpty(change.Result.Dark.Preview!.Contrast.Errors);
            Assert.Equal(darkBase.Colors[text], change.Dark.Colors[text]);
        });
    });

    [Fact]
    public void RuntimeListensOnlyWhileFollowingAndUsesTheCurrentAccentWhenRestored() =>
        BooruComponentDispatcher.Run(() =>
        {
            const string accent = "Workspace.Accent";
            Color green = Color.Parse("#4CC38A"), builtin = Color.Parse("#82B3FF"), saved = Color.Parse("#6DC793");
            TokenApplication app = TokenApplication.Bind();
            var initial = new PlatformColorValues { AccentColor1 = builtin };
            var platform = new TestPlatform(initial);
            AvaloniaLocator.CurrentMutable.Bind<IPlatformSettings>().ToConstant(platform);
            FieldInfo runtimeHost = typeof(ThemeRuntime).GetField("s_host", BindingFlags.Static | BindingFlags.NonPublic)!;
            object? previous = runtimeHost.GetValue(null);
            runtimeHost.SetValue(null, null);
            try
            {
                ThemeRuntime.Install(app);
                Assert.True(ThemeRuntime.IsInstalled);
                Delegate systemSignals = Assert.Single(platform.ColorSubscriptions);
                var config = new Config
                {
                    ThemeOverrides = ThemeColorOverrides.Empty.WithRole(ThemeTokenTheme.Dark, ThemeUserColors.Accent, saved),
                };
                ThemeRuntime.ApplyOverrides(config.EffectiveThemeOverrides, config.UsesSystemAccent);
                Assert.Equal(systemSignals, Assert.Single(platform.ColorSubscriptions));
                Assert.Equal(saved, ThemeRuntime.Current(ThemeVariant.Dark)!.Colors[accent]);

                config.FollowSystemAccent = true;
                ThemeRuntime.ApplyOverrides(config.EffectiveThemeOverrides, config.UsesSystemAccent);
                Delegate accentSignals = Assert.Single(platform.ColorSubscriptions, handler => handler != systemSignals);
                Assert.Contains(systemSignals, platform.ColorSubscriptions);
                Assert.Equal(builtin, ThemeRuntime.Current(ThemeVariant.Dark)!.Colors[accent]);

                var updated = new PlatformColorValues { AccentColor1 = green };
                Publish(updated);
                Assert.Equal(green, ThemeRuntime.Current(ThemeVariant.Dark)!.Colors[accent]);
                ThemePalette live = ThemeRuntime.Current(ThemeVariant.Dark)!;
                Publish(updated);
                Assert.Same(live, ThemeRuntime.Current(ThemeVariant.Dark));
                Publish(new PlatformColorValues { AccentColor1 = green, ThemeVariant = PlatformThemeVariant.Dark });
                Assert.Same(live, ThemeRuntime.Current(ThemeVariant.Dark));
                Assert.Equal(new[] { systemSignals, accentSignals }, platform.ColorSubscriptions);

                // Live previews own their raw drafts until restoration. The latest platform color is read when following resumes.
                ThemeRuntime.ApplyOverrides(config.EffectiveThemeOverrides);
                Assert.Equal(systemSignals, Assert.Single(platform.ColorSubscriptions));
                Assert.Equal(saved, ThemeRuntime.Current(ThemeVariant.Dark)!.Colors[accent]);
                Publish(new PlatformColorValues { AccentColor1 = default });
                Assert.Equal(saved, ThemeRuntime.Current(ThemeVariant.Dark)!.Colors[accent]);

                ThemeRuntime.ApplyOverrides(config.EffectiveThemeOverrides, config.UsesSystemAccent);
                Assert.Equal(new[] { systemSignals, accentSignals }, platform.ColorSubscriptions);
                Assert.Equal(SystemAccentState.Unavailable, SystemAccentService.Snapshot.State);
                Assert.Equal(saved, ThemeRuntime.Current(ThemeVariant.Dark)!.Colors[accent]);
                Publish(initial);
                Assert.Equal(builtin, ThemeRuntime.Current(ThemeVariant.Dark)!.Colors[accent]);
                Publish(updated);
                Assert.Equal(green, ThemeRuntime.Current(ThemeVariant.Dark)!.Colors[accent]);

                config.FollowSystemAccent = false;
                ThemeRuntime.ApplyOverrides(config.EffectiveThemeOverrides, config.UsesSystemAccent);
                Assert.Equal(systemSignals, Assert.Single(platform.ColorSubscriptions));
                Assert.Equal(saved, ThemeRuntime.Current(ThemeVariant.Dark)!.Colors[accent]);
            }
            finally
            {
                ThemeRuntime.StopFollowingSystemAccent();
                try { BooruComponentDispatcher.DrainJobs(); }
                finally { runtimeHost.SetValue(null, previous); }
            }

            void Publish(PlatformColorValues values)
            {
                platform.Publish(values);
                BooruComponentDispatcher.DrainJobs();
            }
        });

    private sealed class TestPlatform(PlatformColorValues initial) : IPlatformSettings
    {
        private PlatformColorValues _current = initial;
        public PlatformColorValues GetColorValues() => _current;
        public event EventHandler<PlatformColorValues>? ColorValuesChanged;
        public Delegate[] ColorSubscriptions => ColorValuesChanged?.GetInvocationList() ?? [];
        public void Publish(PlatformColorValues values)
        {
            _current = values;
            ColorValuesChanged?.Invoke(this, values);
        }

        public Size GetTapSize(PointerType type) => default;
        public Size GetDoubleTapSize(PointerType type) => default;
        public TimeSpan GetDoubleTapTime(PointerType type) => default;
        public TimeSpan HoldWaitDuration => default;
        public PlatformHotkeyConfiguration HotkeyConfiguration => throw new NotSupportedException();
        public string PreferredApplicationLanguage => "en";
        public event EventHandler? PreferredApplicationLanguageChanged { add { } remove { } }
    }
}
