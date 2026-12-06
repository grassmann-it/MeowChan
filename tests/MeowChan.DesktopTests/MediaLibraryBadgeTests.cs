using System.Collections.Frozen;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

// MB1b (media page): the tile's badges come from its row through the shared badge view; the Layout menu's caption parts keep hiding the three
// facts they are named for, the sentence in the tile's name keeps every fact, and a rebind of an unchanged state allocates nothing.
[Collection("Localization")]
public sealed class MediaLibraryBadgeTests : IDisposable
{
    private static readonly DateTimeOffset Day = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    public MediaLibraryBadgeTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static MediaLibraryEntry Entry(string name = "f.png", SavedMediaKind kind = SavedMediaKind.Image, string? booruPost = null) =>
        new(new ResourceId("s", "b", "1"), "T1", 1, Day, Day, "1", 1, null, 0, "att-v1:" + new string('a', 64),
            "/dir/1", "asset-1", new string('a', 64), 1, "m1", "original", name, kind, MediaLibraryPresence.Present, false, false)
        { BooruPostId = booruPost };

    private static PrivateTagDefinition Tag(int id, string name)
    {
        Assert.True(PrivateTagName.TryCreate(name, out PrivateTagName? tagName, out _));
        return new PrivateTagDefinition(new TagId(new Guid(id, 0, 0, new byte[8])), tagName!);
    }

    private static MediaLibraryTileRow Row(MediaLibraryEntry entry, MediaLibraryFlag favorite = MediaLibraryFlag.No, int tags = 0, bool editable = true,
        MediaLibraryTile? tile = null)
    {
        PrivateTagDefinition[] carried = Enumerable.Range(1, tags).Select(index => Tag(index, "t" + index)).ToArray();
        return new MediaLibraryTileRow(tile ?? new MediaLibraryTile(entry, [entry]), 0, e =>
            new MediaLibraryEntryState(favorite, true, null, true, carried.Select(tag => tag.Name.Display).ToArray(), Array.Empty<string>(), editable ? MediaTagSubjects.Of(e) : null)
            { CarriedTags = carried });
    }

    [Fact]
    public void TheStateComesFromTheRowAndTheMediaPageOptionsShowTheBooruAndUntaggedMarks()
    {
        MediaBadgeState gif = MediaLibraryBadges.ForRow(Row(Entry("a.GIF"), MediaLibraryFlag.Yes, tags: 3), queued: true);
        Assert.Equal(new MediaBadgeState(Favorite: true, Kind: MediaBadgeKind.Gif, TagCount: 3, Queued: true), gif);
        Assert.Equal(MediaBadgeKind.Video, MediaLibraryBadges.ForRow(Row(Entry("a.webm", SavedMediaKind.Video)), false).Kind);
        Assert.Equal(0, MediaLibraryBadges.ForRow(Row(Entry()), false).TagCount);                       // editable, no media tag: untagged
        Assert.Null(MediaLibraryBadges.ForRow(Row(Entry(), tags: 0, editable: false), false).TagCount);  // cannot be tagged: no claim
        Assert.True(MediaLibraryBadges.ForRow(Row(Entry(booruPost: "7")), false).Booru);
        MediaLibraryEntry gone = Entry() with { Presence = MediaLibraryPresence.Missing };
        Assert.True(MediaLibraryBadges.ForRow(new MediaLibraryTileRow(new MediaLibraryTile(gone, [gone]), 0), false).Missing);

        MediaBadgeOptions options = new MediaLibraryTileView().Badges.Options;
        Assert.Equal(MediaBadgeOptions.MediaPage, options);
        Assert.True(options.ShowUntagged && options.ShowBooru && options.PlayMark == MediaPlayMarkMode.Drawn);
    }

    [Fact]
    public void AGroupIsAFavouriteWhenOneOfItsOccurrencesIs()
    {
        MediaLibraryEntry first = Entry(), second = first with { Thread = new ResourceId("s", "b", "2") };
        foreach ((MediaLibraryFavoriteState state, bool expected) in new[] { (MediaLibraryFavoriteState.All, true), (MediaLibraryFavoriteState.Some, true),
            (MediaLibraryFavoriteState.None, false), (MediaLibraryFavoriteState.Unknown, false) })
            Assert.Equal(expected, MediaLibraryBadges.IsFavorite(Row(first, tile: new MediaLibraryTile(first, [first, second], state))));
    }

