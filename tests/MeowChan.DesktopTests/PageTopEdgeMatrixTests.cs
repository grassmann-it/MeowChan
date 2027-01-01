using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Plugins;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Tests.Shared;
using SkiaSharp;

namespace MeowChan.DesktopTests;

[Collection("Gallery viewer construction")]
public sealed class PageTopEdgeMatrixTests(PageTopEdgeMatrixTests.Measurements report)
    : IClassFixture<PageTopEdgeMatrixTests.Measurements>
{
    private static readonly MediaSidebarPlacement[] DockEdges =
        [MediaSidebarPlacement.Left, MediaSidebarPlacement.FixedRight, MediaSidebarPlacement.Top, MediaSidebarPlacement.Bottom];
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    // Keep the optional report in the original order even if xUnit runs the cases out of order.
    public sealed class Measurements : IDisposable
    {
        private readonly Dictionary<(string Language, int Width), List<string>> _rows = [];

        internal List<string> For(string language, int width) => _rows[(language, width)] = [];

        public void Dispose()
        {
            if (Environment.GetEnvironmentVariable("MEOWCHAN_PAGE_TOP_EDGE_MEASUREMENTS") is not { Length: > 0 } path) return;
            var rows = _rows.OrderByDescending(pair => pair.Key.Language, StringComparer.Ordinal)
                .ThenByDescending(pair => pair.Key.Width).SelectMany(pair => pair.Value);
            File.WriteAllLines(path, rows.Prepend("Sprache|Breite|Seite|Zustand|Spalte|Oberkante 1|Mitte 1|Oberkante 2|Mitte 2"));
        }
    }

    [Theory]
    [InlineData("en", 1920)]
    [InlineData("en", 1380)]
    [InlineData("en", 960)]
    [InlineData("de", 1920)]
    [InlineData("de", 1380)]
    [InlineData("de", 960)]
    public async Task WorkspaceRowsFollowThePageGrid(string language, int width)
    {
        using ReaderArchiveTestFixture reader = new();
        ArchivedThreadView thread = await reader.CaptureAsync(new("offline", "reader", "1"), "Fixture",
            [new("1", 0, PostFieldPresence.All)]);
        List<string> measurements = report.For(language, width);
        List<string> failures = [];
        string scope = $"{language}/{width}";
        try
        {
            DownloadWindowFixture.Run(fixture =>
            {
                MainWindow window = fixture.Window;
                window.PlatformImpl!.Resize(new Size(width, 900), WindowResizeReason.User);
                fixture.Layout();
                Assert.Equal(width, window.Bounds.Width, 0);
                MeasureWorkspace(fixture, thread, (page, state, columns, expectedTop, gap) =>
                {
                    string context = $"{scope}/{page}/{state}";
                    try
                    {
                        Control title = fixture.Find<Control>("WorkspaceTitleBarHost");
                        TopLevel root = TopLevel.GetTopLevel(columns[0].First)!;
                        if (root != window) title = Find<WindowChromeBar>(root);
                        double origin = Top(title, root) + title.Bounds.Height;
                        List<(double Top, double Center, double? Second)> rows = [];
                        foreach (Column column in columns)
                        {
                            if (!column.First.IsEffectivelyVisible || column.First.Bounds.Height <= 0)
                                throw new InvalidOperationException($"Zeile fehlt: {column.First.Name ?? column.Name}");
                            double top = Top(column.First, root) - origin;
                            double height = column.FirstTrack && column.First is Grid grid
                                ? grid.RowDefinitions[0].ActualHeight : column.First.Bounds.Height;
                            double center = top + height / 2;
                            double? secondTop = column.Second is { IsEffectivelyVisible: true, Bounds.Height: > 0 } secondRow
                                ? Top(secondRow, root) - origin : null;
                            double? second = secondTop + column.Second?.Bounds.Height / 2;
                            measurements.Add($"{language}|{width}|{page}|{state}|{column.Name}|{Dip(top)}|{Dip(center)}|{Dip(secondTop)}|{Dip(second)}");
                            rows.Add((top, center, second));
                        }

                        if (gap is { } pair)
                        {
                            double clearance = Top(pair.Lower, root) - Top(pair.Upper, root) - pair.Upper.Bounds.Height;
                            measurements.Add($"{language}|{width}|{page}|{state}|{pair.Name}|{Dip(clearance)}|–|–|–");
                            Near(pair.Expected, clearance, context + "/" + pair.Name, failures);
                        }
                        if (expectedTop is double topInset)
                        {
                            Near(topInset, rows[0].Top, context + "/Oberkante", failures);
                            Near(topInset + WorkspacePageGrid.RowHeight / 2, rows[0].Center, context + "/Mitte 1", failures);
                        }
                        if (page is "Media" or "Archiv" or "Großer Reader" && rows[0].Second is double secondCenter)
                            Near(rows[0].Top + WorkspacePageGrid.RowHeight * 1.5 + WorkspacePageGrid.Gap,
                                secondCenter, context + "/Raster Mitte 2", failures);
                        foreach (var (column, row) in columns.Skip(1).Zip(rows.Skip(1)))
                        {
                            Near(rows[0].Top + column.FirstOffset, row.Top, context + "/Oberkanten", failures);
                            // The wide overlay combines title and metadata into one 40 DIP track.
                            double centerOffset = column.First is MediaCompactHeader header && header.Bounds.Width >= 504
                                && page == "Media" ? (40 - WorkspacePageGrid.RowHeight) / 2 : 0;
                            Near(rows[0].Center + column.FirstOffset + centerOffset, row.Center, context + "/Mitte 1", failures);
                            if (rows[0].Second is double firstSecond && row.Second is double second)
                                Near(firstSecond + column.SecondOffset, second, context + "/Mitte 2", failures);
                        }
                    }
                    catch (Exception exception)
                    {
                        failures.Add($"{context}: {exception.Message}");
                    }
                }, failures, scope);
                return Task.CompletedTask;
            }, language: language, timeout: TimeSpan.FromSeconds(60));
        }
        catch (Exception exception)
        {
            failures.Add($"{scope}/Fenster: {exception.GetBaseException().Message}");
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private delegate void Measure(string page, string state, Column[] columns,
        double? expectedTop = PageHeader.PageTopOffset, Gap? gap = null);

    private sealed record Gap(Control Upper, Control Lower, string Name = "Abstand Dock", double Expected = WorkspacePageGrid.Gap);

    private sealed record Column(string Name, Control First, Control? Second = null, bool FirstTrack = false,
        double FirstOffset = 0, double SecondOffset = 0);

    private static void MeasureWorkspace(DownloadWindowFixture fixture, ArchivedThreadView thread, Measure measure,
        List<string> failures, string scope)
    {
        MainWindow window = fixture.Window;
        Config config = fixture.WindowField<Config>("_config");

        void Page(string name, Action action)
        {
            try { action(); }
            catch (Exception exception) { failures.Add($"{scope}/{name}: {exception.GetBaseException().Message}"); }
        }

        Page("Downloads", () =>
        {
            Navigate(MainWindow.WorkspacePage.Downloads);
            BoardSnapshot board = new(new("offline", "a"), "https://downloads.invalid/a/", "Fixture", "", null, null);
            fixture.ShowRows([DownloadWindowFixture.Thread(1), DownloadWindowFixture.Thread(2)],
                [new DesktopBoardEntry(3, board, "Offline fixture", "/a/")], 1, 2);
            TabControl tabs = fixture.Find<TabControl>("DownloadsTabs");
            BooruUiHarness watchers = new();
            watchers.Watchers.Seed(BooruUiFixtures.Watcher("w", "cat", clock: watchers.Clock));
            window.SessionHost.BooruServices = watchers.Services;
            BooruComponentDispatcher.Wait(window.SessionHost.SaveViewPreferencesAsync(settings => settings.ShowBooruTools = true));
            fixture.Find<TabItem>("BooruWatchersTab").IsVisible = true;
            if (fixture.Find<Control>("WorkspaceInspector").IsEffectivelyVisible)
                fixture.CallWindow("ToggleWorkspaceDetails");
            fixture.Layout();
            ReadDownloads("Threads", "Ohne Details");
            foreach ((int index, string tab) in new[] { (0, "Threads"), (1, "Boards"), (2, "Booru Watchers") })
            {
                tabs.SelectedIndex = index;
                if (index == 2)
                {
                    fixture.CallWindow("RenderDownloadsWatchers");
                    fixture.Layout();
                    fixture.Find<ListBox>("DownloadsWatcherList").SelectedIndex = 0;
                    fixture.CallWindow("ShowDownloadsWatcherDetails");
                }
                foreach (ThreadPreviewPlacement placement in new[]
                         { ThreadPreviewPlacement.Right, ThreadPreviewPlacement.Left, ThreadPreviewPlacement.Top, ThreadPreviewPlacement.Bottom })
                {
                    SetPlacement(placement);
                    if (index != 2 && !fixture.Find<Control>("WorkspaceInspector").IsEffectivelyVisible)
                        fixture.CallWindow("ToggleWorkspaceDetails");
                    fixture.Layout();
                    ReadDownloads(tab, placement.ToString());
                }
            }

            tabs.SelectedIndex = 0;
            SetPlacement(ThreadPreviewPlacement.Right);
            foreach (long[] selection in new[] { new long[] { 1 }, new long[] { 1, 2 } })
            {
                fixture.Select(selection);
                fixture.CallWindow("OpenWorkspaceDetails");
                fixture.CallWindow("UpdateWorkspaceLayout");
                fixture.Layout();
                ReadDownloads("Threads", $"Right Auswahl {selection.Length}");
            }
            Control searchRow = fixture.Find<Control>("DownloadSearchBar");
            searchRow.IsVisible = true;
            fixture.Layout();
            ReadDownloads("Threads", "Right Suche");
            searchRow.IsVisible = false;

            void SetPlacement(ThreadPreviewPlacement placement)
            {
                // A pending preference save publishes the whole confirmed configuration.
                // Commit each move before measuring so it cannot revert to a previous edge.
                BooruComponentDispatcher.Wait(window.SessionHost.SaveViewPreferencesAsync(
                    settings => settings.ThreadPreviewPlacement = placement));
                Assert.Equal(placement, config.ThreadPreviewPlacement);
                fixture.CallWindow("UpdateWorkspaceLayout");
                fixture.Layout();
            }

            void ReadDownloads(string tab, string state)
            {
                Control intake = fixture.Find<Control>("UrlInput");
                Control details = fixture.Find<Control>("InspectorHeader");
                Column first = new("Liste", intake, fixture.Find<Control>("DownloadsListHeader"));
                if (Alongside(intake, details, window))
                    measure("Downloads " + tab, state, [first, new("Details", fixture.Find<Control>("InspectorHeaderButtons"),
                        fixture.Find<Control>("InspectorActionRow"), FirstOffset: 4, SecondOffset: 2)]);
                else
                    measure("Downloads " + tab, state, [first], state.StartsWith("Top", StringComparison.Ordinal) ? null : PageHeader.PageTopOffset,
                        DockGap(state, fixture.Find<Control>("WorkspaceInspector"), intake, fixture.Find<Control>("DownloadsListColumn")));
            }
        });

        Page("Archiv / großer Reader", () =>
        {
            Navigate(MainWindow.WorkspacePage.Archive);
            ArchivePage archive = window.ArchivePage;
            archive.ApplyReaderMediaPreferences(archive.ReaderMedia with { Sidebar = true, SidebarAlways = true });
            ReaderArchiveTestFixture.Load(archive, thread);
            archive.ReaderLargeThreadListShownPreference = true;
            foreach (bool large in new[] { false, true })
            {
                if (large)
                    typeof(MainWindow).GetMethod("OpenLargeReader", Instance, [typeof(Control)])!.Invoke(window, [null]);
                try
                {
                    foreach (MediaSidebarPlacement edge in DockEdges)
                    {
                        archive.ApplyMediaSidebarPlacement(edge, save: false, dockRight: edge != MediaSidebarPlacement.Left);
                        fixture.Layout();
                        ReadReader(edge.ToString());
                        TabControl tabs = archive.FindControl<TabControl>("ArchiveContentTabs")!;
                        if (tabs.IsEffectivelyVisible)
                        {
                            tabs.SelectedItem = archive.FindControl<TabItem>("ArchiveMediaTab");
                            fixture.Layout();
                            ReadReader(edge + " Saved media");
                            tabs.SelectedItem = archive.FindControl<TabItem>("ArchivePostsTab");
                            fixture.Layout();
                        }
                        Button filters = archive.FindControl<Button>("ArchiveFilters")!;
                        if (filters.IsEffectivelyVisible)
                        {
                            archive.ToggleFilterSurfaceByShortcut();
                            fixture.Layout();
                            ReadReader(edge + " Filter");
                            archive.ToggleFilterSurfaceByShortcut();
                        }
                    }
                }
                finally
                {
                    if (large) CloseLargeReader(window);
                }

                void ReadReader(string state)
                {
                    Control header = archive.FindControl<Control>("ReaderHeaderBar")!;
                    Control search = archive.FindControl<Control>("ArchiveSearchRow")!;
                    List<Column> columns = [new("Reader", header, archive.FindControl<Control>("ReaderToolbarRow"))];
                    if (Alongside(header, search, window)) columns.Add(new("Threadliste", search, archive.FindControl<Control>("ArchiveFilters")));
                    AddMediaDock(window, header, columns);
                    measure(large ? "Großer Reader" : "Archiv", state, [.. columns],
                        state.StartsWith("Top", StringComparison.Ordinal) ? null : PageHeader.PageTopOffset,
                        DockGap(state, archive.MediaSidebar, header, archive.FindControl<Control>("ArchiveReaderContent")!));
                }
            }
        });

        Page("Media", () =>
        {
            Navigate(MainWindow.WorkspacePage.Media);
            MediaPage media = Find<MediaPage>(window);
            media.ShowSnapshotForTests(new MediaLibrarySnapshot([MediaTagCountsTests.Entry(1)], [], [], complete: true));
            fixture.Layout();
            foreach (MediaSidebarPlacement edge in DockEdges)
            {
                media.ApplyLayoutChoice(new MediaPageLayoutChoice(media.PageLayout with
                {
                    TagList = true, Panel = true, PanelSide = edge == MediaSidebarPlacement.Left ? MediaPanelSide.Left : MediaPanelSide.Right
                }, edge, 260, false), save: false);
                fixture.Layout();
                ReadMedia(edge.ToString());
                ContextGestures.Click(Find<Button>(media, "MediaFilters"));
                fixture.Layout();
                ReadMedia(edge + " Filter");
                media.CloseFilterSurface(restoreFocus: false);
                media.Grid.Selection.Select(0);
                fixture.Layout();
                ReadMedia(edge + " Auswahl");
                media.Grid.Selection.Clear();
            }

            void ReadMedia(string state)
            {
                Control first = Find<Control>(media, "MediaToolbar");
                List<Column> columns = [new("Hauptbereich", first, Find<Control>(media, "MediaSecondToolbar"))];
                if (Visible<MediaTagSidebar>(media) is { } tags && Alongside(first, tags.HeaderRow, window))
                    columns.Add(new("Tagliste", tags.HeaderRow, tags.Search, FirstTrack: true));
                AddMediaDock(media, first, columns);
                measure("Media", state, [.. columns], state.StartsWith("Top", StringComparison.Ordinal) ? null : PageHeader.PageTopOffset,
                    DockGap(state, Visible<ReaderMediaSidebar>(media), first, Find<Control>(media, "MediaGridSurface")));
            }
        });

        Page("Tagging", () =>
        {
            Navigate(MainWindow.WorkspacePage.Tagging);
            TaggingPage tagging = Find<TaggingPage>(window);
            tagging.RestorePanelEnabled(true);
            TaggingLayoutRhythmTests.RenderSnapshot(tagging, new TagQueueSnapshot(1, 0, [],
                [TaggingLayoutRhythmTests.Item()], TagQueueLoadState.Ready));
            foreach (MediaSidebarPlacement edge in DockEdges)
            {
                tagging.ApplyPanelPlacement(edge, save: false);
                fixture.Layout();
                ReadTagging(edge.ToString());
                tagging.ShownList.Selection.Select(0);
                fixture.Layout();
                ReadTagging(edge + " Auswahl");
                tagging.ClearSelection();

                void ReadTagging(string state)
                {
                    Control first = Find<Control>(tagging, "TaggingWalk");
                    Control? selection = Visible<Control>(tagging, "TaggingSelectionRow");
                    if (state.EndsWith("Auswahl", StringComparison.Ordinal)) Assert.NotNull(selection);
                    List<Column> columns = [new("Warteschlange", first, selection)];
                    AddMediaDock(tagging, first, columns);
                    measure("Tagging", state, [.. columns], edge == MediaSidebarPlacement.Top ? null : PageHeader.PageTopOffset,
                        DockGap(state, Visible<ReaderMediaSidebar>(tagging), first, Find<Control>(tagging, "TaggingListArea")));
                }
            }
        });

        Page("Booru", () =>
        {
            Navigate(MainWindow.WorkspacePage.Downloads);
            BooruUiHarness harness = new();
            using BooruPage booru = new(harness.Services);
            ContentControl host = fixture.Find<ContentControl>("BooruPageHost");
            object? previous = host.Content;
            try
            {
                host.Content = booru;
                host.IsVisible = true;
                fixture.Find<Control>("WorkspaceBody").IsVisible = false;
                BooruPostView[] posts = [BooruUiFixtures.Post("101", preview: false)];
                harness.Search.OnSearch = (query, number, _) => Task.FromResult(
                    BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, number, true, posts)));
                booru.ShowQuery("cat");
                BooruComponentDispatcher.Wait(booru.Model.Search.SubmitAsync());
                booru.View.RestoreMediaSidebar(true);
                foreach (MediaSidebarPlacement edge in DockEdges)
                {
                    booru.View.RestoreMediaSidebarDock(edge, 260);
                    fixture.Layout();
                    Control first = Find<Control>(booru, "BooruHeaderTabs");
                    Control? dock = Visible<BooruMediaSidebar>(booru);
                    Control? hits = typeof(BooruWorkbenchView).GetField("_mediaHitsHost", Instance)!.GetValue(booru.View) as Control;
                    measure("Booru", edge.ToString(), [new("Suche", first, Find<Control>(booru, BooruWorkbenchView.InputName))],
                        edge == MediaSidebarPlacement.Top ? null : PageHeader.PageTopOffset,
                        hits == null ? null : DockGap(edge.ToString(), dock, first, hits));
                }
            }
            finally
            {
                host.IsVisible = false;
                host.Content = previous;
                fixture.Find<Control>("WorkspaceBody").IsVisible = true;
            }
        });

        Page("Galerie", () =>
        {
            using TempDirectory directory = new();
            GalleryEntry entry = CreateGalleryEntry(directory.Path);
            GalleryViewer viewer = new();
            ContentControl host = fixture.Find<ContentControl>("GalleryHost");
            try
            {
                host.Content = viewer;
                host.IsVisible = true;
                BooruComponentDispatcher.Wait(viewer.ShowAsync(entry, [entry], 1, CancellationToken.None));
                typeof(GalleryViewer).GetMethod("SetContextOpen", Instance)!.Invoke(viewer, [true, false, false]);
                fixture.Layout();
                Control close = Find<Control>(viewer, "GalleryClose");
                Control panel = viewer.SidePanel.CloseButton;
                measure("Galerie", "Seitenleiste", Alongside(close, panel, window)
                    ? [new("Bild", close), new("Seitenleiste", panel)] : [new("Bild", close)]);
            }
            finally
            {
                host.Content = null;
                host.IsVisible = false;
                BooruComponentDispatcher.Wait(viewer.DisposeAsync().AsTask());
            }
        });

        Page("Dialog", () =>
        {
            Navigate(MainWindow.WorkspacePage.Archive);
            DesktopSessionHost session = fixture.WindowField<DesktopSessionHost>("_session");
            SavedArchiveSearchesDialog dialog = new(session, window.ArchivePage);
            try
            {
                dialog.Show();
                ContextGestures.Settle(dialog);
                measure("Dialog Gespeicherte Suchen", "Übersicht", [new("Werkzeuge", Find<Control>(dialog, "SavedSearchListActions"))], null);
                ListBox list = Find<ListBox>(dialog, "SavedSearchList");
                list.ItemsSource = new[] { new SavedArchiveSearch(Guid.NewGuid(), "Fixture", null, "", null) };
                list.SelectedIndex = 0;
                ContextGestures.Settle(dialog);
                if (Visible<Control>(dialog, "SavedSearchSelectionHeading") is { } detail)
                    measure("Dialog Gespeicherte Suchen", "Auswahl",
                        [new("Liste", Find<ListBoxItem>(list)), new("Detail", detail, Find<Control>(dialog, "SavedSearchSelectionDefinition"))], null);
            }
            finally { dialog.Close(); }
        });

        Page("Regeln", () =>
        {
            Navigate(MainWindow.WorkspacePage.Rules);
            measure("Regeln", "Übersicht", [new("Hauptbereich", Find<Control>(window, "RulesHeader"))]);
        });

        Page("Plugins", () =>
        {
            Navigate(MainWindow.WorkspacePage.Sources);
            PluginsPage plugins = Find<PluginsPage>(window);
            measure("Plugins", "Übersicht", [new("Werkzeuge", Find<Control>(plugins, "PluginsPageHeader"))]);
            BooruComponentDispatcher.Wait(PluginPageUxGapsTests.AttachLayoutFixtureAsync(plugins,
                Path.Combine(window.SessionHost.ProfileDirectory, "layout-fixture")));
            fixture.Layout();
            PluginSelectionList list = Find<PluginSelectionList>(plugins, "PluginCards");
            PluginListRow row = Assert.Single(list.Items.OfType<PluginListRow>(), item => !item.IsGroup);
            plugins.Select(row.Target);
            fixture.Layout();
            Control detail = Find<Control>(plugins, "PluginDetailHeader");
            if (Alongside(list, detail, window))
                measure("Plugins", "Detail", [new("Liste", Find<ListBoxItem>(list)), new("Detail", detail)], null);
        });

        Page("Status", () =>
        {
            Navigate(MainWindow.WorkspacePage.Status);
            StatusPage status = Find<StatusPage>(window);
            foreach ((StatusSegment segment, string contentName) in new[]
                     {
                         (StatusSegment.Statistics, "StatisticsContent"),
                         (StatusSegment.Diagnostics, "DiagnosticsLayout"),
                         (StatusSegment.Performance, "PerformanceContent")
                     })
            {
                Assert.True(window.ShowStatus(segment));
                fixture.Layout();
                Control header = Find<Control>(status, "StatusPageHeader");
                Control content = Find<Control>(status, contentName);
                measure("Status", segment.ToString(), [new("Hauptbereich", header)], gap: new(header, content, "Abstand Werkzeuge/Inhalt"));
            }
        });

        Page("Einstellungen", () =>
        {
            Navigate(MainWindow.WorkspacePage.Settings);
            measure("Einstellungen", "Kopf", [new("Hauptbereich", Find<Control>(window, "SettingsTitleBlock"))], WorkspaceMetrics.Space16);
            Control search = Find<Control>(window, "SettingsSearchHost");
            if (Visible<Control>(window, "SettingsCategoryLinks") is { } categories)
                measure("Einstellungen", "Spalten", [new("Kategorien", Find<Button>(categories)), new("Suche", search)], null);
        });

        void Navigate(MainWindow.WorkspacePage page)
        {
            Assert.True((bool)typeof(MainWindow).GetMethod("NavigateWorkspace", Instance)!.Invoke(window, [page, true, null])!);
            fixture.Layout();
        }
    }

    private static GalleryEntry CreateGalleryEntry(string directory)
    {
        using SKBitmap bitmap = new(64, 36);
        bitmap.Erase(SKColors.SteelBlue);
        using SKData png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        byte[] bytes = png.ToArray();
        const string name = "fixture.png";
        string path = Path.Combine(directory, name);
        File.WriteAllBytes(path, bytes);
        MediaAssetReference asset = new("fixture", "fixture", "original", name, path, bytes.Length,
            Convert.ToHexString(SHA256.HashData(bytes)), "", name, true);
        MediaAssetSnapshot manifest = new(directory, MediaManifestStatus.Available, 1, "fixture", [asset]);
        return new(new(new("offline", "reader", "1"), directory, asset.AssetId), manifest, asset, null, null, false, false);
    }

    private static void AddMediaDock(Control root, Control first, List<Column> columns)
    {
        if (Visible<ReaderMediaSidebar>(root) is { } media && media.HeaderRow.IsEffectivelyVisible
            && Alongside(first, media.HeaderRow, TopLevel.GetTopLevel(first)!))
            columns.Add(new("Medienleiste", media.HeaderRow, FirstTrack: true));
    }

    private static Gap? DockGap(string state, Control? dock, Control first, Control content)
    {
        if (dock is not { IsEffectivelyVisible: true } || Alongside(first, dock, TopLevel.GetTopLevel(first)!))
            return null;
        if (state.StartsWith("Top", StringComparison.Ordinal)) return new(dock, first, Expected: PanelResizeGrip.DockGap);
        return state.StartsWith("Bottom", StringComparison.Ordinal) ? new(content, dock, Expected: PanelResizeGrip.DockGap) : null;
    }

    private static bool Alongside(Control first, Control second, Visual root)
    {
        if (!first.IsEffectivelyVisible || !second.IsEffectivelyVisible) return false;
        Point firstOrigin = first.TranslatePoint(default, root)!.Value;
        Point secondOrigin = second.TranslatePoint(default, root)!.Value;
        return firstOrigin.X + first.Bounds.Width <= secondOrigin.X + 1
            || secondOrigin.X + second.Bounds.Width <= firstOrigin.X + 1;
    }

    private static void CloseLargeReader(MainWindow window) =>
        typeof(MainWindow).GetMethod("CloseLargeReader", Instance)!.Invoke(window, [false]);

    private static T Find<T>(Control root, string? name = null) where T : Control =>
        Visible<T>(root, name) ?? throw new InvalidOperationException($"Kein sichtbares Steuerelement {name ?? typeof(T).Name}.");

    private static T? Visible<T>(Control root, string? name = null) where T : Control =>
        root.GetVisualDescendants().OfType<T>().FirstOrDefault(control =>
            control.IsEffectivelyVisible && (name == null || control.Name == name));

    private static double Top(Visual row, Visual root) => row.TranslatePoint(default, root)!.Value.Y;

    private static string Dip(double? value) => value?.ToString("0.#", CultureInfo.InvariantCulture) ?? "–";

    private static void Near(double expected, double actual, string context, List<string> failures)
    {
        if (Math.Abs(expected - actual) > 1)
            failures.Add($"{context}: {Dip(actual)} statt {Dip(expected)} DIP");
    }
}
