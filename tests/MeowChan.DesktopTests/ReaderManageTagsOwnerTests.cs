using System.Runtime.CompilerServices;

namespace MeowChan.DesktopTests;

// "Manage tags…" in the reader tag bar did nothing while the large reader was open: the page itself is then
// hidden/detached, so asking it for its window returned null and the open silently returned.
public sealed class ReaderManageTagsOwnerTests
{
    [Fact]
    public void TheTagManagerTakesItsOwnerFromTheClickedControlOrTheHostedReaderPane()
    {
        string source = Source("Desktop/Views/Archive/ArchivePage.TagManager.cs");
        Assert.DoesNotContain("TopLevel.GetTopLevel(this) is not Window owner", source);
        Assert.Contains("ResolveTagManagerOwner(origin) is not { } owner", source);
        Assert.Contains("Control surface = _largeReader ? ArchiveReaderPane : this;", source);
        Assert.Contains("TopLevel.GetTopLevel(origin) as Window", source);
        Assert.Contains("TopLevel.GetTopLevel(ArchiveReaderPane) as Window", source);
    }

    [Fact]
    public void EveryManageTagsEntryGoesThroughOneOpener()
    {
        string[] entries = ["Desktop/Views/Archive/ArchivePage.TagManager.cs", "Desktop/Views/Archive/ArchivePage.Tags.cs"];
        foreach (string file in entries) Assert.DoesNotContain("new TagManagerDialog(", Source(file).Replace("TagManagerDialog dialog = new(", ""));
        Assert.Contains("OpenTagManagerAsync(ReaderTagChips, CurrentTagScope)", Source("Desktop/Views/Archive/ArchivePage.Tags.cs"));
    }

    [Fact]
    public void TheReaderEntriesOpenTheManagerNarrowedToTheOpenThreadButTheArchiveFilterDoesNot()
    {
        string source = Source("Desktop/Views/Archive/ArchivePage.TagManager.cs");
        Assert.Contains("sender is Control { Name: \"ReaderTagManage\" } ? CurrentTagScope : null", source);
        Assert.Contains("_tagMergeCommands, deleteMany: _deletePrivateTags, scopeThread: scopeThread, parents: _tagParentCommands", source);
        Assert.Contains("OpenTagManagerAsync(ReaderTagChips, CurrentTagScope)", Source("Desktop/Views/Archive/ArchivePage.Tags.cs"));
    }

    private static string Source(string relative, [CallerFilePath] string file = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "../..", relative)));
}