    [Fact]
    public void TheCaptionPartsHideOnlyTheirOwnThreeFactsFromThePictureNotFromTheName()
    {
        MediaLibraryEntry entry = Entry("a.mp4", SavedMediaKind.Video, booruPost: "7");
        MediaLibraryTileView view = new() { InTagQueue = _ => true, DataContext = Row(entry, MediaLibraryFlag.Yes, tags: 2) };
        MediaBadgeState all = view.Badges.State;
        Assert.True(all is { Favorite: true, Queued: true, Booru: true, TagCount: 2, Kind: MediaBadgeKind.Video });
        string name = AutomationProperties.GetName(view)!;

        // Tags, queue and source off (and the name and thread lines too): the picture keeps favourite and kind, the name keeps every fact.
        view.Appearance = MediaTileMetrics.For(MediaTileSize.Medium, MediaTileCaption.None);
        Assert.Equal(all with { TagCount = null, Queued = false, Booru = false }, view.Badges.State);
        Assert.Equal(name, AutomationProperties.GetName(view));
        foreach (string key in new[] { "media.badge.favorite", "media.badge.queued", "media.badge.booru" }) Assert.Contains(Texts.T(key), name);
        Assert.Contains(Texts.Count("media.badge.tags", 2, "2"), name);

        // The name and source lines alone never touch a badge.
        view.Appearance = MediaTileMetrics.For(MediaTileSize.Medium, MediaTileCaption.Name);
        Assert.Equal(all with { TagCount = null, Queued = false, Booru = false }, view.Badges.State);
        view.Appearance = MediaTileMetrics.For(MediaTileSize.Medium, MediaTileCaption.TagCount | MediaTileCaption.QueueMark | MediaTileCaption.Source);
        Assert.Equal(all, view.Badges.State);
        // The untagged mark is the absence of tags: it stays with the tags off.
        view.DataContext = Row(Entry());
        view.Appearance = MediaTileMetrics.For(MediaTileSize.Medium, MediaTileCaption.None);
        Assert.Equal(0, view.Badges.State.TagCount);
    }

    [Fact]
    public void ARecycledTileTakesTheBadgesOffAndTheNameFollowsTheLanguage()
    {
        MediaLibraryTileView view = new() { DataContext = Row(Entry("a.gif"), MediaLibraryFlag.Yes) };
        Assert.Contains(Texts.T("media.badge.favorite"), view.BadgeDescription);
        Texts.SetLanguage("de");
        view.DataContext = Row(Entry("a.gif"), MediaLibraryFlag.Yes);
        Assert.Contains(Texts.T("media.badge.favorite"), view.BadgeDescription);
        Assert.NotEqual("Favorite", Texts.T("media.badge.favorite"));
        view.DataContext = null;
        Assert.Equal(default, view.Badges.State);
        Assert.Equal(string.Empty, view.BadgeDescription);
    }

    [Fact]
    public void TheFavouriteToggleAppearsOnTileHoverFocusOrSelection() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TransientPopupPolicy.Install();
        MediaLibraryTileView view = new() { FavoriteToggle = _ => Task.CompletedTask, DataContext = Row(Entry(), MediaLibraryFlag.Yes) };
        ListBoxItem container = new() { Content = view };
        Window window = new() { Width = 500, Height = 400, Content = container };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var star = view.FavoriteToggleButton;
            Assert.True(star.IsChecked == true && view.Badges.State.Favorite);
            Assert.Equal(0, star.Opacity);
            Assert.False(star.IsHitTestVisible);

            window.MouseMove(star.TranslatePoint(new Point(4, 4), window)!.Value);
            BooruComponentDispatcher.WaitUntil(() => star.Opacity == 1, "the hovered tile to reveal its star");
            Assert.True(star.IsHitTestVisible);
            window.MouseMove(new Point(-1, -1));
            BooruComponentDispatcher.WaitUntil(() => star.Opacity == 0, "the tile to hide its star after the pointer leaves");

            // Tom's 25.11. 17:55 decision: the tile is the keyboard target. Its star appears on hover, tile focus or selection.
            Assert.False(star.IsTabStop);
            Assert.False(star.Focus(NavigationMethod.Tab));
            container.IsSelected = true;
            Assert.False(container.IsKeyboardFocusWithin);
            Assert.Equal(1, star.Opacity);
            Assert.True(star.IsHitTestVisible);
            container.IsSelected = false;
            Assert.Equal(0, star.Opacity);

