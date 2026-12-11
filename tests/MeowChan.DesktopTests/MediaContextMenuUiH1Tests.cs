using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaContextMenuUiH1Tests
{
    public static TheoryData<string> AllLanguageCodes()
    {
        Texts.Initialize();
        TheoryData<string> data = new();
        foreach (string code in new[] { "en", "de" }.Concat(Texts.BundledPackCodes())) data.Add(code);
        return data;
    }

    [Theory]
    [MemberData(nameof(AllLanguageCodes))]
    public void MediaContextMenuExportLabelsAreDistinctInEveryLanguage(string code)
    {
        string previous = Texts.Language;
        Texts.Initialize();
        try
        {
            Texts.SetLanguage(code);
            Assert.Equal(code, Texts.Language);

            string single = CommandCatalog.Label("media.export-original");
            string selection = Texts.T("selection.export");
            string allMatches = Texts.T("media.exportAll");

            Assert.False(string.IsNullOrWhiteSpace(single));
            Assert.False(string.IsNullOrWhiteSpace(selection));
            Assert.False(string.IsNullOrWhiteSpace(allMatches));
            Assert.NotEqual("selection.export", selection);
            Assert.NotEqual("media.exportAll", allMatches);
            Assert.NotEqual(single, selection);
            Assert.NotEqual(selection, allMatches);
            Assert.NotEqual(single, allMatches);
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage(previous);
        }
    }

    [Fact]
    public void MediaContextMenuFitsWidenedLabelsAndRenamesSecondExportInLightAndDark() =>
        RateAndTagWindowFixture.RunMediaPage(async (window, page) =>
        {
            ThemeVariant? originalTheme = Application.Current!.RequestedThemeVariant;
            string originalLanguage = Texts.Language;
            try
            {
                // Top-level items widened by MenuFlyoutMaxWidth = 480, including the Selection & matches submenu (UI-Ne1).
                string[] expectedUntrimmed =
                [
                    "gallery.open", "favorites.toggle", "media.rating.edit", "media.export-original",
                    "media.copy-path", "media.copy-file-name", "media.show-in-folder", "media.open-external",
                    "media.details", "gallery.show-in-thread", "media.filter.onlyThread", "media.occurrences",
                    PhotoSimilarityMenu.ActionId, "rules.edit-scope", "media.menu.selectionAndMatches", "media.menu.unavailable"
                ];
                string[] expectedSelectionChildren = ["media.selection.export", "media.exportAll", "media.queue.all"];

                foreach (ThemeVariant theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
                {
                    Application.Current.RequestedThemeVariant = theme;
                    await BooruTestSupport.WaitAsync(() => window.ActualThemeVariant == theme, "theme switch to " + theme);

                    foreach (string language in new[] { "de", "ru", "en" })
                    {
                        Texts.SetLanguage(language);
                        Assert.Equal(language, Texts.Language);
                        ContextGestures.Settle(window);

                        ListBoxItem tile = Assert.IsType<ListBoxItem>(page.Grid.ContainerFromIndex(0));
                        Assert.Same(window, TopLevel.GetTopLevel(tile));
                        ContextGestures.MenuKey(tile);
                        ContextMenu menu = Assert.IsType<ContextMenu>(page.MediaMenu);
                        try
                        {
                            await BooruTestSupport.WaitAsync(() =>
                                menu.IsOpen && menu.Bounds.Width > 0
                                && menu.Items.OfType<MenuItem>().Where(item => item.IsEffectivelyVisible).All(item =>
                                    item.GetVisualDescendants().OfType<ContentPresenter>()
                                        .FirstOrDefault(part => part.Name == "PART_HeaderPresenter")?.Child is TextBlock { Bounds.Width: > 0 }),
                                $"media context menu layout in {language}/{theme}");
                            MenuLayout.Settle(menu);
                            ContextGestures.Settle(window);

                            Assert.Equal(WorkspaceMetrics.MenuFlyoutMaxWidth, menu.MaxWidth);
                            Assert.InRange(menu.Bounds.Width, MenuLayout.DefaultMinimumWidth - 1, WorkspaceMetrics.MenuFlyoutMaxWidth + 1);

                            MenuItem singleExport = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "media.export-original"));
                            MenuItem selectionMenu = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "media.menu.selectionAndMatches"));
                            MenuItem selectionExport = Assert.Single(selectionMenu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "media.selection.export"));
                            MenuItem exportAll = Assert.Single(selectionMenu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "media.exportAll"));

                            Assert.Equal(CommandCatalog.Label("media.export-original"), singleExport.Header);
                            Assert.Equal(Texts.T("selection.export"), selectionExport.Header);
                            Assert.Equal(Texts.T("media.exportAll"), exportAll.Header);
                            Assert.NotEqual(singleExport.Header, selectionExport.Header);
                            Assert.NotEqual(selectionExport.Header, exportAll.Header);

                            foreach (string id in expectedUntrimmed)
                            {
                                MenuItem item = Assert.Single(menu.Items.OfType<MenuItem>(), candidate => Equals(candidate.Tag, id));
                                Assert.True(item.IsEffectivelyVisible, $"{language}/{theme} {id} is not visible.");
                            }
                            foreach (MenuItem item in menu.Items.OfType<MenuItem>().Where(candidate => candidate.IsEffectivelyVisible))
                                AssertMenuLabelFits(item, $"{language}/{theme} {item.Tag}");

                            MenuItem selectionMenuItem = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "media.menu.selectionAndMatches"));
                            selectionMenuItem.IsSubMenuOpen = true;
                            await BooruTestSupport.WaitAsync(() =>
                                selectionMenuItem.IsSubMenuOpen && selectionMenuItem.Items.OfType<MenuItem>().All(child =>
                                    child.GetVisualDescendants().OfType<ContentPresenter>()
                                        .FirstOrDefault(part => part.Name == "PART_HeaderPresenter")?.Child is TextBlock { Bounds.Width: > 0 }),
                                $"selection submenu layout in {language}/{theme}");
                            ContextGestures.Settle(window);
                            foreach (string id in expectedSelectionChildren)
                            {
                                MenuItem child = Assert.Single(selectionMenuItem.Items.OfType<MenuItem>(), candidate => Equals(candidate.Tag, id));
                                Assert.True(child.IsEffectivelyVisible, $"{language}/{theme} submenu {id} is not visible.");
                                AssertMenuLabelFits(child, $"{language}/{theme} submenu {id}");
                            }
                            selectionMenuItem.IsSubMenuOpen = false;
                        }
                        finally
                        {
                            menu.Close();
                            ContextGestures.Settle(window);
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

    private static void AssertMenuLabelFits(MenuItem item, string context)
    {
        ContentPresenter header = Assert.Single(item.GetVisualDescendants().OfType<ContentPresenter>(),
            part => part.Name == "PART_HeaderPresenter");
        TextBlock label = Assert.IsAssignableFrom<TextBlock>(header.Child);
        string text = Assert.IsType<string>(label.Text);
        double required = MenuLayout.TextWidth(label, text);
        Assert.True(required <= label.Bounds.Width + 1,
            $"{context} (\"{text}\") needs {required:0.#} dip, has {label.Bounds.Width:0.#} dip.");
        Assert.False(Assert.Single(label.TextLayout.TextLines).HasCollapsed,
            $"{context} (\"{text}\") collapsed with ellipsis.");
    }
}
