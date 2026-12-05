namespace MeowChan.PluginHost.Configuration;

/// <summary>
/// The startup activation problems that only an explicit review of the bundled build can resolve (the
/// "Review bundled repairs" dialog). Restarting does not help: the plugin stays inactive, and every source it owns
/// stays unavailable, until that review is confirmed. One place, so the store, the source adapters and the plugin
/// pages agree on the same exact problem texts.
/// </summary>
public static class PluginActivationProblems
{
    internal const string InstalledBuildChanged = "Installed plugin build changed. Select the new build in Plugins to use it after restart.";
    internal const string RepairConfirmed = "Confirmed bundled repair saved for next start; original selection and rollback retained.";
    internal const string PermissionsReconfirmed = "Bundled permissions explicitly reconfirmed for this exact build at next start; original state retained.";
    internal const string ChangeReviewed = "Changed plugin and settings explicitly reviewed for next start; original state retained.";
    public const string ConfirmedTargetChanged = "Confirmed bundled target changed or disappeared; review repair again.";
    public const string NoDeliveredProvenance = "Bundled target has no matching delivered provenance; review is required.";
    public const string NoTrustedBasis = "Bundled replacement has no unambiguous trusted pre-replacement basis; review is required.";
    public const string ExecutableChanged = "Bundled executable changed; explicit repair review is required.";
    public const string InheritedGrantsBlocked = "Bundled replacement is blocked: existing grants cannot be inherited.";

    /// <summary>An automatic bundled family update was refused because the retained original new-selection backup it
    /// would bind could not be verified. The backup files stay exactly as found; the other plugins start normally.</summary>
    public const string ReselectionBackupUnverified = "Bundled family update is blocked: the retained original new-selection backup could not be verified. The backup files were kept unchanged.";

    /// <summary>Not a problem and never a repair-review state: the one-start note after a pinned bundled release was
    /// updated in place to the current build of the same version (#130). The plugin runs; the next start clears it.</summary>
    public const string PinnedReleaseUpdatedInPlace = "Pinned release updated in place to the current bundled build of the same version; the previous build is kept for rollback.";

    private static readonly string[] RepairReview =
        [ConfirmedTargetChanged, NoDeliveredProvenance, NoTrustedBasis, ExecutableChanged, InheritedGrantsBlocked];

    /// <summary>True when the plugin waits for an explicit bundled repair review before it can run again.</summary>
    public static bool RequiresRepairReview(string? problem) =>
        problem is not null && Array.IndexOf(RepairReview, problem) >= 0;
}
