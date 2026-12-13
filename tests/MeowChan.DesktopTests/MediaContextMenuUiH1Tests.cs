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
    public void MediaContextMenuFitsDirectLabelsAndCopyCommandsInLightAndDark() =>
        RateAndTagWindowFixture.RunMediaPage(async (window, page) =>
        {
            ThemeVariant? originalTheme = Application.Current!.RequestedThemeVariant;
            string originalLanguage = Texts.Language;
            try
            {
                string[] expectedUntrimmed =
                [
                    "gallery.open", "favorites.toggle", "media.rating.edit", "media.export-original",
                    "media.show-in-folder", "media.open-external", "media.details",
                    "media.menu.group.copy", "media.menu.group.search"
                ];
                string[] expectedCopy = ["media.copy-file", "media.copy-path", "media.copy-file-name"];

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
                            Assert.Equal(CommandCatalog.Label("media.export-original"), singleExport.Header);
                            Assert.DoesNotContain(MediaMenuBuilder.MenuItems(menu), item => item.Tag is
                                "media.selection.export" or "media.exportAll" or "media.queue.all" or "media.menu.selectionAndMatches");

                            foreach (string id in expectedUntrimmed)
                            {
                                MenuItem item = Assert.Single(menu.Items.OfType<MenuItem>(), candidate => Equals(candidate.Tag, id));
                                Assert.True(item.IsEffectivelyVisible, $"{language}/{theme} {id} is not visible.");
                            }
                            foreach (MenuItem item in menu.Items.OfType<MenuItem>().Where(candidate => candidate.IsEffectivelyVisible))
                                AssertMenuLabelFits(item, $"{language}/{theme} {item.Tag}");

                            MenuItem copy = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "media.menu.group.copy"));
                            copy.IsSubMenuOpen = true;
                            await BooruTestSupport.WaitAsync(() =>
                                copy.IsSubMenuOpen && copy.Items.OfType<MenuItem>().Where(child => child.IsVisible).All(child =>
                                    child.GetVisualDescendants().OfType<ContentPresenter>()
                                        .FirstOrDefault(part => part.Name == "PART_HeaderPresenter")?.Child is TextBlock { Bounds.Width: > 0 }),
                                $"copy submenu layout in {language}/{theme}");
                            ContextGestures.Settle(window);
                            foreach (string id in expectedCopy)
                            {
                                MenuItem child = Assert.Single(copy.Items.OfType<MenuItem>(), candidate => Equals(candidate.Tag, id));
                                Assert.True(child.IsEffectivelyVisible, $"{language}/{theme} submenu {id} is not visible.");
                                AssertMenuLabelFits(child, $"{language}/{theme} submenu {id}");
                            }
                            copy.IsSubMenuOpen = false;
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
