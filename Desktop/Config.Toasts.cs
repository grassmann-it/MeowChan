using System;
using MeowChan.Desktop.Feedback;

namespace MeowChan;

public partial class Config
{
    public ToastPosition ToastPosition { get; set; }
    public ToastLevel DownloadToastLevel { get; set; }
    public ToastLevel LibraryToastLevel { get; set; }
    public ToastLevel SourceToastLevel { get; set; }
    public ToastLevel ApplicationToastLevel { get; set; }
    public int ToastVisibleCount { get; set; } = ToastVisibleCountDefault;
    public int ToastMinimumWidth { get; set; } = ToastMinimumWidthDefault;
    public int ToastMaximumWidth { get; set; } = ToastMaximumWidthDefault;

    internal const int ToastVisibleCountDefault = 3;
    internal const int ToastVisibleCountMinimum = 1;
    internal const int ToastVisibleCountMaximum = 6;
    internal const int ToastMinimumWidthDefault = 280;
    internal const int ToastMinimumWidthMinimum = 180;
    internal const int ToastMinimumWidthMaximum = 360;
    internal const int ToastMaximumWidthDefault = 420;
    internal const int ToastMaximumWidthMinimum = ToastMinimumWidthMaximum;
    internal const int ToastMaximumWidthMaximum = 640;

    private void NormalizeLoadedToastSettings()
    {
        if (!Enum.IsDefined(ToastPosition)) ToastPosition = default;
        if (!Enum.IsDefined(DownloadToastLevel)) DownloadToastLevel = default;
        if (!Enum.IsDefined(LibraryToastLevel)) LibraryToastLevel = default;
        if (!Enum.IsDefined(SourceToastLevel)) SourceToastLevel = default;
        if (!Enum.IsDefined(ApplicationToastLevel)) ApplicationToastLevel = default;
        ToastVisibleCount = Math.Clamp(ToastVisibleCount, ToastVisibleCountMinimum, ToastVisibleCountMaximum);
        ToastMinimumWidth = Math.Clamp(ToastMinimumWidth, ToastMinimumWidthMinimum, ToastMinimumWidthMaximum);
        ToastMaximumWidth = Math.Clamp(ToastMaximumWidth, ToastMaximumWidthMinimum, ToastMaximumWidthMaximum);
    }

    private void ValidateToastSettings()
    {
        if (!Enum.IsDefined(ToastPosition)) throw new ArgumentOutOfRangeException(nameof(ToastPosition));
        if (!Enum.IsDefined(DownloadToastLevel)) throw new ArgumentOutOfRangeException(nameof(DownloadToastLevel));
        if (!Enum.IsDefined(LibraryToastLevel)) throw new ArgumentOutOfRangeException(nameof(LibraryToastLevel));
        if (!Enum.IsDefined(SourceToastLevel)) throw new ArgumentOutOfRangeException(nameof(SourceToastLevel));
        if (!Enum.IsDefined(ApplicationToastLevel)) throw new ArgumentOutOfRangeException(nameof(ApplicationToastLevel));
        if (ToastVisibleCount is < ToastVisibleCountMinimum or > ToastVisibleCountMaximum)
            throw new ArgumentOutOfRangeException(nameof(ToastVisibleCount));
        if (ToastMinimumWidth is < ToastMinimumWidthMinimum or > ToastMinimumWidthMaximum)
            throw new ArgumentOutOfRangeException(nameof(ToastMinimumWidth));
        if (ToastMaximumWidth is < ToastMaximumWidthMinimum or > ToastMaximumWidthMaximum)
            throw new ArgumentOutOfRangeException(nameof(ToastMaximumWidth));
    }

    private void CopyToastSettingsFrom(Config source)
    {
        ToastPosition = source.ToastPosition;
        DownloadToastLevel = source.DownloadToastLevel;
        LibraryToastLevel = source.LibraryToastLevel;
        SourceToastLevel = source.SourceToastLevel;
        ApplicationToastLevel = source.ApplicationToastLevel;
        ToastVisibleCount = source.ToastVisibleCount;
        ToastMinimumWidth = source.ToastMinimumWidth;
        ToastMaximumWidth = source.ToastMaximumWidth;
    }
}
