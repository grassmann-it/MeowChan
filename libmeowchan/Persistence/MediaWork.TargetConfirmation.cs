using System;
using System.Text.Json.Serialization;

namespace MeowChan.Persistence;

// Only migrated completions carry this evidence. A null File remembers a formerly successful
// row across a missing mount, even when that journal predates committed asset IDs. Mismatch is the
// identity of a file at the saved path whose bytes were measured and did not match: while that
// file is unchanged, the startup pass leaves the row for explicit confirmation instead of hashing
// it again at every start. Rows written before 1.2.0 have none and are measured once more.
internal sealed record LegacyCompletionTarget(RegularProfileFileIdentity? File, string? Sha256, DateTimeOffset? CheckedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RegularProfileFileIdentity? Mismatch = null)
{
    /// <summary>The saved file is still the one whose bytes were measured as not matching.</summary>
    internal bool IsKnownMismatch(string path) => Mismatch is { } failed
        && !string.IsNullOrWhiteSpace(path) && RegularProfileFile.TryGetIdentity(path) == failed;
}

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
