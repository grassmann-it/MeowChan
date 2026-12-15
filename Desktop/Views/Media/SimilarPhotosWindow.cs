using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

internal enum SimilarPhotosViewState
{
    Searching,
    Ready,
    Indexing,
    Disabled,
    SourceUnavailable,
    NoPoster,
    VideoPostersDisabled,
    IndexUnavailable,
    Withdrawn,
    Failed
}

/// <summary>
/// Host-supplied callbacks for <see cref="SimilarPhotosWindow"/>. Keeps all SQLite access, media resolution,
/// content-boundary checks and settings navigation in the session/shell while allowing deterministic UI tests.
/// </summary>
internal sealed record SimilarPhotosServices(
    Func<CancellationToken, Task<PhotoHashSearchResult>> SearchAsync,
    Func<long> ReadContentGeneration,
    Func<Action, IDisposable>? SubscribeContentChanged,
    Func<MediaLibraryEntry, bool>? AllowsEntry,
    Func<MediaLibraryEntry, BooruPreviewTreatment>? PreviewTreatment,
    Func<MediaLibraryEntry, long, CancellationToken, Task<Bitmap?>>? DecodeThumbnailAsync,
    Action<Bitmap>? ReleaseThumbnail,
    Func<MediaLibraryEntry, long, CancellationToken, Task>? OpenEntryAsync,
    Func<MediaLibraryEntry, long, CancellationToken, Task>? ShowInThreadAsync,
    Action? OpenSettings,
    string? SourceName = null,
    bool SourceIsVideo = false,
    Func<SimilarPhotoPresentationPolicy>? CreatePresentationPolicy = null,
    Func<MediaLibraryEntry, long, CancellationToken, Task<PixelSize?>>? ReadDimensionsAsync = null,
    Func<MediaLibraryEntry, long, CancellationToken, Task>? CompareEntryAsync = null,
    int PreviewParallelism = Config.PhotoHashPreviewParallelismDefault,
    Func<Task>? EnableIndexAsync = null,
    Func<bool>? IsIndexEnabled = null,
    Func<long>? ReadIndexRevision = null);

internal sealed record SimilarPhotoPresentationPolicy(Func<MediaLibraryEntry, BooruPreviewTreatment?> ReadTreatment,
    Func<bool>? IsCurrent = null)
{
    internal static bool IsBooru(MediaLibraryEntry entry) =>
        entry.BooruPostId != null || BooruMediaIdentity.IsProviderNamespace(entry.Thread);
}

/// <summary>Pure display helpers for perceptual-hash distance, similarity percentage, index coverage and locations.</summary>
internal static class SimilarPhotoFormatting
{
    internal const int HashBits = 64;

    internal static int SimilarityPercent(int distance)
    {
        int clamped = Math.Clamp(distance, 0, HashBits);
        return Math.Clamp((int)Math.Round((HashBits - clamped) * 100.0 / HashBits), 0, 100);
    }

    internal static string DistanceText(int distance)
    {
        int clamped = Math.Clamp(distance, 0, HashBits);
        return Texts.Count("phash.match.distance", clamped, clamped, SimilarityPercent(clamped));
    }

    internal static string IndexStatusText(PhotoHashSearchStatus status, int indexedCount, int eligibleCount, int skippedCount = 0) => status switch
    {
        PhotoHashSearchStatus.Ready => skippedCount > 0
            ? Texts.T("phash.status.readyWithSkipped", indexedCount, eligibleCount, skippedCount)
            : Texts.T("phash.status.ready", indexedCount, eligibleCount),
        PhotoHashSearchStatus.Indexing => skippedCount > 0
            ? Texts.T("phash.status.indexingWithSkipped", indexedCount, eligibleCount, skippedCount)
            : Texts.T("phash.status.indexing", indexedCount, eligibleCount),
        PhotoHashSearchStatus.Disabled => Texts.T("phash.status.disabled"),
        PhotoHashSearchStatus.SourceUnavailable => Texts.T("phash.status.sourceUnavailable"),
        PhotoHashSearchStatus.NoPoster => Texts.T("phash.status.noPoster"),
        PhotoHashSearchStatus.VideoPostersDisabled => Texts.T("phash.status.videoPostersDisabled"),
        PhotoHashSearchStatus.IndexUnavailable => Texts.T("phash.status.indexUnavailable"),
        _ => Texts.T("phash.status.failed")
    };

    internal static string ResultSummaryText(PhotoHashSearchStatus status, int shownMatches) => status switch
    {
        PhotoHashSearchStatus.Ready => shownMatches > 0
            ? Texts.Count("phash.results.count", shownMatches)
            : Texts.T("phash.results.empty"),
        PhotoHashSearchStatus.Indexing => shownMatches > 0
            ? Texts.Count("phash.results.partial", shownMatches)
            : Texts.T("phash.results.indexingEmpty"),
        PhotoHashSearchStatus.Disabled => Texts.T("phash.results.disabledHint"),
        _ => string.Empty
    };

    internal static string LocationText(MediaLibraryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.FolderItemId != null)
            return Texts.T("folderSource.media.board",
                string.IsNullOrWhiteSpace(entry.ThreadTitle) ? Texts.T("folderSource.media.unknown") : entry.ThreadTitle);
        if (entry.BooruIdentity is { } identity)
            return string.Join(" · ",
                identity.SourceId == BooruMediaIdentity.Source ? Texts.T("booru.media.source") : identity.SourceId,
                identity.InstanceId,
                Texts.T("booru.ui.post.title", identity.PostId));
        if (entry.ImportItemId != null)
            return string.IsNullOrWhiteSpace(entry.ThreadTitle) ? entry.Thread.Board : entry.ThreadTitle;
        string thread = ThreadTitlePresentation.ForEntry(entry);
        return Texts.T("media.filter.boardOfSource", entry.Thread.Board, entry.Thread.Source) + " · " + thread;
    }

    internal static string FileText(MediaLibraryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        bool catalog = entry.IsCatalogMedium;
        return string.Join(" · ", new[]
        {
            entry.Name ?? entry.MediaId ?? entry.AssetId ?? string.Empty,
            catalog ? string.Empty : entry.PostId == null ? Texts.T("media.tile.unassigned") : "#" + entry.PostId,
            entry.Kind == SavedMediaKind.Video ? Texts.T("phash.match.videoPoster") : string.Empty
        }.Where(part => part.Length > 0));
    }

    internal static string MetricsText(MediaLibraryEntry entry, PixelSize? dimensions = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        string? size = entry.Length is > 0 and long bytes ? SizeText.Format(bytes) : null;
        string? pixels = dimensions is { Width: > 0, Height: > 0 } dim ? MediaFactGrid.FormatDimensions(dim.Width, dim.Height) : null;
        return string.Join(" · ", new[] { size, pixels }.Where(part => !string.IsNullOrEmpty(part)));
    }
}

/// <summary>
/// Modeless results window for "Find similar…" shared by the Media library and Gallery.
/// Binds every search, displayed row and thumbnail decode to the active content generation so a Booru rule,
/// blacklist or local rating change cancels pending work and withdraws displayed rows and previews immediately.
/// </summary>
internal sealed class SimilarPhotosWindow : Window, IDisposable
{
    private static readonly TimeSpan SearchQuietPeriod = TimeSpan.FromMilliseconds(120);
    private bool _searchSuspended;
    private long _searchedIndexRevision;
    private readonly DispatcherTimer _indexUpdates = new() { Interval = TimeSpan.FromSeconds(1) };
    private const double ThumbnailSize = 80;
    private const double StageBelowWidth = 640;
    private const double DefaultStageWidth = 310;
    private const double DefaultStageHeight = 190;

    private readonly SimilarPhotosServices _services;
    private readonly object _sync = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly int _previewParallelism;
    private readonly ThumbnailDecodeGate _thumbnailGate;
    private readonly Dictionary<ListBoxItem, SimilarPhotoRowView> _rows = new();
    private readonly ReaderMediaFollowThrottle _stageThrottle = new();
    private readonly Stopwatch _stageClock = Stopwatch.StartNew();
    private readonly DispatcherTimer _stageFollowTimer = new();
    private PresentedMatch? _stageMatch;
#pragma warning disable CA2213 // Dispose clears the stage on the UI thread, including its decode token source.
    private CancellationTokenSource? _stageLoad;
#pragma warning restore CA2213
    private string? _stageStatusKey;
    private bool _stageBelow;
    private double _stageWidth = DefaultStageWidth;
    private double _stageHeight = DefaultStageHeight;
    private (bool Below, double Start, double Size)? _stageDrag;
    private PresentedMatch[] _items = [];
    private PresentationRun? _presentationRun;
    private long _previewRevision;
    private string? _sourceName;
    private CancellationTokenSource? _activeRunCts;
    private IDisposable? _contentChangedSubscription;
    private int _disposed;
    private long _revocationVersion;
    private long _searchRevision;
    private long? _activeGeneration;
    private SimilarPhotosViewState _state = SimilarPhotosViewState.Searching;
    private PhotoHashSearchResult? _lastResult;
    private bool _languageSubscribed;
    private Task _activeSearchTask = Task.CompletedTask;
    private Func<string>? _actionStatusSource;
    private bool _enablingIndex;

