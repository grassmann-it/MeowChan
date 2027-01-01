using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan.Desktop;

// The quick tag panel (PLAN-SCHNELL-TAGGEN §1.1, decision E1): the Tags segment of the gallery side panel host (V2,
// GalleryViewer.SidePanel.cs). The bordered slot (_contextPanel) shares the auto-hide hold, the work-view policy row
// "gallery.post-panel" and the focus handling. The Tags segment docks when the viewer is narrow or short.
// Post and tags exclude each other (P and the Post segment switch to the
// post, Ctrl+Shift+T and the Tags segment to the tags); the host's × closes both.
// The viewer shows state and raises requests; everything that touches the tag store lives in the owner (IGalleryTagPanelOwner).
internal sealed partial class GalleryViewer
{
    private const string TagPanelName = "GalleryTagPanel";
    private static readonly GalleryTagUnavailableTarget RestrictedTagTarget = new(null);
    private GalleryTagPanelController? _tagController;
    private QuickTagSurface? _tagSurface;
    private bool _announcedBlockedTagKey;
    private GalleryThreadTagSection? _threadSection;
    private GalleryThreadDock? _threadDock;
    private Func<string?>? _threadDockResult;
    private GalleryEntryKey? _threadDockEntry;
    private int _threadDockNavigation;
    private TextBlock? _tagReason;
    // Favorite and rating of the panel's targets (PT6): the row above the field; null when the owner offers none.
    private GalleryDecisionRow? _decisionRow;
    private IGalleryTagPanelOwner? _tagOwner;
    // The media marked in the gallery (Shift+Page Down, E4): gallery state, kept while the panel closes and opens again.
    private GalleryMarks? _marks;
    private bool _tagPanelOpen;
    private int _threadDockHeight = Config.GalleryThreadDockHeightDefault;
    internal event Action<TagId>? MediaTagFilterRequested;
    internal event Action<bool>? ThreadDockExpandedChanged;
    internal bool ThreadDockExpanded { get; set; }
    internal int ThreadDockHeight
    {
        get => _threadDockHeight;
        set
        {
            int height = Math.Clamp(value, Config.GalleryThreadDockHeightMinimum, Config.GalleryThreadDockHeightMaximum);
            if (height == _threadDockHeight) return;
            _threadDockHeight = height;
            if (_threadDock != null)
            {
                _threadDock.MaximumHeight = height;
                _tagSurface?.InvalidateMeasure();
            }
        }
    }

    /// <summary>True while the tag panel (not the post panel) holds the slot.</summary>
    internal bool IsTagPanelOpen => _tagPanelOpen;
    internal QuickTagSurface? TagSurface => _tagSurface;
    internal GalleryTagPanelController? TagPanelController => _tagController;
    /// <summary>The favorite and rating row above the tag field; null while the panel is closed or its owner offers no decisions.</summary>
    internal GalleryDecisionRow? DecisionRow => _tagPanelOpen ? _decisionRow : null;
    /// <summary>The media marked for one tag change; null until the tag panel was opened once.</summary>
    internal GalleryMarks? Marks => _marks;

    /// <summary>
    /// True while a favorite and rating row is on the screen: the Tags segment's row (PT6) or the Post segment's (review 15.11.). The row then
    /// shows the rating, the info line does not (QW5); with no panel open the info line is the only place that shows it.
    /// </summary>
    internal bool DecisionRowVisible => _tagPanelOpen ? _decisionRow != null : PostContextVisible && _entry != null;

    // While the tag panel holds the slot the post context is neither built nor current.
    private bool PostContextVisible => _contextOpen && !_tagPanelOpen;

    // A refresh may still be reading metadata for this exact medium. Its existing editor can be shown
    // immediately, with writes held until the refresh completes.
    private bool CanReuseQueueTagTargetDuringRefresh(GalleryEntry entry) => _tagging != null && _detailsPending
        && _tagController is { } controller && ReferenceEquals(controller.Entry, entry) && controller.Session.Snapshot != null;

