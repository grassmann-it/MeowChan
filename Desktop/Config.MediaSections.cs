using System;
using MeowChan.Desktop.Controls;

namespace MeowChan
{
    public partial class Config
    {
        internal const int ReaderDayCalendarWidthDefault = 460, ReaderDayCalendarWidthMinimum = 400, ReaderDayCalendarWidthMaximum = 680;
        private int _readerDayCalendarWidth = ReaderDayCalendarWidthDefault;
        public int ReaderDayCalendarWidth
        {
            get => _readerDayCalendarWidth;
            set => _readerDayCalendarWidth = Math.Clamp(value, ReaderDayCalendarWidthMinimum, ReaderDayCalendarWidthMaximum);
        }

        private MediaTagDockPreferences _tagDock = new();
        public MediaTagDockPreferences TagDock { get => _tagDock; set => _tagDock = value ?? new(); }

        public MediaSectionPreferences MediaSections { get; set; } = new();
        public MediaSectionPreferences ArchiveSections { get; set; } = new();
        public MediaSectionPreferences ReaderSections { get; set; } = new();
        public MediaSectionPreferences DownloadPostSections { get; set; } = new();
        public MediaSectionPreferences DownloadMediaSections { get; set; } = new();
        public MediaSectionPreferences TaggingSections { get; set; } = new();
        public MediaSectionPreferences GallerySections { get; set; } = MediaSectionPreferences.GalleryDefaults;
    }
}

namespace MeowChan.Desktop.Controls
{
    public sealed record MediaSectionPreferences
    {
        internal static MediaSectionPreferences GalleryDefaults { get; } = new() { TagsExpanded = true, PostExpanded = true, FileExpanded = true };

        public bool InfoVisible { get; init; }
        public bool HorizontalInfoHidden { get; init; }
        public MediaInfoSectionKind OpenSection { get; init; }
        public bool? AutoExpand { get; init; }
        public bool? TagDockExpanded { get; init; }
        public int SectionOverrides { get; init; }
        public int OpenSectionOverrides { get; init; }

        // Older profiles only recorded a choice once the panel or a disclosure was used.
        internal bool UsesAutomaticSections => AutoExpand ?? (!InfoVisible && OpenSection == MediaInfoSectionKind.None);
        internal bool ShowsInfo(bool horizontal) => horizontal ? !HorizontalInfoHidden
            : InfoVisible || AutoExpand == null && UsesAutomaticSections;

        internal MediaSectionPreferences RestoreAutomatic() =>
            this with { InfoVisible = true, AutoExpand = true, TagDockExpanded = null, SectionOverrides = 0, OpenSectionOverrides = 0, OpenSection = MediaInfoSectionKind.None };

        // Gallery keeps independent disclosures. Docks ignore these legacy values.
        public bool TagsExpanded { get; init; }
        public bool PostExpanded { get; init; }
        public bool FileExpanded { get; init; }

        internal const int PictureWidthDefault = 0, PictureWidthMinimum = 160, PictureWidthMaximum = 1200;
        private int _pictureWidth;
        public int PictureWidth { get => _pictureWidth; init => _pictureWidth = ClampWidth(value); }

        internal static int ClampWidth(int width) => width <= PictureWidthDefault ? PictureWidthDefault
            : Math.Clamp(width, PictureWidthMinimum, PictureWidthMaximum);
    }
}

namespace MeowChan.Desktop.Controls
{
    public sealed record MediaTagDockPreferences
    {
        public bool FillFreeSpace { get; init; } = true;

        internal const int FlyoutWidthDefault = 400, FlyoutWidthMinimum = 380, FlyoutWidthMaximum = 680;
        internal const int InlineHeightDefault = 148, InlineHeightMinimum = 72, InlineHeightMaximum = 240;
        internal const int MinimumStageDefault = 160, MinimumStageMinimum = 96, MinimumStageMaximum = 480;
        internal const int MaximumStageDefault = 540, MaximumStageMinimum = 240, MaximumStageMaximum = 1200;
        private int _flyoutWidth = FlyoutWidthDefault;
        private int _inlineWidth = 280, _inlineHeight = InlineHeightDefault, _shortPostHeight = 64, _repliesHeight = 176,
            _readerHeight = 440, _fileHeight = 48, _minimumStage = MinimumStageDefault, _maximumStage = MaximumStageDefault,
            _reopenMargin = 32, _suggestionRows = 4, _replyLimit = 8, _readOnlyTagRows = 2;

        public int InlineWidth { get => _inlineWidth; init => _inlineWidth = Math.Clamp(value, 200, 600); }
        public int InlineHeight { get => _inlineHeight; init => _inlineHeight = Math.Clamp(value, InlineHeightMinimum, InlineHeightMaximum); }
        public int FlyoutWidth { get => _flyoutWidth; init => _flyoutWidth = Math.Clamp(value, FlyoutWidthMinimum, FlyoutWidthMaximum); }
        public int ShortPostHeight { get => _shortPostHeight; init => _shortPostHeight = Math.Clamp(value, 40, 240); }
        public int RepliesHeight { get => _repliesHeight; init => _repliesHeight = Math.Clamp(value, 120, 480); }
        public int ReaderHeight { get => _readerHeight; init => _readerHeight = Math.Clamp(value, 176, 1200); }
        public int FileHeight { get => _fileHeight; init => _fileHeight = Math.Clamp(value, 24, 240); }
        public int MinimumStage { get => _minimumStage; init => _minimumStage = Math.Clamp(value, MinimumStageMinimum, MinimumStageMaximum); }
        public int MaximumStage { get => _maximumStage; init => _maximumStage = Math.Clamp(value, MaximumStageMinimum, MaximumStageMaximum); }
        public int ReopenMargin { get => _reopenMargin; init => _reopenMargin = Math.Clamp(value, 0, 96); }
        public int SuggestionRows { get => _suggestionRows; init => _suggestionRows = Math.Clamp(value, 1, 8); }
        public int ReplyLimit { get => _replyLimit; init => _replyLimit = Math.Clamp(value, 1, 40); }
        public int ReadOnlyTagRows { get => _readOnlyTagRows; init => _readOnlyTagRows = Math.Clamp(value, 1, 6); }
    }
}
