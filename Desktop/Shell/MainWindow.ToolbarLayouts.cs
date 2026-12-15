using System;
using System.Threading.Tasks;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;

namespace MeowChan;

public partial class MainWindow
{
    // R15 (Tom 06.12.): the person's toolbar layouts are a direct view preference of the profile (Config.ToolbarLayouts, like MediaLayout). The window
    // loads them once, hands the saving to the session, and every page applies them again when they change (a saved choice, "Restore defaults").
    private void InitializeToolbarLayouts()
    {
        Func<string, Task> save = text => _session.SaveViewPreferencesAsync(config => config.ToolbarLayouts = text);
        ToolbarCustomization.Save = save;
        int revision = ToolbarCustomization.Revision;
        ToolbarCustomization.Load(_session.Config.ToolbarLayouts);
        if (ToolbarCustomization.Revision != revision) OnToolbarLayoutsChanged();
        ToolbarCustomization.Changed += ApplyIfCurrent;
        Closed += (_, _) =>
        {
            ToolbarCustomization.Changed -= ApplyIfCurrent;
            if (ReferenceEquals(ToolbarCustomization.Save, save)) ToolbarCustomization.Save = null;
        };

        void ApplyIfCurrent()
        {
            if (ReferenceEquals(ToolbarCustomization.Save, save)) OnToolbarLayoutsChanged();
        }
    }

    private void ApplyImportedViewPreferences(ImportedSettingsFields imported)
    {
        if (imported.Contains(nameof(Config.ToolbarLayouts)))
            ToolbarCustomization.Load(_config.ToolbarLayouts);
        if (imported.Contains(nameof(Config.MediaTileCrop)))
            SetValue(Desktop.Controls.SlotImage.CropProperty, _config.MediaTileCrop);
        if (imported.Contains(nameof(Config.DownloadPostSections)))
            InspectorSplitMedia?.ConfigureStageSections(_config.DownloadPostSections);
        if (imported.Contains(nameof(Config.DownloadMediaSections)))
            InspectorMediaStage?.ConfigureStageSections(_config.DownloadMediaSections);
        if (imported.Contains(nameof(Config.TagDock)))
            RefreshTagDockLayouts();
        if (imported.Contains(nameof(Config.TaggingSections)))
            _taggingPage?.RestorePanelSections(_config.TaggingSections);
        if (_archivePage is { } archive)
        {
            if (imported.Contains(nameof(Config.ArchiveSections)))
            {
                archive.ArchiveSectionPreferences = _config.ArchiveSections;
                if (!archive.IsLargeReader) archive.MediaSidebar?.ConfigureStageSections(_config.ArchiveSections);
            }
            if (imported.Contains(nameof(Config.ReaderSections)))
            {
                archive.ReaderSectionPreferences = _config.ReaderSections;
                if (archive.IsLargeReader) archive.MediaSidebar?.ConfigureStageSections(_config.ReaderSections);
            }
        }

        if (_mediaPage is { } media)
        {
            if (imported.Contains(nameof(Config.MediaSort)) || imported.Contains(nameof(Config.MediaSortDirection)))
            {
                var (sort, direction) = MediaSortPreference.Restore(_config.MediaSort, _config.MediaSortDirection);
                media.RestoreSort(sort, direction);
            }
            if (imported.Contains(nameof(Config.MediaBooruMode)) || imported.Contains(nameof(Config.MediaTagListSort)))
                media.RestoreBooruMode(_config.MediaBooruMode,
                    Enum.TryParse(_config.MediaTagListSort, out MediaTagListSort tagSort) ? tagSort : MediaTagListSort.Count);
            if (imported.Contains(nameof(Config.MediaLayout)))
                media.RestoreLayout(MediaPageLayout.Parse(_config.MediaLayout, _config.MediaBooruMode));
            if (imported.Contains(nameof(Config.MediaSections)))
                media.RestorePanelSections(_config.MediaSections);
        }
    }

    private void OnToolbarLayoutsChanged()
    {
        if (_isClosing) return;
        void Apply()
        {
            if (_isClosing) return;
            _downloadsHeaderLayoutKey = null;
            UpdateDownloadsHeaderLayout(geometryChanged: true);
            _archivePage?.ApplyToolbarLayouts();
            _mediaPage?.ApplyToolbarLayouts();
            _gallery?.ApplyWorkView(ConfiguredWorkView);
        }
        if (Dispatcher.UIThread.CheckAccess()) Apply(); else Dispatcher.UIThread.Post(Apply);
    }
}
