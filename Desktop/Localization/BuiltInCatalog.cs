using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace MeowChan.Desktop.Localization;

internal static class BuiltInCatalog
{
    // Keeping both built-ins on each line makes missing translations visible during review.
    private static readonly (string Key, string English, string German)[] Entries =
    {
        ("settings.windowMaterial.label", "Window material", "Fenster-Material"),
        ("settings.windowMaterial.hint", "Off is the default. Automatic tries Mica, Acrylic and Blur in that order, then uses an opaque background. The active effect is shown below. Save to keep your changes. Content cards and video stay opaque.", "Aus ist die Vorgabe. Automatisch versucht der Reihe nach Mica, Acryl und Weichzeichner und verwendet danach einen deckenden Hintergrund. Darunter steht der aktive Effekt. Speichere, um Änderungen zu übernehmen. Inhaltskarten und Videos bleiben deckend."),
        ("settings.windowMaterial.off", "Off", "Aus"),
        ("settings.windowMaterial.automatic", "Automatic", "Automatisch"),
        ("settings.windowMaterial.mica", "Mica (Windows 11)", "Mica (Windows 11)"),
        ("settings.windowMaterial.micaAlt", "Mica Alt (experimental)", "Mica Alt (experimentell)"),
        ("settings.windowMaterial.micaActual", "System Mica", "Mica-Systemeffekt"),
        ("settings.windowMaterial.macActual", "Vibrancy blur (AcrylicBlur)", "Vibrancy-Weichzeichner (AcrylicBlur)"),
        ("settings.windowMaterial.acrylic", "Acrylic", "Acryl"),
        ("settings.windowMaterial.blur", "Blur", "Weichzeichner"),
        ("settings.windowMaterial.transparent", "Transparent", "Transparent"),
        ("settings.windowMaterial.opaque", "Opaque", "Deckend"),
        ("settings.windowMaterial.actual", "Active: {0}", "Aktiv: {0}"),
        ("settings.windowMaterial.fallback", "Active: {0} (fallback)", "Aktiv: {0} (Ersatz)"),
        ("settings.windowMaterial.windows", "Mica requires Windows 11. Experimental Mica Alt requires build 22621 or later. Acrylic requires Windows composition. Power saving or remote sessions may disable effects.", "Mica braucht Windows 11. Das experimentelle Mica Alt braucht mindestens Build 22621. Acryl braucht den Windows-Compositor. Energiesparen oder Remotesitzungen können Effekte abschalten."),
        ("settings.windowMaterial.mac", "macOS offers one system blur (Vibrancy), not a choice of Mica or Acrylic materials.", "macOS bietet einen System-Weichzeichner (Vibrancy), aber kein Mica oder Acryl zur Auswahl."),
        ("settings.windowMaterial.linux", "Blur needs KWin. Transparent does not request blur; on GNOME it gives plain transparency only.", "Blur braucht KWin. Transparent fordert keine Weichzeichnung an; unter GNOME ist es reine Durchsicht."),
        ("settings.windowMaterial.other", "Window material is unavailable on this platform.", "Fenster-Material ist auf dieser Plattform nicht verfügbar."),
        ("settings.windowMaterial.tint", "Material opacity (tint)", "Material-Deckkraft (Tint)"),
        ("settings.windowMaterial.percent", "{0}% · range {1}–{2}% · default {3}%", "{0} % · Bereich {1}–{2} % · Standard {3} %"),
        ("settings.windowMaterial.effects", "Effects", "Effekte"),
        ("settings.windowMaterial.zones", "Material zones", "Material-Zonen"),
        ("settings.windowMaterial.zonesHint", "Choose where the material appears. Content, the viewer, gallery grids and video stay opaque.", "Wähle die Flächen für das Material. Inhalte, Betrachter, Galerie-Raster und Videos bleiben deckend."),
        ("settings.windowMaterial.zone.TitleBar", "Title bar", "Titelleiste"),
        ("settings.windowMaterial.zone.Navigation", "Sidebar and navigation", "Seitenleiste und Navigation"),
        ("settings.windowMaterial.zone.Docks", "Docks and toolbars", "Docks und Werkzeugleisten"),
        ("settings.windowMaterial.zone.SettingsAndAbout", "Settings and About", "Einstellungen und Über"),
        ("settings.windowMaterial.contrast", "Opacity may increase for legibility. At 100%, material and grain are off.", "Für bessere Lesbarkeit kann die Deckkraft steigen. Bei 100 % sind Material und Körnung aus."),
        ("settings.windowMaterial.grain", "Grain", "Körnung"),
        ("settings.windowMaterial.grainHint", "Default: on when material is active.", "Standard: an, wenn Material aktiv ist."),
        ("settings.windowMaterial.pauseDuringActivity", "Pause material while scrolling or playing video", "Material beim Scrollen und Abspielen pausieren"),
        ("settings.windowMaterial.restoreDelay", "Delay before restoring material", "Wartezeit bis zum Wiederherstellen des Materials"),
        ("settings.windowMaterial.milliseconds", "{0} ms", "{0} ms"),
        ("settings.windowMaterial.power", "Disable effects on battery power or RDP", "Effekte im Akkubetrieb/RDP aus"),
        ("settings.windowMaterial.powerHint", "On by default. Fullscreen, high contrast and system power saving always turn material off.", "Standardmäßig an. Vollbild, Hochkontrast und der Energiesparmodus des Systems schalten das Material immer ab."),
        ("settings.windowMaterial.unavailable.Windows11Build22621", "Requires Windows 11 build 22621 or later", "Benötigt Windows 11 ab Build 22621"),
        ("settings.windowMaterial.unavailable.Windows11", "Requires Windows 11", "Benötigt Windows 11"),
        ("settings.windowMaterial.unavailable.WindowsComposition", "Requires Windows composition", "Benötigt Windows-Komposition"),
        ("settings.windowMaterial.unavailable.MacVibrancyOnly", "macOS only offers Blur", "macOS bietet nur Blur"),
        ("settings.windowMaterial.unavailable.NeedsKWin", "Requires KWin with blur", "Benötigt KWin mit Weichzeichnung"),
        ("settings.windowMaterial.unavailable.NeedsCompositor", "No X11 compositor detected", "Kein X11-Compositor erkannt"),
        ("settings.windowMaterial.unavailable.Platform", "Unsupported platform", "Nicht unterstützte Plattform"),
        ("settings.windowMaterial.pause.Fullscreen", "Fullscreen", "Vollbild"),
        ("settings.windowMaterial.pause.HighContrast", "High contrast", "Hochkontrast"),
        ("settings.windowMaterial.pause.PowerSaver", "System power saving", "Energiesparmodus"),
        ("settings.windowMaterial.pause.Battery", "Battery power", "Akkubetrieb"),
        ("settings.windowMaterial.pause.RemoteSession", "Remote desktop session", "Remotedesktop-Sitzung"),
        ("settings.windowMaterial.pause.Video", "Video visible", "Video sichtbar"),
        ("settings.windowMaterial.pause.Scrolling", "Scrolling", "Scrollen"),
        ("settings.windowMaterial.pause.Playback", "Video playing", "Videowiedergabe"),
        ("settings.windowMaterial.pause.ReducedTransparency", "Reduced transparency", "Reduzierte Transparenz"),
        ("settings.windowMaterial.tint.themeHint", "Theme asks for at least {0} % tint", "Das Theme verlangt mindestens {0} % Tönung"),
        ("settings.windowMaterial.tint.legibility", "Tint raised to {0} % to keep text legible with this theme", "Tönung auf {0} % erhöht, damit der Text mit diesem Theme lesbar bleibt"),
        ("settings.windowMaterial.demo", "Material preview", "Material-Vorschau"),
        ("settings.windowMaterial.sidebar", "Sample sidebar", "Beispiel-Seitenleiste"),
        ("settings.windowMaterial.cards", "Sample cards", "Beispielkarten"),
        ("settings.windowMaterial.list", "Sample list", "Beispielliste"),
        ("plugins.reselection.repairSection", "Proven previous delivery: repair an existing selection", "Belegte frühere Auslieferung: bestehende Auswahl reparieren"),
        ("plugins.reselection.section", "NEW user selection — not a proven move of the old build", "NEUE Nutzerauswahl — kein belegter Umzug des alten Builds"),
        ("plugins.reselection.policy", "This is a new choice of a currently delivered bundled build, not proof that the old candidate was shipped. Review the exact old/new identities and the complete configuration below. Confirmation saves this choice for next app start; no code is activated now. The enabled/disabled choice is preserved. No pins, permission grants or source ownership are transferred.", "Dies ist eine neue Auswahl eines aktuell mitgelieferten gebündelten Builds, kein Nachweis einer früheren Auslieferung des alten Kandidaten. Prüfe die genauen alten/neuen Identitäten und die vollständige Konfiguration unten. Die Bestätigung speichert diese Auswahl für den nächsten Appstart; jetzt wird kein Code aktiviert. Die Aktiviert-/Deaktiviert-Auswahl bleibt erhalten. Pins, Rechtefreigaben und Quelleneigentümerschaft werden nicht übertragen."),
        ("plugins.reselection.backup", "The original pre-v2 plugin state, when available, is retained unchanged in state.pre-v2.json with its SHA-256 sidecar; later saves do not replace it. An already-v2 profile cannot recreate a missing original backup. The actual state before the first new selection is also retained in state.pre-reselection.json with its digest; later selections do not refresh it. These are not full-profile downgrade backups. Restoring them is a separate, explicit operation; this dialog does not reset your profile.", "Der ursprüngliche Pluginzustand vor v2 bleibt, soweit vorhanden, unverändert in state.pre-v2.json samt SHA-256-Begleitdatei erhalten; spätere Speicherungen ersetzen ihn nicht. Ein bereits auf v2 umgestelltes Profil kann eine fehlende Originalsicherung nicht nachträglich herstellen. Der tatsächliche Zustand vor der ersten Neuauswahl bleibt zusätzlich in state.pre-reselection.json samt Hash erhalten; spätere Neuauswahlen ersetzen ihn nicht. Dies sind keine vollständigen Profilsicherungen für ein Downgrade. Eine Wiederherstellung ist ein separater, ausdrücklicher Vorgang; dieser Dialog setzt dein Profil nicht zurück."),
        ("plugins.reselection.empty", "No new bundled selections to review.", "Keine neuen gebündelten Auswahlen zu prüfen."),
        ("plugins.reselection.configuration", "Complete exact configuration to retain (JSON)", "Vollständige, exakt zu erhaltende Konfiguration (JSON)"),
        ("plugins.reselection.configurationUnavailable", "No proven configuration available.", "Keine belegte Konfiguration verfügbar."),
        ("plugins.reselection.acknowledge", "I have reviewed the exact target and complete configuration and explicitly choose this NEW bundled build.", "Ich habe das genaue Ziel und die vollständige Konfiguration geprüft und wähle diesen NEUEN gebündelten Build ausdrücklich aus."),
        ("plugins.reselection.confirm", "Confirm new selection for next start", "Neue Auswahl für nächsten Start bestätigen"),
        ("plugins.reselection.confirmNamed", "Confirm new selection for {0} at next start", "Neue Auswahl für {0} zum nächsten Start bestätigen"),
        ("plugins.reselection.ready", "Available as a new explicit selection only. The old build’s origin remains unproven.", "Nur als neue ausdrückliche Auswahl verfügbar. Die Herkunft des alten Builds bleibt unbelegt."),
        ("plugins.reselection.blocked.pinned", "Blocked: the old choice is pinned. New selection does not clear or transfer pins.", "Blockiert: Die alte Auswahl ist angeheftet. Die Neuauswahl hebt Pins weder auf noch überträgt sie."),
        ("plugins.reselection.blocked.unproven-configuration", "Blocked: the old configuration cannot be proven. No settings are guessed or silently reset.", "Blockiert: Die alte Konfiguration ist nicht belegbar. Einstellungen werden weder erraten noch still zurückgesetzt."),
        ("plugins.reselection.blocked.pending-choice", "Blocked: another explicit build choice is pending. Resolve it first.", "Blockiert: Eine andere ausdrückliche Buildauswahl ist vorgemerkt. Diese zuerst klären."),
        ("plugins.reselection.blocked.ambiguous", "Blocked: competing candidates or delivered slots are ambiguous.", "Blockiert: Konkurrierende Kandidaten oder Auslieferungs-Slots sind mehrdeutig."),
        ("plugins.reselection.blocked.no-proven-target", "Blocked: no verified currently delivered bundled target is available.", "Blockiert: Kein verifiziertes, aktuell mitgeliefertes gebündeltes Ziel ist verfügbar."),
        ("plugins.reselection.blocked.configuration-incompatible", "Blocked: the retained configuration is incompatible with the target. Separate settings review is required.", "Blockiert: Die erhaltene Konfiguration ist mit dem Ziel inkompatibel. Eine gesonderte Einstellungsprüfung ist nötig."),
        ("plugins.reselection.blocked.inherited-grants", "Blocked: permission grants would be inherited. New selection never transfers grants.", "Blockiert: Rechtefreigaben würden geerbt. Die Neuauswahl überträgt niemals Freigaben."),
        ("plugins.reselection.blocked.source-owner-conflict", "Blocked: source ownership conflicts with this selection. Ownership is not transferred.", "Blockiert: Die Quelleneigentümerschaft steht mit dieser Auswahl im Konflikt. Eigentümerschaft wird nicht übertragen."),
        ("plugins.reselection.blocked.source-identity-changed", "Blocked: source identity changed. This dialog cannot approve an identity transfer.", "Blockiert: Die Quellenidentität hat sich geändert. Dieser Dialog kann keine Identitätsübertragung genehmigen."),
        ("plugins.reselection.blocked.proven-history", "Not a new selection: proven delivery history exists. Use the proven repair section when available.", "Keine Neuauswahl: Eine belegte Auslieferungshistorie liegt vor. Nutze gegebenenfalls den Abschnitt für belegte Reparaturen."),
        ("plugins.reselection.blocked.selection-available", "No new selection needed: the selected candidate is already available.", "Keine Neuauswahl nötig: Der ausgewählte Kandidat ist bereits verfügbar."),
        ("plugins.reselection.blocked.unknown", "Blocked: this selection cannot be safely confirmed. Refresh the review; no changes have been made by this row.", "Blockiert: Diese Auswahl kann nicht sicher bestätigt werden. Prüfung neu öffnen; diese Zeile hat nichts geändert."),
        ("help.reader.mediaActivation", "Selected post content: {0} opens its first available image or video. Native controls and text selections keep their keys; explicit custom bindings take precedence.", "Ausgewählter Post-Inhalt: {0} öffnet das erste verfügbare Bild oder Video. Native Bedienelemente und Textauswahl behalten ihre Tasten; ausdrückliche eigene Belegungen haben Vorrang."),
        ("shell.lastKnownStatus", "Last known", "Zuletzt bekannt"),
        ("menu.unavailable.selection", "Currently unavailable for this selection.", "Für diese Auswahl derzeit nicht verfügbar."),
        ("menu.unavailable.busy", "Another operation is running. Try again when it has finished.", "Ein anderer Vorgang läuft. Nach dessen Ende erneut versuchen."),
        ("menu.unavailable.restoring", "The list is still being restored. Try again in a moment.", "Die Liste wird noch wiederhergestellt. In einem Moment erneut versuchen."),
        ("menu.unavailable.singleThread", "Select exactly one thread to use this action.", "Für diese Aktion genau einen Thread auswählen."),
        ("menu.unavailable.nothingCaptured", "Nothing captured yet", "Noch nichts erfasst"),
        ("menu.unavailable.nothingToCheck", "None of the selected entries can be checked right now.", "Keiner der ausgewählten Einträge kann gerade geprüft werden."),
        ("menu.unavailable.nothingToRetry", "None of the selected threads has media to retry.", "Keiner der ausgewählten Threads hat Medien zum Wiederholen."),
        ("progress.mediaOf", "{0} / {1} media", "{0} / {1} Medien"),
        ("shell.startupPreview", "Previous session — not yet verified", "Letzte Sitzung — noch nicht geprüft"),
        ("shell.startupPreviewDetails", "Saved {0:g} · threads: {1} · boards: {2} · preview rows: {3}. Preview only; actions become available after restoration.", "Gespeichert {0:g} · Threads: {1} · Boards: {2} · Vorschauzeilen: {3}. Nur Vorschau; Aktionen werden nach der Wiederherstellung freigegeben."),
        ("shell.paused", "Paused · sources and transfers stopped", "Pausiert · Quellen und Transfers angehalten"),
        ("action.pause", "Pause all downloads and checks", "Alle Downloads und Prüfungen pausieren"),
        ("action.resume", "Resume all downloads and checks", "Alle Downloads und Prüfungen fortsetzen"),
        ("check.boardAction", "Check now", "Jetzt prüfen"),
        ("check.boardScheduled", "Catalog check requested. Rate limits still apply; new discoveries use normal admission.", "Katalogprüfung angefordert. Abruflimits gelten weiterhin; neue Threads verwenden die normale Aufnahme."),
        ("check.action", "Check now", "Jetzt prüfen"),
        ("check.scheduled", "Check requested. Media pauses and rate limits still apply.", "Prüfung angefordert. Medienpausen und Abruflimits gelten weiterhin."),
        ("check.alreadyScheduled", "A check is already requested.", "Eine Prüfung ist bereits angefordert."),
        ("check.paused", "Resume the session before requesting a check.", "Die Sitzung vor einer Prüfung fortsetzen."),
        ("check.unsupported", "This adapter does not support explicit checks.", "Dieser Adapter unterstützt keine ausdrücklich angeforderten Prüfungen."),
        ("check.stopping", "This watch is stopping or no longer has an active polling lifetime.", "Diese Beobachtung wird beendet oder hat keinen aktiven Prüflauf mehr."),
        ("check.failed", "Could not request a check: {0}", "Prüfung konnte nicht angefordert werden: {0}"),
        ("nav.downloads", "Downloads", "Downloads"),
        ("nav.goDownloads", "Go to Downloads", "Zu Downloads"),
        ("nav.goArchive", "Go to Archive", "Zum Archiv"),
        ("nav.diagnostics", "Diagnostics", "Diagnose"),
        ("nav.tools", "More", "Mehr"),
        ("diagnostics.empty", "No current requests or reported problems. Downloads continue in the background.", "Keine laufenden Anfragen oder gemeldeten Probleme. Downloads laufen im Hintergrund weiter."),
        ("priority.menuHigh", "High priority ({0})", "Hohe Priorität ({0})"),
        ("priority.menuNormal", "Normal priority ({0})", "Normale Priorität ({0})"),
        ("priority.stale", "This thread is no longer available for changing priority.", "Dieser Thread ist für eine Prioritätsänderung nicht mehr verfügbar."),
        ("priority.highAccepted", "High priority set for {0} threads. It affects the next eligible slots; existing files are not restarted and source limits still apply.", "Hohe Priorität für {0} Threads gesetzt. Sie gilt für nächste freie Plätze; laufende Dateien werden nicht neu gestartet und Quellenlimits gelten weiter."),
        ("priority.normalAccepted", "Normal priority restored for {0} threads.", "Normale Priorität für {0} Threads wiederhergestellt."),
        ("downloads.protectionShort", "Media limit: {0} parallel", "Medienlimit: {0} parallel"),
        ("settings.downloadAttemptsPerFile", "Attempts per file", "Versuche pro Datei"),
        ("settings.downloadAttemptsPerFileHint", "Total attempts for automatic media retries, including the initial attempt. Changes apply from the next failure. Default: {0}. Range: {1}–{2}.", "Gesamtzahl der Versuche bei automatischer Wiederholung von Mediendownloads, einschließlich des ersten Versuchs. Änderungen gelten ab dem nächsten Fehler. Standard: {0}. Bereich: {1}–{2}."),
        ("settings.downloadNotFoundRetries", "Retries after 404", "Versuche bei 404"),
        ("settings.downloadNotFoundRetriesHint", "Automatic confirmation retries after a media file returns HTTP 404 or 410. Set to 0 to stop after the first response. Default {0}, range {1}–{2}.", "Automatische Bestätigungsversuche nach HTTP 404 oder 410 beim Mediendownload. Mit 0 endet der Download nach der ersten Antwort. Standard {0}, Bereich {1}–{2}."),
        ("settings.downloadFirstRetryMinutes", "Wait before first retry (minutes)", "Wartezeit bis zur ersten Wiederholung (Minuten)"),
        ("settings.downloadFirstRetryMinutesHint", "Wait after the first transient failure. Special rules for HTTP 404 and 429 still apply. Default: {0}. Range: {1}–{2}.", "Wartezeit nach dem ersten vorübergehenden Fehler. Sonderregeln für HTTP 404 und 429 gelten weiterhin. Standard: {0}. Bereich: {1}–{2}."),
        ("settings.downloadLaterRetryMinutes", "Wait before later retries (minutes)", "Wartezeit bis zu weiteren Wiederholungen (Minuten)"),
        ("settings.downloadLaterRetryMinutesHint", "Wait after further transient failures. Already scheduled retries keep their time. Default: {0}. Range: {1}–{2}.", "Wartezeit nach weiteren vorübergehenden Fehlern. Bereits geplante Wiederholungen behalten ihren Termin. Standard: {0}. Bereich: {1}–{2}."),
        ("downloads.protectionDetails", "Simultaneous media file transfers – requested: {0}; effective: {1}. The smaller of parallel downloads and the resource limit applies. Change both under Settings → Downloads. Watched threads are not limited by this.", "Gleichzeitige Mediendateitransfers – gewünscht: {0}; wirksam: {1}. Es gilt der kleinere Wert aus parallelen Downloads und Ressourcenobergrenze. Beides ist unter Einstellungen → Downloads änderbar. Beobachtete Threads werden dadurch nicht begrenzt."),
        ("diagnostics.allSources", "All sources", "Alle Quellen"),
        ("diagnostics.filterText", "Filter source, board, thread or message", "Quelle, Board, Thread oder Meldung filtern"),
        ("diagnostics.onlyProblems", "Problems only", "Nur Probleme"),
        ("diagnostics.includeWaiting", "Show waiting", "Wartende zeigen"),
        ("diagnostics.copyPrivacy", "Copied details may contain URLs, local paths and error text. Review them before sharing.", "Kopierte Details können URLs, lokale Pfade und Fehlertexte enthalten. Vor dem Teilen prüfen."),
        ("diagnostics.observed.operation", "Operation", "Vorgang"),
        ("diagnostics.observed.evidence", "Observed result", "Beobachtetes Ergebnis"),
        ("diagnostics.observed.next", "Next step", "Nächster Schritt"),
        ("diagnostics.observed.watchUrl", "Watched URL (not necessarily the failed endpoint)", "Beobachtete URL (nicht unbedingt der fehlgeschlagene Endpunkt)"),
        ("diagnostics.observed.mediaItem", "Media item", "Mediendatei"),
        ("diagnostics.observed.thread", "Thread check", "Threadprüfung"),
        ("diagnostics.observed.board", "Board catalogue check", "Board-Katalogprüfung"),
        ("diagnostics.observed.media", "Media download", "Mediendownload"),
        ("diagnostics.observed.capture", "Store captured posts", "Erfasste Posts speichern"),
        ("diagnostics.observed.selection", "Media selection/filter", "Medienauswahl/-filter"),
        ("diagnostics.observed.unknown", "The available data does not identify the underlying cause.", "Die vorliegenden Daten lassen die zugrunde liegende Ursache nicht erkennen."),
        ("diagnostics.observed.dns", "Name resolution failed.", "Die Namensauflösung ist fehlgeschlagen."),
        ("diagnostics.observed.connection", "Connection failed; the remote cause is not known.", "Die Verbindung ist fehlgeschlagen; die entfernte Ursache ist unbekannt."),
        ("diagnostics.observed.tls", "Secure connection failed; no certificate cause has been established.", "Die sichere Verbindung ist fehlgeschlagen; eine Zertifikatsursache ist nicht belegt."),
        ("failure.short.proxyTunnel", "Proxy tunnel failed", "Proxy-Tunnel fehlgeschlagen"),
        ("diagnostics.observed.proxyTunnel", "The HTTP client could not establish a tunnel through the proxy. Check your system proxy settings.", "Der HTTP-Client konnte keinen Tunnel über den Proxy aufbauen. Prüfe die Systemproxy-Einstellungen."),
        ("diagnostics.observed.http403", "The server refused this request (HTTP 403); this alone does not prove a ban or login problem.", "Der Server hat diese Anfrage abgelehnt (HTTP 403); das allein belegt weder eine Sperre noch ein Anmeldeproblem."),
        ("diagnostics.observed.http404", "The requested resource was not found (HTTP 404).", "Die angeforderte Ressource wurde nicht gefunden (HTTP 404)."),
        ("diagnostics.observed.media404", "This media file was not found (HTTP 404); this does not establish the thread state.", "Diese Mediendatei wurde nicht gefunden (HTTP 404); daraus folgt keine Aussage über den Threadzustand."),
        ("diagnostics.observed.http429", "The server is throttling requests (HTTP 429).", "Der Server drosselt Anfragen (HTTP 429)."),
        ("diagnostics.observed.cancelled", "The operation was cancelled; no network timeout has been established.", "Der Vorgang wurde abgebrochen; ein Netzwerk-Timeout ist nicht belegt."),
        ("diagnostics.observed.timeout", "A deadline expired; the affected network phase is not established.", "Eine Frist ist abgelaufen; die betroffene Netzwerkphase ist nicht belegt."),
        ("diagnostics.observed.storage", "A local storage operation failed.", "Ein lokaler Speichervorgang ist fehlgeschlagen."),
        ("diagnostics.observed.invalidData", "The returned data could not be processed or verified.", "Die zurückgegebenen Daten konnten nicht verarbeitet oder verifiziert werden."),
        ("diagnostics.observed.retryAt", "Reported retry time: {0}", "Gemeldeter Wiederholungszeitpunkt: {0}"),
        ("diagnostics.observed.retry", "Choose “{0}”; the usual limits still apply.", "„{0}“ wählen; die üblichen Grenzen gelten weiterhin."),
        ("diagnostics.observed.wait", "Wait for the scheduled retry or request allowance; do not bypass the cooldown.", "Auf die geplante Wiederholung oder Anfragefreigabe warten; die Anfragepause nicht umgehen."),
        ("diagnostics.observed.checkStorage", "Check the storage target and available space, then choose “{0}”.", "Das Speicherziel und den verfügbaren Platz prüfen, dann „{0}“ wählen."),
        ("diagnostics.observed.checkSource", "Check the source settings and the reported status.", "Die Quelleinstellungen und den gemeldeten Status prüfen."),
        ("diagnostics.observed.checkSourceRetry", "Check the source settings and the reported status, then choose “{0}”.", "Die Quelleinstellungen und den gemeldeten Status prüfen, dann „{0}“ wählen."),
        ("failure.short.refused", "Refused (HTTP 403)", "Abgelehnt (HTTP 403)"),
        ("failure.short.notFound", "Not found (HTTP 404)", "Nicht gefunden (HTTP 404)"),
        ("failure.short.throttled", "Throttled (HTTP 429)", "Gedrosselt (HTTP 429)"),
        ("failure.short.dns", "Name resolution failed", "Namensauflösung fehlgeschlagen"),
        ("failure.short.connection", "Connection failed", "Verbindung fehlgeschlagen"),
        ("failure.short.tls", "Secure connection failed", "Sichere Verbindung fehlgeschlagen"),
        ("failure.short.timeout", "Timed out", "Zeitüberschreitung"),
        ("failure.short.cancelled", "Cancelled", "Abgebrochen"),
        ("failure.short.storage", "Storage error", "Speicherfehler"),
        ("failure.short.invalidData", "Invalid data", "Ungültige Daten"),
        ("failure.short.unknown", "Cause unknown", "Ursache unbekannt"),
        ("failure.short.retryAt", "Retry reported for {0}", "Wiederholung gemeldet für {0}"),
        ("diagnostics.observed.code", "Diagnostic code: {0}", "Diagnosecode: {0}"),
        ("diagnostics.clearFilters", "Reset filters", "Filter zurücksetzen"),
        ("diagnostics.filterCount", "Entries: {0} / {1} · selected: {2}", "Einträge: {0} / {1} · ausgewählt: {2}"),
        ("diagnostics.retryableTargets", "{0} retry targets", "{0} erneut anstoßbare Ziele"),
        ("diagnostics.groupProblems", "Problems", "Probleme"),
        ("diagnostics.groupActivity", "Activity", "Aktivität"),
        ("diagnostics.groupEntries", "{0} entries", "{0} Einträge"),
        ("diagnostics.overview", "Overview of the current entries", "Überblick über die aktuellen Einträge"),
        ("diagnostics.overviewCount", "× {0}", "× {0}"),
        ("diagnostics.overviewThreads", "{0} threads", "{0} Threads"),
        ("diagnostics.overviewThreads.one", "{0} thread", "{0} Thread"),
        ("diagnostics.overviewNoMessage", "No message provided", "Keine Meldung vorhanden"),
        ("diagnostics.retryScopeCount", "Number of retry targets shown in the table: {0}. The count on the Status tab covers every current entry, including waiting ones and entries without a retry action, so it can be higher.", "Anzahl der Wiederholungsziele in der Tabelle: {0}. Die Zahl auf dem Status-Tab zählt alle aktuellen Einträge, auch wartende und solche ohne Wiederholungsaktion, und kann daher höher sein."),
        ("diagnostics.noMatch", "No entries match the filters.", "Keine Einträge entsprechen den Filtern."),
        ("diagnostics.retryScope", "Retries problems for the frozen threads/boards in this scope, not the entire session. Media retries cover missing files in those threads. Limits and pause still apply. Messages without a retry action are skipped.", "Wiederholt Probleme der beim Start erfassten Threads/Boards, nicht der gesamten Sitzung. Medienversuche gelten für fehlende Dateien dieser Threads. Limits und Pause gelten weiterhin. Meldungen ohne Wiederholungsaktion werden übersprungen."),
        ("diagnostics.batchResult", "Scope: targets: {0} · checks requested/already queued: {1}/{2} · media retries queued: {3} · skipped actions: {4} · failed: {5}. Limits and pause still apply.", "Menge: Ziele: {0} · Prüfungen angefordert/bereits vorgemerkt: {1}/{2} · Medienversuche eingeplant: {3} · Aktionen übersprungen: {4} · fehlgeschlagen: {5}. Limits und Pause gelten weiterhin."),
        ("diagnostics.choose", "Select a current entry to see its context and details.", "Einen aktuellen Eintrag auswählen, um Kontext und Details zu sehen."),
        ("diagnostics.selectionGone", "The selected entry is no longer in the current snapshot. Select another entry to continue.", "Der gewählte Eintrag ist nicht mehr im aktuellen Stand enthalten. Zum Fortfahren einen anderen Eintrag auswählen."),
        ("diagnostics.session", "Session", "Sitzung"),
        ("diagnostics.warning", "Warning", "Warnung"),
        ("diagnostics.platform", "Platform", "Plattform"),
        ("diagnostics.check", "Check error", "Abruffehler"),
        ("diagnostics.media", "Media error", "Medienfehler"),
        ("diagnostics.mediaWaiting", "Media waiting", "Medien wartend"),
        ("diagnostics.transport.scope", "Session request errors", "Anfragefehler dieser Sitzung"),
        ("diagnostics.transport.requestFailed", "Network request failed", "Netzwerkanfrage fehlgeschlagen"),
        ("diagnostics.transport.responseReadFailed", "Could not read the response body", "Antwortinhalt konnte nicht gelesen werden"),
        ("diagnostics.request", "Request", "Anfrage"),
        ("diagnostics.attempt", "Attempt {0}", "Versuch {0}"),
        ("diagnostics.category", "Category", "Kategorie"),
        ("diagnostics.resource", "Thread / board", "Thread / Board"),
        ("diagnostics.message", "Message", "Meldung"),
        ("diagnostics.copy", "Copy", "Kopieren"),
        ("diagnostics.openWatch", "Show in downloads", "In Downloads zeigen"),
        ("diagnostics.removed", "This watch has been removed.", "Diese Beobachtung wurde entfernt."),
        ("nav.settings", "Settings", "Einstellungen"),
        ("nav.about", "About", "Über MeowChan"),
        ("mode.sameSession", "Same session, more detail", "Dieselbe Sitzung, mehr Details"),
        ("downloads.search", "Search", "Suchen"),
        ("downloads.searchPlaceholder", "Find local downloads: title, board, ID, URL or status", "Lokale Downloads suchen: Titel, Board, ID, URL oder Status"),
        ("downloads.searchCount", "{0} results", "{0} Treffer"),
        ("downloads.searchClear", "Clear", "Leeren"),
        ("downloads.searchEmpty", "No matches in this tab.", "Keine Treffer in diesem Tab."),
        ("downloads.searchClearQuery", "Clear search text", "Suchtext löschen"),
        ("downloads.searchShowBoards", "Show {0} matching boards", "{0} passende Boards anzeigen"),
        ("downloads.searchShowThreads", "Show {0} matching threads", "{0} passende Threads anzeigen"),
        ("downloads.copyListUrls", "Copy list URLs ({0})", "Listen-URLs kopieren ({0})"),
        ("downloads.copyResultUrls", "Copy result URLs ({0})", "Treffer-URLs kopieren ({0})"),
        ("downloads.copyListUrlsHint", "Copies the thread and board URLs shown in both lists, each only once. While a search is active, only the matching entries are copied.", "Kopiert die Thread- und Board-URLs beider Listen, jede nur einmal. Bei aktiver Suche nur die Treffer."),
        ("downloads.copyListUrlsNone", "The list shows no URLs to copy.", "Die Liste zeigt keine URLs zum Kopieren."),
        ("downloads.listUrlsCopied", "List URLs copied: {0}", "Kopierte Listen-URLs: {0}"),
        ("downloads.resultUrlsCopied", "Result URLs copied: {0} (search results only)", "Kopierte Treffer-URLs: {0} (nur Suchtreffer)"),
        ("column.missingMedia", "Not saved / errors", "Ungespeichert / Fehler"),
        ("column.earliestRetry", "Earliest retry", "Frühestens erneut"),
        ("column.missingMediaHint", "Selected media not yet saved, including pending or waiting transfers. Excluded media do not count.", "Noch nicht gespeicherte ausgewählte Medien, einschließlich ausstehender oder wartender Transfers. Ausschlüsse zählen nicht mit."),
        ("column.earliestRetryHint", "Known earliest retry time. Queue and source limits still apply; — means unknown.", "Bekannte Frühfrist. Warteschlange und Quellenlimits gelten weiterhin; — bedeutet unbekannt."),
        ("detail.knownMedia", "{0} known · {1} excluded", "{0} bekannt · {1} ausgeschlossen"),
        ("admission.repairInvalid", "Use a complete HTTP or HTTPS URL for a thread or board.", "Eine vollständige HTTP- oder HTTPS-URL zu einem Thread oder Board verwenden."),
        ("admission.repairUnsupported", "This address does not match a supported thread or board URL. Copy its full address from the source.", "Diese Adresse passt zu keiner unterstützten Thread- oder Board-URL. Die vollständige Adresse von der Quelle kopieren."),
        ("admission.repairFormat", "Example URL format: {0}", "Beispiel für das URL-Format: {0}"),
        ("admission.repairExample", "Example from your session: {0}", "Beispiel aus deiner Sitzung: {0}"),
        ("admission.repairSources", "Supported sources: {0}", "Unterstützte Quellen: {0}"),
        ("admission.repairNoSources", "No sources are currently available. Check Plugins.", "Derzeit ist keine Quelle verfügbar. Prüfe die Plugins."),
        ("mode.simple", "Simple", "Einfach"),
        ("mode.advanced", "Advanced", "Erweitert"),
        ("mode.barebones", "Barebones", "Minimal"),
        ("theme.dark", "Dark", "Dunkel"),
        ("theme.light", "Light", "Hell"),
        ("density.compact", "Compact", "Kompakt"),
        ("action.retry", "Retry", "Wiederholen"),
        ("action.reload", "Reload", "Erneut laden"),
        ("dialog.error.sessionEnding", "The session is closing. Reopen the app and try again.", "Die Sitzung wird gerade beendet. Öffne die App erneut und versuche es noch einmal."),
        ("dialog.error.invalidData", "The saved data could not be read. Check the file or restore a backup.", "Die gespeicherten Daten sind nicht lesbar. Prüfe die Datei oder stelle eine Sicherung wieder her."),
        ("dialog.error.fileAccess", "Check that the file is accessible and try again.", "Prüfe, ob die Datei zugänglich ist, und versuche es erneut."),
        ("dialog.error.retry", "Try again in a moment.", "Versuche es gleich noch einmal."),
        ("action.add", "Add", "Hinzufügen"),
        ("action.openFolder", "Open folder", "Ordner öffnen"),
        ("action.openBrowser", "Open in browser", "Im Browser öffnen"),
        ("action.remove", "Remove", "Entfernen"),
        ("action.copyUrl", "Copy URL", "URL kopieren"),
        ("action.copyAllUrls", "Copy all URLs", "Alle URLs kopieren"),
        ("action.cancel", "Cancel", "Abbrechen"),
        ("action.close", "Close", "Schließen"),
        ("window.minimize", "Minimize", "Minimieren"),
        ("window.maximize", "Maximize", "Maximieren"),
        ("window.restore", "Restore", "Wiederherstellen"),
        ("action.exit", "Exit", "Beenden"),
        ("action.details", "Details", "Details"),
        ("action.hideDetails", "Hide details", "Details ausblenden"),
        ("action.showDetails", "Show details", "Details anzeigen"),
        ("shell.subtitle", "Open-source imageboard downloader — now with 100% more cats", "Open-Source-Imageboard-Downloader — jetzt mit 100 % mehr Katzen"),
        ("shell.switchToLight", "Switch to light theme", "Zum hellen Farbschema wechseln"),
        ("shell.switchToDark", "Switch to dark theme", "Zum dunklen Farbschema wechseln"),
        ("shell.theme.followSystem", "Follow system", "System folgen"),
        ("shell.mode", "View", "Ansicht"),
        ("shell.ready", "Watching for updates", "Neue Inhalte werden beobachtet"),
        ("shell.starting", "Restoring session…", "Sitzung wird wiederhergestellt…"),
        ("shell.recoveryFailed", "Session could not be restored", "Sitzung konnte nicht wiederhergestellt werden"),
        ("shell.stopping", "Stopping downloads…", "Downloads werden beendet…"),
        ("shell.importing", "Adding URLs…", "URLs werden hinzugefügt…"),
        ("shell.version", "Version {0}", "Version {0}"),
        ("downloads.title", "Downloads", "Downloads"),
        ("downloads.threads", "Threads", "Threads"),
        ("downloads.boards", "Boards", "Boards"),
        ("downloads.empty", "Paste a thread or board URL above and press Add. Progress appears here; saved threads open in the Archive.", "Oben eine Thread- oder Board-URL einfügen und Hinzufügen drücken. Hier erscheint der Fortschritt; gespeicherte Threads liest du im Archiv."),
        // UX flows AP1: the one-time line after the first successful Add; {0} is the Archive's name with its shortcut.
        ("downloads.archiveHint", "Added. Posts and media are being saved. Read the thread in the Archive ({0}) or double-click its row. A thread keeps being watched after 100 %.", "Hinzugefügt. Posts und Medien werden gespeichert. Den Thread liest du im Archiv ({0}) oder per Doppelklick auf die Zeile. Ein Thread wird auch bei 100 % weiter beobachtet."),
        ("downloads.archiveHint.open", "Open in Archive", "Im Archiv öffnen"),
        ("downloads.archiveHint.dismiss", "Got it", "Verstanden"),
        ("downloads.urlPlaceholder", "Paste thread or board URLs…", "Thread- oder Board-URLs einfügen…"),
        ("downloads.pasteSubmits", "Submit URLs immediately on paste", "URLs beim Einfügen sofort übernehmen"),
        ("downloads.pasteSubmits.placeholder", "Paste URLs to add them immediately…", "URLs zum sofortigen Hinzufügen einfügen…"),
        ("downloads.pasteSubmits.hint", "Paste valid URLs into the empty Downloads field to add them immediately, one per line.", "Gültige URLs im leeren Downloads-Feld werden sofort übernommen, eine pro Zeile."),
        ("downloads.addHint", "Add (Enter) · empty: from clipboard", "Hinzufügen (Enter) · leer: aus Zwischenablage"),
        ("admission.status.added", "{0} added", "{0} hinzugefügt"),
        ("admission.status.duplicate", "{0} already watched", "{0} bereits beobachtet"),
        ("admission.status.rejected", "{0} rejected", "{0} abgelehnt"),
        ("admission.status.busy", "Adding…", "Wird hinzugefügt…"),
        ("admission.status.failed", "Could not add", "Nicht hinzugefügt"),
        ("admission.details.open", "{0}. Open details with {1}.", "{0}. Details mit {1} öffnen."),
        ("admission.details.last", "Show last results", "Letzte Ergebnisse anzeigen"),
        ("admission.details.copy", "Copy report", "Bericht kopieren"),
        ("settings.topic.browserLinks", "Links from the browser", "Links aus dem Browser"),
        ("settings.browserLinks.accept", "Accept links from the browser", "Links aus dem Browser annehmen"),
        ("settings.browserLinks.acceptHint", "Use meow-add://… to add a thread or meow-open://… to open it. Once saved, this profile setting also covers meowchan:// links. Registration applies to your OS account.", "Mit meow-add://… fügst du einen Thread hinzu, mit meow-open://… öffnest du ihn. Nach dem Speichern gilt der Schalter im Profil auch für meowchan://. Die Registrierung gilt für dein Betriebssystemkonto."),
        ("settings.browserLinks.register", "Register", "Registrieren"),
        ("settings.browserLinks.remove", "Remove", "Entfernen"),
        ("settings.browserLinks.registered", "Registered", "Registriert"),
        ("settings.browserLinks.notRegistered", "Not registered", "Nicht registriert"),
        ("settings.browserLinks.name", "Scheme name", "Schemaname"),
        ("settings.browserLinks.action", "Link action", "Linkaktion"),
        ("settings.browserLinks.count", "Maximum custom schemes", "Maximale Anzahl eigener Schemata"),
        ("settings.browserLinks.maxLength", "Maximum name length", "Maximale Namenslänge"),
        ("settings.browserLinks.create", "Add scheme", "Schema hinzufügen"),
        ("settings.browserLinks.mac", "Custom schemes are unavailable on macOS.", "Eigene Schemata sind auf macOS nicht verfügbar."),
        ("settings.browserLinks.syntax", "Start with a letter. Use at least two characters (A–Z, a–z, 0–9, +, -, .).", "Beginne mit einem Buchstaben. Nutze mindestens zwei Zeichen (A–Z, a–z, 0–9, +, -, .)."),
        ("settings.browserLinks.length", "Character limit: {0}.", "Zeichenlimit: {0}."),
        ("settings.browserLinks.reserved", "This scheme is reserved. Choose another name.", "Dieses Schema ist reserviert. Wähle einen anderen Namen."),
        ("settings.browserLinks.duplicate", "This scheme is already in the list.", "Dieses Schema steht schon in der Liste."),
        ("settings.browserLinks.limit", "Limit of {0} custom schemes reached.", "Die Grenze von {0} eigenen Schemata ist erreicht."),
        ("settings.browserLinks.none", "No active schemes", "Keine aktiven Schemata"),
        ("settings.browserLinks.saveFirst", "Save the changes to check the registration.", "Speichere die Änderungen, um die Registrierung zu prüfen."),
        ("settings.browserLinks.otherPath", "Registration incomplete or for another path", "Registrierung unvollständig oder für einen anderen Pfad"),
        ("settings.browserLinks.unavailable", "Registration status unavailable", "Registrierungsstatus nicht verfügbar"),
        ("settings.browserLinks.checking", "Checking registration…", "Registrierung wird geprüft…"),
        ("settings.browserLinks.changeFailed", "Could not change the registration.", "Die Registrierung konnte nicht geändert werden."),
        ("urlLaunch.browserLinksDisabled", "This profile declines browser links. You can enable them in Settings under Links from the browser.", "Dieses Profil weist Browserlinks ab. Du kannst sie in den Einstellungen unter „Links aus dem Browser“ erlauben."),
        ("urlLaunch.nativeRejected", "MeowChan could not process the link.", "MeowChan konnte den Link nicht verarbeiten."),
        ("urlLaunch.preview", "Link preview", "Link-Vorschau"),
        ("urlLaunch.opened", "Opened", "Geöffnet"),
        ("urlLaunch.openedCount", "Opened links ({0})", "Geöffnete Links ({0})"),
        ("urlLaunch.confirmInDownloads", "Enter the address again in Downloads to review and authorize the source.", "Gib die Adresse erneut in Downloads ein, um die Quelle zu prüfen und freizugeben."),
        ("urlLaunch.setupRequired", "Complete the initial setup, then open the link again.", "Schließe die Ersteinrichtung ab und öffne dann den Link erneut."),
        ("downloads.inputHint", "Paste thread or board URLs. Empty Add imports from the clipboard.", "Thread- oder Board-URLs einfügen. Hinzufügen ohne Eingabe liest die Zwischenablage."),
        ("downloads.noSessionResults", "No results yet in this session.", "In dieser Sitzung gibt es noch keine Ergebnisse."),
        ("downloads.threadsCount", "Threads ({0})", "Threads ({0})"),
        ("downloads.boardsCount", "Boards ({0})", "Boards ({0})"),
        ("downloads.boardsEmpty", "Add a board URL to discover its threads automatically.", "Eine Board-URL hinzufügen, um deren Threads automatisch aufzunehmen."),
        ("column.source", "Source", "Quelle"),
        ("column.sourceBoard", "Source / board", "Quelle / Board"),
        ("column.threadTitle", "Thread / title", "Thread / Titel"),
        ("column.mediaTransfer", "Media / transfer", "Medien / Transfer"),
        ("column.board", "Board", "Board"),
        ("column.threadId", "Thread ID", "Thread-ID"),
        ("column.status", "Status", "Status"),
        ("column.queued", "Queued", "Wartend"),
        ("column.active", "Active", "Aktiv"),
        ("detail.statistics", "{0}/{1} saved · {2} pending · {3}/{4} queued/active", "{0}/{1} gespeichert · {2} offen · {3}/{4} wartend/aktiv"),
        ("detail.knownOnly", "{0} known", "{0} bekannt"),
        ("detail.moreActions", "More actions", "Weitere Aktionen"),
        ("media.stage.goToNumber", "Go to number…", "Zu Nummer springen…"),
        ("media.stage.goToRange", "Enter a number from 1 to {0}.", "Gib eine Nummer von 1 bis {0} ein."),
        ("media.stage.goToUnavailable", "Number {0} is outside the current view.", "Nummer {0} ist in der aktuellen Ansicht ausgeblendet."),
        ("media.link.board", "Show {0} in Media", "{0} in Medien anzeigen"),
        ("media.link.boardMenu", "Show this board in Media", "Dieses Board in Medien anzeigen"),
        ("media.link.thread", "Open thread in reader · middle click: only this thread’s media", "Thread im Reader öffnen · Mittelklick: nur Medien dieses Threads"),
        ("media.link.downloadThread", "Open thread in reader", "Thread im Reader öffnen"),
        ("media.link.post", "Open post in reader", "Post im Reader öffnen"),
        ("media.link.jumpPost", "Jump to post", "Zum Post springen"),
        ("media.link.copyTitle", "Copy thread title", "Threadtitel kopieren"),
        ("media.stage.thread", "Thread", "Thread"),
        ("media.stage.onlyThread", "Only this thread", "Nur dieser Thread"),
        ("media.stage.inMedia", "In Media", "In Medien"),
        ("media.stage.read", "Read", "Lesen"),
        ("media.stage.tagsAndLabel", "Tags and label…", "Tags und Label…"),
        ("media.stage.ratingHint", "Rate 1–5 · click again to clear", "Mit 1–5 Sternen bewerten · erneut klicken zum Entfernen"),
        ("media.stage.moreActions", "More media actions", "Weitere Medienaktionen"),
        ("media.stage.video", "Video", "Video"),
        ("detail.priority", "Priority", "Priorität"),
        ("detail.threadSelection", "Selected threads ({0})", "Ausgewählte Threads ({0})"),
        ("detail.boardSelection", "Selected boards ({0})", "Ausgewählte Boards ({0})"),
        ("detail.post", "Post", "Post"),
        ("detail.previewTabs", "Detail tabs", "Detailreiter"),
        ("detail.postsTab", "Posts", "Beiträge"),
        ("detail.mediaTab", "Media", "Medien"),
        ("detail.recentPosts", "Recent posts", "Letzte Beiträge"),
        // MR-04: the keys of a reply's row and images (Space, Enter, Esc, Left, Right) are the {0}…{4} of these texts (InspectorPostKeys),
        // so macOS shows its glyphs and the other platforms their key names.
        ("detail.expandRecentPost", "{0} expands the post. {1} opens it in the reader.", "{0} klappt den Post auf. {1} öffnet ihn im Reader."),
        ("detail.collapseRecentPost", "{0} shows the image in the gallery. {2} collapses the post. {1} opens it in the reader.", "{0} zeigt das Bild in der Galerie. {2} klappt den Post zu. {1} öffnet ihn im Reader."),
        ("detail.collapseRecentManyImages", "{0} shows the image in the gallery. {3} and {4} switch the image. {2} collapses the post. {1} opens it in the reader.", "{0} zeigt das Bild in der Galerie. {3} und {4} wechseln das Bild. {2} klappt den Post zu. {1} öffnet ihn im Reader."),
        ("detail.collapseRecentTextPost", "{2} collapses the post. {1} opens it in the reader.", "{2} klappt den Post zu. {1} öffnet ihn im Reader."),
        ("detail.postImageOpen", "{0} or a click shows this image in the gallery.", "{0} oder ein Klick zeigt dieses Bild in der Galerie."),
        ("detail.postImageSwitch", "{0} or a click shows this image in the gallery. {3} and {4} switch the image.", "{0} oder ein Klick zeigt dieses Bild in der Galerie. {3} und {4} wechseln das Bild."),
        // MR-05: quotes open inside the opened post; "Replies" lists who answers it; two limits of it are settings.
        ("detail.repliesLabel", "Replies", "Antworten"),
        ("detail.repliesToggle", "Toggle {0} replies", "{0} Antworten ein- oder ausklappen"),
        ("detail.replyExpand", "more", "mehr"),
        ("detail.replyCollapse", "less", "weniger"),
        ("detail.repliesMore", "+{0} more", "+{0} weitere"),
        ("detail.repliesMoreCount", "+{0} more replies", "+{0} weitere Antworten"),
        ("detail.repliesFewer", "Show fewer replies", "Weniger Antworten anzeigen"),
        ("detail.replyShow", "Show reply {0}", "Antwort {0} anzeigen"),
        ("detail.nestedLabel", "Quoted post {0}", "Zitierter Post {0}"),
        ("detail.nestedOpen", "Open quoted post in reader", "Zitierten Post im Reader öffnen"),
        ("detail.nestedClose", "Close quoted post", "Zitierten Post schließen"),
        ("detail.quoteLines", "Lines of a quoted post", "Zeilen eines zitierten Posts"),
        ("detail.replyRefs", "Replies listed per post", "Antworten pro Post in der Liste"),
        ("detail.openRecentPost", "Open in reader", "Im Reader öffnen"),
        ("detail.postFilter.group", "Filter posts", "Beiträge filtern"),
        ("detail.postFilter.allLabel", "All", "Alle"),
        ("detail.postFilter.withMediaLabel", "With media", "Mit Medien"),
        ("detail.postFilter.searchPlaceholder", "Search posts", "Beiträge durchsuchen"),
        ("detail.postFilter.reader", "Reader", "Reader"),
        ("detail.postFilter.gallery", "Gallery", "Galerie"),
        ("detail.postFilter.all", "All {0}", "Alle {0}"),
        ("detail.postFilter.withMedia", "With media {0}", "Mit Medien {0}"),
        ("detail.openingMedia", "Opening post image", "Bild des Eröffnungsposts"),
        ("detail.postLimit", "Maximum recent posts", "Maximale Anzahl letzter Posts"),
        ("detail.mediaHeight", "Image height in Details (%)", "Bildhöhe in Details (%)"),
        ("detail.mediaStrip", "Thumbnails beside the large image", "Vorschaubilder neben dem großen Bild"),
        ("detail.postImage", "Image {0} of {1}", "Bild {0} von {1}"),
        ("detail.moreMedia", "More images: {0}", "Weitere Bilder: {0}"),
        ("postMedia.filmstrip", "Media filmstrip of this post", "Medien-Filmstreifen dieses Posts"),
        ("postMedia.filmstripItem", "Show medium {0} of {1}: {2}", "Medium {0} von {1} anzeigen: {2}"),
        ("postMedia.filmstripVideoItem", "Show video {0} of {1}: {2}", "Video {0} von {1} anzeigen: {2}"),
        ("gallery.post.media", "Media in this post ({0})", "Medien in diesem Post ({0})"),
        ("detail.showSource", "Show URL and folder", "URL und Ordner anzeigen"),
        ("detail.hideSource", "Hide URL and folder", "URL und Ordner ausblenden"),
        ("detail.boardPreview", "Select a thread on this board to preview its posts and media.", "Wähle einen Thread dieses Boards, um seine Posts und Medien zu sehen."),
        ("detail.selectOneThread", "Select one thread to see its posts and media.", "Wähle einen einzelnen Thread, um seine Posts und Medien zu sehen."),
        ("detail.postsLoading", "Loading posts…", "Posts werden geladen…"),
        ("detail.postsEmpty", "No posts to preview.", "Keine Posts für die Vorschau."),
        ("detail.openingPostUnavailable", "Opening post unavailable.", "Eröffnungspost nicht verfügbar."),
        ("detail.postsError", "Could not load posts.", "Die Posts konnten nicht geladen werden."),
        ("detail.media", "Media", "Medien"),
        ("detail.mediaCount", "Media ({0})", "Medien ({0})"),
        ("detail.stage", "Stage", "Bühne"),
        ("detail.stageClose", "Close stage", "Bühne schließen"),
        ("detail.stageResize", "Resize stage and grid", "Größe von Bühne und Raster ändern"),
        ("detail.stageResizeHint", "Drag or use the arrow keys; double-click restores the default", "Ziehe oder nutze die Pfeiltasten; Doppelklick stellt den Standard her"),
        ("detail.stageKeys", "Left and right browse media. Space plays or pauses video. Enter opens the gallery, Esc closes the stage.", "Pfeil links und rechts blättern. Die Leertaste startet oder pausiert das Video. Enter öffnet die Galerie, Esc schließt die Bühne."),
        ("detail.stageVideoHint", "Click the picture or press Enter to open the gallery. Space plays or pauses the video here. The center play button starts playback here.", "Klicke auf das Bild oder drücke Enter, um die Galerie zu öffnen. Die Leertaste startet oder pausiert das Video hier. Der Play-Knopf in der Mitte startet die Wiedergabe hier."),
        ("detail.previewSettings", "Detail panel settings", "Detailpanel-Einstellungen"),
        ("detail.split", "Read + media", "Lesen + Medien"),
        ("detail.splitMode", "Reading layout", "Leseaufbau"),
        ("detail.splitAuto", "Automatic (when wide enough)", "Automatisch (wenn breit genug)"),
        ("detail.splitOn", "Posts beside media", "Beiträge neben Medien"),
        ("detail.splitOff", "Media inside the post", "Medien im Post"),
        ("detail.splitShare", "Post list width (%)", "Breite der Postliste (%)"),
        ("detail.excerptLines", "Lines per post", "Zeilen je Post"),
        ("detail.splitResize", "Resize post list and media", "Breite von Postliste und Medien ändern"),
        ("detail.splitResizeHint", "Drag or use Left/Right arrows; double-click restores the default", "Ziehe oder nutze Pfeil links/rechts; Doppelklick stellt den Standard her"),
        ("detail.mediaPane", "Media of the selected post", "Medien des gewählten Posts"),
        ("detail.mediaPaneEmpty", "This post has no media.", "Dieser Post hat keine Medien."),
        ("detail.previewPlacement", "Detail panel placement", "Position des Detailpanels"),
        ("detail.previewPlacementAuto", "Automatic", "Automatisch"),
        ("detail.previewPlacementRight", "Right", "Rechts"),
        ("detail.previewPlacementBottom", "Bottom", "Unten"),
        ("detail.infoBoardSource", "Board / source", "Board / Quelle"),
        ("detail.infoCreated", "Created", "Erstellt"),
        ("detail.infoLastPost", "Last post", "Letzter Beitrag"),
        ("detail.infoCounts", "Posts / media / replies", "Beiträge / Medien / Antworten"),
        ("detail.infoStorage", "Storage used", "Belegter Speicher"),
        ("detail.infoLastCheck", "Last check", "Letzter Check"),
        ("detail.infoNextCheck", "Next check", "Nächster Check"),
        ("detail.infoCountsValue", "{0} / {1:N0} / {2}", "{0} / {1:N0} / {2}"),
        ("detail.infoTab", "Info", "Infos"),
        ("detail.startupTab", "Default tab in the detail panel", "Standard-Tab im Detailpanel"),
        ("detail.startupTabLast", "Last used", "Wie zuletzt"),
        ("detail.infoThread", "Thread information", "Thread-Informationen"),
        ("detail.infoWatch", "Watch", "Beobachtung"),
        ("detail.infoWatchRules", "Watch rules", "Watch-Regeln"),
        ("detail.infoPostFilter", "Hidden by active post filters.", "Wegen aktiver Post-Filter ausgeblendet."),
        ("detail.infoPaused", "Paused", "Pausiert"),
        ("detail.infoSessionPaused", "Session paused. Checks and transfers are paused for all watched threads and boards.", "Sitzung pausiert. Prüfungen und Downloads aller beobachteten Threads und Boards sind angehalten."),
        ("detail.infoSessionInterval", "{0} (session-wide)", "{0} (sitzungsweit)"),
        ("detail.infoSourceArchived", "Archived at the source", "An der Quelle archiviert"),
        ("detail.infoLocalTransfers", "Local transfers: {0:N0} active · {1:N0} queued", "Lokale Downloads: {0:N0} aktiv · {1:N0} eingereiht"),
        ("detail.infoUsedBytes", "{0} used", "{0} belegt"),
        ("detail.infoMediaRulesAction", "Media rules…", "Medienregeln…"),
        ("detail.infoGlobalCheckSettings", "Global check settings…", "Globale Prüfeinstellungen…"),
        ("detail.infoReadOpeningPost", "Read", "Lesen"),
        ("detail.infoOpenGallery", "Open gallery", "Galerie öffnen"),
        ("detail.infoExportHtml", "Export HTML…", "HTML exportieren…"),
        ("detail.infoMediaHidden", "Media hidden by the content profile", "Medien durch das Inhaltsprofil ausgeblendet"),
        ("detail.infoMetrics", "Metrics", "Kennzahlen"),
        ("detail.infoTimes", "Times", "Zeiten"),
        ("detail.infoSourceTimes", "Source and times", "Quelle und Zeiten"),
        ("detail.infoMediaRule", "Media rule", "Medienregel"),
        ("detail.infoCheckInterval", "Check interval", "Prüfintervall"),
        ("detail.infoAdaptiveInterval", "Adaptive · {0:N0}–{1}", "Adaptiv · {0:N0}–{1}"),
        ("detail.infoDownloadStatus", "Download status", "Download-Status"),
        ("detail.infoOverview", "Overview", "Übersicht"),
        ("settings.downloads.info.headerWidth", "Width for single-line Downloads header", "Breite für einzeiligen Downloads-Kopf"),
        ("settings.downloads.info.headerLabelsWidth", "Width for Downloads header labels", "Breite für Beschriftungen im Downloads-Kopf"),
        ("settings.downloads.info.twoColumnsWidth", "Width for side-by-side Info sections", "Breite für nebeneinanderliegende Info-Bereiche"),
        ("settings.downloads.info.threeColumnsWidth", "Width for replies beside the opening post", "Breite für Antworten neben dem Eröffnungspost"),
        ("settings.downloads.info.watchHeight", "Open Watch from this height", "Beobachtung ab dieser Höhe öffnen"),
        ("settings.downloads.info.sourceHeight", "Open Source from this height", "Quelle ab dieser Höhe öffnen"),
        ("settings.downloads.info.replyLimit", "Maximum direct replies in Info", "Höchstens so viele Direktantworten im Info-Tab"),
        ("settings.downloads.info.noticeReadingHeight", "Minimum reading height below notices in the half-height dock", "Mindestlesehöhe unter Hinweisen im halbhohen Dock"),
        ("settings.downloads.posts.sideRepliesEnabled", "Place replies beside short posts", "Antworten neben kurzen Beiträgen anzeigen"),
        ("settings.downloads.posts.sideRepliesEnabledHint", "Shows the reply preview column to the right of short posts in Downloads when enough width is available.", "Zeigt die Antwortvorschau in Downloads rechts neben kurzen Beiträgen, sobald genug Breite frei ist."),
        ("settings.downloads.posts.shortPostMaxChars", "Maximum characters for a short post", "Maximale Zeichenzahl für kurze Beiträge"),
        ("settings.downloads.posts.shortPostMaxLines", "Maximum lines for a short post", "Maximale Zeilenzahl für kurze Beiträge"),
        ("settings.downloads.posts.sidePostTextMinWidth", "Minimum post text width beside replies", "Mindestbreite für Beitragstext neben Antworten"),
        ("settings.downloads.posts.sideReplyMinWidth", "Minimum side reply column width", "Mindestbreite der seitlichen Antwortspalte"),
        ("settings.downloads.posts.sideReplyMaxWidth", "Maximum side reply column width", "Höchstbreite der seitlichen Antwortspalte"),
        ("settings.downloads.posts.replyPreviewMaxLines", "Preview lines per reply in Downloads", "Vorschauzeilen je Antwort in Downloads"),
        ("settings.downloads.posts.initialVisibleReplies", "Initially visible replies per post", "Zunächst sichtbare Antworten je Beitrag"),
        ("settings.downloads.posts.filterActionLabelsWidth", "Minimum width for Posts toolbar labels", "Mindestbreite für Beschriftungen in der Beitragsleiste"),
        ("settings.downloads.posts.filterSearchMinWidth", "Minimum width for inline Posts search", "Mindestbreite für einzeilige Beitragssuche"),
        ("detail.infoSourceStorage", "Source", "Quelle"),
        ("detail.infoFilesOnDisk", "Files on disk", "Dateien auf dem Datenträger"),
        ("detail.infoOpenOpeningGallery", "Open OP in gallery", "Eröffnungspost in Galerie öffnen"),
        ("detail.infoOpeningPost", "Opening post", "Eröffnungspost"),
        ("detail.infoShowPosts", "Show posts", "Beiträge anzeigen"),
        ("detail.infoShowMedia", "Show media", "Medien anzeigen"),
        ("detail.infoRetry", "Retry", "Erneut versuchen"),
        ("detail.infoProblems", "Problems", "Probleme"),
        ("detail.problemsTab", "Problems ({0})", "Probleme ({0})"),
        ("detail.problemsRetry", "Retry missing media", "Fehlende Medien erneut versuchen"),
        ("detail.problemsHelp", "Choose an action for each affected file.", "Wähle für jede betroffene Datei eine passende Aktion."),
        ("detail.problemAttempts", "Attempts: {0}", "Versuche: {0}"),
        ("detail.problemTime", "Last error: {0}", "Letzter Fehler: {0}"),
        ("detail.problemOpenFile", "Open file", "Datei öffnen"),
        ("detail.problemOpenSource", "Open source", "Quelle öffnen"),
        ("detail.watchSettings", "Watch settings…", "Watch-Einstellungen…"),
        ("detail.previewLoading", "Loading media previews…", "Medienvorschau wird geladen…"),
        ("detail.previewEmpty", "No saved media to preview.", "Keine gespeicherten Medien für die Vorschau."),
        ("detail.previewError", "Could not load media previews.", "Die Medienvorschau konnte nicht geladen werden."),
        ("detail.imagePreviewKeys", "P to preview, Esc to close", "P für Vorschau, Esc zum Schließen"),
        ("detail.imageTile", "Image {0} of {1}, {2}", "Bild {0} von {1}, {2}"),
        ("detail.videoTile", "Video {0} of {1}, {2}", "Video {0} von {1}, {2}"),
        ("detail.tileCount", "Maximum tiles in the collapsed bar", "Maximale Kachelzahl in der eingeklappten Leiste"),
        ("detail.tileSize", "Filmstrip and findings tile size (DIP)", "Kachelgröße für Filmstreifen und Funde (DIP)"),
        ("detail.tileMinimumEdge", "Minimum media tile edge (DIP)", "Minimale Kachelkante im Medienraster (DIP)"),
        ("detail.tileMaximumEdge", "Maximum media tile edge (DIP)", "Maximale Kachelkante im Medienraster (DIP)"),
        ("detail.tileEdgeOrder", "The maximum tile edge must be at least as large as the minimum.", "Die maximale Kachelkante muss mindestens so groß sein wie die minimale."),
        ("detail.read", "Read", "Lesen"),
        // Short form of check.action / check.boardAction for the details row only; the full label stays in tooltip and accessible name.
        ("detail.check", "Check", "Prüfen"),
        ("detail.folder", "Folder", "Ordner"),
        ("detail.browser", "Browser", "Browser"),
        ("detail.title", "Details", "Details"),
        ("detail.panel.resize", "Drag to change the width of the details panel, or use the arrow keys when this edge has focus", "Ziehe, um die Breite der Details-Leiste zu ändern, oder nutze die Pfeiltasten, wenn dieser Rand den Fokus hat"),
        ("detail.panel.resizeToggle", "Double-click to switch between {0} and {1} px", "Doppelklick wechselt zwischen {0} und {1} px"),
        ("detail.empty", "Select a thread or board to see its details.", "Einen Thread oder ein Board für Details auswählen."),
        ("detail.url", "URL", "URL"),
        ("detail.directory", "Download folder", "Downloadordner"),
        ("detail.copyDirectory", "Copy folder path", "Ordnerpfad kopieren"),
        ("detail.noDirectory", "No download folder", "Kein Downloadordner"),
        ("detail.urlCopied", "URL copied", "URL kopiert"),
        ("detail.dock.resize", "Resize details", "Höhe der Details ändern"),
        ("detail.dock.resizeHint", "Drag or use Up/Down. Double-click cycles Compact, Half and Large.", "Ziehen oder Pfeil auf/ab drücken. Doppelklick wechselt zwischen Kompakt, Halb und Groß."),
        ("detail.dock.size.bar", "Bar", "Leiste"),
        ("detail.dock.size.compact", "Compact", "Kompakt"),
        ("detail.dock.size.half", "Half", "Halb"),
        ("detail.dock.size.large", "Large", "Groß"),
        ("detail.dock.size.full", "Full height", "Volle Höhe"),
        ("detail.dock.size.custom", "Custom", "Eigene"),
        ("detail.dock.close", "Close details", "Details schließen"),
        ("detail.dock.drag", "Drag details panel", "Detailbereich per Ziehen verschieben"),
        ("detail.dock.dragHint", "Drag the header to move the details panel. Press Esc to cancel.", "Ziehe am Kopf des Detailbereichs, um ihn zu verschieben. Esc bricht ab."),
        ("detail.dock.collapse", "Collapse details to a bar", "Details zur Leiste einklappen"),
        ("detail.dock.expand", "Expand details", "Details aufklappen"),
        ("detail.dock.maximize", "Details at full height", "Details in voller Höhe"),
        ("detail.dock.restore", "Show the list again", "Liste wieder zeigen"),
        ("detail.dock.previous", "Previous thread", "Voriger Thread"),
        ("detail.dock.next", "Next thread", "Nächster Thread"),
        ("detail.dock.position", "{0} of {1}", "{0} von {1}"),
        ("detail.dock.sizeSetting", "Height below the list", "Höhe unter der Liste"),
        ("detail.dock.listRows", "Rows the list keeps", "Zeilen, die die Liste behält"),
        ("command.details.size.larger", "Enlarge details", "Details vergrößern"),
        ("command.details.size.smaller", "Shrink details", "Details verkleinern"),
        ("command.details.size.full", "Show details at full height", "Details in voller Höhe anzeigen"),
        ("detail.dock.posts", "Posts: {0}", "Anzahl der Beiträge: {0}"),
        ("detail.knownHint", "Known media can change as new posts arrive. 100% does not end watching.", "Neue Posts können weitere Medien enthalten. 100 % beendet die Beobachtung nicht."),
        ("detail.removeHint", "Removing a watch keeps downloaded files.", "Entfernen behält heruntergeladene Dateien."),
        ("detail.boardRemoveHint", "Removing a board keeps its admitted threads and downloaded files.", "Board entfernen behält aufgenommene Threads und Dateien."),
        ("detail.status", "Status", "Status"),
        ("status.pending", "Pending", "Wartend"),
        ("status.checking", "Checking", "Wird geprüft"),
        ("status.downloading", "Downloading", "Wird heruntergeladen"),
        ("status.finished", "Finished", "Fertig"),
        ("status.noMedia", "No media", "Keine Medien"),
        ("status.error", "Error", "Fehler"),
        ("status.notFound", "Not found", "Nicht gefunden"),
        ("status.stopped", "Stopped", "Gestoppt"),
        ("status.sourceUnavailable", "Source unavailable", "Quelle nicht verfügbar"),
        ("status.unknown", "Unknown", "Unbekannt"),
        ("status.monitoring", "Watching", "Wird beobachtet"),
        ("status.checkFailed", "Check failed · {0}", "Prüfung fehlgeschlagen · {0}"),
        ("status.archived", "Archived · {0}", "Archiviert · {0}"),
        ("status.unavailable", "No longer available · {0}", "Nicht mehr verfügbar · {0}"),
        ("request.waiting", "Waiting for request slot", "Wartet auf Anfragefreigabe"),
        ("request.cooldown", "Request cooldown", "Anfragepause"),
        ("request.cooldownSeconds", "Request cooldown ({0:0} s)", "Anfragepause ({0:0} s)"),
        ("request.checking", "Checking", "Wird geprüft"),
        ("progress.media", "{0} / {1} saved / selected ({2:0.##}%)", "{0} / {1} gespeichert / ausgewählt ({2:0.##} %)"),
        ("settings.title", "Settings", "Einstellungen"),
        ("settings.save.hint", "Changes are applied when you save.", "Änderungen werden beim Speichern übernommen."),
        ("settings.downloads", "Downloads", "Downloads"),
        ("settings.behavior", "Session and window", "Sitzung und Fenster"),
        ("settings.interface", "Interface", "Oberfläche"),
        ("settings.downloadPath", "Download path", "Downloadpfad"),
        ("settings.pathHint", "Path changes apply to newly added threads and boards.", "Pfadänderungen gelten für neu hinzugefügte Threads und Boards."),
        ("settings.browse", "Browse…", "Durchsuchen…"),
        ("settings.recheckSeconds", "Recheck timer (seconds)", "Prüfintervall (Sekunden)"),
        ("settings.recheckFallbackHint", "Used only while adaptive rechecking is off.", "Gilt nur, solange die adaptive Prüfung aus ist."),
        ("thread.nextCheckSeconds", "Next check in {0} s", "Nächste Prüfung in {0} s"),
        ("thread.nextCheckMinutes", "Next check in {0} min", "Nächste Prüfung in {0} Min."),
        ("settings.adaptiveRecheckEnabled", "Adaptive thread checks", "Adaptive Thread-Prüfung"),
        ("settings.adaptiveRecheckHint", "Checks threads sooner after new posts and waits longer during inactivity or after errors.", "Prüft Threads nach neuen Beiträgen früher und wartet bei Inaktivität oder Fehlern länger."),
        ("settings.adaptiveRecheckStart", "Starting thread interval (seconds)", "Startintervall für Threads (Sekunden)"),
        ("settings.adaptiveRecheckMinimum", "Minimum thread interval (seconds)", "Minimales Thread-Intervall (Sekunden)"),
        ("settings.adaptiveRecheckMaximum", "Maximum thread interval (seconds)", "Maximales Thread-Intervall (Sekunden)"),
        ("settings.adaptiveRecheckOrder", "The starting interval must be between the minimum and maximum intervals, inclusive.", "Das Startintervall muss mindestens dem Minimum entsprechen und darf das Maximum nicht überschreiten."),
        ("settings.recheckLabel", "Recheck timer", "Prüfintervall"),
        ("settings.bandwidth", "Bandwidth limit (MiB/s)", "Bandbreitenlimit (MiB/s)"),
        ("settings.parallelDownloads", "Parallel downloads", "Parallele Downloads"),
        ("settings.parallelLabel", "Parallel downloads", "Parallele Downloads"),
        ("settings.parallelHint", "How many media files are transferred at the same time. The smaller of this value and “Open media transfers limit” in “Advanced: storage & performance” applies. Default: {0}. Allowed: {1} to {2}.", "Wie viele Mediendateien gleichzeitig übertragen werden. Es gilt der kleinere Wert aus dieser Einstellung und „Obergrenze gleichzeitig offener Mediendownloads“ unter „Erweitert: Speicher & Leistung“. Standard: {0}. Erlaubt: {1} bis {2}."),
        ("settings.bandwidthHint", "Combined download limit. Default: {0} MiB/s. Range: {1}–{2} MiB/s (0 = unlimited).", "Limit für alle Downloads. Standard: {0} MiB/s. Bereich: {1}–{2} MiB/s (0 = unbegrenzt)."),
        ("settings.bandwidthUnlimited", "0 = unlimited", "0 = unbegrenzt"),
        ("settings.parallelSafetyLimit", "Open media transfers limit", "Obergrenze gleichzeitig offener Mediendownloads"),
        ("settings.parallelDownloadsPerSource", "Parallel downloads per source", "Parallele Downloads je Quelle"),
        ("settings.parallelDownloadsPerSourceHint", "Each source can use up to this many slots within the total limit. The default of {0} leaves the total limit in effect. Allowed: {1} to {2}.", "Jede Quelle kann bis zu dieser Zahl an Plätzen innerhalb der Gesamtgrenze nutzen. Mit dem Standardwert {0} gilt allein die Gesamtgrenze. Erlaubt: {1} bis {2}."),
        ("settings.parallelSafetyHint", "Caps how many media transfers may stay open at once so memory and network buffers stay bounded; watched threads and queued files are not limited. Lower on low-RAM systems; raise above {0} only on fast connections with plenty of RAM ({1}–{2}, default {0}).", "Deckelt die Zahl gleichzeitig offener Mediendateitransfers, damit Arbeitsspeicher und Netzwerkpuffer begrenzt bleiben; beobachtete Threads und wartende Dateien werden nicht begrenzt. Bei knappem RAM senken; nur bei schneller Leitung und viel RAM über {0} erhöhen ({1}–{2}, Standard {0})."),
        ("settings.monitorClipboard", "Scan clipboard for URLs", "Zwischenablage nach URLs durchsuchen"),
        ("settings.monitorClipboardHint", "Off by default. When enabled and saved, scans the clipboard only while the app is running. URLs are added and downloads can start only after you confirm. The app does not force itself to the foreground. How many URLs of one text are checked and how large a text is searched are the two “Clipboard” limits under Settings → Storage and limits (default 32 URLs, 64 KiB).", "Standardmäßig aus. Nach Aktivieren und Speichern wird die Zwischenablage nur bei laufender App geprüft. Erst nach deiner Bestätigung werden URLs hinzugefügt und können Downloads starten. Die App drängt sich nicht in den Vordergrund. Wie viele URLs eines Textes geprüft werden und wie groß ein durchsuchter Text sein darf, legen die beiden „Zwischenablage“-Grenzen unter Einstellungen → Speicher und Grenzen fest (Standard 32 URLs, 64 KiB)."),
        ("clipboard.monitor.found", "URLs found in clipboard: {0}", "URLs in der Zwischenablage gefunden: {0}"),
        ("clipboard.monitor.accept", "Add URLs (Enter)", "URLs hinzufügen (Enter)"),
        ("clipboard.monitor.dismiss", "Dismiss", "Verwerfen"),
        ("clipboard.monitor.cutUrls", "Only the URLs up to the limit of {0} were checked; further URLs in the clipboard were skipped. You can raise “{1}” under Settings → Storage and limits.", "Nur die URLs bis zur Grenze von {0} wurden geprüft; weitere URLs in der Zwischenablage wurden übersprungen. Du kannst „{1}“ unter Einstellungen → Speicher und Grenzen erhöhen."),
        ("clipboard.monitor.cutText", "The clipboard text is larger than {0} KiB and was not searched for URLs. You can raise “{1}” under Settings → Storage and limits.", "Der Text in der Zwischenablage ist größer als {0} KiB und wurde nicht nach URLs durchsucht. Du kannst „{1}“ unter Einstellungen → Speicher und Grenzen erhöhen."),
        ("settings.restoreSession", "Restore session on startup", "Sitzung beim Start wiederherstellen"),
        ("settings.closeToTray", "Close to tray", "Beim Schließen in den Infobereich"),
        ("settings.minimizeToTray", "Minimize to tray", "In den Infobereich minimieren"),
        ("settings.shutdownTimeLimit", "Shutdown time limit (seconds)", "Zeitlimit beim Beenden (Sekunden)"),
        ("settings.shutdownTimeLimitHint", "How long closing the app may take: stopping downloads and watching, saving the last settings, releasing video players. If a step is still running after this time, the app ends itself and names the step in the log; saved data is already complete. Default {0}; allowed {1}–{2}.",
            "Wie lange das Beenden dauern darf: Downloads und Beobachtung anhalten, die letzten Einstellungen speichern, Videoplayer freigeben. Läuft danach noch ein Schritt, beendet sich die App selbst und nennt den Schritt im Protokoll; gespeicherte Daten sind bereits vollständig. Standard {0}; erlaubt {1}–{2}."),
        ("settings.bulkRetryConfirmTargets", "Ask before mass retry (threads/targets)", "Vor Massen-Wiederholung nachfragen (Threads/Ziele)"),
        ("settings.bulkRetryConfirmTargetsHint", "Ask for confirmation when retrying at least this many threads or diagnostic targets at once, showing what will be retried and what stays untouched. Default: {0}. Range: {1}–{2}.",
            "Fragt vor dem erneuten Versuch nach, wenn mindestens so viele Threads oder Diagnoseziele gleichzeitig angestoßen werden, und zeigt Umfang sowie unberührte Dateien. Standard: {0}. Bereich: {1}–{2}."),
        ("settings.save", "Save", "Speichern"),
        ("settings.saved", "Settings saved.", "Einstellungen gespeichert."),
        ("settings.languagePacksTitle", "Language packs", "Sprachpakete"),
        ("settings.saveClose", "Save & Close", "Speichern und schließen"),
        ("settings.cancel", "Cancel", "Abbrechen"),
        ("settings.discardQuestion", "Discard your unsaved changes to the settings?", "Nicht gespeicherte Änderungen an den Einstellungen verwerfen?"),
        ("dialog.keepEditing", "Continue editing", "Weiter bearbeiten"),
        ("dialog.discardChanges", "Discard changes", "Änderungen verwerfen"),
        ("settings.appearance", "Appearance", "Darstellung"),
        ("settings.effects.title", "Effects", "Effekte"),
        ("settings.effects.borderColor", "Window border color", "Fensterrahmenfarbe"),
        ("settings.effects.borderHint", "Accent uses the Windows accent color for the active window. Inactive windows use the standard border.", "Akzent verwendet die Windows-Akzentfarbe für das aktive Fenster. Inaktive Fenster behalten den Standardrahmen."),
        ("settings.effects.borderUnavailable", "Requires Windows 11 (build 22000 or later).", "Erfordert Windows 11 (Build 22000 oder neuer)."),
        ("settings.effects.borderStandard", "Standard", "Standard"),
        ("settings.effects.borderAccent", "Accent", "Akzent"),
        ("settings.effects.borderNone", "None", "Keine"),
        ("settings.effects.suppress", "Disable effects on battery power or Remote Desktop", "Effekte im Akkubetrieb oder per Remotedesktop (RDP) ausschalten"),
        ("settings.effects.suppressHint", "Use the standard window border while on battery power, in energy saver mode, or in a Remote Desktop session.", "Verwendet im Akkubetrieb, im Energiesparmodus und in einer Remotedesktopsitzung den Standardrahmen."),
        ("settings.theme", "Theme", "Farbschema"),
        ("settings.dark", "Dark", "Dunkel"),
        ("settings.light", "Light", "Hell"),
        ("settings.language", "Language", "Sprache"),
        ("settings.viewMode", "Workspace view", "Arbeitsansicht"),
        ("settings.density", "Table density", "Tabellendichte"),
        ("settings.errorTitle", "Settings could not be applied", "Einstellungen konnten nicht übernommen werden"),
        ("settings.supportedSources", "Manage available sources in Plugins.", "Verfügbare Quellen unter Plugins verwalten."),
        ("settings.pickerUnavailable", "Folder selection is unavailable. Enter a download path instead.", "Die Ordnerauswahl ist nicht verfügbar. Den Downloadpfad direkt eingeben."),
        ("settings.pickerLocalOnly", "Choose a folder on the local file system.", "Einen Ordner im lokalen Dateisystem auswählen."),
        ("settings.pickerFailed", "Could not open the folder picker: {0}", "Die Ordnerauswahl konnte nicht geöffnet werden: {0}"),
        ("settings.pickerTitle", "Select download folder", "Downloadordner auswählen"),
        ("settings.invalidNumbers", "Enter valid numbers for the timer, bandwidth and parallel downloads.", "Gültige Zahlen für Prüfintervall, Bandbreite und parallele Downloads eingeben."),
        ("settings.positiveInteger", "{0} must be a positive whole number.", "{0} muss eine positive ganze Zahl sein."),
        ("settings.saveFailed", "Could not save and apply settings: {0}", "Einstellungen konnten nicht gespeichert und übernommen werden: {0}"),
        ("settings.modeHint", "Downloads, Archive, Media and Settings are available in all views.", "Downloads, Archiv, Medien und Einstellungen sind in allen Ansichten verfügbar."),
        ("settings.unavailableLanguage", "{0} (English fallback)", "{0} (Englisch als Ersatz)"),
        ("settings.languagePacks", "Built-in preview languages load when you select them. Additional JSON language packs can be placed in the profile's LanguagePacks folder. Missing translations use English.", "Mitgelieferte Vorschau-Sprachen werden erst bei Auswahl geladen. Zusätzliche JSON-Sprachpakete können im Ordner LanguagePacks des Profils abgelegt werden. Fehlende Übersetzungen erscheinen auf Englisch."),
        ("notification.error", "Error", "Fehler"),
        ("error.detail", "Details: {0}", "Details: {0}"),
        // The cause of a failure in a window text (UserFacingError): never the exception's own, English and path-bearing message.
        ("error.cause.access", "Access to the file was denied.", "Der Zugriff auf die Datei wurde verweigert."),
        ("error.cause.io", "The file could not be read or written.", "Die Datei konnte nicht gelesen oder geschrieben werden."),
        ("error.cause.other", "An unexpected error occurred. Details are in the log file.", "Ein unerwarteter Fehler ist aufgetreten. Details stehen in der Logdatei."),
        ("error.unexpected", "An unexpected error occurred: {0} MeowChan keeps running, but the last action may be incomplete. Details are in the log file.", "Ein unerwarteter Fehler ist aufgetreten: {0} MeowChan läuft weiter, aber die letzte Aktion ist möglicherweise unvollständig. Details stehen in der Logdatei."),
        ("error.unexpected.summary", "{0} MeowChan keeps running, but the last action may be incomplete.", "{0} MeowChan läuft weiter, die letzte Aktion ist aber möglicherweise unvollständig."),
        ("notification.settings", "Settings", "Einstellungen"),
        ("settings.load.recovered", "Your settings could not be read from {0}, so the last good copy ({1}) is in use. The original files were kept.", "Deine Einstellungen konnten nicht aus {0} gelesen werden, daher wird die letzte gute Kopie ({1}) verwendet. Die Originaldateien bleiben erhalten."),
        ("settings.load.defaults", "Your settings could not be read from {0} and no good copy was available, so the default settings are in use. The original files were kept.", "Deine Einstellungen konnten nicht aus {0} gelesen werden und es gab keine gute Kopie, daher gelten die Standardeinstellungen. Die Originaldateien bleiben erhalten."),
        ("settings.load.numericRepairTitle", "Settings corrected", "Einstellungen korrigiert"),
        ("settings.load.numericRepair", "MeowChan corrected these values in settings.json. The original file is saved in your profile folder as {0}.", "MeowChan hat diese Werte in settings.json korrigiert. Die Originaldatei liegt als {0} in deinem Profilordner."),
        ("settings.load.grantsDisabled", "Source media exceptions from the copy were switched off; confirm them again under Plugins.", "Ausnahmen für Quellmedien aus der Kopie wurden abgeschaltet; bestätige sie unter Plugins erneut."),
        ("settings.startup.backup", "MeowChan did not start because your settings file ({0}) could not be read. A good backup copy ({1}) exists. Nothing was changed or deleted.\n\nTo use the backup: close this window, keep a copy of {0} somewhere safe, copy {1} over {0}, and start MeowChan again.\n\nProfile folder: {2}", "MeowChan wurde nicht gestartet, weil deine Einstellungsdatei ({0}) nicht gelesen werden konnte. Es gibt eine gute Sicherungskopie ({1}). Nichts wurde geändert oder gelöscht.\n\nSo nutzt du die Sicherung: Schließe dieses Fenster, bewahre eine Kopie von {0} an einem sicheren Ort auf, kopiere {1} über {0} und starte MeowChan erneut.\n\nProfilordner: {2}"),
        ("settings.startup.unsupported", "MeowChan did not start because your settings ({0} or {1}) were written by a newer version of MeowChan or in a format this version does not know. Nothing was changed or deleted.\n\nStart the newer MeowChan version that wrote them, or restore an older copy of {0}. Do not delete the file: your settings are inside it.\n\nProfile folder: {2}", "MeowChan wurde nicht gestartet, weil deine Einstellungen ({0} oder {1}) von einer neueren MeowChan-Version oder in einem Format geschrieben wurden, das diese Version nicht kennt. Nichts wurde geändert oder gelöscht.\n\nStarte die neuere MeowChan-Version, die sie geschrieben hat, oder stelle eine ältere Kopie von {0} wieder her. Lösche die Datei nicht: Deine Einstellungen stecken darin.\n\nProfilordner: {2}"),
        ("settings.startup.damaged", "MeowChan did not start because your settings file ({0}) could not be read and its backup ({1}) is missing or damaged, so there is no good copy. Nothing was changed or deleted; the damaged files stay where they are.\n\nTo continue, restore {0} from a copy of your own into the profile folder, or move the whole profile folder away to begin with a new profile (your old data stays in the moved folder).\n\nProfile folder: {2}", "MeowChan wurde nicht gestartet, weil deine Einstellungsdatei ({0}) nicht gelesen werden konnte und ihre Sicherung ({1}) fehlt oder beschädigt ist, es gibt also keine gute Kopie. Nichts wurde geändert oder gelöscht; die beschädigten Dateien bleiben, wo sie sind.\n\nUm fortzufahren, stelle {0} aus einer eigenen Kopie im Profilordner wieder her oder verschiebe den ganzen Profilordner, um mit einem neuen Profil zu beginnen (deine alten Daten bleiben im verschobenen Ordner).\n\nProfilordner: {2}"),
        ("settings.startup.missing", "MeowChan did not start because the profile folder already holds data but has no settings file ({0}) and no backup ({1}). It does not start new default settings on top of existing data. Nothing was changed or deleted.\n\nTo continue, restore {0} from a copy of your own into the profile folder, or move the whole profile folder away to begin with a new profile (your old data stays in the moved folder).\n\nProfile folder: {2}", "MeowChan wurde nicht gestartet, weil der Profilordner bereits Daten enthält, aber weder eine Einstellungsdatei ({0}) noch eine Sicherung ({1}). Neue Standardeinstellungen werden nicht über vorhandene Daten gelegt. Nichts wurde geändert oder gelöscht.\n\nUm fortzufahren, stelle {0} aus einer eigenen Kopie im Profilordner wieder her oder verschiebe den ganzen Profilordner, um mit einem neuen Profil zu beginnen (deine alten Daten bleiben im verschobenen Ordner).\n\nProfilordner: {2}"),
        ("store.backupBlocked.newer", "{0} was written by a newer version of MeowChan, so nothing was saved and no file was changed. Use that newer version, or move {0} out of the profile folder yourself and save again.", "{0} wurde von einer neueren MeowChan-Version geschrieben, deshalb wurde nichts gespeichert und keine Datei verändert. Nutze diese neuere Version oder verschiebe {0} selbst aus dem Profilordner und speichere dann erneut."),
        ("store.backupBlocked.unreadable", "{0} could not be read (another program may be using it, or access is denied), so nothing was saved and no file was changed. Release the file or move {0} out of the profile folder, then save again.", "{0} konnte nicht gelesen werden (vielleicht nutzt ein anderes Programm die Datei, oder der Zugriff ist verweigert), deshalb wurde nichts gespeichert und keine Datei verändert. Gib die Datei frei oder verschiebe {0} aus dem Profilordner und speichere dann erneut."),
        ("notification.session", "Session", "Sitzung"),
        ("startup.title", "MeowChan could not start", "MeowChan konnte nicht gestartet werden"),
        ("startup.messageCopied", "Message text copied.", "Meldungstext kopiert."),
        ("startup.video.systemUnavailable", "MeowChan requires VLC 3 (version 3.0.20 or newer), including WebM, VP8/VP9 and audio/video output plugins. Install the VLC runtime and its codec plugins using your distribution's package manager, then restart MeowChan. Alternatively, download the MeowChan package with bundled VLC. MeowChan will now close.", "MeowChan benötigt VLC 3 (ab Version 3.0.20), einschließlich WebM-, VP8/VP9- und Audio-/Videoausgabe-Plugins. Installiere die VLC-Laufzeit und ihre Codec-Plugins mit dem Paketmanager deiner Distribution und starte MeowChan erneut. Alternativ kannst du das MeowChan-Paket mit gebündeltem VLC herunterladen. MeowChan wird jetzt beendet."),
        ("startup.video.systemUnsupported", "The installed VLC runtime is not supported. MeowChan requires VLC 3, version 3.0.20 or newer; VLC 4 is not supported. Install the appropriate VLC runtime and plugins, or use the MeowChan package with bundled VLC. MeowChan will now close.", "Die installierte VLC-Laufzeit wird nicht unterstützt. MeowChan benötigt VLC 3 ab Version 3.0.20; VLC 4 wird nicht unterstützt. Installiere die passende VLC-Laufzeit samt Plugins oder verwende das MeowChan-Paket mit gebündeltem VLC. MeowChan wird jetzt beendet."),
        ("startup.video.bundleDamaged", "The bundled VLC runtime is incomplete or could not be loaded. Download this MeowChan package again and extract the entire archive into a new folder. For AppImage, replace the complete AppImage file. A system VLC installation will not repair this bundle. MeowChan will now close.", "Die mitgelieferte VLC-Laufzeit ist unvollständig oder konnte nicht geladen werden. Lade dieses MeowChan-Paket erneut herunter und entpacke das vollständige Archiv in einen neuen Ordner. Ersetze bei AppImage die gesamte AppImage-Datei. Eine System-VLC-Installation repariert dieses Paket nicht. MeowChan wird jetzt beendet."),
        ("startup.video.packageInvalid", "This MeowChan package is incomplete or does not match this platform. Download the correct package again and extract the entire archive, or replace the complete AppImage file. MeowChan will now close.", "Dieses MeowChan-Paket ist unvollständig oder passt nicht zu dieser Plattform. Lade das richtige Paket erneut herunter und entpacke das gesamte Archiv oder ersetze die vollständige AppImage-Datei. MeowChan wird jetzt beendet."),
        ("restore.title", "Session could not be restored", "Sitzung konnte nicht wiederhergestellt werden"),
        ("restore.failure", "Adding URLs is disabled. Resolve the session error and restart: {0}", "Das Hinzufügen von URLs ist deaktiviert. Den Sitzungsfehler beheben und neu starten: {0}"),
        ("clipboard.empty", "No URLs found in the clipboard.", "Keine URLs in der Zwischenablage gefunden."),
        ("clipboard.readFailed", "The clipboard could not be read.", "Die Zwischenablage konnte nicht gelesen werden."),
        ("clipboard.writeFailed", "The URLs could not be copied.", "Die URLs konnten nicht kopiert werden."),
        ("clipboard.title", "Clipboard", "Zwischenablage"),
        ("location.openFailed", "The selected location could not be opened.", "Der ausgewählte Ort konnte nicht geöffnet werden."),
        ("location.missingTitle", "Directory not found", "Ordner nicht gefunden"),
        ("location.missing", "The download directory does not exist yet.", "Der Downloadordner existiert noch nicht."),
        ("shutdown.failed", "The application could not finish stopping. See the log for details.", "Das Beenden der Anwendung konnte nicht abgeschlossen werden. Details stehen im Protokoll."),
        ("shutdown.deletion.running", "A permanent deletion is still running. Quitting in its middle would leave the threads half deleted: their files gone, their entries still in the archive. MeowChan can quit as soon as it has finished.", "Eine dauerhafte Löschung läuft noch. Mitten darin zu beenden ließe die Threads halb gelöscht zurück: ihre Dateien weg, ihre Einträge noch im Archiv. MeowChan kann beenden, sobald sie fertig ist."),
        ("shutdown.deletion.quitAfter", "Quit when finished", "Nach dem Löschen beenden"),
        ("shutdown.deletion.keepOpen", "Keep MeowChan open", "MeowChan offen lassen"),
        ("preferences.failed", "The display preferences could not be saved: {0}", "Die Anzeigeeinstellungen konnten nicht gespeichert werden: {0}"),
        ("tray.tooltipPaused", "paused", "pausiert"),
        ("tray.tooltipActive", "Active downloads: {0}", "Downloads aktiv: {0}"),
        ("admission.added", "Added", "Hinzugefügt"),
        ("admission.alreadyPresent", "Already watched", "Wird bereits beobachtet"),
        ("admission.invalid", "Invalid URL", "Ungültige URL"),
        ("admission.unsupported", "Unsupported URL", "Nicht unterstützte URL"),
        ("admission.failed", "Could not add URL", "URL konnte nicht hinzugefügt werden"),
        ("admission.showInList", "Show in list", "In Liste zeigen"),
        ("admission.showInListHidden", "This entry is hidden by the current search. Clear the search to show it.", "Dieser Eintrag ist durch die aktuelle Suche ausgeblendet. Suche leeren, um ihn zu zeigen."),
        ("admission.results", "Import results", "Importergebnisse"),
        ("admission.problemsOnly", "Problems only ({0})", "Nur Probleme ({0})"),
        ("admission.putBack", "Put rejected back into the field", "Abgelehnte zurück ins Feld"),
        ("admission.empty", "No URLs found in the input.", "Keine URLs in der Eingabe gefunden."),
        ("admission.sessionBusy", "URLs cannot be added right now because the session is still busy. Try again in a moment.", "URLs können gerade nicht hinzugefügt werden, weil die Sitzung noch beschäftigt ist. In einem Moment erneut versuchen."),
        ("about.title", "About MeowChan", "Über MeowChan"),
        ("about.logoDescription", "MeowChan logo: Simba (orange cat) and Mila (grey cat)", "MeowChan-Logo: Simba (orangefarbene Katze) und Mila (graue Katze)"),
        ("about.description", "MeowChan downloads and archives imageboard media and posts, with sources supplied by plugins.", "MeowChan lädt und archiviert Imageboard-Medien und Posts mit Quellen aus Plugins."),
        ("about.author", "Written by TomKa (grassmann-it), formerly known as themirage.", "Entwickelt von TomKa (grassmann-it), früher bekannt als themirage."),
        ("about.history", "Special thanks to Issung for forking YChan and keeping it alive as GChan.", "Besonderer Dank an Issung für den Fork von YChan und dessen Weiterentwicklung als GChan."),
        ("about.license", "MeowChan is licensed under the Artistic License 2.0. Dependency licenses and attributions are included in THIRD-PARTY-NOTICES.md alongside the application.", "MeowChan steht unter der Artistic License 2.0. Lizenzen und Hinweise zu Abhängigkeiten stehen in THIRD-PARTY-NOTICES.md neben der Anwendung."),
        ("about.project", "Project on GitHub", "Projekt auf GitHub"),
        ("about.authorLink", "TomKa on GitHub", "TomKa auf GitHub"),
        ("about.linkFailed", "Could not open {0}: {1}", "{0} konnte nicht geöffnet werden: {1}"),
        ("about.unknownVersion", "unknown", "unbekannt")
    };

