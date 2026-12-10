using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Tags;

namespace MeowChan.Desktop;

// The tagging mode (PT3, PLAN-POWER-TAGGEN §1.4/§1.6): the gallery over the open entries of the tagging queue with the tag panel (TP2)
// and its favorite/rating row (PT6) open, plus a decision strip with Back, Skip, optional Favorite & next, Stamp & next and Done & next.
// The strip is part of the controls (_chrome), below the toolbar and
// the video transport, and holds them visible while the mode runs (never auto-hidden). Its keys have their own execution context
// ("gallery-tagging") and are routed here before the gallery's own keys: in the mode S skips and Space or Shift+Space plays or pauses a
// video; outside the mode nothing changes. In the tag field Enter keeps taking over the typed tag;
// Ctrl/Cmd+Enter takes over the tag and finishes. The model (TaggingWalk, TaggingUndo) is in TaggingDecisionLog.cs.
internal sealed partial class GalleryViewer
{
    private readonly Border _taggingStrip = new()
    {
        Name = "GalleryTaggingStrip", IsVisible = false,
        Padding = new Thickness(0, WorkspaceMetrics.Space8, 0, 0),
        Margin = new Thickness(0, WorkspaceMetrics.Space8, 0, 0),
        BorderThickness = new Thickness(0, 1, 0, 0),
        VerticalAlignment = VerticalAlignment.Stretch
    };
    private readonly MinLineWrapPanel _taggingActions = new()
    {
        Name = "GalleryTaggingActions", ItemSpacing = WorkspaceMetrics.Space8, LineSpacing = WorkspaceMetrics.Space4
    };
    private readonly TextBlock _taggingProgress = new()
    {
        Name = "GalleryTaggingProgress", Classes = { "workspace-meta" },
        VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap
    };
    private readonly TextBlock _taggingStatus = new() { Name = "GalleryTaggingStatus", Classes = { "workspace-help" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly Button _taggingBack = new() { Name = "GalleryTaggingBack", Classes = { "gallery-toolbar-action" } };
    private readonly Button _taggingSkip = new() { Name = "GalleryTaggingSkip", Classes = { "gallery-toolbar-action" } };
    private readonly Button _taggingFavorite = new() { Name = "GalleryTaggingFavorite", Classes = { "gallery-toolbar-action" } };
    private readonly Button _taggingStamp = new() { Name = "GalleryTaggingStamp", Classes = { "gallery-toolbar-action" } };
    private readonly Button _taggingDone = new() { Name = "GalleryTaggingDone", Classes = { "gallery-toolbar-action", "primary" } };
    private static readonly TaggingCardAction FavoriteAndNext = TaggingCardActions.Find("favorite")!;
    private static readonly TaggingCardAction StampAndNext = TaggingCardActions.Find("stamp")!;
    private TaggingWalk? _tagging;
    private IGalleryTagPanelOwner? _taggingOwner;
    private bool _focusWalk;
    private TaggingUndo? _taggingUndo;
    private GalleryTagPanelController? _taggingUndoController;
    private QuickTagSurface? _taggingSurface;
    private bool _taggingBackRunning;

    /// <summary>True while the gallery walks the tagging queue.</summary>
    internal bool IsTaggingMode => _tagging != null;
    internal TaggingWalk? Tagging => _tagging;
    internal Border TaggingStrip => _taggingStrip;
    internal TextBlock TaggingStatusText => _taggingStatus;
    internal TextBlock TaggingProgressText => _taggingProgress;
    internal Button TaggingDoneButton => _taggingDone;
    internal Button TaggingSkipButton => _taggingSkip;
    internal Button TaggingBackButton => _taggingBack;
    internal Button TaggingStampButton => _taggingStamp;
    /// <summary>The position text of the header ("Queue 12 of 200" in the mode).</summary>
    internal string PositionText => _position.Text ?? string.Empty;

    // The controls of the gallery with the strip below the toolbar: one parent, so the strip follows the controls into the overlay
    // footer and back without a placement of its own.
    private Control WithTaggingStrip(Control toolbar)
    {
        _taggingStrip[!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.DividerStrong");
        _taggingStatus[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.Text");
        // Keep the walk's primary actions together. The extra actions and progress can take another line.
        UniformGrid walkActions = new()
        {
            Rows = 1, Columns = 3, ColumnSpacing = WorkspaceMetrics.Space8,
            Children = { _taggingBack, _taggingSkip, _taggingDone }
        };
        MinLineWrapPanel extraActions = new()
        {
            ItemSpacing = WorkspaceMetrics.Space8, LineSpacing = WorkspaceMetrics.Space4,
            Children = { _taggingFavorite, _taggingStamp }
        };
        _taggingActions.Children.AddRange([walkActions, extraActions]);
        QuickTagSurface.KeepFocusOnPointer(_taggingBack);
        QuickTagSurface.KeepFocusOnPointer(_taggingFavorite);
        QuickTagSurface.KeepFocusOnPointer(_taggingStamp);
        _taggingBack.Click += (_, _) => _ = TaggingBackAsync();
        _taggingSkip.Click += (_, _) => DecideFromTaggingStrip(TagQueueState.Skipped);
        _taggingFavorite.Click += (_, _) => OpenActions.Start(() => ApplyTaggingActionAsync(FavoriteAndNext), "gallery.tagging.favorite");
        _taggingDone.Click += (_, _) => DecideFromTaggingStrip(TagQueueState.Done);
        _taggingStamp.Click += (_, _) => _ = StampFromTaggingStripAsync();
        ToolTip.SetShowOnDisabled(_taggingBack, true);
        // The status line speaks (politely, once); the progress is read on demand, it would repeat every decision.
        AutomationProperties.SetLiveSetting(_taggingStatus, AutomationLiveSetting.Polite);
        StackPanel content = new() { Spacing = 4 };
        MinLineWrapPanel actionRow = new()
        {
            Name = "GalleryTaggingActionRow", AlignPairToEdges = true,
            WrapBelowWidth = CompactPostWidth,
            ItemSpacing = WorkspaceMetrics.Space8, LineSpacing = WorkspaceMetrics.Space4,
            Children = { _taggingActions, _taggingProgress }
        };
        content.Children.Add(actionRow);
        AddFocusTagTransferRow(content);
        AddCardsRow(content); // the card mode's cards (PT4)
        content.Children.Add(_taggingStatus);
        _taggingStrip.Child = content;
        AutomationProperties.SetName(_taggingStrip, Texts.T("tagging.strip.name"));
        // Keep decisions on their own row so switching modes leaves the pager in the same place.
        _controlsGrid = new Grid { Name = "GalleryControlsStack", ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        _controlsGrid.Children.Add(toolbar);
        toolbar.SizeChanged += (_, e) =>
        {
            if (e.PreviousSize.Width != e.NewSize.Width) ApplyChrome();
        };
        Grid.SetColumnSpan(toolbar, 2);
        _controlsGrid.Children.Add(_taggingStrip);
        Grid.SetRow(_taggingStrip, 1);
        Grid.SetColumnSpan(_taggingStrip, 2);
        return _controlsGrid;
    }

    /// <summary>
    /// Starts the tagging mode over <paramref name="walk"/> (the shown list is the walk's list, in its order): the strip appears, the tag
    /// panel opens on the shown medium and one undo key covers tags, favorite, rating and the queue decisions. The window keeps the
    /// header position ("Queue 12 of 200") current.
    /// </summary>
    internal void StartTaggingMode(TaggingWalk walk, IGalleryTagPanelOwner owner, bool focusWalk = false, bool focusTagField = true)
    {
        ArgumentNullException.ThrowIfNull(walk);
        ArgumentNullException.ThrowIfNull(owner);
        if (_terminalRetirement) return;
        EndTaggingMode();
        _freeTagMode = false; // a walk takes over a Tag mode without one (the open panel is coupled below)
        if (_tagController is { } controller && owner.Stamp is { } stamp && !ReferenceEquals(controller.Session.Stamp, stamp))
            CloseTagPanel();
        _tagging = walk;
        _focusWalk = focusWalk;
        _taggingOwner = owner;
        if (_focusWalk && _entry is { } entry)
        {
            _focusTagTransfer = new FocusTagTransfer();
            TrackFocusTagTransfer(entry);
        }
        walk.Changed += OnTaggingChanged;
        ApplyTaggingLabels();
        RefreshTaggingStrip();
        StartCards(); // the saved card setting (PT4)
        if (_tagPanelOpen && _tagSurface != null && _tagController != null)
        {
            if (_galleryStampBar?.IsKeyboardFocusWithin == true) _threadDock?.Header.Focus();
            ReleaseGalleryStampBar();
            CoupleTaggingPanel(_tagSurface, _tagController);
            RefreshThreadDockSummary();
        }
        else ShowTagPanel(owner, focusField: focusTagField);
        // QW2: the first sentence goes through the one status line (the panel's while it is open, else the strip's); the first
        // decision replaces it. QW3: the slideshow line is not for this mode.
        SayTagging(TaggingModeText.Start(walk));
        RefreshPanelCounter();
        RefreshPlaybackControls();
        UpdateHelp();
        OnGalleryModeChanged(); // G1: the strip, the switch and the rest of the chrome follow the mode, and the screen reader hears it
        RevealOverlayControls();
    }

    /// <summary>Ends the walk and retires the panel's write context, undo history and stamp.</summary>
    internal void EndTaggingMode()
    {
        if (_tagging is not { } walk) return;
        walk.Changed -= OnTaggingChanged;
        EndCards();
        _tagging = null;
        _focusWalk = false;
        _taggingOwner = null;
        _focusTagTransfer = null;
        _focusTagSource = null;
        RefreshFocusTagTransfer();
        CloseTagPanel();
        ReleaseClosedTaggingController();
        SetTaggingStripStatus(string.Empty);
        RefreshPanelCounter();
        RefreshPlaybackControls(); // the slideshow line may speak again
        UpdateHelp();
        OnGalleryModeChanged();
    }

    // The panel opened (or is open) during the mode: its undo button and key take the queue decisions too, and the stamp finishes.
    private void CoupleTaggingPanel(QuickTagSurface surface, GalleryTagPanelController controller)
    {
        if (_tagging == null) return;
        UncoupleTaggingPanel(_taggingSurface);
        BindTaggingUndo(controller);
        surface.ExtraUndo = _taggingUndo;
        surface.StampApplied += OnTaggingStampApplied;
        _taggingSurface = surface;
        RefreshTaggingBack();
        // QW2: the panel's status line says every sentence once, so the strip's line is neither shown nor read.
        UpdateTaggingStripStatusVisibility();
        AutomationProperties.SetLiveSetting(_taggingStatus, AutomationLiveSetting.Off);
    }

    private void BindTaggingUndo(GalleryTagPanelController? controller)
    {
        if (_taggingUndoController is { } previous) previous.Session.Updated -= OnTaggingBackStateChanged;
        _taggingUndo?.Dispose();
        _taggingUndo = null;
        _taggingUndoController = controller;
        if (controller == null || _tagging is not { } walk) return;
        _taggingUndo = new TaggingUndo(walk, controller.Decisions, () => controller.NewestTagStamp, ReturnToUndone, controller.WriteToken);
        _taggingUndo.Changed += OnTaggingBackStateChanged;
        controller.Session.Updated += OnTaggingBackStateChanged;
    }

    private void ReleaseClosedTaggingController()
    {
        if (_taggingUndoController is not { } controller || ReferenceEquals(controller, _tagController)) return;
        BindTaggingUndo(null);
        controller.Dispose();
    }

    private void UncoupleTaggingPanel(QuickTagSurface? surface, bool keepUndo = false)
    {
        if (surface == null || !ReferenceEquals(surface, _taggingSurface)) return;
        surface.StampApplied -= OnTaggingStampApplied;
        if (ReferenceEquals(surface.ExtraUndo, _taggingUndo))
            surface.ExtraUndo = ReferenceEquals(surface, _tagSurface) ? _tagController?.ExtraUndo : null;
        if (!keepUndo) BindTaggingUndo(null);
        _taggingSurface = null;
        RefreshTaggingBack();
        UpdateTaggingStripStatusVisibility();
        AutomationProperties.SetLiveSetting(_taggingStatus, AutomationLiveSetting.Polite); // ... and speaks
    }

    private void ApplyTaggingLabels()
    {
        ApplyFocusTagTransferLabels();
        CommandBindings.EnsureIconBeforeText(_taggingBack, CommandCatalog.Get("tags.queue.back").Icon, wrapLabel: true);
        CommandBindings.ApplyLabeled(_taggingSkip, "tags.queue.skip", Texts.T("tagging.skip"), null, keyContext: "gallery-tagging", wrapLabel: true);
        CommandBindings.EnsureIconBeforeText(_taggingFavorite, FavoriteAndNext.Icon, wrapLabel: true);
        _taggingFavorite.Content = FavoriteAndNext.Label();
        AutomationProperties.SetName(_taggingFavorite, FavoriteAndNext.Label());
        ToolTip.SetTip(_taggingFavorite, FavoriteAndNext.Description());
        CommandBindings.ApplyLabeled(_taggingDone, "tags.queue.done-next", Texts.T("tagging.done"), null, keyContext: "gallery-tagging", wrapLabel: true);
        CommandBindings.ApplyLabeled(_taggingStamp, QuickTagCommands.StampApply, Texts.T("tagging.stamp"), null, keyContext: "gallery-tagging", wrapLabel: true);
        foreach ((Button button, string id) in new[] { (_taggingSkip, "tags.queue.skip"),
            (_taggingDone, "tags.queue.done-next"), (_taggingStamp, QuickTagCommands.StampApply) })
            AutomationProperties.SetAcceleratorKey(button, CommandCatalog.ShortcutTooltipDisplay(id, "gallery-tagging") ?? string.Empty);
        AutomationProperties.SetName(_taggingStrip, Texts.T("tagging.strip.name"));
        // TQ3: browsing decides nothing; the progress line carries that as its tooltip and the strip as its help text.
        string browse = Texts.T("tagging.strip.browseHint", CommandCatalog.ShortcutDisplay("tags.queue.done-next") ?? Texts.T("tagging.done"));
        ToolTip.SetTip(_taggingProgress, browse);
        AutomationProperties.SetHelpText(_taggingStrip, browse);
    }

    /// <summary>Shows the progress of the whole queue and enables the decisions for the shown medium (after every change and medium).</summary>
    internal void RefreshTaggingStrip()
    {
        if (_tagging is not { } walk) return;
        _taggingProgress.Text = TaggingModeText.Progress(walk);
        RefreshTaggingBack();
    }

    private TaggingBackAction NextTaggingBackAction(TaggingWalk walk)
    {
        if (_taggingBackRunning || _cardBusy || walk.Busy || _taggingUndoController?.Session.Busy == true || _taggingUndoController?.Decisions?.Busy == true)
            return TaggingBackAction.Saving;
        return _taggingUndo?.BackAction(_taggingUndoController?.Session.UndoSteps.Count > 0) ?? walk.BackAction;
    }

    private bool CanTaggingBack(TaggingBackAction action) => !_navigationPending && !_terminalRetirement && !_taggingChecklistRunning && (action switch
    {
        TaggingBackAction.Previous => _previous.IsEnabled,
        TaggingBackAction.Tag => _taggingUndoController?.Session.CanUndo == true,
        TaggingBackAction.Saving => false,
        _ => true
    });

    private bool TaggingActionsAvailable =>
        !_cardBusy && !_taggingBackRunning && !_taggingChecklistRunning && !_navigationPending && !_terminalRetirement;

    private bool CanDecideTagging(TaggingWalk walk) =>
        TaggingActionsAvailable && _entry is { } entry && walk.StateOf(walk.IndexOf(entry.EntryKey)) != null;

    private bool CanApplyTaggingDecision(TaggingBackAction back) => back != TaggingBackAction.Saving
        && (_tagController == null ? _taggingOwner is IGalleryDecisionOwner : _tagController.DecisionView()?.Available == true);

    private void OnTaggingBackStateChanged()
    {
        if (Dispatcher.UIThread.CheckAccess()) RefreshTaggingBack();
        else Dispatcher.UIThread.Post(RefreshTaggingBack);
    }

    private void RefreshTaggingBack()
    {
        if (_tagging is not { } walk) return;
        TaggingBackAction action = NextTaggingBackAction(walk);
        string label = TaggingModeText.Back(action);
        string? key = CommandCatalog.ShortcutTooltipDisplay("tags.queue.back", "gallery-tagging");
        string tip = key == null ? label : label + " · " + key;
        _taggingBack.Content = label;
        AutomationProperties.SetName(_taggingBack, label);
        AutomationProperties.SetHelpText(_taggingBack, tip);
        AutomationProperties.SetAcceleratorKey(_taggingBack, key ?? string.Empty);
        ToolTip.SetTip(_taggingBack, tip);
        _taggingBack.IsEnabled = CanTaggingBack(action);
        bool decidable = CanDecideTagging(walk);
        _taggingDone.IsEnabled = _taggingSkip.IsEnabled = decidable;
        _taggingStamp.IsEnabled = decidable && action != TaggingBackAction.Saving;
        _taggingFavorite.IsEnabled = decidable && CanApplyTaggingDecision(action);
        RefreshCards(action);
        RefreshFocusTagTransfer();
    }

    private void OnTaggingChanged() => RefreshTaggingStrip();

    // The language or a shortcut changed: labels, keys and the progress follow (the last sentence stays until the next decision).
    private void RefreshTaggingTexts()
    {
        if (_tagging == null) return;
        ApplyTaggingLabels();
        RefreshCardTexts();
        RefreshTaggingStrip();
    }

    // One sentence for the person: always remembered in the strip's line (shown while the panel is closed), and through the panel's
    // polite status line while it is open (the strip's line is hidden then, so it is never shown or read twice).
    private void SayTagging(string text)
    {
        SetTaggingStripStatus(text);
        _taggingSurface?.Announce(text);
    }

    private void SetTaggingStripStatus(string text)
    {
        _taggingStatus.Text = text;
        UpdateTaggingStripStatusVisibility();
    }

    private void UpdateTaggingStripStatusVisibility() => _taggingStatus.IsVisible =
        GalleryChromePlan.StripStatusVisible(panelCoupled: _taggingSurface != null) && !string.IsNullOrEmpty(_taggingStatus.Text);

    // A walk still has its picture shortcuts if its tag panel is closed.
    private bool RouteTaggingKey(KeyEventArgs e)
    {
        if (_tagging == null || e.Handled) return false;
        using var keyContext = EffectiveShortcutBindings.EnterKeyContext(TagKeyScope.WalkContext);
        if (!TagScopeActive && ShortcutService.Current.Matches(e, QuickTagCommands.CommitNext, _shortcutContext))
        {
            e.Handled = true;
            ExecuteTagWalkCommand(QuickTagCommands.CommitNext);
            return true;
        }
        foreach (string command in new[] { TagKeyScope.Done, TagKeyScope.Skip, TagKeyScope.Back, TagKeyScope.PlayPause })
        {
            if (!CommandBindings.Matches(e, command)) continue;
            e.Handled = true;
            ExecuteTagWalkCommand(command);
            return true;
        }
        return RouteCardKey(e);
    }

    private void ExecuteTagWalkCommand(string command)
    {
        switch (command)
        {
            case QuickTagCommands.StampApply: _ = StampFromTaggingStripAsync(); break;
            case QuickTagCommands.CommitNext: _ = TaggingCommitAsync(); break;
            case TagKeyScope.Done: DecideFromTaggingStrip(TagQueueState.Done); break;
            case TagKeyScope.Skip: DecideFromTaggingStrip(TagQueueState.Skipped); break;
            case TagKeyScope.Back: _ = TaggingBackAsync(); break;
            case TagKeyScope.PlayPause: ToggleTaggingPlayback(); break;
        }
    }

    // Shift+Space in the mode: what Space does in the plain gallery (an animated GIF or a video plays or pauses).
    private void ToggleTaggingPlayback()
    {
        if (_gif?.Evidence.FrameCount > 1) _ = ToggleGifPlaybackAsync();
        else if (_entry?.Kind == MeowChan.Gallery.SavedMediaKind.Video && _video != null) _ = _video.TogglePlaybackAsync();
    }

    private void DecideFromTaggingStrip(TagQueueState state)
    {
        if (TaggingActionsAvailable) TaggingDecide(state);
    }

    private Task StampFromTaggingStripAsync() => ApplyTaggingActionAsync(StampAndNext);

    /// <summary>
    /// Finishes or skips the shown medium and goes to the next open one at once; the write follows in order and a refusal is said in the
    /// status line (the state then shows what the store kept). Ignored while the next medium is still being shown, so a quick second key
    /// never decides a medium nobody saw.
    /// </summary>
    private void TaggingDecide(TagQueueState state, string? prefix = null)
    {
        if (_taggingChecklistRunning) return;
        if (state == TagQueueState.Done)
            OpenActions.Start(() => FinishWithChecklistAsync(prefix), "gallery.tagging.checklist");
        else
            OpenActions.Start(() => RecordTaggingDecisionAsync(state, prefix), "gallery.tagging.skip");
    }

    private async Task RecordTaggingDecisionAsync(TagQueueState state, string? prefix, bool awaitSave = false)
    {
        if (_tagging is not { } walk || _entry is not { } entry || _navigationPending || _terminalRetirement) return;
        int index = walk.IndexOf(entry.EntryKey);
        TaggingDecisionResult result = walk.Decide(index, state);
        if (result.Outcome == TaggingDecisionOutcome.NotInWalk)
        {
            SayTagging(Texts.T("tagging.status.missing", GalleryTagPanelCommands.LabelOf(entry)));
            return;
        }
        if (result.Outcome != TaggingDecisionOutcome.Decided) return;
        if (awaitSave)
        {
            await ObserveTaggingWriteAsync(walk, result);
            if ((await result.Write).Kind != TaggingWriteKind.Saved || !ReferenceEquals(walk, _tagging)
                || !ReferenceEquals(entry, _entry) || _navigationPending || _terminalRetirement) return;
        }
        SayTagging(prefix == null ? TaggingModeText.Decided(walk, result, state) : prefix + " " + TaggingModeText.Decided(walk, result, state));
        if (result.Next is { } next && next != index) Move(next - index);
        if (!awaitSave) _ = ObserveTaggingWriteAsync(walk, result);
    }

    private async Task ObserveTaggingWriteAsync(TaggingWalk walk, TaggingDecisionResult result)
    {
        try
        {
            TaggingWriteResult written = await result.Write;
            if (!ReferenceEquals(walk, _tagging)) return;
            if (written.Kind == TaggingWriteKind.Failed) SayTagging(Texts.T("tagging.status.failed", written.Message ?? string.Empty));
            else if (written.Kind == TaggingWriteKind.Missing) SayTagging(Texts.T("tagging.status.missing", walk.Items[result.Index].Name));
            RefreshTaggingStrip();
        }
        catch (Exception error) when (UnhandledErrors.TryRecover(error, "gallery.tagging")) { /* Logged and shown. */ }
    }

    /// <summary>
    /// Backspace: takes back the newest step (a queue decision returns to its medium; a favorite, rating or tag step of the panel is undone
    /// in place, newest first). With nothing to take back it only goes one medium back, without changing a state.
    /// </summary>
    private async Task TaggingBackAsync()
    {
        if (_tagging is not { } walk) return;
        TaggingBackAction action = NextTaggingBackAction(walk);
        if (!CanTaggingBack(action)) return;
        walk.DropGoneSteps();
        if (action != NextTaggingBackAction(walk)) return;
        if (action == TaggingBackAction.Previous)
        {
            Move(-1);
            RefreshTaggingBack();
            return;
        }
        _taggingBackRunning = true;
        RefreshTaggingBack();
        try
        {
            if (_taggingSurface is { } surface)
            {
                await surface.UndoAsync();
                return;
            }
            if (_taggingUndo is { IsNewest: true } undo)
            {
                string? status = await undo.UndoAsync();
                if (ReferenceEquals(walk, _tagging) && status != null) SayTagging(status);
                return;
            }
            if (_taggingUndoController is { } controller && action == TaggingBackAction.Tag)
            {
                await controller.Session.UndoAsync(controller.WriteToken);
                if (ReferenceEquals(walk, _tagging)) SayTagging(controller.Session.Status.Text);
                return;
            }
            TaggingUndoResult? undone;
            try { undone = await walk.UndoAsync(); }
            catch (Exception error) when (error is System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
            {
                if (ReferenceEquals(walk, _tagging)) SayTagging(Texts.T("tagging.status.failed", TagQueueActions.DescribeFailure(error)));
                return;
            }
            if (!ReferenceEquals(walk, _tagging)) return;
            if (undone == null) { SayTagging(Texts.T("tagging.status.undoGone")); return; }
            ReturnToUndone(undone);
            SayTagging(TaggingModeText.Undone(undone));
        }
        catch (Exception error) when (UnhandledErrors.TryRecover(error, "gallery.tagging")) { /* Logged and shown. */ }
        finally
        {
            _taggingBackRunning = false;
            RefreshTaggingBack();
        }
    }

    // An undone queue decision: back to its medium (the strip says what happened; the panel's status line says it when the panel undid it).
    private void ReturnToUndone(TaggingUndoResult undone)
    {
        if (_tagging is not { } walk || _entry is not { } entry) return;
        SetTaggingStripStatus(TaggingModeText.Undone(undone));
        int index = walk.IndexOf(entry.EntryKey);
        if (index >= 0 && undone.Index != index) Move(undone.Index - index);
        RefreshTaggingStrip();
    }

    // Stamp & next: gives the stamp to the shown medium (or the marked ones) and finishes it. The stamp's own event finishes after a write
    // that left every stamp tag on the medium; a stamp that is already complete finishes too. An empty stamp, a refused or only partly
    // done write leaves the medium open with the panel's reason (the tags written stay and stay undoable; a retry writes the rest).
    private async Task TaggingStampAsync()
    {
        if (_tagging == null || _navigationPending || _terminalRetirement) return;
        if (!_tagPanelOpen && _taggingOwner != null) ShowTagPanel(_taggingOwner);
        if (!_tagPanelOpen || _tagSurface is not { } surface) return;
        try
        {
            await surface.ApplyStampAsync(reportAlreadyComplete: true);
        }
        catch (Exception error) when (UnhandledErrors.TryRecover(error, "gallery.tagging")) { /* Logged and shown. */ }
    }

    // Only a stamp that is complete on the medium still shown finishes it; a partial or refused one (or one for a medium the gallery
    // left meanwhile) decides nothing, so the queue entry stays open.
    private void OnTaggingStampApplied(QuickTagStampResult result)
    {
        if (_taggingSurface is not { } surface || !result.FinishesMedium(surface.Session.Target)) return;
        if (surface.Session.Target.IsSelection && (_entry == null || _tagController?.IsMarked(_entry) != true)) return;
        TaggingDecide(TagQueueState.Done);
    }

    // Ctrl+Enter in the mode: the typed tag is taken over (when there is one) and the medium is finished; a refused tag keeps the medium open.
    private async Task TaggingCommitAsync()
    {
        if (_tagging is not { } walk || _entry is not { } entry || !TaggingActionsAvailable) return;
        try
        {
            if (_taggingSurface is { } surface && !string.IsNullOrWhiteSpace(surface.Input.Text))
            {
                IQuickTagTarget target = surface.Session.Target;
                if (!await surface.CommitTypedAsync() || !ReferenceEquals(surface, _taggingSurface)
                    || !ReferenceEquals(target, surface.Session.Target)) return;
            }
            if (ReferenceEquals(walk, _tagging) && ReferenceEquals(entry, _entry) && TaggingActionsAvailable)
                TaggingDecide(TagQueueState.Done);
        }
        catch (Exception error) when (UnhandledErrors.TryRecover(error, "gallery.tagging")) { /* Logged and shown. */ }
    }

    // F1 in the mode: the decision keys under their own heading, before the gallery's way back.
    private void AddTaggingHelp()
    {
        if (_tagging == null) return;
        _helpContent.Children.Add(new TextBlock { Text = Texts.T("tagging.help.heading"), Classes = { "section-title" }, TextWrapping = TextWrapping.Wrap });
        foreach (string id in new[] { "tags.queue.done-next", "tags.queue.skip", "tags.queue.back", QuickTagCommands.StampApply, QuickTagCommands.CommitNext, "tags.queue.play-pause", TaggingCardCommands.Toggle })
            _helpContent.Children.Add(new TextBlock { Text = CommandBindings.Tooltip(id), [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.Text"), TextWrapping = TextWrapping.Wrap });
        _helpContent.Children.Add(new TextBlock { Text = TaggingModeText.HelpNote(), Classes = { "workspace-help" }, TextWrapping = TextWrapping.Wrap });
        if (_focusWalk)
        {
            _helpContent.Children.Add(new TextBlock { Text = CommandBindings.Tooltip(QuickTagCommands.CopyPrevious, keyContext: "gallery"), [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.Text"), TextWrapping = TextWrapping.Wrap });
            _helpContent.Children.Add(new TextBlock { Text = Texts.T("tagging.focus.copyPreviousHelp"), Classes = { "workspace-help" }, TextWrapping = TextWrapping.Wrap });
        }
        string cardHelp = TaggingCardsText.HelpNote();
        if (cardHelp.Length > 0)
            _helpContent.Children.Add(new TextBlock { Text = cardHelp, Classes = { "workspace-help" }, TextWrapping = TextWrapping.Wrap });
    }
}
