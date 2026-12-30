using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan;

public partial class MainWindow
{
    private readonly PlaybackArbitrationGate _playbackGate;
    private GalleryViewer? _gallery;
    private Task _galleryCleanupTask = Task.CompletedTask;
    // Only actual stop/detach drains own native input/drawable lifetime; preference failures do not.
    private Task _galleryNativeCleanupTask = Task.CompletedTask;
    private void TrackNativeGalleryCleanup(Task task)
    {
        _galleryNativeCleanupTask = _galleryNativeCleanupTask.IsCompletedSuccessfully
            ? task : Task.WhenAll(_galleryNativeCleanupTask, task);
        TrackGalleryCleanup(task);
    }
    internal Task GalleryCleanupTask => _galleryCleanupTask;
    private void TrackGalleryCleanup(Task task) => _galleryCleanupTask = _galleryCleanupTask.IsCompletedSuccessfully
        ? task : Task.WhenAll(_galleryCleanupTask, task);
    private CancellationTokenSource? _galleryCancellation;
    private IReadOnlyList<ResourceId> _galleryThreads = Array.Empty<ResourceId>();
    private List<GalleryEntry> _galleryEntries = new();
    private ThreadGalleryPositions? _galleryThreadPositions;
    private long _galleryAssociationsRevision;
    private int _galleryThreadIndex;
    private int _galleryIndex;
    private int _galleryRequest;
    private Control? _galleryOrigin;
    private Action? _galleryRestoreOrigin;
    private Action? _galleryCompleted;
    private GalleryEntryKey? _galleryStart;
    private bool _galleryStartMissing;
    private bool _galleryAllVersions;
    private int _galleryResolvingRequest = -1;
    private bool _galleryResultsScope, _galleryProviderScope;
    private readonly List<string> _galleryWarnings = new();
    private bool _gallerySuspended;
    // True while the gallery overlay actually covers the shell content (open, visible, not suspended for the reader).
    private bool _galleryCoversWorkspace;
    private readonly ReaderGalleryAdornerCoverage _galleryReaderAdorners = new();
    private bool _sessionDirtyWhileCovered;
    private bool _galleryVisitedReader;
    private bool _galleryReaderOrigin;
    private bool _galleryLargeReaderOrigin;
    private GalleryViewerState? _galleryReturnState;
    private WorkspacePage _galleryOriginPage;
    // F4/F7: where a gallery opened on the Media page closes back to (selection, view, the opened tile), taken while the page is still in front.
    private MediaLibraryReturnPoint? _galleryMediaReturn;

    // Direct archive list/media-menu delegates share the same contract as the specialized wrappers.
    // Downloads, Favorites and Media retain their existing independent entry contracts.
    private Func<bool>? ArchiveGalleryHandoffGuard() => _selectedPage == WorkspacePage.Archive || _largeReaderOpen
        ? _archivePage?.CaptureGalleryHandoffGuard() : null;

    // A revoked Archive handoff can retain its guard until native cleanup drains.
    // Like the fallback guard, it belongs to Archive/reader requests, not independent Downloads opens.
    private Func<bool>? ArchiveReaderMediaActivationGuard() => _selectedPage == WorkspacePage.Archive || _largeReaderOpen
        ? _archivePage?.ReaderMediaActivationGuard : null;

    internal async Task OpenGalleryAsync(ResourceId id, GalleryEntryKey? start = null, Control? origin = null,
        Func<bool>? stillRequested = null)
    {
        Func<bool>? activationRequest = ArchiveReaderMediaActivationGuard();
        Func<bool>? readerRequest = stillRequested ?? activationRequest ?? ArchiveGalleryHandoffGuard();
        if (readerRequest?.Invoke() == false) return;
        if (activationRequest == null && _gallerySuspended && _largeReaderOpen && start != null)
        {
            int existing = _galleryEntries.FindIndex(entry => entry.EntryKey == start);
            if (existing >= 0)
            {
                _galleryIndex = existing;
                await ShowGalleryEntryAsync();
                if (readerRequest?.Invoke() == false) return;
                ReturnToGallery();
                return;
            }
        }
        _galleryStart = start;
        _galleryAllVersions = start != null;
        await StartGalleryAsync(Array.AsReadOnly(new[] { id }), origin, stillRequested: readerRequest);
    }

    internal async Task<IReadOnlyList<GalleryEntry>?> OpenMediaGalleryAsync(IReadOnlyList<GalleryEntry> entries, GalleryEntryKey start, Control? origin = null,
        Func<bool>? stillRequested = null, ThreadMediaPositions? threadMedia = null, ThreadGalleryPositions? threadPositions = null,
        bool startAtFirstAllowed = false, int? stampScopeTotal = null, bool protectWatcherPreviews = false)
    {
        stillRequested ??= _archivePage?.GallerySelectionGuard ?? ArchiveGalleryHandoffGuard();
        if (stillRequested?.Invoke() == false) return null;
        bool checkLocalContent = entries.Any(entry => BooruMediaIdentity.IsBooruThread(entry.Key.Thread));
        GalleryContentSnapshot? content = checkLocalContent ? await LoadGalleryContentAsync(stillRequested) : null;
        if (checkLocalContent && (content is null || stillRequested?.Invoke() == false)) return null;
        IReadOnlyList<GalleryEntry> visible = MediaLibraryView.VisibleGalleryEntries(entries, content?.Boundary);
        if (checkLocalContent && !visible.Any(entry => entry.EntryKey == start))
        {
            if (!startAtFirstAllowed || visible.Count == 0) return null;
            start = visible[0].EntryKey;
        }
        _galleryStart = null;
        _galleryAllVersions = true;
        // StartGalleryAsync rechecks this after retiring native media, alongside its own request revision.
        GalleryViewer? opened = await StartGalleryAsync(Array.Empty<ResourceId>(), origin, visible, start, stillRequested: stillRequested,
            threadPositions: visible.Count != entries.Count ? null
                : threadPositions ?? (threadMedia == null ? null : ThreadGalleryPositions.Create(threadMedia, visible, capturedOrder: false)),
            content: content, stampOmittedEntries: entries.Count - visible.Count, stampScopeTotal: stampScopeTotal,
            protectWatcherPreviews: protectWatcherPreviews);
        if (opened == null || !ReferenceEquals(_gallery, opened)) return null;
        return _galleryEntries.Count == visible.Count ? visible : _galleryEntries.ToArray();
    }

    private async Task OpenFavoritesGalleryAsync(IReadOnlyList<GalleryEntry> entries, GalleryEntryKey start, Action completed)
    {
        if (await OpenMediaGalleryAsync(entries, start) != null) _galleryCompleted = completed;
        else if (!_isClosing) completed();
    }

    internal Task OpenSearchGalleryAsync(ArchiveThreadQuery query, int workFilter = 0, Control? origin = null) =>
        OpenSearchGalleryAsync(ArchiveSearchRequest.Create(ArchiveSearchSpec.FromLegacy(query, MeowChan.ArchivePage.WorkChoice(workFilter))), workFilter, origin);

    internal async Task OpenSearchGalleryAsync(ArchiveSearchRequest query, int workFilter = 0, Control? origin = null)
    {
        Func<bool>? stillRequested = _archivePage?.GallerySelectionGuard ?? ArchiveGalleryHandoffGuard();
        if (stillRequested?.Invoke() == false) return;
        // Freeze the work projection with the query before asynchronous selection begins.
        IReadOnlySet<string>? eligibleUrls = MeowChan.ArchivePage.CaptureExportWorkUrls(workFilter, _session.GetThreadWorkSnapshots());
        _galleryStart = null;
        _galleryAllVersions = false;
        await StartGalleryAsync(Array.Empty<ResourceId>(), origin, selectThreads: async token =>
        {
            await using ArchiveReader reader = await _session.OpenArchiveReaderAsync(token);
            return await MeowChan.ArchivePage.ResolveExportResultIdsAsync(reader, query, eligibleUrls, token);
        }, stillRequested: stillRequested);
    }

    internal GalleryReturnTarget GalleryReturnTargetFor(Control? origin, bool readerOrigin, WorkspacePage originPage) =>
        // Reader-origin is authoritative: a stale or reused media control must never relabel a reader gallery.
        readerOrigin ? GalleryReturnTarget.Thread
        : originPage == WorkspacePage.Media || origin != null && ReferenceEquals(origin, _mediaPage?.Grid)
            ? GalleryReturnTarget.Media
        : originPage switch
        {
            WorkspacePage.Archive => GalleryReturnTarget.Archive,
            WorkspacePage.Downloads => GalleryReturnTarget.Downloads,
            WorkspacePage.Media => GalleryReturnTarget.Media,
            // QW6: the queue walk started on the Tagging page (its "Start/Continue" button, a row's "Continue here") returns there.
            WorkspacePage.Tagging => GalleryReturnTarget.Tagging,
            _ => GalleryReturnTarget.None
        };

