using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan;

// The four limits of the tagging queue (entries, file size, kept finished entries, confirmation threshold) in the Storage and limits
// group. Same pattern as the reader limits: the ranges come from Config, a lowered limit never drops existing entries.
public partial class SettingsEditor
{
    public int TagQueueLimitMinimum => Config.TagQueueLimitMinimum;
    public int TagQueueLimitMaximum => Config.TagQueueLimitMaximum;
    public int TagQueueFileLimitMiBMinimum => Config.TagQueueFileLimitMiBMinimum;
    public int TagQueueFileLimitMiBMaximum => Config.TagQueueFileLimitMiBMaximum;
    public int TagQueueHistoryMinimum => Config.TagQueueHistoryMinimum;
    public int TagQueueHistoryMaximum => Config.TagQueueHistoryMaximum;
    public int TagQueueGroupLimitMinimum => Config.TagQueueGroupLimitMinimum;
    public int TagQueueGroupLimitMaximum => Config.TagQueueGroupLimitMaximum;
    public int TagQueueGroupNameLimitMinimum => Config.TagQueueGroupNameLimitMinimum;
    public int TagQueueGroupNameLimitMaximum => Config.TagQueueGroupNameLimitMaximum;
    public int TagQueueConfirmAboveMinimum => Config.TagQueueConfirmAboveMinimum;
    public int TagQueueConfirmAboveMaximum => Config.TagQueueConfirmAboveMaximum;
    public int MediaTagListTopMinimum => Config.MediaTagListTopMinimum;
    public int MediaTagListTopMaximum => Config.MediaTagListTopMaximum;
    public int BooruResultTagsShownMinimum => Config.BooruResultTagsShownMinimum;
    public int BooruResultTagsShownMaximum => Config.BooruResultTagsShownMaximum;
    public int BooruSearchTabsMinimum => Config.BooruSearchTabsMinimum;
    public int BooruSearchTabsMaximum => Config.BooruSearchTabsMaximum;
    public int BooruSavedTabsMinimum => Config.BooruSavedTabsMinimum;
    public int BooruSavedTabsMaximum => Config.BooruSavedTabsMaximum;
    public int BooruSavedResultsPerTabMinimum => Config.BooruSavedResultsPerTabMinimum;
    public int BooruSavedResultsPerTabMaximum => Config.BooruSavedResultsPerTabMaximum;
    public int BooruGallerySampleMiBMinimum => Config.BooruGallerySampleMiBMinimum;
    public int BooruGallerySampleMiBMaximum => Config.BooruGallerySampleMiBMaximum;
    public int BooruGalleryCacheMiBMinimum => Config.BooruGalleryCacheMiBMinimum;
    public int BooruGalleryCacheMiBMaximum => Config.BooruGalleryCacheMiBMaximum;
    public int BooruPreviewCacheMiBMinimum => Config.BooruPreviewCacheMiBMinimum;
    public int BooruPreviewCacheMiBMaximum => Config.BooruPreviewCacheMiBMaximum;
    public int BooruDetailTagColumnsMinimumWidthMinimum => Config.BooruDetailTagColumnsMinimumWidthMinimum;
    public int BooruDetailTagColumnsMinimumWidthMaximum => Config.BooruDetailTagColumnsMinimumWidthMaximum;
    public int MediaTagListWidthMinimum => Config.MediaTagListWidthMinimum;
    public int MediaTagListWidthMaximum => Config.MediaTagListWidthMaximum;
    public int MediaTagListHeightMinimum => Config.MediaTagListHeightMinimum;
    public int MediaTagListHeightMaximum => Config.MediaTagListHeightMaximum;
    public int MediaPanelWidthMinimum => Config.MediaPanelWidthMinimum;
    public int MediaPanelWidthMaximum => Config.MediaPanelWidthMaximum;
    public int MediaTileGapMinimum => Config.MediaTileGapMinimum;
    public int MediaTileGapMaximum => Config.MediaTileGapMaximum;
    public int MediaPanelMinimumPageWidthMinimum => Config.MediaPanelMinimumPageWidthMinimum;
    public int MediaPanelMinimumPageWidthMaximum => Config.MediaPanelMinimumPageWidthMaximum;

    private decimal? _tagQueueLimit;
    public decimal? TagQueueLimit { get => _tagQueueLimit; set => SetField(ref _tagQueueLimit, value, nameof(TagQueueLimit)); }
    public string TagQueueLimitLabel => Texts.T("settings.limits.tagQueue");
    public string TagQueueLimitHint => Texts.T("settings.limits.tagQueue.hint") + " " + DefaultAndRange(ResetDefaults.Values.TagQueueLimit, Config.TagQueueLimitMinimum, Config.TagQueueLimitMaximum);
    public string TagQueueLimitHelp => FieldHelp(nameof(TagQueueLimitInput), TagQueueLimitHint);

