using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

// PLAN-TAGGING-GALERIE-UX-1.1 §6, QW1 to QW5: the gallery presents one position, one status line and one rating.
[Collection("Localization")]
public sealed class GalleryTaggingChromeTests : IDisposable
{
    public GalleryTaggingChromeTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    // ---- QW1: the position once ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Queue 3 of 27", false, null)]            // the arrows are on the screen: they count, the strip does not repeat it
    [InlineData("Queue 3 of 27", true, "Queue 3 of 27")]  // the controls are hidden and the strip peeks in alone: it counts
    [InlineData(null, true, null)]
    public void TheFilmstripRepeatsThePositionOnlyWhileTheArrowsAreAway(string? position, bool controlsHidden, string? expected) =>
        Assert.Equal(expected, GalleryChromePlan.FilmstripPosition(position, controlsHidden));

    [Fact]
    public void ThePositionHooksOfTheViewerUseTheRules()
    {
        string panel = Source("Desktop/GalleryViewer.TagPanel.cs");
        Assert.DoesNotContain("surface.CounterText =", panel);
        string filmstrip = Source("Desktop/GalleryViewer.Filmstrip.cs");
        Assert.Contains("GalleryChromePlan.FilmstripPosition(_compactPosition.Text, OverlayControlsEffective && _overlayHidden)", filmstrip);
        Assert.DoesNotContain("_filmstrip.SetPositionText(_compactPosition.Text)", filmstrip);
        string mode = Source("Desktop/GalleryViewer.TaggingMode.cs");
        Assert.Equal(2, CountOf(mode, "RefreshPanelCounter();")); // the mode starts and ends under an open panel
        // The strip's block disappears with its text, so no gap stays.
        Assert.Contains("_position.IsVisible = !string.IsNullOrEmpty(text);", Source("Desktop/Controls/GalleryFilmstrip.cs"));
    }

    // ---- QW2: the status line once ------------------------------------------------------------------------------------------

    [Fact]
    public void TheStripStatusLineYieldsToThePanelAndComesBackWithoutIt() => WithViewer((viewer, window, owner) =>
    {
        Assert.False(GalleryChromePlan.StripStatusVisible(panelCoupled: true));
        Assert.True(GalleryChromePlan.StripStatusVisible(panelCoupled: false));
        GalleryEntry selected = owner.Entries[0];
        TagQueueKey key = TagQueueKey.From(selected.Key.Thread, selected.Manifest.Directory, selected.Asset.AssetId, null, null, null, null);
        using TaggingWalk walk = new([new TaggingWalkItem(selected.EntryKey, key, selected.Asset.RequestedFileName)], 0,
            TagQueueSnapshot.Empty, new ReadOnlyQueue());
        TextBlock strip = viewer.TaggingStatusText;
        Assert.False(strip.IsEffectivelyVisible);

        viewer.StartTaggingMode(walk, owner, focusTagField: false);
        ContextGestures.Settle(window);
        string sentence = TaggingModeText.Start(walk);
        QuickTagSurface panel = Assert.IsType<QuickTagSurface>(viewer.TagSurface);
        TextBlock announcement = Assert.Single(panel.GetVisualDescendants().OfType<TextBlock>(),
            text => text.Text == sentence && text.IsEffectivelyVisible);
        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(announcement));
        Assert.Equal(AutomationLiveSetting.Off, AutomationProperties.GetLiveSetting(strip));
        Assert.False(strip.IsEffectivelyVisible);

        viewer.CloseTagPanel();
        ContextGestures.Settle(window);
        Assert.False(announcement.IsEffectivelyVisible && announcement.IsAttachedToVisualTree());
        Assert.True(strip.IsEffectivelyVisible);
        Assert.Equal(sentence, strip.Text);
        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(strip));

