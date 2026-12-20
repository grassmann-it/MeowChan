using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Markup.Xaml.MarkupExtensions;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;

namespace MeowChan.Desktop.Controls;

internal static class BottomDockDisclosure
{
    internal static void Show(DisclosureButton header, Border rule, ScrollViewer body, bool expanded)
    {
        bool changed = body.IsVisible != expanded;
        header.IsChecked = expanded;
        header.Classes.Set("popup-open", expanded);
        rule.IsVisible = body.IsVisible = expanded;
        if (!changed) return;
        if (expanded) CompositionMotion.RevealDock(body, DockEdge.Bottom);
        else CompositionMotion.ResetDock(body);
    }
}

internal sealed class MediaTagDock : Panel
{
    internal const string FillKey = "media.tagDock.fill";
    internal static LayoutMenuRow FillRow(bool enabled) =>
        new(LayoutMenuRowKind.Toggle, FillKey, Texts.T(FillKey)) { Checked = enabled, IconKey = "chevrons-down" };

    private readonly StackPanel _head = new() { Spacing = WorkspaceMetrics.Space4 };
    private readonly TextBlock _keys = new() { Classes = { "workspace-meta" }, [!TextBlock.FontSizeProperty] = new DynamicResourceExtension(WorkspaceTokens.TextCaption), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _caption = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly WrapPanel _summary = new()
    {
        ItemSpacing = WorkspaceMetrics.Space4, LineSpacing = WorkspaceMetrics.Space4, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Border _rule = new() { Classes = { "thread-dock-rule" }, Height = 1, IsVisible = false, IsHitTestVisible = false };
    private readonly ScrollViewer _editor, _summaryViewport;
    private readonly Border _top = new() { Height = 1, IsHitTestVisible = false };
    private readonly bool _headerAboveEditor;
    private int _previewRows;
    private readonly TextBlock _notice = new() { IsVisible = false, Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap };
    internal WrapPanel Decisions { get; } = new()
    {
        ItemSpacing = WorkspaceMetrics.Space4, LineSpacing = WorkspaceMetrics.Space4, IsVisible = false
    };
    internal DisclosureButton Header { get; }
    internal Panel EditorHost { get; } = new Grid();
    internal bool Expanded => _editor.IsVisible;
    internal bool SeparateAssignments { get; set; }
    internal Func<string?>? ShortcutsHint { get; set; }
    internal Action<bool>? Requested { get; set; }
    internal double HeaderHeight { get; private set; }
    private double _headerGap;
    internal double HeaderGap
    {
        get => _headerGap;
        set
        {
            if (_headerGap == value) return;
            _headerGap = value;
            InvalidateMeasure();
        }
    }
    private IReadOnlyList<string>? _tags;
    private string? _blocked;

    internal MediaTagDock(bool headerAboveEditor = false)
    {
        _headerAboveEditor = headerAboveEditor;
        Header = new DisclosureButton(opensUp: true)
        {
            Name = "MediaTagDockToggle", Classes = { "disclosure" }, MinHeight = WorkspaceMetrics.InputHeight
        };
        Name = "MediaTagDock";
        ClipToBounds = true;
        IsVisible = false;
        AutomationProperties.SetAutomationId(Header, Header.Name);
        Header.Content = _caption;
        Header.IsChecked = false;
        Header.Click += (_, _) => Request(!Expanded);
        Header.KeyDown += (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right or Key.Escape)
                || e.Key == Key.Escape && !Expanded) return;
            Request(e.Key == Key.Right);
            e.Handled = true;
        };
        _summaryViewport = new ScrollViewer
        {
            Content = _summary, VerticalAlignment = VerticalAlignment.Center, Focusable = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid row = new() { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = WorkspaceMetrics.Space4, Children = { Header, _summaryViewport, _keys } };
        Grid.SetColumn(_summaryViewport, 1);
        Grid.SetColumn(_keys, 2);
        _head.Margin = new Thickness(WorkspaceMetrics.Space12, WorkspaceMetrics.Space4);
        Header.Height = Header.MinHeight = 28;
        _head.Children.AddRange([Decisions, row]);
        StackPanel editor = new() { Spacing = WorkspaceMetrics.Space4, Children = { EditorHost, _notice },
            Margin = new Thickness(WorkspaceMetrics.SectionInset, WorkspaceMetrics.Space4) };
        _editor = new ScrollViewer
        {
            Name = "MediaTagDockScroll", IsVisible = false, Focusable = false, BringIntoViewOnFocusChange = true,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = editor
        };
        ScrollViewer.SetIsScrollChainingEnabled(_editor, false);
        this[!BackgroundProperty] = new DynamicResourceExtension("Workspace.Elevation.E1");
        _top[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Line.Strong");
        Children.AddRange(headerAboveEditor ? [_head, _rule, _editor, _top] : [_editor, _rule, _head, _top]);
    }

    private void Request(bool expanded)
    {
        Header.IsChecked = Expanded;
        Requested?.Invoke(expanded);
    }

    internal double MeasureExpanded(double width)
    {
        var content = (Control)_editor.Content!;
        content.Measure(new Size(width, double.PositiveInfinity));
        return MeasureHeader(width) + 1 + content.DesiredSize.Height;
    }

    internal void Present(IReadOnlyList<string>? tags, string? blocked, bool exposed, int previewRows = 2)
    {
        bool changed = !ReferenceEquals(_tags, tags) || _blocked != blocked || _previewRows != previewRows;
        _tags = tags;
        _blocked = blocked;
        _previewRows = previewRows;
        _summaryViewport.MaxHeight = previewRows * QuickTagSurface.SuggestionRowHeight;
        if (changed) Localize();
        if (!exposed)
        {
            SetExpanded(false);
            SetNotice(null);
            IsVisible = false;
        }
    }

    internal void Localize()
    {
        string title = Texts.T(_headerAboveEditor ? "media.tags.edit" : "media.tagDock.title");
        _keys.Text = ShortcutsHint?.Invoke();
        _keys.IsVisible = SeparateAssignments && Expanded;
        _caption.Text = !SeparateAssignments && _tags is { Count: > 0 } names ? title + " · " + names.Count.ToString("N0", Texts.Culture) : title;
        AutomationProperties.SetName(Header, _caption.Text);
        if (_blocked == null) ToolTip.SetIsOpen(Header, false);
        ToolTip.SetTip(Header, _blocked);
        _summary.Children.Clear();
        if (SeparateAssignments || _tags is not { Count: > 0 } tags) return;
        // The caption carries the count. The first assignments preview the current target in the collapsed row.
        int count = Math.Min(tags.Count, _previewRows);
        for (int i = 0; i < count; ++i)
        {
            Border chip = WorkspaceChips.CreateBadge("MediaTagDockAssignment", tags[i], compact: true);
            ((TextBlock)chip.Child!).TextWrapping = TextWrapping.Wrap;
            WorkspaceChips.MarkTagPill(WorkspaceChips.MarkOwn(chip), WorkspaceChips.TagPillAssigned);
            _summary.Children.Add(chip);
        }
        if (tags.Count > count)
            _summary.Children.Add(WorkspaceChips.CreateBadge("MediaTagDockMoreAssignments",
                Texts.T("gallery.post.tags.more", tags.Count - count), compact: true));
    }

    internal void SetNotice(string? text)
    {
        _notice.Text = text;
        _notice.IsVisible = text != null;
    }

    internal void SetExpanded(bool expanded)
    {
        if (!expanded && _editor.IsKeyboardFocusWithin && Header.IsEffectivelyVisible) Header.Focus(WorkspaceFocusInput.Current);
        BottomDockDisclosure.Show(Header, _rule, _editor, expanded);
        _summaryViewport.IsVisible = !expanded && _summary.Children.Count > 0;
        _keys.IsVisible = SeparateAssignments && expanded;
    }

    internal double MeasureHeader(double width)
    {
        _head.Measure(new Size(width, double.PositiveInfinity));
        return HeaderHeight = _head.DesiredSize.Height;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double header = MeasureHeader(availableSize.Width);
        _rule.Measure(availableSize);
        _top.Measure(availableSize);
        double chrome = header + _rule.DesiredSize.Height + HeaderGap;
        _editor.Measure(new Size(availableSize.Width, Math.Max(0, availableSize.Height - chrome)));
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width
            : Math.Max(_head.DesiredSize.Width, _editor.DesiredSize.Width);
        return new Size(width, chrome + _editor.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double rule = _rule.DesiredSize.Height;
        double editor = Math.Max(0, finalSize.Height - HeaderHeight - rule - HeaderGap);
        _head.Arrange(new Rect(0, _headerAboveEditor ? 0 : editor + rule + HeaderGap, finalSize.Width, HeaderHeight));
        _rule.Arrange(new Rect(0, _headerAboveEditor ? HeaderHeight : editor, finalSize.Width, rule));
        _editor.Arrange(new Rect(0, _headerAboveEditor ? HeaderHeight + rule : 0, finalSize.Width, editor));
        _top.Arrange(new Rect(0, 0, finalSize.Width, 1));
        return finalSize;
    }
}