    private decimal? _tagQueueFileLimitMiB;
    public decimal? TagQueueFileLimitMiB { get => _tagQueueFileLimitMiB; set => SetField(ref _tagQueueFileLimitMiB, value, nameof(TagQueueFileLimitMiB)); }
    public string TagQueueFileLimitMiBLabel => Texts.T("settings.limits.tagQueueFile");
    public string TagQueueFileLimitMiBHint => Texts.T("settings.limits.tagQueueFile.hint") + " " + DefaultAndRange(ResetDefaults.Values.TagQueueFileLimitMiB, Config.TagQueueFileLimitMiBMinimum, Config.TagQueueFileLimitMiBMaximum, "MiB");
    public string TagQueueFileLimitMiBHelp => FieldHelp(nameof(TagQueueFileLimitMiBInput), TagQueueFileLimitMiBHint);

    private decimal? _tagQueueHistory;
    public decimal? TagQueueHistory { get => _tagQueueHistory; set => SetField(ref _tagQueueHistory, value, nameof(TagQueueHistory)); }
    public string TagQueueHistoryLabel => Texts.T("settings.limits.tagQueueHistory");
    public string TagQueueHistoryHint => Texts.T("settings.limits.tagQueueHistory.hint") + " " + DefaultAndRange(ResetDefaults.Values.TagQueueHistory, Config.TagQueueHistoryMinimum, Config.TagQueueHistoryMaximum);
    public string TagQueueHistoryHelp => FieldHelp(nameof(TagQueueHistoryInput), TagQueueHistoryHint);

    private decimal? _tagQueueGroupLimit;
    public decimal? TagQueueGroupLimit { get => _tagQueueGroupLimit; set => SetField(ref _tagQueueGroupLimit, value, nameof(TagQueueGroupLimit)); }
    public string TagQueueGroupLimitLabel => Texts.T("settings.limits.tagQueueGroups");
    public string TagQueueGroupLimitHint => Texts.T("settings.limits.tagQueueGroups.hint") + " " + DefaultAndRange(ResetDefaults.Values.TagQueueGroupLimit, Config.TagQueueGroupLimitMinimum, Config.TagQueueGroupLimitMaximum);
    public string TagQueueGroupLimitHelp => FieldHelp(nameof(TagQueueGroupLimitInput), TagQueueGroupLimitHint);

    private decimal? _tagQueueGroupNameLimit;
    public decimal? TagQueueGroupNameLimit { get => _tagQueueGroupNameLimit; set => SetField(ref _tagQueueGroupNameLimit, value, nameof(TagQueueGroupNameLimit)); }
    public string TagQueueGroupNameLimitLabel => Texts.T("settings.limits.tagQueueGroupName");
    public string TagQueueGroupNameLimitHint => Texts.T("settings.limits.tagQueueGroupName.hint") + " " + DefaultAndRange(ResetDefaults.Values.TagQueueGroupNameLimit, Config.TagQueueGroupNameLimitMinimum, Config.TagQueueGroupNameLimitMaximum);
    public string TagQueueGroupNameLimitHelp => FieldHelp(nameof(TagQueueGroupNameLimitInput), TagQueueGroupNameLimitHint);

    private decimal? _tagQueueConfirmAbove;
    public decimal? TagQueueConfirmAbove { get => _tagQueueConfirmAbove; set => SetField(ref _tagQueueConfirmAbove, value, nameof(TagQueueConfirmAbove)); }
    public string TagQueueConfirmAboveLabel => Texts.T("settings.limits.tagQueueConfirm");
    public string TagQueueConfirmAboveHint => Texts.T("settings.limits.tagQueueConfirm.hint") + " " + DefaultAndRange(ResetDefaults.Values.TagQueueConfirmAbove, Config.TagQueueConfirmAboveMinimum, Config.TagQueueConfirmAboveMaximum);
    public string TagQueueConfirmAboveHelp => FieldHelp(nameof(TagQueueConfirmAboveInput), TagQueueConfirmAboveHint);

    // MP4: the top-N of each group of the media page's Booru-mode tag list.
    private decimal? _mediaTagListTop;
    public decimal? MediaTagListTop { get => _mediaTagListTop; set => SetField(ref _mediaTagListTop, value, nameof(MediaTagListTop)); }
    public string MediaTagListTopLabel => Texts.T("settings.limits.mediaTagListTop");
    public string MediaTagListTopHint => Texts.T("settings.limits.mediaTagListTop.hint") + " " + DefaultAndRange(ResetDefaults.Values.MediaTagListTop, Config.MediaTagListTopMinimum, Config.MediaTagListTopMaximum);
    public string MediaTagListTopHelp => FieldHelp(nameof(MediaTagListTopInput), MediaTagListTopHint);

    // E2: how many tag chips a Danbooru result of the list shows before "+N more".
    private decimal? _booruResultTagsShown;
    public decimal? BooruResultTagsShown { get => _booruResultTagsShown; set => SetField(ref _booruResultTagsShown, value, nameof(BooruResultTagsShown)); }
    public string BooruResultTagsShownLabel => Texts.T("settings.limits.booruResultTagsShown");
    public string BooruResultTagsShownHint => Texts.T("settings.limits.booruResultTagsShown.hint", Config.BooruResultTagsShownDefault) + " " + Texts.T("settings.reader.range", Config.BooruResultTagsShownMinimum, Config.BooruResultTagsShownMaximum);
    public string BooruResultTagsShownHelp => FieldHelp(nameof(BooruResultTagsShownInput), BooruResultTagsShownHint);

