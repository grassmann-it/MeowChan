using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Commands;

namespace MeowChan.Desktop.Controls;

/// <summary>Reader and Media header. Only the filename gives up space in the metadata line.</summary>
internal sealed class MediaCompactHeader : Grid
{
    private readonly TextBlock _title;
    private readonly MediaPositionPill _pill;
    private readonly StackPanel _actions = new()
    {
        Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space4, VerticalAlignment = VerticalAlignment.Top
    };
    private readonly Button?[] _labeled;
    private readonly string? _infoKeyContext;
    private readonly string[] _captions = ["", "", ""];
    private readonly bool?[] _visibleLabels = new bool?[3];
    private static readonly int[] LabelPriority = [2, 0, 1];
    private string _fullTitle = "", _file = "", _detail = "";
    private bool _hasPostTitle;
    private double _measuredWidth = double.NaN;
    private bool _keepLayout;
    private bool _mediaStage, _stageOverlay;
    private TextBlock? _stageSummary;
    private string? _mediaLocation;
    private InlineLinkTarget? _firstOrigin, _secondOrigin, _originPrefix;
    private string? _plainOrigin, _postLabel;
    private readonly InlineLinkRow _origin = new() { Name = "ReaderMediaSidebarOriginLinks", IsVisible = false };
    private bool _stageContentExposed = true;
    private TrimTipTextBlock? _stageStatus;
    private Button? _stageThread, _stageOnlyThread;
    private Action? _openStageThread, _showOnlyStageThread;

