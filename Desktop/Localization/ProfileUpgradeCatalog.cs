namespace MeowChan.Desktop.Localization;

internal static class ProfileUpgradeCatalog
{
    internal static string Title => Texts.T("profile.upgrade.title");
    internal static string Return(string savedAt, string directory, bool hasBooruTabs)
    {
        string message = Texts.T("profile.upgrade.return", savedAt, directory);
        return hasBooruTabs ? message + "\n\n" + Texts.T("profile.upgrade.returnBooruTabs") : message;
    }
    internal static string Restore => Texts.T("profile.upgrade.restore");
    internal static string Failed => Texts.T("profile.upgrade.restoreFailed");
    internal static string SourceChangedTitle => Texts.T("profile.upgrade.sourceChangedTitle");
    internal static string SourceChangedMessage => Texts.T("profile.upgrade.sourceChangedMessage");
    internal static string ShowBackup => Texts.T("profile.upgrade.showBackup");
    internal static string Continue => Texts.T("profile.upgrade.continue");
    internal static string MigratingTitle => Texts.T("profile.upgrade.migratingTitle");
    internal static string MigratingStatus => Texts.T("profile.upgrade.migratingStatus");
    internal static string MigratedTitle => Texts.T("profile.upgrade.migratedTitle");
    internal static string MigratedMessage => Texts.T("profile.upgrade.migratedMessage");
    internal static string ReturnShort => Texts.T("profile.upgrade.returnShort");
    internal static string UpgradeTitle => Texts.T("profile.upgrade.startupTitle");
    internal static string MediaLinksSkipped(int count) => Texts.Count("profile.upgrade.mediaLinksSkipped", count);
    internal static string LinkedProfileEntry(string path) => Texts.T("profile.upgrade.linkedProfileEntry", path);
    internal static string DownloadRootUnavailable(string path) => Texts.T("profile.upgrade.downloadRootUnavailable", path);

    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("profile.upgrade.title", "Return to MeowChan 1.1.3", "Zu MeowChan 1.1.3 zurückkehren"),
        ("profile.upgrade.return", "Restore the snapshot from {0} into a new folder, then open that folder with MeowChan 1.1.3. Changes made in 1.2.0 stay in its profile.\n\nSnapshot folder\n{1}", "Stelle die Sicherung vom {0} in einem neuen Ordner wieder her. Öffne diesen Ordner danach mit MeowChan 1.1.3. Änderungen aus 1.2.0 bleiben im Profil dieser Version.\n\nSicherungsordner\n{1}"),
        ("profile.upgrade.returnBooruTabs", "The restored Booru tabs require MeowChan 1.2.0. To reopen the original tabs in 1.1.3, use the original profile or a separate 1.1.3 backup.", "Die wiederhergestellten Booru-Tabs benötigen MeowChan 1.2.0. Verwende für die ursprünglichen Tabs in 1.1.3 das bisherige Profil oder eine separate Sicherung aus 1.1.3."),
        ("profile.upgrade.restore", "Restore a copy…", "Kopie wiederherstellen…"),
        ("profile.upgrade.restoreFailed", "Profile restore failed", "Profil konnte nicht wiederhergestellt werden"),
        ("profile.upgrade.sourceChangedTitle", "Previous profile folder", "Bisheriger Profilordner"),
        ("profile.upgrade.sourceChangedMessage", "The MeowChan 1.1.3 profile folder is missing, inaccessible, or has changed. You can continue with your 1.2.0 profile or view the backup for returning to 1.1.3.", "Der Profilordner von MeowChan 1.1.3 fehlt, ist nicht zugänglich oder hat sich geändert. Du kannst mit deinem Profil in 1.2.0 weiterarbeiten oder die Sicherung für die Rückkehr zu 1.1.3 ansehen."),
        ("profile.upgrade.showBackup", "View backup", "Sicherung anzeigen"),
        ("profile.upgrade.continue", "Continue", "Weiterarbeiten"),
        ("profile.upgrade.migratingTitle", "Migrating to MeowChan 1.2.0…", "Migration auf MeowChan 1.2.0…"),
        ("profile.upgrade.migratingStatus", "Migrating your profile to MeowChan 1.2.0. Downloaded media stays in place…", "Profil wird auf MeowChan 1.2.0 migriert. Heruntergeladene Medien bleiben unverändert…"),
        ("profile.upgrade.migratedTitle", "Migrated to MeowChan 1.2.0", "Auf MeowChan 1.2.0 migriert"),
        ("profile.upgrade.migratedMessage", "Do not delete the old 1.1.3 profile folder. MeowChan may still use media stored there. Find the backup in Settings → Profile backups.", "Lösche den alten 1.1.3-Profilordner nicht. MeowChan kann weiterhin Medien daraus verwenden. Die Sicherung findest du unter Einstellungen → Profilsicherungen."),
        ("profile.upgrade.returnShort", "Return to 1.1.3…", "Zu 1.1.3 zurückkehren…"),
        ("profile.upgrade.startupTitle", "Profile upgrade", "Profil-Upgrade"),
        ("profile.upgrade.mediaLinksSkipped", "{0} linked entries were left unchanged.", "{0} verknüpfte Einträge wurden unverändert gelassen."),
        ("profile.upgrade.mediaLinksSkipped.one", "{0} linked entry was left unchanged.", "{0} verknüpfter Eintrag wurde unverändert gelassen."),
        ("profile.upgrade.linkedProfileEntry", "The profile contains a symbolic link or junction at “{0}”. Move the link outside the profile folder, then restart MeowChan. The profile is unchanged.", "Das Profil enthält unter „{0}“ einen symbolischen Link oder eine Verzeichnisverknüpfung. Verschiebe die Verknüpfung aus dem Profilordner und starte MeowChan neu. Das Profil ist unverändert."),
        ("profile.upgrade.downloadRootUnavailable", "The linked download folder “{0}” is unavailable. Reconnect its drive or fix the link, then restart MeowChan to retry the upgrade.", "Der verknüpfte Downloadordner „{0}“ ist nicht erreichbar. Schließe das Laufwerk wieder an oder korrigiere die Verknüpfung. Starte MeowChan danach neu, um das Upgrade erneut zu versuchen."),
    };
}
