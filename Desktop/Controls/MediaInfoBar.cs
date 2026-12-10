using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

internal sealed class MediaInfoBar : Grid
{
    private readonly GalleryDecisionRow _rating;
    private readonly Button _edit;
    private readonly TextBlock _editLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly ToggleButton _toggle = new() { Name = "ReaderMediaSidebarTagsToggle" };
    private readonly Button _empty = new() { Name = "ReaderMediaSidebarTagsEmpty" };
    private readonly Control _tagIcon = CommandBindings.IconFromKey("tag", 16);
    private readonly Control _emptyTagIcon = CommandBindings.IconFromKey("tag", 16);
    private readonly TextBlock _count = new() { Classes = { "tnum" } };
    private readonly TextBlock _zero = new() { Text = "0", Classes = { "tnum" } };
    internal ToggleButton Expand { get; } = new() { Name = "ReaderMediaSidebarExpand", Width = WorkspaceMetrics.InputHeight,
        Height = WorkspaceMetrics.InputHeight, MinWidth = 0,
        Padding = new Thickness(0), Focusable = false, IsTabStop = false, Classes = { "media-info-action" } };
    private readonly IconGlyph _expansionArrow = WorkspaceIcons.CreateChevron(WorkspaceIcons.ChevronUp);
    private readonly TagLine _chips;
    private readonly Grid _actions;
    private readonly StackPanel _editContent;
    private readonly MediaColorLabelEditor? _colorLabel;
    private int _tagCount;
    private string? _blocked;
    private bool _expanded = true;
    private bool _canEdit;
    private bool _inline;
    private bool _labelBesideStars;
    private readonly bool _keyboardActions;

    internal MediaInfoBar(GalleryDecisionRow rating, Button editTags, Action<Control> edit, Action showAllTags, bool keyboardActions = false, MediaColorLabelEditor? colorLabel = null)
    {
        Name = "ReaderMediaSidebarInfoBar";
        RowDefinitions = new RowDefinitions("Auto,Auto");
        _rating = rating;
        _edit = editTags;
        _keyboardActions = keyboardActions;
        _colorLabel = colorLabel;
        _rating.FavoriteVisible = false;
        _rating.ClearButton.IsVisible = false;
        _rating.ClearGap = 0;
        _rating.VerticalAlignment = VerticalAlignment.Center;
        _edit.Focusable = _edit.IsTabStop = keyboardActions;
        _edit.Height = WorkspaceMetrics.InputHeight;
        _edit.MinWidth = 0;
        _edit.Classes.Add("panel-action");
        _edit.Classes.Add("media-info-action");
        _editContent = Horizontal(CommandBindings.IconFromKey(CommandCatalog.Get("media.tags.edit").Icon, 16), _editLabel,
            WorkspaceIcons.CreateChevron(compact: true));
        _edit.Content = _editContent;
        _edit.Click += (_, _) => edit(_edit);
        Expand.Content = _expansionArrow;
        // The tag icon of the count badge has the colour of its number (white on the accent, not the page's text colour).
        _toggle.Content = Horizontal(CommandBindings.FollowLabel(_tagIcon, _count), _count);
        _empty.Content = Horizontal(CommandBindings.FollowLabel(_emptyTagIcon, _zero), _zero, WorkspaceIcons.CreateChevron(compact: true));
        foreach (Button button in new Button[] { _toggle, _empty })
        {
            button.Classes.Add("ghost");
            button.Focusable = button.IsTabStop = keyboardActions;
            button.Height = 24;
            button.MinHeight = 0;
            button.MinWidth = WorkspaceMetrics.RatingStarMinWidth;
            button.Padding = new Thickness(WorkspaceMetrics.Space8, 0);
            button.VerticalAlignment = VerticalAlignment.Center;
            ToolTip.SetShowOnDisabled(button, true);
        }
        _chips = new TagLine(showAllTags, (chip, tag) => TagChipCreated?.Invoke(chip, tag)) { Name = "ReaderMediaSidebarTags" };
        Expand.Focusable = Expand.IsTabStop = keyboardActions;
        foreach (Control control in new Control[] { _edit, Expand, _toggle, _empty, _chips })
            AutomationProperties.SetAutomationId(control, control.Name);
        _toggle.Click += (_, _) =>
        {
            _expanded = _toggle.IsChecked == true;
            UpdateTagState();
        };
        _empty.Click += (_, _) => edit(_empty);
        _actions = CreateActionGrid(rating, new Grid { Children = { _toggle, _empty } }, Horizontal(_edit, Expand));
        if (colorLabel != null)
        {
            _actions.RowDefinitions = new RowDefinitions("Auto,Auto");
            _actions.Children.Add(colorLabel);
        }
        Children.Add(_actions);
        SetRow(_chips, 1);
        Children.Add(_chips);

        SetTags(null, null, false);
        Localize();
    }

