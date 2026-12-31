using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Controls;

internal enum ViewRowKind { Switch, Segment, Chips, Combo }
internal sealed record ViewRow(string Label, ViewRowKind Kind, IReadOnlyList<LayoutMenuRow> Options, bool Stacked = false,
    string? Note = null)
{
    internal static ViewRow Switch(LayoutMenuRow option) => new(option.Label, ViewRowKind.Switch, [option]);
}

internal sealed record ViewGroup(string TitleKey, IReadOnlyList<ViewRow> Rows);
internal sealed record ViewFlyoutModel(IReadOnlyList<ViewGroup> Groups, LayoutMenuRow Reset)
{
    internal LayoutMenuRow? Find(string id) => id == Reset.Id ? Reset
        : Groups.SelectMany(group => group.Rows).SelectMany(row => row.Options).FirstOrDefault(row => row.Id == id);
}

/// <summary>Shared view controls. Refreshes update the existing editors so an edit keeps its focus.</summary>
internal sealed class ViewFlyout
{
    internal const string Icon = "sliders";
    internal const string MoreId = "view.more";
    internal static LayoutMenuRow MoreRow() => new(LayoutMenuRowKind.Action, MoreId, Texts.T(MoreId)) { IconKey = Icon };

    private readonly Func<ViewFlyoutModel> _read;
    private readonly Action<LayoutMenuRow> _apply;
    private readonly string _allKey;
    private readonly Action _all;
    private readonly List<Action<ViewRow>> _refreshRows = [];
    private readonly Dictionary<string, Control> _editors = new(StringComparer.Ordinal);
    private Button? _reset;
    private Button? _settings;
    private readonly List<TextBlock> _titles = [];
    private TextBlock? _resetReason;
    private ViewFlyoutModel? _builtModel;
    private bool _refreshing, _restoreFocus, _disposed;
    private NavigationMethod _method;
    private long _openRevision;
    private IInputElement? _focusAtOpen;

