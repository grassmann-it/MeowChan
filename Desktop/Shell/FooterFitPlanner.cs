using System;
using System.Collections.Generic;
using System.Linq;

namespace MeowChan.Desktop;

/// <summary>One button of the footer for <see cref="FooterFitPlanner"/>: its width with icon and label, its width as an icon only, and where it stands now.</summary>
/// <param name="Id">The command id of the page (Settings and More have their own).</param>
/// <param name="LabelledWidth">The measured width with icon and text.</param>
/// <param name="IconWidth">The width as an icon only (icon, padding and border).</param>
/// <param name="Direct">True when the layout and the work view put the page in the footer itself.</param>
/// <param name="Available">False for a page that does not exist now (Booru without its ports): it is neither in the footer nor in More.</param>
internal sealed record FooterFitButton(string Id, double LabelledWidth, double IconWidth, bool Direct = true, bool Available = true);

/// <summary>What the footer shows: which buttons are icon only, which pages moved to More, and the planned navigation width.</summary>
internal sealed record FooterFitResult(bool PagesIconOnly, bool SettingsIconOnly, bool DownloadsIconOnly, bool ToolsIconOnly, IReadOnlySet<string> MovedToMore, double RequiredWidth = 0)
{
    /// <summary>True when more than the fixed buttons left the footer or lost their text.</summary>
    internal bool Compact => PagesIconOnly || SettingsIconOnly || DownloadsIconOnly || ToolsIconOnly || MovedToMore.Count > 0;
}

/// <summary>
/// Review of 15.11.2026, item 6; UIX-12 (Resolve-style single bottom band): every footer button shows its icon and its text
/// unless the user opts into icon-only mode (<paramref name="iconsOnly"/>); when the text does not fit, the page buttons become
/// icons (with the tooltip and the accessible name of the command) before a page moves to More, so a narrow window keeps every
/// page one click away. Pure: the window measures the widths and applies the result. The stages, each taken only while the footer
/// still does not fit:
/// Page labels go first, then Settings, Downloads and More use icons as needed. Only then do pages move into More,
/// starting at the end of the footer order. Downloads always stays inline.
/// </summary>
internal static class FooterFitPlanner
{
    /// <summary>
    /// Plans the footer.
    /// </summary>
    /// <param name="available">The width the buttons may take (the window's width less padding, view selector and reserved status space).</param>
    /// <param name="spacing">The spacing between two items of the footer row.</param>
    /// <param name="separatorWidth">The width of one separator with its margins.</param>
    /// <param name="pages">The pages in the person's footer order, Downloads included (it is the one that never moves).</param>
    /// <param name="downloadsId">The id of Downloads in <paramref name="pages"/>.</param>
    /// <param name="settings">The Settings button.</param>
    /// <param name="more">The More button (needed only while a page is in it).</param>
    /// <param name="separators">How many separators stand for the pages shown directly (the flags per page in the order of <paramref name="pages"/>).</param>
    /// <param name="iconsOnly">True when the user chose Resolve-style icon-only navigation buttons.</param>
    internal static FooterFitResult Plan(double available, double spacing, double separatorWidth, IReadOnlyList<FooterFitButton> pages, string downloadsId,
        FooterFitButton settings, FooterFitButton more, Func<bool[], int> separators, bool iconsOnly = false)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(more);
        ArgumentNullException.ThrowIfNull(separators);
        bool[] direct = pages.Select(page => page.Available && page.Direct).ToArray();
        bool pagesIcons = iconsOnly, settingsIcon = iconsOnly, downloadsIcon = iconsOnly, moreIcon = iconsOnly;

        double Width(FooterFitButton button, bool icon) => icon ? button.IconWidth : button.LabelledWidth;
        double Required()
        {
            bool overflow = pages.Where((page, index) => page.Available && !direct[index]).Any();
            int separatorCount = separators((bool[])direct.Clone());
            int count = 1 + direct.Count(shown => shown) + (overflow ? 1 : 0) + separatorCount;
            double buttons = 0;
            for (int index = 0; index < pages.Count; index++)
                if (direct[index]) buttons += Width(pages[index], pages[index].Id == downloadsId ? downloadsIcon : pagesIcons);
            return Width(settings, settingsIcon) + buttons + (overflow ? Width(more, moreIcon) : 0)
                + separatorCount * separatorWidth + Math.Max(0, count - 1) * spacing;
        }

        if (Required() > available) pagesIcons = true;
        if (Required() > available) settingsIcon = true;
        if (Required() > available) downloadsIcon = true;
        if (Required() > available) moreIcon = true;
        // The rightmost page leaves first, so the pages the person put at the front stay longest.
        for (int index = pages.Count - 1; index >= 0 && Required() > available; index--)
            if (pages[index].Id != downloadsId) direct[index] = false;
        for (int index = 0; index < pages.Count; index++)
        {
            if (direct[index] || !pages[index].Available || !pages[index].Direct) continue;
            direct[index] = true;
            if (Required() > available) direct[index] = false;
        }
        double required = Required();
        HashSet<string> moved = pages.Where((page, index) => page.Available && !direct[index] && page.Direct).Select(page => page.Id).ToHashSet();
        return new FooterFitResult(pagesIcons, settingsIcon, downloadsIcon, moreIcon, moved, required);
    }
}

