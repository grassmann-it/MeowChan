using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;

namespace MeowChan;

public partial class SettingsEditor
{
    // Keep the XAML ranges bound to the component contracts instead of duplicating
    // the numbers beside the controls. The same values are used by Config validation
    // and by the live reader/gallery stores.
    public int ReaderThumbnailWidthMinimum => Config.ReaderThumbnailWidthMinimum;
    public int ReaderOpeningMediaWidthMinimum => Config.ReaderOpeningMediaWidthMinimum;
    public int ReaderThumbnailWidthMaximum => Config.ReaderThumbnailWidthMaximum;
    public int ReaderOpeningMediaWidthMaximum => Config.ReaderOpeningMediaWidthMaximum;
    public int ReaderFoldLinesMinimum => Config.ReaderFoldLinesMinimum;
    public int ReaderFoldLinesMaximum => Config.ReaderFoldLinesMaximum;
    public int ReaderPreviewLinesMinimum => Config.ReaderPreviewLinesMinimum;
    public int ReaderPreviewLinesMaximum => Config.ReaderPreviewLinesMaximum;
    public int ReaderPreviewDelayMsMinimum => Config.ReaderPreviewDelayMsMinimum;
    public int ReaderPreviewDelayMsMaximum => Config.ReaderPreviewDelayMsMaximum;
    public int ReaderReplyStepMinimum => Config.ReaderReplyStepMinimum;
    public int ReaderReplyStepMaximum => Config.ReaderReplyStepMaximum;
    public int ReaderReplyLinesMinimum => Config.ReaderReplyLinesMinimum;
    public int ReaderReplyLinesMaximum => Config.ReaderReplyLinesMaximum;
    public int ReaderThreadingDepthMinimum => Config.ReaderThreadingDepthMinimum;
    public int ReaderThreadingDepthMaximum => Config.ReaderThreadingDepthMaximum;
    public int ReadingHistoryLimitMinimum => Config.ReadingHistoryLimitMinimum;
    public int ReadingHistoryMenuEntriesMinimum => Config.ReadingHistoryMenuEntriesMinimum;
    public int ReadingHistoryMenuEntriesMaximum => Config.ReadingHistoryMenuEntriesMaximum;
    public int ReaderMediaSidebarWidthMinimum => Config.ReaderMediaSidebarWidthMinimum;
    public int ReaderMediaSidebarWidthMaximum => Config.ReaderMediaSidebarWidthMaximum;
    public int ReaderMediaSidebarMinimumWidthMinimum => Config.ReaderMediaSidebarMinimumWidthMinimum;
    public int ReaderMediaSidebarMinimumWidthMaximum => Config.ReaderMediaSidebarMinimumWidthMaximum;
    public int ReaderContentMinimumWidthMinimum => ReaderDisplayPreferences.ContentWidthMinimum;
    public int ReaderContentMinimumWidthMaximum => ReaderDisplayPreferences.ContentWidthMaximum;
    public int ReaderInlineVideoMaxPlayersMinimum => Config.ReaderInlineVideoMaxPlayersMinimum;
    public int ReaderInlineVideoMaxPlayersMaximum => Config.ReaderInlineVideoMaxPlayersMaximum;
    public int ReaderInlineVideoMaxFileMiBMinimum => Config.ReaderInlineVideoMaxFileMiBMinimum;
    public int ReaderInlineVideoMaxFileMiBMaximum => Config.ReaderInlineVideoMaxFileMiBMaximum;
    private const int PixelsPerMegapixel = 1_000_000;
    public int SidebarPreviewMaximumMegapixelsMinimum => Config.SidebarPreviewMaximumPixelsMinimum / PixelsPerMegapixel;
    public int SidebarPreviewMaximumMegapixelsMaximum => Config.SidebarPreviewMaximumPixelsMaximum / PixelsPerMegapixel;
    public int ReaderMediaStripLimitMinimum => Config.ReaderMediaStripLimitMinimum;
    public int ReaderMediaStripLimitMaximum => Config.ReaderMediaStripLimitMaximum;
    public int ReaderMediaGridTextLimitMinimum => Config.ReaderMediaGridTextLimitMinimum;
    public int ReaderMediaGridTextLimitMaximum => Config.ReaderMediaGridTextLimitMaximum;
    public int ReaderPreviewPrefetchPostsMinimum => Config.ReaderPreviewPrefetchPostsMinimum;
    public int ReaderPreviewPrefetchPostsMaximum => Config.ReaderPreviewPrefetchPostsMaximum;
    public int ReaderPreviewSizeMemoryMinimum => Config.ReaderPreviewSizeMemoryMinimum;
    public int ReaderPreviewSizeMemoryMaximum => Config.ReaderPreviewSizeMemoryMaximum;
    public int ReadingHistoryLimitMaximum => Config.ReadingHistoryLimitMaximum;
    public int ReaderTextlessMediaWidthMinimum => Config.ReaderTextlessMediaWidthMinimum;
    public int ReaderTextlessMediaWidthMaximum => Config.ReaderTextlessMediaWidthMaximum;
    public int ReaderFocusedMediaScalePercentMinimum => Config.ReaderFocusedMediaScalePercentMinimum;
    public int ReaderFocusedMediaScalePercentMaximum => Config.ReaderFocusedMediaScalePercentMaximum;
    public int ReaderFocusedPostTopPaddingPercentMinimum => Config.ReaderFocusedPostTopPaddingPercentMinimum;
    public int ReaderFocusedPostTopPaddingPercentMaximum => Config.ReaderFocusedPostTopPaddingPercentMaximum;
    public int ReaderHoverEnlargeSizeMinimum => Config.ReaderHoverEnlargeSizeMinimum;
    public int ReaderHoverEnlargeSizeMaximum => Config.ReaderHoverEnlargeSizeMaximum;
    public int ReaderHoverEnlargeDelayMsMinimum => Config.ReaderHoverEnlargeDelayMsMinimum;
    public int ReaderHoverEnlargeDelayMsMaximum => Config.ReaderHoverEnlargeDelayMsMaximum;
    public int GalleryFitMaxUpscalePercentMinimum => Config.GalleryFitMaxUpscalePercentMinimum;
    public int GalleryFitMaxUpscalePercentMaximum => Config.GalleryFitMaxUpscalePercentMaximum;
    public int GalleryMaxZoomPercentMinimum => Config.GalleryMaxZoomPercentMinimum;
    public int GalleryMaxZoomPercentMaximum => Config.GalleryMaxZoomPercentMaximum;
    public int PostFilterRuleLimitMinimum => Config.PostFilterRuleLimitMinimum;
    public int PostFilterRuleLimitMaximum => Config.PostFilterRuleLimitMaximum;
    public int HiddenPostLimitMinimum => Config.HiddenPostLimitMinimum;
    public int HiddenPostLimitMaximum => Config.HiddenPostLimitMaximum;
    public string ReaderDisplayTitle => Texts.T("settings.reader.display");
    public string ReaderLongPostsTitle => Texts.T("settings.reader.longPosts");
    private decimal? _readerThumbnailWidth;
    private decimal? _readerOpeningMediaWidth;
    public decimal? ReaderThumbnailWidth { get => _readerThumbnailWidth; set => SetField(ref _readerThumbnailWidth, value, nameof(ReaderThumbnailWidth)); }
    public string ReaderThumbnailWidthLabel => Texts.T("settings.reader.thumbnailWidth");
    public string ReaderThumbnailWidthHint => Texts.T("settings.reader.thumbnailWidth.hint") + " " + DefaultAndRange(ResetDefaults.Values.ReaderThumbnailWidth, Config.ReaderThumbnailWidthMinimum, Config.ReaderThumbnailWidthMaximum);
    public string ReaderThumbnailWidthHelp => FieldHelp(nameof(ReaderThumbnailWidthInput), ReaderThumbnailWidthHint);
    public decimal? ReaderOpeningMediaWidth { get => _readerOpeningMediaWidth; set => SetField(ref _readerOpeningMediaWidth, value, nameof(ReaderOpeningMediaWidth)); }
    public string ReaderOpeningMediaWidthLabel => Texts.T("settings.reader.openingMediaWidth");
    public string ReaderOpeningMediaWidthHint => Texts.T("settings.reader.openingMediaWidth.hint") + " " + DefaultAndRange(ResetDefaults.Values.ReaderOpeningMediaWidth, Config.ReaderOpeningMediaWidthMinimum, Config.ReaderOpeningMediaWidthMaximum);
    public string ReaderOpeningMediaWidthHelp => FieldHelp(nameof(ReaderOpeningMediaWidthInput), ReaderOpeningMediaWidthHint);

