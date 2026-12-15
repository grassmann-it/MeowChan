using System;
using System.Collections.Generic;
using System.Linq;

namespace MeowChan.Desktop;

/// <summary>One button of the footer for <see cref="FooterFitPlanner"/>: its width with icon and label, its width as an icon only, and where it stands now.</summary>
/// <param name="Id">The command id of the page (Settings and More have their own).</param>
/// <param name="LabelledWidth">The measured width with icon and text, before padding.</param>
/// <param name="IconWidth">The width as an icon only, before padding.</param>
/// <param name="Direct">True when the layout and the work view put the page in the footer itself.</param>
/// <param name="Available">False for a page that does not exist now (Booru without its ports): it is neither in the footer nor in More.</param>
internal sealed record FooterFitButton(string Id, double LabelledWidth, double IconWidth, bool Direct = true, bool Available = true);

/// <summary>The visible labels, pages moved to More, shared inset and width of the resulting row.</summary>
internal sealed record FooterFitResult(bool PagesIconOnly, bool SettingsIconOnly, bool DownloadsIconOnly, bool ToolsIconOnly,
    IReadOnlySet<string> MovedToMore, double Inset, double Width)
{
    /// <summary>True when more than the fixed buttons left the footer or lost their text.</summary>
    internal bool Compact => PagesIconOnly || SettingsIconOnly || DownloadsIconOnly || ToolsIconOnly || MovedToMore.Count > 0;
}

/// <summary>
/// Review of 15.11.2026, item 6; UIX-12 (Resolve-style single bottom band): every footer button shows its icon and its text
/// unless the user opts into icon-only mode. When the text does not fit, the page buttons become
/// icons (with the tooltip and the accessible name of the command) before a page moves to More, so a narrow window keeps every
/// page one click away. Pure: the window measures the widths and applies the result. The stages, each taken only while the footer
/// still does not fit:
/// The shared inset shrinks first. Then page labels go, followed by Settings, Downloads and More. Only then do
/// pages move into More, starting at the end of the footer order. Downloads always stays inline.
/// </summary>
internal static class FooterFitPlanner
{
    /// <summary>
    /// Plans the footer.
    /// </summary>
    /// <param name="available">The width the buttons may take (the window's width less padding, spacing and the view selector).</param>
    /// <param name="spacing">The spacing between two items of the footer row.</param>
    /// <param name="preferredInset">The preferred padding on each side of a button.</param>
    /// <param name="minimumInset">The padding on each side before any label is hidden to save space.</param>
    /// <param name="pages">The pages in the person's footer order, Downloads included (it is the one that never moves).</param>
    /// <param name="downloadsId">The id of Downloads in <paramref name="pages"/>.</param>
    /// <param name="settings">The Settings button.</param>
    /// <param name="more">The More button (needed only while a page is in it).</param>
    /// <param name="iconsOnly">True when the user chose Resolve-style icon-only navigation buttons.</param>
    internal static FooterFitResult Plan(double available, double spacing, double preferredInset, double minimumInset,
        IReadOnlyList<FooterFitButton> pages, string downloadsId, FooterFitButton settings, FooterFitButton more, bool iconsOnly = false)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(more);
        bool[] direct = pages.Select(page => page.Available && page.Direct).ToArray();
        bool pagesIcons = iconsOnly, settingsIcon = iconsOnly, downloadsIcon = iconsOnly, moreIcon = iconsOnly;

        double Width(FooterFitButton button, bool icon) => icon ? button.IconWidth : button.LabelledWidth;
        (double Width, int ButtonCount) MeasureRow()
        {
            bool overflow = pages.Where((page, index) => page.Available && !direct[index]).Any();
            int count = 1 + (overflow ? 1 : 0);
            double width = Width(settings, settingsIcon) + (overflow ? Width(more, moreIcon) : 0);
            for (int index = 0; index < pages.Count; index++)
            {
                if (!direct[index]) continue;
                count++;
                width += Width(pages[index], pages[index].Id == downloadsId ? downloadsIcon : pagesIcons);
            }
            return (width + (count - 1) * spacing, count);
        }

        var (unpadded, buttonCount) = MeasureRow();
        double inset = Math.Clamp((available - unpadded) / (2 * buttonCount), minimumInset, preferredInset);
        double Required()
        {
            var (width, buttons) = MeasureRow();
            return width + 2 * buttons * inset;
        }

        // Compare at the minimum inset so floating-point rounding in an interpolated inset cannot hide a label.
        if (unpadded + 2 * buttonCount * minimumInset <= available)
            return new FooterFitResult(pagesIcons, settingsIcon, downloadsIcon, moreIcon, new HashSet<string>(),
                inset, unpadded + 2 * buttonCount * inset);

        if (Required() > available && pages.Where((_, index) => direct[index])
            .Any(page => page.Id != downloadsId && page.IconWidth < page.LabelledWidth)) pagesIcons = true;
        if (Required() > available && settings.IconWidth < settings.LabelledWidth) settingsIcon = true;
        if (Required() > available && pages.Any(page => page.Id == downloadsId && page.IconWidth < page.LabelledWidth))
            downloadsIcon = true;
        if (Required() > available && more.IconWidth < more.LabelledWidth) moreIcon = true;
        // The rightmost page leaves first, so the pages the person put at the front stay longest.
        for (int index = pages.Count - 1; index >= 0 && Required() > available; index--)
            if (pages[index].Id != downloadsId) direct[index] = false;
        for (int index = 0; index < pages.Count; index++)
        {
            if (direct[index] || !pages[index].Available || !pages[index].Direct) continue;
            direct[index] = true;
            if (Required() > available) direct[index] = false;
        }
        HashSet<string> moved = pages.Where((page, index) => page.Available && !direct[index] && page.Direct).Select(page => page.Id).ToHashSet();
        return new FooterFitResult(pagesIcons, settingsIcon, downloadsIcon, moreIcon, moved, inset, Required());
    }
}
