using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

public enum MediaInfoSectionKind { None, Tags, Post, File, Facts }

internal sealed class MediaInfoSection : StackPanel
{
    private readonly string _titleKey;
    private readonly IconGlyph _chevron = WorkspaceIcons.CreateChevron();
    private readonly TextBlock _headerText;
    private IDisposable? _headerTextForegroundBinding;
    private readonly StackPanel _headerContent;
    private readonly Border _body = new()
    {
        Padding = new Thickness(WorkspaceMetrics.Space12, 0, WorkspaceMetrics.Space12, WorkspaceMetrics.Space8 + WorkspaceMetrics.Space2)
    };
    private readonly ScrollViewer _bodyViewport = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        BringIntoViewOnFocusChange = true, Focusable = false, IsVisible = false
    };
    private Func<Control>? _build;
    private Control? _content;
    private string? _suffix;
    private bool _restoring;
    private bool _automaticBody, _canMeasureAutomatically;
    private bool _keepSlot, _protected, _loading, _fixedHeading, _useBodyViewport;

    internal MediaInfoSection(MediaInfoSectionKind kind, string titleKey)
    {
        Kind = kind;
        _titleKey = titleKey;
        _headerText = new TextBlock
        {
            [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("Workspace.Type.Small.Size"),
            Classes = { "workspace-meta" }, FontWeight = FontWeight.SemiBold
        };
        SetTabOverlay(false);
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
    private Control? _headerRow, _headerAction;
    private Grid? _drawerContent;
    private Rect _tabBounds;
    private bool _compactTab;

    internal void UseCompactTab()
    {
        _compactTab = true;
        Header.Classes.Add("media-section-tab");
        Header.Height = Header.MinHeight = DockStageMetrics.TabHeight;
        Header.CornerRadius = default;
        Header.Padding = new Thickness(DockStageMetrics.TabHorizontalPadding, 0);
        _headerText.TextTrimming = TextTrimming.CharacterEllipsis;
        if (_headerRow is Panel row && _headerAction is { } action)
        {
            row.Children.Clear();
            Children.Remove(row);
            Children.Insert(0, Header);
            _headerRow = null;
            _drawerContent = new Grid
            {
                ColumnDefinitions = new("*,Auto"),
                ColumnSpacing = WorkspaceMetrics.Space8,
                Children = { action }
            };
            Grid.SetColumn(action, 1);
            action.VerticalAlignment = VerticalAlignment.Top;
            if (_content != null)
            {
                _body.Child = null;
                _drawerContent.Children.Insert(0, _content);
            }
            _body.Child = _drawerContent;
        }
        _body.Padding = new Thickness(WorkspaceMetrics.Space12, WorkspaceMetrics.Space8);
        UseBodyViewport(true);
        _bodyViewport.ClipToBounds = true;
        ScrollViewer.SetIsScrollChainingEnabled(_bodyViewport, false);
        Localize();
    }

    internal void SetTabOverlay(bool overlay)
    {
        _headerTextForegroundBinding?.Dispose();
        _headerTextForegroundBinding = _headerText.Bind(TextBlock.ForegroundProperty,
            _headerText.GetResourceObservable(overlay ? "Workspace.OnMediaOverlayScrim" : "Workspace.Muted"));
    }

    internal double MeasureTab(double width)
    {
        Header.Measure(new Size(width, DockStageMetrics.TabHeight));
        return Header.DesiredSize.Width;
    }

    internal void ArrangeTab(Rect bounds, Rect slot)
    {
        if (_tabBounds != bounds)
        {
            _tabBounds = bounds;
            InvalidateArrange();
        }
        Arrange(slot);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (!_compactTab) return base.MeasureOverride(availableSize);
        double height = Math.Max(0, availableSize.Height - DockStageMetrics.TabHeight);
        _bodyViewport.Measure(new Size(availableSize.Width, height));
        return availableSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (!_compactTab) return base.ArrangeOverride(finalSize);
        Header.Arrange(_tabBounds);
        _bodyViewport.Arrange(new Rect(0, 0, finalSize.Width, Math.Max(0, finalSize.Height - DockStageMetrics.TabHeight)));
        return finalSize;
    }

    internal void AttachHeaderAction(Control action, bool fitBesideTitle = false)
    {
        if (_headerAction != null) return;
        _headerAction = action;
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
        _content?.InvalidateMeasure();
        _drawerContent?.InvalidateMeasure();
        _body.InvalidateMeasure();
        BodyChanged?.Invoke();
        InvalidateMeasure();
    }

    internal double MeasureHeader(double width)
    {
        Control head = _headerRow ?? Header;
        head.Measure(new Size(width, double.PositiveInfinity));
        return head.DesiredSize.Height;
    }

    internal void SetTagPreviewRoom(double bodyHeight)
    {
        if (_content is MediaStageTagPreview preview)
            preview.SetRoom(Math.Max(0, bodyHeight - _body.Padding.Top - _body.Padding.Bottom));
    }

    internal double MeasureBody(double width)
    {
        _automaticBody = true;
        EnsureBody();
        bool wasMounted = _body.IsAttachedToVisualTree();
        EnsureBodyMounted();
        double inner = Math.Max(0, width - _body.Padding.Left - _body.Padding.Right);
        if (_content is MediaFactGrid facts) facts.PrepareSectionMeasure(inner);
        Control content = (Control?)_drawerContent ?? _content!;
        if (!wasMounted && _body.IsAttachedToVisualTree()) content.InvalidateMeasure();
        content.Measure(new Size(inner, double.PositiveInfinity));
        return Math.Ceiling(content.DesiredSize.Height + _body.Padding.Top + _body.Padding.Bottom);
    }

    private void EnsureBodyMounted()
    {
        if (!_useBodyViewport || !this.IsAttachedToVisualTree() || _body.IsAttachedToVisualTree()) return;
        _bodyViewport.ApplyTemplate();
        if (_bodyViewport.Presenter is ContentPresenter presenter && !ReferenceEquals(presenter.Child, _body))
            presenter.UpdateChild();
    }

    internal void UseBodyViewport(bool value)
    {
        if (_useBodyViewport == value) return;
        _useBodyViewport = value;
        if (value)
        {
            Children.Remove(_body);
            _bodyViewport.Content = _body;
            Children.Add(_bodyViewport);
        }
        else
        {
            Children.Remove(_bodyViewport);
            _bodyViewport.Content = null;
            Children.Add(_body);
        }
        RefreshBody();
    }

    internal void LimitBody(double height) => _bodyViewport.MaxHeight = height;

    internal void ShowAllTags()
    {
        if (_content is not MediaStageTagPreview preview) return;
        if (preview.IsKeyboardFocusWithin) Header.Focus(WorkspaceFocusInput.Current);
        preview.ShowAll();
        InvalidateBodyMeasure();
    }

    internal void SetAutomaticBody(bool automatic)
    {
        _automaticBody = automatic;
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
            PresentHeader(null);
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
            PresentHeader(_loading ? Title : null);
            IsVisible = true;
            return;
        }
        PresentHeader(null);
        IsVisible = _keepSlot;
    }

    internal void SetFixedHeading(bool fixedHeading)
    {
        if (_fixedHeading == fixedHeading) return;
        _fixedHeading = fixedHeading;
        _chevron.IsVisible = !fixedHeading;
        Header.IsEnabled = !fixedHeading;
        Header.Focusable = !fixedHeading;
        Header.IsTabStop = !fixedHeading;
        Localize();
    }

    internal void Localize()
    {
        if (_protected)
        {
            PresentHeader(null);
            return;
        }
        if (_build == null)
        {
            PresentHeader(_loading && (_keepSlot || Header.IsFocused) ? Title : null);
            return;
        }
        string title = Title;
        string name = _suffix is { Length: > 0 } && (!_compactTab || Kind == MediaInfoSectionKind.Tags) ? title + " · " + _suffix : title;
        PresentHeader(name);
    }

    private void PresentHeader(string? name)
    {
        if (name == null)
        {
            Header.Content = null;
            AutomationProperties.SetName(Header, null);
            return;
        }
        _headerText.Text = name;
        if (!ReferenceEquals(Header.Content, _headerContent))
            Header.Content = _headerContent;
        AutomationProperties.SetName(Header, name);
    }

    private void RefreshBody()
    {
        bool exposed = HasContent && !_protected;
        IsVisible = exposed || _keepSlot || (!_protected && _loading && Header.IsFocused);
        _chevron.Role = Expanded ? WorkspaceIcons.ChevronDown : WorkspaceIcons.ChevronUp;
        if (Expanded && exposed) EnsureBody();
        else if (!_automaticBody || !exposed)
            ReleaseBody();
        _body.IsVisible = Expanded && exposed;
        _bodyViewport.IsVisible = _body.IsVisible;
    }

    private void EnsureBody()
    {
        if (_content != null) return;
        _content = _build!();
        if (_drawerContent == null) _body.Child = _content;
        else _drawerContent.Children.Insert(0, _content);
    }

    private void ReleaseBody()
    {
        if (_drawerContent == null) _body.Child = null;
        else if (_content != null) _drawerContent.Children.Remove(_content);
        (_content as IDisposable)?.Dispose();
        _content = null;
        _body.IsVisible = _bodyViewport.IsVisible = false;
    }
}

