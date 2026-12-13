using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.Updates;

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
        Assert.True(loaded.UsesSystemAccent);
        foreach (string preference in new[] { ThemePreference.System, ThemePreference.Dark, ThemePreference.Light,
            ThemePreference.DarkSoft })
        {
            loaded.Theme = preference;
            Assert.True(loaded.UsesSystemAccent);
        }
        loaded.Theme = ThemePreference.Sepia;
        Assert.False(loaded.UsesSystemAccent);
        Assert.True(loaded.FollowSystemAccent);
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
        ThemePalette soft = host.Current(ThemePreference.DarkSoftVariant)!;

        Assert.True(host.NeedsApply(saved, osColor));
        Assert.True(host.ApplyOverrides(saved, osColor).Changed);
        Assert.Single(target.MergedDictionaries);
        ThemePalette dark = host.Current(ThemeTokenTheme.Dark)!;
        Assert.Equal(osColor, dark.Colors[accent]);
        Assert.NotEqual(baseline.Colors["Workspace.AccentHover"], dark.Colors["Workspace.AccentHover"]);
        ThemePalette activeSepia = host.Current(ThemePreference.SepiaVariant)!;
        Assert.Equal(sepia!.Colors[accent], activeSepia.Colors[accent]);
        ThemePalette activeSoft = host.Current(ThemePreference.DarkSoftVariant)!;
        Assert.Equal(osColor, activeSoft.Colors[accent]);
        Assert.NotEqual(soft.Colors[accent], activeSoft.Colors[accent]);
        Assert.Equal(soft.Colors["Workspace.Background"], activeSoft.Colors["Workspace.Background"]);
        Assert.Equal(sepia.Colors["Workspace.Background"], activeSepia.Colors["Workspace.Background"]);
        Assert.True(ContrastRules.Contrast(ThemeColorMath.Format(activeSepia.Colors["Workspace.OnAccent"]),
            ThemeColorMath.Format(activeSepia.Colors[accent])) >= 4.5);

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RuntimeListensOnlyWhileFollowingAndUsesTheCurrentAccentWhenRestored(bool afterShell) =>
        BooruComponentDispatcher.Run(() =>
        {
            const string accent = "Workspace.Accent";
            const BindingFlags staticPrivate = BindingFlags.Static | BindingFlags.NonPublic;
            Color green = Color.Parse("#4CC38A"), builtin = Color.Parse("#82B3FF"), saved = Color.Parse("#6DC793");
            using IDisposable? headless = afterShell ? BooruReviewTestPlatform.Enter() : null;
            using IDisposable locator = AvaloniaLocator.EnterScope();
            Application app = afterShell ? Application.Current! : TokenApplication.Bind();
            var initial = new PlatformColorValues { AccentColor1 = builtin };
            var platform = new TestPlatform(initial);
            FieldInfo runtimeHost = typeof(ThemeRuntime).GetField("s_host", staticPrivate)!;
            FieldInfo motionChanged = typeof(MotionPolicy).GetField(nameof(MotionPolicy.Changed), staticPrivate)!;
            EventHandler refreshSignals = typeof(ThemeRuntime).GetMethod("OnMotionPolicyChanged", staticPrivate)!
                .CreateDelegate<EventHandler>();
            bool hadMotionHandler = (motionChanged.GetValue(null) as Delegate)?.GetInvocationList().Contains(refreshSignals) == true;
            object? previous = runtimeHost.GetValue(null);
            EventHandler<PlatformColorValues>? systemSignals = null;
            MainWindow? shell = null;
            string phase = "preparing runtime fixture";
            runtimeHost.SetValue(null, null);

            BooruComponentDispatcher.RunWithCleanup(
                () => Diagnose(() =>
                {
                    if (afterShell)
                    {
                        AvaloniaSynchronizationContext.InstallIfNeeded();
                        BooruComponentDispatcher.Wait(OpenAndCloseShellAsync());
                        Assert.Null(shell!.PlatformImpl);
                    }
                    Exercise();
                }),
                Cleanup);

            void Exercise()
            {
                RecordPhase("installing theme runtime");
                AvaloniaLocator.CurrentMutable.Bind<IPlatformSettings>().ToConstant(platform);
                ThemeRuntime.Install(app);
                Assert.True(ThemeRuntime.IsInstalled);
                systemSignals = Assert.IsType<EventHandler<PlatformColorValues>>(Assert.Single(platform.ColorSubscriptions));
                var config = new Config
                {
                    ThemeOverrides = ThemeColorOverrides.Empty.WithRole(ThemeTokenTheme.Dark, ThemeUserColors.Accent, saved),
                };
                RecordPhase("applying saved accent with following disabled");
                ThemeRuntime.ApplyOverrides(config.EffectiveThemeOverrides, config.UsesSystemAccent);
                Assert.Equal(systemSignals, Assert.Single(platform.ColorSubscriptions));
                Assert.Equal(SystemAccentState.Off, SystemAccentService.Snapshot.State);
                Assert.Equal(saved, ThemeRuntime.Current(ThemeVariant.Dark)!.Colors[accent]);

                RecordPhase("enabling system accent following");
                config.FollowSystemAccent = true;
                ThemeRuntime.ApplyOverrides(config.EffectiveThemeOverrides, config.UsesSystemAccent);
                Delegate accentSignals = Assert.Single(platform.ColorSubscriptions, handler => handler != systemSignals);
                Assert.Contains(systemSignals, platform.ColorSubscriptions);
                Assert.Equal(SystemAccentState.Active, SystemAccentService.Snapshot.State);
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
                RecordPhase("suspending following for the saved palette");
                ThemeRuntime.ApplyOverrides(config.EffectiveThemeOverrides);
                Assert.Equal(systemSignals, Assert.Single(platform.ColorSubscriptions));
                Assert.Equal(saved, ThemeRuntime.Current(ThemeVariant.Dark)!.Colors[accent]);
                Publish(new PlatformColorValues { AccentColor1 = default });
                Assert.Equal(saved, ThemeRuntime.Current(ThemeVariant.Dark)!.Colors[accent]);

                RecordPhase("restoring system accent following");
                ThemeRuntime.ApplyOverrides(config.EffectiveThemeOverrides, config.UsesSystemAccent);
                Assert.Equal(new[] { systemSignals, accentSignals }, platform.ColorSubscriptions);
                Assert.Equal(SystemAccentState.Unavailable, SystemAccentService.Snapshot.State);
                Assert.Equal(saved, ThemeRuntime.Current(ThemeVariant.Dark)!.Colors[accent]);
                Publish(initial);
                Assert.Equal(builtin, ThemeRuntime.Current(ThemeVariant.Dark)!.Colors[accent]);
                Publish(updated);
                Assert.Equal(green, ThemeRuntime.Current(ThemeVariant.Dark)!.Colors[accent]);

                RecordPhase("disabling system accent following");
                config.FollowSystemAccent = false;
                ThemeRuntime.ApplyOverrides(config.EffectiveThemeOverrides, config.UsesSystemAccent);
                Assert.Equal(systemSignals, Assert.Single(platform.ColorSubscriptions));
                Assert.Equal(saved, ThemeRuntime.Current(ThemeVariant.Dark)!.Colors[accent]);
            }

            void Cleanup()
            {
                try
                {
                    Diagnose(() =>
                    {
                        RecordPhase("stopping accent observation");
                        ThemeRuntime.StopFollowingSystemAccent();
                        Assert.False(SystemAccentService.IsEnabled);
                        Assert.Equal(SystemAccentSnapshot.Off, SystemAccentService.Snapshot);
                        Assert.Null(ThemeRuntime.SystemAccent);
                        RecordPhase("draining dispatcher after stopping accent observation");
                        BooruComponentDispatcher.DrainJobs();
                        if (systemSignals != null)
                            Assert.Equal(systemSignals, Assert.Single(platform.ColorSubscriptions));
                    });
                }
                finally
                {
                    RecordPhase("removing the fake subscriptions and restoring the theme host");
                    if (systemSignals != null) platform.ColorValuesChanged -= systemSignals;
                    if (!hadMotionHandler) MotionPolicy.Changed -= refreshSignals;
                    ThemeRuntimeHost? installed = (ThemeRuntimeHost?)runtimeHost.GetValue(null);
                    runtimeHost.SetValue(null, previous);
                    if (installed?.Generated is { } generated) app.Resources.MergedDictionaries.Remove(generated);
                }
                Diagnose(() => Assert.Empty(platform.ColorSubscriptions));
            }

            async Task OpenAndCloseShellAsync()
            {
                RecordPhase("constructing the shell fixture");
                using TempDirectory profile = new();
                new Config
                {
                    DownloadPath = Path.Combine(profile.Path, "downloads"), FirstRunSetupVersion = 1,
                    DownloadsPaused = true, AutomaticUpdateChecks = false, SaveUrlsOnExit = false,
                    Language = "en", WorkspaceMode = "Advanced", WindowWidth = 1240, WindowHeight = 900,
                }.SaveConfig(profile.Path);
                await using DesktopSessionHost host = new(profile.Path, [],
                    updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
                await using MainWindow window = new(host)
                {
                    ProfileRegistryPath = Path.Combine(profile.Path, "profiles.json"),
                    Classes = { MotionPolicy.OffClass },
                };
                shell = window;
                RecordPhase("showing the shell and restoring startup");
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await window.StartupTimingRestoreTask.WaitAsync(TimeSpan.FromSeconds(10), BooruComponentDispatcher.Cancellation);
                RecordPhase("changing the shell theme variant and running layout");
                window.RequestedThemeVariant = window.ActualThemeVariant == ThemeVariant.Dark ? ThemeVariant.Light : ThemeVariant.Dark;
                window.UpdateLayout();
                RecordPhase("closing the shell before the accent checks");
            }

            void Publish(PlatformColorValues values)
            {
                string signal = $"accent={values.AccentColor1}, variant={values.ThemeVariant}";
                RecordPhase($"publishing platform signal ({signal})");
                platform.Publish(values);
                RecordPhase($"draining dispatcher after platform signal ({signal})");
                BooruComponentDispatcher.DrainJobs();
            }

            void RecordPhase(string next)
            {
                phase = next;
                BooruComponentDispatcher.RecordPhase(next);
            }

            void Diagnose(Action action)
            {
                try { action(); }
                catch (Exception error)
                {
                    // FollowApplied captures the workspace layout delegate. A surviving callback can belong to
                    // a shell from an earlier fixture, even when this case did not create its own window.
                    var applied = (Action?)typeof(ThemeRuntime).GetField(nameof(ThemeRuntime.Applied), staticPrivate)!.GetValue(null);
                    string layoutOwners = string.Join(" | ", (applied?.GetInvocationList() ?? [])
                        .Select(handler => handler.Target?.GetType().GetField("reapply", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                            ?.GetValue(handler.Target) as Action)
                        .Select(callback => callback?.Target)
                        .OfType<MainWindow>()
                        .Select(DescribeWindow));
                    var host = (ThemeRuntimeHost?)runtimeHost.GetValue(null);
                    var variantHost = AvaloniaLocator.Current.GetService<IThemeVariantHost>();
                    string dark = host?.Current(ThemeVariant.Dark)?.Colors[accent].ToString() ?? "none";
                    string light = host?.Current(ThemeVariant.Light)?.Colors[accent].ToString() ?? "none";
                    throw new InvalidOperationException(
                        $"Accent fixture (afterShell={afterShell}), dispatcher phase: {phase}; fixture shell: {DescribeWindow(shell)}; "
                        + $"shell layout subscribers: [{layoutOwners}]; "
                        + $"app variant={app.ActualThemeVariant}, current app={ReferenceEquals(app, Application.Current)}, "
                        + $"variant host={variantHost?.GetType().Name ?? "none"}, same variant host={ReferenceEquals(app, variantHost)}; "
                        + $"runtime installed={host != null}, generated dictionary={host?.Generated != null}, "
                        + $"dark tokens={host?.CurrentTokens(ThemeTokenTheme.Dark) != null}, "
                        + $"light tokens={host?.CurrentTokens(ThemeTokenTheme.Light) != null}, dark accent={dark}, light accent={light}; "
                        + $"system accent={SystemAccentService.Snapshot}, fake handlers={platform.ColorSubscriptions.Length}.", error);
                }
            }

            static string DescribeWindow(MainWindow? window)
            {
                if (window == null) return "none";
                string identity = $"{window.GetType().Name}#{RuntimeHelpers.GetHashCode(window):x}";
                return window.Dispatcher.CheckAccess()
                    ? $"{identity}, variant={window.ActualThemeVariant}, visible={window.IsVisible}, closed={window.PlatformImpl == null}"
                    : $"{identity}, owned by a different dispatcher";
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
