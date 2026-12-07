using System;
using System.Linq;
using Avalonia.Input;
using MeowChan.Desktop.Controls;

namespace MeowChan.Desktop.Commands;

internal enum TagKeyLayer { Field, Chip, Strip, Picture }
internal enum TagKeyAction { Text, Surface, QuickTag, Walk, Rating, Playback, FocusField, Blocked, PassToGallery }

internal readonly record struct TagKeyDecision(TagKeyAction Action, string? CommandId = null, QuickTagKeyRoute Route = default, int Stars = 0);

/// <summary>Classifies a key before the gallery can interpret it as a decision or navigation.</summary>
internal static class TagKeyScope
{
    internal const string WalkContext = "gallery-tagging";
    internal const string Done = "tags.queue.done-next";
    internal const string Skip = "tags.queue.skip";
    internal const string Back = "tags.queue.back";
    internal const string PlayPause = "tags.queue.play-pause";

    internal static bool FieldRatingOrPlaybackKey(KeyEventArgs key, bool empty, bool listOpen) =>
        empty && !listOpen && key.KeyModifiers == KeyModifiers.Shift
        && (key.Key == Key.Space || (key.Key is >= Key.D0 and <= Key.D5 || key.Key is >= Key.NumPad0 and <= Key.NumPad5)
            && (key.KeySymbol == null || !key.KeySymbol.Any(char.IsDigit)));

    internal static bool FieldOwnsKey(KeyEventArgs key, bool empty, bool composing, bool listOpen, ShortcutPlatform platform) =>
        composing || !FieldRatingOrPlaybackKey(key, empty, listOpen) && QuickTagKeys.FieldOwnsCharacter(key, platform);

    internal static bool ChipOwnsCharacter(KeyEventArgs key, ShortcutPlatform platform) =>
        QuickTagKeys.FieldOwnsCharacter(key, platform);

    internal static TagKeyDecision Classify(bool scopeActive, TagKeyLayer layer, bool fieldEmpty, bool composing, bool listOpen,
        KeyEventArgs key, EffectiveShortcutBindings bindings, string context = "gallery", bool walkActive = false, bool navigation = true)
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
            if (bindings.Matches(key, PlayPause, WalkContext) || picture && bindings.Matches(key, "video.play-pause", context))
                return new(TagKeyAction.Playback);
            if (fieldException) return new(TagKeyAction.Text);
        }

        // A queue decision requires a chord inside the writing layer, even if a saved binding is a single key.
        bool chord = (key.KeyModifiers & (KeyModifiers.Alt | KeyModifiers.Control | KeyModifiers.Meta)) != 0;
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
        if (QuickTagKeys.RouteCommand(key, focus, listOpen, fieldEmpty, navigation, bindings, context) is { Action: not QuickTagKeyAction.None } route)
            return new(TagKeyAction.QuickTag, Route: route);
        return new(picture ? TagKeyAction.PassToGallery : TagKeyAction.Surface);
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
