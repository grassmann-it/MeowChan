using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

// G1 + GL0 (PLAN-TAGGING-GALERIE-UX-1.1 §3/§6, PLAN-GALERIE-LAYOUT-BLOECKE §4): the gallery chrome is one pure plan. These tests cover the
// whole matrix without a window: mode × work view × layout choice × state (GL0), mode × view × width × panel × video (G1), the overflow
// priority, E1's favourite placement, the slideshow hold of the tagging mode, and the source hooks that make the viewer apply the plan.
[Collection("Avalonia global state")]
public sealed class GalleryChromePlanTests
{
    private static readonly WorkView[] Views = [WorkView.Barebones, WorkView.Simple, WorkView.Advanced];

    private static GalleryChromeInput Input(GalleryChromeMode mode = GalleryChromeMode.View, WorkView view = WorkView.Simple,
        GalleryLayoutChoice? choice = null, bool mediaFocus = false, bool overlay = false, bool controlsHidden = false, bool video = false,
        bool panelOpen = false, bool panelCoupled = false, double width = 1920, double height = 1030) =>
        new(mode, view, choice ?? GalleryLayoutChoice.Default, mediaFocus, overlay, controlsHidden, video, panelOpen, panelCoupled, width, height);

    private static GalleryChromePlan Plan(GalleryChromeInput input) => GalleryChromePlan.Resolve(input);

    [Theory]
    [InlineData(800)]
    [InlineData(1280)]
    [InlineData(1920)]
    public void NavigationVideoTransportAndTaggingDecisionsFollowAutoHide(double width)
    {
        foreach (WorkView view in Views)
        {
            GalleryChromeInput input = Input(view: view, width: width, overlay: true, video: true, panelOpen: true);
            GalleryChromePlan shown = Plan(input);
            GalleryChromePlan hidden = Plan(input with { ControlsHidden = true });
            Assert.True(shown.Nav && shown.More && shown.Transport);
            Assert.True(hidden.Transport);
            Assert.False(hidden.Nav);
            Assert.False(hidden.More);
            Assert.Equal(shown, Plan(input with { ControlsHidden = false }));
            GalleryChromePlan tagging = Plan(input with { Mode = GalleryChromeMode.Tag, Walk = true, PanelCoupled = true });
            Assert.True(tagging.DecisionRow && tagging.Nav && tagging.Transport);
            Assert.False(tagging.Tools);
        }
    }

    [Theory]
    [InlineData(800)]
    [InlineData(1280)]
    [InlineData(1920)]
    public void TrashIsInTheActionsMenuForAnEligibleMediumAcrossModesAndToolsStates(double width)
    {
        GalleryChromeInput input = Input(width: width) with { CanMoveToTrash = true };
        Assert.True(Plan(input).MoveToTrash);
        Assert.False(Plan(input with { CanMoveToTrash = false }).MoveToTrash);
        Assert.True(Plan(input with { MediaFocus = true }).MoveToTrash);
        Assert.False(Plan(input with { ControlsHidden = true }).MoveToTrash);
        Assert.True(Plan(input with { Choice = new(Tools: false) }).MoveToTrash);
        Assert.True(Plan(input with { Mode = GalleryChromeMode.Tag, Walk = true }).MoveToTrash);
    }

    [Theory]
    [InlineData(ShortcutPlatform.Windows)]
    [InlineData(ShortcutPlatform.MacOS)]
    [InlineData(ShortcutPlatform.Linux)]
    public void TheGalleryTrashGestureLeavesPlainBackspaceForTaggingUndo(ShortcutPlatform platform)
    {
        var bindings = EffectiveShortcutBindings.Build(null, platform);
        KeyEventArgs trash = platform == ShortcutPlatform.MacOS
            ? new() { Key = Key.Back, KeyModifiers = KeyModifiers.Meta }
            : new() { Key = Key.Delete };
        KeyEventArgs back = new() { Key = Key.Back };
        Assert.True(bindings.Matches(trash, CommandCatalog.MoveMediaToTrash, "gallery"));
        Assert.True(bindings.Matches(trash, CommandCatalog.MoveMediaToTrash, "gallery-tagging"));
        Assert.False(bindings.Matches(back, CommandCatalog.MoveMediaToTrash, "gallery-tagging"));
        Assert.False(bindings.Matches(trash, "tags.queue.back", "gallery-tagging"));
        Assert.True(bindings.Matches(back, "tags.queue.back", "gallery-tagging"));
    }

    [Fact]
    public void GalleryKeepsThePinnedActionLastAndRespectsAnExplicitMenuPlacementOnResize()
    {
        const string help = "gallery.toolbar.help", tags = "gallery.toolbar.tags", slideshow = "gallery.toolbar.slideshow";
        ToolbarLayoutSet layout = ToolbarLayoutSet.Empty.With(ToolbarCustomizer.GalleryBarKey,
            new(ToolbarLabels.Icons, [slideshow, help, tags], [new(help, ToolbarPlacement.Bar, true), new(tags, ToolbarPlacement.Menu, false)]));
        GalleryChromeInput input = Input(view: WorkView.Advanced, width: 800) with { ToolbarLayout = layout };
        GalleryChromePlan narrow = Plan(input);
        Assert.Equal([help], narrow.BarToolIds);
        Assert.True(narrow.Nav && narrow.More);
        Assert.Equal([slideshow, help], Plan(input with { Width = 1280 }).BarToolIds);
        Assert.Equal([slideshow, help], Plan(input with { Width = 1920 }).BarToolIds);
        Assert.True(Plan(input with { Width = 1920 }).ModeIcons);
        Assert.Equal(narrow, Plan(input with { ToolbarLayout = ToolbarLayoutSet.Parse(layout.Format()) }));
        Assert.Empty(Plan(input with { MediaFocus = true }).BarToolIds);
    }

