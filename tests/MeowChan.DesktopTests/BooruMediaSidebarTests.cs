using System.Collections.Concurrent;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Logging;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.WorkViews;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;
using SkiaSharp;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class BooruMediaSidebarTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ThePreviewHitTargetLeavesPicturePixelsIntact(bool dark, bool highContrast) => InWindow((harness, model, view, window) =>
    {
        window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        window.Classes.Set("high-contrast", highContrast);
        // A custom palette can give both states fully opaque fills.
        window.Resources["Workspace.Raised"] = Brushes.Magenta;
        window.Resources["Workspace.AccentSurface"] = Brushes.Gold;
        harness.Serve(pages: 1, perPage: 1);
        using SKBitmap picture = new(80, 80);
        picture.Erase(SKColors.Cyan);
        using SKData encoded = picture.Encode(SKEncodedImageFormat.Png, 100);
        byte[] bytes = encoded.ToArray();
        harness.Previews.OnPreview = _ => bytes;
        Search(model, view);
        var sidebar = Sidebar(view);
        BooruComponentDispatcher.Wait(sidebar.PreviewReady);
        Settle(window);
        var image = ById<Image>(sidebar, "BooruMediaPreview");
        Point center = image.TranslatePoint(new Point(image.Bounds.Width / 2, image.Bounds.Height / 2), window)!.Value;
        Button button = sidebar.OpenGallery;

        // Wait for the initial dock fade to reach an opaque frame before exercising input.
        BooruComponentDispatcher.WaitUntil(() => ReadPicture().All(pixel => pixel == SKColors.Cyan),
            "the opaque Booru preview after the dock reveal");
        AssertPicture();
        window.MouseMove(center);
        Assert.True(button.IsPointerOver);
        AssertPicture();
        window.MouseDown(center, MouseButton.Left);
        Assert.True(button.IsPressed);
        AssertPicture();
        window.MouseMove(new Point(1, 1), RawInputModifiers.LeftMouseButton);
        window.MouseUp(new Point(1, 1), MouseButton.Left);
        Assert.True(button.Focus(NavigationMethod.Tab));
        AssertPicture();
        sidebar.PresentSelection(true, "101");
        AssertPicture();

        foreach (BooruResultView mode in new[] { BooruResultView.List, BooruResultView.Grid })
        {
            view.SetResultView(mode, save: false);
            Image? resultImage = null;
            BooruComponentDispatcher.WaitUntil(() =>
            {
                Settle(window);
                resultImage = view.GetVisualDescendants().OfType<Image>().FirstOrDefault(candidate =>
                    candidate.IsEffectivelyVisible && candidate.Source is Bitmap
                    && AutomationProperties.GetAutomationId(candidate) == "BooruPreview:101");
                return resultImage != null;
            }, $"the Booru {mode} thumbnail");
            MediaPictureHoverTests.AssertPictureSurvivesHover(window, resultImage!, SKColors.Cyan);
        }
        Assert.True(view.OpenGallery("101"));
        BooruComponentDispatcher.WaitUntil(() => view.Gallery.HasDecodedPictureForTests, "the Booru gallery picture");
        MediaPictureHoverTests.AssertPictureSurvivesHover(window, ById<Image>(view.Gallery, BooruGalleryPanel.ImageName), SKColors.Cyan);

        void AssertPicture() => Assert.All(ReadPicture(), pixel => Assert.Equal(SKColors.Cyan, pixel));

        SKColor[] ReadPicture()
        {
            Settle(window);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            using WriteableBitmap frame = Assert.IsType<WriteableBitmap>(window.CaptureRenderedFrame());
            using MemoryStream png = new();
            frame.Save(png, PngBitmapEncoderOptions.Default);
            png.Position = 0;
            using SKBitmap pixels = SKBitmap.Decode(png);
            int x = (int)(center.X * window.RenderScaling), y = (int)(center.Y * window.RenderScaling);
            return [pixels.GetPixel(x, y), pixels.GetPixel(x - 5, y), pixels.GetPixel(x + 5, y)];
        }
    });

    [Fact]
    public void TheListAndInspectorNameTheSameOriginalAndOnlyTheInspectorIsPrimary() => InWindow((harness, model, view, window) =>
    {
        harness.Serve(pages: 1, perPage: 2);
        Search(model, view);
        Resize(window, 1380);
        Focus(Hit(view, "101"));
        Settle(window);

        Button rowDownload = ById<Button>(view, "BooruLoad:101");
        Button inspectorDownload = ById<Button>(Sidebar(view), "BooruPanelBooruLoad:101");
        string label = Texts.T("booru.ui.load");
        Assert.Equal(label, rowDownload.Content);
        Assert.Equal(Texts.T("settings.save"), Assert.IsType<IconLabel>(inspectorDownload.Content).Text);
        Assert.Contains("101", AutomationProperties.GetName(inspectorDownload));
        Assert.True(rowDownload.IsEffectivelyVisible && inspectorDownload.IsEffectivelyVisible);
        Assert.Contains("panel-action", rowDownload.Classes);
        Assert.DoesNotContain("primary", rowDownload.Classes);
        Assert.Contains("primary", inspectorDownload.Classes);
    });

    // booru-design-final 3.3: one Details panel for list, grid and gallery; the gallery's own "Tags" switch is gone.
    [Fact]
    public void TheDetailsSwitchKeepsItsSlotAndThePanelStaysOpenInTheGallery() => InWindow((harness, model, view, window) =>
    {
        harness.Serve(pages: 1, perPage: 2);
        Search(model, view);
        Resize(window, 1280);
        ToggleButton media = ById<ToggleButton>(view, "BooruMediaToggle");
        var slot = Assert.IsType<SidebarToggleGroup>(media.Parent);
        Assert.Equal(new Control[] { media }, slot.Children);
        Assert.Same(slot, Assert.IsType<StackPanel>(slot.Parent).Children[^1]);
        Assert.DoesNotContain(view.GetVisualDescendants().OfType<Control>(), control => control.Name == "BooruGalleryTagsToggle");
        Assert.True(media.IsEffectivelyVisible && media.IsChecked == true);
        Assert.StartsWith(Texts.T("action.details"), AutomationProperties.GetName(media));
        Assert.Contains(Texts.T("booru.toolbar.hideDetails"), Assert.IsType<string>(ToolTip.GetTip(media)));
        Assert.True(Sidebar(view).IsEffectivelyVisible);
        ToolbarGapPatternTests.AssertJoinedToggleClasses(media.Classes, "segment-single");
        double right = In(media, view).Right;

        view.SetResultView(BooruResultView.Grid, save: false);
        Settle(window);
        Assert.InRange(Math.Abs(In(media, view).Right - right), 0, 1);
        Assert.True(view.OpenGallery("102"));
        Settle(window);
        Assert.True(media.IsEffectivelyVisible && media.IsChecked == true);
        Assert.True(Sidebar(view).IsEffectivelyVisible);
        Assert.Equal(Texts.T("booru.ui.post.title", "102"), ById<TextBlock>(Sidebar(view), "BooruMediaTitle").Text);
        Assert.False(ById<Button>(Sidebar(view), "BooruMediaOpenGallery").IsVisible);
        Assert.InRange(Math.Abs(In(media, view).Right - right), 0, 1);
        ContextGestures.Click(media);
        Settle(window);
        Assert.False(media.IsChecked);
        Assert.False(Sidebar(view).IsVisible);
        Assert.Contains(Texts.T("booru.toolbar.showDetails"), Assert.IsType<string>(ToolTip.GetTip(media)));
        view.SetResultView(BooruResultView.Grid, save: false);
        Settle(window);
        Assert.False(Sidebar(view).IsVisible);
        ContextGestures.Click(media);
        Settle(window);
        Assert.True(media.IsEffectivelyVisible && media.IsChecked == true);
        Assert.True(Sidebar(view).IsEffectivelyVisible);
    });

    // booru-design-final 3.3 "Fokus": the panel's download is a tab stop, so it needs no shortcut knowledge; Esc in the panel
    // keeps it open and returns the focus to the hit or, in the gallery, to the stage (matching Media and Tagging).
    [Fact]
    public void TabReachesThePanelDownloadAndEscapeReturnsToTheHitOrTheStage() => InWindow((harness, model, view, window) =>
    {
        harness.Serve(pages: 1, perPage: 2);
        Search(model, view);
        BooruMediaSidebar sidebar = Sidebar(view);
        Focus(Hit(view, "101"));
        Settle(window);
        Button download = ById<Button>(sidebar, "BooruPanelBooruLoad:101");
        Assert.True(download.Focusable && download.IsTabStop);
        Assert.True(ById<Button>(sidebar, "BooruMediaClose").IsTabStop);
        Assert.True(ById<ToggleButton>(sidebar, "BooruMediaInfo").IsTabStop);
        IFocusManager focus = window.FocusManager!;
        string? reachedPost = null;
        for (int i = 0; i < 80 && reachedPost is null; i++)
        {
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");
            window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Settle(window);
            if (view.CursorPostId is { } cursor && focus.GetFocusedElement() is Button focused
                && sidebar.IsVisualAncestorOf(focused)
                && AutomationProperties.GetAutomationId(focused) == "BooruPanelBooruLoad:" + cursor)
                reachedPost = cursor;
        }
        Assert.NotNull(reachedPost);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Settle(window);
        Assert.True(sidebar.IsVisible);
        Assert.True(Hit(view, reachedPost).IsFocused);

        Assert.True(view.OpenGallery("102"));
        Settle(window);
        Assert.True(sidebar.IsEffectivelyVisible);
        Button galleryDownload = ById<Button>(sidebar, "BooruPanelBooruLoad:102");
        Assert.True(galleryDownload.Focus(NavigationMethod.Tab));
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Settle(window);
        Assert.True(sidebar.IsVisible);
        Assert.Equal(BooruResultView.Gallery, view.ResultView);
        Assert.True(view.Gallery.Stage.IsFocused);
    });

    [Theory]
    [InlineData(AdaptiveMediaDockRules.BottomHeightMinimum)]
    [InlineData(AdaptiveMediaDockRules.BottomHeightDefault)]
    public void NarrowBottomDockKeepsActionsAndSourceTagsReachable(int height) => InWindow((harness, model, view, window) =>
    {
        harness.Serve(pages: 1, perPage: 2);
        view.SetResultView(BooruResultView.Grid, save: false);
        Search(model, view);
        view.RestoreMediaSidebarDock(MediaSidebarPlacement.Bottom, height, manual: true);
        Resize(window, 450);

        BooruMediaSidebar sidebar = Sidebar(view);
        Assert.True(view.IsMediaSidebarAtBottom && sidebar.ShowPreview);
        Assert.True(sidebar.SourceTagsAvailable && sidebar.Tags.IsEffectivelyVisible);
        Assert.Equal((double)height, sidebar.Bounds.Height, precision: 0);
        Rect preview = In(sidebar.PreviewFrameForTests, sidebar);
        Assert.True(preview.Right < In(sidebar.Actions, sidebar).Left);
        AssertReachable(ById<Button>(sidebar, "BooruPanelBooruLoad:101"));
        AssertReachable(ById<Button>(sidebar, "BooruPanelPostActions:101"));
        AssertReachable(SourceTag(sidebar, "blue_eyes"));
        ToggleSourceTags(sidebar);
        Assert.False(sidebar.ShowsSourceTagContent);
        Assert.Null(sidebar.Tags.Content);

        void AssertReachable(Button button)
        {
            BooruComponentDispatcher.WaitUntil(() =>
            {
                button.BringIntoView();
                window.UpdateLayout();
                return window.InputHitTest(In(button, window).Center) is Visual hit
                    && hit.GetSelfAndVisualAncestors().Contains(button);
            }, $"a pointer hit on {AutomationProperties.GetAutomationId(button)}");
        }
    });

    [Theory]
    [InlineData(420, MediaSidebarPlacement.Right)]
    [InlineData(560, MediaSidebarPlacement.Left)]
    [InlineData(630, MediaSidebarPlacement.Right)]
    public void SourceTagsLeadTheSideDockAndTheStageFitsEachAspectRatio(int width, MediaSidebarPlacement placement) =>
        InWindow((harness, model, view, window) =>
        {
            window.PlatformImpl!.Resize(new Size(1440, 800), WindowResizeReason.User);
            var pictures = new Dictionary<string, (int Width, int Height)>
            {
                ["101"] = (108, 288), ["102"] = (288, 108), ["103"] = (108, 108)
            };
            var previews = pictures.ToDictionary(item => item.Key, item => Png(item.Value.Width, item.Value.Height));
            harness.Previews.OnPreview = post => previews[post.PostId];
            harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, page, true, pictures.Keys.Select(id => BooruUiFixtures.Post(id)).ToArray())));
            Search(model, view);
            view.ApplyMediaSidebarWidthForTests(width);
            view.RestoreMediaSidebarDock(placement, AdaptiveMediaDockRules.BottomHeightDefault);
            Settle(window);

            BooruMediaSidebar sidebar = Sidebar(view);
            Assert.Equal(width, sidebar.Bounds.Width);
            Assert.Equal(0, sidebar.ContentScroll.Offset.Y);
            Assert.False(sidebar.Info.IsChecked);
            Assert.False(sidebar.Facts.IsEffectivelyVisible);
            Assert.True(sidebar.TagsOpen && sidebar.Tags.IsEffectivelyVisible);
            AssertNoLocalEditing(sidebar);
            Grid bar = ById<Grid>(sidebar, "BooruMediaActionLine");
            AssertFittedStage("101");
            Rect viewport = In(sidebar.ContentScroll, sidebar);
            Rect actions = In(bar, sidebar);
            Assert.True(actions.Bottom <= In(sidebar.TagsHeader, sidebar).Top);
            Assert.Equal(viewport.Bottom, In(sidebar.Info, sidebar).Top, 0);
            Assert.InRange(In(sidebar.Info, sidebar).Top - In(SourceTag(sidebar, "blue_eyes"), sidebar).Bottom, 0, 8);
            Assert.True(In(sidebar.Info, sidebar).Bottom <= sidebar.Bounds.Height);
            Assert.Empty(sidebar.GetVisualDescendants().OfType<TabControl>());
            Assert.False(ById<TextBlock>(sidebar, "BooruMediaArchiveCount").IsVisible);
            Assert.DoesNotContain(bar.GetVisualDescendants().OfType<Button>(), button =>
                button.Name?.StartsWith("BooruPanelView", StringComparison.Ordinal) == true);
            Button save = ById<Button>(bar, "BooruPanelBooruLoad:101");
            Assert.Contains("primary", save.Classes);
            Assert.Equal(40, bar.Bounds.Height);
            Assert.Equal(32, save.Bounds.Height);
            Assert.InRange(save.Bounds.Width, 88, double.MaxValue);
            Assert.Equal(actions.Right, In(save, sidebar).Right, 0);
            Assert.Equal(((ISolidColorBrush)window.FindResource(window.ActualThemeVariant, "Workspace.Accent")!).Color,
                Assert.IsAssignableFrom<ISolidColorBrush>(save.Background).Color);

            foreach (string id in new[] { "102", "103" })
            {
                ContextGestures.Click(sidebar.Navigation.Next);
                Assert.Equal(id, view.CursorPostId);
                Assert.False(sidebar.Info.IsChecked);
                Assert.True(sidebar.TagsOpen);
                AssertFittedStage(id);
                Assert.Equal(0, sidebar.ContentScroll.Offset.Y);
            }

            void AssertFittedStage(string id)
            {
                BooruComponentDispatcher.Wait(sidebar.PreviewReady);
                Settle(window);
                (int imageWidth, int imageHeight) = pictures[id];
                double aspect = (double)imageWidth / imageHeight;
                double available = sidebar.Bounds.Height - DockStageMetrics.HeaderHeight - MediaStageBar.Height40;
                double details = sidebar.ContentScroll.Bounds.Height + sidebar.Info.Bounds.Height;
                double fullWidth = Math.Max(Math.Ceiling(width / aspect), MediaTagDockPreferences.MinimumStageDefault);
                double expectedHeight = Math.Min(fullWidth, available - details);
                Rect preview = In(sidebar.PreviewFrameForTests, sidebar);
                Assert.InRange(preview.Height, expectedHeight - 1, expectedHeight + 1);
                Assert.Equal(width, preview.Width, precision: 0);
                Assert.InRange(preview.Center.X, width / 2.0 - 1, width / 2.0 + 1);
                Assert.Equal(preview.Bottom, In(bar, sidebar).Top, 0);
            }
        });

    [Theory]
    [InlineData(MediaSidebarPlacement.Bottom)]
    [InlineData(MediaSidebarPlacement.Top)]
    public void HorizontalDockFillsThePictureHeightAndKeepsItsSplitWidth(MediaSidebarPlacement placement) =>
        InWindow((harness, model, view, window) =>
        {
            window.PlatformImpl!.Resize(new Size(1900, 1000), WindowResizeReason.User);
            double? storedWidth = null;
            void RestoreStageWidth() => view.ConfigureMediaSidebarStageWidth(() => storedWidth, width =>
            {
                storedWidth = width;
                return Task.CompletedTask;
            });
            RestoreStageWidth();
            harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("101", rating: BooruRating.Questionable),
                    BooruUiFixtures.Post("102"))));
            Search(model, view);
            view.RestoreMediaSidebarDock(placement, 430);
            Settle(window);

            BooruMediaSidebar sidebar = Sidebar(view);
            Rect picture = In(sidebar.PreviewFrameForTests, sidebar);
            Assert.Equal(430, picture.Height, 0);
            Assert.True(picture.Right < In(sidebar.Actions, sidebar).Left);
            Rect info = In(ById<TextBlock>(sidebar, "BooruMediaBottomInfoHeading"), sidebar), tags = In(sidebar.TagsHeader, sidebar);
            Assert.Equal(info.Top, tags.Top, 0);
            Assert.True(tags.Right < info.Left);
            var groups = Assert.IsType<BooruSidebarTagGroups>(sidebar.Tags.Content);
            Assert.Collection(groups.Children,
                metadata => Assert.Equal("BooruMediaCredits", metadata.Name),
                divider => Assert.Equal(1, Assert.IsType<Border>(divider).Height),
                tagsFlow => Assert.Equal("BooruMediaRemainingTags", tagsFlow.Name));
            Rect creditsArea = In(groups.Children[0], sidebar);
            Rect generalArea = In(groups.Children[2], sidebar);
            Assert.Equal("BooruMediaRatingPill", Assert.IsAssignableFrom<Panel>(groups.Children[0]).Children.Last().Name);
            Assert.True(creditsArea.Bottom < generalArea.Top);
            Assert.Equal(creditsArea.Width, generalArea.Width, 0);
            Rect artist = In(SourceTag(sidebar, "sky"), sidebar);
            Rect generalTag = In(SourceTag(sidebar, "blue_eyes"), sidebar);
            Assert.True(artist.Bottom < generalTag.Top && generalTag.Right < info.Left);
            Assert.False(sidebar.Info.IsEffectivelyVisible);
            Assert.True(sidebar.Facts.IsEffectivelyVisible);
            Assert.Equal(In(sidebar.HeaderRow, sidebar).Center.Y, In(sidebar.Navigation, sidebar).Center.Y, 0);
            Button save = ById<Button>(sidebar, "BooruPanelBooruLoad:101");
            Button preview = ById<Button>(sidebar, "BooruStageEnlarge");
            Assert.InRange(In(save, sidebar.Actions).Right, sidebar.Actions.Bounds.Width - 0.5, sidebar.Actions.Bounds.Width + 0.5);
            Assert.True(In(preview, sidebar).Right <= In(save, sidebar).Left);
            Assert.Equal(Texts.T("settings.save"), Assert.IsType<IconLabel>(save.Content).Text);

            PanelResizeGrip grip = ById<PanelResizeGrip>(sidebar, "BooruMediaStageGrip");
            Assert.True(grip.ResizeKey!(Key.Right));
            Settle(window);
            Assert.Equal(picture.Width + WorkspaceMetrics.Space8, storedWidth!.Value, 0);
            RestoreStageWidth();
            Settle(window);
            Assert.Equal(storedWidth.Value, sidebar.PreviewFrameForTests.Bounds.Width, 0);
            view.SetMediaSidebarLayoutLock(true);
            Assert.False(grip.ResizeKey!(Key.Right));
            Assert.Equal(storedWidth.Value, sidebar.PreviewFrameForTests.Bounds.Width, 0);
        });

    [Fact]
    public void HorizontalDockKeepsTheStageWidthAcrossPreviewAspectsAndSplitsAtItsDetailsThreshold() =>
        InWindow((harness, model, view, window) =>
        {
            double? storedWidth = null;
            view.ConfigureMediaSidebarStageWidth(() => storedWidth, _ => Task.CompletedTask);
            byte[] portrait = Png(89, 100), other = Png(90, 100);
            harness.Previews.OnPreview = post => post.PostId == "101" ? portrait : other;
            BooruPostView Post(string id, int width) => BooruPostView.From(BooruUiFixtures.Post(id).Post with
            {
                Media = BooruUiFixtures.Post(id).Post.Media!.Select(media => media.Role == BooruMediaRole.Preview
                    ? media with { Width = width, Height = 100 } : media).ToArray()
            });
            harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, page, true, Post("101", 89), Post("102", 90))));
            Search(model, view);
            BooruMediaSidebar sidebar = Sidebar(view);

            foreach (var placement in new[] { MediaSidebarPlacement.Bottom, MediaSidebarPlacement.Top })
            foreach (int width in new[] { 960, 1380, 1920, 2560 })
            {
                window.PlatformImpl!.Resize(new Size(width, 860), WindowResizeReason.User);
                view.RestoreMediaSidebarDock(placement, 280);
                SettlePreview(sidebar, window);
                CheckWidth();
                ContextGestures.Click(sidebar.Navigation.Next);
                SettlePreview(sidebar, window);
                Assert.Equal("102", view.CursorPostId);
                CheckWidth();
                ContextGestures.Click(sidebar.Navigation.Previous);
                SettlePreview(sidebar, window);
                Assert.Equal("101", view.CursorPostId);
            }

            window.PlatformImpl!.Resize(new Size(1380, 860), WindowResizeReason.User);
            Settle(window);
            foreach (int detailsWidth in new[] { 623, 624 })
            {
                storedWidth = sidebar.Bounds.Width - 8 - detailsWidth;
                sidebar.RefreshStageWidth();
                Settle(window);
                Assert.Equal(storedWidth.Value, sidebar.PreviewFrameForTests.Bounds.Width);
                Rect tags = In(sidebar.TagsHeader, sidebar);
                Rect info = In(ById<TextBlock>(sidebar, "BooruMediaBottomInfoHeading"), sidebar);
                Assert.Equal(detailsWidth == 624, tags.Top == info.Top);
            }

            void CheckWidth()
            {
                Rect stage = In(sidebar.PreviewFrameForTests, sidebar);
                Assert.Equal(Math.Min(sidebar.Bounds.Width * .4, stage.Height * (4d / 3)), stage.Width, 0);
                Assert.True(stage.Right < In(sidebar.TagsHeader, sidebar).Left);
            }
        });

    [Fact]
    public void SwitchingViewsKeepsInlineTagsAndTheListTagActionIndependent() => InWindow((harness, model, view, window) =>
    {
        view.ResultTagsShown = () => 3;
        harness.Serve(pages: 1, perPage: 1);
        Search(model, view);
        Settle(window);
        BooruMediaSidebar sidebar = Sidebar(view);

        CheckSourceTags();
        Assert.True(sidebar.OpenGallery.IsEffectivelyVisible && sidebar.Info.IsEffectivelyVisible);
        view.ViewToggle.SelectedIndex = 1;
        CheckSourceTags();
        Assert.True(sidebar.OpenGallery.IsEffectivelyVisible);
        view.ViewToggle.SelectedIndex = 2;
        CheckSourceTags();
        Assert.False(sidebar.OpenGallery.IsEffectivelyVisible);

        view.ViewToggle.SelectedIndex = 0;
        Settle(window);
        Assert.True(sidebar.SourceTagsAvailable);
        Assert.NotNull(sidebar.Tags.Content);
        Assert.True(sidebar.OpenGallery.IsEffectivelyVisible);
        PressPointer(window, ById<Button>(Hit(view, "101"), BooruWorkbenchView.ResultTagPrefix + "101:blue_eyes"));
        Assert.Equal("cat blue_eyes", model.Search.View.Input);
        Assert.Equal(1, harness.Search.Requests);

        void CheckSourceTags()
        {
            Settle(window);
            Assert.True(sidebar.SourceTagsAvailable);
            Assert.True(sidebar.ShowsSourceTagContent);
            Assert.True(ById<Button>(sidebar.Tags, "BooruPanelTag:blue_eyes").IsEffectivelyVisible);
        }
    });

    [Fact]
    public void DisclosuresSaveToTheExistingPreferencesAndRestoreWithThePanel() => InWindow((harness, model, view, window) =>
    {
        var closed = new BooruDetailSectionChoices(Info: false, Tags: false);
        Config config = new()
        {
            BooruMediaInfoExpanded = false,
            BooruSourceTagsExpanded = false,
            BooruDetailSections = new() { List = closed, Grid = closed, Gallery = closed }
        };
        int saves = 0;
        view.MediaSidebarSettings = new QuickSettingsHost
        {
            CurrentConfig = () => config,
            SaveAsync = update => { update(config); saves++; return Task.CompletedTask; }
        };
        harness.Serve(pages: 1, perPage: 2);
        Search(model, view);
        BooruMediaSidebar sidebar = Sidebar(view);
        ToggleButton info = sidebar.Info;
        Assert.False(info.IsChecked);
        Assert.False(sidebar.Facts.IsEffectivelyVisible);
        Assert.Contains(CommandCatalog.ShortcutTooltipDisplay("media.sidebar.info", "booru")!,
            Assert.IsType<string>(ToolTip.GetTip(info)));
        ContextGestures.KeyStroke(info, Key.Enter, PhysicalKey.Enter);
        Assert.True(sidebar.Facts.IsEffectivelyVisible);
        ContextGestures.KeyStroke(info, Key.Space, PhysicalKey.Space);
        Assert.False(sidebar.Facts.IsEffectivelyVisible);

        Border hit = Hit(view, "101");
        Focus(hit);
        KeyEventArgs shortcut = KeyPress(Key.I, hit, KeyModifiers.Shift);
        hit.RaiseEvent(shortcut);
        Assert.True(shortcut.Handled);
        Assert.True(sidebar.Facts.IsEffectivelyVisible);
        ContextGestures.Click(info);
        Assert.False(sidebar.Facts.IsEffectivelyVisible);
        Assert.Equal(4, saves);
        Assert.False(config.BooruMediaInfoExpanded);
        Assert.False(config.BooruSourceTagsExpanded);
        ToggleSourceTags(sidebar);
        ContextGestures.Click(info);
        Assert.True(config.BooruMediaInfoExpanded && config.BooruSourceTagsExpanded);
        view.RestoreMediaSidebar(false);
        view.RestoreMediaSidebar(true);
        Settle(window);
        Assert.True(info.IsChecked == true && sidebar.TagsOpen);
        Assert.Equal(6, saves);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreviewContextClickCopiesTheDisplayedHitAndReturnsFocus(bool mac) => InWindow((harness, model, view, window) =>
    {
        harness.Serve(pages: 1, perPage: 2);
        Search(model, view);
        Border hit = Hit(view, "102");
        Focus(hit);
        Focus(ById<TextBox>(view, BooruWorkbenchView.InputName));
        Button picture = ById<Button>(Sidebar(view), "BooruMediaOpenGallery");
        ContextClick.MacOSForTests = mac;
        try
        {
            if (mac) ContextGestures.ControlClick(picture);
            else ContextGestures.RightClick(picture);
            ContextMenu menu = Assert.IsType<ContextMenu>(picture.ContextMenu);
            Assert.True(menu.IsOpen);
            Assert.Single(MenuProbe.Entries(menu), entry => entry.Id == BooruWorkbenchView.MenuCopyLink).Activate();
            BooruComponentDispatcher.WaitUntil(() => harness.Links.Copied.Count > 0, "the link copy action");
            Assert.Equal("https://danbooru.donmai.us/posts/102", Assert.Single(harness.Links.Copied));
            Assert.False(menu.IsOpen);
            Settle(window);
            Assert.True(hit.IsFocused);
            Assert.True(picture.IsEffectivelyVisible);
        }
        finally { ContextClick.MacOSForTests = null; }
    });

    [Fact]
    public void HitAndSidebarMenusUseProviderTagsAndFallBackFromTheOriginalToThePost() => InWindow((harness, model, view, window) =>
    {
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true,
                BooruUiFixtures.Post("101", tags: ["zebra", "blue_eyes"]),
                BooruUiFixtures.Post("102", original: BooruOriginalAccess.Restricted, sample: true, tags: ["sky", "alice"]))));
        Search(model, view);
        Border hit = Hit(view, "101");
        Focus(hit);
        ContextGestures.ShiftF10(hit);
        ContextMenu card = Assert.IsType<ContextMenu>(hit.ContextMenu);
        Assert.Empty(harness.Links.Opened);
        MenuItemById(card, MediaSourceMenu.SearchId + ".saucenao").Command!.Execute(null);
        MenuItemById(card, MediaSourceMenu.CopyId).Command!.Execute(null);
        Assert.Equal("https://saucenao.com/search.php?url=https%3A%2F%2Fcdn.donmai.us%2Foriginal%2F101.png", Assert.Single(harness.Links.Opened));
        Assert.Equal("zebra blue_eyes", Assert.Single(harness.Links.Copied));
        card.Close();

        Focus(Hit(view, "102"));
        Settle(window);
        Button picture = ById<Button>(Sidebar(view), "BooruMediaOpenGallery");
        ContextGestures.RightClick(picture);
        ContextMenu sidebar = Assert.IsType<ContextMenu>(picture.ContextMenu);
        MenuItemById(sidebar, MediaSourceMenu.SearchId + ".saucenao").Command!.Execute(null);
        MenuItemById(sidebar, MediaSourceMenu.CopyId).Command!.Execute(null);
        Assert.Equal("https://saucenao.com/search.php?url=https%3A%2F%2Fdanbooru.donmai.us%2Fposts%2F102", harness.Links.Opened.Last());
        Assert.Equal("sky alice", harness.Links.Copied.Last());
    });

    internal static void ToggleSourceTags(BooruMediaSidebar sidebar)
    {
        bool open = !sidebar.TagsOpen;
        sidebar.TagsHeader.BringIntoView();
        ContextGestures.Settle(TopLevel.GetTopLevel(sidebar)!);
        ContextGestures.Click(sidebar.TagsHeader);
        BooruComponentDispatcher.WaitUntil(() => sidebar.TagsOpen == open
            && sidebar.Tags.IsEffectivelyVisible == open && (!open || sidebar.Tags.Content != null),
            "the inline source tags disclosure");
    }

    internal static void ActivateSidebarAction(BooruMediaSidebar sidebar, string postId, string command)
    {
        string prefix = command switch
        {
            BooruWorkbenchView.MenuCopyLink => "BooruPanel" + BooruWorkbenchView.CopyLinkPrefix,
            BooruWorkbenchView.MenuOpenPost => "BooruPanel" + BooruWorkbenchView.OpenPostPrefix,
            _ => throw new ArgumentOutOfRangeException(nameof(command))
        };
        Button action = ById<Button>(sidebar, prefix + postId);
        if (action.IsEffectivelyVisible)
        {
            Click(action);
            return;
        }
        Button more = ById<Button>(sidebar, "BooruPanelPostActions:" + postId);
        Click(more);
        ContextMenu menu = Assert.IsType<ContextMenu>(more.ContextMenu);
        Assert.Single(MenuProbe.Entries(menu), entry => entry.Id == command).Activate();
        menu.Close();
    }

    private static MenuItem MenuItemById(ItemsControl menu, string id) =>
        Assert.Single(MediaMenuBuilder.MenuItems(menu), item => AutomationProperties.GetAutomationId(item) == id);

    [Fact]
    public void SidebarFollowsTheCursorAndKeepsItsPictureAcrossAListRebuild() => InWindow((harness, model, view, window) =>
    {
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("101"), BooruUiFixtures.Post("102", score: 0))));
        Search(model, view);
        Focus(Hit(view, "101"));
        Hit(view, "101").RaiseEvent(KeyPress(Key.Space, Hit(view, "101")));
        window.UpdateLayout();
        Focus(Hit(view, "102"));
        window.UpdateLayout();

        BooruMediaSidebar sidebar = Sidebar(view);
        Assert.True(sidebar.IsVisible);
        Assert.Equal(Texts.T("booru.ui.post.title", "102"), ById<TextBlock>(sidebar, "BooruMediaTitle").Text);
        ExpandInfo(Sidebar(view), window);
        Assert.Equal("0", Fact<SelectableTextBlock>(sidebar, "BooruMediaScore").Text);
        Assert.Equal("2/2", ById<TextBlock>(view, "BooruItemStepperValue").Text);
        Assert.True(ById<CheckBox>(Hit(view, "101"), "BooruSelect:101").IsChecked);
        Assert.False(ById<CheckBox>(Hit(view, "102"), "BooruSelect:102").IsChecked);
        Image preview = ById<Image>(sidebar, "BooruMediaPreview");
        BooruComponentDispatcher.Wait(Sidebar(view).PreviewReady);
        Bitmap bitmap = Assert.IsAssignableFrom<Bitmap>(preview.Source);
        double wide = ById<Control>(Hit(view, "102"), "BooruPreviewFrame:102").Bounds.Width;

        Resize(window, 900);
        Assert.True(ById<Control>(Hit(view, "102"), "BooruPreviewFrame:102").Bounds.Width < wide);
        view.SetResultView(BooruResultView.Grid, save: false);
        view.SetResultView(BooruResultView.List, save: false);
        window.UpdateLayout();

        Assert.Same(bitmap, preview.Source);
        using MemoryStream encoded = new();
        bitmap.Save(encoded);
        Assert.True(encoded.Length > 0);
    });

    [Theory]
    [InlineData(1001, 1000, 0, 0)]
    [InlineData(1000, 1000, 512, 512)]
    [InlineData(1, 2048, 1, 512)]
    [InlineData(2048, 1, 512, 1)]
    public void FallbackPreviewRespectsTheProfilePixelLimitAndBothDisplayEdges(
        int width, int height, int expectedWidth, int expectedHeight) => InWindow((harness, model, view, window) =>
    {
        Config profile = new() { BooruGalleryMaximumPixels = 1_000_000 };
        view.GalleryMaximumPixels = () => profile.BooruGalleryMaximumPixels;
        harness.Serve(pages: 1, perPage: 1);
        byte[] bytes = Png(width, height);
        harness.Previews.OnPreview = _ => bytes;
        Search(model, view);
        Settle(window);

        Image image = ById<Image>(Sidebar(view), "BooruMediaPreview");
        BooruComponentDispatcher.Wait(Sidebar(view).PreviewReady);
        if (expectedWidth == 0)
            Assert.Null(image.Source);
        else
            Assert.Equal(new PixelSize(expectedWidth, expectedHeight), Assert.IsAssignableFrom<Bitmap>(image.Source).PixelSize);
        Assert.False(Hit(view, "101").IsFocused);
        Assert.Empty(harness.Previews.SampleRequests);
    });

    [Fact]
    public void FiveArrowMovesRequestOneSampleAndKeepFocusOnTheLastHit() => InWindow((harness, model, view, window) =>
    {
        SampleTime time = new(Sidebar(view));
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, Enumerable.Range(101, 6)
                .Select(id => BooruUiFixtures.Post(id.ToString(), sample: true)).ToArray())));
        harness.Previews.OnSample = (_, _) => Task.FromResult<byte[]?>(BooruUiFixtures.Png(44));
        Search(model, view);
        time.Advance(200);
        Assert.Empty(harness.Previews.SampleRequests);
        Assert.Equal(0, time.Scheduled);
        Settle(window);
        Focus(Hit(view, "101"));
        for (int id = 101; id <= 105; ++id)
        {
            Border card = Hit(view, id.ToString());
            Assert.True(card.IsFocused);
            card.RaiseEvent(KeyPress(Key.Down, card));
            if (id < 105) time.Advance(40);
        }
        Assert.True(Hit(view, "106").IsFocused);
        Image image = ById<Image>(Sidebar(view), "BooruMediaPreview");
        BooruComponentDispatcher.Wait(Sidebar(view).PreviewReady);
        var preview = Assert.IsAssignableFrom<Bitmap>(image.Source);
        Button stage = ById<Button>(Sidebar(view), "BooruMediaOpenGallery");
        double height = stage.Bounds.Height;
        time.Advance(199);
        Assert.Empty(harness.Previews.SampleRequests);
        Assert.Same(preview, image.Source);
        time.Advance(1);
        BooruComponentDispatcher.Wait(Sidebar(view).SampleLoad);
        Assert.NotSame(preview, Assert.IsAssignableFrom<Bitmap>(image.Source));
        window.UpdateLayout();
        Assert.Equal(new[] { "106" }, harness.Previews.SampleRequests);
        Assert.Equal(height, stage.Bounds.Height);
        Assert.True(Hit(view, "106").IsFocused);
    });

    [Fact]
    public void ChangingPagesKeepsTheDockInPlaceWhileReleasingTheOldTarget() => InWindow((harness, model, view, window) =>
    {
        TaskCompletionSource<BooruCallResult<BooruResultPage>> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Search.OnSearch = (query, page, _) => page == 2 ? pending.Task : Task.FromResult(
            BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, page, false, BooruUiFixtures.Post("101"))));
        Search(model, view);
        Settle(window);
        var sidebar = Sidebar(view);
        Assert.True(sidebar.IsEffectivelyVisible && sidebar.HasTarget);
        Rect before = sidebar.Bounds;
        Task next = model.Search.GoToPageAsync(2);
        try
        {
            BooruComponentDispatcher.WaitUntil(() => model.Search.View.IsBusy, "waiting for page two");
            Settle(window);
            Assert.True(sidebar.IsEffectivelyVisible);
            Assert.False(sidebar.HasTarget);
            Assert.Equal(before, sidebar.Bounds);
        }
        finally
        {
            pending.TrySetResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page("cat", 2, true, BooruUiFixtures.Post("102"))));
            BooruComponentDispatcher.Wait(next);
        }
        Settle(window);
        Assert.True(sidebar.IsEffectivelyVisible && sidebar.HasTarget);
    });

    [Fact]
    public void ClosedRestoredAndNewPagesDoNotStartSamplesAndClosingCancelsTheActiveOne() => InWindow((harness, model, view, window) =>
    {
        SampleTime time = new(Sidebar(view));
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, page == 2, BooruUiFixtures.Post("101", sample: true), BooruUiFixtures.Post("102", sample: true))));
        Search(model, view);
        Button toggle = ById<Button>(view, "BooruMediaToggle");
        Click(toggle);
        Focus(Hit(view, "102"));
        time.Advance(200);
        Assert.Empty(harness.Previews.SampleRequests);
        Assert.Equal(0, time.Scheduled);
        Click(toggle);

        int original = Assert.IsType<int>(view.SearchTabs.ActiveId);
        int copied = view.SearchTabs.Add(copyCurrent: true);
        Assert.NotEqual(original, copied);
        Assert.True(view.SearchTabs.Select(original));
        Settle(window);
        Assert.Equal(Texts.T("booru.ui.post.title", "102"), ById<TextBlock>(Sidebar(view), "BooruMediaTitle").Text);
        time.Advance(200);
        Assert.Empty(harness.Previews.SampleRequests);
        Assert.Equal(0, time.Scheduled);
        BooruComponentDispatcher.Wait(model.Search.GoToPageAsync(2));
        Settle(window);
        time.Advance(200);
        Assert.Empty(harness.Previews.SampleRequests);
        Assert.Equal(0, time.Scheduled);

        TaskCompletionSource canceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Previews.OnSample = async (_, token) =>
        {
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { canceled.TrySetResult(); }
            return null;
        };
        Focus(Hit(view, "101"));
        time.Advance(200);
        BooruComponentDispatcher.WaitUntil(() => harness.Previews.SampleRequests.Count == 1, "an active sample");
        Task activeLoad = Sidebar(view).SampleLoad;
        Click(toggle);
        BooruComponentDispatcher.Wait(canceled.Task);
        BooruComponentDispatcher.Wait(activeLoad);
        Assert.Equal(new[] { "101" }, harness.Previews.SampleRequests);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LeavingATabCancelsItsSampleAndALateReplyKeepsTheOtherSearchImage(bool viaWatchers) =>
        InWindow((harness, model, view, window) =>
        {
            BooruMediaSidebar sidebar = Sidebar(view);
            SampleTime time = new(sidebar);
            harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("101", sample: true))));
            Search(model, view);
            int original = Assert.IsType<int>(view.SearchTabs.ActiveId);
            int copied = view.SearchTabs.Add(copyCurrent: true);
            Assert.NotEqual(original, copied);
            Assert.True(view.SearchTabs.Select(original));
            Settle(window);

            TaskCompletionSource<CancellationToken> entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource canceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<byte[]?> lateReply = new(TaskCreationOptions.RunContinuationsAsynchronously);
            byte[] nextSample = Png(56, 28);
            harness.Previews.OnSample = async (_, token) =>
            {
                if (!entered.TrySetResult(token)) return nextSample;
                using var registration = token.Register(() => canceled.TrySetResult());
                return await lateReply.Task; // Model a port that replies even after cancellation.
            };

            try
            {
                Focus(Hit(view, "101"));
                time.Advance(200);
                CancellationToken firstToken = BooruComponentDispatcher.Wait(entered.Task);
                Task firstLoad = sidebar.SampleLoad;
                Assert.False(firstToken.IsCancellationRequested);
                Assert.Equal("101", Assert.Single(harness.Previews.SampleRequests));

                if (viaWatchers) view.ShowWatchers();
                else Assert.True(view.SearchTabs.Select(copied));
                BooruComponentDispatcher.Wait(canceled.Task);
                Assert.True(firstToken.IsCancellationRequested);

                if (viaWatchers)
                {
                    view.CloseWatchers();
                    Assert.True(view.SearchTabs.Select(copied));
                }
                Settle(window);
                time.Advance(200);
                Assert.Equal("101", Assert.Single(harness.Previews.SampleRequests));
                Image image = ById<Image>(sidebar, "BooruMediaPreview");
                BooruComponentDispatcher.Wait(sidebar.PreviewReady);
                Bitmap preview = Assert.IsAssignableFrom<Bitmap>(image.Source);
                Focus(Hit(view, "101"));
                time.Advance(200);
                BooruComponentDispatcher.Wait(sidebar.SampleLoad);
                Bitmap sample = Assert.IsAssignableFrom<Bitmap>(image.Source);
                Assert.NotSame(preview, sample);
                Assert.Equal(new PixelSize(56, 28), sample.PixelSize);

                lateReply.SetResult(Png(24, 48));
                BooruComponentDispatcher.Wait(firstLoad);
                Assert.Same(sample, image.Source);
                Assert.Equal(new[] { "101", "101" }, harness.Previews.SampleRequests);
            }
            finally { lateReply.TrySetResult(null); }
        });

    [Fact]
    public void SidebarCommandsActOnlyOnItsHitAndMatchTheCardAfterSaving() => InWindow((harness, model, view, window) =>
    {
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("101"), BooruUiFixtures.Post("102", rating: BooruRating.Explicit))));
        List<string> shown = new();
        view.ShowInMedia = (identity, _) => { shown.Add(identity.PostId); return Task.FromResult(true); };
        Search(model, view);
        Focus(Hit(view, "101"));
        Hit(view, "101").RaiseEvent(KeyPress(Key.Space, Hit(view, "101")));
        Settle(window);
        BooruMediaSidebar sidebar = Sidebar(view);
        ExpandInfo(sidebar, window);
        Button stale = ById<Button>(sidebar, "BooruPanelBooruLoad:101");
        Focus(Hit(view, "102"));
        Settle(window);
        Assert.True(sidebar.Facts.IsEffectivelyVisible);
        Click(stale);
        Assert.Empty(harness.Queue.Loads);

        ActivateSidebarAction(sidebar, "102", BooruWorkbenchView.MenuOpenPost);
        ActivateSidebarAction(sidebar, "102", BooruWorkbenchView.MenuCopyLink);
        Assert.Equal("https://danbooru.donmai.us/posts/102", Assert.Single(harness.Links.Opened));
        Assert.Equal("https://danbooru.donmai.us/posts/102", Assert.Single(harness.Links.Copied));
        harness.Queue.OnLoad = (post, _) =>
        {
            harness.Queue.States[post.PostId] = BooruLocalState.Loaded;
            return Task.FromResult(new BooruLoadResult(BooruLoadStatus.AlreadyLoaded));
        };
        ExpandInfo(sidebar, window);
        string? ratingBeforeSave = ById<SelectableTextBlock>(sidebar.Tags, "BooruMediaRating").Text;
        string? scoreBeforeSave = Fact<SelectableTextBlock>(sidebar, "BooruMediaScore").Text;
        string? tagsBeforeSave = AutomationProperties.GetName(sidebar.TagsHeader);
        ContextGestures.Click(sidebar.Info);
        Assert.False(sidebar.Facts.IsEffectivelyVisible);
        Click(ById<Button>(sidebar, "BooruPanelBooruLoad:102"));
        BooruComponentDispatcher.WaitUntil(() => model.Search.View.Rows[1].Load == BooruRowLoad.AlreadyLoaded
            && sidebar.GetVisualDescendants().OfType<Button>().Any(button => button.Name == "BooruPanelBooruShowInMedia:102"), "the saved hit");
        Assert.Equal(("102", BooruLoadOrigin.Search), Assert.Single(harness.Queue.Loads));
        Settle(window);
        Assert.True(ById<Button>(Hit(view, "102"), "BooruShowInMedia:102").IsEnabled);
        // Tom, 25.11. 14:48: no local rating, tag count or tag editor in the Booru sidebar, saved or not.
        AssertNoLocalEditing(sidebar);
        ExpandInfo(sidebar, window);
        Assert.Equal(ratingBeforeSave, ById<SelectableTextBlock>(sidebar.Tags, "BooruMediaRating").Text);
        Assert.Equal(scoreBeforeSave, Fact<SelectableTextBlock>(sidebar, "BooruMediaScore").Text);
        Assert.Equal(tagsBeforeSave, AutomationProperties.GetName(sidebar.TagsHeader));
        Button archive = ById<Button>(sidebar, "BooruPanelBooruShowInMedia:102");
        Assert.True(archive.IsEffectivelyVisible);
        Click(archive);
        Assert.Equal("102", Assert.Single(shown));
    });

    [Fact]
    public void SwitchingBetweenSearchAndWatchersKeepsTabFocusWithTheTopDock() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 1, perPage: 3);
        using BooruPage page = new(harness.Services);
        BooruWorkbenchView view = page.View;
        view.RestoreMediaSidebar(open: true);
        view.SetResultView(BooruResultView.Grid, save: false);
        Window window = new() { Content = page, Width = 1840, Height = 920 };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            Search(page.Model, view);
            view.ApplyMediaSidebarPlacement(MediaSidebarPlacement.Top);
            ContextGestures.Settle(window);
            Assert.IsType<Grid>(view.Header.Parent);
            TabItem search = Assert.IsType<TabItem>(view.Tabs.SelectedItem);
            Focus(ById<Button>(view, BooruWorkbenchView.OpenWatchersName));
            view.ShowWatchers();
            ContextGestures.Settle(window);
            TabItem watchers = Assert.IsType<TabItem>(view.Tabs.SelectedItem);
            Assert.True(view.IsWatchersTabSelected);
            Assert.IsAssignableFrom<Decorator>(view.Header.Parent);
            Assert.Same(watchers, window.FocusManager!.GetFocusedElement());

            window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
            window.KeyRelease(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
            ContextGestures.Settle(window);
            Assert.Same(search, view.Tabs.SelectedItem);
            Assert.Same(search, window.FocusManager.GetFocusedElement());
            Assert.IsType<Grid>(view.Header.Parent);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void SidebarLinksFollowTheInstanceWhenBothSourcesReturnTheSamePostId() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        BooruPostView post = BooruUiFixtures.Post("42", preview: false);
        BooruPostView otherPost = BooruPostView.From(post.Post with { PostUrl = new("https://other.test/posts/42") }, "other");
        FakeBooruSearchPort other = new() { InstanceId = "other", ProviderName = "Other Danbooru" };
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, post)));
        other.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, otherPost)));
        BooruWorkbenchServices services = new(other, harness.Queue, harness.Watchers, harness.Previews, harness.Clock);
        using BooruPage page = new(harness.Services, [harness.Services, services]);
        BooruWorkbenchView view = page.View;
        view.RestoreMediaSidebar(open: true);
        Window window = new() { Content = page, Width = 1840, Height = 920 };
        try
        {
            window.Show();
            BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(page.Model.Search, "cat"));
            Settle(window);
            BooruMediaSidebar sidebar = Sidebar(view);
            Assert.True(sidebar.IsEffectivelyVisible);
            view.ApplyMediaSidebarWidthForTests(320);
            Settle(window);
            Button oldMenuButton = ById<Button>(sidebar, "BooruPanelPostActions:42");
            ActivateSidebarAction(sidebar, "42", BooruWorkbenchView.MenuOpenPost);
            ActivateSidebarAction(sidebar, "42", BooruWorkbenchView.MenuCopyLink);
            Click(oldMenuButton);
            ContextMenu oldMenu = Assert.IsType<ContextMenu>(oldMenuButton.ContextMenu);
            MenuItem[] staleLinks = oldMenu.Items.OfType<MenuItem>().Where(item => AutomationProperties.GetAutomationId(item)
                is BooruWorkbenchView.MenuOpenPost or BooruWorkbenchView.MenuCopyLink).ToArray();
            Assert.Equal(2, staleLinks.Length);

            ComboBox picker = ById<ComboBox>(view, "BooruSourcePicker");
            picker.SelectedItem = picker.Items.OfType<ComboBoxItem>().Single(item => ReferenceEquals(item.Tag, other));
            BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(page.Model.Search, "cat"));
            Settle(window);
            Assert.Equal(otherPost.Identity, Assert.Single(page.Model.Search.View.Rows).Post.Identity);
            Assert.True(sidebar.IsEffectivelyVisible);
            Assert.True(ById<Button>(sidebar, "BooruPanelBooruLoad:42").IsEffectivelyEnabled);
            Assert.False(oldMenu.IsOpen);
            Assert.All(staleLinks, item => Assert.False(item.Command!.CanExecute(null)));
            Assert.Equal("https://danbooru.donmai.us/posts/42", Assert.Single(harness.Links.Opened));
            Assert.Equal("https://danbooru.donmai.us/posts/42", Assert.Single(harness.Links.Copied));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void SidebarOmitsUnknownRatingAndMissingScoreAndTagClicksOnlyEditTheDraft() => InWindow((harness, model, view, window) =>
    {
        BooruPost post = BooruUiFixtures.Post("101", rating: BooruRating.Unknown, rawRating: "").Post;
        BooruPostView row = BooruPostView.From(post with { Score = null, Fields = post.Fields & ~BooruFieldPresence.Score });
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, row)));
        view.SetResultView(BooruResultView.Grid, save: false);
        Search(model, view);
        Settle(window);
        ExpandInfo(Sidebar(view), window);
        Control facts = Sidebar(view).Facts;
        Assert.DoesNotContain(Sidebar(view).GetVisualDescendants(), control => control is Control item
            && AutomationProperties.GetAutomationId(item) == "BooruMediaRating");
        Assert.DoesNotContain(facts.GetVisualDescendants(), control => control is Control item
            && AutomationProperties.GetAutomationId(item) == "BooruMediaScore");

        BooruMediaSidebar sidebar = Sidebar(view);
        sidebar.ShowFacts(false);
        Focus(Hit(view, "101"));
        ContextGestures.Click(SourceTag(sidebar, "blue_eyes"));
        Assert.Contains("blue_eyes", model.Search.View.Input.Split(' '));
        Assert.True(Hit(view, "101").IsFocused);
        ContextGestures.Click(SourceTag(sidebar, "blue_eyes"), modifiers: RawInputModifiers.Alt);
        Assert.Equal("cat -blue_eyes", model.Search.View.Input);
        Assert.True(Hit(view, "101").IsFocused);

        ContextGestures.Click(SourceTag(sidebar, "sky"), modifiers: RawInputModifiers.Alt);
        // DanbooruTagQuery.MaximumTagTerms limits the draft to two tag terms.
        Assert.Equal("cat -blue_eyes", model.Search.View.Input);
        Assert.True(Hit(view, "101").IsFocused);

        Button blueEyes = SourceTag(sidebar, "blue_eyes");
        ContextGestures.KeyStroke(blueEyes, Key.Space, PhysicalKey.Space);
        Assert.Equal("cat blue_eyes", model.Search.View.Input);
        Assert.True(Hit(view, "101").IsFocused);
        Assert.Equal(1, harness.Search.Requests);
        Assert.Empty(harness.Previews.SampleRequests);
    });

    [Fact]
    public void TypingAnUnrelatedWordPreservesSourceTagButtonsUntilSelectionChanges() =>
        InWindow((harness, model, view, window) =>
        {
            harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("101"))));
            view.SetResultView(BooruResultView.Grid, save: false);
            Search(model, view);
            Settle(window);
            BooruMediaSidebar sidebar = Sidebar(view);
            Button original = SourceTag(sidebar, "blue_eyes");
            model.Search.SetInput("cat blu");
            Settle(window);
            Assert.Same(original, SourceTag(sidebar, "blue_eyes"));
            model.Search.SetInput("cat blue_eyes");
            Settle(window);
            Assert.NotSame(original, SourceTag(sidebar, "blue_eyes"));
        });

    [Theory]
    [InlineData("cat", "blue_eyes", "cat blue_eyes")]
    [InlineData("cat -blue_eyes", "sky", "cat -blue_eyes")]
    public void FirstTagClickReturnsToTheHitWithoutRequestingASample(string draft, string tag, string expectedDraft) =>
        InWindow((harness, model, view, window) =>
        {
            BooruMediaSidebar sidebar = Sidebar(view);
            SampleTime time = new(sidebar);
            harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("101", sample: true))));
            view.SetResultView(BooruResultView.Grid, save: false);
            Search(model, view);
            model.Search.SetInput(draft);
            Settle(window);
            Assert.Null(view.CursorPostId);

            ContextGestures.Click(SourceTag(sidebar, tag));

            Assert.True(Hit(view, "101").IsFocused);
            Assert.Equal("101", view.CursorPostId);
            // DanbooruTagQuery.MaximumTagTerms limits the draft to two tag terms.
            Assert.Equal(expectedDraft, model.Search.View.Input);
            time.Advance(200);
            BooruComponentDispatcher.Wait(sidebar.SampleLoad);
            Assert.Empty(harness.Previews.SampleRequests);
            Assert.Equal(1, harness.Search.Requests);
        });

    [Fact]
    public void HeaderAndActionsKeepTheStageMeasurements() => InWindow((harness, model, view, window) =>
    {
        harness.Serve(pages: 1, perPage: 1);
        Search(model, view);
        Assert.True(view.OpenGallery("101"));
        Settle(window);
        BooruMediaSidebar sidebar = Sidebar(view);
        foreach (double height in new[] { 28d, 32d })
        {
            sidebar.Resources[WorkspaceTokens.SizeControl] = height;
            Settle(window);

            AssertDetailHeader(sidebar, height);
            Assert.False(sidebar.Navigation.IsEffectivelyVisible);
            Assert.Equal(32, sidebar.TagsHeader.Bounds.Height);
            Assert.Equal(40, sidebar.Actions.Bounds.Height);
            Button[] buttons = sidebar.Actions.Children.OfType<Button>().Where(button => button.IsEffectivelyVisible).ToArray();
            Assert.NotEmpty(buttons);
            Assert.All(buttons, button => Assert.Equal(32, button.Bounds.Height));
            Assert.True(In(sidebar.Actions, sidebar).Bottom <= In(sidebar.Info, sidebar).Top);
        }
    });

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("ru")]
    public void SavedPostsShowAnInlineArchiveLinkAndKeepSecondaryActions(string language) =>
        InWindow((harness, model, view, window) =>
        {
            string previousLanguage = Texts.Language;
            try
            {
                Texts.SetLanguage(language);
                view.SetResultView(BooruResultView.List, save: false);
                view.ShowInMedia = (_, _) => Task.FromResult(true);
                view.FindSimilar = (_, _) => Task.FromResult(true);
                harness.Serve(pages: 1, perPage: 1);
                harness.Queue.States["101"] = BooruLocalState.Loaded;
                Search(model, view);
                BooruMediaSidebar sidebar = Sidebar(view);
                BooruComponentDispatcher.WaitUntil(() => sidebar.GetVisualDescendants().OfType<Button>()
                    .Any(button => button.Name == "BooruPanelBooruShowInMedia:101"), "the saved hit");
                foreach (int width in new[] { 360, 480, 660 })
                {
                    view.ApplyMediaSidebarWidthForTests(width);
                    Settle(window);
                    Assert.Equal(width, sidebar.Bounds.Width);
                    Button archive = ById<Button>(sidebar, "BooruPanelBooruShowInMedia:101");
                    Assert.True(archive.IsEffectivelyVisible && archive.IsEnabled);
                    Assert.Equal(Texts.T("booru.panel.saved"), Assert.IsType<IconLabel>(archive.Content).Text);
                    TextBlock count = ById<TextBlock>(sidebar, "BooruMediaArchiveCount");
                    Assert.True(count.IsEffectivelyVisible);
                    Assert.Equal(Texts.T("booru.panel.archiveFile"), count.Text);
                    ExpandInfo(sidebar, window);
                    Assert.True(ById<Button>(sidebar, "BooruMediaArchiveLink").IsEffectivelyVisible);
                    Assert.False(count.IsEffectivelyVisible);
                    sidebar.ShowFacts(false);
                    Assert.DoesNotContain(sidebar.Actions.Children, button => button.Name == "BooruPanelBooruLoad:101");
                    Assert.Empty(sidebar.GetVisualDescendants().OfType<TabControl>());
                    Button more = ById<Button>(sidebar, "BooruPanelPostActions:101");
                    Click(more);
                    ContextMenu menu = Assert.IsType<ContextMenu>(more.ContextMenu);
                    Assert.True(MenuItemById(menu, BooruWorkbenchView.MenuFindSimilar).IsEnabled);
                    menu.Close();
                }
            }
            finally { Texts.SetLanguage(previousLanguage); }
        });

    [Fact]
    public void AStoredOriginalWithoutAMediaRouteShowsADisabledSavedButton() =>
        InWindow((harness, model, view, window) =>
        {
            harness.Serve(pages: 1, perPage: 1);
            harness.Queue.States["101"] = BooruLocalState.Loaded;
            Search(model, view);
            BooruMediaSidebar sidebar = Sidebar(view);
            BooruComponentDispatcher.WaitUntil(() => sidebar.Actions.Children.Any(child =>
                child.Name == "BooruPanelBooruShowInMedia:101"), "the saved state without a Media route");
            Button saved = ById<Button>(sidebar, "BooruPanelBooruShowInMedia:101");
            Assert.Equal(Texts.T("booru.panel.saved"), Assert.IsType<IconLabel>(saved.Content).Text);
            Assert.False(saved.IsEnabled);
            Assert.Equal(MediaMenuReasons.Unavailable, ToolTip.GetTip(saved));
            ExpandInfo(sidebar, window);
            Assert.False(ById<Button>(sidebar, "BooruMediaArchiveLink").IsEnabled);
            Assert.Empty(harness.Queue.Loads);
        });

    [Theory]
    [InlineData("de")]
    [InlineData("ru")]
    public void SidebarKeepsAFullActionRowAndEnoughResultsWidth(string language) => InWindow((harness, model, view, window) =>
    {
        Texts.SetLanguage(language);
        harness.Serve(pages: 1, perPage: 2);
        Search(model, view);
        view.RestoreMediaSidebarDock(MediaSidebarPlacement.Right, Config.BooruMediaSidebarDockHeightDefault);
        foreach (BooruResultView mode in new[] { BooruResultView.List, BooruResultView.Grid })
        {
            view.SetResultView(mode, save: false);
            // The default of the shared media panel width (360 DIP); Tom, 26.11.: “nicht draggable, also immer gleiche Größe … mehr wie
            // die anderen”, so the width comes from the shared setting and the handle (see the handle tests below).
            foreach (int width in new[] { 900, 1152, 1840 })
            {
                Resize(window, width);
                BooruMediaSidebar sidebar = Sidebar(view);
                Assert.True(sidebar.IsVisible);
                Assert.Equal(360, sidebar.Bounds.Width);
                ScrollViewer results = ById<ScrollViewer>(view, "BooruResultScroll");
                Assert.True(results.Viewport.Width >= 480);
                Assert.True(results.Extent.Width <= results.Viewport.Width + 1);
                Grid actions = sidebar.Actions;
                Button[] buttons = actions.Children.OfType<Button>().Where(button => button.IsEffectivelyVisible).ToArray();
                Assert.Contains(buttons, button => button.Name == "BooruPanelBooruLoad:101");
                Assert.All(buttons, button =>
                {
                    Assert.True(button.IsEffectivelyVisible);
                    Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)));
                    Assert.Equal(In(buttons[0], actions).Y, In(button, actions).Y);
                    Assert.InRange(In(button, actions).Right, 0, actions.Bounds.Width);
                });
                Assert.Contains("primary", buttons[^1].Classes);
            }
        }
        // Inline down to 728 DIP of page width (480 hits + 8 + the smallest panel of 240).
        Resize(window, 800);
        Assert.True(Sidebar(view).IsVisible);
        Assert.False(view.IsMediaSidebarAtBottom);
        view.RestoreMediaSidebarDock(MediaSidebarPlacement.Auto, Config.BooruMediaSidebarDockHeightDefault);
        foreach (BooruResultView mode in new[] { BooruResultView.List, BooruResultView.Grid })
        {
            view.SetResultView(mode, save: false);
            window.PlatformImpl!.Resize(new Size(960, 700), WindowResizeReason.User);
            Settle(window);
            Assert.True(view.IsMediaSidebarShown && view.IsMediaSidebarAtBottom);
            Resize(window, 1380);
            Assert.True(view.IsMediaSidebarShown && !view.IsMediaSidebarAtBottom);
        }
        // Below 728 DIP the panel docks at the bottom via the shared adaptive dock rule.
        Resize(window, 700);
        Assert.True(Sidebar(view).IsVisible);
        Assert.True(view.IsMediaSidebarAtBottom);
        Resize(window, 1152);
        Assert.False(view.IsMediaSidebarAtBottom);
        Assert.True(Sidebar(view).IsVisible);
        view.SetResultView(BooruResultView.Gallery, save: false);
        Settle(window);
        Assert.True(Sidebar(view).IsVisible);
        Assert.True(ById<Button>(view, "BooruMediaToggle").IsVisible);
    });

    // Tom, 26.11.: “Booru-Sidebar ist nicht draggable, also immer gleiche Größe”; it now shares the media panel width with Media and Tagging.
    [Fact]
    public void DraggingTheHandleResizesSavesAndSharesTheWidth() => InWindow((harness, model, view, window) =>
    {
        List<int> saved = new();
        int shared = Config.MediaPanelWidthDefault;
        view.ReadMediaSidebarWidth = () => shared;
        view.SaveMediaSidebarWidth = width =>
        {
            saved.Add(width);
            shared = width;
        };
        harness.Serve(pages: 1, perPage: 2);
        Search(model, view);
        BooruMediaSidebar sidebar = Sidebar(view);
        Assert.Equal(360, sidebar.Bounds.Width);
        string? title = ById<TextBlock>(sidebar, "BooruMediaTitle").Text;
        int samples = harness.Previews.SampleRequests.Count;

        DragHandle(window, view, -96);
        Assert.Equal(456, sidebar.Bounds.Width);
        Assert.Equal(new[] { 456 }, saved);
        Assert.True(ById<ScrollViewer>(view, "BooruResultScroll").Viewport.Width >= 480);
        Assert.Equal(title, ById<TextBlock>(sidebar, "BooruMediaTitle").Text);
        Assert.Equal(samples, harness.Previews.SampleRequests.Count);

        DragHandle(window, view, to: 10);
        Assert.Equal(Config.MediaPanelWidthMaximum, sidebar.Bounds.Width);
        Assert.Equal(Config.MediaPanelWidthMaximum, saved[^1]);
        Assert.True(ById<ScrollViewer>(view, "BooruResultScroll").Viewport.Width >= 480);
        DragHandle(window, view, to: window.Bounds.Width - 10);
        Assert.Equal(Config.MediaPanelWidthMinimum, sidebar.Bounds.Width);
        Assert.Equal(Config.MediaPanelWidthMinimum, saved[^1]);
        Assert.Equal(3, saved.Count);

        // A width chosen in Media, Tagging or the settings arrives when the page is shown again.
        shared = 500;
        view.IsVisible = false;
        view.IsVisible = true;
        Settle(window);
        Assert.Equal(500, sidebar.Bounds.Width);
        Assert.Equal(3, saved.Count);
        Assert.Equal(samples, harness.Previews.SampleRequests.Count);
    });

    [Fact]
    public void WideBooruSidebarPreservesTheNarrowChoiceAndFocusedHit() => InWindow((harness, model, view, window) =>
    {
        Config profile = new() { BooruMediaSidebar = false };
        List<(bool Open, bool ClosedWide)> saved = [];
        Resize(window, 1380);
        harness.Serve(pages: 1, perPage: 3);
        Search(model, view);
        view.ConfigureWideSidebar(profile, (open, closed) => saved.Add((open, closed)));
        view.RestoreMediaSidebar(false);
        At(1599, false);
        Focus(Hit(view, "102"));
        At(1600, true);
        Assert.True(Hit(view, "102").IsKeyboardFocusWithin);
        Assert.Equal("102", view.CursorPostId);
        At(1568, true);
        At(1567, false);
        At(1600, true);
        Assert.Empty(saved);
        Click(ById<Button>(Sidebar(view), "BooruMediaClose"));
        Settle(window);
        Assert.Equal((false, true), Assert.Single(saved));
        Config restarted = JsonSerializer.Deserialize(JsonSerializer.Serialize(profile, ConfigJsonContext.Default.Config),
            ConfigJsonContext.Default.Config)!;
        Assert.True(restarted.BooruMediaSidebarClosedWide);
        view.ConfigureWideSidebar(restarted, (open, closed) => saved.Add((open, closed)));
        At(1567, false);
        At(1600, false);
        view.ApplyMediaSidebarPlacement(MediaSidebarPlacement.Bottom);
        Click(ById<Button>(view, "BooruMediaToggle"));
        Settle(window);
        Assert.Equal((true, false), saved[^1]);
        Assert.True(view.IsMediaSidebarShown && view.IsMediaSidebarAtBottom);
        Click(ById<Button>(view, "BooruMediaToggle"));
        At(1700, false);
        Assert.Equal((false, false), saved[^1]);
        view.ApplyMediaSidebarPlacement(MediaSidebarPlacement.Left);
        At(1700, true);
        At(1567, false);

        void At(int width, bool open)
        {
            window.PlatformImpl!.Resize(new Size(width, 920), WindowResizeReason.Application);
            Settle(window);
            Settle(window);
            Assert.Equal(width, view.Bounds.Width, 0);
            Assert.Equal(open, view.IsMediaSidebarShown);
        }
    });

    [Fact]
    public void NarrowWindowShrinksThenHidesAndKeepsTheSavedWidth() => InWindow((harness, model, view, window) =>
    {
        List<int> saved = new();
        view.ReadMediaSidebarWidth = () => 600;
        view.SaveMediaSidebarWidth = saved.Add;
        harness.Serve(pages: 1, perPage: 2);
        Search(model, view);
        BooruMediaSidebar sidebar = Sidebar(view);
        Panel column = Assert.IsAssignableFrom<Panel>(sidebar.Parent);
        Grid layout = Assert.IsType<Grid>(column.Parent);
        Resize(window, 1840);
        Assert.Equal(600, sidebar.Bounds.Width);

        view.RestoreMediaSidebarDock(MediaSidebarPlacement.Right, Config.BooruMediaSidebarDockHeightDefault);
        Resize(window, 1000);
        Assert.True(sidebar.IsVisible);
        double room = layout.Bounds.Width - 480 - PanelResizeGrip.DockGap;
        Assert.True(room < 600, $"room {room}");
        Assert.InRange(sidebar.Bounds.Width, room - 0.5, room + 0.5);
        Assert.True(ById<Control>(view, "BooruResultScroll").Bounds.Width >= 480 - 0.5);
        GridSplitter handle = ById<GridSplitter>(view, "BooruMediaHandle");
        Assert.True(handle.Focus());
        handle.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Tab, Source = handle });
        Settle(window);
        Assert.Empty(saved);

        view.RestoreMediaSidebarDock(MediaSidebarPlacement.Auto, Config.BooruMediaSidebarDockHeightDefault);
        // Below 728 DIP on a tall window: the sidebar docks at the bottom under full-width hits with a horizontal grip.
        Resize(window, 700);
        Assert.True(sidebar.IsVisible);
        Assert.True(view.IsMediaSidebarAtBottom);
        Assert.True(handle.IsVisible);
        Assert.Equal(Orientation.Horizontal, Assert.IsType<PanelResizeGrip>(handle).Orientation);
        Assert.True(ById<Control>(view, "BooruResultScroll").Bounds.Width >= layout.Bounds.Width - 1);
        Assert.True(In(ById<Control>(view, "BooruResultScroll"), layout).Bottom <= In(sidebar, layout).Top + 1);
        Assert.True(ById<ToggleButton>(view, "BooruMediaToggle").IsChecked);

        // When height is also too short for the bottom dock, the sidebar hides and returns focus from the handle to the hit.
        Assert.True(handle.Focus());
        window.PlatformImpl!.Resize(new Size(700, 420), WindowResizeReason.User);
        Settle(window);
        Assert.False(sidebar.IsVisible);
        Assert.False(handle.IsVisible);
        Assert.True(view.IsMediaSidebarCollapsedByHeight);
        Assert.True(Hit(view, "101").IsFocused);
        Assert.True(ById<ToggleButton>(view, "BooruMediaToggle").IsChecked);

        window.PlatformImpl!.Resize(new Size(1840, 920), WindowResizeReason.User);
        Settle(window);
        Assert.True(sidebar.IsVisible);
        Assert.False(view.IsMediaSidebarAtBottom);
        Assert.True(handle.IsVisible);
        Assert.Equal(600, sidebar.Bounds.Width);
        Assert.Empty(saved);
    });

    [Fact]
    public void HandleHasNameTipAndArrowKeys() => InWindow((harness, model, view, window) =>
    {
        List<int> saved = new();
        view.SaveMediaSidebarWidth = saved.Add;
        harness.Serve(pages: 1, perPage: 2);
        Search(model, view);
        BooruMediaSidebar sidebar = Sidebar(view);
        GridSplitter handle = ById<GridSplitter>(view, "BooruMediaHandle");
        string resize = Texts.T("media.panel.resize");
        Assert.Equal(resize, AutomationProperties.GetName(handle));
        Assert.Equal(resize, ToolTip.GetTip(handle));
        Assert.True(handle.IsVisible);
        Assert.True(handle.Focusable);
        Assert.True(handle.Focus());

        KeyEventArgs left = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Left, Source = handle };
        handle.RaiseEvent(left);
        Assert.True(left.Handled);
        Settle(window);
        Assert.True(sidebar.Bounds.Width > 360, $"width {sidebar.Bounds.Width}");
        Assert.Empty(saved);
        handle.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Left, Source = handle });
        Settle(window);
        Assert.Equal((int)Math.Round(sidebar.Bounds.Width), Assert.Single(saved));

        view.SetResultView(BooruResultView.Gallery, save: false);
        Settle(window);
        Assert.True(handle.IsEffectivelyVisible && handle.Focusable);
        Assert.Equal(saved[0], (int)Math.Round(sidebar.Bounds.Width));
        view.SetResultView(BooruResultView.List, save: false);
        Settle(window);
        Assert.True(handle.IsVisible);
        sidebar.Close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.False(sidebar.IsVisible);
        Assert.False(handle.IsVisible);
        Assert.Single(saved);
    });

    [Fact]
    public void AViewWithoutAWindowCreatesNoHandle() => BooruComponentDispatcher.Run(() =>
    {
        BooruUiHarness harness = new();
        using BooruWorkbenchModel model = new(harness.Services);
        using BooruWorkbenchView view = new(model, ownsModel: false);
        view.RestoreMediaSidebar(open: true);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(view.GetLogicalDescendants().OfType<GridSplitter>());
    });

    private static void DragHandle(Window window, BooruWorkbenchView view, double by = 0, double? to = null)
    {
        Settle(window);
        GridSplitter handle = ById<GridSplitter>(view, "BooruMediaHandle");
        Point center = In(handle, window).Center;
        Point end = new(to ?? center.X + by, center.Y);
        window.MouseDown(center, MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left);
        Settle(window);
    }

    [Fact]
    public void SidebarLinksOverflowOneAtATimeAndKeepTheirMenuActions() => InWindow((harness, model, view, window) =>
    {
        view.ApplyWorkView(WorkView.Barebones, viewChanged: true);
        harness.Serve(pages: 1, perPage: 1);
        Search(model, view);
        Settle(window);

        BooruMediaSidebar sidebar = Sidebar(view);
        Button load = ById<Button>(sidebar, "BooruPanelBooruLoad:101");
        Assert.True(load.IsEffectivelyVisible);
        Button more = ById<Button>(sidebar, "BooruPanelPostActions:101");
        foreach (int width in new[] { 420, 340, 320, 420 })
        {
            view.ApplyMediaSidebarWidthForTests(width);
            Settle(window);
            Assert.True(load.IsEffectivelyVisible);
            Click(more);
            ContextMenu menu = Assert.IsType<ContextMenu>(more.ContextMenu);
            Assert.True(menu.IsOpen);
            Assert.NotEmpty(menu.Items.OfType<MenuItem>());
            foreach ((string id, string prefix, int threshold) in new[] { (BooruWorkbenchView.MenuOpenPost, BooruWorkbenchView.OpenPostPrefix, 328),
                (BooruWorkbenchView.MenuCopyLink, BooruWorkbenchView.CopyLinkPrefix, 360) })
            {
                Button link = ById<Button>(sidebar, "BooruPanel" + prefix + "101");
                Assert.Equal(width >= threshold, link.IsEffectivelyVisible);
                Assert.True(MenuItemById(menu, id).IsEnabled);
                if (link.IsEffectivelyVisible) Assert.True(link.IsEnabled);
            }
            menu.Close();
        }
    });

    [Fact]
    public void SidebarShortcutKeepsHitFocusAndFactsShortcutReopensWithFacts() => InWindow((harness, model, view, window) =>
    {
        // Fable #6: the same sidebar shortcut as the other hosts, and Shift+I opens a closed sidebar.
        harness.Serve(pages: 1, perPage: 1);
        Search(model, view);
        window.Activate();
        Settle(window);
        ToggleButton toggle = ById<ToggleButton>(view, "BooruMediaToggle");
        Assert.True(toggle.Focusable && toggle.IsTabStop);
        string? shortcut = CommandCatalog.ShortcutTooltipDisplay("media.panel.toggle", "booru");
        Assert.NotNull(shortcut);
        Assert.Contains(shortcut, Assert.IsType<string>(ToolTip.GetTip(toggle)));

        Border hit = Hit(view, "101");
        Focus(hit);
        ContentControl facts = Sidebar(view).Facts;
        Sidebar(view).ShowFacts(false);
        KeyModifiers primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        Press(Key.M, primary | KeyModifiers.Shift);
        Assert.False(Sidebar(view).IsEffectivelyVisible);
        Assert.False(toggle.IsChecked);
        Assert.True(hit.IsFocused);
        Press(Key.M, primary | KeyModifiers.Shift);
        Assert.True(Sidebar(view).IsEffectivelyVisible);
        Assert.True(toggle.IsChecked);

        Assert.False(facts.IsEffectivelyVisible);
        Press(Key.I, KeyModifiers.Shift);
        Assert.True(facts.IsEffectivelyVisible);
        Press(Key.I, KeyModifiers.Shift);
        Assert.False(facts.IsEffectivelyVisible);
        Press(Key.M, primary | KeyModifiers.Shift);
        Press(Key.I, KeyModifiers.Shift);
        Assert.True(Sidebar(view).IsEffectivelyVisible);
        Assert.True(facts.IsEffectivelyVisible);
        Assert.True(Sidebar(view).Info.IsChecked);

        void Press(Key key, KeyModifiers modifiers)
        {
            KeyEventArgs args = KeyPress(key, hit, modifiers);
            hit.RaiseEvent(args);
            Assert.True(args.Handled);
        }
    });

    [Fact]
    public void MacSidebarToggleUsesShiftCommandMAndYieldsToSavedBooruBindings()
    {
        const string toggle = "media.panel.toggle";
        EffectiveShortcutBindings defaults = EffectiveShortcutBindings.Build(platform: ShortcutPlatform.MacOS);
        KeyEventArgs key = new() { Key = Key.M, KeyModifiers = KeyModifiers.Meta | KeyModifiers.Shift };
        Assert.True(defaults.Matches(key, toggle, "booru"));
        Assert.False(defaults.Matches(new KeyEventArgs { Key = Key.M, KeyModifiers = KeyModifiers.Meta }, toggle, "booru"));
        Assert.Equal("⇧⌘M", CommandCatalog.ShortcutTooltipDisplay(toggle, true, "booru", defaults));
        Assert.DoesNotContain(defaults.Issues, issue => issue.CommandId == toggle && issue.BlocksSave);

        const string watch = "booru.search.watch";
        ShortcutBindingsSection profile = new ShortcutBindingsSection().Set(watch, [ShortcutGesture.Parse("Primary+Shift+M")]);
        EffectiveShortcutBindings saved = EffectiveShortcutBindings.Build(profile, ShortcutPlatform.MacOS);
        Assert.True(saved.Matches(key, watch, "booru"));
        Assert.False(saved.Matches(key, toggle, "booru"));
        Assert.True(saved.Matches(key, toggle, "tagging"));
    }

    [Fact]
    public void SavedBooruShortcutTakesPrecedenceOverTheMacSidebarFactsGestureInBooru()
    {
        const string facts = "media.sidebar.info";
        const string tileSize = "media.tile-size.reset";
        ShortcutGesture gesture = ShortcutGesture.Parse("Shift+I");
        KeyEventArgs key = new() { Key = Key.I, KeyModifiers = KeyModifiers.Shift };
        EffectiveShortcutBindings defaults = EffectiveShortcutBindings.Build(new ShortcutBindingsSection(), ShortcutPlatform.MacOS);
        Assert.True(defaults.Matches(key, facts, "booru"));

        ShortcutBindingsSection profile = new ShortcutBindingsSection().Set(tileSize, [gesture]);
        EffectiveShortcutBindings saved = EffectiveShortcutBindings.Build(profile, ShortcutPlatform.MacOS);
        Assert.True(saved.Matches(key, tileSize, "booru"));
        Assert.False(saved.Matches(key, facts, "booru"));
        Assert.True(saved.Matches(key, facts, "reader"));
    }

    [Fact]
    public void ListStageReclaimsHeightAndFitsThePanelWidthAfterFoldingBothSections() => InWindow((harness, model, view, window) =>
    {
        window.PlatformImpl!.Resize(new Size(1380, 860), WindowResizeReason.User);
        harness.Previews.OnPreview = _ => Png(400, 400);
        harness.Serve(pages: 1, perPage: 1);
        view.SetResultView(BooruResultView.List, save: false);
        view.RestoreMediaSidebarDock(MediaSidebarPlacement.Right, Config.BooruMediaSidebarDockHeightDefault);
        Search(model, view);
        view.ApplyMediaSidebarWidthForTests(580);
        BooruMediaSidebar sidebar = Sidebar(view);
        SettlePreview(sidebar, window);
        ExpandInfo(sidebar, window);
        Rect expanded = sidebar.PreviewFrameForTests.Bounds;
        Assert.Equal(sidebar.Bounds.Width, expanded.Width, 0);
        Assert.True(expanded.Height < expanded.Width);
        ContextGestures.Click(sidebar.Info);
        ToggleSourceTags(sidebar);
        Settle(window);
        Rect collapsed = sidebar.PreviewFrameForTests.Bounds;
        Assert.Equal(expanded.Width, collapsed.Width, 0);
        Assert.True(collapsed.Height > expanded.Height);
        Assert.Equal(collapsed.Width, collapsed.Height, 0);
    });

    [Theory]
    [InlineData(nameof(BooruResultView.List))]
    [InlineData(nameof(BooruResultView.Grid))]
    [InlineData(nameof(BooruResultView.Gallery))]
    public void InlineFactsTrackTheCurrentPostAndReclaimStageHeightWhenCollapsed(string resultView) => InWindow((harness, model, view, window) =>
    {
        BooruResultView mode = Enum.Parse<BooruResultView>(resultView);
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("101"), BooruUiFixtures.Post("102", score: 0))));
        Search(model, view);
        if (mode == BooruResultView.Gallery) Assert.True(view.OpenGallery("101"));
        else view.SetResultView(mode, save: false);
        window.Activate();
        Settle(window);
        BooruMediaSidebar sidebar = Sidebar(view);
        SettlePreview(sidebar, window);
        TextBlock title = AssertDetailHeader(sidebar);
        Assert.Equal(Texts.T("booru.ui.post.title", "101"), title.Text);
        Assert.Contains("12", ById<TextBlock>(sidebar, "BooruMediaSummary").Text);
        Assert.False(sidebar.Info.IsChecked);
        Assert.False(sidebar.Facts.IsEffectivelyVisible);
        Assert.True(sidebar.SourceTagsAvailable);
        Assert.Equal(mode != BooruResultView.Gallery, sidebar.OpenGallery.IsEffectivelyVisible);
        Size columnSize = view.DetailsPaneFocusScope.Bounds.Size;
        Size panelSize = sidebar.Bounds.Size;
        Rect preview = sidebar.PreviewFrameForTests.Bounds;
        BooruGalleryHitsDock? galleryPosts = mode == BooruResultView.Gallery
            ? Assert.Single(view.GetVisualDescendants().OfType<BooruGalleryHitsDock>(), dock => dock.Name == "BooruGalleryHitsDock") : null;
        double initialPostsHeight = galleryPosts?.Bounds.Height ?? 0;

        ExpandInfo(sidebar, window);
        Assert.Contains("101.png", AutomationProperties.GetName(Fact<Control>(sidebar, "BooruMediaFile")));
        Assert.Contains(SizeText.Format(1_234_567), AutomationProperties.GetName(Fact<Control>(sidebar, "BooruMediaSize")));
        Assert.True(Fact<Control>(sidebar, "BooruMediaShown").IsEffectivelyVisible);
        Assert.Equal(columnSize, view.DetailsPaneFocusScope.Bounds.Size);
        Assert.Equal(panelSize.Width, sidebar.Bounds.Width);
        if (mode != BooruResultView.Gallery) Assert.Equal(panelSize, sidebar.Bounds.Size);
        else Assert.True(galleryPosts!.Bounds.Height <= initialPostsHeight);
        Assert.Equal(preview.Width, sidebar.PreviewFrameForTests.Bounds.Width);
        Assert.True(sidebar.PreviewFrameForTests.Bounds.Height <= preview.Height);

        if (mode == BooruResultView.Gallery) Assert.True(view.OpenGallery("102"));
        else view.SetCursor("102");
        SettlePreview(sidebar, window);
        Assert.Equal(Texts.T("booru.ui.post.title", "102"), title.Text);
        Assert.True(sidebar.Facts.IsEffectivelyVisible);
        Assert.Equal("0", Fact<SelectableTextBlock>(sidebar, "BooruMediaScore").Text);
        Assert.Contains("102.png", AutomationProperties.GetName(Fact<Control>(sidebar, "BooruMediaFile")));
        double openHeight = sidebar.PreviewFrameForTests.Bounds.Height;
        double openPostsHeight = galleryPosts?.Bounds.Height ?? 0;
        ContextGestures.Click(sidebar.Info);
        ToggleSourceTags(sidebar);
        Settle(window);
        Assert.False(sidebar.Facts.IsEffectivelyVisible);
        Assert.Equal(columnSize, view.DetailsPaneFocusScope.Bounds.Size);
        Assert.Equal(panelSize.Width, sidebar.Bounds.Width);
        if (mode != BooruResultView.Gallery) Assert.Equal(panelSize, sidebar.Bounds.Size);
        else Assert.True(galleryPosts!.Bounds.Height > openPostsHeight);
        Assert.Equal(preview.Width, sidebar.PreviewFrameForTests.Bounds.Width);
        Assert.True(sidebar.PreviewFrameForTests.Bounds.Height >= openHeight);
        AssertNoLocalEditing(sidebar);
    });

    [Fact]
    public void CloseAndEscapeReturnToTheHitAndThePreferenceSurvivesConfigurationRoundTrips() => InWindow((harness, model, view, window) =>
    {
        harness.Serve(pages: 1, perPage: 2);
        view.SetResultView(BooruResultView.Grid, save: false);
        Search(model, view);
        Assert.True(new Config().BooruMediaSidebar);
        Assert.True(JsonSerializer.Deserialize("{}", ConfigJsonContext.Default.Config)!.BooruMediaSidebar);
        Config config = new();
        view.SaveMediaSidebar = open => config.BooruMediaSidebar = open;
        Focus(Hit(view, "102"));
        Button tag = SourceTag(Sidebar(view), "blue_eyes");
        ContextGestures.KeyStroke(tag, Key.Escape, PhysicalKey.Escape);
        Settle(window);
        Assert.True(Hit(view, "102").IsKeyboardFocusWithin);
        Assert.True(Sidebar(view).ShowsSourceTagContent);
        Assert.True(Sidebar(view).IsVisible);
        Assert.True(config.BooruMediaSidebar);

        Click(ById<Button>(view, "BooruMediaToggle"));
        Settle(window);
        Assert.False(Sidebar(view).IsVisible);
        Assert.False(config.BooruMediaSidebar);

        Config copied = new();
        copied.CopyFrom(config.Clone());
        string json = SettingsTransfer.Export(copied, "1.1.2").ToJsonString();
        Config restored = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.Config)!;
        Assert.False(restored.BooruMediaSidebar);
        view.RestoreMediaSidebar(restored.BooruMediaSidebar);
        view.SetResultView(BooruResultView.List, save: false);
        Assert.False(Sidebar(view).IsVisible);
        view.SetResultView(BooruResultView.Grid, save: false);
        Click(ById<Button>(view, "BooruMediaToggle"));
        Settle(window);
        Focus(Sidebar(view).Actions.Children.OfType<Button>().Last());
        Button close = ById<Button>(Sidebar(view), "BooruMediaClose");
        Assert.True(close.Focusable && close.IsTabStop);
        PressPointer(window, close);
        Assert.False(Sidebar(view).IsVisible);
        Assert.True(Hit(view, "102").IsFocused);
        Assert.False(config.BooruMediaSidebar);
    });

    /// <summary>No visible local rating, favorite, tag count or tag editor anywhere in the Booru sidebar.</summary>
    internal static void AssertNoLocalEditing(Control sidebar)
    {
        string[] local = ["BooruMediaLocalActions", "BooruMediaEditTags", "BooruMediaFavorite", "ReaderMediaSidebarInfoBar",
            "ReaderMediaSidebarTagsEmpty", "ReaderMediaSidebarTagsToggle", "ReaderMediaSidebarTags", "ReaderMediaSidebarExpand", "BooruStageRateAndTag"];
        Assert.DoesNotContain(sidebar.GetVisualDescendants().OfType<Control>(), control => control.IsEffectivelyVisible
            && AutomationProperties.GetAutomationId(control) is { } id
            && (local.Contains(id) || id.StartsWith("BooruMediaDecision", StringComparison.Ordinal)));
    }

    [Fact]
    public void SidebarHeaderTabsFromSelectionToTheCloseButtonAndActions() => InWindow((harness, model, view, window) =>
    {
        harness.Serve(pages: 1, perPage: 2);
        Search(model, view);
        view.SetResultView(BooruResultView.Gallery, save: false);
        window.Activate();
        Settle(window);
        BooruMediaSidebar sidebar = Sidebar(view);
        Assert.Equal("1/2", ById<TextBlock>(view, "BooruItemStepperValue").Text);
        foreach (int width in new[] { 240, 320, 400, 560, 900 })
        {
            view.ApplyMediaSidebarWidthForTests(width);
            Settle(window);
            TextBlock title = AssertDetailHeader(sidebar);
            Assert.Contains("101", title.Text);
        }
        Assert.True(sidebar.Select.Focus(NavigationMethod.Tab));
        foreach (Control button in new Control[] { sidebar.Close,
            ById<Button>(sidebar, "BooruPanel" + BooruWorkbenchView.CopyLinkPrefix + "101"), ById<Button>(sidebar, "BooruPanel" + BooruWorkbenchView.OpenPostPrefix + "101"),
            ById<Button>(sidebar, "BooruPanelPostActions:101"), ById<Button>(sidebar, "BooruPanelBooruLoad:101") })
        {
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");
            window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Assert.True(button.IsFocused);
        }
        Assert.False(sidebar.Navigation.IsEffectivelyVisible);
        Assert.Empty(sidebar.GetVisualDescendants().OfType<TabControl>());
    });

    [Theory]
    [InlineData("en", 1.0)]
    [InlineData("en", 1.5)]
    [InlineData("de", 1.0)]
    [InlineData("de", 1.5)]
    [InlineData("ru", 1.0)]
    [InlineData("ru", 1.5)]
    [InlineData("ko", 1.0)]
    [InlineData("ko", 1.5)]
    public void GalleryDetailsHeaderAlignsWithTheStageAndKeepsPositionAccessible(string language, double scaling) =>
        InWindow((harness, model, view, window) =>
        {
            Texts.SetLanguage(language);
            window.SetRenderScaling(scaling);
            const string postId = "12345678";
            harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("101"), BooruUiFixtures.Post(postId))));
            Search(model, view);
            Assert.True(view.OpenGallery(postId));
            Settle(window);
            Assert.Equal(scaling, window.RenderScaling);

            BooruMediaSidebar sidebar = Sidebar(view);
            string postTitle = Texts.T("booru.ui.post.title", postId);
            GalleryTagPanelPosition position = new(2, 2, More: false);

            foreach (int width in new[] { 320, 360, 560 })
            {
                view.ApplyMediaSidebarWidthForTests(width);
                Settle(window);
                Assert.True(sidebar.IsEffectivelyVisible && sidebar.SourceTagsAvailable);
                Assert.InRange(sidebar.Bounds.Width, width - 0.5, width + 0.5);
                TextBlock title = AssertDetailHeader(sidebar);
                Assert.True(In(sidebar.Actions, sidebar).Bottom <= In(sidebar.Info, sidebar).Top);
                Assert.Equal(postTitle, title.Text);
                Assert.Equal(MediaPositionText.Long(position), AutomationProperties.GetHelpText(sidebar.Select));

                Assert.False(sidebar.Navigation.IsEffectivelyVisible);
                Assert.True(ById<Button>(sidebar, "BooruPanelPostActions:" + postId).IsEffectivelyVisible);

                double sidebarTop = In(sidebar, view).Top;
                double selectionCenter = In(sidebar.Select, view).Center.Y;
                Click(sidebar.Close);
                Settle(window);
                Assert.False(sidebar.IsEffectivelyVisible);
                Assert.True(view.Gallery.SelectBox.IsEffectivelyVisible);
                Assert.InRange(Math.Abs(In(view.Gallery.Stage, view).Top - sidebarTop), 0, 0.5);
                Assert.InRange(Math.Abs(In(view.Gallery.SelectBox, view).Center.Y - selectionCenter), 0, 1);
                Click(ById<ToggleButton>(view, "BooruMediaToggle"));
                Settle(window);
            }

            Click(sidebar.Select);
            Settle(window);
            Assert.True(sidebar.Select.IsChecked);
            Assert.Equal(MediaPositionText.Long(position, marked: true), AutomationProperties.GetHelpText(sidebar.Select));
            Assert.True(view.OpenGallery("101"));
            Settle(window);
            Assert.Equal(MediaPositionText.Long(new(1, 2, More: false)), AutomationProperties.GetHelpText(sidebar.Select));
        });

    private static TextBlock AssertDetailHeader(BooruMediaSidebar sidebar, double expectedEdge = 32)
    {
        Grid header = ById<Grid>(sidebar, "BooruMediaHeader");
        TextBlock title = ById<TextBlock>(header, "BooruMediaTitle");
        Assert.True(title.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(title.Text));
        Assert.Equal(TextTrimming.CharacterEllipsis, title.TextTrimming);
        Assert.Equal(title.Text, ToolTip.GetTip(title));

        Rect bounds = In(header, sidebar);
        Assert.Equal(48d, bounds.Height);
        Assert.Equal(0d, bounds.Top);
        Assert.Equal(12d, bounds.Left);
        Assert.Equal(4d, sidebar.Bounds.Width - bounds.Right);
        Rect titleBounds = In(title, header);
        Rect close = In(sidebar.Close, header);
        Assert.True(In(sidebar.Select, header).Right < titleBounds.Left);
        Assert.Equal(bounds.Height / 2, In(sidebar.Select, header).Center.Y, precision: 0);
        Assert.True(sidebar.Close.TryFindResource(WorkspaceTokens.SizeControl, sidebar.Close.ActualThemeVariant, out object? size));
        double edge = Assert.IsType<double>(size);
        Assert.Equal(expectedEdge, edge);
        Assert.Equal(new Size(edge, edge), close.Size);
        Assert.Equal(bounds.Height / 2, close.Center.Y, precision: 0);
        Assert.True(titleBounds.Right <= close.Left);
        Assert.Equal(bounds.Width, close.Right, precision: 0);
        return title;
    }

    [Fact]
    public void GalleryDetailsCanResizeOneDipAtATimeWithoutLayoutCycles() => InWindow((harness, model, view, window) =>
    {
        Texts.SetLanguage("ru");
        window.SetRenderScaling(1.5);
        harness.Serve(pages: 1, perPage: 2);
        Search(model, view);
        Assert.True(view.OpenGallery("101"));
        Settle(window);
        BooruMediaSidebar sidebar = Sidebar(view);
        ILogSink? previousSink = Logger.Sink;
        LayoutCycleLog log = new(previousSink);
        Logger.Sink = log;
        try
        {
            for (int width = 240; width <= 600; width++)
            {
                view.ApplyMediaSidebarWidthForTests(width);
                Settle(window);
                Assert.InRange(sidebar.Bounds.Width, width - 0.5, width + 0.5);
            }
        }
        finally { Logger.Sink = previousSink; }
        Assert.True(log.Cycles.IsEmpty, string.Join("\n", log.Cycles));
    });

    [Fact]
    public void AutomaticFirstOpenPrioritizesFullWidthStageAndKeepsClosedInfoReachableAcrossLongTagLists() =>
        InWindow((harness, model, view, window) =>
        {
            window.PlatformImpl!.Resize(new Size(1380, 940), WindowResizeReason.User);
            Config config = new();
            view.MediaSidebarSettings = new QuickSettingsHost
            {
                CurrentConfig = () => config,
                SaveAsync = update => { update(config); return Task.CompletedTask; }
            };
            static BooruPostView PostWithSize(string id, int width, int height, BooruTag[] tags) =>
                BooruPostView.From(new BooruPost(
                    new BooruPostId(BooruUiFixtures.Source, id),
                    BooruFieldPresence.All,
                    new Uri($"https://danbooru.donmai.us/posts/{id}"),
                    new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero),
                    BooruRating.General, "g", 12, 3, tags,
                    [
                        new BooruMediaVariant(BooruMediaRole.Preview, new Uri($"https://cdn.donmai.us/180x180/{id}.jpg"), ".jpg", null, width, height),
                        new BooruMediaVariant(BooruMediaRole.Original, new Uri($"https://cdn.donmai.us/original/{id}.png"), ".png", 1_234_567, width, height)
                    ],
                    null, false, false));

            BooruTag[] tags33 = Enumerable.Range(1, 33)
                .Select(index => new BooruTag($"character_tag_{index:00}", index <= 3 ? BooruTagCategory.Artist : BooruTagCategory.General))
                .ToArray();
            BooruTag[] tags121 = Enumerable.Range(1, 121)
                .Select(index => new BooruTag($"very_long_general_tag_{index:000}", BooruTagCategory.General))
                .ToArray();
            byte[] preview33 = Png(400, 363);
            byte[] preview121 = Png(420, 266);
            harness.Previews.OnPreview = post => post.PostId == "12749662" ? preview121 : preview33;
            harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, page, true,
                    PostWithSize("12749678", 2000, 1813, tags33),
                    PostWithSize("12749662", 2095, 1327, tags121))));

            // Befund 1: List first open uses full dock width for the stage first, opens Tags, and folds Info when both + archive don't fit.
            view.SetResultView(BooruResultView.List, save: false);
            view.RestoreMediaSidebarDock(MediaSidebarPlacement.Right, Config.BooruMediaSidebarDockHeightDefault);
            Search(model, view);
            view.ApplyMediaSidebarWidthForTests(445);
            BooruMediaSidebar sidebar = Sidebar(view);
            sidebar.PresentArchiveAction(new Button { Content = new StackPanel { Height = 40 } });
            SettlePreview(sidebar, window);

            double expectedFullWidthHeight = Math.Ceiling(sidebar.Bounds.Width / (2000d / 1813));
            Assert.True(sidebar.PreviewFrameForTests.Bounds.Height >= expectedFullWidthHeight - 1);
            Assert.True(sidebar.TagsOpen);
            Assert.False(sidebar.Info.IsChecked == true);
            Assert.False(sidebar.Facts.IsEffectivelyVisible);

            TextBlock infoHeading = ById<TextBlock>(sidebar, "BooruMediaInfoHeading");
            void AssertInfoLabelVisible()
            {
                Assert.True(sidebar.Info.IsEffectivelyVisible);
                Assert.False(sidebar.ContentScroll.IsVisualAncestorOf(sidebar.Info));
                Assert.True(infoHeading.IsEffectivelyVisible);
                Assert.Equal(Texts.T("gallery.toolbar.label.info"), infoHeading.Text);
                Assert.True(infoHeading.Bounds.Width > 16);
                Rect infoInSidebar = In(sidebar.Info, sidebar);
                Assert.InRange(infoInSidebar.Bottom, 0, sidebar.Bounds.Height + 1);
            }
            AssertInfoLabelVisible();

            // Manual open of Info may shrink the stage toward MinimumStage; closing restores full-width stage height and keeps "Info" label.
            ContextGestures.Click(sidebar.Info);
            Settle(window);
            Assert.True(sidebar.Info.IsChecked == true);
            Assert.True(sidebar.Facts.IsEffectivelyVisible);
            Assert.True(sidebar.PreviewFrameForTests.Bounds.Height < expectedFullWidthHeight);
            Assert.True(sidebar.PreviewFrameForTests.Bounds.Height >= config.TagDock.MinimumStage - 1);
            AssertInfoLabelVisible();

            ContextGestures.Click(sidebar.Info);
            Settle(window);
            Assert.False(sidebar.Info.IsChecked == true);
            Assert.True(sidebar.PreviewFrameForTests.Bounds.Height >= expectedFullWidthHeight - 1);
            AssertInfoLabelVisible();

            // Befund 2: Grid view with 121 tags — closed Info bar stays pinned at the bottom without scrolling, across two open/close cycles.
            view.SetResultView(BooruResultView.Grid, save: false);
            view.SetCursor("12749662");
            SettlePreview(sidebar, window);
            if (!sidebar.TagsOpen)
            {
                ToggleSourceTags(sidebar);
                Settle(window);
            }
            if (sidebar.Info.IsChecked == true)
            {
                ContextGestures.Click(sidebar.Info);
                Settle(window);
            }

            Assert.True(sidebar.ContentScroll.Extent.Height > sidebar.ContentScroll.Viewport.Height);
            for (int cycle = 0; cycle < 2; cycle++)
            {
                AssertInfoLabelVisible();
                Rect pinnedClosed = In(sidebar.Info, sidebar);
                Assert.InRange(sidebar.Bounds.Height - pinnedClosed.Bottom, -1, 4);
                Assert.Equal(DockStageMetrics.SectionHeaderHeight, pinnedClosed.Height, 0);

                sidebar.ContentScroll.Offset = new Vector(0, 180);
                Settle(window);
                AssertInfoLabelVisible();
                Assert.InRange(sidebar.Bounds.Height - In(sidebar.Info, sidebar).Bottom, -1, 4);

                ContextGestures.Click(sidebar.Info);
                Settle(window);
                Assert.True(sidebar.Info.IsChecked == true);
                Assert.True(sidebar.Facts.IsEffectivelyVisible);
                AssertInfoLabelVisible();

                ContextGestures.Click(sidebar.Info);
                Settle(window);
                Assert.False(sidebar.Info.IsChecked == true);
                Assert.False(sidebar.Facts.IsEffectivelyVisible);
                AssertInfoLabelVisible();
                Assert.InRange(sidebar.Bounds.Height - In(sidebar.Info, sidebar).Bottom, -1, 4);
            }
        });

    [Fact]
    public void WideGridDetailsSidebarPreviewFillsPanelWidthAndAvailableHeight() =>
        InWindow((harness, model, view, window) =>
        {
            window.PlatformImpl!.Resize(new Size(2560, 1440), WindowResizeReason.User);
            Config config = new();
            view.MediaSidebarSettings = new QuickSettingsHost
            {
                CurrentConfig = () => config,
                SaveAsync = update => { update(config); return Task.CompletedTask; }
            };
            view.ShowInMedia = (_, _) => Task.FromResult(true);
            static BooruPostView PostWithSize(string id, int width, int height, BooruTag[] tags) =>
                BooruPostView.From(new BooruPost(
                    new BooruPostId(BooruUiFixtures.Source, id),
                    BooruFieldPresence.All,
                    new Uri($"https://danbooru.donmai.us/posts/{id}"),
                    new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero),
                    BooruRating.General, "g", 42, 7, tags,
                    [
                        new BooruMediaVariant(BooruMediaRole.Preview, new Uri($"https://cdn.donmai.us/360x360/{id}.jpg"), ".jpg", null, width, height),
                        new BooruMediaVariant(BooruMediaRole.Original, new Uri($"https://cdn.donmai.us/original/{id}.png"), ".png", 2_345_678, width, height)
                    ],
                    null, false, false));

            BooruTag[] tags = Enumerable.Range(1, 16)
                .Select(index => new BooruTag($"sample_tag_{index:00}", index == 1 ? BooruTagCategory.Artist : BooruTagCategory.General))
                .ToArray();
            var previews = new Dictionary<string, byte[]>
            {
                ["101"] = Png(320, 180),
                ["102"] = Png(210, 300),
                ["103"] = Png(100, 500)
            };
            harness.Previews.OnPreview = post => previews[post.PostId];
            harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, page, true,
                    PostWithSize("101", 1920, 1080, tags),
                    PostWithSize("102", 700, 1000, tags),
                    PostWithSize("103", 400, 2000, tags))));
            harness.Queue.States["102"] = BooruLocalState.Loaded;

            view.SetResultView(BooruResultView.Grid, save: false);
            view.RestoreMediaSidebarDock(MediaSidebarPlacement.Right, Config.BooruMediaSidebarDockHeightDefault);
            Search(model, view);
            Assert.Equal(3, model.Search.View.Rows.Length);
            view.ApplyMediaSidebarWidthForTests(Config.MediaPanelWidthMaximum);
            BooruMediaSidebar sidebar = Sidebar(view);
            SettlePreview(sidebar, window);

            Assert.Equal(Config.MediaPanelWidthMaximum, sidebar.Bounds.Width, 0);

            void AssertLandscapeFillsWidth()
            {
                Rect frame = In(sidebar.PreviewFrameForTests, sidebar);
                double expectedHeight = Math.Ceiling(sidebar.Bounds.Width / (1920d / 1080));
                Assert.Equal(sidebar.Bounds.Width, frame.Width, 0);
                Assert.InRange(frame.Height, expectedHeight - 1, expectedHeight + 1);
                Size rendered = DockStageMetrics.Fit(frame.Size, 1920d / 1080).Size;
                Assert.InRange(rendered.Width, sidebar.Bounds.Width - 2, sidebar.Bounds.Width + 1);
                Assert.True(sidebar.TagsOpen && sidebar.Tags.IsEffectivelyVisible);
                Assert.True(sidebar.Info.IsChecked == true && sidebar.Facts.IsEffectivelyVisible);
                Assert.True(frame.Bottom < In(sidebar.TagsHeader, sidebar).Top);
                Assert.True(In(sidebar.TagsHeader, sidebar).Bottom < In(sidebar.Info, sidebar).Top);
            }

            // 1920x1080 in Grid mode fills the 900 DIP panel width with both default and minimum MaximumStage.
            AssertLandscapeFillsWidth();
            config.TagDock = config.TagDock with { MaximumStage = MediaTagDockPreferences.MaximumStageMinimum };
            view.RefreshMediaSidebarPreferences();
            Settle(window);
            AssertLandscapeFillsWidth();

            // 700x1000 in Saved state grows into the available vertical room without leaving empty space below Info.
            config.TagDock = config.TagDock with { MaximumStage = MediaTagDockPreferences.MaximumStageDefault };
            view.RefreshMediaSidebarPreferences();
            view.SetCursor("102");
            BooruComponentDispatcher.WaitUntil(() => sidebar.GetVisualDescendants().OfType<Button>()
                .Any(button => button.Name == "BooruPanelBooruShowInMedia:102"), "the saved portrait hit");
            SettlePreview(sidebar, window);

            void AssertPortraitUsesAvailableHeight()
            {
                Assert.True(sidebar.TagsOpen && sidebar.Tags.IsEffectivelyVisible);
                Assert.True(sidebar.Info.IsChecked == true && sidebar.Facts.IsEffectivelyVisible);
                Button archiveLink = ById<Button>(sidebar, "BooruMediaArchiveLink");
                Assert.True(archiveLink.IsEffectivelyVisible);
                Rect frame = In(sidebar.PreviewFrameForTests, sidebar);
                Assert.Equal(sidebar.Bounds.Width, frame.Width, 0);
                Assert.True(frame.Height > MediaTagDockPreferences.MaximumStageDefault + 100,
                    $"Expected portrait preview height > {MediaTagDockPreferences.MaximumStageDefault + 100}, got {frame.Height}");
                Size rendered = DockStageMetrics.Fit(frame.Size, 700d / 1000).Size;
                Assert.True(rendered.Width > 500, $"Expected portrait rendered width > 500, got {rendered.Width}");
                Assert.InRange(sidebar.Bounds.Height - In(archiveLink, sidebar).Bottom, -1, 6);
            }

            AssertPortraitUsesAvailableHeight();
            config.TagDock = config.TagDock with { MaximumStage = MediaTagDockPreferences.MaximumStageMinimum };
            view.RefreshMediaSidebarPreferences();
            Settle(window);
            AssertPortraitUsesAvailableHeight();

            // Very tall 400x2000 image still keeps Source tags and Info visible even at MaximumStageMaximum.
            config.TagDock = config.TagDock with { MaximumStage = MediaTagDockPreferences.MaximumStageDefault };
            view.RefreshMediaSidebarPreferences();
            view.SetCursor("103");
            SettlePreview(sidebar, window);

            foreach (int configuredMax in new[] { MediaTagDockPreferences.MaximumStageDefault, MediaTagDockPreferences.MaximumStageMaximum })
            {
                config.TagDock = config.TagDock with { MaximumStage = configuredMax };
                view.RefreshMediaSidebarPreferences();
                Settle(window);
                Assert.True(sidebar.TagsOpen && sidebar.Tags.IsEffectivelyVisible);
                Assert.True(sidebar.Info.IsChecked == true && sidebar.Facts.IsEffectivelyVisible);
                Rect frame = In(sidebar.PreviewFrameForTests, sidebar);
                Assert.True(frame.Height > MediaTagDockPreferences.MaximumStageDefault + 100,
                    $"Expected tall preview height > {MediaTagDockPreferences.MaximumStageDefault + 100} at MaximumStage={configuredMax}, got {frame.Height}");
                Assert.InRange(sidebar.Bounds.Height - In(sidebar.Facts, sidebar).Bottom, -1, 6);
            }
        });

    [Fact]
    public void SavedHitDecodesOriginalInSidebarUpdatesShownAndCancelsOnSelectionChange() => InWindow((harness, model, view, window) =>
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        harness.Serve(pages: 1, perPage: 2);
        byte[] smallPreview = Png(64, 64);
        harness.Previews.OnPreview = _ => smallPreview;
        harness.Queue.States["101"] = BooruLocalState.Loaded;
        harness.Queue.States["102"] = BooruLocalState.Loaded;

        ConcurrentDictionary<string, ConcurrentQueue<(BooruGallerySampleLimits Limits, CancellationToken Token, TaskCompletionSource<Bitmap?> Ready)>> requests = new();
        view.DecodeSavedOriginal = (identity, limits, token) =>
        {
            TaskCompletionSource<Bitmap?> ready = new();
            requests.GetOrAdd(identity.PostId, _ => new()).Enqueue((limits, token, ready));
            return ready.Task;
        };

        Search(model, view);
        BooruMediaSidebar sidebar = Sidebar(view);
        SettlePreview(sidebar, window);

        (BooruGallerySampleLimits Limits, CancellationToken Token, TaskCompletionSource<Bitmap?> Ready) req101 = default;
        BooruComponentDispatcher.WaitUntil(
            () => requests.TryGetValue("101", out var queue) && queue.TryDequeue(out req101),
            "the sidebar saved-original decode request for 101");
        Assert.True(req101.Limits.MaximumWidth > 0);
        Assert.True(req101.Limits.MaximumPixels > 0);
        Assert.NotEqual(BooruGalleryPicture.Original, sidebar.Picture);

        req101.Ready.SetResult(new RenderTargetBitmap(new PixelSize(320, 240)));
        BooruComponentDispatcher.Wait(sidebar.SavedOriginalReady);
        Settle(window);

        Assert.Equal(BooruGalleryPicture.Original, sidebar.Picture);
        Image preview = ById<Image>(sidebar, "BooruMediaPreview");
        Assert.Equal(new PixelSize(320, 240), Assert.IsAssignableFrom<Bitmap>(preview.Source).PixelSize);
        ExpandInfo(sidebar, window);
        Assert.Equal(Texts.T("booru.mediaRole.Original"), Fact<SelectableTextBlock>(sidebar, "BooruMediaShown").Text);
        Assert.Equal(1, PreviewPixelBudget.Shared.Snapshot(PreviewOwner.BooruSidebar).Bitmaps);

        // Switching selection cancels the in-flight original decode for 102 and ignores any late bitmap.
        view.SetCursor("102");
        Settle(window);
        (BooruGallerySampleLimits Limits, CancellationToken Token, TaskCompletionSource<Bitmap?> Ready) req102 = default;
        BooruComponentDispatcher.WaitUntil(
            () => requests.TryGetValue("102", out var queue) && queue.TryDequeue(out req102),
            "the sidebar saved-original decode request for 102");
        Assert.False(req102.Token.IsCancellationRequested);

        view.SetCursor("101");
        Settle(window);
        Assert.True(req102.Token.IsCancellationRequested);

        req102.Ready.SetResult(new RenderTargetBitmap(new PixelSize(400, 300)));
        Settle(window);
        Assert.False(preview.Source is Bitmap stale && stale.PixelSize == new PixelSize(400, 300));

        (BooruGallerySampleLimits Limits, CancellationToken Token, TaskCompletionSource<Bitmap?> Ready) second101 = default;
        BooruComponentDispatcher.WaitUntil(
            () => requests.TryGetValue("101", out var queue) && queue.TryDequeue(out second101),
            "the renewed sidebar saved-original decode request for 101");
        second101.Ready.SetResult(new RenderTargetBitmap(new PixelSize(320, 240)));
        BooruComponentDispatcher.Wait(sidebar.SavedOriginalReady);
        Settle(window);
        Assert.Equal(BooruGalleryPicture.Original, sidebar.Picture);
        Assert.Equal(new PixelSize(320, 240), Assert.IsAssignableFrom<Bitmap>(preview.Source).PixelSize);

        view.ReleaseHiddenBitmaps();
        Settle(window);
        Assert.Equal(0, PreviewPixelBudget.Shared.Snapshot(PreviewOwner.BooruSidebar).Bitmaps);
    });

    [Fact]
    public void LargeGridTilesDecodeSavedOriginalsWithinPixelBudgetAndCancelWhenHidden() => BooruComponentDispatcher.Run(() =>
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 1, perPage: 2);
        byte[] smallPreview = Png(64, 64);
        harness.Previews.OnPreview = _ => smallPreview;
        harness.Queue.States["101"] = BooruLocalState.Loaded;

        ConcurrentDictionary<string, ConcurrentQueue<(BooruGallerySampleLimits Limits, CancellationToken Token, TaskCompletionSource<Bitmap?> Ready)>> requests = new();
        using BooruWorkbenchModel model = new(harness.Services);
        using BooruWorkbenchView view = new(model, ownsModel: false);
        view.RestoreMediaSidebar(false);
        view.RestoreResultView(BooruResultView.Grid, MediaTileSize.Medium);
        view.DecodeSavedOriginal = (identity, limits, token) =>
        {
            TaskCompletionSource<Bitmap?> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
            requests.GetOrAdd(identity.PostId, _ => new()).Enqueue((limits, token, ready));
            return ready.Task;
        };

        Config.MediaDecoderOptions prior = Config.MediaDecoderOptions.Current;
        Window window = new() { Content = view, Width = 1400, Height = 900 };
        RenderTargetBitmap? reservedPreview = null;
        bool reservedShown = false;
        try
        {
            // Configure clamps 1 MiB to the 8 MiB minimum. Reserve the rest so 1 MiB remains for the grid.
            Config.MediaDecoderOptions.Configure(prior with { ActivePreviewMiB = 1 });
            Assert.Equal(Config.ActivePreviewMiBMinimum, Config.MediaDecoderOptions.Current.ActivePreviewMiB);
            long budgetBytes = Config.MediaDecoderOptions.Current.ActivePreviewMiB * 1048576L;
            const long targetHeadroom = 1048576L;
            long toReserve = Math.Max(0, budgetBytes - PreviewPixelBudget.Shared.PreviewBytes - targetHeadroom);
            int reserveHeight = (int)(toReserve / (1024L * 4L));
            if (reserveHeight > 0)
            {
                reservedPreview = new RenderTargetBitmap(new PixelSize(1024, reserveHeight));
                reservedShown = PreviewPixelBudget.Shared.TryShow(reservedPreview, PreviewOwner.GalleryStrip);
                Assert.True(reservedShown);
            }
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            Dispatcher.UIThread.RunJobs();

            Image? PreviewImage(string id) => view.GetVisualDescendants().OfType<Image>()
                .FirstOrDefault(image => AutomationProperties.GetAutomationId(image) == "BooruPreview:" + id);

            BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(model.Search, "cat"));
            BooruComponentDispatcher.WaitUntil(() => view.TilePanel?.Children.Count == 2
                && model.Search.View.Rows.All(row => row.Preview == BooruPreviewState.Ready),
                "the medium grid and provider previews");
            BooruComponentDispatcher.WaitUntil(() => PreviewImage("101")?.Source is Bitmap
                && PreviewImage("102")?.Source is Bitmap,
                "both medium grid tile previews");
            Settle(window);

            // Medium tiles do not decode saved originals.
            Assert.Empty(requests);

            // Large tiles decode saved originals for saved hits only.
            Assert.True(view.ChooseTileSize(MediaTileSize.Large));
            Settle(window);
            (BooruGallerySampleLimits Limits, CancellationToken Token, TaskCompletionSource<Bitmap?> Ready) req101 = default;
            BooruComponentDispatcher.WaitUntil(
                () => requests.TryGetValue("101", out var queue) && queue.TryDequeue(out req101),
                "the large-tile saved-original decode for 101");
            Assert.False(requests.ContainsKey("102"));
            Assert.True(req101.Limits.MaximumWidth >= 256,
                $"Expected saved-original MaximumWidth >= 256, got {req101.Limits.MaximumWidth}.");

            req101.Ready.SetResult(new RenderTargetBitmap(new PixelSize(320, 180)));
            BooruComponentDispatcher.WaitUntil(
                () => PreviewImage("101")?.Source is Bitmap bitmap
                    && bitmap.PixelSize == new PixelSize(320, 180),
                "the promoted large-tile saved original for 101");
            BooruComponentDispatcher.WaitUntil(
                () => PreviewImage("102")?.Source is Bitmap,
                "the large-tile provider preview for 102");
            Assert.True(PreviewPixelBudget.Shared.Snapshot(PreviewOwner.BooruGrid).Bitmaps >= 1);

            // An oversized decoded bitmap exceeding remaining ActivePreviewMiB is rejected and disposed without replacing the small preview.
            harness.Queue.States["102"] = BooruLocalState.Loaded;
            harness.Queue.RaiseLocalStatesChanged();
            Settle(window);
            (BooruGallerySampleLimits Limits, CancellationToken Token, TaskCompletionSource<Bitmap?> Ready) req102 = default;
            BooruComponentDispatcher.WaitUntil(
                () => requests.TryGetValue("102", out var queue) && queue.TryDequeue(out req102),
                "the large-tile saved-original decode for 102");
            BooruComponentDispatcher.WaitUntil(
                () => PreviewImage("102")?.Source is Bitmap,
                "the provider preview for 102 before rejecting the oversized original");
            Settle(window);
            Bitmap smallPreview102 = Assert.IsAssignableFrom<Bitmap>(Assert.IsType<Image>(PreviewImage("102")).Source);
            Assert.False(req102.Token.IsCancellationRequested);
            Assert.True(MediaTileThumbnails.BitmapBytes(1024, 1024) > budgetBytes - PreviewPixelBudget.Shared.PreviewBytes);
            BitmapDisposalProbe oversized102Probe = new();
            req102.Ready.SetResult(TrackedBitmap.FromPng(Png(1024, 1024), oversized102Probe));
            BooruComponentDispatcher.Wait(oversized102Probe.Disposed, "rejection and disposal of the oversized saved original for 102");
            Settle(window);

            Assert.False(req102.Token.IsCancellationRequested);
            Assert.Equal(1, oversized102Probe.Disposals);
            Assert.Same(smallPreview102, Assert.IsType<Image>(PreviewImage("102")).Source);
            Assert.True(PreviewPixelBudget.Shared.Snapshot(PreviewOwner.BooruGrid).PreviewBytes <= targetHeadroom);

            // Hiding bitmaps cancels an in-flight saved-original decode, withdraws all grid leases, and disposes any late delivery.
            harness.Queue.States["102"] = BooruLocalState.NotLoaded;
            harness.Queue.RaiseLocalStatesChanged();
            BooruComponentDispatcher.WaitUntil(
                () => model.Search.View.Rows.Single(row => row.Post.PostId == "102").Load != BooruRowLoad.AlreadyLoaded,
                "the cleared saved state for 102");
            Settle(window);
            harness.Queue.States["102"] = BooruLocalState.Loaded;
            harness.Queue.RaiseLocalStatesChanged();
            Settle(window);
            (BooruGallerySampleLimits Limits, CancellationToken Token, TaskCompletionSource<Bitmap?> Ready) pending102 = default;
            BooruComponentDispatcher.WaitUntil(
                () => requests.TryGetValue("102", out var queue) && queue.TryDequeue(out pending102),
                "the renewed large-tile saved-original decode for 102");
            Assert.False(pending102.Token.IsCancellationRequested);

            view.ReleaseHiddenBitmaps();
            Settle(window);
            Assert.True(pending102.Token.IsCancellationRequested);
            Assert.Equal(0, PreviewPixelBudget.Shared.Snapshot(PreviewOwner.BooruGrid).Bitmaps);

            BitmapDisposalProbe late102Probe = new();
            pending102.Ready.SetResult(TrackedBitmap.FromPng(Png(256, 256), late102Probe));
            BooruComponentDispatcher.Wait(late102Probe.Disposed, "disposal of the late saved original after hiding");
            Settle(window);
            Assert.Equal(1, late102Probe.Disposals);
            Assert.Null(PreviewImage("102")?.Source);
            Assert.Equal(0, PreviewPixelBudget.Shared.Snapshot(PreviewOwner.BooruGrid).Bitmaps);
            Assert.Equal(0, PreviewPixelBudget.Shared.Snapshot(PreviewOwner.BooruGrid).PreviewBytes);
        }
        finally
        {
            window.Close();
            if (reservedShown && reservedPreview is not null)
                PreviewPixelBudget.Shared.Withdraw(reservedPreview, PreviewOwner.GalleryStrip);
            reservedPreview?.Dispose();
            Config.MediaDecoderOptions.Configure(prior);
        }
    });

    [Fact]
    public void SavedTileOriginalEdgeFollowsCropLetterboxAndMaximumWidth()
    {
        BooruPostView landscape = BooruUiFixtures.Post("101"); // Original 1920x1080
        BooruPostView square = BooruPostView.From(landscape.Post with
        {
            Media = landscape.Post.Media!.Select(media => media.Role == BooruMediaRole.Original
                ? media with { Width = 1000, Height = 1000 } : media).ToArray()
        });
        BooruPostView small = BooruPostView.From(landscape.Post with
        {
            Media = landscape.Post.Media!.Select(media => media.Role == BooruMediaRole.Original
                ? media with { Width = 200, Height = 100 } : media).ToArray()
        });

        Assert.Equal(534, BooruWorkbenchView.SavedTileOriginalEdge(landscape, edge: 300, crop: true, maximumWidth: 2400));
        Assert.Equal(300, BooruWorkbenchView.SavedTileOriginalEdge(landscape, edge: 300, crop: false, maximumWidth: 2400));
        Assert.Equal(400, BooruWorkbenchView.SavedTileOriginalEdge(landscape, edge: 300, crop: true, maximumWidth: 400));
        Assert.Equal(300, BooruWorkbenchView.SavedTileOriginalEdge(square, edge: 300, crop: true, maximumWidth: 2400));
        Assert.Equal(200, BooruWorkbenchView.SavedTileOriginalEdge(small, edge: 300, crop: true, maximumWidth: 2400));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void LargeSavedTileStopsLoadingAndPulseWhenProviderAndOriginalBothFailOrDefer(bool originalFirst, bool budgetRejected) =>
        BooruComponentDispatcher.Run(() =>
        {
            AvaloniaSynchronizationContext.InstallIfNeeded();
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using IDisposable motion = EnterMotionScope(MotionPolicy.On);
            BooruUiHarness harness = new();
            harness.Serve(pages: 1, perPage: 1);
            harness.Queue.States["101"] = BooruLocalState.Loaded;

            TaskCompletionSource<byte[]?> providerReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource originalStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<Bitmap?> originalReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            harness.Previews.OnPreviewAsync = (_, token) => providerReady.Task.WaitAsync(token);

            using BooruWorkbenchModel model = new(harness.Services);
            using BooruWorkbenchView view = new(model, ownsModel: false);
            view.RestoreMediaSidebar(false);
            view.RestoreResultView(BooruResultView.Grid, MediaTileSize.Large);
            view.DecodeSavedOriginal = (_, _, _) =>
            {
                originalStarted.TrySetResult();
                return originalReady.Task;
            };

            Config.MediaDecoderOptions prior = Config.MediaDecoderOptions.Current;
            Window window = new() { Content = view, Width = 1400, Height = 900, RequestedThemeVariant = ThemeVariant.Dark };
            RenderTargetBitmap? reservedPreview = null;
            bool reservedShown = false;
            try
            {
                if (budgetRejected)
                {
                    Config.MediaDecoderOptions.Configure(prior with { ActivePreviewMiB = 1 });
                    long budgetBytes = Config.MediaDecoderOptions.Current.ActivePreviewMiB * 1048576L;
                    const long targetHeadroom = 1048576L;
                    long toReserve = Math.Max(0, budgetBytes - PreviewPixelBudget.Shared.PreviewBytes - targetHeadroom);
                    int reserveHeight = (int)(toReserve / (1024L * 4L));
                    if (reserveHeight > 0)
                    {
                        reservedPreview = new RenderTargetBitmap(new PixelSize(1024, reserveHeight));
                        reservedShown = PreviewPixelBudget.Shared.TryShow(reservedPreview, PreviewOwner.GalleryStrip);
                        Assert.True(reservedShown);
                    }
                }

                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                Dispatcher.UIThread.RunJobs();

                BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(model.Search, "cat"));
                BooruComponentDispatcher.WaitUntil(
                    () => view.TilePanel?.Children.Count == 1
                        && model.Search.View.Rows.Length == 1
                        && model.Search.View.Rows[0].Preview == BooruPreviewState.Loading
                        && originalStarted.Task.IsCompleted,
                    "both provider preview and saved original in flight");
                Settle(window);

                Border frame = ById<Border>(view, "BooruPreviewFrame:101");
                TileLoadingSkeleton skeleton = Assert.Single(frame.GetVisualDescendants().OfType<TileLoadingSkeleton>());
                TextBlock placeholder = Assert.Single(frame.GetVisualDescendants().OfType<TextBlock>());
                Assert.True(skeleton.IsLoading);
                Assert.True(skeleton.IsWatchingPulse);
                Assert.Equal(Texts.T("booru.ui.post.previewLoading"), placeholder.Text);

                BitmapDisposalProbe? rejectedProbe = budgetRejected ? new() : null;
                void CompleteOriginal()
                {
                    if (budgetRejected)
                    {
                        originalReady.SetResult(TrackedBitmap.FromPng(Png(1024, 1024), rejectedProbe!));
                        BooruComponentDispatcher.Wait(rejectedProbe!.Disposed, "budget rejection of oversized saved original");
                    }
                    else
                    {
                        originalReady.SetResult(null);
                    }
                    Settle(window);
                    BooruComponentDispatcher.DrainJobs();
                }

                void FailProvider()
                {
                    providerReady.SetResult(null);
                    BooruComponentDispatcher.WaitUntil(
                        () => model.Search.View.Rows[0].Preview == BooruPreviewState.Unavailable,
                        "provider preview failure");
                    Settle(window);
                }

                if (originalFirst)
                {
                    CompleteOriginal();
                    Assert.True(skeleton.IsLoading);
                    Assert.True(skeleton.IsWatchingPulse);
                    FailProvider();
                }
                else
                {
                    FailProvider();
                    Assert.True(skeleton.IsLoading);
                    Assert.True(skeleton.IsWatchingPulse);
                    CompleteOriginal();
                }

                Assert.False(skeleton.IsLoading);
                Assert.False(skeleton.IsWatchingPulse);
                Assert.False(skeleton.IsPulseActive);
                Assert.Equal(Texts.T("booru.ui.post.previewUnavailable"), placeholder.Text);
                if (rejectedProbe is not null) Assert.Equal(1, rejectedProbe.Disposals);
            }
            finally
            {
                providerReady.TrySetResult(null);
                originalReady.TrySetResult(null);
                window.Close();
                if (reservedShown && reservedPreview is not null)
                    PreviewPixelBudget.Shared.Withdraw(reservedPreview, PreviewOwner.GalleryStrip);
                reservedPreview?.Dispose();
                Config.MediaDecoderOptions.Configure(prior);
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SavedGifPreservesAnimatedSidebarPreviewAndDisposesUnusedStaticOriginal(bool originalFirst) =>
        InWindow((harness, model, view, window) =>
        {
            AvaloniaSynchronizationContext.InstallIfNeeded();
            using IDisposable motion = EnterMotionScope(MotionPolicy.On);
            // Two 8x8 frames (red and blue), 90 ms per frame, looping infinitely.
            const string encodedGif =
                "R0lGODlhCAAIAIEAAP8AAAAAAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAh+QQACQAAACwAAAAACAAIAAAIDwABCBxIsKDBgwgTKkwYEAAh+QQBCQABACwAAAAACAAIAIEAAP8AAAAAAAAAAAAIDwABCBxIsKDBgwgTKkwYEAA7";
            byte[] gifBytes = Convert.FromBase64String(encodedGif);

            BooruPost basePost = BooruUiFixtures.Post("101", sample: false).Post;
            var media = basePost.Media!.Select(variant => variant.Role == BooruMediaRole.Original
                ? variant with { Extension = ".gif", Url = new Uri("https://cdn.donmai.us/original/101.gif"), Width = 8, Height = 8 }
                : variant).ToArray();
            harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, page, true, BooruPostView.From(basePost with { Media = media }))));
            harness.Queue.States["101"] = BooruLocalState.Loaded;

            TaskCompletionSource<byte[]?> previewReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource originalStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<Bitmap?> originalReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            harness.Previews.OnPreviewAsync = (_, token) => previewReady.Task.WaitAsync(token);
            view.DecodeSavedOriginal = (_, _, _) =>
            {
                originalStarted.TrySetResult();
                return originalReady.Task;
            };

            BooruMediaSidebar sidebar = Sidebar(view);
            try
            {
                BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(model.Search, "cat"));
                BooruComponentDispatcher.WaitUntil(
                    () => sidebar.IsVisible && originalStarted.Task.IsCompleted,
                    "the sidebar to show post 101 and start its saved-original decode");
                Settle(window);

                Image preview = ById<Image>(sidebar, "BooruMediaPreview");
                BitmapDisposalProbe staticOriginalProbe = new();

                static SKColor? ReadCenterPixel(Image picture)
                {
                    if (picture.Source is not Bitmap bitmap) return null;
                    using MemoryStream stream = new();
                    bitmap.Save(stream);
                    stream.Position = 0;
                    using SKBitmap pixels = SKBitmap.Decode(stream);
                    return pixels.GetPixel(pixels.Width / 2, pixels.Height / 2);
                }

                void AssertBothFrames(string stage)
                {
                    HashSet<SKColor?> colors = [];
                    BooruComponentDispatcher.WaitUntil(() =>
                    {
                        window.UpdateLayout();
                        colors.Add(ReadCenterPixel(preview));
                        return colors.Contains(SKColors.Red) && colors.Contains(SKColors.Blue);
                    }, $"animated GIF frames during {stage}");
                }

                if (!originalFirst)
                {
                    previewReady.SetResult(gifBytes);
                    BooruComponentDispatcher.WaitUntil(
                        () => model.Search.View.Rows[0].Preview == BooruPreviewState.Ready,
                        "animated GIF preview bytes");
                    SettlePreview(sidebar, window);
                    AssertBothFrames("initial animated preview");

                    originalReady.SetResult(TrackedBitmap.FromPng(Png(64, 64), staticOriginalProbe));
                    BooruComponentDispatcher.Wait(sidebar.SavedOriginalReady, "saved original completion after animated preview");
                    BooruComponentDispatcher.Wait(staticOriginalProbe.Disposed, "disposal of unused static original");
                    Settle(window);

                    Assert.Equal(1, staticOriginalProbe.Disposals);
                    Assert.Equal(BooruGalleryPicture.Preview, sidebar.Picture);
                    AssertBothFrames("continued animation after static original completed");
                }
                else
                {
                    originalReady.SetResult(TrackedBitmap.FromPng(Png(64, 64), staticOriginalProbe));
                    BooruComponentDispatcher.Wait(sidebar.SavedOriginalReady, "initial static original in sidebar");
                    Settle(window);
                    Assert.Equal(BooruGalleryPicture.Original, sidebar.Picture);
                    Assert.Equal(0, staticOriginalProbe.Disposals);

                    previewReady.SetResult(gifBytes);
                    BooruComponentDispatcher.WaitUntil(
                        () => model.Search.View.Rows[0].Preview == BooruPreviewState.Ready,
                        "late animated GIF preview bytes");
                    BooruComponentDispatcher.Wait(staticOriginalProbe.Disposed, "disposal of superseded static original");
                    SettlePreview(sidebar, window);

                    Assert.Equal(1, staticOriginalProbe.Disposals);
                    Assert.Equal(BooruGalleryPicture.Preview, sidebar.Picture);
                    AssertBothFrames("animated preview superseding static original");
                }

                Assert.Equal(1, PreviewPixelBudget.Shared.Snapshot(PreviewOwner.BooruSidebar).Bitmaps);
            }
            finally
            {
                previewReady.TrySetResult(null);
                originalReady.TrySetResult(null);
                sidebar.Release();
                BooruComponentDispatcher.Wait(sidebar.PlaybackCleanup, "GIF playback cleanup");
            }
        });

    [Fact]
    public void ChangedMaximumWidthReplacesAffectedGridSavedOriginalsAndRechecksBeforeAdoptionWithoutRebuilding() =>
        BooruComponentDispatcher.Run(() =>
        {
            AvaloniaSynchronizationContext.InstallIfNeeded();
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruUiHarness harness = new();
            BooruPostView largeSaved = BooruUiFixtures.Post("101"); // Original 1920x1080
            BooruPostView smallSaved = BooruPostView.From(BooruUiFixtures.Post("102").Post with
            {
                Media = BooruUiFixtures.Post("102").Post.Media!.Select(media => media.Role == BooruMediaRole.Original
                    ? media with { Width = 200, Height = 100 } : media).ToArray()
            });
            BooruPostView unsaved = BooruUiFixtures.Post("103");
            harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, page, false, largeSaved, smallSaved, unsaved)));
            byte[] smallPreview = Png(64, 64);
            harness.Previews.OnPreview = _ => smallPreview;
            harness.Queue.States["101"] = BooruLocalState.Loaded;
            harness.Queue.States["102"] = BooruLocalState.Loaded;

            int maximumWidth = 2048;
            ConcurrentDictionary<string, ConcurrentQueue<(BooruGallerySampleLimits Limits, CancellationToken Token, TaskCompletionSource<Bitmap?> Ready)>> requests = new();
            using BooruWorkbenchModel model = new(harness.Services);
            using BooruWorkbenchView view = new(model, ownsModel: false);
            view.RestoreMediaSidebar(false);
            view.RestoreResultView(BooruResultView.Grid, MediaTileSize.Large, BooruTileFit.Crop);
            view.GalleryMaximumWidth = () => maximumWidth;
            view.DecodeSavedOriginal = (identity, limits, token) =>
            {
                TaskCompletionSource<Bitmap?> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
                requests.GetOrAdd(identity.PostId, _ => new()).Enqueue((limits, token, ready));
                return ready.Task;
            };

            Config.MediaDecoderOptions prior = Config.MediaDecoderOptions.Current;
            Window window = new() { Content = view, Width = 1400, Height = 900 };
            try
            {
                Config.MediaDecoderOptions.Configure(prior with { ActivePreviewMiB = 32 });
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                Dispatcher.UIThread.RunJobs();

                Image? PreviewImage(string id) => view.GetVisualDescendants().OfType<Image>()
                    .FirstOrDefault(image => AutomationProperties.GetAutomationId(image) == "BooruPreview:" + id);

                BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(model.Search, "cat"));
                BooruComponentDispatcher.WaitUntil(() => view.TilePanel?.Children.Count == 3
                    && model.Search.View.Rows.All(row => row.Preview == BooruPreviewState.Ready)
                    && PreviewImage("101")?.Source is Bitmap
                    && PreviewImage("102")?.Source is Bitmap
                    && PreviewImage("103")?.Source is Bitmap,
                    "initial large grid tiles and previews");
                Settle(window);

                BooruTilePanel panel = Assert.IsType<BooruTilePanel>(view.TilePanel);
                Control[] initialTiles = panel.Children.ToArray();
                BooruResultRevision revision = model.Search.View.ResultRevision;

                (BooruGallerySampleLimits Limits, CancellationToken Token, TaskCompletionSource<Bitmap?> Ready) req101First = default;
                (BooruGallerySampleLimits Limits, CancellationToken Token, TaskCompletionSource<Bitmap?> Ready) req102First = default;
                BooruComponentDispatcher.WaitUntil(
                    () => requests.TryGetValue("101", out var queue) && queue.TryDequeue(out req101First),
                    "first saved-original decode for 101");
                BooruComponentDispatcher.WaitUntil(
                    () => requests.TryGetValue("102", out var queue) && queue.TryDequeue(out req102First),
                    "first saved-original decode for 102");
                Assert.True(req101First.Limits.MaximumWidth > 256,
                    $"Expected initial target width > 256, got {req101First.Limits.MaximumWidth}.");
                Assert.False(req101First.Token.IsCancellationRequested);
                Assert.Equal(200, req102First.Limits.MaximumWidth);

                BitmapDisposalProbe small102Probe = new();
                req102First.Ready.SetResult(TrackedBitmap.FromPng(Png(200, 100), small102Probe));
                BooruComponentDispatcher.WaitUntil(
                    () => PreviewImage("102")?.Source is Bitmap b102 && b102.PixelSize == new PixelSize(200, 100),
                    "the small saved original for 102");
                Bitmap bound102 = Assert.IsAssignableFrom<Bitmap>(PreviewImage("102")!.Source);

                // Lowering MaximumWidth cancels and replaces 101's in-flight decode in place without rebuilding tiles or touching 102.
                maximumWidth = 256;
                view.RefreshTabTitles();
                Settle(window);

                Assert.Equal(revision, model.Search.View.ResultRevision);
                Assert.Same(panel, view.TilePanel);
                for (int i = 0; i < initialTiles.Length; i++) Assert.Same(initialTiles[i], panel.Children[i]);
                Assert.True(req101First.Token.IsCancellationRequested);

                (BooruGallerySampleLimits Limits, CancellationToken Token, TaskCompletionSource<Bitmap?> Ready) req101Second = default;
                BooruComponentDispatcher.WaitUntil(
                    () => requests.TryGetValue("101", out var queue) && queue.TryDequeue(out req101Second),
                    "bounded replacement decode for 101");
                Assert.Equal(256, req101Second.Limits.MaximumWidth);
                Assert.False(req101Second.Token.IsCancellationRequested);
                Assert.True(!requests.TryGetValue("102", out var queue102) || queue102.IsEmpty);
                Assert.Equal(0, small102Probe.Disposals);
                Assert.Same(bound102, PreviewImage("102")!.Source);

                // A late result from the superseded wider decode is disposed and never published.
                BitmapDisposalProbe stale101Probe = new();
                req101First.Ready.SetResult(TrackedBitmap.FromPng(Png(534, 300), stale101Probe));
                BooruComponentDispatcher.Wait(stale101Probe.Disposed, "disposal of stale wider decode for 101");
                Settle(window);
                Assert.Equal(1, stale101Probe.Disposals);
                Assert.NotEqual(new PixelSize(534, 300), Assert.IsAssignableFrom<Bitmap>(PreviewImage("101")!.Source).PixelSize);

                BitmapDisposalProbe bounded101Probe = new();
                req101Second.Ready.SetResult(TrackedBitmap.FromPng(Png(256, 144), bounded101Probe));
                BooruComponentDispatcher.WaitUntil(
                    () => PreviewImage("101")?.Source is Bitmap b101 && b101.PixelSize == new PixelSize(256, 144),
                    "bounded saved original for 101");
                Assert.Equal(0, bounded101Probe.Disposals);

                // Raising MaximumWidth replaces the loaded 256px original; lowering it again before RefreshTabTitles must reject adoption on re-check.
                maximumWidth = 2048;
                view.RefreshTabTitles();
                Settle(window);
                BooruComponentDispatcher.Wait(bounded101Probe.Disposed, "disposal of 256px original after raising limit");
                Assert.Equal(1, bounded101Probe.Disposals);

                (BooruGallerySampleLimits Limits, CancellationToken Token, TaskCompletionSource<Bitmap?> Ready) req101Third = default;
                BooruComponentDispatcher.WaitUntil(
                    () => requests.TryGetValue("101", out var queue) && queue.TryDequeue(out req101Third),
                    "wider decode for 101 after raising limit");
                Assert.True(req101Third.Limits.MaximumWidth > 256);
                Assert.False(req101Third.Token.IsCancellationRequested);

                maximumWidth = 256;
                BitmapDisposalProbe recheckRejectedProbe = new();
                req101Third.Ready.SetResult(TrackedBitmap.FromPng(Png(534, 300), recheckRejectedProbe));
                BooruComponentDispatcher.Wait(recheckRejectedProbe.Disposed, "rejection of oversized decode on adoption limit re-check");
                Settle(window);
                Assert.Equal(1, recheckRejectedProbe.Disposals);

                (BooruGallerySampleLimits Limits, CancellationToken Token, TaskCompletionSource<Bitmap?> Ready) req101Fourth = default;
                BooruComponentDispatcher.WaitUntil(
                    () => requests.TryGetValue("101", out var queue) && queue.TryDequeue(out req101Fourth),
                    "replacement bounded decode after adoption limit re-check");
                Assert.Equal(256, req101Fourth.Limits.MaximumWidth);

                BitmapDisposalProbe final101Probe = new();
                req101Fourth.Ready.SetResult(TrackedBitmap.FromPng(Png(256, 144), final101Probe));
                BooruComponentDispatcher.WaitUntil(
                    () => PreviewImage("101")?.Source is Bitmap finalB101 && finalB101.PixelSize == new PixelSize(256, 144),
                    "final bounded saved original for 101");
                Assert.Equal(0, final101Probe.Disposals);
                Assert.Equal(revision, model.Search.View.ResultRevision);
                Assert.Same(panel, view.TilePanel);
                for (int i = 0; i < initialTiles.Length; i++) Assert.Same(initialTiles[i], panel.Children[i]);
                Assert.Equal(0, small102Probe.Disposals);
                Assert.Same(bound102, PreviewImage("102")!.Source);
            }
            finally
            {
                foreach (var queue in requests.Values)
                    while (queue.TryDequeue(out var pending)) pending.Ready.TrySetResult(null);
                window.Close();
                Config.MediaDecoderOptions.Configure(prior);
            }
        });

    private sealed class LayoutCycleLog(ILogSink? previous) : ILogSink
    {
        internal ConcurrentQueue<string> Cycles { get; } = new();

        public bool IsEnabled(LogEventLevel level, string area) =>
            (area == "Layout" && level >= LogEventLevel.Warning) || previous?.IsEnabled(level, area) == true;

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate) =>
            Log(level, area, source, messageTemplate, []);

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
        {
            if (area == "Layout" && level >= LogEventLevel.Warning
                && (messageTemplate.Contains("cycle", StringComparison.OrdinalIgnoreCase)
                    || messageTemplate.Contains("loop", StringComparison.OrdinalIgnoreCase)))
                Cycles.Enqueue(messageTemplate + " " + string.Join(", ", propertyValues));
            if (previous?.IsEnabled(level, area) == true)
                previous.Log(level, area, source, messageTemplate, propertyValues);
        }
    }

    internal static void InWindow(Action<BooruUiHarness, BooruWorkbenchModel, BooruWorkbenchView, Window> test) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruUiHarness harness = new();
            using BooruWorkbenchModel model = new(harness.Services);
            using BooruWorkbenchView view = new(model, ownsModel: false);
            view.RestoreMediaSidebar(open: true);
            Window window = new() { Content = view, Width = 1840, Height = 920 };
            window.Show();
            try
            {
                window.PlatformImpl!.Activated?.Invoke();
                Dispatcher.UIThread.RunJobs();
                test(harness, model, view, window);
            }
            finally { window.Close(); }
        });

    internal static void Search(BooruWorkbenchModel model, BooruWorkbenchView view)
    {
        BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(model.Search, "cat"));
        BooruComponentDispatcher.WaitUntil(() => !model.Search.View.Rows.IsEmpty
            && model.Search.View.Rows.All(row => row.Preview == BooruPreviewState.Ready)
            && Sidebar(view).IsVisible, "the sidebar and result previews");
    }

    internal static void Settle(Window window)
    {
        BooruComponentDispatcher.DrainJobs();
        window.UpdateLayout();
    }

    internal static void Resize(Window window, int width)
    {
        BooruReviewTestPlatform.Resize(window, width);
        Settle(window);
    }

    internal static BooruMediaSidebar Sidebar(BooruWorkbenchView view) => ById<BooruMediaSidebar>(view, "BooruMediaSidebar");

    internal static void SettlePreview(BooruMediaSidebar sidebar, Window window)
    {
        Settle(window);
        BooruComponentDispatcher.Wait(sidebar.PreviewReady);
        Settle(window);
    }

    internal static void ExpandInfo(BooruMediaSidebar sidebar, Window window)
    {
        if (sidebar.Info.IsEffectivelyVisible && sidebar.Info.IsChecked != true)
        {
            SettlePreview(sidebar, window);
            sidebar.Info.BringIntoView();
            Settle(window);
            ContextGestures.Click(sidebar.Info);
        }
        Settle(window);
        Assert.True(sidebar.Facts.IsEffectivelyVisible);
        if (!sidebar.IsBottomDock) Assert.True(sidebar.Info.IsChecked);
    }

    internal static T ById<T>(Control root, string id) where T : Control => SidePanelDesignTests.ById<T>(root, id);

    internal static Button SourceTag(BooruMediaSidebar sidebar, string tag)
    {
        if (!sidebar.ShowsSourceTagContent) ToggleSourceTags(sidebar);
        BooruComponentDispatcher.WaitUntil(() => sidebar.Tags.Content != null, "source tags to be presented");
        ContextGestures.Settle(TopLevel.GetTopLevel(sidebar.Tags)!);
        return ById<Button>(sidebar.Tags, "BooruPanelTag:" + tag);
    }

    internal static T Fact<T>(BooruMediaSidebar sidebar, string id) where T : Control => ById<T>(sidebar.Facts, id);

    internal static Rect In(Control control, Control root) => new(control.TranslatePoint(default, root)!.Value, control.Bounds.Size);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void PressPointer(Window window, Control control, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        Settle(window);
        Point point = default;
        Visual? hit = null;
        BooruComponentDispatcher.WaitUntil(() =>
        {
            window.UpdateLayout();
            control.BringIntoView();
            window.UpdateLayout();
            point = control.TranslatePoint(new Rect(control.Bounds.Size).Center, window)!.Value;
            hit = window.InputHitTest(point) as Visual;
            return hit?.GetSelfAndVisualAncestors().Contains(control) == true;
        }, $"a pointer hit on {AutomationProperties.GetAutomationId(control)}");
        Control? target = hit?.GetSelfAndVisualAncestors().OfType<Control>()
            .FirstOrDefault(ancestor => AutomationProperties.GetAutomationId(ancestor) != null);
        Assert.True(hit is not null && hit.GetSelfAndVisualAncestors().Contains(control),
            $"Pointer at {point} hit {hit} in {target?.Name} instead of {control.Name} at {In(control, window)}.");
        window.MouseDown(point, MouseButton.Left, modifiers);
        window.MouseUp(point, MouseButton.Left, modifiers);
        Settle(window);
    }

    private static void Focus(Control control) => Assert.True(control.Focus(NavigationMethod.Directional));

    internal static Border Hit(BooruWorkbenchView view, string id) => ById<Border>(view, "BooruResult:" + id);

    private static byte[] Png(int width, int height)
    {
        using SKBitmap bitmap = new(width, height);
        bitmap.Erase(SKColors.CornflowerBlue);
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static KeyEventArgs KeyPress(Key key, Control source, KeyModifiers modifiers = KeyModifiers.None) =>
        new() { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = source };

    private sealed class BitmapDisposalProbe(Action? beforeDispose = null)
    {
        private int _disposals;
        private readonly TaskCompletionSource _disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal int Disposals => Volatile.Read(ref _disposals);
        internal Task Disposed => _disposed.Task;

        internal bool RecordDispose()
        {
            beforeDispose?.Invoke();
            bool first = Interlocked.Increment(ref _disposals) == 1;
            _disposed.TrySetResult();
            return first;
        }
    }

    private sealed class TrackedBitmap(Stream stream, BitmapDisposalProbe probe) : Bitmap(stream)
    {
        internal static TrackedBitmap FromPng(byte[] png, BitmapDisposalProbe probe)
        {
            using MemoryStream stream = new(png, writable: false);
            return new TrackedBitmap(stream, probe);
        }

        public override void Dispose()
        {
            if (probe.RecordDispose()) base.Dispose();
        }
    }

    private static IDisposable EnterMotionScope(string setting)
    {
        string? savedMotion = Environment.GetEnvironmentVariable("MEOWCHAN_MOTION");
        string? savedReduced = Environment.GetEnvironmentVariable("MEOWCHAN_REDUCED_MOTION");
        string savedSetting = MotionPolicy.Setting;
        bool savedOs = MotionPolicy.OsReduced;
        Environment.SetEnvironmentVariable("MEOWCHAN_MOTION", null);
        Environment.SetEnvironmentVariable("MEOWCHAN_REDUCED_MOTION", null);
        MotionPolicy.SetOsReduced(false);
        MotionPolicy.SetSetting(setting);
        MotionPolicy.Refresh();
        return new MotionScope(savedMotion, savedReduced, savedSetting, savedOs);
    }

    private sealed class MotionScope(string? motion, string? reduced, string setting, bool osReduced) : IDisposable
    {
        public void Dispose()
        {
            Environment.SetEnvironmentVariable("MEOWCHAN_MOTION", motion);
            Environment.SetEnvironmentVariable("MEOWCHAN_REDUCED_MOTION", reduced);
            MotionPolicy.SetOsReduced(osReduced);
            MotionPolicy.SetSetting(setting);
            MotionPolicy.Refresh();
        }
    }

    private sealed class SampleTime
    {
        private readonly List<(TimeSpan Due, TaskCompletionSource Ready)> _waiting = new();
        private TimeSpan _now;
        internal int Scheduled { get; private set; }

        internal SampleTime(BooruMediaSidebar sidebar) => sidebar.SampleDelayAsync = WaitAsync;

        private async Task WaitAsync(TimeSpan delay, CancellationToken token)
        {
            ++Scheduled;
            TaskCompletionSource ready = new();
            using var registration = token.Register(() => ready.TrySetCanceled(token));
            _waiting.Add((_now + delay, ready));
            await ready.Task;
        }

        internal void Advance(int milliseconds)
        {
            Dispatcher.UIThread.RunJobs();
            _now += TimeSpan.FromMilliseconds(milliseconds);
            var due = _waiting.Where(wait => wait.Due <= _now).ToArray();
            _waiting.RemoveAll(wait => wait.Due <= _now || wait.Ready.Task.IsCompleted);
            foreach (var wait in due) wait.Ready.TrySetResult();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
