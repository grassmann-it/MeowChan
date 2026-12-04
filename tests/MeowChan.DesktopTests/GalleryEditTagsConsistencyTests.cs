using MeowChan.Desktop.Commands;

namespace MeowChan.DesktopTests;

// V5 (polish plan 04.12.2026, rule 2.3): in the gallery, "Edit tags…" of the Post panel and of the Tags panel are one action with one icon
// (the pencil of the "media.tags.edit" command) and one label ending in "…", never an external-link icon in one place and a pencil in the other.
public sealed class GalleryEditTagsConsistencyTests
{
    [Fact]
    public void ThePostPanelAndTheTagsPanelShowTheSamePencilAndLabel()
    {
        Assert.Equal("edit-2", CommandCatalog.Get("media.tags.edit").Icon);
        string viewer = Source("Desktop/GalleryViewer.cs");
        Assert.Contains("Texts.T(\"gallery.post.tags.edit\")", viewer);
        Assert.Contains("PanelActionStack.Present(edit, CommandCatalog.Get(\"media.tags.edit\").Icon", viewer);
        // The Tags panel of the gallery switches the quick-tag surface to its sidebar form, which uses the same command icon and label key.
        Assert.Contains("surface.UseSidebarHeader();", Source("Desktop/GalleryViewer.TagPanel.cs"));
        string surface = Source("Desktop/Controls/QuickTagSurface.cs");
        Assert.Contains("BuildFooterButton(_advanced, CommandCatalog.Get(\"media.tags.edit\").Icon);", surface);
        Assert.Contains("_sidebarSections == null ? \"tags.quick.advanced\" : \"gallery.post.tags.edit\"", surface);
        Assert.Contains("(\"gallery.post.tags.edit\", \"Edit tags…\", \"Tags bearbeiten…\")", Source("Desktop/Localization/GalleryDecisionCatalog.cs"));
    }

    private static string Source(string relative, [System.Runtime.CompilerServices.CallerFilePath] string path = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../..", relative)));
}
