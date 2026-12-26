using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Tags;
using Ursa.Controls;

namespace MeowChan.Desktop;

internal sealed record BottomMediaActions(Func<Task>? Location = null, Func<Task>? Post = null,
    Func<Task>? Folder = null, Func<Task>? CopyLink = null, Func<Task>? Gallery = null);

internal sealed partial class ReaderMediaSidebar
{
    private readonly StackPanel _metadataBody = new();
    private readonly StackPanel _bottomDetails = new() { Name = "ReaderMediaSidebarBottomDetails", Spacing = WorkspaceMetrics.Space12 };
    // r98: one top row. Left the tag field (or, while it is not there, why: loading, not saved, …), right ♡ · rating · label on its centre line.
    private readonly Grid _bottomDecisions = new()
    {
        Name = "ReaderMediaSidebarDecisionRow", ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space12,
        MinHeight = WorkspaceMetrics.InputHeight
    };
    private readonly StackPanel _bottomRating = new()
    {
        Name = "ReaderMediaSidebarDecisionStrip", Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space8,
        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right
    };
    private readonly TextBlock _bottomTagNotice = new()
    {
        Name = "ReaderMediaSidebarTagNotice", Classes = { "workspace-meta" }, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1
    };
    private int _bottomTagRetries;
    private bool _bottomTagFailed;
    /// <summary>The label picker beside the rating: only as wide as needed (design 160–240 DIP).</summary>
    internal const double DecisionLabelMinimumWidth = 160, DecisionLabelMaximumWidth = 240;
    private readonly BottomMediaColumns _bottomColumns = new();
    private readonly ContentControl _bottomTagSlot = new();
    private BottomMediaActions _bottomHandlers = new();
    private string? _bottomPostNumber;
    private Func<bool>? _bottomTagsCurrent;
    private Func<QuickTagPopoverOptions>? _bottomTagOptions;
    private MediaTagSubject? _bottomTagSubject;
    private MediaSelectionTagServices? _bottomTagServices;
    private TagQueueGroup? _bottomTagStampGroup;
    private Func<QuickTagStamp, bool>? _bottomTagStampCurrent;
    private Action? _bottomTagsChanged;
    private CancellationTokenSource? _bottomTagLifetime;
    private bool _bottomTagAttempted;
    private GalleryEntry? _bottomVideoEntry;
    private CancellationTokenSource? _bottomVideoRead;
    private bool _bottomVideoAttempted;
    private bool _inlineFocusRequested;
    private readonly bool _stageFacts;
    private readonly bool _keepInlineEditor;
    private readonly bool _bottomColorLabelOnly;
    private Action? _configureBottomColorLabel;

    private MediaPostDock? _mediaPostDock;
    private bool _usesSectionPostDock;

    internal void AttachMediaPostDock(Func<Control, Button, Button, Button, MediaPostDock> create)
    {
        UseDockStage();
        UseDockStageHeader(_rateAndTagButton, _headerFavorite, Open, InfoToggle);
        _headerFavorite.SetCaption(null);
        int index = _layout.Children.IndexOf(_bottomColumns);
        _layout.Children.RemoveAt(index);
        Grid.SetRow(_bottomColumns, 0);
        _mediaPostDock = create(_bottomColumns, _rateAndTagButton, _headerFavorite, Open);
        Grid.SetRow(_mediaPostDock, 1);
        _layout.Children.Insert(index, _mediaPostDock);
        _edge.IsVisible = false;
        PositionBars();
    }

    private (int Index, MediaStagePostSection Stage)? _pendingStage;

    internal bool MountPendingEmptyState()
    {
        if (_pendingStage == null || _emptyState.Parent != null) return false;
        // Restore the original order above the live region and below the dock header.
        _layout.Children.Insert(_layout.Children.IndexOf(_live) + 1, _emptyState);
        return true;
    }

    internal bool PrepareStageActions() => _sectionLayout?.PrepareActions() == true;

    // The stage still waits to be mounted or to have its actions prepared (one step per input turn, MediaPage.Panel).
    internal bool StagePreparationPending => _pendingStage != null || _sectionLayout?.ActionsPending == true;

    internal bool MountPendingStage()
    {
        if (_pendingStage is not { } pending) return false;
        MountPendingEmptyState();
        _pendingStage = null;
        _layout.Children.Insert(pending.Index, pending.Stage);
        return true;
    }

