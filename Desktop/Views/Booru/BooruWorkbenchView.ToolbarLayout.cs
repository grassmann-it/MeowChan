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
    private const double ToolbarGap = 6;
    private const double ToolbarGroupGap = 16;
    private const double MinimumQueryWidth = 160;

    private readonly StackPanel _pageActions = new() { Name = "BooruPageActions", Orientation = Orientation.Horizontal, Spacing = ToolbarGap };
    private readonly Grid _searchHead = new() { Name = "BooruSearchToolbar" };
    private readonly ToolbarLabel _watcherLabel = new("eye");
    private readonly ToolbarLabel _privacyLabel = new(CommandCatalog.Get(PreviewPrivacyCommand).Icon);
    private readonly ToolbarLabel _submitLabel = new("search");
    private readonly ToolbarLabel _cancelLabel = new(CardMenuIcons.Cancel);
    private readonly ToolbarLabel _filterLabel = new("sliders", opensMenu: true);

    private static double ToolbarHeight(Control host) =>
        host.TryFindResource(WorkspaceTokens.SizeControl, out object? token) && token is double height
            ? height : WorkspaceMetrics.InputHeight;

    private void SetSearchCaption(ToolbarLabel label, string text)
    {
        if (label.Text == text) return;
        label.Text = text;
        // A fixed-width column can absorb a label change without changing the grid's
        // desired size. Remeasure the header that determines those column widths.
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
        _openWatchers.Content = _watcherLabel;
        IconButtons.Record(_openWatchers, "eye");
        _previewPrivacyButton.Content = _privacyLabel;
        IconButtons.Record(_previewPrivacyButton, CommandCatalog.Get(PreviewPrivacyCommand).Icon);
        _submit.Content = _submitLabel;
        IconButtons.Record(_submit, "search");
        _cancel.Content = _cancelLabel;
        IconButtons.Record(_cancel, CardMenuIcons.Cancel);
        IconButtons.Record(_searchOverflow, "sliders");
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
        internal ToolbarLabel(string icon, bool iconAfterLabel = false, bool opensMenu = false)
            : base(CommandBindings.IconFromKey(icon, deferMask: true), new TextBlock(),
                trailingIcon: opensMenu ? WorkspaceIcons.CreateChevron(compact: true) : null)
        {
            TextFirst = iconAfterLabel;
            this[!LabelGapProperty] = new DynamicResourceExtension("Workspace.Layout.Space.IconText");
            AutomationProperties.SetAccessibilityView(Label, AccessibilityView.Raw);
        }

        internal void SetIcon(string icon) => Icon = CommandBindings.IconFromKey(icon, deferMask: true);

        internal double NaturalWidth(double square, bool labelled = true)
        {
            double trailing = Children.Count > 2 && Children[2] is IconGlyph glyph ? glyph.SlotSize + LabelGap : 0;
            double content = SlotWidth + trailing + (labelled ? MeasureLabelWidth() : 0);
            return Math.Max(square, content + WorkspaceTokens.Space(labelled ? 16 : 8));
        }
    }

    /// <summary>
    /// The two chrome rows of the Danbooru page (booru-design-final 3.1). Row 1: search tabs and page actions. Row 2: source, mode, search
    /// field, Search and Filter, then the result slots (navigation, selection chip, view, Details) at fixed widths. Only the field gives up
    /// room; while it would be narrower than 320 DIP (160 below a page width of 1000), the row drops in this order: the mode moves into the
    /// filter menu, the view segments and Details become icons, Search and Filter become icons, navigation and chip go compact with an
    /// 8 DIP group gap, the source is shortened. Below 640 DIP the result slots wrap under the search. Each step is chosen from measured,
    /// localized natural widths with hysteresis, never from the tab strip or a visible label width.
    /// </summary>
    private sealed class SearchHeaderLayout : Panel
    {
        // The page's margins (12 + 12): the drop rules speak of page widths, the layout gets the toolbar width.
        private const double PageInset = 24;
        private const double FieldMinimum = 320;
        private const double NarrowPage = 1000;
        private const double TightGapPage = 900;
        private const double WrapPage = 640;
        internal const int ModeTier = 1, IconViewTier = 2, IconDetailsTier = 3, IconSearchTier = 4, CompactTier = 5, ShortSourceTier = 6;
        private readonly BooruWorkbenchView _view;
        private readonly TextBlock _sourceMeasure = new();
        private readonly TextBlock _counterMeasure = new() { Classes = { "workspace-meta", "tnum" } };
        private int _actionTier = -1;
        private int _searchTier = -1;
        private bool _wrap;
        private double _height;
        private double _tabBudget;
        private double _resultsWidth;
        private double _groupGap = ToolbarGroupGap;

        internal SearchHeaderLayout(BooruWorkbenchView view)
        {
            Name = "BooruPageToolbar";
            _view = view;
            Children.AddRange([view._title, view._tabRow, view._pageActions, view._searchHead, view._resultSlots]);
        }

        internal int SearchTier => _searchTier;
        internal bool Wraps => _wrap;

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
            _view._watcherLabel.ShowLabel = _actionTier == 0;
            _view._privacyLabel.ShowLabel = _actionTier <= 1;
            _view._openWatchers.Width = _actionTier == 0 ? Math.Min(_view._watcherLabel.NaturalWidth(_height), 136) : _height;
            _view._previewPrivacyButton.Width = _actionTier <= 1 ? Math.Min(_view._privacyLabel.NaturalWidth(_height), 154) : _height;
            _view._pageActions.Measure(Avalonia.Size.Infinity);
            _tabBudget = Math.Max(0, width - _view._pageActions.DesiredSize.Width - ToolbarGroupGap);
            _view._tabRow.Measure(new Size(_tabBudget, _height));

            bool search = _view._searchHead.IsVisible;
            if (search)
            {
                MeasureSearch(width);
                double searchWidth = _wrap ? width : Math.Max(0, width - _resultsWidth - _groupGap);
                _view._searchHead.Measure(new Size(searchWidth, _height));
                _view._resultSlots.Measure(new Size(_resultsWidth, _height));
            }
            _view._title.Measure(new Size(width, 0));
            double rows = search ? (_wrap ? 3 : 2) : 1;
            return new Size(width, rows * _height + (rows - 1) * WorkspaceTokens.Space(8));
        }

        private void MeasureSearch(double width)
        {
            double page = width + PageInset;
            double h = _height;
            bool hasSource = _view._sourcePicker.IsVisible;
            double sourceNatural = hasSource ? Math.Clamp(NaturalSourceWidth(), 168, Math.Max(168, width / 3)) : 0;
            double submitText = Math.Clamp(Math.Max(_view._submitLabel.NaturalWidth(h), _view._cancelLabel.NaturalWidth(h)), 80, 120);
            double filterText = Math.Max(96, _view._filterLabel.NaturalWidth(h));
            double compactFilter = _view._filterLabel.NaturalWidth(h, labelled: false);
            var segments = _view.ResultSegments();
            double[] segmentText = Array.ConvertAll(segments, item => Math.Clamp(item.Label.NaturalWidth(h), 92, 130));
            double viewText = 0;
            foreach (double segment in segmentText) viewText += segment;
            double detailsText = Math.Clamp(_view._detailsLabel.NaturalWidth(h), 92, 134);
            double wideGap = page < TightGapPage ? WorkspaceTokens.Space(8) : ToolbarGroupGap;

            Slots SlotsFor(int tier) => new(
                Source: !hasSource ? 0 : tier == 0 ? sourceNatural : tier >= ShortSourceTier ? 96 : 144,
                Mode: tier >= ModeTier ? 0 : 136,
                Submit: tier >= IconSearchTier ? h : submitText,
                Filter: tier >= IconSearchTier ? compactFilter : filterText,
                Refresh: h,
                Navigation: tier >= CompactTier ? 196 : 256,
                Chip: tier >= CompactTier ? 56 : 80,
                View: tier >= IconViewTier ? 3 * h : viewText,
                Details: tier >= IconDetailsTier ? h : detailsText,
                Gap: tier >= CompactTier ? WorkspaceTokens.Space(8) : wideGap);

            double[] needs = new double[ShortSourceTier];
            for (int tier = 0; tier < needs.Length; tier++)
            {
                double used = SlotsFor(tier).Fixed;
                needs[tier] = used + MinimumQueryWidth + PageInset < NarrowPage ? used + MinimumQueryWidth
                    : Math.Max(NarrowPage - PageInset, used + FieldMinimum);
            }
            _searchTier = ToolbarLabelTiers.Resolve(width, _searchTier, needs);
            _wrap = page < WrapPage;
            Slots slots = SlotsFor(_searchTier);
            if (_searchTier >= ShortSourceTier && hasSource)
            {
                double searchWidth = _wrap ? width : width - slots.ResultWidth - slots.Gap;
                double sourceBudget = searchWidth - MinimumQueryWidth - slots.Submit - slots.Filter - 3 * ToolbarGap;
                slots = slots with { Source = Math.Clamp(sourceBudget, Math.Min(h, slots.Source), slots.Source) };
            }
            bool showMode = slots.Mode > 0;
            bool compact = _searchTier >= CompactTier;
            _groupGap = slots.Gap;

            if (_view._mode.IsVisible != showMode) _view._searchOverflow.Flyout?.Hide();
            if (!showMode)
            {
                _view._mode.IsDropDownOpen = false;
                if (_view._mode.IsKeyboardFocusWithin) _view.QueueSearchInputFocus(_view.SearchTabs.ActiveId);
            }
            _view._mode.IsVisible = showMode;
            _view._submitLabel.ShowLabel = _view._cancelLabel.ShowLabel = _view._filterLabel.ShowLabel = _searchTier < IconSearchTier;

            double[] search = [slots.Source, slots.Mode, 0, slots.Submit, slots.Filter];
            ColumnDefinitions columns = _view._searchHead.ColumnDefinitions;
            for (int i = 0; i < search.Length; i++)
            {
                columns[2 * i].Width = i == 2 ? new GridLength(1, GridUnitType.Star) : new GridLength(search[i]);
                if (i < search.Length - 1) columns[2 * i + 1].Width = new GridLength(i == 2 || search[i] > 0 ? ToolbarGap : 0);
            }

            // The result slots keep their widths whatever they show, so a view switch or the first mark moves nothing.
            _view._compactResults = compact;
            _view._resultSlots.Spacing = slots.Gap;
            _view._navigationSlot.Width = slots.Refresh + ToolbarGap + slots.Navigation;
            _view._selectionSlot.Width = slots.Chip;
            _view._viewSlot.Width = slots.View + WorkspaceTokens.Space(8) + slots.Details;
            _resultsWidth = slots.ResultWidth;
            for (int i = 0; i < segments.Length; i++)
            {
                segments[i].Label.ShowLabel = _searchTier < IconViewTier;
                segments[i].Button.Width = _searchTier < IconViewTier ? segmentText[i] : h;
            }
            _view._detailsLabel.ShowLabel = _searchTier < IconDetailsTier;
            _view._mediaToggle.Width = _searchTier < IconDetailsTier ? detailsText : h;

            _view._refresh.Width = _view._previous.Width = _view._next.Width = h;
            _view._pager.Spacing = ToolbarGap;
            BooruSearchView result = _view._model.Search.View;
            _view.RenderResultPosition(result, compact);
            double counter = NaturalCounterWidth();
            _view._postCounter.Width = counter;
            bool gallery = _view._postCounter.IsVisible;
            double pageGap = compact ? ToolbarGap : GalleryPageMenuGap;
            _view._position.Margin = gallery ? new Thickness(pageGap - ToolbarGap, 0, 0, 0) : default;
            if (gallery)
                _view._position.Width = Math.Max(h, slots.Navigation - 2 * h - 2 * ToolbarGap - counter - pageGap);
            else
            {
                // ⏮ ‹ [n] of N › [⋯] (compact ‹ [n]/N › [⋯]): "of N" is as wide as the highest page in this
                // language, the field takes the rest, so the slot keeps its width whatever the page.
                bool first = !compact;
                PageSteps steps = _view._inlineSteps;
                steps.First.Width = _view._position.Width = h;
                double total = NaturalTotalWidth(compact);
                steps.Total.Width = total;
                int buttons = 2 + (first ? 1 : 0) + (_view._position.IsVisible ? 1 : 0);
                double gaps = (buttons + 1) * ToolbarGap;
                steps.Number.Width = Math.Max(36, slots.Navigation - buttons * h - total - gaps);
                // The tier is decided here, not when the result renders: a resize alone turns ⏮ and "of N" on or off.
                steps.First.IsVisible = first && steps.Number.IsVisible;
                PresentPageTotal(steps, result, compact, menu: false);
            }
            if (_view._positionLabel.Icon is IconGlyph chevron)
                chevron.SlotSize = h <= 28 ? WorkspaceMetrics.ChevronCompact : WorkspaceMetrics.ChevronNormal;
        }

        private readonly record struct Slots(double Source, double Mode, double Submit, double Filter, double Refresh, double Navigation, double Chip,
            double View, double Details, double Gap)
        {
            internal double ResultWidth => Refresh + ToolbarGap + Navigation + Chip + View + WorkspaceTokens.Space(8) + Details + 2 * Gap;

            // Everything of row 2 but the field: the search group's 6 DIP gaps, three group gaps and 8 DIP from the view to Details.
            internal double Fixed => Source + (Source > 0 ? ToolbarGap : 0) + Mode + (Mode > 0 ? ToolbarGap : 0) + ToolbarGap + Submit
                + ToolbarGap + Filter + Gap + ResultWidth;
        }

        /// <summary>The post counter is as wide as "100/100" in tabular figures, so it does not jitter while paging.</summary>
        private double NaturalCounterWidth()
        {
            _counterMeasure.Text = Texts.T("booru.toolbar.postCounter", 100, 100);
            _counterMeasure.FontFamily = _view._postCounter.FontFamily;
            _counterMeasure.FontSize = _view._postCounter.FontSize;
            _counterMeasure.FontWeight = _view._postCounter.FontWeight;
            _counterMeasure.Measure(Avalonia.Size.Infinity);
            return Math.Ceiling(_counterMeasure.DesiredSize.Width) + WorkspaceTokens.Space(4);
        }

        /// <summary>"of 1,000" (compact "/1,000") for the highest page a search can reach, in the current language.</summary>
        private double NaturalTotalWidth(bool compact)
        {
            string highest = Config.BooruSearchPagesMaximum.ToString("N0", Texts.Culture);
            _counterMeasure.Text = compact ? "/" + highest : Texts.T("booru.toolbar.pageTotal", highest);
            TextBlock total = _view._inlineSteps.Total;
            _counterMeasure.FontFamily = total.FontFamily;
            _counterMeasure.FontSize = total.FontSize;
            _counterMeasure.FontWeight = total.FontWeight;
            _counterMeasure.Measure(Avalonia.Size.Infinity);
            return Math.Ceiling(_counterMeasure.DesiredSize.Width) + WorkspaceTokens.Space(2);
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
                double searchWidth = _wrap ? finalSize.Width : Math.Max(0, finalSize.Width - _resultsWidth - _groupGap);
                _view._searchHead.Arrange(new Rect(0, row, searchWidth, _height));
                double results = Math.Min(_resultsWidth, finalSize.Width);
                _view._resultSlots.Arrange(_wrap ? new Rect(0, 2 * row, results, _height)
                    : new Rect(finalSize.Width - results, row, results, _height));
            }
            return finalSize;
        }
    }

    private const double GalleryPageMenuGap = 8;
    private readonly SidebarToggleGroup _panelSlot = new() { Name = "BooruResultPanelSlot" };
    private readonly ToolbarLabel _listLabel = new("list");
    private readonly ToolbarLabel _gridLabel = new("grid");
    private readonly ToolbarLabel _galleryLabel = new("image");
    private bool _compactResults;

    private (ToggleButton Button, ToolbarLabel Label, string Key)[] ResultSegments() =>
        [(_viewToggle.First, _listLabel, "tagging.page.view.list"),
         (_viewToggle.Second, _gridLabel, "tagging.page.view.grid"),
         (_viewToggle.Third, _galleryLabel, "booru.gallery.name")];
}
