using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan;

public partial class MainWindow
{
    private const int InspectorOpeningThumbnailSize = 64;
    private const int InspectorExpandedTextMaxHeight = 144;
    private const int InspectorPostMediaRetryDelayMs = 1000;
    private const int InspectorPostMediaRefreshCooldownMs = 5000;
    private readonly record struct InspectorPostStamp(InspectorCaptureStamp Capture, CompiledPostFilters Filters,
        int Limit, ReaderDateStyle DateStyle, ReaderSpoilerMode Spoilers, string Language, bool MediaOnly);
    // Thread holds every post when Complete; otherwise only the opening and latest posts the projection shows (P-056).
    private sealed record InspectorPostRead(InspectorPostStamp Stamp, ArchivedThreadView Thread, bool Complete,
        InspectorPostProjection Projection, ReaderPostVerdict[]? Verdicts);

    private sealed record InspectorPostThumbnails(GalleryEntry? Opening, IReadOnlyDictionary<string, IReadOnlyList<GalleryEntry>> Recent,
        bool Complete);

    // BD-04: the post read runs while the dock is open for a selected thread, whichever tab shows (the opening post's short form in the
    // details panel and the Media tab's count come from the same read); only the list itself belongs to the Posts tab.
    private bool _inspectorPostsWanted;
    private InspectorThreadStamp? _inspectorPostMediaStamp;
    private InspectorThreadStamp? _inspectorRequestedPostMedia;
    private (InspectorThreadStamp Stamp, long RetryAfter)? _inspectorPostMediaRetry;
    private CancellationTokenSource? _inspectorPostMediaRead;
    private GalleryEntryKey? _inspectorOpeningMediaEntry;

    private InspectorPostStamp? _inspectorPostStamp;
    private InspectorPostRead? _inspectorPostResult;
    private CancellationTokenSource? _inspectorPostRead;
    private CancellationTokenSource? _inspectorOpeningGalleryRequest;
    private string? _inspectorPostNoticeKey;

    private void InitializeInspectorPosts(ThumbnailDecodeGate gate)
    {
        InspectorOpeningMedia.UseDecodeGate(gate);
        InspectorOpeningMedia.SetTileSize(InspectorOpeningThumbnailSize);
        InspectorOpeningMedia.Width = InspectorOpeningMedia.Height = InspectorOpeningThumbnailSize + 4;
        InspectorOpeningMedia.OpenRequested += OpenInspectorOpeningMedia;
        InspectorPostCount.Minimum = Config.InspectorPostLimitMinimum;
        InspectorPostCount.Maximum = Config.InspectorPostLimitMaximum;
        ReaderBodyTextBlock.SetFoldThresholdLines(InspectorPostText, ReaderDisplayLimits.FoldLinesMinimum);
        InspectorPostText.QuoteInvoked += OnInspectorQuoteInvoked;
        InspectorPostText.LinkInvoked += OnInspectorLinkInvoked;
        InspectorPostScroll.KeyDown += OnInspectorPostScrollKeyDown;
        InspectorRecentList.UseDecodeGate(gate);
        InspectorRecentList.OpenRequested += (post, origin) =>
            OpenActions.Start(() => OpenInspectorPostAsync(post.Id, origin), "inspector.read-post");
        // MR-04: an image of an opened reply opens the thread's gallery at exactly this image, like the opening post's image does.
        InspectorRecentList.MediaOpenRequested += (entry, origin) =>
            OpenActions.Start(() => OpenInspectorGalleryAsync(entry, origin), "inspector.post-gallery");
        // MR-04: Tab leaves the post list toward the tabs of the panel, never toward the button below the list.
        InspectorRecentList.TabOut = FocusInspectorPreviewTabs;
        InspectorRecentList.QuoteInvoked += (e, origin) => OnInspectorReplyQuoteInvoked(e, origin, inline: true);
        // MR-05: a quote opens its post inside the opened reply, the pointer on it shows a preview, "Replies" lists who answers.
        // One level only: a quote inside the compact post, like a foreign thread's, is the reader's.
        InspectorRecentList.NestedQuoteInvoked += (e, origin) => OnInspectorReplyQuoteInvoked(e, origin, inline: false);
        InspectorRecentList.NestedRequested += (host, target, origin) =>
            OpenActions.Start(() => ShowInspectorNestedAsync(host, target, origin), "inspector.nested-post");
        InspectorRecentList.NestedReaderRequested += (post, origin) =>
            OpenActions.Start(() => OpenInspectorPostAsync(post, origin), "inspector.read-nested");
        InspectorRecentList.PostOpened += post => OpenActions.Start(() => LoadInspectorRepliesAsync(post), "inspector.replies");
        InspectorRecentList.QuoteHovered += OnInspectorQuoteHovered;
        InspectorRecentList.LinkInvoked += OnInspectorReplyLinkInvoked;
    }