    // Danbooru search tabs: how many extra tabs the page may hold.
    private decimal? _booruSearchTabs;
    public decimal? BooruSearchTabs { get => _booruSearchTabs; set => SetField(ref _booruSearchTabs, value, nameof(BooruSearchTabs)); }
    public string BooruSearchTabsLabel => Texts.T("settings.limits.booruSearchTabs");
    public string BooruSearchTabsHint => Texts.T("settings.limits.booruSearchTabs.hint") + " " + DefaultAndRange(ResetDefaults.Values.BooruSearchTabs, Config.BooruSearchTabsMinimum, Config.BooruSearchTabsMaximum);
    public string BooruSearchTabsHelp => FieldHelp(nameof(BooruSearchTabsInput), BooruSearchTabsHint);

    private decimal? _booruSavedTabs;
    public decimal? BooruSavedTabs { get => _booruSavedTabs; set => SetField(ref _booruSavedTabs, value, nameof(BooruSavedTabs)); }
    public string BooruSavedTabsLabel => Texts.T("settings.limits.booruSavedTabs");
    public string BooruSavedTabsHint => Texts.T("settings.limits.booruSavedTabs.hint") + " " + DefaultAndRange(ResetDefaults.Values.BooruSavedTabs, Config.BooruSavedTabsMinimum, Config.BooruSavedTabsMaximum);
    public string BooruSavedTabsHelp => FieldHelp(nameof(BooruSavedTabsInput), BooruSavedTabsHint);

    private decimal? _booruSavedResultsPerTab;
    public decimal? BooruSavedResultsPerTab { get => _booruSavedResultsPerTab; set => SetField(ref _booruSavedResultsPerTab, value, nameof(BooruSavedResultsPerTab)); }
    public string BooruSavedResultsPerTabLabel => Texts.T("settings.limits.booruSavedResultsPerTab");
    public string BooruSavedResultsPerTabHint => Texts.T("settings.limits.booruSavedResultsPerTab.hint") + " " + DefaultAndRange(ResetDefaults.Values.BooruSavedResultsPerTab, Config.BooruSavedResultsPerTabMinimum, Config.BooruSavedResultsPerTabMaximum);
    public string BooruSavedResultsPerTabHelp => FieldHelp(nameof(BooruSavedResultsPerTabInput), BooruSavedResultsPerTabHint);

    // Danbooru gallery: largest image (MiB).
    private decimal? _booruGallerySampleMiB;
    public decimal? BooruGallerySampleMiB { get => _booruGallerySampleMiB; set => SetField(ref _booruGallerySampleMiB, value, nameof(BooruGallerySampleMiB)); }
    public string BooruGallerySampleMiBLabel => Texts.T("settings.limits.booruGallerySampleMiB");
    public string BooruGallerySampleMiBHint => Texts.T("settings.limits.booruGallerySampleMiB.hint") + " " + DefaultAndRange(ResetDefaults.Values.BooruGallerySampleMiB, Config.BooruGallerySampleMiBMinimum, Config.BooruGallerySampleMiBMaximum, "MiB");
    public string BooruGallerySampleMiBHelp => FieldHelp(nameof(BooruGallerySampleMiBInput), BooruGallerySampleMiBHint);

    // Danbooru gallery: image memory (MiB).
    private decimal? _booruGalleryCacheMiB;
    public decimal? BooruGalleryCacheMiB { get => _booruGalleryCacheMiB; set => SetField(ref _booruGalleryCacheMiB, value, nameof(BooruGalleryCacheMiB)); }
    public string BooruGalleryCacheMiBLabel => Texts.T("settings.limits.booruGalleryCacheMiB");
    public string BooruGalleryCacheMiBHint => Texts.T("settings.limits.booruGalleryCacheMiB.hint") + " " + DefaultAndRange(ResetDefaults.Values.BooruGalleryCacheMiB, Config.BooruGalleryCacheMiBMinimum, Config.BooruGalleryCacheMiBMaximum, "MiB");
    public string BooruGalleryCacheMiBHelp => FieldHelp(nameof(BooruGalleryCacheMiBInput), BooruGalleryCacheMiBHint);

    // P-081: Booru search thumbnails kept in memory (MiB, 0 keeps none).
    private decimal? _booruPreviewCacheMiB;
    public decimal? BooruPreviewCacheMiB { get => _booruPreviewCacheMiB; set => SetField(ref _booruPreviewCacheMiB, value, nameof(BooruPreviewCacheMiB)); }
    public string BooruPreviewCacheMiBLabel => Texts.T("settings.limits.booruPreviewCacheMiB");
    public string BooruPreviewCacheMiBHint => Texts.T("settings.limits.booruPreviewCacheMiB.hint") + " " + DefaultAndRange(ResetDefaults.Values.BooruPreviewCacheMiB, Config.BooruPreviewCacheMiBMinimum, Config.BooruPreviewCacheMiBMaximum, "MiB");
    public string BooruPreviewCacheMiBHelp => FieldHelp(nameof(BooruPreviewCacheMiBInput), BooruPreviewCacheMiBHint);

