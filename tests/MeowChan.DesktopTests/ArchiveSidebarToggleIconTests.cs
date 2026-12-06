using MeowChan.Desktop.Commands;

namespace MeowChan.DesktopTests;

public sealed class ArchiveSidebarToggleIconTests
{
    [Theory]
    [InlineData(false, "panel-left")]
    [InlineData(true, "panel-right")]
    public void TheSwitchIconsFollowTheSidesOfTheirPanels(bool mediaOnRight, string icon)
    {
        Assert.Equal("panel-left", CommandCatalog.Get("archive.thread-list.toggle").Icon);
        Assert.Equal(icon, ArchivePage.ReaderMediaSidebarToggleIcon(mediaOnRight));
        string source = File.ReadAllText(Path.GetFullPath(Path.Combine(SourceDirectory(), "../..", "Desktop/Views/Archive/ArchivePage.MediaSidebar.cs")));
        Assert.Contains("string icon = ReaderMediaSidebarToggleIcon(media.SidebarRight);", source);
    }

    private static string SourceDirectory([System.Runtime.CompilerServices.CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}
