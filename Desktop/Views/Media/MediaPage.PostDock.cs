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
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan;

public sealed partial class MediaPage
{
    private MediaStagePostSection? _postDock;
    private MediaPostReader? _postReader;
    private MediaLibraryEntry? _postOccurrence;
    private MediaLibraryEntry[] _postOccurrences = [];
    private MediaLibraryTileKey? _postTile;
    private (ArchivePostId Id, long Revision)? _postTarget;
    private CancellationTokenSource? _postCountRead;
    private bool _postSummaryDirty;
    private int? _postCount;
    private string? _postText;
    private MediaPostCapture? _postCapture;
    private Button? _stageOccurrences;
    private Flyout? _postOccurrenceMenu;

    internal MediaStagePostSection? PostDock => _postDock;
    internal Func<MediaPostReadingOptions?>? ReadPostOptions { get; set; }
    internal Action<MediaPostCapture, Control>? ReadPanelPost { get; set; }
    private MediaSectionPreferences? _mediaSections;
    private MediaSectionPreferences CurrentPanelSections => _mediaSections ?? new();

    internal void RestorePanelSections(MediaSectionPreferences? preferences)
    {
        _mediaSections = preferences;
        _panel?.ConfigureStageSections(CurrentPanelSections);
        RefreshPanelPost();
    }

    internal void RestorePanelPost(bool? expanded) => RestorePanelSections(CurrentPanelSections with
    {
        InfoVisible = expanded == true, AutoExpand = false,
        HorizontalInfoHidden = expanded != true,
        OpenSection = expanded == true ? MediaInfoSectionKind.Post : MediaInfoSectionKind.None
    });

    private MediaStagePostSection CreatePanelPostDock(Control stage, Button tags, Button favorite, Button enlarge)
    {
        _postReader = new(_openReader, OpenManifestAsync, AllowsPanelPostThread);
        MediaPostRepliesView replies = new(includeOpening: true)
        {
            Reader = _postReader, Options = PanelPostOptions, AllowsMedia = entry => AllowsPanelPostThread(entry.Key.Thread),
            MediaRequested = ShowPanelReplyMedia,
            ReadRequested = capture => ReadPanelPost?.Invoke(capture, _grid),
            Loaded = () =>
            {
                if (_postDock is not { } dock) return;
                dock.OnRepliesLoaded();
            }
        };
        MediaStagePostSection post = _postDock = new(_panel!, stage, replies, deferHiddenChrome: _deferSetup);
        post.ExpandedChanged = expanded =>
        {
            UpdatePanelPostRead();
        };
        _panel!.SetSectionExposureCallback(exposed =>
        {
            if (exposed) PresentPanelPost();
            else
            {
                CancelPostCount();
                _postCount = null;
                _postText = null;
                _postCapture = null;
                post.Clear();
            }
        });
        post.Read.Click += (_, _) =>
        {
            if ((replies.Opening ?? post.AutomaticCapture) is { } opening) ReadPanelPost?.Invoke(opening, _grid);
        };
        MediaStageBar bar = post.StageBar;
        // Install the one label editor before attaching Rate, while the bar is still
        // detached. This also avoids building a temporary color button on first use.
        bar.UseDirectColorEditor();
        bar.Step = StepMediaStage;
        bar.BindPositionJump(bar, JumpMediaStage);
        _stageOccurrences = MediaStageBar.Action("MediaStageOccurrences", "copy", null, () => ShowPostOccurrences(bar.ActionAnchor(MediaStageSlot.Occurrences, _stageOccurrences!)));
        bar.Attach(MediaStageSlot.Rate, tags);
        bar.Attach(MediaStageSlot.Favorite, favorite);
        bar.EnableRating();
        bar.Attach(MediaStageSlot.Occurrences, _stageOccurrences);
        Button more = MediaStageBar.Action("MediaStageMore", "more-horizontal", null, () =>
        {
            if (_mediaMenuPresenter.Origin == bar.More && _mediaMenuPresenter.Menu is { IsOpen: true } open)
                open.Close();
            else if (_panel is { IsShowingStalePicture: false } panel && _panelRow is { } row)
                OpenSharedMediaMenu(row, panel.Frame, _panelVideo, keyboard: true, stageMenuAnchor: bar.More);
        });
        bar.Attach(MediaStageSlot.More, more);
        bar.Attach(MediaStageSlot.Enlarge, enlarge);
        LocalizePanelPost();
        return post;
    }

