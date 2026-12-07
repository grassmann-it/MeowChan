namespace MeowChan;

public partial class Config
{
    internal const int ReaderProjectionMiBDefault = 16, ReaderProjectionMiBMinimum = 0, ReaderProjectionMiBMaximum = 64;
    internal const int PerfHistoryMiBDefault = 8, PerfHistoryMiBMinimum = 1, PerfHistoryMiBMaximum = 32;
    internal const int ToastPopupMiBDefault = 2, ToastPopupMiBMinimum = 0, ToastPopupMiBMaximum = 16;

    public int ReaderProjectionMiB { get; set; } = ReaderProjectionMiBDefault;
    public int PerfHistoryMiB { get; set; } = PerfHistoryMiBDefault;
    public int ToastPopupMiB { get; set; } = ToastPopupMiBDefault;
}
