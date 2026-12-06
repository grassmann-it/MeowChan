using System;
using System.IO;
using System.Linq;

namespace MeowChan;

public partial class Config
{
    internal const int YtDlpExecutablePathMaximumLength = 4096;
    internal const int YtDlpSocketTimeoutSecondsDefault = 20;
    internal const int YtDlpSocketTimeoutSecondsMinimum = 5;
    internal const int YtDlpSocketTimeoutSecondsMaximum = 300;

    public string? YtDlpExecutablePath { get; set; }
    public int YtDlpSocketTimeoutSeconds { get; set; } = YtDlpSocketTimeoutSecondsDefault;

    internal static string? NormalizeYtDlpExecutablePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.Trim();
    }

    internal static bool IsValidYtDlpExecutablePathSetting(string? value)
    {
        if (value is null) return true;
        return value.Length <= YtDlpExecutablePathMaximumLength
            && !value.Any(char.IsControl)
            && Path.IsPathFullyQualified(value);
    }

    private void NormalizeYtDlp()
    {
        YtDlpExecutablePath = NormalizeYtDlpExecutablePath(YtDlpExecutablePath);
        YtDlpSocketTimeoutSeconds = Math.Clamp(YtDlpSocketTimeoutSeconds,
            YtDlpSocketTimeoutSecondsMinimum, YtDlpSocketTimeoutSecondsMaximum);
    }

    private void ValidateYtDlp()
    {
        if (!IsValidYtDlpExecutablePathSetting(YtDlpExecutablePath))
            throw new ArgumentException("The yt-dlp executable path is invalid.", nameof(YtDlpExecutablePath));
        if (YtDlpSocketTimeoutSeconds is < YtDlpSocketTimeoutSecondsMinimum or > YtDlpSocketTimeoutSecondsMaximum)
            throw new ArgumentOutOfRangeException(nameof(YtDlpSocketTimeoutSeconds));
    }

    private void CopyYtDlpFrom(Config source)
    {
        YtDlpExecutablePath = source.YtDlpExecutablePath;
        YtDlpSocketTimeoutSeconds = source.YtDlpSocketTimeoutSeconds;
    }
}
