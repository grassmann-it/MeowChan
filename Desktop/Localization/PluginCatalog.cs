using System;
using System.Collections.Generic;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Localization;

internal static class PluginCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("plugins.list.search", "Search plugins and sources", "Plugins und Quellen suchen"),
        ("plugins.list.searchSources", "Search sources", "Quellen durchsuchen"),
        ("plugins.list.type", "Type", "Typ"),
        ("plugins.list.type.All", "Any type", "Alle Typen"),
        ("plugins.list.status", "Status", "Status"),
        ("plugins.list.filter", "Filter", "Filter"),
        ("plugins.list.filter.All", "Any status", "Jeder Status"),
        ("plugins.list.filter.Active", "Active", "Aktiv"),
        ("plugins.list.filter.Inactive", "Inactive", "Inaktiv"),
        ("plugins.list.filter.Problems", "Problems", "Fehler"),
        ("plugins.list.filter.Account", "Account required", "Konto nötig"),
        ("plugins.list.reset", "Reset", "Zurücksetzen"),
        ("plugins.list.selection", "Select items", "Einträge auswählen"),
        ("plugins.list.done", "Done", "Fertig"),
        ("plugins.list.selectMatches", "Select matches", "Treffer auswählen"),
        ("plugins.list.enable", "Enable {0}", "{0} aktivieren"),
        ("plugins.list.disable", "Disable {0}", "{0} deaktivieren"),
        ("plugins.list.results", "Matches: {0} of {1}", "Treffer: {0} von {1}"),
        ("plugins.list.group.Chans", "Imageboards", "Imageboards"),
        ("plugins.list.group.Boorus", "Boorus", "Boorus"),
        ("plugins.list.group.Taggers", "Taggers", "Tagger"),
        ("plugins.list.group.Other", "Other", "Sonstige"),
        ("plugins.list.groupCount", "{0} ({1})", "{0} ({1})"),
        ("plugins.list.expanded", "{0}, expanded", "{0}, ausgeklappt"),
        ("plugins.list.collapsed", "{0}, collapsed", "{0}, eingeklappt"),
        ("plugins.list.mark", "Select {0}", "{0} auswählen"),
        ("plugins.list.review", "Review", "Prüfen"),
        ("plugins.list.restart", "Restart", "Neustart"),
        ("plugins.list.accountActivate", "Activate this source to manage its account.", "Aktiviere diese Quelle, um ihr Konto zu verwalten."),
        ("plugins.list.accountManage", "Manage account", "Konto verwalten"),
        ("plugins.list.accountFor", "Manage account for {0}", "Konto für {0} verwalten"),
        ("plugins.list.family", "Also enables the plugin {0} and its enabled sites.", "Aktiviert auch das Plugin {0} und seine eingeschalteten Websites."),
        ("plugins.list.ambiguous", "Source conflict", "Quellenkonflikt"),
        ("plugins.list.scope", "Affected plugins: {0} · Sites: {1}", "Betroffene Plugins: {0} · Websites: {1}"),
        ("plugins.list.blocked", "Skipped targets: {0}", "Übersprungene Ziele: {0}"),
        ("plugins.list.conflict", "The plugin profile changed. The operation stopped. Review the current selection before retrying.", "Das Pluginprofil hat sich geändert. Die Aktion wurde gestoppt. Prüfe vor einem neuen Versuch die aktuelle Auswahl."),
        ("plugins.list.result", "Saved: {0} · Skipped: {1} · Failed: {2} · Unattempted: {3}", "Gespeichert: {0} · Übersprungen: {1} · Fehlgeschlagen: {2} · Nicht versucht: {3}"),
        ("plugins.list.settings", "Settings", "Einstellungen"),
        ("plugins.repair.review", "Review bundled repairs", "Gebündelte Reparaturen prüfen"),
        ("plugins.repair.action", "Repair…", "Reparieren…"),
        ("plugins.repair.startup", "{0} needs a bundled build review.", "Für {0} muss der mitgelieferte Build geprüft werden."),
        ("plugins.repair.summary", "Plugins awaiting review: {0}", "Plugins zur Prüfung: {0}"),
        ("plugins.repair.steps", "1. Review → 2. Confirm → 3. Restart MeowChan", "1. Prüfen → 2. Bestätigen → 3. MeowChan neu starten"),
        ("plugins.repair.help", "How the review works", "Wie die Prüfung funktioniert"),
        ("plugins.repair.select", "Select for confirmation", "Zur Bestätigung auswählen"),
        ("plugins.repair.selectNamed", "Select {0} for confirmation", "{0} zur Bestätigung auswählen"),
        ("plugins.repair.saved", "Saved · Restart MeowChan to activate the plugins.", "Gespeichert · Starte MeowChan neu, um die Plugins zu aktivieren."),
        ("plugins.repair.ackRights", "I authorize the listed rights for this exact new build.", "Ich erteile die aufgeführten Rechte für genau diesen neuen Build."),
        ("plugins.repair.status.missing", "Missing candidate", "Kandidat fehlt"),
        ("plugins.repair.status.reselection", "New selection", "Neuauswahl"),
        ("plugins.repair.title", "Review bundled candidate repairs", "Reparatur gebündelter Kandidaten prüfen"),
        ("plugins.repair.policy", "Nothing changes until you confirm a row. Confirmation saves an exact build for next app start; it does not activate code now. Original selection, settings, owners, pins, grants and rollback artifacts are retained. Missing provenance blocks repair. Inherited permissions require a separate explicit review where offered; otherwise repair remains blocked.", "Ohne Bestätigung einer Zeile wird nichts geändert. Die Bestätigung merkt einen exakten Build für den nächsten Appstart vor; jetzt wird kein Code aktiviert. Ursprüngliche Auswahl, Einstellungen, Eigentümer, Pins, Freigaben und Rückfallartefakte bleiben erhalten. Fehlende Herkunft blockiert die Reparatur. Geerbte Rechte erfordern eine gesonderte ausdrückliche Prüfung, sofern angeboten; andernfalls bleibt die Reparatur blockiert."),
        ("plugins.repair.empty", "No unconfirmed bundled repairs to review.", "Keine unbestätigten Reparaturen gebündelter Kandidaten vorhanden."),
        ("plugins.repair.finishDraft", "Save or discard plugin setting drafts before reviewing repairs.", "Plugin-Einstellungsentwürfe vor der Reparaturprüfung speichern oder verwerfen."),
        ("plugins.repair.unknown", "Not proven", "Nicht belegt"),
        ("plugins.repair.intro", "These bundled plugins wait for your OK before MeowChan switches to them. This happens mainly when MeowChan finds them in a different folder than the one you approved (for example after moving or reinstalling the app, or when another copy of it starts), or when an update would be allowed to do more than before. An update in the same folder that does not ask for more keeps your approval automatically.", "Diese mitgelieferten Plugins warten auf deine Bestätigung, bevor MeowChan zu ihnen wechselt. Das passiert vor allem, wenn MeowChan sie in einem anderen Ordner findet als dem, den du freigegeben hast (etwa nach dem Verschieben oder Neuinstallieren der App oder wenn eine weitere Kopie startet), oder wenn ein Update mehr dürfte als vorher. Ein Update im selben Ordner, das nicht mehr verlangt, behält deine Freigabe automatisch."),
        ("plugins.repair.status.relocated", "Relocated", "Verschoben"),
        ("plugins.repair.status.updatedElsewhere", "Updated and moved", "Aktualisiert und verschoben"),
        ("plugins.repair.status.updated", "Updated", "Aktualisiert"),
        ("plugins.repair.status.rights", "Needs rights", "Benötigt Rechte"),
        ("plugins.repair.status.changes", "Changes", "Änderungen"),
        ("plugins.repair.status.blocked", "Blocked", "Blockiert"),
        ("plugins.repair.status.confirmed", "Confirmed. MeowChan uses it from its next start; nothing was switched now.", "Bestätigt. MeowChan verwendet es ab dem nächsten Start; jetzt wurde nichts umgeschaltet."),
        ("plugins.repair.restartNote", "MeowChan switches plugins only while it starts. To use what you confirmed now, quit MeowChan completely (also from the tray icon if it keeps running there) and start it again. Until then these plugins stay as they are.", "MeowChan wechselt Plugins nur beim Start. Um das Bestätigte jetzt zu verwenden, beende MeowChan vollständig (auch über das Symbol im Infobereich, falls es dort weiterläuft) und starte es neu. Bis dahin bleiben diese Plugins, wie sie sind."),
        ("plugins.repair.pluginId", "Plugin ID: {0}", "Plugin-ID: {0}"),
        ("plugins.repair.reviewOpen", "The review of bundled repairs is open. Finish or close it to continue here.", "Die Prüfung gebündelter Reparaturen ist geöffnet. Beende oder schließe sie, um hier weiterzuarbeiten."),
        ("plugins.repair.identities", "Selected candidate: {0}\nTarget candidate: {1}\nDelivered slot: {2}", "Ausgewählter Kandidat: {0}\nZielkandidat: {1}\nAuslieferungs-Slot: {2}"),
        ("plugins.repair.paths", "Old path: {0}\nNew path: {1}", "Alter Pfad: {0}\nNeuer Pfad: {1}"),
        ("plugins.repair.executions", "Old execution revision: {0}\nNew execution revision: {1}", "Alte Ausführungsrevision: {0}\nNeue Ausführungsrevision: {1}"),
        ("plugins.repair.changed", "The executable/build identity changes. Confirm only if you approve this exact replacement.", "Die ausführbare Buildidentität ändert sich. Nur bestätigen, wenn du genau diesem Ersatz zustimmst."),
        ("plugins.repair.sameBuild", "The execution revision is unchanged; the delivered candidate location changes.", "Die Ausführungsrevision bleibt gleich; der Ort des ausgelieferten Kandidaten ändert sich."),
        ("plugins.repair.confirm", "Confirm this repair for next start", "Diese Reparatur für nächsten Start bestätigen"),
        ("plugins.repair.confirmNamed", "Confirm repair for {0} at next start", "Reparatur für {0} zum nächsten Start bestätigen"),
        ("plugins.repair.cancel", "Close", "Schließen"),
        ("plugins.repair.reauthorize.ready", "Review the rights this new build would keep.", "Prüfe, welche Rechte dieser neue Build behalten würde."),
        ("plugins.repair.reauthorize.policy", "This is a separate permission decision, not an automatic transfer. It saves this exact build and these rights for the next app start; no code is activated now. Unchecking or closing without confirmation changes nothing.", "Dies ist eine gesonderte Rechteentscheidung, keine automatische Übertragung. Sie merkt genau diesen Build und diese Rechte für den nächsten Appstart vor; jetzt wird kein Code aktiviert. Abwählen oder Schließen ohne Bestätigung ändert nichts."),
        ("plugins.repair.reauthorize.rights", "Listed rights for new execution revision: {0}", "Aufgeführte Rechte für neue Ausführungsrevision: {0}"),
        ("plugins.repair.reauthorize.source", "Source ID: {0} — allow provider-reported size/MD5 mismatches for this source. This is not general download permission.", "Quellen-ID: {0} — Abweichungen von der vom Anbieter gemeldeten Größe/MD5 für diese Quelle erlauben. Dies ist keine allgemeine Downloadfreigabe."),
        ("plugins.repair.reauthorize.filter", "Filter key: {0}\nSource ID: {1}\nBoard ID: {2}\nRule ID: {3}\nAccess: {4}", "Filterschlüssel: {0}\nQuellen-ID: {1}\nBoard-ID: {2}\nRegel-ID: {3}\nZugriff: {4}"),
        ("plugins.repair.reauthorize.unavailable", "The exact permission preview is unavailable or invalid. No rights can be confirmed; close and review again.", "Die genaue Rechtevorschau fehlt oder ist ungültig. Es können keine Rechte bestätigt werden; schließen und erneut prüfen."),
        ("plugins.repair.reauthorize.acknowledge", "I explicitly authorize all rights listed above for plugin {0}, only for this exact NEW execution revision: {1}.", "Ich erteile ausdrücklich alle oben aufgeführten Rechte für Plugin {0}, nur für genau diese NEUE Ausführungsrevision: {1}."),
        ("plugins.repair.reauthorize.confirm", "Confirm repair and listed rights for next start", "Reparatur und aufgeführte Rechte für nächsten Start bestätigen"),
        ("plugins.repair.reauthorize.confirmNamed", "Confirm repair and listed rights for {0} at next start", "Reparatur und aufgeführte Rechte für {0} zum nächsten Start bestätigen"),
        ("plugins.approval.submit", "Confirm selections ({0})", "Auswahl bestätigen ({0})"),
        ("plugins.approval.submitOne", "Confirm 1 selection", "1 Auswahl bestätigen"),
        ("plugins.approval.reload", "Reload review", "Prüfung neu laden"),
        ("plugins.approval.policy", "The wizard saves your selections one at a time. It stops at the first problem and keeps earlier saves. Closing stops further writes once the current save finishes.", "Der Assistent speichert die ausgewählten Einträge nacheinander. Beim ersten Problem hält er an. Bereits gespeicherte Bestätigungen bleiben erhalten. Beim Schließen wird der laufende Speichervorgang noch abgeschlossen."),
        ("plugins.approval.saving", "Saving the frozen selection. No other changes can be submitted yet.", "Die eingefrorene Auswahl wird gespeichert. Weitere Änderungen sind noch nicht möglich."),
        ("plugins.approval.stopping", "Stopping after the current operation. It may still save; already saved approvals remain.", "Stopp nach dem laufenden Vorgang. Er kann noch speichern; bereits gespeicherte Freigaben bleiben bestehen."),
        ("plugins.approval.stopped", "Further actions were not executed. Review again before saving.", "Weitere Aktionen wurden nicht ausgeführt. Vor dem Speichern erneut prüfen."),
        ("plugins.approval.reviewAgain", "Review refreshed. All remaining acknowledgements were cleared; check each desired action again. Saved approvals remain for next app start only.", "Prüfung aktualisiert. Alle übrigen Haken wurden gelöscht; jede gewünschte Aktion erneut bestätigen. Gespeicherte Freigaben gelten nur für den nächsten Appstart."),
        ("plugins.approval.needsReview", "The review changed or is inconsistent. Remaining actions were not saved. Reload and explicitly review again.", "Der Prüfstand wurde geändert oder ist uneinheitlich. Übrige Aktionen wurden nicht gespeichert. Neu laden und erneut ausdrücklich prüfen."),
        ("plugins.approval.failed", "An action failed. No further actions were attempted; earlier saved approvals remain. Reload and review again.", "Eine Aktion ist fehlgeschlagen. Weitere Aktionen wurden nicht versucht; frühere gespeicherte Freigaben bleiben. Neu laden und erneut prüfen."),
        ("plugins.approval.checkStore", "The last write has an uncertain outcome. No further actions were attempted. Check saved state; this dialog will not repeat that action.", "Das Ergebnis des letzten Schreibvorgangs ist unklar. Weitere Aktionen wurden nicht versucht. Speicherstand prüfen; dieser Dialog wiederholt die Aktion nicht."),
        ("plugins.approval.refreshFailed", "The review could not be refreshed. Saved receipts remain valid; no further action is enabled until a successful reload.", "Die Prüfung konnte nicht aktualisiert werden. Speicherbelege bleiben gültig; weitere Aktionen sind erst nach erfolgreichem Neuladen möglich."),
        ("plugins.approval.receipt", "{0} · execution {1}: {2}", "{0} · Ausführung {1}: {2}"),
        ("plugins.approval.state.Saved", "Saved for next app start — not activated now", "Für nächsten Appstart gespeichert — jetzt nicht aktiviert"),
        ("plugins.approval.state.NotExecuted", "Not executed", "Nicht ausgeführt"),
        ("plugins.approval.state.NeedsReview", "Review again — not saved", "Erneut prüfen — nicht gespeichert"),
        ("plugins.approval.state.Failed", "Failed — no success confirmed", "Fehlgeschlagen — kein Erfolg bestätigt"),
        ("plugins.approval.state.CheckStore", "Check saved state — outcome uncertain", "Speicherstand prüfen — Ergebnis unklar"),
        ("plugins.repair.blocked.pending-choice", "Blocked: another explicit build choice is pending. Resolve it before repairing this candidate.", "Blockiert: Eine andere ausdrückliche Buildauswahl ist vorgemerkt. Diese vor der Kandidatenreparatur klären."),
        ("plugins.repair.blocked.pinned", "Blocked: the retained rollback is pinned. This repair never clears pins.", "Blockiert: Die Rückfallfassung ist angeheftet. Diese Reparatur hebt keine Pins auf."),
        ("plugins.repair.blocked.unproven-history", "Blocked: no recorded shipped provenance proves the old build. Matching names or plugin IDs are not evidence.", "Blockiert: Keine aufgezeichnete Auslieferungsherkunft belegt den alten Build. Gleiche Namen oder Plugin-IDs sind kein Nachweis."),
        ("plugins.repair.blocked.ambiguous", "Blocked: competing candidates or delivered slots are ambiguous.", "Blockiert: Konkurrierende Kandidaten oder Auslieferungs-Slots sind mehrdeutig."),
        ("plugins.repair.blocked.no-proven-target", "Blocked: no available target has matching proven delivered provenance.", "Blockiert: Kein verfügbarer Zielkandidat hat eine passende belegte Auslieferungsherkunft."),
        ("plugins.repair.blocked.description-changed", "Blocked: plugin capabilities or settings schema changed; separate review is required.", "Blockiert: Pluginfähigkeiten oder Einstellungsschema geändert; gesonderte Prüfung erforderlich."),
        ("plugins.repair.blocked.inherited-grants", "Blocked: this changed executable would inherit existing permissions. Grant transfer is not authorized.", "Blockiert: Dieser geänderte ausführbare Build würde vorhandene Rechte erben. Rechteübertragung ist nicht freigegeben."),
        ("plugins.repair.blocked.source-owner-conflict", "Blocked: source ownership conflicts with another candidate.", "Blockiert: Quelleneigentümerschaft kollidiert mit einem anderen Kandidaten."),
        ("plugins.repair.blocked.configuration-incompatible", "Blocked: saved configuration is not valid for the target build.", "Blockiert: Gespeicherte Konfiguration ist für den Zielbuild nicht gültig."),
        ("plugins.sdkTransition.automaticStatus", "SDK transition automatically accepted", "SDK-Übergang automatisch übernommen"),
        ("plugins.sdkTransition.reviewedStatus", "SDK transition explicitly reviewed", "SDK-Übergang ausdrücklich geprüft"),
        ("plugins.sdkTransition.automaticHint", "The exact build crossed the supported SDK transition {0} → {1} automatically. Review is optional; the plugin is already active and no rights were transferred.", "Der exakte Build hat den unterstützten SDK-Übergang {0} → {1} automatisch überschritten. Die Prüfung ist optional; das Plugin ist bereits aktiv und es wurden keine Rechte übertragen."),
        ("plugins.sdkTransition.reviewedHint", "The automatic SDK transition was explicitly reviewed for execution {0}. No code or rights changed.", "Der automatische SDK-Übergang wurde für Ausführung {0} ausdrücklich geprüft. Code und Rechte wurden nicht geändert."),
        ("plugins.sdkTransition.action", "Explicitly review SDK transition", "SDK-Übergang ausdrücklich prüfen"),
        ("plugins.sdkTransition.title", "Review automatic SDK transition for {0}", "Automatischen SDK-Übergang für {0} prüfen"),
        ("plugins.sdkTransition.body", "This plugin is already running after the supported SDK transition {0} → {1}. Explicit review records your acknowledgement for this exact execution revision ({2}); it does not activate code, transfer permissions, or change settings. You may cancel without disabling the plugin.", "Dieses Plugin läuft bereits nach dem unterstützten SDK-Übergang {0} → {1}. Die ausdrückliche Prüfung speichert deine Bestätigung für genau diese Ausführungsrevision ({2}); sie aktiviert keinen Code, überträgt keine Rechte und ändert keine Einstellungen. Du kannst abbrechen, ohne das Plugin zu deaktivieren."),
        ("plugins.sdkTransition.confirm", "Explicitly approve anyway", "Trotzdem ausdrücklich freigeben"),
        ("plugins.sdkTransition.cancel", "Cancel", "Abbrechen"),
        ("targets.category", "Download target", "Downloadziel"),
        ("targets.freeSpace", "Waiting for reserved free space (“Free-space reserve (GiB)” under Settings → Storage and limits)", "Warten auf freien Speicher oberhalb der Reserve („Speicherplatzreserve (GiB)“ unter Einstellungen → Speicher und Grenzen)"),
        ("targets.diskFull", "Waiting: target is full", "Warten: Ziel ist voll"),
        ("targets.unavailable", "Waiting: target is unavailable", "Warten: Ziel ist nicht verfügbar"),
        ("targets.nextCheck", "Next local target check: {0:g}", "Nächste lokale Zielprüfung: {0:g}"),
        ("targets.check", "Check download targets now", "Downloadziele jetzt prüfen"),
        ("nav.plugins", "Plugins", "Plugins"),
        ("plugins.experimentalHint", "Experimental sources: {0}. Behaviour or provider metadata can change without notice. Activation and any source permissions are managed under Plugins → Sources; integrity checks remain strict unless explicitly allowed for an eligible source.", "Experimentelle Quellen: {0}. Verhalten oder Anbieter-Metadaten können sich ohne Vorankündigung ändern. Aktivierung und etwaige Quellenfreigaben verwaltest du unter Plugins → Quellen; Integritätsprüfungen bleiben streng, sofern für eine berechtigte Quelle keine Ausnahme ausdrücklich erlaubt ist."),
        ("plugins.betaHint", "Beta sources: {0}. Tested for documented parts of the workflow with stated limits. Activation and any source permissions are managed under Plugins → Sources; integrity checks remain strict unless explicitly allowed for an eligible source.", "Beta-Quellen: {0}. Für dokumentierte Teilbereiche mit benannten Grenzen geprüft. Aktivierung und etwaige Quellenfreigaben verwaltest du unter Plugins → Quellen; Integritätsprüfungen bleiben streng, sofern für eine berechtigte Quelle keine Ausnahme ausdrücklich erlaubt ist."),
        ("plugins.classificationTitle", "Source classification", "Quellenklassifikation"),
        ("plugins.subtitle", "Plugins provide the sources and image filters: enable, update, test. What you watch is shown with each source.", "Plugins stellen Quellen und Bildfilter bereit: aktivieren, aktualisieren, testen. Was du beobachtest, steht bei der jeweiligen Quelle."),
        ("plugins.count", "Plugins: {0}", "Plugins: {0}"),
        ("plugins.localStatusHint", "Plugin status and descriptions do not indicate website availability.", "Pluginstatus und Beschreibungen sagen nichts über die Erreichbarkeit einer Website aus."),
        ("plugins.directoryDetails", "Plugin folder and diagnostics", "Pluginordner und Diagnose"),
        ("plugins.author", "By {0}", "Von {0}"),
        ("plugins.fileVersion", "File version {0}", "Dateiversion {0}"),
        ("plugins.pluginIdCompact", "Plugin ID: {0}", "Plugin-ID: {0}"),
        ("plugins.copyPluginId", "Copy plugin ID", "Plugin-ID kopieren"),
        ("plugins.pluginIdCopied", "Plugin ID copied.", "Plugin-ID kopiert."),
        ("plugins.candidatePosition", "File {0} of {1}", "Datei {0} von {1}"),
        ("plugins.type.source", "Source", "Quelle"),
        ("plugins.type.filter", "Image filter", "Bildfilter"),
        ("plugins.type.mixed", "Source and image filter", "Quelle und Bildfilter"),
        ("plugins.type.unknown", "Type not yet known", "Typ noch nicht bekannt"),
        ("plugins.noDescription", "No plugin description available yet", "Noch keine Pluginbeschreibung verfügbar"),
        ("plugins.lastDescriptionShort", "Last known description", "Zuletzt bekannte Beschreibung"),
        ("plugins.description.candidate", "Description supplied by this candidate", "Beschreibung dieses Kandidaten"),
        ("plugins.description.activeFallback", "Description from the active build. This candidate has no current description.", "Beschreibung der aktiven Fassung. Für diesen Kandidaten liegt keine aktuelle Beschreibung vor."),
        ("plugins.description.lastGoodFallback", "Last known description from the last good saved build.", "Zuletzt bekannte Beschreibung der letzten guten gespeicherten Fassung."),
        ("plugins.description.unavailable", "No plugin description available yet", "Noch keine Pluginbeschreibung verfügbar"),
        ("plugins.description.unknown", "Description source unknown", "Herkunft der Beschreibung unbekannt"),
        ("plugins.choosePlugin", "Select a plugin to see its purpose, settings and actions.", "Ein Plugin auswählen, um Zweck, Einstellungen und Aktionen zu sehen."),
        ("plugins.noPlugins", "No plugins found in this profile.", "Keine Plugins in diesem Profil gefunden."),
        ("plugins.emptySources", "No source plugins.", "Keine Quell-Plugins."),
        ("plugins.emptyFilters", "No image filter plugins.", "Keine Bildfilterplugins."),
        ("plugins.state.active", "Active", "Aktiv"),
        ("plugins.state.disabled", "Disabled", "Deaktiviert"),
        ("plugins.state.unavailable", "Unavailable", "Nicht verfügbar"),
        ("plugins.state.notLoaded", "Not loaded", "Nicht geladen"),
        ("plugins.state.unknown", "Availability unknown", "Verfügbarkeit unbekannt"),
        ("plugins.state.plugin", "Plugin: {0}", "Plugin: {0}"),
        ("plugins.candidate.current", "Current build", "Aktuelle Fassung"),
        ("plugins.candidate.selected", "Selected file", "Ausgewählte Datei"),
        ("plugins.candidate.otherPending", "Other build saved for next start", "Andere Fassung für nächsten Start gespeichert"),
        ("plugins.candidate.changedHint", "The changed build has not been selected for next app start.", "Der geänderte Build ist noch nicht für den nächsten Appstart vorgemerkt."),
        ("plugins.problemHint", "This plugin or candidate needs attention. See the details for the reason.", "Dieses Plugin oder dieser Kandidat benötigt einen Eingriff. Der Grund steht in den Details."),
        ("plugins.problem.forbiddenReference", "The plugin references an assembly that is unavailable to plugins ({0}).", "Das Plugin verweist auf eine Assembly, die für Plugins nicht verfügbar ist ({0})."),
        ("plugins.pending.build", "Build saved for next start", "Fassung für nächsten Start gespeichert"),
        ("plugins.pending.configuration", "Settings saved for next start", "Einstellungen für nächsten Start gespeichert"),
        ("plugins.pending.unknown", "Next-start status unknown", "Stand für nächsten Start unbekannt"),
        ("plugins.pending.buildHint", "A build change is saved for the next app start.", "Ein Fassungswechsel ist für den nächsten Appstart vorgemerkt."),
        ("plugins.pending.configurationHint", "Plugin and source settings are saved for the next app start.", "Plugin- und Quelleinstellungen sind für den nächsten Appstart gespeichert."),
        ("plugins.activeVersionHint", "Active build: {0}", "Aktive Fassung: {0}"),
        ("plugins.pending.buildVersionHint", "Build {0} is saved for the next app start.", "Fassung {0} ist für den nächsten Appstart vorgemerkt."),
        ("plugins.pending.configurationVersionHint", "Settings for build {0} are saved for the next app start.", "Einstellungen für Fassung {0} sind für den nächsten Appstart gespeichert."),
        ("plugins.changedBuild", "Changed build", "Geänderter Build"),
        ("plugins.rollbackPinned", "Last good saved build pinned", "Letzte gute gespeicherte Fassung angeheftet"),
        ("plugins.rollbackPinnedHint", "The saved rollback stays pinned until a candidate is explicitly selected.", "Der gespeicherte Rückfall bleibt angeheftet, bis ein Kandidat ausdrücklich gewählt wird."),
        // #130: shown once, on the first start after a pinned bundled release followed its in-place rebuild of the same version.
        ("plugins.pinnedReleaseUpdatedHint", "This start updated the pinned release {0} in place to the current bundled build of the same version. It stays pinned; the previous build is kept for rollback.", "Dieser Start hat die angeheftete Version {0} an Ort und Stelle auf den aktuellen mitgelieferten Build derselben Version aktualisiert. Sie bleibt angeheftet; der vorherige Build bleibt für einen Rückfall erhalten."),
        ("plugins.capability.threadRead", "Read threads", "Threads lesen"),
        ("plugins.capability.boardCatalog", "Board catalogs", "Boardkataloge"),
        ("plugins.capability.postCapture", "Capture posts", "Posts erfassen"),
        ("plugins.capability.originalMedia", "Original media", "Originalmedien"),
        ("plugins.capability.previews", "Previews", "Vorschauen"),
        ("plugins.capability.none", "No capabilities declared", "Keine Fähigkeiten angegeben"),
        ("plugins.capability.unknown", "Additional capabilities: {0}", "Weitere Fähigkeiten: {0}"),
        ("plugins.refresh", "Refresh status", "Status aktualisieren"),
        ("plugins.folder", "Open plugin folder", "Pluginordner öffnen"),
        ("plugins.add", "Add plugin…", "Plugin hinzufügen…"),
        ("plugins.add.help", "Copies one plugin source file (.cs) into the plugin folder. The file is checked like a file placed there by hand and is not run: it is built and registered at the next start of MeowChan.", "Kopiert eine Plugin-Quelldatei (.cs) in den Pluginordner. Die Datei wird geprüft wie eine von Hand abgelegte Datei und nicht ausgeführt: Gebaut und registriert wird sie beim nächsten Start von MeowChan."),
        ("plugins.add.pickerTitle", "Choose a plugin file", "Plugindatei wählen"),
        ("plugins.add.pickerType", "Plugin source file (.cs)", "Plugin-Quelldatei (.cs)"),
        ("plugins.add.noPicker", "This system offers no file dialog. Use “Open plugin folder” and copy the file there by hand.", "Dieses System bietet keinen Dateidialog. Öffne den Pluginordner über „Pluginordner öffnen“ und kopiere die Datei von Hand hinein."),
        ("plugins.add.done", "“{0}” was copied into the plugin folder. Next: restart MeowChan; the file is built and registered at startup. Only use plugin code you trust.", "„{0}“ wurde in den Pluginordner kopiert. Als Nächstes: MeowChan neu starten; die Datei wird beim Start gebaut und registriert. Verwende nur Plugin-Code, dem du vertraust."),
        ("plugins.add.alreadyThere", "“{0}” is already in the plugin folder; nothing was copied.", "„{0}“ liegt bereits im Pluginordner; es wurde nichts kopiert."),
        ("plugins.add.rejected.unsupported", "“{0}” was not added: only a single plugin source file with the extension .cs can be added.", "„{0}“ wurde nicht hinzugefügt: Es lässt sich nur eine einzelne Plugin-Quelldatei mit der Endung .cs hinzufügen."),
        ("plugins.add.rejected.empty", "“{0}” was not added: the file is empty.", "„{0}“ wurde nicht hinzugefügt: Die Datei ist leer."),
        ("plugins.add.rejected.tooLarge", "“{0}” was not added: the file is larger than the {1} MiB limit for a plugin source file.", "„{0}“ wurde nicht hinzugefügt: Die Datei ist größer als die Grenze von {1} MiB für eine Plugin-Quelldatei."),
        ("plugins.add.rejected.notFile", "“{0}” was not added: it is a folder or a link, not a regular file.", "„{0}“ wurde nicht hinzugefügt: Das ist ein Ordner oder ein Link, keine gewöhnliche Datei."),
        ("plugins.add.rejected.exists", "“{0}” was not added: the plugin folder already has a file of that name. MeowChan never overwrites a plugin file; rename the new file or remove the old one yourself.", "„{0}“ wurde nicht hinzugefügt: Im Pluginordner liegt schon eine Datei mit diesem Namen. MeowChan überschreibt nie eine Plugindatei; benenne die neue Datei um oder entferne die alte selbst."),
        ("plugins.error.add", "The file could not be added. Check that it can be read and that the plugin folder can be written to, then try again. Technical details are in the tooltip.", "Die Datei konnte nicht hinzugefügt werden. Prüfe, ob sie lesbar ist und ob in den Pluginordner geschrieben werden kann, und versuche es dann noch einmal. Technische Details stehen im Tooltip."),
        ("plugins.step.group", "Plugin steps", "Schritte des Plugins"),
        ("plugins.step.installed", "Installed", "Installiert"),
        ("plugins.step.enabled", "Enabled", "Aktiviert"),
        ("plugins.step.active", "Active", "Aktiv"),
        ("plugins.step.activeRestart", "Active after restart", "Aktiv nach Neustart"),
        ("plugins.step.name", "Step {0} of {1}: {2}, {3}", "Schritt {0} von {1}: {2}, {3}"),
        ("plugins.step.state.done", "done", "erledigt"),
        ("plugins.step.state.next", "next", "als Nächstes"),
        ("plugins.step.state.later", "later", "später"),
        ("plugins.step.state.problem", "needs attention", "braucht Aufmerksamkeit"),
        ("plugins.step.next.missing", "Next: the file is no longer in the plugin folder. Add it again with “{0}” or restore it there, then refresh the status.", "Als Nächstes: Die Datei liegt nicht mehr im Pluginordner. Mit „{0}“ erneut hinzufügen oder dort wieder ablegen, dann den Status aktualisieren."),
        ("plugins.step.next.fix", "Next: fix the problem described here, then restart MeowChan.", "Als Nächstes: das hier beschriebene Problem beheben und MeowChan dann neu starten."),
        ("plugins.step.next.restart", "Next: restart MeowChan. A new or changed file is built and registered only at startup.", "Als Nächstes: MeowChan neu starten. Eine neue oder geänderte Datei wird nur beim Start gebaut und registriert."),
        ("plugins.step.next.review", "Next: this bundled plugin waits for your OK, usually because it now comes from another folder; a restart alone does not start it. Choose “{0}”.", "Als Nächstes: Dieses gebündelte Plugin wartet auf deine Bestätigung, meist weil es jetzt aus einem anderen Ordner kommt; ein Neustart allein startet es nicht. „{0}“ wählen."),
        // A running build that fails with sdk-mismatch, a build confirmed for the next start, and the pin a confirmed reselection releases.
        ("plugins.reselection.releasesPin", "This plugin is pinned. Confirming releases the pin: from the next start MeowChan uses this current bundled build instead of the pinned one. The previous state, including the pin, stays in the backup (state.pre-reselection.json).", "Dieses Plugin ist angeheftet. Die Bestätigung hebt die Anheftung auf: Ab dem nächsten Start verwendet MeowChan diesen aktuellen mitgelieferten Build statt des angehefteten. Der vorherige Zustand bleibt samt Anheftung in der Sicherung (state.pre-reselection.json)."),
        ("plugins.state.sdkMismatch", "Incompatible build (sdk-mismatch)", "Inkompatibler Build (sdk-mismatch)"),
        ("plugins.state.confirmedNextStart", "Confirmed for next start — restart to apply", "Für den nächsten Start bestätigt – zum Übernehmen neu starten"),
        ("plugins.sdkMismatchHint", "The running build was made for another MeowChan version and cannot work (sdk-mismatch). Choose “{0}”, confirm the current bundled build, then restart MeowChan.", "Der laufende Build wurde für eine andere MeowChan-Version erstellt und kann nicht arbeiten (sdk-mismatch). „{0}“ wählen, den aktuellen mitgelieferten Build bestätigen und MeowChan dann neu starten."),
        ("plugins.confirmedNextStartHint", "A build is confirmed for the next start. Quit MeowChan completely and start it again to use it; until then the running build stays as it is.", "Ein Build ist für den nächsten Start bestätigt. Beende MeowChan vollständig und starte es neu, um ihn zu verwenden; bis dahin bleibt der laufende Build, wie er ist."),
        ("plugins.step.next.sdkMismatch", "Next: choose “{0}”, confirm the current bundled build, then restart MeowChan. The running build cannot work with this MeowChan version (sdk-mismatch).", "Als Nächstes: „{0}“ wählen, den aktuellen mitgelieferten Build bestätigen und MeowChan dann neu starten. Der laufende Build kann mit dieser MeowChan-Version nicht arbeiten (sdk-mismatch)."),
        ("plugins.step.next.restartSaved", "Next: restart MeowChan to use the build that is saved for the next start.", "Als Nächstes: MeowChan neu starten, um die für den nächsten Start gespeicherte Fassung zu verwenden."),
        ("plugins.step.next.enable", "Next: choose “{0}”. It takes effect now.", "Als Nächstes: „{0}“ wählen. Es wirkt sofort."),
        ("plugins.step.next.select", "Next: choose “{0}”, then restart MeowChan.", "Als Nächstes: „{0}“ wählen und MeowChan dann neu starten."),
        ("plugins.step.next.sdk", "Next: choose “{0}” to review the automatic SDK transition.", "Als Nächstes: „{0}“ wählen, um den automatischen SDK-Übergang zu prüfen."),
        ("plugins.step.next.saved", "Saved changes apply at the next restart of MeowChan.", "Gespeicherte Änderungen gelten ab dem nächsten Neustart von MeowChan."),
        ("plugins.files", "Builds ({0})", "Fassungen ({0})"),
        ("plugins.filesHint", "This plugin has several builds. The current build is first; older candidates are folded. Choose a build to see its details, version and settings.", "Dieses Plugin hat mehrere Fassungen. Die aktuelle steht oben; ältere Kandidaten sind eingeklappt. Wähle eine Fassung, um ihre Details, Version und Einstellungen zu sehen."),
        ("plugins.filesCount", "Builds: {0}", "Fassungen: {0}"),
        ("plugins.build.facts", "Build {0} · version {1} · {2} · {3}", "Build {0} · Version {1} · {2} · {3}"),
        ("plugins.build.currentFacts", "Current build {0} · version {1} · {2} · {3}", "Aktueller Build {0} · Version {1} · {2} · {3}"),
        ("plugins.build.none", "No build is installed yet.", "Es ist noch kein Build installiert."),
        ("plugins.build.older", "Older builds ({0})", "Ältere Builds ({0})"),
        ("plugins.build.origin.bundled", "Bundled", "Mitgeliefert"),
        ("plugins.build.origin.local", "Local", "Lokal"),
        ("plugins.build.dateUnknown", "Date unknown", "Datum unbekannt"),
        ("plugins.status.updateReady", "Update ready", "Update bereit"),
        ("plugins.status.restartNeeded", "Restart needed", "Neustart nötig"),
        ("plugins.status.reviewNeeded", "Review needed", "Prüfung nötig"),
        ("plugins.list.chooseBuild", "Choose build", "Fassung wählen"),
        ("plugins.list.updateRestart", "Update – restart", "Update – Neustart"),
        ("plugins.stat.sources", "Sources", "Quellen"),
        ("plugins.stat.filters", "Filters", "Filter"),
        ("plugins.stat.running", "Running", "Aktiv"),
        ("plugins.stat.files", "Files", "Dateien"),
        ("plugins.fileShown", "shown", "angezeigt"),
        ("plugins.empty", "No plugins in this profile.", "Keine Plugins in diesem Profil."),
        ("plugins.back", "Back to plugins", "Zurück zur Pluginliste"),
        ("plugins.sources", "Sources", "Quellen"),
        ("plugins.filters", "Image filters", "Bildfilter"),
        ("plugins.inventoryCount", "Plugin folder problems: {0}", "Probleme im Pluginordner: {0}"),
        ("plugins.detail.id", "Plugin ID", "Plugin-ID"),
        ("plugins.detail.candidate", "Candidate ID", "Kandidaten-ID"),
        ("plugins.detail.version", "Candidate version", "Kandidatenversion"),
        ("plugins.detail.sdk", "Candidate SDK version", "SDK-Version des Kandidaten"),
        ("plugins.detail.path", "Candidate path", "Kandidatenpfad"),
        ("plugins.detail.active", "Active build", "Aktive Fassung"),
        ("plugins.detail.pending", "Saved for next start", "Für nächsten Start gespeichert"),
        ("plugins.detail.pinned", "Pinned rollback", "Angehefteter Rückfall"),
        ("plugins.detail.lastGood", "Last good rollback target", "Letzte gute Rückfallfassung"),
        ("plugins.detail.unavailable", "Not available", "Nicht verfügbar"),
        ("plugins.detail.executionRevision", "Execution revision", "Ausführungsrevision"),
        ("plugins.detail.compilationFingerprint", "Compilation fingerprint", "Kompilierungsfingerprint"),
        ("plugins.detail.configurationRevision", "Configuration revision", "Konfigurationsrevision"),
        ("plugins.detail.assemblySha256", "Assembly SHA-256", "Assembly-SHA-256"),
        ("plugins.detail.sdkFingerprint", "SDK fingerprint", "SDK-Fingerprint"),
        ("plugins.detail.compilerFingerprint", "Compiler fingerprint", "Compiler-Fingerprint"),
        ("plugins.detail.artifactPath", "Artifact path", "Artefaktpfad"),
        ("plugins.detail.activationProblem", "Activation problem", "Aktivierungsproblem"),
        ("plugins.detail.candidateProblem", "Candidate problem", "Kandidatenproblem"),
        ("plugins.detail.worker", "Production worker", "Produktionsworker"),
        ("plugins.detail.originalDeclaration", "Original declaration", "Originaldeklaration"),
        ("plugins.detail.originalDescription", "Declared description", "Deklarierte Beschreibung"),
        ("plugins.detail.originalInformation", "Declared information", "Deklarierte Informationen"),
        ("plugins.override.danbooru.description", "Source adapter Danbooru and AIBooru: typed post search and single-post metadata with original, sample and preview media claims.", "Quelladapter Danbooru und AIBooru: typisierte Post-Suche und Einzelpost-Metadaten mit Angaben zu Original-, Sample- und Vorschaumedien."),
        ("plugins.override.e621.description", "Source adapter e621 and e926: typed post search and single-post metadata with original, sample and preview media claims.", "Quelladapter e621 und e926: typisierte Post-Suche und Einzelpost-Metadaten mit Angaben zu Original-, Sample- und Vorschaumedien."),
        ("plugins.override.philomena.description", "Source adapter Philomena (Derpibooru): public or API-key post search and previews; originals additionally require an MD5 checksum.", "Quelladapter Philomena (Derpibooru): Post-Suche öffentlich oder mit API-Schlüssel sowie Vorschauen; Originale erfordern zusätzlich eine MD5-Prüfsumme."),
        ("plugins.override.moebooru.description", "Source adapter Moebooru (yande.re, konachan.com): typed post search and single-post metadata with original, sample and preview media claims.", "Quelladapter Moebooru (yande.re, konachan.com): typisierte Post-Suche und Einzelpost-Metadaten mit Angaben zu Original-, Sample- und Vorschaumedien."),
        ("plugins.override.moebooru.info.access", "Public read-only access: no account, login or API key is used. Tags are the provider’s source tags, never private tags. Ratings, scores, sizes and hashes are provider claims. Original files are acquired by MeowChan’s media queue, not by this plugin.", "Öffentlicher Lesezugriff: Es werden weder Konto noch Anmeldung oder API-Schlüssel verwendet. Tags sind die Quelltags des Anbieters, niemals eigene Tags. Einstufungen, Bewertungen, Größen und Prüfsummen sind Anbieterangaben. Originaldateien lädt MeowChans Medienwarteschlange, nicht dieses Plugin."),
        ("plugins.override.moebooru.info.instance-yandere", "Moebooru instance yande.re (Beta). Public search. Previews and originals can come from different hosts.", "Moebooru-Instanz yande.re (Beta). Öffentliche Suche. Vorschau und Original können von verschiedenen Hosts kommen."),
        ("plugins.override.moebooru.info.instance-konachan", "Moebooru instance konachan.com (Beta). Public search. Originals must come from konachan.com.", "Moebooru-Instanz konachan.com (Beta). Öffentliche Suche. Originale müssen von konachan.com stammen."),
        ("plugins.override.gelbooru02.description", "Source adapter Gelbooru 0.2 family (Safebooru.org, Gelbooru.com): DAPI post search, single posts and media claims. The DAPI omits file size and tag categories.", "Quelladapter Gelbooru-0.2-Familie (Safebooru.org, Gelbooru.com): DAPI-Post-Suche, Einzelposts und Medienangaben. Die DAPI liefert weder Dateigröße noch Tag-Kategorien."),
        ("plugins.override.gelbooru02.info.safebooruorg.scope", "MeowChan checks the provider’s rating before showing posts or requesting media. The provider does not supply a verifiable original file size here. Active state follows your profile settings.", "MeowChan prüft die Anbietereinstufung, bevor Posts gezeigt oder Medien angefordert werden. Der Anbieter liefert hier keine prüfbare Originalgröße. Der Aktivstatus richtet sich nach deinen Profileinstellungen."),
        ("plugins.override.gelbooru02.info.gelbooru.scope", "Gelbooru has mixed ratings and starts disabled until you enable it. Use Settings → Sources / Accounts to approve an API key and numeric user ID for search and single posts. Automatic watchers are withheld in 1.2.0, and the DAPI omits original file sizes.", "Gelbooru enthält gemischte Einstufungen und startet deaktiviert, bis du die Quelle einschaltest. Unter Einstellungen → Quellen / Konten gibst du API-Schlüssel und numerische Nutzer-ID für Suche und Einzelposts frei. Automatische Suchbeobachtungen sind in 1.2.0 gesperrt, und die DAPI liefert keine Originalgröße."),
        ("plugins.override.bbwchan.info.maturity", "MeowChan · beta. Only the configured .link host. Catalog pages may be incomplete.", "MeowChan · Beta. Nur der konfigurierte .link-Host. Katalogseiten können unvollständig sein."),
        ("plugins.override.capybarachan.info.maturity", "MeowChan · beta. Specify the board directly. No automatic webring.", "MeowChan · Beta. Board direkt angeben. Kein automatischer Webring."),
        ("plugins.override.sevenchan.info.maturity", "MeowChan · experimental. HTML parsing with rounded file sizes; current availability is not a stability promise.", "MeowChan · experimentell. HTML-Abruf mit gerundeten Dateigrößen; aktuelle Erreichbarkeit ist kein Stabilitätsversprechen."),
        ("plugins.override.eightchanmoe.info.maturity", "MeowChan · experimental. Not live-verified; live JSON is currently challenge-gated.", "MeowChan · experimentell. Nicht live geprüft; Live-JSON ist derzeit durch eine Challenge geschützt."),
        ("plugins.override.fchan.info.maturity", "MeowChan · experimental. HTTP-only HTML source without automatic disclaimer-cookie handling.", "MeowChan · experimentell. Reine HTTP-HTML-Quelle ohne automatische Bestätigung von Hinweis-Cookies."),
        ("plugins.developerDetails", "Developer details", "Entwicklerdetails"),
        ("plugins.copyTechnicalDetails", "Copy technical details", "Technische Details kopieren"),
        ("plugins.technicalDetailsCopied", "Technical details copied.", "Technische Details kopiert."),
        ("plugins.technicalDetailsCopyFailed", "Could not copy technical details: {0}", "Technische Details konnten nicht kopiert werden: {0}"),
        ("plugins.clipboardUnavailable", "The clipboard is unavailable.", "Die Zwischenablage ist nicht verfügbar."),
        ("plugins.reviewSchema", "Review schema", "Schema prüfen"),
        ("plugins.settingsReviewRequired", "Review required", "Prüfung erforderlich"),
        ("plugins.actions", "Actions", "Aktionen"),
        ("plugins.actionsFor", "Actions for {0}", "Aktionen für {0}"),
        ("plugins.details", "Show details", "Details anzeigen"),
        ("plugins.showSettings", "Open settings", "Einstellungen öffnen"),
        ("plugins.showGrants", "View permissions", "Zugriffsrechte ansehen"),
        ("plugins.showDeveloperTools", "Show developer details", "Entwicklerdetails anzeigen"),
        ("plugins.unavailableActions", "Why are actions unavailable?", "Warum sind Aktionen nicht verfügbar?"),
        ("plugins.actionsDirtyHint", "Unsaved settings are retained. Changes to the plugin profile may require reloading them before saving.", "Ungespeicherte Einstellungen bleiben erhalten. Änderungen am Pluginprofil können vor dem Speichern ein Neuladen erfordern."),
        ("plugins.lifecycleHint", "Enable and disable change availability now. Candidate selection and plugin/source settings apply at next app start.", "Aktivieren und Deaktivieren ändern die Verfügbarkeit jetzt. Fassungswahl sowie Plugin- und Quelleinstellungen gelten beim nächsten Appstart."),
        ("plugins.reason.busy", "An operation is running. Cancel it or wait for completion.", "Ein Vorgang läuft. Abbrechen oder Abschluss abwarten."),
        ("plugins.reason.targetChanged", "This plugin or version changed. Open the actions again.", "Dieses Plugin oder diese Fassung hat sich geändert. Aktionen erneut öffnen."),
        ("plugins.reason.alreadyEnabled", "The plugin is already enabled.", "Das Plugin ist bereits aktiviert."),
        ("plugins.reason.alreadyDisabled", "The plugin is already disabled.", "Das Plugin ist bereits deaktiviert."),
        ("plugins.reason.alreadySelected", "This version is already selected for next start.", "Diese Fassung ist bereits für den nächsten Start gewählt."),
        ("plugins.reason.noSettings", "No configurable settings are available.", "Keine konfigurierbaren Einstellungen vorhanden."),
        ("plugins.reason.noWatches", "No source navigation is available.", "Keine Quellennavigation verfügbar."),
        ("plugins.reason.noGrants", "No filter permissions are available.", "Keine Filterrechte verfügbar."),
        ("plugins.reason.noActivation", "No activation state is available.", "Kein Aktivierungsstand verfügbar."),
        ("plugins.reason.noCandidate", "A valid candidate without problems is required.", "Ein gültiger Kandidat ohne Probleme ist erforderlich."),
        ("plugins.reason.noRollback", "No last good build is available.", "Keine letzte gute Fassung verfügbar."),
        ("plugins.reason.unchanged", "No changed draft is available.", "Kein geänderter Entwurf vorhanden."),
        ("plugins.reason.noDraft", "No draft is available.", "Kein Entwurf vorhanden."),
        ("plugins.reason.noSource", "No source path is available.", "Kein Sourcepfad vorhanden."),
        ("plugins.reason.noTest", "Build and validate this source candidate first.", "Diesen Sourcekandidaten zuerst bauen und prüfen."),
        ("plugins.reason.noProbeRoutes", "This plugin does not support thread or board URLs.", "Dieses Plugin unterstützt keine Thread- oder Board-URLs."),
        ("plugins.reason.noEditorStore", "Editor preferences cannot be saved in this context.", "Editorauswahl kann in diesem Kontext nicht gespeichert werden."),
        ("plugins.reason.noGrant", "No access remains to revoke.", "Kein Zugriff zum Widerrufen vorhanden."),
        ("plugins.pending", "Saved for next start", "Für nächsten Start gespeichert"),
        ("plugins.notSelected", "Not selected", "Nicht ausgewählt"),
        ("plugins.candidateConflict", "Several candidates share this plugin identity. Select a candidate explicitly; the current choice is retained.", "Mehrere Kandidaten haben diese Plugin-ID. Einen Kandidaten ausdrücklich wählen; die bisherige Auswahl bleibt erhalten."),
        ("plugins.inventoryProblems", "Plugin folder problems", "Probleme im Pluginordner"),
        ("plugins.problem", "Needs attention", "Eingriff erforderlich"),
        ("plugins.unavailable", "Plugin services unavailable", "Plugindienste nicht verfügbar"),
        ("plugins.missing", "The candidate file is missing; saved references are retained.", "Die Kandidatendatei fehlt; gespeicherte Referenzen bleiben erhalten."),
        ("plugins.worker.ready", "Ready", "Bereit"),
        ("plugins.worker.waiting", "Waiting for capacity", "Wartet auf Kapazität"),
        ("plugins.worker.starting", "Starting", "Startet"),
        ("plugins.worker.unavailable", "Unavailable", "Nicht verfügbar"),
        ("plugins.worker.stopped", "Stopped", "Gestoppt"),
        ("plugins.worker.idle", "Idle", "Leerlauf"),
        ("plugins.worker.waiting-for-worker", "Waiting for worker capacity", "Wartet auf Workerkapazität"),
        ("plugins.worker.waiting-for-call", "Waiting to run a request", "Wartet auf Ausführung einer Anfrage"),
        ("plugins.worker.running", "Processing a request", "Verarbeitet eine Anfrage"),
        ("plugins.worker.restart-delay", "Waiting before restart", "Wartezeit vor Neustart"),
        ("plugins.worker.intervention-required", "Needs attention", "Eingriff erforderlich"),
        ("plugins.worker.restartedNotice", "Plugin process restarted: {0}", "Plugin-Prozess neu gestartet: {0}"),
        ("plugins.worker.pausedNotice", "Plugins stopped: {0}. Retry on the Plugins page.", "Plugins angehalten: {0}. Auf der Pluginseite erneut versuchen."),
        ("plugins.worker.crashIsolated", "Runs in its own process after repeated crashes", "Läuft nach wiederholten Abstürzen im eigenen Prozess"),
        ("plugins.worker.crashIsolationPending", "Scheduled to use its own process at the next start", "Eigener Prozess für den nächsten Start vorgesehen"),
        ("plugins.worker.retryFailed", "The plugin process could not be restarted.", "Der Plugin-Prozess konnte nicht neu gestartet werden."),
        ("plugins.worker.unknown", "Unknown worker status", "Workerstatus unbekannt"),
        ("plugins.workerHost.title", "Worker processes", "Worker-Prozesse"),
        ("plugins.workerHost.idleShared", "No plugin workers are running right now. Up to {0} bundled source plugins share one worker process.", "Derzeit laufen keine Plugin-Worker. Bis zu {0} mitgelieferte Quell-Plugins teilen sich einen Worker-Prozess."),
        ("plugins.workerHost.idleDedicated", "No plugin workers are running right now. Each plugin runs in its own worker process.", "Derzeit laufen keine Plugin-Worker. Jedes Plugin läuft in einem eigenen Worker-Prozess."),
        ("plugins.workerHost.sharedRow", "Shared worker (PID {0} · {1}/{2} plugins): {3}", "Gemeinsamer Worker (PID {0} · {1}/{2} Plugins): {3}"),
        ("plugins.workerHost.dedicatedRow", "Dedicated worker (PID {0}): {1}", "Eigener Worker (PID {0}): {1}"),
        ("plugins.workerHost.sharedWith", "Shared worker (PID {0} · {1}/{2} plugins) · Shared with: {3}", "Gemeinsamer Worker (PID {0} · {1}/{2} Plugins) · Geteilt mit: {3}"),
        ("plugins.workerHost.sharedAlone", "Shared worker (PID {0} · {1}/{2} plugins) · No other plugins in this worker right now", "Gemeinsamer Worker (PID {0} · {1}/{2} Plugins) · Derzeit keine weiteren Plugins in diesem Worker"),
        ("plugins.workerHost.dedicatedSelf", "Dedicated worker (PID {0})", "Eigener Worker (PID {0})"),
        ("plugins.runtimeState", "Plugin worker: {0}", "Pluginworker: {0}"),
        ("plugins.enable", "Enable plugin", "Plugin aktivieren"),
        ("plugins.disable", "Disable plugin", "Plugin deaktivieren"),
        ("plugins.selectCandidate", "Use this build next start", "Diese Fassung beim nächsten Start verwenden"),
        ("plugins.installedBuildChanged", "The installed plugin build has changed. In Plugins, choose “Use this build next start”, then restart MeowChan.", "Der installierte Plugin-Build hat sich geändert. Wähle unter Plugins „Diese Fassung beim nächsten Start verwenden“ und starte MeowChan neu."),
        ("plugins.rollback", "Use last good saved build next start", "Letzte gute gespeicherte Fassung beim nächsten Start verwenden"),
        ("plugins.watches", "Show in Plugins", "In Plugins zeigen"),
        ("plugins.pluginSettings", "Plugin settings", "Plugineinstellungen"),
        ("plugins.sourceSettings", "Source settings · {0}", "Quelleinstellungen · {0}"),
        ("plugins.noSettings", "No settings provided.", "Keine Einstellungen vorhanden."),
        ("plugins.valueSet", "Set value", "Wert setzen"),
        ("plugins.unset", "Not set", "Nicht gesetzt"),
        ("plugins.removedField", "Saved field {0} is no longer in this schema. Review the retained value before accepting its removal.", "Gespeichertes Feld {0} fehlt im aktuellen Schema. Den erhaltenen Wert vor dem Bestätigen der Entfernung prüfen."),
        ("plugins.ruleSchemaChanged", "The filter schema changed from {0} to {1}. Review the retained rule parameters below and explicitly accept the current schema before saving.", "Das Filterschema hat sich von {0} auf {1} geändert. Die erhaltenen Regelparameter unten prüfen und das aktuelle Schema vor dem Speichern ausdrücklich übernehmen."),
        ("plugins.incompatibleField", "This field changed type. Set its value explicitly before saving.", "Der Feldtyp hat sich geändert. Vor dem Speichern einen Wert ausdrücklich setzen."),
        ("plugins.removedSettings", "This schema removed saved settings. The old release retains the values for rollback. Acknowledge their removal from the next configuration before saving:", "Dieses Schema entfernt gespeicherte Einstellungen. Die alte Fassung behält die Werte für einen Rückfall. Vor dem Speichern das Entfernen aus der nächsten Konfiguration bestätigen:"),
        ("plugins.acceptSchema", "Use the current schema", "Aktuelles Schema verwenden"),
        ("plugins.booleanError", "Choose true or false.", "Wahr oder falsch wählen."),
        ("plugins.integerError", "Enter a whole number.", "Eine ganze Zahl eingeben."),
        ("plugins.save", "Save for next start", "Für nächsten Start speichern"),
        ("plugins.discard", "Discard draft and reload", "Entwurf verwerfen und neu laden"),
        ("plugins.stale", "The saved state changed. Your draft is retained; reload before saving.", "Der gespeicherte Stand hat sich geändert. Der Entwurf bleibt erhalten; vor dem Speichern neu laden."),
        ("plugins.draft", "Unsaved draft. Save it to apply the settings at the next app start; until then the active values stay unchanged.", "Ungespeicherter Entwurf. Speichern übernimmt die Einstellungen beim nächsten Appstart; bis dahin bleiben die aktiven Werte unverändert."),
        ("plugins.savedNextStart", "Saved. The settings take effect at the next app start.", "Gespeichert. Die Einstellungen wirken beim nächsten Appstart."),
        ("plugins.draftBuildLocked", "Settings draft saved. The new build is still blocked. Choose “Use this build next start” to activate it with these settings when you restart.", "Der Einstellungsentwurf wurde gespeichert. Der neue Build bleibt gesperrt. Wähle „Diese Fassung beim nächsten Start verwenden“, um ihn beim Neustart mit diesen Einstellungen zu aktivieren."),
        ("plugins.settingsHint", "Plugin and source settings take effect at the next app start.", "Plugin- und Quelleinstellungen wirken beim nächsten Appstart."),
        ("plugins.information", "Capabilities and information", "Fähigkeiten und Informationen"),
        ("plugins.asOf", "As of {0:g} · Source: {1}", "Stand {0:g} · Quelle: {1}"),
        ("plugins.grants", "Image filter access", "Bildfilterzugriff"),
        ("plugins.requiredAccess", "Required access: {0}", "Benötigter Zugriff: {0}"),
        ("plugins.grantHint", "Grant candidate metadata and original image access for a selected source, board or rule in Media rules. Access applies only to that scope.", "Zugriff auf Kandidatenmetadaten und Originalbild in den Medienregeln für eine gewählte Quelle, ein Board oder eine Regel erteilen. Der Zugriff gilt nur in diesem Umfang."),
        ("plugins.revoke", "Revoke access", "Zugriff widerrufen"),
        ("plugins.sourceTools", "Source, editor and test", "Source, Editor und Test"),
        ("plugins.testHint", "Build uses the saved file. Testing uses a separate worker. A probe reads metadata only and creates no watch, archive entry or original download.", "Der Build verwendet die gespeicherte Datei. Tests nutzen einen eigenen Worker. Ein Probeabruf liest nur Metadaten und erzeugt keine Beobachtung, Archiveinträge oder Originaldownloads."),
        ("plugins.edit", "Open in editor", "Im Editor öffnen"),
        ("plugins.defaultEditor", "Open with default application", "Mit Standardanwendung öffnen"),
        ("plugins.build", "Build and test", "Bauen und testen"),
        ("plugins.buildDiagnostics", "Build diagnostics", "Builddiagnosen"),
        ("plugins.cancel", "Cancel operation", "Vorgang abbrechen"),
        ("plugins.building", "Building saved source…", "Gespeicherte Source wird gebaut…"),
        ("plugins.testing", "Validating in a separate test worker… {0}", "Prüfung im eigenen Testworker… {0}"),
        ("plugins.buildFailed", "Build failed: {0}", "Build fehlgeschlagen: {0}"),
        ("plugins.testFailed", "Test failed. Active build is unchanged.", "Test fehlgeschlagen. Aktive Fassung unverändert."),
        ("plugins.testPassed", "Build and validation passed: {0}. This test did not activate the build.", "Build und Validierung erfolgreich: {0}. Dieser Test hat die Fassung nicht aktiviert."),
        ("plugins.cancelled", "Operation cancelled; later results are ignored.", "Vorgang abgebrochen; spätere Ergebnisse werden verworfen."),
        ("plugins.probeUrl", "Thread or board URL for a separate probe", "Thread- oder Board-URL für einen getrennten Probeabruf"),
        ("plugins.probe", "Fetch test URL", "Test-URL abrufen"),
        ("plugins.probing", "Fetching metadata in a test worker…", "Metadatenabruf im Testworker…"),
        ("plugins.probeFinished", "Probe finished. The result is shown below.", "Probeabruf beendet. Das Ergebnis steht unten."),
        ("plugins.probeResult", "Probe result", "Probeergebnis"),
        ("plugins.threadResult", "Normalized result: posts: {0}, attachments: {1}.", "Normalisiertes Ergebnis: Posts: {0}, Anhänge: {1}."),
        ("plugins.catalogResult", "Normalized catalog: {0} threads.", "Normalisierter Katalog: {0} Threads."),
        ("plugins.previewLimited", "Preview shows the first 100 entries.", "Vorschau zeigt die ersten 100 Einträge."),
        ("plugins.deferred", "Provider wait until {0:g}: {1}", "Anbieterwartezeit bis {0:g}: {1}"),
        ("plugins.notFound", "Thread not found (HTTP {0}).", "Thread nicht gefunden (HTTP {0})."),
        ("plugins.unchanged", "Source returned unchanged.", "Quelle meldet unveränderten Stand."),
        ("plugins.invalidUrl", "Enter an absolute HTTP or HTTPS URL supported by this plugin.", "Eine absolute HTTP- oder HTTPS-URL dieses Plugins eingeben."),
        ("plugins.error.refresh", "The plugin list could not be read. Try “Refresh status” again; if it keeps failing, restart MeowChan. Technical details are in the tooltip.", "Die Pluginliste konnte nicht gelesen werden. Klicke noch einmal auf „Status aktualisieren“; wenn es weiter scheitert, starte MeowChan neu. Technische Details stehen im Tooltip."),
        ("plugins.error.folder", "The plugin folder could not be opened. Open it from your file manager; its path is shown on this page. Technical details are in the tooltip.", "Der Pluginordner konnte nicht geöffnet werden. Öffne ihn in deinem Dateimanager; der Pfad steht auf dieser Seite. Technische Details stehen im Tooltip."),
        ("plugins.error.change", "The change was not applied. Check the plugin status with “Refresh status” and try again. Technical details are in the tooltip.", "Die Änderung wurde nicht übernommen. Prüfe den Pluginstatus mit „Status aktualisieren“ und versuche es noch einmal. Technische Details stehen im Tooltip."),
        ("plugins.error.discard", "The draft could not be discarded and reloaded. Your unsaved entries are still here; try again or use “Refresh status”. Technical details are in the tooltip.", "Der Entwurf konnte nicht verworfen und neu geladen werden. Deine ungespeicherten Eingaben sind noch da; versuche es noch einmal oder nutze „Status aktualisieren“. Technische Details stehen im Tooltip."),
        ("plugins.error.save", "The settings were not saved. Check the entries and try again with “Save for next start”. Technical details are in the tooltip.", "Die Einstellungen wurden nicht gespeichert. Prüfe die Eingaben und versuche es noch einmal mit „Für nächsten Start speichern“. Technische Details stehen im Tooltip."),
        ("plugins.error.fields", "Some settings are not valid. Correct the marked fields, then save again. Details are in the tooltip and next to each field.", "Einige Einstellungen sind ungültig. Korrigiere die markierten Felder und speichere dann noch einmal. Details stehen im Tooltip und neben jedem Feld."),
        ("plugins.error.test", "The plugin test could not be completed. Check the plugin file and run “Build and test” again. Technical details are in the tooltip.", "Der Plugintest konnte nicht abgeschlossen werden. Prüfe die Plugindatei und starte „Bauen und testen“ noch einmal. Technische Details stehen im Tooltip."),
        ("plugins.error.probe", "The test request could not be completed. Check the address and your connection, then try again. Technical details are in the tooltip.", "Die Testanfrage konnte nicht abgeschlossen werden. Prüfe die Adresse und deine Verbindung und versuche es noch einmal. Technische Details stehen im Tooltip."),
        ("plugins.error.editorSave", "The editor settings were not saved. Check the program and its arguments, then try again. Technical details are in the tooltip.", "Die Editor-Einstellungen wurden nicht gespeichert. Prüfe das Programm und seine Argumente und versuche es noch einmal. Technische Details stehen im Tooltip."),
        ("plugins.error.repair", "The repair review could not be completed. Open it again; if it keeps failing, restart MeowChan. Technical details are in the tooltip.", "Die Reparaturprüfung konnte nicht abgeschlossen werden. Öffne sie noch einmal; wenn es weiter scheitert, starte MeowChan neu. Technische Details stehen im Tooltip."),
        ("plugins.noArtifact", "A valid build is required to validate and save settings.", "Eine gültige Fassung ist nötig, um Einstellungen zu prüfen und zu speichern."),
        ("plugins.editorConfiguration", "External editor", "Externer Editor"),
        ("plugins.editorHint", "Executable and one argument per line. Supported placeholders: {{file}}, {{line}}, {{column}}. No shell commands. Leave the executable empty to use the default application.", "Programm und ein Argument pro Zeile. Platzhalter: {{file}}, {{line}}, {{column}}. Keine Shellbefehle. Ein leeres Programm verwendet die Standardanwendung."),
        ("plugins.editorExecutable", "Editor executable", "Editorprogramm"),
        ("plugins.editorArguments", "Editor arguments, one per line", "Editorargumente, eines pro Zeile"),
        ("plugins.saveEditor", "Save editor preference", "Editorauswahl speichern"),
        ("plugins.fileMissing", "The source file does not exist.", "Die Quelldatei existiert nicht."),
        ("plugins.editorFailed", "The editor could not be started.", "Der Editor konnte nicht gestartet werden."),
        ("plugins.editorExit", "The editor exited with code {0}.", "Der Editor wurde mit Code {0} beendet."),
        ("plugins.editorFallback", "Editor handoff failed: {0}. Use the default application or open the plugin folder.", "Editorübergabe fehlgeschlagen: {0}. Standardanwendung verwenden oder Pluginordner öffnen."),
        ("plugins.ruleFilter", "Image filter", "Bildfilter"),
        ("plugins.filterInherit", "Inherit parent rule", "Übergeordnete Regel erben"),
        ("plugins.filterDisabled", "No image filter", "Kein Bildfilter"),
        ("plugins.filterPlugin", "Use a plugin", "Plugin verwenden"),
        ("plugins.filterChoice", "Image filter plugin", "Bildfilterplugin"),
        ("plugins.ruleEffect", "Parameters apply to new decisions after saving this rule. Existing captured posts and saved images remain available.", "Parameter wirken nach dem Speichern dieser Regel auf neue Entscheidungen. Erfasste Posts und gespeicherte Bilder bleiben verfügbar."),
        ("plugins.noFilters", "No active image filter plugin is available.", "Kein aktives Bildfilterplugin verfügbar."),
        ("plugins.filterMissing", "Filter {0}/{1} is unavailable. Its parameters remain saved.", "Filter {0}/{1} ist nicht verfügbar. Seine Parameter bleiben gespeichert."),
        ("plugins.filterFormats", "Supported formats: {0}", "Unterstützte Formate: {0}"),
        ("plugins.invalidFilterSettings", "Correct the image filter parameters before saving.", "Bildfilterparameter vor dem Speichern korrigieren."),
        ("plugins.grantScope", "Access for rule {0}: {1}. Choose a source and optionally a board. No archive or write access is granted.", "Zugriff für Regel {0}: {1}. Quelle und optional Board wählen. Es wird kein Archiv- oder Schreibzugriff erteilt."),
        ("plugins.grantSource", "Source ID for access", "Quellen-ID für Zugriff"),
        ("plugins.grantBoard", "Board ID (optional)", "Board-ID (optional)"),
        ("plugins.grantRequired", "Grant required access for this scope", "Benötigten Zugriff für diesen Umfang erteilen"),
        ("plugins.accessGranted", "Required access is granted for this scope.", "Benötigter Zugriff für diesen Umfang ist erteilt."),
        ("plugins.accessMissing", "Required access is missing. This is separate from plugin availability.", "Benötigter Zugriff fehlt. Dies ist unabhängig von der Pluginverfügbarkeit."),
        ("plugins.allBoards", "All boards", "Alle Boards"),
        ("plugins.allRules", "All rules", "Alle Regeln"),
        ("plugins.unresolvedRule", "Unresolved rule ({0})", "Unaufgelöste Regel ({0})"),
        ("plugins.grantSummary", "Source {0}, board {1}, rule {2} — {3}", "Quelle {0}, Board {1}, Regel {2} — {3}"),
        ("plugins.grantOrigin", "Effective grant: source {0}, board {1}, rule {2} — {3}", "Wirksame Freigabe: Quelle {0}, Board {1}, Regel {2} — {3}"),
        ("plugins.revokeGrant", "Revoke this grant", "Diese Freigabe widerrufen"),
        ("plugins.grantSourceRequired", "Choose a source before granting access.", "Vor der Freigabe eine Quelle wählen."),
        ("plugins.manageSource", "Show plugin", "Plugin anzeigen")
    };

    internal static string ApprovalSubmitLabel(int checkedRows) => checkedRows == 1
        ? Texts.T("plugins.approval.submitOne")
        : Texts.T("plugins.approval.submit", checkedRows);

    private static readonly (string PluginId, string RawDescription, string Key)[] KnownDescriptionOverrides =
    {
        ("meowchan.official.danbooru",
            "Official Danbooru and AIBooru sources: typed post search and single-post metadata with original, sample and preview media claims.",
            "plugins.override.danbooru.description"),
        ("meowchan.official.e621",
            "Official e621 and e926 source: typed post search and single-post metadata with original, sample and preview media claims.",
            "plugins.override.e621.description"),
        ("meowchan.official.philomena",
            "Official read-only source for Derpibooru.",
            "plugins.override.philomena.description"),
        ("meowchan.official.moebooru",
            "Experimental official Moebooru family plugin (yande.re, konachan.com): typed post search and single-post metadata with original, sample and preview media claims. Disabled until you enable it.",
            "plugins.override.moebooru.description"),
        ("meowchan.official.gelbooru02",
            "Official sources for Safebooru.org and Gelbooru.com, with DAPI post search, single posts and media claims. Experimental: the DAPI omits file size and tag categories.",
            "plugins.override.gelbooru02.description")
    };

    private static readonly (string PluginId, string InfoKey, string? SourceId, string RawValue, string Key)[] KnownInformationOverrides =
    {
        ("meowchan.official.moebooru", "access", null,
            "Experimental, public read-only access: no account, login or API key is used. Tags are the provider's source tags, never private tags. Ratings, scores, sizes and hashes are provider claims. Original files are acquired by MeowChan's media queue, not by this plugin.",
            "plugins.override.moebooru.info.access"),
        ("meowchan.official.moebooru", "instance-yandere", "yandere",
            "Moebooru instance yande.re, experimental, disabled by default.",
            "plugins.override.moebooru.info.instance-yandere"),
        ("meowchan.official.moebooru", "instance-konachan", "konachan",
            "Moebooru instance konachan.com, experimental, disabled by default.",
            "plugins.override.moebooru.info.instance-konachan"),
        ("meowchan.official.gelbooru02", "safebooruorg.scope", "safebooruorg",
            "MeowChan checks the provider's rating before showing posts or requesting media. A new source of this plugin starts disabled until you enable it.",
            "plugins.override.gelbooru02.info.safebooruorg.scope"),
        ("meowchan.official.gelbooru02", "gelbooru.scope", "gelbooru",
            "Gelbooru has mixed ratings. Use Settings → Sources / Accounts to approve account use for search and single posts. Automatic watchers are not available for this source in 1.2.0. A new source of this plugin starts disabled until you enable it.",
            "plugins.override.gelbooru02.info.gelbooru.scope"),
        ("meowchan.source.bbwchan", "maturity", null,
            "MeowChan · experimental; the .link host is the only configured host.",
            "plugins.override.bbwchan.info.maturity"),
        ("meowchan.source.capybarachan", "maturity", null,
            "MeowChan · experimental; the board menu is not treated as an automatic webring.",
            "plugins.override.capybarachan.info.maturity"),
        ("meowchan.source.sevenchan", "maturity", null,
            "MeowChan · experimental; HTML contract and current availability are not a stability promise.",
            "plugins.override.sevenchan.info.maturity"),
        ("meowchan.source.eightchanmoe", "maturity", null,
            "MeowChan · experimental · not live-verified; live JSON is currently challenge-gated.",
            "plugins.override.eightchanmoe.info.maturity"),
        ("meowchan.source.fchan", "maturity", null,
            "MeowChan · experimental; HTTP-only source.",
            "plugins.override.fchan.info.maturity")
    };

    /// <summary>
    /// Resolves a localized catalog key for a known outdated description of an exact bundled build.
    /// Modified, local or unverified builds always fail closed and retain their own declared description.
    /// </summary>
    internal static bool TryGetKnownDescriptionOverrideKey(PluginDescription? plugin, bool exactBundledBuild, out string key)
    {
        if (exactBundledBuild && plugin is not null)
        {
            foreach (var entry in KnownDescriptionOverrides)
            {
                if (string.Equals(plugin.PluginId, entry.PluginId, StringComparison.Ordinal)
                    && string.Equals(plugin.Description, entry.RawDescription, StringComparison.Ordinal))
                {
                    key = entry.Key;
                    return true;
                }
            }
        }
        key = string.Empty;
        return false;
    }

    internal static bool TryDescribeKnownDescription(PluginDescription? plugin, bool exactBundledBuild, out string description)
    {
        if (TryGetKnownDescriptionOverrideKey(plugin, exactBundledBuild, out string key))
        {
            description = Texts.T(key);
            return true;
        }
        description = string.Empty;
        return false;
    }

    /// <summary>
    /// Resolves a localized catalog key for a known outdated information entry of an exact bundled build.
    /// Modified, local or unverified builds always fail closed and retain their own declared text.
    /// </summary>
    internal static bool TryGetKnownInformationOverrideKey(PluginDescription? plugin, InformationEntry? info, bool exactBundledBuild, out string key)
    {
        if (exactBundledBuild && plugin is not null && info is { Kind: InformationKind.Text })
        {
            foreach (var entry in KnownInformationOverrides)
            {
                if (string.Equals(plugin.PluginId, entry.PluginId, StringComparison.Ordinal)
                    && string.Equals(info.Key, entry.InfoKey, StringComparison.Ordinal)
                    && string.Equals(info.SourceId, entry.SourceId, StringComparison.Ordinal)
                    && string.Equals(info.Value, entry.RawValue, StringComparison.Ordinal))
                {
                    key = entry.Key;
                    return true;
                }
            }
        }
        key = string.Empty;
        return false;
    }

    internal static bool TryDescribeKnownInformation(PluginDescription? plugin, InformationEntry? info, bool exactBundledBuild, out string value)
    {
        if (TryGetKnownInformationOverrideKey(plugin, info, exactBundledBuild, out string key))
        {
            value = Texts.T(key);
            return true;
        }
        value = string.Empty;
        return false;
    }

    /// <summary>
    /// Formats the verbatim raw plugin description and information entries so any overridden or hidden
    /// declaration text remains inspectable in Technical details.
    /// </summary>
    internal static string? FormatOriginalDeclaration(PluginDescription? description)
    {
        if (description is null) return null;
        List<string> lines = new();
        if (!string.IsNullOrWhiteSpace(description.Description))
            lines.Add(Texts.T("plugins.detail.originalDescription") + ": " + description.Description);
        if (description.Information is { Count: > 0 } information)
        {
            foreach (InformationEntry info in information)
            {
                string value = info.Kind == InformationKind.List
                    ? string.Join(", ", info.Items ?? Array.Empty<string>())
                    : info.Value ?? string.Empty;
                if (string.IsNullOrWhiteSpace(value)) continue;
                string header = string.IsNullOrWhiteSpace(info.SourceId)
                    ? info.Label
                    : info.Label + " (" + info.SourceId + ")";
                lines.Add(Texts.T("plugins.detail.originalInformation") + " [" + info.Key + "] " + header + ": " + value);
            }
        }
        return lines.Count == 0 ? null : string.Join(Environment.NewLine, lines);
    }
}