    private readonly TextBlock _indexStatus = new()
    {
        Name = "SimilarPhotosIndexStatus",
        Classes = { "workspace-meta", "tnum" },
        TextWrapping = TextWrapping.Wrap
    };
    private readonly ProgressBar _indexProgress = new()
    {
        Name = "SimilarPhotosIndexProgress",
        Height = 4,
        Minimum = 0,
        Maximum = 1,
        Value = 0,
        IsVisible = false
    };
    private readonly TextBlock _summary = new()
    {
        Name = "SimilarPhotosSummary",
        Classes = { "workspace-meta", "tnum" },
        TextWrapping = TextWrapping.Wrap
    };
    private readonly ToggleSwitch _enableIndex = new()
    {
        Name = "SimilarPhotosEnableIndex",
        OnContent = null,
        OffContent = null,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly TextBlock _enableIndexLabel = new()
    {
        VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap
    };
    private readonly Grid _enableIndexRow;
    private readonly Button _settingsButton = new()
    {
        Name = "SimilarPhotosOpenSettings",
        HorizontalAlignment = HorizontalAlignment.Center,
        IsVisible = false
    };
    private readonly WorkspaceEmptyState _emptyPanel;
    // Virtualized: only the rows in view are realized; the list scrolls inside the dialog body (fillBody).
    private readonly ListBox _rowsPanel = new()
    {
        Name = "SimilarPhotosRows",
        ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
        AutoScrollToSelectedItem = false,
        SelectionMode = SelectionMode.Single
    };
    private readonly Grid _listHost = new()
    {
        Name = "SimilarPhotosBody",
        RowDefinitions = new RowDefinitions("*,0,0"),
        ColumnDefinitions = new ColumnDefinitions("*,0,0")
    };
    private readonly Grid _stagePane = new()
    {
        RowDefinitions = new RowDefinitions("*,Auto"),
        IsVisible = false
    };
    // r93: the shared stage bar replaces the caption line: ‹ position › · ⤢ (open the match); file and location are the position's tip.
    private readonly MediaStageBar _stageBar = new("SimilarPhotosStageBar", "SimilarPhotosStage");
    private readonly Button _stageOpen = new() { Name = "SimilarPhotosStageOpen" };
    private readonly ReaderMediaSidebar _stage = new(frameOnly: true)
    {
        Name = "SimilarPhotosStage",
        TitleKey = "phash.stage.title",
        EmptyTitleKey = "phash.stage.title",
        EmptyKey = "phash.stage.chooseMatch",
        Focusable = true,
        UseGalleryCursor = true
    };
    private readonly PanelResizeGrip _stageGrip = new()
    {
        Name = "SimilarPhotosStageGrip",
        AllowShiftDrag = true,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch,
        IsVisible = false
    };
    private readonly BooruPreviewPresentation _stagePreview;
    private readonly Button _refreshButton = new() { Name = "SimilarPhotosRefresh" };
    private readonly Button _closeButton = new() { Name = "SimilarPhotosClose" };
    private readonly TextBlock _actionStatus = new()
    {
        Name = "SimilarPhotosActionStatus",
        Classes = { "workspace-meta" },
        TextWrapping = TextWrapping.Wrap,
        IsVisible = false
    };

    internal SimilarPhotosViewState ViewState => _state;
    internal bool IsOpeningSettings { get; private set; }
    internal long? ActiveContentGeneration => _activeGeneration;
    internal int DisplayedRowCount => _items.Length;
    internal int DecodedPreviewCount => _rows.Values.Count(row => row.HasBitmap);
    internal IReadOnlyList<MediaLibraryEntry> DisplayedEntries => _items.Select(item => item.Match.Entry).ToArray();
    internal Task ActiveSearchTask => _activeSearchTask;
    internal Task ActiveThumbnailTasks => Task.WhenAll(_rows.Values.Select(row => row.DecodeTask).ToArray());
    internal Action<MediaLibraryEntry>? BeforeThumbnailPublicationForTests { get; set; }
    internal int PreviewParallelismForTests => _previewParallelism;
    internal int ThumbnailGateAvailableForTests => _thumbnailGate.Free;

    internal BooruPreviewTreatment? RowPreviewTreatmentForTests(int index) =>
        index >= 0 && index < _items.Length ? _items[index].Treatment : null;

    private sealed record PresentationRun(long Generation, long Revision, long Revocation, CancellationToken Token);
    private sealed record PresentedMatch(PhotoHashMatch Match, BooruPreviewTreatment InitialTreatment, Func<bool>? InitialCheckContent)
    {
        internal BooruPreviewTreatment Treatment { get; set; } = InitialTreatment;
        internal Func<bool>? CheckContent { get; set; } = InitialCheckContent;
    }

    internal SimilarPhotosWindow(SimilarPhotosServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _previewParallelism = Math.Clamp(_services.PreviewParallelism,
            Config.PhotoHashPreviewParallelismMinimum, Config.PhotoHashPreviewParallelismMaximum);
        _thumbnailGate = new(_previewParallelism);
        _sourceName = _services.SourceName;
        Name = "SimilarPhotosWindow";
        AutomationProperties.SetAutomationId(this, Name);
        DialogWindow.Configure(this, DialogSize.L, modal: false);

        AutomationProperties.SetAutomationId(_indexStatus, _indexStatus.Name!);
        AutomationProperties.SetLiveSetting(_indexStatus, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(_indexProgress, _indexProgress.Name!);
        AutomationProperties.SetAutomationId(_summary, _summary.Name!);
        AutomationProperties.SetLiveSetting(_summary, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(_enableIndex, _enableIndex.Name!);
        AutomationProperties.SetLabeledBy(_enableIndex, _enableIndexLabel);
        AutomationProperties.SetAutomationId(_rowsPanel, _rowsPanel.Name!);
        ScrollViewer.SetHorizontalScrollBarVisibility(_rowsPanel, ScrollBarVisibility.Disabled);
        _rowsPanel.ContainerPrepared += (_, e) =>
        {
            if (e.Container is ListBoxItem item && item.DataContext is PresentedMatch match)
                RealizeRow(item, match);
        };
        _rowsPanel.ContainerClearing += (_, e) =>
        {
            if (e.Container is ListBoxItem item && _rows.Remove(item, out var row))
            {
                row.Dispose();
                item.Content = null;
            }
        };
        AutomationProperties.SetAutomationId(_refreshButton, _refreshButton.Name!);
        AutomationProperties.SetAutomationId(_settingsButton, _settingsButton.Name!);
        AutomationProperties.SetAutomationId(_closeButton, _closeButton.Name!);
        AutomationProperties.SetAutomationId(_actionStatus, _actionStatus.Name!);
        AutomationProperties.SetLiveSetting(_actionStatus, AutomationLiveSetting.Polite);

        CommandBindings.EnsureIconBeforeText(_refreshButton, "refresh-cw");
        CommandBindings.EnsureIconBeforeText(_settingsButton, "settings");

        _refreshButton.Click += (_, _) => { if (_refreshButton.IsEnabled) StartSearch(); };
        if (_services.ReadIndexRevision != null)
        {
            _indexUpdates.Tick += (_, _) =>
            {
                if (IsVisible && WindowState != WindowState.Minimized && _activeSearchTask.IsCompleted
                    && _state is SimilarPhotosViewState.Indexing or SimilarPhotosViewState.IndexUnavailable
                    && _services.ReadIndexRevision() != _searchedIndexRevision)
                    _activeSearchTask = OpenActions.StartObserved(() => RunSearchAsync(refresh: true), "phash.search.progress");
            };
            _indexUpdates.Start();
        }
        _settingsButton.Click += (_, _) =>
        {
            if (!IsVisible || !_settingsButton.IsEffectivelyVisible || !_settingsButton.IsEnabled
                || _services.OpenSettings is not { } open) return;
            IsOpeningSettings = true;
            Close();
            open();
        };
        _closeButton.Click += (_, _) => Close();

        _enableIndexRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = WorkspaceMetrics.Space12,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { _enableIndexLabel, _enableIndex },
            IsVisible = false
        };
        Grid.SetColumn(_enableIndex, 1);
        _enableIndex.IsCheckedChanged += (_, _) =>
        {
            if (_enableIndex.IsChecked == true && _enableIndex.IsEffectivelyVisible && _enableIndex.IsEnabled
                && _services.EnableIndexAsync is { } enable)
                OpenActions.Start(() => EnableIndexAsync(enable), "phash.enable");
        };
        StackPanel emptyActions = new()
        {
            Spacing = WorkspaceMetrics.Space8,
            Children = { _enableIndexRow, _settingsButton }
        };
        _emptyPanel = WorkspaceEmptyState.Create("SimilarPhotosEmptyPanel", string.Empty, emptyActions, "SimilarPhotosEmptyMessage");
        _emptyPanel.IsVisible = false;
        AutomationProperties.SetAutomationId(_emptyPanel, _emptyPanel.Name!);
        if (_emptyPanel.Sentence is { } emptySentence)
        {
            AutomationProperties.SetAutomationId(emptySentence, "SimilarPhotosEmptyMessage");
            AutomationProperties.SetLiveSetting(emptySentence, AutomationLiveSetting.Polite);
        }

        StackPanel header = new()
        {
            Spacing = WorkspaceMetrics.Space4,
            Children = { _indexStatus, _indexProgress, _summary }
        };
        int pictureIndex = _stage.FrameArea.Children.IndexOf(_stage.Picture);
        _stage.FrameArea.Children.RemoveAt(pictureIndex);
        _stage.Picture.HorizontalAlignment = HorizontalAlignment.Stretch;
        _stage.Picture.VerticalAlignment = VerticalAlignment.Stretch;
        _stagePreview = new(_stage.Picture,
            () => _stageMatch is { } item && _presentationRun is { } run && CanPublishStage(item, run, run.Token),
            () => _stageMatch is { } item && _presentationRun is { } run
                ? AuthorizeRevealAsync(item.Match.Entry, run.Token)
                : Task.FromResult(false),
            shortcutContext: "dialog:similar-photos");
        _stage.FrameArea.Children.Insert(pictureIndex, _stagePreview);
        ConfigureStage();
        Grid.SetRow(_stageBar, 1);
        _stagePane.Children.AddRange([_stage, _stageBar]);
        _listHost.Children.AddRange([_rowsPanel, _emptyPanel, _stageGrip, _stagePane]);
        Control body = DialogFrame.Body(_listHost);
        Control footer = DialogFooter.Build(_closeButton, status: _actionStatus, leading: [_refreshButton]);

        DialogWindow.Frame(this, DialogFrame.Build(header, body, footer, fillBody: true), modal: false);
        DialogEscape.Attach(this, tryCancelLocal: () => _stage.IsKeyboardFocusWithin && FocusSelectedRow());

        Localize();

        Opened += (_, _) =>
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            if (!_languageSubscribed)
            {
                Texts.Changed += OnLanguageChanged;
                _languageSubscribed = true;
            }
            StartSearch();
        };
        Closed += (_, _) => Dispose();
        _contentChangedSubscription = _services.SubscribeContentChanged?.Invoke(OnContentChanged);
    }

    private void ConfigureStage()
    {
        AutomationProperties.SetAutomationId(_stage, _stage.Name!);
        AutomationProperties.SetAutomationId(_stageGrip, _stageGrip.Name!);
        _stage.UseDockStage();
        _stage.SingleClickActs = true;
        _stageOpen.Content = CommandBindings.Icon("gallery.open");
        AutomationProperties.SetAutomationId(_stageOpen, _stageOpen.Name!);
        _stageOpen.Click += (_, _) => ActivateSelectedMatch(compare: false);
        _stageBar.Attach(MediaStageSlot.More, MediaStageBar.MoreButton("SimilarPhotosStageMore", _ =>
        {
            if (_rowsPanel.SelectedItem is not PresentedMatch match) return null;
            bool Current() => ReferenceEquals(_rowsPanel.SelectedItem, match);
            ContextMenuBuilder menu = new ContextMenuBuilder().Named(Texts.T("detail.moreActions"));
            if (_services.OpenEntryAsync != null)
                menu.Command("gallery.open", () => { if (Current()) ActivateSelectedMatch(compare: false); }, availableWhen: Current, showShortcut: false);
            if (_services.CompareEntryAsync != null)
                menu.Item("phash.action.compare", Texts.T("phash.action.compare"),
                    () => { if (Current()) ActivateSelectedMatch(compare: true); }, availableWhen: Current, icon: "columns");
            return menu.Build();
        }));
        _stageBar.Attach(MediaStageSlot.Enlarge, _stageOpen);
        _stageBar.Step = step =>
        {
            if (_items.Length == 0) return;
            _rowsPanel.SelectedIndex = Math.Clamp(_rowsPanel.SelectedIndex + step, 0, _items.Length - 1);
            _rowsPanel.ScrollIntoView(_rowsPanel.SelectedIndex);
        };
        _stageBar.BindPositionJump(_stagePane, number => _stageBar.Step?.Invoke(number - 1 - _rowsPanel.SelectedIndex));
        SizeChanged += (_, _) => UpdateStageLayout();
        _listHost.SizeChanged += (_, _) => UpdateStageLayout();
        _rowsPanel.SelectionChanged += (_, _) => RequestStage();
        _rowsPanel.AddHandler(KeyDownEvent, OnStageKeyDown, RoutingStrategies.Tunnel);
        _stage.AddHandler(KeyDownEvent, OnStageKeyDown, RoutingStrategies.Tunnel);
        // r93: a click on the stage is one step larger (the match opens), as on every stage.
        _stage.PictureActivated += (_, _) =>
        {
            if (_stage.Shown != null && ReferenceEquals(_stageMatch, _rowsPanel.SelectedItem))
                ActivateSelectedMatch(compare: false);
        };
        _stage.GalleryRequested += (_, _) =>
        {
            if (_stage.Shown != null && ReferenceEquals(_stageMatch, _rowsPanel.SelectedItem))
                ActivateSelectedMatch(compare: false);
        };
        _stageFollowTimer.Tick += (_, _) =>
        {
            _stageFollowTimer.Stop();
            if (_stageThrottle.Tick(_stageClock.ElapsedMilliseconds)) PresentStage();
        };
        _stageGrip.ResizeStarted = () =>
        {
            double size = CurrentStageSize();
            _stageDrag = (_stageBelow, size, size);
        };
        _stageGrip.ResizeMoved = delta =>
        {
            if (_stageDrag is not { } drag || drag.Below != _stageBelow) return;
            double size = drag.Start - delta;
            if (!_stageGrip.ShiftDown && Math.Abs(size - DefaultStageSize) <= DetailsDockRules.Magnet)
                size = DefaultStageSize;
            _stageDrag = (drag.Below, drag.Start, ClampStageSize(size));
            UpdateStageLayout();
        };
        _stageGrip.ResizeCompleted = () =>
        {
            var drag = _stageDrag;
            _stageDrag = null;
            if (drag is { } finished && finished.Below == _stageBelow && finished.Size != finished.Start)
                RememberStageSize(finished.Size);
            else UpdateStageLayout();
        };
        _stageGrip.ResizeKey = ResizeStageByKey;
        _stageGrip.ResetRequested = () => RememberStageSize(DefaultStageSize);
        ClearStage();
    }

    private double DefaultStageSize => _stageBelow ? DefaultStageHeight : DefaultStageWidth;

    private double ClampStageSize(double size)
    {
        double extent = _stageBelow ? _listHost.Bounds.Height : _listHost.Bounds.Width;
        if (extent <= DetailsDockRules.Grip) return size;
        double available = extent - DetailsDockRules.Grip;
        double minimumStage = Math.Min(available / 3, _stageBelow ? 128 : 220);
        double minimumList = Math.Min(available / 2, _stageBelow ? 160 : 350);
        return Math.Clamp(size, minimumStage, available - minimumList);
    }

    private double CurrentStageSize() => ClampStageSize(_stageDrag?.Size ?? (_stageBelow ? _stageHeight : _stageWidth));

    private void RememberStageSize(double size)
    {
        if (_stageBelow) _stageHeight = size;
        else _stageWidth = size;
        UpdateStageLayout();
    }

    private bool ResizeStageByKey(Key key)
    {
        double size = CurrentStageSize();
        switch (key)
        {
            case Key.Left when !_stageBelow:
            case Key.Up when _stageBelow:
                size += DetailsDockRules.KeyStep;
                break;
            case Key.Right when !_stageBelow:
            case Key.Down when _stageBelow:
                size -= DetailsDockRules.KeyStep;
                break;
            case Key.Home:
                size = double.MaxValue;
                break;
            case Key.End:
                size = 0;
                break;
            case Key.Enter:
                RememberStageSize(DefaultStageSize);
                return true;
            default:
                return false;
        }
        RememberStageSize(ClampStageSize(size));
        return true;
    }

    private void UpdateStageLayout()
    {
        bool show = _items.Length > 0;
        bool below = (ClientSize.Width > 0 ? ClientSize.Width : Width) < StageBelowWidth;
        if (_stageBelow != below || !show) _stageDrag = null;
        _stageBelow = below;
        _stagePane.IsVisible = show;
        _stageGrip.IsVisible = show;
        _stageGrip.Orientation = below ? Orientation.Horizontal : Orientation.Vertical;
        _stageGrip.ResizeDirection = below ? GridResizeDirection.Rows : GridResizeDirection.Columns;
        Grid.SetRow(_stageGrip, below ? 1 : 0);
        Grid.SetColumn(_stageGrip, below ? 0 : 1);
        Grid.SetRow(_stagePane, below ? 2 : 0);
        Grid.SetColumn(_stagePane, below ? 0 : 2);
        double size = show ? CurrentStageSize() : 0;
        _listHost.RowDefinitions[1].Height = new(show && below ? DetailsDockRules.Grip : 0);
        _listHost.RowDefinitions[2].Height = new(below ? size : 0);
        _listHost.ColumnDefinitions[1].Width = new(show && !below ? DetailsDockRules.Grip : 0);
        _listHost.ColumnDefinitions[2].Width = new(below ? 0 : size);
    }

    private void OnStageKeyDown(object? sender, KeyEventArgs e)
    {
        bool onStage = e.Source == _stage || e.Source == _stagePreview;
        if (!onStage && e.Source != _rowsPanel
            && (e.Source is not ListBoxItem row || !_rows.ContainsKey(row))) return;
        if (e.Key == Key.Enter && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
        {
            e.Handled = ActivateSelectedMatch(compare: e.KeyModifiers == KeyModifiers.None);
            return;
        }
        if (!onStage || e.KeyModifiers != KeyModifiers.None || _items.Length == 0) return;
        int step = e.Key switch
        {
            Key.Left or Key.Up => -1,
            Key.Right or Key.Down => 1,
            _ => 0
        };
        if (step == 0) return;
        _rowsPanel.SelectedIndex = Math.Clamp(_rowsPanel.SelectedIndex + step, 0, _items.Length - 1);
        _rowsPanel.ScrollIntoView(_rowsPanel.SelectedIndex);
        if (e.Key is Key.Up or Key.Down) FocusSelectedRow();
        e.Handled = true;
    }

    private bool FocusSelectedRow()
    {
        if (_rowsPanel.SelectedIndex < 0) return _rowsPanel.Focus(NavigationMethod.Directional);
        _rowsPanel.ScrollIntoView(_rowsPanel.SelectedIndex);
        return _rowsPanel.ContainerFromIndex(_rowsPanel.SelectedIndex)?.Focus(NavigationMethod.Directional) == true
            || _rowsPanel.Focus(NavigationMethod.Directional);
    }

    private bool ActivateSelectedMatch(bool compare)
    {
        if (_rowsPanel.SelectedItem is not PresentedMatch item || _presentationRun is not { } run
            || (compare ? _services.CompareEntryAsync : _services.OpenEntryAsync) == null) return false;
        if (compare)
            OpenActions.Start(() => CompareMatchAsync(item.Match.Entry, run.Generation, run.Revision, run.Revocation, run.Token), "phash.compare");
        else
            OpenActions.Start(() => OpenMatchAsync(item.Match.Entry, run.Generation, run.Revision, run.Revocation, run.Token), "phash.open");
        return true;
    }

    private void RequestStage()
    {
        if (_rowsPanel.SelectedItem is not PresentedMatch || _presentationRun == null)
        {
            ClearStage();
            return;
        }
        long now = _stageClock.ElapsedMilliseconds;
        if (_stageThrottle.Request(now))
        {
            _stageFollowTimer.Stop();
            PresentStage();
        }
        else if (!_stageFollowTimer.IsEnabled)
        {
            _stageFollowTimer.Interval = TimeSpan.FromMilliseconds(_stageThrottle.Remaining(now));
            _stageFollowTimer.Start();
        }
    }

    private void PresentStage()
    {
        if (_rowsPanel.SelectedItem is not PresentedMatch item || _presentationRun is not { } run
            || !IsRunCurrent(run.Revision, run.Revocation, run.Generation, run.Token))
        {
            ClearStage();
            return;
        }
        CancelStageLoad();
        _stageMatch = item;
        MediaLibraryEntry entry = item.Match.Entry;
        string key = _rowsPanel.SelectedIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _stage.Describe(string.Empty, SimilarPhotoFormatting.FileText(entry), string.Empty,
            _services.OpenEntryAsync != null, mediumKey: key);
        LocalizeStageCaption();
        SetStageStatus("archive.loadingThumbnail");
        if (item.CheckContent?.Invoke() == false)
        {
            WithdrawDisplayedResults();
            return;
        }
        if (item.Treatment == BooruPreviewTreatment.Hide)
        {
            SetStageStatus("booru.previewPrivacy.hidden");
            return;
        }
        if (entry.Kind == SavedMediaKind.Video || _services.DecodeThumbnailAsync is not { } decode)
        {
            SetStageStatus("archive.previewUnavailable");
            return;
        }
        // A realized row already verified this occurrence. The cache lease survives recycling that row.
        if (_rowsPanel.ContainerFromIndex(_rowsPanel.SelectedIndex) is ListBoxItem container
            && _rows.TryGetValue(container, out var row) && row.PreviewBitmap is { } preview
            && MediaTileThumbnails.Cache.TryLease(preview))
        {
            PublishStageBitmap(preview, MediaTileThumbnails.Release, item.Treatment, key);
            return;
        }
        _stageLoad = CancellationTokenSource.CreateLinkedTokenSource(run.Token);
        CancellationToken token = _stageLoad.Token;
        OpenActions.Start(() => LoadStageAsync(item, run, key, decode, token), "phash.stage");
    }

    private bool CanPublishStage(PresentedMatch item, PresentationRun run, CancellationToken token) =>
        ReferenceEquals(_stageMatch, item) && item.Treatment != BooruPreviewTreatment.Hide
        && IsRunCurrent(run.Revision, run.Revocation, run.Generation, token) && item.CheckContent?.Invoke() != false;

    private async Task LoadStageAsync(PresentedMatch item, PresentationRun run, string key,
        Func<MediaLibraryEntry, long, CancellationToken, Task<Bitmap?>> decode, CancellationToken token)
    {
        bool CanPublish()
        {
            if (CanPublishStage(item, run, token)) return true;
            if (ReferenceEquals(_stageMatch, item) && IsRunCurrent(run.Revision, run.Revocation, run.Generation, token)
                && item.CheckContent?.Invoke() == false)
                WithdrawDisplayedResults();
            return false;
        }
        Bitmap? bitmap = null;
        try
        {
            await RunPreviewAsync(ThumbnailDecodePriority.Image, async () =>
            {
                if (!CanPublish()) return;
                bitmap = await decode(item.Match.Entry, run.Generation, token);
                if (!CanPublish()) return;
                if (bitmap == null) SetStageStatus("archive.previewUnavailable");
                else
                {
                    Bitmap result = bitmap;
                    bitmap = null;
                    PublishStageBitmap(result, ReleaseOrDispose, item.Treatment, key);
                }
            }, token);
        }
        catch (OperationCanceledException) when (!CanPublish()) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException)
        {
            if (CanPublish()) SetStageStatus("archive.previewUnavailable");
        }
        finally
        {
            if (bitmap != null) ReleaseOrDispose(bitmap);
        }
    }

    private void PublishStageBitmap(Bitmap bitmap, Action<Bitmap> release, BooruPreviewTreatment treatment, string key)
    {
        // The sidebar accounts for its displayed pictures as primary. Also charge this dialog's image to the preview ceiling.
        PreviewOwner owner = _stage.PixelOwner;
        if (!PreviewPixelBudget.Shared.TryShow(bitmap, owner, direct: PreviewPixelBudget.IsDirect(bitmap)))
        {
            release(bitmap);
            SetStageStatus("archive.previewUnavailable");
            return;
        }
        _stageStatusKey = null;
        _stagePreview.SetTreatment(treatment, resetReveal: true);
        _stageBar.SetPositionExposed(_stagePreview.IsPictureExposed);
        _stage.ShowPicture(bitmap, picture =>
        {
            PreviewPixelBudget.Shared.Withdraw(picture, owner);
            release(picture);
        }, playable: false, double.PositiveInfinity, double.PositiveInfinity, mediumKey: key);
    }

    private void SetStageStatus(string key)
    {
        _stageStatusKey = key;
        if (_stagePreview.IsFocused) _stage.Focus();
        if (key == "archive.previewUnavailable") _stage.ShowUnavailable(Texts.T(key));
        else _stage.ShowPlaceholder(Texts.T(key));
        _stagePreview.SetTreatment(BooruPreviewTreatment.Show, resetReveal: true);
        _stageBar.SetPositionExposed(_stageMatch?.Treatment == BooruPreviewTreatment.Show);
    }

    private void LocalizeStageCaption()
    {
        string? caption = _stageMatch is { } item
            ? SimilarPhotoFormatting.FileText(item.Match.Entry) + " · " + SimilarPhotoFormatting.LocationText(item.Match.Entry)
            : null;
        int index = _stageMatch != null ? _rowsPanel.SelectedIndex + 1 : 0;
        _stageBar.SetPosition(index, _items.Length, caption, _stageMatch);
        string open = Texts.T("phash.action.open");
        ToolTip.SetTip(_stageOpen, open);
        AutomationProperties.SetName(_stageOpen, open);
    }

    private void CancelStageLoad()
    {
        var previous = _stageLoad;
        _stageLoad = null;
        previous?.Cancel();
        previous?.Dispose();
    }

    private void ClearStage()
    {
        _stageFollowTimer.Stop();
        _stageThrottle.Reset();
        CancelStageLoad();
        _stageMatch = null;
        _stageStatusKey = null;
        _stage.ShowEmpty();
        _stagePreview.SetTreatment(BooruPreviewTreatment.Show, resetReveal: true);
        LocalizeStageCaption();
    }

    private async Task EnableIndexAsync(Func<Task> enable)
    {
        _enablingIndex = true;
        if (_enableIndex.IsFocused) _closeButton.Focus();
        ClearActionStatus();
        ApplyStateText();
        try
        {
            await enable();
        }
        catch (Exception error)
        {
            _ = UserFacingError.Report(error, "Enabling the local photo similarity index");
            if (Volatile.Read(ref _disposed) == 0)
                ShowActionStatus(() => Texts.T("settings.saveFailed", UserFacingError.Describe(error)));
            return;
        }
        finally
        {
            _enablingIndex = false;
            if (Volatile.Read(ref _disposed) == 0)
            {
                _enableIndex.IsChecked = false;
                ApplyStateText();
            }
        }
        StartSearch();
    }

    /// <summary>Starts or restarts the similarity search under the current content generation.</summary>
    internal Task StartSearch()
    {
        if (Volatile.Read(ref _disposed) != 0 || !IsVisible || WindowState == WindowState.Minimized) return Task.CompletedTask;
        Task run = OpenActions.StartObserved(() => RunSearchAsync(), "phash.search");
        _activeSearchTask = run;
        return run;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != IsVisibleProperty && change.Property != WindowStateProperty || Volatile.Read(ref _disposed) != 0) return;
        if (!IsVisible || WindowState == WindowState.Minimized)
        {
            if (_activeGeneration == null) return;
            _searchSuspended = true;
            ClearSearchResults();
        }
        else if (_searchSuspended)
        {
            _searchSuspended = false;
            StartSearch();
        }
    }

