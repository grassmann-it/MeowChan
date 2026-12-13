using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan;

// Tagging from the tagging page (TG1): "Tag…" for one entry, "Tag together…" for several (the same quick tag popover and advanced
// dialog as the media page's selection, one write per change, thread tags never involved) and "Apply tag stamp" to the selection. The
// entries come from the queue (every queue entry carries its byte identity, so no file is hashed here). A saved Booru original
// uses its private local tag slot. The shell hands over the tag services; without them the commands are off.
public sealed partial class TaggingPage
{
    private QuickTagPopover? _tagPopover;
    private MediaSelectionTagDialog? _tagDialog;
    private readonly Button _stampUndo = new TaggingActivationButton() { Name = "TaggingStampUndo", IsVisible = false };
    private readonly WrapPanel _taggingFeedback = new() { Name = "TaggingFeedback", IsVisible = false,
        [!WrapPanel.ItemSpacingProperty] = new DynamicResourceExtension("Workspace.Space.8"),
        [!WrapPanel.LineSpacingProperty] = new DynamicResourceExtension("Workspace.Space.4") };
    private MediaStampRun? _selectionStampRun;
    private bool _tagBusy;

    /// <summary>The profile's tag services, bound for the lifetime of the page. Null disables tagging.</summary>
    internal MediaSelectionTagServices? TagServices { get; init; }
    /// <summary>The shell's saved quick tag limits, ranking and shared stamp (unbound: the built-in defaults).</summary>
    internal Func<TagContext, QuickTagPopoverOptions>? TagPopoverOptions { get; set; }
    /// <summary>The Danbooru catalog for the source tag group of the popover's field.</summary>
    internal Func<BooruCatalogSnapshot?>? ReadBooruCatalog { get; set; }
    /// <summary>
    /// The rating row of R's popover ("Rate and tag…") over the selected entries' media (the shell's decision session, the media page's); null: R opens the
    /// popover without the stars. The token ends with the popover or a content boundary change; a cancellable token also makes the
    /// shell check the content boundary at each rating write.
    /// </summary>
    internal Func<IReadOnlyList<MediaLibraryEntry>, QuickTagInitialFocus, CancellationToken, QuickTagPopoverDecision?>? DecisionForEntries { get; set; }

    /// <summary>The quick tag popover while it is open (smokes).</summary>
    internal QuickTagPopover? TagPopover => _tagPopover;
    /// <summary>The advanced dialog while it is open (smokes).</summary>
    internal MediaSelectionTagDialog? TagDialog => _tagDialog;

    private bool CanTag => TagServices != null && !_tagBusy && !_queueWork.Ended && _queueWork.Loaded && _queueWork.LoadError == null;

    private MediaSelectionTagSession? NewTagSession(IReadOnlyList<TaggingQueueRow> taggable, out IReadOnlyList<MediaLibraryTile> tiles)
    {
        tiles = taggable.Select(row => TaggingThumbnails.TileOf(Effective(row.Item))).ToArray();
        if (TagServices is not { } services || tiles.Count == 0) return null;
        return new MediaSelectionTagSession(MediaLibraryTagging.Candidates(tiles), services);
    }

    private TagContext TagContextFor(TaggingQueueRow lead, bool selection)
    {
        MediaLibraryEntry[] shown = _rows.Select(row => EntryOf(row.Item)).ToArray();
        int index = _rows.ToList().FindIndex(row => row.Key == lead.Key);
        return QuickTagPopoverContext.ContextOf(EntryOf(lead.Item), shown, index, selection);
    }

    /// <summary>
    /// "Tag…" and "Tag together…": the quick tag popover over the selected entries (the lead for one), anchored at <paramref name="anchor"/>
    /// (the list by default). "Advanced…" opens the dialog that lists every occurrence.
    /// </summary>
    internal Task TagSelectionAsync(Control? anchor = null, bool includeRating = false)
    {
        if (Lead is not { } lead) return Task.CompletedTask;
        if (Selected.Count == 1 && _taggingPanel is { IsEffectivelyVisible: true, CanExposeStageSections: true } panel
            && _panelRow?.Key == lead.Key && (PendingPanelCursorKey ?? lead.Key) == lead.Key && RowsAllowed([lead]))
            return panel.EditTagsFromShortcutAsync();
        return TagRowsAsync(Selected, lead, anchor, includeRating, CancellationToken.None);
    }

