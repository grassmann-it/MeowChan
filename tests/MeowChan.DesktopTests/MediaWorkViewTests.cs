using System.Text.RegularExpressions;
using MeowChan.Desktop.WorkViews;

namespace MeowChan.DesktopTests;

/// <summary>Plan AP5 §1.7 (WV5): what the media page shows directly in each work view, and that it moves, never removes.</summary>
public sealed class MediaWorkViewTests
{
    private static Presence P(string id, WorkView view, bool state = false) => WorkViewPolicy.Resolve(id, view, state);

    [Fact]
    public void HeaderToolsMoveUnderMoreByViewAndTheCoreStaysDirect()
    {
        foreach (WorkView view in WorkViewSetting.All)
            foreach (string id in new[] { "media.search", "media.filter.toggle", "media.sort", "media.toolbar.more" })
                Assert.Equal(Presence.Required, P(id, view));
        Assert.All(WorkViewSetting.All, view => Assert.Equal(Presence.Direct, P("media.toolbar.refresh", view)));
        Assert.Equal([Presence.Overflow, Presence.Direct, Presence.Direct], WorkViewSetting.All.Select(view => P("media.toolbar.shuffle", view)));
        // S3: exporting every match is under More in every view, like the ratings manager; "missing files" is a filter field (below).
        Assert.DoesNotContain(WorkViewPolicy.Entries, entry => entry.Id == "media.toolbar.missing");
        Assert.All(WorkViewSetting.All, view => Assert.Equal(Presence.Overflow, P("media.toolbar.export-all", view)));
        // After AP6 the ratings manager is under More in every view; its command (and so its shortcut) is the catalog's.
        Assert.All(WorkViewSetting.All, view => Assert.Equal(Presence.Overflow, P("media.toolbar.manage-ratings", view)));
        Assert.Equal("media.rating.manage", WorkViewPolicy.Get("media.toolbar.manage-ratings").CommandId);
    }

    [Fact]
    public void EveryViewAllowsTheFocusButtonAndKeepsItsCatalogCommand()
    {
        Assert.All(WorkViewSetting.All, view => Assert.Equal(Presence.Direct, P("media.toolbar.focus", view)));
        Assert.Equal("media.focus-mode", WorkViewPolicy.Get("media.toolbar.focus").CommandId);
        Assert.Equal(WorkViewKind.Action, WorkViewPolicy.Get("media.toolbar.focus").Kind);
        // It is the first entry under More: before refresh (10) and shuffle (20).
        Assert.True(WorkViewPolicy.Get("media.toolbar.focus").OverflowOrder < WorkViewPolicy.Get("media.toolbar.refresh").OverflowOrder);
    }

    [Fact]
    public void FilterFieldsGrowFromBarebonesToAdvanced()
    {
        string[] always = ["media.filter.kind", "media.filter.favorites"];
        string[] fromSimple = ["media.filter.source", "media.filter.board", "media.filter.rating", "media.filter.label", "media.filter.tags"];
        string[] fromAdvanced = ["media.filter.sound", "media.filter.without-media-tags", "media.filter.tag-mode", "media.filter.missing"];
        Assert.All(always, id => Assert.All(WorkViewSetting.All, view => Assert.Equal(Presence.Direct, P(id, view))));
        Assert.All(fromSimple, id => Assert.Equal([Presence.Overflow, Presence.Direct, Presence.Direct], WorkViewSetting.All.Select(view => P(id, view))));
        Assert.All(fromAdvanced, id => Assert.Equal([Presence.Overflow, Presence.Overflow, Presence.Direct], WorkViewSetting.All.Select(view => P(id, view))));
        // The held-back fields are under "More filters", never lost: nothing in the filter row is Hidden.
        Assert.DoesNotContain(WorkViewPolicy.Entries.Where(entry => entry.Id.StartsWith("media.filter.", StringComparison.Ordinal)),
            entry => WorkViewSetting.All.Any(view => entry.For(view) == Presence.Hidden));
        Assert.All(WorkViewSetting.All, view => Assert.Equal(Presence.Required, P("media.filter.more", view)));
    }

