using System;

namespace MeowChan;

public partial class Config
{
    internal const int ReaderHoverVideoDelayMsDefault = 250, ReaderHoverVideoDelayMsMinimum = 100, ReaderHoverVideoDelayMsMaximum = 2000;
    internal const int ReaderHoverVideoMaxFileMiBDefault = 16, ReaderHoverVideoMaxFileMiBMinimum = 1, ReaderHoverVideoMaxFileMiBMaximum = 128;
    internal const int ReaderHoverVideoMaxMegapixelsDefault = 2, ReaderHoverVideoMaxMegapixelsMinimum = 1, ReaderHoverVideoMaxMegapixelsMaximum = 16;
    internal const int ReaderHoverVideoIntervalDefault = 10, ReaderHoverVideoIntervalMinimum = 1, ReaderHoverVideoIntervalMaximum = 100;
    internal const string ReaderHoverVideoPercent = "Percent", ReaderHoverVideoSeconds = "Seconds";

    public bool ReaderHoverVideoAutoplay { get; set; } = true;
    public int ReaderHoverVideoDelayMs { get; set; } = ReaderHoverVideoDelayMsDefault;
    public int ReaderHoverVideoMaxFileMiB { get; set; } = ReaderHoverVideoMaxFileMiBDefault;
    public int ReaderHoverVideoMaxMegapixels { get; set; } = ReaderHoverVideoMaxMegapixelsDefault;
    public int ReaderHoverVideoInterval { get; set; } = ReaderHoverVideoIntervalDefault;
    public string ReaderHoverVideoIntervalMode { get => _readerHoverVideoIntervalMode; set => _readerHoverVideoIntervalMode =
        string.Equals(value, ReaderHoverVideoSeconds, StringComparison.OrdinalIgnoreCase) ? ReaderHoverVideoSeconds : ReaderHoverVideoPercent; }
    private string _readerHoverVideoIntervalMode = ReaderHoverVideoPercent;

    private void ClampReaderHoverVideo()
    {
        ReaderHoverVideoDelayMs = Math.Clamp(ReaderHoverVideoDelayMs, ReaderHoverVideoDelayMsMinimum, ReaderHoverVideoDelayMsMaximum);
        ReaderHoverVideoMaxFileMiB = Math.Clamp(ReaderHoverVideoMaxFileMiB, ReaderHoverVideoMaxFileMiBMinimum, ReaderHoverVideoMaxFileMiBMaximum);
        ReaderHoverVideoMaxMegapixels = Math.Clamp(ReaderHoverVideoMaxMegapixels, ReaderHoverVideoMaxMegapixelsMinimum, ReaderHoverVideoMaxMegapixelsMaximum);
        ReaderHoverVideoInterval = Math.Clamp(ReaderHoverVideoInterval, ReaderHoverVideoIntervalMinimum, ReaderHoverVideoIntervalMaximum);
    }

    private void ValidateReaderHoverVideo()
    {
        if (ReaderHoverVideoDelayMs is < ReaderHoverVideoDelayMsMinimum or > ReaderHoverVideoDelayMsMaximum)
            throw new ArgumentOutOfRangeException(nameof(ReaderHoverVideoDelayMs));
        if (ReaderHoverVideoMaxFileMiB is < ReaderHoverVideoMaxFileMiBMinimum or > ReaderHoverVideoMaxFileMiBMaximum)
            throw new ArgumentOutOfRangeException(nameof(ReaderHoverVideoMaxFileMiB));
        if (ReaderHoverVideoMaxMegapixels is < ReaderHoverVideoMaxMegapixelsMinimum or > ReaderHoverVideoMaxMegapixelsMaximum)
            throw new ArgumentOutOfRangeException(nameof(ReaderHoverVideoMaxMegapixels));
        if (ReaderHoverVideoInterval is < ReaderHoverVideoIntervalMinimum or > ReaderHoverVideoIntervalMaximum)
            throw new ArgumentOutOfRangeException(nameof(ReaderHoverVideoInterval));
    }

    private void CopyReaderHoverVideoFrom(Config source)
    {
        ReaderHoverVideoAutoplay = source.ReaderHoverVideoAutoplay;
        ReaderHoverVideoDelayMs = source.ReaderHoverVideoDelayMs;
        ReaderHoverVideoMaxFileMiB = source.ReaderHoverVideoMaxFileMiB;
        ReaderHoverVideoMaxMegapixels = source.ReaderHoverVideoMaxMegapixels;
        ReaderHoverVideoInterval = source.ReaderHoverVideoInterval;
        ReaderHoverVideoIntervalMode = source.ReaderHoverVideoIntervalMode;
    }
}
