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
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Tags;

namespace MeowChan;

// Own thread tags in the reader: one inline bar, like reader find. The bar always shows the
// currently open thread; it has no modal state to drain and never selects or navigates.
// Unlike reader find it stays open across thread changes until the user closes it.
public partial class ArchivePage
{
    private Func<PrivateTagLoadSnapshot>? _loadPrivateTags;
    private Func<string, CancellationToken, Task<PrivateTagCommit>>? _definePrivateTag;
    private Func<TagId, ResourceId, bool, CancellationToken, Task<PrivateTagCommit>>? _setThreadTag;
    private PrivateTagStoreSnapshot? _privateTags;
    private Dictionary<ResourceId, string[]> _threadTagNames = new();
    private bool _privateTagBusy;
    private string? _privateTagMessage;
    private ResourceId? _tagBarThread;
    // The user's explicit choice. The bar hides while no thread is open and returns with the next one,
    // so several threads can be tagged in a row; it never takes focus when it returns.
    private bool _tagBarWanted;
    private (ResourceId Thread, long Revision, int SlashCount, IReadOnlyList<PrivateTagName> Names)? _tagSuggestions;
    private (ResourceId Thread, long Revision, bool CanEdit, string? Message, string Language, int SlashCount, int QuickCount, string? Undo, int Kind)? _tagBarRendered;
    // The inline undo of the last removed tag; it follows the shown thread and is gone when the bar closes.
    private readonly ReaderTagUndoState _tagUndo = new();
    private int _readerTagQuickLimit = ReaderTagQuickSuggestions.DefaultLimit;
    /// <summary>The setting <c>ReaderTagQuickSuggestionLimit</c>: how many frequently used own tags the bar offers (0 turns them off).</summary>
    internal int ReaderTagQuickSuggestionLimitPreference
    {
        get => _readerTagQuickLimit;
        set
        {
            int limit = ReaderTagQuickSuggestions.Clamp(value);
            if (_readerTagQuickLimit == limit) return;
            _readerTagQuickLimit = limit;
            _tagBarRendered = null;
            UpdatePrivateTagActions();
        }
    }
    private int _slashTagSuggestionCount = SlashTagSuggestions.DefaultSuggestionCount;
    internal int SlashTagSuggestionCountPreference
    {
        get => _slashTagSuggestionCount;
        set
        {
            int count = Math.Clamp(value, SlashTagSuggestions.MinimumSuggestionCount, SlashTagSuggestions.MaximumSuggestionCount);
            if (_slashTagSuggestionCount == count) return;
            _slashTagSuggestionCount = count;
            _tagSuggestions = null;
            _tagBarRendered = null;
            UpdatePrivateTagActions();
        }
    }

    internal Task PrivateTagTask { get; private set; } = Task.CompletedTask;
    // Danbooru source tags offered below the own tags; read again each time the bar is opened.
    private readonly SourceTagSuggestions _sourceTagSuggestions = new();
    internal SourceTagSuggestions SourceTagSuggestions => _sourceTagSuggestions;

    internal void AttachPrivateTags(DesktopSessionHost host)
    {
        _loadPrivateTags = host.GetPublishedPrivateTagSnapshot;
        _definePrivateTag = host.DefinePrivateTagAsync;
        _setThreadTag = host.SetThreadTagAsync;
        _sourceTagSuggestions.Read = host.ReadBooruCatalog;
        AttachMediaSelectionTags(host);
        _renamePrivateTag = host.RenamePrivateTagAsync;
        _deletePrivateTag = host.DeletePrivateTagAsync;
        _deletePrivateTags = host.DeletePrivateTagsAsync;
        _inspectLocalTagOrphans = host.InspectLocalMediaTagOrphansAsync;
        _removeLocalTagOrphans = host.RemoveLocalMediaTagAssignmentsAsync;
        _tagMergeCommands = new TagMergeCommands(host.MergePrivateTagsAsync, host.UndoPrivateTagMergeAsync,
            host.AddPrivateTagAliasAsync, host.RemovePrivateTagAliasAsync);
        _tagParentCommands = new TagParentCommands(host.AddPrivateTagParentAsync, host.RemovePrivateTagParentAsync);
        ReloadPrivateTags();
    }

