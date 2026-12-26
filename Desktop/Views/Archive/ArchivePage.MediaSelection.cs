using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.WorkViews;
using MeowChan.Diagnostics;
using MeowChan.Favorites;
using MeowChan.Gallery;

namespace MeowChan;

// Multi-select in the Media tab of a thread (list and tiles): the list's own Ctrl/Cmd+click, Shift+click and Shift+arrows, plus
// Ctrl/Cmd+A and Esc. The selection feeds the same actions as the media page: "Tag together" (MediaSelectionTagDialog), the selection as
// a gallery and "Export originals". The file menu and the shortcuts keep acting on the focused file, and the gallery opens at it.
public partial class ArchivePage
{
    private ArchiveAssetRow? _mediaLead;
    private bool _mediaSelectionBusy;
    private MediaSelectionTagDialog? _mediaSelectionTagDialog;
    private QuickTagStamp? _archiveStamp;
    private ArchiveStampRun? _archiveStampRun;
    private MediaSelectionProjection? _mediaSelectionProjection;
    private int _mediaSelectionViewRevision;
    private int _mediaSelectionActionRevision;

    private sealed record ArchiveStampRun(ResourceId Thread, MediaStampRun Stamp);

    private sealed class MediaSelectionProjection : IDisposable
    {
        internal MediaSelectionProjection(ArchivedThreadView thread, IReadOnlyList<ArchiveAssetRow> assets,
            int mediaRequest, CancellationToken lifetime)
        {
            Thread = thread;
            Assets = assets;
            MediaRequest = mediaRequest;
            Cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            CancellationToken token = Cancellation.Token;
            // The published row list is replaced wholesale. The worker reads only its manifest references.
            Entries = Task.Run(() =>
            {
                using var measurement = PerformanceDiagnostics.Measure("archive.thread-media.projection");
                return GallerySelection.BuildCancellable(thread, assets.Select(row => row.Manifest).DistinctBy(manifest => manifest.Directory),
                    allSavedVersions: true, includeOtherMedia: true, token: token).Entries;
            }, token);
        }

        internal ArchivedThreadView Thread { get; }
        internal IReadOnlyList<ArchiveAssetRow> Assets { get; }
        internal int MediaRequest { get; }
        internal CancellationTokenSource Cancellation { get; }
        internal Task<IReadOnlyList<GalleryEntry>> Entries { get; }
        internal (IReadOnlyList<ArchiveAssetRow> Rows, Task<ArchiveMediaSelection.MediaCount> Count)? ThreadCount { get; set; }

        public void Dispose()
        {
            try { Cancellation.Cancel(); }
            finally { Cancellation.Dispose(); }
        }
    }

    private sealed record FrozenMediaSelection(ArchivedThreadView Thread, IReadOnlyList<ArchiveAssetRow> ShownRows,
        ArchiveAssetRow[] SelectedRows, Func<bool> ViewCurrent);

    private sealed record ArchiveTagSelection(TagContext Context, IReadOnlyList<MediaTagCandidate> Candidates,
        int TileCount, GalleryEntry[] DecisionEntries);

    /// <summary>Own-tag access for "Tag together" in the Media tab; set when the private tags are attached, null disables the action.</summary>
    internal MediaSelectionTagServices? MediaTagServices { get; set; }
    internal Window? MediaSelectionTagWindow => _mediaSelectionTagDialog;

    /// <summary>Adds gallery entries to the tagging queue and returns the sentence for the status line; null disables the queue actions.</summary>
    internal Func<IReadOnlyList<GalleryEntry>, Task<string>>? AddToTagQueue { get; set; }

    // Above this many files at once the selection's queue action asks first (the Media page's setting, "Tagging queue: ask above").
    private Func<int> _tagQueueConfirmAbove = () => MeowChan.Config.TagQueueConfirmAboveDefault;

    private void AttachMediaSelectionTags(DesktopSessionHost host)
    {
        _tagQueueConfirmAbove = () => host.Config.TagQueueConfirmAbove;
        AddToTagQueue = async entries => (await TagQueueActions.AddGalleryAsync(host, entries, _lifetime.Token)).Message;
        MediaTagServices = host.SelectionTagServices() with { Persons = null };
    }

