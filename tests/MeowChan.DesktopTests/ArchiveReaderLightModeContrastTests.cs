using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

/// <summary>
/// r36-lightmode-archive: WCAG AA contrast, Light/Dark, preset, accent, Classic Reader Scheme,
/// High Contrast, overlay, placeholder, and density verification for Archive and Reader components.
/// </summary>
[Collection("Avalonia global state")]
public sealed class ArchiveReaderLightModeContrastTests
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static IEnumerable<(string Name, ThemePalette Palette, bool HighContrast)> AllArchivePalettes()
    {
        ThemePaletteBase dark = ThemePaletteTests.Base(ThemeTokenTheme.Dark);
        ThemePaletteBase light = ThemePaletteTests.Base(ThemeTokenTheme.Light);

        yield return ("Dark", ThemePalette.Build(dark), false);
        yield return ("Light", ThemePalette.Build(light), false);
        yield return (ThemePreference.DarkSoft, WorkspaceThemePresets.BuildDarkSoft(dark), false);
        yield return (ThemePreference.Sepia, WorkspaceThemePresets.BuildSepia(light), false);

        foreach (ThemeAccentPreset preset in ThemeAccentPresets.All)
        {
            ThemeColorOverrides overrides = ThemeAccentPresets.Apply(ThemeColorOverrides.Empty, preset,
                theme => (theme == ThemeTokenTheme.Dark ? dark : light).Colors["Workspace.Accent"]);
            foreach (ThemePaletteBase basis in new[] { dark, light })
            {
                ThemePreview preview = ThemeCustomization.Preview(basis, overrides.ColorsFor(basis.Theme));
                Assert.True(preview.Accepted, $"{basis.Theme}/{preset.Id} must pass the base contrast gate.");
                yield return ($"{basis.Theme}/{preset.Id}", preview.Palette, false);
            }
        }

        // High Contrast Dark & Light resolved through ThemeRuntimeHost so the test stays decoupled from core-only helpers.
        var resources = new ResourceDictionary();
        ThemeRuntimeHost host = new(resources, dark, light);
        Assert.True(host.TryApplyConfiguration(null, ThemeColorOverrides.Empty, PersonalDesignOverrides.Empty,
            new SystemDesignSignals(HighContrast: true), out _));
        yield return ("HighContrastDark", Assert.IsType<ThemePalette>(host.Current(ThemeTokenTheme.Dark)), true);
        yield return ("HighContrastLight", Assert.IsType<ThemePalette>(host.Current(ThemeTokenTheme.Light)), true);
    }

    [Fact]
    public void ModifiedArchiveAndReaderElementsMeetWcagAaAcrossLightDarkPresetsAccentsAndHighContrast() => BooruComponentDispatcher.Run(() =>
    {
        int checkedPalettes = 0;
        foreach (var (name, palette, highContrast) in AllArchivePalettes())
        {
            checkedPalettes++;
            string Hex(string key) => ThemePalette.Hex(palette.Colors[key]);
            bool Has(string key) => palette.Colors.ContainsKey(key);

            string bg = Hex("Workspace.Background");
            string panel = Hex("Workspace.Panel");
            string card = Hex("Workspace.Card");
            string overlay = Hex("Workspace.Overlay");
            string hover = Hex("Workspace.Hover");
            string code = Hex("Workspace.ReaderCodeSurface");
            string accent = Hex("Workspace.Accent");
            string accentSurface = Hex("Workspace.AccentSurface");
            string text = Hex("Workspace.Text");
            string muted = Hex("Workspace.Muted");
            string error = Hex("Workspace.Error");
            string cardEdge = Hex("Workspace.CardEdge");

            // Reader unread line (Reader.Link on Reader.Canvas).
            AssertRatio(name, "UnreadLine (Accent on Background)", accent, bg, 4.5);

            // ReaderBodyTextBlock find highlights: passive (AccentSurface) and active 0.25 wash.
            AssertRatio(name, "Find passive (Text on AccentSurface)", text, accentSurface, 4.5);
            string activeFindBg = ContrastRules.Blend(accent, accentSurface, 0.25);
            AssertRatio(name, "Find active 0.25 (Text on active wash)", text, activeFindBg, 4.5);

            // ReaderReplyCards "Show more replies" button states and reply-toggle chevron.
            AssertRatio(name, "Reply-more rest (Text on Code)", text, code, 4.5);
            AssertRatio(name, "Reply-more hover (Text on Hover)", text, hover, 4.5);
            AssertRatio(name, "Reply-more pressed (Text on AccentSurface)", text, accentSurface, 4.5);
            AssertRatio(name, "Reply-toggle (Muted on Card)", muted, card, 4.5);

            // ReaderFindSurface option & pill toggles (rest, hover, pressed, checked, focus).
            AssertRatio(name, "Find pill rest (Text on Card)", text, card, 4.5);
            AssertRatio(name, "Find pill hover (Text on Hover)", text, hover, 4.5);
            if (Has("Workspace.SegmentPressed"))
                AssertRatio(name, "Find pill pressed (Text on SegmentPressed)", text, Hex("Workspace.SegmentPressed"), 4.5);
            AssertRatio(name, "Find pill checked (Accent on AccentSurface)", accent, accentSurface, 4.5);
            if (Has("Workspace.SelectionSurface"))
                AssertRatio(name, "Find pill checked hover (Accent on SelectionSurface)", accent, Hex("Workspace.SelectionSurface"), 4.5);
            if (Has("Workspace.FocusRing"))
                AssertRatio(name, "Focus ring (FocusRing on Card)", Hex("Workspace.FocusRing"), card, 3.0);

            // ReaderMediaSidebar dimmed loading pill & QuotePreviewMedia count badge over arbitrary black/white imagery.
            if (Has("Workspace.MediaOverlayScrim") && Has("Workspace.OnMediaOverlayScrim"))
            {
                string scrim = Hex("Workspace.MediaOverlayScrim");
                string onScrim = Hex("Workspace.OnMediaOverlayScrim");
                foreach (string under in new[] { "#000000", "#FFFFFF" })
                {
                    string composited = ContrastRules.CompositeOver(scrim, under);
                    AssertRatio(name, $"MediaOverlayScrim over {under}", onScrim, composited, 4.5);
                }
            }

            // ReaderMediaSidebar & compact ArchiveAttachmentView loading placeholders.
            if (Has("Workspace.LoadingPlaceholder"))
            {
                string placeholder = Hex("Workspace.LoadingPlaceholder");
                AssertRatio(name, "Sidebar placeholder (Muted on LoadingPlaceholder)", muted, placeholder, 4.5);
                AssertRatio(name, "Compact attachment placeholder (Text on LoadingPlaceholder)", text, placeholder, 4.5);
                double separation = ContrastRules.Contrast(placeholder, card);
                Assert.True(separation >= 1.10, $"{name}: LoadingPlaceholder ({placeholder}) blends into Card ({card}): {separation:0.00}:1.");
            }

            // Inline ArchiveAttachmentView placeholder (Reader.Text on Reader.Code).
            AssertRatio(name, "Inline attachment placeholder (Text on Code)", text, code, 4.5);

            // ArchivePagerPanel disabled arrows (0.75 opacity in Light/Dark, 1.0 in High Contrast).
            double disabledOpacity = highContrast ? 1.0 : 0.75;
            AssertRatio(name, "Pager disabled Text on Panel", ContrastRules.Blend(text, panel, disabledOpacity), panel, 3.0);
            AssertRatio(name, "Pager disabled Muted on Panel", ContrastRules.Blend(muted, panel, disabledOpacity), panel, 3.0);

            // ArchiveSearchError & post bookmark status errors.
            AssertRatio(name, "Search error (Error on Panel)", error, panel, 4.5);
            AssertRatio(name, "Bookmark error (Error on Overlay)", error, overlay, 4.5);

            // Card separation borders on Card & Overlay surfaces (KPI tiles, calendar host, reader bars/panes).
            Assert.True(ContrastRules.Contrast(cardEdge, card) > 1.1, $"{name}: CardEdge must separate cards from Card.");
            Assert.True(ContrastRules.Contrast(cardEdge, overlay) > 1.1, $"{name}: CardEdge must separate cards from Overlay.");
        }

        Assert.Equal(18, checkedPalettes);
    });

    [Fact]
    public void ClassicReaderSchemesMeetWcagAaForAllModifiedReaderElements()
    {
        Assert.NotEmpty(ReaderPalette.Presets);
        foreach (ReaderPalette scheme in ReaderPalette.Presets)
        {
            AssertRatio(scheme.Name, "UnreadLine (Link on Canvas)", scheme.Link, scheme.Canvas, 4.5);
            AssertRatio(scheme.Name, "Find passive (Text on Selected)", scheme.Text, scheme.Selected, 4.5);
            string activeFindBg = ContrastRules.Blend(scheme.Link, scheme.Selected, 0.25);
            AssertRatio(scheme.Name, "Find active 0.25 (Text on active wash)", scheme.Text, activeFindBg, 4.5);
            AssertRatio(scheme.Name, "Reply-more rest (Text on Code)", scheme.Text, scheme.Code, 4.5);
            AssertRatio(scheme.Name, "Reply-more hover (Text on Hover)", scheme.Text, scheme.Hover, 4.5);
            AssertRatio(scheme.Name, "Reply-more pressed (Text on Selected)", scheme.Text, scheme.Selected, 4.5);
            AssertRatio(scheme.Name, "Reply-toggle (Muted on Card)", scheme.Muted, scheme.Card, 4.5);
            AssertRatio(scheme.Name, "Reply rail & enlarged frame (Link on Card)", scheme.Link, scheme.Card, 3.0);
            AssertRatio(scheme.Name, "Inline attachment placeholder (Text on Code)", scheme.Text, scheme.Code, 4.5);
            AssertRatio(scheme.Name, "Favorite write-error border (Error on Card)", scheme.Error, scheme.Card, 3.0);
            Assert.NotEqual(scheme.Code, scheme.Card);
        }
    }

    [Fact]
    public void ArchivePageMarkupUsesThemeTokensForSurfacesStatesAndOverlays()
    {
        XDocument doc = XDocument.Load(Root("Desktop/Views/Archive/ArchivePage.axaml"));
        XElement root = doc.Root!;

        // No hard-coded hex colors in attributes.
        Assert.DoesNotContain(root.DescendantsAndSelf().SelectMany(element => element.Attributes()),
            attr => attr.Name.LocalName != "Name" && attr.Value.StartsWith('#'));

        // ArchiveFilterSurface relies purely on workspace-overlay without Semi ComboBoxPopup overrides.
        XElement filterSurface = Named(root, "ArchiveFilterSurface");
        Assert.Contains("workspace-overlay", (string?)filterSurface.Attribute("Classes"));
        Assert.Null(filterSurface.Attribute("Background"));
        Assert.Null(filterSurface.Attribute("BorderBrush"));
        Assert.Null(filterSurface.Attribute("BorderThickness"));

        // ArchiveSearchError uses workspace-error.
        Assert.Contains("workspace-error", (string?)Named(root, "ArchiveSearchError").Attribute("Classes"));

        // Light-mode visible borders on white Card containers inside Panel/Overlay/Reader surfaces.
        foreach (string name in new[] { "ReaderNewPostsBar", "ReaderReferencePane", "ReaderReplyDraftPanel" })
        {
            XElement border = Named(root, name);
            Assert.Equal("1", (string?)border.Attribute("BorderThickness"));
            Assert.Equal("{DynamicResource Workspace.CardEdge}", (string?)border.Attribute("BorderBrush"));
        }

        XElement undoBar = Named(root, "ReaderTagUndoBar");
        Assert.Equal("1", (string?)undoBar.Attribute("BorderThickness"));
        Assert.Equal("{DynamicResource Workspace.Divider}", (string?)undoBar.Attribute("BorderBrush"));

        // ReaderNavigation outer WrapPanel is transparent so rounded overlay capsule corners never bleed square card edges.
        Assert.Equal("Transparent", (string?)Named(root, "ReaderNavigation").Attribute("Background"));

        // ReaderReplyCards uses Reader.* tokens on "Show more replies" and full-opacity reply rail.
        XElement replyTemplate = root.Descendants(A + "DataTemplate")
            .Single(template => (string?)template.Attribute(X + "Key") == "ReaderReplyCards");
        XElement rail = replyTemplate.Descendants(A + "Rectangle").First();
        Assert.Equal("reader-reply-bar", (string?)rail.Attribute("Classes"));
        XElement railStyle = Assert.Single(replyTemplate.Descendants(A + "Style"),
            style => (string?)style.Attribute("Selector") == "Rectangle.reader-reply-bar");
        Assert.Contains(railStyle.Elements(A + "Setter"), setter => (string?)setter.Attribute("Property") == "Fill"
            && (string?)setter.Attribute("Value") == "{DynamicResource Workspace.Line.Strong}");
        Assert.Null(rail.Attribute("Opacity"));
        string replyStyles = string.Join("\n", replyTemplate.Descendants(A + "Style").Select(style => style.ToString()));
        Assert.Contains("Button.reader-more-replies", replyStyles);
        Assert.Contains("{DynamicResource Reader.Code}", replyStyles);
        Assert.Contains("{DynamicResource Reader.Hover}", replyStyles);
        Assert.Contains("{DynamicResource Reader.Selected}", replyStyles);

        // Button.reader-reply-toggle binds Reader.Muted foreground instead of inheriting Workspace.Accent from Button.link.
        XElement replyToggleStyle = root.Descendants(A + "Style")
            .Single(style => (string?)style.Attribute("Selector") == "Button.reader-reply-toggle");
        Assert.Contains(replyToggleStyle.Elements(A + "Setter"), setter =>
            (string?)setter.Attribute("Property") == "Foreground" && (string?)setter.Attribute("Value") == "{DynamicResource Reader.Muted}");

        // ReaderFindSurface toggle pills cover rest, hover, pressed, checked, checked:pointerover, disabled, and focus-visible.
        XElement findSurface = Named(root, "ReaderFindSurface");
        string findStyles = string.Join("\n", findSurface.Descendants(A + "Style").Select(style => style.ToString()));
        Assert.Contains("{DynamicResource Workspace.Text}", findStyles);
        Assert.Contains("{DynamicResource Workspace.Hover}", findStyles);
        Assert.Contains("{DynamicResource Workspace.SegmentPressed}", findStyles);
        Assert.Contains("{DynamicResource Workspace.AccentSurface}", findStyles);
        XElement checkedStyle = findSurface.Descendants(A + "Style").Single(style =>
            ((string?)style.Attribute("Selector"))?.StartsWith("ToggleButton.find-option:checked /template/", StringComparison.Ordinal) == true);
        Assert.Contains(checkedStyle.Elements(A + "Setter"), setter =>
            (string?)setter.Attribute("Property") == "BorderBrush" && (string?)setter.Attribute("Value") == "Transparent");
        Assert.Contains("{DynamicResource Workspace.SelectionSurface}", findStyles);
        Assert.Contains("{DynamicResource Workspace.FocusRing}", findStyles);
        Assert.Contains(":disabled", findStyles);
        Assert.Contains(":focus-visible", findStyles);
    }

    [Fact]
    public void ArchiveAndReaderControlsUseSemanticOverlayPlaceholderDensityAndHighContrastTokens()
    {
        string sidebar = Source("Desktop/Views/Archive/ReaderMediaSidebar.cs");
        Assert.Contains("Workspace.MediaOverlayScrim", sidebar);
        Assert.Contains("Workspace.MediaOverlayBorder", sidebar);
        Assert.Contains("Workspace.OnMediaOverlayScrim", sidebar);
        Assert.Contains("Workspace.LoadingPlaceholder", sidebar);
        Assert.DoesNotContain("_placeholder[!Border.BackgroundProperty] = new DynamicResourceExtension(\"Workspace.Card\")", sidebar);

        string quoteMedia = Source("Desktop/QuotePreviewMedia.cs");
        Assert.Contains("Workspace.MediaOverlayScrim", quoteMedia);
        Assert.Contains("Workspace.MediaOverlayBorder", quoteMedia);
        Assert.Contains("Workspace.OnMediaOverlayScrim", quoteMedia);

        string hoverEnlarge = Source("Desktop/ReaderHoverEnlarge.cs");
        Assert.Contains("workspace-overlay", hoverEnlarge);
        Assert.Contains("Workspace.Overlay", hoverEnlarge);
        Assert.Contains("Workspace.Elevation.E4.Contour", hoverEnlarge);
        Assert.Contains("Workspace.Shape.Radius.Overlay", hoverEnlarge);
        Assert.Contains("Workspace.Elevation.E4.Shadow", hoverEnlarge);

        string attachment = Source("Desktop/ArchiveAttachmentView.cs");
        Assert.Contains("ReaderFocusedMedia.CreateFrameEdge(\"Reader.Link\")", attachment);
        Assert.Contains("Workspace.LoadingPlaceholder", attachment);
        Assert.Contains("\"Reader.Code\"", attachment);
        Assert.Contains("\"Reader.Edge\"", attachment);

        string favorite = Source("Desktop/ArchiveFavoriteButton.cs");
        Assert.Contains("\"Reader.Error\"", favorite);
        Assert.Contains("\"Workspace.Error\"", favorite);

        string dateEditor = Source("Desktop/ArchiveDateEditor.cs");
        Assert.Contains("Workspace.Size.Input", dateEditor);
        Assert.DoesNotContain("Width = WorkspaceMetrics.InputHeight", dateEditor);

        string appliedFilters = Source("Desktop/Views/Archive/ArchivePage.AppliedFilters.cs");
        Assert.Contains("Workspace.Size.Chip", appliedFilters);
        Assert.DoesNotContain("MinHeight = 24", appliedFilters);

        string cleanup = Source("Desktop/ArchiveCleanupDialog.cs");
        Assert.Contains("Workspace.Background", cleanup);
        Assert.Contains("Workspace.Text", cleanup);

        string threadInfo = Source("Desktop/Views/Archive/ArchivePage.ThreadInfo.cs");
        Assert.Contains("Workspace.CardEdge", threadInfo);

        string readerColors = Source("Desktop/Views/Archive/ArchivePage.ReaderColors.cs");
        Assert.Contains("ThemeRuntime.FollowApplied", readerColors);
        Assert.Contains("ReadHighContrast", readerColors);
        Assert.Contains("high-contrast", readerColors);
    }

    [Fact]
    public void HighContrastSuspendsClassicReaderSchemeAndRestoresItWhileSidebarAndPagerStayLegible() => BooruComponentDispatcher.Run(() =>
    {
        Texts.Initialize();
        using IDisposable platform = BooruReviewTestPlatform.Enter();

        // 1. Classic Reader Scheme suspends during High Contrast and restores when High Contrast turns off.
        ArchivePage page = new();
        Window archiveWindow = new() { Width = 800, Height = 600, Content = page };
        try
        {
            archiveWindow.Show();
            Dispatcher.UIThread.RunJobs();
            archiveWindow.UpdateLayout();
            ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;
            Grid postSurface = page.FindControl<Grid>("ReaderPostSurface")!;
            Border quoteCard = page.FindControl<Border>("QuotePreviewCard")!;

            page.ApplyReaderColorScheme("Yotsuba");
            Assert.Contains("reader-classic", posts.Classes);
            Assert.Single(postSurface.Resources.MergedDictionaries);
            Assert.Single(quoteCard.Resources.MergedDictionaries);

            archiveWindow.Classes.Add("high-contrast");
            page.ApplyReaderColorScheme("Yotsuba");
            Assert.DoesNotContain("reader-classic", posts.Classes);
            Assert.Empty(postSurface.Resources.MergedDictionaries);
            Assert.Empty(quoteCard.Resources.MergedDictionaries);

            archiveWindow.Classes.Remove("high-contrast");
            page.ApplyReaderColorScheme("Yotsuba");
            Assert.Contains("reader-classic", posts.Classes);
            Assert.Single(postSurface.Resources.MergedDictionaries);
            Assert.Single(quoteCard.Resources.MergedDictionaries);
        }
        finally
        {
            archiveWindow.Close();
            page.EndLifetime();
        }

        // 2. ReaderMediaSidebar wraps dimmed loading captions over images in a bordered scrim pill.
        using RenderTargetBitmap bitmap = new(new PixelSize(64, 64));
        ReaderMediaSidebar sidebar = new();
        Window sidebarWindow = new() { Width = 320, Height = 320, Content = sidebar };
        try
        {
            sidebarWindow.Show();
            Dispatcher.UIThread.RunJobs();
            sidebarWindow.UpdateLayout();
            Border statusPill = sidebar.GetVisualDescendants().OfType<Border>()
                .Single(border => border.Name == "ReaderMediaSidebarStatusPill");

            sidebar.ShowPlaceholder("No media");
            Assert.False(statusPill.IsVisible);
            Control emptyState = Assert.Single(sidebar.GetVisualDescendants().OfType<Control>(),
                control => control.Name == "ReaderMediaSidebarEmptyState");
            Assert.True(emptyState.IsVisible);

            sidebar.ShowPicture(bitmap, _ => { }, false, 64, 64);
            Assert.False(statusPill.IsVisible);
            Assert.False(emptyState.IsVisible);

            sidebar.Dim("Loading…");
            Assert.True(statusPill.IsVisible);
            Assert.Equal(new Thickness(1), statusPill.BorderThickness);
            Assert.Equal("Loading…", sidebar.StatusText);
        }
        finally
        {
            sidebarWindow.Close();
        }

        // 3. ArchivePagerPanel keeps disabled arrows readable (0.75 normal, 1.0 in High Contrast).
        ArchivePagerPanel.ArchivePagerButton pagerButton = new();
        Window pagerWindow = new() { Width = 200, Height = 100, Content = pagerButton };
        try
        {
            pagerWindow.Show();
            Dispatcher.UIThread.RunJobs();
            pagerWindow.UpdateLayout();
            var previous = new ArchivePagerPanel.PageButton(ArchivePagerPanel.ButtonKind.Previous, 0);
            pagerButton.Configure(previous, current: 1, visible: true, enabled: false);
            Assert.Equal(0.75, pagerButton.Opacity);

            pagerWindow.Classes.Add("high-contrast");
            pagerButton.Configure(previous, current: 1, visible: true, enabled: false);
            Assert.Equal(1.0, pagerButton.Opacity);

            pagerWindow.Classes.Remove("high-contrast");
            pagerButton.Configure(previous, current: 1, visible: true, enabled: true);
            Assert.Equal(1.0, pagerButton.Opacity);
        }
        finally
        {
            pagerWindow.Close();
        }
    });

    private static void AssertRatio(string palette, string pair, string foreground, string background, double minimum)
    {
        double ratio = ContrastRules.Contrast(foreground, background);
        Assert.True(ratio >= minimum,
            $"{palette}: {pair} ({foreground} on {background}) = {ratio:0.00}:1 (< {minimum:0.0}:1 WCAG AA).");
    }

    private static XElement Named(XElement root, string name) =>
        Assert.Single(root.DescendantsAndSelf(), element => (string?)element.Attribute(X + "Name") == name);

    private static string Source(string relative) => File.ReadAllText(Root(relative));

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}
