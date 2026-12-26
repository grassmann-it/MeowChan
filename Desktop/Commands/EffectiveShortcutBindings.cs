using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using Avalonia.Input;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Commands;

public enum ShortcutPlatform { Windows, Linux, MacOS }
public sealed record ShortcutGesture(string Key, IReadOnlyList<string> Modifiers, string? Symbol = null)
{
    internal const string MacCommand = "⌘";

    public static ShortcutGesture Parse(string text)
    {
        var parts = text.Split('+');
        string key = parts[^1];
        key = key switch { "," => "OemComma", "Plus" => "OemPlus", "Minus" => "OemMinus", _ => key };
        if (key.Length == 1 && char.IsAsciiDigit(key[0])) key = "D" + key;
        return new(key, Array.AsReadOnly(parts[..^1]));
    }

    internal static ShortcutGesture Read(JsonElement gesture) => new(
        gesture.GetProperty("Key").GetString()!,
        Array.AsReadOnly(gesture.GetProperty("Modifiers").EnumerateArray().Select(modifier => modifier.GetString()!).ToArray()),
        gesture.TryGetProperty("Symbol", out var symbol) ? symbol.GetString() : null);

    public KeyGesture Resolve(ShortcutPlatform platform)
    {
        KeyModifiers mods = KeyModifiers.None;
        foreach (var m in Modifiers) mods |= m switch
        { "Primary" => platform == ShortcutPlatform.MacOS ? KeyModifiers.Meta : KeyModifiers.Control,
          "Control" or "Ctrl" => KeyModifiers.Control, "Meta" => KeyModifiers.Meta,
          "Alt" => KeyModifiers.Alt, "Shift" => KeyModifiers.Shift, _ => throw new ShortcutIssueReason("unknownModifier", "Unknown modifier: " + m, m).ToException() };
        if (Key is "ImeProcessed" or "DeadCharProcessed" or "System") throw new ShortcutIssueReason("imeKey", "IME keys cannot be shortcuts / IME-Tasten sind keine Kürzel").ToException();
        if (string.IsNullOrEmpty(Key) || !Enum.TryParse<Avalonia.Input.Key>(Key, out var key) || !Enum.IsDefined(key) || char.IsDigit(Key[0]) || key is Avalonia.Input.Key.None or Avalonia.Input.Key.LeftCtrl or Avalonia.Input.Key.RightCtrl or Avalonia.Input.Key.LeftAlt or Avalonia.Input.Key.RightAlt or Avalonia.Input.Key.LeftShift or Avalonia.Input.Key.RightShift or Avalonia.Input.Key.LWin or Avalonia.Input.Key.RWin)
            throw new ShortcutIssueReason("unknownKey", "Unknown key or modifier-only gesture: " + Key, Key).ToException();
        return new(key, mods);
    }
    public string Display(ShortcutPlatform platform) =>
        string.Join(platform == ShortcutPlatform.MacOS ? "" : "+", DisplayParts(platform));

    /// <summary>The keys of <see cref="Display"/> one by one (modifiers, then the key): the keycaps of the shortcuts window.
    /// Joined with "+" (Apple: without separator) they give exactly <see cref="Display"/>.</summary>
    public IReadOnlyList<string> DisplayParts(ShortcutPlatform platform)
    {
        var resolved = Resolve(platform);
        if (platform == ShortcutPlatform.MacOS) return DisplayMac(resolved);
        // Key names follow the interface language (German: Strg, Umschalt, Entf, Pfeil hoch, Num 0; KeyNames); the stored gesture stays unchanged.
        return Array.AsReadOnly(Modifiers.Select(m => m is "Primary" or "Control" or "Ctrl" ? Texts.T("key.ctrl")
            : m == "Shift" ? Texts.T("key.shift") : m).Append(Symbol ?? FormatStandardKey(Key)).ToArray());
    }

    /// <summary>
    /// Formats an Avalonia <see cref="KeyGesture"/> into keycap parts for <paramref name="platform"/>, including
    /// live modifier-only previews (<see cref="Avalonia.Input.Key.None"/> or a physical modifier key while held in
    /// Ursa 2.3.1's <c>KeyGestureInput</c>). macOS uses Apple order and glyphs (<c>⌃ ⌥ ⇧ ⌘</c>); Windows and Linux
    /// use the localized key names (<c>Ctrl</c>/<c>Strg</c>, <c>Shift</c>/<c>Umschalt</c>, etc.).
    /// </summary>
    internal static IReadOnlyList<string> DisplayParts(KeyGesture gesture, ShortcutPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(gesture);
        KeyModifiers mods = gesture.KeyModifiers;
        KeyModifiers keyModifier = gesture.Key switch
        {
            Avalonia.Input.Key.LeftCtrl or Avalonia.Input.Key.RightCtrl => KeyModifiers.Control,
            Avalonia.Input.Key.LeftAlt or Avalonia.Input.Key.RightAlt => KeyModifiers.Alt,
            Avalonia.Input.Key.LeftShift or Avalonia.Input.Key.RightShift => KeyModifiers.Shift,
            Avalonia.Input.Key.LWin or Avalonia.Input.Key.RWin => KeyModifiers.Meta,
            _ => KeyModifiers.None
        };
        bool modifierOnly = keyModifier != KeyModifiers.None || gesture.Key == Avalonia.Input.Key.None;
        mods |= keyModifier;
        List<string> parts = new(5);
        if (platform == ShortcutPlatform.MacOS)
        {
            if (mods.HasFlag(KeyModifiers.Control)) parts.Add("⌃");
            if (mods.HasFlag(KeyModifiers.Alt)) parts.Add("⌥");
            if (mods.HasFlag(KeyModifiers.Shift)) parts.Add("⇧");
            if (mods.HasFlag(KeyModifiers.Meta)) parts.Add(MacCommand);
            if (!modifierOnly) parts.Add(FormatMacKey(gesture.Key.ToString()));
        }
        else
        {
            if (mods.HasFlag(KeyModifiers.Control)) parts.Add(Texts.T("key.ctrl"));
            if (mods.HasFlag(KeyModifiers.Meta)) parts.Add("Meta");
            if (mods.HasFlag(KeyModifiers.Alt)) parts.Add("Alt");
            if (mods.HasFlag(KeyModifiers.Shift)) parts.Add(Texts.T("key.shift"));
            if (!modifierOnly) parts.Add(FormatStandardKey(gesture.Key.ToString()));
        }
        return parts.AsReadOnly();
    }

    private static string FormatStandardKey(string rawKey)
    {
        string key = rawKey.StartsWith("D", StringComparison.Ordinal) && rawKey.Length == 2 && char.IsDigit(rawKey[1]) ? rawKey[1..] : rawKey;
        return key switch
        {
            "OemComma" => ",", "OemPeriod" => ".", "OemPlus" => "+", "OemMinus" => "−",
            "OemOpenBrackets" => "[", "OemCloseBrackets" => "]", _ => KeyNames.Localized(key) ?? key
        };
    }

    // Apple's order and glyphs: ⌃ ⌥ ⇧ ⌘ directly before the key, no "+". A typed symbol such as "?" already carries
    // its Shift (⌘? and not ⇧⌘/). Function keys are marked because an Apple keyboard needs Fn for them by default.
    private IReadOnlyList<string> DisplayMac(KeyGesture resolved)
    {
        KeyModifiers mods = resolved.KeyModifiers;
        List<string> parts = new();
        if (mods.HasFlag(KeyModifiers.Control)) parts.Add("⌃");
        if (mods.HasFlag(KeyModifiers.Alt)) parts.Add("⌥");
        if (mods.HasFlag(KeyModifiers.Shift) && Symbol == null) parts.Add("⇧");
        if (mods.HasFlag(KeyModifiers.Meta)) parts.Add(MacCommand);
        parts.Add(Symbol ?? FormatMacKey(Key));
        return parts.AsReadOnly();
    }

    private static string FormatMacKey(string rawKey) => rawKey switch
    {
        "Back" => "⌫", "Delete" => "⌦", "Enter" or "Return" => "↩", "Escape" => "⎋", "Space" => "␣", "Tab" => "⇥",
        "Left" => "←", "Right" => "→", "Up" => "↑", "Down" => "↓", "PageUp" or "Prior" => "⇞", "PageDown" or "Next" => "⇟",
        "Home" => "↖", "End" => "↘", "OemComma" => ",", "OemPeriod" => ".", "OemPlus" => "+", "OemMinus" => "−", "Apps" => "Menu",
        "OemOpenBrackets" => "[", "OemCloseBrackets" => "]",
        _ when rawKey.Length == 2 && rawKey[0] == 'D' && char.IsDigit(rawKey[1]) => rawKey[1..],
        _ when rawKey.Length >= 2 && rawKey[0] == 'F' && int.TryParse(rawKey.AsSpan(1), out _) => rawKey + " (Fn)",
        _ => rawKey.ToUpperInvariant()
    };
}
public sealed record ShortcutIssue(string CommandId, string Message, string? OtherCommandId = null, bool BlocksSave = true)
{
    // Message remains the legacy public diagnostic; presentation uses this retained
    // reason instead. Caller-created issues without a reason stay raw diagnostics.
    internal ShortcutIssueReason? Reason { get; init; }
    // Presentation provenance must not change the public record's value identity.
    public bool Equals(ShortcutIssue? other) => other is not null && CommandId == other.CommandId
        && Message == other.Message && OtherCommandId == other.OtherCommandId && BlocksSave == other.BlocksSave;
    public override int GetHashCode() => HashCode.Combine(CommandId, Message, OtherCommandId, BlocksSave);
    internal static ShortcutIssue FromReason(string commandId, ShortcutIssueReason reason,
        string? otherCommandId = null, bool blocksSave = true)
        => new(commandId, reason.LegacyMessage, otherCommandId, blocksSave) { Reason = reason };
}

// No translated strings or language state in validation. Preserve the original
// FormatException type/message and arbitrary framework diagnostics; never infer a
// host reason by parsing exception prose. Arguments are copied, read-only raw data.
internal sealed class ShortcutIssueReason
{
    private static readonly object ExceptionKey = new();
    internal ShortcutIssueReason(string? code, string legacyMessage, params string?[] arguments)
    { Code = code; LegacyMessage = legacyMessage; Arguments = Array.AsReadOnly(arguments.ToArray()); }
    internal string? Code { get; }
    internal string LegacyMessage { get; }
    internal IReadOnlyList<string?> Arguments { get; }
    internal ShortcutPlatform? Platform { get; init; }
    internal FormatException ToException()
    {
        var exception = new FormatException(LegacyMessage);
        exception.Data[ExceptionKey] = this;
        return exception;
    }
    internal static ShortcutIssueReason FromException(Exception exception)
        => exception.Data[ExceptionKey] as ShortcutIssueReason ?? new(null, exception.Message);
}