    private void LocalizeInspectorPosts()
    {
        AutomationProperties.SetName(InspectorRecentList, Texts.T("detail.recentPosts"));
        AutomationProperties.SetName(InspectorOpeningMedia, Texts.T("detail.openingMedia"));
        InspectorOpeningMedia.RefreshTileNames();
        SetInspectorPostNotice(_inspectorPostNoticeKey);
    }

    private bool InspectorHidesMedia => _archivePage?.ReaderView.HideMedia == true;
    private bool InspectorMediaOnly => _archivePage?.ReaderView.MediaOnly == true;

    private void RefreshInspectorPosts(InspectorThreadStamp media, CompiledPostFilters filters)
    {
        _inspectorRequestedPostMedia = media;
        InspectorPostStamp stamp = new(media.Content, filters, _config.InspectorPostLimit,
            ReaderSettingsPreferences.DateStyle(_config), ReaderSettingsPreferences.Spoilers(_config), Texts.Language,
            InspectorMediaOnly);
        if (_inspectorPostStamp == stamp)
        {
            RefreshInspectorPostMedia();
            return;
        }

        CancelInspectorPostRead();
        ClearInspectorPostMedia();
        if (_inspectorPostResult is not { } previous)
            SetInspectorPostNotice("detail.postsLoading");
        else if (previous.Stamp.Filters != stamp.Filters || previous.Stamp.MediaOnly != stamp.MediaOnly
            || previous.Stamp.Spoilers != stamp.Spoilers)
        {
            InspectorOpeningPost.IsVisible = false;
            ResetInspectorPostText();
            InspectorRecentPosts.IsVisible = false;
            InspectorRecentList.SetPosts(null);
            SetInspectorPostNotice("detail.postsLoading");
        }

        _inspectorPostStamp = stamp;
        _inspectorPostRead = new CancellationTokenSource();
        CancellationToken token = _inspectorPostRead.Token;
        long generation = InspectorReads.Select(media);
        OpenActions.Start(() => LoadInspectorPostsAsync(stamp, generation, token), "inspector.posts");
    }

    private async Task LoadInspectorPostsAsync(InspectorPostStamp stamp, long generation, CancellationToken token)
    {
        bool Current() => !token.IsCancellationRequested && CanShowInspectorPreviews() && _inspectorPostsWanted
            && _inspectorPostStamp == stamp && InspectorPostSettingsCurrent(stamp);
        try
        {
            await Task.Delay(InspectorPreviewDebounce, token);
            InspectorPostRead? result = null;
            if (await Task.Run(() => AllowsInspectorThread(stamp.Capture.Thread), token))
            {
                // Filters and "media only" judge every post; otherwise the opening and latest posts are enough.
                bool needsFull = stamp.MediaOnly || stamp.Filters.AppliesTo(stamp.Capture.Thread);
                InspectorPostSource? source = await InspectorReads.ReadPostsAsync(generation, stamp.Limit, needsFull, token);
                if (!InspectorReads.Accept(generation)) { AbandonInspectorPostRead(stamp, token); return; }
                if (source is { } found)
                    result = await Task.Run(() =>
                    {
                        ArchivedThreadView thread = found.Thread;
                        ReaderPostVerdict[]? verdicts = InspectorPostProjection.Classify(thread, stamp.Filters, token, stamp.MediaOnly);
                        InspectorPostProjection projection = InspectorPostProjection.Build(thread, verdicts, stamp.Limit,
                            stamp.DateStyle, stamp.Spoilers, token);
                        return new InspectorPostRead(stamp, thread, found.Complete, projection, verdicts);
                    }, token);
            }
            if (!Current()) return;
            _inspectorPostRead?.Dispose();
            _inspectorPostRead = null;
            ApplyInspectorPosts(result, stamp.Spoilers);
            _inspectorPostResult = result;
            UpdateInspectorOpSummary();
            // MR-05: an opened reply survives a new read; who answers it is read again for that read.
            if (result != null && InspectorRecentList.OpenPostId is { } open)
                OpenActions.Start(() => LoadInspectorRepliesAsync(open), "inspector.replies");
            RefreshInspectorPostMedia();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || generation != InspectorReads.Generation)
        {
            AbandonInspectorPostRead(stamp, token);
        }
        catch (Exception error)
        {
            if (!Current()) return;
            _inspectorPostRead?.Dispose();
            _inspectorPostRead = null;
            Serilog.Log.Warning("Could not read Downloads posts for watch {Watch} ({FailureType}).", stamp.Capture.Watch, error.GetType().Name);
            SetInspectorPostNotice("detail.postsError");
        }
    }

