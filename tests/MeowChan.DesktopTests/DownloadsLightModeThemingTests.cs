using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Theming;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

/// <summary>
/// r36-lightmode-downloads: targeted WCAG AA contrast, Light/Dark/High-Contrast/Accent-Preset theming,
/// and regression contracts for Downloads, Watcher Details, Mini-Reader, Titlebar/Status Graph, Footer, and Docking.
/// </summary>
[Collection("Avalonia global state")]
public sealed class DownloadsLightModeThemingTests
{
    private static IEnumerable<(string Name, ThemePalette Palette)> AllBundledPalettes()
    {
        ThemePaletteBase dark = ThemePaletteTests.Base(ThemeTokenTheme.Dark);
        ThemePaletteBase light = ThemePaletteTests.Base(ThemeTokenTheme.Light);

        yield return ("Dark", ThemePalette.Build(dark));
        yield return ("Light", ThemePalette.Build(light));
        yield return (ThemePreference.ClassicDark, WorkspaceThemePresets.BuildClassic(dark, ThemePreference.ClassicDark));
        yield return (ThemePreference.ClassicLight, WorkspaceThemePresets.BuildClassic(light, ThemePreference.ClassicLight));
        yield return (ThemePreference.Sepia, WorkspaceThemePresets.BuildSepia(light));
        yield return (WorkspaceThemePresets.HighContrastDark, WorkspaceThemePresets.BuildHighContrast(dark));
        yield return (WorkspaceThemePresets.HighContrastLight, WorkspaceThemePresets.BuildHighContrast(light));

        foreach (ThemeAccentPreset preset in ThemeAccentPresets.All)
        {
            ThemeColorOverrides overrides = ThemeAccentPresets.Apply(ThemeColorOverrides.Empty, preset,
                theme => (theme == ThemeTokenTheme.Dark ? dark : light).Colors["Workspace.Accent"]);
            foreach (ThemePaletteBase basis in new[] { dark, light })
            {
                ThemePreview preview = ThemeCustomization.Preview(basis, overrides.ColorsFor(basis.Theme));
                Assert.True(preview.Accepted, $"{basis.Theme}/{preset.Id} must pass the base contrast gate.");
                yield return ($"{basis.Theme}/{preset.Id}", preview.Palette);
            }
        }
    }

