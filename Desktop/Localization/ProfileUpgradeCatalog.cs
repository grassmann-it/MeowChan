namespace MeowChan.Desktop.Localization;

internal static class ProfileUpgradeCatalog
{
    internal static string Title => Texts.T("profile.upgrade.title");
    internal static string Return(string savedAt, string directory) => Texts.T("profile.upgrade.return", savedAt, directory);
    internal static string Restore => Texts.T("profile.upgrade.restore");
    internal static string Failed => Texts.T("profile.upgrade.restoreFailed");
    internal static string SourceChangedTitle => Texts.T("profile.upgrade.sourceChangedTitle");
    internal static string SourceChangedMessage => Texts.T("profile.upgrade.sourceChangedMessage");
    internal static string ShowBackup => Texts.T("profile.upgrade.showBackup");
    internal static string Continue => Texts.T("profile.upgrade.continue");

    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("profile.upgrade.title", "Return to MeowChan 1.1.3", "Zu MeowChan 1.1.3 zurückkehren"),
        ("profile.upgrade.return", "Restore the snapshot from {0} into a new folder, then open that folder with MeowChan 1.1.3. Changes made in 1.2.0 stay in its profile.\n\nSnapshot folder\n{1}", "Stelle die Sicherung vom {0} in einem neuen Ordner wieder her. Öffne diesen Ordner danach mit MeowChan 1.1.3. Änderungen aus 1.2.0 bleiben im Profil dieser Version.\n\nSicherungsordner\n{1}"),
        ("profile.upgrade.restore", "Restore a copy…", "Kopie wiederherstellen…"),
        ("profile.upgrade.restoreFailed", "Profile restore failed", "Profil konnte nicht wiederhergestellt werden"),
        ("profile.upgrade.sourceChangedTitle", "Previous profile folder", "Bisheriger Profilordner"),
        ("profile.upgrade.sourceChangedMessage", "The MeowChan 1.1.3 profile folder is missing, inaccessible, or has changed. You can continue with your 1.2.0 profile or view the backup for returning to 1.1.3.", "Der Profilordner von MeowChan 1.1.3 fehlt, ist nicht zugänglich oder hat sich geändert. Du kannst mit deinem Profil in 1.2.0 weiterarbeiten oder die Sicherung für die Rückkehr zu 1.1.3 ansehen."),
        ("profile.upgrade.showBackup", "View backup", "Sicherung anzeigen"),
        ("profile.upgrade.continue", "Continue", "Weiterarbeiten"),
    };
}
