using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls.Docking;

/// <summary>
/// One tab hosted by <see cref="BottomDockHost"/>. Its visual tree is created lazily via
/// <see cref="ContentFactory"/> on the first open, and asynchronous loads are cancelled on tab switch,
/// collapse to rail, close or visual-tree detach.
/// </summary>
internal sealed class BottomDockTab
{
    internal BottomDockTab(
        string id,
        Func<Control> contentFactory,
        string? titleKey = null,
        string? title = null,
        string? badge = null,
        bool isVisible = true,
        Action<CancellationToken>? onActivated = null,
        Func<CancellationToken, Task>? onActivatedAsync = null,
        Action? onDeactivated = null,
        Func<bool>? tryHandleEscape = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(contentFactory);
        if (string.IsNullOrWhiteSpace(titleKey) && string.IsNullOrWhiteSpace(title))
            throw new ArgumentException("A tab needs either a TitleKey or a Title.", nameof(titleKey));
        Id = id;
        ContentFactory = contentFactory;
        TitleKey = titleKey;
        Title = title;
        Badge = badge;
        IsVisible = isVisible;
        OnActivated = onActivated;
        OnActivatedAsync = onActivatedAsync;
        OnDeactivated = onDeactivated;
        TryHandleEscape = tryHandleEscape;
    }

    internal string Id { get; }
    internal Func<Control> ContentFactory { get; }
    internal string? TitleKey { get; }
    internal string? Title { get; set; }
    internal string? Badge { get; set; }
    internal bool IsVisible { get; set; }
    internal Action<CancellationToken>? OnActivated { get; }
    internal Func<CancellationToken, Task>? OnActivatedAsync { get; }
    internal Action? OnDeactivated { get; }
    internal Func<bool>? TryHandleEscape { get; }

    internal string ResolvedTitle() =>
        !string.IsNullOrWhiteSpace(TitleKey) ? Texts.T(TitleKey) : Title ?? Id;
}

/// <summary>
/// The 32 DIP tab bar and state controls of the bottom dock. Functions both as the collapsed rail
/// (tabs plus expand trigger) and as the header of the half, full and overlay states (tabs, optional
/// inline hint, rail/half/full/close actions).
/// </summary>
internal sealed class BottomDockTabStrip : Border
{
    private const string RailIconData = "M3,12.5 L13,12.5";
    private const string HalfIconData = "M2.5,3 L13.5,3 L13.5,13 L2.5,13 Z M2.5,8.5 L13.5,8.5";
    private const string FullIconData = "M2.5,3 L13.5,3 L13.5,13 L2.5,13 Z M5.5,7.5 L8,5 L10.5,7.5 M8,5 L8,11";
    private static readonly ConditionalWeakTable<Dispatcher, Dictionary<string, Geometry>> ParsedIcons = new();

    private readonly StackPanel _tabsPanel;
    private readonly TextBlock _hint;
    private readonly Button _expandButton;
    private readonly Button _railButton;
    private readonly Button _halfButton;
    private readonly Button _fullButton;
    private readonly Button _closeButton;
    private readonly List<TabSlot> _slots = new();
    private DockMode _effectiveMode = DockMode.Rail;
    private string? _activeTabId;
    private string? _hintText;

    protected override Type StyleKeyOverride => typeof(Border);

