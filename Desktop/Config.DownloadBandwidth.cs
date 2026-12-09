using System;
using System.Text.Json;

namespace MeowChan;

public partial class Config
{
    internal const int BytesPerMiB = 1024 * 1024;
    internal const int BandwidthLimiterDefaultMiB = 5;
    private const long PreviousBandwidthLimiterDefaultBytes = BytesPerMiB;
    internal const int BandwidthLimiterMinimumMiB = 0;
    internal const int BandwidthLimiterMaximumMiB = 100_000;
    internal const long BandwidthLimiterMinimumBytes = BandwidthLimiterMinimumMiB * (long)BytesPerMiB;
    internal const long BandwidthLimiterMaximumBytes = BandwidthLimiterMaximumMiB * (long)BytesPerMiB;

    /// <summary>Combined download rate in bytes per second; zero means unlimited. Edited in MiB/s.</summary>
    public long BandwidthLimiter { get; set; } = BandwidthLimiterDefaultMiB * (long)BytesPerMiB;

    internal void MigrateMissingBandwidthLimiter(JsonElement settings)
    {
        // A stored settings document without an explicit limit used the previous default.
        if (!settings.TryGetProperty(nameof(BandwidthLimiter), out _))
            BandwidthLimiter = PreviousBandwidthLimiterDefaultBytes;
    }

    internal static bool TryConvertBandwidthMiB(decimal rate, out long bytesPerSecond)
    {
        bytesPerSecond = 0;
        if (rate is < BandwidthLimiterMinimumMiB or > BandwidthLimiterMaximumMiB) return false;

        decimal bytes = rate * BytesPerMiB;
        // Do not let a positive rate truncate to the unlimited sentinel.
        if (bytes is > 0 and < 1) return false;
        bytesPerSecond = (long)bytes;
        return true;
    }

    // A decimal parser can round a nonzero digit beyond its precision down to zero.
    internal static bool IsBandwidthRoundedToZero(string? text, decimal rate) =>
        rate == 0 && text.AsSpan().IndexOfAny("123456789".AsSpan()) >= 0;
}