    private async Task<GalleryViewer?> StartGalleryAsync(IReadOnlyList<ResourceId> ids, Control? origin,
        IReadOnlyList<GalleryEntry>? frozenEntries = null, GalleryEntryKey? entryStart = null,
        Func<CancellationToken, Task<IReadOnlyList<ResourceId>>>? selectThreads = null, Func<bool>? stillRequested = null,
        ThreadGalleryPositions? threadPositions = null, GalleryContentSnapshot? content = null, int stampOmittedEntries = 0,
        int? stampScopeTotal = null, bool protectWatcherPreviews = false)
    {
        if (stillRequested?.Invoke() == false || _archivePage?.IsArchiveCleanupOpen == true) return null;
        long claim = 0;
        try
        {
            await _playbackGate.EnterGalleryAsync(() => Task.WhenAll(
                ReleaseInspectorVideosAsync(),
                _archivePage?.ReleaseInlineVideos() ?? Task.CompletedTask,
                _mediaPage?.ReleasePanelVideos() ?? Task.CompletedTask,
                _taggingPage?.ReleasePanelVideos() ?? Task.CompletedTask,
                _booruPage?.View.ReleasePlaybackForGalleryAsync() ?? Task.CompletedTask), out claim);
            return await StartClaimedGalleryAsync(claim, ids, origin, frozenEntries, entryStart, selectThreads,
                stillRequested, threadPositions, content, stampOmittedEntries, stampScopeTotal, protectWatcherPreviews);
        }
        finally
        {
            // An existing viewer keeps playback. A superseding start has its own claim.
            if (_gallery == null && claim != 0) _playbackGate.ExitGallery(claim);
            // A gallery that rests behind the reader does not play: an aborted new start must give the playback back to the reader
            // (after the resting gallery's native stop), or the reader's videos stay locked until the gallery returns.
            else if (_gallery is { } resting && _gallerySuspended && claim != 0)
            {
                long ownClaim = claim;
                StartPlaybackReleaseAfterStop(_galleryNativeCleanupTask, () => { }, () => ReleaseStillWanted(resting),
                    () => _playbackGate.ExitGallery(ownClaim));
            }
        }
    }