    private decimal? _booruDetailTagColumnsMinimumWidth;
    public decimal? BooruDetailTagColumnsMinimumWidth
    {
        get => _booruDetailTagColumnsMinimumWidth;
        set => SetField(ref _booruDetailTagColumnsMinimumWidth, value, nameof(BooruDetailTagColumnsMinimumWidth));
    }
    public string BooruDetailTagColumnsMinimumWidthLabel => Texts.T("settings.limits.booruDetailTagColumnsMinimumWidth");
    public string BooruDetailTagColumnsMinimumWidthHint => Texts.T("settings.limits.booruDetailTagColumnsMinimumWidth.hint") + " "
        + DefaultAndRange(ResetDefaults.Values.BooruDetailTagColumnsMinimumWidth, Config.BooruDetailTagColumnsMinimumWidthMinimum,
            Config.BooruDetailTagColumnsMinimumWidthMaximum, "DIP");
    public string BooruDetailTagColumnsMinimumWidthHelp => FieldHelp(nameof(BooruDetailTagColumnsMinimumWidthInput), BooruDetailTagColumnsMinimumWidthHint);

    // MP5: the width (dip) of the tag list. It lives in the saved media layout (MediaLayout), next to the other parts of that layout; this field
    // reads and rewrites only its width, the drag handle on the list's edge sets the same value.
    private decimal? _mediaTagListWidth;
    private int _initialMediaTagListWidth = Config.MediaTagListWidthDefault; // as loaded (start, discard, after a save): the merge compares the box with it (M1)
    public decimal? MediaTagListWidth { get => _mediaTagListWidth; set => SetField(ref _mediaTagListWidth, value, nameof(MediaTagListWidth)); }
    public string MediaTagListWidthLabel => Texts.T("settings.limits.mediaTagListWidth");
    public string MediaTagListWidthHint => Texts.T("settings.limits.mediaTagListWidth.hint") + " " + DefaultAndRange(Config.MediaTagListWidthDefault, Config.MediaTagListWidthMinimum, Config.MediaTagListWidthMaximum);
    public string MediaTagListWidthHelp => FieldHelp(nameof(MediaTagListWidthInput), MediaTagListWidthHint);

    private decimal? _mediaTagListHeight;
    private int _initialMediaTagListHeight = Config.MediaTagListHeightDefault;
    public decimal? MediaTagListHeight { get => _mediaTagListHeight; set => SetField(ref _mediaTagListHeight, value, nameof(MediaTagListHeight)); }
    public string MediaTagListHeightLabel => Texts.T("settings.limits.mediaTagListHeight");
    public string MediaTagListHeightHint => Texts.T("settings.limits.mediaTagListHeight.hint") + " " + DefaultAndRange(Config.MediaTagListHeightDefault, Config.MediaTagListHeightMinimum, Config.MediaTagListHeightMaximum);
    public string MediaTagListHeightHelp => FieldHelp(nameof(MediaTagListHeightInput), MediaTagListHeightHint);

    // The media panel beside the grid: its width lives in the saved media layout like the tag list's (the drag handle on its edge sets the same
    // value); the page width below which it hides is a plain setting.
    private decimal? _mediaPanelWidth;
    private int _initialMediaPanelWidth = Config.MediaPanelWidthDefault;
    public decimal? MediaPanelWidth { get => _mediaPanelWidth; set => SetField(ref _mediaPanelWidth, value, nameof(MediaPanelWidth)); }
    public string MediaPanelWidthLabel => Texts.T("settings.limits.mediaPanelWidth");
    public string MediaPanelWidthHint => Texts.T("settings.limits.mediaPanelWidth.hint") + " " + DefaultAndRange(Config.MediaPanelWidthDefault, Config.MediaPanelWidthMinimum, Config.MediaPanelWidthMaximum);
    public string MediaPanelWidthHelp => FieldHelp(nameof(MediaPanelWidthInput), MediaPanelWidthHint);

    // UIX-13: the gap between media tiles lives in the saved media layout like the two sidebar widths.
    private decimal? _mediaTileGap;
    private int _initialMediaTileGap = Config.MediaTileGapDefault;
    public decimal? MediaTileGap { get => _mediaTileGap; set => SetField(ref _mediaTileGap, value, nameof(MediaTileGap)); }
    public string MediaTileGapLabel => Texts.T("settings.limits.mediaTileGap");
    public string MediaTileGapHint => Texts.T("settings.limits.mediaTileGap.hint") + " " + DefaultAndRange(Config.MediaTileGapDefault, Config.MediaTileGapMinimum, Config.MediaTileGapMaximum);
    public string MediaTileGapHelp => FieldHelp(nameof(MediaTileGapInput), Texts.T("settings.unitDip") + ". " + MediaTileGapHint);

    private decimal? _mediaPanelMinimumPageWidth;
    public decimal? MediaPanelMinimumPageWidth { get => _mediaPanelMinimumPageWidth; set => SetField(ref _mediaPanelMinimumPageWidth, value, nameof(MediaPanelMinimumPageWidth)); }
    public string MediaPanelMinimumPageWidthLabel => Texts.T("settings.limits.mediaPanelMinimumPageWidth");
    public string MediaPanelMinimumPageWidthHint => Texts.T("settings.limits.mediaPanelMinimumPageWidth.hint") + " " + DefaultAndRange(ResetDefaults.Values.MediaPanelMinimumPageWidth, Config.MediaPanelMinimumPageWidthMinimum, Config.MediaPanelMinimumPageWidthMaximum);
    public string MediaPanelMinimumPageWidthHelp => FieldHelp(nameof(MediaPanelMinimumPageWidthInput), MediaPanelMinimumPageWidthHint);