    [Theory]
    [InlineData(1440, 900, true)]
    [InlineData(760, 680, true)]
    [InlineData(760, 400, false)]
    public void FocusWalkKeepsDecisionsWhenTheCompactFilmstripNoLongerFits(double width, double height, bool filmstrip)
    {
        GalleryChromeInput input = Input(GalleryChromeMode.Tag, WorkView.Barebones, width: width, height: height)
            with { Walk = true, FocusWalk = true };
        GalleryChromePlan walk = Plan(input);
        Assert.Equal(filmstrip, walk.Filmstrip);
        Assert.True(walk.DecisionRow);
        Assert.False(walk.Info);
        Assert.False(walk.Hints);
        Assert.False(Plan(input with { Choice = new(Filmstrip: false) }).Filmstrip);
        GalleryChromePlan view = Plan(input with { Mode = GalleryChromeMode.View, Walk = false });
        Assert.False(view.Filmstrip);
        Assert.True(view.Info);
        Assert.False(view.DecisionRow);
    }

    // ---- GL0: mode × view × choice/state (36 cases) ---------------------------------------------------------------------------

    public static IEnumerable<object[]> Gl0Matrix()
    {
        string[] variants = ["default", "filmstrip-off", "dock-top", "tools-off", "hints-off", "media-focus"];
        foreach (bool tag in new[] { false, true })
            foreach (WorkView view in Views)
                foreach (string variant in variants)
                    yield return [tag, view, variant];
    }

    [Theory, MemberData(nameof(Gl0Matrix))]
    public void TheBlocksFollowViewDefaultThenChoiceThenState(bool tag, WorkView view, string variant)
    {
        GalleryChromeMode mode = tag ? GalleryChromeMode.Tag : GalleryChromeMode.View;
        GalleryLayoutChoice choice = variant switch
        {
            "filmstrip-off" => new(Filmstrip: false),
            "dock-top" => new(FilmstripDock: GalleryFilmstripDock.Top),
            "tools-off" => new(Tools: false),
            "hints-off" => new(Hints: false),
            _ => GalleryLayoutChoice.Default
        };
        bool focus = variant == "media-focus";
        GalleryChromePlan plan = Plan(Input(mode, view, choice, mediaFocus: focus, overlay: true) with { Walk = tag });
        bool filmstripByView = view != WorkView.Barebones; // the policy row "gallery.filmstrip": Hidden in Barebones
        Assert.Equal(!focus && variant != "filmstrip-off" && filmstripByView, plan.Filmstrip);
        Assert.Equal(variant == "dock-top" ? GalleryFilmstripDock.Top : GalleryFilmstripDock.Bottom, plan.FilmstripDock);
        Assert.Equal(!focus && !tag && variant != "tools-off", plan.Tools);
        Assert.Equal(!focus, plan.Info);
        Assert.Equal(!focus && !tag && variant != "hints-off", plan.Hints); // Tag: hints off by the view's default
        Assert.Equal(tag, plan.DecisionRow);
        Assert.Equal(plan.Filmstrip && variant == "dock-top", plan.FilmstripPeek); // overlay on: a top strip peeks, a bottom one never
        Assert.Equal(!focus && !tag && view != WorkView.Barebones, plan.InfoScope);
        Assert.Same(GalleryChromePlan.Priority, plan.BarPriority);
    }

    [Fact]
    public void TheViewDefaultReadsThePolicyAndPutsTheFilmstripAtTheBottom()
    {
        foreach (WorkView view in Views)
        {
            GalleryLayoutChoice viewMode = GalleryChromePlan.ViewDefault(GalleryChromeMode.View, view);
            Assert.Equal(WorkViewPolicy.OnSurface(WorkViewPolicy.Resolve("gallery.filmstrip", view)), viewMode.Filmstrip);
            Assert.Equal(GalleryFilmstripDock.Bottom, viewMode.FilmstripDock); // Tom, GL E1
            Assert.True(viewMode.Tools == true && viewMode.Info == true && viewMode.Hints == true);
            Assert.False(GalleryChromePlan.ViewDefault(GalleryChromeMode.Tag, view).Hints); // the tag panel speaks
        }
        Assert.Equal(new GalleryLayoutChoice(), GalleryLayoutChoice.Default);
    }

    [Fact]
    public void TheChoiceBeatsTheViewDefaultBothWays()
    {
        Assert.True(Plan(Input(view: WorkView.Barebones, choice: new(Filmstrip: true))).Filmstrip);  // R6: on in a view that leaves it away
        Assert.False(Plan(Input(view: WorkView.Advanced, choice: new(Filmstrip: false))).Filmstrip);
        Assert.True(Plan(Input(GalleryChromeMode.Tag, choice: new(Hints: true))).Hints);
        Assert.False(Plan(Input(GalleryChromeMode.Tag, choice: new(Hints: true), panelCoupled: true)).Hints); // ... the coupled panel speaks
        GalleryLayoutChoice choice = GalleryLayoutChoice.Default.With(GalleryBlock.Info, false);
        Assert.False(choice.Of(GalleryBlock.Info));
        Assert.Null(choice.With(GalleryBlock.Info, null).Of(GalleryBlock.Info));
        GalleryChromePlan noInfo = Plan(Input(choice: choice));
        Assert.False(noInfo.Info || noInfo.InfoQuality || noInfo.InfoScope || noInfo.InfoRating);
    }

    [Fact]
    public void TheInvariantsHold()
    {
        foreach (GalleryChromeMode mode in Enum.GetValues<GalleryChromeMode>())
            foreach (WorkView view in Views)
                foreach (bool focus in new[] { false, true })
                {
                    // The video bar is always there for a video, whatever the state.
                    Assert.True(Plan(Input(mode, view, video: true, mediaFocus: focus, controlsHidden: true)).Transport);
                    Assert.False(Plan(Input(mode, view, video: false)).Transport);
                    // Auto-hidden controls: no block and no tool, only the video bar.
                    GalleryChromePlan hidden = Plan(Input(mode, view, new(Tools: true, Info: true, Hints: true, Filmstrip: true), mediaFocus: focus,
                        controlsHidden: true, video: true));
                    Assert.False(hidden.Filmstrip || hidden.Tools || hidden.Info || hidden.Hints || hidden.DecisionRow || hidden.ToolsToggle
                        || hidden.Nav || hidden.More || hidden.Favorite || hidden.Slideshow || hidden.ModeSwitch);
                    // Tag: the tools go into the decision strip.
                    if (mode == GalleryChromeMode.Tag)
                    {
                        GalleryChromePlan tag = Plan(Input(mode, view, new(Tools: true), mediaFocus: focus) with { Walk = true });
                        Assert.False(tag.Tools || tag.Zoom || tag.Tags || tag.Help);
                        Assert.True(tag.PanelToggle);
                        Assert.True(tag.DecisionRow);
                        // Tag without a walk: the same Tag layout, but no decisions (they only exist for the tagging queue).
                        GalleryChromePlan free = Plan(Input(mode, view, new(Tools: true), mediaFocus: focus));
                        Assert.False(free.Tools || free.DecisionRow || free.StripTwoRows);
                    }
                }
        // A low viewer leaves the filmstrip away; a not yet laid out one (0) does not.
        Assert.False(Plan(Input(height: 400)).Filmstrip);
        Assert.True(Plan(Input(height: 0)).Filmstrip);
        // An equal input gives an equal plan (no second layout pass).
        Assert.Equal(Plan(Input()), Plan(Input()));
    }

