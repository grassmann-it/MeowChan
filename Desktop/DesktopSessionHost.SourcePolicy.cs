using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.Persistence;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Configuration;
using Serilog;

namespace MeowChan.Desktop;

internal sealed partial class DesktopSessionHost
{
    private readonly object _sourcePolicySync = new();
    private bool _sourceMediaPoliciesRetired;
    private readonly Dictionary<string, SourceMediaIntegrityPolicyService> _sourceMediaPolicies = new(StringComparer.Ordinal);

    internal SourceMediaIntegrityPolicyService GetOrCreateSourceMediaIntegrityPolicy(string pluginOwnerId, string sourceId)
    {
        string key = SourceMediaIntegrityPermission.CreateKey(pluginOwnerId, sourceId);
        lock (_sourcePolicySync)
        {
            if (!_sourceMediaPolicies.TryGetValue(key, out SourceMediaIntegrityPolicyService? policy))
            {
                Config.SourceMediaIntegrityPermissions.TryGetValue(key, out SourceMediaIntegrityPermission? saved);
                // A persisted unknown/hand-edited grant cannot relax a strict new source.
                if (ExperimentalSourceActivationPolicy.IsStrictExperimentalSource(pluginOwnerId, sourceId)) saved = null;
                policy = new SourceMediaIntegrityPolicyService(_profileLease.ProfileDirectory, pluginOwnerId, sourceId, saved);
                if (_sourceMediaPoliciesRetired) policy.Retire();
                _sourceMediaPolicies.Add(key, policy);
            }
            return policy;
        }
    }

    internal IReadOnlyList<SourceMediaIntegrityPolicyView> GetSourceMediaIntegrityPolicies()
    {
        IReadOnlyList<SourceMediaIntegrityPolicyView> live = Projection.SourcePolicies;
        return live.Count > 0 || State == DesktopSessionState.Ready ? live : Volatile.Read(ref _earlySourcePolicies);
    }

    private IReadOnlyList<SourceMediaIntegrityPolicyView> CaptureSourceMediaIntegrityPolicies()
    {
        PluginSourcePolicyAuthority[] authorities = Plugins?.GetSourceMediaIntegrityAuthorities().ToArray() ?? [];
        return Array.AsReadOnly(authorities.Select(authority =>
            GetOrCreateSourceMediaIntegrityPolicy(authority.PluginOwnerId, authority.SourceId).GetView(authority.Maturity, authority.Classification)).ToArray());
    }

    internal Task SetSourceMediaIntegrityPermissionAsync(string pluginOwnerId, string sourceId, bool allow, long expectedRevision)
        => RunInteractiveWithAdmissionAsync(nameof(SetSourceMediaIntegrityPermissionAsync), pluginOwnerId + "/" + sourceId, admission => SetSourceMediaIntegrityPermissionAdmittedCoreAsync(pluginOwnerId, sourceId, allow, expectedRevision, admission));

    private async Task SetSourceMediaIntegrityPermissionAdmittedCoreAsync(string pluginOwnerId, string sourceId, bool allow, long expectedRevision, ProfileAdmissionToken admission)
    {
        await _commands.WaitAsync().ConfigureAwait(false);
        try
        {
            EnsureReady();
            await SetSourceMediaIntegrityPermissionCoreAsync(pluginOwnerId, sourceId, allow, expectedRevision, admission).ConfigureAwait(false);
        }
        finally { _commands.Release(); }
        SignalChanged();
    }

    // Caller already holds _commands. Keep the existing authority and persistence path.
    private Task SetSourceMediaIntegrityPermissionCoreAsync(string pluginOwnerId, string sourceId, bool allow, long expectedRevision, ProfileAdmissionToken admission)
    {
        if (allow && ExperimentalSourceActivationPolicy.IsStrictExperimentalSource(pluginOwnerId, sourceId))
            throw new InvalidOperationException("This experimental source retains strict provider-integrity checks.");
        SourceMediaIntegrityPolicyService policy = GetOrCreateSourceMediaIntegrityPolicy(pluginOwnerId, sourceId);
        return policy.SetPermissionAsync(allow, expectedRevision, permission =>
        {
            Config candidate = Config.Clone();
            candidate.SourceMediaIntegrityPermissions[SourceMediaIntegrityPermission.CreateKey(pluginOwnerId, sourceId)] = permission;
            candidate.Validate();
            candidate.SaveConfigAdmitted(_profileLease.ProfileDirectory, admission);
            PublishConfig(candidate);
        });
    }

