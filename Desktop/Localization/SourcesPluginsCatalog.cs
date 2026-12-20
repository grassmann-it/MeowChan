namespace MeowChan.Desktop.Localization;

/// <summary>The merged Plugins page (sources, image filters, all plugins). Its footer label is plain "Plugins" (Tom, 14.11.); the command ids stay navigation.sources/navigation.plugins.</summary>
internal static class SourcesPluginsCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("nav.sources", "Plugins", "Plugins"),
        ("command.navigation.sources", "Plugins", "Plugins"),
        ("command.navigation.plugins", "Show all plugins", "Alle Plugins anzeigen"),
        ("nav.sources.hint", "Websites MeowChan loads from, and the plugins behind them.", "Websites, von denen MeowChan lädt, und die Plugins dahinter."),
        ("sources.mediaFoldersLink", "Media folders are in Settings › Storage and limits", "Medienordner stehen unter Einstellungen › Speicher und Grenzen"),
        ("sources.pluginDetails", "Plugin details", "Plugin-Details"),
        ("sources.pluginSummary", "Plugin: {0} · {1}", "Plugin: {0} · {1}"),
        ("sources.backToSource", "Back to source", "Zurück zur Quelle"),
        ("sources.inactiveHint", "Not activated. Manage the plugin below; changes may require a restart.", "Nicht aktiviert. Verwalte das Plugin unten; Änderungen können einen Neustart erfordern."),
        ("sources.appliesTogether", "Applies together with: {0}", "Gilt zusammen mit: {0}"),
        ("sources.countActive", "Sources: {0} · Active: {1}", "Quellen: {0} · Aktiv: {1}"),
        ("sources.overview.lastError", "Last error", "Letzter Fehler"),
        ("sources.overview.noActive", "No active sources.", "Keine aktiven Quellen."),
        ("sources.overview.title", "Source overview", "Quellenübersicht"),
        ("sources.overview.attention", "Needs attention: {0}", "Eingriff erforderlich: {0}"),
        ("sources.overview.noAttention", "No sources here need attention. Select a source to see its details.", "Hier benötigt keine Quelle einen Eingriff. Wähle eine Quelle, um ihre Details zu sehen."),
        ("sources.overview.noMatches", "No sources match the search and status filter.", "Keine Quellen entsprechen der Suche und dem Statusfilter."),
        ("sources.overview.attentionActive", "{0} active sources need attention", "{0} aktive Quellen brauchen Aufmerksamkeit"),
        ("sources.overview.attentionActive.one", "{0} active source needs attention", "{0} aktive Quelle braucht Aufmerksamkeit"),
        ("sources.overview.attentionOff", "{0} inactive sources with open issues", "{0} inaktive Quellen mit offenem Hinweis"),
        ("sources.overview.attentionOff.one", "{0} inactive source with an open issue", "{0} inaktive Quelle mit offenem Hinweis"),
        ("sources.overview.allGood", "All good. Active sources: {0} of {1}.", "Alles in Ordnung. Aktive Quellen: {0} von {1}."),
        ("sources.overview.lastErrors", "Active sources: {0} of {1} · {2} with a failed last fetch", "Aktive Quellen: {0} von {1} · letzter Abruf bei {2} fehlgeschlagen"),
        ("sources.overview.pick", "Select a source for details, settings and accounts.", "Wähle eine Quelle für Details, Einstellungen und Konten."),
        ("sources.overview.session", "Status describes this app session. Website availability is not checked here.", "Der Status beschreibt diese Sitzung. Ob eine Website erreichbar ist, wird hier nicht geprüft."),
        ("sources.overview.conflict", "More than one plugin declares this source.", "Mehrere Plugins geben dieselbe Quelle an."),
        ("sources.overview.idle", "Sources without activity ({0})", "Quellen ohne Aktivität ({0})"),
    ];
}
