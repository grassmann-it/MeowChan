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
    private MediaPostDock? _postDock;
    private MediaPostReader? _postReader;
    private bool _panelPostExpanded;
    private MediaLibraryEntry? _postOccurrence;
    private MediaLibraryEntry[] _postOccurrences = [];
    private MediaLibraryTileKey? _postTile;
    private (ArchivePostId Id, long Revision)? _postTarget;
    private CancellationTokenSource? _postCountRead;
    private int? _postCount;
    private Button? _stagePrevious, _stageNext, _stageOccurrences;
    private TextBlock? _stagePosition;
    private Flyout? _postOccurrenceMenu;

    internal MediaPostDock? PostDock => _postDock;
    internal Func<MediaPostReadingOptions?>? ReadPostOptions { get; set; }
    internal Action<MediaPostCapture, Control>? ReadPanelPost { get; set; }
    internal void RestorePanelPost(bool expanded)
    {
        _panelPostExpanded = expanded;
        _postDock?.SetExpanded(expanded);
        RefreshPanelPost();
    }

    private MediaPostDock CreatePanelPostDock(Control stage, Button tags, Button favorite, Button enlarge)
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
                dock.Read.IsEnabled = true;
                if (dock.Disclosure.IsFocused) dock.Replies.FocusPost();
            }
        };
        MediaPostDock post = _postDock = new(stage, replies) { ToggleRequested = TogglePanelPost };
        post.Read.Click += (_, _) =>
        {
            if (replies.Opening is { } opening) ReadPanelPost?.Invoke(opening, _grid);
        };
        post.Occurrences.Click += (_, _) => ShowPostOccurrences(post.Occurrences);
        post.SetExpanded(_panelPostExpanded);
        _stagePrevious = StageButton("MediaStagePrevious", "chevron-left", () => StepMediaStage(-1));
        _stageNext = StageButton("MediaStageNext", "chevron-right", () => StepMediaStage(1));
        _stageOccurrences = StageButton("MediaStageOccurrences", "copy", () => ShowPostOccurrences(_stageOccurrences!));
        _stagePosition = new TextBlock
        {
            Name = "MediaStagePosition", Width = DockStageMetrics.PositionWidth, MaxLines = 1, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
            Classes = { "media-post-small", "tnum" },
            TextAlignment = Avalonia.Media.TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetAutomationId(_stagePosition, "MediaStagePosition");
        MediaPostDock.Add(post.StageBar, _stagePrevious, 0);
        MediaPostDock.Add(post.StageBar, _stagePosition, 1);
        MediaPostDock.Add(post.StageBar, _stageNext, 2);
        MediaPostDock.Add(post.StageBar, tags, 4);
        MediaPostDock.Add(post.StageBar, favorite, 5);
        MediaPostDock.Add(post.StageBar, post.Toggle, 6);
        MediaPostDock.Add(post.StageBar, _stageOccurrences, 7);
        MediaPostDock.Add(post.StageBar, enlarge, 9);
        foreach (Button button in new[] { tags, favorite, enlarge })
        {
            DockStageMetrics.SizeAction(button);
            button.Classes.Remove("media-header-action");
            button.Classes.Add("ghost");
            button.Classes.Add("dock-stage-button");
        }
        post.StageBar.SizeChanged += (_, e) =>
        {
            double width = e.NewSize.Width;
            _stageOccurrences.IsVisible = width + 2 * WorkspaceMetrics.Space4 >= DockStageMetrics.OccurrenceOverflowWidth;
            double remaining = width - 6 * WorkspaceMetrics.InputHeight - WorkspaceMetrics.Space12;
            _stagePosition.Width = Math.Clamp(remaining, 0, DockStageMetrics.PositionWidth);
        };
        LocalizePanelPost();
        return post;
    }

    private static Button StageButton(string name, string icon, Action click)
    {
        Button button = new() { Name = name, Classes = { "ghost", "icon-only", WorkspaceIcons.SquareClass },
            Width = WorkspaceMetrics.InputHeight, Height = WorkspaceMetrics.InputHeight, MinWidth = 0, Padding = default, Content = CommandBindings.NamedIcon(icon),
            VerticalAlignment = VerticalAlignment.Center };
        button.Click += (_, _) => click();
        return button;
    }

    private bool AllowsPanelPostThread(ResourceId thread) =>
        new MediaContentBoundary(_contentProfile?.Filter, ReadBooruCatalog).Allows(thread);

    private MediaPostReadingOptions? PanelPostOptions() =>
        ReadPostOptions == null ? new(CompiledPostFilters.Empty, default, ReaderSpoilerMode.Hide) : ReadPostOptions();

    internal void InvalidatePanelPostRules()
    {
        ClearPanelPostReads();
        RefreshPanelPost();
    }

    private void LocalizePanelPost()
    {
        if (_postDock == null) return;
        _postDock.Localize();
        Localize(_stagePrevious, "gallery.previous");
        Localize(_stageNext, "gallery.next");
        if (_stageOccurrences is { } occurrences)
        {
            string label = Texts.T("media.occurrences");
            ToolTip.SetTip(occurrences, label);
            AutomationProperties.SetName(occurrences, label);
        }
        static void Localize(Button? button, string id)
        {
            if (button == null) return;
            ToolTip.SetTip(button, CommandCatalog.Label(id));
            AutomationProperties.SetName(button, CommandCatalog.Label(id));
        }
    }

    private void StepMediaStage(int delta)
    {
        if (_tiles.Count == 0) return;
        int index = Math.Clamp(_grid.SelectedIndex + delta, 0, _tiles.Count - 1);
        if (_grid.SelectedIndex != index) _grid.SelectedIndex = index;
        else if (_panelWanted?.Index == -1) RequestPanel(SelectedRow);
        _grid.ScrollIntoView(index);
    }

    private void RefreshPanelPost()
    {
        if (_postDock is not { } dock) return;
        MediaLibraryTileRow? row = CanRunPanel && !_panelObscured ? _panelRow : null;
        dock.StageBar.IsVisible = row != null;
        if (row != null)
        {
            GalleryTagPanelPosition position = PanelPositionOf(row);
            _stagePosition!.Text = row.Index >= 0 ? MediaPositionText.Short(position) : string.Empty;
            _stagePrevious!.IsEnabled = _grid.SelectedIndex > 0;
            _stageNext!.IsEnabled = _grid.SelectedIndex < _tiles.Count - 1;
            string? label = row.Index >= 0 ? MediaPositionText.Long(position) : null;
            ToolTip.SetTip(_stagePosition, label);
            AutomationProperties.SetName(_stagePosition, label);
        }
        MediaLibraryTileKey? tile = row == null ? null : MediaLibraryTileKey.Of(row.Tile);
        if (_postTile != tile) _postOccurrence = null;
        _postTile = tile;
        MediaContentBoundary boundary = new(_contentProfile?.Filter, ReadBooruCatalog);
        _postOccurrences = row?.Tile.Occurrences.Where(boundary.Allows).ToArray() ?? [];
        if (_postOccurrence is { } previous)
            _postOccurrence = _postOccurrences.FirstOrDefault(entry => SamePanelTagTarget(entry, previous));
        MediaLibraryEntry? current = _postOccurrence ?? _postOccurrences.FirstOrDefault(entry => entry == row?.Entry);
        _stageOccurrences!.IsEnabled = row?.Tile.IsGroup == true;
        (ArchivePostId Id, long Revision)? target = current is { PostId: { } id, IsCatalogMedium: false }
            ? (new ArchivePostId(current.Thread, id), current.ThreadRevision) : null;
        if (_postTarget != target)
        {
            ClearPanelPostReads();
            _postTarget = target;
        }
        string age = current == null ? string.Empty : ReaderDateText.Posted(current.PostedAt, ReaderDateStyle.RelativeToNow, null, DateTimeOffset.UtcNow);
        dock.Describe(target?.Id.PostId, current == null ? string.Empty : "/" + current.Thread.Board + "/",
            current?.ThreadTitle ?? string.Empty, age, row?.Tile.Occurrences.Count ?? 0);
        dock.Read.IsEnabled = dock.Replies.Opening != null;
        dock.Occurrences.IsEnabled = row?.Tile.IsGroup == true;
        UpdatePanelPostRead();
    }

    internal bool CanTogglePanelPost => _postTarget != null && _postDock?.HasPost == true && CanRunPanel && !_panelObscured;

    internal void TogglePanelPost()
    {
        if (_postDock is not { } dock || !CanTogglePanelPost) return;
        _panelPostExpanded = !dock.IsExpanded;
        dock.SetExpanded(_panelPostExpanded);
        bool expanded = _panelPostExpanded;
        SavePanelSetting?.Invoke(config => config.MediaSidebarPostExpanded = expanded);
        UpdatePanelPostRead();
        dock.Disclosure.Focus(NavigationMethod.Tab);
        if (dock.IsExpanded && dock.Replies.Opening != null) dock.Replies.FocusPost();
    }

    internal bool TryRoutePanelPostKey(KeyEventArgs e, bool escapeOnly = false)
    {
        if (e.Handled || ShortcutService.IsCapturing || !_panelShown || _panelObscured || _postDock is not { } dock
            || CommandRouter.IsNativeInput(e.Source, e.Key) || e.Source is not Visual source
            || !source.GetSelfAndVisualAncestors().Contains(this)) return false;
        if (!escapeOnly && CanTogglePanelPost && ShortcutService.Current.Matches(e, "media.post.toggle", "media"))
        {
            e.Handled = true;
            TogglePanelPost();
            return true;
        }
        if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return false;
        if (dock.IsExpanded && dock.Replies.FoldReply()) { e.Handled = true; return true; }
        if (dock.IsExpanded) { e.Handled = true; TogglePanelPost(); return true; }
        if (!dock.IsPostFocused && _panel?.IsKeyboardFocusWithin != true) return false;
        e.Handled = true;
        FocusGridNow();
        return true;
    }

    private void ClearPanelPostReads()
    {
        CancelPostCount();
        _postTarget = null;
        _postCount = null;
        _postDock?.SetSummary(null);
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

    private void UpdatePanelPostRead()
    {
        if (_postDock is not { } dock || _postTarget is not { } post || !CanRunPanel || _panelObscured) return;
        if (dock.IsExpanded)
        {
            CancelPostCount();
            dock.Replies.Select(post.Id);
            dock.Read.IsEnabled = dock.Replies.Opening != null;
            return;
        }
        dock.Replies.Clear();
        if (_postCount != null || _postCountRead != null || PanelPostOptions() is not { } options) return;
        var request = _postCountRead = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        OpenActions.Start(() => ReadPostCountAsync(post, options, request), "media.post.summary");
    }

    private async Task ReadPostCountAsync((ArchivePostId Id, long Revision) post, MediaPostReadingOptions options, CancellationTokenSource request)
    {
        CancellationToken token = request.Token;
        try
        {
            await Task.Delay(MediaPostRepliesView.FollowDelayMs, token);
            var (count, excerpt) = await _postReader!.SummaryAsync(post.Id, options, token);
            if (token.IsCancellationRequested || PanelPostOptions() != options || _postTarget != post || _postDock is not { IsExpanded: false } dock) return;
            _postCount = count;
            dock.SetSummary(count, excerpt);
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
                : occurrence.Name ?? occurrence.ThreadTitle)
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
        RequestPanel(new(new(entry, [entry]), -1));
        if (_panel is { } panel) { panel.Frame.Focusable = true; panel.Frame.Focus(); }
    }
}
