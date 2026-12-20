using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// The content of a quick settings popover (R7): a header with the title and the close button alone at the right edge, one row
/// per <see cref="QuickSettingField"/> (label and editor, the hint as tooltip and accessible description), a status line and a
/// link at the bottom left to the full settings page. The fields are the settings of the settings page under the same ids; the
/// surface keeps no value of its own. Every edit goes to a <see cref="QuickSettingsApplier"/> that saves it live through the
/// host, and what the configuration holds afterwards (clamped, normalised, or the old value after a failure) is shown again.
/// Tab cycles inside, Escape closes (an open drop-down closes first). The host frames it (<see cref="QuickSettingsPopover"/>).
/// <para>
/// RL1: a spec with a layout also has section headings, rows that exist only while the setting they depend on is on (indented under it,
/// the pattern of the settings page), the key of a setting's command at the right end of its row, and session rows: a switch or an
/// action of the open view (<see cref="QuickSettingsSession"/>), read again whenever the popover opens or the page says its state changed.
/// </para>
/// </summary>
internal sealed class QuickSettingsSurface : UserControl, IDisposable
{
    /// <summary>The width of the popover in device-independent pixels.</summary>
    internal const double PreferredWidth = 360;
    // The card inset sits inside the viewport, which reserves the vertical scroll track.
    internal const double CardRowWidth = PreferredWidth - 2 * WorkspaceMetrics.Space16
        - WorkspaceMetrics.VerticalScrollTrack - WorkspaceMetrics.PanelScrollGutter - 2 * WorkspaceMetrics.Space12 - 2;
    private const double ConditionalIndent = WorkspaceMetrics.Space24;
    private const double RowColumnSpacing = WorkspaceMetrics.Space8;
    private const double MinChoiceEditorWidth = 120;
    private const double DefaultNumericEditorWidth = 144;
    private const double DefaultSliderEditorWidth = 168;
    private const double MaxEditorShare = 0.60;
    private const double TabHorizontalChromeWidth = 2 * WorkspaceMetrics.Space8 + 2;
    private const double DefaultBodySize = 13;

    /// <summary>The computed editor width (in dip) and whether a long choice stacks below its label to avoid clipping.</summary>
    internal readonly record struct EditorRowSizing(double EditorWidth, bool Stacked);

