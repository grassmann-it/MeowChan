using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan;

public sealed partial class MediaPage
{
    private MediaStampBar? _mediaStampBar;
    private MediaStampRun? _mediaStampRun;
    private QuickTagStamp? _mediaStamp;
    private CancellationTokenSource? _mediaStampWrite;
    private IReadOnlyList<MediaLibraryTile>? _stampProjection;
    private MediaLibraryTile[] _taggableTiles = [];
    private int _stampOmittedTiles;
    internal MediaSelectionTagServices? ViewTagServices { get; init; }
    internal int StampScopeTotal => _tiles.Count + _stampOmittedTiles;

    private MediaStampBar BuildMediaStampBar()
    {
        _mediaStampBar = new("MediaStamp", "media", StartMediaStampCommand, StartMediaStampUndo) { IsVisible = false };
        return _mediaStampBar;
    }

    private static bool CanTagTile(MediaLibraryTile tile) =>
        tile.Occurrences.Any(entry => MediaTagSubjects.Of(entry) != null);

    private void UpdateMediaStampBar() => UpdateMediaStampBar(_grid.Selection.Count == 0 ? 0 : NotSavedSelected());

    private void UpdateMediaStampBar(int notSaved)
    {
        if (_mediaStampBar == null || _lifetime.IsCancellationRequested) return;
        RefreshMediaStampVisibility();
        if (!_mediaStampBar.IsVisible) return;
        if (_mediaStamp == null && TagPopoverOptions?.Invoke(TagContext.Empty).Stamp is { } stamp)
        {
            _mediaStamp = stamp;
            stamp.Changed += UpdateMediaStampBar;
        }
        if (!ReferenceEquals(_stampProjection, _tiles))
        {
            _stampProjection = _tiles;
            _taggableTiles = _tiles.Where(CanTagTile).ToArray();
        }

        PrivateTagLoadSnapshot? loaded = TagServices?.Load();
        string? reason = MediaStampBlocked(loaded);
        string? allReason = reason ?? (_taggableTiles.Length == 0 ? Texts.T("media.selection.note.noneSaved") : null);
        int selected = _grid.Selection.Count;
        string? selectionReason = reason ?? (selected == 0 ? Texts.T("media.selection.reason.none")
            : notSaved == selected ? Texts.T("media.selection.note.noneSaved") : null);
        _mediaStampBar.Show(MediaStampRun.ScopeLabel(_taggableTiles.Length, StampScopeTotal),
            _mediaStamp?.Resolve(loaded?.Snapshot).Count ?? 0, allReason, selectionReason, _mediaStampRun, _selectionBusy);
    }

    private void RefreshMediaStampVisibility()
    {
        if (_mediaStampBar is not { } bar) return;
        bool active = _grid.Selection.Count > 0 || _mediaStampRun != null;
        bool hadFocus = bar.IsKeyboardFocusWithin;
        WorkViewGate.Apply(bar, _workView, stateVisible: TagServices != null
            && (StampScopeTotal > 0 || _mediaStampRun != null) && (!_focusMode || active), nonDefaultState: active);
        if (hadFocus && !bar.IsVisible) FocusGrid();
    }

    private void ApplyMediaStampView()
    {
        bool wasVisible = _mediaStampBar?.IsVisible == true;
        RefreshMediaStampVisibility();
        if (!wasVisible && _mediaStampBar?.IsVisible == true) UpdateMediaStampBar();
    }

    private string? MediaStampBlocked(PrivateTagLoadSnapshot? loaded)
    {
        if (_lifetime.IsCancellationRequested || _selectionBusy || loaded?.State != PrivateTagLoadState.Ready)
            return Texts.T("media.selection.reason.unavailable");
        return _building != null || (_presentPending && !_presentPendingKeepsView)
            ? Texts.T("media.selection.reason.building") : null;
    }