    internal void AttachSectionPostDock(Func<Control, Button, Button, Button, MediaStagePostSection> create, bool deferStage = false)
    {
        _usesSectionPostDock = true;
        // The heading is part of the dock. Its old floating close and metadata surfaces would always be hidden.
        (_closeFace.Parent as Panel)?.Children.Remove(_closeFace);
        (_details.Parent as Panel)?.Children.Remove(_details);
        _layout.Children.Remove(_hoverPopup);
        UseDockStage();
        UseDockStageHeader(_rateAndTagButton, _headerFavorite, Open, InfoToggle);
        _headerFavorite.SetCaption(null);
        int index = _layout.Children.IndexOf(_bottomColumns);
        _layout.Children.RemoveAt(index);
        var stage = create(_bottomColumns, _rateAndTagButton, _headerFavorite, Open);
        _stageBar = stage.StageBar;
        if (_stageBar.DirectColorEditor is { } editor) TrackDecisionPress(editor);
        AutomationProperties.SetAutomationId(stage, "MediaSectionStage");
        Grid.SetRow(stage, 1);
        // An empty Media panel needs only its header, live region and selection action.
        // Leave the picture, post and stage controls outside the styled tree until the first selection.
        if (deferStage)
        {
            _emptyState.DeferMascot = true;
            _layout.Children.Remove(_emptyState);
            _pendingStage = (index, stage);
        }
        else _layout.Children.Insert(index, stage);
        PositionBars();
    }

    private MediaStageBar? _stageBar;

    /// <summary>The shared bar under this stage (own bar or the Media page's post dock bar); null for hosts without one.</summary>
    internal MediaStageBar? StageBar => _stageBar ?? _mediaPostDock?.StageBar;

    /// <summary>
    /// r93: the one stage of the reader, Tagging and the dialogs. The picture fills row 0 without a frame or a floating head, the shared
    /// <see cref="MediaStageBar"/> is its own 40 DIP row under it (‹ position › · ★ ♡ · … ⤢); ⓘ stays at the picture corner. No filmstrip:
    /// ‹ › step instead. The header above (file, location, ⋯, ✕) is the Media page's.
    /// </summary>
    internal MediaStageBar AttachStageBar(string name, Func<Control, bool>? more = null, bool rate = true, bool favorite = true,
        bool sections = false, bool fileOnly = false, MediaStagePostSection? post = null)
    {
        if (_stageBar != null) return _stageBar;
        UseDockStage();
        UseDockStageHeader(_rateAndTagButton, _headerFavorite, Open, InfoToggle);
        _headerFavorite.SetCaption(null);
        MediaStageBar bar = _stageBar = new MediaStageBar(name);
        int index = _layout.Children.IndexOf(_bottomColumns);
        _layout.Children.RemoveAt(index);
        Grid.SetRow(_bottomColumns, 0);
        Grid.SetRowSpan(_bottomColumns, 1);
        MediaStageLayout stage = sections || fileOnly ? PlaceStageSections(_bottomColumns, bar, post?.Section, horizontalInfo: !fileOnly, fileOnly: fileOnly, compactTabs: !fileOnly)
            : _sectionLayout = new MediaStageLayout(_bottomColumns, bar)
            {
                Horizontal = _isBottomDock, PictureAspect = _keepInlineEditor ? SideStageAspect : null,
                ClipToBounds = true
            };
        if (post != null) post.AttachSections(stage.Sections);
        stage.Name = name + "Stage";
        Grid.SetRow(stage, 1);
        _layout.Children.Insert(index, stage);
        if (rate)
        {
            bar.Attach(MediaStageSlot.Rate, _rateAndTagButton);
            bar.EnableRating();
        }
        else _rateAndTagButton.IsVisible = false;
        if (_keepInlineEditor)
        {
            bar.EnableRating();
            if (ColorLabelEditor is { } editor)
            {
                bar.Attach(MediaStageSlot.ColorLabel, editor);
                editor.UseDotOnly();
            }
        }
        if (favorite) bar.Attach(MediaStageSlot.Favorite, _headerFavorite);
        if (more != null)
        {
            Button moreButton = MediaStageBar.Action(name + "More", "more-horizontal", null, () => { });
            string label = Texts.T("media.stage.moreActions");
            ToolTip.SetTip(moreButton, label);
            AutomationProperties.SetName(moreButton, label);
            moreButton.Click += (_, e) => e.Handled = more(moreButton);
            bar.Attach(MediaStageSlot.More, moreButton);
        }
        bar.Attach(MediaStageSlot.Enlarge, Open);
        ClearStrip();
        _edge.IsVisible = false;
        PositionBars();
        return bar;
    }

    private void UseDockStageHeader(params Button[] stageActions)
    {
        if (_closeFace.Child is ThemeVariantScope scope) scope.Child = null;
        _closeFace.Child = null;
        _header.RestoreClose(Close);
        _header.UseMediaStageHeader(stageActions);
        SettingsButton.Classes.Add("ghost");
        SettingsButton.Content = CommandBindings.NamedIcon("more-horizontal");
        _dockStageHeader = true;
        UseLayoutOnlySettingsMenu();
        SetHeadBarBackground("Workspace.Panel");
        PositionBars();
        UpdateInfoLayout();
    }

    internal void DescribeMediaHeader(string? location, InlineLinkTarget? first = null, InlineLinkTarget? second = null,
        string? plainOrigin = null, InlineLinkTarget? prefix = null, string? postLabel = null)
    {
        _header.DescribeMediaLocation(location, first, second, plainOrigin, prefix, postLabel);
    }