    /// <summary>
    /// The queue limits and the media-page widths of <paramref name="config"/> (start, discard, after a save: <paramref name="captureBaseline"/>) or of
    /// the defaults (the section reset: false). The two widths live in the saved media layout and are written back only when the box differs from the
    /// value it was loaded with (M1), so a reset is an edit of the draft: it must not move that baseline, or the default would count as unchanged and
    /// never be saved. The tagging group has its own loader (<see cref="LoadTaggingDraft"/>), because it is shown in another section.
    /// </summary>
    private void LoadTagQueueDraft(Config config, bool captureBaseline = true)
    {
        TagQueueLimit = config.TagQueueLimit;
        ResetNumber(TagQueueLimitInput, TagQueueLimit.Value);
        TagQueueFileLimitMiB = config.TagQueueFileLimitMiB;
        ResetNumber(TagQueueFileLimitMiBInput, TagQueueFileLimitMiB.Value);
        TagQueueHistory = config.TagQueueHistory;
        ResetNumber(TagQueueHistoryInput, TagQueueHistory.Value);
        TagQueueGroupLimit = config.TagQueueGroupLimit;
        ResetNumber(TagQueueGroupLimitInput, TagQueueGroupLimit.Value);
        TagQueueGroupNameLimit = config.TagQueueGroupNameLimit;
        ResetNumber(TagQueueGroupNameLimitInput, TagQueueGroupNameLimit.Value);
        TagQueueConfirmAbove = config.TagQueueConfirmAbove;
        ResetNumber(TagQueueConfirmAboveInput, TagQueueConfirmAbove.Value);
        MediaTagListTop = config.MediaTagListTop;
        ResetNumber(MediaTagListTopInput, MediaTagListTop.Value);
        AutomationProperties.SetAutomationId(BooruResultTagsShownInput, BooruResultTagsShownInput.Name);
        BooruResultTagsShown = config.BooruResultTagsShown;
        ResetNumber(BooruResultTagsShownInput, BooruResultTagsShown.Value);
        BooruSearchTabs = config.BooruSearchTabs;
        ResetNumber(BooruSearchTabsInput, BooruSearchTabs.Value);
        BooruSavedTabs = config.BooruSavedTabs;
        ResetNumber(BooruSavedTabsInput, BooruSavedTabs.Value);
        BooruSavedResultsPerTab = config.BooruSavedResultsPerTab;
        ResetNumber(BooruSavedResultsPerTabInput, BooruSavedResultsPerTab.Value);
        BooruActiveTabPreviewKiB = config.BooruActiveTabPreviewKiB;
        ResetNumber(BooruActiveTabPreviewKiBInput, config.BooruActiveTabPreviewKiB);
        BooruOtherTabPreviewKiB = config.BooruOtherTabPreviewKiB;
        ResetNumber(BooruOtherTabPreviewKiBInput, config.BooruOtherTabPreviewKiB);
        BooruGallerySampleMiB = config.BooruGallerySampleMiB;
        ResetNumber(BooruGallerySampleMiBInput, BooruGallerySampleMiB.Value);
        BooruGalleryCacheMiB = config.BooruGalleryCacheMiB;
        ResetNumber(BooruGalleryCacheMiBInput, BooruGalleryCacheMiB.Value);
        BooruPreviewCacheMiB = config.BooruPreviewCacheMiB;
        ResetNumber(BooruPreviewCacheMiBInput, BooruPreviewCacheMiB.Value);
        BooruDetailTagColumnsMinimumWidth = config.BooruDetailTagColumnsMinimumWidth;
        ResetNumber(BooruDetailTagColumnsMinimumWidthInput, BooruDetailTagColumnsMinimumWidth.Value);
        MediaPageLayout layout = MediaPageLayout.Parse(config.MediaLayout, config.MediaBooruMode);
        MediaTagListWidth = layout.TagListWidth;
        MediaTagListHeight = layout.TagListHeight;
        ResetNumber(MediaTagListWidthInput, MediaTagListWidth.Value);
        ResetNumber(MediaTagListHeightInput, MediaTagListHeight.Value);
        MediaPanelWidth = layout.PanelWidth;
        ResetNumber(MediaPanelWidthInput, MediaPanelWidth.Value);
        MediaTileGap = layout.TileGap;
        ResetNumber(MediaTileGapInput, MediaTileGap.Value);
        if (captureBaseline)
        {
            _initialMediaTagListWidth = layout.TagListWidth;
            _initialMediaTagListHeight = layout.TagListHeight;
            _initialMediaPanelWidth = layout.PanelWidth;
            _initialMediaTileGap = layout.TileGap;
        }
        MediaPanelMinimumPageWidth = config.MediaPanelMinimumPageWidth;
        ResetNumber(MediaPanelMinimumPageWidthInput, MediaPanelMinimumPageWidth.Value);
    }

