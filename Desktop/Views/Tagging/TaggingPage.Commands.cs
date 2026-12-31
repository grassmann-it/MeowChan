using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan;

// The commands of the tagging page: the toolbar (Add…, Remove finished, Clear queue…), the list's context menu and keys (catalog
// commands of the "tagging" context: Enter continues here, Delete removes, Alt+Up/Down moves) and the clear question. Each one is a
// single command of TaggingQueueController; the page then shows the committed queue and the sentence it left.
public sealed partial class TaggingPage
{
    private readonly Button _add = new() { Name = "TaggingAdd" };
    private readonly Button _clearDone = new() { Name = "TaggingClearDone" };
    private readonly Button _clear = new() { Name = "TaggingClear" };
    private readonly Border _clearConfirm = new() { Name = "TaggingClearConfirm", Classes = { "workspace-warning" }, IsVisible = false };
    private readonly TextBlock _clearQuestion = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _clearYes = new() { Name = "TaggingClearYes", Classes = { "danger" } };
    private readonly Button _clearNo = new() { Name = "TaggingClearNo" };
    private bool _clearResetsDamagedQueue;
    private ContextMenuHost? _menuHost;
    private ListBoxItem? _spaceRow;

    internal bool ClearQuestionOpen => _clearConfirm.IsVisible;
    internal Button ClearButton => _clear;
    internal Button ClearYesButton => _clearYes;
    internal Button ClearDoneButton => _clearDone;
    internal Button AddButton => _add;
    internal HelpButton HelpButton => _help;
    internal StackPanel Actions => _actions;

    // The seams of the commands that leave the page (the shell wires them; a page without it has none and those entries are off).
    /// <summary>Opens the gallery over these entries (queue order) starting at the given index of the list.</summary>
    internal Func<IReadOnlyList<TagQueueItem>, int, Task>? OpenGallery { get; set; }
    /// <summary>Opens local similarity results for the chosen queue entry (supplied by the shell).</summary>
    internal Func<TagQueueItem, Task>? FindSimilar { get; set; }
    /// <summary>Shows the entry's post in its thread (the archive reader).</summary>
    internal Func<TagQueueItem, Task>? ShowInThread { get; set; }
    /// <summary>Opens the media page on the entry.</summary>
    internal Func<TagQueueItem, Task>? ShowInMedia { get; set; }
    /// <summary>Opens the folder of the entry's file.</summary>
    internal Func<TagQueueItem, Task>? ShowInFolder { get; set; }
    internal Func<TagQueueItem, bool, Func<bool>, Task>? UsePanelSourceLinkAsync { get; set; }
    internal Func<TagQueueItem, Task>? OpenExternal { get; set; }
    /// <summary>Copies the path of the entry's file.</summary>
    internal Func<TagQueueItem, Task>? CopyPath { get; set; }
    /// <summary>
    /// The entries the page works on besides the state filter: the one place a later narrowing (a group) plugs in. Moves, the list
    /// and every command read it; the numbers and the walk marker stay those of the whole queue.
    /// </summary>
    internal Func<TagQueueItem, bool>? Scope { get; set; }

    private void InitializeCommands()
    {
        _add.Command = new DelegateCommand(() => AddRequested?.Invoke(), () => !_queueWork.Ended && AddRequested != null);
        _clearDone.Command = new DelegateCommand(() => _ = ClearFinishedAsync(), () => CanChange && _queueWork.Queue.Done > 0);
        _clear.Command = new DelegateCommand(AskClear, () => !_queueWork.Ended && !_queueWork.Busy && !_queueWork.Loading && _queueWork.Loaded
            && (_queueWork.Queue.Count > 0 && _queueWork.Queue.CanWrite || _queueWork.LoadError != null));
        InitializeHeaderControls();
        InitializePanel();
        _header.KeyDown += (_, e) =>
        {
            if (e.Handled || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None
                || OpenSelectionMenu != null || OpenListMenu != null) return;
            if (DismissStampByEscape() || TryDismissClearQuestion()) { e.Handled = true; return; }
            if (SelectedCount == 0) return;
            e.Handled = true;
            ClearSelection();
        };
        // The error banner's "Retry" reads the queue file again (RetryLoadAsync is a no-op unless the page may reload now).
        AutomationProperties.SetAutomationId(_retryLoad, "tagging.retry");
        _retryLoad.Click += (_, _) => OpenActions.Start(RetryLoadAsync, "tagging.retry");
        _clearYes.Click += async (_, _) => await ClearAllAsync();
        _clearNo.Click += (_, _) => CloseClearQuestion(focusClear: true);
        _clearConfirm.KeyDown += (_, e) => { if (e.Key == Key.Escape) e.Handled = TryDismissClearQuestion(); };

        _menuHost = ContextMenuHost.ForMedia(_list, ComposeFocusedRowMenu, fallbackFocus: () => FocusContent());
        InstallRowContext(_list);
        _list.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnResultSpaceUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(LostFocusEvent, (_, e) => { if (ReferenceEquals(e.Source, _spaceRow)) _spaceRow = null; },
            RoutingStrategies.Bubble, handledEventsToo: true);
        _list.DoubleTapped += OnRowGalleryDoubleTapped;
        _list.SelectionChanged += OnSelectionChanged;
        InstallMiddleClick(_list);
    }

    // A middle click opens the clicked entry's file with the default program.
    private readonly MiddleClickTracker _middleClick = new();
    private readonly PressOpenedContextGate _rowContextGate = new();
    private TaggingQueueRow? _pressedContextRow;
    private ContextMenu? _pressedRowMenu;

