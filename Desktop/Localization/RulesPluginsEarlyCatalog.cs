using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MeowChan.Desktop.Localization;

/// <summary>
/// Early-read and live-inventory-fence texts for Rules, Sources and Plugins.
/// </summary>
internal static class RulesPluginsEarlyCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        (
            "rules.early.loading",
            "Loading local rules…",
            "Lokale Regeln werden geladen…"
        ),
        (
            "rules.early.saveWhenReady",
            "Drafts can be edited now; saving, enabling, deleting, and saving templates become available once the session is ready.",
            "Entwürfe lassen sich bereits bearbeiten; Speichern, Aktivieren, Löschen und Vorlagen speichern werden verfügbar, sobald die Sitzung bereit ist."
        ),
        (
            "rules.early.draftPreservedConflict",
            "The saved rules changed while you were editing. Your draft was kept and nothing was overwritten. Review the current rules, adopt the new revision, or discard the draft.",
            "Die gespeicherten Regeln wurden während der Bearbeitung geändert. Dein Entwurf blieb erhalten und nichts wurde überschrieben. Prüfe den aktuellen Stand, übernimm die neue Revision oder verwirf den Entwurf."
        ),
        (
            "rules.early.filtersLoading",
            "Plugin filters and permission grants become available once plugins have been verified.",
            "Plugin-Filter und Rechtefreigaben werden verfügbar, sobald die Plugins geprüft wurden."
        ),
        (
            "rules.early.templatesReadOnly",
            "Templates are available to browse and apply to a draft. Saving or deleting templates waits until the session is ready.",
            "Vorlagen lassen sich ansehen und auf einen Entwurf anwenden. Das Speichern oder Löschen von Vorlagen wartet, bis die Sitzung bereit ist."
        ),
        (
            "plugins.early.waitLiveInventory",
            "Wait until startup has verified the live plugin inventory before changing, testing, adding, or repairing plugins.",
            "Warte, bis der Start das Live-Plugin-Inventar geprüft hat, bevor du Plugins änderst, testest, hinzufügst oder reparierst."
        ),
        (
            "plugins.early.loading",
            "Verifying plugins…",
            "Plugins werden geprüft…"
        ),
        (
            "plugins.early.chanSourcesUnreadable",
            "The saved chan-sources.json file could not be read. Source switches stay locked to prevent overwriting settings.",
            "Die gespeicherte Datei chan-sources.json konnte nicht gelesen werden. Quellenschalter bleiben gesperrt, damit keine Einstellungen überschrieben werden."
        ),
        (
            "plugins.early.sourcesLoading",
            "Loading sources and verifying plugins…",
            "Quellen werden geladen und Plugins geprüft…"
        ),
        (
            "plugins.early.sourcesWaitSession",
            "This source action becomes available once startup has finished verifying plugins and the session.",
            "Diese Quellenaktion wird verfügbar, sobald der Start Plugins und Sitzung vollständig geprüft hat."
        ),
        (
            "plugins.early.savedWishStatus",
            "Saved preference — live plugin verification still running.",
            "Gespeicherter Wunsch — Live-Prüfung der Plugins läuft noch."
        ),
    };

    private static readonly IReadOnlyDictionary<string, string> EnglishLookup =
        Entries.ToDictionary(entry => entry.Key, entry => entry.English, StringComparer.Ordinal);

    private static readonly IReadOnlyDictionary<string, string> GermanLookup =
        Entries.ToDictionary(entry => entry.Key, entry => entry.German, StringComparer.Ordinal);

    internal static string T(string key, params object?[] arguments)
    {
        if (BuiltInCatalog.English.ContainsKey(key))
            return Texts.T(key, arguments);

        IReadOnlyDictionary<string, string> table =
            string.Equals(Texts.Language, "de", StringComparison.OrdinalIgnoreCase)
                ? GermanLookup
                : EnglishLookup;
        if (!table.TryGetValue(key, out string? template))
            return Texts.T(key, arguments);
        if (arguments.Length == 0)
            return template;
        try
        {
            return string.Format(Texts.Culture, template, arguments);
        }
        catch (FormatException)
        {
            return string.Format(CultureInfo.InvariantCulture, template, arguments);
        }
    }
}
