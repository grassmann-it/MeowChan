using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
    private sealed record InspectorPostRead(InspectorPostStamp Stamp, ArchivedThreadView Thread, InspectorPostProjection Projection,
        ReaderPostVerdict[]? Verdicts);

    private sealed record InspectorPostThumbnails(GalleryEntry? Opening, IReadOnlyDictionary<string, GalleryEntry> Recent,
        bool Complete);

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
        InspectorRecentList.UseDecodeGate(gate);
        InspectorRecentList.OpenRequested += (post, origin) =>
            OpenActions.Start(() => OpenInspectorPostAsync(post.Id, origin), "inspector.read-post");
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
        OpenActions.Start(() => LoadInspectorPostsAsync(stamp, token), "inspector.posts");
    }

    private async Task LoadInspectorPostsAsync(InspectorPostStamp stamp, CancellationToken token)
    {
        bool Current() => !token.IsCancellationRequested && CanShowInspectorPreviews() && InspectorPostBody.IsVisible
            && _inspectorPostStamp == stamp && InspectorPostSettingsCurrent(stamp);
        try
        {
            await Task.Delay(InspectorPreviewDebounce, token);
            InspectorPostRead? result = await Task.Run(async () =>
            {
                if (!AllowsInspectorThread(stamp.Capture.Thread)) return null;
                await using ArchiveReader reader = await _session.OpenArchiveReaderAsync(token).ConfigureAwait(false);
                ArchivedThreadView? thread = await reader.ReadThreadAsync(stamp.Capture.Thread, token).ConfigureAwait(false);
                if (thread == null) return null;
                ReaderPostVerdict[]? verdicts = InspectorPostProjection.Classify(thread, stamp.Filters, token, stamp.MediaOnly);
                InspectorPostProjection projection = InspectorPostProjection.Build(thread, verdicts, stamp.Limit,
                    stamp.DateStyle, stamp.Spoilers, token);
                return new InspectorPostRead(stamp, thread, projection, verdicts);
            }, token);
            if (!Current()) return;
            _inspectorPostRead?.Dispose();
            _inspectorPostRead = null;
            ApplyInspectorPosts(result, stamp.Spoilers);
            _inspectorPostResult = result;
            RefreshInspectorPostMedia();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!Current()) return;
            _inspectorPostRead?.Dispose();
            _inspectorPostRead = null;
            Serilog.Log.Warning("Could not read Downloads posts for watch {Watch} ({FailureType}).", stamp.Capture.Watch, error.GetType().Name);
            SetInspectorPostNotice("detail.postsError");
        }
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
        bool Current() => !token.IsCancellationRequested && CanShowInspectorPreviews() && InspectorPostBody.IsVisible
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

                InspectorPostThumbnails thumbnails = await Task.Run(() => ReadInspectorPostThumbnailsAsync(result, token), token);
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
                else if (CanShowInspectorPreviews() && InspectorPostBody.IsVisible)
                    RefreshInspectorPostMedia();
            }
        }
    }

    private static async Task<InspectorPostThumbnails> ReadInspectorPostThumbnailsAsync(InspectorPostRead result, CancellationToken token)
    {
        ArchivedThreadView thread = result.Thread;
        List<MediaAssetSnapshot> manifests = new();
        bool unreadableDirectory = false;
        foreach (string directory in thread.MediaDirectories)
        {
            try { manifests.Add(await MediaAssetReader.OpenAsync(directory, thread.ProfileDirectory, token).ConfigureAwait(false)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                unreadableDirectory = true;
                Serilog.Log.Debug("Could not read one Downloads post media directory ({FailureType}).", error.GetType().Name);
            }
        }
        // Resolve only the posts the current reader verdicts admitted to the inspector.
        GalleryEntry? opening = result.Projection.Opening is { } first ? ResolveImage(first.Post) : null;
        Dictionary<string, GalleryEntry> recent = new(StringComparer.Ordinal);
        foreach (InspectorRecentPost reply in result.Projection.Recent)
        {
            token.ThrowIfCancellationRequested();
            if (ResolveImage(thread.Posts[thread.FindPostIndex(reply.Id)]) is { } entry) recent.Add(reply.Id, entry);
        }
        bool complete = !unreadableDirectory && manifests.All(manifest => manifest.Status == MediaManifestStatus.Available);
        return new(opening, recent, complete);

        GalleryEntry? ResolveImage(CapturedPost post)
        {
            if (post.Attachments is not { Count: > 0 } attachments) return null;
            foreach (CapturedAttachment attachment in attachments.Where(ThreadMediaPositions.Includes).OrderBy(item => item.Position))
            {
                token.ThrowIfCancellationRequested();
                // A legacy match depends on comparing all roots. An explicit revision has its own receipt.
                if (unreadableDirectory && attachment.AttachmentRevisionKey == null) continue;
                if (MediaAttachmentResolver.Resolve(manifests, thread.Summary.Id, post.PostId, attachment) is not { } match) continue;
                GalleryAssetKey key = new(thread.Summary.Id, match.Snapshot.Directory, match.Asset.AssetId);
                GalleryEntry entry = new(key, match.Snapshot, match.Asset, post, attachment, !match.Asset.IsCurrent, false)
                {
                    ThreadUrl = thread.Summary.Url,
                    AttachmentResolution = match
                };
                if (entry.Kind == SavedMediaKind.Image) return entry;
            }
            return null;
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
        InspectorRecentList.SetPosts(result?.Projection.Recent);
        if (result is not null && _inspectorPostResult is not null)
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(_inspectorPostResult, result)) return;
                if (sameOpening) InspectorPostScroll.Offset = openingOffset;
                if (recentScroll is not null) recentScroll.Offset = recentOffset;
            }, DispatcherPriority.Loaded);
        InspectorRecentPosts.IsVisible = result?.Projection.Recent.Count > 0;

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
        InspectorPostScroll.Offset = default;
    }

    private void ClearInspectorPosts()
    {
        PauseInspectorPosts();
        ClearInspectorPostMedia();
        if (_inspectorPostStamp == null && _inspectorPostResult == null && _inspectorPostNoticeKey == null) return;
        _inspectorPostStamp = null;
        _inspectorPostResult = null;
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
        if (!InspectorPostText.Expanded) InspectorPostScroll.Offset = default;
    }

    private bool CanActivateInspectorPost(InspectorPostStamp stamp) => InspectorPostBody.IsVisible
        && _inspectorPostStamp == stamp && _inspectorPostResult?.Stamp == stamp && InspectorPostSettingsCurrent(stamp)
        && _inspectorRequestedPostMedia is { } media && CanActivateInspectorThread(media);

    private bool InspectorPostSettingsCurrent(InspectorPostStamp stamp) =>
        ReferenceEquals(stamp.Filters, InspectorPostFilters) && stamp.MediaOnly == InspectorMediaOnly;

    private async Task<bool> OpenInspectorPostAsync(string post, Control origin)
    {
        if (_inspectorPostStamp is not { } stamp || !CanActivateInspectorPost(stamp)
            || _inspectorPostResult is not { } result || CaptureDownloadMenu(false) is not { } target
            || !InspectorPostProjection.IsShown(result.Verdicts, result.Thread.FindPostIndex(post))) return false;
        return await ArchivePage.OpenReaderAtPostAsync(result.Thread, post, () =>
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

    private void OnInspectorLinkInvoked(object? sender, ReaderLinkInvokedEventArgs e)
    {
        e.Handled = true;
        if (_inspectorPostResult?.Projection.Opening is not { } opening) return;
        OpenActions.Start(async () =>
        {
            if (await OpenInspectorPostAsync(opening.Post.PostId, InspectorPostText)) ArchivePage.RequestExternalLink(e.Uri);
        }, "inspector.open-link");
    }

    private async void OpenInspectorOpeningMedia(GalleryEntry entry, ListBoxItem origin)
    {
        if (InspectorHidesMedia || _inspectorPostStamp is not { } stamp || !CanActivateInspectorPost(stamp)
            || _inspectorPostResult is not { } result || _inspectorOpeningGalleryRequest != null) return;
        using CancellationTokenSource request = new();
        _inspectorOpeningGalleryRequest = request;
        CancellationToken token = request.Token;
        bool Current() => !token.IsCancellationRequested && !InspectorHidesMedia && CanActivateInspectorPost(stamp);
        try
        {
            GalleryEntry[] entries = await Task.Run(() => ReadInspectorGalleryAsync(result.Thread, result.Verdicts, token), token);
            if (Current() && Array.Exists(entries, item => item.EntryKey == entry.EntryKey))
                await OpenMediaGalleryAsync(entries, entry.EntryKey, origin, stillRequested: Current);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (UnhandledErrors.TryRecover(error, "inspector.opening-gallery")) { }
        finally { if (ReferenceEquals(_inspectorOpeningGalleryRequest, request)) _inspectorOpeningGalleryRequest = null; }
    }

    private void CancelInspectorOpeningGallery()
    {
        _inspectorOpeningGalleryRequest?.Cancel();
        _inspectorOpeningGalleryRequest = null;
    }
}
