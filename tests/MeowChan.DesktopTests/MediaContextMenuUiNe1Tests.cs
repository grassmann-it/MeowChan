using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Gallery;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaContextMenuUiNe1Tests
{
    private static readonly DateTimeOffset Day = new(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);

    private static readonly string[] BulkItemIds =
    [
        "media.selection.gallery", "media.selection.export", "media.exportAll", "media.queue.all"
    ];

    public static TheoryData<string> AllLanguageCodes()
    {
        Texts.Initialize();
        TheoryData<string> data = new();
        foreach (string code in new[] { "en", "de" }.Concat(Texts.BundledPackCodes())) data.Add(code);
        return data;
    }

    [Theory]
    [MemberData(nameof(AllLanguageCodes))]
    public void SelectionAndMatchesSubmenuLabelIsTranslatedInEveryLanguage(string code)
    {
        string previous = Texts.Language;
        Texts.Initialize();
        try
        {
            Texts.SetLanguage("en");
            string english = Texts.T("media.menu.selectionAndMatches");
            Assert.Equal("Selection & matches", english);

            Texts.SetLanguage(code);
            Assert.Equal(code, Texts.Language);
            string localized = Texts.T("media.menu.selectionAndMatches");
            Assert.False(string.IsNullOrWhiteSpace(localized));
            Assert.NotEqual("media.menu.selectionAndMatches", localized);
            if (code == "de") Assert.Equal("Auswahl & Treffer", localized);
            else if (code != "en") Assert.NotEqual(english, localized);
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage(previous);
        }
    }

    [Fact]
    public void MediaContextMenuUsesSelectionAndMatchesSubmenuAndFitsHeightBudgetAt800And920InLightAndDark() =>
        RateAndTagWindowFixture.RunMediaPage(async (window, page) =>
        {
            ThemeVariant? originalTheme = Application.Current!.RequestedThemeVariant;
            string originalLanguage = Texts.Language;
            try
            {
                foreach (ThemeVariant theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
                {
                    Application.Current.RequestedThemeVariant = theme;
                    await BooruTestSupport.WaitAsync(() => window.ActualThemeVariant == theme, "theme switch to " + theme);

                    foreach (double windowHeight in new[] { 800d, 920d })
                    {
                        await ResizeHeightAsync(window, windowHeight);

                        foreach (string language in new[] { "de", "ru", "en" })
                        {
                            Texts.SetLanguage(language);
                            Assert.Equal(language, Texts.Language);
                            ContextGestures.Settle(window);

                            ListBoxItem tile = Assert.IsType<ListBoxItem>(page.Grid.ContainerFromIndex(0));
                            ContextGestures.MenuKey(tile);
                            ContextMenu menu = Assert.IsType<ContextMenu>(page.MediaMenu);
                            MenuItem? submenu = null;
                            try
                            {
                                await BooruTestSupport.WaitAsync(() =>
                                    menu.IsOpen && menu.Bounds.Width > 0 && menu.Bounds.Height > 0
                                    && menu.Items.OfType<MenuItem>().Where(item => item.IsEffectivelyVisible).All(item =>
                                        item.GetVisualDescendants().OfType<ContentPresenter>()
                                            .FirstOrDefault(part => part.Name == "PART_HeaderPresenter")?.Child is TextBlock { Bounds.Width: > 0 }),
                                    $"media context menu layout in {language}/{theme} at {windowHeight}");
                                MenuLayout.Settle(menu);
                                ContextGestures.Settle(window);

                                double expectedCap = WorkspaceMetrics.MenuFlyoutMaxHeight(window.ClientSize.Height);
                                Assert.Equal(expectedCap, menu.MaxHeight);
                                Assert.True(menu.Bounds.Height <= window.ClientSize.Height * WorkspaceMetrics.MenuFlyoutMaxWindowHeightRatio + 1,
                                    $"{language}/{theme} at {windowHeight}px: menu height {menu.Bounds.Height:0.#} exceeds 70% ({expectedCap:0.#}).");

                                MenuItem[] topItems = menu.Items.OfType<MenuItem>().ToArray();
                                foreach (string movedId in BulkItemIds)
                                    Assert.DoesNotContain(topItems, item => Equals(item.Tag, movedId));

                                submenu = Assert.Single(topItems, item => Equals(item.Tag, "media.menu.selectionAndMatches"));
                                string expectedHeader = Texts.T("media.menu.selectionAndMatches");
                                Assert.Equal(expectedHeader, submenu.Header);
                                Assert.Equal("media.menu.selectionAndMatches", AutomationProperties.GetAutomationId(submenu));
                                Assert.Equal(expectedHeader, AutomationProperties.GetName(submenu));
                                Assert.NotNull(submenu.Icon);
                                Assert.True(MenuLayout.GetIsSubmenuManaged(submenu));

                                Assert.Contains(submenu.Items.OfType<Separator>(), _ => true);
                                MenuItem[] childItems = submenu.Items.OfType<MenuItem>().ToArray();
                                foreach (string expectedChild in BulkItemIds)
                                    Assert.Single(childItems, item => Equals(item.Tag, expectedChild));

                                Assert.Equal(Texts.T("selection.export"),
                                    Assert.Single(childItems, item => Equals(item.Tag, "media.selection.export")).Header);
                                Assert.Equal(Texts.T("media.exportAll"),
                                    Assert.Single(childItems, item => Equals(item.Tag, "media.exportAll")).Header);
                                Assert.Equal(Texts.T("media.queue.all"),
                                    Assert.Single(childItems, item => Equals(item.Tag, "media.queue.all")).Header);

                                Assert.True(submenu.Focus(NavigationMethod.Directional));
                                submenu.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
                                ContextGestures.Settle(window);
                                await BooruTestSupport.WaitAsync(() =>
                                    submenu.IsSubMenuOpen
                                    && childItems.All(child =>
                                        child.GetVisualDescendants().OfType<ContentPresenter>()
                                            .FirstOrDefault(part => part.Name == "PART_HeaderPresenter")?.Child is TextBlock { Bounds.Width: > 0 }),
                                    $"selection & matches submenu layout in {language}/{theme} at {windowHeight}");
                                ContextGestures.Settle(window);

                                foreach (MenuItem child in childItems)
                                {
                                    ContentPresenter header = Assert.Single(child.GetVisualDescendants().OfType<ContentPresenter>(),
                                        part => part.Name == "PART_HeaderPresenter");
                                    TextBlock label = Assert.IsAssignableFrom<TextBlock>(header.Child);
                                    string text = Assert.IsType<string>(label.Text);
                                    double required = MenuLayout.TextWidth(label, text);
                                    Assert.True(required <= label.Bounds.Width + 1,
                                        $"Submenu {language}/{theme} at {windowHeight}px {child.Tag} (\"{text}\") needs {required:0.#} dip, " +
                                        $"has {label.Bounds.Width:0.#} dip. Row: {child.Bounds.Width:0.#} dip, font: {label.FontFamily} {label.FontSize:0.#} dip.");
                                    Assert.False(Assert.Single(label.TextLayout.TextLines).HasCollapsed,
                                        $"Submenu {language}/{theme} at {windowHeight}px {child.Tag} (\"{text}\") collapsed with ellipsis.");
                                }
                            }
                            finally
                            {
                                if (submenu != null) submenu.IsSubMenuOpen = false;
                                menu.Close();
                                ContextGestures.Settle(window);
                            }
                        }
                    }
                }
            }
            finally
            {
                Application.Current.RequestedThemeVariant = originalTheme;
                Texts.Initialize();
                Texts.SetLanguage(originalLanguage);
            }
        });

    [Fact]
    public void MediaContextMenuStaysWithinHeightBudgetForLooseAndTwoTileSelectionAt800And920() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruComponentDispatcher.Wait(ExerciseAsync());

            static async Task ExerciseAsync()
            {
                ThemeVariant? originalTheme = Application.Current!.RequestedThemeVariant;
                string originalLanguage = Texts.Language;
                Texts.Initialize();
                Texts.SetLanguage("de");

                MediaLibraryEntry loose = Entry("1", 'a', postId: null);
                MediaLibraryEntry bound = Entry("2", 'b', postId: "42");
                MediaPage page = new(_ => throw new IOException("fixture"))
                {
                    IsAvailable = true,
                    ExecuteMediaMenuActionAsync = (_, _, _) => Task.CompletedTask,
                    ShowInThread = _ => Task.CompletedTask,
                    AddToTagQueue = _ => Task.FromResult("queued"),
                    ResolveComparisonAsync = (_, _) => Task.FromResult<IReadOnlyList<GalleryEntry>>([]),
                    EditThreadRules = _ => { },
                    FindSimilarPhotosRequested = (_, _) => { }
                };
                page.InitializeSharedMediaMenus();
                Window window = new() { Width = 1440, Height = 800, Content = page, Classes = { MotionPolicy.OffClass } };
                try
                {
                    typeof(MediaPage).GetField("_snapshot", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .SetValue(page, new MediaLibrarySnapshot([loose, bound], [], [], complete: true));
                    page.ResetFilters();
                    page.RefreshUserData();
                    window.Show();
                    window.PlatformImpl!.Activated?.Invoke();
                    ContextGestures.Settle(window);

                    foreach (ThemeVariant theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
                    {
                        Application.Current.RequestedThemeVariant = theme;
                        await BooruTestSupport.WaitAsync(() => window.ActualThemeVariant == theme, "theme switch to " + theme);

                        foreach (double windowHeight in new[] { 800d, 920d })
                        {
                            await ResizeHeightAsync(window, windowHeight);
                            double expectedCap = WorkspaceMetrics.MenuFlyoutMaxHeight(window.ClientSize.Height);

                            MediaLibraryTileRow looseRow = Assert.Single(page.Grid.Items.OfType<MediaLibraryTileRow>(), item => item.Entry == loose);
                            MediaLibraryTileRow boundRow = Assert.Single(page.Grid.Items.OfType<MediaLibraryTileRow>(), item => item.Entry == bound);

                            // Case 1: single unbound/loose tile (includes "media.menu.unavailable", matching the r14 screenshots).
                            page.Grid.Selection.Clear();
                            page.Grid.Selection.Select(looseRow.Index);
                            ContextGestures.Settle(window);
                            ListBoxItem looseTile = Assert.IsType<ListBoxItem>(page.Grid.ContainerFromItem(looseRow));
                            ContextGestures.MenuKey(looseTile);
                            ContextMenu looseMenu = Assert.IsType<ContextMenu>(page.MediaMenu);
                            try
                            {
                                await WaitForMenuBoundsAsync(looseMenu, $"loose tile {theme} at {windowHeight}");
                                MenuLayout.Settle(looseMenu);
                                ContextGestures.Settle(window);
                                Assert.Contains(looseMenu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "media.menu.unavailable"));
                                Assert.Equal(expectedCap, looseMenu.MaxHeight);
                                Assert.True(looseMenu.Bounds.Height <= window.ClientSize.Height * WorkspaceMetrics.MenuFlyoutMaxWindowHeightRatio + 1,
                                    $"Loose tile {theme} at {windowHeight}px: height {looseMenu.Bounds.Height:0.#} exceeds 70% ({expectedCap:0.#}).");
                            }
                            finally
                            {
                                looseMenu.Close();
                                ContextGestures.Settle(window);
                            }

                            // Case 2: two selected tiles (adds selection note, unavailable summary, and Compare images… inside the submenu).
                            page.Grid.Selection.Clear();
                            page.Grid.Selection.Select(looseRow.Index);
                            page.Grid.Selection.Select(boundRow.Index);
                            ContextGestures.Settle(window);
                            ListBoxItem firstSelected = Assert.IsType<ListBoxItem>(page.Grid.ContainerFromItem(looseRow));
                            ContextGestures.MenuKey(firstSelected);
                            ContextMenu pairMenu = Assert.IsType<ContextMenu>(page.MediaMenu);
                            try
                            {
                                await WaitForMenuBoundsAsync(pairMenu, $"two-tile selection {theme} at {windowHeight}");
                                MenuLayout.Settle(pairMenu);
                                ContextGestures.Settle(window);
                                Assert.Contains(pairMenu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "media.menu.note"));
                                Assert.Contains(pairMenu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "media.menu.unavailable"));
                                MenuItem selectionMenu = Assert.Single(pairMenu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "media.menu.selectionAndMatches"));
                                Assert.Single(selectionMenu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "media.selection.compare"));
                                Assert.DoesNotContain(pairMenu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "media.selection.compare"));
                                Assert.Equal(expectedCap, pairMenu.MaxHeight);
                                Assert.True(pairMenu.Bounds.Height <= window.ClientSize.Height * WorkspaceMetrics.MenuFlyoutMaxWindowHeightRatio + 1,
                                    $"Two-tile selection {theme} at {windowHeight}px: height {pairMenu.Bounds.Height:0.#} exceeds 70% ({expectedCap:0.#}).");
                            }
                            finally
                            {
                                pairMenu.Close();
                                ContextGestures.Settle(window);
                            }
                        }
                    }
                }
                finally
                {
                    page.EndLifetime();
                    window.Close();
                    Application.Current.RequestedThemeVariant = originalTheme;
                    Texts.Initialize();
                    Texts.SetLanguage(originalLanguage);
                }
            }
        });

    private static MediaLibraryEntry Entry(string thread, char hash, string? postId) =>
        new(new ResourceId("s", "b", thread), "Thread " + thread, 1, Day, Day, postId,
            postId == null ? null : 1, null, postId == null ? null : 0,
            postId == null ? null : "att-v1:" + new string(hash, 64),
            "/dir/" + thread, "asset-" + thread, new string(hash, 64), 1024, "m" + thread, "original",
            $"file-{thread}.png", SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);

    private static async Task ResizeHeightAsync(Window window, double height)
    {
        window.PlatformImpl!.Resize(new Size(window.ClientSize.Width, height), WindowResizeReason.User);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        await BooruTestSupport.WaitAsync(() => Math.Abs(window.ClientSize.Height - height) <= 1, $"window height {height}");
        ContextGestures.Settle(window);
    }

    private static Task WaitForMenuBoundsAsync(ContextMenu menu, string label) =>
        BooruTestSupport.WaitAsync(() => menu.IsOpen && menu.Bounds.Width > 0 && menu.Bounds.Height > 0, label);
}
