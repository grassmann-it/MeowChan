namespace MeowChan.Desktop.Localization;

internal static class SourceOnboardingCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("setup.sources.heading", "Bundled sources", "Quellen"),
        ("setup.sources.enableRegular", "Enable regular sources", "Reguläre Quellen aktivieren"),
        ("setup.sources.skip", "Skip sources", "Quellen überspringen"),
        ("setup.sources.customize", "Choose sources", "Quellen auswählen"),
        ("setup.sources.explicitWarning", "Booru sources may contain explicit content. You can change the content limit under Booru → Content rules.", "Booru-Quellen können explizite Inhalte enthalten. Die Inhaltsgrenze kannst du unter Booru → Inhaltsregeln ändern."),
        ("setup.sources.gelbooruAccount", "Gelbooru.com requires an API key and a numeric user ID.", "Gelbooru.com benötigt einen API-Schlüssel und eine numerische Benutzer-ID."),
        ("setup.sources.openContentSettings", "Open content settings", "Inhaltseinstellungen öffnen"),
        ("setup.sources.chanGroup", "Imageboard sources", "Chan-Quellen"),
        ("setup.sources.booruGroup", "Booru sources", "Booru-Quellen"),
        ("setup.sources.laterHint", "You can change active sources anytime later under Plugins → Sources.", "Aktive Quellen kannst du später jederzeit unter Plugins → Quellen ändern."),
        ("setup.sources.toggleHint", "Enable or disable {0} for this profile.", "{0} für dieses Profil aktivieren oder deaktivieren."),
        ("downloads.disabledSource.hint", "{0} is disabled — enable to add this URL.", "{0} ist deaktiviert – zum Übernehmen aktivieren."),
        ("downloads.disabledSource.enable", "Enable", "Aktivieren"),
        ("downloads.disabledSource.enabling", "Enabling…", "Wird aktiviert…"),
        ("downloads.disabledSource.enableNamed", "Enable {0} and add URL", "{0} aktivieren und URL übernehmen"),
        ("downloads.disabledSource.enableTip", "Enables {0} and immediately applies the entered URL.", "Aktiviert {0} und übernimmt die eingegebene URL direkt."),
        ("booru.disabledSource.banner", "{0} is disabled. You can enable this source here.", "{0} ist deaktiviert. Du kannst diese Quelle hier aktivieren."),
        ("booru.disabledSource.enable", "Enable", "Aktivieren"),
        ("booru.disabledSource.enabling", "Enabling…", "Wird aktiviert…"),
        ("booru.disabledSource.enableNamed", "Enable {0}", "{0} aktivieren"),
        ("booru.disabledSource.enableTip", "Enables {0} right here without switching to the Plugins page.", "Aktiviert {0} direkt hier, ohne auf die Pluginseite zu wechseln."),
        ("booru.disabledSource.pickerTip", "{0} is disabled. Select it to enable it directly in this tab.", "{0} ist deaktiviert. Wähle die Quelle aus, um sie direkt in diesem Tab zu aktivieren."),
        ("booru.disabledSource.accountSeparate", "Account credentials remain separate under Settings → Sources / Accounts.", "Zugangsdaten bleiben separat unter Einstellungen → Quellen / Konten."),
        ("booru.startingSource.state", "Starting…", "Wird gestartet…"),
        ("booru.startingSource.banner", "{0} is starting…", "{0} wird gestartet…"),
        ("reader.link.openInBooru", "Open in Booru ({0})", "In Booru öffnen ({0})"),
        ("reader.link.openInBooruDisabled", "Open in Booru ({0} — disabled)", "In Booru öffnen ({0} – deaktiviert)"),
        ("sources.inline.unavailable", "This source plugin is currently unavailable.", "Dieses Quell-Plugin ist derzeit nicht verfügbar."),
        ("sources.inline.needsRestart", "Enabled for next start; restart MeowChan to activate this plugin.", "Für den nächsten Start aktiviert; starte MeowChan neu, um dieses Plugin zu aktivieren."),
        ("sources.inline.needsRepair", "This plugin requires a repair review on the Plugins page before it can run.", "Dieses Plugin erfordert zuerst eine Reparaturprüfung auf der Pluginseite."),
        ("sources.inline.failed", "Could not change the source state: {0}", "Quellenstatus konnte nicht geändert werden: {0}")
    };
}
