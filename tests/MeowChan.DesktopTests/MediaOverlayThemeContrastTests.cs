using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaOverlayThemeContrastTests
{
    private static readonly string[] ImageExtremes = ["#000000", "#FFFFFF"];

    private static IEnumerable<(string Name, ThemePalette Palette)> AllProductThemes()
    {
        ThemePaletteBase dark = ThemePaletteTests.Base(ThemeTokenTheme.Dark);
        ThemePaletteBase light = ThemePaletteTests.Base(ThemeTokenTheme.Light);

        yield return ("Dark", ThemePalette.Build(dark));
        yield return ("DarkSoft", WorkspaceThemePresets.BuildDarkSoft(dark));
        yield return ("Light", ThemePalette.Build(light));
        yield return ("Sepia", WorkspaceThemePresets.BuildSepia(light));
        yield return ("HighContrastDark", WorkspaceThemePresets.BuildHighContrast(dark));
        yield return ("HighContrastLight", WorkspaceThemePresets.BuildHighContrast(light));

        // System Dark and System Light with custom / OS accent overrides.
        Color[] accents = [Color.Parse("#D93748"), Color.Parse("#2B8A57"), Color.Parse("#7C4DFF")];
        foreach (Color accent in accents)
        {
            yield return ($"SystemDark({ThemePalette.Hex(accent)})",
                WorkspaceThemePresets.WithAccent(ThemePalette.Build(dark), ThemeColorOverrides.Empty, accent));
            yield return ($"SystemLight({ThemePalette.Hex(accent)})",
                WorkspaceThemePresets.WithAccent(ThemePalette.Build(light), ThemeColorOverrides.Empty, accent));
        }
    }

    [Fact]
    public void OverlayScrimAndDrawerTokensMeetContrastAcrossAllThemes()
    {
        foreach (var (name, palette) in AllProductThemes())
        {
            string fg = ThemePalette.Hex(palette.Colors[WorkspaceTokens.OnMediaOverlayScrim]);
            string favorite = ThemePalette.Hex(VideoPlayMark.FavoriteColor);
            string rating = ThemePalette.Hex(VideoPlayMark.RatingColor);

            foreach (string scrimKey in new[]
            {
                WorkspaceTokens.MediaOverlayScrim,
                WorkspaceTokens.MediaOverlayScrimHover,
                WorkspaceTokens.MediaOverlayScrimPressed
            })
            {
                string scrim = ThemePalette.Hex(palette.Colors[scrimKey]);
                foreach (string under in ImageExtremes)
                {
                    string composite = ContrastRules.CompositeOver(scrim, under);
                    AssertContrast($"{name} {scrimKey} text over {under}", fg, composite, 4.5);
                    AssertContrast($"{name} {scrimKey} disabled icon (0.6) over {under}",
                        ContrastRules.Blend(fg, composite, 0.6), composite, 3.0);
                    AssertContrast($"{name} {scrimKey} favorite over {under}", favorite, composite, 3.0);
                    AssertContrast($"{name} {scrimKey} rating over {under}", rating, composite, 3.0);
                }
            }

            string drawer = ThemePalette.Hex(palette.Colors["Workspace.MediaBarScrim"]);
            string text = ThemePalette.Hex(palette.Colors["Workspace.Text"]);
            string muted = ThemePalette.Hex(palette.Colors["Workspace.Muted"]);
            foreach (string under in ImageExtremes)
            {
                string composite = ContrastRules.CompositeOver(drawer, under);
                AssertContrast($"{name} drawer text over {under}", text, composite, 4.5);
                AssertContrast($"{name} drawer muted over {under}", muted, composite, 4.5);
            }
        }
    }

    [Theory]
    [InlineData(ThemePreference.Dark, false, null)]
    [InlineData(ThemePreference.DarkSoft, false, null)]
    [InlineData(ThemePreference.Light, false, null)]
    [InlineData(ThemePreference.Sepia, false, null)]
    [InlineData(ThemePreference.System, false, "#5EC793")]
    [InlineData(ThemePreference.System, true, "#6F2876")]
    public void MountedOverlayHeaderAndBottomBarMeetContrastInEveryTheme(string preference, bool systemLight, string? customAccentHex) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using RenderTargetBitmap bitmap = new(new PixelSize(800, 600));
            FieldInfo runtimeHost = typeof(ThemeRuntime).GetField("s_host", BindingFlags.NonPublic | BindingFlags.Static)!;
            object? previousHost = runtimeHost.GetValue(null);
            runtimeHost.SetValue(null, null);
            Application app = Application.Current!;
            ThemeRuntime.Install(app);

            ThemeColorOverrides overrides = ThemeColorOverrides.Empty;
            if (customAccentHex != null)
            {
                ThemeTokenTheme target = systemLight ? ThemeTokenTheme.Light : ThemeTokenTheme.Dark;
                overrides = overrides.WithRole(target, ThemeUserColors.Accent, Color.Parse(customAccentHex));
            }
            Config config = new() { Theme = preference, ThemeOverrides = overrides };
            Assert.True(ThemeRuntime.TryApplyConfiguration(config, out _));

            ThemeVariant variant = preference == ThemePreference.System
                ? (systemLight ? ThemeVariant.Light : ThemeVariant.Dark)
                : ThemePreference.Variant(preference);

            bool marked = true;
            int? rating = 3;
            ReaderMediaSidebar sidebar = new(colorLabelActions: true)
            {
                Focusable = true,
                OpenTagsAsync = (_, _) => Task.CompletedTask
            };
            Control lockIcon = PanelDockDrag.CreateLockIndicator("OverlayThemeTestLock");
            lockIcon.IsVisible = true;
            sidebar.InsertLayoutLock(lockIcon);
            MediaStageBar bar = sidebar.AttachStageBar("OverlayThemeContrast", _ => false, sections: true);
            bar.EnableRating();
            bar.UseDirectColorEditor();
            bar.DirectColorEditor!.Configure(() => true, true, null, _ => Task.CompletedTask);
            sidebar.ConfigureFavorite(() => true, () => marked, () => Task.CompletedTask);
            sidebar.ConfigureRating(() => true, () => rating, _ => Task.CompletedTask);
            bar.SetPosition(1, 5, "1 of 5");
            bar.BindPositionJump(sidebar, _ => true);

            Window window = new()
            {
                Content = sidebar,
                Width = 620,
                Height = 760,
                RequestedThemeVariant = variant,
                Classes = { MotionPolicy.OffClass }
            };
            try
            {
                window.Show();
                sidebar.Describe("#5180789", "HZPcf0RbYAEidRt.jpg", "4000 × 3000", true, savedBytes: 2_621_440, mediumKey: "sample");
                sidebar.DescribeMediaHeader("#5180789",
                    new InlineLinkTarget("#5180789", "Open", "post", (_, _) => { }));
                sidebar.SetImageVerification(true);
                sidebar.SetTags(["landscape", "test"], null);
                sidebar.SetSectionTagTarget(() => true, null);
                sidebar.ShowPicture(bitmap, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity, "sample", bitmap.PixelSize);
                ContextGestures.Settle(window);

                MediaStageLayout stage = Assert.IsType<MediaStageLayout>(bar.Parent);
                Assert.True(stage.IsOverlay);

                Border headBar = Assert.Single(sidebar.GetVisualDescendants().OfType<Border>(),
                    b => b.Name == "ReaderMediaSidebarHeadOverlay");
                Border footerScrim = Assert.Single(stage.Children.OfType<Border>(),
                    b => b.Classes.Contains("dock-controls-scrim"));

                Color expectedScrim = ResourceColor(headBar, WorkspaceTokens.MediaOverlayScrim);
                Color expectedHover = ResourceColor(headBar, WorkspaceTokens.MediaOverlayScrimHover);
                Color expectedPressed = ResourceColor(headBar, WorkspaceTokens.MediaOverlayScrimPressed);

                Color headBg = ColorOf(headBar.Background);
                Color footerBg = ColorOf(footerScrim.Background);
                Assert.Equal(expectedScrim, headBg);
                Assert.Equal(expectedScrim, footerBg);
                Assert.InRange(headBg.A, (byte)1, (byte)254);

                // Header texts: title, origin link (rest + hover), and fact summary >= 4.5:1.
                TextBlock title = Assert.Single(headBar.GetVisualDescendants().OfType<TextBlock>(),
                    t => t.Name == "ReaderMediaSidebarHeading");
                TextBlock summary = Assert.Single(headBar.GetVisualDescendants().OfType<TextBlock>(),
                    t => t.Name == "ReaderMediaSidebarFactSummary");
                InlineLinkText originLink = headBar.GetVisualDescendants().OfType<InlineLinkText>()
                    .First(link => link.IsEffectivelyVisible && !string.IsNullOrEmpty(link.Text));
                AssertTextContrastOverImages($"{preference} title", ColorOf(title.Foreground), headBg);
                AssertTextContrastOverImages($"{preference} summary", ColorOf(summary.Foreground), headBg);
                AssertTextContrastOverImages($"{preference} origin link", ColorOf(originLink.Foreground), headBg);
                SetPseudo(originLink, ":pointerover", true);
                AssertTextContrastOverImages($"{preference} origin link hover", ColorOf(originLink.Foreground), headBg);
                SetPseudo(originLink, ":pointerover", false);

                // Header icons: Info (i), More/Settings (...), Close (x), Lock >= 3:1 in rest, hover, checked and pressed.
                AssertButtonContrast(sidebar.InfoToggle, headBg, expectedHover, expectedPressed, $"{preference} info");
                AssertButtonContrast(sidebar.SettingsButton, headBg, expectedHover, expectedPressed, $"{preference} settings");
                Avalonia.Controls.Shapes.Path closePath = Assert.IsType<Avalonia.Controls.Shapes.Path>(sidebar.Close.Content);
                AssertIconContrastOverImages($"{preference} close stroke", ColorOf(closePath.Stroke), headBg);
                SetPseudo(sidebar.Close, ":pointerover", true);
                AssertIconContrastOverImages($"{preference} close hover", ColorOf(closePath.Stroke), ColorOf(Presenter(sidebar.Close).Background));
                SetPseudo(sidebar.Close, ":pointerover", false);
                IconGlyph lockGlyph = Assert.IsType<IconGlyph>(lockIcon);
                AssertIconContrastOverImages($"{preference} lock", ColorOf(lockGlyph.Foreground), headBg);

                // Bottom bar: disabled Previous chevron, enabled Next chevron, Position (rest + hover).
                IconGlyph prevChevron = Assert.IsType<IconGlyph>(bar.Previous.Content);
                IconGlyph nextChevron = Assert.IsType<IconGlyph>(bar.Next.Content);
                Assert.False(bar.Previous.IsEnabled);
                Assert.True(bar.Next.IsEnabled);
                AssertIconContrastOverImages($"{preference} previous disabled", ColorOf(prevChevron.Foreground), footerBg, bar.Previous.Opacity);
                AssertIconContrastOverImages($"{preference} next", ColorOf(nextChevron.Foreground), footerBg);
                AssertTextContrastOverImages($"{preference} position", ColorOf(bar.Position.Foreground), footerBg);
                SetPseudo(bar.Position, ":pointerover", true);
                AssertTextContrastOverImages($"{preference} position hover", ColorOf(bar.Position.Foreground), footerBg);
                SetPseudo(bar.Position, ":pointerover", false);

                // Bottom bar: rating stars (filled gold + unfilled white), favorite heart (marked red + unmarked white).
                ToggleButton[] stars = bar.GetVisualDescendants().OfType<ToggleButton>()
                    .Where(b => b.Classes.Contains("dock-stage-star")).ToArray();
                Assert.Equal(5, stars.Length);
                IconGlyph filledStar = Assert.Single(stars[0].GetVisualDescendants().OfType<IconGlyph>());
                IconGlyph emptyStar = Assert.Single(stars[4].GetVisualDescendants().OfType<IconGlyph>());
                AssertIconContrastOverImages($"{preference} filled star", ColorOf(filledStar.Foreground), footerBg);
                AssertIconContrastOverImages($"{preference} empty star", ColorOf(emptyStar.Foreground), footerBg);
                AssertIconContrastOverImages($"{preference} empty star presenter", ColorOf(Presenter(stars[4]).Foreground), footerBg);

                ArchiveFavoriteButton fav = Assert.IsType<ArchiveFavoriteButton>(bar.Favorite);
                IconGlyph markedHeart = Assert.Single(fav.GetVisualDescendants().OfType<IconGlyph>());
                AssertIconContrastOverImages($"{preference} marked favorite", ColorOf(markedHeart.Foreground), footerBg);
                marked = false;
                fav.Refresh();
                ContextGestures.Settle(window);
                AssertIconContrastOverImages($"{preference} unmarked favorite", ColorOf(Presenter(fav).Foreground), footerBg);

                // Bottom bar: hollow color label swatch stroke, tag button, more button, enlarge button.
                Ellipse swatch = Assert.IsType<Ellipse>(bar.DirectColorEditor.Content);
                AssertIconContrastOverImages($"{preference} color label swatch", ColorOf(swatch.Stroke), footerBg);
                AssertButtonContrast(bar.RateAndTag!, footerBg, expectedHover, expectedPressed, $"{preference} tags");
                AssertButtonContrast(bar.More!, footerBg, expectedHover, expectedPressed, $"{preference} more");
                AssertButtonContrast(bar.Gallery!, footerBg, expectedHover, expectedPressed, $"{preference} gallery");

                // Section tabs: text >= 4.5:1, chevron >= 3:1, hover/checked backgrounds remain dark scrims.
                MediaInfoSection tags = Assert.Single(stage.Sections.Sections, s => s.Kind == MediaInfoSectionKind.Tags);
                TextBlock tabText = Assert.Single(tags.Header.GetVisualDescendants().OfType<TextBlock>());
                IconGlyph tabChevron = Assert.Single(tags.Header.GetVisualDescendants().OfType<IconGlyph>());
                AssertTextContrastOverImages($"{preference} tab text", ColorOf(tabText.Foreground), footerBg);
                AssertIconContrastOverImages($"{preference} tab chevron", ColorOf(tabChevron.Foreground), footerBg);
                SetPseudo(tags.Header, ":pointerover", true);
                Color tabHoverBg = ColorOf(Presenter(tags.Header).Background);
                AssertTextContrastOverImages($"{preference} tab hover text", ColorOf(tabText.Foreground), tabHoverBg);
                AssertIconContrastOverImages($"{preference} tab hover chevron", ColorOf(tabChevron.Foreground), tabHoverBg);
                SetPseudo(tags.Header, ":pointerover", false);

                // Mode roundtrip: Fixed restores Workspace.Panel, Overlay restores Workspace.MediaOverlayScrim.
                sidebar.ConfigureInfo(ReaderMediaPreferences.Default with { UseMediaControlsOverlay = false });
                ContextGestures.Settle(window);
                Assert.False(stage.IsOverlay);
                Assert.Equal(ResourceColor(headBar, "Workspace.Panel"), ColorOf(headBar.Background));

                sidebar.ConfigureInfo(ReaderMediaPreferences.Default with { UseMediaControlsOverlay = true });
                ContextGestures.Settle(window);
                Assert.True(stage.IsOverlay);
                Assert.Equal(expectedScrim, ColorOf(headBar.Background));
            }
            finally
            {
                window.Close();
                sidebar.ReleasePicture();
                runtimeHost.SetValue(null, previousHost);
            }
        });

    private static void AssertButtonContrast(Button button, Color scrim, Color expectedHover, Color expectedPressed, string label)
    {
        ContentPresenter presenter = Presenter(button);
        AssertIconContrastOverImages(label + " rest", ColorOf(presenter.Foreground), scrim);

        SetPseudo(button, ":pointerover", true);
        Color hoverBg = ColorOf(presenter.Background);
        Assert.Equal(expectedHover, hoverBg);
        AssertIconContrastOverImages(label + " hover", ColorOf(presenter.Foreground), hoverBg);
        SetPseudo(button, ":pointerover", false);

        SetPseudo(button, ":pressed", true);
        Color pressedBg = ColorOf(presenter.Background);
        Assert.Equal(expectedPressed, pressedBg);
        AssertIconContrastOverImages(label + " pressed", ColorOf(presenter.Foreground), pressedBg);
        SetPseudo(button, ":pressed", false);
    }

    private static void AssertTextContrastOverImages(string label, Color foreground, Color scrim) =>
        AssertIconContrastOverImages(label, foreground, scrim, opacity: 1, minimum: 4.5);

    private static void AssertIconContrastOverImages(string label, Color foreground, Color scrim, double opacity = 1, double minimum = 3.0)
    {
        string scrimHex = ThemePalette.Hex(scrim);
        string fgRgb = $"#{foreground.R:X2}{foreground.G:X2}{foreground.B:X2}";
        double effectiveOpacity = (foreground.A / 255d) * opacity;
        foreach (string image in ImageExtremes)
        {
            string background = ContrastRules.CompositeOver(scrimHex, image);
            string effectiveFg = effectiveOpacity < 1 ? ContrastRules.Blend(fgRgb, background, effectiveOpacity) : fgRgb;
            AssertContrast($"{label} over {image}", effectiveFg, background, minimum);
        }
    }

    private static void AssertContrast(string label, string foreground, string background, double minimum)
    {
        double ratio = ContrastRules.Contrast(foreground, background);
        Assert.True(ratio >= minimum, $"{label}: {foreground} on {background} = {ratio:F2}:1 (< {minimum:F1}:1)");
    }

    private static void SetPseudo(StyledElement element, string pseudo, bool value) =>
        ((IPseudoClasses)element.Classes).Set(pseudo, value);

    private static ContentPresenter Presenter(Control button) =>
        Assert.Single(button.GetVisualDescendants().OfType<ContentPresenter>(), p => p.Name == "PART_ContentPresenter");

    private static Color ResourceColor(Control control, string key) =>
        ColorOf(control.FindResource(control.ActualThemeVariant, key));

    private static Color ColorOf(object? brush) =>
        Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;
}