    // A discarded answer of an ended selection state must not leave this read pending: the next refresh reads again.
    private void AbandonInspectorPostRead(InspectorPostStamp stamp, CancellationToken token)
    {
        if (token.IsCancellationRequested || _inspectorPostRead?.Token != token) return;
        CancelInspectorPostRead();
        if (_inspectorPostStamp == stamp) _inspectorPostStamp = null;
    }

    private void RefreshInspectorPostMedia()
    {
        if (InspectorHidesMedia || _inspectorPostResult is not { } result
            || result.Stamp != _inspectorPostStamp || _inspectorRequestedPostMedia is not { } media)
        {
            ClearInspectorPostMedia();
            return;
        }

        InspectorOpeningMedia.SetDecodePaused(false);
        InspectorRecentList.SetDecodePaused(false);
        if (_inspectorPostMediaStamp == media || _inspectorPostMediaRead != null) return;
        if (_inspectorPostMediaRetry is { } retry && retry.Stamp == media && Environment.TickCount64 < retry.RetryAfter) return;
        if (result.Projection.Opening?.Post.Attachments is not { Count: > 0 }
            && !result.Projection.Recent.Any(reply => result.Thread.Posts[result.Thread.FindPostIndex(reply.Id)].Attachments is { Count: > 0 }))
        {
            _inspectorPostMediaStamp = media;
            return;
        }
        _inspectorPostMediaStamp = null;
        _inspectorPostMediaRead = new CancellationTokenSource();
        CancellationToken token = _inspectorPostMediaRead.Token;
        OpenActions.Start(() => LoadInspectorPostMediaAsync(result, media, token), "inspector.post-thumbnails");
    }

