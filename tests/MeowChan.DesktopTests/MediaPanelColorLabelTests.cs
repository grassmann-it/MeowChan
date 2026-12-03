using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Favorites;
using MeowChan.Gallery;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaPanelColorLabelTests
{
    [Fact]
    public void ThePreviewLabelMenuWritesItsOwnOccurrenceAndRetiresWhenThePreviewChanges() =>
        RateAndTagWindowFixture.RunMediaPage(async (window, page, session) =>
        {
            MediaLibraryTile tile = Assert.Single(page.Tiles);
            MediaLibraryEntry first = tile.Entry;
            MediaLibraryEntry second = Assert.Single(tile.Occurrences, entry => entry.Thread != first.Thread);
            FavoriteAssetKey firstKey = MediaLibraryFilterEngine.AssetKey(first)!;
            FavoriteAssetKey secondKey = MediaLibraryFilterEngine.AssetKey(second)!;
            await session.SetMediaRatingAsync(firstKey, 4);

            page.ApplyLayout(page.PageLayout with { Panel = true }, save: false);
            await WaitForEditorAsync(first);
            MediaColorLabelEditor editor = Assert.IsType<MediaColorLabelEditor>(page.Panel?.ColorLabelEditor);
            Assert.True(editor.Focus());
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            MenuFlyout menu = Assert.IsType<MenuFlyout>(editor.Flyout);
            await BooruTestSupport.WaitAsync(() => menu.IsOpen, "the keyboard-opened color label menu");

            MenuItem Choice(string suffix) => Assert.Single(menu.Items.OfType<MenuItem>(), item =>
                AutomationProperties.GetAutomationId(item) == "MediaPanelColorLabel" + suffix);
            void Click(MenuItem item)
            {
                Assert.True(item.IsEnabled);
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.Hide();
            }

            Assert.False(Choice("Clear").IsEnabled);
            Click(Choice("Red"));
            await BooruTestSupport.WaitAsync(() => session.GetMediaLabel(firstKey) == "red"
                && page.PanelRow?.State?.Label == "red", "the red label in the store and preview");
            Assert.Contains(MediaLabelText.Name("red"), AutomationProperties.GetName(editor));
            Assert.Equal(4, session.GetMediaRating(firstKey));
            Assert.Null(session.GetMediaLabel(secondKey));

            menu.ShowAt(editor);
            Assert.True(Choice("Red").IsChecked);
            Click(Choice("Clear"));
            await BooruTestSupport.WaitAsync(() => session.GetMediaLabel(firstKey) == null
                && page.PanelRow?.State?.Label == null, "the cleared label in the store and preview");
            Assert.Contains(Texts.T("media.label.none"), AutomationProperties.GetName(editor));

            menu.ShowAt(editor);
            MenuItem oldBlue = Choice("Blue");
            Assert.Null(page.AddFilterTerm(MediaFilterTerm.InThread(second.Thread)));
            await page.PresentTask;
            await WaitForEditorAsync(second);
            Assert.False(menu.IsOpen);
            oldBlue.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Null(session.GetMediaLabel(firstKey));
            Assert.Null(session.GetMediaLabel(secondKey));

            menu.ShowAt(editor);
            Click(Choice("Blue"));
            await BooruTestSupport.WaitAsync(() => session.GetMediaLabel(secondKey) == "blue",
                "the label of the new preview occurrence");
            Assert.Null(session.GetMediaLabel(firstKey));

            Task WaitForEditorAsync(MediaLibraryEntry entry) => BooruTestSupport.WaitAsync(() =>
            {
                window.UpdateLayout();
                return page.PanelRow?.Entry.Thread == entry.Thread && page.Panel?.ColorLabelEditor is
                    { IsEffectivelyVisible: true, IsEffectivelyEnabled: true };
            }, "a verified preview with its color label editor");
        }, duplicateBytes: true);
}
