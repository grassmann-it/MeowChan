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

    // Public name constants resolved inside tests – avoids exposing internals in public signatures.
    private const string ExpectedKWin = "KWin";
    private const string ExpectedHyprland = "Hyprland";
    private const string ExpectedNiri = "Niri";
    private const string ExpectedWayfire = "Wayfire";
    private const string ExpectedSway = "Sway";
    private const string ExpectedGnome = "Gnome";
    private const string ExpectedPicom = "Picom";

    [Theory]
    [InlineData("HYPRLAND_INSTANCE_SIGNATURE", "sig-1", ExpectedHyprland, "CompositorRule", "Transparent", false, false)]
    [InlineData("NIRI_SOCKET", "/run/user/1000/niri.sock", ExpectedNiri, "CompositorRule", "Transparent", false, false)]
    [InlineData("WAYFIRE_SOCKET", "/tmp/wayfire.sock", ExpectedWayfire, "CompositorRule", "Transparent", false, false)]
    [InlineData("SWAYSOCK", "/run/user/1000/sway-ipc.sock", ExpectedSway, "CompositorRule", "Transparent", false, false)]
    [InlineData("XDG_CURRENT_DESKTOP", "KDE", ExpectedKWin, "NativeBlurBehind", "Blur", true, false)]
    [InlineData("XDG_CURRENT_DESKTOP", "plasma", ExpectedKWin, "NativeBlurBehind", "Blur", true, false)]
    [InlineData("KDE_FULL_SESSION", "true", ExpectedKWin, "NativeBlurBehind", "Blur", true, false)]
    [InlineData("XDG_CURRENT_DESKTOP", "Hyprland", ExpectedHyprland, "CompositorRule", "Transparent", false, false)]
    [InlineData("XDG_CURRENT_DESKTOP", "swayfx", ExpectedSway, "CompositorRule", "Transparent", false, false)]
    [InlineData("XDG_CURRENT_DESKTOP", "niri", ExpectedNiri, "CompositorRule", "Transparent", false, false)]
    [InlineData("XDG_CURRENT_DESKTOP", "wayfire", ExpectedWayfire, "CompositorRule", "Transparent", false, false)]
    [InlineData("XDG_CURRENT_DESKTOP", "ubuntu:GNOME", ExpectedGnome, "None", "None", false, true)]
    [InlineData("XDG_SESSION_DESKTOP", "gnome", ExpectedGnome, "None", "None", false, true)]
    [InlineData("DESKTOP_SESSION", "picom", ExpectedPicom, "CompositorRule", "Transparent", false, false)]
    [InlineData("XDG_CURRENT_DESKTOP", "unrecognized", "Unknown", "None", "None", false, false)]
    public void EnvironmentVariablesDetectCompositorAndBlurCapabilities(
        string variable,
        string value,
        string expectedKind,
        string expectedBlur,
        string expectedOptIn,
        bool expectedAutoAllowed,
        bool expectedWarning)
    {
        var kind = Enum.Parse<LinuxCompositorKind>(expectedKind);
        var blur = Enum.Parse<LinuxBlurSupport>(expectedBlur);
        WindowTransparencyLevel optIn = expectedOptIn switch
        {
            "Blur" => WindowTransparencyLevel.Blur,
            "Transparent" => WindowTransparencyLevel.Transparent,
            "None" => WindowTransparencyLevel.None,
            _ => throw new ArgumentOutOfRangeException(nameof(expectedOptIn), expectedOptIn, null)
        };

        LinuxCompositorInfo info = LinuxCompositor.DetectLinux(key => key == variable ? value : null);

        Assert.Equal(kind, info.Kind);
        Assert.Equal(blur, info.BlurSupport);
        Assert.Equal(optIn, info.RecommendedOptInLevel);
        Assert.Equal(expectedAutoAllowed, info.AllowsAutoTransparency);
        Assert.Equal(expectedWarning, info.HasNoBlurWarning);
        Assert.Equal(blur == LinuxBlurSupport.NativeBlurBehind, info.SupportsNativeBlur);
        Assert.Equal(blur == LinuxBlurSupport.CompositorRule, info.SupportsCompositorRuleBlur);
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
    [InlineData(ExpectedKWin, "KWin", "native blur-behind (_KDE_NET_WM_BLUR_BEHIND_REGION)", "Blur", "yes")]
    [InlineData(ExpectedHyprland, "Hyprland", "Transparent + compositor rule", "Transparent", "no")]
    [InlineData(ExpectedPicom, "picom", "Transparent + compositor rule", "Transparent", "no")]
    [InlineData(ExpectedGnome, "GNOME", "no blur on X11/XWayland (warning)", "None", "no")]
    public void PlatformDiagnosticsCompositorEntryIsInformationalAndNamesPolicy(string kindName, string displayName,
        string expectedPolicy, string expectedOptIn, string expectedAutomatic)
    {
        var kind = Enum.Parse<LinuxCompositorKind>(kindName);
        DiagnosticEntry entry = PlatformDiagnostics.CompositorEntry(LinuxCompositor.Info(kind, "test"));
        Assert.Equal(PlatformDiagnostics.CompositorKey, entry.Key);
        Assert.Equal(DiagnosticKind.Information, entry.Kind);
        Assert.False(entry.IsProblem);
        Assert.Null(entry.Target);
        Assert.Equal($"Linux compositor: {displayName} ({expectedPolicy})", entry.Summary);
        Assert.Contains("Detection source: test", entry.Details, StringComparison.Ordinal);
        Assert.Contains("WM_CLASS: MeowChan", entry.Details, StringComparison.Ordinal);
        Assert.Contains($"Recommended opt-in level: {expectedOptIn}; auto-transparency allowed: {expectedAutomatic}",
            entry.Details, StringComparison.Ordinal);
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
