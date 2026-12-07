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
        internal ToolbarLabel(string icon, bool iconAfterLabel = false)
            : base(CommandBindings.IconFromKey(icon, deferMask: true), new TextBlock())
        {
            TextFirst = iconAfterLabel;
            this[!LabelGapProperty] = new DynamicResourceExtension("Workspace.Layout.Space.IconText");
            AutomationProperties.SetAccessibilityView(Label, AccessibilityView.Raw);
        }

        internal void SetIcon(string icon) => Icon = CommandBindings.IconFromKey(icon, deferMask: true);

        internal double NaturalWidth(double square) =>
            Math.Max(square, MeasureLabelWidth() + SlotWidth + WorkspaceTokens.Space(16));
    }

    private sealed class SearchHeaderLayout : Panel
    {
        private readonly BooruWorkbenchView _view;
        private readonly TextBlock _sourceMeasure = new();
        private int _actionTier = -1;
        private int _searchTier = -1;
        private double _height;
        private double _tabBudget;

        internal SearchHeaderLayout(BooruWorkbenchView view)
        {
            Name = "BooruPageToolbar";
            _view = view;
            Children.AddRange([view._title, view._tabRow, view._pageActions, view._searchHead]);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double width = double.IsFinite(availableSize.Width) ? availableSize.Width : 1256;
            _height = ToolbarHeight(this);
            _view._newTabButton.Width = _height;
            _view._contentRules.Width = _view._more.Width = _view._searchHelp.Width = _height;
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
                _view._searchHead.Measure(new Size(width, _height));
            }
            _view._title.Measure(new Size(width, 0));
            return new Size(width, search ? 2 * _height + WorkspaceTokens.Space(8) : _height);
        }

        private void MeasureSearch(double width)
        {
            _searchTier = ToolbarLabelTiers.Resolve(width, _searchTier, [1476, 832, 460]);
            bool compact = _searchTier >= 2;
            bool showMode = _searchTier < 3;
            double source = !_view._sourcePicker.IsVisible ? 0
                : _searchTier == 0 ? Math.Clamp(NaturalSourceWidth(), 168, width / 3)
                : compact ? 96 : 144;
            double mode = showMode ? (compact ? 112 : 136) : 0;
            double submit = compact ? _height : Math.Clamp(
                Math.Max(_view._submitLabel.NaturalWidth(_height), _view._cancelLabel.NaturalWidth(_height)), 80, 120);
            double filter = compact ? _height : Math.Clamp(_view._filterLabel.NaturalWidth(_height), 96, 116);
            double gaps = ToolbarGap * (2 + (source > 0 ? 1 : 0) + (showMode ? 1 : 0));
            double spaceForSource = Math.Max(0, width - mode - submit - filter - gaps - MinimumQueryWidth);
            if (source > 0) source = Math.Min(source, Math.Max(_height, spaceForSource));

            if (_view._mode.IsVisible != showMode) _view._searchOverflow.Flyout?.Hide();
            if (!showMode)
            {
                _view._mode.IsDropDownOpen = false;
                if (_view._mode.IsKeyboardFocusWithin) _view.QueueSearchInputFocus(_view.SearchTabs.ActiveId);
            }
            _view._mode.IsVisible = showMode;
            _view._submitLabel.ShowLabel = _view._cancelLabel.ShowLabel = _view._filterLabel.ShowLabel = !compact;

            double[] slots = [source, mode, 0, submit, filter];
            ColumnDefinitions columns = _view._searchHead.ColumnDefinitions;
            for (int i = 0; i < slots.Length; i++)
            {
                columns[2 * i].Width = i == 2 ? new GridLength(1, GridUnitType.Star) : new GridLength(slots[i]);
                if (i < slots.Length - 1) columns[2 * i + 1].Width = new GridLength(i == 2 || slots[i] > 0 ? ToolbarGap : 0);
            }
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
                _view._searchHead.Arrange(new Rect(0, _height + WorkspaceTokens.Space(8), finalSize.Width, _height));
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
            _view._tagsLabel.ShowLabel = !compact;
            _view._tagsToggle.Width = compact ? _height : Math.Max(_height, tagsWidth);
            _view._previous.Width = _view._next.Width = _height;
            _view._pager.ColumnSpacing = ToolbarGap;
            _view._position.Width = (compact ? 184 : 268) - 2 * (_height + ToolbarGap);
            ((IconGlyph)_view._positionLabel.Icon).SlotSize =
                _height <= 28 ? WorkspaceMetrics.ChevronCompact : WorkspaceMetrics.ChevronNormal;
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
