using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;

namespace MeowChan;

internal enum ReaderGroupsNoticeReason { FirstMemberUnavailable }
internal sealed record ReaderGroupsDialogOrigin(Guid? GroupId, ResourceId? MemberId, Vector Scroll, string? FocusName,
    Vector GroupsScroll = default, Vector MembersScroll = default, string? Notice = null,
    ReaderGroupsNoticeReason? NoticeReason = null);
internal sealed record ReaderGroupReadRequest(Guid GroupId, IReadOnlyList<ResourceId> Threads, ReaderGroupsDialogOrigin Origin);

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001",
    Justification = "The window disposes the command router and lifetime token on Closed. Each active search owns its own linked token.")]
public partial class ReaderGroupsDialog : Window
{
    private readonly DesktopSessionHost _host;
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _searchCancellation;
    private readonly CommandRouter _router;
    private readonly Dictionary<string, Button> _buttons = new();
    private ReaderGroupsLoadResult? _loaded;
    private ReaderGroupsDraft? _draft;
    private Guid? _selected;
    private bool _rendering, _busy, _closed, _allowClose, _confirming, _conflict;
    private int _searchRequest, _membersRequest;
    private ReaderGroupsDialogOrigin? _origin;
    private ReaderGroupsDialogOrigin? _pendingMemberOrigin;
    private readonly Dictionary<ResourceId, ReaderGroupCandidate> _memberInfo = new();
    private readonly List<ResourceId> _candidateSelectionOrder = new();
    private ObservableCollection<MemberRow> _memberRows = new();
    private readonly Button _reload = new() { Classes = { "subtle", "ghost" } }, _recover = new(), _close = new();
    private readonly HelpButton _help = new();
    private readonly Button _emptyCreate;
    private readonly TextBlock _error;
    private readonly DialogFrame.ErrorDetails _errorDetails;
    // Provenance is explicit. Raw diagnostics/return notices must never be reverse-mapped.
    internal sealed class PresentationText
    {
        private readonly string? _key;
        private readonly string? _raw;
        private readonly object?[] _arguments;
        private readonly long? _count;
        private readonly DialogErrorText? _error;
        internal bool IsError { get; }
        internal string? Details => _error?.Details;
        private PresentationText(string? key, string? raw, object?[] arguments, long? count = null, bool isError = false)
        { _key = key; _raw = raw; _arguments = (object?[])arguments.Clone(); _count = count; IsError = isError; }
        private PresentationText(DialogErrorText error)
            : this(null, null, Array.Empty<object?>(), isError: true) => _error = error;
        internal static PresentationText Localized(string key, params object?[] arguments) => new(key, null, arguments);
        internal static PresentationText Error(string key, params object?[] arguments) => new(key, null, arguments, isError: true);
        internal static PresentationText Failure(DialogErrorText error) => new(error);
        /// <summary>A text whose plural form follows <paramref name="count"/>; {0} is the count unless arguments are given.</summary>
        internal static PresentationText Counted(string key, long count, params object?[] arguments) => new(key, null, arguments, count);
        internal static PresentationText Raw(string raw) => new(null, raw, Array.Empty<object?>());
        internal string Render() => _error?.Render()
            ?? (_key == null ? _raw! : _count is { } count ? Texts.Count(_key, count, _arguments) : Texts.T(_key, _arguments));
    }
    // Only explicit host provenance is localized; legacy/raw text is never inferred from its contents.
    internal static PresentationText? OriginNoticePresentation(ReaderGroupsDialogOrigin? origin) =>
        origin?.NoticeReason == ReaderGroupsNoticeReason.FirstMemberUnavailable
            ? PresentationText.Localized("readerGroups.firstMemberUnavailable")
            : origin?.Notice is string notice ? PresentationText.Raw(notice) : null;

    private PresentationText? _message, _searchStatus;
    private (bool Empty, bool Stacked, bool ScrollEditor)? _workspaceLayout;
    private T C<T>(string name) where T : Control => this.FindControl<T>(name)!;
    private ReaderGroup? SelectedGroup => _draft?.Groups.FirstOrDefault(group => group.Id == _selected);
    private ResourceId? SelectedMember => (C<ListBox>("GroupMembers").SelectedItem as MemberRow)?.Item.Id;