    /// <summary>
    /// Opens the tag panel for the medium shown now (or focuses its field when it is open): it takes the slot of the post panel, follows
    /// the gallery from medium to medium and stays open. No-op without a medium.
    /// </summary>
    internal void ShowTagPanel(IGalleryTagPanelOwner owner, bool focusField = true)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (_terminalRetirement || _entry is not { } entry || AllowsMedia?.Invoke(entry) == false) return;
        _tagOwner = owner;
        if (_tagPanelOpen)
        {
            if (focusField) _tagSurface?.FocusField();
            return;
        }
        bool expandThreadSection = _focusThreadSectionOnTagPanelOpen;
        bool focusThreadSection = focusField && expandThreadSection;
        _focusThreadSectionOnTagPanelOpen = false;
        if (_tagSurface is { } parked && _tagController is { } parkedController)
        {
            _tagPanelOpen = true;
            if (!_detailsPending) RetargetTagPanel(entry, refreshTarget: true);
            else parked.AwaitingFirstTarget = true;
            CoupleTaggingPanel(parked, parkedController);
            if (expandThreadSection) _threadDock?.SetExpanded(true);
            if (!_detailsPending) RefreshTagPanelInfo(entry);
            parked.FocusOnAttach = focusField && !focusThreadSection;
            PresentTagPanel(parked);
            if (focusThreadSection) FocusThreadDockTarget();
            else if (focusField) parked.FocusFieldWithoutScrolling();
            return;
        }
        _marks ??= new GalleryMarks(owner.Options.MarkedMediaLimit);
        TrackThreadDockEntry(entry);
        GalleryTagPanelController controller;
        if (_tagging != null && _taggingUndoController is { } retained)
        {
            controller = retained;
            controller.Session.Retarget(controller.Frame(entry).Target);
        }
        else controller = GalleryTagPanelController.Create(owner, entry, _marks, AllowsMedia);
        QuickTagSurface surface = new(controller.Session, owner.Options, TagPanelName)
        {
            HostRoutesCommands = true,
            HasPictureLayer = true,
            ShortcutContext = _shortcutContext,
            PictureOwnsChordPreview = () => TagScopeActive && (IsKeyboardFocusWithin || _nativeVideoOverlay.IsKeyboardFocusWithin),
            NavigationEnabled = true,
            FillSuggestions = true,
            ReadSourceTags = owner.ReadSourceTags,
            WriteToken = controller.WriteToken,
            FocusOnAttach = focusField && !focusThreadSection,
            AwaitingFirstTarget = _detailsPending
        };
        surface.FilterMediaByTag = MediaTagFilterRequested;
        surface.Suggestions = controller.Suggestions;
        surface.TargetLabel = GalleryTagPanelCommands.LabelOf(entry);
        surface.MarkedCount = _marks.Count;
        surface.UseSidebarHeader();
        StackPanel extra = new() { Spacing = 8, Name = TagPanelName + "Sections" };
        _tagReason = new TextBlock { Name = TagPanelName + "Reason", Classes = { "workspace-meta" }, TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = false };
        surface.FieldNote = _tagReason;
        _threadSection = new GalleryThreadTagSection(TagPanelName + "Thread");
        _threadSection.Refreshed += RefreshThreadDockSummary;
        extra.Children.Add(_threadSection);
        _threadDock = new GalleryThreadDock { MaximumHeight = _threadDockHeight };
        _threadDock.Restored += RefreshThreadDock;
        _threadDock.Header.Click += (_, _) => ToggleThreadDock(returnToMediaField: false);
        surface.SetSidebarDock(_threadDock);
        surface.ExtraContent = extra;
        surface.CloseRequested += CloseTagPanel;
        surface.LeaveToPictureRequested += FocusGallerySurface;
        surface.AdvancedRequested += OnTagAdvancedRequested;
        surface.NavigationRequested += OnTagNavigationRequested;
        surface.MarksClearRequested += OnTagMarksClearRequested;
        surface.ThreadSectionRequested += OnTagThreadSectionRequested;
        surface.CopyPreviousRequested += OnTagCopyPreviousRequested;
        controller.Suggestions.Ready += OnTagSuggestionsReady;
        if (controller.Decisions is { } decisions)
        {
            ClearRatingSaved();
            _decisionRow = new GalleryDecisionRow(TagPanelName + "Decision", compact: true)
            { FieldFocused = () => surface.Input.IsKeyboardFocusWithin, ReturnFocus = () => surface.FocusField(), KeyContext = "gallery",
                ReserveNoticeSpace = ReadMediaDetails != null, CanChange = () => !_detailsPending && !_markedDecisionsPending };
            _decisionRow.UseGallerySidebarChrome();
            _decisionRow.UseTagLayerHints();
            if (ReadMediaDetails != null) _decisionRow.Show(GalleryDecisionView.Empty);
            _decisionRow.FavoriteRequested += OnDecisionFavoriteRequested;
            _decisionRow.RatingRequested += RequestDecisionRating;
            surface.DecisionContent = _decisionRow;
            surface.ExtraUndo = controller.ExtraUndo;
            decisions.Updated += OnDecisionsUpdated;
        }
        _tagController = controller;
        _tagSurface = surface;
        bool IsCurrentPanel() => ReferenceEquals(_tagSurface, surface) && _tagPanelOpen && !_metadataSuspended
            && _entry is { } current && controller.Entry.EntryKey == current.EntryKey && AllowsMedia?.Invoke(current) != false;
        surface.CanEditTarget = () => IsCurrentPanel() && !_detailsPending;
        // Undo already has frozen write targets. A refresh of the current medium's metadata (including after a rating undo)
        // must not block it. The panel and the saved targets still have to pass their own admission checks.
        surface.CanUndoTarget = IsCurrentPanel;
        surface.Session.HoldTarget = HoldTagTargetAsync;
        if (_tagging != null) CoupleTaggingPanel(surface, controller); // the tagging mode's undo and stamp (PT3)
        if (!_detailsPending) ShowUnavailableReason(controller.UnavailableReason);
        surface.LoadSourceTags();
        _tagPanelOpen = true;
        InstallGalleryStampBar(extra);
        if (expandThreadSection) _threadDock.SetExpanded(true);
        else _threadDock.RestoreExpanded(ThreadDockExpanded);
        RefreshThreadDock();
        RefreshTagPanelInfo(entry);
        PresentTagPanel(surface);
        if (focusThreadSection) FocusThreadDockTarget();
    }

    private void PresentTagPanel(QuickTagSurface surface)
    {
        _galleryPostReplies?.Clear();
        _announcedBlockedTagKey = false;
        surface.IsVisible = true;
        surface.PresentLayer(TagLayer, _tagging != null);
        _filmstrip.SetTaggingViewOpen(true); // the filmstrip's "no tags yet" mark follows the tagging view
        _hoverContextOpen = false; // an edge-hover opened post panel would otherwise close the slot behind the tags
        RefreshDecisionRow();
        ApplyChrome(); // the info line's rating yields to the row (QW5)
        _sidePanel.TagContent = surface;
        _sidePanel.Segment = GallerySidePanelSegment.Tags;
        if (_contextOpen)
        {
            OnFooterWorkChanged();
            LayoutContext();
            UpdateContextButton();
            RefreshPlaybackControls();
        }
        else SetContextOpen(true, notify: false);
    }

    /// <summary>Collapses the tag panel and gives the focus back to the picture. A Tag mode stays (Q1-L); <see cref="EndFreeTagMode"/> leaves it.</summary>
    internal void CloseTagPanel()
    {
        if (_tagPanelOpen) SetContextOpen(false, notify: false);
        else if (_tagSurface != null) ReleaseTagPanel();
    }

    private void ParkQueueTagPanel()
    {
        _tagInputFocusEntry = null;
        if (_tagSurface is not { } surface || _tagController is not { } controller) return;
        if (surface.IsKeyboardFocusWithin) FocusGallerySurface();
        _tagPanelOpen = false;
        surface.FocusOnAttach = false;
        surface.Input.Dismiss();
        controller.RetirePanelWork();
        surface.ResetWriteContext(controller.WriteToken);
        UncoupleTaggingPanel(surface, keepUndo: true);
        BindTaggingUndo(controller);
        CancelMarkedDecisionsRead();
        _filmstrip.SetTaggingViewOpen(false);
        _sidePanel.Segment = GallerySidePanelSegment.Post;
        // Keep the queue's editor and undo state. Hide the parked surface before detaching it so
        // IsEffectivelyVisible stays false while unmounted, and let re-mounting restore focus.
        surface.IsVisible = false;
        _sidePanel.TagContent = null;
        _contextDirty = true;
        ApplyChrome();
    }

    // Closing the slot retires the panel controls and writes. A running walk still owns the controller and its undo stacks.
    // True when a tag panel was released, so closing it does not rewrite the post panel's "open" preference.
    private bool ReleaseTagPanel()
    {
        _tagInputFocusEntry = null;
        if (_tagSurface == null)
        {
            if (_terminalRetirement) ReleaseClosedTaggingController();
            return false;
        }
        bool wasOpen = _tagPanelOpen;
        bool keepUndo = _tagging != null && !_terminalRetirement;
        _tagPanelOpen = false;
        CancelMarkedDecisionsRead();
        ReleaseGalleryStampBar();
        _filmstrip.SetTaggingViewOpen(false);
        QuickTagSurface? surface = _tagSurface;
        GalleryTagPanelController? controller = _tagController;
        _tagSurface = null; _tagController = null;
        if (surface != null)
        {
            UncoupleTaggingPanel(surface, keepUndo);
            surface.CloseRequested -= CloseTagPanel;
            surface.LeaveToPictureRequested -= FocusGallerySurface;
            surface.AdvancedRequested -= OnTagAdvancedRequested;
            surface.NavigationRequested -= OnTagNavigationRequested;
            surface.MarksClearRequested -= OnTagMarksClearRequested;
            surface.ThreadSectionRequested -= OnTagThreadSectionRequested;
            surface.CopyPreviousRequested -= OnTagCopyPreviousRequested;
        }
        if (controller != null)
        {
            controller.Suggestions.Ready -= OnTagSuggestionsReady;
            if (keepUndo)
            {
                controller.RetirePanelWork();
                BindTaggingUndo(controller);
            }
        }
        if (controller?.Decisions != null) controller.Decisions.Updated -= OnDecisionsUpdated;
        if (_decisionRow != null)
        {
            _decisionRow.FavoriteRequested -= OnDecisionFavoriteRequested;
            _decisionRow.RatingRequested -= RequestDecisionRating;
            if (surface != null) { surface.ExtraUndo = null; surface.DecisionContent = null; }
            _decisionRow = null;
        }
        if (surface != null) surface.IsVisible = false;
        if (ReferenceEquals(_sidePanel.TagContent, surface)) _sidePanel.TagContent = null;
        _sidePanel.Segment = GallerySidePanelSegment.Post;
        if (_threadSection != null) _threadSection.Refreshed -= RefreshThreadDockSummary;
        _threadSection?.Dispose();
        surface?.Dispose();
        if (!keepUndo && controller != null)
        {
            if (ReferenceEquals(controller, _taggingUndoController)) BindTaggingUndo(null);
            controller.Dispose();
        }
        _threadSection = null;
        if (_threadDock != null) _threadDock.Restored -= RefreshThreadDock;
        _threadDock = null; _tagReason = null;
        ApplyChrome(); // the row is gone: the info line shows the rating again (QW5)
        // The post context was not kept current meanwhile.
        _contextDirty = true;
        OnFreeTagPanelCollapsed(); // Q1-L: a Tag mode without a walk survives its panel; the way back to the input is offered
        RefreshPanelCounter();
        return wasOpen;
    }

    private void RefreshTagPanelEntries(GalleryEntry current, IReadOnlyList<GalleryEntry> entries)
    {
        if (!_detailsPending) TrackThreadDockEntry(current);
        _marks?.RetainEntries(entries);
        _tagController?.RestrictToEntries(entries);
        // A metadata refresh normally keeps the last target until the read finishes.
        // A changed content boundary must revoke it before handing out a fresh write token.
        if (_detailsPending)
        {
            (_tagController ?? _taggingUndoController)?.Session.Retarget(RestrictedTagTarget);
            if (_tagSurface is { } pendingSurface) pendingSurface.MarkedCount = _marks?.Count ?? 0;
        }
        _galleryBulkTagPopover?.Close(QuickTagPopoverCloseReason.Stale);
        if (!_tagPanelOpen && _taggingUndoController is { } retained)
        {
            if (_tagController == null) retained.RestrictToEntries(entries);
            else _tagSurface?.ResetWriteContext(retained.WriteToken);
            if (!_detailsPending) retained.Session.Retarget(retained.Frame(current).Target);
            BindTaggingUndo(retained);
            RefreshTaggingBack();
        }
        if (_galleryStampRun is { } run && _tagOwner is { } owner)
            run.RetainUndoSubjects(GalleryTagPanelController.TagSubjectsOfEntries(owner, entries));
        if (!_tagPanelOpen || _tagController is not { } controller || _tagSurface is not { } surface) return;

        surface.ResetWriteContext(controller.WriteToken);
        if (ReferenceEquals(_taggingSurface, surface)) CoupleTaggingPanel(surface, controller);
        if (_detailsPending) return;
        _decisionRow?.SetError(null);
        GalleryTagPanelFrame frame = controller.Frame(current);
        ApplyTagPanelFrame(frame, surface);
        RefreshThreadDock();
    }

    // P: while the tag panel holds the slot the post takes it over (and is remembered as open); otherwise the plain toggle.
    private void ToggleContext()
    {
        if (!_tagPanelOpen) { SetContextOpen(!_contextOpen); return; }
        ShowPostSegment();
        FocusGallerySurface();
    }

    /// <summary>
    /// The owner calls this after every medium change (and association switch): the open panel moves to the shown medium with a fresh
    /// target frozen to exactly that entry, its file name and "Medium 4 of 27"; the undo stack and the field's text stay.
    /// </summary>
    internal void RetargetTagPanel(GalleryEntry entry, bool refreshTarget = false, GalleryDecisionView? markedView = null)
    {
        TrackThreadDockEntry(entry);
        // Even an unchanged snapshot must replace the temporary read-only target.
        refreshTarget |= ReferenceEquals((_tagController ?? _taggingUndoController)?.Session.Target, RestrictedTagTarget);
        if (!_tagPanelOpen)
        {
            if (_taggingUndoController is { } retained && (refreshTarget || retained.Entry.EntryKey != entry.EntryKey))
                retained.Session.Retarget(retained.Frame(entry).Target);
            return;
        }
        if (_tagController is not { } controller || _tagSurface is not { } surface) return;
        UpdateGalleryStampBar();
        bool sameMedium = controller.Entry.EntryKey == entry.EntryKey;
        bool firstTarget = surface.AwaitingFirstTarget;
        surface.AwaitingFirstTarget = false;
        if (sameMedium && !refreshTarget && !firstTarget)
        {
            // Only the position may have changed (more threads resolved).
            RefreshPanelCounter();
            PresentDecision();
            RefreshThreadDock();
            return;
        }
        TagKeyLayer previousLayer = TagLayer;
        _decisionRow?.SetError(null);
        GalleryTagPanelFrame frame = controller.Frame(entry);
        surface.Retarget(frame.Target, frame.Label);
        RefreshPanelCounter();
        surface.MarkedCount = controller.Marks.Count;
        ShowUnavailableReason(frame.UnavailableReason);
        RefreshThreadDock();
        PresentDecision();
        // Replacing chips can leave focus nowhere or on the picture. Keep the writing layer in that case. A medium that cannot
        // be tagged has a disabled field: the keys go to the picture instead of nowhere.
        if (previousLayer != TagKeyLayer.Picture && TagLayer == TagKeyLayer.Picture)
        {
            if (surface.Input.IsEffectivelyEnabled) surface.FocusField();
            else FocusGallerySurface();
        }
        surface.PresentLayer(TagLayer, _tagging != null);

        void PresentDecision()
        {
            if (markedView != null) _decisionRow?.Show(markedView);
            else RefreshDecisionRow();
        }
    }

    /// <summary>Reloads the open panel from the store (after the full dialog changed tags of the same medium).</summary>
    internal void ReloadTagPanel()
    {
        if (_detailsPending || !_tagPanelOpen || _tagSurface is not { } surface) return;
        surface.Session.Target.Reload();
        surface.Refresh();
        if (_threadSection is { Model: { } model } section) { model.Reload(); section.Refresh(); }
        else RefreshThreadDockSummary();
    }

    private void ShowUnavailableReason(string? reason)
    {
        if (_tagReason == null) return;
        _tagReason.Text = reason ?? string.Empty;
        _tagReason.IsVisible = !string.IsNullOrEmpty(reason);
    }

    private void OnTagAdvancedRequested()
    {
        if (!_detailsPending) _tagController?.OpenAdvanced();
    }

    private void OnTagNavigationRequested(QuickTagNavigation navigation)
    {
        if (!_detailsPending && _tagController is { } controller && _tagSurface != null)
        {
            // Shift+Page Down marks the shown medium and goes on; Shift+Page Up goes back and takes the mark off the medium it reaches.
            // The shown medium is read from the owner's position, which is current at once, so quick repeats mark each medium once.
            if (navigation == QuickTagNavigation.MarkNext)
            {
                ApplyMarkResult(controller.Mark(controller.ShownEntry()));
                Move(1);
                return;
            }
            if (navigation == QuickTagNavigation.UnmarkPrevious)
            {
                if (controller.PreviousEntry() is not { } previous) return;
                ApplyMarkResult(controller.Unmark(previous));
                Move(-1);
                return;
            }
        }
        int delta = GalleryTagPanelCommands.Delta(navigation);
        if (delta != 0) Move(delta);
    }

    // The counter chip's clear button: every mark goes and the panel writes to the shown medium again.
    private void OnTagMarksClearRequested()
    {
        if (_tagController is not { } controller || _tagSurface is not { } surface) return;
        if (_detailsPending || controller.ClearMarks() == 0) return;
        RetargetForMarks(controller, surface);
        surface.Announce(GalleryTagPanelCommands.ClearedAnnouncement);
        surface.FocusField();
    }

    // A mark request changed (or refused to change) the marks: the target is made again, the chips, the counter and the status say so.
    private void ApplyMarkResult(GalleryMarkResult result)
    {
        if (_tagController is not { } controller || _tagSurface is not { } surface) return;
        if (result.Changed) RetargetForMarks(controller, surface);
        surface.Announce(() => GalleryTagPanelCommands.MarkAnnouncement(result));
    }

    private void RetargetForMarks(GalleryTagPanelController controller, QuickTagSurface surface)
    {
        ApplyTagPanelFrame(controller.Frame(controller.Entry), surface);
    }

    private void ApplyTagPanelFrame(GalleryTagPanelFrame frame, QuickTagSurface surface)
    {
        surface.Retarget(frame.Target, frame.Label);
        // The owner's position may already be on the next medium (a move was requested): the counter names that one.
        RefreshPanelCounter();
        surface.MarkedCount = _marks?.Count ?? 0;
        ShowUnavailableReason(frame.UnavailableReason);
        RefreshDecisionRow();
        UpdateGalleryStampBar();
        RefreshThreadDockSummary();
    }

    private void RefreshTagPanelInfo(GalleryEntry entry)
    {
        if (!_tagPanelOpen || _tagSurface is not { } surface) return;
        int generation = _contextGeneration;
        Button ContextCommand(Panel panel, string name, string label, Action invoke) => Command(panel, name, label, () =>
        {
            if (ReferenceEquals(_tagSurface, surface) && generation == _contextGeneration) invoke();
        });
        surface.SetSidebarInfo(BuildPostInfo(entry, ContextCommand), BuildPostActions(entry, ContextCommand));
    }

    // ---- favorite and rating (PT6) ------------------------------------------------------------------------------------------

    /// <summary>Shows what the panel's targets (every marked medium, else the shown one) carry now; the gallery calls it when a favorite or rating changed elsewhere too.</summary>
    internal void RefreshDecisionRow()
    {
        if (!_tagPanelOpen || _decisionRow is not { } row || _tagController is not { } controller) return;
        if (_detailsPending) return;
        CancelMarkedDecisionsRead();
        if (ReadMediaDetails == null)
        {
            if (controller.DecisionView() is { } view) row.Show(view);
        }
        else if (_marks?.Count is not > 0) row.Show(PostDecisionView());
        else if (controller.Decisions is { } decisions)
        {
            GalleryEntry[] targets = controller.DecisionTargets().ToArray();
            int generation = ++_markedDecisionsGeneration;
            _markedDecisionsPending = true;
            OpenActions.Start(async () =>
            {
                try
                {
                    await _markedDecisionsRead.RunAsync(token => Task.FromResult(decisions.View(targets, token)), view => view.Available,
                        result =>
                        {
                            if (generation != _markedDecisionsGeneration) return;
                            _markedDecisionsPending = false;
                            if (_tagPanelOpen && ReferenceEquals(_decisionRow, row) && !_terminalRetirement && !_metadataSuspended)
                                row.Show(result ?? GalleryDecisionView.Unavailable);
                        }, MediaUnavailableDelayMs, _sessionCancellation);
                }
                finally
                {
                    if (generation == _markedDecisionsGeneration) _markedDecisionsPending = false;
                }
            }, "gallery.tag-panel.marked-decisions");
        }
    }

    private void OnDecisionsUpdated() => RefreshDecisionRow();

    private void OnDecisionFavoriteRequested(bool selected) =>
        RunDecision((decisions, targets, token) => decisions.SetFavoriteAsync(targets, selected, token));

    private void RequestDecisionRating(int? value) =>
        RunDecision((decisions, targets, token) => decisions.SetRatingAsync(targets, value, token));

    /// <summary>
    /// A rating key or button: with the tag panel open it rates the panel's targets (the marked media, else the shown one) as one undoable
    /// step and says what it did in the status line; without the panel it rates the shown medium as before.
    /// </summary>
    private void RequestRating(int? value)
    {
        if (_entry == null || _detailsPending) return;
        RevealForRatingFeedback();
        FlashFavoriteBadge(); // 0 to 5 show the heart and its stars at once, also when the key changes nothing (like M and U)
        if (_tagPanelOpen && _tagController?.Decisions != null) { RequestDecisionRating(value); return; }
        RatingSetRequested?.Invoke(_entry, value);
    }

    // The targets are read when the request is made: paging or marking afterwards never redirects the write.
    private void RunDecision(Func<GalleryDecisionSession, IReadOnlyList<GalleryEntry>, CancellationToken, Task<GalleryDecisionStatus>> run)
    {
        if (!_tagPanelOpen || _detailsPending || _markedDecisionsPending
            || _tagController is not { Decisions: { } decisions } controller || _tagSurface is not { } surface) return;
        int mediaRequest = MediaRequestGeneration;
        IQuickTagTarget target = surface.Session.Target;
        CancellationToken token = controller.WriteToken;
        OpenActions.Start(CompleteAsync, "gallery.decision");

        async Task CompleteAsync()
        {
            GalleryDecisionStatus status = await run(decisions, controller.DecisionTargets(), token);
            // A successful write refreshes metadata for this same medium. The refresh can still be
            // pending here, without invalidating the decision or its confirmation.
            if (token.IsCancellationRequested || _metadataSuspended || mediaRequest != MediaRequestGeneration
                || !ReferenceEquals(surface, _tagSurface) || !ReferenceEquals(target, surface.Session.Target)
                || _entry is not { } entry || AllowsMedia?.Invoke(entry) == false) return;
            bool failed = status.Kind == GalleryDecisionStatusKind.Failed;
            _decisionRow?.SetError(failed ? status.Text() : null);
            if (!failed && status.Kind != GalleryDecisionStatusKind.None) surface.Announce(status.Text);
            RefreshDecisionRow();
        }
    }

    private GalleryEntry? _tagInputFocusEntry;

    private void RestoreTagInputFocus(GalleryEntry entry)
    {
        if (!ReferenceEquals(_tagInputFocusEntry, entry)) return;
        _tagInputFocusEntry = null;
        if (!IsGalleryWindowActive || !TagScopeActive
            || _tagSurface is not { Input.IsEffectivelyEnabled: true, Input.IsKeyboardFocusWithin: false } surface) return;
        // The metadata switch may have left focus on the picture. Leave any new control focus in place.
        IInputElement? focused = TopLevel.GetTopLevel(surface)?.FocusManager?.GetFocusedElement();
        if (focused == null || ReferenceEquals(focused, this) || ReferenceEquals(focused, _nativeVideoOverlay))
            surface.FocusFieldWithoutScrolling();
    }

    internal bool TagScopeActive => _contextOpen && _tagPanelOpen && _sidePanel.Segment == GallerySidePanelSegment.Tags
        && _tagSurface is { IsEffectivelyVisible: true };

    private IdentitySuggestionBox? FocusedTagInput => _tagSurface is { Input.IsKeyboardFocusWithin: true } surface ? surface.Input
        : _threadSection?.Input is { IsKeyboardFocusWithin: true } thread ? thread : null;

    private TagKeyLayer TagLayer => FocusedTagInput != null ? TagKeyLayer.Field
        : _threadSection?.HasFocusedChip == true ? TagKeyLayer.Chip
        : _tagSurface?.FocusZone() switch
        {
            QuickTagFocus.Suggestions => TagKeyLayer.Strip,
            QuickTagFocus.Assigned => TagKeyLayer.Chip,
            _ => TagKeyLayer.Picture
        };

    internal bool OwnsTagWritingKeys(object? source) => TagScopeActive && TagLayer != TagKeyLayer.Picture
        && source is Visual visual && _tagSurface!.IsVisualAncestorOf(visual);

    // The inner TextBox has the new text immediately, before the autocomplete control mirrors it.
    private static bool TagFieldIsEmpty(IdentitySuggestionBox? input, object? source) =>
        string.IsNullOrEmpty(input != null && source is TextBox editor && input.IsVisualAncestorOf(editor) ? editor.Text : input?.Text);

    private bool QuickTagFieldOwnsKey(KeyEventArgs e) => TagScopeActive && FocusedTagInput is { } input
        && TagKeyScope.FieldOwnsKey(e, TagFieldIsEmpty(input, e.Source), input.IsComposing,
            input.HasSuggestionList, ShortcutService.Current.Platform);

    private void OnTagLayerFocus(object? sender, FocusChangedEventArgs e) =>
        _tagSurface?.PresentLayer(TagLayer, _tagging != null);

    private bool RouteTagScopeKey(KeyEventArgs e, TagKeyDecision decision)
    {
        switch (decision.Action)
        {
            case TagKeyAction.FocusField:
                _tagSurface!.FocusFieldWithoutScrolling();
                break;
            case TagKeyAction.TypeIntoField:
                if (TextEntryKeys.TextOf(e, ShortcutService.Current.Platform) is { } text)
                    e.Handled = _tagSurface!.TypeIntoField(text);
                else
                    _tagSurface!.FocusFieldWithoutScrolling(); // Leave IME and keys without a symbol to native input.
                return true;
            case TagKeyAction.Blocked:
                if (!_announcedBlockedTagKey)
                {
                    _announcedBlockedTagKey = true;
                    string gesture = MenuShortcutText.Format(new KeyGesture(e.Key, e.KeyModifiers), ShortcutService.Current.Platform);
                    _tagSurface!.Announce(() =>
                    {
                        string? focus = QuickTagKeys.BoundGesture(QuickTagCommands.FocusField, ShortcutService.Current.Platform, TagKeyScope.WalkContext);
                        return Texts.T("tags.quick.scope.blocked", gesture) + " "
                            + (focus == null ? "" : Texts.T("tags.quick.layer.focus", focus) + " · ")
                            + Texts.T("tags.quick.layer.escapePicture");
                    });
                }
                break;
            case TagKeyAction.Rating:
                int? rating = decision.Stars == 0 ? null : decision.Stars;
                if (_detailsPending && _decisionRow?.View.Available == true)
                    OpenActions.Start(() => RateAfterDetailsRefreshAsync(rating), "gallery.tagging.rating");
                else if (_ratingAvailable || _decisionRow?.View.Available == true)
                    RequestRating(rating);
                break;
            case TagKeyAction.Playback:
                ToggleTaggingPlayback();
                break;
            case TagKeyAction.Walk:
                ExecuteTagWalkCommand(decision.CommandId!);
                break;
            case TagKeyAction.QuickTag:
                if (decision.Route.Action != QuickTagKeyAction.ApplyStamp || !RouteGalleryStampKey(e))
                    _tagSurface!.Execute(decision.Route);
                break;
            default:
                return false;
        }
        e.Handled = true;
        return true;
    }

    private async Task RateAfterDetailsRefreshAsync(int? rating)
    {
        if (await WaitForTagTargetAsync() && _decisionRow?.View.Available == true)
            RequestRating(rating);
    }

    // A rating write refreshes metadata. Keep a second rating or a pending Done
    // action bound to the same entry and marks throughout that refresh.
    private async Task<bool> WaitForTagTargetAsync()
    {
        if (_entry is not { } entry || _tagController is not { } controller || !ReferenceEquals(controller.Entry, entry)) return false;
        int request = MediaRequestGeneration;
        GalleryEntry[] targets = controller.DecisionTargets().ToArray();
        bool Current() => !_terminalRetirement && !_metadataSuspended && request == MediaRequestGeneration
            && ReferenceEquals(entry, _entry) && ReferenceEquals(controller, _tagController);
        while (_detailsPending && Current())
        {
            Task reading = MediaDetailsTask;
            await reading;
            if (_detailsPending && ReferenceEquals(reading, MediaDetailsTask)) return false;
        }
        return Current() && AllowsMedia?.Invoke(entry) != false && targets.SequenceEqual(controller.DecisionTargets());
    }

    // The button and the effective shortcut toggle the section independently of which field has focus.
    private void OnTagThreadSectionRequested() => ToggleThreadDock(returnToMediaField: true);

    private void OnTagCopyPreviousRequested() => RequestCopyPreviousFocusTags();

    private void ToggleThreadDock(bool returnToMediaField)
    {
        if (_threadDock is not { } dock || _threadSection is not { } section || _tagSurface is not { } surface) return;
        bool expanded = !dock.IsExpanded;
        ThreadDockExpanded = expanded;
        dock.SetExpanded(expanded);
        ThreadDockExpandedChanged?.Invoke(expanded);
        RefreshThreadDock();
        if (!expanded)
        {
            if (returnToMediaField) surface.FocusFieldWithoutScrolling();
            else dock.Header.Focus();
        }
        else FocusThreadDockTarget();
    }

    private void FocusThreadDockTarget()
    {
        if (_threadDock is not { } dock || _threadSection is not { } section) return;
        if (!section.Input.IsEnabled) { dock.Header.Focus(); return; }
        // The scroll content is realized on the first visible layout.
        if (!section.Input.IsAttachedToVisualTree() || !section.Input.IsEffectivelyVisible) dock.UpdateLayout();
        section.FocusInput();
        var focus = TopLevel.GetTopLevel(this)?.FocusManager;
        var previousFocus = focus?.GetFocusedElement();
        Dispatcher.UIThread.Post(() =>
        {
            if (_tagPanelOpen && ReferenceEquals(_threadSection, section) && ReferenceEquals(_threadDock, dock)
                && dock.IsExpanded && section.Input.IsEnabled && !section.Input.IsKeyboardFocusWithin
                && (focus?.GetFocusedElement() is not { } current || ReferenceEquals(current, previousFocus)))
            {
                if (!section.Input.IsAttachedToVisualTree() || !section.Input.IsEffectivelyVisible) dock.UpdateLayout();
                section.FocusInput();
            }
        }, DispatcherPriority.Input);
    }

    private void RefreshThreadDock()
    {
        if (_threadDock is { } dock && _threadSection is { } section && _tagController is { } controller)
        {
            GalleryEntry entry = controller.Entry;
            section.BindThread(entry.Key.Thread, controller.WriteToken,
                dock.IsExpanded && AllowsMedia?.Invoke(entry) != false
                    ? token => controller.OpenThreadTags(entry,
                        target => !Volatile.Read(ref _terminalRetirement) && !Volatile.Read(ref _detailsPending) && AllowsMedia?.Invoke(target) != false, token)
                    : null);
        }
        RefreshThreadDockSummary();
    }

    private void RefreshThreadDockSummary()
    {
        if (_threadDock is not { } dock || _tagOwner is not { } owner || _tagController?.Entry is not { } entry) return;
        int tags = _threadSection?.Model is { } model && model.Thread == entry.Key.Thread
            ? model.Assigned.Count : owner.ThreadTagCount(entry.Key.Thread);
        bool offersBatchActions = _tagging == null;
        dock.ShowSummary(tags, GalleryScopeTotal(owner), _marks?.Count ?? 0, offersBatchActions,
            offersBatchActions ? _threadDockResult?.Invoke() : null);
    }

    private void TrackThreadDockEntry(GalleryEntry entry)
    {
        if (_threadDockEntry == entry.EntryKey) return;
        _threadDockEntry = entry.EntryKey;
        _threadDockNavigation++;
        _threadDockResult = null;
    }

    private bool TryDismissTagScope()
    {
        if (!TagScopeActive || _tagSurface is not { } surface || FocusedTagInput?.IsComposing == true) return false;
        if (FocusedTagInput is { } input)
        {
            if (input.HasSuggestionList) { input.Dismiss(); return true; }
            if (!string.IsNullOrEmpty(input.Text)) { input.Text = string.Empty; return true; }
        }
        if (_threadDock is { IsExpanded: true })
        {
            OnTagThreadSectionRequested();
            return true;
        }
        if (TagLayer != TagKeyLayer.Picture) return surface.RouteEscape();
        if (_tagging != null && CloseRequested is { } closeWalk) closeWalk();
        else if (_freeTagMode) EndFreeTagMode();
        else CloseTagPanel();
        return true;
    }

    // The strip is asked again once a warm-up or the neighbour mapping finished (worker thread).
    private void OnTagSuggestionsReady()
    {
        QuickTagSurface? surface = _tagSurface;
        if (surface == null) return;
        Dispatcher.UIThread.Post(() => { if (!_detailsPending && ReferenceEquals(surface, _tagSurface)) surface.Refresh(); });
    }

    // In free Tag mode this chord closes the panel even when the editor has focus. Text and IME input retain priority.
    private void OnFreeTagPanelWritingKey(object? sender, KeyEventArgs e)
    {
        if (!_freeTagMode || _helpOpen || IsFavoriteConfirmOpen || IsPictureOnlySlideshow || !OwnsTagWritingKeys(e.Source)
            || !ShortcutService.Current.Matches(e, "media.tags.edit", _shortcutContext)) return;
        if (sender is not Control owner || !CanRouteGalleryShortcut(owner, e) || QuickTagFieldOwnsKey(e)
            || TagKeyScope.ChipOwnsCharacter(e, ShortcutService.Current.Platform)) return;
        e.Handled = true;
        CloseTagPanel();
    }

    /// <summary>
    /// Routes the keys of the tag panel's commands (rebindable) while it is open, wherever the focus is. A key in a text field stays
    /// with the field (CommandBindings.Matches leaves it), so the surface's own routing handles those. Returns true when handled.
    /// </summary>
    private bool RouteTagPanelKey(KeyEventArgs e)
    {
        if (!_tagPanelOpen || _tagSurface is not { } surface || e.Handled) return false;
        if (!_detailsPending && _threadSection?.Input.IsComposing != true && ShortcutService.Current.Matches(e, QuickTagCommands.ThreadSection))
        { OnTagThreadSectionRequested(); e.Handled = true; return true; }
        if (_freeTagMode)
        {
            if (CommandBindings.Matches(e, "media.tags.edit")) { CloseTagPanel(); e.Handled = true; return true; }
        }
        else if (CommandBindings.Matches(e, "media.tags.edit"))
        {
            surface.FocusFieldWithoutScrolling();
            e.Handled = true;
            return true;
        }
        if (_detailsPending)
        {
            if (CommandBindings.Matches(e, QuickTagCommands.Next)) { Move(1); e.Handled = true; }
            else if (CommandBindings.Matches(e, QuickTagCommands.Previous)) { Move(-1); e.Handled = true; }
            return e.Handled;
        }
        if (RouteGalleryStampKey(e)) return true;
        foreach (string id in GalleryTagPanelCommands.Handled)
        {
            if (id == QuickTagCommands.FocusField || !CommandBindings.Matches(e, id) || GalleryTagPanelCommands.RouteOf(id) is not { } route) continue;
            if (surface.Execute(route)) e.Handled = true;
            return e.Handled;
        }
        return false;
    }
}
