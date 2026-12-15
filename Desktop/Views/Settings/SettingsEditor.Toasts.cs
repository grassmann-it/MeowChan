using System.Collections.Generic;
using Avalonia.Controls;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class SettingsEditor
{
    private int _toastPositionIndex;
    private int _downloadToastLevelIndex;
    private int _libraryToastLevelIndex;
    private int _sourceToastLevelIndex;
    private int _applicationToastLevelIndex;
    private decimal? _toastVisibleCount = Config.ToastVisibleCountDefault;
    private decimal? _toastMinimumWidth = Config.ToastMinimumWidthDefault;
    private decimal? _toastMaximumWidth = Config.ToastMaximumWidthDefault;

    public string ToastSettingsHint => Texts.T("toast.settingsHint");
    public string[] ToastPositionChoices => [Texts.T("toast.bottomRight"), Texts.T("toast.topRight"), Texts.T("toast.bottomCenter")];
    public string[] ToastLevelChoices => [Texts.T("toast.important"), Texts.T("toast.successes"), Texts.T("toast.all")];

    public string ToastPositionHint => Texts.T("toast.positionHint");
    public string ToastPositionLabel => Texts.T("toast.position");
    public int ToastPositionIndex
    {
        get => _toastPositionIndex;
        set { if (value is >= 0 and <= 2) SetField(ref _toastPositionIndex, value, nameof(ToastPositionIndex)); }
    }

    public string DownloadToastLevelLabel => Texts.T("toast.downloads");
    public int DownloadToastLevelIndex
    {
        get => _downloadToastLevelIndex;
        set { if (value is >= 0 and <= 2) SetField(ref _downloadToastLevelIndex, value, nameof(DownloadToastLevelIndex)); }
    }

    public string LibraryToastLevelLabel => Texts.T("toast.library");
    public int LibraryToastLevelIndex
    {
        get => _libraryToastLevelIndex;
        set { if (value is >= 0 and <= 2) SetField(ref _libraryToastLevelIndex, value, nameof(LibraryToastLevelIndex)); }
    }

    public string SourceToastLevelLabel => Texts.T("toast.sources");
    public int SourceToastLevelIndex
    {
        get => _sourceToastLevelIndex;
        set { if (value is >= 0 and <= 2) SetField(ref _sourceToastLevelIndex, value, nameof(SourceToastLevelIndex)); }
    }

    public string ApplicationToastLevelLabel => Texts.T("toast.application");
    public int ApplicationToastLevelIndex
    {
        get => _applicationToastLevelIndex;
        set { if (value is >= 0 and <= 2) SetField(ref _applicationToastLevelIndex, value, nameof(ApplicationToastLevelIndex)); }
    }

    public string ToastVisibleCountLabel => Texts.T("toast.count");
    public string ToastVisibleCountHint => Texts.T("toast.countHint", Config.ToastVisibleCountDefault, Config.ToastVisibleCountMinimum, Config.ToastVisibleCountMaximum);
    public string ToastVisibleCountHelp => FieldHelp(nameof(ToastVisibleCountInput), ToastVisibleCountHint);
    public decimal ToastVisibleCountMinimum => Config.ToastVisibleCountMinimum;
    public decimal ToastVisibleCountMaximum => Config.ToastVisibleCountMaximum;
    public decimal? ToastVisibleCount { get => _toastVisibleCount; set => SetField(ref _toastVisibleCount, value, nameof(ToastVisibleCount)); }

    public string ToastMinimumWidthLabel => Texts.T("toast.minWidth");
    public string ToastMinimumWidthHint => Texts.T("toast.minWidthHint", Config.ToastMinimumWidthDefault, Config.ToastMinimumWidthMinimum, Config.ToastMinimumWidthMaximum);
    public string ToastMinimumWidthHelp => FieldHelp(nameof(ToastMinimumWidthInput), ToastMinimumWidthHint);
    public decimal ToastMinimumWidthMinimum => Config.ToastMinimumWidthMinimum;
    public decimal ToastMinimumWidthMaximum => Config.ToastMinimumWidthMaximum;
    public decimal? ToastMinimumWidth { get => _toastMinimumWidth; set => SetField(ref _toastMinimumWidth, value, nameof(ToastMinimumWidth)); }

    public string ToastMaximumWidthLabel => Texts.T("toast.maxWidth");
    public string ToastMaximumWidthHint => Texts.T("toast.maxWidthHint", Config.ToastMaximumWidthDefault, Config.ToastMaximumWidthMinimum, Config.ToastMaximumWidthMaximum);
    public string ToastMaximumWidthHelp => FieldHelp(nameof(ToastMaximumWidthInput), ToastMaximumWidthHint);
    public decimal ToastMaximumWidthMinimum => Config.ToastMaximumWidthMinimum;
    public decimal ToastMaximumWidthMaximum => Config.ToastMaximumWidthMaximum;
    public decimal? ToastMaximumWidth { get => _toastMaximumWidth; set => SetField(ref _toastMaximumWidth, value, nameof(ToastMaximumWidth)); }

    private void LoadToastDraft(Config config)
    {
        ToastPositionIndex = (int)config.ToastPosition;
        DownloadToastLevelIndex = (int)config.DownloadToastLevel;
        LibraryToastLevelIndex = (int)config.LibraryToastLevel;
        SourceToastLevelIndex = (int)config.SourceToastLevel;
        ApplicationToastLevelIndex = (int)config.ApplicationToastLevel;
        ToastVisibleCount = config.ToastVisibleCount;
        ResetNumber(ToastVisibleCountInput, config.ToastVisibleCount);
        ToastMinimumWidth = config.ToastMinimumWidth;
        ResetNumber(ToastMinimumWidthInput, config.ToastMinimumWidth);
        ToastMaximumWidth = config.ToastMaximumWidth;
        ResetNumber(ToastMaximumWidthInput, config.ToastMaximumWidth);
    }

    private void ApplyToastDraft(Config config)
    {
        config.ToastPosition = (ToastPosition)ToastPositionIndex;
        config.DownloadToastLevel = (ToastLevel)DownloadToastLevelIndex;
        config.LibraryToastLevel = (ToastLevel)LibraryToastLevelIndex;
        config.SourceToastLevel = (ToastLevel)SourceToastLevelIndex;
        config.ApplicationToastLevel = (ToastLevel)ApplicationToastLevelIndex;
        config.ToastVisibleCount = GetInteger(ToastVisibleCount, ToastVisibleCountLabel, Config.ToastVisibleCountMinimum, Config.ToastVisibleCountMaximum);
        config.ToastMinimumWidth = GetInteger(ToastMinimumWidth, ToastMinimumWidthLabel, Config.ToastMinimumWidthMinimum, Config.ToastMinimumWidthMaximum);
        config.ToastMaximumWidth = GetInteger(ToastMaximumWidth, ToastMaximumWidthLabel, Config.ToastMaximumWidthMinimum, Config.ToastMaximumWidthMaximum);
    }

    private bool ToastDraftChanged =>
        ToastPositionIndex != (int)_config.ToastPosition
        || DownloadToastLevelIndex != (int)_config.DownloadToastLevel
        || LibraryToastLevelIndex != (int)_config.LibraryToastLevel
        || SourceToastLevelIndex != (int)_config.SourceToastLevel
        || ApplicationToastLevelIndex != (int)_config.ApplicationToastLevel
        || NumberDraftChanged(ToastVisibleCountInput, ToastVisibleCount, _config.ToastVisibleCount)
        || NumberDraftChanged(ToastMinimumWidthInput, ToastMinimumWidth, _config.ToastMinimumWidth)
        || NumberDraftChanged(ToastMaximumWidthInput, ToastMaximumWidth, _config.ToastMaximumWidth);

    private void RaiseToastTextsChanged()
    {
        Raise([nameof(ToastSettingsHint),
            nameof(ToastPositionChoices), nameof(ToastLevelChoices),
            nameof(ToastPositionIndex), nameof(ToastPositionLabel), nameof(ToastPositionHint),
            nameof(DownloadToastLevelIndex), nameof(DownloadToastLevelLabel),
            nameof(LibraryToastLevelIndex), nameof(LibraryToastLevelLabel),
            nameof(SourceToastLevelIndex), nameof(SourceToastLevelLabel),
            nameof(ApplicationToastLevelIndex), nameof(ApplicationToastLevelLabel),
            nameof(ToastVisibleCountLabel), nameof(ToastVisibleCountHint),
            nameof(ToastMinimumWidthLabel), nameof(ToastMinimumWidthHint),
            nameof(ToastMaximumWidthLabel), nameof(ToastMaximumWidthHint)]);
        RaiseToastHelpChanged();
    }

    private void RaiseToastHelpChanged() =>
        Raise([nameof(ToastVisibleCountHelp), nameof(ToastMinimumWidthHelp), nameof(ToastMaximumWidthHelp)]);

    private IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> ToastNumericFields()
    {
        yield return (ToastVisibleCountInput, ToastVisibleCount, ToastVisibleCountLabel, string.Empty, ToastVisibleCountMinimum, ToastVisibleCountMaximum, true);
        yield return (ToastMinimumWidthInput, ToastMinimumWidth, ToastMinimumWidthLabel, string.Empty, ToastMinimumWidthMinimum, ToastMinimumWidthMaximum, true);
        yield return (ToastMaximumWidthInput, ToastMaximumWidth, ToastMaximumWidthLabel, string.Empty, ToastMaximumWidthMinimum, ToastMaximumWidthMaximum, true);
    }
}