    internal ReaderGroupsDialog(DesktopSessionHost host, ReaderGroupsDialogOrigin? origin = null)
    {
        _host = host; _origin = origin;
        AvaloniaXamlLoader.Load(this);
        _error = C<TextBlock>("GroupError");
        Border errorHost = C<Border>("DialogFrameErrorStrip");
        errorHost.Child = null;
        DialogFrame.AttachErrorStrip(errorHost, DialogFrame.ErrorStrip(_error, out _errorDetails, maxHeight: 96));
        // Modals plan MD3: a modal dialog on the L step (size, centring, screen fit, no taskbar entry, no minimize).
        DialogWindow.Configure(this, DialogSize.L, modal: true);
        DialogWindow.Wrap(this, modal: true);
        C<ListBox>("Groups").ItemTemplate = new FuncDataTemplate<GroupRow>((row, _) => GroupTemplate(row));
        ListBox members = C<ListBox>("GroupMembers");
        members.ItemsSource = _memberRows;
        members.ItemTemplate = new FuncDataTemplate<MemberRow>((row, _) => MemberTemplate(row));
        members.PointerMoved += OnMemberDrag;
        members.PointerReleased += (_, _) => EndMemberDrag();
        members.PointerCaptureLost += (_, _) => EndMemberDrag();
        members.AddHandler(KeyDownEvent, OnMemberKey, RoutingStrategies.Tunnel);
        C<ListBox>("GroupCandidates").ItemTemplate = new FuncDataTemplate<MemberRow>((row, _) => CandidateTemplate(row));

        _router = new CommandRouter(this);
        foreach (string action in new[] { "create", "rename", "delete", "remove-member", "move-up", "move-down", "add-members", "save", "read" })
        {
            string id = "reader-groups." + action;
            _router.RegisterOwned(new CommandRegistration(id, this, () => IsVisible && !_closed && !_confirming,
                () => CanExecute(id), () => RunCommand(id), Priority: 300));
        }
        Button create = MakeCommand("create");
        create.HorizontalAlignment = HorizontalAlignment.Stretch;
        create.HorizontalContentAlignment = HorizontalAlignment.Center;
        C<Grid>("GroupListPane").Children.Insert(0, create);
        _emptyCreate = CreateButton("reader-groups.create");
        _emptyCreate.Name = "GroupEmptyCreate";
        _emptyCreate.HorizontalAlignment = HorizontalAlignment.Center;
        C<WorkspaceEmptyState>("GroupMembersEmpty").IsCompact = true;
        Control editIcon = CommandBindings.NamedIcon("edit-2", 12);
        editIcon.Margin = new Thickness(4, 0, 8, 0);
        C<TextBox>("GroupName").InnerRightContent = editIcon;
        C<WrapPanel>("GroupDetailActions").Children.Add(MakeCommand("read"));
        Button delete = MakeCommand("delete", iconOnly: true);
        delete.Classes.AddRange(["danger", "subtle", "ghost", WorkspaceIcons.SquareClass]);
        C<WrapPanel>("GroupDetailActions").Children.Add(delete);
        _help.Source = () => new HelpContent(Texts.T("readerGroups.title"), [Texts.T("readerGroups.hint")], []);
        C<WrapPanel>("GroupDetailActions").Children.Add(_help);

        Button add = MakeCommand("add-members");
        Grid.SetColumn(add, 1);
        C<Grid>("GroupCandidateHeader").Children.Add(add);
        Button save = MakeCommand("save");
        save.Classes.Add("primary");
        _reload.Click += async (_, _) => { if (await DiscardAsync()) await LoadAsync(); };
        _recover.Click += async (_, _) => await RecoverAsync();
        _close.Click += async (_, _) => await RequestCloseAsync();
        DialogFooter.Fill(C<Border>("DialogFrameFooter"), save, [_close], C<TextBlock>("GroupMessage"),
            leading: [_reload, _recover]);
        C<ListBox>("Groups").SelectionChanged += async (_, _) => await ChangeGroupAsync();
        C<TextBox>("GroupName").TextChanged += (_, _) =>
        {
            string name = C<TextBox>("GroupName").Text ?? "";
            if (_rendering || SelectedGroup is not { } group || group.Name == name) return;
            _draft!.Rename(group.Id, name);
            DraftChanged();
            RefreshActions();
        };
        C<ListBox>("GroupMembers").SelectionChanged += (_, _) => { if (!_rendering) RefreshActions(); };
        C<ListBox>("GroupCandidates").SelectionChanged += (_, _) =>
        {
            if (_rendering) return;
            ResourceId[] selected = C<ListBox>("GroupCandidates").SelectedItems?.Cast<MemberRow>().Select(row => row.Item.Id).ToArray() ?? Array.Empty<ResourceId>();
            _candidateSelectionOrder.RemoveAll(id => !selected.Contains(id));
            foreach (ResourceId id in selected) if (!_candidateSelectionOrder.Contains(id)) _candidateSelectionOrder.Add(id);
            RefreshActions();
        };
        C<TextBox>("GroupSearch").TextChanged += async (_, _) => await SearchAsync();
        // Dead-affordance audit: a double click or Enter on a group reads it, on a candidate adds it (the buttons' own commands, refused when they are
        // disabled); a right-click, Menu key or Shift+F10 on any of the three lists offers the buttons that belong to it.
        ListRowActions.OnActivate(C<ListBox>("Groups"), () => RunCommand("reader-groups.read"));
        ListRowActions.OnActivate(C<ListBox>("GroupCandidates"), () => RunCommand("reader-groups.add-members"));
        _listMenus.Add(ListRowActions.AttachMenu(C<ListBox>("Groups"), () => ComposeListMenu("Groups")));
        _listMenus.Add(ListRowActions.AttachMenu(C<ListBox>("GroupMembers"), () => ComposeListMenu("GroupMembers")));
        _listMenus.Add(ListRowActions.AttachMenu(C<ListBox>("GroupCandidates"), () => ComposeListMenu("GroupCandidates")));
        AddHandler(KeyDownEvent, (_, e) => _router.Route(e), RoutingStrategies.Bubble);
        // Fixed dismissal only, independent of all freely assigned application gestures (the dialog policy): the open
        // candidate list is dismissed first, then the dialog asks to close.
        DialogEscape.Attach(this, tryCancelLocal: () =>
        {
            if (!C<ListBox>("GroupCandidates").IsEffectivelyVisible || C<ListBox>("GroupCandidates").ItemCount == 0) return false;
            C<ListBox>("GroupCandidates").IsVisible = false; C<TextBox>("GroupSearch").Focus();
            return true;
        }, close: () => OpenActions.Start(RequestCloseAsync, "reader-groups.close"));
        Closing += (_, e) =>
        {
            if (_allowClose) return;
            e.Cancel = true;
            Dispatcher.UIThread.Post(async () => await RequestCloseAsync());
        };
        Opened += async (_, _) =>
        {
            if (Owner != null) { MaxWidth = Math.Max(480, Owner.Bounds.Width); MaxHeight = Math.Max(480, Owner.Bounds.Height); }
            await LoadAsync();
        };
        Closed += (_, _) =>
        {
            _closed = true; EndMemberDrag(); _lifetime.Cancel(); _searchCancellation?.Cancel(); _router.Dispose();
            foreach (ContextMenuHost menu in _listMenus) menu.Dispose();
            _host.StateChanged -= HostChanged; Texts.Changed -= LanguageChanged;
            _lifetime.Dispose();
        };
        _host.StateChanged += HostChanged; Texts.Changed += LanguageChanged;
        SizeChanged += (_, _) => ArrangeWorkspace();
        Localize(); ArrangeWorkspace();
    }

