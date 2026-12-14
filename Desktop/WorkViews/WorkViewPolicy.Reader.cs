using System.Collections.Generic;
using static MeowChan.Desktop.WorkViews.Presence;

namespace MeowChan.Desktop.WorkViews;

// Plan AP5 §1.5: reader toolbar, status line, tabs and the saved-media tab. Owned by WV3.
// Owner defaults (Tom, 13./14.11.): what a view does not show sits under "More" of the same bar (never gone); posts, errors,
// active filters, the reading mark and the capture/live state are never reduced; shortcuts keep working (WV0 fallback route).
public static partial class WorkViewPolicy
{
    private static readonly string[] ReaderKeepVisibleOrder =
    [
        "reader.toolbar.gallery", "reader.toolbar.read",
        "reader.toolbar.find", "reader.toolbar.thread", "reader.toolbar.settings", "reader.toolbar.post-filters",
        "reader.toolbar.history-back", "reader.toolbar.history-forward",
        // These actions default to the Thread menu. The ranks also cover saved toolbar placements.
        "reader.toolbar.tags", "reader.toolbar.thread-favorite", "reader.toolbar.thread-info", "reader.toolbar.thread-day", "reader.toolbar.export",
        "reader.toolbar.copy-post-link"
    ];

    /// <summary>The reader toolbar keeps the lowest OverflowOrder on the bar longest.</summary>
    public static IReadOnlyList<string> ReaderToolbarKeepVisibleOrder { get; } = System.Array.AsReadOnly(ReaderKeepVisibleOrder);

    internal static ToolbarLabelPlan ReaderToolbarLabels { get; } = new("ReaderToolbar",
        Core: ["reader.toolbar.thread", "reader.toolbar.settings"],
        Secondary: ["archive.header.post-link", "reader.toolbar.copy-post-link", "reader.toolbar.export",
            "reader.toolbar.thread-info", "reader.toolbar.thread-day", "reader.toolbar.tags", "archive.header.refresh", "reader.toolbar.find", "reader.toolbar.post-filters"],
        Never: ["reader.toolbar.thread-favorite", "reader.toolbar.history-back", "reader.toolbar.history-forward",
            "archive.header.reader-menu", "reader.toolbar.fullscreen", "reader.toolbar.thread-list", "reader.toolbar.media-sidebar"],
        Always: ["reader.toolbar.unread-return", "reader.toolbar.skip-unavailable", "reader.toolbar.gallery-return",
            "reader.toolbar.media-return", "reader.toolbar.read", "reader.toolbar.gallery", "archive.header.transfer-preview",
            "archive.header.transfer-export", "archive.header.cleanup"],
        ShowAfterLabel: [("reader.toolbar.copy-post-link", "archive.header.post-link")],
        // Quote navigation is offered only for a live history. Fit its arrows
        // before optional captions, after the labelled return actions.
        CoreIcons: ["reader.toolbar.read", "reader.toolbar.gallery", "reader.toolbar.find", "archive.header.post-link",
            "reader.toolbar.history-back", "reader.toolbar.history-forward"]);

    internal static ToolbarLabelPlan ReaderMediaToolLabels { get; } = new("ReaderMediaTools",
        Core: ["reader.media.sort", "reader.media.version-scope"],
        Secondary: ["reader.media.favorites-filter", "reader.media.rating-filter", "reader.media.columns"],
        Never: ["reader.media.layout-tiles", "reader.media.layout-table"],
        CoreIcons: ["reader.media.favorites-filter", "reader.media.rating-filter", "reader.media.columns",
            "reader.media.layout-tiles", "reader.media.layout-table"]);

    internal static ToolbarLabelPlan ReaderMediaActionLabels { get; } = new("ReaderMediaActions",
        Core: ["reader.media.selection.tag"], Secondary: [], Never: [],
        Always: ["reader.media.selection.gallery", "reader.media.edit-rating", "reader.media.selection.queue",
            "reader.media.selection.stamp", "reader.media.selection.similar", "reader.media.selection.export"],
        CompactRequiredLabels: true);