    private readonly QuickSettingsSpec _spec;
    private readonly QuickSettingsHost _host;
    private readonly QuickSettingsApplier _applier;
    private readonly QuickSettingsSession? _session;
    private readonly string _name;
    private readonly TextBlock _title = new() { Classes = { "card-title" }, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _close = new();
    private readonly Button _all = new() { Classes = { "subtle" }, HorizontalAlignment = HorizontalAlignment.Left };
    // R15: the category tabs (only with a spec that has more than one) and the view card's badge and reset.
    private readonly List<(QuickSettingsTab Tab, ToggleButton Button)> _tabs = new();
    private readonly Grid _tabGrid = new() { ColumnSpacing = 4 };
    private Border? _viewBadge;
    private TextBlock? _viewBadgeText;
    private Button? _viewReset;
    private string? _activeTab;
    private readonly TextBlock _status = new() { Classes = { "workspace-error" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    // The right margin keeps the editors clear of the vertical scroll bar (typography pass: no field ran under it any more).
    private readonly StackPanel _rows = new() { Spacing = 12, Margin = new Thickness(0, 0, WorkspaceMetrics.PanelScrollGutter, 0) };
    private readonly ScrollViewer _scroll;
    private readonly List<Row> _editors = new();
    // RL1: what the layout adds to the plain list of fields.
    private readonly List<(Control Container, string WhenFieldId)> _conditionals = new();
    private readonly List<SessionRow> _sessionRows = new();
    private readonly List<(TextBlock Text, string CommandId)> _shortcuts = new();
    private readonly List<SectionRow> _sections = new();
    private readonly List<Control> _focusOrder = new();
    private readonly Dictionary<string, Control> _containers = new(StringComparer.Ordinal);
    // Read out by the screen reader when a row appears under its parent (no new text: the row's own label).
    private readonly TextBlock _announcement = new() { Classes = { "visually-hidden" }, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private string? _lastChanged;
    private bool _syncing, _keyboard, _disposed;

    // Visual: what stands in the row when it is not the editor itself (a slider with its value beside it).
    private sealed record Row(QuickSettingField Field, Control Editor, TextBlock? Label, Control? Visual = null, TextBlock? ValueText = null);
    private sealed record SessionRow(string CommandId, bool IsAction, Control Container, Control Control);
    // Heading: null for the rows above the first section. Card: the quiet surface that holds the heading and the rows; TabId: the tab that shows it.
    private sealed record SectionRow(TextBlock? Heading, List<Control> Rows, Border Card, string? TabId);

    /// <summary>An option of a combo box: its value in the configuration and the text shown (the default item template shows <see cref="ToString"/>).</summary>
    internal sealed record ChoiceItem(string Value, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed class ChoiceLabel : TextBlock
    {
        private double _wrapWidth;

        protected override Type StyleKeyOverride => typeof(TextBlock);

        protected override Size MeasureOverride(Size availableSize)
        {
            _wrapWidth = availableSize.Width;
            Size measured = base.MeasureOverride(availableSize);
            // A wrapped line can fit its glyphs while the break space still projects
            // past the edge. Reserve the actual trailing advance for that font.
            if (TextLayout.WidthIncludingTrailingWhitespace <= _wrapWidth || TextLayout.TextLines.Count < 2)
                return measured;
            double trailing = TextLayout.TextLines.Max(line => line.WidthIncludingTrailingWhitespace - line.Width);
            if (trailing <= 0 || trailing >= _wrapWidth) return measured;
            _wrapWidth -= trailing;
            Size wrapped = base.MeasureOverride(availableSize.WithWidth(_wrapWidth));
            return new Size(availableSize.Width, wrapped.Height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            base.ArrangeOverride(finalSize.WithWidth(Math.Min(finalSize.Width, _wrapWidth)));
            return finalSize;
        }
    }

    internal QuickSettingsSurface(QuickSettingsSpec spec, QuickSettingsHost host, string name = "QuickSettings", QuickSettingsApplier? applier = null,
        QuickSettingsSession? session = null)
    {
        _spec = spec ?? throw new ArgumentNullException(nameof(spec));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _session = session;
        _name = string.IsNullOrWhiteSpace(name) ? "QuickSettings" : name;
        _applier = applier ?? new QuickSettingsApplier(host.SaveAsync, host.Debounce);
        _applier.Applied += OnApplied;
        _applier.Failed += OnFailed;
        Name = _name;
        Focusable = false;
        Width = PreferredWidth;
        Padding = new Thickness(16);
        // The flyout's logical parent is its anchor, so the styles of the toolbar it opens from reach these buttons too (ReaderToolbar:
        // ":is(Button)" with an 8-dip right margin pulled the close cross 8 dip off the right edge). The surface spaces its own buttons.
        Styles.Add(new Style(selector => selector.OfType<Button>()) { Setters = { new Setter(MarginProperty, new Thickness(0)) } });
        // The same toolbar style (":is(Button)" with Height 32 and MinWidth 32) also reached the up and down buttons inside the number
        // fields: each became 32 high, so every number field stood 64 dip tall beside 32 dip combo boxes. Give them back their own size.
        Styles.Add(new Style(selector => selector.OfType<NumericUpDown>().Template().OfType<ButtonSpinner>().Template().Is<Button>())
        {
            Setters = { new Setter(HeightProperty, double.NaN), new Setter(MinWidthProperty, 0d), new Setter(MarginProperty, new Thickness(0)) }
        });
        _title.Name = _name + "Title"; _close.Name = _name + "Close"; _all.Name = _name + "All"; _status.Name = _name + "Status";
        _rows.Name = _name + "Rows";

        // Header: the title left, the close button alone at the right edge (owner rule 14.11.), 24 dip apart at least.
        Grid header = new() { ColumnDefinitions = new ColumnDefinitions("*,24,Auto"), Name = _name + "Header" };
        header.Children.Add(_title);
        header.Children.Add(_announcement);
        _announcement.Name = _name + "Announcement";
        AutomationProperties.SetLiveSetting(_announcement, AutomationLiveSetting.Polite);
        header.Children.Add(_close); Grid.SetColumn(_close, 2);
        _close.VerticalAlignment = VerticalAlignment.Center;
        Header = header;

        _scroll = new ScrollViewer
        {
            Content = _rows, Name = _name + "Body",
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        bool tabbed = _spec.Tabs is { Count: > 1 };
        Grid layout = new() { RowDefinitions = new RowDefinitions(tabbed ? "Auto,Auto,*,Auto,Auto" : "Auto,*,Auto,Auto"), RowSpacing = 12 };
        layout.Children.Add(header);
        int row = 1;
        if (tabbed)
        {
            Border bar = BuildTabBar();
            layout.Children.Add(bar); Grid.SetRow(bar, row++);
        }
        layout.Children.Add(_scroll); Grid.SetRow(_scroll, row++);
        layout.Children.Add(_status); Grid.SetRow(_status, row++);
        // A calm divider above the link to the full page: a surface edge, not a rule between rows.
        Border footer = new() { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 8, 0, 0), Child = _all, Name = _name + "Footer" };
        footer[!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.Border");
        layout.Children.Add(footer); Grid.SetRow(footer, row);
        Content = layout;
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        // The close button is the last stop of the cycle, like the footer link before it: header content first, controls next.
        KeyboardNavigation.SetTabIndex(header, 2);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);

        _close.Click += OnCloseClick;
        _all.Click += OnAllClick;
        _activeTab = _spec.Tabs?.FirstOrDefault()?.Id;
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnPointer, RoutingStrategies.Tunnel);
        Build();
        Texts.Changed += OnTextsChanged;
        SettingsConditional.RowAppeared += OnConditionalRowAppeared;
        if (_session != null) _session.Changed += RefreshSession;
    }

    /// <summary>The surface asks its host to close it (close button, Escape).</summary>
    internal event Action? CloseRequested;
    /// <summary>An action row was chosen: the host closes the popover (the focus goes to what the action opens) and then runs it; without a host handler it runs at once.</summary>
    internal event Action<Action>? ActionRequested;
    /// <summary>"All settings": the id of the setting to reveal on the settings page (the last one changed, else the first one).</summary>
    internal event Action<string?>? AllSettingsRequested;

    internal QuickSettingsSpec Spec => _spec;
    internal QuickSettingsApplier Applier => _applier;
    internal Button CloseButton => _close;
    internal Button AllSettingsButton => _all;
    internal TextBlock Title => _title;
    internal TextBlock Status => _status;
    internal Grid Header { get; }
    internal ScrollViewer Body => _scroll;
    /// <summary>The id of the tab shown now; null for a popover without tabs.</summary>
    internal string? ActiveTabId => _activeTab;
    /// <summary>The tab buttons in order (tests and smokes); empty without tabs.</summary>
    internal IReadOnlyList<(string Id, ToggleButton Button)> TabButtons => _tabs.Select(item => (item.Tab.Id, item.Button)).ToArray();
    /// <summary>The badge that counts the view filters that are on (shown only while one is); null without session counting.</summary>
    internal Border? ActiveFilterBadge => _viewBadge;
    /// <summary>The "Reset view" button of the view card; null when the page offers no reset.</summary>
    internal Button? ResetViewButton => _viewReset;

    /// <summary>Shows the tab <paramref name="tabId"/> (its sections; the others are hidden) from the top of the list; false for an unknown tab.</summary>
    internal bool SelectTab(string tabId)
    {
        if (_spec.Tabs == null || !_spec.Tabs.Any(tab => string.Equals(tab.Id, tabId, StringComparison.Ordinal))) return false;
        bool changed = !string.Equals(_activeTab, tabId, StringComparison.Ordinal);
        _activeTab = tabId;
        foreach ((QuickSettingsTab tab, ToggleButton button) in _tabs)
        {
            bool on = string.Equals(tab.Id, tabId, StringComparison.Ordinal);
            if (button.IsChecked != on) button.IsChecked = on;
        }
        UpdateSections();
        if (changed) _scroll.Offset = Vector.Zero;
        return true;
    }
    /// <summary>The editors in field order (smokes and tests).</summary>
    internal IReadOnlyList<(QuickSettingField Field, Control Editor)> Editors => _editors.Select(row => (row.Field, row.Editor)).ToArray();
    /// <summary>The last interaction was a key press (the focus ring and the way back to the opener follow it).</summary>
    internal bool KeyboardInteraction => _keyboard;

    internal Control? EditorOf(string fieldId) => _editors.FirstOrDefault(row => row.Field.Id == fieldId)?.Editor;
    /// <summary>The control of the session row of <paramref name="commandId"/> (a check box, or a button for an action); null without such a row.</summary>
    internal Control? SessionControlOf(string commandId) => _sessionRows.FirstOrDefault(row => row.CommandId == commandId)?.Control;
    /// <summary>Whether the row of the setting <paramref name="fieldId"/> is shown now (a conditional row only while its setting is on).</summary>
    internal bool IsRowShown(string fieldId) => _containers.TryGetValue(fieldId, out Control? container) && container.IsVisible;
    /// <summary>The section headings in order (tests and smokes).</summary>
    internal IReadOnlyList<TextBlock> SectionHeadings => _sections.Select(section => section.Heading).OfType<TextBlock>().ToArray();
    /// <summary>The command ids of the session rows in order, shown or not (tests).</summary>
    internal IReadOnlyList<string> SessionCommandIds => _sessionRows.Select(row => row.CommandId).ToArray();
    /// <summary>The key text shown at the right end of the row of <paramref name="commandId"/> (empty without a key).</summary>
    internal string ShortcutTextOf(string commandId) => _shortcuts.FirstOrDefault(item => item.CommandId == commandId).Text?.Text ?? string.Empty;


    /// <summary>Saves what is waiting at once (the popover closed).</summary>
    internal Task FlushAsync() => _applier.FlushAsync();

    /// <summary>Puts the keyboard focus into the first editor.</summary>
    internal bool FocusFirst(NavigationMethod method)
    {
        Control? first = _focusOrder.FirstOrDefault(editor => editor.IsEffectivelyVisible && editor.IsEffectivelyEnabled);
        return first?.Focus(method) == true;
    }

    internal void BeginInteraction(NavigationMethod method) => _keyboard = WorkspaceFocusInput.IsKeyboard(method);

    /// <summary>Shows what the configuration holds now in every editor, without saving anything.</summary>
    internal void SyncFromConfig()
    {
        Config config = _host.CurrentConfig();
        _syncing = true;
        try
        {
            foreach (Row row in _editors) Show(row, config);
            foreach ((Control container, string whenFieldId) in _conditionals)
                SettingsConditional.SetWhen(container, _editors.FirstOrDefault(row => row.Field.Id == whenFieldId) is { } parent
                    && bool.TryParse(parent.Field.Read(config), out bool on) && on);
        }
        finally { _syncing = false; }
        RefreshShortcuts();
        RefreshSession();
    }

    /// <summary>Reads the session rows again: shown (the page offers the command), on or off, enabled, with the reason in the tip while it cannot run.</summary>
    internal void RefreshSession()
    {
        if (_disposed) return;
        IReadOnlyList<QuickSettingsSessionItem> items = _session?.Items() ?? Array.Empty<QuickSettingsSessionItem>();
        bool syncing = _syncing;
        _syncing = true;
        try
        {
            foreach (SessionRow row in _sessionRows)
            {
                QuickSettingsSessionItem? item = items.FirstOrDefault(candidate => candidate.CommandId == row.CommandId);
                row.Container.IsVisible = item != null;
                if (item == null) continue;
                bool enabled = item.IsEnabled();
                string tip = CommandBindings.Tooltip(row.CommandId, enabled ? null : item.Note?.Invoke());
                if (row.Control is CheckBox box)
                {
                    bool on = item.IsChecked?.Invoke() == true;
                    if (box.IsChecked != on) box.IsChecked = on;
                }
                row.Control.IsEnabled = enabled;
                ToolTip.SetTip(row.Control, tip);
                ToolTip.SetShowOnDisabled(row.Control, true);
                AutomationProperties.SetHelpText(row.Control, tip);
            }
        }
        finally { _syncing = syncing; }
        RefreshShortcuts();
        UpdateSections();
    }

    // The key of a row's command at its right end; read again with every look, so a rebound key shows.
    private void RefreshShortcuts()
    {
        foreach ((TextBlock text, string commandId) in _shortcuts)
        {
            string? shortcut = CommandCatalog.ShortcutDisplay(commandId);
            string value = shortcut ?? string.Empty;
            if (text.Text != value) text.Text = value;
            text.IsVisible = value.Length > 0;
        }
    }

    // A card (with its heading) stands only for the tab that is shown and only over rows that are shown.
    private void UpdateSections()
    {
        foreach (SectionRow section in _sections)
        {
            bool show = (_activeTab == null || section.TabId == null || string.Equals(section.TabId, _activeTab, StringComparison.Ordinal))
                && section.Rows.Any(row => row.IsVisible);
            section.Card.IsVisible = show;
            if (section.Heading != null) section.Heading.IsVisible = show;
        }
        int active = _session?.ActiveCount?.Invoke() ?? 0;
        if (_viewBadge != null && _viewBadgeText != null)
        {
            _viewBadge.IsVisible = active > 0;
            if (active > 0) _viewBadgeText.Text = Texts.T("quicksettings.reader.activeFilters", active.ToString(CultureInfo.CurrentCulture));
        }
        if (_viewReset != null) _viewReset.IsVisible = active > 0 && _session?.Reset != null;
    }

    private Border BuildTabBar()
    {
        _tabGrid.Name = _name + "Tabs";
        _tabGrid.AddHandler(KeyDownEvent, OnTabKey, RoutingStrategies.Bubble);
        Border bar = new() { Padding = new Thickness(4), Child = _tabGrid, Name = _name + "TabBar" };
        bar[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Hover");
        bar[!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Card");
        return bar;
    }

    // The tab buttons are rebuilt with the texts (a language change); the bar itself stays.
    private void BuildTabs()
    {
        foreach ((QuickSettingsTab _, ToggleButton old) in _tabs) old.Click -= OnTabClick;
        _tabs.Clear();
        _tabGrid.Children.Clear();
        _tabGrid.ColumnDefinitions.Clear();
        if (_spec.Tabs is not { Count: > 1 } tabs) return;
        if (_activeTab == null || !tabs.Any(tab => tab.Id == _activeTab)) _activeTab = tabs[0].Id;
        foreach (QuickSettingsTab tab in tabs)
        {
            string title = Texts.T(tab.TitleKey);
            ToggleButton button = new()
            {
                Content = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center },
                Name = _name + "Tab" + PascalCase(tab.Id), Classes = { "segment" }, Tag = tab.Id,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(8, 4), IsChecked = tab.Id == _activeTab
            };
            button[!CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control");
            AutomationProperties.SetName(button, title);
            button.Click += OnTabClick;
            // Width follows the measured title plus button chrome so long translations (such as Portuguese or French) fit without clipping.
            double weight = Math.Max(1, MeasureTextWidth(title) + TabHorizontalChromeWidth);
            _tabGrid.ColumnDefinitions.Add(new ColumnDefinition(weight, GridUnitType.Star));
            _tabGrid.Children.Add(button); Grid.SetColumn(button, _tabs.Count);
            _tabs.Add((tab, button));
        }
    }

    private void OnTabClick(object? sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { Tag: string id }) SelectTab(id);
    }

    // Left and Right move between the tabs (the focus follows, so the next key press goes on from there).
    private void OnTabKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right) || _tabs.Count < 2) return;
        int index = _tabs.FindIndex(item => item.Tab.Id == _activeTab);
        if (index < 0) return;
        bool right = (e.Key == Key.Right) == (FlowDirection != FlowDirection.RightToLeft);
        int next = Math.Clamp(index + (right ? 1 : -1), 0, _tabs.Count - 1);
        e.Handled = true;
        if (next == index) return;
        SelectTab(_tabs[next].Tab.Id);
        _tabs[next].Button.Focus(NavigationMethod.Directional);
    }

    private void OnResetViewClick(object? sender, RoutedEventArgs e)
    {
        if (_disposed) return;
        _session?.Reset?.Invoke();
        RefreshSession();
    }

    private void OnConditionalRowAppeared(Control row)
    {
        if (_disposed || !_conditionals.Any(item => ReferenceEquals(item.Container, row))) return;
        _announcement.Text = SettingsConditional.LabelOf(row);
    }

    private void Build()
    {
        if (_viewReset != null) _viewReset.Click -= OnResetViewClick;
        _rows.Children.Clear();
        _editors.Clear();
        _conditionals.Clear(); _sessionRows.Clear(); _shortcuts.Clear(); _sections.Clear(); _focusOrder.Clear(); _containers.Clear();
        _viewBadge = null; _viewBadgeText = null; _viewReset = null;
        BuildTabs();
        _announcement.Text = string.Empty;
        _title.Text = Texts.T(_spec.TitleKey);
        string close = Texts.T("quicksettings.close");
        WorkspaceIcons.MakeSquare(_close, WorkspaceIcons.Close, close, Texts.T("quicksettings.close.tip"));
        _all.Content = Texts.T(_spec.AllSettingsKey);
        string allTip = Texts.T("quicksettings.all.tip");
        ToolTip.SetTip(_all, allTip);
        AutomationProperties.SetHelpText(_all, allTip);
        AutomationProperties.SetName(this, _title.Text);
        Config config = _host.CurrentConfig();
        SectionRow? section = null;
        List<(SectionRow Section, Grid RowGrid, bool Indented, double EditorWidth, double LabelWordWidth)> alignedSideBySide = new();
        foreach (QuickSettingsEntry entry in _spec.Layout ?? _spec.Fields.Select(field => (QuickSettingsEntry)new QuickSettingsFieldEntry(field)).ToArray())
        {
            Control container;
            if (entry is QuickSettingsSection heading)
            {
                TextBlock text = new()
                {
                    Text = Texts.T(heading.TitleKey), Classes = { "workspace-meta" }, FontWeight = FontWeight.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center, Name = _name + "Section" + _sections.Count(item => item.Heading != null)
                };
                AutomationProperties.SetHeadingLevel(text, 2);
                section = NewCard(text, heading.TabId ?? _spec.Tabs?.FirstOrDefault()?.Id);
                continue;
            }
            // Rows above the first section (the colour scheme) stand in a card of their own, on the first tab.
            SectionRow target = section ??= NewCard(null, _spec.Tabs?.FirstOrDefault()?.Id);
            switch (entry)
            {
                case QuickSettingsFieldEntry setting:
                {
                    Row row = BuildRow(setting.Field);
                    _editors.Add(row);
                    _focusOrder.Add(row.Editor);
                    bool indented = setting.WhenFieldId != null;
                    container = RowLayout(row, setting.ShortcutCommandId, indented, config, out Grid? sideBySideGrid, out double editorWidth, out double labelWordWidth);
                    if (sideBySideGrid != null) alignedSideBySide.Add((target, sideBySideGrid, indented, editorWidth, labelWordWidth));
                    _containers[setting.Field.Id] = container;
                    if (indented)
                    {
                        container.Classes.Add(SettingsConditional.RowClass);
                        container.Margin = new Thickness(24, 0, 0, 0); // the settings page indents a conditional row by 24 too
                        _conditionals.Add((container, setting.WhenFieldId!));
                    }
                    break;
                }
                case QuickSettingsSessionEntry session:
                {
                    (container, SessionRow sessionRow) = BuildSessionRow(session);
                    if (!session.IsAction && _viewBadge == null && target.Heading != null) AddViewControls(target);
                    _sessionRows.Add(sessionRow);
                    _focusOrder.Add(sessionRow.Control);
                    break;
                }
                default: throw new NotSupportedException("Quick settings entry " + entry.GetType().Name + " has no row.");
            }
            target.Rows.Add(container);
            ((StackPanel)target.Card.Child!).Children.Add(container);
        }
        AlignSectionEditors(alignedSideBySide);
        SyncFromConfig();
    }

    // A section is a calm card (a surface, not a line): the heading above its rows, the rows 8 apart.
    private SectionRow NewCard(TextBlock? heading, string? tabId)
    {
        StackPanel body = new() { Spacing = 8 };
        Border card = new() { BorderThickness = new Thickness(1), Padding = new Thickness(12, 8), Child = body };
        card[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Card");
        card[!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.Border");
        card[!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Card");
        if (heading != null)
        {
            Grid head = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8, Name = heading.Name + "Head" };
            head.Children.Add(heading);
            body.Children.Add(head);
        }
        SectionRow row = new(heading, new List<Control>(), card, tabId);
        _sections.Add(row);
        _rows.Children.Add(card);
        return row;
    }

    // The card of the session's view switches also counts the filters that are on and resets them in one click.
    private void AddViewControls(SectionRow section)
    {
        if (section.Card.Child is not StackPanel { Children.Count: > 0 } panel || panel.Children[0] is not Grid head) return;
        _viewBadgeText = new TextBlock { Classes = { "workspace-meta", "tnum" }, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap };
        _viewBadge = new Border { Padding = new Thickness(8, 2), Child = _viewBadgeText, IsVisible = false, VerticalAlignment = VerticalAlignment.Center, Name = _name + "ActiveFilters" };
        _viewBadge[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.AccentSurface");
        _viewBadge[!Border.CornerRadiusProperty] = PillRadiusExtension.ForControl();
        head.Children.Add(_viewBadge); Grid.SetColumn(_viewBadge, 1);
        if (_session?.Reset == null) return;
        string label = Texts.T("quicksettings.reader.resetView"), tip = Texts.T("quicksettings.reader.resetView.tip");
        _viewReset = new Button { Content = label, Classes = { "link" }, Name = _name + "ResetView", IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(_viewReset, label);
        AutomationProperties.SetHelpText(_viewReset, tip);
        ToolTip.SetTip(_viewReset, tip);
        _viewReset.Click += OnResetViewClick;
        head.Children.Add(_viewReset); Grid.SetColumn(_viewReset, 2);
    }

    private (Control Container, SessionRow Row) BuildSessionRow(QuickSettingsSessionEntry entry)
    {
        string label = CommandCatalog.Label(entry.CommandId);
        string name = _name + "Session" + PascalCase(entry.CommandId);
        Control control;
        if (entry.IsAction)
        {
            Button button = new() { Content = label, Classes = { "subtle" }, HorizontalAlignment = HorizontalAlignment.Left };
            button.Click += (_, _) => RunSessionAction(entry.CommandId);
            control = button;
        }
        else
        {
            CheckBox box = new() { Content = label, VerticalAlignment = VerticalAlignment.Center };
            box.IsCheckedChanged += (_, _) =>
            {
                if (_syncing || _disposed) return;
                QuickSettingsSessionItem? item = _session?.Items().FirstOrDefault(candidate => candidate.CommandId == entry.CommandId);
                if (item != null && item.IsEnabled()) item.Invoke();
                // What the page made of it (a refused switch, a state that follows later) shows once its turn is over.
                RefreshSession();
                Dispatcher.UIThread.Post(RefreshSession, DispatcherPriority.Background);
            };
            control = box;
        }
        control.Name = name;
        AutomationProperties.SetName(control, label);
        Control container = control;
        if (!entry.IsAction)
        {
            Grid grid = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 16 };
            grid.Children.Add(control);
            TextBlock shortcut = ShortcutText(entry.CommandId, name + "Shortcut");
            grid.Children.Add(shortcut); Grid.SetColumn(shortcut, 1);
            container = grid;
        }
        return (container, new SessionRow(entry.CommandId, entry.IsAction, container, control));
    }

    private void RunSessionAction(string commandId)
    {
        QuickSettingsSessionItem? item = _session?.Items().FirstOrDefault(candidate => candidate.CommandId == commandId);
        if (item == null || !item.IsEnabled()) return;
        if (ActionRequested is { } handler) handler(item.Invoke);
        else item.Invoke();
    }

    private TextBlock ShortcutText(string commandId, string name)
    {
        TextBlock text = new() { Classes = { "workspace-meta" }, VerticalAlignment = VerticalAlignment.Center, Name = name, TextWrapping = TextWrapping.NoWrap };
        // The key is part of the row's accessible description (tip), not read twice as its own text.
        AutomationProperties.SetAccessibilityView(text, AccessibilityView.Raw);
        _shortcuts.Add((text, commandId));
        return text;
    }

    private static string PascalCase(string commandId) =>
        string.Concat(commandId.Split('.', '-').Where(part => part.Length > 0).Select(part => char.ToUpperInvariant(part[0]) + part[1..]));

    private Row BuildRow(QuickSettingField field)
    {
        string label = Texts.T(field.LabelKey);
        string? hint = field.HintKey == null ? null : Texts.T(field.HintKey);
        TextBlock? caption = null, valueText = null;
        Control? visual = null;
        Control editor;
        switch (field)
        {
            case QuickChoiceField choice:
            {
                ComboBox box = new()
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    // The template measures the selection in the space left by the glyph and padding.
                    // Let the row grow if the actual font or viewport differs from the preferred column sizing.
                    SelectionBoxItemTemplate = new FuncDataTemplate<ChoiceItem>((item, _) =>
                        new ChoiceLabel { Text = item?.Label, TextWrapping = TextWrapping.Wrap }),
                    ItemsSource = choice.Choices.Select(option => new ChoiceItem(option.Value, option.Label)).ToArray()
                };
                box.SelectionChanged += (_, _) => { if (box.SelectedItem is ChoiceItem item) Edited(field, item.Value); };
                editor = box;
                break;
            }
            case QuickIntegerField { AsSlider: true } number:
            {
                Slider slider = new()
                {
                    Minimum = number.Minimum, Maximum = number.Maximum, SmallChange = number.Step, LargeChange = number.Step * 10,
                    Classes = { "media-slider" }, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center
                };
                valueText = new TextBlock { Classes = { "workspace-meta", "tnum" }, VerticalAlignment = VerticalAlignment.Center, MinWidth = 40, TextAlignment = TextAlignment.Right };
                AutomationProperties.SetAccessibilityView(valueText, AccessibilityView.Raw); // the slider itself reports its value
                TextBlock shown = valueText;
                slider.ValueChanged += (_, e) =>
                {
                    int value = (int)Math.Round(e.NewValue);
                    shown.Text = SliderValueText(value);
                    if (_syncing || (int)Math.Round(e.OldValue) == value) return; // a drag raises fractions of the same step
                    Edited(field, value.ToString(CultureInfo.InvariantCulture));
                };
                Grid host = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
                host.Children.Add(slider);
                host.Children.Add(valueText); Grid.SetColumn(valueText, 1);
                visual = host;
                editor = slider;
                break;
            }
            case QuickIntegerField number:
            {
                AccessibleNumberInput input = new()
                {
                    Minimum = number.Minimum, Maximum = number.Maximum, Increment = number.Step, FormatString = "0",
                    ParsingNumberStyle = NumberStyles.Integer, HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Center
                };
                input.ValueChanged += (_, e) =>
                {
                    if (_syncing) return;
                    if (e.NewValue is { } value) Edited(field, ((int)value).ToString(CultureInfo.InvariantCulture));
                    else Dispatcher.UIThread.Post(SyncFromConfig, DispatcherPriority.Background); // cleared: the saved value comes back
                };
                editor = input;
                break;
            }
            case QuickToggleField:
            {
                CheckBox box = new() { Content = label, VerticalAlignment = VerticalAlignment.Center };
                box.IsCheckedChanged += (_, _) => Edited(field, box.IsChecked == true ? bool.TrueString : bool.FalseString);
                editor = box;
                break;
            }
            default:
                throw new NotSupportedException("Quick setting kind " + field.Kind + " has no editor.");
        }
        editor.Name = _name + field.Id;
        AutomationProperties.SetName(editor, label);
        if (hint != null)
        {
            AutomationProperties.SetHelpText(editor, hint);
            ToolTip.SetTip(editor, hint);
        }
        if (field is not QuickToggleField)
        {
            caption = new TextBlock { Text = label, Classes = { "workspace-field-label" }, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Name = _name + field.Id + "Label" };
            if (hint != null) ToolTip.SetTip(caption, hint);
            AutomationProperties.SetLabeledBy(editor, caption);
        }
        return new Row(field, editor, caption, visual, valueText);
    }

    // A volume reads "70 %"; the percent sign is the same in every language the packs cover.
    private static string SliderValueText(int value) => value.ToString(CultureInfo.InvariantCulture) + " %";

    private double MeasureTextWidth(string text)
    {
        double size = this.TryFindResource("Workspace.Type.Body.Size", ActualThemeVariant, out object? resource) && resource is double body ? body : DefaultBodySize;
        return MeasureTextWidth(text, size, FontFamily, FlowDirection);
    }

    internal static double MeasureTextWidth(string text, double size = DefaultBodySize, FontFamily? family = null, FlowDirection direction = FlowDirection.LeftToRight)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        try
        {
            return Math.Ceiling(new FormattedText(text, Texts.Culture, direction,
                family is null ? Typeface.Default : new Typeface(family), size, null).WidthIncludingTrailingWhitespace);
        }
        catch (InvalidOperationException)
        {
            int weighted = text.Sum(character => character >= '\u2E80' ? 2 : 1);
            return Math.Ceiling(weighted * size * 0.58);
        }
    }

    internal static double LongestWordWidth(string label, Func<string, double> measureText)
    {
        if (string.IsNullOrWhiteSpace(label)) return 0;
        double widest = 0;
        foreach (string token in label.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            // East Asian scripts wrap between characters rather than only at spaces.
            bool cjkBreakable = token.Any(character => character is >= '\u3040' and <= '\u9FFF');
            double width = cjkBreakable
                ? token.Max(character => measureText(character.ToString()))
                : measureText(token);
            if (width > widest) widest = width;
        }
        return widest;
    }

    /// <summary>
    /// Computes the editor column width from the field's longest option, capped at 60 % of the row.
    /// When the longest option still needs more room (or would break a label word), the label stands above a full-width editor.
    /// </summary>
    private EditorRowSizing ComputeEditorRowSizing(QuickSettingField field, string label, bool indented,
        Func<string, double> measureText, Config? config = null)
    {
        double rowWidth = indented ? CardRowWidth - ConditionalIndent : CardRowWidth;
        double maxSideBySide = Math.Floor(rowWidth * MaxEditorShare);
        double labelWordWidth = LongestWordWidth(label, measureText);
        double needed;
        switch (field)
        {
            case QuickChoiceField choice:
            {
                double maxText = 0;
                foreach (QuickSettingChoice option in choice.Choices)
                {
                    double width = measureText(option.Label);
                    if (width > maxText) maxText = width;
                }
                if (config != null && choice.UnlistedValueLabel?.Invoke(config) is { Length: > 0 } unlisted)
                {
                    double width = measureText(unlisted);
                    if (width > maxText) maxText = width;
                }
                // Match SelectorGrid and SelectorGlyph in ComboBox.axaml. Until the theme is
                // available, give the choice its own row instead of guessing its insets.
                if (!this.TryFindResource("ComboBoxSelectorDefaultPadding", ActualThemeVariant, out var inset) || inset is not Thickness padding
                    || !this.TryFindResource("Workspace.Layout.Space.IconText", ActualThemeVariant, out var space) || space is not double gap
                    || !this.TryFindResource("Workspace.Icon.Slot.Chevron", ActualThemeVariant, out var slot) || slot is not double glyph
                    || !this.TryFindResource("Workspace.Space.12", ActualThemeVariant, out var end) || end is not double spacer)
                    return new EditorRowSizing(rowWidth, Stacked: true);
                needed = Math.Max(MinChoiceEditorWidth, Math.Ceiling(maxText + padding.Left + padding.Right + gap + glyph + spacer));
                break;
            }
            case QuickIntegerField { AsSlider: true }:
                needed = Math.Min(DefaultSliderEditorWidth, maxSideBySide);
                break;
            case QuickIntegerField:
                needed = Math.Min(DefaultNumericEditorWidth, maxSideBySide);
                break;
            default:
                needed = Math.Min(DefaultSliderEditorWidth, maxSideBySide);
                break;
        }
        bool fitsSideBySide = needed <= maxSideBySide && rowWidth - RowColumnSpacing - needed >= labelWordWidth;
        return fitsSideBySide ? new EditorRowSizing(needed, Stacked: false) : new EditorRowSizing(rowWidth, Stacked: true);
    }

    private static void AlignSectionEditors(List<(SectionRow Section, Grid RowGrid, bool Indented, double EditorWidth, double LabelWordWidth)> rows)
    {
        foreach (var group in rows.GroupBy(item => (item.Section, item.Indented)))
        {
            var items = group.ToArray();
            if (items.Length < 2) continue;
            double rowWidth = group.Key.Indented ? CardRowWidth - ConditionalIndent : CardRowWidth;
            double maxShared = items.Max(item => item.EditorWidth);
            if (items.All(item => rowWidth - RowColumnSpacing - maxShared >= item.LabelWordWidth))
                foreach (var item in items)
                    item.RowGrid.ColumnDefinitions[1].Width = new GridLength(maxShared);
        }
    }

    private Control RowLayout(Row row, string? shortcutCommandId, bool indented, Config config,
        out Grid? sideBySideGrid, out double editorWidth, out double labelWordWidth)
    {
        sideBySideGrid = null;
        editorWidth = 0;
        labelWordWidth = 0;
        if (row.Label == null)
        {
            if (shortcutCommandId == null) return row.Visual ?? row.Editor;
            // A switch with the key of its command at the right end of the row.
            Grid line = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 16 };
            line.Children.Add(row.Editor);
            TextBlock shortcut = ShortcutText(shortcutCommandId, _name + row.Field.Id + "Shortcut");
            line.Children.Add(shortcut); Grid.SetColumn(shortcut, 1);
            return line;
        }
        string labelText = row.Label.Text ?? string.Empty;
        EditorRowSizing sizing = ComputeEditorRowSizing(row.Field, labelText, indented, MeasureTextWidth, config);
        Control placed = row.Visual ?? row.Editor;
        if (sizing.Stacked)
        {
            row.Label.VerticalAlignment = VerticalAlignment.Top;
            return new StackPanel { Spacing = WorkspaceMetrics.Space4, Children = { row.Label, placed } };
        }
        Grid grid = new()
        {
            ColumnDefinitions = new ColumnDefinitions("*," + sizing.EditorWidth.ToString(CultureInfo.InvariantCulture)),
            ColumnSpacing = RowColumnSpacing
        };
        grid.Children.Add(row.Label);
        grid.Children.Add(placed); Grid.SetColumn(placed, 1);
        sideBySideGrid = grid;
        editorWidth = sizing.EditorWidth;
        labelWordWidth = LongestWordWidth(labelText, MeasureTextWidth);
        return grid;
    }

    private static void Show(Row row, Config config)
    {
        string value = row.Field.Read(config);
        switch (row.Editor)
        {
            case ComboBox box:
                ChoiceItem? selected = (box.ItemsSource as IEnumerable<ChoiceItem>)?.FirstOrDefault(item => item.Value == value);
                if (row.Field is QuickChoiceField { UnlistedValueLabel: { } label })
                    box.PlaceholderText = selected == null ? label(config) : null;
                box.SelectedItem = selected;
                break;
            case NumericUpDown input when int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number):
                if (input.Value != number) input.Value = number;
                break;
            case Slider slider when int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int level):
                if ((int)Math.Round(slider.Value) != level) slider.Value = level;
                if (row.ValueText != null) row.ValueText.Text = SliderValueText(level);
                break;
            case CheckBox box:
                box.IsChecked = bool.TryParse(value, out bool on) && on;
                break;
        }
    }

    private void Edited(QuickSettingField field, string value)
    {
        if (_syncing || _disposed) return;
        // What the configuration holds already is not an edit (the editor only moved to show it).
        if (string.Equals(field.Read(_host.CurrentConfig()), value, StringComparison.Ordinal) && _applier.PendingCount == 0) return;
        if (!_applier.Set(field, value)) return;
        _lastChanged = field.Id;
        if (_status.IsVisible) { _status.Text = string.Empty; _status.IsVisible = false; }
    }

    private void OnApplied(IReadOnlyList<string> ids)
    {
        if (_disposed) return;
        try { _host.Applied?.Invoke(ids); }
        finally { SyncFromConfig(); }
    }

    private void OnFailed(IReadOnlyList<string> ids, Exception error)
    {
        if (_disposed) return;
        _status.Text = Texts.T("quicksettings.failed", UserFacingError.Report(error, "Applying a quick setting"));
        _status.IsVisible = true;
        SyncFromConfig();
    }

    private void OnTextsChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        Build();
        if (_status.IsVisible) _status.IsVisible = false;
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    private void OnAllClick(object? sender, RoutedEventArgs e) =>
        AllSettingsRequested?.Invoke(_lastChanged ?? _spec.Fields.FirstOrDefault()?.Id);

    private void OnPointer(object? sender, PointerPressedEventArgs e) => _keyboard = false;

    private void OnKey(object? sender, KeyEventArgs e)
    {
        _keyboard = true;
        if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || e.Handled) return;
        // An open drop-down closes first; the second Escape closes the popover.
        if (_editors.Any(row => row.Editor is ComboBox { IsDropDownOpen: true })) return;
        e.Handled = true;
        CloseRequested?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Texts.Changed -= OnTextsChanged;
        SettingsConditional.RowAppeared -= OnConditionalRowAppeared;
        if (_session != null) _session.Changed -= RefreshSession;
        _applier.Applied -= OnApplied;
        _applier.Failed -= OnFailed;
        _close.Click -= OnCloseClick;
        _all.Click -= OnAllClick;
        if (_viewReset != null) _viewReset.Click -= OnResetViewClick;
        foreach ((QuickSettingsTab _, ToggleButton button) in _tabs) button.Click -= OnTabClick;
        CloseRequested = null;
        ActionRequested = null;
        AllSettingsRequested = null;
    }
}

