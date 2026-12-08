using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

// GL6 (UX spec S1/S2 of PLAN-GALERIE-LAYOUT-BLOECKE): "the toolbar is one row at 760 dip", proved without a window. The overflow stages of
// GalleryChromePlan say which controls are on the bar; this model adds what each of them costs in dip (the widths the viewer's styles give:
// an icon-only button is a 32 dip square, a labelled one its text plus padding, groups stand 12 dip apart) and the test compares the sum with
// the room of the bar. A width where a combination of view, language and slideshow state needs more than the bar has would wrap; the toolbar
// is a Grid of three auto-sized sides, so the plan's overflow order is the only thing that keeps it on one row. The real layout is
// measured again by the gallery-toolbar smoke (RequireToolbar: the toolbar is at most 64 dip high at 760x500 and 1440x920, en and de).
[Collection("Localization")]
public sealed class GalleryToolbarFitTests : IDisposable
{
    public GalleryToolbarFitTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    // ---- the cost of each control (dip) -----------------------------------------------------------------------------------

    private const double Square = 32;            // Workspace.Size.Input: every icon-only button
    private const double GroupGap = 8;           // the sides' Spacing and the gap around the pager
    private const double InGroup = 8;            // workspace-tool-group Spacing (the mode switch uses 4)
    private const double ButtonPadding = 24;     // a labelled button: 12 either side
    private const double CharWidth = 7.5;        // an average character of the 13 px UI font, rounded up so the check errs on the narrow side
    // The room of the bar: the viewer's width minus the dock's margin (8 + 8) and padding (8 + 8): GalleryViewer._chrome.
    private static double Room(double viewerWidth) => viewerWidth - 32;

    private static double Text(string text) => Math.Ceiling(text.Length * CharWidth);

    // The widest label the control can show: a toggle changes its text with its state.
    private static double Labelled(params string[] states) => states.Max(Text);

    private static double ModeSwitch(GalleryChromePlan plan) => plan.ModeIcons
        ? 2 * Square + 4
        : Labelled(Texts.T("gallery.mode.view")) + ButtonPadding + 4 + Labelled(Texts.T("gallery.mode.tag")) + ButtonPadding;

    // The arrows with the position between them: the position text is at least 44 dip (MinWidth) and as wide as its digits ("9999 / 9999" at most).
    private static double Navigation() => Square + Math.Max(44, Text("9999 / 9999")) + Square + 2 * InGroup;

    private static double Group(params double[] controls) => controls.Sum() + InGroup * (controls.Length - 1);

    /// <summary>The width the plan's bar needs in dip: centred navigation plus two equal outside columns.</summary>
    private static double Demand(GalleryChromePlan plan)
    {
        // The fit panel removes optional labels before the pager needs a line of its own.
        List<double> left = new(), right = new();
        if (plan.ModeSwitch) left.Add(ModeSwitch(plan));
        if (plan.More) right.Add(plan.Favorite ? Group(Square, Square) : Square);
        List<double> view = new();
        if (plan.Zoom) view.Add(plan.ActualSize ? Group(Square, Square) : Square);
        if (plan.Tags) view.Add(Square);
        if (plan.Help) view.Add(Square);
        if (plan.Slideshow) view.Add(2 * Square);
        if (plan.LayoutOnBar) view.Add(16 + 16 + 4 + 14); // padding, icon, gap and chevron
        if (plan.ToolsToggle) view.Add(Square);
        if (view.Count > 0) right.Add(Group(view.ToArray()) + InGroup);
        if (plan.PanelToggle || plan.TagInput) right.Add(Square);
        double Side(List<double> groups) => groups.Count == 0 ? 0 : groups.Sum() + GroupGap * (groups.Count - 1);
        double outside = 2 * Math.Max(Side(left), Side(right));
        return (plan.Nav ? Navigation() : 0) + outside + 2 * GroupGap;
    }

    // ---- the widths worth checking: both sides of every stage edge, the window's minimum and wide ones -----------------------

    private static readonly double[] Widths = [759, 760, 800, 899, 900, 1099, 1100, 1279, 1280, 1440, 1920];

    private static GalleryChromePlan Plan(WorkView view, double width, bool slideshowActive, bool video = false) =>
        GalleryChromePlan.Resolve(new GalleryChromeInput(GalleryChromeMode.View, view, GalleryLayoutChoice.Default, MediaFocus: false,
            Overlay: false, ControlsHidden: false, video, PanelOpen: false, PanelCoupled: false, width, Height: 1000)
        {
            SlideshowActive = slideshowActive, SlideshowRunning = slideshowActive, TagAvailable = true
        });

