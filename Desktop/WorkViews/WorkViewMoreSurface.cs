using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.WorkViews;

/// <summary>
/// The "More" (⋯) button of a page that has no <see cref="ActionToolBar"/> (Rules, Sources, Plugins). The page lists what its
/// view moved under More; this class shows the button only when something is there (R7: the accessible name announces the
/// count), builds the menu fresh on every opening and forwards each entry to the moved control, so no feature logic is copied.
/// </summary>
public static class WorkViewMoreSurface
{
    /// <summary>One entry under More: a catalog command id for label, icon and shortcut text, or none for a plain label; then
    /// <paramref name="Icon"/> is the catalog icon the moved button shows, so the entry looks like the button it stands for.</summary>
    public sealed record Entry(int Order, string? CommandId, Func<string> Label, Action Run, Func<bool> CanRun, string? Icon = null)
    {
        internal string? Id { get; init; }
        internal bool? Checked { get; init; }
    }

    /// <summary>Entries for the buttons the policy puts under More in <paramref name="view"/> (state-hidden buttons are skipped).</summary>
    public static IEnumerable<Entry> ForButtons(IEnumerable<Button> buttons, WorkView view) => ForButtons(buttons, view, null);

    internal static IEnumerable<Entry> ForButtons(IEnumerable<Button> buttons, WorkView view, Func<Button, bool>? availableWhen)
    {
        foreach (Button button in buttons)
        {
            if (WorkViewElement.GetId(button) is not { } id || !WorkViewElement.GetStateVisible(button)) continue;
            WorkViewEntry policy = WorkViewPolicy.Get(id);
            if (policy.For(view) != Presence.Overflow) continue;
            bool IsCurrent() => availableWhen?.Invoke(button) != false;
            void Run()
            {
                if (IsCurrent()) WorkViewActionStateGuard.Invoke(button);
            }
            yield return new Entry(policy.OverflowOrder, policy.CommandId, () => LabelOf(button), Run,
                () => IsCurrent() && WorkViewActionStateGuard.CanInvoke(button), IconButtons.KeyOf(button));
        }
    }

    /// <summary>
    /// The one way every page builds its "More" button: the drawn <see cref="WorkspaceIcons.More"/> icon in the icon-only square
    /// button (<see cref="WorkspaceIcons.MakeSquare"/>), the accessible <paramref name="name"/> (with the action count, R7) and the
    /// localized tooltip "More". Safe to call on every refresh, so the texts follow a language change.
    /// </summary>
    internal static void Apply(Button more, string name)
    {
        if (WorkspaceIcons.KeyOf(more.Content) != WorkspaceIcons.More)
            WorkspaceIcons.MakeSquare(more, WorkspaceIcons.More, name, Texts.T("workview.more"));
        AutomationProperties.SetName(more, name);
        ToolTip.SetTip(more, Texts.T("workview.more"));
    }

    /// <summary>Shows the button when there are entries and names it "More, n actions" (see <see cref="Apply"/>).</summary>
    public static void Configure(Button more, int count)
    {
        more.IsVisible = count > 0;
        Apply(more, Texts.Count("workview.moreCount", count));
    }

    internal static void ConfigureToggle(Button more, int count)
    {
        if (more.Focusable) PopupToggle.Prepare(more);
        Configure(more, count);
    }

    /// <summary>The menu for <paramref name="entries"/> in policy order (a disabled entry stays listed, greyed out).</summary>
    public static ContextMenu CreateMenu(IEnumerable<Entry> entries) => CreateMenu(entries, null);

    internal static ContextMenu CreateMenu(IEnumerable<Entry> entries, Button? owner)
    {
        ContextMenuBuilder builder = new ContextMenuBuilder();
        Entry[] ordered = entries.OrderBy(entry => entry.Order).ToArray();
        static string Id(Entry entry, int index) => entry.Id ?? "workview.more." + index;

        for (int index = 0; index < ordered.Length; index++)
        {
            Entry entry = ordered[index];
            bool CanRun() => (owner == null || WorkViewActionStateGuard.CanInvoke(owner)) && entry.CanRun();
            string label = entry.Label();
            if (entry.CommandId != null)
                builder.Command(entry.CommandId, entry.Run, CanRun(), label: label, availableWhen: CanRun);
            else if (entry.Checked is { } isChecked)
                builder.Check(Id(entry, index), label, isChecked, entry.Run, CanRun(), icon: entry.Icon);
            else
                builder.Item(Id(entry, index), label, entry.Run, CanRun(), availableWhen: CanRun, icon: entry.Icon);
        }
        ContextMenu menu = builder.Build()!;
        foreach (int index in Enumerable.Range(0, ordered.Length))
        {
            if (menu.Items.OfType<MenuItem>().FirstOrDefault(item => Equals(item.Tag, ordered[index].CommandId ?? Id(ordered[index], index))) is { } item)
            {
                AutomationProperties.SetName(item, ordered[index].Label());
                AutomationProperties.SetAutomationId(item, item.Tag as string);
            }
        }
        return menu;
    }

    /// <summary>Opens the menu under <paramref name="more"/>; nothing opens when no entry is left.</summary>
    public static void Open(Button more, IEnumerable<Entry> entries)
    {
        if (PopupToggle.ConsumeActivation(more)) return;
        Entry[] current = entries.ToArray();
        if (current.Length == 0) return;
        ContextMenu menu = CreateMenu(current, more);
        menu.Placement = PlacementMode.BottomEdgeAlignedRight;
        PopupToggle.Track(more, menu);
        menu.Open(more);
    }

    private static string LabelOf(Button button) =>
        AutomationProperties.GetName(button) is { Length: > 0 } name ? name : button.Content as string ?? string.Empty;
}
