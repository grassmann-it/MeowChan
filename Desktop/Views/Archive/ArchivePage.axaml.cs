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
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;
using MeowChan.Gallery;
using MeowChan.Favorites;
using MeowChan.Storage;
using SkiaSharp;
using MeowChan.Diagnostics;
using MeowChan.Desktop.WorkViews;

namespace MeowChan;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001",
    Justification = "The workspace host calls EndLifetime to cancel page work and retire the page command routers.")]
public partial class ArchivePage : UserControl, IStartupCapabilityObserver
{
    internal const int DefaultPageSize = Config.ArchivePageSizeDefault;
    private const int BacklinksPageSize = 50;
    private const double ThreadRowInsetEstimate = WorkspaceMetrics.Space12;
    private readonly Func<CancellationToken, Task<ArchiveReader>>? _openReader;
    private readonly Func<ResourceId, bool, Task>? _setCapture;
    private readonly Action<string>? _openFolder;
    private readonly Func<string, CancellationToken, Task<MediaAssetSnapshot>> _openMedia = MediaAssetReader.OpenAsync;
    private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
    private readonly ThumbnailDecodeGate _thumbnailGate = new ThumbnailDecodeGate(ThumbnailDecodeGate.ArchiveSlots);
    internal ThumbnailDecodeGate ListThumbnailGate => _thumbnailGate;
    // Rows keep their thread's read. A retry replaces the attempt inside it without rebuilding the posts.
    private sealed class MediaRead
    {
        internal MediaReadAttempt Attempt { get; set; } = new();
    }

    private sealed class MediaReadAttempt
    {
        internal TaskCompletionSource<IReadOnlyList<ArchiveAssetRow>> Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Incomplete { get; set; }
        internal IReadOnlyList<MediaLibraryEntry> Parked { get; set; } = [];
    }

    private MediaRead _mediaRead = new();
    private TaskCompletionSource<IReadOnlyList<ArchiveAssetRow>> _mediaReady => _mediaRead.Attempt.Ready;
    private readonly SemaphoreSlim _mediaGate = new SemaphoreSlim(1, 1);
    private CancellationTokenSource? _contentCancellation;
    private CancellationTokenSource? _mediaCancellation;
    private CancellationTokenSource? _previewCancellation;
    private int _contentRequest;
    private int _mediaRequest;
    private int _previewRequest;
    private int _listOffset;
    private int _listTotal;
    private bool _available;
    private bool _busy;
    private bool _ended;
    private bool _updatingList;
    private bool _showReader;
    private bool _mediaLoading;
    private ResourceId? _selectedThread;
    private ArchivedThreadView? _thread;
    private IReadOnlyList<ArchiveAssetRow> _assets = Array.Empty<ArchiveAssetRow>();
    private sealed record MediaViewInput(IReadOnlyList<ArchiveAssetRow> Rows, ResourceId? Thread, bool AllVersions,
        bool FavoritesOnly, long FavoriteRevision, Func<GalleryEntry, bool>? IsFavorite, int Sort, int RatingFilter,
        long RatingRevision, Func<FavoriteAssetKey, int?>? ReadRating);
    private sealed record MediaViewResult(MediaOrder Order, ArchiveRatingSnapshot Ratings, MediaAnchorTransition? Transition);
    private MediaViewInput? _mediaViewRequested;
    private MediaViewInput? _mediaViewPublished;
    private ArchiveRatingSnapshot _publishedMediaRatings = ArchiveRatingSnapshot.Empty;
    private Task _mediaViewTask = Task.CompletedTask;
    private CancellationTokenSource? _mediaViewCancellation;
    private long _mediaFavoriteRevision;
    private bool _rebindLocalizedMedia;
    private Bitmap? _preview;
    private string? _previewPath;
    internal Func<ResourceId, GalleryEntryKey?, Control?, Task>? OpenGallery { get; set; }
    internal Func<IReadOnlyList<GalleryEntry>, GalleryEntryKey, Control?, Task>? OpenMediaGallery { get; set; }
    internal Func<ArchiveSearchRequest, int, Control?, Task>? OpenResultsGallery { get; set; }
    internal Func<IReadOnlyList<ThreadWorkSnapshot>>? GetWorkSnapshots { get; set; }
    private int _workFilter;
    private bool _threadTable;
    private string _archiveLayout = "List";
    private double? _archiveSplitWidth;
    internal Func<string, double?, Task>? SaveViewPreferencesAsync { get; set; }
    internal int ArchiveThreadPreviewSizePreference
    {
        get => ArchiveThreads.GetValue(ArchiveAttachmentView.ThreadListPreviewSizeProperty);
        set
        {
            int size = Math.Clamp(value, Config.ArchiveThreadPreviewSizeMinimum, Config.ArchiveThreadPreviewSizeMaximum);
            if (size == ArchiveThreadPreviewSizePreference) return;
            ArchiveThreads.SetValue(ArchiveAttachmentView.ThreadListPreviewSizeProperty, size);
            if (ArchiveThreads.ItemsPanelRoot is MountedStackPanel panel) panel.SetEstimatedHeight(size + ThreadRowInsetEstimate);
            InvalidateFilterResultsReserve();
        }
    }
    internal string ArchiveLayoutPreference
    {
        get => _archiveLayout;
        set
        {
            bool updating = _updatingList;
            _updatingList = true;
            try
            {
                bool wasThreadTable = _threadTable;
                _archiveLayout = value == "Table" ? "Table" : "List";
                _threadTable = _archiveLayout == "Table";
                UpdateLayoutMode();
                if (wasThreadTable != _threadTable) InvalidateFilterResultsReserve();
                // DataGrid initializes/reconciles its selection when first shown.
                // Finish that layout before restoring the identity-owned selection.
                if (this.IsAttachedToVisualTree()) UpdateLayout();
                RestoreArchiveSelection(ArchiveVisibleRows, _selectedThread);
            }
            finally { _updatingList = updating; }
        }
    }
    internal double? ArchiveSplitPreference
    {
        get => _archiveSplitWidth;
        set
        {
            _archiveSplitWidth = value is double width ? Config.NormalizeArchiveSplitWidth(width) : null;
            UpdateLayoutMode();
        }
    }
    private double ArchiveListPaneWidth => _archiveSplitWidth ?? (_archiveLayout == "Table"
        ? WorkViewDensity.ArchiveTableMinWidth(ArchiveWorkView)
        : Math.Max(Config.ArchiveSplitWidthDefault, Math.Round(ThreadListViewportWidth / 4)));
    private bool _mediaTiles = true;
    internal bool MediaTilesPreference
    {
        get => _mediaTiles;
        set
        {
            MediaPosition? position = _shownMedia.Count > 0 ? CaptureMediaPosition() : null;
            _mediaTiles = value;
            SyncMediaLayoutSwitch();
            if (position != null) RestoreMediaPosition(position);
            FollowSavedMediaSelection();
        }
    }
    internal Func<bool, Task>? SaveMediaTiles { get; set; }
    // Dialog page sizes applied from the profile (ReaderSettingsPreferences); each dialog clamps again.
    private int _filenameSearchPageSize = Config.FilenameSearchPageSizeDefault;
    private int _mediaHashSearchPageSize = Config.MediaHashSearchPageSizeDefault;
    /// <summary>Rows per page of the archive file-name search dialog (Config › Archive &amp; media index).</summary>
    internal int FilenameSearchPageSize
    {
        get => _filenameSearchPageSize;
        set => _filenameSearchPageSize = Math.Clamp(value, Config.DialogPageLimitMinimum, Config.DialogPageLimitMaximum);
    }
    /// <summary>Rows per page of the SHA-256 media hash search dialog.</summary>
    internal int MediaHashSearchPageSize
    {
        get => _mediaHashSearchPageSize;
        set => _mediaHashSearchPageSize = Math.Clamp(value, Config.DialogPageLimitMinimum, Config.DialogPageLimitMaximum);
    }
    private bool _allVersions = true;
    private int _mediaSort;
    private bool _localizingMediaChoices;
    private bool _archiveFavoritesOnly;

    public ArchivePage()
    {
        using (PerformanceDiagnostics.Measure("archive.page.ctor.xaml"))
            InitializeComponent();
        ArchivePosts.FitReadingColumn(true);
        using (PerformanceDiagnostics.Measure("archive.page.ctor.reader"))
        {
            InitializeThreadFind();
            InitializeReaderThreadInfo();
        }
        InitializeUnifiedSearch();
        using (PerformanceDiagnostics.Measure("archive.page.ctor.reader"))
            InitializeReferencePageKeys();
        using (PerformanceDiagnostics.Measure("archive.page.ctor.list"))
        {
            InitializeArchiveHeaderCommands();
            InitializeArchiveResultActions();
            InitializeSuggestions();
            InitializeSearchEditors();
            InitializeArchiveSelection();
        }
        using (PerformanceDiagnostics.Measure("archive.page.ctor.reader"))
        {
            InitializeArchiveMediaCommands();
            InitializeRatingCommands();
            InitializeMediaPositionInput();
            InitializeMediaSelection();
        }
        InitializeThreadFavoriteCommands();
        InitializePrivateTags();
        InitializeArchiveColumnMenus();
        InitializeStatusOverlay();
        using (PerformanceDiagnostics.Measure("archive.page.ctor.reader"))
        {
            InitializeReaderToolbarIcons();
            InitializeThreadListToggle();
            InitializeThreadListDock();
        }
        InitializeToolbarCustomization();
        using (PerformanceDiagnostics.Measure("archive.page.ctor.list"))
        {
            ArchiveThreads.ItemsPanel = new FuncTemplate<Panel?>(() => new MountedStackPanel(ArchiveThreadPreviewSizePreference + ThreadRowInsetEstimate)
            {
                MeasureDiagnosticPhase = "archive.list.panel.measure"
            });
            MeowChan.Desktop.Controls.RecycledListContent.Install(ArchiveThreads);
        }
        MeowChan.Desktop.Controls.RecycledListContent.Install(ArchiveMediaTiles);
        // GridSplitter handles the pointer release internally and raises DragCompleted at the end of a drag.
        ArchiveSplitter.DragCompleted += async (_, _) => await SaveArchiveSplitAsync();
        using (PerformanceDiagnostics.Measure("archive.page.ctor.reader"))
        {
            // Navigation scrolls explicitly; selection must not re-anchor while media is loading.
            ArchivePosts.AutoScrollToSelectedItem = false;
            ArchiveMediaTiles.AutoScrollToSelectedItem = false;
            InitializeReaderInteraction();
            InitializeQuotePreview();
            InitializeUnreadLine();
            InitializeReaderUpdates();
            InitializeReadingPositionInput();
            InitializePostBookmarks();
        }
        using (PerformanceDiagnostics.Measure("archive.page.ctor.list"))
        {
            InitializePaginationFocus();
            InitializeArchivePresentation();
            InitializeFilterSurface();
            InitializeArchiveWorkView();
            InitializeArchiveMediaCounts();
        }
        using (PerformanceDiagnostics.Measure("archive.page.ctor.reader"))
        {
            InitializeMediaLayoutSwitch();
            InitializeReaderDisplay();
            InitializeReaderColorScheme();
            InitializeReaderView();
            AttachPostFilter();
            AttachConversationView();
            AttachReaderFontZoom();
        }
        AttachMouseKeyboardQuickWins();
        // Tunnel handlers on one element run in reverse registration order.
        // Enter the focus-decided context BEFORE any page-level shortcut route,
        // including when the reader is embedded (the detached pane has its own host).
        _pageKeyContext = MeowChan.Desktop.Controls.KeyContextHost.Install(this, MediaShortcutContext);
        _threadListKeyContext = MeowChan.Desktop.Controls.KeyContextHost.Install(ArchiveListPane, _ => "archive");
        InitializeArchiveIndexDiagnostics();
    }
    internal string MediaShortcutContext(KeyEventArgs e)
    {
        if (e.Source is Visual source)
        {
            if (ReferenceEquals(source, ArchiveListPane) || ArchiveListPane.IsVisualAncestorOf(source)) return "archive";
            if (ArchiveReaderPane is { } pane && (ReferenceEquals(source, pane) || pane.IsVisualAncestorOf(source))
                || _mediaSidebar is { } sidebar && (ReferenceEquals(source, sidebar) || sidebar.IsVisualAncestorOf(source))) return "reader";
        }
        return _largeReader ? "reader" : "archive";
    }

    internal ArchivePage(Func<CancellationToken, Task<ArchiveReader>> openReader,
        Func<ResourceId, bool, Task> setCapture, Action<string> openFolder,
        Func<string, CancellationToken, Task<MediaAssetSnapshot>>? openMedia = null) : this()
    {
        _openReader = openReader;
        _archiveThreadTitles = new(openReader);
        _setCapture = setCapture;
        _openFolder = openFolder;
        if (openMedia != null) _openMedia = openMedia;
        Texts.Changed += OnLanguageChanged;
        Localize();
        UpdateLayoutMode();
        ArchiveVersionScope.SelectedIndex = 1;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (!_archiveListProvisional) return base.MeasureOverride(availableSize);

        using var phase = PerformanceDiagnostics.Measure("archive.page.cache.measure", request: _contentRequest);
        return base.MeasureOverride(availableSize);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (!_archiveListProvisional) return base.ArrangeOverride(finalSize);

        using var phase = PerformanceDiagnostics.Measure("archive.page.cache.arrange", request: _contentRequest);
        return base.ArrangeOverride(finalSize);
    }

