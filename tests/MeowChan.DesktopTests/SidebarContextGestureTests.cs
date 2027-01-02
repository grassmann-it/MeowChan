using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Ratings;
using MeowChan.Storage;
using MeowChan.Tags;
using Microsoft.Data.Sqlite;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class SidebarContextGestureTests
{
    private static readonly ResourceId Thread = new("fixture", "g", "42");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TaggingSidebarContextClickTargetsThePictureAndReturnsToItsRow(bool mac) => Run(async (window, _) =>
    {
        MediaPage media = await OpenMediaAsync(window);
        TagQueueItem[] entries = media.Grid.Items.OfType<MediaLibraryTileRow>()
            .OrderBy(row => row.Entry.Name).Select(row => TagQueueItem.From(row.Entry, DateTimeOffset.UnixEpoch)!).ToArray();
        Assert.Equal(2, entries.Length);
        await window.SessionHost.EnqueueTagQueueAsync(entries);
        Assert.True(window.ShowTaggingPage());
        using TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
        await BooruTestSupport.WaitAsync(() =>
        {
            window.UpdateLayout();
            return page.IsPanelShown && page.Queue.Contains(entries[1].Key);
        }, "the Tagging queue and sidebar to be shown");
        ListBox list = SidePanelDesignTests.ById<ListBox>(page, "tagging.list");
        ReaderMediaSidebar sidebar = SidePanelDesignTests.ById<ReaderMediaSidebar>(page, "TaggingPanel");
        Image picture = Picture(sidebar);
        var row = Assert.Single(list.Items.OfType<TaggingQueueRow>(), row => row.Key == entries[1].Key);
        list.SelectedItem = row;
        page.FocusContent(row.Key);
        // The post summary is read separately after the picture is exposed. Its
        // section changes the frame height even when the image metadata is ready.
        MediaInfoSections sections = Assert.IsType<MediaInfoSections>(sidebar.SectionFocusScope);
        MediaInfoSection post = Assert.Single(sections.Sections, section => section.Kind == MediaInfoSectionKind.Post);
        await BooruTestSupport.WaitAsync(() =>
        {
            window.UpdateLayout();
            return sidebar.HeaderLine.Contains("b.png", StringComparison.Ordinal)
                && picture.IsEffectivelyVisible && picture.Source != null && sidebar.CanUseMediaActions
                && sidebar.MetadataTask.IsCompleted && sidebar.IsLocalPictureExposed && !sidebar.IsShowingStalePicture
                && post.HasContent;
        }, "the Tagging sidebar image and archived post for b.png");
        Control frame = SidePanelDesignTests.ById<Control>(sidebar, "ReaderMediaSidebarFrame");
        var clipboard = Assert.IsAssignableFrom<IClipboard>(window.Clipboard);
        await clipboard.SetTextAsync("before the context click");
        ContextClick.MacOSForTests = mac;
        try
        {
            // Entering the auto-hide stage reveals its bars. For the 19 × 13 fixture
            // even a small shift can leave the pointer over the frame instead.
            await BooruTestSupport.WaitAsync(() =>
            {
                ContextGestures.Settle(window);
                ContextGestures.CommitRender(window);
                if (picture.TranslatePoint(new Rect(picture.Bounds.Size).Center, window) is not { } center) return false;
                window.MouseMove(center);
                ContextGestures.Settle(window);
                return post.HasContent && picture.IsPointerOver && sidebar.CanUseMediaActions && !sidebar.IsShowingStalePicture
                    && picture.TranslatePoint(new Rect(picture.Bounds.Size).Center, window) is { } current
                    && current.Equals(center);
            }, "the pointer over the settled b.png picture");
            string route = await ContextGestures.TraceCenterClickAsync(window, picture,
                mac ? MouseButton.Left : MouseButton.Right, mac ? RawInputModifiers.Control : RawInputModifiers.None);
            Assert.True(frame.ContextMenu?.IsOpen == true,
                $"mac={mac}, menu={frame.ContextMenu != null}, exposed={sidebar.IsLocalPictureExposed}, stale={sidebar.IsShowingStalePicture}, {route}");
            ContextMenu menu = Assert.IsType<ContextMenu>(frame.ContextMenu);
            Assert.True(menu.IsOpen);
            MenuItem fileName = FindFileCommand(menu, "media.copy-file-name");
            await BooruTestSupport.WaitAsync(() => menu.IsOpen && fileName.IsEffectivelyEnabled,
                "the verified filename action for b.png");
            ClickFileCommand(menu, fileName, window);
            Assert.Equal("b.png", await clipboard.TryGetTextAsync());
            Assert.False(menu.IsOpen);
            ContextGestures.Settle(window);
            Assert.True(Assert.IsType<ListBoxItem>(list.ContainerFromItem(row)).IsFocused);
        }
        finally { ContextClick.MacOSForTests = null; }
    });

    [Fact]
    public void VideoSettingsFromTheMediaSidebarReachTheActiveControllerAndTheSavedProfile() => Run(async (window, _) =>
    {
        MediaPage page = await OpenMediaAsync(window);
        page.ApplyLayout(page.PageLayout with { Panel = true }, save: false);
        page.Grid.SelectedItem = Assert.Single(page.Grid.Items.OfType<MediaLibraryTileRow>(), row => row.Entry.Name == "a.png");
        ReaderMediaSidebar sidebar = await MediaSidebarAsync(window, page, "a.png");
        Image picture = Picture(sidebar);
        await ToggleAsync(SettingsFieldId.ReaderSidebarVideoAutoplay, () => !page.PanelVideoController.Options.SidebarAutoplay);
        await ToggleAsync(SettingsFieldId.ReaderSidebarVideoLoop, () => !page.PanelVideoController.Options.SidebarLoop);
        await ToggleAsync(SettingsFieldId.ReaderSidebarVideoStartMuted, () => page.PanelVideoController.Options.SidebarStartMuted);
        Config saved = Config.LoadConfig(window.SessionHost.ProfileDirectory);
        Assert.False(saved.ReaderSidebarVideoAutoplay);
        Assert.False(saved.ReaderSidebarVideoLoop);
        Assert.True(saved.ReaderSidebarVideoStartMuted);

        var (reader, _) = await OpenReaderAsync(window);
        await BooruTestSupport.WaitAsync(() => !reader.InlineVideo.Options.SidebarAutoplay
            && !reader.InlineVideo.Options.SidebarLoop && reader.InlineVideo.Options.SidebarStartMuted,
            "the Reader controller to share the saved preferences");

        async Task ToggleAsync(string field, Func<bool> applied)
        {
            ContextGestures.RightClick(picture);
            ContextMenu menu = Assert.IsType<ContextMenu>(page.MediaMenu);
            Assert.True(menu.IsOpen);
            MenuProbe.Entry video = Assert.Single(MenuProbe.Entries(menu), entry => entry.Id == "media.stage.video");
            MenuProbe.Entry setting = Assert.Single(video.Children, entry => entry.Id == field);
            video.Item.IsSubMenuOpen = true;
            ContextGestures.Settle(window);
            ContextGestures.ClickMenuItem(setting.Item, Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(setting.Item)));
            await BooruTestSupport.WaitAsync(applied, "the active controller to apply " + field);
        }
    });

    [Theory]
    [InlineData("menu")]
    [InlineData("media.rating.edit")]
    [InlineData("media.tags.edit")]
    public void MediaPanelEditorWritesOnlyToTheShownMediumOfAMultipleSelection(string action) => Run(async (window, _) =>
    {
        MediaPage page = await OpenMediaAsync(window);
        MediaLibraryTileRow a = Assert.Single(page.Grid.Items.OfType<MediaLibraryTileRow>(), row => row.Entry.Name == "a.png");
        MediaLibraryTileRow b = Assert.Single(page.Grid.Items.OfType<MediaLibraryTileRow>(), row => row.Entry.Name == "b.png");
        page.ApplyLayout(page.PageLayout with { Panel = true }, save: false);
        page.Grid.SelectedItem = a;
        page.Grid.Selection.Select(b.Index);
        ReaderMediaSidebar sidebar = await MediaSidebarAsync(window, page, "b.png");
        Assert.Equal(2, page.Grid.Selection.Count);

        QuickTagSurface surface;
        if (action == "menu")
        {
            ContextGestures.RightClick(Picture(sidebar));
            surface = await OpenTagsAsync(page.MediaMenu, sidebar);
        }
        else
        {
            await sidebar.MetadataTask;
            KeyGesture gesture = Assert.IsType<KeyGesture>(CommandBindings.Gesture(action));
            RawInputModifiers modifiers = action == "media.tags.edit"
                ? RawInputModifiers.Shift | (gesture.KeyModifiers.HasFlag(KeyModifiers.Meta) ? RawInputModifiers.Meta : RawInputModifiers.Control)
                : RawInputModifiers.None;
            ContextGestures.KeyStroke(sidebar.Frame, gesture.Key, action == "media.tags.edit" ? PhysicalKey.T : PhysicalKey.R, modifiers);
            surface = await WaitForTagTargetAsync(sidebar);
            await BooruTestSupport.WaitAsync(() => surface.Input.IsKeyboardFocusWithin,
                "the panel tag input to take keyboard focus");
        }
        Assert.Equal(2, page.Grid.Selection.Count);
        surface.Input.Text = "panel-tag";
        Assert.True(await surface.CommitTypedAsync());

        PrivateTagStoreSnapshot saved = ReadSavedTags(window);
        Assert.Empty(saved.TagsOf(Assert.IsAssignableFrom<MediaTagSubject>(MediaTagSubjects.Of(a.Entry))));
        Assert.Equal("panel-tag", Assert.Single(saved.TagsOf(Assert.IsAssignableFrom<MediaTagSubject>(MediaTagSubjects.Of(b.Entry)))).Name.Display);
        FavoriteAssetKey target = Assert.IsType<FavoriteAssetKey>(MediaLibraryFilterEngine.AssetKey(b.Entry));
        QuickTagPopover? popover = QuickTagPopover.Current;
        if (popover != null)
        {
            Assert.True(Assert.IsType<GalleryDecisionRow>(popover.DecisionRow).RequestRating(5));
            await popover.DecisionWrite.WaitAsync(BooruComponentDispatcher.Cancellation);
        }
        else
        {
            MediaStageBar bar = Assert.IsType<MediaStageBar>(sidebar.StageBar);
            var stars = Assert.IsAssignableFrom<Control>(bar[MediaStageSlot.Rating]);
            ToggleButton fifth = stars.GetVisualDescendants().OfType<ToggleButton>().ElementAt(4);
            Assert.True(fifth.IsEffectivelyVisible && fifth.IsEffectivelyEnabled);
            ContextGestures.CommitRender(window);
            ContextGestures.Click(fifth);
        }
        await BooruTestSupport.WaitAsync(() => window.SessionHost.GetMediaRatings().Count != 0, "the requested rating to persist");
        MediaRatingEntry persisted = Assert.Single(window.SessionHost.GetMediaRatings());
        Assert.Equal(target, persisted.Key);
        Assert.Equal(5, persisted.Value);
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void MediaPanelGesturesFollowTheNewOccurrenceOfTheSameTile(bool useFilter, bool keyboardTag) => Run(async (window, media) =>
    {
        MediaPage page = await OpenMediaAsync(window, tileCount: 1);
        MediaLibraryTileRow first = Assert.Single(page.Grid.Items.OfType<MediaLibraryTileRow>());
        Assert.Equal(2, first.Tile.Occurrences.Count);
        Assert.NotEqual(media[0].Subject, media[1].Subject);
        page.ApplyLayout(page.PageLayout with { Panel = true }, save: false);
        page.Grid.SelectedItem = first;
        ReaderMediaSidebar sidebar = await MediaSidebarAsync(window, page, "a.png");
        await page.PanelTask;
        Control frame = SidePanelDesignTests.ById<Control>(sidebar, "ReaderMediaSidebarFrame");
        Image picture = Picture(sidebar);
        List<string> galleryPaths = [];
        page.OpenGallery = async (entries, start) =>
        {
            IReadOnlyList<GalleryEntry> resolved = await MediaLibraryGallery.ResolveAsync([entries[start]],
                window.SessionHost.OpenArchiveReaderAsync, MediaAssetReader.OpenAsync);
            galleryPaths.Add(Assert.Single(resolved).Asset.Path);
        };
        List<string> externalPaths = [];
        window.OpenFileForTests = path => { externalPaths.Add(path); return Task.CompletedTask; };

        if (useFilter)
        {
            page.FocusSearch();
            window.KeyTextInput("b.png");
        }
        else ContextGestures.Click(page.SortDirectionButton);
        await MediaSidebarAsync(window, page, "b.png");
        await page.PanelTask;
        Assert.Equal(1, page.Grid.ItemCount);
        Assert.Equal(first.Entry.Sha256, page.PanelRow!.Entry.Sha256);
        Assert.Equal(Path.GetDirectoryName(media[1].Path), page.PanelRow.Entry.Directory);

        Assert.True(page.NameFilter.Focus());
        ContextGestures.Click(picture);
        await BooruTestSupport.WaitAsync(() => galleryPaths.Count != 0, "one picture click to open the new occurrence in the gallery");
        Assert.Equal(media[1].Path, Assert.Single(galleryPaths));

        ContextGestures.MiddleClick(picture);
        await BooruTestSupport.WaitAsync(() => externalPaths.Count != 0, "the new occurrence to open externally");
        Assert.Equal(media[1].Path, Assert.Single(externalPaths));

        PrivateTagStoreSnapshot before = ReadSavedTags(window);
        QuickTagSurface draft = await OpenEditorAsync();
        draft.Input.Text = "discarded-occurrence";
        if (draft.FindAncestorOfType<MediaTagDock>() is { } tagDock) ContextGestures.Click(tagDock.Header);
        else if (draft.FindAncestorOfType<MediaInfoSection>() is { Kind: MediaInfoSectionKind.Tags } drawer)
            ContextGestures.Click(drawer.Header);
        else ContextGestures.Click(draft.CloseButton);
        await BooruTestSupport.WaitAsync(() => !draft.IsEffectivelyVisible || !draft.IsAttachedToVisualTree(), "the draft to close");
        PrivateTagStoreSnapshot discarded = ReadSavedTags(window);
        Assert.Equal(before.Revision, discarded.Revision);
        Assert.Empty(discarded.MediaAssignments);

        QuickTagSurface editor = await OpenEditorAsync();
        Assert.Equal(1, editor.Session.Target.Coverage().Total);
        editor.Input.Text = "new-occurrence";
        Assert.True(await editor.CommitTypedAsync());
        PrivateTagStoreSnapshot saved = ReadSavedTags(window);
        Assert.Equal(before.Revision + 1, saved.Revision);
        Assert.Single(saved.MediaAssignments);
        Assert.Empty(saved.ThreadAssignments);
        Assert.Empty(saved.LocalAssignments);
        Assert.Empty(saved.TagsOf(media[0].Subject));
        Assert.Equal("new-occurrence", Assert.Single(saved.TagsOf(media[1].Subject)).Name.Display);

        async Task<QuickTagSurface> OpenEditorAsync()
        {
            if (!keyboardTag)
            {
                ContextGestures.RightClick(picture);
                return await OpenTagsAsync(page.MediaMenu, sidebar);
            }
            ContextGestures.KeyStroke(frame, Key.R, PhysicalKey.R);
            return await WaitForTagTargetAsync(sidebar);
        }
    }, identicalOccurrences: true);

    [Fact]
    public void ReaderPanelMenuRetiresTheTagEditorWhenTheAttachmentChangesInTheSamePost() => Run(async (window, media) =>
    {
        (ArchivePage page, ReaderMediaSidebar sidebar) = await OpenReaderAsync(window);
        ContextGestures.RightClick(Picture(sidebar));
        QuickTagSurface surface = await OpenTagsAsync(page.ArchiveMediaMenu);
        QuickTagPopover editor = Assert.IsType<QuickTagPopover>(window.ArchiveTagPopover);
        surface.Input.Text = "stale-draft";

        page.SelectMediaSidebarIndex(1);
        Assert.Equal(Thread, page.CurrentThread?.Summary.Id);
        await BooruTestSupport.WaitAsync(() => sidebar.HeaderLine.Contains("b.png", StringComparison.Ordinal) && Picture(sidebar).IsVisible,
            "the Reader to show b.png");
        await surface.CommitTypedAsync();
        Assert.Equal(QuickTagPopoverCloseReason.Stale, editor.Reason);
        Assert.Empty(ReadSavedTags(window).TagsOf(media[0].Subject));
        Assert.Empty(ReadSavedTags(window).TagsOf(media[1].Subject));

        ContextGestures.RightClick(Picture(sidebar));
        QuickTagSurface next = await OpenTagsAsync(page.ArchiveMediaMenu);
        next.Input.Text = "current-tag";
        Assert.True(await next.CommitTypedAsync());
        Assert.Empty(ReadSavedTags(window).TagsOf(media[0].Subject));
        Assert.Equal("current-tag", Assert.Single(ReadSavedTags(window).TagsOf(media[1].Subject)).Name.Display);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AutoHideTagChipOwnsRightClickMacControlClickAndBothMenuKeys(bool reader) => Run(async (window, media) =>
    {
        DesktopSessionHost host = window.SessionHost;
        TagId id = (await host.DefinePrivateTagAsync("sky")).Tag;
        await host.SetMediaSubjectTagAsync(id, media[0].Subject, true);

        (ReaderMediaSidebar sidebar, _, Func<ContextMenu?> mediaMenu) = await OpenPreviewAsync(window, reader, mediaDockAtBottom: true);
        // The automatic list caps the Reader dock at one fifth of the page. Use the
        // explicit split so this scenario can click the direct tag action outside More.
        if (reader) window.ArchivePage.ArchiveSplitPreference = Config.ArchiveSplitWidthDefault;
        QuickTagSurface editor = await OpenDockTagEditorAsync(sidebar, expectedTags: 1);
        Button chip = Assert.Single(editor.AssignedButtons).Chip;
        Assert.True(chip.IsTabStop);
        Assert.True(chip.Focus(NavigationMethod.Tab));

        OpenChipMenu(() => ContextGestures.RightClick(chip));
        ContextClick.MacOSForTests = true;
        try { OpenChipMenu(() => ContextGestures.ControlClick(chip)); }
        finally { ContextClick.MacOSForTests = null; }
        OpenChipMenu(() => ContextGestures.MenuKey(chip));
        OpenChipMenu(() => ContextGestures.ShiftF10(chip));

        void OpenChipMenu(Action gesture)
        {
            gesture();
            ContextMenu menu = Assert.IsType<ContextMenu>(chip.ContextMenu);
            Assert.True(menu.IsOpen);
            Assert.False(mediaMenu()?.IsOpen == true);
            Assert.Equal(new[] { "tags.filter-include", "tags.copy-name", "tags.quick.stamp.menuAdd" }, MenuProbe.Entries(menu).Select(entry => entry.Id));
            menu.Close();
            ContextGestures.Settle(window);
        }
    });

    [Fact]
    public void ReaderMiddleClickOnlyOpensOnThePictureAtBothEndsOfTheGesture() => Run(async (window, media) =>
    {
        (_, ReaderMediaSidebar sidebar) = await OpenReaderAsync(window);
        List<string> opened = [];
        window.OpenFileForTests = path => { opened.Add(path); return Task.CompletedTask; };
        Image picture = Picture(sidebar);
        Button close = sidebar.Close;
        Button edit = Assert.IsType<Button>(sidebar.StageBar?.RateAndTag);

        ContextGestures.MiddleClick(close);
        ContextGestures.MiddleClick(edit);
        ContextGestures.Press(picture, MouseButton.Middle);
        ContextGestures.Release(close, MouseButton.Middle);
        ContextGestures.Press(edit, MouseButton.Middle);
        ContextGestures.Release(picture, MouseButton.Middle);
        Assert.Empty(opened);

        ContextGestures.MiddleClick(picture);
        await BooruTestSupport.WaitAsync(() => opened.Count != 0, "the shown file to open");
        Assert.Equal(media[0].Path, Assert.Single(opened));
    });

    [Fact]
    public void ReaderMiddleClickOnAnIdleVideoActivatorRequiresThePosterBounds() => Run(async (window, media) =>
    {
        (ArchivePage page, ReaderMediaSidebar sidebar) = await OpenReaderAsync(window);
        ContextGestures.Settle(window);
        List<string> opened = [];
        window.OpenFileForTests = path => { opened.Add(path); return Task.CompletedTask; };
        ReaderInlineVideoSlot slot = Assert.IsType<ReaderInlineVideoSlot>(page.SidebarInlineVideo);
        await page.InlineVideo.ConfigureAsync(page.InlineVideo.Options with { Enabled = true, SidebarAutoplay = false });
        slot.Offer(page.InlineVideo, "idle-video", _ => Task.FromResult<GalleryEntry?>(null), "Video with narrow poster");
        // Give the idle slot a wider frame than its poster and test the arranged hit area.
        sidebar.SetVideoFrameAspect(null);
        sidebar.FrameArea.MinWidth = 160;
        Image poster = Picture(sidebar);
        poster.HorizontalAlignment = HorizontalAlignment.Center;
        poster.MaxWidth = 64;
        ContextGestures.Settle(window);
        ContextGestures.CommitRender(window); // InputHitTest reads the compositor frame, not the layout
        Button activator = slot.Activator;
        Assert.True(activator.IsEffectivelyVisible);
        Panel frame = sidebar.FrameArea;
        Point posterCenter = Assert.IsType<Point>(poster.TranslatePoint(new Rect(poster.Bounds.Size).Center, frame));
        Point hitPoint = Assert.IsType<Point>(frame.TranslatePoint(posterCenter, window));
        Assert.Contains(frame, Assert.IsAssignableFrom<Visual>(window.InputHitTest(hitPoint)).GetSelfAndVisualAncestors());
        Point margin = PointOutsidePicture(frame, poster);

        ContextGestures.MiddleClick(frame, margin);
        ContextGestures.Press(frame, MouseButton.Middle, posterCenter);
        ContextGestures.Release(frame, MouseButton.Middle, margin);
        ContextGestures.Press(frame, MouseButton.Middle, margin);
        ContextGestures.Release(frame, MouseButton.Middle, posterCenter);
        Assert.Empty(opened);

        ContextGestures.MiddleClick(frame, posterCenter);
        await BooruTestSupport.WaitAsync(() => opened.Count != 0, "the file behind the displayed poster to open");
        Assert.Equal(media[0].Path, Assert.Single(opened));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PendingPreviewIgnoresClicksOnThePreviousPicture(bool reader) => Run(async (window, media) =>
    {
        (ReaderMediaSidebar sidebar, Action selectNext, Func<ContextMenu?> menu) = await OpenPreviewAsync(window, reader);
        Image picture = Picture(sidebar);
        object? oldBitmap = picture.Source;
        TaskCompletionSource decodeStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource resumeDecode = new(TaskCreationOptions.RunContinuationsAsynchronously);
        sidebar.BeforePreviewDecodeForTests = (path, token) =>
        {
            if (path != media[1].Path) return Task.CompletedTask;
            decodeStarted.TrySetResult();
            return resumeDecode.Task.WaitAsync(token);
        };
        List<string> opened = [];
        window.OpenFileForTests = path => { opened.Add(path); return Task.CompletedTask; };
        try
        {
            selectNext();
            await BooruTestSupport.WaitAsync(() => decodeStarted.Task.IsCompleted, "the decoder for b.png to be held");
            Assert.Contains("b.png", sidebar.HeaderLine);
            Assert.True(picture.IsEffectivelyVisible);
            Assert.True(sidebar.IsDimmed);
            Assert.Same(oldBitmap, picture.Source);

            ContextGestures.RightClick(picture);
            Assert.False(menu()?.IsOpen == true);
            ContextClick.MacOSForTests = true;
            try { ContextGestures.ControlClick(picture); }
            finally { ContextClick.MacOSForTests = null; }
            Assert.False(menu()?.IsOpen == true);
            ContextGestures.MiddleClick(picture);
            Assert.Empty(opened);
            Assert.Empty(ReadSavedTags(window).TagsOf(media[0].Subject));
            Assert.Empty(ReadSavedTags(window).TagsOf(media[1].Subject));

            ContextGestures.Press(picture, MouseButton.Middle);
            resumeDecode.TrySetResult();
            await BooruTestSupport.WaitAsync(() => !sidebar.IsDimmed && picture.Source != null && !ReferenceEquals(oldBitmap, picture.Source),
                "the decoder to replace a.png with b.png");
            ContextGestures.Release(picture, MouseButton.Middle);
            Assert.Empty(opened);

            ContextGestures.MiddleClick(picture);
            await BooruTestSupport.WaitAsync(() => opened.Count != 0, "the displayed b.png to open externally");
            Assert.Equal(media[1].Path, Assert.Single(opened));
            ContextGestures.RightClick(picture);
            QuickTagSurface editor = await OpenTagsAsync(menu(), reader ? null : sidebar);
            editor.Input.Text = "displayed";
            Assert.True(await editor.CommitTypedAsync());
            Assert.Empty(ReadSavedTags(window).TagsOf(media[0].Subject));
            Assert.Equal("displayed", Assert.Single(ReadSavedTags(window).TagsOf(media[1].Subject)).Name.Display);
        }
        finally
        {
            sidebar.BeforePreviewDecodeForTests = null;
            resumeDecode.TrySetResult();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TabReachesTheLastOverflowTagWithoutPointerInput(bool reader) => Run(async (window, media) =>
    {
        string[] tags = Enumerable.Range(1, 12).Select(i => $"landscape-details-{i:00}").ToArray();
        foreach (string name in tags)
            await window.SessionHost.DefineAndSetMediaSubjectTagAsync(name, media[0].Subject);
        (ReaderMediaSidebar sidebar, _, Func<ContextMenu?> menu) = await OpenPreviewAsync(window, reader, mediaDockAtBottom: true);
        Button rate = Assert.IsType<Button>(sidebar.StageBar?.RateAndTag);
        await BooruTestSupport.WaitAsync(() => rate.IsEffectivelyVisible && rate.IsEffectivelyEnabled, "the visible stage's rating action");
        ContextGestures.KeyStroke(rate, Key.Space, PhysicalKey.Space);
        QuickTagSurface editor = await WaitForTagTargetAsync(sidebar);
        await WaitForAssignedChipsAsync(editor, tags.Length);
        Button first = editor.AssignedButtons[0].Chip;
        Button last = editor.AssignedButtons[^1].Chip;
        Assert.True(first.Focus(NavigationMethod.Tab));
        TopLevel editorRoot = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(editor));
        Assert.Same(editorRoot, TopLevel.GetTopLevel(first));
        for (int i = 0; i < tags.Length * 2 && !last.IsFocused; i++) Tab();
        Assert.True(last.IsFocused);
        ContextGestures.ShiftF10(last);
        ContextMenu tagMenu = Assert.IsType<ContextMenu>(last.ContextMenu);
        Assert.True(tagMenu.IsOpen);
        Assert.False(menu()?.IsOpen == true);
        Assert.Contains(MenuProbe.Entries(tagMenu), entry => entry.Id == "tags.copy-name");
        tagMenu.Close();

        void Tab()
        {
            editorRoot.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            editorRoot.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            ContextGestures.Settle(editorRoot);
        }
    });

    [Fact]
    public void SavedMediaSidebarTagsOnlyItsPreviewDuringMultipleSelection() => Run(async (window, media) =>
    {
        (ArchivePage page, ReaderMediaSidebar sidebar, _) = await OpenSavedPreviewAsync(window);
        page.SelectAllMedia();
        Assert.Equal(2, page.SelectedMediaRows().Count);
        Assert.Contains("a.png", sidebar.HeaderLine);
        ContextGestures.RightClick(Picture(sidebar));
        QuickTagSurface editor = await OpenTagsAsync(page.ArchiveMediaMenu);
        editor.Input.Text = "saved-preview";
        Assert.True(await editor.CommitTypedAsync());
        Assert.Equal("saved-preview", Assert.Single(ReadSavedTags(window).TagsOf(media[0].Subject)).Name.Display);
        Assert.Empty(ReadSavedTags(window).TagsOf(media[1].Subject));
    });

    [Fact]
    public void ClosingSavedMediaTagEditorCancelsAWriteAlreadyValidatingTheFile() => Run(async (window, media) =>
    {
        (ArchivePage page, ReaderMediaSidebar sidebar, ListBox tiles) = await OpenSavedPreviewAsync(window);
        ContextGestures.RightClick(Picture(sidebar));
        QuickTagSurface editor = await OpenTagsAsync(page.ArchiveMediaMenu);
        TaskCompletionSource<CancellationToken> checkStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource resumeCheck = new(TaskCreationOptions.RunContinuationsAsynchronously);
        window.SessionHost.LocalMediaChecksForTests = async (observations, token) =>
        {
            checkStarted.TrySetResult(token);
            await resumeCheck.Task;
            return observations.Select(_ => LocalMediaCheck.Verified).ToArray();
        };
        editor.Input.Text = "closed-draft";
        Task<bool> write = editor.CommitTypedAsync();
        try
        {
            await BooruTestSupport.WaitAsync(() => checkStarted.Task.IsCompleted, "validation of the local file to be held");
            ContextGestures.Click(editor.CloseButton);
            bool canceledAtClose = (await checkStarted.Task).IsCancellationRequested;
            await WaitForSavedPictureAsync(window, sidebar, tiles, "b.png");
            resumeCheck.TrySetResult();
            await write;
            Assert.True(canceledAtClose);
            Assert.Empty(ReadSavedTags(window).TagsOf(media[0].Subject));
            Assert.Empty(ReadSavedTags(window).TagsOf(media[1].Subject));
        }
        finally
        {
            resumeCheck.TrySetResult();
            await write;
            window.SessionHost.LocalMediaChecksForTests = null;
        }
    }, loose: true);

    [Fact]
    public void AdvancedSavedMediaTagDialogClosesWhenItsPreviewChanges() => Run(async (window, media) =>
    {
        (ArchivePage page, ReaderMediaSidebar sidebar, ListBox tiles) = await OpenSavedPreviewAsync(window);
        ContextGestures.RightClick(Picture(sidebar));
        QuickTagSurface editor = await OpenTagsAsync(page.ArchiveMediaMenu);
        ContextGestures.Click(editor.AdvancedButton);
        await BooruTestSupport.WaitAsync(() => window.GalleryMediaTagWindow?.IsVisible == true, "the advanced tag editor for a.png");
        await WaitForSavedPictureAsync(window, sidebar, tiles, "b.png");
        await BooruTestSupport.WaitAsync(() => window.GalleryMediaTagWindow == null, "the advanced tag editor to close on target change");
        Assert.Empty(ReadSavedTags(window).TagsOf(media[0].Subject));
        Assert.Empty(ReadSavedTags(window).TagsOf(media[1].Subject));
    });

    [Theory]
    [InlineData("media")]
    [InlineData("posts")]
    [InlineData("saved")]
    public void SidebarContextGesturesWaitForThePictureDuringASelectionChange(string host) => Run(async (window, media) =>
    {
        TaskCompletionSource resumeDecode = new(TaskCreationOptions.RunContinuationsAsynchronously);
        (ReaderMediaSidebar sidebar, Action selectNext, Func<ContextMenu?> menu) = host == "saved"
            ? await OpenSavedPreviewWithHeldPresentationAsync(window, resumeDecode.Task)
            : await OpenPreviewAsync(window, reader: host == "posts");
        Image picture = Picture(sidebar);
        Control frame = SidePanelDesignTests.ById<Control>(sidebar, "ReaderMediaSidebarFrame");
        frame.Focusable = true;
        ContextGestures.Settle(window);
        object? previous = picture.Source;
        if (host != "saved")
            sidebar.BeforePreviewDecodeForTests = (path, token) => path == media[1].Path ? resumeDecode.Task.WaitAsync(token) : Task.CompletedTask;
        List<string> opened = [];
        window.OpenFileForTests = path => { opened.Add(path); return Task.CompletedTask; };

        try
        {
            selectNext();
            await BooruTestSupport.WaitAsync(() => sidebar.IsDimmed && sidebar.HeaderLine.Contains("b.png", StringComparison.Ordinal),
                "the next medium to be described while its picture is pending");
            Assert.Same(previous, picture.Source);
            Assert.True(picture.IsEffectivelyVisible);

            Assert.All(ContextActions(), gesture =>
            {
                gesture.Run();
                bool visible = menu()?.IsOpen == true;
                if (visible) menu()!.Close();
                ContextGestures.Settle(window);
                Assert.False(visible, gesture.Name + " opened a menu while the previous picture was visible.");
            });
            ContextGestures.MiddleClick(picture);
            Assert.Empty(opened);
            Assert.Empty(ReadSavedTags(window).TagsOf(media[0].Subject));
            Assert.Empty(ReadSavedTags(window).TagsOf(media[1].Subject));

            ContextGestures.Press(frame, MouseButton.Right, MarginPoint());
            Assert.False(menu()?.IsOpen == true);
            resumeDecode.TrySetResult();
            await BooruTestSupport.WaitAsync(() => !sidebar.IsDimmed && picture.IsEffectivelyVisible && !ReferenceEquals(previous, picture.Source),
                "the new picture to replace the previous picture");
            ContextGestures.Release(frame, MouseButton.Right, MarginPoint());
            Assert.False(menu()?.IsOpen == true);

            foreach (var (_, gesture) in ContextActions())
            {
                gesture();
                Assert.True(menu()?.IsOpen == true);
                menu()!.Close();
                ContextGestures.Settle(window);
            }
            ContextGestures.MiddleClick(picture);
            await BooruTestSupport.WaitAsync(() => opened.Count != 0, "the displayed b.png to open externally");
            Assert.Equal(media[1].Path, Assert.Single(opened));

            ContextGestures.ShiftF10(frame);
            QuickTagSurface editor = await OpenTagsAsync(menu(), host == "media" ? sidebar : null);
            editor.Input.Text = "current-preview";
            Assert.True(await editor.CommitTypedAsync());
            Assert.Empty(ReadSavedTags(window).TagsOf(media[0].Subject));
            Assert.Equal("current-preview", Assert.Single(ReadSavedTags(window).TagsOf(media[1].Subject)).Name.Display);
        }
        finally
        {
            sidebar.BeforePreviewDecodeForTests = null;
            resumeDecode.TrySetResult();
        }

        Point MarginPoint() => PointOutsidePicture(frame, picture);

        (string Name, Action Run)[] ContextActions() =>
        [
            ("Right click on the picture", () => ContextGestures.RightClick(picture)),
            ("Right click on the frame margin", () => ContextGestures.RightClick(frame, MarginPoint())),
            ("Control click on the picture", () => MacClick(picture)),
            ("Control click on the frame margin", () => MacClick(frame, MarginPoint())),
            ("Apps on the frame", () => ContextGestures.MenuKey(frame)),
            ("Shift+F10 on the frame", () => ContextGestures.ShiftF10(frame))
        ];

        static void MacClick(Control target, Point? point = null)
        {
            ContextClick.MacOSForTests = true;
            try { ContextGestures.ControlClick(target, point); }
            finally { ContextClick.MacOSForTests = null; }
        }
    });

    private static Point PointOutsidePicture(Control frame, Image picture)
    {
        TopLevel root = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(frame));
        ContextGestures.Settle(root);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Point imageOrigin = Assert.IsType<Point>(picture.TranslatePoint(default, root));
        Rect image = new(imageOrigin, picture.Bounds.Size);
        Point frameOrigin = Assert.IsType<Point>(frame.TranslatePoint(default, root));
        Rect bounds = new(frameOrigin, frame.Bounds.Size);
        Point[] candidates =
        [
            new((bounds.X + image.X) / 2, image.Center.Y),
            new((bounds.Right + image.Right) / 2, image.Center.Y),
            new(image.Center.X, (bounds.Y + image.Y) / 2),
            new(image.Center.X, (bounds.Bottom + image.Bottom) / 2)
        ];
        foreach (Point point in candidates)
            if (bounds.Contains(point) && !image.Contains(point) && root.InputHitTest(point) is Visual hit
                && hit.GetSelfAndVisualAncestors().Contains(frame))
                return Assert.IsType<Point>(root.TranslatePoint(point, frame));
        throw new InvalidOperationException($"No visible point of {frame.Name} outside the picture {image} in {bounds}.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectedMenuKeyCannotOpenTheNextPictureOnRelease(bool reader) => Run(async (window, media) =>
    {
        var (sidebar, selectNext, menu) = await OpenPreviewAsync(window, reader);
        TaskCompletionSource resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Image picture = Picture(sidebar);
        object? first = picture.Source;
        Control frame = SidePanelDesignTests.ById<Control>(sidebar, "ReaderMediaSidebarFrame");
        frame.Focusable = true;
        sidebar.BeforePreviewDecodeForTests = (path, token) => path == media[1].Path ? resume.Task.WaitAsync(token) : Task.CompletedTask;
        try
        {
            selectNext();
            await BooruTestSupport.WaitAsync(() => sidebar.IsDimmed, "the old picture during the new decode");
            Assert.Same(first, picture.Source);
            Assert.True(frame.Focus());
            window.KeyPress(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, null);
            Assert.False(menu()?.IsOpen == true);
            resume.TrySetResult();
            await BooruTestSupport.WaitAsync(() => !sidebar.IsDimmed && picture.Source != first, "the next picture");
            Assert.True(frame.IsFocused);
            window.KeyRelease(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, null);
            ContextGestures.Settle(window);
            Assert.False(menu()?.IsOpen == true, "Releasing the rejected Apps key opened the replacement's menu.");
            ContextGestures.MenuKey(frame);
            Assert.True(menu()?.IsOpen == true);
            menu()!.Close();
        }
        finally { resume.TrySetResult(); sidebar.BeforePreviewDecodeForTests = null; }
    });

    private static async Task<(ReaderMediaSidebar Sidebar, Action Next, Func<ContextMenu?> Menu)> OpenSavedPreviewWithHeldPresentationAsync(
        MainWindow window, Task resume)
    {
        (ArchivePage page, ReaderMediaSidebar sidebar, ListBox tiles) = await OpenSavedPreviewAsync(window);
        ArchiveAssetRow next = Assert.Single(tiles.Items.OfType<ArchiveAssetRow>(), item => item.Name == "b.png");
        long now = Environment.TickCount64;
        page.UseManualReaderTicks(() => now);
        return (sidebar, SelectNext, () => page.ArchiveMediaMenu);

        void SelectNext()
        {
            SynchronizationContext? previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new HeldPresentation(resume));
            try
            {
                now += ReaderMediaSidebarRules.FollowIntervalMs;
                tiles.SelectedItem = next;
                page.TickMediaSidebarFollow();
            }
            finally { SynchronizationContext.SetSynchronizationContext(previous); }
        }
    }

    private sealed class HeldPresentation(Task resume) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) => _ = PostAfterResumeAsync(callback, state);

        private async Task PostAfterResumeAsync(SendOrPostCallback callback, object? state)
        {
            await resume.ConfigureAwait(false);
            Avalonia.Threading.Dispatcher.UIThread.Post(() => callback(state));
        }
    }

    [Theory]
    [InlineData("right-click")]
    [InlineData("menu-key")]
    [InlineData("favorite")]
    [InlineData("mark")]
    [InlineData("unmark")]
    [InlineData("enter")]
    [InlineData("picture-click")]
    public void ReaderThumbnailActsOnlyForThePostAndAttachmentItShows(string input) => Run(async (window, media) =>
    {
        long now = 0;
        window.ArchivePage.UseManualReaderTicks(() => now);
        (ArchivePage page, ReaderMediaSidebar sidebar) = await OpenReaderAsync(window);
        ListBox posts = SidePanelDesignTests.ById<ListBox>(page, "ArchivePosts");
        ArchivePostRow next = Assert.Single(posts.Items.OfType<ArchivePostRow>(), post => post.Id == "44");
        Assert.False(sidebar.StripVisible);
        await AdvanceReaderStageAsync(window, page, sidebar, "b.png");
        Control frame = sidebar.Frame;
        frame.Focusable = true;
        List<GalleryEntryKey> gallery = [];
        page.OpenGallery = (_, entry, _) =>
        {
            gallery.Add(Assert.IsType<GalleryEntryKey>(entry));
            return Task.CompletedTask;
        };

        List<string> favorites = [];
        bool marked = input == "unmark";
        page.IsArchiveFavorite = _ => marked;
        page.EffectiveArchiveFavorite = _ => marked;
        page.ToggleArchiveFavoriteAsync = entry =>
        {
            favorites.Add(entry.Asset.Path);
            marked = !marked;
            return Task.CompletedTask;
        };
        page.SetArchiveFavoriteAsync = (entry, value) =>
        {
            favorites.Add(entry.Asset.Path);
            marked = value;
            return Task.CompletedTask;
        };

        Image picture = Picture(sidebar);
        bool opensGallery = input is "enter" or "picture-click";
        if (opensGallery) ContextGestures.Press(picture, MouseButton.Left);
        posts.SelectedItem = next;
        ContextGestures.Settle(window);
        Assert.Same(next, posts.SelectedItem);
        Assert.Contains("b.png", sidebar.HeaderLine);
        Assert.Equal(1, page.MediaSidebarIndex);

        if (!opensGallery)
        {
            Invoke();
            await page.FavoriteKeyTask;
            if (page.ArchiveMediaMenu is { IsOpen: true } staleMenu)
            {
                MenuProbe.Entry edit = Assert.Single(MenuProbe.Entries(staleMenu), item => item.Id == "media.rating.edit");
                if (edit.Enabled) edit.Activate();
                Assert.Null(QuickTagPopover.Current);
                if (staleMenu.IsOpen) staleMenu.Close();
            }
        }
        Assert.Empty(favorites);
        Assert.Empty(gallery);
        Assert.All(media, file => Assert.Empty(ReadSavedTags(window).TagsOf(file.Subject)));

        now += ReaderMediaSidebarRules.FollowIntervalMs;
        page.TickMediaSidebarFollow();
        await BooruTestSupport.WaitAsync(() => sidebar.HeaderLine.Contains("c.png", StringComparison.Ordinal)
            && Picture(sidebar).IsEffectivelyVisible && !sidebar.IsDimmed, "the Reader to present the next post");
        await AdvanceReaderStageAsync(window, page, sidebar, "d.png", pointer: !opensGallery);
        if (opensGallery)
        {
            ContextGestures.Release(picture, MouseButton.Left);
            Assert.Empty(gallery);
        }
        Invoke();
        await page.FavoriteKeyTask;
        switch (input)
        {
            case "right-click":
            case "menu-key":
                QuickTagSurface editor = await OpenTagsAsync(page.ArchiveMediaMenu);
                editor.Input.Text = "shown-thumbnail";
                Assert.True(await editor.CommitTypedAsync());
                PrivateTagStoreSnapshot tags = ReadSavedTags(window);
                Assert.Equal("shown-thumbnail", Assert.Single(tags.TagsOf(media[3].Subject)).Name.Display);
                Assert.All(media.Take(3), file => Assert.Empty(tags.TagsOf(file.Subject)));
                break;
            case "enter":
            case "picture-click":
                await BooruTestSupport.WaitAsync(() => gallery.Count != 0, "the stage to open the second attachment in the gallery");
                GalleryEntryKey entry = Assert.Single(gallery);
                Assert.Equal("44", entry.PostId);
                Assert.Equal(1, entry.AttachmentPosition);
                MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(entry.Asset.Directory);
                MediaAssetReference target = Assert.Single(manifest.GetPage(), candidate => candidate.AssetId == entry.Asset.AssetId);
                Assert.Equal(media[3].Path, target.Path);
                break;
            default:
                Assert.Equal(media[3].Path, Assert.Single(favorites));
                Assert.Equal(input != "unmark", marked);
                break;
        }

        void Invoke()
        {
            switch (input)
            {
                case "right-click": ContextGestures.RightClick(picture); break;
                case "menu-key": ContextGestures.MenuKey(frame); break;
                case "favorite":
                    var previous = ShortcutService.CurrentSection;
                    try
                    {
                        ShortcutService.Publish(previous.Set("favorites.toggle", [ShortcutGesture.Parse("F")]));
                        ContextGestures.KeyStroke(frame, Key.F, PhysicalKey.F);
                    }
                    finally { ShortcutService.Publish(previous); }
                    break;
                case "mark": ContextGestures.KeyStroke(frame, Key.M, PhysicalKey.M); break;
                case "unmark": ContextGestures.KeyStroke(frame, Key.U, PhysicalKey.U); break;
                case "enter": ContextGestures.KeyStroke(frame, Key.Enter, PhysicalKey.Enter); break;
                case "picture-click": ContextGestures.Click(picture, point: new Point(picture.Bounds.Width * .75, picture.Bounds.Height / 2)); break;
            }
        }
    }, readerStrip: true);

    [Fact]
    public void ReaderThumbnailWithAnOldAttachmentRevisionCannotOpenTheReplacement() => Run(async (window, _) =>
    {
        long now = 0;
        window.ArchivePage.UseManualReaderTicks(() => now);
        (ArchivePage page, ReaderMediaSidebar sidebar) = await OpenReaderAsync(window);
        ListBox posts = SidePanelDesignTests.ById<ListBox>(page, "ArchivePosts");
        ArchivePostRow post = Assert.IsType<ArchivePostRow>(posts.SelectedItem);
        ArchiveAttachmentRow old = Assert.Single(post.Attachments, item => item.Attachment.Position == 1);
        await AdvanceReaderStageAsync(window, page, sidebar, "b.png");
        Image picture = Picture(sidebar);
        string? oldKey = sidebar.Load.ShownKey;

        List<string> opened = [];
        page.OpenGallery = (_, _, _) => { opened.Add("b.png"); return Task.CompletedTask; };
        ArchiveAttachmentRow replacement = old with
        {
            Attachment = old.Attachment with { OriginalFileName = "b-revised.png", AttachmentRevisionKey = "revised" },
            OpenPreview = () => opened.Add("b-revised.png")
        };
        ArchivePostRow revised = post with { Attachments = [.. post.Attachments.Select(row => ReferenceEquals(row, old) ? replacement : row)] };
        ContextGestures.Press(picture, MouseButton.Left);
        posts.ItemsSource = new[] { revised };
        posts.SelectedItem = revised;
        now += ReaderMediaSidebarRules.FollowIntervalMs;
        page.TickMediaSidebarFollow();
        await page.MediaSidebarTask;
        Assert.Same(revised, posts.SelectedItem);
        Assert.Equal(1, page.MediaSidebarIndex);
        Assert.Contains("b-revised.png", sidebar.HeaderLine);
        Assert.NotEqual(oldKey, sidebar.DescribedMediumKey);

        ContextGestures.Release(picture, MouseButton.Left);
        Assert.Empty(opened);
        sidebar.Frame.Focusable = true;
        ContextGestures.KeyStroke(sidebar.Frame, Key.Enter, PhysicalKey.Enter);
        Assert.Equal("b-revised.png", Assert.Single(opened));
    });

    [Theory]
    [InlineData("favorites.toggle")]
    [InlineData("media.copy-path")]
    [InlineData("media.open-external")]
    public void LegacyThumbnailCommandsFollowTheDisplayedFileWhenOnlyItsChecksumChanges(string command) => Run(async (window, media) =>
    {
        long now = 0;
        window.ArchivePage.UseManualReaderTicks(() => now);
        (ArchivePage page, ReaderMediaSidebar sidebar) = await OpenReaderAsync(window);
        await AdvanceReaderStageAsync(window, page, sidebar, "b.png");
        ListBox posts = SidePanelDesignTests.ById<ListBox>(page, "ArchivePosts");
        ArchivePostRow post = Assert.IsType<ArchivePostRow>(posts.SelectedItem);
        ArchiveAttachmentRow old = Assert.Single(post.Attachments, row => row.Attachment.Position == 1);
        ArchiveAttachmentRow other = Assert.Single(post.Attachments, row => row.Attachment.Position == 0);
        Assert.Null(old.Attachment.AttachmentRevisionKey);
        TaskCompletionSource loadReplacement = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ArchiveAttachmentRow replacement = old with
        {
            Attachment = old.Attachment with { ExpectedMd5 = other.Attachment.ExpectedMd5 },
            ResolveEntry = other.ResolveEntry
        };
        replacement.SetDisplayEntry(other.DisplayEntry);
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(Path.GetDirectoryName(media[0].Path)!);
        Assert.Equal(media[1].Path, MediaAttachmentResolver.Resolve(manifest, Thread, post.Id, old.Attachment)?.Asset.Path);
        Assert.Equal(media[0].Path, MediaAttachmentResolver.Resolve(manifest, Thread, post.Id, replacement.Attachment)?.Asset.Path);

        List<string> targets = [];
        Task Record(string path) { targets.Add(path); return Task.CompletedTask; }
        page.IsArchiveFavorite = _ => false;
        page.ToggleArchiveFavoriteAsync = entry => Record(entry.Asset.Path);
        page.CopyFilePathAsync = Record;
        page.OpenMediaExternallyAsync = entry => Record(entry.Asset.Path);
        Image picture = Picture(sidebar);
        string? originalKey = sidebar.Load.ShownKey;
        await InvokeIfOpenAsync(picture);
        await BooruTestSupport.WaitAsync(() => targets.Count > 0, "the original file command");
        Assert.Equal(media[1].Path, Assert.Single(targets));
        targets.Clear();

        ArchivePostRow revised = post with { Attachments = [other, replacement] };
        posts.ItemsSource = new[] { revised };
        posts.SelectedItem = revised;
        ContextGestures.Settle(window);
        Assert.Equal(originalKey, sidebar.Load.ShownKey);
        await InvokeIfOpenAsync(picture, waitForEnabled: false);
        Assert.DoesNotContain(media[0].Path, targets);

        now += ReaderMediaSidebarRules.FollowIntervalMs;
        sidebar.BeforePreviewDecodeForTests = (path, token) => path == media[0].Path ? loadReplacement.Task.WaitAsync(token) : Task.CompletedTask;
        try
        {
            page.TickMediaSidebarFollow();
            await BooruTestSupport.WaitAsync(() => sidebar.IsShowingStalePicture && sidebar.DescribedMediumKey != originalKey,
                "the changed checksum to retire the previous picture's actions");
            await InvokeIfOpenAsync(picture, waitForEnabled: false);
            Assert.DoesNotContain(media[0].Path, targets);
        }
        finally { loadReplacement.TrySetResult(); sidebar.BeforePreviewDecodeForTests = null; }
        await page.MediaSidebarTask;
        ContextGestures.Settle(window);
        Assert.Equal(1, page.MediaSidebarIndex);
        Assert.False(sidebar.IsShowingStalePicture);
        Assert.NotEqual(originalKey, sidebar.Load.ShownKey);
        targets.Clear();
        await InvokeIfOpenAsync(picture);
        await BooruTestSupport.WaitAsync(() => targets.Count > 0, "the replacement file command");
        Assert.Equal(media[0].Path, Assert.Single(targets));

        if (command == "media.open-external")
        {
            GalleryEntry original = Assert.IsType<GalleryEntry>(await old.ResolveEntry!(CancellationToken.None));
            GalleryEntry resolved = Assert.IsType<GalleryEntry>(await replacement.ResolveEntry!(CancellationToken.None));
            await CheckLegacyFilmstripAsync(resolved, original, media[0].Path, media[1].Path);
        }

        async Task InvokeIfOpenAsync(Control item, bool waitForEnabled = true)
        {
            ContextGestures.RightClick(item);
            if (page.ArchiveMediaMenu is not { IsOpen: true } menu) return;
            MenuItem action = FindFileCommand(menu, command);
            if (waitForEnabled)
                await BooruTestSupport.WaitAsync(() => action.IsEffectivelyEnabled, "the file command to be ready");
            if (action.IsEffectivelyEnabled) ClickFileCommand(menu, action, window);
            ContextGestures.Settle(window);
            if (menu.IsOpen) menu.Close();
        }
    }, legacy: true);

    private static async Task CheckLegacyFilmstripAsync(GalleryEntry replacement, GalleryEntry original, string newPath, string oldPath)
    {
        List<string> opened = [];
        PostMediaView view = new() { Width = 460 };
        view.Configure(null, () => (280, 4), null);
        view.Items = [replacement, original];
        view.MediaAction = (action, entry) =>
        {
            Assert.Equal(InspectorPreviewAction.OpenExternal, action);
            opened.Add(entry.Asset.Path);
        };
        view.SetDecodePaused(false);
        Window owner = new() { Width = 500, Height = 520, Content = view };
        try
        {
            owner.Show();
            ContextGestures.Settle(owner);
            ContextGestures.RightClick(Assert.IsType<ListBoxItem>(view.Filmstrip.ItemAt(1)));
            ContextMenu menu = Assert.IsType<ContextMenu>(view.Filmstrip.ContextMenu);
            Assert.True(menu.IsOpen);
            MenuProbe.Entry oldAction = Assert.Single(MenuProbe.Entries(menu), item => item.Id == "media.open-external");
            oldAction.Activate();
            await BooruTestSupport.WaitAsync(() => opened.Count > 0, "the original legacy filmstrip file command");
            Assert.Equal(oldPath, Assert.Single(opened));

            // Same slot, changed entry. The old command must not address the replacement.
            view.Items = [original, replacement];
            oldAction.Item.Command!.Execute(null);
            Assert.Equal(oldPath, Assert.Single(opened));
            ContextGestures.Settle(owner);
            ContextGestures.RightClick(Assert.IsType<ListBoxItem>(view.Filmstrip.ItemAt(1)));
            menu = Assert.IsType<ContextMenu>(view.Filmstrip.ContextMenu);
            Assert.True(menu.IsOpen);
            Assert.Single(MenuProbe.Entries(menu), item => item.Id == "media.open-external").Activate();
            await BooruTestSupport.WaitAsync(() => opened.Count > 1, "the replacement legacy filmstrip file command");
            Assert.Equal(new[] { oldPath, newPath }, opened);
        }
        finally { owner.Close(); }
    }

    [Fact]
    public void ControlClickOnADetachedReaderThumbnailOpensThatFilesMenu() => Run(async (window, media) =>
    {
        (ArchivePage page, _) = await OpenReaderAsync(window);
        Control frame = page.DetachReader();
        // Drain the previous root's queued layout before the same controls join the new root.
        ContextGestures.Settle(window);
        Window detached = new() { Width = 1700, Height = 900, Content = frame };
        try
        {
            detached.Show();
            detached.PlatformImpl!.Activated?.Invoke();
            ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar);
            ContextGestures.Settle(detached);
            Assert.Same(detached, TopLevel.GetTopLevel(sidebar));
            await AdvanceReaderStageAsync(detached, page, sidebar, "b.png");
            List<string> paths = [];
            page.CopyFilePathAsync = path => { paths.Add(path); return Task.CompletedTask; };
            ContextClick.MacOSForTests = true;
            ContextGestures.ControlClick(Picture(sidebar));
            ContextMenu menu = Assert.IsType<ContextMenu>(page.ArchiveMediaMenu);
            Assert.True(menu.IsOpen);
            ClickFileCommand(menu, FindFileCommand(menu, "media.copy-path"), detached);
            Assert.Equal(media[1].Path, Assert.Single(paths));
        }
        finally
        {
            ContextClick.MacOSForTests = null;
            detached.Content = null;
            ContextGestures.Settle(detached);
            page.AttachReader(frame);
            detached.Close();
        }
    });

    [Fact]
    public void ReaderPictureOpensTheDisplayedAttachmentBeforeTheNextFollowTick() => Run(async (window, media) =>
    {
        long now = 0;
        window.ArchivePage.UseManualReaderTicks(() => now);
        (ArchivePage page, ReaderMediaSidebar sidebar) = await OpenReaderAsync(window);
        ListBox posts = SidePanelDesignTests.ById<ListBox>(page, "ArchivePosts");
        GalleryEntryKey? opened = null;
        page.OpenGallery = (_, entry, _) => { opened = entry; return Task.CompletedTask; };

        posts.SelectedItem = Assert.Single(posts.Items.OfType<ArchivePostRow>(), post => post.Id == "44");
        ContextGestures.Settle(window);
        Assert.Contains("a.png", sidebar.HeaderLine);
        ContextGestures.DoubleClick(Picture(sidebar));

        await BooruTestSupport.WaitAsync(() => opened != null, "the displayed picture to open in the gallery");
        GalleryEntryKey entry = Assert.IsType<GalleryEntryKey>(opened);
        Assert.Equal("43", entry.PostId);
        Assert.Equal(0, entry.AttachmentPosition);
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(entry.Asset.Directory);
        Assert.Equal(media[0].Path, Assert.Single(manifest.GetPage(), asset => asset.AssetId == entry.Asset.AssetId).Path);
    }, readerStrip: true);

    internal static async Task AdvanceReaderStageAsync(TopLevel root, ArchivePage page, ReaderMediaSidebar sidebar, string file, bool pointer = true)
    {
        if (pointer)
        {
            // The controls can auto-hide while the first picture is loading.
            // Enter the picture before looking for a hit on its Next button.
            await page.MediaSidebarTask.WaitAsync(BooruComponentDispatcher.Cancellation);
            ContextGestures.Settle(root);
            ContextGestures.CommitRender(root);
            Rect frame = PopupContentAssertions.VisibleBounds(sidebar.Frame, root);
            Assert.True(frame.Width > 0 && frame.Height > 0);
            root.MouseMove(frame.Center);
            ContextGestures.Settle(root);
        }
        Button next = Assert.IsType<MediaStageBar>(sidebar.StageBar).Next;
        Assert.True(next.IsEffectivelyVisible && next.IsEffectivelyEnabled);
        if (pointer) await ContextGestures.ClickStageButtonAsync(root, next);
        else ContextGestures.KeyStroke(next, Key.Space, PhysicalKey.Space);
        await BooruTestSupport.WaitAsync(() =>
        {
            root.UpdateLayout();
            return page.MediaSidebarIndex == 1 && sidebar.HeaderLine.Contains(file, StringComparison.Ordinal)
                && Picture(sidebar).IsEffectivelyVisible && !sidebar.IsShowingStalePicture;
        }, "the Reader stage to show " + file + " as the second attachment");
        await page.MediaSidebarTask;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SidebarVideoPointerActivationBelongsToTheDisplayedMedium(bool crossesPresentation) => Run(async (window, media) =>
    {
        (ArchivePage page, ReaderMediaSidebar sidebar) = await OpenReaderAsync(window);
        ReaderInlineVideoSlot slot = Assert.IsType<ReaderInlineVideoSlot>(page.SidebarInlineVideo);
        ReaderInlineVideoController controller = page.InlineVideo;
        await controller.ConfigureAsync(controller.Options with { Enabled = true, SidebarAutoplay = false });
        GalleryEntry video = await VideoEntryAsync(media[1].Path);
        MediaAssetReference poster = Assert.Single(video.Manifest.GetPage(), entry => entry.Path == media[1].Path);
        (Avalonia.Media.Imaging.Bitmap bitmap, GalleryImageInfo _) = await GalleryImageCache.DecodeAsync(video with { Asset = poster },
            new GalleryDecodeRequest.Fit(120, 120), CancellationToken.None);
        TaskCompletionSource<ReaderMediaSidebarContent> posterReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Image picture = Picture(sidebar);
        object? old = picture.Source;
        int galleryRequests = 0;
        page.OpenGallery = (_, _, _) => Task.CompletedTask;
        sidebar.GalleryRequested += (_, _) => galleryRequests++;
        int resolved = 0;
        TestVideoPlayer fake = new(Task.CompletedTask);
        Task presentation = Task.CompletedTask;
        Point? firstClick = null;
        try
        {
            if (crossesPresentation)
            {
                ContextGestures.Settle(window);
                firstClick = Assert.IsType<Point>(picture.TranslatePoint(new Rect(picture.Bounds.Size).Center, window));
                ContextGestures.Click(picture);
            }
            ReaderMediaLoadTicket ticket = sidebar.Load.Begin("next-video", (120, 120));
            sidebar.Describe("43", "b.mp4", string.Empty, true, mediumKey: "next-video");
            slot.Offer(controller, "next-video", _ =>
            {
                resolved++;
                return Task.FromResult<GalleryEntry?>(video);
            }, "b.mp4", () => galleryRequests++);
            Assert.True(await controller.PlayAsync(slot, () => fake));

            ReaderMediaSidebarImageLoad load = new(sidebar, "next-video", ticket, new GalleryFitPreferences(), () => true, CancellationToken.None);
            presentation = load.RunAsync(_ => posterReady.Task);
            Assert.Same(old, picture.Source);
            Assert.True(sidebar.IsDimmed);
            if (!crossesPresentation)
            {
                ContextGestures.Click(picture);
                await slot.ActivationTask;
                Assert.Equal(0, galleryRequests);
                Assert.Equal(0, resolved);
            }

            posterReady.TrySetResult(new ReaderMediaSidebarContent.Picture(bitmap, GalleryImageCache.Shared.Release, Playable: true));
            await presentation;
            Assert.Same(bitmap, picture.Source);
            if (firstClick is { } position)
            {
                // The video row can move the poster's center. Repeat the click at the same window position.
                ContextGestures.Settle(window);
                ContextGestures.Click(picture, point: Assert.IsType<Point>(window.TranslatePoint(position, picture)));
                await slot.ActivationTask;
                Assert.Equal(0, galleryRequests);
                Assert.Equal(0, resolved);
            }

            Point center = new Rect(picture.Bounds.Size).Center;
            ContextGestures.Click(picture, point: new Point(center.X + picture.Bounds.Width / 3, center.Y));
            await slot.ActivationTask;
            Assert.Equal(1, resolved);
            Assert.Equal(1, fake.Plays);
            Assert.Equal(0, galleryRequests);
        }
        finally
        {
            if (posterReady.TrySetResult(new ReaderMediaSidebarContent.Picture(bitmap, GalleryImageCache.Shared.Release, Playable: true)))
                await presentation;
            await controller.ReleaseAllAsync();
        }
    });

    [Fact]
    public void RejectedControlClickDoesNotStartTheMediaPanelVideoOnRelease() => Run(async (window, media) =>
    {
        var (sidebar, selectNext, menu) = await OpenPreviewAsync(window, reader: false);
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        ReaderInlineVideoSlot slot = page.EnsurePanelVideo(sidebar);
        TaskCompletionSource resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int starts = 0;
        int opens = 0;
        page.OpenGallery = (_, _) => { opens++; return Task.CompletedTask; };
        Image picture = Picture(sidebar);
        object? old = picture.Source;
        sidebar.BeforePreviewDecodeForTests = (path, token) => path == media[1].Path ? resume.Task.WaitAsync(token) : Task.CompletedTask;
        try
        {
            selectNext();
            await BooruTestSupport.WaitAsync(() => sidebar.IsDimmed && page.PanelRow?.Entry.Name == "b.png", "the pending poster");
            slot.Offer(page.PanelVideoController, MediaPage.PanelVideoKey(page.PanelRow!.Entry), _ =>
            {
                starts++;
                return Task.FromResult<GalleryEntry?>(null);
            }, "b.mp4");
            Assert.True(slot.IsOffered);
            ContextClick.MacOSForTests = true;
            ContextGestures.Press(picture, MouseButton.Left, modifiers: RawInputModifiers.Control);
            Assert.False(menu()?.IsOpen == true);
            Assert.Equal(0, starts);
            resume.TrySetResult();
            await BooruTestSupport.WaitAsync(() => !sidebar.IsDimmed && picture.Source != old, "the new poster");
            ContextGestures.Release(picture, MouseButton.Left, modifiers: RawInputModifiers.Control);
            await slot.ActivationTask;
            Assert.Equal(0, starts);
            Assert.Equal(0, opens);
            Assert.False(menu()?.IsOpen == true);
            ContextClick.MacOSForTests = null;
            ContextGestures.KeyStroke(FocusMediaTile(window, page), Key.Space, PhysicalKey.Space);
            await slot.ActivationTask;
            Assert.Equal(1, starts);
            Assert.Equal(0, opens);
        }
        finally { resume.TrySetResult(); sidebar.BeforePreviewDecodeForTests = null; ContextClick.MacOSForTests = null; }
    });

    [Fact]
    public void RejectedPlayClickReturnsFocusToTheReaderPosts() => RejectedPlayClickReturnsFocusToTheWorkingList(reader: true);

    [Fact]
    public void RejectedPlayClickReturnsFocusToTheMediaGrid() => RejectedPlayClickReturnsFocusToTheWorkingList(reader: false);

    private static void RejectedPlayClickReturnsFocusToTheWorkingList(bool reader) => Run(async (window, files) =>
    {
        var (sidebar, selectNext, _) = await OpenPreviewAsync(window, reader);
        MediaPage? media = window.MediaPageForTests;
        await (reader ? window.ArchivePage.MediaSidebarTask : media!.PanelTask);
        ContextGestures.Settle(window);
        ReaderInlineVideoSlot slot = reader ? Assert.IsType<ReaderInlineVideoSlot>(window.ArchivePage.SidebarInlineVideo)
            : media!.EnsurePanelVideo(sidebar);
        ReaderInlineVideoController controller = reader ? window.ArchivePage.InlineVideo : media!.PanelVideoController;
        await controller.ConfigureAsync(controller.Options with { Enabled = true, SidebarAutoplay = false });
        Control work = reader ? SidePanelDesignTests.ById<ListBox>(window.ArchivePage, "ArchivePosts") : media!.Grid;
        int starts = 0;
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        sidebar.BeforePreviewDecodeForTests = (path, token) => path == files[1].Path ? release.Task.WaitAsync(token) : Task.CompletedTask;
        try
        {
            selectNext();
            await BooruTestSupport.WaitAsync(() => sidebar.IsShowingStalePicture, "the pending poster");
            Control frame = SidePanelDesignTests.ById<Control>(sidebar, "ReaderMediaSidebarFrame");
            frame.Focusable = true;
            if (reader) Assert.True(frame.Focus());
            else FocusMediaTile(window, media!);
            slot.Offer(controller, "pending-video", _ => { starts++; return Task.FromResult<GalleryEntry?>(null); },
                "b.mp4", posterKey: reader ? null : MediaPage.PanelVideoKey(media!.PanelRow!.Entry));
            Assert.True(slot.IsOffered);
            Assert.True(sidebar.IsShowingStalePicture);
            ContextGestures.Settle(window);
            Image picture = Picture(sidebar);
            Control target = reader ? slot.Activator : picture;
            Assert.True(target.IsEffectivelyVisible);
            Point posterPoint = new Rect(picture.Bounds.Size).Center;
            Point position = picture.TranslatePoint(posterPoint, window)!.Value;
            window.MouseMove(position);
            await BooruTestSupport.WaitAsync(() =>
                window.InputHitTest(position) is Visual hit && (ReferenceEquals(hit, target) || target.IsVisualAncestorOf(hit)),
                "the arranged video target under the pointer");
            ContextGestures.Click(target, point: picture.TranslatePoint(posterPoint, target));
            await slot.ActivationTask;
            Assert.Equal(0, starts);
            Assert.True(work.IsKeyboardFocusWithin, "The rejected play click must return the keys to the working list.");
            if (reader)
            {
                Assert.True(slot.Activator.IsTabStop);
                ContextGestures.KeyStroke(slot.Activator, Key.Space, PhysicalKey.Space);
                await slot.ActivationTask;
                Assert.Equal(0, starts);
                Assert.True(work.IsKeyboardFocusWithin, "The rejected keyboard activation must return focus to the posts.");
            }
            else
            {
                Assert.False(slot.Activator.Focus());
                Assert.False(slot.Activator.IsTabStop);
            }
        }
        finally
        {
            release.TrySetResult();
            sidebar.BeforePreviewDecodeForTests = null;
        }
    });

    internal static Control FocusMediaTile(Window window, MediaPage page)
    {
        page.FocusGrid();
        ContextGestures.Settle(window);
        Control focused = Assert.IsAssignableFrom<Control>(window.FocusManager!.GetFocusedElement());
        Assert.Contains(page.Grid, focused.GetSelfAndVisualAncestors());
        return focused;
    }

    [Fact]
    public void InlineVideoOfferChangingDuringFactoryYieldDoesNotRegisterTheOldPlayer() => Run(async (window, media) =>
    {
        (ArchivePage page, ReaderMediaSidebar sidebar) = await OpenReaderAsync(window);
        ReaderInlineVideoSlot slot = Assert.IsType<ReaderInlineVideoSlot>(page.SidebarInlineVideo);
        ReaderInlineVideoController controller = page.InlineVideo;
        await controller.ConfigureAsync(controller.Options with { Enabled = true, SidebarAutoplay = false, MaxPlayers = 2 });
        GalleryEntry a = await VideoEntryAsync(media[0].Path);
        GalleryEntry b = await VideoEntryAsync(media[1].Path);
        TaskCompletionSource finishPausing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TestVideoPlayer blocker = new(finishPausing.Task);
        Assert.True(await controller.PlayAsync(new TestVideoOwner(), () => blocker));
        long created = controller.Created;
        TaskCompletionSource resumeFactory = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task activation = Task.CompletedTask;
        try
        {
            sidebar.Describe("43", "a.mp4", string.Empty, true, mediumKey: "video-a");
            slot.Offer(controller, "video-a", _ => Task.FromResult<GalleryEntry?>(a), "a.mp4");
            SynchronizationContext? previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new HeldPresentation(resumeFactory.Task));
            try { activation = slot.PlayAsync(); }
            finally { SynchronizationContext.SetSynchronizationContext(previous); }
            Assert.Equal(created, controller.Created);

            sidebar.Describe("43", "b.mp4", string.Empty, true, mediumKey: "video-b");
            slot.Offer(controller, "video-b", _ => Task.FromResult<GalleryEntry?>(b), "b.mp4");
            resumeFactory.TrySetResult();
            await BooruTestSupport.WaitAsync(() => activation.IsCompleted || controller.Created != created,
                "the activation to return from the factory yield");
            Assert.Equal(created, controller.Created);
            Assert.False(slot.IsLive);
            Assert.False(controller.IsLive(slot));
        }
        finally
        {
            resumeFactory.TrySetResult();
            await slot.ReleaseAsync();
            finishPausing.TrySetResult();
            await activation;
            await controller.ReleaseAllAsync();
        }
    });

    private static async Task<GalleryEntry> VideoEntryAsync(string path)
    {
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(Path.GetDirectoryName(path)!);
        MediaAssetReference asset = Assert.Single(manifest.GetPage(), entry => entry.Path == path);
        return new GalleryEntry(new GalleryAssetKey(Thread, manifest.Directory, asset.AssetId), manifest,
            asset with { OriginalFileName = Path.GetFileNameWithoutExtension(path) + ".mp4" }, null, null, false, true);
    }

    private sealed class TestVideoPlayer(Task finishPausing) : IReaderInlineVideoPlayer
    {
        internal int Plays { get; private set; }
        public bool IsPlaying { get; private set; }
        public Task StartAsync() { IsPlaying = true; return Task.CompletedTask; }
        public Task PlayAsync() { Plays++; IsPlaying = true; return Task.CompletedTask; }
        public async Task PauseAsync() { await finishPausing; IsPlaying = false; }
        public ValueTask DisposeAsync() { IsPlaying = false; return ValueTask.CompletedTask; }
    }

    private sealed class TestVideoOwner : IReaderInlineVideoOwner
    {
        public void PlayerReleased() { }
        public void CurrentChanged(bool current) { }
        public void PlaybackChanged(bool playing) { }
    }

    private static Image Picture(ReaderMediaSidebar sidebar) => SidePanelDesignTests.ById<Image>(sidebar, "ReaderMediaSidebarPicture");

    private static async Task<QuickTagSurface> OpenDockTagEditorAsync(ReaderMediaSidebar sidebar, int expectedTags)
    {
        Button rate = Assert.IsType<Button>(sidebar.StageBar?.RateAndTag);
        TopLevel root = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(sidebar));
        await BooruTestSupport.WaitAsync(() =>
        {
            ContextGestures.Settle(root);
            ContextGestures.CommitRender(root);
            if (!rate.IsEffectivelyVisible || !rate.IsEffectivelyEnabled || rate.Bounds.Width <= 0 || rate.Bounds.Height <= 0
                || rate.TranslatePoint(new Rect(rate.Bounds.Size).Center, root) is not { } center) return false;
            root.MouseMove(center);
            return root.InputHitTest(center) is Visual hit && hit.GetSelfAndVisualAncestors().Contains(rate);
        }, "the rendered stage rating action to receive the click");
        ContextGestures.Click(rate);
        QuickTagSurface editor = await WaitForTagTargetAsync(sidebar);
        await WaitForAssignedChipsAsync(editor, expectedTags);
        return editor;
    }

    private static Task WaitForAssignedChipsAsync(QuickTagSurface editor, int count) => BooruTestSupport.WaitAsync(() =>
    {
        var chips = editor.AssignedButtons;
        return chips.Count == count && chips.All(chip => chip.Chip.IsEffectivelyVisible);
    }, "the visible assigned tag chips in the editor");

    private static async Task<(ReaderMediaSidebar Sidebar, Action Next, Func<ContextMenu?> Menu)> OpenPreviewAsync(
        MainWindow window, bool reader, bool mediaDockAtBottom = false)
    {
        if (reader)
        {
            (ArchivePage archive, ReaderMediaSidebar preview) = await OpenReaderAsync(window);
            return (preview, () => archive.SelectMediaSidebarIndex(1), () => archive.ArchiveMediaMenu);
        }
        MediaPage page = await OpenMediaAsync(window);
        MediaLibraryTileRow a = Assert.Single(page.Grid.Items.OfType<MediaLibraryTileRow>(), row => row.Entry.Name == "a.png");
        MediaLibraryTileRow b = Assert.Single(page.Grid.Items.OfType<MediaLibraryTileRow>(), row => row.Entry.Name == "b.png");
        page.ApplyLayout(page.PageLayout with { Panel = true }, save: false);
        if (mediaDockAtBottom)
        {
            // The side dock displays assignments in a separate section. The bottom editor shows its own chips.
            page.ApplyPanelPlacement(MediaSidebarPlacement.Bottom, save: false);
            page.ApplyPanelDockHeight(420, save: false);
        }
        page.Grid.SelectedItem = a;
        ReaderMediaSidebar sidebar = await MediaSidebarAsync(window, page, "a.png");
        return (sidebar, () => page.Grid.SelectedItem = b, () => page.MediaMenu);
    }

    private static async Task<(ArchivePage Page, ReaderMediaSidebar Sidebar, ListBox Tiles)> OpenSavedPreviewAsync(MainWindow window)
    {
        ArchivePage page = await OpenArchiveAsync(window);
        page.MediaTilesPreference = true;
        window.UpdateLayout();
        TabControl tabs = SidePanelDesignTests.ById<TabControl>(page, "ArchiveContentTabs");
        tabs.SelectedItem = Assert.Single(tabs.Items.OfType<TabItem>(),
            tab => AutomationProperties.GetAutomationId(tab) == "ArchiveMediaTab");
        ContextGestures.Settle(window);
        ListBox tiles = SidePanelDesignTests.ById<ListBox>(page, "ArchiveMediaTiles");
        await BooruTestSupport.WaitAsync(() => tiles.ItemCount == 2 && page.IsMediaSidebarShown, "both saved media tiles and the sidebar");
        ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar);
        await WaitForSavedPictureAsync(window, sidebar, tiles, "a.png");
        return (page, sidebar, tiles);
    }

    private static async Task WaitForSavedPictureAsync(MainWindow window, ReaderMediaSidebar sidebar, ListBox tiles, string name)
    {
        ArchiveAssetRow row = Assert.Single(tiles.Items.OfType<ArchiveAssetRow>(), item => item.Name == name);
        if (!ReferenceEquals(tiles.SelectedItem, row)) tiles.SelectedItem = row;
        await BooruTestSupport.WaitAsync(() =>
        {
            window.UpdateLayout();
            return sidebar.HeaderLine.Contains(name, StringComparison.Ordinal) && Picture(sidebar).IsEffectivelyVisible && !sidebar.IsDimmed;
        }, "the Saved Media sidebar to show " + name);
    }

    private static async Task<QuickTagSurface> OpenTagsAsync(ContextMenu? activeMenu, ReaderMediaSidebar? sidebar = null)
    {
        ContextMenu menu = Assert.IsType<ContextMenu>(activeMenu);
        Assert.True(menu.IsOpen);
        Assert.Single(MenuProbe.Entries(menu), entry => entry.Id == "media.rating.edit").Activate();
        return await WaitForTagTargetAsync(sidebar);
    }

    private static MenuItem FindFileCommand(ContextMenu menu, string id) =>
        Assert.Single(MediaMenuBuilder.MenuItems(menu), item => Equals(item.Tag, id));

    private static void ClickFileCommand(ContextMenu menu, MenuItem item, TopLevel window)
    {
        if (menu.Items.OfType<MenuItem>().SingleOrDefault(parent => parent.Items.Contains(item)) is { } submenu)
        {
            submenu.IsSubMenuOpen = true;
            ContextGestures.Settle(window);
        }
        ContextGestures.ClickMenuItem(item, Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(item)));
    }

    private static async Task<QuickTagSurface> WaitForTagTargetAsync(ReaderMediaSidebar? sidebar = null)
    {
        QuickTagSurface? Inline() => sidebar?.GetVisualDescendants().OfType<QuickTagSurface>()
            .SingleOrDefault(surface => surface.IsEffectivelyVisible);

        await BooruTestSupport.WaitAsync(() => QuickTagPopover.Current is { IsOpen: true, Surface: not null }
            || Inline() is { AwaitingFirstTarget: false }, "the tag editor");
        QuickTagSurface surface;
        if (QuickTagPopover.Current is { IsOpen: true } editor)
        {
            await editor.MetadataTask.WaitAsync(BooruComponentDispatcher.Cancellation);
            Assert.True(editor.IsOpen);
            surface = Assert.IsType<QuickTagSurface>(editor.Surface);
        }
        else surface = Assert.IsType<QuickTagSurface>(Inline());
        Assert.False(surface.AwaitingFirstTarget);
        Assert.Equal(1, surface.Session.Target.Coverage().Total);
        return surface;
    }

    private static PrivateTagStoreSnapshot ReadSavedTags(MainWindow window) =>
        Assert.IsType<PrivateTagStoreSnapshot>(window.SessionHost.GetPrivateTagSnapshot().Snapshot);

    private static void Navigate(MainWindow window, Key key, PhysicalKey physicalKey, MainWindow.WorkspacePage page)
    {
        RawInputModifiers modifiers = (OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control) | RawInputModifiers.Shift;
        window.KeyPress(key, modifiers, physicalKey, null);
        window.KeyRelease(key, modifiers, physicalKey, null);
        Assert.Equal(page, window.SelectedPage);
    }

    private static async Task<MediaPage> OpenMediaAsync(MainWindow window, int tileCount = 2)
    {
        Navigate(window, Key.E, PhysicalKey.E, MainWindow.WorkspacePage.Media);
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        // A partial index with just the first file already has one tile, as
        // does the complete index with both occurrences of the same bytes.
        await BooruTestSupport.WaitAsync(() => page.Snapshot is { Complete: true }
            && page.BuildTask.IsCompleted && page.PresentTask.IsCompleted && !page.IsIndexBlockingActions
            && page.PublishedFilterRevision == page.FilterRevision && page.Grid.ItemCount == tileCount,
            $"{tileCount} saved tiles in the published index");
        await page.BuildTask;
        await page.PresentTask;
        return page;
    }

    private static async Task<ReaderMediaSidebar> MediaSidebarAsync(MainWindow window, MediaPage page, string name)
    {
        await BooruTestSupport.WaitAsync(() =>
        {
            window.UpdateLayout();
            return page.PanelRow?.Entry.Name == name && page.Panel is { } sidebar && Picture(sidebar).IsEffectivelyVisible;
        }, "the Media panel to show " + name);
        await page.PanelTask.WaitAsync(BooruComponentDispatcher.Cancellation);
        return page.Panel!;
    }

    private static async Task<ArchivePage> OpenArchiveAsync(MainWindow window)
    {
        Navigate(window, Key.A, PhysicalKey.A, MainWindow.WorkspacePage.Archive);
        ArchivePage page = window.ArchivePage;
        await page.ActivateAsync();
        await page.LoadThreadAsync(Thread);
        await page.MediaLoadTask;
        return page;
    }

    private static async Task<(ArchivePage Page, ReaderMediaSidebar Sidebar)> OpenReaderAsync(MainWindow window)
    {
        ArchivePage page = await OpenArchiveAsync(window);
        await BooruTestSupport.WaitAsync(() =>
        {
            window.UpdateLayout();
            return page.IsMediaSidebarShown && page.MediaSidebar is { } sidebar
                && sidebar.HeaderLine.Contains("a.png", StringComparison.Ordinal) && Picture(sidebar).IsEffectivelyVisible;
        }, "the Reader panel to show a.png");
        await page.MediaSidebarTask.WaitAsync(BooruComponentDispatcher.Cancellation);
        return (page, page.MediaSidebar!);
    }

    internal sealed record SavedFile(string Path, MediaTagSubject Subject);

    internal static void Run(Func<MainWindow, SavedFile[], Task> test, bool loose = false, bool identicalOccurrences = false, bool readerStrip = false, bool legacy = false,
        bool copies = false, bool unnamedSecond = false) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruComponentDispatcher.Wait(ExerciseAsync());

        async Task ExerciseAsync()
        {
            using TempDirectory profile = new();
            using TempDirectory directory = new();
            new Config
            {
                DownloadPath = Path.Combine(profile.Path, "downloads"), FirstRunSetupVersion = 1, DownloadsPaused = true,
                WorkspaceMode = "Advanced", Language = "en", ReaderMediaSidebarScope = "Always", ReaderMediaSidebarMinimumWidth = 1000,
                MediaSidebarAutoHide = true, MediaSidebarInfo = "Always", MediaSidebarPinned = false
            }.SaveConfig(profile.Path);
            SavedFile[] media = await SeedAsync(profile.Path, directory.Path, loose, identicalOccurrences, readerStrip, legacy, copies, unnamedSecond);
            await using DesktopSessionHost host = new(profile.Path, [],
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            await using MainWindow window = new(host) { Width = 1700, Height = 900, Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask;
            try { await test(window, media); }
            finally { QuickTagPopover.Current?.Close(); }
        }
    });

    private static async Task<SavedFile[]> SeedAsync(string profile, string directory, bool loose, bool identicalOccurrences, bool readerStrip, bool legacy,
        bool copies, bool unnamedSecond)
    {
        const string first = "iVBORw0KGgoAAAANSUhEUgAAABEAAAALCAIAAAAWQvFQAAAAE0lEQVR4nGNgmMlAMhrVM6oHiADlWm/EglqV/gAAAABJRU5ErkJggg==";
        const string second = "iVBORw0KGgoAAAANSUhEUgAAABMAAAANCAIAAADE7sJwAAAAFklEQVR4nGMwdgklDzGM6hzVOQR1AgDPR8TVSHrz+wAAAABJRU5ErkJggg==";
        if (legacy)
        {
            byte[] a = Convert.FromBase64String(first), b = Convert.FromBase64String(second);
            await ArchiveCleanupFixtures.AssetsAsync(directory, new("777", "original", "a.png", "a.png", a),
                new("777", "original", "b.png", "b.png", b));
            CapturedAttachment Attachment(int position, string name, byte[] bytes) =>
                new(position, "777", OriginalFileName: name, ExpectedMd5: Convert.ToBase64String(MD5.HashData(bytes)));
            CapturedPost post = new("43", 0, PostFieldPresence.All, Html: "Legacy pictures",
                Attachments: [Attachment(0, "a.png", a), Attachment(1, "b.png", b)]);
            ArchivedThreadView view = new(new(Thread, "https://fixture.invalid/g/thread/42", "Legacy files", directory,
                ThreadSourceState.Archived, true, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 1, 1), [post], [directory], true);
            await RateAndTagWindowFixture.SeedAsync(profile, view);
            // Today's writer stamps every capture. Restore the two rows as they were stored by a legacy archive.
            using (var database = ArchiveSql.OpenConnection(Path.Combine(profile, "archive.db"), SqliteOpenMode.ReadWrite))
            using (var unstamped = database.CreateCommand())
            {
                unstamped.CommandText = "UPDATE archive_attachments SET attachment_revision_key = NULL WHERE post = '43'";
                Assert.Equal(2, unstamped.ExecuteNonQuery());
            }
            MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory);
            return GallerySelection.Build(view, [manifest], allSavedVersions: true).Entries.OrderBy(entry => entry.Asset.Path)
                .Select(entry => new SavedFile(entry.Asset.Path, Assert.IsAssignableFrom<MediaTagSubject>(MediaTagSubjects.Of(entry)))).ToArray();
        }
        if (readerStrip)
        {
            const string third = "iVBORw0KGgoAAAANSUhEUgAAABcAAAARCAIAAAC5EaDqAAAAGklEQVR4nGMw36hIOWIYNWXUlFFTRk2hkSkAFVCUz4rmaxkAAAAASUVORK5CYII=";
            const string fourth = "iVBORw0KGgoAAAANSUhEUgAAAB0AAAATCAIAAADj+5EoAAAAHklEQVR4nGO4J69NC8Qwau6ouaPmjpo7au6ouUQgAIQrfTfBcPqEAAAAAElFTkSuQmCC";
            return await SeedThreadAsync(profile, directory, Thread, loose: false, unnamed: null,
                ("43", [("a.png", first), ("b.png", second)]), ("44", [("c.png", third), ("d.png", fourth)]));
        }
        if (!identicalOccurrences)
            return await SeedThreadAsync(profile, directory, Thread, loose, unnamedSecond ? "b.png" : null,
                ("43", [("a.png", first), ("b.png", copies ? first : second)]));

        SavedFile[] original = await SeedThreadAsync(profile, Path.Combine(directory, "first"), Thread, loose: false, unnamed: null, ("43", [("a.png", first)]));
        SavedFile[] duplicate = await SeedThreadAsync(profile, Path.Combine(directory, "second"), new("fixture", "g", "44"),
            loose: false, unnamed: null, ("45", [("b.png", first)]));
        return [.. original, .. duplicate];
    }

    // unnamed: the file whose capture carries no original file name (an attachment the board sent without one).
    private static async Task<SavedFile[]> SeedThreadAsync(string profile, string directory, ResourceId threadId, bool loose, string? unnamed,
        params (string PostId, (string Name, string Encoded)[] Pictures)[] fixtures)
    {
        Directory.CreateDirectory(directory);
        Dictionary<string, object> entries = new();
        List<CapturedPost> posts = [];
        foreach (var (postId, pictures) in fixtures)
        {
            List<CapturedAttachment> attachments = [];
            for (int index = 0; index < pictures.Length; index++)
            {
                (string name, string encoded) = pictures[index];
                string id = (777 + entries.Count).ToString(System.Globalization.CultureInfo.InvariantCulture);
                string url = "https://fixture.invalid/" + name;
                byte[] bytes = Convert.FromBase64String(encoded);
                string sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                string md5 = Convert.ToBase64String(MD5.HashData(bytes));
                await File.WriteAllBytesAsync(Path.Combine(directory, name), bytes);
                entries.Add(name, new { MediaIdentifier = id, Variant = "original", SourceUrl = url, FileName = name,
                    Length = bytes.Length, Sha256 = sha256, Md5 = md5, OriginalFileName = name });
                string? capturedName = name == unnamed ? null : name;
                MediaProviderMetadata provider = new(id, "original", url, capturedName, bytes.Length, md5, null);
                attachments.Add(new(index, id, Url: url, OriginalFileName: capturedName, ExpectedSize: bytes.Length, ExpectedMd5: md5)
                { AttachmentRevisionKey = MediaRevisionKeys.CreateAttachmentKey(threadId, postId, index, provider) });
            }
            posts.Add(new(postId, posts.Count, PostFieldPresence.All, Html: "Two pictures", Attachments: attachments));
        }
        string manifestPath = Path.Combine(directory, ".meowchan-manifest.json");
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(new { Version = 1, Entries = entries }));
        MediaAssetSnapshot legacy = await MediaAssetReader.OpenAsync(directory);
        Dictionary<string, object> assets = new();
        Dictionary<string, MediaAttachmentBinding> bindings = new();
        foreach (CapturedPost post in posts)
        foreach (CapturedAttachment attachment in post.Attachments!)
        {
            MediaAssetReference saved = Assert.Single(legacy.GetPage(), asset => asset.MediaIdentifier == attachment.MediaId);
            assets.Add(saved.AssetId, new { RequestedFileName = saved.RequestedFileName, Entry = entries[saved.RequestedFileName] });
            MediaProviderMetadata provider = new(saved.MediaIdentifier, saved.Variant, saved.SourceUrl, attachment.OriginalFileName,
                attachment.ExpectedSize, attachment.ExpectedMd5, null);
            string key = attachment.AttachmentRevisionKey!;
            if (!loose)
                bindings.Add(key, new(new(threadId, post.PostId, attachment.Position, key), MediaRevisionKeys.CreateAcquisitionKey(threadId, provider), saved.AssetId,
                    provider, new(saved.Length, saved.Md5, saved.Sha256), new(MediaAcceptanceKind.Strict, false, false, DateTimeOffset.UnixEpoch)));
        }
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(new { Version = 3, Entries = entries, Assets = assets, AttachmentBindings = bindings }));
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory);
        ArchivedThreadView thread = new(new(threadId, "https://fixture.invalid/g/thread/" + threadId.Thread, "Sidebar gesture fixture", directory,
            ThreadSourceState.Archived, true, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, posts.Count, 1),
            loose ? posts.Select(post => post with { Attachments = null }).ToArray() : posts, [directory], decimalPostOrder: true);
        await RateAndTagWindowFixture.SeedAsync(profile, thread);
        return GallerySelection.Build(thread, [manifest], allSavedVersions: true, includeOtherMedia: loose).Entries.OrderBy(entry => entry.Asset.RequestedFileName)
            .Select(entry => new SavedFile(entry.Asset.Path, Assert.IsAssignableFrom<MediaTagSubject>(MediaTagSubjects.Of(entry)))).ToArray();
    }
}