    private Button MakeCommand(string action, bool iconOnly = false)
    {
        string id = "reader-groups." + action;
        Button button = CreateButton(id, iconOnly);
        button.Name = "GroupCommand_" + action.Replace('-', '_');
        _buttons.Add(id, button);
        return button;
    }

    private Button CreateButton(string id, bool iconOnly = false)
    {
        Button button = CommandBindings.CreateButton(id, () => RunCommand(id), () => CanExecute(id),
            () => UnavailableReason(id), iconOnly: iconOnly, iconWithLabel: !iconOnly);
        ToolTip.SetShowOnDisabled(button, true);
        return button;
    }

    private void RunCommand(string id) => OpenActions.Start(() => ExecuteCommandAsync(id), id);

    // Keep the group list beside its editor when it fits; minimum windows retain
    // the same controls, names, draft and return offsets in a stacked workspace.
    private void ArrangeWorkspace()
    {
        Size preferred = WorkspaceMetrics.DialogPreferredSize(DialogSize.L);
        double width = ClientSize.Width > 0 ? ClientSize.Width : double.IsFinite(Width) ? Width : preferred.Width;
        double height = ClientSize.Height > 0 ? ClientSize.Height : double.IsFinite(Height) ? Height : preferred.Height;
        bool empty = _draft is { Groups.Count: 0 };
        bool hasError = C<Border>("DialogFrameErrorStrip").IsVisible;
        bool stacked = !empty && width < 680;
        bool scrollEditor = stacked || (!empty && height < (hasError ? 560 : 500));
        var layout = (empty, stacked, scrollEditor);
        if (_workspaceLayout == layout) return;
        _workspaceLayout = layout;

        Grid workspace = C<Grid>("GroupWorkspace");
        workspace.ColumnDefinitions = empty || stacked
            ? new ColumnDefinitions("*")
            : new ColumnDefinitions
            {
                new ColumnDefinition(GridLength.Auto) { MinWidth = 220, MaxWidth = 280 },
                new ColumnDefinition(GridLength.Star)
            };
        // In the stacked layout the list yields space to the editor; the empty state spans the whole body.
        workspace.RowDefinitions = new(empty ? "*" : stacked ? "Auto,*" : "*");
        ScrollViewer editor = C<ScrollViewer>("GroupEditorScroll");
        Grid details = C<Grid>("GroupDetails");
        Grid.SetColumn(details, empty || stacked ? 0 : 1); Grid.SetRow(details, stacked ? 1 : 0);
        // Side-by-side at full height: disable the outer editor scroll so GroupMembers and GroupCandidates share the body without nested scrolling.
        editor.VerticalScrollBarVisibility = scrollEditor ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        C<ListBox>("GroupMembers").MaxHeight = scrollEditor ? 120 : double.PositiveInfinity;
        C<ListBox>("GroupCandidates").MaxHeight = scrollEditor ? 140 : double.PositiveInfinity;
        C<ListBox>("Groups").Height = double.NaN;
        C<ListBox>("Groups").MaxHeight = stacked ? 104 : double.PositiveInfinity;
    }

