using System;
using MeowChan.Desktop.Controls;

namespace MeowChan
{
    public partial class Config
    {
        public MediaSectionPreferences MediaSections { get; set; } = new();
        public MediaSectionPreferences ArchiveSections { get; set; } = new();
        public MediaSectionPreferences ReaderSections { get; set; } = new();
        public MediaSectionPreferences DownloadPostSections { get; set; } = new();
        public MediaSectionPreferences DownloadMediaSections { get; set; } = new();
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

        internal bool ShowsInfo(bool horizontal) => horizontal ? !HorizontalInfoHidden : InfoVisible;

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
