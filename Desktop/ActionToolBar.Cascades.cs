using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;

namespace MeowChan.Desktop;

public sealed partial class ActionToolBar
{
    private readonly Dictionary<Control, CascadingMenu> _overflowMenus = new();

    internal void UseOverflowChoices(ComboBox choice, Func<string> title)
    {
        CascadingMenu menu = RegisterOverflowMenu(choice);
        void Present()
        {
            menu.Present(title());
            menu.SetChoices(choice.Items.OfType<string>().ToArray(), choice.SelectedIndex);
        }
        void SelectionChanged(object? sender, SelectionChangedEventArgs e) => Present();
        menu.Prepare = Present;
        menu.AttachedToVisualTree += (_, _) => choice.SelectionChanged += SelectionChanged;
        menu.DetachedFromVisualTree += (_, _) => choice.SelectionChanged -= SelectionChanged;
        menu.ChoiceSelected += index => choice.SetCurrentValue(SelectingItemsControl.SelectedIndexProperty, index);
    }

    internal CascadingMenu UseOverflowSubmenu(Control source, Func<string> title, Func<IReadOnlyList<Control>> entries,
        string? icon = null)
    {
        CascadingMenu menu = RegisterOverflowMenu(source);
        menu.Prepare = () =>
        {
            menu.Present(title(), icon);
            menu.Row.ItemsSource = entries();
        };
        menu.Row.AddHandler(MenuItem.ClickEvent, (_, e) =>
        {
            // Catalog commands handle Click themselves. Dismiss after they capture their target.
            if (e.Source is MenuItem { HasSubMenu: false } && More is { } more)
            {
                more.IsChecked = false;
                IInputElement? focus = TopLevel.GetTopLevel(more)?.FocusManager?.GetFocusedElement();
                if (more.IsEffectivelyVisible && (focus == null || focus is Visual visual && !visual.IsAttachedToVisualTree()))
                    more.Focus(WorkspaceFocusInput.ForTransfer(menu.Row));
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        return menu;
    }

    private CascadingMenu RegisterOverflowMenu(Control source)
    {
        CascadingMenu menu = new() { Name = source.Name };
        menu.Row.Name = source.Name;
        AutomationProperties.SetAutomationId(menu, AutomationProperties.GetAutomationId(source) ?? source.Name);
        menu.Bind(ToolTip.TipProperty, source.GetObservable(ToolTip.TipProperty));
        menu.Bind(AutomationProperties.HelpTextProperty, source.GetObservable(AutomationProperties.HelpTextProperty));
        menu.Bind(IsEnabledProperty, source.GetObservable(IsEffectivelyEnabledProperty));
        menu.Bind(IsVisibleProperty, source.GetObservable(IsVisibleProperty));
        menu.Row.GotFocus += (_, _) => _lastOverflowFocus = source;
        menu.SubmenuStateChanged += open => { if (!open) ResumeActionFit(); };
        _overflowMenus.Add(source, menu);
        DirectHost?.RefreshOverflow();
        return menu;
    }

    internal Control OverflowPresentation(Control source) => _overflowMenus.TryGetValue(source, out CascadingMenu? menu)
        ? menu : source;

    internal bool IsInOverflow(Control source) => OverflowHost?.Children.Contains(OverflowPresentation(source)) == true;

    private static Control OverflowFocusTarget(Control presentation) => presentation is CascadingMenu menu ? menu.Row : presentation;

    private IEnumerable<Control> OverflowFocusTargets() =>
        OverflowHost?.Children.Select(OverflowFocusTarget) ?? Enumerable.Empty<Control>();
}
