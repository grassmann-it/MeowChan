using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Input;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Commands;

/// <summary>Point-of-use help from the same snapshot and execution context as routing.</summary>
internal static class ShortcutHelp
{
    internal static string Commands(string context, params string[] ids) =>
        Commands(context, OperatingSystem.IsMacOS(), ShortcutService.Current, ids);

    internal static string Commands(string context, bool macOS, EffectiveShortcutBindings bindings, params string[] ids) =>
        string.Join("\n", ids.Select(id => (Id: id, Keys: CommandCatalog.ShortcutTooltipDisplay(id, macOS, context, bindings)))
            .Where(item => item.Keys != null)
            .Select(item => ActionLabel(item.Id, context) + " · " + item.Keys));

    internal static string ActionLabel(string id, string? area) =>
        ContextualActionLabel(id, area) ?? CommandCatalog.Label(id);

    internal static string? ContextualActionLabel(string id, string? area)
    {
        if (id != "media.sidebar.autohide" || (area != null && area != ShortcutGroups.Gallery)) return null;
        string gallery = CommandCatalog.Label("gallery.post-overlay-toggle");
        if (area == ShortcutGroups.Gallery) return gallery;
        string label = CommandCatalog.Label(id);
        return $"{label} ({ShortcutGroups.Label(ShortcutGroups.Reader)} / {ShortcutGroups.Label("media")}) · {gallery} ({ShortcutGroups.Label(ShortcutGroups.Gallery)})";
    }

    internal static string? GalleryPostPanelKeys()
    {
        bool macOS = OperatingSystem.IsMacOS();
        string[] keys = CommandCatalog.TooltipGestures("media.sidebar.autohide", macOS, "gallery")
            .Concat(CommandCatalog.TooltipGestures("gallery.post-overlay-toggle", macOS, "gallery"))
            .Distinct(StringComparer.Ordinal).ToArray();
        return keys.Length == 0 ? null : string.Join(" / ", keys);
    }

    internal static bool ActsHere(string id, ShortcutGesture gesture, string context, EffectiveShortcutBindings bindings)
    {
        if (bindings.IsYielded(id, gesture, context)) return false;
        // The archive and download rows route reading before opening the gallery.
        if (id == "gallery.open" && context is "archive" or "downloads"
            && bindings.For("thread.read").Any(read => EffectiveShortcutBindings.Equivalent(read, gesture, bindings.Platform)
                && !bindings.IsYielded("thread.read", read, context)))
            return false;
        if (context == TagKeyScope.WalkContext && (TagKeyScope.BlockedInScope.Contains(id)
            || !TagKeyScope.UsesGalleryPicture(id) && !EffectiveShortcutBindings.ExecutionContexts(id).Any(scope => scope == TagKeyScope.WalkContext || scope == "shell")))
            return false;
        if (!id.StartsWith("video.", StringComparison.Ordinal) || context is not ("reader" or "media")) return true;
        // These surfaces deliberately route video after their own commands, not through
        // the catalogue's conflict map. Ask those very ownership policies as routing does.
        if (!ReaderVideoKeys.IsVideoCommand(id)) return false;
        var key = gesture.Resolve(bindings.Platform);
        var press = new Avalonia.Input.KeyEventArgs { Key = key.Key, KeyModifiers = key.KeyModifiers, KeySymbol = gesture.Symbol };
        bool Matches(string command) => bindings.Matches(press, command, context);
        return !(context == "reader" ? ReaderVideoKeys.ReaderClaims(Matches) : MediaPanelKeys.PageClaims(Matches));
    }

    internal static string? TaggingAvailability(string id) =>
        TagKeyScope.BlockedInScope.Contains(id) ? Texts.T("tags.quick.scope.inactive") : null;

