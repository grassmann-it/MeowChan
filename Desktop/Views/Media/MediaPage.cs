using System;
using Avalonia.Styling;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.Theming;
using MeowChan.Diagnostics;
using MeowChan.FolderSources;
using MeowChan.Gallery;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan;

/// <summary>
/// Archive-wide media grid. Reads the catalog and media manifests only; builds the derived media index
/// in the background, shows a cached index right away, and never changes archive data.
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "The workspace host calls EndLifetime, which disposes the page and query cancellation sources and the filter row menu.")]
public sealed partial class MediaPage : UserControl
{
    private readonly Func<CancellationToken, Task<ArchiveReader>> _openReader;
    private readonly Func<string, CancellationToken, Task<MediaAssetSnapshot>> _openManifest;
    private readonly MediaLibraryIndexCacheFile? _cacheFile;
    private readonly CancellationTokenSource _lifetimeSource = new();
    private readonly CancellationToken _lifetime;
    // Manifest views of this page (thumbnails, sound check) that the index build may reuse; see MediaManifestCache.
    private readonly MediaManifestCache _manifests;
    private readonly TextBlock _mediaAccessibleHeading = new()
    {
        Name = "MediaAccessibleHeading", Height = 0, Opacity = 0, IsHitTestVisible = false, Classes = { "page-title" }
    };
    // The criterion with its "Sort" prefix inside the box (MediaPage.Sorting.cs); its minimum width follows the toolbar stage (MediaPage.Toolbar.cs).
    private readonly PrefixedComboBox _sort = new() { Name = "MediaSort", PrefixIcon = CommandCatalog.IconForState("media.sort", null), MinWidth = MediaToolbarLayout.SortMinWidth };
    private readonly Button _shuffle = new() { Name = "MediaShuffle", IsVisible = false };
    private readonly CheckBox _missing = new() { Name = "MediaShowMissing" };
    private readonly Button _refresh = new() { Name = "MediaRefresh" };
    // The saved ratings live with the media: the dialog that lists and removes them opens from here (it used to sit on Diagnostics).
    private readonly TextBlock _status = new() { Name = "MediaStatus", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly ListBox _grid = new MediaLibraryGrid()
    {
        Name = "MediaGrid", SelectionMode = SelectionMode.Multiple, Classes = { "media-tile-grid" },
        Padding = new Thickness(WorkspaceMetrics.Space4)
    };
    private readonly TextBlock _empty = new() { Name = "MediaEmpty", IsVisible = false };
    // An empty library points back to where media comes from; a filter that matches nothing offers its reset (MediaPage.FilterChips.cs).
    private readonly Button _goDownloads = new() { Name = "MediaGoDownloads" };
    // QW-A #1: the empty library also offers the two ways to bring a collection in: copy files (the import dialog) or link a folder (read-only).
    private readonly Button _importFiles = new() { Name = "MediaImportFiles", Classes = { "primary" } };
    private readonly Button _linkFolder = new() { Name = "MediaLinkFolder" };
    private readonly TextBlock _emptyHelp = new() { Name = "MediaEmptyHelp", TextWrapping = Avalonia.Media.TextWrapping.Wrap, TextAlignment = Avalonia.Media.TextAlignment.Center, MaxWidth = 520 };
    private readonly StackPanel _emptyActions = new()
    {
        Name = "MediaEmptyActions", Spacing = WorkspaceMetrics.Space8, Classes = { "workspace-empty-actions" }
    };
    // The shared empty state (centered, one sentence, one primary action); its sentence and actions are added in the constructor.
    private readonly WorkspaceEmptyState _emptyState = new() { Name = "MediaEmptyState", Classes = { "workspace-empty-icon-state" }, IconRole = "search", IsVisible = false };
    // Everything under the title: it is hidden while the library is empty, so the empty page shows the sentence and its action only.
    private readonly Button _retryIndex = new() { Name = "MediaRetryIndex", Classes = { "primary" } };
    private readonly WorkspaceEmptyState _indexState = new()
    {
        Name = "MediaIndexState", DeferMascot = true, Classes = { "workspace-empty-icon-state" }, IconRole = "clock", IsVisible = false
    };
    private readonly ProgressBar _indexProgressBar = new()
    {
        Name = "MediaIndexProgressBar", Height = 2, MinHeight = 0,
        HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Top,
        IsHitTestVisible = false, IsVisible = false
    };
    private readonly StackPanel _headerBody = new() { Spacing = 8 };
    private readonly StackPanel _secondToolbar = new()
    {
        Name = "MediaSecondToolbar",
        [!MinHeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeInput)
    };
    private readonly StackPanel _summaryGroup = new() { Name = "MediaHeaderStatus" };
    private MediaLibrarySnapshot? _snapshot;
    private IReadOnlyList<MediaLibraryEntry> _shown = Array.Empty<MediaLibraryEntry>();
    private IReadOnlyList<MediaLibraryTile> _tiles = Array.Empty<MediaLibraryTile>();
    private MediaLibraryProgress? _progress;
    private volatile MediaLibraryProgress? _archiveProgress;
    private int _archiveProgressPosted;
    private CancellationTokenSource? _building;
    private bool _validatingIndex;
    private bool IndexActionsBlocked => SourcesOutdated || _archiveCachePreview || _shownArchiveCachePreview || (_building != null && !_validatingIndex);
    internal bool IsIndexBlockingActions => IndexActionsBlocked;
    // The saved index is read once per page, off the UI thread; while it loads the status says so.
    private bool _cacheTried;
    private bool _loadingCache;
    private MediaLibraryIndexCacheWrite? _cacheWrite;
    // Counts the status line needs on every update, computed once per presentation or index instead of per progress tick.
    private int _shownMissing;
    private int _providerEntries;
    private bool _failed;
    private bool _localizing;
    private bool _available;
    private int _seed = Environment.TickCount;
    private int _unfiltered;
    private bool _sharedMediaMenusInitialized;
    private long _mediaMenuRevision;
    private long _mediaMenuSerial;
    private readonly PressOpenedContextGate _sharedPointerContext = new();
    private MediaLibraryUserOrder? _userOrder;
    private readonly bool _deferSetup;
    private bool _deferSetupPending;
    private bool _firstLayoutArmed, _firstLayoutRecorded;
    private long _firstBindRevision;
    private long _firstBindTimestamp;

    /// <summary>Opens the gallery for a window of shown entries; the int is the chosen entry inside it.</summary>
    internal Func<IReadOnlyList<MediaLibraryEntry>, int, Task>? OpenGallery { get; set; }
    internal Func<IReadOnlyList<MediaLibraryEntry>, int, Task>? OpenSelectionGallery { get; set; }
    /// <summary>Set by the shell: the footer destinations offered by the empty state.</summary>
    internal Action? GoToDownloadsRequested { get; set; }
    /// <summary>Set by the shell: "Import files…" of the empty state (the same dialog as the header's More and the shortcut). Null hides the button.</summary>
    internal Action? ImportFilesRequested { get; set; }
    /// <summary>Set by the shell: "Link folder…" of the empty state (the folder flow of Settings, Storage and limits, Media folders). Null hides the button.</summary>
    internal Action? LinkFolderRequested { get; set; }
    /// <summary>Set by the shell: "Media folders…" under More (the settings group). Null hides the entry.</summary>
    internal Action? OpenMediaFoldersRequested { get; set; }
    internal Func<MediaLibraryEntry, Task>? ShowInThread { get; set; }
    /// <summary>Opens the local photo similarity results for the chosen entry (supplied by the shell).</summary>
    internal Action<MediaLibraryEntry, Action?>? FindSimilarPhotosRequested { get; set; }
    /// <summary>Opens the Rules page on the thread of an archived medium (the shell supplies it; catalog media have no thread).</summary>
    internal Action<MediaLibraryEntry>? EditThreadRules { get; set; }
    internal static bool HasThreadRules(MediaLibraryEntry entry) => !entry.IsCatalogMedium && entry.Thread.Thread != null;
    /// <summary>Edits the own media tags of one entry through the host's tag commands.</summary>
    internal Func<MediaLibraryEntry, Task>? EditTags { get; set; }
    // The shell supplies the guarded executor for the shared menu. Keeping this seam on
    // the page means menu construction never resolves a selected row at invocation time.
    internal Func<string, MediaLibraryEntry, Func<bool>, Task>? ExecuteMediaMenuActionAsync { get; set; }
    /// <summary>Like <see cref="ExecuteMediaMenuActionAsync"/>, but says whether the action really ran for the target; a multi-selection counts only those.</summary>
    internal Func<string, MediaLibraryEntry, Func<bool>, Task<bool>>? ExecuteMediaMenuActionWithResultAsync { get; set; }
    internal Func<IReadOnlyList<MediaLibraryEntry>, int, Func<bool>, Task>? OpenGalleryForMenuAsync { get; set; }
    /// <summary>
    /// Read-only access to the local Booru catalog (downloaded provider posts). Null: the page shows archived media only.
    /// An unreadable catalog (the function returns null) keeps the provider media the previous index showed.
    /// </summary>
    internal Func<BooruCatalogSnapshot?>? ReadBooruCatalog { get; set; }
    /// <summary>Read-only access to the import catalog (manually imported files). Null: the page shows no imports.</summary>
    internal Func<Import.ManualImportCatalogSnapshot?>? ReadImportCatalog { get; set; }
    /// <summary>Read-only access to the folder source catalog (files of read-only folders). Null: the page shows no folder files.</summary>
    internal Func<FolderSources.FolderSourceCatalogSnapshot?>? ReadFolderSources { get; set; }
    /// <summary>Opens a provider post page; the shell supplies the browser launcher, tests a recorder.</summary>
    internal Func<Uri, Task>? OpenProviderPage { get; set; }
    /// <summary>Copies a provider post address to the clipboard; the default uses this page's clipboard.</summary>
    internal Func<Uri, Task>? CopyProviderPage { get; set; }
    internal Func<MediaLibraryEntry, Func<bool>, Task>? EditTagsForMenuAsync { get; set; }
    /// <summary>
    /// Opens the quick tag popover (the shell resolves the exact file and owns the tag session) on the given anchor for one entry:
    /// the entry, the tile it opened on, the context of the suggestions and the page's guard. Completes when the popover closed.
    /// Null falls back to the tag dialog of <see cref="EditTagsForMenuAsync"/>.
    /// </summary>
    internal Func<MediaLibraryEntry, Control, TagContext, Func<bool>, RateAndTagRequest, Task>? TagPopoverAsync { get; set; }
    internal Func<MediaLibraryEntry, Func<bool>, CancellationToken, bool, MediaColorLabelEditor?>? PopoverLabelEditor { get; set; }
    /// <summary>The favourite and rating row of the selection's "Rate and tag" popover over these entries (the shell supplies the decision session); null: no row.</summary>
    internal Func<IReadOnlyList<MediaLibraryEntry>, QuickTagInitialFocus, CancellationToken, QuickTagPopoverDecision?>? DecisionForEntries { get; set; }
    /// <summary>Limits and suggestions of the selection's tag popover (the shell binds the saved settings); unset uses the defaults.</summary>
    internal Func<TagContext, QuickTagPopoverOptions>? TagPopoverOptions { get; set; }
    internal ContextMenu? MediaMenu => _mediaMenuPresenter.Menu;
    internal MediaMenuSession? MediaMenuSession => _mediaMenuPresenter.Session;
    internal Task BuildTask { get; private set; } = Task.CompletedTask;
    private ArchiveIndexSession? _archiveIndex;
    internal ArchiveIndexSession? ArchiveIndex
    {
        get => _archiveIndex;
        init
        {
            if (_archiveIndex != null) _archiveIndex.ProgressChanged -= OnArchiveIndexProgressChanged;
            _archiveIndex = value;
            _archiveProgress = value?.Progress;
            if (value != null && !_lifetime.IsCancellationRequested) value.ProgressChanged += OnArchiveIndexProgressChanged;
        }
    }
    private WeakReference<MediaLibrarySnapshot>? _archiveIndexShown;
    private bool _archiveCachePreview;
    private bool _shownArchiveCachePreview;
    private bool _archiveIndexPending;
    /// <summary>At most this often (5 times a second) does a running build update the status line (the build reports once per thread).</summary>
    internal static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(200);
    /// <summary>Write limit of the saved index in bytes; the shell reads the setting each time. Null: the default limit.</summary>
    internal Func<long>? CacheLimitBytes { get; set; }
    /// <summary>The configured limits of entries and threads the saved index may hold (settings).</summary>
    internal Func<(int Entries, int Threads)>? CacheCountLimits { get; set; }
    /// <summary>The configured write limits of the saved sound check of videos (settings); the shell reads them each time. Null: the default limits.</summary>
    internal Func<MediaAudioCacheLimits>? AudioCacheLimits { get; set; }
    /// <summary>Opens a scope sharing the configured background disk-read budget for audio, orientation and batch MD5 scans.</summary>
    internal Func<IntegrityReadMeter.Scope>? MeasureBackgroundReads { get; set; }
    /// <summary>Reads the saved index; tests replace it to hold the load open.</summary>
    internal Func<MediaLibraryIndexCacheFile, CancellationToken, Task<MediaLibrarySnapshot?>> LoadCache { get; set; } =
        (file, token) => file.LoadAsync(token);
    internal MediaLibraryIndexCacheFile? CacheFile => _cacheFile;
    /// <summary>
    /// A manifest cache of the same kind as the page's own (real reader with file identities, or the page's custom opener) that
    /// belongs to the caller. A caller that builds an index on the side (the import check) must not use or invalidate the page's
    /// views: its reuse comes from the identities recorded in <see cref="Snapshot"/>.
    /// </summary>
    internal MediaManifestCache CreateManifestCache() => _manifests.NewRound();
    internal bool LoadingCache => _loadingCache;
    /// <summary>One entry per tile: the occurrence each tile shows. Gallery windows are made from this list.</summary>
    internal IReadOnlyList<MediaLibraryEntry> ShownEntries => _shown;
    internal IReadOnlyList<MediaLibraryTile> Tiles => _tiles;
    /// <summary>Positions of the saved tiles in <see cref="ShownEntries"/>, found once per presentation for the gallery window of a menu.</summary>
    internal int[] PresentPositions { get; private set; } = Array.Empty<int>();
    internal MediaLibrarySnapshot? Snapshot => _snapshot;
    internal ListBox Grid => _grid;

    internal MediaPage(Func<CancellationToken, Task<ArchiveReader>> openReader,
        Func<string, CancellationToken, Task<MediaAssetSnapshot>>? openManifest = null, string? cachePath = null,
        string? profileDirectory = null, bool deferSetup = false)
    {
        using var ctorPhase = PerformanceDiagnostics.Measure("media.page.ctor");
        _openReader = openReader ?? throw new ArgumentNullException(nameof(openReader));
        _threadTitles = new(_openReader);
        _deferSetup = deferSetup;
        _deferSetupPending = deferSetup;
        _panelDeferOnColdStart = deferSetup;
        if (deferSetup) _onPanelThumbnailAssigned = OnFirstPanelThumbnailAssigned;
        _lifetime = _lifetimeSource.Token;
        // Every key of the page runs in the "media" context, as the gallery's keys do in theirs: a default that a saved binding took away only elsewhere
        // (a partial yield) stays active here (EffectiveShortcutBindings.EnterKeyContext).
        _pageKeyContext = KeyContextHost.Install(this, _ => "media");
        _openManifest = openManifest ?? ((directory, token) => MediaAssetReader.OpenAsync(directory, profileDirectory, token));
        AutomationProperties.SetAutomationId(_grid, "MediaGrid");
        AutomationProperties.SetAutomationId(_status, "MediaStatus");
        AutomationProperties.SetAutomationId(_empty, "MediaEmpty");
        // Only the real manifest reader is checked by file identity; a supplied opener keeps the per-build behavior.
        _manifests = new MediaManifestCache(openManifest, _lifetime, profileDirectory: profileDirectory, budget: ManifestBudget);
        _cacheFile = cachePath == null ? null : new MediaLibraryIndexCacheFile(cachePath);
        Name = "MediaPage";
        InitializeLayoutButton();
        InitializePanelToggle(); // S-4: keep the media sidebar switch beside the layout action in the right toolbar cluster
        // The summary and the selection tools share the second toolbar row.
        _pageHeader.Children.Add(BuildToolbar()); _pageHeader.Children.Add(_headerBody);
        // Navigation feedback must survive an empty selection and the fully hidden empty-library header.
        AutomationProperties.SetLiveSetting(_selectionNote, AutomationLiveSetting.Polite);
        _pageHeader.Children.Add(_selectionNote);
        _headerBody.Children.Add(_secondToolbar);
        _secondToolbar.Children.Add(_summaryGroup);
        _headerBody.Children.Add(_searchCarryOffer);
        // The filter fields open as an inline section under the status line that pushes the grid down (S1, MediaPage.FilterSurface.cs);
        // what is applied stays in the header above it.
        Border filterSurface = BuildFilterSurface(BuildFilterRow());
        AutomationProperties.SetAutomationId(_albumScope, _albumScope.Name);
        _albumScope.HorizontalAlignment = HorizontalAlignment.Left;
        _albumScope.Click += (_, _) => ChangeAlbumScope(null);
        _headerBody.Children.Add(_albumScope);
        _headerBody.Children.Add(BuildFilterChipRow()); _headerBody.Children.Add(_filterError); _headerBody.Children.Add(_filterRetry); _headerBody.Children.Add(BuildQueryHint());
        _summaryGroup.Children.Add(BuildStatusRow(_status));
        if (!deferSetup) _headerBody.Children.Add(BuildManagedMatchesLink());
        _headerBody.Children.Add(filterSurface);
        _exportAll.Click += async (_, _) => await ExportAllAsync();
        AddHandler(KeyDownEvent, OnPageEscape, RoutingStrategies.Bubble);
        if (!deferSetup)
        {
            EnsureExportAllAsk();
            EnsureSelectionBar();
            MountDropDestinations();
        }
        _pageHeader.Children.Add(BuildMediaStampFeedback());
        _grid.ItemsPanel = new FuncTemplate<Panel?>(() =>
        {
            MediaTilePanel panel = new()
            {
                ItemHeight = _tileAppearance.CellHeight, ColumnWidth = _tileAppearance.CellWidth, FillColumns = true,
                // Mounted containers can be rebound in the same layout pass as a scroll.
                // Keep a small buffer and the existing spare row instead of measuring a viewport of offscreen cards.
                CacheLength = .125, NavigateAcrossRowEdges = true,
                StageInitialMediaViewport = ArchiveIndex != null
            };
            panel.SetMediaGridGeometry(_tileAppearance.Gap, _tileAppearance.CaptionHeight);
            return panel;
        });
        _grid.ItemTemplate = new FuncDataTemplate<MediaLibraryTileRow>((_, _) =>
        {
            MediaLibraryTileView tile = new(_tileAppearance, stretchToCell: true)
            {
                ThumbnailLoader = LoadThumbnailAsync,
                ThreadTitleLoader = ReadMediaThreadTitleAsync,
                ThumbnailCached = item => item.Occurrences.Any(IsProviderThumbnail) ? null : MediaTileThumbnails.TryGetCached(item),
                ThumbnailAllowed = AllowsThumbnail,
                ThumbnailTreatment = BooruPreviewTreatmentForTile, HoverPreview = _tileHoverPreview, ThumbnailRelease = MediaTileThumbnails.Release,
                ThumbnailHandover = TakeHandedOverThumbnail, ThreadFilter = FilterToThread, TagFilter = FilterToTag, TagExclude = ExcludeTag,
                RestoreTagMenuFocus = () => FocusGrid(method: WorkspaceFocusInput.Current),
                ShowOccurrences = ShowOccurrences, FavoriteToggle = ToggleTileFavoriteAsync, CanToggleFavorite = () => ExecuteMediaMenuActionAsync != null,
                InTagQueue = IsInTagQueue, EditTags = EditTagsOfTile,
                OpenTagging = () => OpenTaggingPage?.Invoke(), CanOpenTagging = () => OpenTaggingPage != null
            };
            if (tile.Content is MediaTileView content)
                content.ThumbnailAssigned = _onPanelThumbnailAssigned;
            return tile;
        });
        RecycledListContent.Install(_grid, content =>
        {
            if (content is MediaLibraryTileView tile) tile.Appearance = _tileAppearance;
        });
        AttachedToVisualTree += (_, _) => AttachLocalPreviewPrivacy((TopLevel.GetTopLevel(this) as MainWindow)?.LocalMediaPreviewPrivacy);
        DetachedFromVisualTree += (_, _) => DetachLocalPreviewPrivacy();
        ScrollViewer.SetHorizontalScrollBarVisibility(_grid, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        // UIX-13: each ListBoxItem fills its cell flush (no container padding or margin) so the tile's own symmetric
        // TileGap / 2 margin produces equal horizontal and vertical gaps between tiles, while _grid.Padding (Space4)
        // combines with the default 4 DIP tile margin into a uniform Space8 outer inset against MediaGridSurface.
        _grid.Styles.Add(new Avalonia.Styling.Style(selector => selector.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Avalonia.Styling.Setter(Avalonia.Controls.Primitives.TemplatedControl.PaddingProperty, new Thickness(0)),
                new Avalonia.Styling.Setter(Layoutable.MarginProperty, new Thickness(0)),
                new Avalonia.Styling.Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
                new Avalonia.Styling.Setter(ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Stretch)
            }
        });
        Panel body = new();
        _emptyActions.Children.Add(_importFiles); _emptyActions.Children.Add(_linkFolder); _emptyActions.Children.Add(_goDownloads);
        _empty.Classes.Add(WorkspaceEmptyState.TextClass);
        _emptyHelp.Classes.Add("muted");
        _emptyState.Children.Add(_empty); _emptyState.Children.Add(_emptyHelp); _emptyState.Children.Add(_emptyActions);
        body.Children.Add(_mediaAccessibleHeading);
        AutomationProperties.SetAccessibilityView(_mediaAccessibleHeading, AccessibilityView.Content);
        AutomationProperties.SetHeadingLevel(_mediaAccessibleHeading, 1);
        _retryIndex.Click += (_, _) => BuildTask = BuildAsync(force: true);
        CommandBindings.EnsureIconBeforeText(_retryIndex, "refresh-cw");
        AutomationProperties.SetAutomationId(_indexProgressBar, _indexProgressBar.Name);
        body.Children.Add(_grid); body.Children.Add(_emptyState); body.Children.Add(_indexState); body.Children.Add(_indexProgressBar);
        InstallFocus(body); // M4: the rows the focus mode hides are grouped, its row takes their place (MediaPage.Focus.cs)
        Border surface = new() { Name = "MediaGridSurface", Child = body, [!MarginProperty] = new DynamicResourceExtension("Workspace.Inset.WorkArea"), Classes = { "workspace-section-flush", "workspace-pane" } };
        Control bodyRow = WrapWithTagSidebar(surface); // MP4: the tag list of the Booru mode left of the grid (MediaPage.BooruMode.cs)
        ThemeRuntime.FollowApplied(this, ApplyBodyDensity);
        ActualThemeVariantChanged += (_, _) => ApplyBodyDensity();
        // The header belongs to the grid/filter column, not above the media sidebar.
        // Both sidebar and divider span the page host independently of that column's chrome.
        if (!deferSetup) _contentGrid!.Children.Add(_pageHeader);
        Content = bodyRow;
        if (!deferSetup) InstallLayout(); // MP5: finds the rows the layout shows or hides

        _sort.SelectionChanged += (_, _) => OnSortChanged();
        _sortDirection.Click += (_, _) => { if (!_localizing) ToggleSortDirection(); };
        _shuffle.Click += (_, _) => { _seed = unchecked(_seed * 31 + 17); Present(); };
        // Showing missing files is a filter term since M2 (MediaPage.Filters.cs WireFlag): chips, work view and the grid follow.
        _refresh.Click += (_, _) => BuildTask = BuildAsync(force: true);
        _goDownloads.Click += (_, _) => GoToDownloadsRequested?.Invoke();
        _importFiles.Click += (_, _) => { if (!_lifetime.IsCancellationRequested) ImportFilesRequested?.Invoke(); };
        _linkFolder.Click += (_, _) => { if (!_lifetime.IsCancellationRequested) LinkFolderRequested?.Invoke(); };
        InstallTileEnter(); // Enter on a focused tile (MediaPage.TileEnter.cs); registered first, so it runs after the other tunnel handlers
        InstallPanelArrowTracking();
        _grid.AddHandler(KeyDownEvent, OnGridOpenKey, RoutingStrategies.Tunnel);
        InstallTileInteraction(); // double click on a tile, Ctrl+wheel and Ctrl+Plus/Minus for the tile size (MediaPage.Interaction.cs)
        _grid.KeyDown += OnMediaGridCommandKey;
        _grid.AddHandler(KeyDownEvent, OnGridPageShortcut, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnPageRateAndTagKey, RoutingStrategies.Tunnel);
        _grid.AddHandler(KeyDownEvent, OnSelectAllWhilePresenting, RoutingStrategies.Tunnel);
        _grid.SelectionChanged += (_, e) =>
        {
            TrashSelectionChanged?.Invoke();
            if (_restoring) return;
            using var selectionPhase = PerformanceDiagnostics.Measure("media.selection.changed");
            // A new selection owns the page even without a routed pointer/key event (e.g. accessibility).
            // Do not let an earlier gallery return overwrite it while the next gallery is resolving.
            EndPendingReturn();
            _selectionStamp++;
            CloseSelectionMenu();
            ShowSelectionNote(null);
            UpdateSelectionBar();
            OnPanelSelectionChanged(e);
        };
        InstallReturnInterruption();
        RegisterWorkViewIds();
        if (deferSetup) _workViewRegistered = false;
        Texts.Changed += OnLanguageChanged;
        if (!deferSetup) Localize();
    }

    private void EnsureSelectionBar()
    {
        if (_selectionBar != null) return;
        using var phase = PerformanceDiagnostics.Measure("media.header.selection.mount");
        StackPanel selectionBar = BuildSelectionBar();
        _selectionBar = selectionBar;
        TrackHeaderGroupVisibility(selectionBar);
        _secondToolbar.Children.Insert(0, selectionBar);
        if (_deferSetup && !_deferSetupPending) LocalizeSelectionActions();
    }

    /// <summary>Finishes deferred shell setup in one layout + localize + work-view pass after host preferences are wired.</summary>
    internal void CompleteInitialSetup(ContentControl? host = null)
    {
        if (!_deferSetupPending || _lifetime.IsCancellationRequested) return;
        using (PerformanceDiagnostics.Measure("media.page.setup"))
        {
            _deferSetupPending = false;
            _workViewRegistered = true;
            InstallLayout();
            Localize();
        }
        if (host == null) MountPageSections();
        else AttachToHost(host);
    }

    private void AttachToHost(ContentControl host)
    {
        using var attach = PerformanceDiagnostics.Measure("media.host.attach");
        using (PerformanceDiagnostics.Measure("media.host.attach.rest"))
            host.Content = this;
        MountPageSections();
    }

    private void MountPageSections()
    {
        using (PerformanceDiagnostics.Measure("media.host.attach.grid"))
            _contentGrid!.Children.Insert(0, _bodySurface!);
        using (PerformanceDiagnostics.Measure("media.host.attach.header"))
            _contentGrid!.Children.Add(_pageHeader);
    }

    internal bool IsAvailable
    {
        set
        {
            _available = value;
            _managedImages.IsEnabled = value;
            _openTrash.IsEnabled = value;
            if (!value)
            {
                DismissStampAsk();
                CloseSizeOverview();
            }
            UpdateStatus();
        }
    }

    internal MediaLibrarySort Sort => SelectedSort;

    /// <summary>
    /// Shows the saved index as soon as it is read (in the background; the page stays responsive and says that it is
    /// loading), then brings it up to date in the background.
    /// </summary>
    internal Task ActivateAsync(bool rebuild = false)
    {
        using var phase = PerformanceDiagnostics.Measure("media.page.activate");
        bool wasHidden = _filterOptionsHidden;
        _filterOptionsHidden = false;
        if (wasHidden) TilePanel()?.ResumeInitialMediaViewport();
        RefreshContentBoundary();
        RefreshUserData();
        UpdateSearchTip();
        RefreshTagQueue(load: true);
        if (_filterOptionsControlsPending) RefreshFilterOptionsControls();
        // A known change may have happened after the in-flight build read its inputs.
        Task build = _building != null && !rebuild ? BuildTask : (BuildTask = BuildAsync(force: false, refresh: !rebuild));
        return wasHidden && _filterOptions == null ? Task.WhenAll(build, RestoreVisibleFilterOptionsAsync()) : build;
    }

    private async Task RestoreVisibleFilterOptionsAsync()
    {
        long revision = _filterOptionsRevision;
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, _lifetime);
            if (revision == _filterOptionsRevision && !_filterOptionsHidden)
                await RestoreFilterOptionsAsync();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
    }