    [Fact]
    public void SafetyRowsAreNotPartOfThePlan()
    {
        string source = Source("Desktop/GalleryChromePlan.cs");
        foreach (string row in new[] { "gallery.status.favorite-error", "gallery.status.media-unavailable", "gallery.info.provenance", "gallery.favorite.confirm", "gallery.back" })
            Assert.DoesNotContain(row, source);
        Assert.Equal(["Filmstrip", "Tools", "Info", "Hints"], Enum.GetNames<GalleryBlock>());
        Assert.Equal(["Top", "Bottom"], Enum.GetNames<GalleryFilmstripDock>());
        Assert.Equal(["View", "Tag"], Enum.GetNames<GalleryChromeMode>());
    }

    // ---- G1: mode × view × width × panel × video ----------------------------------------------------------------------------

    public static IEnumerable<object[]> G1Matrix()
    {
        // Tag runs with a walk of the tagging queue or without one (any gallery); View never has a walk.
        foreach ((bool tag, bool walk) in new[] { (false, false), (true, false), (true, true) })
            foreach (WorkView view in Views)
                foreach (double width in new[] { 1920d, 1200d, 1024d, 640d })
                    foreach (bool panel in new[] { false, true })
                        foreach (bool video in new[] { false, true })
                            yield return [tag, walk, view, width, panel, video];
    }

    [Theory, MemberData(nameof(G1Matrix))]
    public void TheBarFollowsModeWalkViewWidthPanelAndVideo(bool tag, bool walk, WorkView view, double width, bool panel, bool video)
    {
        GalleryChromeMode mode = tag ? GalleryChromeMode.Tag : GalleryChromeMode.View;
        GalleryChromePlan plan = Plan(Input(mode, view, width: width, panelOpen: panel, panelCoupled: walk && panel, video: video)
            with { PanelDecisions = panel, TagAvailable = walk || !tag, Walk = walk });
        // Never reduced: the arrows with the position, "More", the video bar of a video.
        Assert.True(plan.Nav && plan.More);
        Assert.Equal(video, plan.Transport);
        Assert.True(plan.ModeSwitch || plan.ModeSwitchInMenu); // a walkable list raises it in Barebones too
        Assert.Equal(!tag, plan.ToolsToggle || plan.ToolsToggleInMenu);
        Assert.True(plan.PanelToggle);
        Assert.Equal(!tag && width >= GalleryChromePlan.NarrowWidth, plan.Zoom);
        Assert.Equal(walk, plan.DecisionRow); // Back, Skip, Done & next and the progress only for a walk of the tagging queue
        // E1: in the mode (with or without a walk) the panel's decision row is the one favourite surface; without the panel the button comes back.
        Assert.Equal(tag && panel ? GalleryFavoriteSurface.Panel : GalleryFavoriteSurface.Bar, plan.FavoriteSurface);
        Assert.Equal(!(tag && panel), plan.Favorite || plan.FavoriteInMenu);
        // The movable tools: the view's bar, narrowed by the width (help first, then everything); none in the mode.
        string[] byView = WorkViewPolicy.GalleryBarToolIds(view).ToArray();
        int stage = GalleryChromePlan.OverflowStage(width);
        string[] expected = tag ? [] : byView.Where(id => stage < GalleryChromePlan.LeaveStage(view, id)).ToArray();
        Assert.Equal(expected, plan.BarToolIds);
        // The info line: quality always; the scope only outside the mode and as the view says; the rating yields to the panel's row.
        Assert.True(plan.InfoQuality);
        Assert.Equal(!tag && view != WorkView.Barebones && width >= GalleryChromePlan.NarrowWidth, plan.InfoScope); // S2: the scope leaves below 900
        Assert.Equal(!panel, plan.InfoRating); // there is no rating button on the bar any more (review 15.11.): only an open panel shows the rating instead
        Assert.Equal(walk, plan.StripTwoRows); // queue decisions keep their own row so toolbar geometry is mode-independent
    }

    // ---- GL5d: the overflow table of UX spec S2, one row per stage x view ----------------------------------------------------

    [Theory]
    [InlineData(1920, 0)] [InlineData(1280, 0)]
    [InlineData(1279, 1)] [InlineData(1100, 1)]
    [InlineData(1099, 2)] [InlineData(900, 2)]
    [InlineData(899, 3)] [InlineData(640, 3)]
    [InlineData(639, 4)] [InlineData(300, 4)]
    [InlineData(0, 0)] // not laid out yet: nothing leaves
    public void TheStagesAreTheBarWidthsOfTheSpec(double width, int stage) => Assert.Equal(stage, GalleryChromePlan.OverflowStage(width));

