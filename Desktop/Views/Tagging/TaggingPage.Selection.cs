using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.WorkViews;
using MeowChan.Tags;

namespace MeowChan;

public sealed partial class TaggingPage
{
    internal const string SelectionBarKey = "TaggingSelectionBar";
    internal const string SelectionStampPolicyId = "tagging.selection.stamp";

    private readonly Border _selectionBar = new()
    {
        Name = SelectionBarKey,
        IsVisible = false,
        Padding = new Thickness(WorkspacePageGrid.TopInset, 0),
        [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Panel"),
        [!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.Accent"),
        [!Border.BorderThicknessProperty] = new DynamicResourceExtension("Workspace.Accent.SelectionBar.LeftThickness"),
        [!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control")
    };
    private readonly TaggingHeaderCounter _selectionText = new() { Name = "TaggingSelectionStatus", Classes = { "tnum" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _selTag = new TaggingActivationButton() { Name = "TaggingSelectionTag", Classes = { "bar-button" } };
    private readonly Button _selDone = new TaggingActivationButton() { Name = "TaggingSelectionDone", Classes = { "bar-button" } };
    private readonly Button _selStamp = new TaggingActivationButton() { Name = "TaggingSelectionStamp", IsVisible = false, Classes = { "bar-button" } };
    // Model suggestions and similarity live in the selection and row menus (A-TA); keep these detached fields for source compatibility.
    private readonly Button _selSimilar = new TaggingActivationButton() { Name = "TaggingSelectionSimilar", IsVisible = false, Classes = { "bar-button" } };
    private readonly Button _selSuggestions = new TaggingActivationButton() { Name = "TaggingSelectionSuggestions", IsVisible = false, Classes = { "bar-button" } };
    private readonly Button _selMore = new TaggingActivationButton() { Name = "TaggingSelectionMore", Classes = { "bar-flat" }, IsVisible = false };
    private readonly Grid _selectionRow = new() { Name = "TaggingSelectionRow", ColumnDefinitions = new ColumnDefinitions("*,Auto") };
    private bool _selectionStampOffered, _selectionMenuAllowed;
    private readonly StackPanel _selectionEnd = HeaderGroup("TaggingSelectionEnd");
    private readonly Button _selClear = new TaggingActivationButton() { Name = "TaggingSelectionClear", Classes = { "bar-button" } };
    private ContextMenuHost? _selectionMenuHost;
    private (int QueueMenu, int SelectionMenu, bool SelectionStampOnBar)? _openHeaderMenuOverflow;
    private TagQueueKey? _pointerMenuReturn;
    private TagQueueKey[] _lastSelectionKeys = Array.Empty<TagQueueKey>();
    private TagQueueKey? _lastSelectionLead;

    internal Border SelectionBar => _selectionBar;
    internal TextBlock SelectionText => _selectionText;
    internal Button SelectionTagButton => _selTag;
    internal Button SelectionDoneButton => _selDone;
    internal Button SelectionStampButton => _selStamp;
    internal Button SelectionSimilarButton => _selSimilar;
    internal Button SelectionMoreButton => _selMore;
    internal Button SelectionClearButton => _selClear;

    internal bool IsSelectionStampPinned =>
        WorkViewPolicy.Rank(WorkViewPolicy.Resolve(SelectionStampPolicyId, _workView)) >= WorkViewPolicy.Rank(Presence.Direct);

    private Control BuildSelectionBar()
    {
        AutomationProperties.SetLiveSetting(_selectionText, AutomationLiveSetting.Polite);
        _selTag.Click += (_, _) => OpenActions.Start(() => RowsAllowed(Selected) && CanRowCommand(SelectionTagCommand)
            ? TagSelectionAsync(_selTag) : Task.CompletedTask, "tagging.selection.tag");
        _selDone.Click += (_, _) => OpenActions.Start(() => ExecuteRowCommandAsync(TaggingCommands.MarkDone), "tagging.selection.done");
        _selStamp.Click += (_, _) => OpenActions.Start(() => ExecuteRowCommandAsync(TaggingCommands.ApplyStamp, explain: true), "tagging.selection.stamp");
        AutomationProperties.SetAutomationId(_selStamp, SelectionStampPolicyId);
        AutomationProperties.SetAutomationId(_selSimilar, "tagging.selection.similar");
        AutomationProperties.SetAutomationId(_selSuggestions, "tagging.selection.suggestions");
        PopupToggle.Prepare(_selMore);
        _selMore.Focusable = true;
        _selectionMenuHost = new ContextMenuHost(_selMore, ComposeHeaderMenu, fallbackFocus: () => FocusContent(), toggle: true);
        _selMore.Click += (_, _) => ShowSelectionMenu();
        _selMore.AddHandler(PointerPressedEvent, (_, _) =>
            _pointerMenuReturn = _selectionBar.IsVisible ? FocusedResultKey() ?? Lead?.Key : null, RoutingStrategies.Tunnel);
        _selMore.AddHandler(KeyDownEvent, (_, _) => _pointerMenuReturn = null, RoutingStrategies.Tunnel);
        _selMore.PropertyChanged += (_, e) =>
        {
            if (e.Property != ContextMenuProperty) return;
            if (e.NewValue is ContextMenu)
            {
                _openHeaderMenuOverflow = CurrentHeaderMenuOverflow();
                return;
            }
            if (e.OldValue is not ContextMenu closed) return;
            _openHeaderMenuOverflow = null;
            _header.InvalidateMeasure();
            if (_pointerMenuReturn is not { } key) return;
            _pointerMenuReturn = null;
            Dispatcher.UIThread.Post(() =>
            {
                if (OpenSelectionMenu != null || !SelectedKeys().Contains(key)) return;
                var focus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
                // A pointer-opened selection menu returns to its row. Keyboard users return to the shared button.
                if (focus == null || ReferenceEquals(focus, _selMore) || focus is Visual visual && closed.IsVisualAncestorOf(visual))
                    FocusContent(key);
            }, DispatcherPriority.Background);
        };
        _selClear.Click += (_, _) => ClearSelection();
        StackPanel actions = HeaderGroup("TaggingSelectionActions");
        actions.Children.AddRange(SelectionActions);
        AutomationProperties.SetControlTypeOverride(_selectionEnd, AutomationControlType.Group);
        _selectionEnd.Children.AddRange([_selectionText, _selClear]);
        Grid.SetColumn(_selectionEnd, 1);
        _selectionRow.Children.AddRange([actions, _selectionEnd]);
        _selectionBar.Child = _selectionRow;
        CommandBindings.ObservePresentation(_selectionBar, UpdateSelectionBar);
        return _selectionBar;
    }

    private void LocalizeSelection()
    {
        AutomationProperties.SetName(_selectionBar, Texts.T("tagging.page.selection.name"));
        AutomationProperties.SetName(_selectionEnd, Texts.T("media.selection.exportScope"));
        WorkspaceIcons.MakeSquare(_selMore, WorkspaceIcons.More, Texts.T("workview.more"));
        string clear = Texts.T("media.selection.clear");
        WorkspaceIcons.MakeSquare(_selClear, WorkspaceIcons.CloseSmall, clear);
        string tip = clear + " · " + ShortcutGesture.Parse("Escape").Display(EffectiveShortcutBindings.CurrentPlatform);
        AutomationProperties.SetHelpText(_selClear, tip);
        ToolTip.SetTip(_selClear, tip);
        UpdateSelectionBar();
    }

    internal int SelectedCount => ActiveList.SelectedItems?.Count ?? 0;

    internal void ClearSelection()
    {
        TagQueueKey? focus = FocusedResultKey() ?? Lead?.Key;
        ActiveList.SelectedItems?.Clear();
        FocusContent(focus);
    }

    private string SelectionTagCommand => SelectedCount > 1 ? TaggingCommands.TagTogether : TaggingCommands.Tag;

    private static string SelectionMenuName(int count) => count > 0
        ? Texts.T("tagging.page.selection.name") + " · " + MediaLibraryCatalog.SelectionCount(count)
        : Texts.T("tagging.page.selection.name");

    private ContextMenuBuilder? ComposeSelectionMenu(bool forHeader = false)
    {
        TaggingCommandContext context = CommandContext();
        if (context.Lead is not { } lead || !RowsAllowed(context.Selected)) return null;
        TagQueueKey[] keys = context.Selected.Select(row => row.Key).ToArray();
        TagQueueKey leadKey = lead.Key;
        int scopeRevision = FocusWalkScopeRevision;
        bool Current() => !_queueWork.Ended && Lead?.Key == leadKey && keys.SequenceEqual(Selected.Select(row => row.Key))
            && RowsAllowed(context.Selected);
        Action Invoke(string id) => () => OpenActions.Start(() =>
            !Current() || (id == TaggingCommands.ContinueHere && scopeRevision != FocusWalkScopeRevision)
                ? Task.CompletedTask
                : ExecuteRowCommandAsync(id, explain: id == TaggingCommands.FindSimilar), "tagging.selection.more");

        string menuName = SelectionMenuName(context.Selected.Count);
        bool singleSuggestions = context.Selected.Count == 1 && HasSuggestions(lead.Item);
        bool singleSimilar = context.Selected.Count == 1 && FindSimilar != null;
        bool TagOrDoneInMenu(int index) => forHeader && IsInline(_header.Plan?.SelectionMenu ?? 0, index);
        bool omitStamp = forHeader && SelectionStampOnBar;
        if (!singleSuggestions && !singleSimilar && !TagOrDoneInMenu(0) && !TagOrDoneInMenu(1) && !omitStamp)
            return TaggingQueueMenu.ComposeSelection(context, Invoke).Named(menuName);

        ContextMenuModel baseModel = TaggingQueueMenu.ComposeSelection(context, Invoke).ToModel();
        ContextMenuBuilder menu = new ContextMenuBuilder().Named(menuName);
        if (TagOrDoneInMenu(0)) AddSelectionCommand(SelectionTagCommand);
        if (TagOrDoneInMenu(1)) AddSelectionCommand(TaggingCommands.MarkDone);

        void AddSelectionCommand(string command)
        {
            TaggingCommandState state = TaggingRowCommands.Evaluate(command, context);
            menu.Command(command, Invoke(command), state.Available, state.Reason, keyContext: "tagging");
        }

        for (int section = 0; section < baseModel.Sections.Count; section++)
        {
            if (section > 0) menu.Section();
            if (section == baseModel.Sections.Count - 1)
            {
                if (singleSuggestions)
                    menu.Item("tagging.suggestions", Texts.T("tagging.page.suggestions.open"),
                        () => OpenActions.Start(() => Current() ? ShowTagSuggestionsAsync(lead.Item) : Task.CompletedTask, "tagging.suggestions"),
                        icon: "search");
                if (singleSimilar)
                {
                    TaggingCommandState similar = TaggingRowCommands.Evaluate(TaggingCommands.FindSimilar, context);
                    menu.Command(TaggingCommands.FindSimilar, Invoke(TaggingCommands.FindSimilar),
                        similar.Available, similar.Reason, keyContext: "tagging");
                }
                menu.Section();
            }
            foreach (ContextMenuEntry entry in baseModel.Sections[section])
            {
                if (omitStamp && entry.Id == TaggingCommands.ApplyStamp) continue;
                if (entry.Kind == ContextMenuEntryKind.Submenu)
                {
                    if (entry.Children is { } children && children.Any(section => section.Count > 0))
                        menu.Submenu(entry.Id, entry.Label, new ContextMenuModel(children), entry.Available, entry.Reason, entry.Icon, entry.Tooltip);
                }
                else if (entry.CommandId is { } commandId)
                    menu.Command(commandId, entry.Invoke ?? (() => { }), entry.Available, entry.Reason,
                        label: entry.Label, entryId: entry.Id, showShortcut: entry.ShowShortcut,
                        dangerous: entry.Dangerous, keyContext: entry.KeyContext);
                else
                    menu.Item(entry.Id, entry.Label, entry.Invoke ?? (() => { }), entry.Available, entry.Reason,
                        icon: entry.Icon, dangerous: entry.Dangerous, tooltip: entry.Tooltip);
            }
        }
        return menu;
    }

    private ContextMenuBuilder? ComposeHeaderMenu()
    {
        ContextMenuBuilder? selection = ComposeSelectionMenu(forHeader: true);
        Button[] queue = _actions.Children.OfType<Button>().Where(IsQueueOverflowed).ToArray();
        bool privacy = HasLocalPreviewSessionItem;
        if (queue.Length == 0 && !privacy) return selection;
        ContextMenuBuilder menu = new ContextMenuBuilder().Named(AutomationProperties.GetName(_selMore) ?? Texts.T("workview.more"));
        if (privacy)
        {
            AddLocalPreviewSessionItem(menu);
            if (selection != null || queue.Length > 0) menu.Section();
        }
        if (selection != null)
        {
            if (queue.Length > 0) menu.GroupHeading("tagging.menu.selection-heading", Texts.T("tagging.page.selection.name"));
            menu.Include(selection.ToModel());
            if (queue.Length > 0) menu.Section().GroupHeading("tagging.menu.queue-heading", Texts.T("queue.title"));
        }
        foreach (Button button in queue)
        {
            if (ReferenceEquals(button, _groupManage))
                menu.Submenu("tagging.toolbar.groups", Texts.T("tagging.page.group.manage"), ComposeGroupManageMenu().ToModel(),
                    CanChange, Texts.T("tagging.menu.reason.busy"), icon: TaggingCommands.GroupMenuIcon);
            else if (button.Command is DelegateCommand command)
            {
                string id = ReferenceEquals(button, _clearDone) ? "tagging.clear-done" : "tagging.clear";
                menu.Command(id, () => { if (command.CanExecute(null)) command.Execute(null); }, command.CanExecute(null),
                    availableWhen: () => command.CanExecute(null), dangerous: ReferenceEquals(button, _clear), keyContext: "tagging");
            }
        }
        return menu;
    }

    internal ContextMenuModel? HeaderMenuModel() => ComposeHeaderMenu()?.ToModel();
    internal ContextMenuModel? SelectionMenuModel() => ComposeSelectionMenu()?.ToModel();
    internal void ShowSelectionMenu()
    {
        ActiveMenuHost?.Close();
        _selectionMenuHost?.Activate();
    }
    internal ContextMenu? OpenSelectionMenu => _selectionMenuHost?.OpenMenu;

    private (int QueueMenu, int SelectionMenu, bool SelectionStampOnBar) CurrentHeaderMenuOverflow() =>
        (_header.Plan?.QueueMenu ?? 0, _selectionBar.IsVisible ? _header.Plan?.SelectionMenu ?? 0 : 0, SelectionStampOnBar);

    private void SyncOpenHeaderMenu()
    {
        if (OpenSelectionMenu is not { IsOpen: true } menu) return;
        (string? topId, string? leafId, bool submenuOpen) = CaptureFocusedMenuEntry(menu);
        ContextMenuBuilder? builder = ComposeHeaderMenu();
        if (builder == null || !builder.Populate(menu))
        {
            _openHeaderMenuOverflow = null;
            _selectionMenuHost?.Close();
            return;
        }
        _openHeaderMenuOverflow = CurrentHeaderMenuOverflow();
        if (topId != null) RestoreFocusedMenuEntry(menu, topId, leafId, submenuOpen);
    }

    private static (string? TopId, string? LeafId, bool SubmenuOpen) CaptureFocusedMenuEntry(ContextMenu menu)
    {
        foreach (MenuItem item in menu.Items.OfType<MenuItem>())
        {
            if (item.IsFocused) return (MenuEntryId(item), null, item.IsSubMenuOpen);
            if (!item.IsKeyboardFocusWithin && !item.IsSubMenuOpen) continue;
            MenuItem? leaf = item.Items.OfType<MenuItem>().FirstOrDefault(child => child.IsFocused);
            if (leaf != null || item.IsKeyboardFocusWithin)
                return (MenuEntryId(item), leaf != null ? MenuEntryId(leaf) : null, item.IsSubMenuOpen);
        }
        return default;
    }

    private static string? MenuEntryId(MenuItem item) => item.Tag as string ?? AutomationProperties.GetAutomationId(item);

    private static void RestoreFocusedMenuEntry(ContextMenu menu, string topId, string? leafId, bool submenuOpen)
    {
        MenuItem? target = menu.Items.OfType<MenuItem>().FirstOrDefault(item => string.Equals(MenuEntryId(item), topId, StringComparison.Ordinal));
        if (target == null) return;
        bool Apply()
        {
            if (!menu.IsOpen) return true;
            if (!target.IsAttachedToVisualTree()) menu.UpdateLayout();
            if (!target.Focus(NavigationMethod.Directional)) return false;
            if (!submenuOpen) return true;
            target.IsSubMenuOpen = true;
            if (leafId == null) return true;
            MenuItem? leaf = target.Items.OfType<MenuItem>().FirstOrDefault(child => string.Equals(MenuEntryId(child), leafId, StringComparison.Ordinal));
            if (leaf != null && !leaf.Focus(NavigationMethod.Directional))
                Dispatcher.UIThread.Post(() => { if (menu.IsOpen && target.IsSubMenuOpen) leaf.Focus(NavigationMethod.Directional); },
                    DispatcherPriority.Input);
            return true;
        }
        if (!Apply()) Dispatcher.UIThread.Post(() => Apply(), DispatcherPriority.Input);
    }

    private bool CanShowPinnedSelectionStamp(TaggingCommandContext context) =>
        _queueWork.StampNames.Count > 0
        && TagServices != null
        && _queueWork.Loaded
        && _queueWork.LoadError == null
        && TaggingRowCommands.Taggable(context.Selected).Count > 0;

    private void UpdateSelectionBar()
    {
        TagQueueKey[] currentKeys = SelectedKeys();
        TagQueueKey? currentLead = Lead?.Key;
        if (!_lastSelectionKeys.SequenceEqual(currentKeys) || _lastSelectionLead != currentLead)
        {
            _lastSelectionKeys = currentKeys;
            _lastSelectionLead = currentLead;
            // A pointer-opened row menu owns the selection it captured when pressed.
            CloseOpenMenus(keepPressedRowMenu: true);
        }

        int count = SelectedCount;
        bool hasSelection = count > 0;
        _selectionText.Text = hasSelection ? MediaLibraryCatalog.SelectionCount(count) : string.Empty;
        _selectionText.Reserve(MediaLibraryCatalog.SelectionCount(_rows.Count));
        TaggingCommandContext context = CommandContext();
        bool allowed = hasSelection && context.Selected.All(row => TaggingItemAllowedForDisplay(row.Item));
        SetSelectionAction(_selTag, SelectionTagCommand, context, allowed);
        SetSelectionAction(_selDone, TaggingCommands.MarkDone, context, allowed);

        _selectionStampOffered = allowed && CanShowPinnedSelectionStamp(context) && IsSelectionStampPinned;
        if (_selectionStampOffered) UpdateSelectionStampAction(context);
        _selectionMenuAllowed = allowed || HasLocalPreviewSessionItem;

        // The walkthrough leads without selection, and combined tagging leads for multiple entries.
        _start.Classes.Set("primary", _emptyKind == TaggingEmptyKind.None && !hasSelection);
        _selTag.Classes.Set("primary", count > 1 && _selTag.IsEnabled);
        _selDone.Classes.Set("primary", false);
        _selStamp.Classes.Set("primary", false);

        bool hadFocus = _selectionBar.IsKeyboardFocusWithin || _selMore.IsFocused && _selectionBar.IsVisible;
        WorkViewGate.Apply(_selectionBar, _workView, stateVisible: hasSelection);
        _selClear.IsEnabled = hasSelection;
        if (hadFocus && !hasSelection) FocusContent();
        _header.InvalidateProjection();
    }

    private void UpdateSelectionStampAction(TaggingCommandContext context)
    {
        TaggingCommandState state = TaggingRowCommands.Evaluate(TaggingCommands.ApplyStamp, context);
        IReadOnlyList<string> names = _queueWork.StampNames;
        string label = Texts.T("media.selection.stampCount", names.Count.ToString("N0", Texts.Culture));
        string tip = CommandBindings.Tooltip(TaggingCommands.ApplyStamp, state.Reason, visibleLabel: label, keyContext: "tagging");
        if (names.Count > 0) tip += "\n" + string.Join(Texts.Culture.TextInfo.ListSeparator + " ", names);
        SetHeaderContent(_selStamp, CommandCatalog.Get(TaggingCommands.ApplyStamp).Icon, label);
        _selStamp.IsEnabled = state.Available;
        ToolTip.SetTip(_selStamp, tip);
        ToolTip.SetShowOnDisabled(_selStamp, true);
        AutomationProperties.SetName(_selStamp, label);
        AutomationProperties.SetHelpText(_selStamp, tip);
    }

    private void SetSelectionAction(Button button, string id, TaggingCommandContext context, bool allowed)
    {
        TaggingCommandState state = allowed || context.Selected.Count == 0
            ? TaggingRowCommands.Evaluate(id, context)
            : new TaggingCommandState(false, MediaMenuReasons.Unavailable);
        string label = CommandCatalog.Label(id);
        string tip = CommandBindings.Tooltip(id, state.Reason, keyContext: "tagging");
        SetHeaderContent(button, CommandCatalog.Get(id).Icon, label, opensMenu: id == SelectionTagCommand);
        button.IsEnabled = state.Available;
        ToolTip.SetTip(button, tip);
        ToolTip.SetShowOnDisabled(button, true);
        AutomationProperties.SetName(button, label);
        AutomationProperties.SetHelpText(button, tip);
    }
}
