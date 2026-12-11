using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Theming;
using MeowChan.DesktopTests.DesignLint;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;
using static MeowChan.DesktopTests.BooruMediaSidebarTests;

namespace MeowChan.DesktopTests;

/// <summary>
/// r36-lightmode-booru: WCAG AA contrast, semantic resource binding, Theme Studio accent, density, font-scaling
/// and High-Contrast verification for all changed Booru UI surfaces.
/// </summary>
[Collection("Avalonia global state")]
public sealed class BooruLightModeThemingTests
{
    private static readonly string[] ChangedBooruFiles =
    [
        "Desktop/Views/Booru/BooruWorkbenchView.Grid.cs",
        "Desktop/Views/Booru/BooruGalleryPanel.cs",
        "Desktop/Views/Booru/BooruGalleryHitsDock.cs",
        "Desktop/Views/Booru/BooruWorkbenchView.cs",
        "Desktop/Views/Booru/BooruWatcherCheckReportExpander.cs",
        "Desktop/Views/Booru/BooruWorkbenchView.TabTitles.cs",
        "Desktop/Views/Booru/BooruWorkbenchView.List.cs",
        "Desktop/Views/Booru/BooruWorkbenchView.ListActions.cs",
        "Desktop/Views/Booru/BooruWorkbenchView.ListTags.cs",
        "Desktop/Views/Booru/BooruMediaSidebar.cs",
        "Desktop/Views/Booru/BooruWorkbenchView.MediaSidebar.cs",
        "Desktop/Views/Booru/BooruWorkbenchView.GalleryActions.cs",
    ];

    private static IEnumerable<(string Name, ThemeTokenTheme Theme, IReadOnlyDictionary<string, Color> Colors)> AllBooruPalettes()
    {
        ThemePaletteBase dark = ThemePaletteTests.Base(ThemeTokenTheme.Dark);
        ThemePaletteBase light = ThemePaletteTests.Base(ThemeTokenTheme.Light);

        yield return ("Dark", ThemeTokenTheme.Dark, ThemePalette.Build(dark).Colors);
        yield return ("Light", ThemeTokenTheme.Light, ThemePalette.Build(light).Colors);
        yield return (ThemePreference.ClassicDark, ThemeTokenTheme.Dark, WorkspaceThemePresets.BuildClassic(dark, ThemePreference.ClassicDark).Colors);
        yield return (ThemePreference.ClassicLight, ThemeTokenTheme.Light, WorkspaceThemePresets.BuildClassic(light, ThemePreference.ClassicLight).Colors);
        yield return (ThemePreference.Sepia, ThemeTokenTheme.Light, WorkspaceThemePresets.BuildSepia(light).Colors);

        foreach (ThemeAccentPreset preset in ThemeAccentPresets.All)
        {
            ThemeColorOverrides overrides = ThemeAccentPresets.Apply(ThemeColorOverrides.Empty, preset,
                theme => (theme == ThemeTokenTheme.Dark ? dark : light).Colors["Workspace.Accent"]);
            foreach (ThemePaletteBase basis in new[] { dark, light })
            {
                ThemePreview preview = ThemeCustomization.Preview(basis, overrides.ColorsFor(basis.Theme));
                Assert.True(preview.Accepted, $"{basis.Theme}/{preset.Id} must pass the theme contrast gate.");
                yield return ($"{basis.Theme}/{preset.Id}", basis.Theme, preview.Palette.Colors);
            }
        }

        // High-Contrast palettes via ThemeRuntimeHost (published by r36-lightmode-core when HighContrast = true).
        ResourceDictionary hcResources = new();
        ThemeRuntimeHost hcHost = new(hcResources, dark, light);
        Assert.True(hcHost.TryApplyConfiguration(null, ThemeColorOverrides.Empty, PersonalDesignOverrides.Empty,
            new SystemDesignSignals(HighContrast: true), out _));
        ResourceDictionary hcMerged = Assert.IsType<ResourceDictionary>(Assert.Single(hcResources.MergedDictionaries));
        foreach (var (variant, theme, name) in new[]
        {
            (ThemeVariant.Dark, ThemeTokenTheme.Dark, "HighContrastDark"),
            (ThemeVariant.Light, ThemeTokenTheme.Light, "HighContrastLight"),
        })
        {
            ResourceDictionary dict = Assert.IsType<ResourceDictionary>(hcMerged.ThemeDictionaries[variant]);
            Dictionary<string, Color> map = new(StringComparer.Ordinal);
            foreach (KeyValuePair<object, object?> entry in dict)
                if (entry.Key is string key && entry.Value is ISolidColorBrush brush)
                    map[key] = brush.Color;
            yield return (name, theme, map);
        }
    }

