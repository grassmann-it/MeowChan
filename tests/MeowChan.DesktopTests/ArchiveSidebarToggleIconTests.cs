using MeowChan.Desktop.Commands;

namespace MeowChan.DesktopTests;

public sealed class ArchiveSidebarToggleIconTests
{
    [Theory]
    [InlineData(true, "panel-right")]
    [InlineData(false, "panel-left")]
    public void TheMediaSwitchShowsTheConfiguredPanelEdge(bool sidebarRight, string icon)
    {
        Assert.Equal(icon, ArchivePage.ReaderMediaSidebarToggleIcon(sidebarRight));
        Assert.NotEqual(CommandCatalog.Get("gallery.open").Icon, icon);
        Assert.Equal("panel-left", CommandCatalog.Get("archive.thread-list.toggle").Icon);
        string source = File.ReadAllText(Path.GetFullPath(Path.Combine(SourceDirectory(), "../..", "Desktop/Views/Archive/ArchivePage.MediaSidebar.cs")));
        Assert.Contains("ReaderMediaSidebarToggleIcon(media.SidebarRight)", source);
    }

    private static string SourceDirectory([System.Runtime.CompilerServices.CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}