internal sealed class MediaInfoSections : Panel
{
    private readonly StackPanel[] _stacks = [];
    private readonly ScrollViewer[] _columns = [];
    private readonly MediaInfoSection[] _sections;
    private int _columnCount;
    private bool _horizontal, _bottomAligned;
    private double _collapsedGap;
    private bool _useHorizontalPreference;
    private int _visibleMask;
    private int _overriddenBodies, _forcedOpenBodies;
    private bool _automatic, _protected, _loading;

    private bool _compactOverlay;
    private int _wideClosed;
    private bool _wideFacts;
    private double _compactDrawerBudget;
    private double _compactDrawerHeight;
    private bool _inCompactLayoutMeasure;
    private int _compactReplanAttempts;
    private readonly Border? _tabSurface, _drawerSurface;
    private double[] _tabWidths = [];
    private TextBlock? _tabSummary;
    internal bool CompactTabs { get; }
    internal bool HasOpenDrawer => CompactTabs && IsVisible && _sections.Any(section => section.IsVisible && section.Expanded);
    internal double TabStripHeight => _sections.Any(section => section.IsVisible) || _tabSummary?.IsVisible == true ? DockStageMetrics.TabHeight : 0;

    internal MediaInfoSections(params MediaInfoSection[] sections) : this(false, sections) { }

