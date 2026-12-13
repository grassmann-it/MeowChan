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
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

public enum MediaInfoSectionKind { None, Tags, Post, File }

internal sealed class MediaInfoSection : StackPanel
{
    private readonly string _titleKey;
    private readonly IconGlyph _chevron = WorkspaceIcons.CreateChevron();
    private readonly TextBlock _headerText;
    private readonly StackPanel _headerContent;
    private readonly Border _body = new()
    {
        Padding = new Thickness(WorkspaceMetrics.Space12, 0, WorkspaceMetrics.Space12, WorkspaceMetrics.Space8 + WorkspaceMetrics.Space2)
    };
    private Func<Control>? _build;
    private Control? _content;
    private ScrollViewer? _tagScroll;
    private string? _suffix;
    private bool _restoring;
    private bool _automaticBody, _canMeasureAutomatically;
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
            MinHeight = DockStageMetrics.SectionHeaderHeight,
            Focusable = true, IsTabStop = true,
            Padding = new Thickness(WorkspaceMetrics.Space12, 0),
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
            bool expand = e.Key == Key.Right;
            if (Expanded != expand) Header.IsChecked = expand;
            else ExpandedChanged?.Invoke(expand);
            e.Handled = true;
        };
        Children.AddRange([Header, _body]);
        Clear();
    }

    internal MediaInfoSectionKind Kind { get; }
    internal DisclosureButton Header { get; }
    internal bool HasContent => _build != null;
    internal bool CanMeasureAutomatically => HasContent && _canMeasureAutomatically && !_protected;

    internal string Title => Texts.T(_titleKey);
    internal bool Expanded => Header.IsChecked == true;
    internal Action<bool>? ExpandedChanged { get; set; }
    internal event Action? BodyChanged;
    internal Action<double>? AutomaticRoomChanged { get; set; }
    private Control? _headerRow;
    internal void AttachHeaderAction(Control action, bool fitBesideTitle = false)
    {
        if (_headerRow != null) return;
        _headerRow = new Grid { ColumnDefinitions = fitBesideTitle ? new("Auto,*") : new("*,Auto"), Children = { action } };
        Grid.SetColumn(action, 1);
        Children.Remove(Header);
        ((Grid)_headerRow).Children.Insert(0, Header);
        Children.Insert(0, _headerRow);
    }

    internal void Restore(bool expanded)
    {
        if (!expanded && _body.IsKeyboardFocusWithin && Header.IsEffectivelyVisible && Header.IsEffectivelyEnabled)
            Header.Focus(WorkspaceFocusInput.Current);
        _restoring = true;
        try { Header.IsChecked = expanded; }
        finally { _restoring = false; }
    }

    internal void Present(Func<Control> build, string? suffix = null, bool autoReady = true)
    {
        if (ReferenceEquals(_build, build) && _suffix == suffix && _canMeasureAutomatically == autoReady) return;
        bool bodyChanged = !ReferenceEquals(_build, build) || _canMeasureAutomatically != autoReady;
        if (!ReferenceEquals(_build, build)) ReleaseBody();
        _build = build;
        _suffix = suffix;
        _canMeasureAutomatically = autoReady;
        Localize();
        RefreshBody();
        if (bodyChanged) InvalidateBodyMeasure();
        else InvalidateMeasure();
    }

    internal void InvalidateBodyMeasure()
    {
        BodyChanged?.Invoke();
        InvalidateMeasure();
    }

    internal double MeasureHeader(double width)
    {
        Control head = _headerRow ?? Header;
        head.Measure(new Size(width, double.PositiveInfinity));
        return head.DesiredSize.Height;
    }

    internal double MeasureBody(double width)
    {
        _automaticBody = true;
        EnsureBody();
        double inner = Math.Max(0, width - _body.Padding.Left - _body.Padding.Right);
        if (_content is MediaFactGrid facts) facts.PrepareSectionMeasure(inner);
        _content!.Measure(new Size(inner, double.PositiveInfinity));
        return Math.Ceiling(_content.DesiredSize.Height + _body.Padding.Top + _body.Padding.Bottom);
    }

    internal double FittingTagRowsHeight(double width, double available, int minimumRows = 2)
    {
        if (Kind != MediaInfoSectionKind.Tags || _content is not WrapPanel tags) return double.PositiveInfinity;
        double room = Math.Max(0, width - _body.Padding.Left - _body.Padding.Right);
        double x = 0, height = 0, used = _body.Padding.Top + _body.Padding.Bottom;
        int lines = 0;
        foreach (Control child in tags.Children)
        {
            double next = child.DesiredSize.Width;
            if (x > 0 && x + tags.ItemSpacing + next > room)
            {
                if (!TryAddLine()) break;
                x = height = 0;
            }
            x += x > 0 ? tags.ItemSpacing + next : next;
            height = Math.Max(height, child.DesiredSize.Height);
        }
        TryAddLine();
        return lines < minimumRows ? double.PositiveInfinity : Math.Ceiling(used);

        bool TryAddLine()
        {
            double next = used + (lines > 0 ? tags.LineSpacing : 0) + height;
            if (height == 0 || Math.Ceiling(next) > available) return false;
            used = next;
            lines++;
            return true;
        }
    }

    internal void SetAutomaticBody(bool automatic, double? tagsHeight = null)
    {
        _automaticBody = automatic;
        if (_content != null && tagsHeight.HasValue)
        {
            if (_tagScroll == null)
            {
                _body.Child = null;
                _tagScroll = new ScrollViewer
                {
                    Content = _content,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                    Focusable = false,
                    ClipToBounds = true
                };
                _body.Child = _tagScroll;
            }
            _tagScroll.Height = tagsHeight.Value - _body.Padding.Top - _body.Padding.Bottom;
        }
        else if (_tagScroll != null)
        {
            _tagScroll.Content = null;
            _tagScroll = null;
            _body.Child = _content;
        }
        if (!automatic && !Expanded && _content != null) ReleaseBody();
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
        bool hadBody = _build != null;
        _build = null;
        _suffix = null;
        if (hadBody) InvalidateBodyMeasure();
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
        if (Expanded && exposed) EnsureBody();
        else if (!_automaticBody || !exposed)
            ReleaseBody();
        _body.IsVisible = Expanded && exposed;
    }

    private void EnsureBody()
    {
        if (_content != null) return;
        _content = _build!();
        _body.Child = _content;
    }

    private void ReleaseBody()
    {
        if (_tagScroll != null) _tagScroll.Content = null;
        _tagScroll = null;
        _body.Child = null;
        (_content as IDisposable)?.Dispose();
        _content = null;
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
    private double? _automaticHeight;
    private double _automaticWidth;
    private int _measuredBodies, _openBodies;
    private int _overriddenBodies, _forcedOpenBodies;
    private bool _automatic, _protected, _loading;

    internal MediaInfoSections(params MediaInfoSection[] sections)
    {
        _sections = sections;
        foreach (var section in sections)
            section.BodyChanged += () => { _measuredBodies = _openBodies = 0; InvalidateMeasure(); };
        _stacks = Enumerable.Range(0, Math.Max(1, sections.Length)).Select(_ => new StackPanel()).ToArray();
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
    internal const string AutomaticKey = "media.sections.automatic";
    internal bool InfoVisible => _useHorizontalPreference ? !HorizontalInfoHidden : SideInfoVisible;
    internal bool UsesHorizontalPreference => _useHorizontalPreference;
    internal bool SideInfoVisible { get; private set; }
    internal bool HorizontalInfoHidden { get; private set; }
    internal MediaInfoSectionKind OpenSection { get; private set; }
    internal bool SideAutomatic => _automatic;
    internal bool UsingAutomatic => !_useHorizontalPreference && !Horizontal && _automatic && SideInfoVisible;
    internal Action? PreferencesChanged { get; set; }
    internal event Action? PresentationChanged;

    internal void Restore(bool visible, MediaInfoSectionKind open, bool horizontalHidden = false, bool automatic = false)
    {
        if (_automatic != automatic || SideInfoVisible != visible) _automaticHeight = null;
        if (_automatic != automatic) ResetAutomaticOverrides();
        _automatic = automatic;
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
        else
        {
            SideInfoVisible = !SideInfoVisible;
            _automaticHeight = null;
        }
        PresentSections();
        PreferencesChanged?.Invoke();
    }

    internal void Select(MediaInfoSection section, bool expanded)
    {
        if (Horizontal || _useHorizontalPreference) return;
        if (UsingAutomatic)
        {
            if (_protected || _loading || !section.HasContent) return;
            int bit = 1 << Array.IndexOf(_sections, section);
            _overriddenBodies |= bit;
            if (expanded) _forcedOpenBodies |= bit;
            else _forcedOpenBodies &= ~bit;
            _measuredBodies = _openBodies = 0;
            PresentationChanged?.Invoke();
            InvalidateMeasure();
            return;
        }
        Restore(true, expanded ? section.Kind : MediaInfoSectionKind.None, HorizontalInfoHidden);
        PreferencesChanged?.Invoke();
    }

    internal void SelectSideTags(bool open = true)
    {
        if (!SideInfoVisible || SideAutomatic || UsesHorizontalPreference) return;
        Restore(true, open ? MediaInfoSectionKind.Tags : MediaInfoSectionKind.None, HorizontalInfoHidden);
        PreferencesChanged?.Invoke();
    }

    internal void ResetAutomaticOverrides()
    {
        _overriddenBodies = _forcedOpenBodies = 0;
        _measuredBodies = _openBodies = 0;
        InvalidateMeasure();
    }

    internal static LayoutMenuRow AutomaticRow(bool active) =>
        new(LayoutMenuRowKind.Toggle, AutomaticKey, Texts.T(AutomaticKey)) { Checked = active, IconKey = "chevrons-down" };

    internal MenuItem AutomaticMenuItem(Func<bool> current)
    {
        var row = AutomaticRow(SideAutomatic);
        MenuItem item = new()
        {
            Tag = row.Id, Header = row.Label, Icon = CommandBindings.NamedIcon(row.IconKey!),
            Classes = { "menu-choice-icon" },
            ToggleType = MenuItemToggleType.CheckBox, IsChecked = row.Checked
        };
        item.Click += (_, _) => { if (current()) SetAutomatic(!SideAutomatic); };
        return item;
    }

    internal void SetAutomatic(bool enabled)
    {
        if (_automatic == enabled && (!enabled || SideInfoVisible)) return;
        Restore(enabled || SideInfoVisible, enabled ? MediaInfoSectionKind.None : OpenSection, HorizontalInfoHidden, enabled);
        PreferencesChanged?.Invoke();
    }

    private void PresentSections()
    {
        foreach (var section in _sections)
        {
            section.Header.IsEnabled = !Horizontal;
            if (UsingAutomatic) continue;
            section.SetAutomaticBody(false);
            section.Restore(InfoVisible && (Horizontal || !_useHorizontalPreference && OpenSection == section.Kind));
        }
        PresentationChanged?.Invoke();
    }

    internal IReadOnlyList<MediaInfoSection> Sections => _sections;
    internal void SetSlotMode(bool keepSlots, bool isProtected, bool isLoading)
    {
        if (isProtected) _automaticHeight = null;
        _protected = isProtected;
        _loading = isLoading;
        foreach (MediaInfoSection section in _sections)
            section.SetSlotMode(keepSlots, isProtected, isLoading);
    }

    internal void FitAutomaticSections(Size slot, bool canExpose, MediaTagDockPreferences? dock = null)
    {
        if (!UsingAutomatic) return;
        if (!canExpose || _protected || _loading)
        {
            foreach (var section in _sections) section.Restore(false);
            return;
        }
        double headers = MeasureHeaders(slot.Width, out double threshold);
        if (headers == 0) return;
        if (_automaticHeight is not { } last || Math.Abs(slot.Height - last) > threshold || Math.Abs(slot.Width - _automaticWidth) > threshold)
        {
            _automaticHeight = slot.Height;
            _automaticWidth = slot.Width;
            _measuredBodies = _openBodies = 0;
        }
        double remaining = Math.Max(0, Math.Min(slot.Height, _automaticHeight.Value) - headers);
        for (int index = 0; index < _sections.Length; index++)
        {
            MediaInfoSection section = _sections[index];
            if ((_forcedOpenBodies & (1 << index)) != 0 && section.HasContent)
                remaining = Math.Max(0, remaining - section.MeasureBody(slot.Width));
        }
        for (int index = 0; index < _sections.Length; index++)
        {
            MediaInfoSection section = _sections[index];
            int bit = 1 << index;
            bool expand = false;
            double? tagsHeight = null;
            if (section.AutomaticRoomChanged != null)
                section.AutomaticRoomChanged((_overriddenBodies & bit) == 0 ? remaining : 0);
            if ((_overriddenBodies & bit) != 0)
                expand = (_forcedOpenBodies & bit) != 0 && section.HasContent;
            else if (section.CanMeasureAutomatically && ((_measuredBodies & bit) == 0 || (_openBodies & bit) != 0))
            {
                _measuredBodies |= bit;
                double minimum = dock == null ? 0 : section.Kind switch
                {
                    MediaInfoSectionKind.Post => dock.ShortPostHeight,
                    MediaInfoSectionKind.File => dock.FileHeight,
                    _ => 0
                };
                if (remaining > 0 && remaining >= minimum)
                {
                    double height = section.MeasureBody(slot.Width);
                    if (height <= remaining)
                    {
                        expand = true;
                        remaining -= height;
                    }
                    else if (section.FittingTagRowsHeight(slot.Width, remaining, dock?.ReadOnlyTagRows ?? 2) is var rows && rows <= remaining)
                    {
                        expand = true;
                        tagsHeight = rows;
                        remaining = 0;
                    }
                }
                if (expand) _openBodies |= bit;
                else _openBodies &= ~bit;
            }
            section.SetAutomaticBody(true, tagsHeight);
            section.Restore(expand);
        }
    }

    internal bool IsForcedOpen(MediaInfoSection section) =>
        (_forcedOpenBodies & (1 << Array.IndexOf(_sections, section))) != 0;

    internal double MeasureForcedBodies(double width)
    {
        double height = 0;
        for (int i = 0; i < _sections.Length; i++)
            if ((_forcedOpenBodies & (1 << i)) != 0 && _sections[i].HasContent)
                height += _sections[i].MeasureBody(width);
        return height;
    }

    internal double MeasureHeaders(double width, out double tallest)
    {
        double total = 0;
        tallest = 0;
        foreach (var section in _sections)
        {
            if (!section.IsVisible) continue;
            double height = section.MeasureHeader(width);
            total += height;
            tallest = Math.Max(tallest, height);
        }
        return total;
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
