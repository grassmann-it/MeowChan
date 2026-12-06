using System;

namespace MeowChan;

public partial class Config
{
    internal const int ClipboardPollIntervalSecondsDefault = 2, ClipboardPollIntervalSecondsMinimum = 1, ClipboardPollIntervalSecondsMaximum = 60;
    internal const int AdmissionDuplicateLinkLimitDefault = 5, AdmissionDuplicateLinkLimitMinimum = 1, AdmissionDuplicateLinkLimitMaximum = 50;
    internal const int AdmissionRevealMillisecondsDefault = 8000, AdmissionRevealMillisecondsMinimum = 1000, AdmissionRevealMillisecondsMaximum = 60000;

    public int ClipboardPollIntervalSeconds { get; set; } = ClipboardPollIntervalSecondsDefault;
    public int AdmissionDuplicateLinkLimit { get; set; } = AdmissionDuplicateLinkLimitDefault;
    public int AdmissionRevealMilliseconds { get; set; } = AdmissionRevealMillisecondsDefault;

    internal readonly record struct IntakeLimitOptions(int ClipboardPollIntervalSeconds, int AdmissionDuplicateLinkLimit, int AdmissionRevealMilliseconds)
    {
        internal IntakeLimitOptions Clamped() => new(
            Math.Clamp(ClipboardPollIntervalSeconds, ClipboardPollIntervalSecondsMinimum, ClipboardPollIntervalSecondsMaximum),
            Math.Clamp(AdmissionDuplicateLinkLimit, AdmissionDuplicateLinkLimitMinimum, AdmissionDuplicateLinkLimitMaximum),
            Math.Clamp(AdmissionRevealMilliseconds, AdmissionRevealMillisecondsMinimum, AdmissionRevealMillisecondsMaximum));
    }

    internal IntakeLimitOptions GetIntakeLimitOptions() =>
        new(ClipboardPollIntervalSeconds, AdmissionDuplicateLinkLimit, AdmissionRevealMilliseconds);

    internal void SetIntakeLimitOptions(IntakeLimitOptions options)
    {
        ClipboardPollIntervalSeconds = options.ClipboardPollIntervalSeconds;
        AdmissionDuplicateLinkLimit = options.AdmissionDuplicateLinkLimit;
        AdmissionRevealMilliseconds = options.AdmissionRevealMilliseconds;
    }
}