    private bool RouteMediaStampKey(KeyEventArgs e)
    {
        if (TagServices == null) return false;
        foreach (string command in new[] { MediaStampBar.TagAll, MediaStampBar.StampAll, QuickTagCommands.StampApply })
        {
            if (command == QuickTagCommands.StampApply && _grid.Selection.Count == 0) continue;
            if (!CommandBindings.Matches(e, command)) continue;
            StartMediaStampCommand(command, _grid);
            e.Handled = true;
            return true;
        }
        return false;
    }

    private void StartMediaStampCommand(string command, Control origin)
    {
        RefreshContentBoundary();
        if (TagServices is not { } services || MediaStampBlocked(services.Load()) != null) return;
        bool all = command != QuickTagCommands.StampApply;
        if (all && ViewTagServices is { } viewServices) services = viewServices;
        IReadOnlyList<MediaLibraryTile> scope = all ? _tiles : SelectedTiles;
        MediaLibraryTile[] tiles = all && ReferenceEquals(_stampProjection, scope)
            ? _taggableTiles : scope.Where(CanTagTile).ToArray();
        if (tiles.Length == 0)
        {
            ShowSelectionNote(Texts.T("media.selection.note.noneSaved"));
            return;
        }
        int total = all ? StampScopeTotal : scope.Count;
        int files = tiles.Length;
        string CountLabel() => MediaStampRun.ScopeLabel(files, total);
        if (command == MediaStampBar.TagAll)
        {
            OpenActions.Start(() => OpenSelectionTagPopoverAsync(tiles, origin, QuickTagInitialFocus.TagInput, services, CountLabel()), command);
            return;
        }
        QuickTagPopoverOptions options = TagPopoverOptions?.Invoke(TagContext.Empty) ?? new();
        MediaSelectionTagSession target = NewSelectionTagSession(tiles, services);
        if (options.Stamp?.Resolve(target.Snapshot).Count is not > 0) return;
        _mediaStampRun?.Dispose();
        Func<StampCompletionCheck>? completion = all && services.AllowsWrite is { } allows
            ? () => CaptureViewStampCompletion(target.Subjects(), allows) : null;
        MediaStampRun run = new(options, QuickTagTarget.For(target, completion), CountLabel);
        _mediaStampRun = run;
        OpenActions.Start(() => ApplyMediaStampAsync(run), command);
    }

    private static StampCompletionCheck CaptureViewStampCompletion(IReadOnlyList<MediaTagSubject> scope,
        Func<IReadOnlyList<MediaTagSubject>, bool> allows) => async token =>
    {
        // Check the entire frozen scope, not just subjects that still needed a tag. Reading the profile can wait on its lease.
        if (token.IsCancellationRequested) return null;
        try
        {
            bool admitted = await Task.Run(() => allows(scope));
            return token.IsCancellationRequested ? null : admitted;
        }
        catch (ObjectDisposedException) when (token.IsCancellationRequested) { return null; }
    };

    private async Task ApplyMediaStampAsync(MediaStampRun run)
    {
        using CancellationTokenSource write = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _mediaStampWrite = write;
        try { await RunMediaStampAsync(() => run.ApplyAsync(write.Token)); }
        finally { _mediaStampWrite = null; }
    }

    private void StartMediaStampUndo()
    {
        if (_selectionBusy || _lifetime.IsCancellationRequested || _mediaStampRun is not { CanUndo: true } run) return;
        OpenActions.Start(() => RunMediaStampAsync(() => run.UndoAsync(_lifetime.Token)), "media.stamp.undo");
    }

    private async Task RunMediaStampAsync(Func<Task> action)
    {
        _selectionBusy = true;
        UpdateSelectionBar();
        try { await action(); }
        finally
        {
            _selectionBusy = false;
            if (!_lifetime.IsCancellationRequested)
            {
                RefreshUserData();
                UpdateSelectionBar();
            }
        }
    }

    private void EndMediaStamp()
    {
        if (_mediaStamp != null) _mediaStamp.Changed -= UpdateMediaStampBar;
        _mediaStampRun?.Dispose();
    }
}