    [Fact]
    public void ChangedBooruElementsMeetWcagContrastAcrossLightDarkPresetsAccentsAndHighContrast() => BooruComponentDispatcher.Run(() =>
    {
        int paletteCount = 0;
        foreach (var (name, theme, colors) in AllBooruPalettes())
        {
            paletteCount++;
            string Hex(string key) => ThemePalette.Hex(colors[key]);

            // 1. Local tag autocomplete selected row (Button.primary + workspace-meta count -> OnAccent on Accent).
            double selectedSuggestion = ContrastRules.Contrast(Hex("Workspace.OnAccent"), Hex("Workspace.Accent"));
            Assert.True(selectedSuggestion >= 4.5,
                $"{name}: local tag selected row (OnAccent on Accent) = {selectedSuggestion:0.00}:1 (< 4.5:1).");

            // 2. Grid tile rating dot inside Raised well (all BooruRating values >= 4.5:1 on Raised).
            string raised = Hex("Workspace.Raised");
            foreach (BooruRating rating in Enum.GetValues<BooruRating>())
            {
                string ratingKey = BooruText.RatingBrush(rating);
                double dotRatio = ContrastRules.Contrast(Hex(ratingKey), raised);
                Assert.True(dotRatio >= 4.5,
                    $"{name}: rating dot {rating} ({ratingKey}) on Workspace.Raised = {dotRatio:0.00}:1 (< 4.5:1).");
            }

            // 3. Grid tile caption & Gallery edge-zone chevrons (OnMediaOverlayScrim on MediaOverlayScrim over #000 and #FFF).
            if (colors.TryGetValue("Workspace.MediaOverlayScrim", out Color scrimColor)
                && colors.TryGetValue("Workspace.OnMediaOverlayScrim", out Color onScrimColor))
            {
                string onScrim = ThemePalette.Hex(onScrimColor);
                foreach (string under in new[] { "#000000", "#FFFFFF" })
                {
                    string composite = CompositeOver(scrimColor, under);
                    double captionRatio = ContrastRules.Contrast(onScrim, composite);
                    Assert.True(captionRatio >= 4.5,
                        $"{name}: media overlay text on scrim over {under} = {captionRatio:0.00}:1 (< 4.5:1).");

                    if (theme == ThemeTokenTheme.Light)
                    {
                        double wellRatio = ContrastRules.Contrast(raised, composite);
                        Assert.True(wellRatio >= 4.5,
                            $"{name}: Light rating dot well (Raised) on scrim over {under} = {wellRatio:0.00}:1 (< 4.5:1).");
                    }
                }
            }

            // 4. Gallery stage overlays (E4 / Overlay at 92 % opacity over #000 and #FFF, plus Warning badge).
            string overlay = Hex("Workspace.Overlay");
            string text = Hex("Workspace.Text");
            string warning = Hex("Workspace.Warning");
            Assert.True(ContrastRules.Contrast(warning, overlay) >= 4.5,
                $"{name}: sample warning mark (Warning on Overlay) < 4.5:1.");
            foreach (string under in new[] { "#000000", "#FFFFFF" })
            {
                string stageSurface = ContrastRules.Blend(overlay, under, 0.92);
                double stageText = ContrastRules.Contrast(text, stageSurface);
                Assert.True(stageText >= 4.5,
                    $"{name}: stage overlay text at 0.92 over {under} = {stageText:0.00}:1 (< 4.5:1).");
            }

            // 5. Hits dock loading placeholder icon (EmptyStateIcon on LoadingPlaceholder >= 3:1 UI).
            if (colors.TryGetValue("Workspace.LoadingPlaceholder", out Color placeholderColor)
                && colors.TryGetValue("Workspace.EmptyStateIcon", out Color iconColor))
            {
                double placeholderIcon = ContrastRules.Contrast(ThemePalette.Hex(iconColor), ThemePalette.Hex(placeholderColor));
                Assert.True(placeholderIcon >= 3.0,
                    $"{name}: hits dock placeholder icon on LoadingPlaceholder = {placeholderIcon:0.00}:1 (< 3.0:1).");
            }

            // 6. Hits dock focus ring & selection surface.
            string focusKey = colors.ContainsKey("Workspace.FocusRing") ? "Workspace.FocusRing" : "Workspace.Accent";
            string selSurfaceKey = colors.ContainsKey("Workspace.SelectionSurface") ? "Workspace.SelectionSurface" : "Workspace.AccentSurface";
            Assert.True(ContrastRules.Contrast(text, Hex(selSurfaceKey)) >= 4.5,
                $"{name}: Text on {selSurfaceKey} < 4.5:1.");
            Assert.True(ContrastRules.Contrast(Hex(focusKey), Hex("Workspace.Background")) >= 3.0,
                $"{name}: {focusKey} on Background < 3.0:1.");
            Assert.True(ContrastRules.Contrast(Hex(focusKey), Hex("Workspace.Panel")) >= 3.0,
                $"{name}: {focusKey} on Panel < 3.0:1.");

            // 7. Watcher status pills (Watching, Paused, Error, Neutral).
            foreach (string state in new[] { "Watching", "Paused", "Error", "Neutral" })
            {
                string fgKey = $"Workspace.Status.{state}.Foreground";
                string bgKey = $"Workspace.Status.{state}.Background";
                if (colors.TryGetValue(fgKey, out Color sFg) && colors.TryGetValue(bgKey, out Color sBg))
                {
                    double ratio = ContrastRules.Contrast(ThemePalette.Hex(sFg), ThemePalette.Hex(sBg));
                    Assert.True(ratio >= 4.5,
                        $"{name}: watcher status pill {state} = {ratio:0.00}:1 (< 4.5:1).");
                }
            }

            // 8. Tag chips (Text on ChipFill and ChipSelectedFill).
            Assert.True(ContrastRules.Contrast(text, Hex("Workspace.ChipFill")) >= 4.5,
                $"{name}: tag chip Text on ChipFill < 4.5:1.");
            Assert.True(ContrastRules.Contrast(text, Hex("Workspace.ChipSelectedFill")) >= 4.5,
                $"{name}: selected tag chip Text on ChipSelectedFill < 4.5:1.");
        }

        Assert.Equal(19, paletteCount);
    });