    private readonly Grid _metadata = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), VerticalAlignment = VerticalAlignment.Center };
    internal SavedMediaIntegrityBadge Integrity { get; } = new("MediaSidebarSavedMediaIntegrity")
        { Margin = new Thickness(WorkspaceMetrics.Space4, 0, 0, 0) };
    internal bool UsesSingleRow => GetRow(_metadata) == 0;
    internal double FileNameReserve { get; init; } = 112;
    internal TextBlock Position { get; } = new()
    {
        FontWeight = FontWeight.SemiBold, MinHeight = WorkspaceMetrics.Space16, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.NoWrap,
        Classes = { "workspace-meta", "tnum" },
        [!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Text")
    };

    internal TextBlock Meta { get; } = new()
    {
        Name = "ReaderMediaSidebarMeta", Classes = { "workspace-meta", "tnum" }, MaxLines = 1, MinHeight = WorkspaceMetrics.Space16,
        TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
    };

    /// <summary>
    /// <paramref name="leading"/> is the first header action: the reader and Media pass their favorite button (it gets a caption when
    /// there is room); another control (the Booru panel's selection check box) keeps its own size and stays icon-only.
    /// </summary>
    internal MediaCompactHeader(TextBlock title, MediaPositionPill pill, Control leading, ToggleButton info, Button? open, Button? settings,
        PanelCloseButton close, bool keyboardActions = false, string? infoKeyContext = null)
    {
        _title = title;
        // The header can be attached before its first measure, while the stage is
        // still hidden. Resolve the workspace typeface for the empty lines too,
        // so the first render doesn't scan the theme's system font fallback list.
        foreach (TextBlock line in new[] { title, Position, Meta })
            line[!TextBlock.FontFamilyProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(ReaderFonts.UiFamilyResource);
        _pill = pill;
        _labeled = [leading as ArchiveFavoriteButton, info, open];
        _infoKeyContext = infoKeyContext;
        RowDefinitions.Add(new RowDefinition(GridLength.Auto) { MinHeight = WorkspaceMetrics.InputHeight });
        RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto");
        Children.Add(title);
        Localize();
        foreach (Control? action in new Control?[] { leading, info, open, settings, close })
        {
            if (action == null) continue;
            if (action is not Button button || action == leading && leading is not ArchiveFavoriteButton)
            {
                // A control of its own (a check box in a 24 DIP slot): its size, its focus rules, centred on the action row.
                action.VerticalAlignment = VerticalAlignment.Center;
                action.Focusable = keyboardActions || action.Focusable;
                _actions.Children.Add(action);
                continue;
            }
            if (button != close)
            {
                button.Width = button.Height = WorkspaceMetrics.InputHeight;
                button.Classes.Add("media-header-action");
            }
            button.MinWidth = 0;
            button.Padding = default;
            button.Classes.Add(WorkspaceIcons.SquareClass);
            button.Focusable = button.IsTabStop = keyboardActions;
            _actions.Children.Add(button);
        }
        SetColumn(_actions, 2);
        Children.Add(_actions);
        SetRow(_metadata, 1);
        SetColumnSpan(_metadata, 3);
        SetColumn(Meta, 1);
        AutomationProperties.SetAutomationId(Position, "ReaderMediaSidebarPosition");
        _metadata.Children.Add(Position);
        _metadata.Children.Add(Meta);
        SetColumn(_origin, 1);
        AutomationProperties.SetAutomationId(_origin, _origin.Name);
        _metadata.Children.Add(_origin);
        SetColumn(Integrity, 2);
        _metadata.Children.Add(Integrity);
        Children.Add(_metadata);
    }

    internal void InsertLayoutLock(Control indicator) => _actions.Children.Insert(0, indicator);

    internal void InsertDecisionAction(Button action) => _actions.Children.Insert(1, action);

    internal void RemoveInfoAction(ToggleButton info) => _actions.Children.Remove(info);

    internal void UseMediaStageHeader(params Button[] stageActions)
    {
        _mediaStage = true;
        Height = DockStageMetrics.HeaderHeight;
        Background = Brushes.Transparent;
        RowDefinitions[0].Height = new GridLength(WorkspacePageGrid.RowHeight);
        RowDefinitions[0].MinHeight = 0;
        RowDefinitions[1].Height = new GridLength(1, GridUnitType.Star);
        _title.Classes.Add("media-post-file-title");
        _title.TextWrapping = TextWrapping.NoWrap;
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        Meta.TextTrimming = TextTrimming.CharacterEllipsis;
        _metadata.VerticalAlignment = VerticalAlignment.Top;
        Position.IsVisible = false;
        UpdateStageLocation();
        ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        ColumnDefinitions[1].Width = new GridLength(0);
        _title.MinWidth = 0;
        _title.MaxWidth = double.PositiveInfinity;
        SetColumnSpan(_metadata, 2);
        SetRowSpan(_actions, 2);
        _actions.VerticalAlignment = VerticalAlignment.Center;
        foreach (Button action in stageActions) _actions.Children.Remove(action);
        foreach (Control action in _actions.Children)
        {
            if (action is Button button) DockStageMetrics.SizeAction(button, DockStageMetrics.CompactControl);
            else if (action is Border) action.Width = DockStageMetrics.CompactControl;
        }
    }

    internal void InsertStageInfoAction(ToggleButton info)
    {
        if (_actions.Children.Contains(info)) return;
        DockStageMetrics.SizeAction(info, DockStageMetrics.CompactControl);
        info.Classes.Add("ghost");
        _actions.Children.Insert(Math.Max(0, _actions.Children.Count - 2), info);
    }

    internal void SetStageOverlay(bool overlay, TextBlock? summary)
    {
        if (_stageOverlay == overlay && ReferenceEquals(_stageSummary, summary)) return;
        _stageOverlay = overlay;
        Integrity.SetOverlayInk(overlay);
        if (_stageSummary != null) Children.Remove(_stageSummary);
        _stageSummary = summary;
        if (summary != null) Children.Add(summary);
        ColumnDefinitions = overlay ? new("*,Auto,Auto,Auto") : new("*,0,Auto");
        SetColumn(_actions, overlay ? 3 : 2);
        SetColumnSpan(_metadata, overlay ? 1 : 2);
        SetColumn(_metadata, 0);
        SetRow(_metadata, 1);
        _metadata.MaxWidth = double.PositiveInfinity;
        _metadata.Margin = default;
        Height = overlay ? double.NaN : DockStageMetrics.HeaderHeight;
        if (!overlay)
        {
            RowDefinitions[0].Height = new GridLength(WorkspacePageGrid.RowHeight);
            RowDefinitions[1].Height = new GridLength(1, GridUnitType.Star);
            SetRowSpan(_actions, 2);
            _metadata.VerticalAlignment = VerticalAlignment.Top;
            _metadata.HorizontalAlignment = HorizontalAlignment.Stretch;
            _title.MaxWidth = double.PositiveInfinity;
            UpdateStageLocation();
        }
        InvalidateMeasure();
    }

    private void MeasureStageHeader(double width)
    {
        bool wide = _stageOverlay && width >= 504;
        RowDefinitions[0].Height = new GridLength(wide ? 40 : WorkspacePageGrid.RowHeight);
        RowDefinitions[1].Height = new GridLength(wide ? 0 : DockStageMetrics.HeaderHeight - WorkspacePageGrid.RowHeight);
        ColumnDefinitions[0].Width = wide ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        ColumnDefinitions[1].Width = wide ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        SetRowSpan(_actions, 1);
        SetColumn(_metadata, wide ? 1 : 0);
        SetColumnSpan(_metadata, wide ? 1 : 2);
        SetRow(_metadata, wide ? 0 : 1);
        _metadata.VerticalAlignment = VerticalAlignment.Center;
        _metadata.HorizontalAlignment = wide ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        _metadata.MaxWidth = wide ? width / 3 : double.PositiveInfinity;
        _metadata.Margin = wide ? new Thickness(WorkspaceMetrics.Space8, 0) : default;
        SetRowSpan(_title, 1);
        _title.VerticalAlignment = VerticalAlignment.Center;
        _title.MaxWidth = wide ? width * 0.32 : double.PositiveInfinity;
        if (_stageSummary is { } summary)
        {
            SetColumn(summary, 2);
            SetColumnSpan(summary, wide ? 1 : 2);
            SetRow(summary, wide ? 0 : 1);
            summary.MaxWidth = double.IsFinite(width) ? width * 0.42 : double.PositiveInfinity;
        }
    }

    internal void SetStageCommands(Action? openThread, Action? showOnlyThread)
    {
        if (!_mediaStage) return;
        _openStageThread = openThread;
        _showOnlyStageThread = showOnlyThread;
        if (openThread != null && _stageThread == null)
        {
            _stageThread = CreateStageCommand("MediaHeaderThread", "eye", () => _openStageThread?.Invoke());
            int index = _stageOnlyThread != null ? _actions.Children.IndexOf(_stageOnlyThread) : _actions.Children.Count - 2;
            _actions.Children.Insert(Math.Max(0, index), _stageThread);
        }
        if (showOnlyThread != null && _stageOnlyThread == null)
        {
            _stageOnlyThread = CreateStageCommand("MediaHeaderOnlyThread", "grid", () => _showOnlyStageThread?.Invoke());
            _actions.Children.Insert(Math.Max(0, _actions.Children.Count - 2), _stageOnlyThread);
        }
        UpdateStageCommands();
    }

    private void UpdateStageCommands()
    {
        if (_stageThread != null) _stageThread.IsVisible = _stageContentExposed && _openStageThread != null;
        if (_stageOnlyThread != null) _stageOnlyThread.IsVisible = _stageContentExposed && _showOnlyStageThread != null;
    }

    internal void SetStageContentExposed(bool exposed)
    {
        if (!_mediaStage || _stageContentExposed == exposed) return;
        _stageContentExposed = exposed;
        UpdateStageCommands();
        UpdateStageTitle();
        UpdateStageLocation();
    }

    private void UpdateStageTitle()
    {
        // The fixed-height stage reserves this row even without a file. Avoid
        // shaping a blank line while the picture is hidden or still loading.
        _title.Text = _stageContentExposed ? _fullTitle : null;
        _title.IsVisible = !string.IsNullOrEmpty(_title.Text);
        ToolTip.SetTip(_title, _title.Text);
        AutomationProperties.SetName(_title, _title.Text);
    }

    internal bool TryRunStageCommand(bool onlyThread)
    {
        Button? button = onlyThread ? _stageOnlyThread : _stageThread;
        Action? action = onlyThread ? _showOnlyStageThread : _openStageThread;
        if (button is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } || action == null) return false;
        action();
        return true;
    }

    internal static Button CreateStageCommand(string name, string icon, Action click)
    {
        Button button = new()
        {
            Name = name, Classes = { "ghost", "media-header-action" },
            Content = new IconLabel(CommandBindings.NamedIcon(icon), new TextBlock()) { LabelGap = WorkspaceMetrics.Space4 }
        };
        DockStageMetrics.SizeAction(button, DockStageMetrics.CompactControl);
        AutomationProperties.SetAutomationId(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    internal static void PresentStageCommand(Button button, string textKey, string command, string context, bool wide)
    {
        var label = (IconLabel)button.Content!;
        string text = Texts.T(textKey);
        label.Text = text;
        label.Label.IsVisible = wide;
        label.ShowLabel = wide;
        button.Width = wide ? Math.Ceiling(label.WidthForLabel(true)) + 2 * WorkspaceMetrics.Space8 : DockStageMetrics.CompactControl;
        string? shortcut = CommandCatalog.ShortcutTooltipDisplay(command, context);
        AutomationProperties.SetName(button, text);
        ToolTip.SetTip(button, shortcut == null ? text : text + " (" + shortcut + ")");
    }

    internal void DescribeMediaLocation(string? location, InlineLinkTarget? first = null, InlineLinkTarget? second = null,
        string? plainOrigin = null, InlineLinkTarget? prefix = null, string? postLabel = null)
    {
        if (!_mediaStage) return;
        _mediaLocation = location;
        _postLabel = postLabel;
        (_firstOrigin, _secondOrigin, _plainOrigin, _originPrefix) = (first, second, plainOrigin, prefix);
        UpdateStageLocation();
    }

    private void UpdateStageLocation()
    {
        bool exposed = _stageContentExposed && _stageStatus?.IsVisible != true;
        _origin.Present(exposed ? _firstOrigin : null, exposed ? _secondOrigin : null, exposed ? _plainOrigin : null,
            exposed ? _originPrefix : null, exposed ? _postLabel : null);
        Meta.Text = exposed && !_origin.IsVisible ? _mediaLocation : null;
        Meta.IsVisible = !string.IsNullOrEmpty(Meta.Text);
        ToolTip.SetTip(Meta, Meta.Text);
        AutomationProperties.SetName(Meta, Meta.Text);
        bool hasSecondLine = _stageStatus?.IsVisible == true || Meta.IsVisible || _origin.IsVisible;
        SetRowSpan(_title, hasSecondLine ? 1 : 2);
        _title.VerticalAlignment = hasSecondLine ? VerticalAlignment.Bottom : VerticalAlignment.Center;
    }

    internal void ShowStageStatus(string text)
    {
        if (_stageStatus == null)
        {
            if (text.Length == 0) return;
            _stageStatus = new TrimTipTextBlock
                { Name = "ReaderMediaSidebarLoadingStatus", Classes = { "workspace-loading-status" } };
            AutomationProperties.SetLiveSetting(_stageStatus, AutomationLiveSetting.Polite);
            SetColumn(_stageStatus, 1);
            _metadata.Children.Add(_stageStatus);
        }
        _stageStatus.Text = text;
        _stageStatus.IsVisible = text.Length > 0;
        UpdateStageLocation();
    }

    internal void TakeDecisionActions(ArchiveFavoriteButton favorite, Button open)
    {
        _actions.Children.Remove(favorite);
        _actions.Children.Remove(open);
    }

    internal void RestoreDecisionActions(ArchiveFavoriteButton favorite, ToggleButton info, Button? open)
    {
        favorite.Focusable = favorite.IsTabStop = info.IsTabStop;
        _actions.Children.Insert(0, favorite);
        if (open != null) _actions.Children.Insert(2, open);
        Localize();
    }

    internal bool ShowsFileFacts { get; set; } = true;

    internal void KeepLayout() => _keepLayout = double.IsFinite(_measuredWidth);

    internal void ReleaseLayout() => _keepLayout = false;

    internal void Localize()
    {
        ReleaseLayout();
        Array.Clear(_visibleLabels);
        _captions[0] = Texts.T("gallery.decision.favorite");
        _captions[1] = Texts.T("gallery.toolbar.label.info");
        _captions[2] = Texts.T("workview.overview.page.gallery");
        InvalidateMeasure();
    }

    // The live close button stays at this same position when both bars disappear.
    internal void ReserveCloseSpace(PanelCloseButton close)
    {
        _actions.Children.Remove(close);
        _actions.Children.Add(new Border { Width = PanelCloseButton.Size });
    }

    internal void RestoreClose(PanelCloseButton close)
    {
        _actions.Children.RemoveAt(_actions.Children.Count - 1);
        _actions.Children.Add(close);
    }

    internal void Describe(string file, string detail, bool hasPostTitle)
    {
        _fullTitle = _title.Text ?? "";
        _hasPostTitle = hasPostTitle;
        if (_mediaStage) UpdateStageTitle();
        else AutomationProperties.SetName(_title, _fullTitle);
        _file = file;
        _detail = detail;

        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_mediaStage)
        {
            bool wide = !_stageOverlay && availableSize.Width >= DockStageMetrics.HeaderLabelWidth;
            if (_stageOverlay) MeasureStageHeader(availableSize.Width);
            if (_stageThread is { IsVisible: true } thread)
                PresentStageCommand(thread, "media.stage.thread", "gallery.show-in-thread", "media", wide);
            if (_stageOnlyThread is { IsVisible: true } onlyThread)
                PresentStageCommand(onlyThread, "media.stage.onlyThread", "thread.show-in-media", "reader", wide);
            return base.MeasureOverride(availableSize);
        }
        double width = availableSize.Width;
        if (!double.IsFinite(width)) return base.MeasureOverride(availableSize);
        bool hadWidth = double.IsFinite(_measuredWidth);
        _keepLayout &= width == _measuredWidth;
        _measuredWidth = width;
        // A 240 DIP side dock has less room after its card and header insets.
        _actions.Spacing = width < 224 ? WorkspaceMetrics.Space2 : WorkspaceMetrics.Space4;
        int actionCount = 0;
        double actionsWidth = 0;
        foreach (Control action in _actions.Children)
        {
            if (!action.IsVisible) continue;
            bool labelCanExpand = action is Button button && Array.IndexOf(_labeled, button) >= 0;
            actionsWidth += action is PanelCloseButton or Border ? PanelCloseButton.Size
                : !labelCanExpand && double.IsFinite(action.Width) ? action.Width : WorkspaceMetrics.InputHeight;
            if (actionCount++ > 0) actionsWidth += _actions.Spacing;
        }
        string prefix = _pill.Bare ?? "";
        string Line(string file) => ReaderMediaSidebarRules.HeaderText("", file, _detail);
        Position.Text = prefix;
        Position.IsVisible = prefix.Length > 0;
        string? positionLong = prefix.Length > 0 ? ToolTip.GetTip(_pill) as string : null;
        ToolTip.SetTip(Position, positionLong);
        AutomationProperties.SetName(Position, positionLong ?? prefix);
        double prefixWidth = MeasureText(Position, prefix);
        string separator = prefix.Length > 0 && (_file.Length > 0 || _detail.Length > 0) ? " · " : "";
        double titleWidth = MeasureText(_title, _fullTitle);
        // Reserve enough of the actual name to recognize it before spending space on action labels.
        double fileMinimum = !ShowsFileFacts ? prefixWidth : prefixWidth + MeasureText(Meta, separator + Line("")) + Math.Min(FileNameReserve, MeasureText(Meta, _file));
        if (ShowsFileFacts && _file.Length > 0 && _detail.Length > 0) fileMinimum += MeasureText(Meta, " · ");
        double free = width - actionsWidth - titleWidth - fileMinimum - WorkspaceMetrics.Space24;
        double returnRoom = hadWidth && !UsesSingleRow ? WorkspaceMetrics.Space8 : 0;
        bool single = _keepLayout ? UsesSingleRow : free >= returnRoom;
        // Add labels in reverse order of removal: gallery, favorite, then info.
        bool fits = single;
        foreach (int i in LabelPriority)
        {
            if (_labeled[i] is not { IsVisible: true } button || button.Parent != _actions) continue;
            double extra = Math.Ceiling(MeasureCaption(button, _captions[i])) + WorkspaceMetrics.Space8;
            double labelReturnRoom = _visibleLabels[i] == false ? WorkspaceMetrics.Space8 : 0;
            fits = _keepLayout ? _visibleLabels[i] == true : fits && free >= extra + labelReturnRoom;
            if (_visibleLabels[i] != fits)
            {
                _visibleLabels[i] = fits;
                if (button is ArchiveFavoriteButton star) star.SetCaption(fits ? _captions[i] : null);
                else
                {
                    string command = i == 1 ? "media.sidebar.info" : "gallery.open";
                    if (fits && i == 1) CommandBindings.ApplyLabeled(button, command, _captions[i],
                        _ => CommandBindings.Tooltip(command, keyContext: _infoKeyContext));
                    else if (fits) CommandBindings.ApplyLabeled(button, command, _captions[i]);
                    else CommandBindings.Apply(button, command, iconOnly: true, keyContext: i == 1 ? _infoKeyContext : null);
                }
            }
            button.Width = WorkspaceMetrics.InputHeight + (fits ? extra : 0);
            button.Classes.Set(WorkspaceIcons.SquareClass, !fits);
            button.Padding = new Thickness(fits ? WorkspaceMetrics.Space8 : 0, 0);
            if (fits)
            {
                free -= extra;
                actionsWidth += extra;
            }
        }
        _title.MinWidth = 0;
        _title.MaxWidth = Math.Max(0, width - actionsWidth - (single ? WorkspaceMetrics.Space24 + fileMinimum : WorkspaceMetrics.Space4));
        // At 280 DIP keep the identifying digits when the translated post prefix no longer fits.
        int start = _fullTitle.Length;
        while (start > 0 && char.IsDigit(_fullTitle[start - 1])) start--;
        _title.Text = _hasPostTitle && titleWidth > _title.MaxWidth && start > 0 && start < _fullTitle.Length &&
            char.IsWhiteSpace(_fullTitle[start - 1]) &&
            MeasureText(_title, _fullTitle[start..]) <= _title.MaxWidth ? _fullTitle[start..] : _fullTitle;
        if (UsesSingleRow != single) PlaceMetadata(single);
        double fileRoom = (single ? width - Math.Min(titleWidth, _title.MaxWidth) - actionsWidth - WorkspaceMetrics.Space24 : width)
            - (Integrity.IsVisible ? WorkspaceMetrics.Space16 : 0);
        string full = ReaderMediaSidebarRules.HeaderText(prefix, _file, _detail);
        string file = MediaFactGrid.FitFileName(_file, candidate => prefixWidth + MeasureText(Meta, separator + Line(candidate)) <= fileRoom);
        Meta.IsVisible = ShowsFileFacts;
        Meta.Text = ShowsFileFacts ? separator + Line(file) : string.Empty;
        ToolTip.SetTip(Meta, ShowsFileFacts ? full : null);
        AutomationProperties.SetName(Meta, full);
        return base.MeasureOverride(availableSize);
    }

    private void PlaceMetadata(bool singleRow)
    {
        SetRow(_metadata, singleRow ? 0 : 1);
        SetColumn(_metadata, singleRow ? 1 : 0);
        SetColumnSpan(_metadata, singleRow ? 1 : 3);
        _metadata.Margin = singleRow ? new Thickness(WorkspaceMetrics.Space16, 0, WorkspaceMetrics.Space8, 0) : default;
    }

    private static double MeasureText(TextBlock block, string? text) => new FormattedText(text ?? "", Texts.Culture,
        block.FlowDirection, new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch),
        block.FontSize, block.Foreground).Width;

    private static double MeasureCaption(Button button, string text) => new FormattedText(text, Texts.Culture,
        button.FlowDirection, new Typeface(button.FontFamily, button.FontStyle, button.FontWeight, button.FontStretch),
        button.FontSize, button.Foreground).Width;
}
