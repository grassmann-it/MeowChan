using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Media;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class LinuxEffectsFx10Tests : IDisposable
{
    public LinuxEffectsFx10Tests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    [Theory]
    [InlineData("HYPRLAND_INSTANCE_SIGNATURE", "sig-1", LinuxCompositorKind.Hyprland, LinuxBlurSupport.CompositorRule, WindowTransparencyLevel.Transparent, false, false)]
    [InlineData("NIRI_SOCKET", "/run/user/1000/niri.sock", LinuxCompositorKind.Niri, LinuxBlurSupport.CompositorRule, WindowTransparencyLevel.Transparent, false, false)]
    [InlineData("WAYFIRE_SOCKET", "/tmp/wayfire.sock", LinuxCompositorKind.Wayfire, LinuxBlurSupport.CompositorRule, WindowTransparencyLevel.Transparent, false, false)]
    [InlineData("SWAYSOCK", "/run/user/1000/sway-ipc.sock", LinuxCompositorKind.Sway, LinuxBlurSupport.CompositorRule, WindowTransparencyLevel.Transparent, false, false)]
    [InlineData("XDG_CURRENT_DESKTOP", "KDE", LinuxCompositorKind.KWin, LinuxBlurSupport.NativeBlurBehind, WindowTransparencyLevel.Blur, true, false)]
    [InlineData("XDG_CURRENT_DESKTOP", "plasma", LinuxCompositorKind.KWin, LinuxBlurSupport.NativeBlurBehind, WindowTransparencyLevel.Blur, true, false)]
    [InlineData("KDE_FULL_SESSION", "true", LinuxCompositorKind.KWin, LinuxBlurSupport.NativeBlurBehind, WindowTransparencyLevel.Blur, true, false)]
    [InlineData("XDG_CURRENT_DESKTOP", "Hyprland", LinuxCompositorKind.Hyprland, LinuxBlurSupport.CompositorRule, WindowTransparencyLevel.Transparent, false, false)]
    [InlineData("XDG_CURRENT_DESKTOP", "swayfx", LinuxCompositorKind.Sway, LinuxBlurSupport.CompositorRule, WindowTransparencyLevel.Transparent, false, false)]
    [InlineData("XDG_CURRENT_DESKTOP", "niri", LinuxCompositorKind.Niri, LinuxBlurSupport.CompositorRule, WindowTransparencyLevel.Transparent, false, false)]
    [InlineData("XDG_CURRENT_DESKTOP", "wayfire", LinuxCompositorKind.Wayfire, LinuxBlurSupport.CompositorRule, WindowTransparencyLevel.Transparent, false, false)]
    [InlineData("XDG_CURRENT_DESKTOP", "ubuntu:GNOME", LinuxCompositorKind.Gnome, LinuxBlurSupport.None, WindowTransparencyLevel.None, false, true)]
    [InlineData("XDG_SESSION_DESKTOP", "gnome", LinuxCompositorKind.Gnome, LinuxBlurSupport.None, WindowTransparencyLevel.None, false, true)]
    public void EnvironmentVariablesDetectCompositorAndBlurCapabilities(
        string variable,
        string value,
        LinuxCompositorKind expectedKind,
        LinuxBlurSupport expectedBlur,
        WindowTransparencyLevel expectedOptIn,
        bool expectedAutoAllowed,
        bool expectedWarning)
    {
        LinuxCompositorInfo info = LinuxCompositor.DetectLinux(key => key == variable ? value : null);

        Assert.Equal(expectedKind, info.Kind);
        Assert.Equal(expectedBlur, info.BlurSupport);
        Assert.Equal(expectedOptIn, info.RecommendedOptInLevel);
        Assert.Equal(expectedAutoAllowed, info.AllowsAutoTransparency);
        Assert.Equal(expectedWarning, info.HasNoBlurWarning);
        Assert.Equal(expectedKind == LinuxCompositorKind.KWin, info.SupportsNativeBlur);
        Assert.Equal(expectedBlur == LinuxBlurSupport.CompositorRule, info.SupportsCompositorRuleBlur);
    }

    [Fact]
    public void DedicatedCompositorSocketTakesPrecedenceOverGenericDesktopVariables()
    {
        LinuxCompositorInfo info = LinuxCompositor.DetectLinux(key => key switch
        {
            "HYPRLAND_INSTANCE_SIGNATURE" => "instance-42",
            "XDG_CURRENT_DESKTOP" => "GNOME",
            _ => null
        });

        Assert.Equal(LinuxCompositorKind.Hyprland, info.Kind);
        Assert.False(info.HasNoBlurWarning);
    }

    [Fact]
    public void X11ProbeDetectsPicomAndKWinWithoutBreakingIsolatedOpenbox()
    {
        LinuxCompositorInfo picom = LinuxCompositor.DetectLinux(
            key => key switch { "DISPLAY" => ":0", "XDG_CURRENT_DESKTOP" => "i3", _ => null },
            () => new X11CompositorProbe("i3", "picom"));
        Assert.Equal(LinuxCompositorKind.Picom, picom.Kind);
        Assert.Equal(LinuxBlurSupport.CompositorRule, picom.BlurSupport);
        Assert.Equal(WindowTransparencyLevel.Transparent, picom.RecommendedOptInLevel);
        Assert.False(picom.AllowsAutoTransparency);

        LinuxCompositorInfo kwin = LinuxCompositor.DetectLinux(
            key => key == "DISPLAY" ? ":0" : null,
            () => new X11CompositorProbe("KWin", null));
        Assert.Equal(LinuxCompositorKind.KWin, kwin.Kind);
        Assert.True(kwin.SupportsNativeBlur);
        Assert.True(kwin.AllowsAutoTransparency);

        LinuxCompositorInfo openbox = LinuxCompositor.DetectLinux(
            key => key == "DISPLAY" ? ":99" : null,
            () => new X11CompositorProbe("Openbox", null));
        Assert.Equal(LinuxCompositorKind.Unknown, openbox.Kind);
        Assert.Equal(LinuxBlurSupport.None, openbox.BlurSupport);
        Assert.Equal(WindowTransparencyLevel.None, openbox.RecommendedOptInLevel);
    }

    [Fact]
    public void X11ProbeIsSkippedWithoutDisplayAndFailuresFallBackSilentlyToUnknown()
    {
        bool probed = false;
        LinuxCompositorInfo noDisplay = LinuxCompositor.DetectLinux(_ => null, () =>
        {
            probed = true;
            return new X11CompositorProbe("KWin", "picom");
        });
        Assert.False(probed);
        Assert.Equal(LinuxCompositorKind.Unknown, noDisplay.Kind);

        LinuxCompositorInfo thrown = LinuxCompositor.DetectLinux(
            key => key == "DISPLAY" ? ":0" : null,
            () => throw new InvalidOperationException("libX11 unavailable"));
        Assert.Equal(LinuxCompositorKind.Unknown, thrown.Kind);
    }

    [Theory]
    [InlineData(LinuxCompositorKind.KWin, "native blur-behind")]
    [InlineData(LinuxCompositorKind.Hyprland, "Transparent + compositor rule")]
    [InlineData(LinuxCompositorKind.Picom, "Transparent + compositor rule")]
    [InlineData(LinuxCompositorKind.Gnome, "no blur warning")]
    [InlineData(LinuxCompositorKind.Unknown, "no blur detected")]
    public void PlatformDiagnosticsCompositorEntryIsInformationalAndNamesPolicy(LinuxCompositorKind kind, string expectedFragment)
    {
        DiagnosticEntry entry = PlatformDiagnostics.CompositorEntry(LinuxCompositor.Info(kind, "test"));
        Assert.Equal(PlatformDiagnostics.CompositorKey, entry.Key);
        Assert.Equal(DiagnosticKind.Information, entry.Kind);
        Assert.False(entry.IsProblem);
        Assert.Null(entry.Target);
        Assert.Contains(expectedFragment, entry.Summary, StringComparison.Ordinal);
        Assert.Contains("WM_CLASS: MeowChan", entry.Details, StringComparison.Ordinal);
        Assert.Contains("remain opaque", entry.Details, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0.2, 0.4, 0.8, 51, 102, 204)]
    [InlineData(0.0, 1.0, 0.5, 0, 255, 128)]
    [InlineData(1.0, 0.0, 0.0, 255, 0, 0)]
    public void PortalRgbConversionMapsValidUnitComponents(double r, double g, double b, byte expectedR, byte expectedG, byte expectedB)
    {
        Assert.True(LinuxPortalAccent.TryFromNormalizedRgb(r, g, b, out Color color));
        Assert.Equal(Color.FromRgb(expectedR, expectedG, expectedB), color);
    }

    [Theory]
    [InlineData(-0.01, 0.5, 0.5)]
    [InlineData(0.5, 1.01, 0.5)]
    [InlineData(double.NaN, 0.5, 0.5)]
    [InlineData(0.5, double.PositiveInfinity, 0.5)]
    public void PortalRgbConversionRejectsOutOfRangeOrNonFiniteValues(double r, double g, double b)
    {
        Assert.False(LinuxPortalAccent.TryFromNormalizedRgb(r, g, b, out Color color));
        Assert.Equal(default, color);
    }

    [Fact]
    public async Task PortalAccentFallsBackSilentlyWithoutPlatformSettingsOrWhenAbandonedCallFails()
    {
        Assert.Null(LinuxPortalAccent.FromPlatformSettings(null));
        await LinuxPortalAccent.FinishAbandonedOperationAsync(Task.CompletedTask);
        await LinuxPortalAccent.FinishAbandonedOperationAsync(Task.FromException(new InvalidOperationException("portal offline")));
    }

    [Fact]
    public void AllCompositorTextsAndRecipesFormatCleanlyInAllTwelveLanguages()
    {
        LinuxCompositorKind[] kinds = Enum.GetValues<LinuxCompositorKind>();
        foreach (LanguageInfo language in Texts.Languages)
        {
            Texts.SetLanguage(language.Code);
            foreach (LinuxCompositorKind kind in kinds)
            {
                LinuxCompositorInfo info = LinuxCompositor.Info(kind, "test");
                string name = info.LocalizedName();
                string guidance = info.LocalizedGuidance();
                string recipe = info.LocalizedRecipe();

                Assert.False(string.IsNullOrWhiteSpace(name), $"{kind} name in {language.Code}");
                Assert.False(string.IsNullOrWhiteSpace(guidance), $"{kind} guidance in {language.Code}");
                Assert.False(string.IsNullOrWhiteSpace(recipe), $"{kind} recipe in {language.Code}");
                Assert.NotEqual(info.NameKey, name);
                Assert.NotEqual(info.GuidanceKey, guidance);
                Assert.NotEqual(info.RecipeKey, recipe);
                Assert.DoesNotContain("{0}", guidance, StringComparison.Ordinal);
                Assert.DoesNotContain("{1}", guidance, StringComparison.Ordinal);
                Assert.DoesNotContain("{0}", recipe, StringComparison.Ordinal);
                if (info.SupportsCompositorRuleBlur)
                {
                    Assert.Contains(LinuxCompositor.WmClass, guidance, StringComparison.Ordinal);
                    Assert.Contains(LinuxCompositor.WmClass, recipe, StringComparison.Ordinal);
                }
            }
        }
    }

    [Fact]
    public void GnomeGuidanceCarriesExplicitNoBlurWarningInEnglishAndGerman()
    {
        LinuxCompositorInfo gnome = LinuxCompositor.Info(LinuxCompositorKind.Gnome, "test");

        Texts.SetLanguage("en");
        Assert.Contains("no blur", gnome.LocalizedGuidance(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("no blur", gnome.LocalizedRecipe(), StringComparison.OrdinalIgnoreCase);

        Texts.SetLanguage("de");
        Assert.Contains("kein Blur", gnome.LocalizedGuidance(), StringComparison.Ordinal);
        Assert.Contains("Kein Blur", gnome.LocalizedRecipe(), StringComparison.Ordinal);
    }

    [Fact]
    public void HelpDocumentationDocumentsLinuxRecipesWmClassOpaqueViewerAndBatteryFallback()
    {
        string help = File.ReadAllText(RepoPath("docs/Help.md"));
        string program = File.ReadAllText(RepoPath("Program.cs"));

        Assert.Contains("WmClass = LinuxCompositor.WmClass", program, StringComparison.Ordinal);
        Assert.EndsWith("#linux-window-effects-and-compositor-recipes", HelpGuide.LinuxEffectsAddress, StringComparison.Ordinal);
        Assert.Contains("### Linux window effects and compositor recipes", help, StringComparison.Ordinal);

        foreach (string required in new[]
        {
            "WM_CLASS",
            "MeowChan",
            "KDE / KWin",
            "_KDE_NET_WM_BLUR_BEHIND_REGION",
            "Hyprland",
            "SwayFX",
            "niri",
            "background-effect",
            "Wayfire",
            "picom",
            "dual_kawase",
            "GNOME",
            "no blur",
            "kein Blur",
            "LibVLC",
            "opaque",
            "opak",
            "org.freedesktop.appearance",
            "accent-color"
        })
        {
            Assert.Contains(required, help, StringComparison.Ordinal);
        }
    }

    private static string RepoPath(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}