    internal BottomDockTabStrip()
    {
        Name = "BottomDockTabStrip";
        Classes.Add("bottom-dock-tab-strip");
        Height = BottomDockPlan.RailHeight;
        this[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Raised");

        _tabsPanel = new StackPanel
        {
            Name = "BottomDockTabs",
            Orientation = Orientation.Horizontal,
            Spacing = WorkspaceMetrics.Space4,
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        AutomationProperties.SetControlTypeOverride(_tabsPanel, AutomationControlType.Tab);

        _hint = new TextBlock
        {
            Name = "BottomDockHint",
            Classes = { "workspace-meta", "bottom-dock-hint" },
            VerticalAlignment = VerticalAlignment.Center,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsVisible = false
        };

        _expandButton = CreateActionButton("BottomDockExpand", WorkspaceIcons.Create(WorkspaceIcons.ChevronUp),
            () => ExpandRequested?.Invoke());
        _railButton = CreateActionButton("BottomDockRail", CreateDrawnIcon("bottom-dock-rail", RailIconData),
            () => RailRequested?.Invoke());
        _halfButton = CreateActionButton("BottomDockHalf", CreateDrawnIcon("bottom-dock-half", HalfIconData),
            () => HalfRequested?.Invoke());
        _fullButton = CreateActionButton("BottomDockFull", CreateDrawnIcon("bottom-dock-full", FullIconData),
            () => FullRequested?.Invoke());
        _closeButton = CreateActionButton("BottomDockClose", WorkspaceIcons.Create(WorkspaceIcons.Close),
            () => CloseRequested?.Invoke());

        StackPanel actions = new()
        {
            Name = "BottomDockActions",
            Orientation = Orientation.Horizontal,
            Spacing = WorkspaceMetrics.Space4,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _expandButton, _railButton, _halfButton, _fullButton, _closeButton }
        };

        Grid row = new()
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
            ColumnSpacing = WorkspaceMetrics.Space8,
            Margin = new Thickness(WorkspaceMetrics.Space8, 0, WorkspaceMetrics.Space4, 0),
            Children = { _tabsPanel, _hint, actions }
        };
        Grid.SetColumn(_hint, 1);
        Grid.SetColumn(actions, 2);
        Child = row;

        RefreshText();
        CommandBindings.ObservePresentation(this, RefreshText);
        ApplyStateVisuals();
    }

    internal event Action<string>? TabActivated;
    internal event Action? ExpandRequested;
    internal event Action? RailRequested;
    internal event Action? HalfRequested;
    internal event Action? FullRequested;
    internal event Action? CloseRequested;

    internal string? HintText
    {
        get => _hintText;
        set
        {
            if (string.Equals(_hintText, value, StringComparison.Ordinal)) return;
            _hintText = value;
            _hint.Text = value ?? string.Empty;
            UpdateHintVisibility();
        }
    }

    private bool IsBodyOpen => _effectiveMode is DockMode.Pinned or DockMode.Full or DockMode.AutoHide;

    internal void SetTabs(IReadOnlyList<BottomDockTab> tabs, string? activeTabId)
    {
        _tabsPanel.Children.Clear();
        _slots.Clear();
        _activeTabId = activeTabId;

        foreach (BottomDockTab tab in tabs)
        {
            TabSlot slot = CreateTabSlot(tab);
            _slots.Add(slot);
            _tabsPanel.Children.Add(slot.Button);
        }

        UpdateTabs();
    }

    internal void UpdateState(DockMode effectiveMode, string? activeTabId)
    {
        bool modeChanged = _effectiveMode != effectiveMode;
        if (!modeChanged && string.Equals(_activeTabId, activeTabId, StringComparison.Ordinal)) return;
        _effectiveMode = effectiveMode;
        _activeTabId = activeTabId;
        if (modeChanged)
        {
            ApplyStateVisuals();
            RefreshShortcuts();
        }
        UpdateSelection();
    }

    internal void UpdateTabs()
    {
        foreach (TabSlot slot in _slots)
        {
            BottomDockTab tab = slot.Tab;
            slot.Button.IsVisible = tab.IsVisible;
            string title = tab.ResolvedTitle();
            string badge = tab.Badge ?? string.Empty;
            slot.Title.Text = title;
            slot.Badge.Text = badge;
            slot.Badge.IsVisible = !string.IsNullOrWhiteSpace(badge);

            string accessibleName = string.IsNullOrWhiteSpace(badge) ? title : title + " · " + badge;
            AutomationProperties.SetName(slot.Button, accessibleName);
            ToolTip.SetTip(slot.Button, accessibleName);
        }
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        bool open = IsBodyOpen;
        foreach (TabSlot slot in _slots)
        {
            bool highlighted = open && slot.Tab.IsVisible && string.Equals(slot.Tab.Id, _activeTabId, StringComparison.Ordinal);
            if (slot.Indicator.IsVisible == highlighted) continue;
            slot.Indicator.IsVisible = highlighted;
            slot.Button.Classes.Set("bottom-dock-tab-active", highlighted);
            slot.Title.FontWeight = highlighted ? FontWeight.SemiBold : FontWeight.Normal;
            slot.Title[!TextBlock.ForegroundProperty] =
                new DynamicResourceExtension(highlighted ? "Workspace.Text" : "Workspace.Muted");
        }
    }