/// <summary>
/// The popover of a quick settings surface: a flyout under its opener (the settings gear of the reader), 360 dip wide in the
/// in-window overlay look, focus in its first editor, Escape or the close button closing it, the focus returning to the opener,
/// and anything still waiting saved when it closes. It is the reusable frame: the gallery and the media page get theirs from
/// another <see cref="QuickSettingsSpec"/>, nothing else.
/// </summary>
internal sealed class QuickSettingsPopover : IDisposable
{
    private readonly Flyout _flyout = new() { Placement = PlacementMode.BottomEdgeAlignedLeft };
    private readonly QuickSettingsSurface _surface;
    private readonly Action<Control, NavigationMethod>? _restoreContentFocus;
    private Control? _anchor;
    private bool _hadFocus, _restoreFocus = true, _disposed;

    internal QuickSettingsPopover(QuickSettingsSpec spec, QuickSettingsHost host, string name = "QuickSettings",
        QuickSettingsSession? session = null, Action<Control, NavigationMethod>? restoreContentFocus = null)
    {
        _surface = new QuickSettingsSurface(spec, host, name, session: session);
        _restoreContentFocus = restoreContentFocus;
        _flyout.FlyoutPresenterClasses.Add("quick-settings");
        _flyout.Content = _surface;
        _surface.CloseRequested += Hide;
        _surface.ActionRequested += invoke =>
        {
            _restoreFocus = false; // what the action opens takes the focus
            Hide();
            invoke();
        };
        _surface.AllSettingsRequested += id =>
        {
            _restoreFocus = false; // the settings page takes the focus
            Hide();
            host.ShowAllSettings?.Invoke(id);
        };
        _surface.GotFocus += (_, _) => _hadFocus = true;
        _flyout.Opened += (_, _) =>
        {
            NavigationMethod method = _surface.KeyboardInteraction ? NavigationMethod.Tab : NavigationMethod.Pointer;
            Dispatcher.UIThread.Post(() => { if (_flyout.IsOpen) _surface.FocusFirst(method); }, DispatcherPriority.Loaded);
        };
        _flyout.Closed += OnClosed;
    }

