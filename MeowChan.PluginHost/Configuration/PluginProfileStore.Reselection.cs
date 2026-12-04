using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Installation;
using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.Configuration;

public sealed partial class PluginProfileStore
{
    /// <summary>Actual state before the first explicitly confirmed new selection, not historical v1 evidence.</summary>
    public string PreReselectionBackupPath => Path.Combine(directory, "state.pre-reselection.json");

    public async Task<BundledCandidateReselectionPreview> PreviewBundledReselectionsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(directory)) return new(0, []);
        await using FileStream lease = await AcquireLockAsync(cancellationToken, FileAccess.Read).ConfigureAwait(false);
        BundledProfileDocument document = await ReadDocumentCoreAsync(cancellationToken).ConfigureAwait(false);
        BundledCandidateReselectionPreview preview = PreviewReselections(WithCurrentRepairRestrictions(document));
        // A replaced bundled identity is not a missing plugin to choose a new build for.
        IReadOnlySet<string> superseded = Configuration.SupersededBundledPlugins.InProfile(document.Profile, SupersededBundledPlugins);
        return superseded.Count == 0 ? preview : preview with { Rows = preview.Rows.Where(row => !superseded.Contains(row.PluginId)).ToArray() };
    }

    private static BundledCandidateReselectionPreview PreviewReselections(BundledProfileDocument document)
    {
        List<BundledCandidateReselection> rows = new();
        foreach (PluginActivationSnapshot plugin in document.Profile.Plugins)
        {
            if (plugin.SelectedCandidateId is not { } selected || plugin.Active is not null && plugin.Pinned is null) continue;
            PluginCandidateSnapshot? missing = plugin.Candidates.SingleOrDefault(c => c.CandidateId == selected);
            PreReplacementBasis prior = BundledCandidateMigration.TrustedPreReplacementBasis(document, plugin);
            PluginReleaseSnapshot? basis = prior.Release;
            PluginCandidateSnapshot[] present = plugin.Candidates.Where(c => c.IsPresent).ToArray();
            PluginCandidateSnapshot[] targets = present.Where(c => c.Problem is null && c.Artifact is not null && c.Description is not null
                && document.Provenance.Count(p => BundledCandidateMigration.Matches(p, c)) == 1).ToArray();
            PluginCandidateSnapshot? target = targets.Length == 1 ? targets[0] : null;
            DeliveredCandidateProvenance? proof = target is null ? null : document.Provenance.Single(p => BundledCandidateMigration.Matches(p, target));
            // A pinned, same-slot bundled rebuild is an explicit recovery choice, not an
            // automatic unpin. It is offered only when the declaration and manifest path
            // are unchanged; source/grant changes still use the ordinary fail-closed paths.
            bool pinnedSameBundleRebuild = plugin.Pinned is { } pin && basis is not null && target is not null &&
                pin.CandidateId == selected && basis.CandidateId == selected && basis.ExecutionRevision == pin.ExecutionRevision &&
                target.CandidateId == selected && target.Artifact!.ExecutionRevision != pin.ExecutionRevision &&
                string.Equals(target.CandidatePath, prior.Provenance?.CandidatePath, StringComparison.Ordinal) &&
                SamePinnedBundleDescription(basis.Description, target.Description!);
            var legacyConfiguration = LegacySplitConfiguration(document, plugin, missing, target, proof, prior);
            // Existing local selections and proven delivered repair history keep their own paths.
            // The exception above is the one explicit current-build recovery offered for a
            // pinned bundled executable whose trust-relevant declaration and manifest path remain the same.
            if (!pinnedSameBundleRebuild && legacyConfiguration is null && (missing is { IsPresent: true } ||
                document.Provenance.Any(p => p.CandidateId == selected) ||
                document.Bindings.Any(b => b.PluginId == plugin.PluginId))) continue;
            bool rights = !pinnedSameBundleRebuild &&
                (document.Profile.Grants.Any(g => g.PluginId == plugin.PluginId && g.Access != FilterDataAccess.None)
                || (basis?.Description.Sources.Concat(target?.Description?.Sources ?? []).Any(s =>
                    document.RestrictedSourceIds.Contains(s.SourceId, StringComparer.Ordinal)) ?? false));
            PluginConfiguration? configuration = legacyConfiguration ?? basis?.Configuration;
            string? reason = plugin.Pinned is not null && !pinnedSameBundleRebuild ? "pinned" :
                prior.Missing || basis is null || basis.CandidateId != selected ? "unproven-configuration" :
                plugin.Pending is { } pending && (pending.CandidateId != basis.CandidateId || pending.ExecutionRevision != basis.ExecutionRevision)
                    ? "pending-choice" :
                present.Length > 1 || targets.Length > 1 ? "ambiguous" :
                target is null ? "no-proven-target" :
                rights ? "inherited-grants" :
                legacyConfiguration is null && !basis.Description.Sources.Select(s => s.SourceId).Order(StringComparer.Ordinal).SequenceEqual(
                    target.Description!.Sources.Select(s => s.SourceId).Order(StringComparer.Ordinal)) ? "source-identity-changed" :
                BundledCandidateMigration.HasOwnerConflict(document.Profile, plugin.PluginId, target.Description!) ? "source-owner-conflict" :
                configuration is null || SdkValidation.ValidateConfiguration(target.Description!, configuration).Count != 0 ? "configuration-incompatible" : null;
            rows.Add(new(plugin.PluginId, selected, target?.CandidateId, proof?.SlotId,
                missing?.CandidatePath, target?.CandidatePath, basis?.ExecutionRevision, target?.Artifact?.ExecutionRevision,
                configuration is null ? null : Encoding.UTF8.GetString(SdkJson.Serialize(configuration)), reason));
        }
        return new(document.Profile.Revision, rows);
    }

    // Before delivery proofs were stored, Endchan already shipped with a single source. Offer a NEW
    // selection of the verified split for an established legacy build. The saved filename only narrows
    // eligibility; the ordinary reselection checks still forbid transferring ownership, pins or rights.
    private static PluginConfiguration? LegacySplitConfiguration(BundledProfileDocument document, PluginActivationSnapshot plugin,
        PluginCandidateSnapshot? selected, PluginCandidateSnapshot? target, DeliveredCandidateProvenance? proof, PreReplacementBasis prior)
    {
        if (proof is null || prior.Provenance is not null || prior.Release is not { } basis || plugin.Pinned is not null ||
            selected is null || plugin.LastGood?.CandidateId != selected.CandidateId || target?.Description is not { } description ||
            selected.IsPresent && selected.CandidateId != target.CandidateId ||
            !string.Equals(Path.GetFileName(selected.CandidatePath), Path.GetFileName(proof.CandidatePath), StringComparison.OrdinalIgnoreCase) ||
            document.Bindings.Any(b => b.PluginId == plugin.PluginId) ||
            document.Provenance.Any(p => p.CandidateId == selected.CandidateId && p != proof) ||
            BundledFamilyExpansion.AddedSource(proof.SlotId, basis.Description, description) is not { } added ||
            BundledFamilyExpansion.RequiredSiteOptIn(plugin.PluginId, added) is not null ||
            BundledFamilyExpansion.HasPriorAuthority(document, added)) return null;

        // Only the known added source needs an empty settings snapshot. The serialized preview must
        // remain identical when confirmation rederives it after checking the new manifest and cache.
        var sourceSettings = new Dictionary<string, SettingsSnapshot>(basis.Configuration.SourceSettings, StringComparer.Ordinal)
        {
            [added] = new(description.Sources.Single(source => source.SourceId == added).Settings.Version, [])
        };
        return basis.Configuration with { SourceSettings = sourceSettings };
    }

    // One operational-metadata rule for the explicit recovery here and the automatic pinned-release update (#130).
    private static bool SamePinnedBundleDescription(PluginDescription previous, PluginDescription candidate) =>
        BundledCandidateMigration.SamePinnedBundleDescription(previous, candidate);

    public async Task<PluginProfileSnapshot> ConfirmBundledReselectionAsync(BundledCandidateReselection selection, long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selection);
        // The host supplies the SAME gate used by all source-permission writers.
        // It spans final validation, awaited backups, and atomic publication.
        if (repairRestrictedSources is not null && repairPermissionGate is null)
            throw new InvalidOperationException("The source-permission authority is not serialized for new selection.");
        if (repairPermissionGate is not null) await repairPermissionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await MutateDocumentAsync(expectedRevision, async document =>
            {
                document = WithCurrentRepairRestrictions(document);
                BundledCandidateReselection? current = PreviewReselections(document).Rows.SingleOrDefault(row => row.PluginId == selection.PluginId);
                if (current is null || current != selection || !current.CanConfirm)
                    throw new InvalidOperationException("Bundled new selection is blocked or its preview changed. Review it again.");
                PluginActivationSnapshot plugin = Find(document.Profile, current.PluginId);
                PluginCandidateSnapshot candidate = AvailableCandidate(plugin, current.NewCandidateId!);
                DeliveredCandidateProvenance proof = document.Provenance.Single(p => BundledCandidateMigration.Matches(p, candidate));
                await PluginInstallationInventory.VerifyRepairTargetAsync(proof, candidate.Artifact!, candidate.Description!, cancellationToken).ConfigureAwait(false);
                // Live permission state may have changed while disk verification ran.
                document = WithCurrentRepairRestrictions(document);
                if (PreviewReselections(document).Rows.SingleOrDefault(row => row.PluginId == current.PluginId) != current)
                    throw new InvalidOperationException("Bundled new-selection restrictions changed. Review it again.");
                PluginConfiguration configuration = SdkJson.Deserialize<PluginConfiguration>(Encoding.UTF8.GetBytes(current.ConfigurationJson!));
                // This is a NEW selection, not an old-to-new provenance binding. Do not
                // retain an old executable as authority for this new choice. Its exact
                // original state remains in the immutable backups and old inventory.
                PluginActivationSnapshot next = plugin with
                {
                    SelectedCandidateId = candidate.CandidateId,
                    Active = null, LastGood = null,
                    // A pinned same-bundle recovery is an explicit replacement choice;
                    // never clear a pin during preview or startup.
                    Pinned = null,
                    AutomaticSdkTransition = null,
                    Pending = new(candidate.CandidateId, candidate.Artifact!, candidate.Description!, configuration),
                    Problem = "New bundled selection confirmed for next start; original state retained in backup."
                };
                return document with { Profile = Replace(document.Profile, next) };
            }, cancellationToken, preserveReselectionBackup: true).ConfigureAwait(false);
        }
        finally { repairPermissionGate?.Release(); }
    }

    private async Task PreserveReselectionBackupAsync(byte[] original, string expectedHash, CancellationToken token)
    {
        if (await VerifyRetainedReselectionBackupAsync(original, expectedHash, token).ConfigureAwait(false)) return;
        string file = PreReselectionBackupPath, digestFile = file + ".sha256";
        await PreserveExactFileAsync(file, original, MaximumStoreBytes, token).ConfigureAwait(false);
        await PreserveExactFileAsync(digestFile, ReselectionBackupDigest(original), 65, token).ConfigureAwait(false);
    }

    /// <summary>
    /// The read-only half of <see cref="PreserveReselectionBackupAsync"/>: true when a complete backup bound to
    /// <paramref name="expectedHash"/> is retained, false when the original may still be written (nothing, or only an
    /// exact copy left by an interrupted earlier preservation, exists). Conflicting evidence throws
    /// <see cref="IOException"/> and is never replaced or completed.
    /// </summary>
    private async Task<bool> VerifyRetainedReselectionBackupAsync(byte[] original, string expectedHash, CancellationToken token)
    {
        string file = PreReselectionBackupPath, digestFile = file + ".sha256";
        bool hasFile = File.Exists(file), hasDigest = File.Exists(digestFile);
        if (hasFile && hasDigest)
        {
            RejectLinkedBackup(file); RejectLinkedBackup(digestFile);
            byte[] saved = await ReadBoundedStateBytesAsync(file, token).ConfigureAwait(false);
            ValidateReselectionBackup(saved);
            if (!StringComparer.Ordinal.Equals(Convert.ToHexStringLower(SHA256.HashData(saved)), expectedHash))
                throw new IOException("The original new-selection backup does not match this profile's retained binding.");
            byte[] digest = await ReadBoundedStateBytesAsync(digestFile, token, 65).ConfigureAwait(false);
            if (!digest.AsSpan().SequenceEqual(ReselectionBackupDigest(saved)))
                throw new IOException("Original new-selection backup digest differs; state was not published.");
            return true;
        }
        if (!StringComparer.Ordinal.Equals(Convert.ToHexStringLower(SHA256.HashData(original)), expectedHash))
            throw new IOException("The bound original new-selection backup is missing or incomplete; retain current state.");
        if (hasFile) await RequireExactReselectionBackupAsync(file, original, MaximumStoreBytes, token).ConfigureAwait(false);
        if (hasDigest) await RequireExactReselectionBackupAsync(digestFile, ReselectionBackupDigest(original), 65, token).ConfigureAwait(false);
        return false;
    }

    private static async Task RequireExactReselectionBackupAsync(string file, byte[] expected, int limit, CancellationToken token)
    {
        RejectLinkedBackup(file);
        byte[] saved = await ReadBoundedStateBytesAsync(file, token, limit).ConfigureAwait(false);
        if (!saved.AsSpan().SequenceEqual(expected))
            throw new IOException("Original new-selection backup differs from the original state. Preserve both files; the change was not published.");
    }

    private static byte[] ReselectionBackupDigest(byte[] bytes) =>
        Encoding.ASCII.GetBytes(Convert.ToHexString(SHA256.HashData(bytes)) + "\n");

    /// <summary>
    /// Checked before an automatic bundled family update decides to bind the retained backup (it is the only startup
    /// writer that preserves it). Read-only: a damaged backup stays exactly as found, only that update is refused,
    /// and the rest of the profile still starts. Null when the writer would accept the backup.
    /// </summary>
    private async Task<string?> AutomaticUpdateReselectionBackupProblemAsync(byte[]? original, string? boundHash, CancellationToken token)
    {
        // A new profile has no replaced state to preserve; the writer skips the backup as well.
        if (original is null) return null;
        try
        {
            await VerifyRetainedReselectionBackupAsync(original,
                boundHash ?? Convert.ToHexStringLower(SHA256.HashData(original)), token).ConfigureAwait(false);
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Logger?.Warning(error, "The retained original new-selection backup {BackupPath} could not be verified; the automatic bundled family update was blocked and the backup was kept unchanged.",
                PreReselectionBackupPath);
            return PluginActivationProblems.ReselectionBackupUnverified;
        }
    }

    private static void ValidateReselectionBackup(byte[] bytes)
    {
        try
        {
            Envelope envelope = JsonSerializer.Deserialize<Envelope>(bytes, SdkJson.CreateOptions()) ?? throw new JsonException("Null envelope.");
            if (envelope.Payload is null || envelope.Sha256 != Convert.ToHexString(SHA256.HashData(envelope.Payload)))
                throw new JsonException("Backup integrity differs.");
            if (envelope.Version == FormatVersion) ValidateState(ReadPayload<PluginProfileSnapshot>(envelope.Payload));
            else if (envelope.Version == DeliveredFormatVersion)
            {
                BundledProfileDocument document = ReadPayload<BundledProfileDocument>(envelope.Payload);
                ValidateState(document.Profile); BundledCandidateMigration.Validate(document);
            }
            else throw new JsonException("Unsupported backup envelope.");
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException or OverflowException or NullReferenceException)
        { throw new IOException("Original new-selection backup is invalid; state was not published.", exception); }
    }
}