    private void InstallRowContext(ListBox surface)
    {
        surface.AddHandler(PointerPressedEvent, OnRowContextPressed, RoutingStrategies.Tunnel);
        surface.AddHandler(PointerReleasedEvent, (_, e) => _rowContextGate.Released(e.InitialPressMouseButton),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        surface.AddHandler(ContextRequestedEvent, OnRowContextRequested, RoutingStrategies.Tunnel);
    }

    private void OnRowContextPressed(object? sender, PointerPressedEventArgs e)
    {
        _rowContextGate.BeginPress();
        if (sender is not ListBox surface || !ContextClick.IsPress(e, surface)
            || !MainWindow.IsListCommandSource(e.Source, surface)) return;
        _rowContextGate.MenuOpenedByPress(ContextClick.Button(e, surface));
        e.Handled = true;
        if (ItemActivation.ItemAt<TaggingQueueRow>(e.Source, surface) is not { } row)
        {
            ActiveMenuHost?.Close();
            return;
        }
        SetContextLead(surface, row);
        (surface.ContainerFromItem(row) as Control)?.Focus();
        _selectionMenuHost?.Close();
        _pressedContextRow = row;
        try
        {
            ActiveMenuHost?.Show(atPointer: true);
            if (OpenListMenu is not { } menu) return;
            _pressedRowMenu = menu;
            menu.Closed += (_, _) =>
            {
                if (ReferenceEquals(_pressedRowMenu, menu)) _pressedRowMenu = null;
            };
        }
        finally { _pressedContextRow = null; }
    }

    private void OnRowContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not ListBox surface || !e.TryGetPosition(surface, out Point position)) return;
        if (_rowContextGate.TryConsume()) { e.Handled = true; return; }
        if (!MainWindow.IsListCommandSource(e.Source, surface)) return;
        ListBoxItem? item = (surface.InputHitTest(position) as Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>()
            .FirstOrDefault(candidate => ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(candidate), surface));
        if (item?.DataContext is not TaggingQueueRow row)
        {
            ActiveMenuHost?.Close();
            e.Handled = true;
            return;
        }
        SetContextLead(surface, row);
        item.Focus();
    }

    private static void SetContextLead(ListBox surface, TaggingQueueRow row)
    {
        TaggingQueueRow[] selected = surface.SelectedItems?.OfType<TaggingQueueRow>().ToArray() ?? Array.Empty<TaggingQueueRow>();
        if (!selected.Contains(row)) surface.SelectedItem = row;
        else if (!ReferenceEquals(surface.SelectedItem, row))
        {
            surface.SelectedItem = row;
            foreach (TaggingQueueRow kept in selected.Where(kept => !ReferenceEquals(kept, row))) surface.SelectedItems?.Add(kept);
        }
    }

    private void InstallMiddleClick(ListBox surface)
    {
        surface.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!MiddleClickTracker.IsPress(e, surface)) { _middleClick.Cancel(); return; }
            _middleClick.Pressed(MiddleClickTracker.RowAt<TaggingQueueRow>(e.Source, surface));
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        surface.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.Handled || !MiddleClickTracker.IsRelease(e)) return;
            TaggingQueueRow? row = MiddleClickTracker.RowAt<TaggingQueueRow>(MiddleClickTracker.HitAt(e, surface), surface);
            if (!_middleClick.Released(row) || row == null) return;
            e.Handled = true;
            if (!_queueWork.Ended && Queue.Contains(row.Key))
                OpenActions.Start(() => Leaving(OpenExternal, row.Item), "tagging.middleClick");
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>The context menu of the selected entries (null without a selection); composed fresh at every opening.</summary>
    private ContextMenu? ComposeFocusedRowMenu()
    {
        _selectionMenuHost?.Close();
        if (_pressedContextRow is { } pressed) return BuildRowMediaMenu(pressed);
        ListBox surface = ActiveList;
        if (ItemActivation.ItemAt<TaggingQueueRow>(TopLevel.GetTopLevel(surface)?.FocusManager?.GetFocusedElement(), surface) is { } row)
            SetContextLead(surface, row);
        return Lead is { } lead ? BuildRowMediaMenu(lead) : null;
    }

    private ContextMenu BuildRowMediaMenu(TaggingQueueRow row, ReaderMediaSidebar? panel = null)
    {
        MediaLibraryEntry entry = EntryOf(row.Item);
        TaggingQueueRow[] selection = Selected.ToArray();
        bool Current() => !_queueWork.Ended && IsEffectivelyVisible && ReferenceEquals(RowForPanel(row.Key), row)
            && selection.SequenceEqual(Selected) && Lead?.Key == row.Key
            && (panel == null || IsPanelShown && _panelRow?.Key == row.Key && !panel.IsShowingStalePicture);
        var shell = TopLevel.GetTopLevel(this) as MainWindow;
        Control origin = (Control?)panel?.FrameArea ?? ActiveList.ContainerFromItem(row) as Control ?? ActiveList;
        bool canResolve = shell != null && selection.Length <= 1 && RowsAllowed([row]);
        TaggingCommandContext context = CommandContext();

        ContextMenu Build(GalleryEntry? resolved, bool resolving, ContextMenu? existing = null)
        {
            Dictionary<MediaMenuAction, Func<Task>> handlers = new();
            if (resolved != null) shell!.AddResolvedMediaActions(handlers, resolved, origin, Current);
            if (OpenGallery != null && (panel == null || !_tagBusy))
                handlers[MediaMenuAction.Open] = panel == null ? () => OpenRowGalleryAsync(row, explain: false) : OpenPanelGalleryAsync;
            void Add(MediaMenuAction action, string id)
            {
                if (Lead?.Key == row.Key && TaggingRowCommands.Evaluate(id, context).Available)
                    handlers[action] = () => ExecuteRowCommandAsync(id);
            }
            if (TaggingRowCommands.Evaluate(context.Selected.Count > 1 ? TaggingCommands.TagTogether : TaggingCommands.Tag, context).Available)
                handlers[MediaMenuAction.RateAndTag] = panel != null && context.Selected.Count <= 1
                    ? panel.EditTagsAsync : () => RateAndTagByKeyAsync(panel != null ? ActiveList : origin);
            Add(MediaMenuAction.ShowInThread, TaggingCommands.ShowInThread);
            Add(MediaMenuAction.ShowInFolder, TaggingCommands.ShowInFolder);
            Add(MediaMenuAction.CopyPath, TaggingCommands.CopyPath);
            Add(MediaMenuAction.CopyFileName, TaggingCommands.CopyFileName);
            IReadOnlyList<Control>? extra = null;
            if (ComposeRowMenu(context) is { } queue)
            {
                string[] common = [TaggingCommands.OpenGallery, TaggingCommands.ShowInThread, TaggingCommands.ShowInFolder,
                    TaggingCommands.CopyPath, TaggingCommands.CopyFileName,
                    selection.Length > 1 ? TaggingCommands.Tag : TaggingCommands.TagTogether];
                string[] panelOnly = panel != null
                    ? [TaggingCommands.MoveUp, TaggingCommands.MoveDown, TaggingCommands.MoveFirst, TaggingCommands.MoveLast, TaggingCommands.GroupMenu, TaggingCommands.GroupNew, TaggingCommands.GroupRemove]
                    : [];
                extra = queue.ComposeItems(new(queue.ToModel().Sections.Select(section => (IReadOnlyList<ContextMenuEntry>)section
                    .Where(item => !common.Contains(item.Id) && !panelOnly.Contains(item.Id)
                        && (panel == null || !item.Id.StartsWith(TaggingCommands.GroupPrefix, StringComparison.Ordinal))).ToArray()).Where(section => section.Count > 0).ToArray()));
            }
            List<Control>? leading = null;
            if (panel?.StageBar is { } stage)
            {
                leading = stage.OverflowItems(Current);
                ReaderPlaybackMenu.AddStageVideoMenu(leading, _panelVideo, SidebarVideoSettings, Current);
            }
            return MediaSurfaceMenu.Build(MediaMenuSurface.Tagging,
                resolved != null ? MediaMenuTarget.Of(resolved) : MediaMenuTarget.Of(entry),
                Current, handlers, present: canResolve ? MediaFileActions.IsPresent(resolved) : panel == null || _panelFileAvailable == true,
                hasPost: entry.PostId != null, extraItems: extra, hasProviderPost: resolved != null && shell!.GalleryProviderPostUrl(resolved) != null,
                configure: facts => (resolved == null ? facts : shell!.ResolvedMediaMenuFacts(facts, resolved)) with
                {
                    SeveralSelected = selection.Length > 1,
                    FileUnavailableReason = resolving ? Texts.T("reader.sidebar.loading") : null
                }, existingMenu: existing, leadingItems: leading, showLocalRows: canResolve,
                exclude: action => selection.Length > 1 && action == MediaMenuAction.RateAndTag);
        }

        ContextMenu menu = Build(null, canResolve);
        if (canResolve)
            MediaSurfaceMenu.ResolveWhenOpened(menu, Current, token => shell!.ResolveTaggingMenuEntryAsync(entry, Current, token),
                resolved => Build(resolved, resolving: false, existing: menu));
        return menu;
    }

    private void OnRowGalleryDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not ListBox list || !ItemActivation.IsItemDoubleClick(e, list)
            || ItemActivation.ItemAt<TaggingQueueRow>(e.Source, list) is not { } row) return;
        e.Handled = true;
        OpenActions.Start(() => OpenRowGalleryAsync(row), "tagging.row.gallery");
    }

    private Task OpenRowGalleryAsync(TaggingQueueRow row, bool explain = true)
    {
        if (_queueWork.Ended || !ReferenceEquals(RowForPanel(row.Key), row)) return Task.CompletedTask;
        if (OpenGallery == null || !RowsAllowed([row]))
        {
            if (explain) ShowStatus(Texts.T(OpenGallery == null ? "tagging.menu.reason.notReady" : "tagging.page.openGallery.missing"));
            return Task.CompletedTask;
        }
        return OpenGalleryAsync([row], row);
    }

    private ContextMenuBuilder? ComposeRowMenu(TaggingCommandContext context)
    {
        if (context.Lead is not { } leadRow) return null;
        string names = SelectionFileNames(context.Selected);
        TagQueueKey[] keys = context.Selected.Select(row => row.Key).ToArray();
        TagQueueKey lead = leadRow.Key;
        int scopeRevision = FocusWalkScopeRevision;
        bool TargetExists() => !_queueWork.Ended && IsEffectivelyVisible && ReferenceEquals(RowForPanel(lead), leadRow)
            && RowsAllowed(context.Selected);
        bool SelectionIsCurrent() => Lead?.Key == lead && keys.SequenceEqual(Selected.Select(row => row.Key));
        bool Current() => TargetExists() && SelectionIsCurrent();
        return TaggingQueueMenu.Compose(context, id => () => OpenActions.Start(() =>
        {
            if (!TargetExists()) return Task.CompletedTask;
            if (id == TaggingCommands.CopyFileName) return MenuClipboard.CopyAsync(this, names, ShowStatus);
            if (id == TaggingCommands.Remove)
                return CanChange && keys.All(Queue.Contains)
                    ? AfterAsync(_queueWork.RemoveAsync(keys), select: RowAfter(context.Selected)?.Key) : Task.CompletedTask;
            if (!SelectionIsCurrent() || id == TaggingCommands.ContinueHere && scopeRevision != FocusWalkScopeRevision)
                return Task.CompletedTask;
            return ExecuteRowCommandAsync(id);
        }, "tagging.menu"), HasSuggestions(leadRow.Item)
            ? () => OpenActions.Start(() => Current() ? ShowTagSuggestionsAsync(leadRow.Item) : Task.CompletedTask, "tagging.suggestions") : null, mediaSource: menu =>
        {
            MediaLibraryEntry entry = EntryOf(leadRow.Item);
            bool several = keys.Length > 1;
            var provider = entry.BooruIdentity;
            MediaSourceMenuData source = provider is null
                ? new(null, MediaSourceMenu.OwnTags(_userData?.TagSnapshot, MediaTagSubjects.Of(entry)))
                : MediaSourceMenuData.ForProvider(provider.Value, several ? null : MediaSourceMenu.ReadProvider(provider.Value, ReadBooruCatalog));
            MediaSourceMenu.AddTo(menu, source, Current, text => MenuClipboard.CopyAsync(this, text, ShowStatus),
                readOriginal: provider is null ? token => MediaSourceMenu.ReadOriginalAsync(entry, OpenPanelManifestAsync, token) : null,
                blocked: several ? MediaMenuReasons.SeveralSelected : null, lookup: MainWindow.Md5LookupFor(this),
                readMd5: async token => MediaSourceMenu.Md5(await MediaSourceMenu.ReadAssetAsync(entry, OpenPanelManifestAsync, token)));
        });
    }

    private bool RowsAllowed(IReadOnlyList<TaggingQueueRow> rows)
    {
        if (!rows.Any(row => row.Item.BooruPost != null || BooruMediaIdentity.IsBooruThread(row.Item.Thread))) return true;
        var boundary = _host.ReadLocalMediaBoundary();
        return rows.All(row => boundary.Allows(row.Item.ToLibraryEntry()));
    }

    private static string SelectionFileNames(IReadOnlyList<TaggingQueueRow> selected) =>
        string.Join(Environment.NewLine, selected.Select(row => MeowChan.Desktop.MediaActions.MediaFileActions.FileName(row.Item.Name)));

    /// <summary>The menu as plain data (smoke and test seam); null without a selection.</summary>
    internal ContextMenuModel? ListMenuModel() => ComposeRowMenu(CommandContext())?.ToModel();

    /// <summary>Opens the context menu on the list (the keyboard way: under the list).</summary>
    internal void ShowListMenu()
    {
        _selectionMenuHost?.Close();
        ActiveMenuHost?.Show(atPointer: false);
    }
    internal ContextMenu? OpenListMenu => ActiveMenuHost?.OpenMenu;

    private void CloseOpenMenus(bool keepPressedRowMenu = false)
    {
        _selectionMenuHost?.Close();
        if (!keepPressedRowMenu || !ReferenceEquals(_menuHost?.OpenMenu, _pressedRowMenu)) _menuHost?.Close();
        if (!keepPressedRowMenu || !ReferenceEquals(_gridMenuHost?.OpenMenu, _pressedRowMenu)) _gridMenuHost?.Close();
        PopupToggle.Close(_emptyMore);
    }

    private TaggingCapabilities Capabilities => new(CanChange, StartTagging != null && CanChange, CanTag, _queueWork.StampNames.Count > 0,
        OpenGallery != null, ShowInThread != null, ShowInMedia != null, ShowInFolder != null, CopyPath != null, FindSimilar != null);

    private TaggingCommandContext CommandContext() => new(_queueWork.Queue, Filter, Selected, Lead, Capabilities, _effectiveScope);

    private Border BuildClearConfirmation()
    {
        WorkViewElement.SetId(_clearConfirm, "tagging.clear-confirm");
        AutomationProperties.SetAutomationId(_clear, "tagging.clear");
        AutomationProperties.SetAutomationId(_clearQuestion, "tagging.clear-question");
        AutomationProperties.SetAutomationId(_clearNo, "tagging.clear-cancel");
        AutomationProperties.SetAutomationId(_clearYes, "tagging.clear-confirm-action");
        WrapPanel buttons = new() { ItemSpacing = WorkspaceMetrics.Space8, LineSpacing = WorkspaceMetrics.Space4, Children = { _clearNo, _clearYes } };
        _clearConfirm.Child = new StackPanel { Spacing = 8, Children = { _clearQuestion, buttons } };
        return _clearConfirm;
    }

    private void LocalizeCommands()
    {
        CommandBindings.Apply(_add, "tagging.add", iconWithLabel: true);
        CommandBindings.Apply(_clearDone, "tagging.clear-done", iconWithLabel: true);
        CommandBindings.Apply(_clear, "tagging.clear", iconWithLabel: true);
        _clearNo.Content = Texts.T("queue.ask.no");
        _help.Source = () =>
        {
            HelpContent content = HelpContent.FromKeys("help.taggingPage");
            return content with { Paragraphs = content.Paragraphs
                .Append(Texts.T("tagging.strip.browseHint", Shortcut("tags.queue.done-next")))
                .Append(Texts.T("tagging.page.keys",
                Shortcut("tagging.continue-here"), Shortcut("tagging.remove"),
                Shortcut("tagging.move-up"), Shortcut("tagging.move-down"))).ToArray() };
        };
        foreach (Button button in new[] { _add, _clearDone, _clear }) PrepareHeaderLabel(button);
        DescribeHeaderMore();
    }

    private static string Shortcut(string id) => CommandCatalog.ShortcutDisplay(id) ?? CommandCatalog.Label(id);

    private void RefreshCommandStates()
    {
        foreach (Button button in new[] { _add, _clearDone, _clear })
            if (button.Command is DelegateCommand command) { button.IsEnabled = command.CanExecute(null); command.RaiseCanExecuteChanged(); }
        if (ClearQuestionOpen) RefreshClearQuestionText();
    }

    private TaggingQueueRow? Lead => ActiveList.SelectedItem as TaggingQueueRow
        ?? ActiveList.SelectedItems?.OfType<TaggingQueueRow>().FirstOrDefault();

    private IReadOnlyList<TaggingQueueRow> Selected => ActiveList.SelectedItems?.OfType<TaggingQueueRow>().OrderBy(row => row.Index).ToArray()
        ?? (IReadOnlyList<TaggingQueueRow>)Array.Empty<TaggingQueueRow>();

    internal bool CanRowCommand(string id) => TaggingRowCommands.Evaluate(id, CommandContext()).Available;

    /// <summary>
    /// Runs a command on the selection (the lead entry for continue and the ones that open something). A command that does not apply is
    /// refused; with <paramref name="explain"/> (a key or a double-click, which have no disabled entry to carry the reason) the status line says why.
    /// </summary>
    internal Task ExecuteRowCommandAsync(string id, bool explain = false)
    {
        if (!RowsAllowed(Selected)) return Task.CompletedTask;
        // Continue here still explains why a finished or skipped row cannot be resumed.
        if (id == TaggingCommands.ContinueHere && StartTagging != null && CanChange && Lead is { Item.State: not TagQueueState.Open })
        {
            ShowStatus(Texts.T("tagging.page.continue.notOpen"));
            return Task.CompletedTask;
        }
        if (id is TaggingCommands.GroupNew or TaggingCommands.GroupRemove || id.StartsWith(TaggingCommands.GroupPrefix, StringComparison.Ordinal))
        {
            if (SelectedCount == 0 || !CanChange) return Task.CompletedTask;
            if (id == TaggingCommands.GroupNew) return CreateGroupDialogAsync();
            if (id == TaggingCommands.GroupRemove) return AssignSelectionToGroupAsync(null);
            string groupId = id[TaggingCommands.GroupPrefix.Length..];
            return Queue.Group(groupId) != null ? AssignSelectionToGroupAsync(groupId) : Task.CompletedTask;
        }
        if (!CanRowCommand(id) || Lead is not { } lead)
        {
            if (explain && !_queueWork.Ended && TaggingRowCommands.Evaluate(id, CommandContext()).Reason is { Length: > 0 } reason) ShowStatus(reason);
            return Task.CompletedTask;
        }
        IReadOnlyList<TaggingQueueRow> selected = Selected;
        TagQueueKey[] keys = selected.Select(row => row.Key).ToArray();
        return id switch
        {
            TaggingCommands.ContinueHere => StartAsync(lead.Key),
            TaggingCommands.Tag or TaggingCommands.TagTogether => TagSelectionAsync(),
            TaggingCommands.ApplyStamp => ApplyStampToSelectionAsync(),
            TaggingCommands.MarkDone => MarkSelectionDoneAsync(keys),
            TaggingCommands.MarkOpen => AfterAsync(_queueWork.SetStatesAsync(keys, TagQueueState.Open)),
            TaggingCommands.MarkSkipped => AfterAsync(_queueWork.SetStatesAsync(keys, TagQueueState.Skipped)),
            TaggingCommands.OpenGallery => OpenGalleryAsync(selected, lead),
            TaggingCommands.FindSimilar => Leaving(FindSimilar, Effective(lead.Item)),
            TaggingCommands.ShowInThread => Leaving(ShowInThread, lead.Item),
            TaggingCommands.ShowInMedia => Leaving(ShowInMedia, lead.Item),
            TaggingCommands.ShowInFolder => Leaving(ShowInFolder, lead.Item),
            TaggingCommands.CopyPath => Leaving(CopyPath, lead.Item),
            TaggingCommands.CopyFileName => MenuClipboard.CopyAsync(this, SelectionFileNames(selected), ShowStatus),
            TaggingCommands.MoveUp => AfterAsync(_queueWork.MoveAsync(lead.Key, Filter, -1, _effectiveScope), select: lead.Key),
            TaggingCommands.MoveDown => AfterAsync(_queueWork.MoveAsync(lead.Key, Filter, 1, _effectiveScope), select: lead.Key),
            TaggingCommands.MoveFirst => AfterAsync(_queueWork.MoveToEdgeAsync(lead.Key, toEnd: false), select: lead.Key),
            TaggingCommands.MoveLast => AfterAsync(_queueWork.MoveToEdgeAsync(lead.Key, toEnd: true), select: lead.Key),
            TaggingCommands.Remove => AfterAsync(_queueWork.RemoveAsync(keys), select: RowAfter(selected)?.Key),
            _ => Task.CompletedTask
        };
    }

    private bool _selectionChecklistOpen;

    private async Task MarkSelectionDoneAsync(TagQueueKey[] keys)
    {
        if (_selectionChecklistOpen) return;

        TagQueueSnapshot queue = Queue;
        TagQueueItem[] toCheck = keys.Select(queue.IndexOf)
            .Where(index => index >= 0)
            .Select(index => queue.Items[index])
            .Where(item => item.State != TagQueueState.Done && queue.ChecklistFor(item.GroupId).Count > 0)
            .ToArray();

        int needsConfirmation = 0;
        if (toCheck.Length > 0)
        {
            PrivateTagLoadSnapshot? loaded = TagServices?.Load();
            PrivateTagStoreSnapshot? snapshot = loaded is { State: PrivateTagLoadState.Ready } ? loaded.Snapshot : null;
            needsConfirmation = toCheck.Count(item => !TagQueueActions.ChecklistSatisfied(
                snapshot, MediaTagSubjects.Of(EntryOf(item)), queue.ChecklistFor(item.GroupId)));
        }

        if (needsConfirmation > 0)
        {
            if (TopLevel.GetTopLevel(this) is not Window owner)
            {
                ShowStatus(Texts.T("tagging.checklist.batch", needsConfirmation));
                return;
            }

            var scope = (_selectedGroupId, _ungroupedSelected, Filter, Scope);
            _selectionChecklistOpen = true;
            try
            {
                bool accepted = await DialogPrompt.ConfirmAsync(owner, Texts.T("tagging.checklist.title"),
                    Texts.T("tagging.checklist.batch", needsConfirmation), Texts.T("tagging.checklist.bypass"),
                    Texts.T("queue.ask.no"), danger: false, automationId: "tagging.checklist.batch");
                if (!accepted || !CanChange) return;
                if (await _queueWork.RefreshAsync())
                {
                    Show();
                    return;
                }
                if (scope != (_selectedGroupId, _ungroupedSelected, Filter, Scope)
                    || Queue.Revision != queue.Revision || !keys.SequenceEqual(Selected.Select(row => row.Key))) return;
            }
            finally { _selectionChecklistOpen = false; }
        }

        await AfterAsync(_queueWork.SetStatesAsync(keys, TagQueueState.Done));
    }

    private static Task Leaving(Func<TagQueueItem, Task>? action, TagQueueItem item) => action == null ? Task.CompletedTask : action(item);

    // One selected entry opens the gallery over everything shown (the way into a browse), several open it over exactly the selection.
    private Task OpenGalleryAsync(IReadOnlyList<TaggingQueueRow> selected, TaggingQueueRow lead)
    {
        if (OpenGallery is not { } open) return Task.CompletedTask;
        TagQueueItem[] window = (selected.Count > 1 ? selected : _rows).Select(row => Effective(row.Item)).ToArray();
        int start = Array.FindIndex(window, item => item.Key == Effective(lead.Item).Key);
        return start < 0 ? Task.CompletedTask : open(window, start);
    }

    // The row after the last removed one (else the one before the first) keeps the keyboard where the user was.
    private TaggingQueueRow? RowAfter(IReadOnlyList<TaggingQueueRow> removed)
    {
        if (removed.Count == 0) return null;
        HashSet<TagQueueKey> gone = removed.Select(row => row.Key).ToHashSet();
        return _rows.FirstOrDefault(row => row.Index > removed[^1].Index && !gone.Contains(row.Key))
            ?? _rows.LastOrDefault(row => row.Index < removed[0].Index);
    }

    // List keys come from the catalog (rebindable, listed in the shortcut editor). The list itself keeps arrows, Home/End and
    // type-ahead; a key that matches a command is consumed even when the command does not apply right now.
    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _tagPopover?.IsOpen == true || _queueWork.Ended || ShortcutService.IsCapturing
            || !MainWindow.IsListCommandSource(e.Source, ActiveList)) return;
        if (OpenListMenu != null || OpenSelectionMenu != null) return;
        // Esc (fixed) dismisses any open local popover or confirmation before clearing a selection; without one the key is left to the window.
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            if (DismissStampByEscape() || TryDismissClearQuestion()) { e.Handled = true; return; }
            if (SelectedCount > 0)
            {
                e.Handled = true;
                ClearSelection();
                return;
            }
        }
        // R: "Rate and tag…" on the entry the key came from (or the selection), as on the media page; before, the key did nothing on this page.
        if (ShortcutService.Current.Matches(e, "media.rating.edit", "tagging"))
        {
            e.Handled = true;
            ListBoxItem? item = ResultItem(e.Source);
            if (item?.DataContext is TaggingQueueRow row && !ActiveList.Selection.SelectedItems.Contains(row)) ActiveList.SelectedItem = row;
            OpenActions.Start(() => RateAndTagByKeyAsync(item), "tagging.list.rateAndTag");
            return;
        }
        if ((ItemActivation.IsPrimaryKey(e) || ShortcutService.Current.Matches(e, TaggingCommands.OpenGallery, "tagging"))
            && !ShortcutService.Current.Matches(e, TaggingCommands.ContinueHere, "tagging")
            && ItemActivation.ItemAt<TaggingQueueRow>(e.Source, ActiveList) is { } galleryRow)
        {
            e.Handled = true;
            OpenActions.Start(() => OpenRowGalleryAsync(galleryRow), "tagging.row.gallery");
            return;
        }
        foreach (string id in TaggingCommands.All)
        {
            if (!ShortcutService.Current.Matches(e, id, "tagging")) continue;
            e.Handled = true;
            // The Tag key over several entries is "Tag together…" (the entry of one medium is off for a selection).
            string command = id == TaggingCommands.Tag && Selected.Count > 1 ? TaggingCommands.TagTogether : id;
            if (id == TaggingCommands.ContinueHere && ResultItem(e.Source)?.DataContext is TaggingQueueRow focused)
            {
                if (!CanChange || StartTagging == null) ShowStatus(Texts.T("tagging.menu.reason.busy"));
                else if (focused.Item.State == TagQueueState.Open)
                    OpenActions.Start(() => StartAsync(focused.Key), "tagging.list.key");
                else ShowStatus(Texts.T("tagging.page.continue.notOpen"));
            }
            else OpenActions.Start(() => ExecuteRowCommandAsync(command, explain: true), "tagging.list.key");
            return;
        }
        // The sidebar's running video: the speed keys act on it (a click on its play button returns the focus to the list).
        if (StageVideoKeys.TryRoute(e, _panelVideo, MediaPanelKeys.TaggingClaims)) return;
        if (TryPanelDecisionKey(e, PanelCursor(), restrictSelection: true)) return;
        // Claim only plain Space on a focused item, after all configurable shortcuts.
        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None && ResultItem(e.Source) is { IsFocused: true } result)
        {
            if (MeowChan.Desktop.MediaActions.MediaMenuPresenter.IsContextKey(e)
                || CommandBindings.RouteVisibleActions(this, e)) return;
            _spaceRow = result;
            e.Handled = true;
        }
    }

    private ListBoxItem? ResultItem(object? source) =>
        (source as Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>()
            .FirstOrDefault(candidate => ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(candidate), ActiveList));

    private void OnPanelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _tagBusy || ShortcutService.IsCapturing || _taggingPanel is not { } panel
            || panel.IsInlineTagSource(e.Source) || CommandRouter.IsNativeInput(e.Source, e.Key)) return;
        if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Escape or Key.Up or Key.Down)
        {
            e.Handled = true;
            FocusContent(_panelRow?.Key);
            if (e.Key != Key.Escape && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Control row)
                row.RaiseEvent(new KeyEventArgs
                {
                    RoutedEvent = KeyDownEvent,
                    Key = e.Key, KeyModifiers = e.KeyModifiers, PhysicalKey = e.PhysicalKey, KeyDeviceType = e.KeyDeviceType,
                    KeySymbol = e.KeySymbol, KeyText = e.KeyText, AlternateKeyText = e.AlternateKeyText,
                    ConsumedModifiers = e.ConsumedModifiers, PlatformKeyInfo = e.PlatformKeyInfo
                });
            return;
        }
        if (e.Key == Key.Enter && (ReferenceEquals(e.Source, panel) || ReferenceEquals(e.Source, panel.Frame)))
        {
            e.Handled = true;
            OpenPanelGallery();
            return;
        }
        if (ShortcutService.Current.Matches(e, "media.rating.edit", "tagging"))
        {
            e.Handled = true;
            OpenActions.Start(panel.EditTagsFromShortcutAsync, "tagging.panel.tags");
            return;
        }
        if (ShortcutService.Current.Matches(e, TaggingCommands.FindSimilar, "tagging"))
        {
            e.Handled = true;
            FindSimilarForPanelRow(_panelRow);
            return;
        }
        if (StageVideoKeys.TryRoute(e, _panelVideo, MediaPanelKeys.TaggingClaims)) return;
        TryPanelDecisionKey(e, _panelRow, restrictSelection: false);
    }

    private void FindSimilarForPanelRow(TaggingQueueRow? row)
    {
        if (_queueWork.Ended || row == null || !RowsAllowed([row])) return;
        (bool available, string? reason) = PhotoSimilarityMenu.Evaluate(EntryOf(row.Item), several: false, wired: FindSimilar != null);
        if (available) OpenActions.Start(() => Leaving(FindSimilar, Effective(row.Item)), "tagging.panel.similar");
        else if (!string.IsNullOrWhiteSpace(reason)) ShowStatus(reason);
    }

    private static readonly string[] PanelDecisionCommands = [.. GalleryShortcutScheme.FavoriteKeyIds, "media.rating.clear",
        .. Enumerable.Range(1, 5).Select(number => "media.rating.set-" + number)];

    private (bool Favorite, int? Rating, string? Description) DecisionOf(TagQueueItem item)
    {
        if (_userData is not { } data) return default;
        MediaLibraryEntry entry = EntryOf(item);
        bool favorite = data.FavoritesAvailable && data.IsFavorite(entry);
        int? rating = data.RatingsAvailable ? data.RatingOf(entry) : null;
        string description = ReaderMediaSidebarRules.HeaderText(favorite ? Texts.T("media.badge.favorite") : string.Empty,
            rating is int value ? Texts.T("media.badge.rating", value) : string.Empty, string.Empty);
        return (favorite, rating, description.Length > 0 ? description : null);
    }

    private bool TryPanelDecisionKey(KeyEventArgs e, TaggingQueueRow? row, bool restrictSelection)
    {
        string? id = PanelDecisionCommands.FirstOrDefault(command => ShortcutService.Current.Matches(e, command, "tagging"));
        if (id == null) return false;
        e.Handled = true;
        if (restrictSelection && SelectedCount > 1)
        {
            ShowStatus(Texts.T("tagging.page.panel.multi", Shortcut("media.rating.edit")));
            return true;
        }
        if (GalleryShortcutScheme.FavoriteKeyIds.Contains(id))
        {
            _panelFavoriteKey.Observe(this);
            if (_panelFavoriteKey.IsRepeat(e.Key)) return true;
        }
        if (row != null) OpenActions.Start(() => WritePanelDecisionAsync(id, row), "tagging.panel.decision");
        return true;
    }

    private async Task WritePanelDecisionAsync(string id, TaggingQueueRow row, Func<bool>? targetCurrent = null)
    {
        if (_tagBusy || _panelWriting || ExecutePanelDecisionAsync is not { } execute || _queueWork.Ended) return;
        MediaLibraryEntry entry = EntryOf(row.Item);
        MediaLibraryUserData? data = _userData;
        if (MediaLibraryFilterEngine.AssetKey(entry) == null || data == null) return;
        bool available = GalleryShortcutScheme.FavoriteKeyIds.Contains(id) ? data.FavoritesAvailable
            : id.StartsWith("media.label.", StringComparison.Ordinal) ? data.LabelSource != null : data.RatingsAvailable;
        if (!available || targetCurrent?.Invoke() == false) return;
        if (_panelRow?.Key == row.Key && _panelFileAvailable != true) return;
        _panelWriting = true;
        try
        {
            await execute(id, entry, () => !_queueWork.Ended && RowForPanel(row.Key) != null && targetCurrent?.Invoke() != false);
        }
        finally
        {
            _panelWriting = false;
            if (!_queueWork.Ended)
            {
                if (_viewMode == TaggingViewMode.Grid) RefreshGridDecisions();
                else Show();
            }
        }
    }

    private void RefreshPanelActions()
    {
        if (_taggingPanel is not { } panel || _panelRow is not { } row) return;
        MediaLibraryEntry entry = EntryOf(row.Item);
        MediaLibraryEntryState state = MediaLibraryEntryState.Of(entry, _userData ?? MediaLibraryUserData.Unavailable);
        bool Current() => !_queueWork.Ended && !_tagBusy && _panelFileAvailable == true && !_panelWriting && IsPanelShown;
        bool Writable() => Current() && ExecutePanelDecisionAsync != null;
        panel.Open.IsEnabled = OpenGallery != null && Current();
        panel.ConfigureFavorite(() => Writable() && state.Favorite != MediaLibraryFlag.Unknown,
            () => state.Favorite == MediaLibraryFlag.Yes, () => WritePanelDecisionAsync("favorites.toggle", row));
        panel.ConfigureRating(() => Writable() && state.RatingKnown, () => state.UserRating,
            value => WritePanelDecisionAsync(value is int stars ? "media.rating.set-" + stars : "media.rating.clear", row));
        string? blocked = PanelTagBlocked(entry);
        panel.SetTags(state.CanEditMediaTags ? state.MediaTags : null, blocked);
        bool TargetCurrent() => !_queueWork.Ended && IsPanelShown && _panelFileAvailable == true
            && _panelRow?.Key == row.Key && (PendingPanelCursorKey ?? row.Key) == row.Key && RowsAllowed([row]);
        panel.SetSectionTagTarget(TargetCurrent, state.LabelKnown ? state.Label : null);
        RefreshTaggingPost(panel);
        panel.ConfigureColorLabel(() => Writable() && TargetCurrent(), state.LabelKnown, state.Label,
            value => WritePanelDecisionAsync(value == null ? "media.label.clear" : MediaLabelText.CommandId(value), row, TargetCurrent));
        TagQueueGroup? stampGroup = _queueWork.ActiveGroup;
        panel.SetBottomTagTarget(blocked == null ? MediaTagSubjects.Of(entry) : null, TagServices, () =>
        {
            var context = TagContextFor(row, selection: false);
            return (TagPopoverOptions?.Invoke(context) ?? QuickTagPopoverOptions.Defaults(context)) with
            { ReadSourceTags = ReadBooruCatalog, Stamp = _queueWork.StampForGroup(stampGroup) };
        }, TargetCurrent, () => { if (!_queueWork.Ended) Show(keepScroll: true); }, stampGroup,
            stamp => _queueWork.IsInlineStampCurrent(stampGroup, stamp));
        panel.SetBottomActions(new(
            Location: UsePanelSourceLinkAsync != null && entry.SourceKind == MediaSourceKind.Imageboard
                ? () => UsePanelSourceLinkAsync(row.Item, false, TargetCurrent) : null,
            Post: entry.PostId != null && ShowInThread is { } post
                ? () => TargetCurrent() ? post(row.Item) : Task.CompletedTask : null,
            Folder: ShowInFolder is { } folder ? () => TargetCurrent() ? folder(row.Item) : Task.CompletedTask : null,
            CopyLink: UsePanelSourceLinkAsync != null && entry.SourceKind == MediaSourceKind.Imageboard
                ? () => UsePanelSourceLinkAsync(row.Item, true, TargetCurrent) : null), entry.PostId ?? entry.BooruPostId);
    }

    private string? PanelTagBlocked(MediaLibraryEntry entry)
    {
        if (entry.LocalSlot == null && (entry.BooruPostId != null || BooruMediaIdentity.IsBooruThread(entry.Thread)))
            return Texts.T("booru.media.tags.unavailable");
        if (_panelFileAvailable != true)
            return _panelFileAvailable == false ? MediaMenuReasons.NotSaved : Texts.T("reader.sidebar.loading");
        MediaLibraryEntryState state = MediaLibraryEntryState.Of(entry, _userData ?? MediaLibraryUserData.Unavailable);
        bool awaitingBoundKey = entry is { SourceKind: MediaSourceKind.Imageboard, PostId: not null,
            Position: not null, AttachmentRevisionKey: null, LocalSlot: null };
        if (!state.TagsKnown || awaitingBoundKey) return Texts.T("reader.sidebar.loading");
        if (!state.CanEditMediaTags) return Texts.T("tags.media.unsupported");
        return TagServices == null ? MediaMenuReasons.Unavailable : null;
    }

    private void OpenPanelGallery() => OpenActions.Start(OpenPanelGalleryAsync, "tagging.panel.gallery");

    private async Task OpenPanelGalleryAsync()
    {
        if (_tagBusy || _panelOpening || _panelFileAvailable != true || _panelRow is not { } row || !RowsAllowed([row])
            || OpenGallery is not { } open) return;
        int index = PanelIndex(row.Key);
        if (index < 0) return;
        _panelOpening = true;
        try { await open(_rows.Select(candidate => Effective(candidate.Item)).ToArray(), index); }
        finally { _panelOpening = false; }
    }

    private void OnResultSpaceUp(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space) return;
        ListBoxItem? pressed = _spaceRow;
        _spaceRow = null;
        if (e.Handled || _tagPopover?.IsOpen == true || pressed == null || e.KeyModifiers != KeyModifiers.None || !pressed.IsFocused
            || ShortcutService.IsCapturing || !ReferenceEquals(ResultItem(e.Source), pressed)
            || !MainWindow.IsListCommandSource(e.Source, ActiveList)) return;

        int index = ActiveList.IndexFromContainer(pressed);
        if (index < 0) return;
        e.Handled = true;
        if (ActiveList.Selection.IsSelected(index)) ActiveList.Selection.Deselect(index);
        else ActiveList.Selection.Select(index);
    }

    /// <summary>Starts in the visible scope, optionally at the exact entry the user picked.</summary>
    internal async Task StartAsync(TagQueueKey? key)
    {
        if (StartTagging is not { } start || !CanChange) return;
        int scopeRevision = FocusWalkScopeRevision;
        TaggingWalkScope walk = new(_selectedGroupId, _ungroupedSelected, _visibleOpenScope, key) { RequireStart = key != null };
        if (key is { } selected)
        {
            if (walk.OpenIndexOf(Queue, selected) < 0) { ShowStatus(NoOpenInView); return; }
            Task<bool> moved = _queueWork.SetOpenCursorAsync(selected, walk.Includes);
            UpdateActions();
            bool done = await moved;
            if (_queueWork.Ended) return;
            Show(keepScroll: true);
            if (!done) { ShowStatus(_queueWork.Status); return; }
            if (scopeRevision != FocusWalkScopeRevision) return;
            TaggingWalkScope current = new(_selectedGroupId, _ungroupedSelected, _visibleOpenScope, selected);
            if (current.OpenIndexOf(Queue, selected) < 0) { ShowStatus(NoOpenInView); return; }
        }
        else
        {
            if (TaggingQueueView.Resume(Queue, _selectedGroupId, _ungroupedSelected, _visibleOpenScope) is not { } position)
            {
                ShowStatus(NoOpenInView);
                return;
            }
            walk = walk with { Start = Queue.Items[position].Key };
        }
        await start(walk);
    }

    internal Task ClearFinishedAsync() => AfterAsync(_queueWork.ClearFinishedAsync());

    private void AskClear()
    {
        if (_queueWork.Ended || _queueWork.Busy) return;
        _clearResetsDamagedQueue = _queueWork.LoadError != null;
        RefreshClearQuestionText();
        WorkViewGate.Apply(_clearConfirm, _workView, stateVisible: true);
        if (!_clearNo.Focus())
        {
            // The host may still be laying out the newly opened page.
            UpdateLayout();
            _clearNo.Focus();
        }
    }

    private void RefreshClearQuestionText()
    {
        _clearQuestion.Text = _clearResetsDamagedQueue ? Texts.T("tagging.page.reset.ask")
            : Texts.T("tagging.page.clear.ask", _queueWork.Queue.Count);
        _clearYes.Content = Texts.T(_clearResetsDamagedQueue ? "tagging.page.reset.yes" : "tagging.page.clear.yes");
    }

    private void CloseClearQuestion(bool focusClear)
    {
        WorkViewGate.Apply(_clearConfirm, _workView, stateVisible: false);
        if (!focusClear) return;
        if (!_clear.IsEffectivelyVisible || !_clear.Focus()) FocusContent();
    }

    internal bool TryDismissClearQuestion()
    {
        if (!_clearConfirm.IsEffectivelyVisible) return false;
        CloseClearQuestion(focusClear: true);
        return true;
    }

    private async Task ClearAllAsync()
    {
        if (!ClearQuestionOpen) return;
        bool resetDamaged = _clearResetsDamagedQueue;
        CloseClearQuestion(focusClear: false);
        await AfterAsync(_queueWork.ClearAllAsync(resetDamaged));
        if (!resetDamaged && _queueWork.LoadError != null && IsEffectivelyVisible) AskClear();
        else FocusContent();
    }

    /// <summary>Waits for one controller command, then shows the queue it committed (or kept) and the sentence it left.</summary>
    private async Task AfterAsync(Task<bool> command, TagQueueKey? select = null)
    {
        bool hadFocus = ActiveList.IsKeyboardFocusWithin || _selectionBar.IsKeyboardFocusWithin || _selMore.IsFocused;
        UpdateActions();
        bool done = await command;
        if (_queueWork.Ended) return;
        Show();
        ShowStatus(_queueWork.Status);
        if (done && select is { } key) SelectOnly(key, hadFocus);
        else if (hadFocus && !ActiveList.IsKeyboardFocusWithin) FocusContent();
    }

    // The entry to show selected once the list holds it (the page was built or is still loading when the request comes).
    private TagQueueKey? _pendingSelect;

    /// <summary>
    /// Marks the return row when it is visible. The current filters and any surviving selection stay in place when the target is hidden.
    /// Before the queue is loaded the request waits for it. False when the page has ended.
    /// </summary>
    internal bool SelectKey(TagQueueKey key)
    {
        if (_queueWork.Ended) return false;
        _pendingSelect = key;
        Refresh();
        ApplyPendingSelect();
        return true;
    }

    private void ApplyPendingSelect()
    {
        if (_pendingSelect is not { } key || _queueWork.Ended || !_queueWork.Loaded) return;
        _pendingSelect = null;
        SelectOnly(key, focus: false);
        // The list is laid out after this turn (the page may just have become the shown one): scroll and focus then.
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!_queueWork.Ended && IsEffectivelyVisible) FocusContent(key);
        }, Avalonia.Threading.DispatcherPriority.Input);
    }

    private void SelectOnly(TagQueueKey key, bool focus)
    {
        if (_rows.FirstOrDefault(row => row.Key == key) is not { } row) return;
        ActiveList.SelectedItems?.Clear();
        ActiveList.SelectedItem = row;
        ActiveList.ScrollIntoView(row);
        if (focus && ActiveList.ContainerFromItem(row) is Control container) container.Focus();
    }
}
