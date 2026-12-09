using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Desktop.Localization;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Sources;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginHost.Configuration;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop;

internal sealed record PluginSourcePolicyAuthority(string PluginOwnerId, string SourceId, SourceMaturity Maturity,
    bool IsActive, SourceWordingClassification? Classification = null);

internal sealed partial class PluginSession
{
    private readonly Func<string, string, SourceMediaIntegrityPolicyService>? _sourceMediaIntegrityPolicyFactory;

    internal IReadOnlyList<PluginSourcePolicyAuthority> GetSourceMediaIntegrityAuthorities()
    {
        lock (_state)
            return Array.AsReadOnly(Sources.Select(source =>
            {
                string owner = _sourceOwners[source];
                SourceWordingClassification? classification = null;
                if (_active.TryGetValue(owner, out PluginActivationSnapshot? activation)
                    && activation.Active is { } release && release.Description.Sources.Any(description =>
                        ReferenceEquals(description, source.Description)))
                {
                    IReadOnlyList<SourceWordingClassification> classifications =
                        SourceWordingEvidence.DisplayClassifications(release.Description, release.ExecutionRevision);
                    for (int i = 0; i < classifications.Count; i++)
                    {
                        if (classifications[i].SourceId != source.Name) continue;
                        classification = classifications[i];
                        break;
                    }
                }
                return new PluginSourcePolicyAuthority(owner, source.Name, source.Description.Maturity,
                    IsSourceMediaIntegrityActive(source), classification);
            }).ToArray());
    }