    private void ApplyTagQueueDraft(Config candidate)
    {
        candidate.TagQueueLimit = GetInteger(TagQueueLimit, TagQueueLimitLabel, Config.TagQueueLimitMinimum, Config.TagQueueLimitMaximum);
        candidate.TagQueueFileLimitMiB = GetInteger(TagQueueFileLimitMiB, TagQueueFileLimitMiBLabel, Config.TagQueueFileLimitMiBMinimum, Config.TagQueueFileLimitMiBMaximum);
        candidate.TagQueueHistory = GetInteger(TagQueueHistory, TagQueueHistoryLabel, Config.TagQueueHistoryMinimum, Config.TagQueueHistoryMaximum);
        candidate.TagQueueGroupLimit = GetInteger(TagQueueGroupLimit, TagQueueGroupLimitLabel, Config.TagQueueGroupLimitMinimum, Config.TagQueueGroupLimitMaximum);
        candidate.TagQueueGroupNameLimit = GetInteger(TagQueueGroupNameLimit, TagQueueGroupNameLimitLabel, Config.TagQueueGroupNameLimitMinimum, Config.TagQueueGroupNameLimitMaximum);
        candidate.TagQueueConfirmAbove = GetInteger(TagQueueConfirmAbove, TagQueueConfirmAboveLabel, Config.TagQueueConfirmAboveMinimum, Config.TagQueueConfirmAboveMaximum);
        candidate.MediaTagListTop = GetInteger(MediaTagListTop, MediaTagListTopLabel, Config.MediaTagListTopMinimum, Config.MediaTagListTopMaximum);
        candidate.BooruResultTagsShown = GetInteger(BooruResultTagsShown, BooruResultTagsShownLabel, Config.BooruResultTagsShownMinimum, Config.BooruResultTagsShownMaximum);
        candidate.BooruSearchTabs = GetInteger(BooruSearchTabs, BooruSearchTabsLabel, Config.BooruSearchTabsMinimum, Config.BooruSearchTabsMaximum);
        candidate.BooruSavedTabs = GetInteger(BooruSavedTabs, BooruSavedTabsLabel, Config.BooruSavedTabsMinimum, Config.BooruSavedTabsMaximum);
        candidate.BooruSavedResultsPerTab = GetInteger(BooruSavedResultsPerTab, BooruSavedResultsPerTabLabel, Config.BooruSavedResultsPerTabMinimum, Config.BooruSavedResultsPerTabMaximum);
        candidate.BooruActiveTabPreviewKiB = GetInteger(BooruActiveTabPreviewKiB, BooruActiveTabPreviewKiBLabel, BooruActiveTabPreviewKiBMinimum, BooruActiveTabPreviewKiBMaximum);
        candidate.BooruOtherTabPreviewKiB = GetInteger(BooruOtherTabPreviewKiB, BooruOtherTabPreviewKiBLabel, BooruOtherTabPreviewKiBMinimum, BooruOtherTabPreviewKiBMaximum);
        candidate.BooruGallerySampleMiB = GetInteger(BooruGallerySampleMiB, BooruGallerySampleMiBLabel, Config.BooruGallerySampleMiBMinimum, Config.BooruGallerySampleMiBMaximum);
        candidate.BooruGalleryCacheMiB = GetInteger(BooruGalleryCacheMiB, BooruGalleryCacheMiBLabel, Config.BooruGalleryCacheMiBMinimum, Config.BooruGalleryCacheMiBMaximum);
        candidate.BooruPreviewCacheMiB = GetInteger(BooruPreviewCacheMiB, BooruPreviewCacheMiBLabel, Config.BooruPreviewCacheMiBMinimum, Config.BooruPreviewCacheMiBMaximum);
        candidate.BooruDetailTagColumnsMinimumWidth = GetInteger(BooruDetailTagColumnsMinimumWidth, BooruDetailTagColumnsMinimumWidthLabel,
            Config.BooruDetailTagColumnsMinimumWidthMinimum, Config.BooruDetailTagColumnsMinimumWidthMaximum);
        int tagListWidth = GetInteger(MediaTagListWidth, MediaTagListWidthLabel, Config.MediaTagListWidthMinimum, Config.MediaTagListWidthMaximum);
        int tagListHeight = GetInteger(MediaTagListHeight, MediaTagListHeightLabel, Config.MediaTagListHeightMinimum, Config.MediaTagListHeightMaximum);
        int panelWidth = GetInteger(MediaPanelWidth, MediaPanelWidthLabel, Config.MediaPanelWidthMinimum, Config.MediaPanelWidthMaximum);
        int tileGap = GetInteger(MediaTileGap, MediaTileGapLabel, Config.MediaTileGapMinimum, Config.MediaTileGapMaximum);
        candidate.MediaPanelMinimumPageWidth = GetInteger(MediaPanelMinimumPageWidth, MediaPanelMinimumPageWidthLabel, Config.MediaPanelMinimumPageWidthMinimum, Config.MediaPanelMinimumPageWidthMaximum);
        candidate.MediaLayout = (MediaPageLayout.Parse(candidate.MediaLayout, candidate.MediaBooruMode) with
        {
            TagListWidth = tagListWidth, TagListHeight = tagListHeight, PanelWidth = panelWidth, TileGap = tileGap
        }).Format();
        candidate.SettingsBaselineMediaTagListWidth = _initialMediaTagListWidth;
        candidate.SettingsBaselineMediaTagListHeight = _initialMediaTagListHeight;
        candidate.SettingsBaselineMediaPanelWidth = _initialMediaPanelWidth;
        candidate.SettingsBaselineMediaTileGap = _initialMediaTileGap;
        ApplyTaggingDraft(candidate);
    }