    private bool AllowsPanelPostThread(ResourceId thread) =>
        new MediaContentBoundary(_contentProfile?.Filter, ReadBooruCatalog).Allows(thread);

    private MediaPostReadingOptions? PanelPostOptions() =>
        ReadPostOptions == null ? new(CompiledPostFilters.Empty, default, ReaderSpoilerMode.Hide) : ReadPostOptions();

    internal void InvalidatePanelPostRules()
    {
        ClearPanelPostReads();
        RefreshMediaThreadTitles();
        RefreshPanelPost();
    }

    private void LocalizePanelPost()
    {
        if (_postDock == null) return;
        _postDock.Localize();
        if (_stageOccurrences is { } occurrences)
        {
            string label = Texts.T("media.occurrences");
            ToolTip.SetTip(occurrences, label);
            AutomationProperties.SetName(occurrences, label);
        }
        if (_postDock.StageBar.More is { } more)
        {
            string label = Texts.T("media.stage.moreActions");
            ToolTip.SetTip(more, label);
            AutomationProperties.SetName(more, label);
        }
    }

    private void StepMediaStage(int delta)
    {
        if (!CanRunPanel || _panelObscured || MediaStageNeighbor(_panelRow, delta) is not { } index) return;
        if (_grid.SelectedIndex != index) _grid.SelectedIndex = index;
        else RequestPanel(SelectedRow);
        _grid.ScrollIntoView(index);
    }

    private bool JumpMediaStage(int number)
    {
        if (!CanRunPanel || _panelObscured || _panelRow is not { Index: >= 0 } row) return false;
        if (ThreadMediaNumberOf(row.Entry) is not int current)
        {
            StepMediaStage(number - 1 - row.Index);
            return true;
        }
        if (number == current) return true;
        for (int i = 0; i < _tiles.Count; i++)
        {
            if (ThreadMediaNumberOf(_tiles[i].Entry) != number) continue;
            StepMediaStage(i - row.Index);
            return true;
        }
        return false;
    }

    private int? MediaStageNeighbor(MediaLibraryTileRow? row, int delta)
    {
        // A reply opened outside the filtered raster has no raster neighbors.
        if (row == null || row.Index < 0 || row.Index >= _tiles.Count) return null;
        int index = row.Index + delta;
        return index >= 0 && index < _tiles.Count ? index : null;
    }

    private void RefreshPanelPost()
    {
        if (_postDock is not { } dock) return;
        MediaLibraryTileRow? row = CanRunPanel && !_panelObscured ? _panelRow : null;
        dock.StageBar.IsVisible = row != null;
        PresentPanelStagePosition(row);
        MediaLibraryTileKey? tile = row == null ? null : MediaLibraryTileKey.Of(row.Tile);
        if (_postTile != tile) _postOccurrence = null;
        _postTile = tile;
        MediaContentBoundary boundary = _presentIndex?.Boundary ?? new(_contentProfile?.Filter, ReadBooruCatalog);
        _postOccurrences = row?.Tile.Occurrences.Where(boundary.Allows).ToArray() ?? [];
        if (_postOccurrence is { } previous)
            _postOccurrence = _postOccurrences.FirstOrDefault(entry => SamePanelMediumOccurrence(entry, previous));
        MediaLibraryEntry? current = _postOccurrence ?? _postOccurrences.FirstOrDefault(entry => entry == row?.Entry);
        _stageOccurrences!.IsVisible = row?.Tile.IsGroup == true;
        (ArchivePostId Id, long Revision)? target = current is { PostId: { } id, IsCatalogMedium: false }
            ? (new ArchivePostId(current.Thread, id), current.ThreadRevision) : null;
        bool samePost = _postTarget?.Id == target?.Id && target != null;
        if (_postTarget != target)
        {
            if (samePost)
            {
                // Keep the open post section and "Read in thread" action intact while another reply arrives in the same thread;
                // refresh the reply summary quietly in the background without collapsing sections.
                CancelPostCount();
                _postTarget = target;
                _postSummaryDirty = true;
            }
            else
            {
                ClearPanelPostReads();
                _postTarget = target;
            }
        }
        PresentPanelPost();
    }

