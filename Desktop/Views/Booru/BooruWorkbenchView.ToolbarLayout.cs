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
    private readonly ToolbarLabel _filterLabel = new("sliders");

    private static double ToolbarHeight(Control host) =>
        host.TryFindResource(WorkspaceTokens.SizeControl, out object? token) && token is double height
            ? height : WorkspaceMetrics.InputHeight;

    private Control BuildToolbarHeader()
    {
        _tabs.Classes.Add("booru-page-tabs");
        _tabs.ClipToBounds = true;
        Grid tabs = new() { Name = "BooruHeaderTabs", ColumnDefinitions = new("*,Auto"), HorizontalAlignment = HorizontalAlignment.Left };
        Grid.SetColumn(_newTabButton, 1);
        tabs.Children.AddRange([_tabs, _newTabButton]);
        _searchHead.ColumnDefinitions = new("0,0,0,0,*,0,0,0,0");
        AutomationProperties.SetAutomationId(_searchHead, _searchHead.Name);
        _sourcePicker.HorizontalAlignment = HorizontalAlignment.Stretch;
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
        foreach (TemplatedControl control in new TemplatedControl[]
                 { _sourcePicker, _mode, _input, _submit, _cancel, _searchOverflow,
                     _openWatchers, _previewPrivacyButton, _more, _searchHelp, _newTabButton })
        {
            control[!HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl);
            // Controls with fixed slots take their horizontal padding from the slot.
            control.MinHeight = 0;
            if (control is Button button)
            {
                button.Padding = default;
                button.MinWidth = 0;
            }
        }
        _pageActions.Children.AddRange([_openWatchers, _previewPrivacyButton, _more, _searchHelp]);
        return new SearchHeaderLayout(this, tabs);
    }

    private sealed class ToolbarLabel : Grid
    {
        private readonly TextBlock _label = new()
        {
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
        };

        internal ToolbarLabel(string icon, int iconSize = 16, bool iconAfterLabel = false)
        {
            ColumnDefinitions = iconAfterLabel ? new("*,Auto") : new("Auto,*");
            VerticalAlignment = VerticalAlignment.Center;
            HorizontalAlignment = HorizontalAlignment.Center;
            SetIcon(icon, iconSize);
            Grid.SetColumn(Icon, iconAfterLabel ? 1 : 0);
            Grid.SetColumn(_label, iconAfterLabel ? 0 : 1);
            ColumnSpacing = ToolbarGap;
            AutomationProperties.SetAccessibilityView(_label, AccessibilityView.Raw);
            Children.Add(_label);
        }

        internal Control Icon
        {
            get => Children[0];
            set
            {
                value.VerticalAlignment = VerticalAlignment.Center;
                if (Children.Count == 0) Children.Add(value);
                else Children[0] = value;
            }
        }

        internal void SetIcon(string icon, int size = 16) =>
            Icon = CommandBindings.FollowLabel(CommandBindings.IconFromKey(icon, size, deferMask: true), _label);

        internal string? Text { set => _label.Text = value; }
        internal bool ShowLabel
        {
            set
            {
                _label.IsVisible = value;
                ColumnSpacing = value ? ToolbarGap : 0;
            }
        }

        internal double NaturalWidth(double square, int icon = 16)
        {
            // Validate/measure the full label independently of the visible variant.
            TextBlock measure = new() { Text = _label.Text, FontFamily = _label.FontFamily, FontSize = _label.FontSize,
                FontWeight = _label.FontWeight, FontStyle = _label.FontStyle };
            measure.Measure(Avalonia.Size.Infinity);
            return Math.Max(square, measure.DesiredSize.Width + icon + ToolbarGap + WorkspaceTokens.Space(16));
        }
    }

    private sealed class SearchHeaderLayout : Panel
    {
        private readonly BooruWorkbenchView _view;
        private readonly Grid _tabs;
        private readonly TextBlock _sourceMeasure = new();
        private int _tier = -1;
        private int _sourceTier = -1;
        private double _tabsWidth, _searchWidth, _searchX, _height;
        private bool _wrap;

        internal SearchHeaderLayout(BooruWorkbenchView view, Grid tabs)
        {
            Name = "BooruPageToolbar";
            (_view, _tabs) = (view, tabs);
            Children.AddRange([view._title, tabs, view._searchHead, view._pageActions]);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double width = double.IsFinite(availableSize.Width) ? availableSize.Width : 1256;
            _height = ToolbarHeight(this);
            _view._newTabButton.Width = _height;

            double watcher = _view._watcherLabel.NaturalWidth(_height);
            double privacy = _view._privacyLabel.NaturalWidth(_height);
            _tier = ToolbarLabelTiers.Resolve(width, _tier, [1476, 1056, 976]);
            _view._watcherLabel.ShowLabel = _tier == 0;
            _view._privacyLabel.ShowLabel = _tier <= 1;
            _view._openWatchers.Width = _tier == 0 ? Math.Min(watcher, 136) : _height;
            _view._previewPrivacyButton.Width = _tier <= 1 ? Math.Min(privacy, 154) : _height;
            _view._more.Width = _view._searchHelp.Width = _height;
            _view._pageActions.Measure(Avalonia.Size.Infinity);

            bool search = _view._searchHead.IsVisible;
            double actionBudget = _tier == 0 ? 336 : _tier == 1 ? 284 : 148;
            double actions = _view._pageActions.DesiredSize.Width;
            double desiredTabs = width <= 1256 ? 140 + (width - 776) / 6 : 220 + (width - 1256) * 132 / 640;
            _tabsWidth = Math.Clamp(desiredTabs, 108, 352);
            bool compact = _tier == 3;
            _sourceTier = ToolbarLabelTiers.Resolve(width, _sourceTier, [832]);
            double source = !_view._sourcePicker.IsVisible ? 0 : _tier == 0 ? 168 : _sourceTier == 0 ? 144 : 96;
            double mode = _tier == 0 ? 136 : 0;
            double submit = compact ? _height : Math.Clamp(
                Math.Max(_view._submitLabel.NaturalWidth(_height), _view._cancelLabel.NaturalWidth(_height)), 80, 120);
            double filter = compact ? _height : Math.Clamp(_view._filterLabel.NaturalWidth(_height), 96, 116);
            double gaps = ToolbarGap * (2 + (source > 0 ? 1 : 0) + (mode > 0 ? 1 : 0));
            double minSearch = source + mode + submit + filter + gaps + MinimumQueryWidth;
            double gap = _tier == 0 ? 0 : ToolbarGroupGap;
            _wrap = search && width < _tabsWidth + ToolbarGroupGap + minSearch + actions + gap;
            if (!search || _wrap) _tabsWidth = Math.Min(width - actions - ToolbarGap, 352);
            _tabsWidth = Math.Max(0, _tabsWidth);
            double tabTitleWidth = Math.Clamp(_tabsWidth - 2 * _height - 32, 32, 160);
            foreach (SearchTabControl tab in _view._searchItems.Values) tab.Header.Title.MaxWidth = tabTitleWidth;
            if (_view._watcherHeader is { } watcherHeader) watcherHeader.Title.MaxWidth = tabTitleWidth;
            _searchX = _wrap ? 0 : _tabsWidth + ToolbarGroupGap;
            double available = _wrap ? width : width - _searchX - Math.Max(actions, actionBudget) - gap;
            if (!_wrap && available < minSearch) available = width - _searchX - actions - gap;
            if (_wrap && width < minSearch) source = Math.Max(0, source - (minSearch - width));
            double searchBudget = _tier == 0 ? 1016 : compact ? 456 : 720;
            if (source > 0 && _tier == 0 && available > minSearch)
            {
                // Use the free space in the wide head while keeping the query at least editable.
                double extra = Math.Clamp(NaturalSourceWidth() - source, 0, available - minSearch);
                source += extra;
                searchBudget += extra;
            }
            _searchWidth = Math.Max(0, Math.Min(available, searchBudget));

            // A zero-width mode slot stays out of the input order. Its command remains in the filter flyout.
            bool showMode = _tier == 0;
            if (_view._mode.IsVisible != showMode) _view._searchOverflow.Flyout?.Hide();
            if (!showMode)
            {
                _view._mode.IsDropDownOpen = false;
                if (_view._mode.IsKeyboardFocusWithin) _view.QueueSearchInputFocus(_view.SearchTabs.ActiveId);
            }
            _view._mode.IsVisible = showMode;
            _view._submitLabel.ShowLabel = _view._cancelLabel.ShowLabel = _view._filterLabel.ShowLabel = !compact;
            SetSearchColumns(source, mode, submit, filter, gaps);
            _tabs.Measure(new Size(_tabsWidth, _height));
            _view._searchHead.Measure(new Size(_searchWidth, _height));
            _view._title.Measure(new Size(width, 0));
            return new Size(width, _wrap ? 2 * _height + WorkspaceTokens.Space(8) : _height);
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

        private void SetSearchColumns(double source, double mode, double submit, double filter, double gaps)
        {
            // Hidden slots have no width and no trailing gap.
            double input = Math.Clamp(_searchWidth - source - mode - submit - filter - gaps, 0, 512);
            double[] widths = [source, mode, input, submit, filter];
            ColumnDefinitions columns = _view._searchHead.ColumnDefinitions;
            for (int i = 0; i < widths.Length; i++)
            {
                columns[2 * i].Width = new GridLength(widths[i]);
                if (i < widths.Length - 1) columns[2 * i + 1].Width = new GridLength(widths[i] > 0 ? ToolbarGap : 0);
            }
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            _view._title.Arrange(new Rect(new Size(finalSize.Width, 0)));
            _tabs.Arrange(new Rect(0, 0, _tabsWidth, _height));
            double actions = _view._pageActions.DesiredSize.Width;
            _view._pageActions.Arrange(new Rect(Math.Max(0, finalSize.Width - actions), 0, actions, _height));
            _view._searchHead.Arrange(new Rect(_searchX, _wrap ? _height + WorkspaceTokens.Space(8) : 0, _searchWidth, _height));
            return finalSize;
        }
    }

    private readonly SidebarToggleGroup _panelSlot = new() { Name = "BooruResultPanelSlot" };
    private readonly ToolbarLabel _listLabel = new("list");
    private readonly ToolbarLabel _gridLabel = new("grid");
    private readonly ToolbarLabel _galleryLabel = new("image");
    private bool _compactResults;
    private bool _compactTileSizes;

    private (ToggleButton Button, ToolbarLabel Label, string Key)[] ResultSegments() =>
        [(_viewToggle.First, _listLabel, "tagging.page.view.list"),
         (_viewToggle.Second, _gridLabel, "tagging.page.view.grid"),
         (_viewToggle.Third, _galleryLabel, "booru.gallery.name")];

    private sealed class ResultsToolbarLayout : Panel
    {
        private readonly BooruWorkbenchView _view;
        private readonly WrapPanel _leading;
        private int _tier = -1;
        private bool _wrap;
        private double _height;

        internal ResultsToolbarLayout(BooruWorkbenchView view, WrapPanel leading)
        {
            Name = "BooruResultTools";
            (_view, _leading) = (view, leading);
            Children.AddRange([leading, view._viewBar]);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            bool visible = _view._pager.IsVisible || _view._viewBar.IsVisible;
            double width = double.IsFinite(availableSize.Width) ? availableSize.Width : 1256;
            if (!visible) return new Size(width, 0);

            _height = ToolbarHeight(this);
            var segments = _view.ResultSegments();
            double[] labelWidths = Array.ConvertAll(segments, item => Math.Clamp(item.Label.NaturalWidth(_height), 92, 130));
            double tagsWidth = _view._tagsToggle.IsVisible ? Math.Clamp(_view._tagsLabel.NaturalWidth(_height), 92, 134) : 0;
            double panelWidth = (_view._mediaToggle.IsVisible ? _height : 0) + tagsWidth;
            double leadingWidth = (_view._pager.IsVisible ? 268 : 0) + (_view._gallerySplit.IsVisible ? 204 + ToolbarGroupGap : 0);
            double trailingWidth = 0;
            foreach (double labelWidth in labelWidths) trailingWidth += labelWidth;
            if (panelWidth > 0) trailingWidth += panelWidth + WorkspaceTokens.Space(8);
            _tier = ToolbarLabelTiers.Resolve(width, _tier, [Math.Max(868, leadingWidth + trailingWidth + ToolbarGroupGap)]);
            bool compact = _tier != 0;
            _view._compactResults = compact;
            _view._compactTileSizes = width < 536;
            _view._sizeGroup.IsVisible = _view._resultView == BooruResultView.Grid && !_view._compactTileSizes;
            _view._panelSlot.IsVisible = panelWidth > 0;
            _view._tagsLabel.ShowLabel = !compact;
            _view._tagsToggle.Width = compact ? _height : Math.Max(_height, tagsWidth);
            _view._previous.Width = _view._next.Width = _height;
            _view._pager.ColumnSpacing = ToolbarGap;
            _view._position.Width = (compact ? 184 : 268) - 2 * (_height + ToolbarGap);
            _view._positionLabel.Icon.Width = _view._positionLabel.Icon.Height = _height <= 28 ? 12 : 14;
            _view._gallery.DownloadButton.Width = (compact ? 132 : 204) - _height + 1;
            _view._gallery.DownloadButton.Padding = new Thickness(WorkspaceTokens.Space(4), 0);
            _view.RenderResultPosition(_view._model.Search.View, compact);
            if (_view._gallery.CurrentPostId is { } id && _view.CurrentGalleryTarget(id) is { } target
                && _view._model.Search.ResultRow(target) is { } row)
                _view.RenderDownloadLabel(row, compact);
            for (int i = 0; i < segments.Length; i++)
            {
                segments[i].Label.ShowLabel = !compact;
                segments[i].Button.Width = compact ? _height : labelWidths[i];
            }

            _leading.Measure(new Size(width, double.PositiveInfinity));
            _view._viewBar.Measure(new Size(width, _height));
            _wrap = _leading.DesiredSize.Width > 0 && _view._viewBar.DesiredSize.Width > 0
                && (_leading.DesiredSize.Height > _height
                    || width < _leading.DesiredSize.Width + _view._viewBar.DesiredSize.Width + ToolbarGroupGap);
            double resultHeight = Math.Max(_height, _leading.DesiredSize.Height);
            return new Size(width, _wrap ? resultHeight + _height + WorkspaceTokens.Space(8) : resultHeight);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            _leading.Arrange(new Rect(0, 0, Math.Min(_leading.DesiredSize.Width, finalSize.Width), _leading.DesiredSize.Height));
            double trailing = Math.Min(_view._viewBar.DesiredSize.Width, finalSize.Width);
            _view._viewBar.Arrange(new Rect(finalSize.Width - trailing,
                _wrap ? Math.Max(_height, _leading.DesiredSize.Height) + WorkspaceTokens.Space(8) : 0, trailing, _height));
            return finalSize;
        }
    }
}