    private static int ReaderOrder(string id) => 10 * (System.Array.IndexOf(ReaderKeepVisibleOrder, id) + 1);

    private static WorkViewEntry ReaderTool(string id, Presence barebones, Presence simple, Presence advanced, string? commandId) =>
        new(id, WorkViewPage.Reader, WorkViewKind.Action, barebones, simple, advanced, commandId, OverflowOrder: ReaderOrder(id));

    private static IEnumerable<WorkViewEntry> ReaderEntries() =>
    [
        // ---- Way back and state navigation: Required (never under More). ----
        Same("reader.header.back", WorkViewPage.Reader, WorkViewKind.Element, Required, "archive.back-to-list"),
        Same("reader.toolbar.close", WorkViewPage.Reader, WorkViewKind.Action, Required, "reader.close"),
        // The reading mark and its return appear only when there is one (state); the view never hides them.
        Same("reader.toolbar.unread-return", WorkViewPage.Reader, WorkViewKind.Action, Required),
        Same("reader.toolbar.gallery-return", WorkViewPage.Reader, WorkViewKind.Action, Required, "gallery.return"),
        Same("reader.toolbar.media-return", WorkViewPage.Reader, WorkViewKind.Action, Required, "media.return"),
        Same("reader.toolbar.skip-unavailable", WorkViewPage.Reader, WorkViewKind.Action, Required, "reader.skip-unavailable-group-member"),

        Same("reader.toolbar.fullscreen", WorkViewPage.Reader, WorkViewKind.Action, Required, "window.fullscreen"),
        // Threads is offered only in the embedded reader.
        Same("reader.toolbar.media-sidebar", WorkViewPage.Reader, WorkViewKind.Action, Required),
        Same("reader.toolbar.thread-list", WorkViewPage.Reader, WorkViewKind.Action, Required, "archive.thread-list.toggle"),

        // ---- Tools, in ReaderToolbarKeepVisibleOrder. ----
        ReaderTool("reader.toolbar.gallery", Direct, Direct, Direct, "gallery.open"),
        ReaderTool("reader.toolbar.read", Direct, Direct, Direct, "reader.expand"),
        ReaderTool("reader.toolbar.find", Direct, Direct, Direct, "reader.find"),
        ReaderTool("reader.toolbar.thread", Direct, Direct, Direct, "reader.thread-menu"),
        // The Thread menu supplies these default entries. Keep the existing IDs and policy for explicitly placed actions.
        ReaderTool("reader.toolbar.thread-day", Overflow, Overflow, Overflow, "reader.jump-to-day"),
        ReaderTool("reader.toolbar.tags", Overflow, Overflow, Overflow, "thread.tags"),
        ReaderTool("reader.toolbar.thread-favorite", Overflow, Overflow, Overflow, "thread.favorite-toggle"),
        ReaderTool("reader.toolbar.export", Overflow, Overflow, Overflow, "export.open-html-dialog"),
        ReaderTool("reader.toolbar.thread-info", Overflow, Overflow, Overflow, "reader.thread-info"),
        ReaderTool("reader.toolbar.copy-post-link", Direct, Direct, Direct, "post.copy-link"),
        ReaderTool("reader.toolbar.settings", Direct, Direct, Direct, "reader.quick-settings"),
        ReaderTool("reader.toolbar.post-filters", Direct, Direct, Direct, "reader.post-filters"),
        // Shown only with a history (state); as a navigation it stays on the bar in every view while it fits.
        ReaderTool("reader.toolbar.history-back", Direct, Direct, Direct, "reader.history-back"),
        ReaderTool("reader.toolbar.history-forward", Direct, Direct, Direct, "reader.history-forward"),

        // ---- Status line and messages: state and safety, Required in every view (R5). ----
        Same("reader.status.capture", WorkViewPage.Reader, WorkViewKind.Element, Required, safety: true),
        // R3: the text that says new posts are shown automatically; the switch is "Show new posts automatically" in the settings popover (section Thread).
        Same("reader.status.follow-live", WorkViewPage.Reader, WorkViewKind.Element, Required, "watch.follow-live", safety: true),
        Same("reader.status.new-posts", WorkViewPage.Reader, WorkViewKind.Element, Required, safety: true),
        Same("reader.status.show-new-posts", WorkViewPage.Reader, WorkViewKind.Element, Required, "reader.show-new-posts", safety: true),
        Same("reader.status.group-availability", WorkViewPage.Reader, WorkViewKind.Element, Required, safety: true),
        Same("reader.media.rating-error", WorkViewPage.Reader, WorkViewKind.Element, Required, safety: true),

        // ---- Tabs: data access (R4); three tabs cost no room. References still appears only with replies (state). ----
        Same("reader.tabs.posts", WorkViewPage.Reader, WorkViewKind.Element, Direct),
        Same("reader.tabs.media", WorkViewPage.Reader, WorkViewKind.Element, Direct),
        Same("reader.tabs.references", WorkViewPage.Reader, WorkViewKind.Element, Direct),

        // ---- Saved-media tab: tools bar (ReaderMediaTools) and actions bar (ReaderMediaActions). ----
        new("reader.media.sort", WorkViewPage.Reader, WorkViewKind.Action, Direct, Direct, Direct, OverflowOrder: 10),
        // An active favourites or rating filter, or all versions, is a non-default state and stays on the bar (R6).
        new("reader.media.favorites-filter", WorkViewPage.Reader, WorkViewKind.Action, Overflow, Direct, Direct, OverflowOrder: 20),
        new("reader.media.rating-filter", WorkViewPage.Reader, WorkViewKind.Action, Overflow, Direct, Direct, OverflowOrder: 30),
        new("reader.media.layout-tiles", WorkViewPage.Reader, WorkViewKind.Action, Overflow, Direct, Direct, OverflowOrder: 40),
        new("reader.media.layout-table", WorkViewPage.Reader, WorkViewKind.Action, Overflow, Direct, Direct, OverflowOrder: 45),
        // Keep the table's column chooser beside the view switch when the new menu adds an overflow slot.
        new("reader.media.columns", WorkViewPage.Reader, WorkViewKind.Action, Overflow, Overflow, Direct, "table.choose-columns", OverflowOrder: 50),
        new("reader.media.version-scope", WorkViewPage.Reader, WorkViewKind.Action, Overflow, Overflow, Direct, OverflowOrder: 60),
        new("reader.media.thread-media-menu", WorkViewPage.Reader, WorkViewKind.Action, Overflow, Direct, Direct, OverflowOrder: 70),
        Same("reader.media.selection.gallery", WorkViewPage.Reader, WorkViewKind.Action, Required, "gallery.open"),
        Same("reader.media.edit-rating", WorkViewPage.Reader, WorkViewKind.Action, Required, "media.rating.edit"),
        new("reader.media.selection.tag", WorkViewPage.Reader, WorkViewKind.Action, Direct, Direct, Direct, "tagging.tag-together", OverflowOrder: 20),
        new("reader.media.selection.queue", WorkViewPage.Reader, WorkViewKind.Action, Direct, Direct, Direct, "media.queue.add", OverflowOrder: 30),
        new("reader.media.selection.export", WorkViewPage.Reader, WorkViewKind.Action, Direct, Direct, Direct, "media.export-original", OverflowOrder: 40),
        new("reader.media.selection.stamp", WorkViewPage.Reader, WorkViewKind.Action, Direct, Direct, Direct, "tags.quick.stamp-apply", OverflowOrder: 50),
        new("reader.media.selection.similar", WorkViewPage.Reader, WorkViewKind.Action, Direct, Direct, Direct, "media.similar.find", OverflowOrder: 60),
    ];
}
