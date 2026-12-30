using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruWorkbenchView
{
    private const double ToolbarGap = WorkspaceMetrics.Space8;
    private const double ToolbarGroupGap = 16;
    private const double MinimumQueryWidth = 160;

    private readonly StackPanel _pageActions = new() { Name = "BooruPageActions", Orientation = Orientation.Horizontal, Spacing = ToolbarGap };
    private readonly Grid _searchHead = new() { Name = "BooruSearchToolbar" };
    private readonly ToolbarLabel _watcherLabel = new("eye");
    private string _watcherFullLabel = string.Empty;
    private int _watcherCount;
    private readonly ToolbarLabel _privacyLabel = new(CommandCatalog.Get(PreviewPrivacyCommand).Icon);
    private readonly ToolbarLabel _submitLabel = new("search");
    private readonly ToolbarLabel _cancelLabel = new(CardMenuIcons.Cancel);
    private readonly ToolbarLabel _filterLabel = new("filter", opensMenu: true);

    private static double ToolbarHeight(Control host) =>
        host.TryFindResource(WorkspaceTokens.SizeControl, out object? token) && token is double height
            ? height : WorkspaceMetrics.InputHeight;

    private bool HasVisibleResultTools => _viewBar.IsVisible || _pager.IsVisible || _resultSelection.IsVisible;

    private void SyncToolbarTrailingSlots()
    {
        bool search = _searchHead.IsVisible;
        bool hasResultTools = HasVisibleResultTools;
        bool hasRefresh = _refresh.IsVisible;
        _resultSlots.IsVisible = search && hasResultTools;
        _refreshSlot.IsVisible = search && hasRefresh;
        if (_searchHead.Parent is SearchHeaderLayout header)
            header.SyncTrailingSlots(hasResultTools, hasRefresh);
    }

    private void SetSearchCaption(ToolbarLabel label, string text)
    {
        if (label.Text == text) return;
        label.Text = text;
        // A fixed-width column can absorb a label change without changing the grid's
        // desired size. Remeasure the header that determines those column widths.
        if (_searchHead.Parent is SearchHeaderLayout header) header.InvalidateMeasure();
    }

    private void SetWatcherCaption(string fullLabel, int count)
    {
        if (_watcherFullLabel == fullLabel && _watcherCount == count) return;
        _watcherFullLabel = fullLabel;
        _watcherCount = count;
        _openWatchers.InvalidateMeasure();
        if (_searchHead.Parent is SearchHeaderLayout header) header.InvalidateMeasure();
    }

    private Control BuildToolbarHeader()
    {
        _tabs.Classes.Add("booru-page-tabs");
        _tabs.ClipToBounds = true;
        _addTab.Header = _newTabButton;
        _tabRow.Children.Add(_tabs);
        Grid.SetColumn(_scrollTabsLeft, 1);
        Grid.SetColumn(_scrollTabsRight, 2);
        _tabRow.Children.AddRange([_scrollTabsLeft, _scrollTabsRight]);
        _searchHead.ColumnDefinitions = new("0,0,0,0,*,0,0,0,0");
        AutomationProperties.SetAutomationId(_searchHead, _searchHead.Name);
        _sourcePicker.HorizontalAlignment = HorizontalAlignment.Stretch;
        _mode.HorizontalAlignment = HorizontalAlignment.Stretch;
        _mode.MinWidth = 0;
        Panel input = new() { Children = { _input, _localTagStatus, BuildLocalTagPopup() } };
        Panel submit = new() { Children = { _submit, _cancel } };
        Control[] controls = [_sourcePicker, _mode, input, submit, _searchOverflow];
        for (int i = 0; i < controls.Length; i++)
        {
            Grid.SetColumn(controls[i], 2 * i);
            _searchHead.Children.Add(controls[i]);
        }
        BuildSearchToolbar();

        _searchOverflow.Classes.Remove("icon-square");
        _watcherLabel.Label.Classes.Add("tnum");
        _openWatchers.Content = _watcherLabel;
        IconButtons.Record(_openWatchers, "eye");
        _previewPrivacyButton.Content = _privacyLabel;
        IconButtons.Record(_previewPrivacyButton, CommandCatalog.Get(PreviewPrivacyCommand).Icon);
        _submit.Content = _submitLabel;
        IconButtons.Record(_submit, "search");
        _cancel.Content = _cancelLabel;
        IconButtons.Record(_cancel, CardMenuIcons.Cancel);
        IconButtons.Record(_searchOverflow, "filter");
        _searchOverflow.Content = new Panel { Children = { _filterLabel, _filterMark } };
        _searchOverflow.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _searchOverflow.VerticalContentAlignment = VerticalAlignment.Stretch;
        _searchHelp.ShowMenuChevron();
        foreach (TemplatedControl control in new TemplatedControl[]
                 { _sourcePicker, _mode, _input, _submit, _cancel, _searchOverflow,
                     _openWatchers, _previewPrivacyButton, _contentRules, _more, _searchHelp, _newTabButton,
                     _scrollTabsLeft, _scrollTabsRight })
        {
            control[!HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl);
            // Controls with fixed slots take their horizontal padding from the slot.
            control.MinHeight = 0;
            if (control is Button button)
            {
                button.Padding = default;
                button.MinWidth = 0;
                button.HorizontalContentAlignment = HorizontalAlignment.Center;
                button.VerticalContentAlignment = VerticalAlignment.Center;
            }
        }
        _pageActions.Children.AddRange([_openWatchers, _previewPrivacyButton, _contentRules, _searchHelp, _more]);
        return new SearchHeaderLayout(this);
    }

    private sealed class ToolbarLabel : IconLabel
    {
        private readonly bool _opensMenu;
        private readonly TextBlock _measure = new() { UseLayoutRounding = false };
        private bool _compactGap;

        internal ToolbarLabel(string icon, bool iconAfterLabel = false, bool opensMenu = false)
            : base(CommandBindings.IconFromKey(icon, deferMask: true), new TextBlock(),
                trailingIcon: opensMenu ? WorkspaceIcons.CreateChevron(compact: true) : null)
        {
            _opensMenu = opensMenu;
            TextFirst = iconAfterLabel;
            this[!LabelGapProperty] = new DynamicResourceExtension(WorkspaceTokens.IconTextGap);
            AutomationProperties.SetAccessibilityView(Label, AccessibilityView.Raw);
        }

        internal void SetIcon(string icon) => Icon = CommandBindings.IconFromKey(icon, deferMask: true);

        internal void SetShowLabel(bool show)
        {
            ShowLabel = show;
            bool compactGap = _opensMenu && !show;
            if (_compactGap == compactGap) return;
            _compactGap = compactGap;
            this[!LabelGapProperty] = new DynamicResourceExtension(
                compactGap ? WorkspaceTokens.IconTextGapCompact : WorkspaceTokens.IconTextGap);
        }

        internal double NaturalWidth(TemplatedControl button, double square, bool labelled = true, FontWeight? reserveWeight = null,
            string? labelText = null)
        {
            double gap = GapFor(button, labelled);
            double trailing = Children.Count > 2 && Children[2] is IconGlyph glyph ? glyph.SlotSize + gap : 0;
            double label = 0;
            if (labelled)
            {
                // Hidden buttons may not have a content presenter yet. Measure with the owner's typography.
                _measure.Text = labelText ?? Text;
                _measure.FontFamily = button.FontFamily;
                _measure.FontSize = button.FontSize;
                _measure.FontWeight = reserveWeight ?? button.FontWeight;
                _measure.FontStyle = button.FontStyle;
                _measure.FontStretch = button.FontStretch;
                _measure.FlowDirection = button.FlowDirection;
                _measure.Measure(Avalonia.Size.Infinity);
                label = _measure.DesiredSize.Width + gap;
            }
            double content = SlotForFont(button.FontSize) + trailing + label;
            return Math.Max(square, content + WorkspaceTokens.Space(labelled ? 16 : 8));
        }

        private double GapFor(TemplatedControl button, bool labelled)
        {
            string token = _opensMenu && !labelled ? WorkspaceTokens.IconTextGapCompact : WorkspaceTokens.IconTextGap;
            if (button.TryFindResource(token, out object? value) && value is double resolved) return resolved;
            return _opensMenu && !labelled ? WorkspaceMetrics.IconTextGapCompact : WorkspaceMetrics.IconTextGap;
        }
    }

    /// <summary>
    /// Lays out the search tabs and page actions above the search fields and result controls. The latter reserve space for refresh,
    /// selection, navigation and view switching. Width tiers are measured in the active language, with a second toolbar row for
    /// the result controls when the narrowest tier leaves too little room for the search field.
    /// </summary>
    private sealed class SearchHeaderLayout : Panel
    {
        // The page's margins (12 + 12): the drop rules speak of page widths, the layout gets the toolbar width.
        private const double PageInset = 24;
        private const double FieldMinimum = 320;
        private const double CompactFieldMinimum = MinimumQueryWidth;
        private const double NarrowPage = 1000;
        private const double TightGapPage = 900;
        private const double WrapPage = 640;
        private const double CompactSearchPage = 360;
        internal const int CapSourceTier = 1, IconViewTier = 2, IconDetailsTier = 3, CompactNavTier = 4,
            IconSearchTier = 5, CompactTier = 6, ModeTier = 7, ShortSourceTier = 8;
        private readonly BooruWorkbenchView _view;
        private readonly TextBlock _sourceMeasure = new();
        private int _actionTier = -1;
        private int _searchTier = ShortSourceTier;
        private double _lastSearchWidth = double.NaN;
        private bool _wrap;
        private bool _hasResultTools;
        private bool _hasRefresh;
        private double _height;
        private double _tabBudget;
        private double _resultsWidth;
        private double _itemGap;
        private double _groupGap;

        internal SearchHeaderLayout(BooruWorkbenchView view)
        {
            Name = "BooruPageToolbar";
            _view = view;
            // A language switch relabels the view button. The reserved column would otherwise keep the old label's width.
            view._viewOptionsLabel.PropertyChanged += (_, change) =>
            {
                // Posted: the button has measured its new label only after the running layout pass.
                if (change.Property == TextBlock.TextProperty)
                    Avalonia.Threading.Dispatcher.UIThread.Post(InvalidateMeasure, Avalonia.Threading.DispatcherPriority.Background);
            };
            // Result slots expand once hits exist and keep fixed widths across marks and view switches.
            foreach (Control slotTrigger in new Control[] { view._viewToggle, view._pager, view._resultSelection, view._mediaToggle })
                slotTrigger.PropertyChanged += (_, change) =>
                {
                    if (change.Property == IsVisibleProperty) InvalidateMeasure();
                };
            Children.AddRange([view._title, view._tabRow, view._pageActions, view._searchHead, view._refreshSlot, view._resultSlots]);
        }

        internal int SearchTier => _searchTier;
        internal bool Wraps => _wrap;

        internal void SyncTrailingSlots(bool hasResultTools, bool hasRefresh)
        {
            if (_hasResultTools == hasResultTools && _hasRefresh == hasRefresh) return;
            _hasResultTools = hasResultTools;
            _hasRefresh = hasRefresh;
            InvalidateMeasure();
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double width = double.IsFinite(availableSize.Width) ? availableSize.Width : 1256;
            _height = ToolbarHeight(this);
            _view._newTabButton.Width = _height;
            _view._contentRules.Width = _view._more.Width = _height;
            _view._searchHelp.Width = _height + WorkspaceMetrics.ChevronCompact;
            foreach (Button arrow in new[] { _view._scrollTabsLeft, _view._scrollTabsRight })
            {
                arrow.Width = _height;
                ((IconGlyph)arrow.Content!).SlotSize = _height <= 28 ? WorkspaceMetrics.ChevronCompact : WorkspaceMetrics.ChevronNormal;
            }

            _actionTier = ToolbarLabelTiers.Resolve(width, _actionTier, [1476, 1056]);
            MeasureWatcherAction();
            MeasurePrivacyAction();
            _view._pageActions.Measure(Avalonia.Size.Infinity);
            _tabBudget = Math.Max(0, width - _view._pageActions.DesiredSize.Width - ToolbarGroupGap);
            _view._tabRow.Measure(new Size(_tabBudget, _height));

            bool search = _view._searchHead.IsVisible;
            bool hasResultTools = _view.HasVisibleResultTools;
            bool hasRefresh = _view._refresh.IsVisible;
            _hasResultTools = hasResultTools;
            _hasRefresh = hasRefresh;
            if (search)
            {
                MeasureSearch(width, hasResultTools, hasRefresh);
                _view._searchHead.Measure(new Size(SearchWidth(width), _height));
                if (hasRefresh) _view._refreshSlot.Measure(new Size(_view._refreshSlot.Width, _height));
                if (hasResultTools) _view._resultSlots.Measure(new Size(_resultsWidth, _height));
            }
            _view._title.Measure(new Size(width, 0));
            bool secondSearchRow = _wrap && (hasRefresh || hasResultTools);
            double rows = search ? (secondSearchRow ? 3 : 2) : 1;
            return new Size(width, rows * _height + (rows - 1) * WorkspaceTokens.Space(8));
        }

        private void MeasureWatcherAction()
        {
            ToolbarLabel face = _view._watcherLabel;
            Button button = _view._openWatchers;
            string label = _actionTier == 0
                ? _view._watcherFullLabel
                : "(" + _view._watcherCount.ToString(Texts.Culture) + ")";
            face.Text = label;
            face.ShowLabel = true;
            double width = Math.Ceiling(face.NaturalWidth(button, _height, labelText: label));
            button.Width = _actionTier == 0 ? Math.Min(width, 136) : Math.Max(_height, width);
        }

        private void MeasurePrivacyAction()
        {
            const double maximumLabelledWidth = 154;
            ToolbarLabel face = _view._privacyLabel;
            ToggleButton button = _view._previewPrivacyButton;
            string label = _view._privacyFullLabel;
            double width = _height;
            if (_actionTier <= 1)
            {
                width = Math.Ceiling(face.NaturalWidth(button, _height, labelText: label));
                if (width > maximumLabelledWidth)
                {
                    label = Texts.T("booru.previewPrivacy.short");
                    width = Math.Ceiling(face.NaturalWidth(button, _height, labelText: label));
                }
            }
            face.Text = label;
            face.ShowLabel = _actionTier <= 1 && width <= maximumLabelledWidth;
            button.Width = face.ShowLabel ? width : _height;
        }

        private void MeasureSearch(double width, bool hasResultTools, bool hasRefresh)
        {
            double scale = LayoutHelper.GetLayoutScale(this);
            double Snap(double value) => UseLayoutRounding ? LayoutHelper.RoundLayoutValue(value, scale) : value;
            double Reserve(double value) => UseLayoutRounding ? LayoutHelper.RoundLayoutValueUp(value, scale) : value;
            double page = width + PageInset;
            // Snap the slots and gaps before summing them. Grid and StackPanel round their children independently.
            _itemGap = Snap(page < CompactSearchPage ? WorkspaceTokens.Space(4) : ToolbarGap);
            double h = Reserve(_height);
            bool hasSource = _view._sourcePicker.IsVisible;
            double sourceNatural = hasSource ? Math.Clamp(NaturalSourceWidth(), 168, Math.Max(168, width / 3)) : 0;
            // Search and the selected view use semibold in some states. Reserve that width across state changes.
            double submit = _view._submitLabel.NaturalWidth(_view._submit, h, reserveWeight: FontWeight.SemiBold);
            double cancel = _view._cancelLabel.NaturalWidth(_view._cancel, h);
            double submitText = Reserve(Math.Clamp(Math.Max(submit, cancel), 80, 120));
            double filterText = Reserve(Math.Max(96, _view._filterLabel.NaturalWidth(_view._searchOverflow, h)));
            double compactFilter = Reserve(_view._filterLabel.NaturalWidth(_view._searchOverflow, h, labelled: false));
            var segments = _view.ResultSegments();
            double[] segmentText = Array.ConvertAll(segments, item =>
                Reserve(Math.Clamp(item.Label.NaturalWidth(item.Button, h, reserveWeight: FontWeight.SemiBold), 92, 130)));
            double viewText = 0;
            foreach (double segment in segmentText) viewText += segment;
            double viewOverlap = (segments.Length - 1) * _view._viewToggle.SegmentOverlap;
            double detailsText = Reserve(Math.Clamp(_view._detailsLabel.NaturalWidth(_view._mediaToggle, h, reserveWeight: FontWeight.SemiBold), 92, 134));
            _view._viewOptionsButton.Measure(new Size(double.PositiveInfinity, h));
            double optionsWidth = Reserve(_view._viewOptionsButton.DesiredSize.Width);
            double ViewWidth(int tier) => (_view._viewToggle.IsVisible
                ? (tier >= IconViewTier ? segments.Length * h : viewText) - viewOverlap + _itemGap : 0)
                + optionsWidth;
            double wideGap = Snap(page < TightGapPage ? WorkspaceTokens.Space(8) : ToolbarGroupGap);

            bool hasResultBar = _view._viewToggle.IsVisible || _view._pager.IsVisible
                || _view._resultSelection.IsVisible || _view._mediaToggle.IsVisible;
            _view._itemStepper.SyncCompact(_height);
            _view._pageStepper.SyncCompact(_height);
            double center = Reserve(Math.Max(_view._itemStepper.NaturalCenter(), _view._pageStepper.NaturalCenter()));
            double Navigation(int tier) => hasResultBar
                ? 2 * _view._itemStepper.NaturalWidth(h, center, showGroupIcon: tier < CompactNavTier) + _itemGap : 0;
            double DetailsWidth(int tier) => hasResultBar ? (tier >= IconDetailsTier ? h : detailsText) : 0;

            Slots SlotsFor(int tier) => new(
                Source: !hasSource ? 0 : Reserve(tier < CapSourceTier ? sourceNatural
                    : tier >= CompactTier ? Math.Min(sourceNatural, 168) : Math.Min(sourceNatural, 180)),
                Mode: tier >= ModeTier ? 0 : Reserve(136),
                Submit: tier >= IconSearchTier ? h : submitText,
                Filter: tier >= IconSearchTier ? compactFilter : filterText,
                Refresh: h,
                Navigation: Navigation(tier),
                Chip: hasResultBar ? Reserve(tier >= CompactTier ? 56 : 80) : 0,
                View: ViewWidth(tier),
                Details: DetailsWidth(tier),
                Gap: tier >= CompactTier ? Snap(WorkspaceTokens.Space(8)) : wideGap,
                ItemGap: _itemGap,
                HasResultBar: hasResultBar);

            double[] needs = new double[ShortSourceTier];
            for (int tier = 0; tier < ShortSourceTier; tier++)
            {
                double used = SlotsFor(tier).Fixed;
                needs[tier] = used + MinimumQueryWidth + PageInset < NarrowPage ? used + MinimumQueryWidth
                    : Math.Max(NarrowPage - PageInset, used + FieldMinimum);
            }
            // A resize back to a known width should restore the same toolbar geometry.
            int previousTier = width == _lastSearchWidth ? _searchTier : 0;
            _searchTier = ToolbarLabelTiers.Resolve(width, previousTier, needs);
            _lastSearchWidth = width;
            Slots narrowest = SlotsFor(ShortSourceTier);
            _wrap = hasResultTools
                ? page < WrapPage || width < narrowest.Fixed + CompactFieldMinimum
                : page < WrapPage;
            Slots slots = SlotsFor(_searchTier);
            if (_searchTier >= ShortSourceTier && hasSource)
            {
                double trailing = (hasRefresh ? _itemGap + slots.Refresh : 0)
                    + (hasResultTools ? slots.Gap + slots.ResultWidth : 0);
                double searchWidth = _wrap ? width : width - trailing;
                double queryMinimum = page < NarrowPage && !_wrap && hasResultTools ? CompactFieldMinimum : MinimumQueryWidth;
                double sourceBudget = Snap(searchWidth - queryMinimum - slots.Submit - slots.Filter - 3 * _itemGap);
                double sourceMinimum = page < CompactSearchPage ? 2 * h : 120;
                slots = slots with { Source = Math.Clamp(sourceBudget, Math.Min(sourceMinimum, slots.Source), slots.Source) };
            }
            bool showMode = slots.Mode > 0;
            _groupGap = slots.Gap;

            if (_view._mode.IsVisible != showMode) _view._searchOverflow.Flyout?.Hide();
            if (!showMode)
            {
                _view._mode.IsDropDownOpen = false;
                if (_view._mode.IsKeyboardFocusWithin) _view.QueueSearchInputFocus(_view.SearchTabs.ActiveId);
            }
            _view._mode.IsVisible = showMode;
            bool showSearchLabels = _searchTier < IconSearchTier;
            _view._submitLabel.SetShowLabel(showSearchLabels);
            _view._cancelLabel.SetShowLabel(showSearchLabels);
            _view._filterLabel.SetShowLabel(showSearchLabels);

            double[] search = [slots.Source, slots.Mode, 0, slots.Submit, slots.Filter];
            ColumnDefinitions columns = _view._searchHead.ColumnDefinitions;
            for (int i = 0; i < search.Length; i++)
            {
                columns[2 * i].Width = i == 2 ? new GridLength(1, GridUnitType.Star) : new GridLength(search[i]);
                if (i < search.Length - 1) columns[2 * i + 1].Width = new GridLength(i == 2 || search[i] > 0 ? _itemGap : 0);
            }

            // The result slots keep their widths once hits exist, so a view switch or the first mark moves nothing.
            _view._itemStepper.ShowGroupIcon = _view._pageStepper.ShowGroupIcon = _searchTier < CompactNavTier;
            _view._itemStepper.CenterWidth = center;
            _view._pageStepper.CenterWidth = center;
            _view._resultSlots.Spacing = slots.Gap;
            _view._selectionSlot.IsVisible = hasResultBar;
            _view._navigationSlot.IsVisible = hasResultBar;
            _view._navigationSlot.Width = slots.Navigation;
            _view._selectionSlot.Width = slots.Chip;
            _view._viewBar.Spacing = _itemGap;
            _view._viewSlot.Width = slots.ViewSlotWidth;
            _resultsWidth = hasResultTools ? slots.ResultWidth : 0;
            for (int i = 0; i < segments.Length; i++)
            {
                segments[i].Label.ShowLabel = _searchTier < IconViewTier;
                segments[i].Button.Width = _searchTier < IconViewTier ? segmentText[i] : h;
            }
            _view._detailsLabel.ShowLabel = _searchTier < IconDetailsTier;
            _view._mediaToggle.Width = _searchTier < IconDetailsTier ? detailsText : h;

            _view._refreshSlot.Width = _view._refresh.Width = h;
            _view._pager.Spacing = _itemGap;
        }

        private readonly record struct Slots(double Source, double Mode, double Submit, double Filter, double Refresh, double Navigation, double Chip,
            double View, double Details, double Gap, double ItemGap, bool HasResultBar)
        {
            internal double ViewSlotWidth => View + (HasResultBar ? ItemGap + Details : 0);
            internal double ResultWidth => HasResultBar ? Chip + Navigation + ViewSlotWidth + 2 * Gap : ViewSlotWidth;

            // Everything of row 2 but the field, including the gaps next to Refresh and Details.
            internal double Fixed => Source + (Source > 0 ? ItemGap : 0) + Mode + (Mode > 0 ? ItemGap : 0) + ItemGap + Submit
                + ItemGap + Filter + ItemGap + Refresh + Gap + ResultWidth;
        }

        private double SearchWidth(double width)
        {
            if (_wrap) return width;
            double trailing = (_hasRefresh ? _itemGap + _view._refreshSlot.Width : 0)
                + (_hasResultTools ? _groupGap + _resultsWidth : 0);
            return Math.Max(0, width - trailing);
        }

        private double NaturalSourceWidth()
        {
            ComboBox picker = _view._sourcePicker;
            _sourceMeasure.Text = (picker.SelectedItem as ComboBoxItem)?.Content as string ?? picker.PlaceholderText;
            _sourceMeasure.FontFamily = picker.FontFamily;
            _sourceMeasure.FontSize = picker.FontSize;
            _sourceMeasure.FontWeight = picker.FontWeight;
            _sourceMeasure.FontStyle = picker.FontStyle;
            _sourceMeasure.FontStretch = picker.FontStretch;
            _sourceMeasure.Measure(Avalonia.Size.Infinity);
            double glyphWidth = picker.TryFindResource("ComboBoxIconWidth", out object? token) && token is double width
                ? width : _height;
            return Math.Ceiling(_sourceMeasure.DesiredSize.Width + picker.Padding.Left + picker.Padding.Right + glyphWidth) + 1;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            _view._title.Arrange(new Rect(new Size(finalSize.Width, 0)));
            _view._tabRow.Arrange(new Rect(0, 0, _tabBudget, _height));
            double actions = _view._pageActions.DesiredSize.Width;
            _view._pageActions.Arrange(new Rect(Math.Max(0, finalSize.Width - actions), 0, actions, _height));
            if (_view._searchHead.IsVisible)
            {
                double row = _height + WorkspaceTokens.Space(8);
                double searchWidth = SearchWidth(finalSize.Width);
                double refreshWidth = _view._refreshSlot.Width;
                _view._searchHead.Arrange(new Rect(0, row, searchWidth, _height));
                double results = _hasResultTools ? Math.Min(_resultsWidth, finalSize.Width) : 0;
                if (_wrap)
                {
                    if (_hasResultTools)
                    {
                        double resultsLeft = finalSize.Width - results;
                        double refreshLeft = Math.Max(0, resultsLeft - _groupGap - refreshWidth);
                        if (_hasRefresh) _view._refreshSlot.Arrange(new Rect(refreshLeft, 2 * row, refreshWidth, _height));
                        _view._resultSlots.Arrange(new Rect(resultsLeft, 2 * row, results, _height));
                    }
                    else if (_hasRefresh)
                    {
                        _view._refreshSlot.Arrange(new Rect(Math.Max(0, finalSize.Width - refreshWidth), 2 * row, refreshWidth, _height));
                    }
                }
                else
                {
                    if (_hasRefresh) _view._refreshSlot.Arrange(new Rect(searchWidth + _itemGap, row, refreshWidth, _height));
                    if (_hasResultTools) _view._resultSlots.Arrange(new Rect(finalSize.Width - results, row, results, _height));
                }
            }
            return finalSize;
        }
    }

    private readonly SidebarToggleGroup _panelSlot = new() { Name = "BooruResultPanelSlot" };
    private readonly ToolbarLabel _listLabel = new("list");
    private readonly ToolbarLabel _gridLabel = new("grid");
    private readonly ToolbarLabel _galleryLabel = new("image");

    private (ToggleButton Button, ToolbarLabel Label, string Key)[] ResultSegments() =>
        [(_viewToggle.First, _listLabel, "tagging.page.view.list"),
         (_viewToggle.Second, _gridLabel, "tagging.page.view.grid"),
         (_viewToggle.Third, _galleryLabel, "booru.gallery.name")];
}
