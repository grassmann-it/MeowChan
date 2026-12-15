using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class SettingsEditor
{
    private bool _readerHoverVideoAutoplay;
    public bool ReaderHoverVideoAutoplay
    {
        get => _readerHoverVideoAutoplay;
        set => SetField(ref _readerHoverVideoAutoplay, value, nameof(ReaderHoverVideoAutoplay));
    }
    public string ReaderHoverVideoAutoplayLabel => Texts.T("settings.reader.hoverVideo.play");
    public string ReaderHoverVideoAutoplayHint => Texts.T("settings.reader.hoverVideo.play.hint");

    private SettingsChoice? _selectedReaderHoverVideoIntervalMode;
    public SettingsChoice? SelectedReaderHoverVideoIntervalMode
    {
        get => _selectedReaderHoverVideoIntervalMode;
        set => SetField(ref _selectedReaderHoverVideoIntervalMode, value, nameof(SelectedReaderHoverVideoIntervalMode));
    }
    public IReadOnlyList<SettingsChoice> ReaderHoverVideoIntervalModeChoices { get; private set; } = Array.Empty<SettingsChoice>();
    public string ReaderHoverVideoIntervalModeLabel => Texts.T("settings.reader.hoverVideo.mode");
    public string ReaderHoverVideoIntervalModeHint => Texts.T("settings.reader.hoverVideo.mode.hint");

    private void RefreshReaderHoverVideoMode(string value)
    {
        ReaderHoverVideoIntervalModeChoices =
        [
            new(Config.ReaderHoverVideoPercent, Texts.T("settings.reader.hoverVideo.mode.percent")),
            new(Config.ReaderHoverVideoSeconds, Texts.T("settings.reader.hoverVideo.mode.seconds"))
        ];
        Raise(new[] { nameof(ReaderHoverVideoIntervalModeChoices) });
        SelectedReaderHoverVideoIntervalMode = ReaderHoverVideoIntervalModeChoices.FirstOrDefault(choice => choice.Value == value)
            ?? ReaderHoverVideoIntervalModeChoices[0];
    }

    private decimal? _readerHoverVideoDelayMs;
    public decimal? ReaderHoverVideoDelayMs
    {
        get => _readerHoverVideoDelayMs;
        set => SetField(ref _readerHoverVideoDelayMs, value, nameof(ReaderHoverVideoDelayMs));
    }
    public int ReaderHoverVideoDelayMsMinimum => Config.ReaderHoverVideoDelayMsMinimum;
    public int ReaderHoverVideoDelayMsMaximum => Config.ReaderHoverVideoDelayMsMaximum;
    public string ReaderHoverVideoDelayMsLabel => Texts.T("settings.reader.hoverVideo.delay");
    public string ReaderHoverVideoDelayMsHint => Texts.T("settings.reader.hoverVideo.delay.hint", Config.ReaderHoverVideoDelayMsDefault)
        + " " + Texts.T("settings.reader.range", ReaderHoverVideoDelayMsMinimum, ReaderHoverVideoDelayMsMaximum);
    public string ReaderHoverVideoDelayMsHelp => FieldHelp(nameof(ReaderHoverVideoDelayMsInput), ReaderHoverVideoDelayMsHint);

    private decimal? _readerHoverVideoMaxFileMiB;
    public decimal? ReaderHoverVideoMaxFileMiB
    {
        get => _readerHoverVideoMaxFileMiB;
        set => SetField(ref _readerHoverVideoMaxFileMiB, value, nameof(ReaderHoverVideoMaxFileMiB));
    }
    public int ReaderHoverVideoMaxFileMiBMinimum => Config.ReaderHoverVideoMaxFileMiBMinimum;
    public int ReaderHoverVideoMaxFileMiBMaximum => Config.ReaderHoverVideoMaxFileMiBMaximum;
    public string ReaderHoverVideoMaxFileMiBLabel => Texts.T("settings.reader.hoverVideo.size");
    public string ReaderHoverVideoMaxFileMiBHint => Texts.T("settings.reader.hoverVideo.size.hint", Config.ReaderHoverVideoMaxFileMiBDefault)
        + " " + Texts.T("settings.reader.range", ReaderHoverVideoMaxFileMiBMinimum, ReaderHoverVideoMaxFileMiBMaximum);
    public string ReaderHoverVideoMaxFileMiBHelp => FieldHelp(nameof(ReaderHoverVideoMaxFileMiBInput), ReaderHoverVideoMaxFileMiBHint);

    private decimal? _readerHoverVideoMaxMegapixels;
    public decimal? ReaderHoverVideoMaxMegapixels
    {
        get => _readerHoverVideoMaxMegapixels;
        set => SetField(ref _readerHoverVideoMaxMegapixels, value, nameof(ReaderHoverVideoMaxMegapixels));
    }
    public int ReaderHoverVideoMaxMegapixelsMinimum => Config.ReaderHoverVideoMaxMegapixelsMinimum;
    public int ReaderHoverVideoMaxMegapixelsMaximum => Config.ReaderHoverVideoMaxMegapixelsMaximum;
    public string ReaderHoverVideoMaxMegapixelsLabel => Texts.T("settings.reader.hoverVideo.pixels");
    public string ReaderHoverVideoMaxMegapixelsHint => Texts.T("settings.reader.hoverVideo.pixels.hint", Config.ReaderHoverVideoMaxMegapixelsDefault)
        + " " + Texts.T("settings.reader.range", ReaderHoverVideoMaxMegapixelsMinimum, ReaderHoverVideoMaxMegapixelsMaximum);
    public string ReaderHoverVideoMaxMegapixelsHelp => FieldHelp(nameof(ReaderHoverVideoMaxMegapixelsInput), ReaderHoverVideoMaxMegapixelsHint);

    private decimal? _readerHoverVideoInterval;
    public decimal? ReaderHoverVideoInterval
    {
        get => _readerHoverVideoInterval;
        set => SetField(ref _readerHoverVideoInterval, value, nameof(ReaderHoverVideoInterval));
    }
    public int ReaderHoverVideoIntervalMinimum => Config.ReaderHoverVideoIntervalMinimum;
    public int ReaderHoverVideoIntervalMaximum => Config.ReaderHoverVideoIntervalMaximum;
    public string ReaderHoverVideoIntervalLabel => Texts.T("settings.reader.hoverVideo.interval");
    public string ReaderHoverVideoIntervalHint => Texts.T("settings.reader.hoverVideo.interval.hint", Config.ReaderHoverVideoIntervalDefault)
        + " " + Texts.T("settings.reader.range", ReaderHoverVideoIntervalMinimum, ReaderHoverVideoIntervalMaximum);
    public string ReaderHoverVideoIntervalHelp => FieldHelp(nameof(ReaderHoverVideoIntervalInput), ReaderHoverVideoIntervalHint);
}