    internal MediaInfoSections(bool compactTabs, params MediaInfoSection[] sections)
    {
        _sections = sections;
        CompactTabs = compactTabs;
        if (compactTabs)
        {
            _tabWidths = new double[sections.Length];
            ClipToBounds = true;
            _tabSurface = new Border { Classes = { "media-section-tabs-surface" } };
            _drawerSurface = new Border { Classes = { "media-section-drawer-surface" } };
            Children.AddRange([_drawerSurface, _tabSurface]);
            foreach (MediaInfoSection section in sections) section.UseCompactTab();
            Children.AddRange(sections);
        }
        foreach (var section in sections)
            section.BodyChanged += OnSectionBodyChanged;
        if (compactTabs) return;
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
    internal bool UsingAutomatic => !_useHorizontalPreference && !Horizontal && _automatic && SideInfoVisible && !_compactOverlay;
    internal Action? PreferencesChanged { get; set; }
    internal event Action? PresentationChanged;
    internal event Action? BodyMeasureChanged;

    internal void BeginCompactLayoutMeasure()
    {
        _inCompactLayoutMeasure = true;
        _compactReplanAttempts = 0;
    }

    internal void EndCompactLayoutMeasure() => _inCompactLayoutMeasure = false;

    private void OnSectionBodyChanged()
    {
        _compactReplanAttempts = 0;
        InvalidateMeasure();
        BodyMeasureChanged?.Invoke();
    }

    internal void Restore(bool visible, MediaInfoSectionKind open, bool horizontalHidden = false, bool automatic = false)
    {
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
        }
        PresentSections();
        PreferencesChanged?.Invoke();
    }

    internal void SetCompactOverlay(bool overlay)
    {
        if (_compactOverlay == overlay) return;
        _compactOverlay = overlay;
        Classes.Set("dock-controls-overlay", overlay);
        foreach (MediaInfoSection section in _sections) section.SetTabOverlay(overlay);
        PresentSections();
    }

