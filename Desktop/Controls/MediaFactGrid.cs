using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

internal sealed class MediaFactGrid : Grid
{
    private readonly HashSet<int> _shortFacts = new();
    private readonly DeferredLayoutUpdate _layoutUpdate;
    private bool _pairShortFacts;
    private double _measuredWidth = double.PositiveInfinity;

    internal bool WrapValuesFully { get; init; }
    internal bool DockTable { get; init; }
    internal bool CheckShortFactWidths { get; init; }
    internal double StackBelowWidth { get; init; } = WorkspaceMetrics.MediaFactStackWidth;
    internal bool PairShortFacts
    {
        get => _pairShortFacts;
        set
        {
            if (_pairShortFacts == value) return;
            _pairShortFacts = value;
            _layoutUpdate.Request();
        }
    }

    protected override Type StyleKeyOverride => typeof(Grid);

    internal static string FormatDimensions(int width, int height) => $"{width} × {height}";

    internal MediaFactGrid(string name)
    {
        Name = name;
        _layoutUpdate = new(ApplyLayout);
        ColumnDefinitions = new ColumnDefinitions("Auto,*");
        RowDefinitions = new RowDefinitions("Auto");
        ColumnSpacing = WorkspaceMetrics.MediaPanelSectionGap;
        RowSpacing = WorkspaceMetrics.Space4;
    }