    internal void SetStageHeaderCommands(Action? openThread = null, Action? showOnlyThread = null) =>
        _header.SetStageCommands(openThread, showOnlyThread);

    internal bool TryRunStageHeaderCommand(bool onlyThread) => _header.TryRunStageCommand(onlyThread);

    internal void ShowDockLoadingStatus(string text) => _header.ShowStageStatus(text);

    internal void SetBottomActions(BottomMediaActions actions, string? postNumber = null)
    {
        _bottomHandlers = actions;
        _bottomPostNumber = postNumber;
        if (!_presentingMetadata && !_readingMetadata) RefreshAdditionalFacts();
    }

    internal void SetBottomTagTarget(MediaTagSubject? subject, MediaSelectionTagServices? services = null,
        Func<QuickTagPopoverOptions>? options = null, Func<bool>? current = null, Action? changed = null,
        TagQueueGroup? stampGroup = null, Func<QuickTagStamp, bool>? stampCurrent = null)
    {
        if (_bottomTagSubject != subject || !ReferenceEquals(_bottomTagServices, services)
            || _bottomTagStampGroup?.Id != stampGroup?.Id
            || stampGroup != null && !_bottomTagStampGroup!.Stamp.SequenceEqual(stampGroup.Stamp, StringComparer.Ordinal))
            ClearBottomTagEditor();
        _bottomTagSubject = subject;
        _bottomTagServices = services;
        _bottomTagOptions = options;
        _bottomTagsCurrent = current;
        _bottomTagsChanged = changed;
        _bottomTagStampGroup = stampGroup;
        _bottomTagStampCurrent = stampCurrent;
        if (_tagDock != null)
        {
            _tagDockPlanWritable = subject != null && services != null
                && services.AllowsWrite?.Invoke([subject]) != false;
            _sectionLayout?.InvalidateMeasure();
        }
        UpdateBottomTags();
    }

    private void InitializeBottomDetails()
    {
        _bottomColumns.Configure(_card, _details, BottomPictureAspect, () => _videoRow.DesiredSize.Height + _stripRow.DesiredSize.Height);
        _bottomDetails.Margin = new Thickness(WorkspaceMetrics.Space4, WorkspaceMetrics.Space8, WorkspaceMetrics.Space12, WorkspaceMetrics.Space8);
        Grid.SetColumn(_bottomRating, 1);
        _bottomDecisions.Children.Add(_bottomTagNotice);
        _bottomDecisions.Children.Add(_bottomRating);
        // r93: no row of text buttons beside the picture: the gallery is the stage bar's ⤢, the rest is in its "…".
        _bottomDetails.Children.AddRange([_bottomDecisions, _bottomTagSlot]);
        _bottomTagSlot.IsVisible = false;
        DeferredLayoutUpdate fitRows = new(() => ApplyEditorRows());
        _bottomColumns.SizeChanged += (_, e) => { if (e.HeightChanged) fitRows.Request(); };
        _bottomTagSlot.SizeChanged += (_, _) => { if (_horizontalContentApplied) fitRows.Request(); };
        _metadataSlot.SizeChanged += (_, _) => { if (_horizontalContentApplied) fitRows.Request(); };
        Grid.SetRow(_bottomColumns, 1);
        _layout.Children.Remove(_card);
        _bottomColumns.Children.Add(_card);
        _layout.Children.Insert(0, _bottomColumns);
    }

    private void RunBottomAction(Func<Task>? action, string id)
    {
        if ((!_horizontalContentApplied && !FactsFlyout.IsOpen) || !IsEffectivelyVisible || action == null) return;
        OpenActions.Start(action, id);
    }

    private Button BottomFactLink(string name, string text, Func<Task> action)
    {
        Button link = new()
        {
            Name = name, Classes = { "link" }, Padding = default, MinHeight = 0, MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Left,
            Content = new TrimTipTextBlock { Text = text, Classes = { "workspace-body-text" },
                TextWrapping = TextWrapping.Wrap, MaxLines = 2 }
        };
        link.Click += (_, _) => RunBottomAction(action, name);
        return link;
    }

    private void AddBottomPostFact()
    {
        string? number = _bottomPostNumber;
        if (string.IsNullOrWhiteSpace(number)) return;
        string label = Texts.T("media.fact.post");
        if (_bottomHandlers.Post is { } post)
            _extraGrid.AddControl(label, BottomFactLink("ReaderMediaSidebarPostLink", number, post));
        else _extraGrid.Add(label, number);
    }

    private void AddBottomHash(string hash) => _extraGrid.AddControl(Texts.T("media.fact.sha256"), BuildHashValue(hash));

