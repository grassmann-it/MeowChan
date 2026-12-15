using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Desktop.Commands;

namespace MeowChan.Desktop.Localization;

/// <summary>
/// Names of modifier keys and shortcut gestures inside running texts (a hint that says "{0}+click" or names a platform key),
/// where no shortcut label is drawn directly by <see cref="ShortcutGesture.Display"/>. The texts carry the key or gesture as a
/// placeholder so that macOS shows its own glyphs (⌘, ⌥, ⌫, ⌦, ↩, ⌥↓) and Windows/Linux show localized key names.
/// </summary>
internal static class PlatformKeyNames
{
    /// <summary>"Alt" on Windows and Linux, "⌥" on macOS.</summary>
    internal static string Alt(ShortcutPlatform platform) => platform == ShortcutPlatform.MacOS ? "⌥" : "Alt";

    /// <summary><see cref="Alt(ShortcutPlatform)"/> for the running system.</summary>
    internal static string Alt() => Alt(EffectiveShortcutBindings.CurrentPlatform);

    internal static string Primary(ShortcutPlatform platform) =>
        platform == ShortcutPlatform.MacOS ? ShortcutGesture.MacCommand : Texts.T("key.ctrl");

    /// <summary><see cref="Primary(ShortcutPlatform)"/> for the running system.</summary>
    internal static string Primary() => Primary(EffectiveShortcutBindings.CurrentPlatform);

    internal static string ShortcutsWindowKeysHelp(ShortcutPlatform? platform = null, EffectiveShortcutBindings? bindings = null)
    {
        ShortcutPlatform p = platform ?? EffectiveShortcutBindings.CurrentPlatform;
        string enterKey = new ShortcutGesture("Enter", []).Display(p);
        string clearKeys = p == ShortcutPlatform.MacOS
            ? new ShortcutGesture("Back", []).Display(p) + " / " + new ShortcutGesture("Delete", []).Display(p)
            : new ShortcutGesture("Delete", []).Display(p) + " / " + new ShortcutGesture("Back", []).Display(p);
        IReadOnlyList<ShortcutGesture> helpGestures = BindingsFor(p, bindings).For("viewer.shortcut-help");
        string closeKey = helpGestures.Count > 0
            ? string.Join(" / ", helpGestures.Select(g => g.Display(p)).Distinct(StringComparer.Ordinal))
            : new ShortcutGesture("Escape", []).Display(p);
        return Texts.T("shortcuts.window.keysHelp", enterKey, clearKeys, closeKey);
    }

    internal static string ShortcutsCardHint(ShortcutPlatform? platform = null, EffectiveShortcutBindings? bindings = null)
    {
        ShortcutPlatform p = platform ?? EffectiveShortcutBindings.CurrentPlatform;
        IReadOnlyList<ShortcutGesture> helpGestures = BindingsFor(p, bindings).For("viewer.shortcut-help");
        string openKey = helpGestures.Count > 0
            ? helpGestures[0].Display(p)
            : CommandCatalog.Label("navigation.app-menu");
        return Texts.T("shortcuts.card.hint", openKey);
    }

    internal static string AdmissionDetailsOpen(string summary, ShortcutPlatform? platform = null)
    {
        ShortcutPlatform p = platform ?? EffectiveShortcutBindings.CurrentPlatform;
        string detailsKey = p == ShortcutPlatform.MacOS
            ? new ShortcutGesture("Down", ["Alt"]).Display(ShortcutPlatform.MacOS)
            : new ShortcutGesture("F6", []).Display(p);
        return Texts.T("admission.details.open", summary, detailsKey);
    }

    internal static string MediaSelectionHowTo(ShortcutPlatform? platform = null, EffectiveShortcutBindings? bindings = null)
    {
        ShortcutPlatform p = platform ?? EffectiveShortcutBindings.CurrentPlatform;
        return Texts.T("media.selection.howTo", Primary(p), SelectAllGesture(p, bindings));
    }

    internal static string ArchiveMediaSelectionHelp(ShortcutPlatform? platform = null, EffectiveShortcutBindings? bindings = null)
    {
        ShortcutPlatform p = platform ?? EffectiveShortcutBindings.CurrentPlatform;
        return Texts.T("archive.media.selection.help", Primary(p), SelectAllGesture(p, bindings)) + " "
            + Texts.T("archive.media.selection.quickView", new ShortcutGesture("Space", []).Display(p));
    }

    internal static string FooterShortcutsHelp(ShortcutPlatform? platform = null)
    {
        ShortcutPlatform p = platform ?? EffectiveShortcutBindings.CurrentPlatform;
        string firstDigit = new ShortcutGesture("D1", ["Primary"]).Display(p);
        return Texts.T("settings.footer.shortcutsHelp", firstDigit);
    }

    private static string SelectAllGesture(ShortcutPlatform platform, EffectiveShortcutBindings? bindings)
    {
        IReadOnlyList<ShortcutGesture> gestures = BindingsFor(platform, bindings).For("media.select-all");
        return gestures.Count > 0
            ? string.Join(" / ", gestures.Select(g => g.Display(platform)).Distinct(StringComparer.Ordinal))
            : new ShortcutGesture("A", ["Primary"]).Display(platform);
    }

    private static EffectiveShortcutBindings BindingsFor(ShortcutPlatform platform, EffectiveShortcutBindings? bindings)
    {
        if (bindings != null) return bindings;
        EffectiveShortcutBindings current = ShortcutService.Current;
        return current.Platform == platform ? current : EffectiveShortcutBindings.Build(ShortcutService.CurrentSection, platform);
    }
}