    private void InitializePrivateTags()
    {
        // One local tunnel registration, before native Button.Enter click handling.
        ReaderTagBar.AddHandler(KeyDownEvent, OnTagBarKeyDown, RoutingStrategies.Tunnel);
        // Own tags as suggestions while typing; the tags of the open thread are not offered again.
        ReaderTagInput.TextChanged += (_, _) => UpdateTagAddEmphasis();
        ReaderTagKindBox.SelectionChanged += (_, _) => { _tagBarRendered = null; };
        ReaderTagClose.Click += (_, _) => CloseTagBar(restoreFocus: true);
        ReaderTagUndo.Click += OnUndoThreadTagRemoval;
        TagSuggestionInput.Attach(ReaderTagInput, () => CanEditThreadTags ? _privateTags : null,
            () => _thread == null || _privateTags == null ? new HashSet<TagId>()
                : _privateTags.TagsOf(_thread.Summary.Id).Select(tag => tag.Id).ToHashSet(),
            () => OnAddThreadTag(ReaderTagInput, new RoutedEventArgs()), _sourceTagSuggestions);
        // The tag column sorts by the sorted tag names, threads without tags last.
        ArchiveThreadTable.Columns[Array.IndexOf(ThreadColumnKeys, "tags")].CustomSortComparer = ArchiveThreadRow.TagColumnComparer.Instance;
        LocalizePrivateTags();
    }

    internal bool IsTagBarSource(object? source) => source is Visual visual
        && visual.GetSelfAndVisualAncestors().Contains(ReaderTagBar);

    private bool CanEditThreadTags => _available && !_ended && !_privateTagBusy && _privateTags != null
        && _definePrivateTag != null && _setThreadTag != null && _thread != null;

    // The published host view is a volatile read; it never touches the disk on the UI thread.
    private void ReloadPrivateTags()
    {
        if (_ended || _loadPrivateTags == null) return;
        PrivateTagLoadSnapshot loaded = _loadPrivateTags();
        AdoptPrivateTags(loaded.State == PrivateTagLoadState.Ready ? loaded.Snapshot : null);
    }

    private void AdoptPrivateTags(PrivateTagStoreSnapshot? snapshot)
    {
        if (ReferenceEquals(snapshot, _privateTags)) return;
        _privateTags = snapshot;
        Dictionary<ResourceId, string[]> names = new();
        if (snapshot != null)
        {
            // Vocabulary order, independent of the order in which a thread was tagged.
            Dictionary<TagId, int> order = new();
            for (int index = 0; index < snapshot.Tags.Count; index++) order[snapshot.Tags[index].Id] = index;
            foreach (var group in snapshot.ThreadAssignments.GroupBy(item => item.Thread))
                names[group.Key] = group.Select(item => order[item.TagId]).Order()
                    .Select(index => snapshot.Tags[index].Name.Display).ToArray();
        }
        _threadTagNames = names;
        // Every change of the published tag view reaches the shown rows (list line and table column) in place:
        // no list reload, so selection and scroll position stay. An unreadable store clears them.
        RefreshThreadTagRows(ArchiveVisibleRows);
        OnPrivateTagsChangedForFilter();
        RefreshMediaSidebarDecisions();
    }

    private void RefreshThreadTagRows(IEnumerable<ArchiveThreadRow> rows)
    {
        bool available = _privateTags != null;
        foreach (ArchiveThreadRow row in rows) row.SetTags(_threadTagNames.GetValueOrDefault(row.Summary.Id), available);
    }

    // An older acknowledgement must not hide a newer committed state.
    private void AdoptPrivateTagCommit(PrivateTagCommit commit)
    {
        if (_privateTags == null || commit.Snapshot.Revision >= _privateTags.Revision) AdoptPrivateTags(commit.Snapshot);
    }

    private void ConfigurePrivateTagRows(IEnumerable<ArchiveThreadRow> rows)
    {
        ReloadPrivateTags();
        RefreshThreadTagRows(rows);
    }

