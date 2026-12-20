using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Input;
using MeowChan.Desktop.Controls;

namespace MeowChan.Desktop.Commands;

internal enum TagKeyLayer { Field, Chip, Strip, Picture }
internal enum TagKeyAction { Text, Surface, QuickTag, Walk, Rating, Playback, FocusField, TypeIntoField, Blocked, PassToGallery }

internal readonly record struct TagKeyDecision(TagKeyAction Action, string? CommandId = null, QuickTagKeyRoute Route = default, int Stars = 0);

/// <summary>Classifies a key before the gallery can interpret it as a decision or navigation.</summary>
internal static class TagKeyScope
{
    internal const string WalkContext = "gallery-tagging";
    internal const string Done = "tags.queue.done-next";
    internal const string Skip = "tags.queue.skip";
    internal const string Back = "tags.queue.back";
    internal const string PlayPause = "tags.queue.play-pause";

    internal static IReadOnlySet<string> BlockedInScope { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "gallery.show-in-thread", "media.rating.edit", "media.details", "media.sidebar.info", "media.queue.add", "media.similar.find"
    };

    internal static bool UsesGalleryPicture(string id) => id != "gallery.open" && !BlockedInScope.Contains(id)
        && (id == "window.fullscreen" || EffectiveShortcutBindings.ExecutionContexts(id).Contains("gallery", StringComparer.Ordinal));

    internal static bool FieldRatingOrPlaybackKey(KeyEventArgs key, bool empty, bool listOpen) =>
        empty && !listOpen && key.KeyModifiers == KeyModifiers.Shift
        && (key.Key == Key.Space || (key.Key is >= Key.D0 and <= Key.D5 || key.Key is >= Key.NumPad0 and <= Key.NumPad5)
            && (key.KeySymbol == null || !key.KeySymbol.Any(char.IsDigit)));

    internal static bool FieldOwnsKey(KeyEventArgs key, bool empty, bool composing, bool listOpen, ShortcutPlatform platform) =>
        composing || !FieldRatingOrPlaybackKey(key, empty, listOpen) && QuickTagKeys.FieldOwnsCharacter(key, platform);

    internal static bool AllowsShellChord(KeyEventArgs key, ShortcutPlatform platform, bool composing) =>
        !composing && CommandBindings.IsTextSafeChord(key) && !TextEntryKeys.TypesText(key, platform);

    internal static bool ChipOwnsCharacter(KeyEventArgs key, ShortcutPlatform platform) =>
        QuickTagKeys.FieldOwnsCharacter(key, platform);