    internal Task TagRowAsync(TaggingQueueRow row, Control anchor, CancellationToken token) =>
        TagRowsAsync([row], row, anchor, false, token, PendingPanelCursorKey);

    private async Task TagRowsAsync(IReadOnlyList<TaggingQueueRow> rows, TaggingQueueRow lead, Control? anchor,
        bool includeRating, CancellationToken token, TagQueueKey? focusAfterClose = null)
    {
        if (!CanTag || token.IsCancellationRequested) return;
        IReadOnlyList<TaggingQueueRow> taggable = TaggingRowCommands.Taggable(rows);
        if (NewTagSession(taggable, out IReadOnlyList<MediaLibraryTile> tiles) is not { } session) return;
        bool together = taggable.Count > 1;
        static bool Usable(Control? control) => control != null && control.IsAttachedToVisualTree() && control.IsEffectivelyVisible;
        Control host = Usable(anchor) ? anchor! : ActiveList;
        TagContext context = TagContextFor(taggable.Contains(lead) ? lead : taggable[0], selection: together);
        QuickTagPopoverOptions options = TagPopoverOptions?.Invoke(context) ?? QuickTagPopoverOptions.Defaults(context);
        options = options with { Stamp = _queueWork.StampForActiveScope() };
        Func<bool> personScope = CaptureTaggingPersonScope(token);
        int selectedCount = rows.Count;
        string label = tiles.Count < selectedCount ? Texts.T("tagging.page.selection.editable", tiles.Count, selectedCount)
            : together ? Texts.T("media.selection.count", tiles.Count) : taggable[0].Name;
        _tagBusy = true;
        _spaceRow = null;
        UpdateActions();
        QuickTagPopoverCloseReason reason = QuickTagPopoverCloseReason.Stale;
        QuickTagPopover? shown = null;
        QuickTagPopoverDecision? decision = null;
        // Rating writes of this popover end with it, with the page and with a change of the content boundary.
        using CancellationTokenSource decisionLifetime = CancellationTokenSource.CreateLinkedTokenSource(token, BoundaryToken());
        bool released = false;
        // The busy flag ends with the popover (R or Ctrl+Shift+T right after Esc opens it again), not with this method's continuation.
        void Release()
        {
            if (released) return;
            released = true;
            if (shown == null || ReferenceEquals(_tagPopover, shown)) _tagPopover = null;
            _tagBusy = false;
            if (!_queueWork.Ended) { UpdateActions(); QueuePanelFollow(); }
        }
        try
        {
            // R offers rating on top of the focused tag field.
            if (includeRating)
                decision = DecisionForEntries?.Invoke(rows.Select(row => EntryOf(row.Item)).ToArray(), QuickTagInitialFocus.TagInput,
                    decisionLifetime.Token);
            QuickTagPopoverOptions openOptions = options with
            {
                ReadSourceTags = ReadBooruCatalog,
                PerformersAvailable = TagServices?.Persons != null,
                IsCurrent = () => !_queueWork.Ended && IsEffectivelyVisible && !decisionLifetime.IsCancellationRequested,
                RestoreFocus = true,
                FocusFallback = method => FocusListNow(focusAfterClose ?? lead.Key, method),
                Name = "TaggingTagPopover",
                TooltipKeyContext = "tagging",
                DockHeader = _taggingPanel?.DockDragHeader is { IsEffectivelyVisible: true } header ? header : null,
                Decision = decision
            };
            using QuickTagSession quick = options.NewSession(QuickTagTarget.For(session));
            QuickTagPopover popover = QuickTagPopover.Open(host, quick, label, openOptions);
            shown = popover;
            _tagPopover = popover;
            popover.WhenClosed(Release);
            reason = await popover.Result;
        }
        finally
        {
            Release();
            // The rating write can finish after the popover closes and the user has selected another row.
            if (shown != null) await shown.DecisionWrite;
            decisionLifetime.Cancel();
            if (!_queueWork.Ended && (session.Changed || decision?.HasChanged?.Invoke() == true))
            {
                if (QuickTagPopover.Current is { } next) next.WhenClosed(() => { if (!_queueWork.Ended) Show(keepScroll: true); });
                else Show(keepScroll: true);
            }
        }
        if ((reason is QuickTagPopoverCloseReason.Advanced or QuickTagPopoverCloseReason.Performers) && !_queueWork.Ended && !token.IsCancellationRequested)
        {
            bool performersOnly = reason == QuickTagPopoverCloseReason.Performers;
            if (performersOnly && !personScope()) return;
            await TagRowsDialogAsync(token.CanBeCanceled || performersOnly ? rows : Selected, performersOnly, token,
                focusAfterClose ?? lead.Key, personScope);
        }
    }