    /// <summary>
    /// Called by the shell or the session's content-change event (possibly from a worker thread).
    /// Immediately cancels active search and thumbnail work and withdraws all displayed rows and previews.
    /// </summary>
    internal void RefreshContentBoundary() => OnContentChanged();

    /// <summary>Re-evaluates Booru preview hide/blur treatment on all currently displayed rows without re-querying.</summary>
    internal void RefreshPreviewPresentation()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(RefreshPreviewPresentation, DispatcherPriority.Send);
            return;
        }
        long previewRevision = ++_previewRevision;
        if (_presentationRun is not { } run) return;
        if (!IsRunCurrent(run.Revision, run.Revocation, run.Generation, run.Token))
        {
            WithdrawDisplayedResults();
            return;
        }
        var existing = _items;
        foreach (var item in existing) item.Treatment = BooruPreviewTreatment.Hide;
        ClearStage();
        foreach (var row in _rows.Values) row.ApplyPreviewTreatment(BooruPreviewTreatment.Hide, resetReveal: true);
        OpenActions.Start(async () =>
        {
            bool Current() => previewRevision == _previewRevision && IsRunCurrent(run.Revision, run.Revocation, run.Generation, run.Token);
            try
            {
                var updated = await PresentMatchesAsync(existing.Select(item => item.Match), run.Token);
                if (!Current()) return;
                if (updated.Length != existing.Length || !PresentationIsCurrent(updated))
                {
                    WithdrawDisplayedResults();
                    return;
                }
                for (int i = 0; i < existing.Length; i++)
                {
                    existing[i].Treatment = updated[i].Treatment;
                    existing[i].CheckContent = updated[i].CheckContent;
                }
                foreach (var (container, row) in _rows)
                    if (container.DataContext is PresentedMatch match) ApplyRowPreview(row, match, run);
                RequestStage();
            }
            catch (OperationCanceledException) when (run.Token.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException)
            {
                if (Current()) WithdrawDisplayedResults();
            }
        }, "phash.previewRefresh");
    }

    private Task<PresentedMatch[]> PresentMatchesAsync(IEnumerable<PhotoHashMatch> matches, CancellationToken token) => Task.Run(() =>
    {
        var policy = _services.CreatePresentationPolicy?.Invoke();
        List<PresentedMatch> result = [];
        foreach (var match in matches)
        {
            token.ThrowIfCancellationRequested();
            if (ReadTreatment(match.Entry, policy) is { } visible)
                result.Add(new(match, visible, SimilarPhotoPresentationPolicy.IsBooru(match.Entry) ? policy?.IsCurrent : null));
        }
        return result.ToArray();
    }, token);

    // All Booru rows in one projection use the same profile/catalog read.
    private static bool PresentationIsCurrent(PresentedMatch[] items) =>
        items.FirstOrDefault(item => item.CheckContent != null)?.CheckContent?.Invoke() != false;

    private BooruPreviewTreatment? ReadTreatment(MediaLibraryEntry entry, SimilarPhotoPresentationPolicy? policy) =>
        policy != null ? policy.ReadTreatment(entry)
            : _services.AllowsEntry?.Invoke(entry) == false ? null : _services.PreviewTreatment?.Invoke(entry) ?? BooruPreviewTreatment.Show;

    private Task<bool> AuthorizeRevealAsync(MediaLibraryEntry entry, CancellationToken token) => Task.Run(() =>
    {
        var policy = _services.CreatePresentationPolicy?.Invoke();
        return !token.IsCancellationRequested && ReadTreatment(entry, policy) == BooruPreviewTreatment.Blur
            && (!SimilarPhotoPresentationPolicy.IsBooru(entry) || policy?.IsCurrent?.Invoke() != false);
    }, token);

    private void OnContentChanged()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        Volatile.Write(ref _sourceName, null);
        Interlocked.Increment(ref _revocationVersion);
        CancelActiveRunTokenOnly();
        if (Dispatcher.UIThread.CheckAccess())
            WithdrawDisplayedResults();
        else
            Dispatcher.UIThread.Post(WithdrawDisplayedResults, DispatcherPriority.Send);
    }

    private void WithdrawDisplayedResults()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        _searchSuspended = false;
        Volatile.Write(ref _sourceName, null);
        ClearSearchResults();
        _state = SimilarPhotosViewState.Withdrawn;
        UpdateWindowTitle();
        ApplyStateText();
    }

    private void ClearSearchResults()
    {
        _searchRevision++;
        CancelAndReplaceActiveRun(createNew: false);
        ClearRows();
        _lastResult = null;
        _activeGeneration = null;
        _indexProgress.Value = 0;
        _indexProgress.Maximum = 1;
        ClearActionStatus();
    }

    private async Task RunSearchAsync(bool refresh = false)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        long revision = ++_searchRevision;
        long revocation = Volatile.Read(ref _revocationVersion);
        long expectedGeneration = _services.ReadContentGeneration();
        if (CancelAndReplaceActiveRun(createNew: true) is not { } token) return;

        _searchedIndexRevision = _services.ReadIndexRevision?.Invoke() ?? 0;
        if (!refresh)
        {
            ClearRows();
            _lastResult = null;
            _activeGeneration = expectedGeneration;
            _state = SimilarPhotosViewState.Searching;
            ClearActionStatus();
            ApplyStateText();
        }

        try
        {
            await Task.Delay(SearchQuietPeriod, token);
            if (!IsRunActive(revision, revocation, token) || !IsVisible || WindowState == WindowState.Minimized) return;
            if (expectedGeneration != _services.ReadContentGeneration())
            {
                WithdrawDisplayedResults();
                return;
            }
            PhotoHashSearchResult result = await _services.SearchAsync(token);
            if (!OwnsRun(revision)) return;
            if (!IsRunCurrent(revision, revocation, expectedGeneration, token) || result.ContentGeneration != expectedGeneration)
            {
                WithdrawDisplayedResults();
                return;
            }

            PresentedMatch[] items = [];
            if (result.Status is PhotoHashSearchStatus.Ready or PhotoHashSearchStatus.Indexing && result.Matches.Count > 0)
            {
                long previewRevision;
                do
                {
                    previewRevision = _previewRevision;
                    items = await PresentMatchesAsync(result.Matches, token);
                    if (!OwnsRun(revision)) return;
                    if (!IsRunCurrent(revision, revocation, expectedGeneration, token)
                        || items.Length != result.Matches.Count || !PresentationIsCurrent(items))
                    {
                        // A presentation policy can see revocation before the window's event is delivered.
                        // Counts cannot be repaired from just the ranked subset.
                        WithdrawDisplayedResults();
                        return;
                    }
                } while (previewRevision != _previewRevision);
            }
            if (!IsRunCurrent(revision, revocation, result.ContentGeneration, token))
            {
                if (OwnsRun(revision)) WithdrawDisplayedResults();
                return;
            }
            _lastResult = result;
            _activeGeneration = result.ContentGeneration;
            _state = result.Status switch
            {
                PhotoHashSearchStatus.Ready => SimilarPhotosViewState.Ready,
                PhotoHashSearchStatus.Indexing => SimilarPhotosViewState.Indexing,
                PhotoHashSearchStatus.Disabled => SimilarPhotosViewState.Disabled,
                PhotoHashSearchStatus.SourceUnavailable => SimilarPhotosViewState.SourceUnavailable,
                PhotoHashSearchStatus.NoPoster => SimilarPhotosViewState.NoPoster,
                PhotoHashSearchStatus.VideoPostersDisabled => SimilarPhotosViewState.VideoPostersDisabled,
                PhotoHashSearchStatus.IndexUnavailable => SimilarPhotosViewState.IndexUnavailable,
                _ => SimilarPhotosViewState.Failed
            };
            if (result.Status == PhotoHashSearchStatus.SourceUnavailable)
                Volatile.Write(ref _sourceName, null);

            _presentationRun = new(result.ContentGeneration, revision, revocation, token);
            _items = items;
            _rowsPanel.ItemsSource = items;
            ApplyStateText();
        }
        catch (OperationCanceledException)
        {
            // The session can cancel its own linked token before (or without) a window notification.
            if (OwnsRun(revision) && _state == SimilarPhotosViewState.Searching)
                WithdrawDisplayedResults();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException)
        {
            if (!OwnsRun(revision)) return;
            if (!IsRunCurrent(revision, revocation, expectedGeneration, token))
            {
                WithdrawDisplayedResults();
                return;
            }
            ClearRows();
            _lastResult = null;
            _state = SimilarPhotosViewState.Failed;
            ApplyStateText();
        }
    }

    private bool NeedsThumbnail(SimilarPhotoRowView row) =>
        row.Match.Entry.Kind != SavedMediaKind.Video && _services.DecodeThumbnailAsync != null && !row.HasBitmap;

    private bool NeedsDimensions(SimilarPhotoRowView row) =>
        _services.ReadDimensionsAsync != null && !row.HasDimensions && !row.DimensionsAttempted;

    private void RealizeRow(ListBoxItem container, PresentedMatch item)
    {
        if (_presentationRun is not { } run) return;
        var match = item.Match;
        var entry = match.Entry;
        bool Current() => IsRunCurrent(run.Revision, run.Revocation, run.Generation, run.Token);
        if (!Current()) return;
        SimilarPhotoRowView row = new(match, _services.ReleaseThumbnail,
            canOpen: _services.OpenEntryAsync != null,
            canCompare: _services.CompareEntryAsync != null,
            canShowInThread: !entry.IsCatalogMedium && entry.PostId != null && _services.ShowInThreadAsync != null,
            open: () => OpenMatchAsync(entry, run.Generation, run.Revision, run.Revocation, run.Token),
            compare: () => CompareMatchAsync(entry, run.Generation, run.Revision, run.Revocation, run.Token),
            showInThread: () => ShowMatchInThreadAsync(entry, run.Generation, run.Revision, run.Revocation, run.Token),
            canRevealPreview: () => Current() && item.Treatment == BooruPreviewTreatment.Blur && item.CheckContent?.Invoke() != false,
            authorizeReveal: () => AuthorizeRevealAsync(entry, run.Token));
        container.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _rows.Add(container, row);
        container.Content = row;
        ApplyRowPreview(row, item, run);
    }

    private void ApplyRowPreview(SimilarPhotoRowView row, PresentedMatch item, PresentationRun run)
    {
        row.ApplyPreviewTreatment(item.Treatment, resetReveal: true);
        if (item.Treatment != BooruPreviewTreatment.Hide && !row.IsDecoding)
            StartRowThumbnailLoad(row, item, run);
    }

    private void StartRowThumbnailLoad(SimilarPhotoRowView row, PresentedMatch item, PresentationRun run)
    {
        bool loadThumbnail = NeedsThumbnail(row);
        if ((!loadThumbnail && !NeedsDimensions(row)) || Volatile.Read(ref _disposed) != 0) return;
        CancellationToken decodeToken = row.BeginDecode(run.Token, loadThumbnail);
        row.SetDecodeTask(OpenActions.StartObserved(
            () => LoadRowThumbnailAsync(row, item, run, decodeToken),
            "phash.thumbnail"));
    }

    private Task RunPreviewAsync(ThumbnailDecodePriority priority, Func<Task> load, CancellationToken token) =>
        _thumbnailGate.RunAsync(priority, async () =>
        {
            if (Dispatcher.UIThread.CheckAccess()) await load();
            else
            {
                Task running = await Dispatcher.UIThread.InvokeAsync<Task>(load, DispatcherPriority.Normal, token);
                await running;
            }
            return true;
        }, token);

    private async Task LoadRowThumbnailAsync(SimilarPhotoRowView row, PresentedMatch item, PresentationRun run, CancellationToken token)
    {
        MediaLibraryEntry entry = row.Match.Entry;
        Func<MediaLibraryEntry, long, CancellationToken, Task<Bitmap?>>? decode = _services.DecodeThumbnailAsync;
        Func<MediaLibraryEntry, long, CancellationToken, Task<PixelSize?>>? readDimensions = _services.ReadDimensionsAsync;
        if (decode == null && readDimensions == null) return;
        bool Current() => !row.IsDisposed && IsRunCurrent(run.Revision, run.Revocation, run.Generation, token)
            && row.PresentedTreatment != BooruPreviewTreatment.Hide;

        bool CanPublish()
        {
            if (!Current()) return false;
            if (item.CheckContent?.Invoke() != false) return true;
            WithdrawDisplayedResults();
            return false;
        }

        Bitmap? bitmap = null;
        try
        {
            // The selected picture takes the next free slot ahead of queued row previews.
            await RunPreviewAsync(ThumbnailDecodePriority.Prefetch, async () =>
            {
                if (!CanPublish()) return;

                // The gallery's thumbnail path may generate a poster on a miss.
                if (decode != null && NeedsThumbnail(row))
                {
                    bitmap = await decode(entry, run.Generation, token);
                    if (bitmap != null) BeforeThumbnailPublicationForTests?.Invoke(entry);
                    if (!CanPublish()) return;
                    if (bitmap == null) row.ShowPreviewUnavailable();
                    else
                    {
                        row.SetBitmap(bitmap, row.PresentedTreatment);
                        bitmap = null;
                    }
                }

                if (readDimensions != null && NeedsDimensions(row) && CanPublish())
                {
                    PixelSize? dimensions = await readDimensions(entry, run.Generation, token);
                    if (CanPublish()) row.SetDimensions(dimensions);
                }
            }, token);
        }
        catch (OperationCanceledException) when (!Current())
        {
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException)
        {
            if (CanPublish() && NeedsThumbnail(row)) row.ShowPreviewUnavailable();
        }
        finally
        {
            if (bitmap != null) ReleaseOrDispose(bitmap);
            if (!row.IsDisposed) row.EndDecode(token);
        }
    }

    private bool OwnsRun(long revision) => Volatile.Read(ref _disposed) == 0 && revision == _searchRevision;

    private bool IsRunActive(long revision, long revocation, CancellationToken token) =>
        OwnsRun(revision) && !token.IsCancellationRequested && revocation == Volatile.Read(ref _revocationVersion);

    private bool IsRunCurrent(long revision, long revocation, long expectedGeneration, CancellationToken token) =>
        IsRunActive(revision, revocation, token) && expectedGeneration == _services.ReadContentGeneration();

    private Task OpenMatchAsync(MediaLibraryEntry entry, long expectedGeneration, long revision, long revocation, CancellationToken token) =>
        RunRowActionAsync(entry, expectedGeneration, revision, revocation, token, _services.OpenEntryAsync, "Opening a similar photo match");

    private Task CompareMatchAsync(MediaLibraryEntry entry, long expectedGeneration, long revision, long revocation, CancellationToken token) =>
        RunRowActionAsync(entry, expectedGeneration, revision, revocation, token, _services.CompareEntryAsync, "Comparing a similar photo match");

    private Task ShowMatchInThreadAsync(MediaLibraryEntry entry, long expectedGeneration, long revision, long revocation, CancellationToken token) =>
        RunRowActionAsync(entry, expectedGeneration, revision, revocation, token, _services.ShowInThreadAsync, "Showing a similar photo match in its thread");

    private async Task RunRowActionAsync(MediaLibraryEntry entry, long expectedGeneration, long revision, long revocation,
        CancellationToken token, Func<MediaLibraryEntry, long, CancellationToken, Task>? action, string logContext)
    {
        if (action == null || !OwnsRun(revision)) return;
        bool Current() => IsRunCurrent(revision, revocation, expectedGeneration, token);
        async Task<bool> CheckAllowedAsync() => Current()
            && (_services.AllowsEntry is not { } allows || await Task.Run(() => allows(entry), token)) && Current();
        void WithdrawAction()
        {
            if (!OwnsRun(revision)) return;
            WithdrawDisplayedResults();
            ShowActionStatus(static () => Texts.T("phash.action.entryUnavailable"));
        }

        try
        {
            if (!await CheckAllowedAsync())
            {
                WithdrawAction();
                return;
            }
            ClearActionStatus();
            await action(entry, expectedGeneration, token);
            if (!await CheckAllowedAsync()) WithdrawAction();
        }
        catch (OperationCanceledException)
        {
            WithdrawAction();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            if (!Current()) WithdrawAction();
            else
            {
                _ = UserFacingError.Report(error, logContext);
                ShowActionStatus(() => UserFacingError.Describe(error));
            }
        }
    }

    private void ClearActionStatus()
    {
        _actionStatusSource = null;
        _actionStatus.IsVisible = false;
        _actionStatus.Text = string.Empty;
    }

    private void ShowActionStatus(Func<string> source)
    {
        _actionStatusSource = source;
        ApplyActionStatus();
    }

    internal void ShowComparisonPreviewHidden() => ShowActionStatus(static () => Texts.T("booru.previewPrivacy.hidden"));

    private void ApplyActionStatus()
    {
        string message = _actionStatusSource?.Invoke() ?? string.Empty;
        _actionStatus.Text = message;
        _actionStatus.IsVisible = !string.IsNullOrWhiteSpace(message);
    }

    private void OnLanguageChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() => { if (Volatile.Read(ref _disposed) == 0) Localize(); });

    private void UpdateWindowTitle()
    {
        string? sourceName = Volatile.Read(ref _sourceName);
        if (_services.SourceIsVideo && _state is (SimilarPhotosViewState.Ready or SimilarPhotosViewState.Indexing) && !string.IsNullOrWhiteSpace(sourceName))
            sourceName += " · " + Texts.T("phash.match.videoPoster");
        string title = string.IsNullOrWhiteSpace(sourceName)
            ? Texts.T("phash.window.titleUnnamed")
            : Texts.T("phash.window.title", sourceName);
        Title = title;
        AutomationProperties.SetName(this, title);
        AutomationProperties.SetName(_rowsPanel, title);
    }

    private void Localize()
    {
        _refreshButton.Content = Texts.T("phash.action.refresh");
        AutomationProperties.SetName(_refreshButton, Texts.T("phash.action.refresh"));
        _settingsButton.Content = Texts.T("phash.action.openSettings");
        AutomationProperties.SetName(_settingsButton, Texts.T("phash.action.openSettings"));
        _enableIndexLabel.Text = Texts.T("phash.action.enableIndex");
        _closeButton.Content = Texts.T("action.close");
        AutomationProperties.SetName(_closeButton, Texts.T("action.close"));
        _stageGrip.SetText(Texts.T("phash.stage.resize"), Texts.T("detail.stageResizeHint"));
        string compareHint = _services.CompareEntryAsync != null ? Texts.T("phash.stage.compareHint") : string.Empty;
        AutomationProperties.SetHelpText(_rowsPanel, compareHint);
        AutomationProperties.SetHelpText(_stage, compareHint);
        _stagePreview.SetTreatment(_stagePreview.Treatment);
        if (_stageStatusKey is { } stageKey) SetStageStatus(stageKey);
        LocalizeStageCaption();

        ApplyStateText();
        ApplyActionStatus();
        foreach (SimilarPhotoRowView row in _rows.Values) row.Localize();
    }

    private void ApplyStateText()
    {
        UpdateWindowTitle();
        bool indexOff = _services.IsIndexEnabled?.Invoke() == false;
        var state = indexOff && _state == SimilarPhotosViewState.Withdrawn ? SimilarPhotosViewState.Disabled : _state;
        _indexStatus.IsVisible = state is SimilarPhotosViewState.Searching or SimilarPhotosViewState.Ready
            or SimilarPhotosViewState.Indexing;
        bool disabled = state == SimilarPhotosViewState.Disabled;
        bool videoPostersDisabled = state == SimilarPhotosViewState.VideoPostersDisabled;
        _enableIndexRow.IsVisible = disabled && _services.EnableIndexAsync != null;
        _enableIndex.IsEnabled = !_enablingIndex;
        _settingsButton.IsVisible = (disabled || videoPostersDisabled) && _services.OpenSettings != null;
        _settingsButton.IsEnabled = !_enablingIndex;
        _refreshButton.IsEnabled = !disabled && !videoPostersDisabled && !_enablingIndex && !indexOff;
        _rowsPanel.IsVisible = _items.Length > 0;
        UpdateStageLayout();
        switch (state)
        {
            case SimilarPhotosViewState.Searching:
                _indexStatus.Text = Texts.T("phash.status.searching");
                _indexStatus.IsVisible = true;
                _summary.Text = string.Empty;
                _summary.IsVisible = false;
                _indexProgress.IsVisible = false;
                _emptyPanel.IsVisible = false;
                _rowsPanel.IsVisible = false;
                break;

            case SimilarPhotosViewState.Ready when _lastResult is { } ready:
                _indexStatus.Text = SimilarPhotoFormatting.IndexStatusText(PhotoHashSearchStatus.Ready, ready.IndexedCount, ready.EligibleCount, ready.SkippedCount);
                // Keep empty-state text in the centered empty panel only; the polite summary live region stays empty when no matches exist.
                _summary.Text = _items.Length > 0
                    ? SimilarPhotoFormatting.ResultSummaryText(PhotoHashSearchStatus.Ready, _items.Length)
                    : string.Empty;
                _summary.IsVisible = !string.IsNullOrEmpty(_summary.Text);
                _indexProgress.IsVisible = false;
                SetEmptyText(Texts.T("phash.results.empty"));
                _emptyPanel.IsVisible = _items.Length == 0;
                break;

            case SimilarPhotosViewState.Indexing when _lastResult is { } indexing:
                _indexStatus.Text = SimilarPhotoFormatting.IndexStatusText(PhotoHashSearchStatus.Indexing, indexing.IndexedCount, indexing.EligibleCount, indexing.SkippedCount);
                _summary.Text = _items.Length > 0
                    ? SimilarPhotoFormatting.ResultSummaryText(PhotoHashSearchStatus.Indexing, _items.Length)
                    : string.Empty;
                _summary.IsVisible = !string.IsNullOrEmpty(_summary.Text);
                int total = indexing.EligibleCount + (indexing.VideoPosters?.WithPoster ?? 0);
                int processed = indexing.IndexedCount + indexing.SkippedCount + (indexing.VideoPosters?.Indexed ?? 0);
                _indexProgress.Maximum = Math.Max(1, total);
                _indexProgress.Value = Math.Clamp(processed, 0, Math.Max(1, total));
                _indexProgress.IsVisible = total > 0;
                SetEmptyText(Texts.T("phash.results.indexingEmpty"));
                _emptyPanel.IsVisible = _items.Length == 0;
                break;

            case SimilarPhotosViewState.Disabled:
                _indexStatus.Text = string.Empty;
                _summary.Text = string.Empty;
                _summary.IsVisible = false;
                _indexProgress.IsVisible = false;
                SetEmptyText(Texts.T(_services.EnableIndexAsync != null ? "phash.results.enableIndexHint" : "phash.results.disabledHint"));
                _emptyPanel.IsVisible = true;
                break;

            case SimilarPhotosViewState.SourceUnavailable:
                _indexStatus.Text = Texts.T("phash.status.sourceUnavailable");
                _summary.Text = string.Empty;
                _summary.IsVisible = false;
                _indexProgress.IsVisible = false;
                SetEmptyText(Texts.T("phash.status.sourceUnavailable"));
                _emptyPanel.IsVisible = true;
                break;

            case SimilarPhotosViewState.NoPoster:
            case SimilarPhotosViewState.VideoPostersDisabled:
                _indexStatus.Text = Texts.T(_state == SimilarPhotosViewState.NoPoster ? "phash.status.noPoster" : "phash.status.videoPostersDisabled");
                _summary.Text = string.Empty;
                _summary.IsVisible = false;
                _indexProgress.IsVisible = false;
                SetEmptyText(_indexStatus.Text);
                _emptyPanel.IsVisible = true;
                break;

            case SimilarPhotosViewState.IndexUnavailable:
                _indexStatus.Text = Texts.T("phash.status.indexUnavailable");
                _summary.Text = string.Empty;
                _summary.IsVisible = false;
                _indexProgress.IsVisible = false;
                SetEmptyText(Texts.T("phash.status.indexUnavailable"));
                _emptyPanel.IsVisible = true;
                break;

            case SimilarPhotosViewState.Withdrawn:
                _indexStatus.Text = Texts.T("phash.status.withdrawn");
                _summary.Text = string.Empty;
                _summary.IsVisible = false;
                _indexProgress.IsVisible = false;
                SetEmptyText(Texts.T("phash.status.withdrawn"));
                _emptyPanel.IsVisible = true;
                break;

            default:
                string statusKey = _state switch
                {
                    SimilarPhotosViewState.SourceUnavailable => "phash.status.sourceUnavailable",
                    SimilarPhotosViewState.IndexUnavailable => "phash.status.indexUnavailable",
                    SimilarPhotosViewState.Withdrawn => "phash.status.withdrawn",
                    _ => "phash.status.failed"
                };
                string message = Texts.T(statusKey);
                // Show the terminal message once in the centered empty state rather than repeating it in the header.
                _indexStatus.Text = string.Empty;
                _indexStatus.IsVisible = false;
                _summary.Text = string.Empty;
                _summary.IsVisible = false;
                _indexProgress.IsVisible = false;
                SetEmptyText(message);
                _emptyPanel.IsVisible = true;
                _rowsPanel.IsVisible = false;
                break;
        }
        if (_lastResult?.VideoPosters is { } coverage)
            _indexStatus.Text += "\n" + Texts.T("phash.status.videoCoverage", coverage.Indexed, coverage.WithPoster, coverage.WithoutPoster);
    }

    private void SetEmptyText(string text) => _emptyPanel.Show(text, _emptyPanel.Action);

    private void ClearRows()
    {
        _presentationRun = null;
        _items = [];
        ClearStage();
        _rowsPanel.ItemsSource = null;
        foreach (SimilarPhotoRowView row in _rows.Values) row.Dispose();
        _rows.Clear();
        _rowsPanel.IsVisible = false;
        UpdateStageLayout();
    }

    private void ReleaseOrDispose(Bitmap bitmap)
    {
        if (_services.ReleaseThumbnail != null) _services.ReleaseThumbnail(bitmap);
        else bitmap.Dispose();
    }

    private void CancelActiveRunTokenOnly()
    {
        CancellationTokenSource? current;
        lock (_sync) current = _activeRunCts;
        if (current == null) return;
        try { current.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private CancellationToken? CancelAndReplaceActiveRun(bool createNew)
    {
        CancellationTokenSource? next = createNew && Volatile.Read(ref _disposed) == 0
            ? CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token)
            : null;
        CancellationTokenSource? previous = null;
        CancellationToken? token = null;
        try
        {
            lock (_sync)
            {
                previous = _activeRunCts;
                if (Volatile.Read(ref _disposed) != 0)
                {
                    _activeRunCts = null;
                }
                else
                {
                    _activeRunCts = next;
                    token = next?.Token;
                    next = null;
                }
            }
        }
        finally
        {
            next?.Dispose();
        }
        if (previous != null)
        {
            try { previous.Cancel(); }
            catch (ObjectDisposedException) { }
            previous.Dispose();
        }
        return token;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (Dispatcher.UIThread.CheckAccess()) _indexUpdates.Stop();
        else Dispatcher.UIThread.Post(_indexUpdates.Stop, DispatcherPriority.Send);
        _actionStatusSource = null;
        if (_languageSubscribed)
        {
            Texts.Changed -= OnLanguageChanged;
            _languageSubscribed = false;
        }
        if (_contentChangedSubscription != null)
        {
            _contentChangedSubscription.Dispose();
            _contentChangedSubscription = null;
        }
        CancelAndReplaceActiveRun(createNew: false);
        _activeRunCts?.Dispose();
        try { _lifetime.Cancel(); }
        catch (ObjectDisposedException) { }
        _lifetime.Dispose();
        if (Dispatcher.UIThread.CheckAccess()) ClearRows();
        else Dispatcher.UIThread.Post(ClearRows, DispatcherPriority.Send);
    }

    private sealed class SimilarPhotoRowView : Border, IDisposable
    {
        private readonly Action<Bitmap>? _releaseBitmap;
        private readonly Image _image = new() { Stretch = Stretch.Uniform };
        private readonly TextBlock _placeholder = new()
        {
            Name = "SimilarPhotoPlaceholder",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Classes = { "workspace-meta" },
            [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.EmptyStateText"),
            IsVisible = false
        };
        private readonly BooruPreviewPresentation _preview;
        private readonly TextBlock _where = new() { Name = "SimilarPhotoWhere", Classes = { "section-title" }, TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _file = new() { Name = "SimilarPhotoFile", Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _metrics = new() { Name = "SimilarPhotoMetrics", Classes = { "workspace-meta", "tnum" }, TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _distance = new() { Name = "SimilarPhotoDistance", Classes = { "workspace-meta", "tnum" }, TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _occurrences = new() { Name = "SimilarPhotoOccurrences", Classes = { "workspace-meta", "tnum" }, TextWrapping = TextWrapping.Wrap };
        private readonly Button _openButton = new() { Name = "SimilarPhotoOpen" };
        private readonly Button _compareButton = new() { Name = "SimilarPhotoCompare" };
        private readonly Button _threadButton = new() { Name = "SimilarPhotoShowInThread" };
#pragma warning disable CA2213 // Dispose calls CancelDecode, which cancels, disposes and clears this source.
        private CancellationTokenSource? _decodeCts;
#pragma warning restore CA2213
        private Bitmap? _bitmap;
        private string? _placeholderKey;
        private PixelSize? _dimensions;
        private bool _dimensionsAttempted;
        private Task _decodeTask = Task.CompletedTask;
        private bool _disposed;

        internal PhotoHashMatch Match { get; }
        internal Bitmap? PreviewBitmap => _bitmap;
        internal bool HasBitmap => _bitmap != null && _image.Source != null;
        internal bool HasDimensions => _dimensions is { Width: > 0, Height: > 0 };
        internal bool DimensionsAttempted => _dimensionsAttempted;
        internal bool IsDecoding => _decodeCts != null;
        internal bool IsDisposed => _disposed;
        internal Task DecodeTask => _decodeTask;
        internal BooruPreviewTreatment PresentedTreatment => _preview.Treatment;

        internal SimilarPhotoRowView(
            PhotoHashMatch match,
            Action<Bitmap>? releaseBitmap,
            bool canOpen,
            bool canCompare,
            bool canShowInThread,
            Func<Task> open,
            Func<Task> compare,
            Func<Task> showInThread,
            Func<bool> canRevealPreview,
            Func<Task<bool>> authorizeReveal)
        {
            Match = match;
            _releaseBitmap = releaseBitmap;
            Name = "SimilarPhotoRow";
            Classes.Add("workspace-card");
            AutomationProperties.SetAutomationId(this, "SimilarPhotoRow");

            _preview = new BooruPreviewPresentation(_image, canRevealPreview, authorizeReveal, shortcutContext: "dialog:similar-photos");
            Border thumbnailBox = new()
            {
                IsVisible = match.Entry.Kind != SavedMediaKind.Video,
                Width = ThumbnailSize,
                Height = ThumbnailSize,
                ClipToBounds = true,
                [!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control"),
                [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.LoadingPlaceholder"),
                Child = new Grid { Children = { _preview, _placeholder } }
            };

            CommandBindings.EnsureIconBeforeText(_openButton, "image");
            CommandBindings.EnsureIconBeforeText(_compareButton, "columns");
            CommandBindings.EnsureIconBeforeText(_threadButton, "book-open");
            _openButton.IsEnabled = canOpen;
            _openButton.Click += (_, _) => OpenActions.Start(open, "phash.open");
            _compareButton.IsVisible = canCompare;
            _compareButton.IsEnabled = canCompare;
            _compareButton.Click += (_, _) => OpenActions.Start(compare, "phash.compare");
            _threadButton.IsVisible = canShowInThread;
            _threadButton.IsEnabled = canShowInThread;
            _threadButton.Click += (_, _) => OpenActions.Start(showInThread, "phash.showInThread");

            AutomationProperties.SetAutomationId(_placeholder, _placeholder.Name!);
            AutomationProperties.SetAutomationId(_where, _where.Name!);
            AutomationProperties.SetAutomationId(_file, _file.Name!);
            AutomationProperties.SetAutomationId(_metrics, _metrics.Name!);
            AutomationProperties.SetAutomationId(_distance, _distance.Name!);
            AutomationProperties.SetAutomationId(_occurrences, _occurrences.Name!);
            AutomationProperties.SetAutomationId(_openButton, _openButton.Name!);
            AutomationProperties.SetAutomationId(_compareButton, _compareButton.Name!);
            AutomationProperties.SetAutomationId(_threadButton, _threadButton.Name!);

            WrapPanel actions = new()
            {
                ItemSpacing = WorkspaceMetrics.Space8,
                LineSpacing = WorkspaceMetrics.Space4,
                Children = { _openButton, _compareButton, _threadButton }
            };
            StackPanel details = new()
            {
                Spacing = WorkspaceMetrics.Space4,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _where, _file, _metrics, _distance, _occurrences, actions }
            };
            Grid layout = new()
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                ColumnSpacing = WorkspaceMetrics.Space12,
                Children = { thumbnailBox, details }
            };
            Grid.SetColumn(details, 1);
            Child = layout;
            Localize();
        }

        internal CancellationToken BeginDecode(CancellationToken parentToken, bool loadingThumbnail)
        {
            CancelDecode();
            _decodeCts = CancellationTokenSource.CreateLinkedTokenSource(parentToken);
            if (loadingThumbnail && _bitmap == null)
            {
                _placeholderKey = "archive.loadingThumbnail";
                _placeholder.Text = Texts.T(_placeholderKey);
                _placeholder.IsVisible = true;
            }
            return _decodeCts.Token;
        }

        internal void SetDecodeTask(Task task) => _decodeTask = task;

        internal void EndDecode(CancellationToken token)
        {
            if (_decodeCts != null && _decodeCts.Token == token)
            {
                _decodeCts.Dispose();
                _decodeCts = null;
            }
        }

        internal void SetBitmap(Bitmap bitmap, BooruPreviewTreatment treatment)
        {
            if (_disposed)
            {
                if (_releaseBitmap != null) _releaseBitmap(bitmap);
                else bitmap.Dispose();
                return;
            }
            ClearBitmap();
            _bitmap = bitmap;
            _preview.SetTreatment(treatment, resetReveal: false);
            _image.Source = bitmap;
            _placeholderKey = null;
            _placeholder.Text = string.Empty;
            _placeholder.IsVisible = false;
        }

        internal void ShowPreviewUnavailable()
        {
            if (_disposed || _bitmap != null) return;
            _placeholderKey = "archive.previewUnavailable";
            _placeholder.Text = Texts.T(_placeholderKey);
            _placeholder.IsVisible = true;
        }

        internal void SetDimensions(PixelSize? dimensions)
        {
            if (_disposed) return;
            _dimensionsAttempted = true;
            _dimensions = dimensions is { Width: > 0, Height: > 0 } dim ? dim : null;
            UpdateMetrics();
        }

        internal void ApplyPreviewTreatment(BooruPreviewTreatment treatment, bool resetReveal)
        {
            _preview.SetTreatment(treatment, resetReveal);
            if (treatment == BooruPreviewTreatment.Hide)
            {
                CancelDecode();
                ClearBitmap();
                _placeholderKey = null;
                _placeholder.Text = string.Empty;
                _placeholder.IsVisible = false;
                _dimensions = null;
                _dimensionsAttempted = false;
                UpdateMetrics();
            }
        }

        internal void Localize()
        {
            _where.Text = SimilarPhotoFormatting.LocationText(Match.Entry);
            _file.Text = SimilarPhotoFormatting.FileText(Match.Entry);
            _distance.Text = SimilarPhotoFormatting.DistanceText(Match.Distance);
            _occurrences.IsVisible = Match.OccurrenceCount > 1;
            _occurrences.Text = Match.OccurrenceCount > 1
                ? Texts.Count("phash.match.occurrences", Match.OccurrenceCount)
                : string.Empty;
            _placeholder.Text = _placeholderKey is { } placeholderKey ? Texts.T(placeholderKey) : string.Empty;
            string openLabel = Texts.T("phash.action.open");
            string compareLabel = Texts.T("phash.action.compare");
            string threadLabel = Texts.T("media.showInThread");
            _openButton.Content = openLabel;
            AutomationProperties.SetName(_openButton, MediaOccurrencesWindow.ShowName(openLabel, _where.Text));
            _compareButton.Content = compareLabel;
            AutomationProperties.SetName(_compareButton, MediaOccurrencesWindow.ShowName(compareLabel, _where.Text));
            _threadButton.Content = threadLabel;
            AutomationProperties.SetName(_threadButton, MediaOccurrencesWindow.ShowName(threadLabel, _where.Text));
            UpdateMetrics();
            _preview.SetTreatment(_preview.Treatment, resetReveal: false);
        }

        private void UpdateMetrics()
        {
            string metrics = SimilarPhotoFormatting.MetricsText(Match.Entry, _dimensions);
            _metrics.Text = metrics;
            _metrics.IsVisible = metrics.Length > 0;
            string description = string.Join(Environment.NewLine,
                new[] { _where.Text, _file.Text, _metrics.Text, _distance.Text, _occurrences.Text }
                    .Where(part => !string.IsNullOrEmpty(part)));
            AutomationProperties.SetName(this, description);
        }

        private void CancelDecode()
        {
            if (_decodeCts != null)
            {
                try { _decodeCts.Cancel(); }
                catch (ObjectDisposedException) { }
                _decodeCts.Dispose();
                _decodeCts = null;
            }
        }

        private void ClearBitmap()
        {
            _image.Source = null;
            if (_bitmap != null)
            {
                if (_releaseBitmap != null) _releaseBitmap(_bitmap);
                else _bitmap.Dispose();
                _bitmap = null;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _placeholderKey = null;
            CancelDecode();
            ClearBitmap();
            _bitmap?.Dispose();
            _preview.SetTreatment(BooruPreviewTreatment.Show, resetReveal: true);
        }
    }
}
