using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan;

/// <summary>
/// Viewer rows of the "Reading and media" page: "Repeat video" (split out of the playback mode), what a running slideshow
/// does with a video (once, at least X seconds, N passes; X and N with default/minimum/maximum) and "Hide controls after"
/// (the idle time of the gallery's overlay controls and the reader's navigation bar). The video values travel in the gallery
/// playback draft (<see cref="GalleryPlaybackPreferences"/>) like the other slideshow choices; the idle time is a plain setting.
/// </summary>
public partial class SettingsEditor
{
    private SettingsChoice? _selectedVideoDecoding;
    public IReadOnlyList<SettingsChoice> VideoDecodingChoices { get; private set; } = Array.Empty<SettingsChoice>();
    public SettingsChoice? SelectedVideoDecoding
    {
        get => _selectedVideoDecoding;
        set => SetField(ref _selectedVideoDecoding, value, nameof(SelectedVideoDecoding));
    }
    public string VideoDecodingLabel => Texts.T("settings.videoDecoding.label");
    public string VideoDecodingHint => Texts.T("settings.videoDecoding.hint");

    private void SelectVideoDecoding(string value) =>
        SelectedVideoDecoding = Choice(VideoDecodingChoices, value);

    private void RefreshVideoDecodingChoices()
    {
        string selected = SelectedVideoDecoding?.Value ?? _config.VideoHardwareDecoding;
        VideoDecodingChoices =
        [
            new(Config.VideoDecodingAutomatic, Texts.T("settings.videoDecoding.automatic")),
            new(Config.VideoDecodingOff, Texts.T("settings.videoDecoding.off"))
        ];
        Raise([nameof(VideoDecodingChoices)]);
        SelectVideoDecoding(selected);
    }

    private bool _galleryVideoRepeat;
    private bool _galleryKeepVideoSpeed;
    private string _galleryFrameDirectory = string.Empty;
    private SettingsChoice? _selectedGallerySlideshowVideoRule;
    private decimal? _gallerySlideshowVideoSeconds = Config.GallerySlideshowVideoSecondsDefault;
    private decimal? _gallerySlideshowVideoRepeats = Config.GallerySlideshowVideoRepeatsDefault;
    private decimal? _controlsIdleHideMs = Config.ControlsIdleHideMsDefault;
    private decimal? _fullscreenHeaderHideDelayMs = Config.FullscreenHeaderHideDelayMsDefault;
    private SettingsChoice? _selectedReaderNavigationMode;
    private bool _readerNavigationShowPosition = true;
    private bool _galleryFilmstrip = true;
    private bool _galleryFilmstripFlagFavorite = true;
    private bool _galleryFilmstripFlagRating = true;
    private SettingsChoice? _selectedGalleryFilmstripFlagUntagged;
    private bool _mediaFocusHidesHeader = true;
    private bool _tileHoverPreview;
    private decimal? _galleryFilmstripHeight = Config.GalleryFilmstripHeightDefault;
    private decimal? _galleryFilmstripPreload = Config.GalleryFilmstripPreloadDefault;
    private decimal? _galleryVideoSeekStepSeconds = Config.GalleryVideoSeekStepSecondsDefault;
    private decimal? _galleryVideoSeekShortSeconds = Config.GalleryVideoSeekShortSecondsDefault;
    private decimal? _galleryVideoSeekFarSeconds = Config.GalleryVideoSeekFarSecondsDefault;
    private decimal? _galleryVideoVolumeWheelStep = Config.GalleryVideoVolumeWheelStepDefault;
    private decimal? _mediaBadgeCollapseBelow = Config.MediaBadgeCollapseBelowDefault;
    private decimal? _mediaBadgeHideBelow = Config.MediaBadgeHideBelowDefault;
    private decimal? _mediaBadgeMaxPerCorner = Config.MediaBadgeMaxPerCornerDefault;
    private decimal? _galleryStatusDwellMs = Config.GalleryStatusDwellMsDefault;
    private decimal? _mediaUnavailableDelayMs = Config.MediaUnavailableDelayMsDefault;
    private decimal? _galleryPostTagChipLimit = Config.GalleryPostTagChipLimitDefault;
    private decimal? _galleryThreadDockHeight = Config.GalleryThreadDockHeightDefault;
    private decimal? _galleryFilmstripTileGap = Config.GalleryFilmstripTileGapDefault;
    private bool _galleryLayoutResetPending;
    // H1: the filmstrip box as this draft loaded it (start, discard, after a save). A save sets the layout of both modes only when the box
    // differs from it; the gallery may have changed the live value since (L), and an untouched box must not roll that back.
    private bool _initialGalleryFilmstrip = true;

    public IReadOnlyList<SettingsChoice> GallerySlideshowVideoRuleChoices { get; private set; } = Array.Empty<SettingsChoice>();

    public IReadOnlyList<SettingsChoice> ReaderNavigationModeChoices { get; private set; } = Array.Empty<SettingsChoice>();

    public IReadOnlyList<SettingsChoice> GalleryFilmstripFlagUntaggedChoices { get; private set; } = Array.Empty<SettingsChoice>();

    public bool GalleryVideoRepeat { get => _galleryVideoRepeat; set => SetField(ref _galleryVideoRepeat, value, nameof(GalleryVideoRepeat)); }

    public bool GalleryKeepVideoSpeed { get => _galleryKeepVideoSpeed; set => SetField(ref _galleryKeepVideoSpeed, value, nameof(GalleryKeepVideoSpeed)); }

    public string GalleryFrameDirectory
    {
        get => _galleryFrameDirectory;
        set
        {
            SetField(ref _galleryFrameDirectory, value ?? string.Empty, nameof(GalleryFrameDirectory));
            Raise(new[] { nameof(CanResetGalleryFrameDirectory) });
        }
    }

    public bool CanResetGalleryFrameDirectory => IsEditable && !string.IsNullOrWhiteSpace(GalleryFrameDirectory);

    public SettingsChoice? SelectedGallerySlideshowVideoRule
    {
        get => _selectedGallerySlideshowVideoRule;
        set
        {
            SetField(ref _selectedGallerySlideshowVideoRule, value, nameof(SelectedGallerySlideshowVideoRule));
            // A language refresh replaces the items and may clear the selection for a moment; keep the rows stable.
            if (!_refreshingLanguageLabels) RaiseViewerVisibilityChanged();
        }
    }