    private IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> TagQueueNumericFields()
    {
        yield return (TagQueueLimitInput, TagQueueLimit, TagQueueLimitLabel, string.Empty, Config.TagQueueLimitMinimum, Config.TagQueueLimitMaximum, true);
        yield return (TagQueueFileLimitMiBInput, TagQueueFileLimitMiB, TagQueueFileLimitMiBLabel, string.Empty, Config.TagQueueFileLimitMiBMinimum, Config.TagQueueFileLimitMiBMaximum, true);
        yield return (TagQueueHistoryInput, TagQueueHistory, TagQueueHistoryLabel, string.Empty, Config.TagQueueHistoryMinimum, Config.TagQueueHistoryMaximum, true);
        yield return (TagQueueGroupLimitInput, TagQueueGroupLimit, TagQueueGroupLimitLabel, string.Empty, Config.TagQueueGroupLimitMinimum, Config.TagQueueGroupLimitMaximum, true);
        yield return (TagQueueGroupNameLimitInput, TagQueueGroupNameLimit, TagQueueGroupNameLimitLabel, string.Empty, Config.TagQueueGroupNameLimitMinimum, Config.TagQueueGroupNameLimitMaximum, true);
        yield return (TagQueueConfirmAboveInput, TagQueueConfirmAbove, TagQueueConfirmAboveLabel, string.Empty, Config.TagQueueConfirmAboveMinimum, Config.TagQueueConfirmAboveMaximum, true);
        yield return (MediaTagListTopInput, MediaTagListTop, MediaTagListTopLabel, string.Empty, Config.MediaTagListTopMinimum, Config.MediaTagListTopMaximum, true);
        yield return (BooruResultTagsShownInput, BooruResultTagsShown, BooruResultTagsShownLabel, string.Empty, Config.BooruResultTagsShownMinimum, Config.BooruResultTagsShownMaximum, true);
        yield return (BooruSearchTabsInput, BooruSearchTabs, BooruSearchTabsLabel, string.Empty, Config.BooruSearchTabsMinimum, Config.BooruSearchTabsMaximum, true);
        yield return (BooruSavedTabsInput, BooruSavedTabs, BooruSavedTabsLabel, string.Empty, Config.BooruSavedTabsMinimum, Config.BooruSavedTabsMaximum, true);
        yield return (BooruSavedResultsPerTabInput, BooruSavedResultsPerTab, BooruSavedResultsPerTabLabel, string.Empty, Config.BooruSavedResultsPerTabMinimum, Config.BooruSavedResultsPerTabMaximum, true);
        yield return (BooruActiveTabPreviewKiBInput, BooruActiveTabPreviewKiB, BooruActiveTabPreviewKiBLabel, "KiB", BooruActiveTabPreviewKiBMinimum, BooruActiveTabPreviewKiBMaximum, true);
        yield return (BooruOtherTabPreviewKiBInput, BooruOtherTabPreviewKiB, BooruOtherTabPreviewKiBLabel, "KiB", BooruOtherTabPreviewKiBMinimum, BooruOtherTabPreviewKiBMaximum, true);
        yield return (BooruGallerySampleMiBInput, BooruGallerySampleMiB, BooruGallerySampleMiBLabel, string.Empty, Config.BooruGallerySampleMiBMinimum, Config.BooruGallerySampleMiBMaximum, true);
        yield return (BooruGalleryCacheMiBInput, BooruGalleryCacheMiB, BooruGalleryCacheMiBLabel, string.Empty, Config.BooruGalleryCacheMiBMinimum, Config.BooruGalleryCacheMiBMaximum, true);
        yield return (BooruPreviewCacheMiBInput, BooruPreviewCacheMiB, BooruPreviewCacheMiBLabel, string.Empty, Config.BooruPreviewCacheMiBMinimum, Config.BooruPreviewCacheMiBMaximum, true);
        yield return (BooruDetailTagColumnsMinimumWidthInput, BooruDetailTagColumnsMinimumWidth, BooruDetailTagColumnsMinimumWidthLabel,
            "DIP", Config.BooruDetailTagColumnsMinimumWidthMinimum, Config.BooruDetailTagColumnsMinimumWidthMaximum, true);
        yield return (MediaTagListWidthInput, MediaTagListWidth, MediaTagListWidthLabel, string.Empty, Config.MediaTagListWidthMinimum, Config.MediaTagListWidthMaximum, true);
        yield return (MediaTagListHeightInput, MediaTagListHeight, MediaTagListHeightLabel, string.Empty, Config.MediaTagListHeightMinimum, Config.MediaTagListHeightMaximum, true);
        yield return (MediaPanelWidthInput, MediaPanelWidth, MediaPanelWidthLabel, string.Empty, Config.MediaPanelWidthMinimum, Config.MediaPanelWidthMaximum, true);
        yield return (MediaTileGapInput, MediaTileGap, MediaTileGapLabel, string.Empty, Config.MediaTileGapMinimum, Config.MediaTileGapMaximum, true);
        yield return (MediaPanelMinimumPageWidthInput, MediaPanelMinimumPageWidth, MediaPanelMinimumPageWidthLabel, string.Empty, Config.MediaPanelMinimumPageWidthMinimum, Config.MediaPanelMinimumPageWidthMaximum, true);
        foreach (var field in TaggingNumericFields()) yield return field;
    }