    /// <summary>
    /// R ("Rate and tag…", audit 16.11.2026: the key did nothing on this page): the "Tag…" popover over the selection (the entry the key came from when it is
    /// not selected yet), with the stars of the selected media on top and the tag field focused. When the entries cannot be tagged now the status line says why.
    /// </summary>
    internal Task RateAndTagByKeyAsync(Control? anchor)
    {
        if (_queueWork.Ended) return Task.CompletedTask;
        string id = Selected.Count > 1 ? TaggingCommands.TagTogether : TaggingCommands.Tag;
        if (!CanRowCommand(id) || Lead == null)
        {
            if (TaggingRowCommands.Evaluate(id, CommandContext()).Reason is { Length: > 0 } reason) ShowStatus(reason);
            else ShowStatus(MeowChan.Desktop.MediaActions.MediaMenuReasons.Unavailable);
            return Task.CompletedTask;
        }
        return TagSelectionAsync(anchor, includeRating: true);
    }

    // The count button can disappear after the first tag was saved. Return to the sidebar cursor
    // or the edited row, which can be outside the current selection.
    private bool FocusListNow(TagQueueKey preferred, NavigationMethod method = NavigationMethod.Unspecified)
    {
        if (_queueWork.Ended || !ActiveList.IsEffectivelyVisible) return false;
        if (RowForPanel(preferred) is { } row)
        {
            ActiveList.ScrollIntoView(row);
            if (ActiveList.ContainerFromItem(row) is Control target && target.Focus(method)) return true;
        }
        if (ActiveList.SelectedIndex >= 0 && ActiveList.ContainerFromIndex(ActiveList.SelectedIndex) is Control selected && selected.Focus(method)) return true;
        return ActiveList.Focus(method);
    }

    /// <summary>Adds or removes an own tag on the occurrences of the selection; the dialog lists them and tags all by default.</summary>
    internal Task TagSelectionDialogAsync() => TagRowsDialogAsync(Selected);

    private Func<bool> CaptureTaggingPersonScope(CancellationToken token)
    {
        var scope = (Filter, _selectedGroupId, _ungroupedSelected, Scope);
        HashSet<TagQueueKey>? selection = token.CanBeCanceled ? null : Selected.Select(row => row.Key).ToHashSet();
        return () => !_queueWork.Ended && IsEffectivelyVisible && !token.IsCancellationRequested
            && scope == (Filter, _selectedGroupId, _ungroupedSelected, Scope)
            && (selection == null || selection.SetEquals(Selected.Select(row => row.Key)));
    }

    private async Task TagRowsDialogAsync(IReadOnlyList<TaggingQueueRow> rows, bool performersOnly = false,
        CancellationToken scope = default, TagQueueKey? returnTo = null, Func<bool>? personCurrent = null)
    {
        if (!CanTag || TopLevel.GetTopLevel(this) is not Window owner) return;
        IReadOnlyList<TaggingQueueRow> taggable = TaggingRowCommands.Taggable(rows);
        if (NewTagSession(taggable, out IReadOnlyList<MediaLibraryTile> tiles) is not { } session) return;
        DesktopSessionHost? host = TagServices?.Persons;
        using CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(scope, BoundaryToken());
        Func<bool> current = personCurrent ?? CaptureTaggingPersonScope(scope);
        Task ShowPerformers(Window parent) => MediaPersonEditor.ShowAsync(parent, host!,
            MediaPersonEditor.RowsOf(session, MediaSelectionTagDialog.Describe), current, lifetime.Token);
        _tagBusy = true;
        UpdateActions();
        try
        {
            if (performersOnly && host != null) await ShowPerformers(owner);
            else
            {
                using MediaSelectionTagDialog dialog = new(session, tiles.Count, ReadBooruCatalog, host != null ? ShowPerformers : null);
                _tagDialog = dialog;
                await dialog.ShowDialog(owner);
            }
        }
        finally
        {
            _tagDialog = null;
            _tagBusy = false;
            if (!_queueWork.Ended)
            {
                if (session.Changed) Show();
                else UpdateActions();
                if (returnTo is { } key && !scope.IsCancellationRequested) FocusListNow(key);
            }
        }
    }

