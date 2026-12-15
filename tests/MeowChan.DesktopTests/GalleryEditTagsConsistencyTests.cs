using MeowChan.Desktop.Commands;

namespace MeowChan.DesktopTests;

public sealed class GalleryEditTagsConsistencyTests
{
    [Fact]
    public void ThePostPanelOpensTaggingAndBothTagActionsUseTheSamePencil()
    {
        Assert.Equal("edit-2", CommandCatalog.Get("media.tags.edit").Icon);
        string viewer = Source("Desktop/GalleryViewer.cs");
        Assert.Contains("Texts.T(\"gallery.post.tags.tagMedia\")", viewer);
        Assert.Contains("() => OnSidePanelSegmentRequested(GallerySidePanelSegment.Tags, focusContent: true)", viewer);
        Assert.Contains("PanelActionStack.Present(edit, CommandCatalog.Get(\"media.tags.edit\").Icon", viewer);
        // The Tags panel uses the sidebar form, whose footer opens the advanced editor.
        Assert.Contains("surface.UseSidebarHeader();", Source("Desktop/GalleryViewer.TagPanel.cs"));
        string surface = Source("Desktop/Controls/QuickTagSurface.cs");
        Assert.Contains("BuildFooterButton(_advanced, CommandCatalog.Get(\"media.tags.edit\").Icon);", surface);
        Assert.Contains("_sidebarSections == null ? \"tags.quick.advanced\" : \"gallery.post.tags.edit\"", surface);
        string catalog = Source("Desktop/Localization/GalleryDecisionCatalog.cs");
        Assert.Contains("(\"gallery.post.tags.tagMedia\", \"Tag media\", \"Medium taggen\")", catalog);
        Assert.Contains("(\"gallery.post.tags.edit\", \"Edit tags…\", \"Tags bearbeiten…\")", catalog);
    }

    private static string Source(string relative, [System.Runtime.CompilerServices.CallerFilePath] string path = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../..", relative)));
}
