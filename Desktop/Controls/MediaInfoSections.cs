using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

internal enum MediaInfoSectionKind { Tags, Post, File }

internal sealed class MediaInfoSection : StackPanel
{
    private readonly string _titleKey;
    private readonly IconGlyph _chevron = WorkspaceIcons.CreateChevron();
    private readonly Border _body = new() { Padding = new Thickness(12, 0, 12, 10) };
    private Func<Control>? _build;
    private string? _suffix;
    private bool _restoring;

    internal MediaInfoSection(MediaInfoSectionKind kind, string titleKey)
    {
        Kind = kind;
        _titleKey = titleKey;
        Header = new DisclosureButton
        {
            Name = "MediaSection" + kind,
            Classes = { "disclosure" },
            Height = DockStageMetrics.SectionHeaderHeight,
            Focusable = true, IsTabStop = true,
            Padding = new Thickness(WorkspaceMetrics.Space12, 0),
            MinHeight = 0,
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsChecked = true
        };
        Header.IsCheckedChanged += (_, _) =>
        {
            RefreshBody();
            if (!_restoring) ExpandedChanged?.Invoke(Expanded);
        };
        Header.KeyDown += (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right)) return;
            Header.IsChecked = e.Key == Key.Right;
            e.Handled = true;
        };
        Children.AddRange([Header, _body]);
        Clear();
    }

    internal MediaInfoSectionKind Kind { get; }
    internal DisclosureButton Header { get; }
    internal bool Expanded => Header.IsChecked == true;
    internal Action<bool>? ExpandedChanged { get; set; }

    internal void Restore(bool expanded)
    {
        _restoring = true;
        try { Header.IsChecked = expanded; }
        finally { _restoring = false; }
    }

    internal void Present(Func<Control> build, string? suffix = null)
    {
        if (ReferenceEquals(_build, build) && _suffix == suffix && IsVisible) return;
        if (!ReferenceEquals(_build, build)) ReleaseBody();
        _build = build;
        _suffix = suffix;
        IsVisible = true;
        Localize();
        RefreshBody();
    }

    internal void Clear()
    {
        ReleaseBody();
        _build = null;
        _suffix = null;
        Header.Content = null;
        ToolTip.SetTip(Header, null);
        AutomationProperties.SetName(Header, null);
        IsVisible = false;
    }

    internal void Localize()
    {
        if (_build == null) return;
        string title = Texts.T(_titleKey);
        string name = _suffix is { Length: > 0 } ? title + " · " + _suffix : title;
        if (_chevron.Parent is Panel old) old.Children.Remove(_chevron);
        Header.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space4,
            Children =
            {
                _chevron,
                new TextBlock
                {
                    Text = name, Classes = { "workspace-meta" }, FontWeight = FontWeight.SemiBold,
                    [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.Muted")
                }
            }
        };
        AutomationProperties.SetName(Header, name);
        ToolTip.SetTip(Header, Texts.T("media.sections.disclosure"));
    }

    private void RefreshBody()
    {
        _chevron.Role = Expanded ? WorkspaceIcons.ChevronDown : WorkspaceIcons.ChevronRight;
        if (Expanded && _build != null)
            _body.Child ??= _build();
        else
            ReleaseBody();
        _body.IsVisible = _body.Child != null;
    }

    private void ReleaseBody()
    {
        Control? child = _body.Child;
        _body.Child = null;
        (child as IDisposable)?.Dispose();
        _body.IsVisible = false;
    }
}

internal sealed class MediaInfoSections : Panel
{
    private readonly StackPanel[] _stacks;
    private readonly ScrollViewer[] _columns;
    private readonly MediaInfoSection[] _sections;
    private int _columnCount;
    private bool _horizontal;

    internal MediaInfoSections(params MediaInfoSection[] sections)
    {
        _sections = sections;
        _stacks = sections.Select(_ => new StackPanel()).ToArray();
        _columns = _stacks.Select(stack => new ScrollViewer
        {
            Content = stack,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            BringIntoViewOnFocusChange = true,
            Focusable = false
        }).ToArray();
        Children.AddRange(_columns);
        ConfigureColumns(1);
    }

    internal IReadOnlyList<MediaInfoSection> Sections => _sections;
    internal bool Horizontal
    {
        get => _horizontal;
        set
        {
            if (_horizontal == value) return;
            _horizontal = value;
            InvalidateMeasure();
        }
    }

    private void ConfigureColumns(int count)
    {
        ScrollBarVisibility visibility = Horizontal ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        foreach (ScrollViewer column in _columns) column.VerticalScrollBarVisibility = visibility;
        if (_columnCount == count) return;
        _columnCount = count;
        foreach (StackPanel stack in _stacks) stack.Children.Clear();
        for (int index = 0; index < _sections.Length; index++)
            _stacks[Math.Min(index, count - 1)].Children.Add(_sections[index]);
        for (int index = 0; index < _columns.Length; index++)
            _columns[index].IsVisible = index < count;
    }

    private double ColumnWidth(double width) => Horizontal
        ? Math.Min(DockStageMetrics.InfoColumnMaximum, Math.Max(0, width - (_columnCount - 1) * WorkspaceMetrics.Space16) / _columnCount)
        : width;

    protected override Size MeasureOverride(Size availableSize)
    {
        ConfigureColumns(Horizontal ? DockStageMetrics.InfoColumnCount(availableSize.Width, _sections.Length) : 1);
        double width = ColumnWidth(availableSize.Width);
        double height = 0;
        for (int index = 0; index < _columnCount; index++)
        {
            ScrollViewer column = _columns[index];
            column.Measure(new Size(width, availableSize.Height));
            height = Math.Max(height, column.DesiredSize.Height);
        }
        return new Size(availableSize.Width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double width = ColumnWidth(finalSize.Width);
        for (int index = 0; index < _columnCount; index++)
            _columns[index].Arrange(new Rect(index * (width + WorkspaceMetrics.Space16), 0, width, finalSize.Height));
        return finalSize;
    }
}