    private void HostChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (!_closed && _host.State != DesktopSessionState.Ready) { _allowClose = true; Close(); }
    });
    private void LanguageChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (_closed) return;
        // Relabel only: do not recreate controls, replace ItemsSource, search or resolve.
        // Keeping row identity also preserves multi-selection insertion order.
        var scrolls = this.GetVisualDescendants().OfType<ScrollViewer>()
            .Select(scroll => (Scroll: scroll, Offset: scroll.Offset)).ToArray();
        Localize();
        UpdateLayout();
        foreach (var saved in scrolls) saved.Scroll.Offset = saved.Offset;
    });
    private void Localize()
    {
        Title = Texts.T("readerGroups.title");
        C<TextBox>("GroupName").PlaceholderText = Texts.T("readerGroups.nameAccessible");
        C<TextBlock>("GroupMembersLabel").Text = Texts.T("readerGroups.membersLabel");
        C<TextBlock>("GroupSearchLabel").Text = CommandCatalog.Label("reader-groups.add-members");
        C<TextBox>("GroupSearch").PlaceholderText = Texts.T("readerGroups.search.placeholder");
        AutomationProperties.SetHelpText(C<TextBox>("GroupSearch"), Texts.T("readerGroups.searchLabel"));
        C<WorkspaceEmptyState>("GroupEmptyState").Show(Texts.T("readerGroups.empty.text"), _emptyCreate,
            Texts.T("readerGroups.empty.title"));
        C<WorkspaceEmptyState>("GroupMembersEmpty").Show(Texts.T("readerGroups.members.empty.text"),
            title: Texts.T("readerGroups.members.empty.title"));
        foreach (var pair in _buttons)
        {
            bool iconOnly = pair.Key == "reader-groups.delete";
            CommandBindings.Apply(pair.Value, pair.Key, () => UnavailableReason(pair.Key), iconOnly: iconOnly, iconWithLabel: !iconOnly);
        }
        CommandBindings.Apply(_emptyCreate, "reader-groups.create", () => UnavailableReason("reader-groups.create"), iconWithLabel: true);
        _help.Refresh();
        _reload.Content = Texts.T("readerGroups.reload"); _recover.Content = Texts.T("readerGroups.recover"); _close.Content = Texts.T("readerGroups.close");
        foreach ((string name, string label) in new[] { ("Groups", Title), ("GroupName", Texts.T("readerGroups.nameAccessible")),
            ("GroupMembers", Texts.T("readerGroups.membersAccessible")), ("GroupSearch", Texts.T("readerGroups.searchAccessible")),
            ("GroupCandidates", Texts.T("readerGroups.candidatesAccessible")),
            ("GroupSearchStatus", Texts.T("readerGroups.searchStatusAccessible")), ("GroupMessage", Texts.T("readerGroups.messageAccessible")) })
            AutomationProperties.SetName(C<Control>(name), label);
        RefreshRows(C<ListBox>("Groups").Items.OfType<GroupRow>(),
            new[] { "GroupMembers", "GroupCandidates" }.SelectMany(list => C<ListBox>(list).Items.OfType<MemberRow>()), _draft);
        RenderPresentation();
        RefreshActions();
    }

    internal static void RefreshRows(IEnumerable<GroupRow> groups, IEnumerable<MemberRow> members, ReaderGroupsDraft? draft)
    {
        foreach (GroupRow row in groups) row.Refresh(draft?.Groups.FirstOrDefault(group => group.Id == row.Id));
        foreach (MemberRow row in members) row.Refresh();
    }

    private readonly List<ContextMenuHost> _listMenus = new();
    /// <summary>The menu hosts of the groups, members and candidates lists, in that order; read by tests.</summary>
    internal IReadOnlyList<ContextMenuHost> ListMenuHosts => _listMenus;

    /// <summary>The menu of a list ("Groups", "GroupMembers" or "GroupCandidates") as it would open now; also the test seam.</summary>
    internal ContextMenuBuilder? ComposeListMenu(string list)
    {
        if (_closed || _confirming) return null;
        ContextMenuBuilder menu = new ContextMenuBuilder().Named(Title ?? string.Empty);
        void Entry(string id) => menu.Command(id, () => RunCommand(id), CanExecute(id));
        switch (list)
        {
            case "Groups":
                Entry("reader-groups.read");
                menu.Section();
                Entry("reader-groups.create"); Entry("reader-groups.rename");
                menu.Section();
                Entry("reader-groups.delete");
                break;
            case "GroupMembers":
                Entry("reader-groups.move-up"); Entry("reader-groups.move-down");
                menu.Section();
                Entry("reader-groups.remove-member");
                break;
            case "GroupCandidates":
                Entry("reader-groups.add-members");
                break;
            default: return null;
        }
        return menu;
    }

    private bool Editable => !_busy && !_confirming && !_closed && !_conflict && _host.State == DesktopSessionState.Ready
        && _draft != null && _loaded?.CanWrite == true;

    internal bool CanExecute(string id)
    {
        if (!Editable) return false;
        ReaderGroup? group = SelectedGroup;
        int index = C<ListBox>("GroupMembers").SelectedIndex;
        return id switch
        {
            "reader-groups.create" => _draft!.Groups.Count < _host.ReaderGroupLimit,
            "reader-groups.rename" or "reader-groups.delete" => group != null,
            "reader-groups.add-members" => group != null && _candidateSelectionOrder.Count > 0
                && HasMemberCapacity(group, _candidateSelectionOrder.Except(group.Members).Count(), MembershipCount),
            "reader-groups.remove-member" => index >= 0,
            "reader-groups.move-up" => index > 0,
            "reader-groups.move-down" => index >= 0 && index + 1 < group!.Members.Count,
            "reader-groups.save" => _draft!.IsDirty && DraftValid(),
            "reader-groups.read" => group?.Members.Count > 0,
            _ => false
        };
    }
    private int MembershipCount => _draft?.Groups.Sum(group => group.Members.Count) ?? 0;

    private static bool HasMemberCapacity(ReaderGroup group, int additions, int memberships) =>
        group.Members.Count + additions <= ReaderGroupsValidation.MaximumMembers
        && memberships + additions <= ReaderGroupsValidation.MaximumMemberships;

    private bool DraftValid()
    {
        try { ReaderGroupsValidation.Copy(_draft!.Snapshot, normalizeNames: true); return true; }
        catch (Exception exception) when (exception is ArgumentException or System.IO.InvalidDataException) { return false; }
    }
    private static string? GroupNameErrorText(ReaderGroup? group)
    {
        if (group == null) return null;
        string name = group.Name.Trim();
        return name.Length == 0
            ? Texts.T("readerGroups.nameRequired")
            : name.EnumerateRunes().Count() > 120 || name.Any(char.IsControl)
                ? Texts.T("readerGroups.nameInvalid") : null;
    }
    private string? UnavailableReason(string id)
    {
        if (_closed || CanExecute(id)) return null;
        if (_busy || _confirming) return Texts.T("menu.unavailable.busy");
        if (_conflict) return Texts.T("readerGroups.conflict");
        if (_host.State != DesktopSessionState.Ready || _draft == null || _loaded?.CanWrite != true)
            return Texts.T("menu.unavailable.target");
        ReaderGroup? group = SelectedGroup;
        int index = C<ListBox>("GroupMembers").SelectedIndex;
        return id switch
        {
            "reader-groups.create" => Texts.T("menu.unavailable.target"),
            "reader-groups.rename" or "reader-groups.delete" => Texts.T("menu.unavailable.selection"),
            "reader-groups.add-members" => group == null || _candidateSelectionOrder.Count == 0
                ? Texts.T("menu.unavailable.selection")
                : Texts.T("menu.unavailable.target"),
            "reader-groups.remove-member" or "reader-groups.move-up" or "reader-groups.move-down" =>
                Texts.T(index < 0 ? "menu.unavailable.selection" : "menu.unavailable.target"),
            "reader-groups.save" => !_draft.IsDirty
                ? Texts.T("shortcuts.window.noChanges")
                : GroupNameErrorText(group) ?? Texts.T("readerGroups.nameInvalid"),
            "reader-groups.read" => Texts.T(group == null ? "menu.unavailable.selection" : "menu.unavailable.target"),
            _ => Texts.T("menu.unavailable.target")
        };
    }

    internal async Task ExecuteCommandAsync(string id)
    {
        if (!CanExecute(id)) return;
        ReaderGroup? group = SelectedGroup;
        switch (id)
        {
            case "reader-groups.create":
                if (!await DiscardAsync()) return;
                Guid created = _draft!.Create().Id;
                _selected = created;
                DraftChanged();
                Render();
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_closed && _selected == created && Editable) C<TextBox>("GroupName").Focus();
                }, DispatcherPriority.Loaded);
                break;
            case "reader-groups.rename": C<TextBox>("GroupName").Focus(); C<TextBox>("GroupName").SelectAll(); break;
            case "reader-groups.delete":
                if (!await ConfirmAsync(PresentationText.Localized("readerGroups.deletePrompt"), PresentationText.Localized("readerGroups.delete"))) return;
                int deleteIndex = _draft!.Groups.FindIndex(item => item.Id == group!.Id);
                _draft.Groups.RemoveAll(item => item.Id == group!.Id);
                _selected = _draft.Groups.Count == 0 ? null : _draft.Groups[Math.Min(Math.Max(deleteIndex, 0), _draft.Groups.Count - 1)].Id;
                DraftChanged(); Render();
                if (_selected.HasValue) C<ListBox>("Groups").Focus(); else _emptyCreate.Focus();
                break;
            case "reader-groups.add-members":
                ResourceId[] additions = _candidateSelectionOrder.ToArray();
                AddMembers(group!, additions, additions[^1]);
                C<ListBox>("GroupMembers").Focus(); break;
            case "reader-groups.remove-member":
                int index = C<ListBox>("GroupMembers").SelectedIndex;
                _draft!.Remove(group!.Id, SelectedMember!);
                IReadOnlyList<ResourceId> remaining = SelectedGroup!.Members;
                DraftChanged();
                Render(remaining.Count == 0 ? null : remaining[Math.Min(index, remaining.Count - 1)]);
                if (remaining.Count == 0) C<TextBox>("GroupSearch").Focus();
                else C<ListBox>("GroupMembers").Focus();
                break;
            case "reader-groups.move-up": case "reader-groups.move-down":
                int from = C<ListBox>("GroupMembers").SelectedIndex;
                MoveMember(group!.Id, from, id == "reader-groups.move-up" ? from - 1 : from + 1);
                C<ListBox>("GroupMembers").Focus(); break;
            case "reader-groups.save": await SaveAsync(); break;
            case "reader-groups.read": await ReadAsync(); break;
        }
    }

    private async Task LoadAsync()
    {
        if (_busy || _closed) return;
        _busy = true; RefreshActions();
        try
        {
            ReaderGroupsLoadResult loaded = await _host.LoadReaderGroupsAsync(_lifetime.Token);
            if (_closed) return;
            _loaded = loaded; _conflict = false;
            _draft = loaded.Snapshot == null ? null : new(loaded.Snapshot);
            _selected = _origin?.GroupId ?? _selected;
            if (_draft?.Groups.Any(group => group.Id == _selected) != true)
                _selected = _draft?.Groups.FirstOrDefault()?.Id;
            ShowMessage(loaded.CanWrite ? OriginNoticePresentation(_origin) : LoadError(loaded));
            _pendingMemberOrigin = _origin;
            Render(_origin?.GroupId == _selected ? _origin?.MemberId : null);
            OpenActions.Start(SearchAsync, "reader-groups.search");
        }
        catch (OperationCanceledException) when (_closed || _lifetime.IsCancellationRequested) { }
        catch (Exception exception) { ShowError("readerGroups.loadFailed", exception); }
        finally
        {
            _busy = false; RefreshActions();
            if (!_closed)
            {
                ReaderGroupsDialogOrigin? origin = _origin; _origin = null;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (_closed) return;
                    if (origin != null)
                    {
                        C<ScrollViewer>("GroupEditorScroll").Offset = origin.Scroll;
                        RestoreListOffset("Groups", origin.GroupsScroll);
                        Control? focus = _selected.HasValue
                            ? _buttons.Values.FirstOrDefault(button => button.Name == origin.FocusName)
                                ?? this.FindControl<Control>(origin.FocusName ?? "Groups")
                            : _draft is { Groups.Count: 0 } && _loaded?.CanWrite == true ? _emptyCreate : C<ListBox>("Groups");
                        (focus ?? C<ListBox>("Groups")).Focus();
                    }
                    else if (_draft?.Groups.Count > 0) C<ListBox>("Groups").Focus();
                    else if (_loaded?.State == ReaderGroupsLoadState.RecoveryAvailable) _recover.Focus();
                    else if (_loaded?.CanWrite == true) _emptyCreate.Focus();
                    else _reload.Focus();
                }, DispatcherPriority.Loaded);
            }
        }
    }
    internal static PresentationText LoadError(ReaderGroupsLoadResult loaded) => PresentationText.Failure(new(loaded.State switch
    {
        ReaderGroupsLoadState.FutureVersion => "readerGroups.futureVersion",
        ReaderGroupsLoadState.RecoveryAvailable => "readerGroups.recoveryAvailable",
        _ => "readerGroups.unavailable"
    }, loaded.Error is { Length: > 0 } error ? loaded.FilePath + "\n" + error : loaded.FilePath));

    private async Task SaveAsync()
    {
        bool failed = false;
        _busy = true; RefreshActions();
        try
        {
            ReaderGroupsSnapshot saved = await _host.SaveReaderGroupsAsync(_draft!.Snapshot, _draft.Revision, _lifetime.Token);
            if (_closed) return;
            _draft.Accept(saved); Render(); ShowMessage(PresentationText.Localized("readerGroups.saved"));
        }
        catch (ReaderGroupsConflictException exception)
        {
            _conflict = true;
            try { _loaded = await _host.LoadReaderGroupsAsync(_lifetime.Token); } catch (Exception) { /* Retain draft even if reload fails. */ }
            ShowMessage(PresentationText.Failure(new("readerGroups.conflict", DialogErrorText.Diagnostic(exception))));
        }
        catch (OperationCanceledException) when (_closed || _lifetime.IsCancellationRequested) { }
        catch (Exception exception) { failed = true; ShowError("readerGroups.saveFailed", exception); }
        finally { _busy = false; RefreshActions(); if (failed && !_closed) C<TextBox>("GroupName").Focus(); }
    }
    private async Task RecoverAsync()
    {
        if (_busy || _loaded?.RecoveryToken is not string token || !await ConfirmAsync(
            PresentationText.Localized("readerGroups.recoverPrompt"), PresentationText.Localized("readerGroups.restore"))) return;
        _busy = true; RefreshActions();
        try { await _host.RestoreReaderGroupsBackupAsync(token, _lifetime.Token); }
        catch (Exception exception) { ShowError("readerGroups.recoverFailed", exception); return; }
        finally { _busy = false; RefreshActions(); }
        await LoadAsync();
    }
    private async Task ReadAsync()
    {
        if (_draft!.IsDirty && !await DiscardAsync()) return;
        ReaderGroup? group = SelectedGroup;
        if (group == null || group.Members.Count == 0) { Render(); return; }
        _busy = true; RefreshActions();
        try
        {
            IReadOnlyList<ReaderGroupCandidate> members = await _host.ResolveReaderGroupMembersAsync(group.Members, _lifetime.Token);
            if (_closed) return;
            ReaderGroupCandidate[] missing = members.Where(item => !item.HasLocalPosts).ToArray();
            ResourceId[] available = members.Where(item => item.HasLocalPosts).Select(item => item.Id).ToArray();
            string detail = string.Join("\n", missing.Select(item => Identity(item.Id)));
            if (available.Length == 0) { ShowMessage(PresentationText.Error("readerGroups.noReadable", detail)); return; }
            if (missing.Length > 0 && !await ConfirmAsync(PresentationText.Counted("readerGroups.missingMembers", missing.Length, missing.Length, detail),
                PresentationText.Localized("readerGroups.readAvailable"), danger: false)) return;
            if (_closed) return;
            ReaderGroupsDialogOrigin origin = new(group.Id, SelectedMember, C<ScrollViewer>("GroupEditorScroll").Offset,
                (FocusManager?.GetFocusedElement() as Control)?.Name, ListOffset("Groups"), ListOffset("GroupMembers"));
            _allowClose = true; Close(new ReaderGroupReadRequest(group.Id, Array.AsReadOnly(available), origin));
        }
        catch (OperationCanceledException) when (_closed || _lifetime.IsCancellationRequested) { }
        catch (Exception exception) { ShowError("readerGroups.readFailed", exception); }
        finally { _busy = false; RefreshActions(); }
    }

    private async Task ChangeGroupAsync()
    {
        if (_rendering || _closed) return;
        Guid? desired = (C<ListBox>("Groups").SelectedItem as GroupRow)?.Id;
        if (desired == _selected) return;
        // Restore selection while the asynchronous discard decision is pending.
        _rendering = true; C<ListBox>("Groups").SelectedItem = C<ListBox>("Groups").Items.OfType<GroupRow>().FirstOrDefault(row => row.Id == _selected); _rendering = false;
        if (_busy || _confirming || !await DiscardAsync()) return;
        _selected = desired; Render();
    }
    private async Task<bool> DiscardAsync()
    {
        if (_draft?.IsDirty != true) return true;
        if (!await ConfirmAsync(PresentationText.Localized("readerGroups.discardPrompt"),
            PresentationText.Localized("readerGroups.discard"), PresentationText.Localized("readerGroups.keepEditing"))) return false;
        _draft.Discard();
        if (_message?.IsError != true) ShowMessage(null);
        if (_draft.Groups.Any(group => group.Id == _selected) != true)
            _selected = _draft.Groups.FirstOrDefault()?.Id;
        Render(); return true;
    }
    private async Task RequestCloseAsync()
    {
        if (_busy || _confirming || _closed || !await DiscardAsync()) return;
        _allowClose = true; Close();
    }
    private async Task<bool> ConfirmAsync(PresentationText message, PresentationText confirm, PresentationText? cancel = null, bool danger = true)
    {
        if (_confirming || _closed) return false;
        _confirming = true; RefreshActions();
        try { return await ReaderGroupsPrompt.ShowAsync(this, message, confirm, cancel ?? PresentationText.Localized("readerGroups.cancel"), danger); }
        finally { _confirming = false; RefreshActions(); }
    }

    private void Render(ResourceId? member = null)
    {
        member ??= SelectedMember;
        _rendering = true;
        try
        {
            ListBox groups = C<ListBox>("Groups");
            IReadOnlyList<ReaderGroup> draftGroups = _draft?.Groups ?? [];
            GroupRow[] rows = groups.Items.OfType<GroupRow>().ToArray();
            if (!rows.Select(row => row.Id).SequenceEqual(draftGroups.Select(group => group.Id)))
            {
                rows = draftGroups.Select(group => new GroupRow(group)).ToArray();
                groups.ItemsSource = rows;
            }
            else
                for (int i = 0; i < rows.Length; i++) rows[i].Refresh(draftGroups[i]);
            groups.SelectedItem = rows.FirstOrDefault(row => row.Id == _selected);
            C<TextBox>("GroupName").Text = SelectedGroup?.Name ?? "";
            var members = SelectedGroup?.Members.Select(id => Member(_memberInfo.GetValueOrDefault(id) ?? new(id, "", false))).ToArray() ?? Array.Empty<MemberRow>();
            EndMemberDrag();
            _memberRows = new(members);
            C<ListBox>("GroupMembers").ItemsSource = _memberRows;
            C<ListBox>("GroupMembers").SelectedItem = members.FirstOrDefault(row => row.Item.Id == member);
        }
        finally { _rendering = false; }
        RefreshActions();
        OpenActions.Start(ResolveMembersAsync, "reader-groups.resolve");
    }
    private Vector ListOffset(string name) => C<ListBox>(name).GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()?.Offset ?? default;
    private void RestoreListOffset(string name, Vector offset)
    {
        if (C<ListBox>(name).GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is ScrollViewer scroll) scroll.Offset = offset;
    }
    private void RefreshActions()
    {
        if (_closed) return;
        ReaderGroup? group = SelectedGroup;
        string? nameError = GroupNameErrorText(group);
        C<TextBlock>("GroupNameError").Text = nameError;
        C<TextBlock>("GroupNameError").IsVisible = nameError != null;
        AutomationProperties.SetHelpText(C<TextBox>("GroupName"), nameError ?? Texts.T("readerGroups.nameLabel"));

        foreach (var pair in _buttons) RefreshCommand(pair.Value, pair.Key);
        RefreshCommand(_emptyCreate, "reader-groups.create");
        _buttons["reader-groups.add-members"].IsVisible = _candidateSelectionOrder.Count >= 2;

        bool editable = Editable;
        bool isEmpty = _draft is { Groups.Count: 0 };
        bool hasGroup = group != null;
        bool hasMembers = group?.Members.Count > 0;
        C<Border>("GroupListCard").IsVisible = !isEmpty;
        _buttons["reader-groups.create"].IsVisible = !isEmpty;
        C<WorkspaceEmptyState>("GroupEmptyState").IsVisible = isEmpty;
        C<ScrollViewer>("GroupEditorScroll").IsVisible = hasGroup;
        C<WorkspaceEmptyState>("GroupMembersEmpty").IsVisible = hasGroup && !hasMembers;
        C<ListBox>("GroupMembers").IsVisible = hasMembers;
        ArrangeWorkspace();
        C<TextBox>("GroupName").IsEnabled = editable && hasGroup;
        C<TextBox>("GroupSearch").IsEnabled = editable && hasGroup;
        C<ListBox>("GroupCandidates").IsEnabled = editable && hasGroup;
        if (!editable) EndMemberDrag();

        (C<ListBox>("Groups").SelectedItem as GroupRow)?.Refresh(group);

        int memberCount = _memberRows.Count;
        for (int i = 0; i < memberCount; i++)
            _memberRows[i].SetPosition(i, memberCount, editable);
        HashSet<ResourceId>? members = group?.Members.ToHashSet();
        bool canAdd = editable && group != null && HasMemberCapacity(group, 1, MembershipCount);
        foreach (MemberRow row in C<ListBox>("GroupCandidates").Items.OfType<MemberRow>())
            row.SetMembership(members?.Contains(row.Item.Id) == true, canAdd);
        C<ListBox>("Groups").IsEnabled = !_busy && !_confirming;
        _reload.IsEnabled = !_busy && !_confirming; _close.IsEnabled = !_busy && !_confirming;
        _recover.IsVisible = _loaded?.State == ReaderGroupsLoadState.RecoveryAvailable;
        _recover.IsEnabled = !_busy && !_confirming;
    }
    private void RefreshCommand(Button button, string id)
    {
        CommandBindings.Refresh(button);
        string tip = CommandBindings.Tooltip(id, UnavailableReason(id));
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetHelpText(button, tip);
    }

    private async Task ResolveMembersAsync()
    {
        ReaderGroup? group = SelectedGroup;
        int request = ++_membersRequest;
        if (group == null || _closed) return;
        try
        {
            var members = await _host.ResolveReaderGroupMembersAsync(group.Members, _lifetime.Token);
            if (_closed || request != _membersRequest || SelectedGroup?.Id != group.Id) return;
            foreach (var item in members) _memberInfo[item.Id] = item;
            foreach (MemberRow row in _memberRows)
                if (_memberInfo.TryGetValue(row.Item.Id, out ReaderGroupCandidate? item)) row.Refresh(item);
            if (_pendingMemberOrigin is { } origin)
            {
                _pendingMemberOrigin = null;
                await Dispatcher.UIThread.InvokeAsync(() => { if (!_closed) RestoreListOffset("GroupMembers", origin.MembersScroll); }, DispatcherPriority.Loaded);
            }
        }
        catch (OperationCanceledException) when (_closed || _lifetime.IsCancellationRequested) { }
        catch (Exception exception) { if (!_closed && request == _membersRequest) ShowError("readerGroups.membersFailed", exception); }
    }
    private async Task SearchAsync()
    {
        int request = ++_searchRequest;
        _searchCancellation?.Cancel();
        if (_closed) return;
        C<ListBox>("GroupCandidates").ItemsSource = Array.Empty<MemberRow>();
        _candidateSelectionOrder.Clear();
        _searchStatus = null; RenderPresentation(); RefreshActions();
        using CancellationTokenSource search = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _searchCancellation = search;
        string text = C<TextBox>("GroupSearch").Text ?? "";
        try
        {
            await Task.Delay(180, search.Token);
            ReaderGroupCandidatePage page = await _host.FindReaderGroupCandidatesAsync(text, 50, search.Token);
            if (_closed || request != _searchRequest) return;
            _candidateSelectionOrder.Clear();
            C<ListBox>("GroupCandidates").ItemsSource = page.Items.Select(Member).ToArray();
            C<ListBox>("GroupCandidates").IsVisible = true;
            _searchStatus = page.Items.Count == 0 ? PresentationText.Localized("readerGroups.search.none")
                : PresentationText.Counted(page.HasMore || text.Length == 0
                    ? "readerGroups.matchesNarrow" : "readerGroups.matches", page.Items.Count);
            RenderPresentation();
            RefreshActions();
        }
        catch (OperationCanceledException) when (search.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (!_closed && request == _searchRequest)
            {
                _searchStatus = PresentationText.Failure(DialogErrorText.FromException("readerGroups.searchFailed", exception));
                RenderPresentation();
            }
        }
        finally { if (ReferenceEquals(_searchCancellation, search)) _searchCancellation = null; }
    }
    private void DraftChanged() => ShowMessage(null);

    private void AddMembers(ReaderGroup group, IReadOnlyList<ResourceId> additions, ResourceId? select)
    {
        int added = additions.Except(group.Members).Count();
        _draft!.Add(group.Id, additions);
        ShowMessage(added == 0 ? PresentationText.Localized("readerGroups.alreadyMembers")
            : PresentationText.Counted("readerGroups.added", added));
        Render(select);
    }

    private static string Identity(ResourceId id) => $"{id.Source}/{id.Board}/{id.Thread}";
    private static MemberRow Member(ReaderGroupCandidate item)
    { var row = new MemberRow(item); row.Refresh(); return row; }
    private void ShowError(string key, Exception error) => ShowMessage(PresentationText.Failure(DialogErrorText.FromException(key, error)));
    private void ShowMessage(PresentationText? text)
    { if (!_closed) { _message = text; RenderPresentation(); } }
    private void RenderPresentation()
    {
        if (_closed) return;
        string? message = _message?.Render();
        bool error = _message?.IsError == true;
        PresentationText? shownError = error ? _message : _searchStatus?.IsError == true ? _searchStatus : null;
        _error.Text = shownError?.Render() ?? "";
        _errorDetails.Update(shownError?.Details);
        ArrangeWorkspace();
        TextBlock status = C<TextBlock>("GroupMessage");
        status.Text = error ? null : message ?? (_draft?.IsDirty == true ? Texts.T("readerGroups.unsaved") : null);
        status.IsVisible = !string.IsNullOrEmpty(status.Text);
        C<TextBlock>("GroupSearchStatus").Text = _searchStatus?.IsError == true ? null : _searchStatus?.Render();
    }
}