    internal bool IsAvailable
    {
        set
        {
            if (!value) InvalidateFilenameSearch();
            if (_available != value)
            {
                CancelReaderMediaActivation();
                CancelPendingGalleryOpen();
                if (!value) _exportCancellation?.Cancel();
            }
            bool becameAvailable = value && !_available;
            _available = value; UpdateActions();
            // An open dialog must recover its fields/actions with readiness, without reopening it.
            UpdateExportActions();
            if (becameAvailable)
            {
                ResumePendingActivation();
                RefreshListWithRuntime();
            }
        }
    }
    // Catalog reads may begin before the session is ready (startup). This is never a mutation gate:
    // every write, export, gallery and engine action stays bound to _available.
    private bool _readable;
    private bool _activationPending;
    private bool _listReadWithoutRuntime;
    private bool CanRead => _available || _readable;
    internal bool IsReadable
    {
        set
        {
            if (_readable == value) return;
            _readable = value;
            if (!CanRead) ClearArchiveIndexPreview();
            UpdateActions();
            if (value) ResumePendingActivation();
        }
    }
    internal bool IsBusy => _busy;
    internal bool IsMediaLoading => _mediaLoading;
    internal Task MediaLoadTask { get; private set; } = Task.CompletedTask;
    internal ArchivedThreadView? CurrentThread => _thread;
    private CancellationTokenSource? _archiveListCancellation;

    internal async Task ActivateAsync()
    {
        if (_ended || LargeReaderListBlocked || IsFilenameSearchOpen || _openReader == null || _busy || _runningList != null) return;
        _activationPending = !CanRead;
        if (_activationPending) { UpdateLayoutMode(); UpdateFeedbackVisuals(); return; }
        InvalidateSuggestions();
        ClosePreview();
        InvalidateArchiveMediaCountCache(); // explicit refresh re-reads every shown row's media (P-084)
        await LoadListAsync();
    }

    private void ResumePendingActivation()
    {
        if (_activationPending && !_ended)
            OpenActions.Start(ActivateAsync, "archive.list.activate");
    }

    private void RefreshListWithRuntime()
    {
        if (!_available || !_listReadWithoutRuntime || _runningList != null || _busy || _ended || LargeReaderListBlocked
            || IsFilenameSearchOpen) return;
        _listReadWithoutRuntime = false;
        OpenActions.Start(() => LoadListAsync(), "archive.list.refresh");
    }

    private async Task<bool> LoadListAsync(ListLoad? pending = null, CancellationToken applicationToken = default,
        bool indexRefresh = false, bool preserveReader = false)
    {
        if (_ended || LargeReaderListBlocked || !CanRead || _openReader == null || _busy || applicationToken.IsCancellationRequested) return false;
        InvalidateFilenameSearch();
        if (pending == null)
        {
            // A plain refresh re-reads tag membership, as it re-reads work status. If a filtered tag is
            // gone, refuse visibly and keep the shown result instead of widening it.
            try { pending = NewListLoad(RefreshTagMembership(_appliedSearch ?? ArchiveSearchRequest.Create(new ArchiveSearchSpec())), _listOffset); }
            catch (InvalidOperationException exception) { ShowTagFilterError(exception.Message); return false; }
        }
        // Work filters need the runtime. Without it every thread would be excluded and read as "0 results";
        // refuse locally instead, keeping the draft and the current result untouched.
        if (!_available && pending.Request.Spec.WorkFilter != MeowChan.Archive.ArchiveWorkFilter.All)
        {
            SearchEditorError(Texts.T("archive.workStatusLoading"));
            return false;
        }
        ClearArchiveIndexPreview();
        bool readWithRuntime = _available;
        bool seedFromIndex = ArchiveIndex != null && !_listLoaded && pending.Offset == 0 && pending.AfterCommit == null
            && pending.Request.Spec.Equals(DefaultIndexSearch);
        bool passive = indexRefresh || seedFromIndex || preserveReader;
        // Everything needed for membership and SQL is captured before opening the reader.
        _runningList = pending;
        CancelArchiveMediaCounts();
        _retryList = null;
        if (!indexRefresh && !preserveReader) CancelReferences();
        int generation = preserveReader ? _contentRequest : ++_contentRequest;
        _archiveListCancellation?.Cancel();
        if (!preserveReader) _contentCancellation?.Cancel();
        using CancellationTokenSource loading = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, applicationToken);
        _archiveListCancellation = loading;
        if (!preserveReader) _contentCancellation = loading;
        CancellationToken token = loading.Token;
        // The shown thread still owns its media scan until a replacement thread is committed.
        if (!indexRefresh && !preserveReader) { CancelReaderMediaActivation(); ClosePreview(); }
        ResourceId? selected = _selectedThread;
        int pageSize = _archivePageSize;
        bool committed = false;
        if (!preserveReader) _busy = !passive;
        if (passive) SetArchiveIndexUpdating(true);
        // Everything after _busy is set runs inside the try: a failure here must reach the finally that clears it,
        // or every reader and list action would stay disabled.
        try
        {
            if (!indexRefresh && !preserveReader)
            {
                BeginContentFeedback();
                Message(string.Empty);
            }
            UpdateActions();
            if (!_listLoaded && !_showReader) UpdateLayoutMode();
            if (seedFromIndex) OpenActions.Start(ShowInitialIndexAsync, "archive.list.preview");
            await using ArchiveReader reader = await _openReader(token);
            int offset = pending.Offset <= 0 ? 0 : pending.Offset / pageSize * pageSize;
            int workFilter = WorkIndex(pending.Request.Spec.WorkFilter);
            async Task<ArchiveThreadPage> ReadPage(int target)
            {
                if (workFilter == 0)
                    return await reader.SearchThreadsBySpecAsync(pending.Request, target, pageSize, token);
                IReadOnlyList<ArchiveRankedThread> all = await reader.SelectRankedThreadSummariesBySpecAsync(pending.Request, token);
                ArchiveRankedThread[] matches = all.Where(item => WorkMatches(pending.Work.GetValueOrDefault(item.Summary.Url), workFilter)).ToArray();
                return MeowChan.Archive.ArchiveThreadPage.FromRanked(matches, target, pageSize, pending.Request.Spec.RanksByMatchTier);
            }
            ArchiveThreadPage result = await ReadPage(offset);
            token.ThrowIfCancellationRequested();
            if (offset > 0 && (result.TotalCount <= offset || result.Items.Count == 0))
            {
                offset = 0; // Exactly one fallback, using the SAME request and work membership.
                result = await ReadPage(offset);
            }
            Dictionary<ArchiveThreadSummary, ArchiveThreadRow>? retained = indexRefresh && !_archiveListProvisional
                && ArchiveIndex?.Current != null ? ArchiveVisibleRows.ToDictionary(row => row.Summary) : null;
            Dictionary<ResourceId, ArchiveThreadPreview> previews = new();
            MediaPostReadingOptions? titleOptions = ArchiveTitleOptions();
            HashSet<ResourceId>? titleThreads = titleOptions == null ? null : result.Items
                .Where(summary => string.IsNullOrWhiteSpace(summary.Title) && !titleOptions.Filters.AppliesTo(summary.Id))
                .Select(summary => summary.Id).ToHashSet();
            foreach (ResourceId[] ids in result.Items.Where(summary => retained?.ContainsKey(summary) != true)
                .Select(summary => summary.Id).Chunk(ArchiveReader.MaximumPreviewCount))
                foreach (var pair in await reader.ReadThreadPreviewsAsync(ids, titleThreads,
                    titleOptions?.Spoilers == ReaderSpoilerMode.Always, token))
                    previews.Add(pair.Key, pair.Value);
            token.ThrowIfCancellationRequested();
            bool titleOptionsCurrent = titleOptions == ArchiveTitleOptions();
            ArchiveThreadRow[] rows = result.Items.Select(summary =>
            {
                if (retained?.TryGetValue(summary, out var old) == true)
                    return new ArchiveThreadRow(summary, pending.Work.GetValueOrDefault(summary.Url))
                    {
                        PreviewText = old.PreviewText, OpeningText = old.OpeningText, PreviewAttachment = old.PreviewAttachment,
                        OpeningTitle = titleOptionsCurrent ? old.OpeningTitle : string.Empty
                    };
                previews.TryGetValue(summary.Id, out ArchiveThreadPreview? preview);
                return new ArchiveThreadRow(summary, pending.Work.GetValueOrDefault(summary.Url))
                {
                    PreviewText = preview?.FirstCapturedText ?? string.Empty,
                    OpeningText = preview?.OpeningText ?? string.Empty,
                    OpeningTitle = titleOptionsCurrent && titleOptions != null && !titleOptions.Filters.AppliesTo(summary.Id)
                        ? preview?.VisibleOpeningTitle ?? string.Empty : string.Empty,
                    // The opening post's media in position order: the row shows the first one that is saved (ArchivePage.SelectListPreview).
                    PreviewAttachment = preview is { Attachments.Count: > 0 }
                        ? CreateListPreviewRow(summary, preview.FirstPostId, preview.Attachments) : null
                };
            }).ToArray();
            if (_ended || !CanRead || token.IsCancellationRequested || generation != _contentRequest) return false;
            if (passive) selected = _selectedThread;
            ApplyRows(rows, result, reader.DatabasePath);
            RefreshArchiveRowTitles(onlyFiltered: titleOptionsCurrent);
            if (!indexRefresh && !preserveReader) Message(string.Empty);
            AppliedSearchChanged?.Invoke();
            BeginArchiveMediaCounts(rows);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (!_ended && generation == _contentRequest && !token.IsCancellationRequested)
            { _retryList = pending; OperationMessage("content", exception.Message, true); }
        }
        finally
        {
            if (ReferenceEquals(_archiveListCancellation, loading)) _archiveListCancellation = null;
            if (ReferenceEquals(_contentCancellation, loading)) _contentCancellation = null;
            if (ReferenceEquals(_runningList, pending))
            {
                _runningList = null;
                ClearArchiveIndexPreview();
            }
            if (passive && _archiveIndexListRequest == generation) SetArchiveIndexUpdating(false);
            if (!_ended && generation == _contentRequest && _runningList == null)
            {
                if (!preserveReader) _busy = false;
                UpdateActions();
            }
            QueueLargeReaderListReveal();
        }
        if (committed && !preserveReader && pending.ReloadShownThread && _showReader && selected != null && !_ended && generation == _contentRequest)
            await LoadThreadAsync(selected, resetPage: false);
        if (committed && !_ended && generation == _contentRequest && pageSize != _archivePageSize && CanRead && !_busy && !IsFilenameSearchOpen && _appliedSearch != null)
        {
            int aligned = AlignListOffset(CurrentListAnchorOffset(), _listTotal, _archivePageSize);
            var work = _available && !readWithRuntime ? FreezeWork() : _appliedWork;
            return await LoadListAsync(new ListLoad(_appliedSearch, aligned, work, ReloadShownThread: false), applicationToken,
                preserveReader: preserveReader);
        }
        if (committed && generation == _contentRequest) RefreshListWithRuntime();
        return committed;

        async Task ShowInitialIndexAsync()
        {
            ArchiveIndexSession index = ArchiveIndex!;
            int previewRevision = _archiveIndexPreviewRevision;
            MediaLibrarySnapshot? snapshot;
            try
            {
                ArchiveIndexPreview? preview = await index.ReadCachePreviewAsync(token);
                // Older caches and byte-bounded caches may contain less than a full page.
                // The live query already runs independently and will fill the rest of the page.
                snapshot = preview is { Snapshot.ArchiveThreads.Count: > 0 }
                    ? preview.Snapshot : await index.ReadAsync(token);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception error) when (ArchiveIndexCache.IsCacheError(error)) { return; }
            if (snapshot == null || snapshot.ArchiveThreads.Count == 0 || _ended || !CanRead || _listLoaded || pageSize != _archivePageSize
                || previewRevision != _archiveIndexPreviewRevision || !ReferenceEquals(ArchiveIndex, index)
                || !ReferenceEquals(_runningList, pending) || generation != _contentRequest || token.IsCancellationRequested
                || !IsEffectivelyVisible) return;
            ShowArchiveIndexPreview(snapshot.ArchiveThreads.Take(pageSize)
                .Select(summary => new ArchiveThreadRow(summary) { IsIndexPreview = true }).ToArray());
        }

