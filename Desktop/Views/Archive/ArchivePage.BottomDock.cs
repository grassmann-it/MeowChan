using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan;

/// <summary>
/// BD-05: the Archive reader's bottom dock, under the posts area (the thread header, the toolbar and the media sidebar keep their
/// places). The dock shows the counterpart of what the main area shows: the Posts tab in front gives the dock the thread's media (a
/// strip of small pictures), the Saved media tab in front gives it the thread's posts. The Replies tab follows the selected post.
/// The dock uses the reader's current projection and releases its rows and decodes when closed. Each view
/// remembers the dock's state, height and tab (the shell writes them with the window preferences).
/// </summary>
public partial class ArchivePage
{
    /// <summary>The dock under the reader's content. Its main area is the reader's content (the Posts / Saved media / References tabs).</summary>
    internal BottomDockHost Dock { get; private set; } = null!;

    /// <summary>Raised on every change of the dock's state, height or tab the person made; the shell remembers the last one.</summary>
    internal event Action<BottomDockViewState>? DockStateChanged;

    private ListBox? _dockMediaList, _dockPostList;
    private DockReplyList? _dockRepliesList;
    private (ReaderPostProjection Projection, string Target)? _dockRepliesBound;
    private CancellationTokenSource? _dockRepliesRequest;
    private TextBlock? _dockMediaEmpty, _dockPostEmpty;
    private IReadOnlyList<ArchiveAssetRow>? _dockMediaBound;
    private (ReaderPostProjection Projection, IReadOnlyList<ArchiveAssetRow> Rows)? _dockMediaFilter;
    private IReadOnlyList<ArchiveAssetRow>? _dockFilteredMedia;
    private CancellationTokenSource? _dockMediaRequest;
    private LocalBooruPreviewPolicy? _archiveDockBooruPolicy;
    private ReaderPostProjection? _dockPostProjection;
    private bool _applyingDockState;
    private bool _archiveDockVisible;
    internal Func<bool>? DockPostFiltersReady { get; set; }

    internal void SetArchiveDockBooruPolicy(LocalBooruPreviewPolicy policy)
    {
        _archiveDockBooruPolicy = policy;
        SyncArchiveDock();
    }

    internal void RefreshArchiveDockPresentation()
    {
        if (Dock == null) return;
        UnbindDockLists();
        SyncArchiveDock();
    }

    private BooruPreviewTreatment ArchiveDockTreatment()
    {
        if (DockPostFiltersReady?.Invoke() == false || _thread?.Summary.Id is not { } thread) return BooruPreviewTreatment.Hide;
        if (!BooruMediaIdentity.IsProviderNamespace(thread)) return BooruPreviewTreatment.Show;
        return BooruMediaIdentity.TryGetPostKey(thread, out BooruPostKey post)
            ? _archiveDockBooruPolicy?.For(post) ?? BooruPreviewTreatment.Hide
            : BooruPreviewTreatment.Hide;
    }

