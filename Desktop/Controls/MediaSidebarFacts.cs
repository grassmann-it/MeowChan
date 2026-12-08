using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

/// <summary>The six sidebar facts keep stable positions as the selected medium changes.</summary>
internal sealed class MediaSidebarFacts : Grid
{
    private sealed class Field : Grid
    {
        internal TextBlock Label { get; } = new() { Classes = { "workspace-meta" }, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly SelectableTextBlock _value = new() { Classes = { "media-fact-value", "tnum" }, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis, Background = Brushes.Transparent, Focusable = true, IsTabStop = true };
        private readonly MenuItem _copy = new() { Name = "MediaFactCopy", Icon = CommandBindings.IconFromKey(CommandCatalog.Get("diagnostics.copy").Icon, deferMask: true) };

        internal Field(string id)
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*");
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
    private double _measuredWidth, _appliedWidth = double.NaN;
    private bool _factsChanged;
    private int _columns;
    internal event Action? LayoutModeChanged;

    internal MediaSidebarFacts()
    {
        Name = "ReaderMediaSidebarFacts";
        _layoutUpdate = new(ApplyLayout);
        ColumnDefinitions = new("Auto,Auto,*");
        RowDefinitions = new("Auto,Auto");
        ColumnSpacing = WorkspaceMetrics.Space12;
        RowSpacing = WorkspaceMetrics.Space4;
        foreach (Field field in _fields) Children.Add(field);
        for (int row = 0; row < _separators.Length; ++row)
        {
            var dot = _separators[row];
            dot.Text = "·";
            dot.Classes.Add("workspace-meta");
            AutomationProperties.SetAccessibilityView(dot, AccessibilityView.Raw);
            SetRow(dot, row);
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
        UpdateVisibleFields();
        _factsChanged = true;
        _layoutUpdate.Request();
    }

    internal bool ShowsFileAndSize => _columns > 1;

    internal void AddHiddenFields(MediaFactGrid target, bool compactVisible, bool splitSize)
    {
        for (int i = 0; i < _fields.Length; i++)
        {
            Field field = _fields[i];
            if ((compactVisible && field.IsVisible) || (i == 4 && splitSize)) continue;
            target.Add(field.Label.Text ?? "", field.Value, fileName: i == 3);
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_measuredWidth != availableSize.Width)
        {
            _measuredWidth = availableSize.Width;
            _layoutUpdate.Request();
        }
        return base.MeasureOverride(availableSize);
    }

    private void ApplyLayout()
    {
        double width = _measuredWidth;
        if (_appliedWidth == width && !_factsChanged) return;
        _appliedWidth = width;
        _factsChanged = false;
        int columns = width >= 560 ? 3 : width >= 384 ? 2 : 1;
        bool modeChanged = _columns != columns;
        if (modeChanged)
        {
            _columns = columns;
            ColumnDefinitions = columns switch { 3 => new("*,*,*"), 2 => new("*,*"), _ => new("Auto,Auto,*") };
            RowDefinitions = columns == 2 ? new("Auto,Auto,Auto") : new("Auto,Auto");
            ColumnSpacing = columns == 1 ? WorkspaceMetrics.Space4 : WorkspaceMetrics.Space12;
            for (int i = 0; i < _fields.Length; ++i)
            {
                var field = _fields[i];
                bool narrow = columns == 1;
                field.Label.IsVisible = !narrow;
                field.ColumnSpacing = narrow ? 0 : WorkspaceMetrics.Space4;
                if (narrow) field.ColumnDefinitions[0].Width = new GridLength(0);
                SetRow(field, narrow ? i < 2 ? 0 : 1 : i / columns);
            }
            UpdateVisibleFields();
        }

        if (columns == 1)
        {
            // Give location and date their natural width while leaving room for the author and dimensions.
            double trailing = 0, separator = 0;
            for (int row = 0; row < _separators.Length; row++)
            {
                if (!_separators[row].IsVisible) continue;
                Field right = _fields[row == 0 ? 1 : 5];
                right.Measure(Size.Infinity);
                _separators[row].Measure(Size.Infinity);
                trailing = Math.Max(trailing, right.DesiredSize.Width);
                separator = Math.Max(separator, _separators[row].DesiredSize.Width);
            }
            double valuesWidth = Math.Max(0, width - 2 * ColumnSpacing - separator);
            ColumnDefinitions[0].MaxWidth = valuesWidth - Math.Min(trailing, valuesWidth / 2);
        }
        else
        {
            double columnWidth = Math.Max(0, (width - (columns - 1) * ColumnSpacing) / columns);
            for (int column = 0; column < columns; ++column)
            {
                double labelWidth = 0;
                for (int i = column; i < _fields.Length; i += columns)
                {
                    if (!_fields[i].IsVisible) continue;
                    _fields[i].Label.Measure(Size.Infinity);
                    labelWidth = Math.Max(labelWidth, _fields[i].Label.DesiredSize.Width);
                }
                for (int i = column; i < _fields.Length; i += columns)
                    _fields[i].ColumnDefinitions[0].Width = new GridLength(Math.Min(columnWidth * 0.4, labelWidth));
            }
        }
        if (modeChanged) LayoutModeChanged?.Invoke();
    }

    private void UpdateVisibleFields()
    {
        if (_columns == 0) return;
        bool narrow = _columns == 1;
        for (int i = 0; i < _fields.Length; i++)
        {
            Field field = _fields[i];
            field.IsVisible = (!narrow || i is 0 or 1 or 2 or 5) && !string.IsNullOrWhiteSpace(field.Value);
            if (!narrow)
            {
                SetColumn(field, i % _columns);
                SetColumnSpan(field, 1);
            }
        }
        SetPair(0, 0, 1);
        SetPair(1, 2, 5);

        void SetPair(int row, int leftIndex, int rightIndex)
        {
            Field left = _fields[leftIndex], right = _fields[rightIndex];
            bool paired = narrow && left.IsVisible && right.IsVisible;
            _separators[row].IsVisible = paired;
            if (!narrow) return;
            SetColumn(left, 0);
            SetColumnSpan(left, paired ? 1 : 3);
            SetColumn(right, paired ? 2 : 0);
            SetColumnSpan(right, paired ? 1 : 3);
        }
    }
}
