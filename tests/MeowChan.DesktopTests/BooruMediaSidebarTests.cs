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
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.WorkViews;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;
using SkiaSharp;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class BooruMediaSidebarTests
{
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
        Assert.Equal(label, Assert.IsType<GalleryToolbarActionContent>(inspectorDownload.Content).FullText);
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
    [InlineData(AdaptiveMediaDockRules.BottomHeightMinimum, false)]
    [InlineData(AdaptiveMediaDockRules.BottomHeightMinimum, true)]
    [InlineData(AdaptiveMediaDockRules.BottomHeightDefault, true)]
    public void NarrowBottomDockKeepsActionsAndSourceTagsReachable(int height, bool infoOpen) => InWindow((harness, model, view, window) =>
    {
        harness.Serve(pages: 1, perPage: 2);
        view.SetResultView(BooruResultView.Grid, save: false);
        Search(model, view);
        view.RestoreMediaSidebarDock(MediaSidebarPlacement.Bottom, height);
        Resize(window, 450);

        BooruMediaSidebar sidebar = Sidebar(view);
        Assert.True(view.IsMediaSidebarAtBottom && sidebar.ShowPreview);
        Assert.False(sidebar.TagsHeader.IsEffectivelyVisible);
        Assert.Equal((double)height, sidebar.Bounds.Height, precision: 0);
        if (infoOpen) ExpandInfo(sidebar, window);

        ScrollViewer content = ById<ScrollViewer>(sidebar, "BooruMediaContentScroll");
        Assert.True(content.Viewport.Height > 0);
        AssertReachable(ById<Button>(sidebar, "BooruPanelBooruLoad:101"));
        AssertReachable(ById<Button>(sidebar, "BooruPanelBooruOpenPost:101"));
        Button sourceTags = ById<Button>(sidebar, "BooruMediaTagsFlyoutButton");
        AssertReachable(sourceTags);
        sourceTags.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BooruComponentDispatcher.WaitUntil(() => sidebar.ShowsSourceTagContent && sidebar.Tags.Content != null, "source tags in the flyout");
        Assert.Equal("BooruPanelTag:blue_eyes", AutomationProperties.GetAutomationId(ById<Button>(sidebar.Tags, "BooruPanelTag:blue_eyes")));
        sourceTags.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(sidebar.ShowsSourceTagContent);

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

    [Fact]
    public void SourceTagsComeBeforeTheCollapsedInfoDockAndFoldIndependently() => InWindow((harness, model, view, window) =>
    {
        harness.Serve(pages: 1, perPage: 2);
        view.SetResultView(BooruResultView.Grid, save: false);
        Search(model, view);
        BooruMediaSidebar sidebar = Sidebar(view);
        Settle(window);
        Control facts = ById<Control>(sidebar, "BooruMediaFacts");
        ToggleButton heading = ById<ToggleButton>(sidebar, "BooruMediaTagsHeader");
        ContentControl tags = ById<ContentControl>(sidebar, "BooruMediaTags");
        ScrollViewer content = ById<ScrollViewer>(sidebar, "BooruMediaContentScroll");
        Assert.False(sidebar.Info.IsChecked);
        Assert.False(facts.IsEffectivelyVisible);
        Assert.True(content.IsVisualAncestorOf(sidebar.Actions));
        Assert.True(content.IsVisualAncestorOf(heading));
        Assert.True(content.IsVisualAncestorOf(tags));
        Assert.False(content.IsVisualAncestorOf(sidebar.Info));
        Assert.True(In(sidebar.Actions, sidebar).Bottom < In(heading, sidebar).Top);
        Assert.True(In(heading, sidebar).Bottom <= In(tags, sidebar).Top);
        Assert.True(In(tags, sidebar).Bottom < In(sidebar.Info, sidebar).Top);
        Assert.True(heading.IsTabStop && heading.IsChecked == true);
        Assert.Equal(Texts.T("booru.tags.sourceLabel"), AutomationProperties.GetName(heading));
        Assert.Equal(Texts.T("booru.tags.sourceLabel"), ToolTip.GetTip(heading));
        Assert.Equal(Texts.T("booru.tags.sourceLabel"), AutomationProperties.GetName(heading));
        Assert.Equal(Texts.T("booru.toolbar.hideTags"), AutomationProperties.GetHelpText(heading));
        Assert.Equal(Texts.T("booru.tags.sourceCount", 3), ById<TextBlock>(heading, "BooruMediaTagsCount").Text);
        Assert.Contains(sidebar.GetVisualDescendants().OfType<Button>(), button => button.Name?.StartsWith("BooruPanelTag:") == true);

        ContextGestures.Click(heading);
        Settle(window);
        Assert.False(heading.IsChecked);
        Assert.False(tags.IsVisible);
        Assert.Null(tags.Content);
        Assert.Equal(Texts.T("booru.tags.sourceLabel"), ToolTip.GetTip(heading));
        Assert.Equal(Texts.T("booru.tags.sourceLabel"), AutomationProperties.GetName(heading));
        Assert.Equal(Texts.T("booru.toolbar.showTags"), AutomationProperties.GetHelpText(heading));
        Assert.Equal(Texts.T("booru.tags.sourceCount", 3), ById<TextBlock>(heading, "BooruMediaTagsCount").Text);
        // The fold is a session state: another post keeps it, and no tag tree is built while it is folded.
        Focus(Hit(view, "102"));
        Settle(window);
        Assert.Null(tags.Content);
        view.SetResultView(BooruResultView.List, save: false);
        view.SetResultView(BooruResultView.Grid, save: false);
        Settle(window);
        Assert.True(heading.IsEffectivelyVisible);
        Assert.False(heading.IsChecked);
        Assert.Null(tags.Content);
        ContextGestures.Click(heading);
        Settle(window);
        Assert.True(tags.IsVisible);
        Assert.Contains(sidebar.GetVisualDescendants().OfType<Button>(), button => button.Name?.StartsWith("BooruPanelTag:") == true);
        Assert.False(sidebar.Info.IsChecked);
    });

    [Fact]
    public void SwitchingViewsShowsSourceTagsOnlyInGridAndGallery() => InWindow((harness, model, view, window) =>
    {
        window.PlatformImpl!.Resize(window.ClientSize.WithHeight(520), WindowResizeReason.User);
        view.ApplyMediaSidebarWidthForTests(560);
        view.ResultTagsShown = () => 3;
        harness.Serve(pages: 1, perPage: 1);
        Search(model, view);
        Settle(window);
        BooruMediaSidebar sidebar = Sidebar(view);
        ExpandInfo(sidebar, window);
        Focus(sidebar.Info);
        AssertListDetails();
        Rect infoPosition = In(sidebar.Info, sidebar);
        AssertFactsBelowInfo();
        double listPreviewHeight = sidebar.OpenGallery.Bounds.Height;

        view.ViewToggle.SelectedIndex = 1;
        AssertSourceTags();
        Assert.True(sidebar.Info.IsFocused);
        Rect gridInfo = In(sidebar.Info, sidebar);
        Assert.Equal(infoPosition, gridInfo);
        AssertFactsBelowInfo();
        Assert.True(In(sidebar.OpenGallery, sidebar).Bottom <= gridInfo.Top);
        Assert.InRange(sidebar.OpenGallery.Bounds.Height, 1, listPreviewHeight - 1);

        view.ViewToggle.SelectedIndex = 0;
        AssertListDetails();
        Assert.True(sidebar.Info.IsFocused);
        Assert.Equal(listPreviewHeight, sidebar.OpenGallery.Bounds.Height);

        view.ViewToggle.SelectedIndex = 2;
        AssertSourceTags();
        Assert.False(sidebar.OpenGallery.IsEffectivelyVisible);
        Assert.True(sidebar.Info.IsChecked);
        AssertFactsBelowInfo();
        Focus(ById<Button>(sidebar.Tags, "BooruPanelTag:blue_eyes"));

        view.ViewToggle.SelectedIndex = 0;
        AssertListDetails();
        Assert.True(sidebar.Info.IsFocused);
        Assert.Equal(infoPosition, In(sidebar.Info, sidebar));
        Assert.Equal(listPreviewHeight, sidebar.OpenGallery.Bounds.Height);
        PressPointer(window, ById<Button>(Hit(view, "101"), BooruWorkbenchView.ResultTagPrefix + "101:blue_eyes"));
        Assert.Equal("cat blue_eyes", model.Search.View.Input);
        Assert.Equal(1, harness.Search.Requests);

        void AssertFactsBelowInfo()
        {
            Control header = ById<Control>(sidebar, "BooruMediaInfoHeader");
            ScrollViewer facts = ById<ScrollViewer>(sidebar, "BooruMediaFacts");
            Assert.True(facts.IsEffectivelyVisible && facts.Bounds.Height > 0);
            Assert.Equal(In(header, sidebar).Bottom, In(facts, sidebar).Top, precision: 0);
            Assert.Equal(sidebar.Bounds.Height, In(facts, sidebar).Bottom, precision: 0);
        }

        void AssertListDetails()
        {
            Assert.False(sidebar.TagsHeader.IsVisible);
            Assert.False(sidebar.Tags.IsVisible);
            Assert.Null(sidebar.Tags.Content);
            Settle(window);
            Assert.True(sidebar.OpenGallery.IsEffectivelyVisible);
            Assert.True(sidebar.Actions.IsEffectivelyVisible);
            Assert.True(sidebar.Info.IsEffectivelyVisible && sidebar.Info.IsChecked == true);
        }

        void AssertSourceTags()
        {
            Assert.True(sidebar.TagsHeader.IsVisible);
            Assert.True(sidebar.Tags.IsVisible);
            Assert.NotNull(sidebar.Tags.Content);
            Settle(window);
            Assert.True(ById<Button>(sidebar.Tags, "BooruPanelTag:blue_eyes").IsEffectivelyVisible);
            Assert.True(In(sidebar.Actions, sidebar).Bottom < In(sidebar.TagsHeader, sidebar).Top);
        }
    });

    [Fact]
    public void TheInfoToggleAndShortcutPersistTheBooruChoiceInTheProfile() => InWindow((harness, model, view, window) =>
    {
        using TempDirectory directory = new();
        File.WriteAllText(Path.Combine(directory.Path, "settings.json"), """{"MediaSidebarInfo":"Always","MediaSidebarFacts":true}""");
        Config config = Config.LoadConfig(directory.Path);
        view.MediaSidebarSettings = new QuickSettingsHost
        {
            CurrentConfig = () => config,
            SaveAsync = update =>
            {
                update(config);
                config.SaveConfig(directory.Path);
                return Task.CompletedTask;
            }
        };
        harness.Serve(pages: 1, perPage: 2);
        Search(model, view);
        BooruMediaSidebar sidebar = Sidebar(view);
        ToggleButton info = ById<ToggleButton>(sidebar, "BooruMediaInfo");
        Control facts = ById<Control>(sidebar, "BooruMediaFacts");
        Assert.DoesNotContain(sidebar.GetVisualDescendants().OfType<Button>(), button => button.Name == "BooruMediaSettings");
        Assert.False(config.BooruMediaInfoExpanded);
        Assert.False(facts.IsEffectivelyVisible);
        Assert.False(info.IsChecked);
        Assert.Equal(Texts.T("gallery.toolbar.label.info"), AutomationProperties.GetName(info));
        Assert.Contains(CommandCatalog.ShortcutTooltipDisplay("media.sidebar.info", "booru")!,
            Assert.IsType<string>(ToolTip.GetTip(info)));
        ContextGestures.KeyStroke(info, Key.Enter, PhysicalKey.Enter);
        Assert.True(facts.IsEffectivelyVisible);
        Assert.True(LoadChoice());
        Assert.True(config.Clone().BooruMediaInfoExpanded);
        Assert.True(SettingsTransfer.CreatePortableSnapshot(config).BooruMediaInfoExpanded);

        ContextGestures.KeyStroke(info, Key.Space, PhysicalKey.Space);
        Assert.False(facts.IsEffectivelyVisible);
        Assert.False(LoadChoice());
        ContextGestures.Click(info);
        Assert.True(LoadChoice());

        Border hit = Hit(view, "101");
        Focus(hit);
        KeyEventArgs shortcut = KeyPress(Key.I, hit, KeyModifiers.Shift);
        hit.RaiseEvent(shortcut);
        Assert.True(shortcut.Handled);
        Assert.True(hit.IsFocused);
        Assert.False(info.IsChecked);
        Assert.False(LoadChoice());
        ContextGestures.Click(info);
        Assert.True(LoadChoice());

        using BooruWorkbenchView restored = new(model, ownsModel: false)
        {
            MediaSidebarSettings = view.MediaSidebarSettings
        };
        config = Config.LoadConfig(directory.Path);
        restored.RestoreMediaSidebar(open: true);
        Assert.True(restored.MediaSidebarForTests.IsVisible);
        Assert.True(restored.MediaSidebarForTests.Info.IsChecked);

        bool LoadChoice()
        {
            Config loaded = Config.LoadConfig(directory.Path);
            Assert.Null(loaded.LoadWarning);
            Assert.True(loaded.SidebarFactsVisible);
            return loaded.BooruMediaInfoExpanded;
        }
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
        MenuItem cardSearch = MenuItemById(card, MediaSourceMenu.SearchId);
        Assert.Empty(harness.Links.Opened);
        MenuItemById(cardSearch, MediaSourceMenu.SearchId + ".saucenao").Command!.Execute(null);
        MenuItemById(card, MediaSourceMenu.CopyId).Command!.Execute(null);
        Assert.Equal("https://saucenao.com/search.php?url=https%3A%2F%2Fcdn.donmai.us%2Foriginal%2F101.png", Assert.Single(harness.Links.Opened));
        Assert.Equal("zebra blue_eyes", Assert.Single(harness.Links.Copied));
        card.Close();

        Focus(Hit(view, "102"));
        Settle(window);
        Button picture = ById<Button>(Sidebar(view), "BooruMediaOpenGallery");
        ContextGestures.RightClick(picture);
        ContextMenu sidebar = Assert.IsType<ContextMenu>(picture.ContextMenu);
        MenuItem sidebarSearch = MenuItemById(sidebar, MediaSourceMenu.SearchId);
        MenuItemById(sidebarSearch, MediaSourceMenu.SearchId + ".saucenao").Command!.Execute(null);
        MenuItemById(sidebar, MediaSourceMenu.CopyId).Command!.Execute(null);
        Assert.Equal("https://saucenao.com/search.php?url=https%3A%2F%2Fdanbooru.donmai.us%2Fposts%2F102", harness.Links.Opened.Last());
        Assert.Equal("sky alice", harness.Links.Copied.Last());
    });

    private static MenuItem MenuItemById(ItemsControl menu, string id) =>
        Assert.Single(menu.Items.OfType<MenuItem>(), item => AutomationProperties.GetAutomationId(item) == id);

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

        Control sidebar = Sidebar(view);
        Assert.True(sidebar.IsVisible);
        Assert.Equal(Texts.T("booru.ui.post.title", "102"), ById<TextBlock>(sidebar, "BooruMediaTitle").Text);
        ExpandInfo(Sidebar(view), window);
        Assert.Equal("0", ById<SelectableTextBlock>(sidebar, "BooruMediaScore").Text);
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
        harness.Serve(pages: 1, perPage: 2);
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
        Click(stale);
        Assert.Empty(harness.Queue.Loads);

        Click(ById<Button>(sidebar, "BooruPanelBooruOpenPost:102"));
        Click(ById<Button>(sidebar, "BooruPanelBooruCopyLink:102"));
        Assert.Equal("https://danbooru.donmai.us/posts/102", Assert.Single(harness.Links.Opened));
        Assert.Equal("https://danbooru.donmai.us/posts/102", Assert.Single(harness.Links.Copied));
        harness.Queue.OnLoad = (post, _) =>
        {
            harness.Queue.States[post.PostId] = BooruLocalState.Loaded;
            return Task.FromResult(new BooruLoadResult(BooruLoadStatus.AlreadyLoaded));
        };
        string? ratingBeforeSave = ById<SelectableTextBlock>(sidebar, "BooruMediaRating").Text;
        string? scoreBeforeSave = ById<SelectableTextBlock>(sidebar, "BooruMediaScore").Text;
        TextBlock tagCount = ById<TextBlock>(Assert.IsType<Grid>(sidebar.TagsHeader.Content), "BooruMediaTagsCount");
        string? tagsBeforeSave = tagCount.Text;
        Click(ById<Button>(sidebar, "BooruPanelBooruLoad:102"));
        BooruComponentDispatcher.WaitUntil(() => model.Search.View.Rows[1].Load == BooruRowLoad.AlreadyLoaded
            && sidebar.GetVisualDescendants().OfType<Button>().Any(button =>
                AutomationProperties.GetAutomationId(button) == "BooruPanelBooruShowInMedia:102"), "the saved hit");
        Assert.Equal(("102", BooruLoadOrigin.Search), Assert.Single(harness.Queue.Loads));
        Settle(window);
        Assert.True(ById<Button>(Hit(view, "102"), "BooruShowInMedia:102").IsEnabled);
        // Tom, 25.11. 14:48: no local rating, tag count or tag editor in the Booru sidebar, saved or not.
        AssertNoLocalEditing(sidebar);
        Assert.Equal(ratingBeforeSave, ById<SelectableTextBlock>(sidebar, "BooruMediaRating").Text);
        Assert.Equal(scoreBeforeSave, ById<SelectableTextBlock>(sidebar, "BooruMediaScore").Text);
        Assert.Equal(tagsBeforeSave, tagCount.Text);
        Click(ById<Button>(sidebar, "BooruPanelBooruShowInMedia:102"));
        Assert.Equal("102", Assert.Single(shown));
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
            const string openId = "BooruPanelBooruOpenPost:42";
            const string copyId = "BooruPanelBooruCopyLink:42";
            Button open = ById<Button>(sidebar, openId);
            Button copy = ById<Button>(sidebar, copyId);
            Click(open);
            Click(copy);

            ComboBox picker = ById<ComboBox>(view, "BooruSourcePicker");
            picker.SelectedItem = picker.Items.OfType<ComboBoxItem>().Single(item => ReferenceEquals(item.Tag, other));
            BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(page.Model.Search, "cat"));
            Settle(window);
            Assert.Equal(otherPost.Identity, Assert.Single(page.Model.Search.View.Rows).Post.Identity);
            Assert.True(sidebar.IsEffectivelyVisible);
            Assert.True(ById<Button>(sidebar, "BooruPanelBooruLoad:42").IsEffectivelyEnabled);
            Assert.DoesNotContain(sidebar.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetAutomationId(button) is openId or copyId);

            Click(open);
            Click(copy);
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
        Control facts = ById<Control>(Sidebar(view), "BooruMediaFacts");
        Assert.DoesNotContain(facts.GetVisualDescendants(), control => control is Control item
            && AutomationProperties.GetAutomationId(item) == "BooruMediaRating");
        Assert.DoesNotContain(facts.GetVisualDescendants(), control => control is Control item
            && AutomationProperties.GetAutomationId(item) == "BooruMediaScore");

        BooruMediaSidebar sidebar = Sidebar(view);
        Focus(Hit(view, "101"));
        Button blueEyes = ById<Button>(sidebar, "BooruPanelTag:blue_eyes");
        PressPointer(window, blueEyes);
        Assert.Contains("blue_eyes", model.Search.View.Input.Split(' '));
        Assert.True(Hit(view, "101").IsFocused);
        blueEyes = ById<Button>(sidebar, "BooruPanelTag:blue_eyes");
        PressPointer(window, blueEyes, RawInputModifiers.Alt);
        Assert.Equal("cat -blue_eyes", model.Search.View.Input);
        Assert.True(Hit(view, "101").IsFocused);

        Button artist = ById<Button>(sidebar, "BooruPanelTag:sky");
        PressPointer(window, artist, RawInputModifiers.Alt);
        // DanbooruTagQuery.MaximumTagTerms limits the draft to two tag terms.
        Assert.Equal("cat -blue_eyes", model.Search.View.Input);
        Assert.True(Hit(view, "101").IsFocused);

        // The source chips stay tab stops; the panel's actions are tab stops too now (booru-design-final 3.3, "Fokus").
        Assert.True(ById<Button>(sidebar, "BooruPanelTag:cat").Focus(NavigationMethod.Tab));
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");
        blueEyes = ById<Button>(sidebar, "BooruPanelTag:blue_eyes");
        Assert.True(blueEyes.IsFocused);
        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        Settle(window);
        Assert.Equal("cat blue_eyes", model.Search.View.Input);
        Assert.True(blueEyes.IsFocused);
        Assert.Equal(1, harness.Search.Requests);
        Assert.Empty(harness.Previews.SampleRequests);
    });

    [Theory]
    [InlineData("cat", "blue_eyes", "cat blue_eyes")]
    [InlineData("cat -blue_eyes", "sky", "cat -blue_eyes")]
    public void FirstTagClickReturnsFocusWithoutRequestingASample(string draft, string tag, string expectedDraft) =>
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

            PressPointer(window, ById<Button>(sidebar, "BooruPanelTag:" + tag));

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
    public void HeaderAndActionsFollowTheControlHeightToken() => InWindow((harness, model, view, window) =>
    {
        harness.Serve(pages: 1, perPage: 1);
        Search(model, view);
        Assert.True(view.OpenGallery("101"));
        Settle(window);
        BooruMediaSidebar sidebar = Sidebar(view);
        Grid header = ById<Grid>(sidebar, "BooruMediaHeader");

        foreach (double height in new[] { 28d, 32d })
        {
            sidebar.Resources[WorkspaceTokens.SizeControl] = height;
            Settle(window);

            Assert.Equal(height, header.Bounds.Height);
            Assert.Equal(new Size(height, height), sidebar.Close.Bounds.Size);
            Assert.Equal(height, sidebar.Actions.Bounds.Height);
            Button[] buttons = sidebar.Actions.Children.OfType<Button>().Where(button => button.IsEffectivelyVisible).ToArray();
            Assert.NotEmpty(buttons);
            Assert.All(buttons, button => Assert.Equal(height, button.Bounds.Height));
            Assert.Equal(WorkspaceMetrics.Space8, In(header, sidebar).Top);
            Assert.Equal(WorkspaceMetrics.Space8, In(sidebar.Actions, sidebar).Top - In(header, sidebar).Bottom);
        }
    });

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("ru")]
    public void OptionalActionsStayOnTheRowWhileTheyFit(string language) => InWindow((harness, model, view, window) =>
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
            BooruComponentDispatcher.WaitUntil(() => model.Search.View.Rows[0].Load == BooruRowLoad.AlreadyLoaded,
                "the saved hit");

            BooruMediaSidebar sidebar = Sidebar(view);
            ActionLabelRow actions = sidebar.Actions;
            foreach (int width in new[] { 360, 480, 660 })
            {
                view.ApplyMediaSidebarWidthForTests(width);
                Settle(window);
                Assert.Equal(width, sidebar.Bounds.Width);
                Button[] secondary = actions.Children.OfType<Button>().Where(ActionLabelRow.GetOptional).ToArray();
                Assert.Equal(3, secondary.Length);
                var labels = secondary.Select(button => Assert.IsType<GalleryToolbarActionContent>(button.Content)).ToArray();
                Assert.All(secondary, button =>
                {
                    Assert.True(ActionLabelRow.OnRow(button), $"{button.Name} should fit at {width} DIP.");
                    AssertActionLabelFits(button, requireLabel: false);
                });
                foreach (var label in labels.Where(label => label.ShowLabel))
                    Assert.DoesNotContain(label.Label.TextLayout.TextLines, line => line.HasCollapsed);

                Button more = ById<Button>(actions, "BooruPanelPostActions:101");
                double free = actions.Bounds.Width - In(more, actions).Right;
                Assert.InRange(free, -0.5, actions.Bounds.Width);
                if (labels.FirstOrDefault(label => !label.ShowLabel) is { } nextLabel)
                    Assert.True(free + 0.5 < nextLabel.FullLabelWidth,
                        $"'{nextLabel.Text}' has room for its label at {width} DIP.");

                Assert.Equal("search", IconButtons.KeyOf(more));
                Assert.Equal(Texts.T(MediaSourceMenu.SearchId), AutomationProperties.GetName(more));
                Click(more);
                ContextMenu menu = Assert.IsType<ContextMenu>(more.ContextMenu);
                Assert.Contains(menu.Items.OfType<MenuItem>(), item =>
                    AutomationProperties.GetAutomationId(item) == MediaSourceMenu.SearchId + ".saucenao");
                menu.Close();
            }

            view.ApplyMediaSidebarWidthForTests(658);
            Assert.True(view.OpenGallery("101"));
            Settle(window);
            Assert.Equal(658, sidebar.Bounds.Width);
            Button galleryMore = ById<Button>(actions, "BooruPanelPostActions:101");
            Assert.Equal("more-horizontal", IconButtons.KeyOf(galleryMore));
            Click(galleryMore);
            ContextMenu galleryMenu = Assert.IsType<ContextMenu>(galleryMore.ContextMenu);
            Assert.Equal(new[] { "BooruGalleryOpenWindow", "window.fullscreen", MediaSourceMenu.SearchId },
                galleryMenu.Items.OfType<MenuItem>().Select(AutomationProperties.GetAutomationId));
            galleryMenu.Close();
        }
        finally { Texts.SetLanguage(previousLanguage); }
    });

    [Theory]
    [InlineData("de")]
    [InlineData("ru")]
    public void SidebarKeepsAFullActionRowAndEnoughResultsWidth(string language) => InWindow((harness, model, view, window) =>
    {
        Texts.SetLanguage(language);
        harness.Serve(pages: 1, perPage: 2);
        Search(model, view);
        foreach (BooruResultView mode in new[] { BooruResultView.List, BooruResultView.Grid })
        {
            view.SetResultView(mode, save: false);
            // The default of the shared media panel width (360 DIP); Tom, 26.11.: “nicht draggable, also immer gleiche Größe … mehr wie
            // die anderen”, so the width comes from the shared setting and the handle (see the handle tests below).
            foreach (int width in new[] { 900, 1152, 1840 })
            {
                Resize(window, width);
                Control sidebar = Sidebar(view);
                Assert.True(sidebar.IsVisible);
                Assert.Equal(360, sidebar.Bounds.Width);
                ScrollViewer results = ById<ScrollViewer>(view, "BooruResultScroll");
                Assert.True(results.Viewport.Width >= 480);
                Assert.True(results.Extent.Width <= results.Viewport.Width + 1);
                Control actions = ById<Control>(sidebar, "BooruMediaActions");
                Button[] buttons = new[] { "BooruLoad", "BooruCopyLink", "BooruOpenPost" }
                    .Select(action => ById<Button>(sidebar, $"BooruPanel{action}:101")).ToArray();
                Button more = ById<Button>(sidebar, "BooruPanelPostActions:101");
                Assert.All(buttons.Take(language == "ru" ? 2 : 3), button => Assert.True(button.IsEffectivelyVisible));
                Button[] direct = buttons.Where(button => button.IsEffectivelyVisible).ToArray();
                Assert.All(direct.Append(more), button =>
                {
                    Assert.True(button.Focusable && button.IsTabStop && button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
                    Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)));
                    Assert.Equal(In(buttons[0], actions).Y, In(button, actions).Y);
                    Assert.InRange(In(button, actions).Right, 0, actions.Bounds.Width);
                });
                Assert.All(direct, button => AssertActionLabelFits(button, requireLabel: false));
                Assert.Equal(ActionLabelRow.ItemGap, In(more, actions).Left - In(direct[^1], actions).Right, precision: 0);
                Assert.True(buttons[0].Bounds.Width < actions.Bounds.Width - WorkspaceMetrics.InputHeight);
                AssertLinkAction(buttons[1], BooruWorkbenchView.MenuCopyLink, harness.Links.Copied);
                AssertLinkAction(buttons[2], BooruWorkbenchView.MenuOpenPost, harness.Links.Opened);
                if (width == 1840)
                {
                    view.ApplyMediaSidebarWidthForTests(800);
                    Settle(window);
                    Assert.All(buttons, button =>
                    {
                        Assert.True(button.IsEffectivelyVisible);
                        AssertActionLabelFits(button, requireLabel: true);
                    });
                    view.ApplyMediaSidebarWidthForTests(360);
                    Settle(window);
                }

                void AssertLinkAction(Button button, string id, List<string> invoked)
                {
                    invoked.Clear();
                    if (button.IsEffectivelyVisible)
                    {
                        ContextGestures.Click(button);
                    }
                    else
                    {
                        ContextGestures.Click(more);
                        ContextMenu menu = Assert.IsType<ContextMenu>(more.ContextMenu);
                        Assert.True(menu.IsOpen);
                        MenuItem item = BooruResultActionsTests.Item(menu, id);
                        Assert.True(item.IsEffectivelyEnabled);
                        BooruResultActionsTests.Click(item);
                    }
                    Settle(window);
                    Assert.Equal("https://danbooru.donmai.us/posts/101", Assert.Single(invoked));
                }
            }
        }
        // Inline down to 728 DIP of page width (480 hits + 8 + the smallest panel of 240).
        Resize(window, 800);
        Assert.True(Sidebar(view).IsVisible);
        Assert.False(view.IsMediaSidebarAtBottom);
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
    public void NarrowWindowShrinksThenHidesAndKeepsTheSavedWidth() => InWindow((harness, model, view, window) =>
    {
        List<int> saved = new();
        view.ReadMediaSidebarWidth = () => 600;
        view.SaveMediaSidebarWidth = saved.Add;
        harness.Serve(pages: 1, perPage: 2);
        Search(model, view);
        BooruMediaSidebar sidebar = Sidebar(view);
        Grid column = Assert.IsType<Grid>(sidebar.Parent);
        Grid layout = Assert.IsType<Grid>(column.Parent);
        Resize(window, 1840);
        Assert.Equal(600, sidebar.Bounds.Width);

        Resize(window, 1000);
        Assert.True(sidebar.IsVisible);
        double room = layout.Bounds.Width - 480 - 8;
        Assert.True(room < 600, $"room {room}");
        Assert.InRange(sidebar.Bounds.Width, room - 0.5, room + 0.5);
        Assert.True(ById<Control>(view, "BooruResultScroll").Bounds.Width >= 480 - 0.5);
        GridSplitter handle = ById<GridSplitter>(view, "BooruMediaHandle");
        Assert.True(handle.Focus());
        handle.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Tab, Source = handle });
        Settle(window);
        Assert.Empty(saved);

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
    public void SidebarLinkButtonsFollowTheWorkViewOverflowPolicy() => InWindow((harness, model, view, window) =>
    {
        view.ApplyWorkView(WorkView.Barebones, viewChanged: true);
        harness.Serve(pages: 1, perPage: 1);
        Search(model, view);
        Settle(window);

        Control sidebar = Sidebar(view);
        Button load = ById<Button>(sidebar, "BooruPanelBooruLoad:101");
        Button open = ById<Button>(sidebar, "BooruPanelBooruOpenPost:101");
        Button copy = ById<Button>(sidebar, "BooruPanelBooruCopyLink:101");
        Assert.True(load.IsEffectivelyVisible);
        Button more = ById<Button>(sidebar, "BooruPanelPostActions:101");
        foreach (WorkView mode in new[] { WorkView.Barebones, WorkView.Advanced, WorkView.Barebones })
        {
            view.ApplyWorkView(mode, viewChanged: true);
            Settle(window);
            Assert.True(load.IsEffectivelyVisible);
            Assert.True(open.IsEffectivelyVisible && open.IsEnabled && open.Focusable && open.IsTabStop);
            Assert.True(copy.IsEffectivelyVisible && copy.IsEnabled && copy.Focusable && copy.IsTabStop);
            Click(more);
            ContextMenu menu = Assert.IsType<ContextMenu>(more.ContextMenu);
            Assert.True(menu.IsOpen);
            Assert.True(menu.Items.OfType<MenuItem>().Count() >= 2);
            Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), item =>
                AutomationProperties.GetAutomationId(item) is BooruWorkbenchView.MenuCopyLink or BooruWorkbenchView.MenuOpenPost);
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
        Control facts = ById<Control>(Sidebar(view), "BooruMediaFacts");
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
        Assert.True(hit.IsFocused);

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

    [Theory]
    [InlineData(nameof(BooruResultView.List))]
    [InlineData(nameof(BooruResultView.Grid))]
    [InlineData(nameof(BooruResultView.Gallery))]
    public void InfoOpensBelowItsHeaderAndStaysAtTheBottomAcrossPosts(string resultView) => InWindow((harness, model, view, window) =>
    {
        BooruResultView mode = Enum.Parse<BooruResultView>(resultView);
        Texts.SetLanguage("en");
        BooruPostView portrait = BooruUiFixtures.Post("102", score: 0);
        portrait = BooruPostView.From(portrait.Post with
        {
            CreatedAt = null,
            FavoriteCount = null,
            Media = portrait.Post.Media!.Select(media => media.Role == BooruMediaRole.Original
                ? media with { Width = 1000, Height = 1500 } : media).ToArray()
        });
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("101"), portrait)));
        Search(model, view);
        if (mode == BooruResultView.Gallery) Assert.True(view.OpenGallery("101"));
        else view.SetResultView(mode, save: false);
        window.Activate();
        Settle(window);
        BooruMediaSidebar sidebar = Sidebar(view);
        Border infoHeader = ById<Border>(sidebar, "BooruMediaInfoHeader");
        ToggleButton info = ById<ToggleButton>(sidebar, "BooruMediaInfo");
        ScrollViewer facts = ById<ScrollViewer>(sidebar, "BooruMediaFacts");
        ScrollViewer content = ById<ScrollViewer>(sidebar, "BooruMediaContentScroll");
        Control actions = ById<Control>(sidebar, "BooruMediaActions");
        Control tags = ById<Control>(sidebar, "BooruMediaTags");
        Control media = ById<Control>(sidebar, "BooruMediaOpenGallery");
        Control close = ById<Control>(sidebar, "BooruMediaClose");
        TextBlock title = ById<TextBlock>(sidebar, "BooruMediaTitle");
        Assert.Equal(Texts.T("booru.ui.post.title", "101"), title.Text);
        Assert.Equal(In(sidebar.Select, sidebar).Center.Y, In(title, sidebar).Center.Y, precision: 0);
        Assert.False(info.IsChecked);
        Assert.False(facts.IsEffectivelyVisible);
        Assert.All(new[] { close, actions }, control => Assert.True(control.IsEffectivelyVisible));
        Assert.Equal(mode != BooruResultView.List, tags.IsEffectivelyVisible);
        Assert.Equal(mode != BooruResultView.Gallery, media.IsEffectivelyVisible);
        if (media.IsEffectivelyVisible)
        {
            Assert.True(In(title, sidebar).Bottom <= In(media, sidebar).Top);
            Assert.True(media.Bounds.Height > 0);
            Assert.True(In(media, sidebar).Bottom <= In(actions, sidebar).Top);
        }
        Assert.False(content.IsVisualAncestorOf(infoHeader));
        Assert.False(content.IsVisualAncestorOf(facts));
        Assert.Same(info, infoHeader.Child);
        Assert.Equal(new Thickness(0, 1, 0, 0), infoHeader.BorderThickness);
        Assert.Equal(window.FindResource(window.ActualThemeVariant, "Workspace.Divider"), infoHeader.BorderBrush);
        Rect collapsedHeader = AssertHeaderAfterContent();
        Assert.Equal(sidebar.Bounds.Height, collapsedHeader.Bottom, precision: 0);
        if (mode == BooruResultView.Gallery)
        {
            Control grip = ById<Control>(view, "BooruGalleryHitsGrip");
            ToggleButton posts = Assert.Single(view.GetVisualDescendants().OfType<ToggleButton>(),
                button => button.Name == "BooruGalleryHitsDisclosure");
            Grid postsHeader = Assert.IsType<Grid>(posts.Parent);
            Assert.True(grip.IsEffectivelyVisible);
            Assert.Equal(infoHeader.Background, postsHeader.Background);
            Assert.Equal(In(info, view).Left, In(posts, view).Left, precision: 0);
            Assert.Equal(In(posts, view).Top - In(grip, view).Top, In(info, sidebar).Top - collapsedHeader.Top, precision: 0);
        }
        double collapsedContentHeight = content.Bounds.Height;
        ExpandInfo(sidebar, window);
        AssertExpandedLayout();
        Assert.Contains("101.png", AutomationProperties.GetName(ById<Control>(sidebar, "BooruMediaFile")));
        Assert.Contains(SizeText.Format(1_234_567), AutomationProperties.GetName(ById<Control>(sidebar, "BooruMediaSize")));
        Assert.NotNull(ById<Control>(sidebar, "BooruMediaShown"));

        Rect actionsPosition = In(actions, sidebar);
        if (mode == BooruResultView.Gallery) Assert.True(view.OpenGallery("102"));
        else view.SetCursor("102");
        Settle(window);
        Assert.Equal(Texts.T("booru.ui.post.title", "102"), title.Text);
        Assert.Equal("0", ById<SelectableTextBlock>(sidebar, "BooruMediaScore").Text);
        AssertExpandedLayout();
        Assert.Equal(actionsPosition, In(actions, sidebar));
        PressPointer(window, info);
        Assert.False(info.IsChecked);
        Assert.False(facts.IsEffectivelyVisible);
        Assert.Equal(collapsedHeader, AssertHeaderAfterContent());
        Assert.Equal(collapsedContentHeight, content.Bounds.Height);

        if (mode != BooruResultView.Gallery)
        {
            Border hit = Hit(view, "102");
            Focus(hit);
            KeyEventArgs key = KeyPress(Key.I, hit, KeyModifiers.Shift);
            hit.RaiseEvent(key);
            Assert.True(key.Handled);
            Assert.True(facts.IsEffectivelyVisible);
            Assert.True(info.IsChecked);
            Assert.True(hit.IsFocused);
        }

        // Tom, 25.11. 14:48: the disabled local stars, the tag count "0" and "Edit tags…" were useless here and are gone.
        AssertNoLocalEditing(sidebar);
        if (mode == BooruResultView.List) Assert.Null(sidebar.Tags.Content);
        else Assert.True(ById<Button>(sidebar, "BooruPanelTag:blue_eyes").IsEffectivelyEnabled);

        foreach (int width in new[] { 280, 320 })
        {
            view.ApplyMediaSidebarWidthForTests(width);
            Settle(window);
            Assert.True(close.IsEffectivelyVisible);
            Assert.InRange(In(close, sidebar).Right, 1, width);
            if (media.IsEffectivelyVisible)
                Assert.True(In(media, sidebar).Top >= Math.Max(In(title, sidebar).Bottom, In(close, sidebar).Bottom));
        }

        Rect AssertHeaderAfterContent()
        {
            Rect headerPosition = In(infoHeader, sidebar);
            Assert.Equal(0, headerPosition.Left, precision: 0);
            Assert.Equal(sidebar.Bounds.Width, headerPosition.Width, precision: 0);
            Assert.Equal(In(content, sidebar).Bottom, headerPosition.Top, precision: 0);
            return headerPosition;
        }

        void AssertExpandedLayout()
        {
            Assert.True(facts.IsEffectivelyVisible);
            Rect headerPosition = AssertHeaderAfterContent();
            Rect factsPosition = In(facts, sidebar);
            Assert.Equal(headerPosition.Bottom, factsPosition.Top, precision: 0);
            Assert.True(In(info, sidebar).Bottom <= factsPosition.Top);
            Assert.Equal(sidebar.Bounds.Height, factsPosition.Bottom, precision: 0);
            Assert.InRange(factsPosition.Height, 1, sidebar.Bounds.Height * 0.4 - headerPosition.Height + 1);
            Assert.True(content.Bounds.Height < collapsedContentHeight);
        }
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
        Button tag = ById<Button>(Sidebar(view), "BooruPanelTag:blue_eyes");
        Focus(tag);
        tag.RaiseEvent(KeyPress(Key.Escape, tag));
        Assert.True(Sidebar(view).IsVisible);
        Assert.True(config.BooruMediaSidebar);
        Assert.True(Hit(view, "102").IsFocused);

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
        Focus(ById<Button>(Sidebar(view), "BooruPanelTag:blue_eyes"));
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
            "ReaderMediaSidebarTagsEmpty", "ReaderMediaSidebarTagsToggle", "ReaderMediaSidebarTags", "ReaderMediaSidebarExpand"];
        Assert.DoesNotContain(sidebar.GetVisualDescendants().OfType<Control>(), control => control.IsEffectivelyVisible
            && AutomationProperties.GetAutomationId(control) is { } id
            && (local.Contains(id) || id.StartsWith("BooruMediaDecision", StringComparison.Ordinal)));
    }

    [Fact]
    public void SidebarHeaderHasOneRowAndTabsFromSelectionThroughCloseToActions() => InWindow((harness, model, view, window) =>
    {
        harness.Serve(pages: 1, perPage: 2);
        Search(model, view);
        view.SetResultView(BooruResultView.Gallery, save: false);
        window.Activate();
        Settle(window);
        BooruMediaSidebar sidebar = Sidebar(view);
        Grid header = ById<Grid>(sidebar, "BooruMediaHeader");
        TextBlock title = ById<TextBlock>(header, "BooruMediaTitle");
        Assert.Equal("1/2", ById<TextBlock>(view, "BooruItemStepperValue").Text);
        foreach (int width in new[] { 240, 320, 400, 560, 900 })
        {
            view.ApplyMediaSidebarWidthForTests(width);
            Settle(window);
            Assert.Equal(32, header.Bounds.Height);
            Assert.Contains("101", title.Text);
            double center = In(sidebar.Select, header).Center.Y;
            Assert.All(new Control[] { title, sidebar.Close },
                control => Assert.Equal(center, In(control, header).Center.Y, precision: 0));
            Assert.True(In(sidebar.Select, header).Right < In(title, header).Left);
            Assert.True(In(title, header).Right <= In(sidebar.Close, header).Left);
            Assert.Equal(header.Bounds.Width, In(sidebar.Close, header).Right, precision: 0);
        }
        Assert.True(sidebar.Select.Focus(NavigationMethod.Tab));
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");
        Assert.True(sidebar.Close.IsFocused);
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");
        Assert.True(ById<Button>(sidebar, "BooruPanelBooruLoad:101").IsFocused);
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
            Grid header = ById<Grid>(sidebar, "BooruMediaHeader");
            TextBlock title = ById<TextBlock>(header, "BooruMediaTitle");
            Control infoChevron = Assert.IsType<Grid>(sidebar.Info.Content).Children[0];
            Control tagsChevron = Assert.IsType<Grid>(sidebar.TagsHeader.Content).Children[0];
            string postTitle = Texts.T("booru.ui.post.title", postId);
            GalleryTagPanelPosition position = new(2, 2, More: false);

            foreach (int width in new[] { 320, 360, 560 })
            {
                view.ApplyMediaSidebarWidthForTests(width);
                Settle(window);
                Assert.True(sidebar.IsEffectivelyVisible && sidebar.TagsHeader.IsEffectivelyVisible);
                Assert.InRange(sidebar.Bounds.Width, width - 0.5, width + 0.5);
                Rect head = In(header, sidebar);
                Assert.InRange(head.Top, 7.5, 8.5);
                Assert.InRange(In(sidebar.Actions, sidebar).Top - head.Bottom, 7.5, 8.5);
                Assert.InRange(head.Height, 31.5, 32.5);

                Assert.Same(title, Assert.Single(header.GetVisualDescendants().OfType<TextBlock>()
                    .Where(text => text.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(text.Text))));
                Assert.Equal(postTitle, title.Text);
                Assert.Equal(postTitle, ToolTip.GetTip(title));
                Assert.Equal(MediaPositionText.Long(position), AutomationProperties.GetHelpText(sidebar.Select));
                Rect close = In(sidebar.Close, header);
                Assert.True(close.Width >= 32 && close.Height >= 32);
                Assert.True(In(title, header).Right <= close.Left);

                Rect info = In(sidebar.Info, sidebar), tags = In(sidebar.TagsHeader, sidebar);
                Assert.InRange(Math.Abs(info.Left - tags.Left), 0, 0.5);
                Assert.InRange(Math.Abs(info.Right - tags.Right), 0, 0.5);
                Assert.InRange(Math.Abs(In(infoChevron, sidebar).Left - In(tagsChevron, sidebar).Left), 0, 0.5);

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
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    internal static void Resize(Window window, int width)
    {
        BooruReviewTestPlatform.Resize(window, width);
        Settle(window);
    }

    internal static BooruMediaSidebar Sidebar(BooruWorkbenchView view) => ById<BooruMediaSidebar>(view, "BooruMediaSidebar");

    internal static void ExpandInfo(BooruMediaSidebar sidebar, Window window)
    {
        Assert.False(sidebar.Info.IsChecked);
        ContextGestures.Click(sidebar.Info);
        Settle(window);
        Assert.True(sidebar.Info.IsChecked);
    }

    internal static T ById<T>(Control root, string id) where T : Control => SidePanelDesignTests.ById<T>(root, id);

    internal static Rect In(Control control, Control root) => new(control.TranslatePoint(default, root)!.Value, control.Bounds.Size);

    internal static void AssertActionLabelFits(Button button, bool requireLabel)
    {
        TextBlock label = ById<TextBlock>(button, AutomationProperties.GetAutomationId(button) + ":Label");
        if (label.Opacity == 0)
        {
            Assert.False(requireLabel, $"The action label '{label.Text}' should be visible when there is room.");
            // Tom, 25.11. 14:55: the labeled actions share the row's width, so an icon-only one keeps at least a square.
            Assert.True(button.Bounds.Width >= button.Bounds.Height - 0.5, $"{button.Name} is narrower than its height.");
            return;
        }

        Assert.InRange(In(label, button).Right, 0, button.Bounds.Width - button.BorderThickness.Right - button.Padding.Right + 0.5);
    }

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
