using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using MeowChan.Desktop.Controls;

namespace MeowChan.Desktop.WorkViews;

/// <summary>
/// R15: applies the person's layout of one <see cref="ActionToolBar"/> that is not a per-item decision: the order of its items, its
/// keep-visible priorities (a bar with a pin or an order is prioritized) and the label mode. The per-item placement (bar or under "More")
/// goes through <see cref="WorkViewPolicy.Resolve"/> and <see cref="WorkViewPresenter.ApplyToolBarItem(Control, WorkView, string?, bool)"/>.
/// Controls are only moved inside the same toolbar; commands, disabled reasons and shortcuts are those of the original controls.
/// </summary>
internal static class ToolbarBarPresenter
{
    /// <summary>The style class of an item whose text hides (WorkspaceStyles.axaml): the icon of an icon-and-text button stays.</summary>
    internal const string IconsOnlyClass = "bar-icons-only";

    private sealed class BarState
    {
        internal bool OriginalPrioritized;
        internal List<Control> Baseline = new();
        internal bool Reordered;
    }

    private static readonly ConditionalWeakTable<ActionToolBar, BarState> States = new();
    private sealed record LabelFallback(string Text, IDisposable? Name, IDisposable? Tip) : IDisposable
    {
        public void Dispose()
        {
            Name?.Dispose();
            Tip?.Dispose();
        }
    }

    private static readonly ConditionalWeakTable<Control, LabelFallback> LabelFallbacks = new();

    /// <summary>The layout key of a bar: its <c>Name</c> (x:Name of the control), when that is a valid key.</summary>
    internal static string? KeyOf(ActionToolBar toolbar) => ToolbarLayoutSet.IsValidKey(toolbar.Name) ? toolbar.Name : null;

    /// <summary>The ids of the bar's own order (before the person's order), for "is this the default order" and "Restore defaults".</summary>
    internal static IReadOnlyList<string> BaselineIds(ActionToolBar toolbar)
    {
        Control[] current = toolbar.Items.OfType<Control>().ToArray();
        HashSet<Control> present = current.ToHashSet();
        IEnumerable<Control> order = States.TryGetValue(toolbar, out BarState? state) && state.Reordered
            ? state.Baseline.Where(present.Contains) : current;
        return order.Where(item => ActionToolBar.GetPanelSlot(item) == ToolBarPanelSlot.None)
            .Select(item => WorkViewElement.GetId(item)).OfType<string>().ToArray();
    }

    /// <summary>Applies order, priorities and the label preference.</summary>
    internal static bool Apply(ActionToolBar toolbar)
    {
        BarState state = States.GetValue(toolbar, t => new BarState { OriginalPrioritized = t.PrioritizedOverflow });
        ToolbarLayout layout = KeyOf(toolbar) is { } key ? ToolbarCustomization.Current.For(key) : ToolbarLayout.Default;
        bool changed = false;

        bool wantPrioritized = state.OriginalPrioritized || layout.Order.Count > 0 || layout.Items.Any(item => item.Pinned);
        if (toolbar.PrioritizedOverflow != wantPrioritized) { toolbar.PrioritizedOverflow = wantPrioritized; changed = true; }

        changed |= ApplyOrder(toolbar, state, layout);
        changed |= toolbar.SetLabelLayout(layout);
        if (!toolbar.UsesLabelPlan) changed |= ApplyLabels(toolbar, layout);
        return changed;
    }

