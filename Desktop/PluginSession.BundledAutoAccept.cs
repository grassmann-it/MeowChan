using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        _logger.Warning("--accept-bundled-plugins is active. Eligible bundled plugin changes will be accepted for this start.");
        var verified = delivered.Select(proof => (proof.PluginId, proof.CandidateId, proof.ExecutionRevision)).ToHashSet();
        long revision = activated.Revision;
        bool saved = false;
        for (int round = 0; round < 2; round++)
        {
            long initialRevision = revision;
            try
            {
                var repairs = await ProfileStore.PreviewBundledRepairsAsync(token).ConfigureAwait(false);
                CheckPreviewRevision(repairs.ProfileRevision);
                foreach (var row in repairs.Rows)
                {
                    if (!IsVerified(row.PluginId, row.NewCandidateId, row.NewExecutionRevision)) continue;
                    await SaveAsync(row.PluginId, () => ConfirmBundledRepairAtStartupAsync(row, revision, token)).ConfigureAwait(false);
                }

                var reselections = await ProfileStore.PreviewBundledReselectionsAsync(token).ConfigureAwait(false);
                CheckPreviewRevision(reselections.ProfileRevision);
                foreach (var row in reselections.Rows)
                {
                    if (!row.CanConfirm || !IsVerified(row.PluginId, row.NewCandidateId, row.NewExecutionRevision)) continue;
                    await SaveAsync(row.PluginId, async () =>
                        await ProfileStore.ConfirmBundledReselectionAsync(row, revision, token).ConfigureAwait(false)).ConfigureAwait(false);
                }
                if (revision == initialRevision) break;
            }
            catch (PluginProfileConflictException error)
            {
                _logger.Warning(error, "The plugin profile changed while accepting bundled plugins. Refreshing the profile revision.");
                activated = await ProfileStore.ReadAsync(token).ConfigureAwait(false);
                revision = activated.Revision;
            }
        }

        if (!saved) return activated;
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
                activated = await ProfileStore.ReadAsync(token).ConfigureAwait(false);
                revision = activated.Revision;
            }
        }
        return activated;

        bool IsVerified(string pluginId, string? candidateId, string? build) =>
            candidateId is not null && build is not null && verified.Contains((pluginId, candidateId, build));

        void CheckPreviewRevision(long actual)
        {
            if (actual != revision) throw new PluginProfileConflictException(revision, actual);
        }

        async Task SaveAsync(string pluginId, Func<Task<PluginProfileSnapshot?>> confirm)
        {
            try
            {
                if (await confirm().ConfigureAwait(false) is not { } result) return;
                revision = result.Revision;
                saved = true;
            }
            catch (Exception error) when (error is not PluginProfileConflictException &&
                error is InvalidOperationException or IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            {
                _logger.Warning(error, "Could not accept the bundled plugin {PluginId} at startup.", pluginId);
            }
        }
    }

    private async Task<PluginProfileSnapshot?> ConfirmBundledRepairAtStartupAsync(BundledCandidateRepair row, long revision,
        CancellationToken token)
    {
        if (row.CanConfirm)
            return await ProfileStore.ConfirmBundledRepairAsync(row, revision, token).ConfigureAwait(false);
        if (row.CanReauthorize)
            return await ProfileStore.ReauthorizeBundledRepairAsync(row, revision, token).ConfigureAwait(false);
        if (!PluginsPage.TryReadBundledChangeReview(row, out BundledPluginChangeReview review)) return null;

        BundledPluginChangeDraft draft = new(review);
        PluginConfiguration configuration = draft.Configuration(out var errors);
        if (errors.Count != 0) return null;
        // Same consent as the dialog for this verified executable and its existing rights.
        // An added source still requires its own site switch; this is not account or watcher consent.
        return await ProfileStore.ConfirmBundledChangeAsync(row, configuration,
            acknowledgeChanges: true, authorizePermissions: true, revision, token).ConfigureAwait(false);
    }
}
