using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Rendering;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

// Package D of the dead-affordance audit (15.11.2026), the media views: the sidebar's cursor, hidden cross and "No." link, the media tile's "+N" link, badge
// zones and tag chip menu, the file name of a post's attachment and the media panel's right click.
[Collection("Localization")]
public sealed class MediaViewsDeadAffordanceTests : IDisposable
{
    private static readonly DateTimeOffset Day = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    public MediaViewsDeadAffordanceTests() { Texts.Initialize(); Texts.SetLanguage("en"); }

    // The sidebar loads icon masks, so its tests need the asset loader (and the hand cursor needs a cursor factory). They run on a dispatcher of
    // their own (BooruComponentDispatcher: asset loader and Skia in a locator scope, the UI thread and the shortcut observers restored afterwards)
    // with a cursor factory in that scope, like the dead-affordance guard. No process-wide AppBuilder setup: a bare Application left in the root
    // locator hid the design tokens from the guard's pages, and controls bound on an xunit worker thread made the next test's thread "a
    // different thread" (combined runs only).
    private static void OnOwnDispatcher(Action test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        test();
    });
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static string RepositoryRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory != null && !File.Exists(Path.Combine(directory, "MeowChan.sln"))) directory = Path.GetDirectoryName(directory);
        return directory ?? throw new DirectoryNotFoundException("The repository root was not found.");
    }

    private static string Source(string relative) => File.ReadAllText(Path.Combine(RepositoryRoot(), relative));

    // ---- the reader sidebar -----------------------------------------------------------------------------------------------------

    // MD-03 (17.11.2026): the contract is single click selects, double click opens the gallery (8896e40a7). The hand shows only where a single click
    // acts: the host says so (an explicit "open the gallery on click" setting, or a video it plays here) and there is a medium to act on.
    [Fact]
    public void TheSidebarsHandCursorShowsOnlyWhileASingleClickActs() => OnOwnDispatcher(() =>
    {
        ReaderMediaSidebar sidebar = new();
        // Nothing selected: the placeholder says so, a click opens nothing, so no hand.
        Assert.False(sidebar.SingleClickActs);
        Assert.False(sidebar.FrameClickable);
        Assert.Null(sidebar.Frame.Cursor);
        // A medium in the default click mode: a single click does nothing (a double click opens the gallery), so the normal arrow.
        sidebar.Describe("No. 7", "cat.png", "1 KiB", canOpen: true);
        sidebar.ShowPlaceholder("Loading");
        Assert.False(sidebar.FrameClickable);
        Assert.Null(sidebar.Frame.Cursor);
        // The host says a single click acts (gallery on click, or a video played here): the hand.
        sidebar.SingleClickActs = true;
        Assert.True(sidebar.FrameClickable);
        Assert.Same(PointerCursors.Hand, sidebar.Frame.Cursor);
        // A post without media: the reason is shown, but nothing opens.
        sidebar.Describe("No. 8", string.Empty, string.Empty, canOpen: false);
        sidebar.ShowNoMedia("No media");
        Assert.False(sidebar.FrameClickable);
        Assert.Null(sidebar.Frame.Cursor);
        // Back to empty.
        sidebar.ShowEmpty();
        Assert.False(sidebar.FrameClickable);
        Assert.Null(sidebar.Frame.Cursor);
        // The gallery button changing its state follows too.
        sidebar.ShowPlaceholder("Loading");
        Assert.False(sidebar.FrameClickable);
        sidebar.Open.IsEnabled = true;
        Assert.True(sidebar.FrameClickable);
        Assert.Same(PointerCursors.Hand, sidebar.Frame.Cursor);
        // And the host taking it back (the click mode changed, the video went): the arrow again.
        sidebar.SingleClickActs = false;
        Assert.False(sidebar.FrameClickable);
        Assert.Null(sidebar.Frame.Cursor);
    });

    [Fact]
    public void BothHostsSayWhetherASingleClickOnThePictureActs()
    {
        string panel = Source("Desktop/Views/Media/MediaPage.Panel.cs"), reader = Source("Desktop/Views/Archive/ArchivePage.InlineVideo.cs");
        Assert.Contains("panel.SingleClickActs = row != null;", panel);
        Assert.Contains("UseGalleryCursor = true", panel);
        Assert.Contains("private void OnPanelPictureActivated() => StartOpenPanelMedia();", panel);
        // r93: the reader's sidebar is the shared stage: a click is one step larger (the gallery), the play button plays.
        Assert.Contains("sidebar.SingleClickActs = true;", Source("Desktop/Views/Archive/ArchivePage.MediaSidebar.cs"));
        Assert.Contains("private void OnMediaSidebarPictureActivated() => OpenMediaSidebarMedia();", reader);
        Assert.DoesNotContain("ReaderMediaSidebarRules.OpensGalleryOnPictureClick", reader);
        // The double click keeps opening the gallery in every click mode.
        Assert.Contains("panel.GalleryRequested += (_, _) => StartOpenPanelMedia();", panel);
    }

    [Fact]
    public void TaggingHostMatchesMediaSingleClickAndGalleryCursorContract()
    {
        string panel = Source("Desktop/Views/Tagging/TaggingPage.Panel.cs");
        string video = Source("Desktop/Views/Tagging/TaggingPage.PanelVideo.cs");
        // r93: one stage everywhere: a click is one step larger (the gallery), Space and the play button play on the stage.
        Assert.Contains("UseGalleryCursor = true", panel);
        Assert.Contains("panel.SingleClickActs = true;", panel);
        Assert.Contains("panel.PictureActivated += (_, _) => OnPanelPictureActivated();", panel);
        Assert.Contains("private void OnPanelPictureActivated() => OpenPanelGallery();", panel);
        Assert.Contains("panel.GalleryRequested += (_, _) => OpenPanelGallery();", panel);
        Assert.Contains("StageTransportOverlay = true", video);
        Assert.DoesNotContain("SingleClickActs = slot.IsOffered", video);
    }

    [Fact]
    public void OnlyTheMediaPreviewOptsIntoAHandForDoubleClickGalleryActivation() => OnOwnDispatcher(() =>
    {
        ReaderMediaSidebar sidebar = new();
        sidebar.Describe("No. 7", "cat.png", "1 KiB", canOpen: true);
        sidebar.ShowPlaceholder("Loading");
        Assert.False(sidebar.SingleClickActs);
        Assert.False(sidebar.UseGalleryCursor);
        Assert.Null(sidebar.Frame.Cursor); // Reader keeps its existing cursor contract.
        sidebar.UseGalleryCursor = true;
        Assert.True(sidebar.FrameClickable);
        Assert.Same(PointerCursors.Hand, sidebar.Frame.Cursor);
        Assert.False(sidebar.SingleClickActs); // The hand is not permission for single-click gallery activation.
        sidebar.UseGalleryCursor = false;
        Assert.Null(sidebar.Frame.Cursor);
    });

    [Fact]
    public void TheSidebarsCrossIsVisibleAndClickableWithOrWithoutHover() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ReaderMediaSidebar sidebar = new();
        Grid root = new() { ColumnDefinitions = new ColumnDefinitions("*,*"), Children = { sidebar } };
        Window window = new() { Width = 600, Height = 400, Content = root, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            Dispatcher.UIThread.RunJobs();
            Assert.True(sidebar.Bounds.Width > 0);
            Assert.Equal(1, sidebar.Close.Opacity);
            Assert.True(sidebar.Close.IsHitTestVisible);

            Point inside = sidebar.TranslatePoint(new Point(sidebar.Bounds.Width / 2, 20), window)!.Value;
            window.MouseMove(inside);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, sidebar.Close.Opacity);
            Assert.True(sidebar.Close.IsHitTestVisible);

            window.MouseMove(new Point(window.ClientSize.Width - 1, inside.Y));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, sidebar.Close.Opacity);
            Assert.True(sidebar.Close.IsHitTestVisible);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void TheHeaderNamesThePostOrFileAndKeepsTheFullAccessibleLine() => OnOwnDispatcher(() =>
    {
        ReaderMediaSidebar sidebar = new();
        sidebar.Describe("No. 75", "cat.png", "880 KiB", canOpen: true);
        Assert.Equal("No. 75", sidebar.Title.Text);
        Assert.Equal(sidebar.Title.Text, ToolTip.GetTip(sidebar.Title));
        Assert.Equal("No. 75 · cat.png · 880 KiB", sidebar.HeaderLine);
        sidebar.Describe("No. 75", string.Empty, string.Empty, canOpen: false);
        Assert.Equal("No. 75", sidebar.Title.Text);
        sidebar.Describe(string.Empty, "dog.png", "1 KiB", canOpen: true);
        Assert.Equal("dog.png", sidebar.Title.Text);
        sidebar.ShowEmpty();
        Assert.Empty(sidebar.Title.Text!);
        Assert.Equal(Texts.T(sidebar.TitleKey), sidebar.HeaderLine);
    });

    private static WriteableBitmap Picture() => new(new PixelSize(8, 8), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);

    [Fact]
    public void TheSidebarsPictureDrawsNoFavouriteBadgeWhileTheHeaderStarShowsTheFavourite() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ReaderMediaSidebar sidebar = new();
        var star = SidePanelDesignTests.ById<ArchiveFavoriteButton>(sidebar, "ReaderMediaSidebarFavorite");
        var header = SidePanelDesignTests.ById<Control>(sidebar, "ReaderMediaSidebarHeaderRow");
        var badges = SidePanelDesignTests.ById<MediaBadgeView>(sidebar, "ReaderMediaSidebarBadges");
        var play = SidePanelDesignTests.ById<VideoPlayMarkView>(sidebar, "ReaderMediaSidebarPlay");
        Window window = new() { Width = 320, Height = 820, Content = sidebar };
        using RenderTargetBitmap videoPreview = new(new PixelSize(400, 300));
        bool favorite = true;
        sidebar.ConfigureFavorite(() => true, () => favorite, () => Task.CompletedTask);
        try
        {
            // W112-72, Fable §§1 and 3: “Favorit nur im Kopf”; variant A keeps the bars docked.
            window.Show();
            sidebar.ShowPicture(Picture(), picture => picture.Dispose(), playable: false, double.PositiveInfinity, double.PositiveInfinity);
            Assert.True(star.IsVisible);
            Assert.True(star.IsChecked);
            Assert.False(play.IsVisible);
            Assert.False(badges.State.Favorite);
            Assert.Equal(new MediaBadgeState(Kind: MediaBadgeKind.Image), badges.State);
            Assert.DoesNotContain(badges.Plan.Badges, placed => placed.Badge.Id == MediaBadgeId.Favorite);

            sidebar.ShowPicture(videoPreview, _ => { }, playable: true, double.PositiveInfinity, double.PositiveInfinity);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            favorite = false;
            sidebar.RefreshFavorite();
            Assert.False(star.IsChecked);
            favorite = true;
            sidebar.RefreshFavorite();
            // Overlay spec §5: “Solange der Kopf sichtbar ist, sind die Marken ausgeblendet.” The video has its own play mark.
            Assert.True(header.IsEffectivelyVisible);
            Assert.True(star.IsChecked);
            Assert.True(play.IsEffectivelyVisible);
            Assert.True(play.Bounds.Width > 0 && play.Bounds.Height > 0);
            Assert.False(badges.IsVisible);
            Assert.False(badges.State.Favorite);
            Assert.DoesNotContain(badges.Plan.Badges, placed => placed.Badge.Id == MediaBadgeId.Favorite);

            // Variant B §3: “Verborgen bleiben × und die Marken.” The fallback state keeps the video kind.
            sidebar.ConfigureInfo(ReaderMediaPreferences.Default with { MediaSidebarAutoHide = true });
            long idle = Stopwatch.GetTimestamp() + 60 * Stopwatch.Frequency;
            sidebar.ObserveIdle(idle);
            sidebar.ObserveIdle(idle + Stopwatch.Frequency);
            Assert.False(header.IsEffectivelyVisible);
            Assert.Equal(new MediaBadgeState(Kind: MediaBadgeKind.Video), badges.State);
            Assert.DoesNotContain(badges.Plan.Badges, placed => placed.Badge.Id == MediaBadgeId.Favorite);
            Assert.DoesNotContain("Favorite", MediaBadgeSentences.Get(badges.State, badges.Options));
        }
        finally { sidebar.ShowEmpty(); window.Close(); }
    });

    [Fact]
    public void OnlyTheSidebarHeaderTogglesTheFavourite() => OnOwnDispatcher(() =>
    {
        ReaderMediaSidebar sidebar = new();
        bool favorite = false;
        int writes = 0;
        sidebar.ConfigureFavorite(() => true, () => favorite, () => { writes++; favorite = !favorite; return Task.CompletedTask; });
        sidebar.ShowPicture(Picture(), picture => picture.Dispose(), playable: false, double.PositiveInfinity, double.PositiveInfinity);
        var header = sidebar.FavoriteButton;
        var detail = sidebar.DecisionRow.FavoriteButton;
        Assert.NotSame(header, detail);
        Assert.True(header.IsEnabled);
        Assert.False(header.IsChecked);
        Assert.False(detail.IsVisible);
        header.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal((1, true), (writes, favorite));
        Assert.True(header.IsChecked);
        Assert.True(detail.IsChecked);
        Assert.False(sidebar.Badges.State.Favorite);
        header.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal((2, false), (writes, favorite));
        Assert.False(header.IsChecked);
        Assert.False(detail.IsChecked);
        Assert.False(sidebar.Badges.State.Favorite);
        sidebar.ConfigureFavorite(null, null, null);
        Assert.True(header.IsVisible);
        Assert.False(header.IsEnabled);
        Assert.False(detail.IsVisible);
        Assert.False(sidebar.Badges.State.Favorite);
        sidebar.ReleasePicture();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyTheSidebarDropsTheFavouriteBadgeTheOtherSurfacesKeepTheirs(bool docked) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaBadgeState favourite = new(Favorite: true);
        foreach (MediaBadgeOptions options in new[] { MediaBadgeOptions.Filmstrip, MediaBadgeOptions.MediaPage, MediaBadgeOptions.TaggingGrid, MediaBadgeOptions.ArchiveTile, MediaBadgeOptions.Archive })
            Assert.Contains(MediaBadgeModel.Resolve(favourite, options), badge => badge.Id == MediaBadgeId.Favorite);

        ReaderMediaSidebar sidebar = new();
        MediaStageBar? bar = docked ? sidebar.AttachStageBar("TestStage") : null;
        sidebar.Describe("No. 7", "cat.png", "", true);
        sidebar.SetImageVerification(true);
        sidebar.ConfigureFavorite(() => true, () => true, () => Task.CompletedTask);
        sidebar.ConfigureRating(() => true, () => 3, _ => Task.CompletedTask);
        sidebar.ConfigureInfo(ReaderMediaPreferences.Default with { MediaSidebarAutoHide = !docked });
        Window window = new() { Width = 320, Height = 820, Content = sidebar };
        try
        {
            window.Show();
            using RenderTargetBitmap preview = new(new PixelSize(400, 300));
            sidebar.ShowPicture(preview, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            // Tom 21:35: only explicit auto-hide conceals the stars and exposes the picture badge.
            if (!docked)
            {
                long idle = System.Diagnostics.Stopwatch.GetTimestamp() + 60 * System.Diagnostics.Stopwatch.Frequency;
                sidebar.ObserveIdle(idle);
                sidebar.ObserveIdle(idle + System.Diagnostics.Stopwatch.Frequency);
            }
            Assert.False(sidebar.DecisionRow.IsEffectivelyVisible);
            if (bar != null)
            {
                Assert.Same(sidebar.FavoriteButton, bar.Favorite);
                Assert.True(bar.Favorite!.IsEffectivelyVisible);
                Assert.DoesNotContain(sidebar.FavoriteButton, sidebar.HeaderRow.GetVisualDescendants());
            }
            Assert.Equal(true, sidebar.FavoriteButton.IsChecked);
            Assert.DoesNotContain(sidebar.Badges.Plan.Badges, placed => placed.Badge.Id == MediaBadgeId.Favorite);
            Assert.Equal(!docked, sidebar.Badges.Plan.Badges.Any(placed => placed.Badge.Id == MediaBadgeId.Rating));
            sidebar.ReleasePicture();
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheSidebarNamesThePostAndItsCardKeepsTheCopyAction(bool hasMedia) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
        page.IsAvailable = true;
        List<string> copied = [];
        page.CopyPostReference = text => { copied.Add(text); return Task.CompletedTask; };
        page.ApplyReaderMediaPreferences(ReaderMediaPreferences.From(new Config
        {
            ReaderMediaSidebar = true,
            ReaderMediaSidebarScope = Config.ReaderMediaSidebarScopeAlways,
            MediaSidebarInfo = "Always"
        }));
        Window window = new() { Content = page, Width = 1440, Height = 800 };
        try
        {
            window.Show();
            var thread = ArchiveBottomDockTests.View(1, firstPost: 75, attachMedia: hasMedia);
            await page.LoadThreadAsync(thread.Summary.Id, preparedThread: thread);
            await page.WaitForReaderViewAsync();
            await page.MediaLoadTask;
            ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;
            posts.SelectedIndex = 0;
            var post = Assert.IsType<ArchivePostRow>(posts.SelectedItem);
            Assert.Equal(hasMedia, post.ShowsMedia);
            await BooruTestSupport.WaitAsync(() => page.MediaSidebarTask.IsCompleted, "the archived post's sidebar metadata");
            await page.MediaSidebarTask;
            ContextGestures.Settle(window);

            var sidebar = Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar);
            // r93: the shared stage header names the file and, under it, where it stands (board and post).
            var header = Assert.IsType<MeowChan.Desktop.Controls.MediaCompactHeader>(sidebar.HeaderRow);
            Assert.True(header.Meta.IsEffectivelyVisible && header.Meta.Bounds.Width > 0);
            Assert.Contains("No. 75", header.Meta.Text);
            if (hasMedia) Assert.False(string.IsNullOrEmpty(sidebar.Title.Text));
            var card = Assert.IsAssignableFrom<ListBoxItem>(posts.ContainerFromIndex(0));
            var number = Assert.Single(card.GetVisualDescendants().OfType<Button>(),
                button => button.Classes.Contains("reader-post-number") && button.IsEffectivelyVisible);
            Assert.Equal(post.CopyNumberLabel, ToolTip.GetTip(number));
            ContextGestures.Click(number);
            Assert.Equal(new[] { ">>75" }, copied);
        }
        finally
        {
            page.EndLifetime();
            window.Close();
        }
    });

    // ---- the media tile ----------------------------------------------------------------------------------------------------------

    private static MediaLibraryEntry Entry(string thread = "1") =>
        new(new ResourceId("s", "b", thread), "T" + thread, 1, Day, Day, "1", 1, null, 0, "att-v1:" + new string('a', 64),
            "/dir/" + thread, "asset-" + thread, new string('a', 64), 1, "m" + thread, "original", "f.png", SavedMediaKind.Image,
            MediaLibraryPresence.Present, false, false);

    private static PrivateTagDefinition Tag(int id, string name)
    {
        Assert.True(PrivateTagName.TryCreate(name, out PrivateTagName? tagName, out _));
        return new PrivateTagDefinition(new TagId(new Guid(id, 0, 0, new byte[8])), tagName!);
    }

    private static MediaLibraryTileRow Row(MediaLibraryEntry entry, params PrivateTagDefinition[] tags) => new(new MediaLibraryTile(entry, [entry]), 0, e =>
        new MediaLibraryEntryState(MediaLibraryFlag.No, true, null, true, tags.Select(tag => tag.Name.Display).ToArray(), Array.Empty<string>(), MediaTagSubjects.Of(e))
        { CarriedTags = tags });

    private static Button[] Chips(Control view) => view.GetLogicalDescendants().OfType<Button>().Where(button => button.Name == "MediaTileTag").ToArray();

    [Fact]
    public void ThePlusNAfterTheTagChipsIsALinkThatOpensTheTagEditorOfThatTile() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaLibraryEntry entry = Entry();
        MediaLibraryTileRow row = Row(entry, Tag(1, "cat"), Tag(2, "dog"), Tag(3, "owl"));
        List<(MediaLibraryTileRow Row, Control Anchor)> edited = new();
        MediaLibraryTileView view = new() { EditTags = (r, anchor) => edited.Add((r, anchor)), DataContext = row,
            Appearance = MediaTileMetrics.For(MediaTileSize.Medium, MediaTileCaption.All) };
        Window window = new() { Content = view, Width = 400, Height = 420 };
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            Button link = Assert.Single(view.GetVisualDescendants().OfType<Button>(), button => button.Name == "MediaTileMoreTagsLink");
            Assert.Same(view.MoreTagsLink, link);
            Assert.True(link.IsEffectivelyVisible);
            Assert.Contains("link", link.Classes);
            TextBlock label = Assert.Single(link.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible);
            Assert.Equal("+1", label.Text);
            Assert.Equal(Texts.T("media.tile.moreTags", "owl"), AutomationProperties.GetName(link));
            RoutedEventArgs click = new(Button.ClickEvent);
            link.RaiseEvent(click);
            Assert.True(click.Handled);
            Assert.Equal([(row, (Control)view)], edited);

            view.DataContext = Row(entry, Tag(1, "cat"));
            ContextGestures.Settle(window);
            Assert.False(link.IsEffectivelyVisible);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void TheLinkKeepsItsWidthInTheTagRowWhileTheChipsShareTheRest() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaLibraryTileView view = new(MediaTileMetrics.For(MediaTileSize.Medium, MediaTileCaption.All), stretchToCell: true)
        {
            DataContext = Row(Entry(), Tag(1, "a long first tag for the width check"), Tag(2, "a long second tag for the width check"), Tag(3, "owl")),
            Width = 260
        };
        Window window = new() { Content = view, Width = 420, Height = 420 };
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            Button link = view.MoreTagsLink;
            Panel row = Assert.IsAssignableFrom<Panel>(link.GetVisualParent());
            Button[] chips = Chips(view).Where(chip => chip.IsEffectivelyVisible).ToArray();
            Assert.Equal(2, chips.Length);
            double linkWidth = link.Bounds.Width;
            double[] chipWidths = chips.Select(chip => chip.Bounds.Width).ToArray();
            Assert.True(linkWidth > 0);
            AssertRow();

            view.Width = 156;
            ContextGestures.Settle(window);
            Assert.Equal(linkWidth, link.Bounds.Width, precision: 1);
            for (int i = 0; i < chips.Length; i++)
                Assert.InRange(chips[i].Bounds.Width, 1, chipWidths[i] - 1);
            Assert.InRange(Math.Abs(chips[0].Bounds.Width - chips[1].Bounds.Width), 0, 1 / window.RenderScaling);
            AssertRow();

            void AssertRow()
            {
                Assert.True(chips[0].Bounds.Right < chips[1].Bounds.Left);
                Assert.True(chips[1].Bounds.Right < link.Bounds.Left);
                Assert.True(link.Bounds.Right <= row.Bounds.Width);
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void OnlyTheUntaggedMarkAndTheTagCountEditTagsAndOnlyTheQueueBadgeOpensTagging()
    {
        MediaLibraryEntry entry = Entry();
        MediaLibraryTileRow row = Row(entry);
        List<string> log = new();
        bool tagging = true;
        MediaLibraryTileView view = new() { DataContext = row };
        // Nothing wired (a harness page): no badge acts.
        Assert.All(Enum.GetValues<MediaBadgeId>(), id => Assert.False(view.IsBadgeAction(id)));
        view.EditTags = (r, anchor) => log.Add("tags:" + ReferenceEquals(r, row) + ":" + ReferenceEquals(anchor, view));
        view.OpenTagging = () => log.Add("tagging");
        view.CanOpenTagging = () => tagging;
        Assert.Equal(new HashSet<MediaBadgeId> { MediaBadgeId.TagCount, MediaBadgeId.Untagged, MediaBadgeId.Queued }, Enum.GetValues<MediaBadgeId>().Where(view.IsBadgeAction).ToHashSet());
        Assert.All(new[] { MediaBadgeId.Favorite, MediaBadgeId.Rating, MediaBadgeId.Video, MediaBadgeId.Gif, MediaBadgeId.Missing, MediaBadgeId.Booru,
            MediaBadgeId.PlayMark, MediaBadgeId.Tagging }, id => Assert.False(view.IsBadgeAction(id)));
        view.OnBadgeActivated(MediaBadgeId.Untagged);
        view.OnBadgeActivated(MediaBadgeId.TagCount);
        view.OnBadgeActivated(MediaBadgeId.Queued);
        Assert.Equal(["tags:True:True", "tags:True:True", "tagging"], log);
        // The page without the Tagging navigation: the queue badge is only drawn.
        tagging = false;
        Assert.False(view.IsBadgeAction(MediaBadgeId.Queued));
        // Without a row nothing edits.
        view.DataContext = null;
        Assert.False(view.IsBadgeAction(MediaBadgeId.TagCount));
    }

    [Fact]
    public void ThePageWiresThePlusNAndTheBadgesToItsOwnTagPopoverAndToTheTaggingNavigation() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory folder = new();
        MediaLibraryEntry tagged = Entry() with { Directory = folder.Path };
        MediaLibraryEntry untagged = Entry("2") with { Directory = folder.Path };
        TagQueueItem queued = Assert.IsType<TagQueueItem>(TagQueueItem.From(tagged, Day));
        TagQueueSnapshot snapshot = new(1, 0, [], [queued], TagQueueLoadState.Ready);
        List<(MediaLibraryEntry Entry, Control Anchor, RateAndTagRequest Request)> editors = [];
        MediaPage page = new(_ => throw new InvalidOperationException("The tile already has fixture data."))
        {
            IsAvailable = true,
            ReadTagQueue = () => snapshot,
            TagPopoverAsync = (entry, anchor, _, _, request) =>
            {
                editors.Add((entry, anchor, request));
                return Task.CompletedTask;
            }
        };
        page.ApplyLayout(page.PageLayout with { Caption = MediaTileCaption.All }, save: false);
        page.RefreshTagQueue();
        page.Grid.ItemsSource = new[] { Row(tagged, Tag(1, "cat"), Tag(2, "dog"), Tag(3, "owl")), Row(untagged) with { Index = 1 } };
        Window window = new() { Content = page, Width = 1440, Height = 840 };
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            MediaLibraryTileView first = Tile(0), second = Tile(1);
            Assert.True(first.MoreTagsLink.IsEffectivelyVisible);
            Assert.False(second.MoreTagsLink.IsEffectivelyVisible);
            ContextGestures.Click(first.MoreTagsLink);
            ClickBadge(first, MediaBadgeId.TagCount);
            ClickBadge(second, MediaBadgeId.Untagged);
            Assert.Collection(editors, call => CheckEditor(call, tagged, first), call => CheckEditor(call, tagged, first),
                call => CheckEditor(call, untagged, second));
            Assert.Empty(page.Grid.Selection.SelectedIndexes);

            var (badges, queuePoint) = Badge(first, MediaBadgeId.Queued);
            Assert.Null(badges.ZoneAt(queuePoint));
            int visits = 0;
            page.OpenTaggingPage = () => { visits++; return true; };
            ClickBadge(first, MediaBadgeId.Queued);
            Assert.Equal(1, visits);
            Assert.Equal(3, editors.Count);
            Assert.Empty(page.Grid.Selection.SelectedIndexes);
            page.OpenTaggingPage = null;
            Assert.Null(badges.ZoneAt(queuePoint));

            MediaLibraryTileView Tile(int index) =>
                Assert.IsType<MediaLibraryTileView>(Assert.IsType<ListBoxItem>(page.Grid.ContainerFromIndex(index)).Presenter?.Child);
        }
        finally
        {
            page.EndLifetime();
            window.Close();
        }

        static (MediaBadgeView Badges, Point Center) Badge(MediaLibraryTileView tile, MediaBadgeId id)
        {
            MediaBadgeView badges = Assert.Single(tile.GetVisualDescendants().OfType<MediaBadgeView>(), view => view.Name == "MediaTileBadges");
            return (badges, Assert.Single(badges.Plan.Badges, placed => placed.Badge.Id == id).Bounds.Center);
        }

        static void ClickBadge(MediaLibraryTileView tile, MediaBadgeId id)
        {
            var (badges, point) = Badge(tile, id);
            Assert.Equal(id, badges.ZoneAt(point));
            ContextGestures.Click(badges, point: point);
        }

        static void CheckEditor((MediaLibraryEntry Entry, Control Anchor, RateAndTagRequest Request) call,
            MediaLibraryEntry entry, Control tile)
        {
            Assert.Same(entry, call.Entry);
            Assert.Same(tile, call.Anchor);
            Assert.Equal(QuickTagInitialFocus.TagInput, call.Request.InitialFocus);
            Assert.Null(call.Request.TagsBlocked);
        }
    });

    [Fact]
    public void ARightClickOrTheMenuKeyOnATagChipLeavesTheTileMenuAndOpensTheChipsFilterMenu()
    {
        string page = Source("Desktop/Views/Media/MediaPage.cs");
        Assert.Contains("|| IsNativeContextSource(e.Source) || IsTileTagChip(e.Source)", page);
        Assert.Contains("if (!IsContextKey(e) || IsTileTagChip(e.Source)) return;", page);
        Assert.Contains("WorkspaceChips.HasMenu", Source("Desktop/Views/Media/MediaPage.TileAffordances.cs"));

        PrivateTagDefinition cat = Tag(1, "cat");
        List<Guid> included = new(), excluded = new();
        MediaLibraryTileView view = new() { TagFilter = included.Add, TagExclude = excluded.Add, DataContext = Row(Entry(), cat, Tag(2, "dog"), Tag(3, "owl")),
            Appearance = MediaTileMetrics.For(MediaTileSize.Medium, MediaTileCaption.All) };
        Button[] shown = Chips(view).Where(chip => chip.IsVisible).ToArray();
        Assert.Equal(2, shown.Length);
        Assert.All(shown, chip => Assert.True(WorkspaceChips.HasMenu(chip)));
        ContextMenuModel menu = WorkspaceChips.MenuModelOf(shown[0])!;
        Assert.Equal([TagPickerMenu.Include, TagPickerMenu.Exclude, TagPickerMenu.CopyName], menu.Entries.Select(entry => entry.CommandId));
        menu.Entries.Single(entry => entry.CommandId == TagPickerMenu.Include).Invoke!();
        menu.Entries.Single(entry => entry.CommandId == TagPickerMenu.Exclude).Invoke!();
        Assert.Equal([cat.Id.Value], included);
        Assert.Equal([cat.Id.Value], excluded);

        // A chip that is hidden (no tag) has nothing to offer.
        view.DataContext = Row(Entry(), cat);
        Button hidden = Chips(view).First(chip => !chip.IsVisible);
        Assert.Null(WorkspaceChips.MenuModelOf(hidden));
    }

    // ---- the badge zones ----------------------------------------------------------------------------------------------------------

    private static (LetterboxPanel Panel, MediaBadgeView Badges) Arranged(MediaBadgeState state)
    {
        MediaBadgeView badges = new() { Options = MediaBadgeOptions.MediaPage };
        LetterboxPanel panel = new() { Width = 174, Height = 120, Aspect = 1.5, MarksOnSlot = true, Children = { new Image(), badges } };
        badges.Apply(state, new Size(1, 1));
        panel.Measure(new Size(174, 120)); panel.Arrange(new Rect(0, 0, 174, 120));
        return (panel, badges);
    }

    [Fact]
    public void AViewNobodyAsksToActIsNoHitTargetAtAll() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        (_, MediaBadgeView badges) = Arranged(new MediaBadgeState(TagCount: 3, Queued: true));
        Assert.False(badges.IsHitTestVisible);
        Assert.Null(badges.Cursor);
        Assert.Empty(badges.Zones());
        Assert.Null(badges.ZoneAt(new Point(160, 110)));
    });

    [Fact]
    public void OnlyTheNamedBadgesHaveAZoneAndAZoneIsNeverSmallerThanAPointerTarget() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        (_, MediaBadgeView badges) = Arranged(new MediaBadgeState(Favorite: true, TagCount: 3, Queued: true, Kind: MediaBadgeKind.Video));
        badges.Activatable = id => id is MediaBadgeId.TagCount or MediaBadgeId.Queued;
        Assert.True(badges.IsHitTestVisible);
        PlacedBadge count = badges.Plan.Badges.Single(placed => placed.Badge.Id == MediaBadgeId.TagCount);
        PlacedBadge queue = badges.Plan.Badges.Single(placed => placed.Badge.Id == MediaBadgeId.Queued);
        PlacedBadge star = badges.Plan.Badges.Single(placed => placed.Badge.Id == MediaBadgeId.Favorite);
        Assert.Equal(MediaBadgeId.TagCount, badges.ZoneAt(count.Bounds.Center));
        Assert.Equal(MediaBadgeId.Queued, badges.ZoneAt(queue.Bounds.Center));
        Assert.Null(badges.ZoneAt(star.Bounds.Center));            // drawn only (the favourite is another package's)
        Assert.Null(badges.ZoneAt(new Point(87, 60)));             // the picture's centre: the tile's own click
        Assert.Equal(2, badges.Zones().Length);
        Assert.All(badges.Zones(), zone => Assert.True(zone.Width >= MediaBadgeView.MinimumZone - 0.01 && zone.Height >= MediaBadgeView.MinimumZone - 0.01
            || zone.Right >= 174 - 0.01 || zone.Bottom >= 120 - 0.01 || zone.Left <= 0.01 || zone.Top <= 0.01)); // only an edge may cut it
        // The hit test of the framework agrees: the point counts for the view only inside a zone.
        ICustomHitTest hit = badges;
        Assert.True(hit.HitTest(count.Bounds.Center));
        Assert.False(hit.HitTest(new Point(87, 60)));
        Assert.False(hit.HitTest(star.Bounds.Center));
        // Taking the callback away takes the target away.
        badges.Activatable = null;
        Assert.False(badges.IsHitTestVisible);
        Assert.False(hit.HitTest(count.Bounds.Center));
    });

    [Fact]
    public void AClickOnAZoneIsTheZonesAloneAndAClickElsewhereOrWithTheOtherButtonIsNot()
    {
        (_, MediaBadgeView badges) = Arranged(new MediaBadgeState(TagCount: 0, Queued: true));
        badges.Activatable = id => id is MediaBadgeId.Untagged or MediaBadgeId.Queued;
        List<MediaBadgeId> activated = new();
        badges.Activated += activated.Add;
        Point untagged = badges.Plan.Badges.Single(placed => placed.Badge.Id == MediaBadgeId.Untagged).Bounds.Center;
        Point queued = badges.Plan.Badges.Single(placed => placed.Badge.Id == MediaBadgeId.Queued).Bounds.Center;

        // The press and the release go through the same methods the pointer events call (a pointer event needs a window's root to place its position).
        Assert.True(badges.Press(untagged, leftButton: true)); // handled: the list's selection and the tile's activation never see the press
        Assert.True(badges.Release(untagged, MouseButton.Left));
        Assert.Equal([MediaBadgeId.Untagged], activated);

        // Pressed on one zone, released on the other: no click (still the zone's gesture).
        Assert.True(badges.Press(untagged, true));
        Assert.True(badges.Release(queued, MouseButton.Left));
        Assert.Equal([MediaBadgeId.Untagged], activated);

        // Outside every zone the press stays unhandled (the picture's own click) and the release is nobody's.
        Assert.False(badges.Press(new Point(87, 60), true));
        Assert.False(badges.Release(new Point(87, 60), MouseButton.Left));
        Assert.Equal([MediaBadgeId.Untagged], activated);

        // The right button is the menu's, not the badge's.
        Assert.False(badges.Press(queued, leftButton: false));
        Assert.False(badges.Release(queued, MouseButton.Right));
        Assert.Equal([MediaBadgeId.Untagged], activated);
        Assert.True(badges.Press(queued, true));
        Assert.True(badges.Release(queued, MouseButton.Left));
        Assert.Equal([MediaBadgeId.Untagged, MediaBadgeId.Queued], activated);
    }

    [Fact]
    public void AMediaTileOffersItsBadgeZonesAndOtherSurfacesKeepTheirRenderOnlyViews()
    {
        Assert.NotNull(new MediaLibraryTileView().Badges.Activatable);
        Assert.Null(new MediaBadgeView().Activatable);
        Assert.False(new MediaBadgeView().IsHitTestVisible);
    }

    // ---- the file name of a post's attachment ------------------------------------------------------------------------------------

    [Fact]
    public void TheFileNameOfAPostsAttachmentDoesWhatAClickOnTheThumbnailDoes()
    {
        string view = Source("Desktop/ArchiveAttachmentView.cs");
        Assert.Contains("ConfigureFileNameClick();", view);
        int start = view.IndexOf("private void ConfigureFileNameClick()", StringComparison.Ordinal);
        string body = view[start..view.IndexOf("private readonly AttachmentColumn _column;", start, StringComparison.Ordinal)];
        Assert.Contains("_label.Cursor = PointerCursors.Hand;", body);
        Assert.Contains("_label.Tapped += (_, e) =>", body);
        Assert.Contains("ActivateMedium();", body);
        // A double click opens the gallery like the thumbnail's, after putting an expanded picture back.
        Assert.Contains("_label.DoubleTapped += (_, e) =>", body);
        Assert.Contains("if (_expanded) SetExpanded(false);", body);
        Assert.Contains("open();", body);
    }

    // ---- the media page's panel -----------------------------------------------------------------------------------------------------

    [Fact]
    public void ThePanelsRightClickFlagLivesUntilTheReleaseHasPassedAndTheWholePanelIsCovered()
    {
        string panel = Source("Desktop/Views/Media/MediaPage.Panel.cs");
        int press = panel.IndexOf("private void OnPanelPointerPressed", StringComparison.Ordinal);
        int released = panel.IndexOf("private void OnPanelPointerReleased", StringComparison.Ordinal);
        int requested = panel.IndexOf("private void OnPanelContextRequested", StringComparison.Ordinal);
        string pressBody = panel[press..released];
        // The press no longer drops the flag on a Background tick (that came before Avalonia's release-time ContextRequested); the release does.
        Assert.DoesNotContain("Dispatcher.UIThread.Post", pressBody);
        Assert.Contains("_panelPointerContext.BeginPress(); // each press starts its own gesture", pressBody);
        string releaseBody = panel[released..requested];
        Assert.Contains("_panelPointerContext.Released(e.InitialPressMouseButton)", releaseBody);
        Assert.Contains("panel.AddHandler(PointerReleasedEvent, OnPanelPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);", panel);
        // A key ends a gesture whose release never came.
        Assert.Contains("_panelPointerContext.Reset(); // a key ends a pointer gesture whose release never came", panel);
        // The whole panel, header line and its buttons included: the handlers sit on the panel itself and the press path asks for no frame.
        Assert.Contains("panel.AddHandler(PointerPressedEvent, OnPanelPointerPressed, RoutingStrategies.Tunnel);", panel);
        Assert.Contains("panel.AddHandler(ContextRequestedEvent, OnPanelContextRequested, RoutingStrategies.Bubble);", panel);
        Assert.DoesNotContain("FrameArea", pressBody);
        Assert.DoesNotContain("Frame.IsPointerOver", pressBody);
    }
}