    private void PresentPanelPost()
    {
        if (_postDock is not { } dock) return;
        if (_panel?.CanExposeStageSections == true)
        {
            dock.Describe(_postTarget?.Id.PostId);
            MediaLibraryTileRow? row = _panelRow;
            MediaLibraryEntry? current = _postOccurrence ?? _postOccurrences.FirstOrDefault(entry => entry == row?.Entry);
            string title = current == null ? string.Empty : ThreadTitlePresentation.ForEntry(current,
                _panelTitleEntry?.Thread == current.Thread ? _panelThreadTitle : null);
            PresentPanelPostLinks(dock, row, current, _postTarget, title);
            dock.SetSummary(_postCount);
            UpdatePanelPostRead();
        }
        else
        {
            CancelPostCount();
            dock.Clear();
        }
    }

    private void PresentPanelStagePosition(MediaLibraryTileRow? row)
    {
        if (_postDock?.StageBar is not { } bar) return;
        bar.SetPositionExposed(row != null && _panel?.IsLocalPictureExposed != false);
        if (row == null || _panel?.IsLocalPictureExposed == false)
        {
            bar.SetPosition(0, 0, null);
            return;
        }
        GalleryTagPanelPosition position = PanelPositionOf(row);
        bool inRaster = row.Index >= 0;
        bar.SetPosition(inRaster ? position.Number : 0, position.Count, inRaster ? MediaPositionText.Long(position) : null, row,
            canPrevious: MediaStageNeighbor(row, -1) != null, canNext: MediaStageNeighbor(row, 1) != null);
    }

    internal bool CanTogglePanelPost => _postTarget != null && _postDock?.HasPost == true && CanRunPanel && !_panelObscured
        && (_panel?.IsBottomDock != true || _panel.HorizontalInfoAvailable);

    internal void TogglePanelPost()
    {
        if (_postDock is not { } dock || !CanTogglePanelPost) return;
        if (_panel is { IsBottomDock: true, UsesCompactStage: false })
        {
            TopLevel.GetTopLevel(_panel)?.UpdateLayout();
            if (!_panel.HorizontalInfoAvailable) return;
            _panel.ToggleInfoPanel();
            TopLevel.GetTopLevel(_panel)?.UpdateLayout();
            NavigationMethod horizontalMethod = WorkspaceFocusInput.Current;
            if (!dock.IsExpanded) dock.StageBar.More?.Focus(horizontalMethod);
            else if (dock.Read.IsEffectivelyVisible && dock.Read.IsEffectivelyEnabled) dock.Read.Focus(horizontalMethod);
            return;
        }
        dock.Disclosure.IsChecked = !dock.IsExpanded;
        NavigationMethod method = WorkspaceFocusInput.Current;
        if (dock.IsExpanded) dock.Disclosure.Focus(method);
        else dock.StageBar.More?.Focus(method);
    }

