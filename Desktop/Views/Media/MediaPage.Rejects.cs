using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;

namespace MeowChan;

// Q3-B review filter ("Marked only") and single-target deletion-mark menu action on the Media page.
// Stored outside MediaFilterTerm / MediaCollectionStore so existing profile formats stay untouched;
// applied to matching occurrences before MediaLibraryGrouping merges identical-byte files.
public sealed partial class MediaPage
{
    private readonly CheckBox _rejectsOnlyCheck = new() { Name = "MediaRejectsOnly", IsVisible = false };
    private readonly ToggleButton _rejectsFilterToggle = new()
    {
        Name = "MediaRejectsFilter",
        IsVisible = false,
        VerticalAlignment = VerticalAlignment.Center,
        MinHeight = WorkspaceMetrics.InputHeight,
        Classes = { "bar-flat", "toolbar-toggle" }
    };
    private static readonly MediaContentBoundary NonProviderRejectBoundary = new(null, null);
    private bool _rejectsOnly;
    private long? _knownRejectRevision;
    private int _rejectsLoadInFlight;
    private Task _rejectsLoadTask = Task.CompletedTask;

    internal Task RejectsLoadTaskForTests => _rejectsLoadTask;

    /// <summary>How many realized tiles had their deletion-mark badge refreshed on the last update (tests: only realized tiles are touched).</summary>
    internal int RejectBadgeRefreshes { get; private set; }

    /// <summary>Current published revision of the deletion-mark store; null while unloaded or unreadable.</summary>
    internal Func<long?>? ReadMediaRejectRevision { get; set; }

    /// <summary>Loads deletion marks off the UI thread. Throws on corrupt, newer or unreadable store data.</summary>
    internal Func<CancellationToken, Task<long>>? LoadMediaRejectsAsync { get; set; }

    /// <summary>Checks whether <paramref name="entry"/> is marked under the presentation's content boundary.</summary>
    internal Func<MediaLibraryEntry, MediaContentBoundary, bool>? IsMediaRejected { get; set; }

    /// <summary>Persists a deletion-mark change for one stable original while the caller's guard stays current.</summary>
    internal Func<MediaLibraryEntry, bool, Func<bool>, Task>? SetMediaRejectedAsync { get; set; }

    /// <summary>Notifies badge or test observers when the deletion-mark revision changed without rebuilding the archive index.</summary>
    internal Action? MediaRejectsRefreshed { get; set; }

    internal bool RejectsOnly => _rejectsOnly;
    internal CheckBox RejectsOnlyCheck => _rejectsOnlyCheck;
    internal ToggleButton RejectsFilterToggle => _rejectsFilterToggle;

    private bool RejectsWired => ReadMediaRejectRevision != null && LoadMediaRejectsAsync != null && IsMediaRejected != null;

    internal void AttachMediaRejects(
        Func<long?> readRevision,
        Func<CancellationToken, Task<long>> loadAsync,
        Func<MediaLibraryEntry, MediaContentBoundary, bool> isRejected,
        Func<MediaLibraryEntry, bool, Func<bool>, Task> setRejectedAsync)
    {
        ReadMediaRejectRevision = readRevision ?? throw new ArgumentNullException(nameof(readRevision));
        LoadMediaRejectsAsync = loadAsync ?? throw new ArgumentNullException(nameof(loadAsync));
        IsMediaRejected = isRejected ?? throw new ArgumentNullException(nameof(isRejected));
        SetMediaRejectedAsync = setRejectedAsync ?? throw new ArgumentNullException(nameof(setRejectedAsync));
        _knownRejectRevision = readRevision();
        LocalizeRejects();
        RefreshWorkView();
        EnsureMediaRejectsLoaded();
    }

    internal void SetRejectsOnly(bool enabled)
    {
        if (_lifetime.IsCancellationRequested) return;
        if (_rejectsOnly == enabled)
        {
            SyncRejectControls();
            return;
        }
        _rejectsOnly = enabled;
        SyncRejectControls();
        FilterEdited();
    }

    /// <summary>
    /// Q3-C: reads whether <paramref name="entry"/> is persistently marked for deletion from the published in-memory index
    /// without touching the disk. For Booru entries, uses the already-evaluated presentation boundary and fails closed while a
    /// boundary refresh is pending so no file I/O runs on the UI thread.
    /// <para>Astra review UIX-13: the session's lookup resolves the entry's identity itself, once per ask, and answers "no" for an entry
    /// without one. The page projects no key of its own for a pre-check (it did, and the lookup projected a second one on every refresh of
    /// every realized tile). A tile asks here once per bind and again when the page reports a change (RefreshRejectBadges); an unchanged
    /// badge refresh asks nothing.</para>
    /// </summary>
    internal bool IsEntryRejected(MediaLibraryEntry entry)
    {
        if (_lifetime.IsCancellationRequested || !RejectsWired || ReadMediaRejectRevision!() == null)
            return false;
        bool isBooru = entry.BooruPostId != null || BooruMediaIdentity.IsBooruThread(entry.Thread);
        MediaContentBoundary? boundary = isBooru
            ? (_presentIndex is { Boundary: { } present, NeedsBoundaryRead: false } ? present : null)
            : NonProviderRejectBoundary;
        return boundary != null && IsMediaRejected!(entry, boundary);
    }

    internal void RefreshMediaRejects(bool forceReload = false)
    {
        if (_lifetime.IsCancellationRequested) return;
        long? currentRevision = ReadMediaRejectRevision?.Invoke();
        bool changed = forceReload || currentRevision != _knownRejectRevision;
        _knownRejectRevision = currentRevision;
        SyncRejectControlsVisibility();
        if (!changed) return;
        InvalidateSharedMediaMenu();
        RefreshRejectBadges();
        if (_rejectsOnly && _snapshot != null) Present(keepView: true);
        MediaRejectsRefreshed?.Invoke();
    }