    private decimal? _archiveThreadPreviewSize;
    public decimal? ArchiveThreadPreviewSize { get => _archiveThreadPreviewSize; set => SetField(ref _archiveThreadPreviewSize, value, nameof(ArchiveThreadPreviewSize)); }
    public int ArchiveThreadPreviewSizeMinimum => Config.ArchiveThreadPreviewSizeMinimum;
    public int ArchiveThreadPreviewSizeMaximum => Config.ArchiveThreadPreviewSizeMaximum;
    public string ArchiveThreadPreviewSizeLabel => Texts.T("settings.archive.threadPreviewSize");
    public string ArchiveThreadPreviewSizeHint => Texts.T("settings.archive.threadPreviewSize.hint", Config.ArchiveThreadPreviewSizeDefault)
        + " " + Texts.T("settings.reader.range", Config.ArchiveThreadPreviewSizeMinimum, Config.ArchiveThreadPreviewSizeMaximum);
    public string ArchiveThreadPreviewSizeHelp => FieldHelp(nameof(ArchiveThreadPreviewSizeInput), ArchiveThreadPreviewSizeHint);
    private decimal? _readerFoldLines;
    public decimal? ReaderFoldLines { get => _readerFoldLines; set => SetField(ref _readerFoldLines, value, nameof(ReaderFoldLines)); }
    public string ReaderFoldLinesLabel => Texts.T("settings.reader.foldLines");
    public string ReaderFoldLinesHint => Texts.T("settings.reader.foldLines.hint") + " " + DefaultAndRange(ResetDefaults.Values.ReaderFoldLines, Config.ReaderFoldLinesMinimum, Config.ReaderFoldLinesMaximum);
    public string ReaderFoldLinesHelp => FieldHelp(nameof(ReaderFoldLinesInput), ReaderFoldLinesHint);
    private decimal? _readerPreviewLines;
    public decimal? ReaderPreviewLines { get => _readerPreviewLines; set => SetField(ref _readerPreviewLines, value, nameof(ReaderPreviewLines)); }
    public string ReaderPreviewLinesLabel => Texts.T("settings.reader.previewLines");
    public string ReaderPreviewLinesHint => Texts.T("settings.reader.previewLines.hint") + " " + DefaultAndRange(ResetDefaults.Values.ReaderPreviewLines, Config.ReaderPreviewLinesMinimum, Config.ReaderPreviewLinesMaximum);
    public string ReaderPreviewLinesHelp => FieldHelp(nameof(ReaderPreviewLinesInput), ReaderPreviewLinesHint);
    private decimal? _readerPreviewDelayMs;
    public decimal? ReaderPreviewDelayMs { get => _readerPreviewDelayMs; set => SetField(ref _readerPreviewDelayMs, value, nameof(ReaderPreviewDelayMs)); }
    public string ReaderPreviewDelayMsLabel => Texts.T("settings.reader.previewDelay");
    public string ReaderPreviewDelayMsHint => Texts.T("settings.reader.previewDelay.hint") + " " + DefaultAndRange(ResetDefaults.Values.ReaderPreviewDelayMs, Config.ReaderPreviewDelayMsMinimum, Config.ReaderPreviewDelayMsMaximum);
    public string ReaderPreviewDelayMsHelp => FieldHelp(nameof(ReaderPreviewDelayMsInput), ReaderPreviewDelayMsHint);
    private decimal? _readerReplyStep;
    public decimal? ReaderReplyStep { get => _readerReplyStep; set => SetField(ref _readerReplyStep, value, nameof(ReaderReplyStep)); }
    public string ReaderReplyStepLabel => Texts.T("settings.reader.replyStep");
    public string ReaderReplyStepHint => Texts.T("settings.reader.replyStep.hint") + " " + DefaultAndRange(ResetDefaults.Values.ReaderReplyStep, Config.ReaderReplyStepMinimum, Config.ReaderReplyStepMaximum);
    public string ReaderReplyStepHelp => FieldHelp(nameof(ReaderReplyStepInput), ReaderReplyStepHint);
    private decimal? _readerReplyLines;
    public decimal? ReaderReplyLines { get => _readerReplyLines; set => SetField(ref _readerReplyLines, value, nameof(ReaderReplyLines)); }
    public string ReaderReplyLinesLabel => Texts.T("settings.reader.replyLines");
    public string ReaderReplyLinesHint => Texts.T("settings.reader.replyLines.hint") + " " + DefaultAndRange(ResetDefaults.Values.ReaderReplyLines, Config.ReaderReplyLinesMinimum, Config.ReaderReplyLinesMaximum);
    public string ReaderReplyLinesHelp => FieldHelp(nameof(ReaderReplyLinesInput), ReaderReplyLinesHint);
    private string _readerExpandReplies = Config.ReaderRepliesFocus;
    public string ReaderExpandReplies
    {
        get => _readerExpandReplies;
        set
        {
            if (_readerExpandReplies == value) return;
            SetField(ref _readerExpandReplies, value, nameof(ReaderExpandReplies));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ReaderExpandRepliesIndex)));
        }
    }

    private static readonly string[] ReaderExpandReplyValues = [Config.ReaderRepliesFocus, Config.ReaderRepliesAlways, Config.ReaderRepliesOff];
    public string[] ReaderExpandReplyChoices => [Texts.T("settings.reader.replies.focus"), Texts.T("settings.reader.replies.always"), Texts.T("settings.reader.replies.off")];
    public int ReaderExpandRepliesIndex
    {
        get => Array.IndexOf(ReaderExpandReplyValues, ReaderExpandReplies);
        set { if (value >= 0 && value < ReaderExpandReplyValues.Length) ReaderExpandReplies = ReaderExpandReplyValues[value]; }
    }
    public string ReaderExpandRepliesLabel => Texts.T("settings.reader.expandReplies");
    public string ReaderExpandRepliesHint => Texts.T("settings.reader.expandReplies.hint");
    private decimal? _readerThreadingDepth;
    public decimal? ReaderThreadingDepth { get => _readerThreadingDepth; set => SetField(ref _readerThreadingDepth, value, nameof(ReaderThreadingDepth)); }
    public string ReaderThreadingDepthLabel => Texts.T("settings.reader.threadingDepth");
    public string ReaderThreadingDepthHint => Texts.T("settings.reader.threadingDepth.hint") + " " + DefaultAndRange(ResetDefaults.Values.ReaderThreadingDepth, Config.ReaderThreadingDepthMinimum, Config.ReaderThreadingDepthMaximum);
    public string ReaderThreadingDepthHelp => FieldHelp(nameof(ReaderThreadingDepthInput), ReaderThreadingDepthHint);
    private decimal? _galleryFitMaxUpscalePercent;
    public decimal? GalleryFitMaxUpscalePercent { get => _galleryFitMaxUpscalePercent; set => SetField(ref _galleryFitMaxUpscalePercent, value, nameof(GalleryFitMaxUpscalePercent)); }
    public string GalleryFitMaxUpscalePercentLabel => Texts.T("settings.gallery.fitUpscalePercent");
    public string GalleryFitMaxUpscalePercentHint => Texts.T("settings.gallery.fitUpscalePercent.hint") + " " + DefaultAndRange(ResetDefaults.Values.GalleryFitMaxUpscalePercent, Config.GalleryFitMaxUpscalePercentMinimum, Config.GalleryFitMaxUpscalePercentMaximum);
    public string GalleryFitMaxUpscalePercentHelp => FieldHelp(nameof(GalleryFitMaxUpscalePercentInput), GalleryFitMaxUpscalePercentHint);
    private decimal? _galleryMaxZoomPercent;
    public decimal? GalleryMaxZoomPercent { get => _galleryMaxZoomPercent; set => SetField(ref _galleryMaxZoomPercent, value, nameof(GalleryMaxZoomPercent)); }
    public string GalleryMaxZoomPercentLabel => Texts.T("settings.gallery.maxZoom");
    public string GalleryMaxZoomPercentHint => Texts.T("settings.gallery.maxZoom.hint") + " " + DefaultAndRange(ResetDefaults.Values.GalleryMaxZoomPercent, Config.GalleryMaxZoomPercentMinimum, Config.GalleryMaxZoomPercentMaximum);
    public string GalleryMaxZoomPercentHelp => FieldHelp(nameof(GalleryMaxZoomPercentInput), GalleryMaxZoomPercentHint);
    private decimal? _postFilterRuleLimit;
    public decimal? PostFilterRuleLimit { get => _postFilterRuleLimit; set => SetField(ref _postFilterRuleLimit, value, nameof(PostFilterRuleLimit)); }
    public string PostFilterRuleLimitLabel => Texts.T("settings.limits.postFilterRules");
    private int? _enabledPostFilterRules;
    public string PostFilterRuleLimitHint => (_enabledPostFilterRules is int count
            ? Texts.T("settings.limits.postFilterRules.active", count) + " "
            : CanEditDraft && !CanApplySettings ? SettingsStatusEarlyCatalog.T("settings.early.postFiltersLoading") + " " : string.Empty)
        + Texts.T("settings.limits.postFilterRules.hint") + " " + DefaultAndRange(ResetDefaults.Values.PostFilterRuleLimit, Config.PostFilterRuleLimitMinimum, Config.PostFilterRuleLimitMaximum);
    public string PostFilterRuleLimitHelp => FieldHelp(nameof(PostFilterRuleLimitInput), PostFilterRuleLimitHint);

    internal void UpdatePostFilterRules(PostFilterSnapshot? snapshot)
    {
        int? count = snapshot is { State: PostFilterStoreState.Ready }
            ? snapshot.Rules.Count(rule => rule.CanApply && rule.Enabled) : null;
        if (_enabledPostFilterRules == count) return;
        _enabledPostFilterRules = count;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PostFilterRuleLimitHint)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PostFilterRuleLimitHelp)));
    }
    private decimal? _hiddenPostLimit;
    public decimal? HiddenPostLimit { get => _hiddenPostLimit; set => SetField(ref _hiddenPostLimit, value, nameof(HiddenPostLimit)); }
    public string HiddenPostLimitLabel => Texts.T("settings.limits.hiddenPosts");
    public string HiddenPostLimitHint => Texts.T("settings.limits.hiddenPosts.hint") + " " + DefaultAndRange(ResetDefaults.Values.HiddenPostLimit, Config.HiddenPostLimitMinimum, Config.HiddenPostLimitMaximum);
    public string HiddenPostLimitHelp => FieldHelp(nameof(HiddenPostLimitInput), HiddenPostLimitHint);
    private decimal? _readingHistoryLimit;
    public decimal? ReadingHistoryLimit { get => _readingHistoryLimit; set => SetField(ref _readingHistoryLimit, value, nameof(ReadingHistoryLimit)); }
    public string ReadingHistoryLimitLabel => Texts.T("settings.reader.historyLimit");
    public string ReadingHistoryLimitHint => Texts.T("settings.reader.historyLimit.hint") + " " + DefaultAndRange(ResetDefaults.Values.ReadingHistoryLimit, Config.ReadingHistoryLimitMinimum, Config.ReadingHistoryLimitMaximum);
    public string ReadingHistoryLimitHelp => FieldHelp(nameof(ReadingHistoryLimitInput), ReadingHistoryLimitHint);
    private decimal? _readingHistoryMenuEntries;
    public decimal? ReadingHistoryMenuEntries { get => _readingHistoryMenuEntries; set => SetField(ref _readingHistoryMenuEntries, value, nameof(ReadingHistoryMenuEntries)); }
    public string ReadingHistoryMenuEntriesLabel => Texts.T("settings.reader.historyMenuEntries");
    public string ReadingHistoryMenuEntriesHint => Texts.T("settings.reader.historyMenuEntries.hint") + " " + DefaultAndRange(ResetDefaults.Values.ReadingHistoryMenuEntries, Config.ReadingHistoryMenuEntriesMinimum, Config.ReadingHistoryMenuEntriesMaximum);
    public string ReadingHistoryMenuEntriesHelp => FieldHelp(nameof(ReadingHistoryMenuEntriesInput), ReadingHistoryMenuEntriesHint);
    private decimal? _readerTextlessMediaWidth;
    public decimal? ReaderTextlessMediaWidth { get => _readerTextlessMediaWidth; set => SetField(ref _readerTextlessMediaWidth, value, nameof(ReaderTextlessMediaWidth)); }
    public string ReaderTextlessMediaWidthLabel => Texts.T("settings.reader.textlessWidth");
    public string ReaderTextlessMediaWidthHint => Texts.T("settings.reader.textlessWidth.hint") + " " + DefaultAndRange(ResetDefaults.Values.ReaderTextlessMediaWidth, Config.ReaderTextlessMediaWidthMinimum, Config.ReaderTextlessMediaWidthMaximum);
    public string ReaderTextlessMediaWidthHelp => FieldHelp(nameof(ReaderTextlessMediaWidthInput), ReaderTextlessMediaWidthHint);
    private decimal? _readerFocusedMediaScalePercent;
    public decimal? ReaderFocusedMediaScalePercent { get => _readerFocusedMediaScalePercent; set => SetField(ref _readerFocusedMediaScalePercent, value, nameof(ReaderFocusedMediaScalePercent)); }
    public string ReaderFocusedMediaScalePercentLabel => Texts.T("settings.reader.focusedScale");
    public string ReaderFocusedMediaScalePercentHint => Texts.T("settings.reader.focusedScale.hint") + " " + DefaultAndRange(ResetDefaults.Values.ReaderFocusedMediaScalePercent, Config.ReaderFocusedMediaScalePercentMinimum, Config.ReaderFocusedMediaScalePercentMaximum);
    public string ReaderFocusedMediaScalePercentHelp => FieldHelp(nameof(ReaderFocusedMediaScalePercentInput), ReaderFocusedMediaScalePercentHint);

    private decimal? _readerFocusedPostTopPaddingPercent;
    public decimal? ReaderFocusedPostTopPaddingPercent
    {
        get => _readerFocusedPostTopPaddingPercent;
        set => SetField(ref _readerFocusedPostTopPaddingPercent, value, nameof(ReaderFocusedPostTopPaddingPercent));
    }
    public string ReaderFocusedPostTopPaddingPercentLabel => Texts.T("settings.reader.focusedTopPadding");
    public string ReaderFocusedPostTopPaddingPercentHint => Texts.T("settings.reader.focusedTopPadding.hint") + " "
        + DefaultAndRange(ResetDefaults.Values.ReaderFocusedPostTopPaddingPercent, Config.ReaderFocusedPostTopPaddingPercentMinimum, Config.ReaderFocusedPostTopPaddingPercentMaximum);
    public string ReaderFocusedPostTopPaddingPercentHelp => FieldHelp(nameof(ReaderFocusedPostTopPaddingPercentInput), ReaderFocusedPostTopPaddingPercentHint);
    private decimal? _readerHoverEnlargeSize;
    public decimal? ReaderHoverEnlargeSize { get => _readerHoverEnlargeSize; set => SetField(ref _readerHoverEnlargeSize, value, nameof(ReaderHoverEnlargeSize)); }
    public string ReaderHoverEnlargeSizeLabel => Texts.T("settings.reader.hoverSize");
    public string ReaderHoverEnlargeSizeHint => Texts.T("settings.reader.hoverSize.hint") + " " + DefaultAndRange(ResetDefaults.Values.ReaderHoverEnlargeSize, Config.ReaderHoverEnlargeSizeMinimum, Config.ReaderHoverEnlargeSizeMaximum);
    public string ReaderHoverEnlargeSizeHelp => FieldHelp(nameof(ReaderHoverEnlargeSizeInput), ReaderHoverEnlargeSizeHint);
    private decimal? _readerHoverEnlargeDelayMs;
    public decimal? ReaderHoverEnlargeDelayMs { get => _readerHoverEnlargeDelayMs; set => SetField(ref _readerHoverEnlargeDelayMs, value, nameof(ReaderHoverEnlargeDelayMs)); }
    public string ReaderHoverEnlargeDelayMsLabel => Texts.T("settings.reader.hoverDelay");
    public string ReaderHoverEnlargeDelayMsHint => Texts.T("settings.reader.hoverDelay.hint") + " " + DefaultAndRange(ResetDefaults.Values.ReaderHoverEnlargeDelayMs, Config.ReaderHoverEnlargeDelayMsMinimum, Config.ReaderHoverEnlargeDelayMsMaximum);
    public string ReaderHoverEnlargeDelayMsHelp => FieldHelp(nameof(ReaderHoverEnlargeDelayMsInput), ReaderHoverEnlargeDelayMsHint);
    private bool _readerTextlessLargeImages;
    public bool ReaderTextlessLargeImages { get => _readerTextlessLargeImages; set => SetField(ref _readerTextlessLargeImages, value, nameof(ReaderTextlessLargeImages)); }
    public string ReaderTextlessLargeImagesLabel => Texts.T("settings.reader.textlessLarge");
    public string ReaderTextlessLargeImagesHint => Texts.T("settings.reader.textlessLarge.hint");
    private bool _readerFocusedMediaEnlarge;
    public bool ReaderFocusedMediaEnlarge { get => _readerFocusedMediaEnlarge; set => SetField(ref _readerFocusedMediaEnlarge, value, nameof(ReaderFocusedMediaEnlarge)); }
    public string ReaderFocusedMediaEnlargeLabel => Texts.T("settings.reader.focusedEnlarge");
    public string ReaderFocusedMediaEnlargeHint => Texts.T("settings.reader.focusedEnlarge.hint");
    private bool _readerHoverEnlarge = true;
    public bool ReaderHoverEnlarge { get => _readerHoverEnlarge; set => SetField(ref _readerHoverEnlarge, value, nameof(ReaderHoverEnlarge)); }
    public string ReaderHoverEnlargeLabel => Texts.T("settings.reader.hoverEnlarge");
    public string ReaderHoverEnlargeHint => Texts.T("settings.reader.hoverEnlarge.hint");
    // The media sidebar of the large reader (R8): switch (also in the reader's View menu), side, width (also dragged) and the reader width below which it hides.
    private bool _readerMediaSidebar;
    public bool ReaderMediaSidebar { get => _readerMediaSidebar; set => SetField(ref _readerMediaSidebar, value, nameof(ReaderMediaSidebar)); }
    public string ReaderMediaSidebarLabel => Texts.T("settings.reader.mediaSidebar");
    public string ReaderMediaSidebarHint => Texts.T("settings.reader.mediaSidebar.hint");
    private SettingsChoice? _selectedMediaControls;
    private bool _mediaSidebarAutoHide;
    private decimal? _mediaControlsHideMs;
    public SettingsChoice? SelectedMediaControls
    {
        get => _selectedMediaControls;
        set
        {
            SetField(ref _selectedMediaControls, value, nameof(SelectedMediaControls));
            Raise([nameof(MediaControlsOverlaySelected), nameof(MediaControlsDelayEnabled)]);
        }
    }
    public IReadOnlyList<SettingsChoice> MediaControlsChoices { get; private set; } = [];
    public string MediaControlsTopicLabel => Texts.T("settings.topic.mediaControls");
    public string MediaControlsLabel => Texts.T("settings.mediaControls");
    public string MediaControlsHint => Texts.T("settings.mediaControls.hint");
    public bool MediaControlsOverlaySelected => SelectedMediaControls?.Value == Config.MediaControlsOverlay;
    public bool MediaSidebarAutoHide
    {
        get => _mediaSidebarAutoHide;
        set
        {
            SetField(ref _mediaSidebarAutoHide, value, nameof(MediaSidebarAutoHide));
            Raise([nameof(MediaControlsDelayEnabled)]);
        }
    }
    public string MediaSidebarAutoHideLabel => Texts.T("command.media.sidebar.autohide");
    public string MediaSidebarAutoHideHint => Texts.T("settings.mediaControls.autoHide.hint");
    public bool MediaControlsDelayEnabled => MediaControlsOverlaySelected && MediaSidebarAutoHide;
    public decimal? MediaControlsHideMs { get => _mediaControlsHideMs; set => SetField(ref _mediaControlsHideMs, value, nameof(MediaControlsHideMs)); }
    public int MediaControlsHideMsMinimum => Config.MediaControlsHideMsMinimum;
    public int MediaControlsHideMsMaximum => Config.MediaControlsHideMsMaximum;
    public string MediaControlsHideMsLabel => Texts.T("settings.mediaControls.delay");
    public string MediaControlsHideMsHint => Texts.T("settings.mediaControls.delay.hint") + " "
        + DefaultAndRange(Config.MediaControlsHideMsDefault, MediaControlsHideMsMinimum, MediaControlsHideMsMaximum);
    public string MediaControlsHideMsHelp => FieldHelp(nameof(MediaControlsHideMsInput), MediaControlsHideMsHint);

    private void RefreshMediaControlsChoices(string mode)
    {
        MediaControlsChoices =
        [
            new(Config.MediaControlsOverlay, Texts.T("settings.mediaControls.overlay")),
            new(Config.MediaControlsFixed, Texts.T("settings.mediaControls.fixed"))
        ];
        Raise([nameof(MediaControlsChoices)]);
        SelectedMediaControls = MediaControlsChoices.FirstOrDefault(item => item.Value == mode) ?? MediaControlsChoices[0];
    }

    private SettingsChoice? _selectedReaderMediaSidebarScope;
    public SettingsChoice? SelectedReaderMediaSidebarScope
    {
        get => _selectedReaderMediaSidebarScope;
        set => SetField(ref _selectedReaderMediaSidebarScope, value, nameof(SelectedReaderMediaSidebarScope));
    }
    public IReadOnlyList<SettingsChoice> ReaderMediaSidebarScopeChoices { get; private set; } = Array.Empty<SettingsChoice>();
    public string ReaderMediaSidebarScopeLabel => Texts.T("settings.reader.mediaSidebarScope");
    public string ReaderMediaSidebarScopeHint => Texts.T("settings.reader.mediaSidebarScope.hint");
    private SettingsChoice? _selectedMediaSidebarInfo;
    public SettingsChoice? SelectedMediaSidebarInfo
    {
        get => _selectedMediaSidebarInfo;
        set
        {
            if (_refreshingLanguageLabels)
            {
                if (_selectedMediaSidebarInfo == value) return;
                _selectedMediaSidebarInfo = value;
                Raise(new[] { nameof(SelectedMediaSidebarInfo) });
            }
            else SetField(ref _selectedMediaSidebarInfo, value, nameof(SelectedMediaSidebarInfo));
        }
    }
    public IReadOnlyList<SettingsChoice> MediaSidebarInfoChoices { get; private set; } = Array.Empty<SettingsChoice>();
    public string MediaSidebarInfoLabel => Texts.T("settings.reader.mediaSidebarInfo");
    public string MediaSidebarInfoHint => Texts.T("settings.reader.mediaSidebarInfo.hint");
    private SettingsChoice? _selectedReaderMediaSidebarSide;
    public SettingsChoice? SelectedReaderMediaSidebarSide
    {
        get => _selectedReaderMediaSidebarSide;
        set => SetField(ref _selectedReaderMediaSidebarSide, value, nameof(SelectedReaderMediaSidebarSide));
    }
    public IReadOnlyList<SettingsChoice> ReaderMediaSidebarSideChoices { get; private set; } = Array.Empty<SettingsChoice>();
    public string ReaderMediaSidebarSideLabel => Texts.T("settings.reader.mediaSidebarSide");
    public string ReaderMediaSidebarSideHint => Texts.T("settings.reader.mediaSidebarSide.hint");
    private decimal? _mediaSidebarInfoMaximumShare;
    internal decimal? MediaSidebarInfoMaximumShare { get => _mediaSidebarInfoMaximumShare; set => SetField(ref _mediaSidebarInfoMaximumShare, value, nameof(MediaSidebarInfoMaximumShare)); }
    internal int MediaSidebarInfoMaximumShareMinimum => Config.MediaSidebarInfoMaximumShareMinimum;
    internal int MediaSidebarInfoMaximumShareMaximum => Config.MediaSidebarInfoMaximumShareMaximum;
    internal string MediaSidebarInfoMaximumShareLabel => Texts.T("settings.reader.mediaSidebarInfoMaximumShare");
    internal string MediaSidebarInfoMaximumShareHint => Texts.T("settings.booruList.default", Config.MediaSidebarInfoMaximumShareDefault) + " "
        + Texts.T("settings.reader.range", MediaSidebarInfoMaximumShareMinimum, MediaSidebarInfoMaximumShareMaximum);
    internal string MediaSidebarInfoMaximumShareHelp => FieldHelp(nameof(MediaSidebarInfoMaximumShareInput), MediaSidebarInfoMaximumShareHint);

    private decimal? _readerMediaSidebarWidth;
    public decimal? ReaderMediaSidebarWidth { get => _readerMediaSidebarWidth; set => SetField(ref _readerMediaSidebarWidth, value, nameof(ReaderMediaSidebarWidth)); }
    public string ReaderMediaSidebarWidthLabel => Texts.T("settings.reader.mediaSidebarWidth");
    public string ReaderMediaSidebarWidthHint => Texts.T("settings.reader.mediaSidebarWidth.hint") + " " + DefaultAndRange(ResetDefaults.Values.ReaderMediaSidebarWidth, Config.ReaderMediaSidebarWidthMinimum, Config.ReaderMediaSidebarWidthMaximum);
    public string ReaderMediaSidebarWidthHelp => FieldHelp(nameof(ReaderMediaSidebarWidthInput), ReaderMediaSidebarWidthHint);
    private decimal? _readerMediaSidebarMinimumWidth;
    public decimal? ReaderMediaSidebarMinimumWidth { get => _readerMediaSidebarMinimumWidth; set => SetField(ref _readerMediaSidebarMinimumWidth, value, nameof(ReaderMediaSidebarMinimumWidth)); }
    public string ReaderMediaSidebarMinimumWidthLabel => Texts.T("settings.reader.mediaSidebarMinimumWidth");
    public string ReaderMediaSidebarMinimumWidthHint => Texts.T("settings.reader.mediaSidebarMinimumWidth.hint") + " " + DefaultAndRange(ResetDefaults.Values.ReaderMediaSidebarMinimumWidth, Config.ReaderMediaSidebarMinimumWidthMinimum, Config.ReaderMediaSidebarMinimumWidthMaximum);
    public string ReaderMediaSidebarMinimumWidthHelp => FieldHelp(nameof(ReaderMediaSidebarMinimumWidthInput), ReaderMediaSidebarMinimumWidthHint);

    private decimal? _readerContentMinimumWidth;
    public decimal? ReaderContentMinimumWidth { get => _readerContentMinimumWidth; set => SetField(ref _readerContentMinimumWidth, value, nameof(ReaderContentMinimumWidth)); }
    public string ReaderContentMinimumWidthLabel => Texts.T("settings.reader.contentMinimumWidth");
    public string ReaderContentMinimumWidthHint => Texts.T("settings.reader.contentMinimumWidth.hint") + " " + DefaultAndRange(ResetDefaults.Values.ReaderContentMinimumWidth, ReaderContentMinimumWidthMinimum, ReaderContentMinimumWidthMaximum);
    public string ReaderContentMinimumWidthHelp => FieldHelp(nameof(ReaderContentMinimumWidthInput), ReaderContentMinimumWidthHint);
    // "Clicking a medium" (R10, merged with the old inline video switch): the sidebar, the post (videos play, images expand) or the gallery.
    private SettingsChoice? _selectedReaderMediaClick;
    public SettingsChoice? SelectedReaderMediaClick
    {
        get => _selectedReaderMediaClick;
        set => SetField(ref _selectedReaderMediaClick, value, nameof(SelectedReaderMediaClick));
    }
    public IReadOnlyList<SettingsChoice> ReaderMediaClickChoices { get; private set; } = Array.Empty<SettingsChoice>();
    public string ReaderMediaClickLabel => Texts.T("settings.reader.mediaClick");
    public string ReaderMediaClickHint => Texts.T("settings.reader.mediaClick.hint");
    // Muted autoplay (a second opt-in) and the two limits of the players in the reader.
    private bool _readerInlineVideoAutoplayMuted;
    public bool ReaderInlineVideoAutoplayMuted { get => _readerInlineVideoAutoplayMuted; set => SetField(ref _readerInlineVideoAutoplayMuted, value, nameof(ReaderInlineVideoAutoplayMuted)); }
    public string ReaderInlineVideoAutoplayMutedLabel => Texts.T("settings.reader.inlineVideoAutoplay");
    public string ReaderInlineVideoAutoplayMutedHint => Texts.T("settings.reader.inlineVideoAutoplay.hint");
    private bool _readerSidebarVideoAutoplay;
    public bool ReaderSidebarVideoAutoplay { get => _readerSidebarVideoAutoplay; set => SetField(ref _readerSidebarVideoAutoplay, value, nameof(ReaderSidebarVideoAutoplay)); }
    public string ReaderSidebarVideoAutoplayLabel => Texts.T("settings.reader.sidebarVideoAutoplay");
    public string ReaderSidebarVideoAutoplayHint => Texts.T("settings.reader.sidebarVideoAutoplay.hint");
    private bool _readerSidebarVideoLoop;
    public bool ReaderSidebarVideoLoop { get => _readerSidebarVideoLoop; set => SetField(ref _readerSidebarVideoLoop, value, nameof(ReaderSidebarVideoLoop)); }
    public string ReaderSidebarVideoLoopLabel => Texts.T("settings.reader.sidebarVideoLoop");
    public string ReaderSidebarVideoLoopHint => Texts.T("settings.reader.sidebarVideoLoop.hint");
    private bool _readerSidebarVideoStartMuted;
    public bool ReaderSidebarVideoStartMuted { get => _readerSidebarVideoStartMuted; set => SetField(ref _readerSidebarVideoStartMuted, value, nameof(ReaderSidebarVideoStartMuted)); }
    public string ReaderSidebarVideoStartMutedLabel => Texts.T("settings.reader.sidebarVideoMuted");
    public string ReaderSidebarVideoStartMutedHint => Texts.T("settings.reader.sidebarVideoMuted.hint");
    // The quote preview's medium: autoplay (videos and GIFs, repeating) and muted, both on by default.
    private bool _readerQuotePreviewAutoplay;
    public bool ReaderQuotePreviewAutoplay { get => _readerQuotePreviewAutoplay; set => SetField(ref _readerQuotePreviewAutoplay, value, nameof(ReaderQuotePreviewAutoplay)); }
    public string ReaderQuotePreviewAutoplayLabel => Texts.T("settings.reader.quotePreviewAutoplay");
    public string ReaderQuotePreviewAutoplayHint => Texts.T("settings.reader.quotePreviewAutoplay.hint");
    private bool _readerQuotePreviewMuted;
    public bool ReaderQuotePreviewMuted { get => _readerQuotePreviewMuted; set => SetField(ref _readerQuotePreviewMuted, value, nameof(ReaderQuotePreviewMuted)); }
    public string ReaderQuotePreviewMutedLabel => Texts.T("settings.reader.quotePreviewMuted");
    public string ReaderQuotePreviewMutedHint => Texts.T("settings.reader.quotePreviewMuted.hint");
    private bool _readerKeepImagesExpanded;
    public bool ReaderKeepImagesExpanded { get => _readerKeepImagesExpanded; set => SetField(ref _readerKeepImagesExpanded, value, nameof(ReaderKeepImagesExpanded)); }
    public string ReaderKeepImagesExpandedLabel => Texts.T("settings.reader.keepExpanded");
    public string ReaderKeepImagesExpandedHint => Texts.T("settings.reader.keepExpanded.hint");
    private decimal? _readerInlineVideoMaxPlayers;
    public decimal? ReaderInlineVideoMaxPlayers { get => _readerInlineVideoMaxPlayers; set => SetField(ref _readerInlineVideoMaxPlayers, value, nameof(ReaderInlineVideoMaxPlayers)); }
    public string ReaderInlineVideoMaxPlayersLabel => Texts.T("settings.reader.inlineVideoPlayers");
    public string ReaderInlineVideoMaxPlayersHint => Texts.T("settings.reader.inlineVideoPlayers.hint") + " " + DefaultAndRange(ResetDefaults.Values.ReaderInlineVideoMaxPlayers, Config.ReaderInlineVideoMaxPlayersMinimum, Config.ReaderInlineVideoMaxPlayersMaximum);
    public string ReaderInlineVideoMaxPlayersHelp => FieldHelp(nameof(ReaderInlineVideoMaxPlayersInput), ReaderInlineVideoMaxPlayersHint);
    private decimal? _readerInlineVideoMaxFileMiB;
    public decimal? ReaderInlineVideoMaxFileMiB { get => _readerInlineVideoMaxFileMiB; set => SetField(ref _readerInlineVideoMaxFileMiB, value, nameof(ReaderInlineVideoMaxFileMiB)); }
    public string ReaderInlineVideoMaxFileMiBLabel => Texts.T("settings.reader.inlineVideoMaxFile");
    public string ReaderInlineVideoMaxFileMiBHint => Texts.T("settings.reader.inlineVideoMaxFile.hint") + " " + DefaultAndRange(ResetDefaults.Values.ReaderInlineVideoMaxFileMiB, Config.ReaderInlineVideoMaxFileMiBMinimum, Config.ReaderInlineVideoMaxFileMiBMaximum, "MiB");
    public string ReaderInlineVideoMaxFileMiBHelp => FieldHelp(nameof(ReaderInlineVideoMaxFileMiBInput), ReaderInlineVideoMaxFileMiBHint);
    // Posts with several files (R11): the sidebar strip's size and the two-column grid of the inline layout.
    private decimal? _sidebarPreviewMaximumMegapixels;
    private int _sidebarPreviewPixelRemainder;
    public decimal? SidebarPreviewMaximumMegapixels
    {
        get => _sidebarPreviewMaximumMegapixels;
        set
        {
            if (_sidebarPreviewMaximumMegapixels != value) _sidebarPreviewPixelRemainder = 0;
            SetField(ref _sidebarPreviewMaximumMegapixels, value, nameof(SidebarPreviewMaximumMegapixels));
        }
    }
    public string SidebarPreviewMaximumPixelsLabel => FieldLabelWithUnit(Texts.T("settings.reader.sidebarPreviewPixels"), "MP");
    public string SidebarPreviewMaximumPixelsHint => Texts.T("settings.reader.sidebarPreviewPixels.hint") + " "
        + Texts.T("settings.reader.range", SidebarPreviewMaximumMegapixelsMinimum, SidebarPreviewMaximumMegapixelsMaximum) + " "
        + Texts.T("settings.booruList.default", FormattableString.CurrentCulture($"{Config.SidebarPreviewMaximumPixelsDefault / PixelsPerMegapixel} MP"));
    public string SidebarPreviewMaximumPixelsHelp => FieldHelp(nameof(SidebarPreviewMaximumPixelsInput), SidebarPreviewMaximumPixelsHint);
    private decimal? _readerMediaStripLimit;
    public decimal? ReaderMediaStripLimit { get => _readerMediaStripLimit; set => SetField(ref _readerMediaStripLimit, value, nameof(ReaderMediaStripLimit)); }
    public string ReaderMediaStripLimitLabel => Texts.T("settings.reader.mediaStripLimit");
    public string ReaderMediaStripLimitHint => Texts.T("settings.reader.mediaStripLimit.hint") + " " + DefaultAndRange(ResetDefaults.Values.ReaderMediaStripLimit, Config.ReaderMediaStripLimitMinimum, Config.ReaderMediaStripLimitMaximum);
    public string ReaderMediaStripLimitHelp => FieldHelp(nameof(ReaderMediaStripLimitInput), ReaderMediaStripLimitHint);
    private bool _readerMediaGrid;
    public bool ReaderMediaGrid { get => _readerMediaGrid; set => SetField(ref _readerMediaGrid, value, nameof(ReaderMediaGrid)); }
    public string ReaderMediaGridLabel => Texts.T("settings.reader.mediaGrid");
    public string ReaderMediaGridHint => Texts.T("settings.reader.mediaGrid.hint");
    private decimal? _readerMediaGridTextLimit;
    public decimal? ReaderMediaGridTextLimit { get => _readerMediaGridTextLimit; set => SetField(ref _readerMediaGridTextLimit, value, nameof(ReaderMediaGridTextLimit)); }
    public string ReaderMediaGridTextLimitLabel => Texts.T("settings.reader.mediaGridText");
    public string ReaderMediaGridTextLimitHint => Texts.T("settings.reader.mediaGridText.hint") + " " + DefaultAndRange(ResetDefaults.Values.ReaderMediaGridTextLimit, Config.ReaderMediaGridTextLimitMinimum, Config.ReaderMediaGridTextLimitMaximum);
    public string ReaderMediaGridTextLimitHelp => FieldHelp(nameof(ReaderMediaGridTextLimitInput), ReaderMediaGridTextLimitHint);
    // Stable previews: how far ahead previews are decoded, and how many preview sizes the session remembers.
    private decimal? _readerPreviewPrefetchPosts;
    public decimal? ReaderPreviewPrefetchPosts { get => _readerPreviewPrefetchPosts; set => SetField(ref _readerPreviewPrefetchPosts, value, nameof(ReaderPreviewPrefetchPosts)); }
    public string ReaderPreviewPrefetchPostsLabel => Texts.T("settings.reader.previewPrefetch");
    public string ReaderPreviewPrefetchPostsHint => Texts.T("settings.reader.previewPrefetch.hint") + " " + DefaultAndRange(ResetDefaults.Values.ReaderPreviewPrefetchPosts, Config.ReaderPreviewPrefetchPostsMinimum, Config.ReaderPreviewPrefetchPostsMaximum);
    public string ReaderPreviewPrefetchPostsHelp => FieldHelp(nameof(ReaderPreviewPrefetchPostsInput), ReaderPreviewPrefetchPostsHint);
    private decimal? _readerPreviewSizeMemory;
    public decimal? ReaderPreviewSizeMemory { get => _readerPreviewSizeMemory; set => SetField(ref _readerPreviewSizeMemory, value, nameof(ReaderPreviewSizeMemory)); }
    public string ReaderPreviewSizeMemoryLabel => Texts.T("settings.reader.previewSizeMemory");
    public string ReaderPreviewSizeMemoryHint => Texts.T("settings.reader.previewSizeMemory.hint") + " " + DefaultAndRange(ResetDefaults.Values.ReaderPreviewSizeMemory, Config.ReaderPreviewSizeMemoryMinimum, Config.ReaderPreviewSizeMemoryMaximum);
    public string ReaderPreviewSizeMemoryHelp => FieldHelp(nameof(ReaderPreviewSizeMemoryInput), ReaderPreviewSizeMemoryHint);

    private void RefreshMediaClickChoices(string click)
    {
        ReaderMediaClickChoices = new SettingsChoice[]
        {
            new(ReaderMediaClickRules.SidebarKey, Texts.T("settings.reader.mediaClick.sidebar")),
            new(ReaderMediaClickRules.PostKey, Texts.T("settings.reader.mediaClick.post")),
            new(ReaderMediaClickRules.GalleryKey, Texts.T("settings.reader.mediaClick.gallery"))
        };
        Raise(new[] { nameof(ReaderMediaClickChoices) });
        SelectedReaderMediaClick = ReaderMediaClickChoices.FirstOrDefault(item => item.Value == click) ?? ReaderMediaClickChoices[0];
    }

    private void RefreshMediaSidebarScopeChoices(string scope)
    {
        ReaderMediaSidebarScopeChoices = new SettingsChoice[]
        {
            new(Config.ReaderMediaSidebarScopeLargeReader, Texts.T("settings.reader.mediaSidebarScope.large")),
            new(Config.ReaderMediaSidebarScopeAlways, Texts.T("settings.reader.mediaSidebarScope.always"))
        };
        Raise(new[] { nameof(ReaderMediaSidebarScopeChoices) });
        SelectedReaderMediaSidebarScope = ReaderMediaSidebarScopeChoices.FirstOrDefault(item => item.Value == scope) ?? ReaderMediaSidebarScopeChoices[0];
    }
    private void RefreshMediaSidebarInfoChoices(string scope)
    {
        MediaSidebarInfoChoices = new SettingsChoice[]
        {
            new("Off", Texts.T("settings.reader.mediaSidebarInfo.off")),
            new("Always", Texts.T("workview.column.on"))
        };
        Raise(new[] { nameof(MediaSidebarInfoChoices) });
        SelectedMediaSidebarInfo = MediaSidebarInfoChoices[scope == "Off" ? 0 : 1];
    }

    private void RefreshMediaSidebarSideChoices(string side)
    {
        ReaderMediaSidebarSideChoices = new SettingsChoice[]
        {
            new(Config.ReaderMediaSidebarSideLeft, Texts.T("settings.reader.mediaSidebarSide.left")),
            new(Config.ReaderMediaSidebarSideRight, Texts.T("settings.reader.mediaSidebarSide.right"))
        };
        Raise(new[] { nameof(ReaderMediaSidebarSideChoices) });
        SelectedReaderMediaSidebarSide = ReaderMediaSidebarSideChoices.FirstOrDefault(item => item.Value == side) ?? ReaderMediaSidebarSideChoices[0];
    }

    private SettingsChoice? _selectedReaderDateStyle;
    public SettingsChoice? SelectedReaderDateStyle
    {
        get => _selectedReaderDateStyle;
        set
        {
            SetField(ref _selectedReaderDateStyle, value, nameof(SelectedReaderDateStyle));
        }
    }
    public IReadOnlyList<SettingsChoice> ReaderDateStyleChoices { get; private set; } = Array.Empty<SettingsChoice>();
    public string ReaderDateStyleLabel => Texts.T("settings.reader.dateStyle");
    public string ReaderDateStyleHint => Texts.T("settings.reader.dateStyle.hint");
    private SettingsChoice? _selectedReaderSpoilers;
    public SettingsChoice? SelectedReaderSpoilers
    {
        get => _selectedReaderSpoilers;
        set
        {
            SetField(ref _selectedReaderSpoilers, value, nameof(SelectedReaderSpoilers));
        }
    }
    public IReadOnlyList<SettingsChoice> ReaderSpoilersChoices { get; private set; } = Array.Empty<SettingsChoice>();
    public string ReaderSpoilersLabel => Texts.T("settings.reader.spoilers");
    public string ReaderSpoilersHint => Texts.T("settings.reader.spoilers.hint");
    private SettingsChoice? _selectedGalleryFitUpscale;
    public SettingsChoice? SelectedGalleryFitUpscale
    {
        get => _selectedGalleryFitUpscale;
        set
        {
            SetField(ref _selectedGalleryFitUpscale, value, nameof(SelectedGalleryFitUpscale));
            if (!_refreshingLanguageLabels) Raise(new[] { nameof(IsGalleryFitLimited) });
        }
    }
    public IReadOnlyList<SettingsChoice> GalleryFitUpscaleChoices { get; private set; } = Array.Empty<SettingsChoice>();
    public string GalleryFitUpscaleLabel => Texts.T("settings.gallery.fitUpscale");
    public string GalleryFitUpscaleHint => Texts.T("settings.gallery.fitUpscale.hint");
    public bool IsGalleryFitLimited => SelectedGalleryFitUpscale?.Value == "Limited";

    private void RefreshReaderChoices(string date, string spoilers, string upscale, string colorScheme)
    {
        RefreshReaderColorSchemes(colorScheme);
        ReaderDateStyleChoices = new SettingsChoice[] { new("System", Texts.T("settings.reader.dateStyle.system")), new("Long", Texts.T("settings.reader.dateStyle.long")), new("SinceOp", Texts.T("settings.reader.dateStyle.sinceOp")), new("RelativeToNow", Texts.T("settings.reader.dateStyle.relative")) };
        Raise(new[] { nameof(ReaderDateStyleChoices) });
        SelectedReaderDateStyle = ReaderDateStyleChoices.FirstOrDefault(item => item.Value == date) ?? ReaderDateStyleChoices[0];
        ReaderSpoilersChoices = new SettingsChoice[] { new("Hide", Texts.T("settings.reader.spoilers.hide")), new("Hover", Texts.T("settings.reader.spoilers.hover")), new("Always", Texts.T("settings.reader.spoilers.always")) };
        Raise(new[] { nameof(ReaderSpoilersChoices) });
        SelectedReaderSpoilers = ReaderSpoilersChoices.FirstOrDefault(item => item.Value == spoilers) ?? ReaderSpoilersChoices[0];
        GalleryFitUpscaleChoices = new SettingsChoice[] { new("Unlimited", Texts.T("settings.gallery.fitUpscale.unlimited")), new("Limited", Texts.T("settings.gallery.fitUpscale.limited")) };
        Raise(new[] { nameof(GalleryFitUpscaleChoices) });
        SelectedGalleryFitUpscale = GalleryFitUpscaleChoices.FirstOrDefault(item => item.Value == upscale) ?? GalleryFitUpscaleChoices[0];
        Raise(new[] { nameof(IsGalleryFitLimited) });
    }

    private void RefreshReaderChoiceLabels()
    {
        // Snapshot all semantic values before ItemsSource replacement emits transient null selections.
        string date = SelectedReaderDateStyle?.Value ?? _config.ReaderDateStyle;
        string spoilers = SelectedReaderSpoilers?.Value ?? _config.ReaderSpoilers;
        string upscale = SelectedGalleryFitUpscale?.Value ?? (_config.GalleryFitUpscaleLimited ? "Limited" : "Unlimited");
        RefreshReaderChoices(date, spoilers, upscale, SelectedReaderColorScheme?.Value ?? _config.ReaderColorScheme);
        RefreshMediaSidebarSideChoices(SelectedReaderMediaSidebarSide?.Value ?? _config.ReaderMediaSidebarSide);
        RefreshReaderHoverVideoMode(SelectedReaderHoverVideoIntervalMode?.Value ?? _config.ReaderHoverVideoIntervalMode);
        RefreshMediaSidebarScopeChoices(SelectedReaderMediaSidebarScope?.Value ?? _config.ReaderMediaSidebarScope);
        RefreshMediaControlsChoices(SelectedMediaControls?.Value ?? _config.MediaControls);
        RefreshMediaSidebarInfoChoices(SelectedMediaSidebarInfo?.Value ?? (_config.SidebarFactsVisible ? "Always" : "Off"));
        RefreshMediaClickChoices(SelectedReaderMediaClick?.Value ?? ReaderMediaClickRules.ToKey(_config.EffectiveReaderMediaClick));
    }

    private void LoadReaderDraft(Config config)
    {
        ReaderThumbnailWidth = config.ReaderThumbnailWidth;
        ReaderOpeningMediaWidth = config.ReaderOpeningMediaWidth;
        ResetNumber(ReaderThumbnailWidthInput, ReaderThumbnailWidth.Value);
        ResetNumber(ReaderOpeningMediaWidthInput, ReaderOpeningMediaWidth.Value);
        ArchiveThreadPreviewSize = config.ArchiveThreadPreviewSize;
        ResetNumber(ArchiveThreadPreviewSizeInput, ArchiveThreadPreviewSize.Value);
        ReaderFoldLines = config.ReaderFoldLines;
        ResetNumber(ReaderFoldLinesInput, ReaderFoldLines.Value);
        ReaderPreviewLines = config.ReaderPreviewLines;
        ResetNumber(ReaderPreviewLinesInput, ReaderPreviewLines.Value);
        ReaderPreviewDelayMs = config.ReaderPreviewDelayMs;
        ResetNumber(ReaderPreviewDelayMsInput, ReaderPreviewDelayMs.Value);
        ReaderReplyStep = config.ReaderReplyStep;
        ResetNumber(ReaderReplyStepInput, ReaderReplyStep.Value);
        ReaderReplyLines = config.ReaderReplyLines;
        ResetNumber(ReaderReplyLinesInput, ReaderReplyLines.Value);
        ReaderExpandReplies = config.ReaderReplyExpansion;
        ReaderThreadingDepth = config.ReaderThreadingDepth;
        ResetNumber(ReaderThreadingDepthInput, ReaderThreadingDepth.Value);
        GalleryFitMaxUpscalePercent = config.GalleryFitMaxUpscalePercent;
        ResetNumber(GalleryFitMaxUpscalePercentInput, GalleryFitMaxUpscalePercent.Value);
        GalleryMaxZoomPercent = config.GalleryMaxZoomPercent;
        ResetNumber(GalleryMaxZoomPercentInput, GalleryMaxZoomPercent.Value);
        PostFilterRuleLimit = config.PostFilterRuleLimit;
        ResetNumber(PostFilterRuleLimitInput, PostFilterRuleLimit.Value);
        HiddenPostLimit = config.HiddenPostLimit;
        ResetNumber(HiddenPostLimitInput, HiddenPostLimit.Value);
        ReadingHistoryLimit = config.ReadingHistoryLimit;
        ResetNumber(ReadingHistoryLimitInput, ReadingHistoryLimit.Value);
        ReadingHistoryMenuEntries = config.ReadingHistoryMenuEntries;
        ResetNumber(ReadingHistoryMenuEntriesInput, ReadingHistoryMenuEntries.Value);
        ReaderTextlessMediaWidth = config.ReaderTextlessMediaWidth;
        ResetNumber(ReaderTextlessMediaWidthInput, ReaderTextlessMediaWidth.Value);
        ReaderFocusedMediaScalePercent = config.ReaderFocusedMediaScalePercent;
        ResetNumber(ReaderFocusedMediaScalePercentInput, ReaderFocusedMediaScalePercent.Value);
        ReaderFocusedPostTopPaddingPercent = config.ReaderFocusedPostTopPaddingPercent;
        ResetNumber(ReaderFocusedPostTopPaddingPercentInput, ReaderFocusedPostTopPaddingPercent.Value);
        ReaderHoverEnlargeSize = config.ReaderHoverEnlargeSize;
        ResetNumber(ReaderHoverEnlargeSizeInput, ReaderHoverEnlargeSize.Value);
        ReaderHoverEnlargeDelayMs = config.ReaderHoverEnlargeDelayMs;
        ResetNumber(ReaderHoverEnlargeDelayMsInput, ReaderHoverEnlargeDelayMs.Value);
        ReaderTextlessLargeImages = config.ReaderTextlessLargeImages;
        ReaderFocusedMediaEnlarge = config.ReaderFocusedMediaEnlarge;
        ReaderHoverEnlarge = config.ReaderHoverEnlarge;
        LoadLocalMediaPreviewPrivacyDraft(config);
        ReaderHoverVideoAutoplay = config.ReaderHoverVideoAutoplay;
        RefreshReaderHoverVideoMode(config.ReaderHoverVideoIntervalMode);
        ReaderHoverVideoDelayMs = config.ReaderHoverVideoDelayMs;
        ResetNumber(ReaderHoverVideoDelayMsInput, config.ReaderHoverVideoDelayMs);
        ReaderHoverVideoMaxFileMiB = config.ReaderHoverVideoMaxFileMiB;
        ResetNumber(ReaderHoverVideoMaxFileMiBInput, config.ReaderHoverVideoMaxFileMiB);
        ReaderHoverVideoMaxMegapixels = config.ReaderHoverVideoMaxMegapixels;
        ResetNumber(ReaderHoverVideoMaxMegapixelsInput, config.ReaderHoverVideoMaxMegapixels);
        ReaderHoverVideoInterval = config.ReaderHoverVideoInterval;
        ResetNumber(ReaderHoverVideoIntervalInput, config.ReaderHoverVideoInterval);
        ReaderMediaSidebar = config.ReaderMediaSidebar;
        RefreshMediaControlsChoices(config.MediaControls);
        MediaSidebarAutoHide = config.MediaSidebarAutoHide;
        MediaControlsHideMs = config.MediaControlsHideMs;
        ResetNumber(MediaControlsHideMsInput, config.MediaControlsHideMs);
        MediaSidebarInfoMaximumShare = config.MediaSidebarInfoMaximumShare;
        ResetNumber(MediaSidebarInfoMaximumShareInput, config.MediaSidebarInfoMaximumShare);
        ReaderMediaSidebarWidth = config.ReaderMediaSidebarWidth;
        ResetNumber(ReaderMediaSidebarWidthInput, ReaderMediaSidebarWidth.Value);
        ReaderMediaSidebarMinimumWidth = config.ReaderMediaSidebarMinimumWidth;
        ResetNumber(ReaderMediaSidebarMinimumWidthInput, ReaderMediaSidebarMinimumWidth.Value);
        ReaderContentMinimumWidth = config.ReaderContentMinimumWidth;
        ResetNumber(ReaderContentMinimumWidthInput, ReaderContentMinimumWidth.Value);
        RefreshMediaClickChoices(ReaderMediaClickRules.ToKey(config.EffectiveReaderMediaClick));
        ReaderInlineVideoAutoplayMuted = config.ReaderInlineVideoAutoplayMuted;
        ReaderKeepImagesExpanded = config.ReaderKeepImagesExpanded;
        ReaderSidebarVideoAutoplay = config.ReaderSidebarVideoAutoplay;
        ReaderSidebarVideoLoop = config.ReaderSidebarVideoLoop;
        ReaderSidebarVideoStartMuted = config.ReaderSidebarVideoStartMuted;
        ReaderQuotePreviewAutoplay = config.ReaderQuotePreviewAutoplay;
        ReaderQuotePreviewMuted = config.ReaderQuotePreviewMuted;
        ReaderInlineVideoMaxPlayers = config.ReaderInlineVideoMaxPlayers;
        ResetNumber(ReaderInlineVideoMaxPlayersInput, ReaderInlineVideoMaxPlayers.Value);
        ReaderInlineVideoMaxFileMiB = config.ReaderInlineVideoMaxFileMiB;
        ResetNumber(ReaderInlineVideoMaxFileMiBInput, ReaderInlineVideoMaxFileMiB.Value);
        SidebarPreviewMaximumMegapixels = config.SidebarPreviewMaximumPixels / PixelsPerMegapixel;
        ResetNumber(SidebarPreviewMaximumPixelsInput, SidebarPreviewMaximumMegapixels.Value);
        // The whole-MP draft rounds down. An unchanged draft retains the exact profile limit.
        _sidebarPreviewPixelRemainder = config.SidebarPreviewMaximumPixels % PixelsPerMegapixel;
        ReaderMediaStripLimit = config.ReaderMediaStripLimit;
        ResetNumber(ReaderMediaStripLimitInput, ReaderMediaStripLimit.Value);
        ReaderMediaGrid = config.ReaderMediaGrid;
        ReaderMediaGridTextLimit = config.ReaderMediaGridTextLimit;
        ResetNumber(ReaderMediaGridTextLimitInput, ReaderMediaGridTextLimit.Value);
        ReaderPreviewPrefetchPosts = config.ReaderPreviewPrefetchPosts;
        ResetNumber(ReaderPreviewPrefetchPostsInput, ReaderPreviewPrefetchPosts.Value);
        ReaderPreviewSizeMemory = config.ReaderPreviewSizeMemory;
        ResetNumber(ReaderPreviewSizeMemoryInput, ReaderPreviewSizeMemory.Value);
        RefreshReaderChoices(config.ReaderDateStyle, config.ReaderSpoilers, config.GalleryFitUpscaleLimited ? "Limited" : "Unlimited", config.ReaderColorScheme);
        RefreshMediaSidebarSideChoices(config.ReaderMediaSidebarSide);
        RefreshMediaSidebarScopeChoices(config.ReaderMediaSidebarScope);
        RefreshMediaSidebarInfoChoices(config.SidebarFactsVisible ? "Always" : "Off");
    }

    private void ApplyReaderDraft(Config candidate)
    {
        candidate.ReaderThumbnailWidth = GetInteger(ReaderThumbnailWidth, ReaderThumbnailWidthLabel, Config.ReaderThumbnailWidthMinimum, Config.ReaderThumbnailWidthMaximum);
        candidate.ReaderOpeningMediaWidth = GetInteger(ReaderOpeningMediaWidth, ReaderOpeningMediaWidthLabel, Config.ReaderOpeningMediaWidthMinimum, Config.ReaderOpeningMediaWidthMaximum);
        candidate.ArchiveThreadPreviewSize = GetInteger(ArchiveThreadPreviewSize, ArchiveThreadPreviewSizeLabel, Config.ArchiveThreadPreviewSizeMinimum, Config.ArchiveThreadPreviewSizeMaximum);
        candidate.ReaderFoldLines = GetInteger(ReaderFoldLines, ReaderFoldLinesLabel, Config.ReaderFoldLinesMinimum, Config.ReaderFoldLinesMaximum);
        candidate.ReaderPreviewLines = GetInteger(ReaderPreviewLines, ReaderPreviewLinesLabel, Config.ReaderPreviewLinesMinimum, Config.ReaderPreviewLinesMaximum);
        candidate.ReaderPreviewDelayMs = GetInteger(ReaderPreviewDelayMs, ReaderPreviewDelayMsLabel, Config.ReaderPreviewDelayMsMinimum, Config.ReaderPreviewDelayMsMaximum);
        candidate.ReaderReplyStep = GetInteger(ReaderReplyStep, ReaderReplyStepLabel, Config.ReaderReplyStepMinimum, Config.ReaderReplyStepMaximum);
        candidate.ReaderReplyLines = GetInteger(ReaderReplyLines, ReaderReplyLinesLabel, Config.ReaderReplyLinesMinimum, Config.ReaderReplyLinesMaximum);
        candidate.ReaderReplyExpansion = ReaderExpandReplies;
        candidate.ReaderThreadingDepth = GetInteger(ReaderThreadingDepth, ReaderThreadingDepthLabel, Config.ReaderThreadingDepthMinimum, Config.ReaderThreadingDepthMaximum);
        candidate.GalleryFitMaxUpscalePercent = CaptureGalleryFitCap();
        candidate.GalleryMaxZoomPercent = GetInteger(GalleryMaxZoomPercent, GalleryMaxZoomPercentLabel, Config.GalleryMaxZoomPercentMinimum, Config.GalleryMaxZoomPercentMaximum);
        candidate.PostFilterRuleLimit = GetInteger(PostFilterRuleLimit, PostFilterRuleLimitLabel, Config.PostFilterRuleLimitMinimum, Config.PostFilterRuleLimitMaximum);
        candidate.HiddenPostLimit = GetInteger(HiddenPostLimit, HiddenPostLimitLabel, Config.HiddenPostLimitMinimum, Config.HiddenPostLimitMaximum);
        candidate.ReadingHistoryLimit = GetInteger(ReadingHistoryLimit, ReadingHistoryLimitLabel, Config.ReadingHistoryLimitMinimum, Config.ReadingHistoryLimitMaximum);
        candidate.ReadingHistoryMenuEntries = GetInteger(ReadingHistoryMenuEntries, ReadingHistoryMenuEntriesLabel, Config.ReadingHistoryMenuEntriesMinimum, Config.ReadingHistoryMenuEntriesMaximum);
        candidate.ReaderTextlessMediaWidth = GetInteger(ReaderTextlessMediaWidth, ReaderTextlessMediaWidthLabel, Config.ReaderTextlessMediaWidthMinimum, Config.ReaderTextlessMediaWidthMaximum);
        candidate.ReaderFocusedMediaScalePercent = GetInteger(ReaderFocusedMediaScalePercent, ReaderFocusedMediaScalePercentLabel, Config.ReaderFocusedMediaScalePercentMinimum, Config.ReaderFocusedMediaScalePercentMaximum);
        candidate.ReaderFocusedPostTopPaddingPercent = GetInteger(ReaderFocusedPostTopPaddingPercent, ReaderFocusedPostTopPaddingPercentLabel,
            Config.ReaderFocusedPostTopPaddingPercentMinimum, Config.ReaderFocusedPostTopPaddingPercentMaximum);
        candidate.ReaderHoverEnlargeSize = GetInteger(ReaderHoverEnlargeSize, ReaderHoverEnlargeSizeLabel, Config.ReaderHoverEnlargeSizeMinimum, Config.ReaderHoverEnlargeSizeMaximum);
        candidate.ReaderHoverEnlargeDelayMs = GetInteger(ReaderHoverEnlargeDelayMs, ReaderHoverEnlargeDelayMsLabel, Config.ReaderHoverEnlargeDelayMsMinimum, Config.ReaderHoverEnlargeDelayMsMaximum);
        candidate.ReaderTextlessLargeImages = ReaderTextlessLargeImages;
        candidate.ReaderFocusedMediaEnlarge = ReaderFocusedMediaEnlarge;
        candidate.ReaderHoverEnlarge = ReaderHoverEnlarge;
        ApplyLocalMediaPreviewPrivacyDraft(candidate);
        candidate.ReaderHoverVideoAutoplay = ReaderHoverVideoAutoplay;
        candidate.ReaderHoverVideoIntervalMode = SelectedReaderHoverVideoIntervalMode?.Value ?? _config.ReaderHoverVideoIntervalMode;
        candidate.ReaderHoverVideoDelayMs = GetInteger(ReaderHoverVideoDelayMs, ReaderHoverVideoDelayMsLabel,
            ReaderHoverVideoDelayMsMinimum, ReaderHoverVideoDelayMsMaximum);
        candidate.ReaderHoverVideoMaxFileMiB = GetInteger(ReaderHoverVideoMaxFileMiB, ReaderHoverVideoMaxFileMiBLabel,
            ReaderHoverVideoMaxFileMiBMinimum, ReaderHoverVideoMaxFileMiBMaximum);
        candidate.ReaderHoverVideoMaxMegapixels = GetInteger(ReaderHoverVideoMaxMegapixels, ReaderHoverVideoMaxMegapixelsLabel,
            ReaderHoverVideoMaxMegapixelsMinimum, ReaderHoverVideoMaxMegapixelsMaximum);
        candidate.ReaderHoverVideoInterval = GetInteger(ReaderHoverVideoInterval, ReaderHoverVideoIntervalLabel,
            ReaderHoverVideoIntervalMinimum, ReaderHoverVideoIntervalMaximum);
        candidate.ReaderMediaSidebar = ReaderMediaSidebar;
        candidate.MediaControls = SelectedMediaControls?.Value ?? _config.MediaControls;
        candidate.MediaSidebarAutoHide = MediaSidebarAutoHide;
        candidate.MediaControlsHideMs = GetInteger(MediaControlsHideMs, MediaControlsHideMsLabel, MediaControlsHideMsMinimum, MediaControlsHideMsMaximum);
        candidate.ReaderMediaSidebarScope = SelectedReaderMediaSidebarScope?.Value ?? _config.ReaderMediaSidebarScope;
        if (SelectedMediaSidebarInfo is { } facts)
        {
            candidate.MediaSidebarInfo = facts.Value;
            candidate.MediaSidebarFacts = facts.Value != "Off";
        }
        candidate.ReaderMediaSidebarSide = SelectedReaderMediaSidebarSide?.Value ?? _config.ReaderMediaSidebarSide;
        candidate.MediaSidebarInfoMaximumShare = GetInteger(MediaSidebarInfoMaximumShare, MediaSidebarInfoMaximumShareLabel,
            MediaSidebarInfoMaximumShareMinimum, MediaSidebarInfoMaximumShareMaximum);
        candidate.ReaderMediaSidebarWidth = GetInteger(ReaderMediaSidebarWidth, ReaderMediaSidebarWidthLabel, Config.ReaderMediaSidebarWidthMinimum, Config.ReaderMediaSidebarWidthMaximum);
        candidate.ReaderMediaSidebarMinimumWidth = GetInteger(ReaderMediaSidebarMinimumWidth, ReaderMediaSidebarMinimumWidthLabel, Config.ReaderMediaSidebarMinimumWidthMinimum, Config.ReaderMediaSidebarMinimumWidthMaximum);
        candidate.ReaderContentMinimumWidth = GetInteger(ReaderContentMinimumWidth, ReaderContentMinimumWidthLabel, ReaderContentMinimumWidthMinimum, ReaderContentMinimumWidthMaximum);
        candidate.ChooseReaderMediaClick(ReaderMediaClickRules.FromKey(SelectedReaderMediaClick?.Value ?? ReaderMediaClickRules.ToKey(_config.EffectiveReaderMediaClick)));
        candidate.ReaderInlineVideoAutoplayMuted = ReaderInlineVideoAutoplayMuted;
        candidate.ReaderKeepImagesExpanded = ReaderKeepImagesExpanded;
        candidate.ReaderSidebarVideoAutoplay = ReaderSidebarVideoAutoplay;
        candidate.ReaderSidebarVideoLoop = ReaderSidebarVideoLoop;
        candidate.ReaderSidebarVideoStartMuted = ReaderSidebarVideoStartMuted;
        candidate.ReaderQuotePreviewAutoplay = ReaderQuotePreviewAutoplay;
        candidate.ReaderQuotePreviewMuted = ReaderQuotePreviewMuted;
        candidate.ReaderInlineVideoMaxPlayers = GetInteger(ReaderInlineVideoMaxPlayers, ReaderInlineVideoMaxPlayersLabel, Config.ReaderInlineVideoMaxPlayersMinimum, Config.ReaderInlineVideoMaxPlayersMaximum);
        candidate.ReaderInlineVideoMaxFileMiB = GetInteger(ReaderInlineVideoMaxFileMiB, ReaderInlineVideoMaxFileMiBLabel, Config.ReaderInlineVideoMaxFileMiBMinimum, Config.ReaderInlineVideoMaxFileMiBMaximum);
        candidate.SidebarPreviewMaximumPixels = GetInteger(SidebarPreviewMaximumMegapixels, SidebarPreviewMaximumPixelsLabel,
            SidebarPreviewMaximumMegapixelsMinimum, SidebarPreviewMaximumMegapixelsMaximum) * PixelsPerMegapixel
            + _sidebarPreviewPixelRemainder;
        candidate.ReaderMediaStripLimit = GetInteger(ReaderMediaStripLimit, ReaderMediaStripLimitLabel, Config.ReaderMediaStripLimitMinimum, Config.ReaderMediaStripLimitMaximum);
        candidate.ReaderMediaGrid = ReaderMediaGrid;
        candidate.ReaderMediaGridTextLimit = GetInteger(ReaderMediaGridTextLimit, ReaderMediaGridTextLimitLabel, Config.ReaderMediaGridTextLimitMinimum, Config.ReaderMediaGridTextLimitMaximum);
        candidate.ReaderPreviewPrefetchPosts = GetInteger(ReaderPreviewPrefetchPosts, ReaderPreviewPrefetchPostsLabel, Config.ReaderPreviewPrefetchPostsMinimum, Config.ReaderPreviewPrefetchPostsMaximum);
        candidate.ReaderPreviewSizeMemory = GetInteger(ReaderPreviewSizeMemory, ReaderPreviewSizeMemoryLabel, Config.ReaderPreviewSizeMemoryMinimum, Config.ReaderPreviewSizeMemoryMaximum);
        candidate.ReaderColorScheme = SelectedReaderColorScheme?.Value ?? _config.ReaderColorScheme;
        candidate.SettingsBaselineReaderColorScheme = _initialReaderColorScheme;
        candidate.ReaderDateStyle = SelectedReaderDateStyle?.Value ?? _config.ReaderDateStyle;
        candidate.ReaderSpoilers = SelectedReaderSpoilers?.Value ?? _config.ReaderSpoilers;
        candidate.GalleryFitUpscaleLimited = IsGalleryFitLimited;
    }

    internal void RefreshConfirmedGalleryFitEnlargement()
    {
        if (_isClosed) return;
        SelectedGalleryFitUpscale = Choice(GalleryFitUpscaleChoices, _config.GalleryFitUpscaleLimited ? "Limited" : "Unlimited");
        GalleryFitMaxUpscalePercent = _config.GalleryFitMaxUpscalePercent;
        ResetNumber(GalleryFitMaxUpscalePercentInput, _config.GalleryFitMaxUpscalePercent);
    }

    private int CaptureGalleryFitCap()
    {
        // Hidden malformed text must not block an unrelated save, but Value may
        // still contain a previous accepted edit. Preserve the saved cap in that
        // case, not that stale Value. A genuinely valid hidden draft still wins.
        if (!IsGalleryFitLimited && NumericDraftError(GalleryFitMaxUpscalePercentInput.Text,
            GalleryFitMaxUpscalePercentInput.ParsingNumberStyle, GalleryFitMaxUpscalePercentInput.NumberFormat,
            DataValidationErrors.GetHasErrors(GalleryFitMaxUpscalePercentInput), GalleryFitMaxUpscalePercent,
            Config.GalleryFitMaxUpscalePercentMinimum, Config.GalleryFitMaxUpscalePercentMaximum, true) != null)
            return _config.GalleryFitMaxUpscalePercent;
        return GetInteger(GalleryFitMaxUpscalePercent, GalleryFitMaxUpscalePercentLabel,
            Config.GalleryFitMaxUpscalePercentMinimum, Config.GalleryFitMaxUpscalePercentMaximum);
    }

    private IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> ReaderNumericFields()
    {
        yield return (ReaderFontDipInput, ReaderFontDip, ReaderFontDipLabel, "DIP", ReaderFontDipMin, ReaderFontDipMax, true);
        yield return (ReaderLineHeightPercentInput, ReaderLineHeightPercent, ReaderLineHeightPercentLabel, "%", ReaderLineHeightPercentMin, ReaderLineHeightPercentMax, true);
        yield return (ReaderThumbnailWidthInput, ReaderThumbnailWidth, ReaderThumbnailWidthLabel, string.Empty, Config.ReaderThumbnailWidthMinimum, Config.ReaderThumbnailWidthMaximum, true);
        yield return (ReaderOpeningMediaWidthInput, ReaderOpeningMediaWidth, ReaderOpeningMediaWidthLabel, string.Empty, Config.ReaderOpeningMediaWidthMinimum, Config.ReaderOpeningMediaWidthMaximum, true);
        yield return (ArchiveThreadPreviewSizeInput, ArchiveThreadPreviewSize, ArchiveThreadPreviewSizeLabel, string.Empty, Config.ArchiveThreadPreviewSizeMinimum, Config.ArchiveThreadPreviewSizeMaximum, true);
        yield return (ReaderFoldLinesInput, ReaderFoldLines, ReaderFoldLinesLabel, string.Empty, Config.ReaderFoldLinesMinimum, Config.ReaderFoldLinesMaximum, true);
        yield return (ReaderPreviewLinesInput, ReaderPreviewLines, ReaderPreviewLinesLabel, string.Empty, Config.ReaderPreviewLinesMinimum, Config.ReaderPreviewLinesMaximum, true);
        yield return (ReaderPreviewDelayMsInput, ReaderPreviewDelayMs, ReaderPreviewDelayMsLabel, string.Empty, Config.ReaderPreviewDelayMsMinimum, Config.ReaderPreviewDelayMsMaximum, true);
        yield return (ReaderReplyStepInput, ReaderReplyStep, ReaderReplyStepLabel, string.Empty, Config.ReaderReplyStepMinimum, Config.ReaderReplyStepMaximum, true);
        yield return (ReaderReplyLinesInput, ReaderReplyLines, ReaderReplyLinesLabel, string.Empty, Config.ReaderReplyLinesMinimum, Config.ReaderReplyLinesMaximum, true);
        yield return (ReaderThreadingDepthInput, ReaderThreadingDepth, ReaderThreadingDepthLabel, string.Empty, Config.ReaderThreadingDepthMinimum, Config.ReaderThreadingDepthMaximum, true);
        yield return (GalleryFitMaxUpscalePercentInput, GalleryFitMaxUpscalePercent, GalleryFitMaxUpscalePercentLabel, string.Empty, Config.GalleryFitMaxUpscalePercentMinimum, Config.GalleryFitMaxUpscalePercentMaximum, true);
        yield return (GalleryMaxZoomPercentInput, GalleryMaxZoomPercent, GalleryMaxZoomPercentLabel, string.Empty, Config.GalleryMaxZoomPercentMinimum, Config.GalleryMaxZoomPercentMaximum, true);
        yield return (PostFilterRuleLimitInput, PostFilterRuleLimit, PostFilterRuleLimitLabel, string.Empty, Config.PostFilterRuleLimitMinimum, Config.PostFilterRuleLimitMaximum, true);
        yield return (HiddenPostLimitInput, HiddenPostLimit, HiddenPostLimitLabel, string.Empty, Config.HiddenPostLimitMinimum, Config.HiddenPostLimitMaximum, true);
        yield return (ReadingHistoryLimitInput, ReadingHistoryLimit, ReadingHistoryLimitLabel, string.Empty, Config.ReadingHistoryLimitMinimum, Config.ReadingHistoryLimitMaximum, true);
        yield return (ReadingHistoryMenuEntriesInput, ReadingHistoryMenuEntries, ReadingHistoryMenuEntriesLabel, string.Empty, Config.ReadingHistoryMenuEntriesMinimum, Config.ReadingHistoryMenuEntriesMaximum, true);
        yield return (ReaderTextlessMediaWidthInput, ReaderTextlessMediaWidth, ReaderTextlessMediaWidthLabel, string.Empty, Config.ReaderTextlessMediaWidthMinimum, Config.ReaderTextlessMediaWidthMaximum, true);
        yield return (ReaderFocusedMediaScalePercentInput, ReaderFocusedMediaScalePercent, ReaderFocusedMediaScalePercentLabel, string.Empty, Config.ReaderFocusedMediaScalePercentMinimum, Config.ReaderFocusedMediaScalePercentMaximum, true);
        yield return (ReaderFocusedPostTopPaddingPercentInput, ReaderFocusedPostTopPaddingPercent, ReaderFocusedPostTopPaddingPercentLabel, string.Empty,
            Config.ReaderFocusedPostTopPaddingPercentMinimum, Config.ReaderFocusedPostTopPaddingPercentMaximum, true);
        yield return (ReaderHoverEnlargeSizeInput, ReaderHoverEnlargeSize, ReaderHoverEnlargeSizeLabel, string.Empty, Config.ReaderHoverEnlargeSizeMinimum, Config.ReaderHoverEnlargeSizeMaximum, true);
        yield return (ReaderHoverEnlargeDelayMsInput, ReaderHoverEnlargeDelayMs, ReaderHoverEnlargeDelayMsLabel, string.Empty, Config.ReaderHoverEnlargeDelayMsMinimum, Config.ReaderHoverEnlargeDelayMsMaximum, true);
        yield return (ReaderHoverVideoDelayMsInput, ReaderHoverVideoDelayMs, ReaderHoverVideoDelayMsLabel, string.Empty,
            ReaderHoverVideoDelayMsMinimum, ReaderHoverVideoDelayMsMaximum, true);
        yield return (ReaderHoverVideoMaxFileMiBInput, ReaderHoverVideoMaxFileMiB, ReaderHoverVideoMaxFileMiBLabel, string.Empty,
            ReaderHoverVideoMaxFileMiBMinimum, ReaderHoverVideoMaxFileMiBMaximum, true);
        yield return (ReaderHoverVideoMaxMegapixelsInput, ReaderHoverVideoMaxMegapixels, ReaderHoverVideoMaxMegapixelsLabel, string.Empty,
            ReaderHoverVideoMaxMegapixelsMinimum, ReaderHoverVideoMaxMegapixelsMaximum, true);
        yield return (ReaderHoverVideoIntervalInput, ReaderHoverVideoInterval, ReaderHoverVideoIntervalLabel, string.Empty,
            ReaderHoverVideoIntervalMinimum, ReaderHoverVideoIntervalMaximum, true);
        yield return (MediaSidebarInfoMaximumShareInput, MediaSidebarInfoMaximumShare, MediaSidebarInfoMaximumShareLabel, "%",
            MediaSidebarInfoMaximumShareMinimum, MediaSidebarInfoMaximumShareMaximum, true);
        yield return (MediaControlsHideMsInput, MediaControlsHideMs, MediaControlsHideMsLabel, Texts.T("stats.settings.unitMs"),
            MediaControlsHideMsMinimum, MediaControlsHideMsMaximum, true);
        yield return (ReaderMediaSidebarWidthInput, ReaderMediaSidebarWidth, ReaderMediaSidebarWidthLabel, string.Empty, Config.ReaderMediaSidebarWidthMinimum, Config.ReaderMediaSidebarWidthMaximum, true);
        yield return (ReaderMediaSidebarMinimumWidthInput, ReaderMediaSidebarMinimumWidth, ReaderMediaSidebarMinimumWidthLabel, string.Empty, Config.ReaderMediaSidebarMinimumWidthMinimum, Config.ReaderMediaSidebarMinimumWidthMaximum, true);
        yield return (ReaderContentMinimumWidthInput, ReaderContentMinimumWidth, ReaderContentMinimumWidthLabel, string.Empty, ReaderContentMinimumWidthMinimum, ReaderContentMinimumWidthMaximum, true);
        yield return (ReaderInlineVideoMaxPlayersInput, ReaderInlineVideoMaxPlayers, ReaderInlineVideoMaxPlayersLabel, string.Empty, Config.ReaderInlineVideoMaxPlayersMinimum, Config.ReaderInlineVideoMaxPlayersMaximum, true);
        yield return (ReaderInlineVideoMaxFileMiBInput, ReaderInlineVideoMaxFileMiB, ReaderInlineVideoMaxFileMiBLabel, string.Empty, Config.ReaderInlineVideoMaxFileMiBMinimum, Config.ReaderInlineVideoMaxFileMiBMaximum, true);
        yield return (SidebarPreviewMaximumPixelsInput, SidebarPreviewMaximumMegapixels, SidebarPreviewMaximumPixelsLabel, "MP",
            SidebarPreviewMaximumMegapixelsMinimum, SidebarPreviewMaximumMegapixelsMaximum, true);
        yield return (ReaderMediaStripLimitInput, ReaderMediaStripLimit, ReaderMediaStripLimitLabel, string.Empty, Config.ReaderMediaStripLimitMinimum, Config.ReaderMediaStripLimitMaximum, true);
        yield return (ReaderMediaGridTextLimitInput, ReaderMediaGridTextLimit, ReaderMediaGridTextLimitLabel, string.Empty, Config.ReaderMediaGridTextLimitMinimum, Config.ReaderMediaGridTextLimitMaximum, true);
        yield return (ReaderPreviewPrefetchPostsInput, ReaderPreviewPrefetchPosts, ReaderPreviewPrefetchPostsLabel, string.Empty, Config.ReaderPreviewPrefetchPostsMinimum, Config.ReaderPreviewPrefetchPostsMaximum, true);
        yield return (ReaderPreviewSizeMemoryInput, ReaderPreviewSizeMemory, ReaderPreviewSizeMemoryLabel, string.Empty, Config.ReaderPreviewSizeMemoryMinimum, Config.ReaderPreviewSizeMemoryMaximum, true);
    }

    /// <summary>
    /// A quick settings popover saved the settings <paramref name="ids"/> (<see cref="SettingsFieldId"/>): their editors show the
    /// confirmed value again, so the page neither shows the old one nor saves it back over the change later. Only the named
    /// editors are touched; an unrelated unsaved draft stays. An id this page does not know reloads the whole reader draft.
    /// </summary>
    internal void RefreshConfirmedSettings(IReadOnlyCollection<string> ids)
    {
        if (_isClosed) return;
        bool reloadReader = false;
        foreach (string id in ids)
        {
            switch (id)
            {
                case SettingsFieldId.SubmitUrlsOnPaste:
                    SubmitUrlsOnPaste = _config.SubmitUrlsOnPaste;
                    break;
                case SettingsFieldId.MonitorClipboardUrls:
                    MonitorClipboardUrls = _config.MonitorClipboardUrls;
                    break;
                case SettingsFieldId.PhotoHashEnabled:
                    foreach (var row in _catalogToggleRows.Where(row => row.Input.Name == SettingsFieldId.InputName(id)))
                        row.Input.IsChecked = row.Read(_config);
                    break;
                case SettingsFieldId.ReadingFontSize:
                    _initialReadingFontSize = _config.ReadingFontSize;
                    if (_importedReadingFontSize != null) _importedReadingFontSize = _config.ReadingFontSize;
                    SyncConfirmedPersonalReaderFontDip(_config.PersonalAppearance.ReaderFontDip);
                    _readingFontSizeEdited = false;
                    SetReadingFontSizeChoiceWithoutDraftEdit(
                        _config.EffectiveReadingFontSizeChoice is { } effectiveReadingFontSize
                            ? (Choice(ReadingFontSizeChoices, effectiveReadingFontSize) ?? SelectedReadingFontSize)
                            : null);
                    RaisePersonalAppearanceResetAvailability();
                    SetField(ref _selectedReadingFontSize, Choice(ReadingFontSizeChoices, _config.ReadingFontSize) ?? SelectedReadingFontSize, nameof(SelectedReadingFontSize));
                    bool sizeUnedited = ReaderFontDip == _loadedReaderFontDip;
                    _loadedReaderFontDip = (int)_config.EffectiveReaderFontDip;
                    if (sizeUnedited) SetReaderFontDip(_loadedReaderFontDip);
                    break;
                case SettingsFieldId.ReaderPostWidth:
                    SelectedReaderPostWidth = ReaderPostWidthChoices.FirstOrDefault(item => item.Value == _config.ReaderPostWidth) ?? SelectedReaderPostWidth;
                    break;
                case SettingsFieldId.ReaderColorScheme:
                    _initialReaderColorScheme = _config.ReaderColorScheme;
                    SelectedReaderColorScheme = Choice(ReaderColorSchemeChoices, _config.ReaderColorScheme);
                    RaisePersonalAppearanceResetAvailability();
                    break;
                case SettingsFieldId.ReaderThumbnailWidth:
                    ReaderThumbnailWidth = _config.ReaderThumbnailWidth;
                    ResetNumber(ReaderThumbnailWidthInput, _config.ReaderThumbnailWidth);
                    break;
                case SettingsFieldId.ReaderOpeningMediaWidth:
                    ReaderOpeningMediaWidth = _config.ReaderOpeningMediaWidth;
                    ResetNumber(ReaderOpeningMediaWidthInput, _config.ReaderOpeningMediaWidth);
                    break;
                case SettingsFieldId.ReaderDateStyle:
                    SelectedReaderDateStyle = ReaderDateStyleChoices.FirstOrDefault(item => item.Value == _config.ReaderDateStyle) ?? SelectedReaderDateStyle;
                    break;
                case SettingsFieldId.ReaderSpoilers:
                    SelectedReaderSpoilers = ReaderSpoilersChoices.FirstOrDefault(item => item.Value == _config.ReaderSpoilers) ?? SelectedReaderSpoilers;
                    break;
                // The extended reader popover shares these editors too. Confirm only the named
                // field; reloading the reader draft would discard unrelated unfinished edits.
                case SettingsFieldId.ReadingHistoryLimit:
                    ReadingHistoryLimit = _config.ReadingHistoryLimit;
                    ResetNumber(ReadingHistoryLimitInput, _config.ReadingHistoryLimit);
                    break;
                case SettingsFieldId.ReaderExpandReplies:
                    ReaderExpandReplies = _config.ReaderReplyExpansion;
                    break;
                case SettingsFieldId.ReaderTextlessLargeImages:
                    ReaderTextlessLargeImages = _config.ReaderTextlessLargeImages;
                    break;
                case SettingsFieldId.ReaderTextlessMediaWidth:
                    ReaderTextlessMediaWidth = _config.ReaderTextlessMediaWidth;
                    ResetNumber(ReaderTextlessMediaWidthInput, _config.ReaderTextlessMediaWidth);
                    break;
                case SettingsFieldId.ReaderFocusedMediaEnlarge:
                    ReaderFocusedMediaEnlarge = _config.ReaderFocusedMediaEnlarge;
                    break;
                case SettingsFieldId.ReaderFocusedMediaScalePercent:
                    ReaderFocusedMediaScalePercent = _config.ReaderFocusedMediaScalePercent;
                    ResetNumber(ReaderFocusedMediaScalePercentInput, _config.ReaderFocusedMediaScalePercent);
                    break;
                case SettingsFieldId.ReaderHoverEnlarge:
                    ReaderHoverEnlarge = _config.ReaderHoverEnlarge;
                    break;
                case SettingsFieldId.ReaderHoverEnlargeSize:
                    ReaderHoverEnlargeSize = _config.ReaderHoverEnlargeSize;
                    ResetNumber(ReaderHoverEnlargeSizeInput, _config.ReaderHoverEnlargeSize);
                    break;
                case SettingsFieldId.ReaderHoverEnlargeDelayMs:
                    ReaderHoverEnlargeDelayMs = _config.ReaderHoverEnlargeDelayMs;
                    ResetNumber(ReaderHoverEnlargeDelayMsInput, _config.ReaderHoverEnlargeDelayMs);
                    break;
                case SettingsFieldId.ReaderMediaSidebar:
                    ReaderMediaSidebar = _config.ReaderMediaSidebar;
                    break;
                case SettingsFieldId.ReaderMediaSidebarScope:
                    RefreshMediaSidebarScopeChoices(_config.ReaderMediaSidebarScope);
                    break;
                case SettingsFieldId.MediaControls:
                    RefreshMediaControlsChoices(_config.MediaControls);
                    break;
                case SettingsFieldId.MediaSidebarAutoHide:
                    MediaSidebarAutoHide = _config.MediaSidebarAutoHide;
                    break;
                case SettingsFieldId.MediaControlsHideMs:
                    MediaControlsHideMs = _config.MediaControlsHideMs;
                    ResetNumber(MediaControlsHideMsInput, _config.MediaControlsHideMs);
                    break;
                case SettingsFieldId.MediaSidebarInfo:
                    RefreshMediaSidebarInfoChoices(_config.SidebarFactsVisible ? "Always" : "Off");
                    break;
                case SettingsFieldId.ReaderMediaSidebarSide:
                    RefreshMediaSidebarSideChoices(_config.ReaderMediaSidebarSide);
                    break;
                case SettingsFieldId.ReaderMediaSidebarWidth:
                    ReaderMediaSidebarWidth = _config.ReaderMediaSidebarWidth;
                    ResetNumber(ReaderMediaSidebarWidthInput, _config.ReaderMediaSidebarWidth);
                    break;
                case SettingsFieldId.ReaderMediaSidebarMinimumWidth:
                    ReaderMediaSidebarMinimumWidth = _config.ReaderMediaSidebarMinimumWidth;
                    ResetNumber(ReaderMediaSidebarMinimumWidthInput, _config.ReaderMediaSidebarMinimumWidth);
                    break;
                case SettingsFieldId.ReaderContentMinimumWidth:
                    ReaderContentMinimumWidth = _config.ReaderContentMinimumWidth;
                    ResetNumber(ReaderContentMinimumWidthInput, _config.ReaderContentMinimumWidth);
                    break;
                case SettingsFieldId.ReaderMediaClick:
                    RefreshMediaClickChoices(ReaderMediaClickRules.ToKey(_config.EffectiveReaderMediaClick));
                    break;
                case SettingsFieldId.ReaderInlineVideoAutoplayMuted:
                    ReaderInlineVideoAutoplayMuted = _config.ReaderInlineVideoAutoplayMuted;
                    break;
                case SettingsFieldId.ReaderKeepImagesExpanded:
                    ReaderKeepImagesExpanded = _config.ReaderKeepImagesExpanded;
                    break;
                case SettingsFieldId.ReaderSidebarVideoAutoplay:
                    ReaderSidebarVideoAutoplay = _config.ReaderSidebarVideoAutoplay;
                    break;
                case SettingsFieldId.ReaderSidebarVideoLoop:
                    ReaderSidebarVideoLoop = _config.ReaderSidebarVideoLoop;
                    break;
                case SettingsFieldId.ReaderSidebarVideoStartMuted:
                    ReaderSidebarVideoStartMuted = _config.ReaderSidebarVideoStartMuted;
                    break;
                case SettingsFieldId.VideoStartMuted:
                    VideoStartMuted = _config.VideoStartMuted;
                    break;
                // The gallery's own settings, offered by the popover too: confirm the draft and its baseline (a later save changes only what
                // the page itself edited, so it never writes the old value back over the popover's change).
                case SettingsFieldId.VideoVolume:
                    _initialVideoVolume = _config.VideoVolume;
                    VideoVolume = _config.VideoVolume;
                    ResetNumber(VideoVolumeInput, _config.VideoVolume);
                    break;
                case SettingsFieldId.GalleryVideoRepeat:
                    _initialGalleryPlayback = _initialGalleryPlayback with { VideoRepeat = _config.GalleryVideoRepeat };
                    GalleryVideoRepeat = _config.GalleryVideoRepeat;
                    break;
                case SettingsFieldId.GalleryKeepVideoSpeed:
                    _initialGalleryPlayback = _initialGalleryPlayback with { KeepVideoSpeed = _config.GalleryKeepVideoSpeed };
                    GalleryKeepVideoSpeed = _config.GalleryKeepVideoSpeed;
                    break;
                case SettingsFieldId.GalleryFrameDirectory:
                    RefreshGroupBaseline(GalleryFrameDirectoryInput, _config.GalleryFrameDirectory);
                    GalleryFrameDirectory = _config.GalleryFrameDirectory;
                    ClearGalleryFrameDirectoryError();
                    break;
                case SettingsFieldId.ReaderInlineVideoMaxPlayers:
                    ReaderInlineVideoMaxPlayers = _config.ReaderInlineVideoMaxPlayers;
                    ResetNumber(ReaderInlineVideoMaxPlayersInput, _config.ReaderInlineVideoMaxPlayers);
                    break;
                case SettingsFieldId.ReaderInlineVideoMaxFileMiB:
                    ReaderInlineVideoMaxFileMiB = _config.ReaderInlineVideoMaxFileMiB;
                    ResetNumber(ReaderInlineVideoMaxFileMiBInput, _config.ReaderInlineVideoMaxFileMiB);
                    break;
                case SettingsFieldId.ReaderMediaStripLimit:
                    ReaderMediaStripLimit = _config.ReaderMediaStripLimit;
                    ResetNumber(ReaderMediaStripLimitInput, _config.ReaderMediaStripLimit);
                    break;
                case SettingsFieldId.ReaderMediaGrid:
                    ReaderMediaGrid = _config.ReaderMediaGrid;
                    break;
                case SettingsFieldId.ReaderMediaGridTextLimit:
                    ReaderMediaGridTextLimit = _config.ReaderMediaGridTextLimit;
                    ResetNumber(ReaderMediaGridTextLimitInput, _config.ReaderMediaGridTextLimit);
                    break;
                default:
                    reloadReader = true;
                    break;
            }
        }
        if (reloadReader) LoadReaderDraft(_config);
    }

    private void RaiseReaderTextsChanged() => Raise(new[]
    {
        nameof(ReaderDisplayTitle), nameof(ReaderLongPostsTitle),
        nameof(ReaderFontDipLabel), nameof(ReaderFontDipHint), nameof(ReaderFontDipHelp),
        nameof(ReaderLineHeightPercentLabel), nameof(ReaderLineHeightPercentHint), nameof(ReaderLineHeightPercentHelp),
        nameof(ReaderThumbnailWidthLabel), nameof(ReaderThumbnailWidthHint), nameof(ReaderThumbnailWidthHelp),
        nameof(ReaderOpeningMediaWidthLabel), nameof(ReaderOpeningMediaWidthHint), nameof(ReaderOpeningMediaWidthHelp),
        nameof(ArchiveThreadPreviewSizeLabel), nameof(ArchiveThreadPreviewSizeHint), nameof(ArchiveThreadPreviewSizeHelp),
        nameof(ReaderFoldLinesLabel), nameof(ReaderFoldLinesHint), nameof(ReaderFoldLinesHelp),
        nameof(ReaderPreviewLinesLabel), nameof(ReaderPreviewLinesHint), nameof(ReaderPreviewLinesHelp),
        nameof(ReaderPreviewDelayMsLabel), nameof(ReaderPreviewDelayMsHint), nameof(ReaderPreviewDelayMsHelp),
        nameof(ReaderReplyStepLabel), nameof(ReaderReplyStepHint), nameof(ReaderReplyStepHelp),
        nameof(ReaderReplyLinesLabel), nameof(ReaderReplyLinesHint), nameof(ReaderReplyLinesHelp),
        nameof(ReaderExpandRepliesLabel), nameof(ReaderExpandRepliesHint), nameof(ReaderExpandReplyChoices), nameof(ReaderExpandRepliesIndex),
        nameof(ReaderThreadingDepthLabel), nameof(ReaderThreadingDepthHint), nameof(ReaderThreadingDepthHelp),
        nameof(GalleryFitMaxUpscalePercentLabel), nameof(GalleryFitMaxUpscalePercentHint), nameof(GalleryFitMaxUpscalePercentHelp),
        nameof(GalleryMaxZoomPercentLabel), nameof(GalleryMaxZoomPercentHint), nameof(GalleryMaxZoomPercentHelp),
        nameof(PostFilterRuleLimitLabel), nameof(PostFilterRuleLimitHint), nameof(PostFilterRuleLimitHelp),
        nameof(HiddenPostLimitLabel), nameof(HiddenPostLimitHint), nameof(HiddenPostLimitHelp),
        nameof(ReadingHistoryLimitLabel), nameof(ReadingHistoryLimitHint), nameof(ReadingHistoryLimitHelp),
        nameof(ReadingHistoryMenuEntriesLabel), nameof(ReadingHistoryMenuEntriesHint), nameof(ReadingHistoryMenuEntriesHelp),
        nameof(ReaderTextlessMediaWidthLabel), nameof(ReaderTextlessMediaWidthHint), nameof(ReaderTextlessMediaWidthHelp),
        nameof(ReaderFocusedMediaScalePercentLabel), nameof(ReaderFocusedMediaScalePercentHint), nameof(ReaderFocusedMediaScalePercentHelp),
        nameof(ReaderFocusedPostTopPaddingPercentLabel), nameof(ReaderFocusedPostTopPaddingPercentHint), nameof(ReaderFocusedPostTopPaddingPercentHelp),
        nameof(ReaderHoverEnlargeSizeLabel), nameof(ReaderHoverEnlargeSizeHint), nameof(ReaderHoverEnlargeSizeHelp),
        nameof(ReaderHoverEnlargeDelayMsLabel), nameof(ReaderHoverEnlargeDelayMsHint), nameof(ReaderHoverEnlargeDelayMsHelp),
        nameof(ReaderTextlessLargeImagesLabel), nameof(ReaderTextlessLargeImagesHint),
        nameof(ReaderFocusedMediaEnlargeLabel), nameof(ReaderFocusedMediaEnlargeHint),
        nameof(ReaderHoverEnlargeLabel), nameof(ReaderHoverEnlargeHint),
        nameof(LocalMediaPreviewPrivacyEnabledLabel),
        nameof(LocalMediaPreviewPrivacyDownloadsLabel),
        nameof(LocalMediaPreviewPrivacyArchiveLabel),
        nameof(LocalMediaPreviewPrivacyMediaLabel),
        nameof(LocalMediaPreviewPrivacyTaggingLabel),
        nameof(LocalMediaPreviewPrivacyFilmstripLabel),
        nameof(LocalMediaPreviewPrivacyHint), nameof(LocalMediaPreviewPrivacyAreasLabel),
        nameof(ReaderHoverVideoAutoplayLabel), nameof(ReaderHoverVideoAutoplayHint),
        nameof(ReaderHoverVideoIntervalModeLabel), nameof(ReaderHoverVideoIntervalModeHint),
        nameof(ReaderHoverVideoDelayMsLabel), nameof(ReaderHoverVideoDelayMsHint), nameof(ReaderHoverVideoDelayMsHelp),
        nameof(ReaderHoverVideoMaxFileMiBLabel), nameof(ReaderHoverVideoMaxFileMiBHint), nameof(ReaderHoverVideoMaxFileMiBHelp),
        nameof(ReaderHoverVideoMaxMegapixelsLabel), nameof(ReaderHoverVideoMaxMegapixelsHint), nameof(ReaderHoverVideoMaxMegapixelsHelp),
        nameof(ReaderHoverVideoIntervalLabel), nameof(ReaderHoverVideoIntervalHint), nameof(ReaderHoverVideoIntervalHelp),
        nameof(ReaderMediaSidebarLabel), nameof(ReaderMediaSidebarHint),
        nameof(ReaderMediaSidebarScopeLabel), nameof(ReaderMediaSidebarScopeHint),
        nameof(MediaSidebarInfoLabel), nameof(MediaSidebarInfoHint),
        nameof(MediaControlsTopicLabel), nameof(MediaControlsLabel), nameof(MediaControlsHint),
        nameof(MediaSidebarAutoHideLabel), nameof(MediaSidebarAutoHideHint),
        nameof(MediaControlsHideMsLabel), nameof(MediaControlsHideMsHint), nameof(MediaControlsHideMsHelp),
        nameof(ReaderMediaSidebarSideLabel), nameof(ReaderMediaSidebarSideHint),
        nameof(MediaSidebarInfoMaximumShareLabel), nameof(MediaSidebarInfoMaximumShareHint), nameof(MediaSidebarInfoMaximumShareHelp),
        nameof(ReaderMediaSidebarWidthLabel), nameof(ReaderMediaSidebarWidthHint), nameof(ReaderMediaSidebarWidthHelp),
        nameof(ReaderMediaSidebarMinimumWidthLabel), nameof(ReaderMediaSidebarMinimumWidthHint), nameof(ReaderMediaSidebarMinimumWidthHelp),
        nameof(ReaderContentMinimumWidthLabel), nameof(ReaderContentMinimumWidthHint), nameof(ReaderContentMinimumWidthHelp),
        nameof(ReaderMediaClickLabel), nameof(ReaderMediaClickHint),
        nameof(ReaderInlineVideoAutoplayMutedLabel), nameof(ReaderInlineVideoAutoplayMutedHint),
        nameof(ReaderKeepImagesExpandedLabel), nameof(ReaderKeepImagesExpandedHint),
        nameof(ReaderSidebarVideoAutoplayLabel), nameof(ReaderSidebarVideoAutoplayHint),
        nameof(ReaderSidebarVideoLoopLabel), nameof(ReaderSidebarVideoLoopHint),
        nameof(ReaderSidebarVideoStartMutedLabel), nameof(ReaderSidebarVideoStartMutedHint),
        nameof(ReaderQuotePreviewAutoplayLabel), nameof(ReaderQuotePreviewAutoplayHint),
        nameof(ReaderQuotePreviewMutedLabel), nameof(ReaderQuotePreviewMutedHint),
        nameof(ReaderInlineVideoMaxPlayersLabel), nameof(ReaderInlineVideoMaxPlayersHint), nameof(ReaderInlineVideoMaxPlayersHelp),
        nameof(ReaderInlineVideoMaxFileMiBLabel), nameof(ReaderInlineVideoMaxFileMiBHint), nameof(ReaderInlineVideoMaxFileMiBHelp),
        nameof(SidebarPreviewMaximumPixelsLabel), nameof(SidebarPreviewMaximumPixelsHint), nameof(SidebarPreviewMaximumPixelsHelp),
        nameof(ReaderMediaStripLimitLabel), nameof(ReaderMediaStripLimitHint), nameof(ReaderMediaStripLimitHelp),
        nameof(ReaderMediaGridLabel), nameof(ReaderMediaGridHint),
        nameof(ReaderMediaGridTextLimitLabel), nameof(ReaderMediaGridTextLimitHint), nameof(ReaderMediaGridTextLimitHelp),
        nameof(ReaderPreviewPrefetchPostsLabel), nameof(ReaderPreviewPrefetchPostsHint), nameof(ReaderPreviewPrefetchPostsHelp),
        nameof(ReaderPreviewSizeMemoryLabel), nameof(ReaderPreviewSizeMemoryHint), nameof(ReaderPreviewSizeMemoryHelp),
        nameof(ReaderDateStyleLabel), nameof(ReaderDateStyleHint),
        nameof(ReaderSpoilersLabel), nameof(ReaderSpoilersHint),
        nameof(GalleryFitUpscaleLabel), nameof(GalleryFitUpscaleHint),
    });
    private void NotifyReaderHelpChanged() => Raise(new[]
    {
        nameof(ReaderFontDipHelp), nameof(ReaderLineHeightPercentHelp),
        nameof(ReaderThumbnailWidthHelp), nameof(ReaderOpeningMediaWidthHelp),
        nameof(ArchiveThreadPreviewSizeHelp),
        nameof(ReaderFoldLinesHelp),
        nameof(ReaderPreviewLinesHelp),
        nameof(ReaderPreviewDelayMsHelp),
        nameof(ReaderReplyStepHelp),
        nameof(ReaderReplyLinesHelp),
        nameof(ReaderThreadingDepthHelp),
        nameof(GalleryFitMaxUpscalePercentHelp),
        nameof(GalleryMaxZoomPercentHelp),
        nameof(PostFilterRuleLimitHelp),
        nameof(HiddenPostLimitHelp),
        nameof(ReadingHistoryLimitHelp),
        nameof(ReadingHistoryMenuEntriesHelp),
        nameof(ReaderTextlessMediaWidthHelp),
        nameof(ReaderFocusedMediaScalePercentHelp),
        nameof(ReaderFocusedPostTopPaddingPercentHelp),
        nameof(ReaderHoverEnlargeSizeHelp),
        nameof(ReaderHoverEnlargeDelayMsHelp),
        nameof(ReaderHoverVideoDelayMsHelp),
        nameof(ReaderHoverVideoMaxFileMiBHelp),
        nameof(ReaderHoverVideoMaxMegapixelsHelp),
        nameof(ReaderHoverVideoIntervalHelp),
        nameof(MediaSidebarInfoMaximumShareHelp),
        nameof(MediaControlsHideMsHelp),
        nameof(ReaderMediaSidebarWidthHelp),
        nameof(ReaderMediaSidebarMinimumWidthHelp),
        nameof(ReaderContentMinimumWidthHelp),
        nameof(ReaderInlineVideoMaxPlayersHelp),
        nameof(ReaderInlineVideoMaxFileMiBHelp),
        nameof(SidebarPreviewMaximumPixelsHelp),
        nameof(ReaderMediaStripLimitHelp),
        nameof(ReaderMediaGridTextLimitHelp),
        nameof(ReaderPreviewPrefetchPostsHelp),
        nameof(ReaderPreviewSizeMemoryHelp),
    });
}