    internal void SetTabSummary(TextBlock? summary)
    {
        if (ReferenceEquals(_tabSummary, summary)) return;
        if (_tabSummary != null) Children.Remove(_tabSummary);
        _tabSummary = summary;
        if (summary != null) Children.Add(summary);
        InvalidateMeasure();
    }

    internal bool CloseDrawer()
    {
        if (!HasOpenDrawer || _sections.FirstOrDefault(section => section.IsVisible && section.Expanded
            && (!Horizontal || section.IsKeyboardFocusWithin)) is not { } open)
            return false;
        Select(open, false);
        return true;
    }

    internal void Select(MediaInfoSection section, bool expanded)
    {
        if (CompactTabs)
        {
            if (expanded && (!section.HasContent || _protected || _loading))
            {
                section.Restore(false);
                return;
            }
            if (Horizontal)
            {
                // Wide columns can be closed independently. Keep the narrow drawer selection intact.
                if (section.Kind is MediaInfoSectionKind.File or MediaInfoSectionKind.Facts)
                    _wideFacts = expanded && section.Kind == MediaInfoSectionKind.Facts;
                if (expanded) _wideClosed &= ~SectionBit(section);
                else _wideClosed |= SectionBit(section);
                PresentSections();
                return;
            }
            if (_automatic)
            {
                _overriddenBodies |= SectionBit(section);
                _forcedOpenBodies = expanded ? SectionBit(section) : 0;
            }
            SideInfoVisible = true;
            OpenSection = expanded ? section.Kind : MediaInfoSectionKind.None;
            PresentSections();
            PreferencesChanged?.Invoke();
            return;
        }
        if (Horizontal || _useHorizontalPreference) return;
        if (UsingAutomatic)
        {
            if (_protected || _loading || !section.HasContent) return;
            int bit = SectionBit(section);
            _overriddenBodies |= bit;
            if (expanded) _forcedOpenBodies |= bit;
            else _forcedOpenBodies &= ~bit;
            PreferencesChanged?.Invoke();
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

    internal int OverriddenBodies => _overriddenBodies;
    internal int ForcedOpenBodies => _forcedOpenBodies;

    private static int SectionBit(MediaInfoSection section) => 1 << (int)section.Kind;

    internal void RestoreOverrides(int choices, int open)
    {
        if (_overriddenBodies == choices && _forcedOpenBodies == (open & choices)) return;
        _overriddenBodies = choices;
        _forcedOpenBodies = open & choices;
        InvalidateMeasure();
    }

    internal void ResetAutomaticOverrides() => RestoreOverrides(0, 0);

    internal static LayoutMenuRow AutomaticRow(bool active) =>
        new(LayoutMenuRowKind.Toggle, AutomaticKey, Texts.T(AutomaticKey)) { Checked = active, IconKey = "chevrons-down" };

    internal MenuItem AutomaticMenuItem(Func<bool> current, Action? reset = null)
    {
        var row = AutomaticRow(SideAutomatic);
        MenuItem item = new()
        {
            Tag = row.Id, Header = row.Label, Icon = CommandBindings.NamedIcon(row.IconKey!),
            Classes = { "menu-choice-icon" },
            ToggleType = MenuItemToggleType.CheckBox, IsChecked = row.Checked
        };
        item.Click += (_, _) =>
        {
            if (!current()) return;
            if (reset != null) reset();
            else SetAutomatic(true);
        };
        return item;
    }

    internal void SetAutomatic(bool enabled)
    {
        if (enabled) ResetAutomaticOverrides();
        Restore(enabled || SideInfoVisible, enabled ? MediaInfoSectionKind.None : OpenSection, HorizontalInfoHidden, enabled);
        PreferencesChanged?.Invoke();
    }

    private void PresentSections()
    {
        foreach (var section in _sections)
        {
            section.SetFixedHeading(Horizontal && !CompactTabs);
            if (UsingAutomatic && !CompactTabs) continue;
            section.SetAutomaticBody(false);
            bool open = Horizontal ? !CompactTabs || WideColumnOpen(section)
                : !_useHorizontalPreference && OpenSection == section.Kind;
            section.Restore(InfoVisible && open);
        }
        InvalidateMeasure();
        PresentationChanged?.Invoke();
    }

    private bool WideColumnOpen(MediaInfoSection section) =>
        (_wideClosed & SectionBit(section)) == 0 && (section.Kind switch
        {
            MediaInfoSectionKind.File => !_wideFacts,
            MediaInfoSectionKind.Facts => _wideFacts,
            _ => true
        });

    internal double MeasureDrawer(double width, double bodyBudget, double autoBudget)
    {
        _compactDrawerBudget = bodyBudget;
        if (!InfoVisible || _protected || _loading)
        {
            _compactDrawerHeight = 0;
            return 0;
        }
        var open = _sections.FirstOrDefault(section => section.Kind == OpenSection && section.HasContent);
        if (open == null && UsingAutomatic && autoBudget > 0)
        {
            open = _sections.FirstOrDefault(section => section.HasContent && IsForcedOpen(section));
            if (open == null && _overriddenBodies == 0)
            {
                foreach (MediaInfoSection section in _sections)
                {
                    section.AutomaticRoomChanged?.Invoke(autoBudget);
                    if (!section.CanMeasureAutomatically || section.MeasureBody(width) > autoBudget) continue;
                    open = section;
                    break;
                }
            }
        }
        foreach (MediaInfoSection section in _sections)
        {
            section.SetAutomaticBody(UsingAutomatic && section.CanMeasureAutomatically);
            section.Restore(section == open);
        }
        if (open == null)
        {
            _compactDrawerHeight = 0;
            return 0;
        }
        open.SetTagPreviewRoom(bodyBudget);
        double height = Math.Min(bodyBudget, open.MeasureBody(width));
        open.LimitBody(height);
        _compactDrawerHeight = height;
        return height;
    }

    internal IReadOnlyList<MediaInfoSection> Sections => _sections;
    internal void SetSlotMode(bool keepSlots, bool isProtected, bool isLoading)
    {
        _protected = isProtected;
        _loading = isLoading;
        foreach (MediaInfoSection section in _sections)
            section.SetSlotMode(keepSlots, isProtected, isLoading);
    }

    internal void FitAutomaticSections(double width, double autoBodyBudget, bool canExpose)
    {
        if (!UsingAutomatic) return;
        if (!canExpose || _protected || _loading)
        {
            foreach (var section in _sections) section.Restore(false);
            return;
        }
        double remaining = Math.Max(0, autoBodyBudget);
        foreach (MediaInfoSection section in _sections)
            if (IsForcedOpen(section) && section.HasContent)
                remaining = Math.Max(0, remaining - section.MeasureBody(width));

        foreach (MediaInfoSection section in _sections)
        {
            int bit = SectionBit(section);
            bool overridden = (_overriddenBodies & bit) != 0;
            section.AutomaticRoomChanged?.Invoke(overridden ? 0 : remaining);
            bool expanded = overridden && IsForcedOpen(section) && section.HasContent;
            if (!overridden && section.CanMeasureAutomatically && remaining > 0)
            {
                double height = section.MeasureBody(width);
                expanded = height <= remaining;
                if (expanded) remaining -= height;
            }
            section.SetAutomaticBody(true);
            section.Restore(expanded);
        }
    }

    internal double MeasureForcedBodies(double width)
    {
        if (!InfoVisible || _protected || _loading) return 0;
        if (!UsingAutomatic)
        {
            return _sections.Where(section => OpenSection == section.Kind && section.HasContent)
                .Sum(section => section.MeasureBody(width));
        }
        double total = 0;
        foreach (MediaInfoSection section in _sections)
            if (IsForcedOpen(section) && section.HasContent)
                total += section.MeasureBody(width);
        return total;
    }

    internal bool IsForcedOpen(MediaInfoSection section) => (_forcedOpenBodies & SectionBit(section)) != 0;

    internal double CollapsedHeaders(double width) => _sections.Where(section => section.IsVisible && !section.Expanded)
        .Sum(section => section.MeasureHeader(width));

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

    internal double MeasureSideContent(double width)
    {
        if (!IsVisible) return 0;
        double height = MeasureHeaders(width, out _);
        foreach (MediaInfoSection section in _sections)
            if (section.IsVisible && section.Expanded && section.HasContent)
                height += section.MeasureBody(width);
        return height;
    }

    internal bool Horizontal
    {
        get => _horizontal;
        set
        {
            if (_horizontal == value) return;
            _horizontal = value;
            if (value && CompactTabs)
            {
                _wideClosed = 0;
                _wideFacts = OpenSection == MediaInfoSectionKind.Facts;
                foreach (var section in _sections) section.LimitBody(double.PositiveInfinity);
            }
            PresentSections();
            InvalidateMeasure();
        }
    }

    // In the Media side dock the open bodies have their own bounded viewports.
    // The collapsed headers remain reachable while an open body scrolls.
    internal void SetBottomAligned(bool value)
    {
        if (_bottomAligned == value) return;
        _bottomAligned = value;
        if (value)
        {
            foreach (StackPanel stack in _stacks) stack.Children.Clear();
            _columnCount = 0;
            foreach (ScrollViewer column in _columns) column.IsVisible = false;
            foreach (MediaInfoSection section in _sections) section.UseBodyViewport(true);
            Children.AddRange(_sections);
        }
        else
        {
            foreach (MediaInfoSection section in _sections)
            {
                Children.Remove(section);
                section.UseBodyViewport(false);
            }
            ConfigureColumns(1);
        }
        InvalidateMeasure();
    }

    internal double MeasureBottomAligned(double width, double bodyBudget, double collapsedGap)
    {
        if (_collapsedGap != collapsedGap)
        {
            _collapsedGap = collapsedGap;
            InvalidateMeasure();
        }
        var open = _sections.Where(section => section.IsVisible && section.Expanded && section.HasContent)
            .Select(section => (Section: section, Height: section.MeasureBody(width))).ToArray();
        double total = open.Sum(item => item.Height);
        double share = total > 0 ? Math.Min(1, bodyBudget / total) : 1;
        double used = 0;
        foreach (var (section, height) in open)
        {
            double limit = Math.Floor(height * share);
            section.LimitBody(limit);
            used += limit;
        }
        return MeasureHeaders(width, out _) + used;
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
        ? Math.Max(0, width - (_columnCount - 1) * WorkspaceMetrics.Space16) / _columnCount
        : width;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (CompactTabs)
        {
            bool replanDrawer = false;
            if (!Horizontal && !_inCompactLayoutMeasure && InfoVisible && !_protected && !_loading)
            {
                MediaInfoSection? open = _sections.FirstOrDefault(section => section.IsVisible && section.Expanded && section.HasContent);
                if (open != null)
                {
                    double desired = Math.Min(_compactDrawerBudget, open.MeasureBody(availableSize.Width));
                    replanDrawer = Math.Abs(desired - _compactDrawerHeight) > 0.5;
                }
            }
            // File and Facts are two views of the last column.
            if (Horizontal)
                _columnCount = Math.Max(1, _sections.Count(s => s.IsVisible && s.Kind != MediaInfoSectionKind.Facts));
            double tabRowWidth = ColumnWidth(availableSize.Width);
            double remaining = tabRowWidth;
            bool gapPending = false;
            for (int i = 0; i < _sections.Length; i++)
            {
                MediaInfoSection section = _sections[i];
                _tabWidths[i] = section.IsVisible ? section.MeasureTab(tabRowWidth) : 0;
                if (section.IsVisible)
                {
                    if (Horizontal && section.Kind != MediaInfoSectionKind.Facts) remaining = tabRowWidth;
                    else if (gapPending) remaining -= DockStageMetrics.TabGap;
                    remaining -= _tabWidths[i];
                    gapPending = true;
                }
                if (Horizontal) section.SetTagPreviewRoom(availableSize.Height - DockStageMetrics.TabHeight);
                section.Measure(new Size(tabRowWidth, availableSize.Height));
            }
            _tabSummary?.Measure(new Size(Math.Max(0, remaining), DockStageMetrics.TabHeight));
            _tabSurface!.Measure(new Size(availableSize.Width, DockStageMetrics.TabHeight));
            _drawerSurface!.Measure(availableSize);
            if (replanDrawer && _compactReplanAttempts < 3)
            {
                _compactReplanAttempts++;
                BodyMeasureChanged?.Invoke();
            }
            return availableSize;
        }
        if (_bottomAligned)
        {
            double sideHeight = _collapsedGap;
            foreach (MediaInfoSection section in _sections)
            {
                if (!section.IsVisible) continue;
                section.Measure(new Size(availableSize.Width, double.PositiveInfinity));
                sideHeight += section.DesiredSize.Height;
            }
            return new Size(availableSize.Width, sideHeight);
        }
        ConfigureColumns(Horizontal ? DockStageMetrics.InfoColumnCount(availableSize.Width, Math.Max(1, _sections.Count(section => section.IsVisible))) : 1);
        if (!Horizontal)
        {
            var ordered = _sections.OrderByDescending(section => section.Expanded);
            int index = 0;
            foreach (MediaInfoSection section in ordered)
            {
                int oldIndex = _stacks[0].Children.IndexOf(section);
                if (oldIndex != index) _stacks[0].Children.Move(oldIndex, index);
                index++;
            }
        }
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
        if (CompactTabs)
        {
            _compactReplanAttempts = 0;
            double tabHeight = Math.Min(finalSize.Height, TabStripHeight);
            double drawerHeight = finalSize.Height - tabHeight;
            _drawerSurface!.Arrange(new Rect(0, 0, finalSize.Width, drawerHeight));
            _tabSurface!.Arrange(new Rect(0, drawerHeight, finalSize.Width, tabHeight));
            double column = ColumnWidth(finalSize.Width);
            double totalWidth = _tabWidths.Sum() + DockStageMetrics.TabGap * Math.Max(0, _sections.Count(s => s.IsVisible) - 1);
            double tabScale = !Horizontal && totalWidth > finalSize.Width ? finalSize.Width / totalWidth : 1;
            double columnLeft = 0;
            double x = 0;
            bool gapPending = false;
            for (int i = 0; i < _sections.Length; i++)
            {
                var section = _sections[i];
                if (!section.IsVisible) continue;
                if (Horizontal && gapPending && section.Kind != MediaInfoSectionKind.Facts)
                {
                    columnLeft += column + WorkspaceMetrics.Space16;
                    x = 0;
                }
                else if (gapPending) x += DockStageMetrics.TabGap * tabScale;
                double length = Math.Min(_tabWidths[i] * tabScale, Math.Max(0, column - x));
                section.ArrangeTab(new Rect(x, drawerHeight, length, tabHeight), new Rect(columnLeft, 0, column, finalSize.Height));
                x += length;
                gapPending = true;
            }
            x += columnLeft;
            _tabSummary?.Arrange(new Rect(x, drawerHeight, Math.Max(0, finalSize.Width - x), tabHeight));
            return finalSize;
        }
        if (_bottomAligned)
        {
            double y = 0;
            foreach (MediaInfoSection section in _sections.Where(section => section.IsVisible && section.Expanded))
                ArrangeSection(section);
            y += _collapsedGap;
            foreach (MediaInfoSection section in _sections.Where(section => section.IsVisible && !section.Expanded))
                ArrangeSection(section);
            return finalSize;

            void ArrangeSection(MediaInfoSection section)
            {
                section.Arrange(new Rect(0, y, finalSize.Width, section.DesiredSize.Height));
                y += section.DesiredSize.Height;
            }
        }
        double width = ColumnWidth(finalSize.Width);
        double scale = LayoutHelper.GetLayoutScale(this);
        for (int index = 0; index < _columnCount; index++)
        {
            double left = index * (width + WorkspaceMetrics.Space16);
            double right = left + width;
            if (UseLayoutRounding)
            {
                left = LayoutHelper.RoundLayoutValue(left, scale);
                right = LayoutHelper.RoundLayoutValue(right, scale);
            }
            left = Math.Min(left, finalSize.Width);
            right = Math.Min(right, finalSize.Width);
            _columns[index].Arrange(new Rect(left, 0, right - left, finalSize.Height));
        }
        return finalSize;
    }
}