        viewer.EndTaggingMode();
        ContextGestures.Settle(window);
        Assert.Empty(strip.Text!);
        Assert.False(strip.IsVisible);
    });

    // ---- QW3: no slideshow line in the mode ---------------------------------------------------------------------------------

    private static SlideshowStatusInput PausedByContext(bool tagging) =>
        new(Selected: true, Running: false, Started: true, Terminal: false, HasMedia: true, Failed: false, Loading: false,
            Context: true, Help: false, Menu: false, Active: true, SeekPaused: false, Tagging: tagging);

    [Fact]
    public void TheSlideshowStatusIsNeverShownInTheTaggingModeAndKeepsItsRulesOutsideIt()
    {
        Assert.Equal(SlideshowStatus.Context, PausedByContext(tagging: false).Resolve());
        Assert.Equal(SlideshowStatus.None, PausedByContext(tagging: true).Resolve());
        // The other lines of the slideshow are as silent: a tag panel, help or menu is not a reason to talk about the slideshow.
        Assert.Equal(SlideshowStatus.None, (PausedByContext(true) with { Context = false, Help = true }).Resolve());
        Assert.Equal(SlideshowStatus.None, (PausedByContext(true) with { Context = false, Loading = true }).Resolve());
        Assert.Equal(SlideshowStatus.None, (PausedByContext(true) with { Context = false, Active = false }).Resolve());
        // A failed medium is an error and is never hidden.
        Assert.Equal(SlideshowStatus.Failed, (PausedByContext(true) with { Failed = true }).Resolve());
        // The default (no argument) is the old behaviour.
        Assert.Equal(SlideshowStatus.Context, new SlideshowStatusInput(true, false, true, false, true, false, false, true, false, false, true, false).Resolve());
    }

    [Fact]
    public void TheViewerFillsTheModeIntoTheInputAndRefreshesWhenTheModeStartsAndEnds()
    {
        Assert.Contains("Tagging: IsTagMode, TagHold: _taggingHold).Resolve()", Source("Desktop/GalleryViewer.Playback.cs"));
        string mode = Source("Desktop/GalleryViewer.TaggingMode.cs");
        Assert.Equal(2, CountOf(mode, "RefreshPlaybackControls();"));
    }

    // ---- QW4: seconds and mode under More (E2) ------------------------------------------------------------------------------

    [Fact]
    public void SecondsAndModeAreMenuRowsInEveryView()
    {
        foreach (string id in new[] { "gallery.toolbar.slideshow-seconds", "gallery.toolbar.playback-mode" })
            foreach (WorkView view in WorkViewSetting.All)
                Assert.Equal(Presence.Overflow, WorkViewPolicy.Resolve(id, view));
        // The slideshow toggle itself stays the one slideshow control on the bar.
        Assert.Equal(Presence.Direct, WorkViewPolicy.Resolve("gallery.toolbar.slideshow", WorkView.Advanced));
    }

    // ---- QW5: the rating once -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false, false, true)]  // plain gallery: the info line shows the rating as before
    [InlineData(false, true, false)]  // the panel's row shows it: the info line does not repeat it
    [InlineData(true, false, false)]  // tools hidden: no info line
    [InlineData(true, true, false)]
    public void TheInfoLineRatingYieldsToThePanelsRow(bool mediaFocus, bool rowVisible, bool expected) =>
        Assert.Equal(expected, GalleryChromePlan.InfoRatingVisible(mediaFocus, rowVisible));

    [Fact]
    public void TheViewerRefreshesTheInfoLineWhenThePanelOpensAndCloses() => WithViewer((viewer, window, owner) =>
    {
        viewer.SetFavorite(false, flash: false);
        viewer.SetRating(3, null, flash: false);
        ContextGestures.Settle(window);
        TextBlock rating = Assert.Single(viewer.GetVisualDescendants().OfType<TextBlock>(), text => text.Name == "GalleryRatingStatus");
        GalleryEntry selected = owner.Entries[0];
        Assert.Same(selected, viewer.CurrentEntry);
        Assert.True(rating.IsEffectivelyVisible);

        viewer.Configure(contextOpen: true, showShortcutHelp: false, videoAutoplay: false, videoStartMuted: true, videoVolume: 0);
        ContextGestures.Settle(window);
        Assert.True(viewer.PostDecisionRow?.IsEffectivelyVisible);
        Assert.False(rating.IsEffectivelyVisible);

        viewer.ShowTagPanel(owner, focusField: false);
        ContextGestures.Settle(window);
        Assert.True(viewer.DecisionRow?.IsEffectivelyVisible);
        GalleryDecisionRow post = Assert.IsType<GalleryDecisionRow>(viewer.PostDecisionRow);
        Assert.False(post.IsAttachedToVisualTree() && post.IsEffectivelyVisible);
        Assert.False(rating.IsEffectivelyVisible);

        viewer.CloseTagPanel();
        ContextGestures.Settle(window);
        Assert.True(rating.IsEffectivelyVisible);
        Assert.Same(selected, viewer.CurrentEntry);
    });

    private static void WithViewer(Action<GalleryViewer, Window, IGalleryTagPanelOwner> exercise) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        IGalleryTagPanelOwner owner = GalleryRatingKeyTests.LayoutOwner(new PrivateTagStore(profile.Path, lease));
        await using GalleryViewer viewer = new()
        {
            DecodeImageAsync = (_, _, _) => Task.FromResult<(Bitmap, GalleryImageInfo)>(
                (new RenderTargetBitmap(new PixelSize(64, 96)), new(64, 96, "PNG", false)))
        };
        viewer.ApplyWorkView(WorkView.Advanced);
        viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: false, OverlayPostContext: false));
        Window window = new() { Width = 1440, Height = 880, Content = viewer, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await viewer.ShowAsync(owner.Entries[0], owner.Entries, 1, CancellationToken.None);
            exercise(viewer, window, owner);
        }
        finally { window.Close(); }
    });

    private sealed class ReadOnlyQueue : ITaggingQueueWriter
    {
        public TagQueueSnapshot Current => TagQueueSnapshot.Empty;
        public Task<TagQueueDecision?> DecideAsync(TagQueueKey key, TagQueueState state, CancellationToken token) => throw new NotSupportedException();
        public Task<TagQueueDecision?> UndoAsync(TagQueueDecision decision, CancellationToken token) => throw new NotSupportedException();
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------------

    private static int CountOf(string text, string needle) => (text.Length - text.Replace(needle, "", StringComparison.Ordinal).Length) / needle.Length;

    private static string Source(string relative) => File.ReadAllText(Root(relative));

    private static string Root(string path, [CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../..", path));
}