    internal bool TryRoutePanelPostKey(KeyEventArgs e, bool escapeOnly = false)
    {
        if (e.Handled || ShortcutService.IsCapturing || !_panelShown || _panelObscured || _postDock is not { } dock
            || _panel?.IsInlineTagSource(e.Source) == true || CommandRouter.IsNativeInput(e.Source, e.Key) || e.Source is not Visual source
            || !source.GetSelfAndVisualAncestors().Contains(this)) return false;
        if (!escapeOnly && CanTogglePanelPost && ShortcutService.Current.Matches(e, "media.post.toggle", "media"))
        {
            e.Handled = true;
            TogglePanelPost();
            return true;
        }
        if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None
            || _panel?.IsStageSectionSource(source) == true && !dock.OwnsPostSource(source)) return false;
        // The post section starts expanded, even before a post is available.
        // Leave the active page-level Escape step to OnPageEscape or the grid.
        if (!dock.OwnsPostSource(source) && (_focusMode || _exportAllAsk.IsVisible || _queueAsk.IsVisible || _stampRequest != null))
            return false;
        if (_panel?.UsingAutomaticSections == true && !dock.OwnsPostSource(source)) return false;
        if (dock.IsExpanded && dock.Replies.FoldReply()) { e.Handled = true; return true; }
        if (dock.IsExpanded && CanTogglePanelPost) { e.Handled = true; TogglePanelPost(); return true; }
        // A collapsed post must not consume Escape from the picture in the tunnel.
        // OnPageEscape ends focus mode before handing panel focus back to the grid.
        if (!dock.IsPostFocused) return false;
        e.Handled = true;
        FocusGridNow();
        return true;
    }

    private void ClearPanelPostReads()
    {
        CancelPostCount();
        _postSummaryDirty = false;
        _postTarget = null;
        _postCount = null;
        _postText = null;
        _postCapture = null;
        _postDock?.Clear();
        _postDock?.SetSummary(null);
        _postDock?.PresentLinks(null, null, null);
        _postDock?.Replies.Clear();
        _postOccurrenceMenu?.Hide();
        _postOccurrenceMenu = null;
        if (_postDock is { } dock) dock.Read.IsEnabled = false;
    }

    private void CancelPostCount()
    {
        _postCountRead?.Cancel();
        _postCountRead = null;
    }

    private async Task PreparePanelPostLayoutAsync(CancellationToken token)
    {
        if (_panel?.UsingAutomaticSections != true || _postCount != null
            || _postTarget is not { } target || PanelPostOptions() is not { } options) return;
        try
        {
            var (count, body, capture) = await Task.Run(() => _postReader!.SummaryAsync(target.Id, options, token), token);
            if (token.IsCancellationRequested || _postTarget != target || PanelPostOptions() != options) return;
            _postCount = count;
            _postText = body;
            _postCapture = capture;
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Serilog.Log.Debug("Could not prepare the media post summary ({FailureType}).", error.GetType().Name);
        }
    }

    private void UpdatePanelPostRead()
    {
        if (_postDock is not { HasPost: true } dock || _postTarget is not { } post || !CanRunPanel || _panelObscured) return;
        bool automatic = _panel?.UsingAutomaticSections == true;
        dock.PresentAutomaticText(automatic, _postText, _postCapture);
        MediaTagDockPreferences? preferences = ReadTagDockPreferences?.Invoke() ?? new();
        dock.UpdateReading(post.Id, automatic, preferences.FillFreeSpace ? preferences : null);
        if ((_postCount != null && !_postSummaryDirty) || _postCountRead != null || PanelPostOptions() is not { } options) return;
        bool quietRefresh = _postSummaryDirty && _postCount != null;
        _postSummaryDirty = false;
        var request = _postCountRead = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        OpenActions.Start(() => ReadPostCountAsync(post, options, request, quietRefresh), "media.post.summary");
    }

    private async Task ReadPostCountAsync((ArchivePostId Id, long Revision) post, MediaPostReadingOptions options,
        CancellationTokenSource request, bool quietRefresh = false)
    {
        CancellationToken token = request.Token;
        try
        {
            if (!quietRefresh) await Task.Delay(MediaPostRepliesView.FollowDelayMs, token);
            var (count, body, capture) = await Task.Run(() => _postReader!.SummaryAsync(post.Id, options, token), token);
            if (token.IsCancellationRequested || PanelPostOptions() != options || _postTarget != post
                || _panel?.CanExposeStageSections != true || _postDock is not { HasPost: true } dock) return;
            _postCount = count;
            _postText = body;
            _postCapture = capture;
            dock.SetSummary(count);
            UpdatePanelPostRead();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (!token.IsCancellationRequested)
                Serilog.Log.Debug("Could not read the media post summary ({FailureType}).", error.GetType().Name);
        }
        finally
        {
            if (ReferenceEquals(_postCountRead, request)) _postCountRead = null;
            request.Dispose();
        }
    }

    private void ShowPostOccurrences(Control anchor)
    {
        if (_panel is not { } region || _panelRow is not { } row || row.Tile.Occurrences.Count < 2) return;
        if (_postOccurrenceMenu is { IsOpen: true } previous) { previous.Hide(); return; }
        string title = Texts.T("media.occurrences");
        MediaLibraryEntry[] occurrences = _postOccurrences;
        LayoutMenuRow[] rows = occurrences.Select((occurrence, index) => new LayoutMenuRow(
            LayoutMenuRowKind.Choice, index.ToString(System.Globalization.CultureInfo.InvariantCulture),
            occurrence.PostId is { } id
                ? "/" + occurrence.Thread.Board + "/ · " + GalleryViewer.FormatPostAssociation(id, occurrence.Position)
                : occurrence.Name ?? ThreadTitlePresentation.ForEntry(occurrence))
        {
            Group = "MediaPostOccurrence",
            Checked = occurrence == (_postOccurrence ?? row.Entry)
        }).Append(new LayoutMenuRow(LayoutMenuRowKind.Action, "media.occurrences", title) { IconKey = "copy" }).ToArray();

        Flyout menu = new() { FlyoutPresenterClasses = { "dock-media-flyout" }, OverlayInputPassThroughElement = anchor };
        LayoutMenuPanel items = new("MediaPostOccurrenceMenu", () => new(string.Empty, rows), choice =>
        {
            if (!ReferenceEquals(_panelRow, row)) return;
            menu.Hide();
            if (choice.Id == "media.occurrences")
                Dispatcher.UIThread.Post(() => { if (ReferenceEquals(_panelRow, row)) ShowOccurrences(row.Tile); });
            else if (int.TryParse(choice.Id, out int index) && AllowsPanelPostThread(occurrences[index].Thread))
            {
                _postOccurrence = occurrences[index];
                RefreshPanelPost();
            }
        }, dockMenu: true);
        items.Refresh();
        items.CloseRequested += menu.Hide;
        items.AddHandler(KeyDownEvent, (_, e) => { if (items.HandleMenuKey(e)) e.Handled = true; }, RoutingStrategies.Tunnel);
        Border frame = new()
        {
            Classes = { "dock-media-flyout-frame" },
            Child = new ScrollViewer { Content = items, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }
        };
        if (!DockFlyoutPlacement.Prepare(menu, frame, anchor, region, region.PopupHeader, DockFlyoutPlacement.OccurrencesWidth)) return;
        AutomationProperties.SetName(frame, title);
        menu.Content = frame;
        _postOccurrenceMenu = menu;
        menu.Opened += (_, _) => items.FocusFirst(WorkspaceFocusInput.Current);
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_postOccurrenceMenu, menu)) _postOccurrenceMenu = null;
            if (anchor.IsEffectivelyVisible && TopLevel.GetTopLevel(anchor) is { } root
                && root.FocusManager?.GetFocusedElement() is null or TopLevel)
                anchor.Focus(WorkspaceFocusInput.Current);
        };
        menu.ShowAt(anchor);
    }

    private void ShowPanelReplyMedia(GalleryEntry medium)
    {
        if (!CanRunPanel || _panelObscured || medium.Post is not { } post || !AllowsPanelPostThread(medium.Key.Thread)) return;
        bool Match(MediaLibraryEntry entry) => entry.Thread == medium.Key.Thread && entry.Directory == medium.Key.Directory
            && entry.AssetId == medium.Key.AssetId && entry.PostId == post.PostId && entry.Position == medium.Attachment?.Position;
        if (_grid.ItemsSource is IReadOnlyList<MediaLibraryTileRow> rows)
        {
            MediaLibraryTileRow? found = rows.FirstOrDefault(row => Match(row.Entry) || row.Tile.Occurrences.Any(Match));
            if (found != null)
            {
                _postTile = MediaLibraryTileKey.Of(found.Tile);
                _postOccurrence = found.Tile.Occurrences.FirstOrDefault(Match) ?? found.Entry;
                _grid.SelectedIndex = found.Index;
                _grid.ScrollIntoView(found.Index);
                if (ReferenceEquals(found, _panelRow)) RefreshPanelPost();
                FocusGridNow();
                return;
            }
        }

        // A filtered-out reply still has a locally verified stage source. Its row is never inserted into the grid.
        ArchivedThreadView? thread = _postDock?.Replies.ThreadFor(medium.Key.Thread);
        MediaLibraryEntry entry = new(medium.Key.Thread, thread?.Summary.Title ?? string.Empty,
            thread?.Summary.Revision ?? 0, thread?.Summary.FirstSeenAt ?? default, thread?.Summary.LastCapturedAt,
            post.PostId, null, post.PostedAt,
            medium.Attachment?.Position, medium.Attachment?.AttachmentRevisionKey, medium.Key.Directory, medium.Key.AssetId,
            medium.Asset.Sha256, medium.Asset.Length, medium.Asset.MediaIdentifier, medium.Asset.Variant,
            medium.Asset.OriginalFileName ?? medium.Asset.RequestedFileName, medium.Kind, MediaLibraryPresence.Present,
            medium.Unassigned, medium.Historical);
        _pendingPanelSelection = null;
        RequestPanel(ReplyStageRow(entry));
        if (_panel is { } panel) { panel.Frame.Focusable = true; panel.Frame.Focus(); }
    }

    private MediaLibraryTileRow ReplyStageRow(MediaLibraryEntry entry)
    {
        MediaLibraryUserData userData = _userData;
        return new(new(entry, [entry]), -1, medium => MediaLibraryEntryState.Of(medium, userData));
    }
}