    internal void Add(string label, string? value, string? name = null, bool fileName = false, bool shortFact = false)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        AddControl(label, CreateValue(label, value, name, fileName, wrapFully: WrapValuesFully), shortFact);
    }

    internal static SelectableTextBlock CreateValue(string label, string value, string? name = null, bool fileName = false,
        string? fullValue = null, bool wrapFully = false)
    {
        SelectableTextBlock text = fileName ? new FileNameValue(value) : new SelectableTextBlock
        {
            Text = value, Classes = { "media-fact-value", "tnum" }, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2
        };
        if (wrapFully && !fileName)
        {
            text.MaxLines = 0;
            text.TextTrimming = TextTrimming.None;
        }
        text.Name = name;
        if (name != null) AutomationProperties.SetAutomationId(text, name);
        text.Background = Brushes.Transparent;
        text.TextAlignment = TextAlignment.Left;
        text.Focusable = true;
        text.IsTabStop = true;
        string copyValue = fullValue ?? value;
        AutomationProperties.SetName(text, copyValue);
        ToolTip.SetTip(text, copyValue);
        ContextMenu menu = new ContextMenuBuilder().Named(label)
            .Item("panel.copy-value", Texts.T("diagnostics.copy"),
                () => OpenActions.Start(() => MenuClipboard.CopyAsync(text, copyValue), "panel.copy-value"), icon: "copy").Build()!;
        if (menu.Items[0] is MenuItem item) item.Name = "MediaFactCopy";
        text.ContextMenu = menu;
        text.DetachedFromVisualTree += (_, _) => menu.Close();
        IPointer? controlClick = null;
        text.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (!ContextClick.IsMacControlPress(e, text)) return;
            controlClick = e.Pointer;
            e.Pointer.Capture(text);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        text.PointerCaptureLost += (_, _) => controlClick = null;
        text.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (e.Pointer != controlClick || e.InitialPressMouseButton != MouseButton.Left) return;
            controlClick = null;
            e.Pointer.Capture(null);
            e.Handled = true;
            // A context click opens after release, so the opening left click cannot also choose Copy.
            if (new Rect(text.Bounds.Size).Contains(e.GetPosition(text))) menu.Open(text);
        }, RoutingStrategies.Tunnel);
        text.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (!ContextClick.IsKey(e)) return;
            menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
            menu.Open(text);
            ContextClick.ConsumeOpeningKeyRelease(menu, e.Key);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        menu.Closed += (_, _) => menu.Placement = PlacementMode.Pointer;
        return text;
    }

    /// <summary>A fact whose value is a control of its own (a link, a value with an action); it pairs with its label like a text value.</summary>
    internal void AddControl(string label, Control value, bool shortFact = false)
    {
        if (shortFact) _shortFacts.Add(Children.Count / 2);
        TextBlock key = new() { Text = label, Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Left };
        // Give each new fact valid tracks before attachment, including before the first measure.
        int row = Children.Count / 2;
        while (RowDefinitions.Count <= row) RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        SetRow(key, row);
        SetRow(value, row);
        SetColumn(value, 1);
        Children.Add(key);
        Children.Add(value);
        if (DockTable)
        {
            key.VerticalAlignment = value.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
            if (value is TextBlock block) block.TextAlignment = TextAlignment.Right;
        }
        _layoutUpdate.Request();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (double.IsFinite(availableSize.Width) && _measuredWidth != availableSize.Width)
        {
            _measuredWidth = availableSize.Width;
            // A replacement in a settled side stage must measure its real rows
            // on the first pass, before the queued layout callback can run.
            if (DockTable) ApplyLayout();
            else _layoutUpdate.Request();
        }
        return base.MeasureOverride(availableSize);
    }

    internal void PrepareSectionMeasure(double width)
    {
        if (_measuredWidth == width) return;
        _measuredWidth = width;
        ApplyLayout();
    }

    internal void PrepareSectionMeasure(double width, bool pairShortFacts)
    {
        if (_measuredWidth == width && _pairShortFacts == pairShortFacts) return;
        _measuredWidth = width;
        _pairShortFacts = pairShortFacts;
        ApplyLayout();
    }

    internal void ClearFacts()
    {
        Children.Clear();
        _shortFacts.Clear();
        _layoutUpdate.Request();
    }

    private void ApplyLayout()
    {
        bool stacked = _measuredWidth < StackBelowWidth;
        bool paired = !stacked && PairShortFacts && _shortFacts.Count > 1
            && (!CheckShortFactWidths || ShortFactsFitPair());
        int columns = paired ? 4 : 2;
        if (ColumnDefinitions.Count != columns || (paired && !ColumnDefinitions[1].Width.IsAuto) || (!paired && !ColumnDefinitions[1].Width.IsStar))
            ColumnDefinitions = new ColumnDefinitions(paired ? "Auto,Auto,Auto,*" : "Auto,*");
        if (paired)
        {
            double labelWidth = Math.Min(WorkspaceMetrics.MediaFactLabelWidth, _measuredWidth * 0.25);
            ColumnDefinitions[0].MaxWidth = ColumnDefinitions[2].MaxWidth = labelWidth + WorkspaceMetrics.Space4;
            ArrangePairs();
            return;
        }

        ColumnDefinitions[0].MaxWidth = stacked ? WorkspaceMetrics.MediaFactLabelWidth
            : Math.Min(WorkspaceMetrics.MediaFactLabelWidth, _measuredWidth * 0.4);
        int rows = stacked ? Children.Count : Children.Count / 2;
        EnsureRows(rows);
        RowSpacing = stacked || DockTable ? 0 : WorkspaceMetrics.Space4;
        for (int i = 0; i < Children.Count; ++i)
        {
            Control child = Children[i];
            bool label = i % 2 == 0;
            SetColumn(child, stacked || label ? 0 : 1);
            SetColumnSpan(child, stacked ? 2 : 1);
            SetRow(child, stacked ? i : i / 2);
            child.Margin = new Thickness(0, stacked && i > 0 ? label ? WorkspaceMetrics.Space8 : WorkspaceMetrics.Space2 : 0, 0, 0);
        }
    }

    private bool ShortFactsFitPair()
    {
        double labelLimit = Math.Min(WorkspaceMetrics.MediaFactLabelWidth, _measuredWidth * 0.25);
        int shortRows = (_shortFacts.Count + 1) / 2;
        double leftLabel = 0, leftValue = 0, rightLabel = 0, rightValue = 0;
        int shortIndex = 0;
        foreach (int fact in _shortFacts)
        {
            Control label = Children[2 * fact], value = Children[2 * fact + 1];
            label.Measure(Size.Infinity);
            value.Measure(Size.Infinity);
            if (shortIndex++ < shortRows)
            {
                leftLabel = Math.Max(leftLabel, label.DesiredSize.Width);
                leftValue = Math.Max(leftValue, value.DesiredSize.Width);
            }
            else
            {
                rightLabel = Math.Max(rightLabel, label.DesiredSize.Width);
                rightValue = Math.Max(rightValue, value.DesiredSize.Width);
            }
        }
        double totalWidth = leftLabel + leftValue + rightLabel + rightValue + 3 * ColumnSpacing + WorkspaceMetrics.Space4;
        return leftLabel <= labelLimit && rightLabel <= labelLimit && totalWidth <= _measuredWidth;
    }

    private void ArrangePairs()
    {
        int shortRows = (_shortFacts.Count + 1) / 2;
        EnsureRows(shortRows + Children.Count / 2 - _shortFacts.Count);
        RowSpacing = WorkspaceMetrics.Space4;
        int shortIndex = 0;
        int longRow = shortRows;
        for (int fact = 0; fact < Children.Count / 2; fact++)
        {
            Control label = Children[2 * fact];
            Control value = Children[2 * fact + 1];
            bool compact = _shortFacts.Contains(fact);
            int column = compact && shortIndex >= shortRows ? 2 : 0;
            int row = compact ? shortIndex++ % shortRows : longRow++;
            SetRow(label, row);
            SetRow(value, row);
            SetColumn(label, column);
            SetColumn(value, column + 1);
            SetColumnSpan(label, 1);
            SetColumnSpan(value, compact ? 1 : 3);
            label.Margin = column == 2 ? new Thickness(WorkspaceMetrics.Space4, 0, 0, 0) : default;
            value.Margin = default;
        }
    }

    private void EnsureRows(int count)
    {
        count = Math.Max(1, count);
        if (RowDefinitions.Count == count && (!DockTable || RowDefinitions[0].MinHeight == 26)) return;
        RowDefinitions rows = new();
        for (int row = 0; row < count; row++)
            rows.Add(new RowDefinition(GridLength.Auto) { MinHeight = DockTable ? 26 : 0 });
        RowDefinitions = rows;
    }

    private sealed class FileNameValue : SelectableTextBlock
    {
        private readonly string _fullName;

        protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

        internal FileNameValue(string fullName)
        {
            _fullName = fullName;
            GotFocus += (_, _) => Text = _fullName;
            LostFocus += (_, _) => InvalidateMeasure();
            Classes.Add("media-fact-value");
            Classes.Add("tnum");
            TextWrapping = TextWrapping.NoWrap;
            TextTrimming = TextTrimming.CharacterEllipsis;
            MaxLines = 1;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            Text = IsFocused ? _fullName : FitFileName(_fullName, candidate => Fits(candidate, availableSize.Width));
            return base.MeasureOverride(availableSize);
        }

        private bool Fits(string text, double width) => double.IsPositiveInfinity(width)
            || new FormattedText(text, Texts.Culture, FlowDirection,
                new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), FontSize, Foreground).Width <= width;
    }

    internal static string FitFileName(string fullName, Func<string, bool> fits)
    {
        if (fullName.Length == 0 || fits(fullName)) return fullName;
        int[] elements = StringInfo.ParseCombiningCharacters(fullName);
        int dot = fullName.LastIndexOf('.');
        int extension = dot > 0 ? Array.BinarySearch(elements, dot) : -1;
        int suffixLength = extension >= 0 ? elements.Length - extension : 0;
        if (suffixLength > 0 && !fits("…" + fullName[dot..])) suffixLength = 0;
        string best = suffixLength > 0 ? "…" + fullName[dot..] : "…";
        int low = suffixLength + 1;
        int high = elements.Length - 1;
        while (low <= high)
        {
            int kept = (low + high) / 2;
            int suffix = Math.Max(suffixLength, kept / 2);
            int prefix = kept - suffix;
            string candidate = fullName[..elements[prefix]] + "…" + (suffix == 0 ? "" : fullName[elements[^suffix]..]);
            if (fits(candidate))
            {
                best = candidate;
                low = kept + 1;
            }
            else high = kept - 1;
        }
        return best;
    }

}
