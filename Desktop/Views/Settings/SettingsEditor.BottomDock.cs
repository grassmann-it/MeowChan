using System.Collections.Generic;
using Avalonia.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

/// <summary>
/// Draft binding for the limits of the bottom dock in the Interface section (BD-02): the default height of the half-size dock, its
/// minimum height and the largest share of the content height it may take. What a view remembers about its dock (state, height,
/// active tab) is a view preference (<see cref="Config.BottomDockViews"/>): no editor shows it, and saving a draft leaves it alone.
/// </summary>
public partial class SettingsEditor
{
    private decimal? _bottomDockDefaultHeight = Config.BottomDockDefaultHeightDefault;
    private decimal? _bottomDockMinHeight = Config.BottomDockMinHeightDefault;
    private decimal? _bottomDockMaxHeightPercent = Config.BottomDockMaxHeightPercentDefault;

    public decimal? BottomDockDefaultHeight
    {
        get => _bottomDockDefaultHeight;
        set => SetField(ref _bottomDockDefaultHeight, value, nameof(BottomDockDefaultHeight));
    }

    public decimal? BottomDockMinHeight
    {
        get => _bottomDockMinHeight;
        set => SetField(ref _bottomDockMinHeight, value, nameof(BottomDockMinHeight));
    }

    public decimal? BottomDockMaxHeightPercent
    {
        get => _bottomDockMaxHeightPercent;
        set => SetField(ref _bottomDockMaxHeightPercent, value, nameof(BottomDockMaxHeightPercent));
    }

    public string BottomDockLabel => Texts.T("bottomDock.name");

    public decimal BottomDockDefaultHeightMinimum => Config.BottomDockDefaultHeightMinimum;
    public decimal BottomDockDefaultHeightMaximum => Config.BottomDockDefaultHeightMaximum;
    public string BottomDockDefaultHeightLabel => Texts.T("settings.bottomDock.defaultHeight");
    public string BottomDockDefaultHeightHint => Texts.T("settings.bottomDock.defaultHeightHint",
        Config.BottomDockDefaultHeightDefault, Config.BottomDockDefaultHeightMinimum, Config.BottomDockDefaultHeightMaximum);
    public string BottomDockDefaultHeightHelp => FieldHelp(nameof(BottomDockDefaultHeightInput), BottomDockDefaultHeightHint);

    public decimal BottomDockMinHeightMinimum => Config.BottomDockMinHeightMinimum;
    public decimal BottomDockMinHeightMaximum => Config.BottomDockMinHeightMaximum;
    public string BottomDockMinHeightLabel => Texts.T("settings.bottomDock.minHeight");
    public string BottomDockMinHeightHint => Texts.T("settings.bottomDock.minHeightHint",
        Config.BottomDockMinHeightDefault, Config.BottomDockMinHeightMinimum, Config.BottomDockMinHeightMaximum);
    public string BottomDockMinHeightHelp => FieldHelp(nameof(BottomDockMinHeightInput), BottomDockMinHeightHint);

    public decimal BottomDockMaxHeightPercentMinimum => Config.BottomDockMaxHeightPercentMinimum;
    public decimal BottomDockMaxHeightPercentMaximum => Config.BottomDockMaxHeightPercentMaximum;
    public string BottomDockMaxHeightPercentLabel => Texts.T("settings.bottomDock.maxHeightPercent");
    public string BottomDockMaxHeightPercentHint => Texts.T("settings.bottomDock.maxHeightPercentHint",
        Config.BottomDockMaxHeightPercentDefault, Config.BottomDockMaxHeightPercentMinimum, Config.BottomDockMaxHeightPercentMaximum);
    public string BottomDockMaxHeightPercentHelp => FieldHelp(nameof(BottomDockMaxHeightPercentInput), BottomDockMaxHeightPercentHint);

