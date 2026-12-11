using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

/// <summary>Shows available facts in a responsive grid beneath the media.</summary>
internal sealed class MediaSidebarFacts : Grid
{
    private const double MinimumValueWidth = 48;

    private sealed class Field : Grid
    {
        internal TextBlock Label { get; } = new() { Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None };
        private readonly SelectableTextBlock _value = new() { Classes = { "media-fact-value", "tnum" }, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis, Background = Brushes.Transparent, Focusable = true, IsTabStop = true };
        private readonly MenuItem _copy = new() { Name = "MediaFactCopy", Icon = CommandBindings.IconFromKey(CommandCatalog.Get("diagnostics.copy").Icon, deferMask: true) };

        internal Field(string id)
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*");
            RowDefinitions = new RowDefinitions("Auto,Auto");
            ColumnSpacing = WorkspaceMetrics.Space4;
            Children.Add(Label);
            SetColumn(_value, 1);
            AutomationProperties.SetAutomationId(_value, "ReaderMediaSidebarFact" + id);
            Children.Add(_value);
            _value.ContextMenu = new ContextMenu { Items = { _copy } };
            _copy.Click += (_, _) => OpenActions.Start(() => MenuClipboard.CopyAsync(_value, _value.Text ?? ""), "diagnostics.copy");
            _value.DetachedFromVisualTree += (_, _) => _value.ContextMenu?.Close();
            IPointer? controlClick = null;
            _value.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
            {
                if (!ContextClick.IsMacControlPress(e, _value)) return;
                controlClick = e.Pointer;
                e.Pointer.Capture(_value);
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
            _value.PointerCaptureLost += (_, _) => controlClick = null;
            _value.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
            {
                if (e.Pointer != controlClick || e.InitialPressMouseButton != MouseButton.Left) return;
                controlClick = null;
                e.Pointer.Capture(null);
                e.Handled = true;
                if (new Rect(_value.Bounds.Size).Contains(e.GetPosition(_value))) _value.ContextMenu?.Open(_value);
            }, RoutingStrategies.Tunnel);
            _value.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if (!ContextClick.IsKey(e)) return;
                _value.ContextMenu!.Placement = PlacementMode.BottomEdgeAlignedLeft;
                _value.ContextMenu.Open(_value);
                ContextClick.ConsumeOpeningKeyRelease(_value.ContextMenu, e.Key);
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
            _value.ContextMenu.Closed += (_, _) => _value.ContextMenu.Placement = PlacementMode.Pointer;
        }

        internal string? Value { get; private set; }
        internal bool HasValue => !string.IsNullOrWhiteSpace(Value);
        internal double ValueWidth => MeasureTextWidth(_value);

        internal void PlaceLabel(double width, bool compact, bool stacked)
        {
            Label.IsVisible = !compact;
            ColumnSpacing = compact || stacked ? 0 : WorkspaceMetrics.Space4;
            ColumnDefinitions[0].Width = new GridLength(stacked ? 0 : width);
            SetColumnSpan(Label, stacked ? 2 : 1);
            SetRow(_value, stacked ? 1 : 0);
            SetColumn(_value, stacked ? 0 : 1);
            SetColumnSpan(_value, stacked ? 2 : 1);
        }