    internal static TagKeyDecision Classify(bool scopeActive, TagKeyLayer layer, bool fieldEmpty, bool composing, bool listOpen,
        KeyEventArgs key, EffectiveShortcutBindings bindings, string context = "gallery", bool walkActive = false, bool navigation = true,
        bool video = false)
    {
        if (!scopeActive) return new(TagKeyAction.PassToGallery);
        bool inField = layer == TagKeyLayer.Field;
        bool picture = layer == TagKeyLayer.Picture;
        bool fieldException = inField && FieldRatingOrPlaybackKey(key, fieldEmpty, listOpen);
        if (inField && FieldOwnsKey(key, fieldEmpty, composing, listOpen, bindings.Platform))
            return new(TagKeyAction.Text);

        if (picture || fieldException)
        {
            if (Rating(key, bindings, context) is { } rating) return rating;
            if (bindings.Matches(key, PlayPause, WalkContext)) return new(TagKeyAction.Playback, PlayPause);
            if (picture && bindings.Matches(key, "video.play-pause", context)) return new(TagKeyAction.Playback, "video.play-pause");
            if (fieldException) return new(TagKeyAction.Text);
        }

        // A queue decision requires a chord inside the writing layer, even if a saved binding is a single key.
        bool chord = key.KeyModifiers != KeyModifiers.None;
        if (walkActive && (picture || chord))
        {
            if (!listOpen && bindings.Matches(key, QuickTagCommands.CommitNext, context))
                return new(TagKeyAction.Walk, QuickTagCommands.CommitNext);
            if (bindings.Matches(key, QuickTagCommands.StampApply, context))
                return new(TagKeyAction.Walk, QuickTagCommands.StampApply);
            if ((!inField || fieldEmpty && !listOpen) && bindings.Matches(key, Done, WalkContext))
                return new(TagKeyAction.Walk, Done);
            if (bindings.Matches(key, Skip, WalkContext)) return new(TagKeyAction.Walk, Skip);
            if (picture && bindings.Matches(key, Back, WalkContext)) return new(TagKeyAction.Walk, Back);
        }

        QuickTagFocus focus = inField ? QuickTagFocus.Field : QuickTagFocus.Other;
        var (commandId, route) = QuickTagKeys.ResolveCommand(key, focus, listOpen, fieldEmpty, navigation, bindings, context, picture: picture && navigation);
        if (commandId != null) return new(TagKeyAction.QuickTag, commandId, route);
        if (!picture) return new(TagKeyAction.Surface);
        if (navigation && bindings.Matches(key, QuickTagCommands.FocusField, WalkContext))
            return new(TagKeyAction.FocusField, QuickTagCommands.FocusField);
        if (navigation && key.Key == Key.Tab && key.KeyModifiers == KeyModifiers.None)
            return new(TagKeyAction.FocusField);
        if (navigation && walkActive && TextEntryKeys.TypesText(key, bindings.Platform)
            && !CommandCatalog.All.Any(command =>
                (UsesGalleryPicture(command.Id) && (video || !command.Id.StartsWith("video.", StringComparison.Ordinal))
                    && bindings.Matches(key, command.Id, context))
                || EffectiveShortcutBindings.ExecutionContexts(command.Id).Contains(WalkContext, StringComparer.Ordinal)
                    && bindings.Matches(key, command.Id, WalkContext)))
            return new(TagKeyAction.TypeIntoField);
        if (navigation)
            foreach (string command in BlockedInScope)
                if (bindings.Matches(key, command, context)) return new(TagKeyAction.Blocked, command);
        return new(TagKeyAction.PassToGallery);
    }

    internal static IReadOnlyList<ShortcutGesture> RatingGestures(int stars, EffectiveShortcutBindings bindings, string? context, bool shifted)
    {
        string id = stars == 0 ? "media.rating.clear" : "media.rating.set-" + stars;
        return bindings.For(id).Where(gesture => !bindings.IsYielded(id, gesture, context))
            .Where(gesture => !shifted || gesture.Resolve(bindings.Platform) is { KeyModifiers: KeyModifiers.Shift } key
                && (key.Key is >= Key.D0 and <= Key.D5 || key.Key is >= Key.NumPad0 and <= Key.NumPad5)).ToArray();
    }

    internal static string? RatingRange(EffectiveShortcutBindings bindings, string? context, bool shifted)
    {
        ShortcutPlatform platform = bindings.Platform;
        var gestures = Enumerable.Range(1, 5).Select(stars =>
        {
            var choices = RatingGestures(stars, bindings, context, shifted);
            var usual = choices.FirstOrDefault(gesture => gesture.Resolve(platform) is { } key && key.Key == Key.D0 + stars
                && key.KeyModifiers == (shifted ? KeyModifiers.Shift : KeyModifiers.None));
            return usual ?? choices.FirstOrDefault();
        }).ToArray();
        if (gestures.Select((gesture, index) => gesture?.Resolve(platform) is { } key && key.Key == Key.D1 + index
                && key.KeyModifiers == (shifted ? KeyModifiers.Shift : KeyModifiers.None)).All(usual => usual))
            return gestures[0]!.Display(platform) + "–5";
        string text = string.Join(" / ", gestures.OfType<ShortcutGesture>().Select(gesture => gesture.Display(platform)));
        return text.Length == 0 ? null : text;
    }

    private static TagKeyDecision? Rating(KeyEventArgs key, EffectiveShortcutBindings bindings, string context)
    {
        if (bindings.Matches(key, "media.rating.clear", context)) return new(TagKeyAction.Rating, "media.rating.clear");
        for (int stars = 1; stars <= 5; stars++)
        {
            string id = "media.rating.set-" + stars;
            if (bindings.Matches(key, id, context)) return new(TagKeyAction.Rating, id, Stars: stars);
        }
        return null;
    }
}
