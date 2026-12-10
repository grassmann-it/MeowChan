using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class SettingsEditor
{
    private bool _localMediaPreviewPrivacyEnabled;
    public bool LocalMediaPreviewPrivacyEnabled
    {
        get => _localMediaPreviewPrivacyEnabled;
        set => SetField(ref _localMediaPreviewPrivacyEnabled, value, nameof(LocalMediaPreviewPrivacyEnabled));
    }
    public string LocalMediaPreviewPrivacyEnabledLabel => Texts.T("settings.mediaPrivacy.enabled");

    private bool _localMediaPreviewPrivacyDownloads;
    public bool LocalMediaPreviewPrivacyDownloads
    {
        get => _localMediaPreviewPrivacyDownloads;
        set => SetField(ref _localMediaPreviewPrivacyDownloads, value, nameof(LocalMediaPreviewPrivacyDownloads));
    }
    public string LocalMediaPreviewPrivacyDownloadsLabel => Texts.T("settings.mediaPrivacy.downloads");

    private bool _localMediaPreviewPrivacyArchive;
    public bool LocalMediaPreviewPrivacyArchive
    {
        get => _localMediaPreviewPrivacyArchive;
        set => SetField(ref _localMediaPreviewPrivacyArchive, value, nameof(LocalMediaPreviewPrivacyArchive));
    }
    public string LocalMediaPreviewPrivacyArchiveLabel => Texts.T("settings.mediaPrivacy.archive");

    private bool _localMediaPreviewPrivacyMedia;
    public bool LocalMediaPreviewPrivacyMedia
    {
        get => _localMediaPreviewPrivacyMedia;
        set => SetField(ref _localMediaPreviewPrivacyMedia, value, nameof(LocalMediaPreviewPrivacyMedia));
    }
    public string LocalMediaPreviewPrivacyMediaLabel => Texts.T("settings.mediaPrivacy.media");

    private bool _localMediaPreviewPrivacyTagging;
    public bool LocalMediaPreviewPrivacyTagging
    {
        get => _localMediaPreviewPrivacyTagging;
        set => SetField(ref _localMediaPreviewPrivacyTagging, value, nameof(LocalMediaPreviewPrivacyTagging));
    }
    public string LocalMediaPreviewPrivacyTaggingLabel => Texts.T("settings.mediaPrivacy.tagging");

    private bool _localMediaPreviewPrivacyFilmstrip;
    public bool LocalMediaPreviewPrivacyFilmstrip
    {
        get => _localMediaPreviewPrivacyFilmstrip;
        set => SetField(ref _localMediaPreviewPrivacyFilmstrip, value, nameof(LocalMediaPreviewPrivacyFilmstrip));
    }
    public string LocalMediaPreviewPrivacyFilmstripLabel => Texts.T("settings.mediaPrivacy.filmstrip");

    public string LocalMediaPreviewPrivacyHint => Texts.T("settings.mediaPrivacy.hint");
    public string LocalMediaPreviewPrivacyAreasLabel => Texts.T("settings.mediaPrivacy.areas");

    private void LoadLocalMediaPreviewPrivacyDraft(Config config)
    {
        LocalMediaPreviewPrivacyEnabled = config.LocalMediaPreviewPrivacyEnabled;
        LocalMediaPreviewPrivacyDownloads = config.LocalMediaPreviewPrivacyDownloads;
        LocalMediaPreviewPrivacyArchive = config.LocalMediaPreviewPrivacyArchive;
        LocalMediaPreviewPrivacyMedia = config.LocalMediaPreviewPrivacyMedia;
        LocalMediaPreviewPrivacyTagging = config.LocalMediaPreviewPrivacyTagging;
        LocalMediaPreviewPrivacyFilmstrip = config.LocalMediaPreviewPrivacyFilmstrip;
    }

    private void ApplyLocalMediaPreviewPrivacyDraft(Config candidate)
    {
        candidate.LocalMediaPreviewPrivacyEnabled = LocalMediaPreviewPrivacyEnabled;
        candidate.LocalMediaPreviewPrivacyDownloads = LocalMediaPreviewPrivacyDownloads;
        candidate.LocalMediaPreviewPrivacyArchive = LocalMediaPreviewPrivacyArchive;
        candidate.LocalMediaPreviewPrivacyMedia = LocalMediaPreviewPrivacyMedia;
        candidate.LocalMediaPreviewPrivacyTagging = LocalMediaPreviewPrivacyTagging;
        candidate.LocalMediaPreviewPrivacyFilmstrip = LocalMediaPreviewPrivacyFilmstrip;
    }
}