    // Uses the adapters' declared router only. Neither this read nor projection starts a worker.
    internal ExperimentalSourceActivationObservation ObserveExperimentalSourceActivation(Guid sessionId, string profileId,
        string url, PluginProfileSnapshot persisted, bool ready)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)) return new(null, null, ready);
        lock (_state)
        {
            PluginSourceImageBoard[] matches = Sources.Where(source => source.Router.TryResolve(uri, out _, out _, out _, out _)).ToArray();
            if (matches.Length == 0) return new(null, null, ready);
            if (matches.Length != 1) return new(null, null, ready, "The URL has conflicting source owners.");
            PluginSourceImageBoard source = matches[0];
            string owner = _sourceOwners[source];
            if (!ExperimentalSourceActivationPolicy.IsEligible(owner, source.Name)) return new(null, null, ready);
            var saved = persisted.Plugins.SingleOrDefault(plugin => plugin.PluginId == owner);
            SourceMediaIntegrityPolicyView? policy = (source.MediaIntegrityPolicy as SourceMediaIntegrityPolicyService)?.GetView(source.Description.Maturity);
            if (saved == null || policy == null) return new(null, null, ready, "The source owner or host policy is unavailable.");
            // A family site needs its plugin and its own switch; any other source has only its plugin switch.
            bool? siteEnabled = ChanSiteEnabled(owner, source.Name);
            bool enabled = saved.Enabled && siteEnabled != false;
            var actual = new ExperimentalSourceActivationActualState(enabled,
                IsSourceMediaIntegrityActive(source) && source.Enabled && policy.IsActive,
                policy.IsGranted, policy.Snapshot.AllowProviderSizeMd5Mismatch,
                persisted.Revision, saved.LifecycleRevision, policy.Snapshot.Revision);
            if (_disposed || !ready) return new(null, actual, false, "The desktop session is stopping.");
            if (persisted.SelectedSourceOwners.TryGetValue(source.Name, out string? selectedOwner) && selectedOwner != owner)
                return new(null, actual, ready, "The selected source owner changed. Restart or submit the URL again.");
            if (!_active.TryGetValue(owner, out var runtime) || runtime.Active == null || saved.Active == null
                || runtime.Active.CandidateId != saved.Active.CandidateId
                || runtime.Active.ExecutionRevision != saved.Active.ExecutionRevision
                || runtime.Active.CompilationFingerprint != saved.Active.CompilationFingerprint
                || runtime.Active.Artifact.AssemblySha256 != saved.Active.Artifact.AssemblySha256
                // A confirmed repair preserves its selected anchor but executes the validated target.
                // Compare to the startup-established runtime anchor, never trust saved.Active alone.
                || runtime.SelectedCandidateId != saved.SelectedCandidateId
                || runtime.Enabled != saved.Enabled || runtime.LifecycleRevision != saved.LifecycleRevision
                || actual.IsActive != enabled)
                return new(null, actual, ready, "The source has no matching selected active build or its lifecycle changed.");
            source.Router.TryResolve(uri, out _, out _, out _, out Uri? canonical);
            var target = new ExperimentalSourceActivationTarget(sessionId, profileId, owner, source.Name,
                source.NiceName, canonical!.AbsoluteUri, saved.Active.CandidateId, saved.Active.ExecutionRevision,
                saved.Active.CompilationFingerprint, saved.Active.Artifact.AssemblySha256, persisted.Revision,
                saved.LifecycleRevision, policy.Snapshot.Revision, enabled, policy.IsGranted,
                ExperimentalSourceActivationPolicy.RequestsMismatchPermission(owner, source.Name),
                siteEnabled is null ? null : saved.Enabled);
            return new(target, actual, ready);
        }
    }

    // Caller holds _state. Candidate/Pending/LastGood descriptions never confer authority.
    private bool IsSourceMediaIntegrityActive(PluginSourceImageBoard source) => !_disposed
        && _sourceOwners.TryGetValue(source, out string? owner)
        && _active.TryGetValue(owner, out var activation) && activation.Enabled && activation.Active != null
        && IsChanSiteOn(activation, source.Name);

    /// <summary>
    /// Turns one site of an engine-family plugin on or off. The plugin's own enabled state stays the master switch:
    /// a site is used only while both are on. False for a source without a site switch or when it cannot be saved.
    /// </summary>
    internal bool SetChanSiteEnabled(string sourceId, bool enabled)
    {
        EnsureLiveInventoryReady("sources.setChanSiteEnabled");
        lock (_state)
        {
            if (_disposed) return false;
            PluginSourceImageBoard? source = Sources.FirstOrDefault(item => item.Name == sourceId);
            if (source == null || !_sourceOwners.TryGetValue(source, out string? owner) || !ChanSourceFamilies.IsFamily(owner)
                || !_active.TryGetValue(owner, out PluginActivationSnapshot? activation)
                || !SiteSwitches.SetEnabled(owner, sourceId, enabled, activation.BundledSourceOptIn == sourceId)) return false;
            bool active = IsSourceMediaIntegrityActive(source);
            // Invalidate before returning, as the plugin lifecycle callback does.
            SetSourceMediaIntegrityActive(source, active);
            ApplyAdapterState(source, activation, activation.Enabled);
            return true;
        }
    }

    /// <summary>
    /// Why a source of this activation cannot run, or None when it can: the plugin is off, it is not running (a build
    /// that waits for an explicit repair review is named as such, since a restart does not help), or its site is off.
    /// </summary>
    internal PluginSourceUnavailableReason AdapterState(PluginActivationSnapshot activation, bool pluginEnabled, string sourceId, out string? detail)
    {
        detail = null;
        if (!pluginEnabled) return PluginSourceUnavailableReason.PluginDisabled;
        if (activation.Active == null)
        {
            detail = activation.Problem;
            return PluginActivationProblems.RequiresRepairReview(activation.Problem)
                ? PluginSourceUnavailableReason.NeedsRepairReview : PluginSourceUnavailableReason.NotActive;
        }
        return IsChanSiteOn(activation, sourceId) ? PluginSourceUnavailableReason.None : PluginSourceUnavailableReason.SiteDisabled;
    }

    /// <summary>The plugin that owns this adapter (routing and lifecycle follow it), or null for a foreign adapter.</summary>
    internal string? SourceOwner(PluginSourceImageBoard source)
    {
        lock (_state) return _sourceOwners.TryGetValue(source, out string? owner) ? owner : null;
    }

    private void ApplyAdapterState(PluginSourceImageBoard adapter, PluginActivationSnapshot activation, bool pluginEnabled)
    {
        PluginSourceUnavailableReason reason = AdapterState(activation, pluginEnabled, adapter.Name, out string? detail);
        adapter.SetEnabled(reason == PluginSourceUnavailableReason.None, reason, detail);
    }

    /// <summary>The site's own switch, or null for a source that has none (a single-site or non-family plugin).</summary>
    internal bool? ChanSiteEnabled(string pluginOwnerId, string sourceId)
    {
        if (!ChanSourceFamilies.IsFamily(pluginOwnerId)) return null;
        lock (_state)
            return _active.TryGetValue(pluginOwnerId, out var activation)
                ? IsChanSiteOn(activation, sourceId) : SiteSwitches.IsEnabled(pluginOwnerId, sourceId);
    }

    // Reviewing a bundled build does not enable its additional source or reuse an unscoped preference.
    private bool IsChanSiteOn(PluginActivationSnapshot activation, string sourceId) =>
        SiteSwitches.IsEnabled(activation.PluginId, sourceId, activation.BundledSourceOptIn == sourceId);

    // The host serializes site changes. For a combined change, the store also holds the master switch's writer lease
    // from the revision check through commit or site rollback, before it publishes the new plugin lifecycle.
    internal async Task<long> SetSourceSwitchesAsync(string pluginId, string sourceId, bool enabled, bool pluginEnabled,
        long profileRevision, CancellationToken cancellationToken = default)
    {
        EnsureLiveInventoryReady("sources.setSwitches");
        long revision = profileRevision;
        bool? booruSite = BooruSiteEnabled(pluginId, sourceId);
        bool? siteEnabled = booruSite ?? ChanSiteEnabled(pluginId, sourceId);
        bool changePlugin = (enabled || siteEnabled is null) && pluginEnabled != enabled;
        if (siteEnabled is bool previous && previous != enabled)
        {
            if (changePlugin)
                revision = (await ProfileStore.SetEnabledWithPreparationAsync(pluginId, enabled, profileRevision, () =>
                {
                    SaveSite(enabled);
                    return () => SaveSite(previous);
                }, cancellationToken).ConfigureAwait(false)).Revision;
            else
                SaveSite(enabled);
        }
        else if (changePlugin)
            revision = (await SetPluginEnabledAsync(pluginId, enabled, profileRevision, cancellationToken).ConfigureAwait(false)).Revision;
        return revision;

        void SaveSite(bool value)
        {
            bool saved = booruSite.HasValue ? SetBooruSiteEnabled(sourceId, value) : SetChanSiteEnabled(sourceId, value);
            if (!saved) throw new IOException(Texts.T("sources.site.saveFailed"));
        }
    }

    internal IReadOnlyList<BundledSourceInfo> GetBundledSources()
    {
        lock (_state)
        {
            if (_disposed) return Array.Empty<BundledSourceInfo>();
            List<BundledSourceInfo> result = new();
            foreach (PluginSourceImageBoard source in Sources)
            {
                if (!_sourceOwners.TryGetValue(source, out string? owner) || !_bundledPluginIds.Contains(owner)) continue;
                bool hasSiteSwitch = ChanSourceFamilies.IsFamily(owner);
                result.Add(new BundledSourceInfo(owner, source.Name, source.NiceName, BundledSourceKind.Chan,
                    source.Enabled, hasSiteSwitch, IsExperimental(owner, source.Description)));
            }
            foreach (MeowChan.Desktop.Booru.BooruProviderBinding binding in _booruSources.Values)
            {
                if (!binding.SupportsWorkbench || binding.PluginId is not { } owner || !_bundledPluginIds.Contains(owner)) continue;
                SourceDescription source = binding.Source;
                bool hasSiteSwitch = ChanSiteSwitches.HasBooruSwitch(source.SourceId);
                bool requiresAccount = BooruEndpointPolicy.IsGelbooru(source)
                    || source.Account?.Access == BooruAccountAccess.Required;
                result.Add(new BundledSourceInfo(owner, source.SourceId, source.Name, BundledSourceKind.Booru,
                    binding.IsSourceEnabled, hasSiteSwitch, IsExperimental(owner, source), requiresAccount));
            }
            return result
                .OrderBy(item => item.Kind)
                .ThenBy(item => item.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
        }

        bool IsExperimental(string owner, SourceDescription source)
        {
            if (_active.TryGetValue(owner, out PluginActivationSnapshot? activation)
                && activation.Active is { } release
                && release.Description.Sources.Any(description => ReferenceEquals(description, source))
                && SourceWordingEvidence.DisplayClassifications(release.Description, release.ExecutionRevision)
                    .FirstOrDefault(item => item.SourceId == source.SourceId) is { } classification)
                return classification.Maturity == SourceWordingMaturity.Experimental;

            return source.Maturity == SourceMaturity.Experimental;
        }
    }

    internal MeowChan.Desktop.Booru.BooruSourceAddress? TryParseInstalledBooruAddress(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        (SourceDescription Source, string? PluginId)[] booru;
        lock (_state)
        {
            if (_disposed || _booruSources.Count == 0) return null;
            booru = _booruSources.Values
                .Where(binding => binding.SupportsWorkbench)
                .Select(binding => (binding.Source, binding.PluginId))
                .ToArray();
        }
        return MeowChan.Desktop.Booru.BooruSourceAddress.TryParse(url, booru, out var parsed) ? parsed : null;
    }

    /// <summary>
    /// Passive lookup: matches a URL to a known, installed-but-disabled Chan or Booru source without starting any worker
    /// or issuing network requests. Returns null when the URL is unknown or its source is already enabled.
    /// </summary>
    internal DisabledSourceMatch? FindDisabledSourceForUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        string trimmed = url.Trim();
        lock (_state)
        {
            if (_disposed) return null;
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
            {
                PluginSourceImageBoard[] matches = Sources
                    .Where(source => source.Router.TryResolve(uri, out _, out _, out _, out _))
                    .ToArray();
                if (matches.Length == 1)
                {
                    PluginSourceImageBoard source = matches[0];
                    if (!source.Enabled
                        && source.UnavailableReason is PluginSourceUnavailableReason.PluginDisabled or PluginSourceUnavailableReason.SiteDisabled
                        && _sourceOwners.TryGetValue(source, out string? owner))
                    {
                        bool experimental = ExperimentalSourceActivationPolicy.IsEligible(owner, source.Name);
                        _ = source.Router.TryResolve(uri, out _, out string board, out _, out Uri? canonical);
                        return new DisabledSourceMatch(owner, source.Name, source.NiceName, IsBooru: false,
                            IsExperimental: experimental, MatchedUrl: trimmed) { CanonicalUrl = canonical?.AbsoluteUri, Board = board };
                    }
                    return null;
                }
            }
            var workbenchBooru = _booruSources.Values
                .Where(binding => binding.SupportsWorkbench)
                .Select(binding => (binding.Source, binding.PluginId))
                .ToArray();
            if (MeowChan.Desktop.Booru.BooruSourceAddress.TryParse(trimmed, workbenchBooru, out var booruAddress)
                && booruAddress is not null
                && _booruSources.TryGetValue(booruAddress.SourceId, out var booruBinding)
                && IsBooruSourceDisabled(booruBinding)
                && booruBinding.PluginId is { } booruOwner)
            {
                return new DisabledSourceMatch(booruOwner, booruAddress.SourceId, booruAddress.SourceName, IsBooru: true,
                    IsExperimental: false, MatchedUrl: trimmed, BooruAddress: booruAddress);
            }
            return null;
        }
    }

    private static void SetSourceMediaIntegrityActive(PluginSourceImageBoard source, bool active)
    {
        if (source.MediaIntegrityPolicy is SourceMediaIntegrityPolicyService policy) policy.SetActive(active);
    }
}
