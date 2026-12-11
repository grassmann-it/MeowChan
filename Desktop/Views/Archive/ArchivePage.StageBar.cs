using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Input;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

// r93: the shared stage bar under the reader's media sidebar (Posts and Saved media), the same bar as in Downloads and on the Media page.
// ‹ › and the position step through the focused post's files and on to the neighbouring post with media (Posts), or through the shown
// files (Saved media). "…" opens the same media menu as a right click on the picture.
public partial class ArchivePage
{
    // How far ‹ › look for the next post with media; a reader with longer runs of text-only posts steps there with ↑/↓.
    private const int StageNeighbourScan = 400;

    private MediaStageBar? SidebarStageBar => _mediaSidebar?.StageBar;

    private bool OpenSidebarStageMenu(Control origin)
    {
        if (_mediaSidebar is not { } sidebar || _ended || !_mediaSidebarShown) return false;
        ContextRequestedEventArgs request = new() { RoutedEvent = ContextRequestedEvent };
        sidebar.FrameArea.RaiseEvent(request);
        return request.Handled;
    }

    /// <summary>‹ ›: the next file of the post, at its ends the neighbouring post with media; in Saved media the next shown file.</summary>
    internal void StepMediaSidebarStage(int delta)
    {
        if (_ended || !_mediaSidebarShown || IsReaderDialogOpen || delta == 0) return;
        if (ArchiveMediaTab.IsSelected)
        {
            StepSavedMediaStage(delta);
            return;
        }
        ArchivePostRow? post = ArchivePosts.SelectedItem as ArchivePostRow;
        if (post is { ShowsMedia: true, IsStub: false } && CanStepMediaSidebar(delta))
        {
            StepMediaSidebar(delta);
            return;
        }
        if (NeighbourMediaPost(delta) is not { } neighbour) return;
        _sidebarPendingAttachment = (neighbour, delta > 0 ? 0 : Math.Max(0, neighbour.Attachments.Count - 1));
        ArchivePosts.SelectedItem = neighbour;
        ArchivePosts.ScrollIntoView(neighbour);
    }

    private void StepSavedMediaStage(int delta)
    {
        IReadOnlyList<ArchiveAssetRow> shown = _shownMedia;
        if (shown.Count == 0) return;
        int index = SelectedMediaRow() is { } row ? IndexOfShownMedia(row) : -1;
        int target = Math.Clamp(index < 0 ? 0 : index + Math.Sign(delta), 0, shown.Count - 1);
        if (target == index) return;
        ArchiveAssetRow next = shown[target];
        SetMediaSelection(new[] { next });
        _mediaLead = next;
        if (_mediaTiles) ArchiveMediaTiles.ScrollIntoView(next);
        else ArchiveMediaGrid.ScrollIntoView(next, ArchiveMediaGrid.CurrentColumn);
        FollowSavedMediaSelection();
    }

    private int IndexOfShownMedia(ArchiveAssetRow row)
    {
        IReadOnlyList<ArchiveAssetRow> shown = _shownMedia;
        for (int i = 0; i < shown.Count; i++) if (ReferenceEquals(shown[i], row)) return i;
        return -1;
    }

    /// <summary>The nearest post in reading order with shown media before (delta &lt; 0) or after the focused post.</summary>
    private ArchivePostRow? NeighbourMediaPost(int delta)
    {
        // The projection answers "has files" without building rows; only a candidate is materialized (and checked for hidden media).
        if (ArchivePosts.ItemsSource is not ReaderPostRows rows || Projection is not { } projection) return null;
        int start = ArchivePosts.SelectedIndex;
        if (start < 0 || rows.Count == 0) return null;
        int step = Math.Sign(delta);
        for (int i = start + step, seen = 0; i >= 0 && i < rows.Count && i < projection.Count && seen < StageNeighbourScan; i += step, seen++)
        {
            ReaderPostEntry entry = projection[i];
            if (entry.Verdict.Visibility != ReaderPostVisibility.Shown || entry.Post.Attachments is not { Count: > 0 }) continue;
            if (rows[i] is { ShowsMedia: true, IsStub: false } candidate) return candidate;
        }
        return null;
    }

    /// <summary>Puts the shown position into the stage bar ("2 / 3" of the post's files, or of the shown saved files).</summary>
    private void PresentSidebarStagePosition()
    {
        if (SidebarStageBar is not { } bar || _mediaSidebar is not { } sidebar) return;
        bool showOrigin = !_obscuredByGallery && _mediaSidebarShown && sidebar.IsLocalPictureExposed && !sidebar.IsShowingStalePicture;
        ArchivedThreadView? originThread = showOrigin && (ArchiveMediaTab.IsSelected ? SavedMediaSidebarRow != null
            : _displayedSidebarMedium is { } medium && IsSelectedSidebarMedium(medium)) ? _thread : null;
        sidebar.SetStageHeaderCommands(showOnlyThread: originThread != null && ShowThreadInMediaRequested != null
            ? () =>
            {
                if (!_ended && !_obscuredByGallery && _mediaSidebarShown && ReferenceEquals(originThread, _thread)
                    && sidebar.IsLocalPictureExposed && !sidebar.IsShowingStalePicture)
                    ShowThreadInMediaRequested(originThread.Summary.Id, ReaderTitleOf(originThread));
            } : null);
        if (ArchiveMediaTab.IsSelected)
        {
            sidebar.DescribeMediaHeader(showOrigin && SavedMediaSidebarRow != null && _thread is { } savedThread
                ? ThreadTitlePresentation.WithBoard(savedThread.Summary.Id, ReaderTitleOf(savedThread)) : null);
            int index = showOrigin && SavedMediaSidebarRow is { } row ? IndexOfShownMedia(row) + 1 : 0;
            int count = _shownMedia.Count;
            bar.SetPosition(index, count, index > 0 ? Texts.T("reader.sidebar.position", index, count) : null);
            return;
        }
        ArchivePostRow? selectedPost = ArchivePosts.SelectedItem as ArchivePostRow;
        // The post number is already available in the media facts.
        sidebar.DescribeMediaHeader(!showOrigin || selectedPost == null ? null : _thread is { } thread
            ? ThreadTitlePresentation.WithBoard(thread.Summary.Id, ReaderTitleOf(thread)) : selectedPost.NumberLabel);
        if (showOrigin && selectedPost is { ShowsMedia: true, IsStub: false } post && _displayedSidebarMedium is { } shown
            && ReferenceEquals(shown.Post, post))
        {
            int index = _sidebarIndex + 1, count = post.Attachments.Count;
            bar.SetPosition(index, count, Texts.T("reader.sidebar.position", index, count));
        }
        else bar.SetPosition(0, 0, null);
        bool selected = ArchivePosts.SelectedItem is ArchivePostRow;
        bar.Previous.IsEnabled = selected && (CanStepMediaSidebar(-1) || NeighbourMediaPost(-1) != null);
        bar.Next.IsEnabled = selected && (CanStepMediaSidebar(1) || NeighbourMediaPost(1) != null);
    }

    // Plain ← → with the focus on the picture itself or on the bar's buttons (never in the video's timeline, a field or a list).
    private int? IsStageStepKey(KeyEventArgs e, Avalonia.Visual source)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right)
            || _mediaSidebar is not { } sidebar) return null;
        bool onStage = ReferenceEquals(source, sidebar) || ReferenceEquals(source, sidebar.Frame)
            || SidebarStageBar is { } bar && source is Button button && ReferenceEquals(button.Parent, bar);
        return onStage ? (e.Key == Key.Left ? -1 : 1) : null;
    }
}