    // view, width, the movable tools on the bar (policy order), Layout on the bar, mode as icons, 1:1 on the bar, the info scope
    public static IEnumerable<object[]> OverflowTable()
    {
        const string tags = "gallery.toolbar.tags", slideshow = "gallery.toolbar.slideshow", help = "gallery.toolbar.help";
        // Without destination actions: stage 1 help to More, stage 2 Layout and the words, stage 3 zoom and the other tools.
        yield return [WorkView.Advanced, 1920d, new[] { tags, slideshow, help }, true, false, true, true];
        yield return [WorkView.Advanced, 1279d, new[] { tags, slideshow }, true, false, true, true];
        yield return [WorkView.Advanced, 1099d, new[] { tags, slideshow }, false, true, true, true];
        yield return [WorkView.Advanced, 899d, Array.Empty<string>(), false, true, false, false];
        yield return [WorkView.Advanced, 639d, Array.Empty<string>(), false, true, false, false];
        // Simple: no help and no Layout on the bar; stage 2 tags (and the words), stage 3 the slideshow (and the scope).
        yield return [WorkView.Simple, 1920d, new[] { tags, slideshow }, false, false, true, true];
        yield return [WorkView.Simple, 1279d, new[] { tags, slideshow }, false, false, true, true];
        yield return [WorkView.Simple, 1099d, new[] { slideshow }, false, true, true, true];
        yield return [WorkView.Simple, 899d, Array.Empty<string>(), false, true, false, false];
        yield return [WorkView.Simple, 639d, Array.Empty<string>(), false, true, false, false];
        // Barebones: only the core (arrows, zoom, post panel and favourite, More, tools toggle) at every stage; no scope at all.
        foreach (double width in new[] { 1920d, 1279d, 1099d, 899d, 639d })
            yield return [WorkView.Barebones, width, Array.Empty<string>(), false, width < 1100, width >= 900, false];
    }

    [Theory, MemberData(nameof(OverflowTable))]
    public void TheBarFollowsTheOverflowTableOfTheSpec(WorkView view, double width, string[] barTools, bool layout, bool modeIcons, bool actual, bool scope)
    {
        GalleryChromePlan plan = Plan(Input(view: view, width: width));
        Assert.Equal(barTools, plan.BarToolIds);
        Assert.Equal(layout, plan.LayoutOnBar);
        Assert.Equal(modeIcons, plan.ModeIcons);
        Assert.Equal(actual, plan.ActualSize);
        Assert.Equal(scope, plan.InfoScope);
        Assert.True(plan.Nav && plan.More);
        Assert.True(plan.PanelToggle);
        Assert.Equal(width >= GalleryChromePlan.CompactWidth, plan.ToolsToggle);
        Assert.Equal(width < GalleryChromePlan.CompactWidth, plan.ToolsToggleInMenu);
        Assert.False(plan.Favorite);
        Assert.True(plan.FavoriteInMenu);
    }

    [Theory]
    [InlineData(800, false)]
    [InlineData(1280, true)]
    [InlineData(1380, true)]
    [InlineData(1920, true)]
    public void CollectionIsOfferedAtEveryWidthAndZoomFitsOnTheLeadingEdge(double width, bool zoom)
    {
        GalleryChromePlan plan = Plan(Input(view: WorkView.Advanced, width: width) with
        {
            HasDestinations = true, SlideshowActive = true, SlideshowRunning = true
        });
        Assert.True(plan.More && plan.Nav && plan.PanelToggle && plan.Slideshow);
        Assert.True(plan.CollectionOffered);
        Assert.Equal(zoom, plan.Zoom && plan.ActualSize);
    }

    [Fact]
    public void AnActiveSlideshowKeepsItsToggleAtEveryStageInEveryView()
    {
        foreach (WorkView view in Views)
            foreach (double width in new[] { 1920d, 1279d, 1099d, 899d, 639d })
                Assert.True(Plan(Input(view: view, width: width) with { SlideshowActive = true }).Slideshow);
    }

    [Fact]
    public void TheModeSwitchIconsFollowTheCompactToolbarWidthOfTheViewer()
    {
        // The viewer picks words or icons by its own width constant; the plan says the same.
        Assert.Equal(GalleryChromePlan.CompactWidth, GalleryViewer.CompactToolbarWidth);
        Assert.False(Plan(Input(width: GalleryChromePlan.CompactWidth)).ModeIcons);
        Assert.True(Plan(Input(width: GalleryChromePlan.CompactWidth - 1)).ModeIcons);
        Assert.False(Plan(Input(width: 1012, panelOpen: true)).ModeIcons);
    }

    [Fact]
    public void TheOverflowPriorityLetsTheLowestToolGoFirstAndNeverTheCore()
    {
        Assert.Equal(["gallery.toolbar.help", "gallery.toolbar.slideshow", "gallery.toolbar.tags"], GalleryChromePlan.OverflowOrder);
        // The keep-visible order protects navigation, More and the side-panel slot.
        Assert.Equal(["gallery.position", "gallery.toolbar.more", "gallery.toolbar.post-panel"], GalleryChromePlan.Priority.Take(3));
        Assert.All(GalleryChromePlan.OverflowOrder, id => Assert.Contains(id, WorkViewPolicy.GalleryMovableToolIds));
        Assert.All(GalleryChromePlan.Priority, id => WorkViewPolicy.Get(id));
        // Advanced on a shrinking viewer: help leaves first, then the rest; navigation and More stay.
        string[] Bar(double width) => Plan(Input(view: WorkView.Advanced, width: width)).BarToolIds.ToArray();
        Assert.Equal(["gallery.toolbar.tags", "gallery.toolbar.slideshow", "gallery.toolbar.help"], Bar(1380));
        Assert.Equal(["gallery.toolbar.tags", "gallery.toolbar.slideshow"], Bar(1279));
        Assert.Equal(["gallery.toolbar.tags", "gallery.toolbar.slideshow"], Bar(1099));
        Assert.Empty(Bar(899));
        // R6: an active slideshow keeps its toggle at every width and with hidden tools.
        Assert.True(Plan(Input(view: WorkView.Barebones, width: 640) with { SlideshowActive = true }).Slideshow);
        Assert.True(Plan(Input(mediaFocus: true) with { SlideshowActive = true }).Slideshow);
        Assert.False(Plan(Input(mediaFocus: true)).Slideshow);
    }

    [Fact]
    public void ThePlanNeverPutsMoreOnTheBarThanTheWorkViewOffers()
    {
        foreach (WorkView view in Views)
            foreach (double width in new[] { 1920d, 1024d, 640d })
                Assert.Empty(Plan(Input(view: view, width: width)).BarToolIds.Except(WorkViewPolicy.GalleryBarToolIds(view)));
    }