    private static bool ApplyOrder(ActionToolBar toolbar, BarState state, ToolbarLayout layout)
    {
        // The default bar (no order, never reordered) costs nothing here: no array, no list copy.
        if (!state.Reordered && layout.Order.Count == 0) return false;
        Control[] current = toolbar.Items.OfType<Control>().ToArray();
        if (current.Length != toolbar.Items.Count) return false; // a bar with a non-control entry keeps its order
        // The page may add items after the first pass; until we moved something the baseline simply follows the bar.
        if (!state.Reordered) state.Baseline = current.ToList();

        HashSet<Control> present = current.ToHashSet();
        HashSet<Control> known = state.Baseline.Where(present.Contains).ToHashSet();
        Control[] baseline = state.Baseline.Where(known.Contains).ToArray();
        string?[] ids = baseline.Select(item => WorkViewElement.GetId(item)).ToArray();
        if (ids.Where(id => id != null).GroupBy(id => id).Any(group => group.Count() > 1)) return false; // ids must name one control
        IReadOnlyList<string?> arranged = ToolbarCustomization.ArrangeOrder(
            baseline.Select(item => (ActionToolBar.GetPanelSlot(item) == ToolBarPanelSlot.None ? WorkViewElement.GetId(item) : null, ActionToolBar.GetGroup(item))).ToArray(), layout.Order);
        Dictionary<string, Control> byId = new(StringComparer.Ordinal);
        foreach (Control item in baseline) if (WorkViewElement.GetId(item) is { } id) byId[id] = item;
        Control[] wanted = new Control[baseline.Length];
        for (int i = 0; i < baseline.Length; i++) wanted[i] = arranged[i] is { } id && byId.TryGetValue(id, out Control? control) ? control : baseline[i];

        // The controls of the baseline fill their own slots in the wanted order; controls the page added later keep theirs.
        int[] slots = Enumerable.Range(0, current.Length).Where(i => known.Contains(current[i])).ToArray();
        Control[] target = current.ToArray();
        for (int i = 0; i < slots.Length; i++) target[slots[i]] = wanted[i];
        if (SameOrder(target, current)) return false;

        for (int i = 0; i < target.Length; i++)
        {
            if (ReferenceEquals(toolbar.Items[i], target[i])) continue;
            toolbar.Items.Remove(target[i]);
            toolbar.Items.Insert(i, target[i]);
        }
        state.Reordered = layout.Order.Count > 0; // without a wanted order the bar is back in its baseline order and follows later additions again
        return true;
    }

    private static bool SameOrder(IReadOnlyList<Control> a, IReadOnlyList<Control> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++) if (!ReferenceEquals(a[i], b[i])) return false;
        return true;
    }

    private static bool ApplyLabels(ActionToolBar toolbar, ToolbarLayout layout)
    {
        bool changed = false;
        foreach (Control item in toolbar.Items.OfType<Control>())
        {
            if (item is not Button || item.Classes.Contains("icon-only")) continue; // already an icon-only square (ToggleButton is a Button)
            ToolbarItemLabel label = layout.LabelFor(WorkViewElement.GetId(item));
            bool icons = label == ToolbarItemLabel.Icon && IsLabelled(item);
            if (item.Classes.Contains(IconsOnlyClass) != icons)
            {
                item.Classes.Set(IconsOnlyClass, icons);
                ActionToolBarPanel.ForgetBarWidth(item);
                changed = true;
            }
            changed |= UpdateIconOnlyName(item, icons);
        }
        return changed;
    }

    // An item with an icon in front of its text: the only kind whose text may leave (the style hides it beside the icon only).
    internal static bool IsLabelled(Control item) => item is Button button && (button.Content is IconLabel
        || button.Content is string && button.ContentTemplate != null && IconButtons.KeyOf(button) != null);

    internal static bool UpdateIconOnlyName(Control item, bool iconOnly) =>
        iconOnly && item is ContentControl content ? NameIconOnly(content) : ReleaseName(item);

    private static bool NameIconOnly(ContentControl item)
    {
        string? text = item.Content is IconLabel label ? label.Text : item.Content as string;
        if (string.IsNullOrEmpty(text)) return ReleaseName(item);
        if (LabelFallbacks.TryGetValue(item, out LabelFallback? previous) && previous.Text == text) return false;
        bool removed = ReleaseName(item);
        // The command can set the same text as this fallback, with its own local value.
        // Removing the fallback must preserve that value when the label becomes visible again.
        IDisposable? name = string.IsNullOrEmpty(AutomationProperties.GetName(item))
            ? item.SetValue(AutomationProperties.NameProperty, text, BindingPriority.Style) : null;
        IDisposable? tip = ToolTip.GetTip(item) == null
            ? item.SetValue(ToolTip.TipProperty, text, BindingPriority.Style) : null;
        if (name != null || tip != null) LabelFallbacks.GetValue(item, _ => new LabelFallback(text, name, tip));
        return removed || name != null || tip != null;
    }

    private static bool ReleaseName(Control item)
    {
        if (!LabelFallbacks.TryGetValue(item, out LabelFallback? fallback)) return false;
        LabelFallbacks.Remove(item);
        string? name = AutomationProperties.GetName(item);
        object? tip = ToolTip.GetTip(item);
        fallback.Dispose();
        return name != AutomationProperties.GetName(item) || !Equals(tip, ToolTip.GetTip(item));
    }
}
