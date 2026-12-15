using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace MeowChan.Desktop.WorkViews;

/// <summary>
/// R15 (Tom 06.12.): the person's own toolbar layout on top of the work view. The work view (<see cref="WorkViewPolicy"/>) stays the default
/// and the safety net: <see cref="Presence.Required"/> and <see cref="Presence.Hidden"/> actions are never offered and never moved; a state
/// that needs an action (R6) still raises it. Everything else can be put on the bar or always under "More" (⋯), pinned, ordered, and
/// labelled with icon and text or the icon alone. The pure rules are the static methods taking a <see cref="ToolbarLayoutSet"/>; the
/// profile's current set is <see cref="Current"/> (loaded and saved by the shell, which also owns the settings export).
/// </summary>
public static class ToolbarCustomization
{
    /// <summary>Priority offset of pinned actions: they leave the bar after every unpinned one (lower stays longer).</summary>
    internal const int PinnedBase = -1_000_000;

    /// <summary>Priority offset of actions the person's order lists: they stay on the bar before every action the policy ranks (policy ranks are small, positive numbers).</summary>
    internal const int ListedBase = -100_000;

    private static ToolbarLayoutSet _current = ToolbarLayoutSet.Empty;
    private static int _revision;

    /// <summary>The profile's saved layouts.</summary>
    public static ToolbarLayoutSet Current => Volatile.Read(ref _current);

    /// <summary>Counts every change of <see cref="Current"/>; page gates that cache a placement include it in their key.</summary>
    public static int Revision => Volatile.Read(ref _revision);

    /// <summary>Raised on the calling thread after <see cref="Current"/> changed; pages and the gallery apply their bars again.</summary>
    public static event Action? Changed;

    /// <summary>Writes a layout text into the profile; set by the shell (null: nothing is saved, as in tests).</summary>
    public static Func<string, Task>? Save { get; set; }

    /// <summary>Loads the saved text (profile start, settings applied or imported). Raises <see cref="Changed"/> only when something differs.</summary>
    public static void Load(string? text) => Replace(MoveArchiveHeaderLayout(ToolbarLayoutSet.Parse(text)), save: false);

    private static ToolbarLayoutSet MoveArchiveHeaderLayout(ToolbarLayoutSet layouts)
    {
        const string oldKey = "ArchiveHeaderActions", readerKey = "ReaderToolbar";
        ToolbarLayout old = layouts.For(oldKey);
        if (old.IsDefault) return layouts;
        ToolbarLayout reader = layouts.For(readerKey);
        // Only the archive actions moved. The Reader keeps its own label mode.
        return layouts.With(oldKey, ToolbarLayout.Default).With(readerKey, reader with
        {
            Order = reader.Order.Concat(old.Order).Distinct(StringComparer.Ordinal).ToArray(),
            Items = reader.Items.Concat(old.Items.Where(item => reader.Choice(item.Id) == null)).ToArray()
        });
    }

    /// <summary>Sets the layout of one bar and saves it. A default layout removes the bar's entry (the "Restore defaults" button).</summary>
    public static Task SetLayout(string barKey, ToolbarLayout layout) => Replace(Current.With(barKey, layout), save: true);

    private static Task Replace(ToolbarLayoutSet next, bool save)
    {
        bool changed = !Current.SameAs(next);
        if (changed)
        {
            Volatile.Write(ref _current, next);
            Interlocked.Increment(ref _revision);
        }
        // A second Save can retry the same choice after the profile write failed. Queue the write
        // before notifying the pages so a reentrant update cannot be overwritten by this one.
        try { return save && Save is { } saver ? saver(next.Format()) : Task.CompletedTask; }
        finally { if (changed) Changed?.Invoke(); }
    }

    // ---- The pure rules ----

    /// <summary>Whether the person may place this action: a toolbar action of the view that is neither mandatory nor left out.</summary>
    public static bool IsCustomizable(WorkViewEntry entry, WorkView view) =>
        entry.Kind == WorkViewKind.Action && entry.For(view) is not (Presence.Required or Presence.Hidden);

    /// <summary>The presence the person's choice gives an action whose work view presence is <paramref name="presence"/>.</summary>
    public static Presence Customize(ToolbarLayoutSet set, string id, Presence presence)
    {
        if (presence is Presence.Required or Presence.Hidden) return presence;
        return set.ChoiceOf(id)?.Placement switch
        {
            ToolbarPlacement.Bar => WorkViewPolicy.Rank(presence) < WorkViewPolicy.Rank(Presence.Direct) ? Presence.Direct : presence,
            ToolbarPlacement.Menu => Presence.Overflow,
            _ => presence
        };
    }

