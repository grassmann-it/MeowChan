using System.Collections.Generic;
using System.Linq;

namespace MeowChan.Desktop;

/// <summary>Snapshot of shell state used to decide whether workspace pages may be selected.</summary>
internal readonly record struct ShellNavigationContext(
    bool IsClosing,
    bool ApplyingPreferences,
    bool WorkspaceCommandBusy,
    bool HasBlockingProfileDecision,
    DesktopSessionState SessionState,
    bool RestoreCompleted,
    bool CanOpenBooru,
    bool LargeReaderOpen,
    bool GalleryOpen);

/// <summary>
/// Single source of truth for workspace page selection across the footer, More menu, shortcuts,
/// command palette, tray, macOS menu, header links and initial page restoration.
/// Selecting a page never grants write or service authority; each page and service enforces its own gate.
/// </summary>
internal static class StartupPageAdmission
{
    internal static bool CanNavigateShell(ShellNavigationContext context) =>
        !context.IsClosing
        && !context.ApplyingPreferences
        && !context.WorkspaceCommandBusy
        && !context.HasBlockingProfileDecision
        && context.SessionState is not (DesktopSessionState.Stopping or DesktopSessionState.Stopped);

    internal static bool CanSelectPage(MainWindow.WorkspacePage page, ShellNavigationContext context)
    {
        if (!CanNavigateShell(context)) return false;
        if (context.SessionState == DesktopSessionState.RecoveryFailed)
            return page == MainWindow.WorkspacePage.Status;
        if (context.SessionState is DesktopSessionState.Starting or DesktopSessionState.Ready || context.RestoreCompleted)
        {
            if (page == MainWindow.WorkspacePage.Booru) return context.CanOpenBooru;
            return true;
        }
        return false;
    }

    /// <summary>Footer and More entries for Tagging also respect an active reader or gallery overlay.</summary>
    internal static bool CanSelectTaggingSurface(ShellNavigationContext context) =>
        CanSelectPage(MainWindow.WorkspacePage.Tagging, context) && !context.LargeReaderOpen && !context.GalleryOpen;

    /// <summary>The footer More button stays enabled whenever at least one visible overflow destination is selectable.</summary>
    internal static bool CanOpenToolsMenu(ShellNavigationContext context, IEnumerable<MainWindow.WorkspacePage> overflowPages) =>
        overflowPages.Any(page => page == MainWindow.WorkspacePage.Tagging
            ? CanSelectTaggingSurface(context)
            : CanSelectPage(page, context));

    /// <summary>
    /// Pages whose real control depends on Ready services or the live plugin inventory mount a lightweight,
    /// content-neutral placeholder shell until their milestone arrives.
    /// </summary>
    internal static bool UsesStartupPlaceholder(
        MainWindow.WorkspacePage page,
        StartupCapabilities capabilities,
        bool hasLiveBooruWorkbench) => page switch
    {
        MainWindow.WorkspacePage.Media => !capabilities.SessionReady,
        MainWindow.WorkspacePage.Tagging => !capabilities.SessionReady,
        MainWindow.WorkspacePage.Booru => !hasLiveBooruWorkbench,
        MainWindow.WorkspacePage.Sources => !capabilities.SessionReady && !capabilities.PluginsReady && !capabilities.ChanSourcesRead,
        MainWindow.WorkspacePage.Rules => !capabilities.SessionReady && !capabilities.RulesReadable && !capabilities.RulesReadFailed,
        _ => false
    };

    /// <summary>
    /// Resolves the initial workspace page from <see cref="Config.LastWorkspacePage"/>.
    /// Booru is only restored when both <see cref="Config.ShowBooruTools"/> and
    /// <see cref="Config.RestoreBooruSearchTabs"/> are active and Booru is admissible.
    /// </summary>
    internal static MainWindow.WorkspacePage ResolveInitialPage(
        string? storedLastWorkspacePage,
        bool showBooruTools,
        bool restoreBooruSearchTabs,
        bool canOpenBooru,
        bool openMediaFolderOverride)
    {
        if (openMediaFolderOverride) return MainWindow.WorkspacePage.Downloads;
        return Config.NormalizeLastWorkspacePage(storedLastWorkspacePage) switch
        {
            Config.LastWorkspacePageArchive => MainWindow.WorkspacePage.Archive,
            Config.LastWorkspacePageMedia => MainWindow.WorkspacePage.Media,
            Config.LastWorkspacePageTagging => MainWindow.WorkspacePage.Tagging,
            Config.LastWorkspacePageBooru => showBooruTools && restoreBooruSearchTabs && canOpenBooru
                ? MainWindow.WorkspacePage.Booru
                : MainWindow.WorkspacePage.Downloads,
            Config.LastWorkspacePageRules => MainWindow.WorkspacePage.Rules,
            Config.LastWorkspacePageSources => MainWindow.WorkspacePage.Sources,
            Config.LastWorkspacePageStatus => MainWindow.WorkspacePage.Status,
            Config.LastWorkspacePageSettings => MainWindow.WorkspacePage.Settings,
            _ => MainWindow.WorkspacePage.Downloads
        };
    }

    internal static string ToStoredPageKey(MainWindow.WorkspacePage page) => page switch
    {
        MainWindow.WorkspacePage.Archive => Config.LastWorkspacePageArchive,
        MainWindow.WorkspacePage.Media => Config.LastWorkspacePageMedia,
        MainWindow.WorkspacePage.Tagging => Config.LastWorkspacePageTagging,
        MainWindow.WorkspacePage.Booru => Config.LastWorkspacePageBooru,
        MainWindow.WorkspacePage.Rules => Config.LastWorkspacePageRules,
        MainWindow.WorkspacePage.Sources => Config.LastWorkspacePageSources,
        MainWindow.WorkspacePage.Status => Config.LastWorkspacePageStatus,
        MainWindow.WorkspacePage.Settings => Config.LastWorkspacePageSettings,
        _ => Config.LastWorkspacePageDownloads
    };
}
