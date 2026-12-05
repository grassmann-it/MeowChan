using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class SettingsEditor
{
    private bool _saveArchiveThumbnailsWhenOriginalMissing = true;

    public bool SaveArchiveThumbnailsWhenOriginalMissing
    {
        get => _saveArchiveThumbnailsWhenOriginalMissing;
        set => SetField(ref _saveArchiveThumbnailsWhenOriginalMissing, value, nameof(SaveArchiveThumbnailsWhenOriginalMissing));
    }

    public string SaveArchiveThumbnailsWhenOriginalMissingLabel => Texts.T("settings.downloads.archiveThumbnails");
    public string SaveArchiveThumbnailsWhenOriginalMissingHint => Texts.T("settings.downloads.archiveThumbnailsHint");

    private void LoadArchiveThumbnailsDraft(Config config) =>
        SaveArchiveThumbnailsWhenOriginalMissing = config.SaveArchiveThumbnailsWhenOriginalMissing;

    private void ApplyArchiveThumbnailsDraft(Config candidate) =>
        candidate.SaveArchiveThumbnailsWhenOriginalMissing = SaveArchiveThumbnailsWhenOriginalMissing;

    private void RaiseArchiveThumbnailsTextsChanged() => Raise(
        [nameof(SaveArchiveThumbnailsWhenOriginalMissingLabel), nameof(SaveArchiveThumbnailsWhenOriginalMissingHint)]);
}