    internal ViewFlyout(string name, Func<ViewFlyoutModel> read, Action<LayoutMenuRow> apply, string allKey, Action all,
        bool aboveAnchor = false)
    {
        _read = read;
        _apply = apply;
        _allKey = allKey;
        _all = all;
        Surface = new StackPanel { Name = name, Spacing = WorkspaceMetrics.Space12 };
        KeyboardNavigation.SetTabNavigation(Surface, KeyboardNavigationMode.Cycle);
        ScrollViewer viewport = new()
        {
            Content = Surface,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Flyout = new Flyout
        {
            Content = viewport,
            Placement = aboveAnchor ? PlacementMode.TopEdgeAlignedRight : PlacementMode.BottomEdgeAlignedRight,
            VerticalOffset = aboveAnchor ? -WorkspaceMetrics.Space8 : WorkspaceMetrics.Space8
        };
        Flyout.FlyoutPresenterClasses.Add("workspace-view-flyout");
        Flyout.Popup.ShouldUseOverlayLayer = true;
        Flyout.Bind(PopupFlyoutBase.OverlayInputPassThroughElementProperty, Flyout.GetObservable(FlyoutBase.TargetProperty));
        Flyout.Opening += (_, e) =>
        {
            if (_disposed && e is System.ComponentModel.CancelEventArgs cancel)
            {
                cancel.Cancel = true;
                return;
            }
            ++_openRevision;
            _restoreFocus = true;
            _method = NavigationMethod.Tab;
            if (Flyout.Target is { } target)
            {
                _focusAtOpen = TopLevel.GetTopLevel(target)?.FocusManager?.GetFocusedElement();
                _method = WorkspaceFocusInput.ForTransfer(target);
                if (TopLevel.GetTopLevel(target) is { } root &&
                    target.TranslatePoint(new Point(0, aboveAnchor ? 0 : target.Bounds.Height), root) is { } edge)
                    viewport.MaxHeight = Math.Max(96, (aboveAnchor ? edge.Y : root.ClientSize.Height - edge.Y) - 36);
            }
            viewport.Offset = default;
            Build(_read());
        };
        Flyout.Opened += (_, _) =>
        {
            Texts.Changed += OnLanguageChanged;
            long revision = _openRevision;
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsOpen || revision != _openRevision || Flyout.Target is not { } target) return;
                TopLevel? top = TopLevel.GetTopLevel(target);
                IInputElement? focus = top?.FocusManager?.GetFocusedElement();
                if (focus is Visual focused && !ReferenceEquals(focus, _focusAtOpen) && !ReferenceEquals(focus, target)
                    && focused is not TopLevel && !OwnFocus(focused)) return;
                top?.UpdateLayout();
                Control? preferred = InitialEditor?.Invoke(target) is { } id ? EditorOf(id) : null;
                (preferred is { IsEffectivelyEnabled: true } ? preferred : TabStops().FirstOrDefault())?.Focus(_method);
            }, DispatcherPriority.Loaded);
        };
        Flyout.Closed += (_, _) =>
        {
            Texts.Changed -= OnLanguageChanged;
            ++_openRevision;
            IInputElement? focusAtOpen = _focusAtOpen;
            _focusAtOpen = null;
            if (!_restoreFocus || Flyout.Target is not { IsEffectivelyVisible: true } target) return;
            IInputElement? focus = TopLevel.GetTopLevel(target)?.FocusManager?.GetFocusedElement();
            if (focus is Control control && control is not TopLevel && control.IsAttachedToVisualTree()
                && !ReferenceEquals(focus, focusAtOpen) && !OwnFocus(control)) return;
            target.Focus(WorkspaceFocusInput.Current == NavigationMethod.Pointer ? NavigationMethod.Pointer : _method);
        };

        bool OwnFocus(Visual focused) => ReferenceEquals(focused, viewport)
            || viewport.IsVisualAncestorOf(focused) || focused.IsVisualAncestorOf(viewport);
        Surface.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None ||
                _editors.Values.OfType<ComboBox>().Any(combo => combo.IsDropDownOpen)) return;
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Hide();
            }
            else if (e.Key is Key.Up or Key.Down && e.Source is not ComboBox)
            {
                Control[] stops = TabStops().ToArray();
                if (stops.Length == 0) return;
                int current = Array.FindIndex(stops, stop => stop.IsKeyboardFocusWithin);
                int next = current < 0
                    ? (e.Key == Key.Down ? 0 : stops.Length - 1)
                    : (current + (e.Key == Key.Down ? 1 : stops.Length - 1)) % stops.Length;
                stops[next].Focus(NavigationMethod.Directional);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    internal Flyout Flyout { get; }
    internal StackPanel Surface { get; }
    internal Func<Control?, string?>? InitialEditor { get; set; }
    internal bool IsOpen => Flyout.IsOpen;
    internal void Show(Control anchor)
    {
        if (!_disposed && !IsOpen) Flyout.ShowAt(anchor);
    }
    internal void Hide() => Flyout.Hide();

    internal void Dispose()
    {
        _disposed = true;
        _restoreFocus = false;
        _focusAtOpen = null;
        Flyout.Hide();
    }
    internal ViewFlyoutModel Model => _read();
    internal Control? EditorOf(string id) => _editors.GetValueOrDefault(id);

    private IEnumerable<Control> TabStops() => _editors.Values.Distinct()
        .Where(control => control.IsEffectivelyEnabled && KeyboardNavigation.GetIsTabStop(control));

    internal void BindTrigger(Button button)
    {
        PopupToggle.BindFlyout(button, Flyout);
        button.Focusable = true;
    }

    internal static void SetTrigger(Button button, TextBlock label, double labelGap = WorkspaceMetrics.IconTextGapCompact)
    {
        IconButtons.Record(button, Icon);
        button.Content = new IconLabel(CommandBindings.ButtonIcon(Icon, 16, label, byKey: true),
            label, trailingIcon: WorkspaceIcons.CreateMenuChevron(label)) { LabelGap = labelGap };
        button.Focusable = true;
    }

    internal static ViewRow Placement(string label, LayoutMenuModel menu) => new(label, ViewRowKind.Segment,
        menu.Rows.Where(row => row.Kind == LayoutMenuRowKind.Choice).ToArray());

    internal static void LocalizeTrigger(Button button, TextBlock label, string command, string context)
    {
        label.Text = Texts.T("view.name");
        AutomationProperties.SetName(button, label.Text);
        ToolTip.SetTip(button, CommandBindings.Tooltip(command, null, label.Text, context));
    }

    internal void Refresh()
    {
        if (IsOpen) Refresh(_read());
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess()) Refresh();
        else Dispatcher.UIThread.Post(Refresh);
    }

    private void Build(ViewFlyoutModel model)
    {
        Surface.Children.Clear();
        _editors.Clear();
        _refreshRows.Clear();
        _titles.Clear();
        _builtModel = model;
        foreach (ViewGroup group in model.Groups)
        {
            StackPanel section = new();
            TextBlock title = new() { Classes = { "view-group-title" } };
            AutomationProperties.SetHeadingLevel(title, 1);
            section.Children.Add(title);
            _titles.Add(title);
            foreach (ViewRow row in group.Rows)
                section.Children.Add(BuildRow(row));
            Surface.Children.Add(section);
        }

        _reset = FooterButton(Texts.T("view.reset"), "view-reset", HorizontalAlignment.Left);
        Track(model.Reset.Id, _reset);
        AutomationProperties.SetName(_reset, Texts.T("view.reset"));
        _reset.Click += (_, _) =>
        {
            LayoutMenuRow reset = _read().Reset;
            if (!reset.Enabled) return;
            Hide();
            _apply(reset);
        };
        Button all = _settings = FooterButton(Texts.T(_allKey) + "…", "view-link", HorizontalAlignment.Right);
        Track("view.all", all);
        all.Click += (_, _) =>
        {
            _restoreFocus = false;
            Hide();
            _all();
        };
        Grid footer = new() { ColumnDefinitions = new("*,*"), Children = { _reset, all } };
        Grid.SetColumn(all, 1);
        _resetReason = Reason();
        Surface.Children.Add(new StackPanel { Children = { footer, _resetReason } });
        Refresh(model);
    }

    private void Refresh(ViewFlyoutModel model)
    {
        if (_builtModel is { } previous && !SameStructure(previous, model))
        {
            Rebuild(model, previous);
            return;
        }

        _refreshing = true;
        try
        {
            int index = 0, groupIndex = 0;
            foreach (ViewGroup group in model.Groups)
            {
                _titles[groupIndex++].Text = Texts.T(group.TitleKey);
                foreach (ViewRow row in group.Rows)
                    _refreshRows[index++](row);
            }
            SetFooterLabel(_reset!, Texts.T("view.reset"));
            SetFooterLabel(_settings!, Texts.T(_allKey) + "…");
            _reset!.IsEnabled = model.Reset.Enabled;
            ShowReason(_resetReason!, model.Reset.DisabledReason);
        }
        finally { _refreshing = false; }
    }

    private static bool SameStructure(ViewFlyoutModel previous, ViewFlyoutModel next)
        => previous.Reset.Id == next.Reset.Id && previous.Groups.Count == next.Groups.Count &&
            previous.Groups.Zip(next.Groups).All(groups => groups.First.Rows.Count == groups.Second.Rows.Count &&
                groups.First.Rows.Zip(groups.Second.Rows).All(rows =>
                    rows.First.Kind == rows.Second.Kind && rows.First.Stacked == rows.Second.Stacked &&
                    rows.First.Options.Select(option => option.Id).SequenceEqual(rows.Second.Options.Select(option => option.Id))));

    private void Rebuild(ViewFlyoutModel model, ViewFlyoutModel previous)
    {
        string? focusedId = _editors.FirstOrDefault(entry => entry.Value.IsKeyboardFocusWithin).Key;
        ViewRow? oldRow = previous.Groups.SelectMany(group => group.Rows)
            .FirstOrDefault(row => row.Options.Any(option => option.Id == focusedId));
        if (focusedId != null && EditorOf(focusedId) is ComboBox { SelectedIndex: >= 0 } combo && oldRow != null)
            focusedId = oldRow.Options[combo.SelectedIndex].Id;

        Build(model);
        if (focusedId == null) return;
        if (EditorOf(focusedId) is { IsEffectivelyEnabled: true } preferred && model.Find(focusedId)?.Enabled != false)
        {
            preferred.Focus(WorkspaceFocusInput.Current);
            return;
        }

        ViewRow? row = model.Groups.SelectMany(group => group.Rows)
            .FirstOrDefault(candidate => candidate.Options.Any(option => option.Id == focusedId));
        if (row == null && oldRow != null)
        {
            // A surviving option identifies the old row even if it moved.
            row = model.Groups.SelectMany(group => group.Rows).FirstOrDefault(candidate =>
                candidate.Options.Any(option => oldRow.Options.Any(old => old.Id == option.Id)));
            if (row == null)
            {
                int groupIndex = previous.Groups.ToList().FindIndex(group => group.Rows.Contains(oldRow));
                int rowIndex = previous.Groups[groupIndex].Rows.ToList().IndexOf(oldRow);
                if (groupIndex < model.Groups.Count && rowIndex < model.Groups[groupIndex].Rows.Count)
                    row = model.Groups[groupIndex].Rows[rowIndex];
            }
        }
        Control? fallback = row?.Options.Where(option => option.Enabled).Select(option => EditorOf(option.Id)).FirstOrDefault();
        (fallback ?? TabStops().FirstOrDefault())?.Focus(WorkspaceFocusInput.Current);
    }

    private Control BuildRow(ViewRow row)
    {
        TextBlock label = new() { Text = row.Label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        TextBlock reason = Reason();
        Control editor;
        Action<ViewRow> refresh;
        if (row.Kind == ViewRowKind.Switch)
        {
            ToggleSwitch toggle = new() { OnContent = null, OffContent = null, VerticalAlignment = VerticalAlignment.Center };
            Track(row.Options[0].Id, toggle);
            toggle.IsCheckedChanged += (_, _) => Activate(row.Options[0].Id);
            editor = toggle;
            refresh = next =>
            {
                UpdateOption(toggle, next.Options[0]);
                toggle.IsChecked = next.Options[0].Checked;
            };
        }
        else if (row.Kind == ViewRowKind.Combo)
        {
            ComboBox combo = new()
            {
                MinWidth = 120, MaxWidth = 150,
                ItemsSource = row.Options.Select(option => option.Label).ToArray()
            };
            foreach (LayoutMenuRow option in row.Options) _editors[option.Id] = combo;
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedIndex >= 0) Activate(row.Options[combo.SelectedIndex].Id);
            };
            editor = combo;
            refresh = next =>
            {
                string[] labels = next.Options.Select(option => option.Label).ToArray();
                if (combo.ItemsSource is string[] current && !current.SequenceEqual(labels))
                    combo.ItemsSource = labels;
                combo.SelectedIndex = SelectedIndex(next);
            };
        }
        else
        {
            Panel choices = row.Kind switch
            {
                ViewRowKind.Chips => new WrapPanel { ItemSpacing = 4, LineSpacing = 4 },
                _ when row.Stacked => new Grid { ColumnDefinitions = new(string.Join(",", row.Options.Select(_ => "*"))) },
                _ => new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = -DesignTokenContract.PhysicalHairlineDip(LayoutHelper.GetLayoutScale(Surface))
                }
            };
            bool segment = row.Kind == ViewRowKind.Segment;
            if (segment) SegmentOperation.Describe(choices);
            ToggleButton[] buttons = new ToggleButton[row.Options.Count];
            for (int i = 0; i < buttons.Length; i++)
            {
                LayoutMenuRow option = row.Options[i];
                ToggleButton button = new() { VerticalAlignment = VerticalAlignment.Center };
                button.Classes.Add(segment ? "segment" : "breakdown-chip");
                button.Classes.Add("view-choice");
                if (segment && i == 0) button.Classes.Add("segment-first");
                if (segment && i == buttons.Length - 1) button.Classes.Add("segment-last");
                button.Content = option.IconKey is { } icon ? CommandBindings.NamedIcon(icon) :
                    row.Stacked && segment ? new TextBlock { Text = option.Label, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center } : option.Label;
                button.Click += (_, _) => Activate(option.Id);
                Track(option.Id, button);
                if (segment) button.Margin = default;
                if (choices is Grid)
                {
                    Grid.SetColumn(button, i);
                    button.HorizontalAlignment = HorizontalAlignment.Stretch;
                }
                choices.Children.Add(button);
                buttons[i] = button;
            }
            if (segment)
            {
                choices.AddHandler(InputElement.KeyDownEvent, (_, e) =>
                {
                    if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right)) return;
                    int direction = e.Key == Key.Left ? -1 : 1;
                    int index = Array.IndexOf(buttons, e.Source as ToggleButton);
                    for (int next = index + direction; next >= 0 && next < buttons.Length; next += direction)
                    {
                        if (!buttons[next].IsEffectivelyEnabled) continue;
                        Activate(row.Options[next].Id);
                        buttons[next].Focus(NavigationMethod.Directional);
                        break;
                    }
                    e.Handled = true;
                });
            }
            editor = choices;
            refresh = next =>
            {
                int selected = SelectedIndex(next);
                int tabStop = selected >= 0 && next.Options[selected].Enabled
                    ? selected : Array.FindIndex(next.Options.ToArray(), option => option.Enabled);
                for (int i = 0; i < buttons.Length; i++)
                {
                    LayoutMenuRow option = next.Options[i];
                    UpdateOption(buttons[i], option);
                    if (option.IconKey == null)
                    {
                        if (buttons[i].Content is TextBlock text) text.Text = option.Label;
                        else buttons[i].Content = option.Label;
                    }
                    buttons[i].IsChecked = next.Options[i].Checked;
                    if (segment) KeyboardNavigation.SetIsTabStop(buttons[i], i == tabStop);
                }
            };
        }

        AutomationProperties.SetLabeledBy(editor, label);
        _refreshRows.Add(next =>
        {
            label.Text = next.Label;
            refresh(next);
            ShowReason(reason, string.Join(" ", next.Options.Select(option => option.DisabledReason)
                .Append(next.Note).OfType<string>().Distinct()));
        });

        if (row.Stacked)
            return new StackPanel { Margin = new Thickness(0, 4), Spacing = 4, Children = { label, editor, reason } };
        Grid line = new() { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8, MinHeight = 32, Children = { label, editor } };
        Grid.SetColumn(editor, 1);
        return new StackPanel { Children = { line, reason } };
    }

    private void Activate(string id)
    {
        if (_refreshing) return;
        if (_read().Find(id) is { Enabled: true } option) _apply(option);
        Refresh();
    }

    private void Track(string id, Control control)
    {
        _editors[id] = control;
        AutomationProperties.SetAutomationId(control, id);
    }

    private static void UpdateOption(Control control, LayoutMenuRow option)
    {
        control.IsEnabled = option.Enabled;
        AutomationProperties.SetName(control, option.AccessibleName ?? option.Label);
        string? tip = option.DisabledReason ?? option.Description ?? option.Hint ?? (option.IconKey != null ? option.Label : null);
        ToolTip.SetTip(control, tip);
        AutomationProperties.SetHelpText(control, tip == option.AccessibleName ? null : tip);
    }

    private static Button FooterButton(string text, string style, HorizontalAlignment alignment)
    {
        Button button = new()
        {
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
            Classes = { "bar-flat", style },
            HorizontalAlignment = alignment
        };
        AutomationProperties.SetName(button, text);
        return button;
    }

    private static void SetFooterLabel(Button button, string text)
    {
        ((TextBlock)button.Content!).Text = text;
        AutomationProperties.SetName(button, text);
    }

    private static int SelectedIndex(ViewRow row) => Array.FindIndex(row.Options.ToArray(), option => option.Checked);

    private static TextBlock Reason() => new() { TextWrapping = TextWrapping.Wrap, Classes = { "view-reason" } };

    private static void ShowReason(TextBlock reason, string? text)
    {
        reason.Text = text;
        reason.IsVisible = !string.IsNullOrEmpty(text);
    }
}
