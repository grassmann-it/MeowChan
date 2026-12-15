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
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruWorkbenchView
{
    private readonly ComboBox _sourcePicker = new()
    {
        Name = "BooruSourcePicker",
        SelectionBoxItemTemplate = new FuncDataTemplate<string>((name, _) => new TrimTipTextBlock
        {
            Text = name, VerticalAlignment = VerticalAlignment.Center
        }),
        IsVisible = false
    };

    private ComboBox BuildSourcePicker()
    {
        AutomationProperties.SetAutomationId(_sourcePicker, _sourcePicker.Name);
        ComboBoxItem[] items = _model.Sources.Select(source => new ComboBoxItem
        {
            Content = source.Search.ProviderName, Tag = source.Search
        }).Concat(_model.StartingSources.Select(starting =>
        {
            ComboBoxItem item = new() { IsEnabled = false, Opacity = 0.75, Tag = starting };
            item.Classes.Add("booru-source-starting");
            ToolTip.SetShowOnDisabled(item, true);
            return item;
        })).Concat(_model.DisabledSources.Select(disabled =>
        {
            ComboBoxItem item = new() { IsEnabled = true, Opacity = 0.75, Tag = disabled };
            item.Classes.Add("booru-source-disabled");
            return item;
        })).ToArray();
        _sourcePicker.ItemsSource = items;
        _sourcePicker.SelectionChanged += (_, _) =>
        {
            if (_applying || _sourcePicker.SelectedItem is not ComboBoxItem selected) return;
            DismissSearchPopups();
            DismissResultViewer();
            ReleaseGallery();
            _cursorPostId = null;
            _selectedResults.Clear();
            _autoSubmitOnEnableTabId = null;
            if (selected.Tag is IBooruSearchPort source)
                SearchTabs.SelectSource(source.ProviderId, source.InstanceId);
            else if (selected.Tag is BooruDisabledSourceInfo { IsDisabled: true } disabled)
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
            if (item.Tag is BooruDisabledSourceInfo inactive)
            {
                string state = Texts.T(inactive.IsDisabled ? "plugins.state.disabled" : "booru.startingSource.state");
                string text = inactive.Source.Name + " · " + state;
                item.Content = text;
                AutomationProperties.SetName(item, text);
                string tip = Texts.T(inactive.IsDisabled ? "booru.disabledSource.pickerTip" : "booru.startingSource.banner", inactive.Source.Name);
                AutomationProperties.SetHelpText(item, tip);
                ToolTip.SetTip(item, tip);
            }
        ComboBoxItem? selection = items.FirstOrDefault(item => item.Tag is IBooruSearchPort source
            ? source.ProviderId == view.ProviderId && source.InstanceId == view.InstanceId
            : item.Tag is BooruDisabledSourceInfo declared && declared.Source.SourceId == view.ProviderId
                && view.InstanceId == BooruPostKey.DefaultInstance);
        _sourcePicker.SelectedItem = selection;
        string selectedName = selection?.Content as string ?? label;
        AutomationProperties.SetName(_sourcePicker, selection is null ? label : label + " · " + selectedName);
        if (!Equals(ToolTip.GetTip(_sourcePicker), selectedName) && _searchHead.Parent is Control header)
            header.InvalidateMeasure();
        ToolTip.SetTip(_sourcePicker, selectedName);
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
    private readonly MenuItem[] _loadFilters = [new(), new(), new()];
    private readonly CountedPopupOption[] _loadFilterOptions = [new(), new(), new()];
    private readonly Border _filterMark = new()
    {
        Width = 6, Height = 6,
        [!Border.CornerRadiusProperty] = PillRadiusExtension.ForControl(),
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
        Margin = new(0, 4, 4, 0), IsHitTestVisible = false, IsVisible = false,
        [!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Accent")
    };
    private string _ratingSummary = string.Empty;
    private SearchAction[] _searchOptions = [];
    private SearchMenuTarget? _searchOptionsTarget;
    private readonly MenuItem[] _inputModes = [new(), new()];
    private readonly RatingSwitch[] _ratings = BooruRatingDraft.Codes.Select(code => new RatingSwitch(code)).ToArray();

    private void BuildSearchToolbar()
    {
        AutomationProperties.SetAutomationId(_alternateSubmit, AlternateSubmitName);
        CommandBindings.EnsureIconBeforeText(_alternateSubmit, CommandCatalog.Get(AlternateSubmitCommand).Icon);
        _alternateSubmit.Click += async (_, _) => await SubmitSearchAsync(alternate: true);

        MenuFlyout menu = new() { Placement = PlacementMode.Custom, CustomPopupPlacementCallback = MenuLayout.PlaceInWindow,
            OverlayInputPassThroughElement = _searchOverflow };
        PopupToggle.BindFlyout(_searchOverflow, menu);
        _searchOverflow.Focusable = true;
        bool pointerActivation = false;
        bool restoreOverflowFocus = false;
        object? overflowTab = null;
        _searchOverflow.AddHandler(PointerPressedEvent, (_, _) => pointerActivation = true,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        _searchOverflow.AddHandler(KeyDownEvent, (_, _) => pointerActivation = false,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        AutomationProperties.SetAutomationId(_openSearch, OpenSearchName);
        IconButtons.Record(_openSearch, OpenSearchIcon);
        _openSearch.Content = CommandBindings.ButtonIcon(OpenSearchIcon, 16, byKey: true);
        _openSearchItem.Icon = CommandBindings.IconFromKey(OpenSearchIcon, deferMask: true);
        SearchAction.ConnectItem(_openSearch, _openSearchItem, SearchOptionsCurrent);
        _openSearch.Click += (_, _) =>
        {
            if (BooruSearchLinks.ForSearch(_model.Search.View) is { } url)
                OpenActions.Start(() => OpenLinkAsync(url, failureKey: "booru.tabs.openSearchFailed"), "booru.search.openBrowser");
        };
        _ratingButtons = new() { Orientation = Orientation.Horizontal, Spacing = WorkspaceTokens.Space(4), VerticalAlignment = VerticalAlignment.Center };
        foreach (RatingSwitch rating in _ratings)
        {
            _ratingButtons.Children.Add(rating.Button);
            rating.CanInvoke = SearchOptionsCurrent;
            rating.Button.Click += (_, _) => ToggleRating(rating.Code);
        }
        BuildSearchMemoryActions();
        for (int i = 0; i < _inputModes.Length; i++)
        {
            int index = i;
            MenuItem item = _inputModes[i];
            item.ToggleType = MenuItemToggleType.Radio;
            item.GroupName = "BooruInputMode";
            item.Click += (_, _) => { if (SearchOptionsCurrent()) _mode.SelectedIndex = index; };
        }
        for (int i = 0; i < _loadFilters.Length; i++)
        {
            BooruLoadFilter filter = (BooruLoadFilter)i;
            MenuItem item = _loadFilters[i];
            item.ToggleType = MenuItemToggleType.Radio;
            item.GroupName = "BooruDisplayedResults";
            _loadFilterOptions[i].BindMenuItem(item);
            AutomationProperties.SetAutomationId(item, "BooruLoadFilter:" + filter);
            item.Click += (_, _) => { if (SearchOptionsCurrent()) _model.Search.SetLoadFilter(filter); };
        }
        _searchOptions =
        [
            new(_searchHistory, _searchHistoryItem),
            new(_pinnedSearchTags, _pinnedSearchTagsItem),
            SearchAction.ForCommand(_alternateSubmit, AlternateSubmitCommand, SearchOptionsCurrent),
            new(_openSearch, _openSearchItem),
            new(_ratingButtons, _ratings.Select(rating => rating.Item).ToArray())
        ];
        MenuFlyoutContent.PopulateOnOpening(menu, () =>
        {
            overflowTab = _tabs.SelectedItem;
            SearchMenuTarget target = CaptureSearchMenuTarget();
            _searchOptionsTarget = target;
            RenderSearchToolbar(target.View);
            restoreOverflowFocus = _searchOverflow.IsFocused && !pointerActivation;
            pointerActivation = false;
            EffectiveShortcutBindings bindings = ShortcutService.Current;
            foreach (SearchAction action in _searchOptions) action.RefreshGesture(bindings);
            PopulateSearchOptions(menu, target);
        });
        menu.Closed += (_, _) =>
        {
            object? closedTab = overflowTab;
            bool returnToOptions = restoreOverflowFocus;
            SearchMenuTarget? closedTarget = _searchOptionsTarget;
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_searchOptionsTarget, closedTarget)) _searchOptionsTarget = null;
                if (_closed || menu.IsOpen || !ReferenceEquals(_tabs.SelectedItem, closedTab) || !_input.IsEffectivelyVisible) return;
                if (TopLevel.GetTopLevel(this) is Window window && window.OwnedWindows.Any(child => child.IsVisible)) return;
                if (!returnToOptions || !_searchOverflow.IsEffectivelyVisible || !_searchOverflow.Focus())
                    FocusSearchInput();
            }, DispatcherPriority.Input);
        };

        foreach (SearchAction action in _searchOptions)
        {
            // Keep the command controls attached for their shared action and automation state.
            _searchHead.Children.Add(new Border { Child = action.Control, IsVisible = false });
        }
        BuildSourcePicker();
    }

    private void PopulateSearchOptions(MenuFlyout menu, SearchMenuTarget target)
    {
        menu.Items.Clear();
        MenuItem[] draft = _inputModes.Concat(_ratings.Select(rating => rating.Item))
            .Where(item => item.IsVisible).ToArray();
        AddSection("booru.toolbar.draft", draft, _ratingSummary);
        if (target.View.Status is BooruSearchStatus.Results or BooruSearchStatus.Empty || target.View.LoadFilter != BooruLoadFilter.All)
            AddSection("booru.toolbar.displayed", _loadFilters);
        ContextMenuBuilder actions = new();
        ComposeSearchScopeActions(actions, target);
        AddSection("booru.toolbar.searchActions", actions.ComposeItems().Concat(
            _searchOptions.Where(option => !ReferenceEquals(option.Control, _ratingButtons))
                .SelectMany(option => option.Items).Where(item => item.IsVisible)));

        void AddSection(string heading, IEnumerable<Control> items, string? note = null)
        {
            Control[] entries = items.ToArray();
            if (entries.Length == 0 && string.IsNullOrEmpty(note)) return;
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            ContextMenuBuilder section = new ContextMenuBuilder().GroupHeading(heading, Texts.T(heading));
            if (!string.IsNullOrEmpty(note)) section.Note(note);
            foreach (Control row in section.ComposeItems().Concat(entries)) menu.Items.Add(row);
        }
    }

    private void RenderSearchToolbar(BooruSearchView view)
    {
        if (_searchOptionsTarget is { } target && !IsCurrentSearchMenuTarget(target))
        {
            _searchOptionsTarget = null;
            _searchOverflow.Flyout?.Hide();
        }
        RenderSearchMemoryActions(view);
        _inputModes[0].Header = Texts.T("booru.ui.mode.tags");
        _inputModes[1].Header = Texts.T("booru.ui.mode.post");
        _inputModes[0].IsChecked = view.Mode == BooruInputMode.Tags;
        _inputModes[1].IsChecked = view.Mode == BooruInputMode.Post;
        foreach (MenuItem mode in _inputModes) mode.IsVisible = !_mode.IsVisible;
        string[] loadKeys = ["booru.ui.loadFilter.all", "booru.ui.loadFilter.toLoad", "booru.ui.loadFilter.saved"];
        for (int i = 0; i < loadKeys.Length; i++)
        {
            BooruLoadFilter filter = (BooruLoadFilter)i;
            int count = filter == BooruLoadFilter.All ? view.Rows.Length : view.Rows.Count(row => row.MatchesLoadFilter(filter));
            _loadFilterOptions[i].Update(Texts.T(loadKeys[i]), count);
            _loadFilters[i].IsChecked = i == (int)view.LoadFilter;
        }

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
        foreach (SearchAction action in _searchOptions) action.RefreshVisibility();

        BooruPostClaimRating? maximum = _model.Search.PreviewContent?.Snapshot.Settings.MaximumRating;
        string? ceiling = maximum switch
        {
            BooruPostClaimRating.General => Texts.T("booru.content.general"),
            BooruPostClaimRating.Sensitive => Texts.T("booru.content.sensitive"),
            BooruPostClaimRating.Questionable => Texts.T("booru.content.questionable"),
            BooruPostClaimRating.Explicit => Texts.T("booru.content.explicit"),
            _ => null
        };
        string[] selectedRatings = _ratings.Where(rating => rating.Button.IsVisible && rating.Button.IsChecked == true)
            .Select(rating => AutomationProperties.GetName(rating.Button) ?? string.Empty).ToArray();
        string effective = selectedRatings.Length > 0 ? string.Join(", ", selectedRatings)
            : view.AIBooruGeneralOnly ? Texts.T("booru.content.general") : Texts.T("booru.toolbar.ratingDefault");
        _ratingSummary = ceiling is not null ? Texts.T("booru.toolbar.ratingLimit", ceiling, effective)
            : _ratingButtons.IsVisible ? Texts.T("booru.toolbar.ratingSelection", effective) : string.Empty;
        bool active = view.LoadFilter != BooruLoadFilter.All || selectedRatings.Length > 0 || view.AIBooruGeneralOnly
            || maximum is not (null or BooruPostClaimRating.Explicit);
        string label = Texts.T("booru.toolbar.filter");
        string name = active ? Texts.T("booru.toolbar.filterActive") : label;
        SetSearchCaption(_filterLabel, label);
        _filterMark.IsVisible = active;
        // An active load filter also says how many results it shows (the summary that used to stand under the results).
        string tip = string.Join(Environment.NewLine, new[] { name, _ratingSummary, Texts.T(loadKeys[(int)view.LoadFilter]),
                LoadFilterSummary(view, view.VisibleRows.Length) }
            .Where(part => !string.IsNullOrEmpty(part)));
        ToolTip.SetTip(_searchOverflow, tip);
        AutomationProperties.SetName(_searchOverflow, name);
        AutomationProperties.SetHelpText(_searchOverflow, tip);
    }

    private bool SearchOptionsCurrent() =>
        _searchOptionsTarget is { } target && IsCurrentSearchMenuTarget(target);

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

    /// <summary>The help of the watcher tab speaks about watchers (their source and how a check works), not about the search.</summary>
    private HelpContent BuildWatcherHelp()
    {
        string source = DisplayedWatcherBinding.Source.ProviderName;
        List<string> paragraphs = [Texts.T("booru.ui.provider", source), Texts.T("booru.ui.watchers.intro", source)];
        return new HelpContent(Texts.T("downloads.watcher.tab"), paragraphs, []);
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
            SearchAction.ConnectItem(Button, Item, () => CanInvoke?.Invoke() == true);
        }

        internal Func<bool>? CanInvoke { get; set; }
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
        internal static SearchAction ForCommand(Button button, string command, Func<bool> current)
        {
            MenuItem item = new();
            item.Bind(MenuItem.HeaderProperty, button.GetObservable(Button.ContentProperty));
            ConnectItem(button, item, current);
            return new SearchAction(button, item) { Command = command };
        }

        internal static void ConnectItem(Button button, MenuItem item, Func<bool>? current = null)
        {
            item.Tag = button;
            item.Bind(AutomationProperties.NameProperty, button.GetObservable(AutomationProperties.NameProperty));
            item.Bind(IsEnabledProperty, button.GetObservable(IsEnabledProperty));
            item.Bind(AutomationProperties.HelpTextProperty, button.GetObservable(AutomationProperties.HelpTextProperty));
            item.Bind(ToolTip.TipProperty, button.GetObservable(ToolTip.TipProperty));
            ToolTip.SetShowOnDisabled(item, true);
            AutomationProperties.SetAutomationId(item, button.Name + "Overflow");
            item.Click += (_, _) =>
            {
                if (button.IsVisible && button.IsEffectivelyEnabled && (current?.Invoke() ?? item.IsAttachedToVisualTree()))
                    CommandBindings.InvokeAction(button);
            };
        }

        private string? Command { get; init; }
        internal Control Control { get; } = control;
        internal MenuItem[] Items { get; } = items;

        internal void RefreshGesture(EffectiveShortcutBindings bindings)
        {
            if (Command is not { } command) return;
            MenuItem item = Items[0];
            item.Icon ??= CommandBindings.Icon(command);
            CommandBindings.SetMenuGesture(item, bindings.For(command)
                .FirstOrDefault(gesture => ShortcutHelp.ActsHere(command, gesture, "booru", bindings)), bindings.Platform);
        }

        internal void RefreshVisibility()
        {
            foreach (MenuItem item in Items)
                item.IsVisible = Control.IsVisible && item.Tag is Button { IsVisible: true };
        }
    }

}