    /// <summary>The draft from the saved or the default values (start, discard, save, section reset); the rejected text goes with them.</summary>
    private void LoadBottomDockDraft(Config config)
    {
        BottomDockDefaultHeight = config.BottomDockDefaultHeight;
        BottomDockMinHeight = config.BottomDockMinHeight;
        BottomDockMaxHeightPercent = config.BottomDockMaxHeightPercent;
        ResetNumber(BottomDockDefaultHeightInput, config.BottomDockDefaultHeight);
        ResetNumber(BottomDockMinHeightInput, config.BottomDockMinHeight);
        ResetNumber(BottomDockMaxHeightPercentInput, config.BottomDockMaxHeightPercent);
    }

    private void ApplyBottomDockDraft(Config candidate)
    {
        candidate.BottomDockDefaultHeight = GetInteger(BottomDockDefaultHeight, BottomDockDefaultHeightLabel,
            Config.BottomDockDefaultHeightMinimum, Config.BottomDockDefaultHeightMaximum);
        candidate.BottomDockMinHeight = GetInteger(BottomDockMinHeight, BottomDockMinHeightLabel,
            Config.BottomDockMinHeightMinimum, Config.BottomDockMinHeightMaximum);
        candidate.BottomDockMaxHeightPercent = GetInteger(BottomDockMaxHeightPercent, BottomDockMaxHeightPercentLabel,
            Config.BottomDockMaxHeightPercentMinimum, Config.BottomDockMaxHeightPercentMaximum);
    }

    // The labels name the units (px and %), so the fields carry no unit of their own.
    private IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> BottomDockNumericFields()
    {
        yield return (BottomDockDefaultHeightInput, BottomDockDefaultHeight, BottomDockDefaultHeightLabel, string.Empty,
            Config.BottomDockDefaultHeightMinimum, Config.BottomDockDefaultHeightMaximum, true);
        yield return (BottomDockMinHeightInput, BottomDockMinHeight, BottomDockMinHeightLabel, string.Empty,
            Config.BottomDockMinHeightMinimum, Config.BottomDockMinHeightMaximum, true);
        yield return (BottomDockMaxHeightPercentInput, BottomDockMaxHeightPercent, BottomDockMaxHeightPercentLabel, "%",
            Config.BottomDockMaxHeightPercentMinimum, Config.BottomDockMaxHeightPercentMaximum, true);
    }

    /// <summary>
    /// The default height is what Enter, a double-click on the grip and a new profile use, so it cannot lie below the smallest
    /// height the dock may have. The rule shows at the default height, after both fields passed their range check.
    /// </summary>
    private void ValidateBottomDockOrder()
    {
        if (BottomDockDefaultHeightInputError.IsVisible || BottomDockMinHeightInputError.IsVisible
            || BottomDockDefaultHeight >= BottomDockMinHeight) return;
        string Message() => Texts.T("settings.bottomDock.defaultBelowMinimum",
            BottomDockDefaultHeight.GetValueOrDefault(), BottomDockMinHeight.GetValueOrDefault());
        BottomDockDefaultHeightInputError.Text = Message();
        BottomDockDefaultHeightInputError.IsVisible = true;
        SetFieldErrorHelp(BottomDockDefaultHeightInput, Message);
        _firstInvalidInput ??= BottomDockDefaultHeightInput;
    }

    private void NotifyBottomDockHelpChanged() => Raise(
        [nameof(BottomDockDefaultHeightHelp), nameof(BottomDockMinHeightHelp), nameof(BottomDockMaxHeightPercentHelp)]);

    private void RaiseBottomDockTextsChanged() => Raise(
    [
        nameof(BottomDockLabel),
        nameof(BottomDockDefaultHeightLabel), nameof(BottomDockDefaultHeightHint), nameof(BottomDockDefaultHeightHelp),
        nameof(BottomDockMinHeightLabel), nameof(BottomDockMinHeightHint), nameof(BottomDockMinHeightHelp),
        nameof(BottomDockMaxHeightPercentLabel), nameof(BottomDockMaxHeightPercentHint), nameof(BottomDockMaxHeightPercentHelp)
    ]);
}
