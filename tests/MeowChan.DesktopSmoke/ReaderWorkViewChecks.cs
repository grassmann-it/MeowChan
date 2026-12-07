using Avalonia.Controls;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.WorkViews;

namespace MeowChan.DesktopSmoke;

/// <summary>
/// Required items stay direct. Width moves the lowest-priority direct actions into More in their declared order.
/// </summary>
internal static class ReaderWorkViewChecks
{
    internal static void RequireOverflowFollowsPolicy(ArchivePage page, ActionToolBar toolbar, Func<string> describe)
    {
        WorkView view = page.ReaderWorkView;
        Control[] items = toolbar.Items.OfType<Control>().Where(item => item is not SidebarToggleGroup).ToArray();
        if (toolbar.Items.OfType<SidebarToggleGroup>().SingleOrDefault() is { } group
            && (toolbar.OverflowHost?.Children.Contains(group) == true
                || Ursa.Controls.ToolBar.GetOverflowMode(group) != Ursa.Controls.OverflowMode.Never))
            throw new InvalidOperationException("The sidebar group left the toolbar: " + describe());
        Control[] overflowed = items.Where(item => toolbar.IsInOverflow(item) && item.IsVisible).ToArray();
        string Id(Control item) => WorkViewElement.GetId(item)
            ?? throw new InvalidOperationException(toolbar.Name + "/" + item.Name + " has no work-view id: " + describe());
        Presence PresenceOf(Control item) => WorkViewPolicy.Resolve(Id(item), view);
        foreach (Control item in items.Where(item => item.IsVisible))
        {
            bool under = overflowed.Contains(item);
            if (ActionToolBar.IsOmitted(item))
            {
                if (under || toolbar.DirectHost?.Children.Contains(item) == true)
                    throw new InvalidOperationException($"{view}: {item.Name} is assigned to a separate menu but stayed on the toolbar: " + describe());
                continue;
            }
            if (PresenceOf(item) == Presence.Required && under)
                throw new InvalidOperationException($"{view}: Required {item.Name} moved under More: " + describe());
            bool singleArchiveMenu = Id(item) == "archive.header.reader-menu"
                && toolbar.More?.IsEffectivelyVisible != true && toolbar.DirectHost?.Children.Contains(item) == true;
            if (PresenceOf(item) == Presence.Overflow && !under && !item.GetValue(ActionToolBar.PreferOverflowProperty) && !singleArchiveMenu)
                throw new InvalidOperationException($"{view}: {item.Name} belongs under More in this view: " + describe());
        }
        // The width race: among the visible items the view keeps on the bar, the moved ones are the lowest-ranked tail.
        Control[] racing = items.Where(item => item.IsVisible && !ActionToolBar.IsOmitted(item) && PresenceOf(item) is Presence.Direct)
            .OrderBy(item => WorkViewPolicy.Get(Id(item)).OverflowOrder).ToArray();
        int firstMoved = Array.FindIndex(racing, overflowed.Contains);
        if (firstMoved >= 0 && racing.Skip(firstMoved).Any(item => !overflowed.Contains(item)))
            throw new InvalidOperationException($"{view}: {toolbar.Name} moved a more useful action into More before a less useful one: " + describe());
        if (overflowed.Length > 0 && toolbar.More?.IsEffectivelyVisible != true)
            throw new InvalidOperationException($"{view}: {toolbar.Name} has items under More but no visible More: " + describe());
    }

    /// <summary>Directly visible on the bar, or reachable under the bar's visible "More" (the view or the width moved it).</summary>
    internal static bool OnBarOrUnderMore(ArchivePage page, string name)
    {
        Control control = page.FindControl<Control>(name)!;
        if (control.IsAttachedToVisualTree() && control.IsEffectivelyVisible && control.Bounds.Width > 0) return true;
        return control.Parent is ActionToolBar toolbar && toolbar.IsInOverflow(control)
            && toolbar.More?.IsEffectivelyVisible == true;
    }
}