    private void SetSnapshot(MediaLibrarySnapshot? snapshot, int? providerEntries = null)
    {
        bool changed = !ReferenceEquals(_snapshot, snapshot);
        _snapshot = snapshot;
        _archiveCachePreview = false;
        _providerEntries = providerEntries ?? (snapshot == null ? 0 : CountProviderEntries(snapshot));
        if (changed) InvalidateFilterOptions();
        if (_providerEntries > 0 && _booruPreviewPolicy == null) WarmBooruCatalog();
        else PrepareBooruPreviews();
    }

    /// <summary>Rebuilds the index (reusing unchanged threads), for example after an import added files.</summary>
    internal Task RebuildAsync() => BuildTask = BuildAsync(force: false);

    internal void ArchiveIndexChanged(MediaLibrarySnapshot? snapshot, bool visible)
    {
        if (_lifetime.IsCancellationRequested) return;
        using var phase = PerformanceDiagnostics.Measure("media.page.dataCallback.archiveIndex");
        _cacheWrite = ArchiveIndex?.CacheWrite;
        if (snapshot == null)
        {
            _building?.Cancel();
            _archiveIndexShown = null;
            SetSnapshot(MediaLibrarySnapshot.Empty, providerEntries: 0);
            Present(keepView: true, boundaryChanged: true);
        }
        else if (_archiveIndexShown?.TryGetTarget(out var shown) != true || !ReferenceEquals(snapshot, shown))
        {
            if (!visible) MarkParkedSourcesChanged();
            else if (_building != null) _archiveIndexPending = true;
            else BuildTask = BuildAsync(force: false, refresh: true);
        }
        else if (visible) UpdateStatusText();
    }

    private bool CanValidateInBackground(bool force, bool refresh) =>
        (refresh || ArchiveIndex != null || !force) && _snapshot != null && !_archiveCachePreview;

    private MediaLibraryProgress? EffectiveProgress => _progress ?? _archiveProgress;

    internal static int FormatProgressPercent(MediaLibraryProgress progress) =>
        progress.ThreadsTotal <= 0 ? 0
            : Math.Clamp((int)Math.Round(100.0 * Math.Min(progress.ThreadsDone, progress.ThreadsTotal) / progress.ThreadsTotal), 0, 100);

