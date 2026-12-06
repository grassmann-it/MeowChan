using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan;

/// <summary>
/// BD-06: the Media library's bottom dock, under the page's body (tag list, grid and side panel keep their places). The grid is the main
/// area, so the dock shows what lies around the selected medium: the Post tab the post it came from (a small picture and the text), the
/// "From this thread" tab the thread's other media as a strip of small pictures. A closed dock (rail or zu) reads and decodes nothing; the
/// tab that is left lets go of its rows and bitmaps. The page remembers state, height and tab for the view.
/// </summary>
public sealed partial class MediaPage
{
    /// <summary>The dock under the page body. Its main area is the page's body row.</summary>
    internal BottomDockHost Dock { get; private set; } = null!;

    /// <summary>Raised on every change of the dock's state, height or tab the person made; the shell remembers the last one.</summary>
    internal event Action<BottomDockViewState>? DockStateChanged;

    private ListBox? _dockStrip;
    private TextBlock? _dockStripEmpty, _dockPostHeader, _dockPostText, _dockPostEmpty;
    private MediaDockThumb? _dockPostThumb;
    private object? _dockStripBound;
    private MediaLibraryEntry? _dockPostFor;
    private MediaLibraryTile? _dockPostTileFor;
    private MediaDockThreadIndex? _dockThreadIndex;
    private MediaLibrarySnapshot? _dockThreadIndexFor;
    private (ResourceId Thread, CompiledPostFilters Filters, bool MediaOnly)? _dockStripFilter;
    private MediaDockThreadMedia? _dockFilteredStrip;
    private CancellationTokenSource? _dockStripRequest;
    private bool _mediaDockVisible;

    internal Func<CompiledPostFilters?>? ReadDockPostFilters { get; set; }
    internal Func<bool>? DockMediaOnly { get; set; }
    internal Func<bool>? DockHidesMedia { get; set; }
    internal Func<(int Lines, int Characters, ReaderSpoilerMode Spoilers)>? DockExcerptSettings { get; set; }

    private CompiledPostFilters? CurrentDockFilters =>
        ReadDockPostFilters is { } read ? read() : CompiledPostFilters.Empty;
    private CancellationTokenSource? _dockPostRequest;
    private bool _applyingDockState;

    /// <summary>The page's own thumbnail decode, shared by the dock's pictures (tests replace it with the page's decoder seam).</summary>
    private Task<Avalonia.Media.Imaging.Bitmap?> DockThumbnailAsync(MediaLibraryTile tile, CancellationToken token) => LoadThumbnailAsync(tile, token);

    private void InitializeMediaDock(Control body)
    {
        BottomDockHost dock = Dock = new BottomDockHost
        {
            Name = "MediaBottomDock", MinPinWidth = MediaDockRules.MinPinWidth, HandleToggleShortcut = false, MainContent = body
        };
        dock.SetTabs(
        [
            new BottomDockTab(MediaDockRules.PostTab, BuildDockPost, titleKey: "bottomDock.tab.post",
                onActivated: _ => SyncMediaDock(), onDeactivated: UnbindMediaDock),
            new BottomDockTab(MediaDockRules.ThreadTab, BuildDockThread, titleKey: "bottomDock.tab.thread",
                onActivated: _ => SyncMediaDock(), onDeactivated: UnbindMediaDock)
        ]);
        dock.StateChanged += state =>
        {
            if (_applyingDockState) return;
            DockStateChanged?.Invoke(state);
            SyncMediaDock();
        };
        dock.ActiveTabChanged += _ => SyncMediaDock();
        dock.SizeChanged += (_, _) => SyncMediaDock();
        Content = dock;
        ThumbnailViewport.TrackWindow(dock, visible =>
        {
            _mediaDockVisible = visible;
            SyncMediaDock();
        });
    }

    /// <summary>
    /// The shell hands over the three limits and the remembered state of the Media view (rail unless the person chose otherwise). The
    /// limits can be set again after the settings were saved; the remembered height stays what the person chose.
    /// </summary>
    internal void ApplyDockPreferences(BottomDockLimits limits, BottomDockViewState? state = null)
    {
        Dock.Limits = limits;
        if (state is { } remembered)
        {
            _applyingDockState = true;
            try { Dock.ApplyState(remembered); }
            finally { _applyingDockState = false; }
        }
        SyncMediaDock();
    }

