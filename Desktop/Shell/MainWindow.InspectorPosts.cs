using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan;

public partial class MainWindow
{
    private const int InspectorPostMediaRetryDelayMs = 1000;
    internal TimeProvider InspectorPostMediaClock { get; init; } = TimeProvider.System;
    private const int InspectorPostMediaRefreshCooldownMs = 5000;
    private const int InspectorPostSkeletonDelayMs = 100;
    private readonly record struct InspectorPostStamp(InspectorCaptureStamp Capture, CompiledPostFilters Filters,
        int Limit, ReaderDateStyle DateStyle, ReaderSpoilerMode Spoilers, string Language, bool MediaOnly, string? IncludedPostId = null);
    // Thread holds every post when Complete; otherwise only the opening and latest posts the projection shows (P-056).
    private sealed record InspectorPostRead(InspectorPostStamp Stamp, ArchivedThreadView Thread, bool Complete,
        InspectorPostProjection Projection, ReaderPostVerdict[]? Verdicts);

    private sealed record InspectorPostThumbnails(IReadOnlyDictionary<string, IReadOnlyList<GalleryEntry>> Posts, bool Complete);

    // Inline quotes and the post list share the post read.
    private bool _inspectorPostsWanted;
    private InspectorThreadStamp? _inspectorPostMediaStamp;
    private InspectorThreadStamp? _inspectorRequestedPostMedia;
    private (InspectorThreadStamp Stamp, long RetryAfter)? _inspectorPostMediaRetry;
    private CancellationTokenSource? _inspectorPostMediaRead;

    private InspectorPostStamp? _inspectorPostStamp;
    private InspectorPostRead? _inspectorPostResult;
    private readonly Dictionary<ResourceId, InspectorRecentPostList.PostPlacement> _inspectorPostPlacements = new();
    private CancellationTokenSource? _inspectorPostRead;
    private CancellationTokenSource? _inspectorPostVisit;
    private CancellationTokenSource? _inspectorOpeningGalleryRequest;
    private string? _inspectorPostNoticeKey;
    private DispatcherTimer? _inspectorPostSkeletonTimer;