    /// <summary>The own switch of a family site, or null for a source without one (or before the session is ready).</summary>
    internal bool? GetSourceSiteEnabled(string pluginOwnerId, string sourceId) =>
        Plugins?.BooruSiteEnabled(pluginOwnerId, sourceId) ?? GetChanSiteEnabled(pluginOwnerId, sourceId);

    internal bool IsBooruSourceActive(string pluginId, string sourceId)
    {
        lock (_booruSync)
            return _booruCompositions.TryGetValue(sourceId, out var composition)
                && composition.IsAvailable && composition.Services.PluginId == pluginId;
    }

    internal bool? GetChanSiteEnabled(string pluginOwnerId, string sourceId) => Plugins?.ChanSiteEnabled(pluginOwnerId, sourceId);

    /// <summary>Turns one site of an engine-family chan plugin on or off (the plugin stays the master switch).</summary>
    internal Task<bool> SetChanSiteEnabledAsync(string sourceId, bool enabled)
        => RunInteractiveAsync(nameof(SetChanSiteEnabledAsync), sourceId,
            () => SetSourceSiteEnabledAdmittedCoreAsync(plugins => plugins.SetChanSiteEnabled(sourceId, enabled)));

    internal Task<bool> SetSourceSiteEnabledAsync(string sourceId, bool enabled)
        => RunInteractiveAsync(nameof(SetSourceSiteEnabledAsync), sourceId,
            () => SetSourceSiteEnabledAdmittedCoreAsync(plugins =>
                plugins.SetBooruSiteEnabled(sourceId, enabled) || plugins.SetChanSiteEnabled(sourceId, enabled)));

    private async Task<bool> SetSourceSiteEnabledAdmittedCoreAsync(Func<PluginSession, bool> setEnabled)
    {
        bool changed;
        await _commands.WaitAsync().ConfigureAwait(false);
        try
        {
            EnsureReady();
            Plugins!.EnsureLiveInventoryReady("sources.setSiteEnabled");
            changed = setEnabled(Plugins!);
        }
        finally { _commands.Release(); }
        SignalChanged();
        return changed;
    }

    internal IReadOnlyList<BundledSourceInfo> GetBundledSources() =>
        Plugins?.GetBundledSources() ?? Array.Empty<BundledSourceInfo>();

    internal DisabledSourceMatch? FindDisabledSourceForUrl(string? url) =>
        Plugins?.FindDisabledSourceForUrl(url);

    internal MeowChan.Desktop.Booru.BooruSourceAddress? TryParseInstalledBooruAddress(string? url) =>
        Plugins?.TryParseInstalledBooruAddress(url);

    /// <summary>
    /// Changes a source's site switch and, when needed, its master plugin switch. Experimental URL admission
    /// uses the same switches after explicit confirmation.
    /// </summary>
    internal Task<SourceToggleResult> SetSourceEnabledAsync(string pluginId, string sourceId, bool enabled,
        CancellationToken cancellationToken = default) => SetSourceEnabledCoreAsync(pluginId, sourceId, enabled, null, cancellationToken);

    internal Task<SourceToggleResult> SetSourceEnabledAtRevisionAsync(string pluginId, string sourceId, bool enabled,
        long revision, CancellationToken cancellationToken) => SetSourceEnabledCoreAsync(pluginId, sourceId, enabled, revision, cancellationToken);

