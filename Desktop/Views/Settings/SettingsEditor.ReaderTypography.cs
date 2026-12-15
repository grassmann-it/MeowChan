using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan;

public partial class SettingsEditor
{
    public const decimal ReaderFontDipMin = PersonalAppearance.ReaderFontDipMinimum, ReaderFontDipMax = PersonalAppearance.ReaderFontDipMaximum;
    public const decimal ReaderLineHeightPercentMin = PersonalAppearance.ReaderLineHeightPercentMinimum,
        ReaderLineHeightPercentMax = PersonalAppearance.ReaderLineHeightPercentMaximum;

    private decimal? _readerFontDip, _readerLineHeightPercent;
    private int _loadedReaderFontDip;

    public decimal? ReaderFontDip
    {
        get => _readerFontDip;
        set => SetField(ref _readerFontDip, value, nameof(ReaderFontDip));
    }

    public decimal? ReaderLineHeightPercent
    {
        get => _readerLineHeightPercent;
        set => SetField(ref _readerLineHeightPercent, value, nameof(ReaderLineHeightPercent));
    }

    public string ReaderFontDipLabel => Texts.T("settings.reader.fontDip");
    public string ReaderFontDipHint => Texts.T("settings.reader.fontDip.hint", PersonalAppearance.ReaderFontDipDefault, ReaderFontDipMin, ReaderFontDipMax);
    public string ReaderFontDipHelp => FieldHelp(nameof(ReaderFontDipInput), ReaderFontDipHint);
    public string ReaderLineHeightPercentLabel => Texts.T("settings.reader.lineHeight");
    public string ReaderLineHeightPercentHint => Texts.T("settings.reader.lineHeight.hint", PersonalAppearance.ReaderLineHeightPercentDefault,
        ReaderLineHeightPercentMin, ReaderLineHeightPercentMax);
    public string ReaderLineHeightPercentHelp => FieldHelp(nameof(ReaderLineHeightPercentInput), ReaderLineHeightPercentHint);

    private void LoadReaderTypographyDraft(Config config)
    {
        _loadedReaderFontDip = (int)config.EffectiveReaderFontDip;
        SetReaderFontDip(_loadedReaderFontDip);
        SetReaderLineHeightPercent(config.EffectiveReaderLineHeightPercent);
    }

    private void SetReaderFontDip(int value)
    {
        ReaderFontDip = value;
        if (ReaderFontDipInput is { } input) ResetNumber(input, value);
    }

    private void SetReaderLineHeightPercent(int value)
    {
        ReaderLineHeightPercent = value;
        ResetNumber(ReaderLineHeightPercentInput, value);
    }

    private void ApplyReaderTypographyDraft(Config candidate)
    {
        int size = GetInteger(ReaderFontDip, ReaderFontDipLabel, (int)ReaderFontDipMin, (int)ReaderFontDipMax);
        int height = GetInteger(ReaderLineHeightPercent, ReaderLineHeightPercentLabel, (int)ReaderLineHeightPercentMin, (int)ReaderLineHeightPercentMax);
        PersonalAppearance appearance = candidate.PersonalAppearance;
        if (size != _loadedReaderFontDip || (PendingImportedReadingFontSize == null && candidate.ReadingFontSize != _initialReadingFontSize))
            appearance = appearance with { ReaderFontDip = size == ThemeCustomization.EffectiveReaderFontDip(candidate.ReadingFontSize, null) ? null : size };
        candidate.PersonalAppearance = appearance with
        {
            ReaderLineHeightPercent = AppearanceOverride(height, appearance.ReaderLineHeightPercent, PersonalAppearance.ReaderLineHeightPercentDefault)
        };
    }
}