    internal static Grid CreateActionGrid(GalleryDecisionRow rating, Control tags, Control action)
    {
        SetColumn(tags, 2);
        SetColumn(action, 4);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,4,Auto"), Children = { rating, tags, action } };
    }

    internal void MoveDecisionsTo(Panel target)
    {
        _actions.Children.Remove(_rating);
        target.Children.Add(_rating);
        if (_colorLabel == null) return;
        _actions.Children.Remove(_colorLabel);
        target.Children.Add(_colorLabel);
    }

    internal void RestoreDecisions()
    {
        if (_rating.Parent is Panel parent) parent.Children.Remove(_rating);
        _actions.Children.Insert(0, _rating);
        if (_colorLabel == null) return;
        if (_colorLabel.Parent is Panel labelParent) labelParent.Children.Remove(_colorLabel);
        _actions.Children.Add(_colorLabel);
    }

    internal Control EditorAnchor => _edit;

    /// <summary>Called for each tag chip of the line when it is made; the owner gives it the tag's menu.</summary>
    internal Action<Button, string>? TagChipCreated { get; init; }

    /// <summary>A tag as a compact chip that owns its pointer input, so the panel's media menu yields to the tag's own menu.</summary>
    internal static Button CreateTagChip(string name, string tag)
    {
        Button chip = new()
        {
            Name = name, Height = 24, MinHeight = 0, MinWidth = 0, Padding = new Thickness(WorkspaceMetrics.Space8, 0),
            Focusable = true, IsTabStop = true,
            Classes = { WorkspaceChips.Chip, WorkspaceChips.Compact },
            Content = new TextBlock { Text = tag, Classes = { WorkspaceChips.Label }, TextWrapping = TextWrapping.NoWrap }
        };
        AutomationProperties.SetName(chip, tag);
        AutomationProperties.SetAutomationId(chip, name);
        return chip;
    }

    internal void SetTags(IReadOnlyList<string>? tags, string? blocked, bool canEdit)
    {
        _tagCount = tags?.Count ?? 0;
        Expand.Focusable = Expand.IsTabStop = _keyboardActions || _tagCount != 0;
        _blocked = blocked;
        _canEdit = canEdit;
        _edit.IsEnabled = canEdit;
        _chips.SetTags(tags);
        UpdateTagState();
    }

    internal void ShowExpansion(bool open, bool pinned)
    {
        Expand.IsChecked = pinned;
        _expansionArrow.Role = open ? WorkspaceIcons.ChevronDown : WorkspaceIcons.ChevronUp;
        UpdateExpansionLabel();
    }

    private void UpdateExpansionLabel()
    {
        string label = Texts.T(Expand.IsChecked == true ? "media.sidebar.unpin" : "media.sidebar.pin");
        ToolTip.SetTip(Expand, label);
        AutomationProperties.SetName(Expand, label);
    }

