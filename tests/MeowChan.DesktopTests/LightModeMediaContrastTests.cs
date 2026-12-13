using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

/// <summary>
/// r36-lightmode-media: targeted WCAG AA/AAA contrast and live-theming checks for Media, Gallery,
/// Filmstrip, Viewer, Video transport, and Tagging controls across Light, Dark, fixed presets
/// (Sepia, ClassicDark, ClassicLight), all six Theme Studio accent presets, and OS High Contrast.
/// </summary>
[Collection("Avalonia global state")]
public sealed class LightModeMediaContrastTests
{
    private static IEnumerable<(string Name, bool IsLight, bool IsHighContrast, ThemePalette Palette)> AllBundledPalettes()
    {
        ThemePaletteBase dark = ThemePaletteTests.Base(ThemeTokenTheme.Dark);
        ThemePaletteBase light = ThemePaletteTests.Base(ThemeTokenTheme.Light);

        yield return ("Dark", false, false, ThemePalette.Build(dark));
        yield return ("Light", true, false, ThemePalette.Build(light));
        yield return (ThemePreference.ClassicDark, false, false, WorkspaceThemePresets.BuildClassic(dark, ThemePreference.ClassicDark));
        yield return (ThemePreference.ClassicLight, true, false, WorkspaceThemePresets.BuildClassic(light, ThemePreference.ClassicLight));
        yield return (ThemePreference.Sepia, true, false, WorkspaceThemePresets.BuildSepia(light));
        yield return (WorkspaceThemePresets.HighContrastDark, false, true, WorkspaceThemePresets.BuildHighContrast(dark));
        yield return (WorkspaceThemePresets.HighContrastLight, true, true, WorkspaceThemePresets.BuildHighContrast(light));

        foreach (ThemeAccentPreset preset in ThemeAccentPresets.All)
        {
            ThemeColorOverrides overrides = ThemeAccentPresets.Apply(ThemeColorOverrides.Empty, preset,
                theme => (theme == ThemeTokenTheme.Dark ? dark : light).Colors["Workspace.Accent"]);
            foreach (ThemePaletteBase basis in new[] { dark, light })
            {
                ThemePreview preview = ThemeCustomization.Preview(basis, overrides.ColorsFor(basis.Theme));
                Assert.True(preview.Accepted, $"{basis.Theme}/{preset.Id} must pass the base contrast gate.");
                yield return ($"{basis.Theme}/{preset.Id}", basis.Theme == ThemeTokenTheme.Light, false, preview.Palette);
            }
        }
    }

    private static string HexWithOpacity(Color color, double opacity)
    {
        byte alpha = (byte)Math.Clamp((int)Math.Round(color.A * opacity), 0, 255);
        return ThemePalette.Hex(Color.FromArgb(alpha, color.R, color.G, color.B));
    }