    internal static (string[] Writing, string[] Picture, string? PlatformNote) TaggingLayers(EffectiveShortcutBindings bindings, bool walk)
    {
        ShortcutPlatform platform = bindings.Platform;
        string? Keys(string id, bool picture, string context) =>
            Join(bindings.For(id).Where(gesture => ActsHere(id, gesture, context, bindings))
                .Where(gesture => picture || !bindings.IsPictureOnlyTagSuggestion(id, gesture)
                    && (id != TagKeyScope.Skip || gesture.Resolve(platform).KeyModifiers != KeyModifiers.None)));

        string? Join(IEnumerable<ShortcutGesture> gestures)
        {
            string text = string.Join(" / ", gestures.Select(gesture => gesture.Display(platform)));
            return text.Length == 0 ? null : text;
        }

        string[] Column(bool picture)
        {
            List<string> lines = new();
            void Add(string label, string? keys)
            {
                if (keys != null) lines.Add(keys + " · " + label);
            }
            void Command(string id, string context = "gallery") => Add(CommandCatalog.Label(id), Keys(id, picture, context));

            if (!picture)
            {
                lines.Add(Texts.T("tags.quick.help.write"));
                lines.Add(Texts.T("tags.quick.help.chips"));
            }
            else Command(QuickTagCommands.FocusField, TagKeyScope.WalkContext);

            var suggestions = Enumerable.Range(1, QuickTagCommands.SuggestionCount).Select(QuickTagCommands.Suggestion)
                .Select(id => bindings.For(id).Where(gesture => ActsHere(id, gesture, "gallery", bindings))
                    .Where(gesture => picture || !bindings.IsPictureOnlyTagSuggestion(id, gesture)).ToArray()).ToArray();
            int alternatives = suggestions.Select(gestures => gestures.Length).Max();
            for (int slot = 0; slot < alternatives; slot++)
            {
                var (legend, chips) = QuickTagBadges.Legend(suggestions.Select(gestures => gestures.ElementAtOrDefault(slot)).ToArray(), platform);
                if (legend != null) lines.Add(Texts.T("tags.quick.layer.suggestion", legend));
                for (int index = 0; index < chips.Length; index++)
                    if (chips[index] is { } key && (legend == null || key.Length != 1 || !char.IsDigit(key[0])
                        || suggestions[index][slot].Resolve(platform).KeyModifiers == KeyModifiers.None))
                        Add(CommandCatalog.Label(QuickTagCommands.Suggestion(index + 1)), key);
            }

            string? stars = TagKeyScope.RatingRange(bindings, "gallery", shifted: !picture);
            if (stars != null)
                lines.Add(Texts.T("tags.quick.layer.stars", stars) + (picture ? "" : " · " + Texts.T("tags.quick.help.emptyField")));
            Add(CommandCatalog.Label("media.rating.clear"), Join(TagKeyScope.RatingGestures(0, bindings, "gallery", shifted: !picture)));
            if (picture)
            {
                foreach (string color in MeowChan.Ratings.MediaLabelColors.All) Command("media.label." + color);
                foreach (string id in new[] { "favorites.add", "favorites.remove", "favorites.toggle", "gallery.previous", "gallery.next", "video.play-pause" }) Command(id);
            }
            else Add(CommandCatalog.Label(TagKeyScope.PlayPause) + " · " + Texts.T("tags.quick.help.emptyField"),
                Join(bindings.For(TagKeyScope.PlayPause)
                    .Where(gesture => ActsHere(TagKeyScope.PlayPause, gesture, TagKeyScope.WalkContext, bindings)
                        && gesture.Resolve(platform) is { Key: Key.Space, KeyModifiers: KeyModifiers.Shift })));

            foreach (string id in new[] { QuickTagCommands.Next, QuickTagCommands.Previous, QuickTagCommands.MarkNext, QuickTagCommands.MarkPrevious,
                QuickTagCommands.CommitNext, QuickTagCommands.StampApply, QuickTagCommands.CopyPrevious, QuickTagCommands.ThreadSection }) Command(id);
            Add(CommandCatalog.Label(QuickTagCommands.Undo) + (picture ? "" : " · " + Texts.T("tags.quick.help.emptyField")),
                Keys(QuickTagCommands.Undo, picture, "gallery"));
            if (walk)
            {
                Command(TagKeyScope.Skip, TagKeyScope.WalkContext);
                if (picture)
                {
                    Command(TagKeyScope.Back, TagKeyScope.WalkContext);
                    Command(TagKeyScope.PlayPause, TagKeyScope.WalkContext);
                    Command(TaggingCardCommands.Toggle, TagKeyScope.WalkContext);
                    lines.Add(Texts.T("tags.quick.help.cards"));
                }
            }
            lines.Add(Texts.T(picture ? "tags.quick.layer.escapePicture" : "tags.quick.layer.escapeWriting"));
            return lines.ToArray();
        }
        return (Column(false), Column(true), platform == ShortcutPlatform.MacOS ? Texts.T("tags.quick.help.macOption") : null);
    }

    internal static string Append(string text, string help) => help.Length == 0 ? text : text + "\n" + help;
}