    private void RaiseTagQueueTextsChanged() => Raise(TagQueueTextProperties.Concat(TaggingTextProperties));
    private void NotifyTagQueueHelpChanged() => Raise(TagQueueHelpProperties.Concat(TaggingHelpProperties));

    private static readonly string[] TagQueueTextProperties =
    {
        nameof(TagQueueLimitLabel), nameof(TagQueueLimitHint), nameof(TagQueueLimitHelp),
        nameof(TagQueueFileLimitMiBLabel), nameof(TagQueueFileLimitMiBHint), nameof(TagQueueFileLimitMiBHelp),
        nameof(TagQueueHistoryLabel), nameof(TagQueueHistoryHint), nameof(TagQueueHistoryHelp),
        nameof(TagQueueGroupLimitLabel), nameof(TagQueueGroupLimitHint), nameof(TagQueueGroupLimitHelp),
        nameof(TagQueueGroupNameLimitLabel), nameof(TagQueueGroupNameLimitHint), nameof(TagQueueGroupNameLimitHelp),
        nameof(TagQueueConfirmAboveLabel), nameof(TagQueueConfirmAboveHint), nameof(TagQueueConfirmAboveHelp),
        nameof(MediaTagListTopLabel), nameof(MediaTagListTopHint), nameof(MediaTagListTopHelp),
        nameof(BooruResultTagsShownLabel), nameof(BooruResultTagsShownHint), nameof(BooruResultTagsShownHelp),
        nameof(BooruSearchTabsLabel), nameof(BooruSearchTabsHint), nameof(BooruSearchTabsHelp),
        nameof(BooruSavedTabsLabel), nameof(BooruSavedTabsHint), nameof(BooruSavedTabsHelp),
        nameof(BooruSavedResultsPerTabLabel), nameof(BooruSavedResultsPerTabHint), nameof(BooruSavedResultsPerTabHelp),
        nameof(BooruActiveTabPreviewKiBLabel), nameof(BooruActiveTabPreviewKiBHint), nameof(BooruActiveTabPreviewKiBHelp),
        nameof(BooruOtherTabPreviewKiBLabel), nameof(BooruOtherTabPreviewKiBHint), nameof(BooruOtherTabPreviewKiBHelp),
        nameof(BooruGallerySampleMiBLabel), nameof(BooruGallerySampleMiBHint), nameof(BooruGallerySampleMiBHelp),
        nameof(BooruGalleryCacheMiBLabel), nameof(BooruGalleryCacheMiBHint), nameof(BooruGalleryCacheMiBHelp),
        nameof(BooruPreviewCacheMiBLabel), nameof(BooruPreviewCacheMiBHint), nameof(BooruPreviewCacheMiBHelp),
        nameof(BooruDetailTagColumnsMinimumWidthLabel), nameof(BooruDetailTagColumnsMinimumWidthHint), nameof(BooruDetailTagColumnsMinimumWidthHelp),
        nameof(MediaTagListWidthLabel), nameof(MediaTagListWidthHint), nameof(MediaTagListWidthHelp),
        nameof(MediaTagListHeightLabel), nameof(MediaTagListHeightHint), nameof(MediaTagListHeightHelp),
        nameof(MediaPanelWidthLabel), nameof(MediaPanelWidthHint), nameof(MediaPanelWidthHelp),
        nameof(MediaTileGapLabel), nameof(MediaTileGapHint), nameof(MediaTileGapHelp),
        nameof(MediaPanelMinimumPageWidthLabel), nameof(MediaPanelMinimumPageWidthHint), nameof(MediaPanelMinimumPageWidthHelp),
    };
    private static readonly string[] TagQueueHelpProperties =
    {
        nameof(TagQueueLimitHelp), nameof(TagQueueFileLimitMiBHelp), nameof(TagQueueHistoryHelp),
        nameof(TagQueueGroupLimitHelp), nameof(TagQueueGroupNameLimitHelp), nameof(TagQueueConfirmAboveHelp),
        nameof(MediaTagListTopHelp), nameof(BooruResultTagsShownHelp), nameof(BooruSearchTabsHelp), nameof(BooruSavedTabsHelp), nameof(BooruSavedResultsPerTabHelp),
        nameof(BooruActiveTabPreviewKiBHelp),
        nameof(BooruOtherTabPreviewKiBHelp), nameof(MediaTagListHeightHelp),
        nameof(BooruDetailTagColumnsMinimumWidthHelp),
        nameof(BooruGallerySampleMiBHelp), nameof(BooruGalleryCacheMiBHelp), nameof(BooruPreviewCacheMiBHelp), nameof(MediaTagListWidthHelp), nameof(MediaPanelWidthHelp), nameof(MediaTileGapHelp), nameof(MediaPanelMinimumPageWidthHelp),
    };
}