    /// <summary>The same for the profile's current set (the hook of <see cref="WorkViewPolicy.Resolve"/>).</summary>
    internal static Presence Customize(string id, Presence presence) => Customize(Current, id, presence);

    /// <summary>The action is always a menu entry by the person's choice: it does not return to the bar when there is room.</summary>
    public static bool IsForcedMenu(ToolbarLayoutSet set, string id) => set.ChoiceOf(id)?.Placement == ToolbarPlacement.Menu;

    /// <summary>
    /// The keep-visible rank of an action on a prioritized bar (lower stays on the bar longer): the person's order when the action is listed in
    /// it, else the work view's own order after the listed ones; pinned actions come before everything else.
    /// </summary>
    public static int Priority(ToolbarLayoutSet set, string id, int policyOrder) =>
        set.ChoiceOf(id) is { Pinned: true } ? PinnedBase + OrderRank(set, id, policyOrder) : OrderRank(set, id, policyOrder);

    /// <summary>The place of an action in its bar's order without the pin: the person's order, else the work view's own rank (after the listed ones).</summary>
    public static int OrderRank(ToolbarLayoutSet set, string id, int policyOrder)
    {
        int index = set.OrderIndexOf(id);
        // An action the person never ordered keeps the policy's rank exactly, so an empty layout changes nothing.
        return index >= 0 ? ListedBase + (index + 1) * 10 : policyOrder;
    }

    /// <summary>The order of an action for a surface that sorts by <c>OverflowOrder</c> (the media header's and the gallery's "More" menu).</summary>
    public static int OrderOf(string id) => CurrentOrderRank(id);

    private static int CurrentOrderRank(string id) => Current.IsEmpty ? WorkViewPolicy.Get(id).OverflowOrder
        : OrderRank(Current, id, WorkViewPolicy.Get(id).OverflowOrder);

    internal static int Priority(string id, int policyOrder) => Priority(Current, id, policyOrder);

    /// <summary>
    /// The bar's items in the person's order. <paramref name="items"/> is the current order as (id, group); an item moves only inside
    /// its own group (a line between groups never lands in the middle of one), items without an id or not named in
    /// <paramref name="order"/> keep their place. Returns the new order of the same ids.
    /// </summary>
    public static IReadOnlyList<string?> ArrangeOrder(IReadOnlyList<(string? Id, int Group)> items, IReadOnlyList<string> order)
    {
        string?[] result = items.Select(item => item.Id).ToArray();
        if (order.Count == 0) return result;
        Dictionary<string, int> rank = new(StringComparer.Ordinal);
        for (int i = 0; i < order.Count; i++) rank.TryAdd(order[i], i);
        foreach (int group in items.Select(item => item.Group).Distinct())
        {
            // The slots of this group that hold a listed item are refilled with those items sorted by the person's order.
            int[] slots = Enumerable.Range(0, items.Count)
                .Where(i => items[i].Group == group && items[i].Id is { } id && rank.ContainsKey(id)).ToArray();
            string[] sorted = slots.Select(i => items[i].Id!).OrderBy(id => rank[id]).ToArray();
            for (int i = 0; i < slots.Length; i++) result[slots[i]] = sorted[i];
        }
        return result;
    }

    /// <summary>The nearest index to <paramref name="target"/> that keeps row <paramref name="from"/> inside its own group (rows of a group are contiguous).</summary>
    public static int ClampToGroup(IReadOnlyList<int> groups, int from, int target)
    {
        if (from < 0 || from >= groups.Count) return from;
        target = Math.Clamp(target, 0, groups.Count - 1);
        while (target > from && groups[target] != groups[from]) target--;
        while (target < from && groups[target] != groups[from]) target++;
        return target;
    }

    /// <summary>Moves entry <paramref name="from"/> to <paramref name="to"/> (list editing of the dialog); out of range or equal changes nothing.</summary>
    public static List<T> Move<T>(IReadOnlyList<T> list, int from, int to)
    {
        List<T> result = list.ToList();
        if (from < 0 || from >= result.Count || to < 0 || to >= result.Count || from == to) return result;
        T item = result[from];
        result.RemoveAt(from);
        result.Insert(to, item);
        return result;
    }
}
