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
        public MediaSectionPreferences GallerySections { get; set; } = new();
    }
}

namespace MeowChan.Desktop.Controls
{
    public sealed record MediaSectionPreferences
    {
        public bool TagsExpanded { get; init; } = true;
        public bool PostExpanded { get; init; } = true;
        public bool FileExpanded { get; init; } = true;

        internal const int PictureWidthDefault = 0, PictureWidthMinimum = 160, PictureWidthMaximum = 1200;
        private int _pictureWidth;
        public int PictureWidth { get => _pictureWidth; init => _pictureWidth = ClampWidth(value); }

        internal static int ClampWidth(int width) => width <= PictureWidthDefault ? PictureWidthDefault
            : Math.Clamp(width, PictureWidthMinimum, PictureWidthMaximum);
    }
}
