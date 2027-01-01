using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Stats;
using MeowChan.Desktop.Updates;
using MeowChan.DesktopTests.Support;
using MeowChan.Gallery;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class FooterDisplayInteractionTests
{
    [Theory]
    [InlineData("Auto")]
    [InlineData("Always")]
    [InlineData("Off")]
    public async Task LegacyFooterFieldsStayInLocalSettingsButAreIgnoredAndExcludedFromTransfer(string placement)
    {
        using TempDirectory profile = new();
        string file = Path.Combine(profile.Path, "settings.json");
        string json = $$"""
            {
              "PreferenceDefaultsRevision": 4,
              "RecheckTimer": 120,
              "FirstRunSetupVersion": 1,
              "DownloadPath": {{JsonSerializer.Serialize(Path.Combine(profile.Path, "media"))}},
              "ShowFooterNetwork": true,
              "ShowFooterDisk": false,
              "FooterIoMode": "{{placement}}",
              "ShowFooterStatus": true,
              "FooterStatisticsDetailed": true,
              "FooterStatusMinWidth": 480,
              "FooterIconsOnly": true,
              "ShowTitleBarDisk": false
            }
            """;
        File.WriteAllText(file, json);
        var expected = new FooterDisplayPreferences(IconsOnly: true, TitleBarDisk: false);
        Config loaded = Config.LoadConfig(profile.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal(Config.CurrentPreferenceDefaultsRevision, loaded.PreferenceDefaultsRevision);
        Assert.Equal(120, loaded.RecheckTimer);
        Assert.Equal(expected, FooterDisplayPreferences.FromConfig(loaded));
        Assert.Equal(json, File.ReadAllText(file));

        SettingsImportResult imported = SettingsTransfer.TryImport(System.Text.Encoding.UTF8.GetBytes(json));
        Assert.Equal(SettingsImportError.None, imported.Error);
        Assert.Equal(expected, FooterDisplayPreferences.FromConfig(imported.Settings!));
        Assert.Equal(expected, FooterDisplayPreferences.FromConfig(SettingsTransfer.CreatePortableSnapshot(loaded)));

        await using (DesktopSessionHost host = new(profile.Path, [],
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1")))
        {
            await host.StartAsync();
            Config draft = host.Config.Clone();
            draft.ShowTitleBarDisk = true;
            await host.SaveViewPreferencesAsync(config =>
            {
                config.FooterIconsOnly = false;
                config.ShowTitleBarDownloads = false;
            });
            await host.ApplySettingsAsync(draft);
            expected = new FooterDisplayPreferences(TitleBarDownloads: false);
            Assert.Equal(expected, FooterDisplayPreferences.FromConfig(host.Config));
        }
        Assert.Equal(expected, FooterDisplayPreferences.FromConfig(Config.LoadConfig(profile.Path)));
        using JsonDocument saved = JsonDocument.Parse(File.ReadAllText(file));
        Assert.Equal(Config.CurrentPreferenceDefaultsRevision, saved.RootElement.GetProperty("PreferenceDefaultsRevision").GetInt32());
        using JsonDocument original = JsonDocument.Parse(json);
        Config portable = SettingsTransfer.CreatePortableSnapshot(loaded);
        foreach (string key in new[] { "ShowFooterNetwork", "ShowFooterDisk", "FooterIoMode", "ShowFooterStatus",
            "FooterStatisticsDetailed", "FooterStatusMinWidth" })
        {
            // Config preserves unrecognized profile fields verbatim across local saves.
            Assert.Equal(original.RootElement.GetProperty(key).GetRawText(), saved.RootElement.GetProperty(key).GetRawText());
            Assert.False(portable.UnrecognizedSettings?.ContainsKey(key) == true, key);
            Assert.False(imported.Settings!.UnrecognizedSettings?.ContainsKey(key) == true, key);
        }
    }

    [Fact]
    public void FooterGesturesToggleNavigationIconsAndPreserveChildActions() => WithWindow(async (window, session, _, _) =>
    {
        Border navigation = Find<Border>(window, "WorkspaceNavigation");
        Assert.True(navigation.Focusable);
        AssertNavigationOnly(window);
        Assert.Equal(IoStatsVisibility.None, window.IoStatsClaim);
        ClickControl(window, navigation, MouseButton.Right, FooterFreeSpace(navigation));
        PopupContentAssertions.Opened<ContextMenu>(window, navigation);
        AssertIconChoice(navigation, false);
        navigation.ContextMenu!.Close();

        Point freeNavigation = FooterFreeSpace(navigation);
        Assert.Equal(OperatingSystem.IsMacOS(), window.UseMacFooterContextClick);
        bool? previousMacOS = ContextClick.MacOSForTests;
        try
        {
            ContextClick.MacOSForTests = window.UseMacFooterContextClick = false;
            ClickControl(window, navigation, MouseButton.Left, freeNavigation, RawInputModifiers.Control);
            Assert.Null(navigation.ContextMenu);
            ContextClick.MacOSForTests = window.UseMacFooterContextClick = true;
            ClickControl(window, navigation, MouseButton.Left, freeNavigation, RawInputModifiers.Control);
            AssertIconChoice(navigation, false);
        }
        finally
        {
            ContextClick.MacOSForTests = previousMacOS;
            window.UseMacFooterContextClick = OperatingSystem.IsMacOS();
        }
        int iconPlans = window.PageNavigationPlans;
        Choose(navigation, "footer.iconsOnly");
        await BooruTestSupport.WaitAsync(() => session.Config.FooterIconsOnly && window.PageNavigationPlans > iconPlans,
            "icon-only navigation saved");
        Button media = Find<Button>(window, "MediaNavigationButton");
        ContextMenu childMenu = new() { Items = { new MenuItem { Header = "Child action" } } };
        media.ContextMenu = childMenu;
        foreach (double width in new[] { 760d, 1400d })
        {
            BooruReviewTestPlatform.Resize(window, width);
            AssertNavigationOnly(window);
            Assert.Equal(width, window.ClientSize.Width);
            ClickControl(window, media, MouseButton.Right);
            Assert.True(childMenu.IsOpen);
            Assert.Null(navigation.ContextMenu);
            childMenu.Close();
            ClickControl(window, navigation, MouseButton.Right, FooterFreeSpace(navigation));
            AssertIconChoice(navigation, true);
            navigation.ContextMenu!.Close();
        }
        media.ContextMenu = null;

        OpenWithKey(window, navigation, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        AssertIconChoice(navigation, true);
        int labelPlans = window.PageNavigationPlans;
        Choose(navigation, "footer.iconsOnly");
        await BooruTestSupport.WaitAsync(() => !session.Config.FooterIconsOnly && window.PageNavigationPlans > labelPlans,
            "labelled navigation saved");

        ClickControl(window, media, MouseButton.Right);
        Assert.Null(navigation.ContextMenu);
        Assert.Equal(MainWindow.WorkspacePage.Downloads, window.SelectedPage);
        media.ContextMenu = childMenu;
        ClickControl(window, media, MouseButton.Right);
        Assert.True(childMenu.IsOpen);
        Assert.Null(navigation.ContextMenu);
        childMenu.Close();
        media.ContextMenu = null;
        ClickControl(window, media, MouseButton.Left);
        Assert.Equal(MainWindow.WorkspacePage.Media, window.SelectedPage);

        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await BooruTestSupport.WaitAsync(() => page.Grid.ItemCount == 1 && page.CanToggleFocusMode, "saved media for focus mode");
        Assert.Single(page.ShownEntries);
        page.SetFocusMode(true, announce: false);
        Layout(window);
        Assert.False(navigation.IsVisible);
        Assert.Equal(IoStatsVisibility.None, window.IoStatsClaim);
        page.SetFocusMode(false, announce: false);
        Layout(window);
        Assert.True(navigation.IsVisible);
        Assert.Equal(IoStatsVisibility.None, window.IoStatsClaim);

        var unavailable = new GalleryEntryKey(new(new ResourceId("offline", "gallery", "1"), session.ProfileDirectory, "missing"), null, null);
        await window.OpenMediaGalleryAsync(Array.Empty<GalleryEntry>(), unavailable);
        Layout(window);
        Assert.True(Find<ContentControl>(window, "GalleryHost").IsVisible);
        Assert.Equal(IoStatsVisibility.None, window.IoStatsClaim);
        Click(window, navigation.TranslatePoint(FooterFreeSpace(navigation), window)!.Value, MouseButton.Right);
        Assert.Null(navigation.ContextMenu);
    }, seedMedia: true, titleBarStatus: false);

    [Fact]
    public void FooterMenuContainsOnlyTheLocalizedIconChoiceAndReportsSaveFailures() => WithWindow(async (window, session, _, _) =>
    {
        Border navigation = Find<Border>(window, "WorkspaceNavigation");
        foreach (string code in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
        {
            Texts.SetLanguage(code);
            Layout(window);
            Assert.Equal(code, Texts.Language);
            OpenWithKey(window, navigation, Key.Apps, PhysicalKey.ContextMenu);
            MenuItem choice = AssertIconChoice(navigation, false);
            Assert.Equal(Texts.T("settings.footer.iconsOnly"), choice.Header?.ToString());
            Assert.Equal(Texts.T("settings.footer.displays"), AutomationProperties.GetName(navigation.ContextMenu!));
            navigation.ContextMenu!.Close();
        }
        Texts.SetLanguage("en");
        session.BeforeFinalWriteIoForTests = unit =>
        {
            if (unit == "view") throw new IOException("Footer preference fixture");
        };
        try
        {
            ClickControl(window, navigation, MouseButton.Right, FooterFreeSpace(navigation));
            Choose(navigation, "footer.iconsOnly");
            Control banner = Find<Control>(window, "ShellActionErrorBanner");
            await BooruTestSupport.WaitAsync(() => banner.IsVisible, "footer preference error banner");
            Assert.False(session.Config.FooterIconsOnly);
        }
        finally { session.BeforeFinalWriteIoForTests = null; }
    });

    [Fact]
    public void MovingStatusDoesNotReorderTheVisibleMoreMenu() => WithWindow(async (window, session, _, _) =>
    {
        await window.SetFooterPageVisibleAsync("booru", true);
        await window.SetFooterPageVisibleAsync("archive", false);
        var more = Find<WorkspaceNavigationTab>(window, "ToolsNavigationButton");
        var menu = Assert.IsType<MenuFlyout>(more.Flyout);
        string[] initial = Visible();
        Assert.Equal(new[] { "nav.archive", "nav.tagging", "nav.rules", "nav.sources", "nav.status" },
            initial.Where(id => id != "nav.booru"));
        var before = window.FooterLayout;
        session.Config.FooterPages = before.Move("navigation.status", -1).ToStored();
        await window.SetFooterPageVisibleAsync("media", false);
        await window.SetFooterPageVisibleAsync("media", true);
        Assert.NotEqual(before.Order.ToArray(), window.FooterLayout.Order.ToArray());
        Assert.Equal(initial, Visible());

        string[] Visible()
        {
            Layout(window);
            menu.ShowAt(more);
            Layout(window);
            Assert.True(menu.IsOpen);
            string[] ids = menu.Items.OfType<MenuItem>().Where(item => item.IsVisible)
                .Select(item => Assert.IsType<string>(item.Tag)).ToArray();
            menu.Hide();
            return ids;
        }
    }, workspaceMode: "Barebones");

    public static IEnumerable<object[]> FooterLayouts()
    {
        foreach (string workspaceMode in new[] { "Advanced", "Simple", "Barebones" })
        foreach (string language in Texts.BundledPackCodes().Concat(new[] { "en", "de" }))
            yield return [workspaceMode, language];
    }

    [Theory]
    [MemberData(nameof(FooterLayouts))]
    public void FooterTabsFitTheirContentAndKeepEqualGapsWhenThePageChanges(string workspaceMode, string language) =>
        WithWindow(async (window, _, _, _) =>
        {
            // Exercise the same strip both with the default order and with an active page represented by More.
            Border footer = Find<Border>(window, "WorkspaceNavigation");
            Border title = Find<Border>(window, "WorkspaceTitleBarFrame");
            WorkspaceNavigationTabs buttons = Find<WorkspaceNavigationTabs>(window, "WorkspaceNavigationButtons");
            ComboBox modes = Find<ComboBox>(window, "WorkspaceModeComboBox");
            WorkspaceNavigationTab downloads = Find<WorkspaceNavigationTab>(window, "DownloadsNavigationButton");
            WorkspaceNavigationTab settings = Find<WorkspaceNavigationTab>(window, "SettingsNavigationButton");
            WorkspaceNavigationTab more = Find<WorkspaceNavigationTab>(window, "ToolsNavigationButton");
            Texts.SetLanguage(language);
            Assert.Equal(language, Texts.Language);
            bool checkPageSwitch = language is "en" or "de" or "ru" or "ja";
            foreach (bool hideArchive in new[] { false, true })
            {
                if (hideArchive && !checkPageSwitch) continue;
                if (hideArchive) await window.SetFooterPageVisibleAsync("archive", false);
                foreach (double width in new[] { 1920, 1380, 960, 900 })
                {
                    BooruReviewTestPlatform.Resize(window, width);
                    Layout(window);
                    Assert.Equal(width, window.ClientSize.Width);
                    Assert.Equal(40d, footer.Bounds.Height);
                    Assert.Equal(40d, title.Bounds.Height);
                    Assert.Equal(default, title.BorderThickness);
                    Assert.Equal(default, footer.BorderThickness);
                    Assert.Equal(4d, buttons.Spacing);
                    Rect mode = BoundsIn(modes, footer);
                    var selection = Assert.Single(modes.GetVisualDescendants().OfType<ContentPresenter>(),
                        part => part.Name == "ContentPresenter" && ReferenceEquals(part.TemplatedParent, modes));
                    string modeLabel = Texts.T("mode." + workspaceMode.ToLowerInvariant());
                    Assert.Equal(Texts.T("shell.mode") + " · " + modeLabel, ToolTip.GetTip(modes));
                    if (width < 1100)
                    {
                        Assert.Equal(40d, mode.Width);
                        Border icon = Assert.IsType<Border>(selection.Child);
                        Assert.True(icon.IsEffectivelyVisible);
                        Assert.Equal("columns", MenuIcons.KeyOf(icon));
                        Assert.NotNull(Assert.IsType<ImageBrush>(icon.OpacityMask).Source);
                        Assert.True(icon.Bounds.Width > 0 && icon.Bounds.Height > 0);
                        Rect glyph = BoundsIn(icon, footer);
                        Assert.True(mode.Contains(glyph));
                        Assert.InRange(glyph.Center.X, mode.Center.X - 1, mode.Center.X + 1);
                        Assert.False(Assert.Single(modes.GetVisualDescendants().OfType<IconGlyph>(),
                            part => part.Name == "DropDownGlyph").IsEffectivelyVisible);
                    }
                    else
                    {
                        Assert.True(mode.Width >= 140);
                        StackPanel face = Assert.IsType<StackPanel>(selection.Child);
                        Assert.Equal(2, face.Children.Count);
                        Border icon = Assert.IsType<Border>(face.Children[0]);
                        Assert.True(icon.IsEffectivelyVisible);
                        Assert.Equal("columns", MenuIcons.KeyOf(icon));
                        Assert.NotNull(Assert.IsType<ImageBrush>(icon.OpacityMask).Source);
                        Assert.True(icon.Bounds.Width > 0 && icon.Bounds.Height > 0);
                        Assert.True(mode.Contains(BoundsIn(icon, footer)));
                        TextBlock label = Assert.IsType<TextBlock>(face.Children[1]);
                        Assert.True(BoundsIn(icon, footer).Right < BoundsIn(label, footer).Left);
                        Assert.Equal(modeLabel, label.Text);
                        Assert.Equal(TextTrimming.None, label.TextTrimming);
                        Assert.True(mode.Contains(BoundsIn(label, footer)));
                        Assert.InRange(label.TextLayout.Width, 1, label.Bounds.Width + 1);
                    }
                    double modeRight = footer.Bounds.Width - footer.Padding.Right;
                    Assert.InRange(mode.Right, modeRight - 1, modeRight + 1);

                    WorkspaceNavigationTab[] visible = buttons.Children.Where(child => child.IsVisible)
                        .Select(child => Assert.IsType<WorkspaceNavigationTab>(child)).ToArray();
                    Assert.Contains(downloads, visible);
                    Assert.Contains(settings, visible);
                    if (hideArchive) Assert.Contains(more, visible);
                    double inset = downloads.Padding.Left;
                    Assert.InRange(inset, 8, 16);
                    if (width == 1920)
                    {
                        Assert.Equal(16d, inset);
                        foreach (WorkspaceNavigationTab tab in visible)
                        {
                            IconLabel face = Assert.IsType<IconLabel>(tab.Content);
                            double widthWithLabel = face.WidthForLabel(true) + 2 * inset;
                            Assert.InRange(tab.Bounds.Width, widthWithLabel - 1, widthWithLabel + 1);
                        }
                    }
                    var before = MeasureFooterContent(visible, footer, inset, labelsRequired: width == 1920);
                    Rect first = before[0].Button, last = before[^1].Button;
                    double gap = before[1].Start - before[0].End;
                    Assert.InRange(gap, 2 * inset + buttons.Spacing - 1, 2 * inset + buttons.Spacing + 1);
                    for (int index = 1; index < before.Length; index++)
                        Assert.InRange(before[index].Start - before[index - 1].End, gap - 1, gap + 1);
                    double rightEdge = mode.Left - ((Grid)buttons.Parent!).ColumnSpacing;
                    Assert.InRange(last.Right, 0, rightEdge + 1);
                    double halfWidth = (last.Right - first.Left) / 2;
                    double center = Math.Min(footer.Bounds.Width / 2, rightEdge - halfWidth);
                    Assert.InRange(first.Left + halfWidth, center - 1, center + 1);

                    if (checkPageSwitch)
                    {
                        MenuFlyout flyout = Assert.IsType<MenuFlyout>(more.Flyout);
                        if (hideArchive)
                        {
                            MenuItem archive = Assert.Single(flyout.Items.OfType<MenuItem>(), item => Equals(item.Tag, "nav.archive"));
                            Assert.True(archive.IsVisible);
                            archive.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                        }
                        else settings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Layout(window);
                        Assert.Equal(hideArchive ? MainWindow.WorkspacePage.Archive : MainWindow.WorkspacePage.Settings, window.SelectedPage);
                        Assert.Equal(visible, buttons.Children.OfType<WorkspaceNavigationTab>().Where(button => button.IsVisible));
                        WorkspaceNavigationTab active = Assert.Single(visible, button => button.IsSelected);
                        Assert.Same(hideArchive ? more : settings, active);
                        ContentPresenter face = Assert.IsAssignableFrom<ContentPresenter>(active.Presenter);
                        Assert.Equal(new Thickness(0, 0, 0, 2), face.BorderThickness);
                        Assert.Equal(active.Bounds.Width, face.Bounds.Width);
                        Assert.Equal(before, MeasureFooterContent(visible, footer, inset, labelsRequired: width == 1920));
                        downloads.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Layout(window);
                        Assert.Equal(MainWindow.WorkspacePage.Downloads, window.SelectedPage);
                    }
                }
            }
        }, workspaceMode: workspaceMode);

    private static (Rect Button, double Start, double End, FontWeight Weight)[] MeasureFooterContent(
        IEnumerable<WorkspaceNavigationTab> tabs, Border footer, double inset, bool labelsRequired) => tabs.Select(button =>
        {
            Rect box = BoundsIn(button, footer);
            Assert.Equal(40d, box.Height);
            Assert.Equal(new Thickness(inset, 0), button.Padding);
            IconLabel face = Assert.IsType<IconLabel>(button.Content);
            Rect icon = BoundsIn(face.IconSlot, footer);
            Assert.InRange(icon.Left - box.Left, inset - 1, inset + 1);
            double end = icon.Right;
            TextBlock label = face.Label;
            if (face.ShowLabel)
            {
                Assert.Equal(TextTrimming.None, label.TextTrimming);
                Assert.All(label.TextLayout.TextLines, line => Assert.False(line.HasCollapsed));
                Rect text = BoundsIn(label, footer);
                Assert.InRange(label.TextLayout.Width, text.Width - 1, text.Width + 1);
                end = text.Right;
            }
            else
            {
                Assert.False(labelsRequired);
                Assert.Equal(0d, label.Opacity);
                Assert.False(string.IsNullOrWhiteSpace(Assert.IsType<string>(ToolTip.GetTip(button))));
            }
            Assert.InRange(box.Right - end, inset - 1, inset + 1);
            return (box, icon.Left, end, label.FontWeight);
        }).ToArray();

    [Fact]
    public void AtNarrowWidthsLiveRatesStayInTheTitleBarTooltipAndOpenStatistics() => WithWindow(async (window, session, source, clock) =>
    {
        Button header = Find<Button>(window, "TransferSpeed");
        Grid rates = Find<Grid>(window, "TransferLayoutGrid");
        Control icon = Find<Control>(window, "TransferCompactIcon");

        BooruReviewTestPlatform.Resize(window, 1920);
        Assert.True(rates.IsEffectivelyVisible);
        Assert.False(icon.IsEffectivelyVisible);
        AssertNavigationOnly(window);

        Find<StackPanel>(window, "ContinueReadingGroup").IsVisible = true;
        // The extra reading controls raise the breakpoint for full rates.
        double compactWidth = MainWindow.HeaderMonitorMinimumWidth;
        BooruReviewTestPlatform.Resize(window, compactWidth);
        Assert.Equal(compactWidth, window.ClientSize.Width);
        Assert.True(header.IsEffectivelyVisible && icon.IsEffectivelyVisible);
        Assert.False(rates.IsEffectivelyVisible);
        AssertNavigationOnly(window);
        Assert.Equal(IoStatsVisibility.Window, window.IoStatsClaim);
        source.Add("fixture", net: 2 * 1024 * 1024, diskRead: 4 * 1024 * 1024);
        clock.Advance(TimeSpan.FromSeconds(1));
        await BooruTestSupport.WaitAsync(() => ToolTip.GetTip(header) is string tooltip
            && tooltip.Contains("2 MiB/s", StringComparison.Ordinal) && tooltip.Contains("4 MiB/s", StringComparison.Ordinal),
            "both live rates in the compact title bar tooltip");
        Assert.Equal(ToolTip.GetTip(header), AutomationProperties.GetName(header));

        Click(window, BoundsIn(header, window).Center, MouseButton.Left);
        Assert.Equal(MainWindow.WorkspacePage.Status, window.SelectedPage);
        Assert.Equal(StatusSegment.Statistics, window.StatusSegmentSelected);
        Assert.Equal(IoStatsVisibility.Window, window.IoStatsClaim);
        BooruReviewTestPlatform.Resize(window, 1920);
        Assert.True(rates.IsEffectivelyVisible);
        Assert.False(icon.IsEffectivelyVisible);

        Find<Button>(window, "SettingsNavigationButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        SettingsEditor editor = window.SettingsEditor;
        Assert.All(new[] { "FooterIoInput", "ShowFooterNetworkInput", "ShowFooterDiskInput", "FooterStatisticsInput", "FooterStatusMinWidthInput" },
            name => Assert.Null(editor.FindControl<Control>(name)));
        Button save = Find<Button>(editor, "SaveSettingsButton");
        await BooruTestSupport.WaitAsync(() => editor.IsEditable && save.IsEffectivelyVisible,
            "the mounted settings draft to be editable");
        editor.StatsHeaderMonitorShown = false;
        await BooruTestSupport.WaitAsync(() => editor.CanCommit && save.IsEffectivelyEnabled,
            "the changed header monitor draft to be ready to save");
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await BooruTestSupport.WaitAsync(() => !editor.IsBusy && session.Config.StatsHeaderGraph == IoStatsDisplay.HeaderGraphOff,
            "title bar I/O turned off");
        Assert.False(header.IsEffectivelyVisible);
        Assert.Equal(IoStatsVisibility.None, window.IoStatsClaim);
        Assert.True(window.ShowStatus(StatusSegment.Statistics));
        Assert.Equal(IoStatsVisibility.Window, window.IoStatsClaim);
        AssertNavigationOnly(window);
    }, headerGraph: IoStatsDisplay.HeaderGraphText);

    [Theory]
    [InlineData(IoStatsDisplay.HeaderGraphNetworkAndDisk)]
    [InlineData(IoStatsDisplay.HeaderGraphSideBySide)]
    public void LiveRatesKeepBothGraphsAndCountersAtTheSamePixels(string headerGraph) => WithWindow((window, _, source, clock) =>
    {
        window.SetRenderScaling(2);
        BooruReviewTestPlatform.Resize(window, 1920);
        StackPanel monitor = Find<StackPanel>(window, "TitleBarMonitor");
        StackPanel status = Find<StackPanel>(window, "TitleBarStatus");
        IoGraph[] graphs = [Find<IoGraph>(window, "TransferSpeedGraph"), Find<IoGraph>(window, "TransferDiskGraph")];
        TextBlock[] labels = [Find<TextBlock>(window, "TransferSpeedLabel"), Find<TextBlock>(window, "TransferUploadLabel"),
            Find<TextBlock>(window, "TransferDiskReadLabel"), Find<TextBlock>(window, "TransferDiskLabel")];
        Control[] parts = [monitor, status, .. graphs, .. labels];
        Assert.All(parts, part => Assert.True(part.IsEffectivelyVisible, part.Name));
        monitor.Background = Brushes.Black;
        foreach (IoGraph graph in graphs)
        {
            // Compare the rendered grid lines while the sampled curves change shape underneath.
            graph.GuideStroke = Brushes.White;
            graph.Stroke = graph.SecondaryStroke = graph.Fill = Brushes.Transparent;
        }

        const long MiB = 1024 * 1024;
        (long Bytes, string Text)[] samples =
        [
            (0, "0 B/s"), ((long)(3.93 * 1024), "3.93 KiB/s"), ((long)(3.93 * MiB), "3.93 MiB/s"),
            (4 * MiB, "4.00 MiB/s"), (999 * MiB, "999.00 MiB/s"), ((long)(999.99 * MiB), "999.99 MiB/s"), (0, "0 B/s")
        ];
        PixelRect[]? referenceBounds = null;
        Rect[]? referenceInk = null;
        foreach (var sample in samples)
        {
            source.Add("fixture", net: sample.Bytes, netUp: sample.Bytes, diskRead: sample.Bytes, diskWritten: sample.Bytes);
            clock.Advance(TimeSpan.FromSeconds(1));
            ContextGestures.Settle(window);
            Assert.All(labels, label => Assert.Equal(sample.Text, label.Text));

            double scale = window.RenderScaling;
            PixelRect[] bounds = parts.Select(part => PixelRect.FromRect(BoundsIn(part, window), scale)).ToArray();
            using WriteableBitmap frame = Assert.IsType<WriteableBitmap>(window.CaptureRenderedFrame());
            Rect[] ink = graphs.Select(graph => IconInkProbe.Measure(frame, BoundsIn(graph, window), scale).Bounds).ToArray();
            referenceBounds ??= bounds;
            referenceInk ??= ink;
            Assert.Equal(referenceBounds, bounds);
            Assert.Equal(referenceInk, ink);
        }
        return Task.CompletedTask;
    }, headerGraph: headerGraph);

    [Fact]
    public void LiveDiskReadsKeepTheirReservedColumnsAcrossHeaderResizes() => WithWindow((window, _, source, clock) =>
    {
        TextBlock read = Find<TextBlock>(window, "TransferDiskReadLabel");
        TextBlock write = Find<TextBlock>(window, "TransferDiskLabel");
        using DockLayoutCycleProbe cycles = new();
        long bytes = 0;
        foreach (int width in new[] { 950, 1260, 1280, 1600, 1920, 1260 })
        {
            // Deliver the next rate and resize together, including switches
            // between the four-column row and the two-column block.
            bytes = bytes == 0 ? 999L * 1024 * 1024 : 0;
            source.Add("fixture", diskRead: bytes);
            clock.Advance(TimeSpan.FromSeconds(1));
            BooruReviewTestPlatform.Resize(window, width);
            ContextGestures.Settle(window);
            Assert.True(read.IsEffectivelyVisible && write.IsEffectivelyVisible);
            Assert.Equal(bytes == 0 ? "0 B/s" : "999.00 MiB/s", read.Text);
            Assert.Equal("0 B/s", write.Text);
            Assert.Equal(read.Width, read.Bounds.Width);
            Assert.Equal(read.Width, write.Bounds.Width);
            Assert.Equal(read.LineHeight, read.Height);
            Assert.Equal(write.LineHeight, write.Height);
            Assert.True(read.IsMeasureValid && read.IsArrangeValid && write.IsMeasureValid && write.IsArrangeValid);
            Assert.Equal(new Size(read.Width, read.Height),
                Avalonia.Layout.LayoutInformation.GetPreviousMeasureConstraint(read));
            cycles.AssertNoCycles($"Live disk rates at {width} DIP");
            foreach (string name in new[] { "TransferSpeedText", "TransferDiskText" })
            {
                var tracks = Find<Grid>(window, name).ColumnDefinitions;
                Assert.All(tracks, track => Assert.True(track.Width.GridUnitType == GridUnitType.Pixel && track.Width.Value > 0));
                var columns = tracks.Where(c => c.SharedSizeGroup == "HeaderIoRate").ToArray();
                Assert.Equal(width < IoStatsDisplay.HeaderBlocksMinimumWidth ? 2 : 1, columns.Length);
                Assert.All(columns, column => Assert.Equal(new GridLength(read.Width), column.Width));
            }
        }
        return Task.CompletedTask;
    }, headerGraph: IoStatsDisplay.HeaderGraphAuto, workspaceMode: "Simple");

    [Fact]
    public void TheTitleBarSwitchUsesTheSettingsDraftWithoutAddingAFooterFallback() => WithWindow(async (window, session, _, _) =>
    {
        StackPanel status = Find<StackPanel>(window, "TitleBarStatus");
        Assert.True(status.IsEffectivelyVisible);
        Find<Button>(window, "SettingsNavigationButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        SettingsEditor editor = window.SettingsEditor;
        ToggleSwitch input = Find<ToggleSwitch>(editor, "ShowTitleBarStatusInput");
        Assert.True(input.IsChecked == true);
        Assert.Equal(Texts.T("settings.titleBar.status"), AutomationProperties.GetName(input));

        input.IsChecked = false;
        Assert.True(editor.HasUnsavedChanges);
        Assert.True(session.Config.ShowTitleBarStatus);
        Assert.True(status.IsEffectivelyVisible);
        editor.CancelChanges();
        Assert.True(input.IsChecked == true);

        input.IsChecked = false;
        Find<Button>(editor, "SaveSettingsButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await BooruTestSupport.WaitAsync(() => !session.Config.ShowTitleBarStatus && !status.IsEffectivelyVisible
            && !editor.IsBusy, "title bar status setting saved");
        Assert.False(Config.LoadConfig(session.ProfileDirectory).ShowTitleBarStatus);
        AssertNavigationOnly(window);
    });

    [Fact]
    public void TheGraphCanStayVisibleWithBothRatePairsOff()
    {
        Config config = new() { ShowTitleBarNetwork = false, ShowTitleBarDisk = false };
        var layout = MainWindow.ResolveTitleBarLayout(config, 1600);
        Assert.False(layout.Hidden || layout.NetValue || layout.DiskValue);
        Assert.True(layout.NetGraph && layout.DiskGraph);
        Assert.Equal(HeaderMonitorFit.ButtonPadding + 2 * HeaderMonitorFit.BlockGraphWidth + HeaderMonitorFit.BlockGap,
            HeaderMonitorFit.Width(layout, 0, 0, 0, 0, 0));
        config.ShowTitleBarGraph = false;
        Assert.True(MainWindow.ResolveTitleBarLayout(config, 1600).Hidden);
    }

    [Fact]
    public void TheTitleBarMenuAndAppearanceShareFiveIndependentSwitches() => WithWindow(async (window, session, _, _) =>
    {
        BooruReviewTestPlatform.Resize(window, 1700);
        Layout(window);
        Button downloads = Find<Button>(window, "TitleBarActiveDownloads");
        Button problems = Find<Button>(window, "TitleBarProblems");
        StackPanel monitor = Find<StackPanel>(window, "TitleBarMonitor");
        ClickControl(window, downloads, MouseButton.Right);
        Assert.True(monitor.ContextMenu?.IsOpen);
        MenuItem[] switches = monitor.ContextMenu!.Items.OfType<MenuItem>()
            .Where(item => item.ToggleType == MenuItemToggleType.CheckBox).ToArray();
        Assert.Equal(new[] { "Graph", "Network rates", "Disk rates", "Active downloads", "Problems" }, switches.Select(item => item.Header as string));
        Assert.All(switches, item => Assert.True(item.IsChecked));
        Choose(monitor, "header.io.show.downloads");
        await BooruTestSupport.WaitAsync(() => !session.Config.ShowTitleBarDownloads && !downloads.IsVisible,
            "downloads hidden from the title bar menu");
        ContextGestures.Settle(window);
        Assert.True(problems.IsEffectivelyVisible && Find<Button>(window, "TransferSpeed").IsEffectivelyVisible);

        Find<Button>(window, "SettingsNavigationButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        SettingsEditor editor = window.SettingsEditor;
        ToggleSwitch downloadsInput = Find<ToggleSwitch>(editor, "ShowTitleBarDownloadsInput");
        Assert.False(downloadsInput.IsChecked);
        downloadsInput.IsChecked = true;
        Find<ToggleSwitch>(editor, "ShowTitleBarGraphInput").IsChecked = false;
        Find<ToggleSwitch>(editor, "ShowTitleBarDiskInput").IsChecked = false;
        Find<Button>(editor, "SaveSettingsButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await BooruTestSupport.WaitAsync(() => !editor.IsBusy && downloads.IsVisible
            && !Find<Control>(window, "TransferSpeedGraph").IsVisible && !Find<Control>(window, "TransferDiskText").IsVisible,
            "title bar switches saved in Appearance");
        ContextGestures.Settle(window);
        Assert.True(Find<Control>(window, "TransferSpeedText").IsEffectivelyVisible);
        Config persisted = Config.LoadConfig(session.ProfileDirectory);
        Assert.False(persisted.ShowTitleBarGraph || persisted.ShowTitleBarDisk);
        Assert.True(persisted.ShowTitleBarDownloads && persisted.ShowTitleBarNetwork && persisted.ShowTitleBarProblems);
        ClickControl(window, problems, MouseButton.Right);
        Assert.True(monitor.ContextMenu?.IsOpen);
        Assert.Equal(new[] { false, true, false, true, true }, monitor.ContextMenu!.Items.OfType<MenuItem>()
            .Where(item => item.ToggleType == MenuItemToggleType.CheckBox).Select(item => item.IsChecked));
        window.HeaderIoMenuHost!.Close();
    }, headerGraph: IoStatsDisplay.HeaderGraphNetworkAndDisk);

    [Fact]
    public void OnlyTheFooterIconPreferenceReplansNavigation() => WithWindow((window, session, _, _) =>
    {
        int initial = window.PageNavigationPlans;
        session.Config.ShowTitleBarProblems = false;
        window.ApplyFooterDisplayPreferences();
        Assert.Equal(initial, window.PageNavigationPlans);
        session.Config.FooterIconsOnly = true;
        window.ApplyFooterDisplayPreferences();
        Assert.Equal(initial + 1, window.PageNavigationPlans);
        window.ApplyFooterDisplayPreferences();
        Assert.Equal(initial + 1, window.PageNavigationPlans);
        AssertNavigationOnly(window);
        return Task.CompletedTask;
    });

    private static void WithWindow(Func<MainWindow, DesktopSessionHost, IoFakeSource, IoManualClock, Task> test, bool seedMedia = false,
        string headerGraph = IoStatsDisplay.HeaderGraphOff, bool titleBarStatus = true, string workspaceMode = "Advanced") =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            new Config
            {
                DownloadPath = Path.Combine(profile.Path, "media"), Language = "en", WorkspaceMode = workspaceMode, ShrinkWindowForBarebones = false,
                FirstRunSetupVersion = 1, WindowWidth = 1400, WindowHeight = 740, Animations = "Off",
                StatsHeaderGraph = headerGraph, StatsTrayTooltip = false, StatsTrayMenu = false,
                ShowTitleBarStatus = titleBarStatus,
                StatsSampleIntervalMs = 1000, ShowErrorNotifications = false,
                ShortcutBindings = new ShortcutBindingsSection().Set("menu.context-open", [ShortcutGesture.Parse("Alt+F10")])
            }.SaveConfig(profile.Path);
            try { BooruComponentDispatcher.Wait(Exercise()); }
            finally { Texts.Initialize(); Texts.SetLanguage("en"); }

            async Task Exercise()
            {
                // Media focus requires the header, which the empty library hides.
                using var media = seedMedia ? await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false) : null;
                if (media is not null)
                    await RateAndTagWindowFixture.SeedAsync(profile.Path, RateAndTagWindowFixture.View(media));

                IoManualClock clock = new(DateTimeOffset.UnixEpoch);
                IoFakeSource source = new();
                using IoStatsHub hub = new(source, clock);
                await using DesktopSessionHost session = new(profile.Path, [],
                    updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"), ioStats: hub);
                await using MainWindow window = new(session) { Classes = { MotionPolicy.OffClass } };
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await window.StartupTimingRestoreTask;
                Assert.True(session.State == DesktopSessionState.Ready, session.StartupError);
                Layout(window);
                await test(window, session, source, clock);
            }
        });

    private static void OpenWithKey(Window window, Control anchor, Key key, PhysicalKey physicalKey,
        RawInputModifiers modifiers = RawInputModifiers.None)
    {
        Assert.True(anchor.Focus(NavigationMethod.Tab));
        window.KeyPress(key, modifiers, physicalKey, null);
        window.KeyRelease(key, modifiers, physicalKey, null);
        Layout(window);
        Assert.True(anchor.ContextMenu?.IsOpen);
    }

    private static MenuItem AssertIconChoice(Control anchor, bool selected)
    {
        Assert.True(anchor.ContextMenu?.IsOpen);
        MenuItem item = Assert.Single(anchor.ContextMenu!.Items.OfType<MenuItem>());
        Assert.Equal("footer.iconsOnly", item.Tag);
        Assert.Equal(MenuItemToggleType.CheckBox, item.ToggleType);
        Assert.Equal(selected, item.IsChecked);
        MenuIconAudit.Verify("footer-displays", new[] { item });
        return item;
    }

    private static void AssertNavigationOnly(MainWindow window)
    {
        Layout(window);
        Grid band = Find<Grid>(window, "WorkspaceBandGrid");
        Assert.Equal(2, band.ColumnDefinitions.Count);
        Assert.Collection(band.Children,
            child => Assert.Same(Find<WorkspaceNavigationTabs>(window, "WorkspaceNavigationButtons"), child),
            child => Assert.Same(Find<ComboBox>(window, "WorkspaceModeComboBox"), child));
        Control tabs = band.Children[0], mode = band.Children[1];
        Assert.Equal(0, Grid.GetColumn(tabs));
        Assert.Equal(1, Grid.GetColumn(mode));
        Assert.True(BoundsIn(tabs, band).Right <= BoundsIn(mode, band).Left);
    }

    private static void Choose(Control anchor, string id)
    {
        MenuItem item = Assert.Single(anchor.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Tag, id));
        TopLevel top = TopLevel.GetTopLevel(item)!;
        Click(top, BoundsIn(item, top).Center, MouseButton.Left);
    }

    private static Point FooterFreeSpace(Border navigation) => new(6, navigation.Bounds.Height / 2);

    private static Rect BoundsIn(Control control, Visual root) =>
        new(control.TranslatePoint(default, root)!.Value, control.Bounds.Size);

    private static T Find<T>(Control parent, string name) where T : Control => parent.FindControl<T>(name)!;

    private static void ClickControl(Window window, Control target, MouseButton button, Point? local = null,
        RawInputModifiers modifiers = RawInputModifiers.None)
    {
        ContextGestures.Settle(window);
        // The layout pass updates managed bounds before the compositor publishes its hit-test scene.
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        ContextGestures.Settle(window);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Assert.True(target.IsEffectivelyVisible && target.IsArrangeValid && target.Bounds.Width > 0 && target.Bounds.Height > 0,
            $"Target {target.Name ?? target.GetType().Name} is not arranged and visible.");
        Point point = Assert.IsType<Point>(target.TranslatePoint(local ?? new Rect(target.Bounds.Size).Center, window));
        Assert.True(new Rect(window.ClientSize).Contains(point), $"Click at {point} is outside the window.");
        AssertReceiver(window.InputHitTest(point) as Visual, "hit test");

        Visual? pressed = null;
        void Observe(object? _, PointerPressedEventArgs e) => pressed = e.Source as Visual;
        window.AddHandler(InputElement.PointerPressedEvent, Observe, RoutingStrategies.Tunnel, handledEventsToo: true);
        try { Click(window, point, button, modifiers); }
        finally { window.RemoveHandler(InputElement.PointerPressedEvent, Observe); }
        AssertReceiver(pressed, "pointer press");

        void AssertReceiver(Visual? source, string stage)
        {
            Visual[] path = source?.GetSelfAndVisualAncestors().ToArray() ?? [];
            Visual? receiver = path.FirstOrDefault(visual => visual == target || visual is Button or ComboBox);
            Assert.True(receiver == target,
                $"{stage} at {point}, width {window.ClientSize.Width}, expected {target.Name}, path {string.Join(" > ", path.Select(visual => visual.Name ?? visual.GetType().Name))}.");
        }
    }

    private static void Click(TopLevel top, Point point, MouseButton button, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        top.MouseDown(point, button, modifiers);
        top.MouseUp(point, button, modifiers);
        Layout(top);
    }

    private static void Layout(TopLevel top)
    {
        Dispatcher.UIThread.RunJobs();
        top.UpdateLayout();
    }
}