    public static IEnumerable<object[]> Cases()
    {
        foreach (WorkView view in new[] { WorkView.Advanced, WorkView.Simple, WorkView.Barebones })
            foreach (string language in new[] { "de", "en" })
                foreach (double width in Widths)
                    foreach (bool slideshow in new[] { false, true })
                        yield return [view, language, width, slideshow];
    }

    [Theory, MemberData(nameof(Cases))]
    public void TheBarOfEveryViewAndLanguageFitsOnOneRowAtTheMeasuredWidths(WorkView view, string language, double width, bool slideshow)
    {
        Texts.SetLanguage(language);
        GalleryChromePlan plan = Plan(view, width, slideshow);
        double need = Demand(plan), room = Room(width);
        Assert.True(need <= room,
            $"{view} {language} at {width} dip (stage {GalleryChromePlan.OverflowStage(width)}) needs {need} dip of {room}: the bar would wrap. On the bar: "
            + string.Join(", ", plan.BarToolIds) + (plan.LayoutOnBar ? ", layout" : "") + (plan.ModeIcons ? ", mode icons" : ", mode words"));
    }

    [Fact]
    public void CompactShellMinimumUsesStageFourAndKeepsGalleryNavigation()
    {
        const double minimum = 340;
        string window = File.ReadAllText(Root("Desktop/Shell/MainWindow.axaml"));
        Assert.Contains($"MinWidth=\"{minimum}\"", window);
        Assert.Equal(4, GalleryChromePlan.OverflowStage(minimum));
        Assert.Equal(3, GalleryChromePlan.OverflowStage(760));
        GalleryChromePlan plan = Plan(WorkView.Advanced, minimum, slideshowActive: true);
        Assert.True(plan.Nav && plan.More && plan.Slideshow);
        Assert.False(plan.ActualSize || plan.Zoom || plan.ModeSwitch);
        Assert.True(plan.PanelToggle);
        Assert.True(plan.MenuTools && plan.ModeSwitchInMenu && plan.FavoriteInMenu);
        Assert.True(Demand(plan) > Room(minimum)); // the centred pager gets its own row at the window minimum
    }

    [Fact]
    public void GalleryLabelsRetainTheirStateBetweenTheHideAndReturnWidths() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        GalleryToolbarActionContent label = new(new Border(), "Gallery action");
        Button action = new() { Content = label, Classes = { "gallery-toolbar-action" } };
        Border pager = new() { Width = 120, Height = 32 };
        GalleryToolbarPanel toolbar = new() { Children = { new Border { Width = 32 }, pager, action } };
        Window window = new() { Width = 800, Height = 120, Content = toolbar };
        try
        {
            window.Show();
            BooruComponentDispatcher.DrainJobs();
            window.UpdateLayout();
            Assert.True(label.ShowLabel);
            double threshold = Math.Ceiling(pager.DesiredSize.Width + 2 * (action.DesiredSize.Width + GroupGap));
            double insideBand = threshold + 4;
            SetWidth(threshold - 4, showLabel: false);
            SetWidth(insideBand, showLabel: false);
            SetWidth(threshold + 2 * ToolbarLabelTiers.LabelReturnRoom + 4, showLabel: true);
            SetWidth(insideBand, showLabel: true);

            void SetWidth(double width, bool showLabel)
            {
                toolbar.Width = width;
                window.UpdateLayout();
                BooruComponentDispatcher.DrainJobs();
                Assert.Equal(showLabel, label.ShowLabel);
            }
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(340)]
    [InlineData(360)]
    public void BothNavigationButtonsFitAndCanNavigateBesideTheSlideshow(double width) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory directory = new();
        string name = "toolbar.png";
        string path = Path.Combine(directory.Path, name);
        byte[] bytes = Convert.FromBase64String((string)GalleryViewerTests.Formats().Single(row => (string)row[0] == "PNG")[1]);
        File.WriteAllBytes(path, bytes);
        MediaAssetReference asset = new(name, name, "original", name, path, bytes.Length,
            Convert.ToHexString(SHA256.HashData(bytes)), "", name, true);
        MediaAssetSnapshot manifest = new(directory.Path, MediaManifestStatus.Available, 1, "fixture", [asset]);
        GalleryEntry entry = new(new(new("fixture", "gallery", "1"), directory.Path, name), manifest, asset, null, null, false, false);

