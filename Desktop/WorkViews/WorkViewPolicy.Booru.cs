using System.Collections.Generic;
using static MeowChan.Desktop.WorkViews.Presence;

namespace MeowChan.Desktop.WorkViews;

/// <summary>
/// Work-view contract for the hosted Danbooru workbench. The page keeps its complete search,
/// result, watcher and local-catalog surface in every mode. Result links and watcher controls live
/// in their object menus, where they retain the target and availability of the visible card.
/// </summary>
public static partial class WorkViewPolicy
{
    private static IEnumerable<WorkViewEntry> BooruEntries() =>
    [
        // Search is the page's primary task and must never disappear behind a presentation mode.
        Same("booru.search.input", WorkViewPage.Booru, WorkViewKind.Element, Required),
        Same("booru.search.mode", WorkViewPage.Booru, WorkViewKind.Element, Required),
        Same("booru.search.submit", WorkViewPage.Booru, WorkViewKind.Action, Required),
        Same("booru.search.cancel", WorkViewPage.Booru, WorkViewKind.Action, Required),
        Same("booru.search.status", WorkViewPage.Booru, WorkViewKind.Element, Required, safety: true),
        Same("booru.results", WorkViewPage.Booru, WorkViewKind.Element, Required, safety: true),
        new("booru.result.load", WorkViewPage.Booru, WorkViewKind.Action, Direct, Direct, Direct),
        new("booru.result.cancel", WorkViewPage.Booru, WorkViewKind.Action, Direct, Direct, Direct),
        new("booru.result.retry", WorkViewPage.Booru, WorkViewKind.Action, Direct, Direct, Direct),
        Same("booru.result.open", WorkViewPage.Booru, WorkViewKind.Action, Overflow),
        Same("booru.result.copy-link", WorkViewPage.Booru, WorkViewKind.Action, Overflow),
        new("booru.panel.open", WorkViewPage.Booru, WorkViewKind.Action, Hidden, Direct, Direct, Alternative: "booru.result.open"),
        new("booru.panel.copy-link", WorkViewPage.Booru, WorkViewKind.Action, Hidden, Direct, Direct, Alternative: "booru.result.copy-link"),
        Same("booru.result.details", WorkViewPage.Booru, WorkViewKind.Element, Direct),
        Same("booru.watchers.list", WorkViewPage.Booru, WorkViewKind.Element, Required, safety: true),
        Same("booru.watcher.check-now", WorkViewPage.Booru, WorkViewKind.Action, Overflow),
        Same("booru.watcher.pause", WorkViewPage.Booru, WorkViewKind.Action, Overflow),
        Same("booru.watcher.remove", WorkViewPage.Booru, WorkViewKind.Action, Overflow),
        Same("booru.watcher.restart", WorkViewPage.Booru, WorkViewKind.Action, Overflow),
        new("booru.catalog.usage", WorkViewPage.Booru, WorkViewKind.Element, Overflow, Overflow, Direct),
        Same("booru.notice", WorkViewPage.Booru, WorkViewKind.Element, Required, safety: true),
    ];
}