    internal static Control BuildHashValue(string hash)
    {
        string label = Texts.T("media.fact.sha256");
        Control value = MediaFactGrid.CreateValue(label, hash.Length > 16 ? hash[..12] + "…" + hash[^4..] : hash,
            "ReaderMediaSidebarHash", fullValue: hash);
        string copyLabel = Texts.T("media.fact.copyHash");
        Button copy = new()
        {
            Name = "ReaderMediaSidebarCopyHash",
            Classes = { "panel-action", "command-icon" },
            Content = CommandBindings.NamedIcon("copy"),
            Command = new DelegateCommand(() => OpenActions.Start(() => MenuClipboard.CopyAsync(value, hash), "panel.copy-value"))
        };
        AutomationProperties.SetName(copy, copyLabel);
        AutomationProperties.SetHelpText(copy, copyLabel);
        ToolTip.SetTip(copy, copyLabel);
        Grid.SetColumn(copy, 1);
        return new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space4, Children = { value, copy } };
    }

    private double? BottomPictureAspect() => _videoSize is { } video && video.Height > 0 ? (double)video.Width / video.Height
        : _videoFrame?.Aspect ?? (Load.ShownSource is { Height: > 0 } source ? (double)source.Width / source.Height
        : _bitmap is { PixelSize.Height: > 0 } picture ? (double)picture.PixelSize.Width / picture.PixelSize.Height : null);

    private bool CanExposeInlineTagEditor =>
        IsPictureVisiblyExposed && (!(_keepInlineEditor || _tagDock != null) || _sections is null || CanExposeStageSections);

    private void UpdateBottomTags()
    {
        if (!CanExposeInlineTagEditor)
        {
            ClearBottomTagEditor();
            return;
        }
        UpdateBottomTagNotice();
        if ((!_horizontalContentApplied && !(SideTagDockActive && _tagDock!.Expanded || _horizontalMediaTagEdit)) || _readingMetadata || _presentingMetadata || !IsEffectivelyVisible || !this.IsAttachedToVisualTree()) return;
        if (_adaptiveDock != null && _cancelTagEditor != null) return;
        if (!CanUseMediaActions || _bottomTagSubject == null || _bottomTagServices == null || _bottomTagsCurrent?.Invoke() == false)
        {
            ClearBottomTagEditor();
            return;
        }
        if (_bottomTagFailed && _inlineFocusRequested)
        {
            _bottomTagAttempted = _bottomTagFailed = false;
            _bottomTagRetries = 0;
        }
        if (!_bottomTagAttempted && _bottomTagLifetime == null)
            OpenActions.Start(LoadBottomTagEditorAsync, "media.sidebar.inline-tags");
    }

    private async Task LoadBottomTagEditorAsync()
    {
        if (_bottomTagSubject is not { } subject || _bottomTagServices is not { } services) return;
        _bottomTagAttempted = true;
        using CancellationTokenSource lifetime = new();
        _bottomTagLifetime = lifetime;
        CancellationToken token = lifetime.Token;
        int revision = _mediumRevision;
        bool Current() => revision == _mediumRevision && !token.IsCancellationRequested && (_horizontalContentApplied || _tagDock != null && (_bottomTagSlot.Content is QuickTagSurface || SideTagDockActive && _tagDock.Expanded || _horizontalMediaTagEdit)
                || _adaptiveDock != null && _bottomTagSlot.Content is QuickTagSurface)
            && IsEffectivelyVisible && this.IsAttachedToVisualTree() && (_tagDock == null || _cancelTagEditor == null)
            && CanUseMediaActions && CanExposeInlineTagEditor && _bottomTagsCurrent?.Invoke() != false
            && services.AllowsWrite?.Invoke([subject]) != false;
        bool shown = false, failed = false;
        GalleryTagPanelSuggestions? ranking = null;
        QuickTagSurface? surface = null;
        Action? ready = null;
        try
        {
            QuickTagPopoverOptions options = _bottomTagOptions?.Invoke() ?? QuickTagPopoverOptions.Defaults(TagContext.Empty);
            ranking = options.Suggestions as GalleryTagPanelSuggestions;
            IQuickTagTarget target = await Task.Run(() => QuickTagTarget.For(new MediaTagSession(subject, services.Load,
                (name, medium, ct) => Current() ? services.DefineAndSetMany(name, [medium], null, ct) : throw new OperationCanceledException(token),
                (tag, medium, assigned, ct) => Current() ? services.SetMany(tag, [medium], assigned, null, ct) : throw new OperationCanceledException(token))), token);
            if (!Current()) return;
            if (target.Snapshot == null) { failed = true; return; }
            using QuickTagSession session = options.NewSession(target);
            using QuickTagSurface editor = new(session, options.Quick, "ReaderMediaSidebarInlineTags", inline: true)
            {
                FocusOnAttach = false, ShortcutContext = _decision.KeyContext ?? "gallery", ReadSourceTags = options.ReadSourceTags,
                CanEditTarget = () => !_readingMetadata && Current(), CanUndoTarget = Current, WriteToken = token,
                CanUseStamp = () => Current() && (_bottomTagStampCurrent?.Invoke(session.Stamp) ?? true),
                VerifyBeforeWriteAsync = async ct => Current() && await VerifyImageActionAsync(ct) && Current()
            };
            surface = editor;
            if (_tagDock != null)
            {
                editor.UseMediaDockCompact(CompactTagDockActive);
                editor.CloseRequested += () =>
                {
                    if (SideTagDockActive) CloseSideTagDock();
                    else CloseHorizontalMediaTagDock();
                };
            }
            void NotifyChanged() => Dispatcher.UIThread.Post(() =>
            {
                if (Current()) _bottomTagsChanged?.Invoke();
            }, DispatcherPriority.Background);
            if (TopLevel.GetTopLevel(this) is MainWindow window) editor.FilterMediaByTag = window.FilterFromOwnedTag;
            if (options.Suggestions is { } suggestions) editor.Suggestions = suggestions;
            if (ranking != null)
            {
                ready = () => Dispatcher.UIThread.Post(() =>
                {
                    if (!Current()) return;
                    editor.Refresh();
                    if (_horizontalMediaTagEdit) _tagsSection?.InvalidateBodyMeasure();
                }, DispatcherPriority.Background);
                ranking.Ready += ready;
                ranking.Warm(target.Snapshot);
            }
            session.Applied += change =>
            {
                NotifyChanged();
                if (change.Assigned) options.Recent?.Touch(change.Tag);
            };
            session.Updated += () => { if (target.Undone) NotifyChanged(); };
            _bottomTagSlot.Content = editor;
            _bottomTagSlot.IsVisible = true;
            _allTags.IsVisible = false;
            shown = true;
            _bottomTagRetries = 0;
            ApplyEditorRows(editor);
            PlaceDecisionStrip();
            if (_horizontalMediaTagEdit) _tagsSection?.InvalidateBodyMeasure();
            if (CompactTagDockActive) FocusSideTagDock();
            else
            {
                if (_inlineFocusRequested) editor.FocusField();
                _inlineFocusRequested = false;
            }
            TaskCompletionSource dismissed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = token.Register(() => dismissed.TrySetResult());
            await dismissed.Task;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            failed = true;
            Serilog.Log.Warning(error, "Could not open the inline tag field");
        }
        finally
        {
            if (ranking != null && ready != null) ranking.Ready -= ready;
            ranking?.Dispose();
            if (surface != null && ReferenceEquals(_bottomTagSlot.Content, surface)) RemoveBottomTagSurface();
            bool ours = ReferenceEquals(_bottomTagLifetime, lifetime);
            if (ours) _bottomTagLifetime = null;
            // r98: a load that ended without a field and without being replaced must not leave the field away for good. Before, the attempt
            // flag stayed set, so this medium never got its field again (Tom's "Sterne, No label, darunter nichts"). A passing state (the
            // panel re-arranging, a pending cursor, a decode) gets a bounded retry; a real failure says so in the field's row.
            if (ours && !shown && !token.IsCancellationRequested)
            {
                _bottomTagFailed = failed;
                if (!failed && _bottomTagRetries++ < BottomTagRetryLimit)
                {
                    _bottomTagAttempted = false;
                    Dispatcher.UIThread.Post(UpdateBottomTags, DispatcherPriority.Background);
                }
            }
            UpdateBottomTagNotice();
        }
    }


    private const int BottomTagRetryLimit = 3;

    private void ClearBottomTagEditor()
    {
        CancellationTokenSource? lifetime = _bottomTagLifetime;
        _bottomTagLifetime = null;
        _bottomTagAttempted = false;
        _bottomTagRetries = 0;
        _bottomTagFailed = false;
        _inlineFocusRequested = false;
        lifetime?.Cancel();
        RemoveBottomTagSurface();
    }

    private void RemoveBottomTagSurface()
    {
        if (_bottomTagSlot.IsKeyboardFocusWithin) SettingsButton.Focus();
        _bottomTagSlot.Content = null;
        _bottomTagSlot.IsVisible = false;
        _allTags.IsVisible = _horizontalContentApplied && _allTags.Children.Count > 0;
        PlaceDecisionStrip();
        UpdateBottomTagNotice();
        if (_horizontalMediaTagEdit) _tagsSection?.InvalidateBodyMeasure();
    }

    /// <summary>
    /// r98: ♡ · rating · label stand at the right end of the tag field's row while the field is there, else in the same place of the
    /// decision row (left of them then the reason the field is missing), so stepping to the next picture moves neither.
    /// </summary>
    private void PlaceDecisionStrip()
    {
        QuickTagSurface? editor = _bottomTagSlot.Content as QuickTagSurface;
        if (editor?.FieldRow != null && _horizontalContentApplied)
        {
            if (!_keepInlineEditor) editor.SetFieldTrailing(_bottomRating);
            _bottomDecisions.IsVisible = false;
            return;
        }
        if (_bottomRating.Parent is QuickTagFieldRow row) row.SetTrailing(null);
        if (_bottomRating.Parent == null) _bottomDecisions.Children.Add(_bottomRating);
        _bottomDecisions.IsVisible = true;
    }

    /// <summary>The reason beside ♡ · rating · label while the tag field is not shown; empty while it is.</summary>
    internal string BottomTagNotice => _bottomTagNotice.Text ?? string.Empty;

    private void UpdateBottomTagNotice()
    {
        string? text = null;
        if (_bottomTagSlot.Content is not QuickTagSurface && _horizontalContentApplied && _fileName.Length > 0)
        {
            if (!_keepInlineEditor || IsPictureVisiblyExposed)
            {
                string? blocked = _imageVerified == false ? Texts.T("reader.sidebar.unavailable") : _tagsBlocked;
                text = blocked ?? Texts.T(_bottomTagFailed ? "reader.sidebar.unavailable" : "reader.sidebar.loading");
            }
        }
        if (SideTagDockActive && _tagDock!.Expanded)
            _tagDock.SetNotice(_bottomTagSlot.Content != null ? null : Texts.T(_bottomTagFailed
                ? "reader.sidebar.unavailable" : "reader.sidebar.loading"));
        _bottomTagNotice.Text = text;
        ToolTip.SetTip(_bottomTagNotice, text);
    }

    internal static int BottomTagSuggestionRows(double height) =>
        Math.Clamp((int)Math.Floor((height - 204) / QuickTagSurface.SuggestionRowHeight), 0, 8);

    /// <summary>Shows only complete suggestion rows in the space left by the assigned tags and editor chrome.</summary>
    private void ApplyEditorRows(QuickTagSurface? editor = null)
    {
        editor ??= _bottomTagSlot.Content as QuickTagSurface;
        if (editor == null) return;
        if (SideTagDockActive)
            editor.InlineSuggestionRows = TagDockPreferences.SuggestionRows;
        else if (_horizontalMediaTagEdit) editor.InlineSuggestionRows = 1;
        else if (_horizontalContentApplied)
        {
            int rows = BottomTagSuggestionRows(_bottomColumns.Bounds.Height);
            double available = _metadataSlot.Viewport.Height - (_metadataBody.DesiredSize.Height - editor.Bounds.Height);
            editor.InlineSuggestionRows = editor.FitInlineSuggestionRows(available, TagDockPreferences.SuggestionRows, rows);
        }
        else editor.InlineSuggestionRows = null;
    }

    internal void SetBottomVideoEntry(string key, GalleryEntry entry, TimeSpan? posterDuration = null)
    {
        if (_mediumKey != key || entry.Kind != SavedMediaKind.Video) return;
        _bottomVideoEntry = entry;
        if (ShowsVideoFacts && posterDuration is { } duration && _videoDuration != duration)
        {
            _videoDuration = duration;
            RefreshFacts();
        }
        UpdateBottomVideoFacts();
    }

    private bool ShowsVideoFacts => FactsFlyout.IsOpen || _factsSection is { Expanded: true, IsEffectivelyVisible: true };

    private void UpdateBottomVideoFacts()
    {
        if (!ShowsVideoFacts || !IsEffectivelyVisible || !this.IsAttachedToVisualTree()
            || _bottomVideoEntry is not { } entry) return;
        if (VideoPosterCache.TryGetInfo(entry.Asset, out var cached))
        {
            Present(cached);
            return;
        }
        if (_bottomVideoAttempted || _bottomVideoRead != null || _videoDuration != null || !CanUseMediaActions
            || entry.Asset.Length > Config.MediaDecoderOptions.Current.VideoBytes) return;
        _bottomVideoAttempted = true;
        OpenActions.Start(ReadAsync, "media.sidebar.video-facts");

        async Task ReadAsync()
        {
            using CancellationTokenSource read = new();
            _bottomVideoRead = read;
            try
            {
                ReaderHoverVideoInfo info = await Task.Run(() => ReaderHoverVideoFrames.ReadInfoAsync(entry, read.Token), read.Token);
                if (!read.IsCancellationRequested && ShowsVideoFacts && IsEffectivelyVisible && CanUseMediaActions)
                    Present(info);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException)
            {
                Serilog.Log.Debug(error, "Could not read bottom media video facts");
            }
            finally
            {
                if (ReferenceEquals(_bottomVideoRead, read)) _bottomVideoRead = null;
            }
        }

        void Present(ReaderHoverVideoInfo info)
        {
            if (info.DurationMs <= 0 || info.DurationMs > TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerMillisecond
                || info.Width > int.MaxValue || info.Height > int.MaxValue) return;
            TimeSpan duration = TimeSpan.FromTicks(info.DurationMs * TimeSpan.TicksPerMillisecond);
            (int Width, int Height)? size = info.Width > 0 && info.Height > 0 ? ((int)info.Width, (int)info.Height) : null;
            if (_videoDuration == duration && (_videoSize == size || size == null)) return;
            _videoDuration = duration;
            _videoSize = size ?? _videoSize;
            _sectionLayout?.InvalidateMeasure();
            RefreshFacts();
        }
    }

    private void CancelBottomVideoRead()
    {
        _bottomVideoRead?.Cancel();
        _bottomVideoRead = null;
        _bottomVideoAttempted = false;
    }

    internal bool IsInlineTagSource(object? source) => source is Visual visual && (InBar(_bottomTagSlot, visual) || _tagDock != null && InBar(_tagDock, visual))
        || Controls.QuickTagPopover.Current?.OwnsKeySource(source) == true;

    /// <summary>
    /// r98: the stage beside the tag editor gets a width of its own (dragged at the grip and remembered by the host), not one that follows the
    /// picture's aspect: so neither the stage nor the editor moves when the next picture is portrait instead of landscape. Without a host
    /// (Archive, Reader) the old aspect rule stays.
    /// </summary>
    internal void ConfigureBottomStageWidth(Func<int> read, Func<int, Task> save) => _bottomColumns.ConfigureStage(read, save);

    internal void RefreshBottomStageWidth() => _bottomColumns.InvalidateMeasure();

    internal void SetBottomStageLocked(bool locked) => _bottomColumns.SetStageLocked(locked);


    internal Control? BottomStageGrip => _bottomColumns.Grip;

    internal double BottomStageWidth => _bottomColumns.StageWidthFor(_bottomColumns.Bounds.Width);

    private sealed class BottomMediaColumns : Panel
    {
        private Control _picture = null!, _details = null!;
        private Func<double?> _aspect = null!;
        private Func<double> _controlsHeight = null!;
        private Func<int>? _readStage;
        private Func<int, Task>? _saveStage;
        private Border? _grip;
        private Avalonia.Input.IPointer? _dragPointer;
        private bool _locked;
        private int? _pendingWidth;
        private int _saveRevision;
        private double? _dragWidth;
        private double _dragStartX, _dragStartWidth;
        internal bool HasDetails { get; set; }
        internal Control? Grip => _grip;

        /// <summary>Inset of the stage from the dock's edges and the grip's width between stage and editor.</summary>
        internal const double StageInset = WorkspaceMetrics.Space8, GripWidth = PanelResizeGrip.DockGap, MinimumDetailsWidth = 480;

        internal void Configure(Control picture, Control details, Func<double?> aspect, Func<double> controlsHeight)
        {
            _picture = picture;
            _details = details;
            _aspect = aspect;
            _controlsHeight = controlsHeight;
        }

        internal void ConfigureStage(Func<int> read, Func<int, Task> save)
        {
            _readStage = read;
            _saveStage = save;
            if (_grip != null) return;
            Border handle = new()
            {
                Width = 2, Height = 32, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
                [!Border.CornerRadiusProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Shape.Radius.Micro"),
                [!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Line.Strong")
            };
            Border grip = _grip = new()
            {
                Name = "ReaderMediaSidebarStageGrip", Background = Brushes.Transparent, Focusable = true,
                IsEnabled = !_locked, IsTabStop = !_locked,
                Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.SizeWestEast), Child = handle
            };
            string label = Texts.T("media.panel.resize");
            AutomationProperties.SetName(grip, label);
            AutomationProperties.SetAutomationId(grip, grip.Name);
            ToolTip.SetTip(grip, label);
            void Accent(bool on) => handle[!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(
                on ? "Workspace.Accent" : "Workspace.Line.Strong");
            grip.PointerEntered += (_, _) => Accent(true);
            grip.PointerExited += (_, _) => Accent(_dragWidth != null || grip.IsKeyboardFocusWithin);
            grip.GotFocus += (_, _) => Accent(true);
            grip.LostFocus += (_, _) => Accent(false);
            grip.PointerPressed += (_, e) =>
            {
                if (_locked || !e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
                _dragStartX = e.GetPosition(this).X;
                _dragStartWidth = StageWidthFor(Bounds.Width);
                _dragWidth = _dragStartWidth;
                _dragPointer = e.Pointer;
                e.Pointer.Capture(grip);
                e.Handled = true;
            };
            grip.PointerMoved += (_, e) =>
            {
                if (_dragWidth == null) return;
                _dragWidth = ClampStage(_dragStartWidth + e.GetPosition(this).X - _dragStartX, Bounds.Width);
                InvalidateArrange();
            };
            grip.PointerReleased += (_, e) =>
            {
                if (_dragWidth is not { } width) return;
                _dragWidth = null;
                _dragPointer = null;
                e.Pointer.Capture(null);
                Commit(width);
                Accent(grip.IsPointerOver);
            };
            grip.PointerCaptureLost += (_, _) =>
            {
                if (_dragWidth is not { } width) return;
                _dragWidth = null;
                _dragPointer = null;
                Commit(width);
            };
            grip.KeyDown += (_, e) =>
            {
                int step = e.Key switch { Avalonia.Input.Key.Left => -1, Avalonia.Input.Key.Right => 1, _ => 0 };
                if (_locked || step == 0 || e.KeyModifiers != Avalonia.Input.KeyModifiers.None) return;
                e.Handled = true;
                Commit(ClampStage(StageWidthFor(Bounds.Width) + step * AdaptiveMediaDockRules.KeyStep, Bounds.Width));
            };
            Children.Add(grip);
        }

        internal void SetStageLocked(bool locked)
        {
            if (_locked == locked) return;
            _locked = locked;
            if (_grip != null) _grip.IsEnabled = _grip.IsTabStop = !locked;
            if (locked)
            {
                _dragWidth = null;
                if (_dragPointer is { } pointer && ReferenceEquals(pointer.Captured, _grip)) pointer.Capture(null);
                _dragPointer = null;
            }
            InvalidateMeasure();
        }

        private void Commit(double width)
        {
            if (_locked || _saveStage is not { } save) return;
            int value = (int)Math.Round(width);
            InvalidateMeasure();
            if ((_pendingWidth ?? _readStage?.Invoke()) == value) return;
            _pendingWidth = value;
            int revision = ++_saveRevision;
            OpenActions.Start(async () =>
            {
                try { await save(value); }
                finally
                {
                    if (revision == _saveRevision)
                    {
                        _pendingWidth = null;
                        InvalidateMeasure();
                    }
                }
            }, "tagging.panel.stage-width");
        }

        internal static double DefaultStageWidth(double total) => Math.Clamp(total * 0.28, Config.TaggingPanelStageWidthMinimum, 760);

        internal static double ClampStage(double width, double total)
        {
            double maximum = Math.Max(160, total - 2 * StageInset - GripWidth - MinimumDetailsWidth);
            return Math.Clamp(width, Math.Min(160, maximum), maximum);
        }

        internal double StageWidthFor(double total)
        {
            if (_dragWidth is { } dragging) return dragging;
            int saved = _pendingWidth ?? _readStage?.Invoke() ?? 0;
            return ClampStage(saved > 0 ? saved : DefaultStageWidth(total), total);
        }

        internal static double PictureWidth(Size size, double? aspect, double controlsHeight)
        {
            double usable = Math.Max(0, size.Width - WorkspaceMetrics.Space12);
            double cap = usable * 0.55;
            return aspect is > 0 && double.IsFinite(size.Height)
                ? Math.Clamp(Math.Max(0, size.Height - controlsHeight) * aspect.Value, Math.Min(96, cap), cap)
                : usable * 0.45;
        }

        private bool FixedStage => _readStage != null;

        protected override Size MeasureOverride(Size availableSize)
        {
            if (_grip != null) _grip.IsVisible = HasDetails && FixedStage && !_locked;
            if (!HasDetails)
            {
                _picture.Measure(availableSize);
                return _picture.DesiredSize;
            }
            double width = double.IsFinite(availableSize.Width) ? availableSize.Width : AdaptiveMediaDockRules.HorizontalContentMinimumWidth;
            Size space = new(width, availableSize.Height);
            if (FixedStage)
            {
                double stage = StageWidthFor(width);
                double height = double.IsFinite(space.Height) ? Math.Max(0, space.Height - 2 * StageInset) : double.PositiveInfinity;
                _picture.Measure(new Size(stage, height));
                _grip!.Measure(new Size(GripWidth, height));
                _details.Measure(new Size(Math.Max(0, width - StageInset - stage - GripWidth), space.Height));
                return new Size(width, double.IsFinite(space.Height) ? space.Height
                    : Math.Max(_picture.DesiredSize.Height + 2 * StageInset, _details.DesiredSize.Height));
            }
            double picture = PictureWidth(space, _aspect(), 0);
            _picture.Measure(new Size(picture, space.Height));
            double fitted = PictureWidth(space, _aspect(), _controlsHeight() + _picture.Margin.Top + _picture.Margin.Bottom);
            if (fitted != picture) _picture.Measure(new Size(fitted, space.Height));
            _details.Measure(new Size(Math.Max(0, width - fitted - WorkspaceMetrics.Space12), space.Height));
            return new Size(width, double.IsFinite(space.Height) ? space.Height : Math.Max(_picture.DesiredSize.Height, _details.DesiredSize.Height));
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (!HasDetails)
            {
                _picture.Arrange(new Rect(finalSize));
                _grip?.Arrange(default);
                return finalSize;
            }
            if (FixedStage)
            {
                // The picture keeps a normal inset from the window's edge; the grip is the gap between stage and editor.
                double stage = StageWidthFor(finalSize.Width);
                double height = Math.Max(0, finalSize.Height - 2 * StageInset);
                _picture.Arrange(new Rect(StageInset, StageInset, stage, height));
                _grip!.Arrange(new Rect(StageInset + stage, StageInset, GripWidth, height));
                double start = StageInset + stage + GripWidth;
                _details.Arrange(new Rect(start, 0, Math.Max(0, finalSize.Width - start), finalSize.Height));
                return finalSize;
            }
            double picture = PictureWidth(finalSize, _aspect(), _controlsHeight() + _picture.Margin.Top + _picture.Margin.Bottom);
            _picture.Arrange(new Rect(0, 0, picture, finalSize.Height));
            double detailsStart = picture + WorkspaceMetrics.Space12;
            _details.Arrange(new Rect(detailsStart, 0, Math.Max(0, finalSize.Width - detailsStart), finalSize.Height));
            return finalSize;
        }
    }
}
