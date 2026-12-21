using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Ratings;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaPanelColorLabelTests
{
    [Fact]
    public void TheSectionPostDockRefreshesItsSharedLabelEditorOnce() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ReaderMediaSidebar sidebar = new();
        sidebar.AttachSectionPostDock((picture, _, _, _) =>
            new MediaStagePostSection(sidebar, picture, new MediaPostRepliesView(includeOpening: true)));
        MediaStageBar bar = Assert.IsType<MediaStageBar>(sidebar.StageBar);
        bar.UseDirectColorEditor();
        MediaColorLabelEditor editor = Assert.IsType<MediaColorLabelEditor>(bar.DirectColorEditor);
        int checks = 0;
        editor.Configure(() => { checks++; return true; }, known: true, color: null, write: _ => Task.CompletedTask);
        checks = 0;

        sidebar.RefreshFavorite();

        Assert.Equal(1, checks);
        Assert.True(editor.IsEnabled);
        sidebar.InvalidateDecisionTarget();
        Assert.False(editor.IsEnabled);
    });

    [Fact]
    public void TheLocalizedNoLabelCaptionUsesTheStartOfTheButtonWithoutASwatchSlot() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaColorLabelEditor editor = new() { VerticalAlignment = VerticalAlignment.Top };
        Window window = new() { Content = editor, Width = 280, Height = 80 };
        string previousLanguage = Texts.Language;
        try
        {
            window.Show();
            IconLabel content = Assert.IsType<IconLabel>(editor.Content);
            foreach (string language in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
            {
                Texts.SetLanguage(language);
                editor.Configure(() => true, known: true, color: null, write: _ => Task.CompletedTask);
                ContextGestures.Settle(window);
                Assert.Equal(language, Texts.Language);
                Assert.Equal(Texts.T("media.label.none"), content.Label.Text);
                Assert.False(content.IconSlot.IsVisible);
                Assert.InRange(content.Label.Bounds.Left, -1, 1);

                editor.Configure(() => true, known: true, color: "red", write: _ => Task.CompletedTask);
                ContextGestures.Settle(window);
                Assert.True(content.IconSlot.IsVisible);
                Assert.True(content.Label.Bounds.Left > content.IconSlot.Bounds.Right);
            }
        }
        finally { window.Close(); Texts.SetLanguage(previousLanguage); }
    });

    [Fact]
    public void ThePreviewLabelMenuWritesItsOwnOccurrenceAndRetiresWhenThePreviewChanges() =>
        RateAndTagWindowFixture.RunMediaPage(async (window, page, session) =>
        {
            MediaLibraryTile tile = Assert.Single(page.Tiles);
            MediaLibraryEntry first = tile.Entry;
            MediaLibraryEntry second = Assert.Single(tile.Occurrences, entry => entry.Thread != first.Thread);
            FavoriteAssetKey firstKey = MediaLibraryFilterEngine.AssetKey(first)!;
            FavoriteAssetKey secondKey = MediaLibraryFilterEngine.AssetKey(second)!;
            Assert.Empty(session.GetMediaLabels());
            await session.SetMediaRatingAsync(firstKey, 4);
            page.RefreshUserData();
            await page.PresentTask;

            BooruReviewTestPlatform.Resize(window, 1440);
            page.ApplyLayout(page.PageLayout with { Panel = true, PanelWidth = 440, ManualPanelWidth = true }, save: false);
            await WaitForEditorAsync(first);
            MediaColorLabelEditor editor = Assert.IsType<MediaColorLabelEditor>(page.Panel?.StageBar?.DirectColorEditor);
            Assert.Same(editor, page.Panel!.ColorLabelEditor);
            Assert.True(editor.Focus());
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            MenuFlyout menu = Assert.IsType<MenuFlyout>(editor.Flyout);
            await BooruTestSupport.WaitAsync(() => menu.IsOpen, "the keyboard-opened color label menu");
            PopupContentAssertions.Rendered(menu.Popup, "Media color label");

            MenuItem Choice(string suffix) => Assert.Single(menu.Items.OfType<MenuItem>(), item =>
                AutomationProperties.GetAutomationId(item) == editor.Name + suffix);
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

            async Task WaitForEditorAsync(MediaLibraryEntry entry)
            {
                await WaitAsync(() => page.IsPanelShown, "the wide Media sidebar");
                await WaitAsync(() => page.PanelRow?.Entry.Thread == entry.Thread, "the intended occurrence in the sidebar");
                await WaitAsync(() => page.Panel is { CanUseMediaActions: true, Load.ShownSource: { } source }
                    && source == new PixelSize(17, 11), "the verified 17×11 preview");
                Assert.True(page.PanelRow?.State?.LabelKnown == true);
                await WaitAsync(() => page.Panel?.StageBar?.DirectColorEditor is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "the enabled color label editor");
            }

            Task WaitAsync(Func<bool> condition, string expected) => BooruTestSupport.WaitAsync(() =>
            {
                window.UpdateLayout();
                return condition();
            }, expected);
        }, duplicateBytes: true);
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheNarrowRateAndTagPopoverTabsThroughStarsAndTheRepresentativeLabel(bool grouped) =>
        RateAndTagWindowFixture.RunMediaPage(async (window, page, session) =>
        {
            BooruReviewTestPlatform.Resize(window, 760);
            page.ApplyLayout(page.PageLayout with { Panel = true }, save: false);
            window.UpdateLayout();
            Assert.Equal(760d, window.ClientSize.Width);
            Assert.False(page.IsPanelCollapsedByWidth);
            Assert.True(page.IsPanelShown);
            Assert.True(page.IsPanelAtBottom);
            // A single item's R command uses the visible stage. Hiding it exercises the narrow popup fallback.
            if (!grouped)
            {
                page.ApplyLayout(page.PageLayout with { Panel = false }, save: false);
                ContextGestures.Settle(window);
                Assert.False(page.IsPanelShown);
            }
            Control selectedTile = Assert.IsAssignableFrom<Control>(page.Grid.ContainerFromIndex(page.Grid.SelectedIndex));
            Assert.True(selectedTile.Focus());
            Assert.True(page.Grid.IsKeyboardFocusWithin);

            MediaLibraryTile tile = Assert.Single(page.Tiles);
            FavoriteAssetKey key = MediaLibraryFilterEngine.AssetKey(tile.Entry)!;
            RateAndTagWindowFixture.PressR(window);
            await BooruTestSupport.WaitAsync(() => QuickTagPopover.Current is { IsOpen: true, Surface.Input.IsKeyboardFocusWithin: true },
                "the Rate and tag popover in the narrow Media page");
            QuickTagPopover popover = QuickTagPopover.Current!;
            GalleryDecisionRow stars = Assert.IsType<GalleryDecisionRow>(popover.DecisionRow);
            MediaColorLabelEditor editor = Assert.Single(popover.Frame.GetVisualDescendants().OfType<MediaColorLabelEditor>());
            Assert.Equal(grouped ? tile.Entry.Name : null, editor.TargetName);
            Assert.True(editor.IsEffectivelyVisible && editor.IsEffectivelyEnabled);

            bool reachedStars = false, reachedEditor = false;
            for (int i = 0; i < 16 && !(reachedStars && reachedEditor); i++)
            {
                window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                reachedStars |= stars.IsRatingFocused;
                reachedEditor |= editor.IsKeyboardFocusWithin;
            }
            Assert.True(reachedStars && reachedEditor);
            Assert.True(editor.Focus());
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            MenuFlyout menu = Assert.IsType<MenuFlyout>(editor.Flyout);
            await BooruTestSupport.WaitAsync(() => menu.IsOpen, "the label menu in the narrow popover");
            MenuItem green = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == "MediaTagPopoverColorLabelGreen");
            green.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Hide();
            await BooruTestSupport.WaitAsync(() => session.GetMediaLabel(key) == "green", "the representative's green label");
            Assert.True(popover.IsOpen);
            foreach (MediaLibraryEntry other in tile.Occurrences.Where(entry => entry != tile.Entry))
                Assert.Null(session.GetMediaLabel(MediaLibraryFilterEngine.AssetKey(other)!));
            popover.Close();
            await BooruTestSupport.WaitAsync(() => page.Grid.ItemsSource!.OfType<MediaLibraryTileRow>().Single().State?.Label == "green",
                "the refreshed tile badge state after dismissing the narrow popover");
        }, duplicateBytes: grouped);

    [Fact]
    public void TheSwatchesCarryAContourAndLookTheirColoursUpAgainOnEveryThemeChange() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaColorLabelEditor editor = new();
        editor.Configure(() => true, true, "red", async _ => { });
        Window window = new() { Content = editor, Width = 200, Height = 100, RequestedThemeVariant = ThemeVariant.Dark, Classes = { MotionPolicy.OffClass } };
        window.Resources.ThemeDictionaries.Add(ThemeVariant.Light, new ResourceDictionary { ["Workspace.MediaLabel.red"] = Colors.DarkRed });
        window.Resources.ThemeDictionaries.Add(ThemeVariant.Dark, new ResourceDictionary { ["Workspace.MediaLabel.red"] = Colors.LightCoral });
        string previousLanguage = Texts.Language;
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            // A token-sized swatch with the shared vector chevron beside it.
            IconLabel content = Assert.IsType<IconLabel>(editor.Content);
            Ellipse swatch = Assert.IsType<Ellipse>(content.Icon);
            Assert.True(swatch.IsEffectivelyVisible && swatch.Bounds.Width > 0 && swatch.Bounds.Height > 0);
            Assert.Equal((WorkspaceMetrics.Space8, WorkspaceMetrics.Space8), (swatch.Width, swatch.Height));
            Assert.Equal(WorkspaceIcons.ChevronDown, Assert.Single(content.Children.OfType<IconGlyph>()).Tag);

            // A swatch for every colour; the entry that clears the label keeps the catalog icon.
            MenuFlyout menu = Assert.IsType<MenuFlyout>(editor.Flyout);
            MenuItem[] items = menu.Items.OfType<MenuItem>().ToArray();
            Assert.Equal(MediaLabelColors.All.Count + 1, items.Length);
            MenuItem Choice(string color) => Assert.Single(items, item => item.Name == "MediaPanelColorLabel" + char.ToUpperInvariant(color[0]) + color[1..]);
            StackPanel Header(string color) => Assert.IsType<StackPanel>(Choice(color).Header);
            (string Color, Ellipse Swatch)[] swatches = MediaLabelColors.All
                .Select(color => (Color: color, Swatch: Assert.Single(Header(color).Children.OfType<Ellipse>())))
                .Append((Color: MediaLabelColors.Red, Swatch: swatch)).ToArray();
            MenuItem clear = Assert.Single(items, item => item.ToggleType == MenuItemToggleType.None);
            Assert.Equal("MediaPanelColorLabelClear", clear.Name);
            Assert.IsType<Border>(clear.Icon);

            // Reopen the real menu in each variant and verify its template draws both state and color.
            window.Resources["Workspace.Type.Body.Size"] = 28d;
            foreach (ThemeVariant theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                Color previousRed = Assert.IsAssignableFrom<ISolidColorBrush>(swatch.Fill).Color;
                window.RequestedThemeVariant = theme;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(theme, editor.ActualThemeVariant);
                foreach ((string color, Ellipse icon) in swatches)
                {
                    Assert.Equal(1, icon.StrokeThickness);
                    Color label = MediaLabelText.Of(editor, color);
                    Assert.NotEqual(default, label);
                    Assert.Equal(label, Assert.IsAssignableFrom<ISolidColorBrush>(icon.Fill).Color);
                }
                Assert.NotEqual(previousRed, Assert.IsAssignableFrom<ISolidColorBrush>(swatch.Fill).Color);
                Assert.IsAssignableFrom<ISolidColorBrush>(swatch.Stroke);

                Texts.SetLanguage(theme == ThemeVariant.Light ? "de" : "en");
                menu.ShowAt(editor);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.True(menu.IsOpen);
                foreach (string color in MediaLabelColors.All)
                {
                    MenuItem item = Choice(color);
                    TextBlock caption = Assert.Single(Header(color).Children.OfType<TextBlock>());
                    Ellipse marker = Assert.Single(Header(color).Children.OfType<Ellipse>());
                    MenuStateChip chip = Assert.Single(item.GetVisualDescendants().OfType<MenuStateChip>());
                    Assert.True(marker.IsEffectivelyVisible && caption.IsEffectivelyVisible);
                    Assert.IsAssignableFrom<ISolidColorBrush>(marker.Stroke);
                    Assert.Null(item.Icon);
                    Assert.Equal(color == "red", item.IsChecked);
                    Assert.Equal(color == "red", chip.ShowCheck);
                    Assert.Equal(CommandCatalog.Label(MediaLabelText.CommandId(color)), caption.Text);
                    Assert.Equal(MediaLabelText.Name(color), AutomationProperties.GetName(item));
                    Assert.True(caption.Bounds.Height + 1 >= caption.TextLayout.Height);
                }
                menu.Hide();
            }
        }
        finally { window.Close(); Texts.SetLanguage(previousLanguage); }
    });
}