    private void InitializeInspectorPosts()
    {
        InspectorPostFilterBar.Settings = _config.DownloadsPostsLayout;
        InspectorRecentList.SetPostsLayout(_config.DownloadsPostsLayout);
        InspectorPostsAll.Click += (_, _) => SetInspectorPostMediaFilter(false);
        InspectorPostsWithMedia.Click += (_, _) => SetInspectorPostMediaFilter(true);
        InspectorPostsFilterGroup.KeyDown += OnInspectorPostFilterKeyDown;
        InspectorPostsSearch.QueryChanged += (_, _) => ApplyInspectorPostRows(_inspectorPostResult, null);
        InspectorPostsReader.Click += (_, _) =>
        {
            if (_inspectorPostResult is not { } result) return;
            string? post = (InspectorRecentList.SelectedItem as InspectorRecentPost)?.Id ?? result.Projection.Opening?.Row.Id;
            if (post != null) OpenActions.Start(() => OpenInspectorPostAsync(post, InspectorPostsReader), "inspector.read-post");
        };
        InspectorPostsGallery.Click += (_, _) =>
        {
            if (_inspectorPostResult is not { } result) return;
            OpenActions.Start(() => OpenGalleryAsync(result.Stamp.Capture.Thread, origin: InspectorPostsGallery,
                stillRequested: () => ReferenceEquals(result, _inspectorPostResult)), "inspector.gallery");
        };
        InspectorPostCount.Minimum = Config.InspectorPostLimitMinimum;
        InspectorPostCount.Maximum = Config.InspectorPostLimitMaximum;
        InspectorRecentList.OpenRequested += (post, origin) =>
            OpenActions.Start(() => OpenInspectorPostAsync(post.Id, origin), "inspector.read-post");
        InspectorRecentList.PostNumberLink = (post, current) => _inspectorPostStamp is not { } stamp ? null
            : OriginLinkMenus.PostNumber(post.Id, (stamp, post.Id), Texts.T("media.link.post"),
                () => current() && CanActivateInspectorPost(stamp),
                origin => OpenActions.Start(() => OpenInspectorPostAsync(post.Id, origin), "inspector.read-post"),
                () => InspectorPostLink(post.Id));
        // MR-04: an image of an opened post opens the thread's gallery at exactly this image.
        InspectorRecentList.MediaOpenRequested += (entry, origin) =>
            OpenActions.Start(() => OpenInspectorGalleryAsync(entry, origin), "inspector.post-gallery");
        InspectorRecentList.ActionRequested += (action, postId, entry, origin) =>
            OpenActions.Start(() => RunInspectorPostActionAsync(action, postId, entry, origin), "inspector.post-action");
        InspectorRecentList.PresentThumbnailFavorite = PresentInspectorThumbnailFavorite;
        InspectorRecentList.MediaMenuFactory = (entry, origin, current, openGallery, showInThread) =>
            BuildInspectorMediaMenu(entry, origin, current, openGallery, showInThread);
        InspectorRecentList.CanCopyPostLink = postId => InspectorPostLink(postId) != null;
        // MR-04: Tab leaves the post list toward the tabs of the panel, never toward the button below the list.
        InspectorRecentList.TabOut = () => (InspectorSplitMedia.IsEffectivelyVisible && InspectorSplitMedia.Focus(NavigationMethod.Tab))
            || FocusInspectorPreviewTabs();
        InspectorRecentList.QuoteInvoked += OnInspectorReplyQuoteInvoked;
        InspectorRecentList.NestedRequested += (host, target, origin) =>
            OpenActions.Start(() => ShowInspectorNestedAsync(host, target, origin), "inspector.nested-post");
        InspectorRecentList.NestedReaderRequested += (post, origin) =>
            OpenActions.Start(() => OpenInspectorPostAsync(post, origin), "inspector.read-nested");
        InspectorRecentList.PostOpened += post => OpenActions.Start(() => LoadInspectorRepliesAsync(post), "inspector.replies");
        InspectorRecentList.QuoteHovered += OnInspectorQuoteHovered;
        InspectorRecentList.ReplyHovered += OnInspectorReplyHovered;
        InspectorQuotePreview.Media.AllowsMedia = entry => !InspectorHidesMedia && AllowsInspectorPixels(entry.Key.Thread)
            && _inspectorPostStamp is { } stamp && CanActivateInspectorPost(stamp);
        InspectorQuotePreview.Media.OpenGalleryAsync = async (entry, origin) =>
        {
            if (_inspectorPostStamp is not { } stamp) return;
            bool Current() => _inspectorPostStamp == stamp && InspectorQuotePreview.Media.AllowsMedia?.Invoke(entry) == true;
            if (!Current()) return;
            InspectorQuotePreview.Hide();
            await OpenMediaGalleryAsync([entry], entry.EntryKey, origin, stillRequested: Current);
        };
        InspectorRecentList.QuotePreviewDismissed += InspectorQuotePreview.Hide;
        InspectorRecentList.LinkInvoked += OnInspectorReplyLinkInvoked;
    }

    private void LocalizeInspectorPosts()
    {
        AutomationProperties.SetName(InspectorRecentList, Texts.T("detail.recentPosts"));
        InspectorRecentList.LocalizeActions();
        AutomationProperties.SetName(InspectorPostsFilterGroup, Texts.T("detail.postFilter.group"));
        InspectorPostsSearch.PlaceholderText = Texts.T("detail.postFilter.searchPlaceholder");
        InspectorPostFilterBar.ConfigureActionButton(InspectorPostsReader, "book-open",
            Texts.T("detail.postFilter.reader"), Texts.T("detail.openRecentPost"));
        InspectorPostFilterBar.ConfigureActionButton(InspectorPostsGallery, "image",
            Texts.T("detail.postFilter.gallery"), Texts.T("detail.infoOpenGallery"));
        UpdateInspectorPostFilterSegments(_inspectorPostAllCount, _inspectorPostMediaCount);
        InspectorPostFilterBar.InvalidateMeasure();
        SetInspectorPostNotice(_inspectorPostNoticeKey);
    }

    private int _inspectorPostAllCount;
    private int _inspectorPostMediaCount;