internal static class ReaderGroupsPrompt
{
    internal static async Task<bool> ShowAsync(Window owner, ReaderGroupsDialog.PresentationText message,
        ReaderGroupsDialog.PresentationText accept, ReaderGroupsDialog.PresentationText cancel, bool danger = true)
    {
        // R15 modal pass: delegate prompt chrome, danger styling, Escape and platform button order to DialogPrompt,
        // while keeping synchronous language-change invalidation so stale-language prose can never be confirmed.
        DialogPrompt.Parts parts = DialogPrompt.Build(Texts.T("readerGroups.title"), message.Render(), accept.Render(), cancel.Render(), danger);
        Window prompt = parts.Window;
        bool closed = false;
        // Invalidate before dispatch: a queued click cannot approve old-language prose.
        using LanguageLifetime language = new(() =>
            Dispatcher.UIThread.Post(() => { if (!closed) prompt.Close(false); }));
        prompt.Closed += (_, _) => closed = true;
        try
        {
            if (!language.IsCurrent) return false;
            bool accepted = await prompt.ShowDialog<bool>(owner);
            return accepted && language.IsCurrent;
        }
        finally { closed = true; }
    }

    internal sealed class LanguageLifetime : IDisposable
    {
        private readonly Action _dismiss;
        private int _invalidated;
        internal LanguageLifetime(Action dismiss) { _dismiss = dismiss; Texts.Changed += Changed; }
        internal bool IsCurrent => Volatile.Read(ref _invalidated) == 0;
        private void Changed(object? sender, EventArgs e)
        {
            Interlocked.Exchange(ref _invalidated, 1);
            _dismiss();
        }
        public void Dispose() => Texts.Changed -= Changed;
    }
}