    [Fact]
    public void TheSlideshowCoexistsWithTheTaggingModeAndShowsItsToggleOnlyWhileRunning()
    {
        GalleryChromeInput tag = Input(GalleryChromeMode.Tag, WorkView.Advanced, panelOpen: true, panelCoupled: true) with { PanelDecisions = true };
        Assert.False(Plan(tag with { SlideshowActive = true }).Slideshow); // chosen, not running: a row of "More"
        Assert.True(Plan(tag with { SlideshowActive = true, SlideshowRunning = true }).Slideshow); // running: pause is one click away
    }

    [Theory]
    [InlineData(WorkView.Barebones, false, false, false)] // nothing to tag here: Barebones leaves the switch away
    [InlineData(WorkView.Barebones, true, false, true)]   // a walkable list raises it
    [InlineData(WorkView.Barebones, false, true, true)]   // in the mode it is the way out
    [InlineData(WorkView.Simple, false, false, true)]
    [InlineData(WorkView.Advanced, false, false, true)]
    public void TheModeSwitchFollowsTheViewAndTheState(WorkView view, bool available, bool tagging, bool shown) =>
        Assert.Equal(shown, Plan(Input(tagging ? GalleryChromeMode.Tag : GalleryChromeMode.View, view) with { TagAvailable = available }).ModeSwitch);

    [Fact]
    public void TagWithoutAWalkKeepsTheFavouriteInThePanelAndHasNoDecisions()
    {
        GalleryChromeInput free = Input(GalleryChromeMode.Tag, WorkView.Simple, panelOpen: true) with { PanelDecisions = true };
        GalleryChromePlan plan = Plan(free);
        Assert.Equal(GalleryFavoriteSurface.Panel, plan.FavoriteSurface); // E1: the panel's row, not a decision strip
        Assert.False(plan.DecisionRow || plan.Favorite || plan.Tags || plan.Tools || plan.InfoRating);
        Assert.True(plan.ModeSwitch && plan.Nav && plan.More && plan.InfoQuality);
        // The panel closed: the favourite button is back on the bar, so the favourite stays reachable (and the star shows it anyway).
        GalleryChromePlan closed = Plan(free with { PanelOpen = false, PanelDecisions = false });
        Assert.Equal(GalleryFavoriteSurface.Bar, closed.FavoriteSurface);
        Assert.True(closed.FavoriteInMenu && closed.InfoRating);
        // The same with a walk adds the decision strip and nothing else of the layout changes.
        Assert.Equal(plan with { DecisionRow = true, StripTwoRows = true }, Plan(free with { Walk = true }));
    }

    [Fact]
    public void TheModeSwitchStaysTheWayOutWithHiddenTools()
    {
        Assert.True(Plan(Input(GalleryChromeMode.Tag, mediaFocus: true)).ModeSwitch);
        Assert.True(Plan(Input(GalleryChromeMode.Tag, mediaFocus: true)).ToolsToggle); // and the hidden tools can come back
        Assert.False(Plan(Input(mediaFocus: true)).ModeSwitch);
        Assert.Equal(GalleryFavoriteSurface.KeysOnly, Plan(Input(mediaFocus: true)).FavoriteSurface);
        Assert.Equal(GalleryChromeMode.Tag, GalleryChromePlan.ResolveMode(tagging: true));
        Assert.Equal(GalleryChromeMode.View, GalleryChromePlan.ResolveMode(tagging: false));
    }

    [Fact]
    public void TheFavouriteIsRequiredAndThePanelRowTakesItOverInTheMode()
    {
        foreach (WorkView view in Views) Assert.Equal(Presence.Required, WorkViewPolicy.Resolve("gallery.favorite", view));
        GalleryChromePlan tag = Plan(Input(GalleryChromeMode.Tag, panelOpen: true, panelCoupled: true) with { PanelDecisions = true });
        Assert.Equal(GalleryFavoriteSurface.Panel, tag.FavoriteSurface);
        Assert.False(tag.Favorite || tag.Tags || tag.InfoRating); // E1: favourite, rating and "Tag…" leave the bar
        // A panel without the decision row (its owner offers none) leaves the bar's button in place.
        Assert.Equal(GalleryFavoriteSurface.Bar, Plan(Input(GalleryChromeMode.Tag, panelOpen: true)).FavoriteSurface);
        Assert.True(Plan(Input(GalleryChromeMode.Tag, panelOpen: true)).FavoriteInMenu);
        // The passive star is no block: the viewer never hides it for a mode (it is not in the plan).
        Assert.DoesNotContain("_favoriteIndicator", Source("Desktop/GalleryViewer.Chrome.cs"));
    }

    [Fact]
    public void TheHintsSilenceWhatTheSlideshowDoesButNeverWhyItWaits()
    {
        Assert.True(GalleryChromePlan.IsHint(SlideshowStatus.Running));
        Assert.True(GalleryChromePlan.IsHint(SlideshowStatus.Ready));
        foreach (SlideshowStatus reason in new[] { SlideshowStatus.Failed, SlideshowStatus.Context, SlideshowStatus.Paused, SlideshowStatus.TagHold,
                     SlideshowStatus.Inactive, SlideshowStatus.SeekPaused })
            Assert.False(GalleryChromePlan.IsHint(reason));
    }

    // ---- the slideshow in the tagging mode (Tom's E3 addition) -----------------------------------------------------------------