    // Only the realized containers (visible window + panel overscan): a mark change never rebuilds the archive or walks all rows.
    private void RefreshRejectBadges()
    {
        int touched = 0;
        foreach (Control container in _grid.GetRealizedContainers())
            if (container is ContentControl { Presenter.Child: MediaLibraryTileView tile }) { tile.RefreshRejectBadge(); touched++; }
        RejectBadgeRefreshes = touched;
    }

    private void InitializeRejectsFilter()
    {
        AutomationProperties.SetAutomationId(_rejectsOnlyCheck, _rejectsOnlyCheck.Name);
        AddFlagCell(_rejectsOnlyCheck);
        _rejectsOnlyCheck.IsCheckedChanged += (_, _) =>
        {
            if (!_localizing) SetRejectsOnly(_rejectsOnlyCheck.IsChecked == true);
        };
    }

    private void AttachRejectsToolbarControl(StackPanel query)
    {
        AutomationProperties.SetAutomationId(_rejectsFilterToggle, _rejectsFilterToggle.Name);
        _rejectsFilterToggle.IsCheckedChanged += (_, _) =>
        {
            if (!_localizing) SetRejectsOnly(_rejectsFilterToggle.IsChecked == true);
        };
        query.Children.Add(_rejectsFilterToggle);
    }

    private void ResetRejectsFilterState() => _rejectsOnly = false;

    private void SyncRejectControls()
    {
        bool localizing = _localizing;
        _localizing = true;
        try
        {
            _rejectsOnlyCheck.IsChecked = _rejectsOnly;
            _rejectsFilterToggle.IsChecked = _rejectsOnly;
        }
        finally { _localizing = localizing; }
        SyncRejectControlsVisibility();
    }

    private void SyncRejectControlsVisibility()
    {
        _rejectsOnlyCheck.IsVisible = RejectsWired;
        if (!RejectsWired) _rejectsFilterToggle.IsVisible = false;
    }

    private void UpdateRejectsToolbarVisibility() =>
        _rejectsFilterToggle.IsVisible = RejectsWired && _toolbarLevel == MediaToolbarLayout.Level.Wide;

    private void LocalizeRejects()
    {
        string label = Texts.T("gallery.deleteMark.filter.only");
        string hint = Texts.T("gallery.deleteMark.filter.hint");
        _rejectsOnlyCheck.Content = label;
        AutomationProperties.SetName(_rejectsOnlyCheck, label);
        AutomationProperties.SetHelpText(_rejectsOnlyCheck, hint);
        ToolTip.SetTip(_rejectsOnlyCheck, hint);
        _rejectsFilterToggle.Content = label;
        CommandBindings.EnsureIconBeforeText(_rejectsFilterToggle, MediaRejectMenu.Icon);
        AutomationProperties.SetName(_rejectsFilterToggle, label);
        AutomationProperties.SetHelpText(_rejectsFilterToggle, hint);
        ToolTip.SetTip(_rejectsFilterToggle, hint);
        SyncRejectControls();
        RefreshRejectBadges();
    }

    private bool IsOnlyRejectsFilterActive() =>
        _rejectsOnly && _terms.Count == 0 && !MediaLibraryFilter.HasText(_nameFilter.Text) && _scopedAlbum is null;

    private MediaContentBoundary CaptureRejectBoundary() => new(_contentProfile?.Filter, ReadBooruCatalog);

    private void EnsureMediaRejectsLoaded()
    {
        if (_lifetime.IsCancellationRequested || !RejectsWired || ReadMediaRejectRevision!() != null
            || Interlocked.Exchange(ref _rejectsLoadInFlight, 1) == 1) return;
        _rejectsLoadTask = LoadMediaRejectsInBackgroundAsync();
    }

    private async Task LoadMediaRejectsInBackgroundAsync()
    {
        try
        {
            if (LoadMediaRejectsAsync is not { } load) return;
            await load(_lifetime).ConfigureAwait(false);
            if (!_lifetime.IsCancellationRequested)
                Dispatcher.UIThread.Post(() => RefreshMediaRejects());
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException or OperationCanceledException)
        {
            // Leave revision null; the review filter and context action refuse explicitly.
        }
        finally
        {
            Interlocked.Exchange(ref _rejectsLoadInFlight, 0);
        }
    }

    private void RetryRejectsFilter()
    {
        _filterRetry.IsEnabled = false;
        Present();
    }

    private void AddMediaRejectMenuItem(List<Control> context, MediaMenuSession session, MediaLibraryEntry entry,
        bool several, Func<Func<Task>, Task> run)
    {
        if (!RejectsWired || SetMediaRejectedAsync == null || MediaRejectStore.KeyOf(entry) == null) return;
        MediaContentBoundary boundary = _presentIndex?.Boundary ?? CaptureRejectBoundary();
        if (!boundary.Allows(entry)) return;
        long? revision = ReadMediaRejectRevision!();
        if (revision == null) EnsureMediaRejectsLoaded();
        bool? marked = revision == null ? null : IsMediaRejected!(entry, boundary);
        MediaRejectMenuChoice choice = MediaRejectMenu.Evaluate(entry, marked, several, wired: true);
        if (MediaRejectMenu.BuildMenuItem(session, choice,
                () => SetMediaRejectedAsync!(entry, !choice.Marked, () => session.IsCurrent),
                () => _building == null && SetMediaRejectedAsync != null, run) is { } item)
            context.Add(item);
    }
}
