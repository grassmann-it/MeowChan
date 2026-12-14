using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;

namespace MeowChan.Desktop.Commands;

/// <summary>Resolve the target at invocation time, never when the draft/menu was created.</summary>
/// <param name="AllowInTextSelection">The command's key also runs while a read-only text (a post's body) has a selection, as long as the gesture holds
/// no Ctrl or ⌘ (those stay the selection's: copy, select all). A text field, a list's arrows and the other native inputs keep their keys.</param>
public sealed record CommandRegistration(string CommandId, Control Owner, Func<bool> IsActive,
    Func<bool> CanExecute, Action Execute, Func<string?>? DisabledReason = null, int Priority = 0,
    bool AllowInTextInput = false, bool AllowInTextSelection = false);

public sealed class CommandRouter : IDisposable
{
    private static readonly ConditionalWeakTable<Dispatcher, List<WeakReference<CommandRouter>>> Routers = new();
    private readonly Control _root;
    private readonly List<CommandRegistration> _registrations = new();
    private bool _disposed;
    public CommandRouter(Control root)
    {
        _root = root;
        List<WeakReference<CommandRouter>> routers = Routers.GetOrCreateValue(root.Dispatcher);
        routers.RemoveAll(w => !w.TryGetTarget(out _));
        routers.Add(new(this));
    }
    internal static bool HasExplicitRegistration(string id, Control context)
    {
        var top = TopLevel.GetTopLevel(context);
        return Routers.TryGetValue(context.Dispatcher, out var routers) && routers.Any(w => w.TryGetTarget(out var router) && !router._disposed &&
            router._registrations.Any(r => r.CommandId == id && TopLevel.GetTopLevel(r.Owner) == top));
    }
    /// <summary>Registers for the entire router lifetime; Dispose clears these with detachable registrations.</summary>
    public void RegisterOwned(CommandRegistration registration)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CommandCatalog.Get(registration.CommandId);
        _registrations.Add(registration);
    }

    public IDisposable Register(CommandRegistration registration)
    {
        CommandCatalog.Get(registration.CommandId);
        _registrations.Add(registration);
        return new RegistrationLease(this, registration);
    }
    public bool Route(KeyEventArgs e)
    {
        if (_disposed || e.Handled || ShortcutService.IsCapturing || e.Key is Key.Escape or Key.Tab) return false;
        if (!IsRoutingContextActive(_root, e.Source)) return false;
        var matches = ActiveRegistrations().Where(r => (!IsNativeInput(e.Source, e.Key) || r.AllowInTextInput
                || r.AllowInTextSelection && OnlyTextSelectionHoldsKey(e))
            && ShortcutService.Current.Matches(e, r.CommandId)).OrderByDescending(r => r.Priority).ToArray();
        if (matches.Length == 0) return false;
        // Matching a disabled high-priority action deliberately consumes the event.
        e.Handled = true;
        var chosen = matches[0];
        if (matches.Any(r => r.Priority == chosen.Priority && r.CommandId != chosen.CommandId)) return true;
        if (chosen.CanExecute()) chosen.Execute();
        return true;
    }
    private IEnumerable<CommandRegistration> ActiveRegistrations()
    {
        var top = TopLevel.GetTopLevel(_root);
        return _registrations.Where(r => r.Owner.IsEffectivelyVisible && ReferenceEquals(TopLevel.GetTopLevel(r.Owner), top)
            && r.IsActive());
    }

    private bool CanInvokeAvailableAction() =>
        !_disposed && !ShortcutService.IsCapturing && IsRoutingContextActive(_root, _root);

    internal IReadOnlyList<CommandRegistration> AvailableActions() => CanInvokeAvailableAction()
        ? ActiveRegistrations().GroupBy(r => r.CommandId, StringComparer.Ordinal).Select(group => group.MaxBy(r => r.Priority))
            .OfType<CommandRegistration>().Where(IsAvailable).ToArray()
        : [];

    internal bool TryExecuteAvailable(CommandRegistration approved)
    {
        if (!CanInvokeAvailableAction()) return false;
        var chosen = ActiveRegistrations().Where(r => r.CommandId == approved.CommandId).MaxBy(r => r.Priority);
        if (!ReferenceEquals(chosen, approved) || !IsAvailable(approved)) return false;
        approved.Execute();
        return true;
    }

    private static bool IsAvailable(CommandRegistration registration) =>
        registration.Owner.IsEffectivelyEnabled && registration.CanExecute();

    internal static bool IsRoutingContextActive(Control root, object? source)
    {
        if (!root.IsEffectivelyVisible || !root.IsEffectivelyEnabled) return false;
        var top = TopLevel.GetTopLevel(root);
        if (top == null) return false;
        if (top is Window window && (!window.IsActive || !window.IsEnabled)) return false;
        // Owned dialogs and native video windows have their own router. Ownership
        // alone never authorizes a background page to execute their input.
        return source is Visual visual && ReferenceEquals(TopLevel.GetTopLevel(visual), top)
            && !HasOpenPopup(top);
    }
    /// <summary>
    /// True when a context menu, a button flyout, a submenu or a combo box drop-down is open at <paramref name="root"/> or
    /// below it in the logical tree. P-091: this runs for every key and many pointer events, so it no longer walks the
    /// whole tree: the four kinds report their open state to <see cref="OpenPopups"/>, and a query checks only the few
    /// open carriers against the root. The first query for a top level seeds the set with one full walk, so a popup
    /// opened before tracking began is still found; a carrier whose owner cannot be resolved falls back to the walk.
    /// </summary>
    internal static bool HasOpenPopup(Control root)
    {
        OpenPopups.EnsureTracking();
        TopLevel? top = TopLevel.GetTopLevel(root);
        if (top == null || OpenPopups.Seed(top)) return HasOpenPopupByWalk(root);
        return OpenPopups.Any(root, out bool unresolved) || (unresolved && HasOpenPopupByWalk(root));
    }

    private static bool IsOpenCarrier(Control control) => control.ContextMenu?.IsOpen == true || control is Button { Flyout.IsOpen: true }
        || control is MenuItem { IsSubMenuOpen: true } || control is ComboBox { IsDropDownOpen: true };

    internal static bool HasOpenPopupByWalk(Control root)
    {
        OpenPopups.TreeWalks++;
        bool found = false;
        foreach (Control control in root.GetLogicalDescendants().OfType<Control>().Prepend(root))
        {
            if (!IsOpenCarrier(control)) continue;
            found = true;
            OpenPopups.Remember(control);
        }
        return found;
    }

    /// <summary>The open popup carriers of all top levels (UI thread only). Entries are re-validated at every query.</summary>
    internal static class OpenPopups
    {
        private static readonly ConditionalWeakTable<Dispatcher, List<WeakReference<AvaloniaObject>>> Open = new();
        private static readonly ConditionalWeakTable<TopLevel, object> Seeded = new();
        private static readonly object SeedMarker = new();

        /// <summary>Full logical-tree walks (diagnostics and tests): the seed per top level and unresolved fallbacks.</summary>
        internal static int TreeWalks { get; set; }
        internal static int Count => Open.TryGetValue(Dispatcher.UIThread, out var carriers) ? carriers.Count : 0;

        static OpenPopups()
        {
            MenuBase.IsOpenProperty.Changed.AddClassHandler<ContextMenu>((menu, change) => Track(menu, change.NewValue is true));
            FlyoutBase.IsOpenProperty.Changed.AddClassHandler<FlyoutBase>((flyout, change) => Track(flyout, change.NewValue is true));
            MenuItem.IsSubMenuOpenProperty.Changed.AddClassHandler<MenuItem>((item, change) => Track(item, change.NewValue is true));
            ComboBox.IsDropDownOpenProperty.Changed.AddClassHandler<ComboBox>((box, change) => Track(box, change.NewValue is true));
        }

        internal static void EnsureTracking() { }

        /// <summary>True once per top level: the caller walks the tree that time and the walk seeds the set.</summary>
        internal static bool Seed(TopLevel top)
        {
            if (Seeded.TryGetValue(top, out _)) return false;
            Seeded.AddOrUpdate(top, SeedMarker);
            return true;
        }

        private static void Track(AvaloniaObject carrier, bool open)
        {
            List<WeakReference<AvaloniaObject>> carriers = Open.GetOrCreateValue(carrier.Dispatcher);
            carriers.RemoveAll(entry => !entry.TryGetTarget(out var target) || ReferenceEquals(target, carrier));
            if (open) carriers.Add(new(carrier));
        }

        internal static void Remember(Control control)
        {
            if (control.ContextMenu is { IsOpen: true } menu) Track(menu, true);
            if (control is Button { Flyout: { IsOpen: true } flyout }) Track(flyout, true);
            if (control is MenuItem { IsSubMenuOpen: true } or ComboBox { IsDropDownOpen: true }) Track(control, true);
        }

        internal static bool Any(Control root, out bool unresolved)
        {
            unresolved = false;
            if (!Open.TryGetValue(root.Dispatcher, out var carriers)) return false;
            for (int i = carriers.Count - 1; i >= 0; i--)
            {
                if (!carriers[i].TryGetTarget(out var carrier) || !StillOpen(carrier))
                {
                    carriers.RemoveAt(i);
                    continue;
                }
                Control? owner = Owner(carrier);
                if (owner == null) { unresolved = true; continue; }
                if (ReferenceEquals(owner, root) || root.IsLogicalAncestorOf(owner)) return true;
            }
            return false;
        }

        private static bool StillOpen(AvaloniaObject carrier) => carrier switch
        {
            ContextMenu menu => menu.IsOpen,
            FlyoutBase flyout => flyout.IsOpen,
            MenuItem item => item.IsSubMenuOpen,
            ComboBox box => box.IsDropDownOpen,
            _ => false
        };

        // The control the legacy walk would have matched: the one carrying the menu or flyout, or the item/box itself.
        private static Control? Owner(AvaloniaObject carrier) => carrier switch
        {
            // An open context menu sits in a popup whose logical parent is the control that carries it.
            ContextMenu menu => menu.PlacementTarget is { } target && ReferenceEquals(target.ContextMenu, menu) ? target
                : menu.GetLogicalAncestors().OfType<Control>().FirstOrDefault(ancestor => ReferenceEquals(ancestor.ContextMenu, menu)),
            FlyoutBase flyout => flyout.Target is Button button && ReferenceEquals(button.Flyout, flyout) ? button : null,
            Control control => control,
            _ => null
        };
    }

    public static bool IsNativeInput(object? source, Key key) => IsNativeInput(source, key, textSelection: true);

    internal static bool IsNativeInputWithin(object? source, Key key, Visual owner) =>
        IsNativeInput(source, key, textSelection: true, owner);

    /// <summary>
    /// True when only a selection in a read-only text keeps the key from a command (the key is no native input otherwise) and the gesture has no Ctrl or ⌘:
    /// a bare letter such as R does nothing to a selected post text, so the reader's "Rate and tag" must not be swallowed by it (audit 16.11.2026).
    /// </summary>
    internal static bool OnlyTextSelectionHoldsKey(KeyEventArgs e) =>
        (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0
        && IsNativeInput(e.Source, e.Key) && !IsNativeInput(e.Source, e.Key, textSelection: false);

    private static bool IsNativeInput(object? source, Key key, bool textSelection, Visual? owner = null)
    {
        if (source is not Visual visual) return false;
        foreach (var v in visual.GetSelfAndVisualAncestors())
        {
            if (ReferenceEquals(v, owner)) break;
            if (PointerFocusReclaim.IsTextInput(v) || v is ScrollBar or MenuItem) return true;
            // Slider owns seek/navigation, not every possible effective gallery gesture.
            // Reserve arrows even with modifiers: this key-only policy is also used by
            // shell fallbacks and must never reinterpret a local seek as navigation.
            if (v is Slider && (key is Key.Left or Key.Right or Key.Up or Key.Down
                or Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.Enter or Key.Escape)) return true;
            if (textSelection && v is SelectableTextBlock text && text.SelectionStart != text.SelectionEnd) return true;
            if ((key is Key.Enter or Key.Space) && (v is Button or Ursa.Controls.ClosableTag or Ursa.Controls.Rating or Expander
                or InlineLinkText { IsLink: true })) return true;
            if ((key is Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown) && (v is SelectingItemsControl or DataGrid)) return true;
        }
        return false;
    }

    public void Dispose() { _disposed = true; _registrations.Clear(); }
    private sealed class RegistrationLease(CommandRouter router, CommandRegistration registration) : IDisposable
    { public void Dispose() => router._registrations.Remove(registration); }
}
