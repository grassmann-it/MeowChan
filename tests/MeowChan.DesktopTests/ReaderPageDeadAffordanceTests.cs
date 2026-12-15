using System.Text.Json;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

// Package B of the dead-affordance audit (15.11.2026): the media sidebar's menu on every pointer right click (it was only the picture before, and the
// release of the click opened a second menu over the first), the middle click on the media a reader shows, the reader tag chips' menu and the thread
// row's tag filter. Source checks for the wiring (the page needs a window), plain checks for the pure parts.
public sealed class ReaderPageDeadAffordanceTests
{
    private static string RepositoryRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory != null && !File.Exists(Path.Combine(directory, "MeowChan.sln"))) directory = Path.GetDirectoryName(directory);
        return directory ?? throw new DirectoryNotFoundException("The repository root was not found.");
    }

    private static string Source(string relative) => File.ReadAllText(Path.Combine(RepositoryRoot(), relative));

    private const string Commands = "Desktop/Views/Archive/ArchivePage.MediaCommands.cs";

    // ---- the sidebar's right click ----------------------------------------------------------------------------------------------------

    [Fact]
    public void ARightClickAnywhereInTheSidebarOpensTheMediaMenuAndOnlyAThumbnailKeepsItsOwn()
    {
        string commands = Source(Commands);
        // The press path no longer asks for the frame: header line, buttons and the card's edge count, a strip thumbnail selects itself first.
        Assert.DoesNotContain("ancestors.Any(control => ReferenceEquals(control, sidebar.FrameArea))", commands);
        Assert.DoesNotContain("keyboard && ReferenceEquals(control, _mediaSidebar)", commands);
        // MAUS-2: the strip resolves each thumbnail through its own binding (the pointer press leaves it to the thumbnail's own request).
        Assert.Contains("if (IsSidebarStripSource(ancestors))", commands);
        Assert.Contains("ContextClick.RequestOnMacControlPress(e, sidebar);", commands);
        Assert.Contains("return keyboard && SidebarStripContext(ancestors) is { } thumbnail", commands);
        Assert.Contains("!ancestors.Contains(_mediaSidebar)) return null;", commands);
    }

    // ---- the middle click ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AMiddleClickIsAClickOnlyWhenPressAndReleaseMeetOnTheSameMedium()
    {
        MiddleClickTracker tracker = new();
        object first = new(), second = new();
        tracker.Pressed(first);
        Assert.True(tracker.Released(first));
        tracker.Pressed(first);
        Assert.False(tracker.Released(second)); // a drag over another medium is no click
        Assert.False(tracker.Released(first)); // and the press is used up
    }

    // ---- the tag bar chips and the thread row ----------------------------------------------------------------------------------------

    [Fact]
    public void EveryTagBarChipHasAMenuWithRemoveFilterCopyAndManage()
    {
        string tags = Source("Desktop/Views/Archive/ArchivePage.Tags.cs");
        foreach (string entry in new[] { "reader.tag.remove", "reader.tag.filter", "reader.tag.copy-name", "reader.tag.manage" })
            Assert.Contains("\"" + entry + "\"", tags);
        // The filter runs the archive's own search path, after the large reader closed.
        Assert.Contains("if (_largeReader) CloseReaderRequested?.Invoke();", tags);
        Assert.Contains("await ApplySearchAsync();", tags);
        string commands = Source("Desktop/Views/Archive/ArchivePage.Commands.cs");
        Assert.Matches(@"if \(ids.Length == 1\)\s*\{\s*ContextMenuBuilder tagsMenu", commands);
        Assert.Contains("AddThreadTagFilterItems(tagsMenu, lead.Summary.Id);", commands);
        Assert.Contains("Submenu(\"media.sections.tags\"", commands);
    }

    [Fact]
    public void TheNewMenusReuseTextsEveryLanguagePackAlreadyHas()
    {
        string[] keys = { "tags.remove", "tags.filter.includeHint", "tags.manage.open", "tags.filter.label", "menu.unavailable.target", "archive.command.busy" };
        string packs = Path.Combine(RepositoryRoot(), "Desktop", "Localization", "Packs");
        string[] files = Directory.GetFiles(packs, "*.json");
        Assert.Equal(10, files.Length); // plus the built-in English and German: the twelve languages
        foreach (string file in files)
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(file));
            JsonElement root = document.RootElement.GetProperty("strings");
            foreach (string key in keys)
                Assert.True(root.TryGetProperty(key, out _), Path.GetFileName(file) + " lacks " + key);
        }
    }
}