    internal void Localize()
    {
        _editLabel.Text = CommandCatalog.Label("media.tags.edit");
        AutomationProperties.SetName(_edit, _editLabel.Text);
        ToolTip.SetShowOnDisabled(_edit, true);
        _chips.RefreshLanguage();
        UpdateExpansionLabel();
        UpdateTagState();
        InvalidateMeasure();
    }

    private void UpdateTagState()
    {
        string label = Texts.T("tags.media.buttonCount", _tagCount);
        string? reason = _blocked ?? (_canEdit ? null : Texts.T("tags.filter.unavailable"));
        string editTip = CommandBindings.Tooltip("media.tags.edit", reason, keyContext: _rating.KeyContext);
        ToolTip.SetTip(_edit, editTip);
        AutomationProperties.SetHelpText(_edit, editTip);
        _count.Text = _tagCount.ToString(Texts.Culture);
        _toggle.IsVisible = _tagCount > 0 && !_inline;
        _empty.IsVisible = _tagCount == 0;
        _toggle.IsChecked = _expanded;

        _chips.IsVisible = _tagCount > 0 && (_expanded || _inline);
        foreach (Button button in new Button[] { _toggle, _empty })
        {
            button.IsEnabled = _blocked == null && (_tagCount > 0 || _canEdit);
            ToolTip.SetTip(button, button.IsEnabled ? label : reason);
            AutomationProperties.SetName(button, label);
            AutomationProperties.SetHelpText(button, button.IsEnabled ? (_tagCount == 0 ? Texts.T("tags.quick.assigned.empty") : label) : reason);
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (!double.IsFinite(availableSize.Width)) return base.MeasureOverride(availableSize);

        double inset = availableSize.Width < 260 ? WorkspaceMetrics.Space4 : WorkspaceMetrics.Space8;
        double width = Math.Max(0, availableSize.Width - 2 * inset);
        const double stars = 5 * WorkspaceMetrics.RatingStarMinWidth;
        const double gap = WorkspaceMetrics.Space4;
        const double menuSegment = WorkspaceMetrics.ChevronCompact + gap;
        bool narrow = availableSize.Width < 260;
        double iconWidth = narrow ? WorkspaceMetrics.RatingStarMinWidth : WorkspaceMetrics.InputHeight;
        Expand.Width = iconWidth;
        double countInset = narrow ? 0 : WorkspaceMetrics.Space8;
        _toggle.Padding = _empty.Padding = new Thickness(countInset, 0);
        double expandWidth = Expand.IsVisible ? Expand.Width + gap : 0;
        width = Math.Max(0, width - expandWidth);
        var digits = new FormattedText(_count.Text ?? "0", Texts.Culture, FlowDirection,
            new Typeface(_count.FontFamily, _count.FontStyle, _count.FontWeight), _count.FontSize, _count.Foreground);
        double tagButtonWidth = 16 + gap + Math.Ceiling(digits.WidthIncludingTrailingWhitespace) + 2 * countInset + 2
            + (_empty.IsVisible ? menuSegment : 0);
        var text = new FormattedText(_editLabel.Text ?? "", Texts.Culture, FlowDirection,
            new Typeface(_editLabel.FontFamily, _editLabel.FontStyle, _editLabel.FontWeight), _editLabel.FontSize, _editLabel.Foreground);
        double editWidth = Math.Ceiling(text.WidthIncludingTrailingWhitespace) + 16 + 2 * WorkspaceMetrics.Space8 + 24 + 2
            + WorkspaceMetrics.ChevronCompact;
        double countWidth = Math.Max(64, tagButtonWidth);
        double labelSpace = 0;
        if (_colorLabel is { IsVisible: true } colorLabel)
        {
            colorLabel.Measure(new Size(width, double.PositiveInfinity));
            // Beside the stars the picker is never wider than its compact limit, whatever it may take on a row of its own.
            double editorWidth = Math.Min(MediaColorLabelEditor.CompactMaxWidth, colorLabel.DesiredSize.Width - colorLabel.Margin.Left - colorLabel.Margin.Right);
            double returnRoom = _labelBesideStars ? 0 : WorkspaceMetrics.Space8;
            _labelBesideStars = width >= stars + editorWidth + tagButtonWidth + iconWidth + 3 * gap + returnRoom;
            if (_labelBesideStars) labelSpace = editorWidth + 2 * gap;
        }
        double starArea = stars + labelSpace;
        bool label = width > 288 && width >= starArea + countWidth + gap + editWidth + 8;
        _edit.Classes.Set(WorkspaceIcons.SquareClass, !label);
        _editLabel.IsVisible = label;
        _editContent.Spacing = label ? WorkspaceMetrics.Space8 : gap;
        _edit.Width = label ? editWidth : 16 + menuSegment + 2;
        // Preserve the count and its pointer target when the icon and digits no longer fit together.
        double countMinimum = _empty.IsVisible
            ? Math.Ceiling(digits.WidthIncludingTrailingWhitespace) + menuSegment + 2 * countInset + 2
            : WorkspaceMetrics.RatingStarMinWidth;
        double tagSpace = Math.Max(countMinimum, width - starArea - gap - _edit.Width);
        _toggle.MaxWidth = _empty.MaxWidth = tagSpace;
        _tagIcon.IsVisible = _emptyTagIcon.IsVisible = tagSpace >= tagButtonWidth;
        _edit.Padding = new Thickness(label ? WorkspaceMetrics.Space12 : 0, 0);
        double inlineRoom = _inline ? 200 : 200 + WorkspaceMetrics.Space8;
        _inline = labelSpace == 0 && _tagCount > 0 && width - starArea - countWidth - _edit.Width - 2 * gap >= inlineRoom;
        _toggle.IsVisible = _tagCount > 0 && !_inline;
        _chips.IsVisible = _tagCount > 0 && (_expanded || _inline);
        _actions.Margin = new Thickness(inset, WorkspaceMetrics.Space4);
        _chips.Margin = _inline ? new Thickness(inset + starArea + gap, 0, inset + _edit.Width + gap + expandWidth, 0)
            : new Thickness(inset, 0, inset, WorkspaceMetrics.Space4);
        if (_chips.IsVisible)
            _chips.SetFitWidth(Math.Max(0, availableSize.Width - _chips.Margin.Left - _chips.Margin.Right));
        PlaceCells();
        return base.MeasureOverride(availableSize);
    }

    private void PlaceCells()
    {
        int chipRow = _inline ? 0 : 1;
        if (GetRow(_chips) != chipRow) SetRow(_chips, chipRow);
        if (_colorLabel is not { IsVisible: true } label) return;
        int row = _labelBesideStars ? 0 : 1, column = _labelBesideStars ? 1 : 0;
        int span = _labelBesideStars ? 1 : _actions.ColumnDefinitions.Count;
        if (GetRow(label) != row) SetRow(label, row);
        if (GetColumn(label) != column) SetColumn(label, column);
        if (GetColumnSpan(label) != span) SetColumnSpan(label, span);
        const double gap = WorkspaceMetrics.Space4;
        label.Margin = _labelBesideStars ? new Thickness(gap, 0) : new Thickness(0, gap, 0, 0);
        // On its own row under the stars the label picker spans the row like the fields around it; beside the stars it stays compact.
        label.HorizontalAlignment = _labelBesideStars ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        label.HorizontalContentAlignment = _labelBesideStars ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        label.MaxWidth = _labelBesideStars ? MediaColorLabelEditor.CompactMaxWidth : double.PositiveInfinity;
    }

    private static StackPanel Horizontal(params Control[] items)
    {
        StackPanel panel = new() { Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space4, VerticalAlignment = VerticalAlignment.Center };
        foreach (Control item in items) panel.Children.Add(item);
        return panel;
    }

    private sealed class TagLine : StackPanel
    {
        private readonly Button _rest = new() { Name = "ReaderMediaSidebarMoreTags", Height = 24, MinHeight = 0, MinWidth = 0,
            Classes = { WorkspaceChips.Chip, WorkspaceChips.Compact, "tnum" }, Padding = new Thickness(WorkspaceMetrics.Space8, 0) };
        private readonly DeferredLayoutUpdate _layoutUpdate;
        private double _measuredWidth = double.NaN, _fittedWidth = double.NaN;

        private string[] _tags = [];
        private readonly Action<Button, string> _chipCreated;

        internal TagLine(Action showAllTags, Action<Button, string> chipCreated)
        {
            _chipCreated = chipCreated;
            _layoutUpdate = new(FitTags);
            AutomationProperties.SetAutomationId(_rest, _rest.Name);
            _rest.Focusable = _rest.IsTabStop = false;
            // The overflow counter ("+2") writes its digits in one column, like the tag count beside it: the
            // button's content is a plain string, so the tnum class alone would not reach its text.
            _rest.SetValue(TextElement.FontFeaturesProperty, FontFeatureCollection.Parse("tnum"));
            Children.Add(_rest);
            Height = 24;
            Orientation = Orientation.Horizontal;
            Spacing = WorkspaceMetrics.Space8;
            _rest.Click += (_, _) => showAllTags();
        }

        internal void SetTags(IReadOnlyList<string>? tags)
        {
            tags ??= Array.Empty<string>();
            if (_tags.SequenceEqual(tags)) return;
            _tags = tags.ToArray();
            while (Children.Count > 1) Children.RemoveAt(Children.Count - 2);
            _fittedWidth = double.NaN;
            _layoutUpdate.Request();
            InvalidateMeasure();
        }

        internal void RefreshLanguage()
        {
            ToolTip.SetTip(_rest, Texts.T("media.sidebar.showAllTags"));
            _fittedWidth = double.NaN;
            _layoutUpdate.Request();
        }

        internal void SetFitWidth(double width)
        {
            if (_measuredWidth == width) return;
            _measuredWidth = width;
            _layoutUpdate.Request();
        }

        private void FitTags()
        {
            double width = _measuredWidth;
            if (double.IsNaN(width) || _fittedWidth == width) return;
            _fittedWidth = width;
            int count = _tags.Length;
            int visible = 0;
            double used = 0;
            _rest.IsVisible = true;
            for (; visible < count; visible++)
            {
                if (visible == Children.Count - 1)
                {
                    Button made = CreateTagChip("ReaderMediaSidebarTag", _tags[visible]);
                    _chipCreated(made, _tags[visible]);
                    Children.Insert(visible, made);
                }
                Control chip = Children[visible];
                chip.IsVisible = true;
                chip.Measure(Size.Infinity);
                double next = used + (visible == 0 ? 0 : Spacing) + chip.DesiredSize.Width;
                if (next > width) break;
                used = next;
            }
            // A short final badge can fit even when a +1 button would not. Reserve the overflow
            // button only once we know there are genuinely hidden tags.
            while (visible > 0 && visible < count)
            {
                _rest.Content = "+" + (count - visible).ToString(Texts.Culture);
                _rest.Measure(Size.Infinity);
                if (used + Spacing + _rest.DesiredSize.Width <= width) break;
                visible--;
                used -= Children[visible].DesiredSize.Width + (visible == 0 ? 0 : Spacing);
            }
            for (int i = visible; i < Children.Count - 1; i++) Children[i].IsVisible = false;
            _rest.IsVisible = visible < count;
            _rest.Content = "+" + (count - visible).ToString(Texts.Culture);
            AutomationProperties.SetName(_rest, _rest.Content + " · " + Texts.T("media.sidebar.showAllTags"));
        }
    }
}