    private void OnInspectorPostFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None) return;
        bool? target = e.Key switch
        {
            Key.Left or Key.Up or Key.Right or Key.Down => !_config.InspectorPostsWithMedia,
            Key.Home => false,
            Key.End => true,
            _ => null
        };
        if (target is not { } withMedia) return;
        e.Handled = true;
        SetInspectorPostMediaFilter(withMedia);
        (withMedia ? InspectorPostsWithMedia : InspectorPostsAll).Focus(NavigationMethod.Directional);
    }

    private void UpdateInspectorPostFilterSegments(int allCount, int mediaCount)
    {
        _inspectorPostAllCount = allCount;
        _inspectorPostMediaCount = mediaCount;
        bool withMedia = _config.InspectorPostsWithMedia;
        InspectorPostFilterBar.ConfigureSegment(InspectorPostsAll,
            Texts.T("detail.postFilter.allLabel"), allCount,
            Texts.T("detail.postFilter.all", allCount), !withMedia);
        InspectorPostFilterBar.ConfigureSegment(InspectorPostsWithMedia,
            Texts.T("detail.postFilter.withMediaLabel"), mediaCount,
            Texts.T("detail.postFilter.withMedia", mediaCount), withMedia);
        InspectorPostFilterBar.InvalidateMeasure();
    }

    private bool InspectorHidesMedia => _archivePage?.ReaderView.HideMedia == true;
    private bool InspectorMediaOnly => _archivePage?.ReaderView.MediaOnly == true;

    private void RefreshInspectorPosts(InspectorThreadStamp media, CompiledPostFilters filters)
    {
        _inspectorRequestedPostMedia = media;
        InspectorRecentList.SetMaximumPreviewPixels(_config.SidebarPreviewMaximumPixels);
        int cachedLimit = _inspectorPostStamp is { } current && current.Capture.Watch == media.Content.Watch
            && current.Capture.Thread == media.Thread ? current.Limit : 0;
        int limit = InspectorPostBody.IsVisible ? _config.InspectorPostLimit : cachedLimit;
        InspectorPostStamp stamp = new(media.Content, filters, limit,
            ReaderSettingsPreferences.DateStyle(_config), ReaderSettingsPreferences.Spoilers(_config), Texts.Language,
            InspectorMediaOnly, _inspectorPinnedPostId);
        if (_inspectorPostStamp == stamp)
        {
            RefreshInspectorPostMedia();
            return;
        }

        CancelInspectorPostRead();
        CancelInspectorPostVisit();
        if (_inspectorPostResult is not { } previous || previous.Stamp.Capture.Watch != stamp.Capture.Watch
            || previous.Stamp.Capture.Thread != stamp.Capture.Thread || previous.Stamp.Filters != stamp.Filters
            || previous.Stamp.MediaOnly != stamp.MediaOnly || previous.Stamp.Spoilers != stamp.Spoilers || !AllowsInspectorThread(media.Thread))
        {
            SaveInspectorPostPlacement();
            ClearInspectorPostMedia();
            InspectorRecentPosts.IsVisible = false;
            InspectorRecentList.SetPosts(null);
            _inspectorPostResult = null;
            SetInspectorPostNotice("detail.postsLoading");
        }
        else if (InspectorHidesMedia || !AllowsInspectorPixels(media.Thread)) ClearInspectorPostMedia();
        else
        {
            // Keep the displayed posts and their media slots while a capture of the same watch is read.
            CancelInspectorOpeningGallery();
            CancelInspectorPostMediaRead();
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
            InspectorPostRead? result = null;
            if (AllowsInspectorThread(stamp.Capture.Thread))
            {
                // Filters and "media only" judge every post; otherwise the opening and latest posts are enough.
                bool needsFull = stamp.IncludedPostId != null || stamp.MediaOnly || stamp.Filters.AppliesTo(stamp.Capture.Thread);
                InspectorPostSource? source = await InspectorReads.ReadPostsAsync(generation, stamp.Limit, needsFull, token);
                if (!InspectorReads.Accept(generation)) { AbandonInspectorPostRead(stamp, token); return; }
                if (source is { } found)
                {
                    ReaderQuoteGraph? graph = stamp.Filters.AppliesTo(stamp.Capture.Thread) && stamp.Filters.SpreadsToReplies
                        ? await InspectorReads.ReadQuoteGraphAsync(generation, found.Thread, token) : null;
                    result = await Task.Run(() =>
                    {
                        ArchivedThreadView thread = found.Thread;
                        ReaderPostVerdict[]? verdicts = InspectorPostProjection.Classify(thread, stamp.Filters, token, stamp.MediaOnly, graph);
                        InspectorPostProjection projection = InspectorPostProjection.Build(thread, verdicts, stamp.Limit,
                            stamp.DateStyle, stamp.Spoilers, token, found.Complete, stamp.IncludedPostId);
                        return new InspectorPostRead(stamp, thread, found.Complete, projection, verdicts);
                    }, token);
                }
            }
            if (!Current()) return;
            _inspectorPostRead?.Dispose();
            _inspectorPostRead = null;
            if (!AllowsInspectorThread(stamp.Capture.Thread)) result = null;
            _inspectorPostResult = result;
            RefreshInspectorPostMedia();
            ApplyInspectorPosts(result, stamp.Spoilers);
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

    private CapturedAttachment? PendingInspectorPostPreview()
    {
        if (_inspectorPostMediaRead == null || _inspectorPostResult is not { } result || result.Stamp != _inspectorPostStamp
            || InspectorRecentList.SelectedItem is not InspectorRecentPost post)
            return null;
        int index = result.Thread.FindPostIndex(post.Id);
        return index < 0 ? null : result.Thread.Posts[index].Attachments?.FirstOrDefault(attachment =>
            ThreadMediaPositions.Includes(attachment)
            && SavedMediaTypes.Classify(attachment.OriginalFileName ?? attachment.PlannedPath ?? string.Empty) != SavedMediaKind.Other);
    }

    private void RefreshInspectorPostMedia()
    {
        if (InspectorHidesMedia || _inspectorPostResult is not { } result || _inspectorRequestedPostMedia is not { } media
            || !AllowsInspectorPixels(media.Thread) || !InspectorPostBody.IsVisible)
        {
            ClearInspectorPostMedia();
            return;
        }
        if (result.Stamp != _inspectorPostStamp) return;

        InspectorRecentList.SetDecodePaused(false);
        SetInspectorSplitPaused(!InspectorSplitPane.IsVisible);
        if (_inspectorPostMediaStamp == media || _inspectorPostMediaRead != null) return;
        if (_inspectorPostMediaRetry is { } retry && retry.Stamp == media && Environment.TickCount64 < retry.RetryAfter) return;
        if (result.Projection.Opening?.Post.Attachments is not { Count: > 0 }
            && !result.Projection.Recent.Any(reply => result.Thread.Posts[result.Thread.FindPostIndex(reply.Id)].Attachments is { Count: > 0 }))
        {
            InspectorRecentList.SetThumbnails(null);
            _inspectorPostMediaStamp = media;
            QueueInspectorContentLayout();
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
            && _inspectorRequestedPostMedia?.Directory == media.Directory
            && AllowsInspectorPixels(media.Thread);
        try
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (attempt != 0)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(InspectorPostMediaRetryDelayMs), InspectorPostMediaClock, token);
                    if (!Current() || _inspectorRequestedPostMedia != media) return;
                }

                // The manifests of this media state are shared with the media tab and the opening gallery.
                long generation = InspectorReads.Select(media);
                InspectorManifestSet manifests = await InspectorReads.ReadManifestsAsync(generation, media,
                    result.Thread.MediaDirectories, result.Thread.ProfileDirectory, token);
                if (!InspectorReads.Accept(generation) || !Current()) return;
                InspectorPostThumbnails thumbnails = await Task.Run(() => ResolveInspectorPostThumbnails(result, manifests, token), token);
                if (!Current()) return;
                InspectorRecentList.SetThumbnails(thumbnails.Posts);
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
                QueueInspectorContentLayout();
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
        MediaAttachmentResolver.SnapshotSet resolver = new(set.Manifests, token);
        bool unreadableDirectory = set.Failure != null;
        bool displaySavedVersions = result.Verdicts?.All(verdict => verdict.Visibility == ReaderPostVisibility.Shown) != false;
        // Resolve only the posts the current reader verdicts admitted to the inspector.
        Dictionary<string, IReadOnlyList<GalleryEntry>> recent = new(StringComparer.Ordinal);
        if (result.Projection.Opening is { } first && ResolveMedia(first.Post) is { Count: > 0 } opening)
            recent.Add(first.Post.PostId, opening);
        foreach (InspectorRecentPost reply in result.Projection.Recent)
        {
            token.ThrowIfCancellationRequested();
            if (ResolveMedia(thread.Posts[thread.FindPostIndex(reply.Id)]) is { Count: > 0 } entries)
                recent.Add(reply.Id, entries);
        }
        return new(recent, set.Complete);

        List<GalleryEntry> ResolveMedia(CapturedPost post) =>
            InspectorPostProjection.ResolveMedia(thread, post, resolver, unreadableDirectory, displaySavedVersions, token);
    }

    private void ApplyInspectorPosts(InspectorPostRead? result, ReaderSpoilerMode spoilers)
    {
        InspectorOpeningPost? opening = result?.Projection.Opening;
        InspectorPostFilterBar.Settings = _config.DownloadsPostsLayout;
        InspectorRecentList.SetPostsLayout(_config.DownloadsPostsLayout);
        InspectorRecentList.SetSpoilerMode(spoilers);
        InspectorRecentList.SetQuoteLines(_config.InspectorQuoteLines);
        InspectorRecentList.SetExcerptLines(InspectorExcerptLineCount);
        InspectorRecentList.SetMediaLimits(_config.InspectorMediaHeightPercent, _config.InspectorMediaStrip);
        InspectorRecentList.SetReplyExpansion(_config.ReaderReplyExpansion, _config.ReaderAutomaticReplyLimit);
        InspectorRecentList.SetPostThumbnailSizes(_config.ReaderThumbnailWidth, _config.ReaderOpeningMediaWidth, _config.InspectorCompactThumbnailBelow);
        InspectorRecentPosts.IsVisible = opening != null || result?.Projection.Recent.Count > 0;
        InspectorRecentPostList.PostPlacement? restore = null;
        if (result is { } read && _inspectorPostPlacements.Remove(read.Stamp.Capture.Thread, out var saved))
            restore = saved;
        ApplyInspectorPostRows(result, restore);
        if (_inspectorMediaJump is { PostId: { } target } jump)
        {
            if (!InspectorRecentList.TryRevealPost(target, jump)
                || (!InspectorRecentList.SplitMode && !InspectorPostsExpectsSplit()))
                _inspectorMediaJump = null;
        }
        TryFocusInspectorPosts();

        SetInspectorPostNotice(opening == null
            ? InspectorRecentPosts.IsVisible ? "detail.openingPostUnavailable" : "detail.postsEmpty"
            : null);
    }

    private void SetInspectorPostMediaFilter(bool withMedia)
    {
        if (_config.InspectorPostsWithMedia != withMedia)
        {
            _config.InspectorPostsWithMedia = withMedia;
            OpenActions.Start(() => _session.SaveViewPreferencesAsync(config => config.InspectorPostsWithMedia = withMedia),
                "inspector.posts");
        }
        ApplyInspectorPostRows(_inspectorPostResult, null);
    }

    private void ApplyInspectorPostRows(InspectorPostRead? result, InspectorRecentPostList.PostPlacement? restore)
    {
        InspectorOpeningPost? opening = result?.Projection.Opening;
        IReadOnlyList<InspectorRecentPost>? posts = result?.Projection.DockPosts;
        if (opening != null && ShouldShowInspectorPostSubject(opening.Post.Subject, PresentedInspectorTitle))
            posts = [opening.Row with { Subject = opening.Post.Subject }, .. result!.Projection.Recent];
        bool withMedia = _config.InspectorPostsWithMedia;
        bool HasMedia(InspectorRecentPost post)
        {
            int index = result!.Thread.FindPostIndex(post.Id);
            return index >= 0 && result.Thread.Posts[index].Attachments?.Any(ThreadMediaPositions.Includes) == true;
        }

        string query = InspectorPostsSearch.Text?.Trim() ?? string.Empty;
        IReadOnlyList<InspectorRecentPost>? searched = posts;
        if (searched != null && query.Length > 0)
            searched = searched.Where(post => MatchesInspectorPostQuery(post, query)).ToArray();

        UpdateInspectorPostFilterSegments(searched?.Count ?? 0, searched?.Count(HasMedia) ?? 0);

        IReadOnlyList<InspectorRecentPost>? visible = searched != null && withMedia
            ? searched.Where(HasMedia).ToArray() : searched;
        InspectorRecentList.SetPosts(visible, opening?.Row.Id, restore);
        // Reserve the split with the captured attachment while the saved files are resolved.
        if (InspectorPostBody.IsVisible) ApplyInspectorSplit();
    }

    internal static bool MatchesInspectorPostQuery(InspectorRecentPost post, string query) =>
        post.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
        || post.ExpandedText.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || post.Subject?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true
        || post.SummaryAuthor?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true;

    internal static bool ShouldShowInspectorPostSubject(string? subject, string? headerTitle) =>
        !string.IsNullOrWhiteSpace(subject)
        && !string.Equals(subject.Trim(), headerTitle?.Trim(), StringComparison.OrdinalIgnoreCase);

    private void SetInspectorPostNotice(string? key)
    {
        _inspectorPostNoticeKey = key;
        string text = key == null ? string.Empty : Texts.T(key);
        if (InspectorPostNotice.Text == text) return;
        bool loading = key == "detail.postsLoading";
        if (loading)
        {
            // A local excerpt often arrives before there is time to render the skeleton.
            _inspectorPostSkeletonTimer ??= new(TimeSpan.FromMilliseconds(InspectorPostSkeletonDelayMs),
                DispatcherPriority.Background, (sender, _) =>
                {
                    ((DispatcherTimer)sender!).Stop();
                    if (_isClosing || !InspectorPostBody.IsEffectivelyVisible || _inspectorPostNoticeKey != "detail.postsLoading") return;
                    InspectorPostLoading.ItemsSource ??= new[] { 0, 1, 2, 3 };
                    InspectorPostLoading.IsVisible = true;
                });
            _inspectorPostSkeletonTimer.Start();
        }
        else
        {
            _inspectorPostSkeletonTimer?.Stop();
            InspectorPostLoading.IsVisible = false;
        }
        // The live notice continues to announce the wait to assistive technology.
        InspectorPostNotice.Classes.Set("visually-hidden", loading);
        MoveInspectorControl(InspectorPostNotice, key == "detail.openingPostUnavailable" ? InspectorPostListHost : InspectorPostBody);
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
        CancelInspectorPostVisit();
        InspectorRecentList.SetDecodePaused(true);
        SetInspectorSplitPaused(true);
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
        if (InspectorQuotePreview.ShowsMedia) InspectorQuotePreview.Hide();
        CancelInspectorOpeningGallery();
        CancelInspectorPostMediaRead();
        InspectorRecentList.SetThumbnails(null);
        ClearInspectorSplitMedia();
    }

    private void SaveInspectorPostPlacement()
    {
        if (_inspectorPostResult is { } result)
            _inspectorPostPlacements[result.Stamp.Capture.Thread] = InspectorRecentList.SavePostPlacement();
    }

    private void ReleaseLargeInspectorProjection()
    {
        long limit = _config.ReaderProjectionMiB * 1048576L;
        if (_inspectorPostResult is { } result && ReaderProjectionMemory.Estimate(result.Thread) > limit) ClearInspectorPosts();
        if (_inspectorMediaEntries.Length * 768L
            + _inspectorMediaEntries.Select(entry => entry.Manifest).Distinct().Sum(manifest => manifest.Count * 384L) > limit)
            ClearInspectorMedia();
    }

    private void ClearInspectorPosts()
    {
        SaveInspectorPostPlacement();
        PauseInspectorPosts();
        ClearInspectorPostMedia();
        if (_inspectorPostStamp == null && _inspectorPostResult == null && _inspectorPostNoticeKey == null) return;
        _inspectorPostStamp = null;
        _inspectorPostResult = null;
        _inspectorRequestedPostMedia = null;
        InspectorRecentPosts.IsVisible = false;
        UpdateInspectorPostFilterSegments(0, 0);
        InspectorRecentList.SetPosts(null);
        (InspectorRecentList.Scroll as ScrollViewer)?.ScrollToHome();
        SetInspectorPostNotice(null);
    }

    private bool CanActivateInspectorPost(InspectorPostStamp stamp) => _inspectorPostsWanted
        && _inspectorPostStamp == stamp && _inspectorPostResult?.Stamp == stamp && InspectorPostSettingsCurrent(stamp)
        && AllowsInspectorThread(stamp.Capture.Thread)
        && _inspectorRequestedPostMedia is { } media && CanActivateInspectorThread(media);

    private bool InspectorPostSettingsCurrent(InspectorPostStamp stamp) =>
        ReferenceEquals(stamp.Filters, InspectorPostFilters) && stamp.MediaOnly == InspectorMediaOnly
        && stamp.Spoilers == ReaderSettingsPreferences.Spoilers(_config)
        && InspectorPostFiltersReady;

    private async Task<bool> OpenInspectorPostAsync(string post, Control origin)
    {
        if (_inspectorPostStamp is not { } stamp || !CanActivateInspectorPost(stamp)
            || _inspectorPostResult is not { } result) return false;
        // A point projection holds only the shown posts: the reader (and a quote to any post) needs the complete thread.
        ArchivedThreadView? thread = result.Complete ? result.Thread : await ReadInspectorCompleteThreadAsync(InspectorPostVisitToken);
        if (thread == null || !ReferenceEquals(_inspectorPostResult, result) || !CanActivateInspectorPost(stamp)
            || !InspectorPostProjection.IsShown(result.Complete ? result.Verdicts : null, thread.FindPostIndex(post))) return false;
        return await OpenInspectorReaderAtAsync(thread, post, origin, () => InspectorPostSettingsCurrent(stamp));
    }

    private async Task<bool> OpenInspectorReaderAtAsync(ArchivedThreadView thread, string post, Control origin, Func<bool> filtersCurrent)
    {
        if (CaptureDownloadMenu(false) is not { } target) return false;
        return await ArchivePage.OpenReaderAtPostAsync(thread, post, () =>
        {
            OpenLargeReader(origin, target.Scope);
            return _largeReaderOpen;
        }, filtersCurrent);
    }

    private void OnInspectorReplyQuoteInvoked(ReaderQuoteInvokedEventArgs e, ListBoxItem origin)
    {
        e.Handled = true;
        InspectorQuotePreview.Hide();
        InspectorQuoteRoute route = InspectorQuoteTargets.Route(e.Quote);
        if (route == InspectorQuoteRoute.Dead || e.Quote.Quote.Target is not { } target || origin.DataContext is not InspectorRecentPost reply
            || _inspectorPostStamp is not { } stamp || !CanActivateInspectorPost(stamp)) return;
        if (route == InspectorQuoteRoute.Inline)
        {
            if (InspectorRecentList.TryRevealPost(target.PostId)) InspectorRecentList.FocusPosts();
            else
                OpenActions.Start(() => OpenInspectorPostAsync(target.PostId, origin), "inspector.read-quote");
            return;
        }
        OpenActions.Start(async () =>
        {
            if (await OpenInspectorPostAsync(reply.Id, origin)) await ArchivePage.NavigateQuoteAsync(e.Quote, reveal: false);
        }, "inspector.read-quote");
    }

    private CancellationToken InspectorPostVisitToken => (_inspectorPostVisit ??= new CancellationTokenSource()).Token;

    private void CancelInspectorPostVisit()
    {
        InspectorQuotePreview?.Hide();
        _inspectorPostVisit?.Cancel();
        _inspectorPostVisit?.Dispose();
        _inspectorPostVisit = null;
    }

    private bool CurrentInspectorPost(InspectorPostRead result, CancellationToken token) =>
        !token.IsCancellationRequested && CanShowInspectorPreviews() && _inspectorPostsWanted
        && ReferenceEquals(_inspectorPostResult, result) && result.Stamp == _inspectorPostStamp
        && InspectorPostSettingsCurrent(result.Stamp) && AllowsInspectorThread(result.Stamp.Capture.Thread);

    private async Task<InspectorReplyList?> ReadInspectorRepliesAsync(InspectorPostRead result, string postId,
        int limit, CancellationToken token)
    {
        if (!CurrentInspectorPost(result, token) || _inspectorRequestedPostMedia is not { } media) return null;
        long generation = InspectorReads.Select(media);
        try
        {
            ArchivedThreadView? thread = result.Complete ? result.Thread : await ReadInspectorCompleteThreadAsync(token);
            if (thread == null || !CurrentInspectorPost(result, token)) return null;
            ReaderQuoteGraph graph = await InspectorReads.ReadQuoteGraphAsync(generation, thread, token);
            return await Task.Run(() => InspectorQuoteTargets.Replies(thread, graph,
                result.Complete ? result.Verdicts : null, postId, limit, token, result.Stamp.Spoilers, result.Stamp.DateStyle), token);
        }
        catch (OperationCanceledException) { return null; }
    }

    private async Task LoadInspectorRepliesAsync(string postId)
    {
        if (_inspectorPostResult is not { } result || !InspectorPostBody.IsVisible || !InspectorRecentList.CanShowReplies(postId)) return;
        CancellationToken token = InspectorPostVisitToken;
        InspectorReplyList? replies = await ReadInspectorRepliesAsync(result, postId, _config.InspectorReplyRefs, token);
        if (replies != null && CurrentInspectorPost(result, token) && InspectorPostBody.IsVisible)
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
        CancellationToken token = InspectorPostVisitToken;
        ArchivedThreadView? thread = result.Complete ? result.Thread : await ReadInspectorCompleteThreadAsync(token);
        if (thread == null || !CurrentInspectorPost(result, token)) return;
        ReaderPostVerdict[]? verdicts = result.Complete ? result.Verdicts : null;
        InspectorNestedPost? nested = await Task.Run(() =>
            InspectorPostProjection.BuildNested(thread, verdicts, targetId, result.Stamp.DateStyle), token);
        if (!CurrentInspectorPost(result, token) || !InspectorPostBody.IsVisible || !InspectorRecentList.IsPostExpanded(hostId)) return;
        if (nested == null) await OpenInspectorPostAsync(targetId, origin);
        else InspectorRecentList.SetNested(hostId, nested);
    }

    private void OnInspectorQuoteHovered(ReaderQuoteHoverEventArgs e, Control anchor)
    {
        e.Handled = true;
        RequestInspectorQuotePreview(e.Quote, anchor, e.Area);
    }

    private void OnInspectorReplyHovered(string? id, Control anchor)
    {
        if (id == null) { InspectorQuotePreview.Leave(anchor); return; }
        if (_inspectorPostResult is not { } result) return;
        ArchivePostId post = new(result.Stamp.Capture.Thread, id);
        RequestInspectorQuotePreview(new ArchiveQuoteRow(new ArchiveQuote(post, post, ">>" + id, null)), anchor, default);
    }

    private void RequestInspectorQuotePreview(ArchiveQuoteRow? quote, Control anchor, Rect area)
    {
        if (quote == null) { InspectorQuotePreview.Leave(anchor); return; }
        if (_inspectorPostResult is not { } result || !InspectorPostBody.IsVisible) return;
        int lines = ReaderDisplayLimits.ClampPreviewLines(_config.ReaderPreviewLines);
        TimeSpan delay = TimeSpan.FromMilliseconds(ReaderDisplayLimits.ClampPreviewDelay(_config.ReaderPreviewDelayMs));
        InspectorQuotePreview.Request(anchor, area, delay, lines,
            token => ReadInspectorQuotePreviewAsync(quote, result, lines, token));
    }

    private async Task<MiniReaderQuoteContent?> ReadInspectorQuotePreviewAsync(ArchiveQuoteRow quote, InspectorPostRead result,
        int lines, CancellationToken token)
    {
        bool Current() => CurrentInspectorPost(result, token) && InspectorPostBody.IsVisible;
        if (!Current()) return null;
        if (quote.Quote.Target is not { } target)
            return MiniReaderQuoteContent.Note(quote, quote.Quote.IsExternal ? "archive.quoteExternal" : "archive.quoteUnresolved");
        if (!AllowsInspectorThread(target.Thread)) return null;

        bool sameThread = target.Thread == result.Stamp.Capture.Thread;
        ArchivedThreadView? thread = result.Thread;
        if (!sameThread) thread = await ReadInspectorArchiveThreadAsync(target.Thread, token);
        else if (!result.Complete && thread.FindPostIndex(target.PostId) < 0)
            thread = await ReadInspectorCompleteThreadAsync(token);
        if (!Current() || !AllowsInspectorThread(target.Thread)) return null;
        if (thread == null) return MiniReaderQuoteContent.Note(quote, "archive.quoteMissingThread");
        int index = thread.FindPostIndex(target.PostId);
        if (index < 0) return MiniReaderQuoteContent.Note(quote, "archive.quoteMissingPost");

        ReaderPostVerdict[]? verdicts = sameThread ? result.Verdicts : await Task.Run(() =>
            InspectorPostProjection.Classify(thread, result.Stamp.Filters, token, result.Stamp.MediaOnly), token);
        if (!Current() || !AllowsInspectorThread(target.Thread)) return null;
        if (!InspectorPostProjection.IsShown(verdicts, index))
            return MiniReaderQuoteContent.Note(quote, "postFilter.previewNote");

        CapturedPost post = thread.Posts[index];
        ArchiveAttachmentRow? medium = !InspectorHidesMedia && AllowsInspectorPixels(target.Thread)
            && QuotePreviewMediaRules.FirstMedium(post.Attachments) is { } first
            ? MiniReaderQuoteContent.SavedMedium(thread, post, first, InspectorRecentList.PreviewGate,
                mediaToken => ReadManifests(thread, mediaToken),
                verdicts?.All(verdict => verdict.Visibility == ReaderPostVisibility.Shown) != false)
            : null;
        return MiniReaderQuoteContent.FromPost(thread, post, lines, result.Stamp.DateStyle, result.Stamp.Spoilers, medium);

        Task<InspectorManifestSet> ReadManifests(ArchivedThreadView view, CancellationToken mediaToken)
        {
            if (sameThread && _inspectorRequestedPostMedia is { } media)
                return InspectorReads.ReadManifestsAsync(InspectorReads.Select(media), media,
                    view.MediaDirectories, view.ProfileDirectory, mediaToken);
            return InspectorThreadReads.ReadManifestSetAsync(view.MediaDirectories, view.ProfileDirectory,
                (directory, _, ct) => _session.OpenMediaManifestAsync(directory, ct), mediaToken);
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

    // Open the thread gallery at the image requested by the Mini-Reader.
    private async Task OpenInspectorGalleryAsync(GalleryEntry entry, Control origin)
    {
        if (InspectorHidesMedia || _inspectorPostStamp is not { } stamp || !CanActivateInspectorPost(stamp)
            || _inspectorPostResult is not { } result || _inspectorOpeningGalleryRequest != null) return;
        using CancellationTokenSource request = new();
        _inspectorOpeningGalleryRequest = request;
        CancellationToken token = request.Token;
        bool Current() => !token.IsCancellationRequested && !InspectorHidesMedia
            && AllowsInspectorPixels(stamp.Capture.Thread) && CanActivateInspectorPost(stamp);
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
            if (!Array.Exists(entries, item => item.EntryKey == entry.EntryKey))
            {
                int index = Array.FindIndex(entries, item => item.SavedVersionFor(entry.EntryKey) != null);
                if (index >= 0 && entries[index].SavedVersionFor(entry.EntryKey) is { } version)
                    entries[index] = entries[index].WithSavedVersion(version);
            }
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