    [Fact]
    public void DownloadsDomainTokensPassWcagAaAcrossLightDarkPresetsAccentsAndHighContrast()
    {
        (string Label, string Foreground, string Background, double Minimum)[] pairs =
        [
            ("Titlebar idle badge on Panel", "Workspace.SubtleText", "Workspace.Panel", 4.5),
            ("Titlebar idle badge hover on Hover", "Workspace.SubtleText", "Workspace.Hover", 4.5),
            ("Titlebar active badge on Panel", "Workspace.Text", "Workspace.Panel", 4.5),
            ("Titlebar problems badge on WarningSurface", "Workspace.Warning", "Workspace.WarningSurface", 4.5),
            ("Watcher metric muted on Card", "Workspace.SubtleText", "Workspace.Card", 4.5),
            ("Watcher metric value on Card", "Workspace.Text", "Workspace.Card", 4.5),
            ("Watcher metric hover on Hover", "Workspace.Text", "Workspace.Hover", 4.5),
            ("Watcher metric pressed on SelectionSurface", "Workspace.Text", "Workspace.SelectionSurface", 4.5),
            ("Status pill Watching text on bg", "Workspace.Status.Watching.Foreground", "Workspace.Status.Watching.Background", 4.5),
            ("Status pill Watching border on Panel", "Workspace.Status.Watching.Border", "Workspace.Panel", 3.0),
            ("Status pill Paused text on bg", "Workspace.Status.Paused.Foreground", "Workspace.Status.Paused.Background", 4.5),
            ("Status pill Paused border on Panel", "Workspace.Status.Paused.Border", "Workspace.Panel", 3.0),
            ("Status pill Error text on bg", "Workspace.Status.Error.Foreground", "Workspace.Status.Error.Background", 4.5),
            ("Status pill Error border on Panel", "Workspace.Status.Error.Border", "Workspace.Panel", 3.0),
            ("Status pill Success text on bg", "Workspace.Status.Success.Foreground", "Workspace.Status.Success.Background", 4.5),
            ("Status pill Success border on Panel", "Workspace.Status.Success.Border", "Workspace.Panel", 3.0),
            ("Status pill Neutral text on bg", "Workspace.Status.Neutral.Foreground", "Workspace.Status.Neutral.Background", 4.5),
            ("Status pill Neutral border on Panel", "Workspace.Status.Neutral.Border", "Workspace.Panel", 3.0),
            ("Problems chip hover on Card", "Workspace.Status.Paused.Foreground", "Workspace.Card", 4.5),
            ("Video placeholder meta on LoadingPlaceholder", "Workspace.Muted", "Workspace.LoadingPlaceholder", 4.5),
            ("Media tile placeholder icon on LoadingPlaceholder", "Workspace.EmptyStateIcon", "Workspace.LoadingPlaceholder", 3.0),
            ("Watcher new-finding dot on SelectionSurface", "Workspace.Accent", "Workspace.SelectionSurface", 4.5),
            ("Titlebar network graph on Panel", "Workspace.Stats.Network", "Workspace.Panel", 3.0),
            ("Titlebar disk graph on Panel", "Workspace.Stats.Disk", "Workspace.Panel", 3.0),
            ("Resize grip focus ring on Panel", "Workspace.FocusRing", "Workspace.Panel", 3.0),
            ("Resize grip hover divider on Panel", "Workspace.DividerStrong", "Workspace.Panel", 3.0),
            ("Disabled source warning icon on WarningSurface", "Workspace.Warning", "Workspace.WarningSurface", 3.0),
        ];

        int palettesChecked = 0;
        foreach (var (name, palette) in AllBundledPalettes())
        {
            palettesChecked++;
            foreach (var (label, fgKey, bgKey, minimum) in pairs)
            {
                string fg = ThemePalette.Hex(palette.Colors[fgKey]);
                string bg = ThemePalette.Hex(palette.Colors[bgKey]);
                double ratio = ContrastRules.Contrast(fg, bg);
                Assert.True(ratio >= minimum,
                    $"{name} — {label}: {fgKey} ({fg}) on {bgKey} ({bg}) = {ratio:0.00}:1 (needs >= {minimum:0.0}:1).");
            }

            // Mini-Reader "+n" overlay scrim remains readable over both pure black and pure white media.
            string onScrim = ThemePalette.Hex(palette.Colors["Workspace.OnMediaOverlayScrim"]);
            string scrim = ThemePalette.Hex(palette.Colors["Workspace.MediaOverlayScrim"]);
            foreach (string mediaBackdrop in new[] { "#000000", "#FFFFFF" })
            {
                string effective = ContrastRules.CompositeOver(scrim, mediaBackdrop);
                double ratio = ContrastRules.Contrast(onScrim, effective);
                Assert.True(ratio >= 4.5,
                    $"{name} — Mini-Reader +n scrim ({scrim}) over {mediaBackdrop} -> {effective} vs {onScrim} = {ratio:0.00}:1 (< 4.5:1).");
            }
        }

        Assert.Equal(19, palettesChecked);
    }