    private void InitializeArchiveDock()
    {
        Border content = ArchiveReaderContent;
        Control reader = content.Child ?? throw new InvalidOperationException("The reader content has no child to put the dock around.");
        content.Child = null;
        BottomDockHost dock = Dock = new BottomDockHost
        {
            Name = "ArchiveBottomDock", MinPinWidth = ArchiveDockRules.MinPinWidth, HandleToggleShortcut = false, MainContent = reader
        };
        content.Child = dock;
        // Counterpart rule: only one of the two tabs shows at a time (SyncArchiveDock); the Posts tab starts hidden because Posts is in front.
        dock.SetTabs(
        [
            new BottomDockTab(ArchiveDockRules.PostsTab, BuildDockPosts, titleKey: "bottomDock.tab.posts", isVisible: false,
                onActivated: _ => SyncArchiveDock(), onDeactivated: () => UnbindDockLists()),
            new BottomDockTab(ArchiveDockRules.MediaTab, BuildDockMedia, titleKey: "bottomDock.tab.media",
                onActivated: _ => SyncArchiveDock(), onDeactivated: UnbindDockLists),
            new BottomDockTab(ArchiveDockRules.RepliesTab, BuildArchiveDockReplies, titleKey: "bottomDock.tab.replies",
                onActivated: _ => SyncArchiveDock(), onDeactivated: UnbindDockLists)
        ]);
        dock.StateChanged += state =>
        {
            if (_applyingDockState) return;
            DockStateChanged?.Invoke(state);
            SyncArchiveDock();
        };
        dock.ActiveTabChanged += _ => SyncArchiveDock();
        dock.SizeChanged += (_, _) => SyncArchiveDock();
        ThumbnailViewport.TrackWindow(dock, visible =>
        {
            _archiveDockVisible = visible;
            SyncArchiveDock();
        });
        VisibleThreadProjectionChanged += (_, _) => SyncArchiveDock();
        _readerView.Changed += (_, _) => RefreshArchiveDockPresentation();
        ArchivePosts.SelectionChanged += (_, _) => SyncArchiveDock();
        ArchiveContentTabs.SelectionChanged += (_, e) =>
        {
            if (ReferenceEquals(e.Source, ArchiveContentTabs)) SyncArchiveDock();
        };
        SyncArchiveDock();
    }