    [Theory]
    [InlineData(true, true, true, false, false, true)]   // the focus is in the panel
    [InlineData(true, true, false, true, false, true)]   // text waits in the field
    [InlineData(true, true, false, false, true, true)]   // the suggestion list is open
    [InlineData(true, true, false, false, false, false)] // the picture has the focus: the slideshow runs on
    [InlineData(false, true, true, true, true, false)]   // outside the mode the open panel pauses instead (PanelBlocks)
    [InlineData(true, false, true, true, true, false)]   // no tag panel
    public void TheTagPanelHoldsTheSlideshowWhileItIsWorkedIn(bool mode, bool open, bool focused, bool text, bool list, bool holds) =>
        Assert.Equal(holds, TaggingSlideshowHold.Holds(mode, open, focused, text, list));

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, true)]  // the post: reading stops the slideshow
    [InlineData(true, false, true, true)]   // the post in the mode too
    [InlineData(true, true, false, true)]   // the tag panel outside the mode: as before
    [InlineData(true, true, true, false)]   // the tag panel in the mode: part of the work, the slideshow may run
    public void OnlyTheTagPanelOfTheModeLetsTheSlideshowRun(bool open, bool tagPanel, bool mode, bool blocks) =>
        Assert.Equal(blocks, TaggingSlideshowHold.PanelBlocks(open, tagPanel, mode));

    [Fact]
    public void TheSlideshowLineOfTheModeIsTheHoldAndAFailure()
    {
        SlideshowStatusInput running = new(Selected: true, Running: true, Started: true, Terminal: false, HasMedia: true, Failed: false,
            Loading: false, Context: false, Help: false, Menu: false, Active: true, SeekPaused: false, Tagging: true);
        Assert.Equal(SlideshowStatus.None, running.Resolve());
        Assert.Equal(SlideshowStatus.TagHold, (running with { TagHold = true }).Resolve());
        Assert.Equal(SlideshowStatus.None, (running with { TagHold = true, Running = false }).Resolve());
        Assert.Equal(SlideshowStatus.Failed, (running with { TagHold = true, Failed = true }).Resolve());
        Assert.Equal(SlideshowStatus.Running, (running with { Tagging = false, TagHold = true }).Resolve()); // only the mode knows the hold
    }

    // ---- the viewer applies the plan in one place ------------------------------------------------------------------------------

    [Fact]
    public void TheViewerAppliesThePlanInOnePlace()
    {
        string chrome = Source("Desktop/GalleryViewer.Chrome.cs");
        Assert.Contains("private GalleryChromePlan BuildChromePlan() => GalleryChromePlan.Resolve(BuildChromeInput());", chrome);
        Assert.Contains("internal void ApplyChrome(bool force = false)", chrome);
        string viewer = string.Concat(Directory.EnumerateFiles(Root("Desktop"), "GalleryViewer*.cs").Where(path => !path.EndsWith("GalleryViewer.Chrome.cs"))
            .Select(File.ReadAllText));
        // The blocks the plan decides are set nowhere else.
        foreach (string block in new[] { "_ratingStatus.IsVisible =", "_quality.IsVisible =", "_taggingStrip.IsVisible =", "_toolsToggle.IsVisible =",
                     "_favorite.IsVisible =", "_contextToggle.IsVisible =", "_workViewTools.IsVisible = _workViewTools" })
            Assert.DoesNotContain(block, viewer);
        Assert.DoesNotContain("UpdateMediaFocusVisibility", viewer);
        Assert.Contains("ApplyChrome(force: true);", Source("Desktop/GalleryViewer.WorkView.cs"));
        Assert.Contains("FilmstripEffectiveFor(BuildChromePlan())", Source("Desktop/GalleryViewer.Filmstrip.cs"));
        Assert.Contains("SlideshowBlockedByPanel", Source("Desktop/GalleryViewer.Overlay.cs"));
        Assert.Contains("bool tagHold = UpdateTaggingHold();", Source("Desktop/GalleryViewer.Overlay.cs"));
        Assert.False(File.Exists(Root("Desktop/GalleryTaggingChrome.cs"))); // folded into the plan
    }

    [Fact]
    public void TheModeSwitchHasACommandAKeyAndTheWindowStartsAndEndsTheMode()
    {
        // Tag works in every gallery: the switch is never disabled with an "add to the queue first" reason.
        Assert.DoesNotContain("_modeTag.IsEnabled", Source("Desktop/GalleryViewer.Chrome.cs"));
        Assert.DoesNotContain("gallery.mode.tagUnavailable", Source("Desktop/Localization/GalleryActionsCatalog.cs"));
        Assert.Contains("_gallery.StartFreeTagMode(", Source("Desktop/Shell/MainWindow.TagQueue.cs"));
        Assert.Contains("_gallery.EndFreeTagMode();", Source("Desktop/Shell/MainWindow.TagQueue.cs"));
        // Tag without a walk opens the tag panel on the shown medium; nothing in that path touches the tagging queue.
        string free = Source("Desktop/GalleryViewer.Chrome.cs");
        int start = free.IndexOf("internal void StartFreeTagMode", StringComparison.Ordinal);
        string body = free[start..free.IndexOf("internal void EndFreeTagMode", start, StringComparison.Ordinal)];
        Assert.Contains("ShowTagPanel(owner);", body);
        Assert.DoesNotContain("Queue", body);
        Assert.Contains("CommandBindings.Matches(e, \"gallery.mode-toggle\")", Source("Desktop/GalleryViewer.cs"));
        string chrome = Source("Desktop/GalleryViewer.Chrome.cs");
        Assert.Contains("TaggingModeRequested?.Invoke(tag);", chrome);
        Assert.Contains("AutomationProperties.SetLiveSetting(_modeAnnouncement, AutomationLiveSetting.Polite);", chrome);
        string mode = Source("Desktop/GalleryViewer.TaggingMode.cs");
        Assert.Equal(2, mode.Split("OnGalleryModeChanged();").Length - 1); // StartTaggingMode and EndTaggingMode
        string window = Source("Desktop/Shell/MainWindow.TagQueue.cs");
        Assert.Contains("_gallery.EndTaggingMode();", window);
        Assert.Contains("StartGalleryTagging(parked, list);", window);
        Assert.Contains("_gallery.StartTaggingMode(walk,", window); // the existing ways in stay
        Assert.Contains("SwitchGalleryTagging(tag)", Source("Desktop/Shell/MainWindow.Gallery.cs"));
        WorkViewEntry row = WorkViewPolicy.Get("gallery.mode");
        Assert.Equal("gallery.mode-toggle", row.CommandId);
        Assert.Equal(Presence.Hidden, row.Barebones);
        Assert.True(row.Simple == Presence.Direct && row.Advanced == Presence.Direct);
    }

    [Fact]
    public void AFreeTagModeSurvivesItsPanelAndOnlyTheSwitchAWalkOrTheViewerEndIt()
    {
        // Q1-L (replaces M1): every way the tag panel goes (its ×, Primary+Shift+T, the side panel's Post segment or ×, the slot closing,
        // the viewer stopping) runs through ReleaseTagPanel. That collapses the panel and keeps a Tag mode without a walk.
        string panel = Source("Desktop/GalleryViewer.TagPanel.cs");
        int release = panel.IndexOf("private bool ReleaseTagPanel()", StringComparison.Ordinal);
        Assert.True(release >= 0, "Closing the tag panel must have a release path.");
        string releaseBody = panel[release..panel.IndexOf("return true;", release, StringComparison.Ordinal)];
        Assert.Contains("OnFreeTagPanelCollapsed();", releaseBody);
        Assert.DoesNotContain("EndFreeTagModeWithPanel", panel);
        Assert.Contains("surface.CloseRequested += CloseTagPanel;", panel);
        Assert.Contains("if (CommandBindings.Matches(e, \"media.tags.edit\")) { CloseTagPanel();", panel);
        Assert.Contains("ReleaseTagPanel();", Source("Desktop/GalleryViewer.SidePanel.cs"));
        Assert.Contains("bool tagOnly = !open && ReleaseTagPanel();", Source("Desktop/GalleryViewer.cs"));

        string chrome = Source("Desktop/GalleryViewer.Chrome.cs");
        Assert.DoesNotContain("EndFreeTagModeWithPanel", chrome);
        int end = chrome.IndexOf("private void OnFreeTagPanelCollapsed()", StringComparison.Ordinal);
        Assert.True(end > 0);
        string body = chrome[end..chrome.IndexOf("internal void SetTaggingAvailable", end, StringComparison.Ordinal)];
        // Only the free mode reacts; the flag is NOT cleared by a collapse (only when the viewer stops), and the chrome offers the way back.
        Assert.Contains("if (!_freeTagMode || _tagging != null) return;", body);
        Assert.Contains("if (_terminalRetirement) { _freeTagMode = false; return; }", body);
        Assert.DoesNotContain("OnGalleryModeChanged();", body); // the mode did not change: no View/Tag flip, no mode announcement
        Assert.Contains("ApplyChrome();", body);
        Assert.Contains("gallery.mode.announce.tagClosed", body);
        Assert.Equal(1, body.Split("_freeTagMode = false;").Length - 1);
        Assert.Contains("internal bool IsTagMode => _tagging != null || _freeTagMode;", chrome);
        // Leaving the mode explicitly clears the flag before it closes the panel, so the release does not react a second time.
        int explicitEnd = chrome.IndexOf("internal void EndFreeTagMode()", StringComparison.Ordinal);
        string explicitBody = chrome[explicitEnd..chrome.IndexOf("private void OnFreeTagPanelCollapsed()", StringComparison.Ordinal)];
        Assert.True(explicitBody.IndexOf("_freeTagMode = false;", StringComparison.Ordinal) < explicitBody.IndexOf("CloseTagPanel();", StringComparison.Ordinal));
        // A walk taking over still clears the free mode, and the switch's View half still ends it.
        Assert.Contains("_freeTagMode = false;", Source("Desktop/GalleryViewer.TaggingMode.cs"));
        Assert.Contains("_gallery.EndFreeTagMode();", Source("Desktop/Shell/MainWindow.TagQueue.cs"));
    }

    [Fact]
    public void TheCollapsedTagInputHasOneCommandAKeyAButtonAndAMenuRowAndWritesNothingToTheQueue()
    {
        string loupe = Source("Desktop/GalleryViewer.QuickTagLoupe.cs");
        // The way back is the existing command (no new binding to collide with K1's macOS decisions) ...
        Assert.Contains("CommandBindings.Tooltip(\"media.tags.edit\"", loupe);
        Assert.Contains("ReopenTagInput()", Source("Desktop/GalleryViewer.Tags.cs"));
        Assert.Contains("!CanOpenTagInputNow", Source("Desktop/GalleryViewer.EntryPoints.cs"));
        Assert.Contains("CanReopenTagInput && _tagNames != null && CanRequestFavorite", loupe);
        Assert.Contains("_tagsButton.Click += (_, _) => RequestTags();", Source("Desktop/GalleryViewer.Tags.cs")); // the "More" row is the same command
        Assert.Contains("Show(_tagInputButton, plan.TagInput);", Source("Desktop/GalleryViewer.Chrome.cs"));
        Assert.Contains("TagInputClosed = CanReopenTagInput", Source("Desktop/GalleryViewer.Chrome.cs"));
        // ... and it opens the panel anew for the medium shown now: no checkpoint, no skip/done write, no queue access.
        string body = loupe[loupe.IndexOf("internal bool ReopenTagInput()", StringComparison.Ordinal)..loupe.IndexOf("private void PresentTagInputButton()", StringComparison.Ordinal)];
        Assert.Contains("ShowTagPanel(owner);", body);
        Assert.DoesNotContain("Queue", loupe);
        Assert.DoesNotContain("Skip", loupe);
        Assert.DoesNotContain("Walk", loupe);
        // No literal spacing in the new block: it reuses the toolbar's own button class and group.
        Assert.DoesNotContain("Margin", loupe);
        Assert.DoesNotContain("Spacing", loupe);
        Assert.Contains("\"gallery-toolbar-action\"", loupe);
        Assert.Contains("ToolTip.SetShowOnDisabled(_tagInputButton, true);", loupe);
    }

    [Fact]
    public void TheCollapsedTagInputButtonShowsIconAndLabelWhenWideAndIconOnlyWhenCompact() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        string previous = Texts.Language;
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        IGalleryTagPanelOwner owner = GalleryRatingKeyTests.LayoutOwner(new PrivateTagStore(temp.Path, lease));
        GalleryViewer viewer = new()
        {
            DecodeImageAsync = (_, _, _) =>
                Task.FromResult<(Bitmap, GalleryImageInfo)>((new RenderTargetBitmap(new PixelSize(64, 64)), new(64, 64, "PNG", false)))
        };
        viewer.ApplyWorkView(WorkView.Simple);
        viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: false, AutoHideControls: false));
        Window window = new() { Width = 1440, Height = 900, Content = viewer, Classes = { MotionPolicy.OffClass } };
        try
        {
            Texts.SetLanguage("de");
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            viewer.SetInteractionAvailable(true);
            BooruComponentDispatcher.Wait(viewer.ShowAsync(owner.Entries[0], CancellationToken.None));
            viewer.StartFreeTagMode(owner);
            viewer.CloseTagPanel();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Button button = viewer.TagInputButton;
            string expectedLabel = Texts.T("gallery.tagInput.open");
            string expectedName = expectedLabel + ": " + Texts.T("window.fullscreen.off");
            var slot = Assert.IsType<SidebarToggleGroup>(button.Parent);
            Assert.Equal(["GalleryToggleContext", "GalleryTagInputOpen"], slot.Children.Select(control => control.Name));
            Assert.Same(slot, Assert.IsType<StackPanel>(slot.Parent).Children[^1]);
            Assert.Equal("GalleryTagInputOpen", button.Name);
            Assert.True(button.IsVisible);
            Assert.True(ToolTip.GetShowOnDisabled(button));
            Assert.Contains("gallery-toolbar-action", button.Classes);
            Assert.Contains("command-icon", button.Classes);
            Assert.False(viewer.IsCompactToolbar);
            Assert.DoesNotContain("icon-only", button.Classes);

            GalleryToolbarActionContent content = Assert.IsType<GalleryToolbarActionContent>(button.Content);
            Assert.Equal(expectedLabel, content.Text);
            Assert.True(content.ShowLabel);
            Assert.True(content.AllowLabel);
            Assert.Equal(expectedName, AutomationProperties.GetName(button));
            Assert.False(string.IsNullOrWhiteSpace(ToolTip.GetTip(button) as string));

            BooruReviewTestPlatform.Resize(window, 900);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.True(viewer.IsCompactToolbar);
            Assert.True(button.IsVisible);
            Assert.Same(content, button.Content);
            Assert.Contains("icon-only", button.Classes);
            Assert.False(content.ShowLabel);
            Assert.False(content.AllowLabel);
            Assert.InRange(button.Bounds.Width, 31.5, 32.5);
            Assert.InRange(button.Bounds.Height, 31.5, 32.5);
            Assert.Equal(expectedName, AutomationProperties.GetName(button));
            Assert.False(string.IsNullOrWhiteSpace(ToolTip.GetTip(button) as string));

            BooruReviewTestPlatform.Resize(window, 1440);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.False(viewer.IsCompactToolbar);
            Assert.DoesNotContain("icon-only", button.Classes);
            Assert.True(content.ShowLabel);
            Assert.True(content.AllowLabel);
        }
        finally
        {
            BooruComponentDispatcher.Wait(viewer.StopAsync());
            window.Close();
            Texts.SetLanguage(previous);
        }
    });

    [Theory]
    [InlineData(ShortcutPlatform.Windows)]
    [InlineData(ShortcutPlatform.MacOS)]
    [InlineData(ShortcutPlatform.Linux)]
    public void TheTagInputKeyIsPrimaryShiftTAndNeverTheModeSwitchOnEveryPlatform(ShortcutPlatform platform)
    {
        // Q1-L adds no binding: the way back to the input is "media.tags.edit" (Primary = Cmd on macOS), the leave key stays Shift+T.
        EffectiveShortcutBindings bindings = EffectiveShortcutBindings.Build(null, platform);
        var edit = ShortcutGesture.Parse("Primary+Shift+T").Resolve(platform);
        var leave = ShortcutGesture.Parse("Shift+T").Resolve(platform);
        Assert.Equal(platform == ShortcutPlatform.MacOS ? KeyModifiers.Meta | KeyModifiers.Shift : KeyModifiers.Control | KeyModifiers.Shift, edit.KeyModifiers);
        Assert.True(bindings.Matches(new KeyEventArgs { Key = edit.Key, KeyModifiers = edit.KeyModifiers }, "media.tags.edit", "gallery"));
        Assert.False(bindings.Matches(new KeyEventArgs { Key = edit.Key, KeyModifiers = edit.KeyModifiers }, "gallery.mode-toggle", "gallery"));
        Assert.True(bindings.Matches(new KeyEventArgs { Key = leave.Key, KeyModifiers = leave.KeyModifiers }, "gallery.mode-toggle", "gallery"));
        Assert.False(bindings.Matches(new KeyEventArgs { Key = leave.Key, KeyModifiers = leave.KeyModifiers }, "media.tags.edit", "gallery"));
        Assert.Empty(bindings.Issues);
    }

    [Theory]
    [InlineData(1920, true)]
    [InlineData(1100, true)]
    [InlineData(900, true)]
    [InlineData(759, false)]
    [InlineData(340, false)]
    public void AFreeTagModeWithACollapsedPanelKeepsTheTagInputInTheRightmostSlot(double width, bool modeOnBar)
    {
        foreach (WorkView view in Views)
        {
            GalleryChromeInput input = Input(GalleryChromeMode.Tag, view, width: width) with { TagInputClosed = true, TagAvailable = true };
            GalleryChromePlan plan = Plan(input);
            Assert.True(plan.TagInput);
            Assert.False(plan.PanelToggle);
            Assert.Equal(modeOnBar, plan.ModeSwitch);
            Assert.False(plan.DecisionRow); // no walk: no decision strip and nothing to "skip" or "finish"
            Assert.False(plan.StripTwoRows);
            Assert.True(plan.Nav); // the gallery goes on in the mode
        }
    }

    [Fact]
    public void TheWayBackToTheInputIsOfferedOnlyWhereItIsTrue()
    {
        GalleryChromeInput free = Input(GalleryChromeMode.Tag, width: 1440) with { TagInputClosed = true };
        Assert.True(Plan(free).TagInput);
        Assert.False(Plan(free with { TagInputClosed = false }).TagInput); // the panel is open: the input is there
        Assert.False(Plan(free with { Mode = GalleryChromeMode.View }).TagInput); // View mode: the mode switch is the way in
        Assert.False(Plan(free with { Walk = true }).TagInput); // a walk has its strip and its panel
        Assert.False(Plan(free with { ControlsHidden = true, Overlay = true }).TagInput); // auto-hidden controls take it with the bar
        Assert.True(Plan(free with { MediaFocus = true }).TagInput); // hidden tools keep the way back, like the mode switch
        Assert.True(Plan(free).SamePlacement(Plan(free with { TagInputClosed = false }))); // no movable tool changes place for it
    }

    private static string Source(string relative) => File.ReadAllText(Root(relative));

    private static string Root(string path, [CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../..", path));
}
