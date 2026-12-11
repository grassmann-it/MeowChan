using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Tags;

namespace MeowChan;

/// <summary>
/// Rename, merge and delete own tags. Deleting asks first, names how many threads and media versions lose
/// the tag, and keeps "Keep tag" as the focused default. Merging (two or more selected tags, Merge…) picks the
/// target, previews what changes and asks before it writes; it can be undone here as one step while nothing else
/// changed. A selected tag lists its other names (aliases), and probable duplicates are offered as suggestions only.
/// Every change is bound to the listed revision.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001",
    Justification = "The Closed handler disposes the command router at the end of the dialog lifetime.")]
internal sealed class TagManagerDialog : Window
{
    private const string ManageRatingsCommand = "media.rating.manage";
    private readonly TagManagerSession _session;
    private readonly TextBlock _intro = new() { TextWrapping = TextWrapping.Wrap };
    private readonly WorkspaceEmptyState _empty = WorkspaceEmptyState.Create("TagManagerEmpty", string.Empty, sentenceName: "TagManagerEmptyText");
    private readonly Grid _populated = new() { Name = "TagManagerPopulated", RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = WorkspaceMetrics.Space8 };
    private readonly Grid _split = new();
    private bool? _stackedLayout;
    private readonly ScrollViewer _detailScroll = new()
    {
        Name = "TagManagerDetailScroll",
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private readonly SearchBox _search = new() { Name = "TagManagerSearch" };
    private readonly Button _clearSearch = new() { Name = "TagManagerClearSearch", HorizontalAlignment = HorizontalAlignment.Center };
    // Only offered when the manager was opened for a thread (reader, large reader); starts ticked, the user can untick it.
    private readonly CheckBox _scopeOnly = new() { Name = "TagManagerScopeOnly", IsVisible = false };
    private readonly WorkspaceEmptyState _filteredEmpty;
    private readonly WorkspaceEmptyState _selectionEmpty = new()
    {
        Name = "TagManagerSelectionEmptyState", IsVisible = false
    };
    private readonly Control _selectedCard;
    private readonly ListBox _list = new() { Name = "TagManagerList", SelectionMode = SelectionMode.Multiple };
    private readonly TextBlock _selectHint = new() { Name = "TagManagerSelectHint", TextWrapping = TextWrapping.Wrap, Classes = { "workspace-help" } };
    private readonly ComboBox _sort = TagSortChoice.Create("TagManagerSort", TagListSort.Uses);
    private readonly TextBox _name = new() { Name = "TagManagerName" };
    private readonly Button _rename = new() { Name = "TagManagerRename" };
    private readonly Button _delete = new() { Name = "TagManagerDelete", Classes = { "danger" } };
    private readonly StackPanel _confirm = new() { Name = "TagManagerConfirm", Spacing = WorkspaceMetrics.Space8, IsVisible = false };
    private readonly TextBlock _confirmText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _confirmDelete = new() { Name = "TagManagerConfirmDelete", Classes = { "danger" } };
    private readonly Button _keep = new() { Name = "TagManagerKeep" };
    private readonly TextBlock _status = new() { Name = "TagManagerStatus", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _error = new() { Name = "TagManagerError", TextWrapping = TextWrapping.Wrap };
    private readonly Button _close = new() { Name = "TagManagerClose" };
    private readonly Button _artistOverview = new() { Name = "TagManagerArtistOverview" };
    private readonly Button _manageRatings = new() { Name = "TagManagerManageRatings", IsVisible = false };
    // Orphaned local media tag assignments: shown and removable explicitly, never retargeted.
    private readonly StackPanel _orphans = new() { Name = "TagManagerOrphans", Spacing = WorkspaceMetrics.Space8 };
    private readonly TextBlock _orphanText = new() { Name = "TagManagerOrphanText", TextWrapping = TextWrapping.Wrap, Classes = { "workspace-help" } };
    private readonly Button _orphanCheck = new() { Name = "TagManagerOrphanCheck" };
    private readonly Button _orphanRemove = new() { Name = "TagManagerOrphanRemove" };
    // Merge: the question with target, preview and the safe Cancel as default; Undo merge after it.
    private readonly Button _merge = new() { Name = "TagManagerMerge" };
    private readonly StackPanel _mergePanel = new() { Name = "TagManagerMergePanel", Spacing = WorkspaceMetrics.Space8, IsVisible = false };
    private readonly TextBlock _mergeTargetLabel = new() { Classes = { "workspace-field-label" } };
    private readonly ComboBox _mergeTarget = new() { Name = "TagManagerMergeTarget", MinWidth = WorkspaceMetrics.FormFieldMinWidth, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _mergeTargetName = new() { Name = "TagManagerMergeTargetName", TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _mergePreview = new() { Name = "TagManagerMergePreview", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _mergeNote = new() { Name = "TagManagerMergeNote", TextWrapping = TextWrapping.Wrap, Classes = { "workspace-help" } };
    private readonly Button _mergeConfirm = new() { Name = "TagManagerMergeConfirm", Classes = { "primary" } };
    private readonly Button _mergeCancel = new() { Name = "TagManagerMergeCancel" };
    private readonly Button _undoMerge = new() { Name = "TagManagerUndoMerge", IsVisible = false };
    // Parent tags of the one selected tag.
    private readonly StackPanel _parents = new() { Name = "TagManagerParents", Spacing = WorkspaceMetrics.Space8 };
    private readonly TextBlock _parentTitle = new() { TextWrapping = TextWrapping.Wrap, Classes = { "section-title" } };
    private readonly ListBox _parentList = new() { Name = "TagManagerParentList", MaxHeight = 120 };
    private readonly ComboBox _parentPicker = new() { Name = "TagManagerParentPicker", MinWidth = WorkspaceMetrics.FormFieldMinWidth, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _parentAdd = new() { Name = "TagManagerParentAdd" };
    private readonly Button _parentRemove = new() { Name = "TagManagerParentRemove" };
    // Other names of the one selected tag.
    private readonly StackPanel _aliases = new() { Name = "TagManagerAliases", Spacing = WorkspaceMetrics.Space8 };
    private readonly TextBlock _aliasTitle = new() { TextWrapping = TextWrapping.Wrap, Classes = { "section-title" } };
    private readonly ListBox _aliasList = new() { Name = "TagManagerAliasList", MaxHeight = 120 };
    private readonly TextBox _aliasName = new() { Name = "TagManagerAliasName" };
    private readonly Button _aliasAdd = new() { Name = "TagManagerAliasAdd" };
    private readonly Button _aliasRemove = new() { Name = "TagManagerAliasRemove" };
    // Probable duplicates: suggestions only.
    private readonly StackPanel _duplicates = new() { Name = "TagManagerDuplicates", Spacing = WorkspaceMetrics.Space8 };
    private readonly TextBlock _duplicateTitle = new() { TextWrapping = TextWrapping.Wrap, Classes = { "section-title" } };
    private readonly ListBox _duplicateList = new() { Name = "TagManagerDuplicateList", MaxHeight = 160 };
    private readonly Button _duplicateMerge = new() { Name = "TagManagerDuplicateMerge" };
    private readonly Control _confirmCard;
    private readonly Control _mergeCard;
    private readonly Control _parentCard;
    private readonly Control _aliasCard;
    private readonly Control _duplicateCard;
    private readonly Control _orphanCard;
    private readonly HashSet<TagId> _selectedIds = new();
    private PrivateTagStoreSnapshot? _prunedSnapshot;
    private string? _duplicateLanguage;
    private bool _rebindDuplicates;
    private bool _additiveSelection;
    private IReadOnlyList<TagId>? _merging;
    private IReadOnlyList<TagId>? _confirming;
    private bool _refreshing;
    private bool _closed;

    internal TagManagerSession Session => _session;
    internal WorkspaceEmptyState EmptyState => _empty;
    internal SearchBox SearchInput => _search;
    internal WorkspaceEmptyState FilteredEmptyState => _filteredEmpty;
    internal Button ClearSearchButton => _clearSearch;
    /// <summary>"Only tags of this thread": visible only for a manager opened with a thread.</summary>
    internal CheckBox ScopeOnlyCheck => _scopeOnly;
    internal ListBox List => _list;
    /// <summary>Most used first (the default) or A–Z.</summary>
    internal ComboBox SortChoice => _sort;
    internal TextBox NameInput => _name;
    internal Button RenameButton => _rename;
    internal Button DeleteButton => _delete;
    internal StackPanel ConfirmPanel => _confirm;
    internal TextBlock ConfirmText => _confirmText;
    internal Button ConfirmDeleteButton => _confirmDelete;
    internal Button KeepButton => _keep;
    internal TextBlock Status => _status;
    internal Button MergeButton => _merge;
    internal StackPanel MergePanel => _mergePanel;
    internal ComboBox MergeTarget => _mergeTarget;
    internal TextBlock MergeTargetName => _mergeTargetName;
    internal TextBlock MergePreview => _mergePreview;
    internal TextBlock MergeNote => _mergeNote;
    internal Button MergeConfirmButton => _mergeConfirm;
    internal Button MergeCancelButton => _mergeCancel;
    internal Button UndoMergeButton => _undoMerge;
    internal StackPanel AliasPanel => _aliases;
    internal ListBox AliasList => _aliasList;
    internal TextBox AliasName => _aliasName;
    internal Button AliasAddButton => _aliasAdd;
    internal Button AliasRemoveButton => _aliasRemove;
    internal StackPanel DuplicatePanel => _duplicates;
    internal ListBox DuplicateList => _duplicateList;
    internal Button DuplicateMergeButton => _duplicateMerge;
    private readonly Func<CancellationToken, Task<IReadOnlyList<ArtistOverviewRow>>>? _readArtists;
    private readonly CancellationToken _lifetime;
    private readonly CommandRouter _commands;
    private CancellationTokenSource? _artistLoading;
    private ArtistOverviewDialog? _artistWindow;
    internal MediaFilterTerm? ArtistFilter { get; private set; }

    internal TagManagerDialog(TagManagerSession session, Func<CancellationToken, Task<IReadOnlyList<ArtistOverviewRow>>>? readArtists = null,
        CancellationToken lifetime = default, Func<Window, Task>? manageRatings = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _readArtists = readArtists;
        _lifetime = lifetime;
        Name = "TagManagerDialog";
        _commands = new CommandRouter(this);
        if (manageRatings != null)
        {
            _manageRatings.IsVisible = true;
            AutomationProperties.SetAutomationId(_manageRatings, _manageRatings.Name);
            void OpenRatings() => OpenActions.Start(() => manageRatings(this), ManageRatingsCommand);
            _manageRatings.Command = new DelegateCommand(OpenRatings);
            _commands.RegisterOwned(new(ManageRatingsCommand, this, () => IsVisible && !_closed,
                () => _manageRatings.IsEnabled, OpenRatings));
            KeyDown += (_, e) =>
            {
                using var context = EffectiveShortcutBindings.EnterKeyContext("dialog:tag-manager");
                _commands.Route(e);
            };
        }
        // R15 modal pass: L-step master-detail layout with fillBody so the virtualized tag list grows with the window.
        DialogWindow.Configure(this, DialogSize.L, modal: true);
        this[!BackgroundProperty] = new DynamicResourceExtension("Workspace.Background");
        this[!ForegroundProperty] = new DynamicResourceExtension("Workspace.Text");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(_confirmText, "tags.manage.delete.message");
        AutomationProperties.SetHeadingLevel(_parentTitle, 2);
        AutomationProperties.SetHeadingLevel(_aliasTitle, 2);
        AutomationProperties.SetHeadingLevel(_duplicateTitle, 2);

        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(_parentList, ScrollBarVisibility.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(_aliasList, ScrollBarVisibility.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(_duplicateList, ScrollBarVisibility.Disabled);
        _list.ItemTemplate = new FuncDataTemplate<TagManagerRow>((row, _) => new TextBlock
        {
            Text = row == null ? "" : Texts.T("tags.manage.row", row.Name, row.Threads, row.Media),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(WorkspaceMetrics.Space4), Classes = { "tnum" }
        });
        var edit = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8 };
        edit.Children.Add(_name); edit.Children.Add(_rename); Grid.SetColumn(_rename, 1);
        var actions = new WrapPanel { Classes = { "workspace-tool-group" } };
        actions.Children.Add(_delete); actions.Children.Add(_merge); actions.Children.Add(_undoMerge);
        _selectedCard = DialogSections.Section(null, new StackPanel { Spacing = WorkspaceMetrics.Space8, Children = { edit, actions } });

        var confirmActions = new WrapPanel { Classes = { "workspace-tool-group" } };
        foreach (Control action in DialogFooter.Order(_confirmDelete, [_keep])) confirmActions.Children.Add(action);
        _confirm.Children.Add(_confirmText); _confirm.Children.Add(confirmActions);
        _confirmCard = DialogSections.WarningCard(_confirm);
        _confirmCard.IsVisible = false;

        // Two targets can share a long prefix: the opened list wraps each name in full, the closed field shortens it at the dialog's
        // minimum width (its tooltip carries the whole name), and the chosen name stands in full below before anything is confirmed.
        _mergeTarget.ItemTemplate = new FuncDataTemplate<TagManagerRow>((row, _) => new TextBlock { Text = row?.Name ?? string.Empty, TextWrapping = TextWrapping.Wrap });
        _mergeTarget.SelectionBoxItemTemplate = new FuncDataTemplate<TagManagerRow>((row, _) => new TrimTipTextBlock { Text = row?.Name ?? string.Empty });
        AutomationProperties.SetLabeledBy(_mergeTarget, _mergeTargetLabel);
        AutomationProperties.SetLabeledBy(_mergeTargetName, _mergeTargetLabel);
        var mergeTargetField = new StackPanel { Classes = { "workspace-field" }, Children = { _mergeTargetLabel, _mergeTarget } };
        var mergeActions = new WrapPanel { Classes = { "workspace-tool-group" } };
        foreach (Control action in DialogFooter.Order(_mergeConfirm, [_mergeCancel])) mergeActions.Children.Add(action);
        _mergePanel.Children.Add(mergeTargetField); _mergePanel.Children.Add(_mergeTargetName); _mergePanel.Children.Add(_mergePreview);
        _mergePanel.Children.Add(_mergeNote); _mergePanel.Children.Add(mergeActions);
        _mergeCard = DialogSections.Section(null, _mergePanel);
        _mergeCard.IsVisible = false;

        _parentList.ItemTemplate = new FuncDataTemplate<TagManagerRow>((row, _) => new TextBlock
        {
            Text = row?.Name ?? string.Empty, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(WorkspaceMetrics.Space4)
        });
        _parentPicker.ItemTemplate = new FuncDataTemplate<TagManagerRow>((row, _) => new TextBlock
        {
            Text = row?.Name ?? string.Empty, TextWrapping = TextWrapping.Wrap
        });
        _parentPicker.SelectionBoxItemTemplate = new FuncDataTemplate<TagManagerRow>((row, _) => new TrimTipTextBlock { Text = row?.Name ?? string.Empty });
        var parentEdit = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8 };
        parentEdit.Children.Add(_parentPicker); parentEdit.Children.Add(_parentAdd); Grid.SetColumn(_parentAdd, 1);
        _parentRemove.HorizontalAlignment = HorizontalAlignment.Left;
        _parents.Children.Add(_parentTitle); _parents.Children.Add(_parentList); _parents.Children.Add(parentEdit); _parents.Children.Add(_parentRemove);
        _parentCard = DialogSections.Section(null, _parents);
        _parentCard.IsVisible = false;
        _aliasList.ItemTemplate = new FuncDataTemplate<PrivateTagAlias>((alias, _) => new TextBlock
        {
            Text = alias?.Name.Display ?? string.Empty, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(WorkspaceMetrics.Space4)
        });
        var aliasEdit = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8 };
        aliasEdit.Children.Add(_aliasName); aliasEdit.Children.Add(_aliasAdd); Grid.SetColumn(_aliasAdd, 1);
        _aliasRemove.HorizontalAlignment = HorizontalAlignment.Left;
        _aliases.Children.Add(_aliasTitle); _aliases.Children.Add(_aliasList); _aliases.Children.Add(aliasEdit); _aliases.Children.Add(_aliasRemove);
        _aliasCard = DialogSections.Section(null, _aliases);
        _aliasCard.IsVisible = false;

        _duplicateList.ItemTemplate = new FuncDataTemplate<TagDuplicateGroup>((group, _) => new TextBlock
        {
            Text = group == null ? string.Empty : DuplicateText(group), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(WorkspaceMetrics.Space4)
        });
        _duplicateMerge.HorizontalAlignment = HorizontalAlignment.Left;
        _duplicates.Children.Add(_duplicateTitle); _duplicates.Children.Add(_duplicateList); _duplicates.Children.Add(_duplicateMerge);
        _duplicateCard = DialogSections.Section(null, _duplicates);
        _duplicateCard.IsVisible = false;

        var orphanActions = new WrapPanel { Classes = { "workspace-tool-group" } };
        orphanActions.Children.Add(_orphanCheck); orphanActions.Children.Add(_orphanRemove);
        _orphans.Children.Add(_orphanText); _orphans.Children.Add(orphanActions);
        _orphanCard = DialogSections.Section(null, _orphans);
        _orphanCard.IsVisible = false;

        _filteredEmpty = WorkspaceEmptyState.Create("TagManagerFilteredEmpty", string.Empty, _clearSearch, sentenceName: "TagManagerFilteredEmptyText");
        _filteredEmpty.IsVisible = false;
        AutomationProperties.SetLiveSetting(_filteredEmpty.Sentence!, AutomationLiveSetting.Polite);

        var filterRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8 };
        _search.VerticalAlignment = VerticalAlignment.Center;
        _search.HorizontalAlignment = HorizontalAlignment.Stretch;
        filterRow.Children.Add(_search);
        filterRow.Children.Add(_sort); Grid.SetColumn(_sort, 1);
        var listArea = new Grid();
        listArea.Children.Add(_list);
        listArea.Children.Add(_filteredEmpty);
        var leftPane = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = WorkspaceMetrics.Space8 };
        leftPane.Children.Add(_scopeOnly);
        leftPane.Children.Add(listArea); Grid.SetRow(listArea, 1);
        leftPane.Children.Add(_selectHint); Grid.SetRow(_selectHint, 2);

        var detail = new StackPanel { Classes = { "workspace-dialog-content" } };
        detail.Children.Add(_selectionEmpty);
        detail.Children.Add(_selectedCard);
        detail.Children.Add(_confirmCard);
        detail.Children.Add(_mergeCard);
        detail.Children.Add(_parentCard);
        detail.Children.Add(_aliasCard);
        detail.Children.Add(_duplicateCard);
        detail.Children.Add(_orphanCard);
        _detailScroll.Content = detail;

        _split.Children.Add(leftPane);
        _split.Children.Add(_detailScroll);
        _populated.Children.Add(filterRow);
        _populated.Children.Add(_split); Grid.SetRow(_split, 1);

        var body = new Grid();
        _empty.IsVisible = false;
        body.Children.Add(_empty);
        body.Children.Add(_populated);
        var footer = DialogFooter.Build(_close, leading: new[] { _artistOverview, _manageRatings }, status: _status, statusAbove: true);
        DialogWindow.Frame(this, DialogFrame.Build(DialogSections.Subtitle(_intro), DialogFrame.Body(body), footer, DialogFrame.ErrorStrip(_error), fillBody: true),
            modal: true, captionName: "TagManagerChrome");

        _search.QueryChanged += OnSearchQueryChanged;
        _scopeOnly.IsCheckedChanged += OnScopeChanged;
        _clearSearch.Click += OnClearSearch;
        _list.AddHandler(PointerPressedEvent, OnListPointerPressed, RoutingStrategies.Tunnel);
        _list.AddHandler(PointerPressedEvent, OnListPointerPressedFinished, RoutingStrategies.Bubble, handledEventsToo: true);
        _list.AddHandler(PointerReleasedEvent, OnListPointerReleased, RoutingStrategies.Tunnel);
        _list.AddHandler(PointerReleasedEvent, OnListPointerReleasedFinished, RoutingStrategies.Bubble, handledEventsToo: true);
        _list.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
        _list.AddHandler(KeyDownEvent, OnListKeyDownFinished, RoutingStrategies.Bubble, handledEventsToo: true);
        _list.SelectionChanged += OnSelection;
        _sort.SelectionChanged += OnSortChanged;
        // TextProperty, not TextChanged: Avalonia defers TextChanged, so immediate button-state checks and Enter would see stale IsEnabled.
        _name.PropertyChanged += OnDraftTextPropertyChanged;
        _aliasName.PropertyChanged += OnDraftTextPropertyChanged;
        foreach (Button button in new[] { _rename, _delete, _merge, _parentAdd, _parentRemove, _aliasAdd, _aliasRemove, _duplicateMerge, _orphanCheck, _orphanRemove })
            ToolTip.SetShowOnDisabled(button, true);
        MeowChan.Desktop.Controls.IconButtons.WithText(_rename, "edit-2"); // I1b: Rename carries a catalog icon; Delete and its confirmation stay text (no trash icon in the catalog).
        IconButtons.WithText(_merge, "layers");
        IconButtons.WithText(_duplicateMerge, "layers");
        IconButtons.WithText(_undoMerge, "corner-up-left");
        IconButtons.WithText(_artistOverview, "list");
        IconButtons.WithText(_parentAdd, "plus");
        IconButtons.WithText(_parentRemove, "minus");
        IconButtons.WithText(_aliasAdd, "plus");
        IconButtons.WithText(_aliasRemove, "minus");
        IconButtons.WithText(_orphanCheck, "search");
        IconButtons.WithText(_orphanRemove, "minus");
        _rename.Click += OnRename; _delete.Click += OnDelete; _confirmDelete.Click += OnConfirmDelete;
        _keep.Click += OnKeep; _close.Click += OnClose; _artistOverview.Click += OnArtistOverview;
        _parentAdd.Click += OnParentAdd; _parentRemove.Click += OnParentRemove; _parentList.SelectionChanged += OnParentSelection; _parentPicker.SelectionChanged += OnParentSelection;
        _orphanCheck.Click += OnOrphanCheck; _orphanRemove.Click += OnOrphanRemove;
        _merge.Click += OnMerge; _mergeConfirm.Click += OnConfirmMerge; _mergeCancel.Click += OnCancelMerge; _undoMerge.Click += OnUndoMerge;
        _mergeTarget.SelectionChanged += OnMergeTargetChanged;
        _mergeTarget.AddHandler(KeyDownEvent, OnMergeTargetKey, RoutingStrategies.Tunnel);
        _aliasAdd.Click += OnAliasAdd; _aliasRemove.Click += OnAliasRemove; _duplicateMerge.Click += OnDuplicateMerge;
        _aliasList.SelectionChanged += OnAliasSelection; _duplicateList.SelectionChanged += OnDuplicateSelection;
        ListRowActions.OnActivate(_duplicateList, ActivateDuplicateMerge);
        _name.AddHandler(KeyDownEvent, OnNameKey, RoutingStrategies.Tunnel);
        _aliasName.AddHandler(KeyDownEvent, OnAliasKey, RoutingStrategies.Tunnel);
        // Escape first withdraws a pending delete or merge question (the safe answer), then closes.
        DialogEscape.Attach(this, () =>
        {
            if (_merging != null) { OnCancelMerge(this, new RoutedEventArgs()); return true; }
            if (_confirming == null) return false;
            OnKeep(this, new RoutedEventArgs()); return true;
        });
        Opened += OnOpened; Closed += OnClosed; SizeChanged += OnSizeChanged;
        _session.Updated += OnSessionUpdated; Texts.Changed += OnLanguageChanged;
        ArrangeLayout();
        Refresh();
    }

    private void OnSizeChanged(object? sender, SizeChangedEventArgs e) => ArrangeLayout();

    private void ArrangeLayout()
    {
        double width = ClientSize.Width > 0 ? ClientSize.Width : Width;
        bool stacked = width < 580;
        if (_stackedLayout == stacked) return;
        _stackedLayout = stacked;
        _split.ColumnDefinitions = new ColumnDefinitions(stacked ? "*" : "1.1*,*");
        _split.RowDefinitions = new RowDefinitions(stacked ? "*,*" : "*");
        _split.ColumnSpacing = stacked ? 0 : WorkspaceMetrics.Space16;
        _split.RowSpacing = stacked ? WorkspaceMetrics.Space12 : 0;
        Grid.SetColumn(_detailScroll, stacked ? 0 : 1);
        Grid.SetRow(_detailScroll, stacked ? 1 : 0);
    }

    /// <summary>The one selected tag; null when none or several are selected (rename and aliases need exactly one).</summary>
    private TagManagerRow? Selected => _selectedIds.Count == 1
        ? _session.Rows.FirstOrDefault(row => _selectedIds.Contains(row.Id))
        : null;

    /// <summary>The selected tags in the current scope, including ones hidden by the text search.</summary>
    private IReadOnlyList<TagManagerRow> SelectedRows => _selectedIds.Count == 0
        ? Array.Empty<TagManagerRow>()
        : _session.ScopedRows().Where(row => _selectedIds.Contains(row.Id)).ToArray();

    private static string DuplicateText(TagDuplicateGroup group) => Texts.T(group.Reason == TagDuplicateReason.Spelling
        ? "tags.duplicates.spelling" : "tags.duplicates.similar", string.Join(", ", group.Tags.Select(tag => tag.Name.Display)));

    private static bool IsMultiSelectModifier(KeyModifiers modifiers) =>
        (modifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Shift)) != 0;

    internal static bool IsDeleteKey(Key key, KeyModifiers modifiers, bool isMacOS) =>
        modifiers == KeyModifiers.None && (key == Key.Delete || (isMacOS && key == Key.Back));

    private void OnListPointerPressed(object? sender, PointerPressedEventArgs e) => _additiveSelection = IsMultiSelectModifier(e.KeyModifiers);
    private void OnListPointerPressedFinished(object? sender, PointerPressedEventArgs e) => _additiveSelection = false;
    private void OnListPointerReleased(object? sender, PointerReleasedEventArgs e) => _additiveSelection = IsMultiSelectModifier(e.KeyModifiers);
    private void OnListPointerReleasedFinished(object? sender, PointerReleasedEventArgs e) => _additiveSelection = false;
    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        _additiveSelection = IsMultiSelectModifier(e.KeyModifiers);
        if (e.Handled || _closed) return;
        if (IsDeleteKey(e.Key, e.KeyModifiers, OperatingSystem.IsMacOS()))
        {
            if (_delete.IsEnabled)
            {
                e.Handled = true;
                OnDelete(_list, new RoutedEventArgs());
            }
            return;
        }
        if (e.Key == Key.F2 && e.KeyModifiers == KeyModifiers.None)
        {
            if (Selected != null && _name.IsEnabled && _confirming == null && _merging == null)
            {
                e.Handled = true;
                _name.Focus();
                _name.SelectAll();
            }
        }
    }
    private void OnListKeyDownFinished(object? sender, KeyEventArgs e) => _additiveSelection = false;
    private void OnSearchQueryChanged(object? sender, EventArgs e) { if (!_closed && !_refreshing) Refresh(); }
    private void OnClearSearch(object? sender, RoutedEventArgs e) => _search.ClearAndFocus();

    private void OnScopeChanged(object? sender, RoutedEventArgs e)
    {
        if (_closed || _refreshing) return;
        _session.SetScopeActive(_scopeOnly.IsChecked == true);
        if (_session.ScopeActive) _selectedIds.IntersectWith(_session.ScopeTagIds());
        _merging = null; _confirming = null;
        Refresh();
    }
    private void OnSortChanged(object? sender, SelectionChangedEventArgs e) { if (!_refreshing) Refresh(); }
    private void OnDraftTextPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (!_closed && !_refreshing && e.Property == TextBox.TextProperty) UpdateActionStates();
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        if (_populated.IsVisible) _list.Focus();
        else _close.Focus();
    }
    private void OnSessionUpdated() => Dispatcher.UIThread.Post(Refresh);
    private void OnLanguageChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (_closed) return;
        _rebindDuplicates = true;
        Refresh();
    });

    private void OnSelection(object? sender, SelectionChangedEventArgs e)
    {
        if (_refreshing) return;
        if (_additiveSelection)
        {
            foreach (TagManagerRow removed in e.RemovedItems.OfType<TagManagerRow>()) _selectedIds.Remove(removed.Id);
            foreach (TagManagerRow added in e.AddedItems.OfType<TagManagerRow>()) _selectedIds.Add(added.Id);
        }
        else
        {
            _selectedIds.Clear();
            foreach (TagManagerRow row in _list.SelectedItems?.OfType<TagManagerRow>() ?? Enumerable.Empty<TagManagerRow>())
                _selectedIds.Add(row.Id);
        }
        // A different tag: never carry a pending delete or merge question or an edited name over to it.
        _confirming = null;
        _merging = null;
        _session.ClearMessage();
        _name.Text = Selected?.Name ?? string.Empty;
        Refresh();
    }

    private async void OnRename(object? sender, RoutedEventArgs e)
    {
        if (Selected is { } row) await _session.RenameAsync(row.Id, _name.Text);
    }

    private async void OnNameKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || !_rename.IsEffectivelyEnabled) return;
        e.Handled = true;
        if (Selected is { } row) await _session.RenameAsync(row.Id, _name.Text);
    }

    private void OnDelete(object? sender, RoutedEventArgs e)
    {
        TagManagerRow[] rows = SelectedRows.ToArray();
        if (rows.Length == 0 || (rows.Length > 1 && !_session.CanDeleteMany)) return;
        _merging = null;
        _confirming = rows.Select(row => row.Id).ToArray();
        _session.ClearMessage(); // An older outcome must not sit under a new question.
        Refresh();
        _keep.Focus(); // The safe answer is the default.
    }

    private async void OnConfirmDelete(object? sender, RoutedEventArgs e)
    {
        // Only the tags the question was asked about, and only while they are still the selection.
        if (_confirming is not { Count: > 0 } ids
            || !SelectedRows.Select(row => row.Id).ToHashSet().SetEquals(ids)) { _confirming = null; Refresh(); return; }
        _confirming = null;
        if (ids.Count == 1) await _session.DeleteAsync(ids[0]);
        else await _session.DeleteManyAsync(ids);
    }

    private void OnKeep(object? sender, RoutedEventArgs e)
    {
        _confirming = null;
        Refresh();
        if (_list.IsVisible) _list.Focus(); else _search.Focus();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    private async void OnArtistOverview(object? sender, RoutedEventArgs e)
    {
        if (_readArtists is null || _artistLoading is not null) return;
        using CancellationTokenSource loading = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        _artistLoading = loading;
        UpdateActionStates();
        _status.Text = Texts.T("tags.artist.loading");
        try
        {
            IReadOnlyList<ArtistOverviewRow> rows = await _readArtists(loading.Token);
            if (_closed || loading.IsCancellationRequested) return;
            _status.Text = null;
            _artistWindow = new ArtistOverviewDialog(rows);
            ArtistFilter = await DialogWindow.ShowActiveDialogAsync<MediaFilterTerm?>(_artistWindow, this);
            if (!_closed && ArtistFilter is not null) Close();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (!_closed) _status.Text = Texts.T("tags.artist.loadFailed");
        }
        finally
        {
            _artistWindow = null;
            _artistLoading = null;
            if (!_closed) UpdateActionStates();
        }
    }

    private void OnMerge(object? sender, RoutedEventArgs e) => AskMerge(SelectedRows.Select(row => row.Id).ToArray());

    /// <summary>Opens the merge question for these tags (two or more), with the most used one as the proposed target.</summary>
    private void AskMerge(IReadOnlyList<TagId> tags)
    {
        if (!_session.CanMerge || tags.Count < 2) return;
        _confirming = null;
        _merging = tags;
        _session.ClearMessage();
        TagId? target = _session.DefaultMergeTarget(tags);
        _refreshing = true;
        try
        {
            TagManagerRow[] rows = _session.ScopedRows().Where(row => tags.Contains(row.Id)).ToArray();
            _mergeTarget.ItemsSource = rows;
            _mergeTarget.SelectedItem = rows.FirstOrDefault(row => row.Id == target);
        }
        finally { _refreshing = false; }
        Refresh();
        _mergeCancel.Focus(); // The safe answer is the default.
    }

    private void OnMergeTargetChanged(object? sender, SelectionChangedEventArgs e) { if (!_refreshing) Refresh(); }

    private void OnMergeTargetKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.F4 || e.KeyModifiers != KeyModifiers.None
            || _merging == null || !_mergeTarget.IsEffectivelyEnabled) return;
        _mergeTarget.IsDropDownOpen = !_mergeTarget.IsDropDownOpen;
        e.Handled = true;
    }

    private async void OnConfirmMerge(object? sender, RoutedEventArgs e)
    {
        // The target and every source must still be selected within the current scope.
        if (_merging is not { } tags || _mergeTarget.SelectedItem is not TagManagerRow target
            || !tags.Contains(target.Id) || !SelectedRows.Select(row => row.Id).ToHashSet().SetEquals(tags))
        {
            _merging = null;
            Refresh();
            return;
        }
        _merging = null;
        await _session.MergeAsync(tags, target.Id);
        if (_closed) return;
        // The target stays selected so its new other names show at once.
        _refreshing = true;
        try
        {
            _selectedIds.Clear();
            _list.SelectedItems?.Clear();
            if (_session.Rows.FirstOrDefault(row => row.Id == target.Id) is { } row)
            {
                _selectedIds.Add(row.Id);
                _name.Text = row.Name;
            }
        }
        finally { _refreshing = false; }
        Refresh();
        if (_undoMerge.IsVisible) _undoMerge.Focus(); else if (_list.IsVisible) _list.Focus(); else _search.Focus();
    }

    private void OnCancelMerge(object? sender, RoutedEventArgs e)
    {
        _merging = null;
        Refresh();
        if (_list.IsVisible) _list.Focus(); else _search.Focus();
    }

    private async void OnUndoMerge(object? sender, RoutedEventArgs e)
    {
        await _session.UndoMergeAsync();
        if (!_closed) { if (_list.IsVisible) _list.Focus(); else _search.Focus(); }
    }

    private async void OnAliasAdd(object? sender, RoutedEventArgs e) => await AddAliasAsync();

    private async void OnAliasKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || !_aliasAdd.IsEffectivelyEnabled) return;
        e.Handled = true;
        await AddAliasAsync();
    }

    private async System.Threading.Tasks.Task AddAliasAsync()
    {
        if (Selected is not { } row || string.IsNullOrWhiteSpace(_aliasName.Text)) return;
        string text = _aliasName.Text;
        await _session.AddAliasAsync(row.Id, text);
        if (!_session.MessageIsError && string.Equals(_aliasName.Text, text, StringComparison.Ordinal)) _aliasName.Text = string.Empty;
    }

    private async void OnAliasRemove(object? sender, RoutedEventArgs e)
    {
        if (_aliasList.SelectedItem is PrivateTagAlias alias) await _session.RemoveAliasAsync(alias.Name.Display);
    }

    private void OnAliasSelection(object? sender, SelectionChangedEventArgs e) { if (!_refreshing) Refresh(); }

    private void OnParentAdd(object? sender, RoutedEventArgs e)
    {
        if (Selected is not { } row || _parentPicker.SelectedItem is not TagManagerRow parent || parent.Id == row.Id) return;
        OpenActions.Start(() => _session.AddParentAsync(row.Id, parent.Id, _lifetime), "tag-manager.parent.add");
    }

    private void OnParentRemove(object? sender, RoutedEventArgs e)
    {
        if (Selected is not { } row || _parentList.SelectedItem is not TagManagerRow parent) return;
        OpenActions.Start(() => _session.RemoveParentAsync(row.Id, parent.Id, _lifetime), "tag-manager.parent.remove");
    }

    private void OnParentSelection(object? sender, SelectionChangedEventArgs e) { if (!_refreshing) UpdateActionStates(); }
    private void OnDuplicateSelection(object? sender, SelectionChangedEventArgs e) { if (!_refreshing) Refresh(); }

    /// <summary>Selects the tags of the chosen suggestion in the list and asks the merge question for them; nothing is merged yet.</summary>
    private void OnDuplicateMerge(object? sender, RoutedEventArgs e) => ActivateDuplicateMerge();

    private void ActivateDuplicateMerge()
    {
        if (_closed || !_duplicateMerge.IsEnabled || _duplicateList.SelectedItem is not TagDuplicateGroup group) return;
        TagId[] tags = group.Tags.Select(tag => tag.Id).ToArray();
        HashSet<TagId> ids = tags.ToHashSet();
        if (_session.ScopeActive && !ids.IsSubsetOf(_session.ScopeTagIds())) return;
        _selectedIds.Clear();
        _selectedIds.UnionWith(ids);
        _refreshing = true;
        try
        {
            _list.SelectedItems?.Clear();
            foreach (TagManagerRow row in _list.ItemsSource?.OfType<TagManagerRow>() ?? Enumerable.Empty<TagManagerRow>())
                if (ids.Contains(row.Id)) _list.SelectedItems?.Add(row);
            _name.Text = string.Empty;
        }
        finally { _refreshing = false; }
        AskMerge(tags);
    }

    /// <summary>The preview sentence and the note of the open merge question, or null when no valid merge is open.</summary>
    internal (string Preview, string Note)? MergeTexts()
    {
        if (_merging is not { } tags || _mergeTarget.SelectedItem is not TagManagerRow target
            || _session.Preview(tags, target.Id) is not { } preview) return null;
        return (Texts.T("tags.merge.preview", preview.Media, preview.Threads, preview.Target.Name, preview.MergedNames),
            Texts.T("tags.merge.note", preview.Target.Name));
    }

    private async void OnOrphanCheck(object? sender, RoutedEventArgs e) => await _session.CheckOrphansAsync();

    private async void OnOrphanRemove(object? sender, RoutedEventArgs e) => await _session.RemoveOrphansAsync();

    /// <summary>Called when the owning page ends; never leaves a modal behind.</summary>
    internal void CloseForLifetime()
    {
        _artistWindow?.Close();
        if (!_closed) Close();
    }

    private void Refresh()
    {
        if (_closed) return;
        Title = Texts.T("tags.manage.title");
        _intro.Text = Texts.T("tags.manage.intro");
        _search.PlaceholderText = Texts.T("tags.filter.add.search");
        _search.Debounce = _session.Rows.Count > TagToggleSurface.ImmediateFilterLimit ? TimeSpan.FromMilliseconds(150) : TimeSpan.Zero;
        AutomationProperties.SetName(_list, Texts.T("tags.manage.list"));
        _name.PlaceholderText = Texts.T("tags.manage.name");
        AutomationProperties.SetName(_name, Texts.T("tags.manage.name"));
        void LabelText(Button button, string text) { button.Content = text; AutomationProperties.SetName(button, text); }
        void Label(Button button, string key) => LabelText(button, Texts.T(key));
        Label(_clearSearch, "search.clear");
        _scopeOnly.Content = Texts.T("tags.manage.scope");
        AutomationProperties.SetName(_scopeOnly, Texts.T("tags.manage.scope"));
        _scopeOnly.IsVisible = _session.ScopeThread != null;
        _refreshing = true;
        try { _scopeOnly.IsChecked = _session.ScopeActive; }
        finally { _refreshing = false; }
        Label(_rename, "tags.manage.rename");
        _close.Content = Texts.T("action.close"); AutomationProperties.SetName(_close, Texts.T("action.close"));
        Label(_orphanCheck, "tags.manage.orphansCheck"); Label(_orphanRemove, "tags.manage.orphansRemove");
        Label(_merge, "tags.merge.open"); Label(_mergeConfirm, "tags.merge.confirm"); Label(_mergeCancel, "action.cancel");
        Label(_undoMerge, "tags.merge.undo"); Label(_aliasAdd, "tags.alias.add"); Label(_aliasRemove, "tags.alias.remove");
        Label(_duplicateMerge, "tags.duplicates.merge");
        Label(_artistOverview, "tags.manage.artistOverview");
        _artistOverview.IsVisible = _readArtists is not null;
        if (_manageRatings.IsVisible) CommandBindings.Apply(_manageRatings, ManageRatingsCommand, iconWithLabel: true);
        _selectHint.Text = Texts.T("tags.merge.selectHint", PlatformKeyNames.Primary());
        _mergeTargetLabel.Text = Texts.T("tags.merge.target");
        string targetName = (_mergeTarget.SelectedItem as TagManagerRow)?.Name ?? string.Empty;
        _mergeTargetName.Text = targetName;
        _mergeTargetName.IsVisible = targetName.Length > 0;
        AutomationProperties.SetName(_mergeTarget, targetName.Length == 0 ? Texts.T("tags.merge.target") : Texts.T("tags.merge.target") + ": " + targetName);
        _aliasName.PlaceholderText = Texts.T("tags.alias.name");
        AutomationProperties.SetName(_aliasName, Texts.T("tags.alias.name"));
        AutomationProperties.SetName(_aliasList, Texts.T("tags.alias.list"));
        AutomationProperties.SetName(_parentList, Texts.T("tags.parents.list"));
        AutomationProperties.SetName(_parentPicker, Texts.T("tags.parents.picker"));
        Label(_parentAdd, "tags.parents.add"); Label(_parentRemove, "tags.parents.remove");
        _duplicateTitle.Text = Texts.T("tags.duplicates.title");
        AutomationProperties.SetName(_duplicateList, Texts.T("tags.duplicates.title"));

        string query = (_search.Text ?? string.Empty).Trim();
        IReadOnlyList<TagManagerRow> scopedRows = _session.ScopedRows();
        int selectedBefore = _selectedIds.Count;
        if (!ReferenceEquals(_prunedSnapshot, _session.Snapshot))
        {
            if (_selectedIds.Count > 0)
            {
                _selectedIds.IntersectWith(scopedRows.Select(row => row.Id));
            }
            _prunedSnapshot = _session.Snapshot;
        }
        string? alias = (_aliasList.SelectedItem as PrivateTagAlias)?.Name.Key;
        TagDuplicateGroup? duplicate = _duplicateList.SelectedItem as TagDuplicateGroup;
        string language = Texts.Language;
        bool rebindDuplicates = _rebindDuplicates
            || (_duplicateLanguage != null && !string.Equals(_duplicateLanguage, language, StringComparison.Ordinal));
        _rebindDuplicates = false;
        IReadOnlyList<TagManagerRow> rows;
        _refreshing = true;
        try
        {
            TagSortChoice.Localize(_sort);
            rows = TagManagerRow.Sorted(FilterRows(scopedRows, query), TagSortChoice.Of(_sort));
            _list.ItemsSource = rows;
            _list.SelectedItems?.Clear();
            foreach (TagManagerRow row in rows) if (_selectedIds.Contains(row.Id)) _list.SelectedItems?.Add(row);
            IReadOnlyList<PrivateTagAlias> aliases = Selected is { } one ? _session.AliasesOf(one.Id) : Array.Empty<PrivateTagAlias>();
            _aliasList.ItemsSource = aliases;
            _aliasList.SelectedItem = aliases.FirstOrDefault(item => item.Name.Key == alias);
            IReadOnlyList<TagDuplicateGroup> groups = _session.CanMerge ? _session.Duplicates() : Array.Empty<TagDuplicateGroup>();
            if (!ReferenceEquals(_duplicateList.ItemsSource, groups))
            {
                _duplicateList.ItemsSource = groups;
                _duplicateLanguage = language;
                HashSet<TagId>? previous = duplicate?.Tags.Select(tag => tag.Id).ToHashSet();
                _duplicateList.SelectedItem = previous == null ? null : groups.FirstOrDefault(group => previous.SetEquals(group.Tags.Select(tag => tag.Id)));
            }
            else if (rebindDuplicates)
            {
                _duplicateLanguage = language;
                if (groups.Count > 0)
                {
                    _duplicateList.ItemsSource = null;
                    _duplicateList.ItemsSource = groups;
                    _duplicateList.SelectedItem = duplicate;
                }
            }
        }
        finally { _refreshing = false; }
        TagManagerRow? current = Selected;
        // A selected tag vanished (deleted here or elsewhere): drop its draft name and any stale delete question.
        if (current == null && selectedBefore == 1) _name.Text = string.Empty;
        if (_confirming != null && !_selectedIds.SetEquals(_confirming)) _confirming = null;
        // A merge question only stands for exactly the tags it was asked about, all still there.
        if (_merging != null && !_selectedIds.SetEquals(_merging)) _merging = null;

        bool ready = _session.Snapshot != null && !_session.Busy;
        bool asking = _confirming != null || _merging != null;
        _search.IsEnabled = _session.Snapshot != null;
        bool filteredEmpty = _session.Rows.Count > 0 && rows.Count == 0;
        // Nothing of this thread is tagged yet: say so (no search to clear), instead of "no match for ''".
        if (filteredEmpty) _filteredEmpty.Show(query.Length == 0 && _session.ScopeActive
            ? Texts.T("tags.manage.scope.none") : Texts.T("tags.filter.add.noMatch", query),
            query.Length == 0 && _session.ScopeActive ? null : _clearSearch);
        bool focusLeavesList = filteredEmpty && _list.IsVisible && _list.IsKeyboardFocusWithin;
        _list.IsVisible = !filteredEmpty;
        _filteredEmpty.IsVisible = filteredEmpty;
        if (focusLeavesList) _search.Focus(NavigationMethod.Tab);

        bool batchDeleteSelected = _selectedIds.Count >= 2 && _session.CanDeleteMany;
        LabelText(_delete, batchDeleteSelected ? Texts.T("tags.manage.deleteMany", _selectedIds.Count) : Texts.T("tags.manage.delete"));

        TagDeletePreview? deletePreview = _confirming is { Count: > 0 } ? _session.DeletePreview(_confirming) : null;
        _confirmCard.IsVisible = _confirm.IsVisible = deletePreview != null;
        if (deletePreview != null)
        {
            if (_confirming!.Count == 1 && current != null)
            {
                string message = Texts.T("tags.manage.confirm", current.Name, current.Threads, current.Media);
                if (deletePreview.HasAliases) message += "\n" + Texts.T("tags.manage.confirmAliases");
                _confirmText.Text = message;
                Label(_confirmDelete, "tags.manage.confirmDelete");
                Label(_keep, "tags.manage.keep");
            }
            else
            {
                string message = Texts.T("tags.manage.confirmMany", deletePreview.Tags.Count, deletePreview.Threads, deletePreview.Media);
                if (deletePreview.HasAliases) message += "\n" + Texts.T("tags.manage.confirmAliasesMany");
                _confirmText.Text = message;
                LabelText(_confirmDelete, Texts.T("tags.manage.confirmDeleteMany", deletePreview.Tags.Count));
                Label(_keep, "tags.manage.keepMany");
            }
        }
        else
        {
            Label(_confirmDelete, "tags.manage.confirmDelete");
            Label(_keep, "tags.manage.keep");
        }
        _confirmDelete.IsEnabled = _keep.IsEnabled = ready;
        // Merging: two or more selected tags, then the question with target, preview and note.
        _merge.IsVisible = _session.CanMerge;
        _selectHint.IsVisible = _session.CanMerge;
        (string Preview, string Note)? merge = MergeTexts();
        _mergePanel.IsVisible = merge != null;
        _mergeCard.IsVisible = _mergePanel.IsVisible;
        if (merge is { } texts) { _mergePreview.Text = texts.Preview; _mergeNote.Text = texts.Note; }
        _mergeConfirm.IsEnabled = ready && merge != null;
        _mergeCancel.IsEnabled = ready;
        _undoMerge.IsVisible = _session.CanUndoMerge;
        _undoMerge.IsEnabled = ready && !asking;
        _parents.IsVisible = _session.CanEditParents && current != null;
        _parentCard.IsVisible = _parents.IsVisible;
        if (current != null)
        {
            TagId? selectedParent = (_parentList.SelectedItem as TagManagerRow)?.Id;
            TagId? pendingParent = (_parentPicker.SelectedItem as TagManagerRow)?.Id;
            IReadOnlyList<TagManagerRow> parents = _session.ParentsOf(current.Id);
            _parentTitle.Text = Texts.T(parents.Count == 0 ? "tags.parents.titleNone" : "tags.parents.title", current.Name);
            _parentList.ItemsSource = parents;
            _parentList.SelectedItem = parents.FirstOrDefault(row => row.Id == selectedParent);
            _parentList.IsVisible = parents.Count > 0;
            _parentRemove.IsVisible = parents.Count > 0;
            TagManagerRow[] choices = _session.Rows.Where(row => row.Id != current.Id && !parents.Any(parent => parent.Id == row.Id)).ToArray();
            _parentPicker.ItemsSource = choices;
            _parentPicker.SelectedItem = choices.FirstOrDefault(row => row.Id == pendingParent);
        }
        _aliases.IsVisible = _session.CanMerge && current != null;
        _aliasCard.IsVisible = _aliases.IsVisible;
        if (current != null)
            _aliasTitle.Text = Texts.T(_aliasList.ItemCount == 0 ? "tags.alias.titleNone" : "tags.alias.title", current.Name);
        _aliasList.IsVisible = _aliasList.ItemCount > 0;
        _aliasRemove.IsVisible = _aliasList.ItemCount > 0;
        _duplicates.IsVisible = _session.CanMerge && _duplicateList.ItemCount > 0;
        _duplicateCard.IsVisible = _duplicates.IsVisible;
        UpdateActionStates();
        LocalMediaTagInspection? inspection = _session.Inspection;
        // Only profiles that tag loose files see the orphan check; everyone else keeps the plain manager.
        _orphans.IsVisible = _session.CanInspectOrphans
            && (_session.Snapshot?.LocalAssignments.Count > 0 || inspection != null || _session.Inspecting);
        _orphanCard.IsVisible = _orphans.IsVisible;
        _orphanText.Text = _session.Inspecting ? Texts.T("tags.manage.orphansChecking")
            : inspection == null ? Texts.T("tags.manage.orphansIntro")
            : string.Join(" ", new[]
            {
                inspection.Orphans.Count > 0 ? Texts.T("tags.manage.orphans", inspection.Orphans.Count, inspection.OrphanedFiles) : null,
                inspection.UncheckedFiles > 0 ? Texts.Count("tags.manage.orphansUnchecked", inspection.UncheckedFiles) : null
            }.OfType<string>());
        if (_orphanText.Text.Length == 0) _orphanText.Text = Texts.T("tags.manage.orphansNone");
        _orphanCheck.IsEnabled = ready && !_session.Inspecting && _confirming == null;
        _orphanRemove.IsVisible = inspection is { Orphans.Count: > 0 };
        _orphanRemove.IsEnabled = ready && !_session.Inspecting && _confirming == null;

        bool empty = _session.Snapshot != null && _session.Rows.Count == 0;
        _empty.Show(Texts.T("tags.none"));
        // Deleting the last tag hides the list with the focused control: hand focus to Close instead of losing it.
        bool focusLeaves = empty && _populated.IsVisible && _populated.IsKeyboardFocusWithin;
        _empty.IsVisible = empty;
        _populated.IsVisible = !empty;
        _selectionEmpty.IsVisible = _session.Snapshot != null && rows.Count > 0 && _selectedIds.Count == 0;
        if (_selectionEmpty.IsVisible)
            _selectionEmpty.Show(Texts.T("emptyState.tags.description"), title: Texts.T("emptyState.tags.title"));
        _selectedCard.IsVisible = !_selectionEmpty.IsVisible || _session.CanUndoMerge;
        if (focusLeaves) _close.Focus(NavigationMethod.Tab);

        _status.Text = _session.Snapshot == null ? Texts.T("tags.unavailable")
            : _session.MessageKey == "tags.merge.done" ? Texts.T("tags.merge.done", _session.LastMergeTarget ?? string.Empty)
            : _session.MessageKey == "tags.manage.deletedMany" ? Texts.T("tags.manage.deletedMany", _session.LastDeletedCount)
            : _session.MessageKey != null ? Texts.T(_session.MessageKey)
            : string.Empty;
        // Status keeps the outcome text for its readers; failures are shown in the local error strip.
        bool error = _session.Snapshot == null || _session.MessageKey != null && _session.MessageIsError;
        _error.Text = error ? _status.Text : string.Empty;
        _status.IsVisible = !error && _status.Text.Length > 0;
    }

    private IEnumerable<TagManagerRow> FilterRows(IReadOnlyList<TagManagerRow> all, string query)
    {
        if (query.Length == 0) return all;
        string? queryKey = TagSuggestionIndex.QueryKey(query);
        HashSet<TagId> matched = new();
        if (_session.Snapshot is { } snapshot)
        {
            foreach (PrivateTagDefinition tag in snapshot.Tags)
                if (MatchesQuery(tag.Name.Display, tag.Name.Key, query, queryKey)) matched.Add(tag.Id);
            foreach (PrivateTagAlias item in snapshot.Aliases)
                if (MatchesQuery(item.Name.Display, item.Name.Key, query, queryKey)) matched.Add(item.Tag);
        }
        else
        {
            foreach (TagManagerRow row in all)
                if (MatchesQuery(row.Name, null, query, queryKey)) matched.Add(row.Id);
        }
        return all.Where(row => matched.Contains(row.Id));
    }

    private static bool MatchesQuery(string display, string? normalizedKey, string query, string? queryKey) =>
        (queryKey != null && normalizedKey != null && normalizedKey.Contains(queryKey, StringComparison.Ordinal))
        || display.Contains(query, StringComparison.OrdinalIgnoreCase);

    private void UpdateActionStates()
    {
        TagManagerRow? current = Selected;
        bool ready = _session.Snapshot != null && !_session.Busy;
        bool asking = _confirming != null || _merging != null;
        string? unavailable = _session.Snapshot == null ? Texts.T("tags.unavailable")
            : _session.Busy ? Texts.T("menu.unavailable.busy") : null;
        string? blocked = unavailable ?? (asking ? Texts.T("menu.unavailable.busy") : null);

        _name.IsEnabled = ready && current != null;
        _rename.IsEnabled = ready && current != null
            && !string.IsNullOrWhiteSpace(_name.Text)
            && !string.Equals(_name.Text, current.Name, StringComparison.Ordinal);
        bool canDelete = current != null || (_session.CanDeleteMany && _selectedIds.Count >= 2);
        _delete.IsEnabled = ready && canDelete && !asking;
        _merge.IsEnabled = ready && _selectedIds.Count >= 2 && !asking;
        _aliasName.IsEnabled = ready && current != null;
        _aliasAdd.IsEnabled = ready && current != null && !string.IsNullOrWhiteSpace(_aliasName.Text);
        _aliasRemove.IsEnabled = ready && _aliasList.SelectedItem != null;
        _artistOverview.IsEnabled = _artistLoading is null && !_session.Busy && !asking;
        _manageRatings.IsEnabled = _artistOverview.IsEnabled;
        _parentAdd.IsEnabled = ready && !asking && current != null && _parentPicker.SelectedItem is TagManagerRow;
        _parentRemove.IsEnabled = ready && !asking && current != null && _parentList.SelectedItem is TagManagerRow;
        _duplicateMerge.IsEnabled = ready && _duplicateList.SelectedItem != null && !asking;

        ToolTip.SetTip(_rename, _rename.IsEnabled ? null
            : unavailable ?? Texts.T(current == null ? "menu.unavailable.selection" : "tags.manage.name"));
        ToolTip.SetTip(_delete, _delete.IsEnabled ? null
            : blocked ?? Texts.T("menu.unavailable.selection"));
        ToolTip.SetTip(_merge, _merge.IsEnabled ? null
            : unavailable ?? (_selectedIds.Count < 2 ? Texts.T("tags.merge.error.invalid") : Texts.T("menu.unavailable.busy")));
        ToolTip.SetTip(_aliasAdd, _aliasAdd.IsEnabled ? null
            : unavailable ?? Texts.T(current == null ? "menu.unavailable.selection" : "tags.alias.name"));
        ToolTip.SetTip(_aliasRemove, _aliasRemove.IsEnabled ? null
            : unavailable ?? Texts.T("menu.unavailable.selection"));
        ToolTip.SetTip(_duplicateMerge, _duplicateMerge.IsEnabled ? null
            : blocked ?? Texts.T("menu.unavailable.selection"));
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (_closed) return;
        _closed = true;
        _commands.Dispose();
        _artistLoading?.Cancel();
        _search.CancelPendingQuery();
        _session.Updated -= OnSessionUpdated; Texts.Changed -= OnLanguageChanged;
        _search.QueryChanged -= OnSearchQueryChanged;
        _scopeOnly.IsCheckedChanged -= OnScopeChanged;
        _clearSearch.Click -= OnClearSearch;
        _list.RemoveHandler(PointerPressedEvent, OnListPointerPressed);
        _list.RemoveHandler(PointerPressedEvent, OnListPointerPressedFinished);
        _list.RemoveHandler(PointerReleasedEvent, OnListPointerReleased);
        _list.RemoveHandler(PointerReleasedEvent, OnListPointerReleasedFinished);
        _list.RemoveHandler(KeyDownEvent, OnListKeyDown);
        _list.RemoveHandler(KeyDownEvent, OnListKeyDownFinished);
        _list.SelectionChanged -= OnSelection;
        _sort.SelectionChanged -= OnSortChanged;
        _name.PropertyChanged -= OnDraftTextPropertyChanged;
        _aliasName.PropertyChanged -= OnDraftTextPropertyChanged;
        _rename.Click -= OnRename; _delete.Click -= OnDelete; _confirmDelete.Click -= OnConfirmDelete;
        _keep.Click -= OnKeep; _close.Click -= OnClose; _artistOverview.Click -= OnArtistOverview;
        _parentAdd.Click -= OnParentAdd; _parentRemove.Click -= OnParentRemove; _parentList.SelectionChanged -= OnParentSelection; _parentPicker.SelectionChanged -= OnParentSelection;
        _orphanCheck.Click -= OnOrphanCheck; _orphanRemove.Click -= OnOrphanRemove;
        _merge.Click -= OnMerge; _mergeConfirm.Click -= OnConfirmMerge; _mergeCancel.Click -= OnCancelMerge; _undoMerge.Click -= OnUndoMerge;
        _mergeTarget.SelectionChanged -= OnMergeTargetChanged;
        _mergeTarget.RemoveHandler(KeyDownEvent, OnMergeTargetKey);
        _aliasAdd.Click -= OnAliasAdd; _aliasRemove.Click -= OnAliasRemove; _duplicateMerge.Click -= OnDuplicateMerge;
        _aliasList.SelectionChanged -= OnAliasSelection; _duplicateList.SelectionChanged -= OnDuplicateSelection;
        _aliasName.RemoveHandler(KeyDownEvent, OnAliasKey);
        _name.RemoveHandler(KeyDownEvent, OnNameKey);
        Opened -= OnOpened; Closed -= OnClosed; SizeChanged -= OnSizeChanged;
    }
}