    /// <summary>
    /// Gives the selected entries the stamp's missing tags and offers one undo step for the writes that succeeded.
    /// </summary>
    internal async Task ApplyStampToSelectionAsync()
    {
        if (!CanTag || !_queueWork.HostReady || Lead is not { } lead) return;
        IReadOnlyList<TaggingQueueRow> selected = Selected;
        IReadOnlyList<TaggingQueueRow> taggable = TaggingRowCommands.Taggable(selected);
        if (NewTagSession(taggable, out _) is not { } session) return;
        if (session.Snapshot == null)
        {
            ShowStatus(Texts.T("tags.unavailable"));
            UpdateStampUndo();
            return;
        }
        TagContext context = TagContextFor(taggable.Contains(lead) ? lead : taggable[0], selection: taggable.Count > 1);
        QuickTagPopoverOptions options = TagPopoverOptions?.Invoke(context) ?? QuickTagPopoverOptions.Defaults(context);
        QuickTagStamp? stamp = _queueWork.StampForActiveScope();
        options = options with { Stamp = stamp == null ? null : new QuickTagStamp(stamp.ToNames(), stamp.Capacity) };
        int files = session.Subjects().Count;
        int total = selected.Count;
        MediaStampRun run = new(options, QuickTagTarget.For(session), () => MediaStampRun.ScopeLabel(files, total), _selectionStampRun);
        _selectionStampRun = run;
        CancellationToken token = _lifetime.Token;
        await RunSelectionStampAsync(async () =>
        {
            MediaStampRun completed = await run.ApplyAsync(token);
            if (token.IsCancellationRequested) completed.Dispose();
            else _selectionStampRun = completed;
            return session.Changed;
        });
    }

    private Control BuildTaggingFeedback()
    {
        AutomationProperties.SetAutomationId(_stampUndo, _stampUndo.Name);
        CommandBindings.EnsureIconBeforeText(_stampUndo, "corner-up-left");
        _stampUndo.Click += (_, _) => OpenActions.Start(UndoSelectionStampAsync, "tagging.stamp.undo");
        _taggingFeedback.Children.AddRange([_status, _stampUndo]);
        return _taggingFeedback;
    }

    private bool CanUndoSelectionStamp => !_tagBusy && !_queueWork.Ended && _queueWork.HostReady
        && _selectionStampRun?.HasUndo == true && TagServices?.Load().State == PrivateTagLoadState.Ready;

    private void UpdateStampUndo()
    {
        _stampUndo.IsVisible = !_queueWork.Ended && _queueWork.HostReady && _selectionStampRun?.HasUndo == true;
        _stampUndo.IsEnabled = CanUndoSelectionStamp;
        UpdateTaggingFeedbackVisibility();
    }

    private void UpdateTaggingFeedbackVisibility() => _taggingFeedback.IsVisible = _status.IsVisible || _stampUndo.IsVisible;

    private async Task UndoSelectionStampAsync()
    {
        if (!CanUndoSelectionStamp || _selectionStampRun is not { } run) return;
        if (_stampUndo.IsKeyboardFocusWithin) FocusContent();
        CancellationToken token = _lifetime.Token;
        await RunSelectionStampAsync(async () =>
        {
            await run.UndoAsync(token);
            return true;
        });
    }

    private async Task RunSelectionStampAsync(Func<Task<bool>> action)
    {
        bool refresh = false;
        _tagBusy = true;
        UpdateActions();
        try { refresh = await action(); }
        finally
        {
            _tagBusy = false;
            if (!_queueWork.Ended)
            {
                ShowStatus(_selectionStampRun?.StatusText);
                if (refresh) Show();
                else UpdateActions();
            }
        }
    }

    private void EndTagging()
    {
        _selectionStampRun?.Dispose();
        _selectionStampRun = null;
        UpdateStampUndo();
        _tagPopover?.Close(QuickTagPopoverCloseReason.Stale);
        _tagDialog?.CloseForLifetime();
    }
}
