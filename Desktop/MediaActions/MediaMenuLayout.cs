using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.MediaActions;

internal enum MediaMenuVariant { Standard, Stage, SavedBooru, MediaSelection }

internal static class MediaMenuLayout
{
    private enum Slot
    {
        Note, Playback, Primary, State, Surface, File, Thread, Arrange, Copy, Search, View, Selection, Close, Explain, Danger
    }

    private static readonly Dictionary<string, (Slot Slot, int Rank)> Positions = new[]
    {
        (Slot.Note, new[] { "media.menu.note" }),
        (Slot.Playback, new[] { "media.stage.video", "video.play-pause", "video.mute", "video.loop" }),
        (Slot.Primary, new[] { "tagging.continue-here", "media.selection.gallery", "gallery.open", "booru.menu.load",
            "booru.menu.cancel-original", "booru.menu.show-in-media", "favorites.toggle", "media.rating.edit",
            "media.tags.edit", "tagging.tag-together", "tags.quick.stamp-apply", "tagging.suggestions", "media.queue.add",
            "media.queue.group", "media.selection.compare" }),
        (Slot.State, new[] { "tagging.mark-done", "tagging.mark-open", "tagging.mark-skipped" }),
        (Slot.Surface, new[] { "watcher.open-post", "watch.retry-media", "watcher.show-media", "booru.menu.saved-file" }),
        (Slot.File, new[] { "media.export-original", "media.managed.copy", "media.show-in-folder", "media.open-external", "media.details" }),
        (Slot.Thread, new[] { "gallery.show-in-thread", "media.filter.onlyThread", "rules.edit-scope", "booru.media.openPost",
            "tagging.show-in-media", "ytdlp.openSource", "post-bookmarks.edit-post" }),
        (Slot.Arrange, new[] { "tagging.move-up", "tagging.move-down", "tagging.move-first", "tagging.move-last", "tagging.group.heading",
            "tagging.group.menu", "tagging.group.new", "tagging.group.remove" }),
        (Slot.Copy, new[] { "media.copy-file", "media.copy-path", "media.copy-file-name", "booru.media.copyPost",
            MediaSourceMenu.CopyId, "archive.media.copySha256", "booru.menu.copy-attribution", MediaSourceMenu.CopyMd5Id }),
        (Slot.Search, new[] { PhotoSimilarityMenu.CommandId, "media.occurrences", MediaSourceMenu.SearchId, MediaSourceMenu.SearchId + ".saucenao",
            MediaSourceMenu.SearchId + ".iqdb", MediaSourceMenu.SearchId + ".lens", "booru.menu.search-other-source",
            MediaSourceMenu.Md5Id, "booru.md5.batch.selected" }),
        (Slot.View, new[] { "media.sections.info", "media.sections.automatic", "media.stage.overflow.media.post.toggle", "media.stage.overflow.ColorLabel",
            "media.stage.overflow.gallery.open", "media.stage.overflow.media.rating.edit", "media.stage.overflow.CopyLink",
            "media.stage.overflow.OpenSource", "media.stage.overflow.Occurrences", "media.sidebar.showAllTags",
            "booru.menu.fold-tags", "gallery.overflow.label" }),
        (Slot.Selection, new[] { "media.selection.heading", "media.selection.tag", "media.selection.queue",
            "media.selection.export", "media.selection.clear" }),
        (Slot.Close, new[] { "detail.stageClose" }),
        (Slot.Explain, new[] { "media.menu.unavailable" }),
        (Slot.Danger, new[] { "tagging.remove", CommandCatalog.MoveMediaToTrash, "media.trash.delete-permanently" })
    }.SelectMany(section => section.Item2.Select((id, rank) => (id, position: (section.Item1, rank))))
        .ToDictionary(entry => entry.id, entry => entry.position, StringComparer.Ordinal);

    private static readonly (string Prefix, string Id)[] DynamicIds =
    [
        ("media.queue.group:", "media.queue.group"),
        ("tagging.group.assign:", "tagging.group.new"),
        ("booru.menu.search-other-source:", "booru.menu.search-other-source"),
        (MediaSourceMenu.Md5Id + ".", MediaSourceMenu.Md5Id)
    ];

    private static string PositionId(MenuItem row)
    {
        string id = row.Tag as string ?? string.Empty;
        foreach ((string prefix, string family) in DynamicIds)
            if (id.StartsWith(prefix, StringComparison.Ordinal)) return family;
        return id;
    }

    internal static bool HasDeclaredPosition(MenuItem row) => Positions.ContainsKey(PositionId(row));

