using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;

namespace MeowChan;

public sealed partial class TaggingPage
{
    internal const string StampCommandId = "tagging.stamp";
    private const int StampPreviewCount = 2;
    private const double StampEditorMinWidth = 320;
    private const double StampTagInputMinWidth = 160;
    private readonly Button _stampButton = new TaggingActivationButton() { Name = "TaggingStamp", Classes = { "bar-button" } };
    private readonly TextBlock _stampSummary = new() { Name = "TaggingStampSummary", VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _stampPreview = new() { Name = "TaggingStampPreview",
        Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space4, VerticalAlignment = VerticalAlignment.Center };
    private readonly Flyout _stampFlyout = new() { Placement = PlacementMode.BottomEdgeAlignedLeft, OverlayDismissEventPassThrough = true,
        FlyoutPresenterClasses = { "workspace-popover" } };
    private readonly TrimTipTextBlock _stampHeading = new() { Name = "TaggingStampHeading", VerticalAlignment = VerticalAlignment.Center, Classes = { "card-title" } };
    private readonly HelpButton _stampHelp = new() { Name = "TaggingStampHelp", HelpKey = "help.taggingStamp" };
    private readonly Button _stampClose = new() { Name = "TaggingStampClose" };
    private readonly WrapPanel _stampChips = new() { Name = "TaggingStampChips", Classes = { "workspace-tool-group" } };
    private readonly TextBlock _stampEmpty = new() { Classes = { "workspace-help" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBox _stampInput = new() { Name = "TaggingStampInput", MinWidth = StampTagInputMinWidth };
    private readonly Button _stampAdd = new() { Name = "TaggingStampAdd", VerticalAlignment = VerticalAlignment.Center };
    private readonly ToggleButton _stampPin = new() { Name = "TaggingStampPin", Classes = { "primary" },
        HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _stampFeedback = new() { Name = "TaggingStampFeedback", Classes = { "workspace-meta" },
        TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private int _stampCapacity = QuickTagOptions.DefaultStampSize;
    private int _stampVisit;
    private readonly TaggingStampFace _stampFace = new();
    private readonly TextBlock _stampCount = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _stampPreviewLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private (string? GroupId, bool Ungrouped) _stampScope;
    private QuickTagStamp? _sharedStamp;

    /// <summary>The configured stamp limit. A lower value never cuts a saved stamp here.</summary>
    internal int StampCapacity
    {
        get => _stampCapacity;
        set => _stampCapacity = Math.Clamp(value, QuickTagOptions.MinimumStampSize, QuickTagOptions.MaximumStampSize);
    }

    internal QuickTagStamp? Stamp
    {
        get => _sharedStamp;
        set
        {
            if (_sharedStamp != null) _sharedStamp.Changed -= OnSharedStampChanged;
            _sharedStamp = value;
            _queueWork.SharedStamp = value;
            if (value != null) { value.Changed += OnSharedStampChanged; _stampCapacity = value.Capacity; }
            RenderStamp();
            UpdateSelectionBar();
        }
    }

    private void OnSharedStampChanged()
    {
        if (_queueWork.Ended) return;
        RenderStamp();
        UpdateSelectionBar();
    }

    internal WrapPanel StampChips => _stampChips;
    internal TextBox StampInput => _stampInput;
    internal Button StampButton => _stampButton;
    internal ToggleButton StampPinButton => _stampPin;
    internal bool StampOpen => _stampFlyout.IsOpen;

    private Button BuildStamp()
    {
        WorkViewElement.SetId(_stampButton, "tagging.stamp");
        AutomationProperties.SetAutomationId(_stampInput, "tagging.stamp-input");
        AutomationProperties.SetAutomationId(_stampPin, "tagging.stamp-pin");
        _stampFace.Initialize(StampFace(_stampCount), StampFace(_stampSummary), StampFace(_stampPreviewLabel, _stampPreview));
        _stampButton.Content = _stampFace;
        _stampButton.Padding = HeaderLabelPadding;
        PopupToggle.BindFlyout(_stampButton, _stampFlyout, StampCommandId);
        _stampHelp.ShowMenuChevron();
        PopupToggle.BindFlyout(_stampHelp, _stampHelp.Popover);
        CommandBindings.EnsureIconBeforeText(_stampAdd, "plus", wrapLabel: true);
        ToolTip.SetShowOnDisabled(_stampAdd, true);
        CommandBindings.EnsureIconBeforeText(_stampPin, CommandCatalog.Get(TaggingCommands.ApplyStamp).Icon, wrapLabel: true);
        ToolTip.SetShowOnDisabled(_stampPin, true);
        CommandBindings.ObservePresentation(_stampButton, RenderStamp);

        Grid header = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = WorkspaceMetrics.Space8,
            Children = { _stampHeading, _stampHelp, _stampClose } };
        Grid.SetColumn(_stampHelp, 1);
        Grid.SetColumn(_stampClose, 2);
        Grid entry = new() { Name = "TaggingStampEditor", ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = WorkspaceMetrics.Space8, HorizontalAlignment = HorizontalAlignment.Stretch, Children = { _stampInput, _stampAdd } };
        Grid.SetColumn(_stampAdd, 1);
        ScrollViewer chips = new() { Content = _stampChips, MaxHeight = 240, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        chips.Bind(IsVisibleProperty, _stampChips.GetObservable(IsVisibleProperty));
        StackPanel body = new() { Name = "TaggingStampPopover", MinWidth = StampEditorMinWidth, MaxWidth = 406, // the popover frame (440) less its 16 dip inset and border
            Classes = { "workspace-section-header" }, Children = { header, _stampEmpty, chips, entry, _stampPin, _stampFeedback } };
        AutomationProperties.SetHeadingLevel(_stampHeading, 2);
        AutomationProperties.SetLiveSetting(_stampFeedback, AutomationLiveSetting.Polite);
        KeyboardNavigation.SetTabNavigation(body, KeyboardNavigationMode.Cycle);
        body.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
                e.Handled = DismissStampByEscape();
            else if (!e.Handled && !StampInputIsComposing())
            {
                using var context = EffectiveShortcutBindings.EnterKeyContext("tagging");
                if (!ShortcutService.IsCapturing && CommandBindings.IsTextSafeChord(e)
                    && ShortcutService.Current.Matches(e, StampCommandId))
                {
                    CloseStamp(restoreFocus: true);
                    e.Handled = true;
                }
            }
        };
        _stampFlyout.Content = body;
        return _stampButton;
    }

    private bool StampInputIsComposing() => _stampInput.IsKeyboardFocusWithin &&
        _stampInput.GetVisualDescendants().OfType<TextPresenter>().Any(presenter => !string.IsNullOrEmpty(presenter.PreeditText));

    private void InitializeStamp()
    {
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Handled || !_stampButton.IsEffectivelyVisible || !_stampButton.IsEffectivelyEnabled
                || _filter.IsDropDownOpen || _group.IsDropDownOpen
                || !MatchesStampShortcut(e)) return;
            if (StampOpen) CloseStamp(restoreFocus: true);
            else _stampFlyout.ShowAt(_stampButton);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        _stampFlyout.Opened += (_, _) =>
        {
            UpdateStampPinState();
            int visit = _stampVisit;
            Dispatcher.UIThread.Post(() =>
            {
                if (StampOpen && visit == _stampVisit && !_stampInput.Focus(NavigationMethod.Tab))
                    _stampClose.Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Input);
        };
        _stampFlyout.Closed += (_, _) =>
        {
            _stampVisit++;
            _stampHelp.Popover.Hide();
            _stampInput.Text = string.Empty;
            ShowStampFeedback(null);
        };
        _stampClose.Click += (_, _) => CloseStamp(restoreFocus: true);
        _stampAdd.Click += async (_, _) => await AddStampAsync(_stampInput.Text);
        _stampPin.Click += (_, _) => SetSelectionStampPinned(_stampPin.IsChecked == true);
        _stampInput.TextChanged += (_, _) => UpdateStampEditorState();
        TagSuggestionInput.AttachPaste(_stampInput);
        _stampInput.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || StampInputIsComposing()) return;
            e.Handled = true;
            await AddStampAsync(_stampInput.Text);
        };
    }

    private bool MatchesStampShortcut(KeyEventArgs e)
    {
        if (CommandBindings.Matches(e, StampCommandId)) return true;
        // An empty group leaves focus on the filter; a non-editing chord can still open its stamp.
        return !ShortcutService.IsCapturing && CommandBindings.IsTextSafeChord(e)
            && e.Source is ComboBox combo
            && (ReferenceEquals(combo, _filter) || ReferenceEquals(combo, _group))
            && ShortcutService.Current.Matches(e, StampCommandId, "tagging");
    }

    internal bool DismissStampByEscape()
    {
        if (!StampOpen || StampInputIsComposing()) return false;
        if (_stampHelp.Popover.IsOpen) _stampHelp.Popover.Hide();
        else CloseStamp(restoreFocus: true);
        return true;
    }

    internal void CloseStamp(bool restoreFocus = false)
    {
        if (!StampOpen) return;
        _stampHelp.Popover.Hide();
        _stampFlyout.Hide();
        if (restoreFocus) FocusContent();
    }

    private void LocalizeStamp()
    {
        _stampHelp.Refresh();
        WorkspaceIcons.MakeSquare(_stampClose, WorkspaceIcons.CloseSmall, Texts.T("action.close"));
        _stampInput.PlaceholderText = Texts.T("tags.input.several");
        AutomationProperties.SetName(_stampInput, Texts.T("tagging.page.stamp.input"));
        _stampAdd.Content = Texts.T("tagging.page.stamp.add");
        string pinLabel = Texts.T("tagging.page.selection.applyStamp") + " · " + Texts.T("toolbar.customize.onBar");
        _stampPin.Content = pinLabel;
        AutomationProperties.SetName(_stampPin, pinLabel);
        ShowStampFeedback(null);
        UpdateStampPinState();
    }

    private static StackPanel StampFace(params Control[] details)
    {
        StackPanel face = HeaderGroup("TaggingStampFace");
        face.Spacing = WorkspaceMetrics.IconTextGapCompact;
        face.Children.AddRange([CommandBindings.NamedIcon("tag"), ..details, WorkspaceIcons.CreateChevron(compact: true)]);
        return face;
    }

    private double StampWidth(TaggingStampTier tier) => tier == TaggingStampTier.Preview && _stampPreview.Children.Count == 0
        ? 0 : FaceWidth(_stampButton, _stampFace.WidthOf(tier), HeaderLabelPadding);

    private void SetStampTier(TaggingStampTier tier) => _stampFace.Tier = tier;

    private void RenderStamp()
    {
        var scope = (_selectedGroupId, _ungroupedSelected);
        if (_stampScope != scope)
        {
            CloseStamp();
            _stampScope = scope;
        }

        IReadOnlyList<string> names = _queueWork.StampNames;
        _stampCount.Text = names.Count.ToString("N0", Texts.Culture);
        _stampSummary.Text = Texts.T("tagging.page.stamp.summary", names.Count);
        _stampPreviewLabel.Text = Texts.T("help.taggingStamp.title");
        _stampHeading.Text = _queueWork.ActiveGroup is { } group
            ? Texts.T("tagging.page.stamp.editor.group", group.Name) : Texts.T("tagging.page.stamp.window");
        string closeStamp = Texts.T("action.close") + " · " + _stampHeading.Text;
        ToolTip.SetTip(_stampClose, closeStamp);
        AutomationProperties.SetName(_stampClose, closeStamp);
        string description = Texts.T("tagging.page.stamp.describe", _stampHeading.Text, names.Count);
        AutomationProperties.SetName(_stampButton, description);
        string tip = CommandBindings.Tooltip(StampCommandId, visibleLabel: description, keyContext: "tagging");
        if (names.Count > 0) tip += "\n" + string.Join(Texts.Culture.TextInfo.ListSeparator + " ", names);
        ToolTip.SetTip(_stampButton, tip);
        AutomationProperties.SetHelpText(_stampButton, tip);

        _stampPreview.Children.Clear();
        foreach (string name in names.Take(StampPreviewCount))
        {
            Border chip = WorkspaceChips.MarkReadOnly(WorkspaceChips.CreateBadge("TaggingStampPreviewChip", name, compact: true));
            chip.MaxWidth = 88;
            if (chip.Child is TextBlock label) label.TextTrimming = TextTrimming.CharacterEllipsis;
            _stampPreview.Children.Add(chip);
        }
        if (names.Count > StampPreviewCount)
            _stampPreview.Children.Add(new TextBlock { Text = "+" + (names.Count - StampPreviewCount).ToString(Texts.Culture), VerticalAlignment = VerticalAlignment.Center });

        _header.InvalidateMetrics();
        _stampChips.Children.Clear();
        foreach (string name in names) _stampChips.Children.Add(StampChip(name));
        _stampChips.IsVisible = names.Count > 0;
        string? emptyHint = names.Count == 0 ? Texts.T("tagging.page.stamp.empty") : null;
        _stampEmpty.Text = emptyHint;
        _stampEmpty.IsVisible = emptyHint != null;
        ToolTip.SetTip(_stampInput, emptyHint);
        if (!_stampFeedback.IsVisible) AutomationProperties.SetHelpText(_stampInput, emptyHint);
        UpdateStampEditorState();
    }

    private void UpdateStampEditorState()
    {
        bool canChange = CanChange;
        _stampInput.IsReadOnly = !canChange;
        _stampAdd.IsEnabled = canChange && !string.IsNullOrWhiteSpace(_stampInput.Text);
        string? reason = _stampAdd.IsEnabled ? null : canChange ? Texts.T("tags.input.several")
            : _queueWork.ErrorText ?? Texts.T(_queueWork.Busy ? "queue.error.busy" : "media.menu.reason.unavailable");
        ToolTip.SetTip(_stampAdd, reason);
        AutomationProperties.SetHelpText(_stampAdd, reason);
        UpdateStampPinState();
    }

    private bool CanPinSelectionStamp => _queueWork.StampNames.Count > 0
        && TagServices != null
        && _queueWork.Loaded
        && _queueWork.LoadError == null;

    private void UpdateStampPinState()
    {
        bool pinned = IsSelectionStampPinned;
        bool usable = CanPinSelectionStamp;
        _stampPin.IsChecked = pinned;
        _stampPin.IsEnabled = usable || pinned;
        string tip = usable
            ? Texts.T("toolbar.customize.pinnedTip")
            : _queueWork.StampNames.Count == 0
                ? Texts.T("tagging.menu.reason.stampEmpty")
                : TagServices == null
                    ? Texts.T("tagging.menu.reason.noTagging")
                    : _queueWork.ErrorText ?? Texts.T("tagging.menu.reason.notReady");
        ToolTip.SetTip(_stampPin, tip);
        AutomationProperties.SetHelpText(_stampPin, tip);
    }

    internal void SetSelectionStampPinned(bool pinned)
    {
        if (_queueWork.Ended) return;
        if (pinned && !CanPinSelectionStamp)
        {
            UpdateStampPinState();
            return;
        }
        ToolbarLayout current = ToolbarCustomization.Current.For(SelectionBarKey);
        List<ToolbarItemChoice> items = current.Items
            .Where(item => !string.Equals(item.Id, SelectionStampPolicyId, StringComparison.Ordinal))
            .ToList();
        if (pinned)
            items.Add(new ToolbarItemChoice(SelectionStampPolicyId, ToolbarPlacement.Bar, Pinned: true));
        ToolbarLayout next = new ToolbarLayout(current.Labels, current.Order, items).Normalize();
        OpenActions.Start(() => ToolbarCustomization.SetLayout(SelectionBarKey, next), "tagging.selection.stamp.pin");
        UpdateStampPinState();
        UpdateSelectionBar();
    }

    private StackPanel StampChip(string name)
    {
        Border chip = WorkspaceChips.MarkReadOnly(WorkspaceChips.CreateBadge("TaggingStampChip", name));
        chip.VerticalAlignment = VerticalAlignment.Center;
        chip.MaxWidth = StampEditorMinWidth - WorkspaceMetrics.InputHeight - WorkspaceMetrics.Space4;
        Button remove = new() { IsEnabled = CanChange, VerticalAlignment = VerticalAlignment.Center };
        WorkspaceIcons.MakeSquare(remove, WorkspaceIcons.CloseSmall, Texts.T("tagging.page.stamp.remove", name));
        remove.Click += async (_, _) => await RemoveStampAsync(name);
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space4, Children = { chip, remove } };
    }

    private void ShowStampFeedback(string? message, bool failed = false)
    {
        _stampFeedback.Classes.Set("workspace-error", failed);
        _stampFeedback.Text = message;
        _stampFeedback.IsVisible = !string.IsNullOrEmpty(message);
        AutomationProperties.SetHelpText(_stampInput, message ?? ToolTip.GetTip(_stampInput) as string);
    }

    internal async Task AddStampAsync(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || !CanChange) return;
        int visit = _stampVisit;
        Task<bool> added = _queueWork.AddStampAsync(text, _sharedStamp?.Capacity ?? _stampCapacity);
        UpdateStampEditorState();
        UpdateActions();
        bool done = await added;
        if (_queueWork.Ended) return;
        string? feedback = _queueWork.Status;
        Show();
        if (!StampOpen || visit != _stampVisit) return;
        if (done && string.Equals(_stampInput.Text, text, StringComparison.Ordinal)) _stampInput.Text = string.Empty;
        ShowStampFeedback(feedback, failed: !done);
        _stampInput.Focus();
    }

    internal async Task RemoveStampAsync(string name)
    {
        if (!CanChange) return;
        int visit = _stampVisit;
        bool done = await _queueWork.RemoveStampAsync(name);
        if (_queueWork.Ended) return;
        string? feedback = _queueWork.Status;
        Show();
        if (!StampOpen || visit != _stampVisit) return;
        ShowStampFeedback(feedback, failed: !done);
        _stampInput.Focus();
    }
}
