using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ArchiveSidebarToggleIconTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheReaderPanelSwitchesUseMirroredGlyphsOnEitherSidebarPreference(bool sidebarRight) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
    {
        ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
        try
        {
            page.ApplyReaderMediaPreferences(page.ReaderMedia with { SidebarRight = sidebarRight });
            var threads = page.FindControl<ToggleButton>("ArchiveThreadListToggle")!;
            var media = page.FindControl<ToggleButton>("ReaderMediaSidebarToggle")!;
            Assert.Same(threads.Parent, media.Parent);
            Assert.Equal("panel-left", IconButtons.KeyOf(threads));
            Assert.Equal("panel-right", IconButtons.KeyOf(media));
            Assert.NotEqual(IconButtons.KeyOf(page.FindControl<Button>("ArchiveOpenGallery")!), IconButtons.KeyOf(media));
        }
        finally { page.EndLifetime(); }
    });
}