    private async Task LoadInspectorPostMediaAsync(InspectorPostRead result, InspectorThreadStamp media, CancellationToken token)
    {
        bool Current() => !token.IsCancellationRequested && CanShowInspectorPreviews() && _inspectorPostsWanted
            && !InspectorHidesMedia && ReferenceEquals(_inspectorPostResult, result)
            && InspectorPostSettingsCurrent(result.Stamp)
            && _inspectorRequestedPostMedia?.Directory == media.Directory;
        try
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (attempt != 0)
                {
                    await Task.Delay(InspectorPostMediaRetryDelayMs, token);
                    if (!Current() || _inspectorRequestedPostMedia != media) return;
                }

                // The manifests of this media state are shared with the media tab and the opening gallery.
                long generation = InspectorReads.Select(media);
                InspectorManifestSet manifests = await InspectorReads.ReadManifestsAsync(generation, media,
                    result.Thread.MediaDirectories, result.Thread.ProfileDirectory, token);
                if (!InspectorReads.Accept(generation) || !Current()) return;
                InspectorPostThumbnails thumbnails = await Task.Run(() => ResolveInspectorPostThumbnails(result, manifests, token), token);
                if (!Current()) return;
                GalleryEntry? opening = thumbnails.Opening;
                if (_inspectorOpeningMediaEntry != opening?.EntryKey)
                {
                    _inspectorOpeningMediaEntry = opening?.EntryKey;
                    if (opening is null) InspectorOpeningMedia.ClearEntries();
                    else InspectorOpeningMedia.SetEntries([opening], 1);
                    InspectorOpeningMedia.IsVisible = opening is not null;
                }
                InspectorRecentList.SetThumbnails(thumbnails.Recent);
                if (thumbnails.Complete)
                {
                    _inspectorPostMediaStamp = media;
                    return;
                }
                if (_inspectorRequestedPostMedia != media) return;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
                Serilog.Log.Debug("Could not read the Downloads post thumbnails ({FailureType}).", error.GetType().Name);
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                _inspectorPostMediaRead?.Dispose();
                _inspectorPostMediaRead = null;
                if (_inspectorRequestedPostMedia == media)
                {
                    // A later workspace refresh can retry the same stamp without turning projection updates into a read loop.
                    if (_inspectorPostMediaStamp != media)
                        _inspectorPostMediaRetry = (media, Environment.TickCount64 + InspectorPostMediaRefreshCooldownMs);
                }
                else if (CanShowInspectorPreviews() && _inspectorPostsWanted)
                    RefreshInspectorPostMedia();
            }
        }
    }

    private static InspectorPostThumbnails ResolveInspectorPostThumbnails(InspectorPostRead result, InspectorManifestSet set,
        CancellationToken token)
    {
        ArchivedThreadView thread = result.Thread;
        List<MediaAssetSnapshot> manifests = set.Manifests.ToList();
        bool unreadableDirectory = set.Failure != null;
        // Resolve only the posts the current reader verdicts admitted to the inspector.
        GalleryEntry? opening = result.Projection.Opening is { } first ? ResolveImages(first.Post, 1).FirstOrDefault() : null;
        // MR-02: an opened reply shows every image it has, so each reply resolves all of them (manifest lookups only; no decoding here).
        Dictionary<string, IReadOnlyList<GalleryEntry>> recent = new(StringComparer.Ordinal);
        foreach (InspectorRecentPost reply in result.Projection.Recent)
        {
            token.ThrowIfCancellationRequested();
            if (ResolveImages(thread.Posts[thread.FindPostIndex(reply.Id)], int.MaxValue) is { Count: > 0 } entries) recent.Add(reply.Id, entries);
        }
        return new(opening, recent, set.Complete);

        List<GalleryEntry> ResolveImages(CapturedPost post, int limit)
        {
            List<GalleryEntry> images = new();
            if (post.Attachments is not { Count: > 0 } attachments) return images;
            foreach (CapturedAttachment attachment in attachments.Where(ThreadMediaPositions.Includes).OrderBy(item => item.Position))
            {
                token.ThrowIfCancellationRequested();
                // A legacy match depends on comparing all roots. An explicit revision has its own receipt.
                if (unreadableDirectory && attachment.AttachmentRevisionKey == null) continue;
                if (MediaAttachmentResolver.ResolveOrPreview(manifests, thread.Summary.Id, post.PostId, attachment) is not { } match) continue;
                GalleryAssetKey key = new(thread.Summary.Id, match.Snapshot.Directory, match.Asset.AssetId);
                GalleryEntry entry = new(key, match.Snapshot, match.Asset, post, attachment, !match.Asset.IsCurrent, false)
                {
                    ThreadUrl = thread.Summary.Url,
                    AttachmentResolution = match
                };
                if (entry.Kind == SavedMediaKind.Image && images.Count < limit) images.Add(entry);
                if (images.Count >= limit) break;
            }
            return images;
        }
    }

    private void ApplyInspectorPosts(InspectorPostRead? result, ReaderSpoilerMode spoilers)
    {
        InspectorOpeningPost? opening = result?.Projection.Opening;
        bool sameOpening = opening is not null && opening.Post.PostId == _inspectorPostResult?.Projection.Opening?.Post.PostId;
        if (!sameOpening) ResetInspectorPostText();
        else if (_inspectorPostResult?.Stamp.Spoilers != spoilers) InspectorPostText.SpoilersRevealed = false;
        Vector openingOffset = InspectorPostScroll.Offset;
        ScrollViewer? recentScroll = InspectorRecentList.Scroll as ScrollViewer;
        Vector recentOffset = recentScroll?.Offset ?? default;
        InspectorOpeningPost.IsVisible = opening != null;
        if (opening != null)
        {
            InspectorPostSubject.Text = opening.Post.Subject;
            InspectorPostSubject.IsVisible = !string.IsNullOrWhiteSpace(opening.Post.Subject);
            InspectorPostMetadata.Text = opening.Metadata;
            ToolTip.SetTip(InspectorPostMetadata, opening.PostedFull);
            InspectorPostScroll.IsVisible = opening.Body.Text.Length > 0;
            ReaderBodyTextBlock.SetSpoilerMode(InspectorPostText, spoilers);
            InspectorPostText.Document = opening.Body;
        }
        InspectorRecentList.SetSpoilerMode(spoilers);
        InspectorRecentList.SetQuoteLines(_config.InspectorQuoteLines);
        InspectorRecentList.SetMediaLimits(_config.InspectorMediaHeightPercent, _config.InspectorMediaStrip);
        InspectorRecentList.SetPosts(result?.Projection.Recent);
        if (result is not null && _inspectorPostResult is not null)
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(_inspectorPostResult, result)) return;
                if (sameOpening) InspectorPostScroll.Offset = openingOffset;
                if (recentScroll is not null) recentScroll.Offset = recentOffset;
            }, DispatcherPriority.Loaded);
        InspectorRecentPosts.IsVisible = result?.Projection.Recent.Count > 0;
        // MR-04: details opened by keyboard land here; the list takes the focus now that it has posts.
        TryFocusInspectorPosts();

        SetInspectorPostNotice(opening == null
            ? InspectorRecentPosts.IsVisible ? "detail.openingPostUnavailable" : "detail.postsEmpty"
            : null);
        InspectorRecentHeading.Text = InspectorRecentPosts.IsVisible ? Texts.T("detail.recentPosts") : string.Empty;
    }

    private void SetInspectorPostNotice(string? key)
    {
        _inspectorPostNoticeKey = key;
        string text = key == null ? string.Empty : Texts.T(key);
        if (InspectorPostNotice.Text == text) return;
        InspectorPostNotice.IsVisible = key != null;
        InspectorPostNotice.Text = text;
    }

    private void CancelInspectorPostRead()
    {
        _inspectorPostRead?.Cancel();
        _inspectorPostRead?.Dispose();
        _inspectorPostRead = null;
    }

    private void PauseInspectorPosts()
    {
        CancelInspectorQuoteHover();
        InspectorOpeningMedia.SetDecodePaused(true);
        InspectorRecentList.SetDecodePaused(true);
        CancelInspectorOpeningGallery();
        _inspectorPostMediaRetry = null;
        if (_inspectorPostMediaRead != null) CancelInspectorPostMediaRead();
        if (_inspectorPostRead == null) return;
        CancelInspectorPostRead();
        _inspectorPostStamp = null;
    }

    private void CancelInspectorPostMediaRead()
    {
        _inspectorPostMediaRead?.Cancel();
        _inspectorPostMediaRead?.Dispose();
        _inspectorPostMediaRead = null;
        _inspectorPostMediaStamp = null;
        _inspectorPostMediaRetry = null;
    }

    private void ClearInspectorPostMedia()
    {
        CancelInspectorOpeningGallery();
        CancelInspectorPostMediaRead();
        InspectorRecentList.SetThumbnails(null);
        InspectorOpeningMedia.IsVisible = false;
        if (_inspectorOpeningMediaEntry is null) return;
        InspectorOpeningMedia.ClearEntries();
        _inspectorOpeningMediaEntry = null;
    }

    private void ResetInspectorPostText()
    {
        InspectorPostText.Document = null;
        InspectorPostText.Expanded = InspectorPostText.SpoilersRevealed = false;
        InspectorPostScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        InspectorPostScroll.MaxHeight = double.PositiveInfinity;
        InspectorPostScroll.Focusable = false;
        InspectorPostScroll.IsTabStop = false;
        InspectorPostScroll.Offset = default;
    }

    private void ClearInspectorPosts()
    {
        PauseInspectorPosts();
        ClearInspectorPostMedia();
        if (_inspectorPostStamp == null && _inspectorPostResult == null && _inspectorPostNoticeKey == null) return;
        _inspectorPostStamp = null;
        _inspectorPostResult = null;
        UpdateInspectorOpSummary();
        _inspectorQuoteGraph = null;
        _inspectorRequestedPostMedia = null;
        InspectorOpeningPost.IsVisible = false;
        ResetInspectorPostText();
        InspectorRecentPosts.IsVisible = false;
        InspectorRecentHeading.Text = string.Empty;
        InspectorRecentList.SetPosts(null);
        (InspectorRecentList.Scroll as ScrollViewer)?.ScrollToHome();
        SetInspectorPostNotice(null);
    }

    private void OnInspectorPostMoreClick(object? sender, RoutedEventArgs e)
    {
        InspectorPostText.Expanded = !InspectorPostText.Expanded;
        InspectorPostScroll.VerticalScrollBarVisibility = InspectorPostText.Expanded ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        InspectorPostScroll.MaxHeight = InspectorPostText.Expanded ? InspectorExpandedTextMaxHeight : double.PositiveInfinity;
        InspectorPostScroll.Focusable = InspectorPostScroll.IsTabStop = InspectorPostText.Expanded;
        if (!InspectorPostText.Expanded) InspectorPostScroll.Offset = default;
    }

    private void OnInspectorPostScrollKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || !InspectorPostText.Expanded) return;
        switch (e.Key)
        {
            case Key.Up: InspectorPostScroll.LineUp(); e.Handled = true; break;
            case Key.Down: InspectorPostScroll.LineDown(); e.Handled = true; break;
            case Key.PageUp: InspectorPostScroll.PageUp(); e.Handled = true; break;
            case Key.PageDown: InspectorPostScroll.PageDown(); e.Handled = true; break;
            case Key.Home: InspectorPostScroll.ScrollToHome(); e.Handled = true; break;
            case Key.End: InspectorPostScroll.ScrollToEnd(); e.Handled = true; break;
        }
    }

    private bool CanActivateInspectorPost(InspectorPostStamp stamp) => _inspectorPostsWanted
        && _inspectorPostStamp == stamp && _inspectorPostResult?.Stamp == stamp && InspectorPostSettingsCurrent(stamp)
        && _inspectorRequestedPostMedia is { } media && CanActivateInspectorThread(media);

    private bool InspectorPostSettingsCurrent(InspectorPostStamp stamp) =>
        ReferenceEquals(stamp.Filters, InspectorPostFilters) && stamp.MediaOnly == InspectorMediaOnly;

    private async Task<bool> OpenInspectorPostAsync(string post, Control origin)
    {
        if (_inspectorPostStamp is not { } stamp || !CanActivateInspectorPost(stamp)
            || _inspectorPostResult is not { } result) return false;
        // A point projection holds only the shown posts: the reader (and a quote to any post) needs the complete thread.
        ArchivedThreadView? thread = result.Complete ? result.Thread : await ReadInspectorCompleteThreadAsync(CancellationToken.None);
        if (thread == null || !ReferenceEquals(_inspectorPostResult, result) || !CanActivateInspectorPost(stamp)
            || CaptureDownloadMenu(false) is not { } target
            || !InspectorPostProjection.IsShown(result.Complete ? result.Verdicts : null, thread.FindPostIndex(post))) return false;
        return await ArchivePage.OpenReaderAtPostAsync(thread, post, () =>
        {
            OpenLargeReader(origin, target.Scope);
            return _largeReaderOpen;
        }, () => InspectorPostSettingsCurrent(stamp));
    }

    private void OnInspectorQuoteInvoked(object? sender, ReaderQuoteInvokedEventArgs e)
    {
        e.Handled = true;
        if (e.Quote.IsDead || e.Quote.Quote.Target is not { } target
            || _inspectorPostResult?.Projection.Opening is not { } opening) return;
        if (target.Thread == e.Quote.Quote.Origin.Thread)
            OpenActions.Start(() => OpenInspectorPostAsync(target.PostId, InspectorPostText), "inspector.read-quote");
        else
            OpenActions.Start(async () =>
            {
                if (await OpenInspectorPostAsync(opening.Post.PostId, InspectorPostText))
                    await ArchivePage.NavigateQuoteAsync(e.Quote, reveal: false);
            }, "inspector.read-quote");
    }

    // MR-02: a quote or link in an opened reply leads to the reader at that reply, like the opening post's own.
    private void OnInspectorReplyQuoteInvoked(ReaderQuoteInvokedEventArgs e, ListBoxItem origin, bool inline)
    {
        e.Handled = true;
        if (inline && InspectorQuoteTargets.Route(e.Quote) == InspectorQuoteRoute.Inline
            && e.Quote.Quote.Target is { } inner && origin.DataContext is InspectorRecentPost host)
        {
            OpenActions.Start(() => ShowInspectorNestedAsync(host.Id, inner.PostId, origin), "inspector.nested-post");
            return;
        }
        if (e.Quote.IsDead || e.Quote.Quote.Target is not { } target || origin.DataContext is not InspectorRecentPost reply) return;
        if (target.Thread == e.Quote.Quote.Origin.Thread)
            OpenActions.Start(() => OpenInspectorPostAsync(target.PostId, origin), "inspector.read-quote");
        else
            OpenActions.Start(async () =>
            {
                if (await OpenInspectorPostAsync(reply.Id, origin)) await ArchivePage.NavigateQuoteAsync(e.Quote, reveal: false);
            }, "inspector.read-quote");
    }

    private ReaderQuoteGraph? _inspectorQuoteGraph;
    private CancellationTokenSource? _inspectorQuoteHover;

    // MR-05: the posts that answer the opened reply. They need the whole thread (one shared read per state) and its quote graph, built once.
    private async Task LoadInspectorRepliesAsync(string postId)
    {
        if (_inspectorPostResult is not { } result) return;
        ArchivedThreadView? thread = result.Complete ? result.Thread : await ReadInspectorCompleteThreadAsync(CancellationToken.None);
        if (thread == null || !ReferenceEquals(_inspectorPostResult, result)) return;
        ReaderPostVerdict[]? verdicts = result.Complete ? result.Verdicts : null;
        ReaderQuoteGraph? cached = _inspectorQuoteGraph;
        int limit = _config.InspectorReplyRefs;
        (ReaderQuoteGraph graph, InspectorReplyList replies) = await Task.Run(() =>
        {
            ReaderQuoteGraph built = cached is { } known && known.Matches(thread) ? known : ReaderQuoteGraph.Build(thread, CancellationToken.None);
            return (built, InspectorQuoteTargets.Replies(thread, built, verdicts, postId, limit));
        });
        if (!ReferenceEquals(_inspectorPostResult, result)) return;
        _inspectorQuoteGraph = graph;
        InspectorRecentList.SetReplies(postId, replies);
    }

    // MR-05: opens (or, the same post again, closes) the quoted post inside the opened reply. A post the read does not have, or the
    // reader's filters hide, falls back to the reader, as every quote did before.
    private async Task ShowInspectorNestedAsync(string hostId, string targetId, ListBoxItem origin)
    {
        if (InspectorRecentList.NestedHostId == hostId && InspectorRecentList.NestedPostId == targetId)
        {
            InspectorRecentList.SetNested(hostId, null);
            return;
        }
        if (_inspectorPostResult is not { } result) return;
        ArchivedThreadView? thread = result.Complete ? result.Thread : await ReadInspectorCompleteThreadAsync(CancellationToken.None);
        if (thread == null || !ReferenceEquals(_inspectorPostResult, result)) return;
        ReaderPostVerdict[]? verdicts = result.Complete ? result.Verdicts : null;
        InspectorNestedPost? nested = await Task.Run(() =>
            InspectorPostProjection.BuildNested(thread, verdicts, targetId, result.Stamp.DateStyle));
        if (!ReferenceEquals(_inspectorPostResult, result)) return;
        if (nested == null) await OpenInspectorPostAsync(targetId, origin);
        else InspectorRecentList.SetNested(hostId, nested);
    }

    private void CancelInspectorQuoteHover()
    {
        _inspectorQuoteHover?.Cancel();
        _inspectorQuoteHover = null;
        InspectorRecentList.HideQuotePreview();
    }

    private void OnInspectorQuoteHovered(ArchiveQuoteRow? quote, Rect area, ListBoxItem origin)
    {
        CancelInspectorQuoteHover();
        if (quote == null || InspectorQuoteTargets.Route(quote) != InspectorQuoteRoute.Inline || quote.Quote.Target is not { } target
            || origin.DataContext is not InspectorRecentPost host || _inspectorPostResult is not { } result) return;
        CancellationTokenSource request = new();
        _inspectorQuoteHover = request;
        OpenActions.Start(() => ShowInspectorQuotePreviewAsync(host.Id, target.PostId, area, result, request), "inspector.quote-preview");
    }

    private async Task ShowInspectorQuotePreviewAsync(string hostId, string targetId, Rect area, InspectorPostRead result,
        CancellationTokenSource request)
    {
        CancellationToken token = request.Token;
        try
        {
            // The reader's own limits for its hover preview: delay, lines and characters.
            TimeSpan delay = _archivePage?.QuotePreviewDelay ?? TimeSpan.FromMilliseconds(ReaderDisplayLimits.PreviewDelayDefault);
            if (delay > TimeSpan.Zero) await Task.Delay(delay, token);
            ArchivedThreadView? thread = result.Complete ? result.Thread : await ReadInspectorCompleteThreadAsync(token);
            if (thread == null || token.IsCancellationRequested || !ReferenceEquals(_inspectorPostResult, result)) return;
            int index = thread.FindPostIndex(targetId);
            if (index < 0 || !InspectorPostProjection.IsShown(result.Complete ? result.Verdicts : null, index)) return;
            int lines = _archivePage?.QuotePreviewMaxLines ?? ReaderDisplayLimits.PreviewLinesDefault;
            int characters = _archivePage?.QuotePreviewMaxCharacters ?? ReaderDisplayLimits.PreviewCharacters(lines);
            (string header, string body) = ArchivePresentation.PostExcerpt(thread.Posts[index], lines, characters, result.Stamp.DateStyle,
                ArchivePage.ExcerptOpeningPostAt(thread, thread.Summary.Id), DateTimeOffset.Now);
            InspectorRecentList.ShowQuotePreview(hostId, header, body, area);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_inspectorQuoteHover, request)) _inspectorQuoteHover = null;
            request.Dispose();
        }
    }

    private void OnInspectorReplyLinkInvoked(ReaderLinkInvokedEventArgs e, ListBoxItem origin)
    {
        e.Handled = true;
        if (origin.DataContext is not InspectorRecentPost reply) return;
        OpenActions.Start(async () =>
        {
            if (await OpenInspectorPostAsync(reply.Id, origin)) ArchivePage.RequestExternalLink(e.Uri);
        }, "inspector.open-link");
    }

    private void OnInspectorLinkInvoked(object? sender, ReaderLinkInvokedEventArgs e)
    {
        e.Handled = true;
        if (_inspectorPostResult?.Projection.Opening is not { } opening) return;
        OpenActions.Start(async () =>
        {
            if (await OpenInspectorPostAsync(opening.Post.PostId, InspectorPostText)) ArchivePage.RequestExternalLink(e.Uri);
        }, "inspector.open-link");
    }

    private void OpenInspectorOpeningMedia(GalleryEntry entry, ListBoxItem origin) =>
        OpenActions.Start(() => OpenInspectorGalleryAsync(entry, origin), "inspector.opening-gallery");

    // MR-04: the opening post's image and every image of an opened reply share this way into the gallery: the thread's images only,
    // starting at the image that was asked for.
    private async Task OpenInspectorGalleryAsync(GalleryEntry entry, ListBoxItem origin)
    {
        if (InspectorHidesMedia || _inspectorPostStamp is not { } stamp || !CanActivateInspectorPost(stamp)
            || _inspectorPostResult is not { } result || _inspectorOpeningGalleryRequest != null) return;
        using CancellationTokenSource request = new();
        _inspectorOpeningGalleryRequest = request;
        CancellationToken token = request.Token;
        bool Current() => !token.IsCancellationRequested && !InspectorHidesMedia && CanActivateInspectorPost(stamp);
        try
        {
            ArchivedThreadView? thread = result.Complete ? result.Thread : await ReadInspectorCompleteThreadAsync(token);
            if (thread == null || !Current() || _inspectorRequestedPostMedia is not { } media) return;
            long generation = InspectorReads.Select(media);
            InspectorManifestSet manifests = await InspectorReads.ReadManifestsAsync(generation, media,
                thread.MediaDirectories, thread.ProfileDirectory, token);
            if (!InspectorReads.Accept(generation) || !Current()) return;
            ReaderPostVerdict[]? verdicts = result.Complete ? result.Verdicts : null;
            GalleryEntry[] entries = await Task.Run(() => BuildInspectorGallery(thread, manifests, verdicts, token), token);
            if (Current() && Array.Exists(entries, item => item.EntryKey == entry.EntryKey))
                await OpenMediaGalleryAsync(entries, entry.EntryKey, origin, stillRequested: Current);
        }
        finally { if (ReferenceEquals(_inspectorOpeningGalleryRequest, request)) _inspectorOpeningGalleryRequest = null; }
    }

    // The complete thread of the current selection state, shared with the media tab (one read per state).
    private async Task<ArchivedThreadView?> ReadInspectorCompleteThreadAsync(CancellationToken token)
    {
        if (_inspectorRequestedPostMedia is not { } media) return null;
        long generation = InspectorReads.Select(media);
        try
        {
            ArchivedThreadView? thread = await InspectorReads.ReadThreadAsync(generation, token);
            return InspectorReads.Accept(generation) ? thread : null;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception error)
        {
            Serilog.Log.Debug("Could not read the complete Downloads thread ({FailureType}).", error.GetType().Name);
            return null;
        }
    }

    private void CancelInspectorOpeningGallery()
    {
        _inspectorOpeningGalleryRequest?.Cancel();
        _inspectorOpeningGalleryRequest = null;
    }
}