        void ApplyRows(ArchiveThreadRow[] rows, ArchiveThreadPage result, string database)
        {
            ApplyMatchGroups(rows, result.MatchTiers, result.MatchTierCounts);
            ConfigureThreadFavoriteRows(rows);
            UpdateArchiveReadingPlaceRows(rows);
            ConfigurePrivateTagRows(rows);
            _updatingList = true;
            try
            {
                bool firstRows = !_listLoaded && rows.Length > 0;
                bool resetListScroll = !indexRefresh
                    && (result.Offset != _listOffset || !Equals(pending.Request.Spec, _appliedSearch?.Spec));
                _appliedSearch = pending.Request; _query = pending.Request.Spec; _appliedWork = pending.Work;
                _workFilter = WorkIndex(pending.Request.Spec.WorkFilter); _listOffset = result.Offset; _listTotal = result.TotalCount;
                ListBox list = ArchiveThreads;
                DataGrid table = ArchiveThreadTable;
                list.ItemsSource = rows; table.ItemsSource = rows;
                // Reconcile the replacement collection while selection events are suppressed,
                // before restoring identity-owned selection (as on layout/language changes).
                UpdateLayout();
                list.SelectedItem = rows.FirstOrDefault(row => row.Summary.Id == selected);
                table.SelectedItem = rows.FirstOrDefault(row => row.Summary.Id == selected);
                RestoreArchiveSelection(rows, selected);
                _listLoaded = true;
                _listReadWithoutRuntime = !readWithRuntime;
                _archiveListProvisional = false;
                _archiveMediaCountDatabasePath = database;
                if (firstRows) PerformanceDiagnostics.Record("archive.list.first-rows", "live", value: rows.Length);
                pending.AfterCommit?.Invoke();
                if (resetListScroll && list.Scroll is ScrollViewer scroll) scroll.Offset = default;
                ClearTagFilterError();
                UpdateAppliedFilters(); UpdateArchiveEmptyState();
                committed = true;
            }
            finally { _updatingList = false; }
        }
    }

    internal static bool WorkMatches(ThreadWorkSnapshot? work, int choice) => work != null && (choice switch
    {
        1 => work.Intent == MeowChan.Persistence.WorkIntent.Watching && !work.ArchiveOnce && work.Source == MeowChan.Persistence.ThreadSourceStateValue.Active,
        2 => work.Intent == MeowChan.Persistence.WorkIntent.Watching && (work.ArchiveOnce || work.Source != MeowChan.Persistence.ThreadSourceStateValue.Active),
        3 => work.Intent == MeowChan.Persistence.WorkIntent.Repairing || work.Media.Any(media => media.Status == MeowChan.Persistence.MediaWorkStatus.NeedsIntervention),
        4 => work.Intent == MeowChan.Persistence.WorkIntent.Completed,
        5 => work.Intent == MeowChan.Persistence.WorkIntent.Suppressed,
        _ => true
    });

    private void OnThreadSelected(object? sender, SelectionChangedEventArgs e) => ArchiveSelectionChanged(sender);

    // URSA-12: a preflighted local snapshot keeps failed group navigation from clearing the current reader.
    internal Task LoadThreadAsync(ResourceId id, bool resetPage = true, ArchivedThreadView? preparedThread = null) =>
        LoadThreadAsync(id, resetPage, preparedThread, null);

    // entryAnchor (AR-01): the place the embedded reader had before its pane moved to the large reader (OpenReaderOnThreadAsync); a pane that is
    // already moved can no longer tell it, so the anchor is taken from the page that was shown, not from the load.
    private async Task LoadThreadAsync(ResourceId id, bool resetPage, ArchivedThreadView? preparedThread,
        ReaderFocusIntent? focusIntent, FilenameSearchOwner? filenameNavigation = null, ReaderAnchor? entryAnchor = null,
        bool restoreAnchorFocus = true)
    {
        if (!ReferenceEquals(_filenameSearchOwner, filenameNavigation)) InvalidateFilenameSearch();
        if (_ended || !CanRead || _openReader == null) return;
        if (resetPage || _unreadMark?.Thread != id) _unreadMark = null;
        ReaderAnchor? retainedAnchor = resetPage ? null : entryAnchor is { } entered && entered.Thread == id ? entered
            : _thread?.Summary.Id == id ? CaptureReaderAnchor() : null;
        _readerProjectionParked = false;
        _parkedReaderAnchor = null;
        // A new reader entry normally starts at the first post. If this thread has a saved reading
        // place, defer its exact target until the projection exists; hidden/stale posts then use the
        // same deterministic first-visible fallback as every other initial reader entry.
        LocalReadingPosition? initialReadingPosition = resetPage && _selectedThread != id && _largeReader
            ? ReadingPlaceFor?.Invoke(id) : null;
        CancelReferences();
        int request = ++_contentRequest;
        focusIntent?.BeginContent(request);
        _archiveListCancellation?.Cancel();
        _contentCancellation?.Cancel();
        using CancellationTokenSource loading = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _contentCancellation = loading;
        CancellationToken cancellationToken = loading.Token;
        CancelMediaLoad();
        ClosePreview();
        if (resetPage || _selectedThread != id)
        {
            _readerPostId = null;
            _projectionSelectionPost = null;
            // F2 (16.11.2026): the way back to the last read place belongs to the thread it was made in. A load of another thread (a jump from
            // Media, Tagging or the gallery, whose list selection runs under _updatingList and so never reaches the list's own clear) starts
            // without it; the same thread re-read in place (live follow, a list page) keeps it.
            ClearQuoteHistory();
        }
        _retainedMediaPosition = CaptureMediaPosition();
        _mediaProjectionPending = true;
        if (_selectedThread != id) _ = ReleaseInlineVideos(); // R10: another thread starts without players
        _selectedThread = id;
        _postsAnchorOnShow = null;
        _mediaMenuPresenter.Invalidate();
        CloseThreadFind();
        _thread = null;
        _assets = Array.Empty<ArchiveAssetRow>();
        _busy = true;
        _showReader = true;
        // Everything after _busy is set runs inside the try: a failure while the reader is prepared must reach the finally
        // that clears it, or every reader and list action would stay disabled.
        try
        {
            BeginContentFeedback();
            _updatingList = true;
            try
            {
                ArchiveThreadRow[] rows = ArchiveVisibleRows;
                if (rows.Any(row => row.Summary.Id == id) && _archiveSelectionIds.Count == 0)
                {
                    _archiveSelectionIds.Clear(); _archiveSelectionIds.Add(id); _archiveLeadId = id;
                }
                RestoreArchiveSelection(rows);
            }
            finally { _updatingList = false; }
            RenderThread();
            UpdateLayoutMode();
            Message(string.Empty);
            if (focusIntent != null && BeforePassiveReaderContentAsync is { } beforeContent)
            {
                await beforeContent().WaitAsync(cancellationToken);
                if (_ended || request != _contentRequest) return;
            }
            // The catalog is local. Display its posts before touching potentially disconnected media drives.
            ArchivedThreadView? thread = preparedThread;
            if (thread == null)
            {
                await using ArchiveReader reader = await _openReader(cancellationToken);
                thread = await reader.ReadThreadAsync(id, cancellationToken);
            }
            if (_ended || request != _contentRequest) return;
            CloseThreadFind();
            _thread = thread;
            if (thread == null) _mediaProjectionPending = false;
            ReaderSnapshotLoaded();
            _busy = false;
            RenderThread();
            Message(string.Empty);
            if (thread != null)
            {
                MediaLoadTask = LoadMediaAsync(thread);
                if (filenameNavigation == null && _largeReader && DownloadReaderGate.OpensOnMedia(thread.PostCount, thread.Summary.LastCapturedAt))
                    ArchiveContentTabs.SelectedItem = ArchiveMediaTab; // DL-01: nothing to read, so the open lands on the saved media
                if (retainedAnchor != null) await RestoreReaderAnchorAsync(retainedAnchor, restoreFocus: restoreAnchorFocus,
                    focusIntent: focusIntent, preserveTab: true);
                else if (filenameNavigation == null && _largeReader && thread.PostCount > 0)
                {
                    // The first post in the shown order; a view still being prepared is waited for (the identity is not).
                    await AwaitProjectionAsync();
                    if (_ended || request != _contentRequest) return;
                    if (Projection is { Count: > 0 } shown)
                    {
                        string? initialPost = initialReadingPosition is { } saved
                            && ReadingPositionCaptureAllowed?.Invoke() != false
                            && thread.FindPostIndex(saved.PostId) >= 0
                            && shown.PositionOf(saved.PostId) >= 0
                            ? saved.PostId : null;
                        if (initialPost != null)
                        {
                            _unreadMark = ResumeUnreadMark(thread, initialReadingPosition!, fallback: false);
                            if (UnreadBoundary().Count > 0) RenderThread();
                            // Restore the saved scroll/selection anchor without treating this passive
                            // entry as a new conscious reading-position write.
                            await RestoreReaderAnchorAsync(new ReaderAnchor(id, initialPost,
                                initialReadingPosition!.Top, initialReadingPosition.SelectedPostId),
                                focusIntent: focusIntent);
                        }
                        else
                        {
                            await FocusPostAsync(shown[0].Post.PostId,
                                resetPage ? null : _readerInteractionRevision, focusIntent: focusIntent, passiveOpen: true);
                        }
                    }
                    else if (focusIntent != null) focusIntent.Restore(ReaderOriginButton);
                    else ReaderOriginButton.Focus();
                }
                else if (filenameNavigation == null && _largeReader)
                {
                    if (focusIntent != null) focusIntent.Restore(ReaderOriginButton);
                    else ReaderOriginButton.Focus();
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) { if (!_ended && request == _contentRequest) OperationMessage("content", exception.Message, true); }
        finally
        {
            if (ReferenceEquals(_contentCancellation, loading)) _contentCancellation = null;
            if (!_ended && request == _contentRequest)
            {
                _busy = false;
                if (_thread == null)
                {
                    ClearReaderReference();
                    _mediaProjectionPending = false;
                    _retainedMediaPosition = null;
                    ++_mediaPositionRequest;
                }
                UpdateActions();
                QueueLargeReaderListReveal();
            }
        }
    }

    internal Func<ResourceId, CancellationToken, Task<IReadOnlyList<MediaLibraryEntry>>>? ReadParkedMedia { get; set; }

    internal void RefreshParkedMedia(IEnumerable<ResourceId?> resources)
    {
        if (!_ended && _thread?.Summary.Id is { } resource && resources.Contains(resource))
            OpenActions.Start(() => LoadThreadAsync(resource, resetPage: false), "media-trash.thread-refresh");
    }

    private async Task LoadMediaAsync(ArchivedThreadView thread)
    {
        int request = ++_mediaRequest;
        MediaReadAttempt attempt = _mediaRead.Attempt;
        using CancellationTokenSource loading = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _mediaCancellation = loading;
        CancellationToken cancellationToken = loading.Token;
        _mediaLoading = true;
        try
        {
            RequestMediaView();
            var loaded = await Task.Run(async () =>
            {
                // A cancelled NAS operation may still be waiting in the OS. Keep at most one scan
                // running; changing threads cancels queued scans without blocking local post reading.
                await _mediaGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    List<ArchiveAssetRow> assets = new List<ArchiveAssetRow>();
                    ArchiveAssetRatings ratings = new();
                    List<string> warnings = new List<string>();
                    bool hasReservedAssets = false;
                    foreach (string directory in thread.MediaDirectories.DistinctBy(CanonicalMediaDirectory, StringComparer.Ordinal))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        try
                        {
                            MediaAssetSnapshot manifest = await _openMedia(directory, cancellationToken).ConfigureAwait(false);
                            cancellationToken.ThrowIfCancellationRequested();
                            if (manifest.Warning != null) warnings.Add(manifest.Warning);
                            hasReservedAssets |= manifest.HasReservedAssets;
                            for (int offset = 0; offset < manifest.Count; offset += 500)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                assets.AddRange(manifest.GetPage(offset, 500).Select(asset => new ArchiveAssetRow(manifest, asset)
                                {
                                    Ratings = ratings, Thread = thread.Summary.Id
                                }));
                            }
                        }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                        catch (Exception exception) { warnings.Add(directory + ": " + exception.Message); }
                    }
                    IReadOnlyList<MediaLibraryEntry> parked = [];
                    if (hasReservedAssets && ReadParkedMedia is { } readParked)
                    {
                        try { parked = await readParked(thread.Summary.Id, cancellationToken).ConfigureAwait(false); }
                        catch (Exception error) when (DesktopSessionHost.IsMediaTrashError(error)) { }
                    }
                    InitializeArchiveMediaFavorites(thread.Summary, assets, cancellationToken);
                    return (assets: new ArchiveAssetInventory(thread, assets, ratings, cancellationToken), warnings, parked);
                }
                finally { _mediaGate.Release(); }
            }, cancellationToken);
            if (_ended || request != _mediaRequest) return;
            _assets = loaded.assets;
            attempt.Parked = loaded.parked;
            attempt.Incomplete = loaded.warnings.Count > 0;
            OperationMessage("media", string.Join(Environment.NewLine, loaded.warnings), attempt.Incomplete);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            attempt.Incomplete = true;
            if (!_ended && request == _mediaRequest) OperationMessage("media", exception.Message, true);
        }
        finally
        {
            if (ReferenceEquals(_mediaCancellation, loading)) _mediaCancellation = null;
            if (!_ended && request == _mediaRequest)
            {
                _mediaLoading = false;
                _mediaProjectionPending = false;
                attempt.Ready.TrySetResult(_assets);
                UpdateReaderThumbnailsNotice();
                RequestMediaView();
            }
        }
        while (!_ended && request == _mediaRequest)
        {
            Task view = _mediaViewTask;
            await view;
            if (ReferenceEquals(view, _mediaViewTask)) break;
        }
    }

    private void RetryMediaRead(MediaRead read)
    {
        if (_ended || !ReferenceEquals(read, _mediaRead) || !read.Attempt.Incomplete || _mediaLoading || _thread is not { } thread) return;
        CancelReaderMediaActivation();
        CancelPreviewSizePass();
        read.Attempt = new();
        MediaLoadTask = LoadMediaAsync(thread);
        SchedulePreviewPrefetch();
        RefreshMediaSidebar();
    }

    private void CancelMediaLoad()
    {
        CancelReaderMediaActivation();
        CancelPreviewSizePass();
        ClearOperationError("media");
        ++_mediaRequest;
        CancelMediaSelectionProjection();
        _mediaReady.TrySetCanceled();
        _mediaRead = new();
        _mediaCancellation?.Cancel();
        CancelMediaView();
        _mediaLoading = false;
        _mediaProjectionPending = false;
        ++_mediaPositionRequest;
        if (_ended) _retainedMediaPosition = null;
    }

    private void RenderThread() => RenderThreadWithReplies(null);

    private void RenderThreadWithReplies(InlineRepliesSnapshot? replies)
    {
        if (_readerProjectionParked) return;
        CloseQuotePreview();
        if (_thread == null) CancelProjectionBuild();
        ResourceId? threadId = _thread?.Summary.Id ?? _selectedThread;
        SwitchReplyDraftThread(threadId);
        if (_projection is { } previous && previous.Thread.Summary.Id != threadId) _projection = null;
        if (_quoteGraph is { } graph && graph.Thread != threadId) _quoteGraph = null;
        UpdateReaderThreadActions();
        UpdateArchiveSelectHint();
        ArchiveContentTabs.IsVisible = _thread != null;
        UpdateReaderThreadFavorite();
        DateTimeOffset now = DateTimeOffset.Now;
        ReaderPostProjection? projection = _thread != null ? ResolveProjection(out _) : null;
        PresentReaderTitle();
        ValidateReaderReference();
        RefreshReaderHeaderMetadata(ReaderViewStatus(projection), now);
        UpdateReaderThumbnailsNotice();
        CancelInlineReplies();
        SwitchReplyCountSnapshot();
        BeginPostInteraction(threadId, replies);
        CancelPreviewWork();
        if (_thread != null)
        {
            string? openingPost = ArchivePresentation.OpeningPostId(_thread);
            (string? unreadFirst, int unreadCount) = UnreadBoundary();
            // The reading-mark line sits on the first shown post at or after the first new one; its count stays the thread's.
            string? unreadCarrier = null;
            if (unreadFirst != null && projection != null && projection.NearestPosition(unreadFirst) is >= 0 and var carrier
                && projection[carrier].ThreadIndex >= _thread.FindPostIndex(unreadFirst))
                unreadCarrier = projection[carrier].Post.PostId;
            _unreadFirstNewId = unreadCarrier;
            ArchivedThreadView current = _thread;
            DateTimeOffset? openingPostAt = openingPost != null && current.FindPostIndex(openingPost) is >= 0 and var openingIndex
                ? current.Posts[openingIndex].PostedAt : null;
            PostRowContext context = new(current, openingPost, openingPostAt, now, unreadCarrier, unreadCount,
                _readerView.HideMedia, projection?.IsOrdered == true, _mediaRead, _postInteraction);
            ReaderPostRows? posts = projection == null ? null : new(projection, entry => BuildPostRow(entry, context), context.HideMedia);

            int selected = -1;
            if (projection != null && _projectionSelectionPost is { } target)
            {
                selected = projection.NearestPosition(target);
                _projectionSelectionPost = null;
            }
            if (selected < 0 && _readerPostId is { } retained && projection != null)
                selected = projection.PositionOf(retained);
            if (selected < 0 && projection is { Count: > 0 }) selected = 0;

            BeginPostPreviews(current.Summary.Id);
            BeginInlineReplies(posts);
            ListBox postList = ArchivePosts;
            // Only a new snapshot or view rebuild replaces the virtualizer's index space.
            postList.ItemsSource = null;
            if (postList.Scroll is ScrollViewer scroll) scroll.Offset = default;
            postList.ItemsSource = posts;
            if (projection != null) _readerPostId = selected >= 0 ? projection[selected].Post.PostId : null;
            postList.SelectedIndex = selected;
            UpdateReaderNavigation();
            SchedulePreviewPrefetch();
        }
        else { ArchivePosts.ItemsSource = null; _unreadFirstNewId = null; }
        // No captured text, a view still being prepared, or a view nothing passes.
        string? noPosts = _thread == null ? null : _thread.PostCount == 0 ? "archive.noPosts"
            : projection == null ? "reader.view.preparing" : projection.Count == 0 ? "reader.view.empty" : null;
        TextBlock noPostsText = ArchiveNoPosts;
        noPostsText.IsVisible = noPosts != null;
        if (noPosts != null && !Equals(noPostsText.Tag, noPosts)) { noPostsText.Tag = noPosts; noPostsText.Text = Texts.T(noPosts); }
        Dispatcher.UIThread.Post(UpdateUnreadReturn, DispatcherPriority.Background);
        RequestMediaView();
        AnnounceProjection();
        RefreshThreadFindSpoilers();
    }

    private readonly record struct PostRowContext(ArchivedThreadView Thread, string? OpeningPost,
        DateTimeOffset? OpeningPostAt, DateTimeOffset RenderedAt, string? UnreadCarrier, int UnreadCount,
        bool HideMedia, bool SuppressReplyToggle, MediaRead Media, PostInteraction Interaction);

    // One row in the shown order. A placeholder keeps no attachments, so it never offers or loads media.
    private ArchivePostRow BuildPostRow(ReaderPostEntry entry, PostRowContext context)
    {
        CapturedPost post = entry.Post;
        ArchivedThreadView thread = context.Thread;
        ResourceId threadId = thread.Summary.Id;
        ReaderPostVerdict verdict = entry.Verdict;
        bool stub = verdict.Visibility == ReaderPostVisibility.Stub;
        (string text, IReadOnlyList<ArchiveTextMark> marks) = stub ? (string.Empty, Array.Empty<ArchiveTextMark>())
            : ArchiveText.PlainTextWithMarks(post.Html);
        IReadOnlyList<ArchiveQuoteRow> quotes = stub ? Array.Empty<ArchiveQuoteRow>()
            : Array.AsReadOnly(ArchiveQuoteParser.Parse(threadId, thread.Summary.Url, post, text)
                .Select(quote => new ArchiveQuoteRow(quote) { IsDead = ArchiveQuoteRow.IsUnavailable(thread, quote) }).ToArray());
        if (text.Length > ReaderBodyFormatting.DisplayTextLimit) text = text[..ReaderBodyFormatting.DisplayTextLimit] + "\n\n" + Texts.T("archive.displayLimit");
        // A post without text of its own (after trimming) shows its images larger (R6); hidden media and stubs keep the ordinary width.
        bool opening = post.PostId == context.OpeningPost;
        int textlessWidth = !opening && !stub && !context.HideMedia && post.Attachments is { Count: > 0 } && string.IsNullOrWhiteSpace(text)
            ? ReaderDisplayPreferences.EffectiveTextlessWidth(ReaderThumbnailWidth, _readerDisplayPreferences.Media, _largeReader)
            : 0;
        // R11: several images and little text make a two-column grid (the media column keeps its width; each tile is half of it).
        int shownImages = stub || context.HideMedia ? 0 : post.Attachments?.Count ?? 0;
        int columnWidth = opening ? _readerDisplayPreferences.OpeningMediaWidth : textlessWidth > 0 ? textlessWidth : ReaderThumbnailWidth;
        // Only when two tiles fit into the column (N7): below that the images keep their ordinary width, one per line.
        bool grid = !opening && ReaderMediaMultiRules.UseGrid(_readerDisplayPreferences.Media, shownImages, text, columnWidth);
        int tileWidth = grid ? ReaderMediaMultiRules.TileWidth(columnWidth) : columnWidth;
        IReadOnlyList<ArchiveAttachmentRow> attachments = stub ? Array.Empty<ArchiveAttachmentRow>()
            : Array.AsReadOnly((post.Attachments ?? Array.Empty<CapturedAttachment>()).Select(attachment => CreateAttachmentRow(threadId, attachment, post, context.Media, tileWidth, opening)).ToArray());
        ArchivePostRow row = new(post.PostId, stub ? string.Empty : post.Subject ?? string.Empty, text, attachments)
        {
            Author = post.Author ?? string.Empty,
            Posted = ReaderDateText.Posted(post.PostedAt, this.ReaderDateStyle, context.OpeningPostAt, context.RenderedAt),
            PostedFull = ReaderDateText.PostedFull(post.PostedAt),
            IsDeleted = post.IsDeleted,
            IsOpeningPost = opening,
            UnreadCount = post.PostId == context.UnreadCarrier ? context.UnreadCount : 0,
            Marks = marks,
            StartExpanded = _expandedPosts.Contains((threadId, post.PostId)),
            ExpandedChanged = open => SetPostExpanded(threadId, post.PostId, open),
            Quotes = quotes,
            ThreadIndex = entry.ThreadIndex,
            Depth = entry.Depth,
            ParentId = entry.ParentIndex >= 0 && entry.ParentIndex < thread.PostCount ? thread.Posts[entry.ParentIndex].PostId : null,
            IsStub = stub,
            StubText = stub ? ReaderStubText(post.PostId, verdict.Reason) : string.Empty,
            IsHighlighted = (verdict.Marks & ReaderPostMarks.Highlight) != 0,
            IsRevealed = (verdict.Marks & ReaderPostMarks.Revealed) != 0,
            MediaHidden = context.HideMedia && attachments.Count > 0,
            MediaWidth = grid || opening ? columnWidth : textlessWidth,
            MediaGrid = grid,
            SuppressReplyToggle = context.SuppressReplyToggle
        };
        foreach (ArchiveAttachmentRow attachment in attachments)
        {
            ConfigureReaderAttachmentFavorite(context.Thread.Summary, context.Media, row.Id, attachment);
            if (row.ShowsMedia) ReservePreviewSize(threadId, row.Id, attachment);
        }
        RestorePostInteraction(row, context.Interaction, threadId);
        row.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(ArchivePostRow.SpoilersRevealed)
                && ArchivePosts.ItemsSource is ReaderPostRows rows && rows.IndexOf(row) >= 0)
                RefreshThreadFindSpoilers();
        };
        return row;
    }

    private void RenderMedia()
    {
        if (_archiveFavoritesOnly) ++_mediaFavoriteRevision;
        RequestMediaView();
    }

    private void CancelMediaView()
    {
        _mediaViewCancellation?.Cancel();
        _mediaViewRequested = _mediaViewPublished = null;
        _publishedMediaRatings = ArchiveRatingSnapshot.Empty;
        _pendingMediaSelection.Clear();
        _mediaViewTask = Task.CompletedTask;
    }

    private void RequestMediaView()
    {
        if (_ended || _readerProjectionParked) return;
        MediaViewInput input = new(_assets, _selectedThread, _allVersions, _archiveFavoritesOnly,
            _archiveFavoritesOnly ? _mediaFavoriteRevision : 0, IsArchiveFavorite, _mediaSort, _mediaRatingFilter,
            _mediaRatingRevision, GetMediaRating);
        if (input == _mediaViewRequested)
        {
            if (input == _mediaViewPublished)
                PublishMediaView(input, new(CurrentMediaOrder, _publishedMediaRatings, null));
            return;
        }

        CloseMediaSelectionOverflow();
        _mediaViewCancellation?.Cancel();
        _mediaViewRequested = input;
        if (_assets is not ArchiveAssetInventory) ConfigureArchiveMediaFavorites();
        MediaViewInput? previous = _mediaViewPublished;
        ArchiveRatingSnapshot? cached = previous != null
            && ReferenceEquals(previous.Rows, input.Rows) && previous.Thread == input.Thread
            && previous.RatingRevision == input.RatingRevision && previous.ReadRating == input.ReadRating ? _publishedMediaRatings : null;
        bool reuseOrder = previous != null && input.Sort != 3 && input.RatingFilter == 0
            && (previous with { RatingRevision = input.RatingRevision, ReadRating = input.ReadRating }) == input;
        MediaOrder order = CurrentMediaOrder;
        MediaIdentity[] previousOrder = order.Count == 0 ? _retainedMediaPosition?.Order ?? [] : order.Order;
        _mediaViewTask = BuildMediaViewAsync(input, cached, order, previousOrder, reuseOrder);
    }

    private async Task BuildMediaViewAsync(MediaViewInput input, ArchiveRatingSnapshot? cached, MediaOrder order,
        MediaIdentity[] previousOrder, bool reuseOrder)
    {
        using CancellationTokenSource loading = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _mediaViewCancellation = loading;
        CancellationToken token = loading.Token;
        try
        {
            // Keep small tab changes immediate and move large row sets off the dispatcher.
            const int inlineRowLimit = 512;
            MediaViewResult view = input.Rows is not ArchiveAssetInventory || input.Rows.Count <= inlineRowLimit
                ? BuildMediaView(input, cached, order, previousOrder, reuseOrder, token)
                : await Task.Run(() => BuildMediaView(input, cached, order, previousOrder, reuseOrder, token), token);
            if (_ended || token.IsCancellationRequested || !ReferenceEquals(_mediaViewRequested, input)) return;
            PublishMediaView(input, view);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!_ended && ReferenceEquals(_mediaViewRequested, input))
            {
                _mediaViewRequested = null;
                Message(error.Message, true);
            }
        }
        finally { if (ReferenceEquals(_mediaViewCancellation, loading)) _mediaViewCancellation = null; }
    }

    private void PublishMediaView(MediaViewInput input, MediaViewResult view)
    {
        using var measurement = PerformanceDiagnostics.Measure("archive.media.publish", request: _mediaRequest);
        PerformanceDiagnostics.Record("archive.media.rows", request: _mediaRequest, value: view.Order.Count);
        CloseMediaSelectionOverflow();
        bool ratingsChanged = _mediaViewPublished?.RatingRevision != input.RatingRevision && _mediaViewPublished?.Rows == input.Rows;
        bool rebind = !ReferenceEquals(_shownMedia, view.Order) || input.Thread != _shownMediaThread || _rebindLocalizedMedia;
        MediaPosition? position = rebind ? CaptureMediaPosition() ?? (_retainedMediaPosition?.Order.FirstOrDefault().Thread == input.Thread
            ? _retainedMediaPosition : null) : null;
        bool selectionRemoved = ratingsChanged && position?.Selection.Any(key => view.Order.IndexOf(key) < 0) == true;
        _mediaViewPublished = input;
        _publishedMediaRatings = view.Ratings;
        PublishMediaRatings(view.Ratings);
        DataGrid grid = ArchiveMediaGrid;
        ListBox tiles = ArchiveMediaTiles;
        MediaOrder shown = view.Order;
        if (rebind)
        {
            _rebindingMedia = true;
            try
            {
                if (_rebindLocalizedMedia) { grid.ItemsSource = null; tiles.ItemsSource = null; }
                grid.ItemsSource = shown;
                tiles.ItemsSource = shown;
            }
            finally { _rebindingMedia = false; }
            _rebindLocalizedMedia = false;
            _shownMedia = shown;
            _shownMediaThread = input.Thread;
            if (shown.Count > 0)
            {
                _retainedMediaPosition = null;
                RestoreMediaPosition(position, view.Transition);
            }
            else
            {
                ++_mediaPositionRequest;
                _retainedMediaPosition = _mediaProjectionPending || _mediaLoading || _busy ? position : null;
            }
        }
        TextBlock empty = ArchiveNoMedia;
        string emptyKey = _mediaLoading ? "archive.loadingMedia"
            : _archiveFavoritesOnly ? "archive.noFavorites"
            : (_thread?.MediaPositions.Count ?? 0) > 0 ? "archive.noMedia" : "emptyState.archive.noMediaDescription";
        empty.Tag = emptyKey;
        empty.Text = Texts.T(emptyKey);
        ArchiveNoMediaState.RefreshAutomation();
        empty.IsVisible = shown.Count == 0;
        ArchiveNoMediaState.IsVisible = shown.Count == 0;
        LocalizeArchiveMediaEmptyState();
        UpdateSavedMediaTabHeader();
        UpdateActions();
        FollowSavedMediaSelection();
        RefreshRealizedArchiveFavorites();
        if (ratingsChanged) CompleteMediaRatingRefresh(selectionRemoved);
        else if (rebind && !ArchiveMediaTab.IsSelected) RefreshMediaSidebarDecisions();
    }

    private void UpdateSavedMediaTabHeader()
    {
        double readerWidth = TopLevel.GetTopLevel(this)?.ClientSize.Width ?? Bounds.Width;
        bool compact = readerWidth > 0 && readerWidth < ReaderHeaderDetails.CompactStatusBelow;
        string header = _thread?.MediaPositions.Count is > 0 and var total
            ? Texts.T(compact ? "detail.mediaCount" : "archive.mediaCount", total.ToString("N0", Texts.Culture))
            : Texts.T(compact ? "detail.mediaTab" : "archive.media");
        if (!Equals(ArchiveMediaTab.Header, header)) ArchiveMediaTab.Header = header;
    }

    private static MediaViewResult BuildMediaView(MediaViewInput input, ArchiveRatingSnapshot? cached,
        MediaOrder previous, MediaIdentity[] previousOrder, bool reuseOrder, CancellationToken token)
    {
        using var measurement = PerformanceDiagnostics.Measure("archive.media.project");
        ArchiveRatingSnapshot ratings = cached ?? ReadMediaRatings(input, token);
        if (reuseOrder) return new(previous, ratings, null);
        if (input.Rows.Count == 0) return new(MediaOrder.Empty, ratings, null);
        Dictionary<MediaAssetSnapshot, string> directories = new();
        List<ArchiveAssetRow> rows = new();
        foreach (ArchiveAssetRow row in input.Rows)
        {
            token.ThrowIfCancellationRequested();
            if ((!input.AllVersions && !row.Asset.IsCurrent)
                || (input.FavoritesOnly && (row.FavoriteEntry == null || input.IsFavorite?.Invoke(row.FavoriteEntry) != true))
                || (ratings.Error == null && !MeowChan.Ratings.MediaRatingProjection.Matches(ratings.For(row), input.RatingFilter))) continue;
            rows.Add(row);
            if (!directories.ContainsKey(row.Manifest)) directories.Add(row.Manifest, CanonicalMediaDirectory(row.Manifest.Directory));
        }
        IOrderedEnumerable<ArchiveAssetRow> ordered = input.Sort switch
        {
            1 => rows.OrderBy(row => row.Asset.Length),
            2 => rows.OrderBy(row => row.Asset.Sha256, StringComparer.Ordinal),
            3 when ratings.Error == null => rows.OrderByDescending(row => MeowChan.Ratings.MediaRatingProjection.SortRank(ratings.For(row))).ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase),
            _ => rows.OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
        };
        ArchiveAssetRow[] sorted = ordered.ThenBy(row => directories[row.Manifest], StringComparer.Ordinal)
            .ThenBy(row => row.Asset.AssetId, StringComparer.Ordinal).ToArray();
        token.ThrowIfCancellationRequested();
        if (previous.Order.FirstOrDefault().Thread == input.Thread && sorted.SequenceEqual(previous, ReferenceEqualityComparer.Instance))
            return new(previous, ratings, null);
        MediaOrder order = sorted.Length == 0 ? MediaOrder.Empty : new(sorted, input.Thread, directories);
        if (order.Count == 0 || previousOrder.FirstOrDefault().Thread != input.Thread) return new(order, ratings, null);
        int[] successors = new int[previousOrder.Length];
        int successor = -1;
        for (int i = previousOrder.Length - 1; i >= 0; i--)
        {
            int current = order.IndexOf(previousOrder[i]);
            if (current >= 0) successor = current;
            successors[i] = successor;
        }
        return new(order, ratings, new(previousOrder, successors));
    }

    private IReadOnlyList<ArchiveAssetRow> VisibleAssets() => _shownMediaThread == _selectedThread ? _shownMedia : Array.Empty<ArchiveAssetRow>();

    private void UpdateActions()
    {
        UpdateFilenameSearchActions();
        UpdateFeedbackVisuals();
        UpdateMediaRatingAction();
        UpdateMediaSelectionBar();
        UpdateThreadFavoriteActions();
        UpdatePrivateTagActions();
        UpdateHashSearchAction();
        UpdateArchiveCleanupAction();
        ArchivePostLinkOpen.IsEnabled = CanOpenPostLink;
        UpdateReaderCopyPostLink();
        UpdateTransferPreviewAction();
        UpdateTransferExportAction();
        UpdateArchiveSelectionActions();
        UpdateReaderNavigation();
        UpdateReaderThreadActions();
        bool ready = _available && !_busy && !_ended && !IsFilenameSearchOpen;
        bool readReady = CanRead && !_busy && !_ended && !IsFilenameSearchOpen; // list/search/paging/reading only
        ArchiveThreads.IsEnabled = ArchiveThreadTable.IsEnabled = !_archiveListProvisional;
        SearchArchiveButton.IsEnabled = ArchiveScope == MeowChan.Desktop.Controls.SearchScope.Text ? readReady : CanRunArchiveScope;
        UpdateSearchActions(readReady);
        RefreshArchiveSearchContext();
        ArchiveResetFilters.IsEnabled = readReady;
        UpdateResultsExportAction(ready);
        ExportArchiveButton.IsEnabled = ready && _selectedThread != null && !_exportRunning;
        UpdateQuoteHistoryActions();
        RefreshArchiveButton.IsEnabled = CanRefreshArchive;
        PreviousThreadsButton.IsEnabled = readReady && _listOffset > 0;
        NextThreadsButton.IsEnabled = readReady && _listOffset + _archivePageSize < _listTotal;
        ArchiveOpenGallery.IsEnabled = ready && _selectedThread != null;
        ArchiveReadPosts.IsEnabled = CanExpandReader;
        ArchiveResultsGallery.IsEnabled = ResultActionsReady && _listTotal > 0;
        RefreshArchiveResultActions();
        ApplyReaderWorkView();
        UpdateArchiveSelectHint();
    }
    private static string PageLabel(int offset, int total, int pageSize = BacklinksPageSize) =>
        Texts.T("archive.itemRange", total == 0 ? 0 : offset + 1, Math.Min(offset + Math.Max(1, pageSize), total), total);

    /// <summary>Starts or stops post capture for the open thread (the "Thread" menu's capture entry).</summary>
    internal async Task ToggleThreadCaptureAsync()
    {
        if (_ended || _busy || !_available || _thread == null || _setCapture == null) return;
        ResourceId id = _thread.Summary.Id;
        bool enabled = !_thread.Summary.CaptureEnabled;
        CancelReferences();
        int request = ++_contentRequest;
        _busy = true;
        try
        {
            ClearOperationError("action");
            UpdateActions();
            await _setCapture(id, enabled);
        }
        catch (Exception exception) { if (!_ended && request == _contentRequest) Message(exception.Message, true); return; }
        finally { if (!_ended && request == _contentRequest) { _busy = false; UpdateActions(); } }
        if (!_ended && request == _contentRequest && _selectedThread == id) await LoadThreadAsync(id, resetPage: false);
    }

    private ArchiveAttachmentRow CreateAttachmentRow(ResourceId resource, CapturedAttachment attachment, CapturedPost post,
        MediaRead read, int widthOverride = 0, bool opening = false)
    {
        string postId = post.PostId;
        bool large = _largeReader;
        int thumbnailWidth = widthOverride > 0 ? widthOverride : ReaderDisplayPreferences.EffectiveThumbnailWidth(ReaderThumbnailWidth, large);
        global::MeowChan.Desktop.ReaderDisplayPreferences.ThumbnailDecodeBounds bounds =
            global::MeowChan.Desktop.ReaderDisplayPreferences.DecodeBoundsForWidth(thumbnailWidth, large);
        ArchiveAttachmentRow row = new(attachment);
        async Task<GalleryEntry?> ResolveAsync(CancellationToken cancellationToken)
        {
            MediaReadAttempt attempt = read.Attempt;
            IReadOnlyList<ArchiveAssetRow> assets = await attempt.Ready.Task.WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            GalleryEntry? entry = await Task.Run(() =>
            {
                if (attempt.Parked.Any(occurrence => LegacyTrashSelection.MatchesAttachment(occurrence, postId, attachment)))
                    throw new ArchiveAttachmentNotSavedException("mediaTrash.inTrash");
                if (assets is not ArchiveAssetInventory inventory) return null;
                ResolvedMediaAttachment? resolved = inventory.Resolver.ResolveForDisplay(resource, postId, attachment,
                    reportReadErrors: true, cancellationToken: cancellationToken);
                return resolved == null ? null : new GalleryEntry(new(resource, resolved.Snapshot.Directory, resolved.Asset.AssetId),
                    resolved.Snapshot, resolved.Asset, post, attachment, !resolved.Asset.IsCurrent, false) { AttachmentResolution = resolved };
            }, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (entry == null && attempt.Incomplete)
                throw new ArchiveAttachmentNotSavedException("archive.previewMediaReadFailed");
            GalleryEntry? PublishEntry()
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_ended || !ReferenceEquals(read, _mediaRead) || !ReferenceEquals(read.Attempt, attempt))
                    throw new OperationCanceledException();
                if (row.PreferredSavedVersion is { } preferred && entry?.AttachmentResolution?.SavedVersions?.FirstOrDefault(version =>
                    version.Snapshot.Directory == preferred.Directory && version.Asset.AssetId == preferred.AssetId) is { } version)
                    entry = entry.WithSavedVersion(version);
                row.SetDisplayEntry(entry);
                return entry;
            }
            return Dispatcher.UIThread.CheckAccess() ? PublishEntry() : await Dispatcher.UIThread.InvokeAsync(PublishEntry);
        }

        // One decode at explicit bounds serves the ordinary preview, the enlarged focused card and the hover preview. Only the ordinary
        // size is kept by its bytes (a kept preview is leased at once, with no slot); the enlarged ones are held by their one view.
        async Task<Bitmap?> Load(int maximumWidth, int maximumHeight, bool keep, CancellationToken cancellationToken, bool small = false,
            ThumbnailDecodePriority priority = ThumbnailDecodePriority.Image)
        {
            using CancellationTokenSource loading = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
            GalleryEntry entry = await ResolveAsync(loading.Token) ?? throw new ArchiveAttachmentNotSavedException("archive.notSaved");
            ArchiveAssetRow match = new(entry.Manifest, entry.Asset);
            // The normal-size previews are kept by their bytes (the large ones are about 3 MiB each and are not), so scrolling the
            // reader back shows them at once. The image size is the tile default, so the media page and the archive tiles share it.
            bool video = !match.Asset.PreviewOnly && SavedMediaTypes.Classify(match.Asset.OriginalFileName ?? match.Asset.Path) == SavedMediaKind.Video;
            // The strip's small previews (a few KiB each) are kept even in the large reader; its large decodes are not.
            string? key = large && !small || !keep ? null : MediaTileThumbnails.ByteKey(match.Asset,
                video ? $"@poster{maximumWidth}x{maximumHeight}"
                    : maximumWidth == 240 && maximumHeight == 180 ? string.Empty
                    : $"@reader{maximumWidth}x{maximumHeight}");
            // A kept preview is leased at once (no slot, no thread hop); only a real decode takes a slot, images before posters.
            loading.Token.ThrowIfCancellationRequested(); // Coverage can change while waiting for the manifests.
            if (video)
                return await MediaTileThumbnails.LoadPosterAsync(match.Manifest, match.Asset,
                    posterCacheDirectory: null,
                    maximumWidth, maximumHeight, key, loading.Token, _thumbnailGate, useFailureBackoff: false).ConfigureAwait(false);
            if (entry.IsDifferentSavedVersion && key != null)
            {
                await Task.Run(async () =>
                {
                    await using Stream verified = await match.Manifest.OpenSessionVerifiedReadAsync(match.Asset.AssetId,
                        MediaTileThumbnails.Verified, loading.Token).ConfigureAwait(false);
                }, loading.Token).ConfigureAwait(false);
            }
            // P-063: views missing the same key share one decode, each with its own lease and cancellation.
            return await MediaTileThumbnails.KeepGatedAsync(_thumbnailGate, priority, key,
                decodeToken => Task.Run(() => DecodeThumbnailAsync(match, decodeToken,
                    maximumWidth, maximumHeight, MediaTileThumbnails.Verified, persistTile: key != null), decodeToken), loading.Token).ConfigureAwait(false);
        }
        row = row with
        {
            LargePreview = large,
            ThumbnailWidth = thumbnailWidth,
            // A textless post's frame keeps the reader's height-to-width proportion at its wider width.
            ThumbnailMaxHeight = opening ? thumbnailWidth : widthOverride > 0
                ? (int)Math.Round(thumbnailWidth * MediaFramePanel.MaximumHeight(large) / MediaFramePanel.MaximumWidth(large)) : 0,
            LoadThumbnail = cancellationToken => Load(bounds.MaximumWidth, bounds.MaximumHeight, keep: true, cancellationToken),
            RetryMediaRead = () => RetryMediaRead(read),
            // Preloading (ArchivePage.PreviewReservation) never gets a slot before a visible image or poster; the large reader keeps no decodes to preload into.
            PrefetchThumbnail = large ? null : cancellationToken => Load(bounds.MaximumWidth, bounds.MaximumHeight, keep: true, cancellationToken,
                priority: ThumbnailDecodePriority.Prefetch),
            LoadSized = (maximumWidth, maximumHeight, cancellationToken) => Load(maximumWidth, maximumHeight, keep: false, cancellationToken),
            LoadStripThumbnail = (maximumWidth, maximumHeight, cancellationToken) => Load(maximumWidth, maximumHeight, keep: true, cancellationToken, small: true),
            ResolveEntry = ResolveAsync,
            AllowsHoverPreview = () => _revealedPosts.Contains(postId) || !PostFilterConceals(post),
            CheckHoverContentOnWorker = BooruMediaIdentity.IsProviderNamespace(resource)
                ? () => BooruMediaIdentity.IsBooruThread(resource) && ReaderHoverPrivacy?.Invoke(resource) == true
                : null,
            OpenPreview = () => OpenActions.Start(async () =>
            {
                if (_ended || _lifetime.IsCancellationRequested || IsReaderDialogOpen || _busy || !_available) return;
                MediaReadAttempt attempt = read.Attempt;
                int content = _contentRequest, focus = _readerFocusRequest;
                object? selected = ArchivePosts.SelectedItem;
                bool Current() => !_ended && !IsReaderDialogOpen && !_busy && _available && !_obscuredByGallery
                    && content == _contentRequest && focus == _readerFocusRequest && ReferenceEquals(selected, ArchivePosts.SelectedItem)
                    && ReferenceEquals(read, _mediaRead) && ReferenceEquals(attempt, read.Attempt);
                // While the local manifest scan still runs (a slow or sleeping drive), the click waits for it instead of doing nothing (audit 16.11.2026);
                // a scan that is replaced (another thread) or fails opens nothing, and the state is checked again after the wait.
                GalleryEntry? match;
                try
                {
                    match = await ResolveAsync(_lifetime.Token);
                    if (!Current()) return;
                    if (match is { } entry && !await Task.Run(() => File.Exists(entry.Asset.Path), _lifetime.Token)) match = null;
                }
                catch (OperationCanceledException) { return; }
                catch (IOException exception)
                {
                    if (ReferenceEquals(read, _mediaRead) && !_ended) Message(exception.Message, true);
                    return;
                }
                if (!Current()) return;
                if (match != null && OpenGallery != null)
                    await OpenGallery(resource, new GalleryEntryKey(match.Key, postId, attachment.Position), this);
                else if (match == null) Message(Texts.T("archive.notSaved"));
            }, "archive.attachment.preview")
        };
        return row;
    }

    // The row stands for the opening post's first medium; when that one is not saved locally, the load shows the first saved one
    // instead (and the tooltip and badges follow the shown medium).
    internal Func<long>? ListPreviewContentRevision { get; set; }

    private ArchiveAttachmentRow CreateListPreviewRow(ArchiveThreadSummary summary, string? postId, IReadOnlyList<CapturedAttachment> candidates)
    {
        ArchiveAttachmentRow row = new(candidates[0]);
        long request = 0;
        row = row with
        {
            Compact = true,
            LoadListPreview = (width, height, bindingCurrent, present, token) =>
            {
                token.ThrowIfCancellationRequested();
                long revision = ++request;
                row.ShownAttachment = null;
                row.SetDisplayEntry(null);
                bool Current() => revision == request && bindingCurrent();
                if (candidates.All(item => item.IsDeleted))
                {
                    if (Current()) present(null);
                    return Task.CompletedTask;
                }
                return LoadListThumbnailAsync(summary, postId, new PixelSize(width, height), Current, (entry, bitmap) =>
                {
                    row.ShownAttachment = entry?.Attachment;
                    row.SetDisplayEntry(entry);
                    present(bitmap);
                }, token);
            },
            OpenListPreview = origin => OpenActions.Start(() => OpenThreadListMediumAsync(row, origin), "archive.attachment.preview")
        };
        return row;
    }

    private Task LoadListThumbnailAsync(ArchiveThreadSummary summary, string? postId, PixelSize size, Func<bool> bindingCurrent,
        Action<GalleryEntry?, Bitmap?> publish, CancellationToken cancellationToken)
    {
        long? permission = ListPreviewContentRevision?.Invoke();
        bool provider = BooruMediaIdentity.IsProviderNamespace(summary.Id);
        bool AllowsPresentation() => !_ended && CanRead && !_obscuredByGallery
            && (!provider || ListPreviewContentRevision?.Invoke() == permission)
            && CanShowArchiveDialogMedia;

        return Task.Run(async () =>
        {
            if (postId == null || _openReader is not { } openReader) return;
            using CancellationTokenSource loading = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
            ArchiveListThumbnails.ImageOccurrence? occurrence = null;
            Bitmap? bitmap = null;
            try
            {
                GalleryEntry? entry = null;
                if (!provider || SnapshotArchiveDialogContent?.Invoke()?.Invoke(summary.Id) == true)
                {
                    await using ArchiveReader reader = await openReader(loading.Token);
                    ArchiveReader.ListPreviewPost? preview = await reader.ReadListPreviewPostAsync(summary.Id, postId, loading.Token);
                    var chosen = preview == null ? null : await ReadListPreviewAsync(summary.Id, preview.MediaDirectories, preview.ProfileDirectory,
                        postId, preview.Candidates, loading.Token);
                    loading.Token.ThrowIfCancellationRequested();
                    if (chosen is { } selected && preview != null)
                    {
                        ResolvedMediaAttachment resolved = selected.Resolved;
                        entry = new GalleryEntry(new(summary.Id, resolved.Snapshot.Directory, resolved.Asset.AssetId),
                            resolved.Snapshot, resolved.Asset, preview.Post, selected.Attachment, !resolved.Asset.IsCurrent, false)
                        { AttachmentResolution = resolved };
                        ArchiveAssetRow assetRow = new(resolved.Snapshot, resolved.Asset);
                        if (ArchiveListThumbnails.Kind(assetRow) == SavedMediaKind.Image) occurrence = new(assetRow);
                        bitmap = occurrence?.TryGetCachedSized(size) ?? await ArchiveListThumbnails.LoadAsync(assetRow, posterCacheDirectory: null, loading.Token,
                            _thumbnailGate, target: size, verifyOccurrence: true, imageOccurrence: occurrence);
                    }
                }
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    loading.Token.ThrowIfCancellationRequested();
                    if (!bindingCurrent()) return;
                    if (!AllowsPresentation() || occurrence?.IsCurrent() == false)
                    {
                        publish(null, null);
                        return;
                    }
                    publish(entry, bitmap);
                    bitmap = null; // The view now owns the lease.
                }, DispatcherPriority.Normal, loading.Token);
            }
            finally
            {
                if (bitmap != null) MediaTileThumbnails.Release(bitmap);
                occurrence?.Dispose();
            }
        }, cancellationToken);
    }

    internal static async Task<(CapturedAttachment Attachment, ResolvedMediaAttachment Resolved)?> ReadListPreviewAsync(
        ResourceId resource, IReadOnlyList<string> directories, string? profileDirectory, string postId,
        IEnumerable<CapturedAttachment> candidates, CancellationToken token)
    {
        List<MediaAssetSnapshot> manifests = new();
        foreach (string directory in directories)
        {
            try { manifests.Add(await MediaAssetReader.OpenAsync(directory, profileDirectory, token).ConfigureAwait(false)); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { }
        }
        token.ThrowIfCancellationRequested();
        return SelectListPreview(manifests, resource, postId, candidates);
    }

    /// <summary>
    /// The medium a thread-list row shows: the first of the opening post's attachments (position order) whose saved file is a
    /// previewable image or video; when none is previewable the first saved one (nothing is drawn for it); null when none is saved.
    /// A deleted attachment is skipped. A single medium behaves as before: shown when saved, otherwise nothing.
    /// </summary>
    internal static (CapturedAttachment Attachment, ResolvedMediaAttachment Resolved)? SelectListPreview(
        IReadOnlyList<MediaAssetSnapshot> manifests, ResourceId resource, string postId, IEnumerable<CapturedAttachment> candidates)
    {
        (CapturedAttachment Attachment, ResolvedMediaAttachment Resolved)? firstSaved = null;
        foreach (CapturedAttachment candidate in candidates.OrderBy(item => item.Position))
        {
            if (candidate.IsDeleted) continue;
            ResolvedMediaAttachment? resolved = MediaAttachmentResolver.ResolveOrPreview(manifests, resource, postId, candidate);
            if (resolved == null) continue;
            string classifyPath = resolved.Asset.PreviewFileName;
            if (SavedMediaTypes.Classify(classifyPath) is SavedMediaKind.Image or SavedMediaKind.Video)
                return (candidate, resolved);
            firstSaved ??= (candidate, resolved);
        }
        return firstSaved;
    }

    internal static string? FormatArchiveThumbnailsNotice(ThreadSourceState sourceState, IEnumerable<MediaAssetReference> assets) =>
        ArchiveThumbnailsNoticeKey(sourceState, assets) is { } key ? Texts.T(key) : null;

    internal static string? ArchiveThumbnailsNoticeKey(ThreadSourceState sourceState, IEnumerable<MediaAssetReference> assets)
    {
        if (sourceState != ThreadSourceState.Archived) return null;
        bool hasPreviewOnly = false, hasOriginal = false;
        foreach (MediaAssetReference asset in assets)
        {
            if (!asset.IsCurrent) continue;
            if (asset.PreviewOnly) hasPreviewOnly = true;
            else if (asset.Variant == "original") hasOriginal = true;
        }
        if (!hasPreviewOnly) return null;
        return hasOriginal ? "archive.someThumbnailsOnly" : "archive.thumbnailsOnly";
    }

    private void UpdateReaderThumbnailsNotice()
    {
        string? notice = _thread == null ? null : _assets is ArchiveAssetInventory inventory
            ? inventory.ThumbnailsNoticeKey is { } key ? Texts.T(key) : null
            : FormatArchiveThumbnailsNotice(_thread.Summary.SourceState, _assets.Select(row => row.Asset));
        ReaderThumbnailsOnlyText.Text = notice ?? string.Empty;
        ReaderThumbnailsOnlyNotice.IsVisible = !string.IsNullOrEmpty(notice);
        ToolTip.SetTip(ReaderThumbnailsOnlyNotice, notice);
    }

    internal static ArchiveAssetRow? FindMatchingAsset(ResourceId resource, string postId,
        CapturedAttachment attachment, IReadOnlyList<ArchiveAssetRow> assets)
    {
        if (assets is ArchiveAssetInventory inventory) return inventory.FindAttachment(resource, postId, attachment);
        if (assets.Count == 0) return null;
        ResolvedMediaAttachment? resolved = MediaAttachmentResolver.ResolveOrPreview(assets.Select(asset => asset.Manifest).Distinct(), resource, postId, attachment);
        return resolved == null ? null : assets.FirstOrDefault(asset => ReferenceEquals(asset.Manifest, resolved.Snapshot) && asset.Asset == resolved.Asset);
    }

    internal sealed class ThumbnailVerificationException(InvalidDataException inner) : IOException(null, inner);

    /// <param name="persistTile">P-042: keep the decoded tile on disk (<see cref="ImageTileDiskCache"/>) and use a stored one after the
    /// original verified. Only for tile-sized decodes that are also kept in memory.</param>
    /// <param name="distinguishVerificationFailure">Keep manifest verification failures distinct from decoder errors for the archive tile.</param>
    /// <param name="allowsMedia">Optional live authorization check bound to the concrete occurrence, rechecked immediately before
    /// opening the original file, accessing the tile disk cache, acquiring pixel admission and returning pixels.</param>
    internal static async Task<Bitmap?> DecodeThumbnailAsync(ArchiveAssetRow row, CancellationToken cancellationToken, int maximumWidth = 240, int maximumHeight = 180,
        VerifiedFileMemo? verifiedFiles = null, bool persistTile = false, bool distinguishVerificationFailure = false,
        Func<bool>? allowsMedia = null, bool hardDecodeBudget = false)
    {
        if (maximumWidth <= 0 || maximumHeight <= 0)
            throw new ArgumentOutOfRangeException(maximumWidth <= 0 ? nameof(maximumWidth) : nameof(maximumHeight));
        cancellationToken.ThrowIfCancellationRequested();
        if (allowsMedia?.Invoke() == false) return null;
        string extension = System.IO.Path.GetExtension(row.Asset.Path).ToLowerInvariant();
        if (extension is not (".png" or ".apng" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp")) return null;
        if (row.Asset.Length > 64L * 1024 * 1024) throw new InvalidDataException(Texts.T("archive.tooLarge"));
        long request = PerformanceDiagnostics.NextId();
        Stream verified;
        using (PerformanceDiagnostics.Measure("gallery.thumbnail.verify", request, asset: row.Asset.AssetId))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (allowsMedia?.Invoke() == false) return null;
            try
            {
                verified = await row.Manifest.OpenSessionVerifiedReadAsync(row.Asset.AssetId, verifiedFiles, allowsMedia, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException) when (allowsMedia?.Invoke() == false) { return null; }
            catch (InvalidDataException error) when (distinguishVerificationFailure) { throw new ThumbnailVerificationException(error); }
        }
        await using Stream stream = verified;
        PerformanceDiagnostics.Record("gallery.thumbnail.verified-bytes", request: request, asset: row.Asset.AssetId, value: row.Asset.Length);
        cancellationToken.ThrowIfCancellationRequested();
        if (allowsMedia?.Invoke() == false) return null;
        // P-042: the original is verified (above, through the session memo) before a stored tile may stand in for its pixels.
        string? tilePath = null;
        if (persistTile)
        {
            string tileDirectory = ImageTileDiskCache.DirectoryFor(row.Manifest);
            ImageTileDiskCache.ClearIfDisabled(tileDirectory);
            tilePath = ImageTileDiskCache.PathFor(tileDirectory, row.Asset, maximumWidth, maximumHeight);
            if (tilePath != null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (allowsMedia?.Invoke() == false) return null;
                Bitmap? stored = await ImageTileDiskCache.TryLoadAsync(tilePath, maximumWidth, maximumHeight, cancellationToken)
                    .ConfigureAwait(false);
                if (stored != null)
                {
                    try
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (allowsMedia?.Invoke() == false) return null;
                        PerformanceDiagnostics.Record("gallery.thumbnail.disk", "hit", request, asset: row.Asset.AssetId);
                        Bitmap result = stored;
                        stored = null;
                        return result;
                    }
                    finally { stored?.Dispose(); }
                }
            }
        }
        using var decode = PerformanceDiagnostics.Measure("gallery.thumbnail.decode", request, asset: row.Asset.AssetId);
        using BudgetedMediaReadStream? budgeted = stream is FileStream
            ? BudgetedMediaReadStream.ForVerification(stream, cancellationToken, nativeCallbacks: true) : null;
        using GalleryDiskReadStream? metered = budgeted == null ? GalleryDiskReadStream.TryWrapFile(stream, lane: MediaReadLane.Image) : null;
        using SKCodec? codec = ImageOrientation.CreateCodec((Stream?)budgeted ?? metered ?? stream, cancellationToken);
        budgeted?.CheckRead();
        if (codec == null) throw new InvalidDataException(Texts.T("archive.invalidImage"));
        PixelSize shown = ImageOrientation.DisplaySize(codec); // as displayed: a rotated photo has its width and height exchanged
        if ((long)shown.Width * shown.Height > 40_000_000)
            throw new GalleryPreviewTooLargeException();
        if (shown.Width <= 0 || shown.Height <= 0 || (long)shown.Height > (long)maximumHeight * shown.Width)
            throw new InvalidDataException(Texts.T("archive.tooLarge"));
        int width = Math.Min(shown.Width, Math.Min(maximumWidth, Math.Max(1, (int)((long)maximumHeight * shown.Width / shown.Height))));
        cancellationToken.ThrowIfCancellationRequested();
        if (allowsMedia?.Invoke() == false) return null;
        // P-063: probe, orientation and pixels use this one codec, and the decode waits until its native buffers fit next to
        // the other running thumbnail decodes in the configured memory budget.
        PixelSize target = ImageOrientation.DisplayTargetForWidth(codec, width);
        long bytes = ImageOrientation.EstimateScaledDecodeBytes(codec, target);
        using IDisposable? admitted = hardDecodeBudget
            ? await PixelDecodeAdmission.Shared.AcquireWithinBudgetAsync(bytes, cancellationToken).ConfigureAwait(false)
            : await PixelDecodeAdmission.Shared.AcquireAsync(bytes, cancellationToken).ConfigureAwait(false);
        if (admitted == null) return null;
        cancellationToken.ThrowIfCancellationRequested();
        if (allowsMedia?.Invoke() == false) return null;
        Bitmap? bitmap = null;
        try
        {
            bitmap = ImageOrientation.DecodeScaled(codec, target);
            budgeted?.CheckRead();
            cancellationToken.ThrowIfCancellationRequested();
            if (allowsMedia?.Invoke() == false) return null;
            if (tilePath != null) ImageTileDiskCache.TrySave(tilePath, bitmap);
            Bitmap result = bitmap;
            bitmap = null;
            return result;
        }
        finally { bitmap?.Dispose(); }
    }

    private void ClosePreview()
    {
        ++_previewRequest;
        _previewCancellation?.Cancel();
        ArchivePreview.IsVisible = false;
        ArchivePreviewImage.Source = null;
        _preview?.Dispose();
        _preview = null;
        _previewPath = null;
        ArchivePreviewPath.Text = string.Empty;
        ArchivePreviewMessage.Text = string.Empty;
    }
    private void OnClosePreview(object? sender, RoutedEventArgs e) => ClosePreview();
    private void OnOpenMediaFolder(object? sender, RoutedEventArgs e)
    {
        if (!_ended && _previewPath is string path && System.IO.Path.GetDirectoryName(path) is string directory) _openFolder?.Invoke(directory);
    }
    private async void OnRefreshClick(object? sender, RoutedEventArgs e)
    {
        if (CanRefreshArchive) await RefreshArchiveAsync();
    }
    private async void OnPreviousThreads(object? sender, RoutedEventArgs e) => await NavigateResultsPage(_listOffset / _archivePageSize);
    private async void OnNextThreads(object? sender, RoutedEventArgs e) => await NavigateResultsPage(_listOffset / _archivePageSize + 2);
    private void OnBackClick(object? sender, RoutedEventArgs e) { if (IsFilenameSearchOpen) return; CloseThreadFind(); _showReader = false; UpdateLayoutMode(); }
    private void OnMediaSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (_rebindingMedia) return;
        if (!_applyingMediaRestore && !IsPendingMediaSelectionEcho(sender)) ++_mediaPositionRequest;
        // Only the list that is shown is read; switching between list and tiles carries the selection over (RestoreMediaPosition).
        if (sender is DataGrid && _mediaTiles || sender is ListBox && !_mediaTiles) return;
        CloseMediaSelectionOverflow();
        UpdateActions();
        FollowSavedMediaSelection();
    }
    private DeferredLayoutUpdate? _archiveLayoutUpdate;

    private void OnSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        (_archiveLayoutUpdate ??= new(() =>
        {
            if (_ended) return;
            UpdateLayoutMode();
            UpdateSavedMediaTabHeader();
        })).Request();
    }
    // A strip needs only the reader's width; the side list needs room for list and reader side by side.
    private bool CanShowArchivePreviewBesideList => ThreadStripWanted ? ThreadListViewportWidth >= ThreadStripMinimumPageWidth
        : ThreadListViewportWidth >= (_archiveLayout == "Table" ? 1450 : 1000);
    private void OnArchiveFavoritesFilterChanged(object? sender, RoutedEventArgs e)
    {
        bool favoritesOnly = ArchiveFavoritesFilter.IsChecked == true;
        if (_archiveFavoritesOnly == favoritesOnly) return;
        _archiveFavoritesOnly = favoritesOnly;
        RenderMedia();
    }
    internal async Task SetArchiveViewAsync(string layout)
    {
        if (_ended || _archiveLayout == layout) return;
        ArchiveLayoutPreference = layout;
        RestoreArchiveSelection(ArchiveVisibleRows);
        await PersistArchiveViewAsync();
    }
    private async void OnArchiveSplitReleased(object? sender, PointerReleasedEventArgs e) => await SaveArchiveSplitAsync();
    private async void OnArchiveSplitKeyUp(object? sender, KeyEventArgs e) => await SaveArchiveSplitAsync();
    private async Task SaveArchiveSplitAsync()
    {
        if (ReaderMedia.SidebarLayoutLocked) return;
        ColumnDefinition list = ThreadListHost.ColumnDefinitions[ThreadListColumn];
        double inset = LargeReaderSideListInset;
        if (ReaderMedia.SidebarLayoutLocked || !ArchiveSplitter.IsVisible || !list.Width.IsAbsolute || list.Width.Value == Math.Min(ArchiveListPaneWidth + inset, list.MaxWidth)) return;
        double width = Config.NormalizeArchiveSplitWidth(list.Width.Value - inset);
        _archiveSplitWidth = width;
        list.Width = new GridLength(width + inset);
        await PersistArchiveViewAsync();
    }
    private async Task PersistArchiveViewAsync()
    {
        if (SaveViewPreferencesAsync == null) return;
        try { await SaveViewPreferencesAsync(_archiveLayout, ArchiveSplitPreference); }
        catch (Exception exception) { if (!_ended) Message(exception.Message, true); }
    }
    private async void OnFavoritesOverviewClick(object? sender, RoutedEventArgs e) => await OpenFavoritesOverviewAsync();
    private void UpdateLayoutMode()
    {
        if (!IsInitialized && !_largeReader) return;
        if (!_showReader)
        {
            _readerChangesBaseline = null;
            _readerChangesDialog?.Close();
            ClearBookmarkHighlight();
            CloseReaderBookmarks(restoreFocus: false);
        }
        bool narrow = !CanShowArchivePreviewBesideList;
        double height = _largeReader ? _largeReaderLayout?.Bounds.Height ?? Bounds.Height : Bounds.Height;
        bool compact = height is > 0 and < 500;
        ArchiveRoot.Margin = new Thickness(compact ? WorkspaceMetrics.Space8 : WorkspaceMetrics.Space12);
        // Browsing the archive without a thread uses the entire track, even with a saved hidden list.
        // Leave the split geometry intact during selection changes and passive reader reloads.
        bool listOnly = !_largeReader && !_showReader && _selectedThread == null
            && (_listLoaded || _activationPending || _runningList != null);
        // Retain both tracks across size changes; replacing the definitions
        // during layout can invalidate Avalonia's in-progress measure ranges.
        // The thread list switch (21.11.): side by side with the list hidden, the list column and the splitter collapse like the narrow path's;
        // the saved width stays in _archiveSplitWidth.
        if (!_largeReader) ArchiveListPane.ClearValue(ArchiveAttachmentView.LoadingSuspendedProperty);
        bool largeLayoutReady = _largeReader && ReferenceEquals(_largeReaderFrame?.Parent, _largeReaderLayout) && _largeReaderLayout != null;
        bool listMounted = largeLayoutReady && UpdateLargeReaderThreadList();
        if (!_largeReader || largeLayoutReady)
            LayoutThreadList(beside: !narrow && !listOnly, listOff: !listOnly && IsThreadListHiddenBySwitch);
        if (listMounted) RequestLargeReaderListReveal();
        UpdateLargeReaderTabScope(_mediaSidebarShown);
        ArchiveReaderPane.IsVisible = !listOnly && (_largeReader || !narrow || _showReader);
        ArchiveReaderPageMenu.IsVisible = !ArchiveListPane.IsVisible;
        CloseInactiveArchivePageMenu();
        foreach (Button action in ArchivePageActions) action.IsVisible = !_largeReader;
        RefreshReaderWindowThreadTitle();
        ArchiveThreads.IsVisible = _archiveLayout == "List";
        ArchiveThreadTable.IsVisible = _archiveLayout == "Table";
        ArchiveThreadColumnsButton.IsVisible = _archiveLayout == "Table";
        ArchiveBackButton.IsVisible = narrow && !_largeReader;
        RefreshThreadListToggle();
        RefreshArchiveResultActions();
    }
    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_ended) return;
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => OnLanguageChanged(sender, e)); return; }
        ReaderLocalizationTask = LocalizeArchiveAsync();
    }

    private async Task LocalizeArchiveAsync()
    {
        using ReaderFocusIntent focusIntent = new(this);
        // Refresh computed labels without losing the chosen manifest version or thread.
        // Restoring a post anchor selects the Posts tab; preserve other active reader views.
        ReaderAnchor? anchor = ReaderShowsPosts ? CaptureReaderAnchor() : null;
        _rebindLocalizedMedia = true;
        Localize();
        LocalizeReaderUpdates();
        RenderThread();
        UpdateThreadFavoriteActions();
        ListBox list = ArchiveThreads;
        if (list.ItemsSource is IEnumerable<ArchiveThreadRow> rows)
        {
            ArchiveThreadRow[] localized = rows.Select(row =>
            {
                ArchiveThreadRow translated = new(row.Summary, row.Work)
                {
                    PreviewText = row.PreviewText, OpeningText = row.OpeningText, OpeningTitle = row.OpeningTitle,
                    PreviewAttachment = row.PreviewAttachment, IsIndexPreview = row.IsIndexPreview
                };
                translated.CopyMediaCountFrom(row);
                return translated;
            }).ToArray();
            ApplyMatchGroups(localized, rows.Select(row => row.MatchTier).ToArray());
            ConfigureThreadFavoriteRows(localized);
            ConfigurePrivateTagRows(localized);
            _updatingList = true;
            try
            {
                list.ItemsSource = localized;
                ArchiveThreadTable.ItemsSource = localized;
                UpdateLayout();
                RestoreArchiveSelection(localized, _selectedThread);
            }
            finally { _updatingList = false; }
            BeginArchiveMediaCounts(localized);
            RefreshArchiveRowTitles(onlyFiltered: true);
        }
        if (anchor != null) await RestoreReaderAnchorAsync(anchor, focusIntent: focusIntent);
    }
    // The Reader toolbar rule (P6): every labelled action carries an icon before its text, none is text alone. The ones that set their
    // text in code (tags, find, thread, settings, the two conditional returns) keep a string as content; the icon comes from
    // their content template, so what sets or reads the label is unchanged. Close, gallery, read, full screen, history and export
    // get theirs from CommandBindings in Localize.
    private void InitializeReaderToolbarIcons()
    {
        CommandBindings.ShowIconBeforeText(ReaderTagsOpen, CommandCatalog.Get("thread.tags").Icon);
        CommandBindings.ShowIconBeforeText(ReaderFindOpen, CommandCatalog.Get("reader.find").Icon);
        // RL1: "Thread" is file-text (it is "in the thread" everywhere), the gear has the accent dot for an active view filter; the eye is Read's.
        CommandBindings.ShowIconBeforeText(ReaderThreadOpen, "file-text", opensMenu: true);
        InitializeReaderSettingsButton();
        // Preserve the full command names and help while keeping these contextual
        // actions distinct from the two history arrows in a narrow post column.
        CommandBindings.ShowIconBeforeText(ReaderUnreadReturn, CommandCatalog.Get("reader.history-back").Icon,
            compactLabel: () => Texts.T("archive.columns.readingPlace"));
        CommandBindings.ShowIconBeforeText(ReaderSkipUnavailableGroupMember, CommandCatalog.Get("reader.skip-unavailable-group-member").Icon,
            compactLabel: () => Texts.T("tagging.skip"));
        InitializeToolButtonIcons();
        InitializeReaderLabelPlan();
    }

    private void Localize()
    {
        DismissReaderThreadInfo();
        string unpin = Texts.T("reader.reference.unpin");
        ReaderReferenceClose.Localize(unpin, unpin);
        foreach (Control control in this.GetLogicalDescendants().Concat(ArchiveReaderPane.GetLogicalDescendants()).OfType<Control>().Distinct())
        {
            if (control.Tag is not string key || !control.Classes.Contains("localized")
                || control.Classes.Contains("command-icon")) continue;
            if (control is TextBlock text) text.Text = Texts.T(key);
            if (control is Button button) button.Content = Texts.T(key);
        }
        LocalizeMediaLayoutSwitch();
        LocalizeThreadFind();
        MeowChan.Desktop.Controls.HeaderBar.MakeClose(ClosePreviewButton, Texts.T("action.close"), CommandBindings.Tooltip("preview.close"));
        LocalizeUnifiedSearch();
        LocalizeReaderView();
        RefreshThreadListToggle();
        LocalizePrivateTags();
        LocalizeExport();
        LocalizeFilterSurface();
        LocalizeSearch();
        if (_threadStripApplied) UpdateThreadStripSearchPlaceholders(inStrip: true);
        LocalizeEmptyState();
        UpdateArchiveEmptyState();
        RefreshArchiveResultActions();
        LocalizeArchiveColumns();
        UpdateArchiveReadingPlaceRows(ArchiveVisibleRows);
        CommandBindings.Apply(SearchArchiveButton, "archive.search", iconOnly: true);
        CommandBindings.Apply(ArchiveBackButton, "archive.back-to-list", iconWithLabel: true);
        if (ArchiveBackButton.Content is IconLabel backLabel) backLabel.LabelGap = WorkspaceMetrics.IconTextGapCompact;
        CommandBindings.Apply(PreviousThreadsButton, "archive.previous-page", iconOnly: true);
        CommandBindings.Apply(NextThreadsButton, "archive.next-page", iconOnly: true);
        CommandBindings.Apply(PreviousReferences, "pagination.previous", iconOnly: true);
        CommandBindings.Apply(NextReferences, "pagination.next", iconOnly: true);
        CommandBindings.Apply(ArchiveHistoryBack, "reader.history-back", iconWithLabel: true);
        CommandBindings.Apply(ArchiveHistoryForward, "reader.history-forward", iconWithLabel: true);
        CommandBindings.Apply(ArchiveReaderFullscreen, "window.fullscreen", iconOnly: true);
        ApplyReaderCloseLabel();
        CommandBindings.Apply(ArchiveOpenGallery, "gallery.open", NoThreadSelectedReason, iconWithLabel: true);
        ApplyReaderExpandCommand();
        CommandBindings.Apply(ArchiveGalleryReturn, "gallery.return", iconWithLabel: true);
        ApplyMediaReturnLabel();
        CommandBindings.Apply(ExportArchiveButton, "export.open-html-dialog", NoThreadSelectedReason, iconWithLabel: true);
        CommandBindings.Apply(ReaderPreviousThread, "reader.previous-thread", iconOnly: true);
        CommandBindings.Apply(ReaderPreviousPost, "reader.previous-post", iconOnly: true);
        CommandBindings.Apply(ReaderNextPost, "reader.next-post", iconOnly: true);
        CommandBindings.Apply(ReaderNextThread, "reader.next-thread", iconOnly: true);
        CommandBindings.Apply(ArchiveResultsGallery, "gallery.open-results", iconWithLabel: true);
        CommandBindings.Apply(ArchiveFavoritesOverview, "favorites.open", iconWithLabel: true);
        ArchiveReferencesTab.Header = ReferencesTabHeader();
        ArchivePostsTab.Header = Texts.T("archive.posts");
        UpdateSavedMediaTabHeader();
        LocalizeMediaLayoutSwitch();
        ArchiveFavoritesFilter.Content = Texts.T("archive.favoritesOnly");
        // Replacing translated labels clears selection synchronously; it is not a new user choice.
        _localizingMediaChoices = true;
        try
        {
            ArchiveVersionScope.ItemsSource = new[] { Texts.T("gallery.latestVersions"), Texts.T("gallery.allVersions") };
            ArchiveVersionScope.SelectedIndex = _allVersions ? 1 : 0;
            ArchiveMediaSort.ItemsSource = new[] { Texts.T("gallery.sortName"), Texts.T("gallery.sortSize"), Texts.T("gallery.sortVersion"), Texts.T("media.rating.filter.sortDescending") };
            ArchiveMediaSort.SelectedIndex = _mediaSort;
        }
        finally { _localizingMediaChoices = false; }
        LocalizeMediaRatings();
        LocalizeMediaSelection();
        UpdateReaderNavigation();
        UpdateActions();
        RefreshMediaSidebarToggle();
        ReaderToolbar.InvalidateLabelWidths();
    }
    private void Message(string text, bool error = false) => OperationMessage("action", text, error);
    private T Control<T>(string name) where T : Control => this.FindControl<T>(name)!;
    private readonly IDisposable _pageKeyContext;
    private readonly IDisposable _threadListKeyContext;
    private IDisposable? _sidebarKeyContext;

    internal void EndLifetime()
    {
        if (_ended) return;
        InvalidateFilenameSearch();
        CloseThreadFind();
        CloseQuotePreview();
        CloseQuickSettings();
        _ended = true;
        _archivePreviewRoot?.Dispose();
        _readerPreviewRoot?.Dispose();
        ReleaseLargeReaderPreviewRoot();
        ReleaseLargeReaderListRoots();
        CancelLargeReaderListReveal();
        _sourceTagSuggestions.End();
        DismissReaderThreadInfo();
        _readerChangesDialog?.Close();
        ClearBookmarkHighlight();
        _readerChangesBaseline = null;
        _preparedReaderUpdate = null;
        ClearReplyDrafts();
        ClearReaderReference();
        _pageKeyContext.Dispose();
        _threadListKeyContext.Dispose();
        _sidebarKeyContext?.Dispose();
        _sidebarKeyContext = null;
        _ = ReleaseInlineVideos();
        _mediaMenuPresenter.Invalidate();
        EndMediaSelectionLifetime();
        DisposeThreadTagMenus();
        StopObservingReaderMediaKeys();
        _ = DisposeArchiveMediaCountsAsync();
        EndArchiveCleanupLifetime();
        EndArchiveHeaderCommands();
        EndTransferPreviewLifetime();
        EndTransferExportLifetime();
        EndUrlTextExportLifetime();
        ClearPaginationInput();
        _runningList = null; _retryList = null;
        SearchStateChanged?.Invoke();
        InvalidateSuggestions();
        ArchiveSourceFilter.EndSuggestions();
        ArchiveBoardFilter.EndSuggestions();
        WatchReaderVisibilityWindow(null);
        _readerUpdateTimer?.Stop();
        CancelInlineReplies();
        CancelPreviewWork();
        EndExportDialog();
        ++_contentRequest;
        CancelMediaLoad();
        UpdateFeedbackVisuals();
        CancelReferences();
        _exportCancellation?.Cancel();
        _lifetime.Cancel();
        Texts.Changed -= OnLanguageChanged;
        ClosePreview();
    }
}