    [Fact]
    public void ChangedBooruSourceFilesHaveZeroDesignLintViolationsAndBindSemanticTokens()
    {
        string[] forbiddenRules =
        [
            DesignRules.ColorHex,
            DesignRules.ColorCode,
            DesignRules.RadiusLiteral,
            DesignRules.SpacingOffGrid,
            DesignRules.ControlHeightLiteral,
        ];

        foreach (string relative in ChangedBooruFiles)
        {
            string content = File.ReadAllText(Root(relative));
            DesignViolation[] violations = DesignLintScanner.ScanFile(relative, content)
                .Where(v => forbiddenRules.Contains(v.Rule, StringComparer.Ordinal))
                .ToArray();
            Assert.True(violations.Length == 0,
                $"{relative} has design-lint violations:\n"
                + string.Join("\n", violations.Select(v => $"  {v.Rule} L{v.Line}: {v.Snippet}")));
        }

        string grid = File.ReadAllText(Root("Desktop/Views/Booru/BooruWorkbenchView.Grid.cs"));
        Assert.Contains("Workspace.MediaOverlayScrim", grid);
        Assert.Contains("Workspace.OnMediaOverlayScrim", grid);
        Assert.Contains("Workspace.MediaOverlayBorder", grid);
        Assert.DoesNotContain("Brushes.White", grid);
        Assert.DoesNotContain("Color.FromArgb", grid);

        string gallery = File.ReadAllText(Root("Desktop/Views/Booru/BooruGalleryPanel.cs"));
        Assert.Contains("Workspace.MediaOverlayScrim", gallery);
        Assert.Contains("Workspace.OnMediaOverlayScrim", gallery);
        Assert.Contains("Workspace.ControlBorder", gallery);
        Assert.Contains("high-contrast", gallery);

        string dock = File.ReadAllText(Root("Desktop/Views/Booru/BooruGalleryHitsDock.cs"));
        Assert.Contains("Workspace.LoadingPlaceholder", dock);
        Assert.Contains("Workspace.EmptyStateIcon", dock);
        Assert.Contains("Workspace.FocusRing", dock);
        Assert.Contains("Workspace.SelectionBorder", dock);
        Assert.Contains("Workspace.SelectionSurface", dock);
        Assert.Contains("Workspace.Hover", dock);

        string workbench = File.ReadAllText(Root("Desktop/Views/Booru/BooruWorkbenchView.cs"));
        Assert.Contains("Workspace.OnAccent", workbench);
        Assert.Contains("AutoCompleteBoxPopupBoxShadow", workbench);
        Assert.Contains("status-paused", workbench);
        Assert.Contains("status-watching", workbench);
        Assert.Contains("status-error", workbench);

        string expander = File.ReadAllText(Root("Desktop/Views/Booru/BooruWatcherCheckReportExpander.cs"));
        Assert.Contains("Workspace.Size.ControlCompact", expander);

        string list = File.ReadAllText(Root("Desktop/Views/Booru/BooruWorkbenchView.List.cs"));
        Assert.Contains("ListCardInsetProperty", list);

        string listActions = File.ReadAllText(Root("Desktop/Views/Booru/BooruWorkbenchView.ListActions.cs"));
        Assert.Contains("MetaFontSizeProperty", listActions);

        string sidebar = File.ReadAllText(Root("Desktop/Views/Booru/BooruMediaSidebar.cs"));
        Assert.Contains("high-contrast", sidebar);
        Assert.Contains("Workspace.FocusRing", sidebar);
    }