    /// <summary>
    /// The toggle command (⌘⇧B / Strg+Umschalt+B unless rebound), routed by the shell through the saved bindings: opens the dock and moves
    /// the focus into it; with the focus already inside it the dock folds to its rail and the focus returns. False when the dock is not
    /// there to toggle (an empty library, the focus mode, the page hidden).
    /// </summary>
    internal bool ToggleDockFromShortcut()
    {
        if (_lifetime.IsCancellationRequested || Dock == null || Dock.Suppressed || !Dock.IsEffectivelyVisible) return false;
        Dock.ToggleFocusOrCollapse();
        return true;
    }

    // ---- the tabs ------------------------------------------------------------------------------------------------------------

    private Control BuildDockPost()
    {
        MediaDockThumb thumb = _dockPostThumb = new MediaDockThumb(MediaDockRules.PostSlot, withName: false)
        {
            Name = "MediaDockPostThumb", Loader = DockThumbnailAsync, Allowed = AllowsThumbnail, Treatment = DockPreviewTreatment,
            ResolveTile = entry => SelectedRow is { } row && row.Entry == entry ? row.Tile : new(entry, [entry]),
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 12, 0)
        };
        TextBlock header = _dockPostHeader = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap }.CaptionText();
        TextBlock text = _dockPostText = new TextBlock { TextWrapping = TextWrapping.Wrap };
        ScrollViewer scroll = new()
        {
            Name = "MediaDockPostScroll", HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Focusable = true, Content = new StackPanel { Spacing = 4, Children = { header, text } }
        };
        AutomationProperties.SetName(scroll, Texts.T("bottomDock.media.postText"));
        Grid content = new() { Name = "MediaDockPostBody", Margin = new Thickness(8, 6), ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Avalonia.Controls.Grid.SetColumn(scroll, 1);
        content.Children.Add(thumb);
        content.Children.Add(scroll);
        TextBlock empty = _dockPostEmpty = new TextBlock { Margin = new Thickness(12, 8), IsVisible = false, TextWrapping = TextWrapping.Wrap }.CaptionText();
        return new Grid { Name = "MediaDockPostPane", Children = { content, empty } };
    }

    private Control BuildDockThread()
    {
        ListBox list = _dockStrip = new ListBox
        {
            Name = "MediaDockThread", SelectionMode = SelectionMode.Single, Focusable = true,
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel { Orientation = Orientation.Horizontal }),
            ItemTemplate = new FuncDataTemplate<MediaLibraryEntry>((_, _) => new MediaDockThumb(MediaDockRules.StripSlot, withName: true)
            {
                Loader = DockThumbnailAsync, Allowed = AllowsThumbnail, Treatment = DockPreviewTreatment
            }, supportsRecycling: true)
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(list, Texts.T("bottomDock.media.threadList"));
        list.DoubleTapped += (_, e) =>
        {
            if (list.SelectedItem is not MediaLibraryEntry entry) return;
            e.Handled = true;
            ShowDockMedium(entry);
        };
        list.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || list.SelectedItem is not MediaLibraryEntry entry) return;
            e.Handled = true;
            ShowDockMedium(entry);
        };
        TextBlock empty = _dockStripEmpty = new TextBlock { Margin = new Thickness(12, 8), IsVisible = false, TextWrapping = TextWrapping.Wrap }.CaptionText();
        return new Grid { Name = "MediaDockThreadBody", Children = { list, empty } };
    }

    // ---- what the dock shows -------------------------------------------------------------------------------------------------

    /// <summary>
    /// Brings the dock in line with the page: the tiles decide whether it exists, the selected medium decides what it shows, and the
    /// tabs bind only while the dock is open. The thread's media come from the index already in memory; the post is read from the archive
    /// only while the Post tab is open.
    /// </summary>
    private void SyncMediaDock()
    {
        if (Dock == null || _lifetime.IsCancellationRequested) return;
        if (_dockThreadIndexFor != null && !ReferenceEquals(_dockThreadIndexFor, _snapshot))
        {
            _dockThreadIndex = null;
            _dockThreadIndexFor = null;
            ClearDockStripFilter();
        }
        Dock.Suppressed = !MediaDockRules.ShowsDock(_tiles.Count > 0, _focusMode);
        bool read = _mediaDockVisible && Dock.HasPlan && MediaDockRules.MayRead(Dock.Plan.IsBodyOpen, Dock.Suppressed);
        BindMediaDock(read ? SelectedRow?.Entry : null, read);
    }

    private void UnbindMediaDock() => BindMediaDock(null, read: false);

    private void BindMediaDock(MediaLibraryEntry? entry, bool read)
    {
        string? active = Dock.ActiveTabId;
        BindDockPost(entry, read && active == MediaDockRules.PostTab);
        BindDockThread(entry, read && active == MediaDockRules.ThreadTab);
        // The strip already has its count when open. Avoid building the thread index from the Post tab.
        Dock.SetTabBadge(MediaDockRules.ThreadTab,
            read && active == MediaDockRules.ThreadTab && _dockStripBound is MediaDockThreadMedia media
                ? media.Count.ToString(Texts.Culture) : null);
    }

    internal void RefreshMediaDockPolicy()
    {
        if (Dock == null) return;
        UnbindMediaDock();
        SyncMediaDock();
    }

    private BooruPreviewTreatment DockPreviewTreatment(MediaLibraryTile tile) =>
        tile.Occurrences.Any(IsProviderThumbnail)
            ? _booruPreviewPolicy?.ForTile(tile) ?? BooruPreviewTreatment.Hide
            : BooruPreviewTreatment.Show;

    private MediaDockThreadMedia DockThreadMedia(ResourceId thread)
    {
        MediaLibrarySnapshot? snapshot = _snapshot;
        if (_dockThreadIndex == null || !ReferenceEquals(_dockThreadIndexFor, snapshot))
        {
            ClearDockStripFilter();
            _dockThreadIndex = new MediaDockThreadIndex(snapshot?.Entries ?? Array.Empty<MediaLibraryEntry>());
            _dockThreadIndexFor = snapshot;
        }
        return _dockThreadIndex.For(thread);
    }

    private void BindDockPost(MediaLibraryEntry? entry, bool wanted)
    {
        if (_dockPostThumb == null) return;
        if (!wanted)
        {
            CancelDockPost();
            _dockPostFor = null;
            _dockPostTileFor = null;
            _dockPostThumb.Show(null);
            _dockPostHeader!.Text = string.Empty;
            _dockPostText!.Text = string.Empty;
            _dockPostEmpty!.IsVisible = false;
            return;
        }
        MediaLibraryTile? tile = SelectedRow?.Tile;
        if (entry != null && Equals(_dockPostFor, entry) && ReferenceEquals(_dockPostTileFor, tile)) return;
        _dockPostFor = entry;
        _dockPostTileFor = tile;
        CancelDockPost();
        _dockPostThumb.Show(null);
        _dockPostHeader!.Text = string.Empty;
        _dockPostText!.Text = string.Empty;
        string? empty = MediaDockRules.PostEmptyKey(entry);
        _dockPostEmpty!.Text = empty == null ? string.Empty : Texts.T(empty);
        _dockPostEmpty.IsVisible = empty != null;
        if (empty != null || entry == null) return;
        if (CurrentDockFilters is not { } filters || tile == null
            || AllowsThumbnail(tile, waitForProfile: false) != true)
        {
            ShowDockPostUnavailable();
            return;
        }
        CancellationTokenSource request = _dockPostRequest = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        OpenActions.Start(() => ReadDockPostAsync(entry, filters, DockMediaOnly?.Invoke() == true, request), "media.dock.post.load");
    }

    private void CancelDockPost()
    {
        _dockPostRequest?.Cancel();
        _dockPostRequest = null;
    }

    private async Task ReadDockPostAsync(MediaLibraryEntry entry, CompiledPostFilters filters, bool mediaOnly,
        CancellationTokenSource request)
    {
        CancellationToken token = request.Token;
        try
        {
            var classified = await ReadDockThreadAsync(entry.Thread, filters, mediaOnly, token);
            int index = classified.View?.FindPostIndex(entry.PostId!) ?? -1;
            if (token.IsCancellationRequested || !ReferenceEquals(_dockPostRequest, request)) return;
            if (classified.View == null || !InspectorPostProjection.IsShown(classified.Verdicts, index)
                || CurrentDockFilters != filters || SelectedRow is not { } row || row.Entry != entry
                || AllowsThumbnail(row.Tile, waitForProfile: false) != true)
            {
                ShowDockPostUnavailable();
                return;
            }

            var excerpt = DockExcerptSettings?.Invoke()
                ?? (ReaderDisplayLimits.PreviewLinesDefault, ReaderDisplayLimits.PreviewCharacters(ReaderDisplayLimits.PreviewLinesDefault),
                    ReaderSpoilerMode.Hide);
            bool hideMedia = DockHidesMedia?.Invoke() == true;
            CapturedPost post = classified.View.Posts[index];
            if (hideMedia) post = post with { Attachments = null };
            (_dockPostHeader!.Text, _dockPostText!.Text) = ArchivePresentation.PostExcerpt(
                post, excerpt.Item1, excerpt.Item2, spoilers: excerpt.Item3);
            _dockPostEmpty!.IsVisible = false;
            if (!hideMedia) _dockPostThumb!.Show(entry);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_dockPostRequest, request)) _dockPostRequest = null;
            request.Dispose();
        }
    }

    private void ShowDockPostUnavailable()
    {
        _dockPostEmpty!.Text = Texts.T("bottomDock.media.postUnavailable");
        _dockPostEmpty.IsVisible = true;
    }

    private async Task<(ArchivedThreadView? View, ReaderPostVerdict[]? Verdicts)> ReadDockThreadAsync(
        ResourceId thread, CompiledPostFilters filters, bool mediaOnly, CancellationToken token)
    {
        try
        {
            await using ArchiveReader reader = await _openReader(token);
            ArchivedThreadView? view = await reader.ReadThreadAsync(thread, token);
            ReaderPostVerdict[]? verdicts = view != null
                ? await Task.Run(() => InspectorPostProjection.Classify(view, filters, token, mediaOnly), token) : null;
            return (view, verdicts);
        }
        catch (Exception error) when (error is System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException
            or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            return default;
        }
    }

    private void BindDockThread(MediaLibraryEntry? entry, bool wanted)
    {
        if (_dockStrip is not { } list) return;
        MediaDockThreadMedia? media = null;
        if (wanted && MediaDockRules.HasThread(entry) && DockHidesMedia?.Invoke() != true && CurrentDockFilters is { } filters)
        {
            MediaDockThreadMedia all = DockThreadMedia(entry!.Thread);
            bool mediaOnly = DockMediaOnly?.Invoke() == true;
            if (mediaOnly || filters.AppliesTo(entry.Thread))
            {
                var stamp = (entry.Thread, filters, mediaOnly);
                if (_dockStripFilter != stamp)
                {
                    ClearDockStripFilter();
                    _dockStripFilter = stamp;
                    var request = _dockStripRequest = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
                    OpenActions.Start(() => ReadDockStripAsync(all, filters, mediaOnly, request), "media.dock.strip.load");
                }
                media = _dockFilteredStrip;
            }
            else
            {
                ClearDockStripFilter();
                media = all;
            }
        }
        else ClearDockStripFilter();
        if (!ReferenceEquals(_dockStripBound, media))
        {
            _dockStripBound = media;
            list.ItemsSource = null;
            list.ItemsSource = media;
        }
        if (media != null)
        {
            int at = media.IndexOfMedium(entry);
            if (at >= 0 && list.SelectedIndex != at)
            {
                list.SelectedIndex = at;
                list.ScrollIntoView(at);
            }
        }
        string? empty = wanted ? MediaDockRules.ThreadEmptyKey(entry) : null;
        if (empty == null && wanted && media is { Count: 0 }) empty = "bottomDock.media.noThread";
        _dockStripEmpty!.IsVisible = empty != null;
        _dockStripEmpty.Text = empty == null ? string.Empty : Texts.T(empty);
    }

    private void ClearDockStripFilter()
    {
        _dockStripRequest?.Cancel();
        _dockStripRequest = null;
        _dockStripFilter = null;
        _dockFilteredStrip = null;
    }

    private async Task ReadDockStripAsync(MediaDockThreadMedia all, CompiledPostFilters filters, bool mediaOnly,
        CancellationTokenSource request)
    {
        CancellationToken token = request.Token;
        try
        {
            var classified = await ReadDockThreadAsync(all.Thread, filters, mediaOnly, token);
            MediaLibraryEntry[] visible = await Task.Run(() => all.Where(entry => classified.View is { } view
                && entry.PostId is { } id && InspectorPostProjection.IsShown(classified.Verdicts, view.FindPostIndex(id))).ToArray(), token);
            if (token.IsCancellationRequested || !ReferenceEquals(_dockStripRequest, request)) return;
            _dockFilteredStrip = new(all.Thread, visible);
            SyncMediaDock();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_dockStripRequest, request)) _dockStripRequest = null;
            request.Dispose();
        }
    }

    /// <summary>
    /// Enter or a double-click on a medium of the strip: the grid selects it when it shows it; otherwise the page narrows to the thread
    /// (the thread filter of the tiles), which shows it.
    /// </summary>
    private void ShowDockMedium(MediaLibraryEntry entry)
    {
        if (_lifetime.IsCancellationRequested || _dockStripBound is not MediaDockThreadMedia media
            || media.IndexOfMedium(entry) < 0 || AllowsThumbnail(new(entry, [entry]), waitForProfile: false) != true) return;
        int index = _tiles.ToList().FindIndex(tile => tile.Occurrences.Contains(entry));
        if (index < 0) { FilterToThread(entry); return; }
        _grid.Selection.Clear();
        _grid.Selection.Select(index);
        _grid.ScrollIntoView(index);
        FocusGrid();
    }
}
