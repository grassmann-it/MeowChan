using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Threading;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruWorkbenchView
{
    private readonly ComboBox _sourcePicker = new()
    {
        Name = "BooruSourcePicker",
        HorizontalAlignment = HorizontalAlignment.Left,
        // Limit the closed selection. The popup measures its own item labels.
        MaxWidth = 168,
        SelectionBoxItemTemplate = new FuncDataTemplate<string>((name, _) => new TrimTipTextBlock { Text = name }),
        IsVisible = false
    };

    private ComboBox BuildSourcePicker()
    {
        AutomationProperties.SetAutomationId(_sourcePicker, _sourcePicker.Name);
        _sourcePicker.TemplateApplied += (_, e) =>
        {
            // A long item can make the popup much wider than its selection box.
            if (e.NameScope.Find<Popup>("PART_Popup") is { } popup)
                popup.Placement = PlacementMode.BottomEdgeAlignedLeft;
        };
        IReadOnlyList<BooruDisabledSourceInfo> inactive = _model.DisabledSources;
        ComboBoxItem[] items = _model.Sources.Select(source => new ComboBoxItem
        {
            Content = source.Search.ProviderName,
            Tag = source.Search
        }).Concat(inactive.Select(disabled =>
        {
            ComboBoxItem item = new()
            {
                IsEnabled = true,
                Opacity = 0.75,
                Tag = disabled
            };
            item.Classes.Add("booru-source-disabled");
            return item;
        })).ToArray();
        _sourcePicker.ItemsSource = items;
        _sourcePicker.SelectionChanged += (_, _) =>
        {
            if (_applying || _sourcePicker.SelectedItem is not ComboBoxItem selected) return;
            DismissResultViewer();
            ReleaseGallery();
            _cursorPostId = null;
            _selectedResults.Clear();
            _autoSubmitOnEnableTabId = null;
            if (selected.Tag is IBooruSearchPort source)
                SearchTabs.SelectSource(source.ProviderId, source.InstanceId);
            else if (selected.Tag is BooruDisabledSourceInfo disabled)
                SearchTabs.SelectDisabledSource(disabled.Source);
        };
        return _sourcePicker;
    }

    private void RenderSourcePicker(BooruSearchView view)
    {
        if (_sourcePicker.ItemsSource is not ComboBoxItem[] items) return;
        string label = Texts.T("booru.tabs.source");
        _sourcePicker.PlaceholderText = label;
        AutomationProperties.SetName(_sourcePicker, label);
        foreach (ComboBoxItem item in items)
            if (item.Tag is BooruDisabledSourceInfo disabled)
            {
                string text = disabled.Source.Name + " · " + Texts.T("plugins.state.disabled");
                item.Content = text;
                AutomationProperties.SetName(item, text);
                string tip = Texts.T("booru.disabledSource.pickerTip", disabled.Source.Name);
                AutomationProperties.SetHelpText(item, tip);
                ToolTip.SetTip(item, tip);
            }
        ComboBoxItem? selection = items.FirstOrDefault(item => item.Tag is IBooruSearchPort source
            ? source.ProviderId == view.ProviderId && source.InstanceId == view.InstanceId
            : item.Tag is BooruDisabledSourceInfo declared && declared.Source.SourceId == view.ProviderId
                && view.InstanceId == BooruPostKey.DefaultInstance);
        _sourcePicker.SelectedItem = selection;
        ToolTip.SetTip(_sourcePicker, selection?.Content as string ?? label);
        // A restored draft can refer to a removed source or instance. Let the user choose its replacement.
        bool visible = items.Length > 1 || (items.Length == 1 && selection is null);
        if (!visible && _sourcePicker.IsVisible)
        {
            bool hadFocus = _sourcePicker.IsKeyboardFocusWithin || _sourcePicker.IsDropDownOpen;
            _sourcePicker.IsDropDownOpen = false;
            if (hadFocus && _input.IsEffectivelyVisible) FocusSearchInput();
        }
        _sourcePicker.IsVisible = visible;
    }

    internal const string SearchOverflowName = "BooruSearchOverflow";
    internal const string OpenSearchName = "BooruOpenSearchInBrowser";
    internal const string RatingSwitchPrefix = "BooruSearchRating:";
    private const string OpenSearchIcon = "external-link";
    private const string WatchSearchCommand = "booru.search.watch";
    private const string DownloadAllCommand = "booru.search.download-all";
    private readonly Button _searchOverflow = new()
    {
        Name = SearchOverflowName, Classes = { "bar-flat", "icon-square" } // the sliders of the search, not a "⋯": that stays the page's More (BooruMore)
    };
    private readonly Button _openSearch = new() { Name = OpenSearchName, Classes = { "icon-square" } };
    private readonly MenuItem _openSearchItem = new();
    private StackPanel _ratingButtons = null!;
    private SearchAction _bulkDownloadAction = null!;
    private SearchToolbar _searchToolbar = null!;
    private readonly RatingSwitch[] _ratings = BooruRatingDraft.Codes.Select(code => new RatingSwitch(code)).ToArray();

    private SearchToolbar BuildSearchToolbar()
    {
        foreach (Button action in new[] { _alternateSubmit, _createWatcher, _downloadAll, _cancel })
        {
            action.Classes.Add("booru-search-action");
        }
        AutomationProperties.SetAutomationId(_alternateSubmit, AlternateSubmitName);
        CommandBindings.EnsureIconBeforeText(_alternateSubmit, "plus");
        _alternateSubmit.Click += async (_, _) => await SubmitSearchAsync(alternate: true);
        _downloadAll.Click += async (_, _) =>
        {
            if (_model.Search.Bulk.IsRunning && !_model.Search.Bulk.PageOnly) _model.Search.CancelBulk();
            else await _model.Search.DownloadAllAsync();
        };
        _bulkHost.Child = _bulkText;
        AutomationProperties.SetLiveSetting(_bulkText, AutomationLiveSetting.Polite);

        _searchOverflow.Content = CommandBindings.ButtonIcon("sliders", 16, byKey: true);
        MenuFlyout menu = new() { Placement = PlacementMode.BottomEdgeAlignedRight, OverlayInputPassThroughElement = _searchOverflow };
        PopupToggle.BindFlyout(_searchOverflow, menu);
        _searchOverflow.Focusable = true;
        bool pointerActivation = false;
        bool restoreOverflowFocus = false;
        int? overflowTabId = null;
        _searchOverflow.AddHandler(PointerPressedEvent, (_, _) => pointerActivation = true,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        _searchOverflow.AddHandler(KeyDownEvent, (_, _) => pointerActivation = false,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        AutomationProperties.SetAutomationId(_openSearch, OpenSearchName);
        IconButtons.Record(_openSearch, OpenSearchIcon);
        _openSearch.Content = CommandBindings.ButtonIcon(OpenSearchIcon, 16, byKey: true);
        _openSearchItem.Icon = CommandBindings.IconFromKey(OpenSearchIcon, deferMask: true);
        SearchAction.ConnectItem(_openSearch, _openSearchItem);
        _openSearch.Click += (_, _) =>
        {
            if (BooruSearchLinks.ForSearch(_model.Search.View) is { } url)
                OpenActions.Start(() => OpenLinkAsync(url, failureKey: "booru.tabs.openSearchFailed"), "booru.search.openBrowser");
        };
        _ratingButtons = new() { Orientation = Orientation.Horizontal, Spacing = WorkspaceTokens.Space(4), VerticalAlignment = VerticalAlignment.Center };
        foreach (RatingSwitch rating in _ratings)
        {
            _ratingButtons.Children.Add(rating.Button);
            rating.Button.Click += (_, _) => ToggleRating(rating.Code);
        }
        BuildSearchMemoryActions();
        _bulkDownloadAction = SearchAction.ForCommand(_downloadAll, DownloadAllCommand);
        SearchAction[] actions =
        [
            new(_searchHistory, _searchHistoryItem),
            new(_pinnedSearchTags, _pinnedSearchTagsItem),
            SearchAction.ForCommand(_alternateSubmit, AlternateSubmitCommand),
            SearchAction.ForCommand(_createWatcher, WatchSearchCommand),
            _bulkDownloadAction,
            new(_openSearch, _openSearchItem),
            new(_ratingButtons, _ratings.Select(rating => rating.Item).ToArray())
        ];
        menu.Opening += (_, _) =>
        {
            overflowTabId = SearchTabs.ActiveId;
            restoreOverflowFocus = _searchOverflow.IsFocused && !pointerActivation;
            pointerActivation = false;
            EffectiveShortcutBindings bindings = ShortcutService.Current;
            foreach (SearchAction action in actions) action.RefreshGesture(bindings);
        };
        menu.Closed += (_, _) =>
        {
            int? closedTabId = overflowTabId;
            Dispatcher.UIThread.Post(() =>
            {
                if (_closed || menu.IsOpen || SearchTabs.ActiveId != closedTabId || !_input.IsEffectivelyVisible) return;
                if (!restoreOverflowFocus || !_searchOverflow.IsEffectivelyVisible || !_searchOverflow.Focus())
                    FocusSearchInput();
            }, DispatcherPriority.Input);
        };

        SearchToolbar toolbar = new(BuildSourcePicker(), _mode, _input, _submit, _cancel, _searchOverflow, menu, actions);
        AutomationProperties.SetAutomationId(toolbar, "BooruSearchToolbar");
        return toolbar;
    }

    private void RenderSearchToolbar(BooruSearchView view)
    {
        RenderSearchMemoryActions(view);
        string label = Texts.T("booru.search.options");
        ToolTip.SetTip(_searchOverflow, label);
        AutomationProperties.SetName(_searchOverflow, label);

        string open = Texts.T("booru.tabs.openSearch");
        bool canOpen = BooruSearchLinks.CanOpen(view);
        string openTip = canOpen ? open : Texts.T("booru.tabs.openSearchNeedsQuery");
        AutomationProperties.SetName(_openSearch, open);
        _openSearchItem.Header = open;
        AutomationProperties.SetName(_openSearchItem, open);
        _openSearch.IsEnabled = canOpen;
        ToolTip.SetTip(_openSearch, openTip);
        ToolTip.SetShowOnDisabled(_openSearch, true);
        AutomationProperties.SetHelpText(_openSearch, openTip);

        bool danbooru = view.ProviderId == DanbooruPostReference.ProviderId;
        bool sensitive = UsesSensitiveRating(view);
        var familyRating = danbooru ? null : BooruRatingDraft.FamilySelection(view.Input, sensitive,
            szurubooru: SzurubooruSource.Host(view.ProviderId) is not null);
        string selected = danbooru ? BooruRatingDraft.Selected(view.Input) : string.Empty;
        _ratingButtons.IsVisible = _ratings.Any(rating => SupportsRating(view, rating.Code));
        foreach (RatingSwitch rating in _ratings)
            rating.Render(danbooru ? selected.Contains(rating.Code) : familyRating == rating.Code,
                SupportsRating(view, rating.Code), CanRate(view), safeRating: !danbooru && !sensitive);
    }

    private static bool UsesSensitiveRating(BooruSearchView view) => view.ProviderId is AIBooruSource.Id or "gelbooru";

    private bool SupportsRating(BooruSearchView view, char code) =>
        view.ProviderId == DanbooruPostReference.ProviderId || FamilyRatingTerm(view, code) is not null;

    private string? FamilyRatingTerm(BooruSearchView view, char code)
    {
        string word = code switch
        {
            's' when UsesSensitiveRating(view) => "sensitive",
            's' => "safe",
            'q' when SzurubooruSource.Host(view.ProviderId) is not null => "sketchy",
            'e' when SzurubooruSource.Host(view.ProviderId) is not null => "unsafe",
            'q' => "questionable",
            'e' => "explicit",
            _ => "general"
        };
        var values = _model.Search.ProfileFor(view)?.Query.RatingValues;
        return values?.FirstOrDefault(value => value == code.ToString() || value == word);
    }

    private static bool CanRate(BooruSearchView view) => view.Mode == BooruInputMode.Tags && view.Parsed.Kind != BooruInputKind.Post;

    private void ToggleRating(char rating)
    {
        BooruSearchView view = _model.Search.View;
        if (_closed || !CanRate(view) || !SupportsRating(view, rating)) return;
        _input.Text = view.ProviderId == DanbooruPostReference.ProviderId
            ? BooruRatingDraft.Toggle(view.Input, rating)
            : BooruRatingDraft.ToggleFamily(view.Input, rating, FamilyRatingTerm(view, rating), sensitive: UsesSensitiveRating(view),
                szurubooru: SzurubooruSource.Host(view.ProviderId) is not null);
    }

    private static string AddSearchShortcut(string label, string command) =>
        CommandCatalog.ShortcutTooltipDisplay(command, "booru") is { } gesture ? label + " · " + gesture : label;

    private HelpContent BuildSearchHelp(BooruSearchView view)
    {
        string intro = view.ProviderId == DerpibooruRules.SourceId ? "booru.ui.intro.philomena"
            : _model.Search.SupportsWatchers(view) && !_model.Search.WatchersWithheld(view) ? "booru.ui.intro" : "booru.ui.intro.searchOnly";
        List<string> paragraphs = [Texts.T("booru.ui.provider", view.ProviderName), Texts.T(intro)];
        if (ExecutedSearchText(view) is { } executed) paragraphs.Add(executed);
        if (DraftSearchText(view) is { } draft) paragraphs.Add(draft);
        if (view.Mode == BooruInputMode.Tags) paragraphs.Add(QueryHint(view));
        if (!view.HasContentRules) paragraphs.Add(Texts.T("booru.ui.noFilterNote"));
        return new HelpContent(view.ProviderName, paragraphs, []);
    }

    private string QueryHint(BooruSearchView view)
    {
        string key = view.ProviderId == DerpibooruRules.SourceId ? "booru.ui.query.hint.philomena" : "booru.ui.query.hint.tagLimit";
        string hint = Texts.T(key, BooruSourceTagSearch.MaximumTagsFor(view.ProviderId, _model.Search.ProfileFor(view)));
        return _model.Search.IsAIBooruGeneralOnly(view)
            ? hint + " " + Texts.T("booru.ui.query.aibooruGeneralOnly", Texts.T("booru.content.general")) : hint;
    }

    private static string? ExecutedSearchText(BooruSearchView view) =>
        view.EffectiveExecutedQuery is { } query ? Texts.T("booru.ui.query.sent", query)
        : view.ExecutedPostId is { } postId ? Texts.T("booru.ui.post.sent", postId) : null;

    private static string? DraftSearchText(BooruSearchView view)
    {
        if (!view.HasInputEdit) return null;
        string? draft = view.Parsed.Kind switch
        {
            BooruInputKind.Tags when !string.Equals(view.Parsed.Canonical, view.ExecutedQuery, StringComparison.OrdinalIgnoreCase)
                => view.Parsed.Canonical,
            BooruInputKind.Post when view.Parsed.PostId != view.ExecutedPostId => "#" + view.Parsed.PostId,
            BooruInputKind.Invalid => view.Input.Trim(),
            BooruInputKind.Empty when view.ExecutedQuery != null || view.ExecutedPostId != null =>
                Texts.T("booru.ui.query.draftEmpty"),
            _ => null
        };
        return string.IsNullOrEmpty(draft) ? null : Texts.T("booru.ui.query.draft", draft);
    }

    private sealed class RatingSwitch
    {
        private readonly string _labelKey;

        internal RatingSwitch(char code)
        {
            Code = code;
            _labelKey = "booru.tabs.rating." + code;
            Button = new ToggleButton { Name = RatingSwitchPrefix + code, Content = code.ToString(), Classes = { "breakdown-chip" } };
            Item = new MenuItem { ToggleType = MenuItemToggleType.CheckBox };
            AutomationProperties.SetAutomationId(Button, Button.Name);
            SearchAction.ConnectItem(Button, Item);
        }

        internal char Code { get; }
        internal ToggleButton Button { get; }
        internal MenuItem Item { get; }

        internal void Render(bool selected, bool visible, bool enabled, bool safeRating)
        {
            string label = Texts.T(safeRating && Code == 's' ? "booru.tabs.rating.safe" : _labelKey);
            Button.IsVisible = visible;
            Button.IsChecked = Item.IsChecked = selected;
            Button.IsEnabled = enabled;
            Item.Header = label;
            AutomationProperties.SetName(Button, label);
            AutomationProperties.SetName(Item, label);
            ToolTip.SetTip(Button, label);
            ToolTip.SetShowOnDisabled(Button, true);
        }
    }

    private sealed class SearchAction(Control control, params MenuItem[] items)
    {
        internal static SearchAction ForCommand(Button button, string command)
        {
            MenuItem item = new();
            item.Bind(MenuItem.HeaderProperty, button.GetObservable(Button.ContentProperty));
            ConnectItem(button, item);
            return new SearchAction(button, item) { Command = command };
        }

        internal static void ConnectItem(Button button, MenuItem item)
        {
            item.Tag = button;
            item.Bind(IsEnabledProperty, button.GetObservable(IsEnabledProperty));
            item.Bind(AutomationProperties.HelpTextProperty, button.GetObservable(AutomationProperties.HelpTextProperty));
            item.Bind(ToolTip.TipProperty, button.GetObservable(ToolTip.TipProperty));
            ToolTip.SetShowOnDisabled(item, true);
            AutomationProperties.SetAutomationId(item, button.Name + "Overflow");
            item.Click += (_, _) =>
            {
                if (button.IsEffectivelyEnabled) CommandBindings.InvokeAction(button);
            };
        }

        private string? Command { get; init; }
        internal Control Control { get; } = control;
        internal Border Slot { get; } = new() { Child = control };
        internal MenuItem[] Items { get; } = items;
        internal bool KeepInline { get; set; }
        internal double Width => Control.IsVisible ? Control.DesiredSize.Width + SearchToolbar.Gap : 0;

        internal void RefreshGesture(EffectiveShortcutBindings bindings)
        {
            if (Command is not { } command) return;
            MenuItem item = Items[0];
            item.Icon ??= CommandBindings.Icon(command);
            CommandBindings.SetMenuGesture(item, bindings.For(command)
                .FirstOrDefault(gesture => ShortcutHelp.ActsHere(command, gesture, "booru", bindings)), bindings.Platform);
        }

        internal void SetInline(bool inline)
        {
            Slot.IsVisible = inline && Control.IsVisible;
            foreach (MenuItem item in Items)
                item.IsVisible = !inline && item.Tag is Button { IsVisible: true };
        }
    }

    private sealed class SearchToolbar : Panel
    {
        internal const double Gap = WorkspaceMetrics.Space8;
        internal const double MinimumInputWidth = 160;
        private const double PreferredInputWidth = 320;
        private const double MaximumInputWidth = 512;

        private readonly Control _source, _mode, _input, _cancel, _overflow;
        private readonly Button _submit;
        private readonly SearchAction[] _optional;
        private readonly MenuFlyout _menu;
        private readonly Separator _ratingDivider = new() { IsVisible = false };
        private bool _splitSources, _splitActions;
        private readonly StackPanel _actions = new() { Name = "BooruSearchActions", Orientation = Orientation.Horizontal, Spacing = Gap };

        internal SearchToolbar(Control source, Control mode, Control input, Button submit, Control cancel, Control overflow,
            MenuFlyout menu, SearchAction[] optional)
        {
            (_source, _mode, _input, _submit, _cancel, _overflow, _menu, _optional) =
                (source, mode, input, submit, cancel, overflow, menu, optional);
            AutomationProperties.SetAutomationId(_actions, _actions.Name);
            foreach (SearchAction action in optional)
            {
                _actions.Children.Add(action.Slot);
                if (ReferenceEquals(action, optional[^1])) menu.Items.Add(_ratingDivider);
                foreach (MenuItem item in action.Items) menu.Items.Add(item);
            }
            _actions.Children.Add(cancel);
            _actions.Children.Add(overflow);
            Children.AddRange([source, mode, input, submit, _actions]);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            _source.Measure(Avalonia.Size.Infinity);
            _mode.Measure(Avalonia.Size.Infinity);
            // When the mode and input must split, a tighter Search button leaves more room beside the input.
            _submit.Classes.Set("booru-search-compact", availableSize.Width < _mode.MinWidth + Gap + MinimumInputWidth);
            _submit.Measure(Avalonia.Size.Infinity);
            _cancel.Measure(Avalonia.Size.Infinity);
            FitActions(availableSize.Width);

            double width = double.IsPositiveInfinity(availableSize.Width)
                ? SourceRowWidth + PreferredInputWidth + ActionRowWidth : availableSize.Width;
            // The mode can give up some width for long translations before it needs its own row.
            double modeBudget = width - MinimumInputWidth - (SourceRowWidth + ActionRowWidth - _mode.DesiredSize.Width);
            if (modeBudget >= _mode.MinWidth && modeBudget < _mode.DesiredSize.Width)
                _mode.Measure(new Size(modeBudget, double.PositiveInfinity));
            _splitSources = width < SourceRowWidth + MinimumInputWidth + ActionRowWidth;
            _splitActions = _splitSources && width < MinimumInputWidth + ActionRowWidth;
            if (_splitSources && _source.IsVisible && SourceRowWidth - Gap > width)
            {
                const double minimumPickerWidth = 88;
                _mode.Measure(new Size(Math.Max(_mode.MinWidth, width - minimumPickerWidth - Gap), double.PositiveInfinity));
                _source.Measure(new Size(Math.Max(0, width - WidthWithGap(_mode)), double.PositiveInfinity));
            }

            _input.Measure(new Size(InputWidth(width), double.PositiveInfinity));
            double height = _splitSources ? SourceRowHeight + Gap : 0;
            height += _splitActions ? _input.DesiredSize.Height + Gap + ActionRowHeight
                : Math.Max(_input.DesiredSize.Height, ActionRowHeight);
            if (!_splitSources) height = Math.Max(height, SourceRowHeight);
            return new Size(width, height);
        }

        private void FitActions(double width)
        {
            // Measure the controls inside their slots so hidden actions can move back as soon as they fit.
            foreach (SearchAction action in _optional) action.Control.Measure(Avalonia.Size.Infinity);
            double budget = width - SourceRowWidth - PreferredInputWidth - WidthWithGap(_submit) - WidthWithGap(_cancel);
            double actionWidth = _optional.Sum(action => action.Width);
            int inline = _optional.Length;
            bool needsOverflow = actionWidth > budget && _optional.Any(action => !action.KeepInline && action.Width > 0);
            Control? displacedFocus = null;
            if (needsOverflow)
            {
                _overflow.IsVisible = true;
                _overflow.Measure(Avalonia.Size.Infinity);
                budget -= WidthWithGap(_overflow);
                while (inline > 0 && actionWidth > budget)
                {
                    SearchAction action = _optional[--inline];
                    if (!action.KeepInline) actionWidth -= action.Width;
                }
            }
            else
            {
                if (_overflow.IsFocused) displacedFocus = _overflow;
                if (_menu.IsOpen) _menu.Hide();
                _overflow.IsVisible = false;
            }
            for (int i = 0; i < _optional.Length; i++)
            {
                SearchAction action = _optional[i];
                bool showInline = i < inline || action.KeepInline;
                if (!showInline && action.Slot.IsKeyboardFocusWithin && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Control focused)
                    displacedFocus = focused;
                action.SetInline(showInline);
            }
            _ratingDivider.IsVisible = _optional[^1].Items.Any(item => item.IsVisible)
                && _optional.Take(_optional.Length - 1).Any(action => action.Items.Any(item => item.IsVisible));
            _actions.Measure(Avalonia.Size.Infinity);

            if (displacedFocus != null) RestoreDisplacedFocus(displacedFocus);
        }

        private void RestoreDisplacedFocus(Control previous) => Dispatcher.UIThread.Post(() =>
        {
            if (previous.IsEffectivelyVisible || !_input.IsEffectivelyVisible) return;
            IInputElement? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            if (focused != null && !ReferenceEquals(focused, previous)) return;
            if (!_overflow.IsEffectivelyVisible || !_overflow.Focus(NavigationMethod.Tab))
                _input.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Input);

        private static double WidthWithGap(Control control) => control.IsVisible ? control.DesiredSize.Width + Gap : 0;
        // Include the gap to the input for each group when it shares the input's row.
        private double SourceRowWidth => WidthWithGap(_source) + WidthWithGap(_mode);
        private double ActionRowWidth => WidthWithGap(_submit) + (_actions.DesiredSize.Width > 0 ? WidthWithGap(_actions) : 0);
        private double SourceRowHeight => Math.Max(_source.DesiredSize.Height, _mode.DesiredSize.Height);
        private double ActionRowHeight => Math.Max(_submit.DesiredSize.Height, _actions.DesiredSize.Height);
        private double InputWidth(double width) => Math.Clamp(
            width - (_splitSources ? 0 : SourceRowWidth) - (_splitActions ? 0 : ActionRowWidth), 0, MaximumInputWidth);

        protected override Size ArrangeOverride(Size finalSize)
        {
            double sourceHeight = _splitSources ? SourceRowHeight : finalSize.Height;
            double inputHeight = !_splitSources ? finalSize.Height : _splitActions ? _input.DesiredSize.Height
                : Math.Max(_input.DesiredSize.Height, ActionRowHeight);
            double inputX = _splitSources ? 0 : SourceRowWidth;
            double inputY = _splitSources ? sourceHeight + Gap : 0;
            double inputWidth = InputWidth(finalSize.Width);
            double actionX = _splitActions ? 0 : inputX + inputWidth + Gap;
            double actionY = _splitActions ? inputY + inputHeight + Gap : inputY;
            double actionHeight = _splitActions ? ActionRowHeight : inputHeight;
            ArrangeCentered(_source, 0, 0, _source.DesiredSize.Width, sourceHeight);
            ArrangeCentered(_mode, WidthWithGap(_source), 0, _mode.DesiredSize.Width, sourceHeight);
            ArrangeCentered(_input, inputX, inputY, inputWidth, inputHeight);
            ArrangeCentered(_submit, actionX, actionY, _submit.DesiredSize.Width, actionHeight);
            ArrangeCentered(_actions, actionX + WidthWithGap(_submit), actionY, _actions.DesiredSize.Width, actionHeight);
            return finalSize;
        }

        private static void ArrangeCentered(Control control, double x, double y, double width, double rowHeight)
        {
            double height = control.DesiredSize.Height;
            control.Arrange(new Rect(x, y + (rowHeight - height) / 2, width, height));
        }
    }
}