    private void UpdatePrivateTagActions()
    {
        if (_ended) return;
        // A volatile read of the published view; a store that became unreadable must not keep showing its tags.
        ReloadPrivateTags();
        UpdateTagManagerActions();
        Button open = ReaderTagsOpen;
        StackPanel bar = ReaderTagBar;
        ResourceId? id = _thread?.Summary.Id;
        _tagUndo.Follow(id);
        int count = id == null ? 0 : _threadTagNames.GetValueOrDefault(id)?.Length ?? 0;
        string label = count > 0 ? Texts.T("tags.openCount", count) : Texts.T("tags.open");
        if (!Equals(open.Content, label)) open.Content = label;
        AutomationProperties.SetName(open, label);
        open.IsEnabled = id != null && !IsReaderDialogOpen;
        bool show = _tagBarWanted && id != null;
        if (bar.IsVisible != show)
        {
            bar.IsVisible = show;
            if (!show) _tagBarRendered = null;
        }
        if (show) RenderTagBar();
    }

    private void OnOpenThreadTags(object? sender, RoutedEventArgs e)
    {
        if (_ended || IsReaderDialogOpen || _thread == null) return;
        if (_tagBarWanted) { CloseTagBar(restoreFocus: true); return; }
        ShowThreadTags();
    }

    private void ShowThreadTags()
    {
        ReloadPrivateTags();
        _tagBarWanted = true;
        _sourceTagSuggestions.Load();
        ReaderTagBar.IsVisible = true;
        RenderTagBar();
        // Opening is explicit, so it may take focus; later updates never do.
        if (CanEditThreadTags) ReaderTagInput.Focus();
    }

    private bool ShowsThreadTags(ResourceId id) => _thread?.Summary.Id == id && ReaderTagBar.IsEffectivelyVisible;

    // A different target always opens its tags, even if the previous thread's tag bar was visible.
    internal async Task OpenThreadTagsAsync(ResourceId id)
    {
        if (_ended || IsReaderDialogOpen) return;
        if (ShowsThreadTags(id))
        {
            CloseTagBar(restoreFocus: true);
            return;
        }
        if (_thread?.Summary.Id != id)
        {
            await LoadThreadAsync(id);
            if (_ended || _thread?.Summary.Id != id) return;
        }
        if (!_showReader)
        {
            _showReader = true;
            UpdateLayoutMode();
        }
        if (!_tagBarWanted) ShowThreadTags();
        // The closing menu hands focus back to the list afterwards; ask again once it has settled.
        Dispatcher.UIThread.Post(() =>
        {
            if (!_ended && ShowsThreadTags(id) && CanEditThreadTags) ReaderTagInput.Focus();
        }, DispatcherPriority.Input);
    }

    /// <summary>The thread the Tags shortcut acts on: the thread read in the large reader, otherwise the one selected
    /// thread (a batch has no Tags entry in the menu either); with no row of the list selected, the thread the reader shows
    /// (a jump can open one the list does not hold). Null while the page cannot act.</summary>
    internal ResourceId? ThreadTagsShortcutTarget => _ended || !_available || _busy || IsReaderDialogOpen ? null
        : _largeReader ? _thread?.Summary.Id
        : FrozenArchiveSelection() switch { { Length: 1 } single => single[0], { Length: 0 } when _showReader => _thread?.Summary.Id, _ => null };

    internal void OpenThreadTagsByShortcut()
    {
        if (ThreadTagsShortcutTarget is ResourceId id) OpenActions.Start(() => OpenThreadTagsAsync(id), "archive.threadTags.open");
    }

    private void CloseTagBar(bool restoreFocus = false)
    {
        ReaderTagInput.Dismiss();
        _tagBarWanted = false;
        ReaderTagBar.IsVisible = false;
        _privateTagMessage = null;
        _tagUndo.Clear();
        _tagBarRendered = null;
        if (restoreFocus) FocusSelectedPostOrList();
    }

    private bool TryDismissThreadTags(object? source)
    {
        if (!ReaderTagBar.IsVisible || !IsTagBarSource(source)) return false;
        if (ReaderTagInput.IsDropDownOpen) ReaderTagInput.Dismiss();
        else CloseTagBar(restoreFocus: true);
        return true;
    }