    [Fact]
    public void TitlebarBadgesGraphAndInspectorStatusMeetWcagAaInLightAndDark() =>
        DownloadWindowFixture.Run(async fixture =>
        {
            MainWindow window = fixture.Window;
            ThemeVariant? previousVariant = Application.Current?.RequestedThemeVariant;
            try
            {
                DesktopThreadEntry watching = DownloadWindowFixture.Thread(1);
                DesktopThreadEntry failed = DownloadWindowFixture.Thread(2, status: MediaWorkStatus.NeedsIntervention, targetVolume: "fixture:known");
                fixture.ShowThreads([watching, failed], 1, 2);
                fixture.Select(1);
                fixture.CallWindow("OpenWorkspaceDetails");

                TitleBarCount downloadCount = fixture.Find<TitleBarCount>("TitleBarDownloadCount");
                TitleBarCount problemCount = fixture.Find<TitleBarCount>("TitleBarProblemCount");
                StackPanel downloadBadge = fixture.Find<StackPanel>("TitleBarDownloadBadge");
                StackPanel problemBadge = fixture.Find<StackPanel>("TitleBarProblemBadge");
                IoGraph networkGraph = fixture.Find<IoGraph>("TransferSpeedGraph");
                HeaderIoMarker downMarker = fixture.Find<HeaderIoMarker>("TransferDownMarker");
                HeaderIoMarker upMarker = fixture.Find<HeaderIoMarker>("TransferUpMarker");
                ThreadStatus status = fixture.Find<ThreadStatus>("InspectorThreadStatus");
                Button statusButton = status.MenuButton;
                TextBlock statusText = status.LabelControl;

                await BooruTestSupport.WaitAsync(() => downloadCount.Text == "0" && problemCount.Text == "1", "titlebar status counts");

                foreach (ThemeVariant variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
                {
                    ApplyTheme(window, variant);

                    Color panelBg = ReadBrushColor(window, "Workspace.Panel");
                    Color mutedFg = ReadBrushColor(window, "Workspace.Muted");
                    Color warningFg = ReadBrushColor(window, "Workspace.Warning");
                    Color warningBg = ReadBrushColor(window, "Workspace.WarningSurface");
                    Color statsNetwork = ReadBrushColor(window, "Workspace.Stats.Network");
                    Color statsNetworkSurface = ReadBrushColor(window, "Workspace.Stats.NetworkSurface");

                    // Idle download badge stays opaque and uses Muted (>= 4.5:1).
                    Assert.Equal(1, downloadBadge.Opacity);
                    Assert.Contains("titlebar-badge-idle", downloadBadge.Classes);
                    Color idleDownloadFg = Assert.IsAssignableFrom<ISolidColorBrush>(downloadCount.Foreground).Color;
                    Assert.Equal(mutedFg, idleDownloadFg);
                    Assert.True(ContrastRules.Contrast(ThemePalette.Hex(idleDownloadFg), ThemePalette.Hex(panelBg)) >= 4.5,
                        $"{variant}: idle titlebar download badge contrast below WCAG AA.");

                    // Active problem badge stays opaque and uses Warning on WarningSurface (>= 4.5:1).
                    Assert.Equal(1, problemBadge.Opacity);
                    Assert.DoesNotContain("titlebar-badge-idle", problemBadge.Classes);
                    Color activeProblemFg = Assert.IsAssignableFrom<ISolidColorBrush>(problemCount.Foreground).Color;
                    Assert.Equal(warningFg, activeProblemFg);
                    Assert.True(ContrastRules.Contrast(ThemePalette.Hex(activeProblemFg), ThemePalette.Hex(warningBg)) >= 4.5,
                        $"{variant}: active titlebar problem badge contrast below WCAG AA.");

                    // Network graph and directional markers resolve Workspace.Stats.Network tokens (>= 3.0:1 on Panel).
                    Assert.Equal(statsNetwork, Assert.IsAssignableFrom<ISolidColorBrush>(networkGraph.Stroke).Color);
                    Assert.Equal(statsNetworkSurface, Assert.IsAssignableFrom<ISolidColorBrush>(networkGraph.Fill).Color);
                    Assert.Equal(statsNetwork, Assert.IsAssignableFrom<ISolidColorBrush>(downMarker.Stroke).Color);
                    Assert.Equal(statsNetwork, Assert.IsAssignableFrom<ISolidColorBrush>(upMarker.Stroke).Color);
                    Assert.True(ContrastRules.Contrast(ThemePalette.Hex(statsNetwork), ThemePalette.Hex(panelBg)) >= 3.0,
                        $"{variant}: network graph stroke contrast below WCAG AA UI minimum.");

                    fixture.Select(1);
                    Assert.Contains("tone-quiet", statusButton.Classes);
                    Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(statusButton.Background).Color);
                    Color idleStatus = Assert.IsAssignableFrom<ISolidColorBrush>(statusText.Foreground).Color;
                    Assert.Equal(mutedFg, idleStatus);
                    Assert.True(ContrastRules.Contrast(ThemePalette.Hex(idleStatus), ThemePalette.Hex(panelBg)) >= 4.5);

                    fixture.Select(2);
                    Assert.Contains("tone-warning", statusButton.Classes);
                    Color failureBackground = Assert.IsAssignableFrom<ISolidColorBrush>(statusButton.Background).Color;
                    Color failureText = Assert.IsAssignableFrom<ISolidColorBrush>(statusText.Foreground).Color;
                    Assert.Equal(warningBg, failureBackground);
                    Assert.Equal(warningFg, failureText);
                    Assert.True(ContrastRules.Contrast(ThemePalette.Hex(failureText), ThemePalette.Hex(failureBackground)) >= 4.5);
                    statusButton.Classes.Add("popup-open");
                    Assert.Equal(warningFg, Assert.IsAssignableFrom<ISolidColorBrush>(statusButton.BorderBrush).Color);
                    Assert.True(ContrastRules.Contrast(ThemePalette.Hex(warningFg), ThemePalette.Hex(panelBg)) >= 3.0);
                    statusButton.Classes.Remove("popup-open");
                    fixture.Select(1);

                    // Jump buttons use the shared ghost style and the shared focus adorner.
                    Button posts = fixture.Find<Button>("InspectorInfoPostsTile");
                    Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(posts.BorderBrush).Color);
                    Assert.NotNull(posts.FocusAdorner);
                    Border watchCard = fixture.Find<Border>("InspectorInfoWatchCard");
                    Assert.Equal(new Thickness(), watchCard.BorderThickness);
                    Color background = ReadBrushColor(window, "Workspace.Background");
                    Assert.Equal(background, Assert.IsAssignableFrom<ISolidColorBrush>(watchCard.Background).Color);
                    Assert.Equal(background, Assert.IsAssignableFrom<ISolidColorBrush>(
                        fixture.Find<Border>("InspectorInfoExcerptSection").Background).Color);
                    Assert.Equal(ReadBrushColor(window, "Workspace.Elevation.E0"), Assert.IsAssignableFrom<ISolidColorBrush>(
                        fixture.Find<ContentControl>("InspectorInfoOpeningMedia").Background).Color);

                    Panel watcherMetrics = fixture.Find<Panel>("DownloadsWatcherInfoMetrics");
                    Assert.Equal(3, watcherMetrics.Children.Count);
                    Assert.All(watcherMetrics.Children, item =>
                    {
                        Button jump = Assert.IsType<Button>(item);
                        Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(jump.BorderBrush).Color);
                        Assert.NotNull(jump.FocusAdorner);
                    });
                }

                // High-contrast top-level class reinforces chrome dividers and inspector surfaces.
                window.Classes.Add("high-contrast");
                ApplyTheme(window, ThemeVariant.Light);
                Color hcControlBorder = ReadBrushColor(window, "Workspace.ControlBorder");
                Assert.Equal(hcControlBorder, Assert.IsAssignableFrom<ISolidColorBrush>(fixture.Find<Border>("WorkspaceTitleBarFrame").BorderBrush).Color);
                Assert.Equal(hcControlBorder, Assert.IsAssignableFrom<ISolidColorBrush>(fixture.Find<Border>("WorkspaceNavigation").BorderBrush).Color);
                Assert.Equal(hcControlBorder, Assert.IsAssignableFrom<ISolidColorBrush>(fixture.Find<Border>("DownloadsListHeader").BorderBrush).Color);
                Assert.Equal(1, fixture.Find<Border>("MediaFocusHeaderStrip").Opacity);
                Assert.Equal(4, fixture.Find<ProgressBar>("InspectorProgressBar").Height);
            }
            finally
            {
                window.Classes.Remove("high-contrast");
                if (Application.Current != null) Application.Current.RequestedThemeVariant = previousVariant;
                window.RequestedThemeVariant = previousVariant;
            }
        });

    [Fact]
    public void SourceContractsPreserveLightModeHighContrastAndLiveTheming()
    {
        string mainWindowXaml = File.ReadAllText(ThemePaletteTests.Root("Desktop/Shell/MainWindow.axaml"));
        XDocument doc = XDocument.Parse(mainWindowXaml);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        XElement inspectorLayout = doc.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "InspectorLayout");
        XElement inspectorInfoBody = doc.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "InspectorInfoBody");

        // The jump buttons get the common focus ring with no inspector-specific focus border.
        string inspectorStyles = inspectorLayout.Elements().First(e => e.Name.LocalName == "Grid.Styles").ToString();
        Assert.Contains("inspector-info-jump", inspectorStyles, StringComparison.Ordinal);
        Assert.DoesNotContain("inspector-info-jump:focus", inspectorStyles, StringComparison.Ordinal);
        Assert.DoesNotContain("inspector-info-metric", inspectorStyles, StringComparison.Ordinal);
        Assert.DoesNotContain(inspectorInfoBody.Elements(), e => e.Name.LocalName == "ScrollViewer.Styles");

        // No opacity-dimmed titlebar badges or milky DropOverlay backdrop; ShellHelpText scales with LineHeight.Body.
        XElement downloadBadge = doc.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "TitleBarDownloadBadge");
        XElement problemBadge = doc.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "TitleBarProblemBadge");
        Assert.Null(downloadBadge.Attribute("Opacity"));
        Assert.Null(problemBadge.Attribute("Opacity"));

        XElement dropOverlay = doc.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "DropOverlay");
        XElement dropBackdrop = dropOverlay.Elements().First();
        Assert.Null(dropBackdrop.Attribute("Opacity"));
        Assert.Equal("{DynamicResource Workspace.OverlayScrim}", (string?)dropBackdrop.Attribute("Background"));

        XElement shellHelpText = doc.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "ShellHelpText");
        Assert.Equal("{DynamicResource Workspace.LineHeight.Body}", (string?)shellHelpText.Attribute("LineHeight"));

        XElement tabsLayout = doc.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "InspectorTabsLayout");
        Assert.Equal("{DynamicResource Workspace.Size.Control}", (string?)tabsLayout.Attribute("MinHeight"));

        // No 0.55 opacity dimming in TitleBarStatus or DownloadsWatcherInfo.
        string titleBarStatus = File.ReadAllText(ThemePaletteTests.Root("Desktop/Shell/MainWindow.TitleBarStatus.cs"));
        string watcherInfo = File.ReadAllText(ThemePaletteTests.Root("Desktop/Shell/MainWindow.DownloadsWatcherInfo.cs"));
        Assert.DoesNotContain("0.55", titleBarStatus, StringComparison.Ordinal);
        Assert.DoesNotContain(".55", watcherInfo, StringComparison.Ordinal);

        // Live theme subscriptions on custom-rendered titlebar and dock controls.
        foreach (string path in new[]
        {
            "Desktop/Controls/HeaderIoMarker.cs",
            "Desktop/Controls/TitleBarCount.cs",
            "Desktop/Controls/Docking/PanelResizeGrip.cs",
            "Desktop/Controls/Docking/DockHost.cs",
            "Desktop/Controls/Docking/BottomDockHost.cs",
        })
        {
            string source = File.ReadAllText(ThemePaletteTests.Root(path));
            Assert.Contains("ThemeRuntime.FollowApplied", source, StringComparison.Ordinal);
            Assert.Contains("ActualThemeVariantChanged", source, StringComparison.Ordinal);
        }

        // The shared filmstrip replaced the mini-reader's overflow badge with scrollable thumbnails.
        string postMedia = File.ReadAllText(ThemePaletteTests.Root("Desktop/Controls/PostMediaView.cs"));
        Assert.Contains("Workspace.LoadingPlaceholder", postMedia, StringComparison.Ordinal);
        string filmstrip = File.ReadAllText(ThemePaletteTests.Root("Desktop/Controls/PostMediaFilmstrip.cs"));
        Assert.Contains("Workspace.LoadingPlaceholder", filmstrip, StringComparison.Ordinal);
        Assert.Contains("WorkspaceChips.CreateTileFrame()", filmstrip, StringComparison.Ordinal);
        string chips = File.ReadAllText(ThemePaletteTests.Root("Desktop/Controls/WorkspaceChips.cs"));
        Assert.Contains("Classes = { \"tile-selection-ring\" }", chips, StringComparison.Ordinal);
        XElement tileFocus = Assert.Single(XDocument.Load(ThemePaletteTests.Root("Desktop/WorkspaceStyles.axaml")).Root!.Elements()
            .Where(style => (string?)style.Attribute("Selector") == "ListBoxItem:focus-visible Border.tile-selection-ring, Border.tile-selection-ring.tile-keyboard-focus"));
        Assert.Contains(tileFocus.Elements(), setter => (string?)setter.Attribute("Property") == "BorderBrush"
            && (string?)setter.Attribute("Value") == "{DynamicResource Workspace.FocusRing}");
        Assert.Contains("VideoPlayMarkView", filmstrip, StringComparison.Ordinal);
        string playMark = File.ReadAllText(ThemePaletteTests.Root("Desktop/VideoPlayMark.cs"));
        Assert.Contains("Workspace.MediaOverlayScrim", playMark, StringComparison.Ordinal);
        Assert.Contains("Workspace.OnMediaOverlayScrim", playMark, StringComparison.Ordinal);
        Assert.Contains("Workspace.MediaOverlayBorder", playMark, StringComparison.Ordinal);

        string mediaGrid = File.ReadAllText(ThemePaletteTests.Root("Desktop/Controls/InspectorMediaGrid.cs"));
        Assert.Contains("TileLoadingSkeleton _loadingSkeleton", mediaGrid, StringComparison.Ordinal);
        XElement loaderStyle = Assert.Single(XDocument.Load(ThemePaletteTests.Root("Desktop/WorkspaceStyles.axaml")).Root!.Elements(),
            style => (string?)style.Attribute("Selector") == "Border.tile-loading-skeleton");
        Assert.Contains(loaderStyle.Elements(), setter => (string?)setter.Attribute("Property") == "Background"
            && (string?)setter.Attribute("Value") == "{DynamicResource Workspace.Raised}");
        Assert.Contains("Workspace.EmptyStateIcon", mediaGrid, StringComparison.Ordinal);
        Assert.Contains("Workspace.SelectionSurface", mediaGrid, StringComparison.Ordinal);
        Assert.Contains("WorkspaceChips.CreateTileFrame()", mediaGrid, StringComparison.Ordinal);
        Assert.Contains("tile-container-selection", mediaGrid, StringComparison.Ordinal);

        string grip = File.ReadAllText(ThemePaletteTests.Root("Desktop/Controls/Docking/PanelResizeGrip.cs"));
        Assert.Contains("Workspace.FocusRing", grip, StringComparison.Ordinal);
        Assert.Contains("Workspace.DividerStrong", grip, StringComparison.Ordinal);
        Assert.Contains("Workspace.Divider", grip, StringComparison.Ordinal);

        string dockHost = File.ReadAllText(ThemePaletteTests.Root("Desktop/Controls/Docking/DockHost.cs"));
        Assert.Contains("Workspace.FocusRing", dockHost, StringComparison.Ordinal);
        Assert.Contains("Workspace.Shape.Radius.Overlay", dockHost, StringComparison.Ordinal);

        string bottomDock = File.ReadAllText(ThemePaletteTests.Root("Desktop/Controls/Docking/BottomDockHost.cs"));
        Assert.Contains("Workspace.Divider", bottomDock, StringComparison.Ordinal);
        Assert.Contains("Shape.OverlayDip", bottomDock, StringComparison.Ordinal);

        string readingHistory = File.ReadAllText(ThemePaletteTests.Root("Desktop/Shell/ReadingHistoryFlyout.cs"));
        Assert.Contains("Workspace.Divider", readingHistory, StringComparison.Ordinal);
    }

    private static void ApplyTheme(MainWindow window, ThemeVariant variant)
    {
        Application.Current!.RequestedThemeVariant = variant;
        window.RequestedThemeVariant = variant;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static Color ReadBrushColor(MainWindow window, string resourceKey)
    {
        Assert.True(window.TryFindResource(resourceKey, window.ActualThemeVariant, out object? resource),
            $"Missing theme resource {resourceKey} for {window.ActualThemeVariant}.");
        return Assert.IsAssignableFrom<ISolidColorBrush>(resource).Color;
    }
}