    internal void RefreshText()
    {
        string tabsLabel = Texts.T("bottomDock.tabs");
        AutomationProperties.SetName(this, Texts.T("bottomDock.name"));
        AutomationProperties.SetName(_tabsPanel, tabsLabel);
        RefreshShortcuts();
        UpdateTabs();
    }

    internal string? ShortcutContext { get; set; }

    internal void RefreshShortcuts()
    {
        string? toggleShortcut = CommandCatalog.ShortcutTooltipDisplay(BottomDockHost.ToggleCommandId, BottomDockPlatform.IsMacOS, ShortcutContext);
        string? heightShortcut = CommandCatalog.ShortcutTooltipDisplay(BottomDockHost.ToggleFullCommandId, BottomDockPlatform.IsMacOS, ShortcutContext);
        bool isFull = _effectiveMode == DockMode.Full;
        LocalizeAction(_expandButton, Texts.T("bottomDock.expand"), toggleShortcut);
        LocalizeAction(_railButton, Texts.T("bottomDock.rail"), toggleShortcut);
        LocalizeAction(_halfButton, Texts.T("bottomDock.half"), isFull ? heightShortcut : null);
        LocalizeAction(_fullButton, Texts.T("bottomDock.full"), isFull ? null : heightShortcut);
        LocalizeAction(_closeButton, Texts.T("bottomDock.close"), shortcut: null);
    }

    internal bool FocusActiveTab()
    {
        TabSlot? active = FindVisibleSlot(_activeTabId) ?? FirstVisibleSlot();
        return active != null && active.Button.IsEffectivelyVisible && active.Button.Focus();
    }

    internal bool FocusFirstAction()
    {
        foreach (Button button in new[] { _expandButton, _railButton, _halfButton, _fullButton, _closeButton })
            if (button.IsVisible && button.IsEffectivelyVisible && button.Focus()) return true;
        return false;
    }

    private void ApplyStateVisuals()
    {
        bool open = IsBodyOpen;
        bool isHalf = _effectiveMode is DockMode.Pinned or DockMode.AutoHide;
        bool isFull = _effectiveMode == DockMode.Full;

        _expandButton.IsVisible = !open;
        _railButton.IsVisible = open;
        _halfButton.IsVisible = open;
        _fullButton.IsVisible = open || ShowRailActions;
        _closeButton.IsVisible = open || ShowRailActions;

        SetActiveAction(_halfButton, isHalf);
        SetActiveAction(_fullButton, isFull);
        UpdateHintVisibility();
    }