/// <summary>Immutable validated view. No conflicting gesture has an arbitrary winner.</summary>
public sealed class EffectiveShortcutBindings
{
    private static long _nextVersion;
    /// <summary>Revision of the default table. Raise it, and list the command in
    /// <see cref="DefaultChangedInRevision"/>, whenever a default gesture is added to or changed on a command.</summary>
    public const int DefaultsRevision = 52;
    /// <summary>Command ids that existed in an earlier build and were removed on purpose.
    /// A saved binding for one is dead data, not a typo: <see cref="Build"/> skips it without an issue and the next save drops it
    /// (<see cref="ShortcutBindingsSection.WithoutRetired"/>). A truly unknown id is still reported and kept. The defaults revision does not change.</summary>
    internal static readonly IReadOnlySet<string> RetiredCommands = new HashSet<string>(StringComparer.Ordinal)
    {
        "media.panel.previous", "media.panel.next", CommandCatalog.RetiredArchiveDelete,
        "dock.bottom.toggle", "dock.bottom.toggle-full", "archive.check-local-files",
    };
    /// <summary>Commands whose default gesture set was introduced or changed after profiles with saved
    /// bindings may already exist, with the revision that did it. A new default on such a command yields to
    /// a saved binding of another command instead of silencing both; entries are never removed because a
    /// saved binding can date from any earlier revision (including frozen "add another shortcut" lists).</summary>
    private static readonly IReadOnlyDictionary<string, int> DefaultChangedInRevision = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        [TagKeyScope.Skip] = 45, [QuickTagCommands.FocusField] = 45,
        // The Reader Groups redesign added these after revision 43, in the member list's own modal context.
        ["reader-groups.move-up"] = 44, ["reader-groups.move-down"] = 44,
        ["details.size.larger"] = 44, ["details.size.smaller"] = 44, ["details.size.full"] = 44,
        [CommandCatalog.BooruSelectResult] = 43, [CommandCatalog.BooruRevealPreview] = 43,
        ["post-bookmarks.open-manager"] = 42,
        ["archive.refresh"] = 41, ["archive.post-link"] = 41,
        // Revision 40: the Media default moves a file to trash. The tagging list keeps its queue default.
        [CommandCatalog.MoveMediaToTrash] = 40, ["tagging.remove"] = 40,
        ["gallery.first"] = 38, ["gallery.last"] = 38,
        // Revision 38 (K1): macOS tag suggestions move from Option+1..9 (types text in the field) to Control+1..9;
        // the four previously unbound tagging commands and the new "Copy tags from previous media" command get yielding defaults.
        ["tagging.start"] = 38, ["tagging.mark-open"] = 38, ["tagging.tag-together"] = 38,
        ["media.next-untagged"] = 38, ["tags.quick.copy-previous"] = 38,
        ["media.similar.find"] = 38,
        ["media.select-invert"] = 38,
        ["booru.tabs.new"] = 38, ["booru.tabs.close"] = 38, ["booru.tabs.previous"] = 38, ["booru.tabs.next"] = 38,
        ["booru.preview-privacy"] = 37,
        ["booru.tabs.reopen"] = 36,
        ["workspace.command-palette"] = 35,
        ["reader.history-forward"] = 34,
        ["window.close"] = 33, ["menu.context-open"] = 33,
        ["gallery.background"] = 32,
        ["reader.thread-menu"] = 31,
        ["booru.search.watch"] = 30, ["booru.search.download-all"] = 30,
        ["plugins.watches"] = 29,
        ["tagging.stamp"] = 28, ["settings.more"] = 28,
        ["gallery.post-overlay-toggle"] = 27, ["gallery.layout.info"] = 27,
        ["media.sidebar.info"] = 26,
        ["booru.search.submit"] = 25, ["booru.search.alternate"] = 25,
        // Revision 24 (Lightroom rating keys): 1 to 5 rate and 0 removes the rating (Shift+1 to Shift+5 and Shift+0 stay as the second key); Fit gains Primary+0
        // while the bare 0 and 1 of Fit and 1:1 are given up (NumPad0 and NumPad1 stay). The rating ids are listed below since revision 9: a saved binding of another
        // command on a digit wins over the new default.
        ["gallery.fit"] = 24, ["gallery.actual-size"] = 24,
        // Revision 24: the colour labels on the bare digits 6 to 9 (Lightroom); like every new default they yield to a saved binding of another command.
        ["media.label.red"] = 24, ["media.label.yellow"] = 24, ["media.label.green"] = 24, ["media.label.blue"] = 24,
        ["gallery.open"] = 23,
        ["video.volume-up"] = 22, ["video.volume-down"] = 22,
        // (favorites.add and favorites.remove: revision 1, now listed with revision 20 below.)
        // (navigation.media, rules and sources: revision 2, now listed with revision 15 below.)
        ["navigation.statistics"] = 2, ["input.focus-media-search"] = 2, ["input.focus-settings-search"] = 2, ["input.focus-diagnostics-search"] = 2,
        ["thread.favorite-toggle"] = 2, ["thread.tags"] = 2,
        ["archive.filters-toggle"] = 2, ["board.filters"] = 2, ["media.select-all"] = 2,
        // macOS standards of revision 2 (Defaults(command, MacOS)).
        ["viewer.shortcut-help"] = 2, ["watch.remove"] = 2,
        ["thread.details"] = 2, ["watch.check"] = 2, ["watch.retry-media"] = 2, ["archive.previous-page"] = 2,
        ["archive.next-page"] = 2, ["media.return"] = 2,
        // New in revision 2: find next / previous in the large reader.
        ["reader.find-next"] = 2, ["reader.find-previous"] = 2,
        // New single keys and chords of the gallery and the media page.
        ["gallery.slideshow-toggle"] = 22, ["media.details"] = 2, ["media.rating.edit"] = 2,
        ["media.export-original"] = 2, ["media.show-in-folder"] = 2,
        // One Back gesture and one page gesture for several commands that never apply at the same time.
        ["reader.history-back"] = 2, ["gallery.return"] = 2, ["pagination.previous"] = 2, ["pagination.next"] = 2,
        ["window.minimize"] = 2,
        // New in revision 3: shortcuts for actions that had none (UX flows AP13).
        ["navigation.continue-reading"] = 3, ["import.open"] = 3, ["reader.show-new-posts"] = 3,
        ["watch.follow-live"] = 3, ["diagnostics.retry-selection"] = 3,
        // New in revision 4: Primary+6 and Primary+7 swapped (Plugins is the 6th page, Diagnostics the 7th, MainPageOrder), and media tags moved from
        // Primary+T to Primary+Shift+T (thread tags keep Primary+T). Both yield to a saved binding of another command, like every changed default.
        ["navigation.plugins"] = 4, ["navigation.diagnostics"] = 4, ["media.tags.edit"] = 4,
        // New in revision 5: viewer quick wins (seek, mute, speed, frame snapshot).
        // (video.mute: revision 5, now listed with revision 20 below.)
        ["video.seek-back"] = 22, ["video.seek-forward"] = 22, ["video.seek-back-far"] = 5,
        ["video.seek-forward-far"] = 5, ["video.speed-reset"] = 22,
        ["video.snapshot"] = 22,
        // New in revision 6: quick tagging in the gallery tag panel and the tag popover (QuickTagCommands). Not yet wired
        // commands are inactive (CommandDefinition.IsAwaitingHandler), their defaults already yield like any new default.
        ["tags.quick.next"] = 6, ["tags.quick.previous"] = 6, ["tags.quick.commit-next"] = 6, ["tags.quick.mark-next"] = 6,
        ["tags.quick.mark-previous"] = 6, ["tags.quick.undo"] = 6, ["tags.quick.thread-section"] = 6, ["tags.quick.stamp-apply"] = 6,
        ["tags.quick.suggestion-1"] = 45, ["tags.quick.suggestion-2"] = 45, ["tags.quick.suggestion-3"] = 45,
        ["tags.quick.suggestion-4"] = 45, ["tags.quick.suggestion-5"] = 45, ["tags.quick.suggestion-6"] = 45,
        ["tags.quick.suggestion-7"] = 45, ["tags.quick.suggestion-8"] = 45, ["tags.quick.suggestion-9"] = 45,
        // New in revision 7: Diagnostics and Statistics are segments of one Status page (MainPageOrder). Status takes Primary+7 and
        // yields to a saved binding of another command; Diagnostics and Statistics lose their digits (Primary+8 is free) and
        // keep any binding the user saved for them.
        // (navigation.status: revision 7, now listed with revision 15 below.)
        // New in revision 8: the own Booru page takes the previously free Primary+6. A persisted
        // navigation.plugins=Primary+6 override therefore keeps winning over the new default.
        // (navigation.booru: revision 8, now listed with revision 15 below.)
        // New in revision 9 (wave3: V1, V3, PT6, R8, M4 and PT3 each raised the table in their own branch; Status took 7, the Booru page 8): the video transport row
        // (A–B loop, next frame).
        ["video.ab-loop"] = 9,
        // New in revision 9: the gallery filmstrip toggle (L until revision 12 gave L to the video repeat; see below).
        // New in revision 9 (PT6, decision E2): Shift+1 to Shift+5 rate and Shift+0 removes the rating, in the gallery, the large reader's
        // media rows and the rating dialog; R stays the dialog. They yield to a saved binding of another command like every new default.
        ["media.rating.set-1"] = 9, ["media.rating.set-2"] = 9, ["media.rating.set-3"] = 9, ["media.rating.set-4"] = 9,
        ["media.rating.set-5"] = 9, ["media.rating.clear"] = 9,
        // New in revision 9: the reader's media sidebar (R8).
        ["reader.sidebar.toggle"] = 9, ["reader.sidebar.previous-media"] = 9, ["reader.sidebar.next-media"] = 9,
        // New in revision 9: the media page's focus mode (M4), Shift+F next to the favourite's F.
        ["media.focus-mode"] = 9,
        // New in revision 9 (PT3): the keys of the tagging mode in the gallery. They live in their own context ("gallery-tagging"), so they
        // never compete with Space, Enter and Backspace of the plain gallery, and yield to a saved binding like every new default.
        ["tags.queue.done-next"] = 22, ["tags.queue.back"] = 9, ["tags.queue.play-pause"] = 9,
        // New in revision 9 (PT2): the list keys of the tagging page. They act only in its queue list (context "tagging") and
        // yield to a saved binding of another command like every new default.
        ["tagging.move-up"] = 9, ["tagging.move-down"] = 9,
        // PT4 (card mode) joins the same revision 9 of the tagging mode (neither is released yet): K and the card keys 1 to 5.
        ["tags.queue.cards"] = 9, ["tags.queue.card-1"] = 9, ["tags.queue.card-2"] = 9, ["tags.queue.card-3"] = 9,
        ["tags.queue.card-4"] = 9, ["tags.queue.card-5"] = 9,
        // New in revision 9 (V4): turning the shown picture or video (Shift+R).
        ["gallery.rotate"] = 9,
        // PT7 (decision on the default key): Q puts the shown medium, or the selected media of the media page, in the tagging queue. Q is free in
        // the contexts it is active in (media page and gallery); it yields to a saved binding of another command like every new default.
        ["media.queue.add"] = 9,
        // G1 (Tom's E3 addition): Shift+T switches the gallery between View and Tag (the tagging mode). Shift+T is free in the gallery
        // (T shows the post in the thread, Primary+Shift+T opens the tag panel); it yields to a saved binding like every new default. The
        // wave-5 integration gives it revision 10, the first one after the defaults already in goal.
        ["gallery.mode-toggle"] = 10,
        // New in revision 11 (F1, footer setting): Ctrl/Cmd+1, 2, 3 ... follow the footer buttons the person chose, from left to right, then the hidden
        // pages (MainPageOrder.Numbering). Every main page can therefore get another digit than before, so each default yields to a saved binding
        // of another command (media, booru, rules, sources and status are listed above from earlier revisions).
        // (navigation.downloads, archive and tagging: revision 11, now listed with revision 15 below.)
        // TG1: Alt+Home and Alt+End send the selected entry of the tagging page to the start or the end of the queue (context "tagging").
        // The wave-6 integration puts them into revision 11 (F1's), the first one after wave 5's 10; they yield like every new default.
        ["tagging.move-first"] = 11, ["tagging.move-last"] = 11,
        // Revision 12 (video keys, on top of the footer package's revision 11): "," and "." seek by the step setting, L repeats the video, the next frame moved to Shift+. and the filmstrip
        // toggle to Shift+L (L is the video repeat). All of them yield to a saved binding of another command like every changed default.
        ["video.step-back"] = 12, ["video.step-forward"] = 12, ["video.loop"] = 12, ["video.frame-step"] = 12, ["gallery.filmstrip-toggle"] = 12,
        // Revision 13 (the gallery key scheme, GalleryShortcutScheme): Shift plus a letter shows or hides a block, plain letters act on the playback.
        // Changed: the post panel P to Shift+P, the slideshow S to D, mute Shift+M to M, the frame snapshot Shift+S to S (video.mute, video.snapshot and
        // gallery.slideshow-toggle are in the table since revisions 2 and 5; their entries stay). New: Shift+H hides the tools, Shift+O switches the
        // controls overlay, and (originally) Shift+I / Shift+N show the info line and the hint row of the Layout menu (GL3, applied when those commands exist). The card mode of the tagging
        // mode moved from K to Shift+K (the cards are a block).
        // "Add favorite" moved from M (now mute) to B; a binding saved for any of them stays untouched. (Revision 20 gave M back to "Add favorite", below; revision 21 dropped B.)
        ["gallery.context-toggle"] = 13, ["gallery.tools-toggle"] = 13, ["gallery.overlay-toggle"] = 13,
        ["gallery.layout.hints"] = 13,
        // Revision 14 (Tom's decision of 15.11.2026): video speed gets the extra keys X (slower) and C (faster), because [ and ] sit behind AltGr on
        // German and French layouts and Ctrl+Alt is not a valid gesture. (Revision 52 below dropped [ ] again; Shift+Backspace, normal speed, stays.) Both commands are listed since revision 5;
        // the entry now says that a saved binding of another command on X or C also wins over the new key.
        // Revision 52 (Tom's decision of 26.12.2026): X and C are the only default keys; [ and ] are no default any more (the catalog key moved to X / C). Saved bindings
        // are overrides only, so no profile data is rewritten: a profile that saved [ or ] (also in a frozen list) for any command keeps it, a profile without its own
        // binding simply loses the brackets, and one that saved X or C for another command keeps that and leaves the speed command without a default key (the entry
        // still makes the default yield to it).
        ["video.speed-down"] = 52, ["video.speed-up"] = 52,
        // Revision 15 (Tom's decision of 15.11.2026): every main page gets a fixed Ctrl/Cmd+Shift+letter next to its footer digit (PageKeyScheme: Downloads D, Archive A,
        // Media E, Tagging K, Booru B, Rules U, Plugins X, Status S). The ids are listed since revision 11 (the digits); the entry now also says that a saved binding
        // of another command on the letter wins over the new default (the letter alone yields, the digit stays). A page whose own gestures the person saved keeps them.
        ["navigation.downloads"] = 15, ["navigation.archive"] = 15, ["navigation.media"] = 15, ["navigation.tagging"] = 15,
        ["navigation.booru"] = 15, ["navigation.rules"] = 15, ["navigation.sources"] = 15, ["navigation.status"] = 15,
        // Revision 16 (interaction audit 1.1.0; revision 15 belongs to the overlay keys of feature/overlay-close-page-keys): Ctrl/Cmd+Plus and
        // Ctrl/Cmd+Minus step the media page's tile size (Ctrl+wheel does the same), Ctrl/Cmd+C copies the selected row of the Diagnostics and the
        // Statistics table (the context menu's "Copy details" / "Copy row"). All four yield to a saved binding of another command like every new default.
        ["media.tile-size.larger"] = 16, ["media.tile-size.smaller"] = 16, ["diagnostics.copy"] = 16, ["statistics.copy-row"] = 16,
        // Revision 17 (reader video keys): the gallery's play / pause, mute, repeat, seek step, speed and next frame keys also run in the reader on the selected
        // post's video (scope Reader added, no new gesture). Their gestures now share the reader's context, so a saved binding of a reader command on one of
        // them wins over the video key (play / pause is new in this table; the others are listed from earlier revisions).
        ["video.play-pause"] = 17,
        // Revision 18 (the Media page's media panel): the same nine video keys also run on the panel's video (scope Media added, no new gesture; their entries
        // above keep the revision that introduced them). On the Media page they give way to its own commands (ConflictContexts, MediaPanelKeys.Route), so a
        // saved Media binding on one of them neither silences the key in the gallery and the reader nor conflicts with it. New: Primary+Shift+M turns the
        // panel on or off, like the reader's media sidebar; it yields to a saved binding of another command like every new default.
        ["media.panel.toggle"] = 18,
        // Revision 19 (Tom's decision #125 of 15.11.2026, from the menu audit): frequent menu actions get a key. The tagging list marks done with D and
        // skipped with S; the reader hides the selected post with H and copies its link with Primary+Shift+C; Primary+Shift+C also copies a medium's file path
        // (media page, gallery, tagging list); Alt+M shows a thread or a tagging entry in Media; Primary+Enter opens the embedded reader's thread in the large
        // reader; Primary+Shift+O opens the gallery's medium with the default program (next to Primary+O, the folder). All of them yield to a saved binding of
        // another command, like every new default.
        ["tagging.mark-done"] = 19, ["tagging.mark-skipped"] = 19, ["post.hide"] = 19, ["post.copy-link"] = 19, ["media.copy-path"] = 19,
        ["thread.show-in-media"] = 19, ["tagging.show-in-media"] = 19, ["reader.expand"] = 22, ["media.open-external"] = 19,
        // Revision 20 (one revision for the quick-win packages of 15.11.2026; each entry yields to a saved binding of another command like every new default):
        // - "menus, delete, Esc": Delete (and Primary+Back on macOS) also acts on the media page, where it removes the selected media that are in the
        //   tagging queue from it (the same command as the tagging list's, now also in the context "media"; introduced in revision 9). It never deletes a file.
        //   The later revision 40 governs the queue command's defaults above.
        // - "mouse and keyboard" (audit V4, V13): Ctrl/Cmd+Plus and Ctrl/Cmd+Minus step the reader's font size, Ctrl/Cmd+0 sets it back to Normal
        //   (Ctrl+wheel does the first two); F5 refreshes the Plugins page (macOS: Cmd+Option+R first and F5 as an extra; not Cmd+R, which
        //   is rules.edit-scope, also on the Plugins page).
        ["reader.font-size.larger"] = 20, ["reader.font-size.smaller"] = 20, ["reader.font-size.reset"] = 20, ["plugins.refresh"] = 20,
        // - reader Space and Enter on the selected post's medium: Enter, until now a fixed content key, is the command "Open medium of the post" (what a click
        //   on the medium does by the choice "Clicking a medium"). Space stays the video's play / pause.
        ["reader.media.activate"] = 20,
        // - tile sizes: Ctrl/Cmd+0 sets the medium tile size where Ctrl/Cmd+Plus and Minus step it (media page and the tagging grid, one setting:
        //   media.tile-size.reset is new; media.tile-size.larger/.smaller, revision 16, now also act in the context "tagging"), and the archive's media
        //   tiles get the same three keys for a size of their own (archive.media-tile-size.*, context "archive").
        ["media.tile-size.reset"] = 20, ["archive.media-tile-size.larger"] = 20, ["archive.media-tile-size.smaller"] = 20, ["archive.media-tile-size.reset"] = 20,
        // - favourites everywhere (Tom's decision of 15.11.2026): M adds and U removes a favourite, F toggles, uniformly in the reader (the medium of the
        //   shared resolver), its media sidebar, the archive's media, the Media page's grid and panel and the gallery (scopes Reader, Media, Archive and
        //   Gallery). (B, a second key of "Add favorite" from revision 13, went in revision 21.) Mute moved from M to Shift+M in every scope (Shift+M was free in all of them).
        //   The revision is extended rather than raised (20 is not released): the three ids only move here, so a saved binding of another command on M,
        //   Shift+M, U or B still wins over the new key, and a saved binding of one of them (a mute on M, say) stays exactly as it was.
        //   F (favorites.toggle) reaches the archive's media for the first time, so it yields there too.
        ["favorites.add"] = 20, ["favorites.remove"] = 20, ["video.mute"] = 20,
        // Revision 21 (Tom's decision #132 of 16.11.2026, sweep S3): B is no longer a second default key of "Add favorite" ("einheitlich M und U"; B only
        // survived from revision 13, when M was mute, and made every star tooltip say "F / M / B"). Taking a default away needs no entry here: nothing
        // new can collide with a saved binding. What a saved profile holds stays exactly as it is: a binding saved for "Add favorite" that lists B
        // (the editor freezes the whole list when a person adds a key) keeps B, and a saved binding of another command on B no longer has a default to
        // silence it (B is free in the gallery, the reader, the Media page and the archive).
        // Revision 22 (UX-LEDGER-17): one gesture, one meaning across tagging, reader and video transport.
        // Changed entries above carry 22; explicit saved bindings remain untouched and new defaults yield to them.
        // Revision 46: Enter opens Tagging media in the gallery. The continue action keeps an independent shortcut.
        ["tagging.continue-here"] = 46,
        ["booru.search.refresh"] = 47,
        ["media.post.toggle"] = 48,
        ["tagging.view"] = 49, ["booru.view"] = 49, ["media.view"] = 49,
        ["gallery.layout-menu"] = 49, ["downloads.view"] = 49, ["reader.quick-settings"] = 49,
        ["booru.source-tags.focus"] = 50, ["media.stage.goto"] = 50,
        // Revision 51: plain F belongs to fullscreen only in the local gallery.
        ["window.fullscreen"] = 51, ["favorites.toggle"] = 51,
    };
    public static IReadOnlyCollection<string> YieldingDefaultCommandIds => DefaultChangedInRevision.Keys.ToArray();
    // Commands whose default changed only in the macOS table: on Windows and Linux their gesture is the old stable one
    // and keeps the ordinary symmetric conflict rule.
    private static readonly HashSet<string> MacOnlyDefaultChanges = new(StringComparer.Ordinal)
    {
        "viewer.shortcut-help", "watch.remove", "thread.details",
        "watch.check", "watch.retry-media", "archive.previous-page", "archive.next-page", "media.return", "window.minimize", "window.close",
        "booru.preview-privacy", "archive.post-link",
        "tags.quick.suggestion-1", "tags.quick.suggestion-2", "tags.quick.suggestion-3", "tags.quick.suggestion-4",
        "tags.quick.suggestion-5", "tags.quick.suggestion-6", "tags.quick.suggestion-7", "tags.quick.suggestion-8", "tags.quick.suggestion-9"
    };
    /// <summary>Whether the default of <paramref name="id"/> yields to saved bindings on <paramref name="platform"/>.</summary>
    public static bool YieldsOn(string id, ShortcutPlatform platform) =>
        DefaultChangedInRevision.ContainsKey(id) && (platform == ShortcutPlatform.MacOS || !MacOnlyDefaultChanges.Contains(id)
            || QuickTagCommands.IsSuggestion(id)); // The original Windows/Linux Alt+digit defaults already yielded.
    /// <summary>Whether an issue deserves the startup warning: only what silences or blocks a binding
    /// (never the informational yield, unknown or not-implemented entries).</summary>
    public static bool NeedsStartupWarning(ShortcutIssue issue)
        => issue.BlocksSave || issue.Reason?.Code == "unsupportedSchema";
    public long Version { get; } = System.Threading.Interlocked.Increment(ref _nextVersion);
    public ShortcutPlatform Platform { get; }
    /// <summary>False when the profile switched the standard single-character shortcuts off.</summary>
    public bool SingleKeyShortcuts { get; }
    public IReadOnlyList<ShortcutIssue> Issues { get; }
    public IReadOnlyDictionary<string, IReadOnlyList<ShortcutGesture>> Gestures { get; }
    public IReadOnlyDictionary<string, IReadOnlyList<ShortcutGesture>> RequestedGestures { get; }
    /// <summary>A default gesture that a saved binding took away in some contexts only: it stays active in the others.</summary>
    private readonly record struct ContextYield(ShortcutGesture Gesture, IReadOnlyList<string> Contexts);
    private readonly Dictionary<string, List<ContextYield>> _contextYields;
    private readonly IReadOnlySet<string> _overrides;
    private readonly IReadOnlyList<ShortcutGesture> _galleryFullscreen;

    private EffectiveShortcutBindings(ShortcutPlatform platform, Dictionary<string, IReadOnlyList<ShortcutGesture>> gestures,
        List<ShortcutIssue> issues, Dictionary<string, IReadOnlyList<ShortcutGesture>> requested, bool singleKeys,
        Dictionary<string, List<ContextYield>> contextYields, IReadOnlySet<string> overrides)
    {
        Platform = platform;
        SingleKeyShortcuts = singleKeys;
        _contextYields = contextYields;
        _overrides = overrides;
        // Keep the gallery alias out of the shell menu and the editable global list. Adding a
        // shortcut freezes that list as a Replace, which would otherwise make F global.
        const string fullscreen = "window.fullscreen";
        _galleryFullscreen = gestures[fullscreen];
        if (!overrides.Contains(fullscreen))
        {
            gestures[fullscreen] = Array.AsReadOnly(gestures[fullscreen].Where(g => !GalleryShortcutScheme.IsFullscreenKey(g)).ToArray());
            requested[fullscreen] = Array.AsReadOnly(requested[fullscreen].Where(g => !GalleryShortcutScheme.IsFullscreenKey(g)).ToArray());
        }
        Gestures = new ReadOnlyDictionary<string, IReadOnlyList<ShortcutGesture>>(gestures);
        Issues = issues.AsReadOnly();
        RequestedGestures = new ReadOnlyDictionary<string, IReadOnlyList<ShortcutGesture>>(requested);
    }

    internal bool IsPictureOnlyTagSuggestion(string id, ShortcutGesture gesture) => Platform == ShortcutPlatform.MacOS
        && QuickTagCommands.IsSuggestion(id) && !_overrides.Contains(id)
        && gesture.Resolve(Platform) is { Key: >= Key.D1 and <= Key.D9, KeyModifiers: KeyModifiers.Alt };

    public static ShortcutPlatform CurrentPlatform => OperatingSystem.IsMacOS() ? ShortcutPlatform.MacOS : OperatingSystem.IsWindows() ? ShortcutPlatform.Windows : ShortcutPlatform.Linux;
    public IReadOnlyList<ShortcutGesture> For(string id) => Gestures.TryGetValue(CommandCatalog.CanonicalId(id), out var value) ? value : Array.Empty<ShortcutGesture>();
    internal IReadOnlyList<ShortcutGesture> For(string id, string? context) =>
        context == "gallery" && id == "window.fullscreen" ? _galleryFullscreen : For(id);

    public string? Display(string id) => For(id).Count == 0 ? null : string.Join(" / ", For(id).Select(g => g.Display(Platform)));
    [ThreadStatic] private static string? _keyContext;
    /// <summary>Tells every <see cref="Matches(KeyEventArgs, string)"/> on this thread, until the scope is disposed, which execution context (see
    /// <see cref="ExecutionContexts"/>) the key is handled in. The gallery's key handler wraps itself in it, so a default that a saved binding of another
    /// page took away stays active there.</summary>
    public static KeyContextScope EnterKeyContext(string context) => new(context);
    /// <summary>The execution context of the key being handled on this thread, or null outside any <see cref="EnterKeyContext"/> scope.</summary>
    internal static string? CurrentKeyContext => _keyContext;
    public readonly struct KeyContextScope : IDisposable
    {
        private readonly string? _previous;
        internal KeyContextScope(string context) { _previous = _keyContext; _keyContext = context; }
        public void Dispose() => _keyContext = _previous;
    }
    /// <summary>Whether the key is a gesture of <paramref name="id"/>. A default that a saved binding took away in some contexts only (see
    /// <see cref="YieldedContexts"/>) counts as not matching when the caller does not say where it runs (<see cref="EnterKeyContext"/>): a saved
    /// binding is never overridden.</summary>
    public bool Matches(KeyEventArgs e, string id) => Matches(e, id, _keyContext);
    /// <summary><see cref="Matches(KeyEventArgs, string)"/> for a caller that knows its execution context (see <see cref="ExecutionContexts"/>): a default that
    /// a saved binding took away elsewhere still matches here, where nothing else has the gesture.</summary>
    public bool Matches(KeyEventArgs e, string id, string? context) => Matches(e, id, context, tagPicture: true);

    internal bool Matches(KeyEventArgs e, string id, string? context, bool tagPicture)
    {
        string canonicalId = CommandCatalog.CanonicalId(id);
        if (!ObjectShortcutApplies(canonicalId, context) ||
            (canonicalId is CommandCatalog.MoveMediaToTrash or CommandCatalog.RestoreFromTrash or CommandCatalog.PurgeTrashSelection
                or CommandCatalog.EmptyTrash or "tagging.remove" or "watch.remove") && CommandRouter.IsNativeInput(e.Source, e.Key))
            return false;
        return For(canonicalId, context).Any(g =>
        {
            var resolved = g.Resolve(Platform);
            return resolved.KeyModifiers == e.KeyModifiers && (resolved.Key == e.Key || g.Symbol != null && g.Symbol == e.KeySymbol)
                && !IsYielded(canonicalId, g, context) && (tagPicture || !IsPictureOnlyTagSuggestion(canonicalId, g));
        });
    }

    internal bool MatchesLocalPreview(KeyEventArgs e, string context) =>
        !e.Handled && !ShortcutService.IsCapturing && !CommandRouter.IsNativeInput(e.Source, e.Key)
        && e.Key is not (Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End
            or Key.PageUp or Key.PageDown or Key.Enter or Key.Space or Key.Escape or Key.Tab)
        && (e.Key != Key.V || (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0)
        && Matches(e, CommandCatalog.BooruRevealPreview, context);

    // The owning surface still checks the current object, its permissions and the active window before acting.
    internal static bool ObjectShortcutApplies(string id, string? context) => id switch
    {
        CommandCatalog.MoveMediaToTrash or CommandCatalog.RestoreFromTrash or CommandCatalog.PurgeTrashSelection
            or CommandCatalog.EmptyTrash => context != null && ExecutionContexts(id).Contains(context, StringComparer.Ordinal),
        "tagging.remove" or "watch.remove" => context == null || ExecutionContexts(id).Contains(context, StringComparer.Ordinal),
        "favorites.toggle" or "favorites.add" or "favorites.remove" or "media.rating.edit" or "media.rating.clear"
            or "media.rating.set-1" or "media.rating.set-2" or "media.rating.set-3" or "media.rating.set-4" or "media.rating.set-5"
            or "media.label.red" or "media.label.yellow" or "media.label.green" or "media.label.blue"
            => context is not ("booru" or CommandCatalog.BooruInlineGallery or CommandCatalog.BooruViewer),
        _ => true
    };
    /// <summary>The contexts in which the gesture of <paramref name="id"/> gives way to a saved binding of another command (empty when it does not;
    /// a gesture that gives way everywhere is not in <see cref="Gestures"/> at all). The default is per command, not per context, so it stays active
    /// in every other context of the command.</summary>
    public IReadOnlyList<string> YieldedContexts(string id, ShortcutGesture gesture)
    {
        if (!_contextYields.TryGetValue(CommandCatalog.CanonicalId(id), out var yields)) return Array.Empty<string>();
        return yields.Where(y => Equivalent(y.Gesture, gesture, Platform)).SelectMany(y => y.Contexts).Distinct(StringComparer.Ordinal).ToArray();
    }
    internal bool IsYielded(string id, ShortcutGesture gesture, string? context)
    {
        if (_contextYields.Count == 0 || !_contextYields.ContainsKey(id)) return false;
        IReadOnlyList<string> yielded = YieldedContexts(id, gesture);
        // A saved Booru page shortcut owns its key in the inline gallery as well. Gallery-only bindings
        // can take a default away from its picture without taking it away from list and grid previews.
        return yielded.Count > 0 && (context == null || yielded.Contains(context, StringComparer.Ordinal)
            || context == CommandCatalog.BooruInlineGallery && yielded.Contains("booru", StringComparer.Ordinal));
    }
    public static IReadOnlyList<ShortcutGesture> Defaults(CommandDefinition command) => Defaults(command, CurrentPlatform);
    public static IReadOnlyList<ShortcutGesture> Defaults(CommandDefinition command, ShortcutPlatform platform)
    {
        if (platform == ShortcutPlatform.MacOS && MacDefaults(command.Id) is { } mac) return mac;
        var list = new List<ShortcutGesture>();
        // A main page's digit follows the footer (MainPageOrder.Numbering), not a fixed slot of the catalog.
        // Revision 15 adds the page's fixed letter (PageKeyScheme: Ctrl/Cmd+Shift+letter) behind the digit, so the digit stays the first gesture.
        if (MainPageOrder.Contains(command.Id))
        {
            if (MainPageOrder.Digit(command.Id) is int digit) list.Add(ShortcutGesture.Parse("Primary+" + digit));
            if (PageKeyScheme.Gesture(command.Id) is { } letter) list.Add(letter);
        }
        else if (command.Shortcut is not null && command.Shortcut != "Escape") list.Add(ShortcutGesture.Parse(command.Shortcut));
        switch (command.Id)
        {
            case "booru.search.refresh": list.Add(ShortcutGesture.Parse("F5")); break;
            case TagKeyScope.Skip: list.Add(ShortcutGesture.Parse("Alt+Enter")); break;
            case "gallery.open": list.Add(ShortcutGesture.Parse("Shift+Enter")); break;
            case "gallery.fit": list.Add(ShortcutGesture.Parse("NumPad0")); break;
            // Revision 24: the bare digits 0 and 1 belong to the rating (Lightroom scheme), so Fit keeps NumPad0 and gains Primary+0, and 1:1 gains Z (Lightroom's
            // zoom key; Primary+1 is the first main page) and keeps NumPad1. Z gives Mac laptops without a number pad a key for it.
            case "gallery.actual-size": list.Add(ShortcutGesture.Parse("NumPad1")); break;
            case "media.rating.clear": list.Add(ShortcutGesture.Parse("Shift+0")); break;
            case "media.rating.set-1": case "media.rating.set-2": case "media.rating.set-3": case "media.rating.set-4": case "media.rating.set-5":
                list.Add(ShortcutGesture.Parse("Shift+" + command.Id[^1])); break;
            case "gallery.zoom-in": list.Add(ShortcutGesture.Parse("Add")); list.Add(ShortcutGesture.Parse("Shift+OemPlus")); break;
            case "gallery.zoom-out": list.Add(ShortcutGesture.Parse("Subtract")); break;
            case "media.tile-size.larger": list.Add(ShortcutGesture.Parse("Primary+Add")); break;
            case "media.tile-size.smaller": list.Add(ShortcutGesture.Parse("Primary+Subtract")); break;
            // The reader's font size (revision 20): the main keyboard's Plus and Minus (the catalog's gesture) and the number pad's, and the
            // number pad's 0 next to Primary+0.
            case "reader.font-size.larger": list.Add(ShortcutGesture.Parse("Primary+Add")); break;
            case "reader.font-size.smaller": list.Add(ShortcutGesture.Parse("Primary+Subtract")); break;
            case "reader.font-size.reset": list.Add(ShortcutGesture.Parse("Primary+NumPad0")); break;
            case "archive.media-tile-size.larger": list.Add(ShortcutGesture.Parse("Primary+Add")); break;
            case "archive.media-tile-size.smaller": list.Add(ShortcutGesture.Parse("Primary+Subtract")); break;
            case "media.tile-size.reset":
            case "archive.media-tile-size.reset": list.Add(ShortcutGesture.Parse("Primary+NumPad0")); break;
            case "viewer.shortcut-help": list.Add(new("OemQuestion", new[] { "Shift" }, "?")); break;
            case "menu.context-open": list.Add(ShortcutGesture.Parse("Apps")); break;
            case "reader.find-next": list.Add(ShortcutGesture.Parse("Primary+G")); break;
            case "reader.find-previous": list.Add(ShortcutGesture.Parse("Primary+Shift+G")); break;
            // Speed: X (slower) and C (faster) are the catalog's keys and the only defaults on every platform (revision 52, Tom's decision of 26.12.2026:
            // [ and ] are no default key, no alias; they stay freely assignable). Shift+, is free (no previous frame) and Shift+. is the next frame, so no "<" / ">" alias.
            // Revision 20: M adds a favourite everywhere (the catalog's key). Revision 21 dropped B, the gallery's "add" key of revision 13: M is the only default.
            default: list.AddRange(GalleryShortcutScheme.LayoutDefault(command.Id)); break;
        }
        return list.AsReadOnly();
    }

    // macOS standards that differ from Windows/Linux (see the macOS shortcut note): never Fn as the only way (the F-key
    // and forward-Delete gestures stay as extras), ⌘ for the main modifier, the Apple delete key is Key.Back.
    // The whole list replaces the Windows/Linux one for that command; every entry here is also a yielding default.
    private static IReadOnlyList<ShortcutGesture>? MacDefaults(string id)
    {
        static IReadOnlyList<ShortcutGesture> Of(params string[] gestures) => Array.AsReadOnly(gestures.Select(ShortcutGesture.Parse).ToArray());
        return id switch
        {
            "window.fullscreen" => Of("Control+Primary+F", "F11"),
            "viewer.shortcut-help" => Array.AsReadOnly(new[]
            {
                new ShortcutGesture("OemQuestion", new[] { "Primary", "Shift" }, "?"),
                new ShortcutGesture("OemQuestion", new[] { "Shift" }, "?"), ShortcutGesture.Parse("F1")
            }),
            "watch.remove" => Of("Primary+Back", "Delete"),
            CommandCatalog.MoveMediaToTrash => Of("Primary+Back", "Delete"),
            "thread.details" => Of("Primary+I", "Alt+Enter"),
            "watch.check" => Of("Primary+Alt+R", "F5"),
            "watch.retry-media" => Of("Primary+Alt+Shift+R", "Shift+F5"),
            "archive.previous-page" => Of("Primary+Alt+Left", "Alt+PageUp"),
            "archive.next-page" => Of("Primary+Alt+Right", "Alt+PageDown"),
            "archive.refresh" => Of("Control+Primary+R"),
            "archive.post-link" => Of("Control+Primary+L"),
            "media.return" or "reader.history-back" or "gallery.return" => Of("Primary+Left"),
            "reader.history-forward" => Of("Primary+Right"),
            "window.minimize" => Of("Primary+M"),
            "window.close" => Of("Primary+W"),
            "menu.context-open" => Of("Control+Primary+K", "Shift+F10", "Apps"),
            // Revision 20: F5 needs Fn on an Apple keyboard, so the Plugins page's refresh gets Cmd+Option+R first, like "Check now" (watch.check); F5 stays an
            // extra. Not Cmd+R: that is rules.edit-scope, also on the Plugins page.
            "plugins.refresh" => Of("Primary+Alt+R", "F5"),
            "pagination.previous" => Of("Primary+Alt+Left", "Alt+PageUp"),
            "pagination.next" => Of("Primary+Alt+Right", "Alt+PageDown"),
            "media.details" => Of("I", "Primary+I"),
            "reader.find-next" => Of("Primary+G", "F3"),
            "reader.find-previous" => Of("Primary+Shift+G", "Shift+F3"),
            // Fn is never the only way on a Mac: the Diagnostics retry shares the gesture of "Retry missing media"
            // (they never apply on the same page).
            "diagnostics.retry-selection" => Of("Primary+Alt+Shift+R"),
            // TG1 tagging page: Home/End need Fn on an Apple keyboard, so ⌥⌘↑ / ⌥⌘↓ (the Mac's "to the start / end" arrows next to ⌥↑/⌥↓
            // of one step) come first and Alt+Home/Alt+End stay extras.
            "tagging.move-first" => Of("Primary+Alt+Up", "Alt+Home"),
            "tagging.move-last" => Of("Primary+Alt+Down", "Alt+End"),
            // The gallery's first/last medium (Home/End need Fn on an Apple keyboard): ⌥⌘↑ / ⌥⌘↓ first, Home/End stay extras.
            "gallery.first" => Of("Primary+Alt+Up", "Home"),
            "gallery.last" => Of("Primary+Alt+Down", "End"),
            "tagging.stamp" => Of("Primary+Alt+S", "F9"),
            "settings.more" => Of("Control+Primary+M", "Primary+Shift+F10"),
            // Quick tagging: an Apple keyboard has no PageUp/PageDown (Fn+arrow), so the ⌘-arrow is the first gesture there.
            "tags.quick.next" => Of("Primary+Down", "PageDown"),
            "tags.quick.previous" => Of("Primary+Up", "PageUp"),
            "tags.quick.mark-next" => Of("Primary+Shift+Down", "Shift+PageDown"),
            "tags.quick.mark-previous" => Of("Primary+Shift+Up", "Shift+PageUp"),
            // Control works in the tag field. Option is an alternative on the picture if macOS intercepts Control+digit.
            "tags.quick.suggestion-1" => Of("Control+1", "Alt+1"),
            "tags.quick.suggestion-2" => Of("Control+2", "Alt+2"),
            "tags.quick.suggestion-3" => Of("Control+3", "Alt+3"),
            "tags.quick.suggestion-4" => Of("Control+4", "Alt+4"),
            "tags.quick.suggestion-5" => Of("Control+5", "Alt+5"),
            "tags.quick.suggestion-6" => Of("Control+6", "Alt+6"),
            "tags.quick.suggestion-7" => Of("Control+7", "Alt+7"),
            "tags.quick.suggestion-8" => Of("Control+8", "Alt+8"),
            "tags.quick.suggestion-9" => Of("Control+9", "Alt+9"),
            // The Apple delete key is Key.Back; forward Delete needs Fn and stays an extra (like watch.remove).
            "tagging.remove" => Of("Primary+Back", "Delete"),
            // Revision 30: F7/F8 need Fn on an Apple keyboard, so the Booru search field's Watch and Download/Stop get ⌥⌘W / ⌥⌘L first
            // (W for watch, L for "load all"); ⇧⌘F7 / ⇧⌘F8 stay extras.
            "booru.search.watch" => Of("Primary+Alt+W", "Primary+Shift+F7"),
            "booru.search.download-all" => Of("Primary+Alt+L", "Primary+Shift+F8"),
            "booru.preview-privacy" => Of("Primary+Alt+P", "Primary+Shift+F9"),
            // Revision 38: Option+S types a character on macOS; Ctrl+Cmd+S matches Ctrl+Cmd+F/K/M and avoids macOS system keys.
            "media.similar.find" => Of("Control+Primary+S"),
            "tagging.view" or "booru.view" or "media.view" or "gallery.layout-menu" or "downloads.view" or "reader.quick-settings"
                => Of("Control+Primary+V"),
            // Revision 38: ⌘W stays on window.close (which closes the active Booru tab first on the Booru page), avoiding a shell/booru default conflict.
            // PageUp/PageDown need Fn on Apple keyboards, so ⇧⌘[ and ⇧⌘] come first for tab switching and ⌘⇞/⌘⇟ stay extras.
            "booru.tabs.close" => Array.Empty<ShortcutGesture>(),
            "booru.tabs.previous" => Of("Primary+Shift+OemOpenBrackets", "Primary+PageUp"),
            "booru.tabs.next" => Of("Primary+Shift+OemCloseBrackets", "Primary+PageDown"),
            _ => null
        };
    }

    /// <summary>A bare character key (letter, digit, +/−, typed symbol), alone or with Shift: what a switch for
    /// single-key shortcuts turns off. Enter, Space, arrows, Delete, F-keys and every gesture with Ctrl/Alt/⌘ stay.</summary>
    public static bool IsSingleCharacterKey(ShortcutGesture gesture)
    {
        if (gesture.Modifiers.Any(m => m != "Shift")) return false;
        string key = gesture.Key;
        return gesture.Symbol != null || key.Length == 1 && char.IsAsciiLetter(key[0])
            || key.Length == 2 && key[0] == 'D' && char.IsAsciiDigit(key[1])
            || key.Length == 7 && key.StartsWith("NumPad", StringComparison.Ordinal) && char.IsAsciiDigit(key[6])
            || key is "Add" or "Subtract" or "Multiply" or "Divide" or "OemPlus" or "OemMinus" or "OemComma" or "OemPeriod" or "OemQuestion"
                or "OemOpenBrackets" or "OemCloseBrackets";
    }
    /// <summary>
    /// The gestures macOS takes for itself before any application sees them (Tom's decision list of sweep S3, 16.11.2026), so a binding on one could never
    /// fire and the editor refuses it: ⌘H hide and ⌥⌘H hide others, ⌘Q quit, ⇧⌘Q log out and ⌃⌘Q lock the screen, ⌥⌘D show or hide the Dock, ⇧⌘3 / ⇧⌘4 /
    /// ⇧⌘5 screenshots, ⌃ with an arrow (Spaces and Mission Control) and ⌃Space (the input source). ⌘Space, Tab, Escape and Alt+F4 are refused on their own
    /// (<see cref="InvalidIssueReason"/>). ⌘M, ⌘W, ⌘, and ⌃⌘F reach the application and stay allowed (the defaults use them).
    /// </summary>
    internal static bool IsMacSystemKey(Key key, KeyModifiers modifiers)
    {
        const KeyModifiers Cmd = KeyModifiers.Meta, Opt = KeyModifiers.Alt, Ctrl = KeyModifiers.Control, Shift = KeyModifiers.Shift;
        return (modifiers, key) switch
        {
            (Cmd, Key.H) or (Cmd | Opt, Key.H) => true,
            (Cmd, Key.Q) or (Cmd | Shift, Key.Q) or (Cmd | Ctrl, Key.Q) => true,
            (Cmd or (Cmd | Shift), Key.OemTilde) => true,
            (Cmd | Opt, Key.D) => true,
            (Cmd | Shift, Key.D3 or Key.D4 or Key.D5) => true,
            (Ctrl, Key.Left or Key.Right or Key.Up or Key.Down) => true,
            (Ctrl, Key.Space) => true,
            _ => false
        };
    }
    public static string? InvalidReason(ShortcutGesture gesture, ShortcutPlatform platform)
        => InvalidIssueReason(gesture, platform)?.LegacyMessage;
    internal static ShortcutIssueReason? InvalidIssueReason(ShortcutGesture gesture, ShortcutPlatform platform)
    {
        try
        {
            if (gesture.Modifiers.Count != gesture.Modifiers.Distinct(StringComparer.Ordinal).Count()) return new("duplicateModifiers", "Duplicate modifiers / Doppelte Modifikatoren");
            var g = gesture.Resolve(platform);
            if (gesture.Modifiers.Contains("Primary") && gesture.Modifiers.Contains(platform == ShortcutPlatform.MacOS ? "Meta" : "Control")) return new("repeatedPlatformModifier", "Repeated platform modifier / Doppelte Plattformtaste");
            if (g.Key is Key.Tab or Key.Escape) return new("fixedNavigation", "Tab and Escape are fixed navigation / Tab und Escape bleiben feste Navigation");
            // UX-LEDGER-17: Ctrl+Alt+Enter expands the reader. Enter cannot type AltGr text;
            // this exact non-text chord is the only exception (not Ctrl+Alt+letters or shifted variants).
            bool readerExpandChord = g.Key == Key.Enter && g.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Alt);
            if (!readerExpandChord && (g.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt)) == (KeyModifiers.Control | KeyModifiers.Alt)) return new("altGrText", "Ctrl+Alt can produce AltGr text / Strg+Alt kann AltGr-Text erzeugen");
            if (platform != ShortcutPlatform.MacOS && g.KeyModifiers.HasFlag(KeyModifiers.Meta) ||
                platform == ShortcutPlatform.MacOS && g.KeyModifiers.HasFlag(KeyModifiers.Meta) && g.Key == Key.Space ||
                g.KeyModifiers.HasFlag(KeyModifiers.Alt) && g.Key == Key.F4)
                return new("reservedSystem", "Reserved system shortcut / Reserviertes Systemkürzel");
            if (platform == ShortcutPlatform.MacOS && IsMacSystemKey(g.Key, g.KeyModifiers))
                return new("reservedMacSystem", "Reserved macOS system shortcut / Reserviertes macOS-Systemkürzel");
            if (gesture.Symbol != null && gesture.Symbol is not "?" and not "+") return new("unsupportedSymbol", "Unsupported symbol / Nicht unterstütztes Symbol");
            return null;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or IndexOutOfRangeException) { return ShortcutIssueReason.FromException(ex); }
    }
    private static bool IsBooruSearchInputGesture(KeyGesture gesture) =>
        gesture.Key == Key.Enter || gesture.Key is >= Key.F1 and <= Key.F24
        || (gesture.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;

    public static EffectiveShortcutBindings Build(ShortcutBindingsSection? section = null, ShortcutPlatform? platform = null)
    {
        var os = platform ?? CurrentPlatform;
        var values = CommandCatalog.All.ToDictionary(c => c.Id, c => Defaults(c, os), StringComparer.Ordinal);
        // Validate the local alias alongside the shell defaults, before applying the single-key switch and overrides.
        values["window.fullscreen"] = [.. values["window.fullscreen"], GalleryShortcutScheme.FullscreenKey];
        // Optional accessibility switch (WCAG 2.1.4): standard single-key gestures off. Saved bindings are the user's own and stay.
        bool singleKeys = section?.SingleKeyShortcuts ?? true;
        if (!singleKeys)
            foreach (string id in values.Keys.ToArray())
                values[id] = values[id].Where(g => !IsSingleCharacterKey(g)).ToList().AsReadOnly();
        var issues = new List<ShortcutIssue>();
        section = (section ?? new()).MigrateCommandAliases(os);
        if (!section.IsEditable) issues.Add(ShortcutIssue.FromReason("", new("unsupportedSchema", "Unsupported shortcut schema; defaults active / Unbekanntes Kürzelschema; Standards aktiv"), blocksSave: false));
        else
        {
            var entries = section.Overrides.ToArray();
            foreach (var entry in entries)
            {
                if (!values.ContainsKey(entry.Name))
                {
                    if (RetiredCommands.Contains(entry.Name)) continue;
                    issues.Add(ShortcutIssue.FromReason(entry.Name, new("unknownAction", "Unknown action retained / Unbekannte Aktion erhalten"), blocksSave: false));
                    continue;
                }
                values[entry.Name] = Array.Empty<ShortcutGesture>();
                try
                {
                    if (entries.Length > 512 || entry.Name.Length > 128) throw new ShortcutIssueReason("limitsExceeded", "Shortcut limits exceeded / Kürzelgrenzen überschritten").ToException();
                    var raw = entry.Value;
                    var mode = raw.GetProperty("Mode").GetString();
                    var array = raw.GetProperty("Gestures");
                    if (array.GetArrayLength() > ShortcutBindingsSection.MaximumGestures || mode is not "Replace" and not "Unbound" || mode == "Unbound" && array.GetArrayLength() != 0 || mode == "Replace" && array.GetArrayLength() == 0) throw new ShortcutIssueReason("invalidMode", "Invalid binding mode / Ungültiger Belegungsmodus").ToException();
                    var gestures = new List<ShortcutGesture>();
                    foreach (var g in array.EnumerateArray())
                    {
                        ShortcutGesture gesture = ShortcutGesture.Read(g);
                        if (InvalidIssueReason(gesture, os) is { } reason) throw reason.ToException();
                        if (entry.Name is "booru.search.submit" or "booru.search.alternate" or "booru.search.refresh" or "booru.search.watch" or "booru.search.download-all"
                            or "booru.tabs.reopen" or "booru.tabs.new" or "booru.tabs.close" or "booru.tabs.previous" or "booru.tabs.next"
                            && !IsBooruSearchInputGesture(gesture.Resolve(os)))
                            throw new ShortcutIssueReason("booruTextInput", "Use Enter, a function key or a Ctrl/Cmd shortcut in the Booru search field.") { Platform = os }.ToException();
                        gestures.Add(gesture);
                    }
                    values[entry.Name] = gestures.AsReadOnly();
                }
                catch (Exception ex) when (ex is FormatException or InvalidOperationException or KeyNotFoundException or ArgumentException or NullReferenceException)
                { issues.Add(ShortcutIssue.FromReason(entry.Name, ShortcutIssueReason.FromException(ex))); }
            }
        }
        // New or changed defaults did not exist in older profiles. They must not disable an
        // existing explicit effective gesture merely by being introduced on upgrade.
        // This is deliberately NOT a general priority rule: two explicit bindings (or
        // existing conflicts) still receive the ordinary symmetric conflict rejection.
        // A default is per command, not per context. When the saved binding collides in only some of the command's contexts (a saved archive command on F
        // against favorites.toggle, which also runs in the reader), the default stays active in the others and records where it gives way.
        var contextYields = new Dictionary<string, List<ContextYield>>(StringComparer.Ordinal);
        HashSet<string> allOverrides = section.Overrides.Select(entry => entry.Name).ToHashSet(StringComparer.Ordinal);
        HashSet<string> overrides = section.IsEditable
            ? allOverrides
            : new(StringComparer.Ordinal);
        // Profiles only store overrides. An explicit toggle (even a frozen list containing F)
        // keeps its gallery route and the new local fullscreen default yields to it below.
        if (!overrides.Contains("favorites.toggle"))
            contextYields["favorites.toggle"] = [new(GalleryShortcutScheme.FullscreenKey, ["gallery"])];
        // The standard Delete key belongs to local files in Media. A user who explicitly assigned a
        // queue shortcut keeps that assignment, with ordinary precedence over the new trash default.
        if (!section.IsEditable || !allOverrides.Contains("tagging.remove"))
            contextYields["tagging.remove"] = values["tagging.remove"].Select(gesture => new ContextYield(gesture, ["media"])).ToList();
        if (section.IsEditable && overrides.Count > 0)
        {
            var overriddenOwners = new List<(string Id, IReadOnlyList<string> Conflict, IReadOnlyList<string> Execution, IReadOnlyList<ShortcutGesture> Gestures, KeyGesture[] Resolved)>();
            foreach (CommandDefinition c in CommandCatalog.All)
            {
                if (!c.IsImplemented || !overrides.Contains(c.Id)) continue;
                IReadOnlyList<ShortcutGesture> ownerGestures = values[c.Id];
                if (ownerGestures.Count == 0) continue;
                KeyGesture[] ownerResolved = new KeyGesture[ownerGestures.Count];
                for (int i = 0; i < ownerGestures.Count; i++) ownerResolved[i] = ownerGestures[i].Resolve(os);
                overriddenOwners.Add((c.Id, ConflictContexts(c.Id), ExecutionContexts(c.Id), ownerGestures, ownerResolved));
            }
            if (overriddenOwners.Count > 0)
            foreach (string id in DefaultChangedInRevision.Keys)
            {
                if (allOverrides.Contains(id) || !values.ContainsKey(id) || !YieldsOn(id, os)) continue;
                var retained = new List<ShortcutGesture>();
                foreach (ShortcutGesture gesture in values[id])
                {
                    KeyGesture resolvedGesture = gesture.Resolve(os);
                    IReadOnlyList<string>? own = null;
                    List<(string Id, IReadOnlyList<string> Execution)>? owners = null;
                    foreach (var owner in overriddenOwners)
                    {
                        if (owner.Id == id) continue;
                        bool equivalent = false;
                        for (int i = 0; i < owner.Gestures.Count; i++)
                            if (EquivalentResolved(gesture, resolvedGesture, owner.Gestures[i], owner.Resolved[i])) { equivalent = true; break; }
                        if (!equivalent) continue;
                        own ??= ContextsOf(id, gesture);
                        // The gallery handles fullscreen before the tagging walk can claim the picture key.
                        if (id == "window.fullscreen" && GalleryShortcutScheme.IsFullscreenKey(gesture)
                            && owner.Conflict.Contains(TagKeyScope.WalkContext, StringComparer.Ordinal))
                            (owners ??= new()).Add((owner.Id, ["gallery"]));
                        else if (ContextsOverlap(own, owner.Conflict) || SharesTagPictureResolved(id, owner.Id, resolvedGesture))
                            (owners ??= new()).Add((owner.Id, owner.Execution));
                    }
                    if (owners == null) { retained.Add(gesture); continue; }
                    // Where the saved binding works: all execution contexts of its command, also those where a video key gives way to its page's commands
                    // (ConflictContexts), because a default that kept the key there would take it from the saved binding.
                    List<string> yielded = new(own!.Count);
                    for (int i = 0; i < own.Count; i++)
                    {
                        string context = own[i];
                        bool taken = false;
                        for (int j = 0; j < owners.Count; j++)
                        {
                            var owner = owners[j];
                            if (SingleContextOverlaps(context, owner.Execution)
                                || context == TagKeyScope.WalkContext && SharesTagPictureResolved(id, owner.Id, resolvedGesture))
                            { taken = true; break; }
                        }
                        if (taken) yielded.Add(context);
                    }
                    if (yielded.Count < own.Count)
                    {
                        retained.Add(gesture);
                        if (!contextYields.TryGetValue(id, out var list)) contextYields[id] = list = new();
                        list.Add(new(gesture, Array.AsReadOnly(yielded.ToArray())));
                    }
                    issues.Add(ShortcutIssue.FromReason(id,
                        new("defaultYields", "New default yields to your saved binding / Neuer Standard lässt deine gespeicherte Belegung unverändert"),
                        owners[0].Id, blocksSave: false));
                }
                values[id] = retained.AsReadOnly();
            }
        }
        foreach (string id in values.Keys.ToArray()) values[id] = Array.AsReadOnly(values[id].Select(g => new ShortcutGesture(g.Key, Array.AsReadOnly(g.Modifiers.ToArray()), g.Symbol)).ToArray());
        var requested = new Dictionary<string, IReadOnlyList<ShortcutGesture>>(values, StringComparer.Ordinal);
        foreach (var command in CommandCatalog.All.Where(command => !command.IsImplemented))
        {
            // A command that only waits for its handler keeps its default silently; a saved binding of the user is still reported.
            if (values[command.Id].Count > 0 && !(command.IsAwaitingHandler && !allOverrides.Contains(command.Id)))
                issues.Add(ShortcutIssue.FromReason(command.Id, new("notImplemented", "Action not implemented; binding retained but inactive / Aktion nicht implementiert; Belegung erhalten, aber inaktiv"), blocksSave: false));
            values[command.Id] = Array.Empty<ShortcutGesture>();
        }
        var rejected = new Dictionary<string, HashSet<ShortcutGesture>>(StringComparer.Ordinal);
        var active = new List<(string Id, IReadOnlyList<ShortcutGesture> Gestures, KeyGesture[] Resolved, IReadOnlyList<string> Conflict, bool HasOverride, bool IsTagPicture)>(values.Count);
        foreach (var pair in values)
        {
            if (pair.Value.Count == 0) continue;
            KeyGesture[] resolved = new KeyGesture[pair.Value.Count];
            for (int i = 0; i < pair.Value.Count; i++) resolved[i] = pair.Value[i].Resolve(os);
            active.Add((pair.Key, pair.Value, resolved, ConflictContexts(pair.Key), allOverrides.Contains(pair.Key),
                pair.Key is QuickTagCommands.FocusField or TagKeyScope.Skip));
        }
        for (int a = 0; a < active.Count; a++)
        {
            var left = active[a];
            for (int b = a + 1; b < active.Count; b++)
            {
                var right = active[b];
                bool pairChecked = false, pairEligible = false, editorConflict = false, tagPicturePair = false;
                for (int i = 0; i < left.Gestures.Count; i++)
                {
                    ShortcutGesture first = left.Gestures[i];
                    KeyGesture firstResolved = left.Resolved[i];
                    for (int j = 0; j < right.Gestures.Count; j++)
                    {
                        ShortcutGesture second = right.Gestures[j];
                        KeyGesture secondResolved = right.Resolved[j];
                        if (!EquivalentResolved(first, firstResolved, second, secondResolved)) continue;
                        if (!pairChecked)
                        {
                            pairChecked = true;
                            // A saved binding and a generated default are not two user edits. Changed defaults
                            // have already yielded where their runtime contexts overlap; in disjoint contexts the
                            // default remains useful and must not turn the profile into a blocking conflict. The
                            // editor-only semantic conflict rule is for two explicit saved bindings only (including
                            // separate modal surfaces, where runtime context overlap is intentionally not required).
                            bool bothExplicit = left.HasOverride && right.HasOverride;
                            editorConflict = bothExplicit && ShortcutMeaning.Compete(left.Id, right.Id);
                            tagPicturePair = left.IsTagPicture || right.IsTagPicture;
                            pairEligible = ContextsOverlap(left.Conflict, right.Conflict) || editorConflict || tagPicturePair;
                            if (!pairEligible) goto NextPair;
                        }
                        if (SharesFocusedOpenResolved(left.Id, right.Id, firstResolved)) continue;
                        IReadOnlyList<string> firstContexts = ContextsOf(left.Id, first), secondContexts = ContextsOf(right.Id, second);
                        bool runtimeConflict = ContextsOverlap(firstContexts, secondContexts) || tagPicturePair
                            && (firstContexts.Contains(TagKeyScope.WalkContext) && secondContexts.Contains("gallery")
                                    && SharesTagPictureResolved(left.Id, right.Id, firstResolved)
                                || secondContexts.Contains(TagKeyScope.WalkContext) && firstContexts.Contains("gallery")
                                    && SharesTagPictureResolved(right.Id, left.Id, secondResolved));
                        if (!runtimeConflict && !editorConflict) continue;
                        issues.Add(ShortcutIssue.FromReason(left.Id, new("conflictingActions", "Conflicting actions / Kollidierende Aktionen"), right.Id));
                        // Keep legacy runtime fallback/migration behavior. Save must nevertheless explain
                        // shadowing and unrelated meanings, including on disjoint execution surfaces.
                        if (!runtimeConflict) continue;
                        if (!rejected.ContainsKey(left.Id)) rejected[left.Id] = new();
                        if (!rejected.ContainsKey(right.Id)) rejected[right.Id] = new();
                        rejected[left.Id].Add(first); rejected[right.Id].Add(second);
                    }
                }
                NextPair:;
            }
        }
        foreach (var pair in rejected) values[pair.Key] = Array.AsReadOnly(values[pair.Key].Where(g => !pair.Value.Contains(g)).ToArray());
        return new(os, values, issues, requested, singleKeys, contextYields, overrides);

        // The contexts in which a gesture competes: those of its command, less the ones where it gave way to a saved binding.
        IReadOnlyList<string> ContextsOf(string id, ShortcutGesture gesture)
        {
            if (id == "window.fullscreen" && !overrides.Contains(id) && GalleryShortcutScheme.IsFullscreenKey(gesture))
                return ["gallery"];
            IReadOnlyList<string> contexts = ConflictContexts(id);
            if (!contextYields.TryGetValue(id, out var yields)) return contexts;
            var gone = yields.Where(y => Equivalent(y.Gesture, gesture, os)).SelectMany(y => y.Contexts).ToHashSet(StringComparer.Ordinal);
            return gone.Count == 0 ? contexts : contexts.Where(context => !gone.Contains(context)).ToArray();
        }
    }
    // The new picture defaults also give way to existing gallery commands that run while tagging.
    // The filmstrip owns gallery.open at its own focus target, and the walk's legacy S/Backspace precedence stays intact.
    private static bool SharesTagPictureResolved(string id, string owner, KeyGesture resolved) =>
        (id == QuickTagCommands.FocusField || id == TagKeyScope.Skip
            && resolved is { Key: Key.Enter, KeyModifiers: KeyModifiers.Alt })
        && TagKeyScope.UsesGalleryPicture(owner);

    // Enter means open/activate the focused object in all three cases. These are not
    // unrelated meanings excused by scopes: the focused medium routes before the
    // containing post/thread. Other gestures still undergo ordinary conflict checking.
    private static bool SharesFocusedOpenResolved(string first, string second, KeyGesture resolved)
        => resolved is { Key: Key.Enter, KeyModifiers: KeyModifiers.None }
            && (first == "gallery.open" && second is "thread.read" or "reader.media.activate"
                || second == "gallery.open" && first is "thread.read" or "reader.media.activate");

    private static bool EquivalentResolved(ShortcutGesture a, KeyGesture x, ShortcutGesture b, KeyGesture y) =>
        x.KeyModifiers == y.KeyModifiers && (x.Key == y.Key || a.Symbol != null && a.Symbol == b.Symbol);

    public static bool Equivalent(ShortcutGesture a, ShortcutGesture b, ShortcutPlatform platform)
        => EquivalentResolved(a, a.Resolve(platform), b, b.Resolve(platform));
    public static bool ContextsOverlap(string first, string second) => ContextsOverlap(ConflictContexts(first), ConflictContexts(second));
    private static bool SingleContextOverlaps(string single, IReadOnlyList<string> other)
    {
        bool singleShell = single == "shell";
        bool singleModal = single.StartsWith("dialog:", StringComparison.Ordinal);
        bool otherShell = false, otherOnlyModal = true;
        for (int i = 0; i < other.Count; i++)
        {
            string context = other[i];
            if (string.Equals(single, context, StringComparison.Ordinal)) return true;
            if (context == "shell") otherShell = true;
            if (!context.StartsWith("dialog:", StringComparison.Ordinal)) otherOnlyModal = false;
        }
        return singleShell && !otherOnlyModal || otherShell && !singleModal;
    }
    private static bool ContextsOverlap(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        bool aShell = false, aOnlyModal = true;
        for (int i = 0; i < a.Count; i++)
        {
            string context = a[i];
            if (context == "shell") aShell = true;
            if (!context.StartsWith("dialog:", StringComparison.Ordinal)) aOnlyModal = false;
        }
        bool bShell = false, bOnlyModal = true;
        for (int i = 0; i < b.Count; i++)
        {
            string context = b[i];
            if (context == "shell") bShell = true;
            if (!context.StartsWith("dialog:", StringComparison.Ordinal)) bOnlyModal = false;
        }
        if (aShell && !bOnlyModal || bShell && !aOnlyModal) return true;
        for (int i = 0; i < a.Count; i++)
            for (int j = 0; j < b.Count; j++)
                if (string.Equals(a[i], b[j], StringComparison.Ordinal)) return true;
        return false;
    }
    /// <summary>The presentation context of the video keys that the Media page routes to its media panel (CommandDefinition.Contexts).</summary>
    public const string MediaPanelVideoKeys = "media-video-keys";

    /// <summary>The presentation context of the video keys that the reader routes to the selected post's video or its media sidebar (CommandDefinition.Contexts).</summary>
    public const string ReaderPostVideoKeys = "reader-video-keys";

    private static readonly Lazy<FrozenDictionary<string, IReadOnlyList<string>>> CachedExecutionContexts = new(() =>
        CommandCatalog.All.ToFrozenDictionary(c => c.Id, c => ComputeExecutionContexts(c.Id), StringComparer.Ordinal));

    private static readonly Lazy<FrozenDictionary<string, IReadOnlyList<string>>> CachedConflictContexts = new(() =>
        CommandCatalog.All.ToFrozenDictionary(c => c.Id, c => ComputeConflictContexts(c.Id), StringComparer.Ordinal));

    /// <summary>
    /// The contexts in which a gesture of <paramref name="id"/> competes with other commands: its <see cref="ExecutionContexts"/>, except the Media page for
    /// the video keys of its media panel and the reader for the video keys of its selected post. Both pages route those keys only after their own commands
    /// (MediaPanelKeys.Route, ReaderVideoKeys.ClassifyUnclaimed), so there a Media or reader command on the same gesture simply wins: it neither conflicts
    /// with the video key nor makes it yield, which would silence it in the gallery (and on the other page) as well (the defaults are per command, not per context).
    /// </summary>
    public static IReadOnlyList<string> ConflictContexts(string id) =>
        CachedConflictContexts.Value.TryGetValue(id, out var cached) ? cached : ComputeConflictContexts(id);

    private static IReadOnlyList<string> ComputeConflictContexts(string id)
    {
        IReadOnlyList<string> contexts = ExecutionContexts(id);
        IReadOnlyList<string> marks = CommandCatalog.Get(id).Contexts;
        bool media = marks.Contains(MediaPanelVideoKeys, StringComparer.Ordinal), reader = marks.Contains(ReaderPostVideoKeys, StringComparer.Ordinal);
        return media || reader
            ? Array.AsReadOnly(contexts.Where(context => !(media && context == "media" || reader && context == "reader")).ToArray()) : contexts;
    }

    public static IReadOnlyList<string> ExecutionContexts(string id) =>
        CachedExecutionContexts.Value.TryGetValue(id, out var cached) ? cached : ComputeExecutionContexts(id);

    private static IReadOnlyList<string> ComputeExecutionContexts(string id)
    {
        var c = CommandCatalog.Get(id);
        if (c.ActiveContexts != null) return c.ActiveContexts;
        // Execution surfaces, not presentation labels or scope bits. A command may
        // be available in both its owning page and a separate modal window.
        if (id.StartsWith("sections.", StringComparison.Ordinal)) return Array.AsReadOnly(new[] { "settings", "plugins" });
        if (id == "reader.skip-unavailable-group-member") return Array.AsReadOnly(new[] { "reader" });
        if (id == "reader-groups.open-manager") return Array.AsReadOnly(new[] { "shell" });
        if (id == "archive.saved-searches.save-current") return Array.AsReadOnly(new[] { "archive", "dialog:saved-searches" });
        if (id.StartsWith("rules.template-", StringComparison.Ordinal)) return Array.AsReadOnly(new[] { "rules" });
        // The Booru toolbar shares navigation and export in both galleries. The separate viewer also exposes image transforms.
        if (id is "gallery.close" or "gallery.previous" or "gallery.next" or "gallery.first" or "gallery.last")
            return Array.AsReadOnly(new[] { "gallery", CommandCatalog.BooruInlineGallery, CommandCatalog.BooruViewer });
        if (id == "media.export-original") return Array.AsReadOnly(new[] { "gallery", "media", "booru", CommandCatalog.BooruInlineGallery, CommandCatalog.BooruViewer });
        if (id is "gallery.fit" or "gallery.fit-width" or "gallery.fit-height" or "gallery.actual-size"
            or "gallery.zoom-in" or "gallery.zoom-out" or "gallery.rotate" or "gallery.flip-horizontal")
            return Array.AsReadOnly(new[] { "gallery", CommandCatalog.BooruViewer });
        if (id == "media.rating.remove-selected") return Array.AsReadOnly(new[] { "dialog:media-ratings-manager" });
        if (id == "media.rating.cleanup-retry") return Array.AsReadOnly(new[] { "dialog:archive-deletion" });
        // R also runs on the tagging page's list (audit 16.11.2026): "Rate and tag…" on the queue's entries.
        if (id == "media.rating.edit") return Array.AsReadOnly(new[] { "media", "reader", "gallery", "tagging" });
        // Ctrl+O is one gesture with two readings: the folder of the selected thread (archive, downloads) and, in the media
        // page and the gallery, the folder of the shown medium (media.show-in-folder). Neither claims the other's page.
        if (id == "location.open-folder") return Array.AsReadOnly(new[] { "archive", "dialog", "downloads" });
        // The colour labels (keys 6 to 9) run where the rating digits run, except in the reader (not wired there yet).
        if (id.StartsWith("media.label.", StringComparison.Ordinal)) return Array.AsReadOnly(new[] { "media", "gallery" });
        if (id == "media.rating.clear" || id.StartsWith("media.rating.set-", StringComparison.Ordinal))
            return Array.AsReadOnly(new[] { "media", "reader", "gallery", "tagging" });
        if (id == "favorites.toggle") return Array.AsReadOnly(new[] { "reader", "gallery", "media", "archive", "tagging" });
        if (id.StartsWith("navigation.") || id is "session.pause" or "window.fullscreen" or "input.focus-url" or "viewer.shortcut-help" or "workspace.view-cycle") return Array.AsReadOnly(new[] { "shell" });
        // The large reader owns thread find; the archive search box is not reachable from it.
        if (id is "reader.find" or "reader.find-next" or "reader.find-previous") return Array.AsReadOnly(new[] { "large-reader" });
        if (id == "input.focus-search") return Array.AsReadOnly(new[] { "archive", "reader", "about" });
        if (id == "thread.read") return Array.AsReadOnly(new[] { "archive", "downloads" });
        if (c.Contexts.Any(x => x.StartsWith("reader-groups"))) return Array.AsReadOnly(new[] { "dialog:reader-groups" });
        if (c.Scope == CommandScope.Dialog)
        {
            string family = id.StartsWith("archive.saved-searches.", StringComparison.Ordinal) ? "saved-searches"
                : id.StartsWith("post-bookmarks.", StringComparison.Ordinal) ? "post-bookmarks"
                : id.Split('.')[0];
            return Array.AsReadOnly(new[] { "dialog:" + family });
        }
        if (id.StartsWith("plugins.", StringComparison.Ordinal)) return Array.AsReadOnly(new[] { "plugins" });
        if (id.StartsWith("settings.", StringComparison.Ordinal)) return Array.AsReadOnly(new[] { "settings" });
        if (id.StartsWith("rules.", StringComparison.Ordinal) && id != "rules.edit-scope") return Array.AsReadOnly(new[] { "rules" });
        return Array.AsReadOnly(c.Scope.ToString().Split(", ").Where(x => x != "Application" && x != "None").Select(x => x.ToLowerInvariant()).DefaultIfEmpty("shell").ToArray());
    }
}
