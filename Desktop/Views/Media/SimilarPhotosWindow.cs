using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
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
    Func<MediaLibraryEntry, long, CancellationToken, Task<PixelSize?>>? ReadDimensionsAsync = null,
    Func<MediaLibraryEntry, long, CancellationToken, Task>? CompareEntryAsync = null);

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

    internal static string IndexStatusText(PhotoHashSearchStatus status, int indexedCount, int eligibleCount) => status switch
    {
        PhotoHashSearchStatus.Ready => Texts.T("phash.status.ready", indexedCount, eligibleCount),
        PhotoHashSearchStatus.Indexing => Texts.T("phash.status.indexing", indexedCount, eligibleCount),
        PhotoHashSearchStatus.Disabled => Texts.T("phash.status.disabled"),
        PhotoHashSearchStatus.SourceUnavailable => Texts.T("phash.status.sourceUnavailable"),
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
        string thread = string.IsNullOrWhiteSpace(entry.ThreadTitle) ? "#" + entry.Thread.Thread : entry.ThreadTitle;
        return Texts.T("media.filter.boardOfSource", entry.Thread.Board, entry.Thread.Source) + " · " + thread;
    }

    internal static string FileText(MediaLibraryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        bool catalog = entry.IsCatalogMedium;
        return string.Join(" · ", new[]
        {
            entry.Name ?? entry.MediaId ?? entry.AssetId ?? string.Empty,
            catalog ? string.Empty : entry.PostId == null ? Texts.T("media.tile.unassigned") : "#" + entry.PostId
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
    private const double ThumbnailSize = 80;

    private readonly SimilarPhotosServices _services;
    private readonly object _sync = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _thumbnailGate = new(4, 4);
    private readonly List<SimilarPhotoRowView> _rows = new();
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

    private readonly TextBlock _indexStatus = new()
    {
        Name = "SimilarPhotosIndexStatus",
        Classes = { "workspace-meta" },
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
        TextWrapping = TextWrapping.Wrap
    };
    private readonly TextBlock _emptyMessage = new()
    {
        Name = "SimilarPhotosEmptyMessage",
        Classes = { "workspace-meta" },
        TextWrapping = TextWrapping.Wrap,
        HorizontalAlignment = HorizontalAlignment.Center,
        TextAlignment = TextAlignment.Center,
        MaxWidth = 480
    };
    private readonly Button _disabledSettingsButton = new()
    {
        Name = "SimilarPhotosOpenSettings",
        Classes = { "primary" },
        HorizontalAlignment = HorizontalAlignment.Center,
        IsVisible = false
    };
    private readonly StackPanel _emptyPanel;
    private readonly StackPanel _rowsPanel = new()
    {
        Name = "SimilarPhotosRows",
        Spacing = WorkspaceMetrics.Space8,
        Margin = new Thickness(WorkspaceMetrics.Space16, 0, WorkspaceMetrics.Space16, WorkspaceMetrics.Space16)
    };
    private readonly Button _refreshButton = new() { Name = "SimilarPhotosRefresh" };
    private readonly Button _settingsButton = new() { Name = "SimilarPhotosSettings" };
    private readonly Button _closeButton = new() { Name = "SimilarPhotosClose" };
    private readonly TextBlock _actionStatus = new()
    {
        Name = "SimilarPhotosActionStatus",
        Classes = { "workspace-meta" },
        TextWrapping = TextWrapping.Wrap,
        IsVisible = false
    };

    internal SimilarPhotosViewState ViewState => _state;
    internal long? ActiveContentGeneration => _activeGeneration;
    internal int DisplayedRowCount => _rows.Count;
    internal int DecodedPreviewCount => _rows.Count(row => row.HasBitmap);
    internal IReadOnlyList<MediaLibraryEntry> DisplayedEntries => _rows.Select(row => row.Match.Entry).ToArray();
    internal Task ActiveSearchTask => _activeSearchTask;
    internal Task ActiveThumbnailTasks => Task.WhenAll(_rows.Select(row => row.DecodeTask).ToArray());

    internal BooruPreviewTreatment? RowPreviewTreatmentForTests(int index) =>
        index >= 0 && index < _rows.Count ? _rows[index].PresentedTreatment : null;

    internal SimilarPhotosWindow(SimilarPhotosServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _sourceName = _services.SourceName;
        Name = "SimilarPhotosWindow";
        AutomationProperties.SetAutomationId(this, Name);
        DialogWindow.Configure(this, DialogSize.L, modal: false);

        AutomationProperties.SetAutomationId(_indexStatus, _indexStatus.Name!);
        AutomationProperties.SetLiveSetting(_indexStatus, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(_indexProgress, _indexProgress.Name!);
        AutomationProperties.SetAutomationId(_summary, _summary.Name!);
        AutomationProperties.SetLiveSetting(_summary, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(_emptyMessage, _emptyMessage.Name!);
        AutomationProperties.SetAutomationId(_disabledSettingsButton, _disabledSettingsButton.Name!);
        AutomationProperties.SetAutomationId(_rowsPanel, _rowsPanel.Name!);
        AutomationProperties.SetAutomationId(_refreshButton, _refreshButton.Name!);
        AutomationProperties.SetAutomationId(_settingsButton, _settingsButton.Name!);
        AutomationProperties.SetAutomationId(_closeButton, _closeButton.Name!);
        AutomationProperties.SetAutomationId(_actionStatus, _actionStatus.Name!);
        AutomationProperties.SetLiveSetting(_actionStatus, AutomationLiveSetting.Polite);

        CommandBindings.EnsureIconBeforeText(_refreshButton, "refresh-cw");
        CommandBindings.EnsureIconBeforeText(_settingsButton, "settings");
        CommandBindings.EnsureIconBeforeText(_disabledSettingsButton, "settings");

        _refreshButton.Click += (_, _) => StartSearch();
        _settingsButton.Click += (_, _) => _services.OpenSettings?.Invoke();
        _disabledSettingsButton.Click += (_, _) => _services.OpenSettings?.Invoke();
        _closeButton.Click += (_, _) => Close();
        _settingsButton.IsVisible = _services.OpenSettings != null;

        _emptyPanel = new StackPanel
        {
            Name = "SimilarPhotosEmptyPanel",
            Spacing = WorkspaceMetrics.Space12,
            Margin = new Thickness(WorkspaceMetrics.Space16, WorkspaceMetrics.Space16),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
            Children = { _emptyMessage, _disabledSettingsButton }
        };
        AutomationProperties.SetAutomationId(_emptyPanel, _emptyPanel.Name!);

        StackPanel header = new()
        {
            Spacing = WorkspaceMetrics.Space4,
            Children = { _indexStatus, _indexProgress, _summary }
        };
        StackPanel body = new()
        {
            Spacing = WorkspaceMetrics.Space8,
            Children = { _emptyPanel, _rowsPanel }
        };
        List<Control> leading = new() { _refreshButton };
        if (_services.OpenSettings != null) leading.Add(_settingsButton);
        Control footer = DialogFooter.Build(_closeButton, status: _actionStatus, leading: leading);

        DialogWindow.Frame(this, DialogFrame.Build(header, body, footer), modal: false);
        DialogEscape.Attach(this);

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

    /// <summary>Starts or restarts the similarity search under the current content generation.</summary>
    internal Task StartSearch()
    {
        if (Volatile.Read(ref _disposed) != 0) return Task.CompletedTask;
        Task run = OpenActions.StartObserved(RunSearchAsync, "phash.search");
        _activeSearchTask = run;
        return run;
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
        if (Volatile.Read(ref _disposed) != 0 || _activeGeneration is not { } generation) return;
        if (generation != _services.ReadContentGeneration())
        {
            WithdrawDisplayedResults();
            return;
        }
        CancellationToken token;
        lock (_sync)
        {
            if (_activeRunCts == null || _activeRunCts.IsCancellationRequested) return;
            token = _activeRunCts.Token;
        }
        long revision = _searchRevision;
        long revocation = Volatile.Read(ref _revocationVersion);
        foreach (SimilarPhotoRowView row in _rows.ToArray())
        {
            if (_services.AllowsEntry?.Invoke(row.Match.Entry) == false)
            {
                WithdrawDisplayedResults();
                return;
            }
            BooruPreviewTreatment treatment = TreatmentFor(row.Match.Entry);
            row.ApplyPreviewTreatment(treatment, resetReveal: true);
            if (treatment != BooruPreviewTreatment.Hide && NeedsRowLoad(row) && !row.IsDecoding)
                StartRowThumbnailLoad(row, generation, revision, revocation, token);
        }
    }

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
        Volatile.Write(ref _sourceName, null);
        _searchRevision++;
        CancelAndReplaceActiveRun(createNew: false);
        ClearRows();
        _lastResult = null;
        _activeGeneration = null;
        _state = SimilarPhotosViewState.Withdrawn;
        _actionStatus.IsVisible = false;
        _actionStatus.Text = string.Empty;
        UpdateWindowTitle();
        ApplyStateText();
    }

    private async Task RunSearchAsync()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        long revision = ++_searchRevision;
        long revocation = Volatile.Read(ref _revocationVersion);
        long expectedGeneration = _services.ReadContentGeneration();
        if (CancelAndReplaceActiveRun(createNew: true) is not { } token) return;

        ClearRows();
        _lastResult = null;
        _activeGeneration = expectedGeneration;
        _state = SimilarPhotosViewState.Searching;
        _actionStatus.IsVisible = false;
        _actionStatus.Text = string.Empty;
        ApplyStateText();

        try
        {
            PhotoHashSearchResult result = await _services.SearchAsync(token);
            if (!IsRunCurrent(revision, revocation, expectedGeneration, token))
                return;
            if (result.ContentGeneration != expectedGeneration || result.ContentGeneration != _services.ReadContentGeneration())
            {
                WithdrawDisplayedResults();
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
                PhotoHashSearchStatus.IndexUnavailable => SimilarPhotosViewState.IndexUnavailable,
                _ => SimilarPhotosViewState.Failed
            };
            if (result.Status == PhotoHashSearchStatus.SourceUnavailable)
            {
                Volatile.Write(ref _sourceName, null);
                UpdateWindowTitle();
            }

            if (result.Status is PhotoHashSearchStatus.Ready or PhotoHashSearchStatus.Indexing && result.Matches.Count > 0)
            {
                foreach (PhotoHashMatch match in result.Matches)
                {
                    if (!IsRunCurrent(revision, revocation, result.ContentGeneration, token))
                    {
                        WithdrawDisplayedResults();
                        return;
                    }
                    if (_services.AllowsEntry?.Invoke(match.Entry) == false) continue;

                    BooruPreviewTreatment treatment = TreatmentFor(match.Entry);
                    SimilarPhotoRowView? created = new(
                        match,
                        _services.ReleaseThumbnail,
                        canOpen: _services.OpenEntryAsync != null,
                        canCompare: _services.CompareEntryAsync != null,
                        canShowInThread: !match.Entry.IsCatalogMedium && match.Entry.PostId != null && _services.ShowInThreadAsync != null,
                        open: () => OpenMatchAsync(match.Entry, result.ContentGeneration, revision, revocation, token),
                        compare: () => CompareMatchAsync(match.Entry, result.ContentGeneration, revision, revocation, token),
                        showInThread: () => ShowMatchInThreadAsync(match.Entry, result.ContentGeneration, revision, revocation, token),
                        canRevealPreview: () => IsRunCurrent(revision, revocation, result.ContentGeneration, token)
                            && _services.AllowsEntry?.Invoke(match.Entry) != false
                            && TreatmentFor(match.Entry) == BooruPreviewTreatment.Blur);
                    try
                    {
                        created.ApplyPreviewTreatment(treatment, resetReveal: true);
                        _rows.Add(created);
                        SimilarPhotoRowView row = created;
                        created = null;
                        _rowsPanel.Children.Add(row);
                        if (treatment != BooruPreviewTreatment.Hide && NeedsRowLoad(row))
                            StartRowThumbnailLoad(row, result.ContentGeneration, revision, revocation, token);
                    }
                    finally
                    {
                        created?.Dispose();
                    }
                }
            }

            ApplyStateText();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
        {
            if (Volatile.Read(ref _disposed) == 0 && revision == _searchRevision && _state == SimilarPhotosViewState.Searching)
                WithdrawDisplayedResults();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException)
        {
            if (!IsRunCurrent(revision, revocation, expectedGeneration, token)) return;
            ClearRows();
            _lastResult = null;
            _state = SimilarPhotosViewState.Failed;
            ApplyStateText();
        }
    }

    private bool NeedsRowLoad(SimilarPhotoRowView row) =>
        (_services.DecodeThumbnailAsync != null && !row.HasBitmap)
        || (_services.ReadDimensionsAsync != null && !row.HasDimensions && !row.DimensionsAttempted);

    private void StartRowThumbnailLoad(SimilarPhotoRowView row, long expectedGeneration, long revision, long revocation, CancellationToken runToken)
    {
        if (!NeedsRowLoad(row) || Volatile.Read(ref _disposed) != 0) return;
        bool loadThumbnail = _services.DecodeThumbnailAsync != null && !row.HasBitmap;
        CancellationToken decodeToken = row.BeginDecode(runToken, loadThumbnail);
        row.SetDecodeTask(OpenActions.StartObserved(
            () => LoadRowThumbnailAsync(row, expectedGeneration, revision, revocation, decodeToken),
            "phash.thumbnail"));
    }

    private async Task LoadRowThumbnailAsync(SimilarPhotoRowView row, long expectedGeneration, long revision, long revocation, CancellationToken token)
    {
        MediaLibraryEntry entry = row.Match.Entry;
        Func<MediaLibraryEntry, long, CancellationToken, Task<Bitmap?>>? decode = _services.DecodeThumbnailAsync;
        Func<MediaLibraryEntry, long, CancellationToken, Task<PixelSize?>>? readDimensions = _services.ReadDimensionsAsync;
        if (decode == null && readDimensions == null) return;
        if (!CanDecodeEntry(entry, expectedGeneration, revision, revocation, token)) return;

        bool acquired = false;
        Bitmap? bitmap = null;
        try
        {
            await _thumbnailGate.WaitAsync(token);
            acquired = true;
            if (!CanDecodeEntry(entry, expectedGeneration, revision, revocation, token)) return;

            if (decode != null && !row.HasBitmap)
            {
                try
                {
                    bitmap = await decode(entry, expectedGeneration, token);
                    if (bitmap == null)
                    {
                        if (IsRunCurrent(revision, revocation, expectedGeneration, token) && !row.IsDisposed)
                            row.ShowPreviewUnavailable();
                    }
                    else
                    {
                        if (!CanDecodeEntry(entry, expectedGeneration, revision, revocation, token) || row.IsDisposed)
                            return;

                        BooruPreviewTreatment treatment = TreatmentFor(entry);
                        if (treatment == BooruPreviewTreatment.Hide)
                        {
                            row.ApplyPreviewTreatment(treatment, resetReveal: true);
                            return;
                        }

                        row.SetBitmap(bitmap, treatment);
                        bitmap = null;
                    }
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException)
                {
                    if (IsRunCurrent(revision, revocation, expectedGeneration, token) && !row.IsDisposed)
                        row.ShowPreviewUnavailable();
                }
            }

            if (readDimensions != null && !row.HasDimensions && !row.DimensionsAttempted)
            {
                if (!CanDecodeEntry(entry, expectedGeneration, revision, revocation, token) || row.IsDisposed)
                    return;

                PixelSize? dimensions = await readDimensions(entry, expectedGeneration, token);
                if (!CanDecodeEntry(entry, expectedGeneration, revision, revocation, token) || row.IsDisposed)
                    return;

                BooruPreviewTreatment treatment = TreatmentFor(entry);
                if (treatment == BooruPreviewTreatment.Hide)
                {
                    row.ApplyPreviewTreatment(treatment, resetReveal: true);
                    return;
                }

                row.SetDimensions(dimensions);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
        {
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException)
        {
            if (decode != null && !row.HasBitmap && IsRunCurrent(revision, revocation, expectedGeneration, token) && !row.IsDisposed)
                row.ShowPreviewUnavailable();
        }
        finally
        {
            if (bitmap != null)
            {
                ReleaseOrDispose(bitmap);
                bitmap = null;
            }
            if (acquired)
            {
                try { _thumbnailGate.Release(); }
                catch (ObjectDisposedException) { }
            }
            if (!row.IsDisposed) row.EndDecode(token);
        }
    }

    private bool CanDecodeEntry(MediaLibraryEntry entry, long expectedGeneration, long revision, long revocation, CancellationToken token) =>
        IsRunCurrent(revision, revocation, expectedGeneration, token)
        && _services.AllowsEntry?.Invoke(entry) != false
        && TreatmentFor(entry) != BooruPreviewTreatment.Hide;

    private bool IsRunCurrent(long revision, long revocation, long expectedGeneration, CancellationToken token) =>
        Volatile.Read(ref _disposed) == 0
        && !token.IsCancellationRequested
        && revision == _searchRevision
        && revocation == Volatile.Read(ref _revocationVersion)
        && expectedGeneration == _services.ReadContentGeneration();

    private BooruPreviewTreatment TreatmentFor(MediaLibraryEntry entry) =>
        _services.PreviewTreatment?.Invoke(entry) ?? BooruPreviewTreatment.Show;

    private Task OpenMatchAsync(MediaLibraryEntry entry, long expectedGeneration, long revision, long revocation, CancellationToken token) =>
        RunRowActionAsync(entry, expectedGeneration, revision, revocation, token, _services.OpenEntryAsync);

    private Task CompareMatchAsync(MediaLibraryEntry entry, long expectedGeneration, long revision, long revocation, CancellationToken token) =>
        RunRowActionAsync(entry, expectedGeneration, revision, revocation, token, _services.CompareEntryAsync);

    private Task ShowMatchInThreadAsync(MediaLibraryEntry entry, long expectedGeneration, long revision, long revocation, CancellationToken token) =>
        RunRowActionAsync(entry, expectedGeneration, revision, revocation, token, _services.ShowInThreadAsync);

    private async Task RunRowActionAsync(MediaLibraryEntry entry, long expectedGeneration, long revision, long revocation,
        CancellationToken token, Func<MediaLibraryEntry, long, CancellationToken, Task>? action)
    {
        if (action == null || Volatile.Read(ref _disposed) != 0) return;
        if (token.IsCancellationRequested || revision != _searchRevision || revocation != Volatile.Read(ref _revocationVersion)
            || expectedGeneration != _services.ReadContentGeneration() || _services.AllowsEntry?.Invoke(entry) == false)
        {
            WithdrawDisplayedResults();
            ShowActionStatus(Texts.T("phash.action.entryUnavailable"));
            return;
        }
        _actionStatus.IsVisible = false;
        _actionStatus.Text = string.Empty;
        try
        {
            await action(entry, expectedGeneration, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
        {
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            if (Volatile.Read(ref _disposed) == 0) ShowActionStatus(error.Message);
        }
    }

    private void ShowActionStatus(string message)
    {
        _actionStatus.Text = message;
        _actionStatus.IsVisible = !string.IsNullOrWhiteSpace(message);
    }

    private void OnLanguageChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() => { if (Volatile.Read(ref _disposed) == 0) Localize(); });

    private void UpdateWindowTitle()
    {
        string? sourceName = Volatile.Read(ref _sourceName);
        string title = string.IsNullOrWhiteSpace(sourceName)
            ? Texts.T("phash.window.titleUnnamed")
            : Texts.T("phash.window.title", sourceName);
        Title = title;
        AutomationProperties.SetName(this, title);
        AutomationProperties.SetName(_rowsPanel, title);
    }

    private void Localize()
    {
        UpdateWindowTitle();

        _refreshButton.Content = Texts.T("phash.action.refresh");
        AutomationProperties.SetName(_refreshButton, Texts.T("phash.action.refresh"));
        _settingsButton.Content = Texts.T("phash.action.openSettings");
        AutomationProperties.SetName(_settingsButton, Texts.T("phash.action.openSettings"));
        _disabledSettingsButton.Content = Texts.T("phash.action.openSettings");
        AutomationProperties.SetName(_disabledSettingsButton, Texts.T("phash.action.openSettings"));
        _closeButton.Content = Texts.T("action.close");
        AutomationProperties.SetName(_closeButton, Texts.T("action.close"));

        ApplyStateText();
        foreach (SimilarPhotoRowView row in _rows) row.Localize();
    }

    private void ApplyStateText()
    {
        switch (_state)
        {
            case SimilarPhotosViewState.Searching:
                _indexStatus.Text = Texts.T("phash.status.searching");
                _summary.Text = string.Empty;
                _summary.IsVisible = false;
                _indexProgress.IsVisible = false;
                _emptyPanel.IsVisible = false;
                _disabledSettingsButton.IsVisible = false;
                break;

            case SimilarPhotosViewState.Ready when _lastResult is { } ready:
                _indexStatus.Text = SimilarPhotoFormatting.IndexStatusText(PhotoHashSearchStatus.Ready, ready.IndexedCount, ready.EligibleCount);
                _summary.Text = SimilarPhotoFormatting.ResultSummaryText(PhotoHashSearchStatus.Ready, _rows.Count);
                _summary.IsVisible = !string.IsNullOrEmpty(_summary.Text);
                _indexProgress.IsVisible = false;
                _emptyMessage.Text = Texts.T("phash.results.empty");
                _disabledSettingsButton.IsVisible = false;
                _emptyPanel.IsVisible = _rows.Count == 0;
                break;

            case SimilarPhotosViewState.Indexing when _lastResult is { } indexing:
                _indexStatus.Text = SimilarPhotoFormatting.IndexStatusText(PhotoHashSearchStatus.Indexing, indexing.IndexedCount, indexing.EligibleCount);
                _summary.Text = SimilarPhotoFormatting.ResultSummaryText(PhotoHashSearchStatus.Indexing, _rows.Count);
                _summary.IsVisible = !string.IsNullOrEmpty(_summary.Text);
                _indexProgress.Maximum = Math.Max(1, indexing.EligibleCount);
                _indexProgress.Value = Math.Clamp(indexing.IndexedCount, 0, Math.Max(1, indexing.EligibleCount));
                _indexProgress.IsVisible = indexing.EligibleCount > 0;
                _emptyMessage.Text = Texts.T("phash.results.indexingEmpty");
                _disabledSettingsButton.IsVisible = false;
                _emptyPanel.IsVisible = _rows.Count == 0;
                break;

            case SimilarPhotosViewState.Disabled:
                _indexStatus.Text = Texts.T("phash.status.disabled");
                _summary.Text = string.Empty;
                _summary.IsVisible = false;
                _indexProgress.IsVisible = false;
                _emptyMessage.Text = Texts.T("phash.results.disabledHint");
                _disabledSettingsButton.IsVisible = _services.OpenSettings != null;
                _emptyPanel.IsVisible = true;
                break;

            case SimilarPhotosViewState.SourceUnavailable:
                _indexStatus.Text = Texts.T("phash.status.sourceUnavailable");
                _summary.Text = string.Empty;
                _summary.IsVisible = false;
                _indexProgress.IsVisible = false;
                _emptyMessage.Text = Texts.T("phash.status.sourceUnavailable");
                _disabledSettingsButton.IsVisible = false;
                _emptyPanel.IsVisible = true;
                break;

            case SimilarPhotosViewState.IndexUnavailable:
                _indexStatus.Text = Texts.T("phash.status.indexUnavailable");
                _summary.Text = string.Empty;
                _summary.IsVisible = false;
                _indexProgress.IsVisible = false;
                _emptyMessage.Text = Texts.T("phash.status.indexUnavailable");
                _disabledSettingsButton.IsVisible = false;
                _emptyPanel.IsVisible = true;
                break;

            case SimilarPhotosViewState.Withdrawn:
                _indexStatus.Text = Texts.T("phash.status.withdrawn");
                _summary.Text = string.Empty;
                _summary.IsVisible = false;
                _indexProgress.IsVisible = false;
                _emptyMessage.Text = Texts.T("phash.status.withdrawn");
                _disabledSettingsButton.IsVisible = false;
                _emptyPanel.IsVisible = true;
                break;

            default:
                _indexStatus.Text = Texts.T("phash.status.failed");
                _summary.Text = string.Empty;
                _summary.IsVisible = false;
                _indexProgress.IsVisible = false;
                _emptyMessage.Text = Texts.T("phash.status.failed");
                _disabledSettingsButton.IsVisible = false;
                _emptyPanel.IsVisible = true;
                break;
        }
    }

    private void ClearRows()
    {
        foreach (SimilarPhotoRowView row in _rows) row.Dispose();
        _rows.Clear();
        _rowsPanel.Children.Clear();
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
        else
        {
            foreach (SimilarPhotoRowView row in _rows) row.Dispose();
            _rows.Clear();
        }
        _thumbnailGate.Dispose();
    }

    private sealed class SimilarPhotoRowView : Border, IDisposable
    {
        private readonly Action<Bitmap>? _releaseBitmap;
        private readonly Image _image = new() { Stretch = Stretch.Uniform };
        private readonly TextBlock _placeholder = new()
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Classes = { "workspace-meta" },
            IsVisible = false
        };
        private readonly BooruPreviewPresentation _preview;
        private readonly TextBlock _where = new() { Name = "SimilarPhotoWhere", Classes = { "section-title" }, TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _file = new() { Name = "SimilarPhotoFile", Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _metrics = new() { Name = "SimilarPhotoMetrics", Classes = { "workspace-meta", "tnum" }, TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _distance = new() { Name = "SimilarPhotoDistance", Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _occurrences = new() { Name = "SimilarPhotoOccurrences", Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap };
        private readonly Button _openButton = new() { Name = "SimilarPhotoOpen" };
        private readonly Button _compareButton = new() { Name = "SimilarPhotoCompare" };
        private readonly Button _threadButton = new() { Name = "SimilarPhotoShowInThread" };
#pragma warning disable CA2213 // Dispose calls CancelDecode, which cancels, disposes and clears this source.
        private CancellationTokenSource? _decodeCts;
#pragma warning restore CA2213
        private Bitmap? _bitmap;
        private PixelSize? _dimensions;
        private bool _dimensionsAttempted;
        private Task _decodeTask = Task.CompletedTask;
        private bool _disposed;

        internal PhotoHashMatch Match { get; }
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
            Func<bool> canRevealPreview)
        {
            Match = match;
            _releaseBitmap = releaseBitmap;
            Name = "SimilarPhotoRow";
            Classes.Add("workspace-card");
            AutomationProperties.SetAutomationId(this, "SimilarPhotoRow");

            _preview = new BooruPreviewPresentation(_image, canRevealPreview);
            Border thumbnailBox = new()
            {
                Width = ThumbnailSize,
                Height = ThumbnailSize,
                ClipToBounds = true,
                CornerRadius = new CornerRadius(5),
                [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Background"),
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
                _placeholder.Text = Texts.T("archive.loadingThumbnail");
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
            _image.Source = bitmap;
            _placeholder.IsVisible = false;
            _preview.SetTreatment(treatment, resetReveal: false);
        }

        internal void ShowPreviewUnavailable()
        {
            if (_disposed || _bitmap != null) return;
            _placeholder.Text = Texts.T("archive.previewUnavailable");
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
            CancelDecode();
            ClearBitmap();
            _bitmap?.Dispose();
            _preview.SetTreatment(BooruPreviewTreatment.Show, resetReveal: true);
        }
    }
}