/// <summary>
/// Pure horizontal geometry for the UIX-12 Resolve-style single bottom band: left status strip, centered page navigation,
/// right work-view selector. Reserves a configurable minimum status width without starving the essential icon-only navigation
/// buttons on narrow windows, and centers navigation symmetrically whenever both wings have breathing room.
/// </summary>
internal static class FooterBandLayout
{
    /// <summary>
    /// Minimum width navigation needs in the tightest fallback (Downloads, Settings, optional More as icons plus one separator).
    /// Keeps essential navigation reachable even if the user raises <see cref="Config.FooterStatusMinWidth"/> to its maximum.
    /// </summary>
    internal static double MinimumNavigationWidth(double spacing, double separatorWidth, IReadOnlyList<FooterFitButton> pages,
        string downloadsId, FooterFitButton settings, FooterFitButton more, Func<bool[], int> separators)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(more);
        ArgumentNullException.ThrowIfNull(separators);
        double safeSpacing = double.IsFinite(spacing) && spacing > 0 ? spacing : 0;
        double safeSeparator = double.IsFinite(separatorWidth) && separatorWidth > 0 ? separatorWidth : 0;
        bool[] minimal = pages.Select(page => page.Available && page.Id == downloadsId).ToArray();
        bool hasOverflow = pages.Any(page => page.Available && page.Id != downloadsId);
        int separatorCount = separators(minimal);
        int count = 1 + minimal.Count(shown => shown) + (hasOverflow ? 1 : 0) + separatorCount;
        double downloadsWidth = pages.FirstOrDefault(page => page.Available && page.Id == downloadsId)?.IconWidth ?? 0;
        return settings.IconWidth + downloadsWidth + (hasOverflow ? more.IconWidth : 0)
            + separatorCount * safeSeparator + Math.Max(0, count - 1) * safeSpacing;
    }

    /// <summary>
    /// Width reserved for the integrated status area inside the bottom band: zero when status is hidden, otherwise
    /// the clamped setting capped so essential icon-only navigation still fits beside the work-view selector.
    /// </summary>
    internal static double EffectiveStatusReserve(double bandInnerWidth, double modeWidth, double columnSpacing,
        bool statusVisible, double configuredStatusMinWidth, double minimumNavigationWidth)
    {
        if (!statusVisible) return 0;
        double contentRoom = ContentRoom(bandInnerWidth, modeWidth, columnSpacing);
        double clamped = ReservedStatusWidth(configuredStatusMinWidth);
        double minNav = double.IsFinite(minimumNavigationWidth) && minimumNavigationWidth > 0 ? minimumNavigationWidth : 0;
        return Math.Min(clamped, Math.Max(0, contentRoom - minNav));
    }

    /// <summary>Width available for <see cref="FooterFitPlanner.Plan"/> inside the single bottom band.</summary>
    internal static double AvailableNavigationWidth(double bandInnerWidth, double modeWidth, double columnSpacing,
        bool statusVisible, double configuredStatusMinWidth, double minimumNavigationWidth)
    {
        double contentRoom = ContentRoom(bandInnerWidth, modeWidth, columnSpacing);
        double reserve = EffectiveStatusReserve(bandInnerWidth, modeWidth, columnSpacing, statusVisible, configuredStatusMinWidth, minimumNavigationWidth);
        return Math.Max(0, contentRoom - reserve);
    }

    /// <summary>
    /// True when the single bottom band should center navigation symmetrically (<c>*,Auto,*</c>) instead of letting the left
    /// status column expand up to navigation (<c>*,Auto,Auto</c>). Centered, the two outer columns are equally wide, and each
    /// wing is judged by its own content: the right wing has to take the work view selector, the left wing the width the
    /// setting reserves for the status strip (nothing while the strip is hidden). The two demands stand side by side and never
    /// add up. Depends only on window width, planned navigation width, status visibility and the configured reserve — never
    /// on live status text — so ticking counters and IO rates never jitter navigation.
    /// </summary>
    internal static bool ShouldCenter(double bandInnerWidth, double navigationWidth, double modeWidth, double columnSpacing,
        bool statusVisible, double configuredStatusMinWidth)
    {
        double inner = FiniteNonNegative(bandInnerWidth);
        double nav = FiniteNonNegative(navigationWidth);
        double mode = FiniteNonNegative(modeWidth);
        double gap = FiniteNonNegative(columnSpacing);
        // Navigation and the two column gaps are taken out first; the two star columns share what is left equally.
        double wing = (inner - nav - 2 * gap) / 2.0;
        if (wing < mode) return false;
        if (!statusVisible) return true;
        return wing >= ReservedStatusWidth(configuredStatusMinWidth);
    }

    /// <summary>
    /// The width the setting keeps for the status strip: the stored value within the limits of
    /// <see cref="Config.FooterStatusMinWidth"/> (the default for a value that is not a number). The planner and the centering
    /// decision reserve the same width.
    /// </summary>
    private static double ReservedStatusWidth(double configuredStatusMinWidth) =>
        double.IsFinite(configuredStatusMinWidth)
            ? Math.Clamp(configuredStatusMinWidth, Config.FooterStatusMinWidthMinimum, Config.FooterStatusMinWidthMaximum)
            : Config.FooterStatusMinWidthDefault;

    private static double ContentRoom(double bandInnerWidth, double modeWidth, double columnSpacing) =>
        Math.Max(0, FiniteNonNegative(bandInnerWidth) - FiniteNonNegative(modeWidth) - 2 * FiniteNonNegative(columnSpacing));

    private static double FiniteNonNegative(double value) => double.IsFinite(value) && value > 0 ? value : 0;
}