    internal QuickSettingsSurface Surface => _surface;
    internal Flyout Flyout => _flyout;
    internal bool IsOpen => _flyout.IsOpen;

    /// <summary>Opens the popover under <paramref name="anchor"/> (a visible control); the editors show the current values.</summary>
    internal void Show(Control anchor)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        if (_disposed || _flyout.IsOpen) return;
        _anchor = anchor;
        _hadFocus = false;
        _restoreFocus = true;
        _surface.BeginInteraction(WorkspaceFocusInput.ForTransfer(anchor));
        // A small window scrolls the rows instead of cutting the popover off.
        double room = TopLevel.GetTopLevel(anchor)?.ClientSize.Height ?? 0;
        _surface.Body.MaxHeight = room > 0 ? Math.Max(160, room - 160) : double.PositiveInfinity;
        _surface.SyncFromConfig();
        _flyout.ShowAt(anchor);
    }

    internal void Hide()
    {
        if (_flyout.IsOpen) _flyout.Hide();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _ = _surface.FlushAsync();
        Control? anchor = _anchor;
        if (!_hadFocus || !_restoreFocus || _disposed || anchor is not { IsEffectivelyVisible: true }) return;
        _hadFocus = false;
        NavigationMethod method = _surface.KeyboardInteraction && WorkspaceFocusInput.Current != NavigationMethod.Pointer
            ? NavigationMethod.Tab : NavigationMethod.Pointer;
        if (_restoreContentFocus != null) _restoreContentFocus(anchor, method);
        else anchor.Focus(method);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Hide();
        _surface.Dispose();
    }
}
