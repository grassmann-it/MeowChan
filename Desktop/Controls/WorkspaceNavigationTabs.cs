using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;

namespace MeowChan.Desktop.Controls;

internal sealed class WorkspaceNavigationTabs : StackPanel
{
    protected override Type StyleKeyOverride => typeof(StackPanel);
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.KeyModifiers != KeyModifiers.None
            || e.Key is not (Key.Left or Key.Right or Key.Home or Key.End)) return;
        WorkspaceNavigationTab[] tabs = Children.OfType<WorkspaceNavigationTab>()
            .Where(tab => tab.IsPageTab && tab.IsEffectivelyVisible && tab.IsEffectivelyEnabled).ToArray();
        int current = Array.FindIndex(tabs, tab => tab.IsKeyboardFocusWithin);
        if (current < 0) return;
        int next = e.Key switch
        {
            Key.Home => 0,
            Key.End => tabs.Length - 1,
            Key.Left => (current + tabs.Length - 1) % tabs.Length,
            _ => (current + 1) % tabs.Length
        };
        tabs[next].Focus(NavigationMethod.Directional);
        e.Handled = true;
    }

    private sealed class Peer(WorkspaceNavigationTabs owner) : ControlAutomationPeer(owner), ISelectionProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Tab;
        public bool CanSelectMultiple => false;
        public bool IsSelectionRequired => true;
        public IReadOnlyList<AutomationPeer> GetSelection() => owner.Children.OfType<WorkspaceNavigationTab>()
            .Where(tab => tab.IsVisible && tab.IsSelected).Select(CreatePeerForElement).ToArray();
    }
}

internal sealed class WorkspaceNavigationTab : Button
{
    private bool _isSelected;

    protected override Type StyleKeyOverride => typeof(Button);
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    // The More button represents the current tab while its actual destination sits in the menu.
    public bool IsPageTab { get; set; } = true;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            Classes.Set("selected", value);
            (ControlAutomationPeer.FromElement(this) as Peer)?.SelectionChanged(value);
        }
    }

    private sealed class Peer(WorkspaceNavigationTab owner) : ButtonAutomationPeer(owner), ISelectionItemProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() =>
            owner.IsPageTab ? AutomationControlType.TabItem : AutomationControlType.Button;

        public bool IsSelected => owner.IsSelected;
        public ISelectionProvider? SelectionContainer => GetParent() as ISelectionProvider;

        public void AddToSelection() => Select();
        public void RemoveFromSelection()
        {
            if (IsSelected) throw new InvalidOperationException("The tab bar requires an active page.");
        }

        public void Select()
        {
            EnsureEnabled();
            if (owner.IsPageTab && !IsSelected) owner.OnClick();
        }

        internal void SelectionChanged(bool selected) =>
            RaisePropertyChangedEvent(SelectionItemPatternIdentifiers.IsSelectedProperty, !selected, selected);
    }
}
