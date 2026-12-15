using System;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

internal sealed partial class GalleryViewer
{
    private const string RepeatInViewId = "gallery.view.repeat";
    private const string PauseOnFocusLossInViewId = "gallery.view.pause-on-focus-loss";
    private const string PictureOnlyInViewId = "gallery.view.picture-only";

    private static string PlaybackModeId(GalleryPlaybackMode mode) => "gallery.view.mode." + mode;
    private static string SlideshowOrderId(GallerySlideshowOrder order) => "gallery.view.order." + order;
    private static string VideoRuleId(SlideshowVideoRule rule) => "gallery.view.video-rule." + rule;

    private ViewFlyoutModel ReadGalleryView()
    {
        LayoutMenuModel layout = LayoutMenuNow();
        GalleryPlaybackPreferences prefs = _playbackPreferences;
        LayoutMenuRow Row(string id) => layout.Find(id)!;
        bool playbackChanged = prefs.Mode != GalleryPlaybackMode.Manual || prefs.Order != GallerySlideshowOrder.View
            || prefs.VideoRule != SlideshowVideoRule.PlayOnce || prefs.VideoRepeat || prefs.PictureOnly || prefs.PauseOnFocusLoss;
        ViewRow Toggle(string id, string label, bool active, string help) =>
            ViewRow.Switch(new(LayoutMenuRowKind.Toggle, id, Texts.T(label)) { Checked = active, Description = Texts.T(help) });
        LayoutMenuRow Choice(string id, string label, bool active, string? help = null) =>
            new(LayoutMenuRowKind.Choice, id, Texts.T(label)) { Checked = active, Description = help == null ? null : Texts.T(help) };

        return new(
        [
            new("view.show",
            [
                ViewRow.Switch(Row(GalleryLayoutMenu.FilmstripId)),
                ViewRow.Switch(Row(GalleryLayoutMenu.ToolsId)),
                ViewRow.Switch(Row(GalleryLayoutMenu.InfoId)),
                ViewRow.Switch(Row(GalleryLayoutMenu.HintsId))
            ]),
            new("view.arrange",
            [
                new(Texts.T("gallery.layout.filmstrip"), ViewRowKind.Segment,
                [
                    Row(GalleryLayoutMenu.FilmstripTopId) with { IconKey = "panel-top" },
                    Row(GalleryLayoutMenu.FilmstripBottomId) with { IconKey = "panel-bottom" }
                ])
            ]),
            new("view.playback",
            [
                new(Texts.T("viewer.playback.menu.mode"), ViewRowKind.Segment,
                [
                    Choice(PlaybackModeId(GalleryPlaybackMode.Manual), "viewer.playback.manual", prefs.Mode == GalleryPlaybackMode.Manual),
                    Choice(PlaybackModeId(GalleryPlaybackMode.Slideshow), "viewer.playback.slideshow", prefs.Mode == GalleryPlaybackMode.Slideshow,
                        "viewer.playback.modeHelp")
                ]),
                new(Texts.T("viewer.playback.order"), ViewRowKind.Segment,
                [
                    Choice(SlideshowOrderId(GallerySlideshowOrder.View), "view.inOrder", prefs.Order == GallerySlideshowOrder.View),
                    Choice(SlideshowOrderId(GallerySlideshowOrder.Reverse), "viewer.playback.order.reverse", prefs.Order == GallerySlideshowOrder.Reverse),
                    Choice(SlideshowOrderId(GallerySlideshowOrder.Shuffle), "viewer.playback.order.shuffle", prefs.Order == GallerySlideshowOrder.Shuffle,
                        "viewer.playback.orderHelp")
                ], Stacked: true),
                new(Texts.T("viewer.playback.videoRule"), ViewRowKind.Segment,
                [
                    Choice(VideoRuleId(SlideshowVideoRule.PlayOnce), "view.once", prefs.VideoRule == SlideshowVideoRule.PlayOnce),
                    Choice(VideoRuleId(SlideshowVideoRule.LoopAtLeastSeconds), "view.minimumTime", prefs.VideoRule == SlideshowVideoRule.LoopAtLeastSeconds,
                        "viewer.playback.videoRule.atLeast"),
                    Choice(VideoRuleId(SlideshowVideoRule.RepeatTimes), "viewer.playback.videoRepeats", prefs.VideoRule == SlideshowVideoRule.RepeatTimes,
                        "viewer.playback.videoRule.repeat")
                ], Stacked: true, Note: Motion.MotionPolicy.Reduced && prefs.Mode == GalleryPlaybackMode.Slideshow
                    && prefs.VideoRule != SlideshowVideoRule.PlayOnce ? Texts.T("viewer.playback.reducedMotion") : null),
                Toggle(RepeatInViewId, "viewer.playback.repeat", prefs.VideoRepeat, "viewer.playback.repeatHelp"),
                Toggle(PictureOnlyInViewId, "viewer.playback.pictureOnly", prefs.PictureOnly, "viewer.playback.pictureOnlyHelp"),
                Toggle(PauseOnFocusLossInViewId, "viewer.playback.pauseOnFocusLoss", prefs.PauseOnFocusLoss, "viewer.playback.pauseOnFocusLossHelp")
            ])
        ], playbackChanged ? Row(GalleryLayoutMenu.ResetId) with { DisabledReason = null } : Row(GalleryLayoutMenu.ResetId));
    }

    private void ApplyGalleryView(LayoutMenuRow row)
    {
        if (_terminalRetirement || !row.Enabled) return;
        GalleryPlaybackPreferences prefs = _playbackPreferences;
        if (row.Id == GalleryLayoutMenu.ResetId)
        {
            ApplyLayoutRow(row);
            ChangePlaybackPreferences(prefs with
            {
                Mode = GalleryPlaybackMode.Manual, Order = GallerySlideshowOrder.View, VideoRule = SlideshowVideoRule.PlayOnce,
                VideoRepeat = false, PictureOnly = false, PauseOnFocusLoss = false
            });
        }
        else if (row.Id == RepeatInViewId) OnVideoLoopChanged(!prefs.VideoRepeat);
        else if (TryReadPlaybackChoice(row.Id, "gallery.view.mode.", out GalleryPlaybackMode mode))
            ChangePlaybackPreferences(prefs with { Mode = mode });
        else if (TryReadPlaybackChoice(row.Id, "gallery.view.order.", out GallerySlideshowOrder order))
            ChangePlaybackPreferences(prefs with { Order = order });
        else if (TryReadPlaybackChoice(row.Id, "gallery.view.video-rule.", out SlideshowVideoRule rule))
            ChangePlaybackPreferences(prefs with { VideoRule = rule });
        else if (row.Id == PauseOnFocusLossInViewId)
            ChangePlaybackPreferences(prefs with { PauseOnFocusLoss = !prefs.PauseOnFocusLoss });
        else if (row.Id == PictureOnlyInViewId)
            ChangePlaybackPreferences(prefs with { PictureOnly = !prefs.PictureOnly });
        else ApplyLayoutRow(row);
    }

    private static bool TryReadPlaybackChoice<T>(string id, string prefix, out T value) where T : struct, Enum
    {
        value = default;
        return id.StartsWith(prefix, StringComparison.Ordinal) && Enum.TryParse(id.AsSpan(prefix.Length), out value);
    }
}