    [Fact]
    public void AnActiveFilterOrSwitchedOnStateIsShownInEveryView()
    {
        string[] states = WorkViewPolicy.Entries.Where(entry => entry.Id.StartsWith("media.filter.", StringComparison.Ordinal))
            .Select(entry => entry.Id).ToArray();
        Assert.NotEmpty(states);
        Assert.All(states, id => Assert.All(WorkViewSetting.All, view =>
            Assert.True(WorkViewPolicy.OnSurface(P(id, view, state: true)), id + " in " + view)));
    }

    [Fact]
    public void SelectionBarKeepsTheSelectionItselfAndMovesTheRest()
    {
        foreach (WorkView view in WorkViewSetting.All)
            foreach (string id in new[] { "media.selection.status", "media.selection.gallery", "media.selection.clear", "media.selection.more" })
                Assert.Equal(Presence.Required, P(id, view));
        Assert.Equal([Presence.Overflow, Presence.Direct, Presence.Direct], WorkViewSetting.All.Select(view => P("media.selection.tag", view)));
        Assert.Equal([Presence.Overflow, Presence.Direct, Presence.Direct], WorkViewSetting.All.Select(view => P("media.selection.compare", view)));
        Assert.All(WorkViewSetting.All, view => Assert.Equal(Presence.Overflow, P("media.selection.export", view)));
        Assert.All(WorkViewSetting.All, view => Assert.Equal(Presence.Overflow, P("media.selection.contact-sheet", view)));
    }

    [Fact]
    public void TheUntaggedCountIsLeftOutOfBarebonesButItsFilterIsReachable()
    {
        Assert.Equal([Presence.Hidden, Presence.Direct, Presence.Direct], WorkViewSetting.All.Select(view => P("media.status.untagged", view)));
        Assert.Equal("media.filter.without-media-tags", WorkViewPolicy.Get("media.status.untagged").Alternative);
        Assert.True(WorkViewPolicy.OnSurface(P("media.status.untagged", WorkView.Barebones, state: true)));
    }

    [Fact]
    public void OverflowOrderIsUniqueWithinHeaderAndSelectionBar()
    {
        foreach (string group in new[] { "media.toolbar.", "media.selection." })
        {
            int[] orders = WorkViewPolicy.Entries.Where(entry => entry.Id.StartsWith(group, StringComparison.Ordinal)
                && WorkViewSetting.All.Any(view => entry.For(view) == Presence.Overflow)).Select(entry => entry.OverflowOrder).ToArray();
            Assert.Equal(orders.Length, orders.Distinct().Count());
            Assert.All(orders, order => Assert.True(order > 0));
        }
    }

    // The page needs the Avalonia platform to be built, so it is exercised by the work-views-media smoke; here every media row
    // must at least be registered by the page (no orphaned row), and every id the page registers must have a row (lint test).
    [Fact]
    public void EveryMediaRowIsRegisteredByThePage()
    {
        string directory = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFile())!, "../..", "Desktop/Views/Media"));
        var constants = Directory.EnumerateFiles(directory, "MediaPage.*.cs")
            .SelectMany(file => Regex.Matches(File.ReadAllText(file), """\bconst\s+string\s+(\w+)\s*=\s*"(media\.[^"]+)";""").Cast<Match>())
            .ToDictionary(match => match.Groups[1].Value, match => match.Groups[2].Value, StringComparer.Ordinal);
        string source = File.ReadAllText(Path.Combine(directory, "MediaPage.WorkView.cs"));
        string[] registrations = Regex.Matches(source, """\bWorkViewElement\.SetId\(\w+,\s*(?:"([^"]+)"|(\w+))\);""").Cast<Match>()
            .Select(match => match.Groups[1].Success ? match.Groups[1].Value
                : constants.GetValueOrDefault(match.Groups[2].Value) ?? match.Groups[2].Value)
            .Order(StringComparer.Ordinal).ToArray();
        string[] policies = WorkViewPolicy.Entries.Where(entry => entry.Page == WorkViewPage.Media)
            .Select(entry => entry.Id).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(policies, registrations);
    }

    private static string ThisFile([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
}