        internal void Show(string label, string? value, string? description = null)
        {
            Value = value;
            Label.Text = label;
            _value.Text = value;
            _copy.Header = Texts.T("diagnostics.copy");
            _copy.IsEnabled = !string.IsNullOrWhiteSpace(value);
            string full = description ?? label + " · " + _value.Text;
            AutomationProperties.SetName(_value, full);
            ToolTip.SetTip(_value, full);
        }
    }

    private readonly Field[] _fields = [new("Location"), new("Author"), new("Posted"), new("File"), new("Size"), new("Dimensions")];
    private readonly TextBlock[] _separators = [new(), new()];
    private readonly DeferredLayoutUpdate _layoutUpdate;
    private double _measuredWidth;
    private int _labeledColumns;
    internal event Action? LayoutModeChanged;

    internal MediaSidebarFacts()
    {
        Name = "ReaderMediaSidebarFacts";
        _layoutUpdate = new(ApplyLayout);
        ColumnDefinitions = new("Auto,Auto,*");
        RowDefinitions = new("Auto");
        ColumnSpacing = WorkspaceMetrics.Space4;
        RowSpacing = WorkspaceMetrics.Space4;
        foreach (Field field in _fields)
        {
            field.IsVisible = false;
            field.Label.PropertyChanged += (_, e) =>
            {
                if (IconLabel.IsTextMetricProperty(e.Property)) _layoutUpdate.Request();
            };
            Children.Add(field);
        }
        foreach (TextBlock dot in _separators)
        {
            dot.Text = "·";
            dot.IsVisible = false;
            dot.Classes.Add("workspace-meta");
            AutomationProperties.SetAccessibilityView(dot, AccessibilityView.Raw);
            SetColumn(dot, 1);
            Children.Add(dot);
        }
    }

    internal void Show(string location, string? author, string? posted, string file, string? size, string? dimensions, string? sizeDescription)
    {
        _fields[0].Show(Texts.T("media.fact.location"), location);
        _fields[1].Show(Texts.T("media.fact.author"), author);
        _fields[2].Show(Texts.T("media.fact.posted"), posted);
        _fields[3].Show(Texts.T("media.fact.file"), file);
        _fields[4].Show(Texts.T("archive.size"), size, sizeDescription);
        _fields[5].Show(Texts.T("media.fact.dimensions"), dimensions);
        _layoutUpdate.Request();
    }

    internal bool ShowsFileAndSize => _labeledColumns > 0;

    internal void AddHiddenFields(MediaFactGrid target, bool compactVisible, bool splitSize,
        Func<string, Control>? locationLink = null, Action? afterLocation = null, string? dimensions = null)
    {
        for (int i = 0; i < _fields.Length; i++)
        {
            Field field = _fields[i];
            if ((compactVisible && (ShowsFileAndSize || i is 0 or 1 or 2 or 5)) || (i == 4 && splitSize)) continue;
            string label = field.Label.Text ?? "";
            if (i == 0 && locationLink != null && field.HasValue)
                target.AddControl(label, locationLink(field.Value!));
            else
                target.Add(label, i == 5 ? dimensions ?? field.Value : field.Value, fileName: i == 3);
            if (i == 0) afterLocation?.Invoke();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (double.IsFinite(availableSize.Width) && _measuredWidth != availableSize.Width)
        {
            _measuredWidth = availableSize.Width;
            _layoutUpdate.Request();
        }
        return base.MeasureOverride(availableSize);
    }

    private void ApplyLayout()
    {
        double width = _measuredWidth;
        bool showedFileAndSize = ShowsFileAndSize;
        if (width < 384)
        {
            if (_labeledColumns != 0) ColumnDefinitions = new("Auto,Auto,*");
            _labeledColumns = 0;
            ApplyCompactLayout(width);
        }
        else
        {
            ApplyLabeledLayout(width);
        }
        if (showedFileAndSize != ShowsFileAndSize) LayoutModeChanged?.Invoke();
    }

    private void ApplyLabeledLayout(double width)
    {
        ColumnSpacing = WorkspaceMetrics.Space12;
        Field[] shown = Array.FindAll(_fields, field => field.HasValue);
        Span<double> widths = stackalloc double[shown.Length];
        double longestLabel = 0;
        for (int i = 0; i < shown.Length; i++)
        {
            widths[i] = MeasureTextWidth(shown[i].Label);
            longestLabel = Math.Max(longestLabel, widths[i]);
        }

        // Keep equal fact columns and reserve space for a value beside the widest label.
        double minimumColumnWidth = longestLabel + WorkspaceMetrics.Space4 + MinimumValueWidth;
        int columns = Math.Clamp(shown.Length, 1, width >= 560 ? 3 : 2);
        while (columns > 1 && width < columns * minimumColumnWidth + (columns - 1) * ColumnSpacing)
            columns--;
        bool stackLabel = width < minimumColumnWidth;

        Span<double> labelWidths = stackalloc double[3];
        labelWidths.Clear();
        for (int i = 0; i < shown.Length; i++)
            labelWidths[i % columns] = Math.Max(labelWidths[i % columns], widths[i]);

        if (_labeledColumns != columns)
            ColumnDefinitions = columns switch { 3 => new("*,*,*"), 2 => new("*,*"), _ => new("*") };
        _labeledColumns = columns;
        EnsureRows((shown.Length + columns - 1) / columns);
        foreach (TextBlock dot in _separators)
        {
            dot.IsVisible = false;
            SetCell(dot, 0, 0);
        }
        foreach (Field field in _fields)
        {
            field.IsVisible = field.HasValue;
            if (!field.IsVisible) SetCell(field, 0, 0);
        }
        for (int i = 0; i < shown.Length; i++)
        {
            int column = i % columns;
            Field field = shown[i];
            field.PlaceLabel(labelWidths[column], compact: false, stacked: stackLabel);
            SetCell(field, i / columns, column);
        }
    }

    private void ApplyCompactLayout(double width)
    {
        ColumnSpacing = WorkspaceMetrics.Space4;
        _fields[3].IsVisible = _fields[4].IsVisible = false;
        SetCell(_fields[3], 0, 0);
        SetCell(_fields[4], 0, 0);
        int rows = 0;
        double trailing = 0, separator = 0;
        PlacePair(_fields[0], _fields[1], _separators[0]);
        PlacePair(_fields[2], _fields[5], _separators[1]);
        EnsureRows(rows);

        // Give location and date their natural width while leaving room for the author and dimensions.
        double valuesWidth = Math.Max(0, width - 2 * ColumnSpacing - separator);
        ColumnDefinitions[0].MaxWidth = valuesWidth - Math.Min(trailing, valuesWidth / 2);

        void PlacePair(Field left, Field right, TextBlock dot)
        {
            left.IsVisible = left.HasValue;
            right.IsVisible = right.HasValue;
            bool paired = left.HasValue && right.HasValue;
            dot.IsVisible = paired;
            SetCell(dot, paired ? rows : 0, 1);
            left.PlaceLabel(0, compact: true, stacked: false);
            right.PlaceLabel(0, compact: true, stacked: false);
            SetCell(left, left.HasValue ? rows : 0, 0, paired ? 1 : 3);
            SetCell(right, right.HasValue ? rows : 0, paired ? 2 : 0, paired ? 1 : 3);
            if (left.HasValue || right.HasValue) rows++;
            if (!paired) return;
            trailing = Math.Max(trailing, right.ValueWidth);
            separator = Math.Max(separator, MeasureTextWidth(dot));
        }
    }

    private void EnsureRows(int count)
    {
        count = Math.Max(1, count);
        if (RowDefinitions.Count == count) return;
        RowDefinitions rows = new();
        for (int i = 0; i < count; i++) rows.Add(new RowDefinition(GridLength.Auto));
        RowDefinitions = rows;
    }

    private static void SetCell(Control control, int row, int column, int span = 1)
    {
        if (GetRow(control) != row) SetRow(control, row);
        if (GetColumn(control) != column) SetColumn(control, column);
        if (GetColumnSpan(control) != span) SetColumnSpan(control, span);
    }

    internal static double MeasureTextWidth(TextBlock block)
    {
        Typeface face = new(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch);
        using TextLayout layout = new(block.Text ?? "", face, block.FontSize, textWrapping: TextWrapping.NoWrap,
            flowDirection: block.FlowDirection, letterSpacing: block.LetterSpacing, fontFeatures: block.FontFeatures);
        return Math.Ceiling(layout.WidthIncludingTrailingWhitespace);
    }
}