        Window window = new() { Width = width, Height = 500 };
        GalleryViewer viewer = new();
        window.Content = viewer;
        try
        {
            viewer.ApplyWorkView(WorkView.Advanced);
            viewer.ConfigurePlayback(new GalleryPlaybackPreferences(Mode: GalleryPlaybackMode.Slideshow, ImageSeconds: 60,
                OverlayControls: false, AutoHideControls: false));
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            BooruComponentDispatcher.Wait(viewer.ShowAsync(entry, CancellationToken.None));
            viewer.SetPosition("9999 / 9999", previous: true, next: true);
            BooruComponentDispatcher.Wait(viewer.ExecutePlaybackActionAsync("gallery.slideshow-toggle"));
            window.UpdateLayout();

            Control toolbar = viewer.GetLogicalDescendants().OfType<Control>().Single(control => control.Name == "GalleryToolbar");
            List<VisualClipGuard.Finding> toolbarFindings = [];
            VisualClipGuard.Inspect(window, finding =>
            {
                if (finding.Path.Contains("/GalleryToolbar/", StringComparison.Ordinal)) toolbarFindings.Add(finding);
            });
            Assert.Empty(toolbarFindings);
            Button previous = Assert.IsAssignableFrom<Button>(viewer.WorkViewControl("gallery.nav.previous"));
            Button next = Assert.IsAssignableFrom<Button>(viewer.WorkViewControl("gallery.nav.next"));
            ToggleButton slideshow = Assert.IsAssignableFrom<ToggleButton>(viewer.WorkViewControl("gallery.toolbar.slideshow"));
            Assert.True(slideshow.IsChecked);
            Rect BoundsInToolbar(Control button) => new(Assert.IsType<Point>(button.TranslatePoint(default, toolbar)), button.Bounds.Size);

            Rect left = BoundsInToolbar(previous);
            Rect right = BoundsInToolbar(next);
            Assert.True(left.Left >= 0 && left.Right < right.Left && right.Right <= toolbar.Bounds.Width);
            Assert.True(left.Width >= 30 && right.Width >= 30);
            Rect slideshowBounds = BoundsInToolbar(slideshow);
            Assert.True(right.Top >= slideshowBounds.Bottom || right.Right <= slideshowBounds.Left);
            Control pager = toolbar.GetLogicalDescendants().OfType<Control>().Single(control => control.Name == "GalleryToolbarMiddle");
            Assert.InRange(Math.Abs(BoundsInToolbar(pager).Center.X - toolbar.Bounds.Width / 2), 0, 1);
            Assert.True(slideshow.IsEffectivelyVisible);
            Assert.True(previous.IsEffectivelyEnabled && next.IsEffectivelyEnabled);
            List<int> moves = new();
            viewer.MoveRequested += moves.Add;
            foreach (Button arrow in new[] { previous, next })
            {
                Point center = Assert.IsType<Point>(arrow.TranslatePoint(new Rect(arrow.Bounds.Size).Center, window));
                window.MouseDown(center, MouseButton.Left);
                window.MouseUp(center, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
            }
            Assert.Equal(new[] { -1, 1 }, moves);
        }
        finally
        {
            window.Close();
            BooruComponentDispatcher.Wait(viewer.DisposeAsync().AsTask());
        }
    });

    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    public void AtSevenHundredSixtyTheCentredCoreKeepsBreathingRoom(string language)
    {
        Texts.SetLanguage(language);
        foreach (WorkView view in new[] { WorkView.Advanced, WorkView.Simple, WorkView.Barebones })
        {
            GalleryChromePlan plan = Plan(view, 760, slideshowActive: true);
            // Everything is icon-only below 1100; the movable tools and the layout button are under "More"; an active slideshow keeps its toggle.
            Assert.True(plan.ModeIcons);
            Assert.False(plan.LayoutOnBar);
            Assert.False(plan.Tags || plan.Help);
            Assert.True(plan.Slideshow); // R6: an active slideshow's pause stays one click away
            double need = Demand(plan), room = Room(760);
            Assert.True(need <= room * 0.92, $"{view} {language}: {need} of {room} dip leaves too little spare room for a longer position text or a wider font.");
        }
    }

    [Fact]
    public void TheStagesOnlyEverTakeControlsAwayAsTheBarGetsNarrower()
    {
        // The overflow order must be monotone: a control that left at some width never comes back below it, so the bar never grows
        // while the room shrinks (the check that catches a wrong LeaveStage entry).
        foreach (WorkView view in new[] { WorkView.Advanced, WorkView.Simple, WorkView.Barebones })
        {
            HashSet<string> gone = new();
            foreach (double width in Widths.OrderDescending())
            {
                GalleryChromePlan plan = Plan(view, width, slideshowActive: false);
                foreach (string id in gone) Assert.DoesNotContain(id, plan.BarToolIds);
                foreach (string id in WorkViewPolicy.GalleryMovableToolIds)
                    if (!plan.BarToolIds.Contains(id)) gone.Add(id);
            }
        }
    }

    private static string Root(string path, [System.Runtime.CompilerServices.CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../..", path));
}