    /// <summary>
    /// The shell hands over the three limits and the remembered state of the Archive view (rail unless the person chose otherwise).
    /// The limits can be set again after the settings were saved; the remembered height stays what the person chose.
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
        SyncArchiveDock();
    }

    /// <summary>
    /// The toggle command (⌘⇧B / Strg+Umschalt+B unless rebound), routed by the shell through the saved bindings: opens the dock and
    /// moves the focus into it; with the focus already inside it the dock folds to its rail and the focus returns. False when the dock
    /// is not there to toggle (no thread open, the large reader, the page hidden).
    /// </summary>
    internal bool ToggleDockFromShortcut()
    {
        if (_ended || Dock == null || Dock.Suppressed || !Dock.IsEffectivelyVisible) return false;
        Dock.ToggleFocusOrCollapse();
        return true;
    }

    // ---- the tabs ------------------------------------------------------------------------------------------------------------

    private Control BuildDockMedia()
    {
        ListBox list = _dockMediaList = new ListBox
        {
            Name = "ArchiveDockMedia", SelectionMode = SelectionMode.Single, Focusable = true,
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel { Orientation = Orientation.Horizontal }),
            ItemTemplate = new FuncDataTemplate<ArchiveAssetRow>((_, _) => new ArchiveDockMediaThumb { Gate = ListThumbnailGate, Allowed = DockAllowsArchiveThumbnail }, supportsRecycling: true)
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(list, Texts.T("bottomDock.archive.mediaList"));
        list.DoubleTapped += OnDockMediaOpen;
        list.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || list.SelectedItem is not ArchiveAssetRow row) return;
            e.Handled = true;
            OpenDockMedium(row, list);
        };
        TextBlock empty = _dockMediaEmpty = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(WorkspaceMetrics.Space16, WorkspaceMetrics.Space8),
            IsVisible = false,
            TextWrapping = TextWrapping.Wrap
        }.CaptionText();
        empty.Text = Texts.T("bottomDock.archive.noMedia");
        return new Grid { Name = "ArchiveDockMediaBody", Children = { list, empty } };
    }

    private Control BuildDockPosts()
    {
        ListBox list = _dockPostList = new ListBox
        {
            Name = "ArchiveDockPosts", SelectionMode = SelectionMode.Single, Focusable = true,
            ItemTemplate = new FuncDataTemplate<ArchiveDockPostLine>((_, _) => BuildDockPostLine(), supportsRecycling: true)
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(list, Texts.T("bottomDock.archive.postList"));
        list.DoubleTapped += (_, e) =>
        {
            if (list.SelectedItem is not ArchiveDockPostLine line || !CurrentDockPost(line)) return;
            e.Handled = true;
            ShowPost(line.PostId, null, reveal: false);
        };
        list.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || list.SelectedItem is not ArchiveDockPostLine line
                || !CurrentDockPost(line)) return;
            e.Handled = true;
            ShowPost(line.PostId, null, reveal: false);
        };
        TextBlock empty = _dockPostEmpty = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(WorkspaceMetrics.Space16, WorkspaceMetrics.Space8),
            IsVisible = false,
            TextWrapping = TextWrapping.Wrap
        }.CaptionText();
        empty.Text = Texts.T("bottomDock.archive.noPosts");
        return new Grid { Name = "ArchiveDockPostsBody", Children = { list, empty } };
    }

    private bool CurrentDockPost(ArchiveDockPostLine post) =>
        _archiveDockVisible && _dockPostProjection is { } projection && ReferenceEquals(projection, VisibleThreadProjection)
        && projection.PositionOf(post.PostId) == post.Position && ArchiveDockTreatment() != BooruPreviewTreatment.Hide;

    internal static Control BuildDockPostLine()
    {
        TextBlock header = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap }.CaptionText();
        header.Classes.Add("tnum");
        TextBlock body = new() { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        StackPanel row = new() { Spacing = 2, Margin = new Thickness(WorkspaceMetrics.Space4, 2), Children = { header, body } };
        row.DataContextChanged += (_, _) =>
        {
            ArchiveDockPostLine? line = row.DataContext as ArchiveDockPostLine;
            header.Text = line?.Header;
            body.Text = line?.Body;
            body.IsVisible = line?.Body.Length > 0;
            AutomationProperties.SetName(row, line?.Description);
            ToolTip.SetTip(row, line?.Description);
        };
        body.IsVisible = false;
        return row;
    }

    // ---- what the dock shows -------------------------------------------------------------------------------------------------

    /// <summary>
    /// Brings the dock in line with the page: the thread decides whether it exists, the reader's front tab decides which tab it offers
    /// (the counterpart), and the lists bind only while the dock is open. In memory only: no query, no disk read.
    /// </summary>
    private void SyncArchiveDock()
    {
        if (_ended || Dock == null) return;
        Dock.Suppressed = !ArchiveDockRules.ShowsDock(_thread != null, _largeReader);
        bool posts = ArchiveDockRules.CounterpartTab(ArchiveContentTabs.SelectedIndex) == ArchiveDockRules.PostsTab;
        // The tab that appears first, so the dock never has an instant without a visible tab.
        Dock.SetTabVisible(posts ? ArchiveDockRules.PostsTab : ArchiveDockRules.MediaTab, true);
        Dock.SetTabVisible(posts ? ArchiveDockRules.MediaTab : ArchiveDockRules.PostsTab, false);
        int postCount = ArchiveDockTreatment() == BooruPreviewTreatment.Hide ? 0 : VisibleThreadProjection?.Count ?? 0;
        Dock.SetTabBadge(ArchiveDockRules.PostsTab, postCount > 0 ? postCount.ToString(Texts.Culture) : null);
        bool read = _archiveDockVisible && Dock.HasPlan && ArchiveDockRules.MayRead(Dock.Plan.IsBodyOpen, Dock.Suppressed);
        BindDockLists(read);
        BindArchiveDockReplies(read && Dock.ActiveTabId == ArchiveDockRules.RepliesTab);
        int media = _dockMediaBound?.Count ?? 0;
        Dock.SetTabBadge(ArchiveDockRules.MediaTab, media > 0 ? media.ToString(Texts.Culture) : null);
    }

    private void BindDockLists(bool read)
    {
        string? active = Dock.ActiveTabId;
        if (_dockMediaList is { } mediaList)
        {
            IReadOnlyList<ArchiveAssetRow>? want = null;
            bool wanted = read && active == ArchiveDockRules.MediaTab;
            if (wanted && DockAllowsArchiveThumbnail() && VisibleThreadProjection is { } projection)
                want = FilterDockMedia(projection);
            else ClearDockMediaFilter();
            if (!ReferenceEquals(_dockMediaBound, want))
            {
                _dockMediaBound = want;
                mediaList.ItemsSource = null;
                mediaList.ItemsSource = want;
            }
            if (_dockMediaEmpty is { } empty) empty.IsVisible = wanted && (want?.Count ?? 0) == 0;
        }
        if (_dockPostList is { } postList)
        {
            ReaderPostProjection? want = read && active == ArchiveDockRules.PostsTab && ArchiveDockTreatment() != BooruPreviewTreatment.Hide
                ? VisibleThreadProjection : null;
            if (!ReferenceEquals(_dockPostProjection, want))
            {
                _dockPostProjection = want;
                postList.ItemsSource = null;
                if (want != null) postList.ItemsSource = new ArchiveDockPostLines(want, ReplyCardMaxLines, ReplyCardMaxCharacters, ReaderSpoilerModePreference, _readerView.HideMedia);
            }
            if (_dockPostEmpty is { } empty) empty.IsVisible = read && active == ArchiveDockRules.PostsTab && (want?.Count ?? 0) == 0;
        }
    }

    private bool DockAllowsArchiveThumbnail() => _archiveDockVisible && !_readerView.HideMedia
        && ArchiveDockTreatment() == BooruPreviewTreatment.Show && VisibleThreadProjection != null;

    private IReadOnlyList<ArchiveAssetRow>? FilterDockMedia(ReaderPostProjection projection)
    {
        if (_shownMediaThread != projection.Thread.Summary.Id) return null;
        if (projection.HiddenCount == 0 && projection.StubCount == 0)
        {
            ClearDockMediaFilter();
            return _shownMedia;
        }

        var stamp = (projection, _shownMedia);
        if (_dockMediaFilter == stamp) return _dockFilteredMedia;
        ClearDockMediaFilter();
        _dockMediaFilter = stamp;
        var manifests = _assets.Select(row => row.Manifest).DistinctBy(manifest => manifest.Directory).ToArray();
        var request = _dockMediaRequest = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        OpenActions.Start(() => FilterDockMediaAsync(projection, _shownMedia, manifests, request), "archive.dock.media.filter");
        return null;
    }

    private async Task FilterDockMediaAsync(ReaderPostProjection projection, IReadOnlyList<ArchiveAssetRow> rows,
        MeowChan.Storage.MediaAssetSnapshot[] manifests, CancellationTokenSource request)
    {
        CancellationToken token = request.Token;
        try
        {
            ArchiveAssetRow[] allowed = await Task.Run(() =>
            {
                GalleryThreadResult gallery = GallerySelection.BuildCancellable(projection.Thread, manifests,
                    allSavedVersions: true, includeOtherMedia: true, token);
                HashSet<GalleryAssetKey> visible = gallery.Entries.GroupBy(entry => entry.Key)
                    .Where(group => group.All(entry => entry.Post is { } post && !projection.IsConcealed(post.PostId)))
                    .Select(group => group.Key).ToHashSet();
                return rows.Where(row => visible.Contains(new GalleryAssetKey(projection.Thread.Summary.Id,
                    row.Manifest.Directory, row.Asset.AssetId))).ToArray();
            }, token);
            if (token.IsCancellationRequested || !ReferenceEquals(_dockMediaRequest, request)) return;
            _dockFilteredMedia = allowed;
            SyncArchiveDock();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            Serilog.Log.Debug("Could not classify Archive dock media ({FailureType}).", error.GetType().Name);
        }
        finally
        {
            if (ReferenceEquals(_dockMediaRequest, request)) _dockMediaRequest = null;
            request.Dispose();
        }
    }

    private void ClearDockMediaFilter()
    {
        _dockMediaRequest?.Cancel();
        _dockMediaRequest = null;
        _dockMediaFilter = null;
        _dockFilteredMedia = null;
    }

    // A tab that is left (or a dock that closes) lets go of its rows: the strip's tiles give their bitmaps back and cancel their decodes.
    private void UnbindDockLists()
    {
        BindDockLists(read: false);
        BindArchiveDockReplies(false);
    }

    private DockReplyList BuildArchiveDockReplies() => _dockRepliesList = new("ArchiveDockReplies", (id, _) =>
    {
        if (ReferenceEquals(_dockRepliesBound?.Projection, VisibleThreadProjection)
            && ArchiveDockTreatment() != BooruPreviewTreatment.Hide && VisibleThreadProjection?.IsConcealed(id) == false)
            ShowPost(id, null, reveal: false);
    });

    private void BindArchiveDockReplies(bool wanted)
    {
        if (_dockRepliesList == null) return;
        ReaderPostProjection? projection = wanted && ArchiveDockTreatment() != BooruPreviewTreatment.Hide ? VisibleThreadProjection : null;
        string? target = projection == null ? null : (ArchivePosts.SelectedItem as ArchivePostRow)?.Id
            ?? ArchivePresentation.OpeningPostId(projection.Thread);
        if (projection != null && target != null && _dockRepliesBound == (projection, target)) return;
        _dockRepliesRequest?.Cancel();
        _dockRepliesRequest = null;
        _dockRepliesBound = null;
        if (projection == null || target == null || projection.IsConcealed(target))
        {
            _dockRepliesList.Show(null, null);
            return;
        }

        _dockRepliesBound = (projection, target);
        _dockRepliesList.Show(target, null);
        var request = _dockRepliesRequest = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        OpenActions.Start(() => LoadArchiveDockRepliesAsync(projection, target, request), "archive.dock.replies.load");
    }

    private async Task LoadArchiveDockRepliesAsync(ReaderPostProjection projection, string target, CancellationTokenSource request)
    {
        CancellationToken token = request.Token;
        try
        {
            ReaderQuoteGraph? cached = _quoteGraph;
            var (graph, replies) = await Task.Run(() =>
            {
                ArchivedThreadView thread = projection.Thread;
                ReaderQuoteGraph graph = cached?.Matches(thread) == true ? cached : ReaderQuoteGraph.Build(thread, token);
                int targetIndex = thread.FindPostIndex(target);
                List<InspectorReplyRef> refs = new();
                if (targetIndex >= 0)
                    foreach (int index in graph.RepliesTo(targetIndex))
                    {
                        token.ThrowIfCancellationRequested();
                        string id = thread.Posts[index].PostId;
                        if (!projection.IsConcealed(id)) refs.Add(new(id, ">>" + id));
                    }
                return (graph, new InspectorReplyList(refs, 0));
            }, token);
            if (token.IsCancellationRequested || !ReferenceEquals(_dockRepliesRequest, request)
                || !ReferenceEquals(VisibleThreadProjection, projection) || ArchiveDockTreatment() == BooruPreviewTreatment.Hide) return;
            _quoteGraph = graph;
            _dockRepliesList?.Show(target, replies);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            Serilog.Log.Debug("Could not read Archive dock replies ({FailureType}).", error.GetType().Name);
        }
        finally
        {
            if (ReferenceEquals(_dockRepliesRequest, request)) _dockRepliesRequest = null;
            request.Dispose();
        }
    }

    private void OnDockMediaOpen(object? sender, TappedEventArgs e)
    {
        if (sender is not ListBox list || list.SelectedItem is not ArchiveAssetRow row) return;
        e.Handled = true;
        OpenDockMedium(row, list);
    }

    private void OpenDockMedium(ArchiveAssetRow row, Control origin) => OpenActions.Start(() => OpenDockMediumAsync(row, origin), "archive.dock.media.open");

    private async System.Threading.Tasks.Task OpenDockMediumAsync(ArchiveAssetRow row, Control origin)
    {
        if (!_available || _ended || _lifetime.IsCancellationRequested || _busy || IsReaderDialogOpen) return;
        if (!DockAllowsArchiveThumbnail() || _dockMediaBound is not { } allowed || !allowed.Contains(row)) return;
        await OpenActions.RunAsync(() => OpenAssetGalleryAsync(row, origin, allowed,
            () => DockAllowsArchiveThumbnail() && ReferenceEquals(_dockMediaBound, allowed)), "archive.dock.media.open");
    }
}