    private async Task<SourceToggleResult> SetSourceEnabledCoreAsync(string pluginId, string sourceId, bool enabled,
        long? expectedRevision, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        return await RunInteractiveAsync(nameof(SetSourceEnabledAsync), pluginId + "/" + sourceId, async () =>
        {
            SourceToggleResult result;
            await _commands.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                EnsureReady();
                if (Plugins is not { } plugins)
                    return new SourceToggleResult(false, Texts.T("sources.inline.unavailable"));
                result = await ApplySourceToggleCoreAsync(plugins, pluginId, sourceId, enabled, _logger, cancellationToken, expectedRevision).ConfigureAwait(false);
            }
            finally { _commands.Release(); }
            SignalChanged();
            if (result.Succeeded && enabled && Plugins?.BooruSources.ContainsKey(sourceId) == true
                && !await WaitForBooruSourceAvailableAsync(sourceId, TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false))
                return result with { Succeeded = false, ErrorMessage = Texts.T("sources.inline.unavailable") };
            return result;
        }).ConfigureAwait(false);
    }

    // Caller holds _commands. Shared by SetSourceEnabledAsync and CompleteFirstRunSetupAdmittedCoreAsync.
    internal static async Task<SourceToggleResult> ApplySourceToggleCoreAsync(PluginSession plugins, string pluginId, string sourceId,
        bool enabled, ILogger logger, CancellationToken cancellationToken, long? expectedRevision = null)
    {
        try
        {
            plugins.EnsureLiveInventoryReady("sources.toggle");
            PluginProfileSnapshot profile = await plugins.ProfileStore.ReadAsync(cancellationToken).ConfigureAwait(false);
            if (expectedRevision is { } revision && profile.Revision != revision)
                throw new PluginProfileConflictException(revision, profile.Revision);
            PluginActivationSnapshot? activation = profile.Plugins.FirstOrDefault(plugin => plugin.PluginId == pluginId);
            if (activation is null)
                return new SourceToggleResult(false, Texts.T("sources.inline.unavailable"));

            if (enabled && activation.Active is null)
            {
                var repairs = await plugins.ProfileStore.PreviewBundledRepairsAsync(cancellationToken).ConfigureAwait(false);
                if (repairs.ProfileRevision != profile.Revision)
                    throw new PluginProfileConflictException(profile.Revision, repairs.ProfileRevision);
                if (BundledChangeOffer.Find(repairs, profile.Revision, activation) is not null)
                    return new SourceToggleResult(false, Texts.T("plugins.step.next.review", Texts.T("plugins.repair.review")),
                        NeedsRepairReview: true, ProfileRevision: profile.Revision);
                // A restart cannot replace an absent anchor with an unreviewable family expansion.
                if (activation.Pending is null &&
                    activation.Candidates.Any(candidate => candidate.CandidateId == activation.StartupCandidateId && !candidate.IsPresent) &&
                    activation.LastGood?.Description.Sources.Any(source =>
                        BundledFamilyExpansion.IsKnownAddition(pluginId, source.SourceId)) != true &&
                    !repairs.Rows.Any(row => row.PluginId == pluginId && (row.CanConfirm || row.CanReauthorize)) &&
                    activation.Candidates.Any(candidate => candidate.IsPresent && candidate.Description?.Sources.Any(source =>
                        BundledFamilyExpansion.IsKnownAddition(pluginId, source.SourceId)) == true))
                    return new SourceToggleResult(false, Texts.T("sources.inline.unavailable"), ProfileRevision: profile.Revision);
            }

            long savedRevision = await plugins.SetSourceSwitchesAsync(pluginId, sourceId, enabled, activation.Enabled, profile.Revision,
                cancellationToken).ConfigureAwait(false);
            if (enabled && activation.Active is null)
            {
                if (PluginActivationProblems.RequiresRepairReview(activation.Problem))
                    return new SourceToggleResult(false, Texts.T("sources.inline.needsRepair"), NeedsRepairReview: true, ProfileRevision: savedRevision);
                return new SourceToggleResult(false, Texts.T("sources.inline.needsRestart"), NeedsRestart: true, ProfileRevision: savedRevision);
            }
            return new SourceToggleResult(true, ProfileRevision: savedRevision);
        }
        catch (PluginInventoryNotReadyException error)
        {
            logger.Warning(error, "Rejected source {Source} ({Plugin}) toggle before live plugin inventory was ready.", sourceId, pluginId);
            return new SourceToggleResult(false, RulesPluginsEarlyCatalog.T(error.ReasonKey));
        }
        catch (Exception error) when ((error is not PluginProfileConflictException || expectedRevision == null)
            && error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            logger.Warning(error, "Could not change source {Source} ({Plugin}) enabled state to {Enabled}.", sourceId, pluginId, enabled);
            return new SourceToggleResult(false, Texts.T("sources.inline.failed", error.Message));
        }
    }

    internal void RetireSourceMediaIntegrityPolicies()
    {
        SourceMediaIntegrityPolicyService[] policies;
        lock (_sourcePolicySync)
        {
            _sourceMediaPoliciesRetired = true;
            policies = _sourceMediaPolicies.Values.ToArray();
        }
        foreach (SourceMediaIntegrityPolicyService policy in policies)
            policy.Retire();
    }
}
