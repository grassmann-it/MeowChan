namespace MeowChan.Desktop;

/// <summary>
/// Read-only startup milestones published by the shell to workspace pages and startup placeholders.
/// Capabilities describe what has become readable or ready; they never grant write authority on their own.
/// </summary>
internal sealed record StartupCapabilities(
    bool CatalogReadable,
    bool RulesReadable,
    bool PluginsReady,
    bool SessionReady,
    bool RecoveryFailed,
    bool ChanSourcesRead = false,
    bool RulesReadFailed = false)
{
    internal static readonly StartupCapabilities Initial = new(false, false, false, false, false);
}

/// <summary>
/// Optional receiver for workspace pages and placeholders that observe finer-grained startup milestones
/// alongside the existing <c>IsAvailable</c> property.
/// </summary>
internal interface IStartupCapabilityObserver
{
    void UpdateStartupCapabilities(StartupCapabilities capabilities);
}
