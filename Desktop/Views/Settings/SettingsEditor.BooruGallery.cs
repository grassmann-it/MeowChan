using System.Collections.Generic;
using Avalonia.Controls;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class SettingsEditor
{
    private decimal? _booruVideoAutoplayMaxMiB;
    public decimal? BooruVideoAutoplayMaxMiB
    {
        get => _booruVideoAutoplayMaxMiB;
        set => SetField(ref _booruVideoAutoplayMaxMiB, value, nameof(BooruVideoAutoplayMaxMiB));
    }
    public int BooruVideoAutoplayMaxMiBMinimum => Config.BooruVideoAutoplayMaxMiBMinimum;
    public int BooruVideoAutoplayMaxMiBMaximum => Config.BooruVideoAutoplayMaxMiBMaximum;
    public string BooruVideoAutoplayMaxMiBLabel => Texts.T("settings.limits.booruVideoAutoplayMaxMiB");
    public string BooruVideoAutoplayMaxMiBHint => Texts.T("settings.limits.booruVideoAutoplayMaxMiB.hint") + " "
        + DefaultAndRange(ResetDefaults.Values.BooruVideoAutoplayMaxMiB, BooruVideoAutoplayMaxMiBMinimum, BooruVideoAutoplayMaxMiBMaximum, "MiB");
    public string BooruVideoAutoplayMaxMiBHelp => FieldHelp(nameof(BooruVideoAutoplayMaxMiBInput), BooruVideoAutoplayMaxMiBHint);

    private decimal? _booruGalleryMaximumPixels;
    public decimal? BooruGalleryMaximumPixels { get => _booruGalleryMaximumPixels; set => SetField(ref _booruGalleryMaximumPixels, value, nameof(BooruGalleryMaximumPixels)); }
    public int BooruGalleryMaximumPixelsMinimum => Config.BooruGalleryMaximumPixelsMinimum;
    public int BooruGalleryMaximumPixelsMaximum => Config.BooruGalleryMaximumPixelsMaximum;
    public string BooruGalleryMaximumPixelsLabel => Texts.T("settings.limits.booruGalleryMaximumPixels");
    public string BooruGalleryMaximumPixelsHint => Texts.T("settings.limits.booruGalleryMaximumPixels.hint") + " "
        + DefaultAndRange(ResetDefaults.Values.BooruGalleryMaximumPixels, BooruGalleryMaximumPixelsMinimum, BooruGalleryMaximumPixelsMaximum);
    public string BooruGalleryMaximumPixelsHelp => FieldHelp(nameof(BooruGalleryMaximumPixelsInput), BooruGalleryMaximumPixelsHint);

    private decimal? _booruGalleryMaximumWidth;
    public decimal? BooruGalleryMaximumWidth { get => _booruGalleryMaximumWidth; set => SetField(ref _booruGalleryMaximumWidth, value, nameof(BooruGalleryMaximumWidth)); }
    public int BooruGalleryMaximumWidthMinimum => Config.BooruGalleryMaximumWidthMinimum;
    public int BooruGalleryMaximumWidthMaximum => Config.BooruGalleryMaximumWidthMaximum;
    public string BooruGalleryMaximumWidthLabel => Texts.T("settings.limits.booruGalleryMaximumWidth");
    public string BooruGalleryMaximumWidthHint => Texts.T("settings.limits.booruGalleryMaximumWidth.hint") + " "
        + DefaultAndRange(ResetDefaults.Values.BooruGalleryMaximumWidth, BooruGalleryMaximumWidthMinimum, BooruGalleryMaximumWidthMaximum);
    public string BooruGalleryMaximumWidthHelp => FieldHelp(nameof(BooruGalleryMaximumWidthInput), BooruGalleryMaximumWidthHint);

    private decimal? _booruGalleryTimeoutSeconds;
    public decimal? BooruGalleryTimeoutSeconds { get => _booruGalleryTimeoutSeconds; set => SetField(ref _booruGalleryTimeoutSeconds, value, nameof(BooruGalleryTimeoutSeconds)); }
    public int BooruGalleryTimeoutSecondsMinimum => Config.BooruGalleryTimeoutSecondsMinimum;
    public int BooruGalleryTimeoutSecondsMaximum => Config.BooruGalleryTimeoutSecondsMaximum;
    public string BooruGalleryTimeoutSecondsLabel => Texts.T("settings.limits.booruGalleryTimeoutSeconds");
    public string BooruGalleryTimeoutSecondsHint => Texts.T("settings.limits.booruGalleryTimeoutSeconds.hint") + " "
        + DefaultAndRange(ResetDefaults.Values.BooruGalleryTimeoutSeconds, BooruGalleryTimeoutSecondsMinimum, BooruGalleryTimeoutSecondsMaximum);
    public string BooruGalleryTimeoutSecondsHelp => FieldHelp(nameof(BooruGalleryTimeoutSecondsInput), BooruGalleryTimeoutSecondsHint);

    private decimal? _booruGalleryDockHeight;
    private bool _booruGalleryDockOpen;
    private int _booruGalleryDockViewIndex;

    public decimal? BooruGalleryDockHeight
    {
        get => _booruGalleryDockHeight;
        set => SetField(ref _booruGalleryDockHeight, value, nameof(BooruGalleryDockHeight));
    }

    public bool BooruGalleryDockOpen
    {
        get => _booruGalleryDockOpen;
        set => SetField(ref _booruGalleryDockOpen, value, nameof(BooruGalleryDockOpen));
    }

    public int BooruGalleryDockViewIndex
    {
        get => _booruGalleryDockViewIndex;
        set
        {
            if (value is 0 or 1) SetField(ref _booruGalleryDockViewIndex, value, nameof(BooruGalleryDockViewIndex));
        }
    }

    public int BooruGalleryDockHeightMinimum => Config.BooruGalleryDockHeightMinimum;
    public int BooruGalleryDockHeightMaximum => Config.BooruGalleryDockHeightMaximum;
    public string BooruGalleryDockHeightLabel => Texts.T("settings.booruGallery.dockHeight");
    public string BooruGalleryDockHeightHint => Texts.T("settings.booruGallery.dockHeight.hint",
        Config.BooruGalleryDockHeightDefault, BooruGalleryDockHeightMinimum, BooruGalleryDockHeightMaximum);
    public string BooruGalleryDockHeightHelp => FieldHelp(nameof(BooruGalleryDockHeightInput), BooruGalleryDockHeightHint);
    public string BooruGalleryDockOpenLabel => Texts.T("settings.booruGallery.dockOpen");
    public string BooruGalleryDockOpenHint => Texts.T("settings.booruGallery.dockOpen.hint");
    public string BooruGalleryDockViewLabel => Texts.T("settings.booruGallery.dockView");
    public string BooruGalleryDockViewHint => Texts.T("settings.booruGallery.dockView.hint");
    public string[] BooruGalleryDockViewChoices => [Texts.T(BooruGalleryHitsDock.TilesText), Texts.T(BooruGalleryHitsDock.ListText)];

    // E2: the bar as this draft loaded it (start, discard, after a save). A reset edits the draft and keeps it.
    private int _initialBooruDockHeight = Config.BooruGalleryDockHeightDefault;
    private bool _initialBooruDockOpen;
    private BooruGalleryDockView _initialBooruDockView;

    /// <summary>
    /// The Booru view changed the bar's open state, view or height directly (toggle, view switch, drag). A box the person has not touched
    /// follows that value together with its baseline, so a later reset to the default differs from the baseline and takes effect, and an
    /// explicit choice of the value shown is not lost. A box already changed is an unsaved draft and stays (E2).
    /// </summary>
    internal void RefreshConfirmedBooruGalleryDock()
    {
        if (_isClosed) return;
        if (BooruGalleryDockHeight == _initialBooruDockHeight)
        {
            _initialBooruDockHeight = _config.BooruGalleryDockHeight;
            BooruGalleryDockHeight = _config.BooruGalleryDockHeight;
            ResetNumber(BooruGalleryDockHeightInput, _config.BooruGalleryDockHeight);
        }
        if (BooruGalleryDockOpen == _initialBooruDockOpen)
        {
            _initialBooruDockOpen = _config.BooruGalleryDockOpen;
            BooruGalleryDockOpen = _config.BooruGalleryDockOpen;
        }
        int viewIndex = _config.BooruGalleryDockView == BooruGalleryDockView.List ? 1 : 0;
        if (BooruGalleryDockViewIndex == (_initialBooruDockView == BooruGalleryDockView.List ? 1 : 0))
        {
            _initialBooruDockView = _config.BooruGalleryDockView;
            BooruGalleryDockViewIndex = viewIndex;
        }
    }

    private void LoadBooruGalleryDraft(Config config, bool captureBaseline = true)
    {
        if (captureBaseline)
        {
            _initialBooruDockHeight = config.BooruGalleryDockHeight;
            _initialBooruDockOpen = config.BooruGalleryDockOpen;
            _initialBooruDockView = config.BooruGalleryDockView;
        }
        BooruVideoAutoplayMaxMiB = config.BooruVideoAutoplayMaxMiB;
        ResetNumber(BooruVideoAutoplayMaxMiBInput, config.BooruVideoAutoplayMaxMiB);
        BooruGalleryDockHeight = config.BooruGalleryDockHeight;
        ResetNumber(BooruGalleryDockHeightInput, config.BooruGalleryDockHeight);
        BooruGalleryDockOpen = config.BooruGalleryDockOpen;
        BooruGalleryDockViewIndex = config.BooruGalleryDockView == BooruGalleryDockView.List ? 1 : 0;
        BooruGalleryMaximumPixels = config.BooruGalleryMaximumPixels;
        ResetNumber(BooruGalleryMaximumPixelsInput, config.BooruGalleryMaximumPixels);
        BooruGalleryMaximumWidth = config.BooruGalleryMaximumWidth;
        ResetNumber(BooruGalleryMaximumWidthInput, config.BooruGalleryMaximumWidth);
        BooruGalleryTimeoutSeconds = config.BooruGalleryTimeoutSeconds;
        ResetNumber(BooruGalleryTimeoutSecondsInput, config.BooruGalleryTimeoutSeconds);
    }

    private void ApplyBooruGalleryDraft(Config candidate)
    {
        candidate.BooruVideoAutoplayMaxMiB = GetInteger(BooruVideoAutoplayMaxMiB, BooruVideoAutoplayMaxMiBLabel,
            BooruVideoAutoplayMaxMiBMinimum, BooruVideoAutoplayMaxMiBMaximum);
        candidate.BooruGalleryDockHeight = GetInteger(BooruGalleryDockHeight, BooruGalleryDockHeightLabel, BooruGalleryDockHeightMinimum, BooruGalleryDockHeightMaximum);
        candidate.BooruGalleryDockOpen = BooruGalleryDockOpen;
        candidate.BooruGalleryDockView = BooruGalleryDockViewIndex == 1 ? BooruGalleryDockView.List : BooruGalleryDockView.Tiles;
        candidate.SettingsBaselineBooruDockHeight = _initialBooruDockHeight;
        candidate.SettingsBaselineBooruDockOpen = _initialBooruDockOpen;
        candidate.SettingsBaselineBooruDockView = _initialBooruDockView;
        candidate.BooruGalleryMaximumPixels = GetInteger(BooruGalleryMaximumPixels, BooruGalleryMaximumPixelsLabel, BooruGalleryMaximumPixelsMinimum, BooruGalleryMaximumPixelsMaximum);
        candidate.BooruGalleryMaximumWidth = GetInteger(BooruGalleryMaximumWidth, BooruGalleryMaximumWidthLabel, BooruGalleryMaximumWidthMinimum, BooruGalleryMaximumWidthMaximum);
        candidate.BooruGalleryTimeoutSeconds = GetInteger(BooruGalleryTimeoutSeconds, BooruGalleryTimeoutSecondsLabel, BooruGalleryTimeoutSecondsMinimum, BooruGalleryTimeoutSecondsMaximum);
    }

    private IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> BooruGalleryNumericFields()
    {
        yield return (BooruVideoAutoplayMaxMiBInput, BooruVideoAutoplayMaxMiB, BooruVideoAutoplayMaxMiBLabel, string.Empty,
            BooruVideoAutoplayMaxMiBMinimum, BooruVideoAutoplayMaxMiBMaximum, true);
        yield return (BooruGalleryDockHeightInput, BooruGalleryDockHeight, BooruGalleryDockHeightLabel, "DIP", BooruGalleryDockHeightMinimum, BooruGalleryDockHeightMaximum, true);
        yield return (BooruGalleryMaximumPixelsInput, BooruGalleryMaximumPixels, BooruGalleryMaximumPixelsLabel, string.Empty, BooruGalleryMaximumPixelsMinimum, BooruGalleryMaximumPixelsMaximum, true);
        yield return (BooruGalleryMaximumWidthInput, BooruGalleryMaximumWidth, BooruGalleryMaximumWidthLabel, string.Empty, BooruGalleryMaximumWidthMinimum, BooruGalleryMaximumWidthMaximum, true);
        yield return (BooruGalleryTimeoutSecondsInput, BooruGalleryTimeoutSeconds, BooruGalleryTimeoutSecondsLabel, string.Empty, BooruGalleryTimeoutSecondsMinimum, BooruGalleryTimeoutSecondsMaximum, true);
    }

    private void RaiseBooruGalleryTextsChanged()
    {
        Raise([
            nameof(BooruVideoAutoplayMaxMiBLabel), nameof(BooruVideoAutoplayMaxMiBHint),
            nameof(BooruGalleryDockHeightLabel), nameof(BooruGalleryDockHeightHint),
            nameof(BooruGalleryDockOpenLabel), nameof(BooruGalleryDockOpenHint),
            nameof(BooruGalleryDockViewLabel), nameof(BooruGalleryDockViewHint),
            nameof(BooruGalleryDockViewChoices), nameof(BooruGalleryDockViewIndex),
            nameof(BooruGalleryMaximumPixelsLabel), nameof(BooruGalleryMaximumPixelsHint),
            nameof(BooruGalleryMaximumWidthLabel), nameof(BooruGalleryMaximumWidthHint),
            nameof(BooruGalleryTimeoutSecondsLabel), nameof(BooruGalleryTimeoutSecondsHint)
        ]);
        NotifyBooruGalleryHelpChanged();
    }

    private void NotifyBooruGalleryHelpChanged() => Raise([
        nameof(BooruVideoAutoplayMaxMiBHelp),
        nameof(BooruGalleryDockHeightHelp),
        nameof(BooruGalleryMaximumPixelsHelp),
        nameof(BooruGalleryMaximumWidthHelp),
        nameof(BooruGalleryTimeoutSecondsHelp)
    ]);
}
