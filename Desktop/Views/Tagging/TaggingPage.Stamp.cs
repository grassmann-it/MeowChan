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
    private readonly TextBlock _stampEmpty = new() { Classes = { "workspace-help" }, IsVisible = false };
    private readonly TextBox _stampInput = new() { Name = "TaggingStampInput", MinWidth = StampTagInputMinWidth };
    private readonly Button _stampAdd = new() { Name = "TaggingStampAdd", VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _stampFeedback = new() { Name = "TaggingStampFeedback", Classes = { "workspace-meta" },
        TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private int _stampCapacity = QuickTagOptions.DefaultStampSize;
    private int _stampVisit;
    private bool _compactStamp;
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
    internal bool StampOpen => _stampFlyout.IsOpen;

    private Button BuildStamp()
    {
        WorkViewElement.SetId(_stampButton, "tagging.stamp");
        AutomationProperties.SetAutomationId(_stampInput, "tagging.stamp-input");
        StackPanel trigger = new() { Classes = { "workspace-tool-group" },
            Children = { CommandBindings.NamedIcon("tag"), _stampSummary, _stampPreview, CommandBindings.NamedIcon("chevron-down", 12) } };
        AutomationProperties.SetAccessibilityView(trigger, AccessibilityView.Raw);
        _stampButton.Content = trigger;
        PopupToggle.BindFlyout(_stampButton, _stampFlyout, StampCommandId);
        PopupToggle.BindFlyout(_stampHelp, _stampHelp.Popover);
        CommandBindings.EnsureIconBeforeText(_stampAdd, "plus", wrapLabel: true);
        ToolTip.SetShowOnDisabled(_stampAdd, true);

        Grid header = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = WorkspaceMetrics.Space8,
            Children = { _stampHeading, _stampHelp, _stampClose } };
        Grid.SetColumn(_stampHelp, 1);
        Grid.SetColumn(_stampClose, 2);
        // The input row: the field takes the width, the add button stands right of it (a plain grid, not a page header).
        Grid entry = new() { Name = "TaggingStampEditor", ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = WorkspaceMetrics.Space8, Children = { _stampInput, _stampAdd } };
        Grid.SetColumn(_stampAdd, 1);
        ScrollViewer chips = new() { Content = _stampChips, MaxHeight = 240, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        chips.Bind(IsVisibleProperty, _stampChips.GetObservable(IsVisibleProperty));
        StackPanel body = new() { Name = "TaggingStampPopover", MinWidth = StampEditorMinWidth, MaxWidth = 406, // the popover frame (440) less its 16 dip inset and border
            Classes = { "workspace-section-header" }, Children = { header, _stampEmpty, chips, entry, _stampFeedback } };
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
            && ShortcutService.Current.Matches(e, StampCommandId);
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
        ShowStampFeedback(null);
    }

    private void SetStampCompact(bool compact)
    {
        if (_compactStamp == compact) return;
        _compactStamp = compact;
        bool hadPreview = _stampPreview.IsVisible;
        UpdateStampSummary(_queueWork.StampNames.Count);
        if (_stampPreview.IsVisible != hadPreview)
        {
            TaggingHeader.InvalidateGroupMeasure(_stampPreview);
            _stampSummary.InvalidateMeasure();
        }
    }

    private void UpdateStampSummary(int count)
    {
        _stampPreview.IsVisible = !_compactStamp && count > 0;
        _stampSummary.Text = _stampPreview.IsVisible ? Texts.T("help.taggingStamp.title") : Texts.T("tagging.page.stamp.summary", count);
    }

    private void RenderStamp()
    {
        var scope = (_selectedGroupId, _ungroupedSelected);
        if (_stampScope != scope)
        {
            CloseStamp();
            _stampScope = scope;
        }

        IReadOnlyList<string> names = _queueWork.StampNames;
        UpdateStampSummary(names.Count);
        _stampHeading.Text = _queueWork.ActiveGroup is { } group
            ? Texts.T("tagging.page.stamp.editor.group", group.Name) : Texts.T("tagging.page.stamp.window");
        string description = Texts.T("tagging.page.stamp.describe", _stampHeading.Text, names.Count);
        AutomationProperties.SetName(_stampButton, description);
        string tip = CommandBindings.Tooltip(StampCommandId, visibleLabel: description);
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
        _stampAdd.Classes.Set("primary", _stampAdd.IsEnabled);
        string? reason = _stampAdd.IsEnabled ? null : canChange ? Texts.T("tags.input.several")
            : _queueWork.ErrorText ?? Texts.T(_queueWork.Busy ? "queue.error.busy" : "media.menu.reason.unavailable");
        ToolTip.SetTip(_stampAdd, reason);
        AutomationProperties.SetHelpText(_stampAdd, reason);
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
