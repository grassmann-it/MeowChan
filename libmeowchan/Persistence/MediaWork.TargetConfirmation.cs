using System;
using System.Text.Json.Serialization;

namespace MeowChan.Persistence;

// Only migrated completions carry this evidence. A null File remembers a formerly successful
// row across a missing mount, even when that journal predates committed asset IDs.
internal sealed record LegacyCompletionTarget(RegularProfileFileIdentity? File, string? Sha256, DateTimeOffset? CheckedAt);

public sealed partial record MediaWork
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal LegacyCompletionTarget? LegacyTarget { get; init; }

    internal bool CanRecoverLegacyTarget => RequiresTargetConfirmation &&
        (Status == MediaWorkStatus.Succeeded || Status == MediaWorkStatus.NeedsIntervention
            && (LegacyTarget != null || !HasFailure && !ManualAttempt && Attempts == 0
                && (CommittedAssetId != null || LastAttemptAt != null)));

    internal bool RequiresTargetConfirmation => string.IsNullOrWhiteSpace(TargetVolume) && Status != MediaWorkStatus.Excluded;

    internal bool NeedsStorageCheck => Status != MediaWorkStatus.Excluded
        && (Status != MediaWorkStatus.Succeeded || RequiresTargetConfirmation || ManualAttempt);

    internal bool IsStorageConfirmationCandidate => Status != MediaWorkStatus.Excluded
        && (RequiresTargetConfirmation || ManualAttempt || Status != MediaWorkStatus.Succeeded && CommittedAssetId != null);

    internal bool CanRequestRetry => Status != MediaWorkStatus.Excluded
        && (RequiresTargetConfirmation || Status != MediaWorkStatus.Succeeded && !ManualAttempt);
}
