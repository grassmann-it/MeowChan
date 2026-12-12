using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Diagnostics;
using MeowChan.Gallery;

namespace MeowChan;

// Space and Enter on the selected post's medium (ReaderMediaActivation): the page gathers the facts of the post's media, the pure resolver picks the medium and what happens to it.
public partial class ArchivePage
{
    internal const string ActivateMediumCommandId = "reader.media.activate";

    internal static bool IsMediumGalleryKey(KeyEventArgs e) => !e.Handled && !ShortcutService.IsCapturing
        && ShortcutService.Current.Matches(e, "gallery.open");

    // An explicit gallery request on a medium is not the toolbar's whole-thread request.
    private bool TryOpenFocusedReaderMedium(KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.IsCapturing || _ended || _busy || !_available || _obscuredByGallery
            || IsReaderDialogOpen || OpenGallery == null || e.Source is not Control source
            || !CommandRouter.IsRoutingContextActive(ArchivePosts, source)) return false;
        ArchiveAttachmentView? view = source.GetSelfAndVisualAncestors().OfType<ArchiveAttachmentView>().FirstOrDefault();
        if (view?.DataContext is not ArchiveAttachmentRow row || row.OpenPreview == null
            || !source.GetVisualAncestors().Contains(ArchivePosts)) return false;
        // The preview is implemented as a Button but represents the medium.
        // Only that activator opts in, never a star, tag editor or transport button.
        bool previewGalleryKey = IsMediumGalleryKey(e)
            && (ReferenceEquals(source, view) || source.GetSelfAndVisualAncestors().Contains(view.PreviewButton));
        if (!previewGalleryKey && !CommandBindings.Matches(e, "gallery.open")) return false;
        // Unmodified Enter belongs to Avalonia's Button; MediumButton changes the
        // action during its native Click rather than manufacturing a second one.
        if (previewGalleryKey && e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None
            && source.GetSelfAndVisualAncestors().Contains(view.PreviewButton)) return false;
        e.Handled = true;
        if (previewGalleryKey) view.ActivateGalleryByKey();
        else row.OpenPreview(); // Same exact association and guarded manifest wait.
        return true;
    }

    /// <summary>The facts of the selected post's media for the keys (rows in position order, with their realized views).</summary>
    private sealed record PostMediaSnapshot(List<ArchiveAttachmentRow> Rows, List<ReaderPostMedium> Media, ArchiveAttachmentView?[] Views,
        int? SidebarIndex, bool SidebarLive, bool SidebarPlaying, int? FocusedIndex)
    {
        internal ReaderMediumChoice? Choose() => ReaderMediaActivation.Choose(Media, SidebarIndex, SidebarLive, SidebarPlaying, FocusedIndex);
    }

    private PostMediaSnapshot? SnapshotPostMedia(ArchivePostRow post, Control? source, bool videosOnly,
        IReadOnlySet<ArchiveAttachmentRow>? availableRows = null)
    {
        if (!post.ShowsMedia || post.Attachments.Count == 0 || _thread == null) return null;
        ReaderInlineVideoOptions options = _inlineVideo.Options;
        List<ArchiveAttachmentRow> rows = post.Attachments.OrderBy(row => row.Attachment.Position).ToList();
        ArchiveAttachmentView?[] views = new ArchiveAttachmentView?[rows.Count];
        if (ArchivePosts.ContainerFromItem(post) is Control container)
            foreach (ArchiveAttachmentView view in container.GetVisualDescendants().OfType<ArchiveAttachmentView>())
            {
                int found = rows.FindIndex(row => ReferenceEquals(row, view.DataContext));
                if (found >= 0) views[found] = view;
            }
        // A metadata match is enough to admit a key. The worker checks the actual file before playback or gallery handoff.
        Task<IReadOnlyList<ArchiveAssetRow>> ready = _mediaReady.Task;
        IReadOnlyList<ArchiveAssetRow>? assets = ready.IsCompletedSuccessfully ? ready.Result : null;
        ResourceId resource = _thread.Summary.Id;
        List<ReaderPostMedium> media = new(rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            ArchiveAttachmentRow row = rows[i];
            bool available = availableRows?.Contains(row) ?? (!row.Attachment.IsDeleted
                && (assets == null || FindMatchingAsset(resource, post.Id, row.Attachment, assets) != null));
            bool video = ReaderInlineVideoRules.IsVideo(row.Attachment.OriginalFileName ?? row.Attachment.MediaId);
            if (videosOnly) available &= ReaderInlineVideoRules.CanOffer(options, row);
            ReaderInlineVideoSlot? slot = views[i]?.InlineVideo;
            media.Add(new(video, available, slot is { IsLive: true }, slot?.IsPlaying == true));
        }
        int? sidebarIndex = null;
        if (_mediaSidebarShown && CurrentSidebarAttachment() is { } shown && rows.FindIndex(row => ReferenceEquals(row, shown)) is var at && at >= 0) sidebarIndex = at;
        int? focused = null;
        if (source != null)
            foreach (ArchiveAttachmentView view in source.GetSelfAndVisualAncestors().OfType<ArchiveAttachmentView>())
                if (rows.FindIndex(row => ReferenceEquals(row, view.DataContext)) is var index && index >= 0) { focused = index; break; }
        bool sidebarLive = _sidebarVideo is { IsOffered: true, IsLive: true };
        return new(rows, media, views, sidebarIndex, sidebarLive, sidebarLive && _sidebarVideo!.IsPlaying, focused);
    }

    private static HashSet<ArchiveAttachmentRow> CheckPostMediaAvailability(ResourceId resource, ArchivePostRow post,
        IReadOnlyList<ArchiveAssetRow> assets, CancellationToken token)
    {
        using var measurement = PerformanceDiagnostics.Measure("archive.reader.media-availability");
        HashSet<ArchiveAttachmentRow> available = new(ReferenceEqualityComparer.Instance);
        foreach (ArchiveAttachmentRow row in post.Attachments)
        {
            token.ThrowIfCancellationRequested();
            if (!row.Attachment.IsDeleted && FindMatchingAsset(resource, post.Id, row.Attachment, assets) is { } asset
                && File.Exists(asset.Asset.Path)) available.Add(row);
        }
        return available;
    }

    /// <summary>Whether a saved reader or shell binding (not a video key, not the medium command itself) has this gesture: it wins over Space and Enter on a medium.</summary>
    private static bool ClaimedByOtherReaderCommand(KeyEventArgs e) => ClaimedByOtherReaderCommand(e, ShortcutService.Current);

    internal static bool ClaimedByOtherReaderCommand(KeyEventArgs e, EffectiveShortcutBindings bindings)
    {
        return bindings.Gestures.Keys.Any(id => id != ActivateMediumCommandId && !(id == "gallery.open" && e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
            && bindings.Matches(e, id) && !ReaderVideoKeys.IsVideoCommand(id)
            && EffectiveShortcutBindings.ExecutionContexts(id).Any(context => context is "reader" or "shell"));
    }

    private bool TryActivatePostMedium(KeyEventArgs e, ArchivePostRow post, Control source, bool largeReaderOnly)
    {
        // A held key repeats: nothing happens until it is released (or while the gallery opens), so Space never flickers play and pause.
        if (ReaderMediaActivation.IsRepeat(_readerMediaHeldKeys, e.Key, _readerMediaActivationCancellation != null))
        {
            _readerMediaHeldKeys.Add(e.Key);
            e.Handled = true;
            return true;
        }
        PostMediaSnapshot? snapshot = SnapshotPostMedia(post, source, videosOnly: false);
        if (snapshot?.Choose() is not { } choice) return false;
        bool gallery = e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && OpenGallery != null;
        if (!gallery && PostMediumOutcome(snapshot, choice) == ReaderMediumOutcome.None) return false;
        _readerMediaHeldKeys.Add(e.Key);
        e.Handled = true;
        ReaderMediaActivationTask = StartPostMediumActivation(source, post, snapshot, choice, gallery, largeReaderOnly);
        return true;
    }

    private Task StartPostMediumActivation(Control source, ArchivePostRow post, PostMediaSnapshot snapshot,
        ReaderMediumChoice choice, bool gallery, bool largeReaderOnly)
    {
        // An exact request needs only its own file check.
        if (gallery && snapshot.Rows.Count == 1)
            return StartReaderMediumGalleryOpen(source, post, snapshot.Rows[choice.Index], largeReaderOnly);
        return StartReaderPostMediaAction(source, post, gallery, largeReaderOnly);
    }

    private ReaderMediumOutcome PostMediumOutcome(PostMediaSnapshot snapshot, ReaderMediumChoice choice)
    {
        ArchiveAttachmentRow row = snapshot.Rows[choice.Index];
        ArchiveAttachmentView? view = snapshot.Views[choice.Index];
        ReaderInlineVideoOptions options = _inlineVideo.Options;
        return ReaderMediaActivation.Decide(choice, snapshot.Media[choice.Index], options, _mediaSidebarShown,
            snapshot.SidebarIndex == choice.Index, ReaderInlineVideoRules.CanOfferInPost(options, row) && view != null,
            ReaderInlineVideoRules.CanExpand(options, row) && view != null, OpenGallery != null);
    }

    // Returns false when the outcome needs a gallery handoff.
    private bool ApplyPostMediumOutcome(PostMediaSnapshot snapshot, ReaderMediumChoice choice)
    {
        ArchiveAttachmentRow row = snapshot.Rows[choice.Index];
        ArchiveAttachmentView? view = snapshot.Views[choice.Index];
        switch (PostMediumOutcome(snapshot, choice))
        {
            case ReaderMediumOutcome.ToggleInSidebar:
                _ = _sidebarVideo?.ToggleAsync();
                break;
            case ReaderMediumOutcome.ToggleInPost:
                view?.ToggleInlineVideoByKey();
                break;
            case ReaderMediumOutcome.PlayInPost:
                view?.ActivateMedium();
                break;
            case ReaderMediumOutcome.ExpandInPost:
                view?.SetExpanded(!view.IsExpanded); // also ends the hover enlargement
                break;
            case ReaderMediumOutcome.ShowInSidebar:
                // The focus stays on the posts: a key never moves it into the sidebar's bar.
                if (snapshot.SidebarIndex == choice.Index && _sidebarVideo is { IsOffered: true } shown) _ = shown.PlayAsync();
                else return ShowTileInMediaSidebar(row);
                break;
            default:
                return false;
        }
        return true;
    }

    private Task StartReaderPostMediaAction(Control origin, ArchivePostRow post, bool gallery, bool largeReaderOnly,
        ReaderVideoAction videoAction = ReaderVideoAction.None)
    {
        if (_thread == null || _readerMediaActivationCancellation != null) return Task.CompletedTask;
        CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _readerMediaActivationCancellation = cancellation;
        return ActivateReaderMediaAsync(origin, post, _thread.Summary.Id, _mediaReady.Task, cancellation,
            largeReaderOnly: largeReaderOnly, choosePostMedium: true, forceGallery: gallery, videoAction: videoAction);
    }

    // The gallery at exactly this medium, with the post's own control as the origin (closing the gallery returns the focus there), once the local manifest is known.
    // It runs under the same guard as the fixed Space path (ActivateReaderMediaAsync): its own cancellation (focus change, window deactivation, leaving the
    // reader cancel it; while it runs a repeat or another key does nothing) and a recheck of the whole reader state after every await. Carry the admission
    // policy through those checks; an already consumed request that cannot act reports its refusal through the archive's status feedback.
    private Task StartReaderMediumGalleryOpen(Control origin, ArchivePostRow post, ArchiveAttachmentRow row, bool largeReaderOnly)
    {
        if (_thread == null || _readerMediaActivationCancellation != null)
        {
            if (!_ended) ShowReadingPositionMessage(Texts.T("reader.media.activation.contextChanged"));
            return Task.CompletedTask;
        }
        CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _readerMediaActivationCancellation = cancellation;
        return ActivateReaderMediaAsync(origin, post, _thread.Summary.Id, _mediaReady.Task, cancellation, row, largeReaderOnly);
    }

    /// <summary>The gallery entry of exactly this attachment of the post (not another medium of it); null when its saved file is not there.</summary>
    internal static ReaderMediaTarget? FindReaderMediumTarget(ResourceId resource, ArchivePostRow post, ArchiveAttachmentRow row,
        IReadOnlyList<ArchiveAssetRow> assets, Func<ArchiveAssetRow, bool>? isAvailable = null)
    {
        ArgumentNullException.ThrowIfNull(post);
        ArgumentNullException.ThrowIfNull(row);
        ArchiveAssetRow? match = FindMatchingAsset(resource, post.Id, row.Attachment, assets);
        if (match == null || isAvailable?.Invoke(match) == false) return null;
        return new(match, new GalleryEntryKey(new GalleryAssetKey(resource, match.Manifest.Directory, match.Asset.AssetId), post.Id, row.Attachment.Position));
    }
}
