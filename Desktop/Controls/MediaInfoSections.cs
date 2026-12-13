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

public enum MediaInfoSectionKind { None, Tags, Post, File }

internal sealed class MediaInfoSection : StackPanel
{
    private readonly string _titleKey;
    private readonly IconGlyph _chevron = WorkspaceIcons.CreateChevron();
    private readonly TextBlock _headerText;
    private readonly StackPanel _headerContent;
    private readonly Border _body = new() { Padding = new Thickness(12, 0, 12, 10) };
    private Func<Control>? _build;
    private string? _suffix;
    private bool _restoring;
    private bool _keepSlot, _protected, _loading;

    internal MediaInfoSection(MediaInfoSectionKind kind, string titleKey)
    {
        Kind = kind;
        _titleKey = titleKey;
        _headerText = new TextBlock
        {
            [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("Workspace.Type.Small.Size"),
            Classes = { "workspace-meta" }, FontWeight = FontWeight.SemiBold,
            [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.Muted")
        };
        _headerContent = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space4,
            Children = { _chevron, _headerText }
        };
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
            HorizontalContentAlignment = HorizontalAlignment.Left,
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
    internal bool HasContent => _build != null;

    internal string Title => Texts.T(_titleKey);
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
        if (ReferenceEquals(_build, build) && _suffix == suffix) return;
        if (!ReferenceEquals(_build, build)) ReleaseBody();
        _build = build;
        _suffix = suffix;
        Localize();
        RefreshBody();
    }

    internal void SetSlotMode(bool keepSlot, bool isProtected, bool isLoading)
    {
        if (_keepSlot == keepSlot && _protected == isProtected && _loading == isLoading) return;
        _keepSlot = keepSlot;
        _protected = isProtected;
        _loading = isLoading;
        if (_protected)
        {
            ReleaseBody();
            PresentHeader(null, null);
            IsVisible = _keepSlot;
            return;
        }
        Localize();
        RefreshBody();
    }

    internal void Clear()
    {
        bool keepFocusOnHeader = !_protected && _loading && _body.IsKeyboardFocusWithin
            && Header.IsEffectivelyVisible && Header.IsEffectivelyEnabled;
        if (keepFocusOnHeader) Header.Focus(WorkspaceFocusInput.Current);
        ReleaseBody();
        _build = null;
        _suffix = null;
        if (!_protected && (_keepSlot || _loading && Header.IsFocused))
        {
            PresentHeader(_loading ? Title : null, null);
            IsVisible = true;
            return;
        }
        PresentHeader(null, null);
        IsVisible = _keepSlot;
    }

    internal void Localize()
    {
        if (_protected)
        {
            PresentHeader(null, null);
            return;
        }
        if (_build == null)
        {
            PresentHeader(_loading && (_keepSlot || Header.IsFocused) ? Title : null, null);
            return;
        }
        string title = Title;
        string name = _suffix is { Length: > 0 } ? title + " · " + _suffix : title;
        PresentHeader(name, Texts.T("media.sections.disclosure"));
    }

    private void PresentHeader(string? name, string? tooltip)
    {
        if (name == null)
        {
            Header.Content = null;
            ToolTip.SetTip(Header, null);
            AutomationProperties.SetName(Header, null);
            return;
        }
        _headerText.Text = name;
        if (!ReferenceEquals(Header.Content, _headerContent))
            Header.Content = _headerContent;
        AutomationProperties.SetName(Header, name);
        ToolTip.SetTip(Header, tooltip);
    }

    private void RefreshBody()
    {
        bool exposed = HasContent && !_protected;
        IsVisible = exposed || _keepSlot || (!_protected && _loading && Header.IsFocused);
        _chevron.Role = Expanded ? WorkspaceIcons.ChevronDown : WorkspaceIcons.ChevronRight;
        if (Expanded && exposed && _build != null)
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
    private bool _useHorizontalPreference;
    private int _visibleMask;

    internal MediaInfoSections(params MediaInfoSection[] sections)
    {
        _sections = sections;
        _stacks = sections.Select(_ => new StackPanel()).ToArray();
        _columns = _stacks.Select(stack => new ScrollViewer
        {
            Content = stack,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            BringIntoViewOnFocusChange = true,
            Focusable = false
        }).ToArray();
        Children.AddRange(_columns);
        ConfigureColumns(1);
    }

    internal const string InfoKey = "media.sections.info";
    internal bool InfoVisible => _useHorizontalPreference ? !HorizontalInfoHidden : SideInfoVisible;
    internal bool SideInfoVisible { get; private set; }
    internal bool HorizontalInfoHidden { get; private set; }
    internal MediaInfoSectionKind OpenSection { get; private set; }
    internal Action? PreferencesChanged { get; set; }
    internal event Action? PresentationChanged;

    internal void Restore(bool visible, MediaInfoSectionKind open, bool horizontalHidden = false)
    {
        SideInfoVisible = visible;
        HorizontalInfoHidden = horizontalHidden;
        OpenSection = open;
        PresentSections();
    }

    internal void UseHorizontalPreference(bool value)
    {
        if (_useHorizontalPreference == value) return;
        _useHorizontalPreference = value;
        PresentSections();
    }

    internal void ToggleInfo()
    {
        if (_useHorizontalPreference) HorizontalInfoHidden = !HorizontalInfoHidden;
        else SideInfoVisible = !SideInfoVisible;
        PresentSections();
        PreferencesChanged?.Invoke();
    }

    internal void Select(MediaInfoSection section, bool expanded)
    {
        if (Horizontal || _useHorizontalPreference) return;
        Restore(true, expanded ? section.Kind : MediaInfoSectionKind.None, HorizontalInfoHidden);
        PreferencesChanged?.Invoke();
    }

    private void PresentSections()
    {
        foreach (var section in _sections)
        {
            section.Header.IsEnabled = !Horizontal;
            section.Restore(InfoVisible && (Horizontal || !_useHorizontalPreference && OpenSection == section.Kind));
        }
        PresentationChanged?.Invoke();
    }

    internal IReadOnlyList<MediaInfoSection> Sections => _sections;
    internal void SetSlotMode(bool keepSlots, bool isProtected, bool isLoading)
    {
        foreach (MediaInfoSection section in _sections)
            section.SetSlotMode(keepSlots, isProtected, isLoading);
    }

    internal bool Horizontal
    {
        get => _horizontal;
        set
        {
            if (_horizontal == value) return;
            _horizontal = value;
            PresentSections();
            InvalidateMeasure();
        }
    }

    private void ConfigureColumns(int count)
    {
        int mask = 0;
        for (int index = 0; index < _sections.Length; index++)
            if (_sections[index].IsVisible) mask |= 1 << index;
        if (_columnCount == count && (count == 1 || _visibleMask == mask)) return;
        _columnCount = count;
        _visibleMask = mask;
        foreach (StackPanel stack in _stacks) stack.Children.Clear();
        int column = 0;
        foreach (MediaInfoSection section in _sections)
        {
            _stacks[Math.Min(column, count - 1)].Children.Add(section);
            if (section.IsVisible) column++;
        }
        for (int index = 0; index < _columns.Length; index++)
            _columns[index].IsVisible = index < count;
    }

    private double ColumnWidth(double width) => Horizontal
        ? Math.Min(DockStageMetrics.InfoColumnMaximum, Math.Max(0, width - (_columnCount - 1) * WorkspaceMetrics.Space16) / _columnCount)
        : width;

    protected override Size MeasureOverride(Size availableSize)
    {
        ConfigureColumns(Horizontal ? DockStageMetrics.InfoColumnCount(availableSize.Width, Math.Max(1, _sections.Count(section => section.IsVisible))) : 1);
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