    private void InitializeMediaSelection()
    {
        foreach (Control list in new Control[] { ArchiveMediaTiles, ArchiveMediaGrid })
        {
            // The focused file is the one single-file actions use while several are selected; a click or the keyboard moves it.
            list.AddHandler(InputElement.GotFocusEvent, (_, e) => NoteMediaLead(e.Source), RoutingStrategies.Bubble, handledEventsToo: true);
            list.AddHandler(InputElement.PointerPressedEvent, (_, e) => NoteMediaLead(e.Source), RoutingStrategies.Tunnel, handledEventsToo: true);
            list.AddHandler(InputElement.KeyDownEvent, OnMediaSelectionKey, RoutingStrategies.Tunnel);
        }
        ArchiveMediaGrid.CurrentCellChanged += (_, _) =>
        {
            if (!_mediaTiles) NoteMediaLead(ArchiveMediaGrid.CurrentRowItem as ArchiveAssetRow);
        };
        foreach (Control list in new Control[] { ArchiveThreads, ArchiveThreadTable })
            list.AddHandler(InputElement.KeyDownEvent, OnThreadMediaCommandKey, RoutingStrategies.Tunnel);
        ArchiveContentTabs.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, ArchiveContentTabs)) return;
            ++_mediaSelectionViewRevision;
            UpdateMediaRatingAction();
            UpdateMediaSelectionBar();
        };
        ArchiveReaderPane.DetachedFromVisualTree += (_, _) => InvalidateMediaSelectionView();
        ArchiveReaderPane.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty) InvalidateMediaSelectionView();
        };
        ArchiveMediaTiles.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty) ++_mediaSelectionViewRevision;
            // Parking the reader drops its ItemsSource even when only an ancestor was hidden.
            if (e.Property == ItemsControl.ItemsSourceProperty && ArchiveMediaTiles.ItemsSource == null)
                InvalidateMediaSelectionView();
        };
        CommandBindings.ObservePresentation(ArchiveMediaSelectionTag, UpdateMediaSelectionBar);
        CommandBindings.ObservePresentation(ArchiveMediaTiles, () => { if (!_ended) RefreshMediaSelectionHelp(); });
    }

    private void CloseMediaSelectionOverflow()
    {
        if (ReaderMediaActions.More is not { IsChecked: true } more) return;
        bool returnFocus = ReaderMediaActions.OverflowHost?.IsKeyboardFocusWithin == true;
        more.IsChecked = false;
        if (returnFocus) more.Focus();
    }

    private void NoteMediaLead(object? source)
    {
        if (source is not Visual visual) return;
        ArchiveAssetRow? row = visual.GetSelfAndVisualAncestors().OfType<Control>().Select(control => control.DataContext)
            .OfType<ArchiveAssetRow>().FirstOrDefault();
        NoteMediaLead(row);
    }

    private void NoteMediaLead(ArchiveAssetRow? row)
    {
        if (_rebindingMedia || row == null || ReferenceEquals(row, _mediaLead)) return;
        _mediaLead = row;
        CloseMediaSelectionOverflow();
        if (SelectedMediaCount > 1) FollowSavedMediaSelection();
    }

    private Control VisibleMediaList => _mediaTiles ? ArchiveMediaTiles : ArchiveMediaGrid;

    private bool FocusSelectedMedia(NavigationMethod method = NavigationMethod.Unspecified) =>
        SelectedMediaFocusTarget()?.Focus(method) == true || VisibleMediaList.Focus(method);

    private Control? SelectedMediaFocusTarget()
    {
        Control list = VisibleMediaList;
        if (!list.IsEffectivelyVisible) return null;
        if (SelectedMediaRow() is { } lead)
        {
            if (_mediaTiles)
            {
                ArchiveMediaTiles.ScrollIntoView(lead);
                if (ArchiveMediaTiles.ContainerFromItem(lead) is Control tile) return tile;
            }
            else
            {
                ArchiveMediaGrid.ScrollIntoView(lead, ArchiveMediaGrid.CurrentColumn);
                // The grid owns keyboard focus and keeps its current cell independently of SelectedItem.
                if (ReferenceEquals(ArchiveMediaGrid.CurrentRowItem, lead) && ArchiveMediaGrid.IsKeyboardFocusWithin
                    && TopLevel.GetTopLevel(list)?.FocusManager?.GetFocusedElement() is Control focused) return focused;
                DataGridRow? row = ArchiveMediaGrid.GetVisualDescendants().OfType<DataGridRow>()
                    .FirstOrDefault(item => ReferenceEquals(item.DataContext, lead));
                DataGridCell? cell = row?.GetVisualDescendants().OfType<DataGridCell>()
                    .FirstOrDefault(item => item.IsEffectivelyVisible && item.Classes.Contains(":current"))
                    ?? row?.GetVisualDescendants().OfType<DataGridCell>().FirstOrDefault(item => item.IsEffectivelyVisible);
                if (cell != null)
                {
                    cell.Focusable = true;
                    cell.IsTabStop = false;
                    return cell;
                }
            }
        }
        return list;
    }

    private int SelectedMediaCount => (_mediaTiles ? ArchiveMediaTiles.SelectedItems : ArchiveMediaGrid.SelectedItems)?.Count ?? 0;

    /// <summary>The selected files in the order the tab shows them. Only files that are still shown are ever in it.</summary>
    internal IReadOnlyList<ArchiveAssetRow> SelectedMediaRows()
    {
        System.Collections.IList? items = _mediaTiles ? ArchiveMediaTiles.SelectedItems : ArchiveMediaGrid.SelectedItems;
        return items == null || items.Count == 0 ? Array.Empty<ArchiveAssetRow>()
            : ArchiveMediaSelection.InShownOrder(_shownMedia, items.OfType<ArchiveAssetRow>());
    }

    // The file single-file actions use: with one selected file that file, with several the focused one.
    private ArchiveAssetRow? SelectedMediaRow()
    {
        object? primary = _mediaTiles ? ArchiveMediaTiles.SelectedItem : ArchiveMediaGrid.SelectedItem;
        if (SelectedMediaCount <= 1) return primary as ArchiveAssetRow;
        return ArchiveMediaSelection.Lead(SelectedMediaRows(), _mediaLead, primary as ArchiveAssetRow);
    }

    /// <summary>Selects exactly these files in the shown list (those not shown are ignored); the hidden list is left alone.</summary>
    private void SetMediaSelection(IReadOnlyCollection<ArchiveAssetRow> rows)
    {
        HashSet<ArchiveAssetRow> wanted = new(rows, ReferenceEqualityComparer.Instance);
        bool previous = _rebindingMedia;
        _rebindingMedia = true;
        try
        {
            if (_mediaTiles)
            {
                ListBox tiles = ArchiveMediaTiles;
                tiles.Selection.Clear();
                // Runs of neighbouring files are one range, so selecting a large part of the tab stays cheap.
                for (int index = 0; index < _shownMedia.Count; index++)
                {
                    if (!wanted.Contains(_shownMedia[index])) continue;
                    int end = index;
                    while (end + 1 < _shownMedia.Count && wanted.Contains(_shownMedia[end + 1])) end++;
                    tiles.Selection.SelectRange(index, end);
                    index = end;
                }
            }
            else
            {
                DataGrid grid = ArchiveMediaGrid;
                grid.SelectedItems.Clear();
                foreach (ArchiveAssetRow row in _shownMedia) if (wanted.Contains(row)) grid.SelectedItems.Add(row);
            }
        }
        finally { _rebindingMedia = previous; }
    }

    internal void ClearMediaSelection()
    {
        if (SelectedMediaCount == 0) return;
        SetMediaSelection(Array.Empty<ArchiveAssetRow>());
        ++_mediaPositionRequest;
        UpdateActions();
        FollowSavedMediaSelection();
    }

    internal void SelectAllMedia()
    {
        if (_shownMedia.Count == 0) return;
        if (_mediaTiles) ArchiveMediaTiles.Selection.SelectAll();
        else ArchiveMediaGrid.SelectAll();
    }

    // Ctrl/Cmd+A selects every shown file and Esc clears a selection of several; clicks and Shift/Ctrl ranges are the lists' own.
    private void OnMediaSelectionKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _ended || !_available || IsReaderDialogOpen || sender is not Control list
            || !MainWindow.IsListCommandSource(e.Source, list) || !ReferenceEquals(list, VisibleMediaList)) return;
        if (ArchiveMediaTab.IsSelected && !ShortcutService.IsCapturing)
        {
            if (RunThreadMediaShortcut(e, _selectedThread, list, "reader")) return;
            if (SelectedMediaCount > 0 && ShortcutService.Current.Matches(e, QuickTagCommands.StampApply, "reader"))
            {
                e.Handled = true;
                StartSelectionStamp();
                return;
            }
        }
        if (e.KeyModifiers == KeyModifiers.Meta && e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
            e.Handled = true;
        else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && SelectedMediaCount > 0)
        {
            ClearMediaSelection();
            e.Handled = true;
        }
        else if (e.Key == Key.A && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && _shownMedia.Count > 0)
        {
            SelectAllMedia();
            e.Handled = true;
        }
    }

    private void LocalizeMediaSelection()
    {
        CloseMediaSelectionOverflow();
        ArchiveThreadMediaMenuButton.Content = Texts.T("tags.quick.archive.menu");
        ArchiveMediaSelectionStamp.Content = Texts.T("tagging.page.selection.applyStamp");
        string similarLabel = CommandCatalog.Label(PhotoSimilarityMenu.CommandId);
        ArchiveMediaSelectionSimilar.Content = similarLabel;
        AutomationProperties.SetName(ArchiveMediaSelectionSimilar, similarLabel);
        ArchiveMediaStampUndo.Content = Texts.T("tags.quick.undo");
        ArchiveMediaSelectionTag.Content = Texts.T("media.selection.tag");
        ArchiveMediaSelectionQueue.Content = Texts.T("media.selection.queue");
        ArchiveMediaSelectionExport.Content = Texts.T("selection.export");
        string galleryLabel = Texts.T("media.selection.openGallery");
        ArchiveMediaSelectionGallery.Content = galleryLabel;
        AutomationProperties.SetName(ArchiveMediaSelectionGallery, galleryLabel);
        string clear = Texts.T("media.selection.clear");
        ArchiveMediaSelectionClear.Content = clear;
        AutomationProperties.SetName(ArchiveMediaSelectionClear, clear);
        ToolTip.SetTip(ArchiveMediaSelectionClear, clear);
        RefreshMediaSelectionHelp();
        AutomationProperties.SetName(ArchiveMediaSelectionBar, Texts.T("archive.media.selection.name"));
        UpdateMediaSelectionBar();
    }

    private void RefreshMediaSelectionHelp()
    {
        string help = PlatformKeyNames.ArchiveMediaSelectionHelp();
        foreach (Control list in new Control[] { ArchiveMediaTiles, ArchiveMediaGrid }) AutomationProperties.SetHelpText(list, help);
    }

    private void UpdateMediaSelectionBar()
    {
        ObserveArchiveStamp();
        if (_archiveStampRun is { } run && (_ended || run.Thread != _selectedThread)) ClearArchiveStampRun();
        if (_mediaSelectionProjection is { } projection && !MediaSelectionProjectionIsCurrent(projection))
            CancelMediaSelectionProjection();
        int count = _ended ? 0 : SelectedMediaCount;
        bool showActions = ArchiveMediaTab.IsSelected && count > 0;
        bool ready = MediaSelectionReady;
        if (!showActions || !ready) CloseMediaSelectionOverflow();
        ArchiveMediaSelectionStrip.IsVisible = showActions;
        ArchiveMediaStampResult.IsVisible = _archiveStampRun?.Stamp.StatusText != null;
        UpdateArchiveStampResult();
        if (!showActions) return;

        SetArchiveStampAction(ArchiveMediaSelectionStamp, QuickTagCommands.StampApply, SelectionStampBlocked());
        ArchiveMediaSelectionSimilar.IsVisible = FindSimilarMediaRequested != null;
        if (ArchiveMediaSelectionSimilar.IsVisible)
        {
            (bool similarAvailable, string? similarReason) = EvaluateArchiveSelectionSimilar(count);
            SetArchiveStampAction(ArchiveMediaSelectionSimilar, PhotoSimilarityMenu.CommandId, similarAvailable ? null : similarReason ?? MediaMenuReasons.Unavailable);
        }
        ArchiveMediaSelectionStatus.Text = ArchiveMediaSelection.Status(count);
        ArchiveMediaSelectionGallery.IsVisible = OpenMediaGallery != null;
        ArchiveMediaSelectionQueue.IsVisible = AddToTagQueue != null;
        SetMediaSelectionAction(ArchiveMediaSelectionTag, ready && MediaTagServices != null, MediaTagServices != null, "media.selection.tag.hint", "tagging.tag-together");
        SetMediaSelectionAction(ArchiveMediaSelectionQueue, ready && AddToTagQueue != null, AddToTagQueue != null, "media.selection.queue.hint", "media.queue.add");
        SetMediaSelectionAction(ArchiveMediaSelectionGallery, ready && OpenMediaGallery != null, OpenMediaGallery != null, "media.selection.gallery.hint");
        SetMediaSelectionAction(ArchiveMediaSelectionExport, ready, true, "media.selection.export.hint", "media.export-original");
        ArchiveMediaSelectionClear.IsEnabled = !_ended;
    }

    private bool MediaSelectionReady => _available && !_busy && !_ended && !IsReaderDialogOpen && !_mediaSelectionBusy
        && !IsFilenameSearchOpen && !_mediaLoading && !_mediaProjectionPending && ArchiveMediaTab.IsSelected
        && _thread != null && _selectedThread == _thread.Summary.Id;

    private void ObserveArchiveStamp()
    {
        if (_ended || _archiveStamp != null || TagPopoverOptions?.Invoke(TagContext.Empty).Stamp is not { } stamp) return;
        _archiveStamp = stamp;
        stamp.Changed += UpdateMediaSelectionBar;
    }

    private static void SetArchiveStampAction(Button button, string command, string? reason)
    {
        button.IsEnabled = reason == null;
        string tip = CommandBindings.Tooltip(command, reason, button.Content as string, keyContext: "reader");
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetHelpText(button, tip);
    }

    private string? ThreadMediaBlocked(ResourceId? id)
    {
        if (_ended || !_available || _busy || _mediaSelectionBusy || _readerProjectionParked || IsReaderDialogOpen || IsFilenameSearchOpen)
            return Texts.T("archive.command.busy");
        if (id == null || _thread?.Summary.Id != id || _selectedThread != id)
            return Texts.T("tags.quick.archive.threadNotLoaded");
        if (_mediaLoading || _mediaProjectionPending) return Texts.T("archive.loadingMedia");
        if (_shownMedia.Count == 0) return Texts.T("tags.quick.archive.noSaved");
        return MediaTagServices?.Load().State == PrivateTagLoadState.Ready ? null : Texts.T("media.selection.reason.unavailable");
    }

    private int ArchiveStampTagCount() => _archiveStamp?.Resolve(MediaTagServices?.Load().Snapshot).Count ?? 0;

    private string? StampBlocked() =>
        ArchiveStampTagCount() == 0 ? Texts.T("tags.quick.archive.emptyStamp") : null;

    private string? SelectionStampBlocked() => ThreadMediaBlocked(_selectedThread) ?? StampBlocked();

    private bool MediaSelectionProjectionIsCurrent(MediaSelectionProjection projection) =>
        !_ended && _available && !_readerProjectionParked && ReferenceEquals(projection.Thread, _thread)
        && _selectedThread == projection.Thread.Summary.Id && projection.MediaRequest == _mediaRequest
        && ReferenceEquals(projection.Assets, _assets);

    private void InvalidateMediaSelectionView()
    {
        ++_mediaSelectionViewRevision;
        CancelMediaSelectionProjection();
    }

    private void CancelMediaSelectionProjection()
    {
        if (_mediaSelectionProjection is not { } projection) return;
        _mediaSelectionProjection = null;
        projection.Dispose();
    }

    private MediaSelectionProjection GetMediaSelectionProjection(ArchivedThreadView thread, bool retryFailure = false)
    {
        if (_mediaSelectionProjection is { } cached && MediaSelectionProjectionIsCurrent(cached)
            && !(retryFailure && cached.Entries.IsFaulted)) return cached;
        CancelMediaSelectionProjection();
        return _mediaSelectionProjection = new(thread, _assets, _mediaRequest, _lifetime.Token);
    }

    private Task<ArchiveMediaSelection.MediaCount> GetThreadMediaCount(MediaSelectionProjection projection,
        IReadOnlyList<ArchiveAssetRow> shown)
    {
        if (projection.ThreadCount is { } cached && ReferenceEquals(cached.Rows, shown)) return cached.Count;
        CancellationToken token = projection.Cancellation.Token;
        Task<ArchiveMediaSelection.MediaCount> count = Task.Run(async () =>
        {
            IReadOnlyList<GalleryEntry> entries = await projection.Entries.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            using var measurement = PerformanceDiagnostics.Measure("archive.thread-media.count");
            return ArchiveMediaSelection.CountThreadMedia(projection.Thread, shown, entries);
        });
        // A menu can close without invoking a command. An invoked command still observes the original error.
        _ = count.ContinueWith(static failed => { _ = failed.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        projection.ThreadCount = (shown, count);
        return count;
    }

    private Func<bool> CaptureMediaSelectionAction()
    {
        ArchivedThreadView? thread = _thread;
        IReadOnlyList<ArchiveAssetRow> assets = _assets, shown = _shownMedia;
        int content = _contentRequest, media = _mediaRequest, view = _mediaSelectionViewRevision, gallery = _gallerySelectionRequest;
        int action = ++_mediaSelectionActionRevision;
        long coverage = _readerCoverageRevision;
        bool reader = _showReader, tiles = _mediaTiles;
        return () => !_ended && _available && !_busy && !_obscuredByGallery && !_readerProjectionParked
            && !IsReaderDialogOpen && !IsFilenameSearchOpen && _selectedThread == thread?.Summary.Id && ReferenceEquals(_thread, thread)
            && ReferenceEquals(_assets, assets) && ReferenceEquals(_shownMedia, shown) && content == _contentRequest
            && media == _mediaRequest && view == _mediaSelectionViewRevision && action == _mediaSelectionActionRevision
            && gallery == _gallerySelectionRequest
            && coverage == _readerCoverageRevision && reader == _showReader && tiles == _mediaTiles;
    }

    private void OnMediaSelectionStampClick(object? sender, RoutedEventArgs e) => StartSelectionStamp();

    private void StartSelectionStamp()
    {
        if (SelectionStampBlocked() != null || FreezeMediaSelection() is not { } frozen) return;
        OpenActions.Start(() => RunFrozenMediaSelectionAsync(frozen, (rows, entries, current, token) =>
            ApplyArchiveStampAsync(frozen.Thread, rows, entries, new(rows.Count), current, token)), QuickTagCommands.StampApply);
    }

    private void UpdateArchiveStampResult()
    {
        if (_archiveStampRun is not { Stamp: { } run }) return;
        ArchiveMediaStampStatus.Text = run.StatusText;
        ArchiveMediaStampUndo.IsVisible = run.HasUndo;
        ArchiveMediaStampUndo.IsEnabled = _available && !_busy && !_mediaSelectionBusy && !IsReaderDialogOpen && run.CanUndo;
    }

    private async Task ApplyArchiveStampAsync(ArchivedThreadView thread, IReadOnlyList<ArchiveAssetRow> rows,
        IReadOnlyList<GalleryEntry> entries, ArchiveMediaSelection.MediaCount count, Func<bool> current, CancellationToken token)
    {
        if (rows.Count == 0) return;
        ArchiveTagSelection selection = await Task.Run(() => PrepareArchiveTags(thread, rows, entries, includeDecisions: false), token);
        if (token.IsCancellationRequested || !current() || SelectionStampBlocked() != null || MediaTagServices is not { } services) return;
        QuickTagPopoverOptions options = TagPopoverOptions?.Invoke(selection.Context) ?? QuickTagPopoverOptions.Defaults(selection.Context);
        MediaSelectionTagSession target = new(selection.Candidates, services);
        ResourceId threadId = thread.Summary.Id;
        if (_archiveStampRun is { } previous && previous.Thread != threadId) ClearArchiveStampRun();
        MediaStampRun? created = new(options, QuickTagTarget.For(target), () => count.Text, _archiveStampRun?.Stamp);
        ArchiveStampRun run;
        try
        {
            run = new(threadId, created);
            _archiveStampRun = run;
            created = null;
        }
        finally
        {
            created?.Dispose();
        }
        await RunArchiveStampAsync(async () =>
        {
            MediaStampRun completed = await run.Stamp.ApplyAsync(_lifetime.Token);
            if (ReferenceEquals(completed, run.Stamp)) return;
            if (!_ended && _selectedThread == run.Thread && ReferenceEquals(_archiveStampRun, run))
                _archiveStampRun = run with { Stamp = completed };
            else
                completed.Dispose();
        });
    }

    private void OnMediaStampUndoClick(object? sender, RoutedEventArgs e)
    {
        if (!ArchiveMediaStampUndo.IsEnabled || _archiveStampRun is not { } run || run.Thread != _selectedThread) return;
        OpenActions.Start(() => RunArchiveStampAsync(() => run.Stamp.UndoAsync(_lifetime.Token)), "archive.media-stamp.undo");
    }

    private async Task RunArchiveStampAsync(Func<Task> action)
    {
        _mediaSelectionBusy = true;
        UpdateActions();
        try { await action(); }
        finally
        {
            _mediaSelectionBusy = false;
            if (!_ended) UpdateActions();
        }
    }

    private void ClearArchiveStampRun()
    {
        _archiveStampRun?.Stamp.Dispose();
        _archiveStampRun = null;
    }

    // A disabled action says why in its tooltip and accessible description.
    private static void SetMediaSelectionAction(Button button, bool enabled, bool wired, string hintKey, string? command = null)
    {
        button.IsEnabled = enabled;
        string hint = Texts.T(enabled ? hintKey : wired ? "archive.command.busy" : "media.selection.reason.unavailable");
        if (command != null) hint = CommandBindings.Tooltip(command, hint, button.Content as string, keyContext: "reader");
        ToolTip.SetShowOnDisabled(button, true);
        ToolTip.SetTip(button, hint);
        AutomationProperties.SetHelpText(button, hint);
    }

    private FrozenMediaSelection? FreezeMediaSelection()
    {
        if (!MediaSelectionReady || _thread is not { } thread) return null;
        using var measurement = PerformanceDiagnostics.Measure("archive.thread-media.selection-capture");
        System.Collections.IList? selected = _mediaTiles ? ArchiveMediaTiles.SelectedItems : ArchiveMediaGrid.SelectedItems;
        return selected is { Count: > 0 }
            ? new(thread, _shownMedia, selected.OfType<ArchiveAssetRow>().ToArray(), CaptureMediaSelectionAction()) : null;
    }

    private async Task RunFrozenMediaSelectionAsync(FrozenMediaSelection selection,
        Func<IReadOnlyList<ArchiveAssetRow>, IReadOnlyList<GalleryEntry>, Func<bool>, CancellationToken, Task> action,
        bool needsEntries = true)
    {
        bool Current() => selection.ViewCurrent() && ArchiveMediaTab.IsSelected;
        if (!Current()) return;
        MediaSelectionProjection? projection = needsEntries ? GetMediaSelectionProjection(selection.Thread, retryFailure: true) : null;
        CancellationToken token = projection?.Cancellation.Token ?? _lifetime.Token;
        try
        {
            IReadOnlyList<GalleryEntry> entries = projection == null ? [] : await projection.Entries;
            if (!Current() || !MediaSelectionReady) return;
            IReadOnlyList<ArchiveAssetRow> rows = await Task.Run(() =>
                ArchiveMediaSelection.InShownOrder(selection.ShownRows, selection.SelectedRows), token);
            if (rows.Count > 0 && Current() && MediaSelectionReady && !token.IsCancellationRequested)
                await action(rows, entries, Current, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async void OnMediaSelectionTagClick(object? sender, RoutedEventArgs e) =>
        await RunMediaSelectionButtonAsync(ArchiveMediaSelectionTag, sender as Control,
            (thread, rows, entries, origin, current, token) => TagMediaSelectionAsync(thread, rows, entries, origin, current: current, token: token));

    private async void OnMediaSelectionQueueClick(object? sender, RoutedEventArgs e) =>
        await RunMediaSelectionButtonAsync(ArchiveMediaSelectionQueue, sender as Control,
            (thread, rows, entries, origin, current, token) => AddMediaSelectionToQueueAsync(thread, rows, entries));

    private async void OnMediaSelectionGalleryClick(object? sender, RoutedEventArgs e) =>
        await RunMediaSelectionButtonAsync(ArchiveMediaSelectionGallery, sender as Control,
            (thread, rows, entries, origin, current, token) => OpenMediaSelectionGalleryAsync(thread, rows, entries, origin));

    private async void OnMediaSelectionExportClick(object? sender, RoutedEventArgs e) =>
        await RunMediaSelectionButtonAsync(ArchiveMediaSelectionExport, sender as Control,
            (thread, rows, entries, origin, current, token) => ExportMediaSelectionAsync(thread, rows, origin), needsEntries: false);

    private void OnMediaSelectionClearClick(object? sender, RoutedEventArgs e)
    {
        Control? target = SelectedMediaFocusTarget();
        ClearMediaSelection();
        // Clearing the selection hides the button but leaves the file under keyboard focus.
        if (target is not { IsEffectivelyVisible: true } || !target.Focus())
            VisibleMediaList.Focus();
    }

    private async Task RunMediaSelectionButtonAsync(Button button, Control? origin,
        Func<ArchivedThreadView, IReadOnlyList<ArchiveAssetRow>, IReadOnlyList<GalleryEntry>, Control, Func<bool>, CancellationToken, Task> action,
        bool needsEntries = true)
    {
        if (!button.IsEnabled || FreezeMediaSelection() is not { } frozen) return;
        Control target = origin == null ? button : ToolbarPopupAnchor(button, ReaderMediaActions, VisibleMediaList);
        CloseMediaSelectionOverflow();
        if (origin != null) target.Focus();
        Action<string> reportError = CaptureActionErrorReporter();
        try
        {
            await RunFrozenMediaSelectionAsync(frozen, (rows, entries, current, token) =>
                action(frozen.Thread, rows, entries, target, current, token), needsEntries);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) { reportError(error.Message); }
    }

    private QuickTagPopover? _mediaSelectionTagPopover;
    internal QuickTagPopover? MediaSelectionTagPopover => _mediaSelectionTagPopover;

    /// <summary>
    /// Tags the selected files in the quick tag popover on the button that asked (tri-state chips over every occurrence, one write per
    /// change). "Advanced…" opens the dialog that lists the occurrences (<see cref="TagMediaSelectionDialogAsync"/>).
    /// </summary>
    private async Task TagMediaSelectionAsync(ArchivedThreadView thread, IReadOnlyList<ArchiveAssetRow> rows,
        IReadOnlyList<GalleryEntry> entries, Control origin, QuickTagInitialFocus initialFocus = QuickTagInitialFocus.TagInput,
        ArchiveMediaSelection.MediaCount? threadCount = null, Func<bool>? current = null, CancellationToken token = default)
    {
        ResourceId threadId = thread.Summary.Id;
        if (_mediaSelectionBusy || rows.Count == 0) return;
        current ??= CaptureMediaSelectionAction();
        if (!current()) return;
        ArchiveTagSelection selection = await Task.Run(() => PrepareArchiveTags(thread, rows, entries, includeDecisions: true), token);
        if (!current() || token.IsCancellationRequested || _mediaSelectionBusy || MediaTagServices is not { } services) return;
        bool PopoverCurrent() => !_ended && _available && ReferenceEquals(_thread, thread) && _selectedThread == threadId;
        MediaSelectionTagSession session = new(selection.Candidates, services);
        // The shell's saved limits, ranking and shared stamp (unbound: the defaults); the session takes the undo depth and the stamp.
        QuickTagPopoverOptions options = TagPopoverOptions?.Invoke(selection.Context) ?? QuickTagPopoverOptions.Defaults(selection.Context);
        using QuickTagSession quick = options.NewSession(QuickTagTarget.For(session));
        _mediaSelectionBusy = true;
        UpdateActions();
        QuickTagPopoverCloseReason reason = QuickTagPopoverCloseReason.Stale;
        QuickTagPopover? shown = null;
        bool released = false;
        // The busy flag ends with the popover (R right after Esc opens it again), not with this method's continuation.
        void Release()
        {
            if (released) return;
            released = true;
            if (shown == null || ReferenceEquals(_mediaSelectionTagPopover, shown)) _mediaSelectionTagPopover = null;
            _mediaSelectionBusy = false;
            if (!_ended) UpdateActions();
        }
        try
        {
            QuickTagPopover popover = QuickTagPopover.Open(origin, quick, threadCount?.Text ?? Texts.T("media.selection.count", rows.Count), options with
            {
                ReadSourceTags = _sourceTagSuggestions.Read,
                IsCurrent = PopoverCurrent,
                Name = "ArchiveSelectionTagPopover",
                TooltipKeyContext = "reader",
                FocusFallback = method => ((threadCount != null || ReferenceEquals(origin, ReaderMediaActions.More))
                    && origin.Focus(method)) || FocusAfterRateAndTag(method),
                Decision = DecisionFor?.Invoke(selection.DecisionEntries, initialFocus)
            });
            shown = popover;
            _mediaSelectionTagPopover = popover;
            popover.WhenClosed(Release);
            reason = await popover.Result;
        }
        finally { Release(); }
        if (reason == QuickTagPopoverCloseReason.Advanced && PopoverCurrent()) await TagMediaSelectionDialogAsync(selection, origin);
    }

    private static ArchiveTagSelection PrepareArchiveTags(ArchivedThreadView thread, IReadOnlyList<ArchiveAssetRow> rows,
        IReadOnlyList<GalleryEntry> entries, bool includeDecisions)
    {
        using var measurement = PerformanceDiagnostics.Measure("archive.thread-media.targets");
        GalleryAssetKey leadKey = ArchiveMediaSelection.KeyOf(thread.Summary, rows[0]);
        GalleryEntry lead = entries.FirstOrDefault(entry => entry.Key == leadKey)
            ?? ArchiveMediaSelection.GalleryEntries(thread.Summary, [rows[0]], [])[0];
        TagContext context = QuickTagPopoverContext.ContextOf(thread, lead, entries) with { Sha256 = null };
        IReadOnlyList<MediaLibraryTile> tiles = ArchiveMediaSelection.Tiles(thread.Summary, rows, entries);
        GalleryEntry[] decisions = [];
        if (includeDecisions)
        {
            // The shell's favorite and rating session uses these same files, once each.
            HashSet<GalleryAssetKey> keys = rows.Select(row => ArchiveMediaSelection.KeyOf(thread.Summary, row)).ToHashSet();
            decisions = entries.Where(entry => keys.Contains(entry.Key)).DistinctBy(entry => entry.Key).ToArray();
        }
        return new(context, MediaLibraryTagging.Candidates(tiles), tiles.Count, decisions);
    }

    /// <summary>Adds or removes one own tag on every occurrence of the selected files; the dialog lists them and tags all by default.</summary>
    private async Task TagMediaSelectionDialogAsync(ArchiveTagSelection selection, Control origin)
    {
        if (_mediaSelectionBusy || MediaTagServices is not { } services) return;
        if ((TopLevel.GetTopLevel(origin) ?? TopLevel.GetTopLevel(this)) is not Window owner) return;
        MediaSelectionTagSession session = new(selection.Candidates, services);
        MediaSelectionTagDialog dialog = new(session, selection.TileCount, _sourceTagSuggestions.Read);
        _mediaSelectionTagDialog = dialog;
        _mediaSelectionBusy = true;
        UpdateActions();
        try { await dialog.ShowDialog(owner); }
        finally
        {
            _mediaSelectionTagDialog = null;
            _mediaSelectionBusy = false;
            if (!_ended) UpdateActions();
        }
    }

    /// <summary>Q with several files selected: the same action and gates as the selection bar's "Add to tagging queue" button.</summary>
    private void QueueSelectionByKey()
    {
        if (AddToTagQueue == null) { Message(MediaMenuReasons.Unavailable); return; }
        if (FreezeMediaSelection() is not { } frozen) return;
        Action<string> reportError = CaptureActionErrorReporter();
        OpenActions.Start(QueueAsync, "archive.media-selection.queue");
        async Task QueueAsync()
        {
            try
            {
                await RunFrozenMediaSelectionAsync(frozen, (rows, entries, _, _) =>
                    AddMediaSelectionToQueueAsync(frozen.Thread, rows, entries));
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
            catch (Exception error) { reportError(error.Message); }
        }
    }

    /// <summary>Adds the selected files (one per file, in the tab's order) to the tagging queue and says what happened.</summary>
    private async Task AddMediaSelectionToQueueAsync(ArchivedThreadView thread, IReadOnlyList<ArchiveAssetRow> rows, IReadOnlyList<GalleryEntry> entries)
    {
        if (AddToTagQueue is not { } add) return;
        IReadOnlyList<GalleryEntry> selected = ArchiveMediaSelection.GalleryEntries(thread.Summary, rows, entries);
        if (selected.Count > _tagQueueConfirmAbove())
        {
            // The frozen selection is asked about once; cancelling leaves the queue untouched.
            if (TopLevel.GetTopLevel(this) is not Window owner) return;
            bool accepted = await DialogPrompt.ConfirmAsync(owner, Texts.T("media.selection.queue"),
                Texts.Count("queue.ask", selected.Count, selected.Count.ToString("N0", Texts.Culture)),
                Texts.T("queue.ask.yes"), Texts.T("queue.ask.no"), danger: false, automationId: "archive.media-selection.queue-confirm");
            if (!accepted || _ended || _lifetime.IsCancellationRequested) return;
        }
        string message = await add(selected);
        if (!_ended) Message(message);
    }

    /// <summary>Opens the gallery with exactly the selected files in the tab's order, starting at the first.</summary>
    private async Task OpenMediaSelectionGalleryAsync(ArchivedThreadView thread, IReadOnlyList<ArchiveAssetRow> rows,
        IReadOnlyList<GalleryEntry> entries, Control origin)
    {
        if (OpenMediaGallery is not { } open) return;
        IReadOnlyList<GalleryEntry> selected = ArchiveMediaSelection.GalleryEntries(thread.Summary, rows, entries);
        if (selected.Count == 0) return;
        await open(selected, selected[0].EntryKey, origin);
    }

    /// <summary>Exports the originals of the selected files: one per file, never one per post that shows it.</summary>
    private Task ExportMediaSelectionAsync(ArchivedThreadView thread, IReadOnlyList<ArchiveAssetRow> rows, Control origin) =>
        OpenOriginalExportAsync(rows.Select(row => FavoriteExportAsset.From(thread.Summary.Id, row.Manifest, row.Asset)).ToArray(), origin,
            0, Texts.T("media.selection.exportScope"));

    private void EndMediaSelectionLifetime()
    {
        CloseMediaSelectionOverflow();
        if (_archiveStamp != null) _archiveStamp.Changed -= UpdateMediaSelectionBar;
        _archiveStamp = null;
        ClearArchiveStampRun();
        CancelMediaSelectionProjection();
        foreach (ContextMenu menu in _archiveMenuRefreshTimers.Keys.ToArray()) StopArchiveMenuRefresh(menu);
        _mediaSelectionTagDialog?.CloseForLifetime();
        _mediaSelectionTagPopover?.Close(QuickTagPopoverCloseReason.Stale);
        _mediaSelectionBusy = false;
    }
}