            Assert.True(container.Focus(NavigationMethod.Tab));
            Assert.Equal(1, star.Opacity);
            Assert.True(star.IsHitTestVisible);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheFavouriteDiscCentresBothHeartsAndTakesClicksOutsideTheGlyph(bool dark) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TransientPopupPolicy.Install();
        int clicks = 0;
        var view = new MediaLibraryTileView { FavoriteToggle = _ => { clicks++; return Task.CompletedTask; } };
        var container = new ListBoxItem { Content = view, IsSelected = true };
        var window = new Window { Width = 500, Height = 400, Content = container, RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            Assert.True(container.Focus(NavigationMethod.Tab));
            var toggle = view.FavoriteToggleButton;
            foreach (bool marked in new[] { false, true })
            {
                view.DataContext = Row(Entry(), marked ? MediaLibraryFlag.Yes : MediaLibraryFlag.No);
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(new Size(26, 26), toggle.Bounds.Size);
                var presenter = Assert.Single(toggle.GetVisualDescendants().OfType<ContentPresenter>(), p => p.Name == "PART_ContentPresenter");
                Assert.Equal(default, presenter.BorderThickness);
                Assert.Equal(new CornerRadius(13), presenter.CornerRadius);
                Assert.Equal(byte.MaxValue, Assert.IsAssignableFrom<ISolidColorBrush>(presenter.Background).Color.A);
                var heart = Assert.Single(presenter.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>());
                Assert.Equal(marked ? WorkspaceIcons.HeartFilled : WorkspaceIcons.Heart, WorkspaceIcons.KeyOf(heart));
                Assert.Equal(new Size(16, 16), heart.Bounds.Size);
                var ink = Assert.IsAssignableFrom<Geometry>(heart.RenderedGeometry);
                Point centre = heart.TranslatePoint(ink.Bounds.Center, presenter)!.Value;
                Assert.InRange(Math.Abs(centre.X - presenter.Bounds.Width / 2), 0, 0.5);
                Assert.InRange(Math.Abs(centre.Y - presenter.Bounds.Height / 2), 0, 0.5);
            }

            Point edge = toggle.TranslatePoint(new Point(3, 13), window)!.Value;
            window.MouseMove(edge);
            Assert.Contains(toggle, Assert.IsAssignableFrom<Visual>(window.InputHitTest(edge)).GetSelfAndVisualAncestors());
            window.MouseDown(edge, MouseButton.Left);
            window.MouseUp(edge, MouseButton.Left);
            Assert.Equal(1, clicks);
            Assert.True(container.IsFocused);
        }
        finally { window.Close(); }
    });

    private static (Rect Badges, Rect Check, MediaBadgePlan Plan, Rect Play) Lay(double aspect, bool slotMarks, MediaBadgeOptions options)
    {
        MediaBadgeView badges = new() { Options = options };
        Avalonia.Controls.Border check = new() { Width = 16, Height = 16, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
        LetterboxPanel panel = new() { Width = 174, Height = 120, Aspect = aspect, MarksOnSlot = slotMarks, Children = { new Avalonia.Controls.Image(), badges, check } };
        badges.Apply(new MediaBadgeState(Favorite: true, Kind: MediaBadgeKind.Video, Duration: TimeSpan.FromSeconds(9), TagCount: 2, Missing: true), new Size(1, 1));
        panel.Measure(new Size(174, 120)); panel.Arrange(new Rect(0, 0, 174, 120));
        Rect play = badges.Plan.Badges.Single(placed => placed.Badge.Id == MediaBadgeId.PlayMark).Bounds;
        return (badges.Bounds, check.Bounds, badges.Plan, play);
    }

    [Fact]
    public void TheMediaPageAnchorsItsBadgesToTheSlotAndAPortraitAndALandscapeTileCarryThemAtTheSameHeight()
    {
        Assert.Equal(MediaBadgeAnchor.Slot, MediaBadgeOptions.MediaPage.Anchor);
        var portrait = Lay(2d / 3, true, MediaBadgeOptions.MediaPage);
        var landscape = Lay(16d / 9, true, MediaBadgeOptions.MediaPage);
        var square = Lay(1, true, MediaBadgeOptions.MediaPage);
        foreach (var tile in new[] { portrait, landscape, square })
        {
            Assert.Equal(new Rect(0, 0, 174, 120), tile.Badges);   // the view lies on the whole slot
            Assert.Equal(new Rect(158, 0, 16, 16), tile.Check);    // the selection check is in the slot's corner, beside the badges' corner
            // The play mark is the picture's: centred on the slot (the letterbox centres the picture).
            Assert.Equal((87d, 60d), (tile.Play.Center.X, tile.Play.Center.Y));
        }
        PlacedBadge[] Chips(MediaBadgePlan plan) => plan.Badges.Where(placed => placed.Badge.Id != MediaBadgeId.PlayMark).ToArray();
        Assert.Equal(Chips(portrait.Plan), Chips(landscape.Plan));
        Assert.Equal(Chips(portrait.Plan), Chips(square.Plan));
        // The mark follows the picture: a landscape picture has a smaller circle than a portrait one of the same slot (the shorter side differs).
        Assert.True(landscape.Play.Width > portrait.Play.Width);
    }

    [Fact]
    public void WithThePictureAnchorTheOldPlaceOnTheLetterboxedPictureIsKept()
    {
        MediaBadgeOptions picture = MediaBadgeOptions.MediaPage with { Anchor = MediaBadgeAnchor.Picture };
        var portrait = Lay(2d / 3, false, picture);
        var landscape = Lay(16d / 9, false, picture);
        Assert.Equal(80, portrait.Badges.Width, 1);          // 120 x 2/3: the view hugs the picture
        Assert.True(landscape.Badges.Height < 120);
        Assert.NotEqual(portrait.Badges.Top, landscape.Badges.Top);   // the old behaviour: another height per picture shape
    }

    [Fact]
    public void TheTileArrangesBadgesCheckAndStarOnTheSlotsCorners() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaLibraryEntry missing = Entry() with { Presence = MediaLibraryPresence.Missing };
        MediaLibraryTileView view = new() { FavoriteToggle = _ => Task.CompletedTask, DataContext = Row(Entry(), MediaLibraryFlag.Yes) };
        Window window = new() { Width = 500, Height = 400, Content = new ListBoxItem { Content = view, IsSelected = true } };
        try
        {
            window.Show();
            window.UpdateLayout();
            MediaTileView frame = Assert.Single(view.GetVisualDescendants().OfType<MediaTileView>());
            MediaBadgeView badges = Assert.Single(frame.GetVisualDescendants().OfType<MediaBadgeView>());
            Control slot = Assert.IsAssignableFrom<Control>(badges.GetVisualParent());
            Border check = Assert.Single(slot.GetVisualDescendants().OfType<Border>(), mark => mark.Name == "MediaTileSelected");
            Border ring = Assert.Single(frame.GetVisualDescendants().OfType<Border>(), mark => mark.Name == "MediaTileSelectedRing");
            Assert.Equal(new Rect(slot.Bounds.Size), badges.Bounds);
            Assert.True(check.IsVisible && ring.IsVisible);
            Assert.Equal(new Thickness(2), ring.BorderThickness);
            Assert.Equal(new CornerRadius(0), ring.CornerRadius);
            Assert.Equal(frame.Bounds.Width, ring.Bounds.Width, 1);
            Assert.Equal(WorkspaceMetrics.Space4, view.FavoriteToggleButton.Bounds.Top);
            Assert.Equal(WorkspaceMetrics.Space4, view.FavoriteToggleButton.Bounds.Left);
            Assert.Equal(WorkspaceMetrics.Space4, check.Bounds.Top);

            MediaLibraryTileRow rebound = new(new MediaLibraryTile(missing, [missing]), 1);
            view.DataContext = rebound;
            foreach (MediaTileSize size in Enum.GetValues<MediaTileSize>())
            {
                view.Appearance = MediaTileMetrics.For(size, MediaTileCaption.All);
                window.UpdateLayout();
                Assert.Same(rebound, view.DataContext);
                Assert.Equal(view.Appearance.PreviewHeight, slot.Bounds.Height);
                PlacedBadge flag = Assert.Single(badges.Plan.Badges, mark => mark.Badge.Id == MediaBadgeId.Missing);
                Assert.Equal(WorkspaceMetrics.Space4, check.Bounds.Top);
                Assert.True(flag.Bounds.Left - check.Bounds.Right >= WorkspaceMetrics.Space4 - 0.5,
                    $"{size}: selection check {check.Bounds} keeps no gap to the corner badge {flag.Bounds}.");
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void TheArrivedThumbnailEndsTheLoadingSkeleton() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaTileView tile = new(new Border(), new ToggleButton(), new MediaBadgeView(), "MediaTileThumbnailSelected");
        tile.SetLoading(true);
        Assert.True(tile.IsLoading);
        using Bitmap bitmap = new(new MemoryStream(MeowChan.Tests.Shared.BooruUiFixtures.Png(1)));
        tile.ShowThumbnail(bitmap, arrivedAsync: false);
        Assert.False(tile.IsLoading);
        Assert.False(tile.LoadingSkeleton.IsVisible);
    });

    [Fact]
    public void FullTileCaptionsFitWithSymmetricInsetsAtEverySize() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaLibraryEntry entry = Entry() with { Length = 8192 };
        MediaLibraryEntry second = entry with { Thread = new ResourceId("s", "b", "2") };
        MediaLibraryTile group = new(entry, [entry, second], MediaLibraryFavoriteState.All);
        MediaLibraryTileView view = new() { DataContext = Row(entry, MediaLibraryFlag.Yes, tags: 2, tile: group) };
        Window window = new() { Width = 500, Height = 400, Content = view };
        try
        {
            window.Show();
            foreach (MediaTileSize size in Enum.GetValues<MediaTileSize>())
            {
                for (int flags = 0; flags <= (int)MediaTileCaption.All; flags++)
                {
                    view.Appearance = MediaTileMetrics.For(size, (MediaTileCaption)flags);
                    window.UpdateLayout();
                    Control content = ById<Control>(view, "MediaLibraryTileContent");
                    Control chip = ById<Control>(content, "MediaTileTag0");
                    Point inset = content.TranslatePoint(default, view)!.Value;
                    Point chipEnd = chip.TranslatePoint(new Point(chip.Bounds.Width, chip.Bounds.Height), content)!.Value;
                    bool details = ((MediaTileCaption)flags).HasFlag(MediaTileCaption.Details);
                    Assert.Equal(new Point(4, 4), inset);
                    Assert.Equal(4, view.Bounds.Width - inset.X - content.Bounds.Width, 1);
                    Assert.Equal(4, view.Bounds.Height - inset.Y - content.Bounds.Height, 1);
                    Assert.Equal(details, chip.IsEffectivelyVisible);
                    if (details) Assert.True(new Rect(content.Bounds.Size).Contains(chipEnd));
                }
            }
        }
        finally { window.Close(); }

        static T ById<T>(Visual root, string id) where T : Control =>
            Assert.Single(root.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheSelectionRingUsesTheAccentInBothThemesAndStaysSquare(bool dark) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaLibraryTileView view = new() { DataContext = Row(Entry()) };
        Window window = new() { Width = 500, Height = 400, Content = new ListBoxItem { Content = view, IsSelected = true },
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light };
        try
        {
            window.Show();
            window.UpdateLayout();
            Border ring = Assert.Single(view.GetVisualDescendants().OfType<Border>(), mark => mark.Name == "MediaTileSelectedRing");
            Color accent = Assert.IsAssignableFrom<ISolidColorBrush>(window.FindResource(window.ActualThemeVariant, "Workspace.Accent")!).Color;
            Assert.Equal(accent, Assert.IsAssignableFrom<ISolidColorBrush>(ring.BorderBrush).Color);
            Assert.Equal(new CornerRadius(0), ring.CornerRadius);
            Assert.Equal(new Thickness(2), ring.BorderThickness);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void TheFillingTileTurnsHalfTheGapOnEachSideIntoTheExactVisualGap() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaLibraryTileView view = new() { StretchToCell = true, DataContext = Row(Entry()) };
        Border cell = new() { Width = 380, Height = 300, Child = view };
        Window window = new() { Width = 500, Height = 400, Content = cell };
        try
        {
            window.Show();
            foreach (int gap in new[] { 0, 8, 32 })
            {
                view.Appearance = MediaTileMetrics.For(MediaTileSize.Medium, MediaTileCaption.All, gap);
                window.UpdateLayout();
                MediaTileView frame = Assert.Single(view.GetVisualDescendants().OfType<MediaTileView>());
                Assert.True(double.IsPositiveInfinity(view.MaxWidth));
                Assert.Equal(gap / 2d, frame.Margin.Left);
                Assert.Equal(gap / 2d, frame.Margin.Right);
                Assert.Equal(view.Bounds.Width - gap, frame.PictureSlot.Bounds.Width, 1);
                Assert.Equal(view.Bounds.Width - gap, frame.Bounds.Width, 1);
            }
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    [InlineData(32)]
    public void AdjacentRealizedTilesKeepTheConfiguredGapBeforeAndAfterSelection(int gap) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        // The page's grid as it is built (MediaPage: the media-tile-grid list, the tile panel and filling tiles behind real ListBoxItems),
        // where the generic row states of WorkspaceStyles reach the containers. The test above puts one tile into a Border and skips that
        // path; the Astra review found the 11/7 padding, the 1-dip edge and, once selected, the 3-dip bar with another padding on every
        // realized media tile.
        MediaTileAppearance appearance = MediaTileMetrics.For(MediaTileSize.Medium, MediaTileCaption.Default, gap);
        ListBox grid = new()
        {
            SelectionMode = SelectionMode.Multiple, Classes = { "media-tile-grid" },
            ItemsSource = Enumerable.Range(0, 8).Select(index => Row(Entry(index + ".png"))).ToArray(),
            ItemsPanel = new FuncTemplate<Panel?>(() => new MediaTilePanel
            {
                ItemHeight = appearance.CellHeight, ColumnWidth = appearance.CellWidth, FillColumns = true, NavigateAcrossRowEdges = true
            }),
            ItemTemplate = new FuncDataTemplate<MediaLibraryTileRow>((_, _) => new MediaLibraryTileView { StretchToCell = true, Appearance = appearance })
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(grid, ScrollBarVisibility.Disabled);
        Window window = new() { Width = 900, Height = 600, Content = grid };
        try
        {
            window.Show();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            MediaTilePanel panel = Assert.IsType<MediaTilePanel>(grid.ItemsPanelRoot);
            Assert.True(panel.Columns >= 2);
            ListBoxItem[] containers =
            [
                Assert.IsAssignableFrom<ListBoxItem>(grid.ContainerFromIndex(0)),
                Assert.IsAssignableFrom<ListBoxItem>(grid.ContainerFromIndex(1)), // the neighbour in the row
                Assert.IsAssignableFrom<ListBoxItem>(grid.ContainerFromIndex(panel.Columns)) // the neighbour in the column
            ];
            MediaLibraryTileView[] tiles = containers.Select(container => Assert.Single(container.GetVisualDescendants().OfType<MediaLibraryTileView>())).ToArray();

            Rect InPanel(Control part) => new(part.TranslatePoint(default, panel)!.Value, part.Bounds.Size);
            MediaTileView Frame(int index) => Assert.Single(tiles[index].GetVisualDescendants().OfType<MediaTileView>());
            static void SamePlace(Rect before, Rect after)
            {
                Assert.Equal(before.X, after.X, 6);
                Assert.Equal(before.Y, after.Y, 6);
                Assert.Equal(before.Width, after.Width, 6);
                Assert.Equal(before.Height, after.Height, 6);
            }

            // The container gives its whole cell to the tile: no padding, no edge, no margin.
            for (int index = 0; index < containers.Length; index++)
            {
                Assert.Equal(default, containers[index].Padding);
                Assert.Equal(default, containers[index].BorderThickness);
                Assert.Equal(default, containers[index].Margin);
                Assert.Equal(0, tiles[index].TranslatePoint(default, containers[index])!.Value.X, 6);
                Assert.Equal(0, tiles[index].TranslatePoint(default, containers[index])!.Value.Y, 6);
                Assert.Equal(containers[index].Bounds.Width, tiles[index].Bounds.Width, 6);
                Assert.Equal(containers[index].Bounds.Height, tiles[index].Bounds.Height, 6);
            }
            Rect[] cells = containers.Select(InPanel).ToArray();
            Rect[] frames = containers.Select((_, index) => InPanel(Frame(index))).ToArray();
            // The cells lie flush. The whole distance between two neighbours is the configured gap: half of it around each tile.
            Assert.Equal(0, cells[1].Left - cells[0].Right, 6);
            Assert.Equal(0, cells[2].Top - cells[0].Bottom, 6);
            Assert.Equal(gap, frames[1].Left - frames[0].Right, 6);
            Assert.Equal(gap, frames[2].Top - frames[0].Bottom, 6);
            for (int index = 0; index < containers.Length; index++)
            {
                Assert.Equal(gap / 2d, frames[index].Left - cells[index].Left, 6);
                Assert.Equal(gap / 2d, cells[index].Right - frames[index].Right, 6);
                Assert.Equal(gap / 2d, frames[index].Top - cells[index].Top, 6);
                Assert.Equal(gap / 2d, cells[index].Bottom - frames[index].Bottom, 6);
            }

            // Selection fills the container and shows the tile's own ring: no bar, no other padding, nothing moves.
            Color accentSurface = Assert.IsAssignableFrom<ISolidColorBrush>(window.FindResource(window.ActualThemeVariant, "Workspace.AccentSurface")).Color;
            containers[0].IsSelected = true;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(containers[0].IsSelected);
            Assert.Equal(default, containers[0].BorderThickness);
            Assert.Equal(default, containers[0].Padding);
            Assert.Equal(accentSurface, Assert.IsAssignableFrom<ISolidColorBrush>(containers[0].Background).Color);
            Assert.Equal(default, containers[1].BorderThickness);
            Assert.Equal(default, containers[1].Padding);
            Assert.Equal(default, containers[2].BorderThickness);
            Border ring = Assert.Single(Frame(0).GetVisualDescendants().OfType<Border>(), border => border.Name == "MediaTileSelectedRing");
            Assert.True(ring.IsVisible);
            Assert.Equal(new Thickness(2), ring.BorderThickness);
            for (int index = 0; index < containers.Length; index++)
            {
                SamePlace(cells[index], InPanel(containers[index]));
                SamePlace(frames[index], InPanel(Frame(index)));
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void TheExtraRowsAreOptionalWithoutLosingTheAccessibleDescription() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaLibraryTileView view = new() { DataContext = Row(Entry(), tags: 2) };
        Window window = new() { Width = 500, Height = 400, Content = view };
        try
        {
            window.Show();
            string name = AutomationProperties.GetName(view)!;
            Control details = view.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "MediaTileDetails");
            Control tags = view.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "MediaTileTags");
            view.Appearance = MediaTileMetrics.For(MediaTileSize.Medium, MediaTileCaption.All);
            window.UpdateLayout();
            Assert.True(details.IsVisible && tags.IsVisible);
            view.Appearance = MediaTileMetrics.For(MediaTileSize.Medium, MediaTileCaption.All & ~MediaTileCaption.Details);
            window.UpdateLayout();
            Assert.False(details.IsVisible || tags.IsVisible);
            Assert.Equal(name, AutomationProperties.GetName(view));
            Assert.Equal(MediaTileMetrics.DetailsLine, MediaTileMetrics.For(MediaTileSize.Medium, MediaTileCaption.All).CellHeight
                - MediaTileMetrics.For(MediaTileSize.Medium, MediaTileCaption.All & ~MediaTileCaption.Details).CellHeight);
        }
        finally { window.Close(); }
    });

    private static string QualifiedDirectory() =>
        Path.GetFullPath(Path.Combine(Path.GetTempPath(), "uix13-badge-fixture"));

    [Fact]
    public void RebindingAnUnchangedStateAllocatesNothing() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        // Astra review UIX-13: the production path with the reject query connected. The tile asks the page (IsEntryRejected), the page asks the
        // session's lookup (DesktopSessionHost.IsMediaRejected: one identity per ask, then the published index and the boundary). The earlier
        // check left IsRejected unset and so never saw what every realized tile paid on every refresh.
        MediaLibraryEntry entry = Entry("a.gif") with { Directory = QualifiedDirectory(), Sha256 = new string('b', 64) };
        MediaRejectSnapshot rejects = new(1, new[] { MediaRejectStore.KeyOf(entry)! }.ToFrozenSet());
        int lookups = 0;
        MediaPage page = new(_ => throw new InvalidOperationException("The badge query opens no archive."));
        page.AttachMediaRejects(() => rejects.Revision, _ => Task.FromResult(rejects.Revision), SessionLookup, (_, _, _) => Task.CompletedTask);
        MediaLibraryTileView view = new() { InTagQueue = _ => true, IsRejected = page.IsEntryRejected, DataContext = Row(entry, MediaLibraryFlag.Yes, tags: 2) };
        Assert.True(view.Badges.State.Rejected);
        Assert.Contains(Texts.T("gallery.deleteMark.badge"), view.BadgeDescription);
        Assert.Equal(1, lookups); // one bind, one lookup: the page hands the entry over and projects no identity of its own

        // An occurrence without a stable identity (a missing file) gets its "no" from the lookup's own check, as before.
        Assert.False(page.IsEntryRejected(entry with { Presence = MediaLibraryPresence.Missing }));
        Assert.Equal(2, lookups);

        for (int warm = 0; warm < 8; warm++) view.RefreshQueueBadge();
        string sentence = view.BadgeDescription;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int index = 0; index < 2000; index++) view.RefreshQueueBadge();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Same(sentence, view.BadgeDescription);
        Assert.Equal(2, lookups);
        Assert.True(allocated < 16 * 1024, "A refresh of an unchanged state must not allocate: " + allocated + " bytes over 2000 refreshes.");

        // The session's lookup for the media page: the identity once, then the published index and the boundary.
        bool SessionLookup(MediaLibraryEntry asked, MediaContentBoundary boundary)
        {
            lookups++;
            return MediaRejectStore.KeyOf(asked) is { } key && rejects.Contains(key) && boundary.Allows(asked);
        }
    });

    [Fact]
    public void ThePagesRejectQueryAsksTheLookupOncePerQueryAndAllocatesNothingItself() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaLibraryEntry entry = Entry("a.png") with { Directory = QualifiedDirectory(), Sha256 = new string('c', 64) };
        int lookups = 0;
        MediaPage page = new(_ => throw new InvalidOperationException("The badge query opens no archive."));
        page.AttachMediaRejects(() => 1L, _ => Task.FromResult(1L), (_, _) => { lookups++; return true; }, (_, _, _) => Task.CompletedTask);
        Assert.True(page.IsEntryRejected(entry));
        Assert.Equal(1, lookups);
        // Before the fix the page projected a key for its pre-check on every query, and the lookup a second one.
        for (int warm = 0; warm < 8; warm++) page.IsEntryRejected(entry);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int index = 0; index < 2000; index++) page.IsEntryRejected(entry);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(2009, lookups);
        Assert.True(allocated < 16 * 1024, "A query of an unchanged entry must not allocate: " + allocated + " bytes over 2000 queries.");
    });

    [Fact]
    public void TheDeletionMarkIsAskedAtABindOnThePagesReportAndWhenTheTileReturnsToTheTree() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaLibraryEntry entry = Entry("a.png") with { Directory = QualifiedDirectory(), Sha256 = new string('d', 64) };
        MediaLibraryTileRow row = Row(entry);
        bool marked = false;
        int asks = 0;
        MediaLibraryTileView view = new() { IsRejected = _ => { asks++; return marked; }, DataContext = row };
        Assert.Equal(1, asks);
        Assert.False(view.Badges.State.Rejected);
        for (int index = 0; index < 5; index++) view.RefreshQueueBadge();
        Assert.Equal(1, asks); // a refresh of something else (the queue, a caption part) keeps the known answer

        // The answer stays until the page reports a change; the report asks again and the badge and the name follow.
        marked = true;
        view.RefreshQueueBadge();
        Assert.Equal(1, asks);
        Assert.False(view.Badges.State.Rejected);
        view.RefreshRejectBadge();
        Assert.Equal(2, asks);
        Assert.True(view.Badges.State.Rejected);
        Assert.Contains(Texts.T("gallery.deleteMark.badge"), AutomationProperties.GetName(view));

        // Another row is another bind.
        view.DataContext = Row(Entry("b.png") with { Directory = QualifiedDirectory(), Sha256 = new string('e', 64) });
        Assert.Equal(3, asks);

        // A tile that left the tree may have missed the page's report: back in the tree it asks again before it shows the old mark.
        Border host = new();
        Window window = new() { Width = 500, Height = 400, Content = host };
        try
        {
            window.Show();
            view.DataContext = row;
            Assert.Equal(4, asks);
            Assert.True(view.Badges.State.Rejected);
            host.Child = view; // attached: the known answer stays
            window.UpdateLayout();
            Assert.Equal(4, asks);
            Assert.True(view.Badges.State.Rejected);
            host.Child = null; // left the tree: the page's reports no longer reach it
            marked = false;
            host.Child = view; // back: asks again before it shows the old mark
            window.UpdateLayout();
            Assert.Equal(5, asks);
            Assert.False(view.Badges.State.Rejected);
            Assert.DoesNotContain(Texts.T("gallery.deleteMark.badge"), AutomationProperties.GetName(view));
        }
        finally { window.Close(); }
    });
}
