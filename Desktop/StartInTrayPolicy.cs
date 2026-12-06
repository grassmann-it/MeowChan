namespace MeowChan.Desktop;

internal static class StartInTrayPolicy
{
    internal static bool ShouldStartInTray(bool configStartInTray, bool commandLineMinimized,
        bool temporaryFolderSession, bool hasBlockingStartupDialog, bool trayIconAvailable) =>
        (configStartInTray || commandLineMinimized)
        && !temporaryFolderSession
        && !hasBlockingStartupDialog
        && trayIconAvailable;
}
