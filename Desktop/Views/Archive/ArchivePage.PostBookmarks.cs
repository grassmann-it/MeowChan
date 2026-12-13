using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;

namespace MeowChan;

public partial class ArchivePage
{
    internal Control BookmarkCommandOwner => ArchiveReaderPane;
    internal Func<PostBookmarkKey, Control?, Task<bool>>? EditPostBookmark { get; set; }
    private Action? _openPostBookmarks;
    internal Action? OpenPostBookmarks
    {
        get => _openPostBookmarks;
        set
        {
            _openPostBookmarks = value;
            RefreshPostBookmarksButton();
        }
    }
    internal Func<PostBookmarkKey, PostBookmarkTextAnchor, CancellationToken, Task>? SavePostBookmarkText { get; set; }
    private ReaderBodyTextBlock? _highlightedBookmarkBody;
    internal PostBookmarkKey? FocusedBookmarkPost => _thread != null && ReaderShowsPosts
        && ArchivePosts.SelectedItem is ArchivePostRow row
        && _thread.FindPostIndex(row.Id) >= 0 ? new(_thread.Summary.Id, row.Id) : null;
    internal Control FocusedBookmarkAnchor => ArchivePosts.SelectedItem is { } item
        ? ArchivePosts.ContainerFromItem(item) ?? ArchivePosts : ArchivePosts;

    private Button _postBookmarksButton = null!;
    private readonly Border _readerBookmarkPanel = new()
    {
        Name = "ReaderPostBookmarksPanel", Classes = { "workspace-overlay" }, IsVisible = false
    };
    private readonly ListBox _readerBookmarkList = new() { Name = "ReaderPostBookmarkList", MaxHeight = 220 };
    private readonly WorkspaceEmptyState _readerBookmarkStatus =
        WorkspaceEmptyState.Create("ReaderBookmarkState", string.Empty, iconRole: "file-text");
    private Button _readerBookmarkClose = null!;
    private int _readerBookmarkRequest;
    private CancellationTokenSource? _readerBookmarkNavigation;

    internal Button PostBookmarksButton => _postBookmarksButton;

    internal bool CanShowReaderBookmarks => !_ended && ReaderShowsPosts && ArchiveReaderPane.IsEffectivelyVisible;

