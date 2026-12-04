using MeowChan.Desktop.Commands;

namespace MeowChan.DesktopTests;

// A3 (polish plan 04.12.2026): "Threads" and "Media" in the reader toolbar carry two different icons.
public sealed class ArchiveSidebarToggleIconTests
{
    [Fact]
    public void TheMediaSwitchDrawsTheMediaGridAndTheThreadsSwitchItsPanel()
    {
        Assert.Equal("grid", ArchivePage.ReaderMediaSidebarToggleIcon);
        Assert.Equal(CommandCatalog.Get("navigation.media").Icon, ArchivePage.ReaderMediaSidebarToggleIcon);
        // "Gallery" in the same toolbar keeps the picture icon to itself (rule 2.3).
        Assert.NotEqual(CommandCatalog.Get("gallery.open").Icon, ArchivePage.ReaderMediaSidebarToggleIcon);
        string threads = CommandCatalog.Get("archive.thread-list.toggle").Icon;
        Assert.NotEqual(threads, ArchivePage.ReaderMediaSidebarToggleIcon);
        // Neither side of the media sidebar makes the two switches look alike any more.
        Assert.NotEqual(CommandCatalog.IconForState("reader.sidebar.toggle", "left"), ArchivePage.ReaderMediaSidebarToggleIcon);
        Assert.NotEqual(CommandCatalog.IconForState("reader.sidebar.toggle", "right"), ArchivePage.ReaderMediaSidebarToggleIcon);
        string source = File.ReadAllText(Path.GetFullPath(Path.Combine(SourceDirectory(), "../..", "Desktop/Views/Archive/ArchivePage.MediaSidebar.cs")));
        Assert.Contains("string icon = ReaderMediaSidebarToggleIcon;", source);
    }

    private static string SourceDirectory([System.Runtime.CompilerServices.CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}
