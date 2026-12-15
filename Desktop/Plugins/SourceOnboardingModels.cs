using MeowChan.Desktop.Booru;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop;

internal enum BundledSourceKind { Chan, Booru }

/// <summary>One bundled Chan or Booru source offered during first-run / new-profile onboarding.</summary>
internal sealed record BundledSourceInfo(
    string PluginId,
    string SourceId,
    string DisplayName,
    BundledSourceKind Kind,
    bool IsEnabledNow,
    bool HasSiteSwitch,
    bool IsExperimental = false,
    bool RequiresAccount = false)
{
    internal bool CanEnableInBulk => !IsExperimental && !RequiresAccount;
}

/// <summary>The user's chosen on/off state for one bundled source during onboarding.</summary>
internal sealed record FirstRunSourceChoice(string PluginId, string SourceId, bool Enabled);

/// <summary>Passive match of a user-entered URL to a known, installed-but-disabled Chan or Booru source.</summary>
internal sealed record DisabledSourceMatch(
    string PluginId,
    string SourceId,
    string DisplayName,
    bool IsBooru,
    bool IsExperimental,
    string MatchedUrl,
    BooruSourceAddress? BooruAddress = null)
{
    internal string? CanonicalUrl { get; init; }
    internal string? Board { get; init; }
}

/// <summary>Outcome of the shared source activation path used by Plugins, Setup, Downloads intake and Booru workbench.</summary>
internal sealed record SourceToggleResult(
    bool Succeeded,
    string? ErrorMessage = null,
    bool NeedsRestart = false,
    bool NeedsRepairReview = false,
    long? ProfileRevision = null);

internal enum BooruInactiveSourceState { Disabled, Starting, Unavailable }

/// <summary>An installed Booru workbench source that can be shown and enabled inline in the Booru workbench.</summary>
internal sealed record BooruDisabledSourceInfo(
    SourceDescription Source,
    string? PluginId,
    bool RequiresAccount = false,
    BooruInactiveSourceState State = BooruInactiveSourceState.Disabled)
{
    internal bool IsDisabled => State == BooruInactiveSourceState.Disabled;

    // The host rebuilds this wrapper for each lookup, but the binding owns its source description.
    internal bool Matches(BooruDisabledSourceInfo? current) =>
        current is not null && PluginId == current.PluginId && ReferenceEquals(Source, current.Source);
}