    private void InitializePostBookmarks()
    {
        _postBookmarksButton = CommandBindings.CreateButton("post-bookmarks.open-manager", () =>
        {
            if (_readerBookmarkPanel.IsVisible) CloseReaderBookmarks(restoreFocus: true);
            else if (!IsFilenameSearchOpen) OpenPostBookmarks?.Invoke();
        }, () => !_ended && !IsFilenameSearchOpen && _available && OpenPostBookmarks != null, iconWithLabel: true);
        _postBookmarksButton.Name = "ArchivePostBookmarks";
        RefreshPostBookmarksButton();
        ArchiveContentTabs.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, ArchiveContentTabs)) return;
            RefreshPostBookmarksButton();
            UpdateReaderCopyPostLink();
        };
        ArchivePosts.SelectionChanged += (_, e) =>
        {
            if (ReferenceEquals(e.Source, ArchivePosts)) UpdateReaderCopyPostLink();
        };
        AutomationProperties.SetAutomationId(_postBookmarksButton, _postBookmarksButton.Name);
        ActionToolBar.SetGroup(_postBookmarksButton, 2);
        // Keep the bookmark manager under More even when it is the only entry.
        Ursa.Controls.ToolBar.SetOverflowMode(_postBookmarksButton, Ursa.Controls.OverflowMode.Always);
        _postBookmarksButton.SetValue(ActionToolBar.KeepInOverflowProperty, true);
        ReaderToolbar.Items.Insert(ReaderToolbar.Items.IndexOf(ReaderTagsOpen) + 1, _postBookmarksButton);
        _readerBookmarkClose = new Button();
        _readerBookmarkClose.Click += (_, _) => CloseReaderBookmarks(restoreFocus: true);
        _readerBookmarkList.ItemTemplate = new FuncDataTemplate<PostBookmark>((entry, _) => entry == null
            ? new TextBlock()
            : new TextBlock
            {
                Text = entry.Note.Length == 0 ? entry.Key.ToString() : entry.Key + " · " + entry.Note,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        ListRowActions.OnActivate(_readerBookmarkList, () =>
            OpenActions.Start(JumpToReaderBookmarkAsync, "post-bookmarks.open-target"));
        Button open = CommandBindings.CreateButton("post-bookmarks.open-target",
            () => OpenActions.Start(JumpToReaderBookmarkAsync, "post-bookmarks.open-target"),
            () => _readerBookmarkList.SelectedItem is PostBookmark, iconWithLabel: true);
        Button edit = new() { Name = "ReaderPostBookmarkEdit" };
        CommandBindings.Apply(edit, "post-bookmarks.edit-post", iconOnly: true);
        edit.Command = new DelegateCommand(() =>
        {
            if (_readerBookmarkList.SelectedItem is PostBookmark entry)
                OpenActions.Start(() => EditReaderBookmarkAsync(entry, edit), "post-bookmarks.edit-post");
        }, () => _readerBookmarkList.SelectedItem is PostBookmark && EditPostBookmark != null);
        _readerBookmarkList.SelectionChanged += (_, _) =>
        {
            CommandBindings.Refresh(open);
            CommandBindings.Refresh(edit);
        };
        _readerBookmarkStatus.IsVisible = false;
        _readerBookmarkPanel.Padding = new Avalonia.Thickness(WorkspaceMetrics.Space8);
        _readerBookmarkPanel.Child = new StackPanel
        {
            Spacing = WorkspaceMetrics.Space8,
            Children =
            {
                new DockPanel { Children = { _readerBookmarkClose } },
                _readerBookmarkStatus,
                _readerBookmarkList,
                new WrapPanel { ItemSpacing = WorkspaceMetrics.Space8, LineSpacing = WorkspaceMetrics.Space4, Children = { open, edit } }
            }
        };
        DockPanel.SetDock(_readerBookmarkClose, Dock.Right);
        _readerBookmarkPanel.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return;
            e.Handled = true;
            CloseReaderBookmarks(restoreFocus: true);
        };
        ReaderHeaderRows.Children.Insert(ReaderHeaderRows.Children.IndexOf(ReaderToolbarRow) + 1, _readerBookmarkPanel);
        // Installed on the pane itself: the same handler survives reader detach/reattach.
        ArchiveReaderPane.AddHandler(ContextRequestedEvent, OnPostBookmarkContext,
            RoutingStrategies.Bubble);
        ArchivePosts.AddHandler(KeyDownEvent, OnPostContextKeyDown, RoutingStrategies.Tunnel);
        // The posts list belongs to the pane and moves with it. Bubble, after the text has taken its own press (it handles one): see OnPostCardPressed.
        ArchivePosts.AddHandler(PointerPressedEvent, OnPostCardPressed, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>The post menu that was opened last by a context request on a post (test seam: the menu is otherwise only held by its popup).</summary>
    internal ContextMenu? PostMenu { get; private set; }

    private void RefreshPostBookmarksButton()
    {
        if (_postBookmarksButton == null) return;
        _postBookmarksButton.IsVisible = ReaderShowsPosts && _openPostBookmarks != null;
        CommandBindings.Refresh(_postBookmarksButton);
        if (!ReaderShowsPosts) CloseReaderBookmarks(restoreFocus: false);
    }

    private Func<CancellationToken, Task<PostBookmarkSnapshot>>? _readReaderBookmarks;

    internal async Task ShowReaderBookmarksAsync(Func<CancellationToken, Task<PostBookmarkSnapshot>> read,
        PostBookmarkKey? edited = null, Control? editTrigger = null)
    {
        if (!CanShowReaderBookmarks || IsFilenameSearchOpen) return;
        _readReaderBookmarks = read;
        int request = ++_readerBookmarkRequest;
        _readerBookmarkPanel.IsVisible = true;
        OverlayFrame.MakeClose(_readerBookmarkClose, Texts.T("action.close"));
        if (edited == null) _readerBookmarkClose.Focus();
        _readerBookmarkStatus.IsError = false;
        _readerBookmarkStatus.IconRole = "clock";
        _readerBookmarkStatus.Sentence!.Text = Texts.T("bookmarks.loading");
        _readerBookmarkStatus.IsVisible = true;
        if (edited == null) _readerBookmarkList.ItemsSource = null;
        try
        {
            PostBookmarkSnapshot snapshot = await read(_lifetime.Token);
            if (_ended || request != _readerBookmarkRequest) return;
            bool restoreEditFocus = editTrigger?.IsFocused == true;
            int previousIndex = _readerBookmarkList.SelectedIndex;
            _readerBookmarkList.ItemsSource = snapshot.Bookmarks;
            if (edited != null && snapshot.Bookmarks.FirstOrDefault(entry => entry.Key == edited) is { } saved)
                _readerBookmarkList.SelectedItem = saved;
            else _readerBookmarkList.SelectedIndex = Math.Min(Math.Max(previousIndex, 0), snapshot.Bookmarks.Count - 1);
            _readerBookmarkStatus.IsError = false;
            _readerBookmarkStatus.IconRole = "file-text";
            _readerBookmarkStatus.Sentence!.Text = Texts.T("bookmarks.empty");
            _readerBookmarkStatus.IsVisible = snapshot.Bookmarks.Count == 0;
            if (snapshot.Bookmarks.Count > 0 && _readerBookmarkClose.IsFocused)
                _readerBookmarkList.Focus();
            if (restoreEditFocus)
                (snapshot.Bookmarks.Count == 0 ? _readerBookmarkClose : editTrigger!).Focus();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) when (UnhandledErrors.TryRecover(error, "post-bookmarks.open-manager"))
        {
            if (request == _readerBookmarkRequest)
            {
                _readerBookmarkStatus.IsError = true;
                _readerBookmarkStatus.Sentence!.Text = Texts.T("bookmarks.failed", error.Message);
                _readerBookmarkStatus.IsVisible = true;
            }
        }
    }

    private async Task EditReaderBookmarkAsync(PostBookmark entry, Control origin)
    {
        if (EditPostBookmark is not { } edit || IsFilenameSearchOpen) return;
        int request = _readerBookmarkRequest;
        if (await edit(entry.Key, origin) && !_ended && request == _readerBookmarkRequest && _readReaderBookmarks is { } read)
            await ShowReaderBookmarksAsync(read, entry.Key, origin);
    }

    private async Task JumpToReaderBookmarkAsync()
    {
        if (_readerBookmarkList.SelectedItem is not PostBookmark entry || IsFilenameSearchOpen) return;
        int request = _readerBookmarkRequest;
        if (_readerBookmarkNavigation != null) return;
        using var navigation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _readerBookmarkNavigation = navigation;
        try
        {
            if (await OpenPostBookmarkAsync(entry.Key, () => { }, navigation.Token, entry.TextAnchor))
                CloseReaderBookmarks(restoreFocus: false);
            else if (!_ended && request == _readerBookmarkRequest)
            {
                _readerBookmarkStatus.IsError = true;
                _readerBookmarkStatus.Sentence!.Text = Texts.T("bookmarks.missing");
                _readerBookmarkStatus.IsVisible = true;
            }
        }
        catch (OperationCanceledException) when (navigation.IsCancellationRequested) { }
        finally { _readerBookmarkNavigation = null; }
    }

    private void CloseReaderBookmarks(bool restoreFocus)
    {
        if (!_readerBookmarkPanel.IsVisible) return;
        ++_readerBookmarkRequest;
        _readerBookmarkNavigation?.Cancel();
        _readerBookmarkPanel.IsVisible = false;
        _readerBookmarkList.ItemsSource = null;
        if (restoreFocus) ToolbarPopupAnchor(_postBookmarksButton, ReaderToolbar, ArchivePosts).Focus();
    }

    private void OnPostBookmarkContext(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Handled || _ended || IsReaderDialogOpen || !_available || _thread == null
            || e.Source is not Control source || PostBookmarkPopover.OwnsKeySource(source)
            || IsReplyDraftSource(source) || IsReaderReferenceSource(source)) return;
        Control[] ancestors = source.GetSelfAndVisualAncestors().OfType<Control>().ToArray();
        if (ancestors.OfType<ArchiveAttachmentView>().Any()) return; // Existing media menu carries the same action.
        ArchivePostRow? row = ancestors.Select(node => node.DataContext).OfType<ArchivePostRow>().FirstOrDefault();
        if (row == null && !e.TryGetPosition(this, out _)) row = ArchivePosts.SelectedItem as ArchivePostRow;
        if (row == null || _thread.FindPostIndex(row.Id) < 0) return;
        // A selection in the post's own text is frozen now: opening the menu takes the focus, which clears it.
        ReaderBodyTextBlock? body = FindPostBody(row);
        string? selectedText = body?.SelectedPlainText;
        PostBookmarkTextAnchor? anchor = SavePostBookmarkText != null && !string.IsNullOrEmpty(selectedText)
            ? CaptureTextAnchor(row, body!) : null;
        ContextMenu menu = BuildPostMenu(row, source, selectedText, anchor);
        PostMenu = menu;
        e.Handled = true; menu.Open(source);
    }

    private void OnPostContextKeyDown(object? sender, KeyEventArgs e)
    {
        if (!ContextClick.IsKey(e) || e.Source is not Control source) return;
        ContextRequestedEventArgs request = new() { RoutedEvent = ContextRequestedEvent };
        source.RaiseEvent(request);
        if (!request.Handled) return;
        e.Handled = true;
        ContextClick.ConsumeOpeningKeyRelease(PostMenu, e.Key);
    }

    /// <summary>
    /// A press anywhere in a post card selects that post (PT-02), so H, Primary+Shift+C, R, F and the post menu act on the post the person is
    /// pointing at. The text of a body takes its press itself (a selection by drag, a click on a link or a quote), so the card never saw it;
    /// this runs after the text, selects the post and leaves the focus, the text selection and the press untouched. Buttons keep their own click
    /// (selecting could move them between press and release), a medium keeps its own press, and the native toggle with Ctrl or Command stays native.
    /// </summary>
    private void OnPostCardPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_ended || _thread == null || IsFilenameSearchOpen || e.Source is not Avalonia.Visual source) return;
        PointerPointProperties pressed = e.GetCurrentPoint(ArchivePosts).Properties;
        if (!pressed.IsLeftButtonPressed && !pressed.IsRightButtonPressed) return;
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0) return;
        Avalonia.Visual[] path = source.GetSelfAndVisualAncestors().ToArray();
        if (path.Any(node => node is Button or ArchiveAttachmentView)) return;
        if (path.OfType<ReaderPostItem>().FirstOrDefault() is not { DataContext: ArchivePostRow row } card) return;
        ListBox posts = ArchivePosts;
        if (ReferenceEquals(posts.SelectedItem, row) || !ReferenceEquals(posts.ContainerFromItem(row), card) || _thread.FindPostIndex(row.Id) < 0) return;
        posts.SelectedItem = row;
    }

    private ReaderBodyTextBlock? FindPostBody(ArchivePostRow row)
    {
        if (ArchivePosts.ContainerFromItem(row) is not Control card) return null;
        return card.GetVisualDescendants().OfType<ReaderBodyTextBlock>()
            .FirstOrDefault(body => ReferenceEquals(body.DataContext, row) && body.IsEffectivelyVisible);
    }

    private static PostBookmarkTextAnchor? CaptureTextAnchor(ArchivePostRow row, ReaderBodyTextBlock body)
    {
        if (body.IsFolded || body.Document is not { } document || row.IsDeleted) return null;
        int first = Math.Min(body.SelectionStart, body.SelectionEnd);
        int last = Math.Max(body.SelectionStart, body.SelectionEnd);
        if (ReaderBookmarkText.SourceRange(document, first, last) is not { } range) return null;
        return PostBookmarkTextAnchor.Create(ReaderBookmarkText.SourceBody(row.Body), range.Start, range.Start + range.Length);
    }

    private bool CanUsePostBody(ResourceId thread, ArchivePostRow row) =>
        !_ended && !_busy && !IsReaderDialogOpen && !row.IsStub
        && _thread is { } current && current.Summary.Id == thread
        && ArchivePosts.ItemsSource is ReaderPostRows rows && rows.IndexOf(row) >= 0
        // A rules change can invalidate the filter verdict before the new rows are published.
        && (!_postFilter.IsActive(thread) || _revealedPosts.Contains(row.Id)
            || _postFilter.VerdictOf(current, row.Id) is { Visibility: ReaderPostVisibility.Shown });

    /// <summary>
    /// The post menu offers copying, drafting a reply and bookmarking. When <paramref name="selectedText"/> is available,
    /// its own Copy entry comes first and the draft quote uses that selection. The menu captures the thread and post it opened on.
    /// </summary>
    internal ContextMenu BuildPostMenu(ArchivePostRow row, Control origin, string? selectedText = null,
        PostBookmarkTextAnchor? textAnchor = null)
    {
        ArgumentNullException.ThrowIfNull(row);
        ResourceId thread = _thread!.Summary.Id;
        string? link = PostMenuText.Link(thread, _thread.Summary.Url, row.Id);
        ContextMenuBuilder builder = new ContextMenuBuilder();
        Func<bool> CanCopy = () => !_ended;
        bool CanCopyBody() => CanUsePostBody(thread, row);
        bool CurrentPost() => ThreadMenuReady && _thread?.Summary.Id == thread
            && ArchivePosts.ItemsSource is ReaderPostRows rows && rows.IndexOf(row) >= 0;
        if (!row.IsStub && !string.IsNullOrEmpty(selectedText))
            builder.Item("post.copy-selection", Texts.T("post.copy.selection"), () => _ = CopyPostTextAsync(selectedText, "post.copy.selectionDone"),
                available: CanCopyBody(), availableWhen: CanCopyBody, icon: "copy").Section();
        if (!row.IsStub && row.HasBacklinks && !row.SuppressReplyToggle)
            builder.Command("reader.show-replies", () => OpenActions.Start(() => SetRepliesExpandedAsync(row, !row.RepliesExpanded), "reader.show-replies"),
                available: CurrentPost(), availableWhen: CurrentPost,
                label: row.RepliesExpanded ? Texts.T("reader.hideReplies") : null);
        if (!row.IsStub && row.ShowsMedia && row.HasActivatableMedia)
        {
            Control target = ArchivePosts.ContainerFromItem(row) as Control ?? ArchivePosts;
            bool CanActivate() => CurrentPost()
                && ReaderMediaContextIsCurrent(target, row, needsGallery: false, largeReaderOnly: false)
                && _readerMediaActivationCancellation == null;
            bool showsShortcut = CanActivate() && origin is not ReaderBodyTextBlock { HasHiddenSpoilers: true }
                && !ReaderMediaBelongsToNativeControl(origin, ArchivePosts);
            builder.Command(ActivateMediumCommandId, () => Dispatcher.UIThread.Post(() =>
            {
                if (CanActivate() && SnapshotPostMedia(row, target, videosOnly: false) is { } snapshot && snapshot.Choose() is { } choice)
                    ReaderMediaActivationTask = StartPostMediumActivation(target, row, snapshot, choice, OpenGallery != null, largeReaderOnly: false);
                else if (CurrentPost()) ShowReadingPositionMessage(Texts.T("reader.media.activation.missing"));
            }, DispatcherPriority.Loaded), available: CanActivate(), availableWhen: CanActivate,
                reason: Texts.T("reader.media.activation.contextChanged"), showShortcut: showsShortcut, keyContext: "reader");
        }
        if (OriginLinkMenus.WebAddress(link) is { } sourceUrl)
            builder.Command("post.open-source", OriginLinkMenus.Open(sourceUrl), available: CurrentPost(), availableWhen: CurrentPost);
        builder.Section();
        if (!row.IsStub)
            builder.Command("post.copy-text", () => _ = CopyPostTextAsync(PostMenuText.Text(row), "post.copy.textDone"),
                available: CanCopyBody(), availableWhen: CanCopyBody);
        builder.Command("post.copy-number", () => _ = CopyPostTextAsync(PostMenuText.Number(row.Id), "post.copy.numberDone"),
            available: CanCopy(), availableWhen: CanCopy);
        if (link != null)
            builder.Command("post.copy-link", () => _ = CopyPostTextAsync(link, "post.copy.linkDone"),
                available: CanCopy(), availableWhen: CanCopy);
        AddReplyDraftMenuItems(builder, thread, row, selectedText);
        AddReaderReferenceMenuItem(builder, thread, row);
        builder.Section();
        if (EditPostBookmark != null)
        {
            Func<bool> CanEdit = () => !_ended && !IsFilenameSearchOpen && EditPostBookmark != null;
            builder.Section().Command("post-bookmarks.edit-post",
                () => _ = ExecutePostBookmarkAsync(new PostBookmarkKey(thread, row.Id),
                    origin.GetSelfAndVisualAncestors().OfType<ReaderPostItem>()
                        .FirstOrDefault(card => ReferenceEquals(card.DataContext, row)) ?? origin),
                available: CanEdit(), availableWhen: CanEdit);
        }
        if (SavePostBookmarkText != null && !string.IsNullOrEmpty(selectedText))
        {
            bool CanSaveAnchor() => textAnchor != null && SavePostBookmarkText != null && CanUsePostBody(thread, row);
            builder.Item("post-bookmarks.save-text", Texts.T("bookmarks.saveText"),
                () =>
                {
                    if (CanSaveAnchor())
                        OpenActions.Start(() => SaveTextAnchorAsync(new PostBookmarkKey(thread, row.Id), textAnchor!), "reader.saveTextBookmark");
                },
                available: CanSaveAnchor(), availableWhen: CanSaveAnchor, icon: CommandCatalog.Get("post-bookmarks.save").Icon,
                reason: textAnchor == null ? Texts.T("bookmarks.textSelectionUnavailable") : null);
        }
        AddPostFilterMenuItems(builder, row);
        return builder.Build()!;
    }

    private string? SelectedReaderPostLink() =>
        _thread is { } thread && ArchivePosts.SelectedItem is ArchivePostRow row && thread.FindPostIndex(row.Id) >= 0
            ? PostMenuText.Link(thread.Summary.Id, thread.Summary.Url, row.Id) : null;

    private void UpdateReaderCopyPostLink()
    {
        ReaderCopyPostLink.IsVisible = ReaderShowsPosts && SelectedReaderPostLink() != null;
        ReaderCopyPostLink.IsEnabled = !_ended && !_busy && !IsReaderDialogOpen;
    }

    private void OnReaderCopyPostLinkClick(object? sender, RoutedEventArgs e)
    {
        if (!_ended && !_busy && !IsReaderDialogOpen && ReaderShowsPosts && SelectedReaderPostLink() is { } link)
            OpenActions.Start(() => CopyPostTextAsync(link, "post.copy.linkDone"), "reader.copy-post-link");
    }

    /// <summary>
    /// "Copy post link" by key (revision 19: Primary+Shift+C) for the selected post, in both readers. A medium inside the post that has the focus
    /// takes the same key first for its file path (TryRouteArchiveMediaShortcut); a post whose source has no known address scheme copies nothing.
    /// </summary>
    private void OnPostCopyLinkKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || IsInlineMediaTagSource(e.Source) || IsReaderReferenceSource(e.Source)
            || ShortcutService.IsCapturing || IsReaderDialogOpen || _ended || _thread == null
            || ArchivePosts.SelectedItem is not ArchivePostRow row || _thread.FindPostIndex(row.Id) < 0
            || !CommandBindings.Matches(e, "post.copy-link")) return;
        e.Handled = true;
        if (SelectedReaderPostLink() is { } link) _ = CopyPostTextAsync(link, "post.copy.linkDone");
    }

    /// <summary>Test seam: receives the copied text instead of the clipboard.</summary>
    internal Func<string, Task>? CopyTextForTests { get; set; }

    private async Task CopyPostTextAsync(string text, string doneKey)
    {
        bool copied = await TryCopyPostTextAsync(text);
        if (!_ended) Message(Texts.T(copied ? doneKey : "post.copy.failed"), !copied);
    }

    private async Task<bool> TryCopyPostTextAsync(string text)
    {
        try
        {
            if (CopyTextForTests is { } seam) await seam(text);
            else if (TopLevel.GetTopLevel(ArchiveReaderPane)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
            else return false;
            return true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { return false; }
    }

    private async Task ExecutePostBookmarkAsync(PostBookmarkKey frozen, Control origin)
    {
        try { if (!IsFilenameSearchOpen && EditPostBookmark != null) await EditPostBookmark(frozen, origin); }
        catch (Exception error) { if (!_ended) Message(Texts.T("bookmarks.failed", error.Message), true); }
    }

    private async Task SaveTextAnchorAsync(PostBookmarkKey key, PostBookmarkTextAnchor anchor)
    {
        int request = _contentRequest;
        try
        {
            if (SavePostBookmarkText is not { } save) return;
            await save(key, anchor, _lifetime.Token);
            if (!_ended && request == _contentRequest) Message(Texts.T("bookmarks.textSaved"));
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!_ended && request == _contentRequest) Message(Texts.T("bookmarks.failed", error.Message), true);
        }
    }

    private void ClearBookmarkHighlight()
    {
        _highlightedBookmarkBody?.SetBookmarkRanges(null);
        _highlightedBookmarkBody = null;
    }

    private async Task ShowBookmarkTextAsync(PostBookmarkKey key, PostBookmarkTextAnchor anchor, Func<bool> current)
    {
        if (!current()) return;
        if (ArchivePosts.SelectedItem is ArchivePostRow row && row.Id == key.Post && !row.IsStub && !row.IsDeleted
            && anchor.Locate(ReaderBookmarkText.SourceBody(row.Body)) is { } start)
        {
            var ranges = ReaderBookmarkText.DisplayRanges(row.BodyDocument, start, anchor.Length);
            if (ranges.Count > 0)
            {
                row.Expanded = true;
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
                if (!current()) return;
                if (ReferenceEquals(ArchivePosts.SelectedItem, row) && FindPostBody(row) is { } body
                    && ReferenceEquals(body.Document, row.BodyDocument))
                {
                    ClearBookmarkHighlight();
                    body.SetBookmarkRanges(ranges);
                    _highlightedBookmarkBody = body;
                    body.ScrollToBookmark();
                    return;
                }
            }
        }
        if (current()) Message(Texts.T("bookmarks.textMissing", key.Post));
    }

    private MenuItem CreatePostBookmarkMenuItem(PostBookmarkKey frozen, Control origin)
    {
        const string id = "post-bookmarks.edit-post";
        MenuItem item = CommandBindings.CreateMenuItem(id, () => _ = ExecutePostBookmarkAsync(frozen, origin),
            () => !_ended && !IsFilenameSearchOpen && EditPostBookmark != null);
        item.Tag = id;
        AutomationProperties.SetAutomationId(item, id);
        return item;
    }

    /// <summary>Reads one local immutable view and refuses any missing-post fallback.</summary>
    internal async Task<bool> OpenPostBookmarkAsync(PostBookmarkKey key, Action beforeShow,
        CancellationToken token = default, PostBookmarkTextAnchor? textAnchor = null)
    {
        key.Validate();
        if (_ended || IsFilenameSearchOpen || _busy || !_available || _openReader == null) return false;
        int request = _contentRequest;
        using CancellationTokenSource operation = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        await using ArchiveReader reader = await _openReader(operation.Token);
        PostBookmarkTarget? target = await PostBookmarkTarget.ResolveAsync(reader, key, operation.Token);
        operation.Token.ThrowIfCancellationRequested();
        if (_ended || IsFilenameSearchOpen || request != _contentRequest) return false;
        if (target == null) return false;
        // Capture the previous archive state before publishing the exact target view.
        beforeShow();
        return await ShowExactArchivedPostAsync(target.View, key.Post, operation.Token, textAnchor);
    }
}
