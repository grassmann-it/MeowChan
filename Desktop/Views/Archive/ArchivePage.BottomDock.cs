using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;

namespace MeowChan;

/// <summary>
/// BD-05: the Archive reader's bottom dock, under the posts area (the thread header, the toolbar and the media sidebar keep their
/// places). The dock shows the counterpart of what the main area shows: the Posts tab in front gives the dock the thread's media (a
/// strip of small pictures), the Saved media tab in front gives it the thread's posts (one text line each). Both read what the page
/// already holds in memory; a closed dock (rail or zu) binds nothing, so it builds no list and decodes no thumbnail. Each view
/// remembers the dock's state, height and tab (the shell writes them with the window preferences).
/// </summary>
public partial class ArchivePage
{
    /// <summary>The dock under the reader's content. Its main area is the reader's content (the Posts / Saved media / References tabs).</summary>
    internal BottomDockHost Dock { get; private set; } = null!;

    /// <summary>Raised on every change of the dock's state, height or tab the person made; the shell remembers the last one.</summary>
    internal event Action<BottomDockViewState>? DockStateChanged;

    private ListBox? _dockMediaList, _dockPostList;
    private TextBlock? _dockMediaEmpty, _dockPostEmpty;
    private object? _dockMediaBound;
    private ReaderPostProjection? _dockPostProjection;
    private bool _applyingDockState;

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
                onActivated: _ => SyncArchiveDock(), onDeactivated: () => UnbindDockLists())
        ]);
        dock.StateChanged += state =>
        {
            if (_applyingDockState) return;
            DockStateChanged?.Invoke(state);
            SyncArchiveDock();
        };
        dock.ActiveTabChanged += _ => SyncArchiveDock();
        dock.SizeChanged += (_, _) => SyncArchiveDock();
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
            ItemTemplate = new FuncDataTemplate<ArchiveAssetRow>((_, _) => new ArchiveDockMediaThumb { Gate = ListThumbnailGate }, supportsRecycling: true)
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
        TextBlock empty = _dockMediaEmpty = new TextBlock { Margin = new Thickness(12, 8), IsVisible = false, TextWrapping = TextWrapping.Wrap }.CaptionText();
        empty.Text = Texts.T("bottomDock.archive.noMedia");
        return new Grid { Name = "ArchiveDockMediaBody", Children = { list, empty } };
    }

    private Control BuildDockPosts()
    {
        ListBox list = _dockPostList = new ListBox
        {
            Name = "ArchiveDockPosts", SelectionMode = SelectionMode.Single, Focusable = true,
            ItemTemplate = new FuncDataTemplate<ArchiveDockPostLine>((line, _) => BuildDockPostLine(line), supportsRecycling: true)
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(list, Texts.T("bottomDock.archive.postList"));
        list.DoubleTapped += (_, e) =>
        {
            if (list.SelectedItem is not ArchiveDockPostLine line) return;
            e.Handled = true;
            ShowPost(line.PostId);
        };
        list.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || list.SelectedItem is not ArchiveDockPostLine line) return;
            e.Handled = true;
            ShowPost(line.PostId);
        };
        TextBlock empty = _dockPostEmpty = new TextBlock { Margin = new Thickness(12, 8), IsVisible = false, TextWrapping = TextWrapping.Wrap }.CaptionText();
        empty.Text = Texts.T("bottomDock.archive.noPosts");
        return new Grid { Name = "ArchiveDockPostsBody", Children = { list, empty } };
    }

    private static Control BuildDockPostLine(ArchiveDockPostLine? line)
    {
        TextBlock header = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap }.CaptionText();
        TextBlock body = new() { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        StackPanel row = new() { Spacing = 0, Margin = new Thickness(4, 2), Children = { header, body } };
        if (line == null) return row;
        header.Text = line.Header;
        body.Text = line.Body;
        body.IsVisible = line.Body.Length > 0;
        AutomationProperties.SetName(row, line.Description);
        ToolTip.SetTip(row, line.Description);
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
        int media = _shownMedia.Count;
        Dock.SetTabBadge(ArchiveDockRules.MediaTab, media > 0 ? media.ToString(Texts.Culture) : null);
        int postCount = Projection?.Count ?? 0;
        Dock.SetTabBadge(ArchiveDockRules.PostsTab, postCount > 0 ? postCount.ToString(Texts.Culture) : null);
        bool read = Dock.HasPlan && ArchiveDockRules.MayRead(Dock.Plan.IsBodyOpen, Dock.Suppressed);
        BindDockLists(read);
    }

    private void BindDockLists(bool read)
    {
        string? active = Dock.ActiveTabId;
        if (_dockMediaList is { } mediaList)
        {
            object? want = read && active == ArchiveDockRules.MediaTab ? _shownMedia : null;
            if (!ReferenceEquals(_dockMediaBound, want))
            {
                _dockMediaBound = want;
                mediaList.ItemsSource = null;
                mediaList.ItemsSource = want as IEnumerable<ArchiveAssetRow>;
            }
            if (_dockMediaEmpty is { } empty) empty.IsVisible = read && active == ArchiveDockRules.MediaTab && _shownMedia.Count == 0;
        }
        if (_dockPostList is { } postList)
        {
            ReaderPostProjection? want = read && active == ArchiveDockRules.PostsTab ? Projection : null;
            if (!ReferenceEquals(_dockPostProjection, want))
            {
                _dockPostProjection = want;
                postList.ItemsSource = null;
                if (want != null) postList.ItemsSource = new ArchiveDockPostLines(want);
            }
            if (_dockPostEmpty is { } empty) empty.IsVisible = read && active == ArchiveDockRules.PostsTab && (want?.Count ?? 0) == 0;
        }
    }

    // A tab that is left (or a dock that closes) lets go of its rows: the strip's tiles give their bitmaps back and cancel their decodes.
    private void UnbindDockLists() => BindDockLists(read: false);

    private async void OnDockMediaOpen(object? sender, TappedEventArgs e)
    {
        if (sender is not ListBox list || list.SelectedItem is not ArchiveAssetRow row) return;
        e.Handled = true;
        await OpenDockMediumAsync(row, list);
    }

    private void OpenDockMedium(ArchiveAssetRow row, Control origin) => _ = OpenDockMediumAsync(row, origin);

    private async System.Threading.Tasks.Task OpenDockMediumAsync(ArchiveAssetRow row, Control origin)
    {
        if (!_available || _ended || _lifetime.IsCancellationRequested || _busy || IsReaderDialogOpen) return;
        await OpenActions.RunAsync(() => OpenAssetGalleryAsync(row, origin), "archive.dock.media.open");
    }
}
