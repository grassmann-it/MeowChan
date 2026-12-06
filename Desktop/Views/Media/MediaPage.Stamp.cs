using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan;

public sealed partial class MediaPage
{
    private readonly Button _tagAllMatches = new() { Name = "MediaStampTagAll" };
    private readonly Button _stampAllMatches = new() { Name = "MediaStampStampAll" };
    private readonly Button _selStamp = new() { Name = "MediaStampApply" };
    private readonly Button _stampUndo = new() { Name = "MediaStampUndo", IsVisible = false };
    private readonly TextBlock _stampStatus = new() { Name = "MediaStampStatus", Classes = { "muted" },
        TextWrapping = TextWrapping.Wrap, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _stampYes = new() { Name = "MediaStampConfirmYes" };
    private readonly Button _stampNo = new() { Name = "MediaStampConfirmNo" };
    private readonly TextBlock _stampQuestion = new() { Name = "MediaStampConfirmText",
        TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly WrapPanel _stampAsk = new() { Name = "MediaStampConfirm", ItemSpacing = 8, LineSpacing = 4, IsVisible = false };
    private readonly StackPanel _stampFeedback = new() { Spacing = 2, IsVisible = false };
    private sealed record StampRequest(IReadOnlyList<MediaLibraryTile> Projection, MediaLibraryTile[] Tiles, int Total, long Boundary,
        MediaSelectionTagServices Services, TagId[] Tags);
    private StampRequest? _stampRequest;
    private bool _stampHasTags;
    private MediaStampRun? _mediaStampRun;
    private QuickTagStamp? _mediaStamp;
    private CancellationTokenSource? _mediaStampWrite;
    private CancellationTokenSource _matchQuery = new();
    private IReadOnlyList<MediaLibraryTile>? _stampProjection;
    private MediaLibraryTile[] _taggableTiles = [];
    private int _stampOmittedTiles;
    internal int StampScopeTotal => _tiles.Count + _stampOmittedTiles;
    private bool MatchQueryPending => _presentedQueryVersion != _queryVersion || _breakdownText != (_nameFilter.Text ?? string.Empty);
    private bool MatchProjectionPending => _building != null || _presentPending || MatchQueryPending;
    private bool MatchProjectionReady => !MatchQueryPending && MatchProjectionReadyForQuery(SoundFilterActive);

    private bool MatchProjectionReadyForQuery(bool soundFilterActive) =>
        _building == null && !_presentPending && _presentedQueryVersion == _queryVersion
        && !_filterFailed && !(soundFilterActive && _audioProgress != null);

    private void InvalidateMatchQuery()
    {
        CancellationTokenSource previous = _matchQuery;
        _matchQuery = new();
        previous.Cancel();
        previous.Dispose();
        DismissMatchAsks();
        InvalidateSizeOverview();
    }

    private Control BuildMediaStampFeedback()
    {
        _matchScopeSlot.Child = _stampScope;
        _statusContext.Children.Add(_matchScopeSlot);
        foreach (Control control in new Control[] { _selStamp, _stampUndo, _stampStatus, _stampScope, _stampAsk, _stampQuestion, _stampYes, _stampNo })
            AutomationProperties.SetAutomationId(control, control.Name);
        AutomationProperties.SetLiveSetting(_stampStatus, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_stampQuestion, AutomationLiveSetting.Polite);
        _tagAllMatches.Click += (_, _) =>
        {
            if (_more.Flyout?.IsOpen != true) StartMediaStampCommand(MediaStampBar.TagAll, _more);
            else
            {
                IReadOnlyList<MediaLibraryTile> projection = _tiles;
                Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(projection, _tiles) && _more.IsEffectivelyVisible)
                        StartMediaStampCommand(MediaStampBar.TagAll, _more);
                }, DispatcherPriority.Background);
            }
        };
        _stampAllMatches.Click += (_, _) => StartMediaStampCommand(MediaStampBar.StampAll, _more);
        _selStamp.Click += (_, _) => StartMediaStampCommand(QuickTagCommands.StampApply, _selStamp);
        _stampUndo.Click += (_, _) => StartMediaStampUndo();
        _stampYes.Click += (_, _) => ConfirmStampAll();
        _stampNo.Click += (_, _) => DismissStampAsk();
        _stampAsk.Children.AddRange([_stampQuestion, _stampYes, _stampNo]);
        CommandBindings.EnsureIconBeforeText(_selStamp, CommandCatalog.Get(QuickTagCommands.StampApply).Icon);
        CommandBindings.EnsureIconBeforeText(_stampUndo, "corner-up-left");
        _stampFeedback.Children.Add(_stampAsk);
        _stampFeedback.Children.Add(new WrapPanel { ItemSpacing = 8, LineSpacing = 4, Children = { _stampStatus, _stampUndo } });
        return _stampFeedback;
    }

    private static bool CanTagTile(MediaLibraryTile tile) =>
        tile.Occurrences.Any(entry => MediaTagSubjects.Of(entry) != null);

    private void UpdateMediaStampBar() => UpdateMediaStampBar(_grid.Selection.Count == 0 ? 0 : SummarizeSelection().NotSaved);

    private void UpdateMediaStampBar(int notSaved)
    {
        if (_lifetime.IsCancellationRequested) return;
        if (_mediaStamp == null && TagPopoverOptions?.Invoke(TagContext.Empty).Stamp is { } stamp)
        {
            _mediaStamp = stamp;
            stamp.Changed += UpdateMediaStampBar;
        }
        if (!ReferenceEquals(_stampProjection, _tiles))
        {
            _stampProjection = _tiles;
            Volatile.Write(ref _taggableTiles, _tiles.Select(MatchingTagTile).Where(CanTagTile).ToArray());
        }

        PrivateTagLoadSnapshot? loaded = TagServices?.Load();
        bool scopeReady = MatchProjectionReady;
        string taggableScope = MatchTaggableScope();
        string? reason = MediaStampBlocked(loaded);
        string? allReason = MediaStampBlocked(loaded, all: true)
            ?? (_taggableTiles.Length == 0 ? taggableScope : null);
        int selected = _grid.Selection.Count;
        string? selectionReason = reason ?? (selected == 0 ? Texts.T("media.selection.reason.none")
            : notSaved == selected ? Texts.T("media.selection.note.noneSaved") : null);
        int stampTags = _mediaStamp?.Resolve(loaded?.Snapshot).Count ?? 0;
        string empty = Texts.T("tags.quick.archive.emptyStamp");
        string? menuScope = scopeReady ? taggableScope : null;
        SetStampAction(_tagAllMatches, MediaStampBar.TagAll, Texts.T("media.matches.tag"), allReason, menuScope);
        SetStampAction(_stampAllMatches, MediaStampBar.StampAll, Texts.T("media.matches.stamp"),
            allReason ?? (stampTags == 0 ? empty : null), menuScope);
        string stampLabel = stampTags == 0 ? CommandCatalog.Label(QuickTagCommands.StampApply)
            : Texts.T("media.selection.stampCount", GroupCount(stampTags));
        bool fitChanged = _stampHasTags != (stampTags > 0) || !Equals(_selStamp.Content, stampLabel);
        _stampHasTags = stampTags > 0;
        SetStampAction(_selStamp, QuickTagCommands.StampApply, stampLabel, selectionReason ?? (stampTags == 0 ? empty : null));
        // Keep the caption's fit stable during filter updates. Index progress already has its own status.
        if (_building == null && !_filterFailed && (StampScopeTotal > 0 || _filterActive))
        {
            string countScope = TagServices != null
                ? Texts.T("media.matches.summary", GroupCount(StampScopeTotal), GroupCount(_taggableTiles.Length))
                : Texts.T("media.matches.count", GroupCount(StampScopeTotal));
            string pendingScope = Texts.T("media.matches.updating");
            UpdateMatchContext(scopeReady ? countScope : pendingScope, scopeReady ? pendingScope : countScope);
        }
        else UpdateMatchContext(null, null);
        bool undoFocused = _stampUndo.IsKeyboardFocusWithin;
        _stampUndo.Content = Texts.T("tags.quick.undo");
        _stampUndo.IsVisible = _mediaStampRun?.HasUndo == true;
        _stampUndo.IsEnabled = !_selectionBusy && _mediaStampRun?.CanUndo == true;
        if (undoFocused && !_stampUndo.IsVisible) FocusStampOrigin();
        _stampStatus.Text = _mediaStampRun?.StatusText;
        _stampStatus.IsVisible = !string.IsNullOrEmpty(_stampStatus.Text);
        if (fitChanged) RefreshWorkView();
        if (_stampRequest is { } pending)
        {
            if (allReason != null || !SameStamp(pending, _mediaStamp, loaded?.Snapshot)) DismissStampAsk();
            else LocalizeStampAsk(pending);
        }
        UpdateStampFeedbackVisibility();
    }

    private static string GroupCount(int count) => count.ToString("N0", Texts.Culture);

    private string MatchTaggableScope() => Texts.T("media.matches.taggable", GroupCount(_taggableTiles.Length), GroupCount(StampScopeTotal));

    private static void SetStampAction(Button button, string command, string label, string? reason, string? scope = null)
    {
        button.Content = label;
        button.IsEnabled = reason == null;
        button.Tag = reason;
        string tip = CommandBindings.Tooltip(command, reason, label, keyContext: "media");
        if (scope != null && scope != reason) tip = scope + " · " + tip;
        ToolTip.SetTip(button, tip);
        ToolTip.SetShowOnDisabled(button, true);
        AutomationProperties.SetName(button, label);
        AutomationProperties.SetHelpText(button, tip);
    }

    private string? MediaStampBlocked(PrivateTagLoadSnapshot? loaded, bool all = false)
    {
        if (_lifetime.IsCancellationRequested || _selectionBusy || loaded?.State != PrivateTagLoadState.Ready)
            return Texts.T("media.selection.reason.unavailable");
        return (all ? !MatchProjectionReady : _building != null || MatchQueryPending || (_presentPending && !_presentPendingKeepsView))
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
        bool all = command != QuickTagCommands.StampApply;
        if (TagServices is not { } services) return;
        PrivateTagLoadSnapshot loaded = services.Load();
        if (MediaStampBlocked(loaded, all) != null) return;
        IReadOnlyList<MediaLibraryTile> scope = all ? _tiles : SelectedTiles;
        MediaLibraryTile[] tiles = all ? _taggableTiles : scope.Select(MatchingTagTile).Where(CanTagTile).ToArray();
        if (tiles.Length == 0)
        {
            ShowSelectionNote(all ? MatchTaggableScope() : Texts.T("media.selection.note.noneSaved"));
            return;
        }
        int total = all ? StampScopeTotal : scope.Count;
        int files = tiles.Length;
        string CountLabel() => MediaStampRun.ScopeLabel(files, total);
        if (command == MediaStampBar.TagAll)
        {
            DismissStampAsk();
            CancellationToken query = _matchQuery.Token;
            OpenActions.Start(() => OpenSelectionTagPopoverAsync(tiles, origin, QuickTagInitialFocus.TagInput, services, CountLabel(),
                matchQuery: query), command);
            return;
        }
        QuickTagPopoverOptions options = TagPopoverOptions?.Invoke(TagContext.Empty) ?? new();
        TagId[] tags = options.Stamp?.Resolve(loaded.Snapshot).Select(tag => tag.Id).ToArray() ?? [];
        if (tags.Length == 0) return;
        if (all)
        {
            // Freeze the projection and stamp before showing the question. No write is started here.
            DismissExportAllAsk();
            DismissQueueAsk();
            StampRequest request = new(scope, tiles, total, _stampBoundaryVersion, services, tags);
            _stampRequest = request;
            LocalizeStampAsk(request);
            _stampAsk.IsVisible = true;
            UpdateStampFeedbackVisibility();
            // Let the menu close and restore its anchor first. Cancel, not Write, gets the initial focus.
            Dispatcher.UIThread.Post(() => { if (ReferenceEquals(_stampRequest, request)) _stampNo.Focus(NavigationMethod.Tab); }, DispatcherPriority.Background);
            return;
        }
        StartStampRun(options, NewSelectionTagSession(tiles, services), CountLabel, command);
    }

    private void LocalizeStampAsk(StampRequest request)
    {
        _stampQuestion.Text = Texts.T("media.matches.stampQuestion", GroupCount(request.Tiles.Length), GroupCount(request.Total), GroupCount(request.Tags.Length));
        _stampYes.Content = Texts.T("media.matches.stampConfirm");
        _stampNo.Content = Texts.T("media.exportAll.confirm.no");
        AutomationProperties.SetHelpText(_stampYes, _stampQuestion.Text);
        AutomationProperties.SetHelpText(_stampNo, _stampQuestion.Text);
    }

    private void FocusStampOrigin()
    {
        if (_more.IsEffectivelyVisible && _more.Focus(NavigationMethod.Tab)) return;
        FocusGrid();
    }

    private void DismissStampAsk()
    {
        bool focused = _stampAsk.IsKeyboardFocusWithin;
        _stampRequest = null;
        _stampAsk.IsVisible = false;
        UpdateStampFeedbackVisibility();
        if (focused && !_lifetime.IsCancellationRequested) FocusStampOrigin();
    }

    private void DismissMatchAsks()
    {
        DismissStampAsk();
        DismissQueueAsk();
        DismissExportAllAsk();
    }

    private void UpdateStampFeedbackVisibility() => _stampFeedback.IsVisible = _stampAsk.IsVisible || _stampStatus.IsVisible || _stampUndo.IsVisible;

    private bool DismissStampOnEscape(KeyEventArgs e)
    {
        if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || _stampRequest == null) return false;
        DismissStampAsk();
        e.Handled = true;
        return true;
    }

    private static bool SameStamp(StampRequest request, QuickTagStamp? stamp, PrivateTagStoreSnapshot? snapshot) =>
        stamp != null && request.Tags.SequenceEqual(stamp.Resolve(snapshot).Select(tag => tag.Id));

    private void ConfirmStampAll()
    {
        StampRequest? request = _stampRequest;
        DismissStampAsk();
        if (request == null) return;
        RefreshContentBoundary();
        if (!ReferenceEquals(request.Projection, _tiles) || request.Total != StampScopeTotal ||
            request.Boundary != _stampBoundaryVersion || !ReferenceEquals(request.Services, TagServices) ||
            MediaStampBlocked(request.Services.Load(), all: true) != null) return;
        QuickTagPopoverOptions options = TagPopoverOptions?.Invoke(TagContext.Empty) ?? new();
        MediaSelectionTagSession target = NewSelectionTagSession(request.Tiles, request.Services);
        if (options.Stamp is not { } stamp || !SameStamp(request, stamp, target.Snapshot)) return;
        // The confirmation's stamp also stays fixed during the joined write and its completion check.
        options = options with { Stamp = new QuickTagStamp(stamp.ToNames(), stamp.Capacity) };
        Func<StampCompletionCheck>? completion = request.Services.AllowsWrite is { } allows
            ? () => CaptureViewStampCompletion(target.Subjects(), allows) : null;
        StartStampRun(options, target, () => MediaStampRun.ScopeLabel(request.Tiles.Length, request.Total), MediaStampBar.StampAll, completion,
            _matchQuery.Token);
    }

    private void StartStampRun(QuickTagPopoverOptions options, MediaSelectionTagSession target, Func<string> scope,
        string command, Func<StampCompletionCheck>? completion = null, CancellationToken query = default)
    {
        MediaStampRun run = new(options, QuickTagTarget.For(target, completion), scope, _mediaStampRun);
        _mediaStampRun = run;
        OpenActions.Start(() => ApplyMediaStampAsync(run, target, query), command);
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

    private async Task ApplyMediaStampAsync(MediaStampRun run, MediaSelectionTagSession target, CancellationToken query)
    {
        using CancellationTokenSource write = CancellationTokenSource.CreateLinkedTokenSource(_lifetime, query);
        _mediaStampWrite = write;
        try
        {
            await RunMediaStampAsync(async () =>
            {
                _mediaStampRun = await run.ApplyAsync(write.Token, () => !target.HasUnconfirmedWrites);
            });
        }
        finally { _mediaStampWrite = null; }
    }

    private void StartMediaStampUndo()
    {
        if (_selectionBusy || _lifetime.IsCancellationRequested || _mediaStampRun is not { CanUndo: true } run) return;
        OpenActions.Start(() => RunMediaStampAsync(() => run.UndoAsync(_lifetime)), "media.stamp.undo");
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
        DismissStampAsk();
        _matchQuery.Cancel();
        _matchQuery.Dispose();
        if (_mediaStamp != null) _mediaStamp.Changed -= UpdateMediaStampBar;
        _mediaStampRun?.Dispose();
    }
}
