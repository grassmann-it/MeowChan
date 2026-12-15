using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop;

internal sealed partial class PluginSession
{
    internal async Task<PluginProfileSnapshot> AutoAcceptBundledPluginsAsync(
        IReadOnlyList<PluginCandidateObservation> observations, IReadOnlyList<DeliveredCandidateProvenance> delivered,
        PluginProfileSnapshot activated, CancellationToken token)
    {
        _logger.Warning("--accept-bundled-plugins is active. Eligible bundled plugin changes will be accepted and persisted to the profile for this and future starts.");
        var verified = delivered.Select(proof => (proof.PluginId, proof.CandidateId, proof.ExecutionRevision)).ToHashSet();
        HashSet<(string PluginId, string CandidateId, string ExecutionRevision)> accepted = [];
        PluginProfileSnapshot current = activated;
        long revision = activated.Revision;
        for (int round = 0; round < 2; round++)
        {
            long initialRevision = revision;
            try
            {
                var repairs = await ProfileStore.PreviewBundledRepairsAsync(token).ConfigureAwait(false);
                CheckPreviewRevision(repairs.ProfileRevision);
                foreach (var row in repairs.Rows)
                {
                    if (VerifiedTarget(row.PluginId, row.NewCandidateId, row.NewExecutionRevision) is not { } target) continue;
                    // A confirmed reselection can appear in the next repair preview as
                    // a repair from the newly selected, pending build to itself.
                    if (row.CanConfirm && row.OldCandidateId == target.CandidateId
                        && row.OldExecutionRevision == target.ExecutionRevision && accepted.Contains(target)) continue;
                    BundledRepairPermissions? reauthorized = null;
                    await SaveAsync(target, async () =>
                    {
                        var outcome = await ConfirmBundledRepairAtStartupAsync(row, revision, token).ConfigureAwait(false);
                        reauthorized = outcome.Reauthorized;
                        return outcome.Snapshot;
                    }, _ => _logger.Warning(
                        "--accept-bundled-plugins accepted bundled repair for {PluginId} (build {ExecutionRevision}; reauthorized existing rights: {ReauthorizedRights}).",
                        row.PluginId, row.NewExecutionRevision, DescribeReauthorizedRights(reauthorized))).ConfigureAwait(false);
                }

                var reselections = await ProfileStore.PreviewBundledReselectionsAsync(token).ConfigureAwait(false);
                CheckPreviewRevision(reselections.ProfileRevision);
                foreach (var row in reselections.Rows)
                {
                    if (!row.CanConfirm || VerifiedTarget(row.PluginId, row.NewCandidateId, row.NewExecutionRevision) is not { } target) continue;
                    PluginReleaseSnapshot? priorPin = current.Plugins.FirstOrDefault(plugin => plugin.PluginId == row.PluginId)?.Pinned;
                    await SaveAsync(target, async () =>
                        await ProfileStore.ConfirmBundledReselectionAsync(row, revision, token).ConfigureAwait(false),
                        result =>
                        {
                            bool clearedPin = priorPin is not null
                                && result.Plugins.FirstOrDefault(plugin => plugin.PluginId == row.PluginId)?.Pinned is null;
                            if (clearedPin)
                            {
                                _logger.Warning(
                                    "--accept-bundled-plugins accepted bundled replacement for {PluginId} (build {ExecutionRevision}; rollback pin cleared from {PinnedExecutionRevision}).",
                                    row.PluginId, row.NewExecutionRevision, priorPin!.ExecutionRevision);
                            }
                            else
                            {
                                _logger.Warning(
                                    "--accept-bundled-plugins accepted bundled replacement for {PluginId} (build {ExecutionRevision}; rollback pin cleared: false).",
                                    row.PluginId, row.NewExecutionRevision);
                            }
                        }).ConfigureAwait(false);
                }
                if (revision == initialRevision) break;
            }
            catch (PluginProfileConflictException error)
            {
                _logger.Warning(error, "The plugin profile changed while accepting bundled plugins. Refreshing the profile revision.");
                current = await ProfileStore.ReadAsync(token).ConfigureAwait(false);
                activated = current;
                revision = current.Revision;
            }
        }

        if (accepted.Count == 0) return activated;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                return await ProfileStore.ApplyBundledStartupAsync(observations, delivered,
                    Volatile.Read(ref _repairRestrictedSourceIds), revision, token).ConfigureAwait(false);
            }
            catch (PluginProfileConflictException error)
            {
                _logger.Warning(error, "The plugin profile changed before the accepted bundled plugins could be activated.");
                current = await ProfileStore.ReadAsync(token).ConfigureAwait(false);
                activated = current;
                revision = current.Revision;
            }
        }
        return activated;

        (string PluginId, string CandidateId, string ExecutionRevision)? VerifiedTarget(string pluginId, string? candidateId, string? build)
        {
            if (candidateId is null || build is null) return null;
            var target = (pluginId, candidateId, build);
            return verified.Contains(target) ? target : null;
        }

        void CheckPreviewRevision(long actual)
        {
            if (actual != revision) throw new PluginProfileConflictException(revision, actual);
        }

        async Task SaveAsync((string PluginId, string CandidateId, string ExecutionRevision) target,
            Func<Task<PluginProfileSnapshot?>> confirm, Action<PluginProfileSnapshot> onSaved)
        {
            try
            {
                if (await confirm().ConfigureAwait(false) is not { } result) return;
                current = result;
                revision = result.Revision;
                accepted.Add(target);
                onSaved(result);
            }
            catch (Exception error) when (error is not PluginProfileConflictException &&
                error is InvalidOperationException or IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            {
                _logger.Warning(error, "Could not accept the bundled plugin {PluginId} at startup.", target.PluginId);
            }
        }
    }

    private async Task<(PluginProfileSnapshot? Snapshot, BundledRepairPermissions? Reauthorized)> ConfirmBundledRepairAtStartupAsync(
        BundledCandidateRepair row, long revision, CancellationToken token)
    {
        if (row.CanConfirm)
            return (await ProfileStore.ConfirmBundledRepairAsync(row, revision, token).ConfigureAwait(false), null);
        if (row.CanReauthorize)
        {
            BundledRepairPermissions? permissions = TryReadRepairPermissions(row.PermissionReviewJson);
            return (await ProfileStore.ReauthorizeBundledRepairAsync(row, revision, token).ConfigureAwait(false), permissions);
        }
        if (!PluginsPage.TryReadBundledChangeReview(row, out BundledPluginChangeReview review)) return (null, null);

        BundledPluginChangeDraft draft = new(review);
        PluginConfiguration configuration = draft.Configuration(out var errors);
        if (errors.Count != 0) return (null, null);
        // Same consent as the dialog for this verified executable and its existing rights.
        // The confirmed declaration preserves the plugin's site-switch policy and source-scoped rights.
        return (await ProfileStore.ConfirmBundledChangeAsync(row, configuration,
            acknowledgeChanges: true, authorizePermissions: true, revision, token).ConfigureAwait(false), review.Permissions);
    }

    private static BundledRepairPermissions? TryReadRepairPermissions(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return SdkJson.Deserialize<BundledRepairPermissions>(Encoding.UTF8.GetBytes(json)); }
        catch (JsonException) { return null; }
    }

    private static string DescribeReauthorizedRights(BundledRepairPermissions? permissions)
    {
        if (permissions is null) return "none";
        List<string> kinds = [];
        if (permissions.SourceIds is { Count: > 0 })
            kinds.Add("media-integrity-exceptions(" + string.Join(",", permissions.SourceIds) + ")");
        if (permissions.FilterGrants is { Count: > 0 })
            kinds.Add("filter-data-grants(" + string.Join(",", permissions.FilterGrants
                .Select(grant => grant.FilterKey + ":" + grant.Access)
                .Distinct(StringComparer.Ordinal)) + ")");
        return kinds.Count == 0 ? "none" : string.Join("; ", kinds);
    }
}