    internal static IReadOnlyList<Control> Arrange(IEnumerable<Control> controls, MediaMenuSurface surface, MediaMenuVariant variant)
    {
        MenuItem[] rows = controls.OfType<MenuItem>().ToArray();
        bool tagging = surface == MediaMenuSurface.Tagging;
        bool booru = surface == MediaMenuSurface.Booru;
        bool saved = variant == MediaMenuVariant.SavedBooru;
        bool selection = variant == MediaMenuVariant.MediaSelection;
        var ids = rows.Select(row => row.Tag as string).ToHashSet(StringComparer.Ordinal);
        (Slot Slot, int Rank) Position(MenuItem row)
        {
            string id = PositionId(row);
            if (!Positions.TryGetValue(id, out var position)) return (Slot.Surface, int.MaxValue);
            if (tagging)
            {
                if (id == "favorites.toggle") return (Slot.Surface, 0);
                if (id == "gallery.show-in-thread") return (Slot.Surface, 1);
                if (id == "tagging.show-in-media") return (Slot.Surface, 2);
                if (id == "booru.media.openPost") return (Slot.File, int.MaxValue);
            }
            if (booru && id == "booru.media.openPost")
                return saved ? (Slot.Primary, 7) : (Slot.Thread, 0);
            if (selection && id == "media.copy-file-name") return (Slot.File, int.MaxValue);
            if (!selection && id == "media.selection.gallery") return (Slot.Selection, 3);
            return position;
        }

        bool Keep(MenuItem row) => (row.Tag as string) switch
        {
            "media.stage.overflow.gallery.open" => !ids.Contains("gallery.open"),
            "media.stage.overflow.media.rating.edit" => !ids.Contains("media.rating.edit"),
            _ => true
        };

        var slots = rows.Where(Keep).GroupBy(row => Position(row).Slot)
            .ToDictionary(group => group.Key, group => group.OrderBy(row => Position(row).Rank).ToArray());
        MenuItem[] At(Slot slot) => slots.GetValueOrDefault(slot) ?? [];
        IReadOnlyList<Control> Copy()
        {
            MenuItem[] copy = At(Slot.Copy);
            if (!saved) return SplitBefore(copy, row => row.Tag is MediaSourceMenu.CopyId);
            var (file, post) = (copy.Where(row => row.Tag is "media.copy-file" or "media.copy-path" or "media.copy-file-name").ToArray(),
                copy.Where(row => row.Tag is not ("media.copy-file" or "media.copy-path" or "media.copy-file-name")).ToArray());
            return Blocks(post, file);
        }

        IReadOnlyList<Control> search = SplitBefore(At(Slot.Search),
            row => row.Tag is MediaSourceMenu.SearchId or MediaSourceMenu.Md5Id or "booru.menu.search-other-source");
        IReadOnlyList<Control> copyRows = booru && !saved ? Copy() : Group("media.menu.group.copy", "copy", Copy());
        IReadOnlyList<Control> searchRows = Group("media.menu.group.search", "search", search);
        IReadOnlyList<Control> view = variant == MediaMenuVariant.Stage && !tagging
            ? Group("view.name", "sliders", At(Slot.View)) : At(Slot.View);
        if (booru)
        {
            var primary = At(Slot.Primary);
            if (saved)
                return Blocks(At(Slot.Note), primary.Where(row => row.Tag is "gallery.open" or "booru.menu.show-in-media" or "booru.media.openPost"),
                    copyRows.Concat(searchRows), At(Slot.Surface).Concat(primary.Where(row => row.Tag is not
                        ("gallery.open" or "booru.menu.show-in-media" or "booru.media.openPost"))).Concat(At(Slot.File)), view);
            return Blocks(At(Slot.Note), primary, At(Slot.Thread).Concat(copyRows), searchRows, At(Slot.Surface).Concat(view));
        }
        if (tagging)
        {
            bool hasHeading = ids.Contains("tagging.group.menu");
            var arrange = SplitBefore(At(Slot.Arrange),
                row => row.Tag is "tagging.group.menu" || !hasHeading && row.Tag is "tagging.group.new");
            return Blocks(At(Slot.Playback), At(Slot.Primary), At(Slot.State), At(Slot.Surface).Concat(At(Slot.Thread)),
                Group("tagging.menu.group.order", "list", arrange).Concat(Group("media.fact.file", "file-text", At(Slot.File)))
                    .Concat(copyRows).Concat(searchRows).Concat(view), At(Slot.Explain), At(Slot.Danger));
        }

        var selectionRows = Group("media.selection.exportScope", "list", At(Slot.Selection));
        return Blocks(At(Slot.Note).Concat(At(Slot.Playback)), At(Slot.Primary), At(Slot.Surface),
            At(Slot.File), At(Slot.Thread), copyRows.Concat(searchRows).Concat(view).Concat(selectionRows),
            At(Slot.Explain), At(Slot.Close), At(Slot.Danger));
    }

    internal static bool IsCommand(MenuItem row) => row.IsVisible
        && !row.Classes.Contains("menu-group-label") && row.Tag is not "media.menu.note";

    internal static IReadOnlyList<Control> Group(string key, string icon, IReadOnlyList<Control> children)
    {
        if (children.OfType<MenuItem>().Count(IsCommand) < 3)
            return children.Where(row => row is not Separator && !row.Classes.Contains("menu-group-label")).ToArray();

        MenuItem group = new()
        {
            Header = CommandBindings.LiteralMenuHeader(Texts.T(key)), Tag = key,
            Icon = CommandBindings.NamedIcon(icon), ItemsSource = children
        };
        AutomationProperties.SetAutomationId(group, key);
        AutomationProperties.SetName(group, Texts.T(key));
        return [group];
    }

    private static IReadOnlyList<Control> SplitBefore(IEnumerable<MenuItem> items, Func<MenuItem, bool> startsBlock)
    {
        List<Control> result = [];
        foreach (MenuItem item in items)
        {
            if (startsBlock(item) && result.OfType<MenuItem>().Any(previous => previous.IsVisible))
            {
                var separator = new Separator();
                separator.Bind(Visual.IsVisibleProperty, item.GetObservable(Visual.IsVisibleProperty));
                result.Add(separator);
            }
            result.Add(item);
        }
        return result;
    }

    private static IReadOnlyList<Control> Blocks(params IEnumerable<Control>[] blocks)
    {
        List<Control> result = [];
        foreach (var block in blocks)
        {
            Control[] items = block.ToArray();
            if (items.Length == 0) continue;
            if (result.Count > 0) result.Add(new Separator());
            result.AddRange(items);
        }
        return result;
    }
}