    internal static string CompositeOver(Color top, string backdropHex)
    {
        string opaqueTop = ThemePalette.Hex(Color.FromRgb(top.R, top.G, top.B));
        return top.A == 255 ? opaqueTop : ContrastRules.Blend(opaqueTop, backdropHex, top.A / 255d);
    }

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}

[Collection("Booru exact navigation")]
public sealed class BooruLightModeUiThemingTests
{
    private static readonly DateTimeOffset ObservedAt = new(2026, 12, 8, 4, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GridTileCaptionAndRatingDotWellMeetContrastInLightAndDark(bool dark) => InWindow((harness, model, view, window) =>
    {
        window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        BooruPostView[] rated =
        [
            BooruUiFixtures.Post("101", rating: BooruRating.General),
            BooruUiFixtures.Post("102", rating: BooruRating.Sensitive),
            BooruUiFixtures.Post("103", rating: BooruRating.Questionable),
            BooruUiFixtures.Post("104", rating: BooruRating.Explicit),
            BooruUiFixtures.Post("105", rating: BooruRating.Unknown),
        ];
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, rated)));
        view.RestoreResultView(BooruResultView.Grid, MediaTileSize.Medium);
        Search(model, view);
        Settle(window);

        Color raised = ColorOf(window.FindResource(window.ActualThemeVariant, "Workspace.Raised"));
        foreach (BooruPostView post in rated)
        {
            Border tile = Assert.Single(view.TilePanel!.Children.OfType<Border>(), child => child.Name == "BooruResult:" + post.PostId);
            Border caption = Assert.Single(tile.GetVisualDescendants().OfType<Border>(), b => b.Name == "BooruTileCaption:" + post.PostId);
            TextBlock line = Assert.Single(tile.GetVisualDescendants().OfType<TextBlock>(), t => t.Name == "BooruTileLine:" + post.PostId);
            Border dot = Assert.Single(tile.GetVisualDescendants().OfType<Border>(), b => b.Name == "BooruTileRatingDot:" + post.PostId);
            Border dotWell = Assert.IsType<Border>(dot.Parent);

            Assert.Equal(raised, ColorOf(dotWell.Background));
            double dotRatio = ContrastRules.Contrast(ThemePalette.Hex(ColorOf(dot.Background)), ThemePalette.Hex(raised));
            Assert.True(dotRatio >= 4.5,
                $"Tile {post.PostId} ({post.Rating}, dark={dark}): dot on Raised well = {dotRatio:0.00}:1 (< 4.5:1).");

            if (caption.Background is ISolidColorBrush scrimBrush && line.Foreground is ISolidColorBrush lineBrush)
            {
                string fg = ThemePalette.Hex(lineBrush.Color);
                foreach (string under in new[] { "#000000", "#FFFFFF" })
                {
                    string composite = BooruLightModeThemingTests.CompositeOver(scrimBrush.Color, under);
                    double ratio = ContrastRules.Contrast(fg, composite);
                    Assert.True(ratio >= 4.5,
                        $"Tile {post.PostId} (dark={dark}): caption text on scrim over {under} = {ratio:0.00}:1 (< 4.5:1).");
                }
            }
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GalleryStageOverlaysEdgeBadgesAndHighContrastStatesApplyCleanly(bool dark) => InWindow((harness, model, view, window) =>
    {
        window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        harness.Serve(pages: 1, perPage: 3);
        Search(model, view);
        view.RestoreMediaSidebar(open: false);
        view.SetResultView(BooruResultView.Gallery, save: false);
        Settle(window);

        BooruGalleryPanel gallery = view.Gallery;
        Panel stageActionsHost = ById<Panel>(view, "BooruGalleryStageActions");
        Border overlay = Assert.IsType<Border>(stageActionsHost.Children[0]);
        Assert.Contains("booru-stage-overlay", overlay.Classes);
        Assert.Equal(new Thickness(1), overlay.BorderThickness);
        Assert.Equal(ColorOf(window.FindResource(window.ActualThemeVariant, "Workspace.ControlBorder")), ColorOf(overlay.BorderBrush));
        Assert.InRange(overlay.Opacity, 0.91, 0.93);

        Border edgeBadge = Assert.IsType<Border>(((Border)gallery.NextEdgeZone).Child);
        Assert.Contains("booru-edge-badge", edgeBadge.Classes);
        Assert.Equal(new Thickness(1), edgeBadge.BorderThickness);
        IconGlyph chevron = Assert.IsType<IconGlyph>(edgeBadge.Child);
        if (edgeBadge.Background is ISolidColorBrush scrim && chevron.Foreground is ISolidColorBrush fg)
        {
            foreach (string under in new[] { "#000000", "#FFFFFF" })
            {
                double ratio = ContrastRules.Contrast(ThemePalette.Hex(fg.Color),
                    BooruLightModeThemingTests.CompositeOver(scrim.Color, under));
                Assert.True(ratio >= 4.5,
                    $"Edge chevron (dark={dark}) over {under} = {ratio:0.00}:1 (< 4.5:1).");
            }
        }

        window.Classes.Add("high-contrast");
        Settle(window);
        Assert.Equal(1d, overlay.Opacity);
        Assert.Equal(new Thickness(2), overlay.BorderThickness);
        Border stage = Assert.IsType<Border>(gallery.Stage);
        Assert.Equal(new Thickness(1), stage.BorderThickness);
        Assert.Equal(ColorOf(window.FindResource(window.ActualThemeVariant, "Workspace.ControlBorder")), ColorOf(stage.BorderBrush));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QuietSidebarChipsRestoreBorderOnlyInHighContrast(bool dark) => InWindow((harness, model, view, window) =>
    {
        window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        harness.Serve(pages: 1, perPage: 1);
        view.SetResultView(BooruResultView.Grid, save: false);
        Search(model, view);
        Settle(window);

        BooruMediaSidebar sidebar = Sidebar(view);
        ChipOutline neutral = Assert.IsType<ChipOutline>(SourceTag(sidebar, "blue_eyes").Content);
        Assert.Equal(0, neutral.StrokeThickness);

        Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(neutral)).Classes.Add("high-contrast");
        Settle(window);
        Assert.Equal(1, neutral.StrokeThickness);
        Assert.Equal(ColorOf(window.FindResource(window.ActualThemeVariant, "Workspace.ControlBorder")), ColorOf(neutral.Stroke));
    });

    [Fact]
    public void WatcherStatusPillsMapPausedActiveCooldownAndErrorToSemanticClasses() => InWindow((harness, model, view, window) =>
    {
        DateTimeOffset now = harness.Clock.GetUtcNow();
        harness.Watchers.Seed(
            BooruUiFixtures.Watcher("w-active", "cat", BooruWatcherStatus.Active, harness.Clock),
            BooruUiFixtures.Watcher("w-paused", "dog", BooruWatcherStatus.Paused, harness.Clock),
            BooruUiFixtures.Watcher("w-cooldown", "fox", BooruWatcherStatus.Cooldown, harness.Clock, cooldownUntil: now + TimeSpan.FromMinutes(10)),
            BooruUiFixtures.Watcher("w-error", "owl", BooruWatcherStatus.Error, harness.Clock, errorCode: "http-500"));
        BooruComponentDispatcher.Wait(view.ActivateAsync());
        Settle(window);

        ById<Button>(view, BooruWorkbenchView.OpenWatchersName).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.True(view.IsWatchersTabSelected);

        Border Pill(string watcherId)
        {
            Border card = Assert.Single(view.GetVisualDescendants().OfType<Border>(), b => b.Name == "BooruWatcher:" + watcherId);
            return Assert.Single(card.GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("status-pill"));
        }

        Border active = Pill("w-active");
        Assert.Contains("status-watching", active.Classes);
        Assert.Contains("workspace-status-active", active.Classes);

        Border paused = Pill("w-paused");
        Assert.Contains("status-paused", paused.Classes);
        Assert.Contains("workspace-status-warning", paused.Classes);
        Assert.DoesNotContain("workspace-status-none", paused.Classes);

        Border cooldown = Pill("w-cooldown");
        Assert.Contains("status-paused", cooldown.Classes);
        Assert.Contains("workspace-status-warning", cooldown.Classes);

        Border error = Pill("w-error");
        Assert.Contains("status-error", error.Classes);
        Assert.Contains("workspace-status-error", error.Classes);
    });

    [Fact]
    public void ListCardsReactLiveToDensityInsetAndMetaFontScaling() => InWindow((harness, model, view, window) =>
    {
        harness.Serve(pages: 1, perPage: 1);
        Search(model, view);
        Settle(window);

        Border card = Hit(view, "101");
        BooruResultActionRow actions = ById<BooruResultActionRow>(card, "BooruResultActions:101");
        Assert.Equal(new Thickness(12, 0, 12, 0), card.Padding);
        Assert.InRange(actions.Bounds.Height, 23.5, 24.5);

        window.Resources["Workspace.Inset.ListCard"] = new Thickness(8);
        Settle(window);
        Assert.Equal(new Thickness(8, 0, 8, 0), card.Padding);

        window.Resources["Workspace.Text.Meta"] = 16d;
        Settle(window);
        Assert.True(actions.Bounds.Height >= 28d,
            $"Action row should expand for 16-DIP meta text, got {actions.Bounds.Height:0.0}.");
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LocalTagSelectedSuggestionRowUsesOnAccentForegroundInLightAndDark(bool dark) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        BooruCatalogSnapshot snapshot = new(BooruCatalogSnapshot.ScopedIdentitySchemaVersion,
            [
                new("danbooru", "101", new BooruPostClaim("danbooru", "101",
                    BooruPostClaimPresence.Tags | BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.General,
                    Tags: [new BooruPostClaimTag("cat", BooruPostClaimTagCategory.General)]), ObservedAt, ObservedAt),
                new("danbooru", "102", new BooruPostClaim("danbooru", "102",
                    BooruPostClaimPresence.Tags | BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.General,
                    Tags: [new BooruPostClaimTag("cat", BooruPostClaimTagCategory.General),
                           new BooruPostClaimTag("calf", BooruPostClaimTagCategory.General)]), ObservedAt, ObservedAt),
            ], []);
        using BooruWorkbenchView view = new(new BooruWorkbenchModel(harness.Services), ownsModel: true, readLocalTagCatalog: () => snapshot);
        Window window = new() { Content = view, RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light };
        window.Show();
        window.Activate();
        window.PlatformImpl!.Resize(new Size(1100, 700), WindowResizeReason.User);
        try
        {
            Settle(window);
            SearchBox input = ById<SearchBox>(view, BooruWorkbenchView.InputName);
            Assert.True(input.Focus());
            input.Text = "ca";
            input.SelectionStart = input.SelectionEnd = input.CaretIndex = 2;
            Settle(window);

            Button? FindRow(string tag) => window.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(b => b.IsEffectivelyVisible && AutomationProperties.GetAutomationId(b) == BooruWorkbenchView.LocalTagPrefix + tag);
            await BooruTestSupport.WaitAsync(() => FindRow("cat") is not null, "local tag suggestion cat");

            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            Settle(window);

            Button selected = Assert.IsType<Button>(FindRow("cat"));
            Assert.Contains("primary", selected.Classes);
            TextBlock countText = Assert.Single(selected.GetVisualDescendants().OfType<TextBlock>(), t => t.Classes.Contains("workspace-meta"));
            Color countFg = ColorOf(countText.Foreground);
            Color onAccent = ColorOf(window.FindResource(window.ActualThemeVariant, "Workspace.OnAccent"));
            Color accent = ColorOf(window.FindResource(window.ActualThemeVariant, "Workspace.Accent"));
            Assert.Equal(onAccent, countFg);
            double ratio = ContrastRules.Contrast(ThemePalette.Hex(countFg), ThemePalette.Hex(accent));
            Assert.True(ratio >= 4.5,
                $"Local tag selected row count (dark={dark}): {ratio:0.00}:1 (< 4.5:1).");
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GalleryHitsDockUsesSemanticPlaceholderFocusAndSelectionBrushes(bool dark) => InWindow((harness, model, view, window) =>
    {
        window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        harness.Serve(pages: 1, perPage: 3);
        Search(model, view);
        view.SetResultView(BooruResultView.Gallery, save: false);
        Settle(window);

        Assert.DoesNotContain(view.GetVisualDescendants().OfType<Border>(), b => b.Name == "BooruMediaOverlayShadow");
        BooruMediaSidebar sidebar = Sidebar(view);
        ExpandInfo(sidebar, window);
        FlyoutPresenter presenter = Assert.Single(sidebar.FactsFlyout.Body.GetVisualAncestors().OfType<FlyoutPresenter>());
        Assert.Equal(new Thickness(1), presenter.BorderThickness);
        Assert.Equal(ColorOf(window.FindResource(window.ActualThemeVariant, "Workspace.ControlBorder")), ColorOf(presenter.BorderBrush));
        sidebar.FactsFlyout.Hide();

        BooruGalleryHitsDock dock = Assert.Single(view.GetVisualDescendants().OfType<BooruGalleryHitsDock>(), d => d.Name == "BooruGalleryHitsDock");
        BooruComponentDispatcher.WaitUntil(() => { Settle(window); return dock.RealizedCount > 0; }, "realized gallery hits");
        Border cell = dock.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("booru-hit-cell"));
        Panel cellPanel = Assert.IsType<Panel>(cell.Child);
        Border picture = Assert.IsType<Border>(cellPanel.Children[0]);
        Border current = Assert.IsType<Border>(cellPanel.Children[2]);
        Border focus = Assert.IsType<Border>(cellPanel.Children[3]);

        Assert.Equal(new Thickness(2), focus.BorderThickness);
        Assert.Equal(new Thickness(WorkspaceMetrics.Space2), focus.Margin);
        if (window.TryFindResource("Workspace.FocusRing", window.ActualThemeVariant, out object? focusRing))
            Assert.Equal(ColorOf(focusRing), ColorOf(focus.BorderBrush));
        if (window.TryFindResource("Workspace.SelectionBorder", window.ActualThemeVariant, out object? selectionBorder))
            Assert.Equal(ColorOf(selectionBorder), ColorOf(current.BorderBrush));
        if (window.TryFindResource("Workspace.LoadingPlaceholder", window.ActualThemeVariant, out object? placeholder))
            Assert.Equal(ColorOf(placeholder), ColorOf(picture.Background));
    });

    private static Color ColorOf(object? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;
}