    private void OnArchiveIndexProgressChanged(MediaLibraryProgress? progress)
    {
        _archiveProgress = progress;
        if (_lifetime.IsCancellationRequested || Interlocked.Exchange(ref _archiveProgressPosted, 1) != 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _archiveProgressPosted, 0);
            if (_lifetime.IsCancellationRequested || _deferSetupPending) return;
            UpdateStatusText();
            if (_indexState.IsVisible) UpdateIndexStateText();
        }, DispatcherPriority.Background);
    }

    internal void ShowEarlyArchiveTiles(MediaLibrarySnapshot first, bool fromCache = false)
    {
        using var phase = PerformanceDiagnostics.Measure("media.page.dataCallback.firstTiles");
        if (_building == null || _snapshot != null || _lifetime.IsCancellationRequested) return;
        SetSnapshot(first, providerEntries: 0);
        _archiveCachePreview = fromCache;
        if (!fromCache) _validatingIndex = CanValidateInBackground(force: false, refresh: false);
        Present(keepView: true, background: false);
    }

    private async Task BuildAsync(bool force, bool refresh = false)
    {
        if (_lifetime.IsCancellationRequested) return;
        if (force) RefreshContentBoundary();
        _building?.Cancel();
        CancellationTokenSource building = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        _building = building;
        long sourceRevision = _sourceRevision;
        ArchiveIndexSession? archive = ArchiveIndex;
        if (!force && _snapshot == null && archive?.Current is { } warmCurrent && _manifests.HasNoReservationsWithoutIo)
        {
            SetSnapshot(warmCurrent);
            _archiveIndexShown = new(warmCurrent);
            _cacheWrite = archive.CacheWrite;
            _validatingIndex = CanValidateInBackground(force, refresh);
            Present(keepView: true, background: _deferSetup || warmCurrent.Entries.Count >= BackgroundPresentEntries);
        }
        _validatingIndex = CanValidateInBackground(force, refresh);
        _loadingCache = (archive != null && (_snapshot == null || _archiveCachePreview))
            || (!force && _snapshot == null && _cacheFile != null && !_cacheTried);
        _failed = false;
        _manifests.Invalidate(); // Files may have changed: earlier manifest views must prove their file identity again.
        Progress<MediaLibraryProgress> posted = new(value =>
        {
            if (!ReferenceEquals(_building, building)) return;
            _progress = value;
            UpdateStatusText();
            if (_indexState.IsVisible) UpdateIndexStateText();
        });
        // The build reports once per thread; the status line needs at most a few updates per second (and the last one).
        ThrottledProgress<MediaLibraryProgress> progress = new(posted, ProgressInterval, value => value.ThreadsDone >= value.ThreadsTotal);
        UpdateStatus();
        try
        {
            MediaLibrarySnapshot? loaded = null;
            if (archive != null && (_snapshot == null || _archiveCachePreview))
            {
                _loadingCache = true;
                UpdateStatusText();
                try
                {
                    if (!force && _snapshot == null && archive.Current == null && CanShowCachedPreview())
                    {
                        var (preview, display) = await Task.Run(async () =>
                        {
                            ArchiveIndexPreview? prefix = await archive.ReadCachePreviewAsync(building.Token).ConfigureAwait(false);
                            return (prefix, prefix?.Snapshot is { Entries.Count: > 0 } snapshot
                                ? await _manifests.ForCachedDisplayAsync(snapshot, building.Token).ConfigureAwait(false) : null);
                        }, building.Token);
                        if (_snapshot == null && ReferenceEquals(_building, building) && !building.IsCancellationRequested
                            && preview != null && display is { Entries.Count: > 0 } && archive.IsPublishedCachePreview(preview)
                            && CanShowCachedPreview())
                        {
                            PerformanceDiagnostics.Record("media.cache.preview", "apply", value: display.Entries.Count);
                            ShowEarlyArchiveTiles(display, fromCache: true);
                            // If the full read already finished, still give the bound prefix a
                            // layout turn before starting on the larger presentation.
                            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, building.Token);
                        }
                    }
                    loaded = await archive.ReadAsync(building.Token);
                }
                finally { if (ReferenceEquals(_building, building)) _loadingCache = false; }
            }
            else if (!force && _snapshot == null && _cacheFile is { } cacheFile && !_cacheTried)
            {
                _cacheTried = true;
                _loadingCache = true;
                UpdateStatus();
                MediaLibrarySnapshot? cached;
                Func<MediaLibraryIndexCacheFile, CancellationToken, Task<MediaLibrarySnapshot?>> load = LoadCache;
                try { cached = await Task.Run(() => load(cacheFile, building.Token), building.Token); }
                finally { if (ReferenceEquals(_building, building)) _loadingCache = false; }
                loaded = cached;
            }
            if (!ReferenceEquals(_building, building) || building.IsCancellationRequested) return;
            if (loaded == null && _archiveCachePreview)
            {
                SetSnapshot(null, providerEntries: 0);
                Present(boundaryChanged: true);
            }
            if (archive?.FirstTiles is { } first) ShowEarlyArchiveTiles(first);
            if (archive != null && (_archiveCachePreview || ReferenceEquals(_snapshot, archive.FirstTiles)))
                await PresentTask.WaitAsync(building.Token);
            if (loaded != null && (_snapshot == null || _archiveCachePreview))
            {
                var (visible, providerEntries) = await Task.Run(async () =>
                {
                    MediaLibrarySnapshot display = await _manifests.ForCachedDisplayAsync(loaded, building.Token).ConfigureAwait(false);
                    return (display, CountProviderEntries(display));
                }, building.Token);
                bool replacesPreview = _archiveCachePreview;
                using (PerformanceDiagnostics.Measure("media.page.dataCallback.cached"))
                {
                    if (!ReferenceEquals(_building, building) || building.IsCancellationRequested) return;
                    SetSnapshot(visible, providerEntries);
                    bool canValidateInBackground = CanValidateInBackground(force, refresh);
                    _validatingIndex = canValidateInBackground && !replacesPreview;
                    // Even a small cold presentation pays for the filter and sort paths on first use.
                    // Give input a turn between the cache callback and the first grid layout.
                    Present(keepView: true, background: archive != null && (_deferSetup || visible.Entries.Count >= BackgroundPresentEntries));
                }
                if (replacesPreview)
                {
                    await PresentTask.WaitAsync(building.Token);
                    if (!ReferenceEquals(_building, building) || building.IsCancellationRequested) return;
                    _validatingIndex = CanValidateInBackground(force, refresh);
                    UpdateStatus();
                }
            }
            MediaLibrarySnapshot? previous = force ? null : loaded ?? _snapshot;
            Func<BooruCatalogSnapshot?>? readBooru = ReadBooruCatalog;
            Func<Import.ManualImportCatalogSnapshot?>? readImports = ReadImportCatalog;
            Func<FolderSources.FolderSourceCatalogSnapshot?>? readFolders = ReadFolderSources;
            // Explicit refresh bypasses the kept views for sources owned by the page.
            MediaManifestCache manifests = force ? _manifests.NewRound(building.Token) : _manifests;
            Task<bool> managed = ReadManagedSourceAsync(building.Token);
            MediaLibrarySnapshot? displayed = _snapshot;
            Func<MediaLibrarySnapshot, Task>? publishFirstTiles = archive == null && displayed == null && !force ? PublishFirstTilesAsync : null;
            MediaLibrarySnapshot built;
            MediaLibrarySnapshot? usedArchive = null;
            bool changed;
            int providers;
            try
            {
                var scan = Task.Run(async () =>
                {
                    MediaLibrarySnapshot? latest = null;
                    if (archive != null)
                    {
                        if (!force) latest = await archive.ReadAsync(building.Token).ConfigureAwait(false);
                        latest ??= await archive.RefreshAsync(force).WaitAsync(building.Token).ConfigureAwait(false);
                    }
                    MediaLibrarySnapshot index = await MediaLibraryIndexBuilder.BuildAsync(_openReader, manifests,
                        previous, progress, building.Token, readBooru, readImports, readFolders,
                        publishFirstTiles: publishFirstTiles, archiveIndex: latest == null ? null
                            : await manifests.ForCachedDisplayAsync(latest, building.Token).ConfigureAwait(false)).ConfigureAwait(false);
                    bool differs = !refresh || displayed?.Complete != index.Complete
                        || !MediaLibrarySnapshot.SameContent(displayed, index)
                        || !displayed!.Warnings.SequenceEqual(index.Warnings);
                    return (index, differs, differs ? CountProviderEntries(index) : 0, latest);
                }, building.Token);
                await Task.WhenAll(scan, managed);
                (built, changed, providers, usedArchive) = await scan;
            }
            catch (FileNotFoundException)
            {
                await managed;
                if (_managedSourceEntries is not { Count: > 0 }) throw;
                (built, changed, providers) = (MediaLibrarySnapshot.Empty, !ReferenceEquals(displayed, MediaLibrarySnapshot.Empty), 0);
            }
            bool managedChanged = await managed;
            using (PerformanceDiagnostics.Measure("media.page.dataCallback.publish"))
            {
                if (!ReferenceEquals(_building, building) || building.IsCancellationRequested || sourceRevision != _sourceRevision) return;
                _progress = null;
                bool revalidatedSources = SourcesOutdated;
                _validatedSourceRevision = sourceRevision;
                if (archive != null)
                {
                    _archiveIndexShown = usedArchive == null ? null : new(usedArchive);
                    _cacheWrite = archive.CacheWrite;
                }
                if (changed) SetSnapshot(built, providers);
                if (revalidatedSources) RefreshFilterOptionsControls();
                if (changed || managedChanged || revalidatedSources) Present(keepView: true, background: archive != null);
            }
            if (_cacheFile is { } file)
            {
                long limit = CacheLimitBytes?.Invoke() ?? MediaLibraryIndexCache.DefaultLimitBytes;
                // Written only when the index differs from what the file holds; otherwise this is a comparison in memory.
                (int entryLimit, int threadLimit) = CacheCountLimits?.Invoke() ?? (MediaLibraryIndexCache.DefaultEntryLimit, MediaLibraryIndexCache.DefaultThreadLimit);
                MediaLibrarySnapshot toSave = _snapshot ?? built;
                try
                {
                    var written = await Task.Run(() => file.SaveAsync(toSave, limit, entryLimit, threadLimit, building.Token), building.Token);
                    if (ReferenceEquals(_building, building)) _cacheWrite = written;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // A cache is optional.
                if (!ReferenceEquals(_building, building)) return;
            }
            if (_snapshot is { } current && (changed || _audioScan == null)) StartAudioProbe(current);
            Task userData = _userDataTask;
            if (!userData.IsCompleted) await userData.WaitAsync(building.Token);
        }
        catch (OperationCanceledException) when (building.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            if (ReferenceEquals(_building, building)) _failed = true;
        }
        finally
        {
            if (ReferenceEquals(_building, building))
            {
                _building = null; _progress = null; UpdateStatus();
                if (sourceRevision != _sourceRevision && !_filterOptionsHidden && !_lifetime.IsCancellationRequested)
                {
                    _archiveIndexPending = false;
                    await BuildAsync(force: false, refresh: true);
                }
                else if (_archiveIndexPending)
                {
                    _archiveIndexPending = false;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (ArchiveIndex?.Current is { } latest) ArchiveIndexChanged(latest, IsEffectivelyVisible);
                    }, DispatcherPriority.Background);
                }
            }
            building.Dispose();
        }

        async Task PublishFirstTilesAsync(MediaLibrarySnapshot first)
        {
            Task presentation = await Dispatcher.UIThread.InvokeAsync<Task>(() =>
            {
                using var callback = PerformanceDiagnostics.Measure("media.page.dataCallback.firstTiles");
                if (!ReferenceEquals(_building, building) || building.IsCancellationRequested) return Task.CompletedTask;
                SetSnapshot(first, providerEntries: 0);
                _validatingIndex = CanValidateInBackground(force, refresh);
                Present(keepView: true, background: false);
                return PresentTask;
            }, DispatcherPriority.Background, building.Token);
            await presentation.ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, building.Token);
        }

        bool CanShowCachedPreview() => SelectedSort == MediaSortPreference.DefaultSort
            && SortDirection == MediaSortPreference.DefaultDirection && _scopedAlbum is null && _collectionMembers is null
            && !AllTerms().Any();
    }

    private static int CountProviderEntries(MediaLibrarySnapshot snapshot) =>
        snapshot.Entries.Count(entry => entry.BooruPostId != null || BooruMediaIdentity.IsBooruThread(entry.Thread));

    /// <summary>How often the grid has been rebuilt; lets a test see that typing does not rebuild it per keystroke.</summary>
    internal int PresentCount { get; private set; }

    /// <summary>
    /// From this many entries on, filtering, ordering and grouping run off the UI thread; only the swap of the rows happens on it.
    /// Smaller libraries present at once, so a click shows its result in the same turn.
    /// </summary>
    internal int BackgroundPresentEntries { get; set; } = 2000;
    /// <summary>Completes when the presentation that is running now (if any) has been applied or was replaced by a newer one.</summary>
    internal Task PresentTask { get; private set; } = Task.CompletedTask;
    /// <summary>
    /// Test seam: when set, every background presentation awaits it (with its number, see <see cref="PresentRunCount"/>) after its rows
    /// are computed and before it asks to be applied, so a test can hold a run open (a late, already cancelled run must not overwrite
    /// a newer one). Runs off the UI thread.
    /// </summary>
    internal Func<int, CancellationToken, Task>? PresentGate { get; set; }
    /// <summary>How many background presentations have been started; the n-th one passes n to <see cref="PresentGate"/>.</summary>
    internal int PresentRunCount { get; private set; }
    private CancellationTokenSource? _presenting;
    private bool _presentPending;
    private bool _presentPendingKeepsView;
    // Counts the user's own selection changes: a presentation computed in the background keeps the selection it was started with
    // only when nothing was selected or unselected meanwhile.
    private long _selectionStamp;
    // The selection stamp right after a Ctrl+A that came while a presentation was running (-1: none).
    private long _selectAllStamp = -1;
    private PresentIndexHolder? _presentIndex;
    private IReadOnlySet<MediaLibraryEntry>? _passingTagOccurrences;
    private long _queryVersion;
    private long _presentedQueryVersion;

    private sealed class PresentIndexHolder
    {
        private readonly Lazy<(IReadOnlyList<MediaLibraryEntry> Entries, int Hidden)> _visible;
        private readonly Lazy<MediaLibraryPresentIndex> _index;
        private readonly Lazy<ILookup<ResourceId, MediaLibraryEntry>> _byThread;
        private readonly MediaContentBoundary? _boundary;

        internal PresentIndexHolder(MediaLibrarySnapshot snapshot, MediaContentBoundary? boundary)
        {
            Snapshot = snapshot;
            _boundary = boundary;
            _visible = new(() => boundary?.Apply(snapshot.Entries) ?? (snapshot.Entries, 0));
            _index = new(() => new MediaLibraryPresentIndex(Visible.Entries));
            _byThread = new(() => Visible.Entries.ToLookup(entry => entry.Thread));
        }

        internal MediaLibrarySnapshot Snapshot { get; }
        internal MediaContentBoundary? Boundary => _boundary;
        internal (IReadOnlyList<MediaLibraryEntry> Entries, int Hidden) Visible => _visible.Value;
        internal bool NeedsBoundaryRead => _boundary != null && !_visible.IsValueCreated;
        internal MediaLibraryPresentIndex Index => _index.Value;
        /// <summary>P-058: the admitted occurrences by thread, made once per index when a tag delta first needs them (MediaPage.RasterRows.cs).</summary>
        internal ILookup<ResourceId, MediaLibraryEntry> ByThread => _byThread.Value;
    }

    // Everything a presentation reads from the page and its controls, taken on the UI thread; the computation touches nothing else.
    private sealed record PresentInputs(IReadOnlyList<MediaLibraryEntry> All, PresentIndexHolder? Holder, MediaLibraryFilter? Filter,
        bool InvalidFilter, MediaLibrarySort Sort, MediaLibrarySortDirection Direction, bool IncludeMissing, int Seed, MediaLibraryUserData UserData,
        MediaLibraryUserOrder? UserOrder, MediaAudioMap Audio,
        MediaLibraryUntagged? Untagged, IReadOnlyList<MediaLibraryTile> OldTiles, int[] SelectedPositions, long SelectionStamp)
    {
        // MP1/MP4: the page-side terms (tagging queue, source tags), the queue keys taken now and the reader of the source tags (it reads
        // the Booru catalog, so a presentation with source tags always runs off the UI thread).
        internal MediaPageTermFilter? PageTerms { get; init; }
        internal IReadOnlyList<MediaLibraryEntry>? ManagedSource { get; init; }
        internal Func<IReadOnlyList<MediaLibraryEntry>, int, CancellationToken, Task<ScopedAlbumMembers>>? ResolveAlbum { get; init; }
        internal IReadOnlySet<MediaAlbumMemberKey>? CollectionMembers { get; init; }
        internal MediaOrientationFilter? OrientationMatches { get; init; }
        internal IReadOnlySet<TagQueueKey>? Queue { get; init; }
        internal Func<MediaSourceTagIndex?>? SourceTags { get; init; }
        /// <summary>The search text this presentation was made for; the row where it was found names it.</summary>
        internal string? SearchText { get; init; }
        /// <summary>
        /// The data asked for this presentation (the index, own state, the tagging queue, sound results, the language), not the user's query: it
        /// keeps the view where it is (MediaPage.ViewKeep.cs).
        /// </summary>
        internal bool KeepView { get; init; }
        /// <summary>P-058: the rows the grid shows now and the own data they were made with; positions that keep their tile keep their row.</summary>
        internal MediaLibraryTileRow[]? PreviousRows { get; init; }
        internal MediaLibraryUserData? PreviousRowData { get; init; }
        /// <summary>P-058: counts the row states the grid reads (realized rows).</summary>
        internal RowStateCounter? RowStates { get; init; }
        /// <summary>P-058: the published presentation a pure tag delta may be patched onto (null: full path).</summary>
        internal PresentBase? TagBase { get; init; }
    }

    private sealed record PresentResult(IReadOnlyList<MediaLibraryTile> Tiles, MediaLibraryEntry[] Shown, int[] PresentPositions,
        MediaLibraryTileRow[] Rows, int ShownMissing, int Unfiltered, bool FilterActive, string? ErrorKey, int AudioUnknown,
        int? UntaggedTiles, MediaLibraryUntagged? Untagged, IReadOnlyList<int> Restored, MediaLibraryUserOrder? UserOrder, int BoundaryHidden, int StampOmittedTiles,
        IReadOnlySet<MediaLibraryEntry>? PassingTagOccurrences, IReadOnlyList<MediaLibraryEntry> MatchingOccurrences, MediaTextCounts? Breakdown = null, int UnavailableAlbumMembers = 0,
        int ReusedRows = 0, bool PatchedTagDelta = false)
    {
        internal IReadOnlySet<Guid>? ManagedMatchingIds { get; init; }
        internal MediaLibraryTile[]? TaggableTiles { get; init; }
    }

    /// <param name="keepView">
    /// True when the data changed and not the query (a rebuilt index, own state, the queue, sound results, the language): the grid keeps its scroll
    /// anchor, the selected tile's place on screen and the previews it shows (MediaPage.ViewKeep.cs). A changed filter, order or search starts fresh.
    /// </param>
    private void Present(bool keepView = false, bool boundaryChanged = false, bool background = false)
    {
        if (_lifetime.IsCancellationRequested) return;
        _presenting?.Cancel();
        _presenting = null;
        // A query presentation that is still being computed is not turned into a data one by a refresh that replaces it.
        keepView = keepView && !(_presentPending && !_presentPendingKeepsView);
        if (!keepView)
        {
            _queryVersion++;
            InvalidateMatchQuery();
        }
        else DismissMatchAsks();
        // P-058: every presentation is one filter revision; only the result of the newest one is ever published (MediaPage.FilterRevision.cs).
        long revision = NextFilterRevision();
        PresentInputs inputs = CapturePresentInputs() with { KeepView = keepView };
        inputs = inputs with { TagBase = CaptureTagBase(inputs) };
        Lazy<FilterOptions>? filterOptions = _archiveCachePreview ? null : CaptureFilterOptions(inputs.Holder);
        RefreshThreadMedia(inputs.CollectionMembers is null ? inputs.Filter : null);
        // Even a warm Booru catalog read probes the filesystem.
        if (!background && inputs.ResolveAlbum is null && (long)inputs.All.Count + (inputs.ManagedSource?.Count ?? 0) < BackgroundPresentEntries && inputs.Holder?.NeedsBoundaryRead != true
            && inputs.OrientationMatches == null
            && !(inputs.PageTerms?.NeedsSourceTags == true && ReadBooruCatalog != null))
        {
            _presentPending = false;
            PresentTask = Task.CompletedTask;
            PresentResult result = ComputePresent(inputs, CancellationToken.None);
            bool deferOptions = DeferHiddenFilterOptions;
            // A small synchronous presentation must not wait on a worker that is restoring its options.
            if (filterOptions != null && !deferOptions)
                PublishFilterOptions(filterOptions, filterOptions.IsValueCreated ? filterOptions.Value : new FilterOptions(inputs.Holder!.Visible.Entries));
            ApplyPresent(inputs, result, revision);
            NotePublished(revision);
            if (filterOptions != null && deferOptions)
                PresentTask = OpenActions.RunAsync(() => PublishDeferredFilterOptionsAsync(filterOptions, _lifetime), "media.present.options");
            return;
        }
        CancellationTokenSource presenting = new();
        _presenting = presenting;
        _presentPending = true;
        _presentPendingKeepsView = keepView;
        UpdateManagedMatchesLink();
        UpdateSizeOverview();
        UpdateSelectionBar();
        bool newCollectionCheck = inputs.CollectionMembers is not null
            && !ReferenceEquals(inputs.CollectionMembers, _lastPresent?.Inputs.CollectionMembers);
        if ((boundaryChanged || newCollectionCheck) && _tiles.Count != 0)
        {
            // Retire the old rows and sidebar before the worker reads the newly restricted catalog or album.
            PresentInputs cleared = inputs with
            {
                All = [], Holder = null, KeepView = false, TagBase = null, ManagedSource = null,
                SourceTags = null, PageTerms = null, OrientationMatches = null, SelectedPositions = []
            };
            ApplyPresent(cleared, ComputePresent(cleared, CancellationToken.None,
                cleared.ResolveAlbum is null ? null : new ScopedAlbumMembers([], 0)));
        }
        PresentTask = PresentInBackgroundAsync(inputs, presenting, ++PresentRunCount, revision, filterOptions);
    }

    private async Task PresentInBackgroundAsync(PresentInputs inputs, CancellationTokenSource presenting, int run, long revision,
        Lazy<FilterOptions>? filterOptions)
    {
        bool published = false;
        try
        {
            Func<int, CancellationToken, Task>? gate = PresentGate;
            PresentResult result = await Task.Run(async () =>
            {
                ScopedAlbumMembers? album = null;
                if (inputs.ResolveAlbum is { } resolve)
                {
                    (IReadOnlyList<MediaLibraryEntry> admitted, int hidden) = inputs.Holder?.Visible ?? (inputs.All, 0);
                    album = await resolve(admitted, hidden, presenting.Token).ConfigureAwait(false);
                }
                PresentResult computed = ComputePresent(inputs, presenting.Token, album);
                presenting.Token.ThrowIfCancellationRequested();
                if (gate != null) await gate(run, presenting.Token).ConfigureAwait(false);
                return computed;
            }, presenting.Token);
            if (_deferSetup && !_firstLayoutRecorded && ArchiveIndex != null)
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, presenting.Token);
            if (presenting.IsCancellationRequested || _lifetime.IsCancellationRequested || !ReferenceEquals(_presenting, presenting)
                || !IsCurrentFilterRevision(revision))
            {
                NoteDiscarded();
                return;
            }
            _presentPending = false;
            ApplyPresent(inputs, result, revision);
            NotePublished(revision);
            published = true;
            // The filter pickers use the same admitted entries, but their catalogs can be prepared
            // after publishing the raster. A later presentation may share or supersede this work.
            if (filterOptions != null)
                await PublishDeferredFilterOptionsAsync(filterOptions, presenting.Token);
        }
        catch (OperationCanceledException) { if (!published) NoteCancelled(); }
        catch (Exception error) when (UnhandledErrors.TryRecover(error, "media.present"))
        {
            // Logged and shown; the grid keeps what it had.
            if (ReferenceEquals(_presenting, presenting))
            {
                if (ReferenceEquals(_filterOptionsWork, filterOptions)) _filterOptionsWork = null;
                _presentPending = false;
                UpdateStatus();
            }
        }
        finally
        {
            if (ReferenceEquals(_presenting, presenting)) _presenting = null;
            presenting.Dispose();
        }
    }

    private bool DeferHiddenFilterOptions => _deferSetup && !IsFilterSurfaceOpen && !_filterAdd.IsPopoverOpen;

    private async Task PublishDeferredFilterOptionsAsync(Lazy<FilterOptions> work, CancellationToken token)
    {
        bool Current() => !_lifetime.IsCancellationRequested && !token.IsCancellationRequested
            && ReferenceEquals(work, _filterOptionsWork);

        bool deferOptions = DeferHiddenFilterOptions;
        if (deferOptions)
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, token);
        if (_filterOptionsHidden || !Current()) return;
        FilterOptions options = await Task.Run(() => work.Value, token);
        if (deferOptions) await Dispatcher.UIThread.InvokeAsync(PublishIfCurrent, DispatcherPriority.Background, token);
        else PublishIfCurrent();

        void PublishIfCurrent()
        {
            if (Current()) PublishFilterOptions(work, options);
        }
    }

    private PresentInputs CapturePresentInputs()
    {
        MediaLibrarySnapshot? snapshot = _snapshot;
        if (snapshot != null && !ReferenceEquals(_presentIndex?.Snapshot, snapshot))
            _presentIndex = new PresentIndexHolder(snapshot, ContentBoundaryForPresentation());
        MediaLibraryFilter? filter = null;
        bool invalid = false;
        try { filter = CurrentFilter(); }
        catch (ArgumentException) { invalid = true; }
        // Selected tiles that are still shown stay selected; the others drop out (see MediaPage.Selection.cs).
        MediaPageTermFilter? pageTerms = MediaPageTermFilter.From(_terms);
        Func<BooruCatalogSnapshot?>? readBooru = ReadBooruCatalog;
        MediaSourceTagIndexCache sourceTagCache = _sourceTagCache;
        return new PresentInputs(snapshot?.Entries ?? Array.Empty<MediaLibraryEntry>(), snapshot == null ? null : _presentIndex, filter, invalid,
            Sort, SortDirection, HasField(MediaFilterField.Missing), _seed, _userData, snapshot == null ? null : _userOrder,
            _audio, _untagged, _tiles, _grid.Selection.SelectedIndexes.ToArray(), _selectionStamp)
        {
            PageTerms = pageTerms,
            ManagedSource = _managedSourceEntries,
            ResolveAlbum = CaptureAlbumScope(snapshot?.Complete != true || _contentProfile?.Filter is not null),
            CollectionMembers = _collectionMembers,
            OrientationMatches = CaptureOrientationFilter(),
            SearchText = _nameFilter.Text,
            Queue = pageTerms?.NeedsQueue == true ? _queueKeys : null,
            PreviousRows = _grid.ItemsSource as MediaLibraryTileRow[],
            PreviousRowData = _rowsUserData,
            RowStates = _rowStates,
            SourceTags = pageTerms?.NeedsSourceTags != true ? null : () =>
            {
                try
                {
                    if (readBooru is null) return default;
                    return sourceTagCache.For(readBooru());
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException)
                {
                    return default;
                }
            }
        };
    }

    // Filter, group and order (the index), and make the rows. Touches no control and no page state, so it may run on any thread.
    private static PresentResult ComputePresent(PresentInputs input, CancellationToken token,
        ScopedAlbumMembers? album = null)
    {
        using var computePhase = PerformanceDiagnostics.Measure("media.present.compute");
        // P-058: a change of the own tags alone is patched onto the published presentation when that is exact (MediaPage.RasterRows.cs).
        if (album is null && TryPatchTagDelta(input, input.RowStates, token) is { } patched) return patched;
        (IReadOnlyList<MediaLibraryEntry> all, int boundaryHidden) = input.Holder?.Visible ?? (input.All, 0);
        if (input.CollectionMembers is { } members)
        {
            List<MediaLibraryEntry> scoped = [];
            foreach (MediaLibraryEntry entry in all)
            {
                token.ThrowIfCancellationRequested();
                if (MatchesCollectionMember(entry, members)) scoped.Add(entry);
            }
            all = scoped;
            boundaryHidden = 0;
            input = input with { Holder = null, UserOrder = null };
        }
        if (album is not null)
        {
            all = album.Members.Where(member => member.Tile is not null).SelectMany(member => member.Tile!.Occurrences)
                .Distinct<MediaLibraryEntry>(ReferenceEqualityComparer.Instance).ToArray();
        }
        string? errorKey = null;
        IReadOnlyList<MediaLibraryEntry> passing;
        int audioUnknown = 0;
        int? untaggedTiles = null;
        int? stampScopeCount = null;
        int unsavedOmitted = 0;
        bool filterActive = false;
        IReadOnlySet<Guid>? managedMatchingIds = null;
        IReadOnlyList<MediaTextTally>? tally = null; // where the words were found, for the media that pass every other filter
        MediaLibraryUntagged? untagged = input.Untagged;
        if (input.InvalidFilter)
        {
            errorKey = "media.filter.error.invalid";
            filterActive = true;
            passing = Array.Empty<MediaLibraryEntry>();
        }
        else
        {
            try
            {
                MediaLibraryFilter filter = input.Filter!;
                filterActive = album is not null || input.CollectionMembers is not null || !filter.IsEmpty
                    || input.PageTerms != null || input.OrientationMatches != null;
                // P-058: the scan itself looks at the token, so a replaced filter revision stops inside the loop.
                MediaLibraryFilterResult result = MediaLibraryFilterEngine.Evaluate(all, filter, input.UserData, input.Audio, token);
                passing = result.Passing;
                // MP1/MP4: the tagging queue and the source tags narrow what the core filter let through.
                tally = result.TextTally;
                MediaSourceTagIndex? sourceTags = input.SourceTags?.Invoke();
                managedMatchingIds = ManagedMatches(input, filter, sourceTags, token);
                if (input.PageTerms is { } pageTerms)
                {
                    passing = pageTerms.Apply(passing, input.Queue, sourceTags, input.UserData, token);
                    if (tally != null) tally = KeepTallied(tally,
                        pageTerms.Apply(tally.Select(item => item.Entry).ToArray(), input.Queue, sourceTags, input.UserData, token));
                }
                if (input.OrientationMatches is { } orientationMatches)
                {
                    // P-059: unknown headers are read first, together and within the configured budget; then matching only looks up.
                    orientationMatches.Prefetch(tally == null ? passing : passing.Concat(tally.Select(item => item.Entry)), token);
                    passing = passing.Where(entry => orientationMatches.Matches(entry, token)).ToArray();
                    if (tally != null) tally = tally.Where(item => orientationMatches.Matches(item.Entry, token)).ToArray();
                }
                if (errorKey == null && album is null && boundaryHidden > 0)
                {
                    // Count the same query before the content cap, while retaining only the admitted projection for actions.
                    IReadOnlyList<MediaLibraryEntry> beforeCap = filterActive
                        ? MediaLibraryFilterEngine.Evaluate(input.All, filter, input.UserData, input.Audio, token).Passing : input.All;
                    if (input.PageTerms is { } terms) beforeCap = terms.Apply(beforeCap, input.Queue, sourceTags, input.UserData, token);
                    if (input.OrientationMatches != null)
                    {
                        // Only the admitted files have been inspected. Keep the withheld candidates in the action's
                        // omission count without probing them or counting admitted files of the wrong shape.
                        HashSet<MediaLibraryEntry> visible = all.ToHashSet<MediaLibraryEntry>(ReferenceEqualityComparer.Instance);
                        HashSet<MediaLibraryEntry> matched = passing.ToHashSet<MediaLibraryEntry>(ReferenceEqualityComparer.Instance);
                        beforeCap = beforeCap.Where(entry => !visible.Contains(entry) || matched.Contains(entry)).ToArray();
                    }
                    stampScopeCount = MediaLibraryGrouping.CountTiles(beforeCap, includeMissing: true);
                }
                else if (errorKey == null && !input.IncludeMissing)
                    unsavedOmitted = passing.Count(entry => entry.Presence != MediaLibraryPresence.Present);
                audioUnknown = result.UnknownSoundVideos;
                if (errorKey == null && !filter.WithoutMediaTags)
                {
                    if (untagged?.IsFor(all, input.UserData) != true) untagged = MediaLibraryUntagged.Of(all, input.UserData);
                    untaggedTiles = untagged?.CountTiles(passing);
                }
            }
            catch (MediaLibraryFilterException exception)
            {
                tally = null;
                errorKey = exception.Error switch
                {
                    MediaLibraryFilterError.PeopleUnavailable => "media.filter.peopleUnavailable",
                    MediaLibraryFilterError.UnknownPerson => "media.filter.error.unknownPerson",
                    MediaLibraryFilterError.UnknownTag => "media.filter.error.unknownTag",
                    MediaLibraryFilterError.TagsUnavailable => "media.filter.error.tags",
                    MediaLibraryFilterError.FavoritesUnavailable => "media.filter.error.favorites",
                    MediaLibraryFilterError.LabelsUnavailable => "media.filter.error.labels",
                    _ => "media.filter.error.ratings"
                };
                passing = Array.Empty<MediaLibraryEntry>();
            }
            catch (MediaPageTermException exception)
            {
                errorKey = exception.TextKey;
                filterActive = true;
                passing = Array.Empty<MediaLibraryEntry>();
            }
            catch (ArgumentException)
            {
                errorKey = "media.filter.error.invalid";
                filterActive = true;
                passing = Array.Empty<MediaLibraryEntry>();
            }
        }
        if (errorKey != null) untaggedTiles = null;
        token.ThrowIfCancellationRequested();
        // Filter the occurrences first; a tile of equal bytes stays when any of its occurrences passed.
        MediaLibraryUserData userData = input.UserData;
        // S01: the tag count and rating keys are read for every index entry; they are made here (off the UI thread for a large index),
        // and only when the chosen order needs them. The page keeps the result for the next presentation (ApplyPresent).
        MediaLibraryUserOrder? userOrder = album is null ? MediaLibraryUserOrder.For(input.Sort, all, userData, input.UserOrder) : null;
        IReadOnlyList<MediaLibraryTile> tiles = album is not null ? FilterAlbumMembers(album.Members, passing, userData) : input.Holder is { } holder
            ? holder.Index.Build(passing, input.Sort, input.IncludeMissing, input.Seed, userData.IsFavorite, token, input.Direction, userOrder)
            : MediaLibraryGrouping.Build(all, passing, input.Sort, input.IncludeMissing, input.Seed, userData.IsFavorite, input.Direction, userOrder);
        MediaLibraryEntry[] shown = new MediaLibraryEntry[tiles.Count];
        int missing = 0;
        for (int i = 0; i < shown.Length; i++)
        {
            shown[i] = tiles[i].Entry;
            if (shown[i].Presence == MediaLibraryPresence.Missing) missing++;
        }
        int unfiltered = album is not null ? album.Members.Count(member => member.Tile is not null) : !filterActive ? shown.Length
            : input.Holder is { } counted ? counted.Index.CountTiles(input.IncludeMissing) : MediaLibraryGrouping.CountTiles(all, input.IncludeMissing);
        token.ThrowIfCancellationRequested();
        // Own state is read from the data this presentation was built with, so a row never mixes two reads. P-058: a position that shows
        // the same tile from the same data keeps its row (and its already read state); the tile list then holds that row's tile.
        MediaLibraryTileRow[]? previousRows = album is null && ReferenceEquals(input.PreviousRowData, userData) ? input.PreviousRows : null;
        MediaLibraryTileRow[] rows = StableRows(tiles, userData, input.RowStates, previousRows, previousRows == null ? null : _ => true, token,
            out MediaLibraryTile[] stableTiles, out int reusedRows);
        tiles = stableTiles;
        IReadOnlyList<int> restored = RestoredSelection(input, tiles);
        // errorKey is null here exactly when the filter ran; with a text it also tallied. The tiles the scope shows are the grid's own.
        MediaTextCounts? breakdown = tally == null || errorKey != null ? null
            : MediaTextCounts.Of(tally, input.IncludeMissing, input.Filter!.TextFields, shown.Length);
        // The display group keeps all admitted duplicates. Filter-scoped tag actions use the actual matching occurrences.
        IReadOnlySet<MediaLibraryEntry>? passingTagOccurrences = filterActive && !ReferenceEquals(passing, all) && tiles.Any(tile => tile.IsGroup)
            ? passing.ToHashSet<MediaLibraryEntry>(ReferenceEqualityComparer.Instance) : null;
        MediaLibraryTile[] taggableTiles = ComputeTaggableTiles(tiles, passingTagOccurrences, token);
        return new PresentResult(tiles, shown, MediaLibraryView.PresentIndex(shown), rows, missing, unfiltered, filterActive, errorKey,
            audioUnknown, untaggedTiles, untagged, restored, userOrder ?? input.UserOrder, boundaryHidden,
            stampScopeCount is int scope ? Math.Max(0, scope - tiles.Count) : unsavedOmitted, passingTagOccurrences, passing, breakdown,
            album?.Unavailable ?? 0)
        { ReusedRows = reusedRows, ManagedMatchingIds = errorKey == null ? managedMatchingIds : null, TaggableTiles = taggableTiles };
    }

    private static MediaLibraryTile[] ComputeTaggableTiles(IReadOnlyList<MediaLibraryTile> tiles,
        IReadOnlySet<MediaLibraryEntry>? passingTagOccurrences, CancellationToken token)
    {
        if (tiles.Count == 0) return Array.Empty<MediaLibraryTile>();
        List<MediaLibraryTile> result = new(tiles.Count);
        for (int i = 0; i < tiles.Count; i++)
        {
            if (((i + 1) & MediaLibraryFilterEngine.CancellationCheckMask) == 0) token.ThrowIfCancellationRequested();
            MediaLibraryTile tile = tiles[i];
            MediaLibraryTile candidate = passingTagOccurrences is { } passing && tile.IsGroup
                ? tile with { Occurrences = tile.Occurrences.Where(passing.Contains).ToArray() }
                : tile;
            if (CanTagTile(candidate)) result.Add(candidate);
        }
        return result.Count == 0 ? Array.Empty<MediaLibraryTile>() : result.ToArray();
    }

    // The entries of the tally the page-side terms kept. Both lists follow the order of the index (the terms only remove), so one pass pairs them.
    private static IReadOnlyList<MediaTextTally> KeepTallied(IReadOnlyList<MediaTextTally> tally, IReadOnlyList<MediaLibraryEntry> kept)
    {
        List<MediaTextTally> result = new(kept.Count);
        int next = 0;
        foreach (MediaTextTally item in tally)
        {
            if (next == kept.Count) break;
            if (!ReferenceEquals(item.Entry, kept[next])) continue;
            result.Add(item);
            next++;
        }
        return result;
    }

    private static IReadOnlyList<int> RestoredSelection(PresentInputs input, IReadOnlyList<MediaLibraryTile> tiles)
    {
        if (input.SelectedPositions.Length == 0) return Array.Empty<int>();
        MediaLibraryTileKey[] selected = MediaLibrarySelection.Pick(input.OldTiles, input.SelectedPositions).Select(MediaLibraryTileKey.Of).ToArray();
        return MediaLibrarySelection.Restore(selected, tiles);
    }

    private void ApplyPresent(PresentInputs input, PresentResult result, long revision = 0)
    {
        using var applyPhase = PerformanceDiagnostics.Measure("media.present.apply", revision: revision);
        // A presentation the data asked for keeps the view: where the grid stands is taken before anything of the old rows changes
        // (MediaPage.ViewKeep.cs); the previews they show are taken right before the swap.
        ViewKeep? keep = input.KeepView ? CaptureView() : null;
        MediaLibraryTileKey? focusedTile = input.KeepView ? CaptureTileFocus() : null;
        PresentCount++;
        RenderSourceOptions();
        CloseSelectionMenu();
        NoteRows(input, result);
        NoteTagDelta(input, result);
        InvalidateSharedMediaMenu();
        DismissMatchAsks();
        _filterActive = result.FilterActive;
        _filterFailed = result.ErrorKey != null;
        _managedMatchingIds = result.ManagedMatchingIds;
        _untaggedTiles = result.UntaggedTiles;
        _untagged = result.Untagged;
        _userOrder = result.UserOrder;
        _audioUnknown = result.AudioUnknown;
        _filterErrorKey = result.ErrorKey;
        _filterError.Text = result.ErrorKey == null ? null : Texts.T(result.ErrorKey);
        _filterError.IsVisible = result.ErrorKey != null;
        _filterRetry.Content = Texts.T("media.filter.retry");
        _filterRetry.IsVisible = result.ErrorKey is "media.filter.error.queue" or "media.filter.error.sourceTags";
        _filterRetry.IsEnabled = true;
        AutomationProperties.SetName(_filterRetry, Texts.T("media.filter.retry"));
        UpdateAudioNote();
        // The selection may have changed while the rows were made; then it is carried over from what is selected now.
        // Ctrl+A pressed meanwhile (and nothing changed the selection after it) meant every tile of the new list, not of the old one.
        bool allRequested = _selectAllStamp == _selectionStamp;
        _selectAllStamp = -1;
        IReadOnlyList<int> restored = allRequested ? Array.Empty<int>()
            : input.SelectionStamp == _selectionStamp ? result.Restored
            : MediaLibrarySelection.Restore(SelectedTiles.Select(MediaLibraryTileKey.Of).ToArray(), result.Tiles);
        _tiles = result.Tiles;
        _passingTagOccurrences = result.PassingTagOccurrences;
        if (result.TaggableTiles is { } taggable)
        {
            _stampProjection = _tiles;
            Volatile.Write(ref _taggableTiles, taggable);
        }
        _sizeMatches = result.MatchingOccurrences;
        _sizeIncludesMissing = input.IncludeMissing;
        _presentedQueryVersion = _queryVersion;
        _shownArchiveCachePreview = _archiveCachePreview && input.Holder != null;
        _shown = result.Shown;
        _mediaViewRanks = null;
        PresentPositions = result.PresentPositions;
        _shownMissing = result.ShownMissing;
        _unavailableAlbumMembers = result.UnavailableAlbumMembers;
        _boundaryHidden = result.BoundaryHidden;
        _stampOmittedTiles = result.StampOmittedTiles;
        _unfiltered = result.Unfiltered;
        _breakdownCounts = result.Breakdown;
        _breakdownText = input.SearchText ?? string.Empty;
        MediaTilePanel? keepViewPanel = keep != null && _grid.IsEffectivelyVisible ? TilePanel() : null;
        int previousRowCount = (_grid.ItemsSource as IReadOnlyCollection<MediaLibraryTileRow>)?.Count ?? 0;
        if (keep != null && keepViewPanel == null) HandOverThumbnails();
        _restoring = true;
        try
        {
            using var bindPhase = PerformanceDiagnostics.Measure("media.present.bind", revision: revision);
            keepViewPanel?.BeginKeepViewSwap(previousRowCount);
            try
            {
                using (PerformanceDiagnostics.Measure("media.grid.itemsSource", revision: revision))
                    _grid.ItemsSource = result.Rows;
            }
            finally
            {
                keepViewPanel?.EndKeepViewSwap();
            }
            if (allRequested) _grid.Selection.SelectAll();
            else SelectIndexes(restored);
            if (keep != null)
            {
                HoldListScroll();
                if (!AlreadyAtKeptTop(keep))
                {
                    using var anchorPhase = PerformanceDiagnostics.Measure("media.grid.restoreAnchor", revision: revision);
                    RestoreView(keep);
                }
            }
        }
        finally { _restoring = false; }
        if (result.Rows.Length > 0 && !_firstLayoutRecorded && !_firstLayoutArmed)
        {
            _firstBindTimestamp = Stopwatch.GetTimestamp();
            _firstBindRevision = revision;
            _firstLayoutArmed = true;
            _grid.LayoutUpdated += OnFirstGridLayoutUpdated;
        }
        UpdateSortDirection();
        UpdateStatus();
        RefreshTagSidebar(); // MP4: the tag list counts the tiles now shown
        // With no results the grid owns the empty state and the reset action. Keep the dock preference for when results return.
        if (_panelHasItems != ShowPanelEmptyState) ApplyLayoutPlan();
        SyncPanelToRows(keepReply: input.KeepView);
        // If a recycled container lost keyboard focus, restore focus to the matching or visible tile.
        if (focusedTile is { } key && CaptureTileFocus() != key)
            QueueVisibleTileFocus(key, NavigationMethod.Unspecified);
    }

    private bool AlreadyAtKeptTop(ViewKeep keep) =>
        keep.Pivot == 0 && Math.Abs(keep.Offset) < 0.5
        && _tiles.Count > 0 && keep.OldTiles.Count > 0
        && MediaLibraryTileKey.Of(keep.OldTiles[0]) == MediaLibraryTileKey.Of(_tiles[0])
        && TilePanel()?.CaptureAnchor() is { } anchor && anchor.Index == 0 && Math.Abs(anchor.Offset) < 0.5;

    private void OnFirstGridLayoutUpdated(object? sender, EventArgs e)
    {
        if (!_firstLayoutArmed || _lifetime.IsCancellationRequested)
        {
            _firstLayoutArmed = false;
            _grid.LayoutUpdated -= OnFirstGridLayoutUpdated;
            return;
        }
        if (!_grid.GetRealizedContainers().Any(container => container.IsEffectivelyVisible && container.Bounds.Width > 0
                && container.Bounds.Height > 0 && container.DataContext is MediaLibraryTileRow)) return;
        _firstLayoutArmed = false;
        _firstLayoutRecorded = true;
        _grid.LayoutUpdated -= OnFirstGridLayoutUpdated;
        PerformanceDiagnostics.Record("media.grid.firstLayout", "end", revision: _firstBindRevision,
            value: Stopwatch.GetTimestamp() - _firstBindTimestamp);
    }

    private Button? EmptyPrimaryAction => _emptyActions.Children.OfType<Button>()
        .FirstOrDefault(button => button.IsEffectivelyVisible && button.Classes.Contains("primary"));

    private void UpdateStatus()
    {
        if (_deferSetupPending) return;
        UpdateSizeOverview();
        UpdateStatusText();
        UpdateManagedMatchesLink();
        string name = _nameFilter.Text ?? string.Empty;
        bool namedSearch = _filterActive && MediaLibraryFilter.HasText(name);
        bool boundaryEmpty = !_filterActive && _boundaryHidden > 0;
        _empty.Text = boundaryEmpty ? MediaLibraryCatalog.ContentBoundaryCount(_boundaryHidden)
            : Texts.T(namedSearch ? "emptyState.downloads.searchDescription" : _filterActive ? "media.filter.noMatch" : "media.empty");
        // A refused filter explains itself above the grid; the grid stays empty.
        bool showEmpty = _snapshot != null && _shown.Count == 0 && !_managedMatches.IsVisible
            && (_building == null || (!IndexActionsBlocked && _filterActive))
            && !_filterFailed && !_presentPending;
        _emptyState.Title = !showEmpty ? null
            : boundaryEmpty ? Texts.T("media.title")
            : namedSearch ? Texts.T("emptyState.media.noQueryMatches", name)
            : _filterActive ? Texts.T("emptyState.filtered.title")
            : Texts.T("emptyState.archive.noMediaTitle");
        _emptyState.RefreshAutomation();
        _empty.IsVisible = showEmpty;
        _emptyState.IsVisible = showEmpty;
        _grid.IsVisible = !showEmpty;
        bool firstIndexFailed = _shown.Count == 0 && _failed;
        bool firstIndexPending = _snapshot == null && (_building != null || _loadingCache || !_available);
        _indexState.IsVisible = !showEmpty && (firstIndexFailed || firstIndexPending);
        if (_indexState.IsVisible)
        {
            _indexState.IsError = firstIndexFailed;
            _retryIndex.Content = Texts.T("media.refresh");
            UpdateIndexStateText(firstIndexFailed);
        }
        // An empty library points to Downloads and Archive; a filter that matches nothing offers to reset it (C3).
        _emptyActions.IsVisible = showEmpty;
        _goDownloads.IsVisible = !_filterActive && !boundaryEmpty && GoToDownloadsRequested != null;
        _importFiles.IsVisible = !_filterActive && !boundaryEmpty && ImportFilesRequested != null;
        _linkFolder.IsVisible = !_filterActive && !boundaryEmpty && LinkFolderRequested != null;
        _emptyHelp.IsVisible = showEmpty && !_filterActive && !boundaryEmpty && (ImportFilesRequested != null || LinkFolderRequested != null);
        // An empty library shows the sentence and its action only; with a filter the filters stay, since they are the way out.
        _headerBody.IsVisible = !(showEmpty && !_filterActive);
        if (_mediaTitleQuery.IsVisible != _headerBody.IsVisible)
        {
            _mediaTitleQuery.IsVisible = _headerBody.IsVisible;
            ScheduleHeaderFit();
        }
        _linkFolder.Classes.Set("primary", _linkFolder.IsVisible && !_importFiles.IsVisible);
        _goDownloads.Classes.Set("primary", _goDownloads.IsVisible && !_importFiles.IsVisible && !_linkFolder.IsVisible);
        _emptyReset.IsVisible = _filterActive;
        // AP2/A6: a file name that matches nothing here can be tried in Archive in one step.
        _emptySearchInArchive.IsVisible = showEmpty && namedSearch && SearchInArchiveRequested != null;
        if (_emptySearchInArchive.IsVisible)
        {
            _emptySearchInArchive.Content = Texts.T("search.carry.toArchive", name);
            AutomationProperties.SetName(_emptySearchInArchive, Texts.T("search.carry.toArchive", name));
        }
        _refresh.IsEnabled = !_lifetime.IsCancellationRequested;
        UpdateUntaggedLink();
        UpdateSearchPresentation();
        UpdateFilterToggle();
        UpdateSelectionBar();
        EndFocusWithoutHeader();
    }

    // The status line alone: what a progress tick changes. Every count in it is kept, so a tick costs no pass over the index.
    private void UpdateStatusText()
    {
        int threads = _snapshot?.Threads.Count ?? 0;
        int missing = _shownMissing;
        List<string> parts = new();
        if (_snapshot != null && (_shown.Count > 0 || _managedMatchingIds is not { Count: > 0 }))
            parts.Add(_filterActive && !_filterFailed ? CountPhrases.MediaFilterSummary(_shown.Count, _unfiltered)
                : CountPhrases.MediaSummary(_shown.Count, threads, missing));
        if (_unavailableAlbumMembers > 0)
            parts.Add(Texts.T("media.albums.scopeUnavailable", _unavailableAlbumMembers.ToString("N0", Texts.Culture)));
        if (_scopedAlbum is null && _collectionMembers is null)
        {
            if (ThreadMediaSummary() is { } threadMedia) parts.Add(threadMedia);
            if (_snapshot != null && _providerEntries - _boundaryHidden is > 0 and int provider)
                parts.Add(Texts.Count("booru.media.statusCount", provider));
            if (_boundaryHidden > 0) parts.Add(MediaLibraryCatalog.ContentBoundaryCount(_boundaryHidden));
            if (_snapshot != null && _queueOpen > 0) parts.Add(Texts.T("media.status.queue", _queueOpen.ToString("N0", Texts.Culture))); // MP3
        }
        if (_snapshot is { Complete: false } && _building == null) parts.Add(Texts.T("media.incomplete"));
        if (_failed) parts.Add(Texts.T("media.failed"));
        if (_snapshot == null && _building == null && !_failed && !_available) parts.Add(Texts.T("media.notReady"));
        if (CacheLimitNote() is { } note) parts.Add(note);
        _status.Text = string.Join(" · ", parts);
        MediaLibraryProgress? activeProgress = EffectiveProgress;
        string? progressTip = _loadingCache ? Texts.T("media.cache.loading")
            : activeProgress is { ThreadsTotal: > 0 } progress
                ? Texts.Count("media.indexing", progress.ThreadsTotal, Texts.Number(progress.ThreadsDone), Texts.Number(progress.ThreadsTotal))
                : _building != null ? Texts.T("archive.index.updating") : null;
        if (progressTip != null) parts.Add(progressTip);
        ToolTip.SetTip(_status, parts.Count == 0 ? null : string.Join(" · ", parts));
        string refreshTip = Texts.T("media.refresh");
        ToolTip.SetTip(_refresh, progressTip == null ? refreshTip : refreshTip + "\n" + progressTip);
        UpdateSubtleIndexProgress(activeProgress);
        UpdateMediaHeaderContext();
        UpdateStatusAttention(); // MP5: a status line the layout left out still shows what is not a count
        RefreshFocusRow();
    }

    private void UpdateIndexStateText(bool? firstIndexFailedOverride = null)
    {
        bool firstIndexFailed = firstIndexFailedOverride ?? (_shown.Count == 0 && _failed);
        string message = firstIndexFailed ? Texts.T("media.failed")
            : _loadingCache ? Texts.T("media.cache.loading")
            : EffectiveProgress is { ThreadsTotal: > 0 } progress
                ? Texts.T("archive.index.updatingPercent", FormatProgressPercent(progress).ToString(Texts.Culture))
            : _building != null ? Texts.T("archive.index.updating")
            : Texts.T("media.notReady");
        _indexState.Show(message, firstIndexFailed ? _retryIndex : null);
    }

    private void UpdateSubtleIndexProgress(MediaLibraryProgress? activeProgress)
    {
        bool showSubtle = _snapshot != null && (_building != null || _loadingCache || activeProgress != null);
        if (!showSubtle)
        {
            _indexProgressBar.IsIndeterminate = false;
            _indexProgressBar.IsVisible = false;
            UpdateIndexProgressContext(null);
            return;
        }

        string caption = activeProgress is { ThreadsTotal: > 0 } progress
            ? Texts.T("archive.index.updatingPercent", FormatProgressPercent(progress).ToString(Texts.Culture))
            : Texts.T("archive.index.updatingShort");
        UpdateIndexProgressContext(caption);

        if (activeProgress is { ThreadsTotal: > 0 } determinate)
        {
            _indexProgressBar.IsIndeterminate = false;
            _indexProgressBar.Minimum = 0;
            _indexProgressBar.Maximum = determinate.ThreadsTotal;
            _indexProgressBar.Value = Math.Clamp(determinate.ThreadsDone, 0, determinate.ThreadsTotal);
            _indexProgressBar.Opacity = 1.0;
        }
        else if (MeowChan.Desktop.Motion.MotionPolicy.IsFull
            && TopLevel.GetTopLevel(this)?.Classes.Contains(MeowChan.Desktop.Motion.MotionPolicy.OffClass) != true)
        {
            _indexProgressBar.IsIndeterminate = true;
            _indexProgressBar.Opacity = 0.75;
        }
        else
        {
            _indexProgressBar.IsIndeterminate = false;
            _indexProgressBar.Minimum = 0;
            _indexProgressBar.Maximum = 100;
            _indexProgressBar.Value = 100;
            _indexProgressBar.Opacity = 0.35;
        }
        _indexProgressBar.IsVisible = true;
    }

    // The saved index has a write limit (a setting); near it and above it the page says so instead of silently rebuilding.
    private string? CacheLimitNote()
    {
        if (_cacheWrite is not { } write) return null;
        string Size(long bytes) => SizeText.Format(bytes);
        string setting = Texts.T("budgets.mediaIndexCache"), category = Texts.T("settings.storageLimits");
        return write.Status switch
        {
            MediaLibraryIndexCacheWriteStatus.TooManyEntries => Texts.T("media.cache.tooMany",
                (CacheCountLimits?.Invoke().Entries ?? MediaLibraryIndexCache.DefaultEntryLimit).ToString("N0", Texts.Culture),
                (CacheCountLimits?.Invoke().Threads ?? MediaLibraryIndexCache.DefaultThreadLimit).ToString("N0", Texts.Culture),
                Texts.T("budgets.mediaIndexEntries"), Texts.T("budgets.mediaIndexThreads"), category),
            MediaLibraryIndexCacheWriteStatus.TooLarge => Texts.T("media.cache.overLimit", Size(write.LimitBytes), setting, category),
            _ when write.NearOrOverLimit => Texts.T("media.cache.nearLimit", Size(write.Bytes), Size(write.LimitBytes), setting, category),
            _ => null
        };
    }

    internal string? PosterCacheDirectory { get; set; }

    // A decoded preview is kept by its bytes (the tile view gets a lease and gives it back), so scrolling back does not decode it again.
    private Task<Bitmap?> LoadThumbnailAsync(MediaLibraryTile tile, CancellationToken token) =>
        TileThumbnailDecoder?.Invoke(tile, token) ?? MediaTileThumbnails.LoadAsync(tile, OpenManifestAsync, PosterCacheDirectory, token);

    private Task<MediaAssetSnapshot> OpenManifestAsync(string directory, CancellationToken token) => _manifests.OpenAsync(directory, token);

    /// <summary>How many manifest views (and roughly how much memory) a media page keeps for its tiles and menus.</summary>
    internal static MediaManifestBudget ManifestBudget { get; set; } = MediaManifestBudget.Default;

    private MediaLibraryTileRow? SelectedRow => _grid.SelectedItem as MediaLibraryTileRow;

    internal Task OpenSelectedAsync() => SelectedRow is { } row ? OpenRowAsync(row) : Task.CompletedTask;

    // The gallery around one tile (Enter, double click, the media panel's "open in gallery"): a playing panel video pauses first.
    private async Task OpenRowAsync(MediaLibraryTileRow row, MediaLibraryEntry? version = null)
    {
        if (_lifetime.IsCancellationRequested || OpenGallery == null) return;
        if (IndexActionsBlocked)
        {
            ShowSelectionNote(Texts.T("media.selection.reason.building"));
            return;
        }
        if ((uint)row.Index >= (uint)_shown.Count || !ReferenceEquals(_shown[row.Index], row.Entry))
        {
            ShowSelectionNote(MediaMenuReasons.Unavailable);
            return;
        }
        (IReadOnlyList<MediaLibraryEntry> window, int start) = MediaLibraryView.GalleryWindow(_shown, PresentPositions, row.Index);
        // A tile whose file is not saved (shown with "missing files") has nothing to show: say so instead of a click or Enter that does nothing.
        if (start < 0) { ShowSelectionNote(MediaMenuReasons.NotSaved); return; }
        if (version != null && version != window[start])
        {
            MediaLibraryEntry[] selected = window.ToArray();
            selected[start] = version;
            window = selected;
        }
        _ = PausePanelVideo();
        await OpenGallery(window, start);
    }

    /// <summary>Puts the keyboard focus back on the grid (its selected tile, else the first) once the tiles are laid out; the list itself is not focusable.</summary>
    internal void FocusGrid(Func<bool>? current = null, NavigationMethod method = NavigationMethod.Unspecified) => Dispatcher.UIThread.Post(() =>
    {
        if (_lifetime.IsCancellationRequested || _panelObscured || !_grid.IsEffectivelyVisible || current?.Invoke() == false) return;
        int index = SelectedRow?.Index ?? (_grid.ItemCount > 0 ? 0 : -1);
        if (index < 0) return;
        _grid.ScrollIntoView(index);
        if (_panelObscured || current?.Invoke() == false) return; // Scrolling can run layout and invalidate the presentation.
        (_grid.ContainerFromIndex(index) as Control ?? _grid).Focus(method);
    }, DispatcherPriority.Loaded);

    internal void RestoreMediaMenuActionFocus(Control? origin, Func<bool> hostCurrent)
    {
        long revision = _mediaMenuRevision;
        long serial = _mediaMenuSerial;
        object? rows = _grid.ItemsSource;
        object? originData = origin?.DataContext;
        bool Current() => hostCurrent() && !_lifetime.IsCancellationRequested && !IndexActionsBlocked && IsEffectivelyVisible
            && revision == _mediaMenuRevision && serial == _mediaMenuSerial
            && ReferenceEquals(rows, _grid.ItemsSource);

        Dispatcher.UIThread.Post(() =>
        {
            if (!Current()) return;
            if (origin is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }
                && origin.IsAttachedToVisualTree() && ReferenceEquals(originData, origin.DataContext)
                && origin.Focus()) return;
            FocusGrid(Current);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>I7: the star of a tile corner runs the shared "favorites.toggle" media action for the shown occurrence.</summary>
    private Task ToggleTileFavoriteAsync(MediaLibraryEntry entry)
    {
        if (ExecuteMediaMenuActionAsync is not { } execute || _lifetime.IsCancellationRequested) return Task.CompletedTask;
        object? rows = _grid.ItemsSource;
        return execute("favorites.toggle", entry, () => !_lifetime.IsCancellationRequested && ReferenceEquals(rows, _grid.ItemsSource));
    }

    internal async Task EditSelectedTagsAsync()
    {
        if (_grid.Selection.Count == 1 && SelectedRow is { State.CanEditMediaTags: true } row && EditTags != null) await EditTags(row.Entry);
    }

    /// <summary>The post address of a provider medium as the catalog states it, validated; null for any other entry.</summary>
    internal Uri? ProviderPostUrl(MediaLibraryEntry entry)
    {
        if (entry.BooruIdentity is not { } identity) return null;
        // A missing claim means the post is blocked, pending or the catalog is not loaded; do not
        // synthesize a provider address for it (the gallery action already refuses the same case).
        return ProviderClaim(identity) is { } claim ? BooruMediaIdentity.PostUrl(identity, claim.PostUrl) : null;
    }

    private BooruPostClaim? ProviderClaim(BooruPostKey identity)
    {
        if (_booruPreviewPolicy is { } policy) return policy.PublishedPost(identity);
        if (_booruMenuCatalog is { } catalog) return MediaSourceMenu.ReadProvider(identity, () => catalog);
        WarmBooruCatalog();
        return null;
    }

    private async Task<string?> ReadMediaSearchUrlAsync(MediaLibraryEntry entry, CancellationToken token)
    {
        if (entry.AssetId != null) return await MediaSourceMenu.ReadOriginalAsync(entry, OpenManifestAsync, token);
        return MediaSourceMenu.Original(await ReadMediaAttachmentAsync(entry, token));
    }

    private async Task<CapturedAttachment?> ReadMediaAttachmentAsync(MediaLibraryEntry entry, CancellationToken token)
    {
        if (entry is not { PostId: { } postId, Position: { } position, Variant: "original" }) return null;
        try
        {
            await using ArchiveReader reader = await _openReader(token);
            ArchivedThreadView? thread = await reader.ReadThreadAsync(entry.Thread, token);
            if (thread == null || thread.Summary.Revision != entry.ThreadRevision) return null;
            int index = thread.FindPostIndex(postId);
            return index < 0 ? null : thread.Posts[index].Attachments?.FirstOrDefault(item =>
                item.Position == position && item.MediaId == entry.MediaId && item.AttachmentRevisionKey == entry.AttachmentRevisionKey);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or ObjectDisposedException or Microsoft.Data.Sqlite.SqliteException) { return null; }
    }

    private volatile BooruCatalogSnapshot? _booruMenuCatalog;
    private int _booruCatalogWarming;

    /// <summary>Reads a catalog for standalone pages without a host preview policy.</summary>
    private void WarmBooruCatalog()
    {
        if (_booruMenuCatalog != null || ReadBooruCatalog is not { } read || _lifetime.IsCancellationRequested
            || Interlocked.Exchange(ref _booruCatalogWarming, 1) == 1) return;
        _ = Task.Run(() =>
        {
            try { _booruMenuCatalog = read(); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException) { }
            finally { Volatile.Write(ref _booruCatalogWarming, 0); }
        });
    }

    internal async Task OpenProviderPostAsync(MediaLibraryEntry entry, Uri? archivePost = null)
    {
        if ((archivePost ?? ProviderPostUrl(entry)) is not { } url) return;
        try
        {
            await (OpenProviderPage?.Invoke(url) ?? ExternalLauncher.OpenAsync(url.AbsoluteUri));
            ShowSelectionNote(null);
        }
        catch (Exception error) when (error is not OutOfMemoryException) { ShowSelectionNote(Texts.T("booru.media.openFailed")); }
    }

    internal async Task CopyProviderPostAsync(MediaLibraryEntry entry, Uri? archivePost = null)
    {
        if ((archivePost ?? ProviderPostUrl(entry)) is not { } url) return;
        try
        {
            if (CopyProviderPage != null) await CopyProviderPage(url);
            else if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(url.AbsoluteUri);
            else throw new InvalidOperationException("The clipboard is unavailable.");
            ShowSelectionNote(Texts.T("booru.media.copied"));
        }
        catch (Exception error) when (error is not OutOfMemoryException) { ShowSelectionNote(Texts.T("booru.media.copyFailed")); }
    }

    internal async Task ShowSelectedInThreadAsync()
    {
        if (SelectedRow is { Entry.PostId: not null } row && ShowInThread != null) await ShowInThread(row.Entry);
    }

    private async void OnMediaGridCommandKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.IsCapturing || CommandRouter.IsNativeInput(e.Source, e.Key)) return;
        if (TryTrashSelectionKey(e) || OnSelectionKey(e)) return;
        try
        {
            // The gallery's own "show in thread" command (T by default): one tile with a post; otherwise it does nothing.
            if (CommandBindings.Matches(e, "gallery.show-in-thread"))
            {
                e.Handled = true;
                if (_grid.Selection.Count > 1) ShowSelectionNote(MediaMenuReasons.SeveralSelected);
                else if (_grid.Selection.Count == 1) await ShowSelectedInThreadAsync();
                else ShowSelectionNote(MediaMenuReasons.Unavailable);
                return;
            }
            // The media rules of the thread the tile belongs to (the menu item's command).
            if (CommandBindings.Matches(e, "rules.edit-scope"))
            {
                e.Handled = true;
                if (_grid.Selection.Count > 1) ShowSelectionNote(MediaMenuReasons.SeveralSelected);
                else if (!_lifetime.IsCancellationRequested && !IndexActionsBlocked && SelectedRow is { } ruleRow
                    && HasThreadRules(ruleRow.Entry) && EditThreadRules != null) EditThreadRules(ruleRow.Entry);
                else ShowSelectionNote(MediaMenuReasons.Unavailable);
                return;
            }
            // media.similar.find: local similarity search on one eligible saved medium.
            if (CommandBindings.Matches(e, PhotoSimilarityMenu.CommandId))
            {
                e.Handled = true;
                TryFindSimilarOnSelection(explain: true);
                return;
            }
            // media.tags.edit: several selected tiles tag together (the selection bar's action), one edits its own tags.
            if (CommandBindings.Matches(e, "media.tags.edit"))
            {
                e.Handled = true;
                await EditTagsByShortcutAsync();
                return;
            }
            // media.queue.add: the selection (or nothing when nothing is selected) goes to the tagging queue, like the selection bar's action.
            if (CommandBindings.Matches(e, "media.queue.add"))
            {
                e.Handled = true;
                if (_grid.Selection.Count > 0 && !IndexActionsBlocked && AddToTagQueue != null) await AddSelectionToQueueAsync();
                else ExplainSelectionUnavailable();
                return;
            }
            // tagging.remove (Delete): the selected media that are in the tagging queue leave it; otherwise the key does nothing. It never deletes a file.
            if (CommandBindings.Matches(e, "tagging.remove"))
            {
                e.Handled = true;
                await RemoveSelectionFromQueueAsync();
                return;
            }
            // M / U / F: every selected tile (revision 20, MediaPage.FavoriteKeys).
            if (TryRouteGridFavoriteKey(e)) return;
            // R: the tile the key came from (a focused tile that is not selected becomes the selection, as Enter does), or the selection.
            if (CommandBindings.Matches(e, "media.rating.edit"))
            {
                e.Handled = true;
                await RateAndTagByKeyAsync(e.Source as Control);
                return;
            }
            // Rating, details, export, folder and file path of the medium (menu commands): the same actions and gates as the tile menu.
            foreach (string id in MediaShortcutCommands)
                if (CommandBindings.Matches(e, id))
                {
                    e.Handled = true;
                    await RunMediaCommandByShortcutAsync(id);
                    return;
                }
        }
        catch (Exception error) when (UnhandledErrors.TryRecover(error, "media.grid.key")) { /* Logged and shown. */ }
    }

    private void OnGridOpenKey(object? sender, KeyEventArgs e)
    {
        // The item route owns a focused tile. Buttons, chips and links in a tile
        // keep their own activation even when the grid has a selection.
        if (!ReferenceEquals(e.Source, _grid) || _lifetime.IsCancellationRequested || ShortcutService.IsCapturing
            || !IsOpenKey(e) || SelectedRow == null) return;
        e.Handled = true;
        FlushArrowPanelSelection();
        OpenActions.Start(() => _grid.Selection.Count > 1 ? OpenSelectionGalleryAsync() : OpenSelectedAsync(), "media.grid.key");
    }

    /// <summary>The Tags shortcut: the same popover as "Rate and tag…" for the one tile or the selection, with the tag field focused.</summary>
    internal async Task EditTagsByShortcutAsync()
    {
        if (_lifetime.IsCancellationRequested || IndexActionsBlocked || _selectionBusy) return;
        if (_panel is { IsKeyboardFocusWithin: true } panel && _panelShown) { await panel.EditTagsAsync(); return; }
        if (_grid.Selection.Count > 1) { await TagSelectionAsync(initialFocus: QuickTagInitialFocus.TagInput); return; }
        if (SelectedRow is not { } row) return;
        bool Current() => !_lifetime.IsCancellationRequested && !IndexActionsBlocked && IsEffectivelyVisible;
        MediaLibraryEntry entry = row.Entry;
        Control anchor = _grid.ContainerFromItem(row) ?? _grid;
        await OpenRateAndTagAsync(entry, row, anchor, Current, initialFocus: QuickTagInitialFocus.TagInput);
    }

    /// <summary>Why the tile cannot be tagged (null when it can): unknown tag index, a provider medium, no bound version.</summary>
    private static string? TagsBlockedReason(MediaLibraryEntry entry, MediaLibraryEntryState? state) =>
        state?.CanEditMediaTags == true ? null : state == null || !state.TagsKnown ? MediaMenuReasons.TagsUnknown
            : MediaMenuReasons.Tags(entry.AttachmentRevisionKey == null && entry.LocalSlot == null
                ? GalleryMediaTagUnavailable.NoPostVersion : GalleryMediaTagUnavailable.InvalidIdentity,
                providerMedia: entry.BooruPostId != null);

    /// <summary>
    /// Common entry to "Rate and tag…" for the selection row, menu, keyboard and inspector. The inspector
    /// continues to act on its displayed occurrence independently of the grid selection.
    /// </summary>
    private async Task OpenRateAndTagAsync(MediaLibraryEntry entry, MediaLibraryTileRow row, Control anchor, Func<bool> current, QuickTagInitialFocus initialFocus,
        CancellationToken sidebarToken = default)
    {
        if (!sidebarToken.CanBeCanceled && _grid.Selection.Count > 1 && !_selectionBusy) { await TagSelectionAsync(anchor, initialFocus); return; }
        if (_selectionBusy || !current()) return;
        if (_presentPending && !_presentPendingKeepsView)
        {
            ShowSelectionNote(Texts.T("media.selection.reason.building"));
            return;
        }
        long labelQuery = _queryVersion, labelBoundary = _stampBoundaryVersion, labelSelection = _selectionStamp;
        bool LabelCurrent() => current() && SingleTagScopeIsCurrent(labelQuery, labelBoundary)
            && (row.Index < 0 && sidebarToken.CanBeCanceled ? PanelOccurrenceIsCurrent(row)
                : labelSelection == _selectionStamp && RowOfTile(MediaLibraryTileKey.Of(row.Tile), row.Index) is { } presented
                    && SamePanelTagTarget(entry, presented.Entry));
        if (TagServices is { } services && (row.Tile.IsGroup || entry.FolderItemId != null && entry.Sha256 == null
                || TagPopoverAsync == null && EditTagsForMenuAsync == null && ExecuteMediaMenuActionAsync == null))
        {
            long query = _queryVersion, boundary = _stampBoundaryVersion;
            bool ScopeCurrent() => SingleTagScopeIsCurrent(query, boundary) && (!sidebarToken.CanBeCanceled || current());
            await OpenSelectionTagPopoverAsync([MatchingTagTile(row.Tile)], anchor, initialFocus, services,
                singleCurrent: ScopeCurrent, singleIndex: row.Index, sidebarToken: sidebarToken,
                colorLabelTarget: entry, colorLabelCurrent: LabelCurrent, showColorLabelOccurrence: row.Tile.IsGroup);
            return;
        }
        string? blocked = TagsBlockedReason(entry, row.State);
        if (TagPopoverAsync is { } popover)
        {
            await popover(entry, anchor, QuickTagPopoverContext.ContextOf(entry, _shown, row.Index), current,
                new RateAndTagRequest(initialFocus, blocked, FocusGridNow, sidebarToken, LabelCurrent, DockHeader: VisiblePanelDockHeader));
            return;
        }
        if (blocked != null)
        {
            QuickTagPopover.OpenBlocked(anchor, entry.Name ?? string.Empty, blocked, new QuickTagPopoverOptions
            {
                IsCurrent = current, FocusFallback = FocusGridNow, DockHeader = VisiblePanelDockHeader
            });
            return;
        }
        if (EditTagsForMenuAsync != null) await EditTagsForMenuAsync(entry, current);
        else await ExecuteMediaActionAsync("media.tags.edit", entry, current);
    }

    // media.rating.edit (R) opens "Rate and tag" on the tile; the stars and the removal rate the selected tile directly (Shift+1 to 5, Shift+0).
    private static readonly string[] MediaShortcutCommands =
    {
        "media.rating.edit", "media.rating.set-1", "media.rating.set-2", "media.rating.set-3", "media.rating.set-4", "media.rating.set-5", "media.rating.clear",
        "media.label.red", "media.label.yellow", "media.label.green", "media.label.blue", "media.label.clear",
        "media.details", "media.export-original", "media.show-in-folder", "media.copy-path", "media.next-untagged"
    };

    /// <summary>The shortcut for a menu command of one medium. With several selected tiles (KB-06, never silent): export exports the selection, a
    /// rating key rates every selected saved tile whose rating is known, a colour label key labels every selected saved tile whose label is known
    /// and reports the count, and details, folder and file path say that they need a single item (the menu's reason, in the selection note line);
    /// otherwise they need exactly one saved tile, like the menu entries they stand for.</summary>
    internal async Task RunMediaCommandByShortcutAsync(string id)
    {
        if (id == "media.next-untagged") { SelectNextUntagged(); return; }
        if (id == "media.rating.edit") { await RateAndTagByKeyAsync(null); return; }
        if (_lifetime.IsCancellationRequested || IndexActionsBlocked || _selectionBusy) { ExplainSelectionUnavailable(); return; }
        if (id == "media.export-original" && _grid.Selection.Count > 1) { await ExportSelectionAsync(); return; }
        if (_grid.Selection.Count > 1)
        {
            if (id.StartsWith("media.rating.", StringComparison.Ordinal))
            {
                await RateSelectionByShortcutAsync(id);
                return;
            }
            if (id.StartsWith("media.label.", StringComparison.Ordinal))
            {
                await LabelSelectionByShortcutAsync(id);
                return;
            }
            ShowSelectionNote(MediaMenuReasons.SeveralSelected);
            return;
        }
        if (ExecuteMediaMenuActionAsync == null || _grid.Selection.Count != 1 || SelectedRow is not { } row || row.Entry.Presence != MediaLibraryPresence.Present) return;
        if (id.StartsWith("media.rating.", StringComparison.Ordinal) && row.State?.RatingKnown != true) return;
        if (id.StartsWith("media.label.", StringComparison.Ordinal) && row.State?.LabelKnown != true) return;
        bool Current() => !_lifetime.IsCancellationRequested && !IndexActionsBlocked && IsEffectivelyVisible;
        await ExecuteMediaActionAsync(id, row.Entry, Current);
    }

    // Freeze the selected row identities before writing. A rating can passively replace the grid rows; that refresh must not cancel the remaining
    // selected targets or retarget the shortcut to replacement rows. Tiles that cannot be rated are left alone.
    private async Task RateSelectionByShortcutAsync(string id)
    {
        bool Current() => !_lifetime.IsCancellationRequested && !IndexActionsBlocked && IsEffectivelyVisible;
        MediaLibraryTileRow[] targets = _grid.Selection.SelectedItems.OfType<MediaLibraryTileRow>()
            .Where(row => row.Entry.Presence == MediaLibraryPresence.Present && row.State?.RatingKnown == true)
            .OrderBy(row => row.Index).ToArray();
        if (ExecuteMediaMenuActionAsync == null || targets.Length == 0)
        {
            ShowSelectionNote(MediaMenuReasons.Unavailable);
            return;
        }
        _selectionBusy = true;
        UpdateSelectionBar();
        try
        {
            foreach (MediaLibraryTileRow row in targets)
            {
                if (!Current()) { ExplainSelectionUnavailable(); return; }
                await ExecuteMediaActionAsync(id, row.Entry, Current);
            }
        }
        finally
        {
            _selectionBusy = false;
            if (!_lifetime.IsCancellationRequested) UpdateSelectionBar();
        }
    }

    // Freeze the selected row identities before writing. A colour label write can passively replace the grid rows; that refresh must not cancel
    // the remaining selected targets or retarget the shortcut to replacement rows. Tiles whose label cannot be written are left alone.
    private async Task LabelSelectionByShortcutAsync(string id)
    {
        bool Current() => !_lifetime.IsCancellationRequested && !IndexActionsBlocked && IsEffectivelyVisible;
        MediaLibraryTileRow[] targets = _grid.Selection.SelectedItems.OfType<MediaLibraryTileRow>()
            .Where(row => row.Entry.Presence == MediaLibraryPresence.Present && row.State?.LabelKnown == true)
            .OrderBy(row => row.Index).ToArray();
        if (ExecuteMediaMenuActionAsync == null && ExecuteMediaMenuActionWithResultAsync == null || targets.Length == 0)
        {
            ShowSelectionNote(MediaMenuReasons.Unavailable);
            return;
        }
        _selectionBusy = true;
        UpdateSelectionBar();
        int applied = 0;
        int failed = 0;
        try
        {
            foreach (MediaLibraryTileRow row in targets)
            {
                if (!Current()) { ExplainSelectionUnavailable(); return; }
                bool ran = ExecuteMediaMenuActionWithResultAsync is { } withResult
                    ? await withResult(id, row.Entry, Current)
                    : await RunCountedAsync(() => ExecuteMediaActionAsync(id, row.Entry, Current));
                if (ran) applied++; else failed++;
            }
            if (!_lifetime.IsCancellationRequested && failed > 0)
                ShowSelectionNote(Texts.T("media.label.batch.partial", applied.ToString("N0", Texts.Culture),
                    targets.Length.ToString("N0", Texts.Culture), failed.ToString("N0", Texts.Culture)));
            else if (!_lifetime.IsCancellationRequested && applied > 0)
                ShowSelectionNote(FormatBatchLabelStatus(id, applied));
        }
        finally
        {
            _selectionBusy = false;
            if (!_lifetime.IsCancellationRequested) UpdateSelectionBar();
        }
    }

    private static async Task<bool> RunCountedAsync(Func<Task> action) { await action(); return true; }

    internal static string FormatBatchLabelStatus(string id, int count) =>
        id == "media.label.clear"
            ? Texts.Count("media.label.batch.cleared", count, count.ToString("N0", Texts.Culture))
            : Texts.Count("media.label.batch.applied", count, CommandCatalog.Label(id), count.ToString("N0", Texts.Culture));

    /// <summary>
    /// R on the Media page (audit 16.11.2026, "Rate and tag sometimes does not open on R"): the combined popover for the tile the key came from, or for the
    /// selection. A tile that has the keyboard focus without being selected (Ctrl+arrow, the return from the gallery focuses a tile and selects none)
    /// becomes the selection, as Enter makes it; before, R did nothing there. Several selected tiles are rated and tagged together. Without a tile, with a
    /// file that is not saved or while the index is being built the note under the selection bar says why, never silence.
    /// </summary>
    internal async Task RateAndTagByKeyAsync(Control? source)
    {
        if (_lifetime.IsCancellationRequested) return;
        if (IndexActionsBlocked) { ShowSelectionNote(Texts.T("media.selection.reason.building")); return; }
        if (_selectionBusy) return; // the selection's own popover or dialog is open and has the keyboard
        if (source?.GetSelfAndVisualAncestors().OfType<ListBoxItem>()
                .FirstOrDefault(item => ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(item), _grid)) is { DataContext: MediaLibraryTileRow focused }
            && !_grid.Selection.SelectedItems.Contains(focused))
            _grid.SelectedItem = focused;
        if (_grid.Selection.Count > 1) { await TagSelectionAsync(initialFocus: QuickTagInitialFocus.TagInput); return; }
        if (SelectedRow is not { } row) { ShowSelectionNote(MediaMenuReasons.Unavailable); return; }
        if (row.Entry.Presence != MediaLibraryPresence.Present) { ShowSelectionNote(MediaMenuReasons.NotSaved); return; }
        if (_panelShown && _panel is { CanExposeStageSections: true } panel && PanelOccurrenceIsCurrent(row) && !row.Tile.IsGroup)
        {
            await panel.EditTagsFromShortcutAsync();
            return;
        }
        bool Current() => !_lifetime.IsCancellationRequested && !IndexActionsBlocked && IsEffectivelyVisible;
        await OpenRateAndTagAsync(row.Entry, row, _grid.ContainerFromItem(row) ?? _grid, Current, initialFocus: QuickTagInitialFocus.TagInput);
    }

    // Route only the page's media commands before ListBox typeahead. Panel video/favourite
    // keys keep their existing tunnel route; native navigation and activation stay untouched.
    private static bool IsPageMediaShortcut(KeyEventArgs e) =>
        e.Key is not (Key.Enter or Key.Space or Key.Tab or Key.Escape)
        && (MediaShortcutCommands.Any(id => CommandBindings.Matches(e, id))
            || CommandBindings.Matches(e, "media.tags.edit")
            || CommandBindings.Matches(e, "gallery.show-in-thread")
            || CommandBindings.Matches(e, "rules.edit-scope")
            || CommandBindings.Matches(e, "media.queue.add")
            || CommandBindings.Matches(e, "tagging.remove")
            || CommandBindings.Matches(e, CommandCatalog.MoveMediaToTrash));

    private void OnGridPageShortcut(object? sender, KeyEventArgs e)
    {
        if (e.Handled || DismissStampOnEscape(e) || RouteMediaStampKey(e)) return;
        if (IsPageMediaShortcut(e)) OnMediaGridCommandKey(sender, e);
    }

    // Toolbar/sidebar focus uses the selection, not the panel's displayed medium.
    private void OnPageRateAndTagKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _lifetime.IsCancellationRequested || ShortcutService.IsCapturing || e.Source is not Visual source) return;
        if (_panelShown && _panel?.RouteInfoKey(e) == true) return;
        if (CommandRouter.IsNativeInput(e.Source, e.Key) || !IsPageMediaShortcut(e)) return;
        Visual[] ancestors = source.GetSelfAndVisualAncestors().ToArray();
        if (!ancestors.Contains(this) || ancestors.Any(visual => ReferenceEquals(visual, _grid)
            || _panel != null && ReferenceEquals(visual, _panel))) return;
        // The tag list owns Delete/Back (remove the selected filter term). Do not
        // consume them as the page's tagging.remove shortcut on the tunnel down.
        if (e.Key is Key.Delete or Key.Back && ancestors.Contains(_tagSidebar.List)) return;
        OnMediaGridCommandKey(sender, e);
    }

    /// <summary>The grid's place for the keyboard after a popover closed without its tile (rebuilt, scrolled away): the selected tile, else the grid.</summary>
    internal bool FocusGridNow(NavigationMethod method = NavigationMethod.Unspecified)
    {
        if (_lifetime.IsCancellationRequested || !_grid.IsEffectivelyVisible) return false;
        if (SelectedRow is { } row && _grid.ContainerFromItem(row) is Control tile && tile.Focus(method)) return true;
        if (_grid.ContainerFromIndex(0) is Control first && first.Focus(method)) return true;
        if (_emptyState.IsVisible)
        {
            if (EmptyPrimaryAction?.Focus(method) == true) return true;
            if (_nameFilter.IsEffectivelyVisible && _nameFilter.Focus(method)) return true;
        }
        return _grid.Focus(method);
    }

    internal void InitializeSharedMediaMenus()
    {
        if (_sharedMediaMenusInitialized) return;
        _sharedMediaMenusInitialized = true;
        InitializeOriginalDrag();
        InitializeWorkspaceDrag();
        _grid.AddHandler(PointerPressedEvent, OnSharedPointerPressed, RoutingStrategies.Tunnel);
        _grid.AddHandler(PointerReleasedEvent, OnSharedPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        _grid.AddHandler(ContextRequestedEvent, OnSharedContextRequested, RoutingStrategies.Bubble);
        _grid.AddHandler(KeyDownEvent, OnSharedContextKeyDown, RoutingStrategies.Tunnel);
        _grid.PropertyChanged += (_, e) =>
        {
            if (e.Property == ItemsControl.ItemsSourceProperty) InvalidateSharedMediaMenu();
        };
        DetachedFromVisualTree += (_, _) => InvalidateSharedMediaMenu();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) InvalidateSharedMediaMenu();
        };
    }

    internal void InvalidateSharedMediaMenu()
    {
        ++_mediaMenuRevision;
        CancelOriginalDrag();
        ++_mediaMenuSerial;
        _sharedPointerContext.Reset();
        _mediaMenuPresenter.Invalidate();
    }

    private static bool IsNativeContextSource(object? source) => MediaMenuPresenter.IsNativeTextSource(source);

    private static MediaLibraryTileRow? RowAt(object? source) => source is Visual visual
        ? visual.GetSelfAndVisualAncestors().OfType<Control>().Select(control => control.DataContext)
            .OfType<MediaLibraryTileRow>().FirstOrDefault()
        : null;

    private static Control? RowOrigin(object? source, MediaLibraryTileRow row)
    {
        if (source is not Visual visual) return null;
        Control[] controls = visual.GetSelfAndVisualAncestors().OfType<Control>().ToArray();
        return controls.FirstOrDefault(control => control is ListBoxItem && ReferenceEquals(control.DataContext, row))
            ?? controls.FirstOrDefault(control => control is MediaLibraryTileView && ReferenceEquals(control.DataContext, row))
            ?? controls.FirstOrDefault(control => ReferenceEquals(control.DataContext, row));
    }

    private static bool IsContextKey(KeyEventArgs e) => MediaMenuPresenter.IsContextKey(e);

    private Control ResolveMenuOrigin(object? source, MediaLibraryTileRow? row)
    {
        if (row != null && RowAt(source) is not null)
            return RowOrigin(source, row) ?? _grid;
        // A request raised by the ListBox itself has no pointer position by
        // definition. Its exact owner is still the ListBox, not the selected
        // row's recycled container.
        return source as ListBox ?? _grid;
    }

    // The press opens the menu and arms the gate; the ContextRequested that Avalonia 12 raises with the RELEASE of that click is consumed once.
    // The gate ends after the release (OnSharedPointerReleased), never on a tick posted by the press: a click lasts far longer than a Background
    // tick, and a gate dropped that early let the release open the menu a second time, re-resolved for whatever was under the pointer then.
    private void OnSharedPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _sharedPointerContext.BeginPress(); // each press starts its own gesture
        if (e.Handled || _lifetime.IsCancellationRequested || !IsEffectivelyVisible
            || IsNativeContextSource(e.Source) || IsTileTagChip(e.Source)
            || !ContextClick.IsPress(e, _grid)) return;
        MediaLibraryTileRow? row = TargetForMenu(RowAt(e.Source));
        Control origin = ResolveMenuOrigin(e.Source, row);
        if (row is not null)
        {
            if (!_grid.Selection.IsSelected(row.Index)) _grid.SelectedItem = row;
            (_grid.ContainerFromItem(row) as Control ?? origin).Focus(NavigationMethod.Pointer);
        }
        // MP5: a right click on empty grid space (no tile under the pointer) opens the layout menu, also while a tile is selected.
        OpenSharedMediaMenu(row, origin);
        _sharedPointerContext.MenuOpenedByPress(ContextClick.Button(e, _grid));
        e.Handled = true;
    }

    // The release of that right click: the request Avalonia sends with it comes through the handlers after this one, so the gate ends on the next tick.
    private void OnSharedPointerReleased(object? sender, PointerReleasedEventArgs e) => _sharedPointerContext.Released(e.InitialPressMouseButton);

    private void OnSharedContextKeyDown(object? sender, KeyEventArgs e)
    {
        _sharedPointerContext.Reset(); // a key ends a pointer gesture whose release never came (a menu popup took it)
        if (!IsContextKey(e) || IsTileTagChip(e.Source)) return; // a tag chip has its own menu (the chip's host opens it)
        MediaLibraryTileRow? row = TargetForMenu(RowAt(e.Source)) ?? SelectedRow;
        Control origin = ResolveMenuOrigin(e.Source, row);
        if (row is not null)
        {
            if (!_grid.Selection.SelectedItems.Contains(row)) _grid.SelectedItem = row;
            (_grid.ContainerFromItem(row) as Control ?? origin).Focus();
        }
        OpenSharedMediaMenu(row, origin, keyboard: true);
        ContextClick.ConsumeOpeningKeyRelease(_mediaMenuPresenter.Menu, e.Key, _grid);
        e.Handled = true;
    }

    private void OnSharedContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Handled || IsNativeContextSource(e.Source)) return;
        if (_sharedPointerContext.TryConsume())
        {
            e.Handled = true;
            return;
        }
        MediaLibraryTileRow? row = TargetForMenu(RowAt(e.Source));
        bool keyboard = !e.TryGetPosition(_grid, out _);
        if (keyboard) row ??= SelectedRow;
        Control origin = ResolveMenuOrigin(e.Source, row);
        if (row is not null)
        {
            if (!_grid.Selection.SelectedItems.Contains(row)) _grid.SelectedItem = row;
            (_grid.ContainerFromItem(row) as Control ?? origin).Focus(keyboard ? NavigationMethod.Tab : NavigationMethod.Pointer);
        }
        OpenSharedMediaMenu(row, origin, keyboard: keyboard);
        e.Handled = true;
    }

    // MD-01/PT-01 (17.11.2026), as Archive and Downloads do: a tile outside the selection becomes the selection before its menu opens, so every entry
    // acts on the clicked tile; a tile inside a multi-selection keeps the selection and the menu acts on all of it.
    private MediaLibraryTileRow? TargetForMenu(MediaLibraryTileRow? row)
    {
        if (row == null || row.Index < 0 || row.Index >= _tiles.Count || _grid.Selection.IsSelected(row.Index)) return row;
        // Replace the target in one selection-model operation. Clearing first publishes an empty selection,
        // which lets the preview/grid rebuild between the right-click target resolution and menu composition.
        _grid.SelectedItem = row;
        return row;
    }

    private void OpenSharedMediaMenu(MediaLibraryTileRow? row, Control origin, ReaderInlineVideoSlot? playback = null, bool keyboard = false,
        Control? stageMenuAnchor = null)
    {
        if (_lifetime.IsCancellationRequested || !IsEffectivelyVisible) return;
        long revision = _mediaMenuRevision;
        long serial = ++_mediaMenuSerial;
        long selection = _selectionStamp;
        object? rows = _grid.ItemsSource;
        object? originData = origin.DataContext;
        ReaderMediaSidebar? menuSidebar = ReferenceEquals(origin, _panel?.Frame) ? _panel : null;
        bool panel = menuSidebar != null;
        MediaLibraryEntry? panelEntry = panel && row != null ? PanelEntry(row) : null;
        bool Current() => !_lifetime.IsCancellationRequested && !IndexActionsBlocked && IsEffectivelyVisible
            && revision == _mediaMenuRevision && serial == _mediaMenuSerial
            && (panel ? _panelShown && !_panelObscured && menuSidebar is { IsLocalPictureExposed: true, IsShowingStalePicture: false }
                && _panelRow != null && SamePanelTagTarget(panelEntry, PanelEntry(_panelRow))
                : selection == _selectionStamp && ReferenceEquals(rows, _grid.ItemsSource))
            && origin.IsAttachedToVisualTree() && origin.IsEffectivelyVisible
            && ReferenceEquals(originData, origin.DataContext);

        if (row == null)
        {
            MediaMenuSession blank = new(MediaMenuSurface.MediaPage, null, Current);
            Task RunBlank(Func<Task> action) => RunMenuActionAsync(action, blank);
            // MP5: empty grid space offers the layout entries (the same as the toolbar's Layout menu) below the two actions on the whole grid.
            List<Control> blankItems = new();
            if (IndexActionsBlocked) { blankItems.Add(MediaMenuBuilder.Note(Texts.T("media.selection.reason.building"))); blankItems.Add(new Separator()); }
            blankItems.AddRange(new Control[]
            {
                MediaMenuBuilder.ContextItem(blank, "media.exportAll", ExportAllAsync, () => _exportAll.IsEnabled, RunBlank, icon: MenuIcon("export.open-all-results-html-dialog")),
                MediaMenuBuilder.ContextItem(blank, "media.queue.all", AddAllShownToQueueAsync, () => AddToTagQueue != null && _tiles.Count > 0 && MatchProjectionReady, RunBlank,
                    MediaMenuReasons.Unavailable, MenuIcon("media.queue.all")),
                new Separator()
            });
            AddMd5BatchItems(blankItems, blank, [], RunBlank);
            blankItems.AddRange(LayoutMenuItems());
            blankItems.AddRange(QueueGroupMenu(blank, _shown, RunBlank));
            ContextMenu blankMenu = new() { ItemsSource = blankItems };
            if (keyboard) blankMenu.Placement = PlacementMode.BottomEdgeAlignedLeft;
            blank.Invalidated += () => blankMenu.Close();
            _mediaMenuPresenter.Show(blankMenu, blank, origin, attachToOrigin: true, fallbackFocus: () => FocusGrid(Current));
            return;
        }
        MediaLibraryEntry entry = panelEntry ?? row.Entry;
        MediaLibraryTile tile = row.Tile;
        // The page replaces its lists, never changes them in place: no copy, and the saved positions were found once per presentation.
        (IReadOnlyList<MediaLibraryEntry> galleryWindow, int galleryStart) = panel && row.Index < 0
            ? ([entry], 0) : MediaLibraryView.GalleryWindow(_shown, PresentPositions, row.Index);
        if (galleryStart >= 0 && panelEntry != null && galleryWindow[galleryStart] != panelEntry)
        {
            MediaLibraryEntry[] versions = galleryWindow.ToArray();
            versions[galleryStart] = panelEntry;
            galleryWindow = versions;
        }
        bool alternateVersion = panel && PanelShowsAlternateVersion(row);
        MediaLibraryEntryState? state = alternateVersion ? null : row.State;
        int selectedCount = _grid.Selection.Count;
        // A selected tile keeps the selection frozen at opening. Its menu offers operations on that selection.
        bool several = !panel && selectedCount > 1 && _grid.Selection.IsSelected(row.Index);
        BooruPostKey? provider = entry.BooruIdentity;
        BooruPostClaim? providerClaim = !several && provider is { } identity ? ProviderClaim(identity) : null;
        bool hostActions = ExecuteMediaMenuActionAsync != null;
        bool checkArchivePost = !several && entry.PostId != null && PostMenuText.HasKnownAnchor(entry.Thread);
        Uri? archivePost = null;
        string? archivePostReason = Texts.T("reader.sidebar.loading");
        IReadOnlyList<MediaLibraryTile>? queueTiles = several ? SelectedTiles : null;
        string?[] fileNames = queueTiles == null ? [MediaFileActions.FileName(entry.Name)]
            : queueTiles.Select(selected => MediaFileActions.FileName(selected.Entry.Name)).ToArray();
        MediaLibraryTileRow[] favoriteRows = several ? _grid.Selection.SelectedItems.OfType<MediaLibraryTileRow>().ToArray() : [row];
        bool?[] favoriteStates = favoriteRows.Select(selected => FavoriteKeyState(selected, PendingFavorite)).ToArray();
        MediaMenuFacts facts = new(MediaMenuSurface.MediaPage, MediaMenuTarget.Of(entry))
        {
            Present = entry.Presence == MediaLibraryPresence.Present,
            GalleryWired = galleryStart >= 0 && (OpenGalleryForMenuAsync != null || OpenGallery != null || hostActions),
            SeveralSelected = several,
            // Several: "Remove from favorites" when every writable selected tile is a favourite, else "Add" (the F key's rule, FavoriteKeys).
            Favorite = several
                ? !favoriteStates.Any(known => known != null) ? MediaMenuFavorite.Unknown
                    : favoriteStates.All(known => known != false) ? MediaMenuFavorite.On : MediaMenuFavorite.Off
                : state?.Favorite switch
                {
                    MediaLibraryFlag.Yes => MediaMenuFavorite.On,
                    MediaLibraryFlag.No => MediaMenuFavorite.Off,
                    _ => MediaMenuFavorite.Unknown
                },
            FavoriteWired = hostActions && !alternateVersion,
            RatingWired = hostActions && !alternateVersion,
            RatingKnown = state?.RatingKnown == true,
            TagsWired = !alternateVersion && (TagServices != null || EditTagsForMenuAsync != null || TagPopoverAsync != null || hostActions),
            TagsBlocked = TagsBlockedReason(entry, state),
            TagsBlockedExplained = true,
            QueueWired = AddToTagQueue != null,
            QueueBlocked = TagQueueActions.BlockedReason(entry),
            ExportWired = hostActions,
            FolderWired = hostActions,
            CopyPathWired = hostActions,
            CopyFileWired = hostActions,
            HasFileNames = fileNames.All(name => !string.IsNullOrWhiteSpace(name)),
            OpenExternalWired = hostActions,
            OpenExternalBlocked = entry.Directory == null ? MediaMenuReasons.NotSaved : null,
            DetailsWired = hostActions,
            Posts = entry.PostId != null ? MediaMenuPostScope.Single : MediaMenuPostScope.None,
            ShowInThreadWired = ShowInThread != null,
            ProviderMedia = checkArchivePost || entry.BooruPostId != null,
            ProviderPostKnown = checkArchivePost || provider is { } providerPost && providerClaim is not null
                && BooruMediaIdentity.PostUrl(providerPost, providerClaim.PostUrl) != null
        };
        MediaMenuModel model = MediaMenuComposition.Compose(facts);
        if (several)
            model = model with
            {
                Items = model.Items.Where(item => item.Action is MediaMenuAction.Favorite
                    or MediaMenuAction.RateAndTag or MediaMenuAction.Queue or MediaMenuAction.Export or MediaMenuAction.CopyFileName)
                    .Select(item => item.Action == MediaMenuAction.Export ? item with { Label = Texts.T("selection.export") } : item)
                    .ToArray()
            };
        MediaMenuSession session = new(MediaMenuSurface.MediaPage, model.Target, Current);
        Task Run(Func<Task> action) => RunMenuActionAsync(action, session);
        Dictionary<MediaMenuAction, Func<Task>> handlers = new()
        {
            [MediaMenuAction.Open] = () => OpenMediaMenuAsync(entry, galleryWindow, galleryStart, Current),
            [MediaMenuAction.Favorite] = several
                ? () => Current() ? FavoriteKeyTask = OpenActions.StartObserved(() => WriteFavoriteKeyAsync(FavoriteKeyAction.Toggle, favoriteRows), "media.favorite-key") : Task.CompletedTask
                // The label shows the saved state; a pending write may already hold the opposite target. Run exactly what the label says.
                : () => FavoriteMenuTarget(facts.Favorite) is bool target ? SetTileFavoriteAsync(entry, target, Current)
                    : ExecuteMediaActionAsync("favorites.toggle", entry, Current),
            [MediaMenuAction.RateAndTag] = menuSidebar != null ? menuSidebar.EditTagsAsync
                : () => OpenRateAndTagAsync(entry, row, origin, Current, initialFocus: QuickTagInitialFocus.TagInput),
            // One tile: that tile. Several selected: the selection frozen now, like the selection actions below.
            [MediaMenuAction.Queue] = queueTiles is { Count: > 1 } ? () => AddTilesToQueueAsync(queueTiles) : () => AddEntryToQueueAsync(entry),
            [MediaMenuAction.Export] = several ? () => Current() ? ExportSelectionAsync() : Task.CompletedTask
                : () => ExecuteMediaActionAsync("media.export-original", entry, Current),
            [MediaMenuAction.ShowInFolder] = () => ExecuteMediaActionAsync("media.show-in-folder", entry, Current),
            [MediaMenuAction.CopyFile] = () => ExecuteMediaActionAsync("media.copy-file", entry, Current),
            [MediaMenuAction.CopyPath] = () => ExecuteMediaActionAsync("media.copy-path", entry, Current),
            [MediaMenuAction.CopyFileName] = () => MenuClipboard.CopyAsync(origin, string.Join(Environment.NewLine, fileNames), ShowSelectionNote),
            [MediaMenuAction.OpenExternal] = () => ExecuteMediaActionAsync("media.open-external", entry, Current),
            [MediaMenuAction.Details] = () => ExecuteMediaActionAsync("media.details", entry, Current),
            [MediaMenuAction.ShowInThread] = () => ShowInThread == null || entry.PostId == null ? Task.CompletedTask : ShowInThread(entry),
            [MediaMenuAction.OpenProviderPost] = () => OpenProviderPostAsync(entry, archivePost),
            [MediaMenuAction.CopyProviderPost] = () => CopyProviderPostAsync(entry, archivePost)
        };
        List<Control> context = new();
        if (menuSidebar?.ExpandedTagsMenuItem(session, Run) is { } tags) context.Add(tags);
        if (several) context.Add(MediaMenuBuilder.Note(MediaLibraryCatalog.SelectionCount(selectedCount)));
        if (!several && !entry.IsCatalogMedium && entry.Thread.Thread != null) context.Add(MediaMenuBuilder.ContextItem(session, "media.filter.onlyThread", () => { FilterToThread(entry); return Task.CompletedTask; },
            () => !several, Run, MediaMenuReasons.SeveralSelected, MenuIcon("tags.filter-only")));
        if (!several && tile.IsGroup) context.Add(MediaMenuBuilder.ContextItem(session, "media.occurrences", () => { ShowOccurrences(tile); return Task.CompletedTask; },
            () => tile.IsGroup, Run, MediaMenuReasons.Unavailable, "list"));
        (bool similarAvailable, string? similarReason) = PhotoSimilarityMenu.Evaluate(entry, several, FindSimilarPhotosRequested != null);
        if (!several) context.Add(MediaMenuBuilder.ContextCommandItem(session, PhotoSimilarityMenu.CommandId,
            () =>
            {
                var method = keyboard ? NavigationMethod.Tab : NavigationMethod.Pointer;
                FindSimilarPhotosRequested?.Invoke(entry, CaptureFindSimilarTileFocus(row, method));
                return Task.CompletedTask;
            },
            () => similarAvailable && FindSimilarPhotosRequested != null, Run, similarReason,
            CommandCatalog.Label(PhotoSimilarityMenu.CommandId)));
        if (!several && EditThreadRules != null && HasThreadRules(entry)) context.Add(MediaMenuBuilder.ContextCommandItem(session, "rules.edit-scope", () => { EditThreadRules?.Invoke(entry); return Task.CompletedTask; },
            () => EditThreadRules != null && HasThreadRules(entry), Run, Texts.T("media.rulesThreadUnavailable"), Texts.T("rules.thisThread")));
        IReadOnlyList<MediaLibraryEntry> queueEntries = queueTiles is { Count: > 1 }
            ? queueTiles.Select(tileEntry => tileEntry.Entry).ToArray() : new[] { entry };
        if (several)
        {
            context.Add(MediaMenuBuilder.ContextItem(session, "media.selection.gallery", OpenSelectionGalleryAsync,
                () => _selGallery.IsEnabled, Run, ToolTip.GetTip(_selGallery) as string, MenuIcon("gallery.open")));
            if (queueTiles is { Count: 2 } && ResolveComparisonAsync != null)
                context.Add(MediaMenuBuilder.ContextItem(session, CompareAction, () => OpenSelectionComparisonAsync(origin),
                    () => _selCompare.IsEnabled, Run, ToolTip.GetTip(_selCompare) as string, CompareIcon));
            AddMd5BatchItems(context, session, queueEntries, Run, includeAll: false);
        }
        context.AddRange(QueueGroupMenu(session, queueEntries, Run));
        AddOwnedMediaMenuItems(context, session, entry, several, Run);
        AddMediaTrashMenuItem(context, session, entry, queueTiles, Run);
        // The media panel's menu of a video starts with the playback group (play / pause, mute, repeat), as the reader's menu of a video does.
        // While the index is being built every action of the menu refuses (the guard above), like the selection bar's: the menu says why, on top.
        List<Control>? leading;
        if (menuSidebar?.StageBar is { } stageBar)
        {
            leading = stageBar.OverflowItems(() => session.IsCurrent);
            ReaderPlaybackMenu.AddStageVideoMenu(leading, playback, SidebarVideoSettings, () => session.IsCurrent);
        }
        else leading = ReaderPlaybackMenu.MenuItems(playback, session, Run);
        if (IndexActionsBlocked) (leading ??= new()).Insert(0, MediaMenuBuilder.Note(Texts.T("media.selection.reason.building")));
        bool checkExternal = hostActions && !several && entry.Presence == MediaLibraryPresence.Present && entry.Directory != null;
        string? externalReason = Texts.T("reader.sidebar.loading");
        string? fileReason = null;
        MediaSourceMenuData source = provider is { } providerKey
            ? MediaSourceMenuData.ForProvider(providerKey, providerClaim)
            : new(null, state?.MediaTags);
        ContextMenu menu = MediaMenuBuilder.Build(session, model, handlers, Run, context, ShowSelectionNote, leading,
            checkExternal ? () => externalReason : null,
            sourceItems: several ? null : MediaSourceMenu.Build(source, () => session.IsCurrent, origin, ShowSelectionNote,
                readOriginal: provider is null && entry.FolderItemId == null ? token => ReadMediaSearchUrlAsync(entry, token) : null,
                readMd5: entry.FolderItemId is null ? token => ReadMediaMenuMd5Async(entry, token) : null), keyboard: keyboard && panel,
            postSourceReason: checkArchivePost ? () => archivePostReason : null,
            localFileReason: checkExternal ? () => fileReason : null, variant: several ? MediaMenuVariant.MediaSelection : panel ? MediaMenuVariant.Stage : MediaMenuVariant.Standard);
        if (stageMenuAnchor != null) menu.Placement = PlacementMode.TopEdgeAlignedRight;
        else if (keyboard) menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
        if (checkExternal) MediaSurfaceMenu.RunWhileOpen(menu, CheckExternalAsync, "media.menu.open-external");
        if (checkArchivePost) MediaSurfaceMenu.RunWhileOpen(menu, CheckArchivePostAsync, "media.menu.post-source");
        _mediaMenuPresenter.Show(menu, session, stageMenuAnchor ?? origin, attachToOrigin: true, fallbackFocus: () => FocusGrid(Current));

        async Task CheckArchivePostAsync(CancellationToken token)
        {
            try
            {
                archivePost = await ReadCurrentArchivePostSourceAsync(entry, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
                or ObjectDisposedException or Microsoft.Data.Sqlite.SqliteException) { }
            archivePostReason = archivePost == null ? MediaMenuReasons.ProviderPost : null;
            if (!token.IsCancellationRequested && Current() && menu.IsOpen)
                foreach (MenuItem item in MediaMenuBuilder.MenuItems(menu).Where(item => item.Tag is "booru.media.openPost" or "booru.media.copyPost"))
                    CommandBindings.Refresh(item);
        }

        async Task CheckExternalAsync(CancellationToken token)
        {
            try
            {
                string? path = entry.FolderItemId != null && entry.Sha256 == null
                    ? await Task.Run(() => UnhashedFolderFilePath(entry), token)
                    : (await ResolvePanelEntryAsync(entry, token))?.Asset.Path;
                externalReason = await Task.Run(() => MediaFileActions.DefaultProgramBlockedReason(path), token);
                fileReason = externalReason == MediaMenuReasons.NotSaved ? externalReason : null;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
                or ObjectDisposedException or Microsoft.Data.Sqlite.SqliteException)
            { externalReason = fileReason = MediaMenuReasons.NotSaved; }
            if (!token.IsCancellationRequested && Current() && menu.IsOpen)
                foreach (MenuItem item in MediaMenuBuilder.MenuItems(menu))
                    if (Equals(item.Tag, "media.open-external") || fileReason != null
                        && model.Items.Any(entry => entry.Group < 3 && Equals(entry.Id, item.Tag)))
                        CommandBindings.Refresh(item);
        }
    }

    private string? UnhashedFolderFilePath(MediaLibraryEntry entry)
    {
        FolderSourceCatalogSnapshot? catalog = ReadFolderSources?.Invoke();
        if (catalog == null || entry.Directory == null
            || !FolderSourceIdentity.TryParseVirtualDirectory(catalog.VirtualRoot, entry.Directory, out Guid rootId, out Guid itemId)
            || !FolderSourceIdentity.TryParseId(entry.FolderItemId, out Guid indexedId) || itemId != indexedId
            || catalog.Item(itemId) is not { State: not FolderSourceItemState.Missing } item || item.RootId != rootId
            || catalog.Root(rootId) is not { } root) return null;
        return FolderSourceIdentity.AbsolutePath(root.Path, item.RelativePath);
    }

    private IReadOnlyList<Control> QueueGroupMenu(MediaMenuSession session, IReadOnlyList<MediaLibraryEntry> entries, Func<Func<Task>, Task> run)
    {
        if (AddToTagQueueInGroup == null || ReadTagQueue is not { } read || entries.Count == 0) return [];
        TagQueueSnapshot? queue;
        try { queue = read(); }
        catch (Exception error) when (error is InvalidDataException or IOException or ObjectDisposedException) { return []; }
        if (queue is not { Groups.Count: > 0 }) return [];
        List<MenuItem> choices = new();
        foreach (TagQueueGroup group in queue.Groups.OrderBy(item => item.Order))
        {
            string groupId = group.Id;
            choices.Add(MediaMenuBuilder.ContextItem(session, "media.queue.group:" + groupId, group.Name,
                () => AddEntriesToQueueInGroupAsync(entries, groupId),
                () => AddToTagQueueInGroup != null && !_selectionBusy,
                run, MediaMenuReasons.Unavailable, MenuIcon("media.queue.add")));
        }
        return MediaMenuBuilder.Choices("media.queue.group", Texts.T("media.queue.group"), choices, MenuIcon("media.queue.add"));
    }

    // The page's own menu entries take the icon of the command that does the same elsewhere (the menu's icon column stays filled).
    private static string MenuIcon(string commandId) => CommandCatalog.Get(commandId).Icon;

    private readonly MediaMenuPresenter _mediaMenuPresenter = new();

    private Task OpenMediaMenuAsync(MediaLibraryEntry entry, IReadOnlyList<MediaLibraryEntry> galleryWindow,
        int galleryStart, Func<bool> current)
    {
        _ = PausePanelVideo();
        if (OpenGalleryForMenuAsync is { } open) return open(galleryWindow, galleryStart, current);
        return ExecuteMediaMenuActionAsync != null
            ? ExecuteMediaMenuActionAsync("media.open", entry, current)
            : OpenGallery?.Invoke(galleryWindow, galleryStart) ?? Task.CompletedTask;
    }

    private async Task ExecuteMediaActionAsync(string id, MediaLibraryEntry entry, Func<bool> current)
    {
        if (ExecuteMediaMenuActionAsync != null) await ExecuteMediaMenuActionAsync(id, entry, current);
        else if (id == "media.tags.edit" && EditTags != null) await EditTags(entry);
    }

    private async Task RunMenuActionAsync(Func<Task> action, MediaMenuSession session)
    {
        if (!session.IsCurrent) return;
        try { await action(); }
        catch (OperationCanceledException) when (!session.IsCurrent || _lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        { if (session.IsCurrent) ShowSelectionNote(error.Message); }
    }

    private Action CaptureFindSimilarTileFocus(MediaLibraryTileRow row, NavigationMethod method)
    {
        var key = MediaLibraryTileKey.Of(row.Tile);
        int visit = _workspaceFocusVisit;
        bool wasSelected = _grid.Selection.IsSelected(row.Index);
        return () =>
        {
            if (_lifetime.IsCancellationRequested || _panelObscured || !_grid.IsEffectivelyVisible
                || visit != _workspaceFocusVisit || _mediaMenuPresenter.Menu?.IsOpen == true
                || RowOfTile(key, row.Index) is not { } target || wasSelected && !_grid.Selection.IsSelected(target.Index)) return;
            if (_grid.ContainerFromItem(target) is Control { IsEffectivelyVisible: true } tile)
                tile.Focus(method);
        };
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Localize);

    private void Localize()
    {
        using var localizePhase = PerformanceDiagnostics.Measure("media.page.localize");
        if (_more.Flyout?.IsOpen == true)
        {
            bool menuFocused = HeaderFocusedAction() != null;
            _more.Flyout.Hide();
            if (menuFocused) _more.Focus(WorkspaceFocusInput.Current);
        }
        CloseSelectionMenu();
        bool workViewWasRegistered = _workViewRegistered;
        _workViewRegistered = false;
        try
        {
            _localizing = true;
            try
            {
                LocalizeSortControls();
                UpdateAlbumScope();
            }
            finally { _localizing = false; }
            string pageName = Texts.T("nav.media");
            _mediaTitleBar.PageName = pageName;
            _mediaAccessibleHeading.Text = pageName;
            AutomationProperties.SetName(_mediaAccessibleHeading, pageName);
            AutomationProperties.SetName(this, pageName);
            LocalizeManagedImages();
            // The tools of the row beside the order are icons (M1); the name is the tooltip and the accessible name.
            IconButtons.Apply(_shuffle, "shuffle", Texts.T("media.shuffle"));
            _missing.Content = Texts.T("media.showMissing");
            IconButtons.Apply(_refresh, "refresh-cw", Texts.T("media.refresh"));
            LocalizeFocus();
            LocalizeBooruMode();
            LocalizeLayout();
            SyncPanelToggle();
            LocalizePanel();
            LocalizeQueueTools();
            LocalizeWorkView();
            CommandBindings.ApplyLabeled(_goDownloads, "navigation.downloads", Texts.T("nav.goDownloads"));
            CommandBindings.Apply(_importFiles, "import.open", iconWithLabel: true);
            CommandBindings.Apply(_linkFolder, "media.link-folder", iconWithLabel: true);
            _emptyHelp.Text = Texts.T("media.empty.copyOrLink");
            AutomationProperties.SetName(_grid, Texts.T("media.title"));
            LocalizeFilters();
            LocalizeFilterSurface();
            LocalizeSelection();
            _sizeOverviewTool.Content = Texts.T("media.sizes.title");
            foreach (Control container in _grid.GetRealizedContainers())
                if (container is ContentControl { Presenter.Child: MediaLibraryTileView tile }) tile.RefreshLanguage();
        }
        finally
        {
            _workViewRegistered = workViewWasRegistered;
        }
        if (_grid.ItemsSource != null) Present(keepView: true); else UpdateStatus();
    }

    private readonly IDisposable _pageKeyContext;
    private readonly TileHoverPreview _tileHoverPreview = new();

    internal void ConfigureTileHoverPreview(bool enabled, int delayMilliseconds = Config.TileHoverDelayMillisecondsDefault,
        int maximumEdgePixels = Config.TileHoverMaximumEdgePixelsDefault)
        => _tileHoverPreview.Configure(enabled, delayMilliseconds, maximumEdgePixels);
    internal void DismissTileHoverPreview() => _tileHoverPreview.Clear();

    internal void EndLifetime()
    {
        if (_lifetime.IsCancellationRequested) return;
        EndFilterOpenMeasurement();
        _mediaView.Dispose();
        _tileHoverPreview.Configure(false);
        if (_firstLayoutArmed)
        {
            _firstLayoutArmed = false;
            _grid.LayoutUpdated -= OnFirstGridLayoutUpdated;
        }
        CancelUserDataPreparation();
        _lifetimeSource.Cancel();
        CancelPanelDrag();
        DetachLocalPreviewPrivacy();
        ResetPanelLocalPreview();
        _lifetimeSource.Dispose();
        _pageKeyContext.Dispose();
        InvalidateSharedMediaMenu();
        _filterOptionsWork = null;
        _filterOptions = null;
        _optionsFor = null;
        _filterChipRowMenu?.Dispose();
        EndMediaStamp();
        _nameFilter.CancelPendingQuery();
        _building?.Cancel();
        _presenting?.Cancel();
        EndBooruModeLifetime();
        if (_archiveIndex != null) _archiveIndex.ProgressChanged -= OnArchiveIndexProgressChanged;
        Texts.Changed -= OnLanguageChanged;
        _occurrences?.Close();
        CloseSizeOverview();
        _selectionTag?.CloseForLifetime();
        _selectionTableDialog?.Close();
        _panelFollowTimer?.Stop();
        _panelAnnounceTimer?.Stop();
        _panelArrowDebounce?.Dispose();
        _debouncedArrowPanelPick = null;
        StopPanelThumbnailWait();
        _panelAutoplay?.Stop();
        CancelPanelLoad();
        _ = ReleasePanelVideosForShutdown();
        _panel?.ReleasePicture();
    }
}
