using System;
using System.Globalization;

namespace MeowChan.Desktop;

internal readonly record struct PostsFilterBarLayout(bool ShowActionLabels, bool WrapSearchToSecondRow, double GroupGap);

internal readonly record struct SideReplyPlacement(
    bool Allowed,
    double LeftColumnWidth,
    double LeftTextWidth,
    double ReplyColumnWidth,
    double ReplyColumnLeft);

/// <summary>
/// Measurable geometry rules for the Downloads Posts filter bar and placing replies beside short posts (D51).
/// </summary>
internal static class DownloadsPostsLayoutRules
{
    internal const double FilterWideGroupGap = WorkspaceMetrics.Space16;
    internal const double FilterNarrowGroupGap = WorkspaceMetrics.Space12;
    internal const double SideReplyColumnGap = WorkspaceMetrics.Space16;
    internal const double ThumbnailGap = WorkspaceMetrics.Space12;
    internal const double StackedReplyTopGap = WorkspaceMetrics.Space12;

    internal static int CountVisibleCharacters(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        return new StringInfo(text.Trim()).LengthInTextElements;
    }

    internal static int CountExplicitLines(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        ReadOnlySpan<char> span = text.AsSpan().Trim();
        int lines = 1;
        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            if (c == '\r')
            {
                lines++;
                if (i + 1 < span.Length && span[i + 1] == '\n') i++;
            }
            else if (c == '\n')
            {
                lines++;
            }
        }
        return lines;
    }

    internal static bool IsShortPostCandidate(string? visibleText, bool hasSubject, DownloadsPostsLayoutSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        int subjectLines = hasSubject ? 1 : 0;
        return CountVisibleCharacters(visibleText) <= settings.ShortPostMaxChars
            && CountExplicitLines(visibleText) + subjectLines <= settings.ShortPostMaxLines;
    }

    /// <summary>
    /// Computes the shared right reply column width from the OP reference geometry so every short post
    /// (with OP thumbnail, regular thumbnail, or text-only) aligns on the same vertical axis.
    /// </summary>
    internal static double ComputeSideReplyColumnWidth(double innerWidth, int openingMediaWidth, DownloadsPostsLayoutSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        double referenceLeft = openingMediaWidth + ThumbnailGap + settings.SidePostTextMinWidth + SideReplyColumnGap;
        int minWidth = settings.SideReplyMinWidth;
        int maxWidth = Math.Max(minWidth, settings.SideReplyMaxWidth);
        return Math.Clamp(innerWidth - referenceLeft, minWidth, maxWidth);
    }

    internal static SideReplyPlacement EvaluateSideReplies(
        double innerWidth,
        double thumbnailReservation,
        int openingMediaWidth,
        string? visibleText,
        bool hasSubject,
        bool hasReplies,
        bool hasNested,
        bool showsInlineMedia,
        DownloadsPostsLayoutSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.SideRepliesEnabled || !hasReplies || hasNested || showsInlineMedia
            || !double.IsFinite(innerWidth) || innerWidth <= 0)
            return default;
        if (!IsShortPostCandidate(visibleText, hasSubject, settings)) return default;

        double replyWidth = ComputeSideReplyColumnWidth(innerWidth, openingMediaWidth, settings);
        double leftColumnWidth = innerWidth - SideReplyColumnGap - replyWidth;
        double leftTextWidth = leftColumnWidth - Math.Max(0, thumbnailReservation);
        if (leftTextWidth < settings.SidePostTextMinWidth - 0.5) return default;

        return new SideReplyPlacement(true, leftColumnWidth, leftTextWidth, replyWidth, leftColumnWidth + SideReplyColumnGap);
    }

    internal static bool FitsSidePostMeasurement(
        int renderedBodyLines,
        bool hasSubject,
        bool bodyOverflowsWidth,
        bool headerFitsSingleLine,
        DownloadsPostsLayoutSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        int subjectLines = hasSubject ? 1 : 0;
        return headerFitsSingleLine
            && !bodyOverflowsWidth
            && Math.Max(0, renderedBodyLines) + subjectLines <= settings.ShortPostMaxLines;
    }

    /// <summary>
    /// Reflows the Downloads Posts filter bar in stages:
    /// 1. Single row with Reader/Gallery labels (when wide enough and search keeps its minimum width).
    /// 2. Single row with icon-only Reader/Gallery actions.
    /// 3. Two rows with the search box spanning the full width on row 2.
    /// </summary>
    internal static PostsFilterBarLayout EvaluateFilterBar(
        double innerWidth,
        double filtersWidth,
        double actionsWithLabelsWidth,
        double actionsIconOnlyWidth,
        DownloadsPostsLayoutSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!double.IsFinite(innerWidth) || innerWidth <= 0)
            return new PostsFilterBarLayout(false, false, FilterNarrowGroupGap);

        double searchMin = settings.FilterSearchMinWidth;
        if (innerWidth >= settings.FilterActionLabelsWidth
            && filtersWidth + actionsWithLabelsWidth + 2 * FilterWideGroupGap + searchMin <= innerWidth + 0.5)
        {
            return new PostsFilterBarLayout(true, false, FilterWideGroupGap);
        }

        if (filtersWidth + actionsIconOnlyWidth + 2 * FilterNarrowGroupGap + searchMin <= innerWidth + 0.5)
        {
            return new PostsFilterBarLayout(false, false, FilterNarrowGroupGap);
        }

        return new PostsFilterBarLayout(false, true, FilterNarrowGroupGap);
    }
}