    private async Task<GalleryViewer?> StartClaimedGalleryAsync(long claim, IReadOnlyList<ResourceId> ids, Control? origin,
        IReadOnlyList<GalleryEntry>? frozenEntries, GalleryEntryKey? entryStart,
        Func<CancellationToken, Task<IReadOnlyList<ResourceId>>>? selectThreads, Func<bool>? stillRequested,
        ThreadGalleryPositions? threadPositions, GalleryContentSnapshot? content, int stampOmittedEntries, int? stampScopeTotal,
        bool protectWatcherPreviews)
    {
        bool Current() => !_isClosing && _playbackGate.IsCurrentGalleryClaim(claim)
            && _archivePage?.IsArchiveCleanupOpen != true && stillRequested?.Invoke() != false;
        if (!Current()) return null;
        bool largeReaderOrigin = _largeReaderOpen;
        bool readerOrigin = largeReaderOrigin && ArchivePage.ReaderShowsPosts;
        WorkspacePage originPage = _selectedPage;
        // Retiring the previous viewer is an internal handoff, not a user cancellation.
        // Navigation/explicit close still invalidate the page request while cleanup is held.
        CloseGalleryCore(restoreOrigin: false, cancelPendingOpen: false);
        int request = ++_galleryRequest;
        // Keep a retiring video's native drawable attached until VLC has
        // stopped. A new viewer must not replace that host prematurely.
        await _galleryCleanupTask;
        if (request != _galleryRequest || !Current()) return null;
        bool checkLocalContent = content is not null;
        if (content is not null && content.Generation != GalleryContentGeneration())
        {
            content = await LoadGalleryContentAsync(() => request == _galleryRequest && Current());
            if (request != _galleryRequest || !Current() || content is null
                || frozenEntries?.All(content.Allows) == false) return null;
        }
        Volatile.Write(ref _galleryContent, content);
        _galleryOrigin = origin;
        _galleryOriginPage = originPage;
        _galleryMediaReturn = CaptureGalleryMediaReturn(GalleryReturnTargetFor(origin, readerOrigin, originPage));
        _galleryReaderOrigin = readerOrigin;
        _galleryLargeReaderOrigin = largeReaderOrigin;
        // A results gallery returns keyboard focus to the list, even with an embedded reader beside it.
        _galleryRestoreOrigin = _archivePage?.CaptureGalleryOrigin(restoreReaderFocus: selectThreads == null);
        _galleryVisitedReader = false;
        _galleryThreads = ids;
        _galleryResultsScope = selectThreads != null;
        _galleryWarnings.Clear();
        _galleryThreadIndex = 0;
        _galleryIndex = 0;
        _galleryEntries.Clear();
        _galleryThreadPositions = threadPositions;
        ++_galleryAssociationsRevision;
        _galleryStartMissing = false;
        if (frozenEntries != null)
        {
            _galleryEntries.AddRange(frozenEntries);
            int start = _galleryEntries.FindIndex(entry => entry.EntryKey == entryStart);
            if (entryStart != null && start < 0) _galleryStartMissing = true;
            _galleryIndex = Math.Max(0, start);
        }
        _galleryCancellation = new CancellationTokenSource();
        // The new viewer reads these sources on first selection. A session publication
        // with the same snapshots must not start another read for it.
        _galleryMetadataSources = CurrentFilmstripFlagSources();
        // The gallery's way back names where closing returns to: the Medien grid (CloseGallery focuses the tile), the thread
        // in the reader, or the Archive/Downloads list it was opened from.
        _gallery = new GalleryViewer
        {
            ReturnTarget = GalleryReturnTargetFor(origin, readerOrigin, originPage),
            OpenViewSettings = () =>
            {
                CloseGallery(restoreOrigin: false);
                ShowSettingsAt(nameof(Config.GalleryPlaybackMode));
            },
            PosterCacheDirectory = Path.Combine(_session.ProfileDirectory, "cache", "video-posters-v1"),
            FileMetadata = _session.GalleryFileMetadata,
            VideoDecoding = _session.VideoDecoding,
            ReadMediaDetails = ReadGalleryMediaDetailsAsync,
            RatingWriteState = GalleryRatingWriteState,
            FavoriteState = entry => (_session.IsFavorite(entry),
                _favoriteChanges.IsPending(FavoriteAssetKey.From(entry.Key.Thread, entry.Asset))),
            ReadMediaMenuBooruCatalog = _session.ReadBooruCatalog,
            ReadMediaMenuOwnTags = entry => MediaSourceMenu.OwnTags(_session.GetPublishedPrivateTagSnapshot().Snapshot, MediaTagSubjects.Of(entry)),
            ThreadPositions = threadPositions,
            AllowsMedia = checkLocalContent ? AllowsLocalGalleryEntry : null,
            AllowsStampWrite = checkLocalContent ? AllowsLocalGalleryStampWrite : null,
            StampOmittedEntries = stampOmittedEntries,
            StampScopeTotal = stampScopeTotal,
            ProtectWatcherPreviews = protectWatcherPreviews,
            SuppressBackdropForMedia = entry => _session.LocalMediaContent.PreviewPrivacyEnabled
                && MeowChan.Gallery.BooruMediaIdentity.IsProviderNamespace(entry.Key.Thread),
            PostSectionPreferences = _config.GallerySections ?? new(),
            SavePostSectionPreferences = preferences => OpenActions.Start(
                () => _session.SaveViewPreferencesAsync(config => config.GallerySections = preferences), "gallery.media.sections"),
            ReadPostSectionSpoilers = () => ReaderSettingsPreferences.Spoilers(_config),
            GalleryPostReader = new(_session.OpenArchiveReaderAsync, _session.OpenMediaManifestAsync, AllowsInspectorThread),
            GalleryPostReadingOptions = CurrentMediaPostReadingOptions,
            GalleryPostPrivacy = LocalMediaPreviewPrivacy.For(LocalPreviewArea.GalleryFilmstrip),
            GalleryPostPixelsAllowed = AllowsInspectorPixels,
            GalleryReplyReadRequested = capture => OpenActions.Start(() => ReadGalleryReplyAsync(capture), "gallery.readReply"),
            GalleryReplyMediaRequested = entry => OpenActions.Start(() => ShowGalleryReplyMediaAsync(entry), "gallery.replyMedia")
        };
        _gallery.Filmstrip.AllowsMedia = _gallery.AllowsMedia;
        _gallery.ConfigureFilmstripLocalPreview(LocalMediaPreviewPrivacy.For(LocalPreviewArea.GalleryFilmstrip));
        if (_selectedPage != WorkspacePage.Booru)
        {
            GalleryViewer albumOwner = _gallery;
            albumOwner.AddGalleryEntryToAlbum = entry => OpenAlbumForGalleryDragAsync(albumOwner, entry);
            albumOwner.CheckGalleryEntryInCollection = entry => OpenCollectionForGalleryDragAsync(albumOwner, entry);
        }
        SetBooruFilmstripPreviewPolicy(_session.CreateLocalBooruPreviewPolicy());
        ConfigureGalleryScrubPreview();
        _gallery.ApplyWorkView(ConfiguredWorkView); // WV4: the toolbar and "More" of the gallery follow the window's work view
        UpdateMediaReturn(); // the gallery owns the way back while it is open
        GalleryViewer diagnosticOwner = _gallery;
        _gallery.DiagnosticNotice += notice =>
        {
            if (_isClosing || !ReferenceEquals(_gallery, diagnosticOwner)) return;
            string context = notice.Entry is { } entry
                ? entry.Key.Thread.Source + "/" + entry.Key.Thread.Board + "/" + entry.Key.Thread.Thread + "/" + entry.Asset.AssetId
                : "gallery";
            context += "@" + notice.Revision;
            _feedback.Record(notice.Operation == "source-warning" ? FeedbackCategory.Warning : FeedbackCategory.Error,
                "gallery." + notice.Operation, context, notice.Message, faultKey: "gallery." + notice.Operation);
        };
        _gallery.SetPosition(string.Empty, false, false);
        ApplyGalleryPreferences();
        AttachGalleryMediaAccent(_gallery);
        WireGalleryActions();
        _gallery.FullscreenRequested += ToggleFullscreen;
        _gallery.ShortcutHelpRequested += context => { if (!_isClosing) ShowShellHelp(context); };
        _gallery.ShellKeyRequested += OnShellKeyDown;
        GalleryViewer preferenceOwner = _gallery;
        _gallery.ContextOpenChanged += open =>
        { if (ReferenceEquals(_gallery, preferenceOwner) && !_isClosing) QueueGalleryPreference(open, null); };
        _gallery.PanelWidthChanged += width =>
        { if (ReferenceEquals(_gallery, preferenceOwner) && !_isClosing) QueueGalleryPanelWidth(width); };
        _gallery.ThreadDockExpandedChanged += expanded =>
        { if (ReferenceEquals(_gallery, preferenceOwner) && !_isClosing) QueueGalleryThreadDock(expanded); };
        _gallery.VideoVolumeChanged += volume =>
        { if (ReferenceEquals(_gallery, preferenceOwner) && !_isClosing) QueueGalleryPreference(null, volume); };
        _gallery.SlideshowPresentationChanged += () =>
        { if (ReferenceEquals(_gallery, preferenceOwner) && !_isClosing) UpdateMediaFocusChrome(); };
        _gallery.PlaybackPreferencesChanged += preferences =>
        { if (ReferenceEquals(_gallery, preferenceOwner) && !_isClosing) QueueGalleryPlaybackPreference(preferences); };
        _gallery.FitModeChanged += mode =>
        { if (ReferenceEquals(_gallery, preferenceOwner) && !_isClosing) QueueGalleryFitMode(mode); };
        _gallery.FitEnlargementChanged += (limited, percent) =>
        { if (ReferenceEquals(_gallery, preferenceOwner) && !_isClosing) QueueGalleryFitEnlargement(limited, percent); };
        _gallery.WheelModeChanged += mode => OnGalleryWheelModeChanged(preferenceOwner, mode);
        _gallery.BackgroundChanged += mode => OnGalleryBackgroundChanged(preferenceOwner, mode);
        _gallery.LayoutChoiceChanged += (mode, choice) => OnGalleryLayoutChoiceChanged(preferenceOwner, mode, choice);
        _gallery.LayoutResetPerformed += (mode, previous) => OnGalleryLayoutReset(preferenceOwner, mode, previous);
        _gallery.CloseRequested += () => CloseGallery();
        _gallery.TaggingModeRequested += tag => { if (ReferenceEquals(_gallery, preferenceOwner)) SwitchGalleryTagging(tag); };
        // Open actions nobody awaits (interaction audit): a failure is logged and shown, never an unobserved task (OpenActions).
        _gallery.ReadPostsRequested += () => OpenActions.Start(ReadEmptyGalleryPostsAsync, "gallery.readPosts");
        _gallery.MoveRequested += delta => OpenActions.Start(() => MoveGalleryAsync(delta), "gallery.move");
        _gallery.BoundaryMoveRequested += last => OpenActions.Start(() => MoveGalleryToBoundaryAsync(last), "gallery.boundary");
        _gallery.RetryMediaRequested += () => OpenActions.Start(ShowGalleryEntryAsync, "gallery.retry");
        _gallery.LoadMoreRequested += () => OpenActions.Start(
            () => ResolveNextGalleryEntryAsync(_galleryRequest, _galleryEntries.Count), "gallery.loadMore");
        _gallery.ReadPostRequested += entry => OpenActions.Start(() => ReadGalleryPostAsync(entry), "gallery.readPost");
        _gallery.QuoteRequested += quote => OpenActions.Start(() => ReadGalleryQuoteAsync(quote), "gallery.readQuote");
        _gallery.AssociationRequested += entry =>
        {
            int position = _galleryEntries.FindIndex(item => item.EntryKey == entry.EntryKey);
            if (position < 0 || _gallery is not { } gallery) return;
            _galleryIndex = position;
            UpdateGalleryPosition();
            PresentGalleryEntryScope(gallery, entry);
        };
        _gallery.SavedVersionRequested += (previous, version) =>
        {
            if (!ReferenceEquals(_gallery, preferenceOwner) || _gallerySuspended
                || _galleryIndex >= _galleryEntries.Count || _galleryEntries[_galleryIndex].EntryKey != previous.EntryKey
                || !AllowsLocalGalleryEntry(version)) return;
            _galleryEntries[_galleryIndex] = version;
            ++_galleryAssociationsRevision;
            OpenActions.Start(ShowGalleryEntryAsync, "gallery.saved-version");
        };
        ContentControl host = GalleryHost;
        IInputElement? originFocus = FocusManager?.GetFocusedElement();
        host.Content = _gallery;
        host.IsVisible = true;
        HideFeedbackForGallery();
        UpdateGalleryPresentation();
        UpdateGalleryInteractionAvailability();
        preferenceOwner.RequestEntryFocus(originFocus, waitForSelection: true);
        UpdateGalleryScope();
        if (selectThreads != null)
        {
            CancellationToken token = _galleryCancellation.Token;
            GalleryViewer resolvingViewer = _gallery;
            int mediaGeneration = resolvingViewer.MediaRequestGeneration;
            _gallery.SetLoadingNotice(Texts.T("gallery.loading"));
            try
            {
                IReadOnlyList<ResourceId> selected = await Task.Run(() => selectThreads(token), token);
                if (request != _galleryRequest || token.IsCancellationRequested || _gallery == null
                    || _archivePage?.IsArchiveCleanupOpen == true) return null;
                _galleryThreads = selected;
                UpdateGalleryScope();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
            catch (Exception exception)
            {
                if (request == _galleryRequest && ReferenceEquals(_gallery, resolvingViewer))
                {
                    Task failure = resolvingViewer.SetMediaUnavailable(UserFacingError.Report(exception, "Resolving the gallery media"), mediaGeneration);
                    TrackNativeGalleryCleanup(failure);
                    await failure;
                }
                return null;
            }
        }
        if (_galleryStartMissing) _gallery.SetNotice(Texts.T("gallery.selectedUnavailable"));
        else if (_galleryEntries.Count > 0) await ShowGalleryEntryAsync();
        else await ResolveNextGalleryEntryAsync(request, _galleryIndex);
        return preferenceOwner;
    }

    private async Task ResolveNextGalleryEntryAsync(int request, int requestedIndex)
    {
        if (_gallery == null || _galleryCancellation == null || _galleryResolvingRequest == _galleryRequest) return;
        _galleryResolvingRequest = request;
        UpdateGalleryPosition();
        CancellationToken token = _galleryCancellation.Token;
        GalleryViewer resolvingViewer = _gallery;
        int mediaGeneration = resolvingViewer.MediaRequestGeneration;
        bool continuing = resolvingViewer.Filmstrip.CurrentIndex >= 0;
        bool Current() => request == _galleryRequest && !token.IsCancellationRequested && ReferenceEquals(_gallery, resolvingViewer)
            && _archivePage?.IsArchiveCleanupOpen != true;
        try
        {
            while (_galleryThreadIndex < _galleryThreads.Count && _galleryEntries.Count <= requestedIndex)
            {
                token.ThrowIfCancellationRequested();
                ResourceId id = _galleryThreads[_galleryThreadIndex];
                resolvingViewer.SetLoadingNotice(Texts.T(continuing ? "gallery.filmstrip.more" : "gallery.more"));
                bool allVersions = _galleryAllVersions;
                bool singleThread = _galleryThreads.Count == 1;
                ArchivedThreadView? thread;
                await using (ArchiveReader reader = await _session.OpenArchiveReaderAsync(token))
                    thread = await reader.ReadThreadAsync(id, token);
                if (!Current()) return;
                if (thread == null)
                {
                    ++_galleryThreadIndex;
                    continue;
                }
                if (singleThread && thread.MediaPositions.Count > 0)
                    resolvingViewer.SetLoadingNotice(Texts.T("gallery.loading") + " " + Texts.T("thread.media.total", thread.MediaPositions.Count));

                (GalleryThreadResult result, ThreadGalleryPositions? positions) = await Task.Run(async () =>
                {
                    List<MediaAssetSnapshot> manifests = new();
                    List<string> errors = new();
                    Exception? manifestFailure = null;
                    foreach (string directory in thread.MediaDirectories)
                    {
                        token.ThrowIfCancellationRequested();
                        try { manifests.Add(await _session.OpenMediaManifestAsync(directory, token)); }
                        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                        catch (Exception exception)
                        {
                            manifestFailure ??= exception;
                            errors.Add(directory + ": " + exception.Message);
                        }
                    }
                    GalleryThreadResult built = GallerySelection.BuildCancellable(thread, manifests, allVersions,
                        includeOtherMedia: true, token, displaySavedVersions: true);
                    List<GalleryEntry> verified = new();
                    foreach (GalleryEntry entry in built.Entries)
                    {
                        token.ThrowIfCancellationRequested();
                        if (entry.Kind == SavedMediaKind.Other) continue;
                        if (entry.Kind == SavedMediaKind.Video) { verified.Add(entry); continue; }
                        if (KnownImageSuffix(entry.Asset.OriginalFileName ?? entry.Asset.Path)) { verified.Add(entry); continue; }
                        try
                        {
                            if (entry.Asset.Length > Config.MediaDecoderOptions.Current.ImageBytes) continue;
                            await using Stream stream = await entry.Manifest.OpenVerifiedReadAsync(entry.Asset.AssetId, token);
                            GalleryImageDecoder.Inspect(stream);
                            verified.Add(entry);
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                        catch (Exception exception) { errors.Add(entry.Asset.Path + ": " + exception.Message); }
                    }
                    // Keep this thread as the retry target when a manifest failed and nothing usable was found.
                    if (continuing && verified.Count == 0 && manifestFailure != null)
                        throw new IOException("Could not read a media manifest for " + id, manifestFailure);
                    return (new GalleryThreadResult(verified.AsReadOnly(), new List<string>(built.Warnings.Concat(errors))),
                        singleThread ? ThreadGalleryPositions.Create(thread.MediaPositions, verified) : null);
                }, token);
                if (!Current()) return;
                if (_galleryStart is { } requestedStart)
                {
                    int start = -1;
                    for (int i = 0; i < result.Entries.Count; i++)
                    {
                        GalleryEntry entry = result.Entries[i];
                        if (entry.EntryKey == requestedStart) { start = i; break; }
                        if (entry.SavedVersionFor(requestedStart) is not { } selectedVersion) continue;
                        GalleryEntry[] updated = result.Entries.ToArray();
                        updated[i] = entry.WithSavedVersion(selectedVersion);
                        result = result with { Entries = updated };
                        start = i;
                        break;
                    }
                    if (start >= 0) requestedIndex = _galleryEntries.Count + start;
                    else _galleryStartMissing = true;
                    _galleryStart = null;
                }
                _galleryEntries.AddRange(result.Entries);
                ++_galleryThreadIndex;
                _galleryThreadPositions = resolvingViewer.ThreadPositions = positions;
                if (positions != null) UpdateGalleryScope();
                ++_galleryAssociationsRevision;
                _galleryWarnings.AddRange(result.Warnings);
                resolvingViewer.SetWarnings(string.Join(Environment.NewLine, _galleryWarnings.Distinct()));
            }
            if (!Current()) return;
            if (_galleryStartMissing) resolvingViewer.SetNotice(Texts.T("gallery.selectedUnavailable"));
            else if (requestedIndex < _galleryEntries.Count)
            {
                _galleryIndex = requestedIndex;
                await ShowGalleryEntryAsync();
            }
            else
            {
                // A lookahead over image-less threads must keep the last image navigable.
                if (_galleryEntries.Count > 0)
                {
                    await ShowGalleryEntryAsync();
                }
                else
                {
                    string message = Texts.T("gallery.empty");
                    if (_galleryThreadPositions is { } media) message += " " + Texts.T("thread.media.total", media.Count);
                    Task empty = resolvingViewer.SetEmpty(message, _galleryThreads.Count > 0);
                    TrackNativeGalleryCleanup(empty);
                    await empty;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (Current())
            {
                string diagnosis = UserFacingError.Report(exception, "Resolving the gallery media");
                if (continuing && mediaGeneration == resolvingViewer.MediaRequestGeneration)
                    resolvingViewer.ReportGalleryContinuationFailure(diagnosis);
                else
                {
                    Task failure = resolvingViewer.SetMediaUnavailable(diagnosis, mediaGeneration);
                    TrackNativeGalleryCleanup(failure);
                    await failure;
                }
            }
        }
        finally
        {
            if (_galleryResolvingRequest == request)
            {
                _galleryResolvingRequest = -1;
                if (request == _galleryRequest) UpdateGalleryPosition();
            }
        }
    }

    private void UpdateGalleryScope()
    {
        GalleryEntry? first = _galleryEntries.FirstOrDefault();
        ResourceId? thread = first?.Key.Thread ?? _galleryThreads.FirstOrDefault();
        HashSet<BooruPostKey> providerPosts = new();
        if (!_galleryResultsScope)
            foreach (GalleryEntry entry in _galleryEntries)
                if (BooruMediaIdentity.TryGetPostKey(entry.Key.Thread, out var post)) providerPosts.Add(post);
        _galleryProviderScope = providerPosts.Count > 0;
        int threadCount = providerPosts.Count == 0 ? 0 : _galleryEntries.Select(entry => entry.Key.Thread).Distinct().Count();
        // Downloaded provider posts are no chan thread: a window of them is named by its source, a mixed one is a result list.
        string scope = providerPosts.Count > 0
            ? providerPosts.Count == threadCount
                ? BooruText.SavedGalleryScope(providerPosts)
                : Texts.T("gallery.results") + " · " + threadCount + " " + Texts.T("gallery.threads")
            : _galleryResultsScope
            ? Texts.T("gallery.results") + " · " + _galleryThreads.Count + " " + Texts.T("gallery.threads")
            : GallerySourceScope(thread, first?.SourceTitle);
        _gallery?.SetScope(scope + GalleryUnavailableScopeSuffix());
    }

    private void PresentGalleryEntryScope(GalleryViewer viewer, GalleryEntry entry)
    {
        if (!_galleryResultsScope && !_galleryProviderScope && !BooruMediaIdentity.IsBooruThread(entry.Key.Thread))
            viewer.SetScope(GallerySourceScope(entry.Key.Thread, entry.SourceTitle) + GalleryUnavailableScopeSuffix());
    }

    private string GalleryUnavailableScopeSuffix() => _galleryThreadPositions is { Unavailable: > 0 } media
        ? " · " + Texts.T("thread.media.unavailable", media.Unavailable) : string.Empty;

    internal static string GallerySourceScope(ResourceId? thread, string? title)
    {
        if (thread == null) return string.Empty;
        if (MeowChan.FolderSources.FolderSourceIdentity.IsFolderThread(thread))
            return string.IsNullOrWhiteSpace(title) ? Texts.T("folderSource.media.unknown") : Texts.T("folderSource.media.board", title);
        if (MeowChan.Import.ManualImportIdentity.IsImportThread(thread))
            return string.IsNullOrWhiteSpace(title) ? string.Empty : Texts.T("import.media.tile", title);
        return Texts.T("gallery.thread") + " · " + ThreadTitlePresentation.WithBoard(thread,
            ThreadTitlePresentation.Display(thread, title));
    }

    private async Task ReadEmptyGalleryPostsAsync()
    {
        ResourceId? thread = _galleryThreads.FirstOrDefault();
        if (thread == null) return;
        int request = _galleryRequest;
        // F1: the gallery stays open (and says so) for a thread the archive does not hold, before anything is suspended.
        if (!await ArchiveHoldsJumpTargetAsync(thread, () => request == _galleryRequest && _gallery != null && !_isClosing)) return;
        if (!NavigateWorkspace(WorkspacePage.Archive, activateArchive: false)) return;
        OpenGalleryReader();
        if (!_largeReaderOpen) return;
        SuspendGallery();
        await ArchivePage.LoadThreadAsync(thread);
    }

    private static bool KnownImageSuffix(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".jpg" or ".jpeg" or ".png" or ".apng" or ".gif" or ".webp" or ".bmp";

    private async Task MoveGalleryAsync(int delta)
    {
        if (_gallery == null || _galleryCancellation == null || _galleryResolvingRequest == _galleryRequest) return;
        if (delta < 0 && _galleryIndex == 0) return;
        // A sum of wheel steps never overshoots the ends: not before the first entry, not past the one-past-the-last place that loads the next thread.
        int target = Math.Clamp(_galleryIndex + delta, 0, _galleryEntries.Count);
        if (target == _galleryEntries.Count) await ResolveNextGalleryEntryAsync(_galleryRequest, target);
        else
        {
            _galleryIndex = target;
            await ShowGalleryEntryAsync();
        }
    }

    private async Task MoveGalleryToBoundaryAsync(bool last)
    {
        if (_gallery == null || _galleryCancellation == null || _galleryResolvingRequest == _galleryRequest) return;
        if (!last)
        {
            if (_galleryIndex <= 0) return;
            _galleryIndex = 0;
            await ShowGalleryEntryAsync();
            return;
        }
        // Resolve the remaining threads first, so the last entry actually is the last known one.
        if (_galleryThreadIndex < _galleryThreads.Count)
        {
            await ResolveNextGalleryEntryAsync(_galleryRequest, int.MaxValue - 1);
            if (_gallery == null || _galleryEntries.Count == 0) return;
        }
        if (_galleryIndex != _galleryEntries.Count - 1)
        {
            _galleryIndex = _galleryEntries.Count - 1;
            await ShowGalleryEntryAsync();
        }
    }

    private async Task ShowGalleryEntryAsync()
    {
        GalleryViewer? viewer = _gallery;
        if (viewer == null || _galleryCancellation == null || _galleryIndex >= _galleryEntries.Count) return;
        // Discard moves calculated against the previous list when filtering changes its indices.
        if (await RefreshLocalGalleryContentBoundaryAsync() || !ReferenceEquals(_gallery, viewer)
            || _galleryCancellation == null || _galleryIndex >= _galleryEntries.Count) return;
        UpdateGalleryPosition();
        CancelGalleryPreload(); // the user moved on: whatever was decoding around the previous image stops
        GalleryEntry entry = _galleryEntries[_galleryIndex];
        PresentGalleryEntryScope(viewer, entry);
        Task showing = viewer.ShowAsync(entry, _galleryEntries, _galleryAssociationsRevision, _galleryCancellation.Token);
        // Stage the published favorite state with the rest of the selected medium’s metadata.
        if (ReferenceEquals(_gallery, viewer) && _galleryIndex < _galleryEntries.Count && _galleryEntries[_galleryIndex].EntryKey == entry.EntryKey)
            RefreshGalleryFavorite();
        await showing;
        if (ReferenceEquals(_gallery, viewer) && _galleryIndex < _galleryEntries.Count && _galleryEntries[_galleryIndex].EntryKey == entry.EntryKey)
        {
            RefreshGalleryFavorite();
            StartGalleryPreload(viewer);
        }
    }

    private void UpdateGalleryPosition()
    {
        if (_gallery == null) return;
        bool ready = _galleryResolvingRequest != _galleryRequest;
        bool moreThreads = _galleryThreadIndex < _galleryThreads.Count;
        bool canLoadMore = moreThreads && _galleryEntries.Count > 0;
        _gallery.SetFilmstripContinuation(canLoadMore, !ready && (canLoadMore || _gallery.Filmstrip.Count > 0));
        if (CurrentGalleryPosition() is not { } position)
        {
            _gallery.SetPosition(string.Empty, false, false);
            return;
        }
        // MoveGalleryAsync cannot accept navigation while resolving. Do not
        // expose enabled arrows before that guard is released after decoding.
        // The tagging mode names the place in the whole queue ("Queue 12 of 200") instead of the place in the walk's list (PT3).
        string label = position.Queue ? MediaPositionText.Long(position)! : _galleryThreadPositions == null
            ? Texts.Number(position.Number) + " / " + Texts.Number(position.Count)
            : position.Number > 0 ? Texts.T("reader.sidebar.position", Texts.Number(position.Number), Texts.Number(position.Count))
            : Texts.T("thread.media.total", Texts.Number(position.Count));
        _gallery.SetPosition(label,
            ready && _galleryIndex > 0,
            ready && (_galleryIndex + 1 < _galleryEntries.Count || moreThreads), position,
            mediaAhead: _galleryEntries.Count - _galleryIndex - 1);
    }

    private GalleryTagPanelPosition? GalleryListPosition() =>
        _galleryIndex < 0 || _galleryIndex >= _galleryEntries.Count ? null
        : new(_galleryIndex + 1, _galleryEntries.Count, _galleryThreadIndex < _galleryThreads.Count);

    private GalleryTagPanelPosition? CurrentGalleryPosition()
    {
        GalleryTagPanelPosition? current = GalleryListPosition();
        if (current == null) return null;
        return TaggingPosition(_galleryEntries[_galleryIndex]) ?? (_galleryThreadPositions is { } media
            ? new(media.NumberAt(_galleryIndex) ?? 0, media.Count, false) : current);
    }

    private async Task ReadGalleryReplyAsync(MediaPostCapture capture)
    {
        if (_isClosing || _gallery == null || _gallerySuspended || !AllowsInspectorThread(capture.Thread.Summary.Id)) return;
        if (!NavigateWorkspace(WorkspacePage.Archive, activateArchive: false)) return;
        OpenGalleryReader();
        if (!_largeReaderOpen) return;
        SuspendGallery();
        int request = _galleryRequest;
        await ArchivePage.LoadThreadAsync(capture.Thread.Summary.Id);
        if (request == _galleryRequest && _gallerySuspended && _gallery != null)
            await ArchivePage.FocusPostAsync(capture.Post.PostId);
    }

    private async Task ShowGalleryReplyMediaAsync(GalleryEntry entry)
    {
        if (_gallery == null || _gallerySuspended || _isClosing || _gallery.AllowsMedia?.Invoke(entry) == false) return;
        int index = _galleryEntries.FindIndex(item => item.EntryKey == entry.EntryKey);
        if (index < 0)
        {
            index = _galleryEntries.Count;
            _galleryEntries.Add(entry);
            ++_galleryAssociationsRevision;
        }
        _galleryIndex = index;
        await ShowGalleryEntryAsync();
    }

    private async Task ReadGalleryPostAsync(GalleryEntry entry)
    {
        if (entry.Post == null) return;
        int request = _galleryRequest;
        // F1: the gallery stays open (and says so) for a thread the archive does not hold, before anything is suspended.
        if (!await ArchiveHoldsJumpTargetAsync(entry.Key.Thread, () => request == _galleryRequest && _gallery != null && !_isClosing)) return;
        if (!NavigateWorkspace(WorkspacePage.Archive, activateArchive: false)) return;
        request = _galleryRequest;
        OpenGalleryReader();
        if (!_largeReaderOpen) return;
        SuspendGallery();
        await ArchivePage.LoadThreadAsync(entry.Key.Thread);
        if (request == _galleryRequest && _gallerySuspended && _gallery != null)
            await ArchivePage.FocusPostAsync(entry.Post.PostId);
    }

    private async Task ReadGalleryQuoteAsync(ArchiveQuote quote)
    {
        if (!NavigateWorkspace(WorkspacePage.Archive, activateArchive: false)) return;
        OpenGalleryReader();
        if (!_largeReaderOpen) return;
        SuspendGallery();
        await ArchivePage.NavigateQuoteAsync(new ArchiveQuoteRow(quote));
    }

    private void OpenGalleryReader()
    {
        if (_largeReaderOpen) return;
        OpenLargeReader();
        if (!_largeReaderOpen) return;
        ArchivePage.SetReaderScope(_galleryThreads.Count > 0 ? _galleryThreads
            : _galleryEntries.Select(entry => entry.Key.Thread).Distinct().ToArray());
    }

    private void SuspendGallery()
    {
        if (_gallery == null || _gallerySuspended) return;
        _gallery.CancelEntryFocus();
        _galleryReturnState = _gallery.CaptureState();
        _gallery.RememberVideoPlaybackForReader();
        _gallery.SetInteractionAvailable(false);
        ClearGalleryMediaAccent(immediate: false);
        Task nativeStop = _gallery.SuspendMediaAsync();
        TrackNativeGalleryCleanup(nativeStop);
        GalleryViewer suspended = _gallery;
        long claim = _playbackGate.GalleryClaimVersion;
        StartPlaybackReleaseAfterStop(nativeStop, () => _gallerySuspended = true, () => ReleaseStillWanted(suspended),
            () => _playbackGate.ExitGallery(claim));
        _galleryVisitedReader = true;
        GalleryHost.IsVisible = false;
        UpdateGalleryPresentation();
        ArchivePage.GalleryReturn = ReturnToGallery;
        ArchivePage.ShowGalleryReturn(true);
        UpdateMediaReturn();
    }

    // F2/R1: the suspended gallery no longer plays, so the reader gets the playback back once the native stop has finished (no double sound).
    // A return to the gallery before that claims again with a newer version and leaves this release without effect.
    // The suspended state is set BEFORE the release can start: a stop that is already done (image, GIF) runs the release synchronously,
    // and a release that still saw "not suspended" would drop out and leave the reader's videos locked.
    internal static Task StartPlaybackReleaseAfterStop(Task nativeStop, Action markSuspended, Func<bool> stillWanted, Action release)
    {
        markSuspended();
        return OpenActions.StartObserved(() => ReleasePlaybackAfterStopAsync(nativeStop, stillWanted, release), "gallery.suspend.release-playback");
    }

    internal static async Task ReleasePlaybackAfterStopAsync(Task nativeStop, Func<bool> stillWanted, Action release)
    {
        try { await nativeStop; }
        catch (Exception) { return; } // a failed stop keeps the gallery's claim: silence is safer than a second sound
        if (stillWanted()) release();
    }

    private bool ReleaseStillWanted(GalleryViewer viewer) => !_isClosing && _gallerySuspended && ReferenceEquals(_gallery, viewer);

    // F2/R1: the gallery takes the playback back from the reader (which may be playing) before its own media resumes.
    private async Task ResumeGalleryMediaAfterClaimAsync(GalleryViewer viewer, Task release)
    {
        Exception? failure = null;
        try { await release; }
        catch (Exception ex) { failure = ex; }
        if (!_isClosing && ReferenceEquals(_gallery, viewer) && !_gallerySuspended) await viewer.ResumeMediaAfterReaderAsync();
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    // The gallery is open and visible again, or open without ever being suspended: the reader may not refresh under it.
    private bool GalleryAllowsReader => _gallery == null || _gallerySuspended;

    private void ReturnToGallery()
    {
        if (_archivePage?.IsArchiveCleanupOpen == true) return;
        if (!_gallerySuspended || _gallery == null) return;
        IInputElement? originFocus = FocusManager?.GetFocusedElement();
        _gallerySuspended = false;
        ArchivePage.ShowGalleryReturn(false);
        GalleryHost.IsVisible = true;
        HideFeedbackForGallery();
        UpdateGalleryPresentation();
        if (_galleryReturnState != null) _gallery.RestoreState(_galleryReturnState);
        Task readerRelease = _playbackGate.EnterGalleryAsync(() => Task.WhenAll(
            ReleaseInspectorVideosAsync(),
            _archivePage?.ReleaseInlineVideos() ?? Task.CompletedTask,
            _mediaPage?.ReleasePanelVideos() ?? Task.CompletedTask,
            _taggingPage?.ReleasePanelVideos() ?? Task.CompletedTask,
            _booruPage?.View.ReleasePlaybackForGalleryAsync() ?? Task.CompletedTask), out _);
        TrackGalleryCleanup(ResumeGalleryMediaAfterClaimAsync(_gallery, readerRelease));
        ResumeGalleryMediaAccent();
        UpdateGalleryInteractionAvailability();
        RefreshGalleryFavorite();
        _gallery.RequestEntryFocus(originFocus);
    }

    private void CloseGallery(bool restoreOrigin = true) => CloseGalleryCore(restoreOrigin, cancelPendingOpen: true);

    private void CloseGalleryCore(bool restoreOrigin, bool cancelPendingOpen)
    {
        GalleryReturnTarget closingTarget = _gallery?.ReturnTarget ?? GalleryReturnTarget.None;
        Action? focusWalkReturn = _galleryFocusWalkReturn;
        _galleryFocusWalkReturn = null;
        TagQueueKey? lastTagged = EndGalleryTagging(persist: true); // the tagging mode ends with its gallery and keeps the resume point (PT3)
        if (cancelPendingOpen)
        {
            CancelPendingMediaGalleryResolution();
            _archivePage?.CancelPendingGalleryOpen();
        }
        TrackGalleryCleanup(FlushGalleryPreferencesAsync());
        GalleryEntry? current = _galleryIndex >= 0 && _galleryIndex < _galleryEntries.Count ? _galleryEntries[_galleryIndex] : null;
        bool followReader = restoreOrigin && _galleryReaderOrigin;
        bool restorePage = restoreOrigin && _galleryVisitedReader;
        MediaLibraryReturnPoint? mediaReturn = _galleryMediaReturn;
        _galleryMediaReturn = null;
        Action? restore = _galleryRestoreOrigin;
        Action? completed = _galleryCompleted;
        _galleryCompleted = null;
        _gallerySuspended = false;
        _galleryVisitedReader = false;
        if (_archivePage != null) { _archivePage.ShowGalleryReturn(false); _archivePage.GalleryReturn = null; }
        CancelGalleryPreload();
        ++_galleryRequest;
        _galleryCancellation?.Cancel(); _galleryCancellation?.Dispose(); _galleryCancellation = null;
        GalleryViewer? retiring = _gallery;
        ClearGalleryMediaAccent(immediate: _isClosing);
        CloseGalleryLayoutToast(); // GL3: the undo of "Reset layout" belongs to the gallery that closes
        _gallery = null;
        Volatile.Write(ref _galleryContent, null);
        ContentControl? host = this.FindControl<ContentControl>("GalleryHost");
        if (host != null) host.IsVisible = false;
        UpdateGalleryPresentation();
        if (cancelPendingOpen) _playbackGate.ExitGallery();
        if (retiring != null) TrackNativeGalleryCleanup(StopAndDetachGalleryAsync(retiring, host));
        if (_isClosing) TrackGalleryCleanup(DisposeGalleryScrubPreviewAsync());
        _galleryRestoreOrigin = null;
        if (followReader)
        {
            // Preserve explicit group/bookmark reader origins when closing a gallery.
            if (_readerGroupReturn != null || _postBookmarkReaderReturn != null) restore?.Invoke();
            else if (current?.Post != null) _ = FollowGalleryPostAsync(current);
            else restore?.Invoke();
        }
        else if (restorePage)
        {
            if (!_galleryLargeReaderOrigin) CloseLargeReader(restoreOrigin: false);
            restore?.Invoke();
            if (_selectedPage != _galleryOriginPage) NavigateWorkspace(_galleryOriginPage, activateArchive: false);
            (_archivePage == null ? _galleryOrigin : _archivePage.GalleryOriginFocusTarget(_galleryOrigin))?.Focus();
        }
        else if (restoreOrigin) (_archivePage == null ? _galleryOrigin : _archivePage.GalleryOriginFocusTarget(_galleryOrigin))?.Focus();
        _galleryOrigin = null;
        _galleryResolvingRequest = -1;
        RefreshMediaPageUserData();
        // The media grid itself cannot take focus; its selected tile does, once the refreshed tiles are laid out. Keyed on the way back the
        // gallery named, not on its origin control: a tag-queue walk from the page's header has none (F7). The activation of a page that the
        // reader had replaced (and the refresh of own state just above) rebuilds and swaps the rows after a single focus, which resets focus and
        // scroll; the page's own return restores now and once more after that presentation, as "Back to media" does (F4).
        if (restoreOrigin && !_isClosing && closingTarget == GalleryReturnTarget.Media && _mediaPage != null && _selectedPage == WorkspacePage.Media)
        {
            if (mediaReturn != null) StartMediaPageReturn(mediaReturn, "gallery.mediaReturn");
            else _mediaPage.FocusGrid();
        }
        if (restoreOrigin && !_isClosing) completed?.Invoke();
        UpdateMediaReturn();
        if (restoreOrigin && closingTarget == GalleryReturnTarget.Tagging)
        {
            if (focusWalkReturn != null) focusWalkReturn();
            else ReturnToTaggingPage(lastTagged);
        }
    }

    private MediaLibraryReturnPoint? CaptureGalleryMediaReturn(GalleryReturnTarget target)
    {
        // The grid's own entry has already ended a pending second restore (OpenMediaLibraryGalleryAsync); ending it here as well would also
        // revoke a Booru handoff that still guards this open.
        if (target != GalleryReturnTarget.Media || _mediaPage == null || _selectedPage != WorkspacePage.Media) return null;
        return _mediaPage.CaptureGalleryReturnPoint();
    }

    // The restore runs on after the navigation and nobody awaits it: OpenActions logs and shows a failure instead of dropping it (F8).
    // MediaReturnTask is that observed run, for the smokes that wait for the second restore.
    private void StartMediaPageReturn(MediaLibraryReturnPoint point, string operation)
    {
        MediaPage page = _mediaPage!;
        MediaReturnTask = OpenActions.StartObserved(() => page.ReturnToAsync(point), operation);
    }

    private void UpdateGalleryPresentation()
    {
        ContentControl host = GalleryHost;
        UpdateMediaFocusChrome();
        RefreshReadingResumePresentation();
        SetGalleryCoversWorkspace(_gallery != null && !_gallerySuspended && host.IsVisible);
    }

    /// <summary>
    /// Tracks real coverage rather than Avalonia visibility: the covered pages stay in the tree so drafts, selection,
    /// scroll position and focus survive. Expensive background presentation work is skipped while covered and one
    /// refresh of the newest projection is applied when the content becomes usable again.
    /// </summary>
    private void SetGalleryCoversWorkspace(bool covers)
    {
        if (_galleryCoversWorkspace == covers) return;
        _galleryCoversWorkspace = covers;
        TileLoadingSkeleton.SetPulseSuspended(WorkspacePages, covers);
        TileLoadingSkeleton.SetPulseSuspended(ReaderHost, covers);
        UpdateMediaPerformancePhase();
        if (covers)
        {
            if (!IsDownloadsWatcherTab) PresentDownloadsHeaderLinks(null);
            PauseInspectorPreviews();
            if (IsDownloadsWatcherTab)
            {
                DownloadsWatcherFindingGrid.SetDecodePaused(true);
                CancelWatcherPreviewRead();
            }
        }
        else if (IsDownloadsWatcherTab && DownloadsWatcherTabShowing)
        {
            RenderDownloadsWatcherInspector();
            OnDownloadsWatcherChanged();
        }
        else if (CanShowInspectorPreviews()) RefreshWorkspaceInspector();
        SidebarGifPlayback.SetSuspended(this, covers);
        SetValue(WideSidebarLayout.CoveredProperty, covers);
        if (covers)
        {
            // Ursa pagination adorners live in the window's AdornerLayer, not in
            // ReaderHost. Keeping the covered reader in the tree must not leave its
            // disabled-button masks above the gallery, intercepting native clicks.
            // Observe the relevant AdornerLayer(s) directly so ordinary layouts run
            // zero full-window visual-tree walks.
            _galleryReaderAdorners.Attach(ReaderHost, _archivePage);
        }
        else
        {
            _galleryReaderAdorners.Clear();
        }
        _archivePage?.SetObscuredByGallery(covers);
        _mediaPage?.SetObscuredByGallery(covers);
        _booruPage?.View.RefreshVideoPlaybackSettings();
        if (!covers && !_isClosing) RestoreFeedbackAfterGallery();
        if (!covers && _sessionDirtyWhileCovered && !_isClosing)
        {
            _sessionDirtyWhileCovered = false;
            _sessionRefresh.RequestImmediate();
        }
    }

    private static async Task StopAndDetachGalleryAsync(GalleryViewer retiring, ContentControl? host)
    {
        // VLC requires its drawable to remain valid until native Stop returns.
        // Hiding preserves it; removing the viewer destroys its native child.
        await retiring.StopAsync();
        if (host != null && ReferenceEquals(host.Content, retiring)) host.Content = null;
    }

    private async Task FollowGalleryPostAsync(GalleryEntry entry)
    {
        int request = _galleryRequest;
        if (!_largeReaderOpen) OpenGalleryReader();
        if (ArchivePage.CurrentThread?.Summary.Id != entry.Key.Thread)
            await ArchivePage.LoadThreadAsync(entry.Key.Thread);
        if (request == _galleryRequest && _largeReaderOpen && entry.Post != null)
            await ArchivePage.FocusPostAsync(entry.Post.PostId);
    }

}

/// <summary>Temporarily covers only adorners owned by the retained reader/archive.</summary>
internal sealed class ReaderGalleryAdornerCoverage
{
    private static readonly ConditionalWeakTable<Dispatcher, List<WeakReference<ReaderGalleryAdornerCoverage>>> ActiveCoverages = new();

    private readonly Dictionary<Control, IDisposable> _hidden = new();
    private readonly HashSet<AdornerLayer> _watchedLayers = new();
    private readonly HashSet<TopLevel> _watchedTopLevels = new();
    private Control? _reader;
    private Control? _archive;
    private Dispatcher? _registeredDispatcher;
    private bool _attached;

    static ReaderGalleryAdornerCoverage()
    {
        AdornerLayer.AdornedElementProperty.Changed.AddClassHandler<Control>((adorner, _) => OnAnyAdornedElementChanged(adorner));
    }

    internal int SyncLayerCount { get; private set; }
    internal int AdornerEvaluationCount { get; private set; }
    internal int WatchedLayerCount => _watchedLayers.Count;
    internal int HiddenAdornerCount => _hidden.Count;

    internal void Attach(Control reader, Control? archive)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (_attached && ReferenceEquals(_reader, reader) && ReferenceEquals(_archive, archive))
        {
            SyncLayers();
            return;
        }
        Clear();
        _reader = reader;
        _archive = archive;
        _attached = true;
        _registeredDispatcher = reader.Dispatcher;
        RegisterActive(_registeredDispatcher, this);
        SubscribeTarget(_reader);
        if (_archive != null && !ReferenceEquals(_archive, _reader))
            SubscribeTarget(_archive);
        SyncLayers();
    }

    internal void Update(Control reader, Control? archive, IEnumerable<Control> adorners)
    {
        HashSet<Control>? present = null;
        foreach (Control adorner in adorners)
        {
            present ??= new();
            present.Add(adorner);
            EvaluateAdorner(adorner, reader, archive);
        }
        PruneAbsentHidden(present);
    }

    internal void Clear()
    {
        if (_registeredDispatcher != null)
        {
            UnregisterActive(_registeredDispatcher, this);
            _registeredDispatcher = null;
        }
        if (_reader != null)
            UnsubscribeTarget(_reader);
        if (_archive != null && !ReferenceEquals(_archive, _reader))
            UnsubscribeTarget(_archive);
        _reader = null;
        _archive = null;
        _attached = false;
        foreach (AdornerLayer layer in _watchedLayers)
        {
            layer.Children.CollectionChanged -= OnLayerChildrenChanged;
            layer.DetachedFromVisualTree -= OnLayerDetached;
        }
        _watchedLayers.Clear();
        foreach (TopLevel top in _watchedTopLevels)
            top.TemplateApplied -= OnTopLevelTemplateApplied;
        _watchedTopLevels.Clear();
        foreach (IDisposable visibility in _hidden.Values)
            visibility.Dispose();
        _hidden.Clear();
    }

    private void SubscribeTarget(Control target)
    {
        target.AttachedToVisualTree += OnTargetAttached;
        target.DetachedFromVisualTree += OnTargetDetached;
    }

    private void UnsubscribeTarget(Control target)
    {
        target.AttachedToVisualTree -= OnTargetAttached;
        target.DetachedFromVisualTree -= OnTargetDetached;
    }

    private void OnTargetAttached(object? sender, VisualTreeAttachmentEventArgs e) => SyncLayers();

    private void OnTargetDetached(object? sender, VisualTreeAttachmentEventArgs e) =>
        SyncLayers(detachedTarget: sender as Control);

    private void OnTopLevelTemplateApplied(object? sender, TemplateAppliedEventArgs e) => SyncLayers();

    private void OnLayerDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (!_attached) return;
        if (sender is AdornerLayer layer)
        {
            UnwatchLayer(layer);
            SyncLayers(detachedLayer: layer);
        }
    }

    private void SyncLayers(Control? detachedTarget = null, AdornerLayer? detachedLayer = null)
    {
        if (!_attached || _reader == null) return;
        SyncLayerCount++;

        HashSet<AdornerLayer> currentLayers = new();
        HashSet<TopLevel> currentTopLevels = new();
        if (!ReferenceEquals(_reader, detachedTarget))
            AddTargetLayers(_reader, detachedLayer, currentLayers, currentTopLevels);
        if (_archive != null && !ReferenceEquals(_archive, _reader) && !ReferenceEquals(_archive, detachedTarget))
            AddTargetLayers(_archive, detachedLayer, currentLayers, currentTopLevels);

        List<AdornerLayer>? removedLayers = null;
        foreach (AdornerLayer layer in _watchedLayers)
        {
            if (!currentLayers.Contains(layer))
            {
                removedLayers ??= new();
                removedLayers.Add(layer);
            }
        }
        if (removedLayers != null)
        {
            foreach (AdornerLayer layer in removedLayers)
                UnwatchLayer(layer);
        }
        foreach (AdornerLayer layer in currentLayers)
            WatchLayer(layer);

        List<TopLevel>? removedTops = null;
        foreach (TopLevel top in _watchedTopLevels)
        {
            if (!currentTopLevels.Contains(top))
            {
                removedTops ??= new();
                removedTops.Add(top);
            }
        }
        if (removedTops != null)
        {
            foreach (TopLevel top in removedTops)
            {
                top.TemplateApplied -= OnTopLevelTemplateApplied;
                _watchedTopLevels.Remove(top);
            }
        }
        foreach (TopLevel top in currentTopLevels)
        {
            if (_watchedTopLevels.Add(top))
                top.TemplateApplied += OnTopLevelTemplateApplied;
        }

        ReconcileWatchedLayers();
    }

    private static void AddTargetLayers(Control target, AdornerLayer? detachedLayer, HashSet<AdornerLayer> layers, HashSet<TopLevel> topLevels)
    {
        if (AdornerLayer.GetAdornerLayer(target) is { } direct && !ReferenceEquals(direct, detachedLayer))
            layers.Add(direct);
        for (Visual? ancestor = target.GetVisualParent(); ancestor != null; ancestor = ancestor.GetVisualParent())
        {
            if (ancestor is VisualLayerManager && ancestor.GetVisualParent() is { } outerParent
                && AdornerLayer.GetAdornerLayer(outerParent) is { } outerLayer
                && !ReferenceEquals(outerLayer, detachedLayer))
            {
                layers.Add(outerLayer);
            }
            if (ancestor is TopLevel top)
                topLevels.Add(top);
        }
        if (target is TopLevel targetTop)
            topLevels.Add(targetTop);
    }

    private void WatchLayer(AdornerLayer layer)
    {
        if (!_watchedLayers.Add(layer)) return;
        layer.Children.CollectionChanged += OnLayerChildrenChanged;
        layer.DetachedFromVisualTree += OnLayerDetached;
    }

    private void UnwatchLayer(AdornerLayer layer)
    {
        if (!_watchedLayers.Remove(layer)) return;
        layer.Children.CollectionChanged -= OnLayerChildrenChanged;
        layer.DetachedFromVisualTree -= OnLayerDetached;
    }

    private void OnLayerChildrenChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!_attached || _reader == null) return;
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                if (e.NewItems != null)
                {
                    foreach (object? item in e.NewItems)
                        if (item is Control adorner)
                            EvaluateAdorner(adorner, _reader, _archive);
                }
                break;
            case NotifyCollectionChangedAction.Remove:
                if (e.OldItems != null)
                {
                    foreach (object? item in e.OldItems)
                        if (item is Control adorner && _hidden.ContainsKey(adorner) && !IsInAnyWatchedLayer(adorner))
                            ReleaseAdorner(adorner);
                }
                break;
            case NotifyCollectionChangedAction.Replace:
                if (e.OldItems != null)
                {
                    foreach (object? item in e.OldItems)
                        if (item is Control oldAdorner && _hidden.ContainsKey(oldAdorner) && !IsInAnyWatchedLayer(oldAdorner))
                            ReleaseAdorner(oldAdorner);
                }
                if (e.NewItems != null)
                {
                    foreach (object? item in e.NewItems)
                        if (item is Control newAdorner)
                            EvaluateAdorner(newAdorner, _reader, _archive);
                }
                break;
            case NotifyCollectionChangedAction.Reset:
                ReconcileWatchedLayers();
                break;
        }
    }

    private void ReconcileWatchedLayers()
    {
        if (!_attached || _reader == null) return;
        HashSet<Control>? present = null;
        foreach (AdornerLayer layer in _watchedLayers)
        {
            foreach (Control child in layer.Children)
            {
                present ??= new();
                present.Add(child);
                EvaluateAdorner(child, _reader, _archive);
            }
        }
        PruneAbsentHidden(present);
    }

    private void PruneAbsentHidden(HashSet<Control>? present)
    {
        if (_hidden.Count == 0) return;
        List<Control>? stale = null;
        foreach (Control adorner in _hidden.Keys)
        {
            if (present == null || !present.Contains(adorner))
            {
                stale ??= new();
                stale.Add(adorner);
            }
        }
        if (stale != null)
        {
            foreach (Control adorner in stale)
                ReleaseAdorner(adorner);
        }
    }

    private void EvaluateAdorner(Control adorner, Control reader, Control? archive)
    {
        AdornerEvaluationCount++;
        if (!IsOwnedByTargets(adorner, reader, archive))
        {
            ReleaseAdorner(adorner);
            return;
        }
        if (_hidden.ContainsKey(adorner)) return;
        // A disposable priority override preserves bindings/styles/local values,
        // including an adorner that was already hidden before gallery entry.
        // SetValue's nullable result also covers non-reversible local values;
        // retain each actual override until the adorner leaves or Clear runs.
        if (adorner.SetValue(Visual.IsVisibleProperty, false, BindingPriority.Animation) is { } visibility)
            _hidden.Add(adorner, visibility);
    }

    private void ReleaseAdorner(Control adorner)
    {
        if (_hidden.Remove(adorner, out IDisposable? visibility))
            visibility.Dispose();
    }

    private bool IsInAnyWatchedLayer(Control adorner)
    {
        foreach (AdornerLayer layer in _watchedLayers)
            if (layer.Children.Contains(adorner)) return true;
        return false;
    }

    private static bool IsOwnedByTargets(Control adorner, Control reader, Control? archive)
    {
        Visual? adorned = adorner.GetValue(AdornerLayer.AdornedElementProperty);
        if (adorned == null) return false;
        for (Visual? ancestor = adorned; ancestor != null; ancestor = ancestor.GetVisualParent())
        {
            if (ReferenceEquals(ancestor, reader) || ReferenceEquals(ancestor, archive))
                return true;
        }
        return false;
    }

    private void OnAdornedElementChanged(Control adorner)
    {
        if (!_attached || _reader == null) return;
        if (IsInAnyWatchedLayer(adorner))
        {
            EvaluateAdorner(adorner, _reader, _archive);
            return;
        }
        if (adorner.GetVisualParent() is AdornerLayer parentLayer && IsOwnedByTargets(adorner, _reader, _archive))
        {
            WatchLayer(parentLayer);
            EvaluateAdorner(adorner, _reader, _archive);
            return;
        }
        if (_hidden.ContainsKey(adorner))
            ReleaseAdorner(adorner);
    }

    private static void RegisterActive(Dispatcher dispatcher, ReaderGalleryAdornerCoverage coverage)
    {
        List<WeakReference<ReaderGalleryAdornerCoverage>> list = ActiveCoverages.GetOrCreateValue(dispatcher);
        list.RemoveAll(entry => !entry.TryGetTarget(out ReaderGalleryAdornerCoverage? target) || ReferenceEquals(target, coverage));
        list.Add(new WeakReference<ReaderGalleryAdornerCoverage>(coverage));
    }

    private static void UnregisterActive(Dispatcher dispatcher, ReaderGalleryAdornerCoverage coverage)
    {
        if (!ActiveCoverages.TryGetValue(dispatcher, out List<WeakReference<ReaderGalleryAdornerCoverage>>? list)) return;
        list.RemoveAll(entry => !entry.TryGetTarget(out ReaderGalleryAdornerCoverage? target) || ReferenceEquals(target, coverage));
    }

    private static void OnAnyAdornedElementChanged(Control adorner)
    {
        if (!ActiveCoverages.TryGetValue(adorner.Dispatcher, out List<WeakReference<ReaderGalleryAdornerCoverage>>? list)
            || list.Count == 0)
            return;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            if (!list[i].TryGetTarget(out ReaderGalleryAdornerCoverage? coverage))
            {
                list.RemoveAt(i);
                continue;
            }
            coverage.OnAdornedElementChanged(adorner);
        }
    }
}
