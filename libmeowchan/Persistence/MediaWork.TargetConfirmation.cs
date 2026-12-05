using System;

namespace MeowChan.Persistence;

public sealed partial record MediaWork
{
    internal bool RequiresTargetConfirmation => string.IsNullOrWhiteSpace(TargetVolume) && Status != MediaWorkStatus.Excluded;

    internal bool CanRequestRetry => Status != MediaWorkStatus.Excluded
        && (RequiresTargetConfirmation || Status != MediaWorkStatus.Succeeded && !ManualAttempt);
}