    [Fact]
    public void StampBadgeUsesOnAccentAndPassesWcagAcrossAllPalettes()
    {
        int checkedPalettes = 0;
        foreach (var (name, _, isHighContrast, palette) in AllBundledPalettes())
        {
            checkedPalettes++;
            string onAccent = ThemePalette.Hex(palette.Colors["Workspace.OnAccent"]);
            string accent = ThemePalette.Hex(palette.Colors["Workspace.Accent"]);
            double ratio = ContrastRules.Contrast(onAccent, accent);
            double minimum = isHighContrast ? 7.0 : 4.5;
            Assert.True(ratio >= minimum,
                $"{name}: StampBadge Workspace.OnAccent ({onAccent}) on Workspace.Accent ({accent}) = {ratio:0.00}:1 (< {minimum:0.0}:1).");
        }
        Assert.Equal(19, checkedPalettes);

        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Border badge = QuickTagSurface.StampBadge();
            var pulse = Assert.IsType<Avalonia.Controls.Shapes.Path>(badge.Child);
            SolidColorBrush lightOnAccent = new(Color.FromRgb(0xFF, 0xFF, 0xFF));
            SolidColorBrush darkOnAccent = new(Color.FromRgb(0x07, 0x07, 0x0A));
            SolidColorBrush decoyText = new(Color.FromRgb(0x1D, 0x1C, 0x1A));

            var lightDict = new ResourceDictionary
            {
                ["Workspace.OnAccent"] = lightOnAccent,
                ["Workspace.Text"] = decoyText,
            };
            var darkDict = new ResourceDictionary
            {
                ["Workspace.OnAccent"] = darkOnAccent,
                ["Workspace.Text"] = decoyText,
            };
            var merged = new ResourceDictionary();
            merged.ThemeDictionaries[ThemeVariant.Light] = lightDict;
            merged.ThemeDictionaries[ThemeVariant.Dark] = darkDict;

            var window = new Window { Width = 200, Height = 120, Content = badge, RequestedThemeVariant = ThemeVariant.Light };
            window.Resources.MergedDictionaries.Add(merged);
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                Assert.Same(lightOnAccent, pulse.Stroke);

                window.RequestedThemeVariant = ThemeVariant.Dark;
                Dispatcher.UIThread.RunJobs();
                Assert.Same(darkOnAccent, pulse.Stroke);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void VideoLoopRangeOpacityPassesWcagAcrossAllPalettesAndIsOpaqueInHighContrast()
    {
        Assert.Equal(1.0, GalleryVideoPlayer.LoopRangeOpacity(light: true, highContrast: true));
        Assert.Equal(1.0, GalleryVideoPlayer.LoopRangeOpacity(light: false, highContrast: true));

        int checkedPalettes = 0;
        foreach (var (name, isLight, isHighContrast, palette) in AllBundledPalettes())
        {
            checkedPalettes++;
            double opacity = GalleryVideoPlayer.LoopRangeOpacity(isLight, isHighContrast);
            Color accent = palette.Colors["Workspace.Accent"];
            string top = HexWithOpacity(accent, opacity);

            foreach (string surfaceKey in new[] { "Workspace.Overlay", "Workspace.Panel", "Workspace.Background" })
            {
                string surface = ThemePalette.Hex(palette.Colors[surfaceKey]);
                string composite = ContrastRules.CompositeOver(top, surface);
                double ratio = ContrastRules.Contrast(composite, surface);
                Assert.True(ratio >= 3.0,
                    $"{name}: A-B loop range ({top}) on {surfaceKey} ({surface}) -> {composite} = {ratio:0.00}:1 (< 3.0:1).");
            }
        }
        Assert.Equal(19, checkedPalettes);
    }

    [Fact]
    public void GalleryOverlayAndFilmstripReadabilityHoldOverPureBlackAndWhiteMedia()
    {
        // Preserves existing non-HC contract while forcing full opacity under OS High Contrast.
        Assert.Equal((byte)255, GalleryViewer.OverlaySurfaceAlpha(light: true, panelDocked: true));
        Assert.Equal((byte)238, GalleryViewer.OverlaySurfaceAlpha(light: true, panelDocked: false));
        Assert.Equal((byte)232, GalleryViewer.OverlaySurfaceAlpha(light: false, panelDocked: false));
        Assert.Equal((byte)255, GalleryViewer.OverlaySurfaceAlpha(light: true, panelDocked: false, highContrast: true));
        Assert.Equal((byte)255, GalleryViewer.OverlaySurfaceAlpha(light: false, panelDocked: false, highContrast: true));
        Assert.Equal(1.0, GalleryViewer.FilmstripOverlayOpacity(light: true, highContrast: true));
        Assert.Equal(1.0, GalleryViewer.FilmstripOverlayOpacity(light: false, highContrast: true));

        foreach (var (name, isLight, isHighContrast, palette) in AllBundledPalettes().Take(7))
        {
            Color overlay = palette.Colors["Workspace.Overlay"];
            string text = ThemePalette.Hex(palette.Colors["Workspace.Text"]);
            string muted = ThemePalette.Hex(palette.Colors["Workspace.Muted"]);

            double filmstripOpacity = GalleryViewer.FilmstripOverlayOpacity(isLight, isHighContrast);
            string filmstripTop = HexWithOpacity(overlay, filmstripOpacity);
            foreach (string under in new[] { "#000000", "#FFFFFF" })
            {
                string effective = ContrastRules.CompositeOver(filmstripTop, under);
                double textRatio = ContrastRules.Contrast(text, effective);
                double mutedRatio = ContrastRules.Contrast(muted, effective);
                Assert.True(textRatio >= 4.5,
                    $"{name}: filmstrip text ({text}) over {under} -> {effective} = {textRatio:0.00}:1 (< 4.5:1).");
                Assert.True(mutedRatio >= 4.5,
                    $"{name}: filmstrip muted ({muted}) over {under} -> {effective} = {mutedRatio:0.00}:1 (< 4.5:1).");
            }

            byte barAlpha = GalleryViewer.OverlaySurfaceAlpha(isLight, panelDocked: false, highContrast: isHighContrast);
            string barTop = ThemePalette.Hex(Color.FromArgb(barAlpha, overlay.R, overlay.G, overlay.B));
            foreach (string under in new[] { "#000000", "#FFFFFF" })
            {
                string effective = ContrastRules.CompositeOver(barTop, under);
                double textRatio = ContrastRules.Contrast(text, effective);
                Assert.True(textRatio >= 4.5,
                    $"{name}: overlay bar text ({text}) over {under} -> {effective} = {textRatio:0.00}:1 (< 4.5:1).");
                if (isLight || isHighContrast)
                {
                    double mutedRatio = ContrastRules.Contrast(muted, effective);
                    Assert.True(mutedRatio >= 4.5,
                        $"{name}: overlay bar muted ({muted}) over {under} -> {effective} = {mutedRatio:0.00}:1 (< 4.5:1).");
                }
            }
        }
    }

    [Fact]
    public void PlaceholdersEmptyStatesAndTagCategoryHeadersPassWcagAcrossAllPalettes()
    {
        string[] categories =
        [
            "Workspace.TagCategory.Artist",
            "Workspace.TagCategory.Copyright",
            "Workspace.TagCategory.Character",
            "Workspace.TagCategory.Meta",
            "Workspace.TagCategory.General",
        ];

        int checkedPalettes = 0;
        foreach (var (name, _, _, palette) in AllBundledPalettes())
        {
            checkedPalettes++;
            string placeholder = ThemePalette.Hex(palette.Colors["Workspace.LoadingPlaceholder"]);
            string emptyText = ThemePalette.Hex(palette.Colors["Workspace.EmptyStateText"]);
            string emptyIcon = ThemePalette.Hex(palette.Colors["Workspace.EmptyStateIcon"]);
            string error = ThemePalette.Hex(palette.Colors["Workspace.Error"]);
            string focusRing = ThemePalette.Hex(palette.Colors["Workspace.FocusRing"]);
            string dividerStrong = ThemePalette.Hex(palette.Colors["Workspace.DividerStrong"]);

            double placeholderRatio = ContrastRules.Contrast(emptyText, placeholder);
            Assert.True(placeholderRatio >= 4.5,
                $"{name}: EmptyStateText ({emptyText}) on LoadingPlaceholder ({placeholder}) = {placeholderRatio:0.00}:1 (< 4.5:1).");

            foreach (string surfaceKey in new[] { "Workspace.Background", "Workspace.Panel", "Workspace.Card" })
            {
                string surface = ThemePalette.Hex(palette.Colors[surfaceKey]);
                Assert.True(ContrastRules.Contrast(emptyIcon, surface) >= 3.0,
                    $"{name}: EmptyStateIcon on {surfaceKey} < 3.0:1.");
                Assert.True(ContrastRules.Contrast(error, surface) >= 4.5,
                    $"{name}: Error ({error}) on {surfaceKey} ({surface}) < 4.5:1.");
                Assert.True(ContrastRules.Contrast(focusRing, surface) >= 3.0,
                    $"{name}: FocusRing ({focusRing}) on {surfaceKey} ({surface}) < 3.0:1.");
                Assert.True(ContrastRules.Contrast(dividerStrong, surface) >= 3.0,
                    $"{name}: DividerStrong ({dividerStrong}) on {surfaceKey} ({surface}) < 3.0:1.");

                foreach (string category in categories)
                {
                    string catHex = ThemePalette.Hex(palette.Colors[category]);
                    double catRatio = ContrastRules.Contrast(catHex, surface);
                    Assert.True(catRatio >= 4.5,
                        $"{name}: {category} ({catHex}) on {surfaceKey} ({surface}) = {catRatio:0.00}:1 (< 4.5:1).");
                }
            }
        }
        Assert.Equal(19, checkedPalettes);
    }

    [Fact]
    public void MediaOverlayScrimResolutionAndContrastHoldInLightDarkAndHighContrast()
    {
        ThemePaletteBase dark = ThemePaletteTests.Base(ThemeTokenTheme.Dark);
        ThemePaletteBase light = ThemePaletteTests.Base(ThemeTokenTheme.Light);
        ThemePalette[] palettes =
        [
            ThemePalette.Build(dark),
            ThemePalette.Build(light),
            WorkspaceThemePresets.BuildHighContrast(dark),
            WorkspaceThemePresets.BuildHighContrast(light),
        ];

        string favHex = ThemePalette.Hex(VideoPlayMark.FavoriteColor);
        string ratingHex = ThemePalette.Hex(VideoPlayMark.RatingColor);

        foreach (ThemePalette palette in palettes)
        {
            string scrim = ThemePalette.Hex(palette.Colors["Workspace.MediaOverlayScrim"]);
            string onScrim = ThemePalette.Hex(palette.Colors["Workspace.OnMediaOverlayScrim"]);
            foreach (string under in new[] { "#000000", "#FFFFFF" })
            {
                string effective = ContrastRules.CompositeOver(scrim, under);
                Assert.True(ContrastRules.Contrast(onScrim, effective) >= 4.5,
                    $"{palette.Theme}: OnMediaOverlayScrim on {scrim} over {under} < 4.5:1.");
                Assert.True(ContrastRules.Contrast(favHex, effective) >= 3.0,
                    $"{palette.Theme}: FavoriteColor on {scrim} over {under} < 3.0:1.");
                Assert.True(ContrastRules.Contrast(ratingHex, effective) >= 3.0,
                    $"{palette.Theme}: RatingColor on {scrim} over {under} < 3.0:1.");
            }
        }

        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();

            // Static fallback defaults remain WCAG-compliant dark-scrim overlays when resources are absent.
            string fallbackScrim = ThemePalette.Hex(VideoPlayMark.DiscColor);
            string fallbackGlyph = ThemePalette.Hex(VideoPlayMark.GlyphColor);
            foreach (string under in new[] { "#000000", "#FFFFFF" })
            {
                string effective = ContrastRules.CompositeOver(fallbackScrim, under);
                Assert.True(ContrastRules.Contrast(fallbackGlyph, effective) >= 4.5);
            }

            // Theme-variant-aware resolution for MediaOverlay* and MediaLabel.* inside a themed window.
            var probe = new Border();
            var lightDict = new ResourceDictionary
            {
                ["Workspace.MediaOverlayScrim"] = new SolidColorBrush(Color.FromArgb(0xDE, 0x18, 0x1A, 0x1F)),
                ["Workspace.MediaOverlayBorder"] = new SolidColorBrush(Color.FromArgb(0xA6, 0xFF, 0xFF, 0xFF)),
                ["Workspace.OnMediaOverlayScrim"] = new SolidColorBrush(Colors.White),
                ["Workspace.MediaLabel.yellow"] = Color.FromRgb(0x94, 0x62, 0x00),
            };
            var darkDict = new ResourceDictionary
            {
                ["Workspace.MediaOverlayScrim"] = new SolidColorBrush(Color.FromArgb(0xF2, 0x00, 0x00, 0x00)),
                ["Workspace.MediaOverlayBorder"] = new SolidColorBrush(Colors.White),
                ["Workspace.OnMediaOverlayScrim"] = new SolidColorBrush(Colors.White),
                ["Workspace.MediaLabel.yellow"] = Color.FromRgb(0xF5, 0xC4, 0x00),
            };
            var merged = new ResourceDictionary();
            merged.ThemeDictionaries[ThemeVariant.Light] = lightDict;
            merged.ThemeDictionaries[ThemeVariant.Dark] = darkDict;

            var playMark = new VideoPlayMarkView();
            var host = new StackPanel { Children = { probe, playMark } };
            var window = new Window { Width = 240, Height = 160, Content = host, RequestedThemeVariant = ThemeVariant.Light };
            window.Resources.MergedDictionaries.Add(merged);
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                Assert.Same(lightDict["Workspace.MediaOverlayScrim"], VideoPlayMark.ResolveMediaOverlayScrim(probe));
                Assert.Same(lightDict["Workspace.MediaOverlayBorder"], VideoPlayMark.ResolveMediaOverlayBorder(probe));
                Assert.Same(lightDict["Workspace.MediaOverlayScrim"], playMark.Background);
                Assert.Same(lightDict["Workspace.MediaOverlayBorder"], playMark.BorderBrush);
                Assert.Equal(Color.FromRgb(0x94, 0x62, 0x00), MediaLabelText.Of(probe, "yellow"));

                window.RequestedThemeVariant = ThemeVariant.Dark;
                Dispatcher.UIThread.RunJobs();
                Assert.Same(darkDict["Workspace.MediaOverlayScrim"], VideoPlayMark.ResolveMediaOverlayScrim(probe));
                Assert.Same(darkDict["Workspace.MediaOverlayBorder"], VideoPlayMark.ResolveMediaOverlayBorder(probe));
                Assert.Same(darkDict["Workspace.MediaOverlayScrim"], playMark.Background);
                Assert.Same(darkDict["Workspace.MediaOverlayBorder"], playMark.BorderBrush);
                Assert.Equal(Color.FromRgb(0xF5, 0xC4, 0x00), MediaLabelText.Of(probe, "yellow"));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void MediaAndGalleryControlsFollowLiveThemeAppliesAndSemanticTokens()
    {
        string Read(string relative) => System.IO.File.ReadAllText(ThemePaletteTests.Root(relative));

        foreach (string liveFile in new[]
        {
            "Desktop/VideoPlayMark.cs",
            "Desktop/Controls/MediaBadges.cs",
            "Desktop/GalleryViewer.Favorites.cs",
            "Desktop/GalleryViewer.RatingBadge.cs",
            "Desktop/GalleryViewer.Background.cs",
            "Desktop/GalleryEdgeZones.cs",
            "Desktop/GalleryViewer.BlurredBackdrop.cs",
            "Desktop/GalleryVideoPlayer.Transport.cs",
            "Desktop/Controls/QuickTagSurface.cs",
        })
        {
            Assert.Contains("ThemeRuntime.FollowApplied(", Read(liveFile), StringComparison.Ordinal);
        }

        string quickTag = Read("Desktop/Controls/QuickTagSurface.cs");
        int stampAt = quickTag.IndexOf("internal static Border StampBadge()", StringComparison.Ordinal);
        Assert.True(stampAt > 0);
        string stampSection = quickTag[stampAt..Math.Min(quickTag.Length, stampAt + 600)];
        Assert.Contains("DynamicResourceExtension(\"Workspace.OnAccent\")", stampSection, StringComparison.Ordinal);
        Assert.DoesNotContain("DynamicResourceExtension(\"Workspace.Text\")", stampSection, StringComparison.Ordinal);

        string watcherPreview = Read("Desktop/GalleryViewer.WatcherPreview.cs");
        Assert.Contains("Classes = { \"primary\" }", watcherPreview, StringComparison.Ordinal);
        Assert.DoesNotContain("Classes = { \"subtle\" }", watcherPreview, StringComparison.Ordinal);

        string ratingBadge = Read("Desktop/GalleryViewer.RatingBadge.cs");
        Assert.Contains("\"Workspace.MediaOverlayScrim\"", ratingBadge, StringComparison.Ordinal);
        Assert.Contains("\"Workspace.MediaOverlayBorder\"", ratingBadge, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Workspace.MediaScrim\"", ratingBadge, StringComparison.Ordinal);

        foreach (string placeholderFile in new[]
        {
            "Desktop/Controls/GalleryFilmstrip.cs",
            "Desktop/Views/Media/SimilarPhotosWindow.cs",
        })
        {
            string source = Read(placeholderFile);
            Assert.Contains("\"Workspace.LoadingPlaceholder\"", source, StringComparison.Ordinal);
            Assert.Contains("\"Workspace.EmptyStateText\"", source, StringComparison.Ordinal);
        }

        string taggingThumbnail = Read("Desktop/Views/Tagging/TaggingThumbnail.cs");
        Assert.Contains("new TileLoadingSkeleton", taggingThumbnail, StringComparison.Ordinal);
        Assert.Contains("\"Workspace.EmptyStateText\"", taggingThumbnail, StringComparison.Ordinal);
    }
}