    public static IReadOnlyDictionary<string, string> English { get; } = new ReadOnlyDictionary<string, string>(
        Entries
            .Concat(RulesCatalog.Entries)
            .Concat(ArchiveCatalog.Entries)
            .Concat(ExportCatalog.Entries)
            .Concat(MediaSidecarCatalog.Entries)
            .Concat(CollectionExportCatalog.Entries)
            .Concat(SelectionCatalog.Entries)
            .Concat(BoardAdmissionCatalog.Entries)
            .Concat(WorkCatalog.Entries)
            .Concat(SourcesCatalog.Entries)
            .Concat(PluginCatalog.Entries)
            .Concat(PluginChangeReviewCatalog.Entries)
            .Concat(UpdateCatalog.Entries)
            .Concat(R08dAboutCatalog.Entries)
            .Concat(R08dSettingsCatalog.Entries)
            .Concat(R08dViewerCatalog.Entries)
            .Concat(R08dArchiveCommandsCatalog.Entries)
            .Concat(ReaderLiveCatalog.Entries)
            .Concat(GalleryPlaybackCatalog.Entries)
            .Concat(ReaderGroupsCatalog.Entries)
            .Concat(PostBookmarkCatalog.Entries)
            .Concat(MediaRatingCatalog.Entries)
            .Concat(ArchiveColumnsCatalog.Entries)
            .Concat(WorkspaceHelpCatalog.Entries)
            .Concat(UnifiedArchiveCatalog.Entries)
            .Concat(UnifiedRulesSourcesCatalog.Entries)
            .Concat(CommandLabelCatalog.Entries)
            .Concat(CommandLabelCatalog.ScopeEntries)
            .Concat(CommandLabelCatalog.PresentationEntries)
            .Concat(NativeTransferPreviewCatalog.Entries)
            .Concat(NativeTransferImportCatalog.Entries)
            .Concat(NativeTransferExportCatalog.Entries)
            .Concat(FirstRunLimitCatalog.Entries)
            .Concat(ShortcutIssueCatalog.Entries)
            .Concat(UrlTextExportCatalog.Entries)
            .Concat(ReaderFindCatalog.Entries)
            .Concat(ReaderThreadInfoCatalog.Entries)
            .Concat(FilenameSearchCatalog.Entries)
            .Concat(MediaHashSearchCatalog.Entries)
            .Concat(TagBarCatalog.Entries)
            .Concat(TagMergeCatalog.Entries)
            .Concat(FilterSurfaceCatalog.Entries)
            .Concat(MediaLibraryCatalog.Entries)
            .Concat(InlineTextCatalog.Entries)
            .Concat(BooruUiCatalog.Entries)
            .Concat(BooruStatusCatalog.Entries)
            .Concat(BooruAccountsCatalog.Entries)
            .Concat(BooruCodeCatalog.Entries)
            .Concat(BooruMediaCatalog.Entries)
            .Concat(MediaMenuCatalog.Entries)
            .Concat(DropCatalog.Entries)
            .Concat(TagSuggestionCatalog.Entries)
            .Concat(SearchBoxCatalog.Entries)
            .Concat(ReaderCardsCatalog.Entries)
            .Concat(CountCatalog.Entries)
            .Concat(TagDialogCatalog.Entries)
            .Concat(ManualImportCatalog.Entries)
            .Concat(ManagedMediaCatalog.Entries)
            .Concat(GalleryActionsCatalog.Entries)
            .Concat(StorageLimitsCatalog.Entries)
            .Concat(IoStatsCatalog.Entries)
            .Concat(ReaderQuoteMarksCatalog.Entries)
            .Concat(ReaderViewCatalog.Entries)
            .Concat(ReaderConversationCatalog.Entries)
            .Concat(ReaderDateCatalog.Entries)
            .Concat(ReaderSettingsCatalog.Entries)
            .Concat(PostFilterCatalog.Entries)
            .Concat(UnifiedSearchCatalog.Entries)
            .Concat(WorkViewCatalog.Entries)
            .Concat(QuickTagCatalog.Entries)
            .Concat(QuickTagSettingsCatalog.Entries)
            .Concat(GalleryTagPanelCatalog.Entries)
            .Concat(SettingsResetCatalog.Entries)
            .Concat(StatusCatalog.Entries)
            .Concat(WorkViewOverviewCatalog.Entries)
            .Concat(WorkViewSwitchCatalog.Entries)
            .Concat(SettingsLimitsCatalog.Entries)
            .Concat(SettingsTransferUiCatalog.Entries)
            .Concat(CoreLimitUsageCatalog.Entries)
            .Concat(HelpPopoverCatalog.Entries)
            .Concat(QuickSettingsCatalog.Entries)
            .Concat(TaglineTexts.Entries)
            .Concat(GalleryMarkCatalog.Entries)
            .Concat(GalleryFilmstripCatalog.Entries)
            .Concat(GalleryWheelCatalog.Entries)
            .Concat(TagQueueCatalog.Entries)
            .Concat(ProfileCatalog.Entries)
            .Concat(ProfileUpgradeCatalog.Entries)
            .Concat(GalleryDecisionCatalog.Entries)
            .Concat(FolderSourceTexts.Entries)
            .Concat(ContextMenuTexts.Entries)
            .Concat(TaggingModeCatalog.Entries)
            .Concat(BooruCrossLinksCatalog.Entries)
            .Concat(BooruPageCatalog.Entries)
            .Concat(TaggingPageCatalog.Entries)
            .Concat(TaggingCardsCatalog.Entries)
            .Concat(TaggingSettingsCatalog.Entries)
            .Concat(GalleryLayoutCatalog.Entries)
            .Concat(ThemeColorsCatalog.Entries)
            .Concat(FooterSettingsCatalog.Entries)
            .Concat(MediaBadgeCatalog.Entries)
            .Concat(ShellReachabilityCatalog.Entries)
            .Concat(MediaPanelCatalog.Entries)
            .Concat(ViewFlyoutCatalog.Entries)
            .Concat(ArchiveRelevanceCatalog.Entries)
            .Concat(BooruSearchTabsCatalog.Entries)
            .Concat(BooruGalleryCatalog.Entries)
            .Concat(LocalTaggerCatalog.Entries)
            .Concat(BooruListCatalog.Entries)
            .Concat(BooruTileCatalog.Entries)
            .Concat(TargetGateLimitsCatalog.Entries)
            .Concat(ToolbarCustomizeCatalog.Entries)
            .Concat(YtDlpCatalog.Entries)
            .Concat(DownloadsWatcherCatalog.Entries)
            .Concat(DownloadsStatusFilterCatalog.Entries)
            .Concat(BooruWatcherCheckReportCatalog.Entries)
            .Concat(BooruPreviewPrivacyCatalog.Entries)
            .Concat(BooruPaginationCatalog.Entries)
            .Concat(BooruTagPinCatalog.Entries)
            .Concat(BooruTagBlacklistCatalog.Entries)
            .Concat(DownloadsArchiveOnceCatalog.Entries)
            .Concat(DownloadsLinkCollectionCatalog.Entries)
            .Concat(DownloadStorageCatalog.Entries)
            .Concat(LegacyTrashCatalog.Entries)
            .Concat(MediaTrashCatalog.Entries)
            .Concat(BackgroundPolicyCatalog.Entries)
            .Concat(PerformanceCatalog.Entries)
            .Concat(PhotoHashCatalog.Entries)
            .Concat(ArchiveLimitsCatalog.Entries)
            .Concat(TagManagerBatchCatalog.Entries)
            .Concat(MediaLabelBatchCatalog.Entries)
            .Concat(MediaSelectionCatalog.Entries)
            .Concat(DownloadsStartInTrayCatalog.Entries)
            .Concat(DownloadsDropLinkFilesCatalog.Entries)
            .Concat(BottomDockCatalog.Entries)
            .Concat(MediaAlbumsRetryCatalog.Entries)
            .Concat(MediaComparisonCatalog.Entries)
            .Concat(MarketplaceTextCatalog.Entries)
            .Concat(SourcesPluginsCatalog.Entries)
            .Concat(SourceOnboardingCatalog.Entries)
            .Concat(DownloadsFeedbackCatalog.Entries)
            .Concat(DownloadsTrayImportCatalog.Entries)
            .Concat(HttpDeadlineCatalog.Entries)
            .Concat(SystemNotificationCatalog.Entries)
            .Concat(ToastCatalog.Entries)
            .Concat(PrivateTagKindCatalog.Entries)
            .Concat(ViewerBackdropCatalog.Entries)
            .Concat(DiagnosticsLogCatalog.Entries)
            .Concat(CrashLoggingCatalog.Entries)
            .Concat(IntakeLimitsCatalog.Entries)
            .Concat(FeedbackLimitsCatalog.Entries)
            .Concat(DialogPageLimitsCatalog.Entries)
            .Concat(VideoStepLimitsCatalog.Entries)
            .Concat(AccentEffectsCatalog.Entries)
            .Concat(EffectsMotionCatalog.Entries)
            .Concat(LinuxEffectsCatalog.Entries)
            .Concat(DesignEffectsCatalog.Entries)
            .Concat(MascotCatalog.Entries)
            .Concat(SettingsTopicsCatalog.Entries)
            .Concat(PageHeaderCatalog.Entries)
            .Concat(EmptyStateCatalog.Entries)
            .Concat(PlatformMannersCatalog.Entries)
            .Concat(StartupSplashCatalog.Entries)
            .Concat(StartupShellCatalog.Entries)
            .Concat(WarmstartCatalog.Entries)
            .Concat(DownloadsEarlyCatalog.Entries)
            .Concat(RulesPluginsEarlyCatalog.Entries)
            .Concat(SettingsStatusEarlyCatalog.Entries)
            .Concat(SplitMemoryCatalog.Entries)
            .ToDictionary(entry => entry.Key, entry => entry.English, StringComparer.Ordinal));
    public static IReadOnlyDictionary<string, string> German { get; } = new ReadOnlyDictionary<string, string>(
        Entries
            .Concat(RulesCatalog.Entries)
            .Concat(ArchiveCatalog.Entries)
            .Concat(ExportCatalog.Entries)
            .Concat(MediaSidecarCatalog.Entries)
            .Concat(CollectionExportCatalog.Entries)
            .Concat(SelectionCatalog.Entries)
            .Concat(BoardAdmissionCatalog.Entries)
            .Concat(WorkCatalog.Entries)
            .Concat(SourcesCatalog.Entries)
            .Concat(PluginCatalog.Entries)
            .Concat(PluginChangeReviewCatalog.Entries)
            .Concat(UpdateCatalog.Entries)
            .Concat(R08dAboutCatalog.Entries)
            .Concat(R08dSettingsCatalog.Entries)
            .Concat(R08dViewerCatalog.Entries)
            .Concat(R08dArchiveCommandsCatalog.Entries)
            .Concat(ReaderLiveCatalog.Entries)
            .Concat(GalleryPlaybackCatalog.Entries)
            .Concat(ReaderGroupsCatalog.Entries)
            .Concat(PostBookmarkCatalog.Entries)
            .Concat(MediaRatingCatalog.Entries)
            .Concat(ArchiveColumnsCatalog.Entries)
            .Concat(WorkspaceHelpCatalog.Entries)
            .Concat(UnifiedArchiveCatalog.Entries)
            .Concat(UnifiedRulesSourcesCatalog.Entries)
            .Concat(CommandLabelCatalog.Entries)
            .Concat(CommandLabelCatalog.ScopeEntries)
            .Concat(CommandLabelCatalog.PresentationEntries)
            .Concat(NativeTransferPreviewCatalog.Entries)
            .Concat(NativeTransferImportCatalog.Entries)
            .Concat(NativeTransferExportCatalog.Entries)
            .Concat(FirstRunLimitCatalog.Entries)
            .Concat(ShortcutIssueCatalog.Entries)
            .Concat(UrlTextExportCatalog.Entries)
            .Concat(ReaderFindCatalog.Entries)
            .Concat(ReaderThreadInfoCatalog.Entries)
            .Concat(FilenameSearchCatalog.Entries)
            .Concat(MediaHashSearchCatalog.Entries)
            .Concat(TagBarCatalog.Entries)
            .Concat(TagMergeCatalog.Entries)
            .Concat(FilterSurfaceCatalog.Entries)
            .Concat(MediaLibraryCatalog.Entries)
            .Concat(InlineTextCatalog.Entries)
            .Concat(BooruUiCatalog.Entries)
            .Concat(BooruStatusCatalog.Entries)
            .Concat(BooruAccountsCatalog.Entries)
            .Concat(BooruCodeCatalog.Entries)
            .Concat(BooruMediaCatalog.Entries)
            .Concat(MediaMenuCatalog.Entries)
            .Concat(DropCatalog.Entries)
            .Concat(TagSuggestionCatalog.Entries)
            .Concat(SearchBoxCatalog.Entries)
            .Concat(ReaderCardsCatalog.Entries)
            .Concat(CountCatalog.Entries)
            .Concat(TagDialogCatalog.Entries)
            .Concat(ManualImportCatalog.Entries)
            .Concat(ManagedMediaCatalog.Entries)
            .Concat(GalleryActionsCatalog.Entries)
            .Concat(StorageLimitsCatalog.Entries)
            .Concat(IoStatsCatalog.Entries)
            .Concat(ReaderQuoteMarksCatalog.Entries)
            .Concat(ReaderViewCatalog.Entries)
            .Concat(ReaderConversationCatalog.Entries)
            .Concat(ReaderDateCatalog.Entries)
            .Concat(ReaderSettingsCatalog.Entries)
            .Concat(PostFilterCatalog.Entries)
            .Concat(UnifiedSearchCatalog.Entries)
            .Concat(WorkViewCatalog.Entries)
            .Concat(QuickTagCatalog.Entries)
            .Concat(QuickTagSettingsCatalog.Entries)
            .Concat(GalleryTagPanelCatalog.Entries)
            .Concat(SettingsResetCatalog.Entries)
            .Concat(StatusCatalog.Entries)
            .Concat(WorkViewOverviewCatalog.Entries)
            .Concat(WorkViewSwitchCatalog.Entries)
            .Concat(SettingsLimitsCatalog.Entries)
            .Concat(SettingsTransferUiCatalog.Entries)
            .Concat(CoreLimitUsageCatalog.Entries)
            .Concat(HelpPopoverCatalog.Entries)
            .Concat(QuickSettingsCatalog.Entries)
            .Concat(TaglineTexts.Entries)
            .Concat(GalleryMarkCatalog.Entries)
            .Concat(GalleryFilmstripCatalog.Entries)
            .Concat(GalleryWheelCatalog.Entries)
            .Concat(TagQueueCatalog.Entries)
            .Concat(ProfileCatalog.Entries)
            .Concat(ProfileUpgradeCatalog.Entries)
            .Concat(GalleryDecisionCatalog.Entries)
            .Concat(FolderSourceTexts.Entries)
            .Concat(ContextMenuTexts.Entries)
            .Concat(TaggingModeCatalog.Entries)
            .Concat(BooruCrossLinksCatalog.Entries)
            .Concat(BooruPageCatalog.Entries)
            .Concat(TaggingPageCatalog.Entries)
            .Concat(TaggingCardsCatalog.Entries)
            .Concat(TaggingSettingsCatalog.Entries)
            .Concat(GalleryLayoutCatalog.Entries)
            .Concat(ThemeColorsCatalog.Entries)
            .Concat(FooterSettingsCatalog.Entries)
            .Concat(MediaBadgeCatalog.Entries)
            .Concat(ShellReachabilityCatalog.Entries)
            .Concat(MediaPanelCatalog.Entries)
            .Concat(ViewFlyoutCatalog.Entries)
            .Concat(ArchiveRelevanceCatalog.Entries)
            .Concat(BooruSearchTabsCatalog.Entries)
            .Concat(BooruGalleryCatalog.Entries)
            .Concat(LocalTaggerCatalog.Entries)
            .Concat(BooruListCatalog.Entries)
            .Concat(BooruTileCatalog.Entries)
            .Concat(TargetGateLimitsCatalog.Entries)
            .Concat(ToolbarCustomizeCatalog.Entries)
            .Concat(YtDlpCatalog.Entries)
            .Concat(DownloadsWatcherCatalog.Entries)
            .Concat(DownloadsStatusFilterCatalog.Entries)
            .Concat(BooruWatcherCheckReportCatalog.Entries)
            .Concat(BooruPreviewPrivacyCatalog.Entries)
            .Concat(BooruPaginationCatalog.Entries)
            .Concat(BooruTagPinCatalog.Entries)
            .Concat(BooruTagBlacklistCatalog.Entries)
            .Concat(DownloadsArchiveOnceCatalog.Entries)
            .Concat(DownloadsLinkCollectionCatalog.Entries)
            .Concat(DownloadStorageCatalog.Entries)
            .Concat(LegacyTrashCatalog.Entries)
            .Concat(MediaTrashCatalog.Entries)
            .Concat(BackgroundPolicyCatalog.Entries)
            .Concat(PerformanceCatalog.Entries)
            .Concat(PhotoHashCatalog.Entries)
            .Concat(ArchiveLimitsCatalog.Entries)
            .Concat(TagManagerBatchCatalog.Entries)
            .Concat(MediaLabelBatchCatalog.Entries)
            .Concat(MediaSelectionCatalog.Entries)
            .Concat(DownloadsStartInTrayCatalog.Entries)
            .Concat(DownloadsDropLinkFilesCatalog.Entries)
            .Concat(BottomDockCatalog.Entries)
            .Concat(MediaAlbumsRetryCatalog.Entries)
            .Concat(MediaComparisonCatalog.Entries)
            .Concat(MarketplaceTextCatalog.Entries)
            .Concat(SourcesPluginsCatalog.Entries)
            .Concat(SourceOnboardingCatalog.Entries)
            .Concat(DownloadsFeedbackCatalog.Entries)
            .Concat(DownloadsTrayImportCatalog.Entries)
            .Concat(HttpDeadlineCatalog.Entries)
            .Concat(SystemNotificationCatalog.Entries)
            .Concat(ToastCatalog.Entries)
            .Concat(PrivateTagKindCatalog.Entries)
            .Concat(ViewerBackdropCatalog.Entries)
            .Concat(DiagnosticsLogCatalog.Entries)
            .Concat(CrashLoggingCatalog.Entries)
            .Concat(IntakeLimitsCatalog.Entries)
            .Concat(FeedbackLimitsCatalog.Entries)
            .Concat(DialogPageLimitsCatalog.Entries)
            .Concat(VideoStepLimitsCatalog.Entries)
            .Concat(AccentEffectsCatalog.Entries)
            .Concat(EffectsMotionCatalog.Entries)
            .Concat(LinuxEffectsCatalog.Entries)
            .Concat(DesignEffectsCatalog.Entries)
            .Concat(MascotCatalog.Entries)
            .Concat(SettingsTopicsCatalog.Entries)
            .Concat(PageHeaderCatalog.Entries)
            .Concat(EmptyStateCatalog.Entries)
            .Concat(PlatformMannersCatalog.Entries)
            .Concat(StartupSplashCatalog.Entries)
            .Concat(StartupShellCatalog.Entries)
            .Concat(WarmstartCatalog.Entries)
            .Concat(DownloadsEarlyCatalog.Entries)
            .Concat(RulesPluginsEarlyCatalog.Entries)
            .Concat(SettingsStatusEarlyCatalog.Entries)
            .Concat(SplitMemoryCatalog.Entries)
            .ToDictionary(entry => entry.Key, entry => entry.German, StringComparer.Ordinal));
}