    internal bool ShowRailActions
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            ApplyStateVisuals();
        }
    }

    private void UpdateHintVisibility() =>
        _hint.IsVisible = IsBodyOpen && !string.IsNullOrWhiteSpace(_hintText);

    private static void SetActiveAction(Button button, bool active)
    {
        button.Classes.Set("bottom-dock-action-active", active);
        if (active) button[!Button.ForegroundProperty] = new DynamicResourceExtension("Workspace.Accent");
        else button.ClearValue(Button.ForegroundProperty);
    }

    private static void LocalizeAction(Button button, string label, string? shortcut)
    {
        string tip = string.IsNullOrWhiteSpace(shortcut) ? label : label + " · " + shortcut;
        AutomationProperties.SetName(button, label);
        AutomationProperties.SetHelpText(button, tip);
        ToolTip.SetTip(button, tip);
    }

    private static Button CreateActionButton(string name, Control icon, Action onClick)
    {
        Button button = new()
        {
            Name = name,
            Classes = { "bar-flat", "icon-square", "bottom-dock-action", "tip-above" },
            Width = BottomDockPlan.RailHeight,
            Height = BottomDockPlan.RailHeight,
            Content = icon
        };
        button.Click += (_, _) => onClick();
        return button;
    }

    private TabSlot CreateTabSlot(BottomDockTab tab)
    {
        TextBlock title = new()
        {
            Name = "BottomDockTabTitle_" + tab.Id,
            Classes = { "workspace-meta" },
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        title[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.Muted");
        TextBlock badge = new()
        {
            Name = "BottomDockTabBadge_" + tab.Id,
            Classes = { "workspace-meta", "bottom-dock-tab-badge" },
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false
        };
        badge[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.Muted");

        StackPanel label = new()
        {
            Orientation = Orientation.Horizontal,
            Spacing = WorkspaceMetrics.Space8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { title, badge }
        };
        Border indicator = new()
        {
            Name = "BottomDockTabIndicator_" + tab.Id,
            Height = 2,
            IsHitTestVisible = false,
            IsVisible = false
        };
        indicator[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Accent");

        Grid layout = new()
        {
            RowDefinitions = new RowDefinitions("*,Auto"),
            Children = { label, indicator }
        };
        Grid.SetRow(indicator, 1);

        Button button = new()
        {
            Name = "BottomDockTab_" + tab.Id,
            Classes = { "bar-flat", "bottom-dock-tab", "tip-above" },
            Height = BottomDockPlan.RailHeight,
            Padding = new Thickness(WorkspaceMetrics.Space8, 0),
            VerticalAlignment = VerticalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Content = layout
        };
        AutomationProperties.SetControlTypeOverride(button, AutomationControlType.TabItem);
        button.Click += (_, _) => TabActivated?.Invoke(tab.Id);
        button.KeyDown += (_, e) => OnTabKeyDown(tab.Id, e);
        return new(tab, button, title, badge, indicator);
    }

    private void OnTabKeyDown(string tabId, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key is not (Key.Left or Key.Right or Key.Home or Key.End)) return;

        List<TabSlot> visible = VisibleSlots();
        if (visible.Count == 0) return;
        int current = visible.FindIndex(slot => string.Equals(slot.Tab.Id, tabId, StringComparison.Ordinal));
        if (current < 0) current = 0;

        int next = e.Key switch
        {
            Key.Home => 0,
            Key.End => visible.Count - 1,
            Key.Left => (current - 1 + visible.Count) % visible.Count,
            _ => (current + 1) % visible.Count
        };

        TabSlot target = visible[next];
        target.Button.Focus(NavigationMethod.Directional);
        if (IsBodyOpen && !string.Equals(target.Tab.Id, _activeTabId, StringComparison.Ordinal))
            TabActivated?.Invoke(target.Tab.Id);
        e.Handled = true;
    }

    private List<TabSlot> VisibleSlots()
    {
        List<TabSlot> visible = new(_slots.Count);
        foreach (TabSlot slot in _slots)
            if (slot.Tab.IsVisible) visible.Add(slot);
        return visible;
    }

    private TabSlot? FindVisibleSlot(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        foreach (TabSlot slot in _slots)
            if (slot.Tab.IsVisible && string.Equals(slot.Tab.Id, id, StringComparison.Ordinal)) return slot;
        return null;
    }

    private TabSlot? FirstVisibleSlot()
    {
        foreach (TabSlot slot in _slots)
            if (slot.Tab.IsVisible) return slot;
        return null;
    }

    private static Path CreateDrawnIcon(string key, string pathData)
    {
        Path icon = new()
        {
            Tag = key,
            IsHitTestVisible = false,
            Classes = { WorkspaceIcons.StyleClass }
        };
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        icon.Bind(Shape.StrokeProperty, icon.GetObservable(TextElement.ForegroundProperty));
        icon.AttachedToVisualTree += (_, _) => icon.Data ??= GeometryOf(key, pathData);
        if (icon.IsAttachedToVisualTree()) icon.Data ??= GeometryOf(key, pathData);
        return icon;
    }

    private static Geometry GeometryOf(string key, string pathData)
    {
        Dictionary<string, Geometry> cache = ParsedIcons.GetOrCreateValue(Dispatcher.CurrentDispatcher);
        if (!cache.TryGetValue(key, out Geometry? geometry))
            cache.Add(key, geometry = Geometry.Parse(pathData));
        return geometry;
    }

    private sealed record TabSlot(
        BottomDockTab Tab,
        Button Button,
        TextBlock Title,
        TextBlock Badge,
        Border Indicator);
}
