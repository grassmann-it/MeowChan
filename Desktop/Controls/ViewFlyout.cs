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
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

internal enum ViewRowKind { Switch, Segment, Chips, Combo }
internal sealed record ViewRow(string Label, ViewRowKind Kind, IReadOnlyList<LayoutMenuRow> Options, bool Stacked = false)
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
    private TextBlock? _resetReason;
    private bool _refreshing, _restoreFocus, _disposed;
    private NavigationMethod _method;

    internal ViewFlyout(string name, Func<ViewFlyoutModel> read, Action<LayoutMenuRow> apply, string allKey, Action all)
    {
        _read = read;
        _apply = apply;
        _allKey = allKey;
        _all = all;
        Surface = new StackPanel { Name = name, Spacing = 12 };
        KeyboardNavigation.SetTabNavigation(Surface, KeyboardNavigationMode.Cycle);
        ScrollViewer viewport = new()
        {
            Content = Surface,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Flyout = new Flyout { Content = viewport, Placement = PlacementMode.BottomEdgeAlignedRight, VerticalOffset = 8 };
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
            _restoreFocus = true;
            _method = NavigationMethod.Tab;
            if (Flyout.Target is { } target)
            {
                _method = WorkspaceFocusInput.ForTransfer(target);
                if (TopLevel.GetTopLevel(target) is { } root &&
                    target.TranslatePoint(new Point(0, target.Bounds.Height), root) is { } edge)
                    viewport.MaxHeight = Math.Max(96, root.ClientSize.Height - edge.Y - 36);
            }
            viewport.Offset = default;
            Build();
        };
        Flyout.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (IsOpen) _editors.Values.FirstOrDefault(control => control.IsEffectivelyEnabled)?.Focus(_method);
        }, DispatcherPriority.Loaded);
        Flyout.Closed += (_, _) =>
        {
            if (_restoreFocus && Flyout.Target is { IsEffectivelyVisible: true } target)
                target.Focus(WorkspaceFocusInput.Current == NavigationMethod.Pointer ? NavigationMethod.Pointer : _method);
        };
        Surface.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None ||
                _editors.Values.OfType<ComboBox>().Any(combo => combo.IsDropDownOpen)) return;
            e.Handled = true;
            Hide();
        }, RoutingStrategies.Tunnel);
    }

    internal Flyout Flyout { get; }
    internal StackPanel Surface { get; }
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
        Flyout.Hide();
    }
    internal ViewFlyoutModel Model => _read();
    internal Control? EditorOf(string id) => _editors.GetValueOrDefault(id);

    internal static void SetTrigger(Button button, TextBlock label)
    {
        IconButtons.Record(button, Icon);
        button.Content = new IconLabel(CommandBindings.ButtonIcon(Icon, 16, label, byKey: true),
            label, trailingIcon: WorkspaceIcons.CreateMenuChevron(label));
        button.Focusable = true;
    }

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

    private void Build()
    {
        Surface.Children.Clear();
        _editors.Clear();
        _refreshRows.Clear();
        ViewFlyoutModel model = _read();
        foreach (ViewGroup group in model.Groups)
        {
            StackPanel section = new();
            section.Children.Add(new TextBlock { Text = Texts.T(group.TitleKey), Classes = { "view-group-title" } });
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
        Button all = FooterButton(Texts.T(_allKey) + "…", "view-link", HorizontalAlignment.Right);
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
        _refreshing = true;
        try
        {
            int index = 0;
            foreach (ViewRow row in model.Groups.SelectMany(group => group.Rows))
                _refreshRows[index++](row);
            _reset!.IsEnabled = model.Reset.Enabled;
            ShowReason(_resetReason!, model.Reset.DisabledReason);
        }
        finally { _refreshing = false; }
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
            refresh = next => combo.SelectedIndex = SelectedIndex(next);
        }
        else
        {
            Panel choices = row.Kind switch
            {
                ViewRowKind.Chips => new WrapPanel { ItemSpacing = 4, LineSpacing = 4 },
                _ when row.Stacked => new Grid { ColumnDefinitions = new(string.Join(",", row.Options.Select(_ => "*"))) },
                _ => new StackPanel { Orientation = Orientation.Horizontal, Spacing = -1 }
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
                    UpdateOption(buttons[i], next.Options[i]);
                    buttons[i].IsChecked = next.Options[i].Checked;
                    if (segment) KeyboardNavigation.SetIsTabStop(buttons[i], i == tabStop);
                }
            };
        }

        AutomationProperties.SetLabeledBy(editor, label);
        _refreshRows.Add(next =>
        {
            refresh(next);
            ShowReason(reason, string.Join(" ", next.Options.Select(option => option.DisabledReason)
                .OfType<string>().Distinct()));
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
        AutomationProperties.SetName(control, option.Label);
        string? tip = option.DisabledReason ?? option.Hint ?? (option.IconKey != null ? option.Label : null);
        ToolTip.SetTip(control, tip);
        AutomationProperties.SetHelpText(control, tip);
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

    private static int SelectedIndex(ViewRow row) => Array.FindIndex(row.Options.ToArray(), option => option.Checked);

    private static TextBlock Reason() => new() { TextWrapping = TextWrapping.Wrap, Classes = { "view-reason" } };

    private static void ShowReason(TextBlock reason, string? text)
    {
        reason.Text = text;
        reason.IsVisible = !string.IsNullOrEmpty(text);
    }
}
