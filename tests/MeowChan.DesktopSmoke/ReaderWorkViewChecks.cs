using Avalonia.Controls;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.WorkViews;

namespace MeowChan.DesktopSmoke;

/// <summary>
/// Required items stay direct. Width-dependent actions honor the fit and placement policies.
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
            if (WorkViewElement.GetId(item) == null && ActionToolBar.IsExplicitMenuAction(item))
            {
                if (!under) throw new InvalidOperationException($"{view}: {item.Name} must stay under More: " + describe());
                continue;
            }
            if (PresenceOf(item) == Presence.Required && under)
                throw new InvalidOperationException($"{view}: Required {item.Name} moved under More: " + describe());
            bool singleArchiveMenu = Id(item) == "archive.header.reader-menu"
                && toolbar.More?.IsEffectivelyVisible != true && toolbar.DirectHost?.Children.Contains(item) == true;
            if (PresenceOf(item) == Presence.Overflow && !under && !item.GetValue(ActionToolBar.PreferOverflowProperty) && !singleArchiveMenu)
                throw new InvalidOperationException($"{view}: {item.Name} belongs under More in this view: " + describe());
        }
        Control[] racing = items.Where(item => item.IsVisible && !ActionToolBar.IsOmitted(item)
                && !ActionToolBar.IsExplicitMenuAction(item) && PresenceOf(item) is Presence.Direct)
            .OrderBy(item => WorkViewPolicy.Get(Id(item)).OverflowOrder).ToArray();
        if (toolbar.UsesLabelPlan && toolbar.DirectHost is { } inline)
        {
            var widths = toolbar.GetActionWidths(TopLevel.GetTopLevel(toolbar)!.RenderScaling);
            foreach (Control candidate in racing.Where(overflowed.Contains))
            {
                int candidateIndex = Array.IndexOf(toolbar.GeneratedItems, candidate);
                int showStep = toolbar.Steps.ToList().FindIndex(step => step.Item == candidateIndex
                    && step.Operation != ToolbarSpaceOperation.Label);
                if (showStep < 0 || !toolbar.CanBackfillStep(showStep)) continue;

                string candidateId = Id(candidate);
                string? prerequisite = WorkViewPolicy.ReaderToolbarLabels.ShowAfterLabel
                    ?.FirstOrDefault(rule => rule.Show == candidateId).Label;
                if (prerequisite != null && !inline.Children.Any(item => WorkViewElement.GetId(item) == prerequisite
                    && item.GetVisualDescendants().OfType<IconLabel>().Any(face => face.Label.IsEffectivelyVisible)))
                    continue;

                bool needsLabel = toolbar.Steps[showStep].Operation == ToolbarSpaceOperation.ShowAndLabel;
                double candidateWidth = needsLabel ? widths[candidateIndex].Text : widths[candidateIndex].Icon;
                double width = 0;
                Control? previous = null;
                foreach (Control item in toolbar.GeneratedItems)
                {
                    if (item != candidate && (!item.IsVisible || !inline.Children.Contains(item))) continue;
                    width += ActionToolBarPanel.LeadingGap(previous, item)
                        + (item == candidate ? candidateWidth : item.DesiredSize.Width);
                    previous = item;
                }
                width += ActionOverflowLayout.MenuSlot(overflowed.Length > 1, width, toolbar.MoreWidth());
                double returnRoom = Math.Max(toolbar.OverflowHysteresis,
                    needsLabel ? ToolbarLabelTiers.LabelReturnRoom : ToolbarLabelTiers.OverflowReturnRoom);
                if (width + returnRoom <= inline.Bounds.Width - 0.5)
                    throw new InvalidOperationException($"{view}: {candidate.Name} fits in the toolbar at {width} DIP: " + describe()
                        + $", slot {inline.Bounds.Width}, reserve {returnRoom}, step {toolbar.SpaceStep}, budget {toolbar.LabelBudget}, "
                        + string.Join(", ", toolbar.Steps.Select((s, i) => $"{toolbar.GeneratedItems[s.Item].Name} {s.Operation} {toolbar.StepNeeds[i + 1]}")));
            }
            if (racing.Any(item => (Id(item) is "reader.toolbar.gallery" or "reader.toolbar.read") && overflowed.Contains(item))
                && racing.Any(item => (Id(item) is "reader.toolbar.find" or "reader.toolbar.thread" or "reader.toolbar.settings")
                    && inline.Children.Contains(item)))
                throw new InvalidOperationException($"{view}: a secondary action outlasted Reader or Gallery: " + describe());
        }
        else
        {
            // These bars still keep only a ranked prefix of the direct actions.
            int firstMoved = Array.FindIndex(racing, overflowed.Contains);
            if (firstMoved >= 0 && racing.Skip(firstMoved).Any(item => !overflowed.Contains(item)))
                throw new InvalidOperationException($"{view}: {toolbar.Name} moved a more useful action into More before a less useful one: " + describe());
        }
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