    private void OnTagBarKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _ended || ShortcutService.IsCapturing || IsReaderDialogOpen
            || !ReaderTagBar.IsVisible || !IsTagBarSource(e.Source) || ReaderInputIsComposing(e.Source)) return;
        if (CommandBindings.IsTextSafeChord(e) && ShortcutService.Current.Matches(e, "thread.tags"))
        {
            e.Handled = true;
            CloseTagBar(restoreFocus: true);
            return;
        }
        if (e.KeyModifiers != KeyModifiers.None) return;
        bool inInput = e.Source is Visual source && source.GetSelfAndVisualAncestors().Contains(ReaderTagInput);
        TagFieldKey key = inInput ? TagSuggestionInput.Route(ReaderTagInput, e) : TagFieldKey.None;
        // The first Escape in the field closes its open suggestion list, the next one the bar.
        if (e.Key == Key.Escape) e.Handled = TryDismissThreadTags(e.Source);
        // Enter adds only from the text field; buttons keep their native activation. A highlighted
        // suggestion is left to the field, which accepts and then adds it.
        else if (key == TagFieldKey.CommitTyped)
        { e.Handled = true; ReaderTagInput.Dismiss(); OnAddThreadTag(sender, new RoutedEventArgs()); }
    }

    private void OnAddThreadTag(object? sender, RoutedEventArgs e)
    {
        string name = ReaderTagInput.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name)) return;
        PrivateTagTask = AddThreadTagAsync(name, clearInput: true, SelectedTagKind);
    }

    /// <summary>The kind chosen beside the input; General adds nothing, the others put their prefix before a new name.</summary>
    private ReaderTagKind SelectedTagKind => ReaderTagKindBox.SelectedIndex is >= 0 and < 5 ? (ReaderTagKind)ReaderTagKindBox.SelectedIndex : ReaderTagKind.General;

    // The Add button is the one loud action while there is something to add.
    private void UpdateTagAddEmphasis()
    {
        bool has = !string.IsNullOrWhiteSpace(ReaderTagInput.Text);
        if (ReaderTagAdd.Classes.Contains("primary") == has) return;
        if (has) ReaderTagAdd.Classes.Add("primary"); else ReaderTagAdd.Classes.Remove("primary");
    }

    // Create-or-get, then assign. Both steps are idempotent, so a repeated click cannot duplicate. One entry may name several
    // tags (TagEntryParser: spaces, quotes, commas); each goes through the alias table and is added in turn.
    private Task AddThreadTagAsync(string name, bool clearInput, ReaderTagKind kind = ReaderTagKind.General) => RunThreadTagOperationAsync(async (thread, token) =>
    {
        TagEntry entry = TagEntryParser.Parse(name, _privateTags);
        IEnumerable<string> names = TagEntryParser.IsPlain(entry, name) || entry.Invalid.Count > 0
            ? new[] { entry.Invalid.Count > 0 ? entry.Invalid[0] : name } : entry.Items.Select(item => item.Name.Display);
        foreach (string typed in names)
        {
            // A kind chosen beside the field prefixes a new name only; a name that already is an own tag (or an alias) stays itself.
            string each = _privateTags?.Resolve(typed, out _) != null ? typed : ReaderTagKinds.WithPrefix(typed, kind);
            PrivateTagCommit defined = await _definePrivateTag!(each, token);
            AdoptPrivateTagCommit(defined);
            AdoptPrivateTagCommit(await _setThreadTag!(defined.Tag, thread, true, token));
        }
    }, clearInput);

    private Task RemoveThreadTagAsync(TagId tag, string display) => RunThreadTagOperationAsync(async (thread, token) =>
    {
        AdoptPrivateTagCommit(await _setThreadTag!(tag, thread, false, token));
        // Only a removal that went through offers the undo; it belongs to the thread the tag was taken from.
        _tagUndo.Set(thread, tag, display);
    }, clearInput: false);

    // One click puts the removed tag back on the thread it was taken from; a thread change has already dropped the entry.
    private void OnUndoThreadTagRemoval(object? sender, RoutedEventArgs e)
    {
        if (!_tagUndo.IsActive || _thread?.Summary.Id != _tagUndo.Thread) return;
        TagId tag = _tagUndo.Tag!.Value;
        _tagUndo.Clear();
        PrivateTagTask = RunThreadTagOperationAsync(async (thread, token) =>
            AdoptPrivateTagCommit(await _setThreadTag!(tag, thread, true, token)), clearInput: false);
    }

    private async Task RunThreadTagOperationAsync(Func<ResourceId, CancellationToken, Task> operation, bool clearInput)
    {
        if (!CanEditThreadTags) return;
        ResourceId thread = _thread!.Summary.Id; // Frozen target: a later thread switch cannot redirect it.
        bool focusInBar = IsTagBarSource(TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement());
        _privateTagBusy = true;
        _privateTagMessage = null;
        UpdatePrivateTagActions();
        try
        {
            await operation(thread, _lifetime.Token);
            if (!_ended && clearInput && _tagBarThread == thread) ReaderTagInput.Text = string.Empty;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (PrivateTagStoreException error)
        {
            _privateTagMessage = Texts.T(error.Error switch
            {
                PrivateTagStoreError.InvalidName => "tags.error.invalidName",
                PrivateTagStoreError.CapacityExceeded => "tags.error.capacity",
                PrivateTagStoreError.TagLimitReached => "tags.error.tagLimit",
                PrivateTagStoreError.DocumentLimitReached => "tags.error.fileLimit",
                PrivateTagStoreError.StaleRevision => "tags.error.stale",
                _ => "tags.error.other"
            });
        }
        catch (Exception error)
        {
            _privateTagMessage = Texts.T("tags.error.other") + "\n" + UserFacingError.Report(error, "Saving archive tags");
        }
        finally
        {
            _privateTagBusy = false;
            if (!_ended)
            {
                UpdatePrivateTagActions();
                // The acted-on chip is gone after a rebuild; keep keyboard users inside the bar.
                if (focusInBar && ReaderTagBar.IsVisible && CanEditThreadTags)
                    ReaderTagInput.Focus();
            }
        }
    }

    // The menu of an own-tag chip of the reader's tag bar. The entries use the texts of the chip itself, the filter picker and the tag manager.
    private MeowChan.Desktop.Controls.ContextMenuBuilder? ComposeThreadTagChipMenu(string display, TagId tag)
    {
        if (_ended) return null;
        bool canEdit = CanEditThreadTags;
        string? editReason = canEdit ? null : Texts.T("menu.unavailable.target");
        bool canFilter = CanFilterArchiveByTag;
        bool canManage = CanOpenTagManager;
        return new MeowChan.Desktop.Controls.ContextMenuBuilder().Named(display)
            .Item("reader.tag.filter", Texts.T("tags.filter.includeHint"), () => _ = FilterArchiveByTagAsync(tag), canFilter,
                canFilter ? null : Texts.T("menu.unavailable.target"), icon: "filter")
            .Section()
            .Item("reader.tag.copy-name", CommandCatalog.Label("tags.copy-name"), () => _ = CopyChipTextAsync(this, display), icon: "copy")
            .Item("reader.tag.manage", Texts.T("tags.manage.open"), () => TagManagerTask = OpenTagManagerAsync(ReaderTagChips, CurrentTagScope), canManage,
                canManage ? null : Texts.T("menu.unavailable.target"), icon: "tag")
            .Section()
            .Item("reader.tag.remove", Texts.T("tags.remove", display), () => PrivateTagTask = RemoveThreadTagAsync(tag, display), canEdit, editReason,
                icon: "x", dangerous: true);
    }

    private bool CanFilterArchiveByTag => _available && !_ended && !_busy && CanRead && !IsFilenameSearchOpen && !IsReaderDialogOpen;

    /// <summary>
    /// Shows the threads that have this own tag: the tag filter becomes just this tag, and the archive searches with the rest of its draft as it stands. The
    /// large reader closes first (the list is behind it). A refused search explains itself as every search does.
    /// </summary>
    internal async Task FilterArchiveByTagAsync(TagId tag)
    {
        if (!CanFilterArchiveByTag) return;
        if (_largeReader) CloseReaderRequested?.Invoke();
        WriteTagFilterDraft(ArchiveTagFilter.OrNull(new[] { tag.Value }, Array.Empty<Guid>(), ArchiveTagMatch.All, ArchiveTagFilter.MaximumConfigurableTagsPerList));
        DraftEdited("tags");
        RenderDraftSets();
        await ApplySearchAsync();
    }

    // A thread row's menu: its own tags as a submenu that searches the archive for the one chosen (one thread only; a thread without own tags gets none).
    private void AddThreadTagFilterSubmenu(MeowChan.Desktop.Controls.ContextMenuBuilder menu, ResourceId thread)
    {
        PrivateTagDefinition[] tags = _privateTags?.TagsOf(thread).ToArray() ?? Array.Empty<PrivateTagDefinition>();
        if (tags.Length == 0) return;
        bool ready = CanFilterArchiveByTag;
        MeowChan.Desktop.Controls.ContextMenuBuilder children = new();
        foreach (PrivateTagDefinition tag in tags)
        {
            TagId id = tag.Id;
            children.Item("archive.tag-filter." + id.Value.ToString("N"), tag.Name.Display, () => _ = FilterArchiveByTagAsync(id), ready,
                ready ? null : Texts.T("archive.command.busy"), icon: "tag");
        }
        menu.Submenu("archive.filter-by-tag", Texts.T("tags.filter.label"), children.ToModel(), ready, ready ? null : Texts.T("archive.command.busy"), icon: "filter");
    }

    private IReadOnlyList<PrivateTagName> ThreadTagSuggestions(ArchivedThreadView thread)
    {
        if (_tagSuggestions is { } cached && cached.Thread == thread.Summary.Id && cached.Revision == thread.Summary.Revision && cached.SlashCount == SlashTagSuggestionCountPreference)
            return cached.Names;
        CapturedPost? first = thread.PostCount > 0 ? thread.GetPosts(0, 1).FirstOrDefault() : null;
        IReadOnlyList<PrivateTagName> names = SlashTagSuggestions.Detect(SlashTagSuggestionCountPreference, thread.Summary.Title, first?.Subject,
            first?.Html == null ? null : ArchiveText.PlainText(first.Html));
        _tagSuggestions = (thread.Summary.Id, thread.Summary.Revision, SlashTagSuggestionCountPreference, names);
        return names;
    }

    private readonly List<MeowChan.Desktop.Controls.ContextMenuHost> _threadTagMenus = new();

    private void DisposeThreadTagMenus()
    {
        foreach (MeowChan.Desktop.Controls.ContextMenuHost menu in _threadTagMenus) menu.Dispose();
        _threadTagMenus.Clear();
    }

    private void RenderTagBar()
    {
        ArchivedThreadView thread = _thread!;
        ResourceId id = thread.Summary.Id;
        if (_tagBarThread != id)
        {
            // A different thread: never carry a draft name or an old message across.
            _tagBarThread = id;
            _privateTagMessage = null;
            _tagUndo.Clear();
            ReaderTagInput.Text = string.Empty;
        }
        bool canEdit = CanEditThreadTags;
        _tagUndo.Follow(id);
        var key = (id, _privateTags?.Revision ?? -1, canEdit, _privateTagMessage, Texts.Language, SlashTagSuggestionCountPreference,
            ReaderTagQuickSuggestionLimitPreference, _tagUndo.IsActive ? _tagUndo.Name : null, ReaderTagKindBox.SelectedIndex);
        if (_tagBarRendered == key) return;
        _tagBarRendered = key;

        WrapPanel chips = ReaderTagChips;
        AutomationProperties.SetName(chips, Texts.T("tags.assigned"));
        DisposeThreadTagMenus();
        chips.Children.Clear();
        PrivateTagDefinition[] assigned = ReaderTagKinds.ArtistsFirst(_privateTags?.TagsOf(id) ?? Array.Empty<PrivateTagDefinition>(),
            tag => KindOfTag(tag.Name.Display)).ToArray();
        foreach (PrivateTagDefinition tag in assigned)
        {
            TagId tagId = tag.Id;
            string display = tag.Name.Display;
            ReaderTagKind? kind = KindOfTag(display);
            // One pill, two hit halves (as the quick-tag chips): the text shows the threads with this tag and never deletes; only the cross removes.
            StackPanel content = new() { Orientation = Avalonia.Layout.Orientation.Horizontal, Classes = { MeowChan.Desktop.Controls.WorkspaceChips.TagPillContent } };
            if (kind is { } known) content.Children.Add(KindDot(known));
            content.Children.Add(new TextBlock { Text = display, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
            Button chip = MeowChan.Desktop.Controls.WorkspaceChips.MarkOwn(new Button { Content = content });
            MeowChan.Desktop.Controls.WorkspaceChips.MarkTagPill(chip, MeowChan.Desktop.Controls.WorkspaceChips.TagPillAssigned);
            chip.Classes.Add("tag-pill-joined");
            string hint = Texts.T("tags.chipFilterHint", display);
            if (kind is { } named) hint = Texts.T(ReaderTagKinds.StyleOf(named).NamedKey, display) + "\n" + hint;
            AutomationProperties.SetName(chip, hint);
            ToolTip.SetTip(chip, hint);
            chip.Click += (_, _) => PrivateTagTask = FilterArchiveByTagAsync(tagId);
            Button remove = new() { IsEnabled = canEdit };
            string removeHint = Texts.T("tags.remove", display);
            MeowChan.Desktop.Controls.WorkspaceIcons.MakeSquare(remove, MeowChan.Desktop.Controls.WorkspaceIcons.CloseSmall, removeHint, subtle: false);
            remove.Classes.Add("tag-pill-remove");
            remove.Classes.Add(MeowChan.Desktop.Controls.WorkspaceChips.TagPillAssigned);
            remove.Click += (_, _) => PrivateTagTask = RemoveThreadTagAsync(tagId, display);
            // Right-click, Menu key, Shift+F10: show the threads that have the tag, copy its name, manage the tags, remove (with undo).
            _threadTagMenus.Add(MeowChan.Desktop.Controls.WorkspaceChips.AttachMenu(chip,
                () => ComposeThreadTagChipMenu(display, tagId),
                fallbackFocus: () => { if (CanEditThreadTags) ReaderTagInput.Focus(); }));
            chips.Children.Add(new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 0, Children = { chip, remove } });
        }
        if (assigned.Length == 0)
            chips.Children.Add(new TextBlock { Text = Texts.T("tags.none"), Classes = { "workspace-meta" }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });

        bool undoShown = _tagUndo.IsActive && _tagUndo.Thread == id;
        ReaderTagUndoBar.IsVisible = undoShown;
        if (undoShown) ReaderTagUndoText.Text = Texts.T("tags.removed", _tagUndo.Name!);
        ReaderTagUndo.Content = Texts.T("tags.undo");
        AutomationProperties.SetName(ReaderTagUndo, Texts.T("tags.undoHint", _tagUndo.Name ?? string.Empty));
        ReaderTagUndo.IsEnabled = canEdit;

        WrapPanel suggestions = ReaderTagSuggestions;
        suggestions.Children.Clear();
        HashSet<TagId> assignedIds = assigned.Select(tag => tag.Id).ToHashSet();
        IReadOnlyList<ReaderTagQuickSuggestion> open = ReaderTagQuickSuggestions.Combine(
            ThreadTagSuggestions(thread).Where(name => assigned.All(tag => tag.Name != name)), _privateTags, assignedIds, ReaderTagQuickSuggestionLimitPreference);
        suggestions.IsVisible = open.Count > 0 && _privateTags != null;
        if (suggestions.IsVisible)
        {
            bool? group = null;
            foreach (ReaderTagQuickSuggestion item in open)
            {
                if (group != item.FromSlash)
                {
                    group = item.FromSlash;
                    suggestions.Children.Add(new TextBlock { Text = Texts.T(item.FromSlash ? "tags.suggestions" : "tags.quickSuggestions"),
                        Classes = { "workspace-meta" }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
                }
                string display = item.Name.Display;
                StackPanel pill = new() { Orientation = Avalonia.Layout.Orientation.Horizontal, Classes = { MeowChan.Desktop.Controls.WorkspaceChips.TagPillContent } };
                ReaderTagKind? kind = KindOfTag(display);
                if (kind is { } known) pill.Children.Add(KindDot(known));
                pill.Children.Add(new TextBlock { Text = "+ " + display, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
                Button suggestion = MeowChan.Desktop.Controls.WorkspaceChips.MarkOffered(new Button { Content = pill, IsEnabled = canEdit });
                MeowChan.Desktop.Controls.WorkspaceChips.MarkTagPill(suggestion);
                string hint = Texts.T("tags.addSuggestion", display);
                if (kind is { } named) hint = Texts.T(ReaderTagKinds.StyleOf(named).NamedKey, display) + "\n" + hint;
                AutomationProperties.SetName(suggestion, hint);
                ToolTip.SetTip(suggestion, hint);
                suggestion.Click += (_, _) => PrivateTagTask = AddThreadTagAsync(display, clearInput: false);
                suggestions.Children.Add(suggestion);
            }
        }

        ReaderTagInput.IsEnabled = canEdit;
        if (!canEdit) ReaderTagInput.Dismiss();
        ReaderTagAdd.IsEnabled = canEdit;
        TextBlock status = ReaderTagStatus;
        status.Text = _privateTags == null ? Texts.T("tags.unavailable")
            : _privateTagMessage ?? (!_available ? Texts.T("tags.notReady") : string.Empty);
        status.IsVisible = status.Text.Length > 0;
        // An error is told apart from a plain hint by its style.
        bool error = _privateTagMessage != null;
        status.Classes.Remove(error ? "workspace-meta" : "workspace-error");
        if (!status.Classes.Contains(error ? "workspace-error" : "workspace-meta")) status.Classes.Add(error ? "workspace-error" : "workspace-meta");
    }

    // The kind of an own tag: a typed prefix, else what the loaded provider catalog knows of the name (memory only). TA-04's own kind goes in front as `primary`.
    private ReaderTagKind? KindOfTag(string name) => ReaderTagKinds.Detect(name, null, SourceKindOf);

    private ReaderTagKind? SourceKindOf(string name) => _sourceTagSuggestions.Current?.CategoryOf(name) switch
    {
        MeowChan.Archive.BooruPostClaimTagCategory.Artist => ReaderTagKind.Artist,
        MeowChan.Archive.BooruPostClaimTagCategory.Character => ReaderTagKind.Character,
        MeowChan.Archive.BooruPostClaimTagCategory.Copyright => ReaderTagKind.Copyright,
        MeowChan.Archive.BooruPostClaimTagCategory.Meta => ReaderTagKind.Meta,
        _ => null
    };

    // A 6 dip mark in the colour token of the kind; the kind is also named in the tooltip and the accessible name, never by colour alone.
    private static Border KindDot(ReaderTagKind kind)
    {
        Border dot = new() { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            IsHitTestVisible = false };
        dot.Bind(Border.BackgroundProperty, dot.GetResourceObservable(ReaderTagKinds.StyleOf(kind).BrushKey));
        AutomationProperties.SetAccessibilityView(dot, AccessibilityView.Raw);
        return dot;
    }

    private void LocalizePrivateTags()
    {
        // RL1: "Thread tags… · Ctrl+T", then what the button shows.
        SetReaderActionTip(ReaderTagsOpen, ReaderTagsTip());
        TagSuggestionInput.Localize(ReaderTagInput);
        ReaderTagAdd.Content = Texts.T("tags.add");
        MeowChan.Desktop.Controls.WorkspaceIcons.MakeSquare(ReaderTagClose, MeowChan.Desktop.Controls.WorkspaceIcons.Close, Texts.T("tags.closeBar"), Texts.T("tags.closeBar") + " (Esc)");
        AutomationProperties.SetName(ReaderTagKindBox, Texts.T("tags.kind.label"));
        ToolTip.SetTip(ReaderTagKindBox, Texts.T("tags.kind.label"));
        int kindIndex = ReaderTagKindBox.SelectedIndex < 0 ? 0 : ReaderTagKindBox.SelectedIndex;
        ReaderTagKindBox.Items.Clear();
        foreach (ReaderTagKindStyle style in ReaderTagKinds.Styles) ReaderTagKindBox.Items.Add(Texts.T(style.TextKey));
        ReaderTagKindBox.SelectedIndex = kindIndex;
        UpdateThreadToolsRow();
        _tagBarRendered = null;
        UpdatePrivateTagActions();
    }
}