    public decimal? GallerySlideshowVideoSeconds { get => _gallerySlideshowVideoSeconds; set => SetField(ref _gallerySlideshowVideoSeconds, value, nameof(GallerySlideshowVideoSeconds)); }
    public decimal? GallerySlideshowVideoRepeats { get => _gallerySlideshowVideoRepeats; set => SetField(ref _gallerySlideshowVideoRepeats, value, nameof(GallerySlideshowVideoRepeats)); }
    public decimal? ControlsIdleHideMs { get => _controlsIdleHideMs; set => SetField(ref _controlsIdleHideMs, value, nameof(ControlsIdleHideMs)); }
    public decimal? FullscreenHeaderHideDelayMs { get => _fullscreenHeaderHideDelayMs; set => SetField(ref _fullscreenHeaderHideDelayMs, value, nameof(FullscreenHeaderHideDelayMs)); }
    public SettingsChoice? SelectedReaderNavigationMode { get => _selectedReaderNavigationMode; set => SetField(ref _selectedReaderNavigationMode, value, nameof(SelectedReaderNavigationMode)); }
    public bool ReaderNavigationShowPosition { get => _readerNavigationShowPosition; set => SetField(ref _readerNavigationShowPosition, value, nameof(ReaderNavigationShowPosition)); }
    public bool GalleryFilmstrip { get => _galleryFilmstrip; set => SetField(ref _galleryFilmstrip, value, nameof(GalleryFilmstrip)); }
    public bool GalleryFilmstripFlagFavorite { get => _galleryFilmstripFlagFavorite; set => SetField(ref _galleryFilmstripFlagFavorite, value, nameof(GalleryFilmstripFlagFavorite)); }
    public bool GalleryFilmstripFlagRating { get => _galleryFilmstripFlagRating; set => SetField(ref _galleryFilmstripFlagRating, value, nameof(GalleryFilmstripFlagRating)); }
    public SettingsChoice? SelectedGalleryFilmstripFlagUntagged { get => _selectedGalleryFilmstripFlagUntagged; set => SetField(ref _selectedGalleryFilmstripFlagUntagged, value, nameof(SelectedGalleryFilmstripFlagUntagged)); }
    public bool TileHoverPreview { get => _tileHoverPreview; set => SetField(ref _tileHoverPreview, value, nameof(TileHoverPreview)); }
    public bool MediaFocusHidesHeader { get => _mediaFocusHidesHeader; set => SetField(ref _mediaFocusHidesHeader, value, nameof(MediaFocusHidesHeader)); }
    public decimal? GalleryFilmstripHeight { get => _galleryFilmstripHeight; set => SetField(ref _galleryFilmstripHeight, value, nameof(GalleryFilmstripHeight)); }
    public decimal? GalleryFilmstripPreload { get => _galleryFilmstripPreload; set => SetField(ref _galleryFilmstripPreload, value, nameof(GalleryFilmstripPreload)); }
    public decimal? GalleryVideoSeekShortSeconds { get => _galleryVideoSeekShortSeconds; set => SetField(ref _galleryVideoSeekShortSeconds, value, nameof(GalleryVideoSeekShortSeconds)); }
    public decimal? GalleryVideoSeekFarSeconds { get => _galleryVideoSeekFarSeconds; set => SetField(ref _galleryVideoSeekFarSeconds, value, nameof(GalleryVideoSeekFarSeconds)); }
    public decimal? GalleryVideoVolumeWheelStep { get => _galleryVideoVolumeWheelStep; set => SetField(ref _galleryVideoVolumeWheelStep, value, nameof(GalleryVideoVolumeWheelStep)); }
    public decimal? GalleryVideoSeekStepSeconds { get => _galleryVideoSeekStepSeconds; set => SetField(ref _galleryVideoSeekStepSeconds, value, nameof(GalleryVideoSeekStepSeconds)); }
    public decimal? MediaBadgeCollapseBelow { get => _mediaBadgeCollapseBelow; set => SetField(ref _mediaBadgeCollapseBelow, value, nameof(MediaBadgeCollapseBelow)); }
    public decimal? MediaBadgeHideBelow { get => _mediaBadgeHideBelow; set => SetField(ref _mediaBadgeHideBelow, value, nameof(MediaBadgeHideBelow)); }
    public decimal? MediaBadgeMaxPerCorner { get => _mediaBadgeMaxPerCorner; set => SetField(ref _mediaBadgeMaxPerCorner, value, nameof(MediaBadgeMaxPerCorner)); }
    public decimal? GalleryFilmstripTileGap { get => _galleryFilmstripTileGap; set => SetField(ref _galleryFilmstripTileGap, value, nameof(GalleryFilmstripTileGap)); }
    public decimal? GalleryStatusDwellMs { get => _galleryStatusDwellMs; set => SetField(ref _galleryStatusDwellMs, value, nameof(GalleryStatusDwellMs)); }
    public decimal? MediaUnavailableDelayMs { get => _mediaUnavailableDelayMs; set => SetField(ref _mediaUnavailableDelayMs, value, nameof(MediaUnavailableDelayMs)); }
    public decimal? GalleryPostTagChipLimit { get => _galleryPostTagChipLimit; set => SetField(ref _galleryPostTagChipLimit, value, nameof(GalleryPostTagChipLimit)); }
    public decimal? GalleryThreadDockHeight { get => _galleryThreadDockHeight; set => SetField(ref _galleryThreadDockHeight, value, nameof(GalleryThreadDockHeight)); }

    /// <summary>
    /// GL4: "Reset gallery layout" was pressed in this draft: the layout choice of both modes (View and Tag) goes back to the work
    /// view's defaults when the settings are saved. Draft only; a discard or a save clears it.
    /// </summary>
    public bool GalleryLayoutResetPending
    {
        get => _galleryLayoutResetPending;
        set { SetField(ref _galleryLayoutResetPending, value, nameof(GalleryLayoutResetPending)); Raise(new[] { nameof(GalleryLayoutResetHint) }); }
    }

    private void OnGalleryLayoutResetClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_isClosed || !IsEditable) return;
        GalleryLayoutResetPending = true;
        GalleryFilmstrip = true; // the layout after the reset: the filmstrip follows the work view
    }

    // Test seam: the folder the person would pick for saved video frames (null: no folder was chosen).
    internal Func<Task<string?>>? PickGalleryFrameDirectoryForTests { get; set; }

    private async void OnBrowseGalleryFrameDirectoryClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_isClosed || !IsEditable || IsBusy) return;
        long revision = _draftRevision;
        IsBusy = true;
        try
        {
            string? path;
            if (PickGalleryFrameDirectoryForTests is { } seam) path = await seam();
            else
            {
                LocalFolderPickResult result = await LocalFolderPicker.PickAsync(
                    TopLevel.GetTopLevel(this)?.StorageProvider, Texts.T("gallery.frame.pickFolder"));
                path = result.Status == LocalFolderPickStatus.Selected ? result.Path : null;
            }
            if (_isClosed || !CanEditDraft || revision != _draftRevision) return;
            if (!string.IsNullOrWhiteSpace(path))
            {
                GalleryFrameDirectory = path;
                ClearGalleryFrameDirectoryError();
            }
        }
        catch (Exception exception) { SetErrorMessage("settings.notSaved", exception.Message); }
        finally { IsBusy = false; }
    }

    private void OnResetGalleryFrameDirectoryClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_isClosed || !IsEditable) return;
        GalleryFrameDirectory = string.Empty;
        ClearGalleryFrameDirectoryError();
    }

    private SlideshowVideoRule SelectedVideoRule => GalleryPlaybackPreferences.ParseVideoRule(SelectedGallerySlideshowVideoRule?.Value);
    /// <summary>The seconds row is shown (and validated) only for the "at least X seconds" rule of a chosen slideshow.</summary>
    public bool IsGallerySlideshowVideoSeconds => IsGallerySlideshow && SelectedVideoRule == SlideshowVideoRule.LoopAtLeastSeconds;
    /// <summary>The passes row is shown (and validated) only for the "N passes" rule of a chosen slideshow.</summary>
    public bool IsGallerySlideshowVideoRepeats => IsGallerySlideshow && SelectedVideoRule == SlideshowVideoRule.RepeatTimes;

    public string GalleryVideoRepeatLabel => GalleryPlaybackCatalog.Get("viewer.playback.repeat");
    public string GalleryVideoRepeatHint => GalleryPlaybackCatalog.Get("viewer.playback.repeatHelp");
    public string GalleryKeepVideoSpeedLabel => GalleryPlaybackCatalog.Get("viewer.playback.keepSpeed");
    public string GalleryKeepVideoSpeedHint => GalleryPlaybackCatalog.Get("viewer.playback.keepSpeedHelp");
    public string GallerySlideshowVideoRuleLabel => GalleryPlaybackCatalog.Get("viewer.playback.videoRule");
    public string GallerySlideshowVideoRuleHint => GalleryPlaybackCatalog.Get("viewer.playback.videoRuleHelp");
    public string GallerySlideshowVideoSecondsLabel => GalleryPlaybackCatalog.Get("viewer.playback.videoSeconds");
    public string GallerySlideshowVideoSecondsHint => Texts.T("settings.galleryPlayback.videoSecondsHint",
        Config.GallerySlideshowVideoSecondsDefault, Config.GallerySlideshowVideoSecondsMinimum, Config.GallerySlideshowVideoSecondsMaximum);
    public string GallerySlideshowVideoRepeatsLabel => GalleryPlaybackCatalog.Get("viewer.playback.videoRepeats");
    public string GallerySlideshowVideoRepeatsHint => Texts.T("settings.galleryPlayback.videoRepeatsHint",
        Config.GallerySlideshowVideoRepeatsDefault, Config.GallerySlideshowVideoRepeatsMinimum, Config.GallerySlideshowVideoRepeatsMaximum);
    public string ControlsIdleHideMsLabel => Texts.T("settings.controlsIdleHide");
    public string ControlsIdleHideMsHint => Texts.T("settings.controlsIdleHideHint",
        Config.ControlsIdleHideMsDefault, Config.ControlsIdleHideMsMinimum, Config.ControlsIdleHideMsMaximum);
    public string ReaderNavigationModeLabel => Texts.T("settings.reader.navigation");
    public string ReaderNavigationModeHint => Texts.T("settings.reader.navigation.hint");
    public string ReaderNavigationShowPositionLabel => Texts.T("settings.reader.navigationPosition");
    public string ReaderNavigationShowPositionHint => Texts.T("settings.reader.navigationPosition.hint");
    public string TileHoverPreviewLabel => Texts.T("settings.tileHoverPreview");
    public string TileHoverPreviewHint => Texts.T("settings.tileHoverPreviewHint");
    public string MediaFocusHidesHeaderLabel => Texts.T("settings.mediaFocusHidesHeader");
    public string MediaFocusHidesHeaderHint => Texts.T("settings.mediaFocusHidesHeaderHint");
    public string FullscreenHeaderHideDelayMsLabel => Texts.T("settings.fullscreenHeaderHideDelay");
    public string FullscreenHeaderHideDelayMsHint => Texts.T("settings.fullscreenHeaderHideDelayHint",
        Config.FullscreenHeaderHideDelayMsDefault, Config.FullscreenHeaderHideDelayMsMinimum, Config.FullscreenHeaderHideDelayMsMaximum);
    public string GalleryFilmstripLabel => Texts.T("settings.galleryFilmstrip");
    // The key sentence names the filmstrip command's key as bound now (never a fixed key); an unbound command adds no sentence.
    public string GalleryFilmstripHint => Texts.T("settings.galleryFilmstripHint")
        + (CommandCatalog.ShortcutDisplay("gallery.filmstrip-toggle") is string key ? " " + Texts.T("settings.galleryFilmstripKeyHint", key) : string.Empty);
    public string GalleryFilmstripFlagFavoriteLabel => Texts.T("settings.galleryFilmstripFlagFavorite");
    public string GalleryFilmstripFlagFavoriteHint => Texts.T("settings.galleryFilmstripFlagFavoriteHint");
    public string GalleryFilmstripFlagRatingLabel => Texts.T("settings.galleryFilmstripFlagRating");
    public string GalleryFilmstripFlagRatingHint => Texts.T("settings.galleryFilmstripFlagRatingHint");
    public string GalleryFilmstripFlagUntaggedLabel => Texts.T("settings.galleryFilmstripFlagUntagged");
    public string GalleryFilmstripFlagUntaggedHint => Texts.T("settings.galleryFilmstripFlagUntaggedHint");
    public string GalleryFilmstripHeightLabel => Texts.T("settings.galleryFilmstripHeight");
    public string GalleryFilmstripHeightHint => Texts.T("settings.galleryFilmstripHeightHint",
        Config.GalleryFilmstripHeightDefault, Config.GalleryFilmstripHeightMinimum, Config.GalleryFilmstripHeightMaximum);
    public string GalleryLayoutResetLabel => Texts.T("settings.galleryLayoutReset");
    // The caption names what the button does; once pressed it says what happens on save (read out: the text block is a polite live region).
    public string GalleryLayoutResetHint => Texts.T(GalleryLayoutResetPending ? "settings.galleryLayoutResetDone" : "settings.galleryLayoutResetHint");
    public string GalleryFilmstripPreloadLabel => Texts.T("settings.galleryFilmstripPreload");
    public string GalleryFilmstripPreloadHint => Texts.T("settings.galleryFilmstripPreloadHint",
        Config.GalleryFilmstripPreloadDefault, Config.GalleryFilmstripPreloadMinimum, Config.GalleryFilmstripPreloadMaximum);
    public string GalleryVideoSeekStepSecondsLabel => Texts.T("settings.galleryVideoSeekStep");
    public string GalleryVideoSeekStepSecondsHint => Texts.T("settings.galleryVideoSeekStepHint",
        Config.GalleryVideoSeekStepSecondsDefault, Config.GalleryVideoSeekStepSecondsMinimum, Config.GalleryVideoSeekStepSecondsMaximum);
    public string GalleryFrameDirectoryLabel => Texts.T("settings.galleryFrameDirectory");
    public string GalleryFrameDirectoryHint => Texts.T("settings.galleryFrameDirectoryHint");
    public string GalleryFrameDirectoryResetLabel => Texts.T("settings.galleryFrameDirectoryReset");
    public string GalleryVideoSeekShortSecondsLabel => Texts.T("settings.videoSeekShortSeconds");
    public string GalleryVideoSeekShortSecondsHint => Texts.T("settings.videoSeekShortSecondsHint",
        Config.GalleryVideoSeekShortSecondsDefault, Config.GalleryVideoSeekShortSecondsMinimum, Config.GalleryVideoSeekShortSecondsMaximum);
    public string GalleryVideoSeekFarSecondsLabel => Texts.T("settings.videoSeekFarSeconds");
    public string GalleryVideoSeekFarSecondsHint => Texts.T("settings.videoSeekFarSecondsHint",
        Config.GalleryVideoSeekFarSecondsDefault, Config.GalleryVideoSeekFarSecondsMinimum, Config.GalleryVideoSeekFarSecondsMaximum);
    public string GalleryVideoVolumeWheelStepLabel => Texts.T("settings.videoVolumeWheelStep");
    public string GalleryVideoVolumeWheelStepHint => Texts.T("settings.videoVolumeWheelStepHint",
        Config.GalleryVideoVolumeWheelStepDefault, Config.GalleryVideoVolumeWheelStepMinimum, Config.GalleryVideoVolumeWheelStepMaximum);
    public string MediaBadgeCollapseBelowLabel => Texts.T("settings.mediaBadgeCollapseBelow");
    public string MediaBadgeCollapseBelowHint => Texts.T("settings.mediaBadgeCollapseBelowHint",
        Config.MediaBadgeCollapseBelowDefault, Config.MediaBadgeCollapseBelowMinimum, Config.MediaBadgeCollapseBelowMaximum);
    public string MediaBadgeHideBelowLabel => Texts.T("settings.mediaBadgeHideBelow");
    public string MediaBadgeHideBelowHint => Texts.T("settings.mediaBadgeHideBelowHint",
        Config.MediaBadgeHideBelowDefault, Config.MediaBadgeHideBelowMinimum, Config.MediaBadgeHideBelowMaximum);
    public string MediaBadgeMaxPerCornerLabel => Texts.T("settings.mediaBadgeMaxPerCorner");
    public string MediaBadgeMaxPerCornerHint => Texts.T("settings.mediaBadgeMaxPerCornerHint",
        Config.MediaBadgeMaxPerCornerDefault, Config.MediaBadgeMaxPerCornerMinimum, Config.MediaBadgeMaxPerCornerMaximum);

    // GL5c: how long a transient status of the info line stays.
    // GL5e: the gap between two filmstrip tiles.
    public string GalleryFilmstripTileGapLabel => Texts.T("settings.galleryFilmstripTileGap");
    public string GalleryFilmstripTileGapHint => Texts.T("settings.galleryFilmstripTileGapHint",
        Config.GalleryFilmstripTileGapDefault, Config.GalleryFilmstripTileGapMinimum, Config.GalleryFilmstripTileGapMaximum);

    public string GalleryStatusDwellMsLabel => Texts.T("settings.galleryStatusDwell");
    public string GalleryStatusDwellMsHint => Texts.T("settings.galleryStatusDwellHint",
        Config.GalleryStatusDwellMsDefault, Config.GalleryStatusDwellMsMinimum, Config.GalleryStatusDwellMsMaximum);

    public string MediaUnavailableDelayMsLabel => Texts.T("settings.mediaUnavailableDelay");
    public string MediaUnavailableDelayMsHint => Texts.T("settings.mediaUnavailableDelayHint",
        Config.MediaUnavailableDelayMsDefault, Config.MediaUnavailableDelayMsMinimum, Config.MediaUnavailableDelayMsMaximum);

    public string GalleryPostTagChipLimitLabel => Texts.T("settings.galleryPostTagChipLimit");
    public string GalleryPostTagChipLimitHint => Texts.T("settings.galleryPostTagChipLimitHint",
        Config.GalleryPostTagChipLimitDefault, Config.GalleryPostTagChipLimitMinimum, Config.GalleryPostTagChipLimitMaximum);

    public string GalleryThreadDockHeightLabel => Texts.T("settings.galleryThreadDockHeight");
    public string GalleryThreadDockHeightHint => Texts.T("settings.galleryThreadDockHeightHint",
        Config.GalleryThreadDockHeightDefault, Config.GalleryThreadDockHeightMinimum, Config.GalleryThreadDockHeightMaximum);

    public string GallerySlideshowVideoSecondsHelp => FieldHelp(nameof(GallerySlideshowVideoSecondsInput), Texts.T("settings.unitSeconds") + ". " + GallerySlideshowVideoSecondsHint);
    public string GallerySlideshowVideoRepeatsHelp => FieldHelp(nameof(GallerySlideshowVideoRepeatsInput), Texts.T("settings.unitCount") + ". " + GallerySlideshowVideoRepeatsHint);
    public string ControlsIdleHideMsHelp => FieldHelp(nameof(ControlsIdleHideMsInput), Texts.T("stats.settings.unitMs") + ". " + ControlsIdleHideMsHint);
    public string FullscreenHeaderHideDelayMsHelp => FieldHelp(nameof(FullscreenHeaderHideDelayMsInput), FullscreenHeaderHideDelayMsHint);
    public string GalleryFilmstripHeightHelp => FieldHelp(nameof(GalleryFilmstripHeightInput), Texts.T("settings.unitDip") + ". " + GalleryFilmstripHeightHint);
    public string GalleryFilmstripPreloadHelp => FieldHelp(nameof(GalleryFilmstripPreloadInput), Texts.T("settings.unitCount") + ". " + GalleryFilmstripPreloadHint);
    public string GalleryVideoSeekStepSecondsHelp => FieldHelp(nameof(GalleryVideoSeekStepSecondsInput), Texts.T("settings.unitSeconds") + ". " + GalleryVideoSeekStepSecondsHint);
    public string GalleryFrameDirectoryHelp => FieldHelp(nameof(GalleryFrameDirectoryInput), GalleryFrameDirectoryHint);
    public string GalleryVideoSeekShortSecondsHelp => FieldHelp(nameof(GalleryVideoSeekShortSecondsInput), Texts.T("settings.unitSeconds") + ". " + GalleryVideoSeekShortSecondsHint);
    public string GalleryVideoSeekFarSecondsHelp => FieldHelp(nameof(GalleryVideoSeekFarSecondsInput), Texts.T("settings.unitSeconds") + ". " + GalleryVideoSeekFarSecondsHint);
    public string GalleryVideoVolumeWheelStepHelp => FieldHelp(nameof(GalleryVideoVolumeWheelStepInput), GalleryVideoVolumeWheelStepHint);
    public string MediaBadgeCollapseBelowHelp => FieldHelp(nameof(MediaBadgeCollapseBelowInput), Texts.T("settings.unitDip") + ". " + MediaBadgeCollapseBelowHint);
    public string MediaBadgeHideBelowHelp => FieldHelp(nameof(MediaBadgeHideBelowInput), Texts.T("settings.unitDip") + ". " + MediaBadgeHideBelowHint);
    public string MediaBadgeMaxPerCornerHelp => FieldHelp(nameof(MediaBadgeMaxPerCornerInput), Texts.T("settings.unitCount") + ". " + MediaBadgeMaxPerCornerHint);

    public string GalleryFilmstripTileGapHelp => FieldHelp(nameof(GalleryFilmstripTileGapInput), Texts.T("settings.unitDip") + ". " + GalleryFilmstripTileGapHint);
    public string GalleryStatusDwellMsHelp => FieldHelp(nameof(GalleryStatusDwellMsInput), Texts.T("stats.settings.unitMs") + ". " + GalleryStatusDwellMsHint);
    public string MediaUnavailableDelayMsHelp => FieldHelp(nameof(MediaUnavailableDelayMsInput), Texts.T("stats.settings.unitMs") + ". " + MediaUnavailableDelayMsHint);
    public string GalleryPostTagChipLimitHelp => FieldHelp(nameof(GalleryPostTagChipLimitInput), Texts.T("settings.unitCount") + ". " + GalleryPostTagChipLimitHint);
    public string GalleryThreadDockHeightHelp => FieldHelp(nameof(GalleryThreadDockHeightInput), Texts.T("settings.unitDip") + ". " + GalleryThreadDockHeightHint);

    private static readonly string[] ViewerHelpProperties =
    {
        nameof(GallerySlideshowVideoSecondsHelp), nameof(GallerySlideshowVideoRepeatsHelp), nameof(ControlsIdleHideMsHelp),
        nameof(FullscreenHeaderHideDelayMsHelp),
        nameof(GalleryFilmstripHeightHelp), nameof(GalleryFilmstripPreloadHelp), nameof(GalleryVideoSeekStepSecondsHelp),
        nameof(GalleryFrameDirectoryHelp),
        nameof(GalleryVideoSeekShortSecondsHelp), nameof(GalleryVideoSeekFarSecondsHelp), nameof(GalleryVideoVolumeWheelStepHelp),
        nameof(MediaBadgeCollapseBelowHelp), nameof(MediaBadgeHideBelowHelp), nameof(MediaBadgeMaxPerCornerHelp), nameof(GalleryStatusDwellMsHelp), nameof(MediaUnavailableDelayMsHelp),
        nameof(GalleryFilmstripTileGapHelp), nameof(GalleryPostTagChipLimitHelp), nameof(GalleryThreadDockHeightHelp), nameof(HeaderTaglineIntervalMinutesHelp)
    };

    private static readonly string[] ViewerTextProperties =
    {
        nameof(GalleryVideoRepeatLabel), nameof(GalleryVideoRepeatHint), nameof(GalleryKeepVideoSpeedLabel), nameof(GalleryKeepVideoSpeedHint),
        nameof(GallerySlideshowVideoRuleLabel), nameof(GallerySlideshowVideoRuleHint),
        nameof(GallerySlideshowVideoSecondsLabel), nameof(GallerySlideshowVideoSecondsHint), nameof(GallerySlideshowVideoRepeatsLabel),
        nameof(GallerySlideshowVideoRepeatsHint), nameof(ControlsIdleHideMsLabel), nameof(ControlsIdleHideMsHint),
        nameof(ReaderNavigationModeLabel), nameof(ReaderNavigationModeHint), nameof(ReaderNavigationShowPositionLabel), nameof(ReaderNavigationShowPositionHint),
        nameof(GalleryFilmstripLabel), nameof(GalleryFilmstripHint), nameof(GalleryFilmstripHeightLabel), nameof(GalleryFilmstripHeightHint),
        nameof(TileHoverPreviewLabel), nameof(TileHoverPreviewHint),
        nameof(GalleryFilmstripPreloadLabel), nameof(GalleryFilmstripPreloadHint), nameof(MediaFocusHidesHeaderLabel), nameof(MediaFocusHidesHeaderHint),
        nameof(FullscreenHeaderHideDelayMsLabel), nameof(FullscreenHeaderHideDelayMsHint),
        nameof(GalleryLayoutResetLabel), nameof(GalleryLayoutResetHint), nameof(GalleryVideoSeekStepSecondsLabel), nameof(GalleryVideoSeekStepSecondsHint),
        nameof(GalleryFrameDirectoryLabel), nameof(GalleryFrameDirectoryHint), nameof(GalleryFrameDirectoryResetLabel),
        nameof(GalleryVideoSeekShortSecondsLabel), nameof(GalleryVideoSeekShortSecondsHint), nameof(GalleryVideoSeekFarSecondsLabel), nameof(GalleryVideoSeekFarSecondsHint),
        nameof(GalleryVideoVolumeWheelStepLabel), nameof(GalleryVideoVolumeWheelStepHint),
        nameof(MediaBadgeCollapseBelowLabel), nameof(MediaBadgeCollapseBelowHint), nameof(MediaBadgeHideBelowLabel), nameof(MediaBadgeHideBelowHint),
        nameof(MediaBadgeMaxPerCornerLabel), nameof(MediaBadgeMaxPerCornerHint), nameof(GalleryStatusDwellMsLabel), nameof(GalleryStatusDwellMsHint), nameof(MediaUnavailableDelayMsLabel), nameof(MediaUnavailableDelayMsHint),
        nameof(GalleryFilmstripTileGapLabel), nameof(GalleryFilmstripTileGapHint), nameof(GalleryPostTagChipLimitLabel), nameof(GalleryPostTagChipLimitHint),
        nameof(GalleryThreadDockHeightLabel), nameof(GalleryThreadDockHeightHint),
        nameof(GalleryFilmstripFlagFavoriteLabel), nameof(GalleryFilmstripFlagFavoriteHint), nameof(GalleryFilmstripFlagRatingLabel),
        nameof(GalleryFilmstripFlagRatingHint), nameof(GalleryFilmstripFlagUntaggedLabel), nameof(GalleryFilmstripFlagUntaggedHint),
        nameof(GalleryWheelModeLabel), nameof(GalleryWheelModeHint),
        nameof(GalleryBackgroundLabel), nameof(GalleryBackgroundHint)
    };

    private void RaiseViewerVisibilityChanged() => Raise(new[] { nameof(IsGallerySlideshowVideoSeconds), nameof(IsGallerySlideshowVideoRepeats) });

    /// <summary>A language change refreshes text only; it is not a change of any value.</summary>
    private void RaiseViewerTextsChanged() => Raise(ViewerTextProperties.Concat(ViewerHelpProperties));

    private void NotifyViewerHelpChanged() => Raise(ViewerHelpProperties);

    /// <summary>Rebuilds the localized rule choices and restores the semantic selection (called with the other choices).</summary>
    private void RefreshViewerChoices()
    {
        string rule = SelectedGallerySlideshowVideoRule?.Value ?? _initialGalleryPlayback?.VideoRule.ToString() ?? nameof(SlideshowVideoRule.PlayOnce);
        GallerySlideshowVideoRuleChoices = new SettingsChoice[]
        {
            new(nameof(SlideshowVideoRule.PlayOnce), GalleryPlaybackCatalog.Get("viewer.playback.videoRule.once")),
            new(nameof(SlideshowVideoRule.LoopAtLeastSeconds), GalleryPlaybackCatalog.Get("viewer.playback.videoRule.atLeast")),
            new(nameof(SlideshowVideoRule.RepeatTimes), GalleryPlaybackCatalog.Get("viewer.playback.videoRule.repeat")),
        };
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GallerySlideshowVideoRuleChoices)));
        SelectedGallerySlideshowVideoRule = GallerySlideshowVideoRuleChoices.FirstOrDefault(item => item.Value == rule) ?? GallerySlideshowVideoRuleChoices[0];
        RefreshReaderNavigationModeChoices(SelectedReaderNavigationMode?.Value ?? _config.ReaderNavigationMode);
        RefreshGalleryFilmstripFlagUntaggedChoices(SelectedGalleryFilmstripFlagUntagged?.Value ?? _config.GalleryFilmstripFlagUntagged);
        RefreshGalleryWheelModeChoices(SelectedGalleryWheelMode?.Value ?? _config.GalleryWheelMode);
        RefreshGalleryBackgroundChoices(SelectedGalleryBackground?.Value ?? _config.GalleryBackground);
        if (_refreshingLanguageLabels) RaiseViewerVisibilityChanged();
    }

    /// <summary>Rebuilds the localized mode choices (Auto / Always / Off) and selects <paramref name="mode"/>.</summary>
    private void RefreshReaderNavigationModeChoices(string mode)
    {
        ReaderNavigationModeChoices = new SettingsChoice[]
        {
            new(Config.ReaderNavigationModeAuto, Texts.T("settings.reader.navigation.auto")),
            new(Config.ReaderNavigationModeAlways, Texts.T("settings.reader.navigation.always")),
            new(Config.ReaderNavigationModeOff, Texts.T("settings.reader.navigation.off")),
        };
        Raise(new[] { nameof(ReaderNavigationModeChoices) });
        SelectedReaderNavigationMode = ReaderNavigationModeChoices.FirstOrDefault(item => item.Value == mode) ?? ReaderNavigationModeChoices[0];
    }

    /// <summary>Rebuilds the localized choices of the filmstrip's "no tags yet" mark (never / with the tagging view / always) and selects <paramref name="mode"/>.</summary>
    private void RefreshGalleryFilmstripFlagUntaggedChoices(string mode)
    {
        GalleryFilmstripFlagUntaggedChoices = new SettingsChoice[]
        {
            new(Config.GalleryFilmstripUntaggedWithTagging, Texts.T("settings.galleryFilmstripFlagUntagged.tagging")),
            new(Config.GalleryFilmstripUntaggedAlways, Texts.T("settings.galleryFilmstripFlagUntagged.always")),
            new(Config.GalleryFilmstripUntaggedOff, Texts.T("settings.galleryFilmstripFlagUntagged.off")),
        };
        Raise(new[] { nameof(GalleryFilmstripFlagUntaggedChoices) });
        SelectedGalleryFilmstripFlagUntagged = GalleryFilmstripFlagUntaggedChoices.FirstOrDefault(item => item.Value == mode) ?? GalleryFilmstripFlagUntaggedChoices[0];
    }

    /// <summary>The video choices from the playback baseline (start, discard, after a save).</summary>
    private void LoadGalleryVideoDraft(GalleryPlaybackPreferences baseline)
    {
        GalleryVideoRepeat = baseline.VideoRepeat;
        GalleryKeepVideoSpeed = baseline.KeepVideoSpeed;
        string rule = baseline.VideoRule.ToString();
        SelectedGallerySlideshowVideoRule = GallerySlideshowVideoRuleChoices.FirstOrDefault(item => item.Value == rule) ?? new(rule, rule);
        GallerySlideshowVideoSeconds = baseline.VideoSeconds;
        GallerySlideshowVideoRepeats = baseline.VideoRepeats;
        ResetNumber(GallerySlideshowVideoSecondsInput, baseline.VideoSeconds);
        ResetNumber(GallerySlideshowVideoRepeatsInput, baseline.VideoRepeats);
        RaiseViewerVisibilityChanged();
    }

    /// <summary>Updates the filmstrip setting when the gallery changes its live View layout (for example with Shift+L).</summary>
    internal void RefreshConfirmedGalleryFilmstrip(bool shown)
    {
        if (_isClosed) return;
        GalleryFilmstrip = shown;
    }

    /// <summary>The idle time from <paramref name="config"/> (start, discard, after a save). <paramref name="layoutReset"/>: the section reset also resets the gallery layout.</summary>
    private void LoadViewerDraft(Config config, bool layoutReset = false, bool captureBaseline = true)
    {
        GalleryLayoutResetPending = layoutReset;
        // The minutes of the header tagline load with the page (start, discard, after a save); the Interface reset sets them itself, so the viewer reset leaves them.
        if (!layoutReset) LoadHeaderTaglineIntervalDraft(config.HeaderTaglineIntervalMinutes);
        ControlsIdleHideMs = config.ControlsIdleHideMs;
        ResetNumber(ControlsIdleHideMsInput, config.ControlsIdleHideMs);
        RefreshReaderNavigationModeChoices(config.ReaderNavigationMode);
        ReaderNavigationShowPosition = config.ReaderNavigationShowPosition;
        RefreshGalleryWheelModeChoices(config.GalleryWheelMode);
        RefreshGalleryBackgroundChoices(config.GalleryBackground);
        GalleryFilmstrip = config.GalleryFilmstrip;
        GalleryFilmstripFlagFavorite = config.GalleryFilmstripFlagFavorite;
        GalleryFilmstripFlagRating = config.GalleryFilmstripFlagRating;
        RefreshGalleryFilmstripFlagUntaggedChoices(config.GalleryFilmstripFlagUntagged);
        if (!layoutReset && captureBaseline) _initialGalleryFilmstrip = config.GalleryFilmstrip; // the section reset and draft import edit this draft, not a new load
        MediaFocusHidesHeader = config.MediaFocusHidesHeader;
        FullscreenHeaderHideDelayMs = config.FullscreenHeaderHideDelayMs;
        ResetNumber(FullscreenHeaderHideDelayMsInput, config.FullscreenHeaderHideDelayMs);
        TileHoverPreview = config.TileHoverPreview;
        GalleryFilmstripHeight = config.GalleryFilmstripHeight;
        GalleryFilmstripPreload = config.GalleryFilmstripPreload;
        ResetNumber(GalleryFilmstripHeightInput, config.GalleryFilmstripHeight);
        ResetNumber(GalleryFilmstripPreloadInput, config.GalleryFilmstripPreload);
        GalleryVideoSeekStepSeconds = config.GalleryVideoSeekStepSeconds;
        ResetNumber(GalleryVideoSeekStepSecondsInput, config.GalleryVideoSeekStepSeconds);
        GalleryFrameDirectory = layoutReset ? string.Empty : config.GalleryFrameDirectory;
        GalleryVideoSeekShortSeconds = config.GalleryVideoSeekShortSeconds;
        ResetNumber(GalleryVideoSeekShortSecondsInput, config.GalleryVideoSeekShortSeconds);
        GalleryVideoSeekFarSeconds = config.GalleryVideoSeekFarSeconds;
        ResetNumber(GalleryVideoSeekFarSecondsInput, config.GalleryVideoSeekFarSeconds);
        GalleryVideoVolumeWheelStep = config.GalleryVideoVolumeWheelStep;
        ResetNumber(GalleryVideoVolumeWheelStepInput, config.GalleryVideoVolumeWheelStep);
        MediaBadgeCollapseBelow = config.MediaBadgeCollapseBelow;
        ResetNumber(MediaBadgeCollapseBelowInput, config.MediaBadgeCollapseBelow);
        MediaBadgeHideBelow = config.MediaBadgeHideBelow;
        ResetNumber(MediaBadgeHideBelowInput, config.MediaBadgeHideBelow);
        MediaBadgeMaxPerCorner = config.MediaBadgeMaxPerCorner;
        ResetNumber(MediaBadgeMaxPerCornerInput, config.MediaBadgeMaxPerCorner);
        GalleryStatusDwellMs = config.GalleryStatusDwellMs;
        ResetNumber(GalleryStatusDwellMsInput, config.GalleryStatusDwellMs);
        MediaUnavailableDelayMs = config.MediaUnavailableDelayMs;
        ResetNumber(MediaUnavailableDelayMsInput, config.MediaUnavailableDelayMs);
        GalleryPostTagChipLimit = config.GalleryPostTagChipLimit;
        ResetNumber(GalleryPostTagChipLimitInput, config.GalleryPostTagChipLimit);
        GalleryThreadDockHeight = config.GalleryThreadDockHeight;
        ResetNumber(GalleryThreadDockHeightInput, config.GalleryThreadDockHeight);
        GalleryFilmstripTileGap = config.GalleryFilmstripTileGap;
        ResetNumber(GalleryFilmstripTileGapInput, config.GalleryFilmstripTileGap);
    }

    private void ApplyViewerDraft(Config candidate)
    {
        candidate.ControlsIdleHideMs = GetInteger(ControlsIdleHideMs, ControlsIdleHideMsLabel, Config.ControlsIdleHideMsMinimum, Config.ControlsIdleHideMsMaximum);
        candidate.ReaderNavigationMode = SelectedReaderNavigationMode?.Value ?? _config.ReaderNavigationMode;
        candidate.ReaderNavigationShowPosition = ReaderNavigationShowPosition;
        candidate.GalleryWheelMode = SelectedGalleryWheelMode?.Value ?? _config.GalleryWheelMode;
        candidate.GalleryBackground = SelectedGalleryBackground?.Value ?? _config.GalleryBackground;
        candidate.GalleryFilmstrip = GalleryFilmstrip;
        candidate.GalleryFilmstripFlagFavorite = GalleryFilmstripFlagFavorite;
        candidate.GalleryFilmstripFlagRating = GalleryFilmstripFlagRating;
        candidate.GalleryFilmstripFlagUntagged = SelectedGalleryFilmstripFlagUntagged?.Value ?? _config.GalleryFilmstripFlagUntagged;
        candidate.SettingsBaselineGalleryFilmstrip = _initialGalleryFilmstrip;
        candidate.MediaFocusHidesHeader = MediaFocusHidesHeader;
        candidate.FullscreenHeaderHideDelayMs = GetInteger(FullscreenHeaderHideDelayMs, FullscreenHeaderHideDelayMsLabel,
            Config.FullscreenHeaderHideDelayMsMinimum, Config.FullscreenHeaderHideDelayMsMaximum);
        candidate.TileHoverPreview = TileHoverPreview;
        candidate.GalleryLayoutResetRequested = GalleryLayoutResetPending;
        candidate.HeaderTaglineIntervalMinutes = HeaderTaglineIntervalForSave();
        candidate.GalleryFilmstripHeight = GetInteger(GalleryFilmstripHeight, GalleryFilmstripHeightLabel, Config.GalleryFilmstripHeightMinimum, Config.GalleryFilmstripHeightMaximum);
        candidate.GalleryFilmstripTileGap = GetInteger(GalleryFilmstripTileGap, GalleryFilmstripTileGapLabel, Config.GalleryFilmstripTileGapMinimum, Config.GalleryFilmstripTileGapMaximum);
        candidate.GalleryStatusDwellMs = GetInteger(GalleryStatusDwellMs, GalleryStatusDwellMsLabel, Config.GalleryStatusDwellMsMinimum, Config.GalleryStatusDwellMsMaximum);
        candidate.MediaUnavailableDelayMs = GetInteger(MediaUnavailableDelayMs, MediaUnavailableDelayMsLabel, Config.MediaUnavailableDelayMsMinimum, Config.MediaUnavailableDelayMsMaximum);
        candidate.GalleryPostTagChipLimit = GetInteger(GalleryPostTagChipLimit, GalleryPostTagChipLimitLabel, Config.GalleryPostTagChipLimitMinimum, Config.GalleryPostTagChipLimitMaximum);
        candidate.GalleryThreadDockHeight = GetInteger(GalleryThreadDockHeight, GalleryThreadDockHeightLabel, Config.GalleryThreadDockHeightMinimum, Config.GalleryThreadDockHeightMaximum);
        candidate.GalleryFilmstripPreload = GetInteger(GalleryFilmstripPreload, GalleryFilmstripPreloadLabel, Config.GalleryFilmstripPreloadMinimum, Config.GalleryFilmstripPreloadMaximum);
        candidate.GalleryVideoSeekStepSeconds = GetInteger(GalleryVideoSeekStepSeconds, GalleryVideoSeekStepSecondsLabel, Config.GalleryVideoSeekStepSecondsMinimum, Config.GalleryVideoSeekStepSecondsMaximum);
        candidate.GalleryFrameDirectory = GalleryFrameDirectory.Trim();
        candidate.GalleryVideoSeekShortSeconds = GetInteger(GalleryVideoSeekShortSeconds, GalleryVideoSeekShortSecondsLabel, Config.GalleryVideoSeekShortSecondsMinimum, Config.GalleryVideoSeekShortSecondsMaximum);
        candidate.GalleryVideoSeekFarSeconds = GetInteger(GalleryVideoSeekFarSeconds, GalleryVideoSeekFarSecondsLabel, Config.GalleryVideoSeekFarSecondsMinimum, Config.GalleryVideoSeekFarSecondsMaximum);
        candidate.GalleryVideoVolumeWheelStep = GetInteger(GalleryVideoVolumeWheelStep, GalleryVideoVolumeWheelStepLabel, Config.GalleryVideoVolumeWheelStepMinimum, Config.GalleryVideoVolumeWheelStepMaximum);
        candidate.MediaBadgeCollapseBelow = GetInteger(MediaBadgeCollapseBelow, MediaBadgeCollapseBelowLabel, Config.MediaBadgeCollapseBelowMinimum, Config.MediaBadgeCollapseBelowMaximum);
        candidate.MediaBadgeHideBelow = GetInteger(MediaBadgeHideBelow, MediaBadgeHideBelowLabel, Config.MediaBadgeHideBelowMinimum, Config.MediaBadgeHideBelowMaximum);
        candidate.MediaBadgeMaxPerCorner = GetInteger(MediaBadgeMaxPerCorner, MediaBadgeMaxPerCornerLabel, Config.MediaBadgeMaxPerCornerMinimum, Config.MediaBadgeMaxPerCornerMaximum);
    }

    /// <summary>A hidden row keeps its draft when that is valid and the saved value otherwise; it never blocks a save.</summary>
    private static int ViewerNumber(decimal? draft, int minimum, int maximum, int saved) =>
        draft.HasValue && draft >= minimum && draft <= maximum && decimal.Truncate(draft.Value) == draft.Value ? decimal.ToInt32(draft.Value) : saved;

    private (bool Repeat, SlideshowVideoRule Rule, int Seconds, int Repeats, bool KeepSpeed) CaptureGalleryVideoDraft() => (GalleryVideoRepeat, SelectedVideoRule,
        ViewerNumber(GallerySlideshowVideoSeconds, Config.GallerySlideshowVideoSecondsMinimum, Config.GallerySlideshowVideoSecondsMaximum, _initialGalleryPlayback.VideoSeconds),
        ViewerNumber(GallerySlideshowVideoRepeats, Config.GallerySlideshowVideoRepeatsMinimum, Config.GallerySlideshowVideoRepeatsMaximum, _initialGalleryPlayback.VideoRepeats),
        GalleryKeepVideoSpeed);

    private IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> ViewerNumericFields()
    {
        yield return (GallerySlideshowVideoSecondsInput, GallerySlideshowVideoSeconds, GallerySlideshowVideoSecondsLabel, Texts.T("settings.unitSeconds"),
            Config.GallerySlideshowVideoSecondsMinimum, Config.GallerySlideshowVideoSecondsMaximum, true);
        yield return (GallerySlideshowVideoRepeatsInput, GallerySlideshowVideoRepeats, GallerySlideshowVideoRepeatsLabel, Texts.T("settings.unitCount"),
            Config.GallerySlideshowVideoRepeatsMinimum, Config.GallerySlideshowVideoRepeatsMaximum, true);
        yield return (ControlsIdleHideMsInput, ControlsIdleHideMs, ControlsIdleHideMsLabel, Texts.T("stats.settings.unitMs"),
            Config.ControlsIdleHideMsMinimum, Config.ControlsIdleHideMsMaximum, true);
        yield return (FullscreenHeaderHideDelayMsInput, FullscreenHeaderHideDelayMs, FullscreenHeaderHideDelayMsLabel, Texts.T("settings.unitMilliseconds"),
            Config.FullscreenHeaderHideDelayMsMinimum, Config.FullscreenHeaderHideDelayMsMaximum, true);
        yield return (GalleryFilmstripHeightInput, GalleryFilmstripHeight, GalleryFilmstripHeightLabel, Texts.T("settings.unitDip"),
            Config.GalleryFilmstripHeightMinimum, Config.GalleryFilmstripHeightMaximum, true);
        yield return (GalleryFilmstripPreloadInput, GalleryFilmstripPreload, GalleryFilmstripPreloadLabel, Texts.T("settings.unitCount"),
            Config.GalleryFilmstripPreloadMinimum, Config.GalleryFilmstripPreloadMaximum, true);
        yield return (GalleryVideoSeekStepSecondsInput, GalleryVideoSeekStepSeconds, GalleryVideoSeekStepSecondsLabel, Texts.T("settings.unitSeconds"),
            Config.GalleryVideoSeekStepSecondsMinimum, Config.GalleryVideoSeekStepSecondsMaximum, true);
        yield return (GalleryVideoSeekShortSecondsInput, GalleryVideoSeekShortSeconds, GalleryVideoSeekShortSecondsLabel, Texts.T("settings.unitSeconds"),
            Config.GalleryVideoSeekShortSecondsMinimum, Config.GalleryVideoSeekShortSecondsMaximum, true);
        yield return (GalleryVideoSeekFarSecondsInput, GalleryVideoSeekFarSeconds, GalleryVideoSeekFarSecondsLabel, Texts.T("settings.unitSeconds"),
            Config.GalleryVideoSeekFarSecondsMinimum, Config.GalleryVideoSeekFarSecondsMaximum, true);
        yield return (GalleryVideoVolumeWheelStepInput, GalleryVideoVolumeWheelStep, GalleryVideoVolumeWheelStepLabel, Texts.T("settings.unitPercent"),
            Config.GalleryVideoVolumeWheelStepMinimum, Config.GalleryVideoVolumeWheelStepMaximum, true);
        yield return (MediaBadgeCollapseBelowInput, MediaBadgeCollapseBelow, MediaBadgeCollapseBelowLabel, Texts.T("settings.unitDip"),
            Config.MediaBadgeCollapseBelowMinimum, Config.MediaBadgeCollapseBelowMaximum, true);
        yield return (MediaBadgeHideBelowInput, MediaBadgeHideBelow, MediaBadgeHideBelowLabel, Texts.T("settings.unitDip"),
            Config.MediaBadgeHideBelowMinimum, Config.MediaBadgeHideBelowMaximum, true);
        yield return (MediaBadgeMaxPerCornerInput, MediaBadgeMaxPerCorner, MediaBadgeMaxPerCornerLabel, Texts.T("settings.unitCount"),
            Config.MediaBadgeMaxPerCornerMinimum, Config.MediaBadgeMaxPerCornerMaximum, true);
        yield return (GalleryStatusDwellMsInput, GalleryStatusDwellMs, GalleryStatusDwellMsLabel, Texts.T("stats.settings.unitMs"),
            Config.GalleryStatusDwellMsMinimum, Config.GalleryStatusDwellMsMaximum, true);
        yield return (MediaUnavailableDelayMsInput, MediaUnavailableDelayMs, MediaUnavailableDelayMsLabel, Texts.T("stats.settings.unitMs"),
            Config.MediaUnavailableDelayMsMinimum, Config.MediaUnavailableDelayMsMaximum, true);
        yield return (GalleryPostTagChipLimitInput, GalleryPostTagChipLimit, GalleryPostTagChipLimitLabel, Texts.T("settings.unitCount"),
            Config.GalleryPostTagChipLimitMinimum, Config.GalleryPostTagChipLimitMaximum, true);
        yield return (GalleryThreadDockHeightInput, GalleryThreadDockHeight, GalleryThreadDockHeightLabel, Texts.T("settings.unitDip"),
            Config.GalleryThreadDockHeightMinimum, Config.GalleryThreadDockHeightMaximum, true);
        yield return (GalleryFilmstripTileGapInput, GalleryFilmstripTileGap, GalleryFilmstripTileGapLabel, Texts.T("settings.unitDip"),
            Config.GalleryFilmstripTileGapMinimum, Config.GalleryFilmstripTileGapMaximum, true);
    }
}
